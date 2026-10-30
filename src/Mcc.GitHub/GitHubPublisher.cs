using System.Net;
using System.Text.Json;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Runner.Outputs;

namespace Mcc.GitHub;

/// <summary>
/// Publishes a run's approved outputs to a GitHub pull request:
/// <list type="bullet">
/// <item><b>Inline comments</b> for findings inside the diff, posted together as one review. A finding whose
/// fingerprint MCC already commented on in this PR isn't posted again; the existing comment is linked to it instead,
/// so pushing more commits doesn't repeat comments. If GitHub refuses a line, that finding moves to the summary.</item>
/// <item><b>One summary comment</b> for findings outside the diff, updated in place on later pushes.</item>
/// <item><b>Commit statuses</b> (<c>mcc/&lt;tool-id&gt;</c>) for gate verdicts.</item>
/// </list>
/// Inline comments need the reviewed code to be exactly the PR's head commit; otherwise line numbers might not
/// match, so those findings go to the summary.
/// </summary>
public sealed class GitHubPublisher(HttpClient http, PullRequestContext pr) : IOutputPublisher
{
    private const int MaxStatusDescription = 140;

    public async Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken = default)
    {
        var github = new GitHubClient(http, pr);
        var executed = new List<ExecutedOutput>();
        var errors = new List<string>();
        var summary = new List<Finding>(request.Plan.SummaryFindings);

        if (request.Plan.InlineComments.Count > 0)
        {
            if (request.Change.CommitSha == pr.HeadSha)
            {
                summary.AddRange(await PublishInlineAsync(github, request.Plan.InlineComments, executed, errors, cancellationToken));
            }
            else
            {
                // Reviewing a merge commit or uncommitted changes: lines may not match the PR's head, so don't anchor.
                summary.AddRange(request.Plan.InlineComments);
            }
        }

        if (summary.Count > 0)
        {
            await PublishSummaryAsync(github, request.InstanceName, summary, executed, errors, cancellationToken);
        }

        foreach (var status in request.Plan.Statuses)
        {
            await PublishStatusAsync(github, status, executed, errors, cancellationToken);
        }

        return new PublishResult(executed, errors);
    }

    /// <returns>Findings that couldn't be attached to a line, for the summary.</returns>
    private async Task<List<Finding>> PublishInlineAsync(
        GitHubClient github, IReadOnlyList<Finding> findings, List<ExecutedOutput> executed, List<string> errors, CancellationToken ct)
    {
        var unplaced = new List<Finding>();

        // Same issue found twice in this run (e.g. by two tools): one comment, linked to both findings.
        var groups = findings.GroupBy(f => f.Fingerprint).Select(g => g.ToList()).ToList();

        Dictionary<string, long> existing;
        try
        {
            existing = FingerprintToComment(await github.ListReviewCommentsAsync(ct));
        }
        catch (GitHubApiException ex)
        {
            errors.Add($"inline comments: couldn't read existing comments: {ex.Message}");
            return [];
        }

        var toPost = new List<List<Finding>>();
        foreach (var group in groups)
        {
            if (existing.TryGetValue(group[0].Fingerprint, out var commentId))
            {
                executed.Add(new ExecutedOutput(ApprovedOutput.PrReviewComment, commentId.ToString(System.Globalization.CultureInfo.InvariantCulture), Ids(group)));
            }
            else
            {
                toPost.Add(group);
            }
        }

        if (toPost.Count == 0)
        {
            return unplaced;
        }

        try
        {
            var review = await github.CreateReviewAsync(new
            {
                commit_id = pr.HeadSha,
                @event = "COMMENT",
                body = CommentFormatter.ReviewBody(toPost.Count),
                comments = toPost.Select(g => CommentPayload(g[0], includeCommit: false)).ToList(),
            }, ct);

            var posted = FingerprintToComment(await github.ListReviewCommentsOfReviewAsync(review.GetProperty("id").GetInt64(), ct));
            foreach (var group in toPost)
            {
                if (posted.TryGetValue(group[0].Fingerprint, out var commentId))
                {
                    executed.Add(new ExecutedOutput(ApprovedOutput.PrReviewComment, commentId.ToString(System.Globalization.CultureInfo.InvariantCulture), Ids(group)));
                }
                else
                {
                    unplaced.AddRange(group);
                }
            }
        }
        catch (GitHubApiException ex) when (ex.Status == HttpStatusCode.UnprocessableEntity)
        {
            // GitHub refuses the whole review if any one line isn't part of the diff. Post one at a time instead.
            foreach (var group in toPost)
            {
                try
                {
                    var comment = await github.CreateReviewCommentAsync(CommentPayload(group[0], includeCommit: true), ct);
                    executed.Add(new ExecutedOutput(ApprovedOutput.PrReviewComment, comment.GetProperty("id").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture), Ids(group)));
                }
                catch (GitHubApiException single) when (single.Status == HttpStatusCode.UnprocessableEntity)
                {
                    unplaced.AddRange(group);
                }
                catch (GitHubApiException single)
                {
                    errors.Add($"inline comment on {group[0].File}:{group[0].LineStart}: {single.Message}");
                }
            }
        }
        catch (GitHubApiException ex)
        {
            errors.Add($"inline comments: {ex.Message}");
        }

        return unplaced;
    }

    private async Task PublishSummaryAsync(
        GitHubClient github, string instance, List<Finding> findings, List<ExecutedOutput> executed, List<string> errors, CancellationToken ct)
    {
        var unique = findings.GroupBy(f => f.Fingerprint).Select(g => g.First()).ToList();
        try
        {
            var body = CommentFormatter.Summary(instance, unique, pr.HeadSha);
            var previous = (await github.ListIssueCommentsAsync(ct))
                .FirstOrDefault(c => CommentFormatter.IsSummaryOf(BodyOf(c), instance));

            // One summary per instance per PR, kept current rather than repeated on every push.
            var comment = previous.ValueKind == JsonValueKind.Object
                ? await github.UpdateIssueCommentAsync(previous.GetProperty("id").GetInt64(), body, ct)
                : await github.CreateIssueCommentAsync(body, ct);

            executed.Add(new ExecutedOutput(ApprovedOutput.PrSummaryComment, comment.GetProperty("id").GetInt64().ToString(System.Globalization.CultureInfo.InvariantCulture), Ids(findings)));
        }
        catch (GitHubApiException ex)
        {
            errors.Add($"summary comment: {ex.Message}");
        }
    }

    private async Task PublishStatusAsync(GitHubClient github, GateStatus status, List<ExecutedOutput> executed, List<string> errors, CancellationToken ct)
    {
        var context = $"mcc/{status.Tool.ToolId}";
        try
        {
            var reason = string.IsNullOrWhiteSpace(status.Reason) ? $"{status.Tool.ToolId} {status.Verdict.ToString().ToLowerInvariant()}" : status.Reason;
            await github.CreateStatusAsync(pr.HeadSha, new
            {
                state = status.Verdict == Verdict.Pass ? "success" : "failure",
                context,
                description = reason.Length <= MaxStatusDescription ? reason : reason[..(MaxStatusDescription - 1)] + "…",
            }, ct);
            executed.Add(new ExecutedOutput(ApprovedOutput.CommitStatus, $"{context}@{pr.HeadSha}", status.FindingIds));
        }
        catch (GitHubApiException ex)
        {
            errors.Add($"commit status {context}: {ex.Message}");
        }
    }

    /// <summary>The request body for one inline comment. Multi-line findings span start_line..line on the new side.</summary>
    private object CommentPayload(Finding f, bool includeCommit) => new
    {
        commit_id = includeCommit ? pr.HeadSha : null,
        path = f.File,
        body = CommentFormatter.Inline(f, f.SuggestedFix),
        side = "RIGHT",
        line = f.LineEnd,
        start_line = f.LineEnd > f.LineStart ? f.LineStart : (int?)null,
        start_side = f.LineEnd > f.LineStart ? "RIGHT" : null,
    };

    private static Dictionary<string, long> FingerprintToComment(IEnumerable<JsonElement> comments)
    {
        var map = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var comment in comments)
        {
            if (CommentFormatter.FingerprintOf(BodyOf(comment)) is { } fingerprint)
            {
                map.TryAdd(fingerprint, comment.GetProperty("id").GetInt64());
            }
        }

        return map;
    }

    private static string? BodyOf(JsonElement comment) =>
        comment.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() : null;

    private static List<Guid> Ids(IEnumerable<Finding> findings) => [.. findings.Select(f => f.FindingId)];
}
