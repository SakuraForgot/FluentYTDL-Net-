using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Diagnostics;
using FluentYTDL.Core.Download;
using FluentYTDL.Core.Routing;
using Xunit;

namespace FluentYTDL.Core.Tests;

/// <summary>Short network problems are retried by themselves, a limited number of times.</summary>
public sealed class AutoRetryTests
{
    private const string TimedOut = "ERROR: unable to download video data: Connection timed out";
    private const string Removed = "ERROR: [youtube] x: This video has been removed";
    private const string SlowDown = "ERROR: unable to download: HTTP Error 429: Too Many Requests";

    private static FluentYTDL.Contracts.Routing.ParsedUrlTarget Video => UrlTargetParser.ParseSingle("https://www.youtube.com/watch?v=WhWc3b3KhnY");

    private static async Task<(RouteRig Rig, List<TimeSpan> Waits)> CreateAsync()
    {
        RouteRig rig = await RouteRig.CreateAsync();
        List<TimeSpan> waits = [];
        rig.Engine.Retry.Delay = (wait, _) =>
        {
            waits.Add(wait);
            return Task.CompletedTask;
        };
        return (rig, waits);
    }

    [Fact]
    public void RetryRules_AreReadFromTheRuleFile()
    {
        ErrorRuleSet rules = ErrorRuleCatalog.LoadDefault();
        Assert.Equal(new RetryPolicyInfo(RetryPolicyKind.Backoff, 3, 5), rules.ByCode("connection_timeout")!.Retry);
        Assert.Equal(new RetryPolicyInfo(RetryPolicyKind.Immediate, 2, 0), rules.ByCode("download_interrupted")!.Retry);
        Assert.All(
            rules.Rules.Where(r => r.Retry.Policy is RetryPolicyKind.Backoff or RetryPolicyKind.Immediate),
            r => Assert.True(r.Retry.MaxAttempts > 0, r.Code));
    }

    [Fact]
    public async Task ShortNetworkProblem_IsRetriedWithGrowingWaits()
    {
        (RouteRig rig, List<TimeSpan> waits) = await CreateAsync();
        await using RouteRig owned = rig;
        int loads = 0;
        rig.Load = _ => ++loads < 3 ? TimedOut : Removed;

        TaskRecord task = await rig.DownloadAsync(Video);

        Assert.Equal("video_removed", task.StatusDetailCode);
        Assert.Equal(3, loads);
        Assert.Equal([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10)], waits);
        Assert.Contains(rig.Seen, r => r is { Status: TaskStatusKind.Queued, StatusDetailCode: "waiting_auto_retry" });
    }

    [Fact]
    public async Task LastingNetworkProblem_GivesUpAndExplainsOnce()
    {
        (RouteRig rig, List<TimeSpan> waits) = await CreateAsync();
        await using RouteRig owned = rig;
        rig.Load = _ => TimedOut;

        TaskRecord task = await rig.DownloadAsync(Video);

        Assert.Equal(TaskStatusKind.AttentionNeeded, task.Status);
        Assert.Equal("connection_timeout", task.StatusDetailCode);
        Assert.Equal(3, waits.Count);
        Assert.DoesNotContain("\"routeFailures\":[", task.DiagnosisJson, StringComparison.Ordinal);
        Assert.NotNull(task.FailureLogPath);
    }

    [Fact]
    public async Task ProblemWhileReadingTheVideo_IsRetriedToo()
    {
        (RouteRig rig, List<TimeSpan> waits) = await CreateAsync();
        await using RouteRig owned = rig;
        int reads = 0;
        rig.Read = _ => ++reads == 1 ? TimedOut : null;

        TaskRecord task = await rig.DownloadAsync(Video);

        Assert.Equal("video_removed", task.StatusDetailCode);
        Assert.Single(waits);
    }

    [Theory]
    [InlineData(Removed)]
    [InlineData(SlowDown)]
    public async Task OtherProblems_AreNotRetried(string error)
    {
        (RouteRig rig, List<TimeSpan> waits) = await CreateAsync();
        await using RouteRig owned = rig;
        rig.Load = _ => error;

        await rig.DownloadAsync(Video);

        Assert.Empty(waits);
    }

    [Fact]
    public async Task RetriesSetToZero_TurnsItOff()
    {
        (RouteRig rig, List<TimeSpan> waits) = await CreateAsync();
        await using RouteRig owned = rig;
        rig.Settings.Update(s => s with { RetryBudget = 0 });
        rig.Load = _ => TimedOut;

        await rig.DownloadAsync(Video);

        Assert.Empty(waits);
    }

    [Fact]
    public void ChangingProblems_StillEnd()
    {
        AutoRetryBudget budget = new(limit: 30);
        DiagnosticsEngine diagnostics = new(ErrorRuleCatalog.LoadDefault());
        DiagnosisResult[] problems =
        [
            .. new[] { TimedOut, "ERROR: HTTP Error 503: Service Unavailable", "ERROR: unable to download video data: HTTP Error 403: Forbidden", "ERROR: IncompleteRead(1 bytes read)" }
                .Select(e => diagnostics.Diagnose(1, e)),
        ];
        int granted = Enumerable.Range(0, 100).Count(i => budget.Next(problems[i % problems.Length]) is not null);
        Assert.Equal(AutoRetryBudget.HardLimit, granted);
    }

    [Fact]
    public async Task CancelWhileWaiting_Works()
    {
        await using RouteRig rig = await RouteRig.CreateAsync();
        rig.Engine.Retry.Delay = (_, ct) => Task.Delay(Timeout.Infinite, ct);
        rig.Load = _ => TimedOut;
        var waiting = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Engine.TaskUpdated += r =>
        {
            if (r.StatusDetailCode == "waiting_auto_retry")
            {
                waiting.TrySetResult(r.Id);
            }
        };
        await rig.Engine.EnqueueAsync(Video, rig.Intent, null, null);
        string id = await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10));

        await rig.Engine.CancelTaskAsync(id);

        Assert.Equal(TaskStatusKind.Cancelled, (await rig.Db.GetTaskAsync(id))!.Status);
    }

    [Fact]
    public async Task RetrySetting_AlsoCoversFragments_AndTimeoutsAreShort()
    {
        await using RouteRig rig = await RouteRig.CreateAsync();
        rig.Settings.Update(s => s with { RetryBudget = 7 });

        await rig.DownloadAsync(Video);

        Assert.Equal("7", rig.LoadArgs[rig.LoadArgs.ToList().IndexOf("--fragment-retries") + 1]);
        Assert.Equal("7", rig.LoadArgs[rig.LoadArgs.ToList().IndexOf("--retries") + 1]);
        Assert.Equal("15", rig.LoadArgs[rig.LoadArgs.ToList().IndexOf("--socket-timeout") + 1]);
        Assert.Equal("15", rig.LastArgs[rig.LastArgs.ToList().IndexOf("--socket-timeout") + 1]);
    }
}
