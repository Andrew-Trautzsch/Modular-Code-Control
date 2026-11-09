using Mcc.Api.Data;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Tools;
using Microsoft.EntityFrameworkCore;
using Semver;

namespace Mcc.Api.Endpoints;

/// <summary>Publishing tool packages to the database and serving them to <c>mcc</c>.</summary>
public static class ToolPackageEndpoints
{
    public static void MapToolPackageEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/tools/publish", PublishAsync)
            .WithSummary("Store a tool package and make it the tool's live version")
            .WithDescription("Body: every file of one tool. Validated like `mcc` validates tool folders. Publishing the same content again is a no-op; a different package under an already published version number is refused.");

        api.MapGet("/tools/{toolId}/package", GetPackageAsync)
            .WithSummary("The package runs should use for a version or range")
            .WithDescription("`version`: an exact version (any published version, including retired and candidates) or a range such as ^1.2.0 (only the live version). Defaults to *.");

        api.MapGet("/tool-packages", ListLiveAsync).WithSummary("Every tool's live package");
    }

    private static async Task<IResult> PublishAsync(PublishToolRequest request, ToolPublisher publisher, CancellationToken ct)
    {
        try
        {
            return Results.Ok(await publisher.PublishAsync(request, ToolVersionSource.Human, ct));
        }
        catch (PublishException ex)
        {
            return Problem(ex);
        }
    }

    /// <summary>A refused change as <c>{ title, errors: [{ path, message }] }</c> with the exception's status.</summary>
    internal static IResult Problem(PublishException ex) =>
        Results.Json(new { Title = ex.Message, Errors = ex.Errors.Select(e => new { e.Path, e.Message }) }, statusCode: ex.Status);

    private static async Task<IResult> GetPackageAsync(MccDbContext db, string toolId, string? version, CancellationToken ct)
    {
        var requested = string.IsNullOrWhiteSpace(version) ? "*" : version.Trim();
        var published = db.ToolVersions.AsNoTracking().Where(v => v.ToolId == toolId && v.FilesJson != null);

        // An exact version is an explicit choice: any published version, even a retired one or a candidate.
        if (Identifiers.IsSemVer(requested))
        {
            var exact = await published.Where(v => v.Version == requested && v.Status != ToolVersionStatus.Observed)
                .OrderByDescending(v => v.PublishedAt).FirstOrDefaultAsync(ct);
            return exact is null
                ? NotFound($"{toolId} {requested} isn't published")
                : Results.Ok(ToolPublisher.ToResponse(exact));
        }

        if (!Identifiers.IsVersionRange(requested))
        {
            return Results.Problem($"'{requested}' is not a version or range", statusCode: StatusCodes.Status400BadRequest);
        }

        // A range means "whatever is live", as long as it fits.
        var live = await published.SingleOrDefaultAsync(v => v.Status == ToolVersionStatus.Live, ct);
        if (live is null)
        {
            return NotFound($"{toolId} has no live version; publish it with `mcc tools publish`");
        }

        return SemVersionRange.ParseNpm(requested).Contains(SemVersion.Parse(live.Version, SemVersionStyles.Strict))
            ? Results.Ok(ToolPublisher.ToResponse(live))
            : NotFound($"{toolId}'s live version is {live.Version}, which doesn't satisfy '{requested}'");
    }

    private static async Task<IResult> ListLiveAsync(MccDbContext db, CancellationToken ct)
    {
        var live = await db.ToolVersions.AsNoTracking()
            .Where(v => v.Status == ToolVersionStatus.Live && v.FilesJson != null)
            .OrderBy(v => v.ToolId)
            .ToListAsync(ct);
        return Results.Ok(live.Select(ToolPublisher.ToResponse));
    }

    private static IResult NotFound(string message) => Results.Json(new { Title = message }, statusCode: StatusCodes.Status404NotFound);
}
