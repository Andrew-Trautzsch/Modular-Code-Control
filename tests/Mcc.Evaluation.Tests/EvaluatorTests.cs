using System.Text.Json;
using Mcc.Adapters;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Evaluation.Guided;
using Mcc.Runner.Git;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;

namespace Mcc.Evaluation.Tests;

/// <summary>
/// The scorer end to end on a synthetic repository, with the real correctness-review and default-track packages and a
/// scripted "reviewer" in place of Claude: it flags the bug's line when the bug is in its folder, and always flags one
/// older problem elsewhere.
/// </summary>
public sealed class EvaluatorTests : IAsyncLifetime
{
    private const string Clean = "export function total(items) {\n  let sum = 0;\n  for (let i = 0; i < items.length; i++) {\n    sum += items[i];\n  }\n  return sum;\n}\n\nexport function legacy(x) {\n  return eval(x);\n}\n";
    private const string Bugged = "export function total(items) {\n  let sum = 0;\n  for (let i = 0; i <= items.length; i++) {\n    sum += items[i];\n  }\n  return sum;\n}\n\nexport function legacy(x) {\n  return eval(x);\n}\n";

    private static readonly string ToolsDir = Path.Combine(FindRepoRoot(), "tools");

    /// <summary>The reviewer's version in the tools folder now, so promoting it doesn't break these tests.</summary>
    private static readonly string Version = File.ReadLines(Path.Combine(ToolsDir, "correctness-review", "tool.yaml"))
        .First(l => l.StartsWith("version:", StringComparison.Ordinal))["version:".Length..].Trim();

    private readonly string _root = Directory.CreateTempSubdirectory("mcc-eval-").FullName;
    private readonly ScriptedReviewer _reviewer = new();
    private string _host = "";
    private string _base = "";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Benchmark => Path.Combine(_root, "benchmark");

    private string Repo => Path.Combine(Benchmark, "data", "repos", "widgets");

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Repo);
        var git = new GitClient(Repo);
        await git.RunAsync(["init", "--quiet", "--initial-branch=main"], Ct);
        foreach (var (key, value) in new[] { ("user.email", "t@example.com"), ("user.name", "t"), ("core.autocrlf", "false"), ("commit.gpgsign", "false") })
        {
            await git.RunAsync(["config", key, value], Ct);
        }

        Directory.CreateDirectory(Path.Combine(Repo, "src"));
        await File.WriteAllTextAsync(Path.Combine(Repo, "src", "cart.js"), "export function total(items) {\n  return 0;\n}\n", Ct);
        await git.RunAsync(["add", "-A"], Ct);
        await git.RunAsync(["commit", "--quiet", "-m", "base"], Ct);
        _base = (await git.RunAsync(["rev-parse", "HEAD"], Ct)).Trim();
        await File.WriteAllTextAsync(Path.Combine(Repo, "src", "cart.js"), Clean, Ct);
        await git.RunAsync(["commit", "--quiet", "-am", "host"], Ct);
        _host = (await git.RunAsync(["rev-parse", "HEAD"], Ct)).Trim();

        // The bug's patch, made the way the case maker makes it: a diff from the host commit's file to the bugged one.
        await File.WriteAllTextAsync(Path.Combine(Repo, "src", "cart.js"), Bugged, Ct);
        var patch = await git.RunAsync(["diff", "--src-prefix=a/", "--dst-prefix=b/", "--", "src/cart.js"], Ct);
        await git.RunAsync(["checkout", "--quiet", "--", "src/cart.js"], Ct);

        Directory.CreateDirectory(Path.Combine(Benchmark, "suites"));
        await File.WriteAllTextAsync(Path.Combine(Benchmark, "suites", "tiny.yaml"), $"""
            name: tiny
            judge:
              kind: planted-bug
              line_tolerance: 3
            repositories:
              - repo: acme/widgets
                language: javascript
                commit: {_host}
            evaluation:
              model: claude-sonnet-5-5
              track: mcc-default-track@1.0.0
              repeats:
                dev: 2
                heldout: 3
                calibration: 1
            """, Ct);

        var cases = new[] { Case("seeded-0000000000000001", "dev", patch), Case("seeded-0000000000000002", "heldout", patch) };
        Directory.CreateDirectory(Path.Combine(Benchmark, "data", "cases"));
        await File.WriteAllLinesAsync(Path.Combine(Benchmark, "data", "cases", "tiny.jsonl"), cases.Select(c => JsonSerializer.Serialize(c)), Ct);
    }

    private object Case(string id, string split, string patch) => new Dictionary<string, object>
    {
        ["schema_version"] = 2, ["case_id"] = id, ["source"] = "seeded", ["repo"] = "acme/widgets", ["language"] = "javascript",
        ["defect_type"] = "off-by-one", ["expected_category"] = "correctness.off-by-one", ["base_commit"] = _base, ["host_commit"] = _host,
        ["locations"] = new[] { new Dictionary<string, object> { ["file"] = "src/cart.js", ["line_start"] = 3, ["line_end"] = 3 } },
        ["split_group"] = $"acme/widgets:{_host}", ["split"] = split, ["patch"] = patch, ["generator"] = new Dictionary<string, string>(),
    };

    public ValueTask DisposeAsync()
    {
        try
        {
            CaseWorkspace.Delete(_root);
        }
        catch (IOException)
        {
            // A temp folder.
        }

        return ValueTask.CompletedTask;
    }

    private Suite LoadSuite() => Suite.Load(Path.Combine(Benchmark, "suites", "tiny.yaml"));

    private Evaluator NewEvaluator() =>
        new(new FileToolSource(ToolsDir), _ => new AdapterRegistry(_reviewer), new JsonlTelemetrySink(Path.Combine(_root, "telemetry")),
            Path.Combine(_root, "work"), ScriptedReviewer.AdapterName, [TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero]);

    [Fact]
    public async Task The_judge_is_checked_on_saved_reviews_whose_answer_is_known()
    {
        var suite = LoadSuite();
        var store = new ResultStore(suite.ResultsDirectory, "correctness-review", Version);
        store.Append(Review("seeded-0000000000000001", "dev", 1, 3));
        store.Append(Review("seeded-0000000000000001", "dev", 2, 10));
        store.Append(Review("seeded-0000000000000001", "dev", 3, null)); // reported nothing: too easy
        store.Append(Review("seeded-0000000000000002", "heldout", 1, 10)); // final exam: left alone

        var sample = await JudgeCheck.SampleAsync(suite, 1, Path.Combine(_root, "sample"), Ct, perSide: 1);

        Assert.Equal([(1, true), (2, false)], sample.Reviews.Select(r => (r.Repeat, r.Caught)));
        var test = Assert.Single(sample.Tests);
        Assert.Equal("export function total(items) {\n  return 0;\n}\n", Assert.Single(test.Files).Content);
        Assert.Equal(Bugged, Assert.Single(test.ChangedFiles).Content);
        Assert.Equal("The answer reports this bug in `src/cart.js`, around line 3: it has `for (let i = 0; i <= items.length; i++) {` where "
            + "`for (let i = 0; i < items.length; i++) {` would be right. Reporting only other problems doesn't count.", Assert.Single(test.Expectations).Text);
        await Assert.ThrowsAsync<EvaluationException>(() => JudgeCheck.SampleAsync(suite, 2, Path.Combine(_root, "sample"), Ct, perSide: 1));

        // A judge that passes everything agrees only where the bug was caught.
        var verdicts = new GuidedStore(Path.Combine(_root, "check"));
        var engine = new GuidedEngine(new FileToolSource(ToolsDir), _ => new AdapterRegistry(new YesJudge()), new JsonlTelemetrySink(Path.Combine(_root, "telemetry")),
            Path.Combine(_root, "work"), YesJudge.AdapterName, [TimeSpan.Zero]);
        Assert.True((await engine.JudgeAsync(new ToolReference("test-judge", "1.0.0"), sample.Tests, sample.Answers, verdicts, new RunLimits(), null, Ct)).Finished);
        var result = JudgeCheck.Compare(sample, verdicts.Verdicts());
        Assert.Equal((2, 1, 1, 0), (result.Reviews, result.Agreed, result.CaughtAgreed, result.MissedAgreed));
        Assert.Equal(2, Assert.Single(result.Disagreements).Review.Repeat);
    }

    private EvaluationRecord Review(string caseId, string split, int repeat, int? line) => new()
    {
        Suite = "tiny", ToolId = "correctness-review", ToolVersion = Version, ToolContentHash = "h", Variant = CaseVariant.Bugged, CaseId = caseId,
        Repo = "acme/widgets", HostCommit = _host, Split = split, Repeat = repeat, RunId = Guid.NewGuid(), StartedAt = DateTimeOffset.UnixEpoch,
        DurationMs = 1, ExitStatus = ToolExitStatus.Ok, ValidOutput = true, MccVersion = "0", Output = "{}",
        Findings = line is { } n ? [new RecordedFinding("f", "src/cart.js", n, n, "high", "correctness.logic", 0.9, "t", "m")] : [],
    };

    private sealed class YesJudge : IAgentAdapter
    {
        public const string AdapterName = "yes";

        public string Name => AdapterName;

        public Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken = default)
        {
            var json = """{"results":[{"id":"e1","evidence":"t","reason":"r","passed":true}]}""";
            return Task.FromResult(new AgentResult
            {
                ExitStatus = ToolExitStatus.Ok, RawOutput = json, Output = JsonDocument.Parse(json).RootElement, DurationMs = 1, Model = request.Model,
            });
        }
    }

    [Fact]
    public async Task A_case_is_built_as_one_change_against_the_host_commits_parent()
    {
        var suite = LoadSuite();
        var c = suite.LoadCases()[0];
        var git = (string folder) => new GitClient(folder);

        var bugged = await CaseWorkspace.CreateAsync(suite.ReposDirectory, c, CaseVariant.Bugged, Path.Combine(_root, "w1"), Ct);
        var clean = await CaseWorkspace.CreateAsync(suite.ReposDirectory, c, CaseVariant.Clean, Path.Combine(_root, "w2"), Ct);

        Assert.Equal(_base, (await git(bugged).RunAsync(["rev-parse", "HEAD"], Ct)).Trim());
        Assert.Contains("i <= items.length", await File.ReadAllTextAsync(Path.Combine(bugged, "src", "cart.js"), Ct), StringComparison.Ordinal);
        Assert.Contains("i < items.length", await File.ReadAllTextAsync(Path.Combine(clean, "src", "cart.js"), Ct), StringComparison.Ordinal);
        var diff = await git(bugged).RunAsync(["diff", _base], Ct);
        Assert.Contains("+export function legacy", diff, StringComparison.Ordinal); // the host commit's own change is there too
        Assert.Equal("https://github.com/acme/widgets.git", (await git(bugged).RunAsync(["remote", "get-url", "origin"], Ct)).Trim());
        Assert.Equal(_host, (await new GitClient(Repo).RunAsync(["rev-parse", "HEAD"], Ct)).Trim()); // the clone wasn't touched
    }

    [Fact]
    public async Task A_reviewer_that_can_run_git_cannot_look_up_the_commit_without_the_bug()
    {
        var suite = LoadSuite();
        var folder = await CaseWorkspace.CreateAsync(suite.ReposDirectory, suite.LoadCases()[0], CaseVariant.Bugged, Path.Combine(_root, "w1"), Ct);
        var git = new GitClient(folder);

        Assert.DoesNotContain(_host, await git.RunAsync(["log", "--all", "--reflog", "--format=%H"], Ct), StringComparison.Ordinal);
        Assert.NotEqual(0, (await git.TryRunAsync(["rev-parse", "--verify", "--quiet", "ORIG_HEAD"], Ct)).ExitCode);
        Assert.Contains("i <= items.length", await git.RunAsync(["show", ":src/cart.js"], Ct), StringComparison.Ordinal); // the staged copy has the bug too
        Assert.Contains(_base, await git.RunAsync(["log", "--format=%H"], Ct), StringComparison.Ordinal); // the real history is still there
    }

    [Fact]
    public async Task Every_run_is_kept_raw_and_the_judge_tells_the_bug_from_older_problems()
    {
        var suite = LoadSuite();
        var plan = new EvaluationPlan(suite, "correctness-review", Version, ["dev", "heldout"]);

        var outcome = await NewEvaluator().RunAsync(plan, null, Ct);

        // One host commit: its clean run as often as its most-repeated case (held-out, 3), then each case's own repeats.
        Assert.True(outcome.Finished);
        var store = new ResultStore(suite.ResultsDirectory, "correctness-review", Version);
        var records = store.ReadAll();
        Assert.Equal(3 + 2 + 3, records.Count);
        Assert.Equal(3, records.Count(r => r.Variant == CaseVariant.Clean));
        var first = records.First(r => r.Variant == CaseVariant.Bugged);
        Assert.Equal(("acme/widgets", _host, "claude-sonnet-5-5"), (first.Repo, first.HostCommit, first.Model));
        Assert.Equal("2.1.303", first.RuntimeVersion);
        Assert.Equal(0.42, first.PlanUsage!.FiveHour);
        Assert.Contains("\"findings\"", first.Output, StringComparison.Ordinal);
        Assert.Equal(2, first.Findings.Count);

        var summary = Scoring.Summarize(suite.LoadCases(), records, suite.LineTolerance);
        Assert.Equal(2, summary.Cases);
        Assert.Equal(1.0, summary.CatchRate);
        Assert.Equal(0.0, summary.FalseAlarmsPerCase); // the eval() finding was there without the bug too
        Assert.Equal(1.0, summary.Precision);
        Assert.Equal(1.0, summary.CategoryMatchRate);
        Assert.All(summary.CaseScores, s => Assert.Equal(1.0, s.AlreadyThere));

        // The reviewer saw the change against the parent, in the evaluation pipeline's pinned model.
        var request = _reviewer.Requests.First(r => r.Bugged);
        Assert.Equal("claude-sonnet-5-5", request.Model);
        Assert.Contains("+  for (let i = 0; i <= items.length; i++) {", request.Input, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Clean_runs_follow_the_suites_clean_repeats_when_it_sets_them()
    {
        var path = Path.Combine(Benchmark, "suites", "tiny.yaml");
        var text = (await File.ReadAllTextAsync(path, Ct)).ReplaceLineEndings("\n");
        await File.WriteAllTextAsync(path, text.Replace("  repeats:\n", "  clean_repeats: 1\n  repeats:\n", StringComparison.Ordinal), Ct);
        var suite = LoadSuite();
        Assert.Equal(1, suite.CleanRepeats);

        var outcome = await NewEvaluator().RunAsync(new EvaluationPlan(suite, "correctness-review", Version, ["dev", "heldout"]), null, Ct);

        // One clean run for the host commit, then each case's own repeats (dev 2, held-out 3).
        Assert.True(outcome.Finished);
        var records = new ResultStore(suite.ResultsDirectory, "correctness-review", Version).ReadAll();
        Assert.Equal(1 + 2 + 3, records.Count);
        Assert.Single(records, r => r.Variant == CaseVariant.Clean);
    }

    [Fact]
    public async Task Running_again_skips_what_is_done_and_a_usage_limit_pauses_without_recording()
    {
        var suite = LoadSuite();
        var plan = new EvaluationPlan(suite, "correctness-review", Version, ["dev"]);

        _reviewer.RefuseAfter = 2; // the third call is refused by the plan
        var paused = await NewEvaluator().RunAsync(plan, null, Ct);

        Assert.False(paused.Finished);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797210000), paused.PausedUntil);
        Assert.Contains("usage limit", paused.Reason, StringComparison.Ordinal);
        var store = new ResultStore(suite.ResultsDirectory, "correctness-review", Version);
        Assert.Equal(2, store.ReadAll().Count); // the refused run wasn't kept

        _reviewer.RefuseAfter = int.MaxValue;
        var calls = _reviewer.Requests.Count;
        var finished = await NewEvaluator().RunAsync(plan, null, Ct);

        Assert.True(finished.Finished);
        Assert.Equal(2, finished.Progress.Skipped);
        Assert.Equal(4, store.ReadAll().Count);
        Assert.Equal(calls + 2, _reviewer.Requests.Count);
    }

    [Fact]
    public async Task The_improver_is_shown_misses_with_their_diff_and_false_alarms_with_their_code()
    {
        var suite = LoadSuite();
        _reviewer.MissBugged = true;
        await NewEvaluator().RunAsync(new EvaluationPlan(suite, "correctness-review", Version, ["dev", "heldout"]), null, Ct);

        var examples = await Improvement.ExamplesAsync(suite, suite.LoadCases(), "correctness-review", Version, 7, Path.Combine(_root, "examples"), Ct);

        // Only the dev case: the held-out one is never shown.
        var miss = Assert.Single(examples.Misses);
        Assert.Equal("seeded-0000000000000001", miss.CaseId);
        Assert.Contains("+  for (let i = 0; i <= items.length; i++) {", miss.Diff, StringComparison.Ordinal);
        Assert.Contains("src/util.js:9: Odd export", miss.Reported);
        Assert.Equal(2, examples.FalseAlarmsAvailable); // one per dev repeat; the eval() finding was already there
        Assert.All(examples.FalseAlarms, a => Assert.Equal("(the file isn't in the change's code)", a.Code));
        Assert.False(Directory.Exists(Path.Combine(_root, "examples")) && Directory.EnumerateDirectories(Path.Combine(_root, "examples")).Any());
    }

    [Fact]
    public async Task Runs_go_in_parallel_and_each_is_recorded_once()
    {
        var suite = LoadSuite();
        _reviewer.DelayMs = 150;

        var outcome = await NewEvaluator().RunAsync(new EvaluationPlan(suite, "correctness-review", Version, ["dev", "heldout"], Concurrency: 4), null, Ct);

        Assert.True(outcome.Finished);
        Assert.True(_reviewer.MaxInFlight >= 2, $"at most {_reviewer.MaxInFlight} ran at once");
        var records = new ResultStore(suite.ResultsDirectory, "correctness-review", Version).ReadAll();
        Assert.Equal(3 + 2 + 3, records.Count);
        Assert.Equal(records.Count, records.Select(r => r.Key).Distinct().Count());
        Assert.Equal((8, 0), (outcome.Progress.Done, outcome.Progress.Failed));
    }

    [Fact]
    public async Task Claude_service_errors_are_tried_again_and_never_recorded_as_the_tools_failure()
    {
        var suite = LoadSuite();
        _reviewer.ServiceErrors = 2;

        var outcome = await NewEvaluator().RunAsync(new EvaluationPlan(suite, "correctness-review", Version, ["dev"]), null, Ct);

        Assert.True(outcome.Finished);
        var records = new ResultStore(suite.ResultsDirectory, "correctness-review", Version).ReadAll();
        Assert.Equal(4, records.Count);
        Assert.All(records, r => Assert.True(r.Succeeded));
        Assert.Equal(6, _reviewer.Requests.Count); // two attempts failed and were tried again
    }

    [Fact]
    public async Task Runs_that_keep_hitting_service_errors_are_left_for_later()
    {
        var suite = LoadSuite();
        _reviewer.ServiceErrors = 1000;

        var outcome = await NewEvaluator().RunAsync(new EvaluationPlan(suite, "correctness-review", Version, ["dev"], Concurrency: 2), null, Ct);

        Assert.False(outcome.Finished);
        Assert.NotNull(outcome.PausedUntil);
        Assert.Contains("4 run(s) kept failing with Claude service errors", outcome.Reason, StringComparison.Ordinal);
        Assert.Empty(new ResultStore(suite.ResultsDirectory, "correctness-review", Version).ReadAll());
    }

    [Fact]
    public async Task It_pauses_when_the_plan_is_fuller_than_the_threshold()
    {
        var suite = LoadSuite();
        var plan = new EvaluationPlan(suite, "correctness-review", Version, ["dev"], PauseAtFiveHour: 0.4);

        var outcome = await NewEvaluator().RunAsync(plan, null, Ct);

        Assert.False(outcome.Finished);
        Assert.Equal(1, outcome.Progress.Done);
        Assert.Contains("5-hour window is 42", outcome.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_timed_out_run_counts_as_a_miss_with_no_false_alarms()
    {
        var suite = LoadSuite();
        _reviewer.TimeOutBugged = true;

        await NewEvaluator().RunAsync(new EvaluationPlan(suite, "correctness-review", Version, ["dev"]), null, Ct);

        var summary = Scoring.Summarize(suite.LoadCases(), new ResultStore(suite.ResultsDirectory, "correctness-review", Version).ReadAll(), 3);
        Assert.Equal(0.0, summary.CatchRate);
        Assert.Equal(0.0, summary.FalseAlarmsPerCase);
        Assert.Equal(2, summary.FailedRuns);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MCC.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("repository root not found");
    }

    /// <summary>A stand-in for Claude Code that answers like a reviewer, from what's in its folder.</summary>
    private sealed class ScriptedReviewer : IAgentAdapter
    {
        public const string AdapterName = "scripted";

        public string Name => AdapterName;

        public List<(bool Bugged, string Model, string Input)> Requests { get; } = [];

        public int RefuseAfter { get; set; } = int.MaxValue;

        public bool TimeOutBugged { get; set; }

        /// <summary>On the bugged variant, report a false alarm on line 1 instead of the bug.</summary>
        public bool MissBugged { get; set; }

        /// <summary>The first this many calls fail the way Claude Code reports an overloaded service.</summary>
        public int ServiceErrors { get; set; }

        /// <summary>How long each call takes, so parallel runs overlap.</summary>
        public int DelayMs { get; set; }

        public int MaxInFlight { get; private set; }

        private int _inFlight;

        public async Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken = default)
        {
            lock (Requests)
            {
                MaxInFlight = Math.Max(MaxInFlight, ++_inFlight);
            }

            try
            {
                if (DelayMs > 0)
                {
                    await Task.Delay(DelayMs, cancellationToken);
                }

                return await RunCoreAsync(request);
            }
            finally
            {
                lock (Requests)
                {
                    _inFlight--;
                }
            }
        }

        private Task<AgentResult> RunCoreAsync(AgentRequest request)
        {
            var bugged = File.ReadAllText(Path.Combine(request.WorkingDirectory, "src", "cart.js")).Contains("<=", StringComparison.Ordinal);
            lock (Requests)
            {
                Requests.Add((bugged, request.Model ?? "", request.Input));
                if (ServiceErrors > 0)
                {
                    ServiceErrors--;
                    return Task.FromResult(new AgentResult
                    {
                        ExitStatus = ToolExitStatus.Error, DurationMs = 5,
                        Error = "API Error: 529 {\"type\":\"error\",\"error\":{\"type\":\"overloaded_error\",\"message\":\"Overloaded\"}}",
                    });
                }

                if (Requests.Count > RefuseAfter)
                {
                    return Task.FromResult(new AgentResult
                    {
                        ExitStatus = ToolExitStatus.Error, DurationMs = 5, Error = "the Claude plan's usage limit was reached",
                        PlanUsage = new PlanUsage("rejected", 1.0, DateTimeOffset.FromUnixTimeSeconds(1797210000), 0.3, DateTimeOffset.FromUnixTimeSeconds(1797753600)),
                    });
                }
            }

            if (bugged && TimeOutBugged)
            {
                return Task.FromResult(new AgentResult { ExitStatus = ToolExitStatus.Timeout, DurationMs = 900_000, Error = "timed out" });
            }

            var findings = new List<object>
            {
                new { file = "src/cart.js", line_start = 10, severity = "high", category = "security.injection", confidence = 0.9, title = "eval of input", message = "eval runs arbitrary code." },
            };
            if (bugged && MissBugged)
            {
                findings.Add(new { file = "src/util.js", line_start = 9, severity = "medium", category = "correctness.logic", confidence = 0.6, title = "Odd export", message = "Looks wrong." });
            }
            else if (bugged)
            {
                findings.Add(new { file = "src/cart.js", line_start = 3, severity = "high", category = "correctness.off-by-one", confidence = 0.9, title = "Loop runs past the end", message = "<= reads one past the last item." });
            }

            var json = JsonSerializer.Serialize(new { findings });
            return Task.FromResult(new AgentResult
            {
                ExitStatus = ToolExitStatus.Ok, RawOutput = json, Output = JsonDocument.Parse(json).RootElement.Clone(), DurationMs = 1200,
                Model = request.Model, RuntimeVersion = "2.1.303", Usage = new Usage(1000, 200, 0.01m),
                PlanUsage = new PlanUsage("allowed", 0.42, DateTimeOffset.FromUnixTimeSeconds(1797210000), 0.1, DateTimeOffset.FromUnixTimeSeconds(1797753600)),
            });
        }
    }
}
