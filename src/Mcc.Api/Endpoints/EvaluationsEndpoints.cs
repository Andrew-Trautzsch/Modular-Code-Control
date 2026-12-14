using Mcc.Api.Evaluations;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Evaluation;

namespace Mcc.Api.Endpoints;

/// <summary>Evaluating tool versions on test suites (milestone 7, ADR-0010).</summary>
public static class EvaluationsEndpoints
{
    public static void MapEvaluationsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/evaluations/suites", (EvaluationLauncher launcher) => launcher.Suites())
            .WithSummary("The test suites, with their cases per group")
            .WithDescription("From benchmark/suites and the cases built by `mcc_bench build`; `problem` says why a suite can't run yet.");

        api.MapGet("/evaluations/results", (EvaluationLauncher launcher) => launcher.Results())
            .WithSummary("Every evaluated tool version's results so far, per suite and group")
            .WithDescription("Computed from the results files for each suite's pinned model: catch rate, false alarms per case, precision, failed runs, " +
                             "tokens, and cost. The reports add confidence intervals.");

        api.MapGet("/evaluations/reports/{suite}/{toolId}/{version}", (string suite, string toolId, string version, EvaluationLauncher launcher) =>
                launcher.Reports(suite, toolId, version) is { } reports ? Results.Ok(reports) : Results.NotFound())
            .WithSummary("A tool version's report cards, one per group, with 95% intervals")
            .WithDescription("Catch rate, false alarms per case, precision, and right category, each with a bootstrap interval over cases; failed runs, " +
                             "cost, time, how much results vary between repeats, breakdowns by repository and bug type, and every case's score.")
            .Returns<IReadOnlyList<VersionReport>>()
            .Produces(StatusCodes.Status404NotFound);

        api.MapGet("/evaluations/compare", (string suite, string a, string b, string? group, EvaluationLauncher launcher) =>
            {
                if (!TryVersion(a, out var va) || !TryVersion(b, out var vb))
                {
                    return Results.BadRequest(new ApiProblem("give both versions as tool@version", []));
                }

                return launcher.Compare(suite, va, vb, group ?? "dev") is { } comparison ? Results.Ok(comparison) : Results.NotFound();
            })
            .WithSummary("Two tool versions compared on the same cases (B minus A, with 95% intervals)")
            .WithDescription("`a` and `b` are tool@version; `group` is dev (the default), heldout, or calibration. An interval that includes 0 is " +
                             "\"no clear difference\". Also lists the cases caught more or less often, and those with fewer or more false alarms.")
            .Returns<VersionComparison>()
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces(StatusCodes.Status404NotFound);

        api.MapGet("/evaluations/cases/{suite}/{caseId}", (string suite, string caseId, string tool, string version, EvaluationLauncher launcher) =>
                launcher.Case(suite, caseId, tool, version) is { } detail ? Results.Ok(detail) : Results.NotFound())
            .WithSummary("One case: the planted bug, and each run of it by a tool version with every finding judged")
            .WithDescription("Also the clean runs of the case's host commit, whose findings decide what was \"already there\".")
            .Returns<CaseDetail>()
            .Produces(StatusCodes.Status404NotFound);

        api.MapGet("/evaluations", (EvaluationLauncher launcher) => launcher.List())
            .WithSummary("Evaluations started since the API started, newest first, with progress and the Claude plan's usage");

        api.MapGet("/evaluations/{id:guid}", (Guid id, EvaluationLauncher launcher) =>
                launcher.Get(id) is { } status ? Results.Ok(status) : Results.NotFound())
            .Returns<EvaluationStatus>()
            .Produces(StatusCodes.Status404NotFound);

        api.MapPost("/evaluations", async (StartEvaluationRequest request, EvaluationLauncher launcher, ClaudeAccount claude, CancellationToken ct) =>
            {
                try
                {
                    var status = await launcher.StartAsync(request, claude, ct);
                    return Results.Accepted($"/api/evaluations/{status.Id}", status);
                }
                catch (PublishException ex)
                {
                    return ApiProblem.From(ex);
                }
            })
            .WithSummary("Evaluate a tool version on a suite's groups")
            .WithDescription(
                "Runs with the Claude account on the Settings page, one evaluation at a time. Results already in the results files are " +
                "skipped, so starting again continues. It pauses when the plan's 5-hour or weekly window passes the thresholds, or the plan " +
                "refuses a run, and continues when the window resets.")
            .Produces<EvaluationStatus>(StatusCodes.Status202Accepted)
            .Produces<ApiProblem>(StatusCodes.Status400BadRequest)
            .Produces<ApiProblem>(StatusCodes.Status404NotFound)
            .Produces<ApiProblem>(StatusCodes.Status409Conflict);

        api.MapPost("/evaluations/{id:guid}/stop", (Guid id, EvaluationLauncher launcher) =>
                launcher.Stop(id) ? Results.NoContent() : Results.NotFound())
            .WithSummary("Stop an evaluation after the run in progress (its results are kept)")
            .Produces(StatusCodes.Status204NoContent)
            .Produces(StatusCodes.Status404NotFound);
    }

    private static bool TryVersion(string text, out (string ToolId, string Version) version)
    {
        var at = text.LastIndexOf('@');
        var ok = at > 0 && at < text.Length - 1;
        version = ok ? (text[..at], text[(at + 1)..]) : ("", "");
        return ok;
    }
}
