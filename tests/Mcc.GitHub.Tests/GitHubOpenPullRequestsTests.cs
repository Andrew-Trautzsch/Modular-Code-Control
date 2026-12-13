using System.Net;
using System.Text;
using System.Text.Json;

namespace Mcc.GitHub.Tests;

/// <summary>Listing a repository's open pull requests for watches (milestone 6).</summary>
public sealed class GitHubOpenPullRequestsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Uri Api = new("https://api.github.test/");

    private static object Pr(int number, string sha, bool draft = false) => new
    {
        number,
        title = $"Change {number}",
        draft,
        user = new { login = "octocat" },
        head = new { @ref = $"branch-{number}", sha },
        @base = new { @ref = "main" },
        updated_at = "2026-12-01T10:00:00Z",
    };

    [Fact]
    public async Task Lists_open_pull_requests_and_asks_again_with_the_etag()
    {
        var github = new Pages([[Pr(7, "abc"), Pr(8, "def", draft: true)]], etag: "\"v1\"");
        var lister = new GitHubOpenPullRequests(new HttpClient(github), Api);

        var first = await lister.ListAsync("acme", "widgets", "tok", etag: null, Ct);

        Assert.False(first.NotModified);
        Assert.Equal("\"v1\"", first.ETag);
        Assert.Equal([(7, "abc", false), (8, "def", true)], first.PullRequests.Select(p => (p.Number, p.HeadSha, p.Draft)));
        var seven = first.PullRequests[0];
        Assert.Equal(("branch-7", "main", "Change 7", "octocat"), (seven.HeadRef, seven.BaseRef, seven.Title, seven.Author));
        Assert.Equal("/repos/acme/widgets/pulls", github.Requests[0].RequestUri!.AbsolutePath);
        Assert.Contains("state=open", github.Requests[0].RequestUri!.Query, StringComparison.Ordinal);
        Assert.Equal("Bearer tok", github.Requests[0].Headers.Authorization!.ToString());

        var second = await lister.ListAsync("acme", "widgets", "tok", first.ETag, Ct);

        Assert.True(second.NotModified);
        Assert.Equal("\"v1\"", second.ETag);
        Assert.Equal("\"v1\"", string.Join(",", github.Requests[1].Headers.GetValues("If-None-Match")));
    }

    [Fact]
    public async Task Several_pages_are_all_read_and_not_cached()
    {
        var github = new Pages([[Pr(1, "a")], [Pr(2, "b")], [Pr(3, "c")]], etag: "\"v1\"");

        var list = await new GitHubOpenPullRequests(new HttpClient(github), Api).ListAsync("acme", "widgets", "tok", null, Ct);

        Assert.Equal([1, 2, 3], list.PullRequests.Select(p => p.Number));
        Assert.Null(list.ETag); // later pages can change without the first page's ETag changing
    }

    [Fact]
    public async Task A_repository_it_cannot_see_is_an_error_with_the_status()
    {
        var github = new Pages([], etag: null) { Status = HttpStatusCode.NotFound };

        var error = await Assert.ThrowsAsync<GitHubApiException>(
            () => new GitHubOpenPullRequests(new HttpClient(github), Api).ListAsync("acme", "secret", "tok", null, Ct));

        Assert.Equal(HttpStatusCode.NotFound, error.Status);
        Assert.Contains("can read this repository", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Answers the pull request list in pages, with a Link header, an ETag on the first page, and 304s for a matching If-None-Match.</summary>
    private sealed class Pages(IReadOnlyList<object[]> pages, string? etag) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public HttpStatusCode Status { get; init; } = HttpStatusCode.OK;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            if (Status != HttpStatusCode.OK)
            {
                return Task.FromResult(new HttpResponseMessage(Status)
                {
                    RequestMessage = request, Content = new StringContent("{\"message\":\"Not Found\"}", Encoding.UTF8, "application/json"),
                });
            }

            var page = request.RequestUri!.Query.Split('&').Select(p => p.TrimStart('?')).FirstOrDefault(p => p.StartsWith("page=", StringComparison.Ordinal))
                is { } p ? int.Parse(p[5..], System.Globalization.CultureInfo.InvariantCulture) : 1;
            if (page == 1 && etag is not null && request.Headers.TryGetValues("If-None-Match", out var match) && match.Contains(etag))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified) { RequestMessage = request });
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new StringContent(JsonSerializer.Serialize(pages[page - 1]), Encoding.UTF8, "application/json"),
            };
            if (page == 1 && etag is not null)
            {
                response.Headers.ETag = System.Net.Http.Headers.EntityTagHeaderValue.Parse(etag);
            }

            if (page < pages.Count)
            {
                response.Headers.Add("Link", $"<{Api}repos/acme/widgets/pulls?state=open&per_page=100&page={page + 1}>; rel=\"next\"");
            }

            return Task.FromResult(response);
        }
    }
}
