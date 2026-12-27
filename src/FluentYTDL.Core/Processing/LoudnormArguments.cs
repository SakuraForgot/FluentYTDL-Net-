using System.Globalization;
using FluentYTDL.Contracts.Planning;

namespace FluentYTDL.Core.Processing;

/// <summary>
/// Builds the FFmpeg arguments for loudness normalization. Normalizing always re-encodes, so the
/// encoder, bit rate and sample rate are stated explicitly: FFmpeg's defaults would turn a 320k MP3
/// into 128k, and <c>loudnorm</c> itself outputs 192 kHz.
/// </summary>
public static class LoudnormArguments
{
    private const string Filter = "loudnorm=I=-14.0:TP=-1.0:LRA=11.0";
    private const int DefaultSampleRate = 48000;
    private const int FallbackBitRateKbps = 192;

    /// <summary>
    /// The measured rate of a variable bit rate file is often below its encoder setting, so reusing it
    /// as the new setting would shrink the audio again.
    /// </summary>
    private const int MinOriginalBitRateKbps = 160;
    private const int MaxBitRateKbps = 320;

    public static IReadOnlyList<string> Build(
        string inputPath,
        string outputPath,
        YtDlpCliSpec spec,
        int? sourceSampleRate,
        long? sourceBitRate)
    {
        ArgumentNullException.ThrowIfNull(spec);

        string ext = Path.GetExtension(outputPath).ToLowerInvariant();
        List<string> args = ["-y", "-i", inputPath, "-af", Filter];

        string? encoder = ext switch
        {
            ".mp3" => "libmp3lame",
            ".m4a" or ".mp4" or ".aac" => "aac",
            ".opus" => "libopus",
            _ => null,
        };
        if (encoder is not null)
        {
            args.Add("-c:a");
            args.Add(encoder);
        }

        if (ext is not (".flac" or ".wav"))
        {
            AddQuality(args, spec, sourceBitRate);
        }

        args.Add("-ar");
        args.Add(ResolveSampleRate(ext, sourceSampleRate).ToString(CultureInfo.InvariantCulture));
        args.Add(outputPath);
        return args;
    }

    private static void AddQuality(List<string> args, YtDlpCliSpec spec, long? sourceBitRate)
    {
        // Preset with a fixed bit rate ("320K").
        if (spec.AudioQuality is { } quality && quality.EndsWith('K'))
        {
            args.Add("-b:a");
            args.Add(quality.ToLowerInvariant());
            return;
        }

        // MP3 V0: "0" is a variable bit rate level there; for other presets it only means "best".
        if (spec.AudioFormat == "mp3" && spec.AudioQuality is { } level)
        {
            args.Add("-q:a");
            args.Add(level);
            return;
        }

        int kbps = sourceBitRate is > 0
            ? (int)Math.Clamp(Math.Round(sourceBitRate.Value / 1000d), MinOriginalBitRateKbps, MaxBitRateKbps)
            : FallbackBitRateKbps;
        args.Add("-b:a");
        args.Add($"{kbps.ToString(CultureInfo.InvariantCulture)}k");
    }

    private static int ResolveSampleRate(string ext, int? source)
    {
        // Opus only encodes a few rates and always plays back at 48 kHz.
        if (ext == ".opus" || source is not > 0)
        {
            return DefaultSampleRate;
        }

        return ext == ".mp3" ? Math.Min(source.Value, DefaultSampleRate) : source.Value;
    }
}
