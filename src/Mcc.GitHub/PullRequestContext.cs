using System.Text.Json;

namespace Mcc.GitHub;

/// <summary>The pull request a run publishes to.</summary>
/// <param name="ApiUrl">GitHub's REST API, e.g. <c>https://api.github.com</c> (differs on GitHub Enterprise Server).</param>
/// <param name="HeadSha">The PR's head commit: inline comments and commit statuses attach to it.</param>
/// <param name="Action">What happened to the PR, e.g. <c>opened</c> or <c>synchronize</c> (a new push).</param>
/// <param name="Actor">Who triggered the run (<c>GITHUB_ACTOR</c>).</param>
public sealed record PullRequestContext(
    Uri ApiUrl, string Owner, string Repo, int Number, string HeadSha, string Token, string? Action = null, string? Actor = null)
{
    /// <summary>The run's trigger as recorded in telemetry, e.g. <c>pull_request.opened</c>.</summary>
    public string Trigger => Action is null ? "pull_request" : $"pull_request.{Action}";

    public static readonly Uri DefaultApiUrl = new("https://api.github.com/");

    /// <summary>
    /// Reads the pull request from the environment GitHub Actions provides: <c>GITHUB_REPOSITORY</c>,
    /// <c>GITHUB_EVENT_PATH</c> (the event payload with the PR number and head commit), <c>GITHUB_API_URL</c>, and the
    /// token from <c>GITHUB_TOKEN</c>.
    /// </summary>
    /// <param name="environment">Lookup for environment variables (a parameter so tests don't touch the real environment).</param>
    /// <returns>The context, or null with the reason (e.g. the workflow wasn't triggered by a pull request).</returns>
    public static PullRequestContext? FromEnvironment(Func<string, string?> environment, out string? error)
    {
        error = null;
        var repository = environment("GITHUB_REPOSITORY");
        var eventPath = environment("GITHUB_EVENT_PATH");
        var token = environment("GITHUB_TOKEN");

        if (string.IsNullOrWhiteSpace(repository) || !repository.Contains('/'))
        {
            error = "GITHUB_REPOSITORY is not set (expected owner/name); is this running in GitHub Actions?";
            return null;
        }

        if (string.IsNullOrWhiteSpace(token))
        {
            error = "GITHUB_TOKEN is not set; pass it to the step with `env: GITHUB_TOKEN: ${{ github.token }}`";
            return null;
        }

        if (string.IsNullOrWhiteSpace(eventPath) || !File.Exists(eventPath))
        {
            error = "GITHUB_EVENT_PATH is not set or missing; is this running in GitHub Actions?";
            return null;
        }

        using var payload = JsonDocument.Parse(File.ReadAllText(eventPath));
        if (!payload.RootElement.TryGetProperty("pull_request", out var pr) || pr.ValueKind != JsonValueKind.Object)
        {
            error = "the workflow wasn't triggered by a pull request, so there is nothing to comment on";
            return null;
        }

        var apiUrl = environment("GITHUB_API_URL") is { Length: > 0 } custom ? new Uri(custom.TrimEnd('/') + "/") : DefaultApiUrl;
        var parts = repository.Split('/', 2);
        return new PullRequestContext(
            apiUrl,
            parts[0],
            parts[1],
            pr.GetProperty("number").GetInt32(),
            pr.GetProperty("head").GetProperty("sha").GetString()!,
            token,
            payload.RootElement.TryGetProperty("action", out var action) ? action.GetString() : null,
            environment("GITHUB_ACTOR"));
    }

    public override string ToString() => $"{Owner}/{Repo}#{Number}";
}
