using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Mcc.Api.Instances;
using Mcc.Api.Tools;
using Mcc.Core.Instances;
using Mcc.Core.Serialization;
using Mcc.GitHub;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mcc.Api.Tests;

/// <summary>Instance configs in the database: import, save (with a pull request), history, and runs linked to versions.</summary>
public sealed class InstanceConfigTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Stands in for GitHub: records what would be delivered.</summary>
    private sealed class FakeDelivery : IInstanceDelivery
    {
        public string? NotConfiguredReason { get; set; }

        public Exception? Failure { get; set; }

        public List<(GitHubRepository Repo, string Name, string Yaml, int Version, string? Message)> Delivered { get; } = [];

        public Task<PullRequestLink?> DeliverAsync(GitHubRepository repo, string name, string yaml, int version, string? message, CancellationToken ct)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Delivered.Add((repo, name, yaml, version, message));
            return Task.FromResult<PullRequestLink?>(new PullRequestLink(7, $"https://github.test/{repo}/pull/7", Delivered.Count > 1));
        }
    }

    private readonly FakeDelivery _delivery = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public InstanceConfigTests(ApiFixture api)
    {
        _factory = api.Factory.WithWebHostBuilder(web =>
            web.ConfigureTestServices(services => services.AddSingleton<IInstanceDelivery>(_delivery)));
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFixture.Token);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task A_tool_knows_which_pipelines_use_it_now()
    {
        var (repo, id) = (UniqueRepo(), "used-" + Guid.NewGuid().ToString("N")[..8]);
        string[] yamls =
        [
            Yaml("in-a-step").Replace("security-review", id, StringComparison.Ordinal),
            Yaml("as-a-track", track: id),
            Yaml("not-any-more").Replace("security-review", id, StringComparison.Ordinal),
            Yaml("not-any-more"),
        ];
        foreach (var yaml in yamls)
        {
            Assert.Equal(HttpStatusCode.OK, (await PublishAsync(repo, yaml)).Status);
        }

        var (_, pipelines) = await GetAsync($"/api/tools/{id}/pipelines");

        Assert.Equal(["as-a-track", "in-a-step"], pipelines.EnumerateArray().Select(p => p.GetProperty("name").GetString()!));
    }

    private static string UniqueRepo() => "octo/inst-" + Guid.NewGuid().ToString("N")[..8];

    private static string Yaml(string name = "pr-review", string model = "sonnet", string toolVersion = "^1.0.0", string track = "none") => $"""
        # Review pipeline
        name: {name}
        modes: [repo, local]
        adapter: claude-code
        model: {model}
        track: {track}
        cars:
          - name: review
            steps:
              - tool: security-review@{toolVersion}
        outputs:
          - pr_summary_comment

        """.ReplaceLineEndings("\n"); // LF whatever this file's checkout uses, so tests can make a CRLF variant on purpose

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object body)
    {
        var response = await _client.PostAsJsonAsync(path, body, MccJson.Options, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> GetAsync(string path)
    {
        var response = await _client.GetAsync(path, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private Task<(HttpStatusCode Status, JsonElement Body)> PublishAsync(string? repo, string yaml) =>
        PostAsync("/api/instance-configs/publish", new PublishInstanceRequest(repo, yaml));

    private Task<(HttpStatusCode Status, JsonElement Body)> SaveAsync(string? repo, string yaml, int? baseVersion = null, string? message = null) =>
        PostAsync("/api/instance-configs", new SaveInstanceRequest(repo, yaml, baseVersion, message));

    private async Task<JsonElement> LatestAsync(string name, string repo)
    {
        var (status, body) = await GetAsync($"/api/instance-configs/{name}?repo={Uri.EscapeDataString(repo)}");
        Assert.Equal(HttpStatusCode.OK, status);
        return body;
    }

    [Fact]
    public async Task Validate_reports_errors_and_tool_warnings()
    {
        var (status, ok) = await PostAsync("/api/instance-configs/validate", new CheckInstanceRequest(Yaml(toolVersion: "^9.0.0")));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(ok.GetProperty("valid").GetBoolean());
        Assert.Equal("pr-review", ok.GetProperty("name").GetString());
        Assert.Equal(InstanceConfigHash.Compute(Yaml(toolVersion: "^9.0.0")), ok.GetProperty("content_hash").GetString());
        Assert.Single(ok.GetProperty("warnings").EnumerateArray()); // security-review: not published, or ^9 unsatisfiable

        var (_, bad) = await PostAsync("/api/instance-configs/validate", new CheckInstanceRequest("name: x\nadapter: 5\nstages: oops\n"));
        Assert.False(bad.GetProperty("valid").GetBoolean());
        Assert.Contains("cars:", bad.GetProperty("errors")[0].GetProperty("message").GetString(), StringComparison.Ordinal); // the old format is explained

        // Tracks are tools too: an unpublished one is a warning.
        var (_, tracked) = await PostAsync("/api/instance-configs/validate", new CheckInstanceRequest(Yaml(track: "house-rules@^1")));
        Assert.Contains(tracked.GetProperty("warnings").EnumerateArray(), w => w.GetString()!.StartsWith("house-rules", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Importing_from_the_repository_builds_a_version_history()
    {
        var repo = UniqueRepo();

        var (status, first) = await PublishAsync(repo, Yaml());
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, first.GetProperty("version").GetInt32());
        Assert.True(first.GetProperty("created").GetBoolean());

        var (_, same) = await PublishAsync(repo, Yaml().Replace("\n", "\r\n", StringComparison.Ordinal)); // a Windows checkout of the same file
        Assert.False(same.GetProperty("created").GetBoolean());

        var (_, second) = await PublishAsync(repo, Yaml(model: "opus"));
        Assert.Equal(2, second.GetProperty("version").GetInt32());

        var latest = await LatestAsync("pr-review", repo);
        Assert.Equal(2, latest.GetProperty("version").GetInt32());
        Assert.Contains("model: opus", latest.GetProperty("yaml").GetString(), StringComparison.Ordinal);
        Assert.Contains("# Review pipeline", latest.GetProperty("yaml").GetString(), StringComparison.Ordinal); // comments kept

        var instanceId = latest.GetProperty("instance_id").GetGuid();
        var (_, versions) = await GetAsync($"/api/instances/{instanceId}/versions");
        Assert.Equal([2, 1], versions.EnumerateArray().Select(v => v.GetProperty("number").GetInt32()));
        Assert.All(versions.EnumerateArray(), v => Assert.Equal("imported", v.GetProperty("source").GetString()));

        var (_, v1) = await GetAsync($"/api/instances/{instanceId}/versions/1");
        Assert.Contains("model: sonnet", v1.GetProperty("yaml").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\r", v1.GetProperty("yaml").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Saving_opens_a_pull_request_then_adds_a_version()
    {
        var repo = UniqueRepo();
        await PublishAsync(repo, Yaml());

        var (status, saved) = await SaveAsync(repo, Yaml(model: "opus"), baseVersion: 1, message: "Try opus");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(2, saved.GetProperty("version").GetProperty("version").GetInt32());
        Assert.Equal($"https://github.test/{repo}/pull/7", saved.GetProperty("pull_request").GetProperty("url").GetString());

        var (target, name, yaml, version, message) = Assert.Single(_delivery.Delivered);
        Assert.Equal((repo, "pr-review", 2, "Try opus"), (target.ToString(), name, version, message));
        Assert.Contains("model: opus", yaml, StringComparison.Ordinal);

        var latest = await LatestAsync("pr-review", repo);
        var (_, history) = await GetAsync($"/api/instances/{latest.GetProperty("instance_id").GetGuid()}/versions");
        var newest = history[0];
        Assert.Equal("human", newest.GetProperty("source").GetString());
        Assert.Equal("Try opus", newest.GetProperty("message").GetString());
        Assert.Equal($"https://github.test/{repo}/pull/7", newest.GetProperty("pull_request_url").GetString());
    }

    [Fact]
    public async Task Saving_creates_a_new_instance()
    {
        var repo = UniqueRepo();

        var (status, saved) = await SaveAsync(repo, Yaml(name: "nightly-review"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(1, saved.GetProperty("version").GetProperty("version").GetInt32());
        Assert.Equal("nightly-review", (await LatestAsync("nightly-review", repo)).GetProperty("name").GetString());
    }

    [Fact]
    public async Task A_stale_base_version_is_refused()
    {
        var repo = UniqueRepo();
        await PublishAsync(repo, Yaml());
        await PublishAsync(repo, Yaml(model: "opus"));

        var (status, body) = await SaveAsync(repo, Yaml(model: "haiku"), baseVersion: 1);

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("reload", body.GetProperty("title").GetString(), StringComparison.Ordinal);
        Assert.Empty(_delivery.Delivered);
    }

    [Fact]
    public async Task When_the_pull_request_fails_nothing_is_saved()
    {
        var repo = UniqueRepo();
        await PublishAsync(repo, Yaml());
        _delivery.Failure = new GitHubApiException(HttpStatusCode.NotFound, "GitHub answered 404: Not Found");

        var (status, body) = await SaveAsync(repo, Yaml(model: "opus"));

        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Contains("wasn't saved", body.GetProperty("title").GetString(), StringComparison.Ordinal);
        Assert.Equal(1, (await LatestAsync("pr-review", repo)).GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Local_only_instances_and_unconfigured_delivery_save_without_a_pull_request()
    {
        var (_, local) = await SaveAsync(null, Yaml(name: "local-" + Guid.NewGuid().ToString("N")[..8]));
        Assert.Contains("local-only", local.GetProperty("note").GetString(), StringComparison.Ordinal);

        _delivery.NotConfiguredReason = "no GitHub token";
        var (status, unconfigured) = await SaveAsync(UniqueRepo(), Yaml());
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(JsonValueKind.Null, unconfigured.GetProperty("pull_request").ValueKind);
        Assert.Contains("no GitHub token", unconfigured.GetProperty("note").GetString(), StringComparison.Ordinal);

        Assert.Empty(_delivery.Delivered);
    }

    [Fact]
    public async Task Saving_the_latest_content_again_changes_nothing()
    {
        var repo = UniqueRepo();
        await PublishAsync(repo, Yaml());

        var (_, body) = await SaveAsync(repo, Yaml());

        Assert.False(body.GetProperty("version").GetProperty("created").GetBoolean());
        Assert.Equal("no changes", body.GetProperty("note").GetString());
        Assert.Empty(_delivery.Delivered);
    }

    [Theory]
    [InlineData("not a repo")]
    [InlineData("octo/repo/extra")]
    public async Task Bad_repositories_are_refused(string repo)
    {
        var (status, _) = await SaveAsync(repo, Yaml());

        Assert.Equal(HttpStatusCode.BadRequest, status);
    }

    [Fact]
    public async Task Invalid_configs_are_refused_with_errors()
    {
        var (status, body) = await PublishAsync(UniqueRepo(), "name: Not A Slug\n");

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.NotEmpty(body.GetProperty("errors").EnumerateArray());
    }

    [Fact]
    public async Task Unknown_configs_are_404()
    {
        var (status, _) = await GetAsync($"/api/instance-configs/pr-review?repo={UniqueRepo()}");

        Assert.Equal(HttpStatusCode.NotFound, status);
    }

    [Fact]
    public async Task Runs_are_linked_to_the_config_version_they_used()
    {
        var repo = UniqueRepo();
        await PublishAsync(repo, Yaml());
        await PublishAsync(repo, Yaml(model: "opus"));
        var run = new SampleRun(repo, instanceHash: InstanceConfigHash.Compute(Yaml(model: "opus")));
        var upload = await _client.PostAsync("/api/events", new StringContent(SampleRun.Json(run.Events), Encoding.UTF8, "application/json"), Ct);
        upload.EnsureSuccessStatusCode();

        var latest = await LatestAsync("pr-review", repo);
        var instanceId = latest.GetProperty("instance_id").GetGuid();
        var (_, versions) = await GetAsync($"/api/instances/{instanceId}/versions");
        Assert.Equal([1, 0], versions.EnumerateArray().Select(v => v.GetProperty("runs").GetInt32()));

        var (_, instance) = await GetAsync($"/api/instances/{instanceId}");
        Assert.Equal(2, instance.GetProperty("instance").GetProperty("config_version").GetInt32());

        var (_, detail) = await GetAsync($"/api/runs/{run.RunId}");
        Assert.Equal(2, detail.GetProperty("config_version").GetInt32());
        Assert.Equal(InstanceConfigHash.Compute(Yaml(model: "opus")), detail.GetProperty("instance_hash").GetString());
        Assert.Equal(instanceId, detail.GetProperty("run").GetProperty("instance_id").GetGuid());
    }
}
