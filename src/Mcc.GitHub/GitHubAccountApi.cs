using System.Net.Http.Headers;
using System.Text.Json;
using Mcc.Core;

namespace Mcc.GitHub;

/// <summary>A code to show the person, from the start of GitHub's device sign-in.</summary>
/// <param name="DeviceCode">Secret to the app: exchanged for the token once the person approves. Never shown.</param>
/// <param name="UserCode">What the person types at <paramref name="VerificationUri"/>, e.g. <c>WDJB-MJHT</c>.</param>
public sealed record DeviceAuthorization(string DeviceCode, string UserCode, Uri VerificationUri, TimeSpan ExpiresIn, TimeSpan Interval);

public enum DevicePollStatus
{
    /// <summary>The person hasn't approved yet; ask again after the interval.</summary>
    Pending,

    /// <summary>Asked too often; wait the (longer) interval GitHub returned.</summary>
    SlowDown,

    /// <summary>Approved: <see cref="DevicePoll.AccessToken"/> is set.</summary>
    Authorized,

    /// <summary>The code expired before it was approved.</summary>
    Expired,

    /// <summary>The person clicked Cancel on GitHub.</summary>
    Denied,

    /// <summary>Anything else, e.g. the OAuth app doesn't have device flow enabled.</summary>
    Failed,
}

public sealed record DevicePoll(DevicePollStatus Status, string? AccessToken = null, string? Scopes = null, TimeSpan? Interval = null, string? Error = null);

public sealed record GitHubUser(string Login, string? Name, string? AvatarUrl, IReadOnlyList<string> Scopes);

public sealed record GitHubRepositoryInfo(
    string FullName, string Owner, string Name, bool Private, bool CanPush, string? DefaultBranch, DateTimeOffset? PushedAt, string HtmlUrl);

/// <summary>
/// Signing a person in to GitHub with the OAuth device flow (no browser redirect back to the app, so it works for a
/// dashboard on localhost), and the account-level calls made with their token: who they are, which repositories they
/// can access. The OAuth app is registered by the person; only its public client ID is needed.
/// </summary>
public sealed class GitHubAccountApi(HttpClient http, Uri? webUrl = null, Uri? apiUrl = null)
{
    public static readonly Uri PublicWeb = new("https://github.com/");

    /// <summary>Scopes asked for: <c>repo</c> lets MCC read the person's repositories and open pull requests in them.</summary>
    public const string Scopes = "repo";

    /// <summary>The most repositories listed (most recently updated first).</summary>
    public const int MaxRepositories = 500;

    private readonly Uri _web = webUrl ?? PublicWeb;
    private readonly Uri _api = apiUrl ?? GitHubRepositoryWriter.PublicApi;

    public async Task<DeviceAuthorization> StartDeviceFlowAsync(string clientId, CancellationToken ct)
    {
        using var response = await http.SendAsync(Form("login/device/code", new() { ["client_id"] = clientId, ["scope"] = Scopes }), ct);
        using var doc = await ReadJsonAsync(response, ct);
        var root = doc.RootElement;
        if (root.TryGetProperty("error", out var error))
        {
            throw new GitHubApiException(response.StatusCode, Describe(error.GetString(), root));
        }

        return new DeviceAuthorization(
            root.GetProperty("device_code").GetString()!,
            root.GetProperty("user_code").GetString()!,
            new Uri(root.GetProperty("verification_uri").GetString()!),
            TimeSpan.FromSeconds(root.GetProperty("expires_in").GetInt32()),
            TimeSpan.FromSeconds(root.TryGetProperty("interval", out var interval) ? interval.GetInt32() : 5));
    }

    /// <summary>Asks once whether the person approved. Call it no more often than the interval.</summary>
    public async Task<DevicePoll> PollDeviceFlowAsync(string clientId, string deviceCode, CancellationToken ct)
    {
        using var response = await http.SendAsync(Form("login/oauth/access_token", new()
        {
            ["client_id"] = clientId,
            ["device_code"] = deviceCode,
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
        }), ct);
        using var doc = await ReadJsonAsync(response, ct);
        var root = doc.RootElement;

        if (root.TryGetProperty("access_token", out var token) && token.GetString() is { Length: > 0 } value)
        {
            return new DevicePoll(DevicePollStatus.Authorized, value, root.TryGetProperty("scope", out var scope) ? scope.GetString() : null);
        }

        var code = root.TryGetProperty("error", out var error) ? error.GetString() : null;
        return code switch
        {
            "authorization_pending" => new DevicePoll(DevicePollStatus.Pending),
            "slow_down" => new DevicePoll(DevicePollStatus.SlowDown,
                Interval: root.TryGetProperty("interval", out var interval) ? TimeSpan.FromSeconds(interval.GetInt32()) : null),
            "expired_token" => new DevicePoll(DevicePollStatus.Expired, Error: "the code expired before it was approved"),
            "access_denied" => new DevicePoll(DevicePollStatus.Denied, Error: "the sign-in was cancelled on GitHub"),
            _ => new DevicePoll(DevicePollStatus.Failed, Error: Describe(code, root)),
        };
    }

    public async Task<GitHubUser> GetUserAsync(string token, CancellationToken ct)
    {
        using var response = await http.SendAsync(GitHubRest.Request(HttpMethod.Get, new Uri(_api, "user"), token), ct);
        await GitHubRest.EnsureSuccessAsync(response, "the token can't read the account", ct);
        var scopes = response.Headers.TryGetValues("X-OAuth-Scopes", out var values)
            ? string.Join(',', values).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : [];
        using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
        var root = doc.RootElement;
        return new GitHubUser(root.GetProperty("login").GetString()!, Text(root, "name"), Text(root, "avatar_url"), scopes);
    }

    /// <summary>Every repository the person can access (their own, collaborations, organizations), most recently updated first.</summary>
    public async Task<IReadOnlyList<GitHubRepositoryInfo>> ListRepositoriesAsync(string token, CancellationToken ct)
    {
        var repositories = new List<GitHubRepositoryInfo>();
        for (var page = 1; repositories.Count < MaxRepositories; page++)
        {
            var uri = new Uri(_api, $"user/repos?per_page=100&page={page}&sort=updated&affiliation=owner,collaborator,organization_member");
            using var response = await http.SendAsync(GitHubRest.Request(HttpMethod.Get, uri, token), ct);
            await GitHubRest.EnsureSuccessAsync(response, "the token can't list repositories", ct);
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);

            var count = 0;
            foreach (var repo in doc.RootElement.EnumerateArray())
            {
                count++;
                repositories.Add(new GitHubRepositoryInfo(
                    repo.GetProperty("full_name").GetString()!,
                    repo.GetProperty("owner").GetProperty("login").GetString()!,
                    repo.GetProperty("name").GetString()!,
                    repo.TryGetProperty("private", out var isPrivate) && isPrivate.GetBoolean(),
                    repo.TryGetProperty("permissions", out var permissions) && permissions.TryGetProperty("push", out var push) && push.GetBoolean(),
                    Text(repo, "default_branch"),
                    repo.TryGetProperty("pushed_at", out var pushed) && pushed.ValueKind == JsonValueKind.String ? pushed.GetDateTimeOffset() : null,
                    repo.GetProperty("html_url").GetString()!));
            }

            if (count < 100)
            {
                break;
            }
        }

        return repositories.Count > MaxRepositories ? [.. repositories.Take(MaxRepositories)] : repositories;
    }

    private HttpRequestMessage Form(string path, Dictionary<string, string> fields)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_web, path)) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("mcc", MccInfo.Version.Split('+')[0]));
        return request;
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var body = await response.Content.ReadAsStringAsync(ct);
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            throw new GitHubApiException(response.StatusCode,
                $"GitHub answered {(int)response.StatusCode} without JSON: {(body.Length > 200 ? body[..200] : body)}");
        }
    }

    private static string Describe(string? code, JsonElement root)
    {
        var description = Text(root, "error_description");
        return code switch
        {
            "device_flow_disabled" => "device sign-in is turned off for this OAuth app: tick \"Enable Device Flow\" in its settings on GitHub",
            "incorrect_client_credentials" or "Not Found" => "GitHub doesn't know this client ID: check it in the OAuth app's settings",
            null => "GitHub's answer had no token and no error",
            _ => description is null ? code : $"{code}: {description}",
        };
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
