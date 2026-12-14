using Mcc.Api.Data;
using Mcc.Core;
using Mcc.Core.Tools;
using Mcc.Core.Validation;
using Mcc.GitHub;
using Mcc.Runner.Tools;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Tools;

/// <summary>Body of <c>POST /api/tools/{toolId}/candidates</c>.</summary>
/// <param name="BaseVersionId">The version the edit started from, kept for diffs.</param>
public sealed record SaveCandidateRequest(IReadOnlyList<ToolFileDto> Files, Guid? BaseVersionId = null);

/// <summary>Result of <c>POST /api/tools/validate</c>: what the package would be, or every problem with it.</summary>
public sealed record ToolCheckResponse(bool Valid, string? ToolId, string? Version, string? ContentHash, IReadOnlyList<ValidationError> Errors);

/// <summary>A version after a change.</summary>
/// <param name="Changed">False when the request changed nothing (the content was already saved, the version already live, ...).</param>
public sealed record ToolVersionChange(Guid VersionId, string ToolId, string Version, string ContentHash, ToolVersionStatus Status, bool Changed);

/// <summary>Result of promoting a version.</summary>
/// <param name="PullRequest">The PR delivering the version to the tools repository. Null when not configured or not needed.</param>
/// <param name="Note">Why there's no pull request, when there isn't one.</param>
public sealed record PromoteResponse(ToolVersionChange Version, string? PreviouslyLive, PullRequestLink? PullRequest, string? Note);

/// <summary>
/// The dashboard's tool editing: edits are saved as candidate versions, a candidate (or a retired version, to roll
/// back) is promoted to live, and unwanted candidates are retired. Saved versions never change.
/// </summary>
public sealed class ToolEditor(MccDbContext db, TimeProvider time, IToolDelivery delivery)
{
    /// <summary>Validates a package without saving it, for inline validation in the editor.</summary>
    public static ToolCheckResponse Check(IReadOnlyList<ToolFileDto>? files, string? expectedId)
    {
        try
        {
            var package = ToolPublisher.Validate(files, expectedId);
            return new ToolCheckResponse(true, package.Id, package.Version, package.ContentHash, []);
        }
        catch (PublishException ex)
        {
            return new ToolCheckResponse(false, null, null, null, ex.Errors.Count > 0 ? ex.Errors : [new ValidationError("", ex.Message)]);
        }
    }

    public async Task<ToolVersionChange> SaveCandidateAsync(string toolId, SaveCandidateRequest request, CancellationToken ct, ToolVersionSource source = ToolVersionSource.Human)
    {
        if (!Identifiers.IsToolId(toolId))
        {
            throw new PublishException($"'{toolId}' is not a valid tool id", [new ValidationError("tool_id", "must be lowercase letters, digits, and hyphens")]);
        }

        var package = ToolPublisher.Validate(request.Files, toolId);
        if (request.BaseVersionId is { } baseId && !await db.ToolVersions.AnyAsync(v => v.Id == baseId && v.ToolId == toolId, ct))
        {
            throw new PublishException("the base version isn't a version of this tool", [new ValidationError("base_version_id", "not found")]);
        }

        var now = time.GetUtcNow();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await ToolPublisher.EnsureToolAsync(db, toolId, now, ct);
        await ToolPublisher.EnsureVersionIsFreeAsync(db, package, ct);

        var version = await db.ToolVersions.SingleOrDefaultAsync(v => v.ToolId == toolId && v.ContentHash == package.ContentHash, ct);
        if (version is not null && version.FilesJson is not null && version.Status != ToolVersionStatus.Observed)
        {
            // This exact content is already saved (as a candidate, live, or retired): nothing to do.
            return Change(version, changed: false);
        }

        if (version is null)
        {
            version = new ToolVersionRecord { ToolId = toolId, Version = package.Version, ContentHash = package.ContentHash, FirstSeenAt = now };
            db.ToolVersions.Add(version);
        }

        version.Status = ToolVersionStatus.Candidate;
        version.Source = source;
        version.PublishedAt = now;
        version.BaseVersionId = request.BaseVersionId;
        ToolPublisher.StoreContent(version, package);
        await ToolPublisher.CommitAsync(db, transaction, ct);

        return Change(version, changed: true);
    }

    /// <summary>
    /// Makes a saved version live. With delivery configured, the pull request is opened first: if GitHub refuses,
    /// nothing changes, so the database and the repository don't drift apart.
    /// </summary>
    public async Task<PromoteResponse> PromoteAsync(string toolId, Guid versionId, CancellationToken ct)
    {
        var version = await FindAsync(toolId, versionId, ct);
        if (version.FilesJson is null || version.Status == ToolVersionStatus.Observed)
        {
            throw PublishException.Conflict($"{toolId} {version.Version} was only seen in telemetry; save it as a candidate before promoting it");
        }

        if (version.Status == ToolVersionStatus.Live)
        {
            var url = version.PullRequestUrl;
            return new PromoteResponse(Change(version, changed: false), null, null, url is null ? "already live" : $"already live; delivered by {url}");
        }

        // Check the stored package before sending it anywhere.
        var package = ToolPublisher.Validate(ToolPublisher.Files(version), toolId);
        if (package.ContentHash != version.ContentHash)
        {
            throw PublishException.Conflict($"{toolId} {version.Version}'s stored files don't match its content hash; save it again");
        }

        var live = await db.ToolVersions.AsNoTracking().Where(v => v.ToolId == toolId && v.Status == ToolVersionStatus.Live)
            .Select(v => v.Version).FirstOrDefaultAsync(ct);

        PullRequestLink? pullRequest = null;
        string? note;
        if (delivery.NotConfiguredReason is { } reason)
        {
            note = $"no pull request: {reason}. CI keeps using the tools folder until it's updated.";
        }
        else
        {
            try
            {
                pullRequest = await delivery.DeliverAsync(package, live, ct);
            }
            catch (Exception ex) when (ex is GitHubApiException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                throw new PublishException($"couldn't open the pull request, so {toolId} wasn't promoted: {ex.Message}", [],
                    StatusCodes.Status502BadGateway);
            }

            note = pullRequest is null ? "no pull request needed: the tools repository already has this version" : null;
        }

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var previous = await ToolPublisher.MakeLiveAsync(db, version, time.GetUtcNow(), ct);
        version.PullRequestUrl = pullRequest?.Url ?? version.PullRequestUrl;
        await ToolPublisher.CommitAsync(db, transaction, ct);

        return new PromoteResponse(Change(version, changed: true), previous, pullRequest, note);
    }

    /// <summary>Retires a candidate. The live version can't be retired directly: promote another version instead.</summary>
    public async Task<ToolVersionChange> RetireAsync(string toolId, Guid versionId, CancellationToken ct)
    {
        var version = await FindAsync(toolId, versionId, ct);
        switch (version.Status)
        {
            case ToolVersionStatus.Retired:
                return Change(version, changed: false);
            case ToolVersionStatus.Live:
                throw PublishException.Conflict($"{toolId} {version.Version} is live; promote another version instead of retiring it");
            case ToolVersionStatus.Observed:
                throw PublishException.Conflict($"{toolId} {version.Version} was only seen in telemetry; there's nothing to retire");
        }

        version.Status = ToolVersionStatus.Retired;
        await db.SaveChangesAsync(ct);
        return Change(version, changed: true);
    }

    private async Task<ToolVersionRecord> FindAsync(string toolId, Guid versionId, CancellationToken ct) =>
        await db.ToolVersions.SingleOrDefaultAsync(v => v.Id == versionId && v.ToolId == toolId, ct)
        ?? throw PublishException.NotFound($"{toolId} has no version {versionId}");

    private static ToolVersionChange Change(ToolVersionRecord v, bool changed) =>
        new(v.Id, v.ToolId, v.Version, v.ContentHash, v.Status, changed);
}
