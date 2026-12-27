using System.Collections.Concurrent;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Toolchain;

/// <param name="Fixed">
/// The user or the task named this core. Otherwise the app chose it, and may take another one when it cannot be had.
/// </param>
public readonly record struct YtDlpCoreChoice(YtDlpChannelKind Core, bool Fixed);

/// <summary>
/// The yt-dlp builds on disk: up to one per kind, each in its own folder. A core is downloaded when a task first
/// needs it, so a missing or broken one only affects the tasks that use it.
/// </summary>
public sealed class YtDlpCores
{
    /// <summary>Diagnosis code of a task whose core is missing and could not be downloaded.</summary>
    public const string UnavailableCode = "ytdlp_core_unavailable";

    private const string LeftoverMark = ".old-";
    private static readonly TimeSpan RetryDownloadAfter = TimeSpan.FromMinutes(10);

    private readonly ToolPaths _paths;
    private readonly Func<YtDlpChannelKind, CancellationToken, Task> _download;
    private readonly ObservabilityService? _observability;
    private readonly ConcurrentDictionary<YtDlpChannelKind, Lazy<Task>> _downloads = new();
    private readonly ConcurrentDictionary<YtDlpChannelKind, DateTimeOffset> _failedAt = new();
    private readonly Lock _moveLock = new();

    internal YtDlpCores(
        ToolPaths paths,
        Func<YtDlpChannelKind, CancellationToken, Task> download,
        ObservabilityService? observability)
    {
        _paths = paths;
        _download = download;
        _observability = observability;
    }

    /// <summary>Every kind, the ones the app prefers first.</summary>
    public static IReadOnlyList<YtDlpChannelKind> All { get; } =
        [YtDlpChannelKind.Stable, YtDlpChannelKind.Nightly, YtDlpChannelKind.Master, YtDlpChannelKind.Sabr];

    public string GetPath(YtDlpChannelKind core) => _paths.GetYtDlpPath(core);

    public bool IsInstalled(YtDlpChannelKind core) => File.Exists(GetPath(core));

    /// <summary>For checks that work with any core. Falls back to where the preferred one would be.</summary>
    public string AnyPath()
    {
        MoveOldLayout();
        return GetPath(All.FirstOrDefault(IsInstalled, All[0]));
    }

    internal YtDlpChannelKind? CoreAt(string executablePath)
    {
        string full = Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(executablePath));
        foreach (YtDlpChannelKind core in All)
        {
            if (string.Equals(full, Path.GetFullPath(AppPaths.StripExtendedLengthPrefix(GetPath(core))), StringComparison.OrdinalIgnoreCase))
            {
                return core;
            }
        }

        return null;
    }

    /// <summary>Makes sure the core can run, downloading it if needed, and says which one to use.</summary>
    /// <exception cref="ToolchainException">The core is missing and could not be downloaded.</exception>
    public async Task<YtDlpChannelKind> EnsureAsync(YtDlpCoreChoice choice, CancellationToken ct)
    {
        MoveOldLayout();
        if (IsInstalled(choice.Core))
        {
            return choice.Core;
        }

        YtDlpChannelKind? other = choice.Fixed ? null : All.Where(IsInstalled).Select(c => (YtDlpChannelKind?)c).FirstOrDefault();
        if (other is not null
            && _failedAt.TryGetValue(choice.Core, out DateTimeOffset failed)
            && DateTimeOffset.UtcNow - failed < RetryDownloadAfter)
        {
            return other.Value;
        }

        try
        {
            // Shared by every task that waits for this core, so one of them giving up does not stop it.
            Task download = _downloads.GetOrAdd(
                choice.Core,
                core => new Lazy<Task>(() => Task.Run(() => DownloadAsync(core)))).Value;
            await download.WaitAsync(ct).ConfigureAwait(false);
            return choice.Core;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _observability?.Log(TraceLogLevel.Warning, "toolchain.core", $"yt-dlp core '{choice.Core}' could not be installed: {ex.Message}");
            return other ?? throw new ToolchainException(
                UnavailableCode,
                $"yt-dlp core unavailable: {choice.Core.ToString().ToLowerInvariant()} ({ex.Message})",
                ex);
        }
    }

    private async Task DownloadAsync(YtDlpChannelKind core)
    {
        try
        {
            _observability?.Log(TraceLogLevel.Info, "toolchain.core", $"yt-dlp core '{core}' is needed and not installed; downloading.");
            await _download(core, CancellationToken.None).ConfigureAwait(false);
            _failedAt.TryRemove(core, out _);
        }
        catch
        {
            _failedAt[core] = DateTimeOffset.UtcNow;
            throw;
        }
        finally
        {
            _downloads.TryRemove(core, out _);
        }
    }

    /// <summary>Earlier versions kept a single yt-dlp directly in <c>tools/yt-dlp</c>; it moves to its core's folder.</summary>
    public void MoveOldLayout()
    {
        string root = _paths.GetYtDlpRoot();
        string oldExe = Path.Combine(root, ToolPaths.GetExecutableName(ExternalToolKind.YtDlp));
        if (!File.Exists(oldExe))
        {
            return;
        }

        lock (_moveLock)
        {
            // Without a record of its kind it counts as the SABR build: that was the default, and its update check
            // compares file hashes, so a wrong guess is put right by the next update.
            YtDlpChannelKind core = Enum.TryParse(ToolInstallManifest.TryRead(root)?.Channel, ignoreCase: true, out YtDlpChannelKind known)
                ? known
                : YtDlpChannelKind.Sabr;
            if (!File.Exists(oldExe) || IsInstalled(core))
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(_paths.GetYtDlpDirectory(core));
                string oldManifest = Path.Combine(root, "manifest.json");
                if (File.Exists(oldManifest))
                {
                    File.Move(oldManifest, Path.Combine(_paths.GetYtDlpDirectory(core), "manifest.json"), overwrite: true);
                }

                File.Move(oldExe, GetPath(core));
                _observability?.Log(TraceLogLevel.Info, "toolchain.core", $"Moved the installed yt-dlp to its own folder as '{core}'.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _observability?.Log(TraceLogLevel.Warning, "toolchain.core", $"Could not move the installed yt-dlp yet: {ex.Message}");
            }
        }
    }

    /// <summary>Puts a new core folder in place of the old one, or changes nothing when the old one is in use.</summary>
    internal static async Task ReplaceFolderAsync(string newDir, string targetDir, CancellationToken ct)
    {
        string parent = Path.GetDirectoryName(targetDir)!;
        string name = Path.GetFileName(targetDir);
        Directory.CreateDirectory(parent);
        foreach (string leftover in Directory.EnumerateDirectories(parent, name + LeftoverMark + "*").ToArray())
        {
            PotBundleManager.TryDeleteDirectoryExtended(leftover);
        }

        string? oldDir = null;
        if (Directory.Exists(targetDir))
        {
            oldDir = Path.Combine(parent, $"{name}{LeftoverMark}{Guid.NewGuid():N}");
            await MoveFolderAsync(targetDir, oldDir, ct).ConfigureAwait(false);
        }

        try
        {
            await MoveFolderAsync(newDir, targetDir, ct).ConfigureAwait(false);
        }
        catch when (oldDir is not null)
        {
            await MoveFolderAsync(oldDir, targetDir, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        if (oldDir is not null)
        {
            PotBundleManager.TryDeleteDirectoryExtended(oldDir);
        }
    }

    /// <summary>Virus scanners hold on to a fresh program for a moment, so a refused move is tried again.</summary>
    private static async Task MoveFolderAsync(string from, string to, CancellationToken ct)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                Directory.Move(from, to);
                return;
            }
            catch (Exception ex) when (attempt < 10 && ex is IOException or UnauthorizedAccessException && !Directory.Exists(to))
            {
                await Task.Delay(200, ct).ConfigureAwait(false);
            }
        }
    }
}
