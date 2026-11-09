namespace Mcc.Core.Instances;

// The JSON shapes the dashboard API and `mcc` exchange for instance configs. Defined once here so both sides agree.

/// <summary>Body of <c>POST /api/instance-configs/publish</c>: an instance config file from a repository.</summary>
/// <param name="Repo">The repository the config belongs to (<c>owner/name</c>), or null for a local-only instance.</param>
/// <param name="Yaml">The config file's text.</param>
public sealed record PublishInstanceRequest(string? Repo, string Yaml);

/// <summary>An instance config version.</summary>
/// <param name="Version">1 for the first saved config, then 2, 3, ...</param>
/// <param name="Created">False when the content was already the latest version.</param>
public sealed record InstanceConfigVersion(Guid InstanceId, string Name, string? Repo, int Version, string ContentHash, bool Created);

/// <summary>An instance's latest config (<c>GET /api/instance-configs/{name}?repo=</c>).</summary>
public sealed record InstanceConfigResponse(Guid InstanceId, string Name, string? Repo, int Version, string ContentHash, string Yaml);
