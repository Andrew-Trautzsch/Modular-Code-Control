using System.Diagnostics.CodeAnalysis;

namespace Mcc.Core.Validation;

/// <summary>
/// The outcome of parsing and validating a document. <see cref="Value"/> is set whenever the document
/// could be read at all, even if it has validation errors, so callers can still show what was parsed.
/// </summary>
public sealed class ParseResult<T> where T : class
{
    private ParseResult(T? value, IReadOnlyList<ValidationError> errors)
    {
        Value = value;
        Errors = errors;
    }

    public T? Value { get; }

    public IReadOnlyList<ValidationError> Errors { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    public bool IsValid => Value is not null && Errors.Count == 0;

    public static ParseResult<T> Success(T value) => new(value, []);

    public static ParseResult<T> Invalid(T? value, IReadOnlyList<ValidationError> errors) => new(value, errors);

    public static ParseResult<T> Failure(string message) => new(null, [new ValidationError("", message)]);
}
