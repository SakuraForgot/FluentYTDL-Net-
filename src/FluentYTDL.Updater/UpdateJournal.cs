using System.Text.Json;
using System.Text.Json.Serialization;

namespace FluentYTDL.Updater;

/// <summary>What an update is about to change. Written before the first change, so that it can be undone after a power loss.</summary>
/// <param name="EntryExe">The program the user starts, relative to the program folder.</param>
/// <param name="Replaced">Files that exist in both versions and differ, without <paramref name="EntryExe"/>.</param>
/// <param name="Added">Files that only the new version has.</param>
/// <param name="Removed">Files that only the old version has.</param>
/// <param name="AllReplaced">The new version is complete; only its first start is still being watched.</param>
internal sealed record UpdateJournal(
    string EntryExe,
    string DataRoot,
    IReadOnlyList<string> Replaced,
    IReadOnlyList<string> Added,
    IReadOnlyList<string> Removed,
    bool AllReplaced)
{
    public static UpdateJournal? TryRead(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllBytes(path), UpdaterJson.Default.UpdateJournal) : null;

    public void Write(string path) =>
        DurableFiles.WriteAllBytes(path, JsonSerializer.SerializeToUtf8Bytes(this, UpdaterJson.Default.UpdateJournal));
}

/// <summary>Tells the program why the last update did not stay. Written to <c>logs\update_rollback_report.json</c>.</summary>
internal sealed record RollbackReport(DateTimeOffset RolledBackAtUtc, string Reason, int RestoredFilesCount);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(UpdateJournal))]
[JsonSerializable(typeof(RollbackReport))]
internal sealed partial class UpdaterJson : JsonSerializerContext;
