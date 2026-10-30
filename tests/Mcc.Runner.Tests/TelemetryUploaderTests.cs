using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Mcc.Core;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.Runner.Telemetry;

namespace Mcc.Runner.Tests;

/// <summary>A stand-in for the dashboard API that records what it receives.</summary>
internal sealed class FakeApi : HttpMessageHandler
{
    public List<(string Path, string? Token, JsonElement Body)> Requests { get; } = [];

    /// <summary>Fail with a network error, as if the API were down.</summary>
    public bool Down { get; set; }

    public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

    /// <summary>Event IDs the API says it already has.</summary>
    public HashSet<Guid> Known { get; } = [];

    /// <summary>Event IDs the API rejects.</summary>
    public HashSet<Guid> Reject { get; } = [];

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (Down)
        {
            throw new HttpRequestException("connection refused");
        }

        var body = request.Content is null ? default : JsonDocument.Parse(await request.Content.ReadAsStringAsync(cancellationToken)).RootElement.Clone();
        Requests.Add((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.Parameter, body));

        if (Status != HttpStatusCode.OK)
        {
            return new HttpResponseMessage(Status) { Content = new StringContent("""{"title":"nope"}""") };
        }

        if (request.Method == HttpMethod.Get)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"status":"healthy"}""") };
        }

        var events = body.EnumerateArray().ToList();
        var rejected = events
            .Select((e, i) => (Index: i, Id: e.GetProperty("event_id").GetGuid()))
            .Where(e => Reject.Contains(e.Id))
            .Select(e => new { index = e.Index, event_id = e.Id, error = "bad event" })
            .ToList();
        var duplicates = events.Count(e => Known.Contains(e.GetProperty("event_id").GetGuid()));
        foreach (var e in events)
        {
            Known.Add(e.GetProperty("event_id").GetGuid());
        }

        var response = new { accepted = events.Count - duplicates - rejected.Count, duplicates, rejected };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(response), Encoding.UTF8, "application/json") };
    }
}

public sealed class TelemetryUploaderTests : IDisposable
{
    private static readonly Uri ApiUrl = new("http://mcc.test/");
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "mcc-tests", "upload-" + Guid.NewGuid().ToString("N"));
    private readonly FakeApi _api = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private TelemetryUploader Uploader(Uri? url = null) => new(new HttpClient(_api), url ?? ApiUrl, "secret-token");

    private static RunCompleted Event(string? error = null) => new()
    {
        InstanceId = "i", RunId = Guid.CreateVersion7(), Mode = RunMode.Local, Status = RunStatus.Succeeded, DurationMs = 1, Error = error,
    };

    private async Task<List<TelemetryEvent>> WriteEventsAsync(int count)
    {
        var sink = new JsonlTelemetrySink(_dir);
        var events = Enumerable.Range(0, count).Select(_ => (TelemetryEvent)Event()).ToList();
        foreach (var e in events)
        {
            await sink.WriteAsync(e, Ct);
        }

        return events;
    }

    private List<Guid> SentIds() =>
        [.. _api.Requests.Where(r => r.Path == "/api/events").SelectMany(r => r.Body.EnumerateArray()).Select(e => e.GetProperty("event_id").GetGuid())];

    [Fact]
    public async Task Flush_sends_buffered_events_with_the_token()
    {
        var events = await WriteEventsAsync(3);

        var result = await Uploader().FlushAsync(_dir, Ct);

        Assert.True(result.Succeeded, result.Error);
        Assert.Equal(3, result.Accepted);
        Assert.Equal(events.Select(e => e.EventId), SentIds());
        Assert.All(_api.Requests, r => Assert.Equal("secret-token", r.Token));
    }

    [Fact]
    public async Task Flush_only_sends_what_is_new()
    {
        await WriteEventsAsync(3);
        await Uploader().FlushAsync(_dir, Ct);

        var second = await Uploader().FlushAsync(_dir, Ct);
        Assert.Equal(0, second.Sent);

        var more = await WriteEventsAsync(2);
        var third = await Uploader().FlushAsync(_dir, Ct);
        Assert.Equal(2, third.Sent);
        Assert.Equal(more.Select(e => e.EventId), SentIds()[^2..]);
        Assert.Equal(0, await Uploader().CountPendingAsync(_dir, Ct));
    }

    [Fact]
    public async Task Offline_uploads_resume_later_with_nothing_lost()
    {
        var events = await WriteEventsAsync(3);
        _api.Down = true;

        var failed = await Uploader().FlushAsync(_dir, Ct);

        Assert.False(failed.Succeeded);
        Assert.Contains("unreachable", failed.Error, StringComparison.Ordinal);
        Assert.Equal(3, await Uploader().CountPendingAsync(_dir, Ct));

        _api.Down = false;
        var retried = await Uploader().FlushAsync(_dir, Ct);

        Assert.True(retried.Succeeded);
        Assert.Equal(events.Select(e => e.EventId), SentIds());
    }

    [Fact]
    public async Task Large_buffers_go_in_batches_and_progress_is_kept_per_batch()
    {
        await WriteEventsAsync(TelemetryUploader.BatchSize + 5);

        var result = await Uploader().FlushAsync(_dir, Ct);

        Assert.Equal(TelemetryUploader.BatchSize + 5, result.Sent);
        Assert.Equal(2, _api.Requests.Count);
    }

    [Fact]
    public async Task A_line_still_being_written_is_left_for_next_time()
    {
        var events = await WriteEventsAsync(2);
        var partial = JsonSerializer.Serialize<TelemetryEvent>(Event(), MccJson.Options);
        await File.AppendAllTextAsync(Path.Combine(_dir, "events.jsonl"), partial[..20], Ct);

        var result = await Uploader().FlushAsync(_dir, Ct);

        Assert.Equal(2, result.Sent);
        Assert.Equal(0, result.Unreadable);
        Assert.Equal(events.Select(e => e.EventId), SentIds());
    }

    [Fact]
    public async Task Rejected_token_is_explained_and_nothing_is_marked_sent()
    {
        await WriteEventsAsync(1);
        _api.Status = HttpStatusCode.Unauthorized;

        var result = await Uploader().FlushAsync(_dir, Ct);

        Assert.Contains("MCC_API_TOKEN", result.Error, StringComparison.Ordinal);
        Assert.Equal(1, await Uploader().CountPendingAsync(_dir, Ct));
    }

    [Fact]
    public async Task Rejected_events_are_recorded_and_do_not_block_the_queue()
    {
        var events = await WriteEventsAsync(3);
        _api.Reject.Add(events[1].EventId);

        var result = await Uploader().FlushAsync(_dir, Ct);

        Assert.True(result.Succeeded);
        Assert.Single(result.Rejected);
        Assert.Equal(0, await Uploader().CountPendingAsync(_dir, Ct));
        Assert.Contains(events[1].EventId.ToString(), await File.ReadAllTextAsync(Path.Combine(_dir, TelemetryUploader.RejectedFileName), Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_different_api_gets_everything()
    {
        await WriteEventsAsync(2);
        await Uploader().FlushAsync(_dir, Ct);

        var other = await Uploader(new Uri("http://other.test/")).FlushAsync(_dir, Ct);

        Assert.Equal(2, other.Sent);
    }

    [Fact]
    public async Task Unreadable_lines_are_skipped_not_sent()
    {
        await WriteEventsAsync(1);
        await File.AppendAllTextAsync(Path.Combine(_dir, "events.jsonl"), "this is not json\n\n", Ct);

        var result = await Uploader().FlushAsync(_dir, Ct);

        Assert.Equal(1, result.Sent);
        Assert.Equal(1, result.Unreadable);
    }

    [Fact]
    public async Task Events_are_redacted_again_before_sending()
    {
        // A line written by something that didn't redact (an older version, another tool).
        var key = "ghp_" + new string('Z', 36);
        Directory.CreateDirectory(_dir);
        await File.WriteAllTextAsync(Path.Combine(_dir, "events.jsonl"), JsonSerializer.Serialize<TelemetryEvent>(Event($"failed with {key}"), MccJson.Options) + "\n", Ct);

        await Uploader().FlushAsync(_dir, Ct);

        var sent = _api.Requests.Single().Body.GetRawText();
        Assert.DoesNotContain(key, sent, StringComparison.Ordinal);
        Assert.Contains("[REDACTED:github-token]", sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Import_reads_files_folders_and_zip_artifacts()
    {
        var events = await WriteEventsAsync(2);
        var eventsFile = Path.Combine(_dir, "events.jsonl");
        var zip = Path.Combine(_dir, "artifact.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            archive.CreateEntryFromFile(eventsFile, "telemetry/events.jsonl");
        }

        var fromFile = await Uploader().ImportAsync([eventsFile], Ct);
        var fromZip = await Uploader().ImportAsync([zip], Ct);
        var fromFolder = await Uploader().ImportAsync([_dir], Ct); // finds both the file and the zip

        Assert.Equal(2, fromFile.Accepted);
        Assert.Equal(2, fromZip.Duplicates);
        Assert.Equal(4, fromFolder.Duplicates);
        Assert.Equal(events.Select(e => e.EventId), SentIds()[..2]);
    }

    [Fact]
    public async Task Import_of_a_missing_path_fails_clearly()
    {
        await Assert.ThrowsAsync<FileNotFoundException>(() => Uploader().ImportAsync([Path.Combine(_dir, "nope.jsonl")], Ct));
    }

    [Fact]
    public async Task Check_reports_reachability()
    {
        Assert.Null(await Uploader().CheckAsync(Ct));

        _api.Down = true;
        Assert.Contains("unreachable", await Uploader().CheckAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_buffer_is_nothing_to_do()
    {
        var result = await Uploader().FlushAsync(Path.Combine(_dir, "nothing-here"), Ct);

        Assert.Equal(0, result.Sent);
        Assert.True(result.Succeeded);
    }
}
