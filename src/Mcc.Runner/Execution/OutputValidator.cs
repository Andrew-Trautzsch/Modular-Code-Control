using System.Text.Json;
using Json.Schema;
using Mcc.Adapters;
using Mcc.Core.Findings;
using Mcc.Core.Serialization;
using Mcc.Core.Tools;

namespace Mcc.Runner.Execution;

/// <summary>What a tool returned, after validation.</summary>
/// <param name="Reason">A gate's explanation of its verdict.</param>
public sealed record ValidatedOutput(bool IsValid, IReadOnlyList<string> Errors, IReadOnlyList<RawFinding> Findings, Verdict? Verdict, string? Reason = null)
{
    public static ValidatedOutput Invalid(params IEnumerable<string> errors) => new(false, [.. errors], [], null);
}

/// <summary>
/// Checks an agent's output twice: against the tool's own <c>output.schema.json</c>, then against MCC's finding
/// contract (<see cref="ToolOutputParser"/>). Both must pass; any error invalidates the whole output.
/// </summary>
public static class OutputValidator
{
    private const int MaxErrors = 20;

    public static ValidatedOutput Validate(ToolPackage tool, AgentResult result, JsonSchema? schema)
    {
        var format = tool.Manifest.Output.Format;
        if (format is not (Mcc.Core.Tools.OutputFormat.Findings or Mcc.Core.Tools.OutputFormat.Verdict))
        {
            return ValidatedOutput.Invalid($"output format '{format.ToSnakeCase()}' is not supported by the runner yet");
        }

        var text = result.Output?.GetRawText() ?? result.RawOutput;
        if (string.IsNullOrWhiteSpace(text))
        {
            return ValidatedOutput.Invalid("the tool returned no output");
        }

        if (schema is not null)
        {
            var schemaErrors = CheckSchema(schema, text);
            if (schemaErrors.Count > 0)
            {
                return ValidatedOutput.Invalid(schemaErrors);
            }
        }

        if (format is Mcc.Core.Tools.OutputFormat.Verdict)
        {
            var verdict = ToolOutputParser.ParseVerdict(text);
            return verdict.IsValid
                ? new ValidatedOutput(true, [], verdict.Value.Findings, verdict.Value.Verdict, verdict.Value.Reason)
                : ValidatedOutput.Invalid(verdict.Errors.Take(MaxErrors).Select(e => e.ToString()));
        }

        var findings = ToolOutputParser.ParseFindings(text);
        return findings.IsValid
            ? new ValidatedOutput(true, [], findings.Value.Findings, null)
            : ValidatedOutput.Invalid(findings.Errors.Take(MaxErrors).Select(e => e.ToString()));
    }

    private static List<string> CheckSchema(JsonSchema schema, string text)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(text);
        }
        catch (JsonException ex)
        {
            return [$"output is not JSON: {ex.Message}"];
        }

        using (doc)
        {
            var results = schema.Evaluate(doc.RootElement, new EvaluationOptions { OutputFormat = Json.Schema.OutputFormat.List });
            if (results.IsValid)
            {
                return [];
            }

            var errors = new[] { results }.Concat(results.Details ?? [])
                .Where(d => d.Errors is { Count: > 0 })
                .SelectMany(d => d.Errors!.Values.Select(message => $"schema: {Location(d.InstanceLocation.ToString())}{message}"))
                .Distinct()
                .Take(MaxErrors)
                .ToList();

            return errors.Count > 0 ? errors : ["schema: output does not match the tool's output schema"];
        }
    }

    private static string Location(string pointer) => string.IsNullOrEmpty(pointer) ? "" : $"{pointer}: ";
}
