using Mcc.Core.Instances;
using Mcc.Core.Serialization;
using Mcc.Core.Validation;

namespace Mcc.Core.Pipelines;

/// <summary>
/// Reads and validates a pipeline file (format v2, ADR-0008), filling in defaults: relations inside a car default to
/// <c>continue</c> (or <c>pipe</c> after a step with several tools), a car's first step to <c>independent</c>, the
/// track to <see cref="Pipeline.DefaultTrack"/>. Every problem is reported at its YAML path, e.g.
/// <c>cars[0].steps[1].parallel[0].after</c>.
/// </summary>
public static class PipelineParser
{
    public static readonly IReadOnlySet<string> KnownPullRequestEvents =
        new HashSet<string> { "opened", "synchronize", "reopened", "ready_for_review" };

    public static ParseResult<Pipeline> Parse(string yaml)
    {
        if (MccYaml.TopLevelKeys(yaml).Contains("stages"))
        {
            return ParseResult<Pipeline>.Invalid(null,
                [new ValidationError("stages", "is the old pipeline format: pipelines now have cars: with steps: (ADR-0008)")]);
        }

        var parsed = MccYaml.Deserialize<PipelineYaml>(yaml);
        return parsed.Value is null
            ? ParseResult<Pipeline>.Invalid(null, parsed.Errors)
            : Build(parsed.Value);
    }

    private static ParseResult<Pipeline> Build(PipelineYaml yaml)
    {
        var v = new Validator();

        v.Slug(yaml.Name, "name");
        var modes = yaml.Modes ?? [RunMode.Local];
        v.Check(modes.Count > 0, "modes", "must list at least one mode (repo, local)");
        v.NoDuplicates(modes, "modes");
        v.Slug(yaml.Adapter, "adapter");
        Model(yaml.Model, "model", v);
        v.NoDuplicates(yaml.Outputs, "outputs");
        Triggers(yaml.Triggers, v);

        if (yaml.Budget is { MaxCostUsd: { } maxCost })
        {
            v.Check(maxCost > 0, "budget.max_cost_usd", "must be greater than 0");
        }

        var input = new PipelineInput(Need(yaml.Input?.Task, "input.task", v), Need(yaml.Input?.Change, "input.change", v));
        var workspace = yaml.Workspace switch
        {
            null or "in-place" => WorkspaceMode.InPlace,
            "isolated" => WorkspaceMode.Isolated,
            _ => Invalid(v, "workspace", $"'{yaml.Workspace}' isn't a workspace (in-place or isolated)", WorkspaceMode.InPlace),
        };

        var track = yaml.Track is null ? Pipeline.DefaultTrack : Track(yaml.Track, "track", v);
        var cars = Cars(yaml.Cars, v);

        var pipeline = new Pipeline
        {
            Name = yaml.Name,
            Description = yaml.Description,
            Modes = modes,
            Triggers = yaml.Triggers,
            Adapter = yaml.Adapter,
            Model = yaml.Model,
            Selection = yaml.Selection,
            Input = input,
            Track = track,
            Workspace = workspace,
            Cars = cars,
            Outputs = yaml.Outputs,
            Budget = yaml.Budget,
        };
        return v.Result(pipeline);
    }

    private static List<Car> Cars(IReadOnlyList<CarYaml> cars, Validator v)
    {
        if (!v.Check(cars.Count > 0, "cars", "must have at least one car"))
        {
            return [];
        }

        v.NoDuplicates(cars.Select(c => c.Name).Where(n => !string.IsNullOrEmpty(n)), "cars");

        var result = new List<Car>();
        Step? previousStep = null; // the last step of the previous car
        for (var c = 0; c < cars.Count; c++)
        {
            var car = cars[c];
            var path = $"cars[{c}]";
            v.Slug(car.Name, $"{path}.name");

            var carAfter = Relation(car.After, $"{path}.after", v) ?? Pipelines.Relation.Independent;
            if (previousStep is null && carAfter != Pipelines.Relation.Independent)
            {
                v.Error($"{path}.after", "the first car has nothing before it to continue or pipe from");
                carAfter = Pipelines.Relation.Independent;
            }

            var carTrack = car.Track is null || car.Track == "none" ? null : Track(car.Track, $"{path}.track", v);

            var steps = new List<Step>();
            if (!v.Check(car.Steps.Count > 0, $"{path}.steps", "must have at least one step"))
            {
                result.Add(new Car(car.Name, carAfter, carTrack, steps));
                continue;
            }

            for (var s = 0; s < car.Steps.Count; s++)
            {
                var step = Step(car.Steps[s], $"{path}.steps[{s}]", s == 0 ? carAfter : null, s == 0 ? $"{path}.after" : null,
                    s == 0 ? previousStep : steps[^1], v);
                steps.Add(step);
            }

            result.Add(new Car(car.Name, carAfter, carTrack, steps));
            previousStep = steps[^1];
        }

        return result;
    }

    /// <param name="carAfter">For a car's first step: the car's relation, which its tools use. Null for later steps.</param>
    /// <param name="carAfterPath">Where to report problems with <paramref name="carAfter"/>.</param>
    /// <param name="previous">The step before this one (in this car, or the previous car's last step), if any.</param>
    private static Step Step(StepYaml step, string path, Relation? carAfter, string? carAfterPath, Step? previous, Validator v)
    {
        var entries = new List<(ToolEntryYaml Entry, string Path)>();
        if (step.Parallel is { } parallel)
        {
            if (step.Tool is not null || step.Model is not null || step.After is not null || step.When is not null)
            {
                v.Error(path, "a step is either one tool (tool:) or a parallel group (parallel:), not both");
            }

            v.Check(parallel.Count >= 2, $"{path}.parallel", "needs at least two tools (write a single tool as `tool:`)");
            entries.AddRange(parallel.Select((e, i) => (e, $"{path}.parallel[{i}]")));
        }
        else if (step.Tool is not null)
        {
            entries.Add((new ToolEntryYaml { Tool = step.Tool, Model = step.Model, After = step.After, When = step.When }, path));
        }
        else
        {
            v.Error(path, "needs a tool (tool:) or a parallel group (parallel:)");
        }

        var tools = new List<StepTool>();
        foreach (var (entry, entryPath) in entries)
        {
            var reference = Reference(entry.Tool, $"{entryPath}.tool", v);
            Model(entry.Model, $"{entryPath}.model", v);
            When(entry.When, $"{entryPath}.when", v);

            Relation relation;
            if (carAfter is { } fromCar)
            {
                if (entry.After is not null)
                {
                    v.Error($"{entryPath}.after", "the first step of a car takes the car's relation: set `after` on the car");
                }

                relation = fromCar;
            }
            else
            {
                relation = Relation(entry.After, $"{entryPath}.after", v)
                    ?? (previous is { IsParallel: true } ? Pipelines.Relation.Pipe : Pipelines.Relation.Continue);
            }

            if (relation == Pipelines.Relation.Continue)
            {
                var relationPath = carAfter is null ? $"{entryPath}.after" : carAfterPath!;
                if (previous is { IsParallel: true })
                {
                    v.Error(relationPath, "can't continue after a step with several tools (there are several sessions): use pipe");
                }

                if (entry.Model is not null)
                {
                    v.Error($"{entryPath}.model", "a tool that continues a session uses that session's model");
                }
            }

            tools.Add(new StepTool(reference ?? new ToolReference("", "*"), relation, entry.Model, entry.When));
        }

        v.NoDuplicates(tools.Where(t => t.Tool.Id.Length > 0).Select(t => t.Tool.Id), $"{path}.parallel");
        return new Step(tools);
    }

    private static ToolReference? Reference(string? text, string path, Validator v)
    {
        if (!v.Required(text, path))
        {
            return null;
        }

        if (ToolReference.TryParse(text, out var reference))
        {
            return reference;
        }

        v.Error(path, $"'{text}' must be a tool id, optionally with a version: security-review@^1.0.0");
        return null;
    }

    private static ToolReference? Track(string text, string path, Validator v) =>
        text == "none" ? null : Reference(text, path, v);

    private static Relation? Relation(string? text, string path, Validator v) => text switch
    {
        null => null,
        "continue" => Pipelines.Relation.Continue,
        "pipe" => Pipelines.Relation.Pipe,
        "independent" => Pipelines.Relation.Independent,
        _ => Invalid<Relation?>(v, path, $"'{text}' isn't a relation (continue, pipe, or independent)", null),
    };

    private static InputNeed Need(string? text, string path, Validator v) => text switch
    {
        null or "optional" => InputNeed.Optional,
        "required" => InputNeed.Required,
        "none" => InputNeed.None,
        _ => Invalid(v, path, $"'{text}' must be required, optional, or none", InputNeed.Optional),
    };

    private static void Model(string? model, string path, Validator v)
    {
        if (model is not null)
        {
            v.Check(Identifiers.IsModelName(model), path, $"'{model}' isn't a model name (e.g. haiku, sonnet, opus, or a full model ID)");
        }
    }

    private static void Triggers(InstanceTriggers? triggers, Validator v)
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

    private static void When(ToolCondition? when, string path, Validator v)
    {
        if (when is not null)
        {
            v.Check(when.PathsChanged.All(p => !string.IsNullOrWhiteSpace(p)), $"{path}.paths_changed", "must not contain empty patterns");
        }
    }

    private static T Invalid<T>(Validator v, string path, string message, T fallback)
    {
        v.Error(path, message);
        return fallback;
    }

    // The file as written. Relations, inputs, and the workspace are read as text so a typo gets a clear message
    // listing the allowed values, instead of YAML's generic one.
    private sealed record PipelineYaml
    {
        public string Name { get; init; } = "";

        public string? Description { get; init; }

        public IReadOnlyList<RunMode>? Modes { get; init; }

        public InstanceTriggers? Triggers { get; init; }

        public string Adapter { get; init; } = "claude-code";

        public string? Model { get; init; }

        public SelectionMode Selection { get; init; } = SelectionMode.All;

        public InputYaml? Input { get; init; }

        public string? Track { get; init; }

        public string? Workspace { get; init; }

        public IReadOnlyList<CarYaml> Cars { get; init; } = [];

        public IReadOnlyList<ApprovedOutput> Outputs { get; init; } = [];

        public InstanceBudget? Budget { get; init; }
    }

    private sealed record InputYaml
    {
        public string? Task { get; init; }

        public string? Change { get; init; }
    }

    private sealed record CarYaml
    {
        public string Name { get; init; } = "";

        public string? After { get; init; }

        public string? Track { get; init; }

        public IReadOnlyList<StepYaml> Steps { get; init; } = [];
    }

    // A step is written either as one tool entry or as `parallel:` with several.
    private sealed record StepYaml
    {
        public string? Tool { get; init; }

        public string? Model { get; init; }

        public string? After { get; init; }

        public ToolCondition? When { get; init; }

        public IReadOnlyList<ToolEntryYaml>? Parallel { get; init; }
    }

    private sealed record ToolEntryYaml
    {
        public string? Tool { get; init; }

        public string? Model { get; init; }

        public string? After { get; init; }

        public ToolCondition? When { get; init; }
    }
}
