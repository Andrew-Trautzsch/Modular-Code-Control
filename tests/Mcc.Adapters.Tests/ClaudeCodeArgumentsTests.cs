using Mcc.Adapters.ClaudeCode;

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
    public void Runs_headless_with_json_output()
    {
        var args = ClaudeCodeArguments.Build(Request(), "instructions.md");

        Assert.Equal("-p", args[0]);
        Assert.Equal("json", ValueAfter(args, "--output-format"));
    }

    [Fact]
    public void Agent_only_gets_read_only_tools()
    {
        var args = ClaudeCodeArguments.Build(Request(), "instructions.md");

        Assert.Equal("Read,Grep,Glob", ValueAfter(args, "--tools"));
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

    [Fact]
    public void Sessions_are_not_persisted()
    {
        Assert.Contains("--no-session-persistence", ClaudeCodeArguments.Build(Request(), "i.md"));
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
