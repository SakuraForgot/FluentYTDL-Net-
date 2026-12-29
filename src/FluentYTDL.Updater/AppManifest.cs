using System.Text.Json;

namespace FluentYTDL.Updater;

/// <summary>The files that belong to a version of the program, as listed in <c>app-files.manifest.json</c>.</summary>
internal static class AppManifest
{
    public const string FileName = "app-files.manifest.json";

    /// <summary>Folders beside the program that an update never touches, whatever a list says.</summary>
    private static readonly string[] ForeignFolders = ["data", "tools", UpdateTransaction.WorkFolderName];

    public static IReadOnlyList<string> Read(string dir)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, FileName)));
        IEnumerable<string> listed = document.RootElement.GetProperty("files").EnumerateArray().Select(f => f.GetString()!);
        return [.. listed
            .Append(FileName)
            .Select(f => f.Replace('/', '\\'))
            .Where(IsPartOfTheProgram)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private static bool IsPartOfTheProgram(string relativePath)
    {
        string[] parts = relativePath.Split('\\');
        return !Path.IsPathRooted(relativePath)
            && !relativePath.Contains(':')
            && !parts.Any(p => p is "" or "." or "..")
            && !ForeignFolders.Contains(parts[0], StringComparer.OrdinalIgnoreCase);
    }
}
