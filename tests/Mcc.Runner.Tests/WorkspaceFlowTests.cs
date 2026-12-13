using Mcc.Adapters;
using Mcc.Adapters.Mock;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Core.Telemetry;
using Mcc.Runner.Execution;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;
using Mcc.Runner.Workspace;

namespace Mcc.Runner.Tests;

/// <summary>What runs change in their workspace (ADR-0008 §6): snapshots, per-tool changes, undo, and isolated copies.</summary>
public sealed class WorkspaceFlowTests : IAsyncLifetime
{
    private readonly TempToolLibrary _tools = new();
    private readonly InMemoryTelemetrySink _telemetry = new();
    private readonly MockAdapter _mock = new();
    private TempGitRepo _repo = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _tools.AddTextTool("planner", abilities: "[read]");
        _tools.AddTextTool("builder", abilities: "[read, edit]");
        _tools.AddTextTool("tester", abilities: "[read, run]");
        _tools.AddTextTool("reviewer", abilities: "[read]");
        _mock.Respond("planner", MockResponse.Text("plan"));
        _mock.Respond("reviewer", MockResponse.Text("looks fine"));
        _mock.Respond("builder", Writes("builder", ("src/app.js", "built\n"), ("src/new.js", "new\n")));
        _mock.Respond("tester", Writes("tester", ("tests/app.test.js", "test\n")));

        _repo = await TempGitRepo.CreateAsync();
        await _repo.Write("src/app.js", "original\n").Write("README.md", "# app\n").CommitAllAsync("base");
    }

    public ValueTask DisposeAsync()
    {
        _repo.Dispose();
        _tools.Dispose();
        return ValueTask.CompletedTask;
    }

    /// <summary>A mock agent that writes files in its working directory, and records where it worked.</summary>
    private MockResponse Writes(string id, params (string Path, string Content)[] files) => MockResponse.Text($"{id} done") with
    {
        OnRun = request =>
        {
            foreach (var (path, content) in files)
            {
                var full = Path.Combine(request.WorkingDirectory, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content);
            }
        },
    };

    private const string Build = """
        name: build
        adapter: mock
        track: none
        cars:
          - name: work
            steps:
              - tool: planner
              - tool: builder
                after: pipe
              - tool: tester
                after: pipe
              - tool: reviewer
                after: pipe
        """;

    private Task<RunResult> RunAsync(string yaml, string? folder = null)
    {
        var parsed = PipelineParser.Parse(yaml);
        Assert.True(parsed.IsValid, string.Join("; ", parsed.Errors));
        return new PipelineRunner(new FileToolSource(_tools.Root), new AdapterRegistry(_mock), _telemetry)
            .RunAsync(new RunRequest { Pipeline = parsed.Value, RepositoryPath = folder ?? _repo.Root }, Ct);
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_repo.Root, path));

    private static ToolRunResult Run(RunResult result, string toolId) => result.ToolRuns.Single(r => r.Tool.ToolId == toolId);

    private static string[] Paths(IEnumerable<FileChange>? files) => [.. (files ?? []).Select(f => f.Path)];

    [Fact]
    public async Task Each_writing_tool_gets_the_changes_of_its_step()
    {
        var result = await RunAsync(Build);

        Assert.Equal(RunStatus.Succeeded, result.Status);
        Assert.Null(Run(result, "planner").ChangedFiles); // it can only read
        Assert.Equal(["src/app.js", "src/new.js"], Paths(Run(result, "builder").ChangedFiles));
        Assert.Equal(["tests/app.test.js"], Paths(Run(result, "tester").ChangedFiles));
        Assert.Equal(new FileChange("src/app.js", FileChangeStatus.Modified, 1, 1), Run(result, "builder").ChangedFiles![0]);

        var changes = result.Changes!;
        Assert.Equal(WorkspaceMode.InPlace, changes.Workspace);
        Assert.Equal(["src/app.js", "src/new.js", "tests/app.test.js"], Paths(changes.Files));
        Assert.Contains("+built", changes.Diff, StringComparison.Ordinal);
        Assert.Equal("built\n", Read("src/app.js")); // in place: the changes are in the folder
    }

    [Fact]
    public async Task A_piped_tool_hears_which_files_the_step_before_changed()
    {
        await RunAsync(Build);

        var tester = _mock.Requests.Single(r => r.ToolId == "tester").Input.ReplaceLineEndings("\n");
        Assert.Contains("Files changed in builder's step (2; they're in the working directory):\n- modified: src/app.js (+1 -1)\n- added: src/new.js (+1 -0)", tester, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Changes_are_recorded_in_telemetry_after_each_writing_step()
    {
        var result = await RunAsync(Build);

        var builder = _telemetry.Events.OfType<ToolCompleted>().Single(e => e.Tool.ToolId == "builder");
        Assert.Equal(["src/app.js", "src/new.js"], Paths(builder.ChangedFiles));
        Assert.False(builder.ChangesShared);
        Assert.Null(_telemetry.Events.OfType<ToolCompleted>().Single(e => e.Tool.ToolId == "planner").ChangedFiles);

        var runChanges = Assert.Single(_telemetry.Events.OfType<RunChanges>());
        Assert.Equal(3, runChanges.Files.Count);
        Assert.Contains("+built", runChanges.Diff, StringComparison.Ordinal);
        Assert.IsType<RunCompleted>(_telemetry.Events[^1]);
        Assert.Equal(result.RunId, runChanges.RunId);
    }

    [Fact]
    public async Task Tools_that_write_at_the_same_time_share_their_steps_changes()
    {
        var result = await RunAsync("""
            name: together
            adapter: mock
            track: none
            cars:
              - name: work
                steps:
                  - parallel:
                      - tool: builder
                      - tool: tester
            """);

        Assert.Equal(["src/app.js", "src/new.js", "tests/app.test.js"], Paths(Run(result, "builder").ChangedFiles));
        Assert.True(Run(result, "tester").ChangesShared);
    }

    [Fact]
    public async Task A_run_can_be_undone_and_applied_again_from_its_record()
    {
        _repo.Write("README.md", "# app, edited before the run\n");
        var result = await RunAsync(Build);
        var snapshots = (await Snapshots.OpenAsync(_repo.Root, Ct))!;
        var (record, _) = await RunRecords.FindAsync(await snapshots.CommonDirectoryAsync(Ct), result.RunId.ToString(), Ct);

        Assert.Equal(result.Changes!.Before, record!.Before);
        var undo = await snapshots.RestoreAsync(record.After, record.Before, force: false, Ct);

        Assert.Equal(3, undo.Restored.Count);
        Assert.Equal("original\n", Read("src/app.js"));
        Assert.False(File.Exists(Path.Combine(_repo.Root, "src", "new.js")));
        Assert.Equal("# app, edited before the run\n", Read("README.md")); // not the run's change: untouched

        await snapshots.RestoreAsync(record.Before, record.After, force: false, Ct);
        Assert.Equal("built\n", Read("src/app.js"));
    }

    [Fact]
    public async Task Read_only_pipelines_take_no_snapshots()
    {
        var result = await RunAsync("""
            name: read-only
            adapter: mock
            track: none
            cars:
              - name: work
                steps:
                  - tool: planner
                  - tool: reviewer
                    after: pipe
            """);

        Assert.Equal(2, result.ToolRuns.Count);
        Assert.Null(result.Changes);
        Assert.Empty(_telemetry.Events.OfType<RunChanges>());
        Assert.False(Directory.Exists(Path.Combine(_repo.Root, ".git", "mcc")));
    }

    [Fact]
    public async Task An_isolated_run_works_in_a_copy_and_keeps_its_changes_aside()
    {
        _repo.Write("README.md", "# app, uncommitted\n");

        var result = await RunAsync(Build.Replace("track: none", "track: none\nworkspace: isolated", StringComparison.Ordinal));

        // The agents worked in a temporary copy that had the uncommitted change, and which is gone now.
        var copy = _mock.Requests.Single(r => r.ToolId == "builder").WorkingDirectory;
        Assert.NotEqual(Path.GetFullPath(_repo.Root), Path.GetFullPath(copy));
        Assert.False(Directory.Exists(copy));

        // Your files didn't change; the changes are kept as a diff and a record.
        Assert.Equal("original\n", Read("src/app.js"));
        Assert.Equal("# app, uncommitted\n", Read("README.md"));
        var changes = result.Changes!;
        Assert.Equal(WorkspaceMode.Isolated, changes.Workspace);
        Assert.Equal(Path.GetFullPath(_repo.Root), Path.GetFullPath(changes.Folder));
        Assert.Equal(["src/app.js", "src/new.js", "tests/app.test.js"], Paths(changes.Files));

        // Applying them brings them into your folder, next to your own uncommitted change.
        var snapshots = (await Snapshots.OpenAsync(_repo.Root, Ct))!;
        var apply = await snapshots.RestoreAsync(changes.Before, changes.After, force: false, Ct);
        Assert.Empty(apply.Skipped);
        Assert.Equal("built\n", Read("src/app.js"));
        Assert.Equal("# app, uncommitted\n", Read("README.md"));
    }

    [Fact]
    public async Task An_isolated_run_needs_a_git_repository()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-no-repo-").FullName;
        try
        {
            var result = await RunAsync(Build.Replace("track: none", "track: none\nworkspace: isolated", StringComparison.Ordinal), folder);

            Assert.Equal(RunStatus.Failed, result.Status);
            Assert.Contains("isolated needs a git repository", result.Error, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_run_outside_git_works_but_records_no_changes()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-no-repo-").FullName;
        try
        {
            var result = await RunAsync(Build, folder);

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.Null(result.Changes);
            Assert.Null(Run(result, "builder").ChangedFiles);
            Assert.True(File.Exists(Path.Combine(folder, "src", "new.js")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
