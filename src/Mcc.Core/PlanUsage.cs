namespace Mcc.Core;

/// <summary>
/// How much of a subscription plan's usage limits are used, as the agent runtime last reported it (Claude Code's
/// <c>rate_limit_event</c>). Utilization is a share from 0 to 1. Every field is optional: API keys have no such limits,
/// and other runtimes don't report them.
/// </summary>
/// <param name="Status"><c>allowed</c>, <c>allowed_warning</c> (above a warning threshold), or <c>rejected</c> (the limit is reached).</param>
/// <param name="FiveHour">The share of the rolling 5-hour window used.</param>
/// <param name="SevenDay">The share of the weekly window used.</param>
public sealed record PlanUsage(
    string? Status = null,
    double? FiveHour = null,
    DateTimeOffset? FiveHourResetsAt = null,
    double? SevenDay = null,
    DateTimeOffset? SevenDayResetsAt = null)
{
    /// <summary>The plan refused the request: nothing more runs until a window resets.</summary>
    public bool LimitReached => Status == "rejected";

    /// <summary>When the limit that refused (or the fuller window) resets: the time to try again.</summary>
    public DateTimeOffset? ResetsAt =>
        (FiveHour ?? 0) >= (SevenDay ?? 0) ? FiveHourResetsAt ?? SevenDayResetsAt : SevenDayResetsAt ?? FiveHourResetsAt;
}
