using System.Security.Cryptography;

namespace FluentYTDL.Updater;

/// <summary>
/// Replaces the files of the program so that an interruption at any point can be undone.
/// <para>
/// Everything is copied to <c>.update</c> beside the program first. While files are being replaced, the program the
/// user starts is this updater under the program's name, so the next start repairs what was left half done. The real
/// one is put back last. Files are only renamed in that phase, which needs no free space and takes a moment.
/// </para>
/// </summary>
internal sealed class UpdateTransaction
{
    public const string WorkFolderName = ".update";

    private readonly string _appRoot;
    private readonly string _workDir;
    private readonly string _journalPath;
    private UpdateJournal _journal;

    private UpdateTransaction(string appRoot, UpdateJournal journal)
    {
        _appRoot = appRoot;
        _workDir = Path.Combine(appRoot, WorkFolderName);
        _journalPath = JournalPath(appRoot);
        _journal = journal;
    }

    public UpdateJournal Journal => _journal;

    /// <summary>An update that was started and neither finished nor undone.</summary>
    public static UpdateTransaction? FindUnfinished(string appRoot) =>
        UpdateJournal.TryRead(JournalPath(appRoot)) is { } journal ? new(appRoot, journal) : null;

    /// <summary>Gets everything ready without changing the program.</summary>
    public static UpdateTransaction Prepare(string appRoot, string stageDir, string entryExe, string dataRoot)
    {
        IReadOnlyList<string> newFiles = AppManifest.Read(stageDir);
        if (!newFiles.Contains(entryExe, StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"The new version does not contain {entryExe}.");
        }

        IEnumerable<string> oldFiles = File.Exists(Path.Combine(appRoot, AppManifest.FileName)) ? AppManifest.Read(appRoot) : [];
        List<string> replaced = [];
        List<string> added = [];
        foreach (string file in newFiles.Where(f => !IsSame(f, entryExe)))
        {
            string current = Path.Combine(appRoot, file);
            if (!File.Exists(current))
            {
                added.Add(file);
            }
            else if (!HaveSameContent(current, Path.Combine(stageDir, file)))
            {
                replaced.Add(file);
            }
        }

        string[] removed = [.. oldFiles.Except(newFiles, StringComparer.OrdinalIgnoreCase)
            .Where(f => File.Exists(Path.Combine(appRoot, f)))];
        var update = new UpdateTransaction(appRoot, new(entryExe, dataRoot, replaced, added, removed, AllReplaced: false));

        update.Discard();
        foreach (string file in replaced.Concat(added).Append(entryExe))
        {
            DurableFiles.Copy(Path.Combine(stageDir, file), update.New(file));
        }

        DurableFiles.Copy(update.Current(entryExe), update.Old(entryExe));
        DurableFiles.Copy(Environment.ProcessPath!, update.StandIn);
        return update;
    }

    public void Apply()
    {
        _journal.Write(_journalPath);
        DurableFiles.Move(StandIn, Current(_journal.EntryExe));

        foreach (string file in _journal.Replaced.Concat(_journal.Removed))
        {
            DurableFiles.Move(Current(file), Old(file));
        }

        foreach (string file in _journal.Replaced.Concat(_journal.Added))
        {
            DurableFiles.Move(New(file), Current(file));
        }

        SetAllReplaced(true);
        DurableFiles.Move(New(_journal.EntryExe), Current(_journal.EntryExe));
    }

    /// <summary>Can itself be interrupted and repeated.</summary>
    public void Undo()
    {
        string entryExe = _journal.EntryExe;
        if (File.Exists(Old(entryExe)))
        {
            if (_journal.AllReplaced)
            {
                DurableFiles.Copy(Environment.ProcessPath!, StandIn);
                DurableFiles.Move(StandIn, Current(entryExe));
                SetAllReplaced(false);
            }

            foreach (string file in _journal.Added.Where(f => File.Exists(Current(f))))
            {
                DurableFiles.Delete(Current(file));
            }

            foreach (string file in _journal.Replaced.Concat(_journal.Removed).Where(f => File.Exists(Old(f))))
            {
                DurableFiles.Move(Old(file), Current(file));
            }

            RemoveEmptyFolders(_journal.Added);
            // Interrupted before the first change, it is still the real one, and may be running.
            if (!HaveSameContent(Old(entryExe), Current(entryExe)))
            {
                DurableFiles.Move(Old(entryExe), Current(entryExe));
            }
        }

        Discard();
    }

    /// <summary>The new version stays.</summary>
    public void Commit()
    {
        RemoveEmptyFolders(_journal.Removed);
        Discard();
    }

    /// <summary>The journal goes first: without it nobody tries to restore from an incomplete copy.</summary>
    public void Discard()
    {
        if (Directory.Exists(_workDir))
        {
            DurableFiles.Delete(_journalPath);
            DurableFiles.DeleteDirectoryQuietly(_workDir);
        }
    }

    private static string JournalPath(string appRoot) => Path.Combine(appRoot, WorkFolderName, "journal.json");

    private string StandIn => Path.Combine(_workDir, "stand-in.exe");

    private string New(string file) => Path.Combine(_workDir, "new", file);

    private string Old(string file) => Path.Combine(_workDir, "old", file);

    private string Current(string file) => Path.Combine(_appRoot, file);

    private void SetAllReplaced(bool value)
    {
        _journal = _journal with { AllReplaced = value };
        _journal.Write(_journalPath);
    }

    private void RemoveEmptyFolders(IEnumerable<string> formerFiles)
    {
        foreach (string file in formerFiles)
        {
            for (string? dir = Path.GetDirectoryName(file); !string.IsNullOrEmpty(dir); dir = Path.GetDirectoryName(dir))
            {
                string full = Path.Combine(_appRoot, dir);
                if (!Directory.Exists(full))
                {
                    continue;
                }

                if (Directory.EnumerateFileSystemEntries(full).Any())
                {
                    break;
                }

                try
                {
                    Directory.Delete(full);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    break;
                }
            }
        }
    }

    private static bool IsSame(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool HaveSameContent(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length)
        {
            return false;
        }

        using FileStream first = File.OpenRead(a);
        using FileStream second = File.OpenRead(b);
        return SHA256.HashData(first).AsSpan().SequenceEqual(SHA256.HashData(second));
    }
}
