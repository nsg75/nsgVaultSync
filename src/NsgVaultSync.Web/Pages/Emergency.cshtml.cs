using Microsoft.AspNetCore.Mvc.RazorPages;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Services;
using NsgVaultSync.Web.Sync;

namespace NsgVaultSync.Web.Pages;

/// <summary>What to do when Bitwarden is down: switch the apps to the reserve, and back.</summary>
public sealed class EmergencyModel(SettingsService settings, AppDbContext db, SyncCoordinator coordinator) : PageModel
{
    public string? ReserveServer { get; private set; }
    public ReserveState Reserve { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken ct)
    {
        ReserveServer = (await settings.GetAsync(ct)).ReserveServer;
        Reserve = await ReserveState.ReadAsync(db, coordinator.Current?.RunId, ct);
    }
}
