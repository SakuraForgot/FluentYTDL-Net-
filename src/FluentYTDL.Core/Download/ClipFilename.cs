using System.Globalization;
using FluentYTDL.Contracts.Planning;

namespace FluentYTDL.Core.Download;

/// <summary>
/// Adds the clip range to a yt-dlp file name template, so clips of one video can be told apart.
/// </summary>
public static class ClipFilename
{
    private const string ExtensionField = ".%(ext)s";

    public static string Apply(string template, ClipPlan clip)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(clip);
        if (!clip.Enabled || clip.StartSeconds is not double start)
        {
            return template;
        }

        string suffix = $" [clip {Format(start)}-{(clip.EndSeconds is double end ? Format(end) : "end")}]";
        int extension = template.LastIndexOf(ExtensionField, StringComparison.OrdinalIgnoreCase);
        return extension < 0 ? template + suffix : template.Insert(extension, suffix);
    }

    private static string Format(double seconds)
    {
        long total = (long)Math.Round(seconds, MidpointRounding.AwayFromZero);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{total / 3600:00}-{total / 60 % 60:00}-{total % 60:00}");
    }
}
