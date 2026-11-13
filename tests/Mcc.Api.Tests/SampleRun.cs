using System.Text.Json;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Serialization;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;

namespace Mcc.Api.Tests;

/// <summary>
/// The telemetry of one realistic run, built from the same event types the runner emits: two tools, one skipped
/// tool, two findings, a PR comment, and run.completed. Each instance uses fresh IDs and content hashes.
/// </summary>
internal sealed class SampleRun
{
    /// <param name="toolPrefix">Prefix for the tool ids, to create tools that don't exist yet.</param>
    /// <param name="instanceHash">The instance config hash the run reports.</param>
    public SampleRun(string? repo = null, string toolPrefix = "", string? instanceHash = null)
    {
        Repo = repo ?? "acme/" + Guid.NewGuid().ToString("N")[..8];
        var start = DateTimeOffset.UtcNow.AddMinutes(-5);

        Security = new ToolVersionRef(toolPrefix + "security-review", "1.0.0", Hash());
        Correctness = new ToolVersionRef(toolPrefix + "correctness-review", "1.0.0", Hash());
        Migration = new ToolVersionRef(toolPrefix + "migration-check", "1.0.0", Hash());

        RunStarted = Stamp(new RunStarted
        {
            InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo, Repo = Repo, CommitSha = "abc1234",
            Trigger = "pull_request.opened", Actor = "dev", Adapter = "claude-code", Model = "default", DiffBase = "main",
            ResolvedTools = [Security, Correctness, Migration], InstanceHash = instanceHash, PullRequest = 12,
        }, start);

        Snapshot = Stamp(new ToolSnapshot
        {
            InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo, Repo = Repo,
            Tool = Security, Manifest = $"id: {Security.ToolId}", Instructions = "---\nname: security-review\n---\nReview.", OutputSchema = "{}",
        }, start.AddSeconds(1));

        Skipped = Stamp(new ToolSkipped
        {
            InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo, Repo = Repo,
            Tool = Migration, Stage = "review", Reason = SkipReason.Condition, Detail = "no migrations changed",
        }, start.AddSeconds(2));

        SecurityCompleted = Stamp(new ToolCompleted
        {
            InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo, Repo = Repo,
            ToolRunId = SecurityRunId, Tool = Security, Stage = "review", DurationMs = 7000, ExitStatus = ToolExitStatus.Ok,
            Model = "claude-opus-5-5", ValidOutput = true, FindingCount = 2, Usage = new Usage(30000, 500, 0.16m),
        }, start.AddSeconds(10));

        CorrectnessCompleted = Stamp(new ToolCompleted
        {
            InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo, Repo = Repo,
            ToolRunId = Guid.CreateVersion7(), Tool = Correctness, Stage = "review", DurationMs = 23000,
            ExitStatus = ToolExitStatus.Ok, ValidOutput = false, ValidationErrors = ["findings[0].severity: is required"],
            Usage = new Usage(90000, 2400, 0.24m),
        }, start.AddSeconds(25));

        Findings =
        [
            Stamp(new FindingCreated { InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo, Repo = Repo, Finding = Finding(1, "SQL injection", Severity.Critical) }, start.AddSeconds(11)),
            Stamp(new FindingCreated { InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo, Repo = Repo, Finding = Finding(40, "Secret in config", Severity.High) }, start.AddSeconds(11)),
        ];

        Output = Stamp(new OutputExecuted
        {
            InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo, Repo = Repo,
            OutputType = ApprovedOutput.PrReviewComment, Target = "comment-987", FindingIds = [Findings[0].Finding.FindingId],
        }, start.AddSeconds(26));

        RunCompleted = Stamp(new RunCompleted
        {
            InstanceId = "pr-review", RunId = RunId, Mode = RunMode.Repo, Repo = Repo,
            Status = RunStatus.Partial, DurationMs = 27000, Usage = new Usage(120000, 2900, 0.40m),
        }, start.AddSeconds(27));
    }

    public Guid RunId { get; } = Guid.CreateVersion7();

    public Guid SecurityRunId { get; } = Guid.CreateVersion7();

    public string Repo { get; }

    public ToolVersionRef Security { get; }

    public ToolVersionRef Correctness { get; }

    public ToolVersionRef Migration { get; }

    public RunStarted RunStarted { get; }

    public ToolSnapshot Snapshot { get; }

    public ToolSkipped Skipped { get; }

    public ToolCompleted SecurityCompleted { get; }

    public ToolCompleted CorrectnessCompleted { get; }

    public IReadOnlyList<FindingCreated> Findings { get; }

    public OutputExecuted Output { get; }

    public RunCompleted RunCompleted { get; }

    /// <summary>Every event, in the order the runner emits them.</summary>
    public IReadOnlyList<TelemetryEvent> Events =>
        [RunStarted, Snapshot, Skipped, SecurityCompleted, .. Findings, CorrectnessCompleted, Output, RunCompleted];

    public static string Json(IEnumerable<TelemetryEvent> events) =>
        JsonSerializer.Serialize(events.ToArray(), MccJson.Options);

    private Finding Finding(int line, string title, Severity severity) => new()
    {
        FindingId = Guid.CreateVersion7(),
        RunId = RunId,
        ToolRunId = SecurityRunId,
        ToolId = Security.ToolId,
        ToolVersion = Security.Version,
        ToolContentHash = Security.ContentHash,
        CommitSha = "abc1234",
        File = "src/db.cs",
        LineStart = line,
        LineEnd = line + 1,
        Severity = severity,
        Category = "security.injection",
        CategoryFamily = CategoryFamily.Security,
        Confidence = 0.9,
        Title = title,
        Message = "Details.",
        Fingerprint = Hash(),
        FingerprintVersion = 1,
        InDiff = true,
    };

    // `with` on the base record keeps the runtime type (records clone virtually).
    private static T Stamp<T>(T evt, DateTimeOffset at) where T : TelemetryEvent => (T)((TelemetryEvent)evt with { Timestamp = at });

    private static string Hash() => Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
}
