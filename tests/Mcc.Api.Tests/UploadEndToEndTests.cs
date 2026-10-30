using Mcc.Runner.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Tests;

/// <summary>The CLI's uploader talking to the real API and database: the path telemetry takes off a developer's machine.</summary>
public sealed class UploadEndToEndTests(ApiFixture api) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mcc-tests", "e2e-" + Guid.NewGuid().ToString("N"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private TelemetryUploader Uploader(string token = ApiFixture.Token)
    {
        var client = api.Factory.CreateClient();
        return new TelemetryUploader(client, client.BaseAddress!, token);
    }

    private async Task<SampleRun> BufferRunAsync()
    {
        var sample = new SampleRun();
        var sink = new JsonlTelemetrySink(_dir);
        foreach (var evt in sample.Events)
        {
            await sink.WriteAsync(evt, Ct);
        }

        return sample;
    }

    [Fact]
    public async Task Buffered_runs_reach_the_database_once()
    {
        var sample = await BufferRunAsync();

        var first = await Uploader().FlushAsync(_dir, Ct);
        var second = await Uploader().FlushAsync(_dir, Ct);

        Assert.True(first.Succeeded, first.Error);
        Assert.Equal(sample.Events.Count, first.Accepted);
        Assert.Equal(0, second.Sent);

        await using var db = api.CreateDbContext();
        var run = await db.Runs.Include(r => r.Findings).SingleAsync(r => r.Id == sample.RunId, Ct);
        Assert.Equal(2, run.Findings.Count);
    }

    [Fact]
    public async Task Importing_the_same_file_again_changes_nothing()
    {
        var sample = await BufferRunAsync();
        var file = Path.Combine(_dir, "events.jsonl");

        var first = await Uploader().ImportAsync([file], Ct);
        var again = await Uploader().ImportAsync([file], Ct);

        Assert.Equal(sample.Events.Count, first.Accepted);
        Assert.Equal(0, again.Accepted);
        Assert.Equal(sample.Events.Count, again.Duplicates);
    }

    [Fact]
    public async Task A_wrong_token_leaves_the_buffer_untouched()
    {
        var sample = await BufferRunAsync();

        var result = await Uploader("wrong-token").FlushAsync(_dir, Ct);

        Assert.False(result.Succeeded);
        Assert.Equal(sample.Events.Count, await Uploader().CountPendingAsync(_dir, Ct));
    }
}
