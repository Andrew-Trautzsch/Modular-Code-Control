using System.Security.Cryptography;
using System.Text;

namespace Mcc.Core.Tools;

/// <summary>One file inside a tool package.</summary>
/// <param name="RelativePath">Path relative to the tool's directory, either slash direction.</param>
public sealed record ToolFile(string RelativePath, byte[] Content);

/// <summary>
/// Identifies the exact contents of a tool package. Two snapshots with the same version string but different
/// contents get different hashes, so results are never attributed to the wrong instructions.
/// </summary>
/// <remarks>
/// Version 1 hashes every included file, sorted by path, as <c>path \n length \n content \n</c> after a
/// <c>mcc-tool-v1\n</c> header. Text files are normalized first (UTF-8 BOM removed, CRLF → LF) so the same tool
/// hashes the same on Windows and Linux; files containing a NUL byte are treated as binary and hashed as-is.
/// Any change to this algorithm must change the header.
/// </remarks>
public static class ToolContentHash
{
    private static readonly byte[] Header = "mcc-tool-v1\n"u8.ToArray();
    private static readonly byte[] Utf8Bom = [0xEF, 0xBB, 0xBF];
    private static readonly HashSet<string> IgnoredFileNames = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "desktop.ini" };

    /// <returns>A 64-character lowercase hex SHA-256 hash.</returns>
    public static string Compute(IEnumerable<ToolFile> files)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(Header);

        var sorted = files
            .Select(f => (Path: NormalizePath(f.RelativePath), f.Content))
            .OrderBy(f => f.Path, StringComparer.Ordinal);

        foreach (var (path, content) in sorted)
        {
            var normalized = NormalizeContent(content);
            hash.AppendData(Encoding.UTF8.GetBytes($"{path}\n{normalized.Length}\n"));
            hash.AppendData(normalized);
            hash.AppendData("\n"u8);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }

    /// <summary>
    /// Whether a file belongs in the package. Hidden files and folders (starting with <c>.</c>) and OS clutter
    /// such as <c>Thumbs.db</c> are left out, so they can't change the hash.
    /// </summary>
    public static bool IsIncluded(string relativePath)
    {
        var segments = NormalizePath(relativePath).Split('/');
        return !segments.Any(s => s.StartsWith('.')) && !IgnoredFileNames.Contains(segments[^1]);
    }

    public static string NormalizePath(string relativePath) => relativePath.Replace('\\', '/').TrimStart('/');

    /// <summary>Removes a UTF-8 BOM and converts CRLF to LF, unless the file looks binary.</summary>
    public static byte[] NormalizeContent(byte[] content)
    {
        if (Array.IndexOf(content, (byte)0) >= 0)
        {
            return content;
        }

        var span = content.AsSpan();
        if (span.StartsWith(Utf8Bom))
        {
            span = span[Utf8Bom.Length..];
        }

        var result = new List<byte>(span.Length);
        for (var i = 0; i < span.Length; i++)
        {
            if (span[i] == '\r' && i + 1 < span.Length && span[i + 1] == '\n')
            {
                continue;
            }

            result.Add(span[i]);
        }

        return [.. result];
    }
}
