using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Diagnostics;

/// <summary>
/// Exports a desensitized <c>&lt;= 30 MB</c> troubleshooting bundle (<c>.zip</c>) containing redacted settings,
/// task snapshot & diagnosis, tool versions, recent app logs, and any task-specific <c>.ytdlp.log</c>.
/// </summary>
public static class BugBundleExporter
{
    private const long MaxBundleBytes = 30L * 1024L * 1024L;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static async Task<string> ExportAsync(
        AppPaths paths,
        AppSettings settings,
        ObservabilityService observability,
        IReadOnlyList<ToolStatusRecord> tools,
        TaskRecord? focusTask,
        string outputZipPath,
        CancellationToken ct = default)
    {
        string? parentDir = Path.GetDirectoryName(outputZipPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        var filter = new BundlePrivacyFilter(
        [
            (paths.AppRoot, "<APP>"),
            (settings.DefaultPreset.OutputDirectory, "<DOWNLOADS>"),
            .. (settings.Presets ?? []).Select(p => ((string?)p.Config.OutputDirectory, "<DOWNLOADS>")),
            (ReadTaskOutputDirectory(focusTask), "<DOWNLOADS>"),
            .. (focusTask?.Artifacts ?? []).Select(a => (Path.GetDirectoryName(a.FullPath), "<DOWNLOADS>")),
        ]);

        string tempZip = outputZipPath + ".tmp";
        if (File.Exists(tempZip))
        {
            File.Delete(tempZip);
        }

        await using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, Utf8NoBom))
        {
            await WriteEntryAsync(
                archive,
                "settings.redacted.json",
                filter.CleanJson(JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings)),
                ct).ConfigureAwait(false);

            string toolsJson = JsonSerializer.Serialize(
                tools.ToArray(),
                typeof(ToolStatusRecord[]),
                AppJsonContext.Default);
            await WriteEntryAsync(archive, "toolchain.json", filter.CleanJson(toolsJson), ct).ConfigureAwait(false);

            if (focusTask is not null)
            {
                // The volume serial identifies the user's disk and is useless for troubleshooting.
                TaskRecord safeTask = focusTask with
                {
                    Artifacts = focusTask.Artifacts
                        .Select(a => a with { VolumeSerial = null, FileIndexHigh = null, FileIndexLow = null })
                        .ToArray(),
                };
                await WriteEntryAsync(
                    archive,
                    "task.json",
                    filter.CleanJson(JsonSerializer.Serialize(safeTask, AppJsonContext.Default.TaskRecord)),
                    ct).ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(focusTask.FailureLogPath) && File.Exists(focusTask.FailureLogPath))
                {
                    string rawLog = await File.ReadAllTextAsync(focusTask.FailureLogPath, Encoding.UTF8, ct).ConfigureAwait(false);
                    string redactedLog = filter.CleanText(TruncateTail(rawLog, 4 * 1024 * 1024));
                    await WriteEntryAsync(archive, "task.ytdlp.log", redactedLog, ct).ConfigureAwait(false);
                }
            }

            var recentEntries = observability.GetRecentEntries(1000);
            var sb = new StringBuilder();
            foreach (var entry in recentEntries)
            {
                sb.AppendLine(filter.CleanJson(JsonSerializer.Serialize(entry, AppJsonContext.Default.TraceLogEntry)));
            }

            await WriteEntryAsync(archive, "recent_session.jsonl", sb.ToString(), ct).ConfigureAwait(false);

            // Include newest log files within remaining budget.
            long remainingBudget = MaxBundleBytes - fs.Position - 1024 * 1024;
            if (remainingBudget > 64 * 1024 && Directory.Exists(paths.LogsDir))
            {
                foreach (FileInfo logFile in new DirectoryInfo(paths.LogsDir)
                    .GetFiles("app-*.jsonl")
                    .OrderByDescending(f => f.LastWriteTimeUtc)
                    .Take(3))
                {
                    if (fs.Position > MaxBundleBytes - 512 * 1024)
                    {
                        break;
                    }

                    string text = await File.ReadAllTextAsync(logFile.FullName, Encoding.UTF8, ct).ConfigureAwait(false);
                    string truncated = filter.CleanJsonLines(TruncateTail(text, 4 * 1024 * 1024));
                    await WriteEntryAsync(archive, $"logs/{logFile.Name}", truncated, ct).ConfigureAwait(false);
                }
            }
        }

        if (new FileInfo(tempZip).Length > MaxBundleBytes)
        {
            File.Delete(tempZip);
            throw new InvalidOperationException("Exported bug bundle exceeded the 30 MB cap.");
        }

        File.Move(tempZip, outputZipPath, overwrite: true);
        return outputZipPath;
    }

    /// <summary>A failed task has no artifacts, so its folder is only known from its settings.</summary>
    private static string? ReadTaskOutputDirectory(TaskRecord? task)
    {
        if (task is null)
        {
            return null;
        }

        try
        {
            using JsonDocument intent = JsonDocument.Parse(task.EffectiveIntentJson);
            return intent.RootElement.ValueKind == JsonValueKind.Object
                && intent.RootElement.TryGetProperty("outputDirectory", out JsonElement folder)
                && folder.ValueKind == JsonValueKind.String
                    ? folder.GetString()
                    : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task WriteEntryAsync(ZipArchive archive, string entryName, string content, CancellationToken ct)
    {
        ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        await using Stream stream = entry.Open();
        byte[] bytes = Utf8NoBom.GetBytes(content);
        await stream.WriteAsync(bytes, ct).ConfigureAwait(false);
    }

    private static string TruncateTail(string text, int maxChars) =>
        text.Length <= maxChars ? text : text[^maxChars..];
}
