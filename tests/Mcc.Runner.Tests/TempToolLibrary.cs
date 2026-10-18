namespace Mcc.Runner.Tests;

/// <summary>A throwaway tools directory for tests. Deleted on dispose.</summary>
internal sealed class TempToolLibrary : IDisposable
{
    public const string ValidSchema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "required": ["findings"],
          "properties": { "findings": { "type": "array" } }
        }
        """;

    public TempToolLibrary()
    {
        Root = Path.Combine(Path.GetTempPath(), "mcc-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    public string Root { get; }

    public static string Manifest(string id, string version = "1.0.0") => $"""
        id: {id}
        version: {version}
        type: reviewer
        description: Test reviewer.
        inputs: [diff]
        output:
          schema: output.schema.json
          kind: findings
        permissions:
          outputs: [pr_review_comment]
        """;

    public static string Skill(string name) => $"""
        ---
        name: {name}
        description: Test reviewer.
        ---
        Review the diff.
        """;

    /// <summary>Writes a complete, valid reviewer tool and returns its directory.</summary>
    public string AddValidTool(string id, string version = "1.0.0") =>
        AddTool(id, new Dictionary<string, string>
        {
            ["tool.yaml"] = Manifest(id, version),
            ["SKILL.md"] = Skill(id),
            ["output.schema.json"] = ValidSchema,
        });

    public string AddTool(string folder, IReadOnlyDictionary<string, string> files)
    {
        var dir = Path.Combine(Root, folder);
        foreach (var (relative, content) in files)
        {
            Write(dir, relative, content);
        }

        return dir;
    }

    public static void Write(string dir, string relative, string content)
    {
        var path = Path.Combine(dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort; the OS temp folder gets cleaned eventually.
        }
    }
}
