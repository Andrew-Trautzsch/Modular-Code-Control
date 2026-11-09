using System.Text.Json;
using Mcc.Api.Data;
using Mcc.Core;
using Mcc.Core.Tools;
using Mcc.Core.Validation;
using Mcc.Runner.Tools;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Mcc.Api.Tools;

/// <summary>Why a tool change was refused, with every problem and the HTTP status that fits.</summary>
public sealed class PublishException(string message, IReadOnlyList<ValidationError> errors, int status = StatusCodes.Status400BadRequest)
    : Exception(message)
{
    public IReadOnlyList<ValidationError> Errors { get; } = errors;

    public int Status { get; } = status;

    public static PublishException Conflict(string message, params ValidationError[] errors) => new(message, errors, StatusCodes.Status409Conflict);

    public static PublishException NotFound(string message) => new(message, [], StatusCodes.Status404NotFound);
}

/// <summary>
/// Stores tool packages in the database and makes one version per tool live.
/// <list type="bullet">
/// <item>Packages are validated with <see cref="ToolPackageReader"/>, the same code <c>mcc</c> uses, and their content
/// hash is computed here, not taken from the client.</item>
/// <item>A published version never changes: publishing different content under a version number that is already
/// published is refused (bump the version). Publishing the same content again changes nothing.</item>
/// <item>A version that was only seen in telemetry becomes the published one, keeping its history of runs.</item>
/// <item>The previously live version is retired; it stays runnable when pinned to its exact version.</item>
/// </list>
/// </summary>
public sealed class ToolPublisher(MccDbContext db, TimeProvider time)
{
    public const int MaxFiles = 200;
    public const int MaxBytes = 2 * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>Validates a package without storing it. Throws <see cref="PublishException"/> with every problem.</summary>
    /// <param name="expectedId">The id the tool must have, or null for any.</param>
    public static ToolPackage Validate(IReadOnlyList<ToolFileDto>? files, string? expectedId = null)
    {
        if (files is not { Count: > 0 })
        {
            throw new PublishException("no files were sent", [new ValidationError("files", "must contain the tool's files")]);
        }

        if (files.Count > MaxFiles)
        {
            throw new PublishException("too many files", [new ValidationError("files", $"at most {MaxFiles} files per tool")]);
        }

        List<ToolFile> decoded;
        try
        {
            decoded = [.. files.Select(f => f.ToToolFile())];
        }
        catch (Exception ex) when (ex is FormatException or System.Text.DecoderFallbackException or ArgumentException)
        {
            throw new PublishException("a file couldn't be decoded", [new ValidationError("files", ex.Message)]);
        }

        if (decoded.Sum(f => (long)f.Content.Length) > MaxBytes)
        {
            throw new PublishException("package too large", [new ValidationError("files", $"at most {MaxBytes / 1024 / 1024} MB per tool")]);
        }

        var result = ToolPackageReader.Read(expectedId, "publish", decoded);
        return result.IsValid ? result.Package : throw new PublishException("the tool is invalid", result.Errors);
    }

    public async Task<PublishToolResponse> PublishAsync(PublishToolRequest request, ToolVersionSource source, CancellationToken ct)
    {
        var package = Validate(request.Files);
        var now = time.GetUtcNow();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await EnsureToolAsync(db, package.Id, now, ct);
        await EnsureVersionIsFreeAsync(db, package, ct);

        var version = await db.ToolVersions.SingleOrDefaultAsync(v => v.ToolId == package.Id && v.ContentHash == package.ContentHash, ct);
        if (version is { Status: ToolVersionStatus.Live } && version.FilesJson is not null)
        {
            return new PublishToolResponse(package.Id, package.Version, package.ContentHash, ToolVersionStatusNames.Live, false, null);
        }

        if (version is null)
        {
            version = new ToolVersionRecord { ToolId = package.Id, Version = package.Version, ContentHash = package.ContentHash, FirstSeenAt = now };
            db.ToolVersions.Add(version);
        }

        version.Source = source;
        version.PublishedAt = now;
        StoreContent(version, package);
        var previous = await MakeLiveAsync(db, version, now, ct);
        await CommitAsync(db, transaction, ct);

        return new PublishToolResponse(package.Id, package.Version, package.ContentHash, ToolVersionStatusNames.Live, true, previous);
    }

    /// <summary>Adds the tool's row if this is its first version.</summary>
    internal static Task EnsureToolAsync(MccDbContext db, string toolId, DateTimeOffset now, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO tools (id, first_seen_at) VALUES ({toolId}, {now}) ON CONFLICT (id) DO NOTHING", ct);

    /// <summary>A version number means one exact content, forever: refuses a package that reuses a published version's number.</summary>
    internal static async Task EnsureVersionIsFreeAsync(MccDbContext db, ToolPackage package, CancellationToken ct)
    {
        var clash = await db.ToolVersions.AnyAsync(v => v.ToolId == package.Id && v.Version == package.Version
            && v.ContentHash != package.ContentHash && v.Status != ToolVersionStatus.Observed, ct);
        if (clash)
        {
            throw PublishException.Conflict($"{package.Id} {package.Version} is already published with different content",
                new ValidationError("tool.yaml:version", $"{package.Version} is already published with different content; bump the version"));
        }
    }

    internal static void StoreContent(ToolVersionRecord version, ToolPackage package)
    {
        version.Manifest = package.ManifestText;
        version.Instructions = package.SkillText;
        version.OutputSchema = package.OutputSchemaText;
        version.FilesJson = JsonSerializer.Serialize(package.Contents.Select(ToolFileDto.From), Json);
    }

    /// <summary>
    /// Retires the tool's live version and makes <paramref name="version"/> live. Saves; the caller commits.
    /// </summary>
    /// <returns>The version number that was live before, if any.</returns>
    internal static async Task<string?> MakeLiveAsync(MccDbContext db, ToolVersionRecord version, DateTimeOffset now, CancellationToken ct)
    {
        var previous = await db.ToolVersions
            .Where(v => v.ToolId == version.ToolId && v.Status == ToolVersionStatus.Live && v.Id != version.Id)
            .ToListAsync(ct);
        foreach (var old in previous)
        {
            old.Status = ToolVersionStatus.Retired;
        }

        // Retire first, so the one-live-per-tool index never sees two live versions at once.
        await db.SaveChangesAsync(ct);

        version.Status = ToolVersionStatus.Live;
        version.PromotedAt = now;
        return previous.Count > 0 ? previous[0].Version : null;
    }

    /// <summary>Saves and commits, turning a lost race with another change to the same tool into a 409.</summary>
    internal static async Task CommitAsync(MccDbContext db, Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction transaction, CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw PublishException.Conflict("another change to this tool happened at the same time; try again");
        }
    }

    /// <summary>The files of a version stored with its content.</summary>
    internal static List<ToolFileDto> Files(ToolVersionRecord version) =>
        JsonSerializer.Deserialize<List<ToolFileDto>>(version.FilesJson ?? "[]", Json) ?? [];

    /// <summary>The package for a version stored with its files, ready to send to <c>mcc</c>.</summary>
    public static ToolPackageResponse ToResponse(ToolVersionRecord version) => new(
        version.ToolId,
        version.Version,
        version.ContentHash,
        JsonNamingPolicy.SnakeCaseLower.ConvertName(version.Status.ToString()),
        Files(version));
}
