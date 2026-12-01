using System.Globalization;
using MatPlatform;
using NsgVaultSync.Web.Services;

namespace NsgVaultSync.Web.Platform;

/// <summary>
/// nsgVaultSync's side of the sign-in through MatIdentity (MatPlatform): the person becomes a local user (by <c>sub</c>; an account with the same
/// address is linked only after its password) and is signed in with nsgVaultSync's own cookie and session. The back-channel logout ends those sessions.
/// </summary>
public sealed class NsgIdentityUsers(AccountService accounts) : IMatIdentityUsers, IMatIdentitySessions
{
    public async Task<MatIdentitySignInResult> SignInAsync(MatIdentityPerson person, HttpContext http, CancellationToken ct)
    {
        var (user, link) = await accounts.FindOrCreateExternalAsync(person.Subject, person.Email, person.Name, person.PreferredUserName, person.Role, ct);
        if (link is { } account) return MatIdentitySignInResult.LinkRequired(account.ToString(CultureInfo.InvariantCulture));
        if (user is null) return MatIdentitySignInResult.Refused("unknown");
        await accounts.SignInAsync(http, user, persistent: true, person.IdToken, person.SessionId);
        return MatIdentitySignInResult.Success();
    }

    public Task EndSessionsAsync(string? subject, string? sessionId, CancellationToken ct)
        => accounts.EndIdentitySessionsAsync(subject, sessionId, ct);
}
