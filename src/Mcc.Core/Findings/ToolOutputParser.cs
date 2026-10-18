using System.Text.Json;
using Mcc.Core.Serialization;
using Mcc.Core.Validation;

namespace Mcc.Core.Findings;

/// <summary>
/// Reads and validates what a reviewer or gate tool returned. Any error makes the whole output invalid
/// (the tool run is recorded as <c>invalid_output</c> and nothing is posted). Valid output comes back
/// normalized: forward-slash paths, lowercase categories, <c>line_end</c> filled in.
/// </summary>
/// <remarks>
/// This enforces MCC's own contract for findings. A tool's <c>output.schema.json</c> is checked
/// separately by the runner and may be stricter, but never looser.
/// </remarks>
public static class ToolOutputParser
{
    public const int MaxTitleLength = 200;

    public static ParseResult<FindingsOutput> ParseFindings(string json)
    {
        var parsed = Deserialize<FindingsOutput>(json);
        if (parsed.Value is null)
        {
            return parsed;
        }

        var v = new Validator();
        var findings = ValidateFindings(parsed.Value.Findings, "findings", v);
        return v.Result(parsed.Value with { Findings = findings });
    }

    public static ParseResult<VerdictOutput> ParseVerdict(string json)
    {
        var parsed = Deserialize<VerdictOutput>(json);
        if (parsed.Value is null)
        {
            return parsed;
        }

        var v = new Validator();
        v.Check(parsed.Value.Verdict is not null, "verdict", "is required (pass or fail)");
        v.Required(parsed.Value.Reason, "reason");
        var findings = ValidateFindings(parsed.Value.Findings, "findings", v);
        return v.Result(parsed.Value with { Findings = findings });
    }

    private static List<RawFinding> ValidateFindings(IReadOnlyList<RawFinding>? findings, string path, Validator v)
    {
        if (findings is null)
        {
            v.Error(path, "must be an array (use [] when there are no findings)");
            return [];
        }

        return findings.Select((f, i) => Validate(f, $"{path}[{i}]", v)).ToList();
    }

    private static RawFinding Validate(RawFinding f, string path, Validator v)
    {
        var file = f.File.Trim().Replace('\\', '/');
        if (v.Required(file, $"{path}.file"))
        {
            v.Check(Identifiers.IsSafeRelativePath(file), $"{path}.file", $"'{f.File}' must be a path relative to the repository root");
        }

        var lineEnd = f.LineEnd ?? f.LineStart;
        v.Check(f.LineStart >= 1, $"{path}.line_start", "must be 1 or greater");
        v.Check(lineEnd >= f.LineStart, $"{path}.line_end", "must not be before line_start");

        v.Check(f.Severity is not null, $"{path}.severity", "is required (info, low, medium, high, critical)");

        var category = f.Category;
        if (Category.TryParse(f.Category, out var parsedCategory, out var categoryError))
        {
            category = parsedCategory.ToString();
        }
        else
        {
            v.Error($"{path}.category", categoryError);
        }

        if (v.Check(f.Confidence is not null, $"{path}.confidence", "is required (0 to 1)"))
        {
            v.Check(f.Confidence is >= 0 and <= 1, $"{path}.confidence", "must be between 0 and 1");
        }

        if (v.Required(f.Title, $"{path}.title"))
        {
            v.Check(f.Title.Length <= MaxTitleLength, $"{path}.title", $"must be at most {MaxTitleLength} characters");
        }

        v.Required(f.Message, $"{path}.message");

        return f with { File = file, LineEnd = lineEnd, Category = category };
    }

    private static ParseResult<T> Deserialize<T>(string json) where T : class
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(json, MccJson.Options);
            return value is null ? ParseResult<T>.Failure("output is empty (null)") : ParseResult<T>.Success(value);
        }
        catch (JsonException ex)
        {
            // ex.Path is a JSONPath such as "$.findings[0].severity"; trim the "$." prefix to match our paths.
            var path = ex.Path is null ? "" : ex.Path.TrimStart('$').TrimStart('.');
            var message = ex.InnerException?.Message ?? ex.Message;
            return ParseResult<T>.Invalid(null, [new ValidationError(path, $"invalid JSON: {message}")]);
        }
    }
}
