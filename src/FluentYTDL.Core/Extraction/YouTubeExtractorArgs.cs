using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Sabr;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Extraction;

/// <summary>
/// The options for yt-dlp's YouTube extractor. They go into one argument: yt-dlp keeps only the last
/// <c>--extractor-args youtube:</c> it is given, so a second one would silently undo the first.
/// </summary>
public static class YouTubeExtractorArgs
{
    /// <param name="listUnavailableFormats">
    /// Also list formats that lack a verification token. They cannot be downloaded, so only for reading a video.
    /// </param>
    public static void Apply(
        ICollection<string> args,
        ToolchainManager toolchain,
        string potBaseUrl,
        bool potUsable,
        bool accountSabrOnly,
        YouTubeSabrPolicy? sabrPolicy,
        bool listUnavailableFormats = false)
    {
        List<string> options = [];
        if (potUsable)
        {
            args.Add("--plugin-dirs");
            args.Add(AppPaths.StripExtendedLengthPrefix(toolchain.GetPotPluginDir()));
            args.Add("--extractor-args");
            args.Add($"youtubepot-bgutilhttp:base_url={potBaseUrl}");
        }
        else
        {
            options.Add("fetch_pot=never");
        }

        if (YouTubeSabrModule.ClientFallbackOption(accountSabrOnly, sabrPolicy) is { } clients)
        {
            options.Add(clients);
        }

        if (listUnavailableFormats)
        {
            options.Add("formats=missing_pot");
        }

        if (options.Count > 0)
        {
            args.Add("--extractor-args");
            args.Add($"youtube:{string.Join(';', options)}");
        }
    }
}
