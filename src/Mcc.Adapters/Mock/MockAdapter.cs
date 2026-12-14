using System.Collections.Concurrent;
using System.Text.Json;
using Mcc.Core;

namespace Mcc.Adapters.Mock;

/// <summary>
/// An adapter that returns pre-written responses per tool instead of calling an agent. Used for runner tests and
/// demos: fast, free, and the same every time. Unknown tools get an error result.
/// </summary>
public sealed class MockAdapter : IAgentAdapter
{
    public const string AdapterName = "mock";

    private readonly ConcurrentDictionary<string, MockResponse> _responses = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<AgentRequest> _requests = new();

    public string Name => AdapterName;

    /// <summary>Every request received, in order, so tests can check what the runner sent.</summary>
    public IReadOnlyCollection<AgentRequest> Requests => _requests;

    public MockAdapter Respond(string toolId, MockResponse response)
    {
        _responses[toolId] = response;
        return this;
    }

    /// <summary>
    /// Loads responses from a directory: <c>&lt;tool-id&gt;.json</c> files become successful JSON outputs, and
    /// <c>&lt;tool-id&gt;.txt</c> files successful text answers (for tools whose output is text).
    /// Lets the CLI run a pipeline end to end without an agent.
    /// </summary>
    public static MockAdapter FromDirectory(string directory)
    {
        var adapter = new MockAdapter();
        foreach (var file in Directory.EnumerateFiles(directory, "*.json"))
        {
            adapter.Respond(Path.GetFileNameWithoutExtension(file), MockResponse.Json(File.ReadAllText(file)));
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*.txt"))
        {
            adapter.Respond(Path.GetFileNameWithoutExtension(file), MockResponse.Text(File.ReadAllText(file)));
        }

        return adapter;
    }

    public async Task<AgentResult> RunAsync(AgentRequest request, CancellationToken cancellationToken = default)
    {
        _requests.Enqueue(request);

        if (!_responses.TryGetValue(request.ToolId, out var response))
        {
            return new AgentResult
            {
                ExitStatus = ToolExitStatus.Error,
                DurationMs = 0,
                Error = $"mock adapter has no response for tool '{request.ToolId}'",
            };
        }

        if (response.Delay > TimeSpan.Zero)
        {
            await Task.Delay(response.Delay, cancellationToken);
        }

        response.OnRun?.Invoke(request);

        return new AgentResult
        {
            ExitStatus = response.ExitStatus,
            RawOutput = response.Output,
            Output = TryParseJson(response.Output),
            Usage = response.Usage,
            Model = response.Model,
            PlanUsage = response.PlanUsage,
            DurationMs = (long)response.Delay.TotalMilliseconds,
            Error = response.Error,
            // Like Claude Code: a continued session keeps its ID, a new or forked one uses the requested ID.
            SessionId = (request.ResumeSessionId is { } resumed && !request.ForkSession ? resumed : request.SessionId)?.ToString(),
        };
    }

    private static JsonElement? TryParseJson(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            return doc.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>A canned response for <see cref="MockAdapter"/>.</summary>
public sealed record MockResponse
{
    public ToolExitStatus ExitStatus { get; init; } = ToolExitStatus.Ok;

    public string Output { get; init; } = "";

    public string? Error { get; init; }

    public Usage? Usage { get; init; }

    public string? Model { get; init; } = "mock-model";

    /// <summary>The subscription usage the "runtime" reports after the run (tests of pausing at a usage limit).</summary>
    public PlanUsage? PlanUsage { get; init; }

    /// <summary>Simulated run time, e.g. to test parallel steps.</summary>
    public TimeSpan Delay { get; init; }

    /// <summary>Something the "agent" does while it runs, e.g. write a file in the request's working directory (tests).</summary>
    public Action<AgentRequest>? OnRun { get; init; }

    /// <summary>A successful run that returned <paramref name="json"/>.</summary>
    public static MockResponse Json(string json) => new() { Output = json };

    /// <summary>A successful run whose output isn't valid for the tool (e.g. prose instead of JSON).</summary>
    public static MockResponse Text(string text) => new() { Output = text };

    public static MockResponse Timeout() => new() { ExitStatus = ToolExitStatus.Timeout, Error = "mock timeout" };

    public static MockResponse Failure(string error) => new() { ExitStatus = ToolExitStatus.Error, Error = error };
}
