using Mcc.Core.Telemetry;
using Mcc.Runner.Telemetry;

namespace Mcc.Cli.Rendering;

/// <summary>Passes events through to the real sink, and lets the console show progress as they happen.</summary>
internal sealed class ProgressTelemetrySink(ITelemetrySink inner, Action<TelemetryEvent> onEvent) : ITelemetrySink
{
    private readonly Lock _lock = new();

    public async Task WriteAsync(TelemetryEvent telemetryEvent, CancellationToken cancellationToken = default)
    {
        await inner.WriteAsync(telemetryEvent, cancellationToken);

        // Parallel tools report at the same time; the console isn't thread-safe.
        lock (_lock)
        {
            onEvent(telemetryEvent);
        }
    }

    public Task<bool> HasSnapshotAsync(string contentHash, CancellationToken cancellationToken = default) =>
        inner.HasSnapshotAsync(contentHash, cancellationToken);
}
