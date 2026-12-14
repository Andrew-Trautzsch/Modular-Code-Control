using Mcc.Core;

namespace Mcc.Evaluation.Tests;

/// <summary>The planted-bug judge's rules (ADR-0010 §6), with hand-checked line numbers.</summary>
public sealed class PlantedBugJudgeTests
{
    // The bug removes a 2-line guard at lines 20-21 of the host file; the bug's location is line 20 of the bugged file.
    private const string RemovesTwoLines = "--- a/src/a.js\n+++ b/src/a.js\n@@ -18,6 +18,4 @@\n x\n y\n-  if (v == null)\n-    return;\n z\n w\n";

    private static EvaluationCase Case(int line = 20, string patch = RemovesTwoLines) => new()
    {
        CaseId = "c", Repo = "acme/widgets", Language = "javascript", DefectType = "removed-null-check", BaseCommit = "b", HostCommit = "h",
        Locations = [new CaseLocation("src/a.js", line, line)], SplitGroup = "g", Split = "dev", ExpectedCategory = "correctness.null-handling", Patch = patch,
    };

    private static RecordedFinding F(string file, int start, int end = 0, string category = "correctness.logic") =>
        new(Guid.NewGuid().ToString(), file, start, end == 0 ? start : end, "high", category, 0.9, "t", "m");

    private static EvaluationRecord Run(params RecordedFinding[] findings) => new()
    {
        Suite = "s", ToolId = "t", ToolVersion = "1.0.0", ToolContentHash = "x", Variant = CaseVariant.Bugged, CaseId = "c", Repo = "acme/widgets",
        HostCommit = "h", Split = "dev", Repeat = 1, RunId = Guid.NewGuid(), StartedAt = DateTimeOffset.UnixEpoch, DurationMs = 1,
        ExitStatus = ToolExitStatus.Ok, ValidOutput = true, MccVersion = "test", Findings = findings,
    };

    [Theory]
    [InlineData(20, true)]
    [InlineData(23, true)]   // 3 lines after: within the tolerance
    [InlineData(24, false)]  // 4 lines after: not
    [InlineData(17, true)]
    [InlineData(16, false)]
    public void A_finding_catches_the_bug_within_the_tolerance(int line, bool caught)
    {
        var judgment = PlantedBugJudge.Judge(Case(), Run(F("src/a.js", line)), [], 3);

        Assert.Equal(caught, judgment.Caught);
        Assert.Equal(caught ? 0 : 1, judgment.FalseAlarms);
    }

    [Fact]
    public void A_range_that_covers_the_bug_catches_it_and_other_files_never_do()
    {
        Assert.True(PlantedBugJudge.Judge(Case(), Run(F("src/a.js", 1, 40)), [], 0).Caught);
        Assert.True(PlantedBugJudge.Judge(Case(), Run(F("./src\\a.js", 20)), [], 0).Caught); // path spelled differently
        Assert.False(PlantedBugJudge.Judge(Case(), Run(F("src/b.js", 20)), [], 3).Caught);
    }

    [Fact]
    public void Findings_also_made_without_the_bug_are_already_there_after_shifting_their_lines()
    {
        // Clean line 40 is line 38 in the bugged file (the bug removed 2 lines above it); clean line 10 doesn't move.
        var judgment = PlantedBugJudge.Judge(Case(), Run(F("src/a.js", 38), F("src/a.js", 10), F("src/a.js", 60)), [F("src/a.js", 40), F("src/a.js", 10)], 0);

        Assert.Equal(2, judgment.AlreadyThere);
        Assert.Equal(1, judgment.FalseAlarms); // line 60 appears only with the bug
        Assert.False(judgment.Caught);
    }

    [Fact]
    public void The_category_matches_when_a_catching_finding_uses_the_expected_one_or_a_subcategory()
    {
        Assert.True(PlantedBugJudge.Judge(Case(), Run(F("src/a.js", 20, category: "correctness.null-handling")), [], 3).CategoryMatched);
        Assert.True(PlantedBugJudge.Judge(Case(), Run(F("src/a.js", 20, category: "correctness.null-handling.optional")), [], 3).CategoryMatched);
        Assert.False(PlantedBugJudge.Judge(Case(), Run(F("src/a.js", 20, category: "correctness.logic")), [], 3).CategoryMatched);
    }

    [Theory]
    [InlineData(ToolExitStatus.Timeout, true)]
    [InlineData(ToolExitStatus.Ok, false)]
    public void A_failed_or_invalid_run_is_a_miss_with_no_false_alarms(ToolExitStatus status, bool valid)
    {
        var run = Run(F("src/a.js", 20), F("src/a.js", 90)) with { ExitStatus = status, ValidOutput = valid };

        var judgment = PlantedBugJudge.Judge(Case(), run, [], 3);

        Assert.True(judgment.Failed);
        Assert.False(judgment.Caught);
        Assert.Equal(0, judgment.FalseAlarms);
    }

    [Fact]
    public void Scores_average_over_repeats_then_over_cases()
    {
        var c1 = Case();
        var c2 = Case() with { CaseId = "c2" };
        var records = new[]
        {
            Run(F("src/a.js", 20)),                                       // c, repeat 1: caught
            Run(F("src/a.js", 90)) with { Repeat = 2 },                    // c, repeat 2: missed, 1 false alarm
            Run(F("src/a.js", 20), F("src/a.js", 70)) with { CaseId = "c2" }, // c2: caught, 1 false alarm
        };

        var summary = Scoring.Summarize([c1, c2], records, 3);

        Assert.Equal(0.75, summary.CatchRate, 3);             // (0.5 + 1) / 2
        Assert.Equal(0.75, summary.FalseAlarmsPerCase, 3);    // (0.5 + 1) / 2
        Assert.Equal(0.5, summary.Precision!.Value, 3);       // 2 catching findings, 2 false alarms
        Assert.Equal(3, summary.Runs);
    }
}
