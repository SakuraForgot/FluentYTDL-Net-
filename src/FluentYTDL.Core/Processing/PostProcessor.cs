using System.Text;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Media;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

public sealed record MediaMetadataPayload(
    string? Title,
    string? Artist,
    string? Album,
    string? AlbumArtist,
    string? Description,
    string? SourceUrl,
    string? VideoId,
    DateTimeOffset? UploadDateUtc = null);

public sealed record PostProcessOutcome(
    IReadOnlyList<StagedArtifactCandidate> FinalCandidates,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Executes single-owner post-processing steps defined by <see cref="ExecutionPlan.PostProcessSteps"/>:
/// EBU R128 loudness normalization, lossless MP4 <c>AtomicParsley --output</c> / MKV <c>FFmpeg ;FFMETADATA1</c> /
/// pure-audio <c>ATL.NET</c>, >=5KB thumbnail validation, proxy-aware direct cover acquisition + FFmpeg format
/// conversion, and subtitle embedding verification/cleanup.
/// </summary>
public sealed class PostProcessor
{
    public const int MinValidCoverBytes = 5 * 1024;
    private static readonly UTF8Encoding Utf8Strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly HashSet<string> PureAudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".opus", ".ogg", ".oga", ".wav", ".aac"
    };

    private readonly AppPaths _paths;
    private readonly ToolchainManager _toolchain;
    private readonly MediaInspector _inspector;
    private readonly HttpClient? _injectedHttpClient;
    private readonly SettingsService? _settings;

    public PostProcessor(
        AppPaths paths,
        ToolchainManager toolchain,
        MediaInspector inspector,
        HttpClient? httpClient = null,
        SettingsService? settings = null)
    {
        _paths = paths;
        _toolchain = toolchain;
        _inspector = inspector;
        _injectedHttpClient = httpClient;
        _settings = settings;
    }

    public async Task<PostProcessOutcome> ExecuteAsync(
        ExecutionPlan plan,
        StagingTransaction staging,
        IReadOnlyList<StagedArtifactCandidate> initialCandidates,
        MediaMetadataPayload metadata,
        CancellationToken ct = default,
        IReadOnlyList<ThumbnailCandidate>? fallbackThumbnails = null,
        string? filenameTemplate = null,
        bool allowCandidateFallback = true,
        Action<FluentYTDL.Contracts.Tasks.TaskPostProcessKind>? onStep = null)
    {
        List<StagedArtifactCandidate> working = initialCandidates.ToList();
        List<string> warnings = [];
        metadata = metadata with { SourceUrl = SourceUrlTag.Clean(metadata.SourceUrl) };

        // 1. Direct cover download fast path (CoverOnly / direct fetch without video download).
        if (plan.Cover.FetchSelectedCandidateDirectly && !string.IsNullOrWhiteSpace(plan.Cover.CandidateUrl))
        {
            StagedArtifactCandidate? cover = await DownloadDirectCoverAsync(
                plan,
                fallbackThumbnails,
                allowCandidateFallback,
                staging,
                metadata,
                filenameTemplate,
                warnings,
                ct).ConfigureAwait(false);
            if (cover is not null)
            {
                working.Add(cover);
            }
        }

        // Validate any downloaded thumbnail satisfies >= 5 KB (rejects 120x90 fake placeholders).
        for (int i = working.Count - 1; i >= 0; i--)
        {
            if (working[i].Kind == FluentYTDL.Contracts.Tasks.ArtifactKind.Thumbnail && working[i].SizeBytes < MinValidCoverBytes)
            {
                warnings.Add($"cover_below_5kb_rejected:{working[i].SizeBytes}");
                TryDelete(working[i].StagedPath);
                working.RemoveAt(i);
            }
        }

        StagedArtifactCandidate? primary = working
            .Where(c => c.Kind == FluentYTDL.Contracts.Tasks.ArtifactKind.PrimaryMedia)
            .OrderByDescending(c => c.SizeBytes)
            .FirstOrDefault();

        StagedArtifactCandidate? stagedCover = working
            .Where(c => c.Kind == FluentYTDL.Contracts.Tasks.ArtifactKind.Thumbnail)
            .OrderByDescending(c => c.SizeBytes)
            .FirstOrDefault();

        FluentYTDL.Contracts.Tasks.TaskPostProcessKind embedKind = plan.Cover.Embed && stagedCover is not null
            ? FluentYTDL.Contracts.Tasks.TaskPostProcessKind.EmbeddingThumbnail
            : FluentYTDL.Contracts.Tasks.TaskPostProcessKind.EmbeddingMetadata;

        foreach (PostProcessStepPlan step in plan.PostProcessSteps)
        {
            ct.ThrowIfCancellationRequested();
            if (primary is null)
            {
                break;
            }

            switch (step.Owner)
            {
                case ActionOwner.AppFfmpegLoudnorm:
                    onStep?.Invoke(FluentYTDL.Contracts.Tasks.TaskPostProcessKind.NormalizingAudio);
                    primary = await RunLoudnormAsync(primary, plan.CliSpec, staging, warnings, ct).ConfigureAwait(false);
                    ReplacePrimary(working, primary);
                    break;

                case ActionOwner.AppAtomicParsley:
                    if (plan.DeliveryMode != DeliveryMode.CoverOnly && plan.DeliveryMode != DeliveryMode.SubtitleOnly)
                    {
                        onStep?.Invoke(embedKind);
                        primary = await WriteMp4WithAtomicParsleyAsync(
                            primary,
                            stagedCover?.StagedPath,
                            plan.Cover.Embed,
                            metadata,
                            staging,
                            warnings,
                            ct).ConfigureAwait(false);
                        ReplacePrimary(working, primary);
                    }

                    break;

                case ActionOwner.AppFfmpegMetadata:
                    onStep?.Invoke(embedKind);
                    primary = await WriteMatroskaWithFfmpegAsync(
                        primary,
                        stagedCover?.StagedPath,
                        plan.Cover.Embed,
                        metadata,
                        staging,
                        warnings,
                        ct).ConfigureAwait(false);
                    ReplacePrimary(working, primary);
                    break;

                case ActionOwner.AppAtlNet:
                    if (PureAudioExtensions.Contains(primary.TargetExtension))
                    {
                        onStep?.Invoke(embedKind);
                        await WriteAudioTagsWithAtlAsync(
                            primary.StagedPath,
                            plan.Cover.Embed ? stagedCover?.StagedPath : null,
                            metadata,
                            warnings,
                            ct).ConfigureAwait(false);
                    }
                    else if (step.StepKey == "embed_cover_and_metadata"
                        && primary.TargetExtension.Equals(".m4a", StringComparison.OrdinalIgnoreCase))
                    {
                        // Original audio downloaded without parsing first: the plan could not know it would be M4A.
                        onStep?.Invoke(embedKind);
                        primary = await WriteMp4WithAtomicParsleyAsync(
                            primary,
                            stagedCover?.StagedPath,
                            plan.Cover.Embed,
                            metadata,
                            staging,
                            warnings,
                            ct).ConfigureAwait(false);
                        ReplacePrimary(working, primary);
                    }

                    break;
            }
        }

        // 2. Clean external cover if Cover.Embed=true and SaveExternal=false.
        if (plan.Cover.Embed && !plan.Cover.SaveExternal && plan.DeliveryMode != DeliveryMode.CoverOnly)
        {
            for (int i = working.Count - 1; i >= 0; i--)
            {
                if (working[i].Kind == FluentYTDL.Contracts.Tasks.ArtifactKind.Thumbnail)
                {
                    TryDelete(working[i].StagedPath);
                    working.RemoveAt(i);
                }
            }
        }

        // 3. Orthogonal subtitle verification & embed cleanup (never use nonexistent --keep-subs!).
        if (plan.Subtitles.Enabled && plan.Subtitles.Embed && !plan.Subtitles.KeepExternal && primary is not null)
        {
            bool embedConfirmed = await ConfirmEmbeddedSubtitleStreamAsync(primary.StagedPath, ct).ConfigureAwait(false);
            if (embedConfirmed)
            {
                for (int i = working.Count - 1; i >= 0; i--)
                {
                    if (working[i].Kind == FluentYTDL.Contracts.Tasks.ArtifactKind.Subtitle)
                    {
                        TryDelete(working[i].StagedPath);
                        working.RemoveAt(i);
                    }
                }
            }
            else
            {
                warnings.Add("subtitle_embed_unconfirmed_kept_external");
            }
        }

        // 4. Validate kept external subtitle files (non-empty, valid UTF-8, SRT contains '-->').
        foreach (StagedArtifactCandidate sub in working.Where(w => w.Kind == FluentYTDL.Contracts.Tasks.ArtifactKind.Subtitle))
        {
            if (!ValidateSubtitleFile(sub.StagedPath))
            {
                warnings.Add($"subtitle_validation_warning:{Path.GetFileName(sub.StagedPath)}");
            }
        }

        return new PostProcessOutcome(working, warnings);
    }

    public static bool ValidateSubtitleFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length == 0)
            {
                return false;
            }

            byte[] bytes = File.ReadAllBytes(path);
            string decoded = Utf8Strict.GetString(bytes);
            if (info.Extension.Equals(".srt", StringComparison.OrdinalIgnoreCase))
            {
                return decoded.Contains("-->", StringComparison.Ordinal);
            }

            return !string.IsNullOrWhiteSpace(decoded);
        }
        catch
        {
            return false;
        }
    }

    private async Task<StagedArtifactCandidate?> DownloadDirectCoverAsync(
        ExecutionPlan plan,
        IReadOnlyList<ThumbnailCandidate>? fallbackThumbnails,
        bool allowCandidateFallback,
        StagingTransaction staging,
        MediaMetadataPayload metadata,
        string? filenameTemplate,
        List<string> warnings,
        CancellationToken ct)
    {
        List<string> candidateUrls = [];
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);

        if (!string.IsNullOrWhiteSpace(plan.Cover.CandidateUrl) && seen.Add(plan.Cover.CandidateUrl))
        {
            candidateUrls.Add(plan.Cover.CandidateUrl);
        }

        if (allowCandidateFallback && fallbackThumbnails is { Count: > 0 })
        {
            foreach (ThumbnailCandidate cand in CanonicalMediaMapper.SortThumbnails(fallbackThumbnails))
            {
                if (cand.ProbeState is ThumbnailProbeState.NotFound or ThumbnailProbeState.PlaceholderTooSmall)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(cand.Url) && seen.Add(cand.Url))
                {
                    candidateUrls.Add(cand.Url);
                }
            }
        }

        HttpMessageHandler? ownedHandler = _injectedHttpClient is null
            ? ComponentHttpDownloader.CreateOwnedHandler(_settings?.GetSnapshot(), allowAutoRedirect: true)
            : null;

        try
        {
            using HttpClient? ownedClient = ownedHandler is not null
                ? new HttpClient(ownedHandler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(25) }
                : null;
            HttpClient client = _injectedHttpClient ?? ownedClient!;

            string? lastFailure = null;
            foreach (string url in candidateUrls)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    using var req = new HttpRequestMessage(HttpMethod.Get, url);
                    req.Headers.UserAgent.ParseAdd(ThumbnailProber.BrowserUserAgent);

                    using HttpResponseMessage resp = await client.SendAsync(req, ct).ConfigureAwait(false);
                    if (!resp.IsSuccessStatusCode)
                    {
                        lastFailure = $"http_{(int)resp.StatusCode}";
                        continue;
                    }

                    byte[] bytes = await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
                    if (bytes.Length < MinValidCoverBytes)
                    {
                        lastFailure = $"cover_below_5kb_rejected:{bytes.Length}";
                        continue;
                    }

                    string actualExt = ResolveDownloadedImageExt(bytes, url);
                    if (ThumbnailProber.TryInspectImageHeader(bytes, out string headerExt, out int imgW, out int imgH))
                    {
                        actualExt = headerExt;
                        if (imgW == 120 && imgH == 90 && ThumbnailProber.IsHigherTierYouTubeUrl(url))
                        {
                            lastFailure = "youtube_placeholder_120x90";
                            continue;
                        }
                    }

                    string targetExt = ResolveTargetCoverExt(
                        plan.Cover.OutputFormat,
                        actualExt,
                        forEmbed: plan.Cover.Embed && plan.DeliveryMode != DeliveryMode.CoverOnly);

                    string stem = plan.DeliveryMode == DeliveryMode.CoverOnly
                        ? FormatCoverStem(filenameTemplate, metadata)
                        : "cover";
                    string destPath = Path.Combine(staging.PayloadDir, $"{stem}.{targetExt}");

                    if (!string.Equals(actualExt, targetExt, StringComparison.OrdinalIgnoreCase))
                    {
                        bool converted = await TryConvertCoverWithFfmpegAsync(
                            bytes,
                            actualExt,
                            targetExt,
                            staging.WorkDir,
                            destPath,
                            warnings,
                            ct).ConfigureAwait(false);
                        if (!converted)
                        {
                            targetExt = actualExt;
                            destPath = Path.Combine(staging.PayloadDir, $"{stem}.{targetExt}");
                            await File.WriteAllBytesAsync(destPath, bytes, ct).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        await File.WriteAllBytesAsync(destPath, bytes, ct).ConfigureAwait(false);
                    }

                    long finalBytes = new FileInfo(destPath).Length;
                    return new StagedArtifactCandidate(
                        FluentYTDL.Contracts.Tasks.ArtifactKind.Thumbnail,
                        destPath,
                        $".{targetExt}",
                        finalBytes);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    lastFailure = ex.Message;
                }
            }

            if (!string.IsNullOrWhiteSpace(lastFailure))
            {
                warnings.Add($"direct_cover_failed:{lastFailure}");
            }

            return null;
        }
        finally
        {
            if (_injectedHttpClient is null && ownedHandler is not null)
            {
                ownedHandler.Dispose();
            }
        }
    }

    private static string ResolveDownloadedImageExt(byte[] bytes, string url)
    {
        if (ThumbnailProber.TryDetectImageMagic(bytes, out string magicExt))
        {
            return magicExt;
        }

        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
        {
            string ext = Path.GetExtension(uri.AbsolutePath).TrimStart('.').ToLowerInvariant();
            if (ext is "png" or "webp" or "jpg" or "jpeg")
            {
                return ext == "jpeg" ? "jpg" : ext;
            }
        }

        return "jpg";
    }

    private static string ResolveTargetCoverExt(CoverOutputFormat format, string actualExt, bool forEmbed)
    {
        if (format == CoverOutputFormat.Original)
        {
            if (forEmbed && string.Equals(actualExt, "webp", StringComparison.OrdinalIgnoreCase))
            {
                return "jpg";
            }

            return actualExt;
        }

        return format switch
        {
            CoverOutputFormat.Png => "png",
            CoverOutputFormat.Webp => "webp",
            _ => "jpg",
        };
    }

    private async Task<bool> TryConvertCoverWithFfmpegAsync(
        byte[] sourceBytes,
        string sourceExt,
        string targetExt,
        string workDir,
        string destinationPath,
        List<string> warnings,
        CancellationToken ct)
    {
        string ffmpeg = _toolchain.GetFfmpegPath();
        if (!File.Exists(ffmpeg))
        {
            warnings.Add($"cover_convert_failed_kept_original:ffmpeg_missing_{sourceExt}");
            return false;
        }

        string rawPath = Path.Combine(workDir, $"raw_cover_{Guid.NewGuid():N}.{sourceExt}");
        string outPath = Path.Combine(workDir, $"conv_cover_{Guid.NewGuid():N}.{targetExt}");
        try
        {
            await File.WriteAllBytesAsync(rawPath, sourceBytes, ct).ConfigureAwait(false);
            List<string> args = ["-y", "-hide_banner", "-loglevel", "error", "-i", rawPath, "-frames:v", "1"];
            if (string.Equals(targetExt, "jpg", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-q:v");
                args.Add("2");
            }
            else if (string.Equals(targetExt, "webp", StringComparison.OrdinalIgnoreCase))
            {
                args.Add("-quality");
                args.Add("95");
            }

            args.Add(outPath);

            ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(
                ffmpeg,
                args,
                workDir,
                _paths,
                ct: ct).ConfigureAwait(false);

            if (res.ExitCode != 0 || !File.Exists(outPath) || new FileInfo(outPath).Length == 0)
            {
                warnings.Add($"cover_convert_failed_kept_original:{sourceExt}");
                return false;
            }

            string? parent = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            File.Move(outPath, destinationPath, overwrite: true);
            return true;
        }
        finally
        {
            TryDelete(rawPath);
            TryDelete(outPath);
        }
    }

    public static string FormatCoverStem(string? filenameTemplate, MediaMetadataPayload metadata)
    {
        string tpl = string.IsNullOrWhiteSpace(filenameTemplate)
            ? "%(title)s [%(id)s].%(ext)s"
            : filenameTemplate.Trim();

        tpl = tpl
            .Replace(".%(ext)s", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("%(ext)s", string.Empty, StringComparison.OrdinalIgnoreCase);

        string title = !string.IsNullOrWhiteSpace(metadata.Title)
            ? metadata.Title.Trim()
            : (!string.IsNullOrWhiteSpace(metadata.VideoId) ? metadata.VideoId.Trim() : "cover");
        string uploader = !string.IsNullOrWhiteSpace(metadata.Artist) ? metadata.Artist.Trim() : "unknown";
        string videoId = !string.IsNullOrWhiteSpace(metadata.VideoId) ? metadata.VideoId.Trim() : "unknown";
        string uploadDate = metadata.UploadDateUtc?.ToString("yyyyMMdd") ?? "00000000";

        string expanded = tpl
            .Replace("%(title)s", title, StringComparison.Ordinal)
            .Replace("%(fulltitle)s", title, StringComparison.Ordinal)
            .Replace("%(uploader)s", uploader, StringComparison.Ordinal)
            .Replace("%(channel)s", uploader, StringComparison.Ordinal)
            .Replace("%(id)s", videoId, StringComparison.Ordinal)
            .Replace("%(upload_date)s", uploadDate, StringComparison.Ordinal);

        string sanitized = SanitizeFileStem(expanded);
        return sanitized.Length > 0 ? sanitized : SanitizeFileStem(videoId.Length > 0 ? videoId : "cover");
    }

    private static string SanitizeFileStem(string raw)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(raw.Length);
        foreach (char ch in raw)
        {
            if (Array.IndexOf(invalid, ch) >= 0 || ch is '/' or '\\')
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        string trimmed = sb.ToString().Trim().TrimEnd('.');
        if (trimmed.Length > 180)
        {
            trimmed = trimmed[..180].TrimEnd(' ', '.');
        }

        return trimmed;
    }

    private async Task<StagedArtifactCandidate> RunLoudnormAsync(
        StagedArtifactCandidate primary,
        YtDlpCliSpec spec,
        StagingTransaction staging,
        List<string> warnings,
        CancellationToken ct)
    {
        string ffmpeg = _toolchain.GetFfmpegPath();
        if (!File.Exists(ffmpeg))
        {
            warnings.Add("ffmpeg_missing_for_loudnorm");
            return primary;
        }

        string normalizedOut = Path.Combine(staging.WorkDir, $"loudnorm{primary.TargetExtension}");
        MediaInspectionReport? source = await TryInspectAsync(primary.StagedPath, ct).ConfigureAwait(false);
        ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(
            ffmpeg,
            LoudnormArguments.Build(
                primary.StagedPath,
                normalizedOut,
                spec,
                source?.Streams.FirstOrDefault(s => s.CodecType == "audio")?.SampleRate,
                source?.BitRate),
            staging.WorkDir,
            _paths,
            ct: ct).ConfigureAwait(false);

        if (res.ExitCode != 0 || !File.Exists(normalizedOut) || new FileInfo(normalizedOut).Length == 0)
        {
            warnings.Add("loudnorm_failed_kept_original");
            return primary;
        }

        File.Move(normalizedOut, primary.StagedPath, overwrite: true);
        return primary with { SizeBytes = new FileInfo(primary.StagedPath).Length };
    }

    /// <summary>Normalization can fall back to safe defaults, so failing to inspect must not fail the task.</summary>
    private async Task<MediaInspectionReport?> TryInspectAsync(string path, CancellationToken ct)
    {
        try
        {
            return await _inspector.InspectAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<StagedArtifactCandidate> WriteMp4WithAtomicParsleyAsync(
        StagedArtifactCandidate primary,
        string? coverPath,
        bool embedCover,
        MediaMetadataPayload meta,
        StagingTransaction staging,
        List<string> warnings,
        CancellationToken ct)
    {
        string ap = _toolchain.GetAtomicParsleyPath();
        if (!File.Exists(ap))
        {
            warnings.Add("atomic_parsley_missing");
            return primary;
        }

        MediaInspectionReport before = await _inspector.InspectAsync(primary.StagedPath, ct).ConfigureAwait(false);
        string candidateOut = Path.Combine(staging.WorkDir, $"ap_out{primary.TargetExtension}");
        List<string> args = [primary.StagedPath];

        void AddBoundedField(string flag, string? val)
        {
            if (string.IsNullOrWhiteSpace(val))
            {
                return;
            }

            // AtomicParsley standard text atoms cap at 255 UTF-8 bytes; omit rather than silently truncating.
            if (Encoding.UTF8.GetByteCount(val) <= 255)
            {
                args.Add(flag);
                args.Add(val);
            }
        }

        AddBoundedField("--title", meta.Title);
        AddBoundedField("--artist", meta.Artist);
        AddBoundedField("--albumArtist", meta.AlbumArtist ?? meta.Artist);
        AddBoundedField("--album", meta.Album);
        AddBoundedField("--comment", meta.CommentForTag());
        if (!string.IsNullOrWhiteSpace(meta.Description))
        {
            args.Add("--longdesc");
            args.Add(meta.Description);
        }

        if (!string.IsNullOrWhiteSpace(meta.SourceUrl))
        {
            args.Add("--rDNSatom");
            args.Add(meta.SourceUrl);
            args.Add("name=FLUENTYTDL_SOURCE_URL");
            args.Add("domain=com.fluentytdl");
        }

        if (embedCover && !string.IsNullOrWhiteSpace(coverPath) && File.Exists(coverPath))
        {
            args.Add("--artwork");
            args.Add(coverPath);
        }

        // Always use --output rather than --overWrite to preserve moov/HDR atom safety.
        args.Add("--output");
        args.Add(candidateOut);

        ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(ap, args, staging.WorkDir, _paths, ct: ct).ConfigureAwait(false);
        if (res.ExitCode != 0 || !File.Exists(candidateOut) || new FileInfo(candidateOut).Length == 0)
        {
            warnings.Add("atomic_parsley_failed_kept_original");
            return primary;
        }

        Mp4PaddingCleaner.Clear(candidateOut);
        MediaInspectionReport after = await _inspector.InspectAsync(candidateOut, ct).ConfigureAwait(false);
        if (!VerifyContainerPreserved(before, after, allowExtraPictureStream: embedCover))
        {
            warnings.Add("atomic_parsley_verification_failed_kept_original");
            TryDelete(candidateOut);
            return primary;
        }

        File.Move(candidateOut, primary.StagedPath, overwrite: true);
        return primary with { SizeBytes = new FileInfo(primary.StagedPath).Length };
    }

    private async Task<StagedArtifactCandidate> WriteMatroskaWithFfmpegAsync(
        StagedArtifactCandidate primary,
        string? coverPath,
        bool embedCover,
        MediaMetadataPayload meta,
        StagingTransaction staging,
        List<string> warnings,
        CancellationToken ct)
    {
        string ffmpeg = _toolchain.GetFfmpegPath();
        if (!File.Exists(ffmpeg))
        {
            warnings.Add("ffmpeg_missing_for_metadata");
            return primary;
        }

        Dictionary<string, string> tags = new(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(meta.Title)) tags["TITLE"] = meta.Title;
        if (!string.IsNullOrWhiteSpace(meta.Artist)) tags["ARTIST"] = meta.Artist;
        if (!string.IsNullOrWhiteSpace(meta.AlbumArtist ?? meta.Artist)) tags["ALBUMARTIST"] = (meta.AlbumArtist ?? meta.Artist)!;
        if (!string.IsNullOrWhiteSpace(meta.Album)) tags["ALBUM"] = meta.Album;
        if (!string.IsNullOrWhiteSpace(meta.Description)) tags["DESCRIPTION"] = meta.Description;
        if (!string.IsNullOrWhiteSpace(meta.SourceUrl)) tags["FLUENTYTDL_SOURCE_URL"] = meta.SourceUrl;
        if (!string.IsNullOrWhiteSpace(meta.VideoId)) tags["FLUENTYTDL_VIDEO_ID"] = meta.VideoId;

        List<string> directMetadata = [];
        var ffmeta = new StringBuilder(";FFMETADATA1\n");
        foreach (KeyValuePair<string, string> kv in tags)
        {
            if (kv.Value.EndsWith('\\') || kv.Value.Contains('\r'))
            {
                directMetadata.Add("-metadata");
                directMetadata.Add($"{kv.Key}={kv.Value}");
            }
            else
            {
                ffmeta.Append(EscapeFfmetadata(kv.Key)).Append('=').Append(EscapeFfmetadata(kv.Value)).Append('\n');
            }
        }

        string ffmetaPath = Path.Combine(staging.WorkDir, "meta.ffmetadata");
        await File.WriteAllTextAsync(ffmetaPath, ffmeta.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);

        string candidateOut = Path.Combine(staging.WorkDir, $"mkv_out{primary.TargetExtension}");
        List<string> args = ["-y", "-i", primary.StagedPath, "-i", ffmetaPath, "-map", "0", "-c", "copy", "-map_metadata", "1"];
        args.AddRange(directMetadata);

        bool attachCover = embedCover
            && primary.TargetExtension.Equals(".mkv", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(coverPath)
            && File.Exists(coverPath);
        if (attachCover && coverPath is not null)
        {
            args.AddRange(MkvCoverAttachment.BuildArguments(coverPath));
        }

        args.Add(candidateOut);
        MediaInspectionReport before = await _inspector.InspectAsync(primary.StagedPath, ct).ConfigureAwait(false);
        ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(ffmpeg, args, staging.WorkDir, _paths, ct: ct).ConfigureAwait(false);
        if (res.ExitCode != 0 || !File.Exists(candidateOut) || new FileInfo(candidateOut).Length == 0)
        {
            warnings.Add("ffmpeg_metadata_failed_kept_original");
            return primary;
        }

        MediaInspectionReport after = await _inspector.InspectAsync(candidateOut, ct).ConfigureAwait(false);
        if (!VerifyContainerPreserved(before, after, allowExtraPictureStream: attachCover))
        {
            warnings.Add("ffmpeg_metadata_verification_failed_kept_original");
            TryDelete(candidateOut);
            return primary;
        }

        File.Move(candidateOut, primary.StagedPath, overwrite: true);
        return primary with { SizeBytes = new FileInfo(primary.StagedPath).Length };
    }

    private static async Task WriteAudioTagsWithAtlAsync(
        string audioPath,
        string? coverPath,
        MediaMetadataPayload meta,
        List<string> warnings,
        CancellationToken ct)
    {
        try
        {
            byte[]? coverBytes = !string.IsNullOrWhiteSpace(coverPath) && File.Exists(coverPath)
                ? await File.ReadAllBytesAsync(coverPath, ct).ConfigureAwait(false)
                : null;

            await Task.Run(() =>
            {
                var track = new ATL.Track(audioPath);
                if (!string.IsNullOrWhiteSpace(meta.Title)) track.Title = meta.Title;
                if (!string.IsNullOrWhiteSpace(meta.Artist)) track.Artist = meta.Artist;
                if (!string.IsNullOrWhiteSpace(meta.AlbumArtist ?? meta.Artist)) track.AlbumArtist = (meta.AlbumArtist ?? meta.Artist)!;
                if (!string.IsNullOrWhiteSpace(meta.Album)) track.Album = meta.Album;
                if (!string.IsNullOrWhiteSpace(meta.Description)) track.Description = meta.Description;
                if (!string.IsNullOrWhiteSpace(meta.SourceUrl))
                {
                    track.AdditionalFields["FLUENTYTDL_SOURCE_URL"] = meta.SourceUrl;
                }

                if (!string.IsNullOrWhiteSpace(meta.VideoId))
                {
                    track.AdditionalFields["FLUENTYTDL_VIDEO_ID"] = meta.VideoId;
                }

                if (coverBytes is { Length: >= MinValidCoverBytes })
                {
                    track.EmbeddedPictures.Clear();
                    track.EmbeddedPictures.Add(ATL.PictureInfo.fromBinaryData(coverBytes, ATL.PictureInfo.PIC_TYPE.Front));
                }

                if (!track.Save())
                {
                    warnings.Add("atl_save_returned_false");
                }
            }, ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            warnings.Add($"atl_tag_failed:{ex.Message}");
        }
    }

    private async Task<bool> ConfirmEmbeddedSubtitleStreamAsync(string mediaPath, CancellationToken ct)
    {
        try
        {
            MediaInspectionReport report = await _inspector.InspectAsync(mediaPath, ct).ConfigureAwait(false);
            return report.Streams.Any(s => string.Equals(s.CodecType, "subtitle", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    private static bool VerifyContainerPreserved(MediaInspectionReport before, MediaInspectionReport after, bool allowExtraPictureStream)
    {
        if (Math.Abs(before.DurationSeconds - after.DurationSeconds) > 0.05 && before.DurationSeconds > 0)
        {
            return false;
        }

        IReadOnlyList<MediaStreamInspectionRecord> bNonPic = before.Streams.Where(s => !s.AttachedPic).ToArray();
        IReadOnlyList<MediaStreamInspectionRecord> aNonPic = after.Streams.Where(s => !s.AttachedPic).ToArray();
        if (bNonPic.Count != aNonPic.Count)
        {
            if (!allowExtraPictureStream)
            {
                return false;
            }
        }

        for (int i = 0; i < Math.Min(bNonPic.Count, aNonPic.Count); i++)
        {
            if (!string.Equals(bNonPic[i].CodecName, aNonPic[i].CodecName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(bNonPic[i].ColorPrimaries, aNonPic[i].ColorPrimaries, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(bNonPic[i].ColorTransfer, aNonPic[i].ColorTransfer, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static string EscapeFfmetadata(string input) =>
        input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("=", "\\=", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace("#", "\\#", StringComparison.Ordinal)
            .Replace("\n", "\\\n", StringComparison.Ordinal);

    private static void ReplacePrimary(List<StagedArtifactCandidate> list, StagedArtifactCandidate updated)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == FluentYTDL.Contracts.Tasks.ArtifactKind.PrimaryMedia)
            {
                list[i] = updated;
                return;
            }
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}

internal static class MediaMetadataPayloadExtensions
{
    public static string? CommentForTag(this MediaMetadataPayload meta) =>
        string.IsNullOrWhiteSpace(meta.SourceUrl) ? null : $"Downloaded via FluentYTDL ({meta.SourceUrl})";
}
