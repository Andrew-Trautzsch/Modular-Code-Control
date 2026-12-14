using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Pipelines;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.Runner.Context;
using Mcc.Runner.Inputs;
using Mcc.Runner.Outputs;
using Mcc.Runner.Workspace;

namespace Mcc.Runner.Execution;

public sealed record RunRequest
{
    public required Pipeline Pipeline { get; init; }

    /// <summary>The run's id, when the caller needs it before the run starts (e.g. the dashboard). Null: a new one.</summary>
    public Guid? RunId { get; init; }

    public RunMode Mode { get; init; } = RunMode.Local;

    /// <summary>
    /// The folder to run in: any directory inside the repository. Pipelines that don't use a code change can also run
    /// in a folder that isn't a repository.
    /// </summary>
    public required string RepositoryPath { get; init; }

    /// <summary>What to compare against. <c>HEAD</c> = uncommitted changes only; <c>main</c> = everything since the branch point.</summary>
    public string BaseRef { get; init; } = "HEAD";

    /// <summary>What the person running the pipeline asks for, given to tools whose inputs include <c>task</c>.</summary>
    public string? Task { get; init; }

    /// <summary>The pull request's GitHub data, for tools with <c>github:</c> inputs. Null when the run isn't for a pull request.</summary>
    public IGitHubDataSource? GitHub { get; init; }

    /// <summary>What started the run, e.g. <c>manual</c> or <c>pull_request.opened</c>.</summary>
    public string Trigger { get; init; } = "manual";

    public string? Actor { get; init; }

    /// <summary>Content hash of the pipeline's file (<c>InstanceConfigHash</c>), recorded with the run when known.</summary>
    public string? InstanceHash { get; init; }

    /// <summary>The pull request the run is for, when it is for one (recorded with the run).</summary>
    public int? PullRequest { get; init; }
}

public sealed record RunResult
{
    public required Guid RunId { get; init; }

    public required RunStatus Status { get; init; }

    /// <summary>Why the run failed, when <see cref="Status"/> is <see cref="RunStatus.Failed"/>.</summary>
    public string? Error { get; init; }

    /// <summary>The folder and code change the run worked on (no change when the pipeline doesn't use one).</summary>
    public ChangeContext? Change { get; init; }

    public IReadOnlyList<ToolRunResult> ToolRuns { get; init; } = [];

    public IReadOnlyList<SkippedTool> Skipped { get; init; } = [];

    public IReadOnlyList<Finding> Findings { get; init; } = [];

    /// <summary>What the run was allowed to publish (computed in every mode, published only in repo mode).</summary>
    public OutputPlan OutputPlan { get; init; } = OutputPlan.Empty;

    /// <summary>What was actually published, e.g. PR comments.</summary>
    public IReadOnlyList<ExecutedOutput> Outputs { get; init; } = [];

    /// <summary>Outputs that failed to publish. Any makes the run partial.</summary>
    public IReadOnlyList<string> OutputErrors { get; init; } = [];

    public Usage? Usage { get; init; }

    /// <summary>What the run changed in its workspace; null when none of its tools could change files, or outside git.</summary>
    public RunChangeSet? Changes { get; init; }

    /// <summary>Why the run's changes weren't (fully) recorded, if something went wrong with git partway through.</summary>
    public string? ChangesProblem { get; init; }

    public required long DurationMs { get; init; }
}

/// <summary>One tool's agent run within a pipeline run.</summary>
public sealed record ToolRunResult
{
    public required Guid ToolRunId { get; init; }

    public required ToolVersionRef Tool { get; init; }

    /// <summary>The car the tool ran in.</summary>
    public required string Car { get; init; }

    /// <summary>The step within the car, counting from 1.</summary>
    public required int Step { get; init; }

    /// <summary>How the tool got work from the step before it.</summary>
    public required Relation Relation { get; init; }

    public required ToolExitStatus ExitStatus { get; init; }

    public required bool ValidOutput { get; init; }

    /// <summary>Adapter error and/or validation errors.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    public OutputFormat OutputFormat { get; init; }

    /// <summary>The tool's final answer: text, or the JSON for structured formats. Null if it returned nothing.</summary>
    public string? Output { get; init; }

    public int FindingCount { get; init; }

    public Verdict? Verdict { get; init; }

    /// <summary>A verdict's explanation.</summary>
    public string? VerdictReason { get; init; }

    public IReadOnlyList<ToolAbility> Abilities { get; init; } = [];

    /// <summary>The agent session this run used; a later tool can continue it, and a person can open it.</summary>
    public string? SessionId { get; init; }

    /// <summary>Tools the agent tried to use but wasn't allowed to.</summary>
    public IReadOnlyList<string> DeniedTools { get; init; } = [];

    /// <summary>Files changed during the tool's step, for tools that can change files; null when not recorded.</summary>
    public IReadOnlyList<FileChange>? ChangedFiles { get; init; }

    /// <summary>True when <see cref="ChangedFiles"/> are the combined changes of several tools that ran at once.</summary>
    public bool ChangesShared { get; init; }

    public Usage? Usage { get; init; }

    public string? Model { get; init; }

    /// <summary>The subscription plan's usage after this tool ran, if the runtime reports it.</summary>
    public PlanUsage? PlanUsage { get; init; }

    /// <summary>The agent runtime's version, if it reports it.</summary>
    public string? RuntimeVersion { get; init; }

    public required long DurationMs { get; init; }

    public bool Succeeded => ExitStatus == ToolExitStatus.Ok && ValidOutput;
}

/// <param name="Car">The car the tool is in.</param>
/// <param name="Step">The step within the car, counting from 1.</param>
public sealed record SkippedTool(ToolVersionRef Tool, string Car, int Step, SkipReason Reason, string Detail);
