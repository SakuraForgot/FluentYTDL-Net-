using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Settings;

namespace FluentYTDL.Core.Processing;

/// <summary>What is known about a video when its file is tagged or its cover is named.</summary>
/// <param name="UploadDate"><c>yyyyMMdd</c>, as in file names.</param>
/// <param name="Tags">The tags to write. Empty when the user turned metadata off.</param>
public sealed record MediaMetadataPayload(
    string? Title,
    string? ChannelName,
    string? VideoId,
    string? UploadDate,
    IReadOnlyDictionary<MediaTag, string> Tags)
{
    /// <param name="audioOnly">A song saved as audio is titled by its song name, a video by its own title.</param>
    /// <param name="omitted">What the user does not want in files although metadata is on.</param>
    public static MediaMetadataPayload From(
        CanonicalMedia? media,
        string? fallbackUrl,
        string? fallbackId,
        bool audioOnly,
        bool writeTags,
        IReadOnlyList<OptionalMetadataKind>? omitted = null)
    {
        MediaSummary? summary = media?.Summary;
        MediaTagFacts? facts = media?.Tags;
        string? videoId = summary?.MediaId ?? fallbackId;
        Dictionary<MediaTag, string> tags = writeTags
            ? BuildTags(summary, facts, SourceUrlTag.Clean(summary?.CanonicalUrl ?? fallbackUrl), videoId, audioOnly)
            : [];
        foreach (MediaTag tag in (omitted ?? []).SelectMany(TagsOf))
        {
            tags.Remove(tag);
        }

        return new MediaMetadataPayload(
            summary?.Title,
            summary?.ChannelName,
            videoId,
            facts?.UploadDate?.Replace("-", string.Empty, StringComparison.Ordinal),
            tags);
    }

    private static MediaTag[] TagsOf(OptionalMetadataKind kind) => kind switch
    {
        OptionalMetadataKind.Description => [MediaTag.Description],
        OptionalMetadataKind.Keywords => [MediaTag.Keywords, MediaTag.Categories, MediaTag.Genre],
        OptionalMetadataKind.SourceLink => [MediaTag.SourceUrl, MediaTag.Comment],
        _ => [],
    };

    private static Dictionary<MediaTag, string> BuildTags(MediaSummary? summary, MediaTagFacts? facts, string? sourceUrl, string? videoId, bool audioOnly)
    {
        Dictionary<MediaTag, string> tags = [];
        void Put(MediaTag tag, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                tags[tag] = value.Trim();
            }
        }

        string? artist = Join(facts?.Creators) ?? summary?.ChannelName;
        Put(MediaTag.Title, (audioOnly ? facts?.SongTitle : null) ?? summary?.Title);
        Put(MediaTag.Artist, artist);
        Put(MediaTag.AlbumArtist, Join(facts?.AlbumArtists) ?? artist);
        Put(MediaTag.Album, facts?.Album);
        Put(MediaTag.Year, facts?.Year);
        Put(MediaTag.Comment, sourceUrl is null ? null : $"Downloaded via FluentYTDL ({sourceUrl})");
        Put(MediaTag.Description, facts?.Description);
        Put(MediaTag.Genre, Join(facts?.Genres));
        Put(MediaTag.Composer, Join(facts?.Composers));
        Put(MediaTag.Copyright, facts?.Copyright);
        Put(MediaTag.TrackNumber, facts?.TrackNumber?.ToString());
        Put(MediaTag.DiscNumber, facts?.DiscNumber?.ToString());
        Put(MediaTag.Series, facts?.Series);
        Put(MediaTag.EpisodeId, facts?.EpisodeId);
        Put(MediaTag.SeasonNumber, facts?.SeasonNumber?.ToString());
        Put(MediaTag.EpisodeNumber, facts?.EpisodeNumber?.ToString());
        Put(MediaTag.SourceUrl, sourceUrl);
        Put(MediaTag.VideoId, videoId);
        Put(MediaTag.ChannelId, summary?.ChannelId);
        Put(MediaTag.UploadDate, facts?.UploadDate);
        Put(MediaTag.ReleaseDate, facts?.ReleaseDate);
        Put(MediaTag.License, facts?.License);
        Put(MediaTag.Categories, Join(facts?.Categories));
        Put(MediaTag.Keywords, Join(facts?.Keywords));
        return tags;
    }

    private static string? Join(IReadOnlyList<string>? values) => values is { Count: > 0 } ? string.Join("; ", values) : null;
}
