namespace FluentYTDL.Core.Toolchain;

/// <param name="TotalBytes">Null while the size is not known.</param>
internal sealed record DownloadProgress(long DownloadedBytes, long? TotalBytes, double? ProgressRatio, double? SpeedBytesPerSec);
