using System.Globalization;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;

namespace NsgVaultSync.Web.Infrastructure;

/// <summary>The icon sprite of MatUi (wwwroot/matui/matui-icons.svg), read once and put into every page inline, as MatUi asks.</summary>
public sealed class IconSprite(IWebHostEnvironment env)
{
    private readonly Lazy<HtmlString> _sprite = new(() =>
        new HtmlString(File.ReadAllText(Path.Combine(env.WebRootPath, "matui", "matui-icons.svg"))));

    public HtmlString Html => _sprite.Value;
}

/// <summary>Small helpers for the markup of MatUi and the numbers of the pages (German).</summary>
public static class Ui
{
    public static readonly CultureInfo De = CultureInfo.GetCultureInfo("de-DE");

    public static HtmlString Icon(string name, string? cssClass = null)
        => new($"<svg class=\"mat-icon{(cssClass is null ? "" : " " + cssClass)}\" aria-hidden=\"true\"><use href=\"#mat-i-{HtmlEncoder.Default.Encode(name)}\"></use></svg>");

    public static string Duration(double seconds)
        => seconds < 60 ? seconds.ToString("0.0", De) + " s" : TimeSpan.FromSeconds(seconds).ToString(seconds < 3600 ? @"m\:ss" : @"h\:mm\:ss", De) + " min";

    public static string Date(DateTime? value) => value?.ToString("dd.MM.yyyy HH:mm", De) ?? "–";

    public static string Bytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", De) + " KB",
        _ => (bytes / 1024.0 / 1024.0).ToString("0.#", De) + " MB",
    };

    /// <summary>A time in the time zone of the app (TZ, Europe/Berlin in the container).</summary>
    public static string Local(DateTime? utc) => utc is { } u ? Date(DateTime.SpecifyKind(u, DateTimeKind.Utc).ToLocalTime()) : "–";

    public static string Number(int? value) => value?.ToString("N0", De) ?? "–";

    /// <summary>"heute", "gestern", "vor 12 Tagen".</summary>
    public static string Ago(DateTime? utc)
    {
        if (utc is null) return "noch nie";
        var days = (DateTime.Now.Date - DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc).ToLocalTime().Date).Days;
        return days switch { <= 0 => "heute", 1 => "gestern", _ => $"vor {days} Tagen" };
    }

    /// <summary>The result of a run as a small pill.</summary>
    public static HtmlString Outcome(Data.SyncOutcome outcome)
    {
        var (icon, css, text) = outcome switch
        {
            Data.SyncOutcome.Succeeded => ("check-circle", "mat-pill--ok", "Abgeglichen"),
            Data.SyncOutcome.Warning => ("alert", "mat-pill--warn", "Mit Abweichung"),
            Data.SyncOutcome.Stopped => ("pause", "mat-pill--info", "Angehalten"),
            Data.SyncOutcome.Running => ("refresh", "mat-pill--busy", "Läuft"),
            _ => ("x-circle", "mat-pill--error", "Fehlgeschlagen"),
        };
        return new HtmlString($"<span class=\"mat-pill {css}\">{Icon(icon)}{HtmlEncoder.Default.Encode(text)}</span>");
    }
}
