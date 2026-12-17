using System.Text.RegularExpressions;
using Mcc.Core.Tools;

namespace Mcc.Evaluation.Guided;

/// <summary>A rule of the current instructions that the owner's request replaces. For the owner to read, not a problem.</summary>
/// <param name="Current">What the instructions say now, quoted.</param>
/// <param name="Becomes">What the tool will do instead.</param>
public sealed record RuleChange(string Current, string Becomes);

/// <summary>
/// Something the tool isn't allowed to do yet and needs for the owner's request. The test writer may only ask: a person
/// allows it when approving the tests, and only then does a new version get it.
/// </summary>
/// <param name="Ability"><see cref="ToolAbility.Edit"/> or <see cref="ToolAbility.Run"/>.</param>
/// <param name="Why">What it's needed for, in a sentence.</param>
/// <param name="Commands">With <see cref="ToolAbility.Run"/>: exactly which commands.</param>
public sealed record ToolPermission(string Id, ToolAbility Ability, string Why, IReadOnlyList<string>? Commands = null);

/// <summary>New permissions for a tool being improved (ADR-0011, revised): checking them, and adding the allowed ones.</summary>
public static partial class ToolPermissions
{
    /// <summary>The tool as it would be with these permissions.</summary>
    public static ToolManifest With(ToolManifest tool, IEnumerable<ToolPermission> permissions)
    {
        var added = permissions.ToList();
        if (added.Count == 0)
        {
            return tool;
        }

        var abilities = tool.Abilities.Concat(added.Select(p => p.Ability)).Distinct().Order().ToList();

        // A tool that may already run any command keeps that: a list would take something away.
        var commands = !abilities.Contains(ToolAbility.Run) || (tool.Abilities.Contains(ToolAbility.Run) && tool.Commands is null)
            ? null
            : (tool.Commands ?? []).Concat(added.SelectMany(p => p.Commands ?? [])).Distinct(StringComparer.Ordinal).ToList();
        return tool with { Abilities = abilities, Commands = commands };
    }

    /// <summary>The tool.yaml with these permissions added and everything else as it was, comments included.</summary>
    /// <exception cref="EvaluationException">The file is written in a way this can't change safely.</exception>
    public static string Apply(string toolYaml, IReadOnlyList<ToolPermission> permissions)
    {
        if (permissions.Count == 0)
        {
            return toolYaml;
        }

        var current = ToolManifestParser.Parse(toolYaml).Value ?? throw new EvaluationException("the tool.yaml can't be read");
        var wanted = With(current, permissions);
        var newLine = toolYaml.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = $"abilities: [{string.Join(", ", wanted.Abilities.Select(a => a.ToString().ToLowerInvariant()))}]\n"
            + (wanted.Commands is { } commands ? $"commands: [{string.Join(", ", commands.Select(c => $"\"{c}\""))}]\n" : "");

        // A comment on the old lines would describe the old permissions, so it goes with them.
        var yaml = CommandsBlock().Replace(toolYaml.ReplaceLineEndings("\n"), "", 1);
        yaml = AbilitiesBlock().IsMatch(yaml)
            ? AbilitiesBlock().Replace(yaml, _ => lines, 1)
            : VersionLine().Replace(yaml, m => m.Value + lines, 1);
        var result = ToolManifestParser.Parse(yaml);
        if (!result.IsValid || !result.Value.Abilities.SequenceEqual(wanted.Abilities) || !(result.Value.Commands ?? []).SequenceEqual(wanted.Commands ?? []))
        {
            throw new EvaluationException("the new permissions couldn't be added to the tool.yaml; add them in the tool editor first");
        }

        return yaml.ReplaceLineEndings(newLine);
    }

    /// <summary>The tests without what the tool can already do: asking for that would only confuse.</summary>
    public static GuidedTestSet WithoutHeld(GuidedTestSet set, ToolManifest tool)
    {
        var held = (set.Permissions ?? []).Where(p => Holds(tool, p)).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        return held.Count == 0 ? set : set with
        {
            Permissions = [.. set.Permissions!.Where(p => !held.Contains(p.Id))],
            Tests = [.. set.Tests.Select(t => t with { Needs = [.. (t.Needs ?? []).Where(n => !held.Contains(n))] })],
        };
    }

    /// <summary>
    /// The set with only the allowed permissions. Tests that need another one are left out, and so are goals that lose
    /// all their tests that way.
    /// </summary>
    public static GuidedTestSet Allow(GuidedTestSet set, IReadOnlyCollection<string> allowed)
    {
        var tests = set.Tests.Where(t => (t.Needs ?? []).All(allowed.Contains)).ToList();
        return set with
        {
            Permissions = [.. (set.Permissions ?? []).Where(p => allowed.Contains(p.Id))],
            Tests = tests,
            Goals = [.. set.Goals.Where(g => tests.Any(t => t.Goal == g.Id) || set.Tests.All(t => t.Goal != g.Id))],
        };
    }

    /// <summary>What's wrong with the permissions asked for, and with which tests say they need them.</summary>
    public static IEnumerable<string> Problems(GuidedTestSet set, ToolManifest tool)
    {
        var permissions = set.Permissions ?? [];
        foreach (var p in permissions)
        {
            var problem = string.IsNullOrWhiteSpace(p.Id) || permissions.Count(o => o.Id == p.Id) > 1 ? "it needs an id of its own"
                : string.IsNullOrWhiteSpace(p.Why) ? "it doesn't say what it's for"
                : p.Ability == ToolAbility.Web ? "tests have no internet, so using the web can't be tested here"
                : p.Ability == ToolAbility.Read ? "reading files goes with every other ability; add it in the tool editor"
                : p.Ability == ToolAbility.Run && p.Commands is not { Count: > 0 } ? "it must list exactly which commands"
                : p.Ability != ToolAbility.Run && p.Commands is { Count: > 0 } ? "only the run ability has commands"
                : ToolManifestParser.Validate(With(tool, [p])) is { IsValid: false } invalid ? string.Join("; ", invalid.Errors.Select(e => e.Message))
                : null;
            if (problem is not null)
            {
                yield return $"permission {p.Id}: {problem}";
            }
        }

        foreach (var t in set.Tests)
        {
            foreach (var need in (t.Needs ?? []).Where(n => permissions.All(p => p.Id != n)))
            {
                yield return $"test {t.Id}: there's no permission {need}";
            }
        }
    }

    private static bool Holds(ToolManifest tool, ToolPermission p) => p.Ability == ToolAbility.Run
        ? tool.Abilities.Contains(ToolAbility.Run) && (tool.Commands is null || (p.Commands is { Count: > 0 } && p.Commands.All(tool.Commands.Contains)))
        : tool.Abilities.Contains(p.Ability);

    // A key at the start of a line, and the lines that belong to it: indented ones, and list items.
    [GeneratedRegex(@"^abilities:[^\n]*(?:\n(?:[ \t]+\S|-[ \t])[^\n]*)*(?:\n|\z)", RegexOptions.Multiline)]
    private static partial Regex AbilitiesBlock();

    [GeneratedRegex(@"^commands:[^\n]*(?:\n(?:[ \t]+\S|-[ \t])[^\n]*)*(?:\n|\z)", RegexOptions.Multiline)]
    private static partial Regex CommandsBlock();

    [GeneratedRegex(@"^version:[^\n]*\n", RegexOptions.Multiline)]
    private static partial Regex VersionLine();
}
