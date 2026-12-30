using Microsoft.EntityFrameworkCore;
using NsgVaultSync.Web.Data;

namespace NsgVaultSync.Web.Sync;

/// <summary>
/// What the runs say about the reserve: the last run that filled it, and the latest one after it that began to clear it and did not get
/// through (failed, broken off by a restart, or still running). After such a run the reserve is empty or half filled, whatever the last good
/// run says, until a sync gets through again; a later run that ended before it touched the reserve changes nothing about that.
/// </summary>
/// <param name="Filling">The broken run is not broken: it goes on right now and fills the reserve.</param>
public sealed record ReserveState(SyncRun? LastGood, SyncRun? Broken, bool Filling = false)
{
    /// <summary>The end of the message of a run that broke off after it began to clear the reserve.</summary>
    public const string IncompleteNote = "Die Reserve ist womöglich unvollständig – starte den Abgleich erneut.";
    /// <summary>The same of a run that never came to the reserve (which an earlier one may have left incomplete).</summary>
    public const string UnchangedNote = "Dieser Abgleich hat an der Reserve nichts geändert.";

    /// <summary>The reserve cannot be relied on: entries are missing, or all of them.</summary>
    public bool Incomplete => Broken is not null;

    /// <summary>The run is known to have begun to clear it. Of a run of 0.1.0 that a restart broke off nobody knows how far it had come.</summary>
    public bool Certain => Broken?.ReserveItemsBefore is not null;

    /// <param name="running">The run that goes on right now (<see cref="SyncCoordinator.Current"/>): only the app knows, a run in the database may be left over.</param>
    /// <param name="except">The run that asks, left out.</param>
    public static async Task<ReserveState> ReadAsync(AppDbContext db, int? running, CancellationToken ct, int except = 0)
    {
        var good = await db.Runs.AsNoTracking()
            .Where(r => r.Id != except && (r.Outcome == SyncOutcome.Succeeded || r.Outcome == SyncOutcome.Warning))
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        var since = good?.Id ?? 0;
        var broken = await db.Runs.AsNoTracking()
            .Where(r => r.Id != except && r.Id > since && r.ReserveTouched)
            .OrderByDescending(r => r.Id).FirstOrDefaultAsync(ct);
        return new ReserveState(good, broken, broken is not null && broken.Id == running);
    }

    /// <summary>At the start of the app: the run its last stop broke off is over, and says what that means for the reserve.</summary>
    public static Task CloseInterruptedAsync(AppDbContext db, CancellationToken ct = default)
        => db.Runs.Where(r => r.Outcome == SyncOutcome.Running).ExecuteUpdateAsync(s => s
            .SetProperty(r => r.Outcome, SyncOutcome.Failed)
            .SetProperty(r => r.Message, r => InterruptedByRestart + " " + (r.ReserveTouched ? IncompleteNote : UnchangedNote))
            .SetProperty(r => r.FinishedUtc, DateTime.UtcNow), ct);

    private const string InterruptedByRestart = "Durch einen Neustart der App abgebrochen.";

    /// <summary>
    /// Once, when a database of 0.1.0 gets the column <see cref="SyncRun.ReserveTouched"/>: the runs that said the reserve may be incomplete,
    /// and those that broke off without saying how far they had come (better one sync too many than a reserve that is not there).
    /// </summary>
    public static Task MarkOlderRunsAsync(AppDbContext db, CancellationToken ct = default)
        => db.Runs.Where(r => r.Outcome == SyncOutcome.Running || (r.Outcome == SyncOutcome.Failed && r.Message != null
                && (r.Message.Contains("womöglich unvollständig") || r.Message == InterruptedByRestart || r.Message == "Der Abgleich wurde abgebrochen.")))
            .ExecuteUpdateAsync(s => s.SetProperty(r => r.ReserveTouched, true), ct);
}
