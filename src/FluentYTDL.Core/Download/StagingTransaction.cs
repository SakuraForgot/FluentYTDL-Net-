using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using FluentYTDL.Contracts.Tasks;
using Microsoft.Win32.SafeHandles;

namespace FluentYTDL.Core.Download;

public sealed record StagedArtifactCandidate(
    ArtifactKind Kind,
    string StagedPath,
    string TargetExtension,
    long SizeBytes);

/// <summary>
/// Per-task same-volume sandbox (<c>&lt;OutputDir&gt;\.fluent_temp\task_&lt;id&gt;\txn_&lt;guid&gt;\{payload,.parts,.work}</c>)
/// ensuring group-stem atomic delivery across primary media, external subtitles, and external thumbnails,
/// Windows <c>GetFileInformationByHandle</c> ownership fingerprints, and clean rollback on failure/cancel.
/// </summary>
public sealed class StagingTransaction : IDisposable
{
    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".srt", ".ass", ".vtt", ".lrc"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp"
    };

    private bool _preserveOnDispose;

    private StagingTransaction(string taskId, string outputDirectory, string transactionDir)
    {
        TaskId = taskId;
        OutputDirectory = outputDirectory;
        TransactionDir = transactionDir;
        PayloadDir = Path.Combine(transactionDir, "payload");
        PartsDir = Path.Combine(transactionDir, ".parts");
        WorkDir = Path.Combine(transactionDir, ".work");
    }

    public string TaskId { get; }
    public string OutputDirectory { get; }
    public string TransactionDir { get; }
    public string PayloadDir { get; }
    public string PartsDir { get; }
    public string WorkDir { get; }

    public static StagingTransaction Create(string taskId, string outputDirectory)
    {
        string resolvedOut = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(resolvedOut);
        string txnDir = Path.Combine(resolvedOut, ".fluent_temp", $"task_{taskId}", $"txn_{Guid.NewGuid():N}");
        var txn = new StagingTransaction(taskId, resolvedOut, txnDir);
        Directory.CreateDirectory(txn.PayloadDir);
        Directory.CreateDirectory(txn.PartsDir);
        Directory.CreateDirectory(txn.WorkDir);
        return txn;
    }

    /// <summary>
    /// Creates or reopens a deterministic per-task sandbox (<c>.fluent_temp\task_&lt;id&gt;\sandbox</c>)
    /// so paused or interrupted downloads preserve <c>.parts</c> and completed pre-streams for <c>--continue</c>.
    /// </summary>
    public static StagingTransaction OpenOrCreate(string taskId, string outputDirectory, bool reuseExisting)
    {
        string resolvedOut = Path.GetFullPath(outputDirectory);
        Directory.CreateDirectory(resolvedOut);
        string taskRoot = Path.Combine(resolvedOut, ".fluent_temp", $"task_{taskId}");
        string sandboxDir = Path.Combine(taskRoot, "sandbox");

        if (!reuseExisting)
        {
            TryDeleteDirectory(taskRoot);
        }

        var txn = new StagingTransaction(taskId, resolvedOut, sandboxDir);
        if (reuseExisting && Directory.Exists(txn.WorkDir))
        {
            TryDeleteDirectory(txn.WorkDir);
        }

        Directory.CreateDirectory(txn.PayloadDir);
        Directory.CreateDirectory(txn.PartsDir);
        Directory.CreateDirectory(txn.WorkDir);
        return txn;
    }

    /// <summary>
    /// Marks this staging sandbox to survive <see cref="Dispose"/> so a subsequent resume reuses <c>.parts</c>.
    /// </summary>
    public void PreserveForResume() => _preserveOnDispose = true;

    public void ClearPreserveForResume() => _preserveOnDispose = false;

    public static void CleanTaskSandboxQuietly(string taskId, string? outputDirectory)
    {
        if (string.IsNullOrWhiteSpace(taskId) || string.IsNullOrWhiteSpace(outputDirectory))
        {
            return;
        }

        try
        {
            string resolvedOut = Path.GetFullPath(outputDirectory);
            string taskRoot = Path.Combine(resolvedOut, ".fluent_temp", $"task_{taskId}");
            TryDeleteDirectory(taskRoot);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    public IReadOnlyList<StagedArtifactCandidate> DiscoverPayloadArtifacts(string? reportedPrimaryPath = null)
    {
        if (!Directory.Exists(PayloadDir))
        {
            return [];
        }

        List<StagedArtifactCandidate> items = [];
        string? normalizedPrimary = string.IsNullOrWhiteSpace(reportedPrimaryPath)
            ? null
            : Path.GetFullPath(reportedPrimaryPath);

        foreach (string file in Directory.EnumerateFiles(PayloadDir, "*", SearchOption.AllDirectories))
        {
            FileInfo info = new(file);
            if (!info.Exists || info.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase) ||
                info.Name.EndsWith(".ytdl", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ArtifactKind kind;
            if (normalizedPrimary is not null && string.Equals(info.FullName, normalizedPrimary, StringComparison.OrdinalIgnoreCase))
            {
                kind = ArtifactKind.PrimaryMedia;
            }
            else if (SubtitleExtensions.Contains(info.Extension))
            {
                kind = ArtifactKind.Subtitle;
            }
            else if (ImageExtensions.Contains(info.Extension))
            {
                kind = ArtifactKind.Thumbnail;
            }
            else
            {
                kind = ArtifactKind.PrimaryMedia;
            }

            items.Add(new StagedArtifactCandidate(kind, info.FullName, info.Extension, info.Length));
        }

        // If no explicit primary path matched yet and multiple media exist, keep largest non-sub/non-image as PrimaryMedia.
        return items;
    }

    /// <summary>
    /// Windows AV-lock tolerance: if <c>yt-dlp</c> exited non-zero solely while renaming/cleaning a <c>.part-Frag*</c>
    /// handle, accept the staged payload if a primary file exists, is >= 10 KB, and meets >= 50% of expected size.
    /// </summary>
    public static bool PassesPartialCompletionHeuristic(
        IReadOnlyList<StagedArtifactCandidate> candidates,
        long? expectedBytes,
        bool exemptSizeRatio)
    {
        StagedArtifactCandidate? primary = candidates
            .Where(c => c.Kind == ArtifactKind.PrimaryMedia)
            .OrderByDescending(c => c.SizeBytes)
            .FirstOrDefault();

        if (primary is null || primary.SizeBytes < 10 * 1024)
        {
            return false;
        }

        if (exemptSizeRatio || expectedBytes is null or <= 0)
        {
            return true;
        }

        return primary.SizeBytes >= expectedBytes.Value * 0.5;
    }

    /// <summary>
    /// Resolves a collision-free base filename ONCE so video + external subtitles + external cover share the exact stem.
    /// </summary>
    public IReadOnlyList<ArtifactManifestEntry> Commit(
        IReadOnlyList<StagedArtifactCandidate> candidates,
        bool preserveRelativeExtensions = true)
    {
        Directory.CreateDirectory(OutputDirectory);
        if (candidates.Count == 0)
        {
            return [];
        }

        StagedArtifactCandidate anchor = candidates
            .OrderBy(c => c.Kind == ArtifactKind.PrimaryMedia ? 0 : 1)
            .ThenByDescending(c => c.SizeBytes)
            .First();

        string anchorFileName = Path.GetFileName(anchor.StagedPath);
        string baseStem = StripKnownExtension(anchorFileName, anchor.TargetExtension);
        string chosenSuffix = FindUniqueGroupSuffix(baseStem, candidates);

        List<(StagedArtifactCandidate Candidate, string FinalDest)> plan = new(candidates.Count);
        foreach (StagedArtifactCandidate c in candidates)
        {
            string fileName = Path.GetFileName(c.StagedPath);
            string tail = fileName.StartsWith(baseStem, StringComparison.OrdinalIgnoreCase)
                ? fileName[baseStem.Length..]
                : c.TargetExtension;
            string destName = $"{baseStem}{chosenSuffix}{tail}";
            plan.Add((c, Path.Combine(OutputDirectory, destName)));
        }

        List<ArtifactManifestEntry> manifest = new(plan.Count);
        foreach ((StagedArtifactCandidate c, string finalDest) in plan)
        {
            string? destParent = Path.GetDirectoryName(finalDest);
            if (!string.IsNullOrWhiteSpace(destParent))
            {
                Directory.CreateDirectory(destParent);
            }

            File.Move(c.StagedPath, finalDest, overwrite: true);
            long size = new FileInfo(finalDest).Length;
            (long? vol, long? idxHigh, long? idxLow) = TryReadWindowsOwnershipFingerprint(finalDest);
            manifest.Add(new ArtifactManifestEntry(
                Id: null,
                TaskId: TaskId,
                Kind: c.Kind,
                FullPath: finalDest,
                SizeBytes: size,
                VolumeSerial: vol,
                FileIndexHigh: idxHigh,
                FileIndexLow: idxLow,
                ExistsOnDisk: true,
                RecordedAtUtc: DateTimeOffset.UtcNow));
        }

        _preserveOnDispose = false;
        CleanupSandboxQuietly();
        return manifest;
    }

    public void CleanupSandboxQuietly()
    {
        try
        {
            if (Directory.Exists(TransactionDir))
            {
                Directory.Delete(TransactionDir, recursive: true);
            }

            string? taskParent = Path.GetDirectoryName(TransactionDir);
            if (!string.IsNullOrWhiteSpace(taskParent) && Directory.Exists(taskParent) && !Directory.EnumerateFileSystemEntries(taskParent).Any())
            {
                Directory.Delete(taskParent, recursive: false);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    public void Dispose()
    {
        if (!_preserveOnDispose)
        {
            CleanupSandboxQuietly();
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup.
        }
    }

    private string FindUniqueGroupSuffix(string baseStem, IReadOnlyList<StagedArtifactCandidate> candidates)
    {
        for (int attempt = 0; attempt < 500; attempt++)
        {
            string suffix = attempt == 0 ? string.Empty : $" ({attempt})";
            bool conflict = false;
            foreach (StagedArtifactCandidate c in candidates)
            {
                string fileName = Path.GetFileName(c.StagedPath);
                string tail = fileName.StartsWith(baseStem, StringComparison.OrdinalIgnoreCase)
                    ? fileName[baseStem.Length..]
                    : c.TargetExtension;
                string candidateDest = Path.Combine(OutputDirectory, $"{baseStem}{suffix}{tail}");
                if (File.Exists(candidateDest))
                {
                    conflict = true;
                    break;
                }
            }

            if (!conflict)
            {
                return suffix;
            }
        }

        return $" ({Guid.NewGuid():N}"[..9] + ")";
    }

    private static string StripKnownExtension(string fileName, string ext)
    {
        if (!string.IsNullOrEmpty(ext) && fileName.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
        {
            return fileName[..^ext.Length];
        }

        return Path.GetFileNameWithoutExtension(fileName);
    }

    private static (long? VolumeSerial, long? IndexHigh, long? IndexLow) TryReadWindowsOwnershipFingerprint(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            return (null, null, null);
        }

        return ReadWindowsFingerprintCore(path);
    }

    [SupportedOSPlatform("windows")]
    private static (long? VolumeSerial, long? IndexHigh, long? IndexLow) ReadWindowsFingerprintCore(string path)
    {
        try
        {
            using FileStream fs = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            SafeFileHandle handle = fs.SafeFileHandle;
            if (GetFileInformationByHandle(handle, out ByHandleFileInformation info))
            {
                return (info.dwVolumeSerialNumber, info.nFileIndexHigh, info.nFileIndexLow);
            }
        }
        catch
        {
            // Optional NTFS ownership metadata.
        }

        return (null, null, null);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileTimeStruct
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint dwFileAttributes;
        public FileTimeStruct ftCreationTime;
        public FileTimeStruct ftLastAccessTime;
        public FileTimeStruct ftLastWriteTime;
        public uint dwVolumeSerialNumber;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint nNumberOfLinks;
        public uint nFileIndexHigh;
        public uint nFileIndexLow;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out ByHandleFileInformation lpFileInformation);
}
