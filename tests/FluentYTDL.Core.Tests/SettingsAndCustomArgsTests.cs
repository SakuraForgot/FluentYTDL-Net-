using System.Text.Json;
using System.Text.Json.Nodes;
using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Serialization;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Tests;

public sealed class SettingsAndCustomArgsTests
{
    [Fact]
    public void SplitCommandLine_HandlesQuotedArgumentsWithSpaces()
    {
        IReadOnlyList<string> tokens = CustomArgsSanitizer.SplitCommandLine(
            "--referer \"https://example.com/a b\" --add-header='User-Agent: Custom Agent' --concurrent-fragments 4");

        Assert.Equal(
            ["--referer", "https://example.com/a b", "--add-header=User-Agent: Custom Agent", "--concurrent-fragments", "4"],
            tokens);
    }

    [Fact]
    public void CustomArgsSanitizer_BlocksIsolationAndUnsafeFlagsByDefault()
    {
        (IReadOnlyList<string> accepted, IReadOnlyList<string> warnings) = CustomArgsSanitizer.ValidateTokens(
            "--cache-dir C:\\evil --plugin-dirs=D:\\plug --cookies-from-browser chrome --exec \"calc.exe\" --proxy http://127.0.0.1:8080 --limit-rate 2M",
            allowUnsafeCustomArgs: false);

        Assert.Equal(["--proxy", "http://127.0.0.1:8080", "--limit-rate", "2M"], accepted);
        Assert.Contains(warnings, w => w == "blocked_isolation_flag:--cache-dir");
        Assert.Contains(warnings, w => w == "blocked_isolation_flag:--plugin-dirs");
        Assert.Contains(warnings, w => w == "blocked_isolation_flag:--cookies-from-browser");
        Assert.Contains(warnings, w => w == "blocked_unsafe_flag:--exec");
        Assert.Contains(warnings, w => w == "managed_flag_warning:--proxy");
    }

    [Fact]
    public void SettingsService_PersistsAtomically_AndDropsLegacyDeadKeysOnImport()
    {
        using var sb = new TestSandbox();
        var svc = new SettingsService(sb.Paths);

        AppSettings initial = svc.GetSnapshot();
        Assert.Equal(AppThemeMode.System, initial.Theme);
        Assert.False(initial.DeveloperMode);
        Assert.Null(initial.GuestCore);
        Assert.Null(initial.AccountCore);
        Assert.IsType<SubtitleSelectionDisabled>(initial.DefaultPreset.Subtitles);
        Assert.True(File.Exists(sb.Paths.SettingsFilePath));

        const string legacyJson = """
            {
              "download_dir": "D:\\Videos\\YT",
              "pot_enabled": false,
              "quick_playlist_strategy": "always_inspect_list",
              "quick_playlist_expand_threshold": 80,
              "subtitle_quality_check": true,
              "auth_mode": "browser_edge",
              "parse_cache_ttl_migrated": true,
              "quality_guard_mode": "freeze"
            }
            """;

        (AppSettings imported, IReadOnlyList<string> ignored) = svc.ImportLegacyConfigJson(legacyJson);
        Assert.Equal("D:\\Videos\\YT", imported.DefaultPreset.OutputDirectory);
        Assert.False(imported.PotEnabled);
        Assert.Equal(BlindPlaylistExpandPolicy.AlwaysInspectList, imported.DefaultPreset.BlindPlaylistExpand.Policy);
        Assert.Equal(80, imported.DefaultPreset.BlindPlaylistExpand.AutoThreshold);
        Assert.Contains("subtitle_quality_check", ignored);
        Assert.Contains("auth_mode", ignored);
        Assert.Contains("parse_cache_ttl_migrated", ignored);
        Assert.Contains("quality_guard_mode", ignored);

        var reloaded = new SettingsService(sb.Paths);
        Assert.Equal("D:\\Videos\\YT", reloaded.GetSnapshot().DefaultPreset.OutputDirectory);
    }

    [Fact]
    public void SettingsService_LoadsPersistedJsonWrittenBeforeDeveloperModeAndSystemTheme()
    {
        using var sb = new TestSandbox();

        // Persisted settings from an older build: explicit dark theme, no "developerMode" key,
        // audio auto override without "quality".
        AppSettings older = AppSettings.CreateDefault(@"D:\Videos") with { Theme = AppThemeMode.Dark, Language = AppLanguageMode.EnUs };
        JsonObject root = JsonNode.Parse(JsonSerializer.Serialize(older, AppJsonContext.Default.AppSettings))!.AsObject();
        Assert.True(root.Remove("developerMode"));
        Assert.True(root["defaultPreset"]!["audio"]!.AsObject().Remove("quality"));
        Directory.CreateDirectory(sb.Paths.ConfigDir);
        File.WriteAllText(sb.Paths.SettingsFilePath, root.ToJsonString());

        var svc = new SettingsService(sb.Paths);
        AppSettings loaded = svc.GetSnapshot();

        Assert.Equal(AppThemeMode.Dark, loaded.Theme);
        Assert.Equal(AppLanguageMode.EnUs, loaded.Language);
        Assert.False(loaded.DeveloperMode);
        AudioSelectionAuto audio = Assert.IsType<AudioSelectionAuto>(loaded.DefaultPreset.Audio);
        Assert.Equal(AudioQualityPreference.Best, audio.Quality);
        Assert.Empty(Directory.GetFiles(sb.Paths.ConfigDir, "*.corrupt.*"));

        // New fields round-trip.
        AppSettings saved = svc.Update(s => s with { Theme = AppThemeMode.System, DeveloperMode = true });
        Assert.True(saved.DeveloperMode);
        Assert.Contains("\"theme\":\"system\"", File.ReadAllText(sb.Paths.SettingsFilePath));
        AppSettings reloaded = new SettingsService(sb.Paths).GetSnapshot();
        Assert.Equal(AppThemeMode.System, reloaded.Theme);
        Assert.True(reloaded.DeveloperMode);
        Assert.Equal(UiMaterialKind.Fluent, reloaded.UiMaterial);
        Assert.Equal(NavLayoutKind.BottomDock, reloaded.NavLayout);
        Assert.Equal(GlassTempoKind.Default, reloaded.GlassTempo);
        Assert.Equal(AmbientModeKind.Aurora, reloaded.AmbientMode);

        // Dual-skin settings round-trip cleanly.
        svc.Update(s => s with
        {
            UiMaterial = UiMaterialKind.LiquidGlass,
            NavLayout = NavLayoutKind.LeftRail,
            GlassTempo = GlassTempoKind.Quick,
            AmbientMode = AmbientModeKind.CoverAdaptive,
        });
        AppSettings skinReloaded = new SettingsService(sb.Paths).GetSnapshot();
        Assert.Equal(UiMaterialKind.LiquidGlass, skinReloaded.UiMaterial);
        Assert.Equal(NavLayoutKind.LeftRail, skinReloaded.NavLayout);
        Assert.Equal(GlassTempoKind.Quick, skinReloaded.GlassTempo);
        Assert.Equal(AmbientModeKind.CoverAdaptive, skinReloaded.AmbientMode);
    }
}
