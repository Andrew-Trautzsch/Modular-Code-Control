namespace Mcc.Core;

/// <summary>How an instance is running: triggered by repository events, or invoked locally from the CLI.</summary>
public enum RunMode
{
    Repo,
    Local,
}

/// <summary>
/// Write actions the pipeline may perform with a tool's results. Agents never write directly; an output
/// runs only if both the tool manifest and the instance config declare it.
/// </summary>
public enum ApprovedOutput
{
    /// <summary>Inline review comment on a diff line.</summary>
    PrReviewComment,

    /// <summary>One summary comment on the PR, used for findings outside the diff.</summary>
    PrSummaryComment,

    /// <summary>Pass/fail commit status, used by gates.</summary>
    CommitStatus,
}

/// <summary>How an agent run ended, as reported by the adapter.</summary>
public enum ToolExitStatus
{
    Ok,
    Timeout,
    Error,
}

/// <summary>
/// Token and cost usage for an agent run. Every field is optional: some runtimes don't report usage, and
/// cost from a subscription login is an estimate. Features must work when this is missing.
/// </summary>
public sealed record Usage(long? InputTokens = null, long? OutputTokens = null, decimal? CostUsd = null)
{
    /// <summary>
    /// Totals several usages. A field is only totalled if every input reports it; otherwise it is null,
    /// so a partial sum is never shown as if it were the full cost.
    /// </summary>
    public static Usage? Sum(IReadOnlyCollection<Usage?> usages)
    {
        if (usages.Count == 0 || usages.All(u => u is null))
        {
            return null;
        }

        return new Usage(
            usages.All(u => u?.InputTokens is not null) ? usages.Sum(u => u!.InputTokens!.Value) : null,
            usages.All(u => u?.OutputTokens is not null) ? usages.Sum(u => u!.OutputTokens!.Value) : null,
            usages.All(u => u?.CostUsd is not null) ? usages.Sum(u => u!.CostUsd!.Value) : null);
    }
}
