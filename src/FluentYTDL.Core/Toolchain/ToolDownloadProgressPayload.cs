using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;

namespace FluentYTDL.Core.Toolchain;

/// <summary>What the installer reports while it works. <see cref="ToolUpdateCenter"/> turns it into the state the pages show.</summary>
public sealed record ToolDownloadProgressPayload(
    ExternalToolKind Kind,
    string Phase,
    long DownloadedBytes,
    long? TotalBytes,
    double? ProgressRatio,
    double? SpeedBytesPerSec,
    YtDlpChannelKind? YtDlpCore = null);
