using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Mcc.Core.Telemetry;

namespace Mcc.Api.Tests;

/// <summary>The read endpoints the dashboard's screens use: instances, instance detail, tools, and tool versions.</summary>
public sealed class DashboardReadTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HttpClient _client = api.CreateAuthorizedClient();

    private static string UniqueRepo() => "acme/dash-" + Guid.NewGuid().ToString("N")[..8];

    private static string UniquePrefix() => "d" + Guid.NewGuid().ToString("N")[..6] + "-";

    private async Task SendAsync(IEnumerable<TelemetryEvent> events)
    {
        var response = await _client.PostAsync("/api/events", new StringContent(SampleRun.Json(events), Encoding.UTF8, "application/json"), Ct);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Empty(body.GetProperty("rejected").EnumerateArray());
    }

    private async Task<JsonElement> GetAsync(string path) => await _client.GetFromJsonAsync<JsonElement>(path, Ct);

    private async Task<JsonElement> InstanceFor(string repo) =>
        (await GetAsync("/api/instances")).EnumerateArray().Single(i => i.GetProperty("repo").GetString() == repo);

    [Fact]
    public async Task Instances_show_run_count_and_the_latest_run()
    {
        var repo = UniqueRepo();
        var older = new SampleRun(repo);
        var newer = new SampleRun(repo);
        await SendAsync(older.Events);
        await SendAsync(newer.Events);

        var instance = await InstanceFor(repo);

        Assert.Equal("pr-review", instance.GetProperty("name").GetString());
        Assert.Equal(2, instance.GetProperty("run_count").GetInt32());
        var last = instance.GetProperty("last_run");
        Assert.Equal(newer.RunId, last.GetProperty("id").GetGuid());
        Assert.Equal("partial", last.GetProperty("status").GetString());
        Assert.Equal(2, last.GetProperty("findings").GetInt32());
    }

    [Fact]
    public async Task Instances_are_ordered_by_most_recent_activity()
    {
        var quiet = UniqueRepo();
        var busy = UniqueRepo();
        await SendAsync(new SampleRun(quiet).Events);
        await SendAsync(new SampleRun(busy).Events);

        var repos = (await GetAsync("/api/instances")).EnumerateArray().Select(i => i.GetProperty("repo").GetString()).ToList();

        Assert.True(repos.IndexOf(busy) < repos.IndexOf(quiet));
    }

    [Fact]
    public async Task Instance_detail_counts_runs_by_outcome_and_totals_findings_and_cost()
    {
        var repo = UniqueRepo();
        var first = new SampleRun(repo);
        var second = new SampleRun(repo);
        var stillRunning = new SampleRun(repo);
        await SendAsync(first.Events);
        await SendAsync(second.Events);
        await SendAsync([stillRunning.RunStarted]);
        var id = (await InstanceFor(repo)).GetProperty("id").GetGuid();

        var detail = await GetAsync($"/api/instances/{id}");

        var runs = detail.GetProperty("runs");
        Assert.Equal(2, runs.GetProperty("partial").GetInt32());
        Assert.Equal(1, runs.GetProperty("running").GetInt32());
        Assert.Equal(0, runs.GetProperty("failed").GetInt32());
        Assert.Equal(4, detail.GetProperty("findings").GetInt32());
        Assert.Equal(0.80m, detail.GetProperty("cost_usd").GetDecimal());
        Assert.Equal(3, detail.GetProperty("instance").GetProperty("run_count").GetInt32());

        var recent = detail.GetProperty("recent_runs").EnumerateArray().Select(r => r.GetProperty("id").GetGuid()).ToList();
        Assert.Equal(stillRunning.RunId, recent[0]); // newest first
        Assert.Equal(3, recent.Count);
    }

    [Fact]
    public async Task Total_cost_is_unknown_when_a_run_did_not_report_one()
    {
        var repo = UniqueRepo();
        var withCost = new SampleRun(repo);
        var withoutCost = new SampleRun(repo);
        await SendAsync(withCost.Events);
        await SendAsync(withoutCost.Events.Select(e => e is RunCompleted c ? c with { Usage = null } : e));
        var id = (await InstanceFor(repo)).GetProperty("id").GetGuid();

        var detail = await GetAsync($"/api/instances/{id}");

        Assert.False(detail.TryGetProperty("cost_usd", out var cost) && cost.ValueKind == JsonValueKind.Number);
    }

    [Fact]
    public async Task Runs_can_be_listed_for_one_instance()
    {
        var repo = UniqueRepo();
        var sample = new SampleRun(repo);
        await SendAsync(sample.Events);
        await SendAsync(new SampleRun(UniqueRepo()).Events);
        var id = (await InstanceFor(repo)).GetProperty("id").GetGuid();

        var runs = await GetAsync($"/api/runs?instance_id={id}");

        Assert.Equal([sample.RunId], runs.EnumerateArray().Select(r => r.GetProperty("id").GetGuid()));
        var run = runs[0];
        Assert.Equal(id, run.GetProperty("instance_id").GetGuid());
        Assert.Equal(12, run.GetProperty("pull_request").GetInt32());
    }

    [Fact]
    public async Task Tool_detail_has_every_version_with_content_and_usage()
    {
        var prefix = UniquePrefix();
        var sample = new SampleRun(UniqueRepo(), prefix);
        await SendAsync(sample.Events);

        var security = await GetAsync($"/api/tools/{sample.Security.ToolId}");
        var version = Assert.Single(security.GetProperty("versions").EnumerateArray());
        Assert.Equal(sample.Security.ContentHash, version.GetProperty("content_hash").GetString());
        Assert.Equal($"id: {sample.Security.ToolId}", version.GetProperty("manifest").GetString());
        var usage = version.GetProperty("usage");
        Assert.Equal((1, 0, 2), (usage.GetProperty("tool_runs").GetInt32(), usage.GetProperty("invalid_outputs").GetInt32(), usage.GetProperty("findings").GetInt32()));
        Assert.Equal(JsonValueKind.String, usage.GetProperty("last_used_at").ValueKind);

        // No snapshot for this one yet: it ran, but its content isn't known.
        var correctness = Assert.Single((await GetAsync($"/api/tools/{sample.Correctness.ToolId}")).GetProperty("versions").EnumerateArray());
        Assert.False(correctness.TryGetProperty("manifest", out var manifest) && manifest.ValueKind == JsonValueKind.String);
        Assert.Equal(1, correctness.GetProperty("usage").GetProperty("invalid_outputs").GetInt32());
    }

    [Fact]
    public async Task Files_of_a_version_seen_only_in_telemetry_are_rebuilt_from_its_snapshot()
    {
        var sample = new SampleRun(UniqueRepo(), UniquePrefix());
        await SendAsync(sample.Events);
        var security = (await GetAsync($"/api/tools/{sample.Security.ToolId}")).GetProperty("versions")[0].GetProperty("id").GetGuid();
        var correctness = (await GetAsync($"/api/tools/{sample.Correctness.ToolId}")).GetProperty("versions")[0].GetProperty("id").GetGuid();

        var files = await GetAsync($"/api/tools/{sample.Security.ToolId}/versions/{security}/files");

        Assert.False(files.GetProperty("complete").GetBoolean());
        Assert.Equal(["tool.yaml", "SKILL.md", "output.schema.json"],
            files.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("path").GetString()));

        // No snapshot: nothing to show.
        var missing = await _client.GetAsync($"/api/tools/{sample.Correctness.ToolId}/versions/{correctness}/files", Ct);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task Tool_versions_are_listed_newest_first()
    {
        var prefix = UniquePrefix();
        var first = new SampleRun(UniqueRepo(), prefix);
        var second = new SampleRun(UniqueRepo(), prefix);
        await SendAsync(first.Events);
        await SendAsync(second.Events);

        var hashes = (await GetAsync($"/api/tools/{first.Security.ToolId}")).GetProperty("versions").EnumerateArray()
            .Select(v => v.GetProperty("content_hash").GetString()).ToList();

        Assert.Equal([second.Security.ContentHash, first.Security.ContentHash], hashes);
    }

    [Fact]
    public async Task Version_detail_lists_the_runs_that_used_it()
    {
        var sample = new SampleRun(UniqueRepo(), UniquePrefix());
        await SendAsync(sample.Events);
        var versionId = (await GetAsync($"/api/tools/{sample.Security.ToolId}")).GetProperty("versions")[0].GetProperty("id").GetGuid();

        var detail = await GetAsync($"/api/tools/{sample.Security.ToolId}/versions/{versionId}");

        var run = Assert.Single(detail.GetProperty("recent_runs").EnumerateArray());
        Assert.Equal(sample.RunId, run.GetProperty("run_id").GetGuid());
        Assert.Equal(sample.SecurityRunId, run.GetProperty("tool_run_id").GetGuid());
        Assert.Equal("pr-review", run.GetProperty("instance").GetString());
        Assert.Equal(2, run.GetProperty("finding_count").GetInt32());
    }

    [Theory]
    [InlineData("/api/instances/00000000-0000-0000-0000-000000000001")]
    [InlineData("/api/tools/no-such-tool")]
    [InlineData("/api/tools/no-such-tool/versions/00000000-0000-0000-0000-000000000001")]
    public async Task Unknown_things_are_404(string path)
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync(path, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_version_of_a_different_tool_is_404()
    {
        var sample = new SampleRun(UniqueRepo(), UniquePrefix());
        await SendAsync(sample.Events);
        var versionId = (await GetAsync($"/api/tools/{sample.Security.ToolId}")).GetProperty("versions")[0].GetProperty("id").GetGuid();

        var response = await _client.GetAsync($"/api/tools/{sample.Correctness.ToolId}/versions/{versionId}", Ct);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
