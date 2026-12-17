using System.Text.Json;
using System.Text.Json.Serialization;
using Mcc.Api.Auth;
using Mcc.Api.Data;
using Mcc.Api.Endpoints;
using Mcc.Api.Ingestion;
using Mcc.Api.Settings;
using Mcc.Core;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Mcc")
    ?? throw new InvalidOperationException("Connection string 'Mcc' is not set. Set ConnectionStrings__Mcc, or use the Development settings with docker compose.");

builder.Services.AddDbContext<MccDbContext>(options => options.UseMcc(connectionString));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<EventIngestor>();
builder.Services.AddScoped<Mcc.Api.Tools.ToolPublisher>();
builder.Services.AddScoped<Mcc.Api.Tools.ToolEditor>();
builder.Services.AddScoped<Mcc.Api.Instances.InstanceConfigs>();

// Settings made in the dashboard (Claude account, GitHub sign-in). Secrets are encrypted with Data Protection keys kept
// on this machine, outside the database (Secrets:KeysDirectory; protected with DPAPI on Windows).
var keysDirectory = builder.Configuration["Secrets:KeysDirectory"] is { Length: > 0 } keys
    ? keys
    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MCC", "keys");
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("mcc").PersistKeysToFileSystem(new DirectoryInfo(keysDirectory));
if (OperatingSystem.IsWindows())
{
    dataProtection.ProtectKeysWithDpapi();
}

builder.Services.AddScoped<SettingsStore>();
builder.Services.AddSingleton<ClaudeAccountOptions>();
builder.Services.AddSingleton<IClaudeCheck, ClaudeCodeCheck>();
builder.Services.AddScoped<ClaudeAccount>();

// GitHub: the signed-in account (or GitHub:Token from user-secrets) opens pull requests for promoted tools and saved
// instance configs, and lists repositories.
var gitHubHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
builder.Services.AddSingleton<GitHubAccount>();
builder.Services.AddSingleton<IGitHubTokenSource>(services => services.GetRequiredService<GitHubAccount>());
builder.Services.AddSingleton<GitHubSignInFlows>();
builder.Services.AddSingleton(services =>
{
    var configuration = services.GetRequiredService<IConfiguration>();
    return new Mcc.GitHub.GitHubAccountApi(
        gitHubHttp,
        configuration["GitHub:WebUrl"] is { Length: > 0 } web ? new Uri(web) : null,
        configuration["GitHub:ApiUrl"] is { Length: > 0 } apiUrl ? new Uri(apiUrl) : null);
});
builder.Services.AddScoped<GitHubSignIn>();
builder.Services.AddSingleton<Mcc.Api.Tools.IToolDelivery>(services =>
    new Mcc.Api.Tools.GitHubToolDelivery(services.GetRequiredService<IConfiguration>(), gitHubHttp, services.GetRequiredService<IGitHubTokenSource>()));
builder.Services.AddSingleton<Mcc.Api.Instances.IInstanceDelivery>(services =>
    new Mcc.Api.Instances.GitHubInstanceDelivery(services.GetRequiredService<IConfiguration>(), gitHubHttp, services.GetRequiredService<IGitHubTokenSource>()));
// Runs started from the dashboard: queued, one at a time, in temporary folders (milestone 5 step 8).
builder.Services.AddSingleton<Mcc.Api.Runs.IRepositoryCheckout, Mcc.Api.Runs.GitHubCheckout>();
builder.Services.AddSingleton<Mcc.Api.Runs.IRunAdapters, Mcc.Api.Runs.RunAdapters>();
builder.Services.AddSingleton<Mcc.Api.Runs.IRunPublishers, Mcc.Api.Runs.GitHubRunPublishers>();
builder.Services.AddSingleton<Mcc.Api.Runs.RunLauncher>();
builder.Services.AddHostedService(services => services.GetRequiredService<Mcc.Api.Runs.RunLauncher>());
// Watches: pipelines that run on repositories' pull requests, found by checking GitHub every minute (milestone 6).
builder.Services.AddSingleton<Mcc.Api.Watches.IPullRequestLister, Mcc.Api.Watches.GitHubPullRequestLister>();
builder.Services.AddSingleton<Mcc.Api.Watches.PullRequestWatcher>();
builder.Services.AddHostedService(services => services.GetRequiredService<Mcc.Api.Watches.PullRequestWatcher>());
builder.Services.AddScoped<Mcc.Api.Watches.WatchService>();
// Evaluations: tool versions run on test suites' cases, with the Settings page's Claude account (milestone 7).
builder.Services.AddSingleton<Mcc.Api.Evaluations.BenchmarkLocation>();
builder.Services.AddSingleton<Mcc.Api.Evaluations.EvaluationLauncher>();
builder.Services.AddHostedService(services => services.GetRequiredService<Mcc.Api.Evaluations.EvaluationLauncher>());
builder.Services.AddSingleton<Mcc.Api.Evaluations.ExperimentRunner>();
builder.Services.AddHostedService(services => services.GetRequiredService<Mcc.Api.Evaluations.ExperimentRunner>());
builder.Services.AddSingleton<Mcc.Api.Evaluations.GuidedImprovementRunner>();
builder.Services.AddHostedService(services => services.GetRequiredService<Mcc.Api.Evaluations.GuidedImprovementRunner>());
builder.Services.AddSingleton<Mcc.Api.Evaluations.JudgeCheckRunner>();
builder.Services.AddOpenApi();

// Responses use the same snake_case JSON as telemetry.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower));

    // Numbers are numbers: the web default also accepts "42", which would describe every count as number-or-string.
    options.SerializerOptions.NumberHandling = JsonNumberHandling.Strict;
});

var app = builder.Build();

// Local development applies migrations on startup; elsewhere they are applied deliberately.
if (app.Configuration.GetValue<bool>("Database:MigrateOnStartup"))
{
    using var scope = app.Services.CreateScope();
    await scope.ServiceProvider.GetRequiredService<MccDbContext>().Database.MigrateAsync();
}

await app.Services.GetRequiredService<GitHubAccount>().LoadAsync(app.Services, app.Logger, CancellationToken.None);

// The OpenAPI description (/openapi/v1.json): the dashboard's API client is generated from it, and a test keeps the
// dashboard's copy up to date.
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    app.MapOpenApi();
}

app.MapGet("/", () => new ApiInfo("MCC API", MccInfo.Version));

app.MapGet("/health", async (MccDbContext db, CancellationToken ct) =>
        await db.Database.CanConnectAsync(ct)
            ? Results.Ok(new HealthStatus("healthy", "connected"))
            : Results.Json(new HealthStatus("unhealthy", "unreachable"), statusCode: StatusCodes.Status503ServiceUnavailable))
    .Produces<HealthStatus>()
    .Produces<HealthStatus>(StatusCodes.Status503ServiceUnavailable);

// Everything under /api needs a token.
var api = app.MapGroup("/api").AddEndpointFilter<ApiTokenFilter>();
api.MapEventsEndpoints();
api.MapRunsEndpoints();
api.MapRunLaunchEndpoints();
api.MapInstancesEndpoints();
api.MapToolsEndpoints();
api.MapToolPackageEndpoints();
api.MapToolEditingEndpoints();
api.MapInstanceConfigEndpoints();
api.MapSettingsEndpoints();
api.MapWatchesEndpoints();
api.MapEvaluationsEndpoints();
api.MapExperimentsEndpoints();
api.MapImprovementsEndpoints();

app.Run();

/// <summary>Exposed so integration tests can host the API in memory.</summary>
public partial class Program;

public sealed record ApiInfo(string Name, string Version);

/// <param name="Status"><c>healthy</c> or <c>unhealthy</c>.</param>
/// <param name="Database"><c>connected</c> or <c>unreachable</c>.</param>
public sealed record HealthStatus(string Status, string Database);
