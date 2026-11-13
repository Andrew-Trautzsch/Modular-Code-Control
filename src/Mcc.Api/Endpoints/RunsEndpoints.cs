using System.Linq.Expressions;
using Mcc.Api.Data;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Endpoints;

/// <param name="PullRequest">The pull request number in <paramref name="Repo"/> the run reviewed, if any.</param>
public sealed record RunSummary(
    Guid Id, Guid InstanceId, string Instance, string? Repo, int? PullRequest, RunMode Mode, string Trigger, RunStatus? Status,
    string Adapter, string? Model, string? CommitSha, string? DiffBase, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt,
    long? DurationMs, decimal? CostUsd, int ToolRuns, int Findings)
{
    /// <summary>The database query shape, shared by every endpoint that lists runs.</summary>
    internal static readonly Expression<Func<RunRecord, RunSummary>> FromRecord = r => new RunSummary(
        r.Id, r.InstanceId, r.Instance!.Name, r.Repo, r.PullRequest, r.Mode, r.Trigger, r.Status, r.Adapter, r.Model, r.CommitSha,
        r.DiffBase, r.StartedAt, r.CompletedAt, r.DurationMs, r.CostUsd, r.ToolRuns.Count, r.Findings.Count);

    internal static readonly Func<RunRecord, RunSummary> From = FromRecord.Compile();
}

public sealed record ToolRunDetail(
    Guid Id, string ToolId, string Version, string ContentHash, string Stage, ToolExitStatus ExitStatus, bool ValidOutput,
    IReadOnlyList<string> ValidationErrors, int FindingCount, Verdict? Verdict, string? Model, long DurationMs,
    long? InputTokens, long? OutputTokens, decimal? CostUsd, bool IsShadow);

public sealed record SkipDetail(string ToolId, string Version, string Stage, SkipReason Reason, string? Detail);

public sealed record FindingDetail(
    Guid Id, Guid ToolRunId, string ToolId, string ToolVersion, string File, int LineStart, int LineEnd, Severity Severity,
    string Category, double Confidence, string Title, string Message, string? SuggestedFix, string Fingerprint,
    bool InDiff, bool IsShadow, string? CommitSha);

public sealed record OutputDetail(Guid Id, ApprovedOutput OutputType, string Target, IReadOnlyList<Guid> FindingIds, DateTimeOffset ExecutedAt);

/// <param name="InstanceHash">Content hash of the instance config the run used, when the runner reported it.</param>
/// <param name="ConfigVersion">The instance's saved config version with that hash, if there is one.</param>
public sealed record RunDetail(
    RunSummary Run, string? Actor, string MccVersion, long? InputTokens, long? OutputTokens, string? Error,
    string? InstanceHash, int? ConfigVersion,
    IReadOnlyList<ToolRunDetail> ToolRuns, IReadOnlyList<SkipDetail> Skipped, IReadOnlyList<FindingDetail> Findings,
    IReadOnlyList<OutputDetail> Outputs);

public static class RunsEndpoints
{
    public const int MaxPageSize = 200;

    public static void MapRunsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/runs", ListAsync).WithSummary("List runs, newest first").Returns<List<RunSummary>>();
        api.MapGet("/runs/{id:guid}", GetAsync).WithSummary("One run with its tool runs, skipped tools, findings, and outputs")
            .Returns<RunDetail>().Produces(StatusCodes.Status404NotFound);
    }

    /// <param name="before">Only runs that started before this time, for paging (pass the last run's started_at).</param>
    private static async Task<IResult> ListAsync(
        MccDbContext db, string? instance, string? repo, int? limit, DateTimeOffset? before,
        [Microsoft.AspNetCore.Mvc.FromQuery(Name = "instance_id")] Guid? instanceId, CancellationToken ct)
    {
        var query = db.Runs.AsNoTracking();
        if (instanceId is { } id)
        {
            query = query.Where(r => r.InstanceId == id);
        }

        if (!string.IsNullOrWhiteSpace(instance))
        {
            query = query.Where(r => r.Instance!.Name == instance);
        }

        if (!string.IsNullOrWhiteSpace(repo))
        {
            query = query.Where(r => r.Repo == repo);
        }

        if (before is { } cutoff)
        {
            query = query.Where(r => r.StartedAt < cutoff);
        }

        var runs = await query
            .OrderByDescending(r => r.StartedAt)
            .Take(Math.Clamp(limit ?? 50, 1, MaxPageSize))
            .Select(RunSummary.FromRecord)
            .ToListAsync(ct);

        return Results.Ok(runs);
    }

    private static async Task<IResult> GetAsync(MccDbContext db, Guid id, CancellationToken ct)
    {
        var run = await db.Runs.AsNoTracking()
            .Include(r => r.Instance)
            .Include(r => r.ToolRuns).ThenInclude(t => t.ToolVersion)
            .Include(r => r.Skips).ThenInclude(s => s.ToolVersion)
            .Include(r => r.Findings).ThenInclude(f => f.ToolVersion)
            .Include(r => r.Outputs)
            .AsSplitQuery()
            .SingleOrDefaultAsync(r => r.Id == id, ct);

        if (run is null)
        {
            return Results.NotFound();
        }

        var summary = RunSummary.From(run);
        var configVersion = run.InstanceHash is null
            ? null
            : await db.InstanceVersions.Where(v => v.InstanceId == run.InstanceId && v.ContentHash == run.InstanceHash)
                .MaxAsync(v => (int?)v.Number, ct);

        return Results.Ok(new RunDetail(
            summary, run.Actor, run.MccVersion, run.InputTokens, run.OutputTokens, run.Error, run.InstanceHash, configVersion,
            [.. run.ToolRuns.OrderBy(t => t.CompletedAt).Select(t => new ToolRunDetail(
                t.Id, t.ToolVersion!.ToolId, t.ToolVersion.Version, t.ToolVersion.ContentHash, t.Stage, t.ExitStatus,
                t.ValidOutput, t.ValidationErrors, t.FindingCount, t.Verdict, t.Model, t.DurationMs, t.InputTokens,
                t.OutputTokens, t.CostUsd, t.IsShadow))],
            [.. run.Skips.OrderBy(s => s.SkippedAt).Select(s => new SkipDetail(s.ToolVersion!.ToolId, s.ToolVersion.Version, s.Stage, s.Reason, s.Detail))],
            [.. run.Findings.OrderBy(f => f.File).ThenBy(f => f.LineStart).Select(f => new FindingDetail(
                f.Id, f.ToolRunId, f.ToolVersion!.ToolId, f.ToolVersion.Version, f.File, f.LineStart, f.LineEnd, f.Severity,
                f.Category, f.Confidence, f.Title, f.Message, f.SuggestedFix, f.Fingerprint, f.InDiff, f.IsShadow, f.CommitSha))],
            [.. run.Outputs.OrderBy(o => o.ExecutedAt).Select(o => new OutputDetail(o.Id, o.OutputType, o.Target, o.FindingIds, o.ExecutedAt))]));
    }
}
