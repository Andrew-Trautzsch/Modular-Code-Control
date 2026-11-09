using Mcc.Core;
using Mcc.Core.Tools;
using Mcc.Core.Validation;

namespace Mcc.Runner.Tools;

/// <summary>
/// Loads tools from the dashboard API's database. Each package is validated again on arrival with
/// <see cref="ToolPackageReader"/>, and its content hash must match what the API says it stored, so a run can never
/// be attributed to the wrong content.
/// </summary>
public sealed class ApiToolSource(MccApiClient client) : IToolSource
{
    public Uri ApiUrl => client.ApiUrl;

    public async Task<IReadOnlyList<ToolLoadResult>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        var list = await client.ListLiveAsync(cancellationToken);
        return list.Succeeded
            ? [.. list.Value!.Select(p => FromResponse(p.ToolId, p))]
            : [ToolPackageReader.Fail("(all)", client.ApiUrl.ToString(), "", list.Failure!.Message)];
    }

    public async Task<ToolLoadResult> ResolveAsync(string toolId, string versionRange, CancellationToken cancellationToken = default) =>
        (await TryResolveAsync(toolId, versionRange, cancellationToken)).Result;

    /// <summary>Like <see cref="ResolveAsync"/>, but also says why it failed, so a caller can fall back to files.</summary>
    public async Task<(ToolLoadResult Result, ApiFailureKind? Failure)> TryResolveAsync(string toolId, string versionRange, CancellationToken cancellationToken = default)
    {
        if (!Identifiers.IsToolId(toolId))
        {
            return (ToolPackageReader.Fail(toolId, client.ApiUrl.ToString(), "", $"'{toolId}' is not a valid tool id"), ApiFailureKind.Rejected);
        }

        var response = await client.GetPackageAsync(toolId, versionRange, cancellationToken);
        if (!response.Succeeded)
        {
            var failure = response.Failure!;
            return (ToolPackageReader.Fail(toolId, client.ApiUrl.ToString(), "", failure.Message), failure.Kind);
        }

        var result = FromResponse(toolId, response.Value!);
        return (result, result.IsValid ? null : ApiFailureKind.Rejected);
    }

    private ToolLoadResult FromResponse(string toolId, ToolPackageResponse response)
    {
        var location = $"{client.ApiUrl}api/tools/{toolId}@{response.Version}";
        var result = ToolPackageReader.Read(toolId, location, response.ToToolFiles());
        if (result.IsValid && result.Package.ContentHash != response.ContentHash)
        {
            return new ToolLoadResult(toolId, location, null,
                [new ValidationError("", $"content hash mismatch: the API says {response.ContentHash[..12]}, the files hash to {result.Package.ContentHash[..12]}")]);
        }

        return result;
    }
}

/// <summary>
/// Uses the API's tools when it can and tool folders otherwise: when the API is unreachable, or doesn't have a tool
/// yet. Once the API is found to be unreachable it isn't asked again for the rest of the run. An invalid package from
/// the API is an error, not a reason to fall back, so a broken published tool is never silently replaced.
/// </summary>
public sealed class FallbackToolSource(ApiToolSource api, IToolSource? files) : IToolSource
{
    private readonly List<(string ToolId, string Reason)> _fellBack = [];
    private bool _apiDown;

    /// <summary>Tools that were loaded from files instead of the API, and why.</summary>
    public IReadOnlyList<(string ToolId, string Reason)> FellBack => _fellBack;

    public async Task<IReadOnlyList<ToolLoadResult>> LoadAllAsync(CancellationToken cancellationToken = default)
    {
        var fromApi = _apiDown ? [] : await api.LoadAllAsync(cancellationToken);
        if (fromApi.Count == 1 && !fromApi[0].IsValid && fromApi[0].ToolId == "(all)")
        {
            _apiDown = true;
            _fellBack.Add(("(all)", fromApi[0].Errors[0].Message));
            fromApi = [];
        }

        var fromFiles = files is null ? [] : await files.LoadAllAsync(cancellationToken);
        var apiIds = fromApi.Select(r => r.ToolId).ToHashSet(StringComparer.Ordinal);
        return [.. fromApi, .. fromFiles.Where(r => !apiIds.Contains(r.ToolId))];
    }

    public async Task<ToolLoadResult> ResolveAsync(string toolId, string versionRange, CancellationToken cancellationToken = default)
    {
        if (files is null)
        {
            return await api.ResolveAsync(toolId, versionRange, cancellationToken);
        }

        if (!_apiDown)
        {
            var (result, failure) = await api.TryResolveAsync(toolId, versionRange, cancellationToken);
            if (failure is null or ApiFailureKind.Rejected)
            {
                return result;
            }

            _apiDown |= failure == ApiFailureKind.Unreachable;
            _fellBack.Add((toolId, result.Errors.FirstOrDefault()?.Message ?? failure.ToString()!));
        }
        else
        {
            _fellBack.Add((toolId, "the API was unreachable earlier in this run"));
        }

        return await files.ResolveAsync(toolId, versionRange, cancellationToken);
    }
}
