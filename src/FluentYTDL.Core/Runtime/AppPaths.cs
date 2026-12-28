using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace FluentYTDL.Core.Runtime;

/// <summary>
/// Resolves all strictly self-contained directories under <see cref="AppRoot"/>\data
/// and separates OS user media output (<c>Downloads\FluentYTDL</c>) via KnownFolder API.
/// Never reads or falls back to %APPDATA%, %LOCALAPPDATA%, ~/Documents, or system %TEMP%.
/// </summary>
public sealed class AppPaths
{
    private static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

    public AppPaths(string appRoot, string? dataRootOverride = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(appRoot);
        AppRoot = Path.GetFullPath(appRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        DataRoot = string.IsNullOrWhiteSpace(dataRootOverride)
            ? Path.Combine(AppRoot, "data")
            : Path.GetFullPath(dataRootOverride.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        ConfigDir = Path.Combine(DataRoot, "config");
        DbDir = Path.Combine(DataRoot, "db");
        LogsDir = Path.Combine(DataRoot, "logs");
        AuthDir = Path.Combine(DataRoot, "auth");
        WebView2UiDir = Path.Combine(DataRoot, "webview2", "ui");
        WebView2AuthRoot = Path.Combine(DataRoot, "webview2", "auth");
        WebView2AccountsDir = Path.Combine(DataRoot, "webview2", "accounts");
        YtDlpCacheDir = Path.Combine(DataRoot, "cache", "yt-dlp");
        DenoCacheDir = Path.Combine(DataRoot, "cache", "deno");
        XdgCacheDir = Path.Combine(DataRoot, "cache", "xdg");
        TempDir = Path.Combine(DataRoot, "temp");
        ToolsRoot = Path.Combine(AppRoot, "tools");
        WwwRoot = Path.Combine(AppRoot, "wwwroot");
    }

    public string AppRoot { get; }
    public string DataRoot { get; }
    public string ConfigDir { get; }
    public string DbDir { get; }
    public string LogsDir { get; }
    public string AuthDir { get; }
    public string WebView2UiDir { get; }
    public string WebView2AuthRoot { get; }

    /// <summary>User data folder with one WebView2 profile per account. Holds live sign-ins: never export or back up.</summary>
    public string WebView2AccountsDir { get; }
    public string YtDlpCacheDir { get; }
    public string DenoCacheDir { get; }
    public string XdgCacheDir { get; }
    public string TempDir { get; }
    public string ToolsRoot { get; }
    public string WwwRoot { get; }

    public string SettingsFilePath => Path.Combine(ConfigDir, "settings.json");
    public string WindowStateFilePath => Path.Combine(ConfigDir, "window_state.json");
    public string UpdateCacheFilePath => Path.Combine(ConfigDir, "update_cache.json");
    public string ErrorRulesOverridePath => Path.Combine(ConfigDir, "error_rules.override.json");
    public string DatabaseFilePath => Path.Combine(DbDir, "fluentytdl.db");

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataRoot);
        Directory.CreateDirectory(ConfigDir);
        Directory.CreateDirectory(DbDir);
        Directory.CreateDirectory(LogsDir);
        Directory.CreateDirectory(AuthDir);
        Directory.CreateDirectory(WebView2UiDir);
        Directory.CreateDirectory(WebView2AuthRoot);
        Directory.CreateDirectory(YtDlpCacheDir);
        Directory.CreateDirectory(DenoCacheDir);
        Directory.CreateDirectory(XdgCacheDir);
        Directory.CreateDirectory(TempDir);
        Directory.CreateDirectory(ToolsRoot);
    }

    public void LockProcessEnvironment()
    {
        EnsureCreated();
        Environment.SetEnvironmentVariable("TEMP", TempDir);
        Environment.SetEnvironmentVariable("TMP", TempDir);
        Environment.SetEnvironmentVariable("DENO_DIR", DenoCacheDir);
        Environment.SetEnvironmentVariable("DENO_NO_UPDATE_CHECK", "1");
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", XdgCacheDir);
        Environment.SetEnvironmentVariable("WEBVIEW2_DEFAULT_BACKGROUND_COLOR", "00000000");
    }

    public Dictionary<string, string> BuildIsolatedChildEnvironment(string? workTempOverride = null)
    {
        string tempTarget = string.IsNullOrWhiteSpace(workTempOverride) ? TempDir : workTempOverride;
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["TEMP"] = tempTarget,
            ["TMP"] = tempTarget,
            ["DENO_DIR"] = DenoCacheDir,
            ["DENO_NO_UPDATE_CHECK"] = "1",
            ["XDG_CACHE_HOME"] = XdgCacheDir,
        };
    }

    public string GetStableAppHash8()
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(AppRoot.ToLowerInvariant()));
        return Convert.ToHexString(hash.AsSpan(0, 4)).ToLowerInvariant();
    }

    /// <summary>Set by tests, so that their files do not end up in the real Downloads folder.</summary>
    internal string? DownloadDirOverride { get; init; }

    public string ResolveDefaultDownloadDirectory()
    {
        if (DownloadDirOverride is not null)
        {
            return DownloadDirOverride;
        }

        if (OperatingSystem.IsWindows())
        {
            string? known = TryGetKnownDownloadsFolder();
            if (!string.IsNullOrWhiteSpace(known))
            {
                return Path.Combine(known, "FluentYTDL");
            }
        }

        string? userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            return Path.Combine(userProfile, "Downloads", "FluentYTDL");
        }

        return Path.Combine(DataRoot, "downloads");
    }

    public static bool IsProtectedSystemPath(string path)
    {
        if (!OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string[] protectedRoots =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.System),
        ];

        foreach (string root in protectedRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            string normalized = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (full.StartsWith(normalized, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static string StripExtendedLengthPrefix(string path)
    {
        if (path.StartsWith(@"\\?\UNC\", StringComparison.Ordinal))
        {
            return @"\\" + path[8..];
        }

        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return path[4..];
        }

        return path;
    }

    public static string EnsureExtendedLengthPrefix(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        if (!OperatingSystem.IsWindows())
        {
            return full;
        }

        if (full.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return full;
        }

        if (full.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + full[2..];
        }

        return @"\\?\" + full;
    }

    [SupportedOSPlatform("windows")]
    private static string? TryGetKnownDownloadsFolder()
    {
        nint pPath = 0;
        try
        {
            Guid rfid = FolderIdDownloads;
            int hr = SHGetKnownFolderPath(ref rfid, 0, 0, out pPath);
            if (hr == 0 && pPath != 0)
            {
                return Marshal.PtrToStringUni(pPath);
            }
        }
        catch
        {
            // Ignore and fall back gracefully.
        }
        finally
        {
            if (pPath != 0)
            {
                Marshal.FreeCoTaskMem(pPath);
            }
        }

        return null;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(
        ref Guid rfid,
        uint dwFlags,
        nint hToken,
        out nint ppszPath);
}
