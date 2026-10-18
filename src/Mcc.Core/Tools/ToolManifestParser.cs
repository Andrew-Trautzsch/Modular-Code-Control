using Mcc.Core.Serialization;
using Mcc.Core.Validation;

namespace Mcc.Core.Tools;

/// <summary>Reads and validates a <c>tool.yaml</c>.</summary>
public static class ToolManifestParser
{
    /// <summary>The read scopes an agent can be granted. Only the repository for now.</summary>
    public static readonly IReadOnlySet<string> KnownReadScopes = new HashSet<string> { "repo" };

    /// <summary>Which output kinds each tool type may produce.</summary>
    public static readonly IReadOnlyDictionary<ToolType, OutputKind[]> AllowedOutputKinds = new Dictionary<ToolType, OutputKind[]>
    {
        [ToolType.Reviewer] = [OutputKind.Findings],
        [ToolType.Gate] = [OutputKind.Verdict],
        [ToolType.Fixer] = [OutputKind.Patch],
        [ToolType.Generator] = [OutputKind.Artifact, OutputKind.Patch],
    };

    public static ParseResult<ToolManifest> Parse(string yaml)
    {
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

        v.Check(manifest.Type is not null, "type", "is required (reviewer, gate, fixer, or generator)");
        v.Required(manifest.Description, "description");

        v.Check(manifest.Inputs.Count > 0, "inputs", "must list at least one input");
        v.NoDuplicates(manifest.Inputs, "inputs");

        ValidateOutput(manifest, v);
        ValidatePermissions(manifest.Permissions, v);
        ValidateBudget(manifest.Budget, v);

        if (manifest.AppliesTo is { } appliesTo)
        {
            v.Check(appliesTo.Paths.All(p => !string.IsNullOrWhiteSpace(p)), "applies_to.paths", "must not contain empty patterns");
        }

        return v.Result(manifest);
    }

    private static void ValidateOutput(ToolManifest manifest, Validator v)
    {
        if (!v.Check(manifest.Output is not null, "output", "is required"))
        {
            return;
        }

        var output = manifest.Output!;
        if (output.Kind is not { } kind)
        {
            v.Error("output.kind", "is required (findings, verdict, patch, or artifact)");
            return;
        }

        if (manifest.Type is { } type && !AllowedOutputKinds[type].Contains(kind))
        {
            var allowed = string.Join(" or ", AllowedOutputKinds[type].Select(k => k.ToSnakeCase()));
            v.Error("output.kind", $"a {type.ToSnakeCase()} must output {allowed}");
        }

        // Structured output is what makes findings measurable, so these kinds must declare a schema.
        var needsSchema = kind is OutputKind.Findings or OutputKind.Verdict;
        if (output.Schema is null)
        {
            v.Check(!needsSchema, "output.schema", $"is required when output.kind is {kind.ToSnakeCase()}");
        }
        else
        {
            v.Check(Identifiers.IsSafeRelativePath(output.Schema), "output.schema",
                "must be a relative path inside the tool directory");
            v.Check(output.Schema.EndsWith(".json", StringComparison.OrdinalIgnoreCase), "output.schema", "must be a .json file");
        }
    }

    private static void ValidatePermissions(ToolPermissions permissions, Validator v)
    {
        foreach (var scope in permissions.Read.Where(s => !KnownReadScopes.Contains(s)))
        {
            v.Error("permissions.read", $"unknown read scope '{scope}' (allowed: {string.Join(", ", KnownReadScopes)})");
        }

        v.NoDuplicates(permissions.Outputs, "permissions.outputs");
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
