using System.Text.Json;
using Mcc.Api.Data;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Mcc.Api.Ingestion;

/// <param name="Index">Position of the event in the submitted batch.</param>
public sealed record RejectedEvent(int Index, Guid? EventId, string Error);

public sealed record IngestResult(int Accepted, int Duplicates, IReadOnlyList<RejectedEvent> Rejected);

/// <summary>A problem with one event that the sender can fix (e.g. by sending another event first).</summary>
public sealed class IngestException(string message) : Exception(message);

/// <summary>
/// Stores telemetry events and projects them into the run, tool, and finding tables.
/// <list type="bullet">
/// <item>Each event is stored and projected in its own transaction, so one bad event doesn't block the rest.</item>
/// <item>Idempotent: an event whose ID is already stored is counted as a duplicate and skipped, so batches can be
/// resent safely (e.g. after a network error, or when importing the same CI artifact twice).</item>
/// <item>Within a batch, each run's events are processed in dependency order (run.started first, run.completed
/// last). Across batches, a run's events must arrive after its run.started; otherwise they are rejected with a
/// message saying what to send first, and can be resent.</item>
/// </list>
/// </summary>
public sealed class EventIngestor(MccDbContext db, TimeProvider time)
{
    public const int MaxBatchSize = 5000;

    private static readonly Dictionary<Type, int> ProcessingOrder = new()
    {
        [typeof(RunStarted)] = 0,
        [typeof(ToolSnapshot)] = 1,
        [typeof(ToolSkipped)] = 2,
        [typeof(ToolCompleted)] = 3,
        [typeof(FindingCreated)] = 4,
        [typeof(OutputExecuted)] = 5,
        [typeof(RunChanges)] = 6,
        [typeof(RunCompleted)] = 7,
    };

    public async Task<IngestResult> IngestAsync(IReadOnlyList<JsonElement> batch, CancellationToken cancellationToken)
    {
        var rejected = new List<RejectedEvent>();
        var parsed = new List<(int Index, TelemetryEvent Event, string Raw)>();

        for (var i = 0; i < batch.Count; i++)
        {
            try
            {
                var evt = batch[i].Deserialize<TelemetryEvent>(MccJson.Options);
                if (evt is null)
                {
                    rejected.Add(new RejectedEvent(i, null, "event is null"));
                }
                else
                {
                    parsed.Add((i, evt, batch[i].GetRawText()));
                }
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                rejected.Add(new RejectedEvent(i, TryGetEventId(batch[i]), $"invalid event: {ex.Message}"));
            }
        }

        // Runs in the order they started; within a run, dependencies first.
        var runStart = parsed.GroupBy(p => p.Event.RunId).ToDictionary(g => g.Key, g => g.Min(p => p.Event.Timestamp));
        var ordered = parsed
            .OrderBy(p => runStart[p.Event.RunId])
            .ThenBy(p => p.Event.RunId)
            .ThenBy(p => ProcessingOrder.GetValueOrDefault(p.Event.GetType(), int.MaxValue))
            .ThenBy(p => p.Event.Timestamp);

        var accepted = 0;
        var duplicates = 0;
        foreach (var (index, evt, raw) in ordered)
        {
            switch (await StoreAsync(evt, raw, cancellationToken))
            {
                case null:
                    accepted++;
                    break;
                case "duplicate":
                    duplicates++;
                    break;
                case var error:
                    rejected.Add(new RejectedEvent(index, evt.EventId, error));
                    break;
            }
        }

        return new IngestResult(accepted, duplicates, [.. rejected.OrderBy(r => r.Index)]);
    }

    /// <returns>Null when stored, <c>"duplicate"</c> when already stored, otherwise the error.</returns>
    private async Task<string?> StoreAsync(TelemetryEvent evt, string raw, CancellationToken ct)
    {
        // A conflict means a concurrent request created a shared row (instance, tool) first; the retry finds it.
        var result = await TryStoreAsync(evt, raw, ct);
        return result == Conflict ? await TryStoreAsync(evt, raw, ct) : result;
    }

    private const string Conflict = "conflict with a concurrent request; send this event again";

    private async Task<string?> TryStoreAsync(TelemetryEvent evt, string raw, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        if (await db.Events.AnyAsync(e => e.EventId == evt.EventId, ct))
        {
            return "duplicate";
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await ProjectAsync(evt, ct);
            db.Events.Add(new EventRecord
            {
                EventId = evt.EventId,
                Type = TypeName(evt),
                RunId = evt.RunId,
                InstanceId = evt.InstanceId,
                Timestamp = evt.Timestamp,
                ReceivedAt = time.GetUtcNow(),
                Payload = raw,
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return null;
        }
        catch (IngestException ex)
        {
            await transaction.RollbackAsync(ct);
            return ex.Message;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Another request stored the same event (or a row it creates) at the same moment.
            await transaction.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return await db.Events.AnyAsync(e => e.EventId == evt.EventId, ct) ? "duplicate" : Conflict;
        }
    }

    private async Task ProjectAsync(TelemetryEvent evt, CancellationToken ct)
    {
        switch (evt)
        {
            case RunStarted e:
                if (await db.Runs.AnyAsync(r => r.Id == e.RunId, ct))
                {
                    throw new IngestException($"run {e.RunId} was already started by another event");
                }

                var instance = await EnsureInstanceAsync(e.InstanceId, e.Repo, e.Timestamp, ct);
                db.Runs.Add(new RunRecord
                {
                    Id = e.RunId,
                    Instance = instance,
                    Mode = e.Mode,
                    Trigger = e.Trigger,
                    Actor = e.Actor,
                    Repo = e.Repo,
                    CommitSha = e.CommitSha,
                    DiffBase = e.DiffBase,
                    InstanceHash = e.InstanceHash,
                    PullRequest = e.PullRequest,
                    Task = e.Task,
                    Adapter = e.Adapter,
                    Model = e.Model,
                    MccVersion = e.MccVersion,
                    StartedAt = e.Timestamp,
                });

                foreach (var tool in e.ResolvedTools)
                {
                    await EnsureToolVersionAsync(tool, e.Timestamp, ct);
                }

                break;

            case ToolSnapshot e:
                var version = await EnsureToolVersionAsync(e.Tool, e.Timestamp, ct);
                version.Manifest = e.Manifest;
                version.Instructions = e.Instructions;
                version.OutputSchema = e.OutputSchema;
                break;

            case ToolSkipped e:
                await RequireRunAsync(e.RunId, ct);
                db.ToolSkips.Add(new ToolSkipRecord
                {
                    Id = e.EventId,
                    RunId = e.RunId,
                    ToolVersion = await EnsureToolVersionAsync(e.Tool, e.Timestamp, ct),
                    Stage = e.Stage,
                    Step = e.Step,
                    Reason = e.Reason,
                    Detail = e.Detail,
                    SkippedAt = e.Timestamp,
                });
                break;

            case ToolCompleted e:
                await RequireRunAsync(e.RunId, ct);
                if (await db.ToolRuns.AnyAsync(t => t.Id == e.ToolRunId, ct))
                {
                    throw new IngestException($"tool run {e.ToolRunId} was already recorded by another event");
                }

                db.ToolRuns.Add(new ToolRunRecord
                {
                    Id = e.ToolRunId,
                    RunId = e.RunId,
                    ToolVersion = await EnsureToolVersionAsync(e.Tool, e.Timestamp, ct),
                    Stage = e.Stage,
                    Step = e.Step,
                    Relation = e.Relation,
                    SessionId = e.SessionId,
                    Abilities = e.Abilities is { } abilities ? [.. abilities.Select(a => JsonNamingPolicy.SnakeCaseLower.ConvertName(a.ToString()))] : null,
                    OutputFormat = e.OutputFormat,
                    Output = e.Output,
                    DeniedTools = e.DeniedTools is { } denied ? [.. denied] : null,
                    ChangedFilesJson = e.ChangedFiles is { } changed ? JsonSerializer.Serialize(changed, MccJson.Options) : null,
                    ChangesShared = e.ChangesShared,
                    IsShadow = e.IsShadow,
                    DurationMs = e.DurationMs,
                    ExitStatus = e.ExitStatus,
                    Model = e.Model,
                    ValidOutput = e.ValidOutput,
                    ValidationErrors = [.. e.ValidationErrors],
                    FindingCount = e.FindingCount,
                    Verdict = e.Verdict,
                    InputTokens = e.Usage?.InputTokens,
                    OutputTokens = e.Usage?.OutputTokens,
                    CostUsd = e.Usage?.CostUsd,
                    CompletedAt = e.Timestamp,
                });
                break;

            case FindingCreated e:
                var f = e.Finding;
                await RequireRunAsync(e.RunId, ct);
                if (!await db.ToolRuns.AnyAsync(t => t.Id == f.ToolRunId, ct))
                {
                    throw new IngestException($"tool run {f.ToolRunId} not found; send its tool.completed event first");
                }

                db.Findings.Add(new FindingRecord
                {
                    Id = f.FindingId,
                    RunId = e.RunId,
                    ToolRunId = f.ToolRunId,
                    ToolVersion = await EnsureToolVersionAsync(new ToolVersionRef(f.ToolId, f.ToolVersion, f.ToolContentHash), e.Timestamp, ct),
                    CommitSha = f.CommitSha,
                    File = f.File,
                    LineStart = f.LineStart,
                    LineEnd = f.LineEnd,
                    Severity = f.Severity,
                    Category = f.Category,
                    CategoryFamily = f.CategoryFamily,
                    Confidence = f.Confidence,
                    Title = f.Title,
                    Message = f.Message,
                    SuggestedFix = f.SuggestedFix,
                    Fingerprint = f.Fingerprint,
                    FingerprintVersion = f.FingerprintVersion,
                    InDiff = f.InDiff,
                    IsShadow = f.IsShadow,
                    CreatedAt = e.Timestamp,
                });
                break;

            case OutputExecuted e:
                await RequireRunAsync(e.RunId, ct);
                db.Outputs.Add(new OutputRecord
                {
                    Id = e.EventId,
                    RunId = e.RunId,
                    OutputType = e.OutputType,
                    Target = e.Target,
                    FindingIds = [.. e.FindingIds],
                    ExecutedAt = e.Timestamp,
                });
                break;

            case RunCompleted e:
                var run = await RequireRunAsync(e.RunId, ct);
                run.Status = e.Status;
                run.CompletedAt = e.Timestamp;
                run.DurationMs = e.DurationMs;
                run.InputTokens = e.Usage?.InputTokens;
                run.OutputTokens = e.Usage?.OutputTokens;
                run.CostUsd = e.Usage?.CostUsd;
                run.Error = e.Error;
                break;

            case RunChanges e:
                var changedRun = await RequireRunAsync(e.RunId, ct);
                changedRun.Workspace = e.Workspace;
                changedRun.ChangedFilesJson = JsonSerializer.Serialize(e.Files, MccJson.Options);
                changedRun.Diff = e.Diff;
                changedRun.DiffTruncated = e.DiffTruncated;
                break;

            default:
                throw new IngestException($"event type {evt.GetType().Name} is not supported");
        }
    }

    private async Task<RunRecord> RequireRunAsync(Guid runId, CancellationToken ct) =>
        await db.Runs.FindAsync([runId], ct)
        ?? throw new IngestException($"run {runId} not found; send its run.started event first");

    // Shared rows (instances, tools, tool versions) are created with INSERT ... ON CONFLICT DO NOTHING: when two
    // requests create the same row at once, PostgreSQL makes the second wait for the first and then skip, instead of
    // failing. The row is then loaded and tracked as usual.

    private async Task<InstanceRecord> EnsureInstanceAsync(string name, string? repo, DateTimeOffset seenAt, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO instances (id, name, repo, first_seen_at) VALUES ({Guid.CreateVersion7()}, {name}, {repo}, {seenAt}) ON CONFLICT (name, repo) DO NOTHING",
            ct);
        return await db.Instances.SingleAsync(i => i.Name == name && i.Repo == repo, ct);
    }

    /// <summary>
    /// Finds the version by (tool, content hash), creating it, and the tool, if needed. Created rows have no content
    /// until the version's tool.snapshot event arrives.
    /// </summary>
    private async Task<ToolVersionRecord> EnsureToolVersionAsync(ToolVersionRef tool, DateTimeOffset seenAt, CancellationToken ct)
    {
        var local = db.ToolVersions.Local.SingleOrDefault(v => v.ToolId == tool.ToolId && v.ContentHash == tool.ContentHash);
        if (local is not null)
        {
            return local;
        }

        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO tools (id, first_seen_at) VALUES ({tool.ToolId}, {seenAt}) ON CONFLICT (id) DO NOTHING", ct);

        var status = JsonNamingPolicy.SnakeCaseLower.ConvertName(nameof(ToolVersionStatus.Observed));
        var source = JsonNamingPolicy.SnakeCaseLower.ConvertName(nameof(ToolVersionSource.Imported));
        await db.Database.ExecuteSqlInterpolatedAsync(
            $@"INSERT INTO tool_versions (id, tool_id, version, content_hash, status, source, first_seen_at)
               VALUES ({Guid.CreateVersion7()}, {tool.ToolId}, {tool.Version}, {tool.ContentHash}, {status}, {source}, {seenAt})
               ON CONFLICT (tool_id, content_hash) DO NOTHING",
            ct);

        return await db.ToolVersions.SingleAsync(v => v.ToolId == tool.ToolId && v.ContentHash == tool.ContentHash, ct);
    }

    private static string TypeName(TelemetryEvent evt) => evt switch
    {
        RunStarted => "run.started",
        ToolSnapshot => "tool.snapshot",
        ToolSkipped => "tool.skipped",
        ToolCompleted => "tool.completed",
        FindingCreated => "finding.created",
        OutputExecuted => "output.executed",
        RunChanges => "run.changes",
        RunCompleted => "run.completed",
        _ => evt.GetType().Name,
    };

    private static Guid? TryGetEventId(JsonElement element) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty("event_id", out var id)
        && id.TryGetGuid(out var guid) ? guid : null;
}
