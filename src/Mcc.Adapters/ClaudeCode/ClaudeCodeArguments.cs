using System.Text.Json.Nodes;

namespace Mcc.Adapters.ClaudeCode;

/// <summary>Builds the <c>claude</c> command line for a headless, read-only tool run.</summary>
public static class ClaudeCodeArguments
{
    /// <summary>The only built-in tools the agent gets. All read-only.</summary>
    public const string ReadOnlyTools = "Read,Grep,Glob";

    /// <param name="instructionsFile">File holding the tool instructions, appended to Claude Code's system prompt.</param>
    public static IReadOnlyList<string> Build(AgentRequest request, string instructionsFile)
    {
        var args = new List<string>
        {
            "-p",
            "--output-format", "json",

            // Read-only enforcement. --tools removes every other built-in tool (no Bash, Edit, Write, WebFetch);
            // --restricted also keeps file access inside the working directory and ignores user/project/local
            // settings files, so hooks in a reviewed repo's .claude/settings.json can't run.
            "--tools", ReadOnlyTools,
            "--restricted",
            "--strict-mcp-config",
            "--disallowedTools", "mcp__*",
            "--permission-mode", "dontAsk",
            "--disable-slash-commands",

            // Each tool run is independent and shouldn't leave sessions behind.
            "--no-session-persistence",

            // Trusted instructions go in the system prompt; the untrusted input arrives on stdin as the user message.
            // Never --bare: it ignores subscription logins.
            "--append-system-prompt-file", instructionsFile,
        };

        if (request.MaxTurns is { } maxTurns)
        {
            args.AddRange(["--max-turns", maxTurns.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        }

        if (!string.IsNullOrWhiteSpace(request.Model) && request.Model != "default")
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
