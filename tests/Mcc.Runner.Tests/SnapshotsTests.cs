using Mcc.Core;
using Mcc.Runner.Workspace;

namespace Mcc.Runner.Tests;

/// <summary>Snapshots of a working folder (ADR-0008 §6): what changed between them, and putting files back.</summary>
public sealed class SnapshotsTests : IAsyncLifetime
{
    private TempGitRepo _repo = null!;
    private Snapshots _snapshots = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _repo = await TempGitRepo.CreateAsync();
        _repo.Write(".gitignore", "build/\n").Write("src/app.js", "one\ntwo\n").Write("README.md", "# hi\n");
        await _repo.CommitAllAsync("base");
        _snapshots = (await Snapshots.OpenAsync(Path.Combine(_repo.Root, "src"), Ct))!;
    }

    public ValueTask DisposeAsync()
    {
        _repo.Dispose();
        return ValueTask.CompletedTask;
    }

    private string Read(string path) => File.ReadAllText(Path.Combine(_repo.Root, path));

    private bool Exists(string path) => File.Exists(Path.Combine(_repo.Root, path));

    [Fact]
    public async Task A_snapshot_has_untracked_files_but_not_ignored_ones_and_leaves_the_index_alone()
    {
        _repo.Write("staged.txt", "staged\n");
        await _repo.RunAsync("add", "staged.txt");
        var before = await _snapshots.TakeAsync(Ct);

        _repo.Write("new.txt", "untracked\n").Write("build/out.js", "ignored\n").Write("src/app.js", "one\nTWO\nthree\n");
        var after = await _snapshots.TakeAsync(Ct);

        var changes = await _snapshots.ChangesAsync(before, after, Ct);
        Assert.Equal(
            [new FileChange("new.txt", FileChangeStatus.Added, 1, 0), new FileChange("src/app.js", FileChangeStatus.Modified, 2, 1)],
            changes);

        // Only staged.txt is staged, as before; nothing else was added to the real index.
        Assert.Equal("staged.txt", (await _repo.RunAsync("diff", "--cached", "--name-only")).Trim());
        Assert.Contains("?? new.txt", await _repo.RunAsync("status", "--porcelain"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_diff_between_snapshots_is_a_normal_unified_diff()
    {
        var before = await _snapshots.TakeAsync(Ct);
        _repo.Write("src/app.js", "one\nTWO\n");
        var after = await _snapshots.TakeAsync(Ct);

        var (diff, truncated) = await _snapshots.DiffAsync(before, after, 10_000, Ct);

        Assert.False(truncated);
        Assert.Contains("--- a/src/app.js", diff, StringComparison.Ordinal);
        Assert.Contains("-two\n+TWO", diff.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.True((await _snapshots.DiffAsync(before, after, 10, Ct)).Truncated);
        Assert.Empty(await _snapshots.ChangesAsync(after, after, Ct));
    }

    [Fact]
    public async Task Restoring_puts_files_back_and_leaves_files_changed_since_alone()
    {
        var before = await _snapshots.TakeAsync(Ct);
        _repo.Write("src/app.js", "changed\n").Write("added.txt", "new\n").Delete("README.md").Write("notes.txt", "run's\n");
        var after = await _snapshots.TakeAsync(Ct);
        _repo.Write("notes.txt", "edited by the developer after the run\n");

        var undo = await _snapshots.RestoreAsync(after, before, force: false, Ct);

        Assert.Equal(["README.md", "added.txt", "src/app.js"], undo.Restored.Order(StringComparer.Ordinal));
        Assert.Equal(["notes.txt"], undo.Skipped);
        Assert.Equal("one\ntwo\n", Read("src/app.js"));
        Assert.Equal("# hi\n", Read("README.md"));
        Assert.False(Exists("added.txt"));
        Assert.Equal("edited by the developer after the run\n", Read("notes.txt"));

        // --force overwrites it too (it didn't exist before the run, so it goes).
        var forced = await _snapshots.RestoreAsync(after, before, force: true, Ct);
        Assert.Contains("notes.txt", forced.Restored);
        Assert.False(Exists("notes.txt"));

        // And applying brings the run's changes back.
        var apply = await _snapshots.RestoreAsync(before, after, force: false, Ct);
        Assert.Empty(apply.Skipped);
        Assert.Equal("changed\n", Read("src/app.js"));
        Assert.Equal("run's\n", Read("notes.txt"));
    }

    [Fact]
    public async Task A_worktree_starts_with_the_snapshots_files_and_is_removed_afterwards()
    {
        _repo.Write("src/app.js", "uncommitted\n").Write("draft.txt", "untracked\n");
        var start = await _snapshots.TakeAsync(Ct);
        var worktree = Path.Combine(Path.GetTempPath(), "mcc-tests", "wt-" + Guid.NewGuid().ToString("N")[..8]);

        await _snapshots.AddWorktreeAsync(worktree, start, Ct);
        try
        {
            Assert.Equal("uncommitted\n", File.ReadAllText(Path.Combine(worktree, "src", "app.js")));
            Assert.Equal("untracked\n", File.ReadAllText(Path.Combine(worktree, "draft.txt")));
            var inCopy = (await Snapshots.OpenAsync(worktree, Ct))!;
            Assert.Equal(await _snapshots.CommonDirectoryAsync(Ct), await inCopy.CommonDirectoryAsync(Ct));
        }
        finally
        {
            await _snapshots.RemoveWorktreeAsync(worktree, Ct);
        }

        Assert.False(Directory.Exists(worktree));
        Assert.DoesNotContain(worktree.Replace('\\', '/'), (await _repo.RunAsync("worktree", "list")).Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Run_records_are_found_by_id_or_a_unique_start_of_it()
    {
        var common = await _snapshots.CommonDirectoryAsync(Ct);
        var id = Guid.Parse("01a27001-be9a-733a-be8c-24839b55cd31");
        await RunRecords.SaveAsync(common, new RunRecord
        {
            RunId = id, Pipeline = "dev", StartedAt = DateTimeOffset.UnixEpoch, Workspace = Core.Pipelines.WorkspaceMode.InPlace,
            Folder = _repo.Root, Before = "a", After = "b",
        }, Ct);

        Assert.Equal(id, (await RunRecords.FindAsync(common, "01a27001-be9a", Ct)).Record!.RunId);
        Assert.Equal(id, (await RunRecords.FindAsync(common, id.ToString(), Ct)).Record!.RunId);
        Assert.Contains("no run", (await RunRecords.FindAsync(common, "ffff", Ct)).Error, StringComparison.Ordinal);
        Assert.Contains("isn't a run id", (await RunRecords.FindAsync(common, "x", Ct)).Error, StringComparison.Ordinal);
        Assert.StartsWith(Path.Combine(_repo.Root, ".git"), common, StringComparison.OrdinalIgnoreCase);
    }
}
