using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;

namespace FluentYTDL.ToolBundler;

/// <summary>One external tool that ships with a release, fixed to one download. Kept in <c>scripts/bundled-tools.json</c>.</summary>
/// <param name="Sha256">Of the download itself. For the POT provider: of its yt-dlp plugin.</param>
/// <param name="ServerSha256">POT provider only: of the server's own files, which GitHub packs on request and gives no hash for.</param>
internal sealed record BundledTool(
    ExternalToolKind Kind,
    YtDlpChannelKind? Core,
    string Repository,
    string Tag,
    string Version,
    string Url,
    string Sha256,
    DateTimeOffset? PublishedAtUtc,
    string? ServerSha256 = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>What a release contains, in the order it has to be installed: the POT provider is tried out with yt-dlp and Deno.</summary>
    public static IReadOnlyList<(ExternalToolKind Kind, YtDlpChannelKind? Core)> Wanted { get; } =
    [
        (ExternalToolKind.YtDlp, YtDlpChannelKind.Stable),
        (ExternalToolKind.YtDlp, YtDlpChannelKind.Sabr),
        (ExternalToolKind.Ffmpeg, null),
        (ExternalToolKind.Deno, null),
        (ExternalToolKind.AtomicParsley, null),
        (ExternalToolKind.PotProvider, null),
    ];

    [JsonIgnore]
    public string Name => Core is null ? Kind.ToString() : $"{Kind} {Core}";

    public static IReadOnlyList<BundledTool> Read(string path)
    {
        List<BundledTool> tools = JsonSerializer.Deserialize<List<BundledTool>>(File.ReadAllText(path), Json) ?? [];
        if (!tools.Select(t => (t.Kind, t.Core)).SequenceEqual(Wanted))
        {
            throw new InvalidDataException($"{path} does not list exactly the tools a release contains. Run get-tools.ps1 -Update.");
        }

        return tools;
    }

    public static void Write(string path, IReadOnlyList<BundledTool> tools) =>
        File.WriteAllText(path, JsonSerializer.Serialize(tools, Json).ReplaceLineEndings("\n") + "\n");
}
