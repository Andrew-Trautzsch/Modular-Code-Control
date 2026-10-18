using Mcc.Core.Findings;

namespace Mcc.Core.Tests;

public class CategoryTests
{
    [Theory]
    [InlineData("security.injection", CategoryFamily.Security, "injection")]
    [InlineData("correctness", CategoryFamily.Correctness, null)]
    [InlineData("Performance.N-Plus-One", CategoryFamily.Performance, "n-plus-one")]
    [InlineData("  testing.missing_test  ", CategoryFamily.Testing, "missing_test")]
    [InlineData("security.injection.sql", CategoryFamily.Security, "injection.sql")]
    public void Parses_valid_categories(string input, CategoryFamily family, string? sub)
    {
        Assert.True(Category.TryParse(input, out var category, out var error), error);
        Assert.Equal(family, category.Family);
        Assert.Equal(sub, category.Subcategory);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bugs.null")]          // unknown family
    [InlineData("security.")]          // empty sub-category
    [InlineData("security.sql inject")] // space in sub-category
    [InlineData("security..x")]
    public void Rejects_invalid_categories(string? input)
    {
        Assert.False(Category.TryParse(input, out _, out var error));
        Assert.False(string.IsNullOrEmpty(error));
    }

    [Fact]
    public void Round_trips_to_lowercase_text()
    {
        Category.TryParse("Security.Injection", out var category, out _);

        Assert.Equal("security.injection", category.ToString());
    }

    [Fact]
    public void Families_match_the_documented_taxonomy()
    {
        Assert.Equal(
            ["security", "correctness", "performance", "maintainability", "style", "testing"],
            Category.Families.Keys);
    }
}
