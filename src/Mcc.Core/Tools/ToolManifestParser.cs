using System.Text.RegularExpressions;
using Mcc.Core.Serialization;
using Mcc.Core.Validation;

namespace Mcc.Core.Tools;

/// <summary>Reads and validates a <c>tool.yaml</c> (format v2, ADR-0008).</summary>
public static partial class ToolManifestParser
{
    /// <summary>Keys of the old format, which v2 no longer reads; they get a pointer to the new key instead of "unknown key".</summary>
    private static readonly IReadOnlyDictionary<string, string> OldKeys = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["type"] = "tools have no type any more: set output.format (findings for reviewers, verdict for gates) and abilities instead",
        ["permissions"] = "permissions were removed: abilities say what the agent can do, and the pipeline's outputs say what MCC may post",
    };

    /// <summary>Programs that run whatever they're given, so allowing one allows everything.</summary>
    private static readonly IReadOnlySet<string> RunsAnything = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "bash", "sh", "zsh", "cmd", "cmd.exe", "powershell", "powershell.exe", "pwsh", "env", "sudo", "xargs", "eval", "exec", "nohup", "timeout", "watch",
    };

    public static ParseResult<ToolManifest> Parse(string yaml)
    {
        var old = MccYaml.TopLevelKeys(yaml).Where(OldKeys.ContainsKey).ToList();
        if (old.Count > 0)
        {
            return ParseResult<ToolManifest>.Invalid(null, [.. old.Select(k => new ValidationError(k, $"is the old tool format: {OldKeys[k]} (ADR-0008)"))]);
        }

        var parsed = MccYaml.Deserialize<ToolManifest>(yaml);
        return parsed.Value is null ? parsed : Validate(parsed.Value);
    }

    public static ParseResult<ToolManifest> Validate(ToolManifest manifest)
    {
        var v = new Validator();

        v.ToolId(manifest.Id, "id");

        if (v.Required(manifest.Version, "version"))
        {
            v.Check(Identifiers.IsSemVer(manifest.Version), "version",
                $"'{manifest.Version}' is not a semantic version (expected e.g. 1.0.0)");
        }

        v.Required(manifest.Description, "description");

        if (manifest.Model is not null)
        {
            v.Check(Identifiers.IsModelName(manifest.Model), "model",
                $"'{manifest.Model}' isn't a model name (e.g. haiku, sonnet, opus, or a full model ID)");
        }

        v.NoDuplicates(manifest.Abilities, "abilities");

        ValidateCommands(manifest, v);

        v.NoDuplicates(manifest.Inputs, "inputs");
        foreach (var input in manifest.Inputs.Where(i => !ToolInputs.IsKnown(i)))
        {
            v.Error("inputs", $"unknown input '{input}' (allowed: {ToolInputs.Describe()})");
        }

        ValidateOutput(manifest.Output, v);
        ValidateBudget(manifest.Budget, v);

        if (manifest.AppliesTo is { } appliesTo)
        {
            v.Check(appliesTo.Paths.All(p => !string.IsNullOrWhiteSpace(p)), "applies_to.paths", "must not contain empty patterns");
        }

        return v.Result(manifest);
    }

    private static void ValidateCommands(ToolManifest manifest, Validator v)
    {
        if (manifest.Commands is not { } commands)
        {
            return;
        }

        v.Check(manifest.Abilities.Contains(ToolAbility.Run), "commands", "only applies to a tool with the run ability");
        v.Check(commands.Count > 0, "commands", "must list at least one command; leave it out to allow any command, or remove the run ability to allow none");
        v.NoDuplicates(commands, "commands");
        foreach (var command in commands)
        {
            if (!CommandRegex().IsMatch(command ?? ""))
            {
                v.Error("commands", $"'{command}' isn't a plain command (e.g. git log): letters, digits, and . _ / @ : = + - only, with single spaces");
            }
            else if (RunsAnything.Contains(command!.Split(' ')[0].Split('/')[^1]))
            {
                v.Error("commands", $"'{command}' can run any other command, so listing it limits nothing; leave commands out to allow everything");
            }
        }
    }

    /// <summary>A command's first words. No quotes, wildcards, pipes, or parentheses, which would change what Claude Code allows.</summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._/@:=+-]*(?: [A-Za-z0-9._/@:=+-]+)*\z")]
    private static partial Regex CommandRegex();

    private static void ValidateOutput(ToolOutputSpec output, Validator v)
    {
        if (output.Schema is null)
        {
            // Structured output is what makes results checkable (and findings measurable), so it needs a schema.
            v.Check(!output.IsStructured, "output.schema", $"is required when output.format is {output.Format.ToSnakeCase()}");
            return;
        }

        if (!output.IsStructured)
        {
            v.Error("output.schema", "only applies to json, findings, and verdict output; text output has no schema");
            return;
        }

        v.Check(Identifiers.IsSafeRelativePath(output.Schema), "output.schema", "must be a relative path inside the tool directory");
        v.Check(output.Schema.EndsWith(".json", StringComparison.OrdinalIgnoreCase), "output.schema", "must be a .json file");
    }

    private static void ValidateBudget(ToolBudget? budget, Validator v)
    {
        if (budget is null)
        {
            return;
        }

        v.Check(budget.MaxTurns is null or > 0, "budget.max_turns", "must be greater than 0");
        v.Check(budget.TimeoutSeconds is null or > 0, "budget.timeout_seconds", "must be greater than 0");
    }
}
