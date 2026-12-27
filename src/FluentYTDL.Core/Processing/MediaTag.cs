namespace FluentYTDL.Core.Processing;

public enum MediaTag
{
    Title,
    Artist,
    AlbumArtist,
    Album,
    Year,
    Comment,
    Description,
    Genre,
    Composer,
    Copyright,
    TrackNumber,
    DiscNumber,
    Series,
    EpisodeId,
    SeasonNumber,
    EpisodeNumber,
    SourceUrl,
    VideoId,
    ChannelId,
    UploadDate,
    ReleaseDate,
    License,
    Categories,
    Keywords,
}

/// <summary>What each tag is called in each kind of file. Tags without a standard name get a FLUENTYTDL_ one.</summary>
internal static class MediaTagNames
{
    /// <summary>The AtomicParsley option, or null when the tag needs a FLUENTYTDL_ atom.</summary>
    public static string? AtomicParsleyOption(MediaTag tag) => tag switch
    {
        MediaTag.Title => "--title",
        MediaTag.Artist => "--artist",
        MediaTag.AlbumArtist => "--albumArtist",
        MediaTag.Album => "--album",
        MediaTag.Year => "--year",
        MediaTag.Comment => "--comment",
        MediaTag.Description => "--longdesc",
        MediaTag.Genre => "--genre",
        MediaTag.Composer => "--composer",
        MediaTag.Copyright => "--copyright",
        MediaTag.TrackNumber => "--tracknum",
        MediaTag.DiscNumber => "--disk",
        MediaTag.Series => "--TVShowName",
        MediaTag.EpisodeId => "--TVEpisode",
        MediaTag.SeasonNumber => "--TVSeasonNum",
        MediaTag.EpisodeNumber => "--TVEpisodeNum",
        _ => null,
    };

    public static string Matroska(MediaTag tag) => tag switch
    {
        MediaTag.Title => "TITLE",
        MediaTag.Artist => "ARTIST",
        MediaTag.AlbumArtist => "ALBUMARTIST",
        MediaTag.Album => "ALBUM",
        MediaTag.Year => "DATE",
        MediaTag.Comment => "COMMENT",
        MediaTag.Description => "DESCRIPTION",
        MediaTag.Genre => "GENRE",
        MediaTag.Composer => "COMPOSER",
        MediaTag.Copyright => "COPYRIGHT",
        MediaTag.TrackNumber => "PART_NUMBER",
        MediaTag.DiscNumber => "DISC_NUMBER",
        _ => Own(tag),
    };

    public static string Own(MediaTag tag) => tag switch
    {
        MediaTag.AlbumArtist => "FLUENTYTDL_ALBUM_ARTIST",
        MediaTag.TrackNumber => "FLUENTYTDL_TRACK_NUMBER",
        MediaTag.DiscNumber => "FLUENTYTDL_DISC_NUMBER",
        MediaTag.EpisodeId => "FLUENTYTDL_EPISODE_ID",
        MediaTag.SeasonNumber => "FLUENTYTDL_SEASON_NUMBER",
        MediaTag.EpisodeNumber => "FLUENTYTDL_EPISODE_NUMBER",
        MediaTag.SourceUrl => "FLUENTYTDL_SOURCE_URL",
        MediaTag.VideoId => "FLUENTYTDL_VIDEO_ID",
        MediaTag.ChannelId => "FLUENTYTDL_CHANNEL_ID",
        MediaTag.UploadDate => "FLUENTYTDL_UPLOAD_DATE",
        MediaTag.ReleaseDate => "FLUENTYTDL_RELEASE_DATE",
        _ => "FLUENTYTDL_" + tag.ToString().ToUpperInvariant(),
    };

    /// <summary>The names ffprobe may show the tag under.</summary>
    public static IReadOnlyList<string> Probe(MediaTag tag) =>
    [
        Matroska(tag),
        Own(tag),
        .. tag switch
        {
            MediaTag.AlbumArtist => (string[])["album_artist"],
            MediaTag.Year => ["year", "TYER", "TDRC"],
            MediaTag.Description => ["synopsis", "comment"],
            MediaTag.TrackNumber => ["track"],
            MediaTag.DiscNumber => ["disc"],
            MediaTag.Series => ["show"],
            MediaTag.EpisodeId => ["episode_id"],
            MediaTag.SeasonNumber => ["season_number"],
            MediaTag.EpisodeNumber => ["episode_sort"],
            _ => [],
        },
    ];
}
