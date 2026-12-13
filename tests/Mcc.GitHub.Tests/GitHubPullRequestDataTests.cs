using System.Net;

namespace Mcc.GitHub.Tests;

/// <summary>GitHub data MCC fetches for tools with <c>github:</c> inputs, written as text for an agent.</summary>
public sealed class GitHubPullRequestDataTests
{
    private const string Head = "abc1234def5678abc1234def5678abc1234def56";

    private readonly FakeGitHub _github = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public GitHubPullRequestDataTests()
    {
        _github.PullRequest = new
        {
            number = 7,
            title = "Add dark mode (fixes #3)",
            body = "Adds a toggle. Related to #4 and other/repo#9. Not an issue: &#8212;",
            state = "open",
            draft = false,
            user = new { login = "octocat" },
            @base = new { @ref = "main" },
            head = new { @ref = "dark-mode", sha = Head },
            labels = new[] { new { name = "ui" } },
            html_url = "https://github.test/acme/widgets/pull/7",
        };
    }

    private GitHubPullRequestData Data(string token = "gh-token") =>
        new(new HttpClient(_github), new PullRequestContext(new Uri("https://api.github.test/"), "acme", "widgets", 7, HeadSha: "", token));

    [Fact]
    public async Task Pr_describes_the_pull_request()
    {
        var text = await Data().FetchAsync("pr", Ct);

        Assert.Contains("#7 Add dark mode (fixes #3)", text, StringComparison.Ordinal);
        Assert.Contains("author: @octocat · base: main <- head: dark-mode", text, StringComparison.Ordinal);
        Assert.Contains("Labels: ui", text, StringComparison.Ordinal);
        Assert.Contains("Adds a toggle.", text, StringComparison.Ordinal);
        Assert.Equal("acme/widgets#7", Data().PullRequest);
    }

    [Fact]
    public async Task Comments_include_the_conversation_and_inline_comments_with_their_lines()
    {
        _github.IssueComments.Add(new FakeGitHub.IssueComment(1, "Looks good overall."));
        _github.SeedReviewComment("src/theme.css", 12, "This color fails contrast.");

        var text = await Data().FetchAsync("comments", Ct);

        Assert.Contains("Conversation comments (1):", text, StringComparison.Ordinal);
        Assert.Contains("Looks good overall.", text, StringComparison.Ordinal);
        Assert.Contains("on src/theme.css line 12", text, StringComparison.Ordinal);
        Assert.Contains("This color fails contrast.", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reviews_show_each_reviews_state()
    {
        _github.Reviews.Add(new { user = new { login = "reviewer" }, state = "CHANGES_REQUESTED", body = "Please add tests." });

        var text = await Data().FetchAsync("reviews", Ct);

        Assert.Contains("@reviewer: CHANGES_REQUESTED", text, StringComparison.Ordinal);
        Assert.Contains("Please add tests.", text, StringComparison.Ordinal);
        Assert.Equal("No reviews.", await new GitHubPullRequestData(new HttpClient(new FakeGitHub()), new PullRequestContext(
            new Uri("https://api.github.test/"), "acme", "widgets", 7, "", "t")).FetchAsync("reviews", Ct));
    }

    [Fact]
    public async Task Issues_are_the_ones_the_title_and_description_mention()
    {
        _github.Issues[3] = new { number = 3, title = "No dark mode", state = "open", body = "It's too bright.", user = new { login = "user1" } };

        var text = await Data().FetchAsync("issues", Ct);

        Assert.Contains("#3 (issue, open, by @user1): No dark mode", text, StringComparison.Ordinal);
        Assert.Contains("It's too bright.", text, StringComparison.Ordinal);
        Assert.Contains("#4: not found", text, StringComparison.Ordinal);
        Assert.DoesNotContain("#9", text, StringComparison.Ordinal);    // another repository's issue
        Assert.DoesNotContain("8212", text, StringComparison.Ordinal);  // an HTML entity, not an issue
    }

    [Theory]
    [InlineData("Fixes #12 and #13, see #12 again", new[] { 12, 13 })]
    [InlineData("other/repo#5 and abc#6 and (#7)", new[] { 7 })]
    [InlineData("no references", new int[0])]
    public void Issue_references_are_found_in_order_without_repeats(string text, int[] expected)
    {
        Assert.Equal(expected, GitHubPullRequestData.IssueReferences(text));
    }

    [Fact]
    public async Task Checks_are_read_for_the_head_commit()
    {
        _github.CheckRuns.Add(new { name = "build", status = "completed", conclusion = "failure", output = new { title = "2 tests failed", summary = "ThemeTests.Contrast" } });

        var text = await Data().FetchAsync("checks", Ct);

        Assert.Contains("Checks on the head commit abc1234 (1):", text, StringComparison.Ordinal);
        Assert.Contains("--- build: completed, failure", text, StringComparison.Ordinal);
        Assert.Contains("ThemeTests.Contrast", text, StringComparison.Ordinal);
        Assert.Contains(_github.Calls, c => c.Path.EndsWith($"/commits/{Head}/check-runs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_pull_request_is_fetched_once_and_the_token_only_goes_to_GitHub()
    {
        var data = Data();

        await data.FetchAsync("pr", Ct);
        await data.FetchAsync("issues", Ct);
        await data.FetchAsync("checks", Ct);

        Assert.Single(_github.Calls, c => c.Path.EndsWith("/pulls/7", StringComparison.Ordinal));
        Assert.All(_github.Calls, c => Assert.Equal("Bearer gh-token", c.Headers["Authorization"]));
        Assert.DoesNotContain("gh-token", await data.FetchAsync("pr", Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Long_texts_are_cut()
    {
        _github.PullRequest = new { number = 7, title = "Big", body = new string('x', 10_000), user = new { login = "a" } };

        var text = await Data().FetchAsync("pr", Ct);

        Assert.Contains($"[cut off by MCC after {GitHubPullRequestData.MaxBodyChars:N0} characters]", text, StringComparison.Ordinal);
        Assert.True(text.Length < 5_000);
    }

    [Fact]
    public async Task GitHub_refusing_throws_with_a_permissions_hint()
    {
        _github.Failures["/check-runs"] = HttpStatusCode.Forbidden;

        var error = await Assert.ThrowsAsync<GitHubApiException>(() => Data().FetchAsync("checks", Ct));

        Assert.Contains("checks: read", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unknown_data_is_refused()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => Data().FetchAsync("secrets", Ct));
    }
}
