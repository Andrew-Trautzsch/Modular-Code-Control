using Mcc.Core.Tools;

namespace Mcc.Core.Tests;

public class ToolManifestParserTests
{
    private const string ValidManifest = """
        id: security-review
        version: 1.2.0
        type: reviewer
        description: Reviews a diff for common security issues.
        inputs:
          - diff
          - repo_summary
        applies_to:
          languages: [typescript, csharp]
          paths: ["**/*"]
          risk_tags: [auth, secrets]
        output:
          schema: output.schema.json
          kind: findings
        permissions:
          read: [repo]
          outputs:
            - pr_review_comment
            - pr_summary_comment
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
        Assert.Equal(ToolType.Reviewer, m.Type);
        Assert.Equal([ToolInput.Diff, ToolInput.RepoSummary], m.Inputs);
        Assert.Equal(["auth", "secrets"], m.AppliesTo!.RiskTags);
        Assert.Equal(OutputKind.Findings, m.Output!.Kind);
        Assert.Equal([ApprovedOutput.PrReviewComment, ApprovedOutput.PrSummaryComment], m.Permissions.Outputs);
        Assert.Equal(300, m.Budget!.TimeoutSeconds);
    }

    [Fact]
    public void Minimal_manifest_gets_read_only_repo_access_by_default()
    {
        var result = ToolManifestParser.Parse("""
            id: plan-ticket
            version: 0.1.0
            type: generator
            description: Turns a ticket into a plan.
            inputs: [ticket]
            output:
              kind: artifact
            """);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(["repo"], result.Value.Permissions.Read);
        Assert.Empty(result.Value.Permissions.Outputs);
    }

    [Fact]
    public void Unknown_keys_are_errors()
    {
        var result = ToolManifestParser.Parse(ValidManifest.Replace("max_turns", "max_turn"));

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Message.Contains("max_turn", StringComparison.Ordinal));
    }

    [Fact]
    public void Write_permission_cannot_be_declared()
    {
        var result = ToolManifestParser.Parse(ValidManifest.Replace("read: [repo]", "read: [repo]\n  write: [repo]"));

        Assert.False(result.IsValid);
    }

    [Fact]
    public void Unknown_enum_value_is_an_error()
    {
        Assert.False(ToolManifestParser.Parse(ValidManifest.Replace("type: reviewer", "type: linter")).IsValid);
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
        var result = ToolManifestParser.Parse("description: x");

        var paths = result.Errors.Select(e => e.Path).ToHashSet();
        Assert.Contains("id", paths);
        Assert.Contains("version", paths);
        Assert.Contains("type", paths);
        Assert.Contains("inputs", paths);
        Assert.Contains("output", paths);
    }

    [Theory]
    [InlineData("id: security-review", "id: Security Review", "id")]
    [InlineData("version: 1.2.0", "version: \"1.2\"", "version")]
    [InlineData("version: 1.2.0", "version: v1.2.0", "version")]
    [InlineData("kind: findings", "kind: patch", "output.kind")]
    [InlineData("schema: output.schema.json", "schema: ../shared/schema.json", "output.schema")]
    [InlineData("schema: output.schema.json", "schema: output.schema.yaml", "output.schema")]
    [InlineData("read: [repo]", "read: [network]", "permissions.read")]
    [InlineData("max_turns: 20", "max_turns: 0", "budget.max_turns")]
    [InlineData("  - repo_summary", "  - diff", "inputs")]
    public void Invalid_values_are_reported_at_their_path(string find, string replace, string expectedPath)
    {
        var yaml = ValidManifest.Replace(find, replace);
        Assert.NotEqual(ValidManifest, yaml);

        var result = ToolManifestParser.Parse(yaml);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == expectedPath);
    }

    [Fact]
    public void Reviewer_without_output_schema_is_invalid()
    {
        var result = ToolManifestParser.Parse(ValidManifest.Replace("  schema: output.schema.json", ""));

        Assert.Contains(result.Errors, e => e.Path == "output.schema");
    }

    [Fact]
    public void Prerelease_versions_are_allowed()
    {
        Assert.True(ToolManifestParser.Parse(ValidManifest.Replace("1.2.0", "1.3.0-rc.1")).IsValid);
    }
}
