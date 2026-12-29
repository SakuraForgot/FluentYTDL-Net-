using FluentYTDL.Contracts.Toolchain;

namespace FluentYTDL.Core.Toolchain;

internal static class ToolDownloads
{
    /// <summary>Downloads a tool and reports the progress as that of the tool.</summary>
    public static Task<long> DownloadFileAsync(
        this ComponentHttpDownloader downloader,
        ExternalToolKind kind,
        Uri uri,
        string destinationPath,
        Action<ToolDownloadProgressPayload>? onProgress = null,
        CancellationToken ct = default) =>
        downloader.DownloadFileAsync(
            kind.ToString(),
            uri,
            destinationPath,
            onProgress is null
                ? null
                : p => onProgress(new ToolDownloadProgressPayload(kind, "downloading", p.DownloadedBytes, p.TotalBytes, p.ProgressRatio, p.SpeedBytesPerSec)),
            ct);
}
