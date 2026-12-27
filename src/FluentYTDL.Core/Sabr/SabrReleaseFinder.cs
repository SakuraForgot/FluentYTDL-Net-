using System.Globalization;
using System.Net;
using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Sabr;

/// <summary>
/// Finds the newest build of the self-made SABR yt-dlp. Its releases are all prereleases, so GitHub's
/// "latest release" does not list them; the build time in <c>BUILD_INFO.json</c> decides.
/// </summary>
internal sealed class SabrReleaseFinder(
    ToolHttpClients httpClients,
    ToolReleaseCache releaseCache,
    ObservabilityService? observability)
{
    public async Task<ToolReleaseLookup> LookUpAsync(
        string owner,
        string repo,
        string cacheKey,
        ReleaseCacheStore cache,
        CancellationToken ct)
    {
        string apiUrl = $"{ToolReleaseChecker.GitHubApiBaseUrl}/repos/{owner}/{repo}/releases?per_page=30";
        cache.Entries.TryGetValue(cacheKey, out CachedReleaseEntry? prev);

        observability?.Log(TraceLogLevel.Info, "toolchain.check", $"Checking SABR prereleases at {apiUrl}");

        HttpClient http = httpClients.Acquire(TimeSpan.FromSeconds(25), out bool ownsClient);
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, apiUrl);
            if (prev is not null && !string.IsNullOrWhiteSpace(prev.ETag))
            {
                req.Headers.IfNoneMatch.ParseAdd(prev.ETag);
            }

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
                int? resetSec = ToolHttpClients.TryParseRateLimitResetSeconds(resp.Headers);
                return new ToolReleaseLookup(
                    prev?.LatestTag,
                    prev?.AssetDownloadUrl,
                    prev?.HtmlUrl,
                    prev?.ExpectedSha256,
                    RateLimited: true,
                    RateLimitResetSeconds: resetSec,
                    FromCache: prev is not null,
                    DateTimeOffset.UtcNow);
            }

            resp.EnsureSuccessStatusCode();
            using JsonDocument doc = await JsonDocument.ParseAsync(
                await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);

            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("Expected JSON array from SABR /releases endpoint.");
            }

            var candidates = new List<SabrReleaseCandidate>();
            var fallbackSlots = new List<SabrReleaseCandidate>();

            foreach (JsonElement releaseEl in doc.RootElement.EnumerateArray())
            {
                bool isDraft = releaseEl.TryGetProperty("draft", out JsonElement draftEl) && draftEl.ValueKind == JsonValueKind.True;
                if (isDraft)
                {
                    continue;
                }

                string? exeUrl = ReleaseAssets.FindMatchingAssetUrl(ExternalToolKind.YtDlp, releaseEl, out string? assetDigest, out string? shaSumsUrl, out _);
                if (string.IsNullOrWhiteSpace(exeUrl))
                {
                    continue;
                }

                string? rawTag = releaseEl.TryGetProperty("tag_name", out JsonElement tagEl) ? tagEl.GetString()?.Trim() : null;
                string? releaseName = releaseEl.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString()?.Trim() : null;
                string? htmlUrl = releaseEl.TryGetProperty("html_url", out JsonElement htmlEl) ? htmlEl.GetString() : null;
                DateTimeOffset publishedAt = releaseEl.TryGetProperty("published_at", out JsonElement pubEl)
                    && DateTimeOffset.TryParse(pubEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsedPub)
                    ? parsedPub
                    : DateTimeOffset.MinValue;

                string? buildInfoUrl = ReleaseAssets.FindNamedAssetUrl(releaseEl, "BUILD_INFO.json");
                fallbackSlots.Add(new SabrReleaseCandidate(
                    Version: rawTag ?? releaseName,
                    RawTag: rawTag,
                    DownloadUrl: exeUrl,
                    HtmlUrl: htmlUrl,
                    ExpectedSha256: assetDigest,
                    ChecksumFileUrl: shaSumsUrl,
                    BuildTimeUtc: publishedAt));

                if (!string.IsNullOrWhiteSpace(buildInfoUrl) && candidates.Count < 8)
                {
                    SabrReleaseCandidate? parsed = await TryFetchSabrBuildInfoCandidateAsync(
                        http,
                        owner,
                        repo,
                        buildInfoUrl,
                        rawTag,
                        exeUrl,
                        htmlUrl,
                        assetDigest,
                        shaSumsUrl,
                        publishedAt,
                        ct).ConfigureAwait(false);
                    if (parsed is not null)
                    {
                        candidates.Add(parsed);
                    }
                }
            }

            SabrReleaseCandidate? chosen = candidates
                .OrderByDescending(c => c.BuildTimeUtc)
                .FirstOrDefault()
                ?? fallbackSlots.OrderByDescending(c => c.BuildTimeUtc).FirstOrDefault();

            if (chosen is null)
            {
                throw new InvalidDataException($"No matching Windows x64 SABR yt-dlp release found in {owner}/{repo}.");
            }

            string? expectedSha = chosen.ExpectedSha256;
            if (string.IsNullOrWhiteSpace(expectedSha) && !string.IsNullOrWhiteSpace(chosen.ChecksumFileUrl))
            {
                expectedSha = await ReleaseAssets.TryFetchAssetSha256FromChecksumFileAsync(
                    http,
                    ExternalToolKind.YtDlp,
                    chosen.ChecksumFileUrl,
                    "yt-dlp.exe",
                    ct).ConfigureAwait(false);
            }

            string? etag = resp.Headers.ETag?.ToString();
            DateTimeOffset checkedAt = DateTimeOffset.UtcNow;
            cache.Entries[cacheKey] = new CachedReleaseEntry(
                chosen.Version,
                chosen.DownloadUrl,
                chosen.HtmlUrl,
                etag,
                checkedAt,
                chosen.RawTag,
                expectedSha);
            releaseCache.Save(cache);

            observability?.Log(
                TraceLogLevel.Info,
                "toolchain.check",
                $"SABR release selected: tag={chosen.RawTag ?? "none"}, ver={chosen.Version ?? "none"}, sha={expectedSha?[..12] ?? "none"}");

            return new ToolReleaseLookup(
                chosen.Version,
                chosen.DownloadUrl,
                chosen.HtmlUrl,
                expectedSha,
                RateLimited: false,
                RateLimitResetSeconds: null,
                FromCache: false,
                checkedAt);
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    private async Task<SabrReleaseCandidate?> TryFetchSabrBuildInfoCandidateAsync(
        HttpClient http,
        string owner,
        string repo,
        string buildInfoUrl,
        string? rawTag,
        string exeUrl,
        string? htmlUrl,
        string? assetDigest,
        string? shaSumsUrl,
        DateTimeOffset publishedAt,
        CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage infoResp = await http.GetAsync(buildInfoUrl, ct).ConfigureAwait(false);
            if (!infoResp.IsSuccessStatusCode)
            {
                return null;
            }

            using JsonDocument infoDoc = await JsonDocument.ParseAsync(
                await infoResp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);

            JsonElement root = infoDoc.RootElement;
            string expectedRepo = $"{owner}/{repo}";
            if (root.TryGetProperty("release_repository", out JsonElement repoEl)
                && repoEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(repoEl.GetString())
                && !string.Equals(repoEl.GetString()?.Trim(), expectedRepo, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (root.TryGetProperty("architecture", out JsonElement archEl)
                && archEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(archEl.GetString())
                && !string.Equals(archEl.GetString()?.Trim(), "Windows x64", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (root.TryGetProperty("variant", out JsonElement varEl)
                && varEl.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(varEl.GetString())
                && !string.Equals(varEl.GetString()?.Trim(), "sabr-test", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            string? exeSha = root.TryGetProperty("exe_sha256", out JsonElement shaEl)
                ? ReleaseAssets.NormalizeSha256OrNull(shaEl.GetString())
                : null;
            if (!string.IsNullOrWhiteSpace(exeSha)
                && !string.IsNullOrWhiteSpace(assetDigest)
                && !string.Equals(exeSha, assetDigest, StringComparison.OrdinalIgnoreCase))
            {
                observability?.Log(TraceLogLevel.Warning, "toolchain.sabr", $"BUILD_INFO.json exe_sha256 disagrees with asset digest for {rawTag}; skipping release.");
                return null;
            }

            DateTimeOffset buildTime = root.TryGetProperty("build_time_utc", out JsonElement btEl)
                && DateTimeOffset.TryParse(btEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsedBt)
                ? parsedBt
                : publishedAt;

            string? tag = root.TryGetProperty("tag", out JsonElement tagEl) && !string.IsNullOrWhiteSpace(tagEl.GetString())
                ? tagEl.GetString()!.Trim()
                : rawTag;
            string? version = root.TryGetProperty("version", out JsonElement verEl) && !string.IsNullOrWhiteSpace(verEl.GetString())
                ? verEl.GetString()!.Trim()
                : tag;

            return new SabrReleaseCandidate(
                Version: version,
                RawTag: tag,
                DownloadUrl: exeUrl,
                HtmlUrl: htmlUrl,
                ExpectedSha256: exeSha ?? assetDigest,
                ChecksumFileUrl: shaSumsUrl,
                BuildTimeUtc: buildTime);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    private sealed record SabrReleaseCandidate(
        string? Version,
        string? RawTag,
        string DownloadUrl,
        string? HtmlUrl,
        string? ExpectedSha256,
        string? ChecksumFileUrl,
        DateTimeOffset BuildTimeUtc);
}
