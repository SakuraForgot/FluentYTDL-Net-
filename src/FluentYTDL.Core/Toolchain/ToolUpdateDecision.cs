using System.Globalization;
using FluentYTDL.Contracts.Toolchain;

namespace FluentYTDL.Core.Toolchain;

/// <param name="PendingApply">A newer version is already downloaded and waits for the running tasks to finish.</param>
/// <param name="PotStatusCode">Health of the installed POT provider; null for every other tool.</param>
internal sealed record InstalledToolState(
    string? Version,
    ToolInstallManifest? Manifest,
    bool PendingApply,
    bool FfprobeHealthy,
    string? ExeSha256,
    string? PotStatusCode);

/// <summary>Decides whether the online release should replace the installed one. No disk or network access.</summary>
internal static class ToolUpdateDecision
{
    public const int FfmpegFreshnessWindowDays = 30;

    public static ToolReleaseCheckResult Decide(
        ExternalToolKind kind,
        string channelKey,
        ToolReleaseLookup release,
        InstalledToolState installed)
    {
        (string? latestVersion, string? dlUrl, string? htmlUrl, _, bool rateLimited, int? rateLimitResetSeconds, bool fromCache, DateTimeOffset checkedAt) = release;
        string? currentVer = installed.Version;
        string? normalizedExpectedSha = ReleaseAssets.NormalizeSha256OrNull(release.ExpectedSha256);

        if (rateLimited)
        {
            return new ToolReleaseCheckResult(
                kind,
                channelKey,
                currentVer,
                latestVersion,
                UpdateAvailable: false,
                DownloadUrl: null,
                htmlUrl,
                RateLimited: true,
                rateLimitResetSeconds,
                fromCache,
                checkedAt,
                LatestIncompatible: false,
                StatusCode: "toolchain_rate_limited",
                ExpectedSha256: normalizedExpectedSha);
        }

        if (kind == ExternalToolKind.Deno && !string.IsNullOrWhiteSpace(latestVersion) && !PotBundleManager.IsDenoVersionInPotRange(latestVersion))
        {
            return new ToolReleaseCheckResult(
                kind,
                channelKey,
                currentVer,
                latestVersion,
                UpdateAvailable: false,
                DownloadUrl: null,
                htmlUrl,
                RateLimited: false,
                RateLimitResetSeconds: null,
                fromCache,
                checkedAt,
                LatestIncompatible: true,
                StatusCode: "deno_release_incompatible",
                ExpectedSha256: null);
        }

        string? statusCode = installed.PotStatusCode;

        if (installed.PendingApply)
        {
            return new ToolReleaseCheckResult(
                kind,
                channelKey,
                currentVer,
                latestVersion,
                UpdateAvailable: false,
                DownloadUrl: null,
                htmlUrl,
                RateLimited: false,
                RateLimitResetSeconds: null,
                fromCache,
                checkedAt,
                LatestIncompatible: false,
                StatusCode: "tool_pending_apply",
                ExpectedSha256: normalizedExpectedSha);
        }

        ToolInstallManifest? manifest = installed.Manifest;

        if (kind == ExternalToolKind.Ffmpeg && !string.IsNullOrWhiteSpace(currentVer))
        {
            if (!installed.FfprobeHealthy)
            {
                return new ToolReleaseCheckResult(
                    kind,
                    channelKey,
                    currentVer,
                    latestVersion,
                    UpdateAvailable: !string.IsNullOrWhiteSpace(dlUrl),
                    dlUrl,
                    htmlUrl,
                    RateLimited: false,
                    RateLimitResetSeconds: null,
                    fromCache,
                    checkedAt,
                    LatestIncompatible: false,
                    StatusCode: "ffmpeg_ffprobe_missing",
                    ExpectedSha256: normalizedExpectedSha);
            }

            if (!ToolVersions.TryParseYtDlpFfmpegBuildDate(currentVer, out DateOnly installedBuildDate))
            {
                return new ToolReleaseCheckResult(
                    kind,
                    channelKey,
                    currentVer,
                    latestVersion,
                    UpdateAvailable: false,
                    DownloadUrl: null,
                    htmlUrl,
                    RateLimited: false,
                    RateLimitResetSeconds: null,
                    fromCache,
                    checkedAt,
                    LatestIncompatible: false,
                    StatusCode: "ffmpeg_third_party_build",
                    ExpectedSha256: normalizedExpectedSha);
            }

            if (!string.IsNullOrWhiteSpace(normalizedExpectedSha)
                && !string.IsNullOrWhiteSpace(manifest?.PackageSha256)
                && string.Equals(manifest.Version, currentVer, StringComparison.OrdinalIgnoreCase)
                && string.Equals(manifest.PackageSha256, normalizedExpectedSha, StringComparison.OrdinalIgnoreCase))
            {
                return new ToolReleaseCheckResult(
                    kind,
                    channelKey,
                    currentVer,
                    latestVersion,
                    UpdateAvailable: false,
                    dlUrl,
                    htmlUrl,
                    RateLimited: false,
                    RateLimitResetSeconds: null,
                    fromCache,
                    checkedAt,
                    LatestIncompatible: false,
                    StatusCode: null,
                    ExpectedSha256: normalizedExpectedSha);
            }

            if (!string.IsNullOrWhiteSpace(latestVersion)
                && DateOnly.TryParseExact(latestVersion.Trim(), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly remoteBuildDate))
            {
                if (remoteBuildDate <= installedBuildDate)
                {
                    return new ToolReleaseCheckResult(
                        kind,
                        channelKey,
                        currentVer,
                        latestVersion,
                        UpdateAvailable: false,
                        dlUrl,
                        htmlUrl,
                        RateLimited: false,
                        RateLimitResetSeconds: null,
                        fromCache,
                        checkedAt,
                        LatestIncompatible: false,
                        StatusCode: null,
                        ExpectedSha256: normalizedExpectedSha);
                }

                int ageDays = remoteBuildDate.DayNumber - installedBuildDate.DayNumber;
                if (ageDays < FfmpegFreshnessWindowDays)
                {
                    return new ToolReleaseCheckResult(
                        kind,
                        channelKey,
                        currentVer,
                        latestVersion,
                        UpdateAvailable: false,
                        dlUrl,
                        htmlUrl,
                        RateLimited: false,
                        RateLimitResetSeconds: null,
                        fromCache,
                        checkedAt,
                        LatestIncompatible: false,
                        StatusCode: "ffmpeg_fresh_within_window",
                        ExpectedSha256: normalizedExpectedSha);
                }
            }
        }

        if (kind == ExternalToolKind.YtDlp && string.Equals(channelKey, "sabr", StringComparison.OrdinalIgnoreCase))
        {
            string? sabrInstalledChannel = manifest?.Channel;
            bool sabrChannelChanged = !string.IsNullOrWhiteSpace(sabrInstalledChannel)
                && !string.Equals(sabrInstalledChannel, channelKey, StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(normalizedExpectedSha))
            {
                bool shaMatches = !string.IsNullOrWhiteSpace(installed.ExeSha256)
                    && string.Equals(installed.ExeSha256, normalizedExpectedSha, StringComparison.OrdinalIgnoreCase);
                bool sabrUpdateAvailable = (!shaMatches || sabrChannelChanged) && !string.IsNullOrWhiteSpace(dlUrl);
                string? displayLatest = shaMatches && !string.IsNullOrWhiteSpace(currentVer)
                    ? currentVer
                    : latestVersion;

                return new ToolReleaseCheckResult(
                    kind,
                    channelKey,
                    currentVer,
                    displayLatest,
                    sabrUpdateAvailable,
                    dlUrl,
                    htmlUrl,
                    RateLimited: false,
                    RateLimitResetSeconds: null,
                    fromCache,
                    checkedAt,
                    LatestIncompatible: false,
                    StatusCode: statusCode,
                    ExpectedSha256: normalizedExpectedSha);
            }
        }

        string? installedChannel = kind == ExternalToolKind.YtDlp ? manifest?.Channel : null;
        bool channelChanged = kind == ExternalToolKind.YtDlp
            && !string.IsNullOrWhiteSpace(installedChannel)
            && !string.Equals(installedChannel, channelKey, StringComparison.OrdinalIgnoreCase);

        bool updateAvailable = (ToolVersions.IsToolUpdateAvailable(kind, currentVer, latestVersion) || channelChanged)
            && !string.IsNullOrWhiteSpace(dlUrl);

        return new ToolReleaseCheckResult(
            kind,
            channelKey,
            currentVer,
            latestVersion,
            updateAvailable,
            dlUrl,
            htmlUrl,
            RateLimited: false,
            RateLimitResetSeconds: null,
            fromCache,
            checkedAt,
            LatestIncompatible: false,
            StatusCode: statusCode,
            ExpectedSha256: normalizedExpectedSha);
    }
}
