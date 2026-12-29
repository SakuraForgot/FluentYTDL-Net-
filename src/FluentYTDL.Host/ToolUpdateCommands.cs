using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Host;

/// <summary>The commands of the component list. Each of them answers with the state of all components.</summary>
internal static class ToolUpdateCommands
{
    public static async Task<ToolUpdatesSnapshot> RunAsync(ToolUpdateCenter center, IpcRequestEnvelope req, CancellationToken ct)
    {
        switch (req.Command)
        {
            case "toolchain.check_updates":
                return await center.CheckAsync(Read(req, AppJsonContext.Default.CheckToolUpdatesRequest).Force, ct).ConfigureAwait(false);

            case "toolchain.start_updates":
                StartToolUpdatesRequest start = Read(req, AppJsonContext.Default.StartToolUpdatesRequest);
                center.Start(start.Targets);
                if (start.Wait)
                {
                    await center.WhenDoneAsync(start.Targets).WaitAsync(ct).ConfigureAwait(false);
                }

                return center.Snapshot();

            case "toolchain.cancel_update":
                center.Cancel(Read(req, AppJsonContext.Default.ToolUpdateTarget));
                return center.Snapshot();

            default:
                throw new ArgumentOutOfRangeException(nameof(req), req.Command, null);
        }
    }

    private static T Read<T>(IpcRequestEnvelope req, JsonTypeInfo<T> type)
        where T : class =>
        req.Payload?.Deserialize(type) ?? throw new InvalidDataException($"Invalid IPC payload for '{req.Command}'.");
}
