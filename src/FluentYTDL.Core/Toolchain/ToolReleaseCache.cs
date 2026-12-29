using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Toolchain;

internal sealed record CachedReleaseEntry(
    string? LatestTag,
    string? AssetDownloadUrl,
    string? HtmlUrl,
    string? ETag,
    DateTimeOffset CheckedAtUtc,
    string? RawTag = null,
    string? ExpectedSha256 = null,
    DateTimeOffset? PublishedAtUtc = null)
{
    public ToolReleaseLookup ToLookup(DateTimeOffset checkedAtUtc, bool fromCache = true) => new(
        LatestTag,
        AssetDownloadUrl,
        HtmlUrl,
        ExpectedSha256,
        RateLimited: false,
        RateLimitResetSeconds: null,
        fromCache,
        checkedAtUtc,
        RawTag,
        PublishedAtUtc);
}

internal sealed record ReleaseCacheStore(
    [property: JsonPropertyName("entries")] Dictionary<string, CachedReleaseEntry> Entries);

/// <summary>Keeps the last release found for each tool on disk, so GitHub is not asked every time.</summary>
internal sealed class ToolReleaseCache(AppPaths paths)
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly JsonSerializerOptions CacheJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly Lock _writeLock = new();

    /// <summary>Several tools are checked at once and share the file.</summary>
    public void Put(string key, CachedReleaseEntry entry)
    {
        lock (_writeLock)
        {
            ReleaseCacheStore store = Load();
            store.Entries[key] = entry;
            Save(store);
        }
    }

    public ReleaseCacheStore Load()
    {
        if (File.Exists(paths.UpdateCacheFilePath))
        {
            try
            {
                string json = File.ReadAllText(paths.UpdateCacheFilePath, Utf8NoBom);
                ReleaseCacheStore? loaded = JsonSerializer.Deserialize<ReleaseCacheStore>(json, CacheJsonOpts);
                if (loaded is not null)
                {
                    return loaded;
                }
            }
            catch
            {
                // Ignore corrupt cache and start fresh.
            }
        }

        return new ReleaseCacheStore(new Dictionary<string, CachedReleaseEntry>(StringComparer.OrdinalIgnoreCase));
    }

    private void Save(ReleaseCacheStore cache)
    {
        Directory.CreateDirectory(paths.ConfigDir);
        string json = JsonSerializer.Serialize(cache, CacheJsonOpts);
        string tmp = paths.UpdateCacheFilePath + ".tmp";
        File.WriteAllText(tmp, json, Utf8NoBom);
        File.Move(tmp, paths.UpdateCacheFilePath, overwrite: true);
    }
}
