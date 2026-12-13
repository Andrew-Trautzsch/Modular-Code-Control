using Mcc.Api.Data;
using Mcc.Api.Tools;
using Mcc.Core.Instances;
using Mcc.Core.Pipelines;
using Mcc.Core.Validation;
using Mcc.GitHub;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Semver;

namespace Mcc.Api.Instances;

/// <summary>Body of <c>POST /api/instance-configs</c>: a config saved in the dashboard.</summary>
/// <param name="Repo">The instance's repository (<c>owner/name</c>), or null for a local-only instance.</param>
/// <param name="BaseVersion">The version the edit started from. If the instance has changed since, the save is refused (409).</param>
/// <param name="Message">What changed, for the version history and the pull request.</param>
public sealed record SaveInstanceRequest(string? Repo, string Yaml, int? BaseVersion = null, string? Message = null);

/// <summary>Result of saving: the version, and the pull request delivering it (or why there isn't one).</summary>
public sealed record SaveInstanceResponse(InstanceConfigVersion Version, PullRequestLink? PullRequest, string? Note);

/// <summary>Body of <c>POST /api/instance-configs/validate</c>.</summary>
public sealed record CheckInstanceRequest(string Yaml);

/// <summary>
/// Whether a pipeline is valid (<see cref="Errors"/>), plus <see cref="Warnings"/> about tool and track references the
/// API's published tools can't satisfy (runs then use tool folders, if there are any).
/// </summary>
public sealed record InstanceCheckResponse(bool Valid, string? Name, string? ContentHash, IReadOnlyList<ValidationError> Errors, IReadOnlyList<string> Warnings);

/// <summary>
/// Instance configs in the database, with version history. Configs come in two ways: imported from a repository's
/// files (<c>mcc instances publish</c>, no pull request: the repository already has them), or saved in the dashboard
/// (opens a pull request in the instance's repository first; if GitHub refuses, nothing is saved).
/// </summary>
public sealed class InstanceConfigs(MccDbContext db, TimeProvider time, IInstanceDelivery delivery)
{
    public const int MaxYamlChars = 100_000;

    public async Task<InstanceCheckResponse> CheckAsync(string? yaml, CancellationToken ct)
    {
        var parsed = Parse(yaml, out var errors);
        if (parsed is null)
        {
            return new InstanceCheckResponse(false, null, null, errors, []);
        }

        return new InstanceCheckResponse(true, parsed.Name, InstanceConfigHash.Compute(yaml!), [], await ToolWarningsAsync(parsed, ct));
    }

    public async Task<InstanceConfigVersion> PublishAsync(PublishInstanceRequest request, CancellationToken ct)
    {
        var config = Require(request.Yaml);
        var repo = RequireRepo(request.Repo);
        var (instance, latest) = await InstanceAndLatestAsync(config.Name, repo, ct);
        var hash = InstanceConfigHash.Compute(request.Yaml);
        if (latest?.ContentHash == hash)
        {
            return Result(instance, latest, created: false);
        }

        var version = await AddVersionAsync(instance, latest, request.Yaml, hash, InstanceVersionSource.Imported, null, null, ct);
        return Result(instance, version, created: true);
    }

    public async Task<SaveInstanceResponse> SaveAsync(SaveInstanceRequest request, CancellationToken ct)
    {
        var config = Require(request.Yaml);
        var repo = RequireRepo(request.Repo);
        var (instance, latest) = await InstanceAndLatestAsync(config.Name, repo, ct);
        if (request.BaseVersion is { } baseVersion && baseVersion != (latest?.Number ?? 0))
        {
            throw PublishException.Conflict(
                $"{config.Name} has changed since version {baseVersion} (it's at version {latest?.Number ?? 0}); reload it and reapply your edit");
        }

        var hash = InstanceConfigHash.Compute(request.Yaml);
        if (latest?.ContentHash == hash)
        {
            return new SaveInstanceResponse(Result(instance, latest, created: false), null, "no changes");
        }

        var number = (latest?.Number ?? 0) + 1;
        var yaml = InstanceConfigHash.Normalize(request.Yaml);
        PullRequestLink? pullRequest = null;
        string? note;
        if (repo is null)
        {
            note = "local-only instance: there's no repository to open a pull request in";
        }
        else if (delivery.NotConfiguredReason is { } reason)
        {
            note = $"no pull request: {reason}. Runs from {repo}'s files keep the old config until it's updated.";
        }
        else
        {
            try
            {
                GitHubRepository.TryParse(repo, out var target);
                pullRequest = await delivery.DeliverAsync(target, config.Name, yaml, number, request.Message, ct);
            }
            catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new PublishException($"couldn't open the pull request in {repo}, so the config wasn't saved: {ex.Message}", [],
                    StatusCodes.Status502BadGateway);
            }

            note = pullRequest is null ? $"no pull request needed: {repo} already has this config" : null;
        }

        var version = await AddVersionAsync(instance, latest, yaml, hash, InstanceVersionSource.Human, request.Message, pullRequest?.Url, ct);
        return new SaveInstanceResponse(Result(instance, version, created: true), pullRequest, note);
    }

    public async Task<InstanceConfigResponse?> GetLatestAsync(string name, string? repo, CancellationToken ct)
    {
        var latest = await db.InstanceVersions.AsNoTracking()
            .Where(v => v.Instance!.Name == name && v.Instance.Repo == repo)
            .OrderByDescending(v => v.Number)
            .Select(v => new InstanceConfigResponse(v.InstanceId, v.Instance!.Name, v.Instance.Repo, v.Number, v.ContentHash, v.Yaml))
            .FirstOrDefaultAsync(ct);
        return latest;
    }

    private static Pipeline? Parse(string? yaml, out IReadOnlyList<ValidationError> errors)
    {
        if (string.IsNullOrWhiteSpace(yaml))
        {
            errors = [new ValidationError("yaml", "is empty")];
            return null;
        }

        if (yaml.Length > MaxYamlChars)
        {
            errors = [new ValidationError("yaml", $"at most {MaxYamlChars} characters")];
            return null;
        }

        var parsed = PipelineParser.Parse(yaml);
        errors = parsed.Errors;
        return parsed.IsValid ? parsed.Value : null;
    }

    private static Pipeline Require(string? yaml) =>
        Parse(yaml, out var errors) ?? throw new PublishException("the instance config is invalid", errors);

    private static string? RequireRepo(string? repo)
    {
        if (string.IsNullOrWhiteSpace(repo))
        {
            return null;
        }

        return GitHubRepository.TryParse(repo, out var parsed)
            ? parsed.ToString()
            : throw new PublishException($"'{repo}' isn't a repository", [new ValidationError("repo", "must be owner/name")]);
    }

    private async Task<(InstanceRecord Instance, InstanceVersionRecord? Latest)> InstanceAndLatestAsync(string name, string? repo, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO instances (id, name, repo, first_seen_at) VALUES ({Guid.CreateVersion7()}, {name}, {repo}, {time.GetUtcNow()}) ON CONFLICT (name, repo) DO NOTHING",
            ct);
        var instance = await db.Instances.SingleAsync(i => i.Name == name && i.Repo == repo, ct);
        var latest = await db.InstanceVersions.Where(v => v.InstanceId == instance.Id).OrderByDescending(v => v.Number).FirstOrDefaultAsync(ct);
        return (instance, latest);
    }

    private async Task<InstanceVersionRecord> AddVersionAsync(InstanceRecord instance, InstanceVersionRecord? latest, string yaml, string hash,
        InstanceVersionSource source, string? message, string? pullRequestUrl, CancellationToken ct)
    {
        var version = new InstanceVersionRecord
        {
            InstanceId = instance.Id,
            Number = (latest?.Number ?? 0) + 1,
            Yaml = InstanceConfigHash.Normalize(yaml),
            ContentHash = hash,
            Source = source,
            Message = string.IsNullOrWhiteSpace(message) ? null : message.Trim(),
            PullRequestUrl = pullRequestUrl,
            CreatedAt = time.GetUtcNow(),
        };
        db.InstanceVersions.Add(version);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw PublishException.Conflict($"{instance.Name} was saved by someone else at the same time; reload it and try again");
        }

        return version;
    }

    /// <summary>Tool and track references the API's published tools can't satisfy.</summary>
    private async Task<IReadOnlyList<string>> ToolWarningsAsync(Pipeline config, CancellationToken ct)
    {
        var refs = config.AllReferences.ToList();
        var ids = refs.Select(t => t.Id).Distinct().ToList();
        var published = await db.ToolVersions.AsNoTracking()
            .Where(v => ids.Contains(v.ToolId) && v.FilesJson != null && v.Status != ToolVersionStatus.Observed)
            .Select(v => new { v.ToolId, v.Version, v.Status })
            .ToListAsync(ct);

        var warnings = new List<string>();
        foreach (var tool in refs)
        {
            var versions = published.Where(v => v.ToolId == tool.Id).ToList();
            if (versions.Count == 0)
            {
                warnings.Add($"{tool.Id} isn't published to the API; runs will use its tools folder");
            }
            else if (SemVersion.TryParse(tool.Version, SemVersionStyles.Strict, out _))
            {
                if (versions.All(v => v.Version != tool.Version))
                {
                    warnings.Add($"{tool.Id} {tool.Version} isn't published to the API");
                }
            }
            else if (versions.FirstOrDefault(v => v.Status == ToolVersionStatus.Live) is not { } live)
            {
                warnings.Add($"{tool.Id} has no live version");
            }
            else if (!SemVersionRange.ParseNpm(tool.Version).Contains(SemVersion.Parse(live.Version, SemVersionStyles.Strict)))
            {
                warnings.Add($"{tool.Id}'s live version is {live.Version}, which doesn't satisfy '{tool.Version}'");
            }
        }

        return warnings;
    }

    private static InstanceConfigVersion Result(InstanceRecord instance, InstanceVersionRecord version, bool created) =>
        new(instance.Id, instance.Name, instance.Repo, version.Number, version.ContentHash, created);
}
