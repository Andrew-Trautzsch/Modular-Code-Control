using System.Text.Json;
using Mcc.Api.Ingestion;

namespace Mcc.Api.Endpoints;

public static class EventsEndpoints
{
    public static void MapEventsEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/events", IngestAsync)
            .WithSummary("Store a batch of telemetry events")
            .WithDescription($"Body: a JSON array of MCC telemetry events (at most {EventIngestor.MaxBatchSize}). Idempotent by event_id.")
            .Returns<IngestResult>();
    }

    private static async Task<IResult> IngestAsync(JsonElement body, EventIngestor ingestor, CancellationToken ct)
    {
        if (body.ValueKind != JsonValueKind.Array)
        {
            return Results.Problem("The body must be a JSON array of telemetry events.", statusCode: StatusCodes.Status400BadRequest);
        }

        var events = body.EnumerateArray().ToList();
        if (events.Count > EventIngestor.MaxBatchSize)
        {
            return Results.Problem($"At most {EventIngestor.MaxBatchSize} events per request; split the batch.", statusCode: StatusCodes.Status413PayloadTooLarge);
        }

        return Results.Ok(await ingestor.IngestAsync(events, ct));
    }
}
