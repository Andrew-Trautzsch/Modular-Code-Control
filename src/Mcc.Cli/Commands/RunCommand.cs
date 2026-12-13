using System.ComponentModel;
using System.Text.Json;
using Mcc.Cli.Rendering;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Instances;
using Mcc.Core.Pipelines;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.GitHub;
using Mcc.Runner.Context;
using Mcc.Runner.Execution;
using Mcc.Runner.Inputs;
using Mcc.Runner.Outputs;
using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

public sealed class RunSettings : CommonSettings
{
    [CommandArgument(0, "<PIPELINE>")]
    [Description("Pipeline name (looked up in <repo>/.mcc/instances/, then ~/.mcc/instances/) or path to its YAML file.")]
    public string Pipeline { get; init; } = "";

    [CommandOption("-t|--task <TEXT>")]
    [Description("What the pipeline should do, for pipelines and tools that take a task.")]
    public string? Task { get; init; }

    [CommandOption("--task-file <PATH>")]
    [Description("Read the task from a file instead (e.g. a longer description in Markdown).")]
    public string? TaskFile { get; init; }

    [CommandOption("-d|--diff <REF>")]
    [Description("What to compare against. HEAD (default) means uncommitted changes; a branch like main means everything since the branch point.")]
    [DefaultValue("HEAD")]
    public string Diff { get; init; } = "HEAD";

    [CommandOption("--pr <NUMBER>")]
    [Description("A pull request in this repository (its origin remote) to fetch GitHub data from, for tools with github: inputs. Needs GITHUB_TOKEN or GH_TOKEN.")]
    public int? PullRequest { get; init; }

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

    public override ValidationResult Validate()
    {
        if (Mode is not ("local" or "repo"))
        {
            return ValidationResult.Error("--mode must be local or repo");
        }

        if (Task is not null && TaskFile is not null)
        {
            return ValidationResult.Error("pass the task with --task or --task-file, not both");
        }

        return PullRequest is <= 0 ? ValidationResult.Error("--pr must be a pull request number") : ValidationResult.Success();
    }
}

[Description("Run a pipeline in this repository: on the current change, a task, or both.")]
public sealed class RunCommand(IAnsiConsole console) : AsyncCommand<RunSettings>
{
    private static readonly JsonSerializerOptions IndentedJson = new(MccJson.Options) { WriteIndented = true };
    private static readonly HttpClient GitHubHttp = new() { Timeout = TimeSpan.FromSeconds(60) };

    public override async Task<int> ExecuteAsync(CommandContext context, RunSettings settings, CancellationToken cancellationToken)
    {
        // Pipeline and tools
        var loaded = await LoadPipelineAsync(settings, cancellationToken);
        if (loaded.Error is not null)
        {
            return Error(loaded.Error);
        }

        var parsed = PipelineParser.Parse(loaded.Yaml!);
        if (!parsed.IsValid)
        {
            return Error($"{loaded.Source} is invalid:\n" + string.Join('\n', parsed.Errors.Select(e => "  " + e)));
        }

        var pipeline = parsed.Value;
        var (tools, toolsLabel) = ToolSource(settings);
        if (tools is null)
        {
            return Error("No tools directory found. Pass --tools <dir> or set MCC_TOOLS, or publish tools to the API and set MCC_API_URL.");
        }

        string? task = settings.Task;
        if (settings.TaskFile is { } taskFile)
        {
            if (!File.Exists(taskFile))
            {
                return Error($"Task file '{taskFile}' not found.");
            }

            task = await File.ReadAllTextAsync(taskFile, cancellationToken);
        }

        var telemetryDir = Locations.TelemetryDirectory(settings.Telemetry, Environment.GetEnvironmentVariable(Locations.TelemetryVariable), Locations.HomeDirectory);
        var fileSink = new JsonlTelemetrySink(telemetryDir);
        var request = new RunRequest
        {
            Pipeline = pipeline,
            Mode = settings.Mode == "repo" ? RunMode.Repo : RunMode.Local,
            RepositoryPath = settings.StartDirectory,
            BaseRef = settings.Diff,
            Task = task,
            Actor = Environment.UserName,
            InstanceHash = InstanceConfigHash.Compute(loaded.Yaml!),
        };

        // The pull request: in repo mode, the one GitHub Actions is running for (its comments are published unless
        // --dry-run); locally, --pr. Either way it supplies GitHub data to tools that ask for it.
        IOutputPublisher? publisher = null;
        string? notPublishing = null;
        if (request.Mode == RunMode.Repo)
        {
            var pr = PullRequestContext.FromEnvironment(Environment.GetEnvironmentVariable, out notPublishing);
            if (pr is not null)
            {
                request = request with
                {
                    Trigger = pr.Trigger, Actor = pr.Actor ?? request.Actor, PullRequest = pr.Number,
                    GitHub = new GitHubPullRequestData(GitHubHttp, pr),
                };
                if (settings.DryRun)
                {
                    notPublishing = "--dry-run";
                }
                else
                {
                    publisher = new GitHubPublisher(GitHubHttp, pr);
                }
            }
            else if (settings.DryRun)
            {
                notPublishing = "--dry-run";
            }
        }

        if (settings.PullRequest is { } number && request.GitHub is null)
        {
            var (source, error) = await LocalPullRequestAsync(settings, number, cancellationToken);
            if (source is null)
            {
                return Error(error!);
            }

            request = request with { GitHub = source, PullRequest = number };
        }

        // Run
        RunResult result;
        if (settings.Json)
        {
            result = await new PipelineRunner(tools, settings.Adapters(), fileSink, publisher).RunAsync(request, cancellationToken);
            WriteJson(result, task);
            await UploadAsync(settings, telemetryDir, quiet: true, cancellationToken);
            return ExitCode(result);
        }

        console.MarkupLine($"[grey]Running {Markup.Escape(pipeline.Name)} with {Markup.Escape(pipeline.Adapter)} · config from {Markup.Escape(loaded.Source)} · tools from {Markup.Escape(toolsLabel)}[/]");
        foreach (var note in loaded.Notes)
        {
            console.MarkupLine($"[yellow]{Markup.Escape(note)}[/]");
        }

        var total = pipeline.AllTools.Count();
        result = await console.Status().StartAsync("Starting…", async status =>
        {
            var done = 0;
            var sink = new ProgressTelemetrySink(fileSink, e =>
            {
                switch (e)
                {
                    case RunStarted:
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

        RunRenderer.Header(console, pipeline.Name, result, isolated: pipeline.Workspace == WorkspaceMode.Isolated);
        console.WriteLine();
        RunRenderer.Outputs(console, result);
        var reportsFindings = result.ToolRuns.Any(r => r.OutputFormat is OutputFormat.Findings or OutputFormat.Verdict);
        if (reportsFindings)
        {
            RunRenderer.Findings(console, result.Findings, compared: result.Change?.IsCompared == true);
        }

        if (request.Mode == RunMode.Repo)
        {
            if (notPublishing is not null)
            {
                console.MarkupLine($"[grey]Not publishing to GitHub: {Markup.Escape(notPublishing)}[/]");
            }

            RunRenderer.Published(console, result, previewOnly: publisher is null);
        }

        RunRenderer.Changes(console, result);
        if (pipeline.Adapter == Mcc.Adapters.ClaudeCode.ClaudeCodeAdapter.AdapterName)
        {
            RunRenderer.Sessions(console, result);
        }

        RunRenderer.Summary(console, result, fileSink.EventsPath, reportsFindings);
        await UploadAsync(settings, telemetryDir, quiet: false, cancellationToken);
        return ExitCode(result);
    }

    private sealed record LoadedPipeline(string? Yaml, string Source, IReadOnlyList<string> Notes, string? Error = null);

    /// <summary>
    /// The pipeline file to run. A path means exactly that file. A name, with an API configured, means the pipeline's
    /// latest saved version (identified by the name and this repository's origin remote), falling back to the file when
    /// the API is unreachable or has none saved. Without an API, the file.
    /// </summary>
    private static async Task<LoadedPipeline> LoadPipelineAsync(RunSettings settings, CancellationToken ct)
    {
        var path = Locations.FindInstance(settings.Pipeline, settings.RepositoryRoot, Locations.HomeDirectory, out var searched);
        var notes = new List<string>();
        var isName = Identifiers.IsSlug(settings.Pipeline);
        var api = isName ? ApiConnection.Resolve(settings.ApiUrl, settings.ApiToken, out _) : null;
        if (api is not null)
        {
            var repo = await ChangeContextBuilder.DetectRepositoryAsync(settings.StartDirectory, ct);
            var fromApi = await api.Tools().GetInstanceAsync(settings.Pipeline, repo, ct);
            if (fromApi.Succeeded)
            {
                var latest = fromApi.Value!;
                if (path is not null && InstanceConfigHash.Compute(await File.ReadAllTextAsync(path, ct)) != latest.ContentHash)
                {
                    notes.Add($"{path} differs from the API's version {latest.Version} (a pull request may be waiting); pass the file's path to run it instead.");
                }

                return new LoadedPipeline(latest.Yaml, $"API (version {latest.Version})", notes);
            }

            if (fromApi.Failure!.Kind != ApiFailureKind.NotFound || path is null)
            {
                notes.Add($"Pipeline not taken from the API: {fromApi.Failure.Message}");
            }
        }

        if (path is null)
        {
            return new LoadedPipeline(null, "", notes,
                $"Pipeline '{settings.Pipeline}' not found. Looked in:\n" + string.Join('\n', searched.Select(s => "  " + s)));
        }

        return new LoadedPipeline(await File.ReadAllTextAsync(path, ct), path, notes);
    }

    /// <summary>
    /// <c>--pr</c> outside GitHub Actions: the pull request in this repository's origin, read with <c>GITHUB_TOKEN</c> or
    /// <c>GH_TOKEN</c>. The token stays with MCC; agents only get the text it fetches.
    /// </summary>
    private static async Task<(IGitHubDataSource? Source, string? Error)> LocalPullRequestAsync(RunSettings settings, int number, CancellationToken ct)
    {
        var repo = await ChangeContextBuilder.DetectRepositoryAsync(settings.StartDirectory, ct);
        if (repo is null || repo.Split('/') is not [var owner, var name])
        {
            return (null, "--pr needs a repository with a GitHub origin remote, to know whose pull request it is.");
        }

        var token = Environment.GetEnvironmentVariable("GITHUB_TOKEN") is { Length: > 0 } t ? t : Environment.GetEnvironmentVariable("GH_TOKEN");
        if (string.IsNullOrWhiteSpace(token))
        {
            return (null, "--pr needs a GitHub token to read the pull request: set GITHUB_TOKEN or GH_TOKEN (read access to the repository is enough).");
        }

        var apiUrl = Environment.GetEnvironmentVariable("GITHUB_API_URL") is { Length: > 0 } custom
            ? new Uri(custom.TrimEnd('/') + "/")
            : PullRequestContext.DefaultApiUrl;
        return (new GitHubPullRequestData(GitHubHttp, new PullRequestContext(apiUrl, owner, name, number, HeadSha: "", token)), null);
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
    private void WriteJson(RunResult result, string? task)
    {
        var output = new
        {
            result.RunId,
            result.Status,
            result.Error,
            Task = task,
            Base = result.Change is { IsCompared: true } change ? change.BaseRef : null,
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
            Changes = result.Changes is { } changes
                ? new { changes.Workspace, changes.Folder, changes.Before, changes.After, changes.Files, changes.DiffTruncated }
                : null,
            result.ChangesProblem,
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
