using Mcc.Core;
using Mcc.Core.Tools;

namespace Mcc.Runner.Tools;

/// <summary>
/// Loads tools from a directory of tool folders: <c>&lt;root&gt;/&lt;tool-id&gt;/tool.yaml</c>, <c>SKILL.md</c>,
/// the output schema, and any other files (e.g. <c>scripts/</c>). Folders starting with <c>_</c> or <c>.</c>
/// (such as <c>_templates</c>) are skipped. Each folder holds the tool's current version only (see ADR-0002).
/// </summary>
public sealed class FileToolSource(string rootDirectory) : IToolSource
{
    public const string ManifestFileName = ToolPackageReader.ManifestFileName;
    public const string SkillFileName = ToolPackageReader.SkillFileName;

    public string RootDirectory { get; } = Path.GetFullPath(rootDirectory);

    public async Task<IReadOnlyList<ToolLoadResult>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(RootDirectory))
        {
            return [];
        }

        var results = new List<ToolLoadResult>();
        foreach (var dir in Directory.EnumerateDirectories(RootDirectory).Order(StringComparer.Ordinal))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('_') || name.StartsWith('.'))
            {
                continue;
            }

            results.Add(await LoadAsync(name, dir, cancellationToken));
        }

        return results;
    }

    public async Task<ToolLoadResult> ResolveAsync(string toolId, string versionRange, CancellationToken cancellationToken = default)
    {
        // Checking the id first also stops ids like "../x" from reaching the file system.
        if (!Identifiers.IsToolId(toolId))
        {
            return ToolPackageReader.Fail(toolId, RootDirectory, "", $"'{toolId}' is not a valid tool id");
        }

        var dir = Path.Combine(RootDirectory, toolId);
        if (!Directory.Exists(dir))
        {
            return ToolPackageReader.Fail(toolId, dir, "", $"tool '{toolId}' was not found in {RootDirectory}");
        }

        var result = await LoadAsync(toolId, dir, cancellationToken);
        if (!result.IsValid)
        {
            return result;
        }

        return ToolPackageReader.CheckVersion(result.Package, versionRange) is { } problem
            ? ToolPackageReader.Fail(toolId, dir, "", problem)
            : result;
    }

    private static async Task<ToolLoadResult> LoadAsync(string folderName, string dir, CancellationToken cancellationToken) =>
        ToolPackageReader.Read(folderName, dir, await ReadFilesAsync(dir, cancellationToken));

    /// <summary>Reads every included file under <paramref name="dir"/>, with forward-slash relative paths.</summary>
    private static async Task<List<ToolFile>> ReadFilesAsync(string dir, CancellationToken cancellationToken)
    {
        var files = new List<ToolFile>();
        foreach (var path in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var relative = ToolContentHash.NormalizePath(Path.GetRelativePath(dir, path));
            if (ToolContentHash.IsIncluded(relative))
            {
                files.Add(new ToolFile(relative, await File.ReadAllBytesAsync(path, cancellationToken)));
            }
        }

        return files;
    }
}
