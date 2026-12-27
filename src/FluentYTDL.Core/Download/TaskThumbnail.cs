using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Routing;

namespace FluentYTDL.Core.Download;

/// <summary>Picks the picture shown for a task.</summary>
internal static class TaskThumbnail
{
    public static string? Resolve(CanonicalMedia? media, ParsedUrlTarget target)
    {
        if (!string.IsNullOrWhiteSpace(media?.Summary.PreviewThumbnailUrl))
        {
            return media.Summary.PreviewThumbnailUrl;
        }

        string? bestCandidate = media?.Thumbnails
            .Where(static t => !string.IsNullOrWhiteSpace(t.Url))
            .OrderByDescending(static t => (long)(t.Width ?? 0) * (t.Height ?? 0))
            .ThenByDescending(static t => t.Preference ?? int.MinValue)
            .Select(static t => t.Url)
            .FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(bestCandidate))
        {
            return bestCandidate;
        }

        if (target.Platform == PlatformKind.Youtube && !string.IsNullOrWhiteSpace(target.VideoId))
        {
            return $"https://i.ytimg.com/vi/{target.VideoId}/mqdefault.jpg";
        }

        return null;
    }
}
