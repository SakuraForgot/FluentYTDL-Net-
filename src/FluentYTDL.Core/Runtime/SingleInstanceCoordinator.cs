using System.IO.Pipes;
using System.Text;

namespace FluentYTDL.Core.Runtime;

/// <summary>
/// Per-AppRoot single-instance lock using a scoped Mutex + NamedPipe so secondary invocations
/// forward CLI arguments / activation requests to the running window instead of spawning duplicates.
/// </summary>
public sealed class SingleInstanceCoordinator : IDisposable
{
    private readonly Mutex _mutex;
    private readonly string _pipeName;
    private readonly CancellationTokenSource _cts = new();
    private Task? _listenerTask;

    private SingleInstanceCoordinator(Mutex mutex, string pipeName, bool isPrimaryInstance)
    {
        _mutex = mutex;
        _pipeName = pipeName;
        IsPrimaryInstance = isPrimaryInstance;
    }

    public bool IsPrimaryInstance { get; }

    public event Action<string[]>? SecondaryActivationReceived;

    public static SingleInstanceCoordinator Acquire(AppPaths paths)
    {
        string key = paths.GetStableAppHash8();
        string mutexName = $"Local\\FluentYTDL.Mutex.{key}";
        string pipeName = $"FluentYTDL.Pipe.{key}";
        var mutex = new Mutex(initiallyOwned: true, mutexName, out bool createdNew);
        return new SingleInstanceCoordinator(mutex, pipeName, createdNew);
    }

    public void StartListening()
    {
        if (!IsPrimaryInstance || _listenerTask is not null)
        {
            return;
        }

        _listenerTask = Task.Run(() => ListenLoopAsync(_cts.Token), _cts.Token);
    }

    public async Task<bool> ForwardArgumentsToPrimaryAsync(string[] args, TimeSpan? timeout = null)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", _pipeName, PipeDirection.Out);
            await client.ConnectAsync((int)(timeout ?? TimeSpan.FromSeconds(2)).TotalMilliseconds);
            using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true);
            string payload = args.Length == 0 ? "__ACTIVATE__" : string.Join('\t', args.Select(a => a.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')));
            await writer.WriteLineAsync(payload);
            await writer.FlushAsync();
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct);
                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                string? line = await reader.ReadLineAsync(ct);
                if (line is not null)
                {
                    string[] forwarded = string.Equals(line, "__ACTIVATE__", StringComparison.Ordinal)
                        ? []
                        : line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
                    SecondaryActivationReceived?.Invoke(forwarded);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        try
        {
            _listenerTask?.Wait(TimeSpan.FromMilliseconds(300));
        }
        catch
        {
            // Shutdown tolerance.
        }

        _cts.Dispose();
        if (IsPrimaryInstance)
        {
            try
            {
                _mutex.ReleaseMutex();
            }
            catch
            {
                // Ignore if already abandoned.
            }
        }

        _mutex.Dispose();
    }
}
