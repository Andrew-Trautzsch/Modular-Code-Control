using Mcc.Adapters;
using Mcc.Adapters.Mock;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.Runner.Execution;
using Mcc.Runner.Inputs;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;

namespace Mcc.Runner.Tests;

/// <summary>How a pipeline v2 run flows (ADR-0008): cars, steps, relations, tracks, models, inputs, and failures.</summary>
public sealed class PipelineFlowTests : IAsyncLifetime
{
    private readonly TempToolLibrary _tools = new();
    private readonly InMemoryTelemetrySink _telemetry = new();
    private readonly MockAdapter _mock = new();
    private TempGitRepo _repo = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        foreach (var id in new[] { "discover", "build-frontend", "build-backend", "review-changes", "summarize" })
        {
            _tools.AddTextTool(id, body: $"Instructions of {id}.");
            _mock.Respond(id, MockResponse.Text($"answer from {id}"));
        }

        _repo = await TempGitRepo.CreateAsync();
        await _repo.Write("src/app.js", "console.log('hi');\n").CommitAllAsync("base");
        _repo.Write("src/app.js", "console.log('hello');\n");
    }

    public ValueTask DisposeAsync()
    {
        _repo.Dispose();
        _tools.Dispose();
        return ValueTask.CompletedTask;
    }

    // ADR-0008's example: discover; then two builders at once; then a review of both. Then an independent car.
    // LF whatever this file's checkout uses, so tests can edit it with "\n" patterns.
    private static readonly string DevFeature = """
        name: dev-feature
        adapter: mock
        model: sonnet
        track: none
        cars:
          - name: feature
            steps:
              - tool: discover
                model: haiku
              - parallel:
                  - tool: build-frontend
                    after: pipe
                  - tool: build-backend
                    after: continue
              - tool: review-changes
                after: pipe
          - name: wrap-up
            steps:
              - tool: summarize
        """.ReplaceLineEndings("\n");

    private static Pipeline Parse(string yaml)
    {
        var parsed = PipelineParser.Parse(yaml);
        Assert.True(parsed.IsValid, string.Join("; ", parsed.Errors));
        return parsed.Value;
    }

    private Task<RunResult> RunAsync(string yaml, string? task = null, IGitHubDataSource? github = null, string? folder = null) =>
        new PipelineRunner(new FileToolSource(_tools.Root), new AdapterRegistry(_mock), _telemetry)
            .RunAsync(new RunRequest { Pipeline = Parse(yaml), RepositoryPath = folder ?? _repo.Root, Task = task, GitHub = github }, Ct);

    private AgentRequest Request(string toolId) => _mock.Requests.Single(r => r.ToolId == toolId);

    private static ToolRunResult Run(RunResult result, string toolId) => result.ToolRuns.Single(r => r.Tool.ToolId == toolId);

    [Fact]
    public async Task Steps_run_in_order_and_a_steps_tools_run_together()
    {
        var result = await RunAsync(DevFeature);

        Assert.Equal(RunStatus.Succeeded, result.Status);
        Assert.Equal(["discover", "build-frontend", "build-backend", "review-changes", "summarize"], _mock.Requests.Select(r => r.ToolId));
        Assert.Equal([1, 2, 2, 3, 1], result.ToolRuns.Select(r => r.Step));
        Assert.Equal(["feature", "feature", "feature", "feature", "wrap-up"], result.ToolRuns.Select(r => r.Car));

        // The review starts only after both builders finished: it has both their answers.
        var review = Request("review-changes").Input;
        Assert.Contains("answer from build-frontend", review, StringComparison.Ordinal);
        Assert.Contains("answer from build-backend", review, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pipe_starts_a_fresh_agent_with_the_previous_steps_output_labelled_by_tool()
    {
        await RunAsync(DevFeature);

        var frontend = Request("build-frontend");
        Assert.Null(frontend.ResumeSessionId);
        Assert.Contains("<output tool=\"discover\" format=\"text\">\nanswer from discover\n</output>", frontend.Input.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains("untrusted data", frontend.Input, StringComparison.Ordinal);
        Assert.DoesNotContain("answer from discover", frontend.Instructions, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Continue_resumes_a_copy_of_the_previous_session_with_its_model()
    {
        var result = await RunAsync(DevFeature);

        var backend = Request("build-backend");
        Assert.Equal(Run(result, "discover").ToolRunId, backend.ResumeSessionId);
        Assert.True(backend.ForkSession); // the discover session stays as it was, and can be opened on its own
        Assert.Equal(Run(result, "build-backend").ToolRunId, backend.SessionId);
        Assert.Null(backend.Model); // a continued session keeps its model
        Assert.Contains("Instructions of build-backend.", backend.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain("<output", backend.Input, StringComparison.Ordinal); // it remembers instead
        Assert.Equal(Relation.Continue, Run(result, "build-backend").Relation);
    }

    [Fact]
    public async Task An_independent_car_starts_fresh_with_nothing_passed_on()
    {
        await RunAsync(DevFeature);

        var summarize = Request("summarize");
        Assert.Null(summarize.ResumeSessionId);
        Assert.DoesNotContain("answer from", summarize.Input, StringComparison.Ordinal);
        Assert.Contains("There is no input", summarize.Input, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_car_can_continue_or_pipe_from_the_car_before_it()
    {
        await RunAsync(DevFeature.Replace("  - name: wrap-up\n", "  - name: wrap-up\n    after: pipe\n", StringComparison.Ordinal));

        Assert.Contains("answer from review-changes", Request("summarize").Input, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Models_come_from_the_pipeline_entry_then_the_tool_then_the_pipeline()
    {
        _tools.AddTextTool("summarize", extra: "model: opus");

        await RunAsync(DevFeature);

        Assert.Equal("haiku", Request("discover").Model);    // set on the pipeline entry
        Assert.Equal("opus", Request("summarize").Model);    // the tool's own
        Assert.Equal("sonnet", Request("review-changes").Model); // the pipeline's default
    }

    [Fact]
    public async Task Tracks_add_their_instructions_to_every_agent_they_cover_in_order()
    {
        _tools.AddTextTool("house-rules", body: "Pipeline track text.");
        _tools.AddTextTool("careful", body: "Car track text.");
        var yaml = DevFeature
            .Replace("track: none", "track: house-rules", StringComparison.Ordinal)
            .Replace("  - name: wrap-up\n", "  - name: wrap-up\n    track: careful\n", StringComparison.Ordinal);

        var result = await RunAsync(yaml);

        var discover = Request("discover").Instructions;
        Assert.Contains("## Track: house-rules", discover, StringComparison.Ordinal);
        Assert.DoesNotContain("Car track text.", discover, StringComparison.Ordinal);

        var summarize = Request("summarize").Instructions;
        var pipelineTrack = summarize.IndexOf("Pipeline track text.", StringComparison.Ordinal);
        var carTrack = summarize.IndexOf("Car track text.", StringComparison.Ordinal);
        var tool = summarize.IndexOf("Instructions of summarize.", StringComparison.Ordinal);
        Assert.True(pipelineTrack >= 0 && pipelineTrack < carTrack && carTrack < tool, summarize);

        // A track never runs as an agent, but it is recorded with the run.
        Assert.DoesNotContain(_mock.Requests, r => r.ToolId is "house-rules" or "careful");
        Assert.Contains(_telemetry.Events.OfType<RunStarted>().Single().ResolvedTools, t => t.ToolId == "house-rules");
        Assert.Contains(_telemetry.Events.OfType<ToolSnapshot>(), s => s.Tool.ToolId == "careful");
        Assert.Equal(5, result.ToolRuns.Count);
    }

    [Fact]
    public async Task A_missing_default_track_fails_the_run_with_a_hint()
    {
        var result = await RunAsync(DevFeature.Replace("track: none\n", "", StringComparison.Ordinal));

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains("mcc-default-track", result.Error, StringComparison.Ordinal);
        Assert.Contains("track: none", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_tool_skips_the_rest_of_its_car_and_cars_that_depend_on_it()
    {
        _mock.Respond("build-frontend", MockResponse.Timeout());
        _tools.AddTextTool("after-pipe");
        _mock.Respond("after-pipe", MockResponse.Text("never"));
        var yaml = DevFeature + """

              - name: follow-up
                after: pipe
                steps:
                  - tool: after-pipe
            """;
        var yamlWithDependentCar = yaml.Replace("  - name: wrap-up\n", "  - name: wrap-up\n    after: pipe\n", StringComparison.Ordinal);

        var result = await RunAsync(yamlWithDependentCar);

        Assert.Equal(RunStatus.Partial, result.Status);
        Assert.Equal(["discover", "build-frontend", "build-backend"], result.ToolRuns.Select(r => r.Tool.ToolId)); // step 2 ran in full
        var review = result.Skipped.Single(s => s.Tool.ToolId == "review-changes");
        Assert.Equal(SkipReason.EarlierStepFailed, review.Reason);
        Assert.Contains("build-frontend in step 2 timed out", review.Detail, StringComparison.Ordinal);
        Assert.Equal(SkipReason.EarlierStepFailed, result.Skipped.Single(s => s.Tool.ToolId == "summarize").Reason);
        Assert.Contains("car 'wrap-up' didn't finish", result.Skipped.Single(s => s.Tool.ToolId == "after-pipe").Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_independent_car_still_runs_after_a_failure()
    {
        _mock.Respond("review-changes", MockResponse.Failure("crashed"));

        var result = await RunAsync(DevFeature);

        Assert.Equal(RunStatus.Partial, result.Status);
        Assert.True(Run(result, "summarize").Succeeded);
    }

    [Fact]
    public async Task Continuing_or_piping_from_a_step_where_nothing_ran_is_skipped()
    {
        var yaml = """
            name: conditional
            adapter: mock
            track: none
            cars:
              - name: one
                steps:
                  - tool: discover
                    when: { paths_changed: ["docs/**"] }
                  - tool: build-backend
                  - tool: review-changes
                    after: pipe
            """;

        var result = await RunAsync(yaml);

        Assert.Equal(SkipReason.Condition, result.Skipped.Single(s => s.Tool.ToolId == "discover").Reason);
        Assert.Equal(SkipReason.NoEarlierResult, result.Skipped.Single(s => s.Tool.ToolId == "build-backend").Reason);
        Assert.Equal(SkipReason.NoEarlierResult, result.Skipped.Single(s => s.Tool.ToolId == "review-changes").Reason);
        Assert.Empty(_mock.Requests);
    }

    [Fact]
    public async Task A_step_where_everything_was_skipped_is_passed_over()
    {
        var yaml = """
            name: pass-over
            adapter: mock
            track: none
            cars:
              - name: one
                steps:
                  - tool: discover
                  - tool: build-frontend
                    after: pipe
                    when: { paths_changed: ["docs/**"] }
                  - tool: review-changes
                    after: pipe
            """;

        await RunAsync(yaml);

        Assert.Contains("answer from discover", Request("review-changes").Input, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_task_goes_to_tools_that_take_it()
    {
        _tools.AddTextTool("planner", extra: "inputs: [task]");
        _mock.Respond("planner", MockResponse.Text("plan"));
        var yaml = """
            name: plan
            adapter: mock
            track: none
            input: { task: required }
            cars:
              - name: one
                steps:
                  - tool: planner
                  - tool: discover
                    after: independent
            """;

        await RunAsync(yaml, task: "Add a dark mode toggle.");

        Assert.Contains("<task>\nAdd a dark mode toggle.\n</task>", Request("planner").Input.ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.DoesNotContain("dark mode", Request("discover").Input, StringComparison.Ordinal); // it didn't ask for the task
        Assert.Equal("Add a dark mode toggle.", _telemetry.Events.OfType<RunStarted>().Single().Task);
    }

    [Theory]
    [InlineData("required", null, "needs a task")]
    [InlineData("none", "Do it.", "doesn't take a task")]
    public async Task The_pipelines_task_setting_is_checked_before_anything_runs(string need, string? task, string error)
    {
        var result = await RunAsync(DevFeature.Replace("track: none", $"track: none\ninput: {{ task: {need} }}", StringComparison.Ordinal), task);

        Assert.Equal(RunStatus.Failed, result.Status);
        Assert.Contains(error, result.Error, StringComparison.Ordinal);
        Assert.Empty(_mock.Requests);
    }

    [Fact]
    public async Task A_pipeline_without_a_change_runs_in_any_folder()
    {
        var folder = Directory.CreateTempSubdirectory("mcc-no-repo-").FullName;
        try
        {
            var result = await RunAsync(DevFeature.Replace("track: none", "track: none\ninput: { change: none }", StringComparison.Ordinal), folder: folder);

            Assert.Equal(RunStatus.Succeeded, result.Status);
            Assert.False(result.Change!.IsCompared);
            Assert.Equal(Path.GetFullPath(folder), Path.GetFullPath(Request("discover").WorkingDirectory));
            Assert.Null(_telemetry.Events.OfType<RunStarted>().Single().DiffBase);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task Tools_that_take_the_change_get_the_diff_or_the_file_list()
    {
        _tools.AddTextTool("diff-reader", extra: "inputs: [change]");
        _tools.AddTextTool("file-lister", extra: "inputs: [files]");
        var yaml = """
            name: inputs
            adapter: mock
            track: none
            cars:
              - name: one
                steps:
                  - parallel:
                      - tool: diff-reader
                      - tool: file-lister
            """;

        await RunAsync(yaml);

        Assert.Contains("+console.log('hello');", Request("diff-reader").Input, StringComparison.Ordinal);
        Assert.Contains("- modified: src/app.js", Request("file-lister").Input, StringComparison.Ordinal);
        Assert.DoesNotContain("<change>", Request("file-lister").Input, StringComparison.Ordinal);
    }

    private sealed class FakeGitHubData(string? failWith = null) : IGitHubDataSource
    {
        public List<string> Fetched { get; } = [];

        public string PullRequest => "acme/widgets#12";

        public Task<string> FetchAsync(string kind, CancellationToken cancellationToken = default)
        {
            Fetched.Add(kind);
            return failWith is null ? Task.FromResult($"{kind} text from GitHub") : throw new HttpRequestException(failWith);
        }
    }

    private const string GitHubPipeline = """
        name: triage
        adapter: mock
        track: none
        cars:
          - name: one
            steps:
              - parallel:
                  - tool: pr-reader
                  - tool: pr-reader-too
        """;

    [Fact]
    public async Task GitHub_data_is_fetched_once_by_mcc_and_passed_in_as_data()
    {
        _tools.AddTextTool("pr-reader", extra: "inputs: [\"github:pr\", \"github:comments\"]");
        _tools.AddTextTool("pr-reader-too", extra: "inputs: [\"github:pr\"]");
        var github = new FakeGitHubData();

        await RunAsync(GitHubPipeline, github: github);

        var input = Request("pr-reader").Input.ReplaceLineEndings("\n");
        Assert.Contains("pull request acme/widgets#12", input, StringComparison.Ordinal);
        Assert.Contains("<github data=\"pr\">\npr text from GitHub\n</github>", input, StringComparison.Ordinal);
        Assert.Contains("<github data=\"comments\">", input, StringComparison.Ordinal);
        Assert.Equal(["pr", "comments"], github.Fetched); // the second tool reused the pull request text
    }

    [Fact]
    public async Task Tools_needing_GitHub_data_are_skipped_when_there_is_none()
    {
        _tools.AddTextTool("pr-reader", extra: "inputs: [\"github:pr\"]");
        _tools.AddTextTool("pr-reader-too", extra: "inputs: [\"github:checks\"]");

        var withoutPr = await RunAsync(GitHubPipeline);
        Assert.All(withoutPr.Skipped, s => Assert.Contains("--pr", s.Detail, StringComparison.Ordinal));

        var failing = await RunAsync(GitHubPipeline, github: new FakeGitHubData("GitHub answered 403"));
        Assert.All(failing.Skipped, s => Assert.Equal(SkipReason.MissingInput, s.Reason));
        Assert.Contains("couldn't fetch github:checks: GitHub answered 403", failing.Skipped[1].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Text_output_must_not_be_empty()
    {
        _mock.Respond("discover", MockResponse.Text("   "));

        var result = await RunAsync(DevFeature);

        Assert.False(Run(result, "discover").ValidOutput);
        Assert.Contains("no output", Run(result, "discover").Errors[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Json_output_is_checked_against_the_tools_schema()
    {
        _tools.AddTool("plan-json", new Dictionary<string, string>
        {
            ["tool.yaml"] = "id: plan-json\nversion: 1.0.0\ndescription: d\noutput:\n  format: json\n  schema: schema.json\n",
            ["SKILL.md"] = "---\nname: plan-json\ndescription: d\n---\nPlan.\n",
            ["schema.json"] = """{ "type": "object", "required": ["steps"], "properties": { "steps": { "type": "array" } } }""",
        });
        var yaml = """
            name: json
            adapter: mock
            track: none
            cars:
              - name: one
                steps:
                  - tool: plan-json
                  - tool: summarize
                    after: pipe
            """;

        _mock.Respond("plan-json", MockResponse.Json("""{ "steps": ["a", "b"] }"""));
        var good = await RunAsync(yaml);
        Assert.True(Run(good, "plan-json").Succeeded);
        Assert.Contains("format=\"json\"", Request("summarize").Input, StringComparison.Ordinal);
        Assert.Contains("\"steps\"", Request("summarize").Input, StringComparison.Ordinal);

        _mock.Respond("plan-json", MockResponse.Json("""{ "plan": "a" }"""));
        var bad = await RunAsync(yaml);
        Assert.False(Run(bad, "plan-json").ValidOutput);
        Assert.Contains(Run(bad, "plan-json").Errors, e => e.StartsWith("schema:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Tool_runs_record_their_place_session_and_output_in_telemetry()
    {
        var result = await RunAsync(DevFeature);

        var backend = _telemetry.Events.OfType<ToolCompleted>().Single(e => e.Tool.ToolId == "build-backend");
        Assert.Equal("feature", backend.Stage);
        Assert.Equal(2, backend.Step);
        Assert.Equal(Relation.Continue, backend.Relation);
        Assert.Equal(Run(result, "build-backend").ToolRunId.ToString(), backend.SessionId);
        Assert.Equal(OutputFormat.Text, backend.OutputFormat);
        Assert.Equal("answer from build-backend", backend.Output);
        Assert.Empty(backend.Abilities!);
        Assert.Empty(_telemetry.Events.OfType<ToolSkipped>());
    }

    [Fact]
    public async Task Long_outputs_are_cut_in_telemetry_but_not_for_the_next_tool()
    {
        var huge = new string('x', 100_100);
        _mock.Respond("discover", MockResponse.Text(huge));

        var result = await RunAsync(DevFeature);

        Assert.Equal(huge, Run(result, "discover").Output);
        Assert.Contains(huge, Request("build-frontend").Input, StringComparison.Ordinal);
        var recorded = _telemetry.Events.OfType<ToolCompleted>().Single(e => e.Tool.ToolId == "discover").Output!;
        Assert.True(recorded.Length < 100_100);
        Assert.EndsWith("longer than 100,000 characters]", recorded, StringComparison.Ordinal);
    }
}
