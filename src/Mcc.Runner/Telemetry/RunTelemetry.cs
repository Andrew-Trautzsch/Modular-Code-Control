using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.Runner.Execution;
using Mcc.Runner.Outputs;
using Mcc.Runner.Workspace;

namespace Mcc.Runner.Telemetry;

/// <summary>
/// Emits one run's telemetry events, each stamped with the run's instance, ID, mode, repo, and commit, and redacted
/// (<see cref="TelemetryRedactor"/>).
/// </summary>
internal sealed class RunTelemetry(ITelemetrySink sink, string instanceId, Guid runId, RunMode mode)
{
    /// <summary>The most of a tool's output, or of the run's task, that telemetry keeps (ADR-0008 §8).</summary>
    public const int MaxTextChars = 100_000;

    public string? Repo { get; set; }

    public string? CommitSha { get; set; }

    public string? InstanceHash { get; set; }

    public int? PullRequest { get; set; }

    public string? Task { get; set; }

    /// <summary>Every event goes through here: secrets are removed before the event reaches any sink, file or API.</summary>
    private Task WriteAsync(TelemetryEvent telemetryEvent, CancellationToken ct) =>
        sink.WriteAsync(TelemetryRedactor.Redact(telemetryEvent), ct);

    public Task RunStartedAsync(string trigger, string? actor, string adapter, string? model, string? diffBase,
        IReadOnlyList<ToolVersionRef> tools, CancellationToken ct) =>
        WriteAsync(new RunStarted
        {
            InstanceId = instanceId, RunId = runId, Mode = mode, Repo = Repo, CommitSha = CommitSha,
            Trigger = trigger, Actor = actor, Adapter = adapter, Model = model, DiffBase = diffBase, ResolvedTools = tools,
            InstanceHash = InstanceHash, PullRequest = PullRequest, Task = Cap(Task),
        }, ct);

    /// <summary>Records the tool's full content, unless this exact content hash was recorded before.</summary>
    public async Task SnapshotIfNewAsync(ToolPackage tool, CancellationToken ct)
    {
        if (await sink.HasSnapshotAsync(tool.ContentHash, ct))
        {
            return;
        }

        await WriteAsync(new ToolSnapshot
        {
            InstanceId = instanceId, RunId = runId, Mode = mode, Repo = Repo, CommitSha = CommitSha,
            Tool = tool.Ref, Manifest = tool.ManifestText, Instructions = tool.SkillText, OutputSchema = tool.OutputSchemaText,
        }, ct);
    }

    public Task ToolSkippedAsync(SkippedTool skipped, CancellationToken ct) =>
        WriteAsync(new ToolSkipped
        {
            InstanceId = instanceId, RunId = runId, Mode = mode, Repo = Repo, CommitSha = CommitSha,
            Tool = skipped.Tool, Stage = skipped.Car, Step = skipped.Step, Reason = skipped.Reason, Detail = skipped.Detail,
        }, ct);

    public Task ToolCompletedAsync(ToolRunResult run, CancellationToken ct) =>
        WriteAsync(new ToolCompleted
        {
            InstanceId = instanceId, RunId = runId, Mode = mode, Repo = Repo, CommitSha = CommitSha,
            ToolRunId = run.ToolRunId, Tool = run.Tool, Stage = run.Car, Step = run.Step, Relation = run.Relation,
            SessionId = run.SessionId, Abilities = run.Abilities, OutputFormat = run.OutputFormat, Output = Cap(run.Output),
            DeniedTools = run.DeniedTools.Count > 0 ? run.DeniedTools : null, ChangedFiles = run.ChangedFiles,
            ChangesShared = run.ChangedFiles is null ? null : run.ChangesShared, DurationMs = run.DurationMs,
            ExitStatus = run.ExitStatus, Model = run.Model, Usage = run.Usage, ValidOutput = run.ValidOutput,
            ValidationErrors = run.Errors, FindingCount = run.FindingCount, Verdict = run.Verdict,
        }, ct);

    private static string? Cap(string? text) =>
        text is { Length: > MaxTextChars } ? text[..MaxTextChars] + "\n[cut off by MCC: longer than 100,000 characters]" : text;

    public Task FindingCreatedAsync(Finding finding, CancellationToken ct) =>
        WriteAsync(new FindingCreated
        {
            InstanceId = instanceId, RunId = runId, Mode = mode, Repo = Repo, CommitSha = CommitSha,
            Finding = finding,
        }, ct);

    public Task OutputExecutedAsync(ExecutedOutput output, CancellationToken ct) =>
        WriteAsync(new OutputExecuted
        {
            InstanceId = instanceId, RunId = runId, Mode = mode, Repo = Repo, CommitSha = CommitSha,
            OutputType = output.Type, Target = output.Target, FindingIds = output.FindingIds,
        }, ct);

    public Task RunChangesAsync(RunChangeSet changes, CancellationToken ct) =>
        WriteAsync(new RunChanges
        {
            InstanceId = instanceId, RunId = runId, Mode = mode, Repo = Repo, CommitSha = CommitSha,
            Workspace = changes.Workspace, Files = changes.Files, Diff = Cap(changes.Diff)!, DiffTruncated = changes.DiffTruncated,
        }, ct);

    public Task RunCompletedAsync(RunStatus status, long durationMs, Usage? usage, string? error, CancellationToken ct) =>
        WriteAsync(new RunCompleted
        {
            InstanceId = instanceId, RunId = runId, Mode = mode, Repo = Repo, CommitSha = CommitSha,
            Status = status, DurationMs = durationMs, Usage = usage, Error = error,
        }, ct);
}
