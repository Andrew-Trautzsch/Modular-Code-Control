using Mcc.Runner.Git;

namespace Mcc.Runner.Context;

public enum ChangeKind
{
    Added,
    Modified,
    Deleted,
    Renamed,
    Copied,
    TypeChanged,
}

/// <param name="Path">Path relative to the repository root, forward slashes. For renames, the new path.</param>
public sealed record ChangedFile(string Path, ChangeKind Kind, string? OldPath = null);

/// <summary>
/// The change a run reviews: everything that differs between the merge base of <see cref="BaseRef"/> and the
/// working tree (committed and uncommitted changes to tracked files; untracked files are not included).
/// </summary>
public sealed record ChangeContext
{
    /// <summary>Absolute path of the repository root.</summary>
    public required string RepositoryRoot { get; init; }

    /// <summary><c>owner/name</c> from the origin remote, when there is one.</summary>
    public string? Repository { get; init; }

    public required string BaseRef { get; init; }

    public required string HeadSha { get; init; }

    /// <summary>
    /// The commit that finding line numbers refer to: <see cref="HeadSha"/> when the working tree is clean, null when
    /// it has uncommitted changes (then the lines refer to files on disk, which no commit captures).
    /// </summary>
    public string? CommitSha { get; init; }

    public required string Diff { get; init; }

    /// <summary>True when <see cref="Diff"/> was cut short because the change is very large.</summary>
    public bool DiffTruncated { get; init; }

    public required IReadOnlyList<ChangedFile> ChangedFiles { get; init; }

    public required IReadOnlyDictionary<string, IReadOnlyList<LineRange>> Hunks { get; init; }

    public bool HasChanges => ChangedFiles.Count > 0;

    /// <summary>Whether a finding's lines fall inside the diff, i.e. could be posted as an inline PR comment.</summary>
    public bool IsInDiff(string path, int lineStart, int lineEnd) =>
        Hunks.TryGetValue(path, out var ranges) && ranges.Any(r => r.Overlaps(lineStart, lineEnd));
}
