using System.Globalization;
using System.Text;
using System.Text.Json;
using Mcc.Core;

namespace Mcc.Evaluation;

/// <summary>A number with its 95% confidence interval (a bootstrap over cases, ADR-0010 §7).</summary>
public sealed record Estimate(double Value, double Low, double High);

/// <summary>A tool version's numbers on part of the cases: one repository, or one bug type.</summary>
public sealed record Breakdown(string Key, int Cases, double CatchRate, double FalseAlarmsPerCase);

/// <summary>
/// How much one tool version's results change between its own repeats, on the same cases: the size of the chance
/// swings a difference between versions has to beat (ADR-0010 §8, the gate's tolerances).
/// </summary>
/// <param name="Cases">Cases with at least two repeats.</param>
/// <param name="Agreement">The share of those cases whose repeats all agreed on whether the bug was caught.</param>
/// <param name="CatchRateDifference">Repeat 2 minus repeat 1, per case, averaged; with its interval.</param>
/// <param name="FalseAlarmsDifference">Repeat 2 minus repeat 1, in false alarms per case.</param>
public sealed record RepeatVariation(int Cases, double Agreement, Estimate CatchRateDifference, Estimate FalseAlarmsDifference);

/// <summary>A tool version's report card on one group of a suite's cases (ADR-0010 §7).</summary>
/// <param name="ContentHash">The tool content the numbers come from (the most recent, if the version's content changed).</param>
/// <param name="IgnoredRuns">Runs left out because they were made with an earlier content of the same version.</param>
/// <param name="CostPerBugCaught">All runs' cost (clean runs included) ÷ the runs that caught their bug; null if none did.</param>
public sealed record VersionReport(
    string Suite, string Model, string ToolId, string Version, string? ContentHash, int IgnoredRuns, string Group,
    int Cases, int Runs, int FailedRuns, int CleanRuns,
    Estimate CatchRate, Estimate FalseAlarmsPerCase, Estimate? Precision, Estimate CategoryMatchRate,
    double FailedRunRate, long InputTokens, long OutputTokens, decimal CostUsd, decimal CostPerCase, decimal? CostPerBugCaught, double AverageSeconds,
    RepeatVariation? RepeatVariation, IReadOnlyList<Breakdown> ByRepository, IReadOnlyList<Breakdown> ByDefectType, IReadOnlyList<CaseScore> CaseScores);

public enum ComparisonVerdict
{
    Better,
    Worse,

    /// <summary>The interval of the difference includes 0 (ADR-0010 §7).</summary>
    NoClearDifference,
}

/// <summary>B minus A on one number, on the same cases.</summary>
public sealed record MetricDifference(string Metric, bool HigherIsBetter, double? A, double? B, Estimate? Difference, ComparisonVerdict Verdict);

/// <summary>One case whose result differs between the two versions.</summary>
public sealed record CaseChange(string CaseId, string Repo, string DefectType, double CaughtA, double CaughtB, double FalseAlarmsA, double FalseAlarmsB);

/// <summary>Two tool versions compared on the same cases of one group (paired, ADR-0010 §7).</summary>
/// <param name="Gains">Cases B caught more often than A.</param>
/// <param name="Losses">Cases B caught less often than A.</param>
public sealed record VersionComparison(
    string Suite, string Model, string Group, string A, string B, int PairedCases, IReadOnlyList<MetricDifference> Metrics,
    IReadOnlyList<CaseChange> Gains, IReadOnlyList<CaseChange> Losses, IReadOnlyList<CaseChange> FewerFalseAlarms, IReadOnlyList<CaseChange> MoreFalseAlarms);

/// <summary>
/// The numbers the paper's tables come from (ADR-0010 §7): report cards with 95% confidence intervals from a
/// bootstrap over cases (10,000 resamples, fixed seed), and paired comparisons of two versions. Everything is computed
/// from the results files, so it can be rebuilt at any time without running anything.
/// </summary>
public static class Reports
{
    public const int Resamples = 10_000;

    public const int Seed = 20261213;

    /// <summary>The tool versions with results for a suite's pinned model, as (tool id, version).</summary>
    public static IReadOnlyList<(string ToolId, string Version)> Versions(Suite suite)
    {
        if (!Directory.Exists(suite.ResultsDirectory))
        {
            return [];
        }

        return [.. Directory.EnumerateDirectories(suite.ResultsDirectory)
            .Select(Path.GetFileName)
            .Select(name => (Name: name!, At: name!.LastIndexOf('@')))
            .Where(x => x.At > 0 && File.Exists(Path.Combine(suite.ResultsDirectory, x.Name, "runs.jsonl")))
            .Select(x => (x.Name[..x.At], x.Name[(x.At + 1)..]))
            .OrderBy(v => v.Item1, StringComparer.Ordinal).ThenBy(v => v.Item2, StringComparer.Ordinal)];
    }

    /// <summary>A version's runs, keeping only its most recent content (a candidate can be saved again under the same version).</summary>
    public static (IReadOnlyList<EvaluationRecord> Records, string? ContentHash, int Ignored) Load(Suite suite, string toolId, string version)
    {
        var all = new ResultStore(suite.ResultsDirectory, toolId, version).ReadAll();
        if (all.Count == 0)
        {
            return ([], null, 0);
        }

        var hash = all.MaxBy(r => r.StartedAt)!.ToolContentHash;
        var kept = all.Where(r => r.ToolContentHash == hash).ToList();
        return (kept, hash, all.Count - kept.Count);
    }

    /// <summary>The groups a version has runs in, in the order calibration, dev, heldout.</summary>
    public static IReadOnlyList<string> Groups(IReadOnlyList<EvaluationRecord> records) =>
        [.. records.Select(r => r.Split).Distinct().OrderBy(GroupOrder).ThenBy(g => g, StringComparer.Ordinal)];

    public static VersionReport Report(Suite suite, IReadOnlyList<EvaluationCase> cases, string toolId, string version, string group)
    {
        var (records, hash, ignored) = Load(suite, toolId, version);
        return Report(suite, cases, toolId, version, group, records, hash, ignored);
    }

    public static VersionReport Report(
        Suite suite, IReadOnlyList<EvaluationCase> cases, string toolId, string version, string group, IReadOnlyList<EvaluationRecord> records,
        string? contentHash = null, int ignored = 0)
    {
        var inGroup = records.Where(r => r.Split == group).ToList();
        var summary = Scoring.Summarize([.. cases.Where(c => c.Split == group)], inGroup, suite.LineTolerance);
        var scores = summary.CaseScores;
        var caughtRuns = scores.Sum(s => s.CaughtShare * s.Runs);

        return new VersionReport(
            suite.Name, suite.Model, toolId, version, contentHash, ignored, group,
            summary.Cases, summary.Runs, summary.FailedRuns, summary.CleanRuns,
            Mean(scores, s => s.CaughtShare),
            Mean(scores, s => s.FalseAlarms),
            Ratio(scores, s => s.CaughtFindings, s => s.CaughtFindings + s.FalseAlarmFindings),
            Mean(scores, s => s.CategoryMatched ? 1.0 : 0.0),
            summary.Runs == 0 ? 0 : (double)summary.FailedRuns / summary.Runs,
            summary.InputTokens, summary.OutputTokens, summary.CostUsd,
            summary.Cases == 0 ? 0 : Math.Round(summary.CostUsd / summary.Cases, 6),
            caughtRuns < 0.5 ? null : Math.Round(summary.CostUsd / (decimal)caughtRuns, 6),
            summary.AverageSeconds,
            Variation(scores),
            Breakdowns(scores, s => s.Repo),
            Breakdowns(scores, s => s.DefectType),
            scores);
    }

    /// <summary>B against A on the cases both have results for in <paramref name="group"/>.</summary>
    public static VersionComparison Compare(Suite suite, IReadOnlyList<EvaluationCase> cases, (string ToolId, string Version) a, (string ToolId, string Version) b, string group)
    {
        var ra = Report(suite, cases, a.ToolId, a.Version, group);
        var rb = Report(suite, cases, b.ToolId, b.Version, group);
        return Compare(ra, rb);
    }

    public static VersionComparison Compare(VersionReport a, VersionReport b)
    {
        var byId = b.CaseScores.ToDictionary(s => s.CaseId, StringComparer.Ordinal);
        var pairs = a.CaseScores.Where(s => byId.ContainsKey(s.CaseId)).Select(s => (A: s, B: byId[s.CaseId])).ToList();

        var metrics = new List<MetricDifference>
        {
            Difference("catch_rate", true, pairs, s => s.CaughtShare),
            Difference("false_alarms_per_case", false, pairs, s => s.FalseAlarms),
            PrecisionDifference(pairs),
            Difference("category_match_rate", true, pairs, s => s.CategoryMatched ? 1.0 : 0.0),
        };

        CaseChange Change((CaseScore A, CaseScore B) p) =>
            new(p.A.CaseId, p.A.Repo, p.A.DefectType, p.A.CaughtShare, p.B.CaughtShare, p.A.FalseAlarms, p.B.FalseAlarms);

        return new VersionComparison(
            a.Suite, a.Model, a.Group, $"{a.ToolId}@{a.Version}", $"{b.ToolId}@{b.Version}", pairs.Count, metrics,
            [.. pairs.Where(p => p.B.CaughtShare > p.A.CaughtShare).Select(Change)],
            [.. pairs.Where(p => p.B.CaughtShare < p.A.CaughtShare).Select(Change)],
            [.. pairs.Where(p => p.B.FalseAlarms < p.A.FalseAlarms).Select(Change)],
            [.. pairs.Where(p => p.B.FalseAlarms > p.A.FalseAlarms).Select(Change)]);
    }

    /// <summary>Writes every version's report cards, and an index, to <paramref name="directory"/> (JSON and Markdown).</summary>
    /// <returns>The files written.</returns>
    public static IReadOnlyList<string> WriteAll(Suite suite, string directory)
    {
        var cases = suite.LoadCases();
        Directory.CreateDirectory(directory);
        var written = new List<string>();
        var index = new StringBuilder();
        index.AppendLine(CultureInfo.InvariantCulture, $"# {suite.Name} on {suite.Model}")
            .AppendLine()
            .AppendLine("Rebuilt from `benchmark/data/results/` with `mcc eval report`. Numbers and case IDs only. 95% intervals from a bootstrap over cases " +
                        $"({Resamples:N0} resamples, seed {Seed}). The rules are in docs/adr/0010-evaluation-rules.md.")
            .AppendLine()
            .AppendLine("| Tool version | Group | Cases | Runs | Catch rate | False alarms per case | Precision | Failed runs | Cost per case |")
            .AppendLine("|---|---|---|---|---|---|---|---|---|");

        foreach (var (toolId, version) in Versions(suite))
        {
            var (records, hash, ignored) = Load(suite, toolId, version);
            var reports = Groups(records).Select(g => Report(suite, cases, toolId, version, g, records, hash, ignored)).ToList();
            var name = $"{toolId}@{version}";
            written.Add(WriteFile(Path.Combine(directory, $"{name}.json"), JsonSerializer.Serialize(reports, Indented)));
            written.Add(WriteFile(Path.Combine(directory, $"{name}.md"), Markdown(reports)));
            foreach (var r in reports)
            {
                index.AppendLine(CultureInfo.InvariantCulture,
                    $"| [{name}]({name}.md) | {r.Group} | {r.Cases} | {r.Runs} | {Format(r.CatchRate, true)} | {Format(r.FalseAlarmsPerCase, false)} | " +
                    $"{(r.Precision is { } p ? Format(p, true) : "–")} | {r.FailedRuns} | ${r.CostPerCase.ToString("0.0000", CultureInfo.InvariantCulture)} |");
            }
        }

        written.Add(WriteFile(Path.Combine(directory, "README.md"), index.ToString()));
        return written;
    }

    /// <summary>Writes one comparison (JSON and Markdown) to <paramref name="directory"/>.</summary>
    public static IReadOnlyList<string> WriteComparison(VersionComparison comparison, string directory)
    {
        Directory.CreateDirectory(directory);
        var name = $"compare-{comparison.A}-vs-{comparison.B}-{comparison.Group}";
        return
        [
            WriteFile(Path.Combine(directory, $"{name}.json"), JsonSerializer.Serialize(comparison, Indented)),
            WriteFile(Path.Combine(directory, $"{name}.md"), Markdown(comparison)),
        ];
    }

    public static string Markdown(IReadOnlyList<VersionReport> reports)
    {
        var md = new StringBuilder();
        var first = reports.FirstOrDefault();
        if (first is null)
        {
            return "No runs yet.\n";
        }

        md.AppendLine(CultureInfo.InvariantCulture, $"# {first.ToolId}@{first.Version} on {first.Suite} ({first.Model})").AppendLine();
        md.AppendLine(CultureInfo.InvariantCulture, $"Tool content `{first.ContentHash}`.");
        if (first.IgnoredRuns > 0)
        {
            md.AppendLine(CultureInfo.InvariantCulture, $"{first.IgnoredRuns} run(s) made with an earlier content of this version are left out.");
        }

        foreach (var r in reports)
        {
            md.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"## {r.Group}: {r.Cases} cases, {r.Runs} runs, {r.CleanRuns} clean runs").AppendLine()
                .AppendLine("| Number | Value (95% interval) |").AppendLine("|---|---|")
                .AppendLine(CultureInfo.InvariantCulture, $"| Catch rate | {Format(r.CatchRate, true)} |")
                .AppendLine(CultureInfo.InvariantCulture, $"| False alarms per case | {Format(r.FalseAlarmsPerCase, false)} |")
                .AppendLine(CultureInfo.InvariantCulture, $"| Precision | {(r.Precision is { } p ? Format(p, true) : "– (no findings)")} |")
                .AppendLine(CultureInfo.InvariantCulture, $"| Right category | {Format(r.CategoryMatchRate, true)} |")
                .AppendLine(CultureInfo.InvariantCulture, $"| Failed runs | {r.FailedRuns} of {r.Runs} ({Percent(r.FailedRunRate)}) |")
                .AppendLine(CultureInfo.InvariantCulture, $"| Cost per case (API prices) | ${r.CostPerCase.ToString("0.0000", CultureInfo.InvariantCulture)} |")
                .AppendLine(CultureInfo.InvariantCulture, $"| Cost per bug caught | {(r.CostPerBugCaught is { } c ? "$" + c.ToString("0.0000", CultureInfo.InvariantCulture) : "–")} |")
                .AppendLine(CultureInfo.InvariantCulture, $"| Time per run | {r.AverageSeconds.ToString("0.0", CultureInfo.InvariantCulture)} s |")
                .AppendLine(CultureInfo.InvariantCulture, $"| Tokens (in / out) | {r.InputTokens:N0} / {r.OutputTokens:N0} |");

            if (r.RepeatVariation is { } v)
            {
                md.AppendLine().AppendLine(CultureInfo.InvariantCulture,
                    $"Between repeats ({v.Cases} cases): they agreed on catching the bug in {Percent(v.Agreement)} of cases; " +
                    $"repeat 2 minus repeat 1 is {Signed(v.CatchRateDifference, true)} in catch rate and {Signed(v.FalseAlarmsDifference, false)} in false alarms per case.");
            }

            md.AppendLine().AppendLine("| Repository | Cases | Catch rate | False alarms per case |").AppendLine("|---|---|---|---|");
            foreach (var b in r.ByRepository)
            {
                md.AppendLine(CultureInfo.InvariantCulture, $"| {b.Key} | {b.Cases} | {Percent(b.CatchRate)} | {b.FalseAlarmsPerCase.ToString("0.00", CultureInfo.InvariantCulture)} |");
            }

            md.AppendLine().AppendLine("| Bug type | Cases | Catch rate | False alarms per case |").AppendLine("|---|---|---|---|");
            foreach (var b in r.ByDefectType)
            {
                md.AppendLine(CultureInfo.InvariantCulture, $"| {b.Key} | {b.Cases} | {Percent(b.CatchRate)} | {b.FalseAlarmsPerCase.ToString("0.00", CultureInfo.InvariantCulture)} |");
            }

            md.AppendLine().AppendLine("| Case | Repository | Bug type | Runs | Caught | False alarms | Already there | Failed |").AppendLine("|---|---|---|---|---|---|---|---|");
            foreach (var s in r.CaseScores)
            {
                md.AppendLine(CultureInfo.InvariantCulture,
                    $"| {s.CaseId} | {s.Repo} | {s.DefectType} | {s.Runs} | {Percent(s.CaughtShare)} | {s.FalseAlarms.ToString("0.0", CultureInfo.InvariantCulture)} | " +
                    $"{s.AlreadyThere.ToString("0.0", CultureInfo.InvariantCulture)} | {s.FailedRuns} |");
            }
        }

        return md.ToString();
    }

    public static string Markdown(VersionComparison c)
    {
        var md = new StringBuilder();
        md.AppendLine(CultureInfo.InvariantCulture, $"# {c.B} against {c.A}, {c.Suite} {c.Group} ({c.Model})").AppendLine()
            .AppendLine(CultureInfo.InvariantCulture, $"Paired on {c.PairedCases} cases. Differences are B minus A with 95% intervals; an interval that includes 0 is \"no clear difference\".")
            .AppendLine().AppendLine("| Number | A | B | Difference (95% interval) | Verdict |").AppendLine("|---|---|---|---|---|");
        foreach (var m in c.Metrics)
        {
            var percent = m.Metric != "false_alarms_per_case";
            md.AppendLine(CultureInfo.InvariantCulture,
                $"| {m.Metric.Replace('_', ' ')} | {Plain(m.A, percent)} | {Plain(m.B, percent)} | {(m.Difference is { } d ? Signed(d, percent) : "–")} | {VerdictText(m.Verdict)} |");
        }

        void List(string title, IReadOnlyList<CaseChange> changes, bool caught)
        {
            md.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"## {title} ({changes.Count})");
            if (changes.Count == 0)
            {
                return;
            }

            md.AppendLine().AppendLine("| Case | Repository | Bug type | A | B |").AppendLine("|---|---|---|---|---|");
            foreach (var x in changes)
            {
                var a = caught ? Percent(x.CaughtA) : x.FalseAlarmsA.ToString("0.0", CultureInfo.InvariantCulture);
                var b = caught ? Percent(x.CaughtB) : x.FalseAlarmsB.ToString("0.0", CultureInfo.InvariantCulture);
                md.AppendLine(CultureInfo.InvariantCulture, $"| {x.CaseId} | {x.Repo} | {x.DefectType} | {a} | {b} |");
            }
        }

        List("Caught more often by B", c.Gains, true);
        List("Caught less often by B", c.Losses, true);
        List("Fewer false alarms with B", c.FewerFalseAlarms, false);
        List("More false alarms with B", c.MoreFalseAlarms, false);
        return md.ToString();
    }

    private static readonly JsonSerializerOptions Indented = new(ResultStore.Json) { WriteIndented = true };

    private static int GroupOrder(string group) => group switch
    {
        "calibration" => 0,
        "dev" => 1,
        "heldout" => 2,
        _ => 3,
    };

    private static string WriteFile(string path, string text)
    {
        File.WriteAllText(path, text.ReplaceLineEndings("\n"));
        return path;
    }

    private static Estimate Mean(IReadOnlyList<CaseScore> scores, Func<CaseScore, double> value)
    {
        var values = scores.Select(value).ToArray();
        return Bootstrap(values.Length, idx => idx.Average(i => values[i]), values.Length == 0 ? 0 : values.Average());
    }

    private static Estimate? Ratio(IReadOnlyList<CaseScore> scores, Func<CaseScore, int> numerator, Func<CaseScore, int> denominator)
    {
        var num = scores.Select(numerator).ToArray();
        var den = scores.Select(denominator).ToArray();
        if (den.Sum() == 0)
        {
            return null;
        }

        return Bootstrap(num.Length, idx =>
        {
            var d = idx.Sum(i => den[i]);
            return d == 0 ? double.NaN : (double)idx.Sum(i => num[i]) / d;
        }, (double)num.Sum() / den.Sum());
    }

    private static MetricDifference Difference(string metric, bool higherIsBetter, IReadOnlyList<(CaseScore A, CaseScore B)> pairs, Func<CaseScore, double> value)
    {
        if (pairs.Count == 0)
        {
            return new MetricDifference(metric, higherIsBetter, null, null, null, ComparisonVerdict.NoClearDifference);
        }

        var a = pairs.Select(p => value(p.A)).ToArray();
        var b = pairs.Select(p => value(p.B)).ToArray();
        var diff = Bootstrap(pairs.Count, idx => idx.Average(i => b[i] - a[i]), b.Average() - a.Average());
        return new MetricDifference(metric, higherIsBetter, a.Average(), b.Average(), diff, Judge(diff, higherIsBetter));
    }

    private static MetricDifference PrecisionDifference(IReadOnlyList<(CaseScore A, CaseScore B)> pairs)
    {
        static double? Precision(IEnumerable<CaseScore> s)
        {
            var list = s.ToList();
            var den = list.Sum(x => x.CaughtFindings + x.FalseAlarmFindings);
            return den == 0 ? null : (double)list.Sum(x => x.CaughtFindings) / den;
        }

        var pa = Precision(pairs.Select(p => p.A));
        var pb = Precision(pairs.Select(p => p.B));
        if (pa is null || pb is null)
        {
            return new MetricDifference("precision", true, pa, pb, null, ComparisonVerdict.NoClearDifference);
        }

        var diff = Bootstrap(pairs.Count, idx =>
        {
            var x = Precision(idx.Select(i => pairs[i].A));
            var y = Precision(idx.Select(i => pairs[i].B));
            return x is null || y is null ? double.NaN : y.Value - x.Value;
        }, pb.Value - pa.Value);
        return new MetricDifference("precision", true, pa, pb, diff, Judge(diff, true));
    }

    private static ComparisonVerdict Judge(Estimate difference, bool higherIsBetter) =>
        difference.Low > 0 ? (higherIsBetter ? ComparisonVerdict.Better : ComparisonVerdict.Worse)
        : difference.High < 0 ? (higherIsBetter ? ComparisonVerdict.Worse : ComparisonVerdict.Better)
        : ComparisonVerdict.NoClearDifference;

    private static RepeatVariation? Variation(IReadOnlyList<CaseScore> scores)
    {
        var repeated = scores
            .Select(s => s.Repeats ?? [])
            .Where(r => r.Any(x => x.Repeat == 1) && r.Any(x => x.Repeat == 2))
            .Select(r => (One: r.First(x => x.Repeat == 1), Two: r.First(x => x.Repeat == 2), All: r))
            .ToList();
        if (repeated.Count == 0)
        {
            return null;
        }

        var caught = repeated.Select(r => (r.Two.Caught ? 1.0 : 0.0) - (r.One.Caught ? 1.0 : 0.0)).ToArray();
        var alarms = repeated.Select(r => (double)(r.Two.FalseAlarms - r.One.FalseAlarms)).ToArray();
        return new RepeatVariation(
            repeated.Count,
            repeated.Average(r => r.All.All(x => x.Caught == r.All[0].Caught) ? 1.0 : 0.0),
            Bootstrap(caught.Length, idx => idx.Average(i => caught[i]), caught.Average()),
            Bootstrap(alarms.Length, idx => idx.Average(i => alarms[i]), alarms.Average()));
    }

    private static IReadOnlyList<Breakdown> Breakdowns(IReadOnlyList<CaseScore> scores, Func<CaseScore, string> key) =>
        [.. scores.GroupBy(key).OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new Breakdown(g.Key, g.Count(), g.Average(s => s.CaughtShare), g.Average(s => s.FalseAlarms)))];

    /// <summary>The percentile interval of <paramref name="statistic"/> over resamples of n cases, with replacement.</summary>
    internal static Estimate Bootstrap(int n, Func<int[], double> statistic, double value)
    {
        if (n == 0)
        {
            return new Estimate(value, value, value);
        }

        var random = new Random(Seed);
        var stats = new List<double>(Resamples);
        var idx = new int[n];
        for (var b = 0; b < Resamples; b++)
        {
            for (var i = 0; i < n; i++)
            {
                idx[i] = random.Next(n);
            }

            var s = statistic(idx);
            if (!double.IsNaN(s))
            {
                stats.Add(s);
            }
        }

        if (stats.Count == 0)
        {
            return new Estimate(value, value, value);
        }

        stats.Sort();
        return new Estimate(value, Percentile(stats, 0.025), Percentile(stats, 0.975));
    }

    private static double Percentile(List<double> sorted, double p)
    {
        var position = p * (sorted.Count - 1);
        var lower = (int)Math.Floor(position);
        var upper = Math.Min(lower + 1, sorted.Count - 1);
        return sorted[lower] + ((sorted[upper] - sorted[lower]) * (position - lower));
    }

    private static string Format(Estimate e, bool percent) => percent
        ? $"{Percent(e.Value)} ({Percent(e.Low)}–{Percent(e.High)})"
        : string.Create(CultureInfo.InvariantCulture, $"{e.Value:0.00} ({e.Low:0.00}–{e.High:0.00})");

    private static string Signed(Estimate e, bool percent) => percent
        ? string.Create(CultureInfo.InvariantCulture, $"{e.Value * 100:+0.0;-0.0;0.0} points ({e.Low * 100:+0.0;-0.0;0.0} to {e.High * 100:+0.0;-0.0;0.0})")
        : string.Create(CultureInfo.InvariantCulture, $"{e.Value:+0.00;-0.00;0.00} ({e.Low:+0.00;-0.00;0.00} to {e.High:+0.00;-0.00;0.00})");

    private static string Plain(double? v, bool percent) => v is not { } x ? "–" : percent ? Percent(x) : x.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Percent(double v) => string.Create(CultureInfo.InvariantCulture, $"{v * 100:0.0}%");

    private static string VerdictText(ComparisonVerdict v) => v switch
    {
        ComparisonVerdict.Better => "better",
        ComparisonVerdict.Worse => "worse",
        _ => "no clear difference",
    };
}

/// <summary>One run of a case, with the judge's decision on each finding (or, for clean runs, the findings as they are).</summary>
public sealed record JudgedRun(
    int Repeat, Guid RunId, CaseVariant Variant, ToolExitStatus ExitStatus, bool ValidOutput, IReadOnlyList<string> Errors, bool Caught, bool Failed,
    long DurationMs, decimal? CostUsd, IReadOnlyList<JudgedFinding> Findings, IReadOnlyList<RecordedFinding> CleanFindings);

/// <summary>Everything about one case for one tool version: the planted bug, each repeat judged, and its host commit's clean runs.</summary>
public sealed record CaseDetail(EvaluationCase Case, string ToolId, string Version, IReadOnlyList<JudgedRun> Runs, IReadOnlyList<JudgedRun> CleanRuns);

public static class CaseDetails
{
    /// <summary>The case's runs for a tool version's most recent content, judged as the report judges them.</summary>
    public static CaseDetail For(Suite suite, EvaluationCase c, string toolId, string version)
    {
        var (records, _, _) = Reports.Load(suite, toolId, version);
        var clean = records.Where(r => r.Variant == CaseVariant.Clean && r.HostCommit == c.HostCommit).OrderBy(r => r.Repeat).ToList();
        var cleanFindings = clean.Where(r => r.Succeeded).SelectMany(r => r.Findings).ToList();
        var runs = records.Where(r => r.Variant == CaseVariant.Bugged && r.CaseId == c.CaseId).OrderBy(r => r.Repeat).Select(r =>
        {
            var j = PlantedBugJudge.Judge(c, r, cleanFindings, suite.LineTolerance);
            return new JudgedRun(r.Repeat, r.RunId, r.Variant, r.ExitStatus, r.ValidOutput, r.Errors, j.Caught, j.Failed, r.DurationMs, r.CostUsd, j.Findings, []);
        }).ToList();
        var cleanRuns = clean.Select(r =>
            new JudgedRun(r.Repeat, r.RunId, r.Variant, r.ExitStatus, r.ValidOutput, r.Errors, false, !r.Succeeded, r.DurationMs, r.CostUsd, [], r.Findings)).ToList();
        return new CaseDetail(c, toolId, version, runs, cleanRuns);
    }
}
