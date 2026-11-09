namespace Mcc.Core.Tools;

/// <summary>A loaded, validated tool: everything the runner needs to run it and attribute its results.</summary>
public sealed record ToolPackage
{
    public required ToolManifest Manifest { get; init; }

    /// <summary>The <c>tool.yaml</c> text (line endings normalized), recorded in <c>tool.snapshot</c> telemetry.</summary>
    public required string ManifestText { get; init; }

    public required SkillDocument Skill { get; init; }

    /// <summary>The full <c>SKILL.md</c> text (line endings normalized), recorded in <c>tool.snapshot</c> telemetry.</summary>
    public required string SkillText { get; init; }

    /// <summary>The output JSON Schema text, if the tool declares one.</summary>
    public string? OutputSchemaText { get; init; }

    /// <summary>Every file in the package, relative to its root, with forward slashes.</summary>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>The files themselves, as hashed. Lets a package be published or moved without its original folder.</summary>
    public IReadOnlyList<ToolFile> Contents { get; init; } = [];

    public required string ContentHash { get; init; }

    /// <summary>Where the tool was loaded from, e.g. its directory. For display and helper scripts only.</summary>
    public required string Location { get; init; }

    public string Id => Manifest.Id;

    public string Version => Manifest.Version;

    public ToolVersionRef Ref => new(Manifest.Id, Manifest.Version, ContentHash);
}
