using Mcc.Api.Data;
using Mcc.Api.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(ApiFixture))]

namespace Mcc.Api.Tests;

/// <summary>
/// One throwaway PostgreSQL container for the whole test run (Docker must be running), and the API hosted in memory
/// against it with migrations applied.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:18").Build();

    public WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public const string Token = "test-token";

    public string KeysDirectory { get; } = Directory.CreateTempSubdirectory("mcc-test-keys-").FullName;

    public string ConnectionString => _postgres.GetConnectionString();

    /// <summary>A client that sends the API token.</summary>
    public HttpClient CreateAuthorizedClient()
    {
        var client = Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", Token);
        return client;
    }

    public async ValueTask InitializeAsync()
    {
        await _postgres.StartAsync();

        Factory = new WebApplicationFactory<Program>().WithWebHostBuilder(web =>
        {
            web.UseEnvironment("Testing");
            web.UseSetting("ConnectionStrings:Mcc", ConnectionString);
            web.UseSetting("Database:MigrateOnStartup", "true");
            web.UseSetting("Api:Tokens:0", Token);
            // Encryption keys for stored settings go to a throwaway folder, never the machine's real key ring.
            web.UseSetting("Secrets:KeysDirectory", KeysDirectory);
            // Watches are checked by the tests themselves, never by the timer (which would call GitHub).
            web.UseSetting("Watches:Poll", "false");
        });

        // Starting the host applies migrations.
        _ = Factory.Server;
    }

    public async ValueTask DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _postgres.DisposeAsync();
        try
        {
            Directory.Delete(KeysDirectory, recursive: true);
        }
        catch (IOException)
        {
            // A temp folder; leaving it is harmless.
        }
    }

    /// <summary>A context on the test database, for arranging and checking data directly.</summary>
    public MccDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<MccDbContext>().UseMcc(ConnectionString).Options);
}
