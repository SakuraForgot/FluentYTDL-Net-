using System.Globalization;
using System.Text.Json;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

/// <summary>What a media file contains, as read by ffprobe, for comparing it before and after tags are written.</summary>
/// <param name="Streams">Audio, video and subtitle streams without covers: field name to value.</param>
/// <param name="Tags">Tags of the file; a name can occur twice (FLAC: "COMMENT" and "comment"). Ogg files keep them on their stream, so those are included.</param>
internal sealed record ContainerSnapshot(
    double? DurationSeconds,
    IReadOnlyList<IReadOnlyDictionary<string, string>> Streams,
    IReadOnlyList<string> Chapters,
    int PictureCount,
    IReadOnlyList<KeyValuePair<string, string>> Tags)
{
    // Sizes, bit rates and encoder notes are left out: writing tags may change them.
    private static readonly string[] StreamFields =
    [
        "codec_type", "codec_name", "profile", "width", "height", "pix_fmt", "sample_rate", "channels", "channel_layout",
        "color_range", "color_space", "color_transfer", "color_primaries", "chroma_location", "sample_aspect_ratio",
        "side_data_list", "extradata_hash", "start_time", "duration",
    ];

    /// <exception cref="InvalidDataException">The file cannot be read as media.</exception>
    public static async Task<ContainerSnapshot> ReadAsync(string path, AppPaths paths, ToolchainManager toolchain, CancellationToken ct)
    {
        ProcessRunResult result = await ManagedProcessRunner.RunStreamingAsync(
            toolchain.GetFfprobePath(),
            ["-v", "error", "-show_format", "-show_streams", "-show_chapters", "-show_data_hash", "sha256", "-of", "json", path],
            Path.GetDirectoryName(path) ?? paths.TempDir,
            paths,
            ct: ct).ConfigureAwait(false);
        if (result.ExitCode != 0)
        {
            throw new InvalidDataException("unreadable");
        }

        string output = string.Join('\n', result.OutputLines);
        try
        {
            // ffprobe can print a warning before the JSON.
            return Parse(output[Math.Max(0, output.IndexOf('{', StringComparison.Ordinal))..]);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("unreadable", ex);
        }
    }

    public static ContainerSnapshot Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        List<KeyValuePair<string, string>> tags = [];
        double? duration = null;
        if (root.TryGetProperty("format", out JsonElement format))
        {
            tags.AddRange(ReadTags(format));
            duration = format.TryGetProperty("duration", out JsonElement d)
                && double.TryParse(d.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ? seconds : null;
        }

        List<IReadOnlyDictionary<string, string>> streams = [];
        int pictures = 0;
        foreach (JsonElement stream in Items(root, "streams"))
        {
            if (stream.TryGetProperty("disposition", out JsonElement disposition)
                && disposition.TryGetProperty("attached_pic", out JsonElement attached) && attached.GetInt32() == 1)
            {
                pictures++;
                continue;
            }

            Dictionary<string, string> fields = [];
            foreach (string name in StreamFields)
            {
                if (stream.TryGetProperty(name, out JsonElement value))
                {
                    fields[name] = value.ToString();
                }
            }

            KeyValuePair<string, string>[] streamTags = ReadTags(stream).ToArray();
            if (Find(streamTags, "language") is { } language)
            {
                fields["language"] = language;
            }

            tags.AddRange(streamTags);

            streams.Add(fields);
        }

        string[] chapters = Items(root, "chapters").Select(chapter => Find(ReadTags(chapter), "title") ?? string.Empty).ToArray();

        return new ContainerSnapshot(duration, streams, chapters, pictures, tags);
    }

    private static IEnumerable<JsonElement> Items(JsonElement root, string name) =>
        root.TryGetProperty(name, out JsonElement list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray() : [];

    private static IEnumerable<KeyValuePair<string, string>> ReadTags(JsonElement owner) =>
        owner.TryGetProperty("tags", out JsonElement tags) && tags.ValueKind == JsonValueKind.Object
            ? tags.EnumerateObject().Select(tag => KeyValuePair.Create(tag.Name, tag.Value.ToString()))
            : [];

    private static string? Find(IEnumerable<KeyValuePair<string, string>> tags, string name) =>
        tags.Where(tag => tag.Key.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(tag => tag.Value).FirstOrDefault();
}
