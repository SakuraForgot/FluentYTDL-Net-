using System.Text.Json;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Observability;

namespace FluentYTDL.Core.Settings;

/// <summary>
/// Turns the settings into the text of a backup file and back. Accounts are not part of the settings; passwords the
/// user typed into them are left out.
/// </summary>
public static class SettingsBackup
{
    private const string Format = "fluentytdl-settings";
    private const int Version = 1;

    public static string Write(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        AppSettings safe = settings with
        {
            ProxyAddress = WithoutLogin(settings.ProxyAddress),
            CustomDiscoveryArgs = WithoutSecrets(settings.CustomDiscoveryArgs),
            CustomDownloadArgs = WithoutSecrets(settings.CustomDownloadArgs),
        };
        return JsonSerializer.Serialize(new SettingsBackupFile(Format, Version, safe), AppJsonContext.Default.SettingsBackupFile);
    }

    /// <param name="current">The settings of this computer. What only makes sense here is kept from them.</param>
    /// <returns>Null when the text is not a backup this version can read.</returns>
    public static AppSettings? Read(string text, AppSettings current)
    {
        ArgumentNullException.ThrowIfNull(current);
        AppSettings? saved;
        try
        {
            SettingsBackupFile? file = JsonSerializer.Deserialize(text, AppJsonContext.Default.SettingsBackupFile);
            saved = file is { Format: Format, Version: Version } ? file.Settings : null;
        }
        catch (JsonException)
        {
            return null;
        }

        if (saved is null || !IsComplete(saved.DefaultPreset) || saved.Presets?.Any(p => p is null || !IsComplete(p.Config)) == true)
        {
            return null;
        }

        string here = current.DefaultPreset.OutputDirectory;
        return saved with
        {
            DefaultPreset = WithUsableFolder(saved.DefaultPreset, here),
            Presets = saved.Presets?.Select(p => p with { Config = WithUsableFolder(p.Config, here) }).ToArray(),
            ProxyAddress = WithoutLogin(current.ProxyAddress) == saved.ProxyAddress ? current.ProxyAddress : saved.ProxyAddress,
            DesktopShortcutEnabled = current.DesktopShortcutEnabled,
            StartMenuShortcutEnabled = current.StartMenuShortcutEnabled,
            AddToolsToUserPath = current.AddToolsToUserPath,
            WelcomeGuideShownForVersion = current.WelcomeGuideShownForVersion,
            SkippedAppVersion = current.SkippedAppVersion,
            // A file from someone else must not be able to allow arguments that run programs.
            AllowUnsafeCustomArgs = current.AllowUnsafeCustomArgs
                && saved.CustomDiscoveryArgs == current.CustomDiscoveryArgs
                && saved.CustomDownloadArgs == current.CustomDownloadArgs,
        };
    }

    private static bool IsComplete(GlobalDefaultsConfig? config) =>
        config is { Video: not null, Audio: not null, Subtitles: not null, SubtitleDefaults: not null, Cover: not null, BlindPlaylistExpand: not null };

    /// <summary>The drive may not exist on this computer; the folder itself is created when needed.</summary>
    private static GlobalDefaultsConfig WithUsableFolder(GlobalDefaultsConfig config, string fallback)
    {
        string folder = config.OutputDirectory ?? string.Empty;
        return Path.IsPathFullyQualified(folder) && Directory.Exists(Path.GetPathRoot(folder)) ? config : config with { OutputDirectory = fallback };
    }

    private static string WithoutLogin(string? proxy)
    {
        string address = proxy ?? string.Empty;
        int login = address.LastIndexOf('@');
        if (login < 0)
        {
            return address;
        }

        int scheme = address.IndexOf("://", StringComparison.Ordinal);
        return (scheme < 0 ? string.Empty : address[..(scheme + 3)]) + address[(login + 1)..];
    }

    private static string WithoutSecrets(string? arguments)
    {
        IReadOnlyList<string> tokens = CustomArgsSanitizer.SplitCommandLine(arguments);
        return SensitiveDataRedactor.RedactArguments(tokens).SequenceEqual(tokens) ? arguments ?? string.Empty : string.Empty;
    }
}
