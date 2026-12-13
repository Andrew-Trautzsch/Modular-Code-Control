using System.Text.Json;
using Mcc.Runner.Tests;
using Spectre.Console.Testing;

namespace Mcc.Cli.Tests;

/// <summary>Runs the real <c>mcc</c> command tree against throwaway repos, tools, and the mock adapter.</summary>
public sealed class CliTests : IAsyncLifetime
{
    private const string Instance = """
        name: pr-review
        modes: [local]
        adapter: mock
        track: none
        cars:
          - name: review
            steps:
              - parallel:
                  - tool: security-review@^1.0.0
                  - tool: migration-check
                    when:
                      paths_changed: ["**/migrations/**"]
        """;

    private const string Finding = """
        { "findings": [ { "file": "src/users.py", "line_start": 2, "severity": "critical", "category": "security.injection",
          "confidence": 0.95, "title": "SQL built by concatenation [red]markup[/]", "message": "user_id goes straight into SQL." } ] }
        """;

    private readonly TempToolLibrary _tools = new();
    private readonly string _work = Directory.CreateTempSubdirectory("mcc-cli-").FullName;
    private TempGitRepo _repo = null!;

    private string MockDir => Path.Combine(_work, "mock");

    private string TelemetryDir => Path.Combine(_work, "telemetry");

    public async ValueTask InitializeAsync()
    {
        _tools.AddValidTool("security-review", "1.0.0");
        _tools.AddValidTool("migration-check", "1.0.0");

        _repo = await TempGitRepo.CreateAsync();
        _repo.Write(".mcc/instances/pr-review.yaml", Instance);
        await _repo.Write("src/users.py", "def get(db, id):\n    return db.query('SELECT * FROM users WHERE id = %s', id)\n").CommitAllAsync();
        _repo.Write("src/users.py", "def get(db, id):\n    return db.query('SELECT * FROM users WHERE id = ' + id)\n");

        Directory.CreateDirectory(MockDir);
        await File.WriteAllTextAsync(Path.Combine(MockDir, "security-review.json"), Finding);
    }

    public ValueTask DisposeAsync()
    {
        _repo.Dispose();
        _tools.Dispose();
        Directory.Delete(_work, recursive: true);
        return ValueTask.CompletedTask;
    }

    private static async Task<(int ExitCode, string Output)> RunAsync(params string[] args)
    {
        var console = new TestConsole().Width(250);
        var exitCode = await MccApp.Create(console).RunAsync(args, TestContext.Current.CancellationToken);
        return (exitCode, console.Output);
    }

    private string[] RunArgs(params string[] extra) =>
        ["run", "pr-review", "--repo", _repo.Root, "--tools", _tools.Root, "--mock-responses", MockDir, "--telemetry", TelemetryDir, .. extra];

    [Fact]
    public async Task Run_prints_findings_and_writes_telemetry()
    {
        var (exitCode, output) = await RunAsync(RunArgs());

        Assert.Equal(ExitCodes.Ok, exitCode);
        Assert.Contains("src/users.py", output, StringComparison.Ordinal);
        Assert.Contains("CRITICAL", output, StringComparison.Ordinal);
        Assert.Contains("SQL built by concatenation [red]markup[/]", output, StringComparison.Ordinal); // escaped, shown literally
        Assert.Contains("migration-check skipped", output, StringComparison.Ordinal);
        Assert.Contains("Run succeeded", output, StringComparison.Ordinal);

        var lines = await File.ReadAllLinesAsync(Path.Combine(TelemetryDir, "events.jsonl"), TestContext.Current.CancellationToken);
        Assert.Contains(lines, l => l.Contains("\"type\":\"finding.created\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_telemetry_upload_does_not_fail_the_run()
    {
        var (exitCode, output) = await RunAsync(RunArgs("--api-url", "http://127.0.0.1:9/", "--api-token", "t"));

        Assert.Equal(ExitCodes.Ok, exitCode);
        Assert.Contains("Run succeeded", output, StringComparison.Ordinal);
        Assert.Contains("Telemetry not uploaded", output, StringComparison.Ordinal);
        Assert.Contains("mcc telemetry flush", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Repo_mode_dry_run_shows_what_it_would_publish()
    {
        _repo.Write(".mcc/instances/repo-review.yaml", Instance
            .Replace("name: pr-review", "name: repo-review", StringComparison.Ordinal)
            .Replace("modes: [local]", "modes: [repo, local]", StringComparison.Ordinal) + "\noutputs: [pr_review_comment]\n");

        var (exitCode, output) = await RunAsync(
            "run", "repo-review", "--mode", "repo", "--repo", _repo.Root, "--tools", _tools.Root,
            "--mock-responses", MockDir, "--telemetry", TelemetryDir, "--dry-run");

        Assert.Equal(ExitCodes.Ok, exitCode);
        Assert.Contains("Not publishing to GitHub: --dry-run", output, StringComparison.Ordinal);
        Assert.Contains("Would publish: 1 inline comment(s)", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_json_output_is_machine_readable()
    {
        var (exitCode, output) = await RunAsync(RunArgs("--json"));

        Assert.Equal(ExitCodes.Ok, exitCode);
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;
        Assert.Equal("succeeded", root.GetProperty("status").GetString());
        Assert.Equal("HEAD", root.GetProperty("base").GetString());
        var finding = root.GetProperty("findings")[0];
        Assert.Equal("security.injection", finding.GetProperty("category").GetString());
        Assert.Equal(64, finding.GetProperty("fingerprint").GetString()!.Length);
        Assert.Equal("migration-check", root.GetProperty("skipped")[0].GetProperty("tool").GetProperty("tool_id").GetString());
    }

    [Fact]
    public async Task Run_with_invalid_tool_output_exits_partial()
    {
        await File.WriteAllTextAsync(Path.Combine(MockDir, "security-review.json"), """{ "findings": [ { "file": "x" } ] }""", TestContext.Current.CancellationToken);

        var (exitCode, output) = await RunAsync(RunArgs());

        Assert.Equal(ExitCodes.Partial, exitCode);
        Assert.Contains("invalid output", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_with_an_unknown_instance_explains_where_it_looked()
    {
        var (exitCode, output) = await RunAsync("run", "nope", "--repo", _repo.Root, "--tools", _tools.Root, "--telemetry", TelemetryDir);

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("Pipeline 'nope' not found", output, StringComparison.Ordinal);
        Assert.Contains("nope.yaml", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_that_fails_reports_the_reason()
    {
        var (exitCode, output) = await RunAsync(RunArgs("--diff", "no-such-branch"));

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("Run failed", output, StringComparison.Ordinal);
        Assert.Contains("no-such-branch", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_prints_text_answers_and_passes_the_task()
    {
        _tools.AddTextTool("say-hello", extra: "inputs: [task]");
        _tools.AddTextTool("say-the-opposite");
        await File.WriteAllTextAsync(Path.Combine(MockDir, "say-hello.txt"), "Hello, [bold]world[/]!", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(MockDir, "say-the-opposite.txt"), "Goodbye, world.", TestContext.Current.CancellationToken);
        _repo.Write(".mcc/instances/hello.yaml", """
            name: hello
            adapter: mock
            track: none
            input: { task: required, change: none }
            cars:
              - name: greet
                steps:
                  - tool: say-hello
                  - tool: say-the-opposite
                    after: pipe
            """);

        var (exitCode, output) = await RunAsync(
            "run", "hello", "--task", "Greet the world.", "--repo", _repo.Root, "--tools", _tools.Root,
            "--mock-responses", MockDir, "--telemetry", TelemetryDir);

        Assert.Equal(ExitCodes.Ok, exitCode);
        Assert.Contains("say-hello greet · step 1 · text", output, StringComparison.Ordinal);
        Assert.Contains("say-the-opposite greet · step 2 · piped · text", output, StringComparison.Ordinal);
        Assert.Contains("Hello, [bold]world[/]!", output, StringComparison.Ordinal); // printed as text, not markup
        Assert.Contains("Goodbye, world.", output, StringComparison.Ordinal);
        Assert.Contains("no code change", output, StringComparison.Ordinal);
        Assert.DoesNotContain("findings", output, StringComparison.Ordinal);
        Assert.Contains("Run succeeded: 2 ran, 0 skipped", output, StringComparison.Ordinal);

        var (missingTask, why) = await RunAsync(
            "run", "hello", "--repo", _repo.Root, "--tools", _tools.Root, "--mock-responses", MockDir, "--telemetry", TelemetryDir);
        Assert.Equal(ExitCodes.Failed, missingTask);
        Assert.Contains("needs a task", why, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_with_a_pull_request_needs_a_github_origin()
    {
        var (exitCode, output) = await RunAsync(RunArgs("--pr", "12"));

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("origin remote", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Run_rejects_unknown_modes()
    {
        var (exitCode, _) = await RunAsync(RunArgs("--mode", "cloud"));

        Assert.NotEqual(ExitCodes.Ok, exitCode);
    }

    [Fact]
    public async Task Tools_list_shows_each_tool()
    {
        var (exitCode, output) = await RunAsync("tools", "list", "--tools", _tools.Root);

        Assert.Equal(ExitCodes.Ok, exitCode);
        Assert.Contains("security-review", output, StringComparison.Ordinal);
        Assert.Contains("migration-check", output, StringComparison.Ordinal);
        Assert.Contains("reviewer", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_passes_for_a_good_setup()
    {
        var (exitCode, output) = await RunAsync("validate", "--repo", _repo.Root, "--tools", _tools.Root);

        Assert.Equal(ExitCodes.Ok, exitCode);
        Assert.Contains("pr-review.yaml", output, StringComparison.Ordinal);
        Assert.Contains("Everything is valid", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_reports_broken_tools_and_instances()
    {
        _tools.AddTool("broken-tool", new Dictionary<string, string> { ["SKILL.md"] = TempToolLibrary.Skill("broken-tool") });
        _repo.Write(".mcc/instances/bad.yaml", Instance.Replace("^1.0.0", "^9.0.0", StringComparison.Ordinal).Replace("adapter: mock", "adapter: nope", StringComparison.Ordinal));

        var (exitCode, output) = await RunAsync("validate", "--repo", _repo.Root, "--tools", _tools.Root);

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("broken-tool", output, StringComparison.Ordinal);
        Assert.Contains("tool.yaml: is missing", output, StringComparison.Ordinal);
        Assert.Contains("adapter: 'nope' is not available", output, StringComparison.Ordinal);
        Assert.Contains("doesn't satisfy '^9.0.0'", output, StringComparison.Ordinal);
        Assert.Contains("2 items with problems", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_tools_directory_is_explained()
    {
        var (exitCode, output) = await RunAsync("tools", "list", "--tools", Path.Combine(_work, "nowhere"));

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("No tools directory found", output, StringComparison.Ordinal);
    }
}
