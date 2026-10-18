using Mcc.Core.Findings;

namespace Mcc.Core.Tests;

public class FingerprintTests
{
    private const string Snippet = "var q = \"SELECT * FROM users WHERE id=\" + id;\nreturn db.Query(q);";

    [Fact]
    public void Matches_independently_computed_value()
    {
        // Expected value computed outside .NET (Python hashlib) from the documented v1 format:
        // sha256("v1" \x1F path \x1F family \x1F normalized snippet). If this fails, the algorithm changed
        // and Fingerprint.CurrentVersion must be bumped.
        Assert.Equal(
            "a86bafcbd457b9a227d1bbc75a2b9e619c8cb204c2c18ab33ec135fbc1e56ff3",
            Fingerprint.Compute("src/api/users.cs", CategoryFamily.Security, Snippet));
    }

    [Fact]
    public void Is_64_char_lowercase_hex()
    {
        var fp = Fingerprint.Compute("a.cs", CategoryFamily.Style, "x");

        Assert.Matches("^[0-9a-f]{64}$", fp);
    }

    [Theory]
    [InlineData(@"src\api\users.cs")]
    [InlineData("./src/api/users.cs")]
    [InlineData("  src/api/users.cs  ")]
    public void Path_format_differences_do_not_change_it(string path)
    {
        Assert.Equal(
            Fingerprint.Compute("src/api/users.cs", CategoryFamily.Security, Snippet),
            Fingerprint.Compute(path, CategoryFamily.Security, Snippet));
    }

    [Fact]
    public void Path_case_matters()
    {
        Assert.NotEqual(
            Fingerprint.Compute("src/Users.cs", CategoryFamily.Security, Snippet),
            Fingerprint.Compute("src/users.cs", CategoryFamily.Security, Snippet));
    }

    [Fact]
    public void Indentation_line_endings_and_blank_lines_do_not_change_it()
    {
        const string reformatted = "\r\n    var q   =  \"SELECT * FROM users WHERE id=\" + id;\r\n\r\n\t\treturn db.Query(q);   \r\n";

        Assert.Equal(
            Fingerprint.Compute("src/api/users.cs", CategoryFamily.Security, Snippet),
            Fingerprint.Compute("src/api/users.cs", CategoryFamily.Security, reformatted));
    }

    [Fact]
    public void Same_code_moved_to_different_lines_keeps_the_fingerprint()
    {
        const string before = "using System;\nvar q = \"SELECT * FROM users WHERE id=\" + id;\nreturn db.Query(q);\n";
        const string after = "using System;\n// new comment\n// another\n\nvar q = \"SELECT * FROM users WHERE id=\" + id;\nreturn db.Query(q);\n";

        Assert.Equal(
            Fingerprint.Compute("src/api/users.cs", CategoryFamily.Security, before, 2, 3),
            Fingerprint.Compute("src/api/users.cs", CategoryFamily.Security, after, 5, 6));
    }

    [Fact]
    public void Different_category_family_changes_it()
    {
        Assert.NotEqual(
            Fingerprint.Compute("a.cs", CategoryFamily.Security, Snippet),
            Fingerprint.Compute("a.cs", CategoryFamily.Correctness, Snippet));
    }

    [Fact]
    public void Different_code_changes_it()
    {
        Assert.NotEqual(
            Fingerprint.Compute("a.cs", CategoryFamily.Security, "x = 1;"),
            Fingerprint.Compute("a.cs", CategoryFamily.Security, "x = 2;"));
    }

    [Fact]
    public void Fields_cannot_run_into_each_other()
    {
        // Without a separator, "ab" + "c" and "a" + "bc" would hash the same input.
        Assert.NotEqual(
            Fingerprint.Compute("ab", CategoryFamily.Style, "c"),
            Fingerprint.Compute("a", CategoryFamily.Style, "bc"));
    }

    [Fact]
    public void ExtractSnippet_returns_inclusive_one_based_range()
    {
        const string file = "one\r\ntwo\r\nthree\r\nfour";

        Assert.Equal("two\nthree", Fingerprint.ExtractSnippet(file, 2, 3));
        Assert.Equal("one", Fingerprint.ExtractSnippet(file, 1, 1));
    }

    [Fact]
    public void ExtractSnippet_cuts_off_ranges_past_the_end()
    {
        Assert.Equal("three\nfour", Fingerprint.ExtractSnippet("one\ntwo\nthree\nfour", 3, 99));
        Assert.Equal("", Fingerprint.ExtractSnippet("one\ntwo", 10, 12));
    }

    [Fact]
    public void ExtractSnippet_rejects_invalid_ranges()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Fingerprint.ExtractSnippet("x", 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fingerprint.ExtractSnippet("x", 3, 2));
    }
}
