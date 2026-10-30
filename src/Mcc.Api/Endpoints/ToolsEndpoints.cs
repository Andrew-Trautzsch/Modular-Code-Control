using Mcc.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Endpoints;

public sealed record ToolVersionSummary(
    Guid Id, string Version, string ContentHash, ToolVersionStatus Status, ToolVersionSource Source, bool HasContent,
    DateTimeOffset FirstSeenAt);

public sealed record ToolSummary(string Id, DateTimeOffset FirstSeenAt, IReadOnlyList<ToolVersionSummary> Versions);

public static class ToolsEndpoints
{
    public static void MapToolsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/tools", ListAsync).WithSummary("List tools and every version seen in telemetry");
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
}
