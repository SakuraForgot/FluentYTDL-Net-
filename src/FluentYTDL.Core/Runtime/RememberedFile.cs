using System.Text;

namespace FluentYTDL.Core.Runtime;

/// <summary>
/// Small files that only save asking again, such as the last result of a check. Not being able to write one is never
/// a reason to fail, but a file that another program holds open for a moment is worth a short wait.
/// </summary>
internal static class RememberedFile
{
    private const int Attempts = 8;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Replaces the file as a whole. After about a second it gives up and leaves the old one.</summary>
    public static bool TryReplace(string path, string text)
    {
        string tmp = path + ".tmp";
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(tmp, text, Utf8NoBom);
                File.Move(tmp, path, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == Attempts)
                {
                    TryDelete(tmp);
                    return false;
                }

                Thread.Sleep(attempt * 30);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Overwritten by the next one.
        }
    }
}
