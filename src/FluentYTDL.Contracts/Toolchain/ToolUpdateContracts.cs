using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Settings;

namespace FluentYTDL.Contracts.Toolchain;

/// <summary>One component that is updated on its own.</summary>
/// <param name="YtDlpCore">Which yt-dlp core; null for every other tool.</param>
public sealed record ToolUpdateTarget(ExternalToolKind Kind, YtDlpChannelKind? YtDlpCore = null);

[JsonConverter(typeof(JsonStringEnumConverter<ToolUpdatePhase>))]
public enum ToolUpdatePhase
{
    [JsonStringEnumMemberName("idle")]
    Idle,

    /// <summary>Waits for another component to finish downloading.</summary>
    [JsonStringEnumMemberName("queued")]
    Queued,

    [JsonStringEnumMemberName("downloading")]
    Downloading,

    /// <summary>Checks and unpacks the downloaded file.</summary>
    [JsonStringEnumMemberName("verifying")]
    Verifying,

    /// <summary>Fetches and tries out what the component needs to run.</summary>
    [JsonStringEnumMemberName("preparing")]
    Preparing,

    [JsonStringEnumMemberName("installing")]
    Installing,

    /// <summary>Downloaded; it is put in place when the running tasks have ended.</summary>
    [JsonStringEnumMemberName("waiting_for_tasks")]
    WaitingForTasks,

    [JsonStringEnumMemberName("failed")]
    Failed,
}

/// <param name="Step">The step the update is at, from 1 to <paramref name="StepCount"/>; 0 when nothing runs.</param>
/// <param name="Release">What the last check found; null when it was not checked, as for a component that is not installed.</param>
/// <param name="ErrorCode">Why the update failed, or why the last check did when the phase is not <c>failed</c>.</param>
public sealed record ToolUpdateState(
    ToolUpdateTarget Target,
    ToolUpdatePhase Phase = ToolUpdatePhase.Idle,
    int Step = 0,
    int StepCount = 0,
    long DownloadedBytes = 0,
    long? TotalBytes = null,
    double? SpeedBytesPerSec = null,
    bool CanCancel = false,
    ToolReleaseCheckResult? Release = null,
    string? ErrorCode = null,
    IReadOnlyDictionary<string, string>? ErrorParameters = null);

/// <param name="CheckedAtUtc">The age of the oldest result shown; null before the first check.</param>
/// <param name="UpdateCount">How many components "update all" would update.</param>
public sealed record ToolUpdatesSnapshot(
    bool Checking,
    DateTimeOffset? CheckedAtUtc,
    int UpdateCount,
    IReadOnlyList<ToolUpdateState> Items);

/// <param name="Force">Asks online again. Otherwise results of the last 24 hours are used.</param>
public sealed record CheckToolUpdatesRequest(bool Force = false);

/// <param name="Targets">Empty: every installed component with an update that is not just optional.</param>
/// <param name="Wait">Answers when these are done instead of right away.</param>
public sealed record StartToolUpdatesRequest(IReadOnlyList<ToolUpdateTarget> Targets, bool Wait = false);
