using System.Globalization;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

/// <param name="PartsSkipped">yt-dlp left out parts of the video it could not get.</param>
/// <param name="ExpectedSeconds">The length the site states, or null when the file may rightly be shorter.</param>
public sealed record DownloadFacts(bool PartsSkipped, double? ExpectedSeconds);

/// <summary>Finds downloaded files that stopped halfway, before anything is written into them.</summary>
internal sealed class DownloadedFileCheck(AppPaths paths, ToolchainManager toolchain)
{
    /// <summary>What the diagnosis rule "file_incomplete" looks for.</summary>
    public const string IncompleteMessage = "ERROR: The downloaded file is incomplete";

    /// <exception cref="InvalidDataException">The file is cut off or cannot be read.</exception>
    public async Task RunAsync(string path, DownloadFacts? facts, List<string> warnings, CancellationToken ct)
    {
        if (!File.Exists(toolchain.GetFfprobePath()))
        {
            return;
        }

        double? stated = (await ContainerSnapshot.ReadAsync(path, paths, toolchain, ct).ConfigureAwait(false)).DurationSeconds;

        // MKV, MP3 and FLAC state their length at the start, so a file that was cut off still claims to be whole.
        // Jumping to the very end only reads the last packets.
        ProcessRunResult end = await ManagedProcessRunner.RunStreamingAsync(
            toolchain.GetFfprobePath(),
            ["-v", "error", "-read_intervals", "9999999%", "-show_entries", "packet=stream_index,pts_time,duration_time", "-of", "csv=p=0", path],
            Path.GetDirectoryName(path) ?? paths.TempDir,
            paths,
            ct: ct).ConfigureAwait(false);
        if (IsCutOff(stated, LastPacketEnd(end.OutputLines)))
        {
            throw new InvalidDataException(IncompleteMessage);
        }

        AddWarnings(facts, stated, warnings);
    }

    public static bool SkippedParts(IEnumerable<string> outputLines) =>
        outputLines.Any(line => line.Contains("Skipping fragment", StringComparison.Ordinal));

    /// <summary>The site can be wrong about the length, so a short file is only pointed out, not refused.</summary>
    internal static void AddWarnings(DownloadFacts? facts, double? actualSeconds, List<string> warnings)
    {
        if (facts?.PartsSkipped == true)
        {
            warnings.Add("parts_skipped");
        }
        else if (facts?.ExpectedSeconds is { } expected && actualSeconds is { } actual && expected - actual > Math.Max(10, expected * 0.1))
        {
            warnings.Add("shorter_than_expected");
        }
    }

    /// <summary>A task keeps one warning. A video with missing parts matters more than its cover or tags.</summary>
    internal static string MostImportant(IReadOnlyList<string> warnings) =>
        warnings.FirstOrDefault(w => w is "parts_skipped" or "shorter_than_expected") ?? warnings[0];

    internal static bool IsCutOff(double? statedSeconds, double? lastPacketEnd) =>
        statedSeconds is { } stated && lastPacketEnd is { } end && stated - end > Math.Max(5, stated * 0.02);

    /// <param name="lines">stream,time,duration per packet; ffprobe can print messages in between.</param>
    internal static double? LastPacketEnd(IEnumerable<string> lines)
    {
        double? last = null;
        foreach (string line in lines)
        {
            string[] parts = line.Trim().Split(',');
            if (parts.Length >= 3 && int.TryParse(parts[0], out _) && Seconds(parts[1]) is { } start)
            {
                last = Math.Max(last ?? 0, start + (Seconds(parts[2]) ?? 0));
            }
        }

        return last;
    }

    private static double? Seconds(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ? seconds : null;
}
