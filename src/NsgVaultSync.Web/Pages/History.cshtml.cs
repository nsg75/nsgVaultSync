using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using NsgVaultSync.Web.Data;

namespace NsgVaultSync.Web.Pages;

/// <summary>Every run with its numbers and result, the newest first (the last 200).</summary>
public sealed class HistoryModel(AppDbContext db) : PageModel
{
    public List<SyncRun> Runs { get; private set; } = [];

    public async Task OnGetAsync(CancellationToken ct) => Runs = await db.Runs.AsNoTracking().OrderByDescending(r => r.Id).Take(200).ToListAsync(ct);
}
