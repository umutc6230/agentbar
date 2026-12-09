using System.Net;
using System.Runtime.InteropServices;

namespace AgentBar;

public enum Proto { Tcp, Udp }

public enum TcpState
{
    Closed = 1, Listen, SynSent, SynReceived, Established, FinWait1, FinWait2, CloseWait, Closing, LastAck,
    TimeWait, DeleteTcb,
}

/// Loopback: this machine only. Any: every interface (0.0.0.0 / ::). Lan: one specific address. None of these
/// says whether a firewall lets anything in.
public enum AddressClass { Loopback, Any, Lan }

/// A TCP or UDP endpoint and the process that owns it. UDP has no remote side and no state.
public sealed record Endpoint(Proto Proto, IPAddress Local, int LocalPort, IPAddress? Remote, int RemotePort, TcpState? State, int Pid)
{
    public bool IsListener => Proto == Proto.Tcp && State == TcpState.Listen;
    public AddressClass Class => Ports.Classify(Local);
}

public static class Ports
{
    const int AfInet = 2, AfInet6 = 23;
    const int TcpTableOwnerPidAll = 5, UdpTableOwnerPid = 1;
    const int ErrorInsufficientBuffer = 122;

    public static AddressClass Classify(IPAddress a) =>
        IPAddress.IsLoopback(a) ? AddressClass.Loopback
        : a.Equals(IPAddress.Any) || a.Equals(IPAddress.IPv6Any) ? AddressClass.Any
        : AddressClass.Lan;

    /// Browser URL for a local listening TCP port, or null if out of range.
    public static string? LocalUrl(int port) => port is >= 1 and <= 65535 ? $"http://localhost:{port}" : null;

    /// Every TCP and UDP endpoint, IPv4 and IPv6, with its owning PID.
    public static List<Endpoint> Snapshot() => PlatformBackend.Current.SnapshotPorts();

    internal static List<Endpoint> WindowsSnapshot()
    {
        var list = new List<Endpoint>(256);
        Read(true, AfInet, list);
        Read(true, AfInet6, list);
        Read(false, AfInet, list);
        Read(false, AfInet6, list);
        return list;
    }

    /// Ports in these tables are in network byte order in the low 16 bits.
    internal static int Port(uint raw) => (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));

    static void Read(bool tcp, int af, List<Endpoint> into)
    {
        var size = 16 << 10;
        while (true)
        {
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                var err = tcp
                    ? GetExtendedTcpTable(buf, ref size, false, af, TcpTableOwnerPidAll, 0)
                    : GetExtendedUdpTable(buf, ref size, false, af, UdpTableOwnerPid, 0);
                if (err == ErrorInsufficientBuffer)
                {
                    size += 4 << 10;   // connections can open between the two calls
                    continue;
                }
                if (err != 0) throw new InvalidOperationException($"Get{(tcp ? "Tcp" : "Udp")}Table failed: {err}");
                Parse(buf, tcp, af == AfInet6, into);
                return;
            }
            finally
            {
                Marshal.FreeHGlobal(buf);
            }
        }
    }

    // MIB_TCPROW_OWNER_PID 24 bytes, MIB_TCP6ROW_OWNER_PID 56, MIB_UDPROW_OWNER_PID 12, MIB_UDP6ROW_OWNER_PID 28
    static void Parse(IntPtr buf, bool tcp, bool v6, List<Endpoint> into)
    {
        var n = Marshal.ReadInt32(buf);
        var rowSize = (tcp, v6) switch { (true, false) => 24, (true, true) => 56, (false, false) => 12, _ => 28 };
        for (var i = 0; i < n; i++)
        {
            var r = buf + 4 + i * rowSize;
            uint U(int off) => (uint)Marshal.ReadInt32(r, off);
            IPAddress V6(int off, int scopeOff)
            {
                var bytes = new byte[16];
                Marshal.Copy(r + off, bytes, 0, 16);
                return new IPAddress(bytes, U(scopeOff));
            }
            into.Add((tcp, v6) switch
            {
                (true, false) => new Endpoint(Proto.Tcp, new IPAddress(U(4)), Port(U(8)), new IPAddress(U(12)), Port(U(16)),
                    (TcpState)U(0), (int)U(20)),
                (true, true) => new Endpoint(Proto.Tcp, V6(0, 16), Port(U(20)), V6(24, 40), Port(U(44)),
                    (TcpState)U(48), (int)U(52)),
                (false, false) => new Endpoint(Proto.Udp, new IPAddress(U(0)), Port(U(4)), null, 0, null, (int)U(8)),
                _ => new Endpoint(Proto.Udp, V6(0, 16), Port(U(20)), null, 0, null, (int)U(24)),
            });
        }
    }

    [DllImport("iphlpapi")]
    static extern int GetExtendedTcpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);

    [DllImport("iphlpapi")]
    static extern int GetExtendedUdpTable(IntPtr table, ref int size, bool order, int af, int tableClass, uint reserved);
}
