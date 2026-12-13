using System.ComponentModel;
using Mcc.Core;
using Mcc.Core.Pipelines;
using Mcc.Runner.Workspace;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

public class RunChangesSettings : CommonSettings
{
    [CommandArgument(0, "<RUN>")]
    [Description("The run's id, or its first characters (at least 4), as printed by mcc run.")]
    public string Run { get; init; } = "";
}

public sealed class RestoreSettings : RunChangesSettings
{
    [CommandOption("--force")]
    [Description("Also overwrite files that changed since (otherwise they're left alone and listed).")]
    public bool Force { get; init; }
}

public sealed class DiffSettings : RunChangesSettings
{
    [CommandOption("--stat")]
    [Description("List the changed files with line counts instead of printing the diff.")]
    public bool Stat { get; init; }
}

/// <summary>Finds a run's record in the repository (ADR-0008 §6), for the commands below.</summary>
internal static class RunLookup
{
    public static async Task<(RunRecord? Record, Snapshots? Snapshots, string? Error)> FindAsync(RunChangesSettings settings, CancellationToken ct)
    {
        var here = await Snapshots.OpenAsync(settings.StartDirectory, ct);
        if (here is null)
        {
            return (null, null, "Not inside a git repository. Run this in the repository the run worked on, or pass --repo.");
        }

        var (record, error) = await RunRecords.FindAsync(await here.CommonDirectoryAsync(ct), settings.Run, ct);
        if (record is null)
        {
            return (null, null, error);
        }

        var snapshots = await Snapshots.OpenAsync(record.Folder, ct);
        return snapshots is null
            ? (null, null, $"The run's folder {record.Folder} isn't there any more.")
            : (record, snapshots, null);
    }

    public static string Describe(FileChange file) =>
        $"{file.Status.ToString().ToLowerInvariant(),-9} {file.Path}{(file.Added is null ? " (binary)" : $" +{file.Added} -{file.Removed}")}";
}

[Description("Show what a run changed (for runs whose tools could edit files or run commands).")]
public sealed class DiffCommand(IAnsiConsole console) : AsyncCommand<DiffSettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, DiffSettings settings, CancellationToken cancellationToken)
    {
        var (record, snapshots, error) = await RunLookup.FindAsync(settings, cancellationToken);
        if (record is null)
        {
            console.MarkupLine($"[red]{Markup.Escape(error!)}[/]");
            return ExitCodes.Failed;
        }

        if (settings.Stat || record.Files.Count == 0)
        {
            console.MarkupLine($"[grey]{Markup.Escape(record.Pipeline)} · run {record.RunId} · {record.Files.Count} file{(record.Files.Count == 1 ? "" : "s")} changed[/]");
            foreach (var file in record.Files)
            {
                console.WriteLine("  " + RunLookup.Describe(file));
            }

            return ExitCodes.Ok;
        }

        var (diff, _) = await snapshots!.DiffAsync(record.Before, record.After, int.MaxValue, cancellationToken);
        console.Profile.Out.Writer.Write(diff); // as is: never parsed as markup
        return ExitCodes.Ok;
    }
}

[Description("Put back the files a run changed, as they were before it (files changed since are left alone unless --force).")]
public sealed class UndoCommand(IAnsiConsole console) : AsyncCommand<RestoreSettings>
{
    public override Task<int> ExecuteAsync(CommandContext context, RestoreSettings settings, CancellationToken cancellationToken) =>
        RestoreCommand.RunAsync(console, settings, undo: true, cancellationToken);
}

[Description("Apply a run's changes to your folder: an isolated run's, or one you undid (files changed since are left alone unless --force).")]
public sealed class ApplyCommand(IAnsiConsole console) : AsyncCommand<RestoreSettings>
{
    public override Task<int> ExecuteAsync(CommandContext context, RestoreSettings settings, CancellationToken cancellationToken) =>
        RestoreCommand.RunAsync(console, settings, undo: false, cancellationToken);
}

internal static class RestoreCommand
{
    public static async Task<int> RunAsync(IAnsiConsole console, RestoreSettings settings, bool undo, CancellationToken ct)
    {
        var (record, snapshots, error) = await RunLookup.FindAsync(settings, ct);
        if (record is null)
        {
            console.MarkupLine($"[red]{Markup.Escape(error!)}[/]");
            return ExitCodes.Failed;
        }

        // Undo takes the run's files from after it back to before it; apply does the reverse.
        var (from, to) = undo ? (record.After, record.Before) : (record.Before, record.After);
        var result = await snapshots!.RestoreAsync(from, to, settings.Force, ct);

        var verb = undo ? "Undid" : "Applied";
        console.MarkupLine(result.Restored.Count == 0
            ? $"[yellow]Nothing {(undo ? "undone" : "applied")}.[/]"
            : $"[green]{verb} {result.Restored.Count} file{(result.Restored.Count == 1 ? "" : "s")}[/] [grey]in {Markup.Escape(record.Folder)}[/]");
        foreach (var path in result.Restored)
        {
            console.MarkupLine($"  [green]✓[/] {Markup.Escape(path)}");
        }

        if (result.Skipped.Count > 0)
        {
            var why = undo
                ? record.Workspace == WorkspaceMode.Isolated
                    ? "they don't match what the run left (an isolated run's changes are only in your folder once applied)"
                    : "they changed since the run"
                : "they don't match how they were before the run (already applied, or changed since)";
            console.MarkupLine($"[yellow]Left {result.Skipped.Count} file{(result.Skipped.Count == 1 ? "" : "s")} alone: {Markup.Escape(why)}. Pass --force to overwrite them.[/]");
            foreach (var path in result.Skipped)
            {
                console.MarkupLine($"  [yellow]–[/] {Markup.Escape(path)}");
            }
        }

        return result.Skipped.Count == 0 ? ExitCodes.Ok : ExitCodes.Partial;
    }
}
