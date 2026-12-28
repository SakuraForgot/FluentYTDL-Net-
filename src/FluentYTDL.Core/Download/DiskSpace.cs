using System.Globalization;

namespace FluentYTDL.Core.Download;

/// <summary>Words for the log that tell how much room is left where a download is saved.</summary>
public static class DiskSpace
{
    public static string Describe(string folder)
    {
        string root = Path.GetPathRoot(folder) ?? string.Empty;
        try
        {
            var drive = new DriveInfo(root);
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Free space on {drive.Name}: {Gigabytes(drive.AvailableFreeSpace)} of {Gigabytes(drive.TotalSize)} GB");
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Network folders have no drive letter.
            return "Free space unknown: the folder is not on a local drive";
        }
    }

    private static string Gigabytes(long bytes) => (bytes / 1e9).ToString("0.0", CultureInfo.InvariantCulture);
}
