using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Runner.Git;

namespace Mcc.Runner.Workspace;

/// <summary>What a run changed, from its first snapshot to its last.</summary>
/// <param name="Folder">Where the changes belong: the run's folder (in place), or the repository an isolated run copied.</param>
public sealed record RunChangeSet(
    WorkspaceMode Workspace, string Folder, string Before, string After, IReadOnlyList<FileChange> Files, string Diff, bool DiffTruncated);

/// <summary>
/// Where a run's agents work (ADR-0008 §6), and the snapshots that record what they change.
/// <list type="bullet">
/// <item><b>In place:</b> the run's own folder. Snapshots are taken only when a tool can change files (edit or run)
/// and the folder is in a git repository.</item>
/// <item><b>Isolated:</b> a temporary git worktree whose files start as the repository's current files (uncommitted
/// changes included; ignored files such as dependencies are not copied). The result is kept as a diff, and the worktree
/// is removed when the run ends.</item>
/// </list>
/// </summary>
public sealed class RunWorkspace : IAsyncDisposable
{
    /// <summary>The most of a run's diff that's kept (and sent in telemetry).</summary>
    public const int MaxDiffChars = 100_000;

    private readonly Snapshots? _snapshots;
    private readonly Snapshots? _original;
    private readonly string? _worktree;
    private string? _last;
    private bool _broken;

    private RunWorkspace(WorkspaceMode mode, string folder, string changesFolder, Snapshots? snapshots, string? before, Snapshots? original = null, string? worktree = null)
    {
        Mode = mode;
        Folder = folder;
        ChangesFolder = changesFolder;
        _snapshots = snapshots;
        Before = before;
        _last = before;
        _original = original;
        _worktree = worktree;
    }

    public WorkspaceMode Mode { get; }

    /// <summary>Where the agents work.</summary>
    public string Folder { get; }

    /// <summary>Where the changes belong (the run's folder, or the repository an isolated run copied).</summary>
    public string ChangesFolder { get; }

    /// <summary>The snapshot before the first step; null when nothing is recorded.</summary>
    public string? Before { get; }

    /// <summary>Whether changes are recorded (a tool can change files, in a git repository).</summary>
    public bool Records => _snapshots is not null && !_broken;

    /// <summary>Why recording stopped partway through the run, if it did (e.g. git couldn't read a file).</summary>
    public string? Problem { get; private set; }

    /// <param name="folder">The run's folder: the repository root, or any folder for pipelines without a change.</param>
    /// <param name="writes">Whether any of the pipeline's tools can change files (edit or run).</param>
    public static async Task<RunWorkspace> PrepareAsync(WorkspaceMode mode, string folder, bool writes, CancellationToken cancellationToken = default)
    {
        if (mode == WorkspaceMode.InPlace)
        {
            var snapshots = writes ? await Snapshots.OpenAsync(folder, cancellationToken) : null;
            var before = snapshots is null ? null : await snapshots.TakeAsync(cancellationToken);
            return new RunWorkspace(mode, folder, folder, snapshots, before);
        }

        var original = await Snapshots.OpenAsync(folder, cancellationToken)
            ?? throw new GitException("workspace: isolated needs a git repository, and the run's folder isn't in one");
        if (!await original.HasHeadAsync(cancellationToken))
        {
            throw new GitException("workspace: isolated needs a repository with at least one commit");
        }

        // The copy starts from the repository's files as they are now, uncommitted changes included.
        var start = await original.TakeAsync(cancellationToken);
        var worktree = Path.Combine(Path.GetTempPath(), "mcc-worktrees", Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(Path.GetDirectoryName(worktree)!);
        await original.AddWorktreeAsync(worktree, start, cancellationToken);

        var inCopy = writes ? await Snapshots.OpenAsync(worktree, cancellationToken) : null;
        return new RunWorkspace(mode, worktree, original.Root, inCopy, inCopy is null ? null : start, original, worktree);
    }

    /// <summary>Takes a snapshot after a step that could change files, and returns what changed since the previous one.</summary>
    public async Task<IReadOnlyList<FileChange>?> StepDoneAsync(CancellationToken cancellationToken = default)
    {
        if (!Records || _last is null)
        {
            return null;
        }

        try
        {
            var tree = await _snapshots!.TakeAsync(cancellationToken);
            var changes = await _snapshots.ChangesAsync(_last, tree, cancellationToken);
            _last = tree;
            return changes;
        }
        catch (GitException ex)
        {
            // The run goes on; it just stops recording what it changes.
            _broken = true;
            Problem = $"stopped recording changes: {ex.Message}";
            return null;
        }
    }

    /// <summary>What the run changed in all, recorded in the repository so it can be undone or applied later.</summary>
    public async Task<RunChangeSet?> FinishAsync(Guid runId, string pipeline, DateTimeOffset startedAt, CancellationToken cancellationToken = default)
    {
        if (!Records || Before is null || _last is null)
        {
            return null;
        }

        IReadOnlyList<FileChange> files;
        string diff;
        bool truncated;
        try
        {
            files = await _snapshots!.ChangesAsync(Before, _last, cancellationToken);
            (diff, truncated) = await _snapshots.DiffAsync(Before, _last, MaxDiffChars, cancellationToken);
        }
        catch (GitException ex)
        {
            Problem = $"couldn't read what the run changed: {ex.Message}";
            return null;
        }

        await RunRecords.SaveAsync(await _snapshots.CommonDirectoryAsync(cancellationToken), new RunRecord
        {
            RunId = runId,
            Pipeline = pipeline,
            StartedAt = startedAt,
            Workspace = Mode,
            Folder = ChangesFolder,
            Before = Before,
            After = _last,
            Files = files,
        }, cancellationToken);

        return new RunChangeSet(Mode, ChangesFolder, Before, _last, files, diff, truncated);
    }

    public async ValueTask DisposeAsync()
    {
        if (_original is not null && _worktree is not null)
        {
            await _original.RemoveWorktreeAsync(_worktree);
        }
    }
}
