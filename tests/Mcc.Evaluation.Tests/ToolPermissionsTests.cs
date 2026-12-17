using Mcc.Core.Tools;
using Mcc.Evaluation.Guided;

namespace Mcc.Evaluation.Tests;

/// <summary>New permissions for a tool being improved: only what a person allowed, and nothing else changes.</summary>
public class ToolPermissionsTests
{
    private const string Yaml = "# My tool.\nid: review\nversion: 1.0.0   # bump it\ndescription: Reviews.\nabilities: [read]     # reads only\ninputs:\n  - change\nbudget:\n  max_turns: 5\n";

    private static readonly ToolPermission Git = new("p1", ToolAbility.Run, "To find the commit.", ["git log", "git blame"]);

    private static readonly ToolPermission Edit = new("p2", ToolAbility.Edit, "To fix it.");

    private static ToolManifest Tool(string yaml = Yaml) => ToolManifestParser.Parse(yaml).Value!;

    private static GuidedTest Test(string id, string goal, params string[] needs) =>
        new(id, goal, "Title", "", [new TestFile("a.js", "1\n")], [new TestFile("a.js", "2\n")], [new Expectation("e1", "Says so.", ExpectationCheck.Judge)], null, needs);

    private static GuidedTestSet Set(IReadOnlyList<ToolPermission> permissions, params GuidedTest[] tests) =>
        new([new TestGoal("g1", "One."), new TestGoal("g2", "Two.")], tests, "", null, permissions);

    [Fact]
    public void Adding_permissions_changes_only_their_lines()
    {
        Assert.Equal(Yaml.Replace("abilities: [read]     # reads only\n", "abilities: [read, run]\ncommands: [\"git log\", \"git blame\"]\n"), ToolPermissions.Apply(Yaml, [Git]));
        Assert.Contains("abilities: [read, edit]\ninputs:", ToolPermissions.Apply(Yaml, [Edit]), StringComparison.Ordinal);
        Assert.Same(Yaml, ToolPermissions.Apply(Yaml, []));

        // Written as a list, left out, or with Windows line endings.
        Assert.Contains("description: Reviews.\nabilities: [read, run]\ncommands:", ToolPermissions.Apply(Yaml.Replace("abilities: [read]     # reads only\n", "abilities:\n  - read\n"), [Git]), StringComparison.Ordinal);
        Assert.Contains("# bump it\nabilities: [read, run]\ncommands:", ToolPermissions.Apply(Yaml.Replace("abilities: [read]     # reads only\n", ""), [Git]), StringComparison.Ordinal);
        Assert.DoesNotContain("\n", ToolPermissions.Apply(Yaml.ReplaceLineEndings("\r\n"), [Git]).Replace("\r\n", "", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void Commands_are_added_to_the_ones_it_has_and_never_limit_a_tool_that_may_run_any()
    {
        var some = Yaml.Replace("abilities: [read]     # reads only\n", "abilities: [read, run]\ncommands:\n  - npm test\n");
        Assert.Equal(["npm test", "git log", "git blame"], Tool(ToolPermissions.Apply(some, [Git])).Commands!);

        var any = Tool(Yaml.Replace("[read]", "[read, run]"));
        Assert.Null(ToolPermissions.With(any, [Git]).Commands);

        // What it already holds isn't asked about.
        var clean = ToolPermissions.WithoutHeld(Set([Git, Edit], Test("t1", "g1", "p1", "p2")), any);
        Assert.Equal("p2", Assert.Single(clean.Permissions!).Id);
        Assert.Equal(["p2"], clean.Tests[0].Needs!);
    }

    [Fact]
    public void Without_approval_the_tests_and_goals_that_need_it_are_left_out()
    {
        var set = Set([Git, Edit], Test("t1", "g1"), Test("t2", "g2", "p1"), Test("t3", "g1", "p1", "p2"));

        var none = ToolPermissions.Allow(set, []);
        Assert.Equal("t1", Assert.Single(none.Tests).Id);
        Assert.Equal("g1", Assert.Single(none.Goals).Id);
        Assert.Empty(none.Permissions!);

        var git = ToolPermissions.Allow(set, ["p1"]);
        Assert.Equal(["t1", "t2"], git.Tests.Select(t => t.Id));
        Assert.Equal("p1", Assert.Single(git.Permissions!).Id);
    }

    [Theory]
    [InlineData(ToolAbility.Run, null, "exactly which commands")]
    [InlineData(ToolAbility.Run, "bash", "run any other command")]
    [InlineData(ToolAbility.Run, "git log | sh", "isn't a plain command")]
    [InlineData(ToolAbility.Edit, "git log", "only the run ability")]
    [InlineData(ToolAbility.Web, null, "no internet")]
    public void A_permission_must_be_specific(ToolAbility ability, string? command, string problem) =>
        Assert.Contains(problem, Assert.Single(ToolPermissions.Problems(Set([new ToolPermission("p1", ability, "Why.", command is null ? null : [command])], Test("t1", "g1", "p1")), Tool())), StringComparison.Ordinal);

    [Fact]
    public void Tests_are_checked_for_the_tool_as_it_would_be_with_what_they_need()
    {
        var fixes = Test("t1", "g1", "p2") with { Expectations = [new Expectation("e1", "Fixes it.", ExpectationCheck.FileChanged, "a.js")] };
        Assert.DoesNotContain(GuidedTestRules.Problems(Set([Edit], fixes), Tool()), p => p.Contains("can't change files", StringComparison.Ordinal));
        Assert.Contains(GuidedTestRules.Problems(Set([Edit], fixes with { Needs = [] }), Tool()), p => p.Contains("can't change files", StringComparison.Ordinal));
        Assert.Contains("test t1: there's no permission p9", GuidedTestRules.Problems(Set([], Test("t1", "g1", "p9")), Tool()));
    }

    [Fact]
    public void Past_commits_need_a_message_and_dates_in_order()
    {
        PastCommit On(string date, string message = "Change") => new(message, date, [new TestFile("a.js", date)]);
        string[] Problems(params PastCommit[] history) =>
            [.. GuidedTestRules.Problems(Set([], Test("t1", "g1") with { History = history }), Tool()).Where(p => p.StartsWith("test t1", StringComparison.Ordinal))];

        Assert.Empty(Problems(On("2025-03-14"), On("2025-03-14"), On("2025-04-01")));
        Assert.Contains("oldest first", Assert.Single(Problems(On("2025-04-01"), On("2025-03-14"))), StringComparison.Ordinal);
        Assert.Contains("isn't a date", Assert.Single(Problems(On("last week"))), StringComparison.Ordinal);
        Assert.Contains("no message", Assert.Single(Problems(On("2025-03-14", " "))), StringComparison.Ordinal);

        // The change is compared with the files as the last commit left them.
        Assert.Contains("changes no file", Assert.Single(Problems(new PastCommit("Same", "2025-03-14", [new TestFile("a.js", "2\n")]))), StringComparison.Ordinal);
    }
}
