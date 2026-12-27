using System.Globalization;
using System.Net;
using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Sabr;

namespace FluentYTDL.Core.Toolchain;

/// <summary>Where a tool's releases are published. Every yt-dlp channel has its own.</summary>
internal sealed record ToolReleaseTarget(string Owner, string Repo, string ChannelKey, string CacheKey);

/// <summary>The newest release found online, before it is compared with what is installed.</summary>
internal sealed record ToolReleaseLookup(
    string? LatestVersion,
    string? DownloadUrl,
    string? HtmlUrl,
    string? ExpectedSha256,
    bool RateLimited,
    int? RateLimitResetSeconds,
    bool FromCache,
    DateTimeOffset CheckedAtUtc);

/// <summary>
/// Finds the newest online release of a tool: from the cache for 24 hours, then GitHub, then the mirror.
/// Knows nothing about what is installed; <see cref="ToolUpdateDecision"/> compares the two.
/// </summary>
internal sealed class ToolReleaseChecker(
    ToolHttpClients httpClients,
    ToolReleaseCache releaseCache,
    SabrReleaseFinder sabrReleases,
    ObservabilityService? observability)
{
    public const string GitHubApiBaseUrl = "https://api.github.com";
    public const string GitHubDownloadBaseUrl = "https://github.com";
    private const string MirrorBaseUrl = "https://fluentytdl.sakuraforgot.com/v1";

    public static ToolReleaseTarget ResolveTarget(
        ExternalToolKind kind,
        YtDlpChannelKind channel,
        YouTubeSabrPolicy sabrPolicy) => kind switch
    {
        ExternalToolKind.YtDlp => ResolveYtDlpTarget(channel, sabrPolicy),
        ExternalToolKind.Deno => new("denoland", "deno", "stable", "deno:stable"),
        ExternalToolKind.Ffmpeg => new("yt-dlp", "FFmpeg-Builds", "stable", "ffmpeg:stable"),
        ExternalToolKind.AtomicParsley => new("wez", "atomicparsley", "stable", "atomic_parsley:stable"),
        ExternalToolKind.PotProvider => new("Brainicism", "bgutil-ytdlp-pot-provider", "stable", "pot_provider:stable"),
        _ => throw new NotSupportedException($"Online release check is not supported for tool '{kind}'."),
    };

    public async Task<ToolReleaseLookup> LookUpAsync(
        ExternalToolKind kind,
        YtDlpChannelKind channel,
        ToolReleaseTarget target,
        YouTubeSabrPolicy sabrPolicy,
        bool forceRefresh,
        CancellationToken ct)
    {
        (string owner, string repo, _, string cacheKey) = target;
        ReleaseCacheStore cache = releaseCache.Load();

        if (!forceRefresh
            && cache.Entries.TryGetValue(cacheKey, out CachedReleaseEntry? cached)
            && cached.CheckedAtUtc > DateTimeOffset.UtcNow.AddHours(-24))
        {
            return new ToolReleaseLookup(
                cached.LatestTag,
                cached.AssetDownloadUrl,
                cached.HtmlUrl,
                cached.ExpectedSha256,
                RateLimited: false,
                RateLimitResetSeconds: null,
                FromCache: true,
                cached.CheckedAtUtc);
        }

        bool isSabrChannel = kind == ExternalToolKind.YtDlp
            && channel == YtDlpChannelKind.Sabr
            && sabrPolicy.Enabled
            && sabrPolicy.UseForkRepositoryForSabrChannel;

        if (isSabrChannel)
        {
            return await sabrReleases.LookUpAsync(owner, repo, cacheKey, cache, ct).ConfigureAwait(false);
        }

        string apiUrl = $"{GitHubApiBaseUrl}/repos/{owner}/{repo}/releases/latest";
        cache.Entries.TryGetValue(cacheKey, out CachedReleaseEntry? prev);

        observability?.Log(TraceLogLevel.Info, "toolchain.check", $"Checking {kind} release at {apiUrl}");

        HttpClient http = httpClients.Acquire(TimeSpan.FromSeconds(20), out bool ownsClient);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            if (prev is not null && !string.IsNullOrWhiteSpace(prev.ETag))
            {
                req.Headers.IfNoneMatch.ParseAdd(prev.ETag);
            }

            bool rateLimited = false;
            int? rateLimitResetSec = null;
            Exception? upstreamFailure = null;

            try
            {
                using HttpResponseMessage resp = await http.SendAsync(req, ct).ConfigureAwait(false);
                if (resp.StatusCode == HttpStatusCode.NotModified && prev is not null)
                {
                    DateTimeOffset now = DateTimeOffset.UtcNow;
                    cache.Entries[cacheKey] = prev with { CheckedAtUtc = now };
                    releaseCache.Save(cache);
                    return new ToolReleaseLookup(
                        prev.LatestTag,
                        prev.AssetDownloadUrl,
                        prev.HtmlUrl,
                        prev.ExpectedSha256,
                        RateLimited: false,
                        RateLimitResetSeconds: null,
                        FromCache: true,
                        now);
                }

                if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                {
                    rateLimited = true;
                    rateLimitResetSec = ToolHttpClients.TryParseRateLimitResetSeconds(resp.Headers);
                }
                else if ((int)resp.StatusCode >= 500)
                {
                    upstreamFailure = new HttpRequestException($"GitHub API returned {(int)resp.StatusCode}.", null, resp.StatusCode);
                }
                else
                {
                    resp.EnsureSuccessStatusCode();
                    using JsonDocument doc = await JsonDocument.ParseAsync(
                        await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                        cancellationToken: ct).ConfigureAwait(false);

                    JsonElement root = doc.RootElement;
                    string? rawTag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : null;
                    string? releaseName = root.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
                    string? htmlUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) ? htmlEl.GetString() : null;

                    string? latestVersion;
                    string? dlUrl;
                    string? expectedSha = null;

                    if (kind == ExternalToolKind.PotProvider)
                    {
                        (latestVersion, rawTag, dlUrl, expectedSha) = ReleaseAssets.ParsePotReleaseResponse(root, rawTag);
                    }
                    else
                    {
                        latestVersion = ToolVersions.NormalizeRemoteVersion(kind, rawTag, releaseName);
                        dlUrl = ReleaseAssets.FindMatchingAssetUrl(kind, root, out expectedSha, out string? checksumAssetUrl, out string? matchedAssetName);
                        if (string.IsNullOrWhiteSpace(expectedSha) && !string.IsNullOrWhiteSpace(checksumAssetUrl))
                        {
                            expectedSha = await ReleaseAssets.TryFetchAssetSha256FromChecksumFileAsync(http, kind, checksumAssetUrl, matchedAssetName, ct).ConfigureAwait(false);
                        }
                    }

                    string? etag = resp.Headers.ETag?.ToString();
                    DateTimeOffset checkedAt = DateTimeOffset.UtcNow;
                    cache.Entries[cacheKey] = new CachedReleaseEntry(latestVersion, dlUrl, htmlUrl, etag, checkedAt, rawTag, expectedSha);
                    releaseCache.Save(cache);

                    observability?.Log(
                        TraceLogLevel.Info,
                        "toolchain.check",
                        $"{kind} remote={latestVersion ?? "none"}, url={!string.IsNullOrWhiteSpace(dlUrl)}, sha={!string.IsNullOrWhiteSpace(expectedSha)}");

                    return new ToolReleaseLookup(
                        latestVersion,
                        dlUrl,
                        htmlUrl,
                        expectedSha,
                        RateLimited: false,
                        RateLimitResetSeconds: null,
                        FromCache: false,
                        checkedAt);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
            {
                upstreamFailure = ex;
            }

            // Mirror failover ONLY for standard stable/nightly/master components (NEVER sabr or pot_provider).
            string? mirrorUrl = TryGetMirrorMetadataUrl(kind, channel);
            if (!string.IsNullOrWhiteSpace(mirrorUrl))
            {
                observability?.Log(
                    TraceLogLevel.Warning,
                    "toolchain.check",
                    $"GitHub check failed for {kind} (rateLimited={rateLimited}); failing over to metadata mirror.");
                ToolReleaseLookup? mirrorResult = await TryCheckViaMirrorAsync(
                    http,
                    kind,
                    owner,
                    repo,
                    cacheKey,
                    mirrorUrl,
                    cache,
                    ct).ConfigureAwait(false);
                if (mirrorResult is not null)
                {
                    return mirrorResult;
                }
            }

            if (rateLimited)
            {
                return new ToolReleaseLookup(
                    prev?.LatestTag,
                    prev?.AssetDownloadUrl,
                    prev?.HtmlUrl,
                    prev?.ExpectedSha256,
                    RateLimited: true,
                    RateLimitResetSeconds: rateLimitResetSec,
                    FromCache: prev is not null,
                    DateTimeOffset.UtcNow);
            }

            if (upstreamFailure is not null)
            {
                throw upstreamFailure;
            }

            throw new InvalidOperationException($"Failed to check release metadata for {kind} ({target.ChannelKey}).");
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    public async Task<(string Ver, string Tag, string Url, string? Sha)?> TryResolvePotReleaseByTagAsync(
        string targetVersionTag,
        CancellationToken ct)
    {
        string normalized = targetVersionTag.Trim().TrimStart('v', 'V');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return null;
        }

        string[] candidates = [normalized, $"v{normalized}"];
        HttpClient http = httpClients.Acquire(TimeSpan.FromSeconds(20), out bool ownsClient);
        try
        {
            foreach (string candidate in candidates)
            {
                string tagUrl = $"https://api.github.com/repos/Brainicism/bgutil-ytdlp-pot-provider/releases/tags/{Uri.EscapeDataString(candidate)}";
                try
                {
                    using HttpResponseMessage resp = await http.GetAsync(tagUrl, ct).ConfigureAwait(false);
                    if (resp.StatusCode == HttpStatusCode.NotFound || !resp.IsSuccessStatusCode)
                    {
                        continue;
                    }

                    using JsonDocument doc = await JsonDocument.ParseAsync(
                        await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                        cancellationToken: ct).ConfigureAwait(false);

                    JsonElement root = doc.RootElement;
                    string? rawTag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString() : candidate;
                    (string latestVer, string? resolvedRawTag, string dlUrl, string? sha) = ReleaseAssets.ParsePotReleaseResponse(root, rawTag);
                    return (latestVer, resolvedRawTag ?? candidate, dlUrl, sha);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch
                {
                    // Fall through to try next tag format or /releases/latest fallback.
                }
            }

            return null;
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    private static ToolReleaseTarget ResolveYtDlpTarget(YtDlpChannelKind channel, YouTubeSabrPolicy sabrPolicy)
    {
        (string owner, string repo) = YouTubeSabrModule.ResolveYtDlpRepository(channel, sabrPolicy);
        string channelKey = channel.ToString().ToLowerInvariant();
        return new(owner, repo, channelKey, $"yt_dlp:{channelKey}");
    }

    private static string? TryGetMirrorMetadataUrl(ExternalToolKind kind, YtDlpChannelKind channel)
    {
        return kind switch
        {
            ExternalToolKind.YtDlp when channel == YtDlpChannelKind.Sabr => null,
            ExternalToolKind.YtDlp => $"{MirrorBaseUrl}/updates/components/yt-dlp?channel={channel.ToString().ToLowerInvariant()}",
            ExternalToolKind.Ffmpeg => $"{MirrorBaseUrl}/updates/components/ffmpeg?channel=stable",
            ExternalToolKind.Deno => $"{MirrorBaseUrl}/updates/components/deno?channel=stable",
            ExternalToolKind.AtomicParsley => $"{MirrorBaseUrl}/updates/components/atomicparsley?channel=stable",
            _ => null,
        };
    }

    private async Task<ToolReleaseLookup?> TryCheckViaMirrorAsync(
        HttpClient http,
        ExternalToolKind kind,
        string owner,
        string repo,
        string cacheKey,
        string mirrorUrl,
        ReleaseCacheStore cache,
        CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage resp = await http.GetAsync(mirrorUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument doc = await JsonDocument.ParseAsync(
                await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);

            JsonElement root = doc.RootElement;
            if (root.TryGetProperty("schema_version", out JsonElement schemaEl)
                && schemaEl.ValueKind == JsonValueKind.Number
                && schemaEl.TryGetInt32(out int schemaVer)
                && schemaVer != 1)
            {
                return null;
            }

            if (!root.TryGetProperty("generated_at", out JsonElement genEl)
                || genEl.ValueKind != JsonValueKind.String
                || !DateTimeOffset.TryParse(genEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset generatedAt))
            {
                return null;
            }

            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (generatedAt < now.AddHours(-24) || generatedAt > now.AddMinutes(5))
            {
                observability?.Log(TraceLogLevel.Warning, "toolchain.mirror", $"Rejected mirror response for {kind}: generated_at={generatedAt:O} outside [-24h, +5m] window.");
                return null;
            }

            string expectedRepo = $"{owner}/{repo}";
            if (!root.TryGetProperty("repository", out JsonElement repoEl)
                || repoEl.ValueKind != JsonValueKind.String
                || !string.Equals(repoEl.GetString()?.Trim(), expectedRepo, StringComparison.OrdinalIgnoreCase))
            {
                observability?.Log(TraceLogLevel.Warning, "toolchain.mirror", $"Rejected mirror response for {kind}: repository mismatch.");
                return null;
            }

            string? rawTag = root.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString()?.Trim() : null;
            if (string.IsNullOrWhiteSpace(rawTag))
            {
                return null;
            }

            string? releaseName = root.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() : null;
            string? htmlUrl = root.TryGetProperty("html_url", out JsonElement htmlEl) && htmlEl.ValueKind == JsonValueKind.String
                ? htmlEl.GetString()
                : $"{GitHubDownloadBaseUrl}/{owner}/{repo}/releases/tag/{Uri.EscapeDataString(rawTag)}";

            string? matchedUrl = ReleaseAssets.FindMatchingAssetUrl(kind, root, out string? expectedSha, out _, out string? matchedAssetName);
            if (string.IsNullOrWhiteSpace(matchedUrl) || string.IsNullOrWhiteSpace(matchedAssetName))
            {
                return null;
            }

            // Security: Reconstruct official GitHub download URL rather than trusting arbitrary mirror asset URLs.
            string reconstructedDlUrl =
                $"{GitHubDownloadBaseUrl}/{owner}/{repo}/releases/download/{Uri.EscapeDataString(rawTag)}/{Uri.EscapeDataString(matchedAssetName)}";
            string? latestVersion = ToolVersions.NormalizeRemoteVersion(kind, rawTag, releaseName);

            cache.Entries[cacheKey] = new CachedReleaseEntry(
                latestVersion,
                reconstructedDlUrl,
                htmlUrl,
                ETag: null,
                CheckedAtUtc: now,
                RawTag: rawTag,
                ExpectedSha256: expectedSha);
            releaseCache.Save(cache);

            return new ToolReleaseLookup(
                latestVersion,
                reconstructedDlUrl,
                htmlUrl,
                expectedSha,
                RateLimited: false,
                RateLimitResetSeconds: null,
                FromCache: false,
                now);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            observability?.Log(TraceLogLevel.Warning, "toolchain.mirror", $"Mirror failover failed for {kind}: {ex.Message}");
            return null;
        }
    }
}
