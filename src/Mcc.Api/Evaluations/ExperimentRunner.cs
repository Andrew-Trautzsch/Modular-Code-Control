using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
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
using Mcc.Runner.Execution;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Evaluations;

/// <summary>Start a round of the improvement loop. Without <see cref="CandidateVersion"/>, the improver proposes the candidate.</summary>
/// <param name="CandidateVersion">An existing candidate version to put through the gate instead (e.g. one edited by hand).</param>
public sealed record StartExperimentRequest(string Suite, string ToolId, string? CandidateVersion = null);

public enum ExperimentKind
{
    /// <summary>The improver proposed the candidate.</summary>
    Improver,

    /// <summary>An existing candidate version was put through the gate.</summary>
    Candidate,
}

public enum ExperimentState
{
    Queued,
    Improving,
    Evaluating,

    /// <summary>The gate has decided; a person promotes or rejects.</summary>
    Gated,
    Promoted,
    Rejected,
    Failed,
}

public sealed record ExperimentChange(string What, string Why);

/// <summary>What the improver was shown and what it answered (the prompt itself is kept next to the experiment).</summary>
public sealed record ImproverRun(
    string ToolId, string Version, Guid? RunId, int MissesShown, int MissesAvailable, int FalseAlarmsShown, int FalseAlarmsAvailable,
    IReadOnlyList<string> CaseIds, string? Summary, IReadOnlyList<ExperimentChange> Changes, IReadOnlyList<string> RuleProblems, decimal? CostUsd);

/// <summary>One round of the improvement loop (ADR-0010 §8–9), kept in <c>benchmark/data/experiments/</c>, accepted or not.</summary>
public sealed record Experiment(
    Guid Id, string Suite, string Model, string ToolId, string BaseVersion, ExperimentKind Kind, int Round, ExperimentState State,
    string? CandidateVersion, Guid? CandidateVersionId, string? OldSkill, string? NewSkill, ImproverRun? Improver, Guid? EvaluationId,
    GateResult? Gate, VersionComparison? Comparison, string? PullRequestUrl, string? Error, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>
/// Runs the improvement loop's rounds (milestone 7, ADR-0010 §8–9), one at a time, with the Settings page's Claude
/// account: the improver proposes new instructions from the live version's dev misses and false alarms, the proposal is
/// saved as a candidate version, the candidate is evaluated on the dev cases, and the gate compares it with the live
/// version. A person promotes or rejects; nothing is promoted automatically, and a candidate that fails the gate can't be.
/// </summary>
public sealed class ExperimentRunner(
    IServiceScopeFactory scopes, IRunAdapters adapters, EvaluationLauncher evaluations, BenchmarkLocation benchmark, IConfiguration configuration,
    TimeProvider time, ILogger<ExperimentRunner> logger)
    : BackgroundService
{
    private static readonly JsonSerializerOptions Json = CreateJson();

    private readonly Channel<(Guid Id, ClaudeCredential? Credential)> _queue = Channel.CreateUnbounded<(Guid, ClaudeCredential?)>();
    private readonly ConcurrentDictionary<Guid, Experiment> _experiments = new();
    private readonly Lock _loadGate = new();
    private bool _loaded;

    /// <summary>The improver tool's id: <c>tool-improver</c>, unless tests set another (<c>Experiments:Improver</c>).</summary>
    private string ImproverId => configuration["Experiments:Improver"] is { Length: > 0 } id ? id : "tool-improver";

    private string Adapter => configuration["Evaluations:Adapter"] is { Length: > 0 } name ? name : Mcc.Adapters.ClaudeCode.ClaudeCodeAdapter.AdapterName;

    private string Folder => Path.Combine(benchmark.Directory, "data", "experiments");

    public IReadOnlyList<Experiment> List()
    {
        Load();
        return [.. _experiments.Values.OrderByDescending(e => e.CreatedAt)];
    }

    public Experiment? Get(Guid id)
    {
        Load();
        return _experiments.GetValueOrDefault(id);
    }

    /// <summary>What the improver was shown, or null if it never ran.</summary>
    public string? Prompt(Guid id) => Get(id) is { } e && File.Exists(PromptPath(e)) ? File.ReadAllText(PromptPath(e)) : null;

    /// <exception cref="PublishException">It can't start, with why.</exception>
    public async Task<Experiment> StartAsync(StartExperimentRequest request, ClaudeAccount claude, CancellationToken ct)
    {
        Load();
        var path = Path.Combine(benchmark.Directory, "suites", $"{request.Suite}.yaml");
        if (request.Suite.Contains('/', StringComparison.Ordinal) || request.Suite.Contains('\\', StringComparison.Ordinal) || !File.Exists(path))
        {
            throw PublishException.NotFound($"there's no suite '{request.Suite}' in benchmark/suites");
        }

        var suite = Suite.Load(path);
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
        var live = await db.ToolVersions.AsNoTracking().SingleOrDefaultAsync(v => v.ToolId == request.ToolId && v.Status == ToolVersionStatus.Live, ct)
            ?? throw Refused($"{request.ToolId} has no live version to improve", "tool_id");
        if (!Reports.Versions(suite).Contains((request.ToolId, live.Version))
            || !Reports.Groups(Reports.Load(suite, request.ToolId, live.Version).Records).Contains("dev"))
        {
            throw Refused($"evaluate the live version ({request.ToolId} {live.Version}) on the dev cases first: the gate compares against it", "tool_id");
        }

        string? candidateVersion = null;
        Guid? candidateId = null;
        if (request.CandidateVersion is { Length: > 0 } wanted)
        {
            var candidate = await db.ToolVersions.AsNoTracking().SingleOrDefaultAsync(v => v.ToolId == request.ToolId && v.Version == wanted, ct);
            if (candidate is not { Status: ToolVersionStatus.Candidate })
            {
                throw Refused($"{request.ToolId} {wanted} isn't a candidate version", "candidate_version");
            }

            (candidateVersion, candidateId) = (candidate.Version, candidate.Id);
        }
        else if (!await db.ToolVersions.AnyAsync(v => v.ToolId == ImproverId && v.Status == ToolVersionStatus.Live, ct))
        {
            throw Refused($"the improver ({ImproverId}) isn't published: run `mcc tools publish {ImproverId}`", "tool_id");
        }

        var credential = Adapter != Mcc.Adapters.ClaudeCode.ClaudeCodeAdapter.AdapterName
            ? null
            : await claude.GetCredentialAsync(ct) ?? throw Refused("experiments use the Claude account on the Settings page, and none is set");

        if (_experiments.Values.Any(e => e.State is ExperimentState.Queued or ExperimentState.Improving or ExperimentState.Evaluating
                && e.Suite == suite.Name && e.ToolId == request.ToolId))
        {
            throw PublishException.Conflict($"a round for {request.ToolId} on {suite.Name} is already going");
        }

        var round = _experiments.Values.Count(e => e.Suite == suite.Name && e.Model == suite.Model && e.ToolId == request.ToolId) + 1;
        var now = time.GetUtcNow();
        var experiment = new Experiment(Guid.CreateVersion7(), suite.Name, suite.Model, request.ToolId, live.Version,
            candidateVersion is null ? ExperimentKind.Improver : ExperimentKind.Candidate, round, ExperimentState.Queued, candidateVersion, candidateId,
            null, null, null, null, null, null, null, null, now, now);
        Save(experiment);
        await _queue.Writer.WriteAsync((experiment.Id, credential), ct);
        return experiment;
    }

    /// <summary>
    /// Continues a round that failed after its candidate was saved (e.g. the API stopped, or its evaluation was
    /// stopped to switch the Claude account), or re-scores a gated one after the cases grew: the candidate is scored
    /// with the Settings page's current account, skipping runs already done, and gated again. The improver doesn't run again.
    /// </summary>
    public async Task<Experiment> ResumeAsync(Guid id, ClaudeAccount claude, CancellationToken ct)
    {
        var e = Get(id) ?? throw PublishException.NotFound("no such experiment");
        if (e.State is not (ExperimentState.Failed or ExperimentState.Gated) || e.CandidateVersion is null)
        {
            throw PublishException.Conflict("only a failed or gated round whose candidate was saved can be resumed");
        }

        if (_experiments.Values.Any(x => x.Id != id && x.State is ExperimentState.Queued or ExperimentState.Improving or ExperimentState.Evaluating
                && x.Suite == e.Suite && x.ToolId == e.ToolId))
        {
            throw PublishException.Conflict($"a round for {e.ToolId} on {e.Suite} is already going");
        }

        var credential = Adapter != Mcc.Adapters.ClaudeCode.ClaudeCodeAdapter.AdapterName
            ? null
            : await claude.GetCredentialAsync(ct) ?? throw Refused("experiments use the Claude account on the Settings page, and none is set");
        var resumed = Update(id, x => x with { State = ExperimentState.Queued, Error = null, EvaluationId = null, Gate = null, Comparison = null });
        await _queue.Writer.WriteAsync((id, credential), ct);
        return resumed;
    }

    /// <summary>Makes a candidate that passed the gate live (through the tool editor, which opens the PR when delivery is set up).</summary>
    public async Task<Experiment> PromoteAsync(Guid id, ToolEditor editor, CancellationToken ct)
    {
        var e = Get(id) ?? throw PublishException.NotFound("no such experiment");
        if (e.State != ExperimentState.Gated || e.Gate is not { Passed: true } || e.CandidateVersionId is not { } versionId)
        {
            throw PublishException.Conflict("only a candidate that passed the gate can be promoted");
        }

        var promoted = await editor.PromoteAsync(e.ToolId, versionId, ct);
        return Save(e with { State = ExperimentState.Promoted, PullRequestUrl = promoted.PullRequest?.Url, UpdatedAt = time.GetUtcNow() });
    }

    /// <summary>Retires the candidate and closes the round.</summary>
    public async Task<Experiment> RejectAsync(Guid id, ToolEditor editor, CancellationToken ct)
    {
        var e = Get(id) ?? throw PublishException.NotFound("no such experiment");
        if (e.State is not (ExperimentState.Gated or ExperimentState.Failed))
        {
            throw PublishException.Conflict("only a finished round can be rejected");
        }

        if (e.CandidateVersionId is { } versionId)
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
            if (await db.ToolVersions.AnyAsync(v => v.Id == versionId && v.Status == ToolVersionStatus.Candidate, ct))
            {
                await editor.RetireAsync(e.ToolId, versionId, ct);
            }
        }

        return Save(e with { State = ExperimentState.Rejected, UpdatedAt = time.GetUtcNow() });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        Load();
        await foreach (var (id, credential) in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await RunAsync(id, credential, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Experiment {Id} failed", id);
                Update(id, e => e with { State = ExperimentState.Failed, Error = ex.Message });
            }
        }
    }

    private async Task RunAsync(Guid id, ClaudeCredential? credential, CancellationToken ct)
    {
        var e = Get(id)!;
        var suite = Suite.Load(Path.Combine(benchmark.Directory, "suites", $"{e.Suite}.yaml"));
        var cases = suite.LoadCases();

        if (e.Kind == ExperimentKind.Improver && e.CandidateVersion is null)
        {
            e = Update(id, x => x with { State = ExperimentState.Improving });
            e = await ImproveAsync(e, suite, cases, credential, ct);
            if (e.State == ExperimentState.Failed)
            {
                return;
            }
        }

        // The candidate on the dev cases, through the evaluation queue (same account, pause thresholds, and parallel runs).
        e = Update(id, x => x with { State = ExperimentState.Evaluating });
        using (var scope = scopes.CreateScope())
        {
            var claude = scope.ServiceProvider.GetRequiredService<ClaudeAccount>();
            var started = await evaluations.StartAsync(new StartEvaluationRequest(suite.Name, e.ToolId, e.CandidateVersion!, ["dev"]), claude, ct);
            e = Update(id, x => x with { EvaluationId = started.Id });
        }

        while (true)
        {
            var status = evaluations.Get(e.EvaluationId!.Value);
            if (status is null || status.State is EvaluationState.Failed or EvaluationState.Stopped)
            {
                Update(id, x => x with
                {
                    State = ExperimentState.Failed,
                    Error = $"the candidate's evaluation {(status is null ? "disappeared" : status.State.ToString().ToLowerInvariant())}{(status?.Reason is { } r ? ": " + r : "")}",
                });
                return;
            }

            if (status.State == EvaluationState.Finished)
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(2), time, ct);
        }

        var comparison = Reports.Compare(suite, cases, (e.ToolId, e.BaseVersion), (e.ToolId, e.CandidateVersion!), "dev");
        var gate = Improvement.Gate(comparison, suite.GateCatchRateGain, suite.GateFalseAlarmDrop);
        Update(id, x => x with { State = ExperimentState.Gated, Gate = gate, Comparison = comparison });
    }

    private async Task<Experiment> ImproveAsync(Experiment e, Suite suite, IReadOnlyList<EvaluationCase> cases, ClaudeCredential? credential, CancellationToken ct)
    {
        List<ToolFileDto> files;
        Guid baseId;
        string[] taken;
        string improverVersion;
        using (var scope = scopes.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
            var live = await db.ToolVersions.AsNoTracking().SingleAsync(v => v.ToolId == e.ToolId && v.Version == e.BaseVersion, ct);
            (files, baseId) = (ToolPublisher.Files(live), live.Id);
            taken = await db.ToolVersions.Where(v => v.ToolId == e.ToolId).Select(v => v.Version).ToArrayAsync(ct);
            improverVersion = await db.ToolVersions.Where(v => v.ToolId == ImproverId && v.Status == ToolVersionStatus.Live).Select(v => v.Version).SingleAsync(ct);
        }

        var oldSkill = files.Single(f => f.Path == "SKILL.md").Content;
        var work = Path.Combine(Path.GetTempPath(), "mcc-experiments", e.Id.ToString("N")[..16]);
        Directory.CreateDirectory(work);
        try
        {
            var examples = await Improvement.ExamplesAsync(suite, cases, e.ToolId, e.BaseVersion, Reports.Seed + e.Round, Path.Combine(work, "cases"), ct);
            // Earlier rounds from the same live version that weren't accepted: the improver builds on them (ADR-0010 revisions).
            var previous = _experiments.Values
                .Where(x => x.Id != e.Id && x.Suite == e.Suite && x.Model == e.Model && x.ToolId == e.ToolId && x.BaseVersion == e.BaseVersion
                    && x.Kind == ExperimentKind.Improver && x.State is ExperimentState.Gated or ExperimentState.Rejected
                    && x.NewSkill is not null && x.Comparison is not null && x.CandidateVersion is not null && x.Improver is not null)
                .OrderBy(x => x.Round)
                .Select(x => new PreviousAttempt(x.Round, x.CandidateVersion!, x.NewSkill!, [.. x.Improver!.Changes.Select(c => (c.What, c.Why))], x.Comparison!))
                .ToList();
            var prompt = Improvement.Prompt(oldSkill, examples, previous);
            Directory.CreateDirectory(Path.GetDirectoryName(PromptPath(e))!);
            await File.WriteAllTextAsync(PromptPath(e), prompt, ct);

            var shown = new ImproverRun(ImproverId, improverVersion, null, examples.Misses.Count, examples.MissesAvailable, examples.FalseAlarms.Count,
                examples.FalseAlarmsAvailable, [.. examples.Misses.Select(m => m.CaseId).Concat(examples.FalseAlarms.Select(a => a.CaseId)).Distinct()],
                null, [], [], null);
            e = Update(e.Id, x => x with { OldSkill = oldSkill, Improver = shown });

            // The improver runs in an empty folder: everything it needs is in the task.
            var folder = Path.Combine(work, "improver");
            Directory.CreateDirectory(folder);
            var runner = new PipelineRunner(new DatabaseToolSource(scopes), adapters.Create(credential, folder), new DatabaseTelemetrySink(scopes, logger));
            var result = await runner.RunAsync(new RunRequest
            {
                Pipeline = ImproverPipeline(new ToolReference(ImproverId, improverVersion)),
                RepositoryPath = folder,
                Task = prompt,
                Trigger = "experiment",
                Actor = "experiment",
            }, ct);
            var run = result.ToolRuns.FirstOrDefault();
            if (run is null || !run.ValidOutput || run.Output is null)
            {
                return Update(e.Id, x => x with
                {
                    State = ExperimentState.Failed,
                    Improver = shown with { RunId = result.RunId, CostUsd = run?.Usage?.CostUsd },
                    Error = $"the improver gave no usable answer: {result.Error ?? string.Join("; ", run?.Errors ?? ["it didn't run"])}",
                });
            }

            await File.WriteAllTextAsync(Path.Combine(Folder, e.Suite, e.Model, $"{e.Id}.improver.json"), run.Output, ct);
            var answer = JsonSerializer.Deserialize<ImproverAnswer>(run.Output, Json)!;
            var problems = Improvement.CheckRules(oldSkill, answer.SkillMd, examples, suite.Repositories.Keys);
            var improver = shown with
            {
                RunId = result.RunId, Summary = answer.Summary, Changes = [.. answer.Changes.Select(c => new ExperimentChange(c.What, c.Why))],
                RuleProblems = problems, CostUsd = run.Usage?.CostUsd,
            };
            if (problems.Count > 0)
            {
                return Update(e.Id, x => x with
                {
                    State = ExperimentState.Failed, NewSkill = answer.SkillMd, Improver = improver,
                    Error = "the proposal broke the improver's rules, so it wasn't saved: " + string.Join("; ", problems),
                });
            }

            // The candidate: the live version's files with the new SKILL.md and the next minor version.
            var version = Improvement.NextVersion(e.BaseVersion, taken);
            var candidateFiles = files.Select(f => f.Path switch
            {
                "SKILL.md" => f with { Content = answer.SkillMd },
                "tool.yaml" => f with { Content = Improvement.WithVersion(f.Content, version) },
                _ => f,
            }).ToList();
            ToolVersionChange saved;
            using (var scope = scopes.CreateScope())
            {
                var editor = scope.ServiceProvider.GetRequiredService<ToolEditor>();
                saved = await editor.SaveCandidateAsync(e.ToolId, new SaveCandidateRequest(candidateFiles, baseId), ct, ToolVersionSource.Proposal);
            }

            return Update(e.Id, x => x with { NewSkill = answer.SkillMd, Improver = improver, CandidateVersion = saved.Version, CandidateVersionId = saved.VersionId });
        }
        finally
        {
            try
            {
                CaseWorkspace.Delete(work);
            }
            catch (IOException)
            {
                // A temp folder.
            }
            catch (UnauthorizedAccessException)
            {
                // Likewise.
            }
        }
    }

    private Pipeline ImproverPipeline(ToolReference improver) => new()
    {
        Name = "improve",
        Description = "The improvement loop's improver (milestone 7).",
        Modes = [RunMode.Local],
        Adapter = Adapter,
        Input = new PipelineInput(InputNeed.Required, InputNeed.None),
        Track = null,
        Workspace = WorkspaceMode.InPlace,
        Cars = [new Car("improve", Relation.Independent, null, [new Step([new StepTool(improver, Relation.Independent, null)])])],
        Outputs = [],
    };

    private sealed record ImproverAnswer(string SkillMd, IReadOnlyList<ImproverAnswerChange> Changes, string Summary);

    private sealed record ImproverAnswerChange(string What, string Why);

    private string PromptPath(Experiment e) => Path.Combine(Folder, e.Suite, e.Model, $"{e.Id}.prompt.md");

    private Experiment Update(Guid id, Func<Experiment, Experiment> change) => Save(change(_experiments[id]) with { UpdatedAt = time.GetUtcNow() });

    private Experiment Save(Experiment e)
    {
        _experiments[e.Id] = e;
        var dir = Path.Combine(Folder, e.Suite, e.Model);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{e.Id}.json"), JsonSerializer.Serialize(e, Json));
        return e;
    }

    /// <summary>Reads the experiments kept on disk, once. Rounds that were going when the API stopped are marked failed.</summary>
    private void Load()
    {
        lock (_loadGate)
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

            foreach (var file in Directory.EnumerateFiles(Folder, "*.json", SearchOption.AllDirectories).Where(f => !f.EndsWith(".improver.json", StringComparison.Ordinal)))
            {
                try
                {
                    var e = JsonSerializer.Deserialize<Experiment>(File.ReadAllText(file), Json);
                    if (e is null)
                    {
                        continue;
                    }

                    _experiments[e.Id] = e.State is ExperimentState.Queued or ExperimentState.Improving or ExperimentState.Evaluating
                        ? e with { State = ExperimentState.Failed, Error = "the API stopped while this round was going; start a new round" }
                        : e;
                }
                catch (JsonException ex)
                {
                    logger.LogWarning(ex, "Couldn't read the experiment {File}", file);
                }
            }
        }
    }

    private static PublishException Refused(string message, string? field = null) =>
        new(message, field is null ? [] : [new ValidationError(field, message)]);

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(ResultStore.Json) { WriteIndented = true };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
