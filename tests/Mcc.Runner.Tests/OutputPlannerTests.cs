using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Tools;
using Mcc.Runner.Execution;
using Mcc.Runner.Outputs;

namespace Mcc.Runner.Tests;

public class OutputPlannerTests
{
    private static readonly ApprovedOutput[] All = [ApprovedOutput.PrReviewComment, ApprovedOutput.PrSummaryComment, ApprovedOutput.CommitStatus];

    private static ToolPackage Tool(string id, params ApprovedOutput[] outputs) => new()
    {
        Manifest = new ToolManifest
        {
            Id = id, Version = "1.0.0", Type = ToolType.Reviewer,
            Output = new ToolOutputSpec { Kind = OutputKind.Findings },
            Permissions = new ToolPermissions { Outputs = outputs },
        },
        ManifestText = "",
        Skill = new SkillDocument { Name = id, Description = "d", Body = "b" },
        SkillText = "",
        Files = [],
        ContentHash = id + "-hash",
        Location = ".",
    };

    private static ToolRunResult Run(ToolPackage tool, bool valid = true, Verdict? verdict = null, string? reason = null) => new()
    {
        ToolRunId = Guid.CreateVersion7(),
        Tool = tool.Ref,
        Stage = "review",
        ExitStatus = ToolExitStatus.Ok,
        ValidOutput = valid,
        Verdict = verdict,
        VerdictReason = reason,
        DurationMs = 1,
    };

    private static Finding Finding(ToolRunResult run, bool inDiff, Severity severity = Severity.Medium, string file = "a.cs", int line = 1, bool shadow = false) => new()
    {
        FindingId = Guid.CreateVersion7(), RunId = Guid.CreateVersion7(), ToolRunId = run.ToolRunId,
        ToolId = run.Tool.ToolId, ToolVersion = "1.0.0", ToolContentHash = run.Tool.ContentHash,
        File = file, LineStart = line, LineEnd = line, Severity = severity, Category = "correctness",
        CategoryFamily = CategoryFamily.Correctness, Confidence = 0.8, Title = "t", Message = "m",
        Fingerprint = Guid.NewGuid().ToString("N"), FingerprintVersion = 1, InDiff = inDiff, IsShadow = shadow,
    };

    [Fact]
    public void In_diff_findings_go_inline_and_the_rest_go_to_the_summary()
    {
        var tool = Tool("t", ApprovedOutput.PrReviewComment, ApprovedOutput.PrSummaryComment);
        var run = Run(tool);
        var inside = Finding(run, inDiff: true);
        var outside = Finding(run, inDiff: false);

        var plan = OutputPlanner.Plan(All, [(run, tool)], [inside, outside]);

        Assert.Equal([inside], plan.InlineComments);
        Assert.Equal([outside], plan.SummaryFindings);
    }

    [Fact]
    public void An_output_needs_both_the_tool_and_the_instance()
    {
        var tool = Tool("t", ApprovedOutput.PrReviewComment);
        var run = Run(tool);
        var findings = new[] { Finding(run, inDiff: true) };

        // Instance allows only the summary; tool allows only inline: nothing overlaps.
        var instanceOnly = OutputPlanner.Plan([ApprovedOutput.PrSummaryComment], [(run, tool)], findings);
        // Instance allows inline but the tool doesn't declare the summary: out-of-diff findings aren't posted.
        var toolOnly = OutputPlanner.Plan([ApprovedOutput.PrReviewComment], [(run, tool)], [Finding(run, inDiff: false)]);

        Assert.True(instanceOnly.IsEmpty);
        Assert.True(toolOnly.IsEmpty);
    }

    [Fact]
    public void Without_inline_comments_every_finding_goes_to_the_summary()
    {
        var tool = Tool("t", ApprovedOutput.PrSummaryComment);
        var run = Run(tool);

        var plan = OutputPlanner.Plan(All, [(run, tool)], [Finding(run, inDiff: true), Finding(run, inDiff: false)]);

        Assert.Empty(plan.InlineComments);
        Assert.Equal(2, plan.SummaryFindings.Count);
    }

    [Fact]
    public void Tools_with_invalid_output_publish_nothing()
    {
        var tool = Tool("t", All);
        var run = Run(tool, valid: false, verdict: Verdict.Fail);

        Assert.True(OutputPlanner.Plan(All, [(run, tool)], [Finding(run, inDiff: true)]).IsEmpty);
    }

    [Fact]
    public void Shadow_findings_are_never_published()
    {
        var tool = Tool("t", All);
        var run = Run(tool);

        Assert.True(OutputPlanner.Plan(All, [(run, tool)], [Finding(run, inDiff: true, shadow: true)]).IsEmpty);
    }

    [Fact]
    public void Gate_verdicts_become_commit_statuses_with_their_findings()
    {
        var gate = Tool("release-gate", ApprovedOutput.CommitStatus);
        var run = Run(gate, verdict: Verdict.Fail, reason: "Migration drops a column.");
        var finding = Finding(run, inDiff: true);

        var plan = OutputPlanner.Plan(All, [(run, gate)], [finding]);

        var status = Assert.Single(plan.Statuses);
        Assert.Equal(Verdict.Fail, status.Verdict);
        Assert.Equal("Migration drops a column.", status.Reason);
        Assert.Equal([finding.FindingId], status.FindingIds);
        Assert.Empty(plan.InlineComments); // the gate didn't declare comments
    }

    [Fact]
    public void Commit_status_needs_a_verdict()
    {
        var tool = Tool("t", ApprovedOutput.CommitStatus);

        Assert.Empty(OutputPlanner.Plan(All, [(Run(tool), tool)], []).Statuses);
    }

    [Fact]
    public void Findings_from_several_tools_are_ordered_most_severe_first()
    {
        var a = Tool("a", ApprovedOutput.PrReviewComment);
        var b = Tool("b", ApprovedOutput.PrReviewComment);
        var runA = Run(a);
        var runB = Run(b);
        var low = Finding(runA, true, Severity.Low, "z.cs");
        var critical = Finding(runB, true, Severity.Critical, "y.cs");
        var high1 = Finding(runA, true, Severity.High, "b.cs", 10);
        var high2 = Finding(runB, true, Severity.High, "b.cs", 2);

        var plan = OutputPlanner.Plan(All, [(runA, a), (runB, b)], [low, critical, high1, high2]);

        Assert.Equal([critical, high2, high1, low], plan.InlineComments);
    }
}
