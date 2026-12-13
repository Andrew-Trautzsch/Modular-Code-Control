using System.Text.Json.Serialization;
using Mcc.Core.Findings;
using Mcc.Core.Pipelines;
using Mcc.Core.Tools;

namespace Mcc.Core.Telemetry;

/// <summary>
/// Base for every telemetry event. Events are written as one JSON object per line, with a <c>type</c> field
/// naming the event (e.g. <c>"run.started"</c>). Every event carries enough context to be attributed on its own.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(RunStarted), "run.started")]
[JsonDerivedType(typeof(ToolSnapshot), "tool.snapshot")]
[JsonDerivedType(typeof(ToolSkipped), "tool.skipped")]
[JsonDerivedType(typeof(ToolCompleted), "tool.completed")]
[JsonDerivedType(typeof(FindingCreated), "finding.created")]
[JsonDerivedType(typeof(OutputExecuted), "output.executed")]
[JsonDerivedType(typeof(RunChanges), "run.changes")]
[JsonDerivedType(typeof(RunCompleted), "run.completed")]
public abstract record TelemetryEvent
{
    public Guid EventId { get; init; } = Guid.CreateVersion7();

    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>The instance's name for now; becomes a dashboard ID once instances are stored there.</summary>
    public required string InstanceId { get; init; }

    public required Guid RunId { get; init; }

    public required RunMode Mode { get; init; }

    /// <summary>Repository, e.g. <c>org/name</c>, when known.</summary>
    public string? Repo { get; init; }

    public string? CommitSha { get; init; }

    public string MccVersion { get; init; } = MccInfo.Version;
}

public sealed record RunStarted : TelemetryEvent
{
    /// <summary>What started the run, e.g. <c>manual</c> or <c>pull_request.opened</c>.</summary>
    public required string Trigger { get; init; }

    public string? Actor { get; init; }

    public required string Adapter { get; init; }

    public string? Model { get; init; }

    /// <summary>What the change was compared against, e.g. <c>main</c> or <c>HEAD</c>.</summary>
    public string? DiffBase { get; init; }

    /// <summary>Exact tool snapshots this run will use.</summary>
    public required IReadOnlyList<ToolVersionRef> ResolvedTools { get; init; }

    /// <summary>Content hash of the instance config the run used (<c>InstanceConfigHash</c>), when known.</summary>
    public string? InstanceHash { get; init; }

    /// <summary>The pull request the run reviewed (its number in <see cref="TelemetryEvent.Repo"/>), when it ran for one.</summary>
    public int? PullRequest { get; init; }

    /// <summary>The task the run was given, when it had one (capped and redacted).</summary>
    public string? Task { get; init; }
}

/// <summary>
/// The full content of a tool snapshot, emitted the first time a content hash is seen. Lets the dashboard
/// database rebuild every tool version that ever ran, even though tools are stored as files for now.
/// </summary>
public sealed record ToolSnapshot : TelemetryEvent
{
    public required ToolVersionRef Tool { get; init; }

    /// <summary>The raw <c>tool.yaml</c> text.</summary>
    public required string Manifest { get; init; }

    /// <summary>The raw <c>SKILL.md</c> text.</summary>
    public required string Instructions { get; init; }

    public string? OutputSchema { get; init; }
}

public enum SkipReason
{
    /// <summary>The tool's <c>when</c> condition didn't match the change.</summary>
    Condition,

    /// <summary>Adaptive selection decided not to run it.</summary>
    Adaptive,

    /// <summary>The instance's cost budget was used up.</summary>
    Budget,

    /// <summary>The tool needs an input this run doesn't have: a task, a code change, or GitHub data.</summary>
    MissingInput,

    /// <summary>A tool in an earlier step of the car failed, or the car this one continues or pipes from did.</summary>
    EarlierStepFailed,

    /// <summary>The tool continues or pipes from the step before it, but nothing ran there.</summary>
    NoEarlierResult,
}

public sealed record ToolSkipped : TelemetryEvent
{
    public required ToolVersionRef Tool { get; init; }

    /// <summary>The car's name. Called "stage" in telemetry and the database since format v1 (ADR-0008).</summary>
    public required string Stage { get; init; }

    /// <summary>The step within the car, counting from 1. Absent in format v1 events.</summary>
    public int? Step { get; init; }

    public required SkipReason Reason { get; init; }

    public string? Detail { get; init; }
}

public sealed record ToolCompleted : TelemetryEvent
{
    public required Guid ToolRunId { get; init; }

    public required ToolVersionRef Tool { get; init; }

    /// <summary>The car's name. Called "stage" in telemetry and the database since format v1 (ADR-0008).</summary>
    public required string Stage { get; init; }

    /// <summary>The step within the car, counting from 1. The fields from here to <see cref="DeniedTools"/> are absent in format v1 events.</summary>
    public int? Step { get; init; }

    /// <summary>How the tool got work from the step before it.</summary>
    public Relation? Relation { get; init; }

    /// <summary>The agent session the tool run used, which can be opened again (<c>claude --resume &lt;id&gt;</c>).</summary>
    public string? SessionId { get; init; }

    public IReadOnlyList<ToolAbility>? Abilities { get; init; }

    public OutputFormat? OutputFormat { get; init; }

    /// <summary>The tool's final answer: text, or JSON for structured formats (capped and redacted).</summary>
    public string? Output { get; init; }

    /// <summary>Tools the agent tried to use but wasn't allowed to: a hint that the tool needs another ability.</summary>
    public IReadOnlyList<string>? DeniedTools { get; init; }

    /// <summary>
    /// Files changed during the tool's step, for tools that can change files (abilities edit or run) in a git repository.
    /// When several such tools ran in one step, they share the step's changes (<see cref="ChangesShared"/>).
    /// </summary>
    public IReadOnlyList<FileChange>? ChangedFiles { get; init; }

    /// <summary>True when <see cref="ChangedFiles"/> are the combined changes of several tools that ran at once.</summary>
    public bool? ChangesShared { get; init; }

    public required long DurationMs { get; init; }

    public required ToolExitStatus ExitStatus { get; init; }

    /// <summary>Model the adapter actually used, if it reports one.</summary>
    public string? Model { get; init; }

    public Usage? Usage { get; init; }

    /// <summary>False means the output failed validation: the run counts as <c>invalid_output</c> and nothing was posted.</summary>
    public required bool ValidOutput { get; init; }

    /// <summary>Why the output was invalid, for the invalid-output-rate analytics.</summary>
    public IReadOnlyList<string> ValidationErrors { get; init; } = [];

    public int FindingCount { get; init; }

    /// <summary>A gate's pass/fail result. Null for other tool types or invalid output.</summary>
    public Verdict? Verdict { get; init; }

    public bool IsShadow { get; init; }
}

public sealed record FindingCreated : TelemetryEvent
{
    public required Finding Finding { get; init; }
}

/// <summary>An approved output the pipeline performed. The target ↔ finding mapping is what outcome tracking follows.</summary>
public sealed record OutputExecuted : TelemetryEvent
{
    public required ApprovedOutput OutputType { get; init; }

    /// <summary>What was written, e.g. the PR comment ID.</summary>
    public required string Target { get; init; }

    public required IReadOnlyList<Guid> FindingIds { get; init; }
}

public enum RunStatus
{
    /// <summary>Every tool ran and returned valid output.</summary>
    Succeeded,

    /// <summary>At least one tool timed out, errored, or returned invalid output (and what depended on it was skipped), or an output wasn't published.</summary>
    Partial,

    /// <summary>The run couldn't complete (bad config, missing tool, crash).</summary>
    Failed,
}

/// <summary>
/// What a run changed in its workspace, from the snapshot before its first step to the one after its last writing step
/// (ADR-0008 §6). Sent before <c>run.completed</c>, only by runs that had a tool able to change files.
/// </summary>
public sealed record RunChanges : TelemetryEvent
{
    /// <summary>Where the run worked: in place (the changes are in the run's folder) or isolated (kept aside as a diff).</summary>
    public required WorkspaceMode Workspace { get; init; }

    public required IReadOnlyList<FileChange> Files { get; init; }

    /// <summary>The changes as a unified diff with 3 lines of context (capped and redacted).</summary>
    public required string Diff { get; init; }

    public bool DiffTruncated { get; init; }
}

public sealed record RunCompleted : TelemetryEvent
{
    public required RunStatus Status { get; init; }

    public required long DurationMs { get; init; }

    public Usage? Usage { get; init; }

    public string? Error { get; init; }
}
