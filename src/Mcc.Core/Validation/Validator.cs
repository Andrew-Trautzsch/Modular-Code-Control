namespace Mcc.Core.Validation;

/// <summary>Collects validation errors while walking a document.</summary>
internal sealed class Validator
{
    private readonly List<ValidationError> _errors = [];

    public IReadOnlyList<ValidationError> Errors => _errors;

    public void Error(string path, string message) => _errors.Add(new ValidationError(path, message));

    /// <summary>Records an error at <paramref name="path"/> unless <paramref name="condition"/> holds.</summary>
    public bool Check(bool condition, string path, string message)
    {
        if (!condition)
        {
            Error(path, message);
        }

        return condition;
    }

    public bool Required(string? value, string path) =>
        Check(!string.IsNullOrWhiteSpace(value), path, "is required");

    public void Slug(string? value, string path)
    {
        if (Required(value, path))
        {
            Check(Identifiers.IsSlug(value!), path,
                $"'{value}' must be lowercase letters, digits, '-' or '_' (max {Identifiers.MaxSlugLength} chars)");
        }
    }

    public void ToolId(string? value, string path)
    {
        if (Required(value, path))
        {
            Check(Identifiers.IsToolId(value!), path,
                $"'{value}' must be lowercase letters, digits, and single hyphens (max {Identifiers.MaxSlugLength} chars)");
        }
    }

    public void NoDuplicates<T>(IEnumerable<T> items, string path)
    {
        foreach (var dup in items.GroupBy(i => i).Where(g => g.Count() > 1))
        {
            Error(path, $"'{dup.Key}' is listed more than once");
        }
    }

    public ParseResult<T> Result<T>(T value) where T : class =>
        _errors.Count == 0 ? ParseResult<T>.Success(value) : ParseResult<T>.Invalid(value, _errors);
}
