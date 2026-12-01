namespace NsgVaultSync.Web.Vault;

/// <summary>How many entries and folders a vault has (the personal vault: no entries of an organization, nothing in the trash), and when the last one changed.</summary>
public sealed record VaultCounts(int Items, int Folders, DateTime? LatestRevisionUtc);

/// <summary>Something a vault or the CLI answered that ends the run; the message is meant for the page (German) and never holds a secret.</summary>
public sealed class VaultException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// One vault as nsgVaultSync uses it: Bitwarden (the source) or the Vaultwarden of the reserve. The implementation is the Bitwarden CLI
/// (<see cref="BwCliClient"/>); the tests use one of their own. The order is: <see cref="LoginAsync"/>, <see cref="UnlockAsync"/>, then the
/// rest, and <see cref="LogoutAsync"/> at the end in any case.
/// </summary>
public interface IVaultClient : IAsyncDisposable
{
    /// <summary>Signs in at <paramref name="server"/> with a personal API key; answers the e-mail address of the account.</summary>
    Task<string?> LoginAsync(string server, string clientId, string clientSecret, CancellationToken ct);

    /// <summary>Opens the vault with the master password (held for this call only).</summary>
    Task UnlockAsync(string masterPassword, CancellationToken ct);

    /// <summary>Fetches the vault from the server.</summary>
    Task SyncAsync(CancellationToken ct);

    Task<VaultCounts> CountAsync(CancellationToken ct);

    /// <summary>The personal vault as Bitwarden JSON, not encrypted (only ever into the folder in memory).</summary>
    Task ExportJsonAsync(string path, CancellationToken ct);

    /// <summary>The personal vault as Bitwarden JSON protected by <paramref name="password"/> (importable into any account).</summary>
    Task ExportEncryptedAsync(string path, string password, CancellationToken ct);

    /// <summary>Deletes every entry (for good, not into the trash) and every folder; answers how many entries there were.</summary>
    Task<int> DeleteAllAsync(IProgress<string>? progress, CancellationToken ct);

    /// <summary>Imports a Bitwarden JSON file into the personal vault.</summary>
    Task ImportJsonAsync(string path, CancellationToken ct);

    /// <summary>Locks the vault and signs out (the profile forgets the vault, keeps its device).</summary>
    Task LogoutAsync(CancellationToken ct);
}

public interface IVaultClientFactory
{
    /// <summary>A client with its own profile (<c>bitwarden</c>, <c>reserve</c>): the two never share a login.</summary>
    IVaultClient Create(string profile);
}
