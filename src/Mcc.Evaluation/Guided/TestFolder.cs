using System.Globalization;
using System.Text;
using Mcc.Runner.Git;

namespace Mcc.Evaluation.Guided;

/// <summary>
/// The folder one run of a test works in: a small git repository with the test's files and past commits, and, for tools
/// that review a change, the changed files staged but not committed, like a person's work in progress.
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

        // The first commit comes a month before the next one, so what it has is clearly older.
        var history = (test.History ?? []).Select(c => (c.Message, Date: DateOnly.ParseExact(c.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), c.Files)).ToList();
        await CommitAsync(git, "Start", history.Count > 0 ? history[0].Date.AddMonths(-1) : null, ct);
        foreach (var commit in history)
        {
            await ChangeAsync(folder, commit.Files, ct);
            await CommitAsync(git, commit.Message, commit.Date, ct);
        }

        await ChangeAsync(folder, test.ChangedFiles, ct);
        if (test.ChangedFiles.Count > 0)
        {
            // Staged, because a run's change leaves untracked files out: new files would be invisible otherwise.
            await git.RunAsync(["add", "--all", "--force"], ct);
        }
    }

    private static async Task CommitAsync(GitClient git, string message, DateOnly? date, CancellationToken ct)
    {
        // --force: a test may have files that its own .gitignore, or the machine's, would leave out.
        await git.RunAsync(["add", "--all", "--force"], ct);
        var when = date is { } d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T12:00:00+00:00" : null;
        await git.RunAsync(
            ["-c", "user.name=Sam", "-c", "user.email=sam@example.com", "-c", "commit.gpgsign=false", "commit", "--quiet", "--allow-empty", "--no-verify", "-m", message],
            when is null ? null : new Dictionary<string, string?> { ["GIT_AUTHOR_DATE"] = when, ["GIT_COMMITTER_DATE"] = when }, "", ct);
    }

    private static async Task ChangeAsync(string folder, IReadOnlyList<TestFile> files, CancellationToken ct)
    {
        foreach (var file in files)
        {
            if (!file.Deleted)
            {
                await WriteAsync(folder, file, ct);
            }
            else if (File.Exists(FullPath(folder, file.Path)))
            {
                File.Delete(FullPath(folder, file.Path));
            }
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
