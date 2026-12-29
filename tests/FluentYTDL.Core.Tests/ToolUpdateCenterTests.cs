using System.Collections.Concurrent;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

/// <summary>Checking, queueing, progress, cancelling and failing of component updates, without network or files.</summary>
public sealed class ToolUpdateCenterTests
{
    private static readonly ToolUpdateTarget Ffmpeg = new(ExternalToolKind.Ffmpeg);
    private static readonly ToolUpdateTarget Deno = new(ExternalToolKind.Deno);
    private static readonly ToolUpdateTarget Pot = new(ExternalToolKind.PotProvider);
    private static readonly ToolUpdateTarget Stable = new(ExternalToolKind.YtDlp, YtDlpChannelKind.Stable);
    private static readonly ToolUpdateTarget Nightly = new(ExternalToolKind.YtDlp, YtDlpChannelKind.Nightly);

    [Fact]
    public async Task Check_CoversInstalledOnes_AndKeepsTheResult()
    {
        await using var rig = new Rig();
        rig.Installed.Remove(Nightly);

        ToolUpdatesSnapshot after = await rig.Center.CheckAsync(force: true);

        Assert.False(after.Checking);
        Assert.Equal(ToolUpdateVerdict.Update, rig.State(Ffmpeg).Release!.Verdict);
        Assert.Null(rig.State(Nightly).Release);
        Assert.Equal(rig.Installed.Count, after.UpdateCount);
        Assert.Same(rig.State(Ffmpeg).Release, rig.Center.Snapshot().Items.Single(i => i.Target == Ffmpeg).Release);
    }

    [Fact]
    public async Task Check_OneFailureDoesNotHideTheOthers()
    {
        await using var rig = new Rig();
        rig.Check = target => target == Deno ? throw new HttpRequestException("offline") : Rig.Found(target, ToolUpdateVerdict.UpToDate);

        await rig.Center.CheckAsync(force: true);

        Assert.Equal(ContractCodeCatalog.IpcErrors.ToolCheckFailed, rig.State(Deno).ErrorCode);
        Assert.Equal(ToolUpdatePhase.Idle, rig.State(Deno).Phase);
        Assert.Equal(ToolUpdateVerdict.UpToDate, rig.State(Ffmpeg).Release!.Verdict);
    }

    [Fact]
    public async Task UpdateAll_TakesOnlyRealUpdates_AndAFailureStaysAlone()
    {
        await using var rig = new Rig();
        rig.Check = target => Rig.Found(target, target == Ffmpeg ? ToolUpdateVerdict.OptionalUpdate : target == Stable ? ToolUpdateVerdict.UpToDate : ToolUpdateVerdict.Update);
        rig.Install = (target, _) => target == Deno ? throw new HttpRequestException("cut off") : Task.FromResult(Rig.Status(target));
        await rig.Center.CheckAsync(force: true);

        rig.Center.Start([]);
        await rig.Center.WhenDoneAsync([]);

        Assert.DoesNotContain(Ffmpeg, rig.InstallsStarted);
        Assert.DoesNotContain(Stable, rig.InstallsStarted);
        Assert.Contains(Pot, rig.InstallsStarted);
        Assert.Equal(ToolUpdatePhase.Failed, rig.State(Deno).Phase);
        Assert.Equal(ContractCodeCatalog.IpcErrors.ToolDownloadFailed, rig.State(Deno).ErrorCode);
        Assert.Equal(ToolUpdatePhase.Idle, rig.State(Pot).Phase);
    }

    [Fact]
    public async Task Progress_GoesForwardThroughNumberedSteps()
    {
        await using var rig = new Rig();
        var hold = new TaskCompletionSource();
        rig.Install = async (target, ct) => { await hold.Task.WaitAsync(ct); return Rig.Status(target); };
        rig.Center.Start([Pot]);
        await rig.Until(() => rig.State(Pot).Phase == ToolUpdatePhase.Downloading);

        rig.Progress(Pot, "downloading", 50, 200);
        ToolUpdateState downloading = rig.State(Pot);
        Assert.Equal((1, 4, 50L, 200L), (downloading.Step, downloading.StepCount, downloading.DownloadedBytes, downloading.TotalBytes!.Value));
        Assert.True(downloading.CanCancel);

        rig.Progress(Pot, "extracting");
        Assert.Equal((ToolUpdatePhase.Verifying, 2), (rig.State(Pot).Phase, rig.State(Pot).Step));
        rig.Progress(Pot, "preparing");
        Assert.Equal(3, rig.State(Pot).Step);

        // A late message of an earlier step does not turn the clock back.
        rig.Progress(Pot, "downloading", 1, 200);
        Assert.Equal(3, rig.State(Pot).Step);

        rig.Progress(Pot, "installing");
        Assert.Equal((ToolUpdatePhase.Installing, 4, false), (rig.State(Pot).Phase, rig.State(Pot).Step, rig.State(Pot).CanCancel));
        hold.SetResult();
        await rig.Center.WhenDoneAsync([Pot]);
        Assert.Equal(ToolUpdatePhase.Idle, rig.State(Pot).Phase);
    }

    [Fact]
    public async Task OnlyTwoAtATime_TheRestWaits_AndCanBeCancelled()
    {
        await using var rig = new Rig();
        rig.Install = async (target, ct) => { await Task.Delay(Timeout.Infinite, ct); return Rig.Status(target); };

        rig.Center.Start([Ffmpeg, Deno, Pot]);
        // Asking twice does not start it twice.
        rig.Center.Start([Ffmpeg]);
        await rig.Until(() => rig.InstallsStarted.Count == 2);
        ToolUpdateTarget waiting = new[] { Ffmpeg, Deno, Pot }.Single(t => rig.State(t).Phase == ToolUpdatePhase.Queued);

        rig.Center.Cancel(waiting);
        await rig.Center.WhenDoneAsync([waiting]);
        Assert.Equal(ToolUpdatePhase.Idle, rig.State(waiting).Phase);
        Assert.Null(rig.State(waiting).ErrorCode);
        Assert.Equal(2, rig.InstallsStarted.Count);

        foreach (ToolUpdateTarget target in rig.InstallsStarted)
        {
            rig.Center.Cancel(target);
        }

        await rig.Center.WhenDoneAsync([]);
        Assert.All(rig.Center.Snapshot().Items, i => Assert.Equal(ToolUpdatePhase.Idle, i.Phase));
    }

    [Fact]
    public async Task Cancelling_IsNotAFailure_WhateverTheInstallerMakesOfIt()
    {
        await using var rig = new Rig();
        rig.Install = async (target, ct) =>
        {
            // Trying out the new program was cut short, which looks like a program that does not run.
            await Task.Delay(Timeout.Infinite, ct).ContinueWith(_ => { }, TaskScheduler.Default);
            throw new InvalidOperationException("failed version probe");
        };
        rig.Center.Start([Deno]);
        await rig.Until(() => rig.InstallsStarted.Count == 1);

        rig.Center.Cancel(Deno);
        await rig.Center.WhenDoneAsync([Deno]);

        Assert.Equal(ToolUpdatePhase.Idle, rig.State(Deno).Phase);
        Assert.Null(rig.State(Deno).ErrorCode);
    }

    [Fact]
    public async Task DownloadedWhileTasksRun_WaitsAndThenSettles()
    {
        await using var rig = new Rig();
        rig.Install = (target, _) => Task.FromResult(Rig.Status(target) with { PendingVersion = "2.0" });
        rig.Center.Start([Deno]);
        await rig.Center.WhenDoneAsync([Deno]);
        Assert.Equal(ToolUpdatePhase.WaitingForTasks, rig.State(Deno).Phase);

        // Nothing to do again while it waits.
        rig.Center.Start([Deno]);
        Assert.Single(rig.InstallsStarted);

        rig.Progress(Deno, "installing");
        rig.Check = target => Rig.Found(target, ToolUpdateVerdict.UpToDate);
        await rig.Center.RecheckAsync();
        Assert.Equal(ToolUpdatePhase.Idle, rig.State(Deno).Phase);
        Assert.Equal(ToolUpdateVerdict.UpToDate, rig.State(Deno).Release!.Verdict);
    }

    [Fact]
    public async Task ACoreDownloadedForATask_IsShownToo()
    {
        await using var rig = new Rig();
        rig.Installed.Remove(Nightly);
        rig.Progress(Nightly, "downloading", 10, 100);
        Assert.Equal(ToolUpdatePhase.Downloading, rig.State(Nightly).Phase);
        Assert.False(rig.State(Nightly).CanCancel);

        await rig.Center.RecheckAsync();
        Assert.Equal(ToolUpdatePhase.Idle, rig.State(Nightly).Phase);
    }

    private sealed class Rig : IAsyncDisposable
    {
        public Rig()
        {
            Center = new ToolUpdateCenter(
                (target, _, _) => Task.FromResult(Check(target)),
                (target, ct) =>
                {
                    InstallsStarted.Enqueue(target);
                    return Install(target, ct);
                },
                Installed.Contains,
                _ => Task.CompletedTask,
                null);
        }

        public ToolUpdateCenter Center { get; }
        public HashSet<ToolUpdateTarget> Installed { get; } = [.. ToolUpdateCenter.Components];
        public ConcurrentQueue<ToolUpdateTarget> InstallsStarted { get; } = new();
        public Func<ToolUpdateTarget, ToolReleaseCheckResult> Check { get; set; } = target => Found(target, ToolUpdateVerdict.Update);
        public Func<ToolUpdateTarget, CancellationToken, Task<ToolStatusRecord>> Install { get; set; } = (target, _) => Task.FromResult(Status(target));

        public ToolUpdateState State(ToolUpdateTarget target) => Center.Snapshot().Items.Single(i => i.Target == target);

        public void Progress(ToolUpdateTarget target, string phase, long bytes = 0, long? total = null) =>
            Center.OnProgress(new ToolDownloadProgressPayload(target.Kind, phase, bytes, total, null, null, target.YtDlpCore));

        public async Task Until(Func<bool> condition)
        {
            for (int i = 0; i < 200 && !condition(); i++)
            {
                await Task.Delay(10);
            }

            Assert.True(condition());
        }

        public static ToolReleaseCheckResult Found(ToolUpdateTarget target, ToolUpdateVerdict verdict) =>
            new(target.Kind, "stable", "1.0", "2.0", verdict == ToolUpdateVerdict.Update, "https://example.invalid/x", null, false, null, false, DateTimeOffset.UtcNow, Verdict: verdict);

        public static ToolStatusRecord Status(ToolUpdateTarget target) => new(target.Kind, "x", true, "2.0", true, null, YtDlpCore: target.YtDlpCore);

        public ValueTask DisposeAsync() => Center.DisposeAsync();
    }
}
