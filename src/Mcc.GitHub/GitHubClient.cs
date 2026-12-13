using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mcc.Core;

namespace Mcc.GitHub;

public sealed class GitHubApiException(HttpStatusCode status, string message) : Exception(message)
{
    public HttpStatusCode Status { get; } = status;
}

/// <summary>The few GitHub REST calls MCC needs, over plain HTTP.</summary>
internal sealed partial class GitHubClient(HttpClient http, PullRequestContext pr)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull, // e.g. no start_line on one-line comments
    };

    private const string WriteHint = "check the workflow's permissions: pull-requests: write, statuses: write";

    private const string ReadHint = "check the token's permissions: pull-requests: read, plus issues: read and checks: read for those inputs";

    private string RepoPath => $"repos/{Uri.EscapeDataString(pr.Owner)}/{Uri.EscapeDataString(pr.Repo)}";

    public Task<JsonElement> GetPullRequestAsync(CancellationToken ct) =>
        GetAsync($"{RepoPath}/pulls/{pr.Number}", ct);

    public Task<List<JsonElement>> ListReviewsAsync(CancellationToken ct) =>
        GetAllPagesAsync($"{RepoPath}/pulls/{pr.Number}/reviews?per_page=100", ct);

    public Task<JsonElement> GetIssueAsync(int number, CancellationToken ct) =>
        GetAsync($"{RepoPath}/issues/{number}", ct);

    /// <summary>The first 100 check runs on a commit (an object with <c>check_runs</c>).</summary>
    public Task<JsonElement> ListCheckRunsAsync(string sha, CancellationToken ct) =>
        GetAsync($"{RepoPath}/commits/{Uri.EscapeDataString(sha)}/check-runs?per_page=100", ct);

    public Task<List<JsonElement>> ListReviewCommentsAsync(CancellationToken ct) =>
        GetAllPagesAsync($"{RepoPath}/pulls/{pr.Number}/comments?per_page=100", ct);

    public Task<List<JsonElement>> ListIssueCommentsAsync(CancellationToken ct) =>
        GetAllPagesAsync($"{RepoPath}/issues/{pr.Number}/comments?per_page=100", ct);

    public Task<List<JsonElement>> ListReviewCommentsOfReviewAsync(long reviewId, CancellationToken ct) =>
        GetAllPagesAsync($"{RepoPath}/pulls/{pr.Number}/reviews/{reviewId}/comments?per_page=100", ct);

    /// <summary>Creates one review holding several inline comments. GitHub rejects the whole review if any line isn't in the diff.</summary>
    public Task<JsonElement> CreateReviewAsync(object review, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{RepoPath}/pulls/{pr.Number}/reviews", review, ct);

    public Task<JsonElement> CreateReviewCommentAsync(object comment, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{RepoPath}/pulls/{pr.Number}/comments", comment, ct);

    public Task<JsonElement> CreateIssueCommentAsync(string body, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{RepoPath}/issues/{pr.Number}/comments", new { body }, ct);

    public Task<JsonElement> UpdateIssueCommentAsync(long commentId, string body, CancellationToken ct) =>
        SendAsync(HttpMethod.Patch, $"{RepoPath}/issues/comments/{commentId}", new { body }, ct);

    public Task<JsonElement> CreateStatusAsync(string sha, object status, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, $"{RepoPath}/statuses/{Uri.EscapeDataString(sha)}", status, ct);

    private async Task<List<JsonElement>> GetAllPagesAsync(string path, CancellationToken ct)
    {
        var items = new List<JsonElement>();
        Uri? next = new(pr.ApiUrl, path);
        while (next is not null)
        {
            using var request = Request(HttpMethod.Get, next);
            using var response = await http.SendAsync(request, ct);
            await GitHubRest.EnsureSuccessAsync(response, ReadHint, ct);

            var page = await response.Content.ReadFromJsonAsync<List<JsonElement>>(ct) ?? [];
            items.AddRange(page);
            next = NextPage(response);
        }

        return items;
    }

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        using var request = Request(HttpMethod.Get, new Uri(pr.ApiUrl, path));
        using var response = await http.SendAsync(request, ct);
        await GitHubRest.EnsureSuccessAsync(response, ReadHint, ct);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object body, CancellationToken ct)
    {
        using var request = Request(method, new Uri(pr.ApiUrl, path));
        request.Content = JsonContent.Create(body, options: Json);
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private HttpRequestMessage Request(HttpMethod method, Uri uri) => GitHubRest.Request(method, uri, pr.Token);

    private static Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct) =>
        GitHubRest.EnsureSuccessAsync(response, WriteHint, ct);

    internal static Uri? NextPage(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Link", out var values)
        && NextLinkRegex().Match(string.Join(',', values)) is { Success: true } match
            ? new Uri(match.Groups["url"].Value)
            : null;

    [GeneratedRegex(@"<(?<url>[^>]+)>;\s*rel=""next""")]
    private static partial Regex NextLinkRegex();
}
