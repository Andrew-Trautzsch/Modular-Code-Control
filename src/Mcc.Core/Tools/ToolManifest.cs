namespace Mcc.Core.Tools;

/// <summary>A tool's <c>tool.yaml</c>: what the tool is, what it reads, what it returns, and what it may do.</summary>
public sealed record ToolManifest
{
    public string Id { get; init; } = "";

    /// <summary>Semantic version. Bump it on every change; the content hash catches edits that don't.</summary>
    public string Version { get; init; } = "";

    public ToolType? Type { get; init; }

    public string Description { get; init; } = "";

    public IReadOnlyList<ToolInput> Inputs { get; init; } = [];

    /// <summary>Hints for adaptive selection. Optional.</summary>
    public AppliesTo? AppliesTo { get; init; }

    public ToolOutputSpec? Output { get; init; }

    public ToolPermissions Permissions { get; init; } = new();

    public ToolBudget? Budget { get; init; }
}

public enum ToolType
{
    /// <summary>Inspects changes and reports findings.</summary>
    Reviewer,

    /// <summary>Pass/fail check that can block a merge.</summary>
    Gate,

    /// <summary>Proposes code changes.</summary>
    Fixer,

    /// <summary>Produces artifacts such as tests, docs, or plans.</summary>
    Generator,
}

public enum ToolInput
{
    Diff,
    Files,
    Ticket,
    RepoSummary,
}

public enum OutputKind
{
    Findings,
    Verdict,
    Patch,
    Artifact,
}

public sealed record AppliesTo
{
    public IReadOnlyList<string> Languages { get; init; } = [];

    /// <summary>Glob patterns, e.g. <c>**/migrations/**</c>.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    public IReadOnlyList<string> RiskTags { get; init; } = [];
}

public sealed record ToolOutputSpec
{
    /// <summary>Path to the JSON Schema file, relative to the tool directory. Required for findings and verdicts.</summary>
    public string? Schema { get; init; }

    public OutputKind? Kind { get; init; }
}

public sealed record ToolPermissions
{
    /// <summary>What the agent may read. Agents are always read-only; there is deliberately no <c>write</c> key.</summary>
    public IReadOnlyList<string> Read { get; init; } = ["repo"];

    /// <summary>Approved outputs the pipeline may perform with this tool's results.</summary>
    public IReadOnlyList<ApprovedOutput> Outputs { get; init; } = [];
}

public sealed record ToolBudget
{
    public int? MaxTurns { get; init; }

    public int? TimeoutSeconds { get; init; }
}

/// <summary>Identifies the exact tool snapshot a run used. Every tool run and finding carries one.</summary>
public sealed record ToolVersionRef(string ToolId, string Version, string ContentHash)
{
    public override string ToString() => $"{ToolId}@{Version} ({ContentHash[..Math.Min(12, ContentHash.Length)]})";
}
