using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;
using Microsoft.Data.Sqlite;

namespace FluentYTDL.Core.Tests;

public sealed class AccountProfileTests
{
    private const AccountPlatformKind YouTube = AccountPlatformKind.YouTube;

    [Fact]
    public async Task SigningInAgain_UpdatesTheSameAccount_AndReturnsItsOldBrowserProfile()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        (AuthService auth, SqliteDatabase db, _) = await CreateAsync(sb);

        BrowserSignInResult first = await SignInAsync(auth, "id-1", "Alice", "acct_a", "v1");
        Assert.True(first.Import.Success);
        Assert.Null(first.ObsoleteBrowserProfile);
        await auth.MarkProfileSabrOnlyAsync(first.Import.ProfileId!, sabrOnly: true);
        AccountProfileRecord before = Assert.Single(await db.ListAccountProfilesAsync(YouTube));

        // "Add account" with an account that is already there.
        BrowserSignInResult again = await SignInAsync(auth, "id-1", "Alice B", "acct_b", "v2");
        Assert.Equal("acct_a", again.ObsoleteBrowserProfile);

        AccountProfileRecord after = Assert.Single(await db.ListAccountProfilesAsync(YouTube));
        Assert.Equal(before.ProfileId, after.ProfileId);
        Assert.Equal(before.CreatedAtUtc, after.CreatedAtUtc);
        Assert.Equal(before.LoginGeneration + 1, after.LoginGeneration);
        Assert.True(after.SabrOnly);
        Assert.Equal("Alice B", after.Label);
        Assert.Equal("acct_b", after.BrowserProfileName);
        Assert.Equal(AccountSourceKind.Browser, after.Source);
        Assert.DoesNotContain("id-1", after.ExternalIdHash);
        Assert.Contains("v2", await ReadLeaseAsync(auth, after.ProfileId));
    }

    [Fact]
    public async Task SigningInAsSomeoneElse_AddsAnAccount_AndLeavesTheRequestedOneAlone()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        (AuthService auth, SqliteDatabase db, _) = await CreateAsync(sb);
        string alice = (await SignInAsync(auth, "id-1", "Alice", "acct_a", "alice")).Import.ProfileId!;

        BrowserSignInResult other = await SignInAsync(auth, "id-2", "Bob", "acct_b", "bob", requested: alice);

        Assert.Null(other.ObsoleteBrowserProfile);
        Assert.NotEqual(alice, other.Import.ProfileId);
        Assert.Equal(2, (await db.ListAccountProfilesAsync(YouTube)).Count);
        Assert.Contains("alice", await ReadLeaseAsync(auth, alice));
        Assert.Contains("bob", await ReadLeaseAsync(auth, other.Import.ProfileId!));
    }

    [Fact]
    public async Task ReSignIn_WithUnreadableIdentity_KeepsKnownDetails_AndAdoptsAnImportedAccount()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        (AuthService auth, SqliteDatabase db, _) = await CreateAsync(sb);
        CookieImportResult imported = await auth.ImportCookieTextAsync(
            YouTube, "Old name", ".youtube.com\tTRUE\t/\tTRUE\t0\tLOGIN_INFO\tx\n.youtube.com\tTRUE\t/\tTRUE\t0\tSAPISID\ty\n");

        await SignInAsync(auth, "id-1", "Alice", "acct_a", "v1", requested: imported.ProfileId);
        AccountProfileRecord adopted = Assert.Single(await db.ListAccountProfilesAsync(YouTube));
        Assert.Equal(imported.ProfileId, adopted.ProfileId);
        Assert.Equal("Old name", adopted.Label);
        Assert.Equal("Alice", adopted.DisplayName);

        await auth.SaveBrowserSignInAsync(YouTube, Cookies("v2"), identity: null, "acct_b", imported.ProfileId);
        AccountProfileRecord kept = Assert.Single(await db.ListAccountProfilesAsync(YouTube));
        Assert.Equal("Alice", kept.DisplayName);
        Assert.Equal(adopted.ExternalIdHash, kept.ExternalIdHash);
    }

    [Fact]
    public async Task Rename_SurvivesSignIn_AndEmptyNameGoesBackToTheAccountName()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        (AuthService auth, SqliteDatabase db, _) = await CreateAsync(sb);
        string id = (await SignInAsync(auth, "id-1", "Alice", "acct_a", "v1")).Import.ProfileId!;

        await auth.RenameProfileAsync(id, "  Work ");
        await SignInAsync(auth, "id-1", "Alice", "acct_b", "v2");
        Assert.Equal("Work", Assert.Single(await db.ListAccountProfilesAsync(YouTube)).Label);

        await auth.RenameProfileAsync(id, " ");
        Assert.Equal("Alice", Assert.Single(await db.ListAccountProfilesAsync(YouTube)).Label);
    }

    [Fact]
    public async Task Switching_KeepsTheCacheIdentity_AndABoundTaskKeepsItsAccount()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        (AuthService auth, _, _) = await CreateAsync(sb);
        string alice = (await SignInAsync(auth, "id-1", "Alice", "acct_a", "alice")).Import.ProfileId!;
        string aliceKey = (await auth.ResolveExecutionAuthAsync(YouTube)).CacheIdentityKey;
        string bob = (await SignInAsync(auth, "id-2", "Bob", "acct_b", "bob")).Import.ProfileId!;

        ResolvedExecutionAuth bound = await auth.ResolveExecutionAuthAsync(YouTube, boundProfileId: alice);
        Assert.Equal(alice, bound.SavedProfile!.ProfileId);
        Assert.Equal(aliceKey, bound.CacheIdentityKey);
        Assert.Contains("alice", await ReadLeaseAsync(auth, alice));

        await auth.SwitchActiveProfileAsync(YouTube, alice);
        Assert.Equal(aliceKey, (await auth.ResolveExecutionAuthAsync(YouTube)).CacheIdentityKey);

        // A new task goes to the account that parsed it, or the active one when that is unknown.
        Assert.Equal(bob, await auth.ResolveBindingAsync(YouTube, bob));
        Assert.Equal(alice, await auth.ResolveBindingAsync(YouTube, "gone"));
    }

    [Fact]
    public async Task Delete_RemovesCookies_AndNeverLendsAnotherAccountToABoundTask()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        (AuthService auth, SqliteDatabase db, _) = await CreateAsync(sb);
        string alice = (await SignInAsync(auth, "id-1", "Alice", "acct_a", "alice")).Import.ProfileId!;
        await SignInAsync(auth, "id-2", "Bob", "acct_b", "bob");

        Assert.Equal("acct_a", await auth.DeleteProfileAsync(alice));
        Assert.False(File.Exists(Path.Combine(sb.Paths.AuthDir, $"{alice}.dpapi")));
        Assert.Single(await db.ListAccountProfilesAsync(YouTube));

        ResolvedExecutionAuth bound = await auth.ResolveExecutionAuthAsync(YouTube, boundProfileId: alice);
        Assert.True(bound.BoundAccountMissing);
        Assert.Null(bound.SavedProfile);
        (CookieRunfileLease? lease, _) = await auth.LeaseWritableCookieRunfileAsync(YouTube, boundProfileId: alice);
        Assert.Null(lease);

        // A guest task needs no account.
        Assert.False((await auth.ResolveExecutionAuthAsync(YouTube, forceGuestMode: true, boundProfileId: alice)).BoundAccountMissing);
        Assert.Null(await auth.DeleteProfileAsync(alice));
    }

    [Fact]
    public async Task TaskOfADeletedAccount_StopsForAttention_WithoutRunningYtDlp()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        (AuthService auth, SqliteDatabase db, SettingsService settings) = await CreateAsync(sb);
        settings.Update(s => s with { PotEnabled = false, FirstRoute = RouteIdentityKind.Account, SwitchRouteOnFailure = false });
        await SignInAsync(auth, "id-2", "Bob", "acct_b", "bob");

        int runs = 0;
        var obs = new ObservabilityService(sb.Paths);
        var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
        var pot = new PotSupervisor(sb.Paths, toolchain, obs, settings);
        var diag = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault());
        var gatekeeper = new NetworkGatekeeper(settings);
        var extractor = new ExtractionCoordinator(sb.Paths, settings, auth, toolchain, pot, diag, obs, gatekeeper)
        {
            ProcessRunnerOverride = (_, _, _, _, _, _) =>
            {
                runs++;
                return Task.FromResult(new ProcessRunResult(ExitCode: 1, Cancelled: false, OutputLines: []));
            },
        };
        var post = new PostProcessor(sb.Paths, toolchain, new MediaInspector(sb.Paths, toolchain));
        await using var engine = new DownloadEngine(sb.Paths, settings, db, auth, toolchain, pot, extractor, post, diag, obs, gatekeeper);
        var done = new TaskCompletionSource<TaskRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.TaskUpdated += rec =>
        {
            if (rec.Status is TaskStatusKind.AttentionNeeded or TaskStatusKind.Failed or TaskStatusKind.Completed)
            {
                done.TrySetResult(rec);
            }
        };

        EffectiveIntent intent = IntentCascade.Collapse(GlobalDefaultsConfig.CreateDefault(Path.Combine(sb.RootDir, "dl"))) with
        {
            AccountProfileId = "deleted-account",
        };
        await engine.EnqueueAsync(UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY"), intent, null, null);
        TaskRecord final = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(TaskStatusKind.AttentionNeeded, final.Status);
        Assert.Equal("account_removed", final.StatusDetailCode);
        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task OldDatabase_GetsNewColumns_AndItsAccountsCountAsImported()
    {
        using var sb = new TestSandbox();
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        string file = Directory.EnumerateFiles(sb.RootDir, "*.db", SearchOption.AllDirectories).Single();
        await using (var conn = new SqliteConnection($"Data Source={file};Pooling=False"))
        {
            await conn.OpenAsync();
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                DROP TABLE account_profiles;
                CREATE TABLE account_profiles (
                    profile_id TEXT PRIMARY KEY, platform TEXT NOT NULL, label TEXT NOT NULL, dpapi_file_name TEXT NOT NULL,
                    sabr_only INTEGER NOT NULL DEFAULT 0, is_active INTEGER NOT NULL DEFAULT 0,
                    created_at_utc TEXT NOT NULL, updated_at_utc TEXT NOT NULL);
                DELETE FROM schema_migrations WHERE version = 3;
                """;
            await cmd.ExecuteNonQueryAsync();
            cmd.CommandText = "INSERT INTO account_profiles VALUES ('old', $p, 'Main', 'old.dpapi', 1, 1, '2026-10-01T00:00:00Z', '2026-10-01T00:00:00Z');";
            cmd.Parameters.AddWithValue("$p", PlatformText());
            await cmd.ExecuteNonQueryAsync();
        }

        var upgraded = new SqliteDatabase(sb.Paths);
        await upgraded.InitializeAsync();
        await upgraded.InitializeAsync();

        AccountProfileRecord old = Assert.Single(await upgraded.ListAccountProfilesAsync(YouTube));
        Assert.Equal("Main", old.Label);
        Assert.True(old.SabrOnly);
        Assert.Equal(AccountSourceKind.Imported, old.Source);
        Assert.Equal(1, old.LoginGeneration);
        Assert.Null(old.BrowserProfileName);
    }

    [Fact]
    public async Task ADifferentAccount_IsOnlyReported_WhenBothSidesAreKnown()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        (AuthService auth, SqliteDatabase db, _) = await CreateAsync(sb);
        await SignInAsync(auth, "id-1", "Alice", "acct_a", "v1");
        AccountProfileRecord alice = Assert.Single(await db.ListAccountProfilesAsync(YouTube));

        Assert.True(AuthService.IsDifferentAccount(alice, new AccountIdentity("id-2", "Bob", null, null)));
        Assert.False(AuthService.IsDifferentAccount(alice, new AccountIdentity("id-1", "Alice", null, null)));
        Assert.False(AuthService.IsDifferentAccount(alice, null));
        Assert.False(AuthService.IsDifferentAccount(alice with { ExternalIdHash = null }, new AccountIdentity("id-2", "Bob", null, null)));
    }

    [Fact]
    public async Task ImportingNewCookies_ForAnImportedAccount_KeepsTheOneAccount()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        (AuthService auth, SqliteDatabase db, _) = await CreateAsync(sb);
        static string Netscape(string value) =>
            $"# Netscape HTTP Cookie File\n.youtube.com\tTRUE\t/\tTRUE\t4102444800\tLOGIN_INFO\t{value}\n.youtube.com\tTRUE\t/\tTRUE\t4102444800\tSAPISID\tsap\n";

        CookieImportResult first = await auth.ImportCookieTextAsync(YouTube, "File", Netscape("v1"));
        Assert.True(first.Success, first.ErrorDetail);
        CookieImportResult second = await auth.ImportCookieTextAsync(YouTube, "File", Netscape("v2"), first.ProfileId);
        Assert.True(second.Success, second.ErrorDetail);

        AccountProfileRecord only = Assert.Single(await db.ListAccountProfilesAsync(YouTube));
        Assert.Equal(first.ProfileId, only.ProfileId);
        Assert.Equal(AccountSourceKind.Imported, only.Source);
        Assert.Contains("v2", await ReadLeaseAsync(auth, only.ProfileId));
    }

    private static string PlatformText() => "youtube";

    private static async Task<(AuthService Auth, SqliteDatabase Db, SettingsService Settings)> CreateAsync(TestSandbox sb)
    {
        var settings = new SettingsService(sb.Paths);
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        return (new AuthService(sb.Paths, settings, db), db, settings);
    }

    private static CookieEntryData[] Cookies(string value)
    {
        long future = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
        return
        [
            new CookieEntryData(".youtube.com", true, "/", true, future, "LOGIN_INFO", value),
            new CookieEntryData(".youtube.com", true, "/", true, future, "SAPISID", "sap"),
        ];
    }

    private static Task<BrowserSignInResult> SignInAsync(
        AuthService auth, string externalId, string name, string browserProfile, string cookieValue, string? requested = null) =>
        auth.SaveBrowserSignInAsync(YouTube, Cookies(cookieValue), new AccountIdentity(externalId, name, null, null), browserProfile, requested);

    private static async Task<string> ReadLeaseAsync(AuthService auth, string profileId)
    {
        (CookieRunfileLease? lease, string? error) = await auth.LeaseWritableCookieRunfileAsync(YouTube, boundProfileId: profileId);
        Assert.Null(error);
        using (lease)
        {
            return await File.ReadAllTextAsync(lease!.FilePath);
        }
    }
}
