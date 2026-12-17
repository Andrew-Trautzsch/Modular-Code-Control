using Mcc.Api.Evaluations;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Evaluation.Guided;

namespace Mcc.Api.Endpoints;

/// <summary>Guided improvement's sessions (milestone 7, ADR-0011).</summary>
public static class ImprovementsEndpoints
{
    /// <summary>What one of MCC's agents was told.</summary>
    public sealed record ImprovementPrompt(string Text);

    public static void MapImprovementsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/improvements", (GuidedImprovementRunner runner) => runner.List())
            .WithSummary("Every guided improvement session, newest first, promoted or not");

        api.MapGet("/improvements/{id:guid}", (Guid id, GuidedImprovementRunner runner) => runner.Detail(id) is { } d ? Results.Ok(d) : Results.NotFound())
            .WithSummary("A session with its tests, what's wrong with them, and every version's scores so far")
            .Returns<ImprovementDetail>()
            .Produces(StatusCodes.Status404NotFound);

        api.MapGet("/improvements/{id:guid}/tests/{testId}/answers", (Guid id, string testId, GuidedImprovementRunner runner) =>
                runner.Answers(id, testId) is { } answers ? Results.Ok(answers) : Results.NotFound())
            .WithSummary("Every version's answers to one test, with the verdicts")
            .Returns<IReadOnlyList<ImprovementAnswer>>()
            .Produces(StatusCodes.Status404NotFound);

        api.MapGet("/improvements/{id:guid}/prompts/{name}", (Guid id, string name, GuidedImprovementRunner runner) =>
                runner.Prompt(id, name) is { } text ? Results.Ok(new ImprovementPrompt(text)) : Results.NotFound())
            .WithSummary("What the test writer (`writer`) or the improver (`attempt-1` to `attempt-3`) was told")
            .Returns<ImprovementPrompt>()
            .Produces(StatusCodes.Status404NotFound);

        api.MapPost("/improvements", async (StartImprovementRequest request, GuidedImprovementRunner runner, ClaudeAccount claude, CancellationToken ct) =>
            {
                try
                {
                    var s = await runner.StartAsync(request, claude, ct);
                    return Results.Accepted($"/api/improvements/{s.Id}", s);
                }
                catch (PublishException ex)
                {
                    return ApiProblem.From(ex);
                }
            })
            .WithSummary("Start improving a tool: the test writer turns the request into tests, which then wait for approval")
            .WithDescription("Uses the Settings page's Claude account: one run of the test writer now, and the rest once the tests are approved. " +
                             "One open session per tool.")
            .Produces<ImprovementSession>(StatusCodes.Status202Accepted)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces<ApiProblem>(StatusCodes.Status409Conflict);

        // For the study only (ADR-0011 section 10): not in the dashboard, so not in its API description either.
        api.MapPost("/judge-checks/{number:int}", async (int number, JudgeCheckRunner runner, ClaudeAccount claude, CancellationToken ct) =>
            {
                try
                {
                    return Results.Ok(await runner.RunAsync(number, claude, ct));
                }
                catch (PublishException ex)
                {
                    return ApiProblem.From(ex);
                }
            })
            .ExcludeFromDescription();

        api.MapPut("/improvements/{id:guid}/tests", (Guid id, GuidedTestSet tests, GuidedImprovementRunner runner) =>
                Run(() =>
                {
                    runner.SaveTests(id, tests);
                    return Task.FromResult(runner.Detail(id)!);
                }))
            .WithSummary("Replace the tests before approving them; what's still wrong with them is in `test_problems`")
            .Returns<ImprovementDetail>(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        api.MapPost("/improvements/{id:guid}/approve", (Guid id, ApproveTestsRequest request, GuidedImprovementRunner runner, ClaudeAccount claude, CancellationToken ct) =>
                Run(() => runner.ApproveAsync(id, request, claude, ct)))
            .WithSummary("Lock the tests and start: score the current version, improve, and run the final check")
            .WithDescription("Spends the Claude plan of the Settings page's account: at most 120 tool runs with a full set of tests, and as many verdicts. " +
                             "Only the new permissions listed here are allowed; tests that need another one are left out.")
            .Returns<ImprovementSession>(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        api.MapPost("/improvements/{id:guid}/resume", (Guid id, GuidedImprovementRunner runner, ClaudeAccount claude, CancellationToken ct) =>
                Run(() => runner.ResumeAsync(id, claude, ct)))
            .WithSummary("Continue a stopped or failed session with the current Claude account; nothing that's done runs again")
            .Returns<ImprovementSession>(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        api.MapPost("/improvements/{id:guid}/stop", (Guid id, GuidedImprovementRunner runner) => Run(() => Task.FromResult(runner.Stop(id))))
            .WithSummary("Stop what's running; what's finished is kept")
            .Returns<ImprovementSession>(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        api.MapPost("/improvements/{id:guid}/overrule", (Guid id, OverruleRequest request, GuidedImprovementRunner runner) =>
                Run(() =>
                {
                    runner.Overrule(id, request);
                    return Task.FromResult(runner.Detail(id)!);
                }))
            .WithSummary("Correct a verdict and work the result out again; `judge_result` keeps the one without corrections")
            .Returns<ImprovementDetail>(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        api.MapPost("/improvements/{id:guid}/versions", (Guid id, ScoreVersionRequest request, GuidedImprovementRunner runner, ClaudeAccount claude, ToolEditor editor, CancellationToken ct) =>
                Run(() => runner.ScoreVersionAsync(id, request, claude, editor, ct)))
            .WithSummary("Score another version on the session's tests, for comparison: an existing one, or the old instructions with the guidance pasted on")
            .WithDescription("Spends the Claude plan of the Settings page's account: 40 tool runs with a full set of tests, and as many verdicts. Doesn't change the session's result.")
            .Returns<ImprovementSession>(StatusCodes.Status400BadRequest, StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);

        api.MapPost("/improvements/{id:guid}/promote", (Guid id, GuidedImprovementRunner runner, ToolEditor editor, CancellationToken ct) =>
                Run(() => runner.PromoteAsync(id, editor, ct)))
            .WithSummary("Make the best attempt live")
            .WithDescription("Like promoting in the tool editor: with GitHub delivery set up, first opens a pull request updating the tool's folder. " +
                             "Refused (409) when it did no better, or when the live version has changed since.")
            .Returns<ImprovementSession>(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status502BadGateway);

        api.MapPost("/improvements/{id:guid}/reject", (Guid id, GuidedImprovementRunner runner, ToolEditor editor, CancellationToken ct) =>
                Run(() => runner.RejectAsync(id, editor, ct)))
            .WithSummary("Close a session without changing the tool; its candidates are retired")
            .Returns<ImprovementSession>(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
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
