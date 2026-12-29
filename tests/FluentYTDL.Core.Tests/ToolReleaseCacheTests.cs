using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

/// <summary>Other programs, such as virus scanners, open a file right after it was written.</summary>
public sealed class ToolReleaseCacheTests
{
    private static readonly CachedReleaseEntry Entry = new("1.2.3", null, null, null, DateTimeOffset.UnixEpoch);

    [Fact]
    public async Task Put_WaitsForAFileThatIsInUseForAMoment()
    {
        using var sb = new TestSandbox();
        var cache = new ToolReleaseCache(sb.Paths);
        cache.Put("first", Entry);

        var inUse = new FileStream(sb.Paths.UpdateCacheFilePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        Task release = Task.Run(async () =>
        {
            await Task.Delay(150);
            await inUse.DisposeAsync();
        });
        cache.Put("second", Entry);
        await release;

        Assert.Equal(["first", "second"], cache.Load().Entries.Keys.Order());
    }

    [Fact]
    public void Put_DoesNotFail_WhenTheFileStaysInUse()
    {
        using var sb = new TestSandbox();
        var cache = new ToolReleaseCache(sb.Paths);
        cache.Put("first", Entry);

        using (new FileStream(sb.Paths.UpdateCacheFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            cache.Put("second", Entry);
        }

        Assert.Equal(["first"], cache.Load().Entries.Keys);
        Assert.Empty(Directory.GetFiles(sb.Paths.ConfigDir, "*.tmp"));
    }
}
