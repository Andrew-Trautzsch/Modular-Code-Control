using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mcc.Api.Data;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;
using Mcc.Runner.Tools;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Tests;

/// <summary>Publishing tool packages to the database and running them from it.</summary>
public sealed class ToolPackageTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly HttpClient _client = api.CreateAuthorizedClient();

    private static string UniqueToolId() => TestTools.UniqueId("pub");

    private static PublishToolRequest Package(string toolId, string version, string extraInstructions = "") =>
        TestTools.Package(toolId, version, extraInstructions);

    private async Task<(HttpStatusCode Status, JsonElement Body)> PublishAsync(PublishToolRequest request)
    {
        var response = await _client.PostAsJsonAsync("/api/tools/publish", request, MccJson.Options, Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private async Task<(HttpStatusCode Status, JsonElement Body)> GetPackageAsync(string toolId, string version)
    {
        var response = await _client.GetAsync($"/api/tools/{toolId}/package?version={Uri.EscapeDataString(version)}", Ct);
        return (response.StatusCode, await response.Content.ReadFromJsonAsync<JsonElement>(Ct));
    }

    private MccApiClient ToolClient() => new(api.Factory.CreateClient(), new Uri("http://localhost/"), ApiFixture.Token);

    [Fact]
    public async Task Publishing_makes_the_version_live_and_serves_the_same_package_back()
    {
        var id = UniqueToolId();
        var request = Package(id, "1.0.0");
        var expected = ToolPackageReader.Read(id, "test", [.. request.Files.Select(f => f.ToToolFile())]).Package!;

        var (status, published) = await PublishAsync(request);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(published.GetProperty("created").GetBoolean());
        Assert.Equal("live", published.GetProperty("status").GetString());
        Assert.Equal(expected.ContentHash, published.GetProperty("content_hash").GetString());

        var (getStatus, package) = await GetPackageAsync(id, "^1.0.0");
        Assert.Equal(HttpStatusCode.OK, getStatus);
        Assert.Equal("1.0.0", package.GetProperty("version").GetString());
        Assert.Equal(expected.ContentHash, package.GetProperty("content_hash").GetString());
        Assert.Equal(request.Files.Count, package.GetProperty("files").GetArrayLength());

        var all = await _client.GetFromJsonAsync<JsonElement>("/api/tool-packages", Ct);
        Assert.Contains(all.EnumerateArray(), p => p.GetProperty("tool_id").GetString() == id);

        // The tool list says what each version is and can do, for the library and the pipeline editor.
        var tools = await _client.GetFromJsonAsync<JsonElement>("/api/tools", Ct);
        var about = tools.EnumerateArray().Single(t => t.GetProperty("id").GetString() == id).GetProperty("versions")[0].GetProperty("about");
        Assert.Equal(expected.Manifest.Description, about.GetProperty("description").GetString());
        Assert.Equal("findings", about.GetProperty("output_format").GetString());
        Assert.Equal(["read"], about.GetProperty("abilities").EnumerateArray().Select(a => a.GetString()));
    }

    [Fact]
    public async Task Publishing_the_same_content_again_changes_nothing()
    {
        var request = Package(UniqueToolId(), "1.0.0");
        await PublishAsync(request);

        var (status, again) = await PublishAsync(request);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(again.GetProperty("created").GetBoolean());
    }

    [Fact]
    public async Task A_new_version_retires_the_old_one_which_stays_runnable_when_pinned()
    {
        var id = UniqueToolId();
        await PublishAsync(Package(id, "1.0.0"));

        var (_, published) = await PublishAsync(Package(id, "1.1.0", "\nAlso check logging.\n"));

        Assert.Equal("1.0.0", published.GetProperty("previously_live").GetString());

        var (_, latest) = await GetPackageAsync(id, "^1.0.0");
        Assert.Equal("1.1.0", latest.GetProperty("version").GetString());

        var (pinnedStatus, pinned) = await GetPackageAsync(id, "1.0.0");
        Assert.Equal(HttpStatusCode.OK, pinnedStatus);
        Assert.Equal("retired", pinned.GetProperty("status").GetString());

        var (tooOld, problem) = await GetPackageAsync(id, "~1.0.0");
        Assert.Equal(HttpStatusCode.NotFound, tooOld);
        Assert.Contains("1.1.0", problem.GetProperty("title").GetString(), StringComparison.Ordinal);

        await using var db = api.CreateDbContext();
        Assert.Equal(1, await db.ToolVersions.CountAsync(v => v.ToolId == id && v.Status == ToolVersionStatus.Live, Ct));
    }

    [Fact]
    public async Task Different_content_under_a_published_version_is_refused()
    {
        var id = UniqueToolId();
        await PublishAsync(Package(id, "1.0.0"));

        var (status, body) = await PublishAsync(Package(id, "1.0.0", "\nChanged.\n"));

        Assert.Equal(HttpStatusCode.Conflict, status);
        var error = Assert.Single(body.GetProperty("errors").EnumerateArray());
        Assert.Equal("tool.yaml:version", error.GetProperty("path").GetString());
        Assert.Contains("bump the version", error.GetProperty("message").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Invalid_packages_are_refused_with_every_problem()
    {
        var request = Package(UniqueToolId(), "1.0.0");
        var withoutSkill = new PublishToolRequest([.. request.Files.Where(f => f.Path != "SKILL.md")]);

        var (status, body) = await PublishAsync(withoutSkill);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(body.GetProperty("errors").EnumerateArray(), e => e.GetProperty("path").GetString() == "SKILL.md");
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("scripts/../../escape.txt")]
    [InlineData("/etc/escape.txt")]
    [InlineData("C:/escape.txt")]
    public async Task Unsafe_paths_are_refused(string path)
    {
        var request = Package(UniqueToolId(), "1.0.0");
        var sneaky = new PublishToolRequest([.. request.Files, new ToolFileDto(path, "x")]);

        var (status, body) = await PublishAsync(sneaky);

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Contains(body.GetProperty("errors").EnumerateArray(), e => e.GetProperty("path").GetString() == path);
    }

    [Fact]
    public async Task A_version_seen_in_telemetry_becomes_the_published_one()
    {
        var id = UniqueToolId();
        var request = Package(id, "1.0.0");
        var hash = ToolPackageReader.Read(id, "test", [.. request.Files.Select(f => f.ToToolFile())]).Package!.ContentHash;

        await using (var db = api.CreateDbContext())
        {
            db.Tools.Add(new ToolRecord { Id = id, FirstSeenAt = DateTimeOffset.UtcNow });
            db.ToolVersions.Add(new ToolVersionRecord
            {
                ToolId = id, Version = "1.0.0", ContentHash = hash, Status = ToolVersionStatus.Observed,
                Source = ToolVersionSource.Imported, FirstSeenAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        }

        var (status, _) = await PublishAsync(request);

        Assert.Equal(HttpStatusCode.OK, status);
        await using var check = api.CreateDbContext();
        var version = Assert.Single(await check.ToolVersions.Where(v => v.ToolId == id).ToListAsync(Ct));
        Assert.Equal(ToolVersionStatus.Live, version.Status);
        Assert.NotNull(version.FilesJson);
    }

    [Fact]
    public async Task Unknown_tools_and_bad_ranges_are_reported()
    {
        var (missing, _) = await GetPackageAsync(UniqueToolId(), "^1.0.0");
        Assert.Equal(HttpStatusCode.NotFound, missing);

        var (bad, _) = await GetPackageAsync(UniqueToolId(), "one point oh");
        Assert.Equal(HttpStatusCode.BadRequest, bad);
    }

    [Fact]
    public async Task Publishing_needs_the_api_token()
    {
        using var anonymous = api.Factory.CreateClient();

        var response = await anonymous.PostAsJsonAsync("/api/tools/publish", Package(UniqueToolId(), "1.0.0"), MccJson.Options, Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task The_repository_tools_hash_the_same_from_the_api_as_from_their_folders()
    {
        var fromFiles = (await new FileToolSource(TestTools.ToolsDir).LoadAllAsync(Ct)).ToList();
        Assert.NotEmpty(fromFiles);
        var client = ToolClient();

        foreach (var tool in fromFiles)
        {
            var published = await client.PublishAsync(tool.Package!, Ct);
            Assert.True(published.Succeeded, published.Failure?.Message);
        }

        var source = new ApiToolSource(client);
        foreach (var tool in fromFiles)
        {
            var fromApi = await source.ResolveAsync(tool.ToolId, "^1.0.0", Ct);

            Assert.True(fromApi.IsValid, string.Join("; ", fromApi.Errors));
            Assert.Equal(tool.Package!.ContentHash, fromApi.Package!.ContentHash);
            Assert.Equal(tool.Package.SkillText, fromApi.Package.SkillText);
            Assert.Equal(tool.Package.OutputSchemaText, fromApi.Package.OutputSchemaText);
        }
    }

    [Fact]
    public async Task Tampered_packages_are_rejected_by_the_hash_check()
    {
        var id = UniqueToolId();
        await PublishAsync(Package(id, "1.0.0"));
        await using (var db = api.CreateDbContext())
        {
            var version = await db.ToolVersions.SingleAsync(v => v.ToolId == id, Ct);
            version.FilesJson = version.FilesJson!.Replace("# Security review", "# Something else", StringComparison.Ordinal);
            await db.SaveChangesAsync(Ct);
        }

        var result = await new ApiToolSource(ToolClient()).ResolveAsync(id, "1.0.0", Ct);

        Assert.False(result.IsValid);
        Assert.Contains("content hash mismatch", result.Errors[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Binary_files_survive_the_round_trip()
    {
        var id = UniqueToolId();
        var request = Package(id, "1.0.0");
        var bytes = new byte[] { 0, 1, 2, 255, 254 };
        var withBinary = new PublishToolRequest([.. request.Files, ToolFileDto.From(new ToolFile("scripts/data.bin", bytes))]);
        Assert.Equal(ToolFileDto.Base64, withBinary.Files[^1].Encoding);

        var (status, body) = await PublishAsync(withBinary);
        Assert.Equal(HttpStatusCode.OK, status);

        var result = await new ApiToolSource(ToolClient()).ResolveAsync(id, "1.0.0", Ct);
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Equal(body.GetProperty("content_hash").GetString(), result.Package.ContentHash);
        Assert.Equal(bytes, result.Package.Contents.Single(f => f.RelativePath == "scripts/data.bin").Content);
    }
}
