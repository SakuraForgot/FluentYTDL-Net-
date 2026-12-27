using System.Text.Json;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Media;

/// <summary>
/// Asks YouTube's public oEmbed page for a video's title, channel and thumbnail. It answers in under a second and
/// needs no account, but says nothing about formats: it only fills the loading page, never a download.
/// </summary>
public sealed class VideoPreviewReader(SettingsService settings, HttpMessageHandler? customHandler = null)
{
    private static readonly VideoPreviewResponse Nothing = new(null, null, null);

    public async Task<VideoPreviewResponse> ReadAsync(ParsedUrlTarget target, CancellationToken ct = default)
    {
        if (target.Platform != PlatformKind.Youtube || string.IsNullOrWhiteSpace(target.VideoId))
        {
            return Nothing;
        }

        string video = Uri.EscapeDataString($"https://www.youtube.com/watch?v={target.VideoId}");
        try
        {
            HttpMessageHandler handler = customHandler ?? ComponentHttpDownloader.CreateOwnedHandler(settings.GetSnapshot());
            using var client = new HttpClient(handler, disposeHandler: customHandler is null) { Timeout = TimeSpan.FromSeconds(6) };
            string json = await client.GetStringAsync($"https://www.youtube.com/oembed?format=json&url={video}", ct).ConfigureAwait(false);
            using JsonDocument doc = JsonDocument.Parse(json);
            return new VideoPreviewResponse(Read(doc, "title"), Read(doc, "author_name"), Read(doc, "thumbnail_url"));
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException
            || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return Nothing;
        }
    }

    private static string? Read(JsonDocument doc, string name) =>
        doc.RootElement.ValueKind == JsonValueKind.Object
        && doc.RootElement.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
