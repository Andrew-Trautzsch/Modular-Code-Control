namespace Mcc.Core.Tools;

/// <summary>
/// A tool's <c>tool.yaml</c> (format v2, ADR-0008): what the tool is, what it can do, what MCC hands it, and what it
/// returns. Tools have no type: any agent task is a tool.
/// </summary>
public sealed record ToolManifest
{
    public string Id { get; init; } = "";

    /// <summary>Semantic version. Bump it on every change; the content hash catches edits that don't.</summary>
    public string Version { get; init; } = "";

    public string Description { get; init; } = "";

    /// <summary>The model the tool prefers, e.g. <c>haiku</c> or <c>opus</c>. A pipeline can override it per tool.</summary>
    public string? Model { get; init; }

    /// <summary>What the agent can do: which of Claude Code's tools it gets. Read-only unless the tool asks for more.</summary>
    public IReadOnlyList<ToolAbility> Abilities { get; init; } = [ToolAbility.Read];

    /// <summary>
    /// With <see cref="ToolAbility.Run"/>: the only commands the agent may run, each by how it starts (<c>git log</c> also
    /// allows <c>git log -p src/a.js</c>). Null: any command.
    /// </summary>
    public IReadOnlyList<string>? Commands { get; init; }

    /// <summary>
    /// What MCC prepares before the agent starts (see <see cref="ToolInputs"/>): the run's task, the code change, the
    /// changed files, GitHub data MCC fetches. Output piped from an earlier tool comes on top of these.
    /// </summary>
    public IReadOnlyList<string> Inputs { get; init; } = [];

    /// <summary>Hints for adaptive selection. Optional.</summary>
    public AppliesTo? AppliesTo { get; init; }

    public ToolOutputSpec Output { get; init; } = new();

    public ToolBudget? Budget { get; init; }
}

/// <summary>What an agent may do. Each maps to Claude Code tools (ADR-0008 §1); the pipeline's track adds instructions on top.</summary>
public enum ToolAbility
{
    /// <summary>Read, search, and list files (Read, Grep, Glob).</summary>
    Read,

    /// <summary>Change files (Edit, Write, NotebookEdit). Implies <see cref="Read"/>.</summary>
    Edit,

    /// <summary>Run shell commands (Bash): any, or only the ones in <see cref="ToolManifest.Commands"/>.</summary>
    Run,

    /// <summary>Fetch web pages and search the web (WebFetch, WebSearch).</summary>
    Web,
}

/// <summary>The inputs a tool can ask for.</summary>
public static class ToolInputs
{
    /// <summary>The run's task description.</summary>
    public const string Task = "task";

    /// <summary>The code change under review: the diff against the run's base.</summary>
    public const string Change = "change";

    /// <summary>The list of changed files.</summary>
    public const string Files = "files";

    /// <summary>GitHub data is fetched by MCC with its own credentials and passed in; agents never hold a GitHub token.</summary>
    public const string GitHubPrefix = "github:";

    public static readonly IReadOnlySet<string> GitHubData = new HashSet<string>(StringComparer.Ordinal)
    {
        "pr", "comments", "reviews", "issues", "checks",
    };

    public static readonly IReadOnlySet<string> Plain = new HashSet<string>(StringComparer.Ordinal) { Task, Change, Files };

    public static bool IsKnown(string input) =>
        Plain.Contains(input) || (input.StartsWith(GitHubPrefix, StringComparison.Ordinal) && GitHubData.Contains(input[GitHubPrefix.Length..]));

    public static string Describe() => $"{string.Join(", ", Plain)}, or github:{string.Join("|", GitHubData)}";
}

/// <summary>What a tool's agent returns.</summary>
public enum OutputFormat
{
    /// <summary>Free text: the agent's final answer.</summary>
    Text,

    /// <summary>JSON validated against the tool's schema.</summary>
    Json,

    /// <summary>MCC's finding contract: can become PR comments, and is measured per tool version.</summary>
    Findings,

    /// <summary>Pass or fail, with a reason and optional findings: can become a commit status.</summary>
    Verdict,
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
    public OutputFormat Format { get; init; } = OutputFormat.Text;

    /// <summary>Path to a JSON Schema file, relative to the tool directory. Required for json, findings, and verdict.</summary>
    public string? Schema { get; init; }

    /// <summary>Whether the answer is structured (and needs a schema): everything but free text.</summary>
    public bool IsStructured => Format != OutputFormat.Text;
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
