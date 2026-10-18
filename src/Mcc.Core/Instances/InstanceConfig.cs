namespace Mcc.Core.Instances;

/// <summary>A pipeline definition (e.g. <c>.mcc/instances/pr-review.yaml</c>): which tools run, in what order, and when.</summary>
public sealed record InstanceConfig
{
    public string Name { get; init; } = "";

    public IReadOnlyList<RunMode> Modes { get; init; } = [];

    public InstanceTriggers? Triggers { get; init; }

    /// <summary>Which agent runtime to use, e.g. <c>claude-code</c>. Checked against registered adapters at run time.</summary>
    public string Adapter { get; init; } = "";

    /// <summary>Adapter-specific model name. Recorded in telemetry.</summary>
    public string Model { get; init; } = "default";

    public SelectionMode Selection { get; init; } = SelectionMode.All;

    public IReadOnlyList<Stage> Stages { get; init; } = [];

    /// <summary>Approved outputs this instance allows. A tool's output runs only if it is listed here too.</summary>
    public IReadOnlyList<ApprovedOutput> Outputs { get; init; } = [];

    public InstanceBudget? Budget { get; init; }

    /// <summary>Candidate tool versions to run silently next to live ones. Not executed until DB-backed tools exist.</summary>
    public IReadOnlyList<ShadowPair> Shadow { get; init; } = [];
}

public enum SelectionMode
{
    /// <summary>Run every tool whose <c>when</c> condition matches.</summary>
    All,

    /// <summary>Let historical performance decide which tools run. Not implemented yet.</summary>
    Adaptive,
}

public sealed record InstanceTriggers
{
    public RepoTriggers? Repo { get; init; }

    public IReadOnlyList<LocalTrigger> Local { get; init; } = [];
}

public sealed record RepoTriggers
{
    /// <summary>Pull request activity types, e.g. <c>opened</c>, <c>synchronize</c>.</summary>
    public IReadOnlyList<string> PullRequest { get; init; } = [];

    /// <summary>Branch patterns that trigger on push, e.g. <c>main</c>.</summary>
    public IReadOnlyList<string> Push { get; init; } = [];
}

public enum LocalTrigger
{
    Manual,
}

public sealed record Stage
{
    public string Name { get; init; } = "";

    /// <summary>Run this stage's tools at the same time. Stages themselves always run in order.</summary>
    public bool Parallel { get; init; }

    public IReadOnlyList<StageTool> Tools { get; init; } = [];
}

public sealed record StageTool
{
    public string Id { get; init; } = "";

    /// <summary>Exact version or npm-style range (<c>1.0.0</c>, <c>^1.2.0</c>, <c>2.x</c>). The resolved version is recorded.</summary>
    public string Version { get; init; } = "";

    public ToolCondition? When { get; init; }
}

public sealed record ToolCondition
{
    /// <summary>Run only if a changed file matches one of these globs.</summary>
    public IReadOnlyList<string> PathsChanged { get; init; } = [];
}

public sealed record InstanceBudget
{
    /// <summary>Checked between tool runs, and only where the adapter reports cost.</summary>
    public decimal? MaxCostUsd { get; init; }
}

/// <summary>A live tool version and the candidate shadowing it, both written as <c>id@version</c>.</summary>
public sealed record ShadowPair
{
    public string Live { get; init; } = "";

    public string Candidate { get; init; } = "";
}
