using Mcc.Adapters.Processes;

namespace Mcc.Adapters.Tests;

/// <summary>Uses small built-in OS commands as stand-ins for the agent process.</summary>
public class ProcessRunnerTests
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (string File, string[] Args) Shell(string windows, string unix) =>
        OperatingSystem.IsWindows() ? ("cmd.exe", ["/c", windows]) : ("/bin/sh", ["-c", unix]);

    private static (string File, string[] Args) EchoStdin() =>
        OperatingSystem.IsWindows() ? ("findstr.exe", ["^"]) : ("/bin/cat", []);

    private static (string File, string[] Args) SleepLong() =>
        OperatingSystem.IsWindows() ? ("ping.exe", ["-n", "60", "127.0.0.1"]) : ("/bin/sleep", ["60"]);

    [Fact]
    public async Task Passes_stdin_and_captures_stdout()
    {
        var (file, args) = EchoStdin();

        var result = await ProcessRunner.RunAsync(file, args, "hello from stdin\nsecond line\n", Path.GetTempPath(), Generous, cancellationToken: Ct);

        Assert.False(result.TimedOut);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("hello from stdin", result.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("second line", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stdin_handles_non_ascii_text()
    {
        var (file, args) = EchoStdin();

        var result = await ProcessRunner.RunAsync(file, args, "naïve café ✓\n", Path.GetTempPath(), Generous, cancellationToken: Ct);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("caf", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reports_exit_code_and_stderr()
    {
        var (file, args) = Shell("echo oops 1>&2 & exit 3", "echo oops 1>&2; exit 3");

        var result = await ProcessRunner.RunAsync(file, args, "", Path.GetTempPath(), Generous, cancellationToken: Ct);

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("oops", result.StandardError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Runs_in_the_working_directory()
    {
        var dir = Directory.CreateTempSubdirectory("mcc-wd-").FullName;
        try
        {
            var (file, args) = Shell("cd", "pwd");

            var result = await ProcessRunner.RunAsync(file, args, "", dir, Generous, cancellationToken: Ct);

            Assert.Contains(Path.GetFileName(dir), result.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir);
        }
    }

    [Fact]
    public async Task Adds_environment_variables()
    {
        var (file, args) = Shell("echo %MCC_TEST_VAR%", "echo $MCC_TEST_VAR");

        var result = await ProcessRunner.RunAsync(file, args, "", Path.GetTempPath(), Generous,
            new Dictionary<string, string?> { ["MCC_TEST_VAR"] = "value-123" }, Ct);

        Assert.Contains("value-123", result.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Removes_environment_variables_set_to_null()
    {
        Environment.SetEnvironmentVariable("MCC_TEST_SECRET", "leaked");
        try
        {
            var (file, args) = Shell("echo [%MCC_TEST_SECRET%]", "echo [$MCC_TEST_SECRET]");

            var result = await ProcessRunner.RunAsync(file, args, "", Path.GetTempPath(), Generous,
                new Dictionary<string, string?> { ["MCC_TEST_SECRET"] = null }, Ct);

            Assert.DoesNotContain("leaked", result.StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("MCC_TEST_SECRET", null);
        }
    }

    [Fact]
    public async Task Kills_the_process_on_timeout()
    {
        var (file, args) = SleepLong();

        var result = await ProcessRunner.RunAsync(file, args, "", Path.GetTempPath(), TimeSpan.FromMilliseconds(500), cancellationToken: Ct);

        Assert.True(result.TimedOut);
        Assert.True(result.DurationMs < 20_000, $"took {result.DurationMs}ms");
    }

    [Fact]
    public async Task Cancellation_kills_the_process_and_throws()
    {
        var (file, args) = SleepLong();
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProcessRunner.RunAsync(file, args, "", Path.GetTempPath(), Generous, cancellationToken: cts.Token));
    }
}
