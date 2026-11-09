using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Mcc.Core;

namespace Mcc.GitHub;

/// <summary>Request headers and error handling shared by MCC's GitHub REST calls.</summary>
internal static class GitHubRest
{
    public static HttpRequestMessage Request(HttpMethod method, Uri uri, string token)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("mcc", MccInfo.Version.Split('+')[0])); // GitHub requires a User-Agent
        return request;
    }

    /// <summary>Throws <see cref="GitHubApiException"/> with GitHub's message and a hint about what to check.</summary>
    /// <param name="permissionHint">Shown on 403 and 404, which usually mean the token lacks access.</param>
    public static async Task EnsureSuccessAsync(HttpResponseMessage response, string permissionHint, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var body = await response.Content.ReadAsStringAsync(ct);
        var message = TryGetMessage(body) ?? (body.Length > 300 ? body[..300] : body);
        var hint = response.StatusCode switch
        {
            HttpStatusCode.Unauthorized => " (check the token)",
            HttpStatusCode.Forbidden or HttpStatusCode.NotFound => $" ({permissionHint})",
            _ => "",
        };
        var call = response.RequestMessage is { RequestUri: { } uri } request ? $" to {request.Method} {uri.AbsolutePath}" : "";
        throw new GitHubApiException(response.StatusCode, $"GitHub answered {(int)response.StatusCode}{call}: {message}{hint}");
    }

    private static string? TryGetMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var message))
            {
                var errors = doc.RootElement.TryGetProperty("errors", out var e) ? " " + e.GetRawText() : "";
                return message.GetString() + errors;
            }
        }
        catch (JsonException)
        {
            // Not JSON; use the raw body.
        }

        return null;
    }
}
