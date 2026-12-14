using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mcc.Adapters;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Core;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;
using Mcc.Evaluation;
using Mcc.Runner.Git;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mcc.Api.Tests;

/// <summary>Evaluations through the API (milestone 7): a synthetic suite, published tools, and a scripted reviewer instead of Claude.</summary>
public sealed class EvaluationTests : IAsyncLifetime
{
    private const string Clean = "export function total(items) {\n  let sum = 0;\n  for (let i = 0; i < items.length; i++) {\n    sum += items[i];\n  }\n  return sum;\n}\n";

    private readonly string _root = Directory.CreateTempSubdirectory("mcc-api-eval-").FullName;
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public EvaluationTests(ApiFixture api)
    {
        _factory = api.Factory.WithWebHostBuilder(web =>
        {
            web.UseSetting("Benchmark:Directory", Path.Combine(_root, "benchmark"));
            web.UseSetting("Evaluations:Adapter", ScriptedReviewer.AdapterName);
            web.ConfigureTestServices(services => services.AddSingleton<IRunAdapters>(new ScriptedAdapters()));
        });
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFixture.Token);
    }

    private string Suite => $"tiny-{_suffix}";

    private string Reviewer => $"rev-{_suffix}";

    private string Track => $"track-{_suffix}";

    public async ValueTask InitializeAsync()
    {
        await PublishAsync(Reviewer, "abilities: [read]\ninputs: [change]\noutput:\n  format: findings\n  schema: output.schema.json\n",
            ("output.schema.json", await File.ReadAllTextAsync(Path.Combine(TestTools.ToolsDir, "correctness-review", "output.schema.json"), Ct)));
        await PublishAsync(Track, "abilities: []\noutput:\n  format: text\n");

        var benchmark = Path.Combine(_root, "benchmark");
        var repo = Path.Combine(benchmark, "data", "repos", "widgets");
        Directory.CreateDirectory(Path.Combine(repo, "src"));
        var git = new GitClient(repo);
        await git.RunAsync(["init", "--quiet", "--initial-branch=main"], Ct);
        foreach (var (key, value) in new[] { ("user.email", "t@example.com"), ("user.name", "t"), ("core.autocrlf", "false") })
        {
            await git.RunAsync(["config", key, value], Ct);
        }

        await File.WriteAllTextAsync(Path.Combine(repo, "src", "cart.js"), "export function total(items) {\n  return 0;\n}\n", Ct);
        await git.RunAsync(["add", "-A"], Ct);
        await git.RunAsync(["commit", "--quiet", "-m", "base"], Ct);
        var baseSha = (await git.RunAsync(["rev-parse", "HEAD"], Ct)).Trim();
        await File.WriteAllTextAsync(Path.Combine(repo, "src", "cart.js"), Clean, Ct);
        await git.RunAsync(["commit", "--quiet", "-am", "host"], Ct);
        var host = (await git.RunAsync(["rev-parse", "HEAD"], Ct)).Trim();
        await File.WriteAllTextAsync(Path.Combine(repo, "src", "cart.js"), Clean.Replace("i < items", "i <= items", StringComparison.Ordinal), Ct);
        var patch = await git.RunAsync(["diff", "--src-prefix=a/", "--dst-prefix=b/"], Ct);
        await git.RunAsync(["checkout", "--quiet", "--", "."], Ct);

        Directory.CreateDirectory(Path.Combine(benchmark, "suites"));
        await File.WriteAllTextAsync(Path.Combine(benchmark, "suites", $"{Suite}.yaml"),
            $"name: {Suite}\njudge:\n  kind: planted-bug\n  line_tolerance: 3\nrepositories:\n  - repo: acme/widgets\n    language: javascript\n    commit: {host}\n" +
            $"evaluation:\n  model: claude-sonnet-5-5\n  track: {Track}@1.0.0\n  repeats:\n    dev: 1\n    calibration: 1\n", Ct);
        Directory.CreateDirectory(Path.Combine(benchmark, "data", "cases"));
        var c = new Dictionary<string, object>
        {
            ["schema_version"] = 2, ["case_id"] = "seeded-00000000000000aa", ["source"] = "seeded", ["repo"] = "acme/widgets", ["language"] = "javascript",
            ["defect_type"] = "off-by-one", ["expected_category"] = "correctness.off-by-one", ["base_commit"] = baseSha, ["host_commit"] = host,
            ["locations"] = new[] { new Dictionary<string, object> { ["file"] = "src/cart.js", ["line_start"] = 3, ["line_end"] = 3 } },
            ["split_group"] = $"acme/widgets:{host}", ["split"] = "dev", ["patch"] = patch,
        };
        await File.WriteAllTextAsync(Path.Combine(benchmark, "data", "cases", $"{Suite}.jsonl"), JsonSerializer.Serialize(c) + "\n", Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
        try
        {
            CaseWorkspace.Delete(_root);
        }
        catch (IOException)
        {
            // A temp folder.
        }
    }

    private async Task PublishAsync(string id, string manifest, params (string Path, string Content)[] extra)
    {
        var files = new List<ToolFileDto>
        {
            new("tool.yaml", $"id: {id}\nversion: 1.0.0\ndescription: Test tool.\n{manifest}"),
            new("SKILL.md", $"---\nname: {id}\ndescription: Test tool.\n---\nDo it.\n"),
        };
        files.AddRange(extra.Select(e => new ToolFileDto(e.Path, e.Content)));
        var response = await _client.PostAsJsonAsync("/api/tools/publish", new PublishToolRequest(files), MccJson.Options, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> StartAsync(object request)
    {
        var response = await _client.PostAsJsonAsync("/api/evaluations", request, MccJson.Options, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    [Fact]
    public async Task An_evaluation_runs_every_case_records_it_and_reports_the_results()
    {
        var suites = await _client.GetFromJsonAsync<JsonElement>("/api/evaluations/suites", Ct);
        var suite = suites.EnumerateArray().Single(s => s.GetProperty("name").GetString() == Suite);
        Assert.Equal(1, suite.GetProperty("cases").GetProperty("dev").GetInt32());

        var (status, started) = await StartAsync(new { suite = Suite, tool_id = Reviewer, version = "1.0.0", groups = new[] { "dev" } });

        Assert.Equal(HttpStatusCode.Accepted, status);
        var id = started.GetProperty("id").GetGuid();
        JsonElement final = default;
        for (var i = 0; i < 200; i++)
        {
            final = await _client.GetFromJsonAsync<JsonElement>($"/api/evaluations/{id}", Ct);
            if (final.GetProperty("state").GetString() is "finished" or "failed")
            {
                break;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Equal("finished", final.GetProperty("state").GetString());
        Assert.Equal((2, 0), (final.GetProperty("total").GetInt32(), final.GetProperty("failed").GetInt32())); // one clean run, one bugged
        Assert.Equal(0.42, final.GetProperty("plan_usage").GetProperty("five_hour").GetDouble());
        Assert.Equal(400, final.GetProperty("input_tokens").GetInt64());

        var results = await _client.GetFromJsonAsync<JsonElement>("/api/evaluations/results", Ct);
        var mine = results.EnumerateArray().Single(r => r.GetProperty("suite").GetString() == Suite);
        var dev = mine.GetProperty("groups")[0];
        Assert.Equal(("dev", 1, 1.0), (dev.GetProperty("group").GetString(), dev.GetProperty("cases").GetInt32(), dev.GetProperty("catch_rate").GetDouble()));
        Assert.Equal("claude-sonnet-5-5", mine.GetProperty("model").GetString());

        // The report card, a comparison, and the case's judged runs.
        var reports = await _client.GetFromJsonAsync<JsonElement>($"/api/evaluations/reports/{Suite}/{Reviewer}/1.0.0", Ct);
        var card = reports[0];
        Assert.Equal(("dev", 1.0), (card.GetProperty("group").GetString(), card.GetProperty("catch_rate").GetProperty("value").GetDouble()));
        Assert.Equal(1, card.GetProperty("case_scores").GetArrayLength());
        var comparison = await _client.GetFromJsonAsync<JsonElement>($"/api/evaluations/compare?suite={Suite}&a={Reviewer}@1.0.0&b={Reviewer}@1.0.0", Ct);
        Assert.Equal(1, comparison.GetProperty("paired_cases").GetInt32());
        Assert.Equal("no_clear_difference", comparison.GetProperty("metrics")[0].GetProperty("verdict").GetString());
        var caseId = card.GetProperty("case_scores")[0].GetProperty("case_id").GetString();
        var detail = await _client.GetFromJsonAsync<JsonElement>($"/api/evaluations/cases/{Suite}/{caseId}?tool={Reviewer}&version=1.0.0", Ct);
        Assert.Equal("caught", detail.GetProperty("runs")[0].GetProperty("findings")[0].GetProperty("judgment").GetString());
        Assert.Equal(1, detail.GetProperty("clean_runs").GetArrayLength());
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/evaluations/reports/{Suite}/{Reviewer}/9.9.9", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _client.GetAsync($"/api/evaluations/compare?suite={Suite}&a=x&b=y", Ct)).StatusCode);

        // Each run is an ordinary run in the dashboard too.
        var record = new ResultStore(Path.Combine(_root, "benchmark", "data", "results", Suite, "claude-sonnet-5-5"), Reviewer, "1.0.0").ReadAll().First();
        var run = await _client.GetFromJsonAsync<JsonElement>($"/api/runs/{record.RunId}", Ct);
        Assert.Equal("evaluation", run.GetProperty("run").GetProperty("trigger").GetString());
        Assert.Equal("acme/widgets", run.GetProperty("run").GetProperty("repo").GetString());

        // Starting it again finds nothing left to do.
        var (_, again) = await StartAsync(new { suite = Suite, tool_id = Reviewer, version = "1.0.0", groups = new[] { "dev" } });
        for (var i = 0; i < 100; i++)
        {
            final = await _client.GetFromJsonAsync<JsonElement>($"/api/evaluations/{again.GetProperty("id").GetGuid()}", Ct);
            if (final.GetProperty("state").GetString() == "finished")
            {
                break;
            }

            await Task.Delay(100, Ct);
        }

        Assert.Equal(2, final.GetProperty("skipped").GetInt32());
    }

    [Fact]
    public async Task Evaluations_that_cannot_run_are_refused()
    {
        async Task<string> Refusal(object request, HttpStatusCode expected = HttpStatusCode.BadRequest)
        {
            var (status, body) = await StartAsync(request);
            Assert.Equal(expected, status);
            return body.GetProperty("title").GetString()!;
        }

        Assert.Contains("no suite", await Refusal(new { suite = "nope", tool_id = Reviewer, version = "1.0.0", groups = new[] { "dev" } }, HttpStatusCode.NotFound), StringComparison.Ordinal);
        Assert.Contains("exact version", await Refusal(new { suite = Suite, tool_id = Reviewer, version = "^1", groups = new[] { "dev" } }), StringComparison.Ordinal);
        Assert.Contains("isn't published", await Refusal(new { suite = Suite, tool_id = Reviewer, version = "9.9.9", groups = new[] { "dev" } }), StringComparison.Ordinal);
        Assert.Contains("pick one or more groups", await Refusal(new { suite = Suite, tool_id = Reviewer, version = "1.0.0", groups = Array.Empty<string>() }), StringComparison.Ordinal);
        Assert.Contains("no cases in heldout", await Refusal(new { suite = Suite, tool_id = Reviewer, version = "1.0.0", groups = new[] { "heldout" } }), StringComparison.Ordinal);
        Assert.Contains("thresholds", await Refusal(new { suite = Suite, tool_id = Reviewer, version = "1.0.0", groups = new[] { "dev" }, pause_at_five_hour = 2.0 }), StringComparison.Ordinal);
    }

    private sealed class ScriptedAdapters : IRunAdapters
    {
        public AdapterRegistry Create(ClaudeCredential? credential, string folder) => new(new ScriptedReviewer());
    }

    /// <summary>Flags the off-by-one when it's in the folder; reports plan usage like Claude Code.</summary>
    private sealed class ScriptedReviewer : IAgentAdapter
    {
        public const string AdapterName = "scripted";

        public string Name => AdapterName;

        public Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken = default)
        {
            var bugged = File.ReadAllText(Path.Combine(request.WorkingDirectory, "src", "cart.js")).Contains("<=", StringComparison.Ordinal);
            var json = bugged
                ? """{"findings":[{"file":"src/cart.js","line_start":3,"severity":"high","category":"correctness.off-by-one","confidence":0.9,"title":"Past the end","message":"<= reads one too many."}]}"""
                : """{"findings":[]}""";
            return Task.FromResult(new AgentResult
            {
                ExitStatus = ToolExitStatus.Ok, RawOutput = json, Output = JsonDocument.Parse(json).RootElement.Clone(), DurationMs = 10,
                Model = request.Model, RuntimeVersion = "2.1.303", Usage = new Usage(200, 20, 0.01m), PlanUsage = new PlanUsage("allowed", 0.42, null, 0.1, null),
            });
        }
    }
}
