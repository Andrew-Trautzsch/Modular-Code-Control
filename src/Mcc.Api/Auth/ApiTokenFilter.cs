using System.Security.Cryptography;
using System.Text;

namespace Mcc.Api.Auth;

/// <summary>
/// Requires <c>Authorization: Bearer &lt;token&gt;</c> matching one of the configured <c>Api:Tokens</c>. With no
/// tokens configured, every request is refused: the API never runs open by accident.
/// </summary>
/// <remarks>
/// A simple shared-token scheme for the CLI and CI to send telemetry. Dashboard user sign-in is a separate decision
/// (PROJECT_CONTEXT.md §15).
/// </remarks>
public sealed class ApiTokenFilter(IConfiguration configuration) : IEndpointFilter
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var tokens = configuration.GetSection("Api:Tokens").Get<string[]>()?.Where(t => !string.IsNullOrWhiteSpace(t)).ToArray() ?? [];
        if (tokens.Length == 0)
        {
            return Results.Problem("No API tokens are configured (Api:Tokens).", statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var header = context.HttpContext.Request.Headers.Authorization.ToString();
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return Results.Problem("Missing bearer token.", statusCode: StatusCodes.Status401Unauthorized);
        }

        var presented = Encoding.UTF8.GetBytes(header[prefix.Length..].Trim());

        // Constant-time comparison, so response timing doesn't reveal how much of a token matched.
        var valid = tokens.Aggregate(false, (match, token) => CryptographicOperations.FixedTimeEquals(presented, Encoding.UTF8.GetBytes(token)) | match);
        return valid
            ? await next(context)
            : Results.Problem("Invalid token.", statusCode: StatusCodes.Status401Unauthorized);
    }
}
