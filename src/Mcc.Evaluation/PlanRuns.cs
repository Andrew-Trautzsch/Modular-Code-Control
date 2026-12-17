using System.Text.RegularExpressions;
using Mcc.Core;

namespace Mcc.Evaluation;

/// <summary>What the loop needs to know about one finished run, whatever kind it is.</summary>
/// <param name="Failed">The run counts as failed in the progress (it's still kept).</param>
/// <param name="ServiceError">Claude's service failed, not the run itself: it's tried again and never kept.</param>
public sealed record RunSummary(bool Failed, bool ServiceError, long? InputTokens, long? OutputTokens, decimal? CostUsd, PlanUsage? PlanUsage);

/// <summary>When to stop for the plan's usage, and how many runs go at once.</summary>
public sealed record RunLimits(double PauseAtFiveHour = 0.9, double PauseAtSevenDay = 0.9, int Concurrency = 1);

/// <summary>
/// Runs many agent runs with one Claude account, in parallel, within the plan's limits. Shared by the planted-bug
/// evaluation (ADR-0010) and guided improvement (ADR-0011):
/// <list type="bullet">
/// <item>every finished run is kept at once, so stopping loses at most the runs in progress;</item>
/// <item>a run the plan refused isn't kept (it never reached the tool), and no new run starts;</item>
/// <item>no new run starts once the plan is fuller than the thresholds;</item>
/// <item>a run that failed because of Claude's service is tried again, and left for later if it keeps failing.</item>
/// </list>
/// </summary>
public static partial class PlanRuns
{
    /// <summary>How long to wait before continuing runs that kept hitting service errors.</summary>
    public static readonly TimeSpan DeferredWait = TimeSpan.FromMinutes(10);

    /// <summary>How long to wait before each new try after a service error.</summary>
    public static readonly IReadOnlyList<TimeSpan> DefaultRetryDelays = [TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(180)];

    /// <summary>
    /// Whether errors say Claude's service failed rather than the run: overloaded (529), rate limited (429), a server
    /// error, a timeout, or a lost connection.
    /// </summary>
    public static bool IsServiceError(IEnumerable<string> errors) => errors.Any(e => ServiceError().IsMatch(e));

    /// <param name="pending">The runs still to do, in order.</param>
    /// <param name="start">The progress before them (its total, and what was already done).</param>
    /// <param name="describe">A run in a few words, for the progress.</param>
    /// <param name="run">Does one run.</param>
    /// <param name="summarize">What the loop needs to know about a result.</param>
    /// <param name="keep">Saves a result. Called for one run at a time.</param>
    public static async Task<EvaluationOutcome> RunAsync<TItem, TResult>(
        IReadOnlyList<TItem> pending, EvaluationProgress start, RunLimits limits, Func<TItem, string> describe,
        Func<TItem, CancellationToken, Task<TResult>> run, Func<TResult, RunSummary> summarize, Action<TResult> keep,
        Action<EvaluationProgress>? report, IReadOnlyList<TimeSpan>? retryDelays, CancellationToken ct)
        where TResult : class
    {
        var progress = start;

        // Everything shared is updated under the lock. Once a run says the plan is full or past a threshold, no new run
        // starts; the ones already going finish and are kept.
        var gate = new Lock();
        var inFlight = new List<string>();
        EvaluationOutcome? stop = null;
        var deferred = 0;
        await Parallel.ForEachAsync(pending, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, limits.Concurrency), CancellationToken = ct }, async (item, token) =>
        {
            var current = describe(item);
            lock (gate)
            {
                if (stop is not null)
                {
                    return;
                }

                inFlight.Add(current);
                report?.Invoke(progress with { Current = string.Join(", ", inFlight) });
            }

            var result = await WithRetriesAsync(item, run, summarize, retryDelays ?? DefaultRetryDelays, token);
            lock (gate)
            {
                inFlight.Remove(current);
                if (result is null)
                {
                    // Claude's service kept failing (overloaded, rate limited): not the tool's fault, so not kept.
                    deferred++;
                    return;
                }

                var summary = summarize(result);
                if (summary.PlanUsage is { LimitReached: true } refused)
                {
                    stop ??= new EvaluationOutcome(progress with { PlanUsage = refused, Current = null }, false, refused.ResetsAt,
                        "the Claude plan's usage limit was reached; the refused run wasn't recorded and runs again on continuing");
                    return;
                }

                keep(result);
                progress = progress with
                {
                    Done = progress.Done + 1,
                    Failed = progress.Failed + (summary.Failed ? 1 : 0),
                    InputTokens = progress.InputTokens + (summary.InputTokens ?? 0),
                    OutputTokens = progress.OutputTokens + (summary.OutputTokens ?? 0),
                    CostUsd = progress.CostUsd + (summary.CostUsd ?? 0),
                    PlanUsage = summary.PlanUsage ?? progress.PlanUsage,
                    Current = inFlight.Count == 0 ? null : string.Join(", ", inFlight),
                };
                report?.Invoke(progress);

                if (stop is null && summary.PlanUsage is { } usage && progress.Done < progress.Total)
                {
                    if (usage.FiveHour >= limits.PauseAtFiveHour)
                    {
                        stop = new EvaluationOutcome(progress, false, usage.FiveHourResetsAt,
                            $"the plan's 5-hour window is {usage.FiveHour:P0} used (pausing at {limits.PauseAtFiveHour:P0})");
                    }
                    else if (usage.SevenDay >= limits.PauseAtSevenDay)
                    {
                        stop = new EvaluationOutcome(progress, false, usage.SevenDayResetsAt,
                            $"the plan's weekly window is {usage.SevenDay:P0} used (pausing at {limits.PauseAtSevenDay:P0})");
                    }
                }
            }
        });

        progress = progress with { Current = null };
        if (stop is not null)
        {
            // Runs that finished after the pause was decided are counted too.
            return stop with { Progress = progress with { PlanUsage = stop.Progress.PlanUsage ?? progress.PlanUsage } };
        }

        if (deferred > 0)
        {
            return new EvaluationOutcome(progress, false, DateTimeOffset.UtcNow.Add(DeferredWait),
                $"{deferred} run(s) kept failing with Claude service errors (overloaded or rate limited); they weren't recorded and run again on continuing");
        }

        return new EvaluationOutcome(progress, true, null, null);
    }

    /// <summary>One run, tried again after service errors; null when every try failed that way.</summary>
    private static async Task<TResult?> WithRetriesAsync<TItem, TResult>(
        TItem item, Func<TItem, CancellationToken, Task<TResult>> run, Func<TResult, RunSummary> summarize, IReadOnlyList<TimeSpan> delays, CancellationToken ct)
        where TResult : class
    {
        for (var attempt = 0; ; attempt++)
        {
            var result = await run(item, ct);
            if (!summarize(result).ServiceError)
            {
                return result;
            }

            if (attempt >= delays.Count)
            {
                return null;
            }

            await Task.Delay(delays[attempt], ct);
        }
    }

    [GeneratedRegex(@"API Error: (?:408|429|5\d\d)\b|API Error: (?:Connection error|Request timed out)|overloaded_error|rate_limit_error|\bOverloaded\b", RegexOptions.IgnoreCase)]
    private static partial Regex ServiceError();
}
