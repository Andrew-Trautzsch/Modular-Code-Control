using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mcc.Adapters;
using Mcc.Adapters.Mock;
using Mcc.Api.Data;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Api.Watches;
using Mcc.Core.Instances;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;
using Mcc.GitHub;
using Mcc.Runner.Git;
using Mcc.Runner.Outputs;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mcc.Api.Tests;

/// <summary>
/// Pipelines watching repositories' pull requests (milestone 6), with a fake GitHub: pull request lists the tests set,
/// checkouts from a local repository, canned agents, and a publisher that records instead of posting.
/// </summary>
public sealed class WatchTests : IAsyncLifetime
{
    private const int DailyLimit = 3;

    private readonly FakeLister _github = new();
    private readonly FakeToken _token = new();
    private readonly FakeAdapters _adapters = new();
    private readonly PullRequestCheckout _checkout = new();
    private readonly FakePublishers _publishers = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public WatchTests(ApiFixture api)
    {
        _factory = api.Factory.WithWebHostBuilder(web =>
        {
            web.UseSetting("Watches:DailyRunLimit", DailyLimit.ToString(System.Globalization.CultureInfo.InvariantCulture));
            web.ConfigureTestServices(services =>
            {
                services.AddSingleton<IPullRequestLister>(_github);
                services.AddSingleton<IGitHubTokenSource>(_token);
                services.AddSingleton<IRunAdapters>(_adapters);
                services.AddSingleton<IRepositoryCheckout>(_checkout);
                services.AddSingleton<IRunPublishers>(_publishers);
            });
        });
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFixture.Token);
    }

    public async ValueTask InitializeAsync()
    {
        var tool = new PublishToolRequest(
        [
            new ToolFileDto("tool.yaml", $"id: {Reviewer}\nversion: 1.0.0\ndescription: Test tool.\nabilities: [read]\ninputs: [change]\noutput:\n  format: text\n"),
            new ToolFileDto("SKILL.md", $"---\nname: {Reviewer}\ndescription: Test tool.\n---\nReview it.\n"),
        ]);
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync("/api/tools/publish", tool, MccJson.Options, Ct)).StatusCode);
        _adapters.Mock.Respond(Reviewer, MockResponse.Text("Looks fine."));
        await _checkout.CreateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        _checkout.Dispose();
    }

    private string Reviewer => $"reviewer-{_suffix}";

    private string Repo => $"acme/widgets-{_suffix}";

    private string Pipeline(string name, string extra = "") =>
        $"name: {name}-{_suffix}\nmodes: [repo, local]\n{extra}adapter: mock\ntrack: none\ninput: {{ change: required }}\ncars:\n  - name: review\n    steps:\n      - tool: {Reviewer}\n";

    private async Task<Guid> SavePipelineAsync(string yaml)
    {
        var response = await _client.PostAsJsonAsync("/api/instance-configs/publish", new PublishInstanceRequest(null, yaml), MccJson.Options, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("instance_id").GetGuid();
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> CreateAsync(Guid instanceId, string repo, bool post = false)
    {
        var response = await _client.PostAsJsonAsync("/api/watches", new { instance_id = instanceId, repo, post_results = post }, MccJson.Options, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private async Task<JsonElement> CheckAsync(Guid watchId)
    {
        var response = await _client.PostAsync($"/api/watches/{watchId}/check", null, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
    }

    private static Guid IdOf(JsonElement detail) => detail.GetProperty("watch").GetProperty("id").GetGuid();

    private static List<(int Number, string Event, string Outcome)> Events(JsonElement detail) =>
        [.. detail.GetProperty("events").EnumerateArray().Reverse()
            .Select(e => (e.GetProperty("number").GetInt32(), e.GetProperty("event").GetString()!, e.GetProperty("outcome").GetString()!))];

    [Fact]
    public async Task A_new_watch_notes_what_is_open_and_then_sees_new_pull_requests_and_pushes()
    {
        _github.Set(Repo, Pr(1, "a1"), Pr(2, "b1", draft: true));
        var (status, created) = await CreateAsync(await SavePipelineAsync(Pipeline("watched")), Repo);

        Assert.Equal(HttpStatusCode.Created, status);
        Assert.Empty(created.GetProperty("events").EnumerateArray()); // what's already open doesn't run
        Assert.Equal(2, created.GetProperty("watch").GetProperty("open_pull_requests").GetInt32());
        Assert.NotEqual(JsonValueKind.Null, created.GetProperty("watch").GetProperty("checked_at").ValueKind);
        Assert.Equal(["opened", "synchronize", "reopened", "ready_for_review"],
            created.GetProperty("watch").GetProperty("triggers").EnumerateArray().Select(t => t.GetString()));
        var id = IdOf(created);

        // Nothing changed: GitHub answers "not modified".
        var calls = _github.Calls;
        Assert.Empty(Events(await CheckAsync(id)));
        Assert.Equal(calls + 1, _github.Calls);
        Assert.Equal(1, _github.NotModified);

        // A push to #1, #2 marked ready, and a new draft #3.
        _github.Set(Repo, Pr(1, "a2"), Pr(2, "b1"), Pr(3, "c1", draft: true));
        Assert.Equal([(1, "synchronize", "started"), (2, "ready_for_review", "started"), (3, "opened", "draft")], Events(await CheckAsync(id)));

        // #1 is closed, then reopened; a push to the draft.
        _github.Set(Repo, Pr(2, "b1"), Pr(3, "c2", draft: true));
        var afterClose = await CheckAsync(id);
        Assert.Equal(2, afterClose.GetProperty("watch").GetProperty("open_pull_requests").GetInt32());
        Assert.False(afterClose.GetProperty("pull_requests").EnumerateArray().Single(p => p.GetProperty("number").GetInt32() == 1).GetProperty("open").GetBoolean());
        _github.Set(Repo, Pr(1, "a2"), Pr(2, "b1"), Pr(3, "c2", draft: true));
        var events = Events(await CheckAsync(id));
        Assert.Equal((3, "synchronize", "draft"), events[^2]);
        Assert.Equal((1, "reopened", "started"), events[^1]);

        var list = await _client.GetFromJsonAsync<JsonElement>($"/api/watches?instance_id={created.GetProperty("watch").GetProperty("instance_id").GetGuid()}", Ct);
        var summary = Assert.Single(list.EnumerateArray());
        Assert.Equal("reopened", summary.GetProperty("last_event").GetProperty("event").GetString());
    }

    [Fact]
    public async Task Events_the_pipeline_does_not_trigger_on_are_noted_but_not_run()
    {
        _github.Set(Repo, Pr(5, "e1"));
        var yaml = Pipeline("opened-only", "triggers:\n  repo:\n    pull_request: [opened]\n");
        var (_, created) = await CreateAsync(await SavePipelineAsync(yaml), Repo);

        _github.Set(Repo, Pr(5, "e2"), Pr(6, "f1"));
        var detail = await CheckAsync(IdOf(created));

        Assert.Equal([(5, "synchronize", "not_triggered"), (6, "opened", "started")], Events(detail));
        Assert.Contains("doesn't include synchronize", detail.GetProperty("events")[1].GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resuming_a_paused_watch_starts_over_from_what_is_open()
    {
        _github.Set(Repo, Pr(1, "a1"));
        var (_, created) = await CreateAsync(await SavePipelineAsync(Pipeline("paused")), Repo);
        var id = IdOf(created);

        var paused = await _client.PatchAsJsonAsync($"/api/watches/{id}", new { enabled = false }, MccJson.Options, Ct);
        Assert.False((await paused.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("watch").GetProperty("enabled").GetBoolean());
        var calls = _github.Calls;
        _github.Set(Repo, Pr(1, "a2"), Pr(2, "b1"));
        Assert.Empty(Events(await CheckAsync(id)));
        Assert.Equal(calls, _github.Calls); // paused watches aren't checked

        var resumed = await _client.PatchAsJsonAsync($"/api/watches/{id}", new { enabled = true }, MccJson.Options, Ct);
        var detail = await resumed.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Empty(Events(detail)); // the push and the new PR made while paused don't run
        Assert.Equal(2, detail.GetProperty("watch").GetProperty("open_pull_requests").GetInt32());

        _github.Set(Repo, Pr(1, "a3"), Pr(2, "b1"));
        Assert.Equal([(1, "synchronize", "started")], Events(await CheckAsync(id)));
    }

    [Fact]
    public async Task Watches_that_could_not_work_are_refused()
    {
        var watched = await SavePipelineAsync(Pipeline("refusals"));
        var localOnly = await SavePipelineAsync($"name: local-{_suffix}\nadapter: mock\ntrack: none\ncars:\n  - name: a\n    steps:\n      - tool: {Reviewer}\n");
        var needsTask = await SavePipelineAsync($"name: task-{_suffix}\nmodes: [local]\nadapter: mock\ntrack: none\ninput: {{ task: required }}\ncars:\n  - name: a\n    steps:\n      - tool: {Reviewer}\n");

        var (status, body) = await CreateAsync(needsTask, Repo);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("needs a task", body.GetProperty("title").GetString(), StringComparison.Ordinal);

        (status, body) = await CreateAsync(localOnly, Repo, post: true);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("add repo to its modes", body.GetProperty("title").GetString(), StringComparison.Ordinal);

        (status, body) = await CreateAsync(watched, "not a repo");
        Assert.Equal(HttpStatusCode.BadRequest, status);

        (status, _) = await CreateAsync(Guid.NewGuid(), Repo);
        Assert.Equal(HttpStatusCode.NotFound, status);

        // GitHub can't see the repository: refused, and nothing is kept.
        _github.Hide($"acme/secret-{_suffix}");
        (status, body) = await CreateAsync(watched, $"acme/secret-{_suffix}");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("can't watch", body.GetProperty("title").GetString(), StringComparison.Ordinal);
        await using (var db = Db())
        {
            Assert.DoesNotContain(db.Watches, w => w.Repo == $"acme/secret-{_suffix}");
        }

        _token.Value = null;
        (status, body) = await CreateAsync(watched, Repo);
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains("needs GitHub", body.GetProperty("title").GetString(), StringComparison.Ordinal);
        _token.Value = "t0ken";

        _github.Set(Repo);
        (status, _) = await CreateAsync(watched, Repo);
        Assert.Equal(HttpStatusCode.Created, status);
        (status, _) = await CreateAsync(watched, Repo);
        Assert.Equal(HttpStatusCode.Conflict, status);
    }

    [Fact]
    public async Task A_failed_check_is_shown_on_the_watch_until_one_works_and_deleting_stops_it()
    {
        _github.Set(Repo, Pr(1, "a1"));
        var (_, created) = await CreateAsync(await SavePipelineAsync(Pipeline("errors")), Repo);
        var id = IdOf(created);

        _token.Value = null;
        var failed = await CheckAsync(id);
        Assert.Contains("sign in", failed.GetProperty("watch").GetProperty("last_error").GetString(), StringComparison.Ordinal);
        _token.Value = "t0ken";
        Assert.Equal(JsonValueKind.Null, (await CheckAsync(id)).GetProperty("watch").GetProperty("last_error").ValueKind);

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"/api/watches/{id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/watches/{id}", Ct)).StatusCode);
    }

    /// <summary>Waits for a run to be recorded as completed, and returns its detail.</summary>
    private async Task<JsonElement> WaitForRunAsync(Guid runId)
    {
        for (var i = 0; i < 200; i++)
        {
            var response = await _client.GetAsync($"/api/runs/{runId}", Ct);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                var detail = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
                if (detail.GetProperty("run").GetProperty("status").ValueKind != JsonValueKind.Null)
                {
                    return detail;
                }
            }

            await Task.Delay(100, Ct);
        }

        throw new TimeoutException($"run {runId} didn't finish");
    }

    private static Guid RunOf(JsonElement detail, int number, string sha) =>
        detail.GetProperty("events").EnumerateArray()
            .Single(e => e.GetProperty("number").GetInt32() == number && e.GetProperty("head_sha").GetString() == sha)
            .GetProperty("run_id").GetGuid();

    [Fact]
    public async Task A_push_runs_the_pipeline_on_the_pull_request_and_posts_nothing()
    {
        _github.Set(Repo, Pr(4, "a1"));
        var (_, created) = await CreateAsync(await SavePipelineAsync(Pipeline("runs")), Repo);

        _github.Set(Repo, Pr(4, "a2"));
        var runId = RunOf(await CheckAsync(IdOf(created)), 4, "a2");
        var run = await WaitForRunAsync(runId);

        // The run says which watch started it, and the watch's event says how its run ended.
        var startedBy = run.GetProperty("watch");
        Assert.Equal(IdOf(created), startedBy.GetProperty("watch_id").GetGuid());
        Assert.Equal((Repo, 4, "synchronize", false), (startedBy.GetProperty("repo").GetString(), startedBy.GetProperty("pull_request").GetInt32(),
            startedBy.GetProperty("event").GetString(), startedBy.GetProperty("post_results").GetBoolean()));
        var watch = await _client.GetFromJsonAsync<JsonElement>($"/api/watches/{IdOf(created)}", Ct);
        Assert.Equal("succeeded", watch.GetProperty("events")[0].GetProperty("run_status").GetString());
        Assert.Equal("succeeded", watch.GetProperty("watch").GetProperty("last_event").GetProperty("run_status").GetString());

        var summary = run.GetProperty("run");
        Assert.Equal("succeeded", summary.GetProperty("status").GetString());
        Assert.Equal("local", summary.GetProperty("mode").GetString());
        Assert.Equal("pull_request.synchronize", summary.GetProperty("trigger").GetString());
        Assert.Equal(4, summary.GetProperty("pull_request").GetInt32());
        Assert.Equal("origin/main", summary.GetProperty("diff_base").GetString());
        Assert.Equal("Looks fine.", run.GetProperty("tool_runs")[0].GetProperty("output").GetString());
        Assert.Equal(new CheckoutTarget(Repo, null, 4, "main"), _checkout.Targets.Single());
        var input = _adapters.Mock.Requests.Single().Input; // the PR's change, compared with its base branch
        Assert.Contains("origin/main", input, StringComparison.Ordinal);
        Assert.Contains("+pr 4", input, StringComparison.Ordinal);
        Assert.Empty(_publishers.Contexts);
    }

    [Fact]
    public async Task With_posting_on_a_run_is_in_repo_mode_and_publishes_on_the_pull_request()
    {
        _github.Set(Repo);
        var (status, created) = await CreateAsync(await SavePipelineAsync(Pipeline("posting")), Repo, post: true);
        Assert.Equal(HttpStatusCode.Created, status);
        Assert.True(created.GetProperty("watch").GetProperty("post_results").GetBoolean());

        _github.Set(Repo, Pr(9, "n1"));
        var run = (await WaitForRunAsync(RunOf(await CheckAsync(IdOf(created)), 9, "n1"))).GetProperty("run");

        Assert.Equal("repo", run.GetProperty("mode").GetString());
        Assert.Equal("pull_request.opened", run.GetProperty("trigger").GetString());
        var pr = Assert.Single(_publishers.Contexts);
        Assert.Equal((Repo, 9, "opened", "octocat"), ($"{pr.Owner}/{pr.Repo}", pr.Number, pr.Action, pr.Actor));
        Assert.Equal(run.GetProperty("commit_sha").GetString(), pr.HeadSha); // comments attach to the commit that was reviewed
        Assert.Equal("t0ken", pr.Token);
    }

    [Fact]
    public async Task A_newer_push_replaces_a_run_that_has_not_started()
    {
        _github.Set(Repo, Pr(1, "a1"), Pr(2, "b1"));
        var (_, created) = await CreateAsync(await SavePipelineAsync(Pipeline("superseded")), Repo);
        var id = IdOf(created);
        using var gate = new ManualResetEventSlim(false);
        _adapters.Mock.Respond(Reviewer, MockResponse.Text("Looks fine.") with { OnRun = _ => gate.Wait(TimeSpan.FromSeconds(20)) });

        _github.Set(Repo, Pr(1, "a2"), Pr(2, "b1"));
        var first = RunOf(await CheckAsync(id), 1, "a2");        // runs, and holds the queue until the gate opens
        _github.Set(Repo, Pr(1, "a2"), Pr(2, "b2"));
        var replaced = RunOf(await CheckAsync(id), 2, "b2");     // waits behind it
        _github.Set(Repo, Pr(1, "a2"), Pr(2, "b3"));
        var detail = await CheckAsync(id);
        var latest = RunOf(detail, 2, "b3");
        gate.Set();

        var b2 = detail.GetProperty("events").EnumerateArray().Single(e => e.GetProperty("head_sha").GetString() == "b2");
        Assert.Equal("superseded", b2.GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null, b2.GetProperty("run_id").ValueKind);
        Assert.Equal("succeeded", (await WaitForRunAsync(first)).GetProperty("run").GetProperty("status").GetString());
        Assert.Equal("succeeded", (await WaitForRunAsync(latest)).GetProperty("run").GetProperty("status").GetString());
        Assert.Equal("superseded", (await _client.GetFromJsonAsync<JsonElement>($"/api/runs/{replaced}/launch", Ct)).GetProperty("state").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/runs/{replaced}", Ct)).StatusCode); // it never ran
        Assert.Equal(2, _adapters.Mock.Requests.Count);
    }

    [Fact]
    public async Task Runs_stop_at_the_daily_limit_and_a_run_that_cannot_start_says_why()
    {
        _github.Set(Repo);
        var name = Pipeline("limits");
        var (_, created) = await CreateAsync(await SavePipelineAsync(name), Repo);
        var id = IdOf(created);

        _github.Set(Repo, Pr(1, "a"), Pr(2, "b"), Pr(3, "c"), Pr(4, "d"));
        var detail = await CheckAsync(id);
        Assert.Equal([(1, "opened", "started"), (2, "opened", "started"), (3, "opened", "started"), (4, "opened", "limit_reached")], Events(detail));
        Assert.Contains("Watches:DailyRunLimit", detail.GetProperty("events")[0].GetProperty("detail").GetString(), StringComparison.Ordinal);

        // The pipeline now needs a task, which a watch can't give: the next event can't start a run, and says why.
        var other = Pipeline("changed");
        var otherRepo = $"acme/other-{_suffix}";
        _github.Set(otherRepo);
        var (_, watch) = await CreateAsync(await SavePipelineAsync(other), otherRepo);
        await SavePipelineAsync(other.Replace("input: { change: required }", "input: { task: required }", StringComparison.Ordinal));
        _github.Set(otherRepo, Pr(7, "x"));
        var refused = (await CheckAsync(IdOf(watch))).GetProperty("events")[0];
        Assert.Equal("not_started", refused.GetProperty("outcome").GetString());
        Assert.Contains("needs a task", refused.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Events_are_worked_out_from_two_lists_of_open_pull_requests()
    {
        var known = new Dictionary<int, WatchedPullRequestRecord>
        {
            [1] = new() { Number = 1, HeadSha = "a", Open = true },
            [2] = new() { Number = 2, HeadSha = "b", Open = true, Draft = true },
            [3] = new() { Number = 3, HeadSha = "c", Open = false },
            [4] = new() { Number = 4, HeadSha = "d", Open = true },
        };

        var events = PullRequestEvents.Detect(known, [Pr(4, "d"), Pr(3, "c2"), Pr(2, "b2"), Pr(1, "a2"), Pr(9, "z")]);

        Assert.Equal(
            [(1, "synchronize"), (2, "ready_for_review"), (3, "reopened"), (9, "opened")],
            events.Select(e => (e.PullRequest.Number, e.Event)));
    }

    private static OpenPullRequest Pr(int number, string sha, bool draft = false) =>
        new(number, sha, $"branch-{number}", "main", draft, $"Change {number}", "octocat", DateTimeOffset.UtcNow);

    private MccDbContext Db() => _factory.Services.CreateScope().ServiceProvider.GetRequiredService<MccDbContext>();

    /// <summary>A GitHub whose open pull requests the test sets, answering "not modified" when the list didn't change.</summary>
    private sealed class FakeLister : IPullRequestLister
    {
        private readonly Dictionary<string, (IReadOnlyList<OpenPullRequest> Open, int Version)> _repos = [];
        private readonly HashSet<string> _hidden = [];

        public int Calls { get; private set; }

        public int NotModified { get; private set; }

        public void Set(string repo, params OpenPullRequest[] open)
        {
            var version = _repos.TryGetValue(repo, out var before) ? before.Version + 1 : 1;
            _repos[repo] = (open, version);
        }

        public void Hide(string repo) => _hidden.Add(repo);

        public Task<OpenPullRequestList> ListAsync(GitHubRepository repo, string token, string? etag, CancellationToken ct)
        {
            Calls++;
            var name = repo.ToString();
            if (_hidden.Contains(name) || !_repos.TryGetValue(name, out var state))
            {
                throw new GitHubApiException(HttpStatusCode.NotFound, $"GitHub answered 404 to GET /repos/{name}/pulls: Not Found");
            }

            var current = $"\"v{state.Version}\"";
            if (etag == current)
            {
                NotModified++;
                return Task.FromResult(OpenPullRequestList.Unchanged(etag));
            }

            return Task.FromResult(new OpenPullRequestList(false, state.Open, current));
        }
    }

    private sealed class FakeAdapters : IRunAdapters
    {
        public MockAdapter Mock { get; } = new();

        public AdapterRegistry Create(ClaudeCredential? credential, string folder) => new(Mock);
    }

    /// <summary>Records what a run would post on, and posts nothing.</summary>
    private sealed class FakePublishers : IRunPublishers
    {
        public List<PullRequestContext> Contexts { get; } = [];

        public IOutputPublisher Create(PullRequestContext pullRequest)
        {
            lock (Contexts)
            {
                Contexts.Add(pullRequest);
            }

            return new NothingPublisher();
        }

        private sealed class NothingPublisher : IOutputPublisher
        {
            public Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken = default) =>
                Task.FromResult(PublishResult.Empty);
        }
    }

    /// <summary>Clones a local repository instead of GitHub; pull request N is a commit on main changing app.js to "pr N".</summary>
    private sealed class PullRequestCheckout : IRepositoryCheckout, IDisposable
    {
        private readonly string _origin = Directory.CreateTempSubdirectory("mcc-origin-").FullName;

        public List<CheckoutTarget> Targets { get; } = [];

        public async Task CreateAsync()
        {
            var git = new GitClient(_origin);
            await git.RunAsync(["init", "--quiet", "--initial-branch=main"]);
            await git.RunAsync(["config", "user.email", "t@example.com"]);
            await git.RunAsync(["config", "user.name", "t"]);
            await git.RunAsync(["config", "core.autocrlf", "false"]);
            await File.WriteAllTextAsync(Path.Combine(_origin, "app.js"), "main\n");
            await git.RunAsync(["add", "-A"]);
            await git.RunAsync(["commit", "--quiet", "-m", "main"]);
        }

        public async Task<Checkout> CheckOutAsync(CheckoutTarget target, string folder, string token, CancellationToken ct)
        {
            lock (Targets)
            {
                Targets.Add(target);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            await new GitClient(Path.GetDirectoryName(folder)!).RunAsync(["clone", "--quiet", "-c", "core.autocrlf=false", _origin, folder], ct);
            var git = new GitClient(folder);
            await git.RunAsync(["checkout", "--quiet", "-b", $"pr-{target.PullRequest}", "origin/main"], ct);
            await File.WriteAllTextAsync(Path.Combine(folder, "app.js"), $"pr {target.PullRequest}\n", ct);
            await git.RunAsync(["-c", "user.email=t@example.com", "-c", "user.name=t", "commit", "--quiet", "-am", "change"], ct);
            return new Checkout(folder, $"origin/{target.PullRequestBase}");
        }

        public void Dispose()
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(_origin, "*", SearchOption.AllDirectories))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }

                Directory.Delete(_origin, recursive: true);
            }
            catch (IOException)
            {
                // A temp folder.
            }
        }
    }

    private sealed class FakeToken : IGitHubTokenSource
    {
        public string? Value { get; set; } = "t0ken";

        public string? Token => Value;

        public string MissingReason => "sign in on the Settings page";
    }
}
