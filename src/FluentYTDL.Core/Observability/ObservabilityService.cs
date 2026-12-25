using System.IO.Compression;
using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Observability;

/// <summary>
/// 5-level tracing logger (<c>session -> flow -> task -> run -> attempt</c>) writing desensitized
/// JSONL files inside <c>&lt;AppRoot&gt;\data\logs\</c>, retention-capped at 14 days / 200 MB,
/// plus in-memory ring buffer for live UI streaming and per-task failure <c>.ytdlp.log</c> capture.
/// </summary>
public sealed class ObservabilityService : IDisposable
{
    private const int RingCapacity = 1000;
    private const long MaxTotalLogBytes = 200L * 1024L * 1024L;
    private const int RetentionDays = 14;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly AppPaths _paths;
    private readonly Lock _gate = new();
    private readonly Queue<TraceLogEntry> _ring = new(RingCapacity);
    private long _seq;

    public ObservabilityService(AppPaths paths, string? sessionId = null)
    {
        _paths = paths;
        _paths.EnsureCreated();
        SessionId = string.IsNullOrWhiteSpace(sessionId) ? Guid.NewGuid().ToString("N")[..12] : sessionId;
        CleanupOldLogs();
        PreloadRecentEntries();
    }

    public string SessionId { get; }

    public event Action<TraceLogEntry>? EntryLogged;

    public TraceLogEntry Log(
        TraceLogLevel level,
        string category,
        string message,
        string? flowId = null,
        string? taskId = null,
        string? runId = null,
        string? attemptId = null)
    {
        string safeMessage = SensitiveDataRedactor.Redact(message);
        TraceLogEntry entry;
        string logFilePath = Path.Combine(_paths.LogsDir, $"app-{DateTimeOffset.UtcNow:yyyyMMdd}.jsonl");

        lock (_gate)
        {
            long seq = Interlocked.Increment(ref _seq);
            entry = new TraceLogEntry(
                seq,
                DateTimeOffset.UtcNow,
                level,
                SessionId,
                flowId,
                taskId,
                runId,
                attemptId,
                category,
                safeMessage);

            if (_ring.Count >= RingCapacity)
            {
                _ring.Dequeue();
            }

            _ring.Enqueue(entry);
            string line = JsonSerializer.Serialize(entry, AppJsonContext.Default.TraceLogEntry) + Environment.NewLine;
            File.AppendAllText(logFilePath, line, Utf8NoBom);
        }

        EntryLogged?.Invoke(entry);
        return entry;
    }

    public IReadOnlyList<TraceLogEntry> GetRecentEntries(int maxCount = 200)
    {
        lock (_gate)
        {
            if (maxCount >= _ring.Count)
            {
                return [.. _ring];
            }

            return _ring.Skip(_ring.Count - maxCount).ToArray();
        }
    }

    public static string ExtractCompactErrorSummary(string? rawOutput, int maxLines = 4)
    {
        if (string.IsNullOrWhiteSpace(rawOutput))
        {
            return "(no output)";
        }

        string[] allLines = rawOutput
            .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (allLines.Length == 0)
        {
            return "(no output)";
        }

        List<string> highlighted = [];
        foreach (string line in allLines)
        {
            if (line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase)
                || line.StartsWith("WARNING:", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Exception", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Traceback", StringComparison.OrdinalIgnoreCase)
                || line.Contains("HTTP Error", StringComparison.OrdinalIgnoreCase)
                || line.Contains("timed out", StringComparison.OrdinalIgnoreCase)
                || line.Contains("Forbidden", StringComparison.OrdinalIgnoreCase))
            {
                highlighted.Add(line);
            }
        }

        IEnumerable<string> selected = highlighted.Count > 0 ? highlighted : allLines;
        string[] tail = selected.TakeLast(Math.Max(1, maxLines)).ToArray();
        string joined = string.Join('\n', tail);
        return joined.Length > 1200 ? joined[..1200] + "..." : joined;
    }

    private void PreloadRecentEntries()
    {
        if (!Directory.Exists(_paths.LogsDir))
        {
            return;
        }

        FileInfo[] files = new DirectoryInfo(_paths.LogsDir)
            .GetFiles("app-*.jsonl", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (files.Length == 0)
        {
            return;
        }

        lock (_gate)
        {
            foreach (FileInfo file in files.TakeLast(3))
            {
                try
                {
                    foreach (string rawLine in File.ReadLines(file.FullName, Utf8NoBom))
                    {
                        if (string.IsNullOrWhiteSpace(rawLine))
                        {
                            continue;
                        }

                        try
                        {
                            TraceLogEntry? parsed = JsonSerializer.Deserialize(rawLine, AppJsonContext.Default.TraceLogEntry);
                            if (parsed is null)
                            {
                                continue;
                            }

                            long nextSeq = Interlocked.Increment(ref _seq);
                            TraceLogEntry normalized = parsed with { Seq = nextSeq };
                            if (_ring.Count >= RingCapacity)
                            {
                                _ring.Dequeue();
                            }

                            _ring.Enqueue(normalized);
                        }
                        catch
                        {
                            // Skip malformed log line during best-effort preload.
                        }
                    }
                }
                catch
                {
                    // Skip unreadable log file during preload.
                }
            }
        }
    }

    public string PersistFailureTaskLog(string taskId, string runId, string rawOutputText)
    {
        string safeName = SanitizeFileToken(taskId);
        string path = Path.Combine(_paths.LogsDir, $"task-{safeName}-{SanitizeFileToken(runId)}.ytdlp.log");
        string safeContent = SensitiveDataRedactor.Redact(rawOutputText);
        File.WriteAllText(path, safeContent, Utf8NoBom);
        return path;
    }

    public void CleanupOldLogs()
    {
        if (!Directory.Exists(_paths.LogsDir))
        {
            return;
        }

        DateTime cutoffUtc = DateTime.UtcNow.AddDays(-RetentionDays);
        List<FileInfo> files = new DirectoryInfo(_paths.LogsDir)
            .GetFiles("*", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();

        // Compress .jsonl logs older than 2 days that aren't today's log.
        DateTime todayUtc = DateTime.UtcNow.Date;
        foreach (FileInfo file in files)
        {
            if (file.LastWriteTimeUtc < cutoffUtc)
            {
                try { file.Delete(); } catch { /* best effort */ }
                continue;
            }

            if (file.Extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase) &&
                file.LastWriteTimeUtc.Date < todayUtc.AddDays(-1))
            {
                string gzPath = file.FullName + ".gz";
                if (!File.Exists(gzPath))
                {
                    try
                    {
                        using (FileStream src = file.OpenRead())
                        using (FileStream dst = File.Create(gzPath))
                        using (var gz = new GZipStream(dst, CompressionLevel.Optimal))
                        {
                            src.CopyTo(gz);
                        }

                        file.Delete();
                    }
                    catch
                    {
                        // Best effort compression.
                    }
                }
            }
        }

        // Enforce 200 MB total cap (delete oldest first).
        List<FileInfo> remaining = new DirectoryInfo(_paths.LogsDir)
            .GetFiles("*", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();
        long totalBytes = remaining.Sum(f => f.Length);
        for (int i = remaining.Count - 1; i >= 0 && totalBytes > MaxTotalLogBytes; i--)
        {
            try
            {
                long len = remaining[i].Length;
                remaining[i].Delete();
                totalBytes -= len;
            }
            catch
            {
                // Ignore locked current file.
            }
        }
    }

    private static string SanitizeFileToken(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (char c in raw)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
        }

        return sb.Length > 0 ? sb.ToString() : "unknown";
    }

    public void Dispose()
    {
        // Log writes are flushed per append; nothing unmanaged held open.
    }
}
