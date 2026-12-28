using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Tasks;

namespace FluentYTDL.Core.Storage;

/// <summary>
/// Recognizes tasks saved when the app could still download a part of a video. Their saved choice is no longer
/// part of the contracts, so it would be ignored and the whole video downloaded instead.
/// </summary>
public static class OldClipTask
{
    /// <returns>The task as it is to be saved when it must not run again, or null when it may run.</returns>
    public static TaskRecord? Refuse(TaskRecord task) =>
        !IsClip(task.EffectiveIntentJson)
            ? null
            : task with
            {
                // The part that was downloaded is still there, so a finished task stays finished.
                Status = task.Status == TaskStatusKind.Completed ? TaskStatusKind.Completed : TaskStatusKind.Failed,
                StatusDetailCode = ContractCodeCatalog.ClipNotSupported,
                DiagnosisJson = null,
                SpeedBytesPerSec = null,
                EtaSeconds = null,
                UpdatedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            };

    public static bool IsClip(string intentJson)
    {
        try
        {
            using JsonDocument intent = JsonDocument.Parse(intentJson);
            return intent.RootElement.ValueKind == JsonValueKind.Object
                && intent.RootElement.TryGetProperty("clipSection", out JsonElement clip)
                && clip.ValueKind == JsonValueKind.Object
                && clip.TryGetProperty("state", out JsonElement state)
                && state.ValueKind == JsonValueKind.String
                && state.ValueEquals("explicit");
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
