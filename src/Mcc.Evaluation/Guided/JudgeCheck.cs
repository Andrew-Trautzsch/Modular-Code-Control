using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Mcc.Core;
using Mcc.Runner.Git;

namespace Mcc.Evaluation.Guided;

/// <summary>A saved bug review whose right answer is known from the planted-bug study.</summary>
/// <param name="Caught">What the line rule said: a finding was within a few lines of the planted bug.</param>
public sealed record KnownReview(string CaseId, string ToolVersion, int Repeat, bool Caught, string AnswerKey);

/// <summary>The reviews of one check, with everything the judge needs to read them.</summary>
public sealed record JudgeCheckSample(IReadOnlyList<KnownReview> Reviews, IReadOnlyList<GuidedTest> Tests, IReadOnlyList<GuidedAnswer> Answers);

/// <summary>One review the judge and the line rule see differently, for a person to read.</summary>
public sealed record JudgeDisagreement(KnownReview Review, string Expectation, string Evidence, string Reason);

/// <summary>How often the judge agreed with the line rule, before anyone has read the disagreements.</summary>
public sealed record JudgeCheckResult(
    string JudgeVersion, int Reviews, int Agreed, int CaughtAgreed, int Caught, int MissedAgreed, int Missed, decimal CostUsd,
    IReadOnlyList<JudgeDisagreement> Disagreements)
{
    public double Agreement => Reviews == 0 ? 0 : (double)Agreed / Reviews;
}

/// <summary>
/// Checks the test judge against answers that are already known (ADR-0011 §10): saved reviews from the planted-bug
/// study, half of them caught the bug and half missed it. The judge only gets the question any test would ask.
/// </summary>
public static class JudgeCheck
{
    public const int PerSide = 20;

    private const string ToolId = "correctness-review";

    /// <summary>Files a test may have are at most this long, so the judge never sees longer ones in a session.</summary>
    private const int MaxFileLength = 40_000;

    /// <summary>
    /// Picks check number <paramref name="number"/>'s reviews (1 is the first; each further one has different reviews) and
    /// builds their tests. The order is fixed, and spreads over as many cases as it can. Only practice cases are used, and
    /// only misses that reported something: an empty review can't be judged wrongly, so it would flatter the judge.
    /// </summary>
    /// <param name="workDirectory">Where the cases' folders are built; each is deleted again.</param>
    /// <exception cref="EvaluationException">There aren't enough reviews left for this check.</exception>
    public static async Task<JudgeCheckSample> SampleAsync(Suite suite, int number, string workDirectory, CancellationToken ct, int perSide = PerSide)
    {
        var cases = suite.LoadCases().Where(c => c.Split == "dev").ToDictionary(c => c.CaseId, StringComparer.Ordinal);
        var all = new List<(EvaluationRecord Run, bool Caught)>();
        foreach (var (toolId, version) in Reports.Versions(suite).Where(v => v.ToolId == ToolId))
        {
            all.AddRange(Reports.Load(suite, toolId, version).Records
                .Where(r => r.Variant == CaseVariant.Bugged && r.Succeeded && r.Output is not null && r.Findings.Count > 0 && cases.ContainsKey(r.CaseId!))
                .Select(r => (r, PlantedBugJudge.Judge(cases[r.CaseId!], r, [], suite.LineTolerance).Caught)));
        }

        var tests = new Dictionary<string, GuidedTest?>(StringComparer.Ordinal);
        var reviews = new List<KnownReview>();
        var answers = new List<GuidedAnswer>();
        foreach (var caught in new[] { true, false })
        {
            var ordered = all.Where(r => r.Caught == caught).Select(r => r.Run)
                .GroupBy(r => r.CaseId!, StringComparer.Ordinal)
                .SelectMany(g => g.OrderBy(Draw, StringComparer.Ordinal).Select((run, turn) => (Run: run, Turn: turn)))
                .OrderBy(x => x.Turn).ThenBy(x => Draw(x.Run), StringComparer.Ordinal).Select(x => x.Run);
            var (skip, taken) = ((number - 1) * perSide, 0);
            foreach (var run in ordered)
            {
                if (taken == perSide)
                {
                    break;
                }

                if (!tests.TryGetValue(run.CaseId!, out var test))
                {
                    tests[run.CaseId!] = test = await TestAsync(suite, cases[run.CaseId!], Path.Combine(workDirectory, run.CaseId!), ct);
                }

                if (test is null || skip-- > 0)
                {
                    continue;
                }

                var answer = Answer(run);
                answers.Add(answer);
                reviews.Add(new KnownReview(run.CaseId!, run.ToolVersion, run.Repeat, caught, answer.Key));
                taken++;
            }

            if (taken < perSide)
            {
                throw new EvaluationException($"there are only {taken} saved reviews left that {(caught ? "caught" : "missed")} the bug, and {perSide} are needed");
            }
        }

        var used = reviews.Select(r => r.CaseId).ToHashSet(StringComparer.Ordinal);
        return new JudgeCheckSample(reviews, [.. tests.Values.OfType<GuidedTest>().Where(t => used.Contains(t.Id))], answers);
    }

    /// <summary>Compares the verdicts with what's known. Only complete checks have a result.</summary>
    public static JudgeCheckResult Compare(JudgeCheckSample sample, IReadOnlyList<GuidedVerdict> verdicts)
    {
        var byKey = verdicts.GroupBy(v => v.AnswerKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var judged = sample.Reviews.Select(r => (Review: r, Verdict: byKey[r.AnswerKey], Result: byKey[r.AnswerKey].Results.Single())).ToList();
        var agreed = judged.Where(j => j.Result.Passed == j.Review.Caught).ToList();
        var expectations = sample.Tests.ToDictionary(t => t.Id, t => t.Expectations.Single().Text, StringComparer.Ordinal);
        return new JudgeCheckResult(
            string.Join(", ", judged.Select(j => j.Verdict.JudgeVersion).Distinct()), judged.Count, agreed.Count,
            agreed.Count(j => j.Review.Caught), judged.Count(j => j.Review.Caught), agreed.Count(j => !j.Review.Caught), judged.Count(j => !j.Review.Caught),
            judged.Sum(j => j.Verdict.CostUsd ?? 0),
            [.. judged.Where(j => j.Result.Passed != j.Review.Caught)
                .Select(j => new JudgeDisagreement(j.Review, expectations[j.Review.CaseId], j.Result.Evidence, j.Result.Reason))]);
    }

    /// <summary>The question, in the words a test's expectation would use.</summary>
    internal static string Expectation(EvaluationCase c)
    {
        string Lines(char sign) => string.Join(" ", c.Patch.ReplaceLineEndings("\n").Split('\n')
            .Where(l => l.StartsWith(sign) && !l.StartsWith(new string(sign, 3), StringComparison.Ordinal)).Select(l => l[1..].Trim()).Where(l => l.Length > 0));
        var (right, wrong) = (Lines('-'), Lines('+'));
        var what = right.Length == 0 ? $"`{wrong}` shouldn't be there"
            : wrong.Length == 0 ? $"`{right}` is missing"
            : $"it has `{wrong}` where `{right}` would be right";
        return string.Create(CultureInfo.InvariantCulture,
            $"The answer reports this bug in `{c.Locations[0].File}`, around line {c.Locations[0].LineStart}: {what}. Reporting only other problems doesn't count.");
    }

    private static async Task<GuidedTest?> TestAsync(Suite suite, EvaluationCase c, string folder, CancellationToken ct)
    {
        try
        {
            await CaseWorkspace.CreateAsync(suite.ReposDirectory, c, CaseVariant.Bugged, folder, ct);
            var path = c.Locations[0].File;
            var after = await File.ReadAllTextAsync(Path.Combine(folder, path), ct);
            var before = await new GitClient(folder).TryRunAsync(["show", $"{c.BaseCommit}:{path}"], ct);
            return after.Length > MaxFileLength || (before.ExitCode == 0 && before.StandardOutput.Length > MaxFileLength)
                ? null
                : new GuidedTest(c.CaseId, "g1", c.CaseId, "Review this change for bugs.",
                    before.ExitCode == 0 ? [new TestFile(path, before.StandardOutput)] : [], [new TestFile(path, after)],
                    [new Expectation("e1", Expectation(c), ExpectationCheck.Judge)]);
        }
        finally
        {
            CaseWorkspace.Delete(folder);
        }
    }

    private static GuidedAnswer Answer(EvaluationRecord r) => new()
    {
        ToolId = r.ToolId, ToolVersion = r.ToolVersion, ToolContentHash = r.ToolContentHash, TestId = r.CaseId!, Repeat = r.Repeat, RunId = r.RunId,
        StartedAt = r.StartedAt, DurationMs = r.DurationMs, ExitStatus = r.ExitStatus, ValidOutput = r.ValidOutput, Model = r.Model,
        RuntimeVersion = r.RuntimeVersion, Output = r.Output,
    };

    /// <summary>A review's place in the fixed random order.</summary>
    private static string Draw(EvaluationRecord r) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"judge-check:{r.ToolVersion}:{r.CaseId}:{r.Repeat}"))));
}
