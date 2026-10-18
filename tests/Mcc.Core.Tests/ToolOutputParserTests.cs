using Mcc.Core.Findings;

namespace Mcc.Core.Tests;

public class ToolOutputParserTests
{
    private const string ValidFindings = """
        {
          "findings": [
            {
              "file": "src\\api\\users.cs",
              "line_start": 42,
              "line_end": 47,
              "severity": "high",
              "category": "Security.Injection",
              "confidence": 0.8,
              "title": "Unparameterized SQL query",
              "message": "User input is concatenated into a SQL string.",
              "suggested_fix": "Use a parameterized query."
            },
            {
              "file": "src/util.cs",
              "line_start": 3,
              "severity": "low",
              "category": "style",
              "confidence": 0.3,
              "title": "Unused variable",
              "message": "x is never read."
            }
          ]
        }
        """;

    [Fact]
    public void Parses_and_normalizes_valid_findings()
    {
        var result = ToolOutputParser.ParseFindings(ValidFindings);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(2, result.Value.Findings.Count);

        var first = result.Value.Findings[0];
        Assert.Equal("src/api/users.cs", first.File);
        Assert.Equal("security.injection", first.Category);
        Assert.Equal(Severity.High, first.Severity);
        Assert.Equal(47, first.LineEnd);

        // line_end defaults to line_start
        Assert.Equal(3, result.Value.Findings[1].LineEnd);
    }

    [Fact]
    public void Empty_findings_list_is_valid()
    {
        var result = ToolOutputParser.ParseFindings("""{ "findings": [] }""");

        Assert.True(result.IsValid);
        Assert.Empty(result.Value.Findings);
    }

    [Fact]
    public void Unknown_extra_fields_are_ignored()
    {
        var result = ToolOutputParser.ParseFindings("""{ "findings": [], "notes": "nothing found" }""");

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Missing_findings_array_is_invalid()
    {
        var result = ToolOutputParser.ParseFindings("""{ "findings": null }""");

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == "findings");
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("")]
    [InlineData("null")]
    public void Non_json_or_null_output_is_invalid(string output)
    {
        Assert.False(ToolOutputParser.ParseFindings(output).IsValid);
    }

    [Fact]
    public void Unknown_severity_is_reported_with_its_path()
    {
        var result = ToolOutputParser.ParseFindings("""
            { "findings": [ { "file": "a.cs", "line_start": 1, "severity": "urgent", "category": "style",
                              "confidence": 0.5, "title": "t", "message": "m" } ] }
            """);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path.StartsWith("findings[0].severity", StringComparison.Ordinal));
    }

    [Fact]
    public void Reports_every_problem_in_a_bad_finding()
    {
        var result = ToolOutputParser.ParseFindings("""
            { "findings": [ { "file": "../outside.cs", "line_start": 0, "line_end": -1,
                              "category": "bugs", "confidence": 1.5, "title": "", "message": "" } ] }
            """);

        Assert.False(result.IsValid);
        var paths = result.Errors.Select(e => e.Path).ToHashSet();
        Assert.Contains("findings[0].file", paths);
        Assert.Contains("findings[0].line_start", paths);
        Assert.Contains("findings[0].line_end", paths);
        Assert.Contains("findings[0].severity", paths);
        Assert.Contains("findings[0].category", paths);
        Assert.Contains("findings[0].confidence", paths);
        Assert.Contains("findings[0].title", paths);
        Assert.Contains("findings[0].message", paths);
    }

    [Theory]
    [InlineData("/etc/passwd")]
    [InlineData(@"C:\repo\a.cs")]
    [InlineData("src/../../a.cs")]
    public void Paths_outside_the_repository_are_rejected(string file)
    {
        var json = $$"""
            { "findings": [ { "file": "{{file.Replace(@"\", @"\\")}}", "line_start": 1, "severity": "low",
                              "category": "style", "confidence": 0.5, "title": "t", "message": "m" } ] }
            """;

        var result = ToolOutputParser.ParseFindings(json);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == "findings[0].file");
    }

    [Fact]
    public void Title_length_is_capped()
    {
        var title = new string('x', ToolOutputParser.MaxTitleLength + 1);
        var result = ToolOutputParser.ParseFindings($$"""
            { "findings": [ { "file": "a.cs", "line_start": 1, "severity": "low", "category": "style",
                              "confidence": 0.5, "title": "{{title}}", "message": "m" } ] }
            """);

        Assert.Contains(result.Errors, e => e.Path == "findings[0].title");
    }

    [Fact]
    public void Parses_a_valid_verdict()
    {
        var result = ToolOutputParser.ParseVerdict("""{ "verdict": "fail", "reason": "Migration is not reversible.", "findings": [] }""");

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(Verdict.Fail, result.Value.Verdict);
    }

    [Fact]
    public void Verdict_requires_verdict_and_reason()
    {
        var result = ToolOutputParser.ParseVerdict("""{ "findings": [] }""");

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path == "verdict");
        Assert.Contains(result.Errors, e => e.Path == "reason");
    }
}
