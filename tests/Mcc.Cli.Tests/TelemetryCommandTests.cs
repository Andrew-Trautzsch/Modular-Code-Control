using Spectre.Console.Testing;

namespace Mcc.Cli.Tests;

/// <summary>
/// The telemetry commands' behavior without a reachable API. Uploading itself is covered by the uploader tests and the
/// API's end-to-end tests.
/// </summary>
public sealed class TelemetryCommandTests : IDisposable
{
    // Nothing listens on port 9 (discard), so connections fail fast.
    private const string UnreachableApi = "http://127.0.0.1:9/";

    private readonly string _dir = Directory.CreateTempSubdirectory("mcc-telcli-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static async Task<(int ExitCode, string Output)> RunAsync(params string[] args)
    {
        var console = new TestConsole().Width(250);
        var exitCode = await MccApp.Create(console).RunAsync(args, TestContext.Current.CancellationToken);
        return (exitCode, console.Output);
    }

    private void SkipIfApiConfiguredInEnvironment() =>
        Assert.SkipWhen(Environment.GetEnvironmentVariable(ApiConnection.UrlVariable) is not null, $"{ApiConnection.UrlVariable} is set on this machine");

    [Fact]
    public async Task Flush_without_an_api_explains_how_to_configure_one()
    {
        SkipIfApiConfiguredInEnvironment();

        var (exitCode, output) = await RunAsync("telemetry", "flush", "--telemetry", _dir);

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("MCC_API_URL", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Api_url_without_a_token_is_an_error()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable(ApiConnection.TokenVariable) is not null, "token set in environment");

        var (exitCode, output) = await RunAsync("telemetry", "flush", "--telemetry", _dir, "--api-url", UnreachableApi);

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("no token", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not a url")]
    [InlineData("ftp://example.com")]
    public async Task Bad_api_urls_are_rejected(string url)
    {
        var (exitCode, output) = await RunAsync("telemetry", "flush", "--telemetry", _dir, "--api-url", url, "--api-token", "t");

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("not an http(s) URL", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Flush_to_an_unreachable_api_keeps_events_and_says_so()
    {
        File.WriteAllText(Path.Combine(_dir, "events.jsonl"),
            """{"type":"run.completed","event_id":"01a15170-80f7-789b-bdd4-736b8469aa7f","instance_id":"i","run_id":"01a15170-80f7-789b-bdd4-736b8469aa7e","mode":"local","status":"succeeded","duration_ms":1}""" + "\n");

        var (exitCode, output) = await RunAsync("telemetry", "flush", "--telemetry", _dir, "--api-url", UnreachableApi, "--api-token", "t");

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("unreachable", output, StringComparison.Ordinal);
        Assert.Contains("Nothing was lost", output, StringComparison.Ordinal);

        var (_, status) = await RunAsync("telemetry", "status", "--telemetry", _dir, "--api-url", UnreachableApi, "--api-token", "t");
        Assert.Contains("(1 event)", status, StringComparison.Ordinal);
        Assert.Contains("Waiting to upload: 1 event", status, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Status_without_an_api_shows_the_local_buffer()
    {
        SkipIfApiConfiguredInEnvironment();

        var (exitCode, output) = await RunAsync("telemetry", "status", "--telemetry", _dir);

        Assert.Equal(ExitCodes.Ok, exitCode);
        Assert.Contains("events.jsonl", output, StringComparison.Ordinal);
        Assert.Contains("not configured", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_of_missing_files_is_explained()
    {
        var (exitCode, output) = await RunAsync("telemetry", "import", Path.Combine(_dir, "nope.zip"), "--api-url", UnreachableApi, "--api-token", "t");

        Assert.Equal(ExitCodes.Failed, exitCode);
        Assert.Contains("Not found", output, StringComparison.Ordinal);
    }
}
