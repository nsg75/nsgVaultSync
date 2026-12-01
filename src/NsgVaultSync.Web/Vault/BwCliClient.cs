using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using NsgVaultSync.Web.Infrastructure;

namespace NsgVaultSync.Web.Vault;

public sealed class BwCliClientFactory(AppPaths paths, ILoggerFactory loggers) : IVaultClientFactory
{
    public IVaultClient Create(string profile) => new BwCliClient(paths.BwExecutable, paths.CliProfile(profile), loggers.CreateLogger<BwCliClient>());
}

/// <summary>
/// A vault through the official Bitwarden CLI (<c>bw</c>), one process per command. Each profile has its own data folder
/// (<c>BITWARDENCLI_APPDATA_DIR</c>), so the logins of Bitwarden and of the reserve never mix. Secrets go to the CLI in environment
/// variables, never as arguments – with one exception the CLI leaves no choice about: the password of the encrypted export. Nothing of a
/// secret or of the content of a vault is logged.
/// </summary>
public sealed class BwCliClient(string executable, string profileDirectory, ILogger<BwCliClient> logger) : IVaultClient
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LongTimeout = TimeSpan.FromMinutes(10);
    private string? _session;

    public async Task<string?> LoginAsync(string server, string clientId, string clientSecret, CancellationToken ct)
    {
        Directory.CreateDirectory(profileDirectory);
        // A login left over from a run that broke off: out first, else the CLI refuses another server.
        var status = await StatusAsync(ct);
        if (status.Status != "unauthenticated") await RunAsync(["logout"], null, DefaultTimeout, ct, allowFailure: true);
        if (!string.Equals(status.ServerUrl?.TrimEnd('/'), server.TrimEnd('/'), StringComparison.OrdinalIgnoreCase))
        {
            await RunAsync(["config", "server", server.TrimEnd('/')], null, DefaultTimeout, ct);
        }

        await RunAsync(["login", "--apikey"], new() { ["BW_CLIENTID"] = clientId.Trim(), ["BW_CLIENTSECRET"] = clientSecret.Trim() }, DefaultTimeout, ct);
        return (await StatusAsync(ct)).UserEmail;
    }

    public async Task UnlockAsync(string masterPassword, CancellationToken ct)
    {
        var output = await RunAsync(["unlock", "--passwordenv", "NSGVS_MASTER", "--raw"], new() { ["NSGVS_MASTER"] = masterPassword }, DefaultTimeout, ct);
        _session = output.Trim();
        if (_session.Length == 0) throw new VaultException("Der Tresor ließ sich nicht entsperren.");
    }

    public Task SyncAsync(CancellationToken ct) => RunAsync(["sync"], null, LongTimeout, ct);

    public async Task<VaultCounts> CountAsync(CancellationToken ct)
    {
        using var items = ParseOutput(await RunAsync(["list", "items"], null, LongTimeout, ct));
        using var folders = ParseOutput(await RunAsync(["list", "folders"], null, DefaultTimeout, ct));
        var count = 0;
        DateTime? latest = null;
        foreach (var item in items.RootElement.EnumerateArray())
        {
            if (!IsPersonal(item)) continue;
            count++;
            if (Revision(item) is { } r && (latest is null || r > latest)) latest = r;
        }

        var folderCount = 0;
        foreach (var folder in folders.RootElement.EnumerateArray())
        {
            // "No Folder" is in the list with the id null or "" (depending on the version of the CLI).
            if (Text(folder, "id") is { Length: > 0 })
            {
                folderCount++;
                if (Revision(folder) is { } r && (latest is null || r > latest)) latest = r;
            }
        }

        return new VaultCounts(count, folderCount, latest);
    }

    public async Task ExportJsonAsync(string path, CancellationToken ct)
    {
        await RunAsync(["export", "--format", "json", "--output", path], null, LongTimeout, ct);
        if (!File.Exists(path)) throw new VaultException("Die CLI hat keine Exportdatei geschrieben.");
    }

    public async Task ExportEncryptedAsync(string path, string password, CancellationToken ct)
    {
        await RunAsync(["export", "--format", "encrypted_json", "--password", password, "--output", path], null, LongTimeout, ct, secretArguments: true);
        if (!File.Exists(path)) throw new VaultException("Die CLI hat keine Sicherungsdatei geschrieben.");
        // An encrypted export says so in its first lines; a plain one must never end up in the archive.
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(path, ct));
        if (!doc.RootElement.TryGetProperty("encrypted", out var encrypted) || encrypted.ValueKind != JsonValueKind.True)
        {
            File.Delete(path);
            throw new VaultException("Die Sicherung war nicht verschlüsselt und wurde verworfen.");
        }
    }

    /// <summary>
    /// The CLI deletes one entry per process (a second each); <c>bw serve</c> keeps one process and takes the deletes over HTTP on
    /// 127.0.0.1 inside the container. The entries go for good (<c>permanent</c>); whatever is still in the trash afterwards goes too.
    /// </summary>
    public async Task<int> DeleteAllAsync(IProgress<string>? progress, CancellationToken ct)
    {
        var itemIds = await IdsAsync(["list", "items"], personalOnly: true, ct);
        var trashIds = await IdsAsync(["list", "items", "--trash"], personalOnly: true, ct);
        var folderIds = await IdsAsync(["list", "folders"], personalOnly: false, ct);
        if (itemIds.Count + trashIds.Count + folderIds.Count == 0) return 0;

        var port = FreePort();
        using var serve = Start(["serve", "--hostname", "127.0.0.1", "--port", port.ToString(CultureInfo.InvariantCulture)], null);
        // Its output is read and dropped, so a full pipe never stops it.
        serve.BeginOutputReadLine();
        serve.BeginErrorReadLine();
        try
        {
            using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(60) };
            await WaitForServeAsync(http, serve, ct);
            var done = 0;
            foreach (var id in itemIds.Concat(trashIds).Distinct())
            {
                await DeleteAsync(http, $"object/item/{Uri.EscapeDataString(id)}?permanent=true", ct);
                if (++done % 25 == 0) progress?.Report($"{done} von {itemIds.Count} Einträgen gelöscht");
            }

            foreach (var id in folderIds) await DeleteAsync(http, $"object/folder/{Uri.EscapeDataString(id)}", ct);
        }
        finally
        {
            Stop(serve);
        }

        // Anything the server only moved into the trash goes for good, one by one.
        foreach (var id in await IdsAsync(["list", "items", "--trash"], personalOnly: true, ct))
        {
            await RunAsync(["delete", "item", id, "--permanent"], null, DefaultTimeout, ct);
        }

        return itemIds.Count;
    }

    public Task ImportJsonAsync(string path, CancellationToken ct) => RunAsync(["import", "bitwardenjson", path], null, LongTimeout, ct);

    public async Task LogoutAsync(CancellationToken ct)
    {
        _session = null;
        if (!Directory.Exists(profileDirectory)) return;
        await RunAsync(["lock"], null, DefaultTimeout, ct, allowFailure: true);
        await RunAsync(["logout"], null, DefaultTimeout, ct, allowFailure: true);
    }

    public ValueTask DisposeAsync()
    {
        _session = null;
        return ValueTask.CompletedTask;
    }

    private sealed record CliStatus(string Status, string? ServerUrl, string? UserEmail);

    private async Task<CliStatus> StatusAsync(CancellationToken ct)
    {
        var output = await RunAsync(["status"], null, DefaultTimeout, ct);
        using var doc = ParseOutput(output);
        var root = doc.RootElement;
        return new CliStatus(Text(root, "status") ?? "unauthenticated", Text(root, "serverUrl"), Text(root, "userEmail"));
    }

    private async Task<List<string>> IdsAsync(string[] command, bool personalOnly, CancellationToken ct)
    {
        using var doc = ParseOutput(await RunAsync(command, null, LongTimeout, ct));
        return doc.RootElement.EnumerateArray()
            .Where(e => !personalOnly || IsPersonal(e, includeTrash: true))
            .Select(e => Text(e, "id"))
            .OfType<string>()
            .Where(id => id.Length > 0)
            .ToList();
    }

    private static async Task DeleteAsync(HttpClient http, string path, CancellationToken ct)
    {
        using var response = await http.DeleteAsync(path, ct);
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(ct);
        throw new VaultException("Ein Eintrag der Reserve ließ sich nicht löschen: " + Shorten(Message(body) ?? response.ReasonPhrase ?? "?"));
    }

    private static async Task WaitForServeAsync(HttpClient http, Process serve, CancellationToken ct)
    {
        var until = DateTime.UtcNow.AddSeconds(45);
        while (DateTime.UtcNow < until)
        {
            if (serve.HasExited) throw new VaultException("Die CLI ließ sich nicht im Dienstmodus starten.");
            try
            {
                using var response = await http.GetAsync("status", ct);
                if (response.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException)
            {
                // not listening yet
            }

            await Task.Delay(300, ct);
        }

        throw new VaultException("Die CLI hat im Dienstmodus nicht geantwortet.");
    }

    /// <summary>
    /// The JSON of a command's output. The CLI sometimes writes notes of its own (a migration, "Saved setting") before or after it, so only
    /// the part from the first line that starts a JSON value to the end of that value is read.
    /// </summary>
    internal static JsonDocument ParseOutput(string output)
    {
        foreach (var line in output.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.Length == 0 || (trimmed[0] != '[' && trimmed[0] != '{')) continue;
            var start = output.IndexOf(trimmed, StringComparison.Ordinal);
            try
            {
                var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(output[start..]), new JsonReaderOptions { AllowTrailingCommas = false });
                return JsonDocument.ParseValue(ref reader);
            }
            catch (JsonException)
            {
                // not JSON after all: the next line
            }
        }

        throw new VaultException("Die Bitwarden-CLI hat keine lesbare Antwort gegeben.");
    }

    private static bool IsPersonal(JsonElement item, bool includeTrash = false)
        => (!item.TryGetProperty("organizationId", out var org) || org.ValueKind == JsonValueKind.Null)
           && (includeTrash || !item.TryGetProperty("deletedDate", out var deleted) || deleted.ValueKind == JsonValueKind.Null);

    private static DateTime? Revision(JsonElement e)
        => Text(e, "revisionDate") is { } s && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var d)
            ? d
            : null;

    private static string? Text(JsonElement e, string name)
        => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string? Message(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return Text(doc.RootElement, "message");
        }
        catch (JsonException)
        {
            return body;
        }
    }

    /// <summary>Runs one command of the CLI and answers its output; a failure becomes a <see cref="VaultException"/> in words for the page.</summary>
    private async Task<string> RunAsync(string[] arguments, Dictionary<string, string>? environment, TimeSpan timeout, CancellationToken ct,
        bool allowFailure = false, bool secretArguments = false)
    {
        using var process = Start(arguments, environment);
        var stdout = process.StandardOutput.ReadToEndAsync(ct);
        var stderr = process.StandardError.ReadToEndAsync(ct);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            Stop(process);
            if (ct.IsCancellationRequested) throw;
            throw new VaultException($"Die CLI hat bei „{arguments[0]}“ nicht rechtzeitig geantwortet.");
        }

        var output = await stdout;
        var error = await stderr;
        // The command (never its arguments when they hold a secret) and the exit code; never the output, which may hold the vault.
        logger.LogDebug("bw {Command} exited with {Code}", secretArguments ? arguments[0] : string.Join(' ', arguments.Take(2)), process.ExitCode);
        if (process.ExitCode == 0 || allowFailure) return output;
        throw new VaultException(BwErrors.Explain(arguments[0], error.Length > 0 ? error : output));
    }

    private Process Start(string[] arguments, Dictionary<string, string>? environment)
    {
        var info = new ProcessStartInfo(executable)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);

        // Only what the CLI needs: no variable of the app (MatSMTP, MatIdentity, API key of MatOS) goes to it.
        info.Environment.Clear();
        foreach (var name in new[] { "PATH", "HOME", "TMPDIR", "TEMP", "TMP", "SystemRoot", "USERPROFILE", "APPDATA", "LANG", "TZ", "NODE_EXTRA_CA_CERTS" })
        {
            if (Environment.GetEnvironmentVariable(name) is { } value) info.Environment[name] = value;
        }

        info.Environment["BITWARDENCLI_APPDATA_DIR"] = profileDirectory;
        info.Environment["BW_NOINTERACTION"] = "true";
        if (_session is not null) info.Environment["BW_SESSION"] = _session;
        if (environment is not null)
        {
            foreach (var (name, value) in environment) info.Environment[name] = value;
        }

        try
        {
            var process = Process.Start(info) ?? throw new VaultException("Die Bitwarden-CLI ließ sich nicht starten.");
            process.StandardInput.Close();
            return process;
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new VaultException($"Die Bitwarden-CLI ({executable}) fehlt oder ließ sich nicht starten.", ex);
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // already gone
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string Shorten(string s) => s.Length <= 200 ? s : s[..200] + "…";
}

/// <summary>What the CLI says when something fails, in words for the page. Only the first line, never more than 300 characters.</summary>
public static class BwErrors
{
    public static string Explain(string command, string message)
    {
        var text = message.Trim();
        var first = text.Split('\n', 2)[0].Trim();
        if (first.Length > 300) first = first[..300] + "…";

        if (Contains(text, "client_id or client_secret", "invalid_client")) return "Der API-Schlüssel stimmt nicht (client_id oder client_secret).";
        if (Contains(text, "Invalid master password")
            || (command == "unlock" && Contains(text, "decryption operation failed", "master_key", "MasterKey")))
        {
            return "Das Master-Passwort stimmt nicht.";
        }
        if (Contains(text, "Two-step", "two-step", "TwoFactor")) return "Der Server verlangt eine Zwei-Faktor-Bestätigung. Mit dem API-Schlüssel sollte das nicht nötig sein – prüfe, ob client_id und client_secret zum Konto gehören.";
        if (Contains(text, "new device", "New device")) return "Der Server verlangt die Bestätigung eines neuen Geräts. Mit dem API-Schlüssel sollte das nicht nötig sein.";
        if (Contains(text, "ECONNREFUSED", "ENOTFOUND", "EAI_AGAIN", "fetch failed", "ETIMEDOUT", "certificate", "self-signed", "self signed"))
            return $"Der Server ist nicht erreichbar ({first}).";
        if (Contains(text, "You are not logged in", "Vault is locked")) return "Die Anmeldung der CLI ist verloren gegangen.";
        return $"Die Bitwarden-CLI meldet bei „{command}“: {first}";
    }

    private static bool Contains(string text, params string[] parts) => parts.Any(p => text.Contains(p, StringComparison.OrdinalIgnoreCase));
}
