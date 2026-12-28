using FluentYTDL.Contracts.Planning;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.Settings;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>Named presets, and carrying settings to another computer.</summary>
public sealed class DownloadPresetTests
{
    private static SettingsService Service(TestSandbox sb) => new(sb.Paths);

    private static AppSettings Change(SettingsService service, DownloadPresetAction action, string? id = null, string? name = null) =>
        service.Update(s => DownloadPresets.Change(s, new ChangeDownloadPresetRequest(action, id, name)));

    [Fact]
    public void FirstStart_HasOnePreset_WhichIsInUse()
    {
        using var sb = new TestSandbox();
        AppSettings s = Service(sb).GetSnapshot();
        Assert.Equal(s.ActivePresetId, Assert.Single(s.Presets!).Id);
    }

    [Fact]
    public void EachPresetKeepsItsOwnSettings()
    {
        using var sb = new TestSandbox();
        SettingsService service = Service(sb);
        string first = service.GetSnapshot().ActivePresetId!;

        AppSettings s = Change(service, DownloadPresetAction.Add, name: " Music ");
        string music = s.ActivePresetId!;
        Assert.NotEqual(first, music);
        Assert.Equal("Music", s.Presets![1].Name);

        service.Update(x => x with { DefaultPreset = x.DefaultPreset with { DeliveryMode = DeliveryMode.AudioOnly } });
        Assert.Equal(DeliveryMode.VideoWithAudio, Change(service, DownloadPresetAction.Use, first).DefaultPreset.DeliveryMode);

        // Also after a restart.
        Assert.Equal(DeliveryMode.AudioOnly, Change(Service(sb), DownloadPresetAction.Use, music).DefaultPreset.DeliveryMode);
    }

    [Fact]
    public void RulesForLists_AreSharedByAllPresets()
    {
        using var sb = new TestSandbox();
        SettingsService service = Service(sb);
        string first = service.GetSnapshot().ActivePresetId!;
        Change(service, DownloadPresetAction.Add, name: "B");
        service.Update(x => x with
        {
            DefaultPreset = x.DefaultPreset with { BlindPlaylistExpand = x.DefaultPreset.BlindPlaylistExpand with { AutoThreshold = 7 } },
        });
        Assert.Equal(7, Change(service, DownloadPresetAction.Use, first).DefaultPreset.BlindPlaylistExpand.AutoThreshold);
    }

    [Fact]
    public void RemovingThePresetInUse_SwitchesToAnother_AndTheLastOneStays()
    {
        using var sb = new TestSandbox();
        SettingsService service = Service(sb);
        string first = service.GetSnapshot().ActivePresetId!;
        string second = Change(service, DownloadPresetAction.Add, name: "B").ActivePresetId!;

        Assert.Equal(first, Change(service, DownloadPresetAction.Remove, second).ActivePresetId);
        Assert.Single(Change(service, DownloadPresetAction.Remove, first).Presets!);
    }

    [Fact]
    public void Rename_ChangesOnlyTheName()
    {
        using var sb = new TestSandbox();
        SettingsService service = Service(sb);
        AppSettings before = service.GetSnapshot();
        AppSettings after = Change(service, DownloadPresetAction.Rename, before.ActivePresetId, "Films");
        Assert.Equal("Films", Assert.Single(after.Presets!).Name);
        Assert.Equal(before.DefaultPreset, after.DefaultPreset);
    }

    [Fact]
    public void Backup_LeavesOutPasswords()
    {
        using var sb = new TestSandbox();
        AppSettings s = Service(sb).GetSnapshot() with
        {
            ProxyAddress = "http://someone:hunter2@proxy.test:8080",
            CustomDownloadArgs = "--video-password hunter2",
            CustomDiscoveryArgs = "--geo-bypass",
        };
        string json = SettingsBackup.Write(s);
        Assert.DoesNotContain("hunter2", json, StringComparison.Ordinal);
        Assert.DoesNotContain("someone", json, StringComparison.Ordinal);
        Assert.Contains("proxy.test:8080", json, StringComparison.Ordinal);
        Assert.Contains("--geo-bypass", json, StringComparison.Ordinal);
    }

    [Fact]
    public void Restore_BringsPreferencesBack_ButKeepsWhatBelongsToThisComputer()
    {
        using var sb = new TestSandbox();
        AppSettings here = Service(sb).GetSnapshot() with { DesktopShortcutEnabled = true };
        AppSettings there = here with
        {
            DesktopShortcutEnabled = false,
            AllowUnsafeCustomArgs = true,
            NumberListItems = true,
            DefaultPreset = here.DefaultPreset with { OutputDirectory = "?:\\Missing", FilenameTemplate = "%(title)s.%(ext)s" },
        };

        AppSettings restored = SettingsBackup.Read(SettingsBackup.Write(there), here)!;

        Assert.True(restored.NumberListItems);
        Assert.Equal("%(title)s.%(ext)s", restored.DefaultPreset.FilenameTemplate);
        Assert.Equal(here.DefaultPreset.OutputDirectory, restored.DefaultPreset.OutputDirectory);
        Assert.True(restored.DesktopShortcutEnabled);
        Assert.False(restored.AllowUnsafeCustomArgs);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""{"format":"fluentytdl-settings","version":1,"settings":{}}""")]
    [InlineData("""{"format":"something-else","version":1,"settings":{"language":"auto"}}""")]
    [InlineData("""{"format":"fluentytdl-settings","version":99,"settings":{"language":"auto"}}""")]
    public void Restore_RefusesOtherFiles(string text)
    {
        using var sb = new TestSandbox();
        Assert.Null(SettingsBackup.Read(text, Service(sb).GetSnapshot()));
    }
}
