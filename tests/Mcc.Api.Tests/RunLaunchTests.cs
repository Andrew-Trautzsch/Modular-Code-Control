using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mcc.Adapters;
using Mcc.Adapters.Mock;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Core.Instances;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;
using Mcc.Runner.Git;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mcc.Api.Tests;

/// <summary>Running pipelines from the dashboard (milestone 5 step 8), with canned agents and a local repository instead of GitHub.</summary>
public sealed class RunLaunchTests : IAsyncLifetime
{
    private readonly ApiFixture _api;
    private readonly FakeAdapters _adapters = new();
    private readonly LocalCheckout _checkout = new();
    private readonly FakeToken _token = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public RunLaunchTests(ApiFixture api)
    {
        _api = api;
        _factory = api.Factory.WithWebHostBuilder(web => web.ConfigureTestServices(services =>
        {
            services.AddSingleton<IRunAdapters>(_adapters);
            services.AddSingleton<IRepositoryCheckout>(_checkout);
            services.AddSingleton<IGitHubTokenSource>(_token);
        }));
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFixture.Token);
    }

    public async ValueTask InitializeAsync()
    {
        await PublishToolAsync(Greeter, "abilities: []\ninputs: [task]");
        await PublishToolAsync(Builder, "abilities: [read, edit]");
        await _checkout.CreateAsync();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        _checkout.Dispose();
    }

    private string Greeter => $"greeter-{_suffix}";

    private string Builder => $"builder-{_suffix}";

    private async Task PublishToolAsync(string id, string manifestLines)
    {
        var request = new PublishToolRequest(
        [
            new ToolFileDto("tool.yaml", $"id: {id}\nversion: 1.0.0\ndescription: Test tool.\n{manifestLines}\noutput:\n  format: text\n"),
            new ToolFileDto("SKILL.md", $"---\nname: {id}\ndescription: Test tool.\n---\nDo it.\n"),
        ]);
        var response = await _client.PostAsJsonAsync("/api/tools/publish", request, MccJson.Options, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Saves a pipeline (local only, unless <paramref name="repo"/>) and returns its id.</summary>
    private async Task<Guid> SavePipelineAsync(string yaml, string? repo = null)
    {
        var response = await _client.PostAsJsonAsync("/api/instance-configs/publish", new PublishInstanceRequest(repo, yaml), MccJson.Options, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("instance_id").GetGuid();
    }

    private string Hello => $"name: hello-{_suffix}\nadapter: mock\ntrack: none\ninput: {{ task: required, change: none }}\ncars:\n  - name: greet\n    steps:\n      - tool: {Greeter}\n";

    private string Build => $"name: build-{_suffix}\nadapter: mock\ntrack: none\ninput: {{ change: optional }}\ncars:\n  - name: work\n    steps:\n      - tool: {Builder}\n";

    private async Task<(HttpStatusCode Status, JsonElement Body)> StartAsync(object request)
    {
        var response = await _client.PostAsJsonAsync("/api/runs", request, MccJson.Options, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    /// <summary>Waits for a run to be recorded as completed, and returns its detail.</summary>
    private async Task<JsonElement> WaitForRunAsync(Guid runId)
    {
        for (var i = 0; i < 150; i++)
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

    /// <summary>Waits until the launcher is done with a run, folder cleanup included, and returns its last state.</summary>
    private async Task<string> WaitForLaunchAsync(Guid runId)
    {
        for (var i = 0; i < 150; i++)
        {
            var state = (await _client.GetFromJsonAsync<JsonElement>($"/api/runs/{runId}/launch", Ct)).GetProperty("state").GetString()!;
            if (state is "finished" or "failed")
            {
                return state;
            }

            await Task.Delay(100, Ct);
        }

        throw new TimeoutException($"the launcher didn't finish run {runId}");
    }

    [Fact]
    public async Task A_pipeline_runs_in_an_empty_folder_and_its_telemetry_fills_in_the_run()
    {
        var id = await SavePipelineAsync(Hello);
        _adapters.Mock.Respond(Greeter, MockResponse.Text("Hello, world!"));

        var (status, started) = await StartAsync(new { instance_id = id, task = "Greet the world." });

        Assert.Equal(HttpStatusCode.Accepted, status);
        var runId = started.GetProperty("run_id").GetGuid();
        var detail = await WaitForRunAsync(runId);
        Assert.Equal("succeeded", detail.GetProperty("run").GetProperty("status").GetString());
        Assert.Equal("dashboard", detail.GetProperty("run").GetProperty("trigger").GetString());
        Assert.Equal("local", detail.GetProperty("run").GetProperty("mode").GetString());
        Assert.Equal("Greet the world.", detail.GetProperty("task").GetString());
        Assert.Equal("Hello, world!", detail.GetProperty("tool_runs")[0].GetProperty("output").GetString());

        var request = _adapters.Mock.Requests.Single(r => r.ToolId == Greeter);
        Assert.Contains("Greet the world.", request.Input, StringComparison.Ordinal);
        Assert.Equal("finished", await WaitForLaunchAsync(runId));
        Assert.False(Directory.Exists(request.WorkingDirectory)); // the temporary folder is gone
    }

    [Fact]
    public async Task A_run_on_a_branch_works_in_a_checkout_and_keeps_its_changes()
    {
        var id = await SavePipelineAsync(Build);
        _adapters.Mock.Respond(Builder, MockResponse.Text("built") with
        {
            OnRun = r => File.WriteAllText(Path.Combine(r.WorkingDirectory, "app.js"), "built\n"),
        });

        var (status, started) = await StartAsync(new { instance_id = id, repo = "acme/widgets", branch = "feature" });

        Assert.Equal(HttpStatusCode.Accepted, status);
        var runId = started.GetProperty("run_id").GetGuid();
        var detail = await WaitForRunAsync(runId);
        Assert.Equal("succeeded", detail.GetProperty("run").GetProperty("status").GetString());
        Assert.Equal("origin/main", detail.GetProperty("run").GetProperty("diff_base").GetString());
        var changes = detail.GetProperty("changes");
        Assert.Equal("in_place", changes.GetProperty("workspace").GetString());
        Assert.Equal("app.js", changes.GetProperty("files")[0].GetProperty("path").GetString());
        Assert.Contains("+built", changes.GetProperty("diff").GetString(), StringComparison.Ordinal);
        Assert.Equal(new CheckoutTarget("acme/widgets", "feature", null, null), _checkout.Targets.Single());
        Assert.Equal("t0ken", _checkout.Tokens.Single());

        // The branch's own change was the code under review, compared with main.
        var request = _adapters.Mock.Requests.Single(r => r.ToolId == Builder);
        Assert.Equal("finished", await WaitForLaunchAsync(runId));
        Assert.False(Directory.Exists(request.WorkingDirectory));
    }

    [Fact]
    public async Task A_run_that_cant_get_its_repository_is_recorded_as_failed()
    {
        var id = await SavePipelineAsync(Build);

        var (_, started) = await StartAsync(new { instance_id = id, repo = "acme/widgets", branch = "no-such-branch" });

        var detail = await WaitForRunAsync(started.GetProperty("run_id").GetGuid());
        Assert.Equal("failed", detail.GetProperty("run").GetProperty("status").GetString());
        Assert.Contains("no-such-branch", detail.GetProperty("error").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Problems_that_can_be_seen_up_front_are_refused()
    {
        var hello = await SavePipelineAsync(Hello);
        var build = await SavePipelineAsync(Build);
        var review = await SavePipelineAsync($"name: review-{_suffix}\ninput: {{ change: required }}\ncars:\n  - name: r\n    steps:\n      - tool: {Builder}\n");

        async Task<string> Refusal(object request)
        {
            var (status, body) = await StartAsync(request);
            Assert.Equal(HttpStatusCode.BadRequest, status);
            return body.GetProperty("title").GetString()!;
        }

        Assert.Contains("needs a task", await Refusal(new { instance_id = hello }), StringComparison.Ordinal);
        Assert.Contains("needs a code change", await Refusal(new { instance_id = review }), StringComparison.Ordinal);
        Assert.Contains("not both", await Refusal(new { instance_id = build, repo = "acme/widgets", branch = "x", pull_request = 3 }), StringComparison.Ordinal);
        Assert.Contains("needs a repository", await Refusal(new { instance_id = build, branch = "x" }), StringComparison.Ordinal);

        _token.Value = null;
        Assert.Contains("needs GitHub: sign in", await Refusal(new { instance_id = build, repo = "acme/widgets" }), StringComparison.Ordinal);

        var (missing, _) = await StartAsync(new { instance_id = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.NotFound, missing);
    }

    private sealed class FakeAdapters : IRunAdapters
    {
        public MockAdapter Mock { get; } = new();

        public AdapterRegistry Create(ClaudeCredential? credential, string folder) => new(Mock);
    }

    private sealed class FakeToken : IGitHubTokenSource
    {
        public string? Value { get; set; } = "t0ken";

        public string? Token => Value;

        public string MissingReason => "sign in on the Settings page";
    }

    /// <summary>Clones a local repository instead of GitHub: main with app.js, and a branch "feature" that changes it.</summary>
    private sealed class LocalCheckout : IRepositoryCheckout, IDisposable
    {
        private readonly string _origin = Directory.CreateTempSubdirectory("mcc-origin-").FullName;

        public List<CheckoutTarget> Targets { get; } = [];

        public List<string> Tokens { get; } = [];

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
            await git.RunAsync(["checkout", "--quiet", "-b", "feature"]);
            await File.WriteAllTextAsync(Path.Combine(_origin, "app.js"), "feature\n");
            await git.RunAsync(["commit", "--quiet", "-am", "feature"]);
            await git.RunAsync(["checkout", "--quiet", "main"]);
        }

        public async Task<Checkout> CheckOutAsync(CheckoutTarget target, string folder, string token, CancellationToken ct)
        {
            Targets.Add(target);
            Tokens.Add(token);
            Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
            await new GitClient(Path.GetDirectoryName(folder)!).RunAsync(["clone", "--quiet", "-c", "core.autocrlf=false", _origin, folder], ct);
            await new GitClient(folder).RunAsync(["checkout", "--quiet", "-B", target.Branch!, $"origin/{target.Branch}"], ct);
            return new Checkout(folder, "origin/main");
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
}
