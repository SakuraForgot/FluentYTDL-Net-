namespace FluentYTDL.Contracts.Ipc;

// What the loading page shows while yt-dlp is still reading a video.

public sealed record VideoPreviewRequest(string Url);

/// <summary>Every field is null when the site gives no quick answer, for example for a private video.</summary>
public sealed record VideoPreviewResponse(
    string? Title,
    string? ChannelName,
    string? ThumbnailUrl);
