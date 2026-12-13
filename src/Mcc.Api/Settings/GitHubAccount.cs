using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using Mcc.Api.Tools;
using Mcc.Core.Validation;
using Mcc.GitHub;

namespace Mcc.Api.Settings;

/// <summary>The GitHub token MCC acts with (opening pull requests, listing repositories), or null when there is none.</summary>
public interface IGitHubTokenSource
{
    string? Token { get; }

    /// <summary>Why there's no token and what to do about it, when <see cref="Token"/> is null.</summary>
    string MissingReason { get; }
}

public enum GitHubTokenOrigin
{
    /// <summary>Signed in from the dashboard (device flow).</summary>
    SignIn,

    /// <summary><c>GitHub:Token</c> from configuration (user-secrets), the setup before sign-in existed.</summary>
    Configuration,

    None,
}

/// <param name="ClientId">The GitHub OAuth app's client ID (public), needed before signing in.</param>
/// <param name="Origin">Where the token MCC uses comes from: the sign-in wins over a configured token.</param>
public sealed record GitHubSettings(
    string? ClientId, bool SignedIn, string? Login, string? Name, string? AvatarUrl, IReadOnlyList<string> Scopes, GitHubTokenOrigin Origin,
    DateTimeOffset? SignedInAt);

public sealed record SetGitHubClientIdRequest(string ClientId);

/// <summary>Show <paramref name="UserCode"/> and send the person to <paramref name="VerificationUri"/>; then poll with <paramref name="FlowId"/>.</summary>
public sealed record GitHubSignInStart(string FlowId, string UserCode, string VerificationUri, DateTimeOffset ExpiresAt, int IntervalSeconds);

public enum GitHubSignInStatus
{
    Pending,
    SignedIn,
    Expired,
    Denied,
    Failed,
}

/// <param name="IntervalSeconds">How long to wait before polling again.</param>
public sealed record GitHubSignInPoll(GitHubSignInStatus Status, int IntervalSeconds, string? Login, string? Message);

public sealed record GitHubRepositorySummary(
    string FullName, string Owner, string Name, bool Private, bool CanPush, string? DefaultBranch, DateTimeOffset? PushedAt, string Url);

/// <summary>
/// The GitHub account MCC acts as. The signed-in token is kept decrypted in memory (loaded at startup, replaced on
/// sign-in and sign-out) so code that opens pull requests can read it without a database call.
/// </summary>
public sealed class GitHubAccount(IConfiguration configuration) : IGitHubTokenSource
{
    private volatile string? _signedInToken;

    public string? ConfiguredToken => configuration["GitHub:Token"] is { Length: > 0 } token ? token : null;

    public string? Token => _signedInToken ?? ConfiguredToken;

    public GitHubTokenOrigin Origin =>
        _signedInToken is not null ? GitHubTokenOrigin.SignIn : ConfiguredToken is not null ? GitHubTokenOrigin.Configuration : GitHubTokenOrigin.None;

    public string MissingReason => "not signed in to GitHub (sign in under Settings in the dashboard)";

    internal void Use(string? token) => _signedInToken = string.IsNullOrEmpty(token) ? null : token;

    /// <summary>Loads the stored sign-in. A failure (database down) leaves MCC signed out rather than stopping the API.</summary>
    public async Task LoadAsync(IServiceProvider services, ILogger logger, CancellationToken ct)
    {
        try
        {
            using var scope = services.CreateScope();
            Use(await scope.ServiceProvider.GetRequiredService<SettingsStore>().GetValueAsync(SettingKeys.GitHubToken, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couldn't load the GitHub sign-in; continuing signed out");
        }
    }
}

/// <summary>Sign-ins in progress: the device code stays here (it's what gets exchanged for the token), the person sees only the user code.</summary>
public sealed class GitHubSignInFlows(TimeProvider time)
{
    private readonly ConcurrentDictionary<string, Flow> _flows = new(StringComparer.Ordinal);

    internal sealed class Flow
    {
        public required string ClientId { get; init; }

        public required string DeviceCode { get; init; }

        public required DateTimeOffset ExpiresAt { get; init; }

        public TimeSpan Interval { get; set; }

        public DateTimeOffset NextPollAt { get; set; }
    }

    internal string Add(string clientId, DeviceAuthorization authorization)
    {
        Prune();
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var now = time.GetUtcNow();
        _flows[id] = new Flow
        {
            ClientId = clientId,
            DeviceCode = authorization.DeviceCode,
            ExpiresAt = now + authorization.ExpiresIn,
            Interval = authorization.Interval,
            NextPollAt = now + authorization.Interval,
        };
        return id;
    }

    internal Flow? Find(string id) => _flows.TryGetValue(id, out var flow) ? flow : null;

    internal void Remove(string id) => _flows.TryRemove(id, out _);

    private void Prune()
    {
        var now = time.GetUtcNow();
        foreach (var (id, flow) in _flows)
        {
            if (flow.ExpiresAt < now)
            {
                _flows.TryRemove(id, out _);
            }
        }
    }
}

/// <summary>The dashboard's GitHub settings: the OAuth app's client ID, signing in and out, and the account's repositories.</summary>
public sealed class GitHubSignIn(SettingsStore store, GitHubAccount account, GitHubSignInFlows flows, GitHubAccountApi github, TimeProvider time)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Profile(string? Name, string? AvatarUrl, IReadOnlyList<string> Scopes);

    public async Task<GitHubSettings> GetAsync(CancellationToken ct)
    {
        var clientId = await store.GetValueAsync(SettingKeys.GitHubClientId, ct);
        var signIn = await store.FindAsync(SettingKeys.GitHubToken, ct);
        var profile = signIn?.Details is { } details ? JsonSerializer.Deserialize<Profile>(details, Json) : null;
        return new GitHubSettings(clientId, signIn is not null, signIn?.Label, profile?.Name, profile?.AvatarUrl, profile?.Scopes ?? [],
            account.Origin, signIn?.UpdatedAt);
    }

    public async Task<GitHubSettings> SetClientIdAsync(string? clientId, CancellationToken ct)
    {
        var value = clientId?.Trim() ?? "";
        if (value.Length is < 8 or > 64 || !value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-'))
        {
            throw new PublishException("that isn't an OAuth app client ID",
                [new ValidationError("client_id", "copy the Client ID from the OAuth app's page on GitHub (letters and digits, e.g. Ov23li…)")]);
        }

        await store.SetAsync(SettingKeys.GitHubClientId, value, secret: false, ct: ct);
        return await GetAsync(ct);
    }

    public async Task<GitHubSignInStart> StartAsync(CancellationToken ct)
    {
        var clientId = await store.GetValueAsync(SettingKeys.GitHubClientId, ct)
            ?? throw PublishException.Conflict("set the GitHub OAuth app's client ID first");

        DeviceAuthorization authorization;
        try
        {
            authorization = await github.StartDeviceFlowAsync(clientId, ct);
        }
        catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PublishException($"GitHub didn't start the sign-in: {ex.Message}", [], StatusCodes.Status502BadGateway);
        }

        var id = flows.Add(clientId, authorization);
        return new GitHubSignInStart(id, authorization.UserCode, authorization.VerificationUri.ToString(),
            time.GetUtcNow() + authorization.ExpiresIn, (int)authorization.Interval.TotalSeconds);
    }

    /// <summary>
    /// Asks GitHub whether the person approved. Polling sooner than GitHub allows is answered here (pending) without
    /// asking GitHub, so a fast-polling page can't get the flow slowed down or blocked.
    /// </summary>
    public async Task<GitHubSignInPoll> PollAsync(string flowId, CancellationToken ct)
    {
        var flow = flows.Find(flowId) ?? throw PublishException.NotFound("no sign-in in progress with that ID (it may have finished or expired)");
        var now = time.GetUtcNow();
        if (now > flow.ExpiresAt)
        {
            flows.Remove(flowId);
            return new GitHubSignInPoll(GitHubSignInStatus.Expired, 0, null, "the code expired; start again");
        }

        if (now < flow.NextPollAt)
        {
            return new GitHubSignInPoll(GitHubSignInStatus.Pending, Seconds(flow.NextPollAt - now), null, null);
        }

        DevicePoll poll;
        try
        {
            poll = await github.PollDeviceFlowAsync(flow.ClientId, flow.DeviceCode, ct);
        }
        catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            flow.NextPollAt = now + flow.Interval;
            return new GitHubSignInPoll(GitHubSignInStatus.Pending, Seconds(flow.Interval), null, $"couldn't reach GitHub ({ex.Message}); retrying");
        }

        switch (poll.Status)
        {
            case DevicePollStatus.Pending:
                flow.NextPollAt = now + flow.Interval;
                return new GitHubSignInPoll(GitHubSignInStatus.Pending, Seconds(flow.Interval), null, null);
            case DevicePollStatus.SlowDown:
                flow.Interval = poll.Interval ?? flow.Interval + TimeSpan.FromSeconds(5);
                flow.NextPollAt = now + flow.Interval;
                return new GitHubSignInPoll(GitHubSignInStatus.Pending, Seconds(flow.Interval), null, null);
            case DevicePollStatus.Authorized:
                flows.Remove(flowId);
                return await CompleteAsync(poll.AccessToken!, ct);
            default:
                flows.Remove(flowId);
                var status = poll.Status switch
                {
                    DevicePollStatus.Expired => GitHubSignInStatus.Expired,
                    DevicePollStatus.Denied => GitHubSignInStatus.Denied,
                    _ => GitHubSignInStatus.Failed,
                };
                return new GitHubSignInPoll(status, 0, null, poll.Error);
        }
    }

    public async Task<bool> SignOutAsync(CancellationToken ct)
    {
        var removed = await store.RemoveAsync(SettingKeys.GitHubToken, ct);
        account.Use(null);
        return removed;
    }

    public async Task<IReadOnlyList<GitHubRepositorySummary>> ListRepositoriesAsync(CancellationToken ct)
    {
        var token = account.Token ?? throw PublishException.Conflict(account.MissingReason);
        try
        {
            var repositories = await github.ListRepositoriesAsync(token, ct);
            return [.. repositories.Select(r => new GitHubRepositorySummary(r.FullName, r.Owner, r.Name, r.Private, r.CanPush, r.DefaultBranch, r.PushedAt, r.HtmlUrl))];
        }
        catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new PublishException($"couldn't list repositories: {ex.Message}", [], StatusCodes.Status502BadGateway);
        }
    }

    private async Task<GitHubSignInPoll> CompleteAsync(string token, CancellationToken ct)
    {
        GitHubUser user;
        try
        {
            user = await github.GetUserAsync(token, ct);
        }
        catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new GitHubSignInPoll(GitHubSignInStatus.Failed, 0, null, $"signed in, but reading the account failed: {ex.Message}");
        }

        var profile = JsonSerializer.Serialize(new Profile(user.Name, user.AvatarUrl, user.Scopes), Json);
        await store.SetAsync(SettingKeys.GitHubToken, token, secret: true, hint: SettingsStore.HintFor(token, 4), label: user.Login, details: profile, ct: ct);
        account.Use(token);
        return new GitHubSignInPoll(GitHubSignInStatus.SignedIn, 0, user.Login, null);
    }

    private static int Seconds(TimeSpan span) => Math.Max(1, (int)Math.Ceiling(span.TotalSeconds));
}
