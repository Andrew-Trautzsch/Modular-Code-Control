using Mcc.Api.Data;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Core.Telemetry;
using Mcc.Core.Validation;
using Mcc.GitHub;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Watches;

/// <summary>Body of <c>POST /api/watches</c>.</summary>
/// <param name="InstanceId">The pipeline to run (an instance, in the API's words).</param>
/// <param name="Repo">The repository to watch, <c>owner/name</c>.</param>
/// <param name="PostResults">Post results on the pull requests with the GitHub sign-in. Off: results only in the dashboard.</param>
public sealed record CreateWatchRequest(Guid InstanceId, string Repo, bool PostResults = false);

/// <summary>Body of <c>PATCH /api/watches/{id}</c>: only the fields given change.</summary>
public sealed record UpdateWatchRequest(bool? Enabled = null, bool? PostResults = null);

/// <param name="Triggers">The pull request events the pipeline runs on (its <c>triggers.repo.pull_request</c>, or MCC's default).</param>
/// <param name="CheckedAt">When GitHub was last asked; null before the first check.</param>
/// <param name="LastError">Why the last check failed, if it did.</param>
/// <param name="OpenPullRequests">How many pull requests were open at the last check.</param>
public sealed record WatchSummary(
    Guid Id, Guid InstanceId, string Pipeline, string Repo, bool Enabled, bool PostResults, IReadOnlyList<string> Triggers,
    DateTimeOffset CreatedAt, DateTimeOffset? CheckedAt, string? LastError, int OpenPullRequests, WatchEventDto? LastEvent);

public sealed record WatchedPullRequestDto(int Number, string Title, string? Author, string HeadSha, bool Draft, bool Open, DateTimeOffset LastSeenAt);

/// <param name="Event"><c>opened</c>, <c>synchronize</c> (a new push), <c>reopened</c>, or <c>ready_for_review</c>.</param>
/// <param name="RunStatus">How its run ended; null while it's queued or running, or when there's no run.</param>
public sealed record WatchEventDto(
    Guid Id, int Number, string Event, string HeadSha, DateTimeOffset DetectedAt, WatchEventOutcome Outcome, string? Detail, Guid? RunId,
    RunStatus? RunStatus = null);

/// <param name="Events">The most recent first.</param>
public sealed record WatchDetail(WatchSummary Watch, IReadOnlyList<WatchedPullRequestDto> PullRequests, IReadOnlyList<WatchEventDto> Events);

/// <summary>Creating and changing watches (milestone 6).</summary>
public sealed class WatchService(MccDbContext db, PullRequestWatcher watcher, IGitHubTokenSource github, TimeProvider time)
{
    public const int EventsShown = 50;

    public async Task<IReadOnlyList<WatchSummary>> ListAsync(Guid? instanceId, CancellationToken ct)
    {
        var watches = await db.Watches.AsNoTracking().Include(w => w.Instance).Include(w => w.PullRequests)
            .Where(w => instanceId == null || w.InstanceId == instanceId)
            .OrderBy(w => w.CreatedAt).ToListAsync(ct);
        var ids = watches.Select(w => w.Id).ToList();
        var lastEvents = await db.WatchEvents.AsNoTracking().Where(e => ids.Contains(e.WatchId))
            .GroupBy(e => e.WatchId).Select(g => g.OrderByDescending(e => e.DetectedAt).ThenByDescending(e => e.Number).First()).ToListAsync(ct);
        var last = lastEvents.ToDictionary(e => e.WatchId);
        var statuses = await StatusesAsync(lastEvents, ct);

        var summaries = new List<WatchSummary>();
        foreach (var watch in watches)
        {
            summaries.Add(await SummaryAsync(watch, last.GetValueOrDefault(watch.Id), statuses, ct));
        }

        return summaries;
    }

    public async Task<WatchDetail?> GetAsync(Guid id, CancellationToken ct)
    {
        var watch = await db.Watches.AsNoTracking().Include(w => w.Instance).Include(w => w.PullRequests).SingleOrDefaultAsync(w => w.Id == id, ct);
        if (watch is null)
        {
            return null;
        }

        var events = await db.WatchEvents.AsNoTracking().Where(e => e.WatchId == id)
            .OrderByDescending(e => e.DetectedAt).ThenByDescending(e => e.Number).Take(EventsShown).ToListAsync(ct);
        var statuses = await StatusesAsync(events, ct);
        return new WatchDetail(
            await SummaryAsync(watch, events.FirstOrDefault(), statuses, ct),
            [.. watch.PullRequests.OrderByDescending(p => p.Open).ThenByDescending(p => p.Number)
                .Select(p => new WatchedPullRequestDto(p.Number, p.Title, p.Author, p.HeadSha, p.Draft, p.Open, p.LastSeenAt))],
            [.. events.Select(e => Dto(e, statuses))]);
    }

    /// <summary>Creates a watch and checks it once, which notes the pull requests already open (they don't run).</summary>
    /// <exception cref="PublishException">The watch can't work, with what to do about it.</exception>
    public async Task<WatchDetail> CreateAsync(CreateWatchRequest request, CancellationToken ct)
    {
        if (!GitHubRepository.TryParse(request.Repo, out var repo))
        {
            throw Refused($"'{request.Repo}' isn't a repository (owner/name)", "repo");
        }

        var instance = await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == request.InstanceId, ct)
            ?? throw PublishException.NotFound($"there's no pipeline {request.InstanceId}");
        await CheckPipelineAsync(instance, request.PostResults, ct);

        if (github.Token is null)
        {
            throw Refused($"watching a repository needs GitHub: {github.MissingReason}", "repo");
        }

        var name = repo.ToString();
        if (await db.Watches.AnyAsync(w => w.InstanceId == instance.Id && w.Repo == name, ct))
        {
            throw PublishException.Conflict($"{instance.Name} already watches {name}");
        }

        var watch = new WatchRecord
        {
            Id = Guid.CreateVersion7(), InstanceId = instance.Id, Repo = name, PostResults = request.PostResults, CreatedAt = time.GetUtcNow(),
        };
        db.Watches.Add(watch);
        await db.SaveChangesAsync(ct);

        var check = await watcher.CheckAsync(watch.Id, ct);
        if (check.AccessDenied)
        {
            db.Watches.Remove(watch);
            await db.SaveChangesAsync(ct);
            throw Refused($"can't watch {name}: {check.Error}", "repo");
        }

        return (await GetAsync(watch.Id, ct))!;
    }

    /// <exception cref="PublishException">The change can't be made.</exception>
    public async Task<WatchDetail?> UpdateAsync(Guid id, UpdateWatchRequest request, CancellationToken ct)
    {
        var watch = await db.Watches.Include(w => w.Instance).SingleOrDefaultAsync(w => w.Id == id, ct);
        if (watch is null)
        {
            return null;
        }

        if (request.PostResults is { } post && post != watch.PostResults)
        {
            await CheckPipelineAsync(watch.Instance!, post, ct);
            watch.PostResults = post;
        }

        var resumed = request.Enabled == true && !watch.Enabled;
        if (request.Enabled is { } enabled)
        {
            watch.Enabled = enabled;
        }

        if (resumed)
        {
            // Start over from what's open now: pushes made while it was paused don't all run at once.
            watch.CheckedAt = null;
            watch.ETag = null;
            watch.LastError = null;
        }

        await db.SaveChangesAsync(ct);
        if (resumed)
        {
            await watcher.CheckAsync(id, ct);
        }

        return await GetAsync(id, ct);
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken ct) =>
        await db.Watches.Where(w => w.Id == id).ExecuteDeleteAsync(ct) > 0;

    /// <summary>Checks the watch now instead of waiting for the next regular check.</summary>
    public async Task<WatchDetail?> CheckNowAsync(Guid id, CancellationToken ct)
    {
        if (!await db.Watches.AnyAsync(w => w.Id == id, ct))
        {
            return null;
        }

        await watcher.CheckAsync(id, ct);
        return await GetAsync(id, ct);
    }

    /// <summary>Refuses pipelines that couldn't run from a watch.</summary>
    private async Task CheckPipelineAsync(InstanceRecord instance, bool postResults, CancellationToken ct)
    {
        var yaml = await db.InstanceVersions.AsNoTracking().Where(v => v.InstanceId == instance.Id)
            .OrderByDescending(v => v.Number).Select(v => v.Yaml).FirstOrDefaultAsync(ct)
            ?? throw Refused($"{instance.Name} has no saved version; import it with mcc instances publish, or save one in the pipeline editor");
        var parsed = PipelineParser.Parse(yaml);
        if (!parsed.IsValid)
        {
            throw new PublishException($"{instance.Name}'s latest saved version isn't a valid pipeline", parsed.Errors);
        }

        var pipeline = parsed.Value;
        if (pipeline.Input.Task == InputNeed.Required)
        {
            throw Refused($"{pipeline.Name} needs a task, and runs started by a watch have none (its input.task is required)");
        }

        if (postResults && !pipeline.Modes.Contains(RunMode.Repo))
        {
            throw Refused($"{pipeline.Name} can't post on pull requests: add repo to its modes", "post_results");
        }

        if (!postResults && !pipeline.Modes.Contains(RunMode.Local))
        {
            throw Refused($"{pipeline.Name} only runs in repo mode: turn on posting results, or add local to its modes", "post_results");
        }
    }

    private async Task<WatchSummary> SummaryAsync(
        WatchRecord watch, WatchEventRecord? last, IReadOnlyDictionary<Guid, RunStatus?> statuses, CancellationToken ct)
    {
        var (triggers, _) = await PullRequestWatcher.TriggersAsync(watch.InstanceId, db, ct);
        return new WatchSummary(
            watch.Id, watch.InstanceId, watch.Instance?.Name ?? "", watch.Repo, watch.Enabled, watch.PostResults, triggers, watch.CreatedAt,
            watch.CheckedAt, watch.LastError, watch.PullRequests.Count(p => p.Open), last is null ? null : Dto(last, statuses));
    }

    /// <summary>How the events' runs ended, by run id (runs not recorded yet are missing).</summary>
    private async Task<IReadOnlyDictionary<Guid, RunStatus?>> StatusesAsync(IEnumerable<WatchEventRecord> events, CancellationToken ct)
    {
        var runIds = events.Select(e => e.RunId).OfType<Guid>().ToList();
        return runIds.Count == 0
            ? new Dictionary<Guid, RunStatus?>()
            : await db.Runs.AsNoTracking().Where(r => runIds.Contains(r.Id)).ToDictionaryAsync(r => r.Id, r => r.Status, ct);
    }

    private static WatchEventDto Dto(WatchEventRecord e, IReadOnlyDictionary<Guid, RunStatus?> statuses) =>
        new(e.Id, e.Number, e.Event, e.HeadSha, e.DetectedAt, e.Outcome, e.Detail, e.RunId,
            e.RunId is { } run ? statuses.GetValueOrDefault(run) : null);

    private static PublishException Refused(string message, string? field = null) =>
        new(message, field is null ? [] : [new ValidationError(field, message)]);
}
