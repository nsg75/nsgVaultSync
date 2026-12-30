namespace NsgVaultSync.Web.Data;

/// <summary>A person who may sign in. Only administrators use nsgVaultSync; anyone else is let in by MatIdentity but sees "Kein Zugriff".</summary>
public sealed class User
{
    public int Id { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? Email { get; set; }
    /// <summary>Null: no local password (signs in through MatIdentity only).</summary>
    public string? PasswordHash { get; set; }
    /// <summary>The <c>sub</c> of MatIdentity once the account is linked.</summary>
    public string? ExternalSubject { get; set; }
    public string Role { get; set; } = Roles.User;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
}

public static class Roles
{
    public const string Admin = "Admin";
    public const string User = "User";
}

/// <summary>A sign-in. The cookie names it; a session that ended (sign-out, back-channel logout of MatIdentity) signs the next request out.</summary>
public sealed class UserSession
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public int UserId { get; set; }
    public User? User { get; set; }
    /// <summary>The claim <c>sid</c> of MatIdentity's ID token, for the back-channel logout.</summary>
    public string? IdentitySessionId { get; set; }
    /// <summary>The ID token of the sign-in, sent as <c>id_token_hint</c> when signing out at MatIdentity.</summary>
    public string? IdToken { get; set; }
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    public DateTime ExpiresUtc { get; set; }
    public DateTime? EndedUtc { get; set; }
}

/// <summary>
/// The settings (one row): where the two vaults are and the API keys that sign in to them, and the reminder. The secrets of the API keys
/// are stored encrypted (ASP.NET Data Protection); the master password is never stored.
/// </summary>
public sealed class SyncSettings
{
    public int Id { get; set; } = 1;
    /// <summary>The address of Bitwarden: https://vault.bitwarden.com, https://vault.bitwarden.eu or a server of one's own.</summary>
    public string BitwardenServer { get; set; } = VaultServers.BitwardenCom;
    public string? BitwardenClientId { get; set; }
    /// <summary>Encrypted.</summary>
    public string? BitwardenClientSecret { get; set; }
    /// <summary>The address of the Vaultwarden that keeps the reserve (https://vaultwarden.example.com).</summary>
    public string? ReserveServer { get; set; }
    public string? ReserveClientId { get; set; }
    /// <summary>Encrypted.</summary>
    public string? ReserveClientSecret { get; set; }
    /// <summary>The day of the month the reminder comes (1 to 28), at 9:00.</summary>
    public int ReminderDay { get; set; } = 1;
    /// <summary>How many archived exports stay.</summary>
    public int ArchiveKeep { get; set; } = 12;
    /// <summary>The due date (local) the first reminder went out for; the second, a week later.</summary>
    public DateTime? FirstReminderFor { get; set; }
    public DateTime? SecondReminderFor { get; set; }
    public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

    public bool IsComplete => !string.IsNullOrWhiteSpace(BitwardenServer) && !string.IsNullOrWhiteSpace(BitwardenClientId)
        && !string.IsNullOrWhiteSpace(BitwardenClientSecret) && !string.IsNullOrWhiteSpace(ReserveServer)
        && !string.IsNullOrWhiteSpace(ReserveClientId) && !string.IsNullOrWhiteSpace(ReserveClientSecret);
}

public static class VaultServers
{
    public const string BitwardenCom = "https://vault.bitwarden.com";
    public const string BitwardenEu = "https://vault.bitwarden.eu";
}

public enum SyncOutcome
{
    Running = 0,
    /// <summary>The reserve is the same as Bitwarden.</summary>
    Succeeded = 1,
    /// <summary>Something went wrong; the reserve may be empty or half filled when it went wrong after it was cleared.</summary>
    Failed = 2,
    /// <summary>A check stopped it before the reserve was touched: it needs a "go ahead anyway".</summary>
    Stopped = 3,
    /// <summary>Done, but the reserve does not have as many entries as Bitwarden.</summary>
    Warning = 4,
}

/// <summary>One run of the sync: when, by whom, the numbers and the result. Never anything of the content of a vault.</summary>
public sealed class SyncRun
{
    public int Id { get; set; }
    public DateTime StartedUtc { get; set; } = DateTime.UtcNow;
    public DateTime? FinishedUtc { get; set; }
    public SyncOutcome Outcome { get; set; } = SyncOutcome.Running;
    /// <summary>What happened, in words for the page (German).</summary>
    public string? Message { get; set; }
    public string StartedBy { get; set; } = string.Empty;
    /// <summary>Started with "go ahead anyway" after a check had stopped the run before.</summary>
    public bool Forced { get; set; }
    /// <summary>
    /// Set just before the reserve is cleared: from then on it holds what this run makes of it. When such a run does not get through, the
    /// reserve is incomplete until the next one does (<see cref="Sync.ReserveState"/>).
    /// </summary>
    public bool ReserveTouched { get; set; }
    public int? SourceItems { get; set; }
    public int? SourceFolders { get; set; }
    public int? ReserveItemsBefore { get; set; }
    public int? ReserveFoldersBefore { get; set; }
    public int? ReserveItemsAfter { get; set; }
    public int? ReserveFoldersAfter { get; set; }
    /// <summary>The file name of the archived export of this run.</summary>
    public string? ArchiveFile { get; set; }
}
