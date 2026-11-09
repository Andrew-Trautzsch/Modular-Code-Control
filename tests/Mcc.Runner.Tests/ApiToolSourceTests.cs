using System.Net;
using System.Text;
using System.Text.Json;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;
using Mcc.Runner.Tools;

namespace Mcc.Runner.Tests;

/// <summary>
/// How runs get tools from the API and when they fall back to tool folders. The API itself is faked here; the real
/// round trip is covered by the API tests.
/// </summary>
public sealed class ApiToolSourceTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _toolsDir = Directory.CreateTempSubdirectory("mcc-apitools-").FullName;

    public void Dispose() => Directory.Delete(_toolsDir, recursive: true);

    private sealed class FakeApi(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body, MccJson.Options), Encoding.UTF8, "application/json") };

    private static FallbackToolSource Source(FakeApi api, IToolSource? files) =>
        new(new ApiToolSource(new MccApiClient(new HttpClient(api), new Uri("http://api.test"), "t")), files);

    /// <summary>A valid tool folder written to disk, and its package.</summary>
    private async Task<ToolPackage> WriteToolAsync(string id, string instructions = "Review the change.", string? toolsDir = null)
    {
        toolsDir ??= _toolsDir;
        var dir = Path.Combine(toolsDir, id);
        Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(Path.Combine(dir, "tool.yaml"), $"""
            id: {id}
            version: 1.0.0
            type: reviewer
            description: Test tool.
            inputs: [diff]
            output:
              schema: output.schema.json
              kind: findings
            permissions:
              read: [repo]
              outputs: [pr_summary_comment]
            """, Ct);
        await File.WriteAllTextAsync(Path.Combine(dir, "SKILL.md"), $"---\nname: {id}\ndescription: Test tool.\n---\n\n{instructions}\n", Ct);
        File.Copy(Path.Combine(FindRepoRoot(), "tools", "security-review", "output.schema.json"), Path.Combine(dir, "output.schema.json"));

        var result = await new FileToolSource(toolsDir).ResolveAsync(id, "^1.0.0", Ct);
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        return result.Package;
    }

    private static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "MCC.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("could not find the repository root (MCC.slnx)");
    }

    private static ToolPackageResponse Response(ToolPackage package, string? hash = null) =>
        new(package.Id, package.Version, hash ?? package.ContentHash, "live", [.. package.Contents.Select(ToolFileDto.From)]);

    [Fact]
    public async Task Tools_come_from_the_api_when_it_has_them()
    {
        var onDisk = await WriteToolAsync("api-tool");
        var published = await WriteToolAsync("api-tool", "Published instructions.", Directory.CreateDirectory(Path.Combine(_toolsDir, "_published")).FullName);
        var api = new FakeApi(_ => Json(HttpStatusCode.OK, Response(published)));
        var source = Source(api, new FileToolSource(_toolsDir));

        var result = await source.ResolveAsync("api-tool", "^1.0.0", Ct);

        // The published package wins, even though a folder for the tool exists.
        Assert.True(result.IsValid, string.Join("; ", result.Errors));
        Assert.Contains("Published instructions.", result.Package.SkillText, StringComparison.Ordinal);
        Assert.NotEqual(onDisk.ContentHash, result.Package.ContentHash);
        Assert.Empty(source.FellBack);
    }

    [Fact]
    public async Task Tools_the_api_does_not_have_come_from_their_folder()
    {
        var onDisk = await WriteToolAsync("local-only");
        var api = new FakeApi(_ => Json(HttpStatusCode.NotFound, new { Title = "local-only has no live version" }));
        var source = Source(api, new FileToolSource(_toolsDir));

        var result = await source.ResolveAsync("local-only", "^1.0.0", Ct);

        Assert.True(result.IsValid);
        Assert.Equal(onDisk.ContentHash, result.Package.ContentHash);
        var (toolId, reason) = Assert.Single(source.FellBack);
        Assert.Equal("local-only", toolId);
        Assert.Contains("no live version", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unreachable_api_is_asked_once_then_folders_are_used()
    {
        await WriteToolAsync("first");
        await WriteToolAsync("second");
        var api = new FakeApi(_ => throw new HttpRequestException("connection refused"));
        var source = Source(api, new FileToolSource(_toolsDir));

        Assert.True((await source.ResolveAsync("first", "^1.0.0", Ct)).IsValid);
        Assert.True((await source.ResolveAsync("second", "^1.0.0", Ct)).IsValid);

        Assert.Equal(1, api.Calls);
        Assert.Equal(2, source.FellBack.Count);
        Assert.Contains("unreachable", source.FellBack[0].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_package_that_fails_the_hash_check_is_an_error_not_a_fallback()
    {
        var package = await WriteToolAsync("tampered");
        var api = new FakeApi(_ => Json(HttpStatusCode.OK, Response(package, hash: new string('0', 64))));
        var source = Source(api, new FileToolSource(_toolsDir));

        var result = await source.ResolveAsync("tampered", "^1.0.0", Ct);

        Assert.False(result.IsValid);
        Assert.Contains("content hash mismatch", result.Errors[0].Message, StringComparison.Ordinal);
        Assert.Empty(source.FellBack);
    }

    [Fact]
    public async Task A_rejected_token_is_an_error_not_a_fallback()
    {
        await WriteToolAsync("guarded");
        var api = new FakeApi(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var source = Source(api, new FileToolSource(_toolsDir));

        var result = await source.ResolveAsync("guarded", "^1.0.0", Ct);

        Assert.False(result.IsValid);
        Assert.Contains("MCC_API_TOKEN", result.Errors[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_folders_api_failures_are_reported()
    {
        var api = new FakeApi(_ => throw new HttpRequestException("connection refused"));
        var source = Source(api, files: null);

        var result = await source.ResolveAsync("anything", "^1.0.0", Ct);

        Assert.False(result.IsValid);
        Assert.Contains("unreachable", result.Errors[0].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Listing_merges_api_and_folder_tools_preferring_the_api()
    {
        var both = await WriteToolAsync("both");
        await WriteToolAsync("folder-only");
        var api = new FakeApi(_ => Json(HttpStatusCode.OK, new[] { Response(both) }));
        var source = Source(api, new FileToolSource(_toolsDir));

        var all = await source.LoadAllAsync(Ct);

        Assert.Equal(["both", "folder-only"], all.Select(r => r.ToolId).Order());
        Assert.Single(all, r => r.ToolId == "both");
        Assert.StartsWith("http://api.test/", all.Single(r => r.ToolId == "both").Location, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_request_asks_for_the_tool_and_range_with_the_token()
    {
        HttpRequestMessage? seen = null;
        var api = new FakeApi(request =>
        {
            seen = request;
            return Json(HttpStatusCode.NotFound, new { Title = "nope" });
        });

        await Source(api, files: null).ResolveAsync("security-review", "^1.2.0", Ct);

        Assert.NotNull(seen);
        Assert.Equal("http://api.test/api/tools/security-review/package?version=%5E1.2.0", seen.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer t", seen.Headers.Authorization!.ToString());
    }
}
