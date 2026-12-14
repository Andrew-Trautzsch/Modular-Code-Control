using System.ComponentModel;
using System.Globalization;
using Mcc.Evaluation;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli.Commands;

public class EvalSettings : CommandSettings
{
    [CommandOption("--suite <NAME>")]
    [Description("The test suite (a file in benchmark/suites). Defaults to bug-finding.")]
    public string Suite { get; init; } = "bug-finding";

    [CommandOption("--benchmark <DIR>")]
    [Description("The benchmark folder. Defaults to the nearest benchmark/ above the current folder.")]
    public string? Benchmark { get; init; }

    [CommandOption("--out <DIR>")]
    [Description("Where reports go. Defaults to benchmark/reports/<suite>/<model>/.")]
    public string? Out { get; init; }

    /// <summary>Loads the suite, or explains what's missing.</summary>
    internal Suite? LoadSuite(IAnsiConsole console)
    {
        var benchmark = Benchmark is not null ? Path.GetFullPath(Benchmark) : FindBenchmark(Directory.GetCurrentDirectory());
        var path = benchmark is null ? null : Path.Combine(benchmark, "suites", $"{Suite}.yaml");
        if (path is null || !File.Exists(path))
        {
            console.MarkupLine($"[red]No suite file for '{Markup.Escape(Suite)}'.[/] Run this inside the MCC repository, or pass [bold]--benchmark <dir>[/].");
            return null;
        }

        try
        {
            return Evaluation.Suite.Load(path);
        }
        catch (EvaluationException ex)
        {
            console.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
            return null;
        }
    }

    internal string OutputDirectory(Suite suite) => Out is not null
        ? Path.GetFullPath(Out)
        : Path.Combine(suite.BenchmarkDirectory, "reports", suite.Name, suite.Model);

    private static string? FindBenchmark(string start)
    {
        for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "benchmark");
            if (Directory.Exists(Path.Combine(candidate, "suites")))
            {
                return candidate;
            }
        }

        return null;
    }
}

public sealed class EvalCompareSettings : EvalSettings
{
    [CommandArgument(0, "<A>")]
    [Description("The version to compare against, as tool@version (e.g. correctness-review@1.1.0).")]
    public string A { get; init; } = "";

    [CommandArgument(1, "<B>")]
    [Description("The version compared, as tool@version.")]
    public string B { get; init; } = "";

    [CommandOption("--group <GROUP>")]
    [Description("Which cases: dev (default), heldout, or calibration.")]
    public string Group { get; init; } = "dev";
}

[Description("Rebuild the evaluation reports (report cards with 95% intervals) from the results files. Runs nothing.")]
public sealed class EvalReportCommand(IAnsiConsole console) : Command<EvalSettings>
{
    public override int Execute(CommandContext context, EvalSettings settings, CancellationToken cancellationToken)
    {
        var suite = settings.LoadSuite(console);
        if (suite is null)
        {
            return ExitCodes.Failed;
        }

        IReadOnlyList<string> written;
        try
        {
            written = Reports.WriteAll(suite, settings.OutputDirectory(suite));
        }
        catch (EvaluationException ex)
        {
            console.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
            return ExitCodes.Failed;
        }

        var versions = Reports.Versions(suite);
        console.MarkupLine($"[bold]{Markup.Escape(suite.Name)}[/] on [bold]{Markup.Escape(suite.Model)}[/]: {versions.Count} tool version(s).");
        foreach (var file in written)
        {
            console.MarkupLine($"  [green]wrote[/] {Markup.Escape(Path.GetRelativePath(Directory.GetCurrentDirectory(), file))}");
        }

        return ExitCodes.Ok;
    }
}

[Description("Compare two tool versions on the same cases (paired, with 95% intervals) and write the comparison report.")]
public sealed class EvalCompareCommand(IAnsiConsole console) : Command<EvalCompareSettings>
{
    public override int Execute(CommandContext context, EvalCompareSettings settings, CancellationToken cancellationToken)
    {
        var suite = settings.LoadSuite(console);
        if (suite is null)
        {
            return ExitCodes.Failed;
        }

        if (!TryParse(settings.A, out var a) || !TryParse(settings.B, out var b))
        {
            console.MarkupLine("[red]Give both versions as tool@version[/], e.g. [bold]correctness-review@1.1.0[/].");
            return ExitCodes.Failed;
        }

        var available = Reports.Versions(suite);
        foreach (var v in new[] { a, b }.Where(v => !available.Contains(v)))
        {
            console.MarkupLine($"[red]No results for {Markup.Escape($"{v.ToolId}@{v.Version}")} on {Markup.Escape(suite.Model)}.[/]");
            return ExitCodes.Failed;
        }

        var comparison = Reports.Compare(suite, suite.LoadCases(), a, b, settings.Group);
        if (comparison.PairedCases == 0)
        {
            console.MarkupLine($"[yellow]The two versions share no {Markup.Escape(settings.Group)} cases with results.[/]");
            return ExitCodes.Failed;
        }

        var table = new Table().AddColumns("Number", "A", "B", "B − A (95% interval)", "Verdict");
        foreach (var m in comparison.Metrics)
        {
            var percent = m.Metric != "false_alarms_per_case";
            table.AddRow(m.Metric.Replace('_', ' '), Show(m.A, percent), Show(m.B, percent),
                m.Difference is { } d ? $"{Show(d.Value, percent)} ({Show(d.Low, percent)} to {Show(d.High, percent)})" : "–",
                m.Verdict switch { ComparisonVerdict.Better => "[green]better[/]", ComparisonVerdict.Worse => "[red]worse[/]", _ => "no clear difference" });
        }

        console.MarkupLine($"[bold]{Markup.Escape(comparison.B)}[/] against [bold]{Markup.Escape(comparison.A)}[/], {comparison.PairedCases} {Markup.Escape(settings.Group)} cases:");
        console.Write(table);
        console.MarkupLine($"Caught more often: {comparison.Gains.Count}, less often: {comparison.Losses.Count}.");
        foreach (var file in Reports.WriteComparison(comparison, settings.OutputDirectory(suite)))
        {
            console.MarkupLine($"  [green]wrote[/] {Markup.Escape(Path.GetRelativePath(Directory.GetCurrentDirectory(), file))}");
        }

        return ExitCodes.Ok;
    }

    private static bool TryParse(string text, out (string ToolId, string Version) version)
    {
        var at = text.LastIndexOf('@');
        version = at > 0 && at < text.Length - 1 ? (text[..at], text[(at + 1)..]) : ("", "");
        return at > 0 && at < text.Length - 1;
    }

    private static string Show(double? value, bool percent) => value is not { } v
        ? "–"
        : percent ? (v * 100).ToString("0.0", CultureInfo.InvariantCulture) + "%" : v.ToString("0.00", CultureInfo.InvariantCulture);
}
