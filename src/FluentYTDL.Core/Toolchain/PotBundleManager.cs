using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using Microsoft.Win32.SafeHandles;

namespace FluentYTDL.Core.Toolchain;

internal sealed record PotBundleInspection(
    bool ServerExists,
    bool Compatible,
    string? Version,
    string StatusCode,
    string Detail);

internal sealed record PotPruneSummary(
    long BeforeBytes,
    long AfterBytes,
    int RemovedFiles,
    int RemovedPackages);

/// <summary>
/// Owns lockstep verification, sanitized Deno runtime execution, 180s Job-Object dependency builds,
/// hoisted <c>node_modules</c> pruning, offline pre-acceptance, and isolated <c>yt-dlp</c> CLI plugin probing.
/// </summary>
public static partial class PotBundleManager
{
    public const string PluginArchiveFileName = "bgutil-ytdlp-pot-provider.zip";
    public const string MinimumDenoVersion = "2.9.7";
    public const string MaximumExclusiveDenoVersion = "3.0.0";

    private const long MaxPluginArchiveEntryBytes = 256 * 1024;
    private const long MaxSourceExtractedBytes = 32 * 1024 * 1024;
    private static readonly TimeSpan DependencyInstallTimeout = TimeSpan.FromSeconds(180);
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] RequiredPluginModules =
    [
        "getpot_bgutil.py",
        "getpot_bgutil_http.py",
        "getpot_bgutil_script.py",
    ];

    private static readonly string[] RequiredBundleFiles =
    [
        "server/src/main.ts",
        "server/src/utils.ts",
        "server/package.json",
        "server/package-lock.json",
        "server/node_modules/canvas/build/Release/canvas.node",
    ];

    private static readonly HashSet<string> UnusedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "test", "tests", "__tests__", "example", "examples",
        "benchmark", "benchmarks", "docs", "doc", "coverage",
        ".github", ".vscode", ".idea",
    };

    private static readonly string[] UnusedSuffixes =
    [
        ".js.map", ".cjs.map", ".mjs.map",
        ".d.ts", ".d.cts", ".d.mts",
        ".d.ts.map", ".d.cts.map", ".d.mts.map",
        ".tsbuildinfo",
    ];

    public static bool IsDenoVersionInPotRange(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        string cleaned = version.Trim().TrimStart('v', 'V');
        Match m = StrictSemverRegex().Match(cleaned);
        if (!m.Success)
        {
            return false;
        }

        int major = int.Parse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture);
        int minor = int.Parse(m.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture);
        int patch = int.Parse(m.Groups[3].Value, NumberStyles.None, CultureInfo.InvariantCulture);

        (int, int, int) current = (major, minor, patch);
        return current.CompareTo((2, 9, 7)) >= 0 && current.CompareTo((3, 0, 0)) < 0;
    }

    public static bool TryReadPluginArchiveVersion(
        string pluginZipPath,
        out string? version,
        out string? errorCode)
    {
        version = null;
        if (!File.Exists(pluginZipPath) || Directory.Exists(pluginZipPath))
        {
            errorCode = ContractCodeCatalog.IpcErrors.PotPackageIncomplete;
            return false;
        }

        try
        {
            using ZipArchive archive = ZipFile.OpenRead(AppPaths.EnsureExtendedLengthPrefix(pluginZipPath));
            HashSet<string> seenNames = new(StringComparer.Ordinal);
            foreach (ZipArchiveEntry e in archive.Entries)
            {
                if (!seenNames.Add(e.FullName))
                {
                    errorCode = ContractCodeCatalog.IpcErrors.PotPackagePath;
                    return false;
                }
            }

            ZipArchiveEntry? baseEntry = FindZipEntry(archive, "yt_dlp_plugins/extractor/getpot_bgutil.py");
            ZipArchiveEntry? httpEntry = FindZipEntry(archive, "yt_dlp_plugins/extractor/getpot_bgutil_http.py");
            if (baseEntry is null || httpEntry is null)
            {
                errorCode = ContractCodeCatalog.IpcErrors.PotPackageIncomplete;
                return false;
            }

            if (baseEntry.Length > MaxPluginArchiveEntryBytes)
            {
                errorCode = ContractCodeCatalog.IpcErrors.PotPackageCorrupt;
                return false;
            }

            using Stream stream = baseEntry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            string text = reader.ReadToEnd();
            Match m = PluginVersionRegex().Match(text);
            if (!m.Success)
            {
                errorCode = ContractCodeCatalog.IpcErrors.PotPackageIdentity;
                return false;
            }

            version = m.Groups[1].Value;
            errorCode = null;
            return true;
        }
        catch (InvalidDataException)
        {
            errorCode = ContractCodeCatalog.IpcErrors.PotPackageCorrupt;
            return false;
        }
        catch (IOException)
        {
            errorCode = ContractCodeCatalog.IpcErrors.PotPackageCorrupt;
            return false;
        }
    }

    internal static PotBundleInspection InspectBundle(
        string potRootDir,
        string pluginZipPath,
        bool verifyManifestHashes = false,
        string? liveServerVersion = null,
        string? pendingVersion = null)
    {
        string cleanPotRoot = AppPaths.StripExtendedLengthPrefix(potRootDir);
        string extPotRoot = AppPaths.EnsureExtendedLengthPrefix(cleanPotRoot);
        string serverDir = Path.Combine(cleanPotRoot, "server");
        string mainTs = Path.Combine(serverDir, "src", "main.ts");
        string packageJson = Path.Combine(serverDir, "package.json");
        string manifestPath = Path.Combine(cleanPotRoot, "manifest.json");

        bool serverExists = File.Exists(AppPaths.EnsureExtendedLengthPrefix(mainTs));
        bool manifestExists = File.Exists(AppPaths.EnsureExtendedLengthPrefix(manifestPath));
        bool pluginExists = File.Exists(AppPaths.EnsureExtendedLengthPrefix(pluginZipPath));

        if (!serverExists && !manifestExists && !pluginExists)
        {
            return new PotBundleInspection(
                false,
                false,
                null,
                "pot_missing",
                "pot-provider server and plugin missing");
        }

        string? manifestVersion = null;
        JsonElement manifestRoot = default;
        JsonDocument? manifestDoc = null;
        try
        {
            if (manifestExists)
            {
                manifestDoc = JsonDocument.Parse(File.ReadAllText(AppPaths.EnsureExtendedLengthPrefix(manifestPath), Utf8NoBom));
                manifestRoot = manifestDoc.RootElement;
                manifestVersion = ReadManifestVersion(manifestRoot);
            }

            if (!serverExists || !manifestExists || string.IsNullOrWhiteSpace(manifestVersion))
            {
                string? fallbackVer = manifestVersion ?? TryReadPackageVersion(packageJson);
                return new PotBundleInspection(
                    serverExists,
                    false,
                    fallbackVer,
                    ContractCodeCatalog.IpcErrors.PotPackageIncomplete,
                    "pot-provider manifest or server files missing");
            }

            if (manifestRoot.TryGetProperty("server_version", out JsonElement srvEl)
                && srvEl.GetString() is { } srvVer
                && !string.Equals(srvVer.Trim().TrimStart('v', 'V'), manifestVersion, StringComparison.OrdinalIgnoreCase))
            {
                return new PotBundleInspection(
                    true,
                    false,
                    manifestVersion,
                    ContractCodeCatalog.IpcErrors.PotVersionMismatch,
                    $"manifest server_version {srvVer} != {manifestVersion}");
            }

            if (manifestRoot.TryGetProperty("plugin_version", out JsonElement plEl)
                && plEl.GetString() is { } plVer
                && !string.Equals(plVer.Trim().TrimStart('v', 'V'), manifestVersion, StringComparison.OrdinalIgnoreCase))
            {
                return new PotBundleInspection(
                    true,
                    false,
                    manifestVersion,
                    ContractCodeCatalog.IpcErrors.PotVersionMismatch,
                    $"manifest plugin_version {plVer} != {manifestVersion}");
            }

            string? pkgVer = TryReadPackageVersion(packageJson);
            if (!string.IsNullOrWhiteSpace(pkgVer)
                && !string.Equals(pkgVer, manifestVersion, StringComparison.OrdinalIgnoreCase))
            {
                return new PotBundleInspection(
                    true,
                    false,
                    manifestVersion,
                    ContractCodeCatalog.IpcErrors.PotVersionMismatch,
                    $"server package.json {pkgVer} != manifest {manifestVersion}");
            }

            if (!TryReadPluginArchiveVersion(pluginZipPath, out string? pluginVer, out string? pluginErr))
            {
                string code = pluginErr ?? ContractCodeCatalog.IpcErrors.PotPackageIncomplete;
                return new PotBundleInspection(
                    true,
                    false,
                    manifestVersion,
                    code,
                    $"plugin archive invalid ({code})");
            }

            if (!string.Equals(pluginVer, manifestVersion, StringComparison.OrdinalIgnoreCase))
            {
                return new PotBundleInspection(
                    true,
                    false,
                    manifestVersion,
                    ContractCodeCatalog.IpcErrors.PotVersionMismatch,
                    $"plugin {pluginVer} != server {manifestVersion}");
            }

            if (!string.IsNullOrWhiteSpace(liveServerVersion))
            {
                string cleanLive = liveServerVersion.Trim().TrimStart('v', 'V');
                if (!string.Equals(cleanLive, manifestVersion, StringComparison.OrdinalIgnoreCase))
                {
                    return new PotBundleInspection(
                        true,
                        false,
                        manifestVersion,
                        ContractCodeCatalog.IpcErrors.PotVersionMismatch,
                        $"running server {cleanLive} != manifest {manifestVersion}");
                }
            }

            if (verifyManifestHashes)
            {
                if (!VerifyBundleManifestFiles(extPotRoot, manifestRoot, pluginZipPath, out string? hashFailCode, out string? hashFailDetail))
                {
                    return new PotBundleInspection(
                        true,
                        false,
                        manifestVersion,
                        hashFailCode ?? ContractCodeCatalog.IpcErrors.PotPackageCorrupt,
                        hashFailDetail ?? "bundle integrity verification failed");
                }
            }

            if (!string.IsNullOrWhiteSpace(pendingVersion))
            {
                return new PotBundleInspection(
                    true,
                    true,
                    manifestVersion,
                    "pot_pending_apply",
                    $"ready v{manifestVersion}; pending v{pendingVersion}");
            }

            return new PotBundleInspection(
                true,
                true,
                manifestVersion,
                "pot_healthy",
                "server + plugin lockstep ready");
        }
        catch (JsonException ex)
        {
            return new PotBundleInspection(
                serverExists,
                false,
                manifestVersion,
                ContractCodeCatalog.IpcErrors.PotPackageCorrupt,
                ex.Message);
        }
        finally
        {
            manifestDoc?.Dispose();
        }
    }

    internal static ProcessStartInfo BuildDenoServerStartInfo(
        string denoExe,
        string potServerDir,
        int port,
        string denoCacheDir,
        string tempDir,
        AppSettings? settings,
        bool offline)
    {
        string cleanServerDir = AppPaths.StripExtendedLengthPrefix(potServerDir);
        string nodeModulesDir = Path.Combine(cleanServerDir, "node_modules");
        bool hasNodeModules = Directory.Exists(AppPaths.EnsureExtendedLengthPrefix(nodeModulesDir));

        string workingDir = hasNodeModules ? nodeModulesDir : cleanServerDir;
        string entryArg = hasNodeModules ? "../src/main.ts" : "src/main.ts";
        string readArg = hasNodeModules ? "--allow-read=.." : "--allow-read=.";

        var psi = new ProcessStartInfo
        {
            FileName = AppPaths.StripExtendedLengthPrefix(denoExe),
            WorkingDirectory = workingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        string[] denoArgs =
        [
            "run",
            "--no-config",
            "--no-lock",
            "--no-prompt",
            "--cached-only",
            "--no-remote",
            "--node-modules-dir=manual",
            "--allow-env",
            offline ? "--allow-net=127.0.0.1" : "--allow-net",
            "--allow-ffi=.",
            readArg,
            entryArg,
            "--host",
            "127.0.0.1",
            "--port",
            port.ToString(CultureInfo.InvariantCulture),
        ];

        foreach (string arg in denoArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        string? proxy = offline ? null : ResolvePotChildProxy(settings);
        ApplySanitizedPotEnvironment(psi, denoCacheDir, tempDir, proxy);
        return psi;
    }

    internal static async Task RunYtDlpPluginProbeAsync(
        string ytDlpExePath,
        string pluginRootDir,
        string baseUrl,
        AppPaths paths,
        CancellationToken ct = default)
    {
        string cleanYtDlp = AppPaths.StripExtendedLengthPrefix(ytDlpExePath);
        if (!File.Exists(cleanYtDlp))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotYtDlpMissing, "yt-dlp executable missing for plugin probe.");
        }

        string cleanPluginRoot = Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(pluginRootDir));
        string expectedArchive = Path.Combine(cleanPluginRoot, PluginArchiveFileName);
        if (!File.Exists(expectedArchive))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageIncomplete, "Plugin archive missing for CLI probe.");
        }

        paths.EnsureCreated();
        string nonce = Guid.NewGuid().ToString("N");
        string probeDir = Path.Combine(AppPaths.StripExtendedLengthPrefix(paths.TempDir), $"pot_cli_{nonce[..12]}");
        string extractorDir = Path.Combine(probeDir, "health", "yt_dlp_plugins", "extractor");
        Directory.CreateDirectory(extractorDir);

        try
        {
            string pyPath = Path.Combine(extractorDir, "pot_health.py");
            string pySource = BuildProbeExtractorPython(expectedArchive);
            await File.WriteAllTextAsync(pyPath, pySource, Utf8NoBom, ct).ConfigureAwait(false);

            var psi = new ProcessStartInfo
            {
                FileName = cleanYtDlp,
                WorkingDirectory = probeDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };

            // --no-plugin-dirs MUST precede all explicit --plugin-dirs flags so host global plugins stay isolated.
            string[] args =
            [
                "--ignore-config",
                "--no-plugin-dirs",
                "--plugin-dirs",
                cleanPluginRoot,
                "--plugin-dirs",
                probeDir,
                "--cache-dir",
                AppPaths.StripExtendedLengthPrefix(paths.YtDlpCacheDir),
                "--no-color",
                "--skip-download",
                "--no-progress",
                "--proxy",
                string.Empty,
                "--extractor-args",
                $"youtubepot-bgutilhttp:base_url={baseUrl}",
                $"fluentytdl-pot-health:{nonce}",
            ];
            foreach (string arg in args)
            {
                psi.ArgumentList.Add(arg);
            }

            foreach (KeyValuePair<string, string> kv in paths.BuildIsolatedChildEnvironment(probeDir))
            {
                psi.Environment[kv.Key] = kv.Value;
            }

            psi.Environment["PYTHONDONTWRITEBYTECODE"] = "1";

            using SafeWaitHandle? jobHandle = OperatingSystem.IsWindows() ? Win32JobObject.CreateKillOnCloseJob() : null;
            using var proc = new Process { StartInfo = psi };
            if (!proc.Start())
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotHealthCheckFailed, "Failed to launch yt-dlp for plugin probe.");
            }

            if (OperatingSystem.IsWindows() && jobHandle is not null)
            {
                Win32JobObject.TryAssign(jobHandle, proc.Handle);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(20));

            Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            Task<string> stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

            try
            {
                await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                ManagedProcessRunner.TryKillProcessTree(proc);
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotHealthCheckFailed, "yt-dlp plugin probe timed out.");
            }
            catch
            {
                ManagedProcessRunner.TryKillProcessTree(proc);
                throw;
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);

            if (proc.ExitCode != 0)
            {
                string combined = $"{stdout}\n{stderr}";
                string code = MapCliProbeFailureCode(combined);
                throw new ToolchainException(code, $"yt-dlp plugin probe exited with code {proc.ExitCode}.");
            }

            bool confirmed = false;
            foreach (string rawLine in stdout.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                int idx = rawLine.IndexOf("FLUENT_POT_PLUGIN ", StringComparison.Ordinal);
                if (idx < 0)
                {
                    continue;
                }

                string jsonPart = rawLine[(idx + "FLUENT_POT_PLUGIN ".Length)..].Trim();
                try
                {
                    using JsonDocument doc = JsonDocument.Parse(jsonPart);
                    JsonElement root = doc.RootElement;
                    if (root.TryGetProperty("nonce", out JsonElement nEl)
                        && string.Equals(nEl.GetString(), nonce, StringComparison.Ordinal)
                        && root.TryGetProperty("imported", out JsonElement impEl)
                        && impEl.ValueKind == JsonValueKind.True)
                    {
                        confirmed = true;
                        break;
                    }
                }
                catch (JsonException)
                {
                    // Ignore non-JSON marker lines.
                }
            }

            if (!confirmed)
            {
                throw new ToolchainException(
                    ContractCodeCatalog.IpcErrors.PotHealthCheckFailed,
                    "yt-dlp plugin probe did not emit valid FLUENT_POT_PLUGIN confirmation.");
            }
        }
        finally
        {
            TryDeleteDirectoryExtended(probeDir);
        }
    }

    internal static void ExtractUpstreamSourceZip(string sourceZipPath, string destDir)
    {
        HashSet<string> fixedFiles = new(StringComparer.OrdinalIgnoreCase)
        {
            "LICENSE",
            "server/package.json",
            "server/package-lock.json",
            "server/deno.lock",
            "server/deno.json",
        };

        string cleanDest = AppPaths.StripExtendedLengthPrefix(destDir);
        string extDest = AppPaths.EnsureExtendedLengthPrefix(cleanDest);
        Directory.CreateDirectory(extDest);

        HashSet<string> extracted = new(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;

        using ZipArchive archive = ZipFile.OpenRead(AppPaths.EnsureExtendedLengthPrefix(sourceZipPath));
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name) && entry.FullName.EndsWith('/'))
            {
                continue;
            }

            string normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
            if (string.IsNullOrWhiteSpace(normalized))
            {
                continue;
            }

            int slashIdx = normalized.IndexOf('/');
            string rel = slashIdx >= 0 ? normalized[(slashIdx + 1)..] : normalized;
            if (string.IsNullOrWhiteSpace(rel))
            {
                continue;
            }

            if (!fixedFiles.Contains(rel)
                && !rel.StartsWith("server/src/", StringComparison.OrdinalIgnoreCase)
                && !rel.StartsWith("plugin/yt_dlp_plugins/", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            // Block Unix symlinks (S_IFLNK = 0xA000 shifted by 16 bits in ExternalAttributes).
            int unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Blocked symlink entry in source zip: {entry.FullName}");
            }

            if (!extracted.Add(rel))
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Duplicate entry in source zip: {rel}");
            }

            totalBytes += entry.Length;
            if (totalBytes > MaxSourceExtractedBytes)
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageCorrupt, "Source archive exceeds 32 MiB limit.");
            }

            string destFile = ResolveContainedPath(cleanDest, rel);
            string extFile = AppPaths.EnsureExtendedLengthPrefix(destFile);
            string? parent = Path.GetDirectoryName(extFile);
            if (!string.IsNullOrWhiteSpace(parent))
            {
                Directory.CreateDirectory(parent);
            }

            using Stream inStream = entry.Open();
            using FileStream outStream = new(extFile, FileMode.Create, FileAccess.Write, FileShare.None);
            inStream.CopyTo(outStream);
        }

        if (!fixedFiles.IsSubsetOf(extracted))
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotPackageIncomplete,
                "Source archive is missing required server metadata/lock files.");
        }
    }

    internal static void VerifyAndCopyReleasePlugin(
        string downloadedPluginZipPath,
        string extractedSourceDir,
        string destPluginZipPath)
    {
        if (!TryReadPluginArchiveVersion(downloadedPluginZipPath, out _, out string? err))
        {
            throw new ToolchainException(err ?? ContractCodeCatalog.IpcErrors.PotPackageCorrupt, "Downloaded release plugin zip is invalid.");
        }

        using (ZipArchive archive = ZipFile.OpenRead(AppPaths.EnsureExtendedLengthPrefix(downloadedPluginZipPath)))
        {
            foreach (string modName in RequiredPluginModules)
            {
                string rel = $"yt_dlp_plugins/extractor/{modName}";
                ZipArchiveEntry? entry = FindZipEntry(archive, rel);
                if (entry is null)
                {
                    throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageIncomplete, $"Release plugin zip missing {rel}.");
                }

                string sourceFile = Path.Combine(
                    AppPaths.StripExtendedLengthPrefix(extractedSourceDir),
                    "plugin",
                    "yt_dlp_plugins",
                    "extractor",
                    modName);
                string extSourceFile = AppPaths.EnsureExtendedLengthPrefix(sourceFile);
                if (!File.Exists(extSourceFile))
                {
                    throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageIdentity, $"Source tag missing plugin file {modName}.");
                }

                using var ms = new MemoryStream();
                using (Stream s = entry.Open())
                {
                    s.CopyTo(ms);
                }

                byte[] releaseBytes = ms.ToArray();
                byte[] sourceBytes = File.ReadAllBytes(extSourceFile);
                if (!releaseBytes.AsSpan().SequenceEqual(sourceBytes))
                {
                    throw new ToolchainException(
                        ContractCodeCatalog.IpcErrors.PotPackageIdentity,
                        $"Plugin file mismatch between release zip and source tag: {modName}");
                }
            }
        }

        string extDest = AppPaths.EnsureExtendedLengthPrefix(destPluginZipPath);
        string? destDir = Path.GetDirectoryName(extDest);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        File.Copy(AppPaths.EnsureExtendedLengthPrefix(downloadedPluginZipPath), extDest, overwrite: true);
    }

    internal static void BuildPluginZipFromSource(string extractedSourceDir, string destPluginZipPath)
    {
        string extractorDir = Path.Combine(
            AppPaths.StripExtendedLengthPrefix(extractedSourceDir),
            "plugin",
            "yt_dlp_plugins",
            "extractor");

        foreach (string modName in RequiredPluginModules)
        {
            string srcFile = Path.Combine(extractorDir, modName);
            if (!File.Exists(AppPaths.EnsureExtendedLengthPrefix(srcFile)))
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageIncomplete, $"Source plugin directory missing {modName}.");
            }
        }

        string extDest = AppPaths.EnsureExtendedLengthPrefix(destPluginZipPath);
        string? destDir = Path.GetDirectoryName(extDest);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        if (File.Exists(extDest))
        {
            File.Delete(extDest);
        }

        using (FileStream fs = new(extDest, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            foreach (string modName in RequiredPluginModules)
            {
                string srcFile = Path.Combine(extractorDir, modName);
                ZipArchiveEntry entry = archive.CreateEntry($"yt_dlp_plugins/extractor/{modName}", CompressionLevel.Optimal);
                using Stream outStream = entry.Open();
                using FileStream inStream = File.OpenRead(AppPaths.EnsureExtendedLengthPrefix(srcFile));
                inStream.CopyTo(outStream);
            }
        }

        if (!TryReadPluginArchiveVersion(destPluginZipPath, out _, out string? err))
        {
            throw new ToolchainException(err ?? ContractCodeCatalog.IpcErrors.PotPackageCorrupt, "Built plugin zip failed verification.");
        }
    }

    internal static void WriteProductionLock(string serverDir, string destinationLockPath)
    {
        string cleanServer = AppPaths.StripExtendedLengthPrefix(serverDir);
        string pkgPath = AppPaths.EnsureExtendedLengthPrefix(Path.Combine(cleanServer, "package.json"));
        string lockPath = AppPaths.EnsureExtendedLengthPrefix(Path.Combine(cleanServer, "deno.lock"));

        JsonObject pkgObj = JsonNode.Parse(File.ReadAllText(pkgPath, Utf8NoBom)) as JsonObject
            ?? throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageCorrupt, "Invalid server/package.json.");
        JsonObject lockObj = JsonNode.Parse(File.ReadAllText(lockPath, Utf8NoBom)) as JsonObject
            ?? throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageCorrupt, "Invalid server/deno.lock.");

        HashSet<string> runtimeDeps = new(StringComparer.Ordinal);
        AddObjectKeys(pkgObj["dependencies"] as JsonObject, runtimeDeps);
        AddObjectKeys(pkgObj["optionalDependencies"] as JsonObject, runtimeDeps);

        HashSet<string> devOnlyDeps = new(StringComparer.Ordinal);
        if (pkgObj["devDependencies"] is JsonObject devObj)
        {
            foreach (KeyValuePair<string, JsonNode?> kv in devObj)
            {
                if (!runtimeDeps.Contains(kv.Key))
                {
                    devOnlyDeps.Add(kv.Key);
                }
            }
        }

        if (lockObj["specifiers"] is not JsonObject specifiers)
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageCorrupt, "Missing specifiers in server/deno.lock.");
        }

        var filtered = new JsonObject();
        foreach (KeyValuePair<string, JsonNode?> kv in specifiers)
        {
            if (IsDevOnlyNpmSpecifier(kv.Key, devOnlyDeps))
            {
                continue;
            }

            filtered[kv.Key] = kv.Value?.DeepClone();
        }

        lockObj["specifiers"] = filtered;
        string jsonOut = lockObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        File.WriteAllText(AppPaths.EnsureExtendedLengthPrefix(destinationLockPath), jsonOut, Utf8NoBom);
    }

    internal static async Task InstallDenoDependenciesAsync(
        string denoExe,
        string serverDir,
        string stageDir,
        AppSettings? settings,
        ObservabilityService? observability,
        CancellationToken ct)
    {
        string cleanStage = AppPaths.StripExtendedLengthPrefix(stageDir);
        string cleanServer = AppPaths.StripExtendedLengthPrefix(serverDir);
        string productionLock = Path.Combine(cleanStage, "production.deno.lock");
        WriteProductionLock(cleanServer, productionLock);
        string lockHashBefore = ComputeSha256Hex(productionLock);

        string denoCache = Path.Combine(cleanStage, "deno-cache");
        string stageTmp = Path.Combine(cleanStage, "install-tmp");
        Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(denoCache));
        Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(stageTmp));

        var psi = new ProcessStartInfo
        {
            FileName = AppPaths.StripExtendedLengthPrefix(denoExe),
            WorkingDirectory = cleanServer,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        string[] args =
        [
            "install",
            "--prod",
            "--frozen",
            $"--lock={productionLock}",
            "--allow-scripts=npm:canvas",
            "--node-modules-linker=hoisted",
        ];
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        string? proxy = ResolvePotChildProxy(settings, "https://registry.npmjs.org/");
        ApplySanitizedPotEnvironment(psi, denoCache, stageTmp, proxy);

        observability?.Log(TraceLogLevel.Info, "pot.install", $"Running deno install --prod --frozen in {cleanServer}");

        using SafeWaitHandle? jobHandle = OperatingSystem.IsWindows() ? Win32JobObject.CreateKillOnCloseJob() : null;
        using var proc = new Process { StartInfo = psi };
        if (!proc.Start())
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotDependencyInstallFailed, "Failed to start deno install.");
        }

        if (OperatingSystem.IsWindows() && jobHandle is not null)
        {
            Win32JobObject.TryAssign(jobHandle, proc.Handle);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(DependencyInstallTimeout);

        Task<string> stdoutTask = proc.StandardOutput.ReadToEndAsync(timeoutCts.Token);
        Task<string> stderrTask = proc.StandardError.ReadToEndAsync(timeoutCts.Token);

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            ManagedProcessRunner.TryKillProcessTree(proc);
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotDependencyInstallTimeout,
                "POT dependency installation timed out after 180 seconds.");
        }
        catch
        {
            ManagedProcessRunner.TryKillProcessTree(proc);
            throw;
        }

        string stdout = await stdoutTask.ConfigureAwait(false);
        string stderr = await stderrTask.ConfigureAwait(false);

        if (proc.ExitCode != 0)
        {
            string combined = SensitiveDataRedactor.Redact($"{stdout}\n{stderr}");
            if (combined.Length > 1500)
            {
                combined = combined[^1500..];
            }

            observability?.Log(TraceLogLevel.Error, "pot.install", $"deno install failed (exit={proc.ExitCode}): {combined}");
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotDependencyInstallFailed,
                $"deno install exited with code {proc.ExitCode}: {combined}");
        }

        string lockHashAfter = ComputeSha256Hex(productionLock);
        if (!string.Equals(lockHashBefore, lockHashAfter, StringComparison.Ordinal))
        {
            throw new ToolchainException(
                ContractCodeCatalog.IpcErrors.PotPackageIdentity,
                "Production lockfile changed during frozen deno install.");
        }
    }

    internal static PotPruneSummary PruneNodeModules(string serverDir)
    {
        string cleanServer = AppPaths.StripExtendedLengthPrefix(serverDir);
        string modulesDir = AppPaths.EnsureExtendedLengthPrefix(Path.Combine(cleanServer, "node_modules"));
        if (!Directory.Exists(modulesDir))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageIncomplete, "Missing server/node_modules after dependency installation.");
        }

        string cleanModulesRoot = Path.TrimEndingDirectorySeparator(AppPaths.StripExtendedLengthPrefix(Path.GetFullPath(modulesDir)));

        Dictionary<string, JsonObject> packages = new(StringComparer.OrdinalIgnoreCase);
        List<string> allFiles = [];
        List<string> allDirs = [];

        WalkDirectoryNoFollow(modulesDir, packages, allFiles, allDirs);

        HashSet<string> keepPackages = CollectProductionPackages(cleanServer, modulesDir, packages);
        List<string> removeFiles = [];
        long totalBytes = 0;
        long removedBytes = 0;

        foreach (string extFile in allFiles)
        {
            long len = new FileInfo(extFile).Length;
            totalBytes += len;

            string? ownerDir = FindOwningPackageDir(extFile, modulesDir, packages);
            if (ownerDir is null)
            {
                string rel = GetRelativeUnixPath(cleanModulesRoot, extFile);
                if (rel.StartsWith(".bin/", StringComparison.OrdinalIgnoreCase)
                    || (rel.StartsWith(".deno/", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(rel, ".deno/.deno.lock", StringComparison.OrdinalIgnoreCase)))
                {
                    removeFiles.Add(extFile);
                    removedBytes += len;
                }
            }
            else if (!keepPackages.Contains(ownerDir)
                || IsUnusedPackageFile(GetRelativeUnixPath(ownerDir, extFile), packages[ownerDir]))
            {
                removeFiles.Add(extFile);
                removedBytes += len;
            }
        }

        foreach (string extFile in removeFiles)
        {
            TryDeleteFileExtended(extFile);
        }

        foreach (string extDir in allDirs.OrderByDescending(d => d.Length))
        {
            try
            {
                if (Directory.Exists(extDir) && !Directory.EnumerateFileSystemEntries(extDir).Any())
                {
                    Directory.Delete(extDir, recursive: false);
                }
            }
            catch
            {
                // Best-effort empty directory cleanup.
            }
        }

        string canvasNode = AppPaths.EnsureExtendedLengthPrefix(
            Path.Combine(cleanServer, "node_modules", "canvas", "build", "Release", "canvas.node"));
        if (!File.Exists(canvasNode))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageIncomplete, "Missing native canvas.node after dependency installation.");
        }

        int removedPackages = Math.Max(0, packages.Count - keepPackages.Count);
        return new PotPruneSummary(totalBytes, Math.Max(0, totalBytes - removedBytes), removeFiles.Count, removedPackages);
    }

    internal static void WritePotManifest(
        string potBundleDir,
        string pluginZipPath,
        string version,
        string? rawTag = null,
        string? sourceUrl = null,
        string? pluginUrl = null)
    {
        string cleanRoot = Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(potBundleDir));
        string extRoot = AppPaths.EnsureExtendedLengthPrefix(cleanRoot);
        var filesObj = new JsonObject();

        foreach (string extFile in Directory.EnumerateFiles(extRoot, "*", SearchOption.AllDirectories))
        {
            string rel = GetRelativeUnixPath(cleanRoot, extFile);
            if (string.Equals(rel, "manifest.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (new FileInfo(extFile).LinkTarget is not null)
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Unexpected symlink in POT bundle: {rel}");
            }

            filesObj[rel] = new JsonObject
            {
                ["size"] = new FileInfo(extFile).Length,
                ["sha256"] = ComputeSha256Hex(extFile),
            };
        }

        string extPlugin = AppPaths.EnsureExtendedLengthPrefix(pluginZipPath);
        long pluginSize = new FileInfo(extPlugin).Length;
        string pluginSha = ComputeSha256Hex(extPlugin);

        string denoLockPath = Path.Combine(cleanRoot, "server", "deno.lock");
        string? denoLockSha = File.Exists(AppPaths.EnsureExtendedLengthPrefix(denoLockPath))
            ? ComputeSha256Hex(denoLockPath)
            : null;

        var manifest = new JsonObject
        {
            ["schema"] = 2,
            ["implementation"] = "brainicism",
            ["bundle_id"] = $"pot-original-v{version}-r1",
            ["bundle_revision"] = 1,
            ["upstream_version"] = version,
            ["server_version"] = version,
            ["plugin_version"] = version,
            ["version"] = version,
            ["platform"] = "windows",
            ["architecture"] = "x64",
            ["entrypoint"] = "server/src/main.ts",
            ["deno_compatibility"] = new JsonObject
            {
                ["minimum"] = MinimumDenoVersion,
                ["before"] = MaximumExclusiveDenoVersion,
            },
            ["files"] = filesObj,
            ["plugin_archive"] = new JsonObject
            {
                ["size"] = pluginSize,
                ["sha256"] = pluginSha,
            },
        };

        if (!string.IsNullOrWhiteSpace(rawTag) || !string.IsNullOrWhiteSpace(sourceUrl) || !string.IsNullOrWhiteSpace(pluginUrl))
        {
            manifest["source_provenance"] = new JsonObject
            {
                ["repository"] = "Brainicism/bgutil-ytdlp-pot-provider",
                ["tag"] = rawTag ?? version,
                ["source_url"] = sourceUrl,
                ["plugin_url"] = pluginUrl,
                ["plugin_sha256"] = pluginSha,
                ["deno_lock_sha256"] = denoLockSha,
            };
        }

        string manifestPath = AppPaths.EnsureExtendedLengthPrefix(Path.Combine(cleanRoot, "manifest.json"));
        string jsonOut = manifest.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        File.WriteAllText(manifestPath, jsonOut, Utf8NoBom);
    }

    internal static async Task RunOfflinePreAcceptanceAsync(
        string denoExe,
        string? ytDlpExe,
        string stagedPotDir,
        string stagedPluginRootDir,
        string expectedVersion,
        AppPaths paths,
        ObservabilityService? observability = null,
        CancellationToken ct = default)
    {
        string cleanPotDir = AppPaths.StripExtendedLengthPrefix(stagedPotDir);
        string serverDir = Path.Combine(cleanPotDir, "server");
        string acceptCacheDir = Path.Combine(cleanPotDir, ".accept-cache");
        string acceptTempDir = Path.Combine(cleanPotDir, ".accept-temp");
        Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(acceptCacheDir));
        Directory.CreateDirectory(AppPaths.EnsureExtendedLengthPrefix(acceptTempDir));

        int port = AllocateLoopbackPort();
        ProcessStartInfo psi = BuildDenoServerStartInfo(
            denoExe,
            serverDir,
            port,
            acceptCacheDir,
            acceptTempDir,
            settings: null,
            offline: true);

        observability?.Log(TraceLogLevel.Info, "pot.accept", $"Starting offline pre-acceptance server on 127.0.0.1:{port} for v{expectedVersion}");

        using SafeWaitHandle? jobHandle = OperatingSystem.IsWindows() ? Win32JobObject.CreateKillOnCloseJob() : null;
        using var proc = new Process { StartInfo = psi };
        StringBuilder stderrTail = new();
        proc.ErrorDataReceived += (_, e) =>
        {
            if (!string.IsNullOrWhiteSpace(e.Data) && stderrTail.Length < 1200)
            {
                stderrTail.AppendLine(e.Data);
            }
        };

        if (!proc.Start())
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotHealthCheckFailed, "Failed to start candidate POT server for pre-acceptance.");
        }

        proc.BeginErrorReadLine();
        if (OperatingSystem.IsWindows() && jobHandle is not null)
        {
            Win32JobObject.TryAssign(jobHandle, proc.Handle);
        }

        try
        {
            using var loopbackHandler = new SocketsHttpHandler { UseProxy = false };
            using var http = new HttpClient(loopbackHandler) { Timeout = TimeSpan.FromSeconds(2) };
            bool pingOk = false;

            for (int attempt = 0; attempt < 80; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                if (proc.HasExited)
                {
                    throw new ToolchainException(
                        ContractCodeCatalog.IpcErrors.PotHealthCheckFailed,
                        $"Candidate POT server exited prematurely (code={proc.ExitCode}): {stderrTail}");
                }

                try
                {
                    using HttpResponseMessage resp = await http.GetAsync($"http://127.0.0.1:{port}/ping", ct).ConfigureAwait(false);
                    if (resp.IsSuccessStatusCode)
                    {
                        using JsonDocument doc = await JsonDocument.ParseAsync(
                            await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                            cancellationToken: ct).ConfigureAwait(false);
                        string? pingVer = doc.RootElement.TryGetProperty("version", out JsonElement vEl) ? vEl.GetString()?.Trim().TrimStart('v', 'V') : null;
                        if (!string.Equals(pingVer, expectedVersion, StringComparison.OrdinalIgnoreCase))
                        {
                            throw new ToolchainException(
                                ContractCodeCatalog.IpcErrors.PotVersionMismatch,
                                $"Candidate POT /ping version '{pingVer}' != expected '{expectedVersion}'.");
                        }

                        pingOk = true;
                        break;
                    }
                }
                catch (ToolchainException)
                {
                    throw;
                }
                catch
                {
                    // Server still starting up.
                }

                await Task.Delay(150, ct).ConfigureAwait(false);
            }

            if (!pingOk)
            {
                throw new ToolchainException(
                    ContractCodeCatalog.IpcErrors.PotHealthCheckFailed,
                    $"Candidate POT /ping timed out on 127.0.0.1:{port}. {stderrTail}");
            }

            if (!string.IsNullOrWhiteSpace(ytDlpExe) && File.Exists(AppPaths.StripExtendedLengthPrefix(ytDlpExe)))
            {
                await RunYtDlpPluginProbeAsync(
                    ytDlpExe,
                    stagedPluginRootDir,
                    $"http://127.0.0.1:{port}",
                    paths,
                    ct).ConfigureAwait(false);
            }

            observability?.Log(TraceLogLevel.Info, "pot.accept", $"Pre-acceptance passed on 127.0.0.1:{port} (v{expectedVersion})");
        }
        finally
        {
            ManagedProcessRunner.TryKillProcessTree(proc);
            TryDeleteDirectoryExtended(acceptCacheDir);
            TryDeleteDirectoryExtended(acceptTempDir);
        }
    }

    internal static string ComputeSha256Hex(string filePath)
    {
        using FileStream fs = File.OpenRead(AppPaths.EnsureExtendedLengthPrefix(filePath));
        byte[] hash = SHA256.HashData(fs);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    internal static void TryDeleteDirectoryExtended(string dirPath)
    {
        try
        {
            string ext = AppPaths.EnsureExtendedLengthPrefix(dirPath);
            if (!Directory.Exists(ext))
            {
                return;
            }

            foreach (string file in Directory.EnumerateFiles(ext, "*", SearchOption.AllDirectories))
            {
                try
                {
                    FileAttributes attrs = File.GetAttributes(file);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                    }
                }
                catch
                {
                    // Best effort attribute clear.
                }
            }

            Directory.Delete(ext, recursive: true);
        }
        catch
        {
            // Best effort cleanup.
        }
    }

    internal static string? TryReadPackageVersion(string packageJsonPath)
    {
        string ext = AppPaths.EnsureExtendedLengthPrefix(packageJsonPath);
        if (!File.Exists(ext))
        {
            return null;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(ext, Utf8NoBom));
            if (doc.RootElement.TryGetProperty("version", out JsonElement vEl))
            {
                return vEl.GetString()?.Trim().TrimStart('v', 'V');
            }
        }
        catch
        {
            // Invalid package.json falls through as null.
        }

        return null;
    }

    private static bool VerifyBundleManifestFiles(
        string extPotRoot,
        JsonElement manifestRoot,
        string pluginZipPath,
        out string? failCode,
        out string? failDetail)
    {
        failCode = null;
        failDetail = null;

        if (manifestRoot.TryGetProperty("plugin_archive", out JsonElement paEl)
            && paEl.ValueKind == JsonValueKind.Object)
        {
            string extPlugin = AppPaths.EnsureExtendedLengthPrefix(pluginZipPath);
            long actualSize = new FileInfo(extPlugin).Length;
            long? expectedSize = paEl.TryGetProperty("size", out JsonElement sEl) && sEl.TryGetInt64(out long sv) ? sv : null;
            string? expectedSha = paEl.TryGetProperty("sha256", out JsonElement hEl) ? hEl.GetString() : null;
            if ((expectedSize.HasValue && actualSize != expectedSize.Value)
                || (!string.IsNullOrWhiteSpace(expectedSha)
                    && !string.Equals(ComputeSha256Hex(extPlugin), expectedSha, StringComparison.OrdinalIgnoreCase)))
            {
                failCode = ContractCodeCatalog.IpcErrors.PotPackageCorrupt;
                failDetail = $"Corrupt plugin archive {PluginArchiveFileName}";
                return false;
            }
        }

        if (!manifestRoot.TryGetProperty("files", out JsonElement filesEl) || filesEl.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        string cleanPotRoot = AppPaths.StripExtendedLengthPrefix(extPotRoot);
        Dictionary<string, JsonElement> listed = new(StringComparer.Ordinal);
        foreach (JsonProperty prop in filesEl.EnumerateObject())
        {
            listed[prop.Name] = prop.Value;
        }

        bool isSchema2 = manifestRoot.TryGetProperty("schema", out JsonElement scEl) && scEl.TryGetInt32(out int sc) && sc == 2;
        if (isSchema2)
        {
            foreach (string req in RequiredBundleFiles)
            {
                if (!listed.ContainsKey(req))
                {
                    failCode = ContractCodeCatalog.IpcErrors.PotPackageIncomplete;
                    failDetail = $"Manifest missing required file {req}";
                    return false;
                }
            }
        }

        foreach ((string rel, JsonElement meta) in listed)
        {
            string resolved;
            try
            {
                resolved = ResolveContainedPath(cleanPotRoot, rel);
            }
            catch (ToolchainException)
            {
                failCode = ContractCodeCatalog.IpcErrors.PotPackagePath;
                failDetail = $"Invalid manifest path: {rel}";
                return false;
            }

            string extFile = AppPaths.EnsureExtendedLengthPrefix(resolved);
            if (!File.Exists(extFile))
            {
                failCode = ContractCodeCatalog.IpcErrors.PotPackageIncomplete;
                failDetail = $"Missing bundle file: {rel}";
                return false;
            }

            var info = new FileInfo(extFile);
            if (info.LinkTarget is not null)
            {
                failCode = ContractCodeCatalog.IpcErrors.PotPackagePath;
                failDetail = $"Blocked symlink in bundle: {rel}";
                return false;
            }

            if (meta.TryGetProperty("size", out JsonElement szEl) && szEl.TryGetInt64(out long expectedSz) && info.Length != expectedSz)
            {
                failCode = ContractCodeCatalog.IpcErrors.PotPackageCorrupt;
                failDetail = $"Size mismatch for {rel}";
                return false;
            }

            if (meta.TryGetProperty("sha256", out JsonElement shEl) && shEl.GetString() is { } expectedHash)
            {
                if (!string.Equals(ComputeSha256Hex(extFile), expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    failCode = ContractCodeCatalog.IpcErrors.PotPackageCorrupt;
                    failDetail = $"SHA-256 mismatch for {rel}";
                    return false;
                }
            }
        }

        return true;
    }

    private static string? ReadManifestVersion(JsonElement root)
    {
        if (root.TryGetProperty("upstream_version", out JsonElement upEl) && !string.IsNullOrWhiteSpace(upEl.GetString()))
        {
            return upEl.GetString()!.Trim().TrimStart('v', 'V');
        }

        if (root.TryGetProperty("version", out JsonElement vEl) && !string.IsNullOrWhiteSpace(vEl.GetString()))
        {
            return vEl.GetString()!.Trim().TrimStart('v', 'V');
        }

        return null;
    }

    private static ZipArchiveEntry? FindZipEntry(ZipArchive archive, string normalizedUnixPath)
    {
        foreach (ZipArchiveEntry e in archive.Entries)
        {
            string clean = e.FullName.Replace('\\', '/').TrimStart('/');
            if (string.Equals(clean, normalizedUnixPath, StringComparison.OrdinalIgnoreCase))
            {
                return e;
            }
        }

        return null;
    }

    private static void ApplySanitizedPotEnvironment(
        ProcessStartInfo psi,
        string denoCacheDir,
        string tempDir,
        string? proxy)
    {
        foreach (string key in psi.Environment.Keys.ToArray())
        {
            if (key.EndsWith("_proxy", StringComparison.OrdinalIgnoreCase))
            {
                psi.Environment.Remove(key);
            }
        }

        psi.Environment["PATH"] = string.Empty;
        psi.Environment["DENO_DIR"] = AppPaths.StripExtendedLengthPrefix(denoCacheDir);
        psi.Environment["DENO_NO_UPDATE_CHECK"] = "1";
        psi.Environment["DENO_NO_PROMPT"] = "1";
        psi.Environment["TEMP"] = AppPaths.StripExtendedLengthPrefix(tempDir);
        psi.Environment["TMP"] = AppPaths.StripExtendedLengthPrefix(tempDir);
        psi.Environment["NO_PROXY"] = "127.0.0.1,localhost,::1";

        if (!string.IsNullOrWhiteSpace(proxy))
        {
            psi.Environment["HTTP_PROXY"] = proxy;
            psi.Environment["HTTPS_PROXY"] = proxy;
            psi.Environment["ALL_PROXY"] = proxy;
        }
    }

    private static string? ResolvePotChildProxy(AppSettings? settings, string probeTargetUrl = "https://www.youtube.com/")
    {
        if (settings is null || settings.ProxyMode == ProxyModeKind.Off)
        {
            return null;
        }

        if (settings.ProxyMode is ProxyModeKind.Http or ProxyModeKind.Socks5)
        {
            if (string.IsNullOrWhiteSpace(settings.ProxyAddress))
            {
                return null;
            }

            string trimmed = settings.ProxyAddress.Trim();
            if (trimmed.Contains("://", StringComparison.Ordinal))
            {
                return trimmed;
            }

            string scheme = settings.ProxyMode == ProxyModeKind.Socks5 ? "socks5" : "http";
            return $"{scheme}://{trimmed}";
        }

        try
        {
            var target = new Uri(probeTargetUrl);
            IWebProxy sysProxy = WebRequest.GetSystemWebProxy();
            if (sysProxy.IsBypassed(target))
            {
                return null;
            }

            Uri? resolved = sysProxy.GetProxy(target);
            if (resolved is null || Uri.Compare(resolved, target, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0)
            {
                return null;
            }

            return resolved.AbsoluteUri.TrimEnd('/');
        }
        catch
        {
            return null;
        }
    }

    private static int AllocateLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static string BuildProbeExtractorPython(string expectedArchivePath)
    {
        string escapedArchive = JsonSerializer.Serialize(expectedArchivePath);
        return $$"""
import json
import os
import sys
from yt_dlp.extractor.common import InfoExtractor

class FluentPotHealthIE(InfoExtractor):
    IE_NAME = 'fluentytdl-pot-health'
    _VALID_URL = r'fluentytdl-pot-health:(?P<id>[a-f0-9]+)'

    def _real_extract(self, url):
        from yt_dlp.extractor.youtube import YoutubeIE
        from yt_dlp.extractor.youtube.pot._director import initialize_pot_director
        from yt_dlp_plugins.extractor import getpot_bgutil, getpot_bgutil_http
        from yt_dlp.utils import ExtractorError
        archive = {{escapedArchive}}
        for module, member in (
            (getpot_bgutil, 'getpot_bgutil.py'),
            (getpot_bgutil_http, 'getpot_bgutil_http.py'),
        ):
            expected = os.path.normcase(os.path.realpath(os.path.join(
                archive, 'yt_dlp_plugins', 'extractor', member)))
            actual = os.path.normcase(os.path.realpath(getattr(module, '__file__', '') or ''))
            if actual != expected:
                raise ExtractorError('pot_plugin_conflict', expected=True)
        director = initialize_pot_director(YoutubeIE(self._downloader))
        director.providers = {
            key: provider for key, provider in director.providers.items()
            if type(provider) is getpot_bgutil_http.BgUtilHTTPPTP
        }
        if not director.providers:
            raise ExtractorError('pot_plugin_incompatible', expected=True)
        self.to_screen('FLUENT_POT_PLUGIN ' + json.dumps({'nonce': self._match_id(url), 'imported': True}))
        sys.stdout.flush()
        return self.playlist_result([], 'pot-health')

__all__ = ['FluentPotHealthIE']
""";
    }

    private static string MapCliProbeFailureCode(string output)
    {
        if (output.Contains("pot_plugin_conflict", StringComparison.Ordinal))
        {
            return ContractCodeCatalog.IpcErrors.PotPluginConflict;
        }

        if (output.Contains("pot_plugin_incompatible", StringComparison.Ordinal)
            || output.Contains("No module named", StringComparison.Ordinal)
            || output.Contains("cannot import name", StringComparison.Ordinal))
        {
            return ContractCodeCatalog.IpcErrors.PotPluginIncompatible;
        }

        return ContractCodeCatalog.IpcErrors.PotHealthCheckFailed;
    }

    private static string ResolveContainedPath(string rootDir, string relativeUnixPath)
    {
        if (string.IsNullOrWhiteSpace(relativeUnixPath)
            || relativeUnixPath.Contains('\\', StringComparison.Ordinal)
            || relativeUnixPath.Contains(':', StringComparison.Ordinal)
            || relativeUnixPath.StartsWith('/'))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Unsafe path: {relativeUnixPath}");
        }

        string[] parts = relativeUnixPath.Split('/');
        foreach (string p in parts)
        {
            if (p is "" or "." or ".."
                || p.EndsWith('.')
                || p.EndsWith(' ')
                || WindowsReservedDeviceRegex().IsMatch(p))
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Unsafe path segment '{p}' in '{relativeUnixPath}'");
            }
        }

        string normalizedRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string combined = Path.GetFullPath(Path.Combine(normalizedRoot, Path.Combine(parts)));
        if (!combined.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Path escapes root: {relativeUnixPath}");
        }

        return combined;
    }

    private static void AddObjectKeys(JsonObject? obj, HashSet<string> target)
    {
        if (obj is null)
        {
            return;
        }

        foreach (KeyValuePair<string, JsonNode?> kv in obj)
        {
            target.Add(kv.Key);
        }
    }

    private static bool IsDevOnlyNpmSpecifier(string specifier, HashSet<string> devOnlyDeps)
    {
        if (!specifier.StartsWith("npm:", StringComparison.Ordinal))
        {
            return false;
        }

        string rest = specifier[4..];
        int atIdx = rest.LastIndexOf('@');
        if (atIdx <= 0)
        {
            return false;
        }

        string pkgName = rest[..atIdx];
        return devOnlyDeps.Contains(pkgName);
    }

    private static void WalkDirectoryNoFollow(
        string extModulesRoot,
        Dictionary<string, JsonObject> packages,
        List<string> allFiles,
        List<string> allDirs)
    {
        var stack = new Stack<string>();
        stack.Push(extModulesRoot);

        while (stack.Count > 0)
        {
            string current = stack.Pop();
            var dirInfo = new DirectoryInfo(current);
            if (dirInfo.LinkTarget is not null)
            {
                throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Blocked symlink directory in node_modules: {dirInfo.Name}");
            }

            foreach (DirectoryInfo sub in dirInfo.EnumerateDirectories())
            {
                if (sub.LinkTarget is not null)
                {
                    throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Blocked symlink directory in node_modules: {sub.Name}");
                }

                allDirs.Add(sub.FullName);
                stack.Push(sub.FullName);
            }

            bool hasPkgJson = false;
            foreach (FileInfo file in dirInfo.EnumerateFiles())
            {
                if (file.LinkTarget is not null)
                {
                    throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Blocked symlink file in node_modules: {file.Name}");
                }

                allFiles.Add(file.FullName);
                if (string.Equals(file.Name, "package.json", StringComparison.OrdinalIgnoreCase))
                {
                    hasPkgJson = true;
                }
            }

            if (hasPkgJson)
            {
                DirectoryInfo? parent = dirInfo.Parent;
                DirectoryInfo? grandParent = parent?.Parent;
                bool isPackageRoot = parent is not null
                    && (string.Equals(parent.Name, "node_modules", StringComparison.OrdinalIgnoreCase)
                        || (parent.Name.StartsWith('@')
                            && grandParent is not null
                            && string.Equals(grandParent.Name, "node_modules", StringComparison.OrdinalIgnoreCase)));

                if (isPackageRoot)
                {
                    string pkgFile = Path.Combine(dirInfo.FullName, "package.json");
                    JsonObject pkgObj = JsonNode.Parse(File.ReadAllText(pkgFile, Utf8NoBom)) as JsonObject
                        ?? throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotDependencyInstallFailed, $"Invalid package.json in {dirInfo.Name}");
                    packages[dirInfo.FullName] = pkgObj;
                }
            }
        }
    }

    private static HashSet<string> CollectProductionPackages(
        string cleanServer,
        string extModulesRoot,
        Dictionary<string, JsonObject> packages)
    {
        string extServerPkg = AppPaths.EnsureExtendedLengthPrefix(Path.Combine(cleanServer, "package.json"));
        JsonObject rootPkg = JsonNode.Parse(File.ReadAllText(extServerPkg, Utf8NoBom)) as JsonObject
            ?? throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackageCorrupt, "Invalid server/package.json.");

        HashSet<string> keep = new(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<(string Dir, JsonObject Pkg)>();
        pending.Push((AppPaths.EnsureExtendedLengthPrefix(cleanServer), rootPkg));

        while (pending.Count > 0)
        {
            (string parentDir, JsonObject pkg) = pending.Pop();
            var optional = new HashSet<string>(StringComparer.Ordinal);
            AddObjectKeys(pkg["optionalDependencies"] as JsonObject, optional);

            var peers = new HashSet<string>(StringComparer.Ordinal);
            AddObjectKeys(pkg["peerDependencies"] as JsonObject, peers);

            var regular = new HashSet<string>(StringComparer.Ordinal);
            AddObjectKeys(pkg["dependencies"] as JsonObject, regular);

            var allDeps = new HashSet<string>(regular, StringComparer.Ordinal);
            allDeps.UnionWith(peers);
            allDeps.UnionWith(optional);

            JsonObject? peerMeta = pkg["peerDependenciesMeta"] as JsonObject;
            string cleanServerPrefix = Path.TrimEndingDirectorySeparator(AppPaths.EnsureExtendedLengthPrefix(cleanServer));

            foreach (string name in allDeps)
            {
                if (!PackageNameRegex().IsMatch(name))
                {
                    throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotPackagePath, $"Invalid npm package name: {name}");
                }

                string? resolvedDir = ResolvePackageInAncestors(parentDir, cleanServerPrefix, name, packages);
                if (resolvedDir is null)
                {
                    bool isOptPeer = peers.Contains(name)
                        && !regular.Contains(name)
                        && peerMeta?[name]?["optional"]?.GetValue<bool>() == true;
                    if (optional.Contains(name) || isOptPeer)
                    {
                        continue;
                    }

                    // Fall back to hoisted root node_modules lookup when peer lives at root.
                    resolvedDir = Path.Combine(extModulesRoot, name.Replace('/', Path.DirectorySeparatorChar));
                    if (!packages.ContainsKey(resolvedDir))
                    {
                        throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotDependencyInstallFailed, $"Missing POT production dependency: {name}");
                    }
                }

                if (keep.Add(resolvedDir))
                {
                    pending.Push((resolvedDir, packages[resolvedDir]));
                }
            }
        }

        if (keep.Count == 0)
        {
            throw new ToolchainException(ContractCodeCatalog.IpcErrors.PotDependencyInstallFailed, "Empty POT production dependency tree.");
        }

        return keep;
    }

    private static string? ResolvePackageInAncestors(
        string startDir,
        string serverRootDir,
        string pkgName,
        Dictionary<string, JsonObject> packages)
    {
        string relPkg = pkgName.Replace('/', Path.DirectorySeparatorChar);
        string? cur = startDir;
        while (!string.IsNullOrEmpty(cur) && cur.StartsWith(serverRootDir, StringComparison.OrdinalIgnoreCase))
        {
            string name = Path.GetFileName(cur);
            if (!string.Equals(name, "node_modules", StringComparison.OrdinalIgnoreCase))
            {
                string candidate = Path.Combine(cur, "node_modules", relPkg);
                if (packages.ContainsKey(candidate))
                {
                    return candidate;
                }
            }

            if (string.Equals(Path.TrimEndingDirectorySeparator(cur), serverRootDir, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            cur = Path.GetDirectoryName(cur);
        }

        return null;
    }

    private static string? FindOwningPackageDir(
        string filePath,
        string modulesRoot,
        Dictionary<string, JsonObject> packages)
    {
        string? cur = Path.GetDirectoryName(filePath);
        while (!string.IsNullOrEmpty(cur)
            && cur.Length >= modulesRoot.Length
            && !string.Equals(cur, modulesRoot, StringComparison.OrdinalIgnoreCase))
        {
            if (packages.ContainsKey(cur))
            {
                return cur;
            }

            cur = Path.GetDirectoryName(cur);
        }

        return null;
    }

    private static bool IsUnusedPackageFile(string relUnixPath, JsonObject pkg)
    {
        string[] parts = relUnixPath.ToLowerInvariant().Split('/');
        string fileName = parts[^1];

        foreach (string part in parts)
        {
            if (part.StartsWith("license", StringComparison.Ordinal)
                || part.StartsWith("licence", StringComparison.Ordinal)
                || part.StartsWith("copying", StringComparison.Ordinal)
                || part.StartsWith("copyright", StringComparison.Ordinal)
                || part.StartsWith("notice", StringComparison.Ordinal))
            {
                return false;
            }
        }

        List<string> runtimeTargets = [];
        CollectRuntimeTargetStrings(pkg["main"], runtimeTargets);
        CollectRuntimeTargetStrings(pkg["module"], runtimeTargets);
        CollectRuntimeTargetStrings(pkg["exports"], runtimeTargets);
        CollectRuntimeTargetStrings(pkg["browser"], runtimeTargets);

        foreach (string target in runtimeTargets)
        {
            if (string.Equals(target, relUnixPath, StringComparison.OrdinalIgnoreCase) || target == "*")
            {
                return false;
            }

            string[] targetParts = target.ToLowerInvariant().Split('/');
            for (int i = 0; i < Math.Min(parts.Length - 1, targetParts.Length - 1); i++)
            {
                if (UnusedDirs.Contains(targetParts[i]) && string.Equals(parts[i], targetParts[i], StringComparison.Ordinal))
                {
                    bool prefixMatches = true;
                    for (int k = 0; k <= i; k++)
                    {
                        if (!string.Equals(parts[k], targetParts[k], StringComparison.Ordinal))
                        {
                            prefixMatches = false;
                            break;
                        }
                    }

                    if (prefixMatches)
                    {
                        return false;
                    }
                }
            }
        }

        if (fileName == "package.json")
        {
            return false;
        }

        foreach (string suffix in UnusedSuffixes)
        {
            if (fileName.EndsWith(suffix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        for (int i = 0; i < parts.Length - 1; i++)
        {
            if (UnusedDirs.Contains(parts[i]))
            {
                return true;
            }
        }

        string ext = Path.GetExtension(fileName);
        if ((fileName.StartsWith("changelog", StringComparison.Ordinal)
                || fileName.StartsWith("history", StringComparison.Ordinal)
                || fileName.StartsWith("contributing", StringComparison.Ordinal))
            && (ext is ".md" or ".markdown" or ".rst" or ".txt" or ""))
        {
            return true;
        }

        if (fileName.StartsWith("tsconfig", StringComparison.Ordinal) && ext == ".json")
        {
            return true;
        }

        if (fileName.StartsWith(".eslintrc", StringComparison.Ordinal)
            || fileName.StartsWith(".prettierrc", StringComparison.Ordinal)
            || fileName is ".npmignore" or ".gitignore" or ".editorconfig" or ".travis.yml" or "eslint.config.js")
        {
            return true;
        }

        string? pkgName = pkg["name"]?.GetValue<string>();
        if (string.Equals(pkgName, "canvas", StringComparison.Ordinal))
        {
            if (fileName.EndsWith(".cc", StringComparison.Ordinal)
                || fileName.EndsWith(".h", StringComparison.Ordinal)
                || fileName.EndsWith(".gyp", StringComparison.Ordinal)
                || fileName.EndsWith(".gypi", StringComparison.Ordinal)
                || fileName.EndsWith(".sln", StringComparison.Ordinal)
                || fileName.EndsWith(".vcxproj", StringComparison.Ordinal)
                || fileName.EndsWith(".vcxproj.filters", StringComparison.Ordinal)
                || parts[..^1].Contains("obj"))
            {
                return true;
            }
        }

        return false;
    }

    private static void CollectRuntimeTargetStrings(JsonNode? node, List<string> outTargets)
    {
        if (node is null)
        {
            return;
        }

        if (node is JsonValue val && val.TryGetValue(out string? s) && !string.IsNullOrWhiteSpace(s))
        {
            outTargets.Add(s.StartsWith("./", StringComparison.Ordinal) ? s[2..] : s);
        }
        else if (node is JsonObject obj)
        {
            foreach (KeyValuePair<string, JsonNode?> kv in obj)
            {
                if (!string.Equals(kv.Key, "types", StringComparison.Ordinal))
                {
                    CollectRuntimeTargetStrings(kv.Value, outTargets);
                }
            }
        }
        else if (node is JsonArray arr)
        {
            foreach (JsonNode? child in arr)
            {
                CollectRuntimeTargetStrings(child, outTargets);
            }
        }
    }

    private static string GetRelativeUnixPath(string rootDir, string fullFilePath)
    {
        string cleanRoot = Path.TrimEndingDirectorySeparator(AppPaths.StripExtendedLengthPrefix(rootDir));
        string cleanFile = AppPaths.StripExtendedLengthPrefix(fullFilePath);
        return Path.GetRelativePath(cleanRoot, cleanFile).Replace('\\', '/');
    }

    private static void TryDeleteFileExtended(string extFile)
    {
        try
        {
            FileAttributes attrs = File.GetAttributes(extFile);
            if ((attrs & FileAttributes.ReadOnly) != 0)
            {
                File.SetAttributes(extFile, attrs & ~FileAttributes.ReadOnly);
            }

            File.Delete(extFile);
        }
        catch
        {
            // Best effort.
        }
    }

    [GeneratedRegex(@"^(\d+)\.(\d+)\.(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex StrictSemverRegex();

    [GeneratedRegex(@"^__version__\s*=\s*['""](\d+\.\d+\.\d+)['""]\s*$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex PluginVersionRegex();

    [GeneratedRegex(@"^(?:con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsReservedDeviceRegex();

    [GeneratedRegex(@"^(?:@[^./\\:]+/)?[^./\\:][^/\\:]*$", RegexOptions.CultureInvariant)]
    private static partial Regex PackageNameRegex();
}
