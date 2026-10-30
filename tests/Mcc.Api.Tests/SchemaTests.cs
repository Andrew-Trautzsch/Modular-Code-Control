using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mcc.Api.Data;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Telemetry;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Tests;

public sealed class SchemaTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Health_reports_the_database_connected()
    {
        var response = await api.Factory.CreateClient().GetAsync("/health", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("connected", body.GetProperty("database").GetString());
    }

    [Fact]
    public async Task Root_reports_name_and_version()
    {
        var body = await api.Factory.CreateClient().GetFromJsonAsync<JsonElement>("/", Ct);

        Assert.Equal("MCC API", body.GetProperty("name").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("version").GetString()));
    }

    [Fact]
    public async Task Migrations_create_snake_case_tables()
    {
        await using var db = api.CreateDbContext();

        var tables = await db.Database
            .SqlQueryRaw<string>("SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public'")
            .ToListAsync(Ct);

        string[] expected = ["instances", "tools", "tool_versions", "runs", "tool_runs", "tool_skips", "findings", "outputs", "events"];
        Assert.All(expected, table => Assert.Contains(table, tables));
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(Ct));
    }

    [Fact]
    public async Task A_full_run_round_trips_with_enums_stored_as_snake_case_text()
    {
        var (runId, findingId) = await SeedRunAsync();

        await using var db = api.CreateDbContext();
        var run = await db.Runs
            .Include(r => r.Instance)
            .Include(r => r.ToolRuns).ThenInclude(t => t.ToolVersion)
            .Include(r => r.Findings)
            .Include(r => r.Outputs)
            .SingleAsync(r => r.Id == runId, Ct);

        Assert.Equal(RunStatus.Succeeded, run.Status);
        Assert.StartsWith("seed-", run.ToolRuns.Single().ToolVersion!.ToolId, StringComparison.Ordinal);
        Assert.Equal(["schema: bad"], run.ToolRuns.Single().ValidationErrors);
        Assert.Equal(Severity.High, run.Findings.Single().Severity);
        Assert.Equal([findingId], run.Outputs.Single().FindingIds);

        var stored = await db.Database
            .SqlQueryRaw<string>("SELECT status AS \"Value\" FROM runs WHERE id = {0}", runId)
            .SingleAsync(Ct);
        Assert.Equal("succeeded", stored);

        var outputType = await db.Database
            .SqlQueryRaw<string>("SELECT output_type AS \"Value\" FROM outputs WHERE run_id = {0}", runId)
            .SingleAsync(Ct);
        Assert.Equal("pr_review_comment", outputType);
    }

    [Fact]
    public async Task Tool_versions_are_unique_per_tool_and_content_hash()
    {
        await using var db = api.CreateDbContext();
        var toolId = "dup-" + Guid.NewGuid().ToString("N")[..8];
        var hash = new string('d', 64);
        db.Tools.Add(new ToolRecord { Id = toolId });
        db.ToolVersions.Add(new ToolVersionRecord { ToolId = toolId, Version = "1.0.0", ContentHash = hash });
        await db.SaveChangesAsync(Ct);

        await using var db2 = api.CreateDbContext();
        db2.ToolVersions.Add(new ToolVersionRecord { ToolId = toolId, Version = "1.0.0", ContentHash = hash });

        await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task Local_instances_with_the_same_name_are_the_same_instance()
    {
        var name = "local-" + Guid.NewGuid().ToString("N")[..8];
        await using (var db = api.CreateDbContext())
        {
            db.Instances.Add(new InstanceRecord { Name = name, Repo = null });
            await db.SaveChangesAsync(Ct);
        }

        await using var db2 = api.CreateDbContext();
        db2.Instances.Add(new InstanceRecord { Name = name, Repo = null });

        // NULLS NOT DISTINCT: a null repo still counts for uniqueness.
        await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync(Ct));
    }

    private async Task<(Guid RunId, Guid FindingId)> SeedRunAsync()
    {
        await using var db = api.CreateDbContext();
        // A tool id of its own: other test classes create tools in parallel.
        var toolId = "seed-" + Guid.NewGuid().ToString("N")[..8];
        var hash = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
        db.Tools.Add(new ToolRecord { Id = toolId, FirstSeenAt = DateTimeOffset.UtcNow });

        var version = new ToolVersionRecord { ToolId = toolId, Version = "1.0.0", ContentHash = hash, Manifest = "id: security-review" };
        var instance = new InstanceRecord { Name = "pr-review", Repo = "acme/" + Guid.NewGuid().ToString("N")[..8], FirstSeenAt = DateTimeOffset.UtcNow };
        var run = new RunRecord
        {
            Id = Guid.CreateVersion7(),
            Instance = instance,
            Mode = RunMode.Repo,
            Trigger = "pull_request.opened",
            Adapter = "claude-code",
            MccVersion = "1.0.0",
            StartedAt = DateTimeOffset.UtcNow,
            Status = RunStatus.Succeeded,
            CostUsd = 0.40m,
        };
        var toolRun = new ToolRunRecord
        {
            Id = Guid.CreateVersion7(),
            Run = run,
            ToolVersion = version,
            Stage = "review",
            ExitStatus = ToolExitStatus.Ok,
            ValidOutput = true,
            ValidationErrors = ["schema: bad"],
            FindingCount = 1,
        };
        var finding = new FindingRecord
        {
            Id = Guid.CreateVersion7(),
            RunId = run.Id,
            ToolRun = toolRun,
            ToolVersion = version,
            File = "src/a.cs",
            LineStart = 1,
            LineEnd = 2,
            Severity = Severity.High,
            Category = "security.injection",
            CategoryFamily = CategoryFamily.Security,
            Confidence = 0.9,
            Title = "t",
            Message = "m",
            Fingerprint = new string('f', 64),
            FingerprintVersion = 1,
            InDiff = true,
        };

        db.AddRange(version, instance, run, toolRun, finding);
        db.Outputs.Add(new OutputRecord { Id = Guid.CreateVersion7(), RunId = run.Id, OutputType = ApprovedOutput.PrReviewComment, Target = "123", FindingIds = [finding.Id] });
        await db.SaveChangesAsync(Ct);
        return (run.Id, finding.Id);
    }
}
