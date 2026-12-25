using System.Globalization;
using System.Runtime.InteropServices;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Settings;
using Microsoft.Win32;

namespace FluentYTDL.Host;

/// <summary>
/// Reads the Windows app theme and accent colour. Every read is best-effort: failures yield
/// light theme / null accent instead of throwing.
/// </summary>
internal static class SystemAppearance
{
    public const int WmSettingChange = 0x001A;
    public const int WmDwmColorizationColorChanged = 0x0320;
    public const int WmThemeChanged = 0x031A;

    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string DwmKey = @"Software\Microsoft\Windows\DWM";

    /// <summary>Resolves the effective dark flag for a theme setting; <see cref="AppThemeMode.System"/> follows Windows.</summary>
    public static bool ResolveIsDark(AppThemeMode mode) => mode switch
    {
        AppThemeMode.Dark => true,
        AppThemeMode.Light => false,
        _ => PrefersDark(),
    };

    /// <summary>
    /// <c>HKCU\...\Themes\Personalize\AppsUseLightTheme</c> == 0 means dark. Missing/unreadable → light.
    /// </summary>
    public static bool PrefersDark()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// The user's accent colour as <c>#RRGGBB</c>, or null. Prefers <c>HKCU\Software\Microsoft\Windows\DWM\AccentColor</c>
    /// (ABGR DWORD; this is the actual Settings → Personalization accent, also when it is not shown on title bars),
    /// falling back to <c>DwmGetColorizationColor</c> (ARGB; the frame colorization, alpha dropped).
    /// </summary>
    public static string? GetAccentColor()
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(DwmKey);
            if (key?.GetValue("AccentColor") is int abgr)
            {
                uint v = unchecked((uint)abgr);
                return FormatRgb((byte)(v & 0xFF), (byte)((v >> 8) & 0xFF), (byte)((v >> 16) & 0xFF));
            }
        }
        catch
        {
            // Fall through to DWM.
        }

        try
        {
            if (DwmGetColorizationColor(out uint argb, out _) == 0)
            {
                return FormatRgb((byte)((argb >> 16) & 0xFF), (byte)((argb >> 8) & 0xFF), (byte)(argb & 0xFF));
            }
        }
        catch
        {
            // dwmapi unavailable.
        }

        return null;
    }

    public static SystemAppearancePayload Read() => new(GetAccentColor(), PrefersDark());

    /// <summary>True for setting-change broadcasts that can affect the accent colour or app theme.</summary>
    public static bool IsAppearanceMessage(ref Message m)
    {
        if (m.Msg is WmDwmColorizationColorChanged or WmThemeChanged)
        {
            return true;
        }

        if (m.Msg != WmSettingChange)
        {
            return false;
        }

        if (m.LParam == IntPtr.Zero)
        {
            return true;
        }

        try
        {
            string? area = Marshal.PtrToStringUni(m.LParam);
            return string.IsNullOrEmpty(area)
                || string.Equals(area, "ImmersiveColorSet", StringComparison.OrdinalIgnoreCase)
                || string.Equals(area, "WindowsThemeElement", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    private static string FormatRgb(byte r, byte g, byte b) =>
        string.Create(CultureInfo.InvariantCulture, $"#{r:X2}{g:X2}{b:X2}");

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetColorizationColor(out uint pcrColorization, [MarshalAs(UnmanagedType.Bool)] out bool pfOpaqueBlend);
}
