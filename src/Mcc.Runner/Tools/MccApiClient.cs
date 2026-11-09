using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Mcc.Core.Instances;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;

namespace Mcc.Runner.Tools;

public enum ApiFailureKind
{
    /// <summary>The API couldn't be reached (not running, network down, timed out).</summary>
    Unreachable,

    /// <summary>The API doesn't have what was asked for.</summary>
    NotFound,

    /// <summary>The API refused the request (invalid tool, version conflict, bad token).</summary>
    Rejected,
}

/// <summary>What went wrong talking to the API. <see cref="Details"/> holds per-field errors when the API sent them.</summary>
public sealed record ApiFailure(ApiFailureKind Kind, string Message, IReadOnlyList<string> Details);

public sealed record ApiResult<T>(T? Value, ApiFailure? Failure) where T : class
{
    public bool Succeeded => Value is not null && Failure is null;
}

/// <summary>
/// The dashboard API's endpoints <c>mcc</c> uses besides telemetry: publishing and fetching tool packages and
/// instance configs.
/// </summary>
public sealed class MccApiClient(HttpClient http, Uri apiUrl, string token)
{
    private readonly Uri _base = apiUrl.AbsoluteUri.EndsWith('/') ? apiUrl : new Uri(apiUrl.AbsoluteUri + "/");

    public Uri ApiUrl => _base;

    public Task<ApiResult<PublishToolResponse>> PublishAsync(ToolPackage package, CancellationToken ct = default) =>
        SendAsync<PublishToolResponse>(HttpMethod.Post, "api/tools/publish", PublishToolRequest.From(package), ct);

    public Task<ApiResult<ToolPackageResponse>> GetPackageAsync(string toolId, string versionRange, CancellationToken ct = default) =>
        SendAsync<ToolPackageResponse>(HttpMethod.Get, $"api/tools/{Uri.EscapeDataString(toolId)}/package?version={Uri.EscapeDataString(versionRange)}", null, ct);

    public Task<ApiResult<List<ToolPackageResponse>>> ListLiveAsync(CancellationToken ct = default) =>
        SendAsync<List<ToolPackageResponse>>(HttpMethod.Get, "api/tool-packages", null, ct);

    public Task<ApiResult<InstanceConfigVersion>> PublishInstanceAsync(string? repo, string yaml, CancellationToken ct = default) =>
        SendAsync<InstanceConfigVersion>(HttpMethod.Post, "api/instance-configs/publish", new PublishInstanceRequest(repo, yaml), ct);

    /// <summary>An instance's latest config. <paramref name="repo"/> null means a local-only instance.</summary>
    public Task<ApiResult<InstanceConfigResponse>> GetInstanceAsync(string name, string? repo, CancellationToken ct = default) =>
        SendAsync<InstanceConfigResponse>(HttpMethod.Get,
            $"api/instance-configs/{Uri.EscapeDataString(name)}{(repo is null ? "" : $"?repo={Uri.EscapeDataString(repo)}")}", null, ct);

    private async Task<ApiResult<T>> SendAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct) where T : class
    {
        using var request = new HttpRequestMessage(method, new Uri(_base, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: MccJson.Options);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return Fail<T>(ApiFailureKind.Unreachable, $"API at {_base} is unreachable ({ex.Message})");
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
            {
                var value = await response.Content.ReadFromJsonAsync<T>(MccJson.Options, ct);
                return value is null ? Fail<T>(ApiFailureKind.Rejected, "the API returned an empty response") : new ApiResult<T>(value, null);
            }

            var (title, details) = await ReadProblemAsync(response, ct);
            return response.StatusCode switch
            {
                HttpStatusCode.NotFound => Fail<T>(ApiFailureKind.NotFound, title ?? "not found", details),
                HttpStatusCode.Unauthorized => Fail<T>(ApiFailureKind.Rejected, $"API at {_base} rejected the token (check MCC_API_TOKEN)", details),
                _ => Fail<T>(ApiFailureKind.Rejected, title ?? $"API answered {(int)response.StatusCode}", details),
            };
        }
    }

    private static async Task<(string? Title, IReadOnlyList<string> Details)> ReadProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var title = doc.RootElement.TryGetProperty("title", out var t) ? t.GetString() : null;
            var details = doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Array
                ? errors.EnumerateArray().Select(e => $"{e.GetProperty("path").GetString()}: {e.GetProperty("message").GetString()}").ToList()
                : [];
            return (title, details);
        }
        catch (JsonException)
        {
            return (null, []);
        }
    }

    private static ApiResult<T> Fail<T>(ApiFailureKind kind, string message, IReadOnlyList<string>? details = null) where T : class =>
        new(null, new ApiFailure(kind, message, details ?? []));
}
