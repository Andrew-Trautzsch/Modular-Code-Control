using System.ComponentModel;
using Mcc.Core.Serialization;
using Mcc.Runner.Tools;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

[Description("List the tools in the tools directory.")]
public sealed class ToolsListCommand(IAnsiConsole console) : AsyncCommand<CommonSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, CommonSettings settings, CancellationToken cancellationToken)
    {
        if (settings.ToolsDirectory is not { } toolsDir || !Directory.Exists(toolsDir))
        {
            console.MarkupLine("[red]No tools directory found.[/] Pass [bold]--tools <dir>[/] or set [bold]MCC_TOOLS[/].");
            return ExitCodes.Failed;
        }

        var results = await new FileToolSource(toolsDir).LoadAllAsync(cancellationToken);
        console.MarkupLine($"[grey]Tools in {Markup.Escape(toolsDir)}[/]");

        if (results.Count == 0)
        {
            console.MarkupLine("[yellow]No tools found.[/]");
            return ExitCodes.Ok;
        }

        var table = new Table().Border(TableBorder.Rounded).AddColumns(
            new TableColumn("Tool").NoWrap(),
            new TableColumn("Version").NoWrap(),
            new TableColumn("Abilities").NoWrap(),
            new TableColumn("Output").NoWrap(),
            new TableColumn("Hash").NoWrap(),
            new TableColumn("Description"));

        foreach (var result in results)
        {
            if (result.IsValid)
            {
                var m = result.Package.Manifest;
                table.AddRow(
                    Markup.Escape(m.Id),
                    Markup.Escape(m.Version),
                    m.Abilities.Count == 0 ? "[grey]none[/]" : string.Join(", ", m.Abilities.Select(a => a.ToSnakeCase())),
                    m.Output.Format.ToSnakeCase(),
                    $"[grey]{result.Package.ContentHash[..12]}[/]",
                    Markup.Escape(m.Description));
            }
            else
            {
                table.AddRow(
                    $"[red]{Markup.Escape(result.ToolId)}[/]",
                    "", "", "", "",
                    $"[red]invalid ({result.Errors.Count} problem{(result.Errors.Count == 1 ? "" : "s")}, see mcc validate)[/]");
            }
        }

        console.Write(table);
        return results.All(r => r.IsValid) ? ExitCodes.Ok : ExitCodes.Failed;
    }
}
