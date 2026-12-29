using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace FluentYTDL.Core.Tests;

/// <summary>Runs the real updater on a small stand-in for the program, whose start either succeeds or crashes.</summary>
public sealed class SelfUpdaterTests
{
    private const string AppExe = "FluentYTDL.TestLauncher.exe";

    /// <summary>Normally a second is enough, but with everything running at once a start has taken more than six.</summary>
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task GoodVersion_IsInstalled_AndDataAndToolsAreNotTouched()
    {
        using var app = new TestApp();
        app.WritePackage(app.Stage, "2.0.0", "healthy");

        Assert.Equal(0, await app.RunUpdateAsync());

        Assert.Equal("2.0.0", app.Read("app-version.txt"));
        app.AssertUserFilesUntouched();
        Assert.False(Directory.Exists(app.Stage));
        Assert.False(Directory.Exists(app.WorkDir));
    }

    [Fact]
    public async Task VersionThatCrashes_IsTakenBack_WithEveryFileAsBefore()
    {
        using var app = new TestApp();
        app.WritePackage(app.Root, "1.0.0", "healthy", ("lib/old.txt", "old"));
        app.WritePackage(app.Stage, "2.0.0", "crash", ("new/added.txt", "new"));

        Assert.Equal(2, await app.RunUpdateAsync());

        app.AssertIsVersion1();
        Assert.Equal("old", app.Read("lib/old.txt"));
        Assert.False(File.Exists(app.Path("new/added.txt")));
        app.AssertUserFilesUntouched();
        Assert.Contains("child_exited_early_code_42", app.Read("data/logs/update_rollback_report.json"));
        Assert.False(Directory.Exists(app.WorkDir));
    }

    [Fact]
    public async Task VersionThatNeverReportsAGoodStart_IsStoppedAndTakenBack()
    {
        using var app = new TestApp();
        app.WritePackage(app.Stage, "2.0.0", "hang");

        Assert.Equal(2, await app.RunUpdateAsync(watchdogSeconds: 3));

        app.AssertIsVersion1();
        Assert.Contains("watchdog_timeout", app.Read("data/logs/update_rollback_report.json"));
    }

    [Fact]
    public async Task VersionThatWindowsCannotStart_IsTakenBack()
    {
        using var app = new TestApp();
        app.WritePackage(app.Stage, "2.0.0", "healthy");
        // The start of a real program, as a broken download leaves it. Windows refuses it without a dialog.
        byte[] program = File.ReadAllBytes(Path.Combine(app.Stage, AppExe));
        File.WriteAllBytes(Path.Combine(app.Stage, AppExe), program[..4096]);

        Assert.Equal(2, await app.RunUpdateAsync());

        app.AssertIsVersion1();
        Assert.Contains("launch_failed", app.Read("data/logs/update_rollback_report.json"));
    }

    [Fact]
    public async Task FilesTheNewVersionNoLongerHas_AreRemoved_ButNotFilesOfTheUser()
    {
        using var app = new TestApp();
        app.WritePackage(app.Root, "1.0.0", "healthy", ("lib/old.txt", "old"), ("tools/listed-by-mistake.txt", "tool"));
        File.WriteAllText(app.Path("my-notes.txt"), "mine");
        app.WritePackage(app.Stage, "2.0.0", "healthy");

        Assert.Equal(0, await app.RunUpdateAsync());

        Assert.False(Directory.Exists(app.Path("lib")));
        Assert.Equal("mine", app.Read("my-notes.txt"));
        Assert.Equal("tool", app.Read("tools/listed-by-mistake.txt"));
    }

    [Fact]
    public async Task IncompletePackage_ChangesNothing()
    {
        using var app = new TestApp();
        app.WritePackage(app.Stage, "2.0.0", "healthy", ("lib/a.txt", "a"));
        File.Delete(Path.Combine(app.Stage, "lib", "a.txt"));

        Assert.Equal(2, await app.RunUpdateAsync());

        app.AssertIsVersion1();
        Assert.False(Directory.Exists(app.WorkDir));
    }

    [Fact]
    public async Task PowerLossWhileFilesAreReplaced_NextStartOfTheProgramBringsTheOldVersionBack()
    {
        using var app = new TestApp();
        app.WritePackage(app.Root, "1.0.0", "healthy", ("lib/in-use.txt", "old"));
        app.WritePackage(app.Stage, "2.0.0", "healthy", ("lib/in-use.txt", "new"));
        app.InstallUpdater();

        // A file that cannot be moved holds the updater up halfway through, where it is killed.
        using (new FileStream(app.Path("lib/in-use.txt"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            using Process updater = app.StartUpdate();
            await WaitUntilAsync(() => !File.Exists(app.Path("app-version.txt")));
            updater.Kill(entireProcessTree: true);
            await updater.WaitForExitAsync();
        }

        Assert.Equal("old", app.Read("lib/in-use.txt"));
        using Process program = Process.Start(new ProcessStartInfo(app.Path(AppExe), "--quiet") { UseShellExecute = false })!;
        await WaitUntilAsync(() => File.Exists(app.Path("data/.update_ready")));

        app.AssertIsVersion1();
        app.AssertUserFilesUntouched();
        Assert.Contains("interrupted", app.Read("data/logs/update_rollback_report.json"));
        await WaitUntilAsync(() => !Directory.Exists(app.WorkDir));
    }

    [Theory]
    [InlineData(true, "2.0.0")]
    [InlineData(false, "1.0.0")]
    public async Task UpdaterLostDuringTheFirstStart_KeepsTheNewVersionOnlyIfItHasStartedWell(bool startsWell, string expected)
    {
        using var app = new TestApp();
        app.WritePackage(app.Stage, "2.0.0", "hang");
        using (Process updater = app.StartUpdate())
        {
            await WaitUntilAsync(() => File.Exists(app.Path("data/started")));
            updater.Kill(entireProcessTree: true);
            await updater.WaitForExitAsync();
        }

        Assert.Equal("2.0.0", app.Read("app-version.txt"));
        if (startsWell)
        {
            File.WriteAllText(app.Path("data/.update_ready"), "{}");
        }

        using Process repair = Process.Start(new ProcessStartInfo(app.UpdaterBuild, ["--app-root", app.Root, "--no-launch", "--quiet"])
        { UseShellExecute = false, CreateNoWindow = true })!;
        await repair.WaitForExitAsync().WaitAsync(Patience);

        Assert.Equal(expected, app.Read("app-version.txt"));
        Assert.False(Directory.Exists(app.WorkDir));
    }

    [Fact]
    public async Task UpdaterInsideTheProgramFolder_ReplacesItself()
    {
        using var app = new TestApp();
        app.InstallUpdater();
        app.WritePackage(app.Root, "1.0.0", "healthy", ("FluentYTDL.Updater.pdb", "old updater"));
        app.WritePackage(app.Stage, "2.0.0", "healthy", ("FluentYTDL.Updater.exe", "the new updater"));

        Assert.Equal(0, await app.RunUpdateAsync(app.Path("FluentYTDL.Updater.exe")));
        await WaitUntilAsync(() => !Directory.Exists(app.Stage));

        Assert.Equal("2.0.0", app.Read("app-version.txt"));
        Assert.Equal("the new updater", app.Read("FluentYTDL.Updater.exe"));
        Assert.True(File.Exists(app.Path("data/temp/updater/FluentYTDL.Updater.exe")));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var limit = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(limit.Elapsed < Patience, "Nothing happened.");
            await Task.Delay(20);
        }
    }

    private sealed class TestApp : IDisposable
    {
        // bin/<project>/<configuration>
        private static readonly DirectoryInfo OwnBuild = new(AppContext.BaseDirectory);

        private readonly TestSandbox _sandbox = new();

        public TestApp()
        {
            Root = System.IO.Path.Combine(_sandbox.RootDir, "app");
            Stage = System.IO.Path.Combine(_sandbox.RootDir, "stage");
            WritePackage(Root, "1.0.0", "healthy");
            Write(Root, "data/config/settings.json", "settings");
            Write(Root, "tools/yt-dlp/yt-dlp.exe", "tool of the user");
        }

        public string Root { get; }
        public string Stage { get; }
        public string WorkDir => Path(".update");
        public string UpdaterBuild => System.IO.Path.Combine(BuildDir("FluentYTDL.Updater"), "FluentYTDL.Updater.exe");

        public string Path(string relative) => System.IO.Path.Combine(Root, relative);

        public string Read(string relative)
        {
            try
            {
                return File.ReadAllText(Path(relative));
            }
            catch (IOException)
            {
                return string.Empty;
            }
        }

        public void WritePackage(string dir, string version, string behavior, params (string Path, string Text)[] more)
        {
            CopyBuild("FluentYTDL.TestLauncher", dir);
            (string Path, string Text)[] files = [("app-version.txt", version), ("launch-behavior.txt", behavior), .. more];
            foreach ((string path, string text) in files)
            {
                Write(dir, path, text);
            }

            string[] listed = [AppExe, .. files.Select(f => f.Path)];
            Write(dir, "app-files.manifest.json", JsonSerializer.Serialize(new { files = listed }));
        }

        /// <summary>A development build of the updater is several files; the released one is a single program.</summary>
        public void InstallUpdater() => CopyBuild("FluentYTDL.Updater", Root);

        public Process StartUpdate(string? updater = null, int watchdogSeconds = 50) => Process.Start(new ProcessStartInfo(
            updater ?? UpdaterBuild,
            [
                "--app-root", Root,
                "--stage-dir", Stage,
                "--launch-exe", Path(AppExe),
                "--watchdog-seconds", $"{watchdogSeconds}",
                "--no-relaunch-on-rollback",
                "--quiet",
            ])
        { UseShellExecute = false, CreateNoWindow = true })!;

        public async Task<int> RunUpdateAsync(string? updater = null, int watchdogSeconds = 50)
        {
            using Process process = StartUpdate(updater, watchdogSeconds);
            await process.WaitForExitAsync().WaitAsync(Patience);
            return process.ExitCode;
        }

        public void AssertIsVersion1()
        {
            Assert.Equal("1.0.0", Read("app-version.txt"));
            Assert.Equal("healthy", Read("launch-behavior.txt"));
            Assert.Equal(
                File.ReadAllBytes(System.IO.Path.Combine(BuildDir("FluentYTDL.TestLauncher"), AppExe)),
                File.ReadAllBytes(Path(AppExe)));
        }

        public void AssertUserFilesUntouched()
        {
            Assert.Equal("settings", Read("data/config/settings.json"));
            Assert.Equal("tool of the user", Read("tools/yt-dlp/yt-dlp.exe"));
        }

        public void Dispose() => _sandbox.Dispose();

        private static void Write(string dir, string relative, string text)
        {
            string path = System.IO.Path.Combine(dir, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        private static string BuildDir(string project) =>
            System.IO.Path.Combine(OwnBuild.Parent!.Parent!.FullName, project, OwnBuild.Name);

        private static void CopyBuild(string project, string target)
        {
            Directory.CreateDirectory(target);
            foreach (string file in Directory.EnumerateFiles(BuildDir(project), $"{project}.*"))
            {
                File.Copy(file, System.IO.Path.Combine(target, System.IO.Path.GetFileName(file)), overwrite: true);
            }
        }
    }
}
