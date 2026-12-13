using Mcc.Adapters.ClaudeCode;
using Mcc.Api.Settings;

namespace Mcc.Api.Tests;

/// <summary>How a stored Claude credential becomes Claude Code's environment, without touching the machine's own login.</summary>
public sealed class ClaudeCredentialTests
{
    [Theory]
    [InlineData("sk-ant-oat01-abcdefghijklmnop", ClaudeCredentialKind.OauthToken)]
    [InlineData("sk-ant-api03-abcdefghijklmnop", ClaudeCredentialKind.ApiKey)]
    public void Recognizes_tokens_and_api_keys(string text, ClaudeCredentialKind kind)
    {
        var credential = ClaudeCredential.Parse(text, out var error);

        Assert.Null(error);
        Assert.Equal(kind, credential!.Kind);
    }

    [Fact]
    public void A_setup_token_runs_with_only_that_token_and_mccs_own_config_folder()
    {
        var options = new ClaudeCredential(ClaudeCredentialKind.OauthToken, "sk-ant-oat01-secret").ToOptions(@"C:\mcc\claude-app-account");

        var env = options.ProcessEnvironment();

        Assert.Equal("sk-ant-oat01-secret", env["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.Equal(@"C:\mcc\claude-app-account", env["CLAUDE_CONFIG_DIR"]);
        Assert.True(env.ContainsKey("ANTHROPIC_API_KEY") && env["ANTHROPIC_API_KEY"] is null); // removed, so it can't win
        Assert.True(env.ContainsKey("GITHUB_TOKEN") && env["GITHUB_TOKEN"] is null); // MCC's own secrets stay hidden
    }

    [Fact]
    public void An_api_key_hides_any_oauth_token()
    {
        var env = new ClaudeCredential(ClaudeCredentialKind.ApiKey, "sk-ant-api03-secret").ToOptions("dir").ProcessEnvironment();

        Assert.Equal("sk-ant-api03-secret", env["ANTHROPIC_API_KEY"]);
        Assert.Null(env["CLAUDE_CODE_OAUTH_TOKEN"]);
        Assert.Equal(ClaudeCodeOptions.DefaultHiddenVariables.Count + 1, env.Count(e => e.Value is null));
    }

    [Fact]
    public void Never_prints_the_secret()
    {
        var credential = new ClaudeCredential(ClaudeCredentialKind.OauthToken, "sk-ant-oat01-verysecretvalue-7x9z");

        Assert.DoesNotContain("verysecret", credential.ToString(), StringComparison.Ordinal);
        Assert.Equal("sk-ant-oat…7x9z", SettingsStore.HintFor(credential.Value));
    }
}
