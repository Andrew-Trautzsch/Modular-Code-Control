using Mcc.Core.Tools;

namespace Mcc.Core.Tests;

public class SkillDocumentTests
{
    [Fact]
    public void Parses_frontmatter_and_body()
    {
        var result = SkillDocument.Parse("""
            ---
            name: security-review
            description: Reviews a diff for common security issues.
            license: MIT
            ---

            # Security review

            Look for injection.
            """);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal("security-review", result.Value.Name);
        Assert.Equal("Reviews a diff for common security issues.", result.Value.Description);
        Assert.Equal("# Security review\n\nLook for injection.", result.Value.Body);
    }

    [Fact]
    public void Handles_windows_line_endings_and_bom()
    {
        var result = SkillDocument.Parse("﻿---\r\nname: x\r\ndescription: y\r\n---\r\nBody\r\n");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal("Body", result.Value.Body);
    }

    [Fact]
    public void A_line_starting_with_dashes_inside_frontmatter_does_not_close_it()
    {
        var result = SkillDocument.Parse("---\nname: x\ndescription: |\n  ---- not a delimiter\n---\nBody");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Contains("not a delimiter", result.Value.Description, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("# No frontmatter\nBody")]
    [InlineData("---\nname: x\ndescription: y\nBody without closing")]
    [InlineData("---\nname: [unclosed\n---\nBody")]
    [InlineData("")]
    public void Malformed_documents_are_rejected(string text)
    {
        Assert.False(SkillDocument.Parse(text).IsValid);
    }

    [Fact]
    public void Missing_fields_and_empty_body_are_all_reported()
    {
        var result = SkillDocument.Parse("---\nlicense: MIT\n---\n");

        var paths = result.Errors.Select(e => e.Path).ToHashSet();
        Assert.Contains("name", paths);
        Assert.Contains("description", paths);
        Assert.Contains("body", paths);
    }

    [Fact]
    public void Description_length_is_capped()
    {
        var result = SkillDocument.Parse($"---\nname: x\ndescription: {new string('d', SkillDocument.MaxDescriptionLength + 1)}\n---\nBody");

        Assert.Contains(result.Errors, e => e.Path == "description");
    }
}
