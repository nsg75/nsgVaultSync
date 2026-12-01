using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using NsgVaultSync.Web.Data;

namespace NsgVaultSync.Web.Services;

/// <summary>What the page of the settings sends. A secret that is empty stays as it is.</summary>
public sealed record SettingsInput(
    string BitwardenServer, string? BitwardenClientId, string? BitwardenClientSecret,
    string? ReserveServer, string? ReserveClientId, string? ReserveClientSecret,
    int ReminderDay, int ArchiveKeep);

/// <summary>The API keys in clear text, for one run only.</summary>
public sealed record VaultAccess(string Server, string ClientId, string ClientSecret);

/// <summary>The one row of settings; the secrets of the API keys are encrypted with ASP.NET Data Protection (its keys are in the data folder).</summary>
public sealed class SettingsService(AppDbContext db, IDataProtectionProvider protection)
{
    private readonly IDataProtector _protector = protection.CreateProtector("nsgvaultsync.apikeys.v1");

    public async Task<SyncSettings> GetAsync(CancellationToken ct)
    {
        var settings = await db.Settings.FirstOrDefaultAsync(s => s.Id == 1, ct);
        if (settings is not null) return settings;
        settings = new SyncSettings();
        db.Settings.Add(settings);
        await db.SaveChangesAsync(ct);
        return settings;
    }

    /// <summary>Checks and saves; answers the problems per field (nothing saved then).</summary>
    public async Task<Dictionary<string, string>> SaveAsync(SettingsInput input, CancellationToken ct)
    {
        var errors = new Dictionary<string, string>();
        var bitwarden = Url(input.BitwardenServer);
        if (bitwarden is null) errors["BitwardenServer"] = "Eine Adresse mit https://, z. B. https://vault.bitwarden.com.";
        var reserve = string.IsNullOrWhiteSpace(input.ReserveServer) ? null : Url(input.ReserveServer);
        if (!string.IsNullOrWhiteSpace(input.ReserveServer) && reserve is null) errors["ReserveServer"] = "Eine Adresse mit https://, z. B. https://vaultwarden.example.com.";
        if (bitwarden is not null && reserve is not null && string.Equals(bitwarden, reserve, StringComparison.OrdinalIgnoreCase))
            errors["ReserveServer"] = "Die Reserve muss ein anderer Server sein als Bitwarden.";
        if (input.ReminderDay is < 1 or > 28) errors["ReminderDay"] = "Ein Tag von 1 bis 28.";
        if (input.ArchiveKeep is < 1 or > 60) errors["ArchiveKeep"] = "Eine Zahl von 1 bis 60.";
        if (errors.Count > 0) return errors;

        var settings = await GetAsync(ct);
        settings.BitwardenServer = bitwarden!;
        settings.BitwardenClientId = Clean(input.BitwardenClientId);
        if (!string.IsNullOrWhiteSpace(input.BitwardenClientSecret)) settings.BitwardenClientSecret = _protector.Protect(input.BitwardenClientSecret.Trim());
        settings.ReserveServer = reserve;
        settings.ReserveClientId = Clean(input.ReserveClientId);
        if (!string.IsNullOrWhiteSpace(input.ReserveClientSecret)) settings.ReserveClientSecret = _protector.Protect(input.ReserveClientSecret.Trim());
        settings.ReminderDay = input.ReminderDay;
        settings.ArchiveKeep = input.ArchiveKeep;
        settings.UpdatedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return errors;
    }

    public VaultAccess? Bitwarden(SyncSettings s) => Access(s.BitwardenServer, s.BitwardenClientId, s.BitwardenClientSecret);

    public VaultAccess? Reserve(SyncSettings s) => Access(s.ReserveServer, s.ReserveClientId, s.ReserveClientSecret);

    private VaultAccess? Access(string? server, string? id, string? secret)
    {
        if (string.IsNullOrWhiteSpace(server) || string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(secret)) return null;
        try
        {
            return new VaultAccess(server, id, _protector.Unprotect(secret));
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            // The keys of the data folder are gone (a new volume): the secret has to be entered again.
            return null;
        }
    }

    /// <summary>An https address without a path at its end (http only for localhost, the local test).</summary>
    public static string? Url(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)) return null;
        var local = uri.IsLoopback;
        if (uri.Scheme != Uri.UriSchemeHttps && !(local && uri.Scheme == Uri.UriSchemeHttp)) return null;
        return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
