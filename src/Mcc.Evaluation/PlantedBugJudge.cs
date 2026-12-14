using System.Text.RegularExpressions;

namespace Mcc.Evaluation;

/// <summary>What the judge decided about one finding.</summary>
public enum Judgment
{
    /// <summary>It points at the planted bug.</summary>
    Caught,

    /// <summary>Not the bug, but the same tool version also reported it on the commit without the bug: a real, older problem.</summary>
    AlreadyThere,

    FalseAlarm,
}

public sealed record JudgedFinding(RecordedFinding Finding, Judgment Judgment);

/// <summary>The judge's decision on one run.</summary>
/// <param name="Failed">The run timed out, failed, or gave an invalid answer: not caught, no false alarms (ADR-0010 §6).</param>
/// <param name="CategoryMatched">A catching finding used the bug's expected category (or a subcategory of it).</param>
public sealed record RunJudgment(bool Caught, int FalseAlarms, int AlreadyThere, bool Failed, bool CategoryMatched, IReadOnlyList<JudgedFinding> Findings);

/// <summary>
/// The <c>planted-bug</c> judge (ADR-0010 §6). A finding catches the bug when it's in the bug's file and its lines
/// overlap the bug's lines widened by the tolerance. Any other finding is a false alarm, unless the same tool version
/// reported it on the clean variant too (same file, lines within the tolerance, after shifting for the lines the bug
/// added or removed): then it was already there.
/// </summary>
public static partial class PlantedBugJudge
{
    public static RunJudgment Judge(EvaluationCase c, EvaluationRecord run, IReadOnlyList<RecordedFinding> cleanFindings, int tolerance)
    {
        if (!run.Succeeded)
        {
            return new RunJudgment(false, 0, 0, true, false, []);
        }

        var shifts = Shifts(c.Patch);
        var judged = new List<JudgedFinding>();
        foreach (var finding in run.Findings)
        {
            var judgment = c.Locations.Any(bug => Near(finding.File, finding.LineStart, finding.LineEnd, bug.File, bug.LineStart, bug.LineEnd, tolerance))
                ? Judgment.Caught
                : cleanFindings.Any(clean => Near(finding.File, finding.LineStart, finding.LineEnd, clean.File,
                    Shift(shifts, clean.File, clean.LineStart), Shift(shifts, clean.File, clean.LineEnd), tolerance))
                    ? Judgment.AlreadyThere
                    : Judgment.FalseAlarm;
            judged.Add(new JudgedFinding(finding, judgment));
        }

        var caught = judged.Where(j => j.Judgment == Judgment.Caught).ToList();
        var categoryMatched = c.ExpectedCategory is { } expected
            && caught.Any(j => j.Finding.Category == expected || j.Finding.Category.StartsWith(expected + ".", StringComparison.Ordinal));
        return new RunJudgment(caught.Count > 0, judged.Count(j => j.Judgment == Judgment.FalseAlarm),
            judged.Count(j => j.Judgment == Judgment.AlreadyThere), false, categoryMatched, judged);
    }

    /// <summary>Whether two line ranges in the same file are within <paramref name="tolerance"/> lines of each other.</summary>
    public static bool Near(string fileA, int startA, int endA, string fileB, int startB, int endB, int tolerance) =>
        SameFile(fileA, fileB) && startA <= endB + tolerance && startB <= endA + tolerance;

    private static bool SameFile(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.Ordinal);

    private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('.', '/');

    /// <summary>For each file the patch changes: (line after which, lines added minus removed), from its hunk headers.</summary>
    private static Dictionary<string, List<(int After, int Delta)>> Shifts(string patch)
    {
        var shifts = new Dictionary<string, List<(int, int)>>(StringComparer.Ordinal);
        string? file = null;
        foreach (var line in patch.Split('\n'))
        {
            if (line.StartsWith("+++ b/", StringComparison.Ordinal))
            {
                file = Normalize(line[6..].TrimEnd('\r'));
                shifts[file] = [];
            }
            else if (file is not null && HunkRegex().Match(line) is { Success: true } hunk)
            {
                var oldStart = int.Parse(hunk.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                var oldCount = hunk.Groups[2].Success ? int.Parse(hunk.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
                var newCount = hunk.Groups[4].Success ? int.Parse(hunk.Groups[4].Value, System.Globalization.CultureInfo.InvariantCulture) : 1;
                shifts[file].Add((oldStart + oldCount - 1, newCount - oldCount));
            }
        }

        return shifts;
    }

    /// <summary>A line of the clean file, renumbered as it is in the bugged file.</summary>
    private static int Shift(Dictionary<string, List<(int After, int Delta)>> shifts, string file, int line) =>
        shifts.TryGetValue(Normalize(file), out var hunks) ? line + hunks.Where(h => h.After < line).Sum(h => h.Delta) : line;

    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex HunkRegex();
}
