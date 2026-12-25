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

        string tempZip = outputZipPath + ".tmp";
        if (File.Exists(tempZip))
        {
            File.Delete(tempZip);
        }

        await using (var fs = new FileStream(tempZip, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false, Utf8NoBom))
        {
            AppSettings safeSettings = settings with
            {
                ProxyAddress = SensitiveDataRedactor.Redact(settings.ProxyAddress),
                CustomDiscoveryArgs = SensitiveDataRedactor.Redact(settings.CustomDiscoveryArgs),
                CustomDownloadArgs = SensitiveDataRedactor.Redact(settings.CustomDownloadArgs),
                DefaultPreset = settings.DefaultPreset with
                {
                    OutputDirectory = SensitiveDataRedactor.Redact(settings.DefaultPreset.OutputDirectory),
                }
            };
            await WriteEntryAsync(
                archive,
                "settings.redacted.json",
                JsonSerializer.Serialize(safeSettings, AppJsonContext.Default.AppSettings),
                ct).ConfigureAwait(false);

            string toolsJson = JsonSerializer.Serialize(
                tools.Select(t => t with { ExecutablePath = SensitiveDataRedactor.Redact(t.ExecutablePath) }).ToArray(),
                typeof(ToolStatusRecord[]),
                AppJsonContext.Default);
            await WriteEntryAsync(archive, "toolchain.json", toolsJson, ct).ConfigureAwait(false);

            if (focusTask is not null)
            {
                TaskRecord safeTask = focusTask with
                {
                    Url = SensitiveDataRedactor.Redact(focusTask.Url),
                    NormalizedUrl = SensitiveDataRedactor.Redact(focusTask.NormalizedUrl),
                    FailureLogPath = SensitiveDataRedactor.Redact(focusTask.FailureLogPath),
                    Artifacts = focusTask.Artifacts
                        .Select(a => a with { FullPath = SensitiveDataRedactor.Redact(a.FullPath) })
                        .ToArray(),
                };
                await WriteEntryAsync(
                    archive,
                    "task.json",
                    JsonSerializer.Serialize(safeTask, AppJsonContext.Default.TaskRecord),
                    ct).ConfigureAwait(false);

                if (!string.IsNullOrWhiteSpace(focusTask.FailureLogPath) && File.Exists(focusTask.FailureLogPath))
                {
                    string rawLog = await File.ReadAllTextAsync(focusTask.FailureLogPath, Encoding.UTF8, ct).ConfigureAwait(false);
                    string redactedLog = SensitiveDataRedactor.Redact(TruncateTail(rawLog, 4 * 1024 * 1024));
                    await WriteEntryAsync(archive, "task.ytdlp.log", redactedLog, ct).ConfigureAwait(false);
                }
            }

            var recentEntries = observability.GetRecentEntries(1000);
            var sb = new StringBuilder();
            foreach (var entry in recentEntries)
            {
                sb.AppendLine(JsonSerializer.Serialize(entry, AppJsonContext.Default.TraceLogEntry));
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
                    string truncated = SensitiveDataRedactor.Redact(TruncateTail(text, 4 * 1024 * 1024));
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
