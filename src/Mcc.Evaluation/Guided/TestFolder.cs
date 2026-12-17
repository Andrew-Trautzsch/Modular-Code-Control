using System.Text;
using Mcc.Runner.Git;

namespace Mcc.Evaluation.Guided;

/// <summary>
/// The folder one run of a test works in: a small git repository with the test's files committed, and, for tools that
/// review a change, the changed files staged but not committed, like a person's work in progress.
/// </summary>
public static class TestFolder
{
    public static async Task CreateAsync(GuidedTest test, string folder, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var git = new GitClient(folder);
        await git.RunAsync(["init", "--quiet", "--initial-branch=main"], ct);
        await git.RunAsync(["config", "core.autocrlf", "false"], ct);
        foreach (var file in test.Files)
        {
            await WriteAsync(folder, file, ct);
        }

        // --force: a test may have files that its own .gitignore, or the machine's, would leave out.
        await git.RunAsync(["add", "--all", "--force"], ct);
        await git.RunAsync(
            ["-c", "user.name=Sam", "-c", "user.email=sam@example.com", "-c", "commit.gpgsign=false", "commit", "--quiet", "--allow-empty", "--no-verify", "-m", "Start"], ct);

        foreach (var file in test.ChangedFiles)
        {
            if (file.Deleted)
            {
                File.Delete(FullPath(folder, file.Path));
            }
            else
            {
                await WriteAsync(folder, file, ct);
            }
        }

        if (test.ChangedFiles.Count > 0)
        {
            // Staged, because a run's change leaves untracked files out: new files would be invisible otherwise.
            await git.RunAsync(["add", "--all", "--force"], ct);
        }
    }

    private static async Task WriteAsync(string folder, TestFile file, CancellationToken ct)
    {
        var path = FullPath(folder, file.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, file.Content.ReplaceLineEndings("\n"), new UTF8Encoding(false), ct);
    }

    /// <summary>Checked again here, whatever was approved: nothing is written outside the folder.</summary>
    private static string FullPath(string folder, string relative)
    {
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(folder, relative));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? full
            : throw new EvaluationException($"the test's file '{relative}' is outside its folder");
    }
}
