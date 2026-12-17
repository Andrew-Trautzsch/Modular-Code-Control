using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mcc.Adapters;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;
using Mcc.Evaluation;
using Mcc.Runner.Git;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mcc.Api.Tests;

/// <summary>
/// The improvement loop through the API (milestone 7 step 7): a scripted improver proposes new instructions, the
/// candidate is evaluated on the dev cases by a scripted reviewer that catches the bug only when told to check loop
/// bounds, the gate passes it, and promoting makes it live. No Claude, no GitHub.
/// </summary>
public sealed class ExperimentTests : IAsyncLifetime
{
    private const string Clean = "export function total(items) {\n  let sum = 0;\n  for (let i = 0; i < items.length; i++) {\n    sum += items[i];\n  }\n  return sum;\n}\n";

    private const string Hint = "Check every loop bound.";

    private readonly string _root = Directory.CreateTempSubdirectory("mcc-api-exp-").FullName;
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly Delivery _delivery = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ExperimentTests(ApiFixture api)
    {
        _factory = api.Factory.WithWebHostBuilder(web =>
        {
            web.UseSetting("Benchmark:Directory", Path.Combine(_root, "benchmark"));
            web.UseSetting("Evaluations:Adapter", Scripted.AdapterName);
            web.UseSetting("Experiments:Improver", Improver);
            web.ConfigureTestServices(services =>
            {
                services.AddSingleton<IRunAdapters>(new ScriptedAdapters());
                services.AddSingleton<IToolDelivery>(_delivery);
            });
        });
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFixture.Token);
    }

    private string Suite => $"tiny-{_suffix}";

    private string Reviewer => $"rev-{_suffix}";

    private string Improver => $"imp-{_suffix}";

    private string Track => $"track-{_suffix}";

    public async ValueTask InitializeAsync()
    {
        var findings = await File.ReadAllTextAsync(Path.Combine(TestTools.ToolsDir, "correctness-review", "output.schema.json"), Ct);
        var improverSchema = await File.ReadAllTextAsync(Path.Combine(TestTools.ToolsDir, "tool-improver", "output.schema.json"), Ct);
        await PublishAsync(Reviewer, "abilities: [read]\ninputs: [change]\noutput:\n  format: findings\n  schema: output.schema.json\n", ("output.schema.json", findings));
        await PublishAsync(Improver, "abilities: []\ninputs: [task]\noutput:\n  format: json\n  schema: output.schema.json\n", ("output.schema.json", improverSchema));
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
            $"evaluation:\n  model: claude-haiku-5-5\n  track: {Track}@1.0.0\n  clean_repeats: 1\n  repeats:\n    dev: 1\n" +
            "gate:\n  catch_rate_gain: 0.05\n  false_alarm_drop: 0.10\n", Ct);
        Directory.CreateDirectory(Path.Combine(benchmark, "data", "cases"));
        var c = new Dictionary<string, object>
        {
            ["schema_version"] = 2, ["case_id"] = "seeded-00000000000000bb", ["source"] = "seeded", ["repo"] = "acme/widgets", ["language"] = "javascript",
            ["defect_type"] = "off-by-one", ["expected_category"] = "correctness.off-by-one", ["base_commit"] = baseSha, ["host_commit"] = host,
            ["locations"] = new[] { new Dictionary<string, object> { ["file"] = "src/cart.js", ["line_start"] = 3, ["line_end"] = 3 } },
            ["split_group"] = $"acme/widgets:{host}", ["split"] = "dev", ["patch"] = patch, ["description"] = "Changed '<' to '<='",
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

    [Fact]
    public async Task A_round_proposes_evaluates_gates_and_promotes_a_better_version()
    {
        // A round needs the live version's dev results to compare against.
        var refused = await _client.PostAsJsonAsync("/api/experiments", new { suite = Suite, tool_id = Reviewer }, MccJson.Options, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("evaluate the live version", await refused.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);

        var evaluation = await _client.PostAsJsonAsync("/api/evaluations", new { suite = Suite, tool_id = Reviewer, version = "1.0.0", groups = new[] { "dev" } }, MccJson.Options, Ct);
        var evaluationId = (await evaluation.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        await WaitAsync($"/api/evaluations/{evaluationId}", s => s == "finished");

        var started = await _client.PostAsJsonAsync("/api/experiments", new { suite = Suite, tool_id = Reviewer }, MccJson.Options, Ct);
        Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var e = await WaitAsync($"/api/experiments/{id}", s => s is "gated" or "failed");

        Assert.Equal("gated", e.GetProperty("state").GetString());
        Assert.Equal(("1.0.0", "1.1.0", 1), (e.GetProperty("base_version").GetString(), e.GetProperty("candidate_version").GetString(), e.GetProperty("round").GetInt32()));
        Assert.Contains(Hint, e.GetProperty("new_skill").GetString(), StringComparison.Ordinal);
        var improver = e.GetProperty("improver");
        Assert.Equal((1, 1), (improver.GetProperty("misses_shown").GetInt32(), improver.GetProperty("false_alarms_shown").GetInt32()));
        Assert.Equal("Add a loop-bound check.", improver.GetProperty("changes")[0].GetProperty("what").GetString());
        var gate = e.GetProperty("gate");
        Assert.True(gate.GetProperty("passed").GetBoolean());
        Assert.Equal(1.0, gate.GetProperty("catch_rate_change").GetDouble());

        // What the improver was shown: the miss's diff and the false alarm's code, and nothing about the gate.
        var prompt = (await _client.GetFromJsonAsync<JsonElement>($"/api/experiments/{id}/prompt", Ct)).GetProperty("text").GetString()!;
        Assert.Contains("+  for (let i = 0; i <= items.length; i++) {", prompt, StringComparison.Ordinal);
        Assert.Contains("Changed '<' to '<='", prompt, StringComparison.Ordinal);

        var promoted = await _client.PostAsync($"/api/experiments/{id}/promote", null, Ct);
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        var after = await promoted.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(("promoted", "https://github.test/pull/1"), (after.GetProperty("state").GetString(), after.GetProperty("pull_request_url").GetString()));
        var tool = await _client.GetFromJsonAsync<JsonElement>($"/api/tools/{Reviewer}", Ct);
        Assert.Contains(tool.GetProperty("versions").EnumerateArray(), v => v.GetProperty("version").GetString() == "1.1.0" && v.GetProperty("status").GetString() == "live");

        // Kept on disk with what the improver was shown.
        Assert.Single(Directory.GetFiles(Path.Combine(_root, "benchmark", "data", "experiments", Suite, "claude-haiku-5-5"), $"{id}.prompt.md"));
    }

    [Fact]
    public async Task A_candidate_that_does_no_better_fails_the_gate_and_cannot_be_promoted()
    {
        var evaluation = await _client.PostAsJsonAsync("/api/evaluations", new { suite = Suite, tool_id = Reviewer, version = "1.0.0", groups = new[] { "dev" } }, MccJson.Options, Ct);
        await WaitAsync($"/api/evaluations/{(await evaluation.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid()}", s => s == "finished");

        // A hand-made candidate with unhelpful instructions.
        var files = new List<ToolFileDto>
        {
            new("tool.yaml", $"id: {Reviewer}\nversion: 1.5.0\ndescription: Test tool.\nabilities: [read]\ninputs: [change]\noutput:\n  format: findings\n  schema: output.schema.json\n"),
            new("SKILL.md", $"---\nname: {Reviewer}\ndescription: Test tool.\n---\nDo it, but faster.\n"),
            new("output.schema.json", await File.ReadAllTextAsync(Path.Combine(TestTools.ToolsDir, "correctness-review", "output.schema.json"), Ct)),
        };
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync($"/api/tools/{Reviewer}/candidates", new { files }, MccJson.Options, Ct)).StatusCode);

        var started = await _client.PostAsJsonAsync("/api/experiments", new { suite = Suite, tool_id = Reviewer, candidate_version = "1.5.0" }, MccJson.Options, Ct);
        var id = (await started.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
        var e = await WaitAsync($"/api/experiments/{id}", s => s is "gated" or "failed");

        Assert.Equal(("gated", "candidate"), (e.GetProperty("state").GetString(), e.GetProperty("kind").GetString()));
        Assert.False(e.GetProperty("gate").GetProperty("passed").GetBoolean());
        Assert.Contains("not enough improvement", e.GetProperty("gate").GetProperty("reasons")[0].GetString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsync($"/api/experiments/{id}/promote", null, Ct)).StatusCode);

        var rejected = await _client.PostAsync($"/api/experiments/{id}/reject", null, Ct);
        Assert.Equal("rejected", (await rejected.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("state").GetString());
        var tool = await _client.GetFromJsonAsync<JsonElement>($"/api/tools/{Reviewer}", Ct);
        Assert.Contains(tool.GetProperty("versions").EnumerateArray(), v => v.GetProperty("version").GetString() == "1.5.0" && v.GetProperty("status").GetString() == "retired");

        // A decided round can't be resumed; only a failed or gated one.
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PostAsync($"/api/experiments/{id}/resume", null, Ct)).StatusCode);
    }

    private async Task<JsonElement> WaitAsync(string url, Func<string?, bool> done)
    {
        JsonElement last = default;
        for (var i = 0; i < 300; i++)
        {
            last = await _client.GetFromJsonAsync<JsonElement>(url, Ct);
            if (done(last.GetProperty("state").GetString()))
            {
                return last;
            }

            await Task.Delay(100, Ct);
        }

        return last;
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

    private sealed class Delivery : IToolDelivery
    {
        private int _count;

        public string? NotConfiguredReason => null;

        public string? Target => "octo/tools@main:tools/";

        public Task<PullRequestLink?> DeliverAsync(ToolPackage package, string? previouslyLive, CancellationToken ct) =>
            Task.FromResult<PullRequestLink?>(new PullRequestLink(++_count, $"https://github.test/pull/{_count}", false));
    }

    private sealed class ScriptedAdapters : IRunAdapters
    {
        public AdapterRegistry Create(ClaudeCredential? credential, string folder) => new(new Scripted());
    }

    /// <summary>The improver adds a loop-bound check; the reviewer catches the off-by-one only with it, else raises a false alarm.</summary>
    private sealed class Scripted : IAgentAdapter
    {
        public const string AdapterName = "scripted";

        public string Name => AdapterName;

        public Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken = default)
        {
            string json;
            if (request.Input.Contains("Improve this code review tool's instructions", StringComparison.Ordinal))
            {
                var skill = request.Input.Split("````markdown\n")[1].Split("\n````")[0];
                json = JsonSerializer.Serialize(new
                {
                    skill_md = skill + "\n\n" + Hint + "\n",
                    changes = new[] { new { what = "Add a loop-bound check.", why = "Off-by-one bugs in loops were missed." } },
                    summary = "Checks loop bounds.",
                });
            }
            else
            {
                var bugged = File.ReadAllText(Path.Combine(request.WorkingDirectory, "src", "cart.js")).Contains("<=", StringComparison.Ordinal);
                json = bugged && request.Instructions.Contains(Hint, StringComparison.Ordinal)
                    ? """{"findings":[{"file":"src/cart.js","line_start":3,"severity":"high","category":"correctness.off-by-one","confidence":0.9,"title":"Past the end","message":"<= reads one too many."}]}"""
                    : bugged
                        ? """{"findings":[{"file":"src/other.js","line_start":1,"severity":"low","category":"correctness.logic","confidence":0.5,"title":"Worry","message":"Maybe."}]}"""
                        : """{"findings":[]}""";
            }

            return Task.FromResult(new AgentResult
            {
                ExitStatus = ToolExitStatus.Ok, RawOutput = json, Output = JsonDocument.Parse(json).RootElement.Clone(), DurationMs = 10,
                Model = request.Model, RuntimeVersion = "2.1.303", Usage = new Usage(200, 20, 0.01m), PlanUsage = new PlanUsage("allowed", 0.42, null, 0.1, null),
            });
        }
    }
}
