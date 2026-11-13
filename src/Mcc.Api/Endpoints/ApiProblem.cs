using Mcc.Api.Tools;

namespace Mcc.Api.Endpoints;

/// <summary>One problem with a request, e.g. <c>{ "path": "tool.yaml:version", "message": "..." }</c>.</summary>
public sealed record ApiError(string Path, string Message);

/// <summary>Why the API refused a request: a sentence, and every problem it found (empty when there's just one reason).</summary>
public sealed record ApiProblem(string Title, IReadOnlyList<ApiError> Errors)
{
    public static IResult Result(string title, int status) => Results.Json(new ApiProblem(title, []), statusCode: status);

    public static IResult From(PublishException ex) =>
        Results.Json(new ApiProblem(ex.Message, [.. ex.Errors.Select(e => new ApiError(e.Path, e.Message))]), statusCode: ex.Status);
}

/// <summary>Response declarations, so the OpenAPI description (and the dashboard's generated client) knows each endpoint's shapes.</summary>
internal static class EndpointConventions
{
    public static RouteHandlerBuilder Returns<T>(this RouteHandlerBuilder endpoint, params int[] problems)
    {
        endpoint.Produces<T>();
        foreach (var status in problems)
        {
            endpoint.Produces<ApiProblem>(status);
        }

        return endpoint;
    }
}
