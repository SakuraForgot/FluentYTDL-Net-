using System.Text;

namespace FluentYTDL.TestLauncher;

internal static class Program
{
    private static int Main(string[] args)
    {
        string appRoot = AppContext.BaseDirectory;
        string dataRoot = Path.Combine(appRoot, "data");
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "--data-root", StringComparison.OrdinalIgnoreCase))
            {
                dataRoot = Path.GetFullPath(args[i + 1]);
            }
        }

        string behaviorFile = Path.Combine(appRoot, "launch-behavior.txt");
        string behavior = File.Exists(behaviorFile) ? File.ReadAllText(behaviorFile, Encoding.UTF8).Trim() : "healthy";
        if (string.Equals(behavior, "crash", StringComparison.OrdinalIgnoreCase))
        {
            return 42;
        }

        Directory.CreateDirectory(dataRoot);
        if (string.Equals(behavior, "hang", StringComparison.OrdinalIgnoreCase))
        {
            // Starts but never reports that it is ready. Ends by itself in case nobody stops it.
            File.WriteAllText(Path.Combine(dataRoot, "started"), string.Empty);
            Thread.Sleep(TimeSpan.FromSeconds(120));
            return 0;
        }

        File.WriteAllText(Path.Combine(dataRoot, ".update_ready"), "{\"ready\":true}", new UTF8Encoding(false));
        return 0;
    }
}
