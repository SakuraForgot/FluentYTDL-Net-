using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Tests;

internal sealed class TestSandbox : IDisposable
{
    public TestSandbox()
    {
        string repoRoot = LocateRepoRoot();
        RootDir = Path.Combine(repoRoot, "out", "test-runs", "sandbox", $"t-{Guid.NewGuid():N}");
        Directory.CreateDirectory(RootDir);
        Paths = new AppPaths(RootDir) { DownloadDirOverride = Path.Combine(RootDir, "downloads") };
        Paths.EnsureCreated();
    }

    public string RootDir { get; }
    public AppPaths Paths { get; }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(RootDir))
            {
                Directory.Delete(RootDir, recursive: true);
            }
        }
        catch
        {
            // Best effort sandbox cleanup.
        }
    }

    private static string LocateRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "FluentYTDL.slnx")))
            {
                return dir;
            }

            dir = Directory.GetParent(dir)?.FullName;
        }

        return Path.Combine(AppContext.BaseDirectory, "_fallback_repo");
    }
}
