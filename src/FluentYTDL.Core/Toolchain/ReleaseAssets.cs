using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Toolchain;

namespace FluentYTDL.Core.Toolchain;

/// <summary>Picks the right file and its SHA-256 out of a GitHub release description.</summary>
internal static partial class ReleaseAssets
{
    private const string YtDlpFolderAsset = "yt-dlp_win.zip";
    private const long MaxPotPluginAssetBytes = 16 * 1024 * 1024;

    public static string? FindMatchingAssetUrl(
        ExternalToolKind kind,
        JsonElement root,
        out string? expectedSha,
        out string? checksumAssetUrl,
        out string? matchedAssetName)
    {
        expectedSha = null;
        checksumAssetUrl = null;
        matchedAssetName = null;
        string? matchedUrl = null;

        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                string? url = asset.TryGetProperty("browser_download_url", out JsonElement urlEl) ? urlEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }

                if (checksumAssetUrl is null
                    && (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("checksums.sha256", StringComparison.OrdinalIgnoreCase)
                        || name.Equals("SHA2-256SUMS", StringComparison.OrdinalIgnoreCase)))
                {
                    checksumAssetUrl = url;
                }

                // The unpacked yt-dlp starts about a second faster than the single file; older releases only have the latter.
                bool better = matchedUrl is null
                    || (kind == ExternalToolKind.YtDlp && name.Equals(YtDlpFolderAsset, StringComparison.OrdinalIgnoreCase));
                if (better && MatchesReleaseAsset(kind, name))
                {
                    matchedUrl = url;
                    matchedAssetName = name;
                    expectedSha = TryExtractAssetSha256(asset);
                }
            }
        }

        return matchedUrl;
    }

    public static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static DateTimeOffset? ReadPublishedAt(JsonElement release) =>
        DateTimeOffset.TryParse(
            ReadString(release, "published_at"),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out DateTimeOffset publishedAt)
            ? publishedAt
            : null;

    public static string? FindNamedAssetUrl(JsonElement root, string assetName)
    {
        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                if (string.Equals(name, assetName, StringComparison.OrdinalIgnoreCase)
                    && asset.TryGetProperty("browser_download_url", out JsonElement urlEl))
                {
                    return urlEl.GetString();
                }
            }
        }

        return null;
    }

    public static async Task<string?> TryFetchAssetSha256FromChecksumFileAsync(
        HttpClient http,
        ExternalToolKind kind,
        string checksumUrl,
        string? targetAssetName,
        CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage resp = await http.GetAsync(checksumUrl, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            string text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string expectedName = !string.IsNullOrWhiteSpace(targetAssetName)
                ? targetAssetName
                : ToolPaths.GetExecutableName(kind);

            foreach (string rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                string[] parts = rawLine.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2)
                {
                    continue;
                }

                string? hash = NormalizeSha256OrNull(parts[0]);
                if (hash is null)
                {
                    continue;
                }

                string fileToken = parts[^1].TrimStart('*');
                if (string.Equals(Path.GetFileName(fileToken), expectedName, StringComparison.OrdinalIgnoreCase))
                {
                    return hash;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Checksum file is best-effort supplemental metadata.
        }

        return null;
    }

    public static (string LatestVersion, string? RawTag, string DownloadUrl, string? ExpectedSha) ParsePotReleaseResponse(
        JsonElement root,
        string? rawTag)
    {
        bool isDraft = root.TryGetProperty("draft", out JsonElement dEl) && dEl.ValueKind == JsonValueKind.True;
        bool isPre = root.TryGetProperty("prerelease", out JsonElement pEl) && pEl.ValueKind == JsonValueKind.True;
        if (isDraft || isPre || string.IsNullOrWhiteSpace(rawTag))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotMetadataInvalid, "Invalid or non-stable upstream pot-provider release.");
        }

        string cleanedVersion = rawTag.Trim().TrimStart('v', 'V');
        if (!StrictPotTagRegex().IsMatch(cleanedVersion))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotMetadataInvalid, $"Invalid upstream pot-provider tag '{rawTag}'.");
        }

        List<(string Url, long Size, string? Sha)> matched = [];
        if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement asset in assetsEl.EnumerateArray())
            {
                string? name = asset.TryGetProperty("name", out JsonElement nEl) ? nEl.GetString() : null;
                if (!string.Equals(name, PotBundleManager.PluginArchiveFileName, StringComparison.Ordinal))
                {
                    continue;
                }

                string? url = asset.TryGetProperty("browser_download_url", out JsonElement uEl) ? uEl.GetString() : null;
                long size = asset.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long sv) ? sv : 0;
                string? sha = TryExtractAssetSha256(asset);
                if (!string.IsNullOrWhiteSpace(url) && size is > 0 and <= MaxPotPluginAssetBytes)
                {
                    matched.Add((url, size, sha));
                }
            }
        }

        if (matched.Count != 1)
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotMetadataInvalid,
                $"Expected exactly 1 valid {PotBundleManager.PluginArchiveFileName} asset in release {rawTag}.");
        }

        return (cleanedVersion, rawTag.Trim(), matched[0].Url, matched[0].Sha);
    }

    public static string? NormalizeSha256OrNull(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        string cleaned = raw.Trim();
        const string prefix = "sha256:";
        if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[prefix.Length..].Trim();
        }

        if (cleaned.Length != 64)
        {
            return null;
        }

        foreach (char c in cleaned)
        {
            if (!Uri.IsHexDigit(c))
            {
                return null;
            }
        }

        return cleaned.ToLowerInvariant();
    }

    private static string? TryExtractAssetSha256(JsonElement asset)
    {
        if (!asset.TryGetProperty("digest", out JsonElement dEl) || dEl.GetString() is not { } raw)
        {
            return null;
        }

        return NormalizeSha256OrNull(raw);
    }

    private static bool MatchesReleaseAsset(ExternalToolKind kind, string assetName) => kind switch
    {
        ExternalToolKind.YtDlp => string.Equals(assetName, YtDlpFolderAsset, StringComparison.OrdinalIgnoreCase)
            || string.Equals(assetName, "yt-dlp.exe", StringComparison.OrdinalIgnoreCase),
        ExternalToolKind.Deno => string.Equals(assetName, "deno-x86_64-pc-windows-msvc.zip", StringComparison.OrdinalIgnoreCase),
        ExternalToolKind.Ffmpeg => assetName.Contains("win64-gpl", StringComparison.OrdinalIgnoreCase)
            && assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
            && !assetName.Contains("shared", StringComparison.OrdinalIgnoreCase),
        ExternalToolKind.AtomicParsley => assetName.Contains("windows", StringComparison.OrdinalIgnoreCase)
            && assetName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase),
        ExternalToolKind.PotProvider => string.Equals(assetName, PotBundleManager.PluginArchiveFileName, StringComparison.Ordinal),
        _ => false,
    };

    [GeneratedRegex(@"^\d+\.\d+\.\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex StrictPotTagRegex();
}
