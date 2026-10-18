using Mcc.Adapters.ClaudeCode;
using Mcc.Core;

namespace Mcc.Adapters.Tests;

/// <summary>
/// Calls the real Claude Code, using the logged-in account's usage. Explicit: never runs with the normal suite.
/// Run with: <c>dotnet test --project tests/Mcc.Adapters.Tests -- --explicit only</c>
/// </summary>
public class ClaudeCodeLiveTests
{
    // Declares a meta-schema like real tool schemas do, so the live test covers how the adapter passes it on.
    private const string Schema = """
        {
          "$schema": "https://json-schema.org/draft/2020-12/schema",
          "type": "object",
          "required": ["findings"],
          "properties": {
            "findings": {
              "type": "array",
              "items": {
                "type": "object",
                "required": ["file", "line_start", "title"],
                "properties": {
                  "file": { "type": "string" },
                  "line_start": { "type": "integer" },
                  "title": { "type": "string" }
                }
              }
            }
          }
        }
        """;

    [Fact(Explicit = true)]
    public async Task Reviews_a_tiny_file_read_only()
    {
        var repo = Directory.CreateTempSubdirectory("mcc-live-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(repo, "calc.py"), "def add(a, b):\n    return a - b\n", TestContext.Current.CancellationToken);

            var result = await new ClaudeCodeAdapter().RunAsync(new AgentRequest
            {
                ToolId = "live-test",
                Instructions = "You review code for bugs. Report each bug as a finding with the file, line, and a short title.",
                Input = "Review calc.py.",
                WorkingDirectory = repo,
                OutputSchema = Schema,
                MaxTurns = 5,
                Timeout = TimeSpan.FromMinutes(3),
            }, TestContext.Current.CancellationToken);

            Assert.True(result.ExitStatus == ToolExitStatus.Ok, result.Error);
            Assert.True(result.Output!.Value.GetProperty("findings").GetArrayLength() > 0, result.RawOutput);
            Assert.NotNull(result.Model);

            // Read-only: the agent had no way to change the file.
            Assert.Equal("def add(a, b):\n    return a - b\n", await File.ReadAllTextAsync(Path.Combine(repo, "calc.py"), TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(repo, recursive: true);
        }
    }
}
