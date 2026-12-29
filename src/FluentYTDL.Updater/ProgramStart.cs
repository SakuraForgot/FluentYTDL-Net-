using System.ComponentModel;
using System.Diagnostics;

namespace FluentYTDL.Updater;

/// <summary>Starts the program and waits until it says that it works, by writing <c>.update_ready</c> into its data folder.</summary>
internal sealed class ProgramStart(string appRoot, string dataRoot, string entryExe)
{
    private string ReadyFile => Path.Combine(dataRoot, ".update_ready");

    /// <summary>The program has reported a good start since <see cref="ForgetReady"/>.</summary>
    public bool IsReady => File.Exists(ReadyFile);

    public void ForgetReady() => DurableFiles.Delete(ReadyFile);

    public Process? TryStart()
    {
        var start = new ProcessStartInfo(Path.Combine(appRoot, entryExe)) { WorkingDirectory = appRoot, UseShellExecute = false };
        if (!string.Equals(dataRoot, Path.Combine(appRoot, "data"), StringComparison.OrdinalIgnoreCase))
        {
            start.ArgumentList.Add("--data-root");
            start.ArgumentList.Add(dataRoot);
        }

        try
        {
            return Process.Start(start);
        }
        catch (Win32Exception)
        {
            return null;
        }
    }

    /// <returns>Null when it works, otherwise why not. It is no longer running then.</returns>
    public string? StartAndWatch(TimeSpan limit)
    {
        using Process? program = TryStart();
        if (program is null)
        {
            return "launch_failed";
        }

        var elapsed = Stopwatch.StartNew();
        while (elapsed.Elapsed < limit)
        {
            // Looked at before the file, which may be written right before the end.
            bool exited = program.HasExited;
            if (IsReady)
            {
                return null;
            }

            if (exited)
            {
                return $"child_exited_early_code_{program.ExitCode}";
            }

            Thread.Sleep(100);
        }

        try
        {
            program.Kill(entireProcessTree: true);
            program.WaitForExit(5000);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
        {
            // Files it still holds are waited for when they are put back.
        }

        return "watchdog_timeout";
    }
}
