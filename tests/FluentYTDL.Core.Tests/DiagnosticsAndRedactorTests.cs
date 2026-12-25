using System.IO.Compression;
using System.Net;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Tests;

public sealed class DiagnosticsAndRedactorTests
{
    private static readonly DiagnosticsEngine Engine = new(ErrorRuleCatalog.LoadDefault());

    [Fact]
    public void ErrorRuleCatalog_LoadsEmbeddedRules_AndArbitratesPlaylistAuthcheckNetworkCause()
    {
        const string stderr = """
            WARNING: [youtube:tab] PLi8Q0jV2sWRJPJ9kIDl2hIENahq9BP1sm: Unable to download webpage: Connection to www.youtube.com timed out. (connect timeout=15.0). Giving up after 3 retries
            ERROR: [youtube:tab] PLi8Q0jV2sWRJPJ9kIDl2hIENahq9BP1sm: Playlists that require authentication may not extract correctly without a successful webpage download. If you are not downloading private content, or your cookies are only for the first account and channel, pass "--extractor-args youtubetab:skip=authcheck" to skip this check
            """;

        DiagnosisResult diag = Engine.Diagnose(exitCode: 1, stderr, phase: "extract");
        Assert.Equal("connection_timeout", diag.Code);
        Assert.Equal("network", diag.Category);
    }

    [Fact]
    public void DiagnosticsEngine_PrefersJsRuntimeMissingNoteOverStaleToolchain_AndPromotesSabr()
    {
        const string sabrOutput = """
            WARNING: [youtube] Some tv client https formats have been skipped as they are missing a url. YouTube is forcing SABR streaming for this client.
            ERROR: [youtube] dQw4w9WgXcQ: Requested format is not available. Use --list-formats for a list of available formats
            """;

        DiagnosisResult sabrDiag = Engine.Diagnose(exitCode: 1, sabrOutput, phase: "download");
        Assert.Equal("sabr_formats_skipped", sabrDiag.Code);
        Assert.Equal("enable_pot_provider", sabrDiag.FixActionCode);

        const string jsMissingOutput = """
            WARNING: [youtube] No supported JavaScript runtime could be found. Only a limited number of formats will be available.
            ERROR: [youtube] dQw4w9WgXcQ: HTTP Error 403: Forbidden
            """;

        DiagnosisResult jsDiag = Engine.Diagnose(exitCode: 1, jsMissingOutput, phase: "download");
        Assert.Contains("companion_js_runtime_missing", jsDiag.ExtraNoteCodes);
        Assert.Equal("install_js_runtime", jsDiag.FixActionCode);
    }

    [Fact]
    public async Task SensitiveDataRedactor_AndBugBundleExporter_ScrubAllSecretsAndUsernames()
    {
        using var sb = new TestSandbox();
        var obs = new ObservabilityService(sb.Paths);
        obs.Log(
            TraceLogLevel.Info,
            "test",
            $"proxy=http://alice:supersecret@127.0.0.1:8080 path=C:\\Users\\{Environment.UserName}\\Desktop\\cookies.txt poToken=abc123def __Secure-1PSID=verysecretcookie");

        IReadOnlyList<TraceLogEntry> recent = obs.GetRecentEntries();
        string msg = recent[0].Message;
        Assert.DoesNotContain("supersecret", msg);
        Assert.DoesNotContain("verysecretcookie", msg);
        if (Environment.UserName.Length >= 2)
        {
            Assert.DoesNotContain($"\\{Environment.UserName}\\", msg, StringComparison.OrdinalIgnoreCase);
        }

        string zipPath = Path.Combine(sb.RootDir, "bug.zip");
        AppSettings settings = AppSettings.CreateDefault(@"C:\dl") with { ProxyAddress = "http://bob:hunter2@127.0.0.1:10808" };
        await BugBundleExporter.ExportAsync(sb.Paths, settings, obs, [], null, zipPath);

        Assert.True(File.Exists(zipPath));
        using ZipArchive zip = ZipFile.OpenRead(zipPath);
        ZipArchiveEntry? entry = zip.GetEntry("settings.redacted.json");
        Assert.NotNull(entry);
        using var reader = new StreamReader(entry!.Open());
        string json = reader.ReadToEnd();
        Assert.DoesNotContain("hunter2", json);
        Assert.Contains("***:***@", json);
    }

    [Fact]
    public void BotCheckCurlyApostrophe_EffectiveSystemProxy_AndTempGuestNotes_WorkTogether()
    {
        AppSettings systemProxySettings = AppSettings.CreateDefault(@"C:\dl") with { ProxyMode = ProxyModeKind.System };
        var loopProxy = new StubWebProxy(new Uri("http://127.0.0.1:10808"));
        Assert.True(EffectiveProxyDetector.HasEffectiveProxy(systemProxySettings, systemProxy: loopProxy, getEnvironmentVariable: _ => null));

        AppSettings directSettings = systemProxySettings with { ProxyMode = ProxyModeKind.Off };
        Assert.False(EffectiveProxyDetector.HasEffectiveProxy(directSettings, systemProxy: loopProxy, getEnvironmentVariable: _ => "http://127.0.0.1:10808"));

        const string stderr = "ERROR: [youtube] WhWc3b3KhnY: Sign in to confirm you\u2019re not a bot. Use --cookies-from-browser or --cookies for the authentication.";
        var ctx = new DiagnosticRuntimeContext(
            IsEffectiveGuest: true,
            IsTemporaryGuestMode: true,
            HasSavedAccount: true,
            HasEffectiveProxy: EffectiveProxyDetector.HasEffectiveProxy(systemProxySettings, systemProxy: loopProxy, getEnvironmentVariable: _ => null));

        DiagnosisResult diag = Engine.Diagnose(exitCode: 1, stderr, phase: "parse", runtimeContext: ctx);

        Assert.Equal("bot_check_sign_in", diag.Code);
        Assert.Equal("exit_guest_mode", diag.FixActionCode);
        Assert.Equal(DiagnosticSeverityKind.Recoverable, diag.Severity);
        Assert.Contains("guest_temp_mode_active", diag.ExtraNoteCodes);
        Assert.Contains("guest_proxy_bot_wall", diag.ExtraNoteCodes);
    }

    [Fact]
    public void ObservabilityService_PreloadsDiskJsonlOnRestart_WithMonotonicSeq_AndExtractsErrorSummary()
    {
        using var sb = new TestSandbox();
        using (var firstSession = new ObservabilityService(sb.Paths, "sess-1"))
        {
            firstSession.Log(TraceLogLevel.Warning, "extract", "WARNING: [youtube] retrying");
            firstSession.Log(TraceLogLevel.Error, "download.failed", "ERROR: HTTP Error 403: Forbidden");
        }

        using var secondSession = new ObservabilityService(sb.Paths, "sess-2");
        TraceLogEntry third = secondSession.Log(TraceLogLevel.Info, "app", "restarted");

        IReadOnlyList<TraceLogEntry> recent = secondSession.GetRecentEntries(10);
        Assert.Equal(3, recent.Count);
        Assert.Equal("sess-1", recent[0].SessionId);
        Assert.Equal(TraceLogLevel.Error, recent[1].Level);
        Assert.Equal("sess-2", recent[2].SessionId);
        Assert.True(recent[0].Seq < recent[1].Seq && recent[1].Seq < third.Seq);

        string summary = ObservabilityService.ExtractCompactErrorSummary("""
            [youtube] abc: Downloading webpage
            WARNING: [youtube] Some client formats skipped
            ERROR: [youtube] abc: Sign in to confirm you're not a bot
            """);
        Assert.Contains("WARNING:", summary);
        Assert.Contains("ERROR: [youtube] abc: Sign in", summary);
        Assert.DoesNotContain("Downloading webpage", summary);
    }

    private sealed class StubWebProxy(Uri proxyUri) : IWebProxy
    {
        public ICredentials? Credentials { get; set; }
        public Uri? GetProxy(Uri destination) => proxyUri;
        public bool IsBypassed(Uri host) => false;
    }
}
