using System.Text;

namespace Mcc.Core.Tools;

// The JSON shapes the dashboard API and `mcc` exchange when tools are published to and fetched from the database.
// Defined once here so both sides agree.

/// <summary>One file of a tool package in transit: text as UTF-8, anything else as base64.</summary>
public sealed record ToolFileDto(string Path, string Content, string Encoding = ToolFileDto.Utf8)
{
    public const string Utf8 = "utf-8";
    public const string Base64 = "base64";

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static ToolFileDto From(ToolFile file)
    {
        if (Array.IndexOf(file.Content, (byte)0) < 0)
        {
            try
            {
                return new ToolFileDto(file.RelativePath, StrictUtf8.GetString(file.Content));
            }
            catch (DecoderFallbackException)
            {
                // Not valid UTF-8: send as base64.
            }
        }

        return new ToolFileDto(file.RelativePath, Convert.ToBase64String(file.Content), Base64);
    }

    public ToolFile ToToolFile() => new(
        Path,
        Encoding == Base64 ? Convert.FromBase64String(Content) : StrictUtf8.GetBytes(Content));
}

/// <summary>Body of <c>POST /api/tools/publish</c>: every file of one tool package.</summary>
public sealed record PublishToolRequest(IReadOnlyList<ToolFileDto> Files)
{
    public static PublishToolRequest From(ToolPackage package) => new([.. package.Contents.Select(ToolFileDto.From)]);
}

/// <summary>What publishing did.</summary>
/// <param name="Created">False when this exact content was already the live version.</param>
/// <param name="PreviouslyLive">The version that was live before, now retired (null if none, or if unchanged).</param>
public sealed record PublishToolResponse(string ToolId, string Version, string ContentHash, string Status, bool Created, string? PreviouslyLive);

/// <summary>A complete tool package as stored in the database (<c>GET /api/tools/{id}/package</c>).</summary>
public sealed record ToolPackageResponse(string ToolId, string Version, string ContentHash, string Status, IReadOnlyList<ToolFileDto> Files)
{
    public IReadOnlyList<ToolFile> ToToolFiles() => [.. Files.Select(f => f.ToToolFile())];
}

/// <summary>Version statuses, as they appear in the API.</summary>
public static class ToolVersionStatusNames
{
    /// <summary>Seen in telemetry from a run, but never published to the database (e.g. run from local files).</summary>
    public const string Observed = "observed";

    public const string Candidate = "candidate";

    /// <summary>The version runs get when they ask for a version range. At most one per tool.</summary>
    public const string Live = "live";

    public const string Retired = "retired";
}
