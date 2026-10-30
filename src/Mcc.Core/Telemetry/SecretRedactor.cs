using System.Text.RegularExpressions;

namespace Mcc.Core.Telemetry;

/// <summary>
/// Removes obvious secrets from text before it is recorded: private keys, cloud and platform tokens, and values
/// assigned to secret-looking names. Replacements read <c>[REDACTED:kind]</c>.
/// </summary>
/// <remarks>
/// Best effort by design: it catches well-known formats and common assignments, not every possible secret. Patterns
/// avoid matching hex hashes (commit SHAs, fingerprints, content hashes) and IDs, which telemetry relies on.
/// </remarks>
public static partial class SecretRedactor
{
    private static readonly (Regex Pattern, string Kind)[] Whole =
    [
        (PrivateKeyRegex(), "private-key"),
        (AnthropicKeyRegex(), "anthropic-key"),
        (OpenAiKeyRegex(), "openai-key"),
        (GitHubTokenRegex(), "github-token"),
        (AwsAccessKeyRegex(), "aws-key"),
        (GoogleApiKeyRegex(), "google-key"),
        (SlackTokenRegex(), "slack-token"),
        (StripeKeyRegex(), "stripe-key"),
        (JwtRegex(), "jwt"),
    ];

    /// <summary>Returns <paramref name="text"/> with secrets replaced. Null and empty pass through.</summary>
    public static string? Redact(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        foreach (var (pattern, kind) in Whole)
        {
            text = pattern.Replace(text, $"[REDACTED:{kind}]");
        }

        // Keep the name, hide the value: `password=hunter2` becomes `password=[REDACTED:secret]`.
        // The prefix includes any opening quote; the closing quote isn't part of the match, so it stays in place.
        text = AssignmentRegex().Replace(text, m => $"{m.Groups["prefix"].Value}[REDACTED:secret]");
        text = UrlCredentialsRegex().Replace(text, m => $"{m.Groups["scheme"].Value}{m.Groups["user"].Value}:[REDACTED:secret]@");
        return text;
    }

    public static IReadOnlyList<string> Redact(IReadOnlyList<string> texts) => [.. texts.Select(t => Redact(t)!)];

    [GeneratedRegex(@"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z0-9 ]*PRIVATE KEY-----|$)")]
    private static partial Regex PrivateKeyRegex();

    [GeneratedRegex(@"\bsk-ant-[A-Za-z0-9_\-]{20,}")]
    private static partial Regex AnthropicKeyRegex();

    [GeneratedRegex(@"\bsk-(?:proj-|svcacct-)?[A-Za-z0-9_\-]{32,}")]
    private static partial Regex OpenAiKeyRegex();

    [GeneratedRegex(@"\b(?:gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{40,})")]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"\b(?:AKIA|ASIA)[0-9A-Z]{16}\b")]
    private static partial Regex AwsAccessKeyRegex();

    [GeneratedRegex(@"\bAIza[0-9A-Za-z_\-]{35}\b")]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"\bxox[abprs]-[A-Za-z0-9\-]{10,}")]
    private static partial Regex SlackTokenRegex();

    [GeneratedRegex(@"\b(?:sk|rk)_live_[0-9A-Za-z]{24,}")]
    private static partial Regex StripeKeyRegex();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_\-]{10,}\.eyJ[A-Za-z0-9_\-]{10,}\.[A-Za-z0-9_\-]{10,}")]
    private static partial Regex JwtRegex();

    /// <summary>
    /// <c>name = value</c> / <c>name: "value"</c> where the name looks secret and the value is at least 6 characters.
    /// Skipped: already-redacted values, references like <c>${API_KEY}</c>, and code such as <c>getToken()</c>
    /// (values containing brackets or parentheses aren't secrets).
    /// </summary>
    [GeneratedRegex(
        @"(?<prefix>\b(?i:password|passwd|pwd|secret|client[_\-]?secret|api[_\-]?key|apikey|access[_\-]?key|auth[_\-]?token|access[_\-]?token|private[_\-]?key|token)\b\s*[:=]\s*[""'`]?)(?!\[REDACTED|\$)(?<value>(?>[^\s""'`;,()\[\]{}<>]{6,}))(?![(\[{<])")]
    private static partial Regex AssignmentRegex();

    [GeneratedRegex(@"(?<scheme>\b[a-zA-Z][a-zA-Z0-9+.\-]*://)(?<user>[^:/@\s]+):(?!\[REDACTED)[^@/\s]+@")]
    private static partial Regex UrlCredentialsRegex();
}
