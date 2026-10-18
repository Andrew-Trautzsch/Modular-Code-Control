namespace Mcc.Core.Findings;

/// <summary>
/// A finding after the runner has attributed it: who produced it (tool version and content hash),
/// in which run, against which commit, plus a fingerprint for matching it across commits and tools.
/// This is what telemetry records and what analytics are computed from.
/// </summary>
public sealed record Finding
{
    public required Guid FindingId { get; init; }

    public required Guid RunId { get; init; }

    public required Guid ToolRunId { get; init; }

    public required string ToolId { get; init; }

    public required string ToolVersion { get; init; }

    public required string ToolContentHash { get; init; }

    /// <summary>The head commit the line numbers refer to. Null when reviewing uncommitted local changes.</summary>
    public string? CommitSha { get; init; }

    public required string File { get; init; }

    public required int LineStart { get; init; }

    public required int LineEnd { get; init; }

    public required Severity Severity { get; init; }

    /// <summary>Normalized dotted category, e.g. <c>security.injection</c>.</summary>
    public required string Category { get; init; }

    public required CategoryFamily CategoryFamily { get; init; }

    public required double Confidence { get; init; }

    public required string Title { get; init; }

    public required string Message { get; init; }

    public string? SuggestedFix { get; init; }

    public required string Fingerprint { get; init; }

    public required int FingerprintVersion { get; init; }

    /// <summary>
    /// Whether the flagged lines are part of the change being reviewed. Findings outside the diff are kept
    /// (they are still useful data) but can't be posted as inline PR comments.
    /// </summary>
    public required bool InDiff { get; init; }

    /// <summary>True when produced by a shadow (candidate) tool version. Shadow findings are recorded, never shown.</summary>
    public bool IsShadow { get; init; }
}
