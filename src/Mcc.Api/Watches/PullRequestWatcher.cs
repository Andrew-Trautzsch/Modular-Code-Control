using Mcc.Api.Data;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Core.Pipelines;
using Mcc.GitHub;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Watches;

/// <summary>Lists a repository's open pull requests. Behind an interface so tests don't call GitHub.</summary>
public interface IPullRequestLister
{
    /// <param name="etag">The ETag of the previous answer, to get "not modified" cheaply; null to always get the list.</param>
    /// <exception cref="GitHubApiException">GitHub refused.</exception>
    Task<OpenPullRequestList> ListAsync(GitHubRepository repo, string token, string? etag, CancellationToken ct);
}

public sealed class GitHubPullRequestLister(IConfiguration configuration) : IPullRequestLister
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(30) };

    public Task<OpenPullRequestList> ListAsync(GitHubRepository repo, string token, string? etag, CancellationToken ct)
    {
        var apiUrl = configuration["GitHub:ApiUrl"] is { Length: > 0 } api ? new Uri(api.TrimEnd('/') + "/") : null;
        return new GitHubOpenPullRequests(Http, apiUrl).ListAsync(repo.Owner, repo.Name, token, etag, ct);
    }
}

/// <summary>The result of checking one watch.</summary>
/// <param name="Error">Why the check failed, if it did (also kept on the watch until a check works).</param>
/// <param name="AccessDenied">GitHub said the repository doesn't exist or the sign-in can't see it.</param>
/// <param name="Events">What it found that happened since the last check.</param>
public sealed record WatchCheck(string? Error, bool AccessDenied, IReadOnlyList<WatchEventRecord> Events)
{
    public static readonly WatchCheck Skipped = new(null, false, []);
}

/// <summary>
/// Checks watched repositories for pull request activity (milestone 6), every <c>Watches:IntervalSeconds</c> (60 by
/// default) while the API runs. Polling, not webhooks: GitHub can't reach a dashboard on this machine, and polling needs
/// no setup in the watched repository. Each check lists the open pull requests (a conditional request, free when nothing
/// changed) and compares them with the last list. A watch's first check, and the first after it's resumed, only notes
/// what's open, so turning a watch on doesn't run the pipeline on every pull request at once. Events the pipeline
/// triggers on queue a run through <see cref="RunLauncher"/> (milestone 6 step 2), up to a daily limit per watch.
/// </summary>
public sealed class PullRequestWatcher(
    IServiceScopeFactory scopes, IPullRequestLister lister, IGitHubTokenSource github, RunLauncher launcher, IConfiguration configuration,
    TimeProvider time, ILogger<PullRequestWatcher> logger) : BackgroundService
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>How often watches are checked.</summary>
    public TimeSpan Interval => TimeSpan.FromSeconds(Math.Max(15, configuration.GetValue("Watches:IntervalSeconds", 60)));

    /// <summary>False turns the timer off (tests check watches themselves); the check-now endpoint still works.</summary>
    public bool Polling => configuration.GetValue("Watches:Poll", true);

    /// <summary>How many runs one watch may start in 24 hours, to bound the Claude usage a busy repository can spend.</summary>
    public int DailyRunLimit => Math.Max(0, configuration.GetValue("Watches:DailyRunLimit", 20));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!Polling)
        {
            return;
        }

        await ForgetUnrunAsync(stoppingToken);

        using var timer = new PeriodicTimer(Interval, time);
        do
        {
            try
            {
                await CheckAllAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Checking watched repositories failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task CheckAllAsync(CancellationToken ct)
    {
        List<Guid> ids;
        await using (var scope = scopes.CreateAsyncScope())
        {
            ids = await scope.ServiceProvider.GetRequiredService<MccDbContext>().Watches
                .Where(w => w.Enabled).OrderBy(w => w.CreatedAt).Select(w => w.Id).ToListAsync(ct);
        }

        foreach (var id in ids)
        {
            await CheckAsync(id, ct);
        }
    }

    /// <summary>Checks one watch now. Paused or deleted watches are skipped.</summary>
    public async Task<WatchCheck> CheckAsync(Guid watchId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
            var watch = await db.Watches.Include(w => w.PullRequests).SingleOrDefaultAsync(w => w.Id == watchId, ct);
            if (watch is not { Enabled: true })
            {
                return WatchCheck.Skipped;
            }

            var result = await CheckAsync(watch, db, scope.ServiceProvider.GetRequiredService<ClaudeAccount>(), ct);
            watch.LastError = result.Error;
            await db.SaveChangesAsync(ct);
            return result;
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<WatchCheck> CheckAsync(WatchRecord watch, MccDbContext db, ClaudeAccount claude, CancellationToken ct)
    {
        if (github.Token is not { } token)
        {
            return new WatchCheck($"can't check GitHub: {github.MissingReason}", false, []);
        }

        var triggers = await TriggersAsync(watch.InstanceId, db, ct);
        if (triggers.Error is { } problem)
        {
            return new WatchCheck(problem, false, []);
        }

        if (!GitHubRepository.TryParse(watch.Repo, out var repo))
        {
            return new WatchCheck($"'{watch.Repo}' isn't a repository (owner/name)", false, []);
        }

        OpenPullRequestList list;
        try
        {
            list = await lister.ListAsync(repo, token, watch.ETag, ct);
        }
        catch (GitHubApiException ex)
        {
            var denied = ex.Status is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized;
            return new WatchCheck(ex.Message, denied, []);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new WatchCheck($"couldn't reach GitHub: {ex.Message}", false, []);
        }

        var now = time.GetUtcNow();
        var baseline = watch.CheckedAt is null;
        watch.CheckedAt = now;
        if (list.NotModified)
        {
            return new WatchCheck(null, false, []);
        }

        var known = watch.PullRequests.ToDictionary(p => p.Number);
        var happened = baseline ? [] : PullRequestEvents.Detect(known, list.PullRequests);
        var events = new List<WatchEventRecord>();
        var since = now.AddDays(-1);
        var started = happened.Count == 0 ? 0 : await db.WatchEvents.CountAsync(
            e => e.WatchId == watch.Id && e.Outcome == WatchEventOutcome.Started && e.DetectedAt > since, ct);
        foreach (var e in happened)
        {
            var (outcome, detail) = PullRequestEvents.Decide(e, triggers.Events);
            var record = new WatchEventRecord
            {
                Id = Guid.CreateVersion7(), WatchId = watch.Id, Number = e.PullRequest.Number, Event = e.Event, HeadSha = e.PullRequest.HeadSha,
                DetectedAt = now, Outcome = outcome, Detail = detail,
            };
            events.Add(record);
            if (outcome != WatchEventOutcome.Detected)
            {
                continue;
            }

            if (started >= DailyRunLimit)
            {
                (record.Outcome, record.Detail) = (WatchEventOutcome.LimitReached,
                    $"this watch already started {DailyRunLimit} runs in the last 24 hours (Watches:DailyRunLimit)");
                continue;
            }

            try
            {
                record.RunId = await launcher.QueueForWatchAsync(
                    new WatchRunRequest(watch.Id, record.Id, watch.InstanceId, watch.Repo, e.PullRequest.Number, e.PullRequest.BaseRef, e.Event,
                        e.PullRequest.Author, watch.PostResults),
                    db, claude, github, ct);
                record.Outcome = WatchEventOutcome.Started;
                started++;
            }
            catch (PublishException ex)
            {
                (record.Outcome, record.Detail) = (WatchEventOutcome.NotStarted, ex.Message);
            }
        }

        foreach (var pr in list.PullRequests)
        {
            if (!known.TryGetValue(pr.Number, out var record))
            {
                record = new WatchedPullRequestRecord { WatchId = watch.Id, Number = pr.Number, HeadSha = pr.HeadSha, FirstSeenAt = now };
                watch.PullRequests.Add(record);
            }

            record.HeadSha = pr.HeadSha;
            record.Draft = pr.Draft;
            record.Open = true;
            record.Title = pr.Title;
            record.Author = pr.Author;
            record.LastSeenAt = now;
        }

        var open = list.PullRequests.Select(p => p.Number).ToHashSet();
        foreach (var gone in watch.PullRequests.Where(p => p.Open && !open.Contains(p.Number)))
        {
            gone.Open = false;
        }

        watch.ETag = list.ETag;
        db.WatchEvents.AddRange(events);
        if (events.Count > 0)
        {
            logger.LogInformation("Watch {WatchId} ({Repo}): {Events}", watch.Id, watch.Repo,
                string.Join(", ", events.Select(e => $"#{e.Number} {e.Event} ({e.Outcome})")));
        }

        return new WatchCheck(null, false, events);
    }

    /// <summary>
    /// Runs are queued in memory, so a run queued when the API stopped never happened. At startup, events still
    /// pointing at a run that was never recorded say so instead.
    /// </summary>
    private async Task ForgetUnrunAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
            await db.WatchEvents
                .Where(e => e.Outcome == WatchEventOutcome.Started && e.RunId != null && !db.Runs.Any(r => r.Id == e.RunId))
                .ExecuteUpdateAsync(set => set
                    .SetProperty(e => e.Outcome, WatchEventOutcome.NotStarted)
                    .SetProperty(e => e.RunId, (Guid?)null)
                    .SetProperty(e => e.Detail, "the API stopped before its run started"), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couldn't tidy up runs that watches queued before the API stopped");
        }
    }

    /// <summary>The pull request events the watched pipeline's latest saved version runs on.</summary>
    internal static async Task<(IReadOnlyList<string> Events, string? Error)> TriggersAsync(Guid instanceId, MccDbContext db, CancellationToken ct)
    {
        var yaml = await db.InstanceVersions.AsNoTracking().Where(v => v.InstanceId == instanceId)
            .OrderByDescending(v => v.Number).Select(v => v.Yaml).FirstOrDefaultAsync(ct);
        if (yaml is null)
        {
            return ([], "the pipeline has no saved version");
        }

        var parsed = PipelineParser.Parse(yaml);
        if (!parsed.IsValid)
        {
            return ([], "the pipeline's latest saved version isn't valid: " + string.Join("; ", parsed.Errors.Select(e => $"{e.Path}: {e.Message}")));
        }

        return (parsed.Value.Triggers?.Repo?.PullRequest is { Count: > 0 } events ? events : PullRequestEvents.DefaultTriggers, null);
    }
}
