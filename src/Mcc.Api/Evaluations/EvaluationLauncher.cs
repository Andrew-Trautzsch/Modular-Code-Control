using System.Collections.Concurrent;
using System.Threading.Channels;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Validation;
using Mcc.Evaluation;

namespace Mcc.Api.Evaluations;

/// <summary>Body of <c>POST /api/evaluations</c>.</summary>
/// <param name="Suite">The suite's name (<c>benchmark/suites/&lt;name&gt;.yaml</c>), e.g. <c>bug-finding</c>.</param>
/// <param name="Version">An exact version: any published version, candidates included.</param>
/// <param name="Groups">Which groups' cases: <c>calibration</c>, <c>dev</c>, <c>heldout</c>.</param>
/// <param name="PauseAtFiveHour">Pause when the Claude plan's 5-hour window is at least this full (0.05–1), and continue when it resets.</param>
/// <param name="PauseAtSevenDay">Likewise for the weekly window.</param>
/// <param name="Concurrency">How many runs go at once, 1 to 8. The total usage is the same; it only finishes sooner.</param>
public sealed record StartEvaluationRequest(
    string Suite, string ToolId, string Version, IReadOnlyList<string> Groups, double PauseAtFiveHour = 0.9, double PauseAtSevenDay = 0.9,
    int Concurrency = 4);

public enum EvaluationState
{
    Queued,
    Running,

    /// <summary>Waiting for the Claude plan's usage window to reset; it continues by itself.</summary>
    Paused,

    Finished,

    /// <summary>Stopped by a person; starting the same evaluation again continues where it stopped.</summary>
    Stopped,

    Failed,
}

/// <summary>Where an evaluation started from the dashboard is, with the Claude plan's usage as last reported.</summary>
/// <param name="Done">Runs done, including ones skipped because their results were already there.</param>
/// <param name="CostUsd">Claude Code's estimate of what the runs would cost at API prices (on a subscription, a gauge of usage).</param>
/// <param name="PlanUsage">The Claude plan's 5-hour and weekly windows after the latest run.</param>
/// <param name="PlanUsageAtStart">The same at the first run, to see how much this evaluation used.</param>
public sealed record EvaluationStatus(
    Guid Id, string Suite, string ToolId, string Version, IReadOnlyList<string> Groups, EvaluationState State, int Total, int Done, int Skipped,
    int Failed, long InputTokens, long OutputTokens, decimal CostUsd, PlanUsage? PlanUsage, PlanUsage? PlanUsageAtStart, DateTimeOffset? PausedUntil,
    string? Reason, string? Current, double PauseAtFiveHour, double PauseAtSevenDay, DateTimeOffset QueuedAt, DateTimeOffset UpdatedAt,
    int Concurrency = 1);

/// <summary>A suite the dashboard can evaluate tools on.</summary>
public sealed record SuiteInfo(string Name, string Model, string Track, IReadOnlyDictionary<string, int> Cases, IReadOnlyDictionary<string, int> Repeats,
    IReadOnlyList<string> Repositories, string? Problem);

/// <summary>A tool version's results so far on one group of a suite, from the results files.</summary>
public sealed record GroupResult(string Group, int Cases, int Runs, int FailedRuns, int CleanRuns, double CatchRate, double FalseAlarmsPerCase,
    double? Precision, double CategoryMatchRate, long InputTokens, long OutputTokens, decimal CostUsd, double AverageSeconds);

public sealed record EvaluationResult(string Suite, string Model, string ToolId, string Version, IReadOnlyList<GroupResult> Groups);

/// <summary>
/// Runs evaluations (milestone 7, ADR-0010) in the API, one at a time, with the Claude account on the Settings page:
/// the tool versions come from the dashboard's database, and each run's telemetry goes into it like any run. Results
/// go to <c>benchmark/data/results/</c> as they finish. An evaluation pauses when the plan's usage passes its
/// thresholds or the plan refuses a run, and continues by itself when the window resets.
/// </summary>
public sealed class EvaluationLauncher(
    IServiceScopeFactory scopes, IRunAdapters adapters, BenchmarkLocation benchmark, IConfiguration configuration, TimeProvider time,
    ILogger<EvaluationLauncher> logger)
    : BackgroundService
{
    /// <summary>The agent runtime evaluations use: Claude Code, unless tests set another (<c>Evaluations:Adapter</c>).</summary>
    private string Adapter => configuration["Evaluations:Adapter"] is { Length: > 0 } name ? name : Mcc.Adapters.ClaudeCode.ClaudeCodeAdapter.AdapterName;

    private readonly Channel<Job> _queue = Channel.CreateUnbounded<Job>();
    private readonly ConcurrentDictionary<Guid, EvaluationStatus> _statuses = new();

    private sealed record Job(Guid Id, EvaluationPlan Plan, ClaudeCredential? Credential, CancellationTokenSource Stop);

    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();

    public IReadOnlyList<EvaluationStatus> List() => [.. _statuses.Values.OrderByDescending(s => s.QueuedAt)];

    public EvaluationStatus? Get(Guid id) => _statuses.GetValueOrDefault(id);

    public IReadOnlyList<SuiteInfo> Suites()
    {
        var folder = Path.Combine(benchmark.Directory, "suites");
        if (!Directory.Exists(folder))
        {
            return [];
        }

        var suites = new List<SuiteInfo>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.yaml").Order(StringComparer.Ordinal))
        {
            try
            {
                var suite = Suite.Load(file);
                IReadOnlyList<EvaluationCase> cases = [];
                string? problem = null;
                try
                {
                    cases = suite.LoadCases();
                }
                catch (EvaluationException ex)
                {
                    problem = ex.Message;
                }

                suites.Add(new SuiteInfo(suite.Name, suite.Model, suite.Track.ToString(),
                    cases.GroupBy(c => c.Split).ToDictionary(g => g.Key, g => g.Count()), suite.Repeats, [.. suite.Repositories.Keys], problem));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Couldn't read the suite file {File}", file);
            }
        }

        return suites;
    }

    /// <summary>Every tool version's results so far, per suite and group, read from the results files.</summary>
    public IReadOnlyList<EvaluationResult> Results()
    {
        var results = new List<EvaluationResult>();
        foreach (var info in Suites())
        {
            var suite = Suite.Load(SuitePath(info.Name));
            if (!Directory.Exists(suite.ResultsDirectory) || info.Problem is not null)
            {
                continue;
            }

            var cases = suite.LoadCases();
            foreach (var (toolId, version) in Evaluation.Reports.Versions(suite))
            {
                var records = Evaluation.Reports.Load(suite, toolId, version).Records;
                var groups = Evaluation.Reports.Groups(records).Select(group =>
                {
                    var s = Scoring.Summarize([.. cases.Where(c => c.Split == group)], [.. records.Where(r => r.Split == group)], suite.LineTolerance);
                    return new GroupResult(group, s.Cases, s.Runs, s.FailedRuns, s.CleanRuns, s.CatchRate, s.FalseAlarmsPerCase, s.Precision,
                        s.CategoryMatchRate, s.InputTokens, s.OutputTokens, s.CostUsd, s.AverageSeconds);
                }).ToList();
                results.Add(new EvaluationResult(suite.Name, suite.Model, toolId, version, groups));
            }
        }

        return results;
    }

    /// <summary>Checks the request and queues the evaluation.</summary>
    /// <exception cref="PublishException">It can't run, with what to do about it.</exception>
    public async Task<EvaluationStatus> StartAsync(StartEvaluationRequest request, ClaudeAccount claude, CancellationToken ct)
    {
        var path = SuitePath(request.Suite);
        if (!File.Exists(path))
        {
            throw PublishException.NotFound($"there's no suite '{request.Suite}' in benchmark/suites");
        }

        Suite suite;
        IReadOnlyList<EvaluationCase> cases;
        try
        {
            suite = Suite.Load(path);
            cases = suite.LoadCases();
        }
        catch (EvaluationException ex)
        {
            throw Refused(ex.Message, "suite");
        }

        var groups = request.Groups.Distinct(StringComparer.Ordinal).ToList();
        if (groups.Count == 0 || groups.Any(g => g is not ("calibration" or "dev" or "heldout")))
        {
            throw Refused("pick one or more groups: calibration, dev, heldout", "groups");
        }

        if (!cases.Any(c => groups.Contains(c.Split)))
        {
            throw Refused($"{suite.Name} has no cases in {string.Join(", ", groups)}", "groups");
        }

        if (request.PauseAtFiveHour is < 0.05 or > 1 || request.PauseAtSevenDay is < 0.05 or > 1)
        {
            throw Refused("the pause thresholds are shares from 0.05 to 1", "pause_at_five_hour");
        }

        if (request.Concurrency is < 1 or > 8)
        {
            throw Refused("runs at once must be from 1 to 8", "concurrency");
        }

        if (!Identifiers.IsSemVer(request.Version))
        {
            throw Refused("evaluate an exact version, e.g. 1.1.0", "version");
        }

        var resolved = await new DatabaseToolSource(scopes).ResolveAsync(request.ToolId, request.Version, ct);
        if (!resolved.IsValid)
        {
            throw Refused($"{request.ToolId} {request.Version} can't be evaluated: {string.Join("; ", resolved.Errors.Select(e => e.Message))}", "version");
        }

        var credential = Adapter != Mcc.Adapters.ClaudeCode.ClaudeCodeAdapter.AdapterName
            ? null
            : await claude.GetCredentialAsync(ct) ?? throw Refused("evaluations use the Claude account on the Settings page, and none is set");

        if (_statuses.Values.Any(s => s.State is EvaluationState.Queued or EvaluationState.Running or EvaluationState.Paused
                && s.Suite == suite.Name && s.ToolId == request.ToolId && s.Version == request.Version))
        {
            throw PublishException.Conflict($"{request.ToolId} {request.Version} is already being evaluated on {suite.Name}");
        }

        var id = Guid.CreateVersion7();
        var plan = new EvaluationPlan(suite, request.ToolId, request.Version, groups, request.PauseAtFiveHour, request.PauseAtSevenDay, request.Concurrency);
        var now = time.GetUtcNow();
        var status = new EvaluationStatus(id, suite.Name, request.ToolId, request.Version, groups, EvaluationState.Queued, 0, 0, 0, 0, 0, 0, 0,
            null, null, null, null, null, request.PauseAtFiveHour, request.PauseAtSevenDay, now, now, request.Concurrency);
        _statuses[id] = status;
        var job = new Job(id, plan, credential, new CancellationTokenSource());
        _jobs[id] = job;
        await _queue.Writer.WriteAsync(job, ct);
        return status;
    }

    /// <summary>Stops an evaluation after the run in progress; its results so far are kept.</summary>
    public bool Stop(Guid id)
    {
        if (!_jobs.TryGetValue(id, out var job))
        {
            return false;
        }

        job.Stop.Cancel();
        Update(id, s => s.State is EvaluationState.Queued or EvaluationState.Paused ? s with { State = EvaluationState.Stopped, Current = null } : s);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var job in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            if (job.Stop.IsCancellationRequested)
            {
                continue;
            }

            using var both = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, job.Stop.Token);
            try
            {
                await RunAsync(job, both.Token);
            }
            catch (OperationCanceledException) when (job.Stop.IsCancellationRequested)
            {
                Update(job.Id, s => s with { State = EvaluationState.Stopped, Current = null, Reason = "stopped; start it again to continue" });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Evaluation {Id} failed", job.Id);
                Update(job.Id, s => s with { State = EvaluationState.Failed, Current = null, Reason = ex.Message });
            }
            finally
            {
                _jobs.TryRemove(job.Id, out _);
            }
        }
    }

    private async Task RunAsync(Job job, CancellationToken ct)
    {
        var work = Path.Combine(Path.GetTempPath(), "mcc-evaluations", job.Id.ToString("N")[..16]);
        var evaluator = new Evaluator(new DatabaseToolSource(scopes), folder => adapters.Create(job.Credential, folder),
            new DatabaseTelemetrySink(scopes, logger), work, Adapter);
        while (true)
        {
            Update(job.Id, s => s with { State = EvaluationState.Running, PausedUntil = null, Reason = null });
            var outcome = await evaluator.RunAsync(job.Plan, progress => Update(job.Id, s => s with
            {
                Total = progress.Total, Done = progress.Done, Skipped = progress.Skipped, Failed = progress.Failed,
                InputTokens = progress.InputTokens, OutputTokens = progress.OutputTokens, CostUsd = progress.CostUsd,
                PlanUsage = progress.PlanUsage ?? s.PlanUsage, PlanUsageAtStart = s.PlanUsageAtStart ?? progress.PlanUsage, Current = progress.Current,
            }), ct);

            if (outcome.Finished)
            {
                Update(job.Id, s => s with { State = EvaluationState.Finished, Current = null });
                return;
            }

            // Paused for the plan's usage: wait for the window to reset (a minute's margin), then continue.
            var until = (outcome.PausedUntil ?? time.GetUtcNow().AddMinutes(30)).AddMinutes(1);
            Update(job.Id, s => s with
            {
                State = EvaluationState.Paused, PausedUntil = until, Reason = outcome.Reason, Current = null,
                PlanUsage = outcome.Progress.PlanUsage ?? s.PlanUsage,
            });
            var wait = until - time.GetUtcNow();
            if (wait > TimeSpan.Zero)
            {
                await Task.Delay(wait, time, ct);
            }
        }
    }

    /// <summary>A tool version's report cards, one per group it has runs in; null if the suite or the version has no results.</summary>
    public IReadOnlyList<VersionReport>? Reports(string suiteName, string toolId, string version)
    {
        if (LoadSuite(suiteName) is not { } loaded || !Evaluation.Reports.Versions(loaded.Suite).Contains((toolId, version)))
        {
            return null;
        }

        var (records, hash, ignored) = Evaluation.Reports.Load(loaded.Suite, toolId, version);
        return [.. Evaluation.Reports.Groups(records)
            .Select(g => Evaluation.Reports.Report(loaded.Suite, loaded.Cases, toolId, version, g, records, hash, ignored))];
    }

    /// <summary>B against A on the same cases of a group; null if the suite or either version has no results.</summary>
    public VersionComparison? Compare(string suiteName, (string ToolId, string Version) a, (string ToolId, string Version) b, string group)
    {
        if (LoadSuite(suiteName) is not { } loaded)
        {
            return null;
        }

        var versions = Evaluation.Reports.Versions(loaded.Suite);
        return versions.Contains(a) && versions.Contains(b) ? Evaluation.Reports.Compare(loaded.Suite, loaded.Cases, a, b, group) : null;
    }

    /// <summary>One case's planted bug and every run of it by a tool version, judged; null if there's no such case.</summary>
    public CaseDetail? Case(string suiteName, string caseId, string toolId, string version) =>
        LoadSuite(suiteName) is { } loaded && loaded.Cases.FirstOrDefault(c => c.CaseId == caseId) is { } c
            ? CaseDetails.For(loaded.Suite, c, toolId, version)
            : null;

    private (Suite Suite, IReadOnlyList<EvaluationCase> Cases)? LoadSuite(string name)
    {
        var path = SuitePath(name);
        if (name.Contains('/', StringComparison.Ordinal) || name.Contains('\\', StringComparison.Ordinal) || !File.Exists(path))
        {
            return null;
        }

        try
        {
            var suite = Suite.Load(path);
            return (suite, suite.LoadCases());
        }
        catch (EvaluationException ex)
        {
            logger.LogWarning("Couldn't load the suite {Suite}: {Problem}", name, ex.Message);
            return null;
        }
    }

    private string SuitePath(string name) => Path.Combine(benchmark.Directory, "suites", $"{name}.yaml");

    private void Update(Guid id, Func<EvaluationStatus, EvaluationStatus> change)
    {
        if (_statuses.TryGetValue(id, out var status))
        {
            _statuses[id] = change(status) with { UpdatedAt = time.GetUtcNow() };
        }
    }

    private static PublishException Refused(string message, string? field = null) =>
        new(message, field is null ? [] : [new ValidationError(field, message)]);
}

/// <summary>Where the <c>benchmark/</c> folder is: <c>Benchmark:Directory</c>, or found by walking up from the API's folder.</summary>
public sealed class BenchmarkLocation(IConfiguration configuration, IHostEnvironment environment)
{
    public string Directory { get; } = configuration["Benchmark:Directory"] is { Length: > 0 } configured
        ? Path.GetFullPath(configured)
        : Find(environment.ContentRootPath);

    private static string Find(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "benchmark");
            if (System.IO.Directory.Exists(Path.Combine(candidate, "suites")))
            {
                return candidate;
            }
        }

        return Path.Combine(start, "benchmark");
    }
}
