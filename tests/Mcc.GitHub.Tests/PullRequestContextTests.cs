namespace Mcc.GitHub.Tests;

public sealed class PullRequestContextTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mcc-gh-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string EventFile(string json)
    {
        var path = Path.Combine(_dir, "event.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static Func<string, string?> Env(Dictionary<string, string?> values) => key => values.GetValueOrDefault(key);

    private const string PullRequestEvent = """
        { "action": "synchronize", "number": 7,
          "pull_request": { "number": 7, "head": { "sha": "abc123", "ref": "feature" }, "base": { "ref": "main" } } }
        """;

    [Fact]
    public void Reads_the_pull_request_from_the_actions_environment()
    {
        var context = PullRequestContext.FromEnvironment(Env(new()
        {
            ["GITHUB_REPOSITORY"] = "acme/widgets",
            ["GITHUB_EVENT_PATH"] = EventFile(PullRequestEvent),
            ["GITHUB_TOKEN"] = "t",
            ["GITHUB_ACTOR"] = "octocat",
        }), out var error);

        Assert.Null(error);
        Assert.Equal(("acme", "widgets", 7, "abc123"), (context!.Owner, context.Repo, context.Number, context.HeadSha));
        Assert.Equal("pull_request.synchronize", context.Trigger);
        Assert.Equal("octocat", context.Actor);
        Assert.Equal(PullRequestContext.DefaultApiUrl, context.ApiUrl);
        Assert.Equal("acme/widgets#7", context.ToString());
    }

    [Fact]
    public void Uses_the_enterprise_api_url_when_set()
    {
        var context = PullRequestContext.FromEnvironment(Env(new()
        {
            ["GITHUB_REPOSITORY"] = "acme/widgets",
            ["GITHUB_EVENT_PATH"] = EventFile(PullRequestEvent),
            ["GITHUB_TOKEN"] = "t",
            ["GITHUB_API_URL"] = "https://github.acme.com/api/v3",
        }), out _);

        Assert.Equal("https://github.acme.com/api/v3/", context!.ApiUrl.ToString());
    }

    [Theory]
    [InlineData(null, "t", "GITHUB_REPOSITORY")]
    [InlineData("acme/widgets", null, "GITHUB_TOKEN")]
    public void Missing_settings_are_explained(string? repository, string? token, string expected)
    {
        var context = PullRequestContext.FromEnvironment(Env(new()
        {
            ["GITHUB_REPOSITORY"] = repository,
            ["GITHUB_EVENT_PATH"] = EventFile(PullRequestEvent),
            ["GITHUB_TOKEN"] = token,
        }), out var error);

        Assert.Null(context);
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_push_event_has_no_pull_request()
    {
        var context = PullRequestContext.FromEnvironment(Env(new()
        {
            ["GITHUB_REPOSITORY"] = "acme/widgets",
            ["GITHUB_EVENT_PATH"] = EventFile("""{ "ref": "refs/heads/main", "after": "abc" }"""),
            ["GITHUB_TOKEN"] = "t",
        }), out var error);

        Assert.Null(context);
        Assert.Contains("wasn't triggered by a pull request", error, StringComparison.Ordinal);
    }
}
