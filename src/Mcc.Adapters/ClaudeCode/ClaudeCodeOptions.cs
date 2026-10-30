namespace Mcc.Adapters.ClaudeCode;

public sealed record ClaudeCodeOptions
{
    /// <summary>Full path to the <c>claude</c> executable. When null it is looked up (see <see cref="ClaudeExecutable"/>).</summary>
    public string? ExecutablePath { get; init; }

    /// <summary>Used when the request doesn't set a timeout.</summary>
    public TimeSpan DefaultTimeout { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Extra environment variables for the <c>claude</c> process only, e.g. <c>CLAUDE_CODE_OAUTH_TOKEN</c> in CI.
    /// By default Claude Code uses whatever account it is logged into (a subscription login works).
    /// </summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Variables removed from the <c>claude</c> process's environment: credentials MCC itself needs (to post to GitHub,
    /// to upload telemetry) that the agent never should. The agent has no shell to read them anyway; this keeps it so.
    /// Claude Code's own credentials (<c>CLAUDE_CODE_OAUTH_TOKEN</c>, <c>ANTHROPIC_API_KEY</c>) are deliberately kept.
    /// </summary>
    public IReadOnlyCollection<string> HiddenVariables { get; init; } = DefaultHiddenVariables;

    public static readonly IReadOnlyCollection<string> DefaultHiddenVariables =
    [
        "GITHUB_TOKEN",
        "GH_TOKEN",
        "MCC_API_TOKEN",
        "ACTIONS_RUNTIME_TOKEN",
        "ACTIONS_ID_TOKEN_REQUEST_TOKEN",
        "ACTIONS_ID_TOKEN_REQUEST_URL",
    ];

    /// <summary>The environment changes for the <c>claude</c> process: <see cref="Environment"/> added, <see cref="HiddenVariables"/> removed.</summary>
    public IReadOnlyDictionary<string, string?> ProcessEnvironment()
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in HiddenVariables)
        {
            env[name] = null;
        }

        foreach (var (key, value) in Environment)
        {
            env[key] = value;
        }

        return env;
    }
}
