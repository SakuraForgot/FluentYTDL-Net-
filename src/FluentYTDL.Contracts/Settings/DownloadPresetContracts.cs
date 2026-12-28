using System.Text.Json.Serialization;
using FluentYTDL.Contracts.Planning;

namespace FluentYTDL.Contracts.Settings;

/// <summary>A named set of download settings. The one in use is a copy of <see cref="AppSettings.DefaultPreset"/>.</summary>
/// <param name="Name">Empty for the first one, until the user renames it.</param>
public sealed record DownloadPreset(string Id, string Name, GlobalDefaultsConfig Config);

[JsonConverter(typeof(JsonStringEnumConverter<DownloadPresetAction>))]
public enum DownloadPresetAction
{
    [JsonStringEnumMemberName("use")]
    Use,

    /// <summary>Copies the settings in use under a new name and uses the copy.</summary>
    [JsonStringEnumMemberName("add")]
    Add,

    [JsonStringEnumMemberName("rename")]
    Rename,

    [JsonStringEnumMemberName("remove")]
    Remove,
}

/// <param name="Id">Not used by <see cref="DownloadPresetAction.Add"/>.</param>
/// <param name="Name">For adding and renaming.</param>
public sealed record ChangeDownloadPresetRequest(DownloadPresetAction Action, string? Id = null, string? Name = null);

public sealed record SettingsBackupRequest(string Path);

/// <summary>The content of a settings backup file.</summary>
public sealed record SettingsBackupFile(string Format, int Version, AppSettings Settings);
