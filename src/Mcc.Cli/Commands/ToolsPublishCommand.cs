using System.ComponentModel;
using Mcc.Runner.Tools;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

public sealed class ToolsPublishSettings : CommonSettings
{
    [CommandArgument(0, "[TOOLS]")]
    [Description("Tool ids to publish. Defaults to every tool in the tools directory.")]
    public string[] ToolIds { get; init; } = [];

    [CommandOption("--api-url <URL>")]
    [Description("Dashboard API to publish to. Defaults to $MCC_API_URL.")]
    public string? ApiUrl { get; init; }

    [CommandOption("--api-token <TOKEN>")]
    [Description("API token. Prefer $MCC_API_TOKEN, which keeps the token out of shell history.")]
    public string? ApiToken { get; init; }
}

[Description("Publish tool folders to the dashboard API's database, making each one its tool's live version.")]
public sealed class ToolsPublishCommand(IAnsiConsole console) : AsyncCommand<ToolsPublishSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ToolsPublishSettings settings, CancellationToken cancellationToken)
    {
        if (settings.ToolsDirectory is not { } toolsDir || !Directory.Exists(toolsDir))
        {
            console.MarkupLine("[red]No tools directory found.[/] Pass [bold]--tools <dir>[/] or set [bold]MCC_TOOLS[/].");
            return ExitCodes.Failed;
        }

        var api = ApiConnection.Resolve(settings.ApiUrl, settings.ApiToken, out var error);
        if (api is null)
        {
            console.MarkupLine(error is null
                ? $"[red]No API configured.[/] Set [bold]{ApiConnection.UrlVariable}[/] and [bold]{ApiConnection.TokenVariable}[/], or pass [bold]--api-url[/]."
                : $"[red]{Markup.Escape(error)}[/]");
            return ExitCodes.Failed;
        }

        var all = await new FileToolSource(toolsDir).LoadAllAsync(cancellationToken);
        var unknown = settings.ToolIds.Where(id => all.All(r => r.ToolId != id)).ToList();
        if (unknown.Count > 0)
        {
            console.MarkupLine($"[red]Not in {Markup.Escape(toolsDir)}:[/] {Markup.Escape(string.Join(", ", unknown))}");
            return ExitCodes.Failed;
        }

        var selected = settings.ToolIds.Length == 0 ? all : [.. all.Where(r => settings.ToolIds.Contains(r.ToolId))];
        if (selected.Count == 0)
        {
            console.MarkupLine($"[yellow]No tools found in {Markup.Escape(toolsDir)}.[/]");
            return ExitCodes.Ok;
        }

        console.MarkupLine($"[grey]Publishing from {Markup.Escape(toolsDir)} to {Markup.Escape(api.Url.ToString())}[/]");
        var client = api.Tools();
        var failed = 0;
        foreach (var tool in selected)
        {
            var name = Markup.Escape(tool.ToolId);
            if (!tool.IsValid)
            {
                failed++;
                console.MarkupLine($"[red]✗ {name}[/] is invalid, not published:");
                WriteDetails(tool.Errors.Select(e => e.ToString()));
                continue;
            }

            var package = tool.Package;
            var result = await client.PublishAsync(package, cancellationToken);
            if (!result.Succeeded)
            {
                failed++;
                console.MarkupLine($"[red]✗ {name} {Markup.Escape(package.Version)}[/]: {Markup.Escape(result.Failure!.Message)}");
                WriteDetails(result.Failure.Details);
                if (result.Failure.Kind == ApiFailureKind.Unreachable)
                {
                    break;
                }

                continue;
            }

            var published = result.Value!;
            var hash = $"[grey]{published.ContentHash[..12]}[/]";
            console.MarkupLine(!published.Created
                ? $"[grey]= {name} {Markup.Escape(published.Version)} is already live, unchanged[/] {hash}"
                : published.PreviouslyLive is { } previous
                    ? $"[green]✓ {name} {Markup.Escape(published.Version)}[/] is live (was {Markup.Escape(previous)}) {hash}"
                    : $"[green]✓ {name} {Markup.Escape(published.Version)}[/] is live {hash}");
        }

        return failed == 0 ? ExitCodes.Ok : ExitCodes.Failed;
    }

    private void WriteDetails(IEnumerable<string> details)
    {
        foreach (var detail in details)
        {
            console.MarkupLine($"    [grey]{Markup.Escape(detail)}[/]");
        }
    }
}
