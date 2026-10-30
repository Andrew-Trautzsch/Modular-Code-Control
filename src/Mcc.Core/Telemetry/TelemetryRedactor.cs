namespace Mcc.Core.Telemetry;

/// <summary>
/// Applies <see cref="SecretRedactor"/> to every free-text field of a telemetry event: finding titles, messages, and
/// suggested fixes (which can quote code), validation errors and run errors (which can quote agent output), and tool
/// snapshot content. IDs, hashes, paths, and numbers are left alone.
/// </summary>
public static class TelemetryRedactor
{
    public static TelemetryEvent Redact(TelemetryEvent telemetryEvent) => telemetryEvent switch
    {
        FindingCreated e => e with
        {
            Finding = e.Finding with
            {
                Title = SecretRedactor.Redact(e.Finding.Title)!,
                Message = SecretRedactor.Redact(e.Finding.Message)!,
                SuggestedFix = SecretRedactor.Redact(e.Finding.SuggestedFix),
            },
        },
        ToolCompleted e => e with { ValidationErrors = SecretRedactor.Redact(e.ValidationErrors) },
        ToolSkipped e => e with { Detail = SecretRedactor.Redact(e.Detail) },
        RunCompleted e => e with { Error = SecretRedactor.Redact(e.Error) },
        ToolSnapshot e => e with
        {
            Manifest = SecretRedactor.Redact(e.Manifest)!,
            Instructions = SecretRedactor.Redact(e.Instructions)!,
            OutputSchema = SecretRedactor.Redact(e.OutputSchema),
        },
        _ => telemetryEvent,
    };
}
