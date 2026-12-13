using Mcc.Api.Data;
using Mcc.GitHub;

namespace Mcc.Api.Watches;

/// <summary>Something that happened to a pull request between two checks.</summary>
/// <param name="Event">Named like GitHub's pull request events, so the pipeline's <c>triggers.repo.pull_request</c> applies as written.</param>
public sealed record PullRequestEvent(OpenPullRequest PullRequest, string Event);

/// <summary>Works out what happened to a repository's pull requests by comparing two lists of the open ones.</summary>
public static class PullRequestEvents
{
    public const string Opened = "opened";
    public const string Synchronize = "synchronize";
    public const string Reopened = "reopened";
    public const string ReadyForReview = "ready_for_review";

    /// <summary>What a pipeline without <c>triggers.repo.pull_request</c> runs on when it watches a repository.</summary>
    public static readonly IReadOnlyList<string> DefaultTriggers = [Opened, Synchronize, Reopened, ReadyForReview];

    /// <param name="known">The pull requests seen before, by number, as they were at the last check.</param>
    /// <param name="open">The ones open now.</param>
    public static IReadOnlyList<PullRequestEvent> Detect(IReadOnlyDictionary<int, WatchedPullRequestRecord> known, IEnumerable<OpenPullRequest> open)
    {
        var events = new List<PullRequestEvent>();
        foreach (var pr in open.OrderBy(p => p.Number))
        {
            var happened = known.TryGetValue(pr.Number, out var before)
                ? !before.Open ? Reopened
                : before.Draft && !pr.Draft ? ReadyForReview
                : !string.Equals(before.HeadSha, pr.HeadSha, StringComparison.Ordinal) ? Synchronize
                : null
                : Opened;
            if (happened is not null)
            {
                events.Add(new PullRequestEvent(pr, happened));
            }
        }

        return events;
    }

    /// <summary>What a watch does about an event, given the pipeline's triggers.</summary>
    public static (WatchEventOutcome Outcome, string? Detail) Decide(PullRequestEvent happened, IReadOnlyCollection<string> triggers) =>
        happened.PullRequest.Draft
            ? (WatchEventOutcome.Draft, "it's a draft; it runs when it's marked ready for review")
            : triggers.Contains(happened.Event)
                ? (WatchEventOutcome.Detected, null)
                : (WatchEventOutcome.NotTriggered, $"the pipeline's triggers.repo.pull_request doesn't include {happened.Event}");
}
