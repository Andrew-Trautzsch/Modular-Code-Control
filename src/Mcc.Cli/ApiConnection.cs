using Mcc.Runner.Telemetry;
using Mcc.Runner.Tools;

namespace Mcc.Cli;

/// <summary>
/// The dashboard API (telemetry uploads, published tools): URL from <c>--api-url</c> or <c>MCC_API_URL</c>, token from
/// <c>--api-token</c> or <c>MCC_API_TOKEN</c> (prefer the environment variable, so the token stays out of shell history).
/// </summary>
public sealed record ApiConnection(Uri Url, string Token)
{
    public const string UrlVariable = "MCC_API_URL";
    public const string TokenVariable = "MCC_API_TOKEN";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    // Tools are fetched before every run, so a hung API shouldn't hold a run up for long.
    private static readonly HttpClient ToolsHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <returns>The connection; or null with no error when no API is configured; or null with an error when misconfigured.</returns>
    public static ApiConnection? Resolve(string? urlOption, string? tokenOption, out string? error)
    {
        error = null;
        var url = !string.IsNullOrWhiteSpace(urlOption) ? urlOption : Environment.GetEnvironmentVariable(UrlVariable);
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            error = $"'{url}' is not an http(s) URL";
            return null;
        }

        var token = !string.IsNullOrWhiteSpace(tokenOption) ? tokenOption : Environment.GetEnvironmentVariable(TokenVariable);
        if (string.IsNullOrWhiteSpace(token))
        {
            error = $"an API URL is set but no token: set {TokenVariable}";
            return null;
        }

        return new ApiConnection(uri, token);
    }

    public TelemetryUploader Uploader() => new(Http, Url, Token);

    public MccApiClient Tools() => new(ToolsHttp, Url, Token);
}
