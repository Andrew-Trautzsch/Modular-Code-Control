using System.Text.Json;
using System.Text.Json.Serialization;
using Mcc.Core.Pipelines;
using YamlDotNet.RepresentationModel;

namespace Mcc.Evaluation;

/// <summary>Where a bug is, in the code after it was planted. 1-based, inclusive.</summary>
public sealed record CaseLocation(string File, int LineStart, int LineEnd);

/// <summary>
/// One case of a suite (benchmark/case.schema.json, version 2): a real commit (<see cref="HostCommit"/>) with one bug
/// planted by <see cref="Patch"/>, reviewed as a change against the commit's parent (<see cref="BaseCommit"/>).
/// </summary>
public sealed record EvaluationCase
{
    public required string CaseId { get; init; }

    public required string Repo { get; init; }

    public required string Language { get; init; }

    public required string DefectType { get; init; }

    /// <summary>The host commit's parent: the change is reviewed against it.</summary>
    public required string BaseCommit { get; init; }

    /// <summary>The real commit the bug was planted into; on its own, the clean variant.</summary>
    public required string HostCommit { get; init; }

    public string? HostDate { get; init; }

    public required IReadOnlyList<CaseLocation> Locations { get; init; }

    public required string SplitGroup { get; init; }

    /// <summary><c>calibration</c>, <c>dev</c>, or <c>heldout</c>.</summary>
    public required string Split { get; init; }

    public string? ExpectedCategory { get; init; }

    /// <summary>Plants the bug on top of the host commit (a/ b/ unified diff).</summary>
    public required string Patch { get; init; }

    public string? Description { get; init; }
}

/// <summary>A test suite file (benchmark/suites/&lt;name&gt;.yaml), as far as the scorer needs it, and where its data lives.</summary>
public sealed record Suite
{
    public required string Name { get; init; }

    /// <summary>The suite file's folder's parent: <c>benchmark/</c>.</summary>
    public required string BenchmarkDirectory { get; init; }

    /// <summary>The planted-bug judge's tolerance: a finding within this many lines of the bug catches it.</summary>
    public required int LineTolerance { get; init; }

    /// <summary>The model the evaluation pipeline pins.</summary>
    public required string Model { get; init; }

    /// <summary>The track the evaluation pipeline pins, e.g. <c>mcc-default-track@1.0.0</c>.</summary>
    public required ToolReference Track { get; init; }

    /// <summary>Repeats per group, e.g. dev 2, heldout 2, calibration 1.</summary>
    public required IReadOnlyDictionary<string, int> Repeats { get; init; }

    /// <summary>
    /// How often a host commit's clean variant runs (<c>evaluation.clean_repeats</c>); null means as often as its
    /// most-repeated case.
    /// </summary>
    public int? CleanRepeats { get; init; }

    /// <summary>The gate's minimum improvement in catch rate (a share; <c>gate.catch_rate_gain</c>).</summary>
    public double GateCatchRateGain { get; init; } = 0.05;

    /// <summary>The gate's minimum drop in false alarms per case (<c>gate.false_alarm_drop</c>).</summary>
    public double GateFalseAlarmDrop { get; init; } = 0.10;

    /// <summary>The pinned repositories (<c>owner/name</c> → commit).</summary>
    public required IReadOnlyDictionary<string, string> Repositories { get; init; }

    public string CasesPath => Path.Combine(BenchmarkDirectory, "data", "cases", $"{Name}.jsonl");

    public string ReposDirectory => Path.Combine(BenchmarkDirectory, "data", "repos");

    /// <summary>
    /// Results are kept per pinned model, so changing the model never mixes or skips runs made with another one.
    /// </summary>
    public string ResultsDirectory => Path.Combine(BenchmarkDirectory, "data", "results", Name, Model);

    public int RepeatsFor(string group) => Repeats.TryGetValue(group, out var n) ? n : 1;

    /// <exception cref="EvaluationException">The file is missing something the scorer needs.</exception>
    public static Suite Load(string path)
    {
        var yaml = new YamlStream();
        using (var reader = new StreamReader(path))
        {
            yaml.Load(reader);
        }

        if (yaml.Documents.Count == 0 || yaml.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new EvaluationException($"{path} isn't a suite file");
        }

        var name = Scalar(root, "name") ?? throw new EvaluationException($"{path}: name is required");
        var judge = Map(root, "judge");
        var evaluation = Map(root, "evaluation") ?? throw new EvaluationException($"{path}: evaluation is required");
        if (judge is null || Scalar(judge, "kind") != "planted-bug")
        {
            throw new EvaluationException($"{path}: the scorer only knows the planted-bug judge");
        }

        if (!ToolReference.TryParse(Scalar(evaluation, "track"), out var track) || track is null)
        {
            throw new EvaluationException($"{path}: evaluation.track must be a tool reference, e.g. mcc-default-track@1.0.0");
        }

        var repeats = new Dictionary<string, int>(StringComparer.Ordinal);
        if (Map(evaluation, "repeats") is { } r)
        {
            foreach (var (key, value) in r.Children)
            {
                repeats[((YamlScalarNode)key).Value!] = int.Parse(((YamlScalarNode)value).Value!, System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        // The suite's repositories, and those only its extension uses (cases appended later, ADR-0010 revisions).
        var repositories = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parent in new[] { root, Map(root, "extension") }.OfType<YamlMappingNode>())
        {
            if (parent.Children.TryGetValue(new YamlScalarNode("repositories"), out var list) && list is YamlSequenceNode sequence)
            {
                foreach (var entry in sequence.Children.OfType<YamlMappingNode>())
                {
                    repositories[Scalar(entry, "repo")!] = Scalar(entry, "commit")!;
                }
            }
        }

        return new Suite
        {
            Name = name,
            BenchmarkDirectory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "..")),
            LineTolerance = int.Parse(Scalar(judge, "line_tolerance") ?? "3", System.Globalization.CultureInfo.InvariantCulture),
            Model = Scalar(evaluation, "model") ?? throw new EvaluationException($"{path}: evaluation.model is required"),
            Track = track,
            Repeats = repeats,
            CleanRepeats = Scalar(evaluation, "clean_repeats") is { } clean
                ? int.Parse(clean, System.Globalization.CultureInfo.InvariantCulture)
                : null,
            Repositories = repositories,
            GateCatchRateGain = Map(root, "gate") is { } gate && Scalar(gate, "catch_rate_gain") is { } gain
                ? double.Parse(gain, System.Globalization.CultureInfo.InvariantCulture) : 0.05,
            GateFalseAlarmDrop = Map(root, "gate") is { } gate2 && Scalar(gate2, "false_alarm_drop") is { } drop
                ? double.Parse(drop, System.Globalization.CultureInfo.InvariantCulture) : 0.10,
        };
    }

    /// <summary>The suite's cases, from <see cref="CasesPath"/> (made by <c>mcc_bench build</c>).</summary>
    /// <exception cref="EvaluationException">The file is missing, or a case isn't a planted-in-a-commit case.</exception>
    public IReadOnlyList<EvaluationCase> LoadCases()
    {
        if (!File.Exists(CasesPath))
        {
            throw new EvaluationException($"{Name} has no cases yet: run `python -m mcc_bench build suites/{Name}.yaml` in benchmark/");
        }

        var cases = new List<EvaluationCase>();
        var number = 0;
        foreach (var line in File.ReadLines(CasesPath))
        {
            number++;
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            var raw = JsonSerializer.Deserialize<RawCase>(line, Json) ?? throw new EvaluationException($"{CasesPath} line {number} is empty");
            if (raw.HostCommit is null || raw.Patch is null || raw.Split is null || raw.Locations is not { Count: > 0 })
            {
                throw new EvaluationException($"{CasesPath} line {number} ({raw.CaseId}) isn't a bug planted in a commit (host_commit, patch, split, locations)");
            }

            cases.Add(new EvaluationCase
            {
                CaseId = raw.CaseId, Repo = raw.Repo, Language = raw.Language, DefectType = raw.DefectType, BaseCommit = raw.BaseCommit,
                HostCommit = raw.HostCommit, HostDate = raw.HostDate, Locations = raw.Locations, SplitGroup = raw.SplitGroup, Split = raw.Split,
                ExpectedCategory = raw.ExpectedCategory, Patch = raw.Patch, Description = raw.Description,
            });
        }

        return cases;
    }

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Skip,
    };

    private sealed record RawCase(
        string CaseId, string Repo, string Language, string DefectType, string BaseCommit, string? HostCommit, string? HostDate,
        List<CaseLocation>? Locations, string SplitGroup, string? Split, string? ExpectedCategory, string? Patch, string? Description);

    private static string? Scalar(YamlMappingNode map, string key) =>
        map.Children.TryGetValue(new YamlScalarNode(key), out var node) && node is YamlScalarNode scalar ? scalar.Value : null;

    private static YamlMappingNode? Map(YamlMappingNode map, string key) =>
        map.Children.TryGetValue(new YamlScalarNode(key), out var node) ? node as YamlMappingNode : null;
}

/// <summary>An evaluation can't start or continue, with what to do about it.</summary>
public sealed class EvaluationException(string message) : Exception(message);
