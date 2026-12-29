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
    DateTimeOffset CheckedAtUtc,
    string? ReleaseTag = null,
    DateTimeOffset? PublishedAtUtc = null);

/// <summary>
/// Finds the newest online release of a tool: from the cache for 24 hours, then GitHub.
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

    public static ToolReleaseTarget ResolveTarget(
        ExternalToolKind kind,
        YtDlpChannelKind channel,
        YouTubeSabrPolicy sabrPolicy) => kind switch
    {
        ExternalToolKind.YtDlp => ResolveYtDlpTarget(channel, sabrPolicy),
        ExternalToolKind.Deno => new("denoland", "deno", "stable", "deno:stable"),
        ExternalToolKind.Ffmpeg => new("yt-dlp", "FFmpeg-Builds", "stable", "ffmpeg:builds"),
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
            return cached.ToLookup(cached.CheckedAtUtc);
        }

        bool isSabrChannel = kind == ExternalToolKind.YtDlp
            && channel == YtDlpChannelKind.Sabr
            && sabrPolicy.Enabled
            && sabrPolicy.UseForkRepositoryForSabrChannel;

        if (isSabrChannel)
        {
            return await sabrReleases.LookUpAsync(owner, repo, cacheKey, cache, ct).ConfigureAwait(false);
        }

        string apiUrl = $"{GitHubApiBaseUrl}/repos/{owner}/{repo}/releases{(kind == ExternalToolKind.Ffmpeg ? FfmpegReleases.ListQuery : "/latest")}";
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
                    releaseCache.Put(cacheKey, prev with { CheckedAtUtc = now });
                    return prev.ToLookup(now);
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

                    JsonElement root = kind == ExternalToolKind.Ffmpeg ? FfmpegReleases.PickNewest(doc.RootElement) : doc.RootElement;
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
                        dlUrl = ReleaseAssets.FindMatchingAssetUrl(kind, root, out expectedSha, out string? checksumAssetUrl, out string? matchedAssetName);
                        latestVersion = ToolVersions.NormalizeRemoteVersion(kind, rawTag, releaseName, matchedAssetName);
                        if (string.IsNullOrWhiteSpace(expectedSha) && !string.IsNullOrWhiteSpace(checksumAssetUrl))
                        {
                            expectedSha = await ReleaseAssets.TryFetchAssetSha256FromChecksumFileAsync(http, kind, checksumAssetUrl, matchedAssetName, ct).ConfigureAwait(false);
                        }
                    }

                    string? etag = resp.Headers.ETag?.ToString();
                    DateTimeOffset checkedAt = DateTimeOffset.UtcNow;
                    var found = new CachedReleaseEntry(latestVersion, dlUrl, htmlUrl, etag, checkedAt, rawTag, expectedSha, ReleaseAssets.ReadPublishedAt(root));
                    releaseCache.Put(cacheKey, found);

                    observability?.Log(
                        TraceLogLevel.Info,
                        "toolchain.check",
                        $"{kind} remote={latestVersion ?? "none"}, url={!string.IsNullOrWhiteSpace(dlUrl)}, sha={!string.IsNullOrWhiteSpace(expectedSha)}");

                    return found.ToLookup(checkedAt, fromCache: false);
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
}
