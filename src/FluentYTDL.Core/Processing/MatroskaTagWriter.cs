using System.Text;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

/// <summary>Writes tags and the cover into MKV / WebM files with FFmpeg.</summary>
internal sealed class MatroskaTagWriter(AppPaths paths, ToolchainManager toolchain, MediaInspector inspector)
{
    public async Task<StagedArtifactCandidate> WriteAsync(
        StagedArtifactCandidate primary,
        string? coverPath,
        bool embedCover,
        MediaMetadataPayload meta,
        StagingTransaction staging,
        List<string> warnings,
        CancellationToken ct)
    {
        string ffmpeg = toolchain.GetFfmpegPath();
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
        MediaInspectionReport before = await inspector.InspectAsync(primary.StagedPath, ct).ConfigureAwait(false);
        ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(ffmpeg, args, staging.WorkDir, paths, ct: ct).ConfigureAwait(false);
        if (res.ExitCode != 0 || !File.Exists(candidateOut) || new FileInfo(candidateOut).Length == 0)
        {
            warnings.Add("ffmpeg_metadata_failed_kept_original");
            return primary;
        }

        MediaInspectionReport after = await inspector.InspectAsync(candidateOut, ct).ConfigureAwait(false);
        if (!ContainerCheck.IsPreserved(before, after, allowExtraPictureStream: attachCover))
        {
            warnings.Add("ffmpeg_metadata_verification_failed_kept_original");
            TryDelete(candidateOut);
            return primary;
        }

        File.Move(candidateOut, primary.StagedPath, overwrite: true);
        return primary with { SizeBytes = new FileInfo(primary.StagedPath).Length };
    }

    private static string EscapeFfmetadata(string input) =>
        input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("=", "\\=", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace("#", "\\#", StringComparison.Ordinal)
            .Replace("\n", "\\\n", StringComparison.Ordinal);

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
