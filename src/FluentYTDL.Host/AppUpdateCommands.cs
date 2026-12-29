using System.Text.Json;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Core.AppUpdate;

namespace FluentYTDL.Host;

/// <summary>The commands for updates of the program itself. Each of them answers with the state.</summary>
internal static class AppUpdateCommands
{
    public static async Task<AppUpdateState> RunAsync(AppUpdateCenter center, IpcRequestEnvelope req, CancellationToken ct) => req.Command switch
    {
        // Only the settings page asks, and it shows the answer.
        "app_update.check" => await center.CheckAsync(
            req.Payload?.Deserialize(AppJsonContext.Default.CheckAppUpdateRequest)?.Force ?? false, announce: false, ct).ConfigureAwait(false),
        "app_update.prepare" => center.Prepare(),
        "app_update.cancel" => await center.CancelAsync().ConfigureAwait(false),
        "app_update.restart" => center.Restart(),
        _ => throw new ArgumentOutOfRangeException(nameof(req), req.Command, null),
    };
}
