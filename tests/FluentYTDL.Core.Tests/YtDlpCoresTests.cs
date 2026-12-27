using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Routes;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class YtDlpCoresTests
{
    private static string CoreDir(TestSandbox sb, string core) => Path.Combine(sb.Paths.ToolsRoot, "yt-dlp", core);

    private static void PutExe(string dir, string content = "MZ-exe")
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "yt-dlp.exe"), content);
    }

    private static byte[] FolderZip(string exe)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string name, string text) in new[] { ("yt-dlp.exe", exe), ("_internal/python.dll", "dll of " + exe) })
            {
                using Stream entry = zip.CreateEntry(name).Open();
                entry.Write(Encoding.UTF8.GetBytes(text));
            }
        }

        return ms.ToArray();
    }

    private static ToolchainManager Manager(TestSandbox sb, HttpMessageHandler handler) =>
        new(sb.Paths, httpClient: new HttpClient(handler))
        {
            ProcessRunnerOverride = (_, _, _, _) => Task.FromResult(new ProcessRunResult(0, false, ["2026.12.12"])),
            AllowLoopbackDownloadsForTesting = true,
        };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Urls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Urls)
            {
                Urls.Add(request.RequestUri!.ToString());
            }

            return Task.FromResult(respond(request));
        }
    }

    private static Handler ReleaseHandler(byte[] zip) => new(req =>
    {
        string url = req.RequestUri!.ToString();
        if (url.EndsWith("/releases/latest", StringComparison.Ordinal))
        {
            string sha = Convert.ToHexString(SHA256.HashData(zip));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""
                    { "tag_name": "2026.12.12", "assets": [
                      { "name": "yt-dlp.exe", "browser_download_url": "https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp.exe" },
                      { "name": "yt-dlp_win.zip", "digest": "sha256:{{sha}}", "browser_download_url": "https://github.com/yt-dlp/yt-dlp/releases/download/2026.12.12/yt-dlp_win.zip" } ] }
                    """),
            };
        }

        return url.EndsWith("yt-dlp_win.zip", StringComparison.Ordinal)
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) }
            : new HttpResponseMessage(HttpStatusCode.NotFound);
    });

    [Fact]
    public async Task MissingCore_IsDownloadedOnce_WithAllItsFiles_AndLeavesOthersAlone()
    {
        using var sb = new TestSandbox();
        PutExe(CoreDir(sb, "sabr"), "MZ-sabr");
        using Handler handler = ReleaseHandler(FolderZip("MZ-stable"));
        ToolchainManager manager = Manager(sb, handler);
        var activity = new ComponentActivityCoordinator();
        using var obs = new Observability.ObservabilityService(sb.Paths, "test");
        using var pot = new PotSupervisor(sb.Paths, manager, obs);
        manager.AttachPotRuntime(pot, activity);

        // The task that needs the core counts as running, and must not wait for itself.
        using IDisposable running = await activity.AcquireTopLevelLeaseAsync();
        var choice = new YtDlpCoreChoice(YtDlpChannelKind.Stable, Fixed: true);
        YtDlpChannelKind[] got = await Task.WhenAll(
            manager.Cores.EnsureAsync(choice, default),
            manager.Cores.EnsureAsync(choice, default)).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.All(got, core => Assert.Equal(YtDlpChannelKind.Stable, core));
        Assert.Equal("MZ-stable", File.ReadAllText(manager.Cores.GetPath(YtDlpChannelKind.Stable)));
        Assert.Equal("dll of MZ-stable", File.ReadAllText(Path.Combine(CoreDir(sb, "stable"), "_internal", "python.dll")));
        Assert.Equal("MZ-sabr", File.ReadAllText(manager.Cores.GetPath(YtDlpChannelKind.Sabr)));
        Assert.Single(handler.Urls, u => u.EndsWith("yt-dlp_win.zip", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReplacingACore_RemovesTheFilesOfTheOldOne()
    {
        using var sb = new TestSandbox();
        string dir = CoreDir(sb, "nightly");
        PutExe(dir, "MZ-old");
        Directory.CreateDirectory(Path.Combine(dir, "_internal"));
        File.WriteAllText(Path.Combine(dir, "_internal", "gone.dll"), "old");
        string package = Path.Combine(sb.RootDir, "new.zip");
        File.WriteAllBytes(package, FolderZip("MZ-new"));
        using var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        await Manager(sb, handler).ImportLocalToolAsync(ExternalToolKind.YtDlp, package, core: YtDlpChannelKind.Nightly);

        Assert.Equal("MZ-new", File.ReadAllText(Path.Combine(dir, "yt-dlp.exe")));
        Assert.True(File.Exists(Path.Combine(dir, "_internal", "python.dll")));
        Assert.False(File.Exists(Path.Combine(dir, "_internal", "gone.dll")));
        Assert.Equal(["nightly"], Directory.GetDirectories(Path.Combine(sb.Paths.ToolsRoot, "yt-dlp")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task UnavailableCore_FailsWhenChosenByTheUser_ButAutomaticTakesAnInstalledOne()
    {
        using var sb = new TestSandbox();
        PutExe(CoreDir(sb, "sabr"));
        using var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        ToolchainManager manager = Manager(sb, handler);

        ToolchainException ex = await Assert.ThrowsAsync<ToolchainException>(() =>
            manager.Cores.EnsureAsync(new YtDlpCoreChoice(YtDlpChannelKind.Stable, Fixed: true), default));
        Assert.Equal(YtDlpCores.UnavailableCode, ex.Code);

        int before = handler.Urls.Count;
        Assert.Equal(
            YtDlpChannelKind.Sabr,
            await manager.Cores.EnsureAsync(new YtDlpCoreChoice(YtDlpChannelKind.Stable, Fixed: false), default));
        // Not tried again for every video while the network is down.
        Assert.Equal(before, handler.Urls.Count);
    }

    [Theory]
    [InlineData("""{"version":"2026.12.12","channel":"nightly"}""", YtDlpChannelKind.Nightly)]
    [InlineData("""{"version":"2026.12.13","channel":"sabr"}""", YtDlpChannelKind.Sabr)]
    [InlineData(null, YtDlpChannelKind.Sabr)]
    public async Task SingleYtDlpOfEarlierVersions_MovesToItsCore_AndThePluginStays(string? manifest, YtDlpChannelKind expected)
    {
        using var sb = new TestSandbox();
        string root = Path.Combine(sb.Paths.ToolsRoot, "yt-dlp");
        PutExe(root, "MZ-old-layout");
        if (manifest is not null)
        {
            File.WriteAllText(Path.Combine(root, "manifest.json"), manifest);
        }

        string plugin = Path.Combine(root, "yt-dlp-plugins", "plugin.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(plugin)!);
        File.WriteAllText(plugin, "plugin");
        using var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        IReadOnlyList<ToolStatusRecord> tools = await Manager(sb, handler).InspectAllToolsAsync();

        Assert.Equal([expected], tools.Where(t => t is { Kind: ExternalToolKind.YtDlp, Exists: true }).Select(t => t.YtDlpCore!.Value));
        Assert.Equal(4, tools.Count(t => t.Kind == ExternalToolKind.YtDlp));
        Assert.False(File.Exists(Path.Combine(root, "yt-dlp.exe")));
        Assert.True(File.Exists(plugin));
    }

    [Theory]
    [InlineData("sabr", null)]
    [InlineData("stable", null)]
    [InlineData("nightly", YtDlpChannelKind.Nightly)]
    public void OldChannelSetting_BecomesTheCoreOfBothRoutes(string old, YtDlpChannelKind? expected)
    {
        using var sb = new TestSandbox();
        _ = new SettingsService(sb.Paths);
        string json = File.ReadAllText(sb.Paths.SettingsFilePath);
        File.WriteAllText(sb.Paths.SettingsFilePath, json.Insert(json.IndexOf('{') + 1, $"\"ytDlpChannel\":\"{old}\","));

        AppSettings loaded = new SettingsService(sb.Paths).GetSnapshot();

        Assert.Equal(expected, loaded.GuestCore);
        Assert.Equal(expected, loaded.AccountCore);
    }

    [Fact]
    public void TaskKeepsItsCore_WhateverTheSettingsSayLater()
    {
        using var sb = new TestSandbox();
        AppSettings now = new SettingsService(sb.Paths).GetSnapshot() with
        {
            GuestCore = YtDlpChannelKind.Master,
            AccountCore = YtDlpChannelKind.Master,
        };
        EffectiveIntent intent = IntentCascade.Collapse(now.DefaultPreset, null, null, null) with
        {
            Route = new TaskRoutePlan(GuestCore: null, AccountCore: YtDlpChannelKind.Nightly),
        };

        Assert.Equal(new YtDlpCoreChoice(DownloadRoutePolicy.AutomaticCore, false), DownloadRoutePolicy.ChooseCore(intent, now, guest: true));
        Assert.Equal(new YtDlpCoreChoice(YtDlpChannelKind.Nightly, true), DownloadRoutePolicy.ChooseCore(intent, now, guest: false));

        EffectiveIntent started = intent with { ForceGuestMode = true, YtDlpCore = YtDlpChannelKind.Sabr };
        Assert.Equal(new YtDlpCoreChoice(YtDlpChannelKind.Sabr, true), DownloadRoutePolicy.ChooseCore(started, now, guest: true));
        // Visitor mode switched on later: the core of the account run does not carry over.
        EffectiveIntent asAccount = started with { ForceGuestMode = false };
        Assert.Equal(new YtDlpCoreChoice(DownloadRoutePolicy.AutomaticCore, false), DownloadRoutePolicy.ChooseCore(asAccount, now, guest: true));
    }
}
