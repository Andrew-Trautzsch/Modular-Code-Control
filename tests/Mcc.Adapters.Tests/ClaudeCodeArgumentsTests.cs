using Mcc.Adapters.ClaudeCode;
using Mcc.Core.Tools;

namespace Mcc.Adapters.Tests;

public class ClaudeCodeArgumentsTests
{
    private static AgentRequest Request(string? model = null, int? maxTurns = null, string? schema = null) => new()
    {
        ToolId = "security-review",
        Instructions = "Review the diff.",
        Input = "diff --git ...",
        WorkingDirectory = ".",
        Model = model,
        MaxTurns = maxTurns,
        OutputSchema = schema,
    };

    private static string ValueAfter(IReadOnlyList<string> args, string flag)
    {
        var i = args.ToList().IndexOf(flag);
        Assert.True(i >= 0 && i + 1 < args.Count, $"{flag} missing");
        return args[i + 1];
    }

    [Fact]
    public void Runs_headless_with_a_stream_of_json_events()
    {
        var args = ClaudeCodeArguments.Build(Request(), "instructions.md");

        Assert.Equal("-p", args[0]);
        Assert.Equal("stream-json", ValueAfter(args, "--output-format"));
        Assert.Contains("--verbose", args); // stream-json needs it
    }

    [Fact]
    public void Agents_are_read_only_by_default()
    {
        var args = ClaudeCodeArguments.Build(Request(), "instructions.md");

        Assert.Equal("Read,Grep,Glob", ValueAfter(args, "--tools"));
        Assert.DoesNotContain("--allowedTools", args); // reading needs no approval
        Assert.Contains("--restricted", args);
        Assert.Contains("--strict-mcp-config", args);
        Assert.Equal("mcp__*", ValueAfter(args, "--disallowedTools"));
        Assert.Equal("dontAsk", ValueAfter(args, "--permission-mode"));
        Assert.DoesNotContain(args, a => a.Contains("Bash", StringComparison.Ordinal) || a.Contains("Edit", StringComparison.Ordinal) || a.Contains("Write", StringComparison.Ordinal));
        Assert.DoesNotContain("--dangerously-skip-permissions", args);
    }

    [Fact]
    public void Never_uses_bare_mode_because_it_ignores_subscription_logins()
    {
        Assert.DoesNotContain("--bare", ClaudeCodeArguments.Build(Request(), "instructions.md"));
    }

    [Fact]
    public void Instructions_go_in_the_system_prompt_file_not_the_command_line()
    {
        var args = ClaudeCodeArguments.Build(Request(), "C:/temp/instructions.md");

        Assert.Equal("C:/temp/instructions.md", ValueAfter(args, "--append-system-prompt-file"));
        Assert.DoesNotContain(args, a => a.Contains("Review the diff", StringComparison.Ordinal));
        Assert.DoesNotContain(args, a => a.Contains("diff --git", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(new ToolAbility[0], "", null)]
    [InlineData(new[] { ToolAbility.Read }, "Read,Grep,Glob", null)]
    [InlineData(new[] { ToolAbility.Edit }, "Read,Grep,Glob,Edit,Write,NotebookEdit", "Edit Write NotebookEdit")]
    [InlineData(new[] { ToolAbility.Read, ToolAbility.Edit }, "Read,Grep,Glob,Edit,Write,NotebookEdit", "Edit Write NotebookEdit")]
    [InlineData(new[] { ToolAbility.Read, ToolAbility.Run }, "Read,Grep,Glob,Bash", "Bash")]
    [InlineData(new[] { ToolAbility.Web }, "WebFetch,WebSearch", "WebFetch WebSearch")]
    public void Abilities_decide_the_tools_and_what_is_pre_approved(ToolAbility[] abilities, string tools, string? allowed)
    {
        var args = ClaudeCodeArguments.Build(Request() with { Abilities = abilities }, "i.md");

        Assert.Equal(tools, ValueAfter(args, "--tools"));
        if (allowed is null)
        {
            Assert.DoesNotContain("--allowedTools", args);
        }
        else
        {
            Assert.Equal(allowed, ValueAfter(args, "--allowedTools"));
        }

        Assert.Contains("--restricted", args); // whatever the abilities, no settings hooks and no access outside the folder
        Assert.Equal("mcp__*", ValueAfter(args, "--disallowedTools"));
    }

    [Fact]
    public void Listed_commands_are_the_only_ones_pre_approved()
    {
        var args = ClaudeCodeArguments.Build(Request() with { Abilities = [ToolAbility.Read, ToolAbility.Run], Commands = ["git log", "git blame"] }, "i.md");

        Assert.Equal("Read,Grep,Glob,Bash", ValueAfter(args, "--tools"));
        Assert.Equal("Bash(git log:*) Bash(git blame:*)", ValueAfter(args, "--allowedTools"));
        Assert.Equal("dontAsk", ValueAfter(args, "--permission-mode")); // so everything else is refused
    }

    private static readonly Guid SessionA = Guid.Parse("11111111-1111-4111-8111-111111111111");
    private static readonly Guid SessionB = Guid.Parse("22222222-2222-4222-8222-222222222222");

    [Fact]
    public void A_new_session_uses_the_id_mcc_chose_and_is_kept()
    {
        var args = ClaudeCodeArguments.Build(Request() with { SessionId = SessionA }, "i.md");

        Assert.Equal(SessionA.ToString(), ValueAfter(args, "--session-id"));
        Assert.DoesNotContain("--no-session-persistence", args);
        Assert.DoesNotContain("--resume", args);
    }

    [Fact]
    public void Continuing_resumes_the_session_and_keeps_its_model()
    {
        var request = Request(model: "opus") with { ResumeSessionId = SessionA, SessionId = SessionB };

        var args = ClaudeCodeArguments.Build(request, "i.md");

        Assert.Equal(SessionA.ToString(), ValueAfter(args, "--resume"));
        Assert.DoesNotContain("--session-id", args); // a continued session keeps its own ID
        Assert.DoesNotContain("--fork-session", args);
        Assert.DoesNotContain("--model", args);
        Assert.DoesNotContain("--append-system-prompt-file", args); // can't change a resumed session's system prompt
    }

    [Fact]
    public void Continuing_sends_the_new_instructions_ahead_of_the_input()
    {
        var stdin = ClaudeCodeArguments.Stdin(Request() with { ResumeSessionId = SessionA });

        Assert.True(stdin.IndexOf("Review the diff.", StringComparison.Ordinal) < stdin.IndexOf("diff --git", StringComparison.Ordinal));
        Assert.Contains("Next task (from MCC)", stdin, StringComparison.Ordinal);
        Assert.Equal("diff --git ...", ClaudeCodeArguments.Stdin(Request())); // a new session gets only the input
    }

    [Fact]
    public void Forking_resumes_into_a_copy_with_the_chosen_id()
    {
        var args = ClaudeCodeArguments.Build(Request() with { ResumeSessionId = SessionA, ForkSession = true, SessionId = SessionB }, "i.md");

        Assert.Equal(SessionA.ToString(), ValueAfter(args, "--resume"));
        Assert.Contains("--fork-session", args);
        Assert.Equal(SessionB.ToString(), ValueAfter(args, "--session-id"));
    }

    [Fact]
    public void Forking_needs_a_session_to_resume()
    {
        Assert.NotNull(ClaudeCodeArguments.Problem(Request() with { ForkSession = true }));
        Assert.Null(ClaudeCodeArguments.Problem(Request() with { ForkSession = true, ResumeSessionId = SessionA }));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("default")]
    [InlineData("  ")]
    public void Default_model_is_left_to_claude_code(string? model)
    {
        Assert.DoesNotContain("--model", ClaudeCodeArguments.Build(Request(model: model), "i.md"));
    }

    [Fact]
    public void Specific_model_is_passed_through()
    {
        Assert.Equal("sonnet", ValueAfter(ClaudeCodeArguments.Build(Request(model: "sonnet"), "i.md"), "--model"));
    }

    [Fact]
    public void Max_turns_is_passed_when_set()
    {
        Assert.Equal("20", ValueAfter(ClaudeCodeArguments.Build(Request(maxTurns: 20), "i.md"), "--max-turns"));
        Assert.DoesNotContain("--max-turns", ClaudeCodeArguments.Build(Request(), "i.md"));
    }

    [Fact]
    public void Output_schema_is_passed_compacted()
    {
        var schema = """
            {
              "type": "object",
              "required": ["findings"]
            }
            """;

        var args = ClaudeCodeArguments.Build(Request(schema: schema), "i.md");

        Assert.Equal("""{"type":"object","required":["findings"]}""", ValueAfter(args, "--json-schema"));
    }

    [Fact]
    public void Meta_schema_declaration_is_removed_because_claude_code_rejects_unknown_ones()
    {
        // Found in the first real run: Claude Code failed with "no schema with key or ref .../2020-12/schema".
        const string schema = """
            {
              "$schema": "https://json-schema.org/draft/2020-12/schema",
              "type": "object",
              "properties": { "note": { "type": "string", "description": "mentions $schema in text" } }
            }
            """;

        var passed = ValueAfter(ClaudeCodeArguments.Build(Request(schema: schema), "i.md"), "--json-schema");

        Assert.DoesNotContain("\"$schema\"", passed, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"object\"", passed, StringComparison.Ordinal);
        Assert.Contains("mentions $schema in text", passed, StringComparison.Ordinal);
    }
}

public class ClaudeCodeEnvironmentTests
{
    [Fact]
    public void Github_and_mcc_tokens_are_hidden_from_the_agent_but_claude_credentials_are_kept()
    {
        var env = new ClaudeCodeOptions { Environment = new Dictionary<string, string> { ["CLAUDE_CODE_OAUTH_TOKEN"] = "x" } }.ProcessEnvironment();

        Assert.Null(env["GITHUB_TOKEN"]);
        Assert.Null(env["MCC_API_TOKEN"]);
        Assert.Null(env["ACTIONS_RUNTIME_TOKEN"]);
        Assert.Equal("x", env["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.False(env.ContainsKey("ANTHROPIC_API_KEY")); // not touched: inherited if set
    }
}
