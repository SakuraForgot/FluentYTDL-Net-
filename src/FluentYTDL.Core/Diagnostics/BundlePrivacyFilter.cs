using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentYTDL.Core.Observability;

namespace FluentYTDL.Core.Diagnostics;

/// <summary>
/// Cleans everything written into a bug bundle: replaces the user's own folders with labels, then applies
/// <see cref="SensitiveDataRedactor"/>. JSON is cleaned value by value, including JSON stored inside a
/// string, because escaping would otherwise hide paths from the rules.
/// </summary>
public sealed class BundlePrivacyFilter
{
    private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly IReadOnlyList<(Regex Pattern, string Label)> _folders;

    /// <param name="folders">Folders to hide, with the label shown instead.</param>
    public BundlePrivacyFilter(IEnumerable<(string? Path, string Label)> folders)
    {
        // Logs may hold a folder with the user name already replaced, so both spellings are matched.
        _folders = folders
            .Where(f => !string.IsNullOrWhiteSpace(f.Path))
            .SelectMany(f => new[] { (Path: f.Path!, f.Label), (Path: SensitiveDataRedactor.Redact(f.Path), f.Label) })
            .Select(f => (Segments: f.Path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries), f.Label))
            .Where(f => f.Segments.Length > 1)
            .DistinctBy(f => string.Join('\\', f.Segments), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(f => f.Segments.Length)
            .Select(f => (
                new Regex(
                    string.Join(@"[\\/]+", f.Segments.Select(Regex.Escape)) + @"(?![\w-])",
                    RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                f.Label))
            .ToArray();
    }

    public string CleanText(string text)
    {
        foreach ((Regex pattern, string label) in _folders)
        {
            text = pattern.Replace(text, label);
        }

        return SensitiveDataRedactor.Redact(text);
    }

    public string CleanJson(string json) => TryCleanJson(json, out string cleaned) ? cleaned : CleanText(json);

    /// <summary>Cleans a log with one JSON object per line.</summary>
    public string CleanJsonLines(string text) =>
        string.Join('\n', text.Split('\n').Select(line => CleanJson(line.TrimEnd('\r'))));

    private bool TryCleanJson(string text, out string cleaned)
    {
        cleaned = string.Empty;
        if (text.AsSpan().TrimStart() is not ['{' or '[', ..])
        {
            return false;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(text);
            using var buffer = new MemoryStream();
            using (var writer = new Utf8JsonWriter(buffer, WriterOptions))
            {
                WriteCleaned(document.RootElement, writer);
            }

            cleaned = Encoding.UTF8.GetString(buffer.ToArray());
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private void WriteCleaned(JsonElement element, Utf8JsonWriter writer)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    if (property.Value.ValueKind == JsonValueKind.String && SensitiveDataRedactor.IsSecretField(property.Name))
                    {
                        writer.WriteStringValue("<REDACTED>");
                    }
                    else
                    {
                        WriteCleaned(property.Value, writer);
                    }
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    WriteCleaned(item, writer);
                }

                writer.WriteEndArray();
                break;

            case JsonValueKind.String:
                writer.WriteStringValue(CleanJson(element.GetString()!));
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }
}
