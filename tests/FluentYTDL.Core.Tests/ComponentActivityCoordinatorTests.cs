using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Tests;

/// <summary>When new work may start while components are being replaced.</summary>
public sealed class ComponentActivityCoordinatorTests
{
    [Fact]
    public async Task TwoComponentsWaiting_NewWorkStartsOnlyAfterBothAreReplaced()
    {
        var activity = new ComponentActivityCoordinator();
        IDisposable running = await activity.AcquireTopLevelLeaseAsync();
        IDisposable first = activity.BeginExclusiveActivation(out Task firstMayStart);
        IDisposable second = activity.BeginExclusiveActivation(out Task secondMayStart);
        Task<IDisposable> newWork = activity.AcquireTopLevelLeaseAsync();

        running.Dispose();
        await Task.WhenAll(firstMayStart, secondMayStart).WaitAsync(TimeSpan.FromSeconds(5));

        first.Dispose();
        first.Dispose();
        await Task.Delay(100);
        Assert.False(newWork.IsCompleted);
        Assert.True(activity.IsActivationPending);

        second.Dispose();
        (await newWork.WaitAsync(TimeSpan.FromSeconds(5))).Dispose();
        Assert.False(activity.IsActivationPending);
    }
}
