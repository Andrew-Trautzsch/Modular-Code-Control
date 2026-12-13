using Mcc.Core.Tools;

namespace Mcc.Api.Tests;

/// <summary>Tool packages for tests, built from the repository's own tools.</summary>
internal static class TestTools
{
    public static readonly string ToolsDir = Path.Combine(FindRepoRoot(), "tools");

    public static string UniqueId(string prefix) => $"{prefix}-{Guid.NewGuid().ToString("N")[..8]}";

    /// <summary>The repository's security-review tool, renamed and re-versioned, optionally with extra instructions.</summary>
    public static PublishToolRequest Package(string toolId, string version, string extraInstructions = "")
    {
        var dir = Path.Combine(ToolsDir, "security-review");
        var files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(path =>
        {
            var relative = Path.GetRelativePath(dir, path).Replace('\\', '/');
            var text = File.ReadAllText(path);
            text = relative switch
            {
                "tool.yaml" => text.Replace("id: security-review", $"id: {toolId}", StringComparison.Ordinal)
                    .ReplaceVersionLine(version),
                "SKILL.md" => text.Replace("name: security-review", $"name: {toolId}", StringComparison.Ordinal) + extraInstructions,
                _ => text,
            };
            return new ToolFileDto(relative, text);
        });
        return new PublishToolRequest([.. files]);
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MCC.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("could not find the repository root (MCC.slnx)");
    }
}

internal static class ManifestText
{
    /// <summary>Replaces the top-level <c>version:</c> line, whatever version the repository's tool is at.</summary>
    public static string ReplaceVersionLine(this string manifest, string version) =>
        System.Text.RegularExpressions.Regex.Replace(manifest, "(?m)^version: .*$", $"version: {version}");
}
