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
public sealed record EvaluationPlan(
    Suite Suite, string ToolId, string ToolVersion, IReadOnlyList<string> Groups, double PauseAtFiveHour = 0.9, double PauseAtSevenDay = 0.9);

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
public sealed class Evaluator(IToolSource tools, Func<string, AdapterRegistry> adapters, ITelemetrySink telemetry, string workDirectory, string adapter = "claude-code")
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
        foreach (var (c, variant, repeat) in work)
        {
            ct.ThrowIfCancellationRequested();
            var key = EvaluationRecord.RunKey(variant, variant == CaseVariant.Bugged ? c.CaseId : c.HostCommit, repeat);
            if (done.Contains(key))
            {
                progress = progress with { Done = progress.Done + 1, Skipped = progress.Skipped + 1 };
                report?.Invoke(progress);
                continue;
            }

            var current = variant == CaseVariant.Bugged ? $"{c.CaseId} (repeat {repeat})" : $"{c.Repo} {c.HostCommit[..8]} without the bug (repeat {repeat})";
            report?.Invoke(progress with { Current = current });
            var record = await RunOneAsync(suite, pipeline, tool, c, variant, repeat, ct);
            if (record.PlanUsage is { LimitReached: true } refused)
            {
                return new EvaluationOutcome(progress with { PlanUsage = refused, Current = null }, false, refused.ResetsAt,
                    "the Claude plan's usage limit was reached; the refused run wasn't recorded and runs again on continuing");
            }

            store.Append(record);
            progress = progress with
            {
                Done = progress.Done + 1,
                Failed = progress.Failed + (record.Succeeded ? 0 : 1),
                InputTokens = progress.InputTokens + (record.InputTokens ?? 0),
                OutputTokens = progress.OutputTokens + (record.OutputTokens ?? 0),
                CostUsd = progress.CostUsd + (record.CostUsd ?? 0),
                PlanUsage = record.PlanUsage ?? progress.PlanUsage,
                Current = null,
            };
            report?.Invoke(progress);

            if (record.PlanUsage is { } usage && progress.Done < progress.Total)
            {
                if (usage.FiveHour >= plan.PauseAtFiveHour)
                {
                    return new EvaluationOutcome(progress, false, usage.FiveHourResetsAt, $"the plan's 5-hour window is {usage.FiveHour:P0} used (pausing at {plan.PauseAtFiveHour:P0})");
                }

                if (usage.SevenDay >= plan.PauseAtSevenDay)
                {
                    return new EvaluationOutcome(progress, false, usage.SevenDayResetsAt, $"the plan's weekly window is {usage.SevenDay:P0} used (pausing at {plan.PauseAtSevenDay:P0})");
                }
            }
        }

        return new EvaluationOutcome(progress, true, null, null);
    }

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
