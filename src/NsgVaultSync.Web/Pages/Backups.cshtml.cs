using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Services;

namespace NsgVaultSync.Web.Pages;

/// <summary>The archived exports (password-protected with the master password of the day) to download.</summary>
public sealed class BackupsModel(ArchiveStore archive, SettingsService settings) : PageModel
{
    public List<ArchiveFile> Files { get; private set; } = [];
    public SyncSettings Settings { get; private set; } = null!;

    public async Task OnGetAsync(CancellationToken ct)
    {
        Files = archive.List();
        Settings = await settings.GetAsync(ct);
    }

    public IActionResult OnGetDownload(string name)
        => archive.PathOf(name) is { } path ? PhysicalFile(path, "application/json", name) : NotFound();
}
