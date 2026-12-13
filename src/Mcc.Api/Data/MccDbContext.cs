using System.Text.Json;
using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Pipelines;
using Mcc.Core.Telemetry;
using Mcc.Core.Tools;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Mcc.Api.Data;

public sealed class MccDbContext(DbContextOptions<MccDbContext> options) : DbContext(options)
{
    public DbSet<InstanceRecord> Instances => Set<InstanceRecord>();

    public DbSet<InstanceVersionRecord> InstanceVersions => Set<InstanceVersionRecord>();

    public DbSet<ToolRecord> Tools => Set<ToolRecord>();

    public DbSet<ToolVersionRecord> ToolVersions => Set<ToolVersionRecord>();

    public DbSet<RunRecord> Runs => Set<RunRecord>();

    public DbSet<ToolRunRecord> ToolRuns => Set<ToolRunRecord>();

    public DbSet<ToolSkipRecord> ToolSkips => Set<ToolSkipRecord>();

    public DbSet<FindingRecord> Findings => Set<FindingRecord>();

    public DbSet<OutputRecord> Outputs => Set<OutputRecord>();

    public DbSet<EventRecord> Events => Set<EventRecord>();

    public DbSet<AppSettingRecord> Settings => Set<AppSettingRecord>();

    public DbSet<WatchRecord> Watches => Set<WatchRecord>();

    public DbSet<WatchedPullRequestRecord> WatchedPullRequests => Set<WatchedPullRequestRecord>();

    public DbSet<WatchEventRecord> WatchEvents => Set<WatchEventRecord>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Enums are stored as the same snake_case text used in telemetry JSON ("pr_review_comment", "succeeded"),
        // so the database is readable and matches the event payloads.
        Snake<RunMode>(configurationBuilder);
        Snake<RunStatus>(configurationBuilder);
        Snake<ToolExitStatus>(configurationBuilder);
        Snake<Verdict>(configurationBuilder);
        Snake<SkipReason>(configurationBuilder);
        Snake<Severity>(configurationBuilder);
        Snake<CategoryFamily>(configurationBuilder);
        Snake<ApprovedOutput>(configurationBuilder);
        Snake<ToolVersionStatus>(configurationBuilder);
        Snake<ToolVersionSource>(configurationBuilder);
        Snake<InstanceVersionSource>(configurationBuilder);
        Snake<Relation>(configurationBuilder);
        Snake<OutputFormat>(configurationBuilder);
        Snake<WorkspaceMode>(configurationBuilder);
        Snake<WatchEventOutcome>(configurationBuilder);
    }

    protected override void OnModelCreating(ModelBuilder model)
    {
        model.Entity<InstanceRecord>(e =>
        {
            // One instance per (name, repo); local-only instances have no repo, and two of those with the same
            // name are the same instance (NULLS NOT DISTINCT).
            e.HasIndex(i => new { i.Name, i.Repo }).IsUnique().AreNullsDistinct(false);
        });

        model.Entity<WatchRecord>(e =>
        {
            e.HasOne(w => w.Instance).WithMany().HasForeignKey(w => w.InstanceId);
            e.HasIndex(w => new { w.InstanceId, w.Repo }).IsUnique(); // a pipeline watches a repository once
        });

        model.Entity<WatchedPullRequestRecord>(e =>
        {
            e.HasKey(p => new { p.WatchId, p.Number });
            e.HasOne<WatchRecord>().WithMany(w => w.PullRequests).HasForeignKey(p => p.WatchId).OnDelete(DeleteBehavior.Cascade);
        });

        model.Entity<WatchEventRecord>(e =>
        {
            e.Property(v => v.Id).ValueGeneratedNever();
            e.HasOne<WatchRecord>().WithMany().HasForeignKey(v => v.WatchId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(v => new { v.WatchId, v.DetectedAt });
        });

        model.Entity<InstanceVersionRecord>(e =>
        {
            e.HasOne(v => v.Instance).WithMany(i => i.Versions).HasForeignKey(v => v.InstanceId);
            e.HasIndex(v => new { v.InstanceId, v.Number }).IsUnique();
            e.HasIndex(v => new { v.InstanceId, v.ContentHash });
            e.Property(v => v.ContentHash).HasMaxLength(64);
        });

        model.Entity<ToolRecord>(e => e.Property(t => t.Id).HasMaxLength(Identifiers.MaxSlugLength));

        model.Entity<ToolVersionRecord>(e =>
        {
            e.HasIndex(v => new { v.ToolId, v.ContentHash }).IsUnique();
            e.Property(v => v.FilesJson).HasColumnType("jsonb");
            e.HasOne<ToolVersionRecord>().WithMany().HasForeignKey(v => v.BaseVersionId).OnDelete(DeleteBehavior.SetNull);

            // At most one live version per tool, enforced by the database (so concurrent publishes can't both win).
            e.HasIndex(v => v.ToolId).IsUnique().HasFilter("status = 'live'").HasDatabaseName("ix_tool_versions_one_live_per_tool");
            e.HasOne(v => v.Tool).WithMany(t => t.Versions).HasForeignKey(v => v.ToolId);
            e.Property(v => v.ContentHash).HasMaxLength(64);
        });

        model.Entity<RunRecord>(e =>
        {
            e.Property(r => r.Id).ValueGeneratedNever();
            e.HasOne(r => r.Instance).WithMany(i => i.Runs).HasForeignKey(r => r.InstanceId);
            e.HasIndex(r => r.StartedAt);
            e.HasIndex(r => r.Repo);
            e.Property(r => r.ChangedFilesJson).HasColumnType("jsonb");
        });

        model.Entity<ToolRunRecord>(e =>
        {
            e.Property(t => t.Id).ValueGeneratedNever();
            e.HasOne(t => t.Run).WithMany(r => r.ToolRuns).HasForeignKey(t => t.RunId);
            e.HasOne(t => t.ToolVersion).WithMany().HasForeignKey(t => t.ToolVersionId);
            e.Property(t => t.ChangedFilesJson).HasColumnType("jsonb");
        });

        model.Entity<ToolSkipRecord>(e =>
        {
            e.Property(s => s.Id).ValueGeneratedNever();
            e.HasOne<RunRecord>().WithMany(r => r.Skips).HasForeignKey(s => s.RunId);
            e.HasOne(s => s.ToolVersion).WithMany().HasForeignKey(s => s.ToolVersionId);
        });

        model.Entity<FindingRecord>(e =>
        {
            e.Property(f => f.Id).ValueGeneratedNever();
            e.HasOne<RunRecord>().WithMany(r => r.Findings).HasForeignKey(f => f.RunId);
            e.HasOne(f => f.ToolRun).WithMany().HasForeignKey(f => f.ToolRunId);
            e.HasOne(f => f.ToolVersion).WithMany().HasForeignKey(f => f.ToolVersionId);
            e.HasIndex(f => f.Fingerprint);
            e.HasIndex(f => new { f.ToolVersionId, f.CreatedAt });
            e.Property(f => f.Fingerprint).HasMaxLength(64);
        });

        model.Entity<OutputRecord>(e =>
        {
            e.Property(o => o.Id).ValueGeneratedNever();
            e.HasOne<RunRecord>().WithMany(r => r.Outputs).HasForeignKey(o => o.RunId);
        });

        model.Entity<AppSettingRecord>(e =>
        {
            e.ToTable("app_settings");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Details).HasColumnType("jsonb");
        });

        model.Entity<EventRecord>(e =>
        {
            e.HasKey(ev => ev.EventId);
            e.Property(ev => ev.EventId).ValueGeneratedNever();
            e.Property(ev => ev.Payload).HasColumnType("jsonb");
            e.HasIndex(ev => ev.RunId);
            e.HasIndex(ev => ev.Type);
        });
    }

    private static void Snake<TEnum>(ModelConfigurationBuilder builder) where TEnum : struct, Enum =>
        builder.Properties<TEnum>().HaveConversion<SnakeCaseEnumConverter<TEnum>>().HaveMaxLength(40);
}

/// <summary>Stores an enum as its snake_case name, e.g. <c>RunStatus.Succeeded</c> as <c>succeeded</c>.</summary>
public sealed class SnakeCaseEnumConverter<TEnum>() : ValueConverter<TEnum, string>(
    value => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString()),
    text => Parse(text))
    where TEnum : struct, Enum
{
    private static readonly Dictionary<string, TEnum> ByName =
        Enum.GetValues<TEnum>().ToDictionary(v => JsonNamingPolicy.SnakeCaseLower.ConvertName(v.ToString()));

    private static TEnum Parse(string text) =>
        ByName.TryGetValue(text, out var value) ? value : throw new InvalidOperationException($"'{text}' is not a valid {typeof(TEnum).Name}");
}
