using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using Microsoft.Win32.SafeHandles;

namespace FluentYTDL.Core.Toolchain;

/// <summary>
/// Resilient HTTPS downloader for external toolchain binaries and archives.
/// Enforces an explicit GitHub CDN host allowlist across redirects, a per-read
/// stall watchdog, byte-offset <c>Range</c> resume on interrupted transfers,
/// adaptive up to 4-connection segmented transfers for large (&gt;= 32 MiB) files,
/// and throttled smoothed-speed progress callbacks.
/// </summary>
internal sealed partial class ComponentHttpDownloader
{
    public const int DefaultMaxAttempts = 4;
    public const int DefaultMaxConnections = 4;
    public const long DefaultMinMultiSegmentBytes = 32L * 1024 * 1024;
    private const long SegmentSizeBytes = 8L * 1024 * 1024;
    public const int MaxRedirects = 8;
    public static readonly TimeSpan DefaultStallTimeout = TimeSpan.FromSeconds(15);

    private static readonly HashSet<string> AllowedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "github.com",
        "release-assets.githubusercontent.com",
        "objects.githubusercontent.com",
        "codeload.github.com",
    };

    private static readonly TimeSpan ProgressEmitInterval = TimeSpan.FromMilliseconds(150);
    private const int StreamBufferBytes = 64 * 1024;

    private readonly Func<TimeSpan, bool, (HttpClient Client, bool OwnsClient)> _clientFactory;
    private readonly ObservabilityService? _observability;
    private readonly bool _allowLoopbackForTesting;
    private readonly TimeSpan _stallTimeout;
    private readonly int _maxConnections;
    private readonly long _minMultiSegmentBytes;
    private readonly long? _segmentSizeOverride;

    public ComponentHttpDownloader(
        Func<TimeSpan, bool, (HttpClient Client, bool OwnsClient)> clientFactory,
        ObservabilityService? observability = null,
        bool allowLoopbackForTesting = false,
        TimeSpan? stallTimeout = null,
        int maxConnections = DefaultMaxConnections,
        long minMultiSegmentBytes = DefaultMinMultiSegmentBytes,
        long? segmentSizeBytes = null)
    {
        _clientFactory = clientFactory;
        _observability = observability;
        _allowLoopbackForTesting = allowLoopbackForTesting;
        _stallTimeout = stallTimeout is { TotalMilliseconds: > 0 } s ? s : DefaultStallTimeout;
        _maxConnections = Math.Clamp(maxConnections, 1, DefaultMaxConnections);
        _minMultiSegmentBytes = Math.Max(0, minMultiSegmentBytes);
        _segmentSizeOverride = segmentSizeBytes is > 0 ? segmentSizeBytes : null;
    }

    public int MaxConnections => _maxConnections;

    public long MinMultiSegmentBytes => _minMultiSegmentBytes;

    public static bool IsAllowedDownloadUri(Uri uri, bool allowLoopback = false)
    {
        if (allowLoopback && uri.IsLoopback && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return true;
        }

        return uri.Scheme == Uri.UriSchemeHttps && AllowedHosts.Contains(uri.Host);
    }

    public static SocketsHttpHandler CreateOwnedHandler(AppSettings? settings, bool allowAutoRedirect = false)
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = allowAutoRedirect,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15),
        };

        switch (settings?.ProxyMode)
        {
            case ProxyModeKind.Off:
                handler.UseProxy = false;
                break;
            case ProxyModeKind.Http when !string.IsNullOrWhiteSpace(settings.ProxyAddress):
                handler.UseProxy = true;
                handler.Proxy = new WebProxy(NormalizeProxyUri(settings.ProxyAddress, "http"));
                break;
            case ProxyModeKind.Socks5 when !string.IsNullOrWhiteSpace(settings.ProxyAddress):
                handler.UseProxy = true;
                handler.Proxy = new WebProxy(NormalizeProxyUri(settings.ProxyAddress, "socks5"));
                break;
            default:
                handler.UseProxy = true;
                break;
        }

        return handler;
    }

    public async Task<long> DownloadFileAsync(
        ExternalToolKind kind,
        Uri initialUri,
        string destinationPath,
        Action<ToolDownloadProgressPayload>? onProgress = null,
        CancellationToken ct = default)
    {
        if (!IsAllowedDownloadUri(initialUri, _allowLoopbackForTesting))
        {
            throw new InvalidOperationException($"Disallowed component download host: '{initialUri.Host}'.");
        }

        string cleanDest = AppPaths.StripExtendedLengthPrefix(destinationPath);
        string? destDir = Path.GetDirectoryName(cleanDest);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(destDir));
        }

        string partPath = cleanDest + ".part";
        string extPartPath = AppPaths.EnsureExtendedLengthPrefix(partPath);
        string extDestPath = AppPaths.EnsureExtendedLengthPrefix(cleanDest);

        DeleteQuietly(extPartPath);

        (HttpClient http, bool ownsClient) = _clientFactory(TimeSpan.FromMinutes(10), /* allowAutoRedirect */ false);

        Stopwatch totalWatch = Stopwatch.StartNew();
        long? knownTotalBytes = null;
        bool supportsRange = true;
        Uri currentPinnedUri = initialUri;
        long downloaded = 0;
        int usedConnections = 1;
        HttpResponseMessage? reusedInitialResponse = null;

        onProgress?.Invoke(new ToolDownloadProgressPayload(kind, "downloading", 0, null, 0, null));

        try
        {
            try
            {
                bool completedMultiSegment = false;
                if (_maxConnections > 1 && !File.Exists(extPartPath))
                {
                    HttpResponseMessage? probeResp = null;
                    try
                    {
                        (probeResp, currentPinnedUri) = await SendFollowingValidatedRedirectsAsync(
                            http,
                            initialUri,
                            rangeStartBytes: 0,
                            rangeEndBytes: 0,
                            HttpVersion.Version11,
                            ct).ConfigureAwait(false);

                        if (probeResp.StatusCode == HttpStatusCode.PartialContent
                            && TryParseContentRange(probeResp.Content.Headers, out long probeStart, out long? probeTotal)
                            && probeStart == 0
                            && probeTotal is { } totalSize
                            && totalSize >= _minMultiSegmentBytes)
                        {
                            probeResp.Dispose();
                            probeResp = null;

                            try
                            {
                                (downloaded, usedConnections) = await DownloadMultiSegmentAsync(
                                    kind,
                                    initialUri,
                                    currentPinnedUri,
                                    http,
                                    extPartPath,
                                    totalSize,
                                    onProgress,
                                    ct).ConfigureAwait(false);
                                knownTotalBytes = totalSize;
                                completedMultiSegment = true;
                            }
                            catch (MultiSegmentFallbackException ex)
                            {
                                _observability?.Log(
                                    TraceLogLevel.Warning,
                                    "toolchain.download",
                                    $"Segmented download fell back to single stream for {kind}: {ex.Message}");
                                DeleteQuietly(extPartPath);
                                supportsRange = false;
                            }
                        }
                        else if (probeResp.StatusCode == HttpStatusCode.OK)
                        {
                            // Server ignored Range probe; reuse the live 200 OK response to avoid an extra round-trip.
                            supportsRange = probeResp.Headers.AcceptRanges.Any(v =>
                                string.Equals(v, "bytes", StringComparison.OrdinalIgnoreCase));
                            reusedInitialResponse = probeResp;
                            probeResp = null;
                        }
                        else if ((int)probeResp.StatusCode >= 400
                            && (int)probeResp.StatusCode < 500
                            && probeResp.StatusCode != HttpStatusCode.TooManyRequests
                            && probeResp.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)
                        {
                            probeResp.EnsureSuccessStatusCode();
                        }
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (InvalidOperationException)
                    {
                        throw;
                    }
                    catch (Exception ex) when (IsTransientTransferFailure(ex))
                    {
                        _observability?.Log(
                            TraceLogLevel.Warning,
                            "toolchain.download",
                            $"Initial range probe transient error for {kind}; continuing with single stream: {ex.Message}");
                    }
                    finally
                    {
                        probeResp?.Dispose();
                    }
                }

                if (!completedMultiSegment)
                {
                    usedConnections = 1;
                    for (int attempt = 1; attempt <= DefaultMaxAttempts; attempt++)
                    {
                        ct.ThrowIfCancellationRequested();

                        try
                        {
                            if (attempt > 1)
                            {
                                TimeSpan backoff = TimeSpan.FromSeconds(Math.Min(8, Math.Pow(2, attempt - 2)))
                                    + TimeSpan.FromMilliseconds(Random.Shared.Next(80, 260));
                                await Task.Delay(backoff, ct).ConfigureAwait(false);
                            }

                            long existingBytes = File.Exists(extPartPath) ? new FileInfo(extPartPath).Length : 0;
                            bool requestingRange = existingBytes > 0 && supportsRange;

                            HttpResponseMessage? resp = null;
                            try
                            {
                                if (reusedInitialResponse is not null)
                                {
                                    resp = reusedInitialResponse;
                                    reusedInitialResponse = null;
                                }
                                else
                                {
                                    try
                                    {
                                        (resp, currentPinnedUri) = await SendFollowingValidatedRedirectsAsync(
                                            http,
                                            requestingRange ? currentPinnedUri : initialUri,
                                            requestingRange ? existingBytes : null,
                                            rangeEndBytes: null,
                                            version: null,
                                            ct).ConfigureAwait(false);
                                    }
                                    catch (HttpRequestException) when (!ReferenceEquals(currentPinnedUri, initialUri))
                                    {
                                        // Signed CDN URL may have expired across retries; re-resolve from initialUri.
                                        (resp, currentPinnedUri) = await SendFollowingValidatedRedirectsAsync(
                                            http,
                                            initialUri,
                                            existingBytes > 0 && supportsRange ? existingBytes : null,
                                            rangeEndBytes: null,
                                            version: null,
                                            ct).ConfigureAwait(false);
                                    }

                                    if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                                        && !ReferenceEquals(currentPinnedUri, initialUri))
                                    {
                                        // Retry once directly from initialUri in case CDN token expired.
                                        resp.Dispose();
                                        resp = null;
                                        (resp, currentPinnedUri) = await SendFollowingValidatedRedirectsAsync(
                                            http,
                                            initialUri,
                                            existingBytes > 0 && supportsRange ? existingBytes : null,
                                            rangeEndBytes: null,
                                            version: null,
                                            ct).ConfigureAwait(false);
                                    }
                                }

                                if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
                                {
                                    if (TryParseContentRangeTotal(resp.Content.Headers, out long crTotal)
                                        && crTotal > 0
                                        && existingBytes == crTotal)
                                    {
                                        downloaded = crTotal;
                                        knownTotalBytes = crTotal;
                                        break;
                                    }

                                    DeleteQuietly(extPartPath);
                                    existingBytes = 0;
                                    supportsRange = false;
                                    throw new IOException("Server rejected byte range (416); restarting from 0.");
                                }

                                if ((int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests)
                                {
                                    throw new HttpRequestException($"Upstream returned HTTP {(int)resp.StatusCode}.", null, resp.StatusCode);
                                }

                                resp.EnsureSuccessStatusCode();

                                supportsRange = resp.Headers.AcceptRanges.Any(v =>
                                    string.Equals(v, "bytes", StringComparison.OrdinalIgnoreCase));

                                FileMode fileMode;
                                long resumeOffset = 0;

                                if (resp.StatusCode == HttpStatusCode.PartialContent && requestingRange)
                                {
                                    supportsRange = true;
                                    if (!TryParseContentRange(resp.Content.Headers, out long rangeStart, out long? rangeTotal)
                                        || rangeStart != existingBytes)
                                    {
                                        DeleteQuietly(extPartPath);
                                        existingBytes = 0;
                                        throw new IOException($"Unexpected Content-Range start on resume (expected {existingBytes}).");
                                    }

                                    resumeOffset = rangeStart;
                                    if (rangeTotal is > 0)
                                    {
                                        knownTotalBytes = rangeTotal.Value;
                                    }
                                    else if (resp.Content.Headers.ContentLength is { } segLen)
                                    {
                                        knownTotalBytes = resumeOffset + segLen;
                                    }

                                    fileMode = FileMode.Open;
                                }
                                else
                                {
                                    resumeOffset = 0;
                                    knownTotalBytes = resp.Content.Headers.ContentLength;
                                    fileMode = FileMode.Create;
                                }

                                if (attempt == 1)
                                {
                                    _observability?.Log(
                                        TraceLogLevel.Info,
                                        "toolchain.download",
                                        $"Downloading {kind} from {currentPinnedUri.Host} (connections=1, totalBytes={knownTotalBytes?.ToString(CultureInfo.InvariantCulture) ?? "unknown"})");
                                }
                                else
                                {
                                    _observability?.Log(
                                        TraceLogLevel.Warning,
                                        "toolchain.download",
                                        $"Retrying {kind} download attempt {attempt}/{DefaultMaxAttempts} from offset {resumeOffset} (connections=1)");
                                }

                                downloaded = resumeOffset;
                                var speedTracker = new RollingSpeedEstimator();
                                long lastEmitTicks = 0;

                                await using (var fs = new FileStream(
                                    extPartPath,
                                    fileMode,
                                    FileAccess.Write,
                                    FileShare.None,
                                    StreamBufferBytes,
                                    useAsync: true))
                                {
                                    if (resumeOffset > 0)
                                    {
                                        fs.Seek(resumeOffset, SeekOrigin.Begin);
                                    }

                                    await using Stream netStream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                                    byte[] buffer = new byte[StreamBufferBytes];

                                    while (true)
                                    {
                                        int read;
                                        using (var stallCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                                        {
                                            stallCts.CancelAfter(_stallTimeout);
                                            try
                                            {
                                                read = await netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), stallCts.Token).ConfigureAwait(false);
                                            }
                                            catch (OperationCanceledException) when (!ct.IsCancellationRequested && stallCts.IsCancellationRequested)
                                            {
                                                throw new TimeoutException($"Download stalled: no bytes received for {(int)_stallTimeout.TotalSeconds}s.");
                                            }
                                        }

                                        if (read == 0)
                                        {
                                            break;
                                        }

                                        await fs.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                                        downloaded += read;
                                        double? speedBps = speedTracker.Record(read);

                                        long nowTicks = Stopwatch.GetTimestamp();
                                        if (onProgress is not null
                                            && (lastEmitTicks == 0 || (nowTicks - lastEmitTicks) * 1000.0 / Stopwatch.Frequency >= ProgressEmitInterval.TotalMilliseconds))
                                        {
                                            lastEmitTicks = nowTicks;
                                            double? ratio = knownTotalBytes is > 0
                                                ? Math.Clamp((double)downloaded / knownTotalBytes.Value, 0.0, 1.0)
                                                : null;
                                            onProgress(new ToolDownloadProgressPayload(
                                                kind,
                                                "downloading",
                                                downloaded,
                                                knownTotalBytes,
                                                ratio,
                                                speedBps));
                                        }
                                    }

                                    await fs.FlushAsync(ct).ConfigureAwait(false);
                                }

                                if (knownTotalBytes is > 0 && downloaded != knownTotalBytes.Value)
                                {
                                    throw new IOException($"Truncated response: received {downloaded} of {knownTotalBytes.Value} bytes.");
                                }

                                break;
                            }
                            finally
                            {
                                resp?.Dispose();
                            }
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex) when (attempt < DefaultMaxAttempts && IsTransientTransferFailure(ex))
                        {
                            _observability?.Log(
                                TraceLogLevel.Warning,
                                "toolchain.download",
                                $"Transient download error for {kind} on attempt {attempt}: {ex.Message}");
                        }
                    }
                }

                File.Move(extPartPath, extDestPath, overwrite: true);

                totalWatch.Stop();
                double avgBps = totalWatch.Elapsed.TotalSeconds > 0.01 ? downloaded / totalWatch.Elapsed.TotalSeconds : downloaded;
                onProgress?.Invoke(new ToolDownloadProgressPayload(
                    kind,
                    "downloading",
                    downloaded,
                    knownTotalBytes ?? downloaded,
                    1.0,
                    avgBps));

                _observability?.Log(
                    TraceLogLevel.Info,
                    "toolchain.download",
                    $"Downloaded {kind} ({downloaded} bytes in {totalWatch.ElapsedMilliseconds} ms, {avgBps / 1_000_000.0:F2} MB/s, connections={usedConnections})");

                return downloaded;
            }
            finally
            {
                reusedInitialResponse?.Dispose();
                if (ownsClient)
                {
                    http.Dispose();
                }
            }
        }
        catch
        {
            DeleteQuietly(extPartPath);
            DeleteQuietly(extDestPath);
            throw;
        }
    }

    private async Task<(long DownloadedBytes, int ConnectionsUsed)> DownloadMultiSegmentAsync(
        ExternalToolKind kind,
        Uri initialUri,
        Uri initialPinnedUri,
        HttpClient http,
        string extPartPath,
        long totalBytes,
        Action<ToolDownloadProgressPayload>? onProgress,
        CancellationToken ct)
    {
        long sliceSize = _segmentSizeOverride ?? Math.Min(
            SegmentSizeBytes,
            Math.Max(64L * 1024, (totalBytes + _maxConnections - 1) / _maxConnections));

        var slices = new ConcurrentQueue<(long Start, long End)>();
        for (long offset = 0; offset < totalBytes; offset += sliceSize)
        {
            long end = Math.Min(totalBytes - 1, offset + sliceSize - 1);
            slices.Enqueue((offset, end));
        }

        int workerCount = Math.Min(_maxConnections, slices.Count);
        _observability?.Log(
            TraceLogLevel.Info,
            "toolchain.download",
            $"Downloading {kind} from {initialPinnedUri.Host} (connections={workerCount}, totalBytes={totalBytes}, slices={slices.Count})");

        long downloaded = 0;
        var speedTracker = new RollingSpeedEstimator();
        object emitLock = new();
        long lastEmitTicks = 0;
        Uri sharedPinnedUri = initialPinnedUri;
        using var uriGate = new SemaphoreSlim(1, 1);
        using var workerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? primaryFailure = null;

        using SafeFileHandle fileHandle = File.OpenHandle(
            extPartPath,
            FileMode.Create,
            FileAccess.ReadWrite,
            FileShare.None,
            FileOptions.Asynchronous);
        RandomAccess.SetLength(fileHandle, totalBytes);

        async Task RunWorkerAsync()
        {
            CancellationToken workerCt = workerCts.Token;
            byte[] buffer = new byte[StreamBufferBytes];

            while (slices.TryDequeue(out (long Start, long End) slice))
            {
                long nextOffset = slice.Start;
                for (int attempt = 1; ; attempt++)
                {
                    workerCt.ThrowIfCancellationRequested();
                    if (attempt > 1)
                    {
                        TimeSpan backoff = TimeSpan.FromMilliseconds(Math.Min(4000, 250 * Math.Pow(2, attempt - 2)))
                            + TimeSpan.FromMilliseconds(Random.Shared.Next(40, 180));
                        await Task.Delay(backoff, workerCt).ConfigureAwait(false);
                    }

                    Uri targetUri;
                    await uriGate.WaitAsync(workerCt).ConfigureAwait(false);
                    try
                    {
                        targetUri = sharedPinnedUri;
                    }
                    finally
                    {
                        uriGate.Release();
                    }

                    HttpResponseMessage? resp = null;
                    try
                    {
                        Uri resolvedUri;
                        (resp, resolvedUri) = await SendFollowingValidatedRedirectsAsync(
                            http,
                            targetUri,
                            nextOffset,
                            slice.End,
                            HttpVersion.Version11,
                            workerCt).ConfigureAwait(false);

                        if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound
                            && !ReferenceEquals(targetUri, initialUri))
                        {
                            resp.Dispose();
                            resp = null;
                            (resp, resolvedUri) = await SendFollowingValidatedRedirectsAsync(
                                http,
                                initialUri,
                                nextOffset,
                                slice.End,
                                HttpVersion.Version11,
                                workerCt).ConfigureAwait(false);

                            await uriGate.WaitAsync(workerCt).ConfigureAwait(false);
                            try { sharedPinnedUri = resolvedUri; }
                            finally { uriGate.Release(); }
                        }

                        if (resp.StatusCode == HttpStatusCode.OK)
                        {
                            throw new MultiSegmentFallbackException("Server returned 200 OK instead of 206 Partial Content for range slice.");
                        }

                        if ((int)resp.StatusCode >= 500 || resp.StatusCode == HttpStatusCode.TooManyRequests)
                        {
                            throw new HttpRequestException($"Upstream returned HTTP {(int)resp.StatusCode} for range slice.", null, resp.StatusCode);
                        }

                        if (resp.StatusCode != HttpStatusCode.PartialContent)
                        {
                            resp.EnsureSuccessStatusCode();
                            throw new MultiSegmentFallbackException($"Unexpected HTTP {(int)resp.StatusCode} for range slice.");
                        }

                        if (!TryParseContentRange(resp.Content.Headers, out long rangeStart, out _)
                            || rangeStart != nextOffset)
                        {
                            throw new MultiSegmentFallbackException($"Content-Range mismatch on slice (expected {nextOffset}, got {rangeStart}).");
                        }

                        await using Stream netStream = await resp.Content.ReadAsStreamAsync(workerCt).ConfigureAwait(false);

                        while (nextOffset <= slice.End)
                        {
                            int read;
                            using (var stallCts = CancellationTokenSource.CreateLinkedTokenSource(workerCt))
                            {
                                stallCts.CancelAfter(_stallTimeout);
                                try
                                {
                                    read = await netStream.ReadAsync(buffer.AsMemory(0, buffer.Length), stallCts.Token).ConfigureAwait(false);
                                }
                                catch (OperationCanceledException) when (!workerCt.IsCancellationRequested && stallCts.IsCancellationRequested)
                                {
                                    throw new TimeoutException($"Segment stalled at offset {nextOffset} for {(int)_stallTimeout.TotalSeconds}s.");
                                }
                            }

                            if (read == 0)
                            {
                                if (nextOffset <= slice.End)
                                {
                                    throw new IOException($"Segment stream ended early at {nextOffset}/{slice.End}.");
                                }
                                break;
                            }

                            int toWrite = (int)Math.Min(read, slice.End - nextOffset + 1);
                            await RandomAccess.WriteAsync(fileHandle, buffer.AsMemory(0, toWrite), nextOffset, workerCt).ConfigureAwait(false);
                            nextOffset += toWrite;

                            long totalNow = Interlocked.Add(ref downloaded, toWrite);
                            double? speedBps = speedTracker.Record(toWrite);

                            if (onProgress is not null)
                            {
                                long nowTicks = Stopwatch.GetTimestamp();
                                bool shouldEmit = false;
                                lock (emitLock)
                                {
                                    if (lastEmitTicks == 0
                                        || (nowTicks - lastEmitTicks) * 1000.0 / Stopwatch.Frequency >= ProgressEmitInterval.TotalMilliseconds)
                                    {
                                        lastEmitTicks = nowTicks;
                                        shouldEmit = true;
                                    }
                                }

                                if (shouldEmit)
                                {
                                    onProgress(new ToolDownloadProgressPayload(
                                        kind,
                                        "downloading",
                                        totalNow,
                                        totalBytes,
                                        Math.Clamp((double)totalNow / totalBytes, 0.0, 1.0),
                                        speedBps));
                                }
                            }
                        }

                        break;
                    }
                    catch (MultiSegmentFallbackException ex)
                    {
                        Interlocked.CompareExchange(ref primaryFailure, ex, null);
                        await workerCts.CancelAsync().ConfigureAwait(false);
                        throw;
                    }
                    catch (OperationCanceledException) when (workerCt.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex) when (attempt < DefaultMaxAttempts && IsTransientTransferFailure(ex))
                    {
                        _observability?.Log(
                            TraceLogLevel.Warning,
                            "toolchain.download",
                            $"Retrying {kind} slice [{slice.Start}-{slice.End}] attempt {attempt}/{DefaultMaxAttempts} from offset {nextOffset}: {ex.Message}");
                    }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref primaryFailure, ex, null);
                        await workerCts.CancelAsync().ConfigureAwait(false);
                        throw;
                    }
                    finally
                    {
                        resp?.Dispose();
                    }
                }
            }
        }

        Task[] workers = Enumerable.Range(0, workerCount).Select(_ => RunWorkerAsync()).ToArray();
        try
        {
            await Task.WhenAll(workers).ConfigureAwait(false);
        }
        catch
        {
            if (primaryFailure is not null)
            {
                throw primaryFailure;
            }
            throw;
        }

        RandomAccess.FlushToDisk(fileHandle);
        if (downloaded != totalBytes)
        {
            throw new IOException($"Segmented transfer mismatch: wrote {downloaded} of {totalBytes} bytes.");
        }

        return (downloaded, workerCount);
    }

    private async Task<(HttpResponseMessage Response, Uri FinalUri)> SendFollowingValidatedRedirectsAsync(
        HttpClient http,
        Uri startUri,
        long? rangeStartBytes,
        long? rangeEndBytes,
        Version? version,
        CancellationToken ct)
    {
        Uri currentUri = startUri;
        for (int hop = 0; hop <= MaxRedirects; hop++)
        {
            if (!IsAllowedDownloadUri(currentUri, _allowLoopbackForTesting))
            {
                throw new InvalidOperationException($"Blocked redirect to disallowed host: '{currentUri.Host}'.");
            }

            using var req = new HttpRequestMessage(HttpMethod.Get, currentUri);
            if (version is not null)
            {
                req.Version = version;
                req.VersionPolicy = HttpVersionPolicy.RequestVersionOrLower;
            }

            if (rangeStartBytes is { } start)
            {
                req.Headers.Range = rangeEndBytes is { } end
                    ? new RangeHeaderValue(start, end)
                    : new RangeHeaderValue(start, null);
            }

            HttpResponseMessage resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (IsRedirect(resp.StatusCode) && resp.Headers.Location is { } location)
            {
                Uri nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);
                resp.Dispose();
                if (!IsAllowedDownloadUri(nextUri, _allowLoopbackForTesting))
                {
                    throw new InvalidOperationException($"Blocked redirect to disallowed host: '{nextUri.Host}'.");
                }

                currentUri = nextUri;
                continue;
            }

            return (resp, currentUri);
        }

        throw new HttpRequestException($"Exceeded maximum redirect limit ({MaxRedirects}) for {startUri}.");
    }

    private static bool IsRedirect(HttpStatusCode code) =>
        code is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static bool IsTransientTransferFailure(Exception ex) =>
        ex is IOException or HttpRequestException or TimeoutException or TaskCanceledException;

    private static bool TryParseContentRange(HttpContentHeaders headers, out long start, out long? total)
    {
        start = 0;
        total = null;
        if (headers.ContentRange is { HasRange: true, From: not null } cr)
        {
            start = cr.From.Value;
            total = cr.Length;
            return true;
        }

        if (headers.TryGetValues("Content-Range", out IEnumerable<string>? rawValues))
        {
            string? raw = rawValues.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(raw))
            {
                Match m = ContentRangeRegex().Match(raw);
                if (m.Success && long.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out start))
                {
                    if (long.TryParse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture, out long len))
                    {
                        total = len;
                    }

                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryParseContentRangeTotal(HttpContentHeaders headers, out long total)
    {
        total = 0;
        if (headers.ContentRange is { Length: not null } cr)
        {
            total = cr.Length.Value;
            return true;
        }

        return false;
    }

    private static Uri NormalizeProxyUri(string raw, string defaultScheme)
    {
        string trimmed = raw.Trim();
        if (!trimmed.Contains("://", StringComparison.Ordinal))
        {
            trimmed = $"{defaultScheme}://{trimmed}";
        }

        return new Uri(trimmed, UriKind.Absolute);
    }

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best effort cleanup of temp files.
        }
    }

    [GeneratedRegex(@"bytes\s+(\d+)-(\d+)/(\d+|\*)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ContentRangeRegex();

    private sealed class MultiSegmentFallbackException(string message) : Exception(message);

    private sealed class RollingSpeedEstimator
    {
        private readonly object _gate = new();
        private readonly Queue<(long TimestampTicks, long Bytes)> _samples = new();
        private long _windowBytes;

        public double? Record(int chunkBytes)
        {
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                _samples.Enqueue((now, chunkBytes));
                _windowBytes += chunkBytes;

                long windowTicks = (long)(Stopwatch.Frequency * 1.2);
                while (_samples.Count > 1 && now - _samples.Peek().TimestampTicks > windowTicks)
                {
                    _windowBytes -= _samples.Dequeue().Bytes;
                }

                if (_samples.Count == 0)
                {
                    return null;
                }

                double elapsedSec = (now - _samples.Peek().TimestampTicks) / (double)Stopwatch.Frequency;
                if (elapsedSec < 0.08)
                {
                    return null;
                }

                return _windowBytes / elapsedSec;
            }
        }
    }
}
