using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Threading.Channels;
using Mcc.Api.Data;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Core.Tools;
using Mcc.Core.Validation;
using Mcc.Evaluation;
using Mcc.Evaluation.Guided;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Evaluations;

/// <summary>
/// Runs guided improvement's sessions (ADR-0011), one at a time, with the Settings page's Claude account. The test
/// writer turns the owner's guidance into tests; the person approves them once; then the current version is scored, the
/// improver makes up to 3 attempts on the practice tests, and the best one takes the final check. A person promotes or
/// rejects. Every step is saved as it finishes, so a stopped session continues where it was.
/// </summary>
public sealed class GuidedImprovementRunner(
    IServiceScopeFactory scopes, IRunAdapters adapters, BenchmarkLocation benchmark, IConfiguration configuration, TimeProvider time,
    ILogger<GuidedImprovementRunner> logger)
    : BackgroundService
{
    /// <summary>How often the writer or the improver is asked again after an answer that can't be used.</summary>
    private const int AgentTries = 3;

    private static readonly JsonSerializerOptions Json = CreateJson();

    private readonly Channel<Job> _queue = Channel.CreateUnbounded<Job>();
    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();
    private readonly ConcurrentDictionary<Guid, GuidedStore> _stores = new();
    private readonly Dictionary<Guid, ImprovementSession> _sessions = [];
    private readonly Lock _gate = new();
    private bool _loaded;

    /// <param name="Version">Score this version on the session's tests, for comparison; null to carry on with the session.</param>
    private sealed record Job(Guid Id, string? Version, ClaudeCredential? Credential, CancellationTokenSource Stop);

    private sealed record ImproverAnswer(string SkillMd, IReadOnlyList<GuidedChange> Changes, string Summary);

    private string WriterId => Configured("Improvements:Writer", "test-writer");

    private string ImproverId => Configured("Improvements:Improver", "guided-improver");

    private string JudgeId => Configured("Improvements:Judge", "test-judge");

    private string Adapter => Configured("Evaluations:Adapter", Mcc.Adapters.ClaudeCode.ClaudeCodeAdapter.AdapterName);

    private string Folder => Path.Combine(benchmark.Directory, "data", "improvements");

    public IReadOnlyList<ImprovementSession> List()
    {
        lock (_gate)
        {
            Load();
            return [.. _sessions.Values.OrderByDescending(s => s.CreatedAt)];
        }
    }

    public ImprovementSession? Get(Guid id)
    {
        lock (_gate)
        {
            Load();
            return _sessions.GetValueOrDefault(id);
        }
    }

    public ImprovementDetail? Detail(Guid id)
    {
        if (Get(id) is not { } s)
        {
            return null;
        }

        var (store, tests) = (Store(s), Tests(s));
        var (answers, verdicts, overrides) = (store.Answers(), store.Verdicts(), store.Overrides());
        var groups = Groups(s, tests);
        var scores = new List<VersionScores>();
        if (tests is not null && groups is not null)
        {
            foreach (var (version, hash) in Versions(s))
            {
                var all = GuidedScoring.Score(tests.Tests, version, hash, verdicts, overrides);
                double? Average(TestGroup group) =>
                    GuidedScoring.In(all, groups, group) is { } some && some.Count == groups.Values.Count(g => g == group) ? GuidedScoring.Average(some) : null;
                scores.Add(new VersionScores(version, Average(TestGroup.Practice), Average(TestGroup.FinalCheck), all));
            }
        }

        var usage = new ImprovementUsage(answers.Count, verdicts.Count,
            answers.Sum(a => a.InputTokens ?? 0) + verdicts.Sum(v => v.InputTokens ?? 0) + s.AgentRuns.Sum(r => r.InputTokens ?? 0),
            answers.Sum(a => a.OutputTokens ?? 0) + verdicts.Sum(v => v.OutputTokens ?? 0) + s.AgentRuns.Sum(r => r.OutputTokens ?? 0),
            answers.Sum(a => a.CostUsd ?? 0) + verdicts.Sum(v => v.CostUsd ?? 0) + s.AgentRuns.Sum(r => r.CostUsd ?? 0));
        var corrections = overrides.Select(o => (o.AnswerKey, o.ExpectationId)).Distinct().Count(k => IsOverruled(k.AnswerKey, k.ExpectationId, verdicts, overrides));
        return new ImprovementDetail(s, File.ReadAllText(PathOf(s, "current.SKILL.md")), tests, groups,
            tests is null ? [] : GuidedTestRules.Problems(tests, Manifest(s)), scores, corrections, usage);
    }

    /// <summary>Every answer to one test, oldest version first, with its verdicts; null if there's no such test.</summary>
    public IReadOnlyList<ImprovementAnswer>? Answers(Guid id, string testId)
    {
        if (Get(id) is not { } s || Tests(s)?.Tests.FirstOrDefault(t => t.Id == testId) is not { } test)
        {
            return null;
        }

        var store = Store(s);
        var verdicts = store.Verdicts().GroupBy(v => v.AnswerKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var overrides = store.Overrides();
        var order = Versions(s).Select((v, i) => (v.Version, i)).ToDictionary(v => v.Version, v => v.i, StringComparer.Ordinal);
        return
        [
            .. store.Answers().Where(a => a.TestId == test.Id).DistinctBy(a => a.Key)
                .OrderBy(a => order.GetValueOrDefault(a.ToolVersion, int.MaxValue)).ThenBy(a => a.Repeat)
                .Select(a => new ImprovementAnswer(a.Key, a.ToolVersion, a.Repeat, a.RunId, a.Succeeded, a.Errors, a.Output, a.ChangedFiles, a.Diff,
                    verdicts.GetValueOrDefault(a.Key) is { } v ? Checks(v, overrides) : [])),
        ];
    }

    /// <summary>What an agent was told: <c>writer</c>, or <c>attempt-1</c> to <c>attempt-3</c>; null if it never ran.</summary>
    public string? Prompt(Guid id, string name)
    {
        var known = name == "writer" || Enumerable.Range(1, GuidedScoring.MaxAttempts).Any(n => name == $"attempt-{n}");
        return known && Get(id) is { } s && File.Exists(PathOf(s, name + ".prompt.md")) ? File.ReadAllText(PathOf(s, name + ".prompt.md")) : null;
    }

    /// <summary>Checks the request and has the test writer write the tests.</summary>
    /// <exception cref="PublishException">It can't start, with what to do about it.</exception>
    public async Task<ImprovementSession> StartAsync(StartImprovementRequest request, ClaudeAccount claude, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Request))
        {
            throw Refused("say what should be better", "request");
        }

        if (request.PauseAtFiveHour is < 0.05 or > 1 || request.PauseAtSevenDay is < 0.05 or > 1)
        {
            throw Refused("the pause thresholds are shares from 0.05 to 1", "pause_at_five_hour");
        }

        if (request.Concurrency is < 1 or > 8)
        {
            throw Refused("runs at once must be from 1 to 8", "concurrency");
        }

        ToolVersionRecord live;
        ImprovementAgents agents;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
            live = await db.ToolVersions.AsNoTracking().SingleOrDefaultAsync(v => v.ToolId == request.ToolId && v.Status == ToolVersionStatus.Live, ct)
                ?? throw Refused($"{request.ToolId} has no live version to improve", "tool_id");
            async Task<string> Agent(string id) =>
                await db.ToolVersions.Where(v => v.ToolId == id && v.Status == ToolVersionStatus.Live).Select(v => v.Version).SingleOrDefaultAsync(ct)
                ?? throw Refused($"{id} isn't published: run `mcc tools publish {id}`");
            agents = new ImprovementAgents(await Agent(WriterId), await Agent(ImproverId), await Agent(JudgeId));
        }

        var package = ToolPublisher.Validate(ToolPublisher.Files(live), live.ToolId);
        if (GuidedTestRules.WhyUnsupported(package.Manifest) is { } why)
        {
            throw Refused(why, "tool_id");
        }

        var credential = await CredentialAsync(claude, ct);
        var now = time.GetUtcNow();
        var session = new ImprovementSession(
            Guid.CreateVersion7(), live.ToolId, live.Version, live.Id, live.ContentHash, GuidedEngine.ModelFor(package.Manifest), request.Request.Trim(),
            string.IsNullOrWhiteSpace(request.Guidance) ? null : request.Guidance.Trim(), package.Manifest.Abilities.Contains(ToolAbility.Run), agents,
            ImprovementState.Queued, null, [], [], null, null, null, [], [], null, null, null, null, null, null, request.PauseAtFiveHour,
            request.PauseAtSevenDay, request.Concurrency, now, now);
        lock (_gate)
        {
            Load();
            if (_sessions.Values.FirstOrDefault(s => s.ToolId == session.ToolId && !s.IsClosed) is { } open)
            {
                throw PublishException.Conflict($"{session.ToolId} already has an open session (from {open.CreatedAt:yyyy-MM-dd}): promote or reject it first");
            }

            Directory.CreateDirectory(PathOf(session, "."));
            File.WriteAllText(PathOf(session, "current.SKILL.md"), package.SkillText);
            File.WriteAllText(PathOf(session, "current.tool.yaml"), package.ManifestText);
            Save(session);
        }

        await EnqueueAsync(session.Id, null, credential, ct);
        return session;
    }

    /// <summary>Replaces the tests while they wait for approval. They're saved even with problems, which the detail lists.</summary>
    public void SaveTests(Guid id, GuidedTestSet tests)
    {
        GuidedTestSet complete;
        try
        {
            complete = GuidedTestSet.Parse(tests.ToJson());
        }
        catch (Exception ex) when (ex is EvaluationException or JsonException)
        {
            throw Refused($"a part of the tests is missing: {ex.Message}", "tests");
        }

        lock (_gate)
        {
            var s = Find(id);
            if (s.State != ImprovementState.WaitingForApproval)
            {
                throw PublishException.Conflict("the tests can only be changed before they're approved");
            }

            File.WriteAllText(PathOf(s, "tests.json"), complete.ToJson());
            Update(id, x => x);
        }
    }

    /// <summary>Locks the tests and starts improving, with only the new permissions the person allowed.</summary>
    public async Task<ImprovementSession> ApproveAsync(Guid id, ApproveTestsRequest request, ClaudeAccount claude, CancellationToken ct)
    {
        var credential = await CredentialAsync(claude, ct);
        ImprovementSession approved;
        lock (_gate)
        {
            var s = Find(id);
            if (s.State != ImprovementState.WaitingForApproval)
            {
                throw PublishException.Conflict("there are no tests waiting for approval");
            }

            var tests = Tests(s)!;
            var allowed = (request.Permissions ?? []).ToHashSet(StringComparer.Ordinal);
            if (allowed.FirstOrDefault(a => (tests.Permissions ?? []).All(p => p.Id != a)) is { } unknown)
            {
                throw Refused($"the tests don't ask for a permission {unknown}", "permissions");
            }

            var kept = ToolPermissions.Allow(tests, allowed);
            var problems = GuidedTestRules.Problems(tests, Manifest(s)).Concat(GuidedTestRules.Problems(kept, Manifest(s))).Distinct().ToList();
            if (problems.Count == 0)
            {
                try
                {
                    _ = ToolPermissions.Apply(File.ReadAllText(PathOf(s, "current.tool.yaml")), kept.Permissions!);
                }
                catch (EvaluationException ex)
                {
                    problems.Add(ex.Message);
                }
            }

            if (problems.Count > 0)
            {
                throw new PublishException("the tests can't run yet", [.. problems.Select(p => new ValidationError("tests", p))]);
            }

            File.WriteAllText(PathOf(s, "tests.json"), kept.ToJson());
            approved = Update(id, x => x with { State = ImprovementState.Queued, ApprovedAt = time.GetUtcNow(), Permissions = kept.Permissions!, Reason = null });
        }

        await EnqueueAsync(id, null, credential, ct);
        return approved;
    }

    /// <summary>Continues a stopped or failed session with the Settings page's current account. Nothing that's done runs again.</summary>
    public async Task<ImprovementSession> ResumeAsync(Guid id, ClaudeAccount claude, CancellationToken ct)
    {
        var credential = await CredentialAsync(claude, ct);
        ImprovementSession resumed;
        lock (_gate)
        {
            if (Find(id).State is not (ImprovementState.Stopped or ImprovementState.Failed))
            {
                throw PublishException.Conflict("only a stopped or failed session can be resumed");
            }

            resumed = Update(id, x => x with { State = ImprovementState.Queued, Reason = null });
        }

        await EnqueueAsync(id, null, credential, ct);
        return resumed;
    }

    /// <summary>Stops what's going: the session, or a comparison. What's finished is kept.</summary>
    public ImprovementSession Stop(Guid id)
    {
        lock (_gate)
        {
            var s = Find(id);
            if (!s.IsGoing && !s.IsComparing)
            {
                throw PublishException.Conflict("nothing is running");
            }

            if (_jobs.TryGetValue(id, out var job))
            {
                job.Stop.Cancel();
            }

            // One that hasn't started yet never will; one that has says so itself once its runs have ended.
            return s.State == ImprovementState.Queued || s.Compared.Any(c => c.State == ComparedVersionState.Queued) ? MarkStopped(id, "stopped") : s;
        }
    }

    /// <summary>Corrects a verdict and works the result out again. Attempts already chosen stay chosen.</summary>
    public void Overrule(Guid id, OverruleRequest request)
    {
        lock (_gate)
        {
            var s = Find(id);
            if (s.State != ImprovementState.Ready)
            {
                throw PublishException.Conflict("verdicts can be corrected once there's a result, until it's decided");
            }

            var store = Store(s);
            if (store.Verdicts().FirstOrDefault(v => v.AnswerKey == request.AnswerKey) is not { } verdict || verdict.Results.All(r => r.Id != request.ExpectationId))
            {
                throw PublishException.NotFound("there's no such verdict");
            }

            store.Append(new VerdictOverride(request.AnswerKey, request.ExpectationId, request.Passed, time.GetUtcNow(), request.Note));
            Update(id, x => x with
            {
                Result = Result(x, BestVersion(x), corrected: true),
                Compared = [.. x.Compared.Select(c => c.State == ComparedVersionState.Done ? c with { Result = Result(x, (c.Version, c.ContentHash), corrected: true) } : c)],
            });
        }
    }

    /// <summary>Scores another version on the same tests, for comparison (ADR-0011 §11).</summary>
    public async Task<ImprovementSession> ScoreVersionAsync(Guid id, ScoreVersionRequest request, ClaudeAccount claude, ToolEditor editor, CancellationToken ct)
    {
        if (request.PasteGuidance == request.Version is { Length: > 0 })
        {
            throw Refused("give a version, or paste_guidance", "version");
        }

        var s = Get(id) ?? throw PublishException.NotFound("no such session");
        EnsureCanCompare(s);
        var credential = await CredentialAsync(claude, ct);
        var pasted = s.Compared.FirstOrDefault(c => c.Kind == ComparedVersionKind.PastedGuidance);
        ComparedVersion version;
        if (request.PasteGuidance)
        {
            version = pasted ?? await PasteGuidanceAsync(s, editor, ct);
        }
        else
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
            var found = await db.ToolVersions.AsNoTracking()
                .SingleOrDefaultAsync(v => v.ToolId == s.ToolId && v.Version == request.Version && v.FilesJson != null && v.Status != ToolVersionStatus.Observed, ct)
                ?? throw Refused($"{s.ToolId} {request.Version} isn't a saved version", "version");
            if (found.Version == s.BaseVersion || found.Version == BestVersion(s)?.Version)
            {
                throw Refused($"{found.Version} already has its scores in this session", "version");
            }

            version = new ComparedVersion(found.Version, found.Id, found.ContentHash,
                found.Version == pasted?.Version ? ComparedVersionKind.PastedGuidance : ComparedVersionKind.Existing, ComparedVersionState.Queued, null, null);
        }

        lock (_gate)
        {
            EnsureCanCompare(Find(id));
            s = Update(id, x => x with
            {
                Compared = [.. x.Compared.Where(c => c.Version != version.Version), version with { State = ComparedVersionState.Queued, Error = null, Result = null }],
            });
        }

        await EnqueueAsync(id, version.Version, credential, ct);
        return s;
    }

    /// <summary>Makes the best attempt live (through the tool editor, which opens the PR when delivery is set up).</summary>
    public async Task<ImprovementSession> PromoteAsync(Guid id, ToolEditor editor, CancellationToken ct)
    {
        var s = Get(id) ?? throw PublishException.NotFound("no such session");
        if (s.State != ImprovementState.Ready || s.IsComparing)
        {
            throw PublishException.Conflict(s.IsComparing ? "a version is still being scored: wait for it, or stop it" : "only a session with a result can be promoted");
        }

        if (s.Result is not { Kind: not GuidedResultKind.NotBetter } || s.Attempts.FirstOrDefault(a => a.Number == s.BestAttempt) is not { VersionId: { } versionId })
        {
            throw PublishException.Conflict("it didn't do better than the current version, so it can't be promoted from here");
        }

        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
            var live = await db.ToolVersions.AsNoTracking().Where(v => v.ToolId == s.ToolId && v.Status == ToolVersionStatus.Live).Select(v => v.Version).SingleOrDefaultAsync(ct);
            if (live != s.BaseVersion)
            {
                throw PublishException.Conflict($"{s.ToolId}'s live version is now {live ?? "none"}, and this session compared with {s.BaseVersion}: reject it and start a new one");
            }
        }

        var promoted = await editor.PromoteAsync(s.ToolId, versionId, ct);
        var done = Update(id, x => x with { State = ImprovementState.Promoted, PullRequestUrl = promoted.PullRequest?.Url });
        await RetireAsync(done, editor, ct);
        return done;
    }

    /// <summary>Closes the session without changing the tool: its candidates are retired.</summary>
    public async Task<ImprovementSession> RejectAsync(Guid id, ToolEditor editor, CancellationToken ct)
    {
        var s = Get(id) ?? throw PublishException.NotFound("no such session");
        if (s.IsGoing || s.IsComparing)
        {
            throw PublishException.Conflict("stop it first");
        }

        if (s.IsClosed)
        {
            throw PublishException.Conflict("it's already closed");
        }

        await RetireAsync(s, editor, ct);
        return Update(id, x => x with { State = ImprovementState.Rejected });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            if (job.Stop.IsCancellationRequested)
            {
                // Stopped before it started, and marked so then. It may have been resumed since, with another job.
                continue;
            }

            using var both = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, job.Stop.Token);
            try
            {
                await (job.Version is { } version ? CompareAsync(job, version, both.Token) : RunAsync(job, both.Token));
            }
            catch (OperationCanceledException) when (job.Stop.IsCancellationRequested)
            {
                if (_jobs.TryGetValue(job.Id, out var latest) && ReferenceEquals(latest, job))
                {
                    MarkStopped(job.Id, "stopped");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Improvement session {Id} failed", job.Id);
                Update(job.Id, s => job.Version is null
                    ? s with { State = ImprovementState.Failed, Reason = ex.Message, Progress = null, PausedUntil = null }
                    : Compared(s, job.Version, c => c with { State = ComparedVersionState.Failed, Error = ex.Message }) with { Progress = null, PausedUntil = null, Reason = null });
            }
            finally
            {
                // Only this job: the session may already be going again with a new one.
                _jobs.TryRemove(new KeyValuePair<Guid, Job>(job.Id, job));
            }
        }
    }

    /// <summary>Does whatever the session still needs, up to the next decision that's a person's.</summary>
    private async Task RunAsync(Job job, CancellationToken ct)
    {
        var s = Get(job.Id)!;
        var engine = Engine(job);
        if (s.ApprovedAt is null)
        {
            await WriteTestsAsync(job, engine, s, ct);
            return;
        }

        var tests = Tests(s)!;
        var groups = Groups(s, tests)!;
        var practice = tests.Tests.Where(t => groups[t.Id] == TestGroup.Practice).ToList();
        double Practice(string version, string hash) => GuidedScoring.Average(GuidedScoring.Score(practice, version, hash, Store(s).Verdicts(), []));

        Update(s.Id, x => x with { State = ImprovementState.ScoringCurrent });
        await ScoreAsync(job, engine, s, s.BaseVersion, tests.Tests, ct);
        var current = Practice(s.BaseVersion, s.BaseContentHash);
        if (GuidedScoring.Reaches(current, GuidedScoring.AlreadyGood))
        {
            Update(s.Id, x => x with
            {
                State = ImprovementState.AlreadyGood, Progress = null,
                Reason = string.Create(CultureInfo.InvariantCulture,
                    $"The current version already meets {current * 100:0}% of what the practice tests expect, so there is too little left to improve. Say more precisely what it should do better."),
            });
            return;
        }

        while (true)
        {
            s = Update(s.Id, x => x with { State = ImprovementState.Improving, Progress = null });
            if (s.Attempts.FirstOrDefault(a => a.Version is not null && a.PracticeScore is null) is { } unscored)
            {
                await ScoreAsync(job, engine, s, unscored.Version!, practice, ct);
                var score = Practice(unscored.Version!, unscored.ContentHash!);
                Update(s.Id, x => x with { Attempts = [.. x.Attempts.Select(a => a.Number == unscored.Number ? a with { PracticeScore = score } : a)] });
            }
            else if (s.Attempts.Count >= GuidedScoring.MaxAttempts || s.Attempts.Any(a => a.PracticeScore is { } p && GuidedScoring.Reaches(p, GuidedScoring.GoodEnough)))
            {
                break;
            }
            else
            {
                await ProposeAsync(job, engine, s, tests, groups, practice, ct);
            }
        }

        var scored = s.Attempts.Where(a => a.PracticeScore is not null).ToList();
        if (GuidedScoring.BestAttempt(current, [.. scored.Select(a => a.PracticeScore!.Value)]) is { } index)
        {
            var best = scored[index];
            s = Update(s.Id, x => x with { State = ImprovementState.FinalCheck, BestAttempt = best.Number });
            await ScoreAsync(job, engine, s, best.Version!, [.. tests.Tests.Where(t => groups[t.Id] == TestGroup.FinalCheck)], ct);
        }

        Update(s.Id, x => x with
        {
            State = ImprovementState.Ready, Progress = null,
            Result = Result(x, BestVersion(x), corrected: true), JudgeResult = Result(x, BestVersion(x), corrected: false),
        });
    }

    private async Task WriteTestsAsync(Job job, GuidedEngine engine, ImprovementSession s, CancellationToken ct)
    {
        Update(s.Id, x => x with { State = ImprovementState.WritingTests });
        var package = (await new DatabaseToolSource(scopes).ResolveAsync(s.ToolId, s.BaseVersion, ct)).Package
            ?? throw new EvaluationException($"{s.ToolId} {s.BaseVersion} can't be read any more");
        var prompt = GuidedPrompts.Writer(Request(s), package.ManifestText, package.SkillText, package.OutputSchemaText);
        await File.WriteAllTextAsync(PathOf(s, "writer.prompt.md"), prompt, ct);
        var tests = await AskAsync(job, engine, new ToolReference(WriterId, s.Agents.Writer), prompt, output =>
        {
            // The person can edit the tests but not the permissions, so a bad one has to be asked for again.
            var set = ToolPermissions.WithoutHeld(GuidedTestSet.Parse(output), package.Manifest);
            return ToolPermissions.Problems(set, package.Manifest).ToList() is { Count: > 0 } wrong ? throw new EvaluationException(string.Join("; ", wrong)) : set;
        }, ct);

        // As written, and the copy the person edits.
        await File.WriteAllTextAsync(PathOf(s, "tests.written.json"), tests.ToJson(), ct);
        lock (_gate)
        {
            File.WriteAllText(PathOf(s, "tests.json"), tests.ToJson());
            Update(s.Id, x => x with { State = ImprovementState.WaitingForApproval });
        }
    }

    /// <summary>Has the improver write new instructions, and saves them as a candidate version unless they break its rules.</summary>
    private async Task ProposeAsync(
        Job job, GuidedEngine engine, ImprovementSession s, GuidedTestSet tests, IReadOnlyDictionary<string, TestGroup> groups,
        IReadOnlyList<GuidedTest> practice, CancellationToken ct)
    {
        var number = s.Attempts.Count + 1;
        var (answers, verdicts) = (Store(s).Answers(), Store(s).Verdicts());
        IReadOnlyList<PracticeOutcome> Outcomes(string version, string hash) =>
            GuidedEngine.PracticeOutcomes(tests.Tests, groups, version, hash, answers, verdicts);

        var skill = await File.ReadAllTextAsync(PathOf(s, "current.SKILL.md"), ct);
        var earlier = s.Attempts
            .Select(a => new GuidedAttempt(a.Number, a.SkillMd, a.Changes, a.Version is null ? [] : Outcomes(a.Version, a.ContentHash!), a.Problems))
            .ToList();
        var manifest = ToolPermissions.Apply(await File.ReadAllTextAsync(PathOf(s, "current.tool.yaml"), ct), s.Permissions);
        var prompt = GuidedPrompts.Improver(Request(s), tests.Goals, manifest, skill, Outcomes(s.BaseVersion, s.BaseContentHash), earlier, s.Permissions, tests.RuleChanges);
        await File.WriteAllTextAsync(PathOf(s, $"attempt-{number}.prompt.md"), prompt, ct);
        var answer = await AskAsync(job, engine, new ToolReference(ImproverId, s.Agents.Improver), prompt,
            output => JsonSerializer.Deserialize<ImproverAnswer>(output, Json)!, ct);
        await File.WriteAllTextAsync(PathOf(s, $"attempt-{number}.SKILL.md"), answer.SkillMd, ct);

        var problems = GuidedPrompts.CheckRules(skill, answer.SkillMd, Request(s), practice);
        ToolVersionChange? saved = null;
        if (problems.Count == 0)
        {
            try
            {
                using var scope = scopes.CreateScope();
                saved = await SaveVersionAsync(s, answer.SkillMd, ToolVersionSource.Proposal, scope.ServiceProvider.GetRequiredService<ToolEditor>(), ct);
            }
            catch (PublishException ex) when (ex.Status == StatusCodes.Status400BadRequest)
            {
                // Not a valid tool any more (e.g. its frontmatter is broken): the improver's mistake, so it's told.
                problems = ex.Errors.Count > 0 ? [.. ex.Errors.Select(e => e.Message)] : [ex.Message];
            }
        }

        Update(s.Id, x => x with
        {
            Attempts = [.. x.Attempts, new ImprovementAttempt(number, saved?.Version, saved?.VersionId, saved?.ContentHash, answer.SkillMd, answer.Changes, answer.Summary, problems, null)],
        });
    }

    private async Task CompareAsync(Job job, string version, CancellationToken ct)
    {
        var s = Update(job.Id, x => Compared(x, version, c => c with { State = ComparedVersionState.Scoring }));
        await ScoreAsync(job, Engine(job), s, version, Tests(s)!.Tests, ct);
        Update(s.Id, x => Compared(x, version, c => c with { State = ComparedVersionState.Done, Result = Result(x, (c.Version, c.ContentHash), corrected: true) }) with { Progress = null });
    }

    /// <summary>Runs and judges what's missing, waiting whenever the plan's usage window is full.</summary>
    private async Task ScoreAsync(Job job, GuidedEngine engine, ImprovementSession s, string version, IReadOnlyList<GuidedTest> tests, CancellationToken ct)
    {
        var plan = new GuidedScorePlan(s.ToolId, version, tests, s.Model, new ToolReference(JudgeId, s.Agents.Judge),
            new RunLimits(s.PauseAtFiveHour, s.PauseAtSevenDay, s.Concurrency));
        while (true)
        {
            var outcome = await engine.ScoreAsync(plan, Store(s), progress => Update(s.Id, x => x with
            {
                Progress = new ImprovementProgress(progress.Total, progress.Done, progress.Current),
                PlanUsage = progress.PlanUsage ?? x.PlanUsage, PlanUsageAtStart = x.PlanUsageAtStart ?? progress.PlanUsage,
            }, save: false), ct);
            if (outcome.Finished)
            {
                return;
            }

            await PauseAsync(job.Id, outcome.PausedUntil, outcome.Reason, outcome.Progress.PlanUsage, ct);
        }
    }

    /// <summary>One of MCC's own agents, asked until it gives an answer that can be used.</summary>
    private async Task<T> AskAsync<T>(Job job, GuidedEngine engine, ToolReference agent, string prompt, Func<string, T> read, CancellationToken ct)
    {
        var (tries, serviceErrors) = (0, 0);
        while (true)
        {
            var reply = await engine.AskAsync(agent, prompt, ct);
            Update(job.Id, x => x with
            {
                PlanUsage = reply.PlanUsage ?? x.PlanUsage, PlanUsageAtStart = x.PlanUsageAtStart ?? reply.PlanUsage,
                AgentRuns = [.. x.AgentRuns, new AgentRun(agent.Id, reply.RunId, reply.Problem, reply.Usage?.InputTokens, reply.Usage?.OutputTokens, reply.Usage?.CostUsd)],
            });
            if (reply.PlanUsage is { LimitReached: true } refused)
            {
                await PauseAsync(job.Id, refused.ResetsAt, "the Claude plan's usage limit was reached", refused, ct);
                continue;
            }

            if (reply.ServiceError)
            {
                if (serviceErrors < PlanRuns.DefaultRetryDelays.Count)
                {
                    await Task.Delay(PlanRuns.DefaultRetryDelays[serviceErrors++], time, ct);
                }
                else
                {
                    serviceErrors = 0;
                    await PauseAsync(job.Id, time.GetUtcNow().Add(PlanRuns.DeferredWait), "Claude's service kept failing (overloaded or rate limited)", null, ct);
                }

                continue;
            }

            var problem = reply.Problem;
            if (reply.Output is not null)
            {
                try
                {
                    return read(reply.Output);
                }
                catch (Exception ex) when (ex is EvaluationException or JsonException)
                {
                    problem = ex.Message;
                }
            }

            if (++tries >= AgentTries)
            {
                throw new EvaluationException($"{agent.Id} gave no usable answer in {AgentTries} tries: {problem}");
            }
        }
    }

    private async Task PauseAsync(Guid id, DateTimeOffset? until, string? reason, PlanUsage? usage, CancellationToken ct)
    {
        // A minute's margin after the window resets, as for evaluations.
        var resumeAt = (until ?? time.GetUtcNow().AddMinutes(30)).AddMinutes(1);
        Update(id, x => x with { PausedUntil = resumeAt, Reason = reason, PlanUsage = usage ?? x.PlanUsage });
        var wait = resumeAt - time.GetUtcNow();
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, time, ct);
        }

        Update(id, x => x with { PausedUntil = null, Reason = null });
    }

    /// <summary>The old instructions with the owner's words pasted onto the end, saved as a version that's retired right away.</summary>
    private async Task<ComparedVersion> PasteGuidanceAsync(ImprovementSession s, ToolEditor editor, CancellationToken ct)
    {
        var skill = await File.ReadAllTextAsync(PathOf(s, "current.SKILL.md"), ct);
        var pasted = string.Join("\n\n", new[] { skill.TrimEnd(), s.Request, s.Guidance }.Where(t => t is not null)) + "\n";
        var saved = await SaveVersionAsync(s, pasted, ToolVersionSource.Human, editor, ct);
        await editor.RetireAsync(s.ToolId, saved.VersionId, ct);
        await File.WriteAllTextAsync(PathOf(s, "pasted.SKILL.md"), pasted, ct);
        return new ComparedVersion(saved.Version, saved.VersionId, saved.ContentHash, ComparedVersionKind.PastedGuidance, ComparedVersionState.Queued, null, null);
    }

    /// <summary>
    /// A new candidate: the files the session started from, with another SKILL.md, the permissions the person allowed, and
    /// the next free version number.
    /// </summary>
    private async Task<ToolVersionChange> SaveVersionAsync(ImprovementSession s, string skill, ToolVersionSource source, ToolEditor editor, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
        var baseVersion = await db.ToolVersions.AsNoTracking().SingleAsync(v => v.Id == s.BaseVersionId, ct);
        var taken = await db.ToolVersions.Where(v => v.ToolId == s.ToolId).Select(v => v.Version).ToArrayAsync(ct);
        var version = Improvement.NextVersion(s.BaseVersion, taken);
        var files = ToolPublisher.Files(baseVersion).Select(f => f.Path switch
        {
            "SKILL.md" => f with { Content = skill },
            "tool.yaml" => f with { Content = ToolPermissions.Apply(Improvement.WithVersion(f.Content, version), s.Permissions) },
            _ => f,
        }).ToList();
        return await editor.SaveCandidateAsync(s.ToolId, new SaveCandidateRequest(files, s.BaseVersionId), ct, source);
    }

    /// <summary>Retires the session's attempts that are still candidates (a promoted one is live by now).</summary>
    private async Task RetireAsync(ImprovementSession s, ToolEditor editor, CancellationToken ct)
    {
        var ids = s.Attempts.Select(a => a.VersionId).OfType<Guid>().ToList();
        List<Guid> candidates;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
            candidates = await db.ToolVersions.Where(v => ids.Contains(v.Id) && v.Status == ToolVersionStatus.Candidate).Select(v => v.Id).ToListAsync(ct);
        }

        foreach (var id in candidates)
        {
            await editor.RetireAsync(s.ToolId, id, ct);
        }
    }

    private GuidedEngine Engine(Job job) => new(
        new DatabaseToolSource(scopes), folder => adapters.Create(job.Credential, folder), new DatabaseTelemetrySink(scopes, logger),
        Path.Combine(Path.GetTempPath(), "mcc-improvements", job.Id.ToString("N")[..16]), Adapter);

    private GuidedResult Result(ImprovementSession s, (string Version, string ContentHash)? version, bool corrected)
    {
        var tests = Tests(s)!;
        var store = Store(s);
        return GuidedScoring.Result(tests.Tests, Groups(s, tests)!, (s.BaseVersion, s.BaseContentHash), version, store.Verdicts(), corrected ? store.Overrides() : []);
    }

    private static (string Version, string ContentHash)? BestVersion(ImprovementSession s) =>
        s.Attempts.FirstOrDefault(a => a.Number == s.BestAttempt) is { Version: { } version, ContentHash: { } hash } ? (version, hash) : null;

    /// <summary>The versions with runs in the session: the current one, the attempts, then the compared ones.</summary>
    private static IEnumerable<(string Version, string Hash)> Versions(ImprovementSession s) =>
        new[] { (s.BaseVersion, s.BaseContentHash) }
            .Concat(s.Attempts.Where(a => a.Version is not null).Select(a => (a.Version!, a.ContentHash!)))
            .Concat(s.Compared.Select(c => (c.Version, c.ContentHash)))
            .DistinctBy(v => v.Item1);

    private static IReadOnlyList<AnswerCheck> Checks(GuidedVerdict verdict, IReadOnlyList<VerdictOverride> overrides)
    {
        var passed = GuidedScoring.Passed(verdict, overrides);
        return [.. verdict.Results.Select(r => new AnswerCheck(r.Id, passed[r.Id], passed[r.Id] != r.Passed, r.Evidence, r.Reason, r.ByCode))];
    }

    private static bool IsOverruled(string answerKey, string expectationId, IReadOnlyList<GuidedVerdict> verdicts, IReadOnlyList<VerdictOverride> overrides) =>
        verdicts.LastOrDefault(v => v.AnswerKey == answerKey) is { } verdict && Checks(verdict, overrides).Any(c => c.ExpectationId == expectationId && c.Overruled);

    private static ImprovementSession Compared(ImprovementSession s, string version, Func<ComparedVersion, ComparedVersion> change) =>
        s with { Compared = [.. s.Compared.Select(c => c.Version == version ? change(c) : c)] };

    private static void EnsureCanCompare(ImprovementSession s)
    {
        if (s.State is not (ImprovementState.Ready or ImprovementState.Promoted or ImprovementState.Rejected) || s.Result is null)
        {
            throw PublishException.Conflict("other versions can be scored once the session has a result");
        }

        if (s.IsComparing)
        {
            throw PublishException.Conflict("another version is already being scored");
        }
    }

    private ImprovementSession MarkStopped(Guid id, string reason) => Update(id, s => Interrupted(s, reason));

    /// <summary>What was going is stopped; a session that already had a result keeps it.</summary>
    private static ImprovementSession Interrupted(ImprovementSession s, string reason) => s with
    {
        State = s.IsGoing ? ImprovementState.Stopped : s.State,
        Reason = s.IsGoing ? reason : null,
        Compared = [.. s.Compared.Select(c => c.State is ComparedVersionState.Queued or ComparedVersionState.Scoring ? c with { State = ComparedVersionState.Stopped } : c)],
        Progress = null,
        PausedUntil = null,
    };

    private static GuidedRequest Request(ImprovementSession s) => new(s.Request, s.Guidance);

    private GuidedStore Store(ImprovementSession s) => _stores.GetOrAdd(s.Id, _ => new GuidedStore(PathOf(s, ".")));

    private GuidedTestSet? Tests(ImprovementSession s)
    {
        lock (_gate)
        {
            return File.Exists(PathOf(s, "tests.json")) ? GuidedTestSet.Parse(File.ReadAllText(PathOf(s, "tests.json"))) : null;
        }
    }

    private static IReadOnlyDictionary<string, TestGroup>? Groups(ImprovementSession s, GuidedTestSet? tests) =>
        s.ApprovedAt is null || tests is null ? null : GuidedTestRules.Groups(tests.Tests, s.Id);

    /// <summary>What the tool takes and may do, from the files the session started with.</summary>
    private ToolManifest Manifest(ImprovementSession s) =>
        ToolManifestParser.Parse(File.ReadAllText(PathOf(s, "current.tool.yaml"))).Value
        ?? throw new EvaluationException($"the session's copy of {s.ToolId}'s tool.yaml can't be read");

    private async Task<ClaudeCredential?> CredentialAsync(ClaudeAccount claude, CancellationToken ct) =>
        Adapter != Mcc.Adapters.ClaudeCode.ClaudeCodeAdapter.AdapterName
            ? null
            : await claude.GetCredentialAsync(ct) ?? throw Refused("improving a tool uses the Claude account on the Settings page, and none is set");

    private async Task EnqueueAsync(Guid id, string? version, ClaudeCredential? credential, CancellationToken ct)
    {
        var job = new Job(id, version, credential, new CancellationTokenSource());
        _jobs[id] = job;
        await _queue.Writer.WriteAsync(job, ct);
    }

    private ImprovementSession Find(Guid id) => Get(id) ?? throw PublishException.NotFound("no such session");

    /// <param name="save">False for progress only, which isn't worth writing to disk after every run.</param>
    private ImprovementSession Update(Guid id, Func<ImprovementSession, ImprovementSession> change, bool save = true)
    {
        lock (_gate)
        {
            var changed = change(_sessions[id]) with { UpdatedAt = time.GetUtcNow() };
            if (save)
            {
                Save(changed);
            }
            else
            {
                _sessions[id] = changed;
            }

            return changed;
        }
    }

    private void Save(ImprovementSession s)
    {
        _sessions[s.Id] = s;
        var path = PathOf(s, "session.json");
        File.WriteAllText(path + ".new", JsonSerializer.Serialize(s, Json));
        File.Move(path + ".new", path, overwrite: true);
    }

    private string PathOf(ImprovementSession s, string file) => Path.GetFullPath(Path.Combine(Folder, s.ToolId, s.Id.ToString(), file));

    /// <summary>Reads the sessions kept on disk, once. Ones that were going when the API stopped can be resumed.</summary>
    private void Load()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        if (!Directory.Exists(Folder))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(Folder, "session.json", SearchOption.AllDirectories))
        {
            try
            {
                if (JsonSerializer.Deserialize<ImprovementSession>(File.ReadAllText(file), Json) is { } s)
                {
                    _sessions[s.Id] = s.IsGoing || s.IsComparing ? Interrupted(s, "the API stopped while this was going; resume it to continue") : s;
                }
            }
            catch (JsonException ex)
            {
                logger.LogWarning(ex, "Couldn't read the improvement session {File}", file);
            }
        }
    }

    private string Configured(string key, string otherwise) => configuration[key] is { Length: > 0 } value ? value : otherwise;

    private static PublishException Refused(string message, string? field = null) =>
        new(message, field is null ? [] : [new ValidationError(field, message)]);

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(ResultStore.Json) { WriteIndented = true };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
