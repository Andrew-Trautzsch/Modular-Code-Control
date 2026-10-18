using System.Text.Json;
using Mcc.Core;

namespace Mcc.Adapters;

/// <summary>
/// Runs one tool's instructions through an agent runtime (Claude Code, Copilot CLI, ...) and returns what it said.
/// Adapters must keep the agent read-only. They don't validate the output; the runner does.
/// </summary>
public interface IAgentAdapter
{
    /// <summary>The name used in instance configs, e.g. <c>claude-code</c>.</summary>
    string Name { get; }

    /// <summary>
    /// Runs the agent. Failures inside the run (timeout, crash, agent error) come back as a result with a non-ok
    /// <see cref="AgentResult.ExitStatus"/>; only cancellation through <paramref name="cancellationToken"/> throws.
    /// </summary>
    Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken = default);
}

public sealed record AgentRequest
{
    /// <summary>Which tool is running. For logs and the mock adapter; adapters shouldn't change behavior on it.</summary>
    public required string ToolId { get; init; }

    /// <summary>
    /// Trusted instructions: the tool's <c>SKILL.md</c> plus MCC's own framing. Adapters should give these
    /// system-level authority where the runtime supports it.
    /// </summary>
    public required string Instructions { get; init; }

    /// <summary>
    /// Untrusted input: the diff, file contents, ticket text. May contain prompt-injection attempts, so it must be
    /// passed as data (e.g. the user message), never mixed into <see cref="Instructions"/>.
    /// </summary>
    public required string Input { get; init; }

    /// <summary>The repository checkout the agent may read. The agent can't read outside it or write anything.</summary>
    public required string WorkingDirectory { get; init; }

    /// <summary>JSON Schema text the output must match, if the tool declares one.</summary>
    public string? OutputSchema { get; init; }

    /// <summary>Adapter-specific model name. Null or <c>default</c> means the adapter's default.</summary>
    public string? Model { get; init; }

    public int? MaxTurns { get; init; }

    public TimeSpan? Timeout { get; init; }
}

public sealed record AgentResult
{
    public required ToolExitStatus ExitStatus { get; init; }

    /// <summary>What the agent returned, as text. When an output schema was used, this is the structured JSON.</summary>
    public string RawOutput { get; init; } = "";

    /// <summary>The output parsed as JSON, if it is JSON. Not validated against any schema yet.</summary>
    public JsonElement? Output { get; init; }

    /// <summary>Optional: not every runtime reports usage, and subscription costs are estimates.</summary>
    public Usage? Usage { get; init; }

    /// <summary>The model that did the work, if the runtime reports it.</summary>
    public string? Model { get; init; }

    /// <summary>Wall-clock time measured by the adapter, so durations are comparable across runtimes.</summary>
    public required long DurationMs { get; init; }

    /// <summary>Why the run failed, when <see cref="ExitStatus"/> isn't <see cref="ToolExitStatus.Ok"/>.</summary>
    public string? Error { get; init; }
}
