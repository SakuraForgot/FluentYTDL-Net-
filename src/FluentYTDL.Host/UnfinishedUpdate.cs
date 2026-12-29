using System.ComponentModel;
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
        if (!File.Exists(Path.Combine(paths.AppRoot, ".update", "journal.json")))
        {
            return;
        }

        try
        {
            UpdaterProgram.Settle(paths);
        }
        catch (Win32Exception)
        {
            // Only leftovers; the next update removes them.
        }
    }
}
