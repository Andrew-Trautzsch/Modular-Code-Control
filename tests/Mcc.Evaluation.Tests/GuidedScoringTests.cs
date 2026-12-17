using Mcc.Evaluation.Guided;

namespace Mcc.Evaluation.Tests;

/// <summary>Guided improvement's scores and its three results (ADR-0011 §5–7).</summary>
public class GuidedScoringTests
{
    private const string Hash = "abc";

    private static readonly Expectation[] Two = [new("e1", "A.", ExpectationCheck.Judge), new("e2", "B.", ExpectationCheck.Judge)];

    private static GuidedVerdict Verdict(string test, int repeat, params bool[] passed) => new(
        GuidedAnswer.KeyOf("1.0.0", Hash, test, repeat), test, [.. passed.Select((p, i) => new ExpectationResult($"e{i + 1}", p, "x", "y", false))],
        "1.0.0", [], 1, 1, 0.01m, null);

    private static IReadOnlyList<GuidedTestScore> Scores(params double[] scores) =>
        [.. scores.Select((s, i) => new GuidedTestScore($"t{i + 1}", s, []))];

    [Fact]
    public void A_test_scores_the_share_of_expectations_met_over_both_runs()
    {
        var tests = new[] { GuidedTestRulesTests.Test("t1", "g1", Two), GuidedTestRulesTests.Test("t2", "g1", Two) };
        var verdicts = new[] { Verdict("t1", 1, true, true), Verdict("t1", 2, true, false), Verdict("t2", 1, true, true) };

        var score = Assert.Single(GuidedScoring.Score(tests, "1.0.0", Hash, verdicts, [])); // t2's second run isn't judged yet

        Assert.Equal(("t1", 0.75), (score.TestId, score.Score));
        Assert.Equal([new ExpectationScore("e1", 2, 2), new ExpectationScore("e2", 1, 2)], score.Expectations);
        Assert.Empty(GuidedScoring.Score(tests, "1.0.0", "other content", verdicts, []));
    }

    [Fact]
    public void A_persons_correction_counts_and_the_latest_one_wins()
    {
        var tests = new[] { GuidedTestRulesTests.Test("t1", "g1", Two) };
        var verdicts = new[] { Verdict("t1", 1, true, false), Verdict("t1", 2, true, false) };
        var key = verdicts[0].AnswerKey;
        var now = DateTimeOffset.UnixEpoch;

        var corrected = GuidedScoring.Score(tests, "1.0.0", Hash, verdicts, [new VerdictOverride(key, "e2", true, now)]);
        var undone = GuidedScoring.Score(tests, "1.0.0", Hash, verdicts,
            [new VerdictOverride(key, "e2", false, now.AddHours(1)), new VerdictOverride(key, "e2", true, now)]);

        Assert.Equal(0.75, corrected[0].Score);
        Assert.Equal(0.5, undone[0].Score);
    }

    [Fact]
    public void A_clear_gain_is_an_improvement()
    {
        var comparison = GuidedScoring.Compare(Scores(0, 0, 0, 0, 0, 0, 1, 1, 1, 1), Scores(1, 1, 1, 1, 1, 1, 1, 1, 1, 1));

        Assert.Equal((10, 6, 0, 4), (comparison.Tests, comparison.Up, comparison.Down, comparison.Same));
        Assert.Equal((0.4, 1.0), (comparison.Before, comparison.After));
        Assert.True(comparison.Difference.Low > 0);
        var result = GuidedScoring.Decide(comparison, []);
        Assert.Equal(GuidedResultKind.Improved, result.Kind);
        Assert.Contains("40% → 100%", result.Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3, GuidedResultKind.LooksBetter)]
    [InlineData(4, GuidedResultKind.Improved)] // the limit ADR-0011 states: 4 of 10 up, none down
    public void With_10_tests_at_least_4_have_to_go_up_to_count_as_improved(int up, GuidedResultKind expected)
    {
        var after = Enumerable.Range(0, 10).Select(i => i < up ? 1.0 : 0.0).ToArray();

        Assert.Equal(expected, GuidedScoring.Decide(GuidedScoring.Compare(Scores(new double[10]), Scores(after)), []).Kind);
    }

    [Fact]
    public void No_gain_a_loss_or_something_broken_is_not_better()
    {
        var gain = GuidedScoring.Compare(Scores(0, 0, 0, 0), Scores(1, 1, 1, 1));

        Assert.Equal(GuidedResultKind.NotBetter, GuidedScoring.Decide(GuidedScoring.Compare(Scores(1, 0), Scores(0, 1)), []).Kind);
        Assert.Equal(GuidedResultKind.NotBetter, GuidedScoring.Decide(GuidedScoring.Compare(Scores(1, 1), Scores(0.5, 1)), []).Kind);
        Assert.Equal(GuidedResultKind.NotBetter, GuidedScoring.Decide(gain, [new BrokenExpectation("t1", "e1")]).Kind);
        Assert.Equal(GuidedResultKind.NotBetter, GuidedScoring.Decide(null, []).Kind);
    }

    [Fact]
    public void Only_tests_scored_for_both_versions_are_compared()
    {
        var comparison = GuidedScoring.Compare(Scores(0.5), Scores(1, 0, 0));

        Assert.Equal((1, 0.5, 1.0), (comparison.Tests, comparison.Before, comparison.After));
        Assert.Equal(0, GuidedScoring.Compare([], Scores(1)).Tests);
    }

    [Fact]
    public void Something_is_broken_only_when_it_always_worked_and_never_does_now()
    {
        var tests = new[] { GuidedTestRulesTests.Test("t1", "keep", Two), GuidedTestRulesTests.Test("t2", "g1", Two) };
        static GuidedTestScore Score(string id, int e1, int e2) => new(id, 0, [new ExpectationScore("e1", e1, 2), new ExpectationScore("e2", e2, 2)]);

        var broken = GuidedScoring.Broken(tests, [Score("t1", 2, 1), Score("t2", 2, 2)], [Score("t1", 0, 0), Score("t2", 0, 0)]);

        // e2 was already unreliable, and t2 isn't a "keep working" test.
        Assert.Equal([new BrokenExpectation("t1", "e1")], broken);
        Assert.Empty(GuidedScoring.Broken(tests, [Score("t1", 2, 2)], [Score("t1", 1, 1)]));
    }

    [Fact]
    public void A_result_counts_the_final_check_and_finds_what_broke_in_practice_too()
    {
        var tests = new[] { GuidedTestRulesTests.Test("t1", "g1"), GuidedTestRulesTests.Test("t2", "g1"), GuidedTestRulesTests.Test("t3", "keep") };
        var groups = new Dictionary<string, TestGroup> { ["t1"] = TestGroup.FinalCheck, ["t2"] = TestGroup.Practice, ["t3"] = TestGroup.Practice };
        static IEnumerable<GuidedVerdict> Runs(string version, string test, bool passed) => [.. new[] { 1, 2 }.Select(r =>
            new GuidedVerdict(GuidedAnswer.KeyOf(version, Hash, test, r), test, [new ExpectationResult("e1", passed, "x", "y", false)], "1.0.0", [], 1, 1, 0.01m, null))];
        var verdicts = new[] { Runs("1.0.0", "t1", false), Runs("1.0.0", "t2", true), Runs("1.0.0", "t3", true), Runs("1.1.0", "t1", true), Runs("1.1.0", "t2", false), Runs("1.1.0", "t3", false) }
            .SelectMany(v => v).ToList();

        var result = GuidedScoring.Result(tests, groups, ("1.0.0", Hash), ("1.1.0", Hash), verdicts, []);
        Assert.Equal((1, 0.0, 1.0), (result.FinalCheck!.Tests, result.FinalCheck.Before, result.FinalCheck.After)); // t2 isn't counted
        Assert.Equal((GuidedResultKind.NotBetter, new BrokenExpectation("t3", "e1")), (result.Kind, Assert.Single(result.Broken)));

        // The person says t3 still works in one run: nothing is broken any more.
        var corrected = GuidedScoring.Result(tests, groups, ("1.0.0", Hash), ("1.1.0", Hash), verdicts,
            [new VerdictOverride(GuidedAnswer.KeyOf("1.1.0", Hash, "t3", 1), "e1", true, DateTimeOffset.UnixEpoch)]);
        Assert.NotEqual(GuidedResultKind.NotBetter, corrected.Kind);
        Assert.Null(GuidedScoring.Result(tests, groups, ("1.0.0", Hash), null, verdicts, []).FinalCheck);
        Assert.True(GuidedScoring.Reaches(0.1 + 0.2 + 0.6, 0.9));
    }

    [Fact]
    public void The_best_attempt_has_the_highest_practice_score_and_beats_the_current_version()
    {
        Assert.Equal(1, GuidedScoring.BestAttempt(0.5, [0.6, 0.8, 0.8]));
        Assert.Null(GuidedScoring.BestAttempt(0.5, [0.5, 0.4]));
        Assert.Null(GuidedScoring.BestAttempt(0.5, []));
    }
}
