using System.Security.Cryptography;
using System.Text;

namespace Mcc.Core.Instances;

/// <summary>
/// Content hash v1 of an instance config: SHA-256 of a version header and the YAML with any BOM removed and CRLF
/// converted to LF, so the same file hashes the same on Windows and Linux. Runs record it, which links each run to
/// the exact config it used.
/// </summary>
public static class InstanceConfigHash
{
    private const string Header = "mcc-instance-v1\n";

    /// <summary>The YAML as stored and committed: no BOM, LF line endings.</summary>
    public static string Normalize(string yaml) =>
        (yaml.StartsWith('﻿') ? yaml[1..] : yaml).Replace("\r\n", "\n", StringComparison.Ordinal);

    public static string Compute(string yaml) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Header + Normalize(yaml))));
}
