using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mcc.Api.Tests;

/// <summary>
/// The dashboard's API client is generated from a copy of the API's OpenAPI description
/// (<c>web/dashboard/src/api/openapi.json</c>). These tests fail when the API changes and the copy doesn't.
/// To update the copy: run the API tests with <c>MCC_UPDATE_OPENAPI=1</c>, then <c>npm run api:generate</c> in
/// <c>web/dashboard</c>.
/// </summary>
public sealed class OpenApiDocumentTests(ApiFixture api)
{
    private const string UpdateVariable = "MCC_UPDATE_OPENAPI";

    private static readonly string CopyPath = Path.Combine(Path.GetDirectoryName(TestTools.ToolsDir)!, "web", "dashboard", "src", "api", "openapi.json");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<JsonObject> CurrentDocumentAsync()
    {
        using var client = api.Factory.CreateClient();
        var document = JsonNode.Parse(await client.GetStringAsync("/openapi/v1.json", Ct))!.AsObject();
        document.Remove("servers"); // depends on the host serving it
        return document;
    }

    private static string Format(JsonNode document) =>
        document.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n";

    [Fact]
    public async Task The_dashboard_copy_matches_the_api()
    {
        var current = Format(await CurrentDocumentAsync());
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CopyPath)!);
            await File.WriteAllTextAsync(CopyPath, current, Ct);
            return;
        }

        Assert.True(File.Exists(CopyPath), $"{CopyPath} is missing; run the API tests with {UpdateVariable}=1 to create it");
        var copy = (await File.ReadAllTextAsync(CopyPath, Ct)).ReplaceLineEndings("\n");
        Assert.True(copy == current,
            $"The API changed, so the dashboard's copy of its OpenAPI description is out of date. Run the API tests with {UpdateVariable}=1, then `npm run api:generate` in web/dashboard.");
    }

    [Theory]
    [InlineData("/api/instances", "get")]
    [InlineData("/api/instances/{id}", "get")]
    [InlineData("/api/runs/{id}", "get")]
    [InlineData("/api/tools/{toolId}", "get")]
    [InlineData("/api/tools/{toolId}/candidates", "post")]
    [InlineData("/api/instance-configs", "post")]
    [InlineData("/api/delivery", "get")]
    public async Task Endpoints_declare_their_response_shape(string path, string method)
    {
        var document = await CurrentDocumentAsync();

        var ok = document["paths"]?[path]?[method]?["responses"]?["200"];
        Assert.NotNull(ok);
        Assert.NotNull(ok["content"]?["application/json"]?["schema"]);
    }

    [Fact]
    public async Task Enums_are_described_as_the_snake_case_strings_the_api_sends()
    {
        var document = await CurrentDocumentAsync();

        var schemas = document["components"]!["schemas"]!.AsObject();
        var status = schemas["ToolVersionStatus"];
        Assert.NotNull(status);
        Assert.Equal(["observed", "candidate", "live", "retired"], status["enum"]!.AsArray().Select(v => v!.GetValue<string>()));
    }
}
