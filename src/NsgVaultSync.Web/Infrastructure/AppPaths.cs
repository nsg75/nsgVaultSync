namespace NsgVaultSync.Web.Infrastructure;

/// <summary>
/// Where nsgVaultSync keeps what it keeps: <c>/data</c> in the container (<c>NSGVAULTSYNC_DATA_DIR</c>), <c>&lt;content root&gt;/appdata</c> on a
/// development machine – the database, the keys of the cookies and of the stored API keys, the two profiles of the Bitwarden CLI and the
/// archived (password-protected) exports. The unencrypted working copy of a run is never there: it is in <see cref="WorkDirectory"/>, a
/// folder in memory (<c>/dev/shm</c>, <c>NSGVAULTSYNC_WORK_DIR</c>).
/// </summary>
public sealed class AppPaths(string dataRoot, string workDirectory, string bwExecutable)
{
    public string DataRoot { get; } = Path.GetFullPath(dataRoot);
    public string DatabaseFile => Path.Combine(DataRoot, "nsgvaultsync.db");
    public string KeysDirectory => Path.Combine(DataRoot, "keys");
    public string ArchiveDirectory => Path.Combine(DataRoot, "archive");
    public string CliDirectory => Path.Combine(DataRoot, "cli");
    public string ConnectionString => $"Data Source={DatabaseFile}";

    /// <summary>The folder of the working copy: in memory in the container.</summary>
    public string WorkDirectory { get; } = Path.GetFullPath(workDirectory);

    /// <summary>The Bitwarden CLI: <c>bw</c> on the path, or <c>NSGVAULTSYNC_BW</c>.</summary>
    public string BwExecutable { get; } = bwExecutable;

    public static AppPaths Resolve(IConfiguration configuration, string contentRoot)
    {
        var data = configuration["NSGVAULTSYNC_DATA_DIR"] is { Length: > 0 } dir ? dir : Path.Combine(contentRoot, "appdata");
        var work = configuration["NSGVAULTSYNC_WORK_DIR"] is { Length: > 0 } w ? w
            : Directory.Exists("/dev/shm") ? "/dev/shm/nsgvaultsync"
            : Path.Combine(Path.GetTempPath(), "nsgvaultsync-work");
        var bw = configuration["NSGVAULTSYNC_BW"] is { Length: > 0 } b ? b : "bw";
        return new AppPaths(data, work, bw);
    }

    /// <summary>The folder of a profile of the CLI (its login, its device): <c>cli/bitwarden</c>, <c>cli/reserve</c>.</summary>
    public string CliProfile(string name) => Path.Combine(CliDirectory, name);

    public void EnsureDirectories()
    {
        foreach (var dir in new[] { DataRoot, KeysDirectory, ArchiveDirectory, CliDirectory })
        {
            Directory.CreateDirectory(dir);
        }

        CreatePrivate(WorkDirectory);
    }

    /// <summary>A folder only this user may read (on Linux 0700).</summary>
    public static void CreatePrivate(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(path);
            return;
        }

        Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }
}
