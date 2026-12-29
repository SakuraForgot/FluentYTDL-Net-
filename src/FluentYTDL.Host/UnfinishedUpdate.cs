using System.ComponentModel;
using System.Diagnostics;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Host;

/// <summary>
/// An update that lost its updater, for example to a power loss, during the first start of the new version leaves its
/// files behind. The updater decides what to do with them; while it is still watching this start, a second one does nothing.
/// </summary>
internal static class UnfinishedUpdate
{
    /// <summary>Call only after this start was reported as good.</summary>
    public static void Settle(AppPaths paths)
    {
        string updater = Path.Combine(paths.AppRoot, "FluentYTDL.Updater.exe");
        if (!File.Exists(Path.Combine(paths.AppRoot, ".update", "journal.json")) || !File.Exists(updater))
        {
            return;
        }

        try
        {
            using Process? process = Process.Start(new ProcessStartInfo(updater, ["--app-root", paths.AppRoot, "--no-launch", "--quiet"])
            {
                UseShellExecute = false,
            });
        }
        catch (Win32Exception)
        {
            // Only leftovers; the next update removes them.
        }
    }
}
