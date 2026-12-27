using FluentYTDL.Contracts.Media;

namespace FluentYTDL.Core.Processing;

/// <summary>Tells whether writing tags left the audio and video of a file unchanged.</summary>
internal static class ContainerCheck
{
    public static bool IsPreserved(MediaInspectionReport before, MediaInspectionReport after, bool allowExtraPictureStream)
    {
        if (Math.Abs(before.DurationSeconds - after.DurationSeconds) > 0.05 && before.DurationSeconds > 0)
        {
            return false;
        }

        IReadOnlyList<MediaStreamInspectionRecord> bNonPic = before.Streams.Where(s => !s.AttachedPic).ToArray();
        IReadOnlyList<MediaStreamInspectionRecord> aNonPic = after.Streams.Where(s => !s.AttachedPic).ToArray();
        if (bNonPic.Count != aNonPic.Count)
        {
            if (!allowExtraPictureStream)
            {
                return false;
            }
        }

        for (int i = 0; i < Math.Min(bNonPic.Count, aNonPic.Count); i++)
        {
            if (!string.Equals(bNonPic[i].CodecName, aNonPic[i].CodecName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(bNonPic[i].ColorPrimaries, aNonPic[i].ColorPrimaries, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(bNonPic[i].ColorTransfer, aNonPic[i].ColorTransfer, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }
}
