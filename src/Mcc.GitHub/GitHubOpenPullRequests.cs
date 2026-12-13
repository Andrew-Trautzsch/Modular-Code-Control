using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Mcc.GitHub;

/// <summary>An open pull request, as the list of a repository's pull requests shows it.</summary>
/// <param name="HeadSha">The commit at the tip of the PR's branch: a new push changes it.</param>
/// <param name="Author">The login of whoever opened it.</param>
public sealed record OpenPullRequest(
    int Number, string HeadSha, string HeadRef, string BaseRef, bool Draft, string Title, string? Author, DateTimeOffset UpdatedAt);

/// <summary>A repository's open pull requests, or "nothing changed since last time".</summary>
/// <param name="NotModified">GitHub answered 304 to the conditional request: the list is the same as at <c>ETag</c>.</param>
/// <param name="ETag">Pass it to the next call. Null when the list spans several pages (those aren't asked conditionally).</param>
public sealed record OpenPullRequestList(bool NotModified, IReadOnlyList<OpenPullRequest> PullRequests, string? ETag)
{
    public static OpenPullRequestList Unchanged(string etag) => new(true, [], etag);
}

/// <summary>
/// Lists a repository's open pull requests for the dashboard's watches (milestone 6). The first page is asked with
/// <c>If-None-Match</c>, so an unchanged list costs a 304 that doesn't count against GitHub's rate limit.
/// </summary>
public sealed class GitHubOpenPullRequests(HttpClient http, Uri? apiUrl = null)
{
    private const int MaxPages = 10; // 1,000 open pull requests
    private const string ReadHint = "check that the GitHub sign-in can read this repository";

    private readonly Uri _apiUrl = apiUrl ?? PullRequestContext.DefaultApiUrl;

    /// <exception cref="GitHubApiException">GitHub refused, e.g. the repository doesn't exist or the token can't see it.</exception>
    public async Task<OpenPullRequestList> ListAsync(string owner, string repo, string token, string? etag, CancellationToken ct)
    {
        var items = new List<OpenPullRequest>();
        Uri? next = new(_apiUrl, $"repos/{Uri.EscapeDataString(owner)}/{Uri.EscapeDataString(repo)}/pulls?state=open&per_page=100");
        string? firstETag = null;
        var pages = 0;
        while (next is not null && pages < MaxPages)
        {
            using var request = GitHubRest.Request(HttpMethod.Get, next, token);
            if (pages == 0 && etag is not null)
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            }

            using var response = await http.SendAsync(request, ct);
            if (pages == 0 && response.StatusCode == HttpStatusCode.NotModified && etag is not null)
            {
                return OpenPullRequestList.Unchanged(etag);
            }

            await GitHubRest.EnsureSuccessAsync(response, ReadHint, ct);
            if (pages == 0)
            {
                firstETag = response.Headers.ETag?.ToString();
            }

            var page = await response.Content.ReadFromJsonAsync<List<JsonElement>>(ct) ?? [];
            items.AddRange(page.Select(Read));
            next = GitHubClient.NextPage(response);
            pages++;
        }

        return new OpenPullRequestList(false, items, pages == 1 ? firstETag : null);
    }

    private static OpenPullRequest Read(JsonElement pr)
    {
        var head = pr.GetProperty("head");
        return new OpenPullRequest(
            pr.GetProperty("number").GetInt32(),
            head.GetProperty("sha").GetString() ?? "",
            head.GetProperty("ref").GetString() ?? "",
            pr.GetProperty("base").GetProperty("ref").GetString() ?? "",
            pr.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True,
            pr.TryGetProperty("title", out var title) ? title.GetString() ?? "" : "",
            pr.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object && user.TryGetProperty("login", out var login)
                ? login.GetString()
                : null,
            pr.TryGetProperty("updated_at", out var updated) && updated.TryGetDateTimeOffset(out var at) ? at : DateTimeOffset.MinValue);
    }
}
