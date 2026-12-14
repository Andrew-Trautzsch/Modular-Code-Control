namespace Mcc.Evaluation;

/// <summary>One repeat of one case, as the judge saw it.</summary>
public sealed record RepeatScore(int Repeat, bool Failed, bool Caught, int FalseAlarms);

/// <summary>One case's result across its repeats.</summary>
/// <param name="CaughtShare">The share of its runs that caught the bug.</param>
/// <param name="FalseAlarms">False alarms per run, averaged over its runs.</param>
/// <param name="CaughtFindings">Findings that pointed at the bug, over all its runs (for precision).</param>
/// <param name="FalseAlarmFindings">False alarms over all its runs (for precision).</param>
public sealed record CaseScore(
    string CaseId, string Split, string Repo, string DefectType, int Runs, int FailedRuns, double CaughtShare, double FalseAlarms, double AlreadyThere,
    bool CategoryMatched, int CaughtFindings = 0, int FalseAlarmFindings = 0, IReadOnlyList<RepeatScore>? Repeats = null);

/// <summary>A tool version's report card on some cases (ADR-0010 §7). <see cref="Reports"/> adds confidence intervals.</summary>
/// <param name="CatchRate">The average over cases of the share of runs that caught the bug.</param>
/// <param name="FalseAlarmsPerCase">The average over cases of false alarms per run.</param>
/// <param name="Precision">Catching findings ÷ (catching findings + false alarms), over all runs; null with no findings.</param>
public sealed record ScoreSummary(
    int Cases, int Runs, int FailedRuns, int CleanRuns, double CatchRate, double FalseAlarmsPerCase, double? Precision, double CategoryMatchRate,
    long InputTokens, long OutputTokens, decimal CostUsd, double AverageSeconds, IReadOnlyList<CaseScore> CaseScores);

public static class Scoring
{
    /// <summary>Judges every bugged run against the same tool version's clean runs of its host commit, and sums up.</summary>
    public static ScoreSummary Summarize(IReadOnlyList<EvaluationCase> cases, IReadOnlyList<EvaluationRecord> records, int tolerance)
    {
        var clean = records.Where(r => r.Variant == CaseVariant.Clean && r.Succeeded)
            .GroupBy(r => r.HostCommit).ToDictionary(g => g.Key, g => (IReadOnlyList<RecordedFinding>)[.. g.SelectMany(r => r.Findings)]);
        var byCase = records.Where(r => r.Variant == CaseVariant.Bugged).GroupBy(r => r.CaseId!).ToDictionary(g => g.Key, g => g.ToList());

        var scores = new List<CaseScore>();
        var caughtFindings = 0;
        var falseAlarms = 0;
        foreach (var c in cases)
        {
            if (!byCase.TryGetValue(c.CaseId, out var runs))
            {
                continue;
            }

            runs = [.. runs.OrderBy(r => r.Repeat)];
            var judged = runs.Select(r => PlantedBugJudge.Judge(c, r, clean.GetValueOrDefault(c.HostCommit, []), tolerance)).ToList();
            var caseCaught = judged.Sum(j => j.Findings.Count(f => f.Judgment == Judgment.Caught));
            var caseFalseAlarms = judged.Sum(j => j.FalseAlarms);
            caughtFindings += caseCaught;
            falseAlarms += caseFalseAlarms;
            scores.Add(new CaseScore(c.CaseId, c.Split, c.Repo, c.DefectType, runs.Count, judged.Count(j => j.Failed),
                judged.Average(j => j.Caught ? 1.0 : 0.0), judged.Average(j => (double)j.FalseAlarms), judged.Average(j => (double)j.AlreadyThere),
                judged.Any(j => j.CategoryMatched), caseCaught, caseFalseAlarms,
                [.. runs.Zip(judged, (r, j) => new RepeatScore(r.Repeat, j.Failed, j.Caught, j.FalseAlarms))]));
        }

        var all = records.ToList();
        return new ScoreSummary(
            scores.Count, scores.Sum(s => s.Runs), scores.Sum(s => s.FailedRuns), all.Count(r => r.Variant == CaseVariant.Clean),
            scores.Count == 0 ? 0 : scores.Average(s => s.CaughtShare),
            scores.Count == 0 ? 0 : scores.Average(s => s.FalseAlarms),
            caughtFindings + falseAlarms == 0 ? null : (double)caughtFindings / (caughtFindings + falseAlarms),
            scores.Count == 0 ? 0 : scores.Average(s => s.CategoryMatched ? 1.0 : 0.0),
            all.Sum(r => r.InputTokens ?? 0), all.Sum(r => r.OutputTokens ?? 0), all.Sum(r => r.CostUsd ?? 0),
            all.Count == 0 ? 0 : all.Average(r => r.DurationMs) / 1000.0,
            scores);
    }
}
