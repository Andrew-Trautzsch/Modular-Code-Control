using Mcc.Core.Instances;
using Mcc.Runner.Context;
using Microsoft.Extensions.FileSystemGlobbing;

namespace Mcc.Runner.Execution;

/// <summary>Evaluates a stage tool's <c>when</c> condition against the change.</summary>
public static class ToolConditions
{
    /// <returns>Null if the tool should run, otherwise why it is skipped.</returns>
    public static string? WhySkipped(ToolCondition? when, ChangeContext change)
    {
        if (when is null || when.PathsChanged.Count == 0)
        {
            return null;
        }

        var matcher = new Matcher(StringComparison.OrdinalIgnoreCase);
        matcher.AddIncludePatterns(when.PathsChanged);

        // Renames count for both their old and new paths.
        var paths = change.ChangedFiles.SelectMany(f => f.OldPath is null ? [f.Path] : new[] { f.Path, f.OldPath });
        return paths.Any(p => matcher.Match(p).HasMatches)
            ? null
            : $"no changed file matches paths_changed [{string.Join(", ", when.PathsChanged)}]";
    }
}
