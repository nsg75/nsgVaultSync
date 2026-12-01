using System.Globalization;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Vault;

namespace NsgVaultSync.Web.Sync;

/// <summary>What the checks found: a hard stop (never overwrite), or questions the person answers with "go ahead anyway".</summary>
public sealed record CheckResult(string? HardStop, IReadOnlyList<string> Questions)
{
    public bool Clear => HardStop is null && Questions.Count == 0;
}

/// <summary>
/// The checks before the reserve is overwritten (docs/KONZEPT.md, section 3). The reserve is worth most when something went wrong at
/// Bitwarden, so a sync never copies an empty vault, and asks before it copies one that shrank or overwrites changes made in the reserve.
/// </summary>
public static class SyncChecks
{
    /// <summary>Less than this share of the entries of the last sync is a question.</summary>
    public const double ShrinkLimit = 0.9;

    /// <summary>Clocks of the app and the server may differ this much.</summary>
    public static readonly TimeSpan ClockSlack = TimeSpan.FromMinutes(2);

    private static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    /// <param name="lastGood">The last run that filled the reserve (succeeded or with a difference), or null before the first.</param>
    public static CheckResult Evaluate(VaultCounts source, VaultCounts reserve, SyncRun? lastGood)
    {
        if (source.Items == 0)
        {
            return new CheckResult("Bitwarden hat keine Einträge geliefert. Die Reserve bleibt, wie sie ist.", []);
        }

        var questions = new List<string>();
        if (lastGood?.SourceItems is > 0 and var before && source.Items < before * ShrinkLimit)
        {
            questions.Add($"Bitwarden hat {N(source.Items)} Einträge, beim letzten Abgleich waren es {N(before)}. Ist das gewollt (z. B. aufgeräumt)? " +
                          "Sonst lass die Reserve, wie sie ist, und prüfe zuerst dein Bitwarden-Konto.");
        }

        if (lastGood is null)
        {
            if (reserve.Items > 0 || reserve.Folders > 0)
            {
                questions.Add($"Die Reserve enthält schon {N(reserve.Items)} Einträge und {N(reserve.Folders)} Ordner. Beim ersten Abgleich werden sie durch die von Bitwarden ersetzt.");
            }
        }
        else
        {
            var changes = new List<string>();
            if (reserve.Items != lastGood.ReserveItemsAfter) changes.Add($"{N(reserve.Items)} statt {N(lastGood.ReserveItemsAfter)} Einträge");
            if (reserve.Folders != lastGood.ReserveFoldersAfter) changes.Add($"{N(reserve.Folders)} statt {N(lastGood.ReserveFoldersAfter)} Ordner");
            if (reserve.LatestRevisionUtc is { } latest && lastGood.FinishedUtc is { } finished && latest > finished + ClockSlack)
            {
                changes.Add("zuletzt geändert am " + DateTime.SpecifyKind(latest, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm", De));
            }

            if (changes.Count > 0)
            {
                questions.Add("In der Reserve wurde seit dem letzten Abgleich etwas geändert (" + string.Join(", ", changes) + "). " +
                              "Übertrage diese Änderungen zuerst nach Bitwarden – der Abgleich würde sie überschreiben.");
            }
        }

        return new CheckResult(null, questions);
    }

    private static string N(int? n) => n?.ToString("N0", De) ?? "?";
}
