namespace FluentYTDL.Core.Processing;

/// <summary>Compares the tags that should be in a file with the ones another program reads from it.</summary>
internal static class TagReadback
{
    public static IReadOnlyList<MediaTag> FindMismatches(IReadOnlyDictionary<MediaTag, string> written, IReadOnlyCollection<KeyValuePair<string, string>> found) =>
        written.Where(tag => !IsPresent(tag.Key, tag.Value, found)).Select(tag => tag.Key).ToArray();

    private static bool IsPresent(MediaTag tag, string value, IReadOnlyCollection<KeyValuePair<string, string>> found)
    {
        string expected = Normalize(value);
        IReadOnlyList<string> names = MediaTagNames.Probe(tag);
        return found
            .Where(entry => names.Contains(entry.Key, StringComparer.OrdinalIgnoreCase))
            .Select(entry => Normalize(entry.Value))
            .Any(actual => actual == expected
                // ffprobe joins a comment and a description that share one name.
                || (tag is MediaTag.Comment or MediaTag.Description && actual.Contains(expected, StringComparison.Ordinal)));
    }

    // Several values are stored as a list in some formats and shown with another separator.
    private static string Normalize(string value) => value
        .Replace("\r\n", "\n", StringComparison.Ordinal)
        .Replace('\r', '\n')
        .Replace("; ", ";", StringComparison.Ordinal)
        .Trim();
}
