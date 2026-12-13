using System.ComponentModel;
using Mcc.Adapters.Processes;

namespace Mcc.Runner.Git;

public sealed class GitException(string message) : Exception(message);

/// <summary>Runs git commands against one repository.</summary>
public sealed class GitClient(string workingDirectory)
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    // Settings that make output predictable whatever the user's or repo's git config says.
    private static readonly string[] SafeConfig =
    [
        "-c", "core.quotepath=off",   // don't escape non-ASCII paths
        "-c", "diff.noprefix=false",  // keep a/ and b/ prefixes in diff headers
        "-c", "color.ui=false",
    ];

    public string WorkingDirectory { get; } = workingDirectory;

    /// <summary>Runs <c>git &lt;args&gt;</c> and returns stdout. Throws <see cref="GitException"/> on a non-zero exit.</summary>
    public async Task<string> RunAsync(IEnumerable<string> args, CancellationToken cancellationToken = default)
    {
        var result = await TryRunAsync(args, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new GitException($"git {string.Join(' ', args)} failed: {result.StandardError.Trim()}");
        }

        return result.StandardOutput;
    }

    /// <summary>Runs git and returns the raw result, for commands where a non-zero exit is meaningful.</summary>
    public Task<ProcessResult> TryRunAsync(IEnumerable<string> args, CancellationToken cancellationToken = default) =>
        TryRunAsync(args, null, "", cancellationToken);

    /// <summary>
    /// Runs <c>git &lt;args&gt;</c> with extra environment variables (e.g. <c>GIT_INDEX_FILE</c>) and input on stdin, and
    /// returns stdout. Throws <see cref="GitException"/> on a non-zero exit.
    /// </summary>
    public async Task<string> RunAsync(IEnumerable<string> args, IReadOnlyDictionary<string, string?>? environment, string standardInput = "",
        CancellationToken cancellationToken = default)
    {
        var list = args.ToList();
        var result = await TryRunAsync(list, environment, standardInput, cancellationToken);
        if (result.ExitCode != 0)
        {
            throw new GitException($"git {string.Join(' ', list)} failed: {result.StandardError.Trim()}");
        }

        return result.StandardOutput;
    }

    private async Task<ProcessResult> TryRunAsync(IEnumerable<string> args, IReadOnlyDictionary<string, string?>? environment, string standardInput,
        CancellationToken cancellationToken)
    {
        try
        {
            var result = await ProcessRunner.RunAsync("git", [.. SafeConfig, .. args], standardInput, WorkingDirectory, Timeout, environment, cancellationToken);
            return result.TimedOut ? throw new GitException($"git {string.Join(' ', args)} timed out") : result;
        }
        catch (Win32Exception)
        {
            throw new GitException("git was not found. Install Git and make sure it is on PATH.");
        }
    }
}
