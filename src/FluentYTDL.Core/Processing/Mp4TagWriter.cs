using System.Text;
using FluentYTDL.Contracts.Media;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

/// <summary>Writes tags and the cover into MP4 / M4A files with AtomicParsley.</summary>
internal sealed class Mp4TagWriter(AppPaths paths, ToolchainManager toolchain, MediaInspector inspector)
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
        string ap = toolchain.GetAtomicParsleyPath();
        if (!File.Exists(ap))
        {
            warnings.Add("atomic_parsley_missing");
            return primary;
        }

        MediaInspectionReport before = await inspector.InspectAsync(primary.StagedPath, ct).ConfigureAwait(false);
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

        ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(ap, args, staging.WorkDir, paths, ct: ct).ConfigureAwait(false);
        if (res.ExitCode != 0 || !File.Exists(candidateOut) || new FileInfo(candidateOut).Length == 0)
        {
            warnings.Add("atomic_parsley_failed_kept_original");
            return primary;
        }

        Mp4PaddingCleaner.Clear(candidateOut);
        MediaInspectionReport after = await inspector.InspectAsync(candidateOut, ct).ConfigureAwait(false);
        if (!ContainerCheck.IsPreserved(before, after, allowExtraPictureStream: embedCover))
        {
            warnings.Add("atomic_parsley_verification_failed_kept_original");
            TryDelete(candidateOut);
            return primary;
        }

        File.Move(candidateOut, primary.StagedPath, overwrite: true);
        return primary with { SizeBytes = new FileInfo(primary.StagedPath).Length };
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
