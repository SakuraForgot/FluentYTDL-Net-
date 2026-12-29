using System.Net.Http.Headers;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.ToolBundler;

/// <summary>
/// Collects the external tools for a release: <c>FluentYTDL.ToolBundler &lt;list.json&gt; &lt;output folder&gt; [--update]</c>.
/// The tools end up in <c>&lt;output folder&gt;\tools</c>. With <c>--update</c> the list is first set to the newest releases.
/// </summary>
internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        if (args.Length < 2)
        {
            Console.Error.WriteLine("Usage: FluentYTDL.ToolBundler <list.json> <output folder> [--update]");
            return 1;
        }

        string listPath = Path.GetFullPath(args[0]);
        bool update = args.Contains("--update");
        using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(20));
        using var http = new HttpClient(new GitHubTokenHandler(Environment.GetEnvironmentVariable("GITHUB_TOKEN")));
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"FluentYTDL/{AppVersionInfo.Current}");

        try
        {
            var bundle = new ToolBundle(new AppPaths(Path.GetFullPath(args[1])), http);
            var tools = new List<BundledTool>();
            if (update)
            {
                foreach ((ExternalToolKind kind, YtDlpChannelKind? core) in BundledTool.Wanted)
                {
                    tools.Add(await bundle.FindNewestAsync(kind, core, stop.Token));
                }
            }
            else
            {
                tools.AddRange(BundledTool.Read(listPath));
            }

            bundle.RemoveUnlistedCores(tools);
            for (int i = 0; i < tools.Count; i++)
            {
                Console.WriteLine($"[get-tools] {tools[i].Name} {tools[i].Version}");
                tools[i] = await bundle.InstallAsync(tools[i], stop.Token);
            }

            if (update)
            {
                BundledTool.Write(listPath, tools);
            }

            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"[get-tools] {ex.Message}");
            return 1;
        }
    }

    /// <summary>GitHub allows few requests without a token, and build machines share their address. The token goes to the API only.</summary>
    private sealed class GitHubTokenHandler(string? token) : DelegatingHandler(new SocketsHttpHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(token) && request.RequestUri is { Scheme: "https", Host: "api.github.com" })
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            return base.SendAsync(request, cancellationToken);
        }
    }
}
