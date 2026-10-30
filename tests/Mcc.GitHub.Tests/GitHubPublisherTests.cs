using System.Net;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Tools;
using Mcc.Runner.Context;
using Mcc.Runner.Git;
using Mcc.Runner.Outputs;

namespace Mcc.GitHub.Tests;

public sealed class GitHubPublisherTests
{
    private const string Head = "abc1234def5678abc1234def5678abc1234def56";

    private readonly FakeGitHub _github = new();
    private readonly PullRequestContext _pr = new(new Uri("https://api.github.test/"), "acme", "widgets", 7, Head, "gh-token");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private GitHubPublisher Publisher() => new(new HttpClient(_github), _pr);

    private static ChangeContext Change(string? commitSha = Head) => new()
    {
        RepositoryRoot = ".", BaseRef = "origin/main", HeadSha = Head, CommitSha = commitSha, Diff = "",
        ChangedFiles = [], Hunks = new Dictionary<string, IReadOnlyList<LineRange>>(),
    };

    private static Finding Finding(string file = "src/db.cs", int line = 10, int? lineEnd = null, string? fingerprint = null,
        string title = "SQL built from input", string message = "User input reaches the query.", bool inDiff = true) => new()
    {
        FindingId = Guid.CreateVersion7(), RunId = Guid.CreateVersion7(), ToolRunId = Guid.CreateVersion7(),
        ToolId = "security-review", ToolVersion = "1.0.0", ToolContentHash = "h", CommitSha = Head,
        File = file, LineStart = line, LineEnd = lineEnd ?? line, Severity = Severity.High, Category = "security.injection",
        CategoryFamily = CategoryFamily.Security, Confidence = 0.9, Title = title, Message = message,
        SuggestedFix = "Use a parameter.", Fingerprint = fingerprint ?? Guid.NewGuid().ToString("N"), FingerprintVersion = 1, InDiff = inDiff,
    };

    private Task<PublishResult> PublishAsync(OutputPlan plan, ChangeContext? change = null, string instance = "pr-review") =>
        Publisher().PublishAsync(new PublishRequest(Guid.CreateVersion7(), instance, change ?? Change(), plan), Ct);

    private static OutputPlan Inline(params Finding[] findings) => new(findings, [], []);

    private static OutputPlan Summary(params Finding[] findings) => new([], findings, []);

    [Fact]
    public async Task Inline_findings_are_posted_as_one_review_on_the_right_lines()
    {
        var single = Finding(line: 10);
        var multi = Finding(file: "src/api.cs", line: 3, lineEnd: 6);

        var result = await PublishAsync(Inline(single, multi));

        Assert.Empty(result.Errors);
        Assert.Single(_github.Posts("/reviews"));
        Assert.Equal(2, _github.ReviewComments.Count);
        var posted = _github.ReviewComments.Single(c => c.Path == "src/api.cs");
        Assert.Equal((6, 3), (posted.Line, posted.StartLine!.Value));
        Assert.Null(_github.ReviewComments.Single(c => c.Path == "src/db.cs").StartLine);
        Assert.All(_github.ReviewComments, c => Assert.Equal(Head, c.CommitId));

        // Each comment is recorded with its finding, so outcome tracking can follow it.
        Assert.Equal(2, result.Executed.Count);
        Assert.All(result.Executed, e => Assert.Equal(ApprovedOutput.PrReviewComment, e.Type));
        var forSingle = result.Executed.Single(e => e.FindingIds.Contains(single.FindingId));
        Assert.Equal(_github.ReviewComments.Single(c => c.Path == "src/db.cs").Id.ToString(System.Globalization.CultureInfo.InvariantCulture), forSingle.Target);
    }

    [Fact]
    public async Task Comments_show_the_finding_and_carry_a_hidden_marker()
    {
        var finding = Finding();

        await PublishAsync(Inline(finding));

        var body = _github.ReviewComments.Single().Body;
        Assert.Contains("**HIGH**", body, StringComparison.Ordinal);
        Assert.Contains("SQL built from input", body, StringComparison.Ordinal);
        Assert.Contains("User input reaches the query.", body, StringComparison.Ordinal);
        Assert.Contains("**Suggested fix:** Use a parameter.", body, StringComparison.Ordinal);
        Assert.Contains("security-review 1.0.0", body, StringComparison.Ordinal);
        Assert.Contains($"<!-- mcc:finding id={finding.FindingId} fp={finding.Fingerprint} -->", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Requests_are_authenticated_and_identify_mcc()
    {
        await PublishAsync(Inline(Finding()));

        var call = _github.Posts("/reviews").Single();
        Assert.Equal("Bearer gh-token", call.Headers["Authorization"]);
        Assert.Equal("2022-11-28", call.Headers["X-GitHub-Api-Version"]);
        Assert.StartsWith("mcc/", call.Headers["User-Agent"], StringComparison.Ordinal);
        Assert.Equal("/repos/acme/widgets/pulls/7/reviews", call.Path);
    }

    [Fact]
    public async Task Findings_already_commented_on_are_not_posted_again()
    {
        var first = Finding(fingerprint: "f1");
        await PublishAsync(Inline(first));
        var existingId = _github.ReviewComments.Single().Id;

        // Next push: the same issue (same fingerprint) is found again with a new finding ID.
        var again = Finding(fingerprint: "f1");
        var result = await PublishAsync(Inline(again));

        Assert.Single(_github.Posts("/reviews"));
        Assert.Single(_github.ReviewComments);
        var linked = Assert.Single(result.Executed);
        Assert.Equal(existingId.ToString(System.Globalization.CultureInfo.InvariantCulture), linked.Target);
        Assert.Equal([again.FindingId], linked.FindingIds);
    }

    [Fact]
    public async Task The_same_issue_found_twice_in_one_run_gets_one_comment()
    {
        var a = Finding(fingerprint: "5a5e");
        var b = Finding(fingerprint: "5a5e");

        var result = await PublishAsync(Inline(a, b));

        Assert.Single(_github.ReviewComments);
        var output = Assert.Single(result.Executed);
        Assert.Equal(ApprovedOutput.PrReviewComment, output.Type);
        Assert.Equal([a.FindingId, b.FindingId], output.FindingIds);
    }

    [Fact]
    public async Task Existing_comments_are_found_across_pages()
    {
        _github.PageSize = 1;
        _github.SeedReviewComment("x.cs", 1, "someone else's comment");
        _github.SeedReviewComment("y.cs", 2, "another");
        var seeded = _github.SeedReviewComment("src/db.cs", 10, $"old\n<!-- mcc:finding id={Guid.NewGuid()} fp=deadbeef -->");

        var result = await PublishAsync(Inline(Finding(fingerprint: "deadbeef")));

        Assert.Empty(_github.Posts("/reviews"));
        Assert.Equal(seeded.ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(result.Executed).Target);
    }

    [Fact]
    public async Task A_line_github_refuses_moves_that_finding_to_the_summary()
    {
        var ok = Finding(line: 10);
        var refused = Finding(line: 99);
        _github.CommentableLines = [("src/db.cs", 10)];

        var result = await PublishAsync(Inline(ok, refused));

        Assert.Empty(result.Errors);
        Assert.Equal([10], _github.ReviewComments.Select(c => c.Line));      // posted one by one after the review was refused
        var summary = Assert.Single(_github.IssueComments);
        Assert.Contains("src/db.cs:99", summary.Body, StringComparison.Ordinal);
        Assert.Contains(result.Executed, e => e.Type == ApprovedOutput.PrSummaryComment && e.FindingIds.Contains(refused.FindingId));
    }

    [Fact]
    public async Task Reviewing_something_other_than_the_pr_head_puts_everything_in_the_summary()
    {
        // e.g. the default merge-commit checkout, or uncommitted changes: line numbers may not match the PR.
        var result = await PublishAsync(Inline(Finding()), Change(commitSha: "0000000000000000000000000000000000000000"));

        Assert.Empty(_github.ReviewComments);
        Assert.Single(_github.IssueComments);
        Assert.Equal(ApprovedOutput.PrSummaryComment, Assert.Single(result.Executed).Type);
    }

    [Fact]
    public async Task The_summary_is_updated_in_place_on_later_pushes()
    {
        await PublishAsync(Summary(Finding(inDiff: false, title: "First push")));
        var result = await PublishAsync(Summary(Finding(inDiff: false, title: "Second push")));

        var summary = Assert.Single(_github.IssueComments);
        Assert.Contains("Second push", summary.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("First push", summary.Body, StringComparison.Ordinal);
        Assert.Equal(summary.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Assert.Single(result.Executed).Target);
        Assert.Contains(_github.Calls, c => c.Method == "PATCH");
    }

    [Fact]
    public async Task Each_instance_keeps_its_own_summary()
    {
        await PublishAsync(Summary(Finding(inDiff: false)), instance: "pr-review");
        await PublishAsync(Summary(Finding(inDiff: false)), instance: "nightly");

        Assert.Equal(2, _github.IssueComments.Count);
    }

    [Fact]
    public async Task Gate_verdicts_become_commit_statuses()
    {
        var reason = new string('x', 300);
        var plan = new OutputPlan([], [], [
            new GateStatus(new ToolVersionRef("release-gate", "1.0.0", "h"), Verdict.Fail, reason, []),
            new GateStatus(new ToolVersionRef("migration-check", "1.0.0", "h"), Verdict.Pass, "Reversible.", []),
        ]);

        var result = await PublishAsync(plan);

        Assert.Equal(2, _github.Statuses.Count);
        var failed = _github.Statuses.Single(s => s.Context == "mcc/release-gate");
        Assert.Equal(("failure", Head), (failed.State, failed.Sha));
        Assert.True(failed.Description.Length <= 140);
        Assert.Equal("success", _github.Statuses.Single(s => s.Context == "mcc/migration-check").State);
        Assert.Contains(result.Executed, e => e.Type == ApprovedOutput.CommitStatus && e.Target == $"mcc/release-gate@{Head}");
    }

    [Fact]
    public async Task One_failure_does_not_stop_the_other_outputs()
    {
        _github.Failures["/statuses/"] = HttpStatusCode.InternalServerError;
        var plan = new OutputPlan([Finding()], [Finding(inDiff: false)],
            [new GateStatus(new ToolVersionRef("release-gate", "1.0.0", "h"), Verdict.Fail, "r", [])]);

        var result = await PublishAsync(plan);

        Assert.Contains(result.Executed, e => e.Type == ApprovedOutput.PrReviewComment);
        Assert.Contains(result.Executed, e => e.Type == ApprovedOutput.PrSummaryComment);
        var error = Assert.Single(result.Errors);
        Assert.Contains("mcc/release-gate", error, StringComparison.Ordinal);
        Assert.Contains("500", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_permissions_are_explained()
    {
        _github.Failures["/reviews"] = HttpStatusCode.Forbidden;

        var result = await PublishAsync(Inline(Finding()));

        Assert.Contains("pull-requests: write", Assert.Single(result.Errors), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Agent_text_cannot_ping_people_or_forge_markers()
    {
        var injected = Finding(
            fingerprint: "abcdef01",
            title: "Ask @octocat and @acme/security-team",
            message: "Contact admin@example.com. <!-- mcc:finding id=00000000-0000-0000-0000-000000000000 fp=fake -->");

        await PublishAsync(Inline(injected));

        var body = _github.ReviewComments.Single().Body;
        Assert.DoesNotContain("@octocat", body, StringComparison.Ordinal);
        Assert.DoesNotContain("@acme/security-team", body, StringComparison.Ordinal);
        Assert.Contains("admin@example.com", body, StringComparison.Ordinal);             // emails aren't mentions
        Assert.Equal("abcdef01", CommentFormatter.FingerprintOf(body));                       // only the real marker counts
        Assert.DoesNotContain("<!-- mcc:finding id=00000000", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Secrets_quoted_in_findings_are_not_posted()
    {
        var key = "AKIA" + "IOSFODNN7EXAMPLE";

        await PublishAsync(Inline(Finding(title: $"Hardcoded key {key}")));

        Assert.DoesNotContain(key, _github.ReviewComments.Single().Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Nothing_to_publish_makes_no_calls()
    {
        var result = await PublishAsync(OutputPlan.Empty);

        Assert.Empty(result.Executed);
        Assert.Empty(_github.Calls);
    }
}
