using System.Globalization;
using System.Text.Json;

namespace FluentYTDL.Core.Toolchain;

/// <summary>What is installed in a tool's folder: version, channel and package hash, kept in <c>manifest.json</c>.</summary>
internal sealed record ToolInstallManifest(
    string? Version,
    string? Channel,
    string? PackageSha256,
    DateTimeOffset? InstalledAtUtc)
{
    public static ToolInstallManifest? TryRead(string? toolDir)
    {
        if (string.IsNullOrWhiteSpace(toolDir))
        {
            return null;
        }

        string manifestPath = Path.Combine(toolDir, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(manifestPath));
            JsonElement root = doc.RootElement;
            string? version = root.TryGetProperty("version", out JsonElement vEl) && vEl.ValueKind == JsonValueKind.String
                ? vEl.GetString()?.Trim()
                : null;
            string? channel = root.TryGetProperty("channel", out JsonElement cEl) && cEl.ValueKind == JsonValueKind.String
                ? cEl.GetString()?.Trim().ToLowerInvariant()
                : null;
            string? packageSha256 = root.TryGetProperty("packageSha256", out JsonElement sEl) && sEl.ValueKind == JsonValueKind.String
                ? ReleaseAssets.NormalizeSha256OrNull(sEl.GetString())
                : null;
            DateTimeOffset? installedAtUtc = root.TryGetProperty("installedAtUtc", out JsonElement dEl)
                && dEl.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(dEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset parsedAt)
                ? parsedAt
                : null;

            return new ToolInstallManifest(
                string.IsNullOrWhiteSpace(version) ? null : version,
                string.IsNullOrWhiteSpace(channel) ? null : channel,
                packageSha256,
                installedAtUtc);
        }
        catch
        {
            return null;
        }
    }

    public static void Write(
        string toolDir,
        string? version,
        string channelKey,
        string? packageSha256 = null,
        DateTimeOffset? installedAtUtc = null)
    {
        try
        {
            Directory.CreateDirectory(toolDir);
            string manifestPath = Path.Combine(toolDir, "manifest.json");
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                if (!string.IsNullOrWhiteSpace(version))
                {
                    writer.WriteString("version", version);
                }
                writer.WriteString("channel", channelKey);
                if (!string.IsNullOrWhiteSpace(packageSha256))
                {
                    writer.WriteString("packageSha256", packageSha256.ToLowerInvariant());
                }
                if (installedAtUtc is { } ts)
                {
                    writer.WriteString("installedAtUtc", ts.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                }
                writer.WriteEndObject();
            }
            File.WriteAllBytes(manifestPath, ms.ToArray());
        }
        catch
        {
            // Best-effort manifest write.
        }
    }
}
