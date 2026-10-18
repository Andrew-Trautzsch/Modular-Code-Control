using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Mcc.Core.Serialization;

namespace Mcc.Core.Findings;

/// <summary>
/// Gives the same issue the same ID across commits, tool runs, and tools, so analytics can tell whether a
/// finding was fixed, whether another tool also reported it, and whether a new tool version still catches it.
/// </summary>
/// <remarks>
/// Version 1 hashes three things: the file path (forward slashes), the category <em>family</em> (so two tools
/// that name the sub-category differently still match), and the flagged code with whitespace normalized.
/// Line numbers are deliberately excluded so the fingerprint survives code moving up or down.
/// Known limits: a different line range around the same bug, or a renamed file, gives a different
/// fingerprint. Analytics fall back to overlapping lines + category family for those.
/// Any change to this algorithm must bump <see cref="CurrentVersion"/>.
/// </remarks>
public static partial class Fingerprint
{
    public const int CurrentVersion = 1;

    // Unit separator: can't appear in paths or normalized code, so fields can't run into each other.
    private const char FieldSeparator = '\u001F';

    /// <summary>Computes a fingerprint from the flagged code, as returned by <see cref="ExtractSnippet"/>.</summary>
    /// <returns>A 64-character lowercase hex SHA-256 hash.</returns>
    public static string Compute(string filePath, CategoryFamily family, string snippet)
    {
        var input = string.Join(FieldSeparator,
            $"v{CurrentVersion}",
            NormalizePath(filePath),
            family.ToSnakeCase(),
            NormalizeSnippet(snippet));

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(input)));
    }

    /// <summary>Reads the flagged lines from the file and computes the fingerprint in one step.</summary>
    public static string Compute(string filePath, CategoryFamily family, string fileText, int lineStart, int lineEnd) =>
        Compute(filePath, family, ExtractSnippet(fileText, lineStart, lineEnd));

    /// <summary>Forward slashes, no leading <c>./</c>, trimmed. Case is kept: paths are case-sensitive on Linux.</summary>
    public static string NormalizePath(string path)
    {
        var normalized = path.Trim().Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized;
    }

    /// <summary>
    /// Trims each line, collapses runs of spaces and tabs to one space, drops blank lines, and joins with
    /// <c>\n</c>. Re-indenting code or switching between CRLF and LF doesn't change the result.
    /// </summary>
    public static string NormalizeSnippet(string snippet)
    {
        var lines = snippet
            .Split('\n')
            .Select(line => WhitespaceRegex().Replace(line.Trim(), " "))
            .Where(line => line.Length > 0);

        return string.Join('\n', lines);
    }

    /// <summary>
    /// Returns lines <paramref name="lineStart"/> to <paramref name="lineEnd"/> (1-based, inclusive) of the file.
    /// A range running past the end of the file is cut off; a range starting past the end gives an empty string.
    /// </summary>
    public static string ExtractSnippet(string fileText, int lineStart, int lineEnd)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(lineStart, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(lineEnd, lineStart);

        var lines = fileText.Replace("\r\n", "\n").Split('\n');
        if (lineStart > lines.Length)
        {
            return "";
        }

        var end = Math.Min(lineEnd, lines.Length);
        return string.Join('\n', lines[(lineStart - 1)..end]);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
