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
}
