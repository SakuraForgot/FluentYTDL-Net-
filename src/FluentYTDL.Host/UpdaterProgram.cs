using System.Diagnostics;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Host;

/// <summary>Starts <c>FluentYTDL.Updater.exe</c>, which replaces the program files while the program is closed.</summary>
internal static class UpdaterProgram
{
    /// <summary>Development builds have no list of their files, so the updater could not tell what to replace.</summary>
    public static bool CanInstall(AppPaths paths) =>
        File.Exists(PathIn(paths)) && File.Exists(Path.Combine(paths.AppRoot, "app-files.manifest.json"));

    /// <summary>It waits for this program to close, installs the version in <paramref name="stageDir"/> and starts it.</summary>
    public static void Install(AppPaths paths, string stageDir) => Start(
        paths,
        "--stage-dir", stageDir,
        "--launch-exe", Path.Combine(paths.AppRoot, "FluentYTDL.exe"),
        "--data-root", paths.DataRoot,
        "--pid", $"{Environment.ProcessId}");

    /// <summary>Finishes or takes back an update that lost its updater.</summary>
    public static void Settle(AppPaths paths) => Start(paths, "--no-launch");

    private static string PathIn(AppPaths paths) => Path.Combine(paths.AppRoot, "FluentYTDL.Updater.exe");

    private static void Start(AppPaths paths, params string[] args)
    {
        using Process? process = Process.Start(new ProcessStartInfo(PathIn(paths), ["--app-root", paths.AppRoot, .. args, "--quiet"])
        {
            UseShellExecute = false,
        });
    }
}
