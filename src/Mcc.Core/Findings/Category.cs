using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Mcc.Core.Serialization;

namespace Mcc.Core.Findings;

public enum Severity
{
    Info,
    Low,
    Medium,
    High,
    Critical,
}

/// <summary>
/// Top-level category families. This set is closed so findings from different tools can be compared
/// by family; the sub-category after the first dot is free text.
/// </summary>
public enum CategoryFamily
{
    Security,
    Correctness,
    Performance,
    Maintainability,
    Style,
    Testing,
}

/// <summary>
/// A dotted finding category such as <c>security.injection</c> or <c>correctness.null-check</c>.
/// The family must be one of <see cref="CategoryFamily"/>; the sub-category is optional.
/// </summary>
public readonly partial record struct Category(CategoryFamily Family, string? Subcategory)
{
    public static readonly IReadOnlyDictionary<string, CategoryFamily> Families =
        Enum.GetValues<CategoryFamily>().ToDictionary(f => f.ToSnakeCase());

    /// <summary>Parses a category, ignoring case. Returns false with a readable reason if it is invalid.</summary>
    public static bool TryParse(string? value, out Category category, [NotNullWhen(false)] out string? error)
    {
        category = default;
        var text = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(text))
        {
            error = "is required";
            return false;
        }

        var dot = text.IndexOf('.');
        var familyText = dot < 0 ? text : text[..dot];
        var sub = dot < 0 ? null : text[(dot + 1)..];

        if (!Families.TryGetValue(familyText, out var family))
        {
            error = $"'{value}' must start with one of: {string.Join(", ", Families.Keys)}";
            return false;
        }

        if (sub is not null && !SubcategoryRegex().IsMatch(sub))
        {
            error = $"'{value}' has an invalid sub-category (use lowercase words separated by '.', '-' or '_')";
            return false;
        }

        category = new Category(family, sub);
        error = null;
        return true;
    }

    public override string ToString() => Subcategory is null ? Family.ToSnakeCase() : $"{Family.ToSnakeCase()}.{Subcategory}";

    [GeneratedRegex("^[a-z0-9]+(?:[-_.][a-z0-9]+)*$")]
    private static partial Regex SubcategoryRegex();
}
