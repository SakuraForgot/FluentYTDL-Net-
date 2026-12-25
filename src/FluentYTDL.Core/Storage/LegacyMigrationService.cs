using System.Text.Json;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Routing;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Planning;
using FluentYTDL.Core.Routing;
using FluentYTDL.Core.Settings;
using Microsoft.Data.Sqlite;

namespace FluentYTDL.Core.Storage;

/// <summary>
/// Imports FluentYTDL 3.x legacy settings (<c>config.json</c>) and SQLite task history (<c>tasks</c> table)
/// safely without mutating the source files.
/// </summary>
public static class LegacyMigrationService
{
    public static async Task<LegacyImportResult> ImportAsync(
        SettingsService settings,
        SqliteDatabase db,
        string? configJsonPath,
        string? legacyDbPath,
        CancellationToken ct = default)
    {
        bool importedSettings = false;
        List<string> ignoredKeys = [];
        int importedTasks = 0;
        int skippedTasks = 0;

        if (!string.IsNullOrWhiteSpace(configJsonPath))
        {
            string fullCfg = Path.GetFullPath(configJsonPath);
            if (!File.Exists(fullCfg))
            {
                throw new FileNotFoundException("Legacy config.json file not found.", fullCfg);
            }

            string rawJson = await File.ReadAllTextAsync(fullCfg, ct).ConfigureAwait(false);
            (_, IReadOnlyList<string> ignored) = settings.ImportLegacyConfigJson(rawJson);
            ignoredKeys.AddRange(ignored);
            importedSettings = true;
        }

        if (!string.IsNullOrWhiteSpace(legacyDbPath))
        {
            string fullDb = Path.GetFullPath(legacyDbPath);
            if (!File.Exists(fullDb))
            {
                throw new FileNotFoundException("Legacy SQLite database file not found.", fullDb);
            }

            EffectiveIntent defaultIntent = IntentCascade.Collapse(settings.GetSnapshot().DefaultPreset);
            string defaultIntentJson = JsonSerializer.Serialize(defaultIntent, AppJsonContext.Default.EffectiveIntent);

            var csb = new SqliteConnectionStringBuilder
            {
                DataSource = fullDb,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            };

            await using var conn = new SqliteConnection(csb.ToString());
            await conn.OpenAsync(ct).ConfigureAwait(false);

            bool hasTasksTable = await TableExistsAsync(conn, "tasks", ct).ConfigureAwait(false);
            if (hasTasksTable)
            {
                string? thumbCol = await FindThumbnailColumnAsync(conn, "tasks", ct).ConfigureAwait(false);
                string selectThumb = thumbCol is not null ? $", {thumbCol}" : string.Empty;
                await using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = $"""
                    SELECT id, url, title, state, progress, output_path, file_size, duration, created_at, updated_at{selectThumb}
                    FROM tasks
                    ORDER BY created_at ASC;
                    """;

                await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    long legacyId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
                    string url = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        skippedTasks++;
                        continue;
                    }

                    string title = reader.IsDBNull(2) ? url : reader.GetString(2);
                    if (string.IsNullOrWhiteSpace(title))
                    {
                        title = url;
                    }

                    string legacyState = reader.IsDBNull(3) ? "queued" : reader.GetString(3);
                    double progress = reader.IsDBNull(4) ? 0.0 : reader.GetDouble(4);
                    if (progress > 1.0)
                    {
                        progress = Math.Clamp(progress / 100.0, 0.0, 1.0);
                    }

                    string outputPath = reader.IsDBNull(5) ? string.Empty : reader.GetString(5);
                    long fileSize = reader.IsDBNull(6) ? 0 : reader.GetInt64(6);
                    double? duration = reader.IsDBNull(7) ? null : reader.GetDouble(7);
                    double createdSec = reader.IsDBNull(8) ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : reader.GetDouble(8);
                    double updatedSec = reader.IsDBNull(9) ? createdSec : reader.GetDouble(9);
                    string? legacyThumb = thumbCol is not null && reader.FieldCount > 10 && !reader.IsDBNull(10)
                        ? reader.GetString(10)
                        : null;
                    if (string.IsNullOrWhiteSpace(legacyThumb))
                    {
                        legacyThumb = null;
                    }

                    string taskId = $"legacy_{legacyId}_{(long)createdSec}";
                    TaskRecord? existing = await db.GetTaskAsync(taskId, ct).ConfigureAwait(false);
                    if (existing is not null)
                    {
                        skippedTasks++;
                        continue;
                    }

                    ParsedUrlTarget parsed = UrlTargetParser.ParseSingle(url);
                    string? thumbnailUrl = legacyThumb ?? (parsed.Platform == PlatformKind.Youtube && !string.IsNullOrEmpty(parsed.VideoId)
                        ? $"https://i.ytimg.com/vi/{parsed.VideoId}/mqdefault.jpg"
                        : null);
                    TaskStatusKind mappedStatus = MapLegacyStatus(legacyState);
                    long createdMs = (long)(createdSec * 1000.0);
                    long updatedMs = (long)(updatedSec * 1000.0);

                    List<ArtifactManifestEntry> artifacts = [];
                    if (!string.IsNullOrWhiteSpace(outputPath))
                    {
                        bool exists = File.Exists(outputPath);
                        artifacts.Add(new ArtifactManifestEntry(
                            Id: null,
                            TaskId: taskId,
                            Kind: ArtifactKind.PrimaryMedia,
                            FullPath: outputPath,
                            SizeBytes: fileSize > 0 ? fileSize : (exists ? new FileInfo(outputPath).Length : 0),
                            VolumeSerial: null,
                            FileIndexHigh: null,
                            FileIndexLow: null,
                            ExistsOnDisk: exists,
                            RecordedAtUtc: DateTimeOffset.FromUnixTimeMilliseconds(updatedMs)));
                    }

                    var record = new TaskRecord(
                        Id: taskId,
                        Url: url,
                        NormalizedUrl: parsed.NormalizedUrl,
                        Platform: parsed.Platform.ToString().ToLowerInvariant(),
                        VideoId: parsed.VideoId,
                        Title: title,
                        ChannelName: null,
                        DurationSeconds: duration,
                        Status: mappedStatus,
                        StatusDetailCode: "imported_from_v3",
                        ProgressRatio: mappedStatus == TaskStatusKind.Completed ? 1.0 : Math.Clamp(progress, 0.0, 1.0),
                        SpeedBytesPerSec: null,
                        EtaSeconds: null,
                        DownloadedBytes: fileSize > 0 ? fileSize : null,
                        TotalBytes: fileSize > 0 ? fileSize : null,
                        EffectiveIntentJson: defaultIntentJson,
                        ExecutionPlanJson: null,
                        DiagnosisJson: null,
                        FailureLogPath: null,
                        CreatedAtMs: createdMs,
                        UpdatedAtMs: updatedMs,
                        CompletedAtMs: mappedStatus == TaskStatusKind.Completed ? updatedMs : null,
                        Artifacts: artifacts,
                        ThumbnailUrl: thumbnailUrl);

                    await db.UpsertTaskAsync(record, ct).ConfigureAwait(false);
                    importedTasks++;
                }
            }
        }

        return new LegacyImportResult(
            ImportedSettings: importedSettings,
            IgnoredLegacyKeys: ignoredKeys,
            ImportedTaskCount: importedTasks,
            SkippedTaskCount: skippedTasks,
            Settings: settings.GetSnapshot());
    }

    private static async Task<string?> FindThumbnailColumnAsync(SqliteConnection conn, string tableName, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({tableName});";
        await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            string col = reader.GetString(1);
            if (string.Equals(col, "thumbnail_url", StringComparison.OrdinalIgnoreCase)
                || string.Equals(col, "thumbnail", StringComparison.OrdinalIgnoreCase))
            {
                return col;
            }
        }

        return null;
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection conn, string tableName, CancellationToken ct)
    {
        await using SqliteCommand cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type='table' AND name=@name;";
        cmd.Parameters.AddWithValue("@name", tableName);
        object? result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt32(result) > 0;
    }

    private static TaskStatusKind MapLegacyStatus(string legacyState) =>
        legacyState.Trim().ToLowerInvariant() switch
        {
            "completed" or "done" or "finished" => TaskStatusKind.Completed,
            "failed" or "error" => TaskStatusKind.Failed,
            "cancelled" or "canceled" => TaskStatusKind.Cancelled,
            "paused" => TaskStatusKind.Paused,
            _ => TaskStatusKind.Interrupted,
        };
}
