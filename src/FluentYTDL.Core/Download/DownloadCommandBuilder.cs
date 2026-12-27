using System.Globalization;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Extraction;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;
using FluentYTDL.Core.Sabr;

namespace FluentYTDL.Core.Download;

public sealed record DownloadProgressUpdate(
    string Stage,
    double Ratio,
    double? SpeedBytesPerSec,
    int? EtaSeconds,
    long? DownloadedBytes,
    long? TotalBytes,
    string? VCodec = null,
    string? ACodec = null,
    string? FormatId = null,
    string? FileName = null,
    TaskPostProcessKind? PostProcessKind = null,
    string? PostProcessStatus = null,
    bool TotalBytesIsEstimate = false);

/// <summary>
/// Pure compiler translating an <see cref="ExecutionPlan"/> + <see cref="AppSettings"/> + <see cref="StagingTransaction"/>
/// into an exact, zero-leak <c>yt-dlp</c> argument list, plus progress-template parser.
/// Never passes nonexistent flags (<c>--keep-subs</c>, <c>-S lang:</c>) and strips YouTube-only options on X.
/// </summary>
public static partial class DownloadCommandBuilder
{
    public const string ProgressTemplatePrefix = "[FluentYTDL]";
    public const string ProgressTemplateFormat =
        "download:[FluentYTDL]%(progress.status)s;%(progress.downloaded_bytes)s;%(progress.total_bytes)s;%(progress.total_bytes_estimate)s;%(progress.speed)s;%(progress.eta)s;%(info.vcodec)s;%(info.acodec)s;%(info.format_id)s;%(progress.filename)s";
    public const string PostProcessTemplatePrefix = "[FluentYTDL-PP]";
    public const string PostProcessTemplateFormat =
        "postprocess:[FluentYTDL-PP]%(progress.status)s;%(progress.postprocessor)s";

    public static IReadOnlyList<string> BuildDownloadArguments(
        ParsedUrlTarget target,
        ExecutionPlan plan,
        AppSettings settings,
        AppPaths paths,
        ToolchainManager toolchain,
        StagingTransaction staging,
        string potBaseUrl,
        bool potReady,
        bool accountSabrOnly,
        string? cookieRunfilePath,
        string? potServerVersion = null,
        YouTubeSabrPolicy? sabrPolicy = null,
        string? filenameTemplateOverride = null)
    {
        YtDlpCliSpec spec = plan.CliSpec;
        string effectiveTemplate = !string.IsNullOrWhiteSpace(filenameTemplateOverride)
            ? filenameTemplateOverride
            : !string.IsNullOrWhiteSpace(settings.DefaultPreset.FilenameTemplate)
                ? settings.DefaultPreset.FilenameTemplate
                : "%(title)s [%(id)s].%(ext)s";
        effectiveTemplate = ClipFilename.Apply(effectiveTemplate, plan.Clip);

        List<string> args =
        [
            "--ignore-config",
            "--no-plugin-dirs",
            "--cache-dir",
            paths.YtDlpCacheDir,
            "--no-playlist",
            "--newline",
            "--progress",
            "--progress-template",
            ProgressTemplateFormat,
            "--progress-template",
            PostProcessTemplateFormat,
            "--print",
            "after_move:filepath",
            "--no-mtime",
            "--no-embed-info-json",
            "--sleep-interval",
            "0",
            "--retries",
            settings.RetryBudget.ToString(CultureInfo.InvariantCulture),
            "--concurrent-fragments",
            Math.Clamp(settings.ConcurrentFragments, 1, 16).ToString(CultureInfo.InvariantCulture),
            "--paths",
            $"home:{staging.PayloadDir}",
            "--paths",
            $"temp:{staging.PartsDir}",
            "-o",
            effectiveTemplate,
        ];

        string ffmpegDir = Path.GetDirectoryName(toolchain.GetFfmpegPath()) ?? toolchain.GetFfmpegPath();
        if (Directory.Exists(ffmpegDir))
        {
            args.Add("--ffmpeg-location");
            args.Add(AppPaths.StripExtendedLengthPrefix(ffmpegDir));
        }

        DiscoveryCommandBuilder.ApplyProxyArgs(args, settings);

        if (!string.IsNullOrWhiteSpace(cookieRunfilePath))
        {
            args.Add("--cookies");
            args.Add(cookieRunfilePath);
        }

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
        }

        if (spec.SkipDownload)
        {
            args.Add("--skip-download");
        }
        else if (!string.IsNullOrWhiteSpace(spec.FormatExpression))
        {
            args.Add("-f");
            args.Add(spec.FormatExpression);
        }

        if (spec.FormatSortArgs.Count > 0)
        {
            args.Add("-S");
            args.Add(string.Join(',', spec.FormatSortArgs));
        }

        if (!string.IsNullOrWhiteSpace(spec.MergeOutputFormat))
        {
            args.Add("--merge-output-format");
            args.Add(spec.MergeOutputFormat);
        }

        if (spec.AudioMultistreams)
        {
            args.Add("--audio-multistreams");
        }

        if (spec.ExtractAudio)
        {
            args.Add("-x");
            if (!string.IsNullOrWhiteSpace(spec.AudioFormat))
            {
                args.Add("--audio-format");
                args.Add(spec.AudioFormat);
            }

            if (!string.IsNullOrWhiteSpace(spec.AudioQuality))
            {
                args.Add("--audio-quality");
                args.Add(spec.AudioQuality);
            }
        }

        if (spec.WriteSub)
        {
            args.Add("--write-subs");
        }

        if (spec.WriteAutoSub)
        {
            args.Add("--write-auto-subs");
        }

        if (spec.SubLangs.Count > 0)
        {
            args.Add("--sub-langs");
            args.Add(string.Join(',', spec.SubLangs));
        }

        if (spec.EmbedSubs)
        {
            args.Add("--embed-subs");
        }

        if (!string.IsNullOrWhiteSpace(spec.ConvertSubs))
        {
            args.Add("--convert-subs");
            args.Add(spec.ConvertSubs);
        }

        if (spec.WriteThumbnail)
        {
            args.Add("--write-thumbnail");
            if (!string.IsNullOrWhiteSpace(spec.ConvertThumbnails))
            {
                args.Add("--convert-thumbnails");
                args.Add(spec.ConvertThumbnails);
            }
        }

        if (spec.EmbedChapters)
        {
            args.Add("--embed-chapters");
        }

        if (!string.IsNullOrWhiteSpace(spec.DownloadSections))
        {
            args.Add("--download-sections");
            args.Add(spec.DownloadSections);
            if (spec.ForceKeyframesAtCuts)
            {
                args.Add("--force-keyframes-at-cuts");
            }
        }

        if (!string.IsNullOrWhiteSpace(spec.RateLimitArg))
        {
            args.Add("-r");
            args.Add(spec.RateLimitArg);
        }

        (IReadOnlyList<string> customArgs, _) = CustomArgsSanitizer.ValidateTokens(
            settings.CustomDownloadArgs,
            settings.AllowUnsafeCustomArgs);
        args.AddRange(customArgs);
        args.Add(target.NormalizedUrl);
        return args;
    }

    public static DownloadProgressUpdate? TryParseProgressLine(string line, double? expectedClipDurationSeconds = null)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }

        string trimmed = YouTubeSabrModule.StripOutputLinePrefix(line).Trim();
        if (trimmed.StartsWith(PostProcessTemplatePrefix, StringComparison.Ordinal))
        {
            string[] parts = trimmed[PostProcessTemplatePrefix.Length..].Split(';');
            if (parts.Length == 0)
            {
                return null;
            }

            string ppStatus = parts[0].Trim().ToLowerInvariant();
            string? ppName = parts.Length > 1 ? CleanTemplateToken(parts[1]) : null;
            return new DownloadProgressUpdate(
                Stage: "postprocess",
                Ratio: 0.0,
                SpeedBytesPerSec: null,
                EtaSeconds: null,
                DownloadedBytes: null,
                TotalBytes: null,
                PostProcessKind: MapPostProcessKind(ppName),
                PostProcessStatus: ppStatus.Length > 0 ? ppStatus : null);
        }

        if (trimmed.StartsWith(ProgressTemplatePrefix, StringComparison.Ordinal))
        {
            string[] parts = trimmed[ProgressTemplatePrefix.Length..].Split(';');
            if (parts.Length < 6)
            {
                return null;
            }

            string status = parts[0].Trim().ToLowerInvariant();
            long? downloaded = TryParseLong(parts[1]);
            long? totalExact = TryParseLong(parts[2]);
            long? totalEst = TryParseLong(parts[3]);
            long? total = totalExact > 0 ? totalExact : (totalEst > 0 ? totalEst : null);
            double? speed = TryParseDouble(parts[4]);
            int? eta = TryParseDouble(parts[5]) is { } e ? (int)Math.Max(0, Math.Round(e)) : null;
            string? vcodec = parts.Length > 6 ? CleanTemplateToken(parts[6]) : null;
            string? acodec = parts.Length > 7 ? CleanTemplateToken(parts[7]) : null;
            string? formatId = parts.Length > 8 ? CleanTemplateToken(parts[8]) : null;
            string? fileName = parts.Length > 9 ? CleanTemplateToken(string.Join(';', parts[9..])) : null;

            double ratio = status == "finished"
                ? 1.0
                : (downloaded.HasValue && total is > 0
                    ? Math.Clamp((double)downloaded.Value / total.Value, 0.0, 1.0)
                    : 0.0);

            return new DownloadProgressUpdate(
                status == "finished" ? "postprocessing" : "downloading",
                ratio,
                speed,
                eta,
                downloaded,
                total,
                VCodec: vcodec,
                ACodec: acodec,
                FormatId: formatId,
                FileName: fileName,
                TotalBytesIsEstimate: total.HasValue && totalExact is not > 0);
        }

        if (expectedClipDurationSeconds is > 0)
        {
            Match m = FfmpegTimeRegex().Match(trimmed);
            if (m.Success
                && int.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out int hh)
                && int.TryParse(m.Groups[2].Value, CultureInfo.InvariantCulture, out int mm)
                && double.TryParse(m.Groups[3].Value, CultureInfo.InvariantCulture, out double ss))
            {
                double elapsedSec = hh * 3600.0 + mm * 60.0 + ss;
                double ratio = Math.Clamp(elapsedSec / expectedClipDurationSeconds.Value, 0.0, 1.0);
                return new DownloadProgressUpdate("clipping", ratio, null, null, null, null);
            }
        }

        return null;
    }

    private static string? CleanTemplateToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string t = raw.Trim();
        return string.Equals(t, "NA", StringComparison.OrdinalIgnoreCase) ? null : t;
    }

    private static TaskPostProcessKind? MapPostProcessKind(string? ppName)
    {
        if (string.IsNullOrWhiteSpace(ppName))
        {
            return null;
        }

        return ppName.Trim() switch
        {
            "Merger" or "FFmpegMerger" => TaskPostProcessKind.Merging,
            "ExtractAudio" or "FFmpegExtractAudio" => TaskPostProcessKind.ExtractingAudio,
            "EmbedSubtitle" or "FFmpegEmbedSubtitle" => TaskPostProcessKind.EmbeddingSubtitles,
            "SubtitlesConvertor" or "FFmpegSubtitlesConvertor" => TaskPostProcessKind.ConvertingSubtitles,
            "EmbedThumbnail" or "FFmpegThumbnail" => TaskPostProcessKind.EmbeddingThumbnail,
            "ThumbnailsConvertor" or "FFmpegThumbnailsConvertor" => TaskPostProcessKind.ConvertingThumbnail,
            "Metadata" or "MetadataParser" or "FFmpegMetadata" => TaskPostProcessKind.EmbeddingMetadata,
            "ModifyChapters" => TaskPostProcessKind.ClippingPrecise,
            "MoveFiles" => TaskPostProcessKind.MovingFiles,
            _ => null,
        };
    }

    private static long? TryParseLong(string s) =>
        long.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long v) ? v : null;

    private static double? TryParseDouble(string s) =>
        double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : null;

    [GeneratedRegex(@"time=(\d{2}):(\d{2}):(\d{2}(?:\.\d+)?)")]
    private static partial Regex FfmpegTimeRegex();
}
