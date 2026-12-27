namespace FluentYTDL.Contracts.Media;

/// <summary>What the site says about a video beyond its title and channel, cleaned up for writing into the file.</summary>
/// <param name="SongTitle">Only set when the video is a song release, not a video with music in it.</param>
/// <param name="Creators">The real artists of a song release, or credited creators. Empty when only the channel is known.</param>
/// <param name="UploadDate"><c>yyyy-MM-dd</c>, like <paramref name="ReleaseDate"/>.</param>
public sealed record MediaTagFacts(
    string? SongTitle,
    IReadOnlyList<string> Creators,
    IReadOnlyList<string> AlbumArtists,
    string? Album,
    string? Description,
    string? Year,
    string? UploadDate,
    string? ReleaseDate,
    IReadOnlyList<string> Genres,
    IReadOnlyList<string> Composers,
    string? Copyright,
    string? License,
    int? TrackNumber,
    int? DiscNumber,
    string? Series,
    int? SeasonNumber,
    int? EpisodeNumber,
    string? EpisodeId,
    IReadOnlyList<string> Categories,
    IReadOnlyList<string> Keywords);
