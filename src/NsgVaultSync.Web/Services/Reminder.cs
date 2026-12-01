using Microsoft.EntityFrameworkCore;
using NsgVaultSync.Web.Data;

namespace NsgVaultSync.Web.Services;

public enum ReminderAction
{
    None,
    First,
    Second,
}

/// <summary>When the monthly reminder goes out (a pure rule, tested on its own).</summary>
public static class ReminderPlan
{
    /// <summary>The reminder comes at this hour (local time) of its day.</summary>
    public const int Hour = 9;

    /// <summary>A sync this many days before the due date counts for it (who synced on the 25th is not reminded on the 1st).</summary>
    public const int Grace = 10;

    /// <summary>The second reminder, this many days after the first.</summary>
    public const int SecondAfter = 7;

    /// <summary>The due date that is the latest at <paramref name="now"/>: this month's when it has come, else last month's.</summary>
    public static DateTime LatestDue(DateTime now, int day)
    {
        day = Math.Clamp(day, 1, 28);
        var due = new DateTime(now.Year, now.Month, day, Hour, 0, 0);
        return now >= due ? due : due.AddMonths(-1);
    }

    /// <summary>The next due date after <paramref name="now"/> (for the page).</summary>
    public static DateTime NextDue(DateTime now, int day) => LatestDue(now, day).AddMonths(1);

    /// <param name="now">Local time.</param>
    /// <param name="lastSync">The last sync that filled the reserve, local time.</param>
    /// <param name="firstFor">The due date a first reminder went out for.</param>
    /// <param name="secondFor">The due date a second reminder went out for.</param>
    public static ReminderAction Decide(DateTime now, int day, DateTime? lastSync, DateTime? firstFor, DateTime? secondFor)
    {
        var due = LatestDue(now, day);
        if (lastSync is { } synced && synced >= due.AddDays(-Grace)) return ReminderAction.None;
        if (firstFor != due) return ReminderAction.First;
        if (now >= due.AddDays(SecondAfter) && secondFor != due) return ReminderAction.Second;
        return ReminderAction.None;
    }
}

/// <summary>Checks every half hour whether a reminder is due and sends it (MatOS and mail), once per due date.</summary>
public sealed class ReminderService(IServiceScopeFactory scopes, ILogger<ReminderService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(30));
            do
            {
                await CheckAsync(stoppingToken);
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
            // stopping
        }
    }

    public async Task CheckAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var settings = await scope.ServiceProvider.GetRequiredService<SettingsService>().GetAsync(ct);
            // Nothing to remind of before the two vaults are set up.
            if (!settings.IsComplete) return;
            var lastSync = await db.Runs.AsNoTracking()
                .Where(r => r.Outcome == SyncOutcome.Succeeded || r.Outcome == SyncOutcome.Warning)
                .OrderByDescending(r => r.Id).Select(r => r.FinishedUtc).FirstOrDefaultAsync(ct);
            var now = DateTime.Now;
            var action = ReminderPlan.Decide(now, settings.ReminderDay, lastSync?.ToLocalTime(), settings.FirstReminderFor, settings.SecondReminderFor);
            if (action == ReminderAction.None) return;

            await scope.ServiceProvider.GetRequiredService<Notifier>().SendReminderAsync(action == ReminderAction.Second, ct);
            var due = ReminderPlan.LatestDue(now, settings.ReminderDay);
            if (action == ReminderAction.First) settings.FirstReminderFor = due;
            else settings.SecondReminderFor = due;
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Sent the {Which} reminder for {Due:yyyy-MM-dd}", action, due);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The reminder check failed");
        }
    }
}
