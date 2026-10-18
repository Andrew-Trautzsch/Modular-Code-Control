using Mcc.Adapters.Mock;
using Mcc.Core;

namespace Mcc.Adapters.Tests;

public class MockAdapterTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static AgentRequest Request(string toolId) => new()
    {
        ToolId = toolId,
        Instructions = "i",
        Input = "diff",
        WorkingDirectory = ".",
    };

    [Fact]
    public async Task Returns_the_canned_json_for_the_tool()
    {
        var adapter = new MockAdapter().Respond("security-review", MockResponse.Json("""{ "findings": [] }"""));

        var result = await adapter.RunAsync(Request("security-review"), Ct);

        Assert.Equal(ToolExitStatus.Ok, result.ExitStatus);
        Assert.Equal(0, result.Output!.Value.GetProperty("findings").GetArrayLength());
        Assert.Equal("mock-model", result.Model);
    }

    [Fact]
    public async Task Text_responses_have_no_parsed_output()
    {
        var adapter = new MockAdapter().Respond("t", MockResponse.Text("not json"));

        var result = await adapter.RunAsync(Request("t"), Ct);

        Assert.Equal(ToolExitStatus.Ok, result.ExitStatus);
        Assert.Null(result.Output);
        Assert.Equal("not json", result.RawOutput);
    }

    [Fact]
    public async Task Simulates_timeouts_and_failures()
    {
        var adapter = new MockAdapter()
            .Respond("slow", MockResponse.Timeout())
            .Respond("broken", MockResponse.Failure("boom"));

        Assert.Equal(ToolExitStatus.Timeout, (await adapter.RunAsync(Request("slow"), Ct)).ExitStatus);
        var broken = await adapter.RunAsync(Request("broken"), Ct);
        Assert.Equal(ToolExitStatus.Error, broken.ExitStatus);
        Assert.Equal("boom", broken.Error);
    }

    [Fact]
    public async Task Unknown_tool_is_an_error()
    {
        var result = await new MockAdapter().RunAsync(Request("nope"), Ct);

        Assert.Equal(ToolExitStatus.Error, result.ExitStatus);
        Assert.Contains("nope", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Records_every_request()
    {
        var adapter = new MockAdapter().Respond("a", MockResponse.Json("{}"));

        await adapter.RunAsync(Request("a"), Ct);
        await adapter.RunAsync(Request("b"), Ct);

        Assert.Equal(["a", "b"], adapter.Requests.Select(r => r.ToolId));
    }

    [Fact]
    public async Task Loads_responses_from_a_directory()
    {
        var dir = Directory.CreateTempSubdirectory("mcc-mock-").FullName;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "security-review.json"), """{ "findings": [] }""", Ct);

            var adapter = MockAdapter.FromDirectory(dir);
            var result = await adapter.RunAsync(Request("security-review"), Ct);

            Assert.Equal(ToolExitStatus.Ok, result.ExitStatus);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
