using System.ComponentModel;
using Mcc.Adapters;
using Mcc.Adapters.ClaudeCode;
using Mcc.Adapters.Mock;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

public class CommonSettings : CommandSettings
{
    [CommandOption("--repo <PATH>")]
    [Description("Repository to work in. Defaults to the current directory.")]
    public string? Repo { get; init; }

    [CommandOption("--tools <DIR>")]
    [Description("Tools directory. Defaults to $MCC_TOOLS, then <repo>/.mcc/tools, then <repo>/tools.")]
    public string? Tools { get; init; }

    [CommandOption("--mock-responses <DIR>")]
    [Description("For instances using the mock adapter: directory of <tool-id>.json responses. Defaults to $MCC_MOCK_RESPONSES, then <repo>/.mcc/mock.")]
    public string? MockResponses { get; init; }

    public string StartDirectory => Path.GetFullPath(Repo ?? Directory.GetCurrentDirectory());

    public string? RepositoryRoot => Locations.FindRepositoryRoot(StartDirectory);

    public string? ToolsDirectory =>
        Locations.FindToolsDirectory(Tools, Environment.GetEnvironmentVariable(Locations.ToolsVariable), RepositoryRoot);

    /// <summary>Every adapter the CLI can run: Claude Code, and the mock for offline runs and demos.</summary>
    public AdapterRegistry Adapters()
    {
        var mockDir = MockResponses
            ?? Environment.GetEnvironmentVariable(Locations.MockResponsesVariable)
            ?? (RepositoryRoot is { } root ? Path.Combine(root, ".mcc", "mock") : null);
        var mock = !string.IsNullOrWhiteSpace(mockDir) && Directory.Exists(mockDir) ? MockAdapter.FromDirectory(mockDir) : new MockAdapter();
        return new AdapterRegistry(new ClaudeCodeAdapter(), mock);
    }
}
