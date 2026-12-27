using FluentYTDL.Contracts.Media;

namespace FluentYTDL.Core.Extraction;

/// <summary>
/// Takes out the streams that yt-dlp only lists because it was asked for formats without a verification token.
/// They cannot be downloaded, so nobody may pick them; what stays is how good they would have been.
/// </summary>
public static class MissingPotStreams
{
    /// <returns>Null when nothing that can be downloaded is left.</returns>
    public static CanonicalMedia? SetAside(CanonicalMedia media)
    {
        List<VideoStreamFact> video = [.. media.VideoStreams.Where(v => !v.IsMissingPot)];
        List<AudioStreamFact> audio = [.. media.AudioStreams.Where(a => !a.IsMissingPot)];
        if (video.Count == media.VideoStreams.Count && audio.Count == media.AudioStreams.Count)
        {
            return media;
        }

        if (video.Count == 0 && audio.Count == 0)
        {
            return null;
        }

        return media with
        {
            VideoStreams = video,
            AudioStreams = audio,
            // A tier taken from a stream that is gone now would hide that something is missing.
            MaxNominalVideoTier = Math.Min(media.MaxNominalVideoTier, video.Select(v => v.NominalTier).DefaultIfEmpty(0).Max()),
            MissingPotVideoTier = media.VideoStreams.Where(v => v.IsMissingPot && !v.IsDamagedOrBroken).Max(v => (int?)v.NominalTier),
        };
    }
}
