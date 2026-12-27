using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentYTDL.Core.Toolchain;
using Microsoft.Win32;

namespace FluentYTDL.Core.Runtime;

/// <summary>
/// Option B green-portable OS integration: in-app toggleable Desktop/Start Menu <c>.lnk</c> shortcuts
/// and HKCU user <c>PATH</c> registration for bundled <c>tools\*</c> binaries (cleaning legacy <c>bin\*</c> entries).
/// </summary>
[SupportedOSPlatform("windows")]
public static class ShellIntegrationService
{
    private const string ShortcutFileName = "FluentYTDL.lnk";
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");

    public static string GetDesktopShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), ShortcutFileName);

    public static string GetStartMenuShortcutPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), ShortcutFileName);

    public static void SetShortcutEnabled(string lnkPath, bool enabled, string targetExePath, string workingDirectory, string? iconPath = null)
    {
        if (!enabled)
        {
            if (File.Exists(lnkPath))
            {
                File.Delete(lnkPath);
            }

            return;
        }

        string? parent = Path.GetDirectoryName(lnkPath);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        Type shellLinkType = Type.GetTypeFromCLSID(ClsidShellLink)
            ?? throw new InvalidOperationException("ShellLink COM CLSID unavailable.");
        object comObj = Activator.CreateInstance(shellLinkType)
            ?? throw new InvalidOperationException("Failed to instantiate IShellLinkW.");

        try
        {
            var link = (IShellLinkW)comObj;
            link.SetPath(targetExePath);
            link.SetWorkingDirectory(workingDirectory);
            link.SetDescription("FluentYTDL — Modern YouTube Downloader");
            if (!string.IsNullOrWhiteSpace(iconPath) && File.Exists(iconPath))
            {
                link.SetIconLocation(iconPath, 0);
            }

            var persist = (IPersistFile)comObj;
            persist.Save(lnkPath, fRemember: true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(comObj);
        }
    }

    public static IReadOnlyList<string> GetManagedToolPathDirectories(AppPaths paths)
    {
        // Only one of the yt-dlp cores can answer to "yt-dlp" on the command line.
        var toolPaths = new ToolPaths(paths);
        IEnumerable<string> ytDlp = YtDlpCores.All
            .Where(core => File.Exists(toolPaths.GetYtDlpPath(core)))
            .Select(toolPaths.GetYtDlpDirectory)
            .Take(1);
        string[] subdirs = ["ffmpeg", "deno", "atomicparsley"];
        return ytDlp
            .Concat(subdirs.Select(sub => Path.Combine(paths.ToolsRoot, sub)).Where(Directory.Exists))
            .ToArray();
    }

    public static void SetToolsInUserPath(AppPaths paths, bool enabled)
    {
        using RegistryKey? envKey = Registry.CurrentUser.OpenSubKey("Environment", writable: true)
            ?? Registry.CurrentUser.CreateSubKey("Environment", writable: true);
        if (envKey is null)
        {
            return;
        }

        string currentRaw = envKey.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames) as string
            ?? string.Empty;

        List<string> entries = currentRaw
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        // Always strip previous FluentYTDL tools/* or legacy bin/* entries under this AppRoot to stay idempotent.
        string toolsPrefix = Path.GetFullPath(paths.ToolsRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string legacyBinPrefix = Path.Combine(paths.AppRoot, "bin").TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        entries.RemoveAll(e =>
        {
            string expanded = Environment.ExpandEnvironmentVariables(e).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return expanded.StartsWith(toolsPrefix, StringComparison.OrdinalIgnoreCase)
                || expanded.StartsWith(legacyBinPrefix, StringComparison.OrdinalIgnoreCase);
        });

        if (enabled)
        {
            foreach (string toolDir in GetManagedToolPathDirectories(paths))
            {
                if (!entries.Any(existing => string.Equals(existing, toolDir, StringComparison.OrdinalIgnoreCase)))
                {
                    entries.Add(toolDir);
                }
            }
        }

        string updated = string.Join(';', entries);
        if (!string.Equals(currentRaw, updated, StringComparison.Ordinal))
        {
            envKey.SetValue("Path", updated, RegistryValueKind.ExpandString);
            _ = SendMessageTimeoutW(0xFFFF, 0x001A, 0, "Environment", 0x0002, 2000, out _);
        }
    }

    public static bool AreToolsInUserPath(AppPaths paths)
    {
        using RegistryKey? envKey = Registry.CurrentUser.OpenSubKey("Environment", writable: false);
        string? raw = envKey?.GetValue("Path", string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string toolsPrefix = Path.GetFullPath(paths.ToolsRoot).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(e => (Environment.ExpandEnvironmentVariables(e).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar)
                .StartsWith(toolsPrefix, StringComparison.OrdinalIgnoreCase));
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern nint SendMessageTimeoutW(
        nint hWnd,
        uint msg,
        nuint wParam,
        string lParam,
        uint fuFlags,
        uint uTimeout,
        out nuint lpdwResult);

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszFile, int cchMaxPath, nint pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010B-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig]
        int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}
