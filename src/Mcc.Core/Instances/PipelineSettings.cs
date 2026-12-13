namespace Mcc.Core.Instances;

// Settings a pipeline file shares with other parts of MCC (triggers, conditions, budget). The pipeline itself is
// Mcc.Core.Pipelines.Pipeline; the database and API still call pipelines "instances".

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

public sealed record ToolCondition
{
    /// <summary>Run only if a changed file matches one of these globs.</summary>
    public IReadOnlyList<string> PathsChanged { get; init; } = [];
}

public sealed record InstanceBudget
{
    /// <summary>Checked before each step, and only where the adapter reports cost.</summary>
    public decimal? MaxCostUsd { get; init; }
}
