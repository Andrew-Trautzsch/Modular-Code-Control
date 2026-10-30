using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Mcc.Core.Findings;
using Mcc.Core.Telemetry;

namespace Mcc.GitHub;

/// <summary>
/// Writes MCC's PR comments. Every comment carries a hidden marker so MCC can find its own comments on later pushes
/// (to avoid posting the same finding twice) and outcome tracking can link a comment back to its finding.
/// </summary>
/// <remarks>
/// Finding text comes from an agent reading untrusted code, so it is defused before posting: @mentions can't notify
/// anyone, and text that looks like an MCC marker can't be planted to hide a real comment.
/// </remarks>
internal static partial class CommentFormatter
{
    private const int MaxCommentLength = 60_000; // GitHub's limit is 65,536

    public static string Marker(Finding finding) => $"<!-- mcc:finding id={finding.FindingId} fp={finding.Fingerprint} -->";

    public static string SummaryMarker(string instance) => $"<!-- mcc:summary instance={instance} -->";

    /// <summary>The fingerprint in an MCC finding comment, or null if the comment isn't one.</summary>
    public static string? FingerprintOf(string? body) =>
        body is not null && FindingMarkerRegex().Match(body) is { Success: true } m ? m.Groups["fp"].Value : null;

    public static bool IsSummaryOf(string? body, string instance) =>
        body is not null && body.Contains(SummaryMarker(instance), StringComparison.Ordinal);

    public static string Inline(Finding f, string? fix)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"**{Label(f.Severity)}** · `{f.Category}` · {Safe(f.Title)}");
        sb.AppendLine();
        sb.AppendLine(Safe(f.Message));
        if (!string.IsNullOrWhiteSpace(fix))
        {
            sb.AppendLine();
            sb.AppendLine($"**Suggested fix:** {Safe(fix)}");
        }

        sb.AppendLine();
        sb.AppendLine($"<sub>MCC · {f.ToolId} {f.ToolVersion} · confidence {f.Confidence.ToString("0.00", CultureInfo.InvariantCulture)}</sub>");
        sb.Append(Marker(f));
        return Limit(sb.ToString());
    }

    public static string Summary(string instance, IReadOnlyList<Finding> findings, string headSha)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"### MCC review: {findings.Count} finding{(findings.Count == 1 ? "" : "s")} outside the changed lines");
        sb.AppendLine();
        sb.AppendLine($"These are in code this PR doesn't change (or couldn't be attached to a line), as of `{headSha[..Math.Min(7, headSha.Length)]}`.");
        sb.AppendLine();
        foreach (var f in findings)
        {
            var lines = f.LineEnd > f.LineStart ? $"{f.LineStart}-{f.LineEnd}" : $"{f.LineStart}";
            sb.AppendLine($"- **{Label(f.Severity)}** `{f.File}:{lines}` · `{f.Category}` · {Safe(f.Title)}");
            sb.AppendLine($"  {Safe(f.Message).Replace("\n", "\n  ", StringComparison.Ordinal)}");
            sb.AppendLine($"  <sub>{f.ToolId} {f.ToolVersion} · confidence {f.Confidence.ToString("0.00", CultureInfo.InvariantCulture)}</sub> {Marker(f)}");
        }

        sb.AppendLine();
        sb.Append(SummaryMarker(instance));
        return Limit(sb.ToString());
    }

    public static string ReviewBody(int count) =>
        $"MCC found {count} issue{(count == 1 ? "" : "s")} in the changed lines.";

    private static string Label(Severity severity) => severity.ToString().ToUpperInvariant();

    /// <summary>Breaks @mentions and HTML comments so agent text can't ping people or forge MCC markers.</summary>
    internal static string Safe(string text)
    {
        var redacted = SecretRedactor.Redact(text) ?? "";
        return MentionRegex().Replace(redacted.Replace("<!--", "&lt;!--", StringComparison.Ordinal), "@​${name}");
    }

    private static string Limit(string body) =>
        body.Length <= MaxCommentLength ? body : body[..MaxCommentLength] + "\n\n…(truncated)";

    [GeneratedRegex(@"<!-- mcc:finding id=(?<id>[0-9a-f\-]{36}) fp=(?<fp>[0-9a-f]{1,64}) -->")]
    private static partial Regex FindingMarkerRegex();

    [GeneratedRegex(@"(?<![\w`])@(?<name>[A-Za-z0-9][A-Za-z0-9\-/]*)")]
    private static partial Regex MentionRegex();
}
