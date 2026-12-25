using System.Diagnostics;
using System.Text;
using FluentYTDL.Contracts.Ipc;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Settings;
using FluentYTDL.Core.Storage;
using Microsoft.Data.Sqlite;

namespace FluentYTDL.Core.Tests;

public sealed class UpdaterAndMigrationTests
{
    [Fact]
    public async Task LegacyMigrationService_ImportsLegacyConfigAndTasksDb_WithoutMutatingSource()
    {
        using var sb = new TestSandbox();
        var settings = new SettingsService(sb.Paths);
        var db = new SqliteDatabase(sb.Paths);
        await db.InitializeAsync();

        string legacyCfgPath = Path.Combine(sb.RootDir, "legacy_config.json");
        await File.WriteAllTextAsync(
            legacyCfgPath,
            """
            {
              "download_dir": "D:\\LegacyMedia\\Out",
              "proxy_mode": "socks5",
              "proxy_url": "127.0.0.1:10808",
              "pot_enabled": true,
              "remove_task_ask_always": true,
              "pot_auto_update_migrated": true
            }
            """,
            new UTF8Encoding(false));

        string legacyDbPath = Path.Combine(sb.RootDir, "legacy_tasks.db");
        await using (var conn = new SqliteConnection($"Data Source={legacyDbPath}"))
        {
            await conn.OpenAsync();
            await using SqliteCommand cmd = conn.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE tasks (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    url TEXT NOT NULL,
                    title TEXT DEFAULT '',
                    state TEXT NOT NULL DEFAULT 'queued',
                    progress REAL DEFAULT 0.0,
                    output_path TEXT DEFAULT '',
                    file_size INTEGER DEFAULT 0,
                    duration INTEGER DEFAULT 0,
                    created_at REAL NOT NULL,
                    updated_at REAL NOT NULL
                );
                INSERT INTO tasks (url, title, state, progress, output_path, file_size, duration, created_at, updated_at)
                VALUES ('https://www.youtube.com/watch?v=WhWc3b3KhnY', 'Legacy Clip', 'completed', 100.0, 'C:\\temp\\clip.mp4', 12345, 95, 1730000000.0, 1730000100.0);
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        LegacyImportResult result = await LegacyMigrationService.ImportAsync(settings, db, legacyCfgPath, legacyDbPath);

        Assert.True(result.ImportedSettings);
        Assert.Equal(1, result.ImportedTaskCount);
        Assert.Equal(0, result.SkippedTaskCount);
        Assert.Contains("remove_task_ask_always", result.IgnoredLegacyKeys);
        Assert.Contains("pot_auto_update_migrated", result.IgnoredLegacyKeys);
        Assert.Equal(ProxyModeKind.Socks5, result.Settings.ProxyMode);

        TaskPageResult page = await db.QueryTasksPageAsync(limit: 20);
        Assert.Single(page.Items);
        Assert.Equal("Legacy Clip", page.Items[0].Title);
        Assert.Equal(TaskStatusKind.Completed, page.Items[0].Status);
        Assert.Single(page.Items[0].Artifacts);
    }

    [Fact]
    public async Task SelfUpdater_HealthyUpgrade_CommitsFilesAndPreservesDataAndTools()
    {
        using var sb = new TestSandbox();
        string updaterExe = ResolveBuiltArtifact("FluentYTDL.Updater", "FluentYTDL.Updater.exe");
        string launcherDir = ResolveBuiltDirectory("FluentYTDL.TestLauncher", "FluentYTDL.TestLauncher.dll");

        string appRoot = Path.Combine(sb.RootDir, "app");
        string dataDir = Path.Combine(appRoot, "data");
        string toolsDir = Path.Combine(appRoot, "tools", "yt-dlp");
        string stageDir = Path.Combine(sb.RootDir, "stage_v2");

        Directory.CreateDirectory(appRoot);
        Directory.CreateDirectory(Path.Combine(dataDir, "config"));
        Directory.CreateDirectory(toolsDir);
        Directory.CreateDirectory(stageDir);

        await File.WriteAllTextAsync(Path.Combine(dataDir, "config", "settings.json"), "{\"keep\":\"yes\"}", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(toolsDir, "yt-dlp.exe"), "user-updated-ytdlp", Encoding.UTF8);

        CopyDirectory(launcherDir, appRoot);
        await File.WriteAllTextAsync(Path.Combine(appRoot, "app-version.txt"), "1.0.0", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(appRoot, "launch-behavior.txt"), "healthy", Encoding.UTF8);
        await File.WriteAllTextAsync(
            Path.Combine(appRoot, "app-files.manifest.json"),
            """{"files":["FluentYTDL.TestLauncher.exe","app-version.txt","launch-behavior.txt"]}""",
            Encoding.UTF8);

        CopyDirectory(launcherDir, stageDir);
        await File.WriteAllTextAsync(Path.Combine(stageDir, "app-version.txt"), "2.0.0", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(stageDir, "launch-behavior.txt"), "healthy", Encoding.UTF8);
        await File.WriteAllTextAsync(
            Path.Combine(stageDir, "app-files.manifest.json"),
            """{"files":["FluentYTDL.TestLauncher.exe","app-version.txt","launch-behavior.txt"]}""",
            Encoding.UTF8);

        int exitCode = await RunUpdaterAsync(updaterExe, appRoot, stageDir, Path.Combine(appRoot, "FluentYTDL.TestLauncher.exe"), dataDir);

        Assert.Equal(0, exitCode);
        Assert.Equal("2.0.0", await File.ReadAllTextAsync(Path.Combine(appRoot, "app-version.txt")));
        Assert.Equal("{\"keep\":\"yes\"}", await File.ReadAllTextAsync(Path.Combine(dataDir, "config", "settings.json")));
        Assert.Equal("user-updated-ytdlp", await File.ReadAllTextAsync(Path.Combine(toolsDir, "yt-dlp.exe")));
        Assert.False(Directory.Exists(stageDir));
    }

    [Fact]
    public async Task SelfUpdater_BrokenChildExit_RollsBackCleanlyAndWritesReport()
    {
        using var sb = new TestSandbox();
        string updaterExe = ResolveBuiltArtifact("FluentYTDL.Updater", "FluentYTDL.Updater.exe");
        string launcherDir = ResolveBuiltDirectory("FluentYTDL.TestLauncher", "FluentYTDL.TestLauncher.dll");

        string appRoot = Path.Combine(sb.RootDir, "app_rollback");
        string dataDir = Path.Combine(appRoot, "data");
        string toolsDir = Path.Combine(appRoot, "tools", "yt-dlp");
        string stageDir = Path.Combine(sb.RootDir, "stage_bad");

        Directory.CreateDirectory(appRoot);
        Directory.CreateDirectory(Path.Combine(dataDir, "config"));
        Directory.CreateDirectory(toolsDir);
        Directory.CreateDirectory(stageDir);

        await File.WriteAllTextAsync(Path.Combine(dataDir, "config", "settings.json"), "{\"keep\":\"intact\"}", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(toolsDir, "yt-dlp.exe"), "user-ytdlp-preserved", Encoding.UTF8);

        CopyDirectory(launcherDir, appRoot);
        await File.WriteAllTextAsync(Path.Combine(appRoot, "app-version.txt"), "1.0.0", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(appRoot, "launch-behavior.txt"), "healthy", Encoding.UTF8);

        CopyDirectory(launcherDir, stageDir);
        await File.WriteAllTextAsync(Path.Combine(stageDir, "app-version.txt"), "2.0.0-bad", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(stageDir, "launch-behavior.txt"), "crash", Encoding.UTF8);
        await File.WriteAllTextAsync(Path.Combine(stageDir, "new_v2_only.txt"), "should-be-deleted", Encoding.UTF8);
        await File.WriteAllTextAsync(
            Path.Combine(stageDir, "app-files.manifest.json"),
            """{"files":["FluentYTDL.TestLauncher.exe","app-version.txt","launch-behavior.txt","new_v2_only.txt"]}""",
            Encoding.UTF8);

        int exitCode = await RunUpdaterAsync(updaterExe, appRoot, stageDir, Path.Combine(appRoot, "FluentYTDL.TestLauncher.exe"), dataDir);

        Assert.Equal(2, exitCode);
        Assert.Equal("1.0.0", await File.ReadAllTextAsync(Path.Combine(appRoot, "app-version.txt")));
        Assert.Equal("healthy", await File.ReadAllTextAsync(Path.Combine(appRoot, "launch-behavior.txt")));
        Assert.False(File.Exists(Path.Combine(appRoot, "new_v2_only.txt")));
        Assert.Equal("{\"keep\":\"intact\"}", await File.ReadAllTextAsync(Path.Combine(dataDir, "config", "settings.json")));
        Assert.Equal("user-ytdlp-preserved", await File.ReadAllTextAsync(Path.Combine(toolsDir, "yt-dlp.exe")));
        Assert.True(File.Exists(Path.Combine(dataDir, "logs", "update_rollback_report.json")));
    }

    private static async Task<int> RunUpdaterAsync(
        string updaterExe,
        string appRoot,
        string stageDir,
        string launchExe,
        string dataRoot)
    {
        var psi = new ProcessStartInfo
        {
            FileName = updaterExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("--app-root");
        psi.ArgumentList.Add(appRoot);
        psi.ArgumentList.Add("--stage-dir");
        psi.ArgumentList.Add(stageDir);
        psi.ArgumentList.Add("--launch-exe");
        psi.ArgumentList.Add(launchExe);
        psi.ArgumentList.Add("--data-root");
        psi.ArgumentList.Add(dataRoot);
        psi.ArgumentList.Add("--watchdog-seconds");
        psi.ArgumentList.Add("6");
        psi.ArgumentList.Add("--no-relaunch-on-rollback");

        using Process proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start FluentYTDL.Updater");
        await proc.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(25));
        return proc.ExitCode;
    }

    private static string ResolveBuiltArtifact(string projectName, string fileName)
    {
        string repoRoot = LocateRepoRoot();
        string binRoot = Path.Combine(repoRoot, "out", "dev-build", "bin", projectName);
        if (Directory.Exists(binRoot))
        {
            string? found = Directory.EnumerateFiles(binRoot, fileName, SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (found is not null)
            {
                return found;
            }
        }

        throw new FileNotFoundException($"Could not locate built artifact '{fileName}' under '{binRoot}'.");
    }

    private static string ResolveBuiltDirectory(string projectName, string markerFileName) =>
        Path.GetDirectoryName(ResolveBuiltArtifact(projectName, markerFileName))!;

    private static void CopyDirectory(string srcDir, string dstDir)
    {
        Directory.CreateDirectory(dstDir);
        foreach (string file in Directory.EnumerateFiles(srcDir, "*", SearchOption.TopDirectoryOnly))
        {
            File.Copy(file, Path.Combine(dstDir, Path.GetFileName(file)), overwrite: true);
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

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
    }
}
