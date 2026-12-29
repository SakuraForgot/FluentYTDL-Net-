using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FluentYTDL.Updater;

/// <summary>
/// Installs an unpacked version and takes it back when it does not start:
/// <c>--app-root &lt;dir&gt; --stage-dir &lt;dir&gt; --launch-exe &lt;exe&gt; [--data-root &lt;dir&gt;] [--pid &lt;id&gt;] [--watchdog-seconds &lt;n&gt;]
/// [--no-relaunch-on-rollback] [--quiet]</c>.
/// Without <c>--stage-dir</c> it repairs an update that was interrupted. That is what happens when the user starts
/// the program after a power loss, see <see cref="UpdateTransaction"/>. The program itself asks for it with
/// <c>--no-launch</c> when it finds such an update after a good start.
/// </summary>
internal static partial class Program
{
    private const int Done = 0;
    private const int Failed = 1;
    private const int RolledBack = 2;
    private const uint FailCriticalErrors = 1;
    private const uint ErrorIcon = 0x10;

    private static int Main(string[] args)
    {
        // A broken program should fail to start, not wait for someone to close a dialog. Same as SystemErrorDialogs in Core.
        _ = SetErrorMode(FailCriticalErrors);

        string appRoot = FullPath(GetArg(args, "--app-root") ?? AppContext.BaseDirectory);
        string? stageDir = GetArg(args, "--stage-dir") is { } stage ? FullPath(stage) : null;
        string dataRoot = FullPath(GetArg(args, "--data-root") ?? Path.Combine(appRoot, "data"));
        try
        {
            if (stageDir is null)
            {
                dataRoot = UpdateTransaction.FindUnfinished(appRoot)?.Journal.DataRoot ?? dataRoot;
            }

            // Someone who starts the program while it is being updated gets here as well. The other updater starts it when done.
            using var onlyOne = new Mutex(initiallyOwned: false, $@"Local\FluentYTDL.Updater.{Hash(appRoot)}");
            if (!TryOwn(onlyOne))
            {
                return Failed;
            }

            if (IndependentCopy.IsNeeded(appRoot, dataRoot))
            {
                onlyOne.ReleaseMutex();
                IndependentCopy.Start(appRoot, dataRoot, args);
                return Done;
            }

            WaitForExit(GetArg(args, "--starter-pid"));
            if (stageDir is null)
            {
                return Repair(appRoot, startProgram: !args.Contains("--no-launch"));
            }

            string entryExe = Path.GetRelativePath(appRoot, GetArg(args, "--launch-exe") ?? throw new ArgumentException("--launch-exe is missing."));
            return Update(args, appRoot, dataRoot, stageDir, entryExe);
        }
        catch (Exception ex)
        {
            WriteReport(dataRoot, $"updater_failed: {ex.Message}", 0);
            if (stageDir is null && !args.Contains("--quiet"))
            {
                // The user has just started the program and would otherwise see nothing at all.
                _ = MessageBox(
                    0,
                    $"上次更新被中断，恢复旧版本时出错。请重启电脑后再试。\nThe last update was interrupted and could not be undone. Restart the computer and try again.\n\n{ex.Message}",
                    "FluentYTDL",
                    ErrorIcon);
            }

            return Failed;
        }
    }

    private static int Update(string[] args, string appRoot, string dataRoot, string stageDir, string entryExe)
    {
        var program = new ProgramStart(appRoot, dataRoot, entryExe);
        if (!WaitForExit(GetArg(args, "--pid")))
        {
            WriteReport(dataRoot, "app_still_running", 0);
            return RolledBack;
        }

        if (UpdateTransaction.FindUnfinished(appRoot) is { } earlier)
        {
            Settle(earlier, program);
        }

        string? failure = null;
        UpdateTransaction? update = null;
        try
        {
            update = UpdateTransaction.Prepare(appRoot, stageDir, entryExe, dataRoot);
            program.ForgetReady();
            update.Apply();
        }
        catch (Exception ex)
        {
            failure = $"stage_copy_failed: {ex.Message}";
        }

        int seconds = int.TryParse(GetArg(args, "--watchdog-seconds"), out int given) && given > 0 ? given : 90;
        failure ??= program.StartAndWatch(TimeSpan.FromSeconds(seconds));
        if (failure is null)
        {
            update!.Commit();
            DurableFiles.DeleteDirectoryQuietly(stageDir);
            return Done;
        }

        Undo(update, appRoot, dataRoot, failure);
        if (!args.Contains("--no-relaunch-on-rollback"))
        {
            program.TryStart()?.Dispose();
        }

        return RolledBack;
    }

    private static int Repair(string appRoot, bool startProgram)
    {
        if (UpdateTransaction.FindUnfinished(appRoot) is not { } unfinished)
        {
            return Done;
        }

        var program = new ProgramStart(appRoot, unfinished.Journal.DataRoot, unfinished.Journal.EntryExe);
        Settle(unfinished, program);
        if (startProgram)
        {
            program.TryStart()?.Dispose();
        }

        return Done;
    }

    /// <summary>Keeps the new version only if it is complete and has started well once.</summary>
    private static void Settle(UpdateTransaction unfinished, ProgramStart program)
    {
        if (unfinished.Journal.AllReplaced && program.IsReady)
        {
            unfinished.Commit();
        }
        else
        {
            unfinished.Undo();
            WriteReport(unfinished.Journal.DataRoot, "interrupted", CountRestored(unfinished));
        }
    }

    private static void Undo(UpdateTransaction? update, string appRoot, string dataRoot, string failure)
    {
        if (update is null)
        {
            // Nothing was changed yet, but a partly filled folder may be left.
            DurableFiles.DeleteDirectoryQuietly(Path.Combine(appRoot, UpdateTransaction.WorkFolderName));
        }
        else if (UpdateTransaction.FindUnfinished(appRoot) is null)
        {
            update.Discard();
        }
        else
        {
            update.Undo();
        }

        WriteReport(dataRoot, failure, update is null ? 0 : CountRestored(update));
    }

    private static int CountRestored(UpdateTransaction update) => update.Journal.Replaced.Count + update.Journal.Removed.Count + 1;

    private static void WriteReport(string dataRoot, string reason, int restored)
    {
        try
        {
            string logs = Path.Combine(dataRoot, "logs");
            Directory.CreateDirectory(logs);
            var report = new RollbackReport(DateTimeOffset.UtcNow, reason, restored);
            File.WriteAllBytes(
                Path.Combine(logs, "update_rollback_report.json"),
                JsonSerializer.SerializeToUtf8Bytes(report, UpdaterJson.Default.RollbackReport));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The report only explains what happened.
        }
    }

    private static bool WaitForExit(string? pid)
    {
        if (!int.TryParse(pid, out int id))
        {
            return true;
        }

        try
        {
            using Process process = Process.GetProcessById(id);
            return process.WaitForExit(30_000);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static bool TryOwn(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            return true;
        }
    }

    private static string FullPath(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static string Hash(string appRoot) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(appRoot.ToUpperInvariant())))[..16];

    private static string? GetArg(string[] args, string flag)
    {
        int at = Array.IndexOf(args, flag);
        return at >= 0 && at < args.Length - 1 ? args[at + 1] : null;
    }

    [LibraryImport("kernel32.dll")]
    private static partial uint SetErrorMode(uint mode);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);
}
