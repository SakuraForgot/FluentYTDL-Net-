namespace FluentYTDL.Core.Toolchain;

/// <summary>
/// Coordinates active download/extraction CLI tasks with exclusive component activation windows.
/// While a POT bundle replacement is waiting or committing, active tasks finish normally while newly
/// queued tasks pause before launch, preventing in-flight downloads from failing during server swaps.
/// </summary>
public sealed class ComponentActivityCoordinator
{
    private readonly Lock _sync = new();
    private readonly AsyncLocal<int> _workerFlowDepth = new();

    private int _activeWorkCount;
    private int _pendingActivations;
    private TaskCompletionSource _idleSignal;
    private TaskCompletionSource _activationDoneSignal;

    public ComponentActivityCoordinator()
    {
        _idleSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _idleSignal.TrySetResult();
        _activationDoneSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _activationDoneSignal.TrySetResult();
    }

    /// <summary>
    /// A component waits to be replaced while work is still active. Work that would never end by itself,
    /// such as a paused download, has to stop now. <see cref="IsActivationPending"/> is already true.
    /// </summary>
    public event Action? ActivationWaiting;

    public int ActiveWorkCount
    {
        get
        {
            lock (_sync)
            {
                return _activeWorkCount;
            }
        }
    }

    public bool IsActivationPending
    {
        get
        {
            lock (_sync)
            {
                return _pendingActivations > 0;
            }
        }
    }

    public bool IsInWorkerFlowScope => _workerFlowDepth.Value > 0;

    /// <summary>
    /// Marks the current synchronous/async worker flow as already owning an active lease
    /// so nested calls (e.g., blind-preset metadata extraction inside a download worker) do not deadlock.
    /// Must be called from inside the worker's own execution context, never in a shared dispatcher loop.
    /// </summary>
    public IDisposable PushWorkerFlowScope()
    {
        _workerFlowDepth.Value++;
        return new FlowScope(_workerFlowDepth);
    }

    /// <summary>
    /// Acquires a work lease unless the caller is already executing inside a worker flow scope.
    /// </summary>
    public ValueTask<IDisposable> EnterWorkScopeAsync(CancellationToken ct = default)
    {
        if (IsInWorkerFlowScope)
        {
            return ValueTask.FromResult<IDisposable>(NoopLease.Instance);
        }

        return new ValueTask<IDisposable>(AcquireTopLevelLeaseAsync(ct));
    }

    /// <summary>
    /// Unconditionally acquires a top-level work lease, waiting if a component activation is pending.
    /// </summary>
    public async Task<IDisposable> AcquireTopLevelLeaseAsync(CancellationToken ct = default)
    {
        while (true)
        {
            Task? waitActivation = null;
            lock (_sync)
            {
                if (_pendingActivations == 0)
                {
                    if (_activeWorkCount == 0 && _idleSignal.Task.IsCompleted)
                    {
                        _idleSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    }

                    _activeWorkCount++;
                    return new TopLevelLease(this);
                }

                waitActivation = _activationDoneSignal.Task;
            }

            await waitActivation.WaitAsync(ct).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Blocks new top-level work from starting and returns a task that completes once all currently
    /// active tasks have exited. Queued tasks resume once every returned handle is disposed.
    /// </summary>
    public IDisposable BeginExclusiveActivation(out Task waitForIdleTask)
    {
        bool mustWait;
        lock (_sync)
        {
            if (_pendingActivations++ == 0)
            {
                if (_activationDoneSignal.Task.IsCompleted)
                {
                    _activationDoneSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }

            mustWait = _activeWorkCount > 0;
            waitForIdleTask = mustWait ? _idleSignal.Task : Task.CompletedTask;
        }

        if (mustWait)
        {
            ActivationWaiting?.Invoke();
        }

        return new ActivationGate(this);
    }

    private void ReleaseTopLevelLease()
    {
        lock (_sync)
        {
            if (_activeWorkCount > 0)
            {
                _activeWorkCount--;
            }

            if (_activeWorkCount == 0)
            {
                _idleSignal.TrySetResult();
            }
        }
    }

    private void ReleaseActivationGate()
    {
        lock (_sync)
        {
            // Several components can wait for the same idle moment; new work starts after the last one.
            if (--_pendingActivations == 0)
            {
                _activationDoneSignal.TrySetResult();
            }
        }
    }

    private sealed class TopLevelLease(ComponentActivityCoordinator owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ReleaseTopLevelLease();
            }
        }
    }

    private sealed class ActivationGate(ComponentActivityCoordinator owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.ReleaseActivationGate();
            }
        }
    }

    private sealed class FlowScope(AsyncLocal<int> depth) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0 && depth.Value > 0)
            {
                depth.Value--;
            }
        }
    }

    private sealed class NoopLease : IDisposable
    {
        public static readonly NoopLease Instance = new();
        public void Dispose() { }
    }
}
