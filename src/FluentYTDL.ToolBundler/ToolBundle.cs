using System.Security.Cryptography;
using System.Text;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.ToolBundler;

/// <summary>Fills a tools folder with exactly the listed downloads, installed the same way the program does it.</summary>
internal sealed class ToolBundle(AppPaths paths, HttpClient http)
{
    private readonly ToolPaths _toolPaths = new(paths);
    private readonly ToolchainManager _toolchain = new(paths, http);

    /// <summary>The newest release of a tool. Downloads it when GitHub does not say its hash.</summary>
    public async Task<BundledTool> FindNewestAsync(ExternalToolKind kind, YtDlpChannelKind? core, CancellationToken ct)
    {
        ToolReleaseCheckResult found = await _toolchain.CheckToolUpdateAsync(kind, core ?? default, forceRefresh: true, ct);
        if (found.RateLimited || found.DownloadUrl is null || found.LatestVersion is null || found.LatestReleaseTag is null)
        {
            throw new InvalidOperationException($"No release found for {kind} {core} (rate limited: {found.RateLimited}).");
        }

        ToolReleaseTarget target = ToolReleaseChecker.ResolveTarget(kind, core ?? default, _toolchain.SabrPolicy);
        var tool = new BundledTool(
            kind,
            core,
            $"{target.Owner}/{target.Repo}",
            found.LatestReleaseTag,
            found.LatestVersion,
            found.DownloadUrl,
            found.ExpectedSha256 ?? string.Empty,
            found.LatestPublishedAtUtc);
        if (tool.Sha256.Length > 0)
        {
            return tool;
        }

        string file = await DownloadAsync(tool, ct);
        try
        {
            return tool with { Sha256 = HashFile(file) };
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <returns>The tool as installed; its server hash is filled in when the list had none.</returns>
    public async Task<BundledTool> InstallAsync(BundledTool tool, CancellationToken ct)
    {
        if (tool.Sha256.Length != 64)
        {
            throw new InvalidDataException($"{tool.Name}: the list has no valid SHA-256.");
        }

        return tool.Kind == ExternalToolKind.PotProvider ? await InstallPotAsync(tool, ct) : await InstallFileAsync(tool, ct);
    }

    /// <summary>Other yt-dlp cores may be left from an earlier list.</summary>
    public void RemoveUnlistedCores(IReadOnlyList<BundledTool> tools)
    {
        foreach (YtDlpChannelKind core in YtDlpCores.All.Where(core => tools.All(t => t.Core != core)))
        {
            string folder = _toolPaths.GetYtDlpDirectory(core);
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private async Task<BundledTool> InstallFileAsync(BundledTool tool, CancellationToken ct)
    {
        YtDlpChannelKind core = tool.Core ?? default;
        if (ToolInstallManifest.TryRead(_toolPaths.GetDirectory(tool.Kind, core))?.PackageSha256 == tool.Sha256
            && File.Exists(_toolPaths.GetExecutablePath(tool.Kind, core)))
        {
            return tool;
        }

        string file = await DownloadAsync(tool, ct);
        try
        {
            string channel = tool.Core?.ToString().ToLowerInvariant() ?? "stable";
            ToolStatusRecord installed = await _toolchain.InstallToolInternalAsync(
                tool.Kind,
                core,
                file,
                tool.Sha256,
                new ToolInstallManifest(null, channel, null, null, tool.Repository, tool.Tag, tool.PublishedAtUtc),
                ct);
            return installed.Compatible ? tool : throw new InvalidOperationException($"{tool.Name} does not run: {installed.Note}");
        }
        finally
        {
            File.Delete(file);
        }
    }

    private async Task<BundledTool> InstallPotAsync(BundledTool tool, CancellationToken ct)
    {
        if (!Matches())
        {
            await _toolchain.DownloadAndApplyPotUpdateAsync(ct, tool.Tag);
        }

        return Matches()
            ? tool with { ServerSha256 = HashServer() }
            : throw new InvalidOperationException($"{tool.Name}: what was installed is not what the list says (server {HashServer()}).");

        bool Matches() =>
            File.Exists(_toolPaths.GetPotPluginPath())
            && File.Exists(_toolPaths.GetExecutablePath(ExternalToolKind.PotProvider, default))
            && HashFile(_toolPaths.GetPotPluginPath()) == tool.Sha256
            && (tool.ServerSha256 is null || HashServer() == tool.ServerSha256);
    }

    private async Task<string> DownloadAsync(BundledTool tool, CancellationToken ct)
    {
        paths.EnsureCreated();
        var url = new Uri(tool.Url);
        string file = Path.Combine(paths.TempDir, $"{Guid.NewGuid():N}{Path.GetExtension(url.AbsolutePath)}");
        await _toolchain.CreateDownloader().DownloadFileAsync(tool.Kind, url, file, onProgress: null, ct);
        return file;
    }

    /// <summary>Everything but the packages, whose hashes are in the server's own lock file.</summary>
    private string HashServer()
    {
        string server = _toolPaths.GetPotServerDir();
        IEnumerable<string> files = Directory.EnumerateFiles(Path.Combine(server, "src"), "*", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(server))
            .Select(file => $"{Path.GetRelativePath(server, file).Replace('\\', '/')} {HashFile(file)}")
            .Order(StringComparer.Ordinal);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', files))));
    }

    private static string HashFile(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
