using System.Globalization;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Pipelines;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.Runner.Execution;
using Spectre.Console;

namespace Mcc.Cli.Rendering;

/// <summary>
/// Prints a run for people. All text that came from an agent or a repository is escaped, so it can't inject
/// console markup.
/// </summary>
internal static class RunRenderer
{
    public static string SeverityStyle(Severity severity) => severity switch
    {
        Severity.Critical => "bold white on red",
        Severity.High => "red",
        Severity.Medium => "yellow",
        Severity.Low => "blue",
        _ => "grey",
    };

    public static void ToolCompleted(IAnsiConsole console, ToolCompleted e)
    {
        var name = Markup.Escape(e.Tool.ToolId);
        var where = Where(e.Stage, e.Step, e.Relation);
        var time = Seconds(e.DurationMs);
        if (e.ExitStatus == ToolExitStatus.Ok && e.ValidOutput)
        {
            var what = e.OutputFormat is OutputFormat.Text or OutputFormat.Json
                ? e.OutputFormat.Value.ToString().ToLowerInvariant()
                : $"{e.FindingCount} finding{(e.FindingCount == 1 ? "" : "s")}";
            var verdict = e.Verdict is { } v ? $" · verdict [{(v == Verdict.Pass ? "green" : "red")}]{v.ToString().ToLowerInvariant()}[/]" : "";
            console.MarkupLine($"  [green]✓[/] {name} [grey]{where}· {what} · {time}[/]{verdict}");
        }
        else
        {
            var what = e.ExitStatus == ToolExitStatus.Ok ? "invalid output" : e.ExitStatus.ToString().ToLowerInvariant();
            console.MarkupLine($"  [red]✗ {name} {what}[/] [grey]{where}· {time}[/]");
            foreach (var error in e.ValidationErrors.Take(3))
            {
                console.MarkupLine($"      [red]{Markup.Escape(error)}[/]");
            }
        }

        if (e.DeniedTools is { Count: > 0 } denied)
        {
            console.MarkupLine($"      [yellow]tried tools its abilities don't allow: {Markup.Escape(string.Join(", ", denied))}[/]");
        }
    }

    public static void ToolSkipped(IAnsiConsole console, ToolSkipped e) =>
        console.MarkupLine($"  [grey]– {Markup.Escape(e.Tool.ToolId)} skipped: {Markup.Escape(e.Detail ?? e.Reason.ToString())}[/]");

    /// <summary>E.g. "review · step 2 · piped ", for the tool lines.</summary>
    private static string Where(string car, int? step, Relation? relation)
    {
        var how = relation switch
        {
            Relation.Continue => " · continued",
            Relation.Pipe => " · piped",
            _ => "",
        };
        return Markup.Escape(step is { } n ? $"{car} · step {n}{how} " : $"{car} ");
    }

    /// <param name="isolated">The run worked in a temporary copy (workspace: isolated), which is gone by now.</param>
    public static void Header(IAnsiConsole console, string pipeline, RunResult result, bool isolated = false)
    {
        if (result.Change is not { } change)
        {
            return;
        }

        var where = isolated ? " · in a temporary copy (workspace: isolated)" : "";
        if (!change.IsCompared)
        {
            var folder = isolated ? "" : $" · in {Markup.Escape(change.RepositoryRoot)}";
            console.MarkupLine($"[bold]{Markup.Escape(pipeline)}[/] [grey]{folder}{where} · no code change[/]");
            return;
        }

        var head = change.HeadSha[..Math.Min(7, change.HeadSha.Length)] + (change.CommitSha is null ? " + uncommitted" : "");
        var files = change.ChangedFiles.Count;
        console.MarkupLine($"[bold]{Markup.Escape(pipeline)}[/] [grey]· {Markup.Escape(change.BaseRef)} → {Markup.Escape(head)} · {files} file{(files == 1 ? "" : "s")} changed{where}[/]");
    }

    /// <summary>The answers of tools whose output is text or JSON (findings are printed separately).</summary>
    public static void Outputs(IAnsiConsole console, RunResult result)
    {
        foreach (var run in result.ToolRuns.Where(r => r.OutputFormat is OutputFormat.Text or OutputFormat.Json && r.Output is not null))
        {
            var rule = new Rule($"[bold]{Markup.Escape(run.Tool.ToolId)}[/] [grey]{Markup.Escape($"{run.Car} · step {run.Step}")}[/]")
            {
                Justification = Justify.Left,
            };
            console.Write(rule);
            console.WriteLine(run.Output!.TrimEnd()); // plain text: never parsed as markup
            console.WriteLine();
        }
    }

    /// <param name="compared">Whether the run compared a change: only then does "outside diff" mean something.</param>
    public static void Findings(IAnsiConsole console, IReadOnlyList<Finding> findings, bool compared = true)
    {
        if (findings.Count == 0)
        {
            console.MarkupLine("[green]No findings.[/]");
            return;
        }

        foreach (var file in findings.GroupBy(f => f.File).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            console.MarkupLine($"[bold underline]{Markup.Escape(file.Key)}[/]");
            foreach (var f in file.OrderBy(f => f.LineStart).ThenByDescending(f => f.Severity))
            {
                var lines = f.LineEnd > f.LineStart ? $"L{f.LineStart}-{f.LineEnd}" : $"L{f.LineStart}";
                var outside = f.InDiff || !compared ? "" : " [grey](outside diff)[/]";
                console.MarkupLine(
                    $"  [{SeverityStyle(f.Severity)}]{f.Severity.ToString().ToUpperInvariant(),-8}[/] {lines,-9} " +
                    $"[bold]{Markup.Escape(f.Title)}[/]{outside}");
                console.MarkupLine($"           [grey]{Markup.Escape(f.Category)} · {Markup.Escape(f.ToolId)} · confidence {f.Confidence.ToString("0.00", CultureInfo.InvariantCulture)}[/]");
                console.MarkupLine($"           {Markup.Escape(f.Message)}");
                if (!string.IsNullOrWhiteSpace(f.SuggestedFix))
                {
                    console.MarkupLine($"           [green]Fix:[/] {Markup.Escape(f.SuggestedFix)}");
                }
            }

            console.WriteLine();
        }
    }

    /// <summary>What the run changed in its workspace, and how to look at it, undo it, or apply it.</summary>
    public static void Changes(IAnsiConsole console, RunResult result)
    {
        if (result.ChangesProblem is { } problem)
        {
            console.MarkupLine($"[yellow]Changes: {Markup.Escape(problem)}[/]");
        }

        if (result.Changes is not { } changes)
        {
            return;
        }

        var isolated = changes.Workspace == WorkspaceMode.Isolated;
        if (changes.Files.Count == 0)
        {
            console.MarkupLine("[grey]No files changed.[/]");
            return;
        }

        console.MarkupLine($"[bold]{(isolated ? "Changes, kept aside" : "Changed files")}[/] [grey]({changes.Files.Count})[/]");
        foreach (var file in changes.Files)
        {
            console.MarkupLine($"  {Markup.Escape(Commands.RunLookup.Describe(file))}");
        }

        var id = result.RunId.ToString();
        console.MarkupLine(isolated
            ? $"[grey]The run worked in a copy (workspace: isolated), so your files are unchanged. See the diff: mcc diff {id} · apply it: mcc apply {id}[/]"
            : $"[grey]See the diff: mcc diff {id} · undo it: mcc undo {id}[/]");
        console.WriteLine();
    }

    /// <summary>Each tool run's Claude Code session, which can be opened to see what the agent did.</summary>
    public static void Sessions(IAnsiConsole console, RunResult result)
    {
        var withSessions = result.ToolRuns.Where(r => r.SessionId is not null).ToList();
        if (withSessions.Count == 0)
        {
            return;
        }

        console.MarkupLine("[grey]Sessions (open one with claude --resume <id>, from the folder the run used):[/]");
        foreach (var run in withSessions)
        {
            console.MarkupLine($"[grey]  {Markup.Escape(run.Tool.ToolId),-24} {Markup.Escape(run.SessionId!)}[/]");
        }
    }

    /// <param name="reportsFindings">Whether any tool reports findings; otherwise the finding count is left out.</param>
    public static void Summary(IAnsiConsole console, RunResult result, string telemetryPath, bool reportsFindings = true)
    {
        var bySeverity = result.Findings.GroupBy(f => f.Severity).OrderByDescending(g => g.Key)
            .Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}");
        var findings = !reportsFindings ? ""
            : result.Findings.Count == 0 ? "no findings · "
            : $"{result.Findings.Count} finding{(result.Findings.Count == 1 ? "" : "s")} ({string.Join(", ", bySeverity)}) · ";
        var cost = result.Usage?.CostUsd is { } c ? $" · ~${c.ToString("0.00", CultureInfo.InvariantCulture)} est." : "";
        var status = result.Status switch
        {
            RunStatus.Succeeded => "[green]succeeded[/]",
            RunStatus.Partial => "[yellow]partial[/]",
            _ => "[red]failed[/]",
        };

        console.MarkupLine($"Run {status}: {findings}{result.ToolRuns.Count} ran, {result.Skipped.Count} skipped · {Seconds(result.DurationMs)}{cost}");
        console.MarkupLine($"[grey]Run {result.RunId} · telemetry: {Markup.Escape(telemetryPath)}[/]");
    }

    /// <summary>In repo mode: what was published, or what would be, and anything that failed.</summary>
    /// <param name="previewOnly">True when nothing was going to be published (no GitHub context, or --dry-run).</param>
    public static void Published(IAnsiConsole console, RunResult result, bool previewOnly)
    {
        var plan = result.OutputPlan;
        if (result.Outputs.Count > 0)
        {
            var byType = result.Outputs.GroupBy(o => o.Type).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}");
            console.MarkupLine($"Published: {Markup.Escape(string.Join(", ", byType))}");
        }
        else if (!plan.IsEmpty)
        {
            console.MarkupLine($"[grey]{(previewOnly ? "Would publish" : "Planned")}: {plan.InlineComments.Count} inline comment(s), " +
                $"{plan.SummaryFindings.Count} finding(s) in a summary comment, {plan.Statuses.Count} commit status(es).[/]");
        }

        foreach (var error in result.OutputErrors)
        {
            console.MarkupLine($"[red]Not published: {Markup.Escape(error)}[/]");
        }
    }

    private static string Seconds(long ms) => (ms / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "s";
}
