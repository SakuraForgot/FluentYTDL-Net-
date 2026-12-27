using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class ToolchainManagerTests
{
    [Theory]
    [InlineData(ExternalToolKind.AtomicParsley, "AtomicParsley version: 20240608.083822.0 1ed9031faaea5c75f88b2135d04b29ef24766788 (utf16)", "20240608.083822")]
    [InlineData(ExternalToolKind.Deno, "deno 2.9.7 (stable, release, x86_64-pc-windows-msvc)", "2.9.7")]
    [InlineData(ExternalToolKind.Ffmpeg, "ffmpeg version N-125100-g10e9f273ee-20260618 Copyright (c) 2000-2026", "N-125100-g10e9f273ee-20260618")]
    [InlineData(ExternalToolKind.Ffprobe, "ffprobe version 7.1-essentials_build-www.gyan.dev Copyright (c) 2007-2024", "7.1-essentials_build-www.gyan.dev")]
    public void ParseVersionLine_ExtractsCleanVersionsForCompanionTools(
        ExternalToolKind kind,
        string firstLine,
        string expectedVersion)
    {
        string? parsed = ToolVersions.ParseVersionLine(kind, firstLine);
        Assert.Equal(expectedVersion, parsed);
    }

    [Theory]
    [InlineData(ExternalToolKind.AtomicParsley, "20240608.083822", "20240608.083822", false)]
    [InlineData(ExternalToolKind.AtomicParsley, "20240608.083822.0", "20240608.083822", false)]
    [InlineData(ExternalToolKind.AtomicParsley, "20240608.083822", "20250101.000000", true)]
    [InlineData(ExternalToolKind.AtomicParsley, null, "20240608.083822", true)]
    [InlineData(ExternalToolKind.Deno, "2.9.7", "2.9.7", false)]
    [InlineData(ExternalToolKind.Deno, "2.10.0", "2.9.7", false)]
    [InlineData(ExternalToolKind.Deno, "2.9.7", "2.10.0", true)]
    [InlineData(ExternalToolKind.Ffmpeg, "N-125100-g10e9f273ee-20260618", "20260618", false)]
    [InlineData(ExternalToolKind.Ffmpeg, "N-125100-g10e9f273ee-20260618", "20260701", true)]
    public void IsToolUpdateAvailable_ComparesCompanionVersionsWithoutFalseLoops(
        ExternalToolKind kind,
        string? current,
        string? latest,
        bool expectedAvailable)
    {
        bool actual = ToolVersions.IsToolUpdateAvailable(kind, current, latest);
        Assert.Equal(expectedAvailable, actual);
    }

    [Fact]
    public async Task CheckToolUpdateAsync_AtomicParsley_NormalizesTagAndSelectsWindowsZip()
    {
        using var sb = new TestSandbox();
        Uri? requestedUri = null;
        using var handler = new StubHttpMessageHandler(req =>
        {
            requestedUri = req.RequestUri;
            const string payload = """
                {
                  "tag_name": "20240608.083822.1ed9031",
                  "name": "20240608.083822.1ed9031",
                  "html_url": "https://github.com/wez/atomicparsley/releases/tag/20240608.083822.1ed9031",
                  "assets": [
                    {
                      "name": "AtomicParsleyLinux.zip",
                      "browser_download_url": "https://example.invalid/AtomicParsleyLinux.zip"
                    },
                    {
                      "name": "AtomicParsleyWindows.zip",
                      "browser_download_url": "https://example.invalid/AtomicParsleyWindows.zip"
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
        var manager = new ToolchainManager(sb.Paths, httpClient: http)
        {
            ProcessRunnerOverride = (_, _, _, _) => Task.FromResult(
                new ProcessRunResult(0, false, ["2026.10.22"])),
        };

        ToolReleaseCheckResult res = await manager.CheckToolUpdateAsync(
            ExternalToolKind.AtomicParsley,
            forceRefresh: true);

        Assert.Equal("https://api.github.com/repos/wez/atomicparsley/releases/latest", requestedUri?.ToString());
        Assert.Equal(ExternalToolKind.AtomicParsley, res.Kind);
        Assert.Equal("stable", res.Channel);
        Assert.Equal("20240608.083822", res.LatestVersion);
        Assert.Equal("https://example.invalid/AtomicParsleyWindows.zip", res.DownloadUrl);
        Assert.True(res.UpdateAvailable);
        Assert.False(res.RateLimited);
    }

    [Fact]
    public async Task CheckToolUpdateAsync_Ffmpeg_ExtractsBuildDateAndSkipsSharedArchive()
    {
        using var sb = new TestSandbox();
        using var handler = new StubHttpMessageHandler(_ =>
        {
            const string payload = """
                {
                  "tag_name": "autobuild-2026-06-18-17-15",
                  "name": "Latest Auto-Build (2026-06-18 17:15)",
                  "html_url": "https://github.com/yt-dlp/FFmpeg-Builds/releases/tag/autobuild-2026-06-18-17-15",
                  "assets": [
                    {
                      "name": "ffmpeg-master-latest-win64-gpl-shared.zip",
                      "browser_download_url": "https://example.invalid/ffmpeg-master-latest-win64-gpl-shared.zip"
                    },
                    {
                      "name": "ffmpeg-master-latest-win64-gpl.zip",
                      "browser_download_url": "https://example.invalid/ffmpeg-master-latest-win64-gpl.zip"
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
        var manager = new ToolchainManager(sb.Paths, httpClient: http)
        {
            ProcessRunnerOverride = (_, _, _, _) => Task.FromResult(
                new ProcessRunResult(0, false, ["2026.10.22"])),
        };

        ToolReleaseCheckResult res = await manager.CheckToolUpdateAsync(
            ExternalToolKind.Ffmpeg,
            forceRefresh: true);

        Assert.Equal(ExternalToolKind.Ffmpeg, res.Kind);
        Assert.Equal("20260618", res.LatestVersion);
        Assert.Equal("https://example.invalid/ffmpeg-master-latest-win64-gpl.zip", res.DownloadUrl);
        Assert.True(res.UpdateAvailable);
    }

    [Fact]
    public async Task YtDlpUpdateCheck_LooksOnlyAtTheAskedCore()
    {
        using var sb = new TestSandbox();
        string ytDir = Path.Combine(sb.Paths.ToolsRoot, "yt-dlp", "sabr");
        Directory.CreateDirectory(ytDir);
        byte[] stubExe = "MZ-stub-ytdlp"u8.ToArray();
        await File.WriteAllBytesAsync(Path.Combine(ytDir, "yt-dlp.exe"), stubExe);
        string stubSha = Convert.ToHexString(SHA256.HashData(stubExe)).ToLowerInvariant();
        await File.WriteAllTextAsync(
            Path.Combine(ytDir, "manifest.json"),
            """{"version":"2026.10.22","channel":"sabr"}""");

        using var handler = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.EndsWith("/BUILD_INFO.json", StringComparison.Ordinal))
            {
                string info = $$"""
                    {
                      "release_repository": "SakuraForgot/yt-dlp-sabr-fix",
                      "tag": "sabr-20261022",
                      "build_time_utc": "2026-10-22T08:00:00Z",
                      "version": "2026.10.21",
                      "architecture": "Windows x64",
                      "variant": "sabr-test",
                      "exe_sha256": "{{stubSha}}"
                    }
                    """;
                return JsonResponse(info);
            }

            if (url.Contains("/releases?per_page=30", StringComparison.Ordinal))
            {
                const string sabrReleases = """
                    [
                      {
                        "tag_name": "sabr-20261022",
                        "prerelease": true,
                        "draft": false,
                        "published_at": "2026-10-22T08:05:00Z",
                        "html_url": "https://github.com/SakuraForgot/yt-dlp-sabr-fix/releases/tag/sabr-20261022",
                        "assets": [
                          {
                            "name": "yt-dlp.exe",
                            "browser_download_url": "https://example.invalid/sabr/yt-dlp.exe"
                          },
                          {
                            "name": "BUILD_INFO.json",
                            "browser_download_url": "https://github.com/SakuraForgot/yt-dlp-sabr-fix/releases/download/sabr-20261022/BUILD_INFO.json"
                          }
                        ]
                      }
                    ]
                    """;
                return JsonResponse(sabrReleases);
            }

            const string stablePayload = """
                {
                  "tag_name": "2026.10.22",
                  "name": "yt-dlp 2026.10.22",
                  "html_url": "https://github.com/yt-dlp/yt-dlp/releases/tag/2026.10.22",
                  "assets": [
                    {
                      "name": "yt-dlp.exe",
                      "browser_download_url": "https://example.invalid/yt-dlp.exe"
                    }
                  ]
                }
                """;
            return JsonResponse(stablePayload);
        });
        using var http = new HttpClient(handler);
        var manager = new ToolchainManager(sb.Paths, httpClient: http)
        {
            ProcessRunnerOverride = (_, _, _, _) => Task.FromResult(
                new ProcessRunResult(0, false, ["2026.10.22"])),
        };

        // The stable core has its own folder, so an installed SABR core does not count for it.
        ToolReleaseCheckResult stableCheck = await manager.CheckToolUpdateAsync(
            ExternalToolKind.YtDlp,
            YtDlpChannelKind.Stable,
            forceRefresh: true);
        Assert.Equal("stable", stableCheck.Channel);
        Assert.True(stableCheck.UpdateAvailable);
        Assert.Null(stableCheck.CurrentVersion);

        // Matching SABR SHA-256 and channel does not report spurious update despite 2026.10.21 vs 2026.10.22 mismatch.
        ToolReleaseCheckResult sabrCheck = await manager.CheckToolUpdateAsync(
            ExternalToolKind.YtDlp,
            YtDlpChannelKind.Sabr,
            forceRefresh: true);
        Assert.Equal("sabr", sabrCheck.Channel);
        Assert.False(sabrCheck.UpdateAvailable);
        Assert.Equal("2026.10.22", sabrCheck.LatestVersion);
    }

    [Fact]
    public async Task CheckToolUpdateAsync_Sabr_SortsByBuildTime_UsesExeShaAndChecksumFallback_NeverHitsLatestOrMirror()
    {
        using var sb = new TestSandbox();
        string ytDir = Path.Combine(sb.Paths.ToolsRoot, "yt-dlp", "sabr");
        Directory.CreateDirectory(ytDir);
        byte[] oldExe = "MZ-old-sabr-binary"u8.ToArray();
        byte[] newExe = "MZ-new-sabr-binary"u8.ToArray();
        string newSha = Convert.ToHexString(SHA256.HashData(newExe)).ToLowerInvariant();
        string olderSha = Convert.ToHexString(SHA256.HashData("MZ-intermediate"u8.ToArray())).ToLowerInvariant();
        await File.WriteAllBytesAsync(Path.Combine(ytDir, "yt-dlp.exe"), oldExe);
        await File.WriteAllTextAsync(Path.Combine(ytDir, "manifest.json"), """{"version":"2026.10.22","channel":"sabr"}""");

        bool hitLatest = false;
        bool hitMirror = false;
        using var handler = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.EndsWith("/releases/latest", StringComparison.Ordinal))
            {
                hitLatest = true;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (url.Contains("sakuraforgot.com", StringComparison.Ordinal))
            {
                hitMirror = true;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
            if (url.EndsWith("/old/BUILD_INFO.json", StringComparison.Ordinal))
            {
                return JsonResponse($$"""
                    {
                      "release_repository": "SakuraForgot/yt-dlp-sabr-fix",
                      "tag": "sabr-old",
                      "build_time_utc": "2026-10-19T08:00:00Z",
                      "version": "2026.10.19",
                      "architecture": "Windows x64",
                      "variant": "sabr-test",
                      "exe_sha256": "{{olderSha}}"
                    }
                    """);
            }
            if (url.EndsWith("/new/BUILD_INFO.json", StringComparison.Ordinal))
            {
                // exe_sha256 intentionally omitted to test SHA256SUMS.txt fallback too
                return JsonResponse("""
                    {
                      "release_repository": "SakuraForgot/yt-dlp-sabr-fix",
                      "tag": "sabr-new",
                      "build_time_utc": "2026-10-21T09:30:00Z",
                      "version": "2026.10.21",
                      "architecture": "Windows x64",
                      "variant": "sabr-test"
                    }
                    """);
            }
            if (url.EndsWith("/linux/BUILD_INFO.json", StringComparison.Ordinal))
            {
                return JsonResponse("""
                    {
                      "release_repository": "SakuraForgot/yt-dlp-sabr-fix",
                      "tag": "sabr-linux",
                      "build_time_utc": "2026-11-30T00:00:00Z",
                      "version": "2026.11.30",
                      "architecture": "Linux x64",
                      "variant": "sabr-test"
                    }
                    """);
            }
            if (url.EndsWith("/new/SHA256SUMS.txt", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent($"{newSha}  yt-dlp.exe\n", Encoding.UTF8, "text/plain"),
                };
            }
            if (url.Contains("/releases?per_page=30", StringComparison.Ordinal))
            {
                // Intentionally unsorted release array with Linux release first, older build second, newer build third.
                return JsonResponse("""
                    [
                      {
                        "tag_name": "sabr-linux",
                        "prerelease": true,
                        "draft": false,
                        "assets": [
                          { "name": "yt-dlp.exe", "browser_download_url": "https://example.invalid/linux/yt-dlp.exe" },
                          { "name": "BUILD_INFO.json", "browser_download_url": "https://example.invalid/linux/BUILD_INFO.json" }
                        ]
                      },
                      {
                        "tag_name": "sabr-old",
                        "prerelease": true,
                        "draft": false,
                        "assets": [
                          { "name": "yt-dlp.exe", "browser_download_url": "https://example.invalid/old/yt-dlp.exe" },
                          { "name": "BUILD_INFO.json", "browser_download_url": "https://example.invalid/old/BUILD_INFO.json" }
                        ]
                      },
                      {
                        "tag_name": "sabr-new",
                        "prerelease": true,
                        "draft": false,
                        "assets": [
                          { "name": "yt-dlp.exe", "browser_download_url": "https://example.invalid/new/yt-dlp.exe" },
                          { "name": "BUILD_INFO.json", "browser_download_url": "https://example.invalid/new/BUILD_INFO.json" },
                          { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.invalid/new/SHA256SUMS.txt" }
                        ]
                      }
                    ]
                    """);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(handler);
        var manager = new ToolchainManager(sb.Paths, httpClient: http)
        {
            ProcessRunnerOverride = (_, _, _, _) => Task.FromResult(new ProcessRunResult(0, false, ["2026.10.22"])),
        };

        // Even though local version (2026.10.22) > BUILD_INFO version (2026.10.21), hash differs => updateAvailable == true!
        ToolReleaseCheckResult updateCheck = await manager.CheckToolUpdateAsync(ExternalToolKind.YtDlp, YtDlpChannelKind.Sabr, forceRefresh: true);
        Assert.False(hitLatest);
        Assert.False(hitMirror);
        Assert.True(updateCheck.UpdateAvailable);
        Assert.Equal("2026.10.21", updateCheck.LatestVersion);
        Assert.Equal("https://example.invalid/new/yt-dlp.exe", updateCheck.DownloadUrl);
        Assert.Equal(newSha, updateCheck.ExpectedSha256);

        // Writing matching binary clears updateAvailable on next forceRefresh even with 2026.10.22 > 2026.10.21.
        await File.WriteAllBytesAsync(Path.Combine(ytDir, "yt-dlp.exe"), newExe);
        ToolReleaseCheckResult matchedCheck = await manager.CheckToolUpdateAsync(ExternalToolKind.YtDlp, YtDlpChannelKind.Sabr, forceRefresh: true);
        Assert.False(matchedCheck.UpdateAvailable);
        Assert.Equal("2026.10.22", matchedCheck.LatestVersion);
    }

    [Fact]
    public async Task CheckToolUpdateAsync_MirrorFailover_ValidatesStandardOnly_AndPreservesRateLimitOnSabrAndPot()
    {
        using var sb = new TestSandbox();
        var seenMirrorHosts = new List<string>();
        bool injectStaleMirror = false;

        using var handler = new StubHttpMessageHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (url.StartsWith("https://api.github.com/", StringComparison.Ordinal))
            {
                var rateResp = new HttpResponseMessage(HttpStatusCode.Forbidden);
                rateResp.Headers.TryAddWithoutValidation("X-RateLimit-Reset", (DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 600).ToString());
                return rateResp;
            }

            if (url.StartsWith("https://fluentytdl.sakuraforgot.com/", StringComparison.Ordinal))
            {
                seenMirrorHosts.Add(url);
                if (url.Contains("yt-dlp?channel=stable", StringComparison.Ordinal))
                {
                    string genAt = injectStaleMirror
                        ? DateTimeOffset.UtcNow.AddHours(-30).ToString("O")
                        : DateTimeOffset.UtcNow.AddMinutes(-5).ToString("O");
                    return JsonResponse($$"""
                        {
                          "schema_version": 1,
                          "generated_at": "{{genAt}}",
                          "repository": "yt-dlp/yt-dlp",
                          "tag_name": "2026.10.26",
                          "name": "yt-dlp 2026.10.26",
                          "prerelease": false,
                          "assets": [
                            {
                              "name": "yt-dlp.exe",
                              "digest": "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
                              "browser_download_url": "https://evil-mirror-spoof.example/yt-dlp.exe"
                            }
                          ]
                        }
                        """);
                }
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        using var http = new HttpClient(handler);
        var manager = new ToolchainManager(sb.Paths, httpClient: http)
        {
            ProcessRunnerOverride = (_, _, _, _) => Task.FromResult(new ProcessRunResult(0, false, ["2026.10.22"])),
        };

        // 1. Standard yt-dlp fails over to mirror, rejects spoofed asset URL and reconstructs official GitHub URL.
        ToolReleaseCheckResult stableRes = await manager.CheckToolUpdateAsync(ExternalToolKind.YtDlp, YtDlpChannelKind.Stable, forceRefresh: true);
        Assert.False(stableRes.RateLimited);
        Assert.True(stableRes.UpdateAvailable);
        Assert.Equal("https://github.com/yt-dlp/yt-dlp/releases/download/2026.10.26/yt-dlp.exe", stableRes.DownloadUrl);
        Assert.Equal("0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", stableRes.ExpectedSha256);

        // 2. Stale mirror (>24h old) is rejected -> returns toolchain_rate_limited.
        injectStaleMirror = true;
        ToolReleaseCheckResult staleRes = await manager.CheckToolUpdateAsync(ExternalToolKind.YtDlp, YtDlpChannelKind.Stable, forceRefresh: true);
        Assert.True(staleRes.RateLimited);
        Assert.False(staleRes.UpdateAvailable);
        Assert.Equal("toolchain_rate_limited", staleRes.StatusCode);

        // 3. SABR & POT never query the mirror and surface rateLimited cleanly.
        seenMirrorHosts.Clear();
        ToolReleaseCheckResult sabrRes = await manager.CheckToolUpdateAsync(ExternalToolKind.YtDlp, YtDlpChannelKind.Sabr, forceRefresh: true);
        ToolReleaseCheckResult potRes = await manager.CheckToolUpdateAsync(ExternalToolKind.PotProvider, YtDlpChannelKind.Sabr, forceRefresh: true);
        Assert.Empty(seenMirrorHosts);
        Assert.True(sabrRes.RateLimited);
        Assert.False(sabrRes.UpdateAvailable);
        Assert.Equal("toolchain_rate_limited", sabrRes.StatusCode);
        Assert.True(sabrRes.RateLimitResetSeconds is > 0);
        Assert.True(potRes.RateLimited);
        Assert.Equal("toolchain_rate_limited", potRes.StatusCode);
    }

    [Fact]
    public async Task Ffmpeg_ChecksFfprobe_ThirdPartyBuilds_FreshnessWindow_AndManifestZipHash()
    {
        using var sb = new TestSandbox();
        string ffDir = Path.Combine(sb.Paths.ToolsRoot, "ffmpeg");
        Directory.CreateDirectory(ffDir);
        string ffmpegExe = Path.Combine(ffDir, "ffmpeg.exe");
        string ffprobeExe = Path.Combine(ffDir, "ffprobe.exe");
        await File.WriteAllBytesAsync(ffmpegExe, "MZ-ffmpeg"u8.ToArray());

        string currentFfLine = "ffmpeg version N-125100-g10e9f273ee-20261010 Copyright (c) 2000-2026";
        const string remoteZipDigest = "abcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcdefabcd";

        using var handler = new StubHttpMessageHandler(_ => JsonResponse($$"""
            {
              "tag_name": "latest",
              "name": "Latest Auto-Build (2026-11-16 12:00)",
              "html_url": "https://github.com/yt-dlp/FFmpeg-Builds/releases/tag/latest",
              "assets": [
                {
                  "name": "ffmpeg-master-latest-win64-gpl.zip",
                  "digest": "sha256:{{remoteZipDigest}}",
                  "browser_download_url": "https://example.invalid/ffmpeg-master-latest-win64-gpl.zip"
                }
              ]
            }
            """));
        using var http = new HttpClient(handler);

        var manager = new ToolchainManager(sb.Paths, httpClient: http)
        {
            ProcessRunnerOverride = (exe, _, _, _) =>
            {
                if (exe.EndsWith("ffprobe.exe", StringComparison.OrdinalIgnoreCase))
                {
                    return Task.FromResult(new ProcessRunResult(0, false, ["ffprobe version N-125100-g10e9f273ee-20261010"]));
                }
                return Task.FromResult(new ProcessRunResult(0, false, [currentFfLine]));
            },
        };

        // 1. ffprobe.exe missing on disk -> InspectAllToolsAsync & CheckToolUpdateAsync flag ffmpeg_ffprobe_missing.
        IReadOnlyList<ToolStatusRecord> inspectedMissing = await manager.InspectAllToolsAsync();
        ToolStatusRecord ffMissingStatus = inspectedMissing.Single(t => t.Kind == ExternalToolKind.Ffmpeg);
        Assert.False(ffMissingStatus.Compatible);
        Assert.Equal("ffmpeg_ffprobe_missing", ffMissingStatus.StatusCode);

        ToolReleaseCheckResult ffMissingCheck = await manager.CheckToolUpdateAsync(ExternalToolKind.Ffmpeg, forceRefresh: true);
        Assert.Equal("ffmpeg_ffprobe_missing", ffMissingCheck.StatusCode);
        Assert.True(ffMissingCheck.UpdateAvailable);

        // 2. Restore ffprobe.exe; older than 30 days (20261010 vs 20261116 = 37 days) -> update available.
        await File.WriteAllBytesAsync(ffprobeExe, "MZ-ffprobe"u8.ToArray());
        ToolReleaseCheckResult staleCheck = await manager.CheckToolUpdateAsync(ExternalToolKind.Ffmpeg, forceRefresh: true);
        Assert.True(staleCheck.UpdateAvailable);
        Assert.Null(staleCheck.StatusCode);

        // 3. Within 30-day window (20261101 vs 20261116 = 15 days) -> ffmpeg_fresh_within_window, no update prompt.
        currentFfLine = "ffmpeg version N-125100-g10e9f273ee-20261101 Copyright (c) 2000-2026";
        ToolReleaseCheckResult freshCheck = await manager.CheckToolUpdateAsync(ExternalToolKind.Ffmpeg, forceRefresh: true);
        Assert.False(freshCheck.UpdateAvailable);
        Assert.Equal("ffmpeg_fresh_within_window", freshCheck.StatusCode);

        // 4. Same build date with matching packageSha256 in manifest -> up to date (null status code).
        await File.WriteAllTextAsync(
            Path.Combine(ffDir, "manifest.json"),
            $$"""{"version":"N-125100-g10e9f273ee-20261101","channel":"stable","packageSha256":"{{remoteZipDigest}}"}""");
        ToolReleaseCheckResult manifestMatched = await manager.CheckToolUpdateAsync(ExternalToolKind.Ffmpeg, forceRefresh: true);
        Assert.False(manifestMatched.UpdateAvailable);
        Assert.Null(manifestMatched.StatusCode);
        File.Delete(Path.Combine(ffDir, "manifest.json"));

        // 5. Third-party builds (gyan.dev & n8.1) -> never update-loop, marked ffmpeg_third_party_build.
        foreach (string thirdPartyLine in new[]
        {
            "ffmpeg version 7.1-essentials_build-www.gyan.dev Copyright (c) 2000-2024",
            "ffmpeg version n8.1 Copyright (c) 2000-2026",
        })
        {
            currentFfLine = thirdPartyLine;
            Assert.False(ToolVersions.IsToolUpdateAvailable(ExternalToolKind.Ffmpeg, ToolVersions.ParseVersionLine(ExternalToolKind.Ffmpeg, thirdPartyLine), "20261116"));
            IReadOnlyList<ToolStatusRecord> tools = await manager.InspectAllToolsAsync();
            Assert.Equal("ffmpeg_third_party_build", tools.Single(t => t.Kind == ExternalToolKind.Ffmpeg).StatusCode);
            ToolReleaseCheckResult thirdCheck = await manager.CheckToolUpdateAsync(ExternalToolKind.Ffmpeg, forceRefresh: true);
            Assert.False(thirdCheck.UpdateAvailable);
            Assert.Equal("ffmpeg_third_party_build", thirdCheck.StatusCode);
        }
    }

    [Fact]
    public async Task ComponentHttpDownloader_StallResume_Allowlist_Cancellation_And_HashMismatch()
    {
        using var sb = new TestSandbox();
        byte[] fullPayload = Enumerable.Range(0, 128 * 1024).Select(i => (byte)((i * 31 + 7) & 0xff)).ToArray();
        string fullSha = Convert.ToHexString(SHA256.HashData(fullPayload)).ToLowerInvariant();
        int requestsSeen = 0;

        await using var server = new LoopbackByteRangeServer(async (path, rangeStart, stream, ct) =>
        {
            requestsSeen++;
            if (path == "/redirect-evil")
            {
                await WriteHttpResponseAsync(stream, "302 Found", new Dictionary<string, string>
                {
                    ["Location"] = "https://untrusted.example.invalid/payload.exe",
                    ["Content-Length"] = "0",
                }, [], ct);
                return;
            }

            if (path == "/slow-cancel")
            {
                await WriteHttpHeadersAsync(stream, "200 OK", new Dictionary<string, string>
                {
                    ["Content-Length"] = fullPayload.Length.ToString(),
                    ["Accept-Ranges"] = "bytes",
                }, ct);
                await stream.WriteAsync(fullPayload.AsMemory(0, 8192), ct);
                await stream.FlushAsync(ct);
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return;
            }

            if (rangeStart is null)
            {
                // First connection sends 48 KiB and then stalls without closing.
                int firstChunk = 48 * 1024;
                await WriteHttpHeadersAsync(stream, "200 OK", new Dictionary<string, string>
                {
                    ["Content-Length"] = fullPayload.Length.ToString(),
                    ["Accept-Ranges"] = "bytes",
                }, ct);
                await stream.WriteAsync(fullPayload.AsMemory(0, firstChunk), ct);
                await stream.FlushAsync(ct);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
                catch (OperationCanceledException)
                {
                    // Client watchdog closed socket.
                }
                return;
            }

            // Resumed request receives Range: bytes=49152- and completes remaining payload.
            int start = (int)rangeStart.Value;
            int remaining = fullPayload.Length - start;
            await WriteHttpHeadersAsync(stream, "206 Partial Content", new Dictionary<string, string>
            {
                ["Content-Length"] = remaining.ToString(),
                ["Content-Range"] = $"bytes {start}-{fullPayload.Length - 1}/{fullPayload.Length}",
                ["Accept-Ranges"] = "bytes",
            }, ct);
            await stream.WriteAsync(fullPayload.AsMemory(start, remaining), ct);
            await stream.FlushAsync(ct);
        });

        var obs = new ObservabilityService(sb.Paths, "test");
        var downloader = new ComponentHttpDownloader(
            (timeout, allowAutoRedirect) =>
            {
                var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = allowAutoRedirect, UseProxy = false })
                {
                    Timeout = timeout,
                };
                return (client, true);
            },
            obs,
            allowLoopbackForTesting: true,
            stallTimeout: TimeSpan.FromMilliseconds(220));

        // 1. Stall + 206 Partial Content resume preserves exact bytes & reports progress.
        string resumedDest = Path.Combine(sb.Paths.TempDir, "resumed-tool.bin");
        var progressEvents = new List<ToolDownloadProgressPayload>();
        long written = await downloader.DownloadFileAsync(
            ExternalToolKind.YtDlp,
            new Uri($"{server.BaseUrl}/payload"),
            resumedDest,
            progressEvents.Add);

        Assert.Equal(fullPayload.Length, written);
        Assert.True(requestsSeen >= 2);
        Assert.Equal(fullPayload, await File.ReadAllBytesAsync(resumedDest));
        Assert.False(File.Exists(resumedDest + ".part"));
        Assert.Contains(progressEvents, p => p.Phase == "downloading" && p.DownloadedBytes == fullPayload.Length);

        // 2. Host allowlist blocks untrusted redirect.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            downloader.DownloadFileAsync(ExternalToolKind.YtDlp, new Uri($"{server.BaseUrl}/redirect-evil"), Path.Combine(sb.Paths.TempDir, "evil.bin")));
        Assert.False(File.Exists(Path.Combine(sb.Paths.TempDir, "evil.bin.part")));

        // 3. Disallowed initial host is rejected upfront without allowLoopback.
        var prodDownloader = new ComponentHttpDownloader(
            (t, redir) => (new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = redir }) { Timeout = t }, true),
            obs,
            allowLoopbackForTesting: false);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            prodDownloader.DownloadFileAsync(ExternalToolKind.YtDlp, new Uri("https://evil.example.invalid/yt-dlp.exe"), Path.Combine(sb.Paths.TempDir, "blocked.bin")));

        // 4. Cancellation removes .part file cleanly and leaves live exe untouched.
        string cancelDest = Path.Combine(sb.Paths.TempDir, "cancel-tool.bin");
        using var cts = new CancellationTokenSource(120);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            downloader.DownloadFileAsync(ExternalToolKind.Ffmpeg, new Uri($"{server.BaseUrl}/slow-cancel"), cancelDest, ct: cts.Token));
        Assert.False(File.Exists(cancelDest));
        Assert.False(File.Exists(cancelDest + ".part"));

        // 5. SHA-256 verification failure rejects corrupted package and preserves existing binary.
        string targetExe = Path.Combine(sb.Paths.ToolsRoot, "yt-dlp", "stable", "yt-dlp.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(targetExe)!);
        await File.WriteAllBytesAsync(targetExe, "MZ-original"u8.ToArray());
        var tm = new ToolchainManager(sb.Paths);
        ToolchainException hashEx = await Assert.ThrowsAsync<ToolchainException>(() =>
            tm.ImportLocalToolAsync(ExternalToolKind.YtDlp, resumedDest, expectedSha256: new string('0', 64)));
        Assert.Equal(ContractCodeCatalog.IpcErrors.PotHashMismatch, hashEx.Code);
        Assert.Equal("MZ-original"u8.ToArray(), await File.ReadAllBytesAsync(targetExe));
        Assert.Equal(fullSha, Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(resumedDest))).ToLowerInvariant());
    }

    [Fact]
    public async Task ImportLocalTool_ActiveDownloadGate_DefersSwapForStandardTools_AndCommitsWhenIdle()
    {
        using var sb = new TestSandbox();
        string ytDir = Path.Combine(sb.Paths.ToolsRoot, "yt-dlp", "stable");
        Directory.CreateDirectory(ytDir);
        string liveExe = Path.Combine(ytDir, "yt-dlp.exe");
        byte[] oldBytes = "MZ-old-ytdlp-binary"u8.ToArray();
        byte[] newBytes = "MZ-new-ytdlp-binary"u8.ToArray();
        await File.WriteAllBytesAsync(liveExe, oldBytes);

        string newPkgPath = Path.Combine(sb.RootDir, "new-yt-dlp.exe");
        await File.WriteAllBytesAsync(newPkgPath, newBytes);

        var activity = new ComponentActivityCoordinator();
        bool deferredCallbackFired = false;
        using var obs = new ObservabilityService(sb.Paths, "test");
        var manager = new ToolchainManager(sb.Paths, observability: obs)
        {
            ProcessRunnerOverride = (exe, _, _, _) =>
            {
                byte[] content = File.ReadAllBytes(exe);
                string ver = content.SequenceEqual(newBytes) ? "2026.11.20" : "2026.10.22";
                return Task.FromResult(new ProcessRunResult(0, false, [ver]));
            },
        };
        using var pot = new PotSupervisor(sb.Paths, manager, obs);
        manager.AttachPotRuntime(pot, activity, () =>
        {
            deferredCallbackFired = true;
            return Task.CompletedTask;
        });

        IDisposable activeLease = await activity.AcquireTopLevelLeaseAsync();
        ToolStatusRecord deferred = await manager.ImportLocalToolAsync(ExternalToolKind.YtDlp, newPkgPath);

        Assert.Equal("tool_pending_apply", deferred.StatusCode);
        Assert.Equal("2026.11.20", deferred.PendingVersion);
        Assert.Equal(oldBytes, await File.ReadAllBytesAsync(liveExe));

        IReadOnlyList<ToolStatusRecord> duringLease = await manager.InspectAllToolsAsync();
        Assert.Equal("tool_pending_apply", duringLease.Single(t => t.YtDlpCore == YtDlpChannelKind.Stable).StatusCode);

        activeLease.Dispose();
        Assert.NotNull(manager.PendingActivationTask);
        await manager.PendingActivationTask!;

        Assert.True(deferredCallbackFired);
        Assert.Equal(newBytes, await File.ReadAllBytesAsync(liveExe));

        IReadOnlyList<ToolStatusRecord> afterIdle = await manager.InspectAllToolsAsync();
        ToolStatusRecord ytAfter = afterIdle.Single(t => t.YtDlpCore == YtDlpChannelKind.Stable);
        Assert.Null(ytAfter.StatusCode);
        Assert.Null(ytAfter.PendingVersion);
        Assert.Equal("2026.11.20", ytAfter.Version);

        string expectedNewSha = Convert.ToHexString(SHA256.HashData(newBytes)).ToLowerInvariant();
        using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(ytDir, "manifest.json")));
        Assert.Equal(expectedNewSha, manifest.RootElement.GetProperty("packageSha256").GetString());
        Assert.Equal("local", manifest.RootElement.GetProperty("channel").GetString());
    }

    [Fact]
    public async Task ComponentHttpDownloader_MultiSegment_Uses4ConcurrentConnections_AssemblesOutOfOrderSlices_AndRespectsThreshold()
    {
        using var sb = new TestSandbox();
        byte[] payload = Enumerable.Range(0, 512 * 1024).Select(i => (byte)((i * 17 + 13) & 0xff)).ToArray();
        string expectedSha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        int activeSliceWorkers = 0;
        int maxConcurrentWorkers = 0;
        int multiSliceRequests = 0;
        using var fourReached = new ManualResetEventSlim(false);

        await using var server = new LoopbackByteRangeServer(async (path, rangeStart, rangeEnd, stream, ct) =>
        {
            if (rangeStart is 0 && rangeEnd is 0)
            {
                await WriteHttpResponseAsync(stream, "206 Partial Content", new Dictionary<string, string>
                {
                    ["Content-Length"] = "1",
                    ["Content-Range"] = $"bytes 0-0/{payload.Length}",
                    ["Accept-Ranges"] = "bytes",
                }, payload[..1], ct);
                return;
            }

            if (path == "/small" || rangeStart is null || rangeEnd is null)
            {
                await WriteHttpResponseAsync(stream, "200 OK", new Dictionary<string, string>
                {
                    ["Content-Length"] = payload.Length.ToString(),
                    ["Accept-Ranges"] = "bytes",
                }, payload, ct);
                return;
            }

            Interlocked.Increment(ref multiSliceRequests);
            int cur = Interlocked.Increment(ref activeSliceWorkers);
            int prevMax;
            do
            {
                prevMax = maxConcurrentWorkers;
                if (cur <= prevMax) break;
            }
            while (Interlocked.CompareExchange(ref maxConcurrentWorkers, cur, prevMax) != prevMax);

            try
            {
                if (cur >= 4)
                {
                    fourReached.Set();
                }

                // Wait briefly so all 4 slice workers arrive concurrently & earlier slices finish slightly out-of-order.
                if (rangeStart == 0)
                {
                    await Task.Delay(80, ct);
                }
                else
                {
                    await Task.Delay(15, ct);
                }

                int s = (int)rangeStart.Value;
                int e = (int)rangeEnd.Value;
                int len = e - s + 1;
                await WriteHttpResponseAsync(stream, "206 Partial Content", new Dictionary<string, string>
                {
                    ["Content-Length"] = len.ToString(),
                    ["Content-Range"] = $"bytes {s}-{e}/{payload.Length}",
                    ["Accept-Ranges"] = "bytes",
                }, payload[s..(e + 1)], ct);
            }
            finally
            {
                Interlocked.Decrement(ref activeSliceWorkers);
            }
        });

        var obs = new ObservabilityService(sb.Paths, "test");
        var multiDownloader = new ComponentHttpDownloader(
            (timeout, allowAutoRedirect) =>
            {
                var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = allowAutoRedirect, UseProxy = false })
                {
                    Timeout = timeout,
                };
                return (client, true);
            },
            obs,
            allowLoopbackForTesting: true,
            stallTimeout: TimeSpan.FromSeconds(2),
            maxConnections: 4,
            minMultiSegmentBytes: 256 * 1024);

        string multiDest = Path.Combine(sb.Paths.TempDir, "multi-out.bin");
        var progress = new List<ToolDownloadProgressPayload>();
        long multiBytes = await multiDownloader.DownloadFileAsync(
            ExternalToolKind.Ffmpeg,
            new Uri($"{server.BaseUrl}/multi"),
            multiDest,
            progress.Add);

        Assert.Equal(payload.Length, multiBytes);
        Assert.True(fourReached.IsSet || maxConcurrentWorkers >= 3, $"Expected >=3 concurrent workers, got {maxConcurrentWorkers}");
        Assert.Equal(4, maxConcurrentWorkers);
        Assert.Equal(4, multiSliceRequests);
        Assert.False(File.Exists(multiDest + ".part"));
        string actualSha = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(multiDest))).ToLowerInvariant();
        Assert.Equal(expectedSha, actualSha);
        Assert.Contains(progress, p => p.Phase == "downloading" && p.DownloadedBytes == payload.Length);

        // Below threshold => stays on 1 connection (no range slice requests).
        multiSliceRequests = 0;
        var smallThresholdDownloader = new ComponentHttpDownloader(
            (timeout, allowAutoRedirect) =>
            {
                var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = allowAutoRedirect, UseProxy = false })
                {
                    Timeout = timeout,
                };
                return (client, true);
            },
            obs,
            allowLoopbackForTesting: true,
            stallTimeout: TimeSpan.FromSeconds(2),
            maxConnections: 4,
            minMultiSegmentBytes: 1024 * 1024);

        string singleDest = Path.Combine(sb.Paths.TempDir, "small-single.bin");
        await smallThresholdDownloader.DownloadFileAsync(ExternalToolKind.YtDlp, new Uri($"{server.BaseUrl}/small"), singleDest);
        Assert.Equal(0, multiSliceRequests);
        Assert.Equal(payload, await File.ReadAllBytesAsync(singleDest));
    }

    [Fact]
    public async Task ComponentHttpDownloader_MultiSegment_RecoversStalledSlice_FallsBackOn200_AndCleansUpOnCancel()
    {
        using var sb = new TestSandbox();
        byte[] payload = Enumerable.Range(0, 256 * 1024).Select(i => (byte)((i * 19 + 5) & 0xff)).ToArray();
        int stalledFirstSliceOnce = 0;

        await using var server = new LoopbackByteRangeServer(async (path, rangeStart, rangeEnd, stream, ct) =>
        {
            if (rangeStart is 0 && rangeEnd is 0)
            {
                await WriteHttpResponseAsync(stream, "206 Partial Content", new Dictionary<string, string>
                {
                    ["Content-Length"] = "1",
                    ["Content-Range"] = $"bytes 0-0/{payload.Length}",
                    ["Accept-Ranges"] = "bytes",
                }, payload[..1], ct);
                return;
            }

            if (path == "/fallback200" && rangeStart is not null && rangeEnd is not null)
            {
                await WriteHttpResponseAsync(stream, "200 OK", new Dictionary<string, string>
                {
                    ["Content-Length"] = payload.Length.ToString(),
                }, payload, ct);
                return;
            }

            if (rangeStart is null || rangeEnd is null)
            {
                await WriteHttpResponseAsync(stream, "200 OK", new Dictionary<string, string>
                {
                    ["Content-Length"] = payload.Length.ToString(),
                }, payload, ct);
                return;
            }

            if (path == "/cancel" && rangeStart == 0)
            {
                int s = (int)rangeStart.Value;
                int e = (int)rangeEnd.Value;
                await WriteHttpHeadersAsync(stream, "206 Partial Content", new Dictionary<string, string>
                {
                    ["Content-Length"] = (e - s + 1).ToString(),
                    ["Content-Range"] = $"bytes {s}-{e}/{payload.Length}",
                }, ct);
                await stream.WriteAsync(payload.AsMemory(s, 4096), ct);
                await stream.FlushAsync(ct);
                await Task.Delay(TimeSpan.FromSeconds(10), ct);
                return;
            }

            if (path == "/stalled-slice" && rangeStart == 0 && Interlocked.Exchange(ref stalledFirstSliceOnce, 1) == 0)
            {
                int s = (int)rangeStart.Value;
                int e = (int)rangeEnd.Value;
                await WriteHttpHeadersAsync(stream, "206 Partial Content", new Dictionary<string, string>
                {
                    ["Content-Length"] = (e - s + 1).ToString(),
                    ["Content-Range"] = $"bytes {s}-{e}/{payload.Length}",
                }, ct);
                await stream.WriteAsync(payload.AsMemory(s, 16 * 1024), ct);
                await stream.FlushAsync(ct);
                try { await Task.Delay(TimeSpan.FromSeconds(5), ct); } catch (OperationCanceledException) { }
                return;
            }

            int start = (int)rangeStart.Value;
            int end = (int)rangeEnd.Value;
            int len = end - start + 1;
            await WriteHttpResponseAsync(stream, "206 Partial Content", new Dictionary<string, string>
            {
                ["Content-Length"] = len.ToString(),
                ["Content-Range"] = $"bytes {start}-{end}/{payload.Length}",
            }, payload[start..(end + 1)], ct);
        });

        var obs = new ObservabilityService(sb.Paths, "test");
        var downloader = new ComponentHttpDownloader(
            (timeout, allowAutoRedirect) =>
            {
                var client = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = allowAutoRedirect, UseProxy = false })
                {
                    Timeout = timeout,
                };
                return (client, true);
            },
            obs,
            allowLoopbackForTesting: true,
            stallTimeout: TimeSpan.FromMilliseconds(220),
            maxConnections: 4,
            minMultiSegmentBytes: 128 * 1024);

        // 1. Slice stall triggers partial slice retry from offset 16 KiB and assembles full byte-exact file.
        string stalledDest = Path.Combine(sb.Paths.TempDir, "multi-stall.bin");
        await downloader.DownloadFileAsync(ExternalToolKind.Ffmpeg, new Uri($"{server.BaseUrl}/stalled-slice"), stalledDest);
        Assert.Equal(1, stalledFirstSliceOnce);
        Assert.Equal(payload, await File.ReadAllBytesAsync(stalledDest));

        // 2. Server returning 200 OK to slice range falls back cleanly to single stream without corruption.
        string fallbackDest = Path.Combine(sb.Paths.TempDir, "multi-fallback.bin");
        await downloader.DownloadFileAsync(ExternalToolKind.Ffmpeg, new Uri($"{server.BaseUrl}/fallback200"), fallbackDest);
        Assert.Equal(payload, await File.ReadAllBytesAsync(fallbackDest));

        // 3. Cancellation releases SafeFileHandle & deletes .part file cleanly.
        string cancelDest = Path.Combine(sb.Paths.TempDir, "multi-cancel.bin");
        using var cts = new CancellationTokenSource(120);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            downloader.DownloadFileAsync(ExternalToolKind.Ffmpeg, new Uri($"{server.BaseUrl}/cancel"), cancelDest, ct: cts.Token));
        Assert.False(File.Exists(cancelDest));
        Assert.False(File.Exists(cancelDest + ".part"));
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private static async Task WriteHttpHeadersAsync(
        NetworkStream stream,
        string status,
        Dictionary<string, string> headers,
        CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.Append($"HTTP/1.1 {status}\r\nConnection: close\r\n");
        foreach ((string k, string v) in headers)
        {
            sb.Append($"{k}: {v}\r\n");
        }
        sb.Append("\r\n");
        await stream.WriteAsync(Encoding.ASCII.GetBytes(sb.ToString()), ct);
    }

    private static async Task WriteHttpResponseAsync(
        NetworkStream stream,
        string status,
        Dictionary<string, string> headers,
        byte[] body,
        CancellationToken ct)
    {
        await WriteHttpHeadersAsync(stream, status, headers, ct);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, ct);
        }
        await stream.FlushAsync(ct);
    }

    private sealed class LoopbackByteRangeServer : IAsyncDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();
        private readonly Func<string, long?, long?, NetworkStream, CancellationToken, Task> _handler;
        private readonly Task _acceptLoop;

        public LoopbackByteRangeServer(Func<string, long?, NetworkStream, CancellationToken, Task> handler)
            : this((path, start, _, stream, ct) => handler(path, start, stream, ct))
        {
        }

        public LoopbackByteRangeServer(Func<string, long?, long?, NetworkStream, CancellationToken, Task> handler)
        {
            _handler = handler;
            _listener.Start();
            int port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUrl = $"http://127.0.0.1:{port}";
            _acceptLoop = Task.Run(AcceptLoopAsync);
        }

        public string BaseUrl { get; }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }

                _ = Task.Run(async () =>
                {
                    using (client)
                    await using (NetworkStream stream = client.GetStream())
                    {
                        try
                        {
                            using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
                            string? requestLine = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                            if (string.IsNullOrWhiteSpace(requestLine))
                            {
                                return;
                            }

                            string[] parts = requestLine.Split(' ');
                            string path = parts.Length >= 2 ? parts[1] : "/";
                            long? rangeStart = null;
                            long? rangeEnd = null;
                            while (true)
                            {
                                string? headerLine = await reader.ReadLineAsync(_cts.Token).ConfigureAwait(false);
                                if (string.IsNullOrEmpty(headerLine))
                                {
                                    break;
                                }

                                if (headerLine.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)
                                    && headerLine.Contains("bytes=", StringComparison.OrdinalIgnoreCase))
                                {
                                    string spec = headerLine[(headerLine.IndexOf("bytes=", StringComparison.OrdinalIgnoreCase) + 6)..].Trim();
                                    string[] bounds = spec.Split('-');
                                    if (bounds.Length >= 1 && long.TryParse(bounds[0], out long rs))
                                    {
                                        rangeStart = rs;
                                    }
                                    if (bounds.Length >= 2 && long.TryParse(bounds[1], out long re))
                                    {
                                        rangeEnd = re;
                                    }
                                }
                            }

                            await _handler(path, rangeStart, rangeEnd, stream, _cts.Token).ConfigureAwait(false);
                        }
                        catch
                        {
                            // Expected when client aborts slow/stalled connection.
                        }
                    }
                });
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();
            _listener.Stop();
            try
            {
                await _acceptLoop.ConfigureAwait(false);
            }
            catch
            {
                // Ignore stop race.
            }
            _cts.Dispose();
        }
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
