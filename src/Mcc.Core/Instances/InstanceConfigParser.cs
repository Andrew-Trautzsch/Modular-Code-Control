using Mcc.Core.Serialization;
using Mcc.Core.Validation;

namespace Mcc.Core.Instances;

/// <summary>Reads and validates an instance config.</summary>
public static class InstanceConfigParser
{
    public static readonly IReadOnlySet<string> KnownPullRequestEvents =
        new HashSet<string> { "opened", "synchronize", "reopened", "ready_for_review" };

    public static ParseResult<InstanceConfig> Parse(string yaml)
    {
        var parsed = MccYaml.Deserialize<InstanceConfig>(yaml);
        return parsed.Value is null ? parsed : Validate(parsed.Value);
    }

    public static ParseResult<InstanceConfig> Validate(InstanceConfig config)
    {
        var v = new Validator();

        v.Slug(config.Name, "name");
        v.Check(config.Modes.Count > 0, "modes", "must list at least one mode (repo, local)");
        v.NoDuplicates(config.Modes, "modes");
        v.Slug(config.Adapter, "adapter");
        v.Required(config.Model, "model");
        v.NoDuplicates(config.Outputs, "outputs");

        ValidateTriggers(config.Triggers, v);
        ValidateStages(config.Stages, v);

        if (config.Budget is { MaxCostUsd: { } maxCost })
        {
            v.Check(maxCost > 0, "budget.max_cost_usd", "must be greater than 0");
        }

        ValidateShadow(config, v);

        return v.Result(config);
    }

    internal static void ValidateTriggers(InstanceTriggers? triggers, Validator v)
    {
        if (triggers?.Repo is not { } repo)
        {
            return;
        }

        foreach (var evt in repo.PullRequest.Where(e => !KnownPullRequestEvents.Contains(e)))
        {
            v.Error("triggers.repo.pull_request", $"unknown event '{evt}' (allowed: {string.Join(", ", KnownPullRequestEvents)})");
        }

        v.Check(repo.Push.All(b => !string.IsNullOrWhiteSpace(b)), "triggers.repo.push", "must not contain empty branch patterns");
    }

    private static void ValidateStages(IReadOnlyList<Stage> stages, Validator v)
    {
        if (!v.Check(stages.Count > 0, "stages", "must define at least one stage"))
        {
            return;
        }

        v.NoDuplicates(stages.Select(s => s.Name).Where(n => !string.IsNullOrEmpty(n)), "stages");

        for (var i = 0; i < stages.Count; i++)
        {
            var stage = stages[i];
            var path = $"stages[{i}]";
            v.Slug(stage.Name, $"{path}.name");

            if (!v.Check(stage.Tools.Count > 0, $"{path}.tools", "must list at least one tool"))
            {
                continue;
            }

            v.NoDuplicates(stage.Tools.Select(t => t.Id).Where(id => !string.IsNullOrEmpty(id)), $"{path}.tools");

            for (var j = 0; j < stage.Tools.Count; j++)
            {
                ValidateStageTool(stage.Tools[j], $"{path}.tools[{j}]", v);
            }
        }
    }

    private static void ValidateStageTool(StageTool tool, string path, Validator v)
    {
        v.ToolId(tool.Id, $"{path}.id");

        if (v.Required(tool.Version, $"{path}.version"))
        {
            v.Check(Identifiers.IsVersionRange(tool.Version), $"{path}.version",
                $"'{tool.Version}' is not a version or range (expected e.g. 1.0.0, ^1.2.0, 2.x)");
        }

        if (tool.When is { } when)
        {
            v.Check(when.PathsChanged.All(p => !string.IsNullOrWhiteSpace(p)), $"{path}.when.paths_changed",
                "must not contain empty patterns");
        }
    }

    private static void ValidateShadow(InstanceConfig config, Validator v)
    {
        var toolIds = config.Stages.SelectMany(s => s.Tools).Select(t => t.Id).ToHashSet();

        for (var i = 0; i < config.Shadow.Count; i++)
        {
            var pair = config.Shadow[i];
            var path = $"shadow[{i}]";
            var live = ParseToolAtVersion(pair.Live, $"{path}.live", v);
            var candidate = ParseToolAtVersion(pair.Candidate, $"{path}.candidate", v);

            if (live is null || candidate is null)
            {
                continue;
            }

            v.Check(live.Value.Id == candidate.Value.Id, path, "live and candidate must be versions of the same tool");
            v.Check(toolIds.Contains(live.Value.Id), $"{path}.live", $"tool '{live.Value.Id}' is not used in any stage");
        }
    }

    private static (string Id, string Version)? ParseToolAtVersion(string value, string path, Validator v)
    {
        var parts = value.Split('@');
        if (parts.Length == 2 && Identifiers.IsToolId(parts[0]) && Identifiers.IsSemVer(parts[1]))
        {
            return (parts[0], parts[1]);
        }

        v.Error(path, $"'{value}' must be written as tool-id@version, e.g. security-review@1.2.0");
        return null;
    }
}
