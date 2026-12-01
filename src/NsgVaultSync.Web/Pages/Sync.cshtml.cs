using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Services;
using NsgVaultSync.Web.Sync;

namespace NsgVaultSync.Web.Pages;

/// <summary>
/// The sync: the master password in, the run starts in the background, the page shows its steps (polling <c>/sync/status/{id}</c>) and
/// its result. After a stop by a check, the same form with "go ahead anyway" (the password once more: it is never kept).
/// </summary>
[EnableRateLimiting("guard")]
public sealed class SyncModel(AppDbContext db, SettingsService settings, SyncCoordinator coordinator) : PageModel
{
    [BindProperty(SupportsGet = true)] public int? Run { get; set; }
    public SyncSettings Settings { get; private set; } = null!;
    public SyncRun? RunRecord { get; private set; }
    public SyncProgress? Progress { get; private set; }
    public string? Error { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Settings = await settings.GetAsync(ct);
        if (Run is null && coordinator.Current is { } current) Run = current.RunId;
        if (Run is { } id)
        {
            RunRecord = await db.Runs.AsNoTracking().FirstOrDefaultAsync(r => r.Id == id, ct);
            Progress = coordinator.Progress(id);
        }
    }

    public async Task<IActionResult> OnPostAsync(string? masterPassword, bool force, CancellationToken ct)
    {
        Settings = await settings.GetAsync(ct);
        if (!Settings.IsComplete)
        {
            Error = "Trag zuerst in den Einstellungen beide Tresore ein.";
            return Page();
        }

        if (string.IsNullOrEmpty(masterPassword))
        {
            Error = "Gib dein Master-Passwort ein.";
            return Page();
        }

        var by = User.FindFirstValue(ClaimTypes.Name) ?? "?";
        var id = await coordinator.StartAsync(masterPassword, force, by, ct);
        if (id is null)
        {
            Error = "Es läuft schon ein Abgleich.";
            return Page();
        }

        return Redirect($"/Sync?run={id}");
    }

    public bool Finished => Progress?.Finished ?? RunRecord is { Outcome: not SyncOutcome.Running };
}
