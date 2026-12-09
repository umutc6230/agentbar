using System.Runtime.InteropServices;

namespace AgentBar;

/// A process is identified by its PID and its creation time: Windows reuses PIDs, never both together.
public readonly record struct ProcId(int Pid, long CreateTime);

/// One process from a snapshot. Times are FILETIME (100 ns since 1601, UTC); sizes are bytes.
/// <param name="CpuTime">User + kernel time, 100 ns units.</param>
/// <param name="PrivateBytes">Private committed memory (Task Manager "commit size"), not physical RAM.</param>
public sealed record ProcInfo(
    int Pid, int ParentPid, long CreateTime, string Image, int SessionId, int Threads,
    long CpuTime, long WorkingSet, long PrivateBytes)
{
    public ProcId Id => new(Pid, CreateTime);

    /// Windows never re-parents an orphan: its ParentPid may now belong to a newer process.
    /// A real parent was created before the child.
    public bool IsParentOf(ProcInfo child) =>
        child.Pid != Pid && child.ParentPid == Pid && CreateTime <= child.CreateTime;
}

public static class Processes
{
    const int SystemProcessInformation = 5;
    const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    // SYSTEM_PROCESS_INFORMATION field offsets, 64-bit layout (winternl.h / ntexapi.h)
    const int OffNext = 0x00, OffThreads = 0x04, OffCreateTime = 0x20, OffUserTime = 0x28, OffKernelTime = 0x30,
        OffImageLength = 0x38, OffImageBuffer = 0x40, OffPid = 0x50, OffParentPid = 0x58, OffSessionId = 0x64,
        OffWorkingSet = 0x90, OffPrivate = 0xC8;

    static int bufferSize = 1 << 20;   // grows to fit, kept for the next call

    /// Every process on the system in one call, without opening a single process handle.
    public static List<ProcInfo> Snapshot() => PlatformBackend.Current.SnapshotProcesses();

    internal static List<ProcInfo> WindowsSnapshot()
    {
        if (!Environment.Is64BitProcess) throw new PlatformNotSupportedException("AgentBar needs a 64-bit process.");
        while (true)
        {
            var size = bufferSize;
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQuerySystemInformation(SystemProcessInformation, buf, size, out var needed);
                if (status == StatusInfoLengthMismatch)
                {
                    // processes can start between the two calls: leave room for them
                    bufferSize = Math.Max(needed, size) + (64 << 10);
                    continue;
                }
                if (status < 0) throw new InvalidOperationException($"NtQuerySystemInformation failed: 0x{status:X8}");
                return Parse(buf);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
    }

    static List<ProcInfo> Parse(IntPtr buf)
    {
        var list = new List<ProcInfo>(512);
        var p = buf;
        while (true)
        {
            var pid = (int)Marshal.ReadInt64(p, OffPid);
            var nameLength = Marshal.ReadInt16(p, OffImageLength) & 0xFFFF;   // bytes, not chars
            var namePtr = Marshal.ReadIntPtr(p, OffImageBuffer);
            var image = nameLength > 0 && namePtr != IntPtr.Zero
                ? Marshal.PtrToStringUni(namePtr, nameLength / 2)
                : pid == 0 ? "System Idle Process" : "";
            list.Add(new ProcInfo(
                Pid: pid,
                ParentPid: (int)Marshal.ReadInt64(p, OffParentPid),
                CreateTime: Marshal.ReadInt64(p, OffCreateTime),
                Image: image,
                SessionId: Marshal.ReadInt32(p, OffSessionId),
                Threads: Marshal.ReadInt32(p, OffThreads),
                CpuTime: Marshal.ReadInt64(p, OffUserTime) + Marshal.ReadInt64(p, OffKernelTime),
                WorkingSet: Marshal.ReadInt64(p, OffWorkingSet),
                PrivateBytes: Marshal.ReadInt64(p, OffPrivate)));
            var next = Marshal.ReadInt32(p, OffNext);
            if (next == 0) return list;
            p += next;
        }
    }

    [DllImport("ntdll")]
    static extern int NtQuerySystemInformation(int infoClass, IntPtr info, int length, out int returnLength);
}
