using System.Text.Json;
using Mcc.Core;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Mcc.Runner.Telemetry;

namespace Mcc.Runner.Tests;

public sealed class JsonlTelemetrySinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mcc-tests", "telemetry-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly Guid RunId = Guid.CreateVersion7();

    private static ToolSnapshot Snapshot(string hash) => new()
    {
        InstanceId = "i", RunId = RunId, Mode = RunMode.Local,
        Tool = new ToolVersionRef("t", "1.0.0", hash), Manifest = "m", Instructions = "s",
    };

    [Fact]
    public async Task Writes_one_json_event_per_line()
    {
        var sink = new JsonlTelemetrySink(_dir);

        await sink.WriteAsync(new RunCompleted { InstanceId = "i", RunId = RunId, Mode = RunMode.Local, Status = RunStatus.Succeeded, DurationMs = 5 }, Ct);
        await sink.WriteAsync(Snapshot("h1"), Ct);

        var lines = await File.ReadAllLinesAsync(sink.EventsPath, Ct);
        Assert.Equal(2, lines.Length);
        Assert.IsType<RunCompleted>(JsonSerializer.Deserialize<TelemetryEvent>(lines[0], MccJson.Options));
        Assert.IsType<ToolSnapshot>(JsonSerializer.Deserialize<TelemetryEvent>(lines[1], MccJson.Options));
    }

    [Fact]
    public async Task Remembers_snapshots_across_instances()
    {
        await new JsonlTelemetrySink(_dir).WriteAsync(Snapshot("h1"), Ct);

        var fresh = new JsonlTelemetrySink(_dir);

        Assert.True(await fresh.HasSnapshotAsync("h1", Ct));
        Assert.False(await fresh.HasSnapshotAsync("h2", Ct));
    }

    [Fact]
    public async Task Parallel_writes_do_not_interleave()
    {
        var sink = new JsonlTelemetrySink(_dir);

        await Task.WhenAll(Enumerable.Range(0, 50).Select(i => sink.WriteAsync(Snapshot($"h{i}"), Ct)));

        var lines = await File.ReadAllLinesAsync(sink.EventsPath, Ct);
        Assert.Equal(50, lines.Length);
        Assert.All(lines, l => JsonSerializer.Deserialize<TelemetryEvent>(l, MccJson.Options));
        Assert.Equal(50, (await File.ReadAllLinesAsync(sink.SnapshotsPath, Ct)).Length);
    }
}
