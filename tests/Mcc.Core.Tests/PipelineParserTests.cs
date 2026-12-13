using Mcc.Core.Pipelines;

namespace Mcc.Core.Tests;

/// <summary>The v2 pipeline format (ADR-0008): cars of steps, relations, tracks, models, input, workspace.</summary>
public class PipelineParserTests
{
    // ADR-0008's first example: discover, then two builders at once, then a review of both.
    private const string DevFeature = """
        name: dev-feature
        description: Discover, build two parts in parallel, review both.
        input:
          task: required
          change: optional
        model: sonnet
        track: mcc-default-track@^1
        workspace: in-place
        cars:
          - name: feature
            steps:
              - tool: discover@^1
                model: haiku
              - parallel:
                  - tool: build-frontend@^1
                    after: pipe
                  - tool: build-backend@^1
                    after: continue
              - tool: review-changes@^1
                after: pipe
          - name: check
            after: independent
            track: careful-review@^1
            steps:
              - parallel:
                  - tool: security-review@^1
                  - tool: correctness-review@^1
        outputs: [pr_review_comment, pr_summary_comment]
        """;

    private const string HelloOpposite = """
        name: hello-opposite
        input: { task: none, change: none }
        model: haiku
        track: none
        cars:
          - name: greet
            steps:
              - tool: say-hello@^1
              - tool: say-the-opposite@^1
                after: pipe
        """;

    private const string PrReview = """
        name: pr-review
        modes: [repo, local]
        triggers: { repo: { pull_request: [opened, synchronize, reopened] }, local: [manual] }
        input: { change: required }
        model: sonnet
        cars:
          - name: review
            steps:
              - parallel:
                  - tool: security-review@^1
                  - tool: correctness-review@^1
        outputs: [pr_review_comment, pr_summary_comment]
        """;

    private static Pipeline Valid(string yaml)
    {
        var result = PipelineParser.Parse(yaml);
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        return result.Value;
    }

    private static IReadOnlyList<string> ErrorPaths(string yaml) => [.. PipelineParser.Parse(yaml).Errors.Select(e => e.Path)];

    [Fact]
    public void Reads_cars_steps_and_relations()
    {
        var p = Valid(DevFeature);

        Assert.Equal(["feature", "check"], p.Cars.Select(c => c.Name));
        var feature = p.Cars[0];
        Assert.Equal(3, feature.Steps.Count);

        var discover = Assert.Single(feature.Steps[0].Tools);
        Assert.Equal((new ToolReference("discover", "^1"), Relation.Independent, "haiku"), (discover.Tool, discover.After, discover.Model));

        Assert.True(feature.Steps[1].IsParallel);
        Assert.Equal([("build-frontend", Relation.Pipe), ("build-backend", Relation.Continue)],
            feature.Steps[1].Tools.Select(t => (t.Tool.Id, t.After)));

        Assert.Equal(Relation.Pipe, Assert.Single(feature.Steps[2].Tools).After);

        var check = p.Cars[1];
        Assert.Equal((Relation.Independent, new ToolReference("careful-review", "^1")), (check.After, check.Track));
        Assert.All(check.Steps[0].Tools, t => Assert.Equal(Relation.Independent, t.After)); // the car's relation
    }

    [Fact]
    public void Reads_input_model_track_workspace_and_outputs()
    {
        var p = Valid(DevFeature);

        Assert.Equal(new PipelineInput(InputNeed.Required, InputNeed.Optional), p.Input);
        Assert.Equal("sonnet", p.Model);
        Assert.Equal(new ToolReference("mcc-default-track", "^1"), p.Track);
        Assert.Equal(WorkspaceMode.InPlace, p.Workspace);
        Assert.Equal([ApprovedOutput.PrReviewComment, ApprovedOutput.PrSummaryComment], p.Outputs);
        Assert.Equal(6, p.AllTools.Count());
    }

    [Fact]
    public void Hello_world_needs_no_input_and_no_track()
    {
        var p = Valid(HelloOpposite);

        Assert.Equal(new PipelineInput(InputNeed.None, InputNeed.None), p.Input);
        Assert.Null(p.Track);
        Assert.Equal([Relation.Independent, Relation.Pipe], p.AllTools.Select(t => t.After));
    }

    [Fact]
    public void Pr_review_converts_to_one_parallel_step()
    {
        var p = Valid(PrReview);

        Assert.Equal([RunMode.Repo, RunMode.Local], p.Modes);
        Assert.Equal(["opened", "synchronize", "reopened"], p.Triggers!.Repo!.PullRequest);
        var step = Assert.Single(Assert.Single(p.Cars).Steps);
        Assert.Equal(["security-review", "correctness-review"], step.Tools.Select(t => t.Tool.Id));
    }

    [Fact]
    public void Defaults_are_filled_in()
    {
        var p = Valid("""
            name: chain
            cars:
              - name: one
                steps:
                  - tool: a
                  - tool: b
                  - parallel:
                      - tool: c
                      - tool: d
                  - tool: e
              - name: two
                steps:
                  - tool: f
            """);

        Assert.Equal([RunMode.Local], p.Modes);
        Assert.Equal("claude-code", p.Adapter);
        Assert.Null(p.Model);
        Assert.Equal(Pipeline.DefaultTrack, p.Track);
        Assert.Equal(WorkspaceMode.InPlace, p.Workspace);
        Assert.Equal(new PipelineInput(InputNeed.Optional, InputNeed.Optional), p.Input);
        Assert.Equal("*", p.AllTools.First().Tool.Version); // no version: any

        // Inside a car: continue, but pipe after a step with several tools. Between cars: independent.
        Assert.Equal(
            [Relation.Independent, Relation.Continue, Relation.Continue, Relation.Continue, Relation.Pipe, Relation.Independent],
            p.AllTools.Select(t => t.After));
    }

    [Fact]
    public void Several_tools_may_continue_one_session()
    {
        var p = Valid("""
            name: forks
            cars:
              - name: one
                steps:
                  - tool: discover
                  - parallel:
                      - tool: a
                        after: continue
                      - tool: b
                        after: continue
            """);

        Assert.All(p.Cars[0].Steps[1].Tools, t => Assert.Equal(Relation.Continue, t.After));
    }

    [Fact]
    public void A_car_can_continue_from_the_previous_car()
    {
        var p = Valid("""
            name: handoff
            cars:
              - name: one
                steps: [{ tool: a }]
              - name: two
                after: continue
                steps: [{ tool: b }]
            """);

        Assert.Equal(Relation.Continue, p.Cars[1].Steps[0].Tools[0].After);
    }

    [Fact]
    public void Continuing_after_several_tools_is_an_error()
    {
        var inCar = ErrorPaths("""
            name: x
            cars:
              - name: one
                steps:
                  - parallel: [{ tool: a }, { tool: b }]
                  - tool: c
                    after: continue
            """);
        var acrossCars = ErrorPaths("""
            name: x
            cars:
              - name: one
                steps:
                  - parallel: [{ tool: a }, { tool: b }]
              - name: two
                after: continue
                steps: [{ tool: c }]
            """);

        Assert.Equal(["cars[0].steps[1].after"], inCar);
        Assert.Equal(["cars[1].after"], acrossCars);
    }

    [Fact]
    public void The_first_car_has_nothing_to_continue_or_pipe_from()
    {
        Assert.Equal(["cars[0].after"], ErrorPaths("name: x\ncars:\n  - name: one\n    after: pipe\n    steps: [{ tool: a }]\n"));
    }

    [Fact]
    public void Relations_of_a_cars_first_step_are_set_on_the_car()
    {
        Assert.Equal(["cars[0].steps[0].after"], ErrorPaths("name: x\ncars:\n  - name: one\n    steps:\n      - tool: a\n        after: pipe\n"));
    }

    [Fact]
    public void A_continuing_tool_keeps_the_sessions_model()
    {
        Assert.Equal(["cars[0].steps[1].model"], ErrorPaths("""
            name: x
            cars:
              - name: one
                steps:
                  - tool: a
                  - tool: b
                    model: opus
            """));
    }

    [Theory]
    [InlineData("      - tool: a\n        parallel: [{ tool: b }, { tool: c }]\n", "cars[0].steps[0]")]
    [InlineData("      - model: haiku\n", "cars[0].steps[0]")]
    [InlineData("      - parallel: [{ tool: a }]\n", "cars[0].steps[0].parallel")]
    [InlineData("      - parallel: [{ tool: a }, { tool: a }]\n", "cars[0].steps[0].parallel")]
    [InlineData("      - tool: Not A Tool\n", "cars[0].steps[0].tool")]
    [InlineData("      - tool: a@not-a-range\n", "cars[0].steps[0].tool")]
    [InlineData("      - tool: a\n      - tool: b\n        after: sideways\n", "cars[0].steps[1].after")]
    [InlineData("      - tool: a\n        model: \"not a model!\"\n", "cars[0].steps[0].model")]
    [InlineData("      - tool: a\n        when: { paths_changed: [\"\"] }\n", "cars[0].steps[0].when.paths_changed")]
    public void Step_problems_are_reported_at_their_path(string steps, string expectedPath)
    {
        var result = PipelineParser.Parse("name: x\ncars:\n  - name: one\n    steps:\n" + steps);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == expectedPath);
    }

    [Theory]
    [InlineData("name: Not A Slug", "name")]
    [InlineData("workspace: sandbox", "workspace")]
    [InlineData("input: { task: sometimes }", "input.task")]
    [InlineData("track: \"Bad Track\"", "track")]
    [InlineData("model: \"not a model!\"", "model")]
    [InlineData("modes: []", "modes")]
    [InlineData("budget: { max_cost_usd: 0 }", "budget.max_cost_usd")]
    [InlineData("outputs: [pr_review_comment, pr_review_comment]", "outputs")]
    [InlineData("triggers: { repo: { pull_request: [merged] } }", "triggers.repo.pull_request")]
    public void Pipeline_problems_are_reported_at_their_path(string line, string expectedPath)
    {
        var yaml = $"name: x\n{line}\ncars:\n  - name: one\n    steps: [{{ tool: a }}]\n";
        if (line.StartsWith("name:", StringComparison.Ordinal))
        {
            yaml = $"{line}\ncars:\n  - name: one\n    steps: [{{ tool: a }}]\n";
        }

        Assert.Contains(expectedPath, ErrorPaths(yaml));
    }

    [Fact]
    public void Cars_need_names_steps_and_no_repeats()
    {
        Assert.Equal(["cars"], ErrorPaths("name: x\ncars: []\n"));
        Assert.Equal(["cars[0].steps"], ErrorPaths("name: x\ncars:\n  - name: one\n    steps: []\n"));
        Assert.Contains("cars", ErrorPaths("name: x\ncars:\n  - name: one\n    steps: [{ tool: a }]\n  - name: one\n    steps: [{ tool: b }]\n"));
    }

    [Fact]
    public void The_old_stages_format_is_explained()
    {
        var result = PipelineParser.Parse("name: pr-review\nadapter: claude-code\nstages:\n  - name: review\n    tools: [{ id: a, version: \"1.0.0\" }]\n");

        var error = Assert.Single(result.Errors);
        Assert.Equal("stages", error.Path);
        Assert.Contains("cars:", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknown_keys_are_errors()
    {
        Assert.False(PipelineParser.Parse(PrReview + "\nshadow: []\n").IsValid);
        Assert.False(PipelineParser.Parse(PrReview.Replace("model: sonnet", "modle: sonnet", StringComparison.Ordinal)).IsValid);
    }

    [Theory]
    [InlineData("security-review", "security-review", "*")]
    [InlineData("security-review@^1.2.0", "security-review", "^1.2.0")]
    [InlineData(" a@1.0.0 ", "a", "1.0.0")]
    public void Tool_references_are_id_and_version(string text, string id, string version)
    {
        Assert.True(ToolReference.TryParse(text, out var reference));
        Assert.Equal(new ToolReference(id, version), reference);
    }

    [Theory]
    [InlineData("")]
    [InlineData("a@")]
    [InlineData("Security@1.0.0")]
    [InlineData("a@1.0.0@2")]
    public void Bad_tool_references_are_refused(string text)
    {
        Assert.False(ToolReference.TryParse(text, out _));
    }
}
