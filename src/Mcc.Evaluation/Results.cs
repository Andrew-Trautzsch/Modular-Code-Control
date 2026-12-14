using System.Text.Json;
using System.Text.Json.Serialization;
using Mcc.Core;

namespace Mcc.Evaluation;

/// <summary>A finding as an evaluation run recorded it: everything a person or the judge needs, nothing else.</summary>
public sealed record RecordedFinding(
    string Id, string File, int LineStart, int LineEnd, string Severity, string Category, double Confidence, string Title, string Message);

/// <summary>
/// One evaluation run, kept raw (ADR-0010 §13): a tool version on one case's bugged variant, or on a host commit's clean
/// variant, for one repeat. One JSON line in <c>benchmark/data/results/&lt;suite&gt;/&lt;tool&gt;@&lt;version&gt;/runs.jsonl</c>.
/// </summary>
public sealed record EvaluationRecord
{
    public required string Suite { get; init; }

    public required string ToolId { get; init; }

    public required string ToolVersion { get; init; }

    public required string ToolContentHash { get; init; }

    public required CaseVariant Variant { get; init; }

    /// <summary>The case, for bugged runs; null for clean runs, which belong to a host commit.</summary>
    public string? CaseId { get; init; }

    public required string Repo { get; init; }

    public required string HostCommit { get; init; }

    /// <summary>The case's group: <c>calibration</c>, <c>dev</c>, or <c>heldout</c>.</summary>
    public required string Split { get; init; }

    /// <summary>1, 2, ... for the repeats of the same run.</summary>
    public required int Repeat { get; init; }

    /// <summary>The run's id in telemetry (its page in the dashboard).</summary>
    public required Guid RunId { get; init; }

    public required DateTimeOffset StartedAt { get; init; }

    public required long DurationMs { get; init; }

    public required ToolExitStatus ExitStatus { get; init; }

    public required bool ValidOutput { get; init; }

    public IReadOnlyList<string> Errors { get; init; } = [];

    /// <summary>The model the runtime reported (compared with the suite's pinned model).</summary>
    public string? Model { get; init; }

    public string? RuntimeVersion { get; init; }

    public required string MccVersion { get; init; }

    public long? InputTokens { get; init; }

    public long? OutputTokens { get; init; }

    public decimal? CostUsd { get; init; }

    public PlanUsage? PlanUsage { get; init; }

    /// <summary>The tool's whole answer.</summary>
    public string? Output { get; init; }

    public IReadOnlyList<RecordedFinding> Findings { get; init; } = [];

    /// <summary>The run produced an answer the judge can score; anything else counts as a miss with no false alarms.</summary>
    [JsonIgnore]
    public bool Succeeded => ExitStatus == ToolExitStatus.Ok && ValidOutput;

    /// <summary>Identifies the run, so a result that's already there is never run again.</summary>
    [JsonIgnore]
    public string Key => RunKey(Variant, Variant == CaseVariant.Bugged ? CaseId! : HostCommit, Repeat);

    public static string RunKey(CaseVariant variant, string caseOrHost, int repeat) => $"{variant}:{caseOrHost}:{repeat}";
}

/// <summary>A tool version's evaluation runs on one suite, as JSON lines. Only ever appended to.</summary>
public sealed class ResultStore
{
    public static readonly JsonSerializerOptions Json = CreateOptions();

    private readonly Lock _gate = new();

    public ResultStore(string suiteResultsDirectory, string toolId, string toolVersion)
    {
        Directory = Path.Combine(suiteResultsDirectory, $"{toolId}@{toolVersion}");
        RunsPath = Path.Combine(Directory, "runs.jsonl");
    }

    public string Directory { get; }

    public string RunsPath { get; }

    public IReadOnlyList<EvaluationRecord> ReadAll()
    {
        if (!File.Exists(RunsPath))
        {
            return [];
        }

        return [.. File.ReadLines(RunsPath).Where(l => !string.IsNullOrWhiteSpace(l)).Select(l => JsonSerializer.Deserialize<EvaluationRecord>(l, Json)!)];
    }

    public void Append(EvaluationRecord record)
    {
        lock (_gate)
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.AppendAllText(RunsPath, JsonSerializer.Serialize(record, Json) + "\n");
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
