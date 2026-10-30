using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Tools;
using Mcc.Runner.Execution;

namespace Mcc.Runner.Outputs;

/// <summary>Decides what a run may publish. Pure: no I/O, so the rules are easy to test.</summary>
public static class OutputPlanner
{
    /// <summary>
    /// Builds the plan from the run's tool results:
    /// <list type="bullet">
    /// <item>A tool's outputs are only those declared by both its manifest and the instance.</item>
    /// <item>Only tools that ran successfully with valid output publish anything. Shadow findings never do.</item>
    /// <item>With <c>pr_review_comment</c>, findings inside the diff become inline comments. Findings outside the diff
    /// (or all findings, if the tool can't comment inline) go into the summary comment, if <c>pr_summary_comment</c>
    /// is allowed; otherwise they aren't posted.</item>
    /// <item>With <c>commit_status</c>, a gate's verdict becomes a commit status.</item>
    /// </list>
    /// </summary>
    public static OutputPlan Plan(
        IReadOnlyCollection<ApprovedOutput> instanceOutputs,
        IEnumerable<(ToolRunResult Run, ToolPackage Tool)> toolRuns,
        IReadOnlyList<Finding> findings)
    {
        var inline = new List<Finding>();
        var summary = new List<Finding>();
        var statuses = new List<GateStatus>();

        foreach (var (run, tool) in toolRuns)
        {
            if (!run.Succeeded)
            {
                continue;
            }

            var allowed = tool.Manifest.Permissions.Outputs.Intersect(instanceOutputs).ToHashSet();
            var toolFindings = findings.Where(f => f.ToolRunId == run.ToolRunId && !f.IsShadow).ToList();

            var canInline = allowed.Contains(ApprovedOutput.PrReviewComment);
            if (canInline)
            {
                inline.AddRange(toolFindings.Where(f => f.InDiff));
            }

            if (allowed.Contains(ApprovedOutput.PrSummaryComment))
            {
                summary.AddRange(canInline ? toolFindings.Where(f => !f.InDiff) : toolFindings);
            }

            if (allowed.Contains(ApprovedOutput.CommitStatus) && run.Verdict is { } verdict)
            {
                statuses.Add(new GateStatus(run.Tool, verdict, run.VerdictReason ?? "", [.. toolFindings.Select(f => f.FindingId)]));
            }
        }

        return new OutputPlan(Ordered(inline), Ordered(summary), statuses);
    }

    /// <summary>Most severe first, then by location, so the most important comments come first.</summary>
    private static List<Finding> Ordered(IEnumerable<Finding> findings) =>
        [.. findings.OrderByDescending(f => f.Severity).ThenBy(f => f.File, StringComparer.Ordinal).ThenBy(f => f.LineStart)];
}
