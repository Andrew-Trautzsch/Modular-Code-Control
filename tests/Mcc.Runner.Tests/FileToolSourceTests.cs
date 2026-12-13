using Mcc.Core.Tools;
using Mcc.Runner.Tools;

namespace Mcc.Runner.Tests;

public sealed class FileToolSourceTests : IDisposable
{
    private readonly TempToolLibrary _lib = new();
    private readonly FileToolSource _source;

    public FileToolSourceTests() => _source = new FileToolSource(_lib.Root);

    public void Dispose() => _lib.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Loads_a_valid_tool()
    {
        _lib.AddValidTool("security-review", "1.2.0");
        TempToolLibrary.Write(Path.Combine(_lib.Root, "security-review"), "scripts/check.sh", "echo hi");

        var result = await _source.ResolveAsync("security-review", "^1.2.0", Ct);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        var tool = result.Package;
        Assert.Equal("security-review", tool.Id);
        Assert.Equal("1.2.0", tool.Version);
        Assert.Equal("Review the diff.", tool.Skill.Body);
        Assert.Contains("\"findings\"", tool.OutputSchemaText, StringComparison.Ordinal);
        Assert.Equal(["SKILL.md", "output.schema.json", "scripts/check.sh", "tool.yaml"], tool.Files);
        Assert.Matches("^[0-9a-f]{64}$", tool.ContentHash);
        Assert.Equal(new ToolVersionRef("security-review", "1.2.0", tool.ContentHash), tool.Ref);
    }

    [Fact]
    public async Task Same_files_with_different_line_endings_hash_the_same()
    {
        var crlf = _lib.AddValidTool("crlf-tool");
        foreach (var file in Directory.GetFiles(crlf))
        {
            await File.WriteAllTextAsync(file, (await File.ReadAllTextAsync(file, Ct)).ReplaceLineEndings("\r\n"), Ct);
        }

        using var other = new TempToolLibrary();
        var lf = other.AddValidTool("crlf-tool");
        foreach (var file in Directory.GetFiles(lf))
        {
            await File.WriteAllTextAsync(file, (await File.ReadAllTextAsync(file, Ct)).ReplaceLineEndings("\n"), Ct);
        }

        var a = await _source.ResolveAsync("crlf-tool", "*", Ct);
        var b = await new FileToolSource(other.Root).ResolveAsync("crlf-tool", "*", Ct);

        Assert.Equal(a.Package!.ContentHash, b.Package!.ContentHash);
    }

    [Fact]
    public async Task Editing_a_file_without_bumping_the_version_changes_the_hash()
    {
        var dir = _lib.AddValidTool("demo");
        var before = (await _source.ResolveAsync("demo", "1.0.0", Ct)).Package!.ContentHash;

        await File.AppendAllTextAsync(Path.Combine(dir, "SKILL.md"), "\nAlso check secrets.", Ct);
        var after = (await _source.ResolveAsync("demo", "1.0.0", Ct)).Package!.ContentHash;

        Assert.NotEqual(before, after);
    }

    [Fact]
    public async Task Hidden_files_do_not_affect_the_hash()
    {
        var dir = _lib.AddValidTool("demo");
        var before = (await _source.ResolveAsync("demo", "*", Ct)).Package!;

        TempToolLibrary.Write(dir, ".DS_Store", "junk");
        TempToolLibrary.Write(dir, ".cache/x", "junk");
        var after = (await _source.ResolveAsync("demo", "*", Ct)).Package!;

        Assert.Equal(before.ContentHash, after.ContentHash);
        Assert.Equal(before.Files, after.Files);
    }

    [Fact]
    public async Task LoadAll_lists_valid_and_invalid_tools_and_skips_templates()
    {
        _lib.AddValidTool("alpha");
        _lib.AddTool("broken", new Dictionary<string, string> { ["SKILL.md"] = TempToolLibrary.Skill("broken") });
        _lib.AddValidTool("zeta");
        _lib.AddTool("_templates", new Dictionary<string, string> { ["reviewer/tool.yaml"] = "x" });

        var results = await _source.LoadAllAsync(Ct);

        Assert.Equal(["alpha", "broken", "zeta"], results.Select(r => r.ToolId));
        Assert.True(results[0].IsValid);
        Assert.False(results[1].IsValid);
        Assert.True(results[2].IsValid);
    }

    [Fact]
    public async Task LoadAll_on_a_missing_directory_returns_nothing()
    {
        var results = await new FileToolSource(Path.Combine(_lib.Root, "nope")).LoadAllAsync(Ct);

        Assert.Empty(results);
    }

    [Theory]
    [InlineData("^1.0.0", true)]
    [InlineData("1.x", true)]
    [InlineData("*", true)]
    [InlineData("1.2.0", true)]
    [InlineData("^2.0.0", false)]
    [InlineData("~1.1.0", false)]
    public async Task Checks_the_version_range(string range, bool satisfied)
    {
        _lib.AddValidTool("demo", "1.2.0");

        var result = await _source.ResolveAsync("demo", range, Ct);

        Assert.Equal(satisfied, result.IsValid);
        if (!satisfied)
        {
            Assert.Contains("1.2.0", result.Errors[0].Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Missing_tool_is_reported()
    {
        var result = await _source.ResolveAsync("does-not-exist", "*", Ct);

        Assert.False(result.IsValid);
        Assert.Contains("not found", result.Errors[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("Bad_Id")]
    [InlineData("")]
    public async Task Invalid_tool_ids_never_touch_the_file_system(string id)
    {
        var result = await _source.ResolveAsync(id, "*", Ct);

        Assert.False(result.IsValid);
        Assert.Contains("not a valid tool id", result.Errors[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_version_range_is_reported()
    {
        _lib.AddValidTool("demo");

        var result = await _source.ResolveAsync("demo", "latest", Ct);

        Assert.False(result.IsValid);
    }

    [Fact]
    public async Task Missing_manifest_is_reported()
    {
        _lib.AddTool("demo", new Dictionary<string, string> { ["SKILL.md"] = TempToolLibrary.Skill("demo") });

        var result = await _source.ResolveAsync("demo", "*", Ct);

        Assert.Contains(result.Errors, e => e.Path == "tool.yaml" && e.Message == "is missing");
    }

    [Fact]
    public async Task All_problems_across_files_are_reported_together()
    {
        _lib.AddTool("demo", new Dictionary<string, string>
        {
            ["tool.yaml"] = TempToolLibrary.Manifest("demo").Replace("format: findings", "format: linter"),
        });

        var result = await _source.ResolveAsync("demo", "*", Ct);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Path.StartsWith("tool.yaml", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.Path == "SKILL.md");
    }

    [Fact]
    public async Task Manifest_validation_errors_are_prefixed_with_the_file()
    {
        _lib.AddTool("demo", new Dictionary<string, string>
        {
            ["tool.yaml"] = TempToolLibrary.Manifest("demo").Replace("inputs: [change]", "inputs: [diff]"),
            ["SKILL.md"] = TempToolLibrary.Skill("demo"),
            ["output.schema.json"] = TempToolLibrary.ValidSchema,
        });

        var result = await _source.ResolveAsync("demo", "*", Ct);

        Assert.Contains(result.Errors, e => e.Path == "tool.yaml:inputs");
    }

    [Fact]
    public async Task Manifest_id_must_match_folder_name()
    {
        _lib.AddTool("demo", new Dictionary<string, string>
        {
            ["tool.yaml"] = TempToolLibrary.Manifest("other-name"),
            ["SKILL.md"] = TempToolLibrary.Skill("other-name"),
            ["output.schema.json"] = TempToolLibrary.ValidSchema,
        });

        var result = await _source.ResolveAsync("demo", "*", Ct);

        Assert.Contains(result.Errors, e => e.Path == "tool.yaml:id");
    }

    [Fact]
    public async Task Skill_name_must_match_tool_id()
    {
        _lib.AddTool("demo", new Dictionary<string, string>
        {
            ["tool.yaml"] = TempToolLibrary.Manifest("demo"),
            ["SKILL.md"] = TempToolLibrary.Skill("something-else"),
            ["output.schema.json"] = TempToolLibrary.ValidSchema,
        });

        var result = await _source.ResolveAsync("demo", "*", Ct);

        Assert.Contains(result.Errors, e => e.Path == "SKILL.md:name");
    }

    [Fact]
    public async Task Missing_output_schema_file_is_reported()
    {
        _lib.AddTool("demo", new Dictionary<string, string>
        {
            ["tool.yaml"] = TempToolLibrary.Manifest("demo"),
            ["SKILL.md"] = TempToolLibrary.Skill("demo"),
        });

        var result = await _source.ResolveAsync("demo", "*", Ct);

        Assert.Contains(result.Errors, e => e.Path == "tool.yaml:output.schema");
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("[1, 2, 3]")]
    [InlineData("""{ "type": 42 }""")]
    public async Task Invalid_output_schema_is_reported(string schema)
    {
        _lib.AddTool("demo", new Dictionary<string, string>
        {
            ["tool.yaml"] = TempToolLibrary.Manifest("demo"),
            ["SKILL.md"] = TempToolLibrary.Skill("demo"),
            ["output.schema.json"] = schema,
        });

        var result = await _source.ResolveAsync("demo", "*", Ct);

        Assert.Contains(result.Errors, e => e.Path == "output.schema.json");
    }
}
