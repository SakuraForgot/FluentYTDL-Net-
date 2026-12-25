using System.Text.Json;
using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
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

public sealed class GuestModeExtractionTests
{
    private const string YoutubeWatchUrl = "https://www.youtube.com/watch?v=WhWc3b3KhnY";
    private const string ValidYtCookies = ".youtube.com\tTRUE\t/\tTRUE\t0\tLOGIN_INFO\tvalid_tok\n.youtube.com\tTRUE\t/\tTRUE\t1893456000\tSAPISID\tvalid_sap\n";

    [Fact]
    public async Task Native360pSabrWarning_WhenRetryDoesNotImproveQuality_DoesNotPoisonAccountOrGuestSabrFlag()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var settings = new SettingsService(sb.Paths);
        settings.Update(s => s with { PotEnabled = false });
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var auth = new AuthService(sb.Paths, settings, db);
        CookieImportResult imported = await auth.ImportCookieTextAsync(AccountPlatformKind.YouTube, "MainYT", ValidYtCookies);
        Assert.True(imported.Success);

        const string json360 = """
            {"id":"WhWc3b3KhnY","title":"Native 360p Video","formats":[{"format_id":"18","ext":"mp4","vcodec":"avc1","acodec":"mp4a.40.2","width":640,"height":360,"protocol":"https"}]}
            """;

        int calls = 0;
        var coordinator = CreateCoordinator(sb, settings, auth, (_, args, _, _, _, _) =>
        {
            calls++;
            return Task.FromResult(new ProcessRunResult(
                ExitCode: 0,
                Cancelled: false,
                OutputLines:
                [
                    "WARNING: [youtube] Some tv client https formats have been skipped as they are missing a url. YouTube is forcing SABR streaming for this client.",
                    json360,
                ]));
        });

        ParsedUrlTarget target = UrlTargetParser.ParseSingle(YoutubeWatchUrl);
        var media = await coordinator.ExtractSingleAsync(target, bypassCache: true);

        Assert.Equal(2, calls);
        Assert.Equal(360, media.MaxNominalVideoTier);
        Assert.False(media.ResolvedAsGuest);

        AccountProfileRecord? profileAfter = await auth.GetActiveProfileAsync(AccountPlatformKind.YouTube);
        Assert.NotNull(profileAfter);
        Assert.False(profileAfter!.SabrOnly);
        Assert.False(auth.GuestSessionSabrOnly);
    }

    [Fact]
    public async Task TemporaryGuestMode_IsolatesGuestSabrUpgradeFromSavedAccount_AndHonorsForceGuestLock()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var settings = new SettingsService(sb.Paths);
        settings.Update(s => s with { PotEnabled = false, TemporaryAnonymousMode = true });
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var auth = new AuthService(sb.Paths, settings, db);
        CookieImportResult imported = await auth.ImportCookieTextAsync(AccountPlatformKind.YouTube, "MainYT", ValidYtCookies);
        Assert.True(imported.Success);

        const string json360 = """
            {"id":"WhWc3b3KhnY","title":"Upgraded Video","formats":[{"format_id":"18","ext":"mp4","vcodec":"avc1","acodec":"mp4a.40.2","width":640,"height":360,"protocol":"https"}]}
            """;
        const string json1080 = """
            {"id":"WhWc3b3KhnY","title":"Upgraded Video","formats":[{"format_id":"137","ext":"mp4","vcodec":"avc1","acodec":"none","width":1920,"height":1080,"protocol":"https"}]}
            """;

        List<IReadOnlyList<string>> recordedArgs = [];
        var coordinator = CreateCoordinator(sb, settings, auth, (_, args, _, _, _, _) =>
        {
            recordedArgs.Add(args);
            bool hasWebSafari = args.Any(a => a.Contains("web_safari", StringComparison.Ordinal));
            return Task.FromResult(new ProcessRunResult(
                ExitCode: 0,
                Cancelled: false,
                OutputLines:
                [
                    "WARNING: [youtube] Some tv client https formats have been skipped as they are missing a url. YouTube is forcing SABR streaming for this client.",
                    hasWebSafari ? json1080 : json360,
                ]));
        });

        ParsedUrlTarget target = UrlTargetParser.ParseSingle(YoutubeWatchUrl);
        var guestMedia = await coordinator.ExtractSingleAsync(target);

        Assert.Equal(2, recordedArgs.Count);
        Assert.All(recordedArgs, a => Assert.DoesNotContain("--cookies", a));
        Assert.True(guestMedia.ResolvedAsGuest);
        Assert.Equal("anon", guestMedia.AccountScopeKey);
        Assert.Equal(1080, guestMedia.MaxNominalVideoTier);

        // Guest retry upgrading quality sets session guest flag ONLY, never saved account SabrOnly.
        Assert.True(auth.GuestSessionSabrOnly);
        AccountProfileRecord? savedProfile = await auth.GetActiveProfileAsync(AccountPlatformKind.YouTube);
        Assert.False(savedProfile!.SabrOnly);

        // Toggling TemporaryAnonymousMode off switches execution cleanly back to account mode, unless ForceGuestMode locks guest.
        settings.Update(s => s with { TemporaryAnonymousMode = false });
        ResolvedExecutionAuth accountAuth = await auth.ResolveExecutionAuthAsync(AccountPlatformKind.YouTube, forceGuestMode: null);
        Assert.False(accountAuth.IsEffectiveGuest);
        Assert.False(accountAuth.EffectiveSabrOnly);

        ResolvedExecutionAuth lockedGuestAuth = await auth.ResolveExecutionAuthAsync(AccountPlatformKind.YouTube, forceGuestMode: true);
        Assert.True(lockedGuestAuth.IsEffectiveGuest);
        Assert.Equal("anon", lockedGuestAuth.ScopeKey);

        // Enabling TemporaryAnonymousMode later overrides an earlier non-guest lock so queued tasks never leak cookies.
        settings.Update(s => s with { TemporaryAnonymousMode = true });
        ResolvedExecutionAuth tempOverrideAuth = await auth.ResolveExecutionAuthAsync(AccountPlatformKind.YouTube, forceGuestMode: false);
        Assert.True(tempOverrideAuth.IsEffectiveGuest);
        Assert.True(tempOverrideAuth.IsTemporaryGuestMode);
    }

    [Fact]
    public async Task DownloadEngine_WhenTempGuestEnabledAfterEnqueue_DropsAccountPlanAndReExtractsWithoutCookies()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var settings = new SettingsService(sb.Paths);
        settings.Update(s => s with { PotEnabled = false, MaxConcurrentDownloads = 1 });
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var auth = new AuthService(sb.Paths, settings, db);
        CookieImportResult imported = await auth.ImportCookieTextAsync(AccountPlatformKind.YouTube, "MainYT", ValidYtCookies);
        Assert.True(imported.Success);

        const string json1080 = """
            {"id":"WhWc3b3KhnY","title":"Account 1080p","formats":[{"format_id":"137","ext":"mp4","vcodec":"avc1","acodec":"none","width":1920,"height":1080,"protocol":"https"}]}
            """;
        const string json720Guest = """
            {"id":"WhWc3b3KhnY","title":"Guest 720p","formats":[{"format_id":"22","ext":"mp4","vcodec":"avc1","acodec":"mp4a.40.2","width":1280,"height":720,"protocol":"https"}]}
            """;

        using JsonDocument doc1080 = JsonDocument.Parse(json1080);
        CanonicalMedia accountMedia = CanonicalMediaMapper.MapCanonicalMedia(
            doc1080.RootElement,
            imported.ProfileId!,
            resolvedAsGuest: false);

        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(Path.Combine(sb.RootDir, "dl"));
        EffectiveIntent intent = IntentCascade.Collapse(global) with
        {
            MinAcceptableNominalTier = 1080,
            ForceGuestMode = false,
        };
        ExecutionPlan accountPlan = PlanResolver.ResolvePlan(
            accountMedia,
            intent,
            new RuntimeCapabilities(PotEnabled: false, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true, PotReady: false));
        Assert.True(accountPlan.IsExecutable);

        List<IReadOnlyList<string>> recordedArgs = [];
        var obs = new ObservabilityService(sb.Paths);
        var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
        var pot = new PotSupervisor(sb.Paths, toolchain, obs, settings);
        var diag = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault());
        var gatekeeper = new NetworkGatekeeper(settings);
        var extractor = new ExtractionCoordinator(sb.Paths, settings, auth, toolchain, pot, diag, obs, gatekeeper)
        {
            ProcessRunnerOverride = (_, args, _, _, _, _) =>
            {
                recordedArgs.Add(args);
                return Task.FromResult(new ProcessRunResult(ExitCode: 0, Cancelled: false, OutputLines: [json720Guest]));
            },
        };
        var inspector = new MediaInspector(sb.Paths, toolchain);
        var post = new PostProcessor(sb.Paths, toolchain, inspector);
        await using var engine = new DownloadEngine(sb.Paths, settings, db, auth, toolchain, pot, extractor, post, diag, obs, gatekeeper);

        // Turn on TemporaryAnonymousMode BEFORE queued task executes (using Gatekeeper pause or immediate setting update).
        settings.Update(s => s with { TemporaryAnonymousMode = true });

        var doneTcs = new TaskCompletionSource<TaskRecord>(TaskCreationOptions.RunContinuationsAsynchronously);
        engine.TaskUpdated += rec =>
        {
            if (rec.Status is TaskStatusKind.AttentionNeeded or TaskStatusKind.Failed or TaskStatusKind.Completed)
            {
                doneTcs.TrySetResult(rec);
            }
        };

        ParsedUrlTarget target = UrlTargetParser.ParseSingle(YoutubeWatchUrl);
        await engine.EnqueueAsync(target, intent, accountMedia, accountPlan);

        TaskRecord finalRecord = await doneTcs.Task.WaitAsync(TimeSpan.FromSeconds(10));

        // Re-extracted as guest (no --cookies), discovered only 720p < 1080 floor, and stopped before downloading!
        Assert.Single(recordedArgs);
        Assert.DoesNotContain("--cookies", recordedArgs[0]);
        Assert.Equal(TaskStatusKind.AttentionNeeded, finalRecord.Status);
        Assert.Equal("quality_below_floor", finalRecord.StatusDetailCode);
        Assert.False(string.IsNullOrEmpty(finalRecord.ExecutionPlanJson));
        Assert.Contains("\"blockedReasonCode\":\"quality_below_floor\"", finalRecord.ExecutionPlanJson);
    }

    private static ExtractionCoordinator CreateCoordinator(
        TestSandbox sb,
        SettingsService settings,
        AuthService auth,
        Func<string, IReadOnlyList<string>, string, AppPaths, Action<string>?, CancellationToken, Task<ProcessRunResult>> runner)
    {
        var obs = new ObservabilityService(sb.Paths);
        var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
        var pot = new PotSupervisor(sb.Paths, toolchain, obs, settings);
        var diag = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault());
        var gatekeeper = new NetworkGatekeeper(settings);
        return new ExtractionCoordinator(sb.Paths, settings, auth, toolchain, pot, diag, obs, gatekeeper)
        {
            ProcessRunnerOverride = runner,
        };
    }
}
