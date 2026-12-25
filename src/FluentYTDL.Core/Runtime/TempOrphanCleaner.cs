namespace FluentYTDL.Core.Runtime;

public sealed record TempCleanupReport(int RemovedDirectories, int RemovedFiles, int SkippedLockedEntries);

/// <summary>
/// Sweeps <c>&lt;AppRoot&gt;\data\temp</c> for PyInstaller <c>_MEI*</c> orphan folders left by Job Object kills,
/// throwaway Netscape cookie runfiles, and expired temporary probe scripts.
/// </summary>
public static class TempOrphanCleaner
{
    public static TempCleanupReport CleanOrphans(AppPaths paths, TimeSpan? staleAgeThreshold = null)
    {
        if (!Directory.Exists(paths.TempDir))
        {
            return new TempCleanupReport(0, 0, 0);
        }

        DateTimeOffset cutoff = DateTimeOffset.UtcNow - (staleAgeThreshold ?? TimeSpan.Zero);
        int removedDirs = 0;
        int removedFiles = 0;
        int skipped = 0;

        foreach (string dir in Directory.EnumerateDirectories(paths.TempDir))
        {
            string name = Path.GetFileName(dir);
            if (!name.StartsWith("_MEI", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith("ytdlp_probe_", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (staleAgeThreshold.HasValue && new DirectoryInfo(dir).LastWriteTimeUtc > cutoff.UtcDateTime)
            {
                continue;
            }

            if (TryDeleteDirectory(dir))
            {
                removedDirs++;
            }
            else
            {
                skipped++;
            }
        }

        foreach (string file in Directory.EnumerateFiles(paths.TempDir))
        {
            string name = Path.GetFileName(file);
            if (!name.StartsWith("cookies_run_", StringComparison.OrdinalIgnoreCase) &&
                !name.StartsWith("pot_probe_", StringComparison.OrdinalIgnoreCase) &&
                !name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (staleAgeThreshold.HasValue && new FileInfo(file).LastWriteTimeUtc > cutoff.UtcDateTime)
            {
                continue;
            }

            if (TryDeleteFile(file))
            {
                removedFiles++;
            }
            else
            {
                skipped++;
            }
        }

        return new TempCleanupReport(removedDirs, removedFiles, skipped);
    }

    private static bool TryDeleteDirectory(string path)
    {
        try
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(entry, FileAttributes.Normal);
            }

            Directory.Delete(path, recursive: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static bool TryDeleteFile(string path)
    {
        try
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
