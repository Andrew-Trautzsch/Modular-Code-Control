using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Mcc.GitHub.Tests;

/// <summary>
/// An in-memory stand-in for the parts of GitHub's REST API that MCC uses. Like GitHub, it refuses inline comments on
/// lines that aren't in the PR's diff (a whole review fails if any comment does), and it pages long lists.
/// </summary>
internal sealed partial class FakeGitHub : HttpMessageHandler
{
    private long _nextId = 1000;

    public sealed record ReviewComment(long Id, long? ReviewId, string Path, int Line, int? StartLine, string Body, string? CommitId);

    public sealed record IssueComment(long Id, string Body);

    public sealed record Status(string Sha, string State, string Context, string Description);

    public sealed record Call(string Method, string Path, string? Body, IReadOnlyDictionary<string, string> Headers);

    public List<ReviewComment> ReviewComments { get; } = [];

    public List<IssueComment> IssueComments { get; } = [];

    public List<Status> Statuses { get; } = [];

    public List<Call> Calls { get; } = [];

    /// <summary>What <c>GET /pulls/{n}</c> returns (any pull request number). Null answers 404.</summary>
    public object? PullRequest { get; set; }

    public List<object> Reviews { get; } = [];

    /// <summary>Issues by number, for <c>GET /issues/{n}</c>.</summary>
    public Dictionary<int, object> Issues { get; } = [];

    /// <summary>Check runs on any commit, for <c>GET /commits/{sha}/check-runs</c>.</summary>
    public List<object> CheckRuns { get; } = [];

    /// <summary>(path, line) pairs GitHub would accept comments on. Null accepts every line.</summary>
    public HashSet<(string Path, int Line)>? CommentableLines { get; set; }

    /// <summary>Make requests whose path contains a key fail with that status.</summary>
    public Dictionary<string, HttpStatusCode> Failures { get; } = [];

    /// <summary>Items per page for list endpoints (GitHub's max is 100; tests use small pages to exercise paging).</summary>
    public int PageSize { get; set; } = 100;

    public IEnumerable<Call> Posts(string pathPart) => Calls.Where(c => c.Method == "POST" && c.Path.Contains(pathPart, StringComparison.Ordinal));

    /// <summary>Adds a comment as if it had been posted earlier (e.g. by a previous MCC run).</summary>
    public long SeedReviewComment(string path, int line, string body)
    {
        var id = ++_nextId;
        ReviewComments.Add(new ReviewComment(id, null, path, line, null, body, null));
        return id;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        Calls.Add(new Call(request.Method.Method, path, body, request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value))));

        foreach (var (part, failure) in Failures)
        {
            if (path.Contains(part, StringComparison.Ordinal))
            {
                return Json(failure, new { message = $"simulated {(int)failure}" });
            }
        }

        var json = body is null ? default : JsonDocument.Parse(body).RootElement;
        var page = int.TryParse(Query(request.RequestUri, "page"), out var p) ? p : 1;

        if (request.Method == HttpMethod.Get && ReviewCommentsOfReviewRoute().Match(path) is { Success: true } ofReview)
        {
            var reviewId = long.Parse(ofReview.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            return Page(request.RequestUri, page, ReviewComments.Where(c => c.ReviewId == reviewId).Select(ToJson));
        }

        if (request.Method == HttpMethod.Get && path.EndsWith("/comments", StringComparison.Ordinal) && path.Contains("/pulls/", StringComparison.Ordinal))
        {
            return Page(request.RequestUri, page, ReviewComments.Select(ToJson));
        }

        if (request.Method == HttpMethod.Get && path.EndsWith("/comments", StringComparison.Ordinal) && path.Contains("/issues/", StringComparison.Ordinal))
        {
            return Page(request.RequestUri, page, IssueComments.Select(c => (object)new { id = c.Id, body = c.Body, user = new { login = "github-actions[bot]" } }));
        }

        if (request.Method == HttpMethod.Post && path.EndsWith("/reviews", StringComparison.Ordinal))
        {
            var comments = json.GetProperty("comments").EnumerateArray().ToList();
            if (comments.Any(c => !Commentable(c)))
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { message = "Unprocessable Entity", errors = new[] { "Line could not be resolved" } });
            }

            var reviewId = ++_nextId;
            foreach (var c in comments)
            {
                ReviewComments.Add(Comment(c, reviewId, json.GetProperty("commit_id").GetString()));
            }

            return Json(HttpStatusCode.OK, new { id = reviewId });
        }

        if (request.Method == HttpMethod.Post && path.EndsWith("/comments", StringComparison.Ordinal) && path.Contains("/pulls/", StringComparison.Ordinal))
        {
            if (!Commentable(json))
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { message = "Unprocessable Entity", errors = new[] { "line must be part of the diff" } });
            }

            var comment = Comment(json, null, json.GetProperty("commit_id").GetString());
            ReviewComments.Add(comment);
            return Json(HttpStatusCode.Created, ToJson(comment));
        }

        if (request.Method == HttpMethod.Post && path.EndsWith("/comments", StringComparison.Ordinal) && path.Contains("/issues/", StringComparison.Ordinal))
        {
            var comment = new IssueComment(++_nextId, json.GetProperty("body").GetString()!);
            IssueComments.Add(comment);
            return Json(HttpStatusCode.Created, new { id = comment.Id, body = comment.Body });
        }

        if (request.Method == HttpMethod.Patch && IssueCommentRoute().Match(path) is { Success: true } edit)
        {
            var id = long.Parse(edit.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var index = IssueComments.FindIndex(c => c.Id == id);
            IssueComments[index] = new IssueComment(id, json.GetProperty("body").GetString()!);
            return Json(HttpStatusCode.OK, new { id, body = IssueComments[index].Body });
        }

        if (request.Method == HttpMethod.Post && StatusRoute().Match(path) is { Success: true } status)
        {
            Statuses.Add(new Status(status.Groups[1].Value, json.GetProperty("state").GetString()!, json.GetProperty("context").GetString()!,
                json.GetProperty("description").GetString()!));
            return Json(HttpStatusCode.Created, new { id = ++_nextId });
        }

        if (request.Method == HttpMethod.Get && PullRoute().IsMatch(path))
        {
            return PullRequest is null ? Json(HttpStatusCode.NotFound, new { message = "Not Found" }) : Json(HttpStatusCode.OK, PullRequest);
        }

        if (request.Method == HttpMethod.Get && path.EndsWith("/reviews", StringComparison.Ordinal))
        {
            return Page(request.RequestUri, page, Reviews);
        }

        if (request.Method == HttpMethod.Get && IssueRoute().Match(path) is { Success: true } issue)
        {
            return Issues.TryGetValue(int.Parse(issue.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture), out var found)
                ? Json(HttpStatusCode.OK, found)
                : Json(HttpStatusCode.NotFound, new { message = "Not Found" });
        }

        if (request.Method == HttpMethod.Get && path.EndsWith("/check-runs", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, new { total_count = CheckRuns.Count, check_runs = CheckRuns });
        }

        return Json(HttpStatusCode.NotFound, new { message = $"fake GitHub has no route for {request.Method} {path}" });
    }

    private bool Commentable(JsonElement comment) =>
        CommentableLines is null || CommentableLines.Contains((comment.GetProperty("path").GetString()!, comment.GetProperty("line").GetInt32()));

    private ReviewComment Comment(JsonElement c, long? reviewId, string? commitId) => new(
        ++_nextId, reviewId, c.GetProperty("path").GetString()!, c.GetProperty("line").GetInt32(),
        c.TryGetProperty("start_line", out var start) ? start.GetInt32() : null, c.GetProperty("body").GetString()!, commitId);

    private static object ToJson(ReviewComment c) => new { id = c.Id, body = c.Body, path = c.Path, line = c.Line };

    private HttpResponseMessage Page(Uri uri, int page, IEnumerable<object> all)
    {
        var items = all.ToList();
        var response = Json(HttpStatusCode.OK, items.Skip((page - 1) * PageSize).Take(PageSize).ToList());
        if (page * PageSize < items.Count)
        {
            var next = new UriBuilder(uri) { Query = $"per_page=100&page={page + 1}" }.Uri;
            response.Headers.Add("Link", $"<{next}>; rel=\"next\", <{uri}>; rel=\"first\"");
        }

        return response;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static string? Query(Uri uri, string key) =>
        uri.Query.TrimStart('?').Split('&').Select(p => p.Split('=', 2)).FirstOrDefault(p => p[0] == key) is { Length: 2 } kv ? kv[1] : null;

    [GeneratedRegex(@"/pulls/\d+/reviews/(\d+)/comments$")]
    private static partial Regex ReviewCommentsOfReviewRoute();

    [GeneratedRegex(@"/issues/comments/(\d+)$")]
    private static partial Regex IssueCommentRoute();

    [GeneratedRegex(@"/statuses/([0-9a-f]+)$")]
    private static partial Regex StatusRoute();

    [GeneratedRegex(@"/pulls/\d+$")]
    private static partial Regex PullRoute();

    [GeneratedRegex(@"/issues/(\d+)$")]
    private static partial Regex IssueRoute();
}
