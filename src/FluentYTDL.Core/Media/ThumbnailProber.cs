using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Core.Processing;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Media;

/// <summary>
/// Concurrent, proxy-aware thumbnail availability and binary header dimension prober.
/// Reads only the leading header bytes of each image stream (up to 64 KB) to detect true
/// file format (<c>jpg</c>/<c>png</c>/<c>webp</c>), actual pixel dimensions, and placeholder status
/// (HTTP 404 or &lt; 5 KB placeholder images).
/// </summary>
public sealed class ThumbnailProber
{
    public const string BrowserUserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private const int HeaderInspectBufferBytes = 64 * 1024;
    private const int MaxStreamProbeDrainBytes = 512 * 1024;
    private static readonly TimeSpan PerCandidateTimeout = TimeSpan.FromSeconds(8);

    private readonly SettingsService? _settings;
    private readonly HttpMessageHandler? _customHandler;

    public ThumbnailProber(SettingsService? settings = null, HttpMessageHandler? customHandler = null)
    {
        _settings = settings;
        _customHandler = customHandler;
    }

    public async Task<IReadOnlyList<ThumbnailCandidate>> ProbeCandidatesAsync(
        IReadOnlyList<ThumbnailCandidate> candidates,
        CancellationToken ct = default)
    {
        if (candidates.Count == 0)
        {
            return candidates;
        }

        IReadOnlyList<ThumbnailCandidate> sortedInput = CanonicalMediaMapper.SortThumbnails(candidates);
        var results = new ThumbnailCandidate[sortedInput.Count];

        HttpMessageHandler? ownedHandler = _customHandler is null
            ? ComponentHttpDownloader.CreateOwnedHandler(_settings?.GetSnapshot(), allowAutoRedirect: true)
            : null;
        try
        {
            using var client = new HttpClient(ownedHandler ?? _customHandler!, disposeHandler: false)
            {
                Timeout = TimeSpan.FromSeconds(15),
            };
            using var gate = new SemaphoreSlim(4, 4);

            Task[] tasks = new Task[sortedInput.Count];
            for (int i = 0; i < sortedInput.Count; i++)
            {
                int index = i;
                ThumbnailCandidate item = sortedInput[i];
                tasks[i] = Task.Run(async () =>
                {
                    if (item.ProbeState is ThumbnailProbeState.Available
                        or ThumbnailProbeState.NotFound
                        or ThumbnailProbeState.PlaceholderTooSmall)
                    {
                        results[index] = item;
                        return;
                    }

                    await gate.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        results[index] = await ProbeSingleAsync(client, item, ct).ConfigureAwait(false);
                    }
                    finally
                    {
                        gate.Release();
                    }
                }, ct);
            }

            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            ownedHandler?.Dispose();
        }

        return CanonicalMediaMapper.SortThumbnails(results);
    }

    private static async Task<ThumbnailCandidate> ProbeSingleAsync(
        HttpClient client,
        ThumbnailCandidate candidate,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(candidate.Url, UriKind.Absolute, out Uri? uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return candidate with { ProbeState = ThumbnailProbeState.ProbeFailed };
        }

        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(PerCandidateTimeout);

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, uri);
            req.Headers.UserAgent.ParseAdd(BrowserUserAgent);

            using HttpResponseMessage resp = await client.SendAsync(
                req,
                HttpCompletionOption.ResponseHeadersRead,
                linkedCts.Token).ConfigureAwait(false);

            if (resp.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone)
            {
                return candidate with
                {
                    ProbeState = ThumbnailProbeState.NotFound,
                    ContentLengthBytes = 0,
                };
            }

            if (!resp.IsSuccessStatusCode)
            {
                return candidate with { ProbeState = ThumbnailProbeState.ProbeFailed };
            }

            long? headerLength = resp.Content.Headers.ContentLength;
            if (headerLength is > 0 and < PostProcessor.MinValidCoverBytes)
            {
                return candidate with
                {
                    ProbeState = ThumbnailProbeState.PlaceholderTooSmall,
                    ContentLengthBytes = headerLength,
                };
            }

            await using Stream stream = await resp.Content.ReadAsStreamAsync(linkedCts.Token).ConfigureAwait(false);
            byte[] headerBuf = new byte[HeaderInspectBufferBytes];
            int totalRead = 0;
            bool hitEof = false;

            while (totalRead < headerBuf.Length)
            {
                int n = await stream.ReadAsync(headerBuf.AsMemory(totalRead, headerBuf.Length - totalRead), linkedCts.Token)
                    .ConfigureAwait(false);
                if (n == 0)
                {
                    hitEof = true;
                    break;
                }

                totalRead += n;
            }

            long? resolvedLength = headerLength;
            if (resolvedLength is null or <= 0)
            {
                if (hitEof)
                {
                    resolvedLength = totalRead;
                }
                else
                {
                    long counted = totalRead;
                    byte[] drainBuf = new byte[16 * 1024];
                    while (counted < MaxStreamProbeDrainBytes)
                    {
                        int n = await stream.ReadAsync(drainBuf, linkedCts.Token).ConfigureAwait(false);
                        if (n == 0)
                        {
                            resolvedLength = counted;
                            break;
                        }

                        counted += n;
                    }
                }
            }

            ReadOnlySpan<byte> head = headerBuf.AsSpan(0, totalRead);
            string? detectedExt = candidate.Ext;
            int? detectedW = candidate.Width;
            int? detectedH = candidate.Height;

            if (TryInspectImageHeader(head, out string fmtExt, out int w, out int h))
            {
                detectedExt = fmtExt;
                if (w > 0 && h > 0)
                {
                    detectedW = w;
                    detectedH = h;
                }
            }
            else if (TryDetectImageMagic(head, out string magicExt))
            {
                detectedExt = magicExt;
            }

            bool tooSmallBytes = resolvedLength is >= 0 and < PostProcessor.MinValidCoverBytes;
            bool ytPlaceholderDims = detectedW == 120
                && detectedH == 90
                && IsHigherTierYouTubeUrl(candidate.Url);

            if (tooSmallBytes || ytPlaceholderDims)
            {
                return candidate with
                {
                    Ext = detectedExt,
                    Width = detectedW,
                    Height = detectedH,
                    ProbeState = ThumbnailProbeState.PlaceholderTooSmall,
                    ContentLengthBytes = resolvedLength,
                };
            }

            return candidate with
            {
                Ext = detectedExt,
                Width = detectedW,
                Height = detectedH,
                ProbeState = ThumbnailProbeState.Available,
                ContentLengthBytes = resolvedLength,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return candidate with { ProbeState = ThumbnailProbeState.ProbeFailed };
        }
    }

    public static bool TryDetectImageMagic(ReadOnlySpan<byte> data, out string ext)
    {
        if (data.Length >= 8
            && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
            && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A)
        {
            ext = "png";
            return true;
        }

        if (data.Length >= 12
            && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F'
            && data[8] == (byte)'W' && data[9] == (byte)'E' && data[10] == (byte)'B' && data[11] == (byte)'P')
        {
            ext = "webp";
            return true;
        }

        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            ext = "jpg";
            return true;
        }

        ext = string.Empty;
        return false;
    }

    public static bool TryInspectImageHeader(
        ReadOnlySpan<byte> data,
        out string formatExt,
        out int width,
        out int height)
    {
        formatExt = string.Empty;
        width = 0;
        height = 0;

        // PNG: 8-byte signature + IHDR chunk (4 len + 4 "IHDR" + 4 width + 4 height).
        if (data.Length >= 24
            && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47
            && data[4] == 0x0D && data[5] == 0x0A && data[6] == 0x1A && data[7] == 0x0A
            && data[12] == (byte)'I' && data[13] == (byte)'H' && data[14] == (byte)'D' && data[15] == (byte)'R')
        {
            uint w = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(16, 4));
            uint h = BinaryPrimitives.ReadUInt32BigEndian(data.Slice(20, 4));
            if (w is > 0 and <= 65536 && h is > 0 and <= 65536)
            {
                formatExt = "png";
                width = (int)w;
                height = (int)h;
                return true;
            }
        }

        // WebP: RIFF....WEBP + VP8 / VP8L / VP8X
        if (data.Length >= 24
            && data[0] == (byte)'R' && data[1] == (byte)'I' && data[2] == (byte)'F' && data[3] == (byte)'F'
            && data[8] == (byte)'W' && data[9] == (byte)'E' && data[10] == (byte)'B' && data[11] == (byte)'P')
        {
            ReadOnlySpan<byte> chunk = data.Slice(12, 4);
            if (chunk.SequenceEqual("VP8 "u8) && data.Length >= 30
                && data[23] == 0x9D && data[24] == 0x01 && data[25] == 0x2A)
            {
                width = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(26, 2)) & 0x3FFF;
                height = BinaryPrimitives.ReadUInt16LittleEndian(data.Slice(28, 2)) & 0x3FFF;
                if (width > 0 && height > 0)
                {
                    formatExt = "webp";
                    return true;
                }
            }
            else if (chunk.SequenceEqual("VP8L"u8) && data.Length >= 25 && data[20] == 0x2F)
            {
                uint packed = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(21, 4));
                width = (int)(packed & 0x3FFF) + 1;
                height = (int)((packed >> 14) & 0x3FFF) + 1;
                formatExt = "webp";
                return true;
            }
            else if (chunk.SequenceEqual("VP8X"u8) && data.Length >= 30)
            {
                width = (data[24] | (data[25] << 8) | (data[26] << 16)) + 1;
                height = (data[27] | (data[28] << 8) | (data[29] << 16)) + 1;
                formatExt = "webp";
                return true;
            }
        }

        // JPEG: SOI (FF D8) followed by marker segments up to SOFn.
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            int pos = 2;
            while (pos + 1 < data.Length)
            {
                if (data[pos] != 0xFF)
                {
                    pos++;
                    continue;
                }

                while (pos < data.Length && data[pos] == 0xFF)
                {
                    pos++;
                }

                if (pos >= data.Length)
                {
                    break;
                }

                byte marker = data[pos++];
                if (marker == 0x00 || marker == 0x01 || (marker >= 0xD0 && marker <= 0xD8))
                {
                    continue;
                }

                if (marker == 0xD9 || marker == 0xDA) // EOI or SOS (start of compressed scan data)
                {
                    break;
                }

                if (pos + 1 >= data.Length)
                {
                    break;
                }

                int segLen = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos, 2));
                if (segLen < 2 || pos + segLen > data.Length)
                {
                    break;
                }

                bool isSof = (marker is >= 0xC0 and <= 0xC3)
                    || (marker is >= 0xC5 and <= 0xC7)
                    || (marker is >= 0xC9 and <= 0xCB)
                    || (marker is >= 0xCD and <= 0xCF);
                if (isSof && segLen >= 7)
                {
                    int h = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 3, 2));
                    int w = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(pos + 5, 2));
                    if (w > 0 && h > 0)
                    {
                        formatExt = "jpg";
                        width = w;
                        height = h;
                        return true;
                    }
                }

                pos += segLen;
            }
        }

        return false;
    }

    public static bool IsHigherTierYouTubeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        return url.Contains("/maxres", StringComparison.OrdinalIgnoreCase)
            || url.Contains("/sddefault", StringComparison.OrdinalIgnoreCase)
            || url.Contains("/hq720", StringComparison.OrdinalIgnoreCase)
            || url.Contains("/hqdefault", StringComparison.OrdinalIgnoreCase)
            || url.Contains("/mqdefault", StringComparison.OrdinalIgnoreCase);
    }
}
