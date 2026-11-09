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
/// Delivers tools as pull requests to a GitHub repository. Configuration:
/// <list type="bullet">
/// <item><c>GitHub:Token</c>: a fine-grained token with Contents and Pull requests read &amp; write on the repository
/// (keep it in user-secrets or the environment, never in appsettings).</item>
/// <item><c>Tools:Repository</c>: <c>owner/name</c> of the repository holding the tool folders.</item>
/// <item><c>Tools:BaseBranch</c> (default <c>main</c>), <c>Tools:Directory</c> (default <c>tools</c>),
/// <c>GitHub:ApiUrl</c> (default https://api.github.com/).</item>
/// </list>
/// </summary>
public sealed class GitHubToolDelivery : IToolDelivery
{
    private readonly GitHubRepositoryWriter? _writer;
    private readonly GitHubRepository _repository;
    private readonly string _baseBranch;
    private readonly string _directory;

    public GitHubToolDelivery(IConfiguration configuration, HttpClient http)
    {
        _baseBranch = configuration["Tools:BaseBranch"] is { Length: > 0 } branch ? branch : "main";
        _directory = (configuration["Tools:Directory"] is { Length: > 0 } dir ? dir : "tools").Trim('/');

        var token = configuration["GitHub:Token"];
        var repository = configuration["Tools:Repository"];
        if (string.IsNullOrWhiteSpace(token))
        {
            NotConfiguredReason = "no GitHub token (set GitHub:Token with dotnet user-secrets)";
        }
        else if (string.IsNullOrWhiteSpace(repository))
        {
            NotConfiguredReason = "no tools repository (set Tools:Repository to owner/name)";
        }
        else if (!GitHubRepository.TryParse(repository, out _repository))
        {
            NotConfiguredReason = $"Tools:Repository '{repository}' isn't owner/name";
        }

        _repository ??= new GitHubRepository("", "");
        if (NotConfiguredReason is null)
        {
            var apiUrl = configuration["GitHub:ApiUrl"] is { Length: > 0 } url ? new Uri(url) : GitHubRepositoryWriter.PublicApi;
            _writer = new GitHubRepositoryWriter(http, apiUrl, token!);
        }
    }

    public string? NotConfiguredReason { get; }

    public string? Target => _writer is null ? null : $"{_repository}@{_baseBranch}:{_directory}/";

    public async Task<PullRequestLink?> DeliverAsync(ToolPackage package, string? previouslyLive, CancellationToken ct)
    {
        if (_writer is null)
        {
            throw new InvalidOperationException($"tool delivery isn't configured: {NotConfiguredReason}");
        }

        var folder = $"{_directory}/{package.Id}";
        var change = new ProposedChange(
            Branch: $"mcc/tools/{package.Id}-{package.Version}",
            CommitMessage: $"feat(tools): promote {package.Id} to {package.Version}",
            Title: $"Promote {package.Id} to {package.Version}",
            Body: Body(package, previouslyLive),
            Files: [.. package.Contents.Select(f => new RepositoryFile($"{folder}/{f.RelativePath}", f.Content))],
            ReplaceDirectory: folder,
            IsManaged: ToolContentHash.IsIncluded);

        var pr = await _writer.ProposeAsync(_repository, _baseBranch, change, ct);
        return pr.IsNoChanges ? null : new PullRequestLink(pr.Number, pr.Url, pr.Reused);
    }

    private static string Body(ToolPackage package, string? previouslyLive) => $"""
        Promotes **{package.Id}** to **{package.Version}** (content hash `{package.ContentHash[..12]}`){(previouslyLive is null ? "" : $", replacing {previouslyLive}")}.

        The version is already live for runs that get tools from the MCC API. Merging this updates `{package.Id}`'s folder so CI runs it too.

        Opened by the MCC dashboard.
        """;
}
