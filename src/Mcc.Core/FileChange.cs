namespace Mcc.Core;

/// <summary>What happened to a file between two snapshots of a workspace (ADR-0008 §6).</summary>
public enum FileChangeStatus
{
    Added,
    Modified,
    Deleted,
}

/// <summary>One file a run changed: its path (relative to the repository root, forward slashes) and line counts.</summary>
/// <param name="Added">Lines added; null for binary files.</param>
/// <param name="Removed">Lines removed; null for binary files.</param>
public sealed record FileChange(string Path, FileChangeStatus Status, int? Added, int? Removed);
