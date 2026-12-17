using System.Diagnostics;
using Json.Schema;
using Mcc.Adapters;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Pipelines;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.Runner.Context;
using Mcc.Runner.Git;
using Mcc.Runner.Outputs;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;
using Mcc.Runner.Workspace;

namespace Mcc.Runner.Execution;

/// <summary>
/// Runs a pipeline (format v2, ADR-0008). It reads the run's input (task, code change, GitHub data), resolves every
/// tool and track, then runs the cars in order. Inside a car, steps run in order; a step's tools run at the same time,
/// and the next step starts only when every one of them has finished. Each tool continues the previous tool's agent
/// session, gets the previous step's output piped in, or starts fresh. Outputs are checked against each tool's format,
/// findings attributed, approved outputs published (repo mode only), and everything recorded in telemetry. Behavior
/// lives in the tools; this class only orchestrates.
/// </summary>
/// <param name="publisher">Where approved outputs go (e.g. GitHub). Without one, outputs are planned but not published.</param>
public sealed class PipelineRunner(IToolSource tools, AdapterRegistry adapters, ITelemetrySink telemetry, IOutputPublisher? publisher = null)
{
    public async Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken = default)
    {
        var runId = request.RunId ?? Guid.CreateVersion7();
        var startedAt = DateTimeOffset.UtcNow;
        var stopwatch = Stopwatch.StartNew();
        var pipeline = request.Pipeline;
        var task = string.IsNullOrWhiteSpace(request.Task) ? null : request.Task.Trim();
        var events = new RunTelemetry(telemetry, pipeline.Name, runId, request.Mode)
        {
            InstanceHash = request.InstanceHash, PullRequest = request.PullRequest, Task = task,
        };

        // 1. Mode, adapter, task.
        if (!pipeline.Modes.Contains(request.Mode))
        {
            return await FailAsync($"pipeline '{pipeline.Name}' does not allow {request.Mode.ToString().ToLowerInvariant()} mode");
        }

        var adapter = adapters.Find(pipeline.Adapter);
        if (adapter is null)
        {
            return await FailAsync($"adapter '{pipeline.Adapter}' is not available (available: {string.Join(", ", adapters.Names)})");
        }

        if (pipeline.Input.Task == InputNeed.Required && task is null)
        {
            return await FailAsync($"pipeline '{pipeline.Name}' needs a task: say what it should do with --task");
        }

        if (pipeline.Input.Task == InputNeed.None && task is not null)
        {
            return await FailAsync($"pipeline '{pipeline.Name}' doesn't take a task (its input.task is none)");
        }

        // 2. The folder to work in, and the code change.
        ChangeContext change;
        try
        {
            change = await ReadChangeAsync(pipeline.Input.Change, request, cancellationToken);
        }
        catch (GitException ex)
        {
            return await FailAsync(ex.Message);
        }

        events.Repo = change.Repository;
        events.CommitSha = change.CommitSha;

        // 3. Exact versions of every tool and track. Any problem fails the run before anything executes.
        var resolved = new Dictionary<ToolReference, ToolPackage>();
        var resolveErrors = new List<string>();
        foreach (var reference in pipeline.AllReferences)
        {
            var result = await tools.ResolveAsync(reference.Id, reference.Version, cancellationToken);
            if (result.IsValid)
            {
                resolved[reference] = result.Package;
            }
            else
            {
                resolveErrors.AddRange(result.Errors.Select(e => $"{reference.Id}: {e}"));
                if (reference.Id == Pipeline.DefaultTrack.Id)
                {
                    resolveErrors.Add($"{reference.Id} is MCC's default track, used when a pipeline doesn't set `track:`; copy it from MCC's tools/ folder, or set `track: none`");
                }
            }
        }

        var packages = resolved.Values.DistinctBy(t => t.ContentHash).ToList();
        if (resolveErrors.Count > 0)
        {
            return await FailAsync($"could not load tools: {string.Join("; ", resolveErrors)}", change, [.. packages.Select(t => t.Ref)]);
        }

        // Where the agents work, and the snapshots that record what they change (only if a tool can change files).
        var writes = pipeline.AllTools.Any(t => CanWrite(resolved[t.Tool].Manifest.Abilities));
        RunWorkspace workspace;
        try
        {
            workspace = await RunWorkspace.PrepareAsync(pipeline.Workspace, change.RepositoryRoot, writes, cancellationToken);
        }
        catch (GitException ex)
        {
            return await FailAsync(ex.Message, change, [.. packages.Select(t => t.Ref)]);
        }

        await using var _ = workspace;
        change = change with { RepositoryRoot = workspace.Folder };

        await events.RunStartedAsync(request.Trigger, request.Actor, adapter.Name, pipeline.Model, change.IsCompared ? change.BaseRef : null,
            [.. packages.Select(t => t.Ref)], cancellationToken);
        foreach (var tool in packages)
        {
            await events.SnapshotIfNewAsync(tool, cancellationToken);
        }

        // 4. The cars.
        var train = new Train(request, task, change, adapter, resolved, events, runId, workspace);
        await train.RunAsync(cancellationToken);

        var changes = await workspace.FinishAsync(runId, pipeline.Name, startedAt, cancellationToken);
        if (changes is not null)
        {
            await events.RunChangesAsync(changes, cancellationToken);
        }

        // 5. Approved outputs: only what the tool's format and the pipeline allow, and only in repo mode.
        var toolsByHash = packages.ToDictionary(t => t.ContentHash);
        var plan = OutputPlanner.Plan(pipeline.Outputs, train.ToolRuns.Select(r => (r, toolsByHash[r.Tool.ContentHash])), train.Findings);
        var published = PublishResult.Empty;
        if (request.Mode == RunMode.Repo && publisher is not null && !plan.IsEmpty)
        {
            published = await PublishAsync(publisher, new PublishRequest(runId, pipeline.Name, change, plan), cancellationToken);
            foreach (var output in published.Executed)
            {
                await events.OutputExecutedAsync(output, cancellationToken);
            }
        }

        // 6. Wrap up.
        var usage = Usage.Sum([.. train.ToolRuns.Select(r => r.Usage)]);
        var status = train.ToolRuns.All(r => r.Succeeded) && published.Errors.Count == 0 ? RunStatus.Succeeded : RunStatus.Partial;
        var error = published.Errors.Count > 0 ? $"some outputs were not published: {string.Join("; ", published.Errors)}" : null;
        await events.RunCompletedAsync(status, stopwatch.ElapsedMilliseconds, usage, error, cancellationToken);

        return new RunResult
        {
            RunId = runId,
            Status = status,
            Change = change,
            ToolRuns = train.ToolRuns,
            Skipped = train.Skipped,
            Findings = train.Findings,
            OutputPlan = plan,
            Outputs = published.Executed,
            OutputErrors = published.Errors,
            Usage = usage,
            Changes = changes,
            ChangesProblem = workspace.Problem,
            DurationMs = stopwatch.ElapsedMilliseconds,
        };

        async Task<RunResult> FailAsync(string error, ChangeContext? context = null, IReadOnlyList<ToolVersionRef>? resolvedTools = null)
        {
            await events.RunStartedAsync(request.Trigger, request.Actor, pipeline.Adapter, pipeline.Model,
                context is { IsCompared: true } ? context.BaseRef : null, resolvedTools ?? [], cancellationToken);
            await events.RunCompletedAsync(RunStatus.Failed, stopwatch.ElapsedMilliseconds, null, error, cancellationToken);
            return new RunResult { RunId = runId, Status = RunStatus.Failed, Error = error, Change = context, DurationMs = stopwatch.ElapsedMilliseconds };
        }
    }

    /// <summary>
    /// The change, as the pipeline's <c>input.change</c> asks: never read for <c>none</c>; for <c>optional</c>, only
    /// inside a git repository (any other folder runs without one); <c>required</c> needs a repository.
    /// </summary>
    private static async Task<ChangeContext> ReadChangeAsync(InputNeed need, RunRequest request, CancellationToken ct)
    {
        if (need == InputNeed.None)
        {
            return await ChangeContextBuilder.WithoutChangeAsync(request.RepositoryPath, ct);
        }

        if (await ChangeContextBuilder.FindRootAsync(request.RepositoryPath, ct) is null)
        {
            return need == InputNeed.Optional
                ? await ChangeContextBuilder.WithoutChangeAsync(request.RepositoryPath, ct)
                : throw new GitException($"'{request.RepositoryPath}' isn't inside a git repository, and pipeline '{request.Pipeline.Name}' needs a code change");
        }

        return await ChangeContextBuilder.BuildAsync(request.RepositoryPath, request.BaseRef, ct);
    }

    /// <summary>A publisher that throws (a bug, an outage) loses that run's outputs but never the run's telemetry.</summary>
    private static async Task<PublishResult> PublishAsync(IOutputPublisher publisher, PublishRequest request, CancellationToken cancellationToken)
    {
        try
        {
            return await publisher.PublishAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new PublishResult([], [$"publishing failed: {ex.Message}"]);
        }
    }

    /// <summary>Whether a tool can change files: directly (edit), or through commands (run).</summary>
    private static bool CanWrite(IReadOnlyCollection<ToolAbility> abilities) => abilities.Contains(ToolAbility.Edit) || abilities.Contains(ToolAbility.Run);

    private static JsonSchema? BuildSchema(ToolPackage tool) =>
        tool.OutputSchemaText is { } text && OutputSchema.TryBuild(text, out var schema, out _) ? schema : null;

    /// <summary>A tool that is ready to run: its agent request, prepared before the step starts.</summary>
    private sealed record PlannedTool(StepTool Entry, ToolPackage Tool, Guid ToolRunId, AgentRequest Request);

    /// <summary>Why a tool won't run.</summary>
    private sealed record Skip(SkipReason Reason, string Detail);

    /// <summary>One run through the cars: what has run so far, and what the next tools take from it.</summary>
    private sealed class Train(
        RunRequest request, string? task, ChangeContext change, IAgentAdapter adapter,
        IReadOnlyDictionary<ToolReference, ToolPackage> resolved, RunTelemetry events, Guid runId, RunWorkspace workspace)
    {
        private readonly Pipeline _pipeline = request.Pipeline;
        private readonly Dictionary<string, JsonSchema?> _schemas = resolved.Values.DistinctBy(t => t.ContentHash).ToDictionary(t => t.ContentHash, BuildSchema);

        // GitHub data is fetched once per run, the first time a tool asks for it.
        private readonly Dictionary<string, (string? Text, string? Error)> _github = new(StringComparer.Ordinal);

        public List<ToolRunResult> ToolRuns { get; } = [];

        public List<SkippedTool> Skipped { get; } = [];

        public List<Finding> Findings { get; } = [];

        public async Task RunAsync(CancellationToken ct)
        {
            var noChange = _pipeline.Input.Change == InputNeed.Required && !change.HasChanges
                ? $"the pipeline needs a code change, and {NoChange()}"
                : null;

            // The tool runs of the last step where anything ran: what `continue` and `pipe` take from. A step whose
            // tools were all skipped is passed over, so the next step takes from the one before it.
            IReadOnlyList<ToolRunResult> lastRan = [];
            Car? previousCar = null;
            string? previousCarProblem = null;

            foreach (var car in _pipeline.Cars)
            {
                // A failure skips the rest of its car, and the next car too if it continues or pipes from it.
                var problem = car.After != Relation.Independent && previousCarProblem is not null
                    ? $"car '{previousCar!.Name}' didn't finish ({previousCarProblem})"
                    : null;
                if (car.After == Relation.Independent)
                {
                    lastRan = [];
                }

                var tracks = Tracks(car);
                for (var index = 0; index < car.Steps.Count; index++)
                {
                    var step = car.Steps[index];
                    var number = index + 1;
                    if (problem is not null)
                    {
                        await SkipStepAsync(car, number, step, new Skip(SkipReason.EarlierStepFailed, problem), ct);
                        continue;
                    }

                    if (BudgetExceeded() is { } spent)
                    {
                        await SkipStepAsync(car, number, step, new Skip(SkipReason.Budget, spent), ct);
                        continue;
                    }

                    var planned = new List<PlannedTool>();
                    foreach (var entry in step.Tools)
                    {
                        var tool = resolved[entry.Tool];
                        var (plan, skip) = await PrepareAsync(entry, tool, tracks, lastRan, noChange, ct);
                        if (skip is not null)
                        {
                            await SkipAsync(new SkippedTool(tool.Ref, car.Name, number, skip.Reason, skip.Detail), ct);
                            continue;
                        }

                        planned.Add(plan!);
                    }

                    // Every tool in the step starts now; the next step waits for all of them. Findings are read from
                    // disk per step, since earlier steps may have changed files.
                    // A tool that can change files reports once the step's snapshot says what changed.
                    var findingFactory = new FindingFactory(change);
                    var outcomes = await Task.WhenAll(planned.Select(p =>
                        RunToolAsync(p, car.Name, number, findingFactory, report: !(workspace.Records && CanWrite(p.Tool.Manifest.Abilities)), ct)));
                    var runs = outcomes.Select(o => o.Run).ToList();
                    var writers = runs.Count(r => CanWrite(r.Abilities));
                    if (writers > 0 && workspace.Records)
                    {
                        var changed = await workspace.StepDoneAsync(ct) ?? [];
                        runs = [.. runs.Select(r => CanWrite(r.Abilities) ? r with { ChangedFiles = changed, ChangesShared = writers > 1 } : r)];
                        foreach (var (run, findings) in runs.Zip(outcomes.Select(o => o.Findings)).Where(o => CanWrite(o.First.Abilities)))
                        {
                            await ReportAsync(run, findings, ct);
                        }
                    }

                    ToolRuns.AddRange(runs);
                    Findings.AddRange(outcomes.SelectMany(o => o.Findings));

                    if (runs.FirstOrDefault(r => !r.Succeeded) is { } failed)
                    {
                        problem = $"{failed.Tool.ToolId} in step {number} {Failure(failed)}";
                    }

                    if (runs.Count > 0)
                    {
                        lastRan = runs;
                    }
                }

                previousCar = car;
                previousCarProblem = problem;
            }
        }

        /// <summary>The agent request for a tool, or why it won't run.</summary>
        private async Task<(PlannedTool? Plan, Skip? Skip)> PrepareAsync(
            StepTool entry, ToolPackage tool, IReadOnlyList<ToolPackage> tracks, IReadOnlyList<ToolRunResult> lastRan, string? noChange,
            CancellationToken ct)
        {
            if (noChange is not null)
            {
                return (null, new Skip(SkipReason.MissingInput, noChange));
            }

            // Inputs the run doesn't have.
            var inputs = tool.Manifest.Inputs;
            var githubKinds = inputs.Where(i => i.StartsWith(ToolInputs.GitHubPrefix, StringComparison.Ordinal))
                .Select(i => i[ToolInputs.GitHubPrefix.Length..]).ToList();
            if (inputs.Contains(ToolInputs.Task) && task is null)
            {
                return (null, new Skip(SkipReason.MissingInput, "needs a task, and this run has none (pass one with --task)"));
            }

            if ((inputs.Contains(ToolInputs.Change) || inputs.Contains(ToolInputs.Files)) && !change.HasChanges)
            {
                return (null, new Skip(SkipReason.MissingInput, $"needs the code change, and {NoChange()}"));
            }

            if (githubKinds.Count > 0 && request.GitHub is null)
            {
                return (null, new Skip(SkipReason.MissingInput,
                    $"needs GitHub data ({string.Join(", ", githubKinds.Select(k => ToolInputs.GitHubPrefix + k))}), and this run isn't for a pull request (pass --pr)"));
            }

            // `when` only applies when there is a change to match it against.
            if (change.HasChanges && ToolConditions.WhySkipped(entry.When, change) is { } conditionDetail)
            {
                return (null, new Skip(SkipReason.Condition, conditionDetail));
            }

            // What the relation takes from the step before.
            Guid? resumeSession = null;
            IReadOnlyList<PipedOutput> piped = [];
            if (entry.After == Relation.Continue)
            {
                if (lastRan.Count != 1)
                {
                    return (null, new Skip(SkipReason.NoEarlierResult, lastRan.Count == 0
                        ? "continues the step before it, but nothing ran there"
                        : "continues the step before it, but that step ran several tools, so there's no one session to continue"));
                }

                if (!Guid.TryParse(lastRan[0].SessionId, out var session))
                {
                    return (null, new Skip(SkipReason.NoEarlierResult, $"continues {lastRan[0].Tool.ToolId}, whose agent didn't report a session to continue"));
                }

                resumeSession = session;
            }
            else if (entry.After == Relation.Pipe)
            {
                if (lastRan.Count == 0)
                {
                    return (null, new Skip(SkipReason.NoEarlierResult, "pipes from the step before it, but nothing ran there"));
                }

                piped = [.. lastRan.Select(r => new PipedOutput(r.Tool.ToolId, r.OutputFormat, r.Output ?? "", r.ChangedFiles))];
            }

            // GitHub data, fetched by MCC; the agent never holds a token.
            var github = new List<(string Kind, string Text)>();
            foreach (var kind in githubKinds)
            {
                var (text, error) = await FetchGitHubAsync(kind, ct);
                if (error is not null)
                {
                    return (null, new Skip(SkipReason.MissingInput, $"couldn't fetch {ToolInputs.GitHubPrefix}{kind}: {error}"));
                }

                github.Add((kind, text!));
            }

            var input = new ToolInput
            {
                Task = inputs.Contains(ToolInputs.Task) ? task : null,
                Change = change,
                IncludeDiff = inputs.Contains(ToolInputs.Change),
                IncludeFiles = inputs.Contains(ToolInputs.Files),
                GitHub = github,
                PullRequest = request.GitHub?.PullRequest,
                Piped = piped,
            };

            var toolRunId = Guid.CreateVersion7();
            var budget = tool.Manifest.Budget;
            var agentRequest = new AgentRequest
            {
                ToolId = tool.Id,
                Instructions = PromptBuilder.BuildInstructions(tool, tracks),
                Input = PromptBuilder.BuildInput(input),
                WorkingDirectory = change.RepositoryRoot,
                Abilities = tool.Manifest.Abilities,
                Commands = tool.Manifest.Commands,

                // Every tool run has its own session, named after it. Continuing forks the earlier session, so each
                // session stays as its tool left it and can be opened on its own.
                SessionId = toolRunId,
                ResumeSessionId = resumeSession,
                ForkSession = resumeSession is not null,

                OutputSchema = tool.OutputSchemaText,

                // The pipeline's choice for this entry, then the tool's, then the pipeline's default. A continued
                // session keeps its model.
                Model = resumeSession is null ? entry.Model ?? tool.Manifest.Model ?? _pipeline.Model : null,
                MaxTurns = budget?.MaxTurns,
                Timeout = budget?.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
            };

            return (new PlannedTool(entry, tool, toolRunId, agentRequest), null);
        }

        private async Task<(ToolRunResult Run, IReadOnlyList<Finding> Findings)> RunToolAsync(
            PlannedTool plan, string car, int step, FindingFactory findingFactory, bool report, CancellationToken ct)
        {
            var tool = plan.Tool;
            var agentResult = await adapter.RunAsync(plan.Request, ct);

            var validated = agentResult.ExitStatus == ToolExitStatus.Ok
                ? OutputValidator.Validate(tool, agentResult, _schemas[tool.ContentHash])
                : ValidatedOutput.Invalid(agentResult.Error ?? $"agent run ended with {agentResult.ExitStatus}");

            var findings = validated.IsValid ? findingFactory.Create(validated.Findings, runId, plan.ToolRunId, tool.Ref) : [];
            var output = OutputValidator.OutputText(tool.Manifest.Output.Format, agentResult);

            var run = new ToolRunResult
            {
                ToolRunId = plan.ToolRunId,
                Tool = tool.Ref,
                Car = car,
                Step = step,
                Relation = plan.Entry.After,
                ExitStatus = agentResult.ExitStatus,
                ValidOutput = validated.IsValid,
                Errors = validated.Errors,
                OutputFormat = tool.Manifest.Output.Format,
                Output = string.IsNullOrWhiteSpace(output) ? null : output,
                FindingCount = findings.Count,
                Verdict = validated.Verdict,
                VerdictReason = validated.Reason,
                Abilities = tool.Manifest.Abilities,
                SessionId = agentResult.SessionId,
                DeniedTools = agentResult.DeniedTools,
                Usage = agentResult.Usage,
                Model = agentResult.Model,
                PlanUsage = agentResult.PlanUsage,
                RuntimeVersion = agentResult.RuntimeVersion,
                DurationMs = agentResult.DurationMs,
            };

            if (report)
            {
                await ReportAsync(run, findings, ct);
            }

            return (run, findings);
        }

        private async Task ReportAsync(ToolRunResult run, IReadOnlyList<Finding> findings, CancellationToken ct)
        {
            await events.ToolCompletedAsync(run, ct);
            foreach (var finding in findings)
            {
                await events.FindingCreatedAsync(finding, ct);
            }
        }

        private async Task<(string? Text, string? Error)> FetchGitHubAsync(string kind, CancellationToken ct)
        {
            if (!_github.TryGetValue(kind, out var fetched))
            {
                try
                {
                    fetched = (await request.GitHub!.FetchAsync(kind, ct), null);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    fetched = (null, ex.Message);
                }

                _github[kind] = fetched;
            }

            return fetched;
        }

        /// <summary>The tracks covering a car's tools: the pipeline's, then the car's own.</summary>
        private List<ToolPackage> Tracks(Car car) =>
            [.. new[] { _pipeline.Track, car.Track }.OfType<ToolReference>().Select(r => resolved[r]).DistinctBy(t => t.ContentHash)];

        private async Task SkipStepAsync(Car car, int number, Step step, Skip skip, CancellationToken ct)
        {
            foreach (var entry in step.Tools)
            {
                await SkipAsync(new SkippedTool(resolved[entry.Tool].Ref, car.Name, number, skip.Reason, skip.Detail), ct);
            }
        }

        private async Task SkipAsync(SkippedTool skipped, CancellationToken ct)
        {
            Skipped.Add(skipped);
            await events.ToolSkippedAsync(skipped, ct);
        }

        private string NoChange() =>
            change.IsCompared ? $"there are no changes compared to {change.BaseRef}"
            : _pipeline.Input.Change == InputNeed.None ? "the pipeline doesn't use one (input.change: none)"
            : $"{change.RepositoryRoot} isn't a git repository";

        /// <summary>Only enforceable when every completed run reported its cost.</summary>
        private string? BudgetExceeded()
        {
            if (_pipeline.Budget?.MaxCostUsd is not { } max || ToolRuns.Count == 0)
            {
                return null;
            }

            var spent = Usage.Sum([.. ToolRuns.Select(r => r.Usage)])?.CostUsd;
            return spent >= max ? $"spent ${spent:0.####} of the ${max:0.##} budget" : null;
        }

        private static string Failure(ToolRunResult run) => run.ExitStatus switch
        {
            ToolExitStatus.Ok => "returned invalid output",
            ToolExitStatus.Timeout => "timed out",
            _ => "failed",
        };
    }
}
