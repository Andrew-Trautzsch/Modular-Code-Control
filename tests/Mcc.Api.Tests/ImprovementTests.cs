using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Mcc.Adapters;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;
using Mcc.Evaluation;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mcc.Api.Tests;

/// <summary>
/// Guided improvement through the API (milestone 7 step 10): a scripted writer writes 20 tests, the tool says how to
/// undo things only when its instructions ask for it, and the improver adds that. No Claude, no GitHub.
/// </summary>
public sealed partial class ImprovementTests : IAsyncLifetime
{
    private const string Hint = "Always say how to undo it.";

    private readonly ApiFixture _api;
    private readonly string _root = Directory.CreateTempSubdirectory("mcc-api-imp-").FullName;
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..8];
    private readonly Scripted _agents = new();
    private WebApplicationFactory<Program> _factory;
    private HttpClient _client;

    public ImprovementTests(ApiFixture api)
    {
        _api = api;
        (_factory, _client) = Host();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string Tool => $"planner-{_suffix}";

    private string Sessions => Path.Combine(_root, "benchmark", "data", "improvements");

    private (WebApplicationFactory<Program>, HttpClient) Host()
    {
        var factory = _api.Factory.WithWebHostBuilder(web =>
        {
            web.UseSetting("Benchmark:Directory", Path.Combine(_root, "benchmark"));
            web.UseSetting("Evaluations:Adapter", Scripted.AdapterName);
            web.UseSetting("Improvements:Writer", $"writer-{_suffix}");
            web.UseSetting("Improvements:Improver", $"improver-{_suffix}");
            web.UseSetting("Improvements:Judge", $"judge-{_suffix}");
            web.ConfigureTestServices(services =>
            {
                services.AddSingleton<IRunAdapters>(new ScriptedAdapters(_agents));
                services.AddSingleton<IToolDelivery>(new Delivery());
            });
        });
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFixture.Token);
        return (factory, client);
    }

    public async ValueTask InitializeAsync()
    {
        await PublishAsync(Tool, "inputs: [task]\noutput:\n  format: text\n");
        foreach (var (name, real) in new[] { ("writer", "test-writer"), ("improver", "guided-improver"), ("judge", "test-judge") })
        {
            await PublishAsync($"{name}-{_suffix}", "inputs: [task]\noutput:\n  format: json\n  schema: output.schema.json\n",
                ("output.schema.json", await File.ReadAllTextAsync(Path.Combine(TestTools.ToolsDir, real, "output.schema.json"), Ct)));
        }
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
    public async Task A_session_waits_for_approval_once_then_improves_the_tool_and_can_be_promoted()
    {
        _agents.Proposals.Enqueue("Read src/orders.js first. " + Hint); // copies a file name from the tests: refused
        var id = await StartAsync();
        var waiting = await WaitAsync(id, "waiting_for_approval");

        // Nothing runs before the approval, and the split isn't made yet.
        Assert.Equal(20, waiting["tests"]!["tests"]!.AsArray().Count);
        Assert.Empty(waiting["test_problems"]!.AsArray());
        Assert.Null(waiting["groups"]);
        Assert.Single(_agents.Calls);

        // Removing a test is saved; a broken one is listed as a problem and blocks the approval.
        var tests = waiting["tests"]!.DeepClone();
        tests["tests"]!.AsArray().RemoveAt(3); // t4
        tests["tests"]![0]!["task"] = "";
        var broken = await PutAsync(id, tests);
        Assert.Contains("test t1:", Assert.Single(broken["test_problems"]!.AsArray())!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("needs a task", await RefusedAsync(id, "approve", HttpStatusCode.BadRequest), StringComparison.Ordinal);
        tests["tests"]![0]!["task"] = "Do t1.";
        Assert.Empty((await PutAsync(id, tests))["test_problems"]!.AsArray());

        await PostAsync(id, "approve");
        var ready = await WaitAsync(id, "ready");

        var session = ready["session"]!;
        Assert.Equal(HttpStatusCode.Conflict, (await _client.PutAsJsonAsync($"/api/improvements/{id}/tests", tests, Ct)).StatusCode); // locked

        // Attempt 1 was refused and never ran; attempt 2 scored 100% on practice, so there was no third.
        var attempts = session["attempts"]!.AsArray();
        Assert.Equal(2, attempts.Count);
        Assert.Null(attempts[0]!["version"]);
        Assert.Contains(attempts[0]!["problems"]!.AsArray(), p => p!.GetValue<string>().Contains("src/orders.js", StringComparison.Ordinal));
        Assert.Equal(("1.1.0", 1.0, 2), (Text(attempts[1]!, "version"), attempts[1]!["practice_score"]!.GetValue<double>(), session["best_attempt"]!.GetValue<int>()));
        Assert.Equal("Asked for undo steps.", Text(attempts[1]!["changes"]![0]!, "what"));
        Assert.Equal("improved", Text(session["result"]!, "kind"));

        // 19 tests: 10 practice and 9 final check. 19 × 2 runs of the old version, 10 × 2 and 9 × 2 of the new one.
        var groups = ready["groups"]!.AsObject();
        Assert.Equal(9, groups.Count(g => g.Value!.GetValue<string>() == "final_check"));
        Assert.Equal(76, ready["usage"]!["tool_runs"]!.GetValue<int>());
        Assert.Equal(["1.0.0", "1.1.0"], ready["scores"]!.AsArray().Select(s => Text(s!, "version")));

        // The improver was told why attempt 1 was refused, and never about a final-check test.
        var prompt = Text((await _client.GetFromJsonAsync<JsonNode>($"/api/improvements/{id}/prompts/attempt-2", Ct))!, "text");
        Assert.Contains("refused without being tested", prompt, StringComparison.Ordinal);
        foreach (var (test, group) in groups)
        {
            Assert.Equal(group!.GetValue<string>() == "practice", Regex.IsMatch(prompt, $@"Situation {test}\b"));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/improvements/{id}/prompts/..%2Fsession", Ct)).StatusCode);

        // Both answers to a test, side by side.
        var final = groups.First(g => g.Value!.GetValue<string>() == "final_check" && g.Key != "t17" && g.Key != "t18" && g.Key != "t19" && g.Key != "t20").Key;
        var answers = (await _client.GetFromJsonAsync<JsonArray>($"/api/improvements/{id}/tests/{final}/answers", Ct))!;
        Assert.Equal([("1.0.0", false), ("1.0.0", false), ("1.1.0", true), ("1.1.0", true)],
            answers.Select(a => (Text(a!, "version"), a!["checks"]![0]!["passed"]!.GetValue<bool>())));

        var promoted = await PostAsync(id, "promote");
        Assert.Equal(("promoted", "https://github.test/pull/1"), (Text(promoted, "state"), Text(promoted, "pull_request_url")));
        Assert.Equal(("retired", "live"), (await StatusAsync("1.0.0"), await StatusAsync("1.1.0")));

        // Everything is on disk (ADR-0011 §12).
        var kept = Directory.GetFiles(Path.Combine(Sessions, Tool, id.ToString())).Select(Path.GetFileName).ToList();
        foreach (var file in new[]
        {
            "session.json", "current.SKILL.md", "writer.prompt.md", "tests.written.json", "tests.json", "attempt-1.prompt.md", "attempt-1.SKILL.md",
            "attempt-2.SKILL.md", "answers.jsonl", "verdicts.jsonl",
        })
        {
            Assert.Contains(file, kept);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_new_permission_reaches_the_tool_only_when_the_person_allows_it(bool allow)
    {
        _agents.AskForGit = true;
        var id = await StartAsync();
        var waiting = await WaitAsync(id, "waiting_for_approval");

        var asked = Assert.Single(waiting["tests"]!["permissions"]!.AsArray())!; // the one it already holds isn't asked about
        Assert.Equal(("p1", "run", "git log"), (Text(asked, "id"), Text(asked, "ability"), asked["commands"]![0]!.GetValue<string>()));
        Assert.Equal("Do it.", Text(Assert.Single(waiting["tests"]!["rule_changes"]!.AsArray())!, "current"));
        Assert.Empty(waiting["session"]!["permissions"]!.AsArray());
        Assert.Contains("don't ask for a permission p7", await RefusedAsync(id, "approve", HttpStatusCode.BadRequest, new { permissions = new[] { "p7" } }), StringComparison.Ordinal);

        await PostAsync(id, "approve", new { permissions = allow ? new[] { "p1" } : [] });
        var ready = await WaitAsync(id, "ready");

        Assert.Equal(allow ? 1 : 0, ready["session"]!["permissions"]!.AsArray().Count);
        Assert.Equal(allow ? 20 : 16, ready["tests"]!["tests"]!.AsArray().Count); // goal 4's tests need it
        Assert.Equal(allow ? 4 : 3, ready["tests"]!["goals"]!.AsArray().Count);

        async Task<string> Manifest(string version) => Text((await _client.GetFromJsonAsync<JsonNode>($"/api/tools/{Tool}/package?version={version}", Ct))!["files"]!
            .AsArray().Single(f => Text(f!, "path") == "tool.yaml")!, "content");
        Assert.Contains("abilities: []", await Manifest("1.0.0"), StringComparison.Ordinal);
        var improved = await Manifest("1.1.0");
        Assert.Equal(allow, improved.Contains("abilities: [run]\ncommands: [\"git log\"]\n", StringComparison.Ordinal));
        Assert.Equal(allow, _agents.Commands.Contains("git log"));

        var prompt = Text((await _client.GetFromJsonAsync<JsonNode>($"/api/improvements/{id}/prompts/attempt-1", Ct))!, "text");
        Assert.Equal(allow, prompt.Contains("run `git log`: To find when it started.", StringComparison.Ordinal));

        // The comparison with pasted guidance is fair: it gets the same permissions.
        await PostAsync(id, "versions", new { paste_guidance = true });
        await ComparedAsync(id, "1.2.0");
        Assert.Equal(allow, (await Manifest("1.2.0")).Contains("git log", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_session_that_doesnt_help_makes_three_attempts_and_cannot_be_promoted()
    {
        _agents.Proposals.Enqueue("Be thorough.");
        _agents.Proposals.Enqueue("Be very thorough.");
        _agents.Proposals.Enqueue("Be extremely thorough.");
        var id = await StartAsync();
        await WaitAsync(id, "waiting_for_approval");

        // One open session per tool.
        var second = await _client.PostAsJsonAsync("/api/improvements", new { tool_id = Tool, request = "Something else." }, MccJson.Options, Ct);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

        await PostAsync(id, "approve");
        var ready = await WaitAsync(id, "ready");

        var session = ready["session"]!;
        Assert.Equal(3, session["attempts"]!.AsArray().Count);
        Assert.Null(session["best_attempt"]);
        Assert.Equal("not_better", Text(session["result"]!, "kind"));
        Assert.Null(session["result"]!["final_check"]); // it wasn't run
        Assert.Equal(40 + (3 * 20), ready["usage"]!["tool_runs"]!.GetValue<int>());
        Assert.Contains("can't be promoted", await RefusedAsync(id, "promote", HttpStatusCode.Conflict), StringComparison.Ordinal);

        Assert.Equal("rejected", Text(await PostAsync(id, "reject"), "state"));
        Assert.Equal(("live", "retired", "retired"), (await StatusAsync("1.0.0"), await StatusAsync("1.1.0"), await StatusAsync("1.3.0")));
        Assert.NotEqual(Guid.Empty, await StartAsync()); // closed, so another can start
    }

    [Fact]
    public async Task A_tool_that_already_does_it_stops_before_the_improver()
    {
        _agents.AlwaysUndo = true;
        var id = await StartAsync();
        await WaitAsync(id, "waiting_for_approval");
        await PostAsync(id, "approve");
        var done = await WaitAsync(id, "already_good");

        Assert.Contains("already meets 100%", Text(done["session"]!, "reason"), StringComparison.Ordinal);
        Assert.Empty(done["session"]!["attempts"]!.AsArray());
        Assert.DoesNotContain(_agents.Calls, c => c.StartsWith("improver", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Verdicts_can_be_corrected_and_other_versions_compared_once_there_is_a_result()
    {
        var id = await StartAsync();
        await WaitAsync(id, "waiting_for_approval");
        await PostAsync(id, "approve");
        var ready = await WaitAsync(id, "ready");

        // The person disagrees about a "keep working" test in both runs of the new version: that counts as broken.
        JsonNode corrected = ready;
        var answers = (await _client.GetFromJsonAsync<JsonArray>($"/api/improvements/{id}/tests/t17/answers", Ct))!;
        foreach (var answer in answers.Where(a => Text(a!, "version") == "1.1.0"))
        {
            var response = await _client.PostAsJsonAsync($"/api/improvements/{id}/overrule",
                new { answer_key = Text(answer!, "answer_key"), expectation_id = "e1", passed = false, note = "It only looks done." }, MccJson.Options, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            corrected = (await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
        }

        Assert.Equal(("not_better", "improved", 2),
            (Text(corrected["session"]!["result"]!, "kind"), Text(corrected["session"]!["judge_result"]!, "kind"), corrected["corrections"]!.GetValue<int>()));
        await RefusedAsync(id, "promote", HttpStatusCode.Conflict);

        // The guidance pasted onto the old instructions, on the same tests.
        await PostAsync(id, "versions", new { paste_guidance = true });
        var pasted = (await ComparedAsync(id, "1.2.0"))!;
        Assert.Equal(("pasted_guidance", "improved"), (Text(pasted, "kind"), Text(pasted["result"]!, "kind")));
        Assert.Equal("retired", await StatusAsync("1.2.0")); // never offered as a candidate

        // A version made worse on purpose: the tests notice.
        var files = new List<ToolFileDto>
        {
            new("tool.yaml", $"id: {Tool}\nversion: 1.9.0\ndescription: Test tool.\ninputs: [task]\noutput:\n  format: text\n"),
            new("SKILL.md", $"---\nname: {Tool}\ndescription: Test tool.\n---\nSay as little as possible.\n"),
        };
        Assert.Equal(HttpStatusCode.OK, (await _client.PostAsJsonAsync($"/api/tools/{Tool}/candidates", new { files }, MccJson.Options, Ct)).StatusCode);
        await PostAsync(id, "versions", new { version = "1.9.0" });
        var worse = (await ComparedAsync(id, "1.9.0"))!;
        Assert.Equal(("existing", "not_better"), (Text(worse, "kind"), Text(worse["result"]!, "kind")));
        Assert.Equal(4, worse["result"]!["broken"]!.AsArray().Count);
        Assert.Contains("already has its scores", await RefusedAsync(id, "versions", HttpStatusCode.BadRequest, new { version = "1.0.0" }), StringComparison.Ordinal);

        // The session's own result didn't change.
        Assert.Equal("ready", Text((await DetailAsync(id))["session"]!, "state"));
    }

    [Fact]
    public async Task A_stopped_session_continues_where_it_was_even_after_the_api_restarts()
    {
        var id = await StartAsync();
        await WaitAsync(id, "waiting_for_approval");

        _agents.HangAfter = 11; // the writer, then 10 of the old version's runs
        await PostAsync(id, "approve");
        await _agents.Hanging.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await PostAsync(id, "stop");
        var stopped = await WaitAsync(id, "stopped");
        var saved = stopped["usage"]!["tool_runs"]!.GetValue<int>();
        Assert.InRange(saved, 7, 10); // stopping can lose the (up to 3) other runs that weren't saved yet

        // Resumed, and then the API itself stops.
        _agents.HangAgainAfter(10);
        await PostAsync(id, "resume");
        await _agents.Hanging.Task.WaitAsync(TimeSpan.FromSeconds(60), Ct);
        _client.Dispose();
        await _factory.DisposeAsync();
        _agents.HangAfter = int.MaxValue;
        (_factory, _client) = Host();

        var afterRestart = await DetailAsync(id);
        Assert.Equal("stopped", Text(afterRestart["session"]!, "state"));
        Assert.Contains("API stopped", Text(afterRestart["session"]!, "reason"), StringComparison.Ordinal);
        Assert.InRange(afterRestart["usage"]!["tool_runs"]!.GetValue<int>(), saved + 7, saved + 10);

        await PostAsync(id, "resume");
        var ready = await WaitAsync(id, "ready");
        Assert.Equal("improved", Text(ready["session"]!["result"]!, "kind"));
        Assert.Equal(80, ready["usage"]!["tool_runs"]!.GetValue<int>()); // 40 + 20 + 20: nothing saved ran again
    }

    [Fact]
    public async Task What_cannot_be_improved_is_refused()
    {
        async Task<string> Start(string tool, string request)
        {
            var response = await _client.PostAsJsonAsync("/api/improvements", new { tool_id = tool, request }, MccJson.Options, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            return await response.Content.ReadAsStringAsync(Ct);
        }

        var github = $"gh-{_suffix}";
        await PublishAsync(github, "inputs: [change, \"github:pr\"]\noutput:\n  format: text\n");

        Assert.Contains("GitHub data", await Start(github, "Better."), StringComparison.Ordinal);
        Assert.Contains("no live version", await Start($"nothing-{_suffix}", "Better."), StringComparison.Ordinal);
        Assert.Contains("say what should be better", await Start(Tool, " "), StringComparison.Ordinal);
        Assert.Empty(_agents.Calls);
        Assert.Equal(HttpStatusCode.NotFound, (await _client.GetAsync($"/api/improvements/{Guid.NewGuid()}", Ct)).StatusCode);
    }

    private static string Text(JsonNode node, string name) => node[name]?.GetValue<string>() ?? "";

    private async Task<Guid> StartAsync()
    {
        var response = await _client.PostAsJsonAsync("/api/improvements", new { tool_id = Tool, request = Hint, guidance = "One sentence is enough." }, MccJson.Options, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync(Ct));
        return Guid.Parse(Text((await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!, "id"));
    }

    private async Task<JsonNode> DetailAsync(Guid id) => (await _client.GetFromJsonAsync<JsonNode>($"/api/improvements/{id}", Ct))!;

    private async Task<JsonNode> PutAsync(Guid id, JsonNode tests)
    {
        var response = await _client.PutAsJsonAsync($"/api/improvements/{id}/tests", tests, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
        return (await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
    }

    private async Task<JsonNode> PostAsync(Guid id, string action, object? body = null)
    {
        var response = await _client.PostAsJsonAsync($"/api/improvements/{id}/{action}", body ?? new { }, MccJson.Options, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<JsonNode>(Ct))!;
    }

    private async Task<string> RefusedAsync(Guid id, string action, HttpStatusCode status, object? body = null)
    {
        var response = await _client.PostAsJsonAsync($"/api/improvements/{id}/{action}", body ?? new { }, MccJson.Options, Ct);
        Assert.Equal(status, response.StatusCode);
        return System.Net.WebUtility.HtmlDecode(Regex.Unescape(await response.Content.ReadAsStringAsync(Ct)));
    }

    private async Task<JsonNode> WaitAsync(Guid id, string state)
    {
        JsonNode detail = null!;
        for (var i = 0; i < 900; i++)
        {
            detail = await DetailAsync(id);
            var now = Text(detail["session"]!, "state");
            if (now == state)
            {
                return detail;
            }

            Assert.True(now != "failed", $"failed: {Text(detail["session"]!, "reason")}");
            await Task.Delay(100, Ct);
        }

        Assert.Fail($"still {Text(detail["session"]!, "state")}, not {state}");
        return detail;
    }

    private async Task<JsonNode?> ComparedAsync(Guid id, string version)
    {
        for (var i = 0; i < 900; i++)
        {
            var found = (await DetailAsync(id))["session"]!["compared"]!.AsArray().FirstOrDefault(c => Text(c!, "version") == version);
            if (found is not null && Text(found, "state") is not ("queued" or "scoring"))
            {
                Assert.True(Text(found, "state") == "done", Text(found, "error"));
                return found;
            }

            await Task.Delay(100, Ct);
        }

        return null;
    }

    private async Task<string> StatusAsync(string version)
    {
        var tool = (await _client.GetFromJsonAsync<JsonNode>($"/api/tools/{Tool}", Ct))!;
        return Text(tool["versions"]!.AsArray().Single(v => Text(v!, "version") == version)!, "status");
    }

    private async Task PublishAsync(string id, string manifest, params (string Path, string Content)[] extra)
    {
        var files = new List<ToolFileDto>
        {
            new("tool.yaml", $"id: {id}\nversion: 1.0.0\ndescription: Test tool.\nabilities: []\n{manifest}"),
            new("SKILL.md", $"---\nname: {id}\ndescription: Test tool.\n---\nDo it.\n"),
        };
        files.AddRange(extra.Select(e => new ToolFileDto(e.Path, e.Content)));
        var response = await _client.PostAsJsonAsync("/api/tools/publish", new PublishToolRequest(files), MccJson.Options, Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync(Ct));
    }

    private sealed class Delivery : IToolDelivery
    {
        public string? NotConfiguredReason => null;

        public string? Target => "octo/tools@main:tools/";

        public Task<PullRequestLink?> DeliverAsync(ToolPackage package, string? previouslyLive, CancellationToken ct) =>
            Task.FromResult<PullRequestLink?>(new PullRequestLink(1, "https://github.test/pull/1", false));
    }

    private sealed class ScriptedAdapters(Scripted scripted) : IRunAdapters
    {
        public AdapterRegistry Create(ClaudeCredential? credential, string folder) => new(scripted);
    }

    /// <summary>Plays the tool and MCC's three agents, told apart by the start of their ids.</summary>
    private sealed partial class Scripted : IAgentAdapter
    {
        public const string AdapterName = "scripted";

        private int _count;

        public string Name => AdapterName;

        public ConcurrentQueue<string> Calls { get; } = [];

        /// <summary>What the improver adds to the instructions, attempt by attempt; the hint once there's nothing left.</summary>
        public ConcurrentQueue<string> Proposals { get; } = [];

        public bool AlwaysUndo { get; set; }

        /// <summary>The writer asks to run git log for goal 4's tests.</summary>
        public bool AskForGit { get; set; }

        /// <summary>The commands the tool was allowed to run, over all its runs.</summary>
        public ConcurrentBag<string> Commands { get; } = [];

        /// <summary>Calls after this many never answer, until they're cancelled.</summary>
        public int HangAfter { get; set; } = int.MaxValue;

        public TaskCompletionSource Hanging { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void HangAgainAfter(int more)
        {
            Hanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _count = 0;
            HangAfter = more;
        }

        public async Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _count) > HangAfter)
            {
                Hanging.TrySetResult();
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            Calls.Enqueue(request.ToolId);
            foreach (var command in request.Commands ?? [])
            {
                Commands.Add(command);
            }

            return request.ToolId.Split('-')[0] switch
            {
                "writer" => Json(Tests(AskForGit)),
                "judge" => Json(new { results = Expectation().Matches(request.Input).Select(m => Judge(m.Groups[1].Value, m.Groups[2].Value, request.Input)).ToArray() }),
                "improver" => Json(new
                {
                    skill_md = CurrentSkill().Match(request.Input).Groups[1].Value + "\n\n" + (Proposals.TryDequeue(out var next) ? next : Hint) + "\n",
                    changes = new[] { new { what = "Asked for undo steps.", why = "Answers never said how to undo.", goal = "g1" } },
                    summary = "Says how to undo things.",
                }),
                _ => Ok(request.Instructions.Contains("as little as possible", StringComparison.Ordinal) ? "No."
                    : AlwaysUndo || request.Instructions.Contains(Hint, StringComparison.Ordinal) ? "Done. Undo: revert it." : "Done."),
            };
        }

        /// <summary>4 goals and "keep working", 4 tests each. The first one's file name is what a careless proposal copies.</summary>
        private static object Tests(bool askForGit) => new
        {
            goals = Enumerable.Range(1, 4).Select(i => new { id = $"g{i}", text = $"Goal {i}." }),
            notes = "",
            rule_changes = askForGit ? new object[] { new { current = "Do it.", becomes = "It says when it started." } } : [],
            permissions = askForGit ? new object[] { new { id = "p1", ability = "run", commands = new[] { "git log" }, why = "To find when it started." } } : [],
            tests = Enumerable.Range(1, 20).Select(n => new
            {
                id = $"t{n}", goal = n > 16 ? "keep" : $"g{((n - 1) / 4) + 1}", title = $"Situation t{n}", task = $"Situation t{n}. Do it.",
                files = new[] { new { path = "src/orders.js", content = "let a = 1;\n" } }, changed_files = Array.Empty<object>(),
                needs = askForGit && n is > 12 and <= 16 ? new[] { "p1" } : [],
                history = askForGit && n is > 12 and <= 16 ? new object[] { new { message = "Change a", date = "2025-03-14", files = new[] { new { path = "src/orders.js", content = "let a = 2;\n" } } } } : [],
                expectations = new[] { new { id = "e1", text = n > 16 ? "Says it's done." : "Says how to undo it.", check = "judge", value = "" } },
            }),
        };

        private static object Judge(string id, string expectation, string input)
        {
            var answer = input.Split("# The answer")[1].Split("# The files it changed")[0];
            var passed = answer.Contains(expectation.Contains("undo", StringComparison.Ordinal) ? "Undo" : "Done.", StringComparison.Ordinal);
            return new { id, evidence = passed ? "Done." : "nothing found", reason = "Looked for it.", passed };
        }

        private static AgentResult Ok(string text) => new()
        {
            ExitStatus = ToolExitStatus.Ok, RawOutput = text, DurationMs = 5, Model = "haiku", Usage = new Usage(100, 10, 0.01m),
            PlanUsage = new PlanUsage("allowed", 0.2, null, 0.1, null),
        };

        private static AgentResult Json(object answer)
        {
            var json = JsonSerializer.Serialize(answer);
            return Ok(json) with { Output = JsonDocument.Parse(json).RootElement.Clone() };
        }

        [GeneratedRegex(@"(?m)^- (e\d): (.+)$")]
        private static partial Regex Expectation();

        [GeneratedRegex(@"## The tool's current SKILL\.md\n\n```markdown\n([\s\S]*?)\n```")]
        private static partial Regex CurrentSkill();
    }
}
