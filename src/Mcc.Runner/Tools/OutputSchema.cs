using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Json.Schema;

namespace Mcc.Runner.Tools;

/// <summary>Builds a tool's output JSON Schema so agent output can be checked against it.</summary>
public static class OutputSchema
{
    /// <summary>Parses <paramref name="text"/> as a JSON Schema. Returns false with a readable reason if it isn't one.</summary>
    public static bool TryBuild(string text, [NotNullWhen(true)] out JsonSchema? schema, [NotNullWhen(false)] out string? error)
    {
        schema = null;
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "must be a JSON object";
                return false;
            }

            // A fresh registry per schema: two tools may use the same $id without clashing.
            schema = JsonSchema.FromText(text, new BuildOptions { SchemaRegistry = new SchemaRegistry() });
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is JsonException or JsonSchemaException or RefResolutionException or ArgumentException)
        {
            error = $"is not a valid JSON Schema: {ex.Message}";
            return false;
        }
    }
}
