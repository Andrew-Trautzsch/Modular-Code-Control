using Mcc.Core.Validation;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Mcc.Core.Serialization;

/// <summary>
/// Reads MCC's YAML files (tool manifests, instance configs). Keys and enum values are snake_case.
/// Unknown keys are errors, so a typo like <c>max_turn</c> is reported instead of silently ignored.
/// </summary>
public static class MccYaml
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(UnderscoredNamingConvention.Instance)
        .WithEnumNamingConvention(UnderscoredNamingConvention.Instance)
        .WithNodeDeserializer(new ReadOnlyListDeserializer())
        .Build();

    /// <summary>Deserializes <paramref name="yaml"/>. Syntax and type errors come back as errors, not exceptions.</summary>
    public static ParseResult<T> Deserialize<T>(string yaml) where T : class
    {
        try
        {
            var value = Deserializer.Deserialize<T?>(yaml);
            return value is null ? ParseResult<T>.Failure("document is empty") : ParseResult<T>.Success(value);
        }
        catch (YamlException ex)
        {
            // YamlDotNet wraps the useful message (e.g. "Property 'x' not found") in an inner exception.
            var message = ex.InnerException?.Message ?? ex.Message;
            return ParseResult<T>.Invalid(null, [new ValidationError($"line {ex.Start.Line}, column {ex.Start.Column}", message)]);
        }
    }

    /// <summary>
    /// The keys of the document's top-level mapping, in order. Empty when the document isn't a mapping or can't be
    /// read (the deserializer reports those problems). Lets a parser recognize an old format before reporting
    /// "unknown key".
    /// </summary>
    public static IReadOnlyList<string> TopLevelKeys(string yaml)
    {
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(yaml));
            return stream.Documents.Count > 0 && stream.Documents[0].RootNode is YamlMappingNode root
                ? [.. root.Children.Keys.OfType<YamlScalarNode>().Select(k => k.Value ?? "")]
                : [];
        }
        catch (YamlException)
        {
            return [];
        }
    }

    /// <summary>
    /// The models expose lists as <see cref="IReadOnlyList{T}"/>, which YamlDotNet can't create on its own.
    /// This reads them as <see cref="List{T}"/> instead.
    /// </summary>
    private sealed class ReadOnlyListDeserializer : INodeDeserializer
    {
        public bool Deserialize(IParser reader, Type expectedType, Func<IParser, Type, object?> nestedObjectDeserializer,
            out object? value, ObjectDeserializer rootDeserializer)
        {
            if (expectedType.IsGenericType && expectedType.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                value = nestedObjectDeserializer(reader, typeof(List<>).MakeGenericType(expectedType.GetGenericArguments()));
                return true;
            }

            value = null;
            return false;
        }
    }
}
