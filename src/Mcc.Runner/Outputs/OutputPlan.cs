using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Tools;
using Mcc.Runner.Context;

namespace Mcc.Runner.Outputs;

/// <summary>A gate's result, to be published as a pass/fail commit status.</summary>
public sealed record GateStatus(ToolVersionRef Tool, Verdict Verdict, string Reason, IReadOnlyList<Guid> FindingIds);

/// <summary>
/// What a run is allowed to publish, after applying the rule that an output happens only if both the tool's manifest
/// and the instance declare it. Built by <see cref="OutputPlanner"/>; carried out by an <see cref="IOutputPublisher"/>.
/// </summary>
/// <param name="InlineComments">Findings to post as inline review comments (only findings inside the diff).</param>
/// <param name="SummaryFindings">Findings to post together in one summary comment (outside the diff, or from tools without inline comments).</param>
/// <param name="Statuses">Gate verdicts to post as commit statuses.</param>
public sealed record OutputPlan(IReadOnlyList<Finding> InlineComments, IReadOnlyList<Finding> SummaryFindings, IReadOnlyList<GateStatus> Statuses)
{
    public static OutputPlan Empty { get; } = new([], [], []);

    public bool IsEmpty => InlineComments.Count == 0 && SummaryFindings.Count == 0 && Statuses.Count == 0;
}

/// <summary>Everything a publisher needs to post one run's outputs.</summary>
public sealed record PublishRequest(Guid RunId, string InstanceName, ChangeContext Change, OutputPlan Plan);

/// <summary>
/// One thing a publisher wrote, e.g. a review comment, and the findings it carried. Recorded as <c>output.executed</c>:
/// this target ↔ finding mapping is what outcome tracking follows later (was the comment resolved, was the code changed).
/// </summary>
/// <param name="Target">What was written, e.g. the comment ID, so it can be found again.</param>
public sealed record ExecutedOutput(ApprovedOutput Type, string Target, IReadOnlyList<Guid> FindingIds);

/// <summary>What a publisher wrote, and what it couldn't.</summary>
/// <param name="Executed">Everything that was written, even if other parts failed, so it can still be traced.</param>
/// <param name="Errors">What failed, e.g. a comment GitHub refused.</param>
public sealed record PublishResult(IReadOnlyList<ExecutedOutput> Executed, IReadOnlyList<string> Errors)
{
    public static PublishResult Empty { get; } = new([], []);
}

/// <summary>
/// Carries out a run's approved outputs, e.g. by posting to a GitHub pull request. Agents never write anywhere; only
/// a publisher does, and only what the plan contains.
/// </summary>
public interface IOutputPublisher
{
    /// <summary>
    /// Publishes the plan. Partial failures are reported in <see cref="PublishResult.Errors"/> alongside what did get
    /// written, rather than thrown, so every comment that exists can still be linked to its findings.
    /// </summary>
    Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken = default);
}
