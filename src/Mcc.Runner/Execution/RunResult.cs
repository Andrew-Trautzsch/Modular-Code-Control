using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Instances;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.Runner.Context;
using Mcc.Runner.Outputs;

namespace Mcc.Runner.Execution;

public sealed record RunRequest
{
    public required InstanceConfig Instance { get; init; }

    public RunMode Mode { get; init; } = RunMode.Local;

    /// <summary>Any directory inside the repository to review.</summary>
    public required string RepositoryPath { get; init; }

    /// <summary>What to compare against. <c>HEAD</c> = uncommitted changes only; <c>main</c> = everything since the branch point.</summary>
    public string BaseRef { get; init; } = "HEAD";

    /// <summary>What started the run, e.g. <c>manual</c> or <c>pull_request.opened</c>.</summary>
    public string Trigger { get; init; } = "manual";

    public string? Actor { get; init; }

    /// <summary>Content hash of the instance config's file (<c>InstanceConfigHash</c>), recorded with the run when known.</summary>
    public string? InstanceHash { get; init; }

    /// <summary>The pull request being reviewed, when the run is for one (recorded with the run).</summary>
    public int? PullRequest { get; init; }
}

public sealed record RunResult
{
    public required Guid RunId { get; init; }

    public required RunStatus Status { get; init; }

    /// <summary>Why the run failed, when <see cref="Status"/> is <see cref="RunStatus.Failed"/>.</summary>
    public string? Error { get; init; }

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

    public required long DurationMs { get; init; }
}

public sealed record ToolRunResult
{
    public required Guid ToolRunId { get; init; }

    public required ToolVersionRef Tool { get; init; }

    public required string Stage { get; init; }

    public required ToolExitStatus ExitStatus { get; init; }

    public required bool ValidOutput { get; init; }

    /// <summary>Adapter error and/or validation errors.</summary>
    public IReadOnlyList<string> Errors { get; init; } = [];

    public int FindingCount { get; init; }

    public Verdict? Verdict { get; init; }

    /// <summary>A gate's explanation of its verdict.</summary>
    public string? VerdictReason { get; init; }

    public Usage? Usage { get; init; }

    public string? Model { get; init; }

    public required long DurationMs { get; init; }

    public bool Succeeded => ExitStatus == ToolExitStatus.Ok && ValidOutput;
}

public sealed record SkippedTool(ToolVersionRef Tool, string Stage, SkipReason Reason, string Detail);
