using System.Diagnostics;
using System.Reflection;
using MatPlatform;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Infrastructure;
using NsgVaultSync.Web.Sync;

namespace NsgVaultSync.Web.Platform;

/// <summary>
/// nsgVaultSync as the Mat apps describe themselves (MatDesign docs/PLATFORM.md): the MatApiDefinition at <c>/api</c> with the tiles MatOS
/// shows, the health of the app, the sign-in through MatIdentity, the mail through MatSMTP and the notifications of MatOS.
/// </summary>
public sealed class SyncPlatform(AppDbContext db, AppPaths paths, SyncCoordinator coordinator) : IMatPlatformState, IMatPlatformHealth
{
    public const string AppId = "nsgvaultsync";
    public const string Accent = "#1d4ed8";

    /// <summary>More days since the last sync than this colour the tile.</summary>
    public const int OverdueDays = 35;

    public static string Version
        => typeof(SyncPlatform).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
           ?? typeof(SyncPlatform).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static void Describe(MatPlatformBuilder o)
    {
        o.App(AppId, "nsgVaultSync", o.T("Hält eine Reserve des Bitwarden-Tresors in Vaultwarden aktuell.", "Keeps a reserve of the Bitwarden vault in Vaultwarden."),
            Version, "/icon.svg", Accent);
        o.Tile("days", o.T("Letzter Abgleich", "Last sync"), icon: "refresh", unit: o.T("Tage", "days"));
        o.Tile("items", o.T("Einträge in der Reserve", "Entries in the reserve"), icon: "lock");
        o.LinkAction("sync", o.T("Jetzt abgleichen", "Sync now"), "refresh", "/Sync");
        o.Page("overview", o.T("Übersicht", "Overview"), "dashboard",
            MatSection.Tiles("days", "items"),
            MatSection.Actions("sync"));
        o.Role("admin", o.T("Administrator", "Administrator"));
        o.Consumes("identity.oidc", optional: true, label: o.T("Anmeldung", "Sign-in"));
        o.Consumes("mail.smtp", optional: true, label: o.T("Erinnerung per Mail", "Reminder by mail"));
        o.Consumes("notify", optional: true, label: o.T("Erinnerung in MatOS", "Reminder in MatOS"));
        o.Launcher(AppId, "nsgVaultSync", "/icon.svg", "/");
        o.QuickAction(AppId, o.T("Jetzt abgleichen", "Sync now"), "refresh", "/Sync");
    }

    public async Task<IReadOnlyDictionary<string, MatStateValue>> GetStateAsync(MatPlatformCall call, CancellationToken ct)
    {
        var reserve = await ReserveState.ReadAsync(db, coordinator.Current?.RunId, ct);
        // The number of a run before is no longer true once another one began to clear the reserve and did not get through.
        var items = reserve.Filling ? new MatStateValue(null, "info", call.T("wird gefüllt", "being filled"))
            : reserve.Incomplete ? new MatStateValue(null, "warn", call.T("unvollständig", "incomplete"))
            : new MatStateValue(reserve.LastGood?.ReserveItemsAfter);
        if (reserve.LastGood is not { FinishedUtc: { } finished } last)
        {
            return new Dictionary<string, MatStateValue>
            {
                ["days"] = new(null, "warn", call.T("noch nie", "never")),
                ["items"] = items,
            };
        }

        var days = (int)(DateTime.UtcNow - finished).TotalDays;
        return new Dictionary<string, MatStateValue>
        {
            ["days"] = new(days, days > OverdueDays || reserve is { Incomplete: true, Filling: false } ? "warn" : last.Outcome == SyncOutcome.Warning ? "info" : null),
            ["items"] = items,
        };
    }

    public async Task<IReadOnlyList<MatHealthCheck>> CheckHealthAsync(MatPlatformCall call, CancellationToken ct)
    {
        var checks = new List<MatHealthCheck>();
        try
        {
            var probe = Path.Combine(paths.DataRoot, ".health");
            await File.WriteAllTextAsync(probe, "ok", ct);
            File.Delete(probe);
            checks.Add(new MatHealthCheck("data", "ok"));
        }
        catch (Exception ex)
        {
            checks.Add(new MatHealthCheck("data", "down", call.T("Der Datenordner ist nicht beschreibbar: ", "The data folder is not writable: ") + ex.Message));
        }

        checks.Add(await CliCheckAsync(call, ct));
        return checks;
    }

    private async Task<MatHealthCheck> CliCheckAsync(MatPlatformCall call, CancellationToken ct)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(paths.BwExecutable, "--version")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                Environment = { ["BITWARDENCLI_APPDATA_DIR"] = paths.CliProfile("health") },
            });
            if (process is null) return new MatHealthCheck("cli", "down", call.T("Die Bitwarden-CLI fehlt.", "The Bitwarden CLI is missing."));
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromSeconds(20));
            var version = (await process.StandardOutput.ReadToEndAsync(limit.Token)).Trim();
            await process.WaitForExitAsync(limit.Token);
            return process.ExitCode == 0
                ? new MatHealthCheck("cli", "ok", "Bitwarden CLI " + version)
                : new MatHealthCheck("cli", "down", call.T("Die Bitwarden-CLI antwortet nicht.", "The Bitwarden CLI does not answer."));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or OperationCanceledException or InvalidOperationException)
        {
            return new MatHealthCheck("cli", "down", call.T("Die Bitwarden-CLI fehlt: ", "The Bitwarden CLI is missing: ") + ex.Message);
        }
    }
}
