using System.Globalization;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Media;

namespace FluentYTDL.Core.Media;

/// <summary>Reads the facts worth writing into a file from yt-dlp's JSON. Invalid values are left out, never guessed.</summary>
public static class MediaTagReader
{
    public const int MaxDescriptionBytes = 16 * 1024;
    private const int MaxListItems = 100;

    public static MediaTagFacts Read(JsonElement root)
    {
        bool isSong = IsSongRelease(root);
        string? uploadDate = Date(root, "upload_date");
        string? releaseDate = Date(root, "release_date");
        string? releaseYear = Number(root, "release_year", 9999)?.ToString("0000", CultureInfo.InvariantCulture);

        return new MediaTagFacts(
            SongTitle: isSong ? Text(root, "track") : null,
            Creators: isSong
                ? FirstNames(root, "artists", "artist", "creators", "creator")
                : FirstNames(root, "creators", "creator"),
            AlbumArtists: FirstNames(root, "album_artists", "album_artist"),
            Album: Text(root, "album"),
            Description: Limit(Text(root, "description")),
            Year: (isSong ? releaseYear : null) ?? releaseDate?[..4] ?? uploadDate?[..4],
            UploadDate: uploadDate,
            ReleaseDate: releaseDate,
            Genres: FirstNames(root, "genres", "genre"),
            Composers: FirstNames(root, "composers", "composer"),
            Copyright: Text(root, "copyright"),
            License: Text(root, "license"),
            TrackNumber: Number(root, "track_number"),
            DiscNumber: Number(root, "disc_number"),
            Series: Text(root, "series"),
            SeasonNumber: Number(root, "season_number"),
            EpisodeNumber: Number(root, "episode_number"),
            EpisodeId: Text(root, "episode_id"),
            Categories: FirstNames(root, "categories"),
            Keywords: FirstNames(root, "tags"));
    }

    /// <summary>
    /// YouTube also names the song that plays in an ordinary video, whose singer did not make that video.
    /// Only explicit signs of a release count; a title or category never does.
    /// </summary>
    private static bool IsSongRelease(JsonElement root)
    {
        if (Text(root, "media_type") == "music")
        {
            return true;
        }

        return Text(root, "track") is not null
            && (IsYouTubeMusic(Text(root, "webpage_url"))
                || IsYouTubeMusic(Text(root, "original_url"))
                // Channels YouTube generates for an artist's releases.
                || Text(root, "channel")?.EndsWith(" - Topic", StringComparison.Ordinal) == true);
    }

    private static bool IsYouTubeMusic(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Host.Equals("music.youtube.com", StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonElement root, string key) =>
        root.TryGetProperty(key, out JsonElement value) ? Clean(value) : null;

    private static string? Clean(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string text = value.GetString()!
            .Replace("\0", string.Empty, StringComparison.Ordinal)
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();
        return text is "" or "NA" or "N/A" ? null : text;
    }

    private static IReadOnlyList<string> FirstNames(JsonElement root, params ReadOnlySpan<string> keys)
    {
        foreach (string key in keys)
        {
            if (!root.TryGetProperty(key, out JsonElement value))
            {
                continue;
            }

            IEnumerable<JsonElement> items = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [value];
            string[] names = items.Select(Clean).OfType<string>().Distinct(StringComparer.Ordinal).Take(MaxListItems).ToArray();
            if (names.Length > 0)
            {
                return names;
            }
        }

        return [];
    }

    private static string? Date(JsonElement root, string key) =>
        DateOnly.TryParseExact(Text(root, key), ["yyyyMMdd", "yyyy-MM-dd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly date)
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : null;

    private static int? Number(JsonElement root, string key, int max = 65535) =>
        root.TryGetProperty(key, out JsonElement value)
        && int.TryParse(value.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out int number)
        && number >= 1 && number <= max
            ? number
            : null;

    private static string? Limit(string? text)
    {
        if (text is null || Encoding.UTF8.GetByteCount(text) <= MaxDescriptionBytes)
        {
            return text;
        }

        int bytes = 0;
        int length = 0;
        foreach (Rune rune in text.EnumerateRunes())
        {
            bytes += rune.Utf8SequenceLength;
            if (bytes > MaxDescriptionBytes)
            {
                break;
            }

            length += rune.Utf16SequenceLength;
        }

        return text[..length].TrimEnd();
    }
}
