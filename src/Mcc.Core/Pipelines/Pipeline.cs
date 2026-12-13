using Mcc.Core.Instances;

namespace Mcc.Core.Pipelines;

/// <summary>
/// A pipeline (format v2, ADR-0008): a train of <see cref="Cars"/> that run in order. Each car is a list of steps; a
/// step is one tool, or several at once. Stored as <c>.mcc/instances/&lt;name&gt;.yaml</c> (the database and API
/// still call pipelines "instances"). Read with <see cref="PipelineParser"/>, which also fills in every default, so
/// the relations here are always explicit.
/// </summary>
public sealed record Pipeline
{
    /// <summary>The track a pipeline uses when it doesn't name one: MCC's safe-behavior instructions.</summary>
    public static readonly ToolReference DefaultTrack = new("mcc-default-track", "^1");

    public required string Name { get; init; }

    public string? Description { get; init; }

    public IReadOnlyList<RunMode> Modes { get; init; } = [RunMode.Local];

    public InstanceTriggers? Triggers { get; init; }

    /// <summary>The agent runtime, e.g. <c>claude-code</c>.</summary>
    public string Adapter { get; init; } = "claude-code";

    /// <summary>The model for tools that don't name one (and that the pipeline doesn't override). Null: the account's default.</summary>
    public string? Model { get; init; }

    public SelectionMode Selection { get; init; } = SelectionMode.All;

    /// <summary>What a run starts from.</summary>
    public PipelineInput Input { get; init; } = new(InputNeed.Optional, InputNeed.Optional);

    /// <summary>The pipeline's universal tool, whose instructions go into every agent. Null: none (<c>track: none</c>).</summary>
    public ToolReference? Track { get; init; } = DefaultTrack;

    public WorkspaceMode Workspace { get; init; } = WorkspaceMode.InPlace;

    public required IReadOnlyList<Car> Cars { get; init; }

    /// <summary>What MCC may post in repo runs; a tool's output format decides which apply to it.</summary>
    public IReadOnlyList<ApprovedOutput> Outputs { get; init; } = [];

    public InstanceBudget? Budget { get; init; }

    /// <summary>Every tool entry in the pipeline, in run order.</summary>
    public IEnumerable<StepTool> AllTools => Cars.SelectMany(c => c.Steps).SelectMany(s => s.Tools);

    /// <summary>The tracks in use: the pipeline's, then each car's, without repeats.</summary>
    public IEnumerable<ToolReference> Tracks =>
        new[] { Track }.Concat(Cars.Select(c => c.Track)).OfType<ToolReference>().Distinct();

    /// <summary>Every tool the pipeline needs, tracks included, without repeats: what a run resolves before it starts.</summary>
    public IEnumerable<ToolReference> AllReferences => AllTools.Select(t => t.Tool).Concat(Tracks).Distinct();
}

/// <summary>Whether a run needs, may have, or ignores the task description and the code change.</summary>
public sealed record PipelineInput(InputNeed Task, InputNeed Change);

public enum InputNeed
{
    Optional,
    Required,

    /// <summary>The pipeline doesn't use it: a run never gets one, even if there are uncommitted changes.</summary>
    None,
}

/// <summary>One task in the pipeline: steps that run in order, each starting when every tool of the step before has finished.</summary>
/// <param name="After">How the car's first step gets work from the previous car's last step.</param>
/// <param name="Track">This car's universal tool, added on top of the pipeline's. Null: none.</param>
public sealed record Car(string Name, Relation After, ToolReference? Track, IReadOnlyList<Step> Steps);

/// <summary>One position in a car: one tool, or several that run at the same time.</summary>
public sealed record Step(IReadOnlyList<StepTool> Tools)
{
    public bool IsParallel => Tools.Count > 1;
}

/// <summary>A tool in a step.</summary>
/// <param name="After">How this tool gets work from the step before it (for a car's first step, the car's relation).</param>
/// <param name="Model">The pipeline's model for this tool, overriding the tool's own. Never set when continuing a session.</param>
/// <param name="When">Run only if the change touches these paths.</param>
public sealed record StepTool(ToolReference Tool, Relation After, string? Model = null, ToolCondition? When = null);

/// <summary>How a tool gets work from the step before it.</summary>
public enum Relation
{
    /// <summary>A fresh agent; nothing is passed on.</summary>
    Independent,

    /// <summary>Resume the previous tool's agent session (same conversation, same model).</summary>
    Continue,

    /// <summary>A fresh agent whose input includes the previous step's output.</summary>
    Pipe,
}

/// <summary>Where agents work: in place in the run's folder, or in a temporary isolated copy.</summary>
public enum WorkspaceMode
{
    InPlace,
    Isolated,
}

/// <summary>A tool by id and version range, written <c>id@range</c> (or just <c>id</c> for any version).</summary>
public sealed record ToolReference(string Id, string Version)
{
    public static bool TryParse(string? text, out ToolReference? reference)
    {
        reference = null;
        var value = text?.Trim() ?? "";
        var at = value.IndexOf('@', StringComparison.Ordinal);
        var (id, version) = at < 0 ? (value, "*") : (value[..at], value[(at + 1)..]);
        if (!Identifiers.IsToolId(id) || !Identifiers.IsVersionRange(version))
        {
            return false;
        }

        reference = new ToolReference(id, version);
        return true;
    }

    public override string ToString() => Version == "*" ? Id : $"{Id}@{Version}";
}
