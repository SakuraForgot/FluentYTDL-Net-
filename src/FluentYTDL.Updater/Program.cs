using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FluentYTDL.Updater;

internal static class Program
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static int Main(string[] args)
    {
        try
        {
            return Run(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[FluentYTDL.Updater] Fatal error: {ex}");
            return 1;
        }
    }

    private static int Run(string[] args)
    {
        string? appRootRaw = GetArg(args, "--app-root");
        string? stageDirRaw = GetArg(args, "--stage-dir");
        string? launchExeRaw = GetArg(args, "--launch-exe");
        string? dataRootRaw = GetArg(args, "--data-root");
        int? waitPid = int.TryParse(GetArg(args, "--pid"), out int p) ? p : null;
        int watchdogSec = int.TryParse(GetArg(args, "--watchdog-seconds"), out int w) && w > 0 ? w : 90;
        bool noRelaunchOnRollback = HasFlag(args, "--no-relaunch-on-rollback");

        if (string.IsNullOrWhiteSpace(appRootRaw) || string.IsNullOrWhiteSpace(stageDirRaw) || string.IsNullOrWhiteSpace(launchExeRaw))
        {
            Console.Error.WriteLine("Usage: FluentYTDL.Updater --app-root <dir> --stage-dir <dir> --launch-exe <exe> [--pid <id>] [--data-root <dir>] [--watchdog-seconds <sec>]");
            return 1;
        }

        string appRoot = Path.GetFullPath(appRootRaw.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string stageDir = Path.GetFullPath(stageDirRaw.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        string launchExe = Path.GetFullPath(launchExeRaw);
        string dataRoot = string.IsNullOrWhiteSpace(dataRootRaw)
            ? Path.Combine(appRoot, "data")
            : Path.GetFullPath(dataRootRaw.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

        string tempDir = Path.Combine(dataRoot, "temp");
        string logsDir = Path.Combine(dataRoot, "logs");
        Directory.CreateDirectory(tempDir);
        Directory.CreateDirectory(logsDir);

        WaitForParentProcessExit(waitPid);
        CleanupOldRenamedUpdaterBinaries(appRoot);

        List<string> relativePaths = ResolveManagedRelativePaths(stageDir);
        string backupDir = Path.Combine(tempDir, $"rollback_backup_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}_{Guid.NewGuid():N}"[..36]);
        Directory.CreateDirectory(backupDir);

        List<string> backedUpPaths = [];
        List<string> addedPaths = [];

        try
        {
            ApplyStagedFiles(appRoot, stageDir, relativePaths, backupDir, backedUpPaths, addedPaths);
        }
        catch (Exception ex)
        {
            RestoreBackup(appRoot, backupDir, backedUpPaths, addedPaths);
            WriteRollbackReport(logsDir, $"stage_copy_failed: {ex.Message}", backedUpPaths.Count);
            if (!noRelaunchOnRollback)
            {
                TryLaunchApp(appRoot, dataRoot, launchExe);
            }

            return 2;
        }

        string sentinelPath = Path.Combine(dataRoot, ".update_ready");
        DeleteFileQuietly(sentinelPath);

        Process? child = TryLaunchApp(appRoot, dataRoot, launchExe);
        if (child is null)
        {
            RestoreBackup(appRoot, backupDir, backedUpPaths, addedPaths);
            WriteRollbackReport(logsDir, "launch_failed", backedUpPaths.Count);
            return 2;
        }

        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddSeconds(watchdogSec);
        bool succeeded = false;
        string failureReason = "watchdog_timeout";

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (File.Exists(sentinelPath))
            {
                succeeded = true;
                break;
            }

            if (child.HasExited)
            {
                // Give a brief grace check in case sentinel was flushed immediately before exit.
                Thread.Sleep(250);
                if (File.Exists(sentinelPath))
                {
                    succeeded = true;
                    break;
                }

                failureReason = $"child_exited_early_code_{child.ExitCode}";
                break;
            }

            Thread.Sleep(250);
        }

        if (succeeded)
        {
            DeleteDirectoryQuietly(backupDir);
            DeleteDirectoryQuietly(stageDir);
            return 0;
        }

        try
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                child.WaitForExit(5000);
            }
        }
        catch
        {
            // Best effort process termination before rollback.
        }
        finally
        {
            child.Dispose();
        }

        RestoreBackup(appRoot, backupDir, backedUpPaths, addedPaths);
        WriteRollbackReport(logsDir, failureReason, backedUpPaths.Count);
        DeleteFileQuietly(sentinelPath);

        if (!noRelaunchOnRollback)
        {
            TryLaunchApp(appRoot, dataRoot, launchExe);
        }

        return 2;
    }

    private static void WaitForParentProcessExit(int? pid)
    {
        if (!pid.HasValue || pid.Value <= 0)
        {
            return;
        }

        try
        {
            using Process proc = Process.GetProcessById(pid.Value);
            proc.WaitForExit(30_000);
        }
        catch
        {
            // Parent process already exited.
        }
    }

    private static List<string> ResolveManagedRelativePaths(string stageDir)
    {
        string manifestPath = Path.Combine(stageDir, "app-files.manifest.json");
        List<string> results = [];

        if (File.Exists(manifestPath))
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath, Utf8NoBom));
            if (doc.RootElement.TryGetProperty("files", out JsonElement filesEl) && filesEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in filesEl.EnumerateArray())
                {
                    string? rel = item.ValueKind == JsonValueKind.String
                        ? item.GetString()
                        : item.TryGetProperty("path", out JsonElement pEl) ? pEl.GetString() : null;
                    if (!string.IsNullOrWhiteSpace(rel) && IsSafeManagedRelativePath(rel))
                    {
                        results.Add(NormalizeRelativePath(rel));
                    }
                }
            }

            if (!results.Contains("app-files.manifest.json", StringComparer.OrdinalIgnoreCase))
            {
                results.Add("app-files.manifest.json");
            }

            return results;
        }

        foreach (string fullFile in Directory.EnumerateFiles(stageDir, "*", SearchOption.AllDirectories))
        {
            string rel = Path.GetRelativePath(stageDir, fullFile);
            if (IsSafeManagedRelativePath(rel))
            {
                results.Add(NormalizeRelativePath(rel));
            }
        }

        return results;
    }

    private static bool IsSafeManagedRelativePath(string relativePath)
    {
        if (Path.IsPathRooted(relativePath))
        {
            return false;
        }

        string norm = NormalizeRelativePath(relativePath);
        if (norm.StartsWith("..", StringComparison.Ordinal) || norm.Contains($"{Path.DirectorySeparatorChar}..", StringComparison.Ordinal))
        {
            return false;
        }

        string firstSeg = norm.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;
        return !string.Equals(firstSeg, "data", StringComparison.OrdinalIgnoreCase)
               && !string.Equals(firstSeg, "tools", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeRelativePath(string rel) =>
        rel.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar).TrimStart(Path.DirectorySeparatorChar);

    private static void ApplyStagedFiles(
        string appRoot,
        string stageDir,
        IReadOnlyList<string> relativePaths,
        string backupDir,
        List<string> backedUpPaths,
        List<string> addedPaths)
    {
        foreach (string rel in relativePaths)
        {
            string src = Path.GetFullPath(Path.Combine(stageDir, rel));
            string dst = Path.GetFullPath(Path.Combine(appRoot, rel));

            if (!src.StartsWith(stageDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || !dst.StartsWith(appRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Path traversal blocked: {rel}");
            }

            if (!File.Exists(src))
            {
                throw new FileNotFoundException($"Staged file missing: {src}", src);
            }

            string? dstParent = Path.GetDirectoryName(dst);
            if (!string.IsNullOrEmpty(dstParent))
            {
                Directory.CreateDirectory(dstParent);
            }

            if (File.Exists(dst))
            {
                if (FilesHaveIdenticalSha256(src, dst))
                {
                    continue;
                }

                string backupFile = Path.Combine(backupDir, rel);
                string? backupParent = Path.GetDirectoryName(backupFile);
                if (!string.IsNullOrEmpty(backupParent))
                {
                    Directory.CreateDirectory(backupParent);
                }

                File.Copy(dst, backupFile, overwrite: true);
                backedUpPaths.Add(rel);

                try
                {
                    File.Copy(src, dst, overwrite: true);
                }
                catch (IOException)
                {
                    // On Windows, a running EXE/DLL can be renamed to .old so the new version takes its path cleanly.
                    string displaced = dst + ".old";
                    DeleteFileQuietly(displaced);
                    File.Move(dst, displaced, overwrite: true);
                    File.Copy(src, dst, overwrite: true);
                }
            }
            else
            {
                addedPaths.Add(rel);
                File.Copy(src, dst, overwrite: true);
            }
        }
    }

    private static void RestoreBackup(
        string appRoot,
        string backupDir,
        IReadOnlyList<string> backedUpPaths,
        IReadOnlyList<string> addedPaths)
    {
        foreach (string rel in addedPaths)
        {
            DeleteFileQuietly(Path.Combine(appRoot, rel));
        }

        foreach (string rel in backedUpPaths)
        {
            string backupFile = Path.Combine(backupDir, rel);
            string dst = Path.Combine(appRoot, rel);
            if (!File.Exists(backupFile))
            {
                continue;
            }

            try
            {
                File.Copy(backupFile, dst, overwrite: true);
            }
            catch (IOException)
            {
                string displaced = dst + ".old";
                DeleteFileQuietly(displaced);
                File.Move(dst, displaced, overwrite: true);
                File.Copy(backupFile, dst, overwrite: true);
            }
        }
    }

    private static Process? TryLaunchApp(string appRoot, string dataRoot, string launchExe)
    {
        if (!File.Exists(launchExe))
        {
            return null;
        }

        string defaultDataRoot = Path.Combine(appRoot, "data");
        bool needsOverride = !string.Equals(
            Path.GetFullPath(dataRoot),
            Path.GetFullPath(defaultDataRoot),
            StringComparison.OrdinalIgnoreCase);

        var psi = new ProcessStartInfo
        {
            FileName = launchExe,
            WorkingDirectory = appRoot,
            UseShellExecute = false,
        };
        if (needsOverride)
        {
            psi.ArgumentList.Add("--data-root");
            psi.ArgumentList.Add(dataRoot);
        }

        return Process.Start(psi);
    }

    private static void WriteRollbackReport(string logsDir, string reason, int restoredCount)
    {
        var obj = new JsonObject
        {
            ["rolledBackAtUtc"] = DateTimeOffset.UtcNow.ToString("O"),
            ["reason"] = reason,
            ["restoredFilesCount"] = restoredCount,
        };
        File.WriteAllText(
            Path.Combine(logsDir, "update_rollback_report.json"),
            obj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            Utf8NoBom);
    }

    private static void CleanupOldRenamedUpdaterBinaries(string appRoot)
    {
        foreach (string oldFile in Directory.EnumerateFiles(appRoot, "*.old", SearchOption.TopDirectoryOnly))
        {
            DeleteFileQuietly(oldFile);
        }
    }

    private static bool FilesHaveIdenticalSha256(string pathA, string pathB)
    {
        using var sha = SHA256.Create();
        byte[] hashA;
        byte[] hashB;
        using (FileStream fa = File.OpenRead(pathA))
        {
            hashA = sha.ComputeHash(fa);
        }

        using (FileStream fb = File.OpenRead(pathB))
        {
            hashB = sha.ComputeHash(fb);
        }

        return hashA.AsSpan().SequenceEqual(hashB);
    }

    private static void DeleteFileQuietly(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    private static void DeleteDirectoryQuietly(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
    }

    private static string? GetArg(string[] args, string flag)
    {
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], flag, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
}
