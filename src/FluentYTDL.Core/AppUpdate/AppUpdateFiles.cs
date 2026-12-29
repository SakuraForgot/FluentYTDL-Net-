using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.AppUpdate;

/// <summary>
/// The files of an update that is being prepared, in <c>data\temp\app-update</c>: the downloaded package and the
/// unpacked version in <c>stage</c>. The program itself is only changed by the updater.
/// </summary>
internal sealed class AppUpdateFiles(AppPaths paths, ComponentHttpDownloader downloader)
{
    public string Folder { get; } = Path.Combine(paths.TempDir, "app-update");

    public string StageDir => Path.Combine(Folder, "stage");

    /// <summary>Downloads the package, unless it is still there from an earlier try, and unpacks it.</summary>
    /// <param name="onVerifying">Called when the download is complete.</param>
    public async Task PrepareAsync(string version, AppUpdatePackage package, Action<DownloadProgress> onProgress, Action onVerifying, CancellationToken ct)
    {
        Directory.CreateDirectory(Folder);
        string file = Path.Combine(Folder, package.FileName);
        if (!File.Exists(file) || !await HasHashAsync(file, package.Sha256, ct).ConfigureAwait(false))
        {
            await downloader.DownloadFileAsync(package.FileName, new Uri(package.DownloadUrl), file, onProgress, ct).ConfigureAwait(false);
            onVerifying();
            if (!await HasHashAsync(file, package.Sha256, ct).ConfigureAwait(false))
            {
                File.Delete(file);
                throw Damaged("the hash is not the published one");
            }
        }
        else
        {
            onVerifying();
        }

        DeleteStage();
        try
        {
            await ZipFile.ExtractToDirectoryAsync(file, StageDir, ct).ConfigureAwait(false);
            CheckStage(version);
        }
        catch
        {
            DeleteStage();
            throw;
        }
    }

    /// <summary>Removes what an update left behind.</summary>
    /// <param name="keep">A package that may still be wanted, so that it is not downloaded twice.</param>
    public void Clean(string? keep)
    {
        if (!Directory.Exists(Folder))
        {
            return;
        }

        DeleteStage();
        foreach (string file in Directory.EnumerateFiles(Folder).Where(f => !string.Equals(Path.GetFileName(f), keep, StringComparison.OrdinalIgnoreCase)))
        {
            Quietly(() => File.Delete(file));
        }

        // Only when nothing is left in it.
        Quietly(() => Directory.Delete(Folder));
    }

    private static async Task<bool> HasHashAsync(string file, string sha256, CancellationToken ct)
    {
        await using FileStream stream = File.OpenRead(file);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)).Equals(sha256, StringComparison.OrdinalIgnoreCase);
    }

    private void CheckStage(string version)
    {
        string list = Path.Combine(StageDir, "app-files.manifest.json");
        if (!File.Exists(list))
        {
            throw Damaged("it has no list of files");
        }

        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(list));
        string? packed = ReleaseAssets.ReadString(manifest.RootElement, "version");
        if (packed != version)
        {
            throw Damaged($"it contains version {packed}");
        }

        string? missing = manifest.RootElement.GetProperty("files").EnumerateArray()
            .Select(f => f.GetString()!)
            .FirstOrDefault(f => !File.Exists(Path.Combine(StageDir, f)));
        if (missing is not null)
        {
            throw Damaged($"{missing} is missing");
        }
    }

    private void DeleteStage()
    {
        if (Directory.Exists(StageDir))
        {
            Quietly(() => Directory.Delete(StageDir, recursive: true));
        }
    }

    private static ToolchainException Damaged(string what) =>
        new(ContractCodeCatalog.IpcErrors.AppUpdatePackageDamaged, $"The update package cannot be used: {what}.");

    private static void Quietly(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tried again at the next start.
        }
    }
}
