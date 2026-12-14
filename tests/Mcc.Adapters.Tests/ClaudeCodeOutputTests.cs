using Mcc.Adapters.ClaudeCode;
using Mcc.Core;

namespace Mcc.Adapters.Tests;

public class ClaudeCodeOutputTests
{
    // Real output captured from Claude Code 2.1.303 (`claude -p --output-format json --json-schema ...`), reviewing a
    // two-line synthetic file. Keeps the parser honest about the actual format, including fields we ignore.
    private static readonly string RealSuccess = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "claude-success.json"));

    [Fact]
    public void Reads_structured_output_from_a_real_run()
    {
        var result = ClaudeCodeOutput.Parse(RealSuccess, "", 0, 4000);

        Assert.Equal(ToolExitStatus.Ok, result.ExitStatus);
        Assert.NotNull(result.Output);
        var finding = result.Output.Value.GetProperty("findings")[0];
        Assert.Equal("calc.py", finding.GetProperty("file").GetString());
        Assert.Equal(2, finding.GetProperty("line_start").GetInt32());
        using (var raw = System.Text.Json.JsonDocument.Parse(result.RawOutput))
        {
            Assert.Equal(1, raw.RootElement.GetProperty("findings").GetArrayLength());
        }

        Assert.Equal(4000, result.DurationMs);
        Assert.Null(result.Error);
    }

    // Real stream captured from Claude Code 2.1.303 (`--output-format stream-json --verbose`), with machine details removed.
    private static readonly string RealStream = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "claude-stream-success.jsonl"));

    [Fact]
    public void Reads_the_result_plan_usage_and_version_from_a_real_stream()
    {
        var result = ClaudeCodeOutput.Parse(RealStream, "", 0, 1500);

        Assert.Equal(ToolExitStatus.Ok, result.ExitStatus);
        Assert.Equal("ok", result.RawOutput);
        Assert.Equal("2.1.303", result.RuntimeVersion);
        Assert.Equal("claude-haiku-5-5", result.Model);
        Assert.NotNull(result.Usage?.CostUsd);
        var plan = Assert.IsType<PlanUsage>(result.PlanUsage);
        Assert.Equal("allowed_warning", plan.Status);
        Assert.Equal(0.93, plan.FiveHour);
        Assert.Equal(0.25, plan.SevenDay);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797210000), plan.FiveHourResetsAt);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797753600), plan.SevenDayResetsAt);
        Assert.False(plan.LimitReached);
    }

    [Fact]
    public void A_run_the_plan_refused_says_the_usage_limit_was_reached_and_when_it_resets()
    {
        const string stream = """
            {"type":"system","subtype":"init","session_id":"s","claude_code_version":"2.1.303"}
            {"type":"rate_limit_event","rate_limit_info":{"status":"rejected","rateLimitType":"five_hour","unifiedWindows":{"five_hour":{"utilization":1.0,"resetsAt":1797210000},"seven_day":{"utilization":0.4,"resetsAt":1797753600}}}}
            {"type":"result","subtype":"success","is_error":true,"result":"You've hit your limit","session_id":"s","total_cost_usd":0}
            """;

        var result = ClaudeCodeOutput.Parse(stream, "", 1, 200);

        Assert.Equal(ToolExitStatus.Error, result.ExitStatus);
        Assert.True(result.PlanUsage!.LimitReached);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797210000), result.PlanUsage.ResetsAt);
        Assert.StartsWith("the Claude plan's usage limit was reached (it resets at 2026-", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_stream_without_a_result_is_a_failed_run()
    {
        var result = ClaudeCodeOutput.Parse("""{"type":"system","subtype":"init","session_id":"s"}""", "boom", 1, 10);

        Assert.Equal(ToolExitStatus.Error, result.ExitStatus);
        Assert.Contains("without a result", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void The_plain_json_format_still_reads()
    {
        var result = ClaudeCodeOutput.Parse(RealSuccess, "", 0, 10);

        Assert.Equal(ToolExitStatus.Ok, result.ExitStatus);
        Assert.Null(result.PlanUsage);
    }

    [Fact]
    public void Reads_the_session_id_so_a_later_tool_can_continue_it()
    {
        Assert.Equal("123c2ca4-f436-48bb-949b-ee11b7c89349", ClaudeCodeOutput.Parse(RealSuccess, "", 0, 0).SessionId);
    }

    [Fact]
    public void Lists_tools_the_agent_was_refused_once_each()
    {
        const string json = """
            {"type":"result","subtype":"success","is_error":false,"result":"I couldn't write the file.","session_id":"s",
             "permission_denials":[{"tool_name":"Write","tool_use_id":"a"},{"tool_name":"Bash","tool_use_id":"b"},{"tool_name":"Write","tool_use_id":"c"}]}
            """;

        var result = ClaudeCodeOutput.Parse(json, "", 0, 0);

        Assert.Equal(["Write", "Bash"], result.DeniedTools);
        Assert.Equal("I couldn't write the file.", result.RawOutput); // text answers come back as the final text
        Assert.Empty(ClaudeCodeOutput.Parse(RealSuccess, "", 0, 0).DeniedTools);
    }

    [Fact]
    public void Reads_usage_summed_over_every_model()
    {
        var result = ClaudeCodeOutput.Parse(RealSuccess, "", 0, 0);

        // From the fixture's modelUsage: haiku 1187 input; opus 4 + 5264 cache read + 5447 cache creation.
        Assert.Equal(1187 + 4 + 5264 + 5447, result.Usage!.InputTokens);
        Assert.Equal(17 + 234, result.Usage.OutputTokens);
        Assert.Equal(0.049452m, result.Usage.CostUsd);
    }

    [Fact]
    public void Primary_model_is_the_one_that_wrote_the_most()
    {
        Assert.Equal("claude-opus-5-5", ClaudeCodeOutput.Parse(RealSuccess, "", 0, 0).Model);
    }

    [Fact]
    public void Agent_errors_are_reported_with_their_subtype()
    {
        const string json = """
            { "type": "result", "subtype": "error_max_turns", "is_error": true, "num_turns": 5,
              "total_cost_usd": 0.0123, "modelUsage": { "m": { "inputTokens": 10, "outputTokens": 2 } } }
            """;

        var result = ClaudeCodeOutput.Parse(json, "", 1, 100);

        Assert.Equal(ToolExitStatus.Error, result.ExitStatus);
        Assert.Contains("error_max_turns", result.Error, StringComparison.Ordinal);
        Assert.Equal(0.0123m, result.Usage!.CostUsd); // cost still counts even when the run failed
        Assert.Null(result.Output);
    }

    [Fact]
    public void Is_error_with_success_subtype_is_still_an_error()
    {
        const string json = """{ "type": "result", "subtype": "success", "is_error": true, "result": "Not logged in" }""";

        var result = ClaudeCodeOutput.Parse(json, "", 1, 0);

        Assert.Equal(ToolExitStatus.Error, result.ExitStatus);
        Assert.Contains("Not logged in", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Non_json_output_is_an_error_that_includes_stderr()
    {
        var result = ClaudeCodeOutput.Parse("", "error: unknown option '--foo'", 1, 0);

        Assert.Equal(ToolExitStatus.Error, result.ExitStatus);
        Assert.Contains("unknown option", result.Error, StringComparison.Ordinal);
        Assert.Contains("code 1", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_structured_output_json_in_the_text_answer_is_used()
    {
        const string json = """
            { "type": "result", "subtype": "success", "is_error": false,
              "result": "Here you go:\n```json\n{ \"findings\": [] }\n```" }
            """;

        var result = ClaudeCodeOutput.Parse(json, "", 0, 0);

        Assert.Equal(ToolExitStatus.Ok, result.ExitStatus);
        Assert.Equal(0, result.Output!.Value.GetProperty("findings").GetArrayLength());
    }

    [Fact]
    public void Prose_answer_is_ok_but_has_no_parsed_output()
    {
        const string json = """{ "type": "result", "subtype": "success", "is_error": false, "result": "Looks fine to me." }""";

        var result = ClaudeCodeOutput.Parse(json, "", 0, 0);

        // The run itself succeeded; the runner will mark it invalid_output when it validates.
        Assert.Equal(ToolExitStatus.Ok, result.ExitStatus);
        Assert.Null(result.Output);
        Assert.Equal("Looks fine to me.", result.RawOutput);
    }

    [Fact]
    public void Cost_float_noise_is_rounded_off()
    {
        const string json = """{ "type": "result", "subtype": "success", "is_error": false, "result": "{}", "total_cost_usd": 0.15971990000000003 }""";

        Assert.Equal(0.159720m, ClaudeCodeOutput.Parse(json, "", 0, 0).Usage!.CostUsd);
    }

    [Fact]
    public void Missing_usage_fields_mean_no_usage()
    {
        const string json = """{ "type": "result", "subtype": "success", "is_error": false, "result": "{}" }""";

        Assert.Null(ClaudeCodeOutput.Parse(json, "", 0, 0).Usage);
    }

    [Fact]
    public void Long_errors_are_truncated()
    {
        var result = ClaudeCodeOutput.Parse("", new string('x', 10_000), 1, 0);

        Assert.True(result.Error!.Length < 2200);
    }
}
