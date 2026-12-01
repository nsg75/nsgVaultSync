using MatPlatform;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using NsgVaultSync.Web.Services;

namespace NsgVaultSync.Web.Pages.Account;

/// <summary>Ends the session here and, for a sign-in through MatIdentity, there too (with the ID token, so MatIdentity asks nothing).</summary>
public sealed class LogoutModel(AccountService accounts) : PageModel
{
    public async Task<IActionResult> OnGetAsync()
    {
        var idToken = await accounts.SignOutAsync(HttpContext);
        return string.IsNullOrEmpty(idToken)
            ? RedirectToPage("/Account/Login", new { signedOut = true })
            : MatIdentitySignIn.SignOutAtIdentity(HttpContext, idToken);
    }
}
