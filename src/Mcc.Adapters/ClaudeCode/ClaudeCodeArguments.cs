using System.Globalization;
using System.Text.Json.Nodes;
using Mcc.Core.Tools;

namespace Mcc.Adapters.ClaudeCode;

/// <summary>
/// Builds the <c>claude</c> command line for a headless tool run: the tools its abilities allow (ADR-0008), its
/// session (new, continued, or forked), its model, and its output schema.
/// </summary>
public static class ClaudeCodeArguments
{
    /// <summary>Claude Code's built-in tools for each ability. <see cref="ToolAbility.Edit"/> includes reading.</summary>
    public static readonly IReadOnlyDictionary<ToolAbility, string[]> ToolsByAbility = new Dictionary<ToolAbility, string[]>
    {
        [ToolAbility.Read] = ["Read", "Grep", "Glob"],
        [ToolAbility.Edit] = ["Read", "Grep", "Glob", "Edit", "Write", "NotebookEdit"],
        [ToolAbility.Run] = ["Bash"],
        [ToolAbility.Web] = ["WebFetch", "WebSearch"],
    };

    /// <summary>Tools that read only, which Claude Code allows without asking; the rest are pre-approved with --allowedTools.</summary>
    private static readonly HashSet<string> ReadingTools = ["Read", "Grep", "Glob"];

    /// <summary>The built-in tools an agent with these abilities gets, without repeats.</summary>
    public static IReadOnlyList<string> ToolsFor(IEnumerable<ToolAbility> abilities) =>
        [.. abilities.SelectMany(a => ToolsByAbility[a]).Distinct()];

    /// <summary>Bash with a list of commands becomes one rule per command, so anything else is refused.</summary>
    private static IEnumerable<string> Allowed(string tool, IReadOnlyList<string>? commands) =>
        tool == "Bash" && commands is not null ? commands.Select(c => $"Bash({c}:*)") : [tool];

    /// <param name="instructionsFile">
    /// File holding the tool instructions, appended to Claude Code's system prompt. Not used when continuing a
    /// session, whose system prompt can't change (the instructions go in <see cref="Stdin"/> then).
    /// </param>
    public static IReadOnlyList<string> Build(AgentRequest request, string instructionsFile)
    {
        var tools = ToolsFor(request.Abilities);
        var preApproved = tools.Where(t => !ReadingTools.Contains(t)).SelectMany(t => Allowed(t, request.Commands)).ToList();

        var args = new List<string>
        {
            "-p",
            // The stream (one JSON event per line) also carries rate_limit_event, the plan's usage after the run,
            // and the Claude Code version; its last event is the same result the plain json format prints.
            "--output-format", "stream-json",
            "--verbose",

            // The agent gets exactly the tools its abilities name ("" turns every tool off). --restricted also keeps
            // file access inside the working directory and ignores user/project/local settings files, so hooks in a
            // reviewed repo's .claude/settings.json can't run. MCP servers stay off.
            "--tools", string.Join(',', tools),
            "--restricted",
            "--strict-mcp-config",
            "--disallowedTools", "mcp__*",
            "--permission-mode", "dontAsk",
            "--disable-slash-commands",
        };

        if (preApproved.Count > 0)
        {
            // dontAsk refuses anything not pre-approved; reading tools need no approval.
            args.AddRange(["--allowedTools", string.Join(' ', preApproved)]);
        }

        // Sessions are kept (ADR-0008 §7): every run can be opened again, and a later tool can continue it.
        if (request.ResumeSessionId is { } resume)
        {
            args.AddRange(["--resume", Id(resume)]);
            if (request.ForkSession)
            {
                args.Add("--fork-session");
                if (request.SessionId is { } fork)
                {
                    args.AddRange(["--session-id", Id(fork)]);
                }
            }
        }
        else
        {
            if (request.SessionId is { } session)
            {
                args.AddRange(["--session-id", Id(session)]);
            }

            // Trusted instructions go in the system prompt; the untrusted input arrives on stdin as the user message.
            // Never --bare: it ignores subscription logins.
            args.AddRange(["--append-system-prompt-file", instructionsFile]);
        }

        if (request.MaxTurns is { } maxTurns)
        {
            args.AddRange(["--max-turns", maxTurns.ToString(CultureInfo.InvariantCulture)]);
        }

        // A continued session keeps its model (switching would also lose its cached context).
        if (request.ResumeSessionId is null && !string.IsNullOrWhiteSpace(request.Model) && request.Model != "default")
        {
            args.AddRange(["--model", request.Model]);
        }

        if (!string.IsNullOrWhiteSpace(request.OutputSchema))
        {
            // Claude Code validates the final answer against the schema and returns it as structured_output.
            args.AddRange(["--json-schema", ForClaudeCode(request.OutputSchema)]);
        }

        return args;
    }

    /// <summary>
    /// What goes on stdin: the input. When continuing a session, the new tool's instructions come first, marked as
    /// MCC's, because a resumed session's system prompt can't change (checked against Claude Code 2.1.303).
    /// </summary>
    public static string Stdin(AgentRequest request) =>
        request.ResumeSessionId is null
            ? request.Input
            : $"""
              # Next task (from MCC)

              {request.Instructions}

              # Input

              {request.Input}
              """;

    /// <summary>Why a request can't run, or null when it's fine.</summary>
    public static string? Problem(AgentRequest request) =>
        request.ForkSession && request.ResumeSessionId is null ? "forking a session needs a session to resume (ResumeSessionId)" : null;

    private static string Id(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>
    /// Compacts the schema and drops a top-level <c>$schema</c> declaration: Claude Code's validator rejects
    /// meta-schema URIs it doesn't know (e.g. draft 2020-12), while the keywords tools use work without it.
    /// The tool's file keeps the declaration for editors and MCC's own validation.
    /// </summary>
    internal static string ForClaudeCode(string schema)
    {
        var node = JsonNode.Parse(schema);
        if (node is JsonObject obj)
        {
            obj.Remove("$schema");
        }

        return node?.ToJsonString() ?? "null";
    }
}
