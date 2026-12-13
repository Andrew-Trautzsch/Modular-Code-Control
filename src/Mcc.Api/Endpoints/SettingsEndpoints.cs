using Mcc.Api.Settings;
using Mcc.Api.Tools;

namespace Mcc.Api.Endpoints;

/// <summary>
/// The dashboard's Settings page: the Claude account runs use, and signing in to GitHub. Secrets go in and never come
/// back out: responses show a hint (first and last characters) and a label.
/// </summary>
public static class SettingsEndpoints
{
    public static void MapSettingsEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/settings/claude", (ClaudeAccount claude, CancellationToken ct) => Run(() => claude.GetAsync(ct)))
            .WithSummary("The Claude account runs started by the dashboard use (never the token itself)")
            .Returns<ClaudeSettings>();

        api.MapPut("/settings/claude", (SaveClaudeCredentialRequest request, ClaudeAccount claude, CancellationToken ct) =>
                Run(() => claude.SaveAsync(request, ct)))
            .WithSummary("Store a Claude token (from `claude setup-token`) or Anthropic API key, encrypted")
            .Returns<ClaudeSettings>(StatusCodes.Status400BadRequest);

        api.MapDelete("/settings/claude", (ClaudeAccount claude, CancellationToken ct) => Run(async () =>
            {
                await claude.RemoveAsync(ct);
                return await claude.GetAsync(ct);
            }))
            .WithSummary("Forget the stored Claude account (runs fall back to this machine's Claude Code login)")
            .Returns<ClaudeSettings>();

        api.MapPost("/settings/claude/check", (ClaudeAccount claude, CancellationToken ct) => Run(() => claude.CheckAsync(ct)))
            .WithSummary("Send one tiny request with the stored Claude account to show whether it works")
            .WithDescription("Uses a little of the account's usage. Always 200 when an account is stored: `ok` false with the error when Claude refused it.")
            .Returns<ClaudeCheckResponse>(StatusCodes.Status404NotFound);

        api.MapGet("/settings/github", (GitHubSignIn github, CancellationToken ct) => Run(() => github.GetAsync(ct)))
            .WithSummary("GitHub: the OAuth app's client ID, the signed-in account, and where MCC's token comes from")
            .Returns<GitHubSettings>();

        api.MapPut("/settings/github/client-id", (SetGitHubClientIdRequest request, GitHubSignIn github, CancellationToken ct) =>
                Run(() => github.SetClientIdAsync(request.ClientId, ct)))
            .WithSummary("Set the client ID of the GitHub OAuth app used to sign in (public, not a secret)")
            .Returns<GitHubSettings>(StatusCodes.Status400BadRequest);

        api.MapPost("/settings/github/sign-in", (GitHubSignIn github, CancellationToken ct) => Run(() => github.StartAsync(ct)))
            .WithSummary("Start signing in to GitHub: returns a code for the person to enter on github.com")
            .Returns<GitHubSignInStart>(StatusCodes.Status409Conflict, StatusCodes.Status502BadGateway);

        api.MapPost("/settings/github/sign-in/{flowId}", (string flowId, GitHubSignIn github, CancellationToken ct) =>
                Run(() => github.PollAsync(flowId, ct)))
            .WithSummary("Check whether the person approved the sign-in; poll every `interval_seconds` until it isn't pending")
            .Returns<GitHubSignInPoll>(StatusCodes.Status404NotFound);

        api.MapDelete("/settings/github/sign-in", (GitHubSignIn github, CancellationToken ct) => Run(async () =>
            {
                await github.SignOutAsync(ct);
                return await github.GetAsync(ct);
            }))
            .WithSummary("Sign out of GitHub (the token is deleted here; revoke the app's access on github.com to end it there too)")
            .Returns<GitHubSettings>();

        api.MapGet("/github/repositories", (GitHubSignIn github, CancellationToken ct) => Run(() => github.ListRepositoriesAsync(ct)))
            .WithSummary("Repositories the signed-in account can access, most recently updated first (up to 500)")
            .Returns<List<GitHubRepositorySummary>>(StatusCodes.Status409Conflict, StatusCodes.Status502BadGateway);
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
