using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using NsgVaultSync.Web.Data;
using NsgVaultSync.Web.Infrastructure;
using NsgVaultSync.Web.Services;
using NsgVaultSync.Web.Sync;
using NsgVaultSync.Web.Vault;

namespace NsgVaultSync.Tests;

public sealed class SyncChecksTests
{
    private static readonly DateTime Finished = new(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc);
    private static SyncRun Last(int source = 400, int after = 400, int folders = 10)
        => new() { Outcome = SyncOutcome.Succeeded, SourceItems = source, ReserveItemsAfter = after, ReserveFoldersAfter = folders, FinishedUtc = Finished };

    [Fact]
    public void All_well()
        => Assert.True(SyncChecks.Evaluate(new VaultCounts(405, 10, null), new VaultCounts(400, 10, Finished.AddSeconds(-30)), Last()).Clear);

    [Fact]
    public void An_empty_source_is_a_hard_stop()
    {
        var result = SyncChecks.Evaluate(new VaultCounts(0, 0, null), new VaultCounts(400, 10, null), Last());
        Assert.NotNull(result.HardStop);
    }

    [Theory]
    [InlineData(361, false)]
    [InlineData(359, true)]
    public void Shrinking_below_90_percent_is_a_question(int items, bool asks)
        => Assert.Equal(asks, SyncChecks.Evaluate(new VaultCounts(items, 10, null), new VaultCounts(400, 10, null), Last()).Questions.Count == 1);

    [Fact]
    public void A_change_in_the_reserve_is_a_question()
    {
        Assert.Single(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(399, 10, null), Last()).Questions);
        Assert.Single(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(400, 11, null), Last()).Questions);
        Assert.Single(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(400, 10, Finished.AddMinutes(5)), Last()).Questions);
        // A difference of the clocks of a minute is not a change.
        Assert.Empty(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(400, 10, Finished.AddMinutes(1)), Last()).Questions);
    }

    [Fact]
    public void Before_the_first_sync_only_a_filled_reserve_is_a_question()
    {
        Assert.True(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(0, 0, null), null).Clear);
        Assert.Single(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(5, 0, null), null).Questions);
    }

    [Fact]
    public void After_a_broken_run_everything_that_is_in_the_reserve_is_a_question()
    {
        var broken = new SyncRun { Outcome = SyncOutcome.Failed, ReserveTouched = true, FinishedUtc = Finished.AddDays(1) };
        // Emptied by the broken run: nothing to lose, with or without a good run before. Never touched after all: the state of the last good run.
        Assert.True(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(0, 0, null), Last(), broken).Clear);
        Assert.True(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(0, 0, null), null, broken).Clear);
        Assert.True(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(400, 10, Finished), Last(), broken).Clear);
        // Entered before the app noticed the end of the run, left half filled, or another vault with older entries: nobody can tell, so it asks.
        Assert.Single(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(1, 0, Finished.AddDays(1).AddMinutes(-5)), Last(), broken).Questions);
        Assert.Single(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(120, 3, Finished.AddDays(1).AddMinutes(-1)), null, broken).Questions);
        Assert.Single(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(50, 2, Finished.AddDays(-90)), Last(), broken).Questions);
        Assert.Single(SyncChecks.Evaluate(new VaultCounts(400, 10, null), new VaultCounts(400, 10, Finished.AddHours(1)), Last(), broken).Questions);
        // A Bitwarden vault that shrank stays a question.
        Assert.Single(SyncChecks.Evaluate(new VaultCounts(100, 10, null), new VaultCounts(0, 0, null), Last(), broken).Questions);
    }
}

public sealed class SubmitLimitTests
{
    private static HttpContext Request(string method, string? address = "203.0.113.7", string? user = null)
    {
        var http = new DefaultHttpContext();
        http.Request.Method = method;
        http.Connection.RemoteIpAddress = address is null ? null : IPAddress.Parse(address);
        if (user is not null) http.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, user)], "test"));
        return http;
    }

    private static int Accepted(PartitionedRateLimiter<HttpContext> limiter, HttpContext http, int times)
        => Enumerable.Range(0, times).Count(_ => limiter.AttemptAcquire(http).IsAcquired);

    [Fact]
    public void Opening_pages_is_never_limited_and_uses_up_nothing()
    {
        using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(SubmitLimit.Partition);
        Assert.Equal(100, Accepted(limiter, Request("GET", user: "1"), 100));
        Assert.Equal(SubmitLimit.PerMinute, Accepted(limiter, Request("POST", user: "1"), 30));
        Assert.Equal(1, Accepted(limiter, Request("GET", user: "1"), 1));
    }

    [Fact]
    public void Nobody_uses_up_the_attempts_of_someone_else()
    {
        using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(SubmitLimit.Partition);
        Assert.Equal(SubmitLimit.PerMinute, Accepted(limiter, Request("POST"), 30));
        Assert.Equal(1, Accepted(limiter, Request("POST", "198.51.100.9"), 1));
        // Signed in, the user counts, not the address (others may share it).
        Assert.Equal(1, Accepted(limiter, Request("POST", user: "1"), 1));
    }

    [Theory]
    [InlineData("203.0.113.7", "address:203.0.113.7")]
    [InlineData("::ffff:203.0.113.7", "address:203.0.113.7")]
    [InlineData("2001:db8:1:2:aaaa::1", "address:2001:db8:1::/56")]
    [InlineData("2001:db8:1:ff:bbbb::9", "address:2001:db8:1::/56")]
    [InlineData("2001:db8:1:100::1", "address:2001:db8:1:100::/56")]
    [InlineData(null, "address:unknown")]
    public void The_address_of_a_caller(string? address, string caller) => Assert.Equal(caller, SubmitLimit.Caller(Request("POST", address)));
}

public sealed class ReminderPlanTests
{
    private static DateTime At(int month, int day, int hour = 12) => new(2026, month, day, hour, 0, 0);

    [Fact]
    public void Not_before_nine_on_the_day()
    {
        // On 1 December at 8:00 the latest due date is 1 November, which a sync on 5 November covered.
        Assert.Equal(ReminderAction.None, ReminderPlan.Decide(At(12, 1, 8), 1, At(11, 5), At(11, 1, 9), null));
        Assert.Equal(ReminderAction.First, ReminderPlan.Decide(At(12, 1, 9), 1, At(11, 5), At(11, 1, 9), null));
    }

    [Fact]
    public void A_recent_sync_needs_no_reminder()
    {
        Assert.Equal(ReminderAction.None, ReminderPlan.Decide(At(12, 1, 10), 1, At(11, 25), null, null));
        Assert.Equal(ReminderAction.First, ReminderPlan.Decide(At(12, 1, 10), 1, At(11, 15), null, null));
    }

    [Fact]
    public void First_once_then_second_after_a_week()
    {
        var due = new DateTime(2026, 12, 1, 9, 0, 0);
        Assert.Equal(ReminderAction.None, ReminderPlan.Decide(At(12, 3), 1, null, due, null));
        Assert.Equal(ReminderAction.Second, ReminderPlan.Decide(At(12, 8, 10), 1, null, due, null));
        Assert.Equal(ReminderAction.None, ReminderPlan.Decide(At(12, 9), 1, null, due, due));
    }

    [Fact]
    public void The_due_date_of_last_month_until_this_one_comes()
    {
        Assert.Equal(new DateTime(2026, 11, 28, 9, 0, 0), ReminderPlan.LatestDue(At(12, 3), 28));
        Assert.Equal(new DateTime(2026, 12, 28, 9, 0, 0), ReminderPlan.NextDue(At(12, 3), 28));
        // The second reminder of the November date comes in December.
        Assert.Equal(ReminderAction.Second, ReminderPlan.Decide(At(12, 5), 28, null, new DateTime(2026, 11, 28, 9, 0, 0), null));
    }
}

public sealed class BwErrorsTests
{
    [Theory]
    [InlineData("client_id or client_secret is incorrect. Try again.", "API-Schlüssel stimmt nicht")]
    [InlineData("Invalid master password.", "Master-Passwort stimmt nicht")]
    [InlineData("ERROR bitwarden_crypto::keys::master_key: error=The decryption operation failed", "Master-Passwort stimmt nicht", "unlock")]
    [InlineData("request to https://vault.example/identity/connect/token failed, reason: getaddrinfo ENOTFOUND vault.example", "nicht erreichbar")]
    [InlineData("Something else\nsecond line", "meldet bei „sync“: Something else")]
    public void The_message_in_words(string cli, string expected, string command = "sync")
    {
        var text = BwErrors.Explain(command, cli);
        Assert.Contains(expected, text);
        Assert.DoesNotContain("second line", text);
    }
}

public sealed class CliOutputTests
{
    [Fact]
    public void Notes_of_the_CLI_around_the_JSON_are_skipped()
    {
        using var list = BwCliClient.ParseOutput("[UserKeyIdBackfillMigration] Could not determine whether user x needs migration\n[{\"id\":\"a\"},{\"id\":\"b\"}]\nDone.");
        Assert.Equal(2, list.RootElement.GetArrayLength());
        using var status = BwCliClient.ParseOutput("{\"status\":\"locked\"}");
        Assert.Equal("locked", status.RootElement.GetProperty("status").GetString());
        Assert.Throws<VaultException>(() => BwCliClient.ParseOutput("You are logged in!"));
    }
}

public sealed class ArchiveStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"nsgvs-archive-{Guid.NewGuid():N}");
    private readonly ArchiveStore _store;

    public ArchiveStoreTests()
    {
        var paths = new AppPaths(_root, Path.Combine(_root, "work"), "bw");
        paths.EnsureDirectories();
        _store = new ArchiveStore(paths);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Names_are_unique_and_only_they_are_opened()
    {
        var local = new DateTime(2026, 12, 1, 9, 5, 0);
        var first = _store.NewPath(local);
        File.WriteAllText(first, "{}");
        var second = _store.NewPath(local);
        Assert.EndsWith("bitwarden-2026-12-01-0905.json", first);
        Assert.EndsWith("bitwarden-2026-12-01-0905-2.json", second);

        Assert.NotNull(_store.PathOf("bitwarden-2026-12-01-0905.json"));
        Assert.Null(_store.PathOf("../nsgvaultsync.db"));
        Assert.Null(_store.PathOf("bitwarden-2026-12-01-0905.json/../../x"));
        Assert.Null(_store.PathOf("other.json"));
    }

    [Fact]
    public void The_newest_stay()
    {
        var names = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            var path = _store.NewPath(new DateTime(2026, 12, 1, 9, 0, 0));
            File.WriteAllText(path, "{}");
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddHours(i));
            names.Add(Path.GetFileName(path));
        }

        Assert.Equal(2, _store.Prune(2));
        Assert.Equal(names.Skip(2).Reverse(), _store.List().Select(f => f.Name));
    }
}

public sealed class SettingsUrlTests
{
    [Theory]
    [InlineData("https://vault.bitwarden.eu/", "https://vault.bitwarden.eu")]
    [InlineData(" https://vaultwarden.example.com ", "https://vaultwarden.example.com")]
    [InlineData("http://localhost:8222", "http://localhost:8222")]
    [InlineData("http://vaultwarden.example.com", null)]
    [InlineData("vaultwarden.example.com", null)]
    [InlineData("", null)]
    public void Only_https_or_local_http(string input, string? expected) => Assert.Equal(expected, SettingsService.Url(input));
}
