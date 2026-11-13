using System.Text.Json.Serialization;
using Mcc.Core.Findings;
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

    /// <summary>The tool needs an input this run can't provide (e.g. a ticket).</summary>
    MissingInput,
}

public sealed record ToolSkipped : TelemetryEvent
{
    public required ToolVersionRef Tool { get; init; }

    public required string Stage { get; init; }

    public required SkipReason Reason { get; init; }

    public string? Detail { get; init; }
}

public sealed record ToolCompleted : TelemetryEvent
{
    public required Guid ToolRunId { get; init; }

    public required ToolVersionRef Tool { get; init; }

    public required string Stage { get; init; }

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

    /// <summary>At least one tool timed out, errored, or returned invalid output; the rest completed.</summary>
    Partial,

    /// <summary>The run couldn't complete (bad config, missing tool, crash).</summary>
    Failed,
}

public sealed record RunCompleted : TelemetryEvent
{
    public required RunStatus Status { get; init; }

    public required long DurationMs { get; init; }

    public Usage? Usage { get; init; }

    public string? Error { get; init; }
}
