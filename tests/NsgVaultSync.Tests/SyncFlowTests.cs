using MatPlatform;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Infrastructure;
using NsgVaultSync.Web.Platform;
using NsgVaultSync.Web.Services;
using NsgVaultSync.Web.Sync;
using NsgVaultSync.Web.Vault;

namespace NsgVaultSync.Tests;

/// <summary>The whole flow against two vaults in memory: what reaches the reserve, when it stops, what is left over afterwards.</summary>
public sealed class SyncFlowTests : IAsyncLifetime
{
    private const string Master = "correct horse";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nsgvs-test-{Guid.NewGuid():N}");
    private readonly FakeVault _source = new() { Items = 412, Folders = 18, Email = "me@bitwarden.test", ClientId = "user.source" };
    private readonly FakeVault _reserve = new() { Items = 0, Folders = 0, Email = "me@reserve.test", ClientId = "user.reserve" };
    private readonly ListLogger _log = new();
    private ServiceProvider _services = null!;
    private AppPaths _paths = null!;

    public async Task InitializeAsync()
    {
        _paths = new AppPaths(Path.Combine(_root, "data"), Path.Combine(_root, "work"), "bw-not-used");
        _paths.EnsureDirectories();
        var services = new ServiceCollection();
        services.AddLogging(b => b.AddProvider(_log));
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().Build());
        services.AddSingleton(new MatPlatformSettings { AppId = "nsgvaultsync" });
        services.AddSingleton<IDataProtectionProvider>(new EphemeralDataProtectionProvider());
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_paths.ConnectionString + ";Pooling=False"));
        services.AddSingleton(_paths);
        services.AddSingleton<ArchiveStore>();
        services.AddSingleton<IVaultClientFactory>(new FakeVaultFactory(_source, _reserve));
        services.AddScoped<SettingsService>();
        services.AddScoped<AccountService>();
        services.AddScoped<Notifier>();
        services.AddScoped<SyncFlow>();
        services.AddHttpClient();
        _services = services.BuildServiceProvider();

        using var scope = _services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
        var errors = await scope.ServiceProvider.GetRequiredService<SettingsService>().SaveAsync(new SettingsInput(
            VaultServers.BitwardenEu, "user.source", "secret-1", "https://vault.example.test", "user.reserve", "secret-2", 1, 3), CancellationToken.None);
        Assert.Empty(errors);
    }

    public async Task DisposeAsync()
    {
        await _services.DisposeAsync();
        SqliteConnection.ClearAllPools();
        Directory.Delete(_root, recursive: true);
    }

    private async Task<(SyncRun Run, SyncProgress Progress)> RunAsync(string password = Master, bool force = false)
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var run = new SyncRun { StartedBy = "test", Forced = force };
        db.Runs.Add(run);
        await db.SaveChangesAsync();
        var progress = new SyncProgress(run.Id);
        await scope.ServiceProvider.GetRequiredService<SyncFlow>().RunAsync(run.Id, password, force, progress, CancellationToken.None);
        using var check = _services.CreateScope();
        return (await check.ServiceProvider.GetRequiredService<AppDbContext>().Runs.AsNoTracking().SingleAsync(r => r.Id == run.Id), progress);
    }

    private void AssertCleanedUp()
    {
        Assert.Empty(Directory.GetFiles(_paths.WorkDirectory));
        Assert.False(_source.LoggedIn);
        Assert.False(_reserve.LoggedIn);
        Assert.DoesNotContain(_log.Lines, l => l.Contains(Master, StringComparison.Ordinal) || l.Contains("secret-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_first_sync_fills_the_empty_reserve()
    {
        var (run, progress) = await RunAsync();

        Assert.Equal(SyncOutcome.Succeeded, run.Outcome);
        Assert.Equal((412, 18), (_reserve.Items, _reserve.Folders));
        Assert.Equal((412, 18, 0, 412, 18), (run.SourceItems!.Value, run.SourceFolders!.Value, run.ReserveItemsBefore!.Value, run.ReserveItemsAfter!.Value, run.ReserveFoldersAfter!.Value));
        Assert.NotNull(run.FinishedUtc);
        Assert.True(progress.Finished);
        Assert.All(progress.Steps, s => Assert.Equal(StepState.Done, s.State));
        // The archive is encrypted with the master password, the working copy is gone.
        Assert.Equal([Master], _source.EncryptedExportPasswords);
        Assert.True(File.Exists(Path.Combine(_paths.ArchiveDirectory, run.ArchiveFile!)));
        Assert.StartsWith(_paths.WorkDirectory, _reserve.ImportedFrom);
        AssertCleanedUp();
    }

    [Fact]
    public async Task A_wrong_master_password_leaves_the_reserve_alone()
    {
        _reserve.Items = 400;
        var (run, _) = await RunAsync("wrong");

        Assert.Equal(SyncOutcome.Failed, run.Outcome);
        Assert.Contains("Master-Passwort stimmt nicht", run.Message);
        Assert.Contains(ReserveState.UnchangedNote, run.Message);
        Assert.Equal(0, _reserve.DeleteAllCalls);
        Assert.Equal(400, _reserve.Items);
        AssertCleanedUp();
    }

    [Fact]
    public async Task An_empty_Bitwarden_vault_is_never_copied()
    {
        _source.Items = 0;
        _source.Folders = 0;
        _reserve.Items = 400;
        var (run, _) = await RunAsync(force: true);

        Assert.Equal(SyncOutcome.Failed, run.Outcome);
        Assert.Contains("keine Einträge", run.Message);
        Assert.Equal(0, _reserve.DeleteAllCalls);
        Assert.Equal(400, _reserve.Items);
        AssertCleanedUp();
    }

    [Fact]
    public async Task A_shrunken_vault_stops_until_confirmed()
    {
        await RunAsync();
        _source.Items = 100;

        var (stopped, progress) = await RunAsync();
        Assert.Equal(SyncOutcome.Stopped, stopped.Outcome);
        Assert.Single(progress.Questions);
        Assert.Contains("100", progress.Questions[0]);
        Assert.Equal(1, _reserve.DeleteAllCalls);
        Assert.Equal(412, _reserve.Items);

        var (forced, _) = await RunAsync(force: true);
        Assert.Equal(SyncOutcome.Succeeded, forced.Outcome);
        Assert.Equal(100, _reserve.Items);
        AssertCleanedUp();
    }

    [Fact]
    public async Task Changes_made_in_the_reserve_stop_the_next_sync()
    {
        await RunAsync();
        // During an outage one entry was added in the reserve.
        _reserve.Items++;
        _reserve.LatestRevisionUtc = DateTime.UtcNow.AddMinutes(10);

        var (run, progress) = await RunAsync();
        Assert.Equal(SyncOutcome.Stopped, run.Outcome);
        Assert.Contains("In der Reserve wurde", progress.Questions[0]);
        Assert.Contains("In der Reserve wurde", run.Message);
        Assert.Equal(413, _reserve.Items);
        AssertCleanedUp();
    }

    [Fact]
    public async Task A_reserve_that_is_not_empty_before_the_first_sync_is_a_question()
    {
        _reserve.Items = 3;
        var (run, _) = await RunAsync();
        Assert.Equal(SyncOutcome.Stopped, run.Outcome);
        Assert.Equal(3, _reserve.Items);
    }

    [Fact]
    public async Task A_failed_import_says_the_reserve_may_be_incomplete()
    {
        _reserve.FailAt = "import";
        var (run, progress) = await RunAsync();

        Assert.Equal(SyncOutcome.Failed, run.Outcome);
        Assert.Contains("unvollständig", run.Message);
        Assert.Equal(StepState.Failed, progress.Steps.Single(s => s.Key == "import").State);
        Assert.Equal(StepState.Skipped, progress.Steps.Single(s => s.Key == "verify").State);
        Assert.Equal(StepState.Done, progress.Steps.Single(s => s.Key == "cleanup").State);
        AssertCleanedUp();
    }

    private async Task<ReserveState> StateAsync(int? running = null)
    {
        using var scope = _services.CreateScope();
        return await ReserveState.ReadAsync(scope.ServiceProvider.GetRequiredService<AppDbContext>(), running, CancellationToken.None);
    }

    /// <summary>The tiles as MatOS gets them.</summary>
    private async Task<IReadOnlyDictionary<string, MatStateValue>> TilesAsync()
    {
        using var scope = _services.CreateScope();
        return await new SyncPlatform(scope.ServiceProvider.GetRequiredService<AppDbContext>(), _paths, new SyncCoordinator(null!, null!, null!)).GetStateAsync(new MatPlatformCall(new Microsoft.AspNetCore.Http.DefaultHttpContext(), "de", "test"), CancellationToken.None);
    }

    [Fact]
    public async Task After_a_broken_sync_the_reserve_counts_as_incomplete_until_one_gets_through()
    {
        await RunAsync();
        Assert.False((await StateAsync()).Incomplete);
        Assert.Equal(412, (await TilesAsync())["items"].Value);

        _reserve.FailAt = "import";
        var (broken, _) = await RunAsync();
        Assert.True(broken.ReserveTouched);
        Assert.Equal(0, _reserve.Items);
        var state = await StateAsync();
        Assert.Equal(broken.Id, state.Broken?.Id);
        Assert.False(state.Filling);
        var tiles = await TilesAsync();
        Assert.Null(tiles["items"].Value);
        Assert.Equal("warn", tiles["items"].Level);
        Assert.Equal("warn", tiles["days"].Level);

        // A later run that ends before it touches the reserve does not make it whole, and does not say so.
        var (wrong, _) = await RunAsync("wrong");
        Assert.False(wrong.ReserveTouched);
        Assert.Contains("weiterhin unvollständig", wrong.Message);
        Assert.Equal(broken.Id, (await StateAsync()).Broken?.Id);

        // The next try is not stopped by "something was changed in the reserve": nobody changed it, the broken run emptied it.
        _reserve.FailAt = null;
        var (repaired, _) = await RunAsync();
        Assert.Equal(SyncOutcome.Succeeded, repaired.Outcome);
        Assert.Equal(412, _reserve.Items);
        Assert.False((await StateAsync()).Incomplete);
        Assert.Equal(412, (await TilesAsync())["items"].Value);
        AssertCleanedUp();
    }

    [Fact]
    public async Task What_was_entered_in_the_reserve_after_a_broken_sync_is_not_overwritten_silently()
    {
        await RunAsync();
        _reserve.FailAt = "import";
        await RunAsync();
        _reserve.FailAt = null;
        _reserve.Items = 2;
        _reserve.LatestRevisionUtc = DateTime.UtcNow; // right after it broke off

        var (run, progress) = await RunAsync();
        Assert.Equal(SyncOutcome.Stopped, run.Outcome);
        Assert.Contains("abgebrochen", progress.Questions[0]);
        Assert.Equal(2, _reserve.Items);
        Assert.True((await StateAsync()).Incomplete);
    }

    [Fact]
    public async Task While_the_reserve_is_filled_the_old_numbers_are_gone()
    {
        await RunAsync();
        ReserveState? during = null, leftOver = null;
        _reserve.OnImport = () =>
        {
            leftOver = StateAsync().GetAwaiter().GetResult();
            during = StateAsync(leftOver.Broken!.Id).GetAwaiter().GetResult();
        };
        await RunAsync();
        Assert.True(during!.Filling);
        Assert.True(during.Certain);
        // In the database such a run may also be left over: only the app knows that it goes on.
        Assert.False(leftOver!.Filling);
        Assert.True(leftOver.Incomplete);
        Assert.False((await StateAsync()).Incomplete);
    }

    [Fact]
    public async Task A_restart_in_the_middle_of_a_sync_says_that_the_reserve_may_be_incomplete()
    {
        await RunAsync();
        _reserve.FailAt = "stop";
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => RunAsync());
        // Another one, stopped before it came to the reserve.
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Runs.Add(new SyncRun { StartedBy = "test" });
        await db.SaveChangesAsync();

        await ReserveState.CloseInterruptedAsync(db);

        var runs = await db.Runs.AsNoTracking().OrderByDescending(r => r.Id).Take(2).ToListAsync();
        Assert.All(runs, r => Assert.Equal(SyncOutcome.Failed, r.Outcome));
        Assert.All(runs, r => Assert.NotNull(r.FinishedUtc));
        Assert.Contains(ReserveState.UnchangedNote, runs[0].Message);
        Assert.Contains("unvollständig", runs[1].Message);
        Assert.Equal(runs[1].Id, (await StateAsync()).Broken?.Id);
        AssertCleanedUp();
    }

    [Fact]
    public async Task Runs_of_an_older_version_that_broke_off_count_as_incomplete()
    {
        using var scope = _services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.Runs.AddRange(
            new SyncRun { Outcome = SyncOutcome.Failed, Message = "Import fehlgeschlagen. Die Reserve ist womöglich unvollständig – starte den Abgleich erneut." },
            new SyncRun { Outcome = SyncOutcome.Failed, Message = "Durch einen Neustart der App abgebrochen." },
            new SyncRun { Outcome = SyncOutcome.Failed, Message = "Das Master-Passwort stimmt nicht. Die Reserve ist unverändert." },
            new SyncRun { Outcome = SyncOutcome.Succeeded, Message = "Reserve aktuell: 1 Einträge, 0 Ordner." });
        await db.SaveChangesAsync();

        await ReserveState.MarkOlderRunsAsync(db);

        Assert.Equal([true, true, false, false], await db.Runs.AsNoTracking().OrderBy(r => r.Id).Select(r => r.ReserveTouched).ToListAsync());

        // How far such a run had come is not known, and the pages say so.
        db.Runs.Add(new SyncRun { Outcome = SyncOutcome.Failed, ReserveTouched = true });
        await db.SaveChangesAsync();
        Assert.True((await StateAsync()).Incomplete);
        Assert.False((await StateAsync()).Certain);
    }

    [Fact]
    public async Task A_partial_import_is_a_warning()
    {
        _reserve.ImportShortfall = 2;
        var (run, _) = await RunAsync();
        Assert.Equal(SyncOutcome.Warning, run.Outcome);
        Assert.Equal(410, run.ReserveItemsAfter);

        // The next run compares with what the reserve had after this one: no question.
        _reserve.ImportShortfall = 0;
        var (next, _) = await RunAsync();
        Assert.Equal(SyncOutcome.Succeeded, next.Outcome);
    }

    [Fact]
    public async Task An_import_that_lost_most_entries_leaves_an_incomplete_reserve()
    {
        await RunAsync();
        _reserve.ImportShortfall = 400;
        var (run, progress) = await RunAsync();
        Assert.Equal(SyncOutcome.Failed, run.Outcome);
        Assert.Contains("nur 12 von 412", run.Message);
        Assert.Contains("unvollständig", run.Message);
        Assert.Equal(StepState.Failed, progress.Steps.Single(s => s.Key == "verify").State);
        Assert.Equal(run.Id, (await StateAsync()).Broken?.Id);
        AssertCleanedUp();
    }

    [Fact]
    public async Task Archives_beyond_the_limit_are_removed()
    {
        for (var i = 0; i < 5; i++)
        {
            // Distinct names within the same minute.
            var (run, _) = await RunAsync();
            Assert.Equal(SyncOutcome.Succeeded, run.Outcome);
        }

        Assert.Equal(3, Directory.GetFiles(_paths.ArchiveDirectory).Length);
    }

    [Fact]
    public async Task Without_settings_nothing_happens()
    {
        using (var scope = _services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await db.Settings.ExecuteUpdateAsync(s => s.SetProperty(x => x.ReserveClientSecret, (string?)null));
        }

        var (run, _) = await RunAsync();
        Assert.Equal(SyncOutcome.Failed, run.Outcome);
        Assert.Contains("Reserve ist in den Einstellungen nicht vollständig", run.Message);
        Assert.DoesNotContain("login", _source.Calls);
    }

    private sealed class ListLogger : ILoggerProvider, ILogger
    {
        public List<string> Lines { get; } = [];
        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (Lines) Lines.Add(formatter(state, exception) + exception);
        }

        public void Dispose()
        {
        }
    }
}
