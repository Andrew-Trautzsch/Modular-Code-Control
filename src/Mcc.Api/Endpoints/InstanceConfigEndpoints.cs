using Mcc.Api.Data;
using Mcc.Api.Instances;
using Mcc.Api.Tools;
using Mcc.Core.Instances;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Endpoints;

public sealed record InstanceVersionSummary(
    int Number, string ContentHash, InstanceVersionSource Source, string? Message, string? PullRequestUrl, DateTimeOffset CreatedAt,
    int Runs);

/// <param name="Runs">Runs that used exactly this config (matched by content hash).</param>
public sealed record InstanceVersionDetail(
    Guid InstanceId, string Name, string? Repo, int Number, string ContentHash, InstanceVersionSource Source, string? Message,
    string? PullRequestUrl, DateTimeOffset CreatedAt, int Runs, string Yaml);

/// <summary>Instance configs: validate, import from repositories, save from the dashboard, version history.</summary>
public static class InstanceConfigEndpoints
{
    public static void MapInstanceConfigEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/instance-configs/validate", async (CheckInstanceRequest request, InstanceConfigs configs, CancellationToken ct) =>
                Results.Ok(await configs.CheckAsync(request.Yaml, ct)))
            .WithSummary("Validate an instance config without saving it")
            .WithDescription("Always 200: `valid` with every error, plus warnings about tool references the API's published tools can't satisfy.");

        api.MapPost("/instance-configs/publish", (PublishInstanceRequest request, InstanceConfigs configs, CancellationToken ct) =>
                Run(() => configs.PublishAsync(request, ct)))
            .WithSummary("Import a config file from a repository as the instance's latest version")
            .WithDescription("Used by `mcc instances publish`. No pull request: the repository already has the file. Importing the latest content again changes nothing.");

        api.MapPost("/instance-configs", (SaveInstanceRequest request, InstanceConfigs configs, CancellationToken ct) =>
                Run(() => configs.SaveAsync(request, ct)))
            .WithSummary("Save a config from the dashboard as a new version")
            .WithDescription("Identity is the config's `name` plus `repo`; a new pair creates the instance. With GitHub configured and a repo, first opens (or updates) a pull request in that repo updating `.mcc/instances/<name>.yaml`; if that fails (502), nothing is saved. Pass `base_version` to refuse the save (409) if someone saved in the meantime.");

        api.MapGet("/instance-configs/{name}", async (string name, string? repo, InstanceConfigs configs, CancellationToken ct) =>
                await configs.GetLatestAsync(name, string.IsNullOrWhiteSpace(repo) ? null : repo.Trim(), ct) is { } latest
                    ? Results.Ok(latest)
                    : Results.Json(new { Title = $"no saved config for {name}{(repo is null ? "" : $" in {repo}")}" }, statusCode: StatusCodes.Status404NotFound))
            .WithSummary("An instance's latest config, for `mcc run`")
            .WithDescription("`repo`: the instance's repository (owner/name); leave it out for a local-only instance.");

        api.MapGet("/instances/{id:guid}/versions", ListVersionsAsync).WithSummary("An instance's config versions, newest first");
        api.MapGet("/instances/{id:guid}/versions/{number:int}", GetVersionAsync).WithSummary("One config version with its YAML");

        api.MapGet("/delivery", (IToolDelivery tools, IInstanceDelivery instances) => Results.Ok(new
            {
                Tools = new { Configured = tools.NotConfiguredReason is null, tools.Target, Reason = tools.NotConfiguredReason },
                Instances = new { Configured = instances.NotConfiguredReason is null, Reason = instances.NotConfiguredReason },
            }))
            .WithSummary("Whether promoting tools and saving instance configs open pull requests, and where");
    }

    private static async Task<IResult> ListVersionsAsync(MccDbContext db, Guid id, CancellationToken ct)
    {
        if (!await db.Instances.AnyAsync(i => i.Id == id, ct))
        {
            return Results.NotFound();
        }

        var versions = await db.InstanceVersions.AsNoTracking()
            .Where(v => v.InstanceId == id)
            .OrderByDescending(v => v.Number)
            .Select(v => new InstanceVersionSummary(v.Number, v.ContentHash, v.Source, v.Message, v.PullRequestUrl, v.CreatedAt,
                db.Runs.Count(r => r.InstanceId == id && r.InstanceHash == v.ContentHash)))
            .ToListAsync(ct);
        return Results.Ok(versions);
    }

    private static async Task<IResult> GetVersionAsync(MccDbContext db, Guid id, int number, CancellationToken ct)
    {
        var version = await db.InstanceVersions.AsNoTracking()
            .Where(v => v.InstanceId == id && v.Number == number)
            .Select(v => new InstanceVersionDetail(v.InstanceId, v.Instance!.Name, v.Instance.Repo, v.Number, v.ContentHash, v.Source,
                v.Message, v.PullRequestUrl, v.CreatedAt, db.Runs.Count(r => r.InstanceId == id && r.InstanceHash == v.ContentHash), v.Yaml))
            .SingleOrDefaultAsync(ct);
        return version is null ? Results.NotFound() : Results.Ok(version);
    }

    private static async Task<IResult> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Results.Ok(await action());
        }
        catch (PublishException ex)
        {
            return ToolPackageEndpoints.Problem(ex);
        }
    }
}
