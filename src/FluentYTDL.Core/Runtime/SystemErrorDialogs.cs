using System.Runtime.InteropServices;

namespace FluentYTDL.Core.Runtime;

/// <summary>
/// Windows answers the start of a file that is no program with a dialog ("Unsupported 16-Bit Application"), and the
/// start does not return until someone closes it. A damaged tool would hold up the whole program that way.
/// </summary>
public static class SystemErrorDialogs
{
    private const uint FailCriticalErrors = 1;

    /// <summary>For this process and the ones it starts: such a start fails right away instead.</summary>
    public static void Disable()
    {
        if (OperatingSystem.IsWindows())
        {
            _ = SetErrorMode(FailCriticalErrors);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint mode);
}
