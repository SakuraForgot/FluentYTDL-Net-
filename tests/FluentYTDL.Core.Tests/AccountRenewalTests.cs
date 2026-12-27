using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class AccountRenewalTests
{
    private const AccountPlatformKind YouTube = AccountPlatformKind.YouTube;
    private const string VideoUrl = "https://www.youtube.com/watch?v=WhWc3b3KhnY";
    private const string VideoJson = """
        {"id":"WhWc3b3KhnY","title":"Video","formats":[{"format_id":"18","ext":"mp4","vcodec":"avc1","acodec":"mp4a.40.2","width":640,"height":360,"protocol":"https"}]}
        """;

    [Fact]
    public async Task Renewal_ReplacesCookies_FillsTheName_AndKeepsCachedResults()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb);
        rig.Renewer.Next = _ => SignedIn("new", name: "Alice");
        string key = (await rig.Auth.ResolveExecutionAuthAsync(YouTube)).CacheIdentityKey;

        Assert.Equal(RenewalOutcome.SignedIn, await rig.Sessions.RenewAsync(rig.AccountId, evenIfInUse: false));

        AccountProfileRecord account = await rig.AccountAsync();
        Assert.Equal(AccountSessionState.Ready, account.SessionState);
        Assert.Equal("Alice", account.Label);
        Assert.Contains("new", await rig.ReadVaultAsync());
        Assert.Equal(key, (await rig.Auth.ResolveExecutionAuthAsync(YouTube)).CacheIdentityKey);
    }

    [Theory]
    [InlineData("unreachable", AccountSessionState.Stale)]
    [InlineData("throws", AccountSessionState.Stale)]
    [InlineData("incomplete", AccountSessionState.Stale)]
    [InlineData("signed_out", AccountSessionState.SignInRequired)]
    [InlineData("other_account", AccountSessionState.SignInRequired)]
    public async Task FailedRenewal_KeepsTheOldCookies(string failure, AccountSessionState expected)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb);
        rig.Renewer.Next = _ => failure switch
        {
            "unreachable" => new RenewalCapture(RenewalOutcome.Unreachable, [], null),
            "throws" => throw new InvalidOperationException("browser crashed"),
            "incomplete" => new RenewalCapture(RenewalOutcome.SignedIn, [.. Cookies("new").Skip(1)], null),
            "signed_out" => new RenewalCapture(RenewalOutcome.SignedOut, [], null),
            _ => SignedIn("new", id: "someone-else"),
        };

        await rig.Sessions.RenewAsync(rig.AccountId, evenIfInUse: false);

        Assert.Equal(expected, (await rig.AccountAsync()).SessionState);
        Assert.Contains("old", await rig.ReadVaultAsync());
        Assert.False(rig.Auth.UseGate.IsRenewing(rig.AccountId));
    }

    [Fact]
    public async Task Renewal_WaitsForDownloads_AndHoldsNewOnesBack()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb);
        (CookieRunfileLease? inUse, _) = await rig.Auth.LeaseWritableCookieRunfileAsync(YouTube);
        Assert.Null(await rig.Sessions.RenewAsync(rig.AccountId, evenIfInUse: false));
        Assert.Equal(0, rig.Renewer.Calls);
        inUse!.Dispose();

        var release = new TaskCompletionSource();
        rig.Renewer.NextAsync = async _ =>
        {
            await release.Task;
            return SignedIn("new");
        };
        Task<RenewalOutcome?> first = rig.Sessions.RenewAsync(rig.AccountId, evenIfInUse: false);
        Task<RenewalOutcome?> second = rig.Sessions.RenewAsync(rig.AccountId, evenIfInUse: false);
        while (rig.Renewer.Calls == 0) await Task.Delay(5);

        Assert.Equal(AccountSessionState.Refreshing, (await rig.Auth.GetAuthStatusAsync(YouTube)).Profiles[0].SessionState);
        Task<(CookieRunfileLease? Lease, string? DecryptError)> waiting = rig.Auth.LeaseWritableCookieRunfileAsync(YouTube);
        await Task.Delay(50);
        Assert.False(waiting.IsCompleted);

        release.SetResult();
        using CookieRunfileLease lease = (await waiting).Lease!;
        Assert.Contains("new", await File.ReadAllTextAsync(lease.FilePath));
        await Task.WhenAll(first, second);
        Assert.Equal(1, rig.Renewer.Calls);
    }

    [Fact]
    public async Task Schedule_RenewsTheActiveAccountAfterSixHours_AndOthersAfterADay()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb);
        string other = rig.AccountId;
        string active = (await rig.Auth.SaveBrowserSignInAsync(YouTube, Cookies("b"), new AccountIdentity("id-2", null, null, null), "acct_b")).Import.ProfileId!;
        await rig.Auth.ImportCookieTextAsync(AccountPlatformKind.X, "x", ".x.com\tTRUE\t/\tTRUE\t0\tauth_token\ta\n.x.com\tTRUE\t/\tTRUE\t0\tct0\tb\n");
        rig.Renewer.Next = _ => new RenewalCapture(RenewalOutcome.Unreachable, [], null);

        async Task<string[]> PassAsync(double hours)
        {
            rig.Clock.Now += TimeSpan.FromHours(hours);
            rig.Renewer.Accounts.Clear();
            await rig.Sessions.RenewDueAsync();
            return [.. rig.Renewer.Accounts];
        }

        Assert.Empty(await PassAsync(1));
        Assert.Equal([active], await PassAsync(5.5));
        Assert.Empty(await PassAsync(0.5));
        Assert.Equal([active], await PassAsync(0.6));
        Assert.Equal([active, other], await PassAsync(17));

        rig.Settings.Update(s => s with { AutoRenewAccounts = false });
        Assert.Empty(await PassAsync(48));
    }

    [Fact]
    public async Task DeadSession_IsRecoveredOnce_ForAWholeBatchOfFailures()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb);
        rig.Renewer.Next = _ => new RenewalCapture(RenewalOutcome.SignedOut, [], null);

        CookieRunfileLease[] leases = [.. (await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => rig.Auth.LeaseWritableCookieRunfileAsync(YouTube)))).Select(l => l.Lease!)];
        foreach (CookieRunfileLease lease in leases)
        {
            EndSession(lease.FilePath);
            Assert.True(lease.SessionLost);
            lease.Dispose();
        }

        bool[] recovered = await Task.WhenAll(leases.Select(l => rig.Sessions.RecoverAsync(l)));
        Assert.All(recovered, Assert.False);
        Assert.Equal(1, rig.Renewer.Calls);
        Assert.Equal(AccountSessionState.SignInRequired, (await rig.AccountAsync()).SessionState);
    }

    [Theory]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    public async Task Extraction_RunsOnceMore_OnlyWhenTheRenewalWorked(bool renewable, int expectedRuns)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb);
        rig.Renewer.Next = _ => renewable ? SignedIn("new") : new RenewalCapture(RenewalOutcome.SignedOut, [], null);
        List<string> cookiesSeen = [];
        ExtractionCoordinator extractor = rig.CreateExtractor((args) =>
        {
            string file = args[args.ToList().IndexOf("--cookies") + 1];
            string text = File.ReadAllText(file);
            cookiesSeen.Add(text);
            if (text.Contains("new", StringComparison.Ordinal))
            {
                return new ProcessRunResult(0, false, [VideoJson]);
            }

            EndSession(file);
            return new ProcessRunResult(1, false, ["WARNING: The provided YouTube account cookies are no longer valid.", "ERROR: [youtube] Sign in to confirm you're not a bot"]);
        });

        ParsedUrlTarget target = UrlTargetParser.ParseSingle(VideoUrl);
        if (renewable)
        {
            Assert.Equal("Video", (await extractor.ExtractSingleAsync(target)).Summary.Title);
        }
        else
        {
            ExtractionException ex = await Assert.ThrowsAsync<ExtractionException>(() => extractor.ExtractSingleAsync(target));
            Assert.Equal("cookie_expired", ex.Diagnosis.Code);
        }

        Assert.Equal(expectedRuns, cookiesSeen.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Extraction_StopsTheSignedOutRun_AsSoonAsTheAccountIsRenewed_AndKeepsItOtherwise(bool renewable)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb);
        rig.Renewer.Next = _ => renewable ? SignedIn("new") : new RenewalCapture(RenewalOutcome.SignedOut, [], null);
        rig.Clock.Now += TimeSpan.FromMinutes(1); // The renewal comes after the cookies were handed out.
        int runs = 0;
        bool stopped = false;
        var extractor = new ExtractionCoordinator(sb.Paths, rig.Settings, rig.Auth, rig.Toolchain, rig.Pot, rig.Diagnostics, rig.Observability, rig.Gatekeeper)
        {
            Sessions = rig.Sessions,
            ProcessRunnerOverride = async (_, _, _, _, onLine, ct) =>
            {
                if (++runs > 1)
                {
                    return new ProcessRunResult(0, false, [VideoJson]);
                }

                const string warning = "WARNING: [youtube] The provided YouTube account cookies are no longer valid.";
                onLine?.Invoke(warning);
                try
                {
                    await Task.Delay(renewable ? 5000 : 300, ct);
                }
                catch (OperationCanceledException)
                {
                    stopped = true;
                    return new ProcessRunResult(-1, true, [warning]);
                }

                return new ProcessRunResult(0, false, [warning, VideoJson]);
            },
        };

        CanonicalMedia media = await extractor.ExtractSingleAsync(UrlTargetParser.ParseSingle(VideoUrl));

        Assert.Equal("Video", media.Summary.Title);
        Assert.Equal(renewable, stopped);
        Assert.Equal(renewable ? 2 : 1, runs);
        Assert.Equal(1, rig.Renewer.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Download_RunsOnceMore_AfterARenewal_ButNeverAThirdTime(bool secondRunDiesToo)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb);
        rig.Settings.Update(s => s with { FirstRoute = RouteIdentityKind.Account, SwitchRouteOnFailure = false });
        rig.Renewer.Next = _ => SignedIn("new");
        ExtractionCoordinator extractor = rig.CreateExtractor(_ => new ProcessRunResult(0, false, [VideoJson]));
        var post = new PostProcessor(sb.Paths, rig.Toolchain, new MediaInspector(sb.Paths, rig.Toolchain));
        await using var engine = new DownloadEngine(sb.Paths, rig.Settings, rig.Db, rig.Auth, rig.Toolchain, rig.Pot, extractor, post, rig.Diagnostics, rig.Observability, rig.Gatekeeper)
        {
            Sessions = rig.Sessions,
        };
        int runs = 0;
        engine.DownloadRunnerOverride = (_, args, _, _, _, _) =>
        {
            string file = args[args.ToList().IndexOf("--cookies") + 1];
            bool dies = ++runs == 1 || secondRunDiesToo;
            if (dies) EndSession(file);
            return Task.FromResult(new ProcessRunResult(1, false, [dies ? "ERROR: Sign in to confirm you're not a bot" : "ERROR: HTTP Error 404: Not Found"]));
        };
        var done = new TaskCompletionSource<TaskRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.TaskUpdated += rec =>
        {
            if (rec.Status is TaskStatusKind.AttentionNeeded or TaskStatusKind.Failed or TaskStatusKind.Completed) done.TrySetResult(rec);
        };

        EffectiveIntent intent = IntentCascade.Collapse(GlobalDefaultsConfig.CreateDefault(Path.Combine(sb.RootDir, "dl")));
        await engine.EnqueueAsync(UrlTargetParser.ParseSingle(VideoUrl), intent, null, null);
        TaskRecord final = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, runs);
        Assert.Equal(1, rig.Renewer.Calls);
        Assert.Equal(secondRunDiesToo, final.StatusDetailCode == "cookie_expired");
    }

    [Fact]
    public async Task ImportedCookies_TakeYtDlpsUpdates_ButNotASignedOutOrOutdatedCopy()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb, imported: true);

        async Task RunAsync(Action<string> ytDlp)
        {
            (CookieRunfileLease? lease, _) = await rig.Auth.LeaseWritableCookieRunfileAsync(YouTube);
            ytDlp(lease!.FilePath);
            lease.Dispose();
        }

        await RunAsync(f => File.WriteAllText(f, File.ReadAllText(f).Replace("old", "rotated", StringComparison.Ordinal)));
        Assert.Contains("rotated", await rig.ReadVaultAsync());
        await RunAsync(EndSession);
        await RunAsync(f => File.WriteAllText(f, "# Netscape HTTP Cookie File\n"));
        Assert.Contains("rotated", await rig.ReadVaultAsync());

        (CookieRunfileLease? early, _) = await rig.Auth.LeaseWritableCookieRunfileAsync(YouTube);
        await RunAsync(f => File.WriteAllText(f, File.ReadAllText(f).Replace("rotated", "newest", StringComparison.Ordinal)));
        File.WriteAllText(early!.FilePath, File.ReadAllText(early.FilePath).Replace("rotated", "late", StringComparison.Ordinal));
        early.Dispose();
        Assert.Contains("newest", await rig.ReadVaultAsync());

        Assert.Null(await rig.Sessions.RenewAsync(rig.AccountId, evenIfInUse: false));
        Assert.Equal(AccountSessionState.Imported, (await rig.Auth.GetAuthStatusAsync(YouTube)).Profiles[0].SessionState);
    }

    [Fact]
    public async Task BrowserAccounts_NeverTakeYtDlpsCopy()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var sb = new TestSandbox();
        await using Rig rig = await Rig.CreateAsync(sb);
        (CookieRunfileLease? lease, _) = await rig.Auth.LeaseWritableCookieRunfileAsync(YouTube);
        File.WriteAllText(lease!.FilePath, File.ReadAllText(lease.FilePath).Replace("old", "copy", StringComparison.Ordinal));
        lease.Dispose();
        Assert.Contains("old", await rig.ReadVaultAsync());
        Assert.Equal(0, rig.Renewer.Calls);
    }

    private static CookieEntryData[] Cookies(string value)
    {
        long future = DateTimeOffset.UtcNow.AddDays(30).ToUnixTimeSeconds();
        return
        [
            new CookieEntryData(".youtube.com", true, "/", true, future, "LOGIN_INFO", value),
            new CookieEntryData(".youtube.com", true, "/", true, future, "SAPISID", "sap"),
            new CookieEntryData(".youtube.com", true, "/", true, future, "SID", "sid"),
        ];
    }

    private static RenewalCapture SignedIn(string value, string id = "id-1", string? name = null) =>
        new(RenewalOutcome.SignedIn, Cookies(value), new AccountIdentity(id, name, null, null));

    /// <summary>What yt-dlp leaves behind when YouTube ends the session.</summary>
    private static void EndSession(string file) =>
        File.WriteAllLines(file, File.ReadAllLines(file).Where(l => !l.Contains("LOGIN_INFO", StringComparison.Ordinal)));

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeRenewer : IAccountRenewer
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);
        public List<string> Accounts { get; } = [];
        public Func<AccountProfileRecord, RenewalCapture> Next { set => NextAsync = a => Task.FromResult(value(a)); }
        public Func<AccountProfileRecord, Task<RenewalCapture>> NextAsync { get; set; } = _ => throw new InvalidOperationException();

        public Task<RenewalCapture> RenewAsync(AccountProfileRecord account, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            Accounts.Add(account.ProfileId);
            return NextAsync(account);
        }
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required TestSandbox Sandbox { get; init; }
        public required SettingsService Settings { get; init; }
        public required SqliteDatabase Db { get; init; }
        public required AuthService Auth { get; init; }
        public required ObservabilityService Observability { get; init; }
        public required ToolchainManager Toolchain { get; init; }
        public required PotSupervisor Pot { get; init; }
        public required AccountSessionManager Sessions { get; init; }
        public FakeRenewer Renewer { get; private init; } = null!;
        public TestClock Clock { get; private init; } = null!;
        public DiagnosticsEngine Diagnostics { get; } = new(ErrorRuleCatalog.LoadDefault());
        public NetworkGatekeeper Gatekeeper { get; private init; } = null!;
        public string AccountId { get; private set; } = "";

        public static async Task<Rig> CreateAsync(TestSandbox sb, bool imported = false)
        {
            var settings = new SettingsService(sb.Paths);
            settings.Update(s => s with { PotEnabled = false });
            var db = new SqliteDatabase(sb.Paths);
            await db.InitializeAsync();
            var auth = new AuthService(sb.Paths, settings, db);
            var obs = new ObservabilityService(sb.Paths);
            var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
            var renewer = new FakeRenewer();
            var clock = new TestClock();
            var rig = new Rig
            {
                Sandbox = sb,
                Settings = settings,
                Db = db,
                Auth = auth,
                Observability = obs,
                Toolchain = toolchain,
                Pot = new PotSupervisor(sb.Paths, toolchain, obs, settings),
                Gatekeeper = new NetworkGatekeeper(settings),
                Renewer = renewer,
                Clock = clock,
                Sessions = new AccountSessionManager(auth, settings, obs, renewer, clock),
            };
            rig.AccountId = imported
                ? (await auth.ImportCookieTextAsync(YouTube, "Imported", AuthService.FormatNetscapeCookies(Cookies("old")))).ProfileId!
                : (await auth.SaveBrowserSignInAsync(YouTube, Cookies("old"), new AccountIdentity("id-1", null, null, null), "acct_a")).Import.ProfileId!;
            return rig;
        }

        public ExtractionCoordinator CreateExtractor(Func<IReadOnlyList<string>, ProcessRunResult> run) =>
            new(Sandbox.Paths, Settings, Auth, Toolchain, Pot, Diagnostics, Observability, Gatekeeper)
            {
                Sessions = Sessions,
                ProcessRunnerOverride = (_, args, _, _, _, _) => Task.FromResult(run(args)),
            };

        public async Task<AccountProfileRecord> AccountAsync() => (await Auth.FindProfileAsync(AccountId))!;

        public async Task<string> ReadVaultAsync()
        {
            (CookieRunfileLease? lease, _) = await Auth.LeaseWritableCookieRunfileAsync(YouTube, boundProfileId: AccountId);
            using (lease)
            {
                return await File.ReadAllTextAsync(lease!.FilePath);
            }
        }

        public ValueTask DisposeAsync()
        {
            Sessions.Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
