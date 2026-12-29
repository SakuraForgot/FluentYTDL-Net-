using System.Globalization;
using System.Text.Json;

namespace FluentYTDL.Core.Toolchain;

/// <summary>What is installed in a tool's folder and which release it came from, kept in <c>manifest.json</c>.</summary>
/// <param name="Source">The GitHub repository it was downloaded from; null for a file the user chose and for older records.</param>
internal sealed record ToolInstallManifest(
    string? Version,
    string? Channel,
    string? PackageSha256,
    DateTimeOffset? InstalledAtUtc,
    string? Source = null,
    string? ReleaseTag = null,
    DateTimeOffset? PublishedAtUtc = null)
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
            return new ToolInstallManifest(
                Text("version"),
                Text("channel")?.ToLowerInvariant(),
                ReleaseAssets.NormalizeSha256OrNull(Text("packageSha256")),
                Time("installedAtUtc"),
                Text("source"),
                Text("releaseTag"),
                Time("publishedAtUtc"));

            string? Text(string name) => ReleaseAssets.ReadString(root, name)?.Trim() is { Length: > 0 } text ? text : null;

            DateTimeOffset? Time(string name) =>
                DateTimeOffset.TryParse(Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset time)
                    ? time
                    : null;
        }
        catch
        {
            return null;
        }
    }

    public void Write(string toolDir)
    {
        try
        {
            Directory.CreateDirectory(toolDir);
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                Text("version", Version);
                Text("channel", Channel);
                Text("packageSha256", PackageSha256?.ToLowerInvariant());
                Text("installedAtUtc", InstalledAtUtc?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                Text("source", Source);
                Text("releaseTag", ReleaseTag);
                Text("publishedAtUtc", PublishedAtUtc?.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
                writer.WriteEndObject();

                void Text(string name, string? value)
                {
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        writer.WriteString(name, value);
                    }
                }
            }

            File.WriteAllBytes(Path.Combine(toolDir, "manifest.json"), ms.ToArray());
        }
        catch
        {
            // Best-effort manifest write.
        }
    }
}
