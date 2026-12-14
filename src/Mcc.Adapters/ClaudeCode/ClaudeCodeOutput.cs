using System.Text.Json;
using System.Text.RegularExpressions;
using Mcc.Core;

namespace Mcc.Adapters.ClaudeCode;

/// <summary>
/// Reads what <c>claude -p --output-format stream-json --verbose</c> prints: one JSON event per line. The last
/// <c>result</c> event is the same object <c>--output-format json</c> prints (a single object is read too). The
/// <c>rate_limit_event</c> gives the plan's usage, and <c>system</c>/<c>init</c> the Claude Code version.
/// Relevant result fields: <c>subtype</c>
/// (<c>success</c> or an error such as <c>error_max_turns</c>), <c>is_error</c>, <c>result</c> (text answer),
/// <c>structured_output</c> (when <c>--json-schema</c> was used), <c>total_cost_usd</c>, <c>modelUsage</c>
/// (per-model tokens), <c>session_id</c>, and <c>permission_denials</c>. Unknown fields are ignored.
/// </summary>
public static partial class ClaudeCodeOutput
{
    private const int MaxErrorLength = 2000;

    public static AgentResult Parse(string stdout, string stderr, int exitCode, long durationMs)
    {
        var (result, planUsage, version, events) = ReadStream(stdout);
        // Events but no result: claude stopped early. No events at all: the plain json format (one object), or no output.
        var parsed = result is null && events > 0
            ? Failed(durationMs, $"claude exited with code {exitCode} without a result. {Describe("", stderr)}")
            : ParseResult(result ?? stdout, stderr, exitCode, durationMs);
        if (parsed.ExitStatus != ToolExitStatus.Ok && planUsage is { LimitReached: true })
        {
            var resets = planUsage.ResetsAt is { } at ? $" (it resets at {at:u})" : "";
            parsed = parsed with { Error = $"the Claude plan's usage limit was reached{resets}. {parsed.Error}" };
        }

        return parsed with { PlanUsage = planUsage, RuntimeVersion = version };
    }

    /// <summary>
    /// From a stream of events: the last <c>result</c> event's JSON, the last usage report, and the Claude Code version.
    /// A single JSON object (the plain json format) comes back as is.
    /// </summary>
    private static (string? Result, PlanUsage? Usage, string? Version, int Events) ReadStream(string stdout)
    {
        string? result = null;
        PlanUsage? usage = null;
        string? version = null;
        var events = 0;
        foreach (var line in stdout.Split('\n'))
        {
            var text = line.Trim();
            if (!text.StartsWith('{'))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(text);
                var root = doc.RootElement;
                if (GetString(root, "type") is not null)
                {
                    events++;
                }

                switch (GetString(root, "type"))
                {
                    case "result":
                        result = text;
                        break;
                    case "rate_limit_event" when root.TryGetProperty("rate_limit_info", out var info) && info.ValueKind == JsonValueKind.Object:
                        usage = ReadPlanUsage(info);
                        break;
                    case "system" when GetString(root, "claude_code_version") is { } v:
                        version = v;
                        break;
                }
            }
            catch (JsonException)
            {
                // Not an event (or the whole output is one multi-line object); ignore the line.
            }
        }

        return (result, usage, version, events);
    }

    private static PlanUsage ReadPlanUsage(JsonElement info)
    {
        double? fiveHour = null, sevenDay = null;
        DateTimeOffset? fiveResets = null, sevenResets = null;
        if (info.TryGetProperty("unifiedWindows", out var windows) && windows.ValueKind == JsonValueKind.Object)
        {
            (fiveHour, fiveResets) = Window(windows, "five_hour");
            (sevenDay, sevenResets) = Window(windows, "seven_day");
        }

        // Older shape: one window, named by rateLimitType.
        if (fiveHour is null && sevenDay is null && GetDouble(info, "utilization") is { } only)
        {
            var resets = GetEpoch(info, "resetsAt");
            if (GetString(info, "rateLimitType") == "seven_day")
            {
                (sevenDay, sevenResets) = (only, resets);
            }
            else
            {
                (fiveHour, fiveResets) = (only, resets);
            }
        }

        return new PlanUsage(GetString(info, "status"), fiveHour, fiveResets, sevenDay, sevenResets);

        static (double?, DateTimeOffset?) Window(JsonElement windows, string name) =>
            windows.TryGetProperty(name, out var w) && w.ValueKind == JsonValueKind.Object ? (GetDouble(w, "utilization"), GetEpoch(w, "resetsAt")) : (null, null);
    }

    private static double? GetDouble(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static DateTimeOffset? GetEpoch(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var s) ? DateTimeOffset.FromUnixTimeSeconds(s) : null;

    private static AgentResult ParseResult(string stdout, string stderr, int exitCode, long durationMs)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(stdout);
        }
        catch (JsonException)
        {
            return Failed(durationMs, $"claude exited with code {exitCode} without a result. {Describe(stdout, stderr)}");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Failed(durationMs, $"unexpected claude output: {Truncate(stdout)}");
            }

            var subtype = GetString(root, "subtype");
            var isError = root.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True;
            var resultText = GetString(root, "result") ?? "";
            var usage = ReadUsage(root);
            var model = ReadPrimaryModel(root);
            var sessionId = GetString(root, "session_id");
            var denied = ReadDeniedTools(root);

            if (isError || (subtype is not null && subtype != "success") || exitCode != 0)
            {
                var reason = subtype is not null && subtype != "success" ? subtype : "error";
                return Failed(durationMs, $"claude reported {reason}: {Truncate(resultText.Length > 0 ? resultText : stderr)}") with
                {
                    Usage = usage,
                    Model = model,
                    RawOutput = resultText,
                    SessionId = sessionId,
                    DeniedTools = denied,
                };
            }

            // Prefer the schema-validated output; fall back to JSON found in the text answer.
            JsonElement? output = null;
            var raw = resultText;
            if (root.TryGetProperty("structured_output", out var structured) && structured.ValueKind != JsonValueKind.Null)
            {
                output = structured.Clone();
                raw = structured.GetRawText();
            }
            else
            {
                output = TryExtractJson(resultText);
            }

            return new AgentResult
            {
                ExitStatus = ToolExitStatus.Ok,
                RawOutput = raw,
                Output = output,
                Usage = usage,
                Model = model,
                DurationMs = durationMs,
                SessionId = sessionId,
                DeniedTools = denied,
            };
        }
    }

    /// <summary>The tools Claude Code refused (<c>permission_denials[].tool_name</c>), each once, in order.</summary>
    private static List<string> ReadDeniedTools(JsonElement root)
    {
        if (!root.TryGetProperty("permission_denials", out var denials) || denials.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. denials.EnumerateArray()
            .Select(d => d.ValueKind == JsonValueKind.Object ? GetString(d, "tool_name") : null)
            .OfType<string>()
            .Distinct()];
    }

    /// <summary>
    /// Tokens are summed over every model Claude Code used (it may call a small model for housekeeping), counting
    /// cached input too, since it was still processed. Cost is Claude Code's own estimate.
    /// </summary>
    private static Usage? ReadUsage(JsonElement root)
    {
        // Claude Code prints cost as a JavaScript double (e.g. 0.15971990000000003); round off the float noise.
        decimal? cost = root.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number ? Math.Round(c.GetDecimal(), 6) : null;

        long? input = null;
        long? output = null;
        if (root.TryGetProperty("modelUsage", out var models) && models.ValueKind == JsonValueKind.Object)
        {
            foreach (var m in models.EnumerateObject())
            {
                input = (input ?? 0) + GetLong(m.Value, "inputTokens") + GetLong(m.Value, "cacheReadInputTokens") + GetLong(m.Value, "cacheCreationInputTokens");
                output = (output ?? 0) + GetLong(m.Value, "outputTokens");
            }
        }
        else if (root.TryGetProperty("usage", out var u) && u.ValueKind == JsonValueKind.Object)
        {
            input = GetLong(u, "input_tokens") + GetLong(u, "cache_read_input_tokens") + GetLong(u, "cache_creation_input_tokens");
            output = GetLong(u, "output_tokens");
        }

        return cost is null && input is null && output is null ? null : new Usage(input, output, cost);
    }

    /// <summary>The model that produced the most output, i.e. the one that did the review.</summary>
    private static string? ReadPrimaryModel(JsonElement root)
    {
        if (!root.TryGetProperty("modelUsage", out var models) || models.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return models.EnumerateObject()
            .OrderByDescending(m => GetLong(m.Value, "outputTokens"))
            .Select(m => m.Name)
            .FirstOrDefault();
    }

    /// <summary>Parses the text as JSON, or the first ```json fenced block in it.</summary>
    public static JsonElement? TryExtractJson(string text)
    {
        var candidates = new List<string> { text.Trim() };
        var fence = JsonFenceRegex().Match(text);
        if (fence.Success)
        {
            candidates.Add(fence.Groups["json"].Value);
        }

        foreach (var candidate in candidates)
        {
            try
            {
                using var doc = JsonDocument.Parse(candidate);
                return doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                // Try the next candidate.
            }
        }

        return null;
    }

    private static AgentResult Failed(long durationMs, string error) =>
        new() { ExitStatus = ToolExitStatus.Error, DurationMs = durationMs, Error = error };

    private static string Describe(string stdout, string stderr)
    {
        var detail = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        return string.IsNullOrWhiteSpace(detail) ? "No output." : Truncate(detail.Trim());
    }

    private static string Truncate(string text) => text.Length <= MaxErrorLength ? text : text[..MaxErrorLength] + "…";

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static long GetLong(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n : 0;

    [GeneratedRegex(@"```(?:json)?\s*\n(?<json>.*?)\n\s*```", RegexOptions.Singleline)]
    private static partial Regex JsonFenceRegex();
}
