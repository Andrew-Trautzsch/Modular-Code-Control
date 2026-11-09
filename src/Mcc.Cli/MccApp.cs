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
                .WithExample("run", "pr-review", "--diff", "main");
            config.AddCommand<ValidateCommand>("validate");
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
                instances.SetDescription("Work with instance configs.");
                instances.AddCommand<InstancesPublishCommand>("publish")
                    .WithExample("instances", "publish")
                    .WithExample("instances", "publish", "pr-review");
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
