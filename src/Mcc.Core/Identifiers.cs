using System.Text.RegularExpressions;
using Semver;

namespace Mcc.Core;

/// <summary>Naming and format rules shared by manifests, instance configs, and findings.</summary>
public static partial class Identifiers
{
    public const int MaxSlugLength = 64;

    /// <summary>Tool ids, instance names, stage names: <c>security-review</c>, <c>pr_review</c>.</summary>
    public static bool IsSlug(string value) => value.Length <= MaxSlugLength && SlugRegex().IsMatch(value);

    /// <summary>
    /// Tool ids are stricter than slugs: lowercase letters, digits, and single hyphens only, because they double
    /// as the Agent Skills <c>name</c> (which doesn't allow underscores) and as the tool's folder name.
    /// </summary>
    public static bool IsToolId(string value) => value.Length <= MaxSlugLength && ToolIdRegex().IsMatch(value);

    /// <summary>A full semantic version such as <c>1.2.0</c> or <c>1.3.0-rc.1</c>.</summary>
    public static bool IsSemVer(string value) => SemVersion.TryParse(value, SemVersionStyles.Strict, out _);

    /// <summary>
    /// An npm-style version range such as <c>^1.2.0</c>, <c>2.x</c>, or an exact <c>1.0.0</c>.
    /// Unlike npm, blank is not accepted as "any version": use <c>*</c> to say that explicitly.
    /// </summary>
    public static bool IsVersionRange(string value) =>
        !string.IsNullOrWhiteSpace(value) && SemVersionRange.TryParseNpm(value, out _);

    /// <summary>
    /// A path that stays inside its base directory: relative, no <c>..</c> segments, no drive letters.
    /// Used for paths inside tool packages and for file paths reported in findings.
    /// </summary>
    public static bool IsSafeRelativePath(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var normalized = value.Replace('\\', '/');
        if (normalized.StartsWith('/') || DriveLetterRegex().IsMatch(normalized))
        {
            return false;
        }

        return !normalized.Split('/').Any(segment => segment == "..");
    }

    /// <summary>A model name for an agent runtime: an alias like <c>sonnet</c> or a full ID like <c>claude-opus-5-5[1m]</c>.</summary>
    public static bool IsModelName(string value) => value.Length <= 100 && ModelNameRegex().IsMatch(value);

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/\-]*(\[[A-Za-z0-9]+\])?$")]
    private static partial Regex ModelNameRegex();

    [GeneratedRegex("^[a-z0-9]+(?:[-_][a-z0-9]+)*$")]
    private static partial Regex SlugRegex();

    [GeneratedRegex("^[a-z0-9]+(?:-[a-z0-9]+)*$")]
    private static partial Regex ToolIdRegex();

    [GeneratedRegex("^[A-Za-z]:")]
    private static partial Regex DriveLetterRegex();
}
