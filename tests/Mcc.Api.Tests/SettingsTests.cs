using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Mcc.Api.Settings;
using Mcc.Core.Serialization;
using Mcc.GitHub;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Mcc.Api.Tests;

/// <summary>The Settings page's API: the Claude account (stored encrypted, never returned) and signing in to GitHub.</summary>
public sealed class SettingsTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Shaped like real ones, but not real.
    private const string OauthToken = "sk-ant-oat01-TESTtokenTESTtokenTESTtoken-1234";
    private const string ApiKey = "sk-ant-api03-TESTkeyTESTkeyTESTkey-9876";

    /// <summary>Records the credential it was asked to check instead of calling Claude.</summary>
    private sealed class FakeCheck : IClaudeCheck
    {
        public List<ClaudeCredential> Checked { get; } = [];

        public Task<ClaudeCheckResponse> CheckAsync(ClaudeCredential credential, CancellationToken ct)
        {
            Checked.Add(credential);
            return Task.FromResult(new ClaudeCheckResponse(true, "claude-test-model", 1200, 0.0004m, null));
        }
    }

    /// <summary>GitHub's sign-in and account endpoints: each path answers with its queued responses in order.</summary>
    private sealed class FakeGitHub : HttpMessageHandler
    {
        private readonly Dictionary<string, Queue<(HttpStatusCode Status, string Json, string? Scopes)>> _responses = [];

        public List<(string Path, string? Authorization)> Calls { get; } = [];

        public FakeGitHub On(string path, string json, HttpStatusCode status = HttpStatusCode.OK, string? scopes = null)
        {
            if (!_responses.TryGetValue(path, out var queue))
            {
                _responses[path] = queue = new();
            }

            queue.Enqueue((status, json, scopes));
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add((path, request.Headers.Authorization?.ToString()));
            if (!_responses.TryGetValue(path, out var queue) || queue.Count == 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"message":"Not Found"}""") });
            }

            var (status, json, scopes) = queue.Dequeue();
            var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            if (scopes is not null)
            {
                response.Headers.Add("X-OAuth-Scopes", scopes);
            }

            return Task.FromResult(response);
        }
    }

    private readonly ApiFixture _api;
    private readonly FakeCheck _check = new();
    private readonly FakeGitHub _github = new();
    private readonly WebApplicationFactory<Program> _factory;
    private readonly HttpClient _client;

    public SettingsTests(ApiFixture api)
    {
        _api = api;
        _factory = api.Factory.WithWebHostBuilder(web =>
        {
            web.UseSetting("Tools:Repository", "acme/tools");
            web.ConfigureTestServices(services =>
            {
                services.AddSingleton<IClaudeCheck>(_check);
                services.AddSingleton(new GitHubAccountApi(new HttpClient(_github), new Uri("https://github.test/"), new Uri("https://api.github.test/")));
            });
        });
        _client = _factory.CreateClient();
        _client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ApiFixture.Token);
    }

    public async ValueTask InitializeAsync()
    {
        // Settings are global: start every test from none.
        await using var db = _api.CreateDbContext();
        await db.Settings.ExecuteDeleteAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<(HttpStatusCode Status, JsonElement Body, string Raw)> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: MccJson.Options);
        }

        using var response = await _client.SendAsync(request, Ct);
        var raw = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, raw.Length == 0 ? default : JsonDocument.Parse(raw).RootElement.Clone(), raw);
    }

    private Task<(HttpStatusCode Status, JsonElement Body, string Raw)> GetAsync(string path) => SendAsync(HttpMethod.Get, path);

    [Fact]
    public async Task A_claude_token_is_stored_encrypted_and_never_sent_back()
    {
        var (_, before, _) = await GetAsync("/api/settings/claude");
        Assert.False(before.GetProperty("configured").GetBoolean());

        var (status, saved, raw) = await SendAsync(HttpMethod.Put, "/api/settings/claude", new SaveClaudeCredentialRequest($"  {OauthToken}\n", "Work account"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(saved.GetProperty("configured").GetBoolean());
        Assert.Equal("oauth_token", saved.GetProperty("kind").GetString());
        Assert.Equal("sk-ant-oat…1234", saved.GetProperty("hint").GetString());
        Assert.Equal("Work account", saved.GetProperty("label").GetString());
        Assert.DoesNotContain("TESTtoken", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("TESTtoken", (await GetAsync("/api/settings/claude")).Raw, StringComparison.Ordinal);

        await using var db = _api.CreateDbContext();
        var row = await db.Settings.SingleAsync(s => s.Key == SettingKeys.ClaudeCredential, Ct);
        Assert.True(row.IsSecret);
        Assert.DoesNotContain("TESTtoken", row.Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("hello")]
    [InlineData("sk-ant-oat01 with spaces")]
    [InlineData("ghp_notaclaudetoken1234567890")]
    public async Task Things_that_arent_claude_tokens_are_refused(string token)
    {
        var (status, body, _) = await SendAsync(HttpMethod.Put, "/api/settings/claude", new SaveClaudeCredentialRequest(token));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("token", body.GetProperty("errors")[0].GetProperty("path").GetString());
        Assert.False((await GetAsync("/api/settings/claude")).Body.GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task The_check_uses_the_stored_credential()
    {
        var (missing, _, _) = await SendAsync(HttpMethod.Post, "/api/settings/claude/check");
        Assert.Equal(HttpStatusCode.NotFound, missing);

        await SendAsync(HttpMethod.Put, "/api/settings/claude", new SaveClaudeCredentialRequest(ApiKey));
        var (status, result, _) = await SendAsync(HttpMethod.Post, "/api/settings/claude/check");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal("claude-test-model", result.GetProperty("model").GetString());
        var credential = Assert.Single(_check.Checked);
        Assert.Equal(new ClaudeCredential(ClaudeCredentialKind.ApiKey, ApiKey), credential);
    }

    [Fact]
    public async Task Removing_the_claude_account_goes_back_to_the_machine_login()
    {
        await SendAsync(HttpMethod.Put, "/api/settings/claude", new SaveClaudeCredentialRequest(OauthToken));

        var (status, body, _) = await SendAsync(HttpMethod.Delete, "/api/settings/claude");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(body.GetProperty("configured").GetBoolean());
    }

    [Fact]
    public async Task Signing_in_needs_a_valid_client_id_first()
    {
        var (noClient, _, _) = await SendAsync(HttpMethod.Post, "/api/settings/github/sign-in");
        Assert.Equal(HttpStatusCode.Conflict, noClient);

        var (bad, body, _) = await SendAsync(HttpMethod.Put, "/api/settings/github/client-id", new SetGitHubClientIdRequest("not a client id!"));
        Assert.Equal(HttpStatusCode.BadRequest, bad);
        Assert.Equal("client_id", body.GetProperty("errors")[0].GetProperty("path").GetString());

        var (ok, settings, _) = await SendAsync(HttpMethod.Put, "/api/settings/github/client-id", new SetGitHubClientIdRequest(" Ov23liTestClient "));
        Assert.Equal(HttpStatusCode.OK, ok);
        Assert.Equal("Ov23liTestClient", settings.GetProperty("client_id").GetString());
        Assert.False(settings.GetProperty("signed_in").GetBoolean());
        Assert.Equal("none", settings.GetProperty("origin").GetString());
    }

    private async Task<string> StartSignInAsync()
    {
        await SendAsync(HttpMethod.Put, "/api/settings/github/client-id", new SetGitHubClientIdRequest("Ov23liTestClient"));
        _github.On("/login/device/code",
            """{"device_code":"dev-secret","user_code":"WDJB-MJHT","verification_uri":"https://github.test/login/device","expires_in":900,"interval":0}""");
        var (status, start, raw) = await SendAsync(HttpMethod.Post, "/api/settings/github/sign-in");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("WDJB-MJHT", start.GetProperty("user_code").GetString());
        Assert.DoesNotContain("dev-secret", raw, StringComparison.Ordinal); // the device code stays on the server
        return start.GetProperty("flow_id").GetString()!;
    }

    [Fact]
    public async Task Signing_in_stores_the_account_and_turns_on_pull_requests()
    {
        var (_, before, _) = await GetAsync("/api/delivery");
        Assert.False(before.GetProperty("instances").GetProperty("configured").GetBoolean());
        Assert.Contains("sign in", before.GetProperty("instances").GetProperty("reason").GetString(), StringComparison.Ordinal);

        var flow = await StartSignInAsync();
        _github
            .On("/login/oauth/access_token", """{"error":"authorization_pending"}""")
            .On("/login/oauth/access_token", """{"access_token":"gho_TESTtoken42","token_type":"bearer","scope":"repo"}""")
            .On("/user", """{"login":"octo","name":"Octo Cat","avatar_url":"https://avatars.test/octo"}""", scopes: "repo");

        var (_, pending, _) = await SendAsync(HttpMethod.Post, $"/api/settings/github/sign-in/{flow}");
        var (_, done, _) = await SendAsync(HttpMethod.Post, $"/api/settings/github/sign-in/{flow}");

        Assert.Equal("pending", pending.GetProperty("status").GetString());
        Assert.Equal(("signed_in", "octo"), (done.GetProperty("status").GetString(), done.GetProperty("login").GetString()));
        Assert.Contains(_github.Calls, c => c.Path == "/user" && c.Authorization == "Bearer gho_TESTtoken42");

        var (_, settings, raw) = await GetAsync("/api/settings/github");
        Assert.True(settings.GetProperty("signed_in").GetBoolean());
        Assert.Equal(("octo", "Octo Cat", "sign_in"), (settings.GetProperty("login").GetString(), settings.GetProperty("name").GetString(), settings.GetProperty("origin").GetString()));
        Assert.Equal(["repo"], settings.GetProperty("scopes").EnumerateArray().Select(s => s.GetString()));
        Assert.DoesNotContain("gho_TESTtoken42", raw, StringComparison.Ordinal);

        var (_, after, _) = await GetAsync("/api/delivery");
        Assert.True(after.GetProperty("instances").GetProperty("configured").GetBoolean());
        Assert.True(after.GetProperty("tools").GetProperty("configured").GetBoolean());
        Assert.Equal("acme/tools@main:tools/", after.GetProperty("tools").GetProperty("target").GetString());

        await using var db = _api.CreateDbContext();
        var row = await db.Settings.SingleAsync(s => s.Key == SettingKeys.GitHubToken, Ct);
        Assert.DoesNotContain("gho_TESTtoken42", row.Value, StringComparison.Ordinal);

        // The flow is finished: polling it again is unknown.
        var (again, _, _) = await SendAsync(HttpMethod.Post, $"/api/settings/github/sign-in/{flow}");
        Assert.Equal(HttpStatusCode.NotFound, again);
    }

    [Theory]
    [InlineData("expired_token", "expired")]
    [InlineData("access_denied", "denied")]
    public async Task A_sign_in_can_expire_or_be_cancelled(string error, string expected)
    {
        var flow = await StartSignInAsync();
        _github.On("/login/oauth/access_token", $$"""{"error":"{{error}}"}""");

        var (_, poll, _) = await SendAsync(HttpMethod.Post, $"/api/settings/github/sign-in/{flow}");

        Assert.Equal(expected, poll.GetProperty("status").GetString());
        Assert.False((await GetAsync("/api/settings/github")).Body.GetProperty("signed_in").GetBoolean());
    }

    [Fact]
    public async Task Repositories_are_listed_for_the_signed_in_account_and_sign_out_forgets_it()
    {
        var (signedOut, _, _) = await GetAsync("/api/github/repositories");
        Assert.Equal(HttpStatusCode.Conflict, signedOut);

        var flow = await StartSignInAsync();
        _github
            .On("/login/oauth/access_token", """{"access_token":"gho_TESTtoken42","scope":"repo"}""")
            .On("/user", """{"login":"octo"}""", scopes: "repo")
            .On("/user/repos", """
                [{"full_name":"octo/app","name":"app","owner":{"login":"octo"},"private":true,"permissions":{"push":true},
                  "default_branch":"main","pushed_at":"2026-12-01T10:00:00Z","html_url":"https://github.com/octo/app"},
                 {"full_name":"acme/site","name":"site","owner":{"login":"acme"},"private":false,"permissions":{"push":false},
                  "default_branch":"trunk","pushed_at":null,"html_url":"https://github.com/acme/site"}]
                """);
        await SendAsync(HttpMethod.Post, $"/api/settings/github/sign-in/{flow}");

        var (status, repos, _) = await GetAsync("/api/github/repositories");

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["octo/app", "acme/site"], repos.EnumerateArray().Select(r => r.GetProperty("full_name").GetString()));
        Assert.True(repos[0].GetProperty("can_push").GetBoolean());
        Assert.Contains(_github.Calls, c => c.Path == "/user/repos" && c.Authorization == "Bearer gho_TESTtoken42");

        var (_, after, _) = await SendAsync(HttpMethod.Delete, "/api/settings/github/sign-in");
        Assert.False(after.GetProperty("signed_in").GetBoolean());
        Assert.Equal("none", after.GetProperty("origin").GetString());
        Assert.Equal(HttpStatusCode.Conflict, (await GetAsync("/api/github/repositories")).Status);
    }
}
