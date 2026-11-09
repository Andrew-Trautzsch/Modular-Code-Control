using System.Text;
using Mcc.Core;
using Mcc.Core.Tools;
using Mcc.Core.Validation;
using Semver;

namespace Mcc.Runner.Tools;

/// <summary>
/// Turns a tool's files into a validated <see cref="ToolPackage"/>. One implementation, used everywhere tools come
/// from: tool folders on disk, the dashboard API, and the API itself when a tool is published. So a tool is accepted
/// by the same rules wherever it is loaded, and hashes the same.
/// </summary>
public static class ToolPackageReader
{
    public const string ManifestFileName = "tool.yaml";
    public const string SkillFileName = "SKILL.md";

    /// <summary>
    /// Validates the files and builds the package. Every problem is reported, with paths prefixed by the file
    /// (e.g. <c>tool.yaml:output.kind</c>).
    /// </summary>
    /// <param name="expectedId">The id the tool must have (its folder name, or the id it was requested by). Null skips the check.</param>
    /// <param name="location">Where the files came from, for messages and the package's <see cref="ToolPackage.Location"/>.</param>
    public static ToolLoadResult Read(string? expectedId, string location, IReadOnlyList<ToolFile> files)
    {
        var errors = new List<ValidationError>();

        // Check paths as given, before normalizing or skipping hidden files, so "../x" or "/x" is refused rather than
        // dropped (".." looks hidden) or quietly made relative.
        var safe = new List<ToolFile>();
        foreach (var file in files)
        {
            if (Identifiers.IsSafeRelativePath(file.RelativePath.Replace('\\', '/')))
            {
                safe.Add(file);
            }
            else
            {
                errors.Add(new ValidationError(file.RelativePath, "must be a relative path inside the tool"));
            }
        }

        var included = safe
            .Select(f => f with { RelativePath = ToolContentHash.NormalizePath(f.RelativePath) })
            .Where(f => ToolContentHash.IsIncluded(f.RelativePath))
            .OrderBy(f => f.RelativePath, StringComparer.Ordinal)
            .ToList();
        var byPath = new Dictionary<string, ToolFile>(StringComparer.Ordinal);
        foreach (var file in included)
        {
            if (!byPath.TryAdd(file.RelativePath, file))
            {
                errors.Add(new ValidationError(file.RelativePath, "appears more than once"));
            }
        }

        var reportedId = expectedId ?? "(unknown)";

        // tool.yaml
        if (!byPath.TryGetValue(ManifestFileName, out var manifestFile))
        {
            return Fail(reportedId, location, ManifestFileName, "is missing");
        }

        var manifestText = DecodeText(manifestFile.Content);
        var manifestResult = ToolManifestParser.Parse(manifestText);
        AddErrors(errors, ManifestFileName, manifestResult.Errors);
        var manifest = manifestResult.Value;
        if (manifest is not null && Identifiers.IsToolId(manifest.Id))
        {
            reportedId = expectedId ?? manifest.Id;
            if (expectedId is not null && manifest.Id != expectedId)
            {
                errors.Add(new ValidationError($"{ManifestFileName}:id", $"'{manifest.Id}' must match '{expectedId}'"));
            }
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
            return new ToolLoadResult(reportedId, location, null, errors);
        }

        var package = new ToolPackage
        {
            Manifest = manifest,
            ManifestText = manifestText,
            Skill = skill,
            SkillText = skillText,
            OutputSchemaText = schemaText,
            Files = included.Select(f => f.RelativePath).ToList(),
            Contents = included,
            ContentHash = ToolContentHash.Compute(included),
            Location = location,
        };

        return new ToolLoadResult(manifest.Id, location, package, []);
    }

    /// <summary>Whether a valid package's version satisfies an npm-style range (<c>^1.2.0</c>, <c>2.x</c>, <c>1.0.0</c>).</summary>
    /// <returns>Null if it does; otherwise why not.</returns>
    public static string? CheckVersion(ToolPackage package, string versionRange)
    {
        if (!Identifiers.IsVersionRange(versionRange))
        {
            return $"'{versionRange}' is not a valid version range";
        }

        var version = SemVersion.Parse(package.Version, SemVersionStyles.Strict);
        return SemVersionRange.ParseNpm(versionRange).Contains(version)
            ? null
            : $"tool '{package.Id}' is at version {version}, which doesn't satisfy '{versionRange}'";
    }

    /// <summary>Text as stored in telemetry: UTF-8, BOM removed, LF line endings (the same form that is hashed).</summary>
    private static string DecodeText(byte[] content) => Encoding.UTF8.GetString(ToolContentHash.NormalizeContent(content));

    private static void AddErrors(List<ValidationError> errors, string file, IEnumerable<ValidationError> fileErrors) =>
        errors.AddRange(fileErrors.Select(e => e with { Path = string.IsNullOrEmpty(e.Path) ? file : $"{file}:{e.Path}" }));

    internal static ToolLoadResult Fail(string toolId, string location, string path, string message) =>
        new(toolId, location, null, [new ValidationError(path, message)]);
}
