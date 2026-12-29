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
    /// <summary>FFmpeg is built every day; only a build this much newer is worth 200 MB without being asked for.</summary>
    public const int FfmpegOptionalDays = 30;

    public static ToolReleaseCheckResult Decide(
        ExternalToolKind kind,
        string channelKey,
        ToolReleaseLookup release,
        InstalledToolState installed)
    {
        var result = new ToolReleaseCheckResult(
            kind,
            channelKey,
            installed.Version,
            release.LatestVersion,
            UpdateAvailable: false,
            release.DownloadUrl,
            release.HtmlUrl,
            RateLimited: false,
            RateLimitResetSeconds: null,
            release.FromCache,
            release.CheckedAtUtc,
            LatestIncompatible: false,
            StatusCode: installed.PotStatusCode,
            ReleaseAssets.NormalizeSha256OrNull(release.ExpectedSha256),
            ToolUpdateVerdict.Unknown,
            release.ReleaseTag,
            release.PublishedAtUtc);

        if (release.RateLimited)
        {
            return result with
            {
                DownloadUrl = null,
                RateLimited = true,
                RateLimitResetSeconds = release.RateLimitResetSeconds,
                StatusCode = "toolchain_rate_limited",
            };
        }

        if (kind == ExternalToolKind.Deno
            && !string.IsNullOrWhiteSpace(release.LatestVersion)
            && !PotBundleManager.IsDenoVersionInPotRange(release.LatestVersion))
        {
            return result with { DownloadUrl = null, LatestIncompatible = true, StatusCode = "deno_release_incompatible", ExpectedSha256 = null };
        }

        if (installed.PendingApply)
        {
            return result with { DownloadUrl = null, StatusCode = "tool_pending_apply" };
        }

        if (string.IsNullOrWhiteSpace(installed.Version))
        {
            return WithVerdict(result, ToolUpdateVerdict.Update);
        }

        if (kind == ExternalToolKind.Ffmpeg)
        {
            return DecideFfmpeg(result, installed);
        }

        VersionOrder order = OrderOf(result, installed);
        // The program and the release of a SABR build can name different days for the same file.
        return WithVerdict(order == VersionOrder.Same ? result with { LatestVersion = installed.Version } : result, ToVerdict(order));
    }

    private static ToolReleaseCheckResult DecideFfmpeg(ToolReleaseCheckResult result, InstalledToolState installed)
    {
        if (!installed.FfprobeHealthy)
        {
            return WithVerdict(result with { StatusCode = "ffmpeg_ffprobe_missing" }, ToolUpdateVerdict.Update);
        }

        if (FfmpegBuildVersion.TryParse(installed.Version) is not { } have)
        {
            return result with { DownloadUrl = null, StatusCode = "ffmpeg_third_party_build" };
        }

        // Others build FFmpeg with the same numbering, so only the record of the installation tells whose build it is.
        result = result with { StatusCode = installed.Manifest?.Source is null ? "ffmpeg_source_unconfirmed" : null };
        ToolUpdateVerdict verdict = ToVerdict(OrderOf(result, installed));
        bool recent = FfmpegBuildVersion.TryParse(result.LatestVersion) is { } offered && have.DaysUntil(offered) < FfmpegOptionalDays;
        return WithVerdict(result, verdict == ToolUpdateVerdict.Update && recent ? ToolUpdateVerdict.OptionalUpdate : verdict);
    }

    private static VersionOrder OrderOf(ToolReleaseCheckResult result, InstalledToolState installed)
    {
        ToolInstallManifest? manifest = installed.Manifest;
        // The record only counts for the file it was written for.
        bool recorded = manifest is not null && string.Equals(manifest.Version, installed.Version, StringComparison.OrdinalIgnoreCase);
        DateTimeOffset? installedPublished = recorded ? manifest!.PublishedAtUtc : null;

        if (result.Kind == ExternalToolKind.YtDlp)
        {
            // Every core has its own folder; another build in it is one the user put there.
            if (!string.IsNullOrWhiteSpace(manifest?.Channel) && !string.Equals(manifest.Channel, result.Channel, StringComparison.OrdinalIgnoreCase))
            {
                return VersionOrder.Newer;
            }

            // The day in the number of a SABR build is no use: there can be several, and an older source can be built later.
            if (string.Equals(result.Channel, "sabr", StringComparison.OrdinalIgnoreCase) && result.ExpectedSha256 is not null)
            {
                return string.Equals(installed.ExeSha256, result.ExpectedSha256, StringComparison.OrdinalIgnoreCase)
                    ? VersionOrder.Same
                    : ByPublishing(installedPublished, result.LatestPublishedAtUtc) ?? VersionOrder.Newer;
            }
        }

        if (recorded && result.ExpectedSha256 is not null
            && string.Equals(manifest!.PackageSha256, result.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            return VersionOrder.Same;
        }

        VersionOrder order = ToolVersions.Compare(result.Kind, installed.Version, result.LatestVersion);
        return order == VersionOrder.Unknown
            ? ByPublishing(installedPublished, result.LatestPublishedAtUtc) ?? VersionOrder.Unknown
            : order;
    }

    private static VersionOrder? ByPublishing(DateTimeOffset? installed, DateTimeOffset? latest) =>
        installed is null || latest is null ? null
        : latest > installed ? VersionOrder.Newer
        : latest < installed ? VersionOrder.Older
        : VersionOrder.Same;

    private static ToolUpdateVerdict ToVerdict(VersionOrder order) => order switch
    {
        VersionOrder.Newer => ToolUpdateVerdict.Update,
        VersionOrder.Unknown => ToolUpdateVerdict.Unknown,
        _ => ToolUpdateVerdict.UpToDate,
    };

    private static ToolReleaseCheckResult WithVerdict(ToolReleaseCheckResult result, ToolUpdateVerdict verdict) => result with
    {
        // Nothing to download is no update, whatever the numbers say.
        Verdict = string.IsNullOrWhiteSpace(result.DownloadUrl) && verdict != ToolUpdateVerdict.UpToDate ? ToolUpdateVerdict.Unknown : verdict,
        UpdateAvailable = verdict == ToolUpdateVerdict.Update && !string.IsNullOrWhiteSpace(result.DownloadUrl),
    };
}
