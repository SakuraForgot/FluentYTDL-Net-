using System.Text;
using System.Text.Json;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.Settings;

/// <summary>
/// Authoritative C# owner of <c>&lt;AppRoot&gt;\data\config\settings.json</c>.
/// Enforces bounds clamping, atomic write-replace, and legacy dead-key filtering.
/// </summary>
public sealed class SettingsService
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly HashSet<string> LegacyDeadKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "subtitle_quality_check",
        "subtitle_remove_ads",
        "subtitle_fallback_to_english",
        "subtitle_max_languages",
        "subtitle_type_preference",
        "subtitle_enable_auto_captions",
        "auth_mode",
        "oauth2_status",
        "cookie_auto_sync_enabled",
        "cookie_managed_path",
        "audio_multistream_default_count",
        "remove_task_ask_delete_source",
    };

    private readonly AppPaths _paths;
    private readonly Lock _gate = new();
    private AppSettings _current;

    public SettingsService(AppPaths paths)
    {
        _paths = paths;
        _paths.EnsureCreated();
        _current = LoadOrCreateInternal();
    }

    public event Action<AppSettings>? SettingsChanged;

    public AppSettings GetSnapshot()
    {
        lock (_gate)
        {
            return _current;
        }
    }

    public AppSettings Update(Func<AppSettings, AppSettings> updater)
    {
        AppSettings updated;
        lock (_gate)
        {
            updated = Normalize(updater(_current));
            SaveInternal(updated);
            _current = updated;
        }

        SettingsChanged?.Invoke(updated);
        return updated;
    }

    public AppSettings Save(AppSettings candidate)
    {
        AppSettings normalized;
        lock (_gate)
        {
            normalized = Normalize(candidate);
            SaveInternal(normalized);
            _current = normalized;
        }

        SettingsChanged?.Invoke(normalized);
        return normalized;
    }

    /// <summary>
    /// Best-effort importer for legacy FluentYTDL Python <c>config.json</c> (ignores all 12 dead keys,
    /// <c>*_migrated</c> flags, and legacy <c>quality_guard_*</c> keys).
    /// </summary>
    public (AppSettings Imported, IReadOnlyList<string> IgnoredLegacyKeys) ImportLegacyConfigJson(string legacyJsonText)
    {
        using JsonDocument doc = JsonDocument.Parse(legacyJsonText);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Legacy config root must be a JSON object.");
        }

        List<string> ignored = [];
        AppSettings s = GetSnapshot();

        foreach (JsonProperty prop in doc.RootElement.EnumerateObject())
        {
            if (LegacyDeadKeys.Contains(prop.Name) ||
                prop.Name.EndsWith("_migrated", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("remove_task_ask_", StringComparison.OrdinalIgnoreCase) ||
                prop.Name.StartsWith("quality_guard_", StringComparison.OrdinalIgnoreCase))
            {
                ignored.Add(prop.Name);
                continue;
            }

            s = ApplyLegacyProperty(s, prop.Name, prop.Value);
        }

        AppSettings saved = Save(s);
        return (saved, ignored);
    }

    private AppSettings ApplyLegacyProperty(AppSettings s, string key, JsonElement value)
    {
        switch (key)
        {
            case "download_dir" when value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()):
                return s with { DefaultPreset = s.DefaultPreset with { OutputDirectory = value.GetString()! } };
            case "output_template" when value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()):
                return s with { DefaultPreset = s.DefaultPreset with { FilenameTemplate = value.GetString()! } };
            case "app_language" when value.ValueKind == JsonValueKind.String:
                return s with
                {
                    Language = value.GetString() switch
                    {
                        "zh_CN" or "zh-CN" => AppLanguageMode.ZhCn,
                        "en_US" or "en-US" => AppLanguageMode.EnUs,
                        _ => AppLanguageMode.Auto
                    }
                };
            case "proxy_mode" when value.ValueKind == JsonValueKind.String:
                return s with
                {
                    ProxyMode = value.GetString() switch
                    {
                        "off" or "none" => ProxyModeKind.Off,
                        "http" => ProxyModeKind.Http,
                        "socks5" or "socks5h" => ProxyModeKind.Socks5,
                        _ => ProxyModeKind.System
                    }
                };
            case "proxy_url" when value.ValueKind == JsonValueKind.String:
                return s with { ProxyAddress = value.GetString() ?? string.Empty };
            case "pot_enabled" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return s with { PotEnabled = value.GetBoolean() };
            case "clipboard_auto_detect" when value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                return s with { ClipboardMonitorEnabled = value.GetBoolean() };
            case "failed_task_retention_days" when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int days):
                return s with { FailedTaskRetentionDays = days };
            case "quick_playlist_strategy" when value.ValueKind == JsonValueKind.String:
            {
                BlindPlaylistExpandPolicy policy = value.GetString() switch
                {
                    "list" or "always_inspect_list" => BlindPlaylistExpandPolicy.AlwaysInspectList,
                    "all" or "always_enqueue_all" => BlindPlaylistExpandPolicy.AlwaysEnqueueAll,
                    _ => BlindPlaylistExpandPolicy.AutoWithinThreshold
                };
                return s with
                {
                    DefaultPreset = s.DefaultPreset with
                    {
                        BlindPlaylistExpand = s.DefaultPreset.BlindPlaylistExpand with { Policy = policy }
                    }
                };
            }
            case "quick_playlist_expand_threshold" when value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int th):
                return s with
                {
                    DefaultPreset = s.DefaultPreset with
                    {
                        BlindPlaylistExpand = s.DefaultPreset.BlindPlaylistExpand with { AutoThreshold = th }
                    }
                };
            default:
                return s;
        }
    }

    private AppSettings Normalize(AppSettings s)
    {
        string outDir = string.IsNullOrWhiteSpace(s.DefaultPreset.OutputDirectory)
            ? _paths.ResolveDefaultDownloadDirectory()
            : s.DefaultPreset.OutputDirectory.Trim();

        string template = string.IsNullOrWhiteSpace(s.DefaultPreset.FilenameTemplate)
            ? "%(title)s [%(id)s].%(ext)s"
            : s.DefaultPreset.FilenameTemplate.Trim();

        int threshold = Math.Clamp(s.DefaultPreset.BlindPlaylistExpand.AutoThreshold, 1, 500);
        int hardCap = Math.Clamp(s.DefaultPreset.BlindPlaylistExpand.HardMaxItems, 1, 500);

        GlobalDefaultsConfig preset = s.DefaultPreset with
        {
            OutputDirectory = outDir,
            FilenameTemplate = template,
            RateLimitKiBps = s.PerTaskRateLimitKiBps is > 0 ? s.PerTaskRateLimitKiBps : null,
            BlindPlaylistExpand = s.DefaultPreset.BlindPlaylistExpand with
            {
                AutoThreshold = Math.Min(threshold, hardCap),
                HardMaxItems = hardCap
            }
        };

        return DownloadPresets.Sync(s with
        {
            SchemaVersion = 1,
            FailedTaskRetentionDays = Math.Clamp(s.FailedTaskRetentionDays, 1, 365),
            ProxyAddress = (s.ProxyAddress ?? string.Empty).Trim(),
            MaxConcurrentExtractions = Math.Clamp(s.MaxConcurrentExtractions, 1, 8),
            MaxConcurrentDownloads = Math.Clamp(s.MaxConcurrentDownloads, 1, 6),
            ConcurrentFragments = Math.Clamp(s.ConcurrentFragments, 1, 16),
            RetryBudget = Math.Clamp(s.RetryBudget, 0, 30),
            PerTaskRateLimitKiBps = s.PerTaskRateLimitKiBps is > 0 ? Math.Clamp(s.PerTaskRateLimitKiBps.Value, 16, 1_000_000) : null,
            CustomDiscoveryArgs = (s.CustomDiscoveryArgs ?? string.Empty).Trim(),
            CustomDownloadArgs = (s.CustomDownloadArgs ?? string.Empty).Trim(),
            DefaultPreset = preset,
        });
    }

    private AppSettings LoadOrCreateInternal()
    {
        string path = _paths.SettingsFilePath;
        if (File.Exists(path))
        {
            try
            {
                string json = File.ReadAllText(path, Utf8NoBom);
                AppSettings? loaded = JsonSerializer.Deserialize(json, AppJsonContext.Default.AppSettings);
                if (loaded is not null)
                {
                    return Normalize(CarryOverYtDlpChannel(loaded, json));
                }
            }
            catch
            {
                // Corrupt settings file: back up once and recreate clean defaults.
                try
                {
                    File.Copy(path, path + $".corrupt.{DateTimeOffset.UtcNow:yyyyMMddHHmmss}.bak", overwrite: true);
                }
                catch
                {
                    // Ignore backup failures.
                }
            }
        }

        AppSettings defaults = Normalize(AppSettings.CreateDefault(_paths.ResolveDefaultDownloadDirectory()));
        SaveInternal(defaults);
        return defaults;
    }

    /// <summary>
    /// Earlier versions had one yt-dlp channel for everything. A deliberate choice goes to both routes; the old
    /// default (SABR) and the official stable build both become automatic.
    /// </summary>
    private static AppSettings CarryOverYtDlpChannel(AppSettings loaded, string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("ytDlpChannel", out JsonElement old)
            && old.ValueKind == JsonValueKind.String
            && Enum.TryParse(old.GetString(), ignoreCase: true, out YtDlpChannelKind channel)
            && channel is YtDlpChannelKind.Nightly or YtDlpChannelKind.Master
                ? loaded with { GuestCore = channel, AccountCore = channel }
                : loaded;
    }

    private void SaveInternal(AppSettings settings)
    {
        Directory.CreateDirectory(_paths.ConfigDir);
        string json = JsonSerializer.Serialize(settings, AppJsonContext.Default.AppSettings);
        string tmp = _paths.SettingsFilePath + ".tmp";
        File.WriteAllText(tmp, json, Utf8NoBom);
        File.Move(tmp, _paths.SettingsFilePath, overwrite: true);
    }
}
