using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Runner.Git;

namespace Mcc.Evaluation;

/// <summary>Which version of a case's change a run reviews.</summary>
public enum CaseVariant
{
    /// <summary>The host commit with the planted bug.</summary>
    Bugged,

    /// <summary>The host commit as it really was: its findings tell real, pre-existing problems from false alarms.</summary>
    Clean,
}

/// <summary>
/// Builds a case's change in a throwaway folder: a local copy of the pinned clone (sharing its objects, so it's quick
/// and the clone itself is never touched), with the host commit checked out, the bug applied for the bugged variant, and
/// the branch moved back to the host's parent. Reviewed against the parent, the folder shows the host commit's changes
/// (and the bug) as one uncommitted change, like a person's work in progress. The history up to the parent is there;
/// the host commit itself can't be found, since it shows the code without the bug.
/// </summary>
public static class CaseWorkspace
{
    public static async Task<string> CreateAsync(string reposDirectory, EvaluationCase c, CaseVariant variant, string folder, CancellationToken ct)
    {
        var source = Path.Combine(reposDirectory, c.Repo.Split('/')[^1]);
        if (!Directory.Exists(Path.Combine(source, ".git")))
        {
            throw new EvaluationException($"{c.Repo} isn't cloned at {source}: run `python -m mcc_bench build` in benchmark/ first");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        await new GitClient(Path.GetDirectoryName(folder)!).RunAsync(
            ["clone", "--quiet", "--shared", "--no-checkout", "-c", "core.autocrlf=false", "--", source, folder], ct);
        var git = new GitClient(folder);
        await git.RunAsync(["checkout", "--quiet", "--detach", c.HostCommit], ct);
        if (variant == CaseVariant.Bugged)
        {
            await git.RunAsync(["apply", "--whitespace=nowarn", "-"], null, c.Patch, ct);
        }

        await git.RunAsync(["reset", "--quiet", "--soft", c.BaseCommit], ct);

        await HideHostCommitAsync(git, folder, ct);

        // The reviewed repository is recorded as owner/name, not this temporary folder.
        await git.RunAsync(["remote", "set-url", "origin", $"https://github.com/{c.Repo}.git"], ct);
        return folder;
    }

    /// <summary>
    /// A tool that may run git could otherwise compare the bug with the original: the index still holds the host commit's
    /// files, and the clone's branches, tags, and reflog lead to it.
    /// </summary>
    private static async Task HideHostCommitAsync(GitClient git, string folder, CancellationToken ct)
    {
        await git.RunAsync(["add", "--update"], ct);
        var refs = await git.RunAsync(["for-each-ref", "--format=delete %(refname)"], ct);
        if (refs.Length > 0)
        {
            await git.RunAsync(["update-ref", "--no-deref", "--stdin"], null, refs, ct);
        }

        await git.RunAsync(["update-ref", "-d", "ORIG_HEAD"], ct);
        var logs = Path.Combine(folder, ".git", "logs");
        if (Directory.Exists(logs))
        {
            Directory.Delete(logs, recursive: true);
        }
    }

    /// <summary>Deletes a case folder (git marks object files read-only, which blocks deletion on Windows).</summary>
    public static void Delete(string folder)
    {
        if (!Directory.Exists(folder))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(folder, recursive: true);
    }
}

/// <summary>The fixed pipeline every evaluated tool version runs in (ADR-0010 §1): only the tool version changes.</summary>
public static class EvaluationPipeline
{
    public static Pipeline Create(Suite suite, ToolReference tool, string adapter = "claude-code") => new()
    {
        Name = $"eval-{suite.Name}",
        Description = $"Evaluation of tools on the {suite.Name} test suite (milestone 7).",
        Modes = [RunMode.Local],
        Adapter = adapter,
        Model = suite.Model,
        Input = new PipelineInput(InputNeed.None, InputNeed.Required),
        Track = suite.Track,
        Workspace = WorkspaceMode.InPlace,
        Cars = [new Car("evaluate", Relation.Independent, null, [new Step([new StepTool(tool, Relation.Independent, suite.Model)])])],
        Outputs = [],
    };
}
