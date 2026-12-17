using System.Text.Json;
using Mcc.Core;
using Mcc.Core.Tools;

namespace Mcc.Adapters;

/// <summary>
/// Runs one tool's instructions through an agent runtime (Claude Code, Copilot CLI, ...) and returns what it said.
/// Adapters give the agent exactly the abilities the request lists (read-only by default). They don't validate the
/// output; the runner does.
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
    /// system-level authority where the runtime supports it. When continuing a session (<see cref="ResumeSessionId"/>),
    /// the session's system prompt can't change, so they arrive as the next message instead, ahead of the input.
    /// </summary>
    public required string Instructions { get; init; }

    /// <summary>
    /// Untrusted input: the diff, file contents, ticket text. May contain prompt-injection attempts, so it must be
    /// passed as data (e.g. the user message), never mixed into <see cref="Instructions"/>.
    /// </summary>
    public required string Input { get; init; }

    /// <summary>The folder the agent works in. It can't reach outside it; whether it can change files depends on <see cref="Abilities"/>.</summary>
    public required string WorkingDirectory { get; init; }

    /// <summary>What the agent may do (ADR-0008). Read-only unless the tool asks for more; <c>[]</c> gives it no tools at all.</summary>
    public IReadOnlyList<ToolAbility> Abilities { get; init; } = [ToolAbility.Read];

    /// <summary>With <see cref="ToolAbility.Run"/>: the only commands it may run, by how they start. Null: any command.</summary>
    public IReadOnlyList<string>? Commands { get; init; }

    /// <summary>
    /// The session this run creates: a new session, or, with <see cref="ForkSession"/>, the copy of the resumed one.
    /// Chosen by MCC so runs can be linked to their sessions. Null: the runtime picks one.
    /// </summary>
    public Guid? SessionId { get; init; }

    /// <summary>Continue this earlier session (the agent keeps the whole conversation and its model) instead of starting a new one.</summary>
    public Guid? ResumeSessionId { get; init; }

    /// <summary>
    /// With <see cref="ResumeSessionId"/>: continue in a copy (<see cref="SessionId"/>), leaving the original as it was,
    /// so several tools can continue the same session.
    /// </summary>
    public bool ForkSession { get; init; }

    /// <summary>JSON Schema text the output must match, if the tool declares one.</summary>
    public string? OutputSchema { get; init; }

    /// <summary>Adapter-specific model name. Null or <c>default</c> means the adapter's default. Ignored when continuing a session, which keeps its model.</summary>
    public string? Model { get; init; }

    public int? MaxTurns { get; init; }

    public TimeSpan? Timeout { get; init; }
}

public sealed record AgentResult
{
    public required ToolExitStatus ExitStatus { get; init; }

    /// <summary>What the agent returned: its final answer as text, or the structured JSON when an output schema was used.</summary>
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

    /// <summary>The session the run used or created, if the runtime reports one. A later tool can continue it.</summary>
    public string? SessionId { get; init; }

    /// <summary>Tools the agent tried to use but wasn't allowed to: usually a sign the tool needs another ability.</summary>
    public IReadOnlyList<string> DeniedTools { get; init; } = [];

    /// <summary>How much of the subscription's usage limits were used after this run, if the runtime reports it.</summary>
    public PlanUsage? PlanUsage { get; init; }

    /// <summary>The agent runtime's version (e.g. Claude Code 2.1.303), if it reports it.</summary>
    public string? RuntimeVersion { get; init; }
}
