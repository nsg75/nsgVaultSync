using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Infrastructure;
using NsgVaultSync.Web.Services;
using NsgVaultSync.Web.Vault;

namespace NsgVaultSync.Web.Sync;

/// <summary>
/// One sync (docs/KONZEPT.md, section 3): Bitwarden open, archive and working copy, the reserve open, the checks, the reserve cleared and
/// filled, the numbers compared – and in any case the working copy deleted and both vaults signed out. The master password lives only as
/// long as this call; the working copy only in <see cref="AppPaths.WorkDirectory"/> (memory).
/// </summary>
public sealed class SyncFlow(AppDbContext db, SettingsService settingsService, IVaultClientFactory vaults, ArchiveStore archive, AppPaths paths,
    Notifier notifier, ILogger<SyncFlow> logger)
{
    public const string SourceProfile = "bitwarden";
    public const string ReserveProfile = "reserve";
    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public async Task RunAsync(int runId, string masterPassword, bool force, SyncProgress progress, CancellationToken ct)
    {
        var run = await db.Runs.FirstAsync(r => r.Id == runId, ct);
        var settings = await settingsService.GetAsync(ct);
        var before = await ReserveState.ReadAsync(db, null, ct, except: runId);

        var outcome = SyncOutcome.Failed;
        string message;
        IReadOnlyList<string> questions = [];
        string? workFile = null;
        await using var source = vaults.Create(SourceProfile);
        await using var reserve = vaults.Create(ReserveProfile);
        try
        {
            var bitwardenAccess = settingsService.Bitwarden(settings) ?? throw new VaultException("Bitwarden ist in den Einstellungen nicht vollständig eingetragen.");
            var reserveAccess = settingsService.Reserve(settings) ?? throw new VaultException("Die Reserve ist in den Einstellungen nicht vollständig eingetragen.");

            progress.Start("source");
            var sourceEmail = await source.LoginAsync(bitwardenAccess.Server, bitwardenAccess.ClientId, bitwardenAccess.ClientSecret, ct);
            progress.Done("source", sourceEmail);

            progress.Start("fetch");
            await source.UnlockAsync(masterPassword, ct);
            await source.SyncAsync(ct);
            var sourceCounts = await source.CountAsync(ct);
            run.SourceItems = sourceCounts.Items;
            run.SourceFolders = sourceCounts.Folders;
            progress.Done("fetch", $"{N(sourceCounts.Items)} Einträge, {N(sourceCounts.Folders)} Ordner");

            if (sourceCounts.Items > 0)
            {
                progress.Start("archive");
                var archivePath = archive.NewPath(DateTime.Now);
                await source.ExportEncryptedAsync(archivePath, masterPassword, ct);
                run.ArchiveFile = Path.GetFileName(archivePath);
                var pruned = archive.Prune(settings.ArchiveKeep);
                progress.Done("archive", run.ArchiveFile + (pruned > 0 ? $" ({pruned} alte entfernt)" : ""));

                progress.Start("copy");
                AppPaths.CreatePrivate(paths.WorkDirectory);
                workFile = Path.Combine(paths.WorkDirectory, $"{Guid.NewGuid():N}.json");
                await source.ExportJsonAsync(workFile, ct);
                progress.Done("copy");
            }

            progress.Start("reserve");
            var reserveEmail = await reserve.LoginAsync(reserveAccess.Server, reserveAccess.ClientId, reserveAccess.ClientSecret, ct);
            await reserve.UnlockAsync(masterPassword, ct);
            await reserve.SyncAsync(ct);
            var found = await reserve.CountAsync(ct);
            run.ReserveItemsBefore = found.Items;
            run.ReserveFoldersBefore = found.Folders;
            progress.Done("reserve", $"{reserveEmail} – {N(found.Items)} Einträge, {N(found.Folders)} Ordner");

            progress.Start("check");
            var check = SyncChecks.Evaluate(sourceCounts, found, before.LastGood, before.Broken);
            if (check.HardStop is not null)
            {
                outcome = SyncOutcome.Failed;
                message = check.HardStop;
            }
            else if (check.Questions.Count > 0 && !force)
            {
                outcome = SyncOutcome.Stopped;
                questions = check.Questions;
                message = "Angehalten, bevor die Reserve verändert wurde.";
            }
            else
            {
                (outcome, message) = await FillReserveAsync(reserve, workFile!, sourceCounts, run, progress, check, ct);
            }
        }
        catch (VaultException ex)
        {
            outcome = SyncOutcome.Failed;
            var said = ex.Message.TrimEnd();
            if (!said.EndsWith('.') && !said.EndsWith('!') && !said.EndsWith('?') && !said.EndsWith('…')) said += ".";
            message = said + " " + ReserveNote(run, before);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Sync {Run} failed", runId);
            outcome = SyncOutcome.Failed;
            message = "Unerwarteter Fehler: " + ex.GetType().Name + ". " + ReserveNote(run, before);
        }
        finally
        {
            progress.Start("cleanup");
            if (workFile is not null) TryDelete(workFile);
            await SafeAsync(() => source.LogoutAsync(CancellationToken.None));
            await SafeAsync(() => reserve.LogoutAsync(CancellationToken.None));
            progress.Done("cleanup", "Arbeitskopie gelöscht, beide Tresore abgemeldet");
        }

        run.Outcome = outcome;
        // The questions of a stop go into the history too (the progress in memory is gone after a restart).
        run.Message = questions.Count > 0 ? message + " " + string.Join(" ", questions) : message;
        run.FinishedUtc = DateTime.UtcNow;
        await db.SaveChangesAsync(CancellationToken.None);
        progress.Finish(outcome, message, questions);
        logger.LogInformation("Sync {Run}: {Outcome} ({Source} → {After} entries)", runId, outcome, run.SourceItems, run.ReserveItemsAfter);
        if (outcome is SyncOutcome.Succeeded or SyncOutcome.Warning) await SafeAsync(() => notifier.ResolveDueAsync(CancellationToken.None));
    }

    /// <summary>What a run that failed means for the reserve. One that never touched it leaves it as it was, which may be incomplete already.</summary>
    private static string ReserveNote(SyncRun run, ReserveState before)
        => run.ReserveTouched ? ReserveState.IncompleteNote
            : before.Incomplete ? "Die Reserve ist weiterhin unvollständig."
            : ReserveState.UnchangedNote;

    /// <summary>
    /// The reserve cleared, the working copy imported, the numbers compared. That the reserve is touched is written down before the first
    /// entry goes: also a restart in the middle of it leaves a run that says so.
    /// </summary>
    private async Task<(SyncOutcome, string)> FillReserveAsync(IVaultClient reserve, string workFile, VaultCounts source, SyncRun run,
        SyncProgress progress, CheckResult check, CancellationToken ct)
    {
        progress.Done("check", check.Questions.Count > 0 ? "Trotzdem übernehmen bestätigt" : "In Ordnung");

        progress.Start("clear");
        run.ReserveTouched = true;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            run.ReserveTouched = false; // not written, so nothing is deleted
            throw;
        }

        var deleted = await reserve.DeleteAllAsync(new Progress<string>(p => progress.Set("clear", StepState.Running, p)), ct);
        progress.Done("clear", $"{N(deleted)} Einträge entfernt");

        progress.Start("import");
        await reserve.ImportJsonAsync(workFile, ct);
        progress.Done("import");

        progress.Start("verify");
        await reserve.SyncAsync(ct);
        var after = await reserve.CountAsync(ct);
        run.ReserveItemsAfter = after.Items;
        run.ReserveFoldersAfter = after.Folders;
        if (after.Items == source.Items && after.Folders == source.Folders)
        {
            progress.Done("verify", "Gleich viele Einträge und Ordner");
            return (SyncOutcome.Succeeded, $"Reserve aktuell: {N(after.Items)} Einträge, {N(after.Folders)} Ordner.");
        }

        if (after.Items < source.Items * SyncChecks.ShrinkLimit)
        {
            // Most of it is missing: that is no reserve to rely on, so the run failed and the reserve counts as incomplete.
            throw new VaultException($"In der Reserve sind nur {N(after.Items)} von {N(source.Items)} Einträgen angekommen.");
        }

        progress.Set("verify", StepState.Warning, "Zahlen weichen ab");
        return (SyncOutcome.Warning,
            $"Übernommen, aber die Reserve hat {N(after.Items)} Einträge und {N(after.Folders)} Ordner, Bitwarden {N(source.Items)} und {N(source.Folders)}.");
    }

    /// <summary>Signs in to both vaults with their API keys and out again (no master password): are the settings right?</summary>
    public async Task<(string? SourceEmail, string? ReserveEmail, string? Error)> TestAsync(CancellationToken ct)
    {
        var settings = await settingsService.GetAsync(ct);
        string? sourceEmail = null, reserveEmail = null;
        await using var source = vaults.Create(SourceProfile);
        await using var reserve = vaults.Create(ReserveProfile);
        try
        {
            if (settingsService.Bitwarden(settings) is not { } b) return (null, null, "Bitwarden ist nicht vollständig eingetragen.");
            sourceEmail = await source.LoginAsync(b.Server, b.ClientId, b.ClientSecret, ct);
            if (settingsService.Reserve(settings) is not { } r) return (sourceEmail, null, "Die Reserve ist nicht vollständig eingetragen.");
            reserveEmail = await reserve.LoginAsync(r.Server, r.ClientId, r.ClientSecret, ct);
            return (sourceEmail, reserveEmail, null);
        }
        catch (VaultException ex)
        {
            return (sourceEmail, reserveEmail, ex.Message);
        }
        finally
        {
            await SafeAsync(() => source.LogoutAsync(CancellationToken.None));
            await SafeAsync(() => reserve.LogoutAsync(CancellationToken.None));
        }
    }

    /// <summary>Working copies a crash left behind (at start of the app).</summary>
    public static void ClearWorkDirectory(AppPaths paths)
    {
        if (!Directory.Exists(paths.WorkDirectory)) return;
        foreach (var file in Directory.GetFiles(paths.WorkDirectory)) TryDelete(file);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private async Task SafeAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            logger.LogWarning("Cleanup step failed: {Error}", ex.Message);
        }
    }

    private static string N(int value) => value.ToString("N0", De);
}
