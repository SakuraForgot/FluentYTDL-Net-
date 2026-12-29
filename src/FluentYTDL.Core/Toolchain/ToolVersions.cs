using System.Globalization;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Toolchain;

namespace FluentYTDL.Core.Toolchain;

/// <summary>How the latest release stands to the installed one.</summary>
internal enum VersionOrder
{
    /// <summary>One of the two could not be read. Never taken for an update.</summary>
    Unknown,
    Older,
    Same,
    Newer,
}

/// <summary>Reads and compares the version numbers of the external tools, each of which has its own format.</summary>
internal static partial class ToolVersions
{
    public static string GetVersionFlag(ExternalToolKind kind) =>
        kind is ExternalToolKind.YtDlp or ExternalToolKind.Deno or ExternalToolKind.AtomicParsley
            ? "--version"
            : "-version";

    /// <summary>The version in the first line a tool prints about itself, with everything it says.</summary>
    public static string? ParseVersionLine(ExternalToolKind kind, string? firstLine)
    {
        if (string.IsNullOrWhiteSpace(firstLine))
        {
            return null;
        }

        string[] words = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return kind switch
        {
            ExternalToolKind.Deno when words.Length > 1 && words[0].Equals("deno", StringComparison.OrdinalIgnoreCase) => words[1],
            ExternalToolKind.Ffmpeg or ExternalToolKind.Ffprobe when words.Length > 2 => words[2],
            ExternalToolKind.AtomicParsley => TimedBuild.TryParse(firstLine)?.ToString() ?? firstLine,
            _ => firstLine,
        };
    }

    public static string? NormalizeRemoteVersion(ExternalToolKind kind, string? rawTag, string? releaseName, string? assetName) => kind switch
    {
        ExternalToolKind.Deno => rawTag?.Trim().TrimStart('v', 'V'),
        ExternalToolKind.Ffmpeg => FfmpegReleases.DescribeVersion(rawTag, releaseName, assetName),
        ExternalToolKind.AtomicParsley => TimedBuild.TryParse(rawTag)?.ToString() ?? rawTag?.Trim(),
        _ => rawTag?.Trim(),
    };

    public static VersionOrder Compare(ExternalToolKind kind, string? installed, string? latest)
    {
        if (string.IsNullOrWhiteSpace(installed) || string.IsNullOrWhiteSpace(latest))
        {
            return VersionOrder.Unknown;
        }

        return kind switch
        {
            ExternalToolKind.Ffmpeg => FfmpegBuildVersion.TryParse(installed) is { } have && FfmpegBuildVersion.TryParse(latest) is { } offered
                ? FfmpegBuildVersion.Compare(have, offered)
                : VersionOrder.Unknown,
            ExternalToolKind.YtDlp => CompareYtDlp(installed, latest),
            ExternalToolKind.AtomicParsley => TimedBuild.Compare(TimedBuild.TryParse(installed), TimedBuild.TryParse(latest)),
            _ => SemanticVersion.TryParse(installed) is { } have && SemanticVersion.TryParse(latest) is { } offered
                ? ToOrder(offered.CompareTo(have))
                : VersionOrder.Unknown,
        };
    }

    /// <summary>Stable is <c>2026.12.12</c>; nightly and master add the time of day: <c>2026.12.22.232701</c>.</summary>
    private static VersionOrder CompareYtDlp(string installed, string latest)
    {
        if (!YtDlpRegex().IsMatch(installed.Trim()) || !YtDlpRegex().IsMatch(latest.Trim()))
        {
            return VersionOrder.Unknown;
        }

        int[] have = Numbers(installed);
        int[] offered = Numbers(latest);
        for (int i = 0; i < Math.Max(have.Length, offered.Length); i++)
        {
            int order = offered.ElementAtOrDefault(i).CompareTo(have.ElementAtOrDefault(i));
            if (order != 0)
            {
                return ToOrder(order);
            }
        }

        return VersionOrder.Same;

        static int[] Numbers(string version) =>
            [.. version.Trim().Split('.').Select(part => int.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture))];
    }

    private static VersionOrder ToOrder(int latestToInstalled) =>
        latestToInstalled > 0 ? VersionOrder.Newer : latestToInstalled < 0 ? VersionOrder.Older : VersionOrder.Same;

    [GeneratedRegex(@"^\d{4}\.\d{1,2}\.\d{1,2}(?:\.\d{1,6})*$", RegexOptions.CultureInvariant)]
    private static partial Regex YtDlpRegex();

    /// <summary>
    /// AtomicParsley: day, time and commit. The release says <c>20240608.083822.1ed9031</c>, the program
    /// <c>20240608.083822.0 1ed9031faaea…</c>.
    /// </summary>
    private sealed partial record TimedBuild(string Time, string? Commit)
    {
        private const int ShortCommitLength = 7;

        public static TimedBuild? TryParse(string? text)
        {
            Match match = TimedBuildRegex().Match(text ?? string.Empty);
            return match.Success
                ? new(match.Groups["time"].Value, match.Groups["commit"] is { Success: true } commit ? commit.Value[..ShortCommitLength] : null)
                : null;
        }

        public static VersionOrder Compare(TimedBuild? installed, TimedBuild? latest)
        {
            if (installed is null || latest is null)
            {
                return VersionOrder.Unknown;
            }

            VersionOrder order = ToOrder(string.CompareOrdinal(latest.Time, installed.Time));
            bool otherCommit = installed.Commit is not null && latest.Commit is not null && installed.Commit != latest.Commit;
            return order == VersionOrder.Same && otherCommit ? VersionOrder.Unknown : order;
        }

        public override string ToString() => Commit is null ? Time : $"{Time}.{Commit}";

        [GeneratedRegex(@"\b(?<time>\d{8}\.\d{6})(?:\.0(?!\w))?(?:[. ](?<commit>[0-9a-f]{7,40})\b)?", RegexOptions.CultureInvariant)]
        private static partial Regex TimedBuildRegex();
    }
}
