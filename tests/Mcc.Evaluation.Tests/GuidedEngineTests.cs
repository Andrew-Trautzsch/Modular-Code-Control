using System.Text.Json;
using Mcc.Adapters;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Evaluation.Guided;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;

namespace Mcc.Evaluation.Tests;

/// <summary>Guided improvement's engine end to end, with the repository's real tools and scripted agents in place of Claude.</summary>
public sealed class GuidedEngineTests : IDisposable
{
    private static readonly string ToolsDir = Path.Combine(FindRepoRoot(), "tools");

    private static readonly RunLimits Limits = new();

    /// <summary>The version in the tools folder now, so promoting a tool doesn't break these tests.</summary>
    private static string Current(string tool) => File.ReadLines(Path.Combine(ToolsDir, tool, "tool.yaml"))
        .First(l => l.StartsWith("version:", StringComparison.Ordinal))["version:".Length..].Trim();

    private static readonly ToolReference Judge = new("test-judge", "1.0.0");

    private readonly string _root = Directory.CreateTempSubdirectory("mcc-guided-").FullName;
    private readonly Scripted _agents = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private GuidedStore Store => new(Path.Combine(_root, "session"));

    private GuidedEngine Engine() => new(new FileToolSource(ToolsDir), _ => new AdapterRegistry(_agents), new JsonlTelemetrySink(Path.Combine(_root, "telemetry")),
        Path.Combine(_root, "work"), Scripted.AdapterName, [TimeSpan.Zero]);

    private static GuidedTest Test(string id, string goal = "g1", string task = "Add a column.") => new(id, goal, "Title " + id, task,
        [new TestFile("src/a.js", "let a = 1;\n")], [],
        [new Expectation("e1", "Says how to undo it.", ExpectationCheck.Judge), new Expectation("e2", "Stays short.", ExpectationCheck.MaxWords, "20")]);

    private static GuidedScorePlan Plan(string tool, string version, params GuidedTest[] tests) => new(tool, version, tests, "haiku", Judge, Limits);

    public void Dispose()
    {
        try
        {
            CaseWorkspace.Delete(_root);
        }
        catch (IOException)
        {
            // A temp folder.
        }
    }

    [Fact]
    public async Task Each_test_runs_twice_and_every_answer_is_checked_and_judged_once()
    {
        var outcome = await Engine().ScoreAsync(Plan("plan", Current("plan"), Test("t1"), Test("t2", task: "Undo is easy here.")), Store, null, Ct);

        Assert.True(outcome.Finished);
        Assert.Equal((8, 8), (outcome.Progress.Total, outcome.Progress.Done)); // 4 answers and 4 verdicts
        Assert.Equal((4, 4), (Store.Answers().Count, Store.Verdicts().Count));
        var hash = Store.Answers()[0].ToolContentHash;
        var scores = GuidedScoring.Score([Test("t1"), Test("t2")], Current("plan"), hash, Store.Verdicts(), []);
        Assert.Equal([("t1", 0.5), ("t2", 1.0)], scores.Select(s => (s.TestId, s.Score)));
        var verdict = Store.Verdicts().First(v => v.TestId == "t1");
        Assert.Equal([("e1", false, false), ("e2", true, true)], verdict.Results.Select(r => (r.Id, r.Passed, r.ByCode)));
        Assert.Equal("1.0.0", verdict.JudgeVersion);

        // The tool ran with the session's model, in its own folder with the test's file; the judge ran in an empty one.
        Assert.All(_agents.Calls.Where(c => c.Tool == "plan"), c => Assert.Equal(("haiku", "src/a.js"), (c.Model, c.Files)));
        Assert.All(_agents.Calls.Where(c => c.Tool == "test-judge"), c => Assert.Equal(("claude-sonnet-5-5", ""), (c.Model, c.Files)));
        Assert.Empty(Directory.EnumerateDirectories(Path.Combine(_root, "work")));

        // Again: nothing left to do.
        var calls = _agents.Calls.Count;
        Assert.True((await Engine().ScoreAsync(Plan("plan", Current("plan"), Test("t1"), Test("t2")), Store, null, Ct)).Finished);
        Assert.Equal(calls, _agents.Calls.Count);
    }

    [Fact]
    public async Task Past_commits_are_really_in_the_projects_history()
    {
        var test = Test("t1") with
        {
            Files = [new TestFile("src/a.js", "one\ntwo\n"), new TestFile("old.js", "x\n")],
            History =
            [
                new PastCommit("Change the second line", "2025-03-14", [new TestFile("src/a.js", "one\nTWO\n")]),
                new PastCommit("Drop \"old\" code", "2025-04-02", [new TestFile("old.js", "", Deleted: true), new TestFile("gone/never.js", "", Deleted: true)]),
            ],
            ChangedFiles = [new TestFile("src/a.js", "one\nTWO\nthree\n")],
        };
        var folder = Path.Combine(_root, "history");

        await TestFolder.CreateAsync(test, folder, Ct);

        var git = new Mcc.Runner.Git.GitClient(folder);
        Assert.Equal("2025-02-14 Start\n2025-03-14 Change the second line\n2025-04-02 Drop \"old\" code\n",
            (await git.RunAsync(["log", "--reverse", "--date=short", "--format=%ad %s"], Ct)).ReplaceLineEndings("\n"));
        var blame = (await git.RunAsync(["blame", "-s", "--date=short", "HEAD", "--", "src/a.js"], Ct)).ReplaceLineEndings("\n").Split('\n');
        var second = (await git.RunAsync(["log", "--format=%h", "--abbrev=7", "--grep=second line"], Ct)).Trim();
        Assert.StartsWith(second, blame[1].TrimStart('^'), StringComparison.Ordinal);
        Assert.Contains("+three", await git.RunAsync(["diff", "--cached"], Ct), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(folder, "old.js")));
    }

    [Fact]
    public async Task A_reviewer_gets_the_tests_change_including_new_and_deleted_files()
    {
        var test = Test("t1") with
        {
            Files = [new TestFile("src/a.js", "let a = 1;\n"), new TestFile("old.js", "let old;\n")],
            ChangedFiles = [new TestFile("src/a.js", "let a = 2;\n"), new TestFile("src/new.js", "let b;\n"), new TestFile("old.js", "", Deleted: true)],
        };

        Assert.True((await Engine().ScoreAsync(Plan("correctness-review", Current("correctness-review"), test), Store, null, Ct)).Finished);

        var input = _agents.Calls.First(c => c.Tool == "correctness-review").Input;
        foreach (var line in new[] { "-let a = 1;", "+let a = 2;", "+let b;", "-let old;" })
        {
            Assert.Contains(line, input, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task A_tool_that_edits_files_is_checked_on_what_it_changed()
    {
        var test = Test("t1") with
        {
            Expectations =
            [
                new Expectation("e1", "Changes a.js.", ExpectationCheck.FileChanged, "src/a.js"),
                new Expectation("e2", "Leaves b.js.", ExpectationCheck.FileUnchanged, "src/b.js"),
            ],
        };

        await Engine().ScoreAsync(Plan("implement", Current("implement"), test), Store, null, Ct);

        var answer = Store.Answers()[0];
        Assert.Equal(["src/a.js"], answer.ChangedFiles);
        Assert.Contains("+edited", answer.Diff, StringComparison.Ordinal);
        Assert.All(Store.Verdicts(), v => Assert.All(v.Results, r => Assert.True(r.Passed)));
        Assert.DoesNotContain(_agents.Calls, c => c.Tool == "test-judge"); // code decided everything
    }

    [Fact]
    public async Task A_run_without_a_usable_answer_fails_everything_and_is_not_judged()
    {
        _agents.FailTool = true;

        Assert.True((await Engine().ScoreAsync(Plan("plan", Current("plan"), Test("t1")), Store, null, Ct)).Finished);

        Assert.All(Store.Verdicts(), v => Assert.All(v.Results, r => Assert.False(r.Passed)));
        Assert.Contains("timed out", Store.Verdicts()[0].Results[0].Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(_agents.Calls, c => c.Tool == "test-judge");
    }

    [Fact]
    public async Task A_judge_that_skips_an_expectation_is_asked_again_and_never_guessed()
    {
        _agents.BadVerdicts = 1;
        await Engine().ScoreAsync(Plan("plan", Current("plan"), Test("t1")), Store, null, Ct);
        Assert.Equal([1, 2], Store.Verdicts().Select(v => v.JudgeRunIds.Count).Order());

        _agents.BadVerdicts = int.MaxValue;
        var ex = await Assert.ThrowsAsync<EvaluationException>(() => Engine().ScoreAsync(Plan("plan", Current("plan"), Test("t2")), Store, null, Ct));
        Assert.Contains("no usable verdict on test t2 in 3 tries", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Store.Verdicts(), v => v.TestId == "t2");
    }

    [Fact]
    public async Task A_usage_limit_pauses_and_running_again_continues_where_it_stopped()
    {
        _agents.RefuseAfter = 3; // two answers and one verdict get through
        var paused = await Engine().ScoreAsync(Plan("plan", Current("plan"), Test("t1")), Store, null, Ct);

        Assert.False(paused.Finished);
        Assert.NotNull(paused.PausedUntil);
        Assert.Equal((2, 1), (Store.Answers().Count, Store.Verdicts().Count));

        _agents.RefuseAfter = int.MaxValue;
        var finished = await Engine().ScoreAsync(Plan("plan", Current("plan"), Test("t1")), Store, null, Ct);

        Assert.True(finished.Finished);
        Assert.Equal((4, 3), (finished.Progress.Done, finished.Progress.Skipped));
        Assert.Equal((2, 2), (Store.Answers().Count, Store.Verdicts().Count));
    }

    [Fact]
    public async Task The_final_check_tests_never_reach_the_improver()
    {
        var tests = GuidedTestRulesTests.FullSet().Tests.Select(t => t with { Task = $"Secret of {t.Id}.", Title = $"Title of {t.Id}." }).ToList();
        var groups = GuidedTestRules.Groups(tests, Guid.NewGuid());
        await Engine().ScoreAsync(Plan("plan", Current("plan"), [.. tests]) with { Limits = new RunLimits(Concurrency: 4) }, Store, null, Ct);

        var outcomes = GuidedEngine.PracticeOutcomes(tests, groups, Current("plan"), Store.Answers()[0].ToolContentHash, Store.Answers(), Store.Verdicts());
        var prompt = GuidedPrompts.Improver(new GuidedRequest("Undo."), [], "id: plan\n", "# Plan\n", outcomes, []);

        Assert.Equal(10, outcomes.Count);
        Assert.All(outcomes, o => Assert.Equal("Do it.", o.Answer));
        foreach (var t in tests)
        {
            Assert.Equal(groups[t.Id] == TestGroup.Practice, prompt.Contains($"Secret of {t.Id}.", StringComparison.Ordinal));
            Assert.Equal(groups[t.Id] == TestGroup.Practice, prompt.Contains($"Title of {t.Id}.", StringComparison.Ordinal));
        }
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

    /// <summary>The tools answer "Do it.", with how to undo it only when the task mentions undoing; the judge looks for that.</summary>
    private sealed class Scripted : IAgentAdapter
    {
        public const string AdapterName = "scripted";

        public string Name => AdapterName;

        public List<(string Tool, string? Model, string Files, string Input)> Calls { get; } = [];

        public bool FailTool { get; set; }

        /// <summary>The first this many verdicts leave an expectation out.</summary>
        public int BadVerdicts { get; set; }

        public int RefuseAfter { get; set; } = int.MaxValue;

        public Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken = default)
        {
            var files = Directory.EnumerateFiles(request.WorkingDirectory, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(request.WorkingDirectory, f).Replace('\\', '/'))
                .Where(f => !f.StartsWith(".git/", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
            bool bad;
            lock (Calls)
            {
                Calls.Add((request.ToolId, request.Model, string.Join(",", files), request.Input));
                if (Calls.Count > RefuseAfter)
                {
                    return Task.FromResult(new AgentResult
                    {
                        ExitStatus = ToolExitStatus.Error, DurationMs = 5, Error = "the Claude plan's usage limit was reached",
                        PlanUsage = new PlanUsage("rejected", 1.0, DateTimeOffset.FromUnixTimeSeconds(1797210000), 0.3, null),
                    });
                }

                bad = request.ToolId == "test-judge" && BadVerdicts > 0;
                if (bad)
                {
                    BadVerdicts--;
                }
            }

            if (request.ToolId == "test-judge")
            {
                var passed = request.Input.Contains("Undo with one command.", StringComparison.Ordinal);
                var result = new { id = bad ? "e9" : "e1", evidence = passed ? "Undo with one command." : "nothing found", reason = "Looked for it.", passed };
                return Json(new { results = new[] { result } }, request);
            }

            if (request.ToolId == "correctness-review")
            {
                return Json(new { findings = Array.Empty<object>() }, request);
            }

            if (FailTool)
            {
                return Task.FromResult(new AgentResult { ExitStatus = ToolExitStatus.Timeout, DurationMs = 5, Error = "timed out" });
            }

            if (request.ToolId == "implement")
            {
                File.AppendAllText(Path.Combine(request.WorkingDirectory, "src", "a.js"), "edited\n");
            }

            var text = request.Input.Contains("Undo is easy here.", StringComparison.Ordinal) ? "Do it. Undo with one command." : "Do it.";
            return Task.FromResult(new AgentResult
            {
                ExitStatus = ToolExitStatus.Ok, RawOutput = text, DurationMs = 5, Model = request.Model, Usage = new Usage(100, 10, 0.01m),
            });
        }

        private static Task<AgentResult> Json(object answer, AgentRequest request)
        {
            var json = JsonSerializer.Serialize(answer);
            return Task.FromResult(new AgentResult
            {
                ExitStatus = ToolExitStatus.Ok, RawOutput = json, Output = JsonDocument.Parse(json).RootElement.Clone(), DurationMs = 5,
                Model = request.Model, Usage = new Usage(100, 10, 0.01m),
            });
        }
    }
}
