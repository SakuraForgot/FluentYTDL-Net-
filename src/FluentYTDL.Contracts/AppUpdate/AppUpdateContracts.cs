using System.Text.Json.Serialization;

namespace FluentYTDL.Contracts.AppUpdate;

[JsonConverter(typeof(JsonStringEnumConverter<AppUpdatePhase>))]
public enum AppUpdatePhase
{
    [JsonStringEnumMemberName("idle")]
    Idle,

    [JsonStringEnumMemberName("downloading")]
    Downloading,

    /// <summary>Checks and unpacks the downloaded file.</summary>
    [JsonStringEnumMemberName("verifying")]
    Verifying,

    /// <summary>Everything is prepared; the user decides when to restart.</summary>
    [JsonStringEnumMemberName("ready")]
    Ready,

    /// <summary>The updater was started and waits for the program to close.</summary>
    [JsonStringEnumMemberName("restarting")]
    Restarting,

    [JsonStringEnumMemberName("failed")]
    Failed,
}

/// <summary>Why the old version is still, or again, in use after a restart to update.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AppUpdateFailureReason>))]
public enum AppUpdateFailureReason
{
    [JsonStringEnumMemberName("did_not_start")]
    DidNotStart,

    [JsonStringEnumMemberName("files_not_replaced")]
    FilesNotReplaced,

    [JsonStringEnumMemberName("interrupted")]
    Interrupted,

    [JsonStringEnumMemberName("program_did_not_close")]
    ProgramDidNotClose,

    [JsonStringEnumMemberName("updater_failed")]
    UpdaterFailed,
}

public sealed record AppUpdatePackage(string DownloadUrl, string FileName, long Size, string Sha256);

/// <param name="Notes">What the release page says, as Markdown.</param>
/// <param name="Package">Null when this copy of the program cannot install the version by itself.</param>
public sealed record AppRelease(string Version, string? Notes, string PageUrl, DateTimeOffset? PublishedAtUtc, AppUpdatePackage? Package);

public sealed record AppUpdateFailure(string Version, AppUpdateFailureReason Reason, DateTimeOffset AtUtc);

/// <param name="Release">The newest version of the chosen channel; null when this one is the newest.</param>
/// <param name="Skipped">The user does not want to hear about <paramref name="Release"/>.</param>
/// <param name="ErrorCode">Why the update failed, or why the last check did when the phase is not <c>failed</c>.</param>
/// <param name="LastFailure">The last update that was taken back; null once a later one worked.</param>
public sealed record AppUpdateState(
    AppUpdatePhase Phase = AppUpdatePhase.Idle,
    bool Checking = false,
    DateTimeOffset? CheckedAtUtc = null,
    AppRelease? Release = null,
    bool Skipped = false,
    long DownloadedBytes = 0,
    long? TotalBytes = null,
    double? SpeedBytesPerSec = null,
    string? ErrorCode = null,
    IReadOnlyDictionary<string, string>? ErrorParameters = null,
    AppUpdateFailure? LastFailure = null);

/// <param name="Force">Asks online again. Otherwise the result of the last 24 hours is used.</param>
public sealed record CheckAppUpdateRequest(bool Force = false);
