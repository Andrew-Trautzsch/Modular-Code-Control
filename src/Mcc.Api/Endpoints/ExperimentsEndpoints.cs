using Mcc.Api.Evaluations;
using Mcc.Api.Settings;
using Mcc.Api.Tools;

namespace Mcc.Api.Endpoints;

/// <summary>The improvement loop's rounds (milestone 7, ADR-0010 §8–9).</summary>
public static class ExperimentsEndpoints
{
    /// <summary>What the improver was shown.</summary>
    public sealed record ExperimentPrompt(string Text);

    public static void MapExperimentsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/experiments", (ExperimentRunner runner) => runner.List())
            .WithSummary("Every round of the improvement loop, newest first, accepted or not");

        api.MapGet("/experiments/{id:guid}", (Guid id, ExperimentRunner runner) => runner.Get(id) is { } e ? Results.Ok(e) : Results.NotFound())
            .Returns<Experiment>()
            .Produces(StatusCodes.Status404NotFound);

        api.MapGet("/experiments/{id:guid}/prompt", (Guid id, ExperimentRunner runner) =>
                runner.Prompt(id) is { } text ? Results.Ok(new ExperimentPrompt(text)) : Results.NotFound())
            .WithSummary("What the improver was shown: the instructions, and the misses and false alarms with their code")
            .Returns<ExperimentPrompt>()
            .Produces(StatusCodes.Status404NotFound);

        api.MapPost("/experiments", async (StartExperimentRequest request, ExperimentRunner runner, ClaudeAccount claude, CancellationToken ct) =>
            {
                try
                {
                    var e = await runner.StartAsync(request, claude, ct);
                    return Results.Accepted($"/api/experiments/{e.Id}", e);
                }
                catch (PublishException ex)
                {
                    return ApiProblem.From(ex);
                }
            })
            .WithSummary("Start a round: the improver proposes a candidate (or give `candidate_version`), it's evaluated on the dev cases, and the gate decides")
            .WithDescription("Spends the Claude plan of the Settings page's account: one improver run, then the candidate on the dev cases. " +
                             "The live version must already have dev results. One round per tool at a time.")
            .Produces<Experiment>(StatusCodes.Status202Accepted)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces<ApiProblem>(StatusCodes.Status404NotFound)
            .Produces<ApiProblem>(StatusCodes.Status409Conflict);

        api.MapPost("/experiments/{id:guid}/resume", (Guid id, ExperimentRunner runner, ClaudeAccount claude, CancellationToken ct) =>
                Run(() => runner.ResumeAsync(id, claude, ct)))
            .WithSummary("Continue a failed round whose candidate was saved: score it with the current Claude account (skipping runs already done) and gate it")
            .Returns<Experiment>(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        api.MapPost("/experiments/{id:guid}/promote", (Guid id, ExperimentRunner runner, ToolEditor editor, CancellationToken ct) =>
                Run(() => runner.PromoteAsync(id, editor, ct)))
            .WithSummary("Make a candidate that passed the gate live")
            .WithDescription("Like promoting in the tool editor: with GitHub delivery set up, first opens a pull request updating the tool's folder. " +
                             "Refused (409) unless the round passed the gate.")
            .Returns<Experiment>(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status502BadGateway);

        api.MapPost("/experiments/{id:guid}/reject", (Guid id, ExperimentRunner runner, ToolEditor editor, CancellationToken ct) =>
                Run(() => runner.RejectAsync(id, editor, ct)))
            .WithSummary("Reject a finished round: its candidate is retired")
            .Returns<Experiment>(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Results.Ok(await action());
        }
        catch (PublishException ex)
        {
            return ApiProblem.From(ex);
        }
    }
}
