namespace FluentYTDL.Updater;

/// <summary>File operations that survive a power loss: content is on the disk before anything refers to it.</summary>
internal static class DurableFiles
{
    /// <summary>Virus scanners and programs that are just closing hold files for a moment.</summary>
    private static readonly TimeSpan RetryFor = TimeSpan.FromSeconds(10);

    public static void Copy(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        using FileStream from = File.OpenRead(source);
        using var to = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None);
        from.CopyTo(to);
        to.Flush(flushToDisk: true);
    }

    /// <summary>The file has either its old or its new content, never half of it.</summary>
    public static void WriteAllBytes(string path, byte[] content)
    {
        string unfinished = path + ".tmp";
        using (var stream = new FileStream(unfinished, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(content);
            stream.Flush(flushToDisk: true);
        }

        Move(unfinished, path);
    }

    /// <summary>Within one drive this is a rename: it happens completely or not at all.</summary>
    public static void Move(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Retry(() =>
        {
            ClearReadOnly(target);
            File.Move(source, target, overwrite: true);
        });
    }

    public static void Delete(string path) => Retry(() =>
    {
        ClearReadOnly(path);
        File.Delete(path);
    });

    public static void DeleteDirectoryQuietly(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Only leftovers; the next update removes them.
        }
    }

    private static void ClearReadOnly(string path)
    {
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    private static void Retry(Action action)
    {
        long giveUpAt = Environment.TickCount64 + (long)RetryFor.TotalMilliseconds;
        while (true)
        {
            try
            {
                action();
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                && ex is not (FileNotFoundException or DirectoryNotFoundException)
                && Environment.TickCount64 < giveUpAt)
            {
                Thread.Sleep(100);
            }
        }
    }
}
