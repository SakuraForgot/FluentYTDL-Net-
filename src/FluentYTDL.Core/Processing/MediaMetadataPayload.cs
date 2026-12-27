namespace FluentYTDL.Core.Processing;

/// <summary>What is known about a video when its file is tagged or its cover is named.</summary>
public sealed record MediaMetadataPayload(
    string? Title,
    string? Artist,
    string? Album,
    string? AlbumArtist,
    string? Description,
    string? SourceUrl,
    string? VideoId,
    DateTimeOffset? UploadDateUtc = null);

internal static class MediaMetadataPayloadExtensions
{
    public static string? CommentForTag(this MediaMetadataPayload meta) =>
        string.IsNullOrWhiteSpace(meta.SourceUrl) ? null : $"Downloaded via FluentYTDL ({meta.SourceUrl})";
}
