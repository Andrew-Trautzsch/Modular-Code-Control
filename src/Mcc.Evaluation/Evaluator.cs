using Mcc.Adapters;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Runner.Telemetry;
using Mcc.Core.Tools;
using Mcc.Runner.Execution;

namespace Mcc.Evaluation;

/// <summary>What to evaluate: a tool version (exact) on some of a suite's groups.</summary>
/// <param name="Groups">Which groups' cases to run, e.g. <c>calibration</c>, or <c>dev</c> and <c>heldout</c>.</param>
/// <param name="PauseAtFiveHour">Stop when the plan's 5-hour window is at least this full (0–1), and resume when it resets.</param>
/// <param name="PauseAtSevenDay">Likewise for the weekly window.</param>
/// <param name="Concurrency">How many runs go at once (1–8). Each has its own copy of the repository and its own agent.</param>
public sealed record EvaluationPlan(
    Suite Suite, string ToolId, string ToolVersion, IReadOnlyList<string> Groups, double PauseAtFiveHour = 0.9, double PauseAtSevenDay = 0.9, int Concurrency = 1);

/// <summary>Where an evaluation is, after each run.</summary>
public sealed record EvaluationProgress(
    int Total, int Done, int Skipped, int Failed, long InputTokens, long OutputTokens, decimal CostUsd, PlanUsage? PlanUsage, string? Current);

/// <summary>How an evaluation stopped.</summary>
/// <param name="PausedUntil">Set when it stopped for the plan's usage: run it again after this time to continue.</param>
public sealed record EvaluationOutcome(EvaluationProgress Progress, bool Finished, DateTimeOffset? PausedUntil, string? Reason);

/// <summary>
/// Runs a tool version on a suite's cases (ADR-0010): for each host commit, the clean variant once per repeat, then each
/// of its cases' bugged variant once per repeat, in the fixed evaluation pipeline. Every run is appended to the
/// results file as it finishes, so stopping loses at most the run in progress, and running again skips what's done.
/// A run the plan refused for its usage limit isn't recorded (it never reached the tool); the evaluation stops and
/// says when to continue. So does a run after which the plan is fuller than the plan's pause thresholds.
/// </summary>
public sealed class Evaluator(
    IToolSource tools, Func<string, AdapterRegistry> adapters, ITelemetrySink telemetry, string workDirectory, string adapter = "claude-code",
    IReadOnlyList<TimeSpan>? retryDelays = null)
{
    public async Task<EvaluationOutcome> RunAsync(EvaluationPlan plan, Action<EvaluationProgress>? report, CancellationToken ct)
    {
        var suite = plan.Suite;
        var cases = suite.LoadCases().Where(c => plan.Groups.Contains(c.Split)).OrderBy(c => c.SplitGroup, StringComparer.Ordinal).ThenBy(c => c.CaseId, StringComparer.Ordinal).ToList();
        var resolved = await tools.ResolveAsync(plan.ToolId, plan.ToolVersion, ct);
        if (!resolved.IsValid)
        {
            throw new EvaluationException($"{plan.ToolId} {plan.ToolVersion} can't be evaluated: {string.Join("; ", resolved.Errors.Select(e => e.Message))}");
        }

        var tool = resolved.Package!;
        var store = new ResultStore(suite.ResultsDirectory, tool.Manifest.Id, tool.Manifest.Version);
        var done = store.ReadAll().Where(r => r.ToolContentHash == tool.ContentHash).Select(r => r.Key).ToHashSet(StringComparer.Ordinal);
        var pipeline = EvaluationPipeline.Create(suite, new ToolReference(tool.Manifest.Id, tool.Manifest.Version), adapter);

        // The work, in order: per host commit, its clean runs, then its cases' bugged runs.
        var work = new List<(EvaluationCase Case, CaseVariant Variant, int Repeat)>();
        foreach (var host in cases.GroupBy(c => c.HostCommit))
        {
            // The suite's clean-run count, or else as often as the most-repeated case (a host commit's cases share a group).
            var cleanRepeats = suite.CleanRepeats ?? host.Max(c => suite.RepeatsFor(c.Split));
            var first = host.OrderByDescending(c => suite.RepeatsFor(c.Split)).First();
            for (var r = 1; r <= cleanRepeats; r++)
            {
                work.Add((first, CaseVariant.Clean, r));
            }

            foreach (var c in host)
            {
                for (var r = 1; r <= suite.RepeatsFor(c.Split); r++)
                {
                    work.Add((c, CaseVariant.Bugged, r));
                }
            }
        }

        var progress = new EvaluationProgress(work.Count, 0, 0, 0, 0, 0, 0, null, null);
        var pending = new List<(EvaluationCase Case, CaseVariant Variant, int Repeat)>();
        foreach (var item in work)
        {
            if (done.Contains(EvaluationRecord.RunKey(item.Variant, item.Variant == CaseVariant.Bugged ? item.Case.CaseId : item.Case.HostCommit, item.Repeat)))
            {
                progress = progress with { Done = progress.Done + 1, Skipped = progress.Skipped + 1 };
            }
            else
            {
                pending.Add(item);
            }
        }

        report?.Invoke(progress);

        return await PlanRuns.RunAsync(
            pending, progress, new RunLimits(plan.PauseAtFiveHour, plan.PauseAtSevenDay, plan.Concurrency),
            item => item.Variant == CaseVariant.Bugged
                ? $"{item.Case.CaseId} (repeat {item.Repeat})"
                : $"{item.Case.Repo} {item.Case.HostCommit[..8]} without the bug (repeat {item.Repeat})",
            (item, token) => RunOneAsync(suite, pipeline, tool, item.Case, item.Variant, item.Repeat, token),
            Summarize, store.Append, report, retryDelays, ct);
    }

    /// <summary>A run that hit a Claude service error says nothing about the tool, so it's tried again, not recorded.</summary>
    private static RunSummary Summarize(EvaluationRecord record) => new(
        !record.Succeeded,
        !record.Succeeded && record.PlanUsage is not { LimitReached: true } && PlanRuns.IsServiceError(record.Errors),
        record.InputTokens, record.OutputTokens, record.CostUsd, record.PlanUsage);

    private async Task<EvaluationRecord> RunOneAsync(Suite suite, Pipeline pipeline, ToolPackage tool, EvaluationCase c, CaseVariant variant, int repeat, CancellationToken ct)
    {
        var folder = Path.Combine(workDirectory, Guid.NewGuid().ToString("N")[..16]);
        var startedAt = DateTimeOffset.UtcNow;
        try
        {
            await CaseWorkspace.CreateAsync(suite.ReposDirectory, c, variant, folder, ct);
            var runner = new PipelineRunner(tools, adapters(folder), telemetry);
            var result = await runner.RunAsync(new RunRequest
            {
                Pipeline = pipeline,
                Mode = RunMode.Local,
                RepositoryPath = folder,
                BaseRef = c.BaseCommit,
                Trigger = "evaluation",
                Actor = "evaluation",
            }, ct);

            if (result.ToolRuns.Count == 0)
            {
                // Nothing reached the tool (e.g. the track couldn't be resolved): a problem with the setup, not the tool.
                throw new EvaluationException($"the evaluation pipeline didn't run {tool.Manifest.Id}: {result.Error ?? string.Join("; ", result.Skipped.Select(s => s.Detail))}");
            }

            var run = result.ToolRuns[0];
            return new EvaluationRecord
            {
                Suite = suite.Name, ToolId = tool.Manifest.Id, ToolVersion = tool.Manifest.Version, ToolContentHash = tool.ContentHash,
                Variant = variant, CaseId = variant == CaseVariant.Bugged ? c.CaseId : null, Repo = c.Repo, HostCommit = c.HostCommit,
                Split = c.Split, Repeat = repeat, RunId = result.RunId, StartedAt = startedAt, DurationMs = run.DurationMs,
                ExitStatus = run.ExitStatus, ValidOutput = run.ValidOutput, Errors = run.Errors, Model = run.Model, RuntimeVersion = run.RuntimeVersion,
                MccVersion = MccInfo.Version, InputTokens = run.Usage?.InputTokens, OutputTokens = run.Usage?.OutputTokens, CostUsd = run.Usage?.CostUsd,
                PlanUsage = run.PlanUsage, Output = run.Output,
                Findings = [.. result.Findings.Select(f => new RecordedFinding(f.FindingId.ToString(), f.File, f.LineStart, f.LineEnd,
                    f.Severity.ToString().ToLowerInvariant(), f.Category, f.Confidence, f.Title, f.Message))],
            };
        }
        finally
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
}
