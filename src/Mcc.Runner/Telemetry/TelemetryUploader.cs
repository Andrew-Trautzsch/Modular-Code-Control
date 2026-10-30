using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;

namespace Mcc.Runner.Telemetry;

/// <param name="Sent">Events sent to the API.</param>
/// <param name="Accepted">Events the API stored.</param>
/// <param name="Duplicates">Events the API already had (resending is safe).</param>
/// <param name="Rejected">Events the API refused, with its reason.</param>
/// <param name="Unreadable">Lines that weren't valid telemetry events and were not sent.</param>
/// <param name="Error">Why uploading stopped early (API unreachable, bad token), if it did.</param>
public sealed record UploadResult(int Sent, int Accepted, int Duplicates, IReadOnlyList<string> Rejected, int Unreadable, string? Error)
{
    public bool Succeeded => Error is null;

    public static UploadResult Empty { get; } = new(0, 0, 0, [], 0, null);
}

/// <summary>
/// Sends telemetry to the dashboard API (<c>POST /api/events</c>).
/// <list type="bullet">
/// <item><see cref="FlushAsync"/> uploads what's new in a local telemetry directory. The local <c>events.jsonl</c> is
/// the buffer: progress is saved after each batch in <c>upload-state.json</c>, so an interrupted or offline upload
/// resumes where it stopped. Pointing at a different API starts over (the API ignores duplicates).</item>
/// <item><see cref="ImportAsync"/> uploads telemetry files, folders, or downloaded CI artifacts (<c>.zip</c>).</item>
/// </list>
/// Every event is redacted again before sending, so files written by older or other tools can't leak secrets.
/// </summary>
public sealed class TelemetryUploader(HttpClient http, Uri apiUrl, string token)
{
    public const int BatchSize = 1000;
    public const string StateFileName = "upload-state.json";
    public const string RejectedFileName = "upload-rejected.jsonl";

    private readonly Uri _eventsUrl = new(EnsureTrailingSlash(apiUrl), "api/events");

    public Uri ApiUrl { get; } = apiUrl;

    /// <summary>Uploads events added to <c>&lt;directory&gt;/events.jsonl</c> since the last successful upload.</summary>
    public async Task<UploadResult> FlushAsync(string directory, CancellationToken cancellationToken = default)
    {
        var eventsPath = Path.Combine(directory, "events.jsonl");
        if (!File.Exists(eventsPath))
        {
            return UploadResult.Empty;
        }

        var statePath = Path.Combine(directory, StateFileName);
        var offset = await ReadOffsetAsync(statePath, cancellationToken);
        var lines = await ReadCompleteLinesAsync(eventsPath, offset, cancellationToken);

        var total = UploadResult.Empty;
        foreach (var batch in lines.Chunk(BatchSize))
        {
            var result = await SendAsync([.. batch.Select(l => l.Text)], cancellationToken);
            total = Combine(total, result);
            if (!result.Succeeded)
            {
                return total;
            }

            await RecordRejectedAsync(directory, result.Rejected, cancellationToken);
            offset += batch.Sum(l => l.Bytes);
            await WriteOffsetAsync(statePath, offset, cancellationToken);
        }

        return total;
    }

    /// <summary>How many complete events in the directory haven't been uploaded to this API yet.</summary>
    public async Task<int> CountPendingAsync(string directory, CancellationToken cancellationToken = default)
    {
        var eventsPath = Path.Combine(directory, "events.jsonl");
        if (!File.Exists(eventsPath))
        {
            return 0;
        }

        var offset = await ReadOffsetAsync(Path.Combine(directory, StateFileName), cancellationToken);
        return (await ReadCompleteLinesAsync(eventsPath, offset, cancellationToken)).Count(l => l.Text.Trim().Length > 0);
    }

    /// <summary>
    /// Uploads every event in the given paths: <c>.jsonl</c> files, folders (searched for <c>.jsonl</c> files), and
    /// <c>.zip</c> archives such as GitHub Actions artifacts.
    /// </summary>
    public async Task<UploadResult> ImportAsync(IEnumerable<string> paths, CancellationToken cancellationToken = default)
    {
        var total = UploadResult.Empty;
        foreach (var path in paths)
        {
            foreach (var lines in ReadImportSource(path))
            {
                foreach (var batch in lines.Chunk(BatchSize))
                {
                    var result = await SendAsync(batch, cancellationToken);
                    total = Combine(total, result);
                    if (!result.Succeeded)
                    {
                        return total;
                    }
                }
            }
        }

        return total;
    }

    /// <summary>Checks the API is reachable (<c>GET /health</c>). Returns null if it is, otherwise why not.</summary>
    public async Task<string?> CheckAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await http.GetAsync(new Uri(EnsureTrailingSlash(ApiUrl), "health"), cancellationToken);
            return response.IsSuccessStatusCode ? null : $"API at {ApiUrl} answered {(int)response.StatusCode}";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return $"API at {ApiUrl} is unreachable ({ex.Message})";
        }
    }

    private async Task<UploadResult> SendAsync(IReadOnlyList<string> lines, CancellationToken cancellationToken)
    {
        var events = new List<string>();
        var unreadable = 0;
        foreach (var line in lines.Where(l => l.Trim().Length > 0))
        {
            try
            {
                var evt = JsonSerializer.Deserialize<TelemetryEvent>(line, MccJson.Options);
                if (evt is null)
                {
                    unreadable++;
                    continue;
                }

                events.Add(JsonSerializer.Serialize(TelemetryRedactor.Redact(evt), MccJson.Options));
            }
            catch (JsonException)
            {
                // Not sent: an unreadable line could hold anything, including unredacted text.
                unreadable++;
            }
        }

        if (events.Count == 0)
        {
            return new UploadResult(0, 0, 0, [], unreadable, null);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, _eventsUrl)
        {
            Content = new StringContent("[" + string.Join(',', events) + "]", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return new UploadResult(0, 0, 0, [], unreadable, $"API at {ApiUrl} is unreachable ({ex.Message})");
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                return new UploadResult(0, 0, 0, [], unreadable, $"API at {ApiUrl} rejected the token (check MCC_API_TOKEN)");
            }

            if (!response.IsSuccessStatusCode)
            {
                var detail = body.Length > 300 ? body[..300] + "…" : body;
                return new UploadResult(0, 0, 0, [], unreadable, $"API at {ApiUrl} answered {(int)response.StatusCode}: {detail}");
            }

            var result = JsonSerializer.Deserialize<IngestResponse>(body, MccJson.Options)
                ?? throw new InvalidOperationException("the API returned an empty response");
            return new UploadResult(
                events.Count, result.Accepted, result.Duplicates,
                [.. result.Rejected.Select(r => $"{r.EventId?.ToString() ?? $"event {r.Index}"}: {r.Error}")],
                unreadable, null);
        }
    }

    private static IEnumerable<IReadOnlyList<string>> ReadImportSource(string path)
    {
        if (Directory.Exists(path))
        {
            foreach (var file in Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                if (file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var lines in ReadImportSource(file))
                    {
                        yield return lines;
                    }
                }
            }
        }
        else if (path.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            using var archive = ZipFile.OpenRead(path);
            foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)).OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                yield return SplitLines(reader.ReadToEnd());
            }
        }
        else if (File.Exists(path))
        {
            yield return SplitLines(File.ReadAllText(path, Encoding.UTF8));
        }
        else
        {
            throw new FileNotFoundException($"'{path}' does not exist", path);
        }
    }

    private static List<string> SplitLines(string text) =>
        [.. text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Trim().Length > 0)];

    /// <summary>Lines after <paramref name="offset"/> that end with a newline (a line still being written is left for next time).</summary>
    private static async Task<List<(string Text, long Bytes)>> ReadCompleteLinesAsync(string path, long offset, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (offset > stream.Length)
        {
            offset = 0; // the file was replaced or truncated; start over (duplicates are ignored by the API)
        }

        stream.Seek(offset, SeekOrigin.Begin);
        var buffer = new byte[stream.Length - offset];
        await stream.ReadExactlyAsync(buffer, ct);

        var lines = new List<(string, long)>();
        var start = 0;
        for (var i = 0; i < buffer.Length; i++)
        {
            if (buffer[i] != (byte)'\n')
            {
                continue;
            }

            var text = Encoding.UTF8.GetString(buffer, start, i - start).TrimEnd('\r');
            lines.Add((text, i - start + 1));
            start = i + 1;
        }

        // Blank lines are kept so their bytes count toward the offset; they aren't sent.
        return lines;
    }

    private async Task<long> ReadOffsetAsync(string statePath, CancellationToken ct)
    {
        if (!File.Exists(statePath))
        {
            return 0;
        }

        try
        {
            var state = JsonSerializer.Deserialize<UploadState>(await File.ReadAllTextAsync(statePath, ct), MccJson.Options);
            return state is not null && state.ApiUrl == ApiUrl.ToString() ? state.Offset : 0;
        }
        catch (JsonException)
        {
            return 0;
        }
    }

    private Task WriteOffsetAsync(string statePath, long offset, CancellationToken ct) =>
        File.WriteAllTextAsync(statePath, JsonSerializer.Serialize(new UploadState(ApiUrl.ToString(), offset), MccJson.Options), ct);

    private static async Task RecordRejectedAsync(string directory, IReadOnlyList<string> rejected, CancellationToken ct)
    {
        if (rejected.Count > 0)
        {
            var lines = rejected.Select(r => JsonSerializer.Serialize(new { At = DateTimeOffset.UtcNow, Rejected = r }, MccJson.Options));
            await File.AppendAllLinesAsync(Path.Combine(directory, RejectedFileName), lines, ct);
        }
    }

    private static UploadResult Combine(UploadResult a, UploadResult b) =>
        new(a.Sent + b.Sent, a.Accepted + b.Accepted, a.Duplicates + b.Duplicates, [.. a.Rejected, .. b.Rejected], a.Unreadable + b.Unreadable, b.Error ?? a.Error);

    private static Uri EnsureTrailingSlash(Uri uri) => uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/");

    private sealed record UploadState(string ApiUrl, long Offset);

    private sealed record IngestResponse(int Accepted, int Duplicates, IReadOnlyList<RejectedEntry> Rejected);

    private sealed record RejectedEntry(int Index, Guid? EventId, string Error);
}
