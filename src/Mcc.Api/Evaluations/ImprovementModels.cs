using System.Text.Json.Serialization;
using Mcc.Core;
using Mcc.Evaluation.Guided;

namespace Mcc.Api.Evaluations;

/// <summary>Start improving a tool from its owner's guidance (ADR-0011).</summary>
/// <param name="Request">What should be better, in the owner's words.</param>
/// <param name="Guidance">Rules, examples, things that must not change. Optional.</param>
/// <param name="PauseAtFiveHour">Pause when the Claude plan's 5-hour window is at least this full (0.05–1), and continue when it resets.</param>
/// <param name="PauseAtSevenDay">Likewise for the weekly window.</param>
/// <param name="Concurrency">How many runs go at once, 1 to 8.</param>
public sealed record StartImprovementRequest(
    string ToolId, string Request, string? Guidance = null, double PauseAtFiveHour = 0.9, double PauseAtSevenDay = 0.9, int Concurrency = 4);

/// <summary>Score another version of the tool on a finished session's tests, for comparison.</summary>
/// <param name="Version">An existing version. Leave it out with <paramref name="PasteGuidance"/>.</param>
/// <param name="PasteGuidance">Make the version: the old instructions with the owner's words pasted onto the end.</param>
public sealed record ScoreVersionRequest(string? Version = null, bool PasteGuidance = false);

/// <summary>Approve the tests.</summary>
/// <param name="Permissions">Ids of the new permissions the person allows. Tests that need another one are left out.</param>
public sealed record ApproveTestsRequest(IReadOnlyList<string>? Permissions = null);

/// <summary>Correct one verdict. The original is kept, and results are given with and without corrections.</summary>
public sealed record OverruleRequest(string AnswerKey, string ExpectationId, bool Passed, string? Note = null);

public enum ImprovementState
{
    Queued,
    WritingTests,

    /// <summary>The person edits or removes tests, then approves them once.</summary>
    WaitingForApproval,
    ScoringCurrent,
    Improving,
    FinalCheck,

    /// <summary>There's a result; the person promotes or rejects.</summary>
    Ready,

    /// <summary>The current version already does nearly everything asked, so nothing was changed.</summary>
    AlreadyGood,
    Promoted,
    Rejected,

    /// <summary>Stopped by a person, or because the API stopped. Resuming continues where it was.</summary>
    Stopped,

    /// <summary>Something went wrong (see the reason). Resuming tries again from there.</summary>
    Failed,
}

/// <summary>The exact versions of MCC's own agents a session uses, from start to end.</summary>
public sealed record ImprovementAgents(string Writer, string Improver, string Judge);

/// <summary>One run of the test writer or the improver (the judge's are with its verdicts).</summary>
public sealed record AgentRun(string Agent, Guid RunId, string? Problem, long? InputTokens, long? OutputTokens, decimal? CostUsd);

/// <summary>One set of instructions the improver proposed.</summary>
/// <param name="Version">The candidate it was saved as; null when it was refused.</param>
/// <param name="Problems">The rules it broke. When there are any, it never ran.</param>
/// <param name="PracticeScore">Its score on the practice tests; null until they're done.</param>
public sealed record ImprovementAttempt(
    int Number, string? Version, Guid? VersionId, string? ContentHash, string SkillMd, IReadOnlyList<GuidedChange> Changes, string Summary,
    IReadOnlyList<string> Problems, double? PracticeScore);

public enum ComparedVersionKind
{
    /// <summary>A version that already existed.</summary>
    Existing,

    /// <summary>The old instructions with the owner's words pasted onto the end.</summary>
    PastedGuidance,
}

public enum ComparedVersionState
{
    Queued,
    Scoring,
    Done,
    Stopped,
    Failed,
}

/// <summary>Another version scored on the session's tests, for comparison. It doesn't change the session's result.</summary>
public sealed record ComparedVersion(
    string Version, Guid VersionId, string ContentHash, ComparedVersionKind Kind, ComparedVersionState State, string? Error, GuidedResult? Result);

/// <summary>How far the current step is.</summary>
public sealed record ImprovementProgress(int Total, int Done, string? Current);

/// <summary>One tool being improved from its owner's guidance (ADR-0011 §1), kept in <c>benchmark/data/improvements/</c>.</summary>
/// <param name="RunsCommands">The tool can already run commands, which then run on this computer: shown when approving the tests.</param>
/// <param name="Permissions">New permissions the person allowed. Every new version of the session gets them.</param>
/// <param name="BestAttempt">The number of the attempt that went to the final check.</param>
/// <param name="Result">With the person's corrections, if there are any. This one decides whether it can be promoted.</param>
/// <param name="JudgeResult">As the judge and the code checks decided it, without corrections.</param>
/// <param name="PausedUntil">Set while it waits for the Claude plan's usage window; it continues by itself.</param>
/// <param name="Reason">Why it's paused, stopped, failed, or had nothing to improve.</param>
public sealed record ImprovementSession(
    Guid Id, string ToolId, string BaseVersion, Guid BaseVersionId, string BaseContentHash, string Model, string Request, string? Guidance,
    bool RunsCommands, ImprovementAgents Agents, ImprovementState State, DateTimeOffset? ApprovedAt, IReadOnlyList<ToolPermission> Permissions,
    IReadOnlyList<ImprovementAttempt> Attempts,
    int? BestAttempt, GuidedResult? Result, GuidedResult? JudgeResult, IReadOnlyList<ComparedVersion> Compared, IReadOnlyList<AgentRun> AgentRuns,
    ImprovementProgress? Progress, PlanUsage? PlanUsage, PlanUsage? PlanUsageAtStart, DateTimeOffset? PausedUntil, string? Reason,
    string? PullRequestUrl, double PauseAtFiveHour, double PauseAtSevenDay, int Concurrency, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt)
{
    /// <summary>MCC is working on it, or about to.</summary>
    [JsonIgnore]
    public bool IsGoing => State is ImprovementState.Queued or ImprovementState.WritingTests or ImprovementState.ScoringCurrent
        or ImprovementState.Improving or ImprovementState.FinalCheck;

    [JsonIgnore]
    public bool IsComparing => Compared.Any(c => c.State is ComparedVersionState.Queued or ComparedVersionState.Scoring);

    /// <summary>Nothing is left to decide.</summary>
    [JsonIgnore]
    public bool IsClosed => State is ImprovementState.Promoted or ImprovementState.Rejected or ImprovementState.AlreadyGood;
}

/// <summary>A version's scores on the session's tests so far.</summary>
public sealed record VersionScores(string Version, double? Practice, double? FinalCheck, IReadOnlyList<GuidedTestScore> Tests);

/// <summary>What a session used: the tool's runs, the judge's verdicts, the writer, and the improver. The cost is at API prices.</summary>
public sealed record ImprovementUsage(int ToolRuns, int Verdicts, long InputTokens, long OutputTokens, decimal CostUsd);

/// <summary>A session with its tests and scores.</summary>
/// <param name="CurrentSkill">The instructions the session started from.</param>
/// <param name="Tests">Null until the test writer is done.</param>
/// <param name="Groups">Which tests are practice and which are the final check; null until they're approved.</param>
/// <param name="TestProblems">What has to be fixed before the tests can be approved.</param>
/// <param name="Corrections">How many verdicts the person has overruled.</param>
public sealed record ImprovementDetail(
    ImprovementSession Session, string CurrentSkill, GuidedTestSet? Tests, IReadOnlyDictionary<string, TestGroup>? Groups,
    IReadOnlyList<string> TestProblems, IReadOnlyList<VersionScores> Scores, int Corrections, ImprovementUsage Usage);

/// <summary>An expectation's verdict on one answer.</summary>
/// <param name="Passed">What counts: the person's correction if there is one.</param>
/// <param name="Overruled">The person changed it; the original said the opposite.</param>
public sealed record AnswerCheck(string ExpectationId, bool Passed, bool Overruled, string Evidence, string Reason, bool ByCode);

/// <summary>One answer to a test, with its verdicts (empty until it's judged).</summary>
public sealed record ImprovementAnswer(
    string AnswerKey, string Version, int Repeat, Guid RunId, bool Succeeded, IReadOnlyList<string> Errors, string? Output,
    IReadOnlyList<string> ChangedFiles, string? Diff, IReadOnlyList<AnswerCheck> Checks);
