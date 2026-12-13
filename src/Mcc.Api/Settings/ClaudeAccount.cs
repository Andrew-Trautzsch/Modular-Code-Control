using Mcc.Adapters;
using Mcc.Adapters.ClaudeCode;
using Mcc.Api.Tools;
using Mcc.Core;
using Mcc.Core.Validation;

namespace Mcc.Api.Settings;

public enum ClaudeCredentialKind
{
    /// <summary>A long-lived token from <c>claude setup-token</c>: uses that account's Claude subscription.</summary>
    OauthToken,

    /// <summary>An Anthropic API key: billed per use to its Console organization.</summary>
    ApiKey,
}

/// <summary>The Claude account runs started by the dashboard use, instead of whatever Claude Code is logged into here.</summary>
public sealed record ClaudeCredential(ClaudeCredentialKind Kind, string Value)
{
    public const string OauthTokenVariable = "CLAUDE_CODE_OAUTH_TOKEN";
    public const string ApiKeyVariable = "ANTHROPIC_API_KEY";

    /// <summary>Reads a pasted token or key. Tokens from <c>claude setup-token</c> start <c>sk-ant-oat</c>, API keys <c>sk-ant-api</c>.</summary>
    public static ClaudeCredential? Parse(string? text, out string? error)
    {
        var value = text?.Trim() ?? "";
        error = null;
        if (value.Length == 0)
        {
            error = "paste a token from `claude setup-token` or an Anthropic API key";
            return null;
        }

        if (value.Length > 500 || value.Any(char.IsWhiteSpace))
        {
            error = "that doesn't look like a single token (it's too long or has spaces in it)";
            return null;
        }

        if (value.StartsWith("sk-ant-oat", StringComparison.Ordinal))
        {
            return new ClaudeCredential(ClaudeCredentialKind.OauthToken, value);
        }

        if (value.StartsWith("sk-ant-api", StringComparison.Ordinal))
        {
            return new ClaudeCredential(ClaudeCredentialKind.ApiKey, value);
        }

        error = "expected a token from `claude setup-token` (starts with sk-ant-oat) or an API key (starts with sk-ant-api)";
        return null;
    }

    /// <summary>
    /// Claude Code options that use this credential and nothing else: the credential in its environment variable, the
    /// other kind's variable removed, and Claude Code's configuration in <paramref name="configDirectory"/>, a folder of
    /// MCC's own, so the login of whoever uses this machine (their personal account, say) can't be picked up instead.
    /// </summary>
    public ClaudeCodeOptions ToOptions(string configDirectory)
    {
        var (use, hide) = Kind == ClaudeCredentialKind.OauthToken ? (OauthTokenVariable, ApiKeyVariable) : (ApiKeyVariable, OauthTokenVariable);
        return new ClaudeCodeOptions
        {
            Environment = new Dictionary<string, string> { [use] = Value, ["CLAUDE_CONFIG_DIR"] = configDirectory },
            HiddenVariables = [.. ClaudeCodeOptions.DefaultHiddenVariables, hide],
        };
    }

    public override string ToString() => $"{Kind} {SettingsStore.HintFor(Value)}"; // never the value itself
}

/// <param name="Kind">Null when no credential is set: runs use the Claude Code login on this machine.</param>
public sealed record ClaudeSettings(bool Configured, ClaudeCredentialKind? Kind, string? Hint, string? Label, DateTimeOffset? UpdatedAt);

public sealed record SaveClaudeCredentialRequest(string Token, string? Label = null);

/// <summary>Result of a one-message test of the stored credential.</summary>
public sealed record ClaudeCheckResponse(bool Ok, string? Model, long DurationMs, decimal? CostUsd, string? Error);

/// <summary>Sends one tiny request with a credential, to show whether it works. Behind an interface so tests don't call Claude.</summary>
public interface IClaudeCheck
{
    Task<ClaudeCheckResponse> CheckAsync(ClaudeCredential credential, CancellationToken ct);
}

/// <summary>Checks a credential with a real Claude Code call: one turn, no files, a one-word answer.</summary>
public sealed class ClaudeCodeCheck(ClaudeAccountOptions options) : IClaudeCheck
{
    public async Task<ClaudeCheckResponse> CheckAsync(ClaudeCredential credential, CancellationToken ct)
    {
        var workingDirectory = Directory.CreateTempSubdirectory("mcc-claude-check-");
        try
        {
            var adapter = new ClaudeCodeAdapter(credential.ToOptions(options.EnsureConfigDirectory()));
            var result = await adapter.RunAsync(new AgentRequest
            {
                ToolId = "mcc-account-check",
                Instructions = "This is a connection check from MCC. Do not use any tools. Reply with only the word OK.",
                Input = "Reply with OK.",
                WorkingDirectory = workingDirectory.FullName,
                MaxTurns = 1,
                Timeout = TimeSpan.FromSeconds(90),
            }, ct);

            var ok = result.ExitStatus == ToolExitStatus.Ok;
            return new ClaudeCheckResponse(ok, result.Model, result.DurationMs, result.Usage?.CostUsd,
                ok ? null : result.Error ?? "Claude Code didn't answer");
        }
        finally
        {
            try
            {
                workingDirectory.Delete(recursive: true);
            }
            catch (IOException)
            {
                // A temp folder; leaving it is harmless.
            }
        }
    }
}

/// <summary>Where Claude Code keeps its configuration when it runs with the dashboard's account (<c>Claude:ConfigDirectory</c>).</summary>
public sealed class ClaudeAccountOptions(IConfiguration configuration)
{
    public string ConfigDirectory { get; } = configuration["Claude:ConfigDirectory"] is { Length: > 0 } dir
        ? dir
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MCC", "claude-app-account");

    public string EnsureConfigDirectory() => Directory.CreateDirectory(ConfigDirectory).FullName;
}

/// <summary>The dashboard's Claude account: stored encrypted, never sent back, checked on request.</summary>
public sealed class ClaudeAccount(SettingsStore store, IClaudeCheck check)
{
    public const int MaxLabelLength = 60;

    public async Task<ClaudeSettings> GetAsync(CancellationToken ct)
    {
        var setting = await store.FindAsync(SettingKeys.ClaudeCredential, ct);
        if (setting is null)
        {
            return new ClaudeSettings(false, null, null, null, null);
        }

        var kind = setting.Hint?.StartsWith("sk-ant-api", StringComparison.Ordinal) == true ? ClaudeCredentialKind.ApiKey : ClaudeCredentialKind.OauthToken;
        return new ClaudeSettings(true, kind, setting.Hint, setting.Label, setting.UpdatedAt);
    }

    public async Task<ClaudeSettings> SaveAsync(SaveClaudeCredentialRequest request, CancellationToken ct)
    {
        var credential = ClaudeCredential.Parse(request.Token, out var error)
            ?? throw new PublishException("that isn't a Claude token or API key", [new ValidationError("token", error!)]);
        var label = string.IsNullOrWhiteSpace(request.Label) ? null : request.Label.Trim();
        if (label?.Length > MaxLabelLength)
        {
            throw new PublishException("the label is too long", [new ValidationError("label", $"at most {MaxLabelLength} characters")]);
        }

        await store.SetAsync(SettingKeys.ClaudeCredential, credential.Value, secret: true, hint: SettingsStore.HintFor(credential.Value), label: label, ct: ct);
        return await GetAsync(ct);
    }

    public Task<bool> RemoveAsync(CancellationToken ct) => store.RemoveAsync(SettingKeys.ClaudeCredential, ct);

    /// <summary>The stored credential, for runs the dashboard starts. Null: use the Claude Code login on this machine.</summary>
    public async Task<ClaudeCredential?> GetCredentialAsync(CancellationToken ct) =>
        await store.GetValueAsync(SettingKeys.ClaudeCredential, ct) is { } value ? ClaudeCredential.Parse(value, out _) : null;

    public async Task<ClaudeCheckResponse> CheckAsync(CancellationToken ct)
    {
        var credential = await GetCredentialAsync(ct)
            ?? throw PublishException.NotFound("no Claude account is set (or it can't be decrypted on this machine); save one first");
        return await check.CheckAsync(credential, ct);
    }
}
