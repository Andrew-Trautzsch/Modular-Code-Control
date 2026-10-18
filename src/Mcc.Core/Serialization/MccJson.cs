using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mcc.Core.Serialization;

/// <summary>
/// The one JSON format MCC uses for telemetry and agent output: snake_case property names and enum values
/// (<c>line_start</c>, <c>"pr_review_comment"</c>), nulls omitted.
/// </summary>
public static class MccJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            // Lets telemetry events be read back even if "type" isn't the first property.
            AllowOutOfOrderMetadataProperties = true,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
