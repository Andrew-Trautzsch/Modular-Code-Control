using System.Text.Json;
using Mcc.Core.Findings;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;

namespace Mcc.Core.Tests;

public class TelemetryTests
{
    private static readonly Guid RunId = Guid.CreateVersion7();
    private static readonly ToolVersionRef Tool = new("security-review", "1.2.0", new string('a', 64));

    [Fact]
    public void Events_round_trip_through_json_as_their_concrete_type()
    {
        TelemetryEvent[] events =
        [
            new RunStarted
            {
                InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Local,
                Trigger = "manual", Adapter = "claude-code", ResolvedTools = [Tool],
            },
            new ToolSkipped
            {
                InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Local,
                Tool = Tool, Stage = "review", Reason = SkipReason.Condition,
            },
            new ToolCompleted
            {
                InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Local,
                ToolRunId = Guid.CreateVersion7(), Tool = Tool, Stage = "review", DurationMs = 1234,
                ExitStatus = ToolExitStatus.Ok, ValidOutput = true, FindingCount = 1,
                Usage = new Usage(1000, 200, 0.0123m),
            },
            new FindingCreated { InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Local, Finding = SampleFinding() },
            new RunCompleted
            {
                InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Local,
                Status = RunStatus.Succeeded, DurationMs = 5000,
            },
        ];

        foreach (var evt in events)
        {
            var json = JsonSerializer.Serialize(evt, MccJson.Options);
            var back = JsonSerializer.Deserialize<TelemetryEvent>(json, MccJson.Options);

            Assert.NotNull(back);
            Assert.Equal(evt.GetType(), back.GetType());
            Assert.Equal(evt.EventId, back.EventId);
        }
    }

    [Fact]
    public void Json_uses_snake_case_and_dotted_type_names()
    {
        TelemetryEvent evt = new ToolSkipped
        {
            InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo,
            Tool = Tool, Stage = "review", Reason = SkipReason.Condition,
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(evt, MccJson.Options));
        var root = doc.RootElement;

        Assert.Equal("tool.skipped", root.GetProperty("type").GetString());
        Assert.Equal("repo", root.GetProperty("mode").GetString());
        Assert.Equal("condition", root.GetProperty("reason").GetString());
        Assert.Equal("security-review", root.GetProperty("tool").GetProperty("tool_id").GetString());
        Assert.True(root.TryGetProperty("mcc_version", out _));
        Assert.False(root.TryGetProperty("repo", out _)); // nulls are omitted
    }

    [Fact]
    public void Tool_runs_carry_their_place_in_the_pipeline_and_their_output()
    {
        var key = "AKIA" + "IOSFODNN7EXAMPLE";
        TelemetryEvent evt = new ToolCompleted
        {
            InstanceId = "dev-feature", RunId = RunId, Mode = RunMode.Local,
            ToolRunId = Guid.CreateVersion7(), Tool = Tool, Stage = "feature", Step = 2, Relation = Pipelines.Relation.Continue,
            SessionId = "0198f6e0-0000-7000-8000-000000000000", Abilities = [ToolAbility.Read, ToolAbility.Edit],
            OutputFormat = OutputFormat.Text, Output = $"Done. The key was {key}.", DeniedTools = ["Bash"],
            DurationMs = 1, ExitStatus = ToolExitStatus.Ok, ValidOutput = true,
        };

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(TelemetryRedactor.Redact(evt), MccJson.Options));
        var root = doc.RootElement;

        Assert.Equal(2, root.GetProperty("step").GetInt32());
        Assert.Equal("continue", root.GetProperty("relation").GetString());
        Assert.Equal("text", root.GetProperty("output_format").GetString());
        Assert.Equal(["read", "edit"], root.GetProperty("abilities").EnumerateArray().Select(a => a.GetString()));
        Assert.Equal("Done. The key was [REDACTED:aws-key].", root.GetProperty("output").GetString());
        Assert.Equal("Bash", root.GetProperty("denied_tools")[0].GetString());
    }

    [Fact]
    public void Format_v1_tool_events_still_read()
    {
        var json = $$"""
            { "type": "tool.completed", "instance_id": "x", "run_id": "{{RunId}}", "mode": "local",
              "tool_run_id": "{{Guid.CreateVersion7()}}", "tool": { "tool_id": "t", "version": "1.0.0", "content_hash": "h" },
              "stage": "review", "duration_ms": 1, "exit_status": "ok", "valid_output": true }
            """;

        var back = Assert.IsType<ToolCompleted>(JsonSerializer.Deserialize<TelemetryEvent>(json, MccJson.Options));

        Assert.Equal("review", back.Stage);
        Assert.Null(back.Step);
        Assert.Null(back.Output);
    }

    [Fact]
    public void Events_can_be_read_when_type_is_not_the_first_property()
    {
        var json = $$"""
            { "instance_id": "x", "run_id": "{{RunId}}", "mode": "local", "status": "failed",
              "duration_ms": 1, "type": "run.completed" }
            """;

        var evt = JsonSerializer.Deserialize<TelemetryEvent>(json, MccJson.Options);

        Assert.IsType<RunCompleted>(evt);
    }

    [Fact]
    public void Usage_sum_only_totals_fields_every_run_reports()
    {
        var total = Usage.Sum([new Usage(100, 10, 0.01m), new Usage(50, null, 0.02m)]);

        Assert.NotNull(total);
        Assert.Equal(150, total.InputTokens);
        Assert.Null(total.OutputTokens);   // one run didn't report it, so the total is unknown
        Assert.Equal(0.03m, total.CostUsd);
    }

    [Fact]
    public void Usage_sum_is_null_when_nothing_was_reported()
    {
        Assert.Null(Usage.Sum([null, null]));
        Assert.Null(Usage.Sum([]));
    }

    [Fact]
    public void Usage_sum_is_unknown_if_any_run_has_no_usage()
    {
        var total = Usage.Sum([new Usage(100, 10, 0.01m), null]);

        Assert.NotNull(total);
        Assert.Null(total.CostUsd);
    }

    private static Finding SampleFinding() => new()
    {
        FindingId = Guid.CreateVersion7(),
        RunId = RunId,
        ToolRunId = Guid.CreateVersion7(),
        ToolId = Tool.ToolId,
        ToolVersion = Tool.Version,
        ToolContentHash = Tool.ContentHash,
        File = "src/a.cs",
        LineStart = 1,
        LineEnd = 2,
        Severity = Severity.High,
        Category = "security.injection",
        CategoryFamily = CategoryFamily.Security,
        Confidence = 0.8,
        Title = "t",
        Message = "m",
        Fingerprint = Fingerprint.Compute("src/a.cs", CategoryFamily.Security, "x"),
        FingerprintVersion = Fingerprint.CurrentVersion,
        InDiff = true,
    };
}
