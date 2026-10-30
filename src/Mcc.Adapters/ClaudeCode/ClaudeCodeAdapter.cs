using System.ComponentModel;
using Mcc.Adapters.Processes;
using Mcc.Core;

namespace Mcc.Adapters.ClaudeCode;

/// <summary>
/// Runs tools through Claude Code in headless mode (<c>claude -p</c>), read-only. Uses whatever account Claude Code
/// is logged into; see <see cref="ClaudeCodeArguments"/> for how read-only access is enforced.
/// </summary>
public sealed class ClaudeCodeAdapter(ClaudeCodeOptions? options = null) : IAgentAdapter
{
    public const string AdapterName = "claude-code";

    private readonly ClaudeCodeOptions _options = options ?? new ClaudeCodeOptions();

    public string Name => AdapterName;

    public async Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken = default)
    {
        var executable = _options.ExecutablePath ?? ClaudeExecutable.FindDefault();
        if (executable is null)
        {
            return new AgentResult
            {
                ExitStatus = ToolExitStatus.Error,
                DurationMs = 0,
                Error = "Claude Code was not found on PATH or in ~/.local/bin. Install it from https://code.claude.com/docs/en/setup.",
            };
        }

        // Instructions go through a file: they can be long, and Windows limits command lines to ~32K characters.
        var instructionsFile = Path.Combine(Path.GetTempPath(), $"mcc-instructions-{Guid.NewGuid():N}.md");
        await File.WriteAllTextAsync(instructionsFile, request.Instructions, cancellationToken);

        try
        {
            var result = await ProcessRunner.RunAsync(
                executable,
                ClaudeCodeArguments.Build(request, instructionsFile),
                request.Input,
                request.WorkingDirectory,
                request.Timeout ?? _options.DefaultTimeout,
                _options.ProcessEnvironment(),
                cancellationToken);

            if (result.TimedOut)
            {
                return new AgentResult
                {
                    ExitStatus = ToolExitStatus.Timeout,
                    DurationMs = result.DurationMs,
                    Error = $"claude did not finish within {(request.Timeout ?? _options.DefaultTimeout).TotalSeconds:0}s",
                };
            }

            return ClaudeCodeOutput.Parse(result.StandardOutput, result.StandardError, result.ExitCode, result.DurationMs);
        }
        catch (Win32Exception ex)
        {
            return new AgentResult { ExitStatus = ToolExitStatus.Error, DurationMs = 0, Error = $"could not start claude: {ex.Message}" };
        }
        finally
        {
            TryDelete(instructionsFile);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Temp file; leaving it behind is harmless.
        }
    }
}
