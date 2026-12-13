using System.Diagnostics;
using Json.Schema;
using Mcc.Adapters;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Instances;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.Runner.Context;
using Mcc.Runner.Git;
using Mcc.Runner.Outputs;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;

namespace Mcc.Runner.Execution;

/// <summary>
/// Runs an instance: reads the change from git, resolves tools, applies <c>when</c> conditions, runs stages through
/// the adapter, validates output, attributes findings, publishes approved outputs (repo mode only), and records
/// telemetry for every step. Behavior lives in the tools; this class only orchestrates.
/// </summary>
/// <param name="publisher">Where approved outputs go (e.g. GitHub). Without one, outputs are planned but not published.</param>
public sealed class PipelineRunner(IToolSource tools, AdapterRegistry adapters, ITelemetrySink telemetry, IOutputPublisher? publisher = null)
{
    /// <summary>Tool inputs the runner can currently provide. <c>task</c> and GitHub data come with the v2 runner (ADR-0008).</summary>
    private static readonly HashSet<string> SupportedInputs = [ToolInputs.Change, ToolInputs.Files];

    public async Task<RunResult> RunAsync(RunRequest request, CancellationToken cancellationToken = default)
    {
        var runId = Guid.CreateVersion7();
        var stopwatch = Stopwatch.StartNew();
        var instance = request.Instance;
        var events = new RunTelemetry(telemetry, instance.Name, runId, request.Mode) { InstanceHash = request.InstanceHash, PullRequest = request.PullRequest };

        // 1. Config, mode, adapter.
        var configErrors = InstanceConfigParser.Validate(instance).Errors;
        if (configErrors.Count > 0)
        {
            return await FailAsync($"instance config is invalid: {string.Join("; ", configErrors)}");
        }

        if (!instance.Modes.Contains(request.Mode))
        {
            return await FailAsync($"instance '{instance.Name}' does not allow {request.Mode.ToString().ToLowerInvariant()} mode");
        }

        var adapter = adapters.Find(instance.Adapter);
        if (adapter is null)
        {
            return await FailAsync($"adapter '{instance.Adapter}' is not available (available: {string.Join(", ", adapters.Names)})");
        }

        // 2. The change under review.
        ChangeContext change;
        try
        {
            change = await ChangeContextBuilder.BuildAsync(request.RepositoryPath, request.BaseRef, cancellationToken);
        }
        catch (GitException ex)
        {
            return await FailAsync(ex.Message);
        }

        events.Repo = change.Repository;
        events.CommitSha = change.CommitSha;

        // 3. Exact tool versions. Any problem fails the run before anything executes.
        var resolved = new Dictionary<string, ToolPackage>(StringComparer.Ordinal);
        var resolveErrors = new List<string>();
        foreach (var stageTool in instance.Stages.SelectMany(s => s.Tools))
        {
            var key = Key(stageTool);
            if (resolved.ContainsKey(key))
            {
                continue;
            }

            var result = await tools.ResolveAsync(stageTool.Id, stageTool.Version, cancellationToken);
            if (result.IsValid)
            {
                resolved[key] = result.Package;
            }
            else
            {
                resolveErrors.AddRange(result.Errors.Select(e => $"{stageTool.Id}: {e}"));
            }
        }

        if (resolveErrors.Count > 0)
        {
            return await FailAsync($"could not load tools: {string.Join("; ", resolveErrors)}", change, [.. resolved.Values.Select(t => t.Ref)]);
        }

        await events.RunStartedAsync(request.Trigger, request.Actor, adapter.Name, instance.Model, change.BaseRef,
            [.. resolved.Values.Select(t => t.Ref)], cancellationToken);
        foreach (var tool in resolved.Values)
        {
            await events.SnapshotIfNewAsync(tool, cancellationToken);
        }

        // 4–7. Stages run in order; tools within a parallel stage run at the same time.
        var instructions = resolved.Values.ToDictionary(t => t.ContentHash, PromptBuilder.BuildInstructions);
        var input = PromptBuilder.BuildInput(change);
        var schemas = resolved.Values.ToDictionary(t => t.ContentHash, BuildSchema);
        var findingFactory = new FindingFactory(change);

        var toolRuns = new List<ToolRunResult>();
        var skipped = new List<SkippedTool>();
        var findings = new List<Finding>();

        foreach (var stage in instance.Stages)
        {
            var toRun = new List<ToolPackage>();
            foreach (var stageTool in stage.Tools)
            {
                var tool = resolved[Key(stageTool)];
                var skip = WhySkipped(stageTool, tool, change, instance.Budget, toolRuns, out var reason);
                if (skip is null)
                {
                    toRun.Add(tool);
                    continue;
                }

                var skippedTool = new SkippedTool(tool.Ref, stage.Name, reason, skip);
                skipped.Add(skippedTool);
                await events.ToolSkippedAsync(skippedTool, cancellationToken);
            }

            async Task<(ToolRunResult Run, IReadOnlyList<Finding> Findings)> RunOne(ToolPackage tool) =>
                await RunToolAsync(tool, stage.Name, adapter, instance.Model, instructions[tool.ContentHash], input,
                    schemas[tool.ContentHash], change, findingFactory, runId, events, cancellationToken);

            var outcomes = new List<(ToolRunResult Run, IReadOnlyList<Finding> Findings)>();
            if (stage.Parallel)
            {
                outcomes.AddRange(await Task.WhenAll(toRun.Select(RunOne)));
            }
            else
            {
                foreach (var tool in toRun)
                {
                    // Sequential stages re-check the budget before each tool.
                    if (BudgetExceeded(instance.Budget, toolRuns.Concat(outcomes.Select(o => o.Run))) is { } budgetDetail)
                    {
                        var skippedTool = new SkippedTool(tool.Ref, stage.Name, SkipReason.Budget, budgetDetail);
                        skipped.Add(skippedTool);
                        await events.ToolSkippedAsync(skippedTool, cancellationToken);
                        continue;
                    }

                    outcomes.Add(await RunOne(tool));
                }
            }

            toolRuns.AddRange(outcomes.Select(o => o.Run));
            findings.AddRange(outcomes.SelectMany(o => o.Findings));
        }

        // 8. Approved outputs: only what both the tool and the instance allow, and only in repo mode.
        var toolsByHash = resolved.Values.ToDictionary(t => t.ContentHash);
        var plan = OutputPlanner.Plan(instance.Outputs, toolRuns.Select(r => (r, toolsByHash[r.Tool.ContentHash])), findings);
        var published = PublishResult.Empty;
        if (request.Mode == RunMode.Repo && publisher is not null && !plan.IsEmpty)
        {
            published = await PublishAsync(publisher, new PublishRequest(runId, instance.Name, change, plan), cancellationToken);
            foreach (var output in published.Executed)
            {
                await events.OutputExecutedAsync(output, cancellationToken);
            }
        }

        // 10. Wrap up.
        var usage = Usage.Sum([.. toolRuns.Select(r => r.Usage)]);
        var status = toolRuns.All(r => r.Succeeded) && published.Errors.Count == 0 ? RunStatus.Succeeded : RunStatus.Partial;
        var error = published.Errors.Count > 0 ? $"some outputs were not published: {string.Join("; ", published.Errors)}" : null;
        await events.RunCompletedAsync(status, stopwatch.ElapsedMilliseconds, usage, error, cancellationToken);

        return new RunResult
        {
            RunId = runId,
            Status = status,
            Change = change,
            ToolRuns = toolRuns,
            Skipped = skipped,
            Findings = findings,
            OutputPlan = plan,
            Outputs = published.Executed,
            OutputErrors = published.Errors,
            Usage = usage,
            DurationMs = stopwatch.ElapsedMilliseconds,
        };

        async Task<RunResult> FailAsync(string error, ChangeContext? context = null, IReadOnlyList<ToolVersionRef>? resolvedTools = null)
        {
            await events.RunStartedAsync(request.Trigger, request.Actor, instance.Adapter, instance.Model, request.BaseRef,
                resolvedTools ?? [], cancellationToken);
            await events.RunCompletedAsync(RunStatus.Failed, stopwatch.ElapsedMilliseconds, null, error, cancellationToken);
            return new RunResult { RunId = runId, Status = RunStatus.Failed, Error = error, Change = context, DurationMs = stopwatch.ElapsedMilliseconds };
        }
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

    private static async Task<(ToolRunResult Run, IReadOnlyList<Finding> Findings)> RunToolAsync(
        ToolPackage tool, string stage, IAgentAdapter adapter, string model, string instructions, string input,
        JsonSchema? schema, ChangeContext change, FindingFactory findingFactory, Guid runId, RunTelemetry events,
        CancellationToken cancellationToken)
    {
        var toolRunId = Guid.CreateVersion7();
        var budget = tool.Manifest.Budget;

        var agentResult = await adapter.RunAsync(new AgentRequest
        {
            ToolId = tool.Id,
            Instructions = instructions,
            Input = input,
            WorkingDirectory = change.RepositoryRoot,
            Abilities = tool.Manifest.Abilities,
            SessionId = toolRunId, // the tool run's ID is also its Claude session's, so each run links to its session
            OutputSchema = tool.OutputSchemaText,
            Model = model,
            MaxTurns = budget?.MaxTurns,
            Timeout = budget?.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
        }, cancellationToken);

        var validated = agentResult.ExitStatus == ToolExitStatus.Ok
            ? OutputValidator.Validate(tool, agentResult, schema)
            : ValidatedOutput.Invalid(agentResult.Error ?? $"agent run ended with {agentResult.ExitStatus}");

        var findings = validated.IsValid ? findingFactory.Create(validated.Findings, runId, toolRunId, tool.Ref) : [];

        var run = new ToolRunResult
        {
            ToolRunId = toolRunId,
            Tool = tool.Ref,
            Stage = stage,
            ExitStatus = agentResult.ExitStatus,
            ValidOutput = validated.IsValid,
            Errors = validated.Errors,
            FindingCount = findings.Count,
            Verdict = validated.Verdict,
            VerdictReason = validated.Reason,
            Usage = agentResult.Usage,
            Model = agentResult.Model,
            DurationMs = agentResult.DurationMs,
        };

        await events.ToolCompletedAsync(run, cancellationToken);
        foreach (var finding in findings)
        {
            await events.FindingCreatedAsync(finding, cancellationToken);
        }

        return (run, findings);
    }

    /// <returns>Null if the tool should run; otherwise the reason (and <paramref name="reason"/>) it is skipped.</returns>
    private static string? WhySkipped(StageTool stageTool, ToolPackage tool, ChangeContext change, InstanceBudget? budget,
        IEnumerable<ToolRunResult> completed, out SkipReason reason)
    {
        reason = SkipReason.Condition;
        if (!change.HasChanges)
        {
            return $"no changes compared to {change.BaseRef}";
        }

        var missing = tool.Manifest.Inputs.Where(i => !SupportedInputs.Contains(i)).ToList();
        if (missing.Count > 0)
        {
            reason = SkipReason.MissingInput;
            return $"needs input the runner can't provide yet: {string.Join(", ", missing)}";
        }

        if (ToolConditions.WhySkipped(stageTool.When, change) is { } conditionDetail)
        {
            return conditionDetail;
        }

        reason = SkipReason.Budget;
        return BudgetExceeded(budget, completed);
    }

    /// <summary>Only enforceable when every completed run reported its cost.</summary>
    private static string? BudgetExceeded(InstanceBudget? budget, IEnumerable<ToolRunResult> completed)
    {
        if (budget?.MaxCostUsd is not { } max)
        {
            return null;
        }

        var spent = Usage.Sum([.. completed.Select(r => r.Usage)])?.CostUsd;
        return spent >= max ? $"spent ${spent:0.####} of the ${max:0.##} budget" : null;
    }

    private static JsonSchema? BuildSchema(ToolPackage tool) =>
        tool.OutputSchemaText is { } text && OutputSchema.TryBuild(text, out var schema, out _) ? schema : null;

    private static string Key(StageTool stageTool) => $"{stageTool.Id}@{stageTool.Version}";
}
