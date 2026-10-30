using Mcc.Adapters;
using Mcc.Adapters.Mock;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Instances;
using Mcc.Core.Telemetry;
using Mcc.Runner.Execution;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;

namespace Mcc.Runner.Tests;

public sealed class PipelineRunnerTests : IAsyncLifetime
{
    // A 20-line file. The test changes line 15, so the diff hunk covers lines 12–18 and line 2 is outside it.
    private static readonly string Original = string.Join('\n', Enumerable.Range(1, 20).Select(i => $"line {i}")) + "\n";
    private static readonly string Changed = Original.Replace("line 15\n", "var q = \"SELECT * FROM users WHERE id=\" + id;\n", StringComparison.Ordinal);

    private const string Instance = """
        name: pr-review
        modes: [local]
        adapter: mock
        model: test-model
        stages:
          - name: review
            parallel: true
            tools:
              - id: security-review
                version: "^1.0.0"
              - id: correctness-review
                version: "1.x"
              - id: migration-check
                version: "*"
                when:
                  paths_changed: ["**/migrations/**"]
        """;

    private readonly TempToolLibrary _tools = new();
    private readonly InMemoryTelemetrySink _telemetry = new();
    private readonly MockAdapter _mock = new();
    private TempGitRepo _repo = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _tools.AddValidTool("security-review", "1.2.0");
        _tools.AddValidTool("correctness-review", "1.0.0");
        _tools.AddValidTool("migration-check", "1.0.0");

        // Budget for max_turns/timeout pass-through.
        var manifest = Path.Combine(_tools.Root, "security-review", "tool.yaml");
        await File.AppendAllTextAsync(manifest, "\nbudget:\n  max_turns: 7\n  timeout_seconds: 120\n", Ct);

        _repo = await TempGitRepo.CreateAsync();
        await _repo.Write("src/db.cs", Original).CommitAllAsync("base");
        _repo.Write("src/db.cs", Changed);

        _mock.Respond("security-review", MockResponse.Json(Findings(Finding(15, "security.injection", "SQL built from input"))) with
        {
            Usage = new Usage(1000, 100, 0.25m),
        });
        _mock.Respond("correctness-review", MockResponse.Json(Findings(Finding(2, "correctness.naming", "Odd line"))) with
        {
            Usage = new Usage(500, 50, 0.10m),
        });
    }

    public ValueTask DisposeAsync()
    {
        _repo.Dispose();
        _tools.Dispose();
        return ValueTask.CompletedTask;
    }

    private static string Finding(int line, string category, string title, string file = "src/db.cs") => $$"""
        { "file": "{{file}}", "line_start": {{line}}, "severity": "high", "category": "{{category}}",
          "confidence": 0.9, "title": "{{title}}", "message": "Details." }
        """;

    private static string Findings(params string[] findings) => $$"""{ "findings": [{{string.Join(",", findings)}}] }""";

    private static InstanceConfig Config(string yaml = Instance)
    {
        var parsed = InstanceConfigParser.Parse(yaml);
        Assert.True(parsed.IsValid, string.Join("; ", parsed.Errors));
        return parsed.Value;
    }

    private PipelineRunner Runner() =>
        new(new FileToolSource(_tools.Root), new AdapterRegistry(_mock), _telemetry);

    private Task<RunResult> RunAsync(InstanceConfig? config = null, string baseRef = "HEAD", RunMode mode = RunMode.Local) =>
        Runner().RunAsync(new RunRequest { Instance = config ?? Config(), RepositoryPath = _repo.Root, BaseRef = baseRef, Mode = mode }, Ct);

    [Fact]
    public async Task Runs_matching_tools_and_attributes_their_findings()
    {
        var result = await RunAsync();

        Assert.Equal(RunStatus.Succeeded, result.Status);
        Assert.Equal(["security-review", "correctness-review"], result.ToolRuns.Select(r => r.Tool.ToolId));
        Assert.All(result.ToolRuns, r => Assert.True(r.Succeeded));
        Assert.Equal(2, result.Findings.Count);

        var security = result.Findings.Single(f => f.ToolId == "security-review");
        Assert.Equal("1.2.0", security.ToolVersion);
        Assert.Equal(result.ToolRuns[0].Tool.ContentHash, security.ToolContentHash);
        Assert.Equal(result.RunId, security.RunId);
        Assert.Equal(result.ToolRuns[0].ToolRunId, security.ToolRunId);
        Assert.Equal(CategoryFamily.Security, security.CategoryFamily);
        Assert.True(security.InDiff);
        Assert.Null(security.CommitSha); // uncommitted change
        Assert.Equal(Fingerprint.Compute("src/db.cs", CategoryFamily.Security, Changed, 15, 15), security.Fingerprint);
        Assert.Equal(Fingerprint.CurrentVersion, security.FingerprintVersion);

        var correctness = result.Findings.Single(f => f.ToolId == "correctness-review");
        Assert.False(correctness.InDiff); // line 2 is outside the diff hunk
    }

    [Fact]
    public async Task Tools_whose_condition_does_not_match_are_skipped_with_a_reason()
    {
        var result = await RunAsync();

        var skipped = Assert.Single(result.Skipped);
        Assert.Equal("migration-check", skipped.Tool.ToolId);
        Assert.Equal(SkipReason.Condition, skipped.Reason);
        Assert.Contains("migrations", skipped.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(_mock.Requests, r => r.ToolId == "migration-check");
    }

    [Fact]
    public async Task Sends_trusted_instructions_and_untrusted_input_separately()
    {
        await RunAsync();

        var request = _mock.Requests.Single(r => r.ToolId == "security-review");
        Assert.Contains("Review the diff.", request.Instructions, StringComparison.Ordinal);  // SKILL.md body
        Assert.DoesNotContain("SELECT * FROM users", request.Instructions, StringComparison.Ordinal);
        Assert.Contains("SELECT * FROM users", request.Input, StringComparison.Ordinal);
        Assert.Equal(Path.GetFullPath(_repo.Root), Path.GetFullPath(request.WorkingDirectory));
        Assert.Contains("\"findings\"", request.OutputSchema, StringComparison.Ordinal);
        Assert.Equal("test-model", request.Model);
        Assert.Equal(7, request.MaxTurns);
        Assert.Equal(TimeSpan.FromSeconds(120), request.Timeout);
    }

    [Fact]
    public async Task Records_telemetry_for_every_step_in_order()
    {
        var result = await RunAsync();

        var types = _telemetry.Events.Select(e => e.GetType().Name).ToList();
        Assert.Equal(nameof(RunStarted), types[0]);
        Assert.Equal(nameof(RunCompleted), types[^1]);
        Assert.Equal(3, types.Count(t => t == nameof(ToolSnapshot)));
        Assert.Equal(1, types.Count(t => t == nameof(ToolSkipped)));
        Assert.Equal(2, types.Count(t => t == nameof(ToolCompleted)));
        Assert.Equal(2, types.Count(t => t == nameof(FindingCreated)));
        Assert.All(_telemetry.Events, e => Assert.Equal(result.RunId, e.RunId));
        Assert.All(_telemetry.Events, e => Assert.Equal("pr-review", e.InstanceId));

        var started = (RunStarted)_telemetry.Events[0];
        Assert.Equal("mock", started.Adapter);
        Assert.Equal("HEAD", started.DiffBase);
        Assert.Equal(3, started.ResolvedTools.Count);

        var completed = (RunCompleted)_telemetry.Events[^1];
        Assert.Equal(RunStatus.Succeeded, completed.Status);
        Assert.Equal(0.35m, completed.Usage!.CostUsd);
    }

    [Fact]
    public async Task Tool_snapshots_are_recorded_only_once()
    {
        await RunAsync();
        await RunAsync();

        Assert.Equal(3, _telemetry.Events.OfType<ToolSnapshot>().Count());
        Assert.Equal(2, _telemetry.Events.OfType<RunStarted>().Count());
    }

    [Fact]
    public async Task Invalid_output_marks_the_tool_and_the_run_partial()
    {
        _mock.Respond("correctness-review", MockResponse.Text("Everything looks fine!"));

        var result = await RunAsync();

        Assert.Equal(RunStatus.Partial, result.Status);
        var bad = result.ToolRuns.Single(r => r.Tool.ToolId == "correctness-review");
        Assert.Equal(ToolExitStatus.Ok, bad.ExitStatus);
        Assert.False(bad.ValidOutput);
        Assert.NotEmpty(bad.Errors);
        Assert.All(result.Findings, f => Assert.Equal("security-review", f.ToolId)); // the other tool still counts

        var completed = _telemetry.Events.OfType<ToolCompleted>().Single(e => e.Tool.ToolId == "correctness-review");
        Assert.False(completed.ValidOutput);
        Assert.NotEmpty(completed.ValidationErrors);
    }

    [Fact]
    public async Task Output_breaking_the_finding_contract_is_invalid()
    {
        _mock.Respond("correctness-review", MockResponse.Json(Findings(Finding(2, "bugs.whatever", "Bad category"))));

        var result = await RunAsync();

        var bad = result.ToolRuns.Single(r => r.Tool.ToolId == "correctness-review");
        Assert.False(bad.ValidOutput);
        Assert.Contains(bad.Errors, e => e.Contains("category", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Timeouts_are_recorded_and_the_run_continues()
    {
        _mock.Respond("correctness-review", MockResponse.Timeout());

        var result = await RunAsync();

        Assert.Equal(RunStatus.Partial, result.Status);
        Assert.Equal(ToolExitStatus.Timeout, result.ToolRuns.Single(r => r.Tool.ToolId == "correctness-review").ExitStatus);
        Assert.Single(result.Findings);
    }

    [Fact]
    public async Task Exact_duplicate_findings_from_one_tool_are_dropped()
    {
        var finding = Finding(15, "security.injection", "SQL built from input");
        _mock.Respond("security-review", MockResponse.Json(Findings(finding, finding)));

        var result = await RunAsync();

        Assert.Single(result.Findings, f => f.ToolId == "security-review");
    }

    [Fact]
    public async Task Committed_changes_record_the_commit_sha()
    {
        await _repo.RunAsync("checkout", "--quiet", "-b", "feature");
        var head = await _repo.CommitAllAsync("feature");

        var result = await RunAsync(baseRef: "main");

        Assert.Equal(head, result.Change!.CommitSha);
        Assert.All(result.Findings, f => Assert.Equal(head, f.CommitSha));
        Assert.All(_telemetry.Events, e => Assert.Equal(head, e.CommitSha));
    }

    [Fact]
    public async Task No_changes_means_every_tool_is_skipped()
    {
        await _repo.CommitAllAsync("commit everything");

        var result = await RunAsync();

        Assert.Equal(RunStatus.Succeeded, result.Status);
        Assert.Empty(result.ToolRuns);
        Assert.Equal(3, result.Skipped.Count);
        Assert.All(result.Skipped, s => Assert.Contains("no changes", s.Detail, StringComparison.Ordinal));
        Assert.Empty(_mock.Requests);
    }

    [Fact]
    public async Task Tools_needing_unsupported_inputs_are_skipped()
    {
        var manifest = Path.Combine(_tools.Root, "correctness-review", "tool.yaml");
        await File.WriteAllTextAsync(manifest, (await File.ReadAllTextAsync(manifest, Ct)).Replace("inputs: [diff]", "inputs: [diff, ticket]", StringComparison.Ordinal), Ct);

        var result = await RunAsync();

        var skipped = result.Skipped.Single(s => s.Tool.ToolId == "correctness-review");
        Assert.Equal(SkipReason.MissingInput, skipped.Reason);
        Assert.Contains("ticket", skipped.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sequential_stages_stop_running_tools_once_the_budget_is_spent()
    {
        var config = Config(Instance.Replace("parallel: true", "parallel: false", StringComparison.Ordinal) + "\nbudget:\n  max_cost_usd: 0.20\n");

        var result = await RunAsync(config);

        Assert.Equal(["security-review"], result.ToolRuns.Select(r => r.Tool.ToolId)); // cost 0.25 > 0.20
        var skipped = result.Skipped.Single(s => s.Tool.ToolId == "correctness-review");
        Assert.Equal(SkipReason.Budget, skipped.Reason);
    }

    [Fact]
    public async Task Gate_verdicts_are_recorded()
    {
        _tools.AddTool("release-gate", new Dictionary<string, string>
        {
            ["tool.yaml"] = TempToolLibrary.Manifest("release-gate").Replace("type: reviewer", "type: gate").Replace("kind: findings", "kind: verdict"),
            ["SKILL.md"] = TempToolLibrary.Skill("release-gate"),
            ["output.schema.json"] = """{ "type": "object", "required": ["verdict", "reason"] }""",
        });
        _mock.Respond("release-gate", MockResponse.Json("""{ "verdict": "fail", "reason": "Unsafe SQL.", "findings": [] }"""));
        var config = Config(Instance + "\n  - name: gate\n    tools:\n      - id: release-gate\n        version: 1.0.0\n");

        var result = await RunAsync(config);

        Assert.Equal(Verdict.Fail, result.ToolRuns.Single(r => r.Tool.ToolId == "release-gate").Verdict);
        Assert.Equal(Verdict.Fail, _telemetry.Events.OfType<ToolCompleted>().Single(e => e.Tool.ToolId == "release-gate").Verdict);
    }

    [Fact]
    public async Task Missing_tool_fails_the_run_before_anything_executes()
    {
        var config = Config(Instance.Replace("id: correctness-review", "id: does-not-exist", StringComparison.Ordinal));

        var result = await RunAsync(config);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("does-not-exist", result.Error, StringComparison.Ordinal);
        Assert.Empty(_mock.Requests);
        Assert.IsType<RunStarted>(_telemetry.Events[0]);
        Assert.Equal(RunStatus.Failed, Assert.IsType<RunCompleted>(_telemetry.Events[^1]).Status);
    }

    [Fact]
    public async Task Version_mismatch_fails_the_run()
    {
        var result = await RunAsync(Config(Instance.Replace("\"^1.0.0\"", "\"^2.0.0\"", StringComparison.Ordinal)));

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("1.2.0", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_adapter_fails_the_run()
    {
        var result = await RunAsync(Config(Instance.Replace("adapter: mock", "adapter: copilot-cli", StringComparison.Ordinal)));

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("copilot-cli", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Mode_not_allowed_by_the_instance_fails_the_run()
    {
        var result = await RunAsync(mode: RunMode.Repo);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("repo mode", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Bad_base_ref_fails_the_run()
    {
        var result = await RunAsync(baseRef: "no-such-branch");

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("no-such-branch", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Secrets_quoted_in_findings_are_redacted_in_telemetry_but_not_for_the_developer()
    {
        var key = "AKIA" + "IOSFODNN7EXAMPLE";
        _mock.Respond("security-review", MockResponse.Json(Findings(Finding(15, "security.secrets", $"Hardcoded AWS key {key}"))));

        var result = await RunAsync();

        // The person running mcc sees the real finding; nothing written to telemetry contains the key.
        Assert.Contains(key, result.Findings.Single(f => f.ToolId == "security-review").Title, StringComparison.Ordinal);
        var recorded = _telemetry.Events.OfType<FindingCreated>().Single(e => e.Finding.ToolId == "security-review").Finding;
        Assert.Equal("Hardcoded AWS key [REDACTED:aws-key]", recorded.Title);
        Assert.Equal(result.Findings.Single(f => f.ToolId == "security-review").Fingerprint, recorded.Fingerprint);
    }

    [Fact]
    public async Task Finding_in_a_file_the_agent_made_up_still_gets_a_fingerprint()
    {
        _mock.Respond("correctness-review", MockResponse.Json(Findings(Finding(3, "correctness", "Ghost", file: "src/ghost.cs"))));

        var result = await RunAsync();

        var ghost = result.Findings.Single(f => f.File == "src/ghost.cs");
        Assert.Equal(Fingerprint.Compute("src/ghost.cs", CategoryFamily.Correctness, ""), ghost.Fingerprint);
        Assert.False(ghost.InDiff);
    }
}
