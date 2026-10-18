using Mcc.Core;

namespace Mcc.Cli;

/// <summary>
/// Where the CLI looks for things. Each lookup takes its inputs as parameters (rather than reading the environment
/// directly) so the rules are testable.
/// </summary>
public static class Locations
{
    public const string ToolsVariable = "MCC_TOOLS";
    public const string TelemetryVariable = "MCC_TELEMETRY_DIR";
    public const string MockResponsesVariable = "MCC_MOCK_RESPONSES";

    /// <summary>The nearest directory at or above <paramref name="start"/> containing <c>.git</c>, or null.</summary>
    public static string? FindRepositoryRoot(string start)
    {
        for (var dir = new DirectoryInfo(Path.GetFullPath(start)); dir is not null; dir = dir.Parent)
        {
            var git = Path.Combine(dir.FullName, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    /// <summary>
    /// The tools directory, first match wins: <c>--tools</c>, <c>MCC_TOOLS</c>, <c>&lt;repo&gt;/.mcc/tools</c>,
    /// <c>&lt;repo&gt;/tools</c>.
    /// </summary>
    public static string? FindToolsDirectory(string? option, string? environment, string? repositoryRoot)
    {
        if (!string.IsNullOrWhiteSpace(option))
        {
            return Path.GetFullPath(option);
        }

        if (!string.IsNullOrWhiteSpace(environment))
        {
            return Path.GetFullPath(environment);
        }

        if (repositoryRoot is null)
        {
            return null;
        }

        return new[] { Path.Combine(repositoryRoot, ".mcc", "tools"), Path.Combine(repositoryRoot, "tools") }
            .FirstOrDefault(Directory.Exists);
    }

    /// <summary>
    /// An instance config by path, or by name in <c>&lt;repo&gt;/.mcc/instances/</c> then <c>~/.mcc/instances/</c>
    /// (<c>.yaml</c> or <c>.yml</c>).
    /// </summary>
    /// <param name="searched">Every location tried, for the error message when nothing is found.</param>
    public static string? FindInstance(string nameOrPath, string? repositoryRoot, string homeDirectory, out IReadOnlyList<string> searched)
    {
        var candidates = new List<string>();
        if (nameOrPath.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || nameOrPath.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
            || nameOrPath.Contains('/') || nameOrPath.Contains('\\'))
        {
            candidates.Add(Path.GetFullPath(nameOrPath));
        }
        else if (Identifiers.IsSlug(nameOrPath))
        {
            var dirs = repositoryRoot is null
                ? [InstancesDirectory(homeDirectory)]
                : new[] { InstancesDirectory(repositoryRoot), InstancesDirectory(homeDirectory) };
            candidates.AddRange(dirs.SelectMany(d => new[] { Path.Combine(d, nameOrPath + ".yaml"), Path.Combine(d, nameOrPath + ".yml") }));
        }

        searched = candidates;
        return candidates.FirstOrDefault(File.Exists);
    }

    /// <summary>Every instance config under <c>&lt;root&gt;/.mcc/instances/</c>.</summary>
    public static IReadOnlyList<string> ListInstances(string root)
    {
        var dir = InstancesDirectory(root);
        return Directory.Exists(dir)
            ? [.. Directory.EnumerateFiles(dir).Where(f => f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal)]
            : [];
    }

    /// <summary>Telemetry directory: <c>--telemetry</c>, <c>MCC_TELEMETRY_DIR</c>, then <c>~/.mcc/telemetry</c>.</summary>
    public static string TelemetryDirectory(string? option, string? environment, string homeDirectory) =>
        Path.GetFullPath(!string.IsNullOrWhiteSpace(option) ? option
            : !string.IsNullOrWhiteSpace(environment) ? environment
            : Path.Combine(homeDirectory, ".mcc", "telemetry"));

    public static string InstancesDirectory(string root) => Path.Combine(root, ".mcc", "instances");

    public static string HomeDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}
