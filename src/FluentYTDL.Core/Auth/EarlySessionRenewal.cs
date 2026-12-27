using FluentYTDL.Core.Toolchain;

namespace FluentYTDL.Core.Auth;

/// <summary>
/// Runs yt-dlp and renews the account as soon as yt-dlp warns that its session is dead, instead of after the run.
/// The run is stopped only once the renewal worked: until then its signed-out result may be the best there is.
/// </summary>
public static class EarlySessionRenewal
{
    /// <param name="run">Starts yt-dlp with a line callback and a token that stops it.</param>
    /// <param name="renew">True when the account has new cookies. Null: nothing to renew, only run.</param>
    /// <returns>The result. A run stopped for new cookies comes back as failed, with the warning in its output.</returns>
    public static async Task<ProcessRunResult> RunAsync(
        Func<Action<string>, CancellationToken, Task<ProcessRunResult>> run,
        Func<CancellationToken, Task<bool>>? renew,
        CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        int started = 0;
        ProcessRunResult res = await run(HandleLine, stop.Token).ConfigureAwait(false);
        return res.Cancelled && !ct.IsCancellationRequested
            ? res with { ExitCode = 1, Cancelled = false }
            : res;

        void HandleLine(string line)
        {
            if (renew is not null
                && AccountSessionManager.SaysSessionDead(line)
                && Interlocked.Exchange(ref started, 1) == 0)
            {
                _ = Task.Run(StopOnceRenewedAsync, CancellationToken.None);
            }
        }

        async Task StopOnceRenewedAsync()
        {
            try
            {
                if (await renew(ct).ConfigureAwait(false))
                {
                    await stop.CancelAsync().ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                // The run ended first or the renewal failed: the caller handles a dead session after the run.
            }
        }
    }
}
