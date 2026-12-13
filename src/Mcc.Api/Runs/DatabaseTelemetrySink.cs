using System.Text.Json;
using Mcc.Api.Data;
using Mcc.Api.Ingestion;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.Runner.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Runs;

/// <summary>
/// Telemetry of runs the dashboard starts, stored as it happens through the same ingestion as uploads, so the run page
/// fills in while the run goes on. The runner has already redacted every event.
/// </summary>
public sealed class DatabaseTelemetrySink(IServiceScopeFactory scopes, ILogger logger) : ITelemetrySink
{
    public async Task WriteAsync(TelemetryEvent telemetryEvent, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var ingestor = scope.ServiceProvider.GetRequiredService<EventIngestor>();
        var result = await ingestor.IngestAsync([JsonSerializer.SerializeToElement(telemetryEvent, MccJson.Options)], cancellationToken);
        foreach (var rejected in result.Rejected)
        {
            logger.LogWarning("Event {EventId} of run {RunId} wasn't stored: {Error}", telemetryEvent.EventId, telemetryEvent.RunId, rejected.Error);
        }
    }

    public async Task<bool> HasSnapshotAsync(string contentHash, CancellationToken cancellationToken = default)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MccDbContext>();
        return await db.ToolVersions.AnyAsync(v => v.ContentHash == contentHash && v.Manifest != null, cancellationToken);
    }
}
