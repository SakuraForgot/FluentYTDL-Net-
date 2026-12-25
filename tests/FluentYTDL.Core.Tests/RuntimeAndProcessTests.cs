using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

public sealed class RuntimeAndProcessTests
{
    [Fact]
    public void AppPaths_LocksEnvironmentAndStripsExtendedLengthPrefix()
    {
        using var sb = new TestSandbox();
        sb.Paths.EnsureCreated();

        Assert.Equal(@"C:\very\long\path", AppPaths.StripExtendedLengthPrefix(@"\\?\C:\very\long\path"));
        Assert.Equal(@"\\server\share\dir", AppPaths.StripExtendedLengthPrefix(@"\\?\UNC\server\share\dir"));
        Assert.True(AppPaths.IsProtectedSystemPath(@"C:\Program Files\FluentYTDL"));
        Assert.False(AppPaths.IsProtectedSystemPath(@"D:\Tools\FluentYTDL"));
    }

    [Fact]
    public void TempOrphanCleaner_DeletesMeiAndCookieRunfilesOnlyInsideTempDir()
    {
        using var sb = new TestSandbox();
        string meiDir = Path.Combine(sb.Paths.TempDir, "_MEI12345");
        Directory.CreateDirectory(meiDir);
        File.WriteAllText(Path.Combine(meiDir, "lib.pyd"), "x");
        File.SetAttributes(Path.Combine(meiDir, "lib.pyd"), FileAttributes.ReadOnly);

        string runCookie = Path.Combine(sb.Paths.TempDir, "cookies_run_abc.txt");
        File.WriteAllText(runCookie, "# Netscape");

        string keepFile = Path.Combine(sb.Paths.ConfigDir, "settings.json");
        File.WriteAllText(keepFile, "{}");

        TempCleanupReport report = TempOrphanCleaner.CleanOrphans(sb.Paths);
        Assert.Equal(1, report.RemovedDirectories);
        Assert.Equal(1, report.RemovedFiles);
        Assert.False(Directory.Exists(meiDir));
        Assert.False(File.Exists(runCookie));
        Assert.True(File.Exists(keepFile));
    }

    [Fact]
    public async Task SevenZipExtractRoundTrip_WorksViaSharpCompress()
    {
        using var sb = new TestSandbox();
        string srcDir = Path.Combine(sb.RootDir, "src");
        Directory.CreateDirectory(srcDir);
        await WriteSampleTreeAsync(srcDir);

        string archivePath = Path.Combine(sb.RootDir, "pack.7z");
        using (FileStream fs = File.Create(archivePath))
        using (SharpCompress.Writers.IWriter writer = SharpCompress.Writers.WriterFactory.OpenWriter(
            fs,
            SharpCompress.Common.ArchiveType.SevenZip,
            new SharpCompress.Writers.SevenZip.SevenZipWriterOptions(SharpCompress.Common.CompressionType.LZMA2)
            {
                CompressHeader = true
            }))
        {
            SharpCompress.Writers.IWriterExtensions.WriteAll(writer, srcDir, "*", SearchOption.AllDirectories);
        }

        string dstDir = Path.Combine(sb.RootDir, "dst");
        ToolchainManager.ExtractArchiveSafely(archivePath, dstDir);

        Assert.Equal("hello-7z", File.ReadAllText(Path.Combine(dstDir, "nested", "test.txt")));

        static Task WriteSampleTreeAsync(string root)
        {
            string nested = Path.Combine(root, "nested");
            Directory.CreateDirectory(nested);
            return File.WriteAllTextAsync(Path.Combine(nested, "test.txt"), "hello-7z");
        }
    }

    [Fact]
    public async Task ManagedProcessRunner_StreamsCrAndLfLinesWithoutDeadlock()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using var sb = new TestSandbox();
        List<string> lines = [];
        string cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        ProcessRunResult res = await ManagedProcessRunner.RunStreamingAsync(
            cmdExe,
            ["/c", "echo line-one && echo line-two"],
            sb.RootDir,
            sb.Paths,
            onLineReceived: l => lines.Add(l));

        Assert.Equal(0, res.ExitCode);
        Assert.False(res.Cancelled);
        Assert.Contains(lines, l => l.Contains("line-one", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("line-two", StringComparison.Ordinal));
    }
}
