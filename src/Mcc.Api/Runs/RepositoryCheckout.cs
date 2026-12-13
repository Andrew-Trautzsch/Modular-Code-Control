using System.Text;
using Mcc.Runner.Git;

namespace Mcc.Api.Runs;

/// <summary>A temporary checkout for a run, and what its change should be compared against.</summary>
/// <param name="BaseRef">The ref the change is compared against (e.g. <c>origin/main</c>).</param>
public sealed record Checkout(string Folder, string BaseRef);

/// <summary>What a dashboard run works on in a repository: a branch (the default branch when null), or a pull request.</summary>
/// <param name="PullRequestBase">For a pull request: the branch it goes into.</param>
public sealed record CheckoutTarget(string Repo, string? Branch, int? PullRequest, string? PullRequestBase);

/// <summary>Gets a repository into a temporary folder for a run. Behind an interface so tests don't need GitHub.</summary>
public interface IRepositoryCheckout
{
    Task<Checkout> CheckOutAsync(CheckoutTarget target, string folder, string token, CancellationToken ct);
}

/// <summary>
/// Clones from GitHub with the signed-in account's token. The token goes to git through its environment
/// (<c>GIT_CONFIG_*</c>), so it's neither on the command line nor written into the clone, where agents can read files.
/// </summary>
public sealed class GitHubCheckout(IConfiguration configuration) : IRepositoryCheckout
{
    private Uri WebUrl => configuration["GitHub:WebUrl"] is { Length: > 0 } web ? new Uri(web.TrimEnd('/') + "/") : new Uri("https://github.com/");

    public async Task<Checkout> CheckOutAsync(CheckoutTarget target, string folder, string token, CancellationToken ct)
    {
        var auth = Convert.ToBase64String(Encoding.UTF8.GetBytes($"x-access-token:{token}"));
        var environment = new Dictionary<string, string?>
        {
            ["GIT_TERMINAL_PROMPT"] = "0",
            ["GIT_CONFIG_COUNT"] = "1",
            ["GIT_CONFIG_KEY_0"] = "http.extraHeader",
            ["GIT_CONFIG_VALUE_0"] = $"AUTHORIZATION: basic {auth}",
        };

        var parent = Path.GetDirectoryName(folder)!;
        Directory.CreateDirectory(parent);
        var url = new Uri(WebUrl, $"{target.Repo}.git").ToString();
        try
        {
            await new GitClient(parent).RunAsync(["clone", "--quiet", "--no-tags", "--", url, folder], environment, cancellationToken: ct);
        }
        catch (GitException ex)
        {
            throw new GitException($"couldn't clone {target.Repo}: {ex.Message.Replace(auth, "***", StringComparison.Ordinal)}");
        }

        var git = new GitClient(folder);
        var defaultBranch = (await git.RunAsync(["symbolic-ref", "--short", "refs/remotes/origin/HEAD"], ct)).Trim(); // e.g. origin/main
        if (target.PullRequest is { } number)
        {
            await git.RunAsync(["fetch", "--quiet", "origin", $"+refs/pull/{number}/head:refs/remotes/origin/pr/{number}"], environment, cancellationToken: ct);
            await git.RunAsync(["checkout", "--quiet", "--detach", $"origin/pr/{number}"], ct);
            return new Checkout(folder, target.PullRequestBase is { Length: > 0 } baseBranch ? $"origin/{baseBranch}" : defaultBranch);
        }

        if (target.Branch is { Length: > 0 } branch && $"origin/{branch}" != defaultBranch)
        {
            await git.RunAsync(["checkout", "--quiet", "-B", branch, $"origin/{branch}"], ct);
        }

        return new Checkout(folder, defaultBranch);
    }
}
