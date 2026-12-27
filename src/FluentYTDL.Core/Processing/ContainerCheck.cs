using System.Globalization;

namespace FluentYTDL.Core.Processing;

/// <summary>Tells whether writing tags left the audio, video, subtitles and chapters of a file unchanged.</summary>
internal static class ContainerCheck
{
    private const double MaxTimeShiftSeconds = 0.05;

    /// <returns>What was lost or changed, or null when the file is fine.</returns>
    public static string? FindDamage(ContainerSnapshot before, ContainerSnapshot after)
    {
        if (after.Streams.Count == 0 || before.Streams.Count != after.Streams.Count)
        {
            return "stream_count";
        }

        for (int i = 0; i < before.Streams.Count; i++)
        {
            IReadOnlyDictionary<string, string> left = before.Streams[i];
            IReadOnlyDictionary<string, string> right = after.Streams[i];
            foreach (string field in left.Keys.Union(right.Keys))
            {
                string? was = left.GetValueOrDefault(field);
                string? now = right.GetValueOrDefault(field);
                bool same = field is "duration" or "start_time"
                    ? was is null || now is null || IsSameTime(Seconds(was), Seconds(now))
                    : was == now;
                if (!same)
                {
                    return field;
                }
            }
        }

        if (!IsSameTime(before.DurationSeconds, after.DurationSeconds))
        {
            return "duration";
        }

        return before.Chapters.SequenceEqual(after.Chapters) ? null : "chapters";
    }

    private static bool IsSameTime(double? was, double? now) =>
        was is null || (now is not null && Math.Abs(was.Value - now.Value) <= MaxTimeShiftSeconds);

    private static double? Seconds(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ? seconds : null;
}
