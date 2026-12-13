using System.ComponentModel;
using Mcc.Runner.Context;
using Mcc.Runner.Tools;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

public sealed class InstancesPublishSettings : CommonSettings
{
    [CommandArgument(0, "[INSTANCES]")]
    [Description("Pipeline names to publish. Defaults to every file in <repo>/.mcc/instances/.")]
    public string[] Names { get; init; } = [];

    [CommandOption("--api-url <URL>")]
    [Description("Dashboard API to publish to. Defaults to $MCC_API_URL.")]
    public string? ApiUrl { get; init; }

    [CommandOption("--api-token <TOKEN>")]
    [Description("API token. Prefer $MCC_API_TOKEN, which keeps the token out of shell history.")]
    public string? ApiToken { get; init; }
}

[Description("Import the repository's pipelines (.mcc/instances/) into the dashboard API as each one's latest version.")]
public sealed class InstancesPublishCommand(IAnsiConsole console) : AsyncCommand<InstancesPublishSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, InstancesPublishSettings settings, CancellationToken cancellationToken)
    {
        if (settings.RepositoryRoot is not { } root)
        {
            console.MarkupLine("[red]Not inside a git repository.[/] Run this from the repository whose .mcc/instances/ you want to publish, or pass [bold]--repo[/].");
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

        var files = Locations.ListInstances(root)
            .Select(path => (Name: Path.GetFileNameWithoutExtension(path), Path: path))
            .ToList();
        var unknown = settings.Names.Where(n => files.All(f => f.Name != n)).ToList();
        if (unknown.Count > 0)
        {
            console.MarkupLine($"[red]Not in {Markup.Escape(Locations.InstancesDirectory(root))}:[/] {Markup.Escape(string.Join(", ", unknown))}");
            return ExitCodes.Failed;
        }

        var selected = settings.Names.Length == 0 ? files : [.. files.Where(f => settings.Names.Contains(f.Name))];
        if (selected.Count == 0)
        {
            console.MarkupLine($"[yellow]No instance configs in {Markup.Escape(Locations.InstancesDirectory(root))}.[/]");
            return ExitCodes.Ok;
        }

        var repo = await ChangeContextBuilder.DetectRepositoryAsync(root, cancellationToken);
        console.MarkupLine($"[grey]Publishing {(repo is null ? "local-only instances (no origin remote)" : $"{Markup.Escape(repo)}'s instances")} to {Markup.Escape(api.Url.ToString())}[/]");

        var client = api.Tools();
        var failed = 0;
        foreach (var (name, path) in selected)
        {
            var result = await client.PublishInstanceAsync(repo, await File.ReadAllTextAsync(path, cancellationToken), cancellationToken);
            if (!result.Succeeded)
            {
                failed++;
                console.MarkupLine($"[red]✗ {Markup.Escape(name)}[/]: {Markup.Escape(result.Failure!.Message)}");
                foreach (var detail in result.Failure.Details)
                {
                    console.MarkupLine($"    [grey]{Markup.Escape(detail)}[/]");
                }

                if (result.Failure.Kind == ApiFailureKind.Unreachable)
                {
                    break;
                }

                continue;
            }

            var version = result.Value!;
            console.MarkupLine(version.Created
                ? $"[green]✓ {Markup.Escape(version.Name)}[/] saved as version {version.Version}"
                : $"[grey]= {Markup.Escape(version.Name)} is already at version {version.Version}, unchanged[/]");
        }

        return failed == 0 ? ExitCodes.Ok : ExitCodes.Failed;
    }
}
