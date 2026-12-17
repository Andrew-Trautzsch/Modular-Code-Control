using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Mcc.Runner.Git;

namespace Mcc.Evaluation;

/// <summary>A bug the tool missed, as the improver sees it (ADR-0010 §9).</summary>
/// <param name="Diff">The bug's file as the reviewer saw it changed, against the commit's parent (cut to a few hundred lines).</param>
/// <param name="Reported">What the tool reported in the run that missed it (titles and places).</param>
public sealed record MissExample(string CaseId, string DefectType, string? Description, CaseLocation Location, string Diff, IReadOnlyList<string> Reported);

/// <summary>A false alarm, with the code it pointed at.</summary>
public sealed record FalseAlarmExample(string CaseId, RecordedFinding Finding, string Code);

/// <summary>What the improver is shown: drawn at random (fixed seed) from the live version's dev results only.</summary>
public sealed record ImproverExamples(IReadOnlyList<MissExample> Misses, IReadOnlyList<FalseAlarmExample> FalseAlarms, int MissesAvailable, int FalseAlarmsAvailable);

/// <summary>
/// An earlier round from the same live version that wasn't accepted, as the improver sees it (ADR-0010 revisions,
/// after round 1): what it proposed and how that did on the dev cases. Never the gate's thresholds or held-out cases.
/// </summary>
public sealed record PreviousAttempt(int Round, string Version, string ProposedSkill, IReadOnlyList<(string What, string Why)> Changes, VersionComparison Result);

/// <summary>The gate's decision on a candidate (ADR-0010 §8, as set after step 6).</summary>
public sealed record GateResult(bool Passed, IReadOnlyList<string> Reasons, double? CatchRateChange, double? FalseAlarmsChange);

/// <summary>The improvement loop's pieces that don't need the dashboard: examples, the prompt, the improver's rules, and the gate.</summary>
public static partial class Improvement
{
    public const int MaxExamples = 10;

    private const int MaxDiffLines = 200;

    /// <summary>Picks up to 10 misses and 10 false alarms from a version's dev runs, and builds each one's code from the case.</summary>
    public static async Task<ImproverExamples> ExamplesAsync(
        Suite suite, IReadOnlyList<EvaluationCase> cases, string toolId, string version, int seed, string workDirectory, CancellationToken ct)
    {
        var (records, _, _) = Reports.Load(suite, toolId, version);
        var dev = cases.Where(c => c.Split == "dev").ToDictionary(c => c.CaseId, StringComparer.Ordinal);
        var clean = records.Where(r => r.Variant == CaseVariant.Clean && r.Succeeded)
            .GroupBy(r => r.HostCommit).ToDictionary(g => g.Key, g => (IReadOnlyList<RecordedFinding>)[.. g.SelectMany(r => r.Findings)]);

        var missed = new List<(EvaluationCase Case, EvaluationRecord Run)>();
        var alarms = new List<(EvaluationCase Case, RecordedFinding Finding)>();
        foreach (var run in records.Where(r => r.Variant == CaseVariant.Bugged && r.Split == "dev" && r.CaseId is not null).OrderBy(r => r.Repeat))
        {
            if (!dev.TryGetValue(run.CaseId!, out var c))
            {
                continue;
            }

            var judged = PlantedBugJudge.Judge(c, run, clean.GetValueOrDefault(c.HostCommit, []), suite.LineTolerance);
            if (!judged.Caught && !judged.Failed && missed.All(m => m.Case.CaseId != c.CaseId))
            {
                missed.Add((c, run)); // one example per case: its first repeat that missed
            }

            alarms.AddRange(judged.Findings.Where(f => f.Judgment == Judgment.FalseAlarm).Select(f => (c, f.Finding)));
        }

        var pickedMisses = missed.OrderBy(m => Rank(seed, m.Case.CaseId)).Take(MaxExamples).ToList();
        var pickedAlarms = alarms.OrderBy(a => Rank(seed, a.Case.CaseId + ":" + a.Finding.Id)).Take(MaxExamples).ToList();

        var misses = new List<MissExample>();
        var falseAlarms = new List<FalseAlarmExample>();
        foreach (var group in pickedMisses.Select(m => m.Case).Concat(pickedAlarms.Select(a => a.Case)).DistinctBy(c => c.CaseId))
        {
            var folder = Path.Combine(workDirectory, Guid.NewGuid().ToString("N")[..16]);
            try
            {
                await CaseWorkspace.CreateAsync(suite.ReposDirectory, group, CaseVariant.Bugged, folder, ct);
                var git = new GitClient(folder);
                foreach (var (c, run) in pickedMisses.Where(m => m.Case.CaseId == group.CaseId))
                {
                    var location = c.Locations[0];
                    var diff = await git.RunAsync(["diff", "HEAD", "--", location.File], ct);
                    misses.Add(new MissExample(c.CaseId, c.DefectType, c.Description, location, Cut(diff, MaxDiffLines),
                        [.. run.Findings.Select(f => $"{f.File}:{f.LineStart}: {f.Title}")]));
                }

                foreach (var (c, finding) in pickedAlarms.Where(a => a.Case.CaseId == group.CaseId))
                {
                    falseAlarms.Add(new FalseAlarmExample(c.CaseId, finding, Snippet(folder, finding)));
                }
            }
            finally
            {
                try
                {
                    CaseWorkspace.Delete(folder);
                }
                catch (IOException)
                {
                    // A temp folder.
                }
                catch (UnauthorizedAccessException)
                {
                    // Likewise.
                }
            }
        }

        // Keep the random order the examples were picked in.
        var missOrder = pickedMisses.Select(m => m.Case.CaseId).ToList();
        var alarmOrder = pickedAlarms.Select(a => a.Finding.Id).ToList();
        return new ImproverExamples(
            [.. misses.OrderBy(m => missOrder.IndexOf(m.CaseId))],
            [.. falseAlarms.OrderBy(a => alarmOrder.IndexOf(a.Finding.Id))],
            missed.Count, alarms.Count);
    }

    /// <summary>The improver's task: the current instructions and the examples, nothing about the held-out cases or the gate.</summary>
    public static string Prompt(string currentSkill, ImproverExamples examples, IReadOnlyList<PreviousAttempt>? previous = null)
    {
        var p = new StringBuilder();
        p.AppendLine("Improve this code review tool's instructions, following your own instructions (SKILL.md).").AppendLine()
            .AppendLine("## The tool's current SKILL.md").AppendLine().AppendLine("````markdown").AppendLine(currentSkill.TrimEnd()).AppendLine("````").AppendLine();

        p.AppendLine(CultureInfo.InvariantCulture, $"## Misses ({examples.Misses.Count} of {examples.MissesAvailable})").AppendLine();
        var n = 0;
        foreach (var m in examples.Misses)
        {
            n++;
            p.AppendLine(CultureInfo.InvariantCulture, $"### Miss {n}: {m.DefectType}")
                .AppendLine(CultureInfo.InvariantCulture, $"The bug was at {m.Location.File} line {m.Location.LineStart}{(m.Location.LineEnd != m.Location.LineStart ? "–" + m.Location.LineEnd : "")}" +
                    $"{(m.Description is null ? "" : ": " + m.Description)}.")
                .AppendLine(m.Reported.Count == 0 ? "The tool reported nothing." : "The tool reported instead:");
            foreach (var r in m.Reported)
            {
                p.AppendLine(CultureInfo.InvariantCulture, $"- {r}");
            }

            p.AppendLine().AppendLine("The diff the tool saw for that file:").AppendLine("```diff").AppendLine(m.Diff.TrimEnd()).AppendLine("```").AppendLine();
        }

        p.AppendLine(CultureInfo.InvariantCulture, $"## False alarms ({examples.FalseAlarms.Count} of {examples.FalseAlarmsAvailable})").AppendLine();
        n = 0;
        foreach (var a in examples.FalseAlarms)
        {
            n++;
            var f = a.Finding;
            p.AppendLine(CultureInfo.InvariantCulture, $"### False alarm {n}: {f.Category}, {f.Severity}, confidence {f.Confidence.ToString("0.00", CultureInfo.InvariantCulture)}")
                .AppendLine(CultureInfo.InvariantCulture, $"At {f.File} lines {f.LineStart}–{f.LineEnd}: **{f.Title}**")
                .AppendLine().AppendLine(f.Message.TrimEnd()).AppendLine()
                .AppendLine("The code it pointed at:").AppendLine("```").AppendLine(a.Code.TrimEnd()).AppendLine("```").AppendLine();
        }

        if (previous is { Count: > 0 })
        {
            p.AppendLine(CultureInfo.InvariantCulture, $"## Your earlier attempts from these instructions ({previous.Count})").AppendLine()
                .AppendLine("Each was tried on the practice cases and wasn't accepted: the improvement wasn't clear enough. Build on what helped, " +
                            "undo or rethink what hurt, and don't simply repeat them.").AppendLine();
            foreach (var a in previous)
            {
                p.AppendLine(CultureInfo.InvariantCulture, $"### Attempt {a.Round} (version {a.Version})").AppendLine().AppendLine("What it changed:");
                foreach (var (what, why) in a.Changes)
                {
                    p.AppendLine(CultureInfo.InvariantCulture, $"- {what} ({why})");
                }

                var r = a.Result;
                p.AppendLine().AppendLine(CultureInfo.InvariantCulture, $"How it did on the practice cases, against the current instructions ({r.PairedCases} cases, each run twice):");
                foreach (var m in r.Metrics.Where(m => m.A is not null && m.B is not null))
                {
                    var percent = m.Metric != "false_alarms_per_case";
                    string F(double v) => percent ? (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : v.ToString("0.00", CultureInfo.InvariantCulture);
                    var verdict = m.Verdict switch
                    {
                        ComparisonVerdict.Better => "clearly better",
                        ComparisonVerdict.Worse => "clearly worse",
                        _ => "within chance",
                    };
                    p.AppendLine(CultureInfo.InvariantCulture, $"- {m.Metric.Replace('_', ' ')}: {F(m.A!.Value)} → {F(m.B!.Value)} ({verdict})");
                }

                p.AppendLine(CultureInfo.InvariantCulture, $"- caught more often ({r.Gains.Count} cases): {Types(r.Gains)}")
                    .AppendLine(CultureInfo.InvariantCulture, $"- caught less often ({r.Losses.Count} cases): {Types(r.Losses)}")
                    .AppendLine(CultureInfo.InvariantCulture, $"- fewer false alarms in {r.FewerFalseAlarms.Count} cases, more in {r.MoreFalseAlarms.Count}")
                    .AppendLine().AppendLine("The instructions it proposed:").AppendLine("````markdown").AppendLine(a.ProposedSkill.TrimEnd()).AppendLine("````").AppendLine();
            }
        }

        return p.ToString().ReplaceLineEndings("\n");
    }

    /// <summary>The improver's rules that can be checked mechanically (ADR-0010 §9). Each problem found is a reason to refuse the proposal.</summary>
    public static IReadOnlyList<string> CheckRules(string currentSkill, string proposed, ImproverExamples examples, IEnumerable<string> repositories)
    {
        var problems = new List<string>();
        if (proposed.Length > 2 * currentSkill.Length)
        {
            problems.Add($"the new SKILL.md is {proposed.Length:N0} characters, more than twice the current {currentSkill.Length:N0}");
        }

        if (FrontmatterName(currentSkill) is { } name && FrontmatterName(proposed) != name)
        {
            problems.Add($"the frontmatter's name must stay '{name}'");
        }

        var paths = examples.Misses.Select(m => m.Location.File).Concat(examples.FalseAlarms.Select(a => a.Finding.File)).Distinct(StringComparer.Ordinal);
        var forbidden = repositories.SelectMany(r => new[] { r, r[(r.IndexOf('/', StringComparison.Ordinal) + 1)..] })
            .Concat(paths.SelectMany(p => new[] { p, Path.GetFileName(p) }))
            .Where(s => s.Length >= 4)
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var word in forbidden)
        {
            if (proposed.Contains(word, StringComparison.OrdinalIgnoreCase) && !currentSkill.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"the new SKILL.md names '{word}' from the examples; it must give general guidance only");
            }
        }

        return problems;
    }

    /// <summary>The next free minor version: 1.1.0 → 1.2.0, skipping any already taken.</summary>
    public static string NextVersion(string current, IEnumerable<string> taken)
    {
        var parts = current.Split('-', '+')[0].Split('.');
        var major = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var minor = int.Parse(parts[1], CultureInfo.InvariantCulture);
        var used = taken.ToHashSet(StringComparer.Ordinal);
        for (var m = minor + 1; ; m++)
        {
            var candidate = $"{major}.{m}.0";
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    /// <summary>Sets the <c>version:</c> line of a tool.yaml, keeping everything else (comments included).</summary>
    public static string WithVersion(string toolYaml, string version) =>
        VersionLine().Replace(toolYaml, m => m.Groups[1].Value + version + m.Groups[2].Value, 1);

    /// <summary>
    /// The gate (ADR-0010 §8, set after step 6): the candidate passes only if neither the catch rate nor the false
    /// alarms got clearly worse (their 95% interval entirely on the wrong side of 0), and it improved by at least
    /// <paramref name="catchRateGain"/> in catch rate or cut false alarms per case by at least <paramref name="falseAlarmDrop"/>.
    /// </summary>
    public static GateResult Gate(VersionComparison comparison, double catchRateGain, double falseAlarmDrop)
    {
        var reasons = new List<string>();
        var catchRate = comparison.Metrics.Single(m => m.Metric == "catch_rate");
        var alarms = comparison.Metrics.Single(m => m.Metric == "false_alarms_per_case");
        if (comparison.PairedCases == 0 || catchRate.Difference is null || alarms.Difference is null)
        {
            return new GateResult(false, ["the two versions share no dev cases with results"], null, null);
        }

        var catchChange = catchRate.Difference.Value;
        var alarmChange = alarms.Difference.Value;
        var passed = true;
        if (catchRate.Verdict == ComparisonVerdict.Worse)
        {
            passed = false;
            reasons.Add($"the catch rate got clearly worse ({Points(catchChange)})");
        }

        if (alarms.Verdict == ComparisonVerdict.Worse)
        {
            passed = false;
            reasons.Add($"false alarms per case got clearly worse ({alarmChange:+0.00;-0.00})");
        }

        var improved = catchChange >= catchRateGain - 1e-9 || alarmChange <= -falseAlarmDrop + 1e-9;
        if (!improved)
        {
            passed = false;
            reasons.Add($"not enough improvement: catch rate {Points(catchChange)} (needs +{catchRateGain * 100:0} points) and false alarms per case " +
                        $"{alarmChange:+0.00;-0.00;0.00} (needs −{falseAlarmDrop:0.00})");
        }

        if (passed)
        {
            reasons.Add($"nothing clearly worse, and catch rate {Points(catchChange)}, false alarms per case {alarmChange:+0.00;-0.00;0.00}");
        }

        return new GateResult(passed, reasons, catchChange, alarmChange);
    }

    private static string Types(IReadOnlyList<CaseChange> changes) => changes.Count == 0
        ? "none"
        : string.Join(", ", changes.GroupBy(c => c.DefectType).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => g.Count() == 1 ? g.Key : $"{g.Key} ×{g.Count()}"));

    private static string Points(double share) => string.Create(CultureInfo.InvariantCulture, $"{share * 100:+0.0;-0.0;0.0} points");

    internal static string? FrontmatterName(string skill)
    {
        var m = NameLine().Match(skill);
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    internal static ulong Rank(int seed, string key) =>
        BitConverter.ToUInt64(SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}:{key}")), 0);

    private static string Cut(string text, int maxLines)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        return lines.Length <= maxLines ? text : string.Join('\n', lines.Take(maxLines)) + $"\n… ({lines.Length - maxLines} more lines)";
    }

    private static string Snippet(string folder, RecordedFinding finding)
    {
        var path = Path.Combine(folder, finding.File.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            return "(the file isn't in the change's code)";
        }

        var lines = File.ReadAllLines(path);
        var from = Math.Max(1, finding.LineStart - 4);
        var to = Math.Min(lines.Length, Math.Max(finding.LineEnd, finding.LineStart) + 4);
        if (from > lines.Length)
        {
            return "(the lines are past the end of the file)";
        }

        return string.Join('\n', Enumerable.Range(from, to - from + 1).Select(i => $"{i,5}  {lines[i - 1]}"));
    }

    [GeneratedRegex(@"^(version:\s*)[^\s#]+(.*)$", RegexOptions.Multiline)]
    private static partial Regex VersionLine();

    [GeneratedRegex(@"^name:\s*(.+)$", RegexOptions.Multiline)]
    private static partial Regex NameLine();
}
