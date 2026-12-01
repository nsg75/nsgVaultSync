using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Services;
using NsgVaultSync.Web.Sync;

namespace NsgVaultSync.Web.Pages;

/// <summary>The overview: when the reserve was last brought up to date, how full it is, when the next reminder comes, the last runs.</summary>
public sealed class IndexModel(AppDbContext db, SettingsService settings, ArchiveStore archive, SyncCoordinator coordinator) : PageModel
{
    public SyncSettings Settings { get; private set; } = null!;
    public SyncRun? LastGood { get; private set; }
    public SyncRun? Last { get; private set; }
    public List<SyncRun> Recent { get; private set; } = [];
    public int Archives { get; private set; }
    public DateTime NextReminder { get; private set; }
    public SyncProgress? Running { get; private set; }

    public async Task OnGetAsync(CancellationToken ct)
    {
        Settings = await settings.GetAsync(ct);
        Recent = await db.Runs.AsNoTracking().OrderByDescending(r => r.Id).Take(5).ToListAsync(ct);
        Last = Recent.FirstOrDefault(r => r.Outcome != SyncOutcome.Running);
        LastGood = await db.Runs.AsNoTracking().Where(r => r.Outcome == SyncOutcome.Succeeded || r.Outcome == SyncOutcome.Warning)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        Archives = archive.List().Count;
        NextReminder = ReminderPlan.NextDue(DateTime.Now, Settings.ReminderDay);
        Running = coordinator.Current;
    }

    public int? DaysSince => LastGood?.FinishedUtc is { } f ? (int)(DateTime.UtcNow - f).TotalDays : null;
}
