using Mcc.Api.Data;
using Mcc.Core;
using Mcc.Core.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Endpoints;

/// <summary>The latest run of an instance, for at-a-glance status.</summary>
public sealed record LastRun(Guid Id, DateTimeOffset StartedAt, RunStatus? Status, RunMode Mode, string Trigger, int Findings);

/// <param name="ConfigVersion">The latest saved config version, or null when no config has been saved yet.</param>
public sealed record InstanceSummary(
    Guid Id, string Name, string? Repo, DateTimeOffset FirstSeenAt, int RunCount, LastRun? LastRun, int? ConfigVersion);

/// <summary>Counts of an instance's runs by outcome. <c>running</c> counts runs whose completion hasn't arrived.</summary>
public sealed record RunCounts(int Succeeded, int Partial, int Failed, int Running);

public sealed record InstanceDetail(
    InstanceSummary Instance, RunCounts Runs, int Findings, decimal? CostUsd, IReadOnlyList<RunSummary> RecentRuns);

public static class InstancesEndpoints
{
    public const int RecentRuns = 50;

    public static void MapInstancesEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/instances", ListAsync).WithSummary("Every instance (repo pipelines and local sessions), most recently active first");
        api.MapGet("/instances/{id:guid}", GetAsync).WithSummary("One instance with run counts, totals, and its recent runs");
    }

    private static async Task<IResult> ListAsync(MccDbContext db, CancellationToken ct)
    {
        var instances = await db.Instances.AsNoTracking()
            .Select(i => new
            {
                Instance = i,
                RunCount = i.Runs.Count,
                ConfigVersion = i.Versions.Max(v => (int?)v.Number),
                Last = i.Runs.OrderByDescending(r => r.StartedAt)
                    .Select(r => new LastRun(r.Id, r.StartedAt, r.Status, r.Mode, r.Trigger, r.Findings.Count))
                    .FirstOrDefault(),
            })
            .ToListAsync(ct);

        return Results.Ok(instances
            .OrderByDescending(x => x.Last?.StartedAt ?? x.Instance.FirstSeenAt)
            .Select(x => new InstanceSummary(x.Instance.Id, x.Instance.Name, x.Instance.Repo, x.Instance.FirstSeenAt, x.RunCount, x.Last, x.ConfigVersion))
            .ToList());
    }

    private static async Task<IResult> GetAsync(MccDbContext db, Guid id, CancellationToken ct)
    {
        var instance = await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
        if (instance is null)
        {
            return Results.NotFound();
        }

        var configVersion = await db.InstanceVersions.Where(v => v.InstanceId == id).MaxAsync(v => (int?)v.Number, ct);
        var runs = db.Runs.AsNoTracking().Where(r => r.InstanceId == id);
        var statuses = await runs.GroupBy(r => r.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        int Count(RunStatus? status) => statuses.SingleOrDefault(s => s.Status == status)?.Count ?? 0;

        var findings = await db.Findings.CountAsync(f => runs.Select(r => r.Id).Contains(f.RunId), ct);

        // A total cost only means something if every completed run reported one (see Usage.Sum).
        var completed = await runs.Where(r => r.Status != null).Select(r => r.CostUsd).ToListAsync(ct);
        decimal? cost = completed.Count > 0 && completed.All(c => c != null) ? completed.Sum() : null;

        var recent = await runs
            .OrderByDescending(r => r.StartedAt)
            .Take(RecentRuns)
            .Select(r => new RunSummary(
                r.Id, instance.Name, r.Repo, r.Mode, r.Trigger, r.Status, r.Adapter, r.Model, r.CommitSha, r.DiffBase,
                r.StartedAt, r.CompletedAt, r.DurationMs, r.CostUsd, r.ToolRuns.Count, r.Findings.Count))
            .ToListAsync(ct);

        var last = recent.FirstOrDefault() is { } latest
            ? new LastRun(latest.Id, latest.StartedAt, latest.Status, latest.Mode, latest.Trigger, latest.Findings)
            : null;

        return Results.Ok(new InstanceDetail(
            new InstanceSummary(instance.Id, instance.Name, instance.Repo, instance.FirstSeenAt, statuses.Sum(s => s.Count), last, configVersion),
            new RunCounts(Count(RunStatus.Succeeded), Count(RunStatus.Partial), Count(RunStatus.Failed), Count(null)),
            findings,
            cost,
            recent));
    }
}
