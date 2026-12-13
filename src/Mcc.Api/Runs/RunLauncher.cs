using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Mcc.Adapters;
using Mcc.Adapters.ClaudeCode;
using Mcc.Adapters.Mock;
using Mcc.Api.Data;
using Mcc.Api.Ingestion;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Instances;
using Mcc.Core.Pipelines;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.Core.Validation;
using Mcc.GitHub;
using Mcc.Runner.Execution;
using Mcc.Runner.Git;
using Mcc.Runner.Inputs;
using Mcc.Runner.Outputs;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Runs;

/// <summary>Body of <c>POST /api/runs</c>: run a saved pipeline now, from the dashboard.</summary>
/// <param name="InstanceId">The pipeline (an instance, in the API's words).</param>
/// <param name="Repo">The repository to run in (<c>owner/name</c>). Null: an empty folder, for pipelines that need no code.</param>
/// <param name="Branch">The branch to check out; null for the default branch. Its change is compared with the default branch.</param>
/// <param name="PullRequest">A pull request to check out instead of a branch; its change is compared with its base branch, and tools get its GitHub data.</param>
/// <param name="Task">What the pipeline should do, for pipelines that take a task.</param>
public sealed record StartRunRequest(Guid InstanceId, string? Repo = null, string? Branch = null, int? PullRequest = null, string? Task = null);

public sealed record StartRunResponse(Guid RunId);

public enum LaunchState
{
    /// <summary>Waiting for the run before it to finish (dashboard runs go one at a time).</summary>
    Queued,

    /// <summary>Getting the repository.</summary>
    Preparing,

    Running,
    Finished,

    /// <summary>It couldn't start or run; see the error (and the run, which records it).</summary>
    Failed,

    /// <summary>A watch's run that a newer push to the same pull request replaced before it started; it never ran.</summary>
    Superseded,
}

/// <summary>A run a watch asks for: its pipeline on one pull request, after something happened to it (milestone 6).</summary>
/// <param name="EventId">The watch event that asked for it.</param>
/// <param name="BaseBranch">The branch the pull request goes into; its change is compared with it.</param>
/// <param name="Event">What happened, e.g. <c>synchronize</c>; recorded as the trigger <c>pull_request.synchronize</c>.</param>
/// <param name="Author">Who opened the pull request, recorded as the run's actor.</param>
/// <param name="PostResults">Repo mode, posting the pipeline's approved outputs on the pull request; otherwise local mode.</param>
public sealed record WatchRunRequest(
    Guid WatchId, Guid EventId, Guid InstanceId, string Repo, int PullRequest, string BaseBranch, string Event, string? Author, bool PostResults);

/// <summary>Posts a run's results on a pull request. Behind an interface so tests never post to GitHub.</summary>
public interface IRunPublishers
{
    IOutputPublisher Create(PullRequestContext pullRequest);
}

public sealed class GitHubRunPublishers : IRunPublishers
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public IOutputPublisher Create(PullRequestContext pullRequest) => new GitHubPublisher(Http, pullRequest);
}

/// <summary>Where a dashboard run is, before and while its telemetry fills in the run itself.</summary>
/// <param name="Target">What it runs on, e.g. <c>acme/widgets#12</c> or <c>acme/widgets@main</c>; null for an empty folder.</param>
public sealed record LaunchStatus(Guid RunId, string Pipeline, LaunchState State, string? Target, string? Error, DateTimeOffset QueuedAt);

/// <summary>The adapters a dashboard run gets. Behind an interface so tests can use canned answers.</summary>
public interface IRunAdapters
{
    /// <param name="credential">The Claude account from the Settings page; null when the pipeline doesn't use Claude Code.</param>
    /// <param name="folder">The run's folder: a repository's <c>.mcc/mock</c> answers feed the mock adapter.</param>
    AdapterRegistry Create(ClaudeCredential? credential, string folder);
}

/// <summary>Claude Code with the Settings page's account (in MCC's own configuration folder), and the mock adapter.</summary>
public sealed class RunAdapters(ClaudeAccountOptions options) : IRunAdapters
{
    public AdapterRegistry Create(ClaudeCredential? credential, string folder)
    {
        var mockAnswers = Path.Combine(folder, ".mcc", "mock");
        var mock = Directory.Exists(mockAnswers) ? MockAdapter.FromDirectory(mockAnswers) : new MockAdapter();
        return credential is null
            ? new AdapterRegistry(mock)
            : new AdapterRegistry(new ClaudeCodeAdapter(credential.ToOptions(options.EnsureConfigDirectory())), mock);
    }
}

/// <summary>
/// Runs pipelines started from the dashboard (milestone 5 step 8) and by watches (milestone 6): one at a time, in the
/// API process. Each run gets a temporary folder: an empty one, or a checkout of a branch or pull request made with the
/// GitHub sign-in. Telemetry goes straight into the database, so the run page follows along. The folder is deleted when
/// the run ends; its changes are kept as the run's diff. Runs from the Run button are local (nothing is posted); a
/// watch's runs post on the pull request only when the watch allows it.
/// </summary>
public sealed class RunLauncher(
    IServiceScopeFactory scopes, IRepositoryCheckout checkout, IRunAdapters adapters, IRunPublishers publishers, IConfiguration configuration,
    ILogger<RunLauncher> logger)
    : BackgroundService
{
    private const int KeptStatuses = 200;
    private static readonly HttpClient GitHubHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    private readonly Channel<Job> _queue = Channel.CreateUnbounded<Job>();
    private readonly ConcurrentDictionary<Guid, LaunchStatus> _statuses = new();

    /// <summary>Each watched pull request's run that hasn't started yet; a newer one replaces it. Guarded by itself.</summary>
    private readonly Dictionary<(Guid Watch, int PullRequest), Job> _waiting = [];

    private sealed record Job(Guid RunId, Pipeline Pipeline, string Yaml, string? Task, CheckoutTarget? Target, ClaudeCredential? Credential, string? Token)
    {
        public RunMode Mode { get; init; } = RunMode.Local;

        public string Trigger { get; init; } = "dashboard";

        public string Actor { get; init; } = "dashboard";

        /// <summary>For a watch's run: what happened to the pull request (<c>synchronize</c>), for the publisher.</summary>
        public string? Event { get; init; }

        public (Guid Watch, int PullRequest)? Watched { get; init; }

        public Guid? EventId { get; init; }

        /// <summary>Replaced before it started (guarded by <c>_waiting</c>).</summary>
        public bool Superseded { get; set; }

        public bool Started { get; set; }
    }

    public LaunchStatus? Status(Guid runId) => _statuses.GetValueOrDefault(runId);

    /// <summary>Checks the request and queues the run. Every problem that can be seen now is refused now.</summary>
    /// <exception cref="PublishException">The request can't run, with what to do about it.</exception>
    public async Task<StartRunResponse> StartAsync(
        StartRunRequest request, MccDbContext db, ClaudeAccount claude, IGitHubTokenSource github, CancellationToken ct)
    {
        var (latest, pipeline) = await LatestAsync(request.InstanceId, db, ct);
        if (!pipeline.Modes.Contains(RunMode.Local))
        {
            throw Refused($"{pipeline.Name} only runs on pull requests (modes: [repo]); dashboard runs are local: add local to its modes");
        }

        var task = string.IsNullOrWhiteSpace(request.Task) ? null : request.Task.Trim();
        if (pipeline.Input.Task == InputNeed.Required && task is null)
        {
            throw Refused($"{pipeline.Name} needs a task: say what it should do", "task");
        }

        if (pipeline.Input.Task == InputNeed.None && task is not null)
        {
            throw Refused($"{pipeline.Name} doesn't take a task (its input.task is none)", "task");
        }

        CheckoutTarget? target = null;
        string? token = null;
        if (!string.IsNullOrWhiteSpace(request.Repo))
        {
            if (!GitHubRepository.TryParse(request.Repo, out var repo))
            {
                throw Refused($"'{request.Repo}' isn't a repository (owner/name)", "repo");
            }

            if (request.PullRequest is not null && !string.IsNullOrWhiteSpace(request.Branch))
            {
                throw Refused("pick a branch or a pull request, not both", "branch");
            }

            if (request.PullRequest is <= 0)
            {
                throw Refused("a pull request number is a positive number", "pull_request");
            }

            token = github.Token ?? throw Refused($"running on a repository needs GitHub: {github.MissingReason}", "repo");
            target = new CheckoutTarget(repo.ToString(), string.IsNullOrWhiteSpace(request.Branch) ? null : request.Branch.Trim(), request.PullRequest, null);
        }
        else if (request.PullRequest is not null || !string.IsNullOrWhiteSpace(request.Branch))
        {
            throw Refused("a branch or pull request needs a repository", "repo");
        }
        else if (pipeline.Input.Change == InputNeed.Required)
        {
            throw Refused($"{pipeline.Name} needs a code change: pick a repository and a branch or pull request", "repo");
        }

        var credential = await CredentialAsync(pipeline, claude, ct);
        var runId = Guid.CreateVersion7();
        var where = target is null ? null : target.PullRequest is { } n ? $"{target.Repo}#{n}" : $"{target.Repo}@{target.Branch ?? "default branch"}";
        Remember(new LaunchStatus(runId, pipeline.Name, LaunchState.Queued, where, null, DateTimeOffset.UtcNow));
        await _queue.Writer.WriteAsync(new Job(runId, pipeline, latest.Yaml, task, target, credential, token), ct);
        return new StartRunResponse(runId);
    }

    /// <summary>
    /// Queues a watch's run on a pull request. If the same pull request's previous run hasn't started yet, this one
    /// replaces it (that event becomes <c>superseded</c>), so a burst of pushes runs once, on the latest.
    /// </summary>
    /// <exception cref="PublishException">The run can't start, with why (recorded on the watch event).</exception>
    public async Task<Guid> QueueForWatchAsync(
        WatchRunRequest request, MccDbContext db, ClaudeAccount claude, IGitHubTokenSource github, CancellationToken ct)
    {
        var (latest, pipeline) = await LatestAsync(request.InstanceId, db, ct);
        var mode = request.PostResults ? RunMode.Repo : RunMode.Local;
        if (!pipeline.Modes.Contains(mode))
        {
            throw Refused(request.PostResults
                ? $"{pipeline.Name} can't post on pull requests: add repo to its modes, or turn off posting results"
                : $"{pipeline.Name} only runs in repo mode: turn on posting results, or add local to its modes");
        }

        if (pipeline.Input.Task == InputNeed.Required)
        {
            throw Refused($"{pipeline.Name} needs a task, and runs started by a watch have none (its input.task is required)");
        }

        var token = github.Token ?? throw Refused($"can't check out the pull request: {github.MissingReason}");
        var credential = await CredentialAsync(pipeline, claude, ct);

        var runId = Guid.CreateVersion7();
        var key = (request.WatchId, request.PullRequest);
        var job = new Job(runId, pipeline, latest.Yaml, null, new CheckoutTarget(request.Repo, null, request.PullRequest, request.BaseBranch), credential, token)
        {
            Mode = mode, Trigger = $"pull_request.{request.Event}", Actor = request.Author ?? "watch", Event = request.Event, Watched = key,
            EventId = request.EventId,
        };

        Job? replaced = null;
        lock (_waiting)
        {
            if (_waiting.TryGetValue(key, out var waiting) && !waiting.Started)
            {
                waiting.Superseded = true;
                replaced = waiting;
            }

            _waiting[key] = job;
        }

        if (replaced is not null)
        {
            Update(replaced.RunId, LaunchState.Superseded, "a newer push to the pull request replaced it before it started");
            await db.WatchEvents.Where(e => e.Id == replaced.EventId).ExecuteUpdateAsync(set => set
                .SetProperty(e => e.Outcome, WatchEventOutcome.Superseded)
                .SetProperty(e => e.RunId, (Guid?)null)
                .SetProperty(e => e.Detail, $"a newer {request.Event} replaced its run before it started"), ct);
        }

        Remember(new LaunchStatus(runId, pipeline.Name, LaunchState.Queued, $"{request.Repo}#{request.PullRequest}", null, DateTimeOffset.UtcNow));
        await _queue.Writer.WriteAsync(job, ct);
        return runId;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            lock (_waiting)
            {
                if (job.Superseded)
                {
                    continue;
                }

                job.Started = true;
                if (job.Watched is { } key && _waiting.TryGetValue(key, out var waiting) && ReferenceEquals(waiting, job))
                {
                    _waiting.Remove(key);
                }
            }

            await RunAsync(job, stoppingToken);
        }
    }

    /// <summary>The pipeline's latest saved version, parsed.</summary>
    private static async Task<(InstanceVersionRecord Latest, Pipeline Pipeline)> LatestAsync(Guid instanceId, MccDbContext db, CancellationToken ct)
    {
        var instance = await db.Instances.AsNoTracking().SingleOrDefaultAsync(i => i.Id == instanceId, ct)
            ?? throw PublishException.NotFound($"there's no pipeline {instanceId}");
        var latest = await db.InstanceVersions.AsNoTracking().Where(v => v.InstanceId == instance.Id)
            .OrderByDescending(v => v.Number).FirstOrDefaultAsync(ct)
            ?? throw Refused($"{instance.Name} has no saved version to run; import it with mcc instances publish, or save one in the pipeline editor");

        var parsed = PipelineParser.Parse(latest.Yaml);
        if (!parsed.IsValid)
        {
            throw new PublishException($"{instance.Name} v{latest.Number} isn't a valid pipeline", parsed.Errors);
        }

        return (latest, parsed.Value);
    }

    private static async Task<ClaudeCredential?> CredentialAsync(Pipeline pipeline, ClaudeAccount claude, CancellationToken ct) =>
        pipeline.Adapter != ClaudeCodeAdapter.AdapterName
            ? null
            : await claude.GetCredentialAsync(ct) ?? throw Refused("runs from the dashboard use the Claude account on the Settings page, and none is set");

    private async Task RunAsync(Job job, CancellationToken ct)
    {
        var folder = Path.Combine(Path.GetTempPath(), "mcc-dashboard-runs", job.RunId.ToString("N")[..16]);
        var (ended, error) = (LaunchState.Failed, (string?)null);
        try
        {
            Update(job.RunId, LaunchState.Preparing);
            var path = folder;
            var baseRef = "HEAD";
            IGitHubDataSource? githubData = null;
            IOutputPublisher? publisher = null;
            if (job.Target is { } target)
            {
                if (target.PullRequest is { } number)
                {
                    var parts = target.Repo.Split('/');
                    var data = new GitHubPullRequestData(GitHubHttp, new PullRequestContext(ApiUrl, parts[0], parts[1], number, HeadSha: "", job.Token!));
                    if (target.PullRequestBase is null)
                    {
                        var (baseBranch, _) = await data.BaseAndHeadAsync(ct);
                        target = target with { PullRequestBase = baseBranch };
                    }

                    githubData = data;
                }

                var checkedOut = await checkout.CheckOutAsync(target, folder, job.Token!, ct);
                (path, baseRef) = (checkedOut.Folder, checkedOut.BaseRef);

                if (job.Mode == RunMode.Repo && target.PullRequest is { } pr)
                {
                    // Comments attach to the commit actually checked out; if a push landed meanwhile, the publisher
                    // sees the difference and puts them in the summary instead of on lines.
                    var head = (await new GitClient(path).RunAsync(["rev-parse", "HEAD"], ct)).Trim();
                    var parts = target.Repo.Split('/');
                    publisher = publishers.Create(new PullRequestContext(ApiUrl, parts[0], parts[1], pr, head, job.Token!, job.Event, job.Actor));
                }
            }
            else
            {
                Directory.CreateDirectory(folder);
            }

            Update(job.RunId, LaunchState.Running);
            var runner = new PipelineRunner(
                new DatabaseToolSource(scopes), adapters.Create(job.Credential, path), new DatabaseTelemetrySink(scopes, logger), publisher);
            var result = await runner.RunAsync(new RunRequest
            {
                RunId = job.RunId,
                Pipeline = job.Pipeline,
                Mode = job.Mode,
                RepositoryPath = path,
                BaseRef = baseRef,
                Task = job.Task,
                GitHub = githubData,
                Trigger = job.Trigger,
                Actor = job.Actor,
                InstanceHash = InstanceConfigHash.Compute(job.Yaml),
                PullRequest = job.Target?.PullRequest,
            }, ct);

            (ended, error) = (result.Status == RunStatus.Failed ? LaunchState.Failed : LaunchState.Finished, result.Error);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Run {RunId} ({Trigger}) failed before or while running", job.RunId, job.Trigger);
            error = ex.Message;
            await RecordFailureAsync(job, ex.Message);
        }
        finally
        {
            Delete(folder);
            Update(job.RunId, ended, error); // finished means cleaned up too
        }
    }

    private Uri ApiUrl => configuration["GitHub:ApiUrl"] is { Length: > 0 } api ? new Uri(api.TrimEnd('/') + "/") : PullRequestContext.DefaultApiUrl;

    /// <summary>A run that failed before the runner reported it (e.g. the clone failed) still shows up, with the reason.</summary>
    private async Task RecordFailureAsync(Job job, string error)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
            var run = await db.Runs.AsNoTracking().SingleOrDefaultAsync(r => r.Id == job.RunId);
            if (run?.Status is not null)
            {
                return; // the runner already recorded how it ended
            }

            var completed = new RunCompleted
            {
                InstanceId = job.Pipeline.Name, RunId = job.RunId, Mode = job.Mode, Repo = job.Target?.Repo,
                Status = RunStatus.Failed, DurationMs = 0, Error = error,
            };
            TelemetryEvent[] events = run is not null
                ? [completed]
                :
                [
                    new RunStarted
                    {
                        InstanceId = job.Pipeline.Name, RunId = job.RunId, Mode = job.Mode, Repo = job.Target?.Repo,
                        Trigger = job.Trigger, Actor = job.Actor, Adapter = job.Pipeline.Adapter, Model = job.Pipeline.Model,
                        ResolvedTools = [], InstanceHash = InstanceConfigHash.Compute(job.Yaml), PullRequest = job.Target?.PullRequest, Task = job.Task,
                    },
                    completed with { Timestamp = DateTimeOffset.UtcNow.AddMilliseconds(1) },
                ];

            await scope.ServiceProvider.GetRequiredService<EventIngestor>().IngestAsync(
                [.. events.Select(e => JsonSerializer.SerializeToElement(TelemetryRedactor.Redact(e), MccJson.Options))], CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Couldn't record the failure of run {RunId}", job.RunId);
        }
    }

    private void Remember(LaunchStatus status)
    {
        _statuses[status.RunId] = status;
        foreach (var old in _statuses.Values.OrderByDescending(s => s.QueuedAt).Skip(KeptStatuses))
        {
            _statuses.TryRemove(old.RunId, out _);
        }
    }

    private void Update(Guid runId, LaunchState state, string? error = null)
    {
        if (_statuses.TryGetValue(runId, out var status))
        {
            _statuses[runId] = status with { State = state, Error = error };
        }
    }

    private void Delete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                // Git marks its object files read-only, which blocks deletion on Windows.
                foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Couldn't delete the run folder {Folder}", folder);
        }
    }

    private static PublishException Refused(string message, string? field = null) =>
        new(message, field is null ? [] : [new ValidationError(field, message)]);
}
