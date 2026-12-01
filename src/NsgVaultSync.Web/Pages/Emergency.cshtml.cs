using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Services;

namespace NsgVaultSync.Web.Pages;

/// <summary>What to do when Bitwarden is down: switch the apps to the reserve, and back.</summary>
public sealed class EmergencyModel(SettingsService settings, AppDbContext db) : PageModel
{
    public string? ReserveServer { get; private set; }
    public SyncRun? LastGood { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        ReserveServer = (await settings.GetAsync(ct)).ReserveServer;
        LastGood = await db.Runs.AsNoTracking().Where(r => r.Outcome == SyncOutcome.Succeeded || r.Outcome == SyncOutcome.Warning)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
    }
}
