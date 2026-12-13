using System.Net;
using System.Text;

namespace Mcc.GitHub.Tests;

public sealed class GitHubAccountApiTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Answers each request with the next queued response for its path; records what was sent.</summary>
    private sealed class Script : HttpMessageHandler
    {
        private readonly Dictionary<string, Queue<Func<HttpResponseMessage>>> _responses = [];

        public List<(string Path, string? Body, string? Authorization)> Calls { get; } = [];

        public Script On(string path, string json, HttpStatusCode status = HttpStatusCode.OK, Action<HttpResponseMessage>? configure = null)
        {
            if (!_responses.TryGetValue(path, out var queue))
            {
                _responses[path] = queue = new Queue<Func<HttpResponseMessage>>();
            }

            queue.Enqueue(() =>
            {
                var response = new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
                configure?.Invoke(response);
                return response;
            });
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Calls.Add((path + request.RequestUri.Query, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken),
                request.Headers.Authorization?.ToString()));
            return _responses.TryGetValue(path, out var queue) && queue.Count > 0
                ? queue.Dequeue()()
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"message":"Not Found"}""") };
        }
    }

    private static GitHubAccountApi Api(Script script) => new(new HttpClient(script));

    [Fact]
    public async Task Device_flow_starts_with_a_code_for_the_person()
    {
        var script = new Script().On("/login/device/code", """
            {"device_code":"dev-123","user_code":"WDJB-MJHT","verification_uri":"https://github.com/login/device","expires_in":900,"interval":5}
            """);

        var start = await Api(script).StartDeviceFlowAsync("Ov23liClient", Ct);

        Assert.Equal(("dev-123", "WDJB-MJHT"), (start.DeviceCode, start.UserCode));
        Assert.Equal(new Uri("https://github.com/login/device"), start.VerificationUri);
        Assert.Equal((TimeSpan.FromMinutes(15), TimeSpan.FromSeconds(5)), (start.ExpiresIn, start.Interval));
        Assert.Contains("client_id=Ov23liClient", script.Calls[0].Body, StringComparison.Ordinal);
        Assert.Contains("scope=repo", script.Calls[0].Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Device_flow_explains_an_app_without_device_flow_enabled()
    {
        var script = new Script().On("/login/device/code", """{"error":"device_flow_disabled","error_description":"Device Flow must be explicitly enabled for this App"}""");

        var error = await Assert.ThrowsAsync<GitHubApiException>(() => Api(script).StartDeviceFlowAsync("Ov23liClient", Ct));

        Assert.Contains("Enable Device Flow", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Polling_reports_each_state_until_the_token_arrives()
    {
        var script = new Script()
            .On("/login/oauth/access_token", """{"error":"authorization_pending"}""")
            .On("/login/oauth/access_token", """{"error":"slow_down","interval":10}""")
            .On("/login/oauth/access_token", """{"access_token":"gho_abc","token_type":"bearer","scope":"repo"}""");
        var api = Api(script);

        var pending = await api.PollDeviceFlowAsync("client", "dev-123", Ct);
        var slow = await api.PollDeviceFlowAsync("client", "dev-123", Ct);
        var done = await api.PollDeviceFlowAsync("client", "dev-123", Ct);

        Assert.Equal(DevicePollStatus.Pending, pending.Status);
        Assert.Equal((DevicePollStatus.SlowDown, TimeSpan.FromSeconds(10)), (slow.Status, slow.Interval!.Value));
        Assert.Equal((DevicePollStatus.Authorized, "gho_abc", "repo"), (done.Status, done.AccessToken, done.Scopes));
        Assert.Contains("grant_type=urn%3Aietf%3Aparams%3Aoauth%3Agrant-type%3Adevice_code", script.Calls[0].Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("expired_token", DevicePollStatus.Expired)]
    [InlineData("access_denied", DevicePollStatus.Denied)]
    [InlineData("incorrect_device_code", DevicePollStatus.Failed)]
    public async Task Polling_ends_on_expiry_denial_or_errors(string error, DevicePollStatus expected)
    {
        var script = new Script().On("/login/oauth/access_token", $$"""{"error":"{{error}}"}""");

        var poll = await Api(script).PollDeviceFlowAsync("client", "dev-123", Ct);

        Assert.Equal(expected, poll.Status);
        Assert.NotNull(poll.Error);
        Assert.Null(poll.AccessToken);
    }

    [Fact]
    public async Task Reads_the_signed_in_user_and_the_granted_scopes()
    {
        var script = new Script().On("/user", """{"login":"octo","name":"Octo Cat","avatar_url":"https://avatars.test/octo"}""",
            configure: r => r.Headers.Add("X-OAuth-Scopes", "repo, read:org"));

        var user = await Api(script).GetUserAsync("gho_abc", Ct);

        Assert.Equal(("octo", "Octo Cat", "https://avatars.test/octo"), (user.Login, user.Name, user.AvatarUrl));
        Assert.Equal(["repo", "read:org"], user.Scopes);
        Assert.Equal("Bearer gho_abc", script.Calls[0].Authorization);
    }

    [Fact]
    public async Task Lists_repositories_across_pages()
    {
        static string Repo(int i) => $$"""
            {"full_name":"acme/r{{i}}","name":"r{{i}}","owner":{"login":"acme"},"private":{{(i % 2 == 0 ? "true" : "false")}},
             "permissions":{"push":{{(i == 0 ? "true" : "false")}}},"default_branch":"main","pushed_at":"2026-11-0{{1 + i % 9}}T00:00:00Z",
             "html_url":"https://github.com/acme/r{{i}}"}
            """;
        var script = new Script()
            .On("/user/repos", "[" + string.Join(",", Enumerable.Range(0, 100).Select(Repo)) + "]")
            .On("/user/repos", "[" + string.Join(",", Enumerable.Range(100, 3).Select(Repo)) + "]");

        var repos = await Api(script).ListRepositoriesAsync("gho_abc", Ct);

        Assert.Equal(103, repos.Count);
        Assert.Equal(new GitHubRepositoryInfo("acme/r0", "acme", "r0", true, true, "main", new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero), "https://github.com/acme/r0"), repos[0]);
        Assert.Contains("page=2", script.Calls[1].Path, StringComparison.Ordinal);
        Assert.Contains("affiliation=owner,collaborator,organization_member", script.Calls[0].Path, StringComparison.Ordinal);
    }
}
