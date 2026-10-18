using System.Text.Json;

namespace Mcc.Core.Serialization;

public static class EnumText
{
    /// <summary>The value as it is written in YAML and JSON, e.g. <c>ApprovedOutput.PrReviewComment</c> → <c>pr_review_comment</c>.</summary>
    public static string ToSnakeCase(this Enum value) => JsonNamingPolicy.SnakeCaseLower.ConvertName(value.ToString());
}
