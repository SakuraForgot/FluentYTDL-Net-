namespace FluentYTDL.Core.Auth;

/// <summary>
/// Keeps yt-dlp off an account while its browser session is being renewed and exported.
/// Any number of runs may use an account at once; a renewal shuts new ones out until it ends.
/// </summary>
public sealed class AccountUseGate
{
    private sealed class Entry
    {
        public int Users;
        public TaskCompletionSource? Renewal;
    }

    private readonly Lock _lock = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public async Task EnterAsync(string profileId, CancellationToken ct)
    {
        while (true)
        {
            Task renewal;
            lock (_lock)
            {
                Entry entry = Get(profileId);
                if (entry.Renewal is null)
                {
                    entry.Users++;
                    return;
                }

                renewal = entry.Renewal.Task;
            }

            await renewal.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    public void Leave(string profileId)
    {
        lock (_lock)
        {
            Get(profileId).Users--;
        }
    }

    public bool IsRenewing(string profileId)
    {
        lock (_lock)
        {
            return _entries.TryGetValue(profileId, out Entry? entry) && entry.Renewal is not null;
        }
    }

    /// <param name="evenIfInUse">
    /// For a session yt-dlp reported dead: the other runs hold the same dead cookies, so there is nothing to protect.
    /// </param>
    /// <returns>False when the account is in use or already being renewed.</returns>
    public bool TryBeginRenewal(string profileId, bool evenIfInUse)
    {
        lock (_lock)
        {
            Entry entry = Get(profileId);
            if (entry.Renewal is not null || (entry.Users > 0 && !evenIfInUse))
            {
                return false;
            }

            entry.Renewal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return true;
        }
    }

    public void EndRenewal(string profileId)
    {
        TaskCompletionSource? renewal;
        lock (_lock)
        {
            Entry entry = Get(profileId);
            renewal = entry.Renewal;
            entry.Renewal = null;
        }

        renewal?.TrySetResult();
    }

    private Entry Get(string profileId)
    {
        if (!_entries.TryGetValue(profileId, out Entry? entry))
        {
            _entries[profileId] = entry = new Entry();
        }

        return entry;
    }
}
