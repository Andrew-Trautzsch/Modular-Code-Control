using System.Text;
using System.Text.RegularExpressions;

namespace Mcc.Runner.Git;

/// <summary>A line range on the new side of a diff, 1-based and inclusive.</summary>
public readonly record struct LineRange(int Start, int End)
{
    public bool Overlaps(int start, int end) => start <= End && end >= Start;
}

/// <summary>One file's hunks in a diff, keyed by its path on the new side.</summary>
public sealed record FileHunks(string Path, IReadOnlyList<LineRange> Hunks);

/// <summary>
/// Reads hunk ranges out of <c>git diff</c> output (with <c>a/</c> and <c>b/</c> prefixes). A hunk's new-side range
/// includes its context lines, matching the lines GitHub accepts review comments on.
/// </summary>
public static partial class DiffParser
{
    public static IReadOnlyList<FileHunks> Parse(string diff)
    {
        var files = new List<FileHunks>();
        string? currentPath = null;
        List<LineRange>? currentHunks = null;

        foreach (var rawLine in diff.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');

            if (line.StartsWith("diff --git ", StringComparison.Ordinal))
            {
                Flush();
                currentPath = null;
                continue;
            }

            if (line.StartsWith("+++ ", StringComparison.Ordinal))
            {
                // Git ends the path with a tab when it contains spaces.
                var target = line[4..].TrimEnd('	');
                currentPath = target == "/dev/null" ? null : StripPrefix(Unquote(target), "b/");
                currentHunks = [];
                continue;
            }

            var match = HunkHeaderRegex().Match(line);
            if (match.Success && currentHunks is not null)
            {
                var start = int.Parse(match.Groups["start"].Value, System.Globalization.CultureInfo.InvariantCulture);
                var count = match.Groups["count"].Success
                    ? int.Parse(match.Groups["count"].Value, System.Globalization.CultureInfo.InvariantCulture)
                    : 1;

                // A pure deletion has no new lines; anchor it to the line where the removed code used to be.
                currentHunks.Add(count == 0
                    ? new LineRange(Math.Max(start, 1), Math.Max(start, 1))
                    : new LineRange(start, start + count - 1));
            }
        }

        Flush();
        return files;

        void Flush()
        {
            if (currentPath is not null && currentHunks is not null)
            {
                files.Add(new FileHunks(currentPath, currentHunks));
            }

            currentHunks = null;
        }
    }

    private static string StripPrefix(string path, string prefix) =>
        path.StartsWith(prefix, StringComparison.Ordinal) ? path[prefix.Length..] : path;

    /// <summary>Git wraps paths with unusual characters in C-style quotes, e.g. <c>"b/tab\there.txt"</c>.</summary>
    internal static string Unquote(string path)
    {
        if (path.Length < 2 || path[0] != '"' || path[^1] != '"')
        {
            return path;
        }

        var bytes = new List<byte>();
        var inner = path[1..^1];
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] != '\\' || i + 1 >= inner.Length)
            {
                bytes.AddRange(Encoding.UTF8.GetBytes(inner[i].ToString()));
                continue;
            }

            var next = inner[++i];
            switch (next)
            {
                case 't': bytes.Add((byte)'\t'); break;
                case 'n': bytes.Add((byte)'\n'); break;
                case '"': bytes.Add((byte)'"'); break;
                case '\\': bytes.Add((byte)'\\'); break;
                case >= '0' and <= '7' when i + 2 < inner.Length:
                    bytes.Add(Convert.ToByte(inner.Substring(i, 3), 8));
                    i += 2;
                    break;
                default: bytes.AddRange(Encoding.UTF8.GetBytes(next.ToString())); break;
            }
        }

        return Encoding.UTF8.GetString([.. bytes]);
    }

    [GeneratedRegex(@"^@@ -\d+(?:,\d+)? \+(?<start>\d+)(?:,(?<count>\d+))? @@")]
    private static partial Regex HunkHeaderRegex();
}
