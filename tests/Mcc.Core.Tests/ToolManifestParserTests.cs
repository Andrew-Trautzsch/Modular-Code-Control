using Mcc.Core.Tools;

namespace Mcc.Core.Tests;

/// <summary>The v2 tool format (ADR-0008): no types; abilities, inputs, an output format, an optional model.</summary>
public class ToolManifestParserTests
{
    private const string ValidManifest = """
        id: security-review
        version: 1.2.0
        description: Reviews a diff for common security issues.
        model: sonnet
        abilities: [read, run]
        inputs:
          - change
          - github:pr
        applies_to:
          languages: [typescript, csharp]
          paths: ["**/*"]
          risk_tags: [auth, secrets]
        output:
          format: findings
          schema: output.schema.json
        budget:
          max_turns: 20
          timeout_seconds: 300
        """;

    [Fact]
    public void Parses_a_valid_manifest()
    {
        var result = ToolManifestParser.Parse(ValidManifest);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var m = result.Value;
        Assert.Equal("security-review", m.Id);
        Assert.Equal("1.2.0", m.Version);
        Assert.Equal("sonnet", m.Model);
        Assert.Equal([ToolAbility.Read, ToolAbility.Run], m.Abilities);
        Assert.Equal(["change", "github:pr"], m.Inputs);
        Assert.Equal(["auth", "secrets"], m.AppliesTo!.RiskTags);
        Assert.Equal(OutputFormat.Findings, m.Output.Format);
        Assert.Equal(300, m.Budget!.TimeoutSeconds);
    }

    [Fact]
    public void A_minimal_tool_reads_files_and_answers_in_text()
    {
        var result = ToolManifestParser.Parse("""
            id: say-hello
            version: 0.1.0
            description: Says hello.
            """);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal([ToolAbility.Read], result.Value.Abilities);
        Assert.Empty(result.Value.Inputs);
        Assert.Equal(OutputFormat.Text, result.Value.Output.Format);
        Assert.Null(result.Value.Model);
    }

    [Fact]
    public void A_tool_can_have_no_abilities_at_all()
    {
        var result = ToolManifestParser.Parse("id: say-hello\nversion: 0.1.0\ndescription: Says hello.\nabilities: []\n");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Empty(result.Value.Abilities);
    }

    [Theory]
    [InlineData("type: reviewer", "type")]
    [InlineData("permissions:\n  read: [repo]", "permissions")]
    public void The_old_format_is_explained_not_just_rejected(string oldKey, string path)
    {
        var result = ToolManifestParser.Parse($"id: x\nversion: 1.0.0\ndescription: d\n{oldKey}\n");

        Assert.False(result.IsValid);
        var error = Assert.Single(result.Errors);
        Assert.Equal(path, error.Path);
        Assert.Contains("ADR-0008", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_run_ability_can_be_limited_to_listed_commands()
    {
        Assert.Null(ToolManifestParser.Parse(ValidManifest).Value!.Commands); // any command

        var result = ToolManifestParser.Parse(ValidManifest + "\ncommands: [git log, git blame, npm run test:unit]\n");
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(["git log", "git blame", "npm run test:unit"], result.Value.Commands);

        Assert.Contains("run ability", Problem("[git log]", "abilities: [read]"), StringComparison.Ordinal);
        Assert.Contains("at least one", Problem("[]"), StringComparison.Ordinal);
        Assert.Contains("run any other command", Problem("[bash]"), StringComparison.Ordinal);
        Assert.Contains("run any other command", Problem("[bin/sh -c]"), StringComparison.Ordinal);
        foreach (var command in new[] { "git *", "git log | sh", "git log && rm", "git log)", "git  log", " git", "git log\\nrm", "a,b", "$(x)" })
        {
            Assert.Contains("isn't a plain command", Problem($"[\"{command}\"]"), StringComparison.Ordinal);
        }

        static string Problem(string commands, string abilities = "abilities: [read, run]") =>
            Assert.Single(ToolManifestParser.Parse(ValidManifest.Replace("abilities: [read, run]", abilities) + $"\ncommands: {commands}\n").Errors).Message;
    }

    [Fact]
    public void Unknown_keys_are_errors()
    {
        var result = ToolManifestParser.Parse(ValidManifest.Replace("max_turns", "max_turn"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("max_turn", StringComparison.Ordinal));
    }

    [Fact]
    public void Unknown_enum_values_are_errors()
    {
        Assert.False(ToolManifestParser.Parse(ValidManifest.Replace("format: findings", "format: patch")).IsValid);
        Assert.False(ToolManifestParser.Parse(ValidManifest.Replace("abilities: [read, run]", "abilities: [read, deploy]")).IsValid);
    }

    [Fact]
    public void Malformed_yaml_reports_a_location()
    {
        var result = ToolManifestParser.Parse("id: [unclosed");

        Assert.False(result.IsValid);
        Assert.StartsWith("line ", result.Errors[0].Path, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_document_is_an_error()
    {
        Assert.False(ToolManifestParser.Parse("").IsValid);
    }

    [Fact]
    public void Missing_required_fields_are_all_reported()
    {
        var result = ToolManifestParser.Parse("budget:\n  max_turns: 5\n");

        var paths = result.Errors.Select(e => e.Path).ToHashSet();
        Assert.Contains("id", paths);
        Assert.Contains("version", paths);
        Assert.Contains("description", paths);
    }

    [Theory]
    [InlineData("id: security-review", "id: Security Review", "id")]
    [InlineData("version: 1.2.0", "version: \"1.2\"", "version")]
    [InlineData("version: 1.2.0", "version: v1.2.0", "version")]
    [InlineData("model: sonnet", "model: \"not a model!\"", "model")]
    [InlineData("abilities: [read, run]", "abilities: [read, read]", "abilities")]
    [InlineData("  - github:pr", "  - diff", "inputs")]
    [InlineData("  - github:pr", "  - github:secrets", "inputs")]
    [InlineData("  - github:pr", "  - change", "inputs")]
    [InlineData("schema: output.schema.json", "schema: ../shared/schema.json", "output.schema")]
    [InlineData("schema: output.schema.json", "schema: output.schema.yaml", "output.schema")]
    [InlineData("max_turns: 20", "max_turns: 0", "budget.max_turns")]
    public void Invalid_values_are_reported_at_their_path(string find, string replace, string expectedPath)
    {
        var yaml = ValidManifest.Replace(find, replace);
        Assert.NotEqual(ValidManifest, yaml);

        var result = ToolManifestParser.Parse(yaml);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == expectedPath);
    }

    [Theory]
    [InlineData("findings")]
    [InlineData("verdict")]
    [InlineData("json")]
    public void Structured_output_needs_a_schema(string format)
    {
        var yaml = ValidManifest.Replace("format: findings", $"format: {format}").Replace("  schema: output.schema.json\n", "");

        var result = ToolManifestParser.Parse(yaml);

        Assert.Contains(result.Errors, e => e.Path == "output.schema");
    }

    [Fact]
    public void Text_output_has_no_schema()
    {
        var result = ToolManifestParser.Parse(ValidManifest.Replace("format: findings", "format: text"));

        Assert.Contains(result.Errors, e => e.Path == "output.schema");
        Assert.True(ToolManifestParser.Parse(ValidManifest.Replace("format: findings", "format: text").Replace("  schema: output.schema.json\n", "")).IsValid);
    }

    [Theory]
    [InlineData("haiku")]
    [InlineData("claude-opus-5-5")]
    [InlineData("claude-opus-5-5[1m]")]
    [InlineData("us.anthropic.claude-sonnet-5-5")]
    public void Model_names_and_ids_are_accepted(string model)
    {
        Assert.True(ToolManifestParser.Parse(ValidManifest.Replace("model: sonnet", $"model: {model}")).IsValid);
    }

    [Fact]
    public void Prerelease_versions_are_allowed()
    {
        Assert.True(ToolManifestParser.Parse(ValidManifest.Replace("1.2.0", "1.3.0-rc.1")).IsValid);
    }
}
