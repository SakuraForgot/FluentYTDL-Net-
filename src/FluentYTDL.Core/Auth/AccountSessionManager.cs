using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Tasks;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Auth;

public enum RenewalOutcome
{
    /// <summary>The browser is signed in, and its cookies were exported.</summary>
    SignedIn,

    /// <summary>The site says the browser is signed out. Only the user can fix this.</summary>
    SignedOut,

    /// <summary>Network, proxy or page trouble: says nothing about the session.</summary>
    Unreachable,

    /// <summary>A sign-in window has the browser, so nothing was tried.</summary>
    Busy,
}

public sealed record RenewalCapture(
    RenewalOutcome Outcome,
    IReadOnlyList<CookieEntryData> Cookies,
    AccountIdentity? Identity);

/// <summary>Opens an account's own browser profile without a window and exports its cookies.</summary>
public interface IAccountRenewer
{
    Task<RenewalCapture> RenewAsync(AccountProfileRecord account, CancellationToken ct);
}

/// <summary>
/// Keeps browser accounts signed in: renews them on a schedule and when yt-dlp finds a session dead.
/// Never shows a window; an account that cannot be renewed only changes state.
/// </summary>
public sealed class AccountSessionManager : IDisposable
{
    public static readonly TimeSpan ActiveInterval = TimeSpan.FromHours(6);
    public static readonly TimeSpan IdleInterval = TimeSpan.FromHours(24);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromHours(1);

    /// <summary>A batch of failing tasks must not open the browser once per task.</summary>
    private static readonly TimeSpan RecoveryCooldown = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan StartupDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(5);

    private readonly AuthService _auth;
    private readonly SettingsService _settings;
    private readonly ObservabilityService _observability;
    private readonly IAccountRenewer _renewer;
    private readonly TimeProvider _clock;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _checkNow = new(0, 1);
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Task<RenewalOutcome?>> _running = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastAttempt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _lastRecovery = new(StringComparer.Ordinal);

    public AccountSessionManager(
        AuthService auth,
        SettingsService settings,
        ObservabilityService observability,
        IAccountRenewer renewer,
        TimeProvider? clock = null)
    {
        _auth = auth;
        _settings = settings;
        _observability = observability;
        _renewer = renewer;
        _clock = clock ?? TimeProvider.System;
        _auth.SessionLost += OnSessionLost;
    }

    /// <summary>An account of this platform changed state.</summary>
    public event Action<AccountPlatformKind>? Changed;

    public void Start() => _ = Task.Run(RunLoopAsync);

    /// <summary>Checks soon instead of at the next interval, for example after switching accounts.</summary>
    public void CheckSoon()
    {
        try
        {
            _checkNow.Release();
        }
        catch (SemaphoreFullException)
        {
            // A check is already waiting.
        }
    }

    /// <summary>
    /// Renews one account now. Null: not done, because the account is in use, gone, or has no browser profile.
    /// Calls for an account that is already being renewed share that renewal.
    /// </summary>
    public Task<RenewalOutcome?> RenewAsync(string profileId, bool evenIfInUse, CancellationToken ct = default)
    {
        Task<RenewalOutcome?> run;
        lock (_lock)
        {
            if (!_running.TryGetValue(profileId, out run!))
            {
                _lastAttempt[profileId] = _clock.GetUtcNow();
                run = Task.Run(() => RenewCoreAsync(profileId, evenIfInUse));
                _running[profileId] = run;
            }
        }

        return run.WaitAsync(ct);
    }

    /// <summary>
    /// yt-dlp found the session dead. True when the account has newer cookies than the failed run had,
    /// so running once more is worth it.
    /// </summary>
    public async Task<bool> RecoverAsync(CookieRunfileLease lease, CancellationToken ct = default)
    {
        if (lease.ProfileId is not string id || !_settings.GetSnapshot().AutoRenewAccounts)
        {
            return false;
        }

        AccountProfileRecord? account = await _auth.FindProfileAsync(id, ct).ConfigureAwait(false);
        if (account is not { Source: AccountSourceKind.Browser })
        {
            return false;
        }

        if (account.SessionState == AccountSessionState.Ready && account.LastRenewedAtUtc > lease.LeasedAtUtc)
        {
            return true;
        }

        Task<RenewalOutcome?> renewal;
        lock (_lock)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            if (!_running.ContainsKey(id))
            {
                if (_lastRecovery.TryGetValue(id, out DateTimeOffset last) && now - last < RecoveryCooldown)
                {
                    return false;
                }

                _lastRecovery[id] = now;
            }

            // Inside the lock, so the next failing task finds this renewal running and shares it.
            renewal = RenewAsync(id, evenIfInUse: true, ct);
        }

        return await renewal.ConfigureAwait(false) == RenewalOutcome.SignedIn;
    }

    /// <summary>Renews every account whose time has come, one after another, the active one first.</summary>
    public async Task RenewDueAsync(CancellationToken ct = default)
    {
        if (!_settings.GetSnapshot().AutoRenewAccounts)
        {
            return;
        }

        IReadOnlyList<AccountProfileRecord> accounts = await _auth.ListProfilesAsync(null, ct).ConfigureAwait(false);
        foreach (AccountProfileRecord account in accounts.Where(IsDue).OrderByDescending(a => a.IsActive))
        {
            await RenewAsync(account.ProfileId, evenIfInUse: false, ct).ConfigureAwait(false);
        }
    }

    public void Dispose()
    {
        _auth.SessionLost -= OnSessionLost;
        _stop.Cancel();
    }

    /// <summary>
    /// The rules for running yt-dlp again: only on proof that the session died, not on every "sign in" message,
    /// which also covers age limits, members-only videos and blocked addresses.
    /// </summary>
    public static bool IsSessionDead(CookieRunfileLease? lease, IEnumerable<string>? output = null) =>
        lease is not null
        && (lease.SessionLost
            || (output?.Any(SaysSessionDead) ?? false));

    public static bool SaysSessionDead(string line) =>
        line.Contains("cookies are no longer valid", StringComparison.OrdinalIgnoreCase);

    private async void OnSessionLost(CookieRunfileLease lease)
    {
        try
        {
            _observability.Log(TraceLogLevel.Warning, "auth.renew", "A yt-dlp run ended signed out.");
            await RecoverAsync(lease, _stop.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            if (!_stop.IsCancellationRequested)
            {
                _observability.Log(TraceLogLevel.Warning, "auth.renew", $"Recovery failed: {ex.Message}");
            }
        }
    }

    private bool IsDue(AccountProfileRecord account)
    {
        if (account.Source != AccountSourceKind.Browser)
        {
            return false;
        }

        DateTimeOffset now = _clock.GetUtcNow();
        TimeSpan interval = account.IsActive && account.SessionState != AccountSessionState.SignInRequired
            ? ActiveInterval
            : IdleInterval;
        lock (_lock)
        {
            TimeSpan pause = account.SessionState == AccountSessionState.SignInRequired ? IdleInterval : RetryInterval;
            if (_lastAttempt.TryGetValue(account.ProfileId, out DateTimeOffset attempt) && now - attempt < pause)
            {
                return false;
            }
        }

        return now - (account.LastRenewedAtUtc ?? account.UpdatedAtUtc) >= interval;
    }

    private async Task<RenewalOutcome?> RenewCoreAsync(string profileId, bool evenIfInUse)
    {
        AccountProfileRecord? account = null;
        try
        {
            account = await _auth.FindProfileAsync(profileId, _stop.Token).ConfigureAwait(false);
            if (account is not { Source: AccountSourceKind.Browser, BrowserProfileName: not null })
            {
                return null;
            }

            if (!_auth.UseGate.TryBeginRenewal(profileId, evenIfInUse))
            {
                ForgetAttempt(profileId);
                return null;
            }

            try
            {
                Changed?.Invoke(account.Platform);
                RenewalOutcome outcome;
                try
                {
                    RenewalCapture capture = await _renewer.RenewAsync(account, _stop.Token).ConfigureAwait(false);
                    if (capture.Outcome == RenewalOutcome.Busy)
                    {
                        ForgetAttempt(profileId);
                        return null;
                    }

                    outcome = await _auth.ApplyRenewalAsync(account, capture, _clock.GetUtcNow(), _stop.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !_stop.IsCancellationRequested)
                {
                    _observability.Log(TraceLogLevel.Warning, "auth.renew", $"Renewal failed: {ex.GetType().Name}: {ex.Message}");
                    outcome = await _auth.ApplyRenewalAsync(
                        account,
                        new RenewalCapture(RenewalOutcome.Unreachable, [], null),
                        _clock.GetUtcNow(),
                        _stop.Token).ConfigureAwait(false);
                }

                _observability.Log(
                    outcome == RenewalOutcome.SignedIn ? TraceLogLevel.Info : TraceLogLevel.Warning,
                    "auth.renew",
                    $"{account.Platform} account renewal: {outcome}.");
                return outcome;
            }
            finally
            {
                _auth.UseGate.EndRenewal(profileId);
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            lock (_lock)
            {
                _running.Remove(profileId);
            }

            if (account is not null && !_stop.IsCancellationRequested)
            {
                Changed?.Invoke(account.Platform);
            }
        }
    }

    /// <summary>Nothing was tried, so the next check may try again.</summary>
    private void ForgetAttempt(string profileId)
    {
        lock (_lock)
        {
            _lastAttempt.Remove(profileId);
        }
    }

    private async Task RunLoopAsync()
    {
        try
        {
            await Task.Delay(StartupDelay, _stop.Token).ConfigureAwait(false);
            while (true)
            {
                try
                {
                    await RenewDueAsync(_stop.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _observability.Log(TraceLogLevel.Warning, "auth.renew", $"Renewal check failed: {ex.Message}");
                }

                await _checkNow.WaitAsync(CheckInterval, _stop.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The app is closing.
        }
    }
}
