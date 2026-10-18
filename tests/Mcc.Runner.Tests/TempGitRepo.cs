using Mcc.Runner.Git;

namespace Mcc.Runner.Tests;

/// <summary>A throwaway git repository on branch <c>main</c>, isolated from the user's git config. Deleted on dispose.</summary>
internal sealed class TempGitRepo : IDisposable
{
    private TempGitRepo(string root)
    {
        Root = root;
        Git = new GitClient(root);
    }

    public string Root { get; }

    public GitClient Git { get; }

    public static async Task<TempGitRepo> CreateAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "mcc-tests", "repo-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var repo = new TempGitRepo(root);

        await repo.RunAsync("init", "--quiet", "--initial-branch=main");
        await repo.RunAsync("config", "user.name", "MCC Test");
        await repo.RunAsync("config", "user.email", "test@example.com");
        await repo.RunAsync("config", "commit.gpgsign", "false");
        await repo.RunAsync("config", "core.autocrlf", "false");
        return repo;
    }

    public Task<string> RunAsync(params string[] args) => Git.RunAsync(args);

    public TempGitRepo Write(string relativePath, string content)
    {
        var path = Path.Combine(Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return this;
    }

    public TempGitRepo Delete(string relativePath)
    {
        File.Delete(Path.Combine(Root, relativePath));
        return this;
    }

    public async Task<string> CommitAllAsync(string message = "change")
    {
        await RunAsync("add", "--all");
        await RunAsync("commit", "--quiet", "--allow-empty", "-m", message);
        return (await RunAsync("rev-parse", "HEAD")).Trim();
    }

    public void Dispose()
    {
        try
        {
            // Git marks object files read-only, which blocks deletion on Windows.
            foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
        catch (UnauthorizedAccessException)
        {
            // Best effort.
        }
    }
}
