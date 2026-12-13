namespace Mcc.Runner.Inputs;

/// <summary>
/// GitHub data about the pull request a run is for, fetched by MCC with its own credentials and handed to tools that
/// declare a <c>github:</c> input (ADR-0008). Agents never hold a GitHub token.
/// </summary>
public interface IGitHubDataSource
{
    /// <summary>The pull request, e.g. <c>acme/widgets#12</c>.</summary>
    string PullRequest { get; }

    /// <summary>
    /// The data as text for an agent. <paramref name="kind"/> is one of <c>ToolInputs.GitHubData</c>: <c>pr</c>,
    /// <c>comments</c>, <c>reviews</c>, <c>issues</c>, <c>checks</c>. Throws if GitHub can't be reached or refuses.
    /// </summary>
    Task<string> FetchAsync(string kind, CancellationToken cancellationToken = default);
}
