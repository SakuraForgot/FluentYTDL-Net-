using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Settings;

namespace FluentYTDL.Core.Settings;

/// <summary>
/// The named presets inside the settings. One is always in use, and changing the download settings changes that one.
/// </summary>
public static class DownloadPresets
{
    private const int MaxNameLength = 40;

    /// <summary>Makes sure there is a preset in use and stores the current download settings in it.</summary>
    public static AppSettings Sync(AppSettings settings)
    {
        List<DownloadPreset> presets = [.. (settings.Presets ?? []).Where(p => p?.Config is not null && !string.IsNullOrEmpty(p.Id))];
        int active = presets.FindIndex(p => p.Id == settings.ActivePresetId);
        if (active < 0)
        {
            presets.Insert(0, new DownloadPreset(NewId(), string.Empty, settings.DefaultPreset));
            active = 0;
        }

        presets[active] = presets[active] with { Config = settings.DefaultPreset };
        return settings with { Presets = presets, ActivePresetId = presets[active].Id };
    }

    public static AppSettings Change(AppSettings settings, ChangeDownloadPresetRequest request)
    {
        settings = Sync(settings);
        List<DownloadPreset> presets = [.. settings.Presets!];
        if (request.Action == DownloadPresetAction.Add)
        {
            DownloadPreset added = new(NewId(), CleanName(request.Name), settings.DefaultPreset);
            return settings with { Presets = [.. presets, added], ActivePresetId = added.Id };
        }

        int index = presets.FindIndex(p => p.Id == request.Id);
        if (index < 0)
        {
            return settings;
        }

        switch (request.Action)
        {
            case DownloadPresetAction.Use:
                return Use(settings, presets[index]);
            case DownloadPresetAction.Rename:
                presets[index] = presets[index] with { Name = CleanName(request.Name) };
                return settings with { Presets = presets };
            case DownloadPresetAction.Remove when presets.Count > 1:
                bool wasActive = presets[index].Id == settings.ActivePresetId;
                presets.RemoveAt(index);
                settings = settings with { Presets = presets };
                return wasActive ? Use(settings, presets[0]) : settings;
            default:
                return settings;
        }
    }

    /// <summary>What to do with whole lists is one setting for the program, not part of a preset.</summary>
    private static AppSettings Use(AppSettings settings, DownloadPreset preset)
    {
        BlindPlaylistExpandSettings lists = settings.DefaultPreset.BlindPlaylistExpand;
        return settings with { ActivePresetId = preset.Id, DefaultPreset = preset.Config with { BlindPlaylistExpand = lists } };
    }

    private static string CleanName(string? name)
    {
        string clean = (name ?? string.Empty).Trim();
        return clean.Length > MaxNameLength ? clean[..MaxNameLength].TrimEnd() : clean;
    }

    private static string NewId() => Guid.NewGuid().ToString("N")[..12];
}
