using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Text.Json;
using FluentYTDL.Contracts.Diagnostics;
using FluentYTDL.Contracts.Settings;
using FluentYTDL.Contracts.Toolchain;
using FluentYTDL.Core.Observability;
using FluentYTDL.Core.Runtime;
using FluentYTDL.Core.Settings;

namespace FluentYTDL.Core.Toolchain;

/// <summary>
/// Manages the on-demand <c>bgutil-ytdlp-pot-provider</c> local HTTP server on Deno 2.x (&gt;= 2.9.7, &lt; 3.0.0).
/// Always strips <c>\\?\</c> extended-length prefixes before handing WorkingDirectory to <c>deno.exe</c>
/// and supports cache invalidation + 5-step diagnostic probing (Deno range, lockstep bundle, HTTP ping,
/// minter endpoint, and isolated <c>yt-dlp</c> CLI plugin probe).
/// </summary>
public sealed class PotSupervisor : IDisposable
{
    public const int DefaultPort = 4416;

    private readonly AppPaths _paths;
    private readonly ToolchainManager _toolchain;
    private readonly ObservabilityService _observability;
    private readonly SettingsService? _settings;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private Process? _serverProcess;
    private object? _jobHandle;

    public PotSupervisor(
        AppPaths paths,
        ToolchainManager toolchain,
        ObservabilityService observability,
        SettingsService? settings = null,
        HttpClient? httpClient = null)
    {
        _paths = paths;
        _toolchain = toolchain;
        _observability = observability;
        _settings = settings;
        _http = httpClient ?? new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = TimeSpan.FromSeconds(4),
        };
    }

    public int Port { get; private set; } = DefaultPort;

    public string BaseUrl => $"http://127.0.0.1:{Port}";

    public string? RunningVersion { get; private set; }

    public int? ProcessId => _serverProcess is { HasExited: false } proc ? proc.Id : null;

    public bool IsReadyAndUsable =>
        _serverProcess is { HasExited: false }
        && !string.IsNullOrWhiteSpace(RunningVersion)
        && _toolchain.IsPotUsable(RunningVersion);

    public async Task<bool> EnsureStartedAsync(int? preferredPort = null, CancellationToken ct = default)
    {
        await _lifecycleLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            DenoValidationResult deno = await _toolchain.ValidateDenoForPotAsync(ct).ConfigureAwait(false);
            if (!deno.Compatible)
            {
                _observability.Log(
                    TraceLogLevel.Warning,
                    "pot",
                    $"POT startup skipped ({deno.StatusCode}): {deno.Detail}");
                StopInternal();
                return false;
            }

            PotBundleInspection bundle = _toolchain.InspectPotBundleInternal(liveServerVersion: null);
            if (!bundle.Compatible || string.IsNullOrWhiteSpace(bundle.Version))
            {
                _observability.Log(
                    TraceLogLevel.Warning,
                    "pot",
                    $"POT startup skipped ({bundle.StatusCode}): {bundle.Detail}");
                StopInternal();
                return false;
            }

            if (preferredPort is > 1024 and < 65536)
            {
                Port = preferredPort.Value;
            }

            if (_serverProcess is { HasExited: false })
            {
                (bool alive, string? pingVer, _) = await QueryPingDetailsAsync(ct).ConfigureAwait(false);
                if (alive && string.Equals(pingVer?.TrimStart('v', 'V'), bundle.Version, StringComparison.OrdinalIgnoreCase))
                {
                    RunningVersion = bundle.Version;
                    return true;
                }
            }

            StopInternal();

            if (preferredPort is null && IsLoopbackPortBusy(Port))
            {
                Port = FindAvailableLoopbackPort();
            }

            string denoExe = _toolchain.GetDenoPath();
            string serverDir = AppPaths.StripExtendedLengthPrefix(_toolchain.GetPotServerDir());
            string denoCacheDir = Path.Combine(AppPaths.StripExtendedLengthPrefix(_paths.DataRoot), "cache", "pot-deno");
            Directory.CreateDirectory(denoCacheDir);

            AppSettings? cfg = _settings?.GetSnapshot();
            ProcessStartInfo psi = PotBundleManager.BuildDenoServerStartInfo(
                denoExe,
                serverDir,
                Port,
                denoCacheDir,
                _paths.TempDir,
                cfg,
                offline: false);

            var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
            proc.OutputDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    _observability.Log(TraceLogLevel.Debug, "pot.stdout", e.Data);
                }
            };
            proc.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrWhiteSpace(e.Data))
                {
                    _observability.Log(TraceLogLevel.Debug, "pot.stderr", e.Data);
                }
            };

            if (!proc.Start())
            {
                proc.Dispose();
                return false;
            }

            proc.BeginOutputReadLine();
            proc.BeginErrorReadLine();
            _serverProcess = proc;

            if (OperatingSystem.IsWindows())
            {
                AttachWindowsJob(proc);
            }

            for (int attempt = 0; attempt < 60; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                if (proc.HasExited)
                {
                    _observability.Log(TraceLogLevel.Error, "pot", $"POT server exited prematurely with code {proc.ExitCode}.");
                    StopInternal();
                    return false;
                }

                (bool ok, string? liveVer, _) = await QueryPingDetailsAsync(ct).ConfigureAwait(false);
                if (ok)
                {
                    string? normalizedLive = liveVer?.Trim().TrimStart('v', 'V');
                    if (!string.Equals(normalizedLive, bundle.Version, StringComparison.OrdinalIgnoreCase))
                    {
                        _observability.Log(
                            TraceLogLevel.Error,
                            "pot",
                            $"POT server /ping version '{normalizedLive}' does not match manifest '{bundle.Version}'.");
                        StopInternal();
                        return false;
                    }

                    RunningVersion = normalizedLive;
                    _observability.Log(TraceLogLevel.Info, "pot", $"POT server v{normalizedLive} listening on {BaseUrl} (pid={proc.Id})");
                    return true;
                }

                await Task.Delay(150, ct).ConfigureAwait(false);
            }

            _observability.Log(TraceLogLevel.Warning, "pot", $"POT server /ping timed out after 9s on {BaseUrl}");
            StopInternal();
            return false;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task<bool> InvalidateCachesAsync(CancellationToken ct = default)
    {
        try
        {
            using HttpResponseMessage resp = await _http.PostAsync($"{BaseUrl}/invalidate_caches", content: null, ct).ConfigureAwait(false);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false;
        }
    }

    public async Task<PotDiagnosticStatus> RunDiagnosticProbeAsync(CancellationToken ct = default)
    {
        List<PotProbeStepRecord> steps = [];

        DenoValidationResult denoCheck = await _toolchain.ValidateDenoForPotAsync(ct).ConfigureAwait(false);
        steps.Add(new PotProbeStepRecord("deno_binary", denoCheck.Compatible, denoCheck.Detail));

        string? pendingVer = _toolchain.PendingPotVersion;
        PotBundleInspection bundleCheck = _toolchain.InspectPotBundleInternal(
            verifyManifestHashes: false,
            liveServerVersion: null);
        steps.Add(new PotProbeStepRecord("pot_bundle", bundleCheck.Compatible, bundleCheck.Detail));

        bool serverUp = false;
        string? pingVersion = null;
        long? uptimeSec = null;

        if (denoCheck.Compatible && bundleCheck.Compatible)
        {
            if (_serverProcess is { HasExited: false })
            {
                (serverUp, pingVersion, uptimeSec) = await QueryPingDetailsAsync(ct).ConfigureAwait(false);
            }

            if (!serverUp)
            {
                await EnsureStartedAsync(Port, ct).ConfigureAwait(false);
                if (_serverProcess is { HasExited: false })
                {
                    (serverUp, pingVersion, uptimeSec) = await QueryPingDetailsAsync(ct).ConfigureAwait(false);
                }
            }
        }

        bool pingVersionMatch = serverUp
            && !string.IsNullOrWhiteSpace(bundleCheck.Version)
            && string.Equals(pingVersion?.TrimStart('v', 'V'), bundleCheck.Version, StringComparison.OrdinalIgnoreCase);

        if (serverUp && !pingVersionMatch)
        {
            RunningVersion = pingVersion;
        }

        string pingDetail = (serverUp, pingVersionMatch) switch
        {
            (true, true) => $"Ready v{pingVersion ?? "unknown"} ({uptimeSec ?? 0}s)",
            (true, false) => $"Version mismatch: server v{pingVersion ?? "unknown"} != manifest v{bundleCheck.Version ?? "unknown"}",
            _ => "No response on /ping",
        };
        steps.Add(new PotProbeStepRecord("http_ping", pingVersionMatch, pingDetail));

        bool minterReachable = false;
        if (pingVersionMatch)
        {
            try
            {
                using HttpResponseMessage minterResp = await _http.GetAsync($"{BaseUrl}/minter_cache", ct).ConfigureAwait(false);
                minterReachable = minterResp.IsSuccessStatusCode;
            }
            catch
            {
                minterReachable = false;
            }
        }

        steps.Add(new PotProbeStepRecord("minter_endpoint", minterReachable, minterReachable ? "HTTP /minter_cache reachable" : "Endpoint unavailable"));

        bool pluginProbeOk = false;
        string pluginProbeCode = ContractCodeCatalog.IpcErrors.PotHealthCheckFailed;
        string pluginProbeDetail = "Skipped (bundle incomplete)";
        if (bundleCheck.Compatible)
        {
            string ytDlpExe = _toolchain.Cores.AnyPath();
            if (!File.Exists(ytDlpExe))
            {
                pluginProbeCode = ContractCodeCatalog.IpcErrors.PotYtDlpMissing;
                pluginProbeDetail = "yt-dlp.exe missing";
            }
            else
            {
                try
                {
                    await _toolchain.RunYtDlpPluginProbeAsync(ytDlpExe, BaseUrl, ct).ConfigureAwait(false);
                    pluginProbeOk = true;
                    pluginProbeDetail = "yt-dlp verified bgutil-ytdlp-pot-provider plugin";
                }
                catch (ToolchainException tex)
                {
                    pluginProbeCode = tex.Code;
                    pluginProbeDetail = $"{tex.Code}: {tex.Message}";
                }
                catch (Exception ex)
                {
                    pluginProbeDetail = ex.Message;
                }
            }
        }

        steps.Add(new PotProbeStepRecord("ytdlp_plugin", pluginProbeOk, pluginProbeDetail));

        string statusCode = ResolveStatusCode(denoCheck, bundleCheck, pingVersionMatch, pluginProbeOk, pluginProbeCode, pendingVer);

        return new PotDiagnosticStatus(
            denoCheck.Compatible,
            pingVersionMatch,
            Port,
            pingVersionMatch ? pingVersion : bundleCheck.Version,
            pingVersionMatch ? uptimeSec : null,
            steps,
            statusCode,
            pendingVer);
    }

    public void Stop()
    {
        _lifecycleLock.Wait();
        try
        {
            StopInternal();
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task<(bool Ok, string? Version, long? UptimeSec)> QueryPingDetailsAsync(CancellationToken ct)
    {
        try
        {
            using HttpResponseMessage resp = await _http.GetAsync($"{BaseUrl}/ping", ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return (false, null, null);
            }

            using JsonDocument doc = await JsonDocument.ParseAsync(
                await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
                cancellationToken: ct).ConfigureAwait(false);
            string? ver = doc.RootElement.TryGetProperty("version", out JsonElement vEl) ? vEl.GetString() : null;
            long? up = doc.RootElement.TryGetProperty("server_uptime", out JsonElement uEl) && uEl.TryGetDouble(out double d)
                ? (long)Math.Round(d)
                : null;
            return (true, ver, up);
        }
        catch
        {
            return (false, null, null);
        }
    }

    private static string ResolveStatusCode(
        DenoValidationResult deno,
        PotBundleInspection bundle,
        bool pingVersionMatch,
        bool pluginProbeOk,
        string pluginProbeCode,
        string? pendingVersion)
    {
        if (!string.IsNullOrWhiteSpace(pendingVersion))
        {
            return "pot_pending_apply";
        }

        if (!deno.Compatible)
        {
            return deno.StatusCode;
        }

        if (!bundle.Compatible)
        {
            return bundle.StatusCode;
        }

        if (!pluginProbeOk)
        {
            return pluginProbeCode;
        }

        if (!pingVersionMatch)
        {
            return "pot_server_stopped";
        }

        return "pot_healthy";
    }

    private static bool IsLoopbackPortBusy(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return false;
        }
        catch (SocketException)
        {
            return true;
        }
    }

    private static int FindAvailableLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    [SupportedOSPlatform("windows")]
    private void AttachWindowsJob(Process proc)
    {
        try
        {
            var job = Win32JobObject.CreateKillOnCloseJob();
            Win32JobObject.TryAssign(job, proc.Handle);
            (_jobHandle as IDisposable)?.Dispose();
            _jobHandle = job;
        }
        catch
        {
            // Non-fatal fallback; StopInternal kills process tree directly.
        }
    }

    private void StopInternal()
    {
        RunningVersion = null;
        if (_serverProcess is not null)
        {
            ManagedProcessRunner.TryKillProcessTree(_serverProcess);
            _serverProcess.Dispose();
            _serverProcess = null;
        }

        (_jobHandle as IDisposable)?.Dispose();
        _jobHandle = null;
    }

    public void Dispose()
    {
        Stop();
        _lifecycleLock.Dispose();
        _http.Dispose();
    }
}
