using System.Text;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

/// <summary>Writes tags and the cover into MP4 / M4A files with AtomicParsley.</summary>
internal sealed class Mp4TagWriter(AppPaths paths, ToolchainManager toolchain, TaggedFileVerifier verifier)
{
    private const int MaxTextBytes = 255;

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

        IReadOnlyDictionary<MediaTag, string> tags = meta.Tags;
        bool writeCover = embedCover && File.Exists(coverPath);
        if (tags.Count == 0 && !writeCover)
        {
            return primary;
        }

        ContainerSnapshot original = await verifier.ReadOriginalAsync(primary.StagedPath, ct).ConfigureAwait(false);
        string candidateOut = Path.Combine(staging.WorkDir, $"ap_out{primary.TargetExtension}");
        List<string> args = [primary.StagedPath, .. TagArguments(tags)];

        if (writeCover)
        {
            args.AddRange(["--artwork", coverPath!]);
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
        string? damage = await verifier.FindDamageAsync(primary.StagedPath, original, candidateOut, tags, writeCover, warnings, ct).ConfigureAwait(false);
        if (damage is not null)
        {
            warnings.Add($"atomic_parsley_verification_failed_kept_original:{damage}");
            TryDelete(candidateOut);
            return primary;
        }

        File.Move(candidateOut, primary.StagedPath, overwrite: true);
        return primary with { SizeBytes = new FileInfo(primary.StagedPath).Length };
    }

    /// <summary>
    /// AtomicParsley cuts ordinary text at 255 bytes, even inside a character. Longer text is shortened here instead,
    /// and written in full to a FLUENTYTDL_ atom next to it.
    /// </summary>
    internal static List<string> TagArguments(IReadOnlyDictionary<MediaTag, string> tags)
    {
        List<string> args = [];
        foreach ((MediaTag tag, string value) in tags)
        {
            string? option = MediaTagNames.AtomicParsleyOption(tag);
            bool fits = tag == MediaTag.Description || Encoding.UTF8.GetByteCount(value) <= MaxTextBytes;
            if (option is not null)
            {
                args.AddRange([option, fits ? value : Shorten(value)]);
            }

            if (option is null || !fits)
            {
                args.AddRange(["--rDNSatom", value, $"name={MediaTagNames.Own(tag)}", "domain=com.fluentytdl"]);
            }
        }

        return args;
    }

    private static string Shorten(string value)
    {
        StringBuilder kept = new();
        int room = MaxTextBytes - Encoding.UTF8.GetByteCount("…");
        foreach (Rune rune in value.EnumerateRunes())
        {
            room -= rune.Utf8SequenceLength;
            if (room < 0)
            {
                break;
            }

            kept.Append(rune.ToString());
        }

        return kept.Append('…').ToString();
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
