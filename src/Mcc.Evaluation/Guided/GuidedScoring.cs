using System.Globalization;

namespace Mcc.Evaluation.Guided;

/// <summary>How one expectation went over a version's repeats.</summary>
public sealed record ExpectationScore(string Id, int Passed, int Runs);

/// <summary>A version's score on one test: the share of its expectations that passed, averaged over the repeats (ADR-0011 §5).</summary>
public sealed record GuidedTestScore(string TestId, double Score, IReadOnlyList<ExpectationScore> Expectations);

/// <summary>Two versions on the same tests.</summary>
/// <param name="Difference">After minus before, with its 95% interval over the tests.</param>
/// <param name="Up">How many tests scored higher after.</param>
public sealed record GuidedComparison(int Tests, double Before, double After, Estimate Difference, int Up, int Down, int Same);

/// <summary>A "keep working" expectation that always passed before and always fails now.</summary>
public sealed record BrokenExpectation(string TestId, string ExpectationId);

public enum GuidedResultKind
{
    /// <summary>Clearly higher on the final check, and nothing broke.</summary>
    Improved,

    /// <summary>Higher and nothing broke, but it could be chance.</summary>
    LooksBetter,
    NotBetter,
}

/// <summary>What a session found, with why in plain words (ADR-0011 §7).</summary>
/// <param name="FinalCheck">Null when no attempt beat the current version on the practice tests, so the final check wasn't run.</param>
public sealed record GuidedResult(GuidedResultKind Kind, string Reason, GuidedComparison? FinalCheck, IReadOnlyList<BrokenExpectation> Broken);

/// <summary>Guided improvement's arithmetic (ADR-0011 §5–7). Everything is computed from the saved runs and verdicts.</summary>
public static class GuidedScoring
{
    public const int Repeats = 2;

    public const int MaxAttempts = 3;

    /// <summary>At this practice score or more, the current version already does what was asked: there's no room to show anything.</summary>
    public const double AlreadyGood = 0.90;

    /// <summary>At this practice score or more, no further attempt is made.</summary>
    public const double GoodEnough = 0.95;

    private const double Tolerance = 1e-9;

    /// <summary>A version's scores on the tests that have all their repeats judged.</summary>
    public static IReadOnlyList<GuidedTestScore> Score(
        IReadOnlyList<GuidedTest> tests, string version, string contentHash, IReadOnlyList<GuidedVerdict> verdicts, IReadOnlyList<VerdictOverride> overrides)
    {
        var byKey = verdicts.GroupBy(v => v.AnswerKey, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);
        var scores = new List<GuidedTestScore>();
        foreach (var test in tests)
        {
            var runs = Enumerable.Range(1, Repeats)
                .Select(r => byKey.GetValueOrDefault(GuidedAnswer.KeyOf(version, contentHash, test.Id, r)))
                .OfType<GuidedVerdict>()
                .Select(v => Passed(v, overrides))
                .ToList();
            if (runs.Count < Repeats)
            {
                continue;
            }

            var expectations = test.Expectations
                .Select(e => new ExpectationScore(e.Id, runs.Count(r => r.GetValueOrDefault(e.Id)), runs.Count))
                .ToList();
            scores.Add(new GuidedTestScore(test.Id, expectations.Average(e => (double)e.Passed / e.Runs), expectations));
        }

        return scores;
    }

    /// <summary>Each expectation's outcome in one verdict, with the person's corrections.</summary>
    public static IReadOnlyDictionary<string, bool> Passed(GuidedVerdict verdict, IReadOnlyList<VerdictOverride> overrides)
    {
        var passed = verdict.Results.ToDictionary(r => r.Id, r => r.Passed, StringComparer.Ordinal);
        foreach (var o in overrides.Where(o => o.AnswerKey == verdict.AnswerKey).OrderBy(o => o.At))
        {
            passed[o.ExpectationId] = o.Passed;
        }

        return passed;
    }

    /// <summary>The average over the tests; 0 without any.</summary>
    public static double Average(IReadOnlyCollection<GuidedTestScore> scores) => scores.Count == 0 ? 0 : scores.Average(s => s.Score);

    /// <summary>Paired: only the tests both versions have scores for.</summary>
    public static GuidedComparison Compare(IReadOnlyList<GuidedTestScore> before, IReadOnlyList<GuidedTestScore> after)
    {
        var old = before.ToDictionary(s => s.TestId, s => s.Score, StringComparer.Ordinal);
        var pairs = after.Where(s => old.ContainsKey(s.TestId)).Select(s => (Before: old[s.TestId], After: s.Score)).ToArray();
        if (pairs.Length == 0)
        {
            return new GuidedComparison(0, 0, 0, new Estimate(0, 0, 0), 0, 0, 0);
        }

        var changes = pairs.Select(p => p.After - p.Before).ToArray();
        return new GuidedComparison(
            pairs.Length, pairs.Average(p => p.Before), pairs.Average(p => p.After),
            Reports.Bootstrap(changes.Length, idx => idx.Average(i => changes[i]), changes.Average()),
            changes.Count(c => c > Tolerance), changes.Count(c => c < -Tolerance), changes.Count(c => Math.Abs(c) <= Tolerance));
    }

    /// <summary>The "keep working" expectations that passed in every repeat before and fail in every repeat after.</summary>
    public static IReadOnlyList<BrokenExpectation> Broken(
        IReadOnlyList<GuidedTest> tests, IReadOnlyList<GuidedTestScore> before, IReadOnlyList<GuidedTestScore> after)
    {
        var keep = tests.Where(t => t.IsKeep()).Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var old = before.ToDictionary(s => s.TestId, StringComparer.Ordinal);
        return
        [
            .. after.Where(s => keep.Contains(s.TestId) && old.ContainsKey(s.TestId))
                .SelectMany(s => s.Expectations
                    .Where(e => e.Passed == 0 && old[s.TestId].Expectations.Any(o => o.Id == e.Id && o.Passed == o.Runs))
                    .Select(e => new BrokenExpectation(s.TestId, e.Id))),
        ];
    }

    /// <summary>
    /// The attempt to take to the final check: the highest practice score, the earliest on a tie. Null when none beats
    /// the current version. Never looks at the final-check tests.
    /// </summary>
    public static int? BestAttempt(double current, IReadOnlyList<double> attempts)
    {
        int? best = null;
        for (var i = 0; i < attempts.Count; i++)
        {
            if (attempts[i] > (best is { } b ? attempts[b] : current) + Tolerance)
            {
                best = i;
            }
        }

        return best;
    }

    /// <summary>Whether a score is at least a limit, without rounding errors deciding it.</summary>
    public static bool Reaches(double score, double limit) => score >= limit - Tolerance;

    /// <summary>
    /// What a version achieved over the current one: compared on the final-check tests, with anything broken looked for
    /// in every "keep working" test. <paramref name="after"/> is null when no attempt got that far.
    /// </summary>
    public static GuidedResult Result(
        IReadOnlyList<GuidedTest> tests, IReadOnlyDictionary<string, TestGroup> groups, (string Version, string ContentHash) before,
        (string Version, string ContentHash)? after, IReadOnlyList<GuidedVerdict> verdicts, IReadOnlyList<VerdictOverride> overrides)
    {
        if (after is not { } a)
        {
            return Decide(null, []);
        }

        var old = Score(tests, before.Version, before.ContentHash, verdicts, overrides);
        var @new = Score(tests, a.Version, a.ContentHash, verdicts, overrides);
        return Decide(Compare(In(old, groups, TestGroup.FinalCheck), In(@new, groups, TestGroup.FinalCheck)), Broken(tests, old, @new));
    }

    /// <summary>The scores of one group's tests.</summary>
    public static IReadOnlyList<GuidedTestScore> In(
        IReadOnlyList<GuidedTestScore> scores, IReadOnlyDictionary<string, TestGroup> groups, TestGroup group) =>
        [.. scores.Where(s => groups.TryGetValue(s.TestId, out var g) && g == group)];

    /// <summary>The result of the final check. Pass null when no attempt got that far.</summary>
    public static GuidedResult Decide(GuidedComparison? finalCheck, IReadOnlyList<BrokenExpectation> broken)
    {
        if (finalCheck is null)
        {
            return new GuidedResult(GuidedResultKind.NotBetter, "No attempt did better than the current version on the practice tests.", null, broken);
        }

        var numbers = string.Create(CultureInfo.InvariantCulture, $"{finalCheck.Before * 100:0}% → {finalCheck.After * 100:0}% on the final-check tests");
        if (broken.Count > 0)
        {
            var what = broken.Count == 1 ? "something the tool did before no longer works" : $"{broken.Count} things the tool did before no longer work";
            return new GuidedResult(GuidedResultKind.NotBetter, $"{numbers}, but {what}.", finalCheck, broken);
        }

        if (finalCheck.Difference.Value <= Tolerance)
        {
            return new GuidedResult(GuidedResultKind.NotBetter, $"{numbers}: no higher than before.", finalCheck, broken);
        }

        return finalCheck.Difference.Low > Tolerance
            ? new GuidedResult(GuidedResultKind.Improved, $"{numbers}, more than chance explains, and nothing broke.", finalCheck, broken)
            : new GuidedResult(GuidedResultKind.LooksBetter, $"{numbers}, and nothing broke, but a difference this size could be chance.", finalCheck, broken);
    }
}
