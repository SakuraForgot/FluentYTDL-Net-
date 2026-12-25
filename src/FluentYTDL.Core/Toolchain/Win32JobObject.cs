using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace FluentYTDL.Core.Toolchain;

/// <summary>
/// Shared Windows Job Object wrapper ensuring all child process trees (<c>yt-dlp</c>, <c>ffmpeg</c>,
/// <c>deno</c>, <c>AtomicParsley</c>, POT server) are terminated cleanly on handle close or parent crash.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class Win32JobObject
{
    private const uint JobObjectBasicProcessIdList = 3;
    private const uint JobObjectExtendedLimitInformation = 9;
    private const uint JobObjectLimitKillOnJobClose = 0x00002000;
    private const int ErrorMoreData = 234;

    public static SafeWaitHandle CreateKillOnCloseJob()
    {
        SafeWaitHandle handle = CreateJobObjectW(0, null);
        if (handle.IsInvalid)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "CreateJobObjectW failed");
        }

        var info = new JobObjectExtendedLimitInformationStruct
        {
            BasicLimitInformation = new JobObjectBasicLimitInformationStruct
            {
                LimitFlags = JobObjectLimitKillOnJobClose,
            },
        };

        int cb = Marshal.SizeOf<JobObjectExtendedLimitInformationStruct>();
        if (!SetInformationJobObject(handle, JobObjectExtendedLimitInformation, ref info, cb))
        {
            int err = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(err, "SetInformationJobObject failed");
        }

        return handle;
    }

    public static bool TryAssign(SafeWaitHandle job, nint processHandle) =>
        AssignProcessToJobObject(job, processHandle);

    public static bool TryQueryProcessIds(SafeWaitHandle job, out uint[] processIds)
    {
        processIds = [];
        try
        {
            if (job.IsInvalid || job.IsClosed)
            {
                return false;
            }

            int capacity = 32;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                int bufSize = 8 + capacity * nint.Size;
                nint buffer = Marshal.AllocHGlobal(bufSize);
                try
                {
                    if (QueryInformationJobObject(job, JobObjectBasicProcessIdList, buffer, bufSize, out _))
                    {
                        int count = Math.Clamp(Marshal.ReadInt32(buffer, 4), 0, capacity);
                        if (count == 0)
                        {
                            processIds = [];
                            return true;
                        }

                        uint[] pids = new uint[count];
                        for (int i = 0; i < count; i++)
                        {
                            nint rawPid = Marshal.ReadIntPtr(buffer, 8 + i * nint.Size);
                            pids[i] = unchecked((uint)rawPid.ToInt64());
                        }

                        processIds = pids;
                        return true;
                    }

                    int err = Marshal.GetLastWin32Error();
                    if (err == ErrorMoreData)
                    {
                        int assigned = Marshal.ReadInt32(buffer, 0);
                        capacity = Math.Max(capacity * 2, assigned + 8);
                        continue;
                    }

                    return false;
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }

            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformationStruct
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize;
        public nuint MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCountersStruct
    {
        public ulong ReadOperationCount;
        public ulong WriteOperationCount;
        public ulong OtherOperationCount;
        public ulong ReadTransferCount;
        public ulong WriteTransferCount;
        public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformationStruct
    {
        public JobObjectBasicLimitInformationStruct BasicLimitInformation;
        public IoCountersStruct IoInfo;
        public nuint ProcessMemoryLimit;
        public nuint JobMemoryLimit;
        public nuint PeakProcessMemoryUsed;
        public nuint PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeWaitHandle CreateJobObjectW(nint lpJobAttributes, string? lpName);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetInformationJobObject(
        SafeWaitHandle hJob,
        uint jobObjectInfoClass,
        ref JobObjectExtendedLimitInformationStruct lpJobObjectInfo,
        int cbJobObjectInfoLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AssignProcessToJobObject(SafeWaitHandle hJob, nint hProcess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(
        SafeWaitHandle hJob,
        uint jobObjectInfoClass,
        nint lpJobObjectInfo,
        int cbJobObjectInfoLength,
        out int lpReturnLength);
}
