using System.Diagnostics.CodeAnalysis;
using Mcc.Core.Validation;

namespace Mcc.Core.Tools;

/// <summary>
/// Where tools come from. Today that's tool folders on disk; later it's the dashboard database. The runner,
/// CLI, and API only talk to this interface, so changing where tools are stored doesn't change them.
/// </summary>
public interface IToolSource
{
    /// <summary>Loads every tool, including broken ones (with their errors) so they can be listed and fixed.</summary>
    Task<IReadOnlyList<ToolLoadResult>> LoadAllAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads one tool and checks its version satisfies <paramref name="versionRange"/> (npm-style, e.g. <c>^1.2.0</c>).
    /// Returns errors if the tool is missing, invalid, or the wrong version.
    /// </summary>
    Task<ToolLoadResult> ResolveAsync(string toolId, string versionRange, CancellationToken cancellationToken = default);
}

/// <summary>The result of loading one tool.</summary>
/// <param name="ToolId">The requested or discovered id (for a folder, its name).</param>
/// <param name="Location">Where it was looked for, e.g. the tool directory.</param>
/// <param name="Package">The loaded tool, or null if it couldn't be loaded or is invalid.</param>
/// <param name="Errors">Problems found. Paths are prefixed with the file, e.g. <c>tool.yaml:output.kind</c>.</param>
public sealed record ToolLoadResult(string ToolId, string Location, ToolPackage? Package, IReadOnlyList<ValidationError> Errors)
{
    [MemberNotNullWhen(true, nameof(Package))]
    public bool IsValid => Package is not null && Errors.Count == 0;
}
