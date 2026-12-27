using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Settings;

namespace FluentYTDL.Contracts.Toolchain;

[JsonConverter(typeof(JsonStringEnumConverter<ExternalToolKind>))]
public enum ExternalToolKind
{
    [JsonStringEnumMemberName("yt_dlp")]
    YtDlp,

    [JsonStringEnumMemberName("ffmpeg")]
    Ffmpeg,

    [JsonStringEnumMemberName("ffprobe")]
    Ffprobe,

    [JsonStringEnumMemberName("deno")]
    Deno,

    [JsonStringEnumMemberName("atomic_parsley")]
    AtomicParsley,

    [JsonStringEnumMemberName("pot_provider")]
    PotProvider,
}

/// <param name="Channel">What the installed files say they are: a yt-dlp core's name, or <c>local</c> for an imported file.</param>
/// <param name="YtDlpCore">Which of the four yt-dlp cores this is; null for other tools.</param>
public sealed record ToolStatusRecord(
    ExternalToolKind Kind,
    string ExecutablePath,
    bool Exists,
    string? Version,
    bool Compatible,
    string? Note,
    string? StatusCode = null,
    string? PendingVersion = null,
    string? Channel = null,
    YtDlpChannelKind? YtDlpCore = null);

public sealed record ToolReleaseCheckResult(
    ExternalToolKind Kind,
    string Channel,
    string? CurrentVersion,
    string? LatestVersion,
    bool UpdateAvailable,
    string? DownloadUrl,
    string? ReleaseNotesUrl,
    bool RateLimited,
    int? RateLimitResetSeconds,
    bool FromCache,
    DateTimeOffset CheckedAtUtc,
    bool LatestIncompatible = false,
    string? StatusCode = null,
    string? ExpectedSha256 = null);

public sealed record PotProbeStepRecord(
    string StepKey,
    bool Passed,
    string Detail);

public sealed record PotDiagnosticStatus(
    bool DenoReady,
    bool ServerRunning,
    int Port,
    string? Version,
    long? UptimeSeconds,
    IReadOnlyList<PotProbeStepRecord> ProbeSteps,
    string? StatusCode = null,
    string? PendingVersion = null);

public sealed record ToolDownloadProgressPayload(
    ExternalToolKind Kind,
    string Phase,
    long DownloadedBytes,
    long? TotalBytes,
    double? ProgressRatio,
    double? SpeedBytesPerSec,
    YtDlpChannelKind? YtDlpCore = null);
