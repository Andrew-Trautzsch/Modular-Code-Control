using System.ComponentModel;
using System.Text.Json;
using Mcc.Cli.Rendering;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Instances;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.GitHub;
using Mcc.Runner.Context;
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
        var instance = await LoadInstanceAsync(settings, cancellationToken);
        if (instance.Error is not null)
        {
            return Error(instance.Error);
        }

        var parsed = InstanceConfigParser.Parse(instance.Yaml!);
        if (!parsed.IsValid)
        {
            return Error($"{instance.Source} is invalid:\n" + string.Join('\n', parsed.Errors.Select(e => "  " + e)));
        }

        var (tools, toolsLabel) = ToolSource(settings);
        if (tools is null)
        {
            return Error("No tools directory found. Pass --tools <dir> or set MCC_TOOLS, or publish tools to the API and set MCC_API_URL.");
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
            InstanceHash = InstanceConfigHash.Compute(instance.Yaml!),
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
                request = request with { Trigger = pr.Trigger, Actor = pr.Actor ?? request.Actor, PullRequest = pr.Number };
            }
        }

        // Run
        RunResult result;
        if (settings.Json)
        {
            result = await new PipelineRunner(tools, settings.Adapters(), fileSink, publisher).RunAsync(request, cancellationToken);
            WriteJson(result);
            await UploadAsync(settings, telemetryDir, quiet: true, cancellationToken);
            return ExitCode(result);
        }

        console.MarkupLine($"[grey]Running {Markup.Escape(parsed.Value.Name)} with {Markup.Escape(parsed.Value.Adapter)} · config from {Markup.Escape(instance.Source)} · tools from {Markup.Escape(toolsLabel)}[/]");
        foreach (var note in instance.Notes)
        {
            console.MarkupLine($"[yellow]{Markup.Escape(note)}[/]");
        }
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

            return await new PipelineRunner(tools, settings.Adapters(), sink, publisher).RunAsync(request, cancellationToken);
        });

        if (tools is FallbackToolSource { FellBack.Count: > 0 } fallback)
        {
            foreach (var (toolId, reason) in fallback.FellBack)
            {
                var which = toolId == "(all)" ? "all tools" : toolId;
                console.MarkupLine($"[yellow]Used the tools folder for {Markup.Escape(which)}: {Markup.Escape(reason)}[/]");
            }
        }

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

    private sealed record LoadedInstance(string? Yaml, string Source, IReadOnlyList<string> Notes, string? Error = null);

    /// <summary>
    /// The instance config to run. A path means exactly that file. A name, with an API configured, means the
    /// instance's latest saved config (identified by the name and this repository's origin remote), falling back to
    /// the file when the API is unreachable or has no config saved. Without an API, the file.
    /// </summary>
    private static async Task<LoadedInstance> LoadInstanceAsync(RunSettings settings, CancellationToken ct)
    {
        var path = Locations.FindInstance(settings.Instance, settings.RepositoryRoot, Locations.HomeDirectory, out var searched);
        var notes = new List<string>();
        var isName = Identifiers.IsSlug(settings.Instance);
        var api = isName ? ApiConnection.Resolve(settings.ApiUrl, settings.ApiToken, out _) : null;
        if (api is not null)
        {
            var repo = await ChangeContextBuilder.DetectRepositoryAsync(settings.StartDirectory, ct);
            var fromApi = await api.Tools().GetInstanceAsync(settings.Instance, repo, ct);
            if (fromApi.Succeeded)
            {
                var latest = fromApi.Value!;
                if (path is not null && InstanceConfigHash.Compute(await File.ReadAllTextAsync(path, ct)) != latest.ContentHash)
                {
                    notes.Add($"{path} differs from the API's version {latest.Version} (a pull request may be waiting); pass the file's path to run it instead.");
                }

                return new LoadedInstance(latest.Yaml, $"API (version {latest.Version})", notes);
            }

            if (fromApi.Failure!.Kind != ApiFailureKind.NotFound || path is null)
            {
                notes.Add($"Config not taken from the API: {fromApi.Failure.Message}");
            }
        }

        if (path is null)
        {
            return new LoadedInstance(null, "", notes,
                $"Instance '{settings.Instance}' not found. Looked in:\n" + string.Join('\n', searched.Select(s => "  " + s)));
        }

        return new LoadedInstance(await File.ReadAllTextAsync(path, ct), path, notes);
    }

    /// <summary>
    /// Where the run's tools come from. <c>--tools</c> means exactly that folder. Otherwise, with an API configured, the
    /// API's published tools, falling back to the tools folder for tools it doesn't have or when it's unreachable.
    /// Without an API, the tools folder.
    /// </summary>
    private static (IToolSource? Source, string Label) ToolSource(RunSettings settings)
    {
        var toolsDir = settings.ToolsDirectory is { } dir && Directory.Exists(dir) ? dir : null;
        var files = toolsDir is null ? null : new FileToolSource(toolsDir);
        if (settings.Tools is not null)
        {
            return (files, toolsDir ?? settings.Tools);
        }

        var api = ApiConnection.Resolve(settings.ApiUrl, settings.ApiToken, out _);
        if (api is null)
        {
            return (files, toolsDir ?? "");
        }

        var label = toolsDir is null ? api.Url.ToString() : $"{api.Url} (fallback: {toolsDir})";
        return (new FallbackToolSource(new ApiToolSource(api.Tools()), files), label);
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
