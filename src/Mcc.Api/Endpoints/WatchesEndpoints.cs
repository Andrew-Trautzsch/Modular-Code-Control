using Mcc.Api.Tools;
using Mcc.Api.Watches;

namespace Mcc.Api.Endpoints;

/// <summary>Pipelines watching repositories' pull requests (milestone 6).</summary>
public static class WatchesEndpoints
{
    public static void MapWatchesEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/watches", ([Microsoft.AspNetCore.Mvc.FromQuery(Name = "instance_id")] Guid? instanceId, WatchService watches, CancellationToken ct) => watches.ListAsync(instanceId, ct))
            .WithSummary("The repositories pipelines watch")
            .WithDescription("Optionally only one pipeline's (instance_id).");

        api.MapGet("/watches/{id:guid}", async (Guid id, WatchService watches, CancellationToken ct) =>
                await watches.GetAsync(id, ct) is { } watch ? Results.Ok(watch) : Results.NotFound())
            .WithSummary("A watch, the pull requests it has seen, and what it did about them")
            .Returns<WatchDetail>()
            .Produces(StatusCodes.Status404NotFound);

        api.MapPost("/watches", async (CreateWatchRequest request, WatchService watches, CancellationToken ct) =>
            {
                try
                {
                    var watch = await watches.CreateAsync(request, ct);
                    return Results.Created($"/api/watches/{watch.Watch.Id}", watch);
                }
                catch (PublishException ex)
                {
                    return ApiProblem.From(ex);
                }
            })
            .WithSummary("Watch a repository's pull requests with a pipeline")
            .WithDescription(
                "Checks the repository right away with the GitHub sign-in, which notes the pull requests already open; they don't run. " +
                "After that, new pull requests and new pushes run the pipeline, as its triggers.repo.pull_request says. 400 when the " +
                "pipeline can't run from a watch or the repository can't be read; 409 when the pipeline already watches it.")
            .Produces<WatchDetail>(StatusCodes.Status201Created)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces<ApiProblem>(StatusCodes.Status404NotFound)
            .Produces<ApiProblem>(StatusCodes.Status409Conflict);

        api.MapPatch("/watches/{id:guid}", async (Guid id, UpdateWatchRequest request, WatchService watches, CancellationToken ct) =>
            {
                try
                {
                    return await watches.UpdateAsync(id, request, ct) is { } watch ? Results.Ok(watch) : Results.NotFound();
                }
                catch (PublishException ex)
                {
                    return ApiProblem.From(ex);
                }
            })
            .WithSummary("Pause or resume a watch, or turn posting results on or off")
            .WithDescription("Resuming starts over from the pull requests open at that point.")
            .Returns<WatchDetail>()
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound);

        api.MapDelete("/watches/{id:guid}", async (Guid id, WatchService watches, CancellationToken ct) =>
                await watches.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound())
            .WithSummary("Stop watching (the runs it started stay)")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);

        api.MapPost("/watches/{id:guid}/check", async (Guid id, WatchService watches, CancellationToken ct) =>
                await watches.CheckNowAsync(id, ct) is { } watch ? Results.Ok(watch) : Results.NotFound())
            .WithSummary("Check the repository now instead of waiting for the next regular check")
            .Returns<WatchDetail>()
            .Produces(StatusCodes.Status404NotFound);
    }
}
