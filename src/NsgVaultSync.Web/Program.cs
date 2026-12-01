using System.Globalization;
using System.Security.Claims;
using MatPlatform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Infrastructure;
using NsgVaultSync.Web.Platform;
using NsgVaultSync.Web.Services;
using NsgVaultSync.Web.Sync;
using NsgVaultSync.Web.Vault;

var builder = WebApplication.CreateBuilder(args);

var paths = AppPaths.Resolve(builder.Configuration, builder.Environment.ContentRootPath);
paths.EnsureDirectories();
builder.Services.AddSingleton(paths);
builder.Services.AddSingleton<IconSprite>();
builder.Services.AddSingleton<ArchiveStore>();
builder.Services.AddSingleton<IVaultClientFactory, BwCliClientFactory>();
builder.Services.AddSingleton<SyncCoordinator>();
builder.Services.AddScoped<AccountService>();
builder.Services.AddScoped<SettingsService>();
builder.Services.AddScoped<SyncFlow>();
builder.Services.AddScoped<Notifier>();
builder.Services.AddHttpClient();
builder.Services.AddHostedService<ReminderService>();

// The Mat platform contract (MatDesign docs/PLATFORM.md): MAT_API_KEY, the optional MATIDENTITY_* variables and what MatOS sets
// (MAT_FRAME_ANCESTORS, MAT_PUBLIC_URL, MATSMTP_*, MATOS_NOTIFY_*). MatPlatform (a copy in MatPlatform/) serves /api.
var platform = builder.AddMatPlatform<SyncPlatform>(SyncPlatform.Describe, options =>
{
    options.DataDirectory = paths.DataRoot;
    options.ConnectionsAccess = http => Task.FromResult(http.User.IsInRole(Roles.Admin));
    options.UiLanguage = _ => "de";
});

builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(paths.ConnectionString));

// Keys must survive a restart of the container, else every cookie and every stored API key breaks.
builder.Services.AddDataProtection()
    .PersistKeysToFileSystem(new DirectoryInfo(paths.KeysDirectory))
    .SetApplicationName("nsgVaultSync");

builder.Services.AddAuthentication(NsgAuth.Scheme)
    .AddCookie(NsgAuth.Scheme, options =>
    {
        options.Cookie.Name = "nsgvaultsync.auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        options.LoginPath = "/Account/Login";
        options.LogoutPath = "/Account/Logout";
        options.AccessDeniedPath = "/AccessDenied";
        options.ReturnUrlParameter = "returnUrl";
        // Shorter than in the other apps: this one handles the way to the master password.
        options.ExpireTimeSpan = NsgAuth.SessionLifetime;
        options.SlidingExpiration = true;
        options.Events.OnValidatePrincipal = async context =>
        {
            // A session that ended (sign-out, MatIdentity's back-channel logout) signs the request out.
            var session = context.Principal?.FindFirstValue(NsgAuth.SessionClaim);
            var accounts = context.HttpContext.RequestServices.GetRequiredService<AccountService>();
            if (session is null || !await accounts.IsSessionActiveAsync(session))
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(NsgAuth.Scheme);
            }
        };
        options.Events.OnRedirectToLogin = context => ApiStatusOrRedirect(context, StatusCodes.Status401Unauthorized);
        options.Events.OnRedirectToAccessDenied = context => ApiStatusOrRedirect(context, StatusCodes.Status403Forbidden);
    })
    // The sign-in through MatIdentity, only when MATIDENTITY_AUTHORITY is set.
    .AddMatIdentitySignIn<NsgIdentityUsers>(platform, o => o.CookieScheme = NsgAuth.Scheme);

builder.Services.AddAuthorization(o => o.AddPolicy(Roles.Admin, p => p.RequireRole(Roles.Admin)));
builder.Services.AddRazorPages(options =>
{
    // Everything is for administrators only.
    options.Conventions.AuthorizeFolder("/", Roles.Admin);
    options.Conventions.AllowAnonymousToPage("/Account/Login");
    options.Conventions.AllowAnonymousToPage("/Account/Logout");
    options.Conventions.AllowAnonymousToPage("/AccessDenied");
    options.Conventions.AllowAnonymousToPage("/Error");
});

builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    options.SetDefaultCulture(CultureInfo.InvariantCulture.Name);
    options.SupportedCultures = [CultureInfo.InvariantCulture];
    options.SupportedUICultures = [CultureInfo.InvariantCulture];
    options.RequestCultureProviders.Clear();
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    // Behind Matcad, whose address in the Docker network is not fixed. Only address and scheme: Matcad passes the host as it is.
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Sign-in and the start of a sync are tried at most a few times a minute.
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddFixedWindowLimiter("guard", w =>
    {
        w.PermitLimit = 10;
        w.Window = TimeSpan.FromMinutes(1);
        w.QueueLimit = 0;
    });
});

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    await db.Database.EnsureCreatedAsync();
    foreach (var name in await SchemaUpgrader.UpgradeAsync(db)) app.Logger.LogInformation("Added {Name} to the database", name);
    await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
    await scope.ServiceProvider.GetRequiredService<AccountService>()
        .SeedAsync(app.Configuration["NSGVAULTSYNC_ADMIN_PASSWORD"], app.Environment.IsDevelopment(), CancellationToken.None);
    // A run the last stop of the app broke off, and working copies it left behind.
    await db.Runs.Where(r => r.Outcome == SyncOutcome.Running).ExecuteUpdateAsync(s => s
        .SetProperty(r => r.Outcome, SyncOutcome.Failed)
        .SetProperty(r => r.Message, "Durch einen Neustart der App abgebrochen.")
        .SetProperty(r => r.FinishedUtc, DateTime.UtcNow));
    SyncFlow.ClearWorkDirectory(paths);
    app.Logger.LogInformation("nsgVaultSync {Version}, data in {DataRoot}, working copy in {Work}, MatIdentity {Identity}", SyncPlatform.Version,
        paths.DataRoot, paths.WorkDirectory, platform.IdentityEnabled ? "on" : "off");
}

// No other site may show nsgVaultSync in a frame, unless MatOS names itself in MAT_FRAME_ANCESTORS (MatPlatform writes frame-ancestors then).
app.Use((context, next) =>
{
    context.Response.OnStarting(static state =>
    {
        var headers = ((HttpResponse)state).Headers;
        if (!headers.ContainsKey(Microsoft.Net.Http.Headers.HeaderNames.XFrameOptions)) headers.XFrameOptions = "SAMEORIGIN";
        headers.XContentTypeOptions = "nosniff";
        headers["Referrer-Policy"] = "same-origin";
        // Nothing of this app belongs in a cache.
        if (!headers.ContainsKey(Microsoft.Net.Http.Headers.HeaderNames.CacheControl)) headers.CacheControl = "no-store";
        return Task.CompletedTask;
    }, context.Response);
    return next(context);
});

app.UseForwardedHeaders();
app.UseRequestLocalization();
if (!app.Environment.IsDevelopment()) app.UseExceptionHandler("/Error");
app.UseWhen(c => !c.Request.Path.StartsWithSegments("/api"), branch => branch.UseStatusCodePagesWithReExecute("/Error", "?code={0}"));

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapRazorPages();
app.MapMatPlatform();

// The steps of a run for the page that polls them: numbers and words only, never a secret.
app.MapGet("/sync/status/{runId:int}", (int runId, SyncCoordinator coordinator)
        => coordinator.Progress(runId) is { } progress ? Results.Json(progress.Snapshot()) : Results.NotFound())
    .RequireAuthorization(Roles.Admin);

await app.RunAsync();

static Task ApiStatusOrRedirect(RedirectContext<CookieAuthenticationOptions> context, int status)
{
    if (context.Request.Path.StartsWithSegments("/api"))
    {
        context.Response.StatusCode = status;
        return Task.CompletedTask;
    }

    context.Response.Redirect(context.RedirectUri);
    return Task.CompletedTask;
}

/// <summary>For the tests (WebApplicationFactory).</summary>
public partial class Program;
