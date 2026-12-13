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
/// Checks an agent's output against the tool's output format (ADR-0008): text must not be empty; JSON must match the
/// tool's schema; findings and verdicts must match the tool's schema and then MCC's finding contract
/// (<see cref="ToolOutputParser"/>). Any error invalidates the whole output.
/// </summary>
public static class OutputValidator
{
    private const int MaxErrors = 20;

    public static ValidatedOutput Validate(ToolPackage tool, AgentResult result, JsonSchema? schema)
    {
        var format = tool.Manifest.Output.Format;
        var text = OutputText(format, result);
        if (string.IsNullOrWhiteSpace(text))
        {
            return ValidatedOutput.Invalid("the tool returned no output");
        }

        if (format is Mcc.Core.Tools.OutputFormat.Text)
        {
            return new ValidatedOutput(true, [], [], null);
        }

        var schemaErrors = CheckSchema(schema, text);
        if (schemaErrors.Count > 0)
        {
            return ValidatedOutput.Invalid(schemaErrors);
        }

        if (format is Mcc.Core.Tools.OutputFormat.Json)
        {
            return new ValidatedOutput(true, [], [], null);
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

    /// <summary>
    /// The tool's answer as text: the final message for text tools, the JSON for structured ones (Claude Code returns
    /// schema-checked output separately from the final message). Null or empty when there was none.
    /// </summary>
    public static string? OutputText(Mcc.Core.Tools.OutputFormat format, AgentResult result) =>
        format is Mcc.Core.Tools.OutputFormat.Text ? result.RawOutput : result.Output?.GetRawText() ?? result.RawOutput;

    /// <summary>The output must be JSON, and match the tool's schema when it has one.</summary>
    private static List<string> CheckSchema(JsonSchema? schema, string text)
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
            if (schema is null)
            {
                return [];
            }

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
