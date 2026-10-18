using Mcc.Cli;
using Spectre.Console;

// Ctrl+C cancels the run cleanly: running agents are stopped instead of left behind.
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

try
{
    return await MccApp.Create(AnsiConsole.Console).RunAsync(args, cts.Token);
}
catch (OperationCanceledException) when (cts.IsCancellationRequested)
{
    AnsiConsole.MarkupLine("[yellow]Cancelled.[/]");
    return 130;
}
