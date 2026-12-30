using NsgVaultSync.Web.Vault;

namespace NsgVaultSync.Tests;

/// <summary>A vault in memory with the behaviour of the CLI that the flow relies on, and a record of what was done to it.</summary>
public sealed class FakeVault
{
    public string Password { get; set; } = "correct horse";
    public string ClientId { get; set; } = "user.test";
    public string Email { get; set; } = "test@example.com";
    public int Items { get; set; }
    public int Folders { get; set; }
    public DateTime? LatestRevisionUtc { get; set; }
    public bool LoggedIn { get; set; }
    public bool Unlocked { get; set; }
    public int Logouts { get; set; }
    public int DeleteAllCalls { get; set; }
    public string? ImportedFrom { get; set; }
    /// <summary>Throw at this step: login, unlock, export, delete, import; "stop": the app is stopped during the import.</summary>
    public string? FailAt { get; set; }
    /// <summary>The reserve keeps this many fewer entries on import (a partial import).</summary>
    public int ImportShortfall { get; set; }
    /// <summary>Runs in the middle of an import: what the app says about the reserve just then.</summary>
    public Action? OnImport { get; set; }
    public List<string> EncryptedExportPasswords { get; } = [];
    public List<string> Calls { get; } = [];

    /// <summary>What a plain export writes, so the import of the other vault can read it back.</summary>
    public const string ExportMarker = "FAKE-EXPORT";
}

public sealed class FakeVaultFactory(FakeVault source, FakeVault reserve) : IVaultClientFactory
{
    public IVaultClient Create(string profile) => new FakeVaultClient(profile == "bitwarden" ? source : reserve);
}

public sealed class FakeVaultClient(FakeVault vault) : IVaultClient
{
    private Action? OnImport => vault.OnImport;

    public Task<string?> LoginAsync(string server, string clientId, string clientSecret, CancellationToken ct)
    {
        vault.Calls.Add("login");
        if (vault.FailAt == "login" || clientId != vault.ClientId) throw new VaultException("Der API-Schlüssel stimmt nicht (client_id oder client_secret).");
        vault.LoggedIn = true;
        return Task.FromResult<string?>(vault.Email);
    }

    public Task UnlockAsync(string masterPassword, CancellationToken ct)
    {
        vault.Calls.Add("unlock");
        if (vault.FailAt == "unlock" || masterPassword != vault.Password) throw new VaultException("Das Master-Passwort stimmt nicht.");
        vault.Unlocked = true;
        return Task.CompletedTask;
    }

    public Task SyncAsync(CancellationToken ct)
    {
        vault.Calls.Add("sync");
        return Task.CompletedTask;
    }

    public Task<VaultCounts> CountAsync(CancellationToken ct) => Task.FromResult(new VaultCounts(vault.Items, vault.Folders, vault.LatestRevisionUtc));

    public async Task ExportJsonAsync(string path, CancellationToken ct)
    {
        vault.Calls.Add("export");
        if (vault.FailAt == "export") throw new VaultException("Export fehlgeschlagen.");
        await File.WriteAllTextAsync(path, $"{FakeVault.ExportMarker} {vault.Items} {vault.Folders}", ct);
    }

    public async Task ExportEncryptedAsync(string path, string password, CancellationToken ct)
    {
        vault.Calls.Add("export-encrypted");
        vault.EncryptedExportPasswords.Add(password);
        await File.WriteAllTextAsync(path, "{\"encrypted\": true}", ct);
    }

    public Task<int> DeleteAllAsync(IProgress<string>? progress, CancellationToken ct)
    {
        vault.Calls.Add("delete");
        vault.DeleteAllCalls++;
        if (vault.FailAt == "delete") throw new VaultException("Löschen fehlgeschlagen.");
        var count = vault.Items;
        vault.Items = 0;
        vault.Folders = 0;
        return Task.FromResult(count);
    }

    public async Task ImportJsonAsync(string path, CancellationToken ct)
    {
        vault.Calls.Add("import");
        if (vault.FailAt == "import") throw new VaultException("Import fehlgeschlagen.");
        if (vault.FailAt == "stop") throw new OperationCanceledException();
        OnImport?.Invoke();
        var parts = (await File.ReadAllTextAsync(path, ct)).Split(' ');
        vault.ImportedFrom = path;
        vault.Items = int.Parse(parts[1]) - vault.ImportShortfall;
        vault.Folders = int.Parse(parts[2]);
        vault.LatestRevisionUtc = DateTime.UtcNow;
    }

    public Task LogoutAsync(CancellationToken ct)
    {
        vault.Calls.Add("logout");
        vault.Logouts++;
        vault.LoggedIn = false;
        vault.Unlocked = false;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
