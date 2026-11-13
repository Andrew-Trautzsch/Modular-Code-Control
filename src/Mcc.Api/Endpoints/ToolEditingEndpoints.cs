using Mcc.Api.Tools;
using Mcc.Core.Tools;

namespace Mcc.Api.Endpoints;

/// <summary>The tool editor's endpoints: validate, save candidates, promote, retire.</summary>
public static class ToolEditingEndpoints
{
    public static void MapToolEditingEndpoints(this RouteGroupBuilder api)
    {
        api.MapPost("/tools/validate", (PublishToolRequest request, string? toolId) => Results.Ok(ToolEditor.Check(request.Files, toolId)))
            .WithSummary("Validate a tool package without saving it")
            .WithDescription("Always 200: `valid`, and the package's id, version and content hash, or every problem. Pass `toolId` to also require that id.")
            .Returns<ToolCheckResponse>();

        api.MapPost("/tools/{toolId}/candidates", (string toolId, SaveCandidateRequest request, ToolEditor editor, CancellationToken ct) =>
                Run(() => editor.SaveCandidateAsync(toolId, request, ct)))
            .WithSummary("Save an edit as a candidate version")
            .WithDescription("Validated like `mcc validate`. Saving content that's already saved changes nothing; a version number already published with different content is refused (409).")
            .Returns<ToolVersionChange>(StatusCodes.Status400BadRequest, StatusCodes.Status409Conflict);

        api.MapPost("/tools/{toolId}/versions/{versionId:guid}/promote", (string toolId, Guid versionId, ToolEditor editor, CancellationToken ct) =>
                Run(() => editor.PromoteAsync(toolId, versionId, ct)))
            .WithSummary("Make a saved version live")
            .WithDescription("Retires the live version. When GitHub delivery is configured, first opens a pull request updating the tool's folder in the tools repository; if that fails (502), nothing changes. Promoting a retired version rolls back to it.")
            .Returns<PromoteResponse>(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict, StatusCodes.Status502BadGateway);

        api.MapPost("/tools/{toolId}/versions/{versionId:guid}/retire", (string toolId, Guid versionId, ToolEditor editor, CancellationToken ct) =>
                Run(() => editor.RetireAsync(toolId, versionId, ct)))
            .WithSummary("Retire a candidate version")
            .WithDescription("The live version can't be retired (409): promote another version instead.")
            .Returns<ToolVersionChange>(StatusCodes.Status404NotFound, StatusCodes.Status409Conflict);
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
