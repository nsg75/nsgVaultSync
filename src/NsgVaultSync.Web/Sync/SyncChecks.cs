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
    /// <param name="broken">A run after it that broke off while it replaced the reserve (<see cref="ReserveState.Broken"/>), else null.</param>
    public static CheckResult Evaluate(VaultCounts source, VaultCounts reserve, SyncRun? lastGood, SyncRun? broken = null)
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

        if (broken is not null)
        {
            // A broken run leaves the reserve empty as a rule, and then there is nothing to lose. What is in there now may be what it left, what
            // someone entered since, or another vault entered in the settings: the numbers cannot tell, so the person is asked. Only the very
            // state of the last good run needs no question.
            var asBefore = lastGood is not null && reserve.Items == lastGood.ReserveItemsAfter && reserve.Folders == lastGood.ReserveFoldersAfter
                && ChangedAfter(reserve, lastGood.FinishedUtc) is null;
            if (reserve.Items > 0 && !asBefore)
            {
                questions.Add($"Der letzte Abgleich ist abgebrochen, und in der Reserve {(reserve.Items == 1 ? "steht 1 Eintrag" : $"stehen {N(reserve.Items)} Einträge")}{(reserve.LatestRevisionUtc is { } latest ? $", {Changed(latest)}" : "")}. " +
                              "Hast du dort selbst etwas angelegt oder geändert, übertrage es zuerst nach Bitwarden – der Abgleich ersetzt alles.");
            }
        }
        else if (lastGood is null)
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
            if (ChangedAfter(reserve, lastGood.FinishedUtc) is { } changed) changes.Add(changed);

            if (changes.Count > 0)
            {
                questions.Add("In der Reserve wurde seit dem letzten Abgleich etwas geändert (" + string.Join(", ", changes) + "). " +
                              "Übertrage diese Änderungen zuerst nach Bitwarden – der Abgleich würde sie überschreiben.");
            }
        }

        return new CheckResult(null, questions);
    }

    /// <summary>"zuletzt geändert am …" when an entry of the reserve is newer than the end of that run, else null.</summary>
    private static string? ChangedAfter(VaultCounts reserve, DateTime? finished)
        => reserve.LatestRevisionUtc is { } latest && finished is { } end && latest > end + ClockSlack
            ? Changed(latest)
            : null;

    private static string Changed(DateTime latest)
        => "zuletzt geändert am " + DateTime.SpecifyKind(latest, DateTimeKind.Utc).ToLocalTime().ToString("dd.MM.yyyy HH:mm", De);

    private static string N(int? n) => n?.ToString("N0", De) ?? "?";
}
