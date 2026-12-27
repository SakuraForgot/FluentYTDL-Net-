using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Sabr;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Extraction;

/// <summary>Builds the yt-dlp arguments that read a video or list the entries of a playlist. Downloads nothing.</summary>
public static class DiscoveryCommandBuilder
{
    public static IReadOnlyList<string> BuildArguments(
        ParsedUrlTarget target,
        AppSettings settings,
        AppPaths paths,
        ToolchainManager toolchain,
        string potBaseUrl,
        bool potReady,
        bool accountSabrOnly,
        string? cookieRunfilePath,
        bool isPlaylistFlat,
        bool skipPlaylistAuthCheck,
        int? playlistMaxItems = null,
        string? potServerVersion = null,
        YouTubeSabrPolicy? sabrPolicy = null)
    {
        List<string> args =
        [
            "--ignore-config",
            "--no-plugin-dirs",
            "--cache-dir",
            paths.YtDlpCacheDir,
            "--no-playlist",
        ];

        if (isPlaylistFlat)
        {
            args.Remove("--no-playlist");
            args.Add("--flat-playlist");
            args.Add("--yes-playlist");
            args.Add("--lazy-playlist");
            if (playlistMaxItems is > 0)
            {
                args.Add("--playlist-end");
                args.Add(playlistMaxItems.Value.ToString());
            }
            args.Add("-j");
        }
        else
        {
            args.Add("-J");
        }

        string ffmpegDir = Path.GetDirectoryName(toolchain.GetFfmpegPath()) ?? toolchain.GetFfmpegPath();
        if (Directory.Exists(ffmpegDir))
        {
            args.Add("--ffmpeg-location");
            args.Add(AppPaths.StripExtendedLengthPrefix(ffmpegDir));
        }

        ApplyProxyArgs(args, settings);

        if (!string.IsNullOrWhiteSpace(cookieRunfilePath))
        {
            args.Add("--cookies");
            args.Add(cookieRunfilePath);
        }

        // Strict platform boundary: never inject YouTube POT / Deno JS runtime / SABR args onto X (Twitter).
        if (target.Platform == PlatformKind.Youtube)
        {
            string denoExe = toolchain.GetDenoPath();
            if (File.Exists(denoExe))
            {
                args.Add("--js-runtimes");
                args.Add($"deno:{AppPaths.StripExtendedLengthPrefix(denoExe)}");
            }

            if (settings.PotEnabled && potReady && toolchain.IsPotUsable(potServerVersion))
            {
                args.Add("--plugin-dirs");
                args.Add(AppPaths.StripExtendedLengthPrefix(toolchain.GetPotPluginDir()));
                args.Add("--extractor-args");
                args.Add($"youtubepot-bgutilhttp:base_url={potBaseUrl}");
            }
            else
            {
                args.Add("--extractor-args");
                args.Add("youtube:fetch_pot=never");
            }

            YouTubeSabrModule.ApplyClientFallbackArgs(args, accountSabrOnly, sabrPolicy);

            if (skipPlaylistAuthCheck)
            {
                args.Add("--extractor-args");
                args.Add("youtubetab:skip=authcheck");
            }
        }

        (IReadOnlyList<string> extraArgs, _) = CustomArgsSanitizer.ValidateTokens(
            settings.CustomDiscoveryArgs,
            settings.AllowUnsafeCustomArgs);
        args.AddRange(extraArgs);
        args.Add(target.NormalizedUrl);
        return args;
    }

    public static void ApplyProxyArgs(List<string> args, AppSettings settings)
    {
        switch (settings.ProxyMode)
        {
            case ProxyModeKind.Off:
                args.Add("--proxy");
                args.Add(string.Empty);
                break;
            case ProxyModeKind.Http when !string.IsNullOrWhiteSpace(settings.ProxyAddress):
                args.Add("--proxy");
                args.Add(NormalizeCliProxy(settings.ProxyAddress, "http"));
                break;
            case ProxyModeKind.Socks5 when !string.IsNullOrWhiteSpace(settings.ProxyAddress):
                args.Add("--proxy");
                args.Add(NormalizeCliProxy(settings.ProxyAddress, "socks5h"));
                break;
        }
    }

    private static string NormalizeCliProxy(string raw, string defaultScheme)
    {
        string trimmed = raw.Trim();
        return trimmed.Contains("://", StringComparison.Ordinal)
            ? trimmed
            : $"{defaultScheme}://{trimmed}";
    }
}
