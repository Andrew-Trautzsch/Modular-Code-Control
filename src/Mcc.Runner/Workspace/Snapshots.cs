using System.Globalization;
using Mcc.Core;
using Mcc.Runner.Git;

namespace Mcc.Runner.Workspace;

/// <summary>What restoring a run's files did.</summary>
/// <param name="Restored">Files set to the target snapshot (written or deleted).</param>
/// <param name="Skipped">Files left alone because they changed since: they no longer match the starting snapshot.</param>
public sealed record RestoreResult(IReadOnlyList<string> Restored, IReadOnlyList<string> Skipped);

/// <summary>
/// Snapshots of a git working folder (ADR-0008 §6): every file that isn't ignored, tracked or not, written as a git
/// tree object through a temporary copy of the index. The branch, the real index (staged changes), and the history are
/// never touched; the tree objects live in the repository's own object store until git prunes unreferenced objects
/// (by default after two weeks).
/// </summary>
public sealed class Snapshots
{
    /// <summary>How many paths go into one git command, to stay under command-line limits.</summary>
    private const int Batch = 100;

    private readonly GitClient _git;

    private Snapshots(string root)
    {
        Root = root;
        _git = new GitClient(root);
    }

    /// <summary>The repository root (or worktree root) the snapshots are of.</summary>
    public string Root { get; }

    /// <summary>Snapshots of the git working folder containing <paramref name="folder"/>, or null when it isn't in one.</summary>
    public static async Task<Snapshots?> OpenAsync(string folder, CancellationToken cancellationToken = default)
    {
        var root = await Context.ChangeContextBuilder.FindRootAsync(folder, cancellationToken);
        return root is null ? null : new Snapshots(root);
    }

    /// <summary>Writes the working folder's current files as a tree object and returns its id.</summary>
    public async Task<string> TakeAsync(CancellationToken cancellationToken = default)
    {
        var temp = Path.Combine(Path.GetTempPath(), $"mcc-index-{Guid.NewGuid():N}");
        try
        {
            // Starting from a copy of the real index lets git skip unchanged files (it has their stat data).
            var index = await GitPathAsync("index", cancellationToken);
            var environment = new Dictionary<string, string?> { ["GIT_INDEX_FILE"] = temp };
            if (File.Exists(index))
            {
                File.Copy(index, temp);
            }
            else if (await HasHeadAsync(cancellationToken))
            {
                await _git.RunAsync(["read-tree", "HEAD"], environment, cancellationToken: cancellationToken);
            }

            await _git.RunAsync(["add", "--all", "--", "."], environment, cancellationToken: cancellationToken);
            return (await _git.RunAsync(["write-tree"], environment, cancellationToken: cancellationToken)).Trim();
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <summary>The files that differ between two snapshots, with lines added and removed.</summary>
    public async Task<IReadOnlyList<FileChange>> ChangesAsync(string from, string to, CancellationToken cancellationToken = default)
    {
        if (from == to)
        {
            return [];
        }

        string[] diff = ["diff-tree", "-r", "--no-renames", "-z", "--end-of-options", from, to];
        var statuses = ParseNameStatus(await _git.RunAsync([.. diff[..4], "--name-status", .. diff[4..]], cancellationToken));
        var counts = ParseNumstat(await _git.RunAsync([.. diff[..4], "--numstat", .. diff[4..]], cancellationToken));
        return
        [
            .. statuses.Select(s => counts.TryGetValue(s.Path, out var c) ? new FileChange(s.Path, s.Status, c.Added, c.Removed) : new FileChange(s.Path, s.Status, null, null))
                .OrderBy(c => c.Path, StringComparer.Ordinal),
        ];
    }

    /// <summary>The changes between two snapshots as a unified diff, cut at <paramref name="maxChars"/>.</summary>
    public async Task<(string Diff, bool Truncated)> DiffAsync(string from, string to, int maxChars, CancellationToken cancellationToken = default)
    {
        // --no-ext-diff/--no-textconv: never run diff programs configured by the (untrusted) repository.
        var diff = await _git.RunAsync(
            ["diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--unified=3", "--src-prefix=a/", "--dst-prefix=b/", "--end-of-options", from, to],
            cancellationToken);
        return diff.Length > maxChars ? (diff[..maxChars], true) : (diff, false);
    }

    /// <summary>
    /// Sets the files that differ between <paramref name="from"/> and <paramref name="to"/> to their content in
    /// <paramref name="to"/>: written from it, or deleted where it doesn't have them. A file is only touched if it still
    /// matches <paramref name="from"/> (so later edits survive), unless <paramref name="force"/>. Only the working folder
    /// changes, never the index.
    /// </summary>
    public async Task<RestoreResult> RestoreAsync(string from, string to, bool force, CancellationToken cancellationToken = default)
    {
        var changes = await ChangesAsync(from, to, cancellationToken);
        var paths = changes.Select(c => c.Path).ToList();
        var expected = await BlobsAsync(from, paths, cancellationToken);
        var current = await CurrentBlobsAsync(paths, cancellationToken);

        var restored = new List<string>();
        var skipped = new List<string>();
        var write = new List<string>();
        foreach (var change in changes)
        {
            if (!force && expected.GetValueOrDefault(change.Path) != current.GetValueOrDefault(change.Path))
            {
                skipped.Add(change.Path);
                continue;
            }

            if (change.Status == FileChangeStatus.Deleted)
            {
                // The target doesn't have it: remove it.
                var full = FullPath(change.Path);
                if (File.Exists(full))
                {
                    File.Delete(full);
                }

                restored.Add(change.Path);
            }
            else
            {
                write.Add(change.Path);
                restored.Add(change.Path);
            }
        }

        foreach (var chunk in write.Chunk(Batch))
        {
            await _git.RunAsync(["restore", $"--source={to}", "--worktree", "--", .. chunk], cancellationToken);
        }

        return new RestoreResult(restored, skipped);
    }

    /// <summary>Creates a detached worktree at <paramref name="path"/> whose files are exactly <paramref name="tree"/>.</summary>
    public async Task AddWorktreeAsync(string path, string tree, CancellationToken cancellationToken = default)
    {
        await _git.RunAsync(["worktree", "add", "--detach", "--quiet", path, "HEAD"], cancellationToken);
        await new GitClient(path).RunAsync(["read-tree", "-u", "--reset", tree], cancellationToken);
    }

    /// <summary>Removes a worktree made by <see cref="AddWorktreeAsync"/>, even with changes in it.</summary>
    public async Task RemoveWorktreeAsync(string path, CancellationToken cancellationToken = default)
    {
        await _git.TryRunAsync(["worktree", "remove", "--force", path], cancellationToken);
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }

        await _git.TryRunAsync(["worktree", "prune"], cancellationToken);
    }

    /// <summary>The repository's shared git folder (the same for every worktree), where MCC keeps its run records.</summary>
    public Task<string> CommonDirectoryAsync(CancellationToken cancellationToken = default) => GitPathFromAsync(["rev-parse", "--git-common-dir"], cancellationToken);

    public async Task<bool> HasHeadAsync(CancellationToken cancellationToken = default) =>
        (await _git.TryRunAsync(["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken)).ExitCode == 0;

    private Task<string> GitPathAsync(string name, CancellationToken cancellationToken) =>
        GitPathFromAsync(["rev-parse", "--git-path", name], cancellationToken);

    private async Task<string> GitPathFromAsync(string[] args, CancellationToken cancellationToken)
    {
        var path = (await _git.RunAsync(args, cancellationToken)).Trim();
        return Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(Root, path));
    }

    private string FullPath(string relative) => Path.GetFullPath(Path.Combine(Root, relative));

    /// <summary>Each path's blob id in a tree; paths it doesn't have are left out.</summary>
    private async Task<Dictionary<string, string>> BlobsAsync(string tree, IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var blobs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var chunk in paths.Chunk(Batch))
        {
            var output = await _git.RunAsync(["ls-tree", "-r", "-z", "--full-tree", tree, "--", .. chunk], cancellationToken);
            foreach (var entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            {
                // "<mode> blob <id>\t<path>"
                var tab = entry.IndexOf('\t', StringComparison.Ordinal);
                var fields = entry[..tab].Split(' ');
                blobs[entry[(tab + 1)..]] = fields[2];
            }
        }

        return blobs;
    }

    /// <summary>The blob id each file on disk would get (with the repository's filters, e.g. line endings); missing files are left out.</summary>
    private async Task<Dictionary<string, string>> CurrentBlobsAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        var existing = paths.Where(p => File.Exists(FullPath(p))).ToList();
        var blobs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var chunk in existing.Chunk(Batch))
        {
            var ids = (await _git.RunAsync(["hash-object", "--stdin-paths"], null, string.Join('\n', chunk) + "\n", cancellationToken))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries);
            for (var i = 0; i < chunk.Length && i < ids.Length; i++)
            {
                blobs[chunk[i]] = ids[i].Trim();
            }
        }

        return blobs;
    }

    private static List<(string Path, FileChangeStatus Status)> ParseNameStatus(string output)
    {
        var parts = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var result = new List<(string, FileChangeStatus)>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            var status = parts[i][0] switch
            {
                'A' => FileChangeStatus.Added,
                'D' => FileChangeStatus.Deleted,
                _ => FileChangeStatus.Modified,
            };
            result.Add((parts[i + 1], status));
        }

        return result;
    }

    /// <summary><c>--numstat -z</c>: "added\tremoved\tpath\0", with "-" for binary files.</summary>
    private static Dictionary<string, (int? Added, int? Removed)> ParseNumstat(string output)
    {
        var counts = new Dictionary<string, (int?, int?)>(StringComparer.Ordinal);
        foreach (var entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = entry.Split('\t', 3);
            if (fields.Length == 3)
            {
                counts[fields[2]] = (Number(fields[0]), Number(fields[1]));
            }
        }

        return counts;
    }

    private static int? Number(string text) => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
}
