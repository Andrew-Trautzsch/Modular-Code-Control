using System.Text.Json;
using System.Text.Json.Serialization;
using Mcc.Core;

namespace Mcc.Evaluation.Guided;

/// <summary>One run of a tool version on one test, kept raw (ADR-0011 §12).</summary>
public sealed record GuidedAnswer
{
    public required string ToolId { get; init; }

    public required string ToolVersion { get; init; }

    public required string ToolContentHash { get; init; }

    public required string TestId { get; init; }

    /// <summary>1 or 2: each test runs twice per version.</summary>
    public required int Repeat { get; init; }

    /// <summary>The run's page in the dashboard.</summary>
    public required Guid RunId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required long DurationMs { get; init; }

    public required ToolExitStatus ExitStatus { get; init; }

    public required bool ValidOutput { get; init; }

    public IReadOnlyList<string> Errors { get; init; } = [];

    public string? Model { get; init; }

    public string? RuntimeVersion { get; init; }

    public long? InputTokens { get; init; }

    public long? OutputTokens { get; init; }

    public decimal? CostUsd { get; init; }

    public PlanUsage? PlanUsage { get; init; }

    public string? Output { get; init; }

    /// <summary>The files the tool changed, and how (for tools that can change files).</summary>
    public IReadOnlyList<string> ChangedFiles { get; init; } = [];

    public string? Diff { get; init; }

    [JsonIgnore]
    public bool Succeeded => ExitStatus == ToolExitStatus.Ok && ValidOutput;

    /// <summary>Identifies the run, so it's never done twice. A version whose content changed is a different tool.</summary>
    [JsonIgnore]
    public string Key => KeyOf(ToolVersion, ToolContentHash, TestId, Repeat);

    public static string KeyOf(string version, string contentHash, string testId, int repeat) => $"{version}:{contentHash}:{testId}:{repeat}";
}

/// <summary>Whether an answer met one expectation, and what decided it.</summary>
/// <param name="ByCode">Checked by code (or failed without a check because the run gave no answer) instead of the judge.</param>
public sealed record ExpectationResult(string Id, bool Passed, string Evidence, string Reason, bool ByCode);

/// <summary>An answer judged on all its test's expectations.</summary>
/// <param name="AnswerKey">The <see cref="GuidedAnswer.Key"/> it's about.</param>
/// <param name="JudgeRunIds">The judge's runs; empty when code decided everything. More than one when an unusable answer was asked again.</param>
public sealed record GuidedVerdict(
    string AnswerKey, string TestId, IReadOnlyList<ExpectationResult> Results, string? JudgeVersion, IReadOnlyList<Guid> JudgeRunIds,
    long? InputTokens, long? OutputTokens, decimal? CostUsd, PlanUsage? PlanUsage);

/// <summary>A person's correction of one verdict. The original stays (ADR-0011 §4).</summary>
public sealed record VerdictOverride(string AnswerKey, string ExpectationId, bool Passed, DateTimeOffset At, string? Note = null);

/// <summary>A session's runs and verdicts, as JSON lines in its folder. Only ever appended to.</summary>
public sealed class GuidedStore(string directory)
{
    private readonly Lock _gate = new();

    public string AnswersPath { get; } = Path.Combine(directory, "answers.jsonl");

    public string VerdictsPath { get; } = Path.Combine(directory, "verdicts.jsonl");

    public string OverridesPath { get; } = Path.Combine(directory, "overrides.jsonl");

    public IReadOnlyList<GuidedAnswer> Answers() => Read<GuidedAnswer>(AnswersPath);

    public IReadOnlyList<GuidedVerdict> Verdicts() => Read<GuidedVerdict>(VerdictsPath);

    public IReadOnlyList<VerdictOverride> Overrides() => Read<VerdictOverride>(OverridesPath);

    public void Append(GuidedAnswer answer) => Append(AnswersPath, answer);

    public void Append(GuidedVerdict verdict) => Append(VerdictsPath, verdict);

    public void Append(VerdictOverride correction) => Append(OverridesPath, correction);

    private IReadOnlyList<T> Read<T>(string path)
    {
        lock (_gate)
        {
            return File.Exists(path)
                ? [.. File.ReadLines(path).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonSerializer.Deserialize<T>(l, ResultStore.Json)!)]
                : [];
        }
    }

    private void Append<T>(string path, T record)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(path, JsonSerializer.Serialize(record, ResultStore.Json) + "\n");
        }
    }
}
