using System.ComponentModel;
using Mcc.Runner.Telemetry;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

public class TelemetrySettings : CommandSettings
{
    [CommandOption("--telemetry <DIR>")]
    [Description("Local telemetry directory. Defaults to $MCC_TELEMETRY_DIR, then ~/.mcc/telemetry.")]
    public string? Telemetry { get; init; }

    [CommandOption("--api-url <URL>")]
    [Description("Dashboard API to upload to. Defaults to $MCC_API_URL.")]
    public string? ApiUrl { get; init; }

    [CommandOption("--api-token <TOKEN>")]
    [Description("API token. Prefer $MCC_API_TOKEN, which keeps the token out of shell history.")]
    public string? ApiToken { get; init; }

    public string TelemetryDirectory =>
        Locations.TelemetryDirectory(Telemetry, Environment.GetEnvironmentVariable(Locations.TelemetryVariable), Locations.HomeDirectory);
}

public sealed class ImportSettings : TelemetrySettings
{
    [CommandArgument(0, "<PATHS>")]
    [Description("events.jsonl files, folders containing them, or downloaded CI artifacts (.zip).")]
    public string[] Paths { get; init; } = [];
}

internal static class TelemetryOutput
{
    public static ApiConnection? RequireApi(IAnsiConsole console, TelemetrySettings settings)
    {
        var api = ApiConnection.Resolve(settings.ApiUrl, settings.ApiToken, out var error);
        if (api is null)
        {
            console.MarkupLine(error is null
                ? $"[red]No API configured.[/] Set [bold]{ApiConnection.UrlVariable}[/] and [bold]{ApiConnection.TokenVariable}[/], or pass [bold]--api-url[/]."
                : $"[red]{Markup.Escape(error)}[/]");
        }

        return api;
    }

    public static int Report(IAnsiConsole console, UploadResult result, string? pendingHint = null)
    {
        var parts = new List<string> { $"{result.Accepted} stored", $"{result.Duplicates} already there" };
        if (result.Rejected.Count > 0)
        {
            parts.Add($"[yellow]{result.Rejected.Count} rejected[/]");
        }

        if (result.Unreadable > 0)
        {
            parts.Add($"[yellow]{result.Unreadable} unreadable lines skipped[/]");
        }

        console.MarkupLine($"Sent {result.Sent} event{(result.Sent == 1 ? "" : "s")}: {string.Join(", ", parts)}.");
        foreach (var rejected in result.Rejected.Take(5))
        {
            console.MarkupLine($"  [yellow]{Markup.Escape(rejected)}[/]");
        }

        if (result.Error is not null)
        {
            console.MarkupLine($"[red]Stopped: {Markup.Escape(result.Error)}[/]");
            if (pendingHint is not null)
            {
                console.MarkupLine($"[grey]{Markup.Escape(pendingHint)}[/]");
            }

            return ExitCodes.Failed;
        }

        return ExitCodes.Ok;
    }
}

[Description("Upload telemetry that hasn't reached the dashboard API yet.")]
public sealed class TelemetryFlushCommand(IAnsiConsole console) : AsyncCommand<TelemetrySettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, TelemetrySettings settings, CancellationToken cancellationToken)
    {
        if (TelemetryOutput.RequireApi(console, settings) is not { } api)
        {
            return ExitCodes.Failed;
        }

        var result = await api.Uploader().FlushAsync(settings.TelemetryDirectory, cancellationToken);
        return TelemetryOutput.Report(console, result, "Nothing was lost: the events stay in the local buffer for the next flush.");
    }
}

[Description("Upload telemetry files, folders, or downloaded CI artifacts (.zip) to the dashboard API.")]
public sealed class TelemetryImportCommand(IAnsiConsole console) : AsyncCommand<ImportSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, ImportSettings settings, CancellationToken cancellationToken)
    {
        var missing = settings.Paths.Where(p => !File.Exists(p) && !Directory.Exists(p)).ToList();
        if (missing.Count > 0)
        {
            console.MarkupLine($"[red]Not found: {Markup.Escape(string.Join(", ", missing))}[/]");
            return ExitCodes.Failed;
        }

        if (TelemetryOutput.RequireApi(console, settings) is not { } api)
        {
            return ExitCodes.Failed;
        }

        var result = await api.Uploader().ImportAsync(settings.Paths, cancellationToken);
        return TelemetryOutput.Report(console, result, "Importing again is safe: events already stored are skipped.");
    }
}

[Description("Show the local telemetry buffer and the dashboard API connection.")]
public sealed class TelemetryStatusCommand(IAnsiConsole console) : AsyncCommand<TelemetrySettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, TelemetrySettings settings, CancellationToken cancellationToken)
    {
        var dir = settings.TelemetryDirectory;
        var eventsPath = Path.Combine(dir, "events.jsonl");
        var total = File.Exists(eventsPath) ? File.ReadLines(eventsPath).Count(l => l.Trim().Length > 0) : 0;
        console.MarkupLine($"Local buffer: [bold]{Markup.Escape(eventsPath)}[/] ({total} event{(total == 1 ? "" : "s")})");

        var api = ApiConnection.Resolve(settings.ApiUrl, settings.ApiToken, out var error);
        if (api is null)
        {
            console.MarkupLine(error is null
                ? $"API: [grey]not configured (set {ApiConnection.UrlVariable} and {ApiConnection.TokenVariable})[/]"
                : $"API: [red]{Markup.Escape(error)}[/]");
            return error is null ? ExitCodes.Ok : ExitCodes.Failed;
        }

        var uploader = api.Uploader();
        var pending = await uploader.CountPendingAsync(dir, cancellationToken);
        var problem = await uploader.CheckAsync(cancellationToken);
        console.MarkupLine($"API: [bold]{Markup.Escape(api.Url.ToString())}[/] {(problem is null ? "[green]reachable[/]" : $"[red]{Markup.Escape(problem)}[/]")}");
        console.MarkupLine($"Waiting to upload: [bold]{pending}[/] event{(pending == 1 ? "" : "s")}");
        return ExitCodes.Ok;
    }
}
