using System.Text;
using Mcc.Core;
using Mcc.Core.Tools;
using Mcc.Core.Validation;
using Semver;

namespace Mcc.Runner.Tools;

/// <summary>
/// Loads tools from a directory of tool folders: <c>&lt;root&gt;/&lt;tool-id&gt;/tool.yaml</c>, <c>SKILL.md</c>,
/// the output schema, and any other files (e.g. <c>scripts/</c>). Folders starting with <c>_</c> or <c>.</c>
/// (such as <c>_templates</c>) are skipped. Each folder holds the tool's current version only (see ADR-0002).
/// </summary>
public sealed class FileToolSource(string rootDirectory) : IToolSource
{
    public const string ManifestFileName = "tool.yaml";
    public const string SkillFileName = "SKILL.md";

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
            return Fail(toolId, RootDirectory, "", $"'{toolId}' is not a valid tool id");
        }

        var dir = Path.Combine(RootDirectory, toolId);
        if (!Directory.Exists(dir))
        {
            return Fail(toolId, dir, "", $"tool '{toolId}' was not found in {RootDirectory}");
        }

        var result = await LoadAsync(toolId, dir, cancellationToken);
        if (!result.IsValid)
        {
            return result;
        }

        if (!Identifiers.IsVersionRange(versionRange))
        {
            return Fail(toolId, dir, "", $"'{versionRange}' is not a valid version range");
        }

        var range = SemVersionRange.ParseNpm(versionRange);

        var version = SemVersion.Parse(result.Package.Version, SemVersionStyles.Strict);
        return range.Contains(version)
            ? result
            : Fail(toolId, dir, "", $"tool '{toolId}' is at version {version}, which doesn't satisfy '{versionRange}'");
    }

    private static async Task<ToolLoadResult> LoadAsync(string folderName, string dir, CancellationToken cancellationToken)
    {
        var errors = new List<ValidationError>();

        var files = await ReadFilesAsync(dir, cancellationToken);
        var byPath = files.ToDictionary(f => f.RelativePath, StringComparer.Ordinal);

        // tool.yaml
        if (!byPath.TryGetValue(ManifestFileName, out var manifestFile))
        {
            return Fail(folderName, dir, ManifestFileName, "is missing");
        }

        var manifestText = DecodeText(manifestFile.Content);
        var manifestResult = ToolManifestParser.Parse(manifestText);
        AddErrors(errors, ManifestFileName, manifestResult.Errors);
        var manifest = manifestResult.Value;

        if (manifest is not null && manifest.Id != folderName && Identifiers.IsToolId(manifest.Id))
        {
            errors.Add(new ValidationError($"{ManifestFileName}:id", $"'{manifest.Id}' must match the folder name '{folderName}'"));
        }

        // SKILL.md
        SkillDocument? skill = null;
        var skillText = "";
        if (byPath.TryGetValue(SkillFileName, out var skillFile))
        {
            skillText = DecodeText(skillFile.Content);
            var skillResult = SkillDocument.Parse(skillText);
            AddErrors(errors, SkillFileName, skillResult.Errors);
            skill = skillResult.Value;

            if (skill is not null && manifest is not null && skill.Name != manifest.Id && skill.Name.Length > 0)
            {
                errors.Add(new ValidationError($"{SkillFileName}:name", $"'{skill.Name}' must match the tool id '{manifest.Id}'"));
            }
        }
        else
        {
            errors.Add(new ValidationError(SkillFileName, "is missing"));
        }

        // Output schema
        string? schemaText = null;
        if (manifest?.Output?.Schema is { } schemaPath && Identifiers.IsSafeRelativePath(schemaPath))
        {
            var normalizedSchemaPath = ToolContentHash.NormalizePath(schemaPath);
            if (byPath.TryGetValue(normalizedSchemaPath, out var schemaFile))
            {
                schemaText = DecodeText(schemaFile.Content);
                if (!OutputSchema.TryBuild(schemaText, out _, out var schemaError))
                {
                    errors.Add(new ValidationError(normalizedSchemaPath, schemaError));
                }
            }
            else
            {
                errors.Add(new ValidationError($"{ManifestFileName}:output.schema", $"file '{schemaPath}' does not exist"));
            }
        }

        if (manifest is null || skill is null || errors.Count > 0)
        {
            return new ToolLoadResult(folderName, dir, null, errors);
        }

        var package = new ToolPackage
        {
            Manifest = manifest,
            ManifestText = manifestText,
            Skill = skill,
            SkillText = skillText,
            OutputSchemaText = schemaText,
            Files = files.Select(f => f.RelativePath).ToList(),
            ContentHash = ToolContentHash.Compute(files),
            Location = dir,
        };

        return new ToolLoadResult(folderName, dir, package, []);
    }

    /// <summary>Reads every included file under <paramref name="dir"/>, sorted, with forward-slash relative paths.</summary>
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

        files.Sort((a, b) => string.CompareOrdinal(a.RelativePath, b.RelativePath));
        return files;
    }

    /// <summary>Text as stored in telemetry: UTF-8, BOM removed, LF line endings (the same form that is hashed).</summary>
    private static string DecodeText(byte[] content) => Encoding.UTF8.GetString(ToolContentHash.NormalizeContent(content));

    private static void AddErrors(List<ValidationError> errors, string file, IEnumerable<ValidationError> fileErrors) =>
        errors.AddRange(fileErrors.Select(e => e with { Path = string.IsNullOrEmpty(e.Path) ? file : $"{file}:{e.Path}" }));

    private static ToolLoadResult Fail(string toolId, string location, string path, string message) =>
        new(toolId, location, null, [new ValidationError(path, message)]);
}
