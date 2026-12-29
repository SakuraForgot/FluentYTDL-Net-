using System.Diagnostics;

namespace FluentYTDL.Updater;

/// <summary>An updater inside the program folder is one of the files to replace, so it works from a copy in <c>data\temp</c>.</summary>
internal static class IndependentCopy
{
    private const string Name = "FluentYTDL.Updater";

    /// <returns>False when this already is such a copy, or was started from elsewhere.</returns>
    public static bool IsNeeded(string appRoot, string dataRoot)
    {
        string self = Environment.ProcessPath!;
        return IsInside(self, appRoot) && !IsInside(self, Folder(dataRoot));
    }

    public static void Start(string appRoot, string dataRoot, string[] args)
    {
        string folder = Folder(dataRoot);
        Directory.CreateDirectory(folder);

        // The released updater is a single file. A development build also needs those beside it.
        foreach (string part in Directory.EnumerateFiles(AppContext.BaseDirectory, $"{Name}.*"))
        {
            File.Copy(part, Path.Combine(folder, Path.GetFileName(part)), overwrite: true);
        }

        string copy = Path.Combine(folder, $"{Name}.exe");
        File.Copy(Environment.ProcessPath!, copy, overwrite: true);

        var start = new ProcessStartInfo(copy) { WorkingDirectory = folder, UseShellExecute = false };
        string[] added = ["--app-root", appRoot, "--data-root", dataRoot, "--starter-pid", $"{Environment.ProcessId}"];
        foreach (string arg in added.Concat(args))
        {
            start.ArgumentList.Add(arg);
        }

        using Process? process = Process.Start(start);
    }

    private static string Folder(string dataRoot) => Path.Combine(dataRoot, "temp", "updater");

    private static bool IsInside(string file, string dir) =>
        file.StartsWith(dir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}
