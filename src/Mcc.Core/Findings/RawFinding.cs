namespace Mcc.Core.Findings;

/// <summary>
/// A finding exactly as a reviewer or gate tool returns it, before the runner adds IDs and attribution.
/// Line numbers refer to the head commit being reviewed.
/// </summary>
public sealed record RawFinding
{
    /// <summary>Path relative to the repository root.</summary>
    public string File { get; init; } = "";

    public int LineStart { get; init; }

    /// <summary>Defaults to <see cref="LineStart"/> when omitted.</summary>
    public int? LineEnd { get; init; }

    public Severity? Severity { get; init; }

    /// <summary>Dotted category, e.g. <c>security.injection</c>. See <see cref="Findings.Category"/>.</summary>
    public string Category { get; init; } = "";

    /// <summary>The tool's confidence that this is a real issue, from 0 to 1.</summary>
    public double? Confidence { get; init; }

    public string Title { get; init; } = "";

    public string Message { get; init; } = "";

    public string? SuggestedFix { get; init; }
}

/// <summary>The output shape for tools with <c>output.kind: findings</c>.</summary>
public sealed record FindingsOutput
{
    public IReadOnlyList<RawFinding> Findings { get; init; } = [];
}

/// <summary>The output shape for tools with <c>output.kind: verdict</c> (gates).</summary>
public sealed record VerdictOutput
{
    public Verdict? Verdict { get; init; }

    public string Reason { get; init; } = "";

    /// <summary>Optional findings that explain the verdict.</summary>
    public IReadOnlyList<RawFinding> Findings { get; init; } = [];
}

public enum Verdict
{
    Pass,
    Fail,
}
