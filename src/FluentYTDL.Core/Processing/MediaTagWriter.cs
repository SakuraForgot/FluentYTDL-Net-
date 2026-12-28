using FluentYTDL.Contracts.Planning;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Processing;

/// <summary>
/// Hands a file to the writer for its format. The format on disk decides, not the plan: a video with one ready-made
/// file is not merged, so it can be MP4 where the plan expected MKV.
/// </summary>
internal sealed class MediaTagWriter
{
    private readonly Mp4TagWriter _mp4;
    private readonly MatroskaTagWriter _matroska;
    private readonly AudioTagWriter _audio;

    public MediaTagWriter(AppPaths paths, ToolchainManager toolchain)
    {
        TaggedFileVerifier verifier = new(paths, toolchain);
        _mp4 = new Mp4TagWriter(paths, toolchain, verifier);
        _matroska = new MatroskaTagWriter(paths, toolchain, verifier);
        _audio = new AudioTagWriter(verifier);
    }

    /// <returns>Null when no writer handles this format.</returns>
    public static ActionOwner? WriterFor(string extension) => extension.ToLowerInvariant() switch
    {
        ".mp4" or ".m4v" or ".mov" or ".m4a" => ActionOwner.AppAtomicParsley,
        ".mkv" or ".mka" or ".webm" => ActionOwner.AppFfmpegMetadata,
        ".mp3" or ".flac" or ".opus" or ".ogg" or ".oga" or ".wav" or ".aac" => ActionOwner.AppAtlNet,
        _ => null,
    };

    public Task<StagedArtifactCandidate> WriteAsync(
        StagedArtifactCandidate primary,
        string? coverPath,
        bool embedCover,
        MediaMetadataPayload metadata,
        StagingTransaction staging,
        List<string> warnings,
        CancellationToken ct) => WriterFor(primary.TargetExtension) switch
    {
        ActionOwner.AppAtomicParsley => _mp4.WriteAsync(primary, coverPath, embedCover, metadata, staging, warnings, ct),
        ActionOwner.AppFfmpegMetadata => _matroska.WriteAsync(primary, coverPath, embedCover, metadata, staging, warnings, ct),
        ActionOwner.AppAtlNet => _audio.WriteAsync(primary, embedCover ? coverPath : null, metadata, staging, warnings, ct),
        _ => Task.FromResult(primary),
    };
}
