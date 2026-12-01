using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Mail;
using MatPlatform;

namespace NsgVaultSync.Web.Services;

/// <summary>
/// Reaches the administrators outside the app: a notification of MatOS (capability <c>notify</c>: <c>MATOS_NOTIFY_URL</c>,
/// <c>MATOS_NOTIFY_TOKEN</c>) and a mail through MatSMTP (<c>MATSMTP_*</c>). Without these variables it does nothing, quietly.
/// </summary>
public sealed class Notifier(IConfiguration configuration, IHttpClientFactory http, AccountService accounts, MatPlatformSettings platform, ILogger<Notifier> logger)
{
    /// <summary>The dedupe key of the reminder: a second reminder goes into the open notification.</summary>
    public const string DueKey = "nsgvaultsync-due";

    private string? NotifyUrl => configuration["MATOS_NOTIFY_URL"] is { Length: > 0 } u ? u.TrimEnd('/') : null;
    private string? NotifyToken => configuration["MATOS_NOTIFY_TOKEN"] is { Length: > 0 } t ? t : null;

    /// <summary>The address of the page that starts a sync (the public address MatOS gives the app, else none).</summary>
    public string? SyncLink => platform.AppPublicUrl is { Length: > 0 } url ? url.TrimEnd('/') + "/Sync" : null;

    public bool CanNotify => NotifyUrl is not null && NotifyToken is not null;
    public bool CanMail => MatSmtpSettings.From(configuration).IsConfigured;

    public async Task SendReminderAsync(bool second, CancellationToken ct)
    {
        var title = second ? "Tresor-Abgleich noch offen" : "Tresor-Abgleich fällig";
        var text = second
            ? "Die Reserve deines Bitwarden-Tresors ist seit über einem Monat nicht abgeglichen. Öffne nsgVaultSync und gib dein Master-Passwort ein – es dauert etwa eine Minute."
            : "Zeit für den monatlichen Abgleich: Öffne nsgVaultSync und gib dein Master-Passwort ein. Die App bringt die Reserve in Vaultwarden auf den Stand von Bitwarden.";
        await NotifyAsync(title, text, second ? "warning" : "info", ct);
        await MailAsync(title, text, ct);
    }

    /// <summary>A test from the settings: does the reminder arrive? (Its own key, so it never merges with a real one.)</summary>
    public async Task SendTestAsync(CancellationToken ct)
    {
        const string title = "Test: Erinnerung von nsgVaultSync";
        const string text = "So kommt die monatliche Erinnerung an den Tresor-Abgleich bei dir an.";
        await NotifyAsync(title, text, "info", ct, key: "nsgvaultsync-test");
        await MailAsync(title, text, ct);
    }

    /// <summary>After a sync the open reminder is over.</summary>
    public async Task ResolveDueAsync(CancellationToken ct)
    {
        if (!CanNotify) return;
        using var client = Client();
        using var response = await client.PostAsJsonAsync(NotifyUrl + "/resolve", new { key = DueKey }, ct);
        if (!response.IsSuccessStatusCode) logger.LogWarning("MatOS did not take the resolve of the reminder: {Status}", (int)response.StatusCode);
    }

    private async Task NotifyAsync(string title, string text, string severity, CancellationToken ct, string key = DueKey)
    {
        if (!CanNotify)
        {
            logger.LogInformation("No notification: MatOS has not bound notify");
            return;
        }

        try
        {
            using var client = Client();
            using var response = await client.PostAsJsonAsync(NotifyUrl, new { title, text, severity, link = SyncLink, key, audience = "admins" }, ct);
            if (!response.IsSuccessStatusCode) logger.LogWarning("MatOS did not take the notification: {Status}", (int)response.StatusCode);
        }
        catch (HttpRequestException ex)
        {
            logger.LogWarning("MatOS could not be reached for the notification: {Error}", ex.Message);
        }
    }

    private async Task MailAsync(string subject, string text, CancellationToken ct)
    {
        var smtp = MatSmtpSettings.From(configuration);
        if (!smtp.IsConfigured)
        {
            logger.LogInformation("No mail: MatSMTP is not bound");
            return;
        }

        if (smtp.UseTls)
        {
            // System.Net.Mail knows STARTTLS only; MatSMTP inside the Docker network uses none or starttls.
            logger.LogWarning("No mail: MatSMTP asks for TLS from the first byte, which this app does not speak");
            return;
        }

        var recipients = await accounts.AdminEmailsAsync(ct);
        if (recipients.Count == 0)
        {
            logger.LogInformation("No mail: no administrator has an e-mail address");
            return;
        }

        var body = text + (SyncLink is { } link ? $"\n\n{link}" : "") + "\n\n– nsgVaultSync";
        using var client = new SmtpClient(smtp.Host, smtp.Port) { EnableSsl = smtp.UseStartTls, DeliveryMethod = SmtpDeliveryMethod.Network };
        if (smtp.HasCredentials) client.Credentials = new NetworkCredential(smtp.Username, smtp.Password);
        foreach (var to in recipients)
        {
            try
            {
                using var message = new MailMessage(smtp.FromAddress ?? "nsgvaultsync@localhost", to, subject, body);
                await client.SendMailAsync(message, ct);
            }
            catch (SmtpException ex)
            {
                logger.LogWarning("The reminder mail could not be sent: {Error}", ex.Message);
            }
        }
    }

    private HttpClient Client()
    {
        var client = http.CreateClient("notify");
        client.Timeout = TimeSpan.FromSeconds(15);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", NotifyToken);
        return client;
    }
}
