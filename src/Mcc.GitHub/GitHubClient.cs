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

    private string RepoPath => $"repos/{Uri.EscapeDataString(pr.Owner)}/{Uri.EscapeDataString(pr.Repo)}";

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
            await EnsureSuccessAsync(response, ct);

            var page = await response.Content.ReadFromJsonAsync<List<JsonElement>>(ct) ?? [];
            items.AddRange(page);
            next = NextPage(response);
        }

        return items;
    }

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, object body, CancellationToken ct)
    {
        using var request = Request(method, new Uri(pr.ApiUrl, path));
        request.Content = JsonContent.Create(body, options: Json);
        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ct);
    }

    private HttpRequestMessage Request(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", pr.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("mcc", MccInfo.Version.Split('+')[0])); // GitHub requires a User-Agent
        return request;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        var message = TryGetMessage(body) ?? (body.Length > 300 ? body[..300] : body);
        var hint = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => " (check the token)",
            HttpStatusCode.Forbidden or HttpStatusCode.NotFound => " (check the workflow's permissions: pull-requests: write, statuses: write)",
            _ => "",
        };
        throw new GitHubApiException(response.StatusCode, $"GitHub answered {(int)response.StatusCode}: {message}{hint}");
    }

    private static string? TryGetMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var message))
            {
                var errors = doc.RootElement.TryGetProperty("errors", out var e) ? " " + e.GetRawText() : "";
                return message.GetString() + errors;
            }
        }
        catch (JsonException)
        {
            // Not JSON; use the raw body.
        }

        return null;
    }

    private static Uri? NextPage(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Link", out var values)
        && NextLinkRegex().Match(string.Join(',', values)) is { Success: true } match
            ? new Uri(match.Groups["url"].Value)
            : null;

    [GeneratedRegex(@"<(?<url>[^>]+)>;\s*rel=""next""")]
    private static partial Regex NextLinkRegex();
}
