using System.Text.RegularExpressions;
using Mcc.Runner.Git;

namespace Mcc.Runner.Context;

/// <summary>Builds a <see cref="ChangeContext"/> from a git repository.</summary>
public static partial class ChangeContextBuilder
{
    /// <summary>Diffs larger than this are cut short before being sent to an agent.</summary>
    public const int MaxDiffChars = 400_000;

    /// <param name="directory">Any directory inside the repository.</param>
    /// <param name="baseRef">
    /// What to compare against. <c>HEAD</c> reviews only uncommitted changes; a branch such as <c>main</c> reviews
    /// everything since the branch point, committed or not.
    /// </param>
    public static async Task<ChangeContext> BuildAsync(string directory, string baseRef = "HEAD", CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(baseRef) || baseRef.StartsWith('-'))
        {
            throw new GitException($"'{baseRef}' is not a valid base ref");
        }

        if (!Directory.Exists(directory))
        {
            throw new GitException($"directory '{directory}' does not exist");
        }

        var root = (await new GitClient(directory).RunAsync(["rev-parse", "--show-toplevel"], cancellationToken)).Trim();
        var git = new GitClient(Path.GetFullPath(root));

        var head = (await git.TryRunAsync(["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken)).StandardOutput.Trim();
        if (head.Length == 0)
        {
            throw new GitException("the repository has no commits yet");
        }

        var baseCheck = await git.TryRunAsync(["rev-parse", "--verify", "--quiet", "--end-of-options", $"{baseRef}^{{commit}}"], cancellationToken);
        if (baseCheck.ExitCode != 0)
        {
            throw new GitException($"base '{baseRef}' is not a commit, branch, or tag in this repository");
        }

        // --no-ext-diff/--no-textconv: never run diff programs configured by the (untrusted) repository.
        string[] diffArgs = ["diff", "--merge-base", "--no-ext-diff", "--no-textconv", "--find-renames", "--src-prefix=a/", "--dst-prefix=b/"];
        var diff = await git.RunAsync([.. diffArgs, "--unified=3", "--end-of-options", baseRef], cancellationToken);
        var nameStatus = await git.RunAsync([.. diffArgs, "--name-status", "-z", "--end-of-options", baseRef], cancellationToken);

        // Clean working tree (for tracked files) means the lines on disk are exactly the HEAD commit's.
        var dirty = (await git.TryRunAsync(["diff", "--quiet", "--no-ext-diff", "HEAD"], cancellationToken)).ExitCode != 0;

        var remote = await git.TryRunAsync(["config", "--get", "remote.origin.url"], cancellationToken);

        var truncated = diff.Length > MaxDiffChars;
        return new ChangeContext
        {
            RepositoryRoot = git.WorkingDirectory,
            Repository = remote.ExitCode == 0 ? ParseRepositoryName(remote.StandardOutput.Trim()) : null,
            BaseRef = baseRef,
            HeadSha = head,
            CommitSha = dirty ? null : head,
            Diff = truncated ? diff[..MaxDiffChars] : diff,
            DiffTruncated = truncated,
            ChangedFiles = ParseNameStatus(nameStatus),
            Hunks = DiffParser.Parse(diff).ToDictionary(f => f.Path, f => f.Hunks, StringComparer.Ordinal),
        };
    }

    /// <summary>The repository root containing <paramref name="directory"/>, or null if it isn't inside a git repository.</summary>
    public static async Task<string?> FindRootAsync(string directory, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var result = await new GitClient(directory).TryRunAsync(["rev-parse", "--show-toplevel"], cancellationToken);
        return result.ExitCode == 0 && result.StandardOutput.Trim() is { Length: > 0 } root ? Path.GetFullPath(root) : null;
    }

    /// <summary>
    /// The folder a run works in, without a change: for pipelines that don't use one, or folders that aren't
    /// repositories. Inside a repository, it still records the repository's name and commit.
    /// </summary>
    public static async Task<ChangeContext> WithoutChangeAsync(string directory, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory))
        {
            throw new GitException($"directory '{directory}' does not exist");
        }

        string? head = null;
        string? commit = null;
        string? repository = null;
        var root = await FindRootAsync(directory, cancellationToken);
        if (root is not null)
        {
            var git = new GitClient(root);
            head = (await git.TryRunAsync(["rev-parse", "--verify", "--quiet", "HEAD"], cancellationToken)).StandardOutput.Trim() is { Length: > 0 } sha ? sha : null;
            var dirty = (await git.TryRunAsync(["status", "--porcelain", "--untracked-files=no"], cancellationToken)).StandardOutput.Trim().Length > 0;
            commit = dirty ? null : head;
            repository = await DetectRepositoryAsync(root, cancellationToken);
        }

        return new ChangeContext
        {
            RepositoryRoot = root ?? Path.GetFullPath(directory),
            Repository = repository,
            BaseRef = "",
            HeadSha = head ?? "",
            CommitSha = commit,
            Diff = "",
            ChangedFiles = [],
            Hunks = new Dictionary<string, IReadOnlyList<LineRange>>(),
        };
    }

    /// <summary>Parses <c>git diff --name-status -z</c>: NUL-separated status, then one path (two for renames and copies).</summary>
    internal static IReadOnlyList<ChangedFile> ParseNameStatus(string output)
    {
        var parts = output.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<ChangedFile>();
        for (var i = 0; i < parts.Length; i++)
        {
            var status = parts[i];
            var kind = status[0] switch
            {
                'A' => ChangeKind.Added,
                'D' => ChangeKind.Deleted,
                'R' => ChangeKind.Renamed,
                'C' => ChangeKind.Copied,
                'T' => ChangeKind.TypeChanged,
                _ => ChangeKind.Modified,
            };

            if (kind is ChangeKind.Renamed or ChangeKind.Copied && i + 2 < parts.Length)
            {
                files.Add(new ChangedFile(parts[i + 2], kind, parts[i + 1]));
                i += 2;
            }
            else if (i + 1 < parts.Length)
            {
                files.Add(new ChangedFile(parts[i + 1], kind));
                i += 1;
            }
        }

        return files;
    }

    /// <summary>The repository's <c>owner/name</c> from its origin remote, or null (not a git repository, no origin).</summary>
    public static async Task<string?> DetectRepositoryAsync(string directory, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var remote = await new GitClient(directory).TryRunAsync(["config", "--get", "remote.origin.url"], cancellationToken);
        return remote.ExitCode == 0 ? ParseRepositoryName(remote.StandardOutput.Trim()) : null;
    }

    /// <summary><c>https://github.com/org/repo.git</c> or <c>git@github.com:org/repo.git</c> → <c>org/repo</c>.</summary>
    internal static string? ParseRepositoryName(string url)
    {
        var match = RepoNameRegex().Match(url);
        return match.Success ? $"{match.Groups["owner"].Value}/{match.Groups["name"].Value}" : null;
    }

    [GeneratedRegex(@"[:/](?<owner>[^/:]+)/(?<name>[^/]+?)(?:\.git)?/?$")]
    private static partial Regex RepoNameRegex();
}
