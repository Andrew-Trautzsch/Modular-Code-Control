using System.Security.Cryptography;
using Mcc.Api.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Settings;

/// <summary>Keys of the settings the dashboard stores.</summary>
public static class SettingKeys
{
    public const string ClaudeCredential = "claude.credential";
    public const string GitHubToken = "github.token";
    public const string GitHubClientId = "github.client_id";
}

/// <summary>
/// Settings made in the dashboard, in the <c>app_settings</c> table. Secrets are encrypted with ASP.NET Core Data
/// Protection, whose keys live on this machine (outside the database, protected with DPAPI on Windows), so a copy of
/// the database alone doesn't reveal them.
/// </summary>
public sealed class SettingsStore(MccDbContext db, IDataProtectionProvider protection, TimeProvider time)
{
    private readonly IDataProtector _protector = protection.CreateProtector("Mcc.AppSettings.v1");

    public Task<AppSettingRecord?> FindAsync(string key, CancellationToken ct) =>
        db.Settings.AsNoTracking().SingleOrDefaultAsync(s => s.Key == key, ct);

    /// <summary>The value, decrypted if it's a secret. Null when it isn't set, or can't be decrypted any more (the keys were lost).</summary>
    public async Task<string?> GetValueAsync(string key, CancellationToken ct)
    {
        var setting = await FindAsync(key, ct);
        if (setting is null)
        {
            return null;
        }

        if (!setting.IsSecret)
        {
            return setting.Value;
        }

        try
        {
            return _protector.Unprotect(setting.Value);
        }
        catch (CryptographicException)
        {
            // Encrypted with keys this machine no longer has (e.g. a database restored elsewhere): treat it as unset.
            return null;
        }
    }

    public async Task SetAsync(string key, string value, bool secret, string? hint = null, string? label = null, string? details = null, CancellationToken ct = default)
    {
        var setting = await db.Settings.SingleOrDefaultAsync(s => s.Key == key, ct);
        if (setting is null)
        {
            setting = new AppSettingRecord { Key = key, Value = "" };
            db.Settings.Add(setting);
        }

        setting.Value = secret ? _protector.Protect(value) : value;
        setting.IsSecret = secret;
        setting.Hint = hint;
        setting.Label = label;
        setting.Details = details;
        setting.UpdatedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
    }

    /// <returns>Whether there was something to remove.</returns>
    public async Task<bool> RemoveAsync(string key, CancellationToken ct) =>
        await db.Settings.Where(s => s.Key == key).ExecuteDeleteAsync(ct) > 0;

    /// <summary>A recognizable, harmless part of a secret: its first characters and its last four.</summary>
    public static string HintFor(string secret, int prefixLength = 10) =>
        secret.Length <= prefixLength + 8 ? "…" + secret[^Math.Min(4, secret.Length)..] : $"{secret[..prefixLength]}…{secret[^4..]}";
}
