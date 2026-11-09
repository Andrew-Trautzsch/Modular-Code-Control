using Mcc.Api.Tools;
using Mcc.GitHub;

namespace Mcc.Api.Instances;

/// <summary>
/// Gets a saved instance config into its repository as <c>.mcc/instances/&lt;name&gt;.yaml</c>, so runs there (CI
/// included) use it.
/// </summary>
public interface IInstanceDelivery
{
    /// <summary>Why delivery is off (no GitHub token), or null when it's configured.</summary>
    string? NotConfiguredReason { get; }

    /// <summary>Opens (or updates) the instance's pull request. Null when the repository already has this config.</summary>
    Task<PullRequestLink?> DeliverAsync(GitHubRepository repo, string name, string yaml, int version, string? message, CancellationToken ct);
}

/// <summary>
/// Delivers instance configs as pull requests against each repository's default branch: one branch and PR per
/// instance (<c>mcc/instances/&lt;name&gt;</c>), updated by later saves until it's merged. Uses <c>GitHub:Token</c>,
/// which must be allowed to write to the instance's repository.
/// </summary>
public sealed class GitHubInstanceDelivery : IInstanceDelivery
{
    public const string ConfigDirectory = ".mcc/instances";

    private readonly GitHubRepositoryWriter? _writer;

    public GitHubInstanceDelivery(IConfiguration configuration, HttpClient http)
    {
        var token = configuration["GitHub:Token"];
        if (string.IsNullOrWhiteSpace(token))
        {
            NotConfiguredReason = "no GitHub token (set GitHub:Token with dotnet user-secrets)";
            return;
        }

        var apiUrl = configuration["GitHub:ApiUrl"] is { Length: > 0 } url ? new Uri(url) : GitHubRepositoryWriter.PublicApi;
        _writer = new GitHubRepositoryWriter(http, apiUrl, token);
    }

    public string? NotConfiguredReason { get; }

    public async Task<PullRequestLink?> DeliverAsync(GitHubRepository repo, string name, string yaml, int version, string? message, CancellationToken ct)
    {
        if (_writer is null)
        {
            throw new InvalidOperationException($"instance delivery isn't configured: {NotConfiguredReason}");
        }

        var baseBranch = await _writer.GetDefaultBranchAsync(repo, ct);
        var summary = string.IsNullOrWhiteSpace(message) ? "" : $"\n\n> {message.Trim().ReplaceLineEndings("\n> ")}";
        var change = new ProposedChange(
            Branch: $"mcc/instances/{name}",
            CommitMessage: $"chore(mcc): update instance {name} (v{version})" + (string.IsNullOrWhiteSpace(message) ? "" : $"\n\n{message.Trim()}"),
            Title: $"Update MCC instance {name}",
            Body: $"""
                Updates the MCC instance **{name}** to config version **{version}**.{summary}

                Runs that get their config from the MCC API already use this version. Merging this updates `{ConfigDirectory}/{name}.yaml` so CI uses it too. Later saves of this instance update this pull request.

                Opened by the MCC dashboard.
                """,
            Files: [new RepositoryFile($"{ConfigDirectory}/{name}.yaml", System.Text.Encoding.UTF8.GetBytes(yaml))],
            // A config kept as <name>.yml is replaced by <name>.yaml; other instances' files are left alone.
            ReplaceDirectory: ConfigDirectory,
            IsManaged: path => path == $"{name}.yml");

        var pr = await _writer.ProposeAsync(repo, baseBranch, change, ct);
        return pr.IsNoChanges ? null : new PullRequestLink(pr.Number, pr.Url, pr.Reused);
    }
}
