using System.Text.Json;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.AppUpdate;

/// <summary>What the updater writes to <c>data\logs</c> when it had to keep or bring back the old version.</summary>
internal static class RollbackReport
{
    public static (AppUpdateFailureReason Reason, DateTimeOffset AtUtc)? Read(AppPaths paths)
    {
        try
        {
            using JsonDocument report = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths.LogsDir, "update_rollback_report.json")));
            return (Explain(report.RootElement.GetProperty("reason").GetString() ?? string.Empty), report.RootElement.GetProperty("rolledBackAtUtc").GetDateTimeOffset());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    /// <summary>The updater's own words are more detailed; they stay in the report.</summary>
    internal static AppUpdateFailureReason Explain(string reason) => reason.Split(':')[0] switch
    {
        "launch_failed" or "watchdog_timeout" => AppUpdateFailureReason.DidNotStart,
        var r when r.StartsWith("child_exited_early", StringComparison.Ordinal) => AppUpdateFailureReason.DidNotStart,
        "stage_copy_failed" => AppUpdateFailureReason.FilesNotReplaced,
        "interrupted" => AppUpdateFailureReason.Interrupted,
        "app_still_running" => AppUpdateFailureReason.ProgramDidNotClose,
        _ => AppUpdateFailureReason.UpdaterFailed,
    };
}
