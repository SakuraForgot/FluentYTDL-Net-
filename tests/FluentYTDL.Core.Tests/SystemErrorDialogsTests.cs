using System.Runtime.InteropServices;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Tests;

public sealed class SystemErrorDialogsTests
{
    [Fact]
    public void Disable_LetsStartingABrokenProgramFail_InsteadOfWaitingForADialog()
    {
        SystemErrorDialogs.Disable();
        string file = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.exe");
        File.WriteAllText(file, "not a program");
        try
        {
            // Without the call Windows shows "Unsupported 16-Bit Application" and waits, so the setting is checked first.
            Assert.Equal(1u, GetErrorMode() & 1u);
            Assert.ThrowsAny<System.ComponentModel.Win32Exception>(() =>
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = false }));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern uint GetErrorMode();
}
