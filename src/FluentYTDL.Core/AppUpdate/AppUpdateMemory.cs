using System.Text.Json;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Runtime;

namespace FluentYTDL.Core.AppUpdate;

/// <summary>What has to survive a restart about updates of the program.</summary>
/// <param name="AnnouncedVersion">The user was told about this one, so it is not announced again.</param>
/// <param name="InstallingVersion">The version of the last restart to update, whether it worked or not.</param>
internal sealed record AppUpdateMemory(
    DateTimeOffset? CheckedAtUtc = null,
    AppUpdateChannelKind Channel = AppUpdateChannelKind.Stable,
    AppRelease? Release = null,
    string? AnnouncedVersion = null,
    string? InstallingVersion = null,
    DateTimeOffset? InstallingSinceUtc = null,
    AppUpdateFailure? LastFailure = null)
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };

    public static AppUpdateMemory Load(AppPaths paths)
    {
        try
        {
            return JsonSerializer.Deserialize<AppUpdateMemory>(File.ReadAllText(FilePath(paths)), Json) ?? new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    public void Save(AppPaths paths) => RememberedFile.TryReplace(FilePath(paths), JsonSerializer.Serialize(this, Json));

    private static string FilePath(AppPaths paths) => Path.Combine(paths.ConfigDir, "app_update.json");
}
