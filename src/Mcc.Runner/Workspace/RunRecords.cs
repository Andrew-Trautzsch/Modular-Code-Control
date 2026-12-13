using System.Text.Json;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Core.Serialization;

namespace Mcc.Runner.Workspace;

/// <summary>
/// What a run changed, kept so it can be shown, undone, or applied later: the snapshots before its first step and after
/// its last one, by tree id (ADR-0008 §6).
/// </summary>
public sealed record RunRecord
{
    public required Guid RunId { get; init; }

    public required string Pipeline { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required WorkspaceMode Workspace { get; init; }

    /// <summary>
    /// The folder the changes belong in: where an in-place run made them, or where an isolated run's changes can be
    /// applied (the repository it copied).
    /// </summary>
    public required string Folder { get; init; }

    /// <summary>The snapshot before the first step.</summary>
    public required string Before { get; init; }

    /// <summary>The snapshot after the last step that could change files.</summary>
    public required string After { get; init; }

    public IReadOnlyList<FileChange> Files { get; init; } = [];
}

/// <summary>
/// Run records, one JSON file per run in the repository's shared git folder (<c>.git/mcc/runs/&lt;run id&gt;.json</c>):
/// inside the repository, never tracked, and shared by its worktrees.
/// </summary>
public static class RunRecords
{
    public static string Directory(string gitCommonDirectory) => Path.Combine(gitCommonDirectory, "mcc", "runs");

    public static async Task SaveAsync(string gitCommonDirectory, RunRecord record, CancellationToken cancellationToken = default)
    {
        var directory = Directory(gitCommonDirectory);
        System.IO.Directory.CreateDirectory(directory);
        var json = JsonSerializer.Serialize(record, MccJson.Options);
        await File.WriteAllTextAsync(Path.Combine(directory, $"{record.RunId}.json"), json, cancellationToken);
    }

    /// <summary>A run by its id, or by the start of it (at least 4 characters) when that's unambiguous.</summary>
    /// <returns>The record, or null with the reason.</returns>
    public static async Task<(RunRecord? Record, string? Error)> FindAsync(string gitCommonDirectory, string idOrPrefix, CancellationToken cancellationToken = default)
    {
        var directory = Directory(gitCommonDirectory);
        var prefix = idOrPrefix.Trim().ToLowerInvariant();
        if (prefix.Length < 4 || prefix.Any(c => !Uri.IsHexDigit(c) && c != '-'))
        {
            return (null, $"'{idOrPrefix}' isn't a run id (give at least its first 4 characters)");
        }

        var matches = System.IO.Directory.Exists(directory)
            ? System.IO.Directory.EnumerateFiles(directory, "*.json").Where(f => Path.GetFileNameWithoutExtension(f).StartsWith(prefix, StringComparison.Ordinal)).ToList()
            : [];
        return matches.Count switch
        {
            0 => (null, $"no run {idOrPrefix} that changed files in this repository (MCC records runs whose tools can edit files or run commands)"),
            > 1 => (null, $"{idOrPrefix} matches {matches.Count} runs; give more of the id"),
            _ => (JsonSerializer.Deserialize<RunRecord>(await File.ReadAllTextAsync(matches[0], cancellationToken), MccJson.Options), null),
        };
    }
}
