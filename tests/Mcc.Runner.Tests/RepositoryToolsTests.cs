using System.Text.Json;
using Mcc.Core.Findings;
using Mcc.Core.Pipelines;
using Mcc.Runner.Tools;

namespace Mcc.Runner.Tests;

/// <summary>Checks the tools, templates, and instance configs committed to this repository.</summary>
public class RepositoryToolsTests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string ToolsDir = Path.Combine(RepoRoot, "tools");
    private static readonly string TemplatesDir = Path.Combine(ToolsDir, "_templates");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MCC.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("could not find the repository root (MCC.slnx)");
    }

    [Fact]
    public async Task Starter_tools_are_valid()
    {
        var results = await new FileToolSource(ToolsDir).LoadAllAsync(Ct);

        Assert.All(results, r => Assert.True(r.IsValid, $"{r.ToolId}: {string.Join("; ", r.Errors)}"));
        Assert.Contains(results, r => r.ToolId == "security-review");
        Assert.Contains(results, r => r.ToolId == "correctness-review");
        Assert.Contains(results, r => r.ToolId == Pipeline.DefaultTrack.Id);
    }

    [Theory]
    [InlineData("reviewer", "example-reviewer")]
    [InlineData("gate", "example-gate")]
    [InlineData("fixer", "example-fixer")]
    [InlineData("generator", "example-generator")]
    public async Task Templates_are_valid_once_copied_into_place(string template, string id)
    {
        // Templates live under _templates/<type>/ (skipped by the loader); copied to tools/<id>/ they must load.
        using var lib = new TempToolLibrary();
        var target = Path.Combine(lib.Root, id);
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(Path.Combine(TemplatesDir, template)))
        {
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        }

        var result = await new FileToolSource(lib.Root).ResolveAsync(id, "*", Ct);

        Assert.True(result.IsValid, string.Join("; ", result.Errors));
    }

    [Theory]
    [InlineData("security-review")]
    [InlineData("correctness-review")]
    public void Reviewers_use_the_template_findings_schema(string tool)
    {
        var template = File.ReadAllText(Path.Combine(TemplatesDir, "reviewer", "output.schema.json")).ReplaceLineEndings("\n");
        var copy = File.ReadAllText(Path.Combine(ToolsDir, tool, "output.schema.json")).ReplaceLineEndings("\n");

        Assert.Equal(template, copy);
    }

    [Fact]
    public void Findings_schema_accepts_every_category_family_and_matches_the_mcc_contract()
    {
        Assert.True(OutputSchema.TryBuild(File.ReadAllText(Path.Combine(TemplatesDir, "reviewer", "output.schema.json")), out var schema, out var error), error);

        foreach (var family in Category.Families.Keys)
        {
            var output = Findings($"\"{family}.sub-cat\"");
            Assert.True(schema.Evaluate(output.RootElement).IsValid, family);
            Assert.True(ToolOutputParser.ParseFindings(output.RootElement.GetRawText()).IsValid, family);
        }

        // Both reject what MCC rejects.
        var badCategory = Findings("\"bugs.null\"");
        Assert.False(schema.Evaluate(badCategory.RootElement).IsValid);
        Assert.False(ToolOutputParser.ParseFindings(badCategory.RootElement.GetRawText()).IsValid);
    }

    [Fact]
    public void Gate_template_schema_matches_the_verdict_contract()
    {
        Assert.True(OutputSchema.TryBuild(File.ReadAllText(Path.Combine(TemplatesDir, "gate", "output.schema.json")), out var schema, out var error), error);

        using var output = JsonDocument.Parse("""{ "verdict": "fail", "reason": "Migration drops a column.", "findings": [] }""");

        Assert.True(schema.Evaluate(output.RootElement).IsValid);
        Assert.True(ToolOutputParser.ParseVerdict(output.RootElement.GetRawText()).IsValid);
    }

    [Fact]
    public async Task Repository_pipelines_are_valid_and_their_tools_and_tracks_resolve()
    {
        var files = Directory.GetFiles(Path.Combine(RepoRoot, ".mcc", "instances"), "*.yaml");
        Assert.NotEmpty(files);

        var tools = new FileToolSource(ToolsDir);
        foreach (var file in files)
        {
            var parsed = PipelineParser.Parse(await File.ReadAllTextAsync(file, Ct));
            Assert.True(parsed.IsValid, $"{file}: {string.Join("; ", parsed.Errors)}");

            foreach (var reference in parsed.Value.AllReferences)
            {
                var resolved = await tools.ResolveAsync(reference.Id, reference.Version, Ct);
                Assert.True(resolved.IsValid, $"{file}: {reference.Id}: {string.Join("; ", resolved.Errors)}");
            }
        }
    }

    [Fact]
    public async Task The_example_pipeline_for_reviewed_repositories_is_valid()
    {
        var parsed = PipelineParser.Parse(await File.ReadAllTextAsync(Path.Combine(RepoRoot, "examples", "github-action", "pr-review.yaml"), Ct));

        Assert.True(parsed.IsValid, string.Join("; ", parsed.Errors));
        Assert.Equal(Pipeline.DefaultTrack, parsed.Value.Track);
    }

    private static JsonDocument Findings(string category) => JsonDocument.Parse($$"""
        { "findings": [ { "file": "src/a.cs", "line_start": 3, "severity": "medium", "category": {{category}},
                          "confidence": 0.7, "title": "Something", "message": "Details." } ] }
        """);
}
