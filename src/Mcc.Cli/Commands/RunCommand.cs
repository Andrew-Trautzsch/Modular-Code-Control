using System.ComponentModel;
using System.Text.Json;
using Mcc.Cli.Rendering;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Instances;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.GitHub;
using Mcc.Runner.Execution;
using Mcc.Runner.Outputs;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

public sealed class RunSettings : CommonSettings
{
    [CommandArgument(0, "<INSTANCE>")]
    [Description("Instance name (looked up in <repo>/.mcc/instances/, then ~/.mcc/instances/) or path to its YAML file.")]
    public string Instance { get; init; } = "";

    [CommandOption("-d|--diff <REF>")]
    [Description("What to compare against. HEAD (default) reviews uncommitted changes; a branch like main reviews everything since the branch point.")]
    [DefaultValue("HEAD")]
    public string Diff { get; init; } = "HEAD";

    [CommandOption("--mode <MODE>")]
    [Description("local (default) or repo.")]
    [DefaultValue("local")]
    public string Mode { get; init; } = "local";

    [CommandOption("--telemetry <DIR>")]
    [Description("Where to write telemetry. Defaults to $MCC_TELEMETRY_DIR, then ~/.mcc/telemetry.")]
    public string? Telemetry { get; init; }

    [CommandOption("--api-url <URL>")]
    [Description("Dashboard API to upload telemetry to after the run. Defaults to $MCC_API_URL; without one, telemetry stays local.")]
    public string? ApiUrl { get; init; }

    [CommandOption("--api-token <TOKEN>")]
    [Description("API token. Prefer $MCC_API_TOKEN, which keeps the token out of shell history.")]
    public string? ApiToken { get; init; }

    [CommandOption("--dry-run")]
    [Description("In repo mode: show what would be posted to the pull request without posting it.")]
    public bool DryRun { get; init; }

    [CommandOption("--json")]
    [Description("Print the result as JSON instead of text.")]
    public bool Json { get; init; }

    public override ValidationResult Validate() =>
        Mode is "local" or "repo" ? ValidationResult.Success() : ValidationResult.Error("--mode must be local or repo");
}

[Description("Run an instance on the current change and print its findings.")]
public sealed class RunCommand(IAnsiConsole console) : AsyncCommand<RunSettings>
{
    private static readonly JsonSerializerOptions IndentedJson = new(MccJson.Options) { WriteIndented = true };
    private static readonly HttpClient GitHubHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    public override async Task<int> ExecuteAsync(CommandContext context, RunSettings settings, CancellationToken cancellationToken)
    {
        // Instance and tools
        var instancePath = Locations.FindInstance(settings.Instance, settings.RepositoryRoot, Locations.HomeDirectory, out var searched);
        if (instancePath is null)
        {
            return Error($"Instance '{settings.Instance}' not found. Looked in:\n" + string.Join('\n', searched.Select(s => "  " + s)));
        }

        var parsed = InstanceConfigParser.Parse(await File.ReadAllTextAsync(instancePath, cancellationToken));
        if (!parsed.IsValid)
        {
            return Error($"{instancePath} is invalid:\n" + string.Join('\n', parsed.Errors.Select(e => "  " + e)));
        }

        if (settings.ToolsDirectory is not { } toolsDir || !Directory.Exists(toolsDir))
        {
            return Error("No tools directory found. Pass --tools <dir> or set MCC_TOOLS.");
        }

        var telemetryDir = Locations.TelemetryDirectory(settings.Telemetry, Environment.GetEnvironmentVariable(Locations.TelemetryVariable), Locations.HomeDirectory);
        var fileSink = new JsonlTelemetrySink(telemetryDir);
        var request = new RunRequest
        {
            Instance = parsed.Value,
            Mode = settings.Mode == "repo" ? RunMode.Repo : RunMode.Local,
            RepositoryPath = settings.StartDirectory,
            BaseRef = settings.Diff,
            Actor = Environment.UserName,
        };

        // Repo mode publishes to the pull request GitHub Actions is running for; anywhere else it only previews.
        IOutputPublisher? publisher = null;
        string? notPublishing = null;
        if (request.Mode == RunMode.Repo && settings.DryRun)
        {
            notPublishing = "--dry-run";
        }
        else if (request.Mode == RunMode.Repo)
        {
            var pr = PullRequestContext.FromEnvironment(Environment.GetEnvironmentVariable, out notPublishing);
            if (pr is not null)
            {
                publisher = new GitHubPublisher(GitHubHttp, pr);
                request = request with { Trigger = pr.Trigger, Actor = pr.Actor ?? request.Actor };
            }
        }

        // Run
        RunResult result;
        if (settings.Json)
        {
            result = await new PipelineRunner(new FileToolSource(toolsDir), settings.Adapters(), fileSink, publisher).RunAsync(request, cancellationToken);
            WriteJson(result);
            await UploadAsync(settings, telemetryDir, quiet: true, cancellationToken);
            return ExitCode(result);
        }

        console.MarkupLine($"[grey]Running {Markup.Escape(parsed.Value.Name)} with {Markup.Escape(parsed.Value.Adapter)} · tools from {Markup.Escape(toolsDir)}[/]");
        result = await console.Status().StartAsync("Starting…", async status =>
        {
            var done = 0;
            var total = 0;
            var sink = new ProgressTelemetrySink(fileSink, e =>
            {
                switch (e)
                {
                    case RunStarted started:
                        total = started.ResolvedTools.Count;
                        status.Status($"Running {total} tool{(total == 1 ? "" : "s")}…");
                        break;
                    case ToolCompleted completed:
                        RunRenderer.ToolCompleted(console, completed);
                        status.Status($"Running tools… {++done} of {total} finished");
                        break;
                    case ToolSkipped skipped:
                        RunRenderer.ToolSkipped(console, skipped);
                        total--;
                        break;
                }
            });

            return await new PipelineRunner(new FileToolSource(toolsDir), settings.Adapters(), sink, publisher).RunAsync(request, cancellationToken);
        });

        console.WriteLine();
        if (result.Status == RunStatus.Failed)
        {
            console.MarkupLine($"[red]Run failed:[/] {Markup.Escape(result.Error ?? "unknown error")}");
            console.MarkupLine($"[grey]Run {result.RunId} · telemetry: {Markup.Escape(fileSink.EventsPath)}[/]");
            await UploadAsync(settings, telemetryDir, quiet: false, cancellationToken);
            return ExitCodes.Failed;
        }

        RunRenderer.Header(console, parsed.Value.Name, result);
        console.WriteLine();
        RunRenderer.Findings(console, result.Findings);
        if (request.Mode == RunMode.Repo)
        {
            if (notPublishing is not null)
            {
                console.MarkupLine($"[grey]Not publishing to GitHub: {Markup.Escape(notPublishing)}[/]");
            }

            RunRenderer.Outputs(console, result, previewOnly: publisher is null);
        }

        RunRenderer.Summary(console, result, fileSink.EventsPath);
        await UploadAsync(settings, telemetryDir, quiet: false, cancellationToken);
        return ExitCode(result);
    }

    /// <summary>
    /// Uploads this run's telemetry (and anything left over from earlier runs) when an API is configured. Never
    /// changes the run's outcome: if the upload fails, the events stay in the local buffer for <c>mcc telemetry flush</c>.
    /// </summary>
    private async Task UploadAsync(RunSettings settings, string telemetryDir, bool quiet, CancellationToken cancellationToken)
    {
        var api = ApiConnection.Resolve(settings.ApiUrl, settings.ApiToken, out var error);
        if (api is null)
        {
            if (error is not null && !quiet)
            {
                console.MarkupLine($"[yellow]Telemetry not uploaded: {Markup.Escape(error)}[/]");
            }

            return;
        }

        var upload = await api.Uploader().FlushAsync(telemetryDir, cancellationToken);
        if (quiet)
        {
            return;
        }

        console.MarkupLine(upload.Succeeded
            ? $"[grey]Telemetry uploaded to {Markup.Escape(api.Url.ToString())}: {upload.Accepted} new event{(upload.Accepted == 1 ? "" : "s")}.[/]"
            : $"[yellow]Telemetry not uploaded: {Markup.Escape(upload.Error!)}. It's kept locally; run `mcc telemetry flush` later.[/]");
    }

    private static int ExitCode(RunResult result) => result.Status switch
    {
        RunStatus.Failed => ExitCodes.Failed,
        _ when result.ToolRuns.Any(r => r.Verdict == Verdict.Fail) => ExitCodes.GateFailed,
        RunStatus.Partial => ExitCodes.Partial,
        _ => ExitCodes.Ok,
    };

    /// <summary>Everything a script needs, without the diff text.</summary>
    private void WriteJson(RunResult result)
    {
        var output = new
        {
            result.RunId,
            result.Status,
            result.Error,
            Base = result.Change?.BaseRef,
            HeadSha = result.Change?.HeadSha,
            CommitSha = result.Change?.CommitSha,
            ChangedFiles = result.Change?.ChangedFiles.Select(f => f.Path),
            result.Findings,
            result.ToolRuns,
            result.Skipped,
            OutputPlan = new
            {
                InlineComments = result.OutputPlan.InlineComments.Select(f => f.FindingId),
                SummaryFindings = result.OutputPlan.SummaryFindings.Select(f => f.FindingId),
                result.OutputPlan.Statuses,
            },
            result.Outputs,
            result.OutputErrors,
            result.Usage,
            result.DurationMs,
        };

        // Raw writer: Spectre would otherwise wrap long JSON lines at the console width.
        console.Profile.Out.Writer.WriteLine(JsonSerializer.Serialize(output, IndentedJson));
    }

    private int Error(string message)
    {
        console.MarkupLine($"[red]{Markup.Escape(message)}[/]");
        return ExitCodes.Failed;
    }
}
