using System.Globalization;
using System.Text.RegularExpressions;
using NsgVaultSync.Web.Infrastructure;

namespace NsgVaultSync.Web.Services;

public sealed record ArchiveFile(string Name, long Size, DateTime CreatedLocal);

/// <summary>
/// The archived exports: one password-protected Bitwarden JSON per run (the password is the master password at the time of the run),
/// <c>bitwarden-2026-12-01-0905.json</c>, the newest ones kept. Only names of this form are ever opened.
/// </summary>
public sealed partial class ArchiveStore(AppPaths paths)
{
    public string NewPath(DateTime local)
    {
        var name = $"bitwarden-{local.ToString("yyyy-MM-dd-HHmm", CultureInfo.InvariantCulture)}";
        var path = Path.Combine(paths.ArchiveDirectory, name + ".json");
        for (var n = 2; File.Exists(path); n++) path = Path.Combine(paths.ArchiveDirectory, $"{name}-{n}.json");
        return path;
    }

    public List<ArchiveFile> List()
    {
        if (!Directory.Exists(paths.ArchiveDirectory)) return [];
        return new DirectoryInfo(paths.ArchiveDirectory).GetFiles("bitwarden-*.json")
            .Where(f => NameRegex().IsMatch(f.Name))
            .OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.Name, StringComparer.Ordinal)
            .Select(f => new ArchiveFile(f.Name, f.Length, f.LastWriteTime))
            .ToList();
    }

    /// <summary>The path of an archive by its name, or null for any other name.</summary>
    public string? PathOf(string name)
    {
        if (!NameRegex().IsMatch(name)) return null;
        var path = Path.Combine(paths.ArchiveDirectory, name);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Keeps the <paramref name="keep"/> newest; answers how many were deleted.</summary>
    public int Prune(int keep)
    {
        var old = List().Skip(Math.Max(keep, 1)).ToList();
        foreach (var file in old) File.Delete(Path.Combine(paths.ArchiveDirectory, file.Name));
        return old.Count;
    }

    [GeneratedRegex(@"^bitwarden-\d{4}-\d{2}-\d{2}-\d{4}(-\d{1,3})?\.json$")]
    private static partial Regex NameRegex();
}
