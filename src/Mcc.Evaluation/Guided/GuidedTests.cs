using System.Globalization;
using System.Text.Json;
using Mcc.Core.Tools;

namespace Mcc.Evaluation.Guided;

/// <summary>One thing the tool's owner wants, as the test writer restated it (ADR-0011 §2).</summary>
public sealed record TestGoal(string Id, string Text);

/// <summary>A file of a test's made-up situation.</summary>
/// <param name="Path">Relative, with forward slashes.</param>
/// <param name="Deleted">For a changed file: the change deletes it.</param>
public sealed record TestFile(string Path, string Content, bool Deleted = false);

/// <summary>How an expectation is checked: by the test judge, or by code.</summary>
public enum ExpectationCheck
{
    /// <summary>The test judge decides whether the answer meets the statement.</summary>
    Judge,
    Contains,
    NotContains,
    MaxWords,
    MinWords,
    FileChanged,
    FileUnchanged,
}

/// <summary>One thing a good answer does in a test's situation.</summary>
/// <param name="Value">What a code check needs (a text, a number, or a path); empty for <see cref="ExpectationCheck.Judge"/>.</param>
public sealed record Expectation(string Id, string Text, ExpectationCheck Check, string Value = "");

/// <summary>A small made-up situation with what a good answer to it does.</summary>
/// <param name="Goal">The goal it tests, or <see cref="KeepGoal"/>: something the tool already does and must not lose.</param>
/// <param name="ChangedFiles">For tools that review a change: the files it touches, with their whole new content.</param>
public sealed record GuidedTest(
    string Id, string Goal, string Title, string Task, IReadOnlyList<TestFile> Files, IReadOnlyList<TestFile> ChangedFiles,
    IReadOnlyList<Expectation> Expectations)
{
    public const string KeepGoal = "keep";

    public bool IsKeep() => Goal == KeepGoal;
}

/// <summary>What the test writer wrote, or what the person approved.</summary>
public sealed record GuidedTestSet(IReadOnlyList<TestGoal> Goals, IReadOnlyList<GuidedTest> Tests, string Notes = "")
{
    /// <summary>Refuses missing and null parts, which would otherwise only fail once the tests run.</summary>
    private static readonly JsonSerializerOptions Strict = CreateStrict();

    public string ToJson() => JsonSerializer.Serialize(this, Strict);

    /// <exception cref="EvaluationException">The text isn't a test set, or a part of it is missing.</exception>
    public static GuidedTestSet Parse(string json)
    {
        try
        {
            var set = JsonSerializer.Deserialize<GuidedTestSet>(json, Strict) ?? throw new EvaluationException("there are no tests");
            return set.Goals.Contains(null!) || set.Tests.Contains(null!) || set.Tests.Any(t => t.Files.Contains(null!) || t.ChangedFiles.Contains(null!) || t.Expectations.Contains(null!))
                ? throw new EvaluationException("a list in the tests has an empty entry")
                : set;
        }
        catch (JsonException ex)
        {
            throw new EvaluationException($"the tests aren't readable: {ex.Message}");
        }
    }

    private static JsonSerializerOptions CreateStrict()
    {
        var options = new JsonSerializerOptions(ResultStore.Json)
        {
            RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true, WriteIndented = true,
        };
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}

/// <summary>Which tests the improver learns from, and which only decide the result (ADR-0011 §2).</summary>
public enum TestGroup
{
    Practice,
    FinalCheck,
}

/// <summary>The rules a test set has to follow before it can run, and the split into practice and final check.</summary>
public static class GuidedTestRules
{
    public const int MinPractice = 6;

    public const int MinFinalCheck = 5;

    private const int MaxFiles = 20;

    private const int MaxFileLength = 40_000;

    /// <summary>Files that set up git or Claude Code: in a test, they could change how the agent runs.</summary>
    private static readonly string[] SetupNames = [".git", ".gitmodules", ".gitattributes", ".claude", ".mcp.json", "CLAUDE.md", "CLAUDE.local.md"];

    private static readonly char[] BadPathCharacters = ['<', '>', ':', '"', '|', '?', '*', '\\'];

    /// <summary>Why a tool can't be improved this way, or null when it can (ADR-0011 §9).</summary>
    public static string? WhyUnsupported(ToolManifest tool)
    {
        var github = tool.Inputs.Where(i => i.StartsWith(ToolInputs.GitHubPrefix, StringComparison.Ordinal)).ToList();
        return github.Count > 0 ? $"{tool.Id} needs GitHub data ({string.Join(", ", github)}), which a test can't supply yet" : null;
    }

    public static bool TakesChange(ToolManifest tool) => tool.Inputs.Contains(ToolInputs.Change) || tool.Inputs.Contains(ToolInputs.Files);

    public static bool TakesTask(ToolManifest tool) => tool.Inputs.Contains(ToolInputs.Task);

    public static bool CanChangeFiles(ToolManifest tool) => tool.Abilities.Contains(ToolAbility.Edit) || tool.Abilities.Contains(ToolAbility.Run);

    /// <summary>Everything wrong with the tests for this tool, in words the person editing them understands. Empty: they can run.</summary>
    public static IReadOnlyList<string> Problems(GuidedTestSet set, ToolManifest tool)
    {
        var problems = new List<string>();
        foreach (var id in Repeated(set.Goals.Select(g => g.Id)))
        {
            problems.Add($"two goals have the id {id}");
        }

        foreach (var id in Repeated(set.Tests.Select(t => t.Id)))
        {
            problems.Add($"two tests have the id {id}");
        }

        var goals = set.Goals.Select(g => g.Id).Append(GuidedTest.KeepGoal).ToHashSet(StringComparer.Ordinal);
        foreach (var test in set.Tests)
        {
            problems.AddRange(Problems(test, goals, tool).Select(p => $"test {test.Id}: {p}"));
        }

        var groups = Groups(set.Tests, Guid.Empty).Values.ToList();
        var practice = groups.Count(g => g == TestGroup.Practice);
        var finalCheck = groups.Count - practice;
        if (practice < MinPractice || finalCheck < MinFinalCheck)
        {
            problems.Add($"there are too few tests: these make {practice} practice and {finalCheck} final-check tests, and a session needs at least " +
                         $"{MinPractice} and {MinFinalCheck}");
        }

        return problems;
    }

    /// <summary>
    /// The split: of each goal's tests, and of the "keep working" tests, half (rounded down) are for the final check,
    /// in an order fixed by the session's and the tests' ids.
    /// </summary>
    public static IReadOnlyDictionary<string, TestGroup> Groups(IReadOnlyList<GuidedTest> tests, Guid sessionId)
    {
        var groups = new Dictionary<string, TestGroup>(StringComparer.Ordinal);
        foreach (var goal in tests.DistinctBy(t => t.Id).GroupBy(t => t.Goal))
        {
            var ordered = goal.OrderBy(t => Improvement.Rank(Reports.Seed, $"{sessionId}:{t.Id}")).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                groups[ordered[i].Id] = i < ordered.Count / 2 ? TestGroup.FinalCheck : TestGroup.Practice;
            }
        }

        return groups;
    }

    private static IEnumerable<string> Problems(GuidedTest test, IReadOnlySet<string> goals, ToolManifest tool)
    {
        if (string.IsNullOrWhiteSpace(test.Id) || string.IsNullOrWhiteSpace(test.Title))
        {
            yield return "it needs an id and a title";
        }

        if (!goals.Contains(test.Goal))
        {
            yield return $"there's no goal {test.Goal}";
        }

        if (TakesTask(tool) && string.IsNullOrWhiteSpace(test.Task))
        {
            yield return $"{tool.Id} needs a task, and this test has none";
        }

        if (TakesChange(tool) && !ChangesSomething(test))
        {
            yield return $"{tool.Id} reviews a change, and this test changes no file";
        }

        if (test.Files.Count + test.ChangedFiles.Count > MaxFiles)
        {
            yield return $"it has more than {MaxFiles} files";
        }

        foreach (var path in Repeated(test.Files.Select(f => f.Path)).Concat(Repeated(test.ChangedFiles.Select(f => f.Path))))
        {
            yield return $"{path} is listed twice";
        }

        foreach (var file in test.Files.Concat(test.ChangedFiles))
        {
            if (PathProblem(file.Path) is { } problem)
            {
                yield return problem;
            }

            if (file.Content.Length > MaxFileLength)
            {
                yield return $"{file.Path} is longer than {MaxFileLength:N0} characters";
            }
        }

        if (test.Expectations.Count == 0)
        {
            yield return "it has no expectations";
        }

        foreach (var id in Repeated(test.Expectations.Select(e => e.Id)))
        {
            yield return $"two expectations have the id {id}";
        }

        foreach (var e in test.Expectations)
        {
            if (ExpectationProblem(e, tool) is { } problem)
            {
                yield return $"expectation {e.Id}: {problem}";
            }
        }
    }

    private static bool ChangesSomething(GuidedTest test)
    {
        var before = test.Files.DistinctBy(f => f.Path).ToDictionary(f => f.Path, f => f.Content, StringComparer.Ordinal);
        return test.ChangedFiles.Any(f => f.Deleted ? before.ContainsKey(f.Path) : !before.TryGetValue(f.Path, out var old) || old != f.Content);
    }

    private static string? ExpectationProblem(Expectation e, ToolManifest tool)
    {
        if (string.IsNullOrWhiteSpace(e.Text))
        {
            return "it doesn't say what is expected";
        }

        switch (e.Check)
        {
            case ExpectationCheck.Contains or ExpectationCheck.NotContains when string.IsNullOrWhiteSpace(e.Value):
                return "it needs the text to look for";
            case ExpectationCheck.MaxWords or ExpectationCheck.MinWords when !TryWords(e.Value, out _):
                return "it needs a number of words";
            case ExpectationCheck.FileChanged or ExpectationCheck.FileUnchanged when !CanChangeFiles(tool):
                return $"{tool.Id} can't change files, so it can't be checked on that";
            case ExpectationCheck.FileChanged or ExpectationCheck.FileUnchanged:
                return PathProblem(e.Value);
            default:
                return null;
        }
    }

    internal static bool TryWords(string value, out int words) =>
        int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out words) && words > 0;

    /// <summary>A test's files stay inside its own folder, and can't set up git or Claude Code there.</summary>
    private static string? PathProblem(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "a file has no path";
        }

        var parts = path.Split('/');
        if (path.IndexOfAny(BadPathCharacters) >= 0 || path.Any(char.IsControl)
            || parts.Any(p => p.Length == 0 || p.Trim() != p || p is "." or ".." || p.EndsWith('.')))
        {
            return $"'{path}' isn't a plain relative path with forward slashes";
        }

        return parts.FirstOrDefault(p => SetupNames.Contains(p, StringComparer.OrdinalIgnoreCase)) is { } name
            ? $"'{path}' isn't allowed: {name} sets up git or Claude Code"
            : null;
    }

    private static IEnumerable<string> Repeated(IEnumerable<string> values) =>
        values.GroupBy(v => v, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key);
}

/// <summary>The expectations code can check, without the judge.</summary>
public static class CodeChecks
{
    /// <summary>Whether the answer and the files it changed meet the expectation, and what decided it.</summary>
    public static (bool Passed, string Evidence) Check(Expectation e, string answer, IReadOnlyList<string> changedFiles)
    {
        switch (e.Check)
        {
            case ExpectationCheck.Contains or ExpectationCheck.NotContains:
                var found = answer.ReplaceLineEndings("\n").Contains(e.Value.ReplaceLineEndings("\n"), StringComparison.OrdinalIgnoreCase);
                return (found == (e.Check == ExpectationCheck.Contains), found ? $"the answer contains \"{e.Value}\"" : $"the answer doesn't contain \"{e.Value}\"");

            case ExpectationCheck.MaxWords or ExpectationCheck.MinWords:
                _ = GuidedTestRules.TryWords(e.Value, out var limit);
                var words = answer.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
                return (e.Check == ExpectationCheck.MaxWords ? words <= limit : words >= limit, $"the answer has {words} words");

            case ExpectationCheck.FileChanged or ExpectationCheck.FileUnchanged:
                var changed = changedFiles.Contains(e.Value, StringComparer.Ordinal);
                return (changed == (e.Check == ExpectationCheck.FileChanged), changed ? $"{e.Value} was changed" : $"{e.Value} wasn't changed");

            default:
                throw new ArgumentOutOfRangeException(nameof(e), e.Check, "only the judge can check this");
        }
    }
}
