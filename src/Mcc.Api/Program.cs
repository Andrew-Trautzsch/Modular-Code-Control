using System.Text.Json;
using System.Text.Json.Serialization;
using Mcc.Api.Auth;
using Mcc.Api.Data;
using Mcc.Api.Endpoints;
using Mcc.Api.Ingestion;
using Mcc.Core;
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

// Pull requests for promoted tools and saved instance configs (GitHub:Token from user-secrets).
var gitHubHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
builder.Services.AddSingleton<Mcc.Api.Tools.IToolDelivery>(services =>
    new Mcc.Api.Tools.GitHubToolDelivery(services.GetRequiredService<IConfiguration>(), gitHubHttp));
builder.Services.AddSingleton<Mcc.Api.Instances.IInstanceDelivery>(services =>
    new Mcc.Api.Instances.GitHubInstanceDelivery(services.GetRequiredService<IConfiguration>(), gitHubHttp));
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
api.MapInstancesEndpoints();
api.MapToolsEndpoints();
api.MapToolPackageEndpoints();
api.MapToolEditingEndpoints();
api.MapInstanceConfigEndpoints();

app.Run();

/// <summary>Exposed so integration tests can host the API in memory.</summary>
public partial class Program;

public sealed record ApiInfo(string Name, string Version);

/// <param name="Status"><c>healthy</c> or <c>unhealthy</c>.</param>
/// <param name="Database"><c>connected</c> or <c>unreachable</c>.</param>
public sealed record HealthStatus(string Status, string Database);
