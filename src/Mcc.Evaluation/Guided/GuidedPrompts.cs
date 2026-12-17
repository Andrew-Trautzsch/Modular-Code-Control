using System.Globalization;
using System.Text;

namespace Mcc.Evaluation.Guided;

/// <summary>What the person asked for.</summary>
/// <param name="Request">What should be better.</param>
/// <param name="Guidance">Rules, examples, things not to change. Optional.</param>
public sealed record GuidedRequest(string Request, string? Guidance = null);

/// <summary>One change the improver made, the goal it's for, and why.</summary>
public sealed record GuidedChange(string What, string Why, string Goal);

/// <summary>An expectation a run didn't meet, with the reason it failed.</summary>
public sealed record FailedExpectation(Expectation Expectation, string Reason, int FailedRuns, int Runs);

/// <summary>How a version did on one practice test, as the improver sees it.</summary>
/// <param name="Answer">An answer that failed something (the first such repeat); null when everything passed.</param>
public sealed record PracticeOutcome(GuidedTest Test, double Score, IReadOnlyList<FailedExpectation> Failed, string? Answer, string? Diff);

/// <summary>An earlier attempt of the session: what it changed, and how it did on the practice tests.</summary>
/// <param name="Problems">The rules it broke. When there are any, it was refused and never ran, so it has no outcomes.</param>
public sealed record GuidedAttempt(
    int Number, string SkillMd, IReadOnlyList<GuidedChange> Changes, IReadOnlyList<PracticeOutcome> Outcomes, IReadOnlyList<string>? Problems = null);

/// <summary>The tasks MCC gives its three agents (ADR-0011 §8), and the rules a proposal has to follow.</summary>
public static class GuidedPrompts
{
    /// <summary>A proposal may always be this long, however short the current instructions are.</summary>
    public const int MinLengthLimit = 6_000;

    private const int MaxAnswer = 60_000;

    private const int MaxAnswerForImprover = 4_000;

    private const int MaxFileForImprover = 3_000;

    /// <summary>File names any project may have, so instructions can name them without copying a test.</summary>
    private static readonly HashSet<string> CommonFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "README.md", "CHANGELOG.md", "CONTRIBUTING.md", "LICENSE", "package.json", "tsconfig.json", "pyproject.toml", "requirements.txt",
        "Dockerfile", "Makefile", ".gitignore", ".editorconfig", ".env", "pom.xml", "build.gradle", "Cargo.toml", "go.mod",
    };

    /// <summary>The test writer's task.</summary>
    public static string Writer(GuidedRequest request, string toolYaml, string skill, string? outputSchema)
    {
        var p = new StringBuilder("Write the goals and tests for this tool, following your own instructions (SKILL.md).\n\n");
        Owner(p, request);
        p.Append("## The tool's tool.yaml\n\n").Append(Fence(toolYaml, "yaml"));
        p.Append("## The tool's SKILL.md\n\n").Append(Fence(skill, "markdown"));
        if (outputSchema is not null)
        {
            p.Append("## The schema its answer follows\n\n").Append(Fence(outputSchema, "json"));
        }

        return Finish(p);
    }

    /// <summary>The judge's task: one test and one answer. Nothing about versions, goals, or the owner's guidance.</summary>
    public static string Judge(GuidedTest test, string answer, string? diff)
    {
        var p = new StringBuilder("Judge this answer, following your own instructions (SKILL.md).\n\n# The situation\n\n");
        Situation(p, test, int.MaxValue);
        p.Append("# The answer\n\n").Append(Fence(Cut(answer, MaxAnswer), ""));
        p.Append("# The files it changed\n\n").Append(string.IsNullOrWhiteSpace(diff) ? "None.\n\n" : Fence(Cut(diff, MaxAnswer), "diff"));
        p.Append("# The expectations\n\n");
        foreach (var e in test.Expectations.Where(e => e.Check == ExpectationCheck.Judge))
        {
            p.Append(CultureInfo.InvariantCulture, $"- {e.Id}: {OneLine(e.Text)}\n");
        }

        return Finish(p);
    }

    /// <summary>The improver's task. <paramref name="outcomes"/> and the attempts' outcomes are of practice tests only.</summary>
    /// <param name="toolYaml">With the allowed permissions already in it, so it says what the new version can do.</param>
    /// <param name="allowed">New permissions the owner allowed. The current version ran without them.</param>
    /// <param name="ruleChanges">Rules of the current instructions that the owner knows the request replaces.</param>
    public static string Improver(
        GuidedRequest request, IReadOnlyList<TestGoal> goals, string toolYaml, string skill, IReadOnlyList<PracticeOutcome> outcomes,
        IReadOnlyList<GuidedAttempt> attempts, IReadOnlyList<ToolPermission>? allowed = null, IReadOnlyList<RuleChange>? ruleChanges = null)
    {
        var p = new StringBuilder("Rewrite this tool's instructions, following your own instructions (SKILL.md).\n\n");
        Owner(p, request);
        p.Append("## The goals\n\n");
        foreach (var g in goals)
        {
            p.Append(CultureInfo.InvariantCulture, $"- {g.Id}: {OneLine(g.Text)}\n");
        }

        p.Append("\n## The tool's tool.yaml\n\n").Append(Fence(toolYaml, "yaml"));
        if (allowed is { Count: > 0 })
        {
            p.Append("## New permissions\n\nThe owner allowed these for your version, and the tool.yaml above already has them. The current version answered the tests below without them. Say in the instructions when and how to use them.\n\n");
            foreach (var a in allowed)
            {
                p.Append(CultureInfo.InvariantCulture, $"- {Describe(a)}: {OneLine(a.Why)}\n");
            }

            p.Append('\n');
        }

        p.Append("## The tool's current SKILL.md\n\n").Append(Fence(skill, "markdown"));
        if (ruleChanges is { Count: > 0 })
        {
            p.Append("## Rules the request replaces\n\nThe owner knows that the request changes these parts of the current instructions. Don't leave the old rule next to the new one.\n\n");
            foreach (var r in ruleChanges)
            {
                p.Append(CultureInfo.InvariantCulture, $"- \"{OneLine(r.Current)}\" becomes: {OneLine(r.Becomes)}\n");
            }

            p.Append('\n');
        }

        var failed = outcomes.Where(o => o.Failed.Count > 0).ToList();
        p.Append(CultureInfo.InvariantCulture, $"## Failed tests ({failed.Count} of {outcomes.Count})\n\n");
        foreach (var o in failed)
        {
            p.Append(CultureInfo.InvariantCulture, $"### {o.Test.Id}: {OneLine(o.Test.Title)} ({Goal(o.Test)})\n\n");
            Situation(p, o.Test, MaxFileForImprover);
            p.Append("What the tool answered:\n\n").Append(Fence(Cut(o.Answer ?? "(nothing)", MaxAnswerForImprover), ""));
            if (!string.IsNullOrWhiteSpace(o.Diff))
            {
                p.Append("What it changed:\n\n").Append(Fence(Cut(o.Diff, MaxAnswerForImprover), "diff"));
            }

            p.Append("What it didn't meet:\n\n");
            Failures(p, o);
            p.Append('\n');
        }

        var passed = outcomes.Where(o => o.Failed.Count == 0).ToList();
        if (passed.Count > 0)
        {
            p.Append(CultureInfo.InvariantCulture, $"## Passed tests ({passed.Count} of {outcomes.Count}): don't lose these\n\n");
            foreach (var o in passed)
            {
                p.Append(CultureInfo.InvariantCulture, $"- {o.Test.Id}: {OneLine(o.Test.Title)} ({Goal(o.Test)}): {string.Join(" ", o.Test.Expectations.Select(e => OneLine(e.Text)))}\n");
            }

            p.Append('\n');
        }

        if (attempts.Count > 0)
        {
            var before = outcomes.ToDictionary(o => o.Test.Id, o => o.Score, StringComparer.Ordinal);
            p.Append(CultureInfo.InvariantCulture, $"## Your earlier attempts ({attempts.Count})\n\nEach started from the current SKILL.md above.\n\n");
            foreach (var a in attempts)
            {
                p.Append(CultureInfo.InvariantCulture, $"### Attempt {a.Number}\n\nWhat it changed:\n\n");
                foreach (var c in a.Changes)
                {
                    p.Append(CultureInfo.InvariantCulture, $"- {OneLine(c.What)} ({c.Goal}: {OneLine(c.Why)})\n");
                }

                if (a.Problems is { Count: > 0 })
                {
                    p.Append("\nIt was refused without being tested, because it broke these rules:\n\n");
                    foreach (var problem in a.Problems)
                    {
                        p.Append(CultureInfo.InvariantCulture, $"- {OneLine(problem)}\n");
                    }
                }
                else
                {
                    p.Append("\nHow the tests went, as the share of expectations met, with the current instructions and with this attempt:\n\n");
                    foreach (var o in a.Outcomes)
                    {
                        var old = before.TryGetValue(o.Test.Id, out var b) ? b.ToString("0%", CultureInfo.InvariantCulture) : "–";
                        p.Append(CultureInfo.InvariantCulture, $"- {o.Test.Id} ({Goal(o.Test)}): {old} → {o.Score.ToString("0%", CultureInfo.InvariantCulture)}\n");
                    }
                }

                var missing = a.Outcomes.Where(o => o.Failed.Count > 0).ToList();
                if (missing.Count > 0)
                {
                    p.Append("\nWhat it still didn't meet:\n\n");
                    foreach (var o in missing)
                    {
                        Failures(p, o, o.Test.Id + ": ");
                    }
                }

                p.Append("\nThe instructions it proposed:\n\n").Append(Fence(a.SkillMd, "markdown"));
            }
        }

        return Finish(p);
    }

    /// <summary>The improver's rules that code can check. Each problem is a reason to refuse the proposal.</summary>
    /// <param name="tests">
    /// The practice tests: the ones the improver saw, so could copy from. A refusal is shown to it, so checking the
    /// final-check tests here would tell it what they contain.
    /// </param>
    public static IReadOnlyList<string> CheckRules(string currentSkill, string proposed, GuidedRequest request, IReadOnlyCollection<GuidedTest> tests)
    {
        var problems = new List<string>();
        if (proposed.ReplaceLineEndings("\n").Trim() == currentSkill.ReplaceLineEndings("\n").Trim())
        {
            problems.Add("it's the same as the current SKILL.md");
        }

        var limit = Math.Max(2 * currentSkill.Length, MinLengthLimit);
        if (proposed.Length > limit)
        {
            problems.Add(string.Create(CultureInfo.InvariantCulture, $"the new SKILL.md is {proposed.Length:N0} characters, and at most {limit:N0} are allowed"));
        }

        if (Improvement.FrontmatterName(currentSkill) is { } name && Improvement.FrontmatterName(proposed) != name)
        {
            problems.Add($"the frontmatter's name must stay '{name}'");
        }

        // Names the owner used are theirs to use; names that only the tests have mean the proposal copied a situation.
        var known = string.Join('\n', currentSkill, request.Request, request.Guidance ?? "");
        var names = tests.SelectMany(t => t.AllFiles()).SelectMany(f => new[] { f.Path, f.Path[(f.Path.LastIndexOf('/') + 1)..] })
            .Where(n => n.Length >= 4 && !CommonFiles.Contains(n)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var copied in names.Where(n => proposed.Contains(n, StringComparison.OrdinalIgnoreCase) && !known.Contains(n, StringComparison.OrdinalIgnoreCase)))
        {
            problems.Add($"the new SKILL.md names '{copied}' from a test; it must give general guidance only");
        }

        problems.AddRange(CopiedText.Find(proposed, known, tests));
        return problems;
    }

    /// <summary>A code block whose fence is longer than any run of backticks inside it, so the text can't close it early.</summary>
    internal static string Fence(string text, string language)
    {
        int longest = 0, current = 0;
        foreach (var c in text)
        {
            current = c == '`' ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }

        var fence = new string('`', Math.Max(3, longest + 1));
        return $"{fence}{language}\n{text.TrimEnd()}\n{fence}\n\n";
    }

    /// <summary>A permission in a few words.</summary>
    public static string Describe(ToolPermission p) => p.Ability == Core.Tools.ToolAbility.Run
        ? "run " + string.Join(", ", (p.Commands ?? []).Select(c => $"`{c}`"))
        : "change files";

    private static void Owner(StringBuilder p, GuidedRequest request)
    {
        p.Append("## What should be better, in the owner's words\n\n").Append(request.Request.Trim()).Append("\n\n");
        if (!string.IsNullOrWhiteSpace(request.Guidance))
        {
            p.Append("## The owner's guidance\n\n").Append(request.Guidance.Trim()).Append("\n\n");
        }
    }

    private static void Situation(StringBuilder p, GuidedTest test, int maxFile)
    {
        p.Append("What the tool was asked:\n\n").Append(string.IsNullOrWhiteSpace(test.Task) ? "(It was given no task.)\n\n" : Fence(test.Task, ""));
        var history = test.History ?? [];
        Files(p, history.Count > 0 ? "The project's files in its first commit:" : test.ChangedFiles.Count > 0 ? "The files before the change:" : "The files it could read:",
            test.Files, maxFile);
        for (var i = 0; i < history.Count; i++)
        {
            var heading = string.Create(CultureInfo.InvariantCulture, $"Commit {i + 2}, made on {history[i].Date}: \"{OneLine(history[i].Message)}\". The files it changed:");
            if (history[i].Files.Count == 0)
            {
                p.Append(heading).Append(" none.\n\n");
            }

            Files(p, heading, history[i].Files, maxFile);
        }

        Files(p, "The files after the change (the ones it touches):", test.ChangedFiles, maxFile);
    }

    private static void Files(StringBuilder p, string heading, IReadOnlyList<TestFile> files, int max)
    {
        if (files.Count == 0)
        {
            return;
        }

        p.Append(heading).Append("\n\n");
        foreach (var f in files)
        {
            p.Append(CultureInfo.InvariantCulture, $"`{f.Path}`{(f.Deleted ? " (deleted)\n\n" : "\n\n")}");
            if (!f.Deleted)
            {
                p.Append(Fence(Cut(f.Content, max), ""));
            }
        }
    }

    private static void Failures(StringBuilder p, PracticeOutcome o, string prefix = "")
    {
        foreach (var f in o.Failed)
        {
            p.Append(CultureInfo.InvariantCulture, $"- {prefix}{OneLine(f.Expectation.Text)} Why not: {OneLine(f.Reason)} ({f.FailedRuns} of {f.Runs} runs)\n");
        }
    }

    private static string Goal(GuidedTest test) => test.IsKeep() ? "keep working" : test.Goal;

    private static string OneLine(string text) => text.ReplaceLineEndings(" ").Trim();

    private static string Cut(string text, int max) =>
        text.Length <= max ? text : string.Create(CultureInfo.InvariantCulture, $"{text[..max]}\n… ({text.Length - max:N0} more characters)");

    private static string Finish(StringBuilder p) => p.ToString().ReplaceLineEndings("\n").TrimEnd() + "\n";
}
