using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class PotToolchainTests
{
    [Theory]
    [InlineData("2.9.6", false)]
    [InlineData("2.9.7", true)]
    [InlineData("2.10.0", true)]
    [InlineData("3.0.0", false)]
    public async Task DenoVersionRange_EnforcesBounds_AndBlocksIncompatibleUpdates(
        string candidateVersion,
        bool expectedCompatible)
    {
        Assert.Equal(expectedCompatible, PotBundleManager.IsDenoVersionInPotRange(candidateVersion));

        using var sb = new TestSandbox();
        using var handler = new LocalHttpHandler(req =>
        {
            Assert.Contains("/repos/denoland/deno/releases/latest", req.RequestUri!.ToString(), StringComparison.Ordinal);
            string payload = $$"""
                {
                  "tag_name": "v{{candidateVersion}}",
                  "html_url": "https://github.com/denoland/deno/releases/tag/v{{candidateVersion}}",
                  "assets": [
                    {
                      "name": "deno-x86_64-pc-windows-msvc.zip",
                      "browser_download_url": "https://example.invalid/deno-v{{candidateVersion}}.zip"
                    }
                  ]
                }
                """;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
        });
        using var http = new HttpClient(handler);
        var manager = new ToolchainManager(sb.Paths, httpClient: http);

        ToolReleaseCheckResult check = await manager.CheckToolUpdateAsync(ExternalToolKind.Deno, forceRefresh: true);
        Assert.Equal(candidateVersion, check.LatestVersion);

        if (expectedCompatible)
        {
            Assert.False(check.LatestIncompatible);
            Assert.True(check.UpdateAvailable);
            Assert.Equal($"https://example.invalid/deno-v{candidateVersion}.zip", check.DownloadUrl);
            Assert.Null(check.StatusCode);
        }
        else
        {
            Assert.True(check.LatestIncompatible);
            Assert.False(check.UpdateAvailable);
            Assert.Null(check.DownloadUrl);
            Assert.Equal("deno_release_incompatible", check.StatusCode);

            ToolchainException ex = await Assert.ThrowsAsync<ToolchainException>(() =>
                manager.DownloadAndApplyToolUpdateAsync(ExternalToolKind.Deno));
            Assert.Equal(ContractCodeCatalog.IpcErrors.PotRuntimeIncompatible, ex.Code);
        }

        // PotSupervisor refuses startup if installed Deno is out of range.
        using var obs = new ObservabilityService(sb.Paths, "test");
        var gatedManager = new ToolchainManager(sb.Paths)
        {
            Hooks = new PotRuntimeHooks
            {
                ValidateDenoAsync = _ => Task.FromResult(new DenoValidationResult(
                    Exists: true,
                    Compatible: expectedCompatible,
                    Version: candidateVersion,
                    StatusCode: expectedCompatible ? "pot_healthy" : ContractCodeCatalog.IpcErrors.PotRuntimeIncompatible,
                    Detail: $"Deno {candidateVersion}")),
            },
        };
        SeedInstalledPotBundle(sb.Paths, "2.0.2");
        using var pot = new PotSupervisor(sb.Paths, gatedManager, obs);
        if (!expectedCompatible)
        {
            Assert.False(await pot.EnsureStartedAsync());
        }
    }

    [Fact]
    public void IsPotUsable_And_CommandBuilders_EnforceLockstepZipAndLiveServerVersion()
    {
        using var sb = new TestSandbox();
        Directory.CreateDirectory(Path.Combine(sb.Paths.ToolsRoot, "deno"));
        File.WriteAllBytes(Path.Combine(sb.Paths.ToolsRoot, "deno", "deno.exe"), "MZ"u8.ToArray());

        var toolchain = new ToolchainManager(sb.Paths);

        // 1. Empty yt-dlp-plugins directory must NOT trigger POT injection.
        Directory.CreateDirectory(toolchain.GetPotPluginDir());
        Assert.False(toolchain.IsPotUsable());
        AssertPotCliInjection(sb.Paths, toolchain, potReady: toolchain.IsPotUsable(), expectedInjected: false);

        // 2. A directory masquerading as bgutil-ytdlp-pot-provider.zip must be rejected (zip files only).
        SeedInstalledPotBundle(sb.Paths, "2.0.2");
        string pluginZipPath = toolchain.GetPotPluginPath();
        File.Delete(pluginZipPath);
        Directory.CreateDirectory(pluginZipPath);
        PotBundleInspection dirCheck = toolchain.InspectPotBundleInternal();
        Assert.False(dirCheck.Compatible);
        Assert.False(toolchain.IsPotUsable());
        Directory.Delete(pluginZipPath, recursive: true);

        // 3. Mismatched versions between manifest/server (2.0.2) and plugin zip (2.0.1) must fail.
        SeedInstalledPotBundle(sb.Paths, "2.0.2");
        WritePluginArchive(pluginZipPath, "2.0.1");
        PotBundleInspection mismatchCheck = toolchain.InspectPotBundleInternal();
        Assert.False(mismatchCheck.Compatible);
        Assert.Equal(ContractCodeCatalog.IpcErrors.PotVersionMismatch, mismatchCheck.StatusCode);
        Assert.False(toolchain.IsPotUsable());

        // 4. Lockstep 2.0.2 on disk passes when idle or live matches 2.0.2, fails if live /ping reports 2.0.1.
        WritePluginArchive(pluginZipPath, "2.0.2");
        Assert.True(toolchain.IsPotUsable());
        Assert.False(toolchain.IsPotUsable("2.0.1"));
        Assert.True(toolchain.IsPotUsable("2.0.2"));
        AssertPotCliInjection(sb.Paths, toolchain, potReady: toolchain.IsPotUsable("2.0.2"), expectedInjected: true);
    }

    [Fact]
    public void BuildDenoServerStartInfo_OfflineUsesLoopbackAllowNet_AndOmitsDataRootGrants()
    {
        using var sb = new TestSandbox();
        SeedInstalledPotBundle(sb.Paths, "2.0.2");

        var toolchain = new ToolchainManager(sb.Paths);
        string serverDir = toolchain.GetPotServerDir();
        Directory.CreateDirectory(Path.Combine(serverDir, "node_modules"));

        var psi = PotBundleManager.BuildDenoServerStartInfo(
            toolchain.GetDenoPath(),
            serverDir,
            port: 4416,
            denoCacheDir: Path.Combine(sb.Paths.TempDir, "deno-cache"),
            tempDir: sb.Paths.TempDir,
            settings: AppSettings.CreateDefault(sb.RootDir),
            offline: true);

        Assert.False(psi.WorkingDirectory.StartsWith(@"\\?\", StringComparison.Ordinal));
        Assert.EndsWith("node_modules", psi.WorkingDirectory, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("--allow-net=127.0.0.1", psi.ArgumentList);
        Assert.DoesNotContain("--allow-net", psi.ArgumentList);
        Assert.Contains("--allow-ffi=.", psi.ArgumentList);
        Assert.Contains("--allow-read=..", psi.ArgumentList);
        Assert.Contains("../src/main.ts", psi.ArgumentList);
        Assert.DoesNotContain(psi.ArgumentList, a => a.StartsWith("--allow-write", StringComparison.Ordinal));
        Assert.DoesNotContain(psi.ArgumentList, a => a.Contains(sb.Paths.DataRoot, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ImportLocalTool_HandlesAllThreePotFormats_WithZeroNetworkOnOfflineAndPluginZips()
    {
        using var sb = new TestSandbox();
        int httpCalls = 0;
        using var throwingHandler = new LocalHttpHandler(_ =>
        {
            httpCalls++;
            throw new InvalidOperationException("Offline POT import must never make network requests.");
        });
        using var http = new HttpClient(throwingHandler);

        var toolchain = new ToolchainManager(sb.Paths, httpClient: http)
        {
            Hooks = CreateHealthyHooks(installDeps: (_, serverDir, _, _) =>
            {
                Directory.CreateDirectory(Path.Combine(serverDir, "node_modules", "canvas", "build", "Release"));
                File.WriteAllBytes(
                    Path.Combine(serverDir, "node_modules", "canvas", "build", "Release", "canvas.node"),
                    [1, 2, 3]);
                return Task.CompletedTask;
            }),
        };

        // Format 1: Complete offline bundle zip (zero network).
        string offlineBundleZip = Path.Combine(sb.RootDir, "pot-offline-2.0.1.zip");
        CreateOfflineBundleZip(offlineBundleZip, "2.0.1");
        ToolStatusRecord f1Result = await toolchain.ImportLocalToolAsync(ExternalToolKind.PotProvider, offlineBundleZip);
        Assert.True(f1Result.Compatible);
        Assert.Equal("2.0.1", f1Result.Version);
        Assert.Equal("pot_healthy", f1Result.StatusCode);
        Assert.Equal(0, httpCalls);
        Assert.True(toolchain.IsPotUsable());

        // Format 3a: Plugin-only zip with matching 2.0.1 version succeeds offline (zero network).
        string samePluginZip = Path.Combine(sb.RootDir, "plugin-2.0.1.zip");
        WritePluginArchive(samePluginZip, "2.0.1", extraComment: "# updated offline same-ver");
        ToolStatusRecord f3Ok = await toolchain.ImportLocalToolAsync(ExternalToolKind.PotProvider, samePluginZip);
        Assert.True(f3Ok.Compatible);
        Assert.Equal("2.0.1", f3Ok.Version);
        Assert.Equal(0, httpCalls);

        // Format 3b: Plugin-only zip with mismatched 2.0.2 version rejects strictly offline (zero network).
        string mismatchPluginZip = Path.Combine(sb.RootDir, "plugin-2.0.2.zip");
        WritePluginArchive(mismatchPluginZip, "2.0.2");
        ToolchainException f3Err = await Assert.ThrowsAsync<ToolchainException>(() =>
            toolchain.ImportLocalToolAsync(ExternalToolKind.PotProvider, mismatchPluginZip));
        Assert.Equal(ContractCodeCatalog.IpcErrors.PotPluginVersionMismatch, f3Err.Code);
        Assert.Equal(0, httpCalls);
        Assert.True(PotBundleManager.TryReadPluginArchiveVersion(toolchain.GetPotPluginPath(), out string? stillVer, out _));
        Assert.Equal("2.0.1", stillVer);

        // Format 2: Upstream source archive (builds plugin zip + invokes deno install hook).
        string sourceZip = Path.Combine(sb.RootDir, "source-2.0.2.zip");
        CreateUpstreamSourceZip(sourceZip, "2.0.2");
        ToolStatusRecord f2Result = await toolchain.ImportLocalToolAsync(ExternalToolKind.PotProvider, sourceZip);
        Assert.True(f2Result.Compatible);
        Assert.Equal("2.0.2", f2Result.Version);
        Assert.True(toolchain.IsPotUsable());

        // Release integrity checks: production deno.lock strips devDependencies, and source-vs-release plugin mismatch fails.
        string lockTestDir = Path.Combine(sb.RootDir, "lock-check");
        Directory.CreateDirectory(lockTestDir);
        File.WriteAllText(
            Path.Combine(lockTestDir, "package.json"),
            """{"name":"srv","version":"2.0.2","dependencies":{"hono":"4.0.0"},"devDependencies":{"typescript":"5.9.0"}}""",
            new UTF8Encoding(false));
        File.WriteAllText(
            Path.Combine(lockTestDir, "deno.lock"),
            """{"version":"5","specifiers":{"npm:hono@^4.0.0":"4.0.0","npm:typescript@^5.9.0":"5.9.0"}}""",
            new UTF8Encoding(false));
        string prodLockPath = Path.Combine(lockTestDir, "production.deno.lock");
        PotBundleManager.WriteProductionLock(lockTestDir, prodLockPath);
        string prodLockJson = File.ReadAllText(prodLockPath);
        Assert.Contains("hono", prodLockJson, StringComparison.Ordinal);
        Assert.DoesNotContain("typescript", prodLockJson, StringComparison.Ordinal);

        string alteredSourceDir = Path.Combine(sb.RootDir, "altered-src");
        Directory.CreateDirectory(Path.Combine(alteredSourceDir, "plugin", "yt_dlp_plugins", "extractor"));
        File.WriteAllText(Path.Combine(alteredSourceDir, "plugin", "yt_dlp_plugins", "extractor", "getpot_bgutil.py"), "__version__ = '2.0.2'\n");
        File.WriteAllText(Path.Combine(alteredSourceDir, "plugin", "yt_dlp_plugins", "extractor", "getpot_bgutil_http.py"), "# tampered\n");
        File.WriteAllText(Path.Combine(alteredSourceDir, "plugin", "yt_dlp_plugins", "extractor", "getpot_bgutil_script.py"), "# script\n");

        ToolchainException identityEx = Assert.Throws<ToolchainException>(() =>
            PotBundleManager.VerifyAndCopyReleasePlugin(
                mismatchPluginZip,
                alteredSourceDir,
                Path.Combine(sb.RootDir, "dest-plugin.zip")));
        Assert.Equal(ContractCodeCatalog.IpcErrors.PotPackageIdentity, identityEx.Code);
    }

    [Fact]
    public async Task CrashRecovery_MidSwapProcessKill_RestoresAllThreeTargetsOnRestart()
    {
        using var sb = new TestSandbox();
        SeedInstalledPotBundle(sb.Paths, "2.0.1");

        string candidateZip = Path.Combine(sb.RootDir, "pot-offline-2.0.2.zip");
        CreateOfflineBundleZip(candidateZip, "2.0.2");

        var crashingManager = new ToolchainManager(sb.Paths)
        {
            Hooks = new PotRuntimeHooks
            {
                ValidateDenoAsync = _ => Task.FromResult(new DenoValidationResult(true, true, "2.9.7", "pot_healthy", "ok")),
                RunOfflinePreAcceptanceAsync = (_, _, _, _, _, _) => Task.CompletedTask,
                SimulateHardProcessCrashWithoutInProcessRollback = true,
                OnAfterTargetReplaced = step =>
                {
                    if (step == 1)
                    {
                        throw new IOException("Simulated hard process kill after server + manifest swap, before plugin swap.");
                    }
                },
            },
        };

        await Assert.ThrowsAsync<IOException>(() =>
            crashingManager.ImportLocalToolAsync(ExternalToolKind.PotProvider, candidateZip));

        // Verify torn 3-target state on disk: targets 0 and 1 became 2.0.2, target 2 stayed 2.0.1, journal remains.
        Assert.Equal("2.0.2", PotBundleManager.TryReadPackageVersion(Path.Combine(crashingManager.GetPotServerDir(), "package.json")));
        Assert.True(File.Exists(Path.Combine(sb.Paths.ToolsRoot, ".pot-install-journal.json")));

        // Next startup creates a fresh ToolchainManager and calls InspectAllToolsAsync -> recovers all 3 targets to 2.0.1.
        var restartedManager = new ToolchainManager(sb.Paths);
        await restartedManager.InspectAllToolsAsync();

        Assert.Equal("2.0.1", PotBundleManager.TryReadPackageVersion(Path.Combine(restartedManager.GetPotServerDir(), "package.json")));
        using (JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(restartedManager.GetPotRootDir(), "manifest.json"))))
        {
            Assert.Equal("2.0.1", manifest.RootElement.GetProperty("version").GetString());
        }

        Assert.True(PotBundleManager.TryReadPluginArchiveVersion(restartedManager.GetPotPluginPath(), out string? recoveredPluginVer, out _));
        Assert.Equal("2.0.1", recoveredPluginVer);
        Assert.True(restartedManager.IsPotUsable());
        Assert.False(File.Exists(Path.Combine(sb.Paths.ToolsRoot, ".pot-install-journal.json")));
        Assert.Empty(Directory.GetDirectories(sb.Paths.ToolsRoot, ".pot-tx-*"));
    }

    [Fact]
    public async Task ActiveDownloadGate_DefersSwapUntilIdle_GatesNewTasks_AndAvoidsWorkerDeadlock()
    {
        using var sb = new TestSandbox();
        SeedInstalledPotBundle(sb.Paths, "2.0.1");

        var activity = new ComponentActivityCoordinator();
        bool deferredNotified = false;
        using var obs = new ObservabilityService(sb.Paths, "test");
        var toolchain = new ToolchainManager(sb.Paths)
        {
            Hooks = CreateHealthyHooks(),
        };
        using var pot = new PotSupervisor(sb.Paths, toolchain, obs);
        toolchain.AttachPotRuntime(pot, activity, () =>
        {
            deferredNotified = true;
            return Task.CompletedTask;
        });

        string upgradeZip = Path.Combine(sb.RootDir, "pot-offline-2.0.2.zip");
        CreateOfflineBundleZip(upgradeZip, "2.0.2");

        // Hold an active top-level download lease when user triggers update.
        IDisposable activeDownloadLease = await activity.AcquireTopLevelLeaseAsync();
        ToolStatusRecord deferredStatus = await toolchain.ImportLocalToolAsync(ExternalToolKind.PotProvider, upgradeZip);

        Assert.Equal("pot_pending_apply", deferredStatus.StatusCode);
        Assert.Equal("2.0.2", deferredStatus.PendingVersion);
        Assert.Equal("2.0.2", toolchain.PendingPotVersion);
        Assert.Equal("2.0.1", PotBundleManager.TryReadPackageVersion(Path.Combine(toolchain.GetPotServerDir(), "package.json")));

        // Nested worker flow inside active download does not deadlock against BeginExclusiveActivation.
        using (activity.PushWorkerFlowScope())
        {
            using IDisposable nestedLease = await activity.EnterWorkScopeAsync();
        }

        // New top-level work waits until deferred swap completes.
        Task<IDisposable> queuedTask = activity.AcquireTopLevelLeaseAsync();
        await Task.Delay(50);
        Assert.False(queuedTask.IsCompleted);

        // Active download finishes -> deferred transaction automatically commits 2.0.2 and unblocks queued task.
        activeDownloadLease.Dispose();
        Assert.NotNull(toolchain.PendingActivationTask);
        await toolchain.PendingActivationTask!;

        IDisposable unblockedLease = await queuedTask.WaitAsync(TimeSpan.FromSeconds(5));
        unblockedLease.Dispose();

        Assert.Null(toolchain.PendingPotVersion);
        Assert.Equal("2.0.2", PotBundleManager.TryReadPackageVersion(Path.Combine(toolchain.GetPotServerDir(), "package.json")));
        Assert.True(PotBundleManager.TryReadPluginArchiveVersion(toolchain.GetPotPluginPath(), out string? upgradedPluginVer, out _));
        Assert.Equal("2.0.2", upgradedPluginVer);
        Assert.True(toolchain.IsPotUsable());
        Assert.True(deferredNotified);
    }

    private static PotRuntimeHooks CreateHealthyHooks(Func<string, string, string, CancellationToken, Task>? installDeps = null) =>
        new()
        {
            ValidateDenoAsync = _ => Task.FromResult(new DenoValidationResult(true, true, "2.9.7", "pot_healthy", "ok")),
            InstallDependenciesAsync = installDeps,
            RunOfflinePreAcceptanceAsync = (_, _, _, _, _, _) => Task.CompletedTask,
        };

    private static void AssertPotCliInjection(AppPaths paths, ToolchainManager toolchain, bool potReady, bool expectedInjected)
    {
        AppSettings settings = AppSettings.CreateDefault(Path.Combine(paths.TempDir, "out")) with
        {
            ProxyMode = ProxyModeKind.Off,
            PotEnabled = true,
        };

        string fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "yt_ultrawide_hdr_multiaudio.json");
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(fixturePath));
        CanonicalMedia media = CanonicalMediaMapper.MapCanonicalMedia(doc.RootElement, "yt:acct");
        ParsedUrlTarget ytTarget = UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY");
        EffectiveIntent intent = IntentCascade.Collapse(settings.DefaultPreset);
        ExecutionPlan plan = PlanResolver.ResolvePlan(media, intent, new RuntimeCapabilities(true, false, false, potReady));

        using StagingTransaction staging = StagingTransaction.Create("pot-inject-test", intent.OutputDirectory);
        IReadOnlyList<string> dlArgs = DownloadCommandBuilder.BuildDownloadArguments(
            ytTarget,
            plan,
            settings,
            paths,
            toolchain,
            staging,
            "http://127.0.0.1:4416",
            potReady,
            accountSabrOnly: true,
            cookieRunfilePath: null);

        IReadOnlyList<string> exArgs = ExtractionCoordinator.BuildDiscoveryArguments(
            ytTarget,
            settings,
            paths,
            toolchain,
            "http://127.0.0.1:4416",
            potReady,
            accountSabrOnly: true,
            cookieRunfilePath: null,
            isPlaylistFlat: false,
            skipPlaylistAuthCheck: false);

        if (expectedInjected)
        {
            int noPluginIdx = exArgs.ToList().IndexOf("--no-plugin-dirs");
            int pluginDirIdx = exArgs.ToList().IndexOf("--plugin-dirs");
            Assert.True(noPluginIdx >= 0 && pluginDirIdx > noPluginIdx);
            Assert.Contains("--plugin-dirs", dlArgs);
            Assert.Contains(dlArgs, a => a.Contains("youtubepot-bgutilhttp:base_url=http://127.0.0.1:4416", StringComparison.Ordinal));
            Assert.Contains(exArgs, a => a.Contains("youtubepot-bgutilhttp:base_url=http://127.0.0.1:4416", StringComparison.Ordinal));
        }
        else
        {
            Assert.DoesNotContain("--plugin-dirs", dlArgs);
            Assert.DoesNotContain("--plugin-dirs", exArgs);
            Assert.DoesNotContain(dlArgs, a => a.Contains("youtubepot-bgutilhttp", StringComparison.Ordinal));
            Assert.DoesNotContain(exArgs, a => a.Contains("youtubepot-bgutilhttp", StringComparison.Ordinal));
        }
    }

    private static void SeedInstalledPotBundle(AppPaths paths, string version)
    {
        string potDir = Path.Combine(paths.ToolsRoot, "pot-provider");
        string serverDir = Path.Combine(potDir, "server");
        Directory.CreateDirectory(Path.Combine(serverDir, "src"));
        Directory.CreateDirectory(Path.Combine(serverDir, "node_modules", "canvas", "build", "Release"));
        Directory.CreateDirectory(Path.Combine(paths.ToolsRoot, "yt-dlp", "yt-dlp-plugins"));

        File.WriteAllText(Path.Combine(potDir, "LICENSE"), "MIT\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(serverDir, "src", "main.ts"), "// stub\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(serverDir, "src", "utils.ts"), "// utils\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(serverDir, "package.json"), $$"""{"name":"bgutil-ytdlp-pot-provider","version":"{{version}}"}""", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(serverDir, "package-lock.json"), "{}", new UTF8Encoding(false));
        File.WriteAllBytes(Path.Combine(serverDir, "node_modules", "canvas", "build", "Release", "canvas.node"), [1, 2, 3]);

        string pluginZip = Path.Combine(paths.ToolsRoot, "yt-dlp", "yt-dlp-plugins", PotBundleManager.PluginArchiveFileName);
        WritePluginArchive(pluginZip, version);
        PotBundleManager.WritePotManifest(potDir, pluginZip, version);
    }

    private static void WritePluginArchive(string zipPath, string version, string extraComment = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using FileStream fs = File.Create(zipPath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        WriteZipEntry(archive, "yt_dlp_plugins/extractor/getpot_bgutil.py", $"__version__ = '{version}'\n{extraComment}\n");
        WriteZipEntry(archive, "yt_dlp_plugins/extractor/getpot_bgutil_http.py", "class BgUtilHTTPPTP: pass\n");
        WriteZipEntry(archive, "yt_dlp_plugins/extractor/getpot_bgutil_script.py", "# script\n");
    }

    private static void CreateOfflineBundleZip(string destZipPath, string version)
    {
        string tempPlugin = destZipPath + ".plugin.tmp";
        try
        {
            WritePluginArchive(tempPlugin, version);
            using FileStream fs = File.Create(destZipPath);
            using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
            WriteZipEntry(archive, "pot-provider/LICENSE", "MIT\n");
            WriteZipEntry(archive, "pot-provider/server/src/main.ts", "// stub\n");
            WriteZipEntry(archive, "pot-provider/server/src/utils.ts", "// utils\n");
            WriteZipEntry(archive, "pot-provider/server/package.json", $$"""{"name":"bgutil-ytdlp-pot-provider","version":"{{version}}"}""");
            WriteZipEntry(archive, "pot-provider/server/package-lock.json", "{}");
            WriteZipEntry(archive, "pot-provider/server/node_modules/canvas/build/Release/canvas.node", "nodebin");

            ZipArchiveEntry pluginEntry = archive.CreateEntry(PotBundleManager.PluginArchiveFileName);
            using Stream outStream = pluginEntry.Open();
            using FileStream inStream = File.OpenRead(tempPlugin);
            inStream.CopyTo(outStream);
        }
        finally
        {
            if (File.Exists(tempPlugin))
            {
                File.Delete(tempPlugin);
            }
        }
    }

    private static void CreateUpstreamSourceZip(string destZipPath, string version)
    {
        using FileStream fs = File.Create(destZipPath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create);
        string root = $"bgutil-ytdlp-pot-provider-{version}";
        WriteZipEntry(archive, $"{root}/LICENSE", "MIT\n");
        WriteZipEntry(archive, $"{root}/server/src/main.ts", "// stub\n");
        WriteZipEntry(archive, $"{root}/server/src/utils.ts", "// utils\n");
        WriteZipEntry(archive, $"{root}/server/package.json", $$"""{"name":"bgutil-ytdlp-pot-provider","version":"{{version}}","dependencies":{"hono":"^4.0.0"} }""");
        WriteZipEntry(archive, $"{root}/server/package-lock.json", "{}");
        WriteZipEntry(archive, $"{root}/server/deno.lock", """{"version":"5","specifiers":{"npm:hono@^4.0.0":"4.0.0"}}""");
        WriteZipEntry(archive, $"{root}/plugin/yt_dlp_plugins/extractor/getpot_bgutil.py", $"__version__ = '{version}'\n");
        WriteZipEntry(archive, $"{root}/plugin/yt_dlp_plugins/extractor/getpot_bgutil_http.py", "class BgUtilHTTPPTP: pass\n");
        WriteZipEntry(archive, $"{root}/plugin/yt_dlp_plugins/extractor/getpot_bgutil_script.py", "# script\n");
    }

    private static void WriteZipEntry(ZipArchive archive, string entryPath, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryPath);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private sealed class LocalHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
