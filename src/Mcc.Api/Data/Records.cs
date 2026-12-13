using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Pipelines;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;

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

    public List<InstanceVersionRecord> Versions { get; set; } = [];
}

public enum InstanceVersionSource
{
    /// <summary>Imported from the repository's config file (<c>mcc instances publish</c>).</summary>
    Imported,

    /// <summary>Saved in the dashboard by a person.</summary>
    Human,
}

/// <summary>
/// One saved instance config. Versions are numbered per instance (1, 2, 3, ...); the highest is the current config.
/// The YAML is kept exactly as written (comments included), normalized to LF.
/// </summary>
public sealed class InstanceVersionRecord
{
    public Guid Id { get; set; }

    public Guid InstanceId { get; set; }

    public InstanceRecord? Instance { get; set; }

    public int Number { get; set; }

    public required string Yaml { get; set; }

    /// <summary><c>InstanceConfigHash</c> of <see cref="Yaml"/>; runs record the same hash.</summary>
    public required string ContentHash { get; set; }

    public InstanceVersionSource Source { get; set; }

    /// <summary>What changed, as written by whoever saved it.</summary>
    public string? Message { get; set; }

    /// <summary>The pull request that delivers this version to the instance's repository.</summary>
    public string? PullRequestUrl { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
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
    /// <summary>Seen in telemetry from a run, but never published (e.g. run from local tool files).</summary>
    Observed,

    /// <summary>A draft: saved from the editor, not used by runs unless pinned to its exact version.</summary>
    Candidate,

    /// <summary>What runs get when they ask for a version range. At most one per tool.</summary>
    Live,

    /// <summary>No longer offered: formerly live, or a discarded candidate. Still runnable when pinned to its exact version.</summary>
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

    public ToolVersionStatus Status { get; set; } = ToolVersionStatus.Observed;

    public ToolVersionSource Source { get; set; } = ToolVersionSource.Imported;

    /// <summary>
    /// Every file of the package as JSON (a list of <c>ToolFileDto</c>), so it can be served to <c>mcc</c> and hashes
    /// exactly as it did on disk. Null for versions only seen in telemetry.
    /// </summary>
    public string? FilesJson { get; set; }

    /// <summary>When the version was published to the database (by <c>mcc tools publish</c> or the editor).</summary>
    public DateTimeOffset? PublishedAt { get; set; }

    /// <summary>When the version last became live.</summary>
    public DateTimeOffset? PromotedAt { get; set; }

    /// <summary>The version an edit started from, for diffs. Null for versions not made in the editor.</summary>
    public Guid? BaseVersionId { get; set; }

    /// <summary>The pull request that delivers this version to the tools repository, opened when it was promoted.</summary>
    public string? PullRequestUrl { get; set; }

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

    /// <summary>Content hash of the instance config the run used, matching an <see cref="InstanceVersionRecord"/>'s when it was saved.</summary>
    public string? InstanceHash { get; set; }

    /// <summary>The pull request number the run reviewed, in <see cref="Repo"/>.</summary>
    public int? PullRequest { get; set; }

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

    /// <summary>The task the run was given (from <c>run.started</c>), when it had one.</summary>
    public string? Task { get; set; }

    /// <summary>Where it worked, from <c>run.changes</c>; null when the run recorded no changes.</summary>
    public WorkspaceMode? Workspace { get; set; }

    /// <summary>The files the run changed (JSON list of <see cref="FileChange"/>), from <c>run.changes</c>.</summary>
    public string? ChangedFilesJson { get; set; }

    /// <summary>The run's changes as a unified diff (capped and redacted by the runner).</summary>
    public string? Diff { get; set; }

    public bool DiffTruncated { get; set; }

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

    /// <summary>The car's name (still called stage in telemetry and here).</summary>
    public required string Stage { get; set; }

    /// <summary>The step within the car, counting from 1. The fields from here to <see cref="ChangesShared"/> are null for format v1 runs.</summary>
    public int? Step { get; set; }

    public Relation? Relation { get; set; }

    /// <summary>The agent session the tool run used (<c>claude --resume &lt;id&gt;</c>).</summary>
    public string? SessionId { get; set; }

    /// <summary>The tool's abilities, as snake_case names (read, edit, run, web).</summary>
    public List<string>? Abilities { get; set; }

    public OutputFormat? OutputFormat { get; set; }

    /// <summary>The tool's answer (capped and redacted by the runner).</summary>
    public string? Output { get; set; }

    public List<string>? DeniedTools { get; set; }

    /// <summary>Files changed during the tool's step (JSON list of <see cref="FileChange"/>), for tools that can change files.</summary>
    public string? ChangedFilesJson { get; set; }

    public bool? ChangesShared { get; set; }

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

    public int? Step { get; set; }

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

/// <summary>
/// One setting made in the dashboard (the Claude account, the GitHub sign-in, the GitHub OAuth app's client ID).
/// Secret values are encrypted with ASP.NET Core Data Protection before they're stored, and are never sent back by the
/// API: only <see cref="Hint"/> and <see cref="Label"/> are shown.
/// </summary>
public sealed class AppSettingRecord
{
    /// <summary>e.g. <c>claude.credential</c>, <c>github.token</c>, <c>github.client_id</c>.</summary>
    public required string Key { get; set; }

    /// <summary>The value; encrypted when <see cref="IsSecret"/>.</summary>
    public required string Value { get; set; }

    public bool IsSecret { get; set; }

    /// <summary>A recognizable, harmless part of a secret, e.g. <c>sk-ant-oat…4f2a</c>.</summary>
    public string? Hint { get; set; }

    /// <summary>A name for it, e.g. "Work account", or the GitHub login.</summary>
    public string? Label { get; set; }

    /// <summary>Anything else worth showing, as JSON (e.g. the GitHub account's name, avatar, and granted scopes).</summary>
    public string? Details { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>
/// A pipeline watching a GitHub repository's pull requests (milestone 6): the dashboard's API checks the repository
/// every minute or so, and a new pull request or a new push to one starts a run, as the pipeline's
/// <c>triggers.repo.pull_request</c> says.
/// </summary>
public sealed class WatchRecord
{
    public Guid Id { get; set; }

    public Guid InstanceId { get; set; }

    public InstanceRecord? Instance { get; set; }

    /// <summary>The watched repository, <c>owner/name</c>.</summary>
    public required string Repo { get; set; }

    /// <summary>Paused watches aren't checked. Resuming starts over from the pull requests open at that point.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Post results on the pull request (comments, statuses) with the GitHub sign-in. Off: results only in the dashboard.</summary>
    public bool PostResults { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>When GitHub was last asked. Null until the first check, which only notes the pull requests already open.</summary>
    public DateTimeOffset? CheckedAt { get; set; }

    /// <summary>GitHub's ETag for the last list of open pull requests: asking again with it costs nothing if nothing changed.</summary>
    public string? ETag { get; set; }

    /// <summary>Why the last check failed; cleared by the next one that works.</summary>
    public string? LastError { get; set; }

    public List<WatchedPullRequestRecord> PullRequests { get; set; } = [];
}

/// <summary>A pull request a watch has seen, with the state it was in at the last check.</summary>
public sealed class WatchedPullRequestRecord
{
    public Guid WatchId { get; set; }

    public int Number { get; set; }

    /// <summary>The commit at the tip of the pull request's branch.</summary>
    public required string HeadSha { get; set; }

    public bool Draft { get; set; }

    /// <summary>False once it's no longer open (closed or merged); it reopens if it shows up again.</summary>
    public bool Open { get; set; }

    public string Title { get; set; } = "";

    public string? Author { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }
}

/// <summary>What a watch did about something that happened to a pull request.</summary>
public enum WatchEventOutcome
{
    /// <summary>Noted before watches started runs (milestone 6 step 1); no run.</summary>
    Detected,

    /// <summary>A run was queued for it: see <see cref="WatchEventRecord.RunId"/>.</summary>
    Started,

    /// <summary>The pipeline's triggers don't include this kind of event.</summary>
    NotTriggered,

    /// <summary>The pull request is a draft; it's picked up when it's marked ready for review.</summary>
    Draft,

    /// <summary>A newer event on the same pull request replaced its run before the run started.</summary>
    Superseded,

    /// <summary>The watch had already started its daily limit of runs (<c>Watches:DailyRunLimit</c>).</summary>
    LimitReached,

    /// <summary>The run couldn't start, e.g. no Claude account is set or the pipeline changed; see the detail.</summary>
    NotStarted,
}

/// <summary>Something that happened to a watched pull request, and what the watch did about it.</summary>
public sealed class WatchEventRecord
{
    public Guid Id { get; set; }

    public Guid WatchId { get; set; }

    public int Number { get; set; }

    /// <summary>Named like GitHub's pull request events: <c>opened</c>, <c>synchronize</c>, <c>reopened</c>, <c>ready_for_review</c>.</summary>
    public required string Event { get; set; }

    public required string HeadSha { get; set; }

    public DateTimeOffset DetectedAt { get; set; }

    public WatchEventOutcome Outcome { get; set; }

    public string? Detail { get; set; }

    /// <summary>The run it started, if any.</summary>
    public Guid? RunId { get; set; }
}
