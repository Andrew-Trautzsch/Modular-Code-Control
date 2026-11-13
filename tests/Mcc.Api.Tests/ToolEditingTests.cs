using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mcc.Api.Tools;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;
using Mcc.GitHub;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mcc.Api.Tests;

/// <summary>The tool editor's API: validate, save candidates, promote (with a pull request), retire.</summary>
public sealed class ToolEditingTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Stands in for GitHub: records what would be delivered.</summary>
    private sealed class FakeDelivery : IToolDelivery
    {
        public string? NotConfiguredReason { get; set; }

        public string? Target => NotConfiguredReason is null ? "octo/tools@main:tools/" : null;

        public Exception? Failure { get; set; }

        public bool RepositoryAlreadyHasIt { get; set; }

        public List<(ToolPackage Package, string? PreviouslyLive)> Delivered { get; } = [];

        public Task<PullRequestLink?> DeliverAsync(ToolPackage package, string? previouslyLive, CancellationToken ct)
        {
            if (Failure is not null)
            {
                throw Failure;
            }

            Delivered.Add((package, previouslyLive));
            return Task.FromResult(RepositoryAlreadyHasIt ? null : new PullRequestLink(Delivered.Count, $"https://github.test/pull/{Delivered.Count}", false));
        }
    }

    private readonly FakeDelivery _delivery = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public ToolEditingTests(ApiFixture api)
    {
        _factory = api.Factory.WithWebHostBuilder(web =>
            web.ConfigureTestServices(services => services.AddSingleton<IToolDelivery>(_delivery)));
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFixture.Token);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> PostAsync(string path, object? body = null)
    {
        var response = await _client.PostAsJsonAsync(path, body ?? new { }, MccJson.Options, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private async Task<JsonElement> GetAsync(string path) => await _client.GetFromJsonAsync<JsonElement>(path, Ct);

    private Task<(HttpStatusCode Status, JsonElement Body)> SaveAsync(string toolId, PublishToolRequest package, Guid? baseVersionId = null) =>
        PostAsync($"/api/tools/{toolId}/candidates", new SaveCandidateRequest(package.Files, baseVersionId));

    private Task<(HttpStatusCode Status, JsonElement Body)> PromoteAsync(string toolId, Guid versionId) =>
        PostAsync($"/api/tools/{toolId}/versions/{versionId}/promote");

    private Task<(HttpStatusCode Status, JsonElement Body)> RetireAsync(string toolId, Guid versionId) =>
        PostAsync($"/api/tools/{toolId}/versions/{versionId}/retire");

    /// <summary>A tool whose 1.0.0 is live (published), and a saved 1.1.0 candidate.</summary>
    private async Task<(string ToolId, Guid Live, Guid Candidate)> LiveAndCandidateAsync()
    {
        var id = TestTools.UniqueId("edit");
        var (_, published) = await PostAsync("/api/tools/publish", TestTools.Package(id, "1.0.0"));
        Assert.Equal("live", published.GetProperty("status").GetString());
        var live = (await GetAsync($"/api/tools/{id}")).GetProperty("versions")[0].GetProperty("id").GetGuid();

        var (status, candidate) = await SaveAsync(id, TestTools.Package(id, "1.1.0", "\nAlso check logging.\n"), live);
        Assert.Equal(HttpStatusCode.OK, status);
        return (id, live, candidate.GetProperty("version_id").GetGuid());
    }

    private async Task<string> StatusOf(string toolId, Guid versionId) =>
        (await GetAsync($"/api/tools/{toolId}/versions/{versionId}")).GetProperty("version").GetProperty("status").GetString()!;

    [Fact]
    public async Task A_saved_versions_files_are_its_full_package()
    {
        var (id, _, candidate) = await LiveAndCandidateAsync();

        var files = await GetAsync($"/api/tools/{id}/versions/{candidate}/files");

        Assert.True(files.GetProperty("complete").GetBoolean());
        Assert.Equal("1.1.0", files.GetProperty("version").GetString());
        var expected = TestTools.Package(id, "1.1.0", "\nAlso check logging.\n").Files;
        var actual = files.GetProperty("files").EnumerateArray()
            .ToDictionary(f => f.GetProperty("path").GetString()!, f => f.GetProperty("content").GetString()!);
        Assert.Equal(expected.Select(f => f.Path).Order(), actual.Keys.Order());
        Assert.EndsWith("Also check logging.\n", actual["SKILL.md"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_reports_the_package_or_every_problem()
    {
        var id = TestTools.UniqueId("val");
        var good = TestTools.Package(id, "2.0.0");

        var (_, ok) = await PostAsync($"/api/tools/validate?toolId={id}", good);
        Assert.True(ok.GetProperty("valid").GetBoolean());
        Assert.Equal("2.0.0", ok.GetProperty("version").GetString());
        Assert.Equal(64, ok.GetProperty("content_hash").GetString()!.Length);

        var (_, wrongId) = await PostAsync("/api/tools/validate?toolId=some-other-tool", good);
        Assert.False(wrongId.GetProperty("valid").GetBoolean());

        var broken = new PublishToolRequest([.. good.Files.Where(f => f.Path != "SKILL.md")]);
        var (status, bad) = await PostAsync("/api/tools/validate", broken);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(bad.GetProperty("valid").GetBoolean());
        Assert.Contains(bad.GetProperty("errors").EnumerateArray(), e => e.GetProperty("path").GetString() == "SKILL.md");
    }

    [Fact]
    public async Task Candidates_are_saved_but_runs_only_get_them_when_pinned()
    {
        var (id, live, candidate) = await LiveAndCandidateAsync();

        Assert.Equal("candidate", await StatusOf(id, candidate));
        var detail = (await GetAsync($"/api/tools/{id}/versions/{candidate}")).GetProperty("version");
        Assert.Equal(live, detail.GetProperty("base_version_id").GetGuid());
        Assert.True(detail.GetProperty("has_package").GetBoolean());

        var forRange = await GetAsync($"/api/tools/{id}/package?version=%5E1.0.0");
        Assert.Equal("1.0.0", forRange.GetProperty("version").GetString());
        var pinned = await GetAsync($"/api/tools/{id}/package?version=1.1.0");
        Assert.Equal("candidate", pinned.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Saving_the_same_content_again_changes_nothing()
    {
        var id = TestTools.UniqueId("edit");
        var package = TestTools.Package(id, "1.0.0");
        var (_, first) = await SaveAsync(id, package);

        var (status, again) = await SaveAsync(id, package);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(again.GetProperty("changed").GetBoolean());
        Assert.Equal(first.GetProperty("version_id").GetGuid(), again.GetProperty("version_id").GetGuid());
    }

    [Fact]
    public async Task Saving_refuses_a_reused_version_number_a_wrong_id_and_a_foreign_base()
    {
        var (id, live, _) = await LiveAndCandidateAsync();

        var (reused, _) = await SaveAsync(id, TestTools.Package(id, "1.1.0", "\nDifferent.\n"));
        Assert.Equal(HttpStatusCode.Conflict, reused);

        var (wrongId, _) = await SaveAsync(id, TestTools.Package("someone-else", "3.0.0"));
        Assert.Equal(HttpStatusCode.BadRequest, wrongId);

        var other = TestTools.UniqueId("edit");
        var (foreignBase, body) = await SaveAsync(other, TestTools.Package(other, "1.0.0"), live);
        Assert.Equal(HttpStatusCode.BadRequest, foreignBase);
        Assert.Equal("base_version_id", body.GetProperty("errors")[0].GetProperty("path").GetString());
    }

    [Fact]
    public async Task Promoting_opens_a_pull_request_then_makes_the_version_live()
    {
        var (id, live, candidate) = await LiveAndCandidateAsync();

        var (status, promoted) = await PromoteAsync(id, candidate);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("live", promoted.GetProperty("version").GetProperty("status").GetString());
        Assert.Equal("1.0.0", promoted.GetProperty("previously_live").GetString());
        Assert.Equal("https://github.test/pull/1", promoted.GetProperty("pull_request").GetProperty("url").GetString());

        var (package, previouslyLive) = Assert.Single(_delivery.Delivered);
        Assert.Equal((id, "1.1.0", "1.0.0"), (package.Id, package.Version, previouslyLive));
        Assert.Contains("Also check logging.", package.SkillText, StringComparison.Ordinal);

        Assert.Equal("retired", await StatusOf(id, live));
        var detail = (await GetAsync($"/api/tools/{id}/versions/{candidate}")).GetProperty("version");
        Assert.Equal("https://github.test/pull/1", detail.GetProperty("pull_request_url").GetString());
        Assert.NotEqual(JsonValueKind.Null, detail.GetProperty("promoted_at").ValueKind);
        var forRange = await GetAsync($"/api/tools/{id}/package?version=%5E1.0.0");
        Assert.Equal("1.1.0", forRange.GetProperty("version").GetString());
    }

    [Fact]
    public async Task When_the_pull_request_fails_nothing_is_promoted()
    {
        var (id, live, candidate) = await LiveAndCandidateAsync();
        _delivery.Failure = new GitHubApiException(HttpStatusCode.Forbidden, "GitHub answered 403: Resource not accessible");

        var (status, body) = await PromoteAsync(id, candidate);

        Assert.Equal(HttpStatusCode.BadGateway, status);
        Assert.Contains("wasn't promoted", body.GetProperty("title").GetString(), StringComparison.Ordinal);
        Assert.Equal("live", await StatusOf(id, live));
        Assert.Equal("candidate", await StatusOf(id, candidate));
    }

    [Fact]
    public async Task Without_github_configured_promoting_still_works_and_says_why_there_is_no_pull_request()
    {
        var (id, _, candidate) = await LiveAndCandidateAsync();
        _delivery.NotConfiguredReason = "no GitHub token";

        var (status, body) = await PromoteAsync(id, candidate);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("pull_request").ValueKind);
        Assert.Contains("no GitHub token", body.GetProperty("note").GetString(), StringComparison.Ordinal);
        Assert.Empty(_delivery.Delivered);
    }

    [Fact]
    public async Task When_the_repository_already_has_the_version_no_pull_request_is_needed()
    {
        var (id, _, candidate) = await LiveAndCandidateAsync();
        _delivery.RepositoryAlreadyHasIt = true;

        var (_, body) = await PromoteAsync(id, candidate);

        Assert.Equal("live", body.GetProperty("version").GetProperty("status").GetString());
        Assert.Contains("already has this version", body.GetProperty("note").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Promoting_a_retired_version_rolls_back_to_it()
    {
        var (id, live, candidate) = await LiveAndCandidateAsync();
        await PromoteAsync(id, candidate);

        var (status, body) = await PromoteAsync(id, live);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("1.1.0", body.GetProperty("previously_live").GetString());
        Assert.Equal("live", await StatusOf(id, live));
        Assert.Equal("retired", await StatusOf(id, candidate));
        Assert.Equal("1.0.0", _delivery.Delivered[^1].Package.Version);
    }

    [Fact]
    public async Task Promoting_the_live_version_changes_nothing()
    {
        var (id, live, _) = await LiveAndCandidateAsync();

        var (status, body) = await PromoteAsync(id, live);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("version").GetProperty("changed").GetBoolean());
        Assert.Empty(_delivery.Delivered);
    }

    [Fact]
    public async Task Candidates_can_be_retired_but_the_live_version_cannot()
    {
        var (id, live, candidate) = await LiveAndCandidateAsync();

        var (retired, body) = await RetireAsync(id, candidate);
        Assert.Equal(HttpStatusCode.OK, retired);
        Assert.Equal("retired", body.GetProperty("status").GetString());

        var (again, againBody) = await RetireAsync(id, candidate);
        Assert.Equal(HttpStatusCode.OK, again);
        Assert.False(againBody.GetProperty("changed").GetBoolean());

        var (retireLive, problem) = await RetireAsync(id, live);
        Assert.Equal(HttpStatusCode.Conflict, retireLive);
        Assert.Contains("promote another version", problem.GetProperty("title").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delivery_status_says_where_promoted_tools_go()
    {
        var configured = (await GetAsync("/api/delivery")).GetProperty("tools");
        Assert.True(configured.GetProperty("configured").GetBoolean());
        Assert.Equal("octo/tools@main:tools/", configured.GetProperty("target").GetString());

        _delivery.NotConfiguredReason = "no GitHub token";
        var off = (await GetAsync("/api/delivery")).GetProperty("tools");
        Assert.False(off.GetProperty("configured").GetBoolean());
        Assert.Equal("no GitHub token", off.GetProperty("reason").GetString());
    }

    [Fact]
    public async Task Unknown_versions_are_404()
    {
        var (id, _, _) = await LiveAndCandidateAsync();

        var (promote, _) = await PromoteAsync(id, Guid.NewGuid());
        var (retire, _) = await RetireAsync(id, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.NotFound, promote);
        Assert.Equal(HttpStatusCode.NotFound, retire);
    }
}
