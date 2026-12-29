using System.Globalization;
using System.Text.RegularExpressions;

namespace FluentYTDL.Core.Toolchain;

/// <summary>
/// The version of an FFmpeg build from the main branch, such as <c>N-131086-gad382e70c0-20261229</c>:
/// number of commits, commit, day it was built. Only the day is known when a release does not say more.
/// Release branches (<c>n8.0-16-g…</c>) count from another start and are not read, like builds by others.
/// </summary>
internal sealed partial record FfmpegBuildVersion(int? CommitCount, string? Commit, DateOnly? BuildDate)
{
    /// <summary>A build that started before midnight carries the day before its release.</summary>
    private const int SameBuildDayTolerance = 1;

    public static FfmpegBuildVersion? TryParse(string? text)
    {
        Match match = BuildRegex().Match(text?.Trim() ?? string.Empty);
        if (!match.Success)
        {
            return null;
        }

        DateOnly? date = null;
        if (match.Groups["date"] is { Success: true } dateGroup)
        {
            if (!DateOnly.TryParseExact(dateGroup.Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly parsed))
            {
                return null;
            }

            date = parsed;
        }

        return match.Groups["count"].Success
            ? new(int.Parse(match.Groups["count"].Value, CultureInfo.InvariantCulture), match.Groups["commit"].Value, date)
            : new(null, null, date);
    }

    public static VersionOrder Compare(FfmpegBuildVersion installed, FfmpegBuildVersion latest)
    {
        if (installed.CommitCount is { } have && latest.CommitCount is { } offered && have != offered)
        {
            return offered > have ? VersionOrder.Newer : VersionOrder.Older;
        }

        if (installed.DaysUntil(latest) is not { } days)
        {
            return installed.CommitCount is not null && installed.CommitCount == latest.CommitCount ? VersionOrder.Same : VersionOrder.Unknown;
        }

        int tolerance = installed.CommitCount is not null && latest.CommitCount is not null ? SameBuildDayTolerance : 0;
        return days > tolerance ? VersionOrder.Newer : days < -tolerance ? VersionOrder.Older : VersionOrder.Same;
    }

    /// <summary>Days from this build to <paramref name="later"/>; null when one of the days is not known.</summary>
    public int? DaysUntil(FfmpegBuildVersion later) => later.BuildDate?.DayNumber - BuildDate?.DayNumber;

    [GeneratedRegex(@"^(?:N-(?<count>\d{1,9})-g(?<commit>[0-9a-f]{7,40})(?:-(?<date>20\d{6}))?|(?<date>20\d{6}))$", RegexOptions.CultureInvariant)]
    private static partial Regex BuildRegex();
}
