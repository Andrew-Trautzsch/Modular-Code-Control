using Mcc.Api.Data;
using Mcc.Core;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Endpoints;

public sealed record ToolVersionSummary(
    Guid Id, string Version, string ContentHash, ToolVersionStatus Status, ToolVersionSource Source, bool HasContent,
    DateTimeOffset FirstSeenAt);

public sealed record ToolSummary(string Id, DateTimeOffset FirstSeenAt, IReadOnlyList<ToolVersionSummary> Versions);

/// <summary>How much a tool version has been used.</summary>
public sealed record VersionUsage(int ToolRuns, int InvalidOutputs, int Findings, DateTimeOffset? LastUsedAt);

/// <summary>
/// A tool version's full content. Null content means its <c>tool.snapshot</c> hasn't arrived yet. Every file of a
/// published version (<see cref="HasPackage"/>) comes from <c>GET /api/tools/{toolId}/package?version=</c>.
/// </summary>
public sealed record ToolVersionDetail(
    Guid Id, string ToolId, string Version, string ContentHash, ToolVersionStatus Status, ToolVersionSource Source,
    DateTimeOffset FirstSeenAt, DateTimeOffset? PublishedAt, DateTimeOffset? PromotedAt, Guid? BaseVersionId, string? PullRequestUrl,
    bool HasPackage, string? Manifest, string? Instructions, string? OutputSchema, VersionUsage Usage);

public sealed record ToolDetail(string Id, DateTimeOffset FirstSeenAt, IReadOnlyList<ToolVersionDetail> Versions);

/// <summary>One run of a tool version, for "where was this version used".</summary>
public sealed record VersionRun(
    Guid RunId, Guid ToolRunId, string Instance, string? Repo, DateTimeOffset StartedAt, ToolExitStatus ExitStatus,
    bool ValidOutput, int FindingCount, string? Model);

public sealed record ToolVersionWithRuns(ToolVersionDetail Version, IReadOnlyList<VersionRun> RecentRuns);

public static class ToolsEndpoints
{
    public const int RecentRuns = 50;

    public static void MapToolsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/tools", ListAsync).WithSummary("List tools and every version seen in telemetry");
        api.MapGet("/tools/{toolId}", GetAsync).WithSummary("One tool with every version's content and usage, newest first");
        api.MapGet("/tools/{toolId}/versions/{versionId:guid}", GetVersionAsync).WithSummary("One tool version, its usage, and its recent runs");
    }

    private static async Task<IResult> ListAsync(MccDbContext db, CancellationToken ct)
    {
        var tools = await db.Tools.AsNoTracking()
            .OrderBy(t => t.Id)
            .Select(t => new ToolSummary(
                t.Id,
                t.FirstSeenAt,
                t.Versions
                    .OrderByDescending(v => v.FirstSeenAt)
                    .Select(v => new ToolVersionSummary(v.Id, v.Version, v.ContentHash, v.Status, v.Source, v.Manifest != null, v.FirstSeenAt))
                    .ToList()))
            .ToListAsync(ct);

        return Results.Ok(tools);
    }

    private static async Task<IResult> GetAsync(MccDbContext db, string toolId, CancellationToken ct)
    {
        var tool = await db.Tools.AsNoTracking().SingleOrDefaultAsync(t => t.Id == toolId, ct);
        if (tool is null)
        {
            return Results.NotFound();
        }

        var versions = await VersionDetails(db, db.ToolVersions.Where(v => v.ToolId == toolId), ct);
        return Results.Ok(new ToolDetail(tool.Id, tool.FirstSeenAt, versions));
    }

    private static async Task<IResult> GetVersionAsync(MccDbContext db, string toolId, Guid versionId, CancellationToken ct)
    {
        var version = (await VersionDetails(db, db.ToolVersions.Where(v => v.ToolId == toolId && v.Id == versionId), ct)).SingleOrDefault();
        if (version is null)
        {
            return Results.NotFound();
        }

        var runs = await db.ToolRuns.AsNoTracking()
            .Where(t => t.ToolVersionId == versionId)
            .OrderByDescending(t => t.Run!.StartedAt)
            .Take(RecentRuns)
            .Select(t => new VersionRun(
                t.RunId, t.Id, t.Run!.Instance!.Name, t.Run.Repo, t.Run.StartedAt, t.ExitStatus, t.ValidOutput, t.FindingCount, t.Model))
            .ToListAsync(ct);

        return Results.Ok(new ToolVersionWithRuns(version, runs));
    }

    private static async Task<List<ToolVersionDetail>> VersionDetails(MccDbContext db, IQueryable<ToolVersionRecord> versions, CancellationToken ct)
    {
        var rows = await versions.AsNoTracking()
            .OrderByDescending(v => v.FirstSeenAt)
            .Select(v => new
            {
                Version = v,
                ToolRuns = db.ToolRuns.Count(t => t.ToolVersionId == v.Id),
                Invalid = db.ToolRuns.Count(t => t.ToolVersionId == v.Id && !t.ValidOutput),
                Findings = db.Findings.Count(f => f.ToolVersionId == v.Id),
                LastUsed = db.ToolRuns.Where(t => t.ToolVersionId == v.Id).Max(t => (DateTimeOffset?)t.CompletedAt),
            })
            .ToListAsync(ct);

        return [.. rows.Select(r => new ToolVersionDetail(
            r.Version.Id, r.Version.ToolId, r.Version.Version, r.Version.ContentHash, r.Version.Status, r.Version.Source,
            r.Version.FirstSeenAt, r.Version.PublishedAt, r.Version.PromotedAt, r.Version.BaseVersionId, r.Version.PullRequestUrl,
            r.Version.FilesJson != null, r.Version.Manifest, r.Version.Instructions, r.Version.OutputSchema,
            new VersionUsage(r.ToolRuns, r.Invalid, r.Findings, r.LastUsed)))];
    }
}
