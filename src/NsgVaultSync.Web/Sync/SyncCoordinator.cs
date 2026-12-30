using NsgVaultSync.Web.Data;

namespace NsgVaultSync.Web.Sync;

/// <summary>
/// Runs one sync at a time in the background, so the page can show its steps while it runs (about a minute). The master password goes
/// straight into the run and is not kept here; the progress of the last runs stays in memory for the page.
/// </summary>
public sealed class SyncCoordinator(IServiceScopeFactory scopes, IHostApplicationLifetime lifetime, ILogger<SyncCoordinator> logger)
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _start = new(1, 1);
    private readonly Dictionary<int, SyncProgress> _progress = [];
    private SyncProgress? _current;

    public SyncProgress? Current
    {
        get
        {
            lock (_gate) return _current is { Finished: false } ? _current : null;
        }
    }

    public SyncProgress? Progress(int runId)
    {
        lock (_gate) return _progress.GetValueOrDefault(runId);
    }

    /// <summary>Starts a run; answers its id, or null while another one runs.</summary>
    public async Task<int?> StartAsync(string masterPassword, bool force, string startedBy, CancellationToken ct)
    {
        SyncRun run;
        SyncProgress progress;
        await _start.WaitAsync(ct);
        try
        {
            if (Current is not null) return null;
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            run = new SyncRun { StartedBy = startedBy, Forced = force };
            db.Runs.Add(run);
            await db.SaveChangesAsync(ct);

            progress = new SyncProgress(run.Id);
            lock (_gate)
            {
                _current = progress;
                _progress[run.Id] = progress;
                foreach (var old in _progress.Keys.Where(k => k < run.Id - 20).ToList()) _progress.Remove(old);
            }
        }
        finally
        {
            _start.Release();
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = scopes.CreateScope();
                var flow = scope.ServiceProvider.GetRequiredService<SyncFlow>();
                await flow.RunAsync(run.Id, masterPassword, force, progress, lifetime.ApplicationStopping);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Sync {Run} broke off", run.Id);
                // The page loads the result as soon as the progress is over, so the run is written first.
                var message = await MarkBrokenAsync(run.Id, progress);
                if (!progress.Finished) progress.Fail(message);
            }
        });
        return run.Id;
    }

    /// <summary>The run is over; answers what happened, with what it means for the reserve.</summary>
    private async Task<string> MarkBrokenAsync(int runId, SyncProgress progress)
    {
        const string message = "Der Abgleich wurde abgebrochen.";
        static string Note(bool touched) => " " + (touched ? ReserveState.IncompleteNote : ReserveState.UnchangedNote);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (await db.Runs.FindAsync(runId) is { Outcome: SyncOutcome.Running } run)
            {
                run.Outcome = SyncOutcome.Failed;
                run.Message = message + Note(run.ReserveTouched);
                run.FinishedUtc = DateTime.UtcNow;
                await db.SaveChangesAsync();
                return run.Message;
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not mark run {Run} as broken: {Error}", runId, ex.Message);
        }

        return message + Note(progress.ReserveTouched); // the database does not answer: what the run itself knows
    }
}
