namespace Mcc.Cli;

/// <summary>Process exit codes, so scripts and CI can react to the outcome.</summary>
public static class ExitCodes
{
    /// <summary>Everything ran and every output was valid.</summary>
    public const int Ok = 0;

    /// <summary>The run couldn't happen (bad config, missing tool, git error), or validation found problems.</summary>
    public const int Failed = 1;

    /// <summary>The run completed but at least one tool errored, timed out, or returned invalid output.</summary>
    public const int Partial = 2;

    /// <summary>A gate tool returned a fail verdict.</summary>
    public const int GateFailed = 3;
}
