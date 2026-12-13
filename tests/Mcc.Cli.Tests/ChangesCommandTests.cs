using Mcc.Adapters;
using Mcc.Adapters.Mock;
using Mcc.Core.Pipelines;
using Mcc.Runner.Execution;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tests;
using Mcc.Runner.Tools;
using Spectre.Console.Testing;

namespace Mcc.Cli.Tests;

/// <summary><c>mcc diff</c>, <c>mcc undo</c>, and <c>mcc apply</c> on a run that changed files.</summary>
public sealed class ChangesCommandTests : IAsyncLifetime
{
    private readonly TempToolLibrary _tools = new();
    private TempGitRepo _repo = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _tools.AddTextTool("builder", abilities: "[read, edit]");
        _repo = await TempGitRepo.CreateAsync();
        await _repo.Write("src/app.js", "original\n").CommitAllAsync("base");
    }

    public ValueTask DisposeAsync()
    {
        _repo.Dispose();
        _tools.Dispose();
        return ValueTask.CompletedTask;
    }

    private async Task<Guid> RunBuilderAsync(string workspace = "in-place")
    {
        var mock = new MockAdapter().Respond("builder", MockResponse.Text("done") with
        {
            OnRun = request =>
            {
                File.WriteAllText(Path.Combine(request.WorkingDirectory, "src", "app.js"), "built\n");
                File.WriteAllText(Path.Combine(request.WorkingDirectory, "src", "new.js"), "new\n");
            },
        });
        var pipeline = PipelineParser.Parse($"name: build\nadapter: mock\ntrack: none\nworkspace: {workspace}\ncars:\n  - name: work\n    steps:\n      - tool: builder\n").Value;
        var result = await new PipelineRunner(new FileToolSource(_tools.Root), new AdapterRegistry(mock), new InMemoryTelemetrySink())
            .RunAsync(new RunRequest { Pipeline = pipeline!, RepositoryPath = _repo.Root }, Ct);
        return result.RunId;
    }

    private static async Task<(int ExitCode, string Output)> MccAsync(params string[] args)
    {
        var console = new TestConsole().Width(250);
        var exitCode = await MccApp.Create(console).RunAsync(args, Ct);
        return (exitCode, console.Output);
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_repo.Root, path));

    [Fact]
    public async Task Diff_shows_what_a_run_changed()
    {
        var run = await RunBuilderAsync();

        var (code, diff) = await MccAsync("diff", run.ToString()[..13], "--repo", _repo.Root);
        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("+built", diff, StringComparison.Ordinal);
        Assert.Contains("b/src/new.js", diff, StringComparison.Ordinal);

        var (_, stat) = await MccAsync("diff", run.ToString(), "--stat", "--repo", _repo.Root);
        Assert.Contains("modified  src/app.js +1 -1", stat, StringComparison.Ordinal);
        Assert.Contains("added     src/new.js +1 -0", stat, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Undo_puts_files_back_but_leaves_files_edited_since_alone()
    {
        var run = await RunBuilderAsync();
        _repo.Write("src/new.js", "the developer kept working on this\n");

        var (code, output) = await MccAsync("undo", run.ToString(), "--repo", _repo.Root);

        Assert.Equal(ExitCodes.Partial, code);
        Assert.Contains("Undid 1 file", output, StringComparison.Ordinal);
        Assert.Contains("Left 1 file alone: they changed since the run. Pass --force", output, StringComparison.Ordinal);
        Assert.Equal("original\n", Read("src/app.js"));
        Assert.Equal("the developer kept working on this\n", Read("src/new.js"));
    }

    [Fact]
    public async Task Apply_brings_an_isolated_runs_changes_into_the_folder()
    {
        var run = await RunBuilderAsync("isolated");
        Assert.Equal("original\n", Read("src/app.js"));

        var (code, output) = await MccAsync("apply", run.ToString(), "--repo", _repo.Root);

        Assert.Equal(ExitCodes.Ok, code);
        Assert.Contains("Applied 2 files", output, StringComparison.Ordinal);
        Assert.Equal("built\n", Read("src/app.js"));
        Assert.Equal("new\n", Read("src/new.js"));
    }

    [Fact]
    public async Task Unknown_runs_are_explained()
    {
        var (code, output) = await MccAsync("undo", "abcd1234", "--repo", _repo.Root);

        Assert.Equal(ExitCodes.Failed, code);
        Assert.Contains("no run abcd1234 that changed files", output, StringComparison.Ordinal);
    }
}
