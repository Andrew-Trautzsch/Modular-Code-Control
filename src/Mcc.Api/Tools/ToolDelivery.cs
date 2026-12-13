using Mcc.Api.Settings;
using Mcc.Core.Tools;
using Mcc.GitHub;

namespace Mcc.Api.Tools;

/// <summary>A pull request MCC opened or updated to deliver a change (a promoted tool, a saved instance config).</summary>
public sealed record PullRequestLink(int Number, string Url, bool Reused);

/// <summary>
/// Gets a promoted tool version into the tools repository, so CI (which runs tools from the repository, not the
/// database) uses it too.
/// </summary>
public interface IToolDelivery
{
    /// <summary>Why delivery is off (missing token or repository), or null when it's configured.</summary>
    string? NotConfiguredReason { get; }

    /// <summary>Where promoted tools go, for display, e.g. <c>owner/repo@main:tools/</c>. Null when not configured.</summary>
    string? Target { get; }

    /// <summary>Opens (or updates) a pull request putting <paramref name="package"/> in the repository.</summary>
    /// <returns>The pull request, or null when the repository already has exactly this content.</returns>
    Task<PullRequestLink?> DeliverAsync(ToolPackage package, string? previouslyLive, CancellationToken ct);
}

/// <summary>
/// Delivers tools as pull requests to a GitHub repository, as the GitHub account signed in on the dashboard's Settings
/// page (or <c>GitHub:Token</c> from user-secrets, the older setup). Configuration:
/// <list type="bullet">
/// <item><c>Tools:Repository</c>: <c>owner/name</c> of the repository holding the tool folders.</item>
/// <item><c>Tools:BaseBranch</c> (default <c>main</c>), <c>Tools:Directory</c> (default <c>tools</c>),
/// <c>GitHub:ApiUrl</c> (default https://api.github.com/).</item>
/// </list>
/// </summary>
public sealed class GitHubToolDelivery : IToolDelivery
{
    private readonly HttpClient _http;
    private readonly IGitHubTokenSource _tokens;
    private readonly Uri _apiUrl;
    private readonly string? _repositoryProblem;
    private readonly GitHubRepository _repository;
    private readonly string _baseBranch;
    private readonly string _directory;

    public GitHubToolDelivery(IConfiguration configuration, HttpClient http, IGitHubTokenSource tokens)
    {
        _http = http;
        _tokens = tokens;
        _apiUrl = configuration["GitHub:ApiUrl"] is { Length: > 0 } url ? new Uri(url) : GitHubRepositoryWriter.PublicApi;
        _baseBranch = configuration["Tools:BaseBranch"] is { Length: > 0 } branch ? branch : "main";
        _directory = (configuration["Tools:Directory"] is { Length: > 0 } dir ? dir : "tools").Trim('/');

        var repository = configuration["Tools:Repository"];
        if (string.IsNullOrWhiteSpace(repository))
        {
            _repositoryProblem = "no tools repository (set Tools:Repository to owner/name)";
        }
        else if (!GitHubRepository.TryParse(repository, out _repository))
        {
            _repositoryProblem = $"Tools:Repository '{repository}' isn't owner/name";
        }

        _repository ??= new GitHubRepository("", "");
    }

    // Checked on every call: signing in or out on the Settings page changes it without a restart.
    public string? NotConfiguredReason => _repositoryProblem ?? (_tokens.Token is null ? _tokens.MissingReason : null);

    public string? Target => NotConfiguredReason is null ? $"{_repository}@{_baseBranch}:{_directory}/" : null;

    public async Task<PullRequestLink?> DeliverAsync(ToolPackage package, string? previouslyLive, CancellationToken ct)
    {
        if (NotConfiguredReason is { } reason)
        {
            throw new InvalidOperationException($"tool delivery isn't configured: {reason}");
        }

        var writer = new GitHubRepositoryWriter(_http, _apiUrl, _tokens.Token!);

        var folder = $"{_directory}/{package.Id}";
        var change = new ProposedChange(
            Branch: $"mcc/tools/{package.Id}-{package.Version}",
            CommitMessage: $"feat(tools): promote {package.Id} to {package.Version}",
            Title: $"Promote {package.Id} to {package.Version}",
            Body: Body(package, previouslyLive),
            Files: [.. package.Contents.Select(f => new RepositoryFile($"{folder}/{f.RelativePath}", f.Content))],
            ReplaceDirectory: folder,
            IsManaged: ToolContentHash.IsIncluded);

        var pr = await writer.ProposeAsync(_repository, _baseBranch, change, ct);
        return pr.IsNoChanges ? null : new PullRequestLink(pr.Number, pr.Url, pr.Reused);
    }

    private static string Body(ToolPackage package, string? previouslyLive) => $"""
        Promotes **{package.Id}** to **{package.Version}** (content hash `{package.ContentHash[..12]}`){(previouslyLive is null ? "" : $", replacing {previouslyLive}")}.

        The version is already live for runs that get tools from the MCC API. Merging this updates `{package.Id}`'s folder so CI runs it too.

        Opened by the MCC dashboard.
        """;
}
