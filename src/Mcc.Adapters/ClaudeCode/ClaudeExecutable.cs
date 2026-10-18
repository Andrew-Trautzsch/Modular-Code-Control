namespace Mcc.Adapters.ClaudeCode;

/// <summary>Finds the Claude Code executable.</summary>
public static class ClaudeExecutable
{
    /// <summary>
    /// Looks on PATH first, then in the native installer's default location (<c>~/.local/bin</c>), which isn't always
    /// on PATH, e.g. when an editor was started by a program that predates the install.
    /// </summary>
    /// <returns>The full path, or null if Claude Code isn't installed where we can find it.</returns>
    public static string? Find(string? pathVariable, string homeDirectory)
    {
        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe" } : ["claude"];
        var searchDirs = (pathVariable ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Append(Path.Combine(homeDirectory, ".local", "bin"));

        foreach (var dir in searchDirs)
        {
            foreach (var name in names)
            {
                var candidate = Path.Combine(dir.Trim('"'), name);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    public static string? FindDefault() =>
        Find(Environment.GetEnvironmentVariable("PATH"), Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
}
