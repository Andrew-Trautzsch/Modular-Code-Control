namespace Mcc.Evaluation.Tests;

/// <summary>The improvement loop's rules (ADR-0010 §8–9): the gate, the improver's checks, the prompt, and version bumps.</summary>
public sealed class ImprovementTests
{
    private static VersionComparison Comparison(double catchDiff, double catchLow, double catchHigh, double alarmDiff, double alarmLow, double alarmHigh)
    {
        static ComparisonVerdict Verdict(double low, double high, bool higherIsBetter) =>
            low > 0 ? (higherIsBetter ? ComparisonVerdict.Better : ComparisonVerdict.Worse)
            : high < 0 ? (higherIsBetter ? ComparisonVerdict.Worse : ComparisonVerdict.Better)
            : ComparisonVerdict.NoClearDifference;

        return new VersionComparison("s", "m", "dev", "t@1.1.0", "t@1.2.0", 39,
        [
            new MetricDifference("catch_rate", true, 0.7, 0.7 + catchDiff, new Estimate(catchDiff, catchLow, catchHigh), Verdict(catchLow, catchHigh, true)),
            new MetricDifference("false_alarms_per_case", false, 0.2, 0.2 + alarmDiff, new Estimate(alarmDiff, alarmLow, alarmHigh), Verdict(alarmLow, alarmHigh, false)),
        ], [], [], [], []);
    }

    [Theory]
    [InlineData(0.05, -0.02, 0.12, 0.00, -0.1, 0.1, true)]    // +5 points, nothing clearly worse
    [InlineData(0.00, -0.05, 0.05, -0.10, -0.2, 0.0, true)]   // false alarms down 0.10
    [InlineData(0.03, -0.04, 0.10, -0.05, -0.15, 0.05, false)] // not enough of either
    [InlineData(0.10, 0.02, 0.18, 0.15, 0.05, 0.25, false)]   // more caught, but false alarms clearly worse
    [InlineData(-0.08, -0.15, -0.01, -0.30, -0.4, -0.2, false)] // fewer false alarms, but catch rate clearly worse
    public void The_gate_wants_nothing_clearly_worse_and_enough_improvement(
        double catchDiff, double catchLow, double catchHigh, double alarmDiff, double alarmLow, double alarmHigh, bool passes)
    {
        var result = Improvement.Gate(Comparison(catchDiff, catchLow, catchHigh, alarmDiff, alarmLow, alarmHigh), 0.05, 0.10);

        Assert.Equal(passes, result.Passed);
        Assert.NotEmpty(result.Reasons);
    }

    [Fact]
    public void Earlier_attempts_are_shown_with_their_changes_and_results_but_not_the_gates_thresholds()
    {
        var examples = new ImproverExamples([], [], 0, 0);
        var result = Comparison(0.013, -0.05, 0.08, -0.04, -0.13, 0.05) with
        {
            Gains = [new CaseChange("a", "r", "swapped-variables", 0.5, 1, 0, 0), new CaseChange("b", "r", "swapped-variables", 0.5, 1, 0, 0), new CaseChange("c", "r", "off-by-one", 0, 0.5, 0, 0)],
            Losses = [new CaseChange("d", "r", "inverted-condition", 1, 0.5, 0, 0)],
        };
        var previous = new PreviousAttempt(1, "1.2.0", "---\nname: r\n---\nCheck flips line by line.", [("Added a per-line pass.", "Flips were missed.")], result);

        var prompt = Improvement.Prompt("---\nname: r\n---\nFind bugs.", examples, [previous]);

        Assert.Contains("## Your earlier attempts from these instructions (1)", prompt, StringComparison.Ordinal);
        Assert.Contains("### Attempt 1 (version 1.2.0)", prompt, StringComparison.Ordinal);
        Assert.Contains("- Added a per-line pass. (Flips were missed.)", prompt, StringComparison.Ordinal);
        Assert.Contains("- catch rate: 70.0% → 71.3% (within chance)", prompt, StringComparison.Ordinal);
        Assert.Contains("- caught more often (3 cases): swapped-variables ×2, off-by-one", prompt, StringComparison.Ordinal);
        Assert.Contains("- caught less often (1 cases): inverted-condition", prompt, StringComparison.Ordinal);
        Assert.Contains("Check flips line by line.", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("gate", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("5 points", prompt, StringComparison.Ordinal);
    }

    [Fact]
    public void Versions_go_up_a_minor_step_past_any_already_taken()
    {
        Assert.Equal("1.2.0", Improvement.NextVersion("1.1.0", ["1.0.0", "1.1.0"]));
        Assert.Equal("1.4.0", Improvement.NextVersion("1.1.0", ["1.2.0", "1.3.0"]));
        Assert.Equal("id: t\nversion: 1.2.0   # bumped\nmodel: x\n", Improvement.WithVersion("id: t\nversion: 1.1.0   # bumped\nmodel: x\n", "1.2.0"));
    }

    [Fact]
    public void The_improvers_rules_are_checked_before_a_proposal_is_saved()
    {
        const string current = "---\nname: correctness-review\n---\n\nFind bugs.\n";
        var examples = new ImproverExamples(
            [new MissExample("c1", "off-by-one", null, new CaseLocation("src/cart/total.js", 3, 3), "diff", [])],
            [new FalseAlarmExample("c2", new RecordedFinding("f", "lib/Parser.java", 9, 9, "high", "correctness.logic", 0.9, "t", "m"), "code")], 1, 1);

        Assert.Empty(Improvement.CheckRules(current, current.Replace("Find bugs.", "Find bugs; check loop bounds.", StringComparison.Ordinal), examples, ["acme/widgets"]));

        var problems = Improvement.CheckRules(current, "---\nname: other\n---\n\nIn total.js and acme/widgets, watch Parser.java. " + new string('x', 200), examples, ["acme/widgets"]);

        Assert.Contains(problems, p => p.Contains("more than twice", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("name must stay 'correctness-review'", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'total.js'", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'acme/widgets'", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("'Parser.java'", StringComparison.Ordinal));
    }

    [Fact]
    public void The_prompt_holds_the_instructions_and_the_examples_and_nothing_about_the_gate()
    {
        var examples = new ImproverExamples(
            [new MissExample("c1", "off-by-one", "Changed '<' to '<='", new CaseLocation("src/a.js", 3, 3), "-  i < n\n+  i <= n", ["src/a.js:10: eval of input"])],
            [new FalseAlarmExample("c2", new RecordedFinding("f", "src/b.js", 9, 9, "high", "correctness.logic", 0.8, "Worry", "It might fail."), "    9  x()")], 4, 7);

        var prompt = Improvement.Prompt("---\nname: r\n---\nFind bugs.", examples);

        Assert.Contains("Find bugs.", prompt, StringComparison.Ordinal);
        Assert.Contains("## Misses (1 of 4)", prompt, StringComparison.Ordinal);
        Assert.Contains("The bug was at src/a.js line 3: Changed '<' to '<='.", prompt, StringComparison.Ordinal);
        Assert.Contains("- src/a.js:10: eval of input", prompt, StringComparison.Ordinal);
        Assert.Contains("+  i <= n", prompt, StringComparison.Ordinal);
        Assert.Contains("## False alarms (1 of 7)", prompt, StringComparison.Ordinal);
        Assert.Contains("At src/b.js lines 9–9: **Worry**", prompt, StringComparison.Ordinal);
        Assert.DoesNotContain("heldout", prompt, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("gate", prompt, StringComparison.OrdinalIgnoreCase);
    }
}
