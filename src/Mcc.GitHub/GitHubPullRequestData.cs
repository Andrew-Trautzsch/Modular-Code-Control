using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mcc.Runner.Inputs;

namespace Mcc.GitHub;

/// <summary>
/// A pull request's GitHub data, for tools that declare <c>github:</c> inputs (ADR-0008), written as plain text for an
/// agent. MCC fetches it with its own token; the agent only ever sees the text.
/// <list type="bullet">
/// <item><c>pr</c>: title, state, branches, labels, and description.</item>
/// <item><c>comments</c>: the conversation, and inline review comments with their file and line.</item>
/// <item><c>reviews</c>: each review's state and text.</item>
/// <item><c>issues</c>: issues the title or description mentions (<c>#123</c>), up to <see cref="MaxIssues"/>.</item>
/// <item><c>checks</c>: check runs on the pull request's head commit.</item>
/// </list>
/// Long texts are cut to <see cref="MaxBodyChars"/> each and <see cref="MaxChars"/> in all.
/// </summary>
public sealed partial class GitHubPullRequestData(HttpClient http, PullRequestContext pr) : IGitHubDataSource
{
    public const int MaxBodyChars = 4_000;
    public const int MaxChars = 60_000;
    public const int MaxIssues = 10;

    private JsonElement? _pull;

    public string PullRequest => pr.ToString();

    public async Task<string> FetchAsync(string kind, CancellationToken cancellationToken = default)
    {
        var github = new GitHubClient(http, pr);
        var text = kind switch
        {
            "pr" => Describe(await PullAsync(github, cancellationToken)),
            "comments" => Comments(await github.ListIssueCommentsAsync(cancellationToken), await github.ListReviewCommentsAsync(cancellationToken)),
            "reviews" => Reviews(await github.ListReviewsAsync(cancellationToken)),
            "issues" => await IssuesAsync(github, cancellationToken),
            "checks" => await ChecksAsync(github, cancellationToken),
            _ => throw new ArgumentException($"unknown GitHub data '{kind}'", nameof(kind)),
        };

        return Cut(text, MaxChars);
    }

    private async Task<JsonElement> PullAsync(GitHubClient github, CancellationToken ct) =>
        _pull ??= await github.GetPullRequestAsync(ct);

    /// <summary>The branch the pull request goes into, and its head commit: what a checkout of it needs.</summary>
    public async Task<(string BaseRef, string HeadSha)> BaseAndHeadAsync(CancellationToken cancellationToken = default)
    {
        var pull = await PullAsync(new GitHubClient(http, pr), cancellationToken);
        return (Ref(pull, "base"), pull.TryGetProperty("head", out var head) ? Text(head, "sha") : "");
    }

    private static string Describe(JsonElement pull)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"#{Number(pull)} {Text(pull, "title")}");
        var draft = pull.TryGetProperty("draft", out var d) && d.ValueKind == JsonValueKind.True ? " (draft)" : "";
        sb.AppendLine($"State: {Text(pull, "state")}{draft} · author: @{Login(pull)} · base: {Ref(pull, "base")} <- head: {Ref(pull, "head")}");
        if (pull.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Array && labels.GetArrayLength() > 0)
        {
            sb.AppendLine($"Labels: {string.Join(", ", labels.EnumerateArray().Select(l => Text(l, "name")))}");
        }

        if (Text(pull, "html_url") is { Length: > 0 } url)
        {
            sb.AppendLine($"URL: {url}");
        }

        sb.AppendLine();
        sb.AppendLine(Body(pull) is { Length: > 0 } body ? body : "(no description)");
        return sb.ToString();
    }

    private static string Comments(List<JsonElement> conversation, List<JsonElement> inline)
    {
        if (conversation.Count == 0 && inline.Count == 0)
        {
            return "No comments.";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Conversation comments ({conversation.Count}):");
        foreach (var comment in conversation)
        {
            sb.AppendLine();
            sb.AppendLine($"--- @{Login(comment)}{When(comment, "created_at")}");
            sb.AppendLine(Body(comment));
        }

        sb.AppendLine();
        sb.AppendLine($"Inline review comments ({inline.Count}):");
        foreach (var comment in inline)
        {
            var line = comment.TryGetProperty("line", out var l) && l.ValueKind == JsonValueKind.Number ? $" line {l.GetInt32()}" : "";
            sb.AppendLine();
            sb.AppendLine($"--- @{Login(comment)} on {Text(comment, "path")}{line}{When(comment, "created_at")}");
            sb.AppendLine(Body(comment));
        }

        return sb.ToString();
    }

    private static string Reviews(List<JsonElement> reviews)
    {
        if (reviews.Count == 0)
        {
            return "No reviews.";
        }

        var sb = new StringBuilder();
        foreach (var review in reviews)
        {
            sb.AppendLine($"--- @{Login(review)}: {Text(review, "state")}{When(review, "submitted_at")}");
            if (Body(review) is { Length: > 0 } body)
            {
                sb.AppendLine(body);
            }

            sb.AppendLine();
        }

        return sb.ToString();
    }

    private async Task<string> IssuesAsync(GitHubClient github, CancellationToken ct)
    {
        var pull = await PullAsync(github, ct);
        var mentioned = IssueReferences($"{Text(pull, "title")}\n{Body(pull)}")
            .Where(n => n != pr.Number)
            .Take(MaxIssues)
            .ToList();
        if (mentioned.Count == 0)
        {
            return "The pull request's title and description don't mention any issues (#123).";
        }

        var sb = new StringBuilder();
        foreach (var number in mentioned)
        {
            JsonElement issue;
            try
            {
                issue = await github.GetIssueAsync(number, ct);
            }
            catch (GitHubApiException ex) when (ex.Status == System.Net.HttpStatusCode.NotFound)
            {
                sb.AppendLine($"--- #{number}: not found in {pr.Owner}/{pr.Repo}");
                sb.AppendLine();
                continue;
            }

            var kind = issue.TryGetProperty("pull_request", out _) ? "pull request" : "issue";
            sb.AppendLine($"--- #{number} ({kind}, {Text(issue, "state")}, by @{Login(issue)}): {Text(issue, "title")}");
            sb.AppendLine(Body(issue) is { Length: > 0 } body ? body : "(no description)");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    private async Task<string> ChecksAsync(GitHubClient github, CancellationToken ct)
    {
        var pull = await PullAsync(github, ct);
        var sha = pull.TryGetProperty("head", out var head) ? Text(head, "sha") : "";
        var result = await github.ListCheckRunsAsync(sha, ct);
        var runs = result.TryGetProperty("check_runs", out var r) && r.ValueKind == JsonValueKind.Array ? r.EnumerateArray().ToList() : [];
        if (runs.Count == 0)
        {
            return $"No checks have run on the head commit {sha[..Math.Min(7, sha.Length)]}.";
        }

        var sb = new StringBuilder();
        sb.AppendLine($"Checks on the head commit {sha[..Math.Min(7, sha.Length)]} ({runs.Count}):");
        foreach (var run in runs)
        {
            var conclusion = Text(run, "conclusion") is { Length: > 0 } c ? $", {c}" : "";
            sb.AppendLine();
            sb.AppendLine($"--- {Text(run, "name")}: {Text(run, "status")}{conclusion}");
            if (run.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Object)
            {
                if (Text(output, "title") is { Length: > 0 } title)
                {
                    sb.AppendLine(title);
                }

                if (Text(output, "summary") is { Length: > 0 } summary)
                {
                    sb.AppendLine(Cut(summary, MaxBodyChars));
                }
            }
        }

        return sb.ToString();
    }

    /// <summary>Issue numbers written as <c>#123</c> (not <c>owner/repo#123</c>, which is another repository), in order.</summary>
    internal static IEnumerable<int> IssueReferences(string text) =>
        IssueReferenceRegex().Matches(text)
            .Select(m => int.TryParse(m.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0)
            .Where(n => n > 0)
            .Distinct();

    private static string Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!
            : "";

    private static string Body(JsonElement element) => Cut(Text(element, "body").Trim(), MaxBodyChars);

    private static string Login(JsonElement element) =>
        element.TryGetProperty("user", out var user) && Text(user, "login") is { Length: > 0 } login ? login : "unknown";

    private static string Ref(JsonElement pull, string side) =>
        pull.TryGetProperty(side, out var branch) ? Text(branch, "ref") : "";

    private static string Number(JsonElement pull) =>
        pull.TryGetProperty("number", out var n) && n.ValueKind == JsonValueKind.Number ? n.GetInt32().ToString(CultureInfo.InvariantCulture) : "?";

    private static string When(JsonElement element, string property) =>
        Text(element, property) is { Length: > 0 } at ? $", {at}" : "";

    private static string Cut(string text, int max) =>
        text.Length <= max ? text : text[..max] + $"\n[cut off by MCC after {max:N0} characters]";

    [GeneratedRegex(@"(?<![\w/#&])#(?<n>\d{1,7})\b")]
    private static partial Regex IssueReferenceRegex();
}
