using Mcc.Api.Data;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Tools;
using Mcc.Core.Validation;
using Mcc.Runner.Tools;
using Microsoft.EntityFrameworkCore;
using Semver;

namespace Mcc.Api.Runs;

/// <summary>
/// The published tools in the database, for runs the dashboard starts. The same rules as
/// <c>GET /api/tools/{id}/package</c>: an exact version is any published version; a range means the live version.
/// </summary>
public sealed class DatabaseToolSource(IServiceScopeFactory scopes) : IToolSource
{
    private const string Location = "the dashboard's published tools";

    public async Task<IReadOnlyList<ToolLoadResult>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
        var live = await db.ToolVersions.AsNoTracking()
            .Where(v => v.Status == ToolVersionStatus.Live && v.FilesJson != null)
            .OrderBy(v => v.ToolId)
            .ToListAsync(cancellationToken);
        return [.. live.Select(Read)];
    }

    public async Task<ToolLoadResult> ResolveAsync(string toolId, string versionRange, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
        var published = db.ToolVersions.AsNoTracking().Where(v => v.ToolId == toolId && v.FilesJson != null);

        if (Identifiers.IsSemVer(versionRange))
        {
            var exact = await published.Where(v => v.Version == versionRange && v.Status != ToolVersionStatus.Observed)
                .OrderByDescending(v => v.PublishedAt).FirstOrDefaultAsync(cancellationToken);
            return exact is null ? Fail(toolId, $"{toolId} {versionRange} isn't published") : Read(exact);
        }

        if (!Identifiers.IsVersionRange(versionRange))
        {
            return Fail(toolId, $"'{versionRange}' is not a version or range");
        }

        var live = await published.SingleOrDefaultAsync(v => v.Status == ToolVersionStatus.Live, cancellationToken);
        if (live is null)
        {
            return Fail(toolId, $"{toolId} has no live version in the dashboard; publish it (mcc tools publish) or create it under Tools");
        }

        return SemVersionRange.ParseNpm(versionRange).Contains(SemVersion.Parse(live.Version, SemVersionStyles.Strict))
            ? Read(live)
            : Fail(toolId, $"{toolId}'s live version is {live.Version}, which doesn't satisfy '{versionRange}'");
    }

    /// <summary>The stored files as a package, checked again: they must still hash to what was stored.</summary>
    private static ToolLoadResult Read(ToolVersionRecord version)
    {
        var result = ToolPackageReader.Read(version.ToolId, Location, [.. ToolPublisher.Files(version).Select(f => f.ToToolFile())]);
        return result.IsValid && result.Package.ContentHash != version.ContentHash
            ? Fail(version.ToolId, $"{version.ToolId} {version.Version}'s stored files don't match its content hash")
            : result;
    }

    private static ToolLoadResult Fail(string toolId, string message) => new(toolId, Location, null, [new ValidationError("", message)]);
}
