using Mcc.Core.Findings;
using Mcc.Core.Tools;
using Mcc.Runner.Context;

namespace Mcc.Runner.Execution;

/// <summary>
/// Turns validated raw findings into attributed <see cref="Finding"/>s: IDs, tool version and content hash, commit,
/// in-diff flag, and a fingerprint computed from the flagged code read off disk. Exact duplicates within one tool
/// run are dropped.
/// </summary>
public sealed class FindingFactory(ChangeContext change)
{
    // File contents are read once per run, even when several tools flag the same file.
    private readonly Dictionary<string, string> _fileCache = new(StringComparer.Ordinal);
    private readonly Lock _cacheLock = new();

    public IReadOnlyList<Finding> Create(IEnumerable<RawFinding> rawFindings, Guid runId, Guid toolRunId, ToolVersionRef tool, bool isShadow = false)
    {
        var findings = new List<Finding>();
        var seen = new HashSet<(string, int, int, string)>();

        foreach (var raw in rawFindings)
        {
            // Raw findings are already validated and normalized, so these can't fail here.
            Category.TryParse(raw.Category, out var category, out _);
            var lineEnd = raw.LineEnd ?? raw.LineStart;
            var fingerprint = Fingerprint.Compute(raw.File, category.Family, ReadSnippet(raw.File, raw.LineStart, lineEnd));

            if (!seen.Add((fingerprint, raw.LineStart, lineEnd, raw.Title)))
            {
                continue;
            }

            findings.Add(new Finding
            {
                FindingId = Guid.CreateVersion7(),
                RunId = runId,
                ToolRunId = toolRunId,
                ToolId = tool.ToolId,
                ToolVersion = tool.Version,
                ToolContentHash = tool.ContentHash,
                CommitSha = change.CommitSha,
                File = raw.File,
                LineStart = raw.LineStart,
                LineEnd = lineEnd,
                Severity = raw.Severity!.Value,
                Category = category.ToString(),
                CategoryFamily = category.Family,
                Confidence = raw.Confidence!.Value,
                Title = raw.Title,
                Message = raw.Message,
                SuggestedFix = raw.SuggestedFix,
                Fingerprint = fingerprint,
                FingerprintVersion = Fingerprint.CurrentVersion,
                InDiff = change.IsInDiff(raw.File, raw.LineStart, lineEnd),
                IsShadow = isShadow,
            });
        }

        return findings;
    }

    /// <summary>
    /// The flagged lines from the working tree. Empty if the file doesn't exist (e.g. the agent got a path wrong) or
    /// the path would escape the repository.
    /// </summary>
    private string ReadSnippet(string relativePath, int lineStart, int lineEnd)
    {
        string text;
        lock (_cacheLock)
        {
            if (!_fileCache.TryGetValue(relativePath, out text!))
            {
                text = ReadFile(relativePath);
                _fileCache[relativePath] = text;
            }
        }

        return Fingerprint.ExtractSnippet(text, lineStart, lineEnd);
    }

    private string ReadFile(string relativePath)
    {
        var root = Path.GetFullPath(change.RepositoryRoot);
        var full = Path.GetFullPath(Path.Combine(root, relativePath));
        var inside = full.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        return inside && File.Exists(full) ? File.ReadAllText(full) : "";
    }
}
