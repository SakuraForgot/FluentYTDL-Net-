using FluentYTDL.Contracts.Auth;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Auth;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class ChannelAndPlaylistStreamTests
{
    [Fact]
    public async Task StreamPlaylistAsync_WhenCancelledBeforeFirstItem_ThrowsOperationCanceledWithoutLoggingError()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        var (extractor, obs, _, _) = await CreateExtractorAsync(
            sb,
            (_, _, _, _, _, _) => Task.FromResult(new ProcessRunResult(ExitCode: -1, Cancelled: true, OutputLines: [])));

        ParsedUrlTarget target = UrlTargetParser.ParseSingle("https://www.youtube.com/@ooo0eve0ooo/shorts");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            extractor.StreamPlaylistAsync(target, _ => Task.CompletedTask));

        Assert.DoesNotContain(obs.GetRecentEntries(50), e => e.Category == "extract.playlist_failed");
    }

    [Fact]
    public async Task StreamPlaylistAsync_WhenCancelledMidStream_ThrowsOperationCanceledAndDoesNotCachePartialList()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        int calls = 0;
        using var cts = new CancellationTokenSource();

        var (extractor, _, _, _) = await CreateExtractorAsync(
            sb,
            (_, _, _, _, onLine, _) =>
            {
                calls++;
                if (calls == 1)
                {
                    const string item1 = """{"id":"vid00000001","title":"Video 1","playlist_title":"Eve - Videos","playlist_uploader":"Eve","playlist_index":1}""";
                    const string item2 = """{"id":"vid00000002","title":"Video 2","playlist_title":"Eve - Videos","playlist_uploader":"Eve","playlist_index":2}""";
                    onLine?.Invoke(item1);
                    onLine?.Invoke(item2);
                    cts.Cancel();
                    return Task.FromResult(new ProcessRunResult(ExitCode: -1, Cancelled: true, OutputLines: [item1, item2]));
                }

                const string full1 = """{"id":"vid00000001","title":"Video 1","playlist_title":"Eve - Videos","playlist_uploader":"Eve","playlist_index":1}""";
                const string full2 = """{"id":"vid00000002","title":"Video 2","playlist_title":"Eve - Videos","playlist_uploader":"Eve","playlist_index":2}""";
                const string full3 = """{"id":"vid00000003","title":"Video 3","playlist_title":"Eve - Videos","playlist_uploader":"Eve","playlist_index":3}""";
                onLine?.Invoke(full1);
                onLine?.Invoke(full2);
                onLine?.Invoke(full3);
                return Task.FromResult(new ProcessRunResult(ExitCode: 0, Cancelled: false, OutputLines: [full1, full2, full3]));
            });

        ParsedUrlTarget target = UrlTargetParser.ParseSingle("https://www.youtube.com/@ooo0eve0ooo/videos");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            extractor.StreamPlaylistAsync(target, _ => Task.CompletedTask, ct: cts.Token));

        List<MediaSummary> secondRunItems = [];
        int total = await extractor.StreamPlaylistAsync(
            target,
            item =>
            {
                secondRunItems.Add(item);
                return Task.CompletedTask;
            });

        Assert.Equal(2, calls);
        Assert.Equal(3, total);
        Assert.Equal(3, secondRunItems.Count);
    }

    [Fact]
    public async Task ManagedProcessRunner_WhenCancelled_SetsCancelledTrueReliably()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        string cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));

        ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(
            cmdExe,
            ["/c", "ping -n 10 127.0.0.1"],
            sb.RootDir,
            sb.Paths,
            ct: cts.Token);

        Assert.True(res.Cancelled);
        Assert.Equal(-1, res.ExitCode);
    }

    [Fact]
    public async Task StreamPlaylistAsync_WhenChannelTabMissing_ReturnsZeroAndCaches_WhileStillThrowingOn404()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        int missingTabCalls = 0;
        var (extractor, _, _, _) = await CreateExtractorAsync(
            sb,
            (_, args, _, _, _, _) =>
            {
                string url = args[^1];
                if (url.Contains("@ooo0eve0ooo", StringComparison.OrdinalIgnoreCase))
                {
                    missingTabCalls++;
                    return Task.FromResult(new ProcessRunResult(
                        ExitCode: 1,
                        Cancelled: false,
                        OutputLines: ["ERROR: [youtube:tab] @ooo0eve0ooo: This channel does not have a streams tab"]));
                }

                return Task.FromResult(new ProcessRunResult(
                    ExitCode: 1,
                    Cancelled: false,
                    OutputLines: ["ERROR: [youtube:tab] @nonexistent_channel: HTTP Error 404: Not Found."]));
            });

        ParsedUrlTarget missingStreams = UrlTargetParser.ParseSingle("https://www.youtube.com/@ooo0eve0ooo/streams");
        List<MediaSummary> items = [];
        int firstCount = await extractor.StreamPlaylistAsync(
            missingStreams,
            item =>
            {
                items.Add(item);
                return Task.CompletedTask;
            });
        int secondCount = await extractor.StreamPlaylistAsync(
            missingStreams,
            item =>
            {
                items.Add(item);
                return Task.CompletedTask;
            });

        Assert.Equal(0, firstCount);
        Assert.Equal(0, secondCount);
        Assert.Empty(items);
        Assert.Equal(1, missingTabCalls);

        ParsedUrlTarget notFoundChannel = UrlTargetParser.ParseSingle("https://www.youtube.com/@nonexistent_channel/streams");
        ExtractionException ex = await Assert.ThrowsAsync<ExtractionException>(() =>
            extractor.StreamPlaylistAsync(notFoundChannel, _ => Task.CompletedTask));
        Assert.Equal("http_404_not_found", ex.Diagnosis.Code);
    }

    [Fact]
    public async Task StreamPlaylistAsync_CachesCompletedResultsPerAuthIdentity_AndRefreshesOnBypassOrAuthChange()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        int calls = 0;
        var (extractor, _, settings, auth) = await CreateExtractorAsync(
            sb,
            (_, _, _, _, onLine, _) =>
            {
                calls++;
                string item1 = """{"id":"vid11111111","title":"First Video","playlist_title":"Google - Videos","playlist_uploader":"Google","playlist_index":1}""";
                string item2 = """{"id":"vid22222222","title":"Second Video","playlist_title":"Google - Videos","playlist_uploader":"Google","playlist_index":2}""";
                onLine?.Invoke(item1);
                onLine?.Invoke(item2);
                return Task.FromResult(new ProcessRunResult(ExitCode: 0, Cancelled: false, OutputLines: [item1, item2]));
            });

        const string validYtCookies = ".youtube.com\tTRUE\t/\tTRUE\t0\tLOGIN_INFO\tvalid_tok\n.youtube.com\tTRUE\t/\tTRUE\t1893456000\tSAPISID\tvalid_sap\n";
        CookieImportResult imported = await auth.ImportCookieTextAsync(AccountPlatformKind.YouTube, "MainYT", validYtCookies);
        Assert.True(imported.Success);

        ParsedUrlTarget target = UrlTargetParser.ParseSingle("https://www.youtube.com/@Google/videos");

        // 1. Cold run populates cache.
        List<MediaSummary> run1 = [];
        string? title1 = null;
        string? uploader1 = null;
        int count1 = await extractor.StreamPlaylistAsync(
            target,
            item => { run1.Add(item); return Task.CompletedTask; },
            onPlaylistMeta: (t, u) => { title1 ??= t; uploader1 ??= u; });
        Assert.Equal(1, calls);
        Assert.Equal(2, count1);
        Assert.Equal("Google - Videos", title1);
        Assert.Equal("Google", uploader1);

        // 2. Second call replays cached snapshot without invoking yt-dlp again.
        List<MediaSummary> run2 = [];
        string? title2 = null;
        string? uploader2 = null;
        int count2 = await extractor.StreamPlaylistAsync(
            target,
            item => { run2.Add(item); return Task.CompletedTask; },
            onPlaylistMeta: (t, u) => { title2 ??= t; uploader2 ??= u; });
        Assert.Equal(1, calls);
        Assert.Equal(2, count2);
        Assert.Equal(2, run2.Count);
        Assert.Equal("Google - Videos", title2);
        Assert.Equal("Google", uploader2);

        // 3. Explicit bypassCache forces re-extraction.
        int count3 = await extractor.StreamPlaylistAsync(
            target,
            _ => Task.CompletedTask,
            bypassCache: true);
        Assert.Equal(2, calls);
        Assert.Equal(2, count3);

        // 4. Auth mode flip changes cache key and re-extracts.
        settings.Update(s => s with { TemporaryAnonymousMode = true });
        int count4 = await extractor.StreamPlaylistAsync(
            target,
            _ => Task.CompletedTask);
        Assert.Equal(3, calls);
        Assert.Equal(2, count4);
    }

    [Fact]
    public async Task StreamPlaylistAsync_NormalizesBareCustomPathToVideosTab_WhileParserKeepsOriginalUrl()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        List<string> invokedUrls = [];
        var (extractor, _, _, _) = await CreateExtractorAsync(
            sb,
            (_, args, _, _, onLine, _) =>
            {
                invokedUrls.Add(args[^1]);
                const string item = """{"id":"vid33333333","title":"LTT Video","playlist_title":"LinusTechTips - Videos","playlist_uploader":"LinusTechTips","playlist_index":1}""";
                onLine?.Invoke(item);
                return Task.FromResult(new ProcessRunResult(ExitCode: 0, Cancelled: false, OutputLines: [item]));
            });

        ParsedUrlTarget custom = UrlTargetParser.ParseSingle("https://www.youtube.com/LinusTechTips");
        Assert.Equal(UrlTargetKind.YtCustomPath, custom.TargetKind);
        Assert.Equal("https://www.youtube.com/LinusTechTips", custom.NormalizedUrl);

        int count = await extractor.StreamPlaylistAsync(custom, _ => Task.CompletedTask);
        Assert.Equal(1, count);
        string invoked = Assert.Single(invokedUrls);
        Assert.Equal("https://www.youtube.com/LinusTechTips/videos", invoked);
    }

    [Fact]
    public async Task StreamPlaylistAsync_WithMaxEntries_LimitsYtDlp_AndNeverServesThePartialListAsTheWholeOne()
    {
        using var sb = new TestSandbox();
        List<IReadOnlyList<string>> calls = [];
        var (extractor, _, _, _) = await CreateExtractorAsync(
            sb,
            (_, args, _, _, onLine, _) =>
            {
                calls.Add([.. args]);
                const string item = """{"id":"vid33333333","title":"Video","playlist_index":1}""";
                onLine?.Invoke(item);
                return Task.FromResult(new ProcessRunResult(ExitCode: 0, Cancelled: false, OutputLines: [item]));
            });
        ParsedUrlTarget target = UrlTargetParser.ParseSingle("https://www.youtube.com/@ooo0eve0ooo/videos");

        await extractor.StreamPlaylistAsync(target, _ => Task.CompletedTask, maxEntries: 501);
        await extractor.StreamPlaylistAsync(target, _ => Task.CompletedTask);

        Assert.Equal(2, calls.Count);
        int at = calls[0].ToList().IndexOf("--playlist-end");
        Assert.True(at >= 0);
        Assert.Equal("501", calls[0][at + 1]);
        Assert.DoesNotContain("--playlist-end", calls[1]);
    }

    private static async Task<(ExtractionCoordinator Extractor, ObservabilityService Obs, SettingsService Settings, AuthService Auth)> CreateExtractorAsync(
        TestSandbox sb,
        Func<string, IReadOnlyList<string>, string, Runtime.AppPaths, Action<string>?, CancellationToken, Task<ProcessRunResult>> runner)
    {
        var settings = new SettingsService(sb.Paths);
        settings.Update(s => s with { PotEnabled = false });
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();
        var auth = new AuthService(sb.Paths, settings, db);
        var obs = new ObservabilityService(sb.Paths);
        var toolchain = new ToolchainManager(sb.Paths, settings: settings, observability: obs);
        var pot = new PotSupervisor(sb.Paths, toolchain, obs, settings);
        var diag = new DiagnosticsEngine(ErrorRuleCatalog.LoadDefault());
        var gatekeeper = new NetworkGatekeeper(settings);
        var extractor = new ExtractionCoordinator(sb.Paths, settings, auth, toolchain, pot, diag, obs, gatekeeper)
        {
            ProcessRunnerOverride = runner,
        };
        return (extractor, obs, settings, auth);
    }
}
