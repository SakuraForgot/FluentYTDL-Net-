using System.Net;
using System.Text.Json;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.AppUpdate;

/// <summary>
/// Finds the newest published version of a channel. Its <c>update-manifest.json</c>, written by
/// <c>scripts/pack-portable.ps1</c>, says which file to install and what its hash is.
/// </summary>
internal sealed class AppReleaseFinder(AppUpdateSource source, ToolHttpClients httpClients, ComponentHttpDownloader downloader)
{
    public const string ManifestFileName = "update-manifest.json";

    /// <summary>What follows in the text of a release is for people who download it by hand.</summary>
    private const string NotesEnd = "<!-- download -->";

    /// <summary>Raise it when an older program could not install the package; those then ask the user to download it.</summary>
    private const int KnownFormat = 1;

    /// <param name="tempDir">For the manifest while it is read.</param>
    /// <returns>Null when nothing newer than <paramref name="current"/> is published.</returns>
    public async Task<AppRelease?> FindNewerAsync(string current, AppUpdateChannelKind channel, string tempDir, CancellationToken ct)
    {
        using JsonDocument releases = await ReadReleasesAsync(ct).ConfigureAwait(false);
        SemanticVersion? installed = SemanticVersion.TryParse(current);
        (JsonElement Json, SemanticVersion Version) newest = releases.RootElement.EnumerateArray()
            .Select(json => (Json: json, Version: SemanticVersion.TryParse(ReleaseAssets.ReadString(json, "tag_name"))!))
            .Where(r => r.Version is not null && r.Version.CompareTo(installed) > 0 && IsInChannel(r.Json, r.Version, channel))
            .OrderByDescending(r => r.Version)
            .FirstOrDefault();
        if (newest.Version is null)
        {
            return null;
        }

        string version = ReleaseAssets.ReadString(newest.Json, "tag_name")!.TrimStart('v', 'V');
        return new AppRelease(
            version,
            ReleaseAssets.ReadString(newest.Json, "body")?.Split(NotesEnd)[0].Trim(),
            ReleaseAssets.ReadString(newest.Json, "html_url") ?? "https://github.com/SakuraForgot/FluentYTDL-Net-/releases",
            ReleaseAssets.ReadPublishedAt(newest.Json),
            await ReadPackageAsync(newest.Json, version, tempDir, ct).ConfigureAwait(false));
    }

    private static bool IsInChannel(JsonElement release, SemanticVersion version, AppUpdateChannelKind channel)
    {
        bool draft = release.TryGetProperty("draft", out JsonElement d) && d.ValueKind == JsonValueKind.True;
        bool preview = version.Prerelease.Length > 0 || (release.TryGetProperty("prerelease", out JsonElement p) && p.ValueKind == JsonValueKind.True);
        return !draft && (channel == AppUpdateChannelKind.Pre || !preview);
    }

    private async Task<JsonDocument> ReadReleasesAsync(CancellationToken ct)
    {
        HttpClient http = httpClients.Acquire(TimeSpan.FromSeconds(20), out bool ownsClient);
        try
        {
            using HttpResponseMessage response = await http.GetAsync(source.ReleasesUrl, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.AppUpdateRateLimited, "GitHub limits how often releases are looked up.");
            }

            response.EnsureSuccessStatusCode();
            return await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
        }
        finally
        {
            if (ownsClient)
            {
                http.Dispose();
            }
        }
    }

    private async Task<AppUpdatePackage?> ReadPackageAsync(JsonElement release, string version, string tempDir, CancellationToken ct)
    {
        if (ReleaseAssets.FindNamedAssetUrl(release, ManifestFileName) is not { } manifestUrl)
        {
            return null;
        }

        string file = Path.Combine(tempDir, ManifestFileName);
        await downloader.DownloadFileAsync(ManifestFileName, new Uri(manifestUrl), file, onProgress: null, ct).ConfigureAwait(false);
        using JsonDocument manifest = JsonDocument.Parse(await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false));
        File.Delete(file);

        JsonElement root = manifest.RootElement;
        if (root.GetProperty("format").GetInt32() != KnownFormat)
        {
            return null;
        }

        JsonElement package = root.GetProperty("package");
        string name = package.GetProperty("file").GetString() ?? string.Empty;
        string? sha256 = ReleaseAssets.NormalizeSha256OrNull(package.GetProperty("sha256").GetString());
        string? url = ReleaseAssets.FindNamedAssetUrl(release, name);
        if (root.GetProperty("version").GetString() != version || Path.GetFileName(name) != name || sha256 is null || url is null)
        {
            throw new InvalidDataException($"The update manifest of {version} does not match its release.");
        }

        return new AppUpdatePackage(url, name, package.GetProperty("size").GetInt64(), sha256);
    }
}
