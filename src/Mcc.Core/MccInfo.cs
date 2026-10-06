using System.Reflection;

namespace Mcc.Core;

/// <summary>Build information about MCC itself, recorded in telemetry so runs can be traced to the runner version.</summary>
public static class MccInfo
{
    public static string Version { get; } =
        typeof(MccInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? "0.0.0";
}
