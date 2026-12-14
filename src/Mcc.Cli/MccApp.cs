using Mcc.Cli.Commands;
using Mcc.Core;
using Spectre.Console;
using Spectre.Console.Cli;

namespace Mcc.Cli;

/// <summary>The <c>mcc</c> command tree. Shared by <c>Program</c> and the CLI tests.</summary>
public static class MccApp
{
    public static CommandApp Create(IAnsiConsole console)
    {
        var app = new CommandApp();
        app.Configure(config =>
        {
            config.SetApplicationName("mcc");
            config.SetApplicationVersion(MccInfo.Version);
            config.ConfigureConsole(console);

            config.AddCommand<RunCommand>("run")
                .WithExample("run", "pr-review")
                .WithExample("run", "pr-review", "--diff", "main")
                .WithExample("run", "dev-feature", "--task", "\"Add a dark mode toggle\"");
            config.AddCommand<ValidateCommand>("validate");
            config.AddCommand<DiffCommand>("diff")
                .WithExample("diff", "01a27001-be9a-733a-be8c-24839b55cd31")
                .WithExample("diff", "01a27001-be9a", "--stat");
            config.AddCommand<UndoCommand>("undo")
                .WithExample("undo", "01a27001-be9a");
            config.AddCommand<ApplyCommand>("apply")
                .WithExample("apply", "01a27001-be9a");
            config.AddBranch("tools", tools =>
            {
                tools.SetDescription("Work with tools.");
                tools.AddCommand<ToolsListCommand>("list");
                tools.AddCommand<ToolsPublishCommand>("publish")
                    .WithExample("tools", "publish")
                    .WithExample("tools", "publish", "security-review");
            });
            config.AddBranch("instances", instances =>
            {
                instances.SetDescription("Work with pipelines (called instances in the API and database).");
                instances.AddCommand<InstancesPublishCommand>("publish")
                    .WithExample("instances", "publish")
                    .WithExample("instances", "publish", "pr-review");
            });
            config.AddBranch("eval", eval =>
            {
                eval.SetDescription("Evaluation reports (milestone 7): rebuilt from the results files, without running anything.");
                eval.AddCommand<EvalReportCommand>("report")
                    .WithExample("eval", "report")
                    .WithExample("eval", "report", "--suite", "bug-finding");
                eval.AddCommand<EvalCompareCommand>("compare")
                    .WithExample("eval", "compare", "correctness-review@1.1.0", "correctness-review@1.2.0")
                    .WithExample("eval", "compare", "plain-review@1.0.0", "correctness-review@1.1.0", "--group", "heldout");
            });
            config.AddBranch("telemetry", telemetry =>
            {
                telemetry.SetDescription("Upload telemetry to the dashboard API.");
                telemetry.AddCommand<TelemetryStatusCommand>("status");
                telemetry.AddCommand<TelemetryFlushCommand>("flush");
                telemetry.AddCommand<TelemetryImportCommand>("import")
                    .WithExample("telemetry", "import", "./mcc-telemetry.zip");
            });
        });

        return app;
    }
}
