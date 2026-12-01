using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Services;
using NsgVaultSync.Web.Sync;

namespace NsgVaultSync.Web.Pages;

/// <summary>Where the two vaults are and their API keys, the reminder, the number of archives; a check of the sign-ins and of the reminder.</summary>
[EnableRateLimiting("guard")]
public sealed class SettingsModel(SettingsService settings, Notifier notifier) : PageModel
{
    public const string Custom = "custom";

    [BindProperty] public string Region { get; set; } = VaultServers.BitwardenCom;
    [BindProperty] public string? CustomServer { get; set; }
    [BindProperty] public string? BitwardenClientId { get; set; }
    [BindProperty] public string? BitwardenClientSecret { get; set; }
    [BindProperty] public string? ReserveServer { get; set; }
    [BindProperty] public string? ReserveClientId { get; set; }
    [BindProperty] public string? ReserveClientSecret { get; set; }
    [BindProperty] public int ReminderDay { get; set; } = 1;
    [BindProperty] public int ArchiveKeep { get; set; } = 12;

    public bool BitwardenSecretSet { get; private set; }
    public bool ReserveSecretSet { get; private set; }
    public bool CanNotify => notifier.CanNotify;
    public bool CanMail => notifier.CanMail;
    [TempData] public string? Message { get; set; }
    [TempData] public string? Problem { get; set; }

    public async Task OnGetAsync(CancellationToken ct) => Load(await settings.GetAsync(ct));

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        var server = Region == Custom ? CustomServer ?? "" : Region;
        var errors = await settings.SaveAsync(new SettingsInput(server, BitwardenClientId, BitwardenClientSecret, ReserveServer, ReserveClientId,
            ReserveClientSecret, ReminderDay, ArchiveKeep), ct);
        if (errors.Count > 0)
        {
            foreach (var (key, error) in errors) ModelState.AddModelError(key == "BitwardenServer" ? nameof(CustomServer) : key, error);
            var current = await settings.GetAsync(ct);
            BitwardenSecretSet = current.BitwardenClientSecret is not null;
            ReserveSecretSet = current.ReserveClientSecret is not null;
            return Page();
        }

        Message = "Gespeichert.";
        return RedirectToPage();
    }

    /// <summary>Signs in to both vaults with the API keys and out again: no master password needed.</summary>
    public async Task<IActionResult> OnPostTestAsync([FromServices] SyncFlow flow, CancellationToken ct)
    {
        var (source, reserve, error) = await flow.TestAsync(ct);
        if (error is null) Message = $"Beide Anmeldungen gehen: Bitwarden als {source}, die Reserve als {reserve}.";
        else Problem = (source is not null ? $"Bitwarden geht (als {source}). " : "") + error;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostTestReminderAsync(CancellationToken ct)
    {
        await notifier.SendTestAsync(ct);
        Message = CanNotify || CanMail
            ? "Test-Erinnerung verschickt" + (CanNotify ? " – in MatOS" : "") + (CanMail ? (CanNotify ? " und per Mail" : " – per Mail") : "") + "."
            : "Weder MatOS-Benachrichtigungen noch MatSMTP sind verbunden – es ging nichts raus.";
        return RedirectToPage();
    }

    private void Load(SyncSettings s)
    {
        Region = s.BitwardenServer is VaultServers.BitwardenCom or VaultServers.BitwardenEu ? s.BitwardenServer : Custom;
        CustomServer = Region == Custom ? s.BitwardenServer : null;
        BitwardenClientId = s.BitwardenClientId;
        BitwardenSecretSet = s.BitwardenClientSecret is not null;
        ReserveServer = s.ReserveServer;
        ReserveClientId = s.ReserveClientId;
        ReserveSecretSet = s.ReserveClientSecret is not null;
        ReminderDay = s.ReminderDay;
        ArchiveKeep = s.ArchiveKeep;
    }
}
