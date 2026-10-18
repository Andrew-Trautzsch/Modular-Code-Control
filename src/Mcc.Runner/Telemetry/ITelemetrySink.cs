using System.Collections.Concurrent;
using System.Text.Json;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;

namespace Mcc.Runner.Telemetry;

/// <summary>Where telemetry events go: a local file now, the dashboard API later.</summary>
public interface ITelemetrySink
{
    Task WriteAsync(TelemetryEvent telemetryEvent, CancellationToken cancellationToken = default);

    /// <summary>Whether a <c>tool.snapshot</c> for this content hash was already recorded, so it is sent only once.</summary>
    Task<bool> HasSnapshotAsync(string contentHash, CancellationToken cancellationToken = default);
}

/// <summary>
/// Appends events as JSON lines to <c>events.jsonl</c> in a directory, and keeps <c>snapshots.txt</c> listing the
/// content hashes already recorded. Safe to use from parallel tool runs.
/// </summary>
public sealed class JsonlTelemetrySink(string directory) : ITelemetrySink
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private HashSet<string>? _snapshots;

    public string EventsPath => Path.Combine(directory, "events.jsonl");

    public string SnapshotsPath => Path.Combine(directory, "snapshots.txt");

    public async Task WriteAsync(TelemetryEvent telemetryEvent, CancellationToken cancellationToken = default)
    {
        var line = JsonSerializer.Serialize(telemetryEvent, MccJson.Options) + "\n";

        await _lock.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(directory);
            await File.AppendAllTextAsync(EventsPath, line, cancellationToken);

            if (telemetryEvent is ToolSnapshot snapshot)
            {
                var known = await LoadSnapshotsAsync(cancellationToken);
                if (known.Add(snapshot.Tool.ContentHash))
                {
                    await File.AppendAllTextAsync(SnapshotsPath, snapshot.Tool.ContentHash + "\n", cancellationToken);
                }
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task<bool> HasSnapshotAsync(string contentHash, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return (await LoadSnapshotsAsync(cancellationToken)).Contains(contentHash);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<HashSet<string>> LoadSnapshotsAsync(CancellationToken cancellationToken)
    {
        if (_snapshots is null)
        {
            _snapshots = File.Exists(SnapshotsPath)
                ? [.. (await File.ReadAllLinesAsync(SnapshotsPath, cancellationToken)).Where(l => l.Length > 0)]
                : [];
        }

        return _snapshots;
    }
}

/// <summary>Keeps events in memory. For tests.</summary>
public sealed class InMemoryTelemetrySink : ITelemetrySink
{
    private readonly ConcurrentQueue<TelemetryEvent> _events = new();

    public IReadOnlyList<TelemetryEvent> Events => [.. _events];

    public Task WriteAsync(TelemetryEvent telemetryEvent, CancellationToken cancellationToken = default)
    {
        _events.Enqueue(telemetryEvent);
        return Task.CompletedTask;
    }

    public Task<bool> HasSnapshotAsync(string contentHash, CancellationToken cancellationToken = default) =>
        Task.FromResult(_events.OfType<ToolSnapshot>().Any(s => s.Tool.ContentHash == contentHash));
}
