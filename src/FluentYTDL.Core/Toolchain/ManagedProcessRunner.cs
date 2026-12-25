using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using FluentYTDL.Core.Runtime;
using Microsoft.Win32.SafeHandles;

namespace FluentYTDL.Core.Toolchain;

public sealed record ProcessRunResult(int ExitCode, bool Cancelled, IReadOnlyList<string> OutputLines);

/// <summary>
/// Launches external CLI binaries inside an isolated Windows Job Object
/// (<c>JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE</c>) with locked <c>TEMP/TMP/DENO_DIR</c>,
/// streaming both <c>\r</c> progress updates and <c>\n</c> diagnostic lines cleanly without deadlocks.
/// </summary>
public static class ManagedProcessRunner
{
    public static async Task<ProcessRunResult> RunStreamingAsync(
        string executablePath,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        AppPaths paths,
        Action<string>? onLineReceived = null,
        Action<Process>? onProcessStarted = null,
        CancellationToken ct = default,
        Action<ManagedProcessController>? onControllerCreated = null)
    {
        if (!File.Exists(executablePath))
        {
            throw new FileNotFoundException($"Executable not found: {executablePath}", executablePath);
        }

        string safeWorkingDir = AppPaths.StripExtendedLengthPrefix(workingDirectory);
        Directory.CreateDirectory(safeWorkingDir);

        var psi = new ProcessStartInfo
        {
            FileName = executablePath,
            WorkingDirectory = safeWorkingDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (string arg in arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        foreach (KeyValuePair<string, string> kv in paths.BuildIsolatedChildEnvironment())
        {
            psi.Environment[kv.Key] = kv.Value;
        }

        using SafeWaitHandle? jobHandle = OperatingSystem.IsWindows()
            ? Win32JobObject.CreateKillOnCloseJob()
            : null;

        using var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException($"Failed to start process: {executablePath}");
        }

        if (OperatingSystem.IsWindows() && jobHandle is not null)
        {
            Win32JobObject.TryAssign(jobHandle, process.Handle);
        }

        var controller = new ManagedProcessController(process, jobHandle);
        onProcessStarted?.Invoke(process);
        onControllerCreated?.Invoke(controller);

        List<string> collectedLines = [];
        Lock listLock = new();

        void EmitLine(string line)
        {
            lock (listLock)
            {
                collectedLines.Add(line);
            }

            onLineReceived?.Invoke(line);
        }

        using CancellationTokenRegistration cancelReg = ct.Register(() =>
        {
            TryKillProcessTree(process);
        });

        Task stdoutTask = PumpStreamLinesAsync(process.StandardOutput, EmitLine);
        Task stderrTask = PumpStreamLinesAsync(process.StandardError, EmitLine);

        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            controller.KillTree();
            await WaitAllIgnoreAsync(stdoutTask, stderrTask).ConfigureAwait(false);
            controller.MarkExited();
            return new ProcessRunResult(-1, Cancelled: true, collectedLines);
        }

        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        controller.MarkExited();
        if (ct.IsCancellationRequested)
        {
            return new ProcessRunResult(-1, Cancelled: true, collectedLines);
        }

        return new ProcessRunResult(process.ExitCode, Cancelled: false, collectedLines);
    }

    public static void TryKillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
            // Ignore race if process already exited.
        }
    }

    [SupportedOSPlatform("windows")]
    public static bool TrySuspendProcess(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return false;
            }

            uint selfPid = unchecked((uint)Environment.ProcessId);
            uint rootPid = unchecked((uint)process.Id);
            List<uint> pids = CollectCandidateProcessIds(process, rootPid, jobHandle: null, selfPid);
            int suspended = 0;
            foreach (uint pid in pids)
            {
                if (TrySuspendSinglePid(pid))
                {
                    suspended++;
                }
            }

            return suspended > 0;
        }
        catch
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    public static bool TryResumeProcess(Process process)
    {
        try
        {
            if (process.HasExited)
            {
                return false;
            }

            uint selfPid = unchecked((uint)Environment.ProcessId);
            uint rootPid = unchecked((uint)process.Id);
            List<uint> pids = CollectCandidateProcessIds(process, rootPid, jobHandle: null, selfPid);
            int resumed = 0;
            foreach (uint pid in pids)
            {
                if (TryResumeSinglePid(pid))
                {
                    resumed++;
                }
            }

            return resumed > 0;
        }
        catch
        {
            return false;
        }
    }

    internal static List<uint> CollectCandidateProcessIds(
        Process rootProcess,
        uint rootPid,
        SafeWaitHandle? jobHandle,
        uint selfPid)
    {
        List<uint> ordered = [];
        HashSet<uint> seen = [];
        HashSet<uint> jobVerifiedPids = [];

        void AddIfValid(uint pid)
        {
            if (pid != 0 && pid != selfPid && seen.Add(pid))
            {
                ordered.Add(pid);
            }
        }

        AddIfValid(rootPid);

        if (OperatingSystem.IsWindows() && jobHandle is not null && Win32JobObject.TryQueryProcessIds(jobHandle, out uint[] jobPids))
        {
            foreach (uint pid in jobPids)
            {
                if (pid != 0 && pid != selfPid)
                {
                    jobVerifiedPids.Add(pid);
                    AddIfValid(pid);
                }
            }
        }

        if (OperatingSystem.IsWindows())
        {
            long rootCreateTime = TryGetProcessCreationTime(rootProcess);
            Dictionary<uint, List<uint>> childrenMap = BuildProcessTreeSnapshot();
            Queue<uint> bfs = new();
            foreach (uint seed in ordered.ToArray())
            {
                bfs.Enqueue(seed);
            }

            HashSet<uint> bfsVisited = [.. ordered];
            while (bfs.Count > 0)
            {
                uint current = bfs.Dequeue();
                if (!childrenMap.TryGetValue(current, out List<uint>? children))
                {
                    continue;
                }

                foreach (uint childPid in children)
                {
                    if (childPid == 0 || childPid == selfPid || !bfsVisited.Add(childPid))
                    {
                        continue;
                    }

                    if (!jobVerifiedPids.Contains(childPid) && rootCreateTime > 0)
                    {
                        long childCreateTime = TryGetProcessCreationTimeByPid(childPid);
                        if (childCreateTime > 0 && childCreateTime < rootCreateTime)
                        {
                            continue;
                        }
                    }

                    AddIfValid(childPid);
                    bfs.Enqueue(childPid);
                }
            }
        }

        return ordered;
    }

    [SupportedOSPlatform("windows")]
    internal static bool TrySuspendSinglePid(uint pid)
    {
        nint handle = OpenProcess(ProcessSuspendResume, bInheritHandle: false, pid);
        if (handle == 0)
        {
            return false;
        }

        try
        {
            return NtSuspendProcess(handle) >= 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [SupportedOSPlatform("windows")]
    internal static bool TryResumeSinglePid(uint pid)
    {
        nint handle = OpenProcess(ProcessSuspendResume, bInheritHandle: false, pid);
        if (handle == 0)
        {
            return false;
        }

        try
        {
            return NtResumeProcess(handle) >= 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [SupportedOSPlatform("windows")]
    private static Dictionary<uint, List<uint>> BuildProcessTreeSnapshot()
    {
        Dictionary<uint, List<uint>> children = [];
        nint snapshot = CreateToolhelp32Snapshot(Th32csSnapProcess, 0);
        if (snapshot == 0 || snapshot == new nint(-1))
        {
            return children;
        }

        try
        {
            var entry = new ProcessEntry32W
            {
                dwSize = (uint)Marshal.SizeOf<ProcessEntry32W>(),
                szExeFile = string.Empty,
            };

            if (!Process32FirstW(snapshot, ref entry))
            {
                return children;
            }

            do
            {
                if (entry.th32ProcessID != 0 && entry.th32ProcessID != entry.th32ParentProcessID)
                {
                    if (!children.TryGetValue(entry.th32ParentProcessID, out List<uint>? list))
                    {
                        list = [];
                        children[entry.th32ParentProcessID] = list;
                    }

                    list.Add(entry.th32ProcessID);
                }
            }
            while (Process32NextW(snapshot, ref entry));
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return children;
    }

    [SupportedOSPlatform("windows")]
    private static long TryGetProcessCreationTime(Process process)
    {
        try
        {
            return GetProcessTimes(process.Handle, out long created, out _, out _, out _) ? created : 0;
        }
        catch
        {
            return 0;
        }
    }

    [SupportedOSPlatform("windows")]
    private static long TryGetProcessCreationTimeByPid(uint pid)
    {
        nint handle = OpenProcess(ProcessQueryLimitedInformation, bInheritHandle: false, pid);
        if (handle == 0)
        {
            return 0;
        }

        try
        {
            return GetProcessTimes(handle, out long created, out _, out _, out _) ? created : 0;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    private static async Task PumpStreamLinesAsync(StreamReader reader, Action<string> emitLine)
    {
        char[] buffer = new char[4096];
        var sb = new StringBuilder();
        bool lastWasCr = false;

        while (true)
        {
            int read;
            try
            {
                read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length)).ConfigureAwait(false);
            }
            catch
            {
                break;
            }

            if (read <= 0)
            {
                break;
            }

            for (int i = 0; i < read; i++)
            {
                char ch = buffer[i];
                if (ch == '\r')
                {
                    if (sb.Length > 0)
                    {
                        emitLine(sb.ToString());
                        sb.Clear();
                    }

                    lastWasCr = true;
                    continue;
                }

                if (ch == '\n')
                {
                    if (!lastWasCr || sb.Length > 0)
                    {
                        emitLine(sb.ToString());
                        sb.Clear();
                    }

                    lastWasCr = false;
                    continue;
                }

                lastWasCr = false;
                sb.Append(ch);
            }
        }

        if (sb.Length > 0)
        {
            emitLine(sb.ToString());
        }
    }

    private static async Task WaitAllIgnoreAsync(params Task[] tasks)
    {
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
            // Swallow cancellation/stream teardown exceptions.
        }
    }

    private const uint Th32csSnapProcess = 0x00000002;
    private const uint ProcessSuspendResume = 0x0800;
    private const uint ProcessQueryLimitedInformation = 0x1000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public nuint th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(nint hSnapshot, ref ProcessEntry32W lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(
        nint hProcess,
        out long lpCreationTime,
        out long lpExitTime,
        out long lpKernelTime,
        out long lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(nint hObject);

    [DllImport("ntdll.dll")]
    private static extern int NtSuspendProcess(nint processHandle);

    [DllImport("ntdll.dll")]
    private static extern int NtResumeProcess(nint processHandle);
}

/// <summary>
/// Thread-safe handle to a running external process tree that tracks suspended descendant PIDs
/// across PyInstaller/ffmpeg sub-processes so suspend/resume counts stay balanced.
/// </summary>
public sealed class ManagedProcessController
{
    private readonly Process _rootProcess;
    private readonly SafeWaitHandle? _jobHandle;
    private readonly Lock _stateLock = new();
    private readonly HashSet<uint> _suspendedPids = [];
    private bool _exited;

    internal ManagedProcessController(Process rootProcess, SafeWaitHandle? jobHandle)
    {
        _rootProcess = rootProcess;
        _jobHandle = jobHandle;
    }

    public Process Process => _rootProcess;

    [SupportedOSPlatform("windows")]
    public bool TrySuspend()
    {
        lock (_stateLock)
        {
            if (_exited)
            {
                return false;
            }

            try
            {
                if (_rootProcess.HasExited)
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }

            uint selfPid = unchecked((uint)Environment.ProcessId);
            uint rootPid = unchecked((uint)_rootProcess.Id);

            // Two passes catch children spawned mid-traversal before the root was frozen.
            for (int pass = 0; pass < 2; pass++)
            {
                List<uint> candidatePids = ManagedProcessRunner.CollectCandidateProcessIds(
                    _rootProcess,
                    rootPid,
                    _jobHandle,
                    selfPid);
                foreach (uint pid in candidatePids)
                {
                    if (_suspendedPids.Contains(pid))
                    {
                        continue;
                    }

                    if (ManagedProcessRunner.TrySuspendSinglePid(pid))
                    {
                        _suspendedPids.Add(pid);
                    }
                }
            }

            return _suspendedPids.Count > 0;
        }
    }

    [SupportedOSPlatform("windows")]
    public bool TryResume()
    {
        lock (_stateLock)
        {
            if (_exited || _suspendedPids.Count == 0)
            {
                _suspendedPids.Clear();
                return false;
            }

            try
            {
                if (_rootProcess.HasExited)
                {
                    _suspendedPids.Clear();
                    return false;
                }
            }
            catch
            {
                _suspendedPids.Clear();
                return false;
            }

            uint[] toResume = [.. _suspendedPids];
            _suspendedPids.Clear();
            int resumedCount = 0;
            foreach (uint pid in toResume)
            {
                if (ManagedProcessRunner.TryResumeSinglePid(pid))
                {
                    resumedCount++;
                }
            }

            return resumedCount > 0;
        }
    }

    public void KillTree()
    {
        lock (_stateLock)
        {
            _suspendedPids.Clear();
            if (_exited)
            {
                return;
            }

            ManagedProcessRunner.TryKillProcessTree(_rootProcess);
        }
    }

    internal void MarkExited()
    {
        lock (_stateLock)
        {
            _exited = true;
            _suspendedPids.Clear();
        }
    }
}
