using System.Text.Json;

namespace FluentYTDL.Contracts.Ipc;

public sealed record IpcRequestEnvelope(
    string RequestId,
    string Command,
    JsonElement? Payload);

public sealed record IpcCancelEnvelope(
    string CancelRequestId);

public sealed record IpcResponseEnvelope(
    string RequestId,
    bool Ok,
    JsonElement? Data,
    string? ErrorCode,
    IReadOnlyDictionary<string, string>? ErrorParameters);
