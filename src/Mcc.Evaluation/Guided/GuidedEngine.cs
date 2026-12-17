using System.Text.Json;
using Mcc.Adapters;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Core.Tools;
using Mcc.Runner.Execution;
using Mcc.Runner.Telemetry;

namespace Mcc.Evaluation.Guided;

/// <summary>A tool version to score on some tests, always in the same setup (ADR-0011 §3).</summary>
/// <param name="Model">The session's model: the tool's own, or Haiku.</param>
/// <param name="Judge">The test judge, at an exact version.</param>
public sealed record GuidedScorePlan(
    string ToolId, string ToolVersion, IReadOnlyList<GuidedTest> Tests, string Model, ToolReference Judge, RunLimits Limits);

/// <summary>What one of MCC's own agents (test writer, improver, judge) answered.</summary>
/// <param name="Output">Its JSON, valid against its schema; null when it gave no usable answer.</param>
public sealed record AgentAnswer(Guid RunId, string? Output, string? Problem, bool ServiceError, Usage? Usage, PlanUsage? PlanUsage);

/// <summary>
/// Runs guided improvement's tests (ADR-0011 §3–4): the tool on each test, then the checks and the judge on each
/// answer. Everything is saved as it finishes, and what's already saved is never run again.
/// </summary>
public sealed class GuidedEngine(
    IToolSource tools, Func<string, AdapterRegistry> adapters, ITelemetrySink telemetry, string workDirectory, string adapter = "claude-code",
    IReadOnlyList<TimeSpan>? retryDelays = null)
{
    public const string DefaultModel = "haiku";

    /// <summary>How often the judge is asked again after an answer that can't be used.</summary>
    private const int JudgeTries = 3;

    /// <summary>The model a session runs a tool with.</summary>
    public static string ModelFor(ToolManifest tool) => string.IsNullOrWhiteSpace(tool.Model) ? DefaultModel : tool.Model;

    /// <summary>Runs and judges what's missing of a version's runs on the tests. Run it again to continue after a pause.</summary>
    /// <exception cref="EvaluationException">It can't be scored: the tool can't be loaded, or the judge gives no usable verdict.</exception>
    public async Task<EvaluationOutcome> ScoreAsync(GuidedScorePlan plan, GuidedStore store, Action<EvaluationProgress>? report, CancellationToken ct)
    {
        var resolved = await tools.ResolveAsync(plan.ToolId, plan.ToolVersion, ct);
        if (!resolved.IsValid)
        {
            throw new EvaluationException($"{plan.ToolId} {plan.ToolVersion} can't be run: {string.Join("; ", resolved.Errors.Select(e => e.Message))}");
        }

        var tool = resolved.Package!;
        var work = plan.Tests.SelectMany(t => Enumerable.Range(1, GuidedScoring.Repeats).Select(r => (Test: t, Repeat: r))).ToList();
        string Key((GuidedTest Test, int Repeat) item) => GuidedAnswer.KeyOf(tool.Manifest.Version, tool.ContentHash, item.Test.Id, item.Repeat);

        // Each run counts twice in the progress: its answer, and its verdict.
        var answered = store.Answers().Select(a => a.Key).ToHashSet(StringComparer.Ordinal);
        var judged = store.Verdicts().Select(v => v.AnswerKey).ToHashSet(StringComparer.Ordinal);
        var done = work.Count(i => answered.Contains(Key(i))) + work.Count(i => judged.Contains(Key(i)));
        var start = new EvaluationProgress(work.Count * 2, done, done, 0, 0, 0, 0, null, null);
        report?.Invoke(start);

        var pipeline = Pipeline(tool.Manifest, plan.Model);
        var answers = await PlanRuns.RunAsync(
            [.. work.Where(i => !answered.Contains(Key(i)))], start, plan.Limits,
            i => $"{i.Test.Id} (run {i.Repeat})",
            (i, token) => AnswerAsync(pipeline, tool, i.Test, i.Repeat, token),
            a => new RunSummary(!a.Succeeded, !a.Succeeded && a.PlanUsage is not { LimitReached: true } && PlanRuns.IsServiceError(a.Errors),
                a.InputTokens, a.OutputTokens, a.CostUsd, a.PlanUsage),
            store.Append, report, retryDelays, ct);
        if (!answers.Finished)
        {
            return answers;
        }

        var wanted = work.Select(Key).ToHashSet(StringComparer.Ordinal);
        return await JudgeMissingAsync(
            plan.Judge, plan.Tests, [.. store.Answers().Where(a => wanted.Contains(a.Key))], store, plan.Limits, answers.Progress, report, ct);
    }

    /// <summary>Judges answers that already exist, without running the tool. Verdicts already in the store are kept.</summary>
    public Task<EvaluationOutcome> JudgeAsync(
        ToolReference judge, IReadOnlyList<GuidedTest> tests, IReadOnlyList<GuidedAnswer> answers, GuidedStore store, RunLimits limits,
        Action<EvaluationProgress>? report, CancellationToken ct)
    {
        var judged = store.Verdicts().Select(v => v.AnswerKey).ToHashSet(StringComparer.Ordinal);
        var done = answers.Count(a => judged.Contains(a.Key));
        return JudgeMissingAsync(judge, tests, answers, store, limits, new EvaluationProgress(answers.Count, done, done, 0, 0, 0, 0, null, null), report, ct);
    }

    private async Task<EvaluationOutcome> JudgeMissingAsync(
        ToolReference judge, IReadOnlyList<GuidedTest> tests, IReadOnlyList<GuidedAnswer> answers, GuidedStore store, RunLimits limits,
        EvaluationProgress start, Action<EvaluationProgress>? report, CancellationToken ct)
    {
        var byId = tests.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var judged = store.Verdicts().Select(v => v.AnswerKey).ToHashSet(StringComparer.Ordinal);
        return await PlanRuns.RunAsync(
            [.. answers.Where(a => !judged.Contains(a.Key)).DistinctBy(a => a.Key)], start, limits,
            a => $"judging {a.TestId} (run {a.Repeat})",
            (a, token) => JudgeAsync(judge, byId[a.TestId], a, token),
            j => new RunSummary(false, j.ServiceError, j.Verdict.InputTokens, j.Verdict.OutputTokens, j.Verdict.CostUsd, j.Verdict.PlanUsage),
            j => store.Append(j.Verdict), report, retryDelays, ct);
    }

    /// <summary>Asks one of MCC's own agents. It runs in an empty folder: everything it may know is in the task.</summary>
    public async Task<AgentAnswer> AskAsync(ToolReference agent, string task, CancellationToken ct)
    {
        var folder = NewFolder();
        Directory.CreateDirectory(folder);
        try
        {
            var result = await new PipelineRunner(tools, adapters(folder), telemetry).RunAsync(new RunRequest
            {
                Pipeline = new Pipeline
                {
                    Name = agent.Id,
                    Description = "Part of MCC's guided improvement (ADR-0011).",
                    Modes = [RunMode.Local],
                    Adapter = adapter,
                    Input = new PipelineInput(InputNeed.Required, InputNeed.None),
                    Track = null,
                    Workspace = WorkspaceMode.InPlace,
                    Cars = [new Car(agent.Id, Relation.Independent, null, [new Step([new StepTool(agent, Relation.Independent, null)])])],
                    Outputs = [],
                },
                RepositoryPath = folder,
                Task = task,
                Trigger = "improvement",
                Actor = "improvement",
            }, ct);
            if (result.ToolRuns.Count == 0)
            {
                throw new EvaluationException($"{agent.Id} didn't run: {WhyNot(result)}");
            }

            var run = result.ToolRuns[0];
            return run.Succeeded && run.Output is not null
                ? new AgentAnswer(result.RunId, run.Output, null, false, run.Usage, run.PlanUsage)
                : new AgentAnswer(result.RunId, null, run.Errors.Count > 0 ? string.Join("; ", run.Errors) : "it gave no answer",
                    run.PlanUsage is not { LimitReached: true } && PlanRuns.IsServiceError(run.Errors), run.Usage, run.PlanUsage);
        }
        finally
        {
            Delete(folder);
        }
    }

    /// <summary>
    /// How a version did on the practice tests, for the improver. Final-check tests are left out here, whatever is
    /// passed in, so they can't reach its prompt.
    /// </summary>
    public static IReadOnlyList<PracticeOutcome> PracticeOutcomes(
        IReadOnlyList<GuidedTest> tests, IReadOnlyDictionary<string, TestGroup> groups, string version, string contentHash,
        IReadOnlyList<GuidedAnswer> answers, IReadOnlyList<GuidedVerdict> verdicts)
    {
        var practice = tests.Where(t => groups.TryGetValue(t.Id, out var g) && g == TestGroup.Practice).ToList();
        var scores = GuidedScoring.Score(practice, version, contentHash, verdicts, []).ToDictionary(s => s.TestId, StringComparer.Ordinal);
        var answersByKey = answers.DistinctBy(a => a.Key).ToDictionary(a => a.Key, StringComparer.Ordinal);
        var verdictsByKey = verdicts.GroupBy(v => v.AnswerKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var outcomes = new List<PracticeOutcome>();
        foreach (var test in practice.Where(t => scores.ContainsKey(t.Id)))
        {
            var runs = Enumerable.Range(1, GuidedScoring.Repeats).Select(r => GuidedAnswer.KeyOf(version, contentHash, test.Id, r)).ToList();
            var failed = new List<FailedExpectation>();
            foreach (var e in test.Expectations)
            {
                var results = runs.Select(k => verdictsByKey[k].Results.Single(r => r.Id == e.Id)).ToList();
                if (results.FirstOrDefault(r => !r.Passed) is { } first)
                {
                    failed.Add(new FailedExpectation(e, first.Reason, results.Count(r => !r.Passed), results.Count));
                }
            }

            // The first run that failed something, so the answer shown matches a reason shown.
            var shown = runs.FirstOrDefault(k => verdictsByKey[k].Results.Any(r => !r.Passed));
            var answer = shown is null ? null : answersByKey.GetValueOrDefault(shown);
            outcomes.Add(new PracticeOutcome(test, scores[test.Id].Score, failed, answer?.Output, answer?.Diff));
        }

        return outcomes;
    }

    /// <summary>The fixed pipeline every version runs in: only the tool, with no track.</summary>
    private Pipeline Pipeline(ToolManifest tool, string model) => new()
    {
        Name = "improve-" + tool.Id,
        Description = "One test of MCC's guided improvement (ADR-0011).",
        Modes = [RunMode.Local],
        Adapter = adapter,
        Input = new PipelineInput(
            GuidedTestRules.TakesTask(tool) ? InputNeed.Required : InputNeed.None,
            GuidedTestRules.TakesChange(tool) ? InputNeed.Required : InputNeed.None),
        Track = null,
        Workspace = WorkspaceMode.InPlace,
        Cars = [new Car("run", Relation.Independent, null, [new Step([new StepTool(new ToolReference(tool.Id, tool.Version), Relation.Independent, model)])])],
        Outputs = [],
    };

    private async Task<GuidedAnswer> AnswerAsync(Pipeline pipeline, ToolPackage tool, GuidedTest test, int repeat, CancellationToken ct)
    {
        var folder = NewFolder();
        var startedAt = DateTimeOffset.UtcNow;
        try
        {
            await TestFolder.CreateAsync(test, folder, ct);
            var result = await new PipelineRunner(tools, adapters(folder), telemetry).RunAsync(new RunRequest
            {
                Pipeline = pipeline,
                RepositoryPath = folder,
                Task = pipeline.Input.Task == InputNeed.None ? null : test.Task,
                Trigger = "improvement",
                Actor = "improvement",
            }, ct);
            if (result.ToolRuns.Count == 0)
            {
                // Nothing reached the tool: a problem with the test or the setup, not the tool.
                throw new EvaluationException($"{tool.Id} didn't run on test {test.Id}: {WhyNot(result)}");
            }

            var run = result.ToolRuns[0];
            return new GuidedAnswer
            {
                ToolId = tool.Id, ToolVersion = tool.Manifest.Version, ToolContentHash = tool.ContentHash, TestId = test.Id, Repeat = repeat,
                RunId = result.RunId, StartedAt = startedAt, DurationMs = run.DurationMs, ExitStatus = run.ExitStatus, ValidOutput = run.ValidOutput,
                Errors = run.Errors, Model = run.Model, RuntimeVersion = run.RuntimeVersion, InputTokens = run.Usage?.InputTokens,
                OutputTokens = run.Usage?.OutputTokens, CostUsd = run.Usage?.CostUsd, PlanUsage = run.PlanUsage, Output = run.Output,
                ChangedFiles = [.. (result.Changes?.Files ?? []).Select(f => f.Path)], Diff = result.Changes?.Diff,
            };
        }
        finally
        {
            Delete(folder);
        }
    }

    private sealed record Judged(GuidedVerdict Verdict, bool ServiceError = false);

    private async Task<Judged> JudgeAsync(ToolReference judge, GuidedTest test, GuidedAnswer answer, CancellationToken ct)
    {
        if (!answer.Succeeded || answer.Output is null)
        {
            var why = answer.Errors.Count > 0 ? string.Join("; ", answer.Errors) : "it ended without one";
            return new Judged(new GuidedVerdict(answer.Key, test.Id,
                [.. test.Expectations.Select(e => new ExpectationResult(e.Id, false, "nothing found", $"The tool gave no usable answer: {why}", true))],
                null, [], null, null, null, null));
        }

        var results = new Dictionary<string, ExpectationResult>(StringComparer.Ordinal);
        foreach (var e in test.Expectations.Where(e => e.Check != ExpectationCheck.Judge))
        {
            var (passed, evidence) = CodeChecks.Check(e, answer.Output, answer.ChangedFiles);
            results[e.Id] = new ExpectationResult(e.Id, passed, evidence, "Checked by code.", true);
        }

        var asked = test.Expectations.Where(e => e.Check == ExpectationCheck.Judge).Select(e => e.Id).ToList();
        var runs = new List<Guid>();
        long input = 0, output = 0;
        decimal cost = 0;
        PlanUsage? plan = null;
        GuidedVerdict Verdict() => new(answer.Key, test.Id, [.. test.Expectations.Where(e => results.ContainsKey(e.Id)).Select(e => results[e.Id])],
            asked.Count == 0 ? null : judge.Version, runs, runs.Count == 0 ? null : input, runs.Count == 0 ? null : output, runs.Count == 0 ? null : cost, plan);
        if (asked.Count == 0)
        {
            return new Judged(Verdict());
        }

        var prompt = GuidedPrompts.Judge(test, answer.Output, answer.Diff);
        var problem = "";
        for (var i = 0; i < JudgeTries; i++)
        {
            var reply = await AskAsync(judge, prompt, ct);
            runs.Add(reply.RunId);
            input += reply.Usage?.InputTokens ?? 0;
            output += reply.Usage?.OutputTokens ?? 0;
            cost += reply.Usage?.CostUsd ?? 0;
            plan = reply.PlanUsage ?? plan;
            if (reply.ServiceError || reply.PlanUsage is { LimitReached: true })
            {
                return new Judged(Verdict(), reply.ServiceError);
            }

            if (reply.Output is null)
            {
                problem = reply.Problem!;
                continue;
            }

            var given = JsonSerializer.Deserialize<JudgeAnswer>(reply.Output, ResultStore.Json)!.Results;
            if (asked.Any(id => given.Count(r => r.Id == id) != 1))
            {
                problem = "it didn't give one result for each expectation";
                continue;
            }

            foreach (var r in given.Where(r => asked.Contains(r.Id)))
            {
                results[r.Id] = new ExpectationResult(r.Id, r.Passed, r.Evidence, r.Reason, false);
            }

            return new Judged(Verdict());
        }

        // A verdict nobody gave can't be guessed, and it isn't the tool's failure.
        throw new EvaluationException($"the judge gave no usable verdict on test {test.Id} in {JudgeTries} tries: {problem}");
    }

    private sealed record JudgeAnswer(IReadOnlyList<JudgeResult> Results);

    private sealed record JudgeResult(string Id, string Evidence, string Reason, bool Passed);

    private static string WhyNot(RunResult result) => result.Error ?? string.Join("; ", result.Skipped.Select(s => s.Detail));

    private string NewFolder() => Path.Combine(workDirectory, Guid.NewGuid().ToString("N")[..16]);

    private static void Delete(string folder)
    {
        try
        {
            CaseWorkspace.Delete(folder);
        }
        catch (IOException)
        {
            // A temp folder; leaving it is harmless.
        }
        catch (UnauthorizedAccessException)
        {
            // Likewise.
        }
    }
}
