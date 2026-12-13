using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Tests;

public sealed class IngestionTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string json, HttpClient? client = null)
    {
        client ??= api.CreateAuthorizedClient();
        var response = await client.PostAsync("/api/events", new StringContent(json, Encoding.UTF8, "application/json"), Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length > 0 ? JsonDocument.Parse(text).RootElement.Clone() : default);
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(IEnumerable<TelemetryEvent> events) => PostAsync(SampleRun.Json(events));

    [Fact]
    public async Task A_whole_run_is_stored_and_projected()
    {
        var sample = new SampleRun();

        var (status, body) = await PostAsync(sample.Events);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(sample.Events.Count, body.GetProperty("accepted").GetInt32());
        Assert.Equal(0, body.GetProperty("duplicates").GetInt32());
        Assert.Empty(body.GetProperty("rejected").EnumerateArray());

        await using var db = api.CreateDbContext();
        var run = await db.Runs
            .Include(r => r.Instance)
            .Include(r => r.ToolRuns)
            .Include(r => r.Skips)
            .Include(r => r.Findings)
            .Include(r => r.Outputs)
            .SingleAsync(r => r.Id == sample.RunId, Ct);

        Assert.Equal("pr-review", run.Instance!.Name);
        Assert.Equal(sample.Repo, run.Instance.Repo);
        Assert.Equal(RunStatus.Partial, run.Status);
        Assert.Equal(0.40m, run.CostUsd);
        Assert.Equal("main", run.DiffBase);
        Assert.Equal(2, run.ToolRuns.Count);
        Assert.Single(run.Skips);
        Assert.Equal(2, run.Findings.Count);
        Assert.Equal("comment-987", run.Outputs.Single().Target);
        Assert.Equal(sample.Events.Count, await db.Events.CountAsync(e => e.RunId == sample.RunId, Ct));
    }

    [Fact]
    public async Task A_pipelines_v2_run_keeps_its_task_outputs_sessions_and_changes()
    {
        var sample = new SampleRun();
        var sessionId = sample.SecurityRunId.ToString();
        var appJs = new FileChange("src/app.js", FileChangeStatus.Modified, 3, 1);
        TelemetryEvent[] events =
        [
            sample.RunStarted with { Task = "Add a dark mode toggle." },
            sample.Snapshot,
            sample.Skipped with { Step = 2 },
            sample.SecurityCompleted with
            {
                Stage = "build", Step = 1, Relation = Core.Pipelines.Relation.Independent, SessionId = sessionId,
                Abilities = [ToolAbility.Read, ToolAbility.Edit], OutputFormat = OutputFormat.Text, Output = "Added the toggle.",
                DeniedTools = ["Bash"], ChangedFiles = [appJs], ChangesShared = false,
            },
            .. sample.Findings,
            sample.CorrectnessCompleted,
            sample.Output,
            new RunChanges
            {
                InstanceId = "pr-review", RunId = sample.RunId, Mode = RunMode.Repo, Repo = sample.Repo,
                Workspace = Core.Pipelines.WorkspaceMode.Isolated, Files = [appJs],
                Diff = "--- a/src/app.js\n+++ b/src/app.js\n", DiffTruncated = true, Timestamp = sample.RunCompleted.Timestamp.AddSeconds(-1),
            },
            sample.RunCompleted,
        ];

        var (status, body) = await PostAsync(events);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(body.GetProperty("rejected").EnumerateArray());

        var detail = await api.CreateAuthorizedClient().GetFromJsonAsync<JsonElement>($"/api/runs/{sample.RunId}", Ct);
        Assert.Equal("Add a dark mode toggle.", detail.GetProperty("task").GetString());

        var changes = detail.GetProperty("changes");
        Assert.Equal("isolated", changes.GetProperty("workspace").GetString());
        Assert.Equal("src/app.js", changes.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Equal(3, changes.GetProperty("files")[0].GetProperty("added").GetInt32());
        Assert.StartsWith("--- a/src/app.js", changes.GetProperty("diff").GetString(), StringComparison.Ordinal);
        Assert.True(changes.GetProperty("diff_truncated").GetBoolean());

        var tool = detail.GetProperty("tool_runs").EnumerateArray().Single(t => t.GetProperty("tool_id").GetString() == sample.Security.ToolId);
        Assert.Equal("build", tool.GetProperty("stage").GetString());
        Assert.Equal(1, tool.GetProperty("step").GetInt32());
        Assert.Equal("independent", tool.GetProperty("relation").GetString());
        Assert.Equal(sessionId, tool.GetProperty("session_id").GetString());
        Assert.Equal(["read", "edit"], tool.GetProperty("abilities").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal("text", tool.GetProperty("output_format").GetString());
        Assert.Equal("Added the toggle.", tool.GetProperty("output").GetString());
        Assert.Equal("Bash", tool.GetProperty("denied_tools")[0].GetString());
        Assert.Equal("modified", tool.GetProperty("changed_files")[0].GetProperty("status").GetString());
        Assert.False(tool.GetProperty("changes_shared").GetBoolean());
        Assert.Equal(2, detail.GetProperty("skipped")[0].GetProperty("step").GetInt32());

        await using var db = api.CreateDbContext();
        Assert.True(await db.Events.AnyAsync(e => e.RunId == sample.RunId && e.Type == "run.changes", Ct));
    }

    [Fact]
    public async Task A_format_v1_run_has_no_v2_details()
    {
        var sample = new SampleRun();
        await PostAsync(sample.Events);

        var detail = await api.CreateAuthorizedClient().GetFromJsonAsync<JsonElement>($"/api/runs/{sample.RunId}", Ct);

        Assert.Equal(JsonValueKind.Null, detail.GetProperty("changes").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("task").ValueKind);
        Assert.Equal(JsonValueKind.Null, detail.GetProperty("tool_runs")[0].GetProperty("step").ValueKind);
    }

    [Fact]
    public async Task Snapshots_fill_in_tool_version_content()
    {
        var sample = new SampleRun();

        await PostAsync(sample.Events);

        await using var db = api.CreateDbContext();
        var security = await db.ToolVersions.SingleAsync(v => v.ContentHash == sample.Security.ContentHash, Ct);
        Assert.Equal("id: security-review", security.Manifest);
        Assert.Contains("Review.", security.Instructions, StringComparison.Ordinal);

        // Correctness had no snapshot in this batch: the version exists (it ran) but its content is unknown yet.
        var correctness = await db.ToolVersions.SingleAsync(v => v.ContentHash == sample.Correctness.ContentHash, Ct);
        Assert.Null(correctness.Manifest);
    }

    [Fact]
    public async Task A_snapshot_arriving_later_completes_an_existing_version()
    {
        var sample = new SampleRun();
        await PostAsync(sample.Events);

        var later = new ToolSnapshot
        {
            InstanceId = "pr-review", RunId = sample.RunId, Mode = RunMode.Repo, Repo = sample.Repo,
            Tool = sample.Correctness, Manifest = "id: correctness-review", Instructions = "x",
        };
        var (_, body) = await PostAsync([later]);

        Assert.Equal(1, body.GetProperty("accepted").GetInt32());
        await using var db = api.CreateDbContext();
        Assert.Equal(1, await db.ToolVersions.CountAsync(v => v.ContentHash == sample.Correctness.ContentHash, Ct));
        Assert.Equal("id: correctness-review", (await db.ToolVersions.SingleAsync(v => v.ContentHash == sample.Correctness.ContentHash, Ct)).Manifest);
    }

    [Fact]
    public async Task Sending_the_same_events_again_stores_nothing_new()
    {
        var sample = new SampleRun();
        await PostAsync(sample.Events);

        var (status, body) = await PostAsync(sample.Events);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(0, body.GetProperty("accepted").GetInt32());
        Assert.Equal(sample.Events.Count, body.GetProperty("duplicates").GetInt32());
        await using var db = api.CreateDbContext();
        Assert.Equal(2, await db.Findings.CountAsync(f => f.RunId == sample.RunId, Ct));
    }

    [Fact]
    public async Task Events_out_of_order_within_a_batch_are_sorted_out()
    {
        var sample = new SampleRun();

        var (_, body) = await PostAsync(sample.Events.Reverse());

        Assert.Equal(sample.Events.Count, body.GetProperty("accepted").GetInt32());
        Assert.Empty(body.GetProperty("rejected").EnumerateArray());
    }

    [Fact]
    public async Task Events_for_a_run_that_has_not_started_are_rejected_and_can_be_resent()
    {
        var sample = new SampleRun();

        var (_, early) = await PostAsync([sample.SecurityCompleted]);
        var rejection = Assert.Single(early.GetProperty("rejected").EnumerateArray());
        Assert.Contains("run.started", rejection.GetProperty("error").GetString(), StringComparison.Ordinal);
        Assert.Equal(sample.SecurityCompleted.EventId, rejection.GetProperty("event_id").GetGuid());

        await PostAsync([sample.RunStarted]);
        var (_, retry) = await PostAsync([sample.SecurityCompleted]);

        Assert.Equal(1, retry.GetProperty("accepted").GetInt32());
    }

    [Fact]
    public async Task Findings_need_their_tool_run_first()
    {
        var sample = new SampleRun();
        await PostAsync([sample.RunStarted]);

        var (_, body) = await PostAsync([sample.Findings[0]]);

        var rejection = Assert.Single(body.GetProperty("rejected").EnumerateArray());
        Assert.Contains("tool.completed", rejection.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task One_bad_event_does_not_block_the_rest()
    {
        var sample = new SampleRun();
        var events = JsonSerializer.Deserialize<List<JsonElement>>(SampleRun.Json(sample.Events))!;
        events.Insert(2, JsonDocument.Parse("""{ "type": "tool.completed", "event_id": "not-a-guid" }""").RootElement);
        events.Insert(0, JsonDocument.Parse("""{ "type": "made.up", "run_id": "00000000-0000-0000-0000-000000000000" }""").RootElement);

        var (status, body) = await PostAsync(JsonSerializer.Serialize(events));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(sample.Events.Count, body.GetProperty("accepted").GetInt32());
        var rejected = body.GetProperty("rejected").EnumerateArray().ToList();
        Assert.Equal(2, rejected.Count);
        Assert.Equal([0, 3], rejected.Select(r => r.GetProperty("index").GetInt32()));
        Assert.All(rejected, r => Assert.StartsWith("invalid event", r.GetProperty("error").GetString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_run_started_twice_with_different_events_is_rejected()
    {
        var sample = new SampleRun();
        await PostAsync([sample.RunStarted]);

        var (_, body) = await PostAsync([sample.RunStarted with { EventId = Guid.CreateVersion7() }]);

        Assert.Contains("already started", Assert.Single(body.GetProperty("rejected").EnumerateArray()).GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runs_of_the_same_instance_and_repo_share_one_instance_row()
    {
        var repo = "acme/shared-" + Guid.NewGuid().ToString("N")[..8];
        await PostAsync(new SampleRun(repo).Events);
        await PostAsync(new SampleRun(repo).Events);

        await using var db = api.CreateDbContext();
        Assert.Equal(1, await db.Instances.CountAsync(i => i.Repo == repo, Ct));
        Assert.Equal(2, await db.Runs.CountAsync(r => r.Repo == repo, Ct));
    }

    [Fact]
    public async Task Concurrent_uploads_that_create_the_same_rows_all_succeed()
    {
        // All eight runs need the same new instance row and the same three new tool rows at the same moment.
        var repo = "acme/race-" + Guid.NewGuid().ToString("N")[..8];
        var prefix = "race" + Guid.NewGuid().ToString("N")[..6] + "-";
        var samples = Enumerable.Range(0, 8).Select(_ => new SampleRun(repo, prefix)).ToList();

        var results = await Task.WhenAll(samples.Select(s => PostAsync(s.Events)));

        Assert.All(results, r => Assert.Empty(r.Body.GetProperty("rejected").EnumerateArray()));
        await using var db = api.CreateDbContext();
        Assert.Equal(1, await db.Instances.CountAsync(i => i.Repo == repo, Ct));
        Assert.Equal(8, await db.Runs.CountAsync(r => r.Repo == repo, Ct));
        Assert.Equal(3, await db.Tools.CountAsync(t => t.Id.StartsWith(prefix), Ct));
    }

    [Theory]
    [InlineData("""{ "not": "an array" }""")]
    [InlineData("42")]
    public async Task Body_must_be_an_array(string json)
    {
        var (status, _) = await PostAsync(json);

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task Empty_batch_is_fine()
    {
        var (status, body) = await PostAsync("[]");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(0, body.GetProperty("accepted").GetInt32());
    }

    [Fact]
    public async Task Run_detail_shows_everything_recorded()
    {
        var sample = new SampleRun();
        await PostAsync(sample.Events);

        var detail = await api.CreateAuthorizedClient().GetFromJsonAsync<JsonElement>($"/api/runs/{sample.RunId}", Ct);

        Assert.Equal("partial", detail.GetProperty("run").GetProperty("status").GetString());
        Assert.Equal(2, detail.GetProperty("tool_runs").GetArrayLength());
        var invalid = detail.GetProperty("tool_runs").EnumerateArray().Single(t => t.GetProperty("tool_id").GetString() == "correctness-review");
        Assert.False(invalid.GetProperty("valid_output").GetBoolean());
        Assert.Equal("findings[0].severity: is required", invalid.GetProperty("validation_errors")[0].GetString());
        Assert.Equal("condition", detail.GetProperty("skipped")[0].GetProperty("reason").GetString());
        Assert.Equal("critical", detail.GetProperty("findings")[0].GetProperty("severity").GetString());
        Assert.Equal("pr_review_comment", detail.GetProperty("outputs")[0].GetProperty("output_type").GetString());
    }

    [Fact]
    public async Task Unknown_run_is_404()
    {
        var response = await api.CreateAuthorizedClient().GetAsync($"/api/runs/{Guid.NewGuid()}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Run_list_filters_by_repo_newest_first()
    {
        var repo = "acme/list-" + Guid.NewGuid().ToString("N")[..8];
        var first = new SampleRun(repo);
        await PostAsync(first.Events);
        var second = new SampleRun(repo);
        await PostAsync(second.Events);

        var runs = await api.CreateAuthorizedClient().GetFromJsonAsync<JsonElement>($"/api/runs?repo={repo}", Ct);

        Assert.Equal(2, runs.GetArrayLength());
        var ids = runs.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToList();
        Assert.Contains(first.RunId, ids);
        Assert.Contains(second.RunId, ids);
        Assert.Equal(2, runs[0].GetProperty("findings").GetInt32());
    }

    [Fact]
    public async Task Tools_list_shows_versions_and_whether_content_is_known()
    {
        var sample = new SampleRun();
        await PostAsync(sample.Events);

        var tools = await api.CreateAuthorizedClient().GetFromJsonAsync<JsonElement>("/api/tools", Ct);

        var versions = tools.EnumerateArray().Single(t => t.GetProperty("id").GetString() == "security-review").GetProperty("versions").EnumerateArray();
        var version = versions.Single(v => v.GetProperty("content_hash").GetString() == sample.Security.ContentHash);
        Assert.True(version.GetProperty("has_content").GetBoolean());
        Assert.Equal("imported", version.GetProperty("source").GetString());
    }
}

public sealed class AuthTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(null)]
    [InlineData("Bearer wrong-token")]
    [InlineData("Basic dGVzdC10b2tlbg==")]
    [InlineData("Bearer ")]
    public async Task Api_requires_a_valid_token(string? authorization)
    {
        var client = api.Factory.CreateClient();
        if (authorization is not null)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorization);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/runs", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/events", new StringContent("[]", Encoding.UTF8, "application/json"), Ct)).StatusCode);
    }

    [Fact]
    public async Task Health_does_not_need_a_token()
    {
        Assert.Equal(HttpStatusCode.OK, (await api.Factory.CreateClient().GetAsync("/health", Ct)).StatusCode);
    }

    [Fact]
    public async Task With_no_tokens_configured_the_api_refuses_everything()
    {
        await using var factory = api.Factory.WithWebHostBuilder(web => web.UseSetting("Api:Tokens:0", ""));
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFixture.Token);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/runs", Ct)).StatusCode);
    }
}
