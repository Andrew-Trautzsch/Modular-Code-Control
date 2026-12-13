using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Tools;
using Mcc.Runner.Execution;
using Mcc.Runner.Outputs;

namespace Mcc.Runner.Tests;

public class OutputPlannerTests
{
    private static readonly ApprovedOutput[] All = [ApprovedOutput.PrReviewComment, ApprovedOutput.PrSummaryComment, ApprovedOutput.CommitStatus];

    private static ToolPackage Tool(string id, OutputFormat format = OutputFormat.Findings) => new()
    {
        Manifest = new ToolManifest
        {
            Id = id, Version = "1.0.0",
            Output = new ToolOutputSpec { Format = format, Schema = format == OutputFormat.Text ? null : "s.json" },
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
        Car = "review",
        Step = 1,
        Relation = Mcc.Core.Pipelines.Relation.Independent,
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
        var tool = Tool("t");
        var run = Run(tool);
        var inside = Finding(run, inDiff: true);
        var outside = Finding(run, inDiff: false);

        var plan = OutputPlanner.Plan(All, [(run, tool)], [inside, outside]);

        Assert.Equal([inside], plan.InlineComments);
        Assert.Equal([outside], plan.SummaryFindings);
    }

    [Fact]
    public void The_instance_decides_which_outputs_happen()
    {
        var tool = Tool("t");
        var run = Run(tool);

        // Inline comments only: findings outside the diff have nowhere to go.
        var inlineOnly = OutputPlanner.Plan([ApprovedOutput.PrReviewComment], [(run, tool)], [Finding(run, inDiff: false)]);
        // Nothing allowed: nothing posted.
        var none = OutputPlanner.Plan([], [(run, tool)], [Finding(run, inDiff: true)]);

        Assert.True(inlineOnly.IsEmpty);
        Assert.True(none.IsEmpty);
    }

    [Fact]
    public void Text_and_json_output_is_never_posted()
    {
        var text = Tool("notes", OutputFormat.Text);
        var json = Tool("data", OutputFormat.Json);

        Assert.Empty(OutputPlanner.PostableOutputs(OutputFormat.Text));
        Assert.True(OutputPlanner.Plan(All, [(Run(text), text), (Run(json), json)], []).IsEmpty);
    }

    [Fact]
    public void Without_inline_comments_every_finding_goes_to_the_summary()
    {
        var tool = Tool("t");
        var run = Run(tool);

        var plan = OutputPlanner.Plan([ApprovedOutput.PrSummaryComment], [(run, tool)], [Finding(run, inDiff: true), Finding(run, inDiff: false)]);

        Assert.Empty(plan.InlineComments);
        Assert.Equal(2, plan.SummaryFindings.Count);
    }

    [Fact]
    public void Tools_with_invalid_output_publish_nothing()
    {
        var tool = Tool("t", OutputFormat.Verdict);
        var run = Run(tool, valid: false, verdict: Verdict.Fail);

        Assert.True(OutputPlanner.Plan(All, [(run, tool)], [Finding(run, inDiff: true)]).IsEmpty);
    }

    [Fact]
    public void Shadow_findings_are_never_published()
    {
        var tool = Tool("t");
        var run = Run(tool);

        Assert.True(OutputPlanner.Plan(All, [(run, tool)], [Finding(run, inDiff: true, shadow: true)]).IsEmpty);
    }

    [Fact]
    public void Gate_verdicts_become_commit_statuses_with_their_findings()
    {
        var gate = Tool("release-gate", OutputFormat.Verdict);
        var run = Run(gate, verdict: Verdict.Fail, reason: "Migration drops a column.");
        var finding = Finding(run, inDiff: true);

        var statusOnly = OutputPlanner.Plan([ApprovedOutput.CommitStatus], [(run, gate)], [finding]);
        var everything = OutputPlanner.Plan(All, [(run, gate)], [finding]);

        var status = Assert.Single(statusOnly.Statuses);
        Assert.Equal(Verdict.Fail, status.Verdict);
        Assert.Equal("Migration drops a column.", status.Reason);
        Assert.Equal([finding.FindingId], status.FindingIds);
        Assert.Empty(statusOnly.InlineComments); // the instance didn't allow comments
        Assert.Equal([finding], everything.InlineComments); // a verdict's findings can be comments too
    }

    [Fact]
    public void Commit_status_needs_a_verdict()
    {
        var gate = Tool("gate", OutputFormat.Verdict);
        var reviewer = Tool("reviewer");

        Assert.Empty(OutputPlanner.Plan(All, [(Run(gate), gate)], []).Statuses);
        Assert.Empty(OutputPlanner.Plan(All, [(Run(reviewer, verdict: Verdict.Pass), reviewer)], []).Statuses); // findings tools never set a status
    }

    [Fact]
    public void Findings_from_several_tools_are_ordered_most_severe_first()
    {
        var a = Tool("a");
        var b = Tool("b");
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
