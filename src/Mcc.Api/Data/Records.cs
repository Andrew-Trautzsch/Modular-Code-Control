using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Telemetry;

namespace Mcc.Api.Data;

// Database rows for MCC's telemetry. Most are filled in from telemetry events (step 2), and IDs are the ones the
// runner generated, so a row can always be traced back to the event that created it. Table and column names are
// snake_case in the database (e.g. tool_runs.tool_version_id).

/// <summary>A configured pipeline, identified by its name and repository (null for local-only use).</summary>
public sealed class InstanceRecord
{
    public Guid Id { get; set; }

    public required string Name { get; set; }

    public string? Repo { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    public List<RunRecord> Runs { get; set; } = [];
}

/// <summary>A tool, across all its versions.</summary>
public sealed class ToolRecord
{
    /// <summary>The tool id, e.g. <c>security-review</c>.</summary>
    public required string Id { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    public List<ToolVersionRecord> Versions { get; set; } = [];
}

public enum ToolVersionStatus
{
    Candidate,
    Live,
    Retired,
}

public enum ToolVersionSource
{
    /// <summary>Recorded from telemetry (a tool that ran from files).</summary>
    Imported,

    /// <summary>Created in the dashboard by a person.</summary>
    Human,

    /// <summary>Drafted by the AI tool improver.</summary>
    Proposal,
}

/// <summary>
/// One exact tool snapshot, unique by (tool, content hash). A row can exist before its content is known: a run may
/// reference a version whose <c>tool.snapshot</c> event was recorded somewhere else, and the content is filled in
/// when the snapshot arrives.
/// </summary>
public sealed class ToolVersionRecord
{
    public Guid Id { get; set; }

    public required string ToolId { get; set; }

    public ToolRecord? Tool { get; set; }

    public required string Version { get; set; }

    public required string ContentHash { get; set; }

    public ToolVersionStatus Status { get; set; } = ToolVersionStatus.Live;

    public ToolVersionSource Source { get; set; } = ToolVersionSource.Imported;

    /// <summary>Raw <c>tool.yaml</c>. Null until the snapshot arrives.</summary>
    public string? Manifest { get; set; }

    /// <summary>Raw <c>SKILL.md</c>. Null until the snapshot arrives.</summary>
    public string? Instructions { get; set; }

    public string? OutputSchema { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }
}

public sealed class RunRecord
{
    /// <summary>The runner's run ID.</summary>
    public Guid Id { get; set; }

    public Guid InstanceId { get; set; }

    public InstanceRecord? Instance { get; set; }

    public RunMode Mode { get; set; }

    public required string Trigger { get; set; }

    public string? Actor { get; set; }

    public string? Repo { get; set; }

    public string? CommitSha { get; set; }

    public string? DiffBase { get; set; }

    public required string Adapter { get; set; }

    public string? Model { get; set; }

    public required string MccVersion { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    /// <summary>Null while the run is in progress (or its <c>run.completed</c> event hasn't arrived).</summary>
    public RunStatus? Status { get; set; }

    public long? DurationMs { get; set; }

    public long? InputTokens { get; set; }

    public long? OutputTokens { get; set; }

    public decimal? CostUsd { get; set; }

    public string? Error { get; set; }

    public List<ToolRunRecord> ToolRuns { get; set; } = [];

    public List<ToolSkipRecord> Skips { get; set; } = [];

    public List<FindingRecord> Findings { get; set; } = [];

    public List<OutputRecord> Outputs { get; set; } = [];
}

public sealed class ToolRunRecord
{
    /// <summary>The runner's tool run ID.</summary>
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    public RunRecord? Run { get; set; }

    public Guid ToolVersionId { get; set; }

    public ToolVersionRecord? ToolVersion { get; set; }

    public required string Stage { get; set; }

    public bool IsShadow { get; set; }

    public long DurationMs { get; set; }

    public ToolExitStatus ExitStatus { get; set; }

    public string? Model { get; set; }

    public bool ValidOutput { get; set; }

    public List<string> ValidationErrors { get; set; } = [];

    public int FindingCount { get; set; }

    public Verdict? Verdict { get; set; }

    public long? InputTokens { get; set; }

    public long? OutputTokens { get; set; }

    public decimal? CostUsd { get; set; }

    public DateTimeOffset CompletedAt { get; set; }
}

public sealed class ToolSkipRecord
{
    /// <summary>The <c>tool.skipped</c> event's ID.</summary>
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    public Guid ToolVersionId { get; set; }

    public ToolVersionRecord? ToolVersion { get; set; }

    public required string Stage { get; set; }

    public SkipReason Reason { get; set; }

    public string? Detail { get; set; }

    public DateTimeOffset SkippedAt { get; set; }
}

public sealed class FindingRecord
{
    /// <summary>The runner's finding ID.</summary>
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    public Guid ToolRunId { get; set; }

    public ToolRunRecord? ToolRun { get; set; }

    public Guid ToolVersionId { get; set; }

    public ToolVersionRecord? ToolVersion { get; set; }

    public string? CommitSha { get; set; }

    public required string File { get; set; }

    public int LineStart { get; set; }

    public int LineEnd { get; set; }

    public Severity Severity { get; set; }

    public required string Category { get; set; }

    public CategoryFamily CategoryFamily { get; set; }

    public double Confidence { get; set; }

    public required string Title { get; set; }

    public required string Message { get; set; }

    public string? SuggestedFix { get; set; }

    public required string Fingerprint { get; set; }

    public int FingerprintVersion { get; set; }

    public bool InDiff { get; set; }

    public bool IsShadow { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>An approved output the pipeline performed, e.g. a PR comment, and the findings it carried.</summary>
public sealed class OutputRecord
{
    /// <summary>The <c>output.executed</c> event's ID.</summary>
    public Guid Id { get; set; }

    public Guid RunId { get; set; }

    public ApprovedOutput OutputType { get; set; }

    /// <summary>What was written, e.g. the PR comment ID.</summary>
    public required string Target { get; set; }

    public List<Guid> FindingIds { get; set; } = [];

    public DateTimeOffset ExecutedAt { get; set; }
}

/// <summary>
/// Every telemetry event as received, before projection into the tables above. Makes ingestion idempotent (an event
/// is stored once by its ID) and lets the tables be rebuilt if the projection changes.
/// </summary>
public sealed class EventRecord
{
    public Guid EventId { get; set; }

    public required string Type { get; set; }

    public Guid RunId { get; set; }

    public required string InstanceId { get; set; }

    public DateTimeOffset Timestamp { get; set; }

    public DateTimeOffset ReceivedAt { get; set; }

    /// <summary>The event exactly as sent, as JSON.</summary>
    public required string Payload { get; set; }
}
