using System.Globalization;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Toolchain;

namespace FluentYTDL.Core.Toolchain;

/// <summary>Reads and compares the version numbers of the external tools, each of which has its own format.</summary>
internal static partial class ToolVersions
{
    public static string GetVersionFlag(ExternalToolKind kind) =>
        kind is ExternalToolKind.YtDlp or ExternalToolKind.Deno or ExternalToolKind.AtomicParsley
            ? "--version"
            : "-version";

    public static string? ParseVersionLine(ExternalToolKind kind, string? firstLine)
    {
        if (string.IsNullOrWhiteSpace(firstLine))
        {
            return null;
        }

        if (kind == ExternalToolKind.Deno && firstLine.StartsWith("deno ", StringComparison.OrdinalIgnoreCase))
        {
            return firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault();
        }

        if (kind is ExternalToolKind.Ffmpeg or ExternalToolKind.Ffprobe)
        {
            string[] parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 3 ? parts[2] : firstLine;
        }

        if (kind == ExternalToolKind.AtomicParsley)
        {
            Match match = AtomicParsleyVersionRegex().Match(firstLine);
            return match.Success ? match.Groups[1].Value : firstLine;
        }

        return firstLine;
    }

    public static string? NormalizeRemoteVersion(ExternalToolKind kind, string? rawTag, string? releaseName) => kind switch
    {
        ExternalToolKind.Deno => rawTag?.Trim().TrimStart('v', 'V'),
        ExternalToolKind.Ffmpeg => !string.IsNullOrWhiteSpace(releaseName) && IsoDateRegex().Match(releaseName) is { Success: true } m
            ? $"{m.Groups[1].Value}{m.Groups[2].Value}{m.Groups[3].Value}"
            : rawTag?.Trim(),
        ExternalToolKind.AtomicParsley => !string.IsNullOrWhiteSpace(rawTag) && AtomicParsleyVersionRegex().Match(rawTag) is { Success: true } ap
            ? ap.Groups[1].Value
            : rawTag?.Trim().TrimStart('v', 'V'),
        _ => rawTag?.Trim(),
    };

    public static bool IsToolUpdateAvailable(ExternalToolKind kind, string? current, string? latest)
    {
        if (string.IsNullOrWhiteSpace(latest))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(current))
        {
            return true;
        }

        if (kind == ExternalToolKind.Ffmpeg)
        {
            Match curDate = FfmpegBuildDateRegex().Match(current);
            Match latDate = FfmpegRemoteDateRegex().Match(latest);
            if (curDate.Success
                && latDate.Success
                && !current.Contains("gyan.dev", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(curDate.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int curInt)
                && int.TryParse(latDate.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int latInt))
            {
                return latInt > curInt;
            }

            return false;
        }
        else if (kind is ExternalToolKind.Deno or ExternalToolKind.AtomicParsley or ExternalToolKind.PotProvider)
        {
            if (TryParseNumericTuple(current, out long[] curTuple)
                && TryParseNumericTuple(latest, out long[] latTuple))
            {
                return CompareVersionTuples(latTuple, curTuple) > 0;
            }
        }

        return !string.Equals(current.Trim().TrimStart('v', 'V'), latest.Trim().TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase);
    }

    public static bool TryParseYtDlpFfmpegBuildDate(string? version, out DateOnly buildDate)
    {
        buildDate = default;
        if (string.IsNullOrWhiteSpace(version)
            || version.Contains("gyan.dev", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Match match = FfmpegBuildDateRegex().Match(version);
        return match.Success
            && DateOnly.TryParseExact(match.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out buildDate)
            && buildDate.Year is >= 2020 and <= 2099;
    }

    private static bool TryParseNumericTuple(string raw, out long[] tuple)
    {
        string cleaned = raw.Trim().TrimStart('v', 'V', 'n', 'N');
        Match m = LeadingVersionTupleRegex().Match(cleaned);
        if (!m.Success)
        {
            tuple = [];
            return false;
        }

        string[] parts = m.Groups[1].Value.Split('.', StringSplitOptions.RemoveEmptyEntries);
        tuple = new long[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out tuple[i]))
            {
                tuple = [];
                return false;
            }
        }

        return tuple.Length > 0;
    }

    private static int CompareVersionTuples(long[] left, long[] right)
    {
        int maxLen = Math.Max(left.Length, right.Length);
        for (int i = 0; i < maxLen; i++)
        {
            long l = i < left.Length ? left[i] : 0;
            long r = i < right.Length ? right[i] : 0;
            int cmp = l.CompareTo(r);
            if (cmp != 0)
            {
                return cmp;
            }
        }

        return 0;
    }

    [GeneratedRegex(@"\b(\d{8}\.\d{6})\b", RegexOptions.CultureInvariant)]
    private static partial Regex AtomicParsleyVersionRegex();

    [GeneratedRegex(@"(\d{4})-(\d{2})-(\d{2})", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDateRegex();

    [GeneratedRegex(@"(?:^|-)(\d{8})\b", RegexOptions.CultureInvariant)]
    private static partial Regex FfmpegBuildDateRegex();

    [GeneratedRegex(@"\b(\d{8})\b", RegexOptions.CultureInvariant)]
    private static partial Regex FfmpegRemoteDateRegex();

    [GeneratedRegex(@"^(\d+(?:\.\d+)*)", RegexOptions.CultureInvariant)]
    private static partial Regex LeadingVersionTupleRegex();
}
