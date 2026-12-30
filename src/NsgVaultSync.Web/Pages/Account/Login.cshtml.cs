using System.Globalization;
using MatPlatform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;
using NsgVaultSync.Web.Services;

namespace NsgVaultSync.Web.Pages.Account;

/// <summary>
/// The sign-in: with MatIdentity on it goes straight there (no click), unless <c>?local=1</c>, <c>?signedOut=1</c> or <c>?ssoError=1</c>;
/// the local form stays the way in when MatIdentity is down. An account whose address MatIdentity names is linked after its password.
/// </summary>
[Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("guard")]
public sealed class LoginModel(AccountService accounts, MatPlatformSettings platform, ILogger<LoginModel> logger) : PageModel
{
    [BindProperty(SupportsGet = true)] public string? ReturnUrl { get; set; }
    public bool Local { get; private set; }
    public bool SignedOut { get; private set; }
    public bool SsoError { get; private set; }
    [BindProperty] public string UserName { get; set; } = string.Empty;
    [BindProperty] public string Password { get; set; } = string.Empty;
    [BindProperty] public bool RememberMe { get; set; }

    public bool IdentityEnabled => platform.IdentityEnabled;
    public MatIdentityPendingLink? PendingLink { get; private set; }
    public bool ShowLocalForm => !IdentityEnabled || Local || SsoError || PendingLink is not null;
    public string IdentitySignInUrl => $"/Account/Login?handler=Sso&returnUrl={Uri.EscapeDataString(SafeReturnUrl)}";
    public string LocalSignInUrl => $"/Account/Login?local=1&returnUrl={Uri.EscapeDataString(SafeReturnUrl)}";
    private string SafeReturnUrl => !string.IsNullOrEmpty(ReturnUrl) && Url.IsLocalUrl(ReturnUrl) ? ReturnUrl : "/";

    /// <summary>The flags come as <c>1</c> (links, MatPlatform) or <c>True</c> (redirects of this page); binding a bool would not read the 1.</summary>
    public override void OnPageHandlerExecuting(PageHandlerExecutingContext context)
    {
        bool Flag(string name) => Request.Query[name].ToString() is "1" or "true" or "True";
        Local = Flag("local");
        SignedOut = Flag("signedOut");
        SsoError = Flag("ssoError");
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.Identity?.IsAuthenticated == true) return LocalRedirect(SafeReturnUrl);
        if (IdentityEnabled) PendingLink = MatIdentityPendingLink.Peek(HttpContext);
        if (IdentityEnabled && !Local && !SignedOut && !SsoError && PendingLink is null) return await ChallengeIdentityAsync();
        return Page();
    }

    public Task<IActionResult> OnGetSsoAsync() => IdentityEnabled ? ChallengeIdentityAsync() : Task.FromResult<IActionResult>(RedirectToPage(new { local = true }));

    public async Task<IActionResult> OnPostAsync(CancellationToken ct)
    {
        if (IdentityEnabled) PendingLink = MatIdentityPendingLink.Peek(HttpContext);
        var user = await accounts.CheckPasswordAsync(UserName, Password, ct);
        if (user is null)
        {
            ModelState.AddModelError(string.Empty, "Benutzer oder Passwort stimmt nicht.");
            Local = true;
            return Page();
        }

        var link = IdentityEnabled ? MatIdentityPendingLink.TakeFor(HttpContext, user.Id.ToString(CultureInfo.InvariantCulture)) : null;
        if (link is not null)
        {
            await accounts.LinkAsync(user.Id, link.Subject, ct);
            await accounts.SignInAsync(HttpContext, user, persistent: true, link.IdToken, link.SessionId);
        }
        else
        {
            await accounts.SignInAsync(HttpContext, user, RememberMe, null, null);
        }

        return LocalRedirect(SafeReturnUrl);
    }

    public IActionResult OnPostCancelLink()
    {
        MatIdentityPendingLink.Clear(HttpContext);
        return RedirectToPage(new { local = true, returnUrl = SafeReturnUrl });
    }

    private async Task<IActionResult> ChallengeIdentityAsync()
    {
        try
        {
            await HttpContext.ChallengeAsync(MatIdentitySignIn.Scheme, new AuthenticationProperties { RedirectUri = SafeReturnUrl });
            return new EmptyResult();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // MatIdentity does not answer: the local form instead of an error.
            logger.LogWarning(ex, "MatIdentity could not be reached for the sign-in");
            SsoError = true;
            return Page();
        }
    }
}
