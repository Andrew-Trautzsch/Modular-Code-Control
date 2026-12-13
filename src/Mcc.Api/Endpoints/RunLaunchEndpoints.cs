using Mcc.Api.Data;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Api.Tools;

namespace Mcc.Api.Endpoints;

/// <summary>Running pipelines from the dashboard (milestone 5 step 8).</summary>
public static class RunLaunchEndpoints
{
    public static void MapRunLaunchEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/runs", StartAsync)
            .WithSummary("Run a saved pipeline now")
            .WithDescription(
                "Queues a run of the pipeline's latest saved version, in local mode (nothing is posted to GitHub), with the Claude account " +
                "from the Settings page. It runs in an empty temporary folder, or in a temporary checkout of a branch or pull request made " +
                "with the GitHub sign-in. 202 with the run's id; the run appears under /api/runs/{id} once it starts, and " +
                "/api/runs/{id}/launch says where it is meanwhile. Problems that can be seen up front are refused (400).")
            .Produces<StartRunResponse>(StatusCodes.Status202Accepted)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces<ApiProblem>(StatusCodes.Status404NotFound);

        api.MapGet("/runs/{id:guid}/launch", (Guid id, RunLauncher launcher) =>
                launcher.Status(id) is { } status ? Results.Ok(status) : Results.NotFound())
            .WithSummary("Where a run started from the dashboard is: queued, preparing, running, finished, or failed")
            .WithDescription("404 for runs this API didn't start (or after it restarted).")
            .Returns<LaunchStatus>()
            .Produces(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> StartAsync(
        StartRunRequest request, RunLauncher launcher, MccDbContext db, ClaudeAccount claude, IGitHubTokenSource github, CancellationToken ct)
    {
        try
        {
            var started = await launcher.StartAsync(request, db, claude, github, ct);
            return Results.Accepted($"/api/runs/{started.RunId}", started);
        }
        catch (PublishException ex)
        {
            return ApiProblem.From(ex);
        }
    }
}
