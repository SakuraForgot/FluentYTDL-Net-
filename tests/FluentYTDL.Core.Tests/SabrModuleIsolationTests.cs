using System.Net;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Sabr;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class SabrModuleIsolationTests
{
    private const string YoutubeWatchUrl = "https://www.youtube.com/watch?v=WhWc3b3KhnY";
    private const string ValidYtCookies = ".youtube.com\tTRUE\t/\tTRUE\t0\tLOGIN_INFO\tvalid_tok\n.youtube.com\tTRUE\t/\tTRUE\t1893456000\tSAPISID\tvalid_sap\n";

    [Fact]
    public async Task ToolchainManager_SabrChannel_FallsBackToOfficialStableWhenPolicyDisabled()
    {
        Assert.Equal(("SakuraForgot", "yt-dlp-sabr-fix"), YouTubeSabrModule.ResolveYtDlpRepository(YtDlpChannelKind.Sabr));
        Assert.Equal(("yt-dlp", "yt-dlp"), YouTubeSabrModule.ResolveYtDlpRepository(YtDlpChannelKind.Sabr, YouTubeSabrPolicy.Disabled));

        using var sb = new TestSandbox();
        Uri? requestedUri = null;
        var handler = new StubHttpMessageHandler(req =>
        {
            requestedUri = req.RequestUri;
            const string releaseJson = """
                {
                  "tag_name": "2026.11.20",
                  "html_url": "https://github.com/yt-dlp/yt-dlp/releases/tag/2026.11.20",
                  "assets": [
                    {
                      "name": "yt-dlp.exe",
                      "browser_download_url": "https://github.com/yt-dlp/yt-dlp/releases/download/2026.11.20/yt-dlp.exe"
                    }
                  ]
                }
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(releaseJson, Encoding.UTF8, "application/json"),
            };
        });
        using var http = new HttpClient(handler);
        var manager = new ToolchainManager(sb.Paths, httpClient: http)
        {
            SabrPolicy = YouTubeSabrPolicy.Disabled,
        };

        ToolReleaseCheckResult res = await manager.CheckToolUpdateAsync(
            ExternalToolKind.YtDlp,
            YtDlpChannelKind.Sabr,
            forceRefresh: true);

        Assert.NotNull(requestedUri);
        Assert.Contains("/repos/yt-dlp/yt-dlp/releases/latest", requestedUri!.AbsolutePath, StringComparison.Ordinal);
        Assert.Equal("2026.11.20", res.LatestVersion);
    }

    [Fact]
    public async Task AuthService_And_CliBuilders_IgnoreSabrFallbackAndPrefixStrippingWhenDisabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var settings = new SettingsService(sb.Paths);
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var auth = new AuthService(sb.Paths, settings, db, sabrPolicy: YouTubeSabrPolicy.Disabled);

        CookieImportResult imported = await auth.ImportCookieTextAsync(AccountPlatformKind.YouTube, "MainYT", ValidYtCookies);
        Assert.True(imported.Success);
        Assert.False(string.IsNullOrEmpty(imported.ProfileId));
        await auth.MarkProfileSabrOnlyAsync(imported.ProfileId!, true);

        ResolvedExecutionAuth accountAuth = await auth.ResolveExecutionAuthAsync(AccountPlatformKind.YouTube);
        Assert.False(accountAuth.EffectiveSabrOnly);

        auth.SetGuestSessionSabrOnly(true);
        Assert.False(auth.GuestSessionSabrOnly);
        ResolvedExecutionAuth guestAuth = await auth.ResolveExecutionAuthAsync(AccountPlatformKind.YouTube, forceGuestMode: true);
        Assert.False(guestAuth.EffectiveSabrOnly);

        var toolchain = new ToolchainManager(sb.Paths);
        AppSettings appSettings = AppSettings.CreateDefault(Path.Combine(sb.RootDir, "out"));
        ParsedUrlTarget target = UrlTargetParser.ParseSingle(YoutubeWatchUrl);

        IReadOnlyList<string> discoveryArgs = DiscoveryCommandBuilder.BuildArguments(
            target,
            appSettings,
            sb.Paths,
            toolchain,
            "http://127.0.0.1:4416",
            potReady: true,
            accountSabrOnly: true,
            cookieRunfilePath: null,
            isPlaylistFlat: false,
            skipPlaylistAuthCheck: false,
            sabrPolicy: YouTubeSabrPolicy.Disabled);
        Assert.DoesNotContain(discoveryArgs, a => a.Contains("player_client", StringComparison.Ordinal));

        CanonicalMedia media = LoadMedia("yt_ultrawide_hdr_multiaudio.json");
        EffectiveIntent intent = IntentCascade.Collapse(appSettings.DefaultPreset);
        ExecutionPlan plan = PlanResolver.ResolvePlan(
            media,
            intent,
            new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true),
            YouTubeSabrPolicy.Disabled);
        using StagingTransaction staging = StagingTransaction.Create("t-sabr-off", intent.OutputDirectory);

        IReadOnlyList<string> dlArgs = DownloadCommandBuilder.BuildDownloadArguments(
            target,
            plan,
            appSettings,
            sb.Paths,
            toolchain,
            staging,
            "http://127.0.0.1:4416",
            potReady: true,
            accountSabrOnly: true,
            cookieRunfilePath: null,
            sabrPolicy: YouTubeSabrPolicy.Disabled);
        Assert.DoesNotContain(dlArgs, a => a.Contains("player_client", StringComparison.Ordinal));

        const string prefixedLine = "1: {\"id\":\"abc\"}";
        Assert.Equal("{\"id\":\"abc\"}", YouTubeSabrModule.StripOutputLinePrefix(prefixedLine));
        Assert.Equal(prefixedLine, YouTubeSabrModule.StripOutputLinePrefix(prefixedLine, YouTubeSabrPolicy.Disabled));
    }

    [Fact]
    public async Task ExtractionCoordinator_SkipsSabrRetryAndPersistence_WhenSabrPolicyDisabled()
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
        var auth = new AuthService(sb.Paths, settings, db, sabrPolicy: YouTubeSabrPolicy.Disabled);
        CookieImportResult imported = await auth.ImportCookieTextAsync(AccountPlatformKind.YouTube, "MainYT", ValidYtCookies);
        Assert.True(imported.Success);

        const string json360 = """
            {"id":"WhWc3b3KhnY","title":"360p Video","formats":[{"format_id":"18","ext":"mp4","vcodec":"avc1","acodec":"mp4a.40.2","width":640,"height":360,"protocol":"https"}]}
            """;

        int calls = 0;
        var obs = new ObservabilityService(sb.Paths);
        var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
        var pot = new PotSupervisor(sb.Paths, toolchain, obs, settings);
        var diag = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault(), YouTubeSabrPolicy.Disabled);
        var gatekeeper = new NetworkGatekeeper(settings);
        var coordinator = new ExtractionCoordinator(sb.Paths, settings, auth, toolchain, pot, diag, obs, gatekeeper)
        {
            ProcessRunnerOverride = (_, _, _, _, _, _) =>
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
            },
        };

        ParsedUrlTarget target = UrlTargetParser.ParseSingle(YoutubeWatchUrl);
        CanonicalMedia media = await coordinator.ExtractSingleAsync(target, bypassCache: true);

        Assert.Equal(1, calls);
        Assert.Equal(360, media.MaxNominalVideoTier);
        AccountProfileRecord? profileAfter = await auth.GetActiveProfileAsync(AccountPlatformKind.YouTube);
        Assert.NotNull(profileAfter);
        Assert.False(profileAfter!.SabrOnly);
        Assert.False(auth.GuestSessionSabrOnly);
    }

    [Fact]
    public void PlanResolver_DisablesSabrHeuristics_WhileKeepingPotAndMissingPotPermanentSignals()
    {
        GlobalDefaultsConfig global = GlobalDefaultsConfig.CreateDefault(@"C:\Downloads\FluentYTDL");
        EffectiveIntent defaultIntent = IntentCascade.Collapse(global);
        EffectiveIntent clipIntent = defaultIntent with { ClipSection = new ClipSectionExplicit(5, 15, ClipPrecisionMode.Coarse) };
        var healthyEnv = new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: false, AccountSabrRestricted: false, HasAccountCredential: true, PotReady: true);

        CanonicalMedia baseMedia = LoadMedia("yt_sabr_restricted_720p.json");
        VideoStreamFact sabr1080 = baseMedia.VideoStreams[0] with
        {
            FormatId = "s1080",
            Width = 1920,
            Height = 1080,
            ShortEdge = 1080,
            EffectiveShortEdge = 1080,
            NominalTier = 1080,
            Protocol = "sabr",
            VideoBitrateKbps = 5000,
        };
        VideoStreamFact https1080 = sabr1080 with
        {
            FormatId = "h1080",
            Protocol = "https",
            VideoBitrateKbps = 4500,
        };
        CanonicalMedia clipMedia = baseMedia with { VideoStreams = [sabr1080, https1080], MaxNominalVideoTier = 1080 };

        ExecutionPlan clipDefault = PlanResolver.ResolvePlan(clipMedia, clipIntent, healthyEnv, YouTubeSabrPolicy.ExperimentalDefault);
        Assert.Equal("h1080", clipDefault.Video.SelectedFormatId);

        ExecutionPlan clipDisabled = PlanResolver.ResolvePlan(clipMedia, clipIntent, healthyEnv, YouTubeSabrPolicy.Disabled);
        Assert.Equal("s1080", clipDisabled.Video.SelectedFormatId);

        CanonicalMedia sabrMarked720 = LoadMedia("yt_sabr_restricted_720p.json", sabrStderr: true);
        var readyAnonWithSabrFlag = new RuntimeCapabilities(PotEnabled: true, IsAnonymousMode: true, AccountSabrRestricted: true, HasAccountCredential: false, PotReady: true);

        ExecutionPlan sabrBannerDefault = PlanResolver.ResolvePlan(sabrMarked720, defaultIntent, readyAnonWithSabrFlag, YouTubeSabrPolicy.ExperimentalDefault);
        Assert.Equal(QualityRestrictionKind.SabrForced, sabrBannerDefault.QualityCheck.Restriction);
        Assert.Contains(sabrBannerDefault.Diagnostics, d => d.Code == "quality_restricted_hint" && d.SuggestedActionCode == "login_youtube");

        ExecutionPlan sabrBannerDisabled = PlanResolver.ResolvePlan(sabrMarked720, defaultIntent, readyAnonWithSabrFlag, YouTubeSabrPolicy.Disabled);
        Assert.Null(sabrBannerDisabled.QualityCheck.Restriction);
        Assert.DoesNotContain(sabrBannerDisabled.Diagnostics, d => d.Code == "quality_restricted_hint");

        CanonicalMedia missingPot720 = sabrMarked720 with { HasMissingPotStreams = true, MissingPotVideoTier = 2160 };
        ExecutionPlan missingPotPlan = PlanResolver.ResolvePlan(
            missingPot720,
            defaultIntent,
            readyAnonWithSabrFlag with { PotReady = false },
            YouTubeSabrPolicy.Disabled);
        Assert.Equal(QualityRestrictionKind.MissingPot, missingPotPlan.QualityCheck.Restriction);
        Assert.Contains(missingPotPlan.Diagnostics, d => d.Code == "quality_restricted_hint" && d.SuggestedActionCode == "enable_pot");
    }

    [Fact]
    public void DiagnosticsEngine_DoesNotPromoteSabrSymptom_WhenSabrPolicyDisabled()
    {
        const string sabrOutput = """
            WARNING: [youtube] Some tv client https formats have been skipped as they are missing a url. YouTube is forcing SABR streaming for this client.
            ERROR: [youtube] dQw4w9WgXcQ: Requested format is not available. Use --list-formats for a list of available formats
            """;

        ErrorRuleSet rules = ErrorRuleCatalog.LoadDefault();
        var defaultEngine = new DiagnosticsEngine(rules, YouTubeSabrPolicy.ExperimentalDefault);
        var disabledEngine = new DiagnosticsEngine(rules, YouTubeSabrPolicy.Disabled);

        DiagnosisResult defaultDiag = defaultEngine.Diagnose(exitCode: 1, sabrOutput, phase: "download");
        DiagnosisResult disabledDiag = disabledEngine.Diagnose(exitCode: 1, sabrOutput, phase: "download");

        Assert.Equal("sabr_formats_skipped", defaultDiag.Code);
        Assert.Equal("format_unavailable", disabledDiag.Code);
    }

    private static CanonicalMedia LoadMedia(string fixtureName, bool sabrStderr = false)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureName);
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(path));
        return CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "yt:test", sabrDetectedInStderr: sabrStderr);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
