using Mcc.Core.Tools;
using Mcc.Evaluation.Guided;

namespace Mcc.Evaluation.Tests;

/// <summary>What a guided test may contain, the split, and the checks done by code (ADR-0011 §2).</summary>
public class GuidedTestRulesTests
{
    private static readonly ToolManifest Planner = new() { Id = "plan", Version = "1.0.0", Inputs = ["task"] };
    private static readonly ToolManifest Reviewer = new() { Id = "review", Version = "1.0.0", Inputs = ["change"] };
    private static readonly ToolManifest Editor = new() { Id = "edit", Version = "1.0.0", Inputs = ["task"], Abilities = [ToolAbility.Edit] };

    internal static GuidedTest Test(string id, string goal, params Expectation[] expectations) => new(id, goal, $"Situation {id}", $"Do {id}.", [], [],
        expectations.Length > 0 ? expectations : [new Expectation("e1", "Names a risk.", ExpectationCheck.Judge)]);

    /// <summary>A full set: 4 goals and "keep working", 4 tests each.</summary>
    internal static GuidedTestSet FullSet() => new(
        [.. Enumerable.Range(1, 4).Select(i => new TestGoal($"g{i}", $"Goal {i}."))],
        [.. new[] { "g1", "g2", "g3", "g4", "keep" }.SelectMany((g, i) => Enumerable.Range(1, 4).Select(n => Test($"t{(i * 4) + n}", g)))]);

    private static GuidedTestSet With(GuidedTest test)
    {
        var set = FullSet();
        return set with { Tests = [.. set.Tests.Where(t => t.Id != test.Id), test] };
    }

    [Fact]
    public void Half_of_each_goal_is_kept_for_the_final_check_and_the_split_never_changes_for_a_session()
    {
        var set = FullSet();
        var session = Guid.Parse("01a27770-fd2b-74a6-8286-6a8245900c13");

        var groups = GuidedTestRules.Groups(set.Tests, session);

        Assert.Equal(10, groups.Values.Count(g => g == TestGroup.FinalCheck));
        Assert.All(set.Tests.GroupBy(t => t.Goal), goal => Assert.Equal(2, goal.Count(t => groups[t.Id] == TestGroup.FinalCheck)));

        // The order they're listed in doesn't matter; the session does.
        var reversed = GuidedTestRules.Groups([.. set.Tests.Reverse()], session);
        Assert.All(groups, g => Assert.Equal(g.Value, reversed[g.Key]));
        var other = GuidedTestRules.Groups(set.Tests, Guid.Parse("01a272fe-3ee7-7f44-a477-608aad172fbc"));
        Assert.Contains(groups, g => g.Value != other[g.Key]);
    }

    [Fact]
    public void An_odd_number_of_tests_leaves_the_extra_one_for_practice()
    {
        var groups = GuidedTestRules.Groups([Test("t1", "g1"), Test("t2", "g1"), Test("t3", "g1"), Test("t4", "g2")], Guid.NewGuid());

        Assert.Equal(1, groups.Count(g => g.Value == TestGroup.FinalCheck));
        Assert.Equal(TestGroup.Practice, groups["t4"]);
    }

    [Fact]
    public void A_full_set_can_run_and_one_with_too_many_tests_removed_cannot()
    {
        var set = FullSet();
        Assert.Empty(GuidedTestRules.Problems(set, Planner));

        // Two goals left whole, and one test for each of the other two: 6 practice, 4 final check.
        var few = set with { Tests = [.. set.Tests.Where(t => t.Goal is "g1" or "g2"), Test("t9", "g3"), Test("t13", "g4")] };
        Assert.Contains("6 practice and 4 final-check", Assert.Single(GuidedTestRules.Problems(few, Planner)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("/etc/hosts")]
    [InlineData("C:/temp/x.txt")]
    [InlineData("src\\a.cs")]
    [InlineData("src//a.cs")]
    [InlineData(".git/hooks/pre-commit")]
    [InlineData("sub/.claude/settings.json")]
    [InlineData("claude.md")]
    [InlineData("")]
    public void A_tests_files_stay_in_its_folder_and_cannot_configure_the_agent(string path)
    {
        var bad = With(Test("t1", "g1") with { Files = [new TestFile(path, "x")] });

        Assert.StartsWith("test t1:", Assert.Single(GuidedTestRules.Problems(bad, Planner)), StringComparison.Ordinal);
        Assert.Empty(GuidedTestRules.Problems(With(Test("t1", "g1") with { Files = [new TestFile("src/.env.example", "x")] }), Planner));
    }

    [Fact]
    public void A_test_gives_the_tool_what_it_needs()
    {
        Assert.Contains("needs a task", Assert.Single(GuidedTestRules.Problems(With(Test("t1", "g1") with { Task = " " }), Planner)), StringComparison.Ordinal);

        // A reviewer needs a change in every test, and the same content again isn't one.
        var file = new TestFile("a.js", "let a = 1;\n");
        var changed = FullSet() with { Tests = [.. FullSet().Tests.Select(t => t with { Files = [file], ChangedFiles = [file with { Content = "let a = 2;\n" }] })] };
        Assert.Empty(GuidedTestRules.Problems(changed, Reviewer));
        var same = changed with { Tests = [changed.Tests[0] with { ChangedFiles = [file] }, .. changed.Tests.Skip(1)] };
        Assert.Contains("changes no file", Assert.Single(GuidedTestRules.Problems(same, Reviewer)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ExpectationCheck.Contains, "", "text to look for")]
    [InlineData(ExpectationCheck.MaxWords, "lots", "number of words")]
    [InlineData(ExpectationCheck.MinWords, "-5", "number of words")]
    [InlineData(ExpectationCheck.FileChanged, "a.js", "can't change files")]
    public void An_expectation_needs_a_value_its_check_can_use(ExpectationCheck check, string value, string problem)
    {
        var set = With(Test("t1", "g1", new Expectation("e1", "Something.", check, value)));

        Assert.Contains(problem, Assert.Single(GuidedTestRules.Problems(set, Planner)), StringComparison.Ordinal);
        Assert.Empty(GuidedTestRules.Problems(With(Test("t1", "g1", new Expectation("e1", "Changes it.", ExpectationCheck.FileChanged, "a.js"))), Editor));
    }

    [Fact]
    public void Repeated_ids_and_unknown_goals_are_reported()
    {
        var set = FullSet();
        var problems = GuidedTestRules.Problems(set with
        {
            Tests = [.. set.Tests, Test("t1", "g9", new Expectation("e1", "A.", ExpectationCheck.Judge), new Expectation("e1", "B.", ExpectationCheck.Judge))],
        }, Planner);

        Assert.Equal(["two tests have the id t1", "test t1: there's no goal g9", "test t1: two expectations have the id e1"], problems);
    }

    [Fact]
    public void Tools_that_need_github_data_are_refused()
    {
        Assert.Null(GuidedTestRules.WhyUnsupported(Planner));
        Assert.Null(GuidedTestRules.WhyUnsupported(new ToolManifest { Id = "hello" })); // takes nothing at all
        Assert.Contains("github:pr", GuidedTestRules.WhyUnsupported(Reviewer with { Inputs = ["change", "github:pr"] }), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(ExpectationCheck.Contains, "ROLL BACK", true)]
    [InlineData(ExpectationCheck.Contains, "backup", false)]
    [InlineData(ExpectationCheck.NotContains, "backup", true)]
    [InlineData(ExpectationCheck.NotContains, "roll back", false)]
    [InlineData(ExpectationCheck.MaxWords, "6", true)]
    [InlineData(ExpectationCheck.MaxWords, "5", false)]
    [InlineData(ExpectationCheck.MinWords, "6", true)]
    [InlineData(ExpectationCheck.MinWords, "7", false)]
    [InlineData(ExpectationCheck.FileChanged, "src/a.js", true)]
    [InlineData(ExpectationCheck.FileChanged, "src/b.js", false)]
    [InlineData(ExpectationCheck.FileUnchanged, "src/b.js", true)]
    [InlineData(ExpectationCheck.FileUnchanged, "src/a.js", false)]
    public void Code_checks(ExpectationCheck check, string value, bool passed) =>
        Assert.Equal(passed, CodeChecks.Check(new Expectation("e1", "x", check, value), "Roll back with\n  one command.  Done", ["src/a.js"]).Passed);

    [Fact]
    public void The_writers_answer_is_read_and_anything_else_is_refused()
    {
        var set = GuidedTestSet.Parse("""
            { "goals": [ { "id": "g1", "text": "Names risks." } ], "notes": "Read as risks.",
              "tests": [ { "id": "t1", "goal": "keep", "title": "A", "task": "Do it.", "files": [ { "path": "a.js", "content": "1" } ],
                "changed_files": [ { "path": "a.js", "content": "", "deleted": true } ],
                "expectations": [ { "id": "e1", "text": "Short.", "check": "max_words", "value": "50" } ] } ] }
            """);

        var test = Assert.Single(set.Tests);
        Assert.True(test.IsKeep());
        Assert.True(test.ChangedFiles[0].Deleted);
        Assert.Equal((ExpectationCheck.MaxWords, "50"), (test.Expectations[0].Check, test.Expectations[0].Value));
        Assert.Throws<EvaluationException>(() => GuidedTestSet.Parse("{}"));
        Assert.Throws<EvaluationException>(() => GuidedTestSet.Parse("not json"));
        Assert.Throws<EvaluationException>(() => GuidedTestSet.Parse("""{ "goals": [], "tests": [ { "id": "t1", "goal": "g1", "title": "A", "task": "B" } ] }"""));
        Assert.Throws<EvaluationException>(() => GuidedTestSet.Parse("""{ "goals": [], "tests": [ null ] }"""));
        Assert.Equal(set.ToJson(), GuidedTestSet.Parse(set.ToJson()).ToJson());
    }
}
