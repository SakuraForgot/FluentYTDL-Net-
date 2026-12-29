using System.Net;
using FluentYTDL.Contracts.AppUpdate;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Core.AppUpdate;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

/// <summary>Updates of the program from the check to the start of the updater, against releases on this computer.</summary>
public sealed class AppUpdateCenterTests
{
    [Fact]
    public async Task Check_FindsTheNewestOfTheChosenChannel()
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.2");
        rig.Publish("4.0.10");
        rig.Publish("3.9.9");
        rig.Publish("4.1.0-beta.2", prerelease: true);
        rig.Publish("4.2.0-rc.1"); // Forgot to tick "pre-release": the version says it too.
        rig.Publish("5.0.0", draft: true);

        AppUpdateState stable = await rig.CheckAsync();
        Assert.Equal("4.0.10", stable.Release!.Version);
        Assert.Equal("What is new in 4.0.10", stable.Release.Notes);
        Assert.NotNull(stable.Release.Package);

        rig.Settings.Update(s => s with { AppUpdateChannel = AppUpdateChannelKind.Pre });
        await AppUpdateRig.UntilAsync(() => rig.Center.State.Release?.Version == "4.2.0-rc.1");
    }

    [Fact]
    public async Task Check_AsksOnlyOnceADay_AlsoAfterARestart()
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.1");

        await rig.CheckAsync(force: false);
        await rig.RestartProgramAsync();
        AppUpdateState remembered = await rig.CheckAsync(force: false);

        Assert.Equal("4.0.1", remembered.Release!.Version);
        Assert.Single(rig.Requests, "/releases");
    }

    [Fact]
    public async Task Check_NothingNewer_IsNotAnError()
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.0");

        AppUpdateState state = await rig.CheckAsync();

        Assert.Null(state.Release);
        Assert.Null(state.ErrorCode);
        Assert.NotNull(state.CheckedAtUtc);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, ContractCodeCatalog.IpcErrors.AppUpdateRateLimited)]
    [InlineData(HttpStatusCode.BadGateway, ContractCodeCatalog.IpcErrors.ToolCheckFailed)]
    public async Task Check_AFailureIsReported_AndTriedAgainSoon(HttpStatusCode answer, string code)
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.1");
        rig.ListAnswer = answer;

        AppUpdateState failed = await rig.CheckAsync(force: false);
        Assert.Equal(code, failed.ErrorCode);
        Assert.False(failed.Checking);

        rig.ListAnswer = HttpStatusCode.OK;
        Assert.Equal("4.0.1", (await rig.CheckAsync(force: false)).Release!.Version);
    }

    [Fact]
    public async Task NewVersion_IsAnnouncedOnce_AndASkippedOneNever()
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.1");
        await rig.CheckAsync();
        await rig.CheckAsync();
        Assert.Equal((ContractCodeCatalog.Notifications.AppUpdateAvailable, "4.0.1"), (rig.Messages.Single().Code, rig.Messages.Single().Parameters["version"]));

        rig.Publish("4.0.2");
        rig.Settings.Update(s => s with { SkippedAppVersion = "4.0.2" });
        Assert.True((await rig.CheckAsync()).Skipped);
        Assert.Single(rig.Messages);

        rig.Publish("4.0.3");
        Assert.False((await rig.CheckAsync()).Skipped);
        Assert.Equal("4.0.3", rig.Messages[^1].Parameters["version"]);
    }

    [Fact]
    public async Task Prepare_DownloadsAndUnpacks_AndTheUpdaterGetsThatFolder()
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.1");
        await rig.CheckAsync();

        Assert.Equal(AppUpdatePhase.Ready, (await rig.PrepareAsync()).Phase);
        Assert.Equal(AppUpdatePhase.Restarting, rig.Center.Restart().Phase);

        Assert.Equal("4.0.1", File.ReadAllText(Path.Combine(rig.UpdatersStarted.Single(), "FluentYTDL.exe")));
    }

    [Fact]
    public async Task Restart_IsRefusedWhileSomethingRuns()
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.1");
        await rig.CheckAsync();
        await rig.PrepareAsync();

        rig.Busy = true;
        Assert.Equal(ContractCodeCatalog.IpcErrors.AppUpdateBusy, Assert.Throws<ToolchainException>(rig.Center.Restart).Code);
        Assert.Empty(rig.UpdatersStarted);
        Assert.Equal(AppUpdatePhase.Ready, rig.Center.State.Phase);

        rig.Busy = false;
        rig.Center.Restart();
        Assert.Single(rig.UpdatersStarted);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(false, "4.0.5")]
    public async Task Prepare_RefusesAPackageThatIsNotWhatWasPublished(bool damaged, string? packedVersion)
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.1", damaged: damaged, packedVersion: packedVersion);
        await rig.CheckAsync();

        AppUpdateState state = await rig.PrepareAsync();

        Assert.Equal((AppUpdatePhase.Failed, ContractCodeCatalog.IpcErrors.AppUpdatePackageDamaged), (state.Phase, state.ErrorCode));
        Assert.False(Directory.Exists(Path.Combine(rig.Folder, "stage")));
        rig.Center.Restart();
        Assert.Empty(rig.UpdatersStarted);
    }

    [Fact]
    public async Task Cancel_StopsTheDownload()
    {
        await using var rig = new AppUpdateRig { HoldDownloads = new TaskCompletionSource() };
        rig.Publish("4.0.1");
        await rig.CheckAsync();
        rig.Center.Prepare();
        await AppUpdateRig.UntilAsync(() => rig.PackageDownloads > 0);

        AppUpdateState state = await rig.Center.CancelAsync();

        Assert.Equal(AppUpdatePhase.Idle, state.Phase);
        Assert.Null(state.ErrorCode);
        Assert.Equal("4.0.1", state.Release!.Version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    public async Task AVersionThisProgramCannotInstall_IsOnlyShown(int? format)
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.1", format: format);

        AppUpdateState state = await rig.CheckAsync();
        rig.Center.Prepare();

        Assert.Equal("4.0.1", state.Release!.Version);
        Assert.Null(state.Release.Package);
        Assert.Equal(AppUpdatePhase.Idle, rig.Center.State.Phase);
    }

    [Fact]
    public async Task NextStart_KeepsOnlyThePackageThatIsStillWanted()
    {
        await using var rig = new AppUpdateRig();
        rig.Publish("4.0.1");
        await rig.CheckAsync();
        await rig.PrepareAsync();
        File.WriteAllText(Path.Combine(rig.Folder, "older.zip.part"), "cut off");

        await rig.RestartProgramAsync();
        Assert.Equal("FluentYTDL-4.0.1-win-x64-update.zip", Path.GetFileName(Assert.Single(Directory.GetFileSystemEntries(rig.Folder))));
        int downloads = rig.PackageDownloads;
        Assert.Equal(AppUpdatePhase.Ready, (await rig.PrepareAsync()).Phase);
        Assert.Equal(downloads, rig.PackageDownloads);

        await rig.RestartProgramAsync("4.0.1");
        Assert.False(Directory.Exists(rig.Folder));
        Assert.Null(rig.Center.State.Release);
    }

    [Fact]
    public async Task AVersionThatWasTakenBack_IsReportedOnceWithTheReason()
    {
        await using var rig = new AppUpdateRig();
        rig.WriteReport("interrupted"); // From long ago.
        rig.Publish("4.0.1");
        await rig.CheckAsync();
        await rig.PrepareAsync();
        rig.Center.Restart();
        rig.Messages.Clear();

        // The new version gets far enough to look for reports itself, and fails after that.
        await rig.RestartProgramAsync("4.0.1");
        Assert.Empty(rig.Messages);
        rig.WriteReport("watchdog_timeout");
        await rig.RestartProgramAsync();
        await rig.RestartProgramAsync();

        (string code, IReadOnlyDictionary<string, string> parameters) = Assert.Single(rig.Messages);
        Assert.Equal((ContractCodeCatalog.Notifications.AppUpdateTakenBack, "4.0.1", "did_not_start"), (code, parameters["version"], parameters["reason"]));
        Assert.Equal((AppUpdateFailureReason.DidNotStart, "4.0.1"), (rig.Center.State.LastFailure!.Reason, rig.Center.State.LastFailure.Version));
    }

    [Theory]
    [InlineData("stage_copy_failed: Access denied", AppUpdateFailureReason.FilesNotReplaced)]
    [InlineData("launch_failed", AppUpdateFailureReason.DidNotStart)]
    [InlineData("child_exited_early_code_-1", AppUpdateFailureReason.DidNotStart)]
    [InlineData("interrupted", AppUpdateFailureReason.Interrupted)]
    [InlineData("app_still_running", AppUpdateFailureReason.ProgramDidNotClose)]
    [InlineData("updater_failed: x", AppUpdateFailureReason.UpdaterFailed)]
    public void Reasons_OfTheUpdaterAreUnderstood(string reason, AppUpdateFailureReason expected) =>
        Assert.Equal(expected, RollbackReport.Explain(reason));

    [Theory]
    [InlineData(null)]
    [InlineData("https://example.com/releases")]
    [InlineData("http://192.168.1.2/releases")]
    public void Source_IsGitHub_UnlessThisComputerIsNamed(string? url) => Assert.Same(AppUpdateSource.GitHub, AppUpdateSource.Choose(url));
}
