using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Toolchain;

/// <summary>Where each external tool lives on disk.</summary>
internal sealed class ToolPaths(AppPaths paths)
{
    public string GetYtDlpPath() => Path.Combine(paths.ToolsRoot, "yt-dlp", "yt-dlp.exe");
    public string GetFfmpegPath() => Path.Combine(paths.ToolsRoot, "ffmpeg", "ffmpeg.exe");
    public string GetFfprobePath() => Path.Combine(paths.ToolsRoot, "ffmpeg", "ffprobe.exe");
    public string GetDenoPath() => Path.Combine(paths.ToolsRoot, "deno", "deno.exe");
    public string GetAtomicParsleyPath() => Path.Combine(paths.ToolsRoot, "atomicparsley", "AtomicParsley.exe");
    public string GetPotRootDir() => Path.Combine(paths.ToolsRoot, "pot-provider");
    public string GetPotServerDir() => Path.Combine(GetPotRootDir(), "server");
    public string GetPotPluginDir() => Path.Combine(paths.ToolsRoot, "yt-dlp", "yt-dlp-plugins");
    public string GetPotPluginPath() => Path.Combine(GetPotPluginDir(), PotBundleManager.PluginArchiveFileName);

    public string GetDirectory(ExternalToolKind kind) => kind switch
    {
        ExternalToolKind.YtDlp => Path.Combine(paths.ToolsRoot, "yt-dlp"),
        ExternalToolKind.Ffmpeg or ExternalToolKind.Ffprobe => Path.Combine(paths.ToolsRoot, "ffmpeg"),
        ExternalToolKind.Deno => Path.Combine(paths.ToolsRoot, "deno"),
        ExternalToolKind.AtomicParsley => Path.Combine(paths.ToolsRoot, "atomicparsley"),
        ExternalToolKind.PotProvider => GetPotRootDir(),
        _ => paths.ToolsRoot,
    };

    public string GetExecutablePath(ExternalToolKind kind) => kind switch
    {
        ExternalToolKind.YtDlp => GetYtDlpPath(),
        ExternalToolKind.Ffmpeg => GetFfmpegPath(),
        ExternalToolKind.Ffprobe => GetFfprobePath(),
        ExternalToolKind.Deno => GetDenoPath(),
        ExternalToolKind.AtomicParsley => GetAtomicParsleyPath(),
        ExternalToolKind.PotProvider => Path.Combine(AppPaths.StripExtendedLengthPrefix(GetPotServerDir()), "src", "main.ts"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static string GetExecutableName(ExternalToolKind kind) => kind switch
    {
        ExternalToolKind.YtDlp => "yt-dlp.exe",
        ExternalToolKind.Ffmpeg => "ffmpeg.exe",
        ExternalToolKind.Ffprobe => "ffprobe.exe",
        ExternalToolKind.Deno => "deno.exe",
        ExternalToolKind.AtomicParsley => "AtomicParsley.exe",
        ExternalToolKind.PotProvider => "main.ts",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}
