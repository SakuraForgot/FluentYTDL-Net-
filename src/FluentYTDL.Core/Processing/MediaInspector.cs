using System.Globalization;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

/// <summary>
/// Combines <c>ffprobe</c> stream/HDR/chapter analysis with an 8 MB <see cref="BudgetedStream"/>
/// <c>ATL.Track</c> pass to inspect local media safely while detecting mid-read tampering.
/// </summary>
public sealed class MediaInspector
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly AppPaths _paths;
    private readonly ToolchainManager _toolchain;

    public MediaInspector(AppPaths paths, ToolchainManager toolchain)
    {
        _paths = paths;
        _toolchain = toolchain;
    }

    public async Task<MediaInspectionReport> InspectAsync(string filePath, CancellationToken ct = default)
    {
        string fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("Media file not found for inspection.", fullPath);
        }

        FileInfo before = new(fullPath);
        long initialLen = before.Length;
        DateTime initialWriteUtc = before.LastWriteTimeUtc;

        // 1. ffprobe stream/format/chapters JSON pass.
        string ffprobe = _toolchain.GetFfprobePath();
        if (!File.Exists(ffprobe))
        {
            throw new FileNotFoundException("ffprobe.exe not found in <AppRoot>\\tools\\ffmpeg.", ffprobe);
        }

        ProcessRunResult probeRes = await ManagedProcessRunner.RunStreamingAsync(
            ffprobe,
            ["-v", "error", "-show_format", "-show_streams", "-show_chapters", "-of", "json", fullPath],
            Path.GetDirectoryName(fullPath) ?? _paths.TempDir,
            _paths,
            ct: ct).ConfigureAwait(false);

        if (probeRes.ExitCode != 0)
        {
            throw new InvalidOperationException($"ffprobe failed (exit {probeRes.ExitCode}): {string.Join('\n', probeRes.OutputLines)}");
        }

        string probeJson = string.Join('\n', probeRes.OutputLines);
        using JsonDocument doc = JsonDocument.Parse(probeJson);
        JsonElement root = doc.RootElement;

        string containerFormat = "unknown";
        double durationSeconds = 0;
        long? bitRate = null;
        Dictionary<string, string> tags = new(StringComparer.OrdinalIgnoreCase);

        if (root.TryGetProperty("format", out JsonElement fmt))
        {
            containerFormat = fmt.TryGetProperty("format_name", out JsonElement fn) ? (fn.GetString() ?? "unknown") : "unknown";
            if (fmt.TryGetProperty("duration", out JsonElement dEl) && double.TryParse(dEl.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double dVal))
            {
                durationSeconds = dVal;
            }

            if (fmt.TryGetProperty("bit_rate", out JsonElement bEl) && long.TryParse(bEl.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long bVal))
            {
                bitRate = bVal;
            }

            if (fmt.TryGetProperty("tags", out JsonElement fmtTags) && fmtTags.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty p in fmtTags.EnumerateObject())
                {
                    tags[p.Name] = p.Value.ToString();
                }
            }
        }

        List<MediaStreamInspectionRecord> streams = [];
        if (root.TryGetProperty("streams", out JsonElement streamsEl) && streamsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement s in streamsEl.EnumerateArray())
            {
                int idx = s.TryGetProperty("index", out JsonElement iEl) && iEl.TryGetInt32(out int iv) ? iv : streams.Count;
                string codecType = GetStr(s, "codec_type") ?? "unknown";
                string codecName = GetStr(s, "codec_name") ?? "unknown";
                string? profile = GetStr(s, "profile");
                int? width = GetInt(s, "width");
                int? height = GetInt(s, "height");
                int? shortEdge = width > 0 && height > 0 ? CanonicalMediaMapper.ComputeEffectiveShortEdge(width.Value, height.Value) : null;
                string? pixFmt = GetStr(s, "pix_fmt");
                string? colorSpace = GetStr(s, "color_space");
                string? colorTransfer = GetStr(s, "color_transfer");
                string? colorPrimaries = GetStr(s, "color_primaries");
                int? sampleRate = GetParsedInt(s, "sample_rate");
                int? channels = GetInt(s, "channels");
                string? lang = null;
                if (s.TryGetProperty("tags", out JsonElement st) && st.ValueKind == JsonValueKind.Object)
                {
                    lang = GetStr(st, "language");
                }

                bool attachedPic = s.TryGetProperty("disposition", out JsonElement disp)
                    && disp.TryGetProperty("attached_pic", out JsonElement ap)
                    && ap.TryGetInt32(out int apVal)
                    && apVal == 1;

                PictureDetails picture = PictureDetails.Read(s);
                streams.Add(new MediaStreamInspectionRecord(
                    idx, codecType, codecName, profile, width, height, shortEdge,
                    pixFmt, colorSpace, colorTransfer, colorPrimaries,
                    sampleRate, channels, lang, attachedPic,
                    picture.FrameRate, picture.BitDepth, picture.DolbyVisionProfile, picture.MaxLuminanceNits));
            }
        }

        int chapterCount = root.TryGetProperty("chapters", out JsonElement chEl) && chEl.ValueKind == JsonValueKind.Array
            ? chEl.GetArrayLength()
            : 0;

        // 2. BudgetedStream ATL.NET tag & artwork pass (8 MB limit).
        int embeddedPics = 0;
        bool budgetExceeded = false;
        List<string> conflicts = [];

        try
        {
            await using FileStream fs = new(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var budgeted = new BudgetedStream(fs, BudgetedStream.DefaultMaxReadBytes, leaveOpen: true);
            var track = new ATL.Track(budgeted, Path.GetExtension(fullPath));
            embeddedPics = track.EmbeddedPictures.Count;
            if (!string.IsNullOrWhiteSpace(track.Title))
            {
                if (tags.TryGetValue("title", out string? probeTitle) && !string.Equals(probeTitle, track.Title, StringComparison.Ordinal))
                {
                    conflicts.Add("tag_conflict:title");
                }

                tags.TryAdd("title", track.Title);
            }

            if (!string.IsNullOrWhiteSpace(track.Artist))
            {
                tags.TryAdd("artist", track.Artist.Replace(AudioTagWriter.ValueSeparator.ToString(), "; ", StringComparison.Ordinal));
            }

            foreach (KeyValuePair<string, string> kv in track.AdditionalFields)
            {
                tags.TryAdd(kv.Key, kv.Value.Replace(AudioTagWriter.ValueSeparator.ToString(), "; ", StringComparison.Ordinal));
            }
        }
        catch (InvalidDataException ex) when (ex.Message.StartsWith("read_budget_exceeded", StringComparison.Ordinal))
        {
            budgetExceeded = true;
            conflicts.Add("atl_read_budget_exceeded");
        }
        catch
        {
            // Some pure-video containers without supported ATL audio tags may not yield ATL fields; ffprobe covers them.
        }

        FileInfo after = new(fullPath);
        if (after.Length != initialLen || after.LastWriteTimeUtc != initialWriteUtc)
        {
            conflicts.Add("file_modified_during_inspection");
        }

        return new MediaInspectionReport(
            FilePath: fullPath,
            ContainerFormat: containerFormat,
            FileSizeBytes: initialLen,
            DurationSeconds: durationSeconds,
            BitRate: bitRate,
            StreamCount: streams.Count,
            ChapterCount: chapterCount,
            EmbeddedPictureCount: Math.Max(embeddedPics, streams.Count(s => s.AttachedPic)),
            Streams: streams,
            Tags: tags,
            Conflicts: conflicts,
            BudgetExceededWarning: budgetExceeded,
            InspectedAtUtc: DateTimeOffset.UtcNow);
    }

    public static async Task ExportRedactedReportAsync(MediaInspectionReport report, string outputJsonPath, CancellationToken ct = default)
    {
        string destFull = Path.GetFullPath(outputJsonPath);
        string srcFull = Path.GetFullPath(report.FilePath);
        if (string.Equals(destFull, srcFull, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Refusing to overwrite the inspected source media file.");
        }

        MediaInspectionReport redacted = report with
        {
            FilePath = Path.GetFileName(report.FilePath),
            Tags = report.Tags.ToDictionary(kv => kv.Key, kv => SensitiveDataRedactor.Redact(kv.Value), StringComparer.OrdinalIgnoreCase),
        };

        string? dir = Path.GetDirectoryName(destFull);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(redacted, AppJsonContext.Default.MediaInspectionReport);
        await File.WriteAllTextAsync(destFull, json, Utf8NoBom, ct).ConfigureAwait(false);
    }

    private static string? GetStr(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out JsonElement p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static int? GetInt(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out JsonElement p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out int v) ? v : null;

    private static int? GetParsedInt(JsonElement el, string prop)
    {
        string? raw = GetStr(el, prop);
        return raw is not null && int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : null;
    }
}
