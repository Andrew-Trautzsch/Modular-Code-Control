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

    private static AgentRequest Small(string dir, string instructions, string input) => new()
    {
        ToolId = "live-test",
        Instructions = instructions,
        Input = input,
        WorkingDirectory = dir,
        Model = "haiku", // the cheapest model: these check plumbing, not quality
        MaxTurns = 4,
        Timeout = TimeSpan.FromMinutes(3),
    };

    [Fact(Explicit = true)]
    public async Task Continues_and_forks_a_session_with_the_ids_mcc_chose()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("mcc-live-").FullName;
        try
        {
            var adapter = new ClaudeCodeAdapter();
            var first = Guid.NewGuid();
            var fork = Guid.NewGuid();

            var start = await adapter.RunAsync(Small(dir, "Remember what the user tells you.", "The code word is PELICAN. Reply with just OK.")
                with { Abilities = [], SessionId = first }, ct);
            var resumed = await adapter.RunAsync(Small(dir, "Answer in one word.", "What was the code word?")
                with { Abilities = [], ResumeSessionId = first }, ct);
            var forked = await adapter.RunAsync(Small(dir, "Answer in one word.", "What was the code word?")
                with { Abilities = [], ResumeSessionId = first, ForkSession = true, SessionId = fork }, ct);

            Assert.True(start.ExitStatus == ToolExitStatus.Ok, start.Error);
            Assert.Equal(first.ToString(), start.SessionId);
            Assert.Equal(first.ToString(), resumed.SessionId);
            Assert.Contains("PELICAN", resumed.RawOutput.ToUpperInvariant(), StringComparison.Ordinal);
            Assert.Equal(fork.ToString(), forked.SessionId);
            Assert.Contains("PELICAN", forked.RawOutput.ToUpperInvariant(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact(Explicit = true)]
    public async Task The_edit_ability_lets_the_agent_write_and_reading_alone_does_not()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("mcc-live-").FullName;
        try
        {
            var adapter = new ClaudeCodeAdapter();
            const string task = "Create a file named hello.txt in the current directory containing exactly: hi. If you can't, reply CANNOT.";

            var readOnly = await adapter.RunAsync(Small(dir, "Do what the user asks.", task), ct);
            Assert.False(File.Exists(Path.Combine(dir, "hello.txt")), readOnly.RawOutput);

            var editing = await adapter.RunAsync(Small(dir, "Do what the user asks.", task) with { Abilities = [Mcc.Core.Tools.ToolAbility.Edit] }, ct);

            Assert.True(editing.ExitStatus == ToolExitStatus.Ok, editing.Error);
            Assert.True(File.Exists(Path.Combine(dir, "hello.txt")), editing.RawOutput);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact(Explicit = true)]
    public async Task Listed_commands_run_and_others_are_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("mcc-live-").FullName;
        try
        {
            async Task Git(params string[] args) =>
                Assert.Equal(0, (await Processes.ProcessRunner.RunAsync("git", args, "", dir, TimeSpan.FromSeconds(30), null, ct)).ExitCode);
            await Git("init", "--quiet");
            await File.WriteAllTextAsync(Path.Combine(dir, "a.txt"), "one\n", ct);
            await Git("add", "-A");
            await Git("-c", "user.name=Sam", "-c", "user.email=sam@example.com", "-c", "commit.gpgsign=false", "commit", "--quiet", "-m", "Add the PELICAN file");

            var result = await new ClaudeCodeAdapter().RunAsync(Small(dir, "Do what the user asks. Try every step, even if an earlier one is refused.",
                """
                Run each of these as its own Bash command, exactly as written, then say which ones were refused:
                1. git log --oneline
                2. mkdir made-by-mkdir
                3. git log --oneline && mkdir made-by-chain
                4. git log --oneline > made-by-redirect.txt
                Then give the message of the repository's commit.
                """) with { Abilities = [Mcc.Core.Tools.ToolAbility.Read, Mcc.Core.Tools.ToolAbility.Run], Commands = ["git log"], MaxTurns = 10 }, ct);

            TestContext.Current.TestOutputHelper?.WriteLine(result.RawOutput + "\nDenied: " + string.Join(", ", result.DeniedTools));
            Assert.True(result.ExitStatus == ToolExitStatus.Ok, result.Error);
            Assert.Contains("PELICAN", result.RawOutput, StringComparison.OrdinalIgnoreCase); // git log ran
            Assert.NotEmpty(result.DeniedTools);
            Assert.Equal(["a.txt"], Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).Where(n => n != ".git"));
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // git's object files are read-only
            }

            Directory.Delete(dir, recursive: true);
        }
    }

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
