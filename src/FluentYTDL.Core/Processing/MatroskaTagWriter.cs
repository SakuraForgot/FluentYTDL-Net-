using System.Text;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

/// <summary>Writes tags and the cover into MKV / WebM files with FFmpeg.</summary>
internal sealed class MatroskaTagWriter(AppPaths paths, ToolchainManager toolchain, TaggedFileVerifier verifier)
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

        bool attachCover = embedCover
            && primary.TargetExtension.Equals(".mkv", StringComparison.OrdinalIgnoreCase)
            && File.Exists(coverPath);
        if (meta.Tags.Count == 0 && !attachCover)
        {
            return primary;
        }

        List<string> directMetadata = [];
        var ffmeta = new StringBuilder(";FFMETADATA1\n");
        foreach ((MediaTag tag, string value) in meta.Tags)
        {
            string name = MediaTagNames.Matroska(tag);
            if (value.EndsWith('\\'))
            {
                directMetadata.Add("-metadata");
                directMetadata.Add($"{name}={value}");
            }
            else
            {
                ffmeta.Append(EscapeFfmetadata(name)).Append('=').Append(EscapeFfmetadata(value)).Append('\n');
            }
        }

        string ffmetaPath = Path.Combine(staging.WorkDir, "meta.ffmetadata");
        await File.WriteAllTextAsync(ffmetaPath, ffmeta.ToString(), new UTF8Encoding(false), ct).ConfigureAwait(false);

        string candidateOut = Path.Combine(staging.WorkDir, $"mkv_out{primary.TargetExtension}");
        List<string> args = ["-y", "-i", primary.StagedPath, "-i", ffmetaPath, "-map", "0", "-c", "copy", "-map_metadata", "1"];
        args.AddRange(directMetadata);

        if (attachCover)
        {
            args.AddRange(MkvCoverAttachment.BuildArguments(coverPath!));
        }

        args.Add(candidateOut);
        ContainerSnapshot original = await verifier.ReadOriginalAsync(primary.StagedPath, ct).ConfigureAwait(false);
        ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(ffmpeg, args, staging.WorkDir, paths, ct: ct).ConfigureAwait(false);
        if (res.ExitCode != 0 || !File.Exists(candidateOut) || new FileInfo(candidateOut).Length == 0)
        {
            warnings.Add("ffmpeg_metadata_failed_kept_original");
            return primary;
        }

        string? damage = await verifier.FindDamageAsync(primary.StagedPath, original, candidateOut, meta.Tags, attachCover, warnings, ct).ConfigureAwait(false);
        if (damage is not null)
        {
            warnings.Add($"ffmpeg_metadata_verification_failed_kept_original:{damage}");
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
