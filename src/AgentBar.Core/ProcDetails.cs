using System.Runtime.InteropServices;
using System.Text;

namespace AgentBar;

/// Path and command line of one process. The command line is for matching agents in memory only:
/// never store or log it; show it only through <see cref="Secrets.Mask"/>.
/// <param name="AccessDenied">The process exists but would not tell us (another user, a protected process).</param>
public sealed record ProcDetail(string? Path, string? CommandLine, bool AccessDenied);

public static class ProcDetails
{
    const uint ProcessQueryLimitedInformation = 0x1000;
    const int ProcessCommandLineInformation = 60;   // Windows 8.1+, no PEB read
    const int ErrorAccessDenied = 5;
    const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    const int StatusBufferTooSmall = unchecked((int)0xC0000023);
    const int StatusBufferOverflow = unchecked((int)0x80000005);
    const int StatusAccessDenied = unchecked((int)0xC0000022);

    /// Null when the process is gone or its PID now belongs to a different process.
    public static ProcDetail? Read(ProcId id) => PlatformBackend.Current.ReadProcessDetails(id);

    internal static ProcDetail? WindowsRead(ProcId id)
    {
        var h = OpenProcess(ProcessQueryLimitedInformation, false, id.Pid);
        if (h == IntPtr.Zero)
            return Marshal.GetLastWin32Error() == ErrorAccessDenied ? new ProcDetail(null, null, true) : null;
        try
        {
            // the handle pins the process: if its creation time matches now, everything read below is about it.
            // An exited process stays openable while anyone holds a handle to it; its exit time is then set.
            if (!GetProcessTimes(h, out var created, out var exited, out _, out _) || created != id.CreateTime || exited != 0)
                return null;
            var path = ImagePath(h);
            var (cmd, denied) = CommandLine(h);
            return new ProcDetail(path, cmd, denied || path == null && cmd == null);
        }
        finally
        {
            CloseHandle(h);
        }
    }

    static string? ImagePath(IntPtr h)
    {
        var sb = new StringBuilder(1024);
        var size = sb.Capacity;
        return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
    }

    static (string? Text, bool Denied) CommandLine(IntPtr h)
    {
        var size = 1024;
        while (true)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var status = NtQueryInformationProcess(h, ProcessCommandLineInformation, buf, size, out var needed);
                if (status is StatusInfoLengthMismatch or StatusBufferTooSmall or StatusBufferOverflow
                    && needed > size && needed < (1 << 20))
                {
                    size = needed;
                    continue;
                }
                if (status < 0) return (null, status == StatusAccessDenied);
                // the result is a UNICODE_STRING whose buffer points into our own allocation
                var length = Marshal.ReadInt16(buf, 0) & 0xFFFF;
                var text = Marshal.ReadIntPtr(buf, 8);
                return (length > 0 && text != IntPtr.Zero ? Marshal.PtrToStringUni(text, length / 2) : "", false);
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
    }

    [DllImport("kernel32", SetLastError = true)]
    static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32", SetLastError = true)]
    static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32", SetLastError = true)]
    static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder name, ref int size);

    [DllImport("ntdll")]
    static extern int NtQueryInformationProcess(IntPtr h, int infoClass, IntPtr info, int length, out int returnLength);
}
