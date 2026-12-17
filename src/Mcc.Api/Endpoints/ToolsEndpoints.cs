using Mcc.Api.Data;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;
using Mcc.Runner.Tools;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Endpoints;

/// <param name="About">What the version is, from its <c>tool.yaml</c>; null when its content hasn't arrived or doesn't parse.</param>
public sealed record ToolVersionSummary(
    Guid Id, string Version, string ContentHash, ToolVersionStatus Status, ToolVersionSource Source, bool HasContent,
    DateTimeOffset FirstSeenAt, ToolAbout? About = null);

/// <summary>A tool version's description and what it can do, read from its manifest, for the tool library and pipeline editor.</summary>
public sealed record ToolAbout(string Description, string? Model, IReadOnlyList<ToolAbility> Abilities, OutputFormat OutputFormat, IReadOnlyList<string>? Commands = null)
{
    public static ToolAbout? From(string? manifest)
    {
        if (manifest is null)
        {
            return null;
        }

        var parsed = ToolManifestParser.Parse(manifest);
        return parsed.IsValid
            ? new ToolAbout(parsed.Value.Description, parsed.Value.Model, parsed.Value.Abilities, parsed.Value.Output.Format, parsed.Value.Commands)
            : null;
    }
}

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

/// <summary>A pipeline whose current config names a tool, in a step or as a track.</summary>
public sealed record ToolPipeline(Guid InstanceId, string Name, string? Repo);

/// <summary>A version's files, for viewing, diffing, and as the starting point of an edit.</summary>
/// <param name="Complete">
/// True when these are the version's full package. False for a version only seen in telemetry: the files are rebuilt
/// from its snapshot (manifest, instructions, output schema), so any other files it had are missing.
/// </param>
public sealed record ToolVersionFiles(
    Guid VersionId, string ToolId, string Version, string ContentHash, bool Complete, IReadOnlyList<ToolFileDto> Files);

public static class ToolsEndpoints
{
    public const int RecentRuns = 50;

    public static void MapToolsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/tools", ListAsync).WithSummary("List tools and every version seen in telemetry")
            .Returns<List<ToolSummary>>();
        api.MapGet("/tools/{toolId}", GetAsync).WithSummary("One tool with every version's content and usage, newest first")
            .Returns<ToolDetail>().Produces(StatusCodes.Status404NotFound);
        api.MapGet("/tools/{toolId}/pipelines", PipelinesAsync).WithSummary("The published pipelines that use a tool, in a step or as a track")
            .Returns<List<ToolPipeline>>();
        api.MapGet("/tools/{toolId}/versions/{versionId:guid}", GetVersionAsync).WithSummary("One tool version, its usage, and its recent runs")
            .Returns<ToolVersionWithRuns>().Produces(StatusCodes.Status404NotFound);
        api.MapGet("/tools/{toolId}/versions/{versionId:guid}/files", GetFilesAsync).WithSummary("Every file of one tool version")
            .WithDescription("`complete` is false for a version only seen in telemetry (rebuilt from its snapshot); 404 when not even its snapshot has arrived.")
            .Returns<ToolVersionFiles>().Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> PipelinesAsync(MccDbContext db, string toolId, CancellationToken ct)
    {
        var latest = await db.InstanceVersions.AsNoTracking()
            .Where(v => v.Number == db.InstanceVersions.Where(o => o.InstanceId == v.InstanceId).Max(o => o.Number))
            .OrderBy(v => v.Instance!.Name).ThenBy(v => v.Instance!.Repo)
            .Select(v => new { v.InstanceId, v.Instance!.Name, v.Instance.Repo, v.Yaml })
            .ToListAsync(ct);

        return Results.Ok(latest
            .Where(v => PipelineParser.Parse(v.Yaml) is { IsValid: true } parsed && parsed.Value.AllReferences.Any(r => r.Id == toolId))
            .Select(v => new ToolPipeline(v.InstanceId, v.Name, v.Repo))
            .ToList());
    }

    private static async Task<IResult> GetFilesAsync(MccDbContext db, string toolId, Guid versionId, CancellationToken ct)
    {
        var version = await db.ToolVersions.AsNoTracking().SingleOrDefaultAsync(v => v.ToolId == toolId && v.Id == versionId, ct);
        if (version is null || (version.FilesJson is null && version.Manifest is null))
        {
            return Results.NotFound();
        }

        if (version.FilesJson is not null)
        {
            return Results.Ok(new ToolVersionFiles(version.Id, version.ToolId, version.Version, version.ContentHash, true, ToolPublisher.Files(version)));
        }

        List<ToolFileDto> files = [new(ToolPackageReader.ManifestFileName, version.Manifest!)];
        if (version.Instructions is not null)
        {
            files.Add(new(ToolPackageReader.SkillFileName, version.Instructions));
        }

        if (version.OutputSchema is not null)
        {
            var schemaPath = MccYaml.Deserialize<ToolManifest>(version.Manifest!).Value?.Output?.Schema;
            files.Add(new(Identifiers.IsSafeRelativePath(schemaPath ?? "") ? schemaPath! : "output.schema.json", version.OutputSchema));
        }

        return Results.Ok(new ToolVersionFiles(version.Id, version.ToolId, version.Version, version.ContentHash, false, files));
    }

    private static async Task<IResult> ListAsync(MccDbContext db, CancellationToken ct)
    {
        var rows = await db.Tools.AsNoTracking()
            .OrderBy(t => t.Id)
            .Select(t => new
            {
                t.Id,
                t.FirstSeenAt,
                Versions = t.Versions
                    .OrderByDescending(v => v.FirstSeenAt)
                    .Select(v => new { v.Id, v.Version, v.ContentHash, v.Status, v.Source, v.Manifest, v.FirstSeenAt })
                    .ToList(),
            })
            .ToListAsync(ct);

        var tools = rows.Select(t => new ToolSummary(
            t.Id,
            t.FirstSeenAt,
            [.. t.Versions.Select(v => new ToolVersionSummary(
                v.Id, v.Version, v.ContentHash, v.Status, v.Source, v.Manifest != null, v.FirstSeenAt, ToolAbout.From(v.Manifest)))])).ToList();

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
