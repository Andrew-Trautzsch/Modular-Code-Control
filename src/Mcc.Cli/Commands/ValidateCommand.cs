using System.ComponentModel;
using Mcc.Core.Pipelines;
using Mcc.Core.Tools;
using Mcc.Runner.Tools;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

public sealed class ValidateSettings : CommonSettings
{
    [CommandArgument(0, "[INSTANCES]")]
    [Description("Pipeline files to check. Defaults to every file in <repo>/.mcc/instances/.")]
    public string[] Instances { get; init; } = [];
}

[Description("Check every tool and pipeline, and that each pipeline's tools, tracks, and adapter exist.")]
public sealed class ValidateCommand(IAnsiConsole console) : AsyncCommand<ValidateSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ValidateSettings settings, CancellationToken cancellationToken)
    {
        var problems = 0;

        // Tools
        var toolsDir = settings.ToolsDirectory;
        IToolSource? tools = null;
        if (toolsDir is null || !Directory.Exists(toolsDir))
        {
            console.MarkupLine("[red]✗[/] No tools directory found. Pass [bold]--tools <dir>[/] or set [bold]MCC_TOOLS[/].");
            problems++;
        }
        else
        {
            tools = new FileToolSource(toolsDir);
            console.MarkupLine($"[bold]Tools[/] [grey]({Markup.Escape(toolsDir)})[/]");
            var results = await tools.LoadAllAsync(cancellationToken);
            if (results.Count == 0)
            {
                console.MarkupLine("  [yellow]no tools found[/]");
            }

            foreach (var result in results)
            {
                problems += Report(result.IsValid, result.IsValid ? $"{result.ToolId} {result.Package.Version}" : result.ToolId,
                    result.Errors.Select(e => e.ToString()));
            }
        }

        // Pipelines
        var instanceFiles = settings.Instances.Length > 0
            ? [.. settings.Instances.Select(Path.GetFullPath)]
            : settings.RepositoryRoot is { } root ? Locations.ListInstances(root) : [];

        console.WriteLine();
        console.MarkupLine("[bold]Pipelines[/]");
        if (instanceFiles.Count == 0)
        {
            console.MarkupLine("  [grey]none found in .mcc/instances/[/]");
        }

        var adapterNames = settings.Adapters().Names;
        foreach (var file in instanceFiles)
        {
            var errors = new List<string>();
            Pipeline? config = null;
            if (!File.Exists(file))
            {
                errors.Add("file does not exist");
            }
            else
            {
                var parsed = PipelineParser.Parse(await File.ReadAllTextAsync(file, cancellationToken));
                errors.AddRange(parsed.Errors.Select(e => e.ToString()));
                config = parsed.Value;
            }

            if (config is not null && errors.Count == 0)
            {
                if (!adapterNames.Contains(config.Adapter))
                {
                    errors.Add($"adapter: '{config.Adapter}' is not available (available: {string.Join(", ", adapterNames)})");
                }

                if (tools is not null)
                {
                    foreach (var reference in config.AllReferences)
                    {
                        var resolved = await tools.ResolveAsync(reference.Id, reference.Version, cancellationToken);
                        errors.AddRange(resolved.Errors.Select(e => $"{reference.Id}: {e}"));
                    }
                }
            }

            problems += Report(errors.Count == 0, Path.GetFileName(file), errors);
        }

        console.WriteLine();
        console.MarkupLine(problems == 0 ? "[green]Everything is valid.[/]" : $"[red]{problems} item{(problems == 1 ? "" : "s")} with problems.[/]");
        return problems == 0 ? ExitCodes.Ok : ExitCodes.Failed;
    }

    private int Report(bool ok, string name, IEnumerable<string> errors)
    {
        console.MarkupLine(ok ? $"  [green]✓[/] {Markup.Escape(name)}" : $"  [red]✗ {Markup.Escape(name)}[/]");
        foreach (var error in errors)
        {
            console.MarkupLine($"      [red]{Markup.Escape(error)}[/]");
        }

        return ok ? 0 : 1;
    }
}
