using Mcc.Core.Instances;

namespace Mcc.Core.Tests;

public class InstanceConfigParserTests
{
    private const string ValidConfig = """
        name: pr-review
        modes: [repo, local]
        triggers:
          repo:
            pull_request: [opened, synchronize]
          local: [manual]
        adapter: claude-code
        model: default
        selection: all
        stages:
          - name: review
            parallel: true
            tools:
              - id: security-review
                version: "^1.2.0"
              - id: migration-check
                version: "1.0.0"
                when:
                  paths_changed: ["**/migrations/**"]
          - name: gate
            tools:
              - id: release-gate
                version: "2.x"
        outputs:
          - pr_review_comment
          - commit_status
        budget:
          max_cost_usd: 2.00
        shadow:
          - live: security-review@1.2.0
            candidate: security-review@1.3.0-rc.1
        """;

    [Fact]
    public void Parses_a_valid_config()
    {
        var result = InstanceConfigParser.Parse(ValidConfig);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var c = result.Value;
        Assert.Equal("pr-review", c.Name);
        Assert.Equal([RunMode.Repo, RunMode.Local], c.Modes);
        Assert.Equal(["opened", "synchronize"], c.Triggers!.Repo!.PullRequest);
        Assert.Equal([LocalTrigger.Manual], c.Triggers.Local);
        Assert.Equal(2, c.Stages.Count);
        Assert.True(c.Stages[0].Parallel);
        Assert.False(c.Stages[1].Parallel);
        Assert.Equal(["**/migrations/**"], c.Stages[0].Tools[1].When!.PathsChanged);
        Assert.Equal(2.00m, c.Budget!.MaxCostUsd);
        Assert.Equal("security-review@1.3.0-rc.1", c.Shadow[0].Candidate);
    }

    [Fact]
    public void Minimal_config_uses_defaults()
    {
        var result = InstanceConfigParser.Parse("""
            name: quick
            modes: [local]
            adapter: claude-code
            stages:
              - name: review
                tools:
                  - id: security-review
                    version: 1.0.0
            """);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(SelectionMode.All, result.Value.Selection);
        Assert.Equal("default", result.Value.Model);
        Assert.Empty(result.Value.Outputs);
        Assert.Empty(result.Value.Shadow);
    }

    [Theory]
    [InlineData("name: pr-review", "name: PR Review", "name")]
    [InlineData("modes: [repo, local]", "modes: []", "modes")]
    [InlineData("modes: [repo, local]", "modes: [repo, repo]", "modes")]
    [InlineData("adapter: claude-code", "adapter: \"\"", "adapter")]
    [InlineData("[opened, synchronize]", "[opened, merged]", "triggers.repo.pull_request")]
    [InlineData("version: \"^1.2.0\"", "version: \"latest\"", "stages[0].tools[0].version")]
    [InlineData("version: \"^1.2.0\"", "version: \"\"", "stages[0].tools[0].version")]
    [InlineData("id: migration-check", "id: security-review", "stages[0].tools")]
    [InlineData("name: gate", "name: review", "stages")]
    [InlineData("max_cost_usd: 2.00", "max_cost_usd: 0", "budget.max_cost_usd")]
    [InlineData("live: security-review@1.2.0", "live: security-review", "shadow[0].live")]
    [InlineData("live: security-review@1.2.0", "live: release-gate@2.0.0", "shadow[0]")]
    [InlineData("security-review@", "other-tool@", "shadow[0].live")] // shadowed tool isn't used in any stage
    public void Invalid_values_are_reported_at_their_path(string find, string replace, string expectedPath)
    {
        var yaml = ValidConfig.Replace(find, replace);
        Assert.NotEqual(ValidConfig, yaml);

        var result = InstanceConfigParser.Parse(yaml);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == expectedPath);
    }

    [Fact]
    public void Stage_without_tools_is_invalid()
    {
        var result = InstanceConfigParser.Parse("""
            name: x
            modes: [local]
            adapter: claude-code
            stages:
              - name: review
                tools: []
            """);

        Assert.Contains(result.Errors, e => e.Path == "stages[0].tools");
    }

    [Fact]
    public void Config_without_stages_is_invalid()
    {
        var result = InstanceConfigParser.Parse("name: x\nmodes: [local]\nadapter: claude-code");

        Assert.Contains(result.Errors, e => e.Path == "stages");
    }

    [Fact]
    public void Unknown_keys_are_errors()
    {
        Assert.False(InstanceConfigParser.Parse(ValidConfig.Replace("parallel: true", "paralel: true")).IsValid);
    }
}
