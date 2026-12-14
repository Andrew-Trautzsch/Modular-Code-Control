using System.Text.Json;
using Mcc.Core;
using Mcc.Core.Pipelines;

namespace Mcc.Evaluation.Tests;

/// <summary>Report cards, intervals, paired comparisons, and the report files (ADR-0010 §7), on synthetic results.</summary>
public sealed class ReportsTests : IDisposable
{
    private readonly string _benchmark = Path.Combine(Path.GetTempPath(), "mcc-reports-" + Guid.NewGuid().ToString("N"));

    private Suite NewSuite() => new()
    {
        Name = "tiny", BenchmarkDirectory = _benchmark, LineTolerance = 3, Model = "claude-haiku-5-5",
        Track = new ToolReference("mcc-default-track", "1.0.0"), Repeats = new Dictionary<string, int> { ["dev"] = 2 },
        Repositories = new Dictionary<string, string>(),
    };

    private static EvaluationCase Case(int i, string repo = "acme/widgets", string type = "off-by-one") => new()
    {
        CaseId = $"case-{i:00}", Repo = repo, Language = "javascript", DefectType = type, BaseCommit = "b", HostCommit = $"host-{i:00}",
        Locations = [new CaseLocation("src/a.js", 20, 20)], SplitGroup = $"g{i}", Split = "dev", ExpectedCategory = "correctness.off-by-one",
        Patch = "--- a/src/a.js\n+++ b/src/a.js\n@@ -20,1 +20,1 @@\n-x\n+y\n",
    };

    private static RecordedFinding F(int line) => new(Guid.NewGuid().ToString(), "src/a.js", line, line, "high", "correctness.off-by-one", 0.9, "t", "m");

    private static EvaluationRecord Run(string version, EvaluationCase c, int repeat, params RecordedFinding[] findings) => new()
    {
        Suite = "tiny", ToolId = "reviewer", ToolVersion = version, ToolContentHash = "hash-" + version, Variant = CaseVariant.Bugged, CaseId = c.CaseId,
        Repo = c.Repo, HostCommit = c.HostCommit, Split = "dev", Repeat = repeat, RunId = Guid.NewGuid(), StartedAt = DateTimeOffset.UnixEpoch.AddMinutes(repeat),
        DurationMs = 1000, ExitStatus = ToolExitStatus.Ok, ValidOutput = true, MccVersion = "test", CostUsd = 0.01m, Findings = findings,
    };

    /// <summary>20 cases, 2 repeats: version A catches cases 0–9, version B catches all 20; both raise a false alarm on case 0.</summary>
    private (Suite Suite, List<EvaluationCase> Cases) Seed()
    {
        var suite = NewSuite();
        var cases = Enumerable.Range(0, 20).Select(i => Case(i, i % 2 == 0 ? "acme/widgets" : "acme/gadgets", i < 15 ? "off-by-one" : "inverted-condition")).ToList();
        var a = new ResultStore(suite.ResultsDirectory, "reviewer", "1.0.0");
        var b = new ResultStore(suite.ResultsDirectory, "reviewer", "1.1.0");
        foreach (var c in cases)
        {
            for (var r = 1; r <= 2; r++)
            {
                var alarm = c.CaseId == "case-00" ? new[] { F(90) } : [];
                a.Append(Run("1.0.0", c, r, [.. (int.Parse(c.CaseId[5..]) < 10 ? new[] { F(20) } : []), .. alarm]));
                b.Append(Run("1.1.0", c, r, [F(21), .. alarm]));
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(suite.CasesPath)!);
        File.WriteAllLines(suite.CasesPath, cases.Select(c => JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["schema_version"] = 2, ["case_id"] = c.CaseId, ["source"] = "seeded", ["repo"] = c.Repo, ["language"] = c.Language, ["defect_type"] = c.DefectType,
            ["expected_category"] = c.ExpectedCategory, ["base_commit"] = c.BaseCommit, ["host_commit"] = c.HostCommit,
            ["locations"] = new[] { new Dictionary<string, object> { ["file"] = "src/a.js", ["line_start"] = 20, ["line_end"] = 20 } },
            ["split_group"] = c.SplitGroup, ["split"] = c.Split, ["patch"] = c.Patch,
        })));
        return (suite, cases);
    }

    [Fact]
    public void A_report_card_gives_each_number_an_interval_around_it_and_is_the_same_every_time()
    {
        var (suite, cases) = Seed();

        var report = Reports.Report(suite, cases, "reviewer", "1.0.0", "dev");
        var again = Reports.Report(suite, cases, "reviewer", "1.0.0", "dev");

        Assert.Equal((20, 40, 0), (report.Cases, report.Runs, report.FailedRuns));
        Assert.Equal(0.5, report.CatchRate.Value, 3);
        Assert.InRange(report.CatchRate.Low, 0.2, 0.5);
        Assert.InRange(report.CatchRate.High, 0.5, 0.8);
        Assert.Equal(report.CatchRate, again.CatchRate); // fixed seed
        Assert.Equal(0.05, report.FalseAlarmsPerCase.Value, 3);
        Assert.Equal(20.0 / 22, report.Precision!.Value, 3); // 20 catching findings, 2 false alarms
        Assert.Equal(0.40m, report.CostUsd);
        Assert.Equal(0.02m, report.CostPerCase);
        Assert.Equal(0.02m, report.CostPerBugCaught); // $0.40 over 20 runs that caught their bug
        Assert.Equal("hash-1.0.0", report.ContentHash);

        // Repeats agree on every case, so there's no swing between them.
        Assert.Equal((20, 1.0), (report.RepeatVariation!.Cases, report.RepeatVariation.Agreement));
        Assert.Equal(new Estimate(0, 0, 0), report.RepeatVariation.CatchRateDifference);

        Assert.Equal(["acme/gadgets", "acme/widgets"], report.ByRepository.Select(b => b.Key));
        Assert.Equal(0.5, report.ByRepository[0].CatchRate, 3);
        Assert.Equal(0.0, report.ByDefectType.Single(b => b.Key == "inverted-condition").CatchRate);
    }

    [Fact]
    public void A_clear_improvement_is_better_and_the_same_version_against_itself_shows_no_clear_difference()
    {
        var (suite, cases) = Seed();

        var comparison = Reports.Compare(suite, cases, ("reviewer", "1.0.0"), ("reviewer", "1.1.0"), "dev");
        var same = Reports.Compare(suite, cases, ("reviewer", "1.0.0"), ("reviewer", "1.0.0"), "dev");

        Assert.Equal(20, comparison.PairedCases);
        var catchRate = comparison.Metrics.Single(m => m.Metric == "catch_rate");
        Assert.Equal((0.5, 1.0, ComparisonVerdict.Better), (catchRate.A!.Value, catchRate.B!.Value, catchRate.Verdict));
        Assert.True(catchRate.Difference!.Low > 0);
        Assert.Equal(ComparisonVerdict.NoClearDifference, comparison.Metrics.Single(m => m.Metric == "false_alarms_per_case").Verdict);
        Assert.Equal(10, comparison.Gains.Count);
        Assert.Empty(comparison.Losses);
        Assert.All(same.Metrics, m => Assert.Equal(ComparisonVerdict.NoClearDifference, m.Verdict));
    }

    [Fact]
    public void Repeats_that_disagree_show_up_as_the_swing_between_them()
    {
        var suite = NewSuite();
        var cases = Enumerable.Range(0, 10).Select(i => Case(i)).ToList();
        // Repeat 1 catches every case; repeat 2 only the first 6.
        var records = cases.SelectMany(c => new[]
        {
            Run("1.0.0", c, 1, F(20)),
            Run("1.0.0", c, 2, int.Parse(c.CaseId[5..]) < 6 ? [F(20)] : []),
        }).ToList();

        var report = Reports.Report(suite, cases, "reviewer", "1.0.0", "dev", records);

        Assert.Equal(0.6, report.RepeatVariation!.Agreement, 3);
        Assert.Equal(-0.4, report.RepeatVariation.CatchRateDifference.Value, 3);
        Assert.True(report.RepeatVariation.CatchRateDifference.High < 0);
    }

    [Fact]
    public void Runs_from_an_earlier_content_of_the_same_version_are_left_out()
    {
        var (suite, cases) = Seed();
        new ResultStore(suite.ResultsDirectory, "reviewer", "1.0.0")
            .Append(Run("1.0.0", cases[0], 1, F(20)) with { ToolContentHash = "old", StartedAt = DateTimeOffset.UnixEpoch });

        var (records, hash, ignored) = Reports.Load(suite, "reviewer", "1.0.0");

        Assert.Equal(("hash-1.0.0", 1, 40), (hash, ignored, records.Count));
    }

    [Fact]
    public void The_report_files_are_rebuilt_from_the_results_with_numbers_and_case_ids_only()
    {
        var (suite, cases) = Seed();
        var output = Path.Combine(_benchmark, "reports");

        var written = Reports.WriteAll(suite, output);
        var comparison = Reports.WriteComparison(Reports.Compare(suite, cases, ("reviewer", "1.0.0"), ("reviewer", "1.1.0"), "dev"), output);

        Assert.Equal(5, written.Count); // two versions × (json, md), and the index
        var index = File.ReadAllText(Path.Combine(output, "README.md"));
        Assert.Contains("| [reviewer@1.0.0](reviewer@1.0.0.md) | dev | 20 | 40 | 50.0% (", index, StringComparison.Ordinal);
        var card = File.ReadAllText(Path.Combine(output, "reviewer@1.0.0.md"));
        Assert.Contains("| case-00 | acme/widgets | off-by-one | 2 | 100.0% | 1.0 | 0.0 | 0 |", card, StringComparison.Ordinal);
        Assert.DoesNotContain("src/a.js", card, StringComparison.Ordinal); // no code or file names from the projects
        Assert.Contains("| catch rate | 50.0% | 100.0% | +50.0 points (", File.ReadAllText(comparison[1]), StringComparison.Ordinal);
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "reviewer@1.1.0.json")));
        Assert.Equal(1.0, json.RootElement[0].GetProperty("catch_rate").GetProperty("value").GetDouble());
    }

    [Fact]
    public void A_case_shows_every_repeat_with_each_finding_judged()
    {
        var (suite, cases) = Seed();

        var detail = CaseDetails.For(suite, cases[0], "reviewer", "1.0.0");

        Assert.Equal(2, detail.Runs.Count);
        Assert.All(detail.Runs, r => Assert.True(r.Caught));
        Assert.Equal([Judgment.Caught, Judgment.FalseAlarm], detail.Runs[0].Findings.Select(f => f.Judgment));
        Assert.Empty(detail.CleanRuns);
    }

    public void Dispose()
    {
        if (Directory.Exists(_benchmark))
        {
            Directory.Delete(_benchmark, true);
        }
    }
}
