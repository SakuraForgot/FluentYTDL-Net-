using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FluentYTDL.Core.Toolchain;

/// <summary>
/// Reads the releases of yt-dlp/FFmpeg-Builds. The one tagged <c>latest</c> is deleted and made again with every build
/// and does not say which commit it is, so the numbered build next to it is used.
/// </summary>
internal static partial class FfmpegReleases
{
    /// <summary>Two or more builds a day are possible; the newest is always among the first few.</summary>
    public const string ListQuery = "?per_page=10";
    private const string NumberedTagPrefix = "autobuild-";

    /// <summary>The newest numbered build of the list, or the first release when there is none.</summary>
    public static JsonElement PickNewest(JsonElement releases)
    {
        if (releases.ValueKind != JsonValueKind.Array || releases.GetArrayLength() == 0)
        {
            throw new JsonException("Expected a list of FFmpeg releases.");
        }

        JsonElement[] numbered = [.. releases.EnumerateArray().Where(r =>
            ReleaseAssets.ReadString(r, "tag_name")?.StartsWith(NumberedTagPrefix, StringComparison.Ordinal) == true)];
        // The tag is the time of the build, so its text sorts by time.
        return numbered.Length > 0 ? numbered.MaxBy(r => ReleaseAssets.ReadString(r, "tag_name"), StringComparer.Ordinal) : releases[0];
    }

    /// <summary>The version as the program itself will report it, as far as the release tells.</summary>
    public static string? DescribeVersion(string? tag, string? releaseName, string? assetName)
    {
        Match day = DayRegex().Match($"{tag} {releaseName}");
        string? date = day.Success ? string.Concat(day.Groups[1].Value, day.Groups[2].Value, day.Groups[3].Value) : null;
        Match build = BuildInFileNameRegex().Match(assetName ?? string.Empty);
        return build.Success
            ? date is null ? build.Value : string.Create(CultureInfo.InvariantCulture, $"{build.Value}-{date}")
            : date;
    }

    [GeneratedRegex(@"\b(20\d{2})-(\d{2})-(\d{2})", RegexOptions.CultureInvariant)]
    private static partial Regex DayRegex();

    [GeneratedRegex(@"N-\d+-g[0-9a-f]+(?=-win64)", RegexOptions.CultureInvariant)]
    private static partial Regex BuildInFileNameRegex();
}
