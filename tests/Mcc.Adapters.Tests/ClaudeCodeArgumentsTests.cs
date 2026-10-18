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
}
