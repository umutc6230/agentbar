using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;

namespace AgentBar;

public sealed class MacOsPlatformBackend : IPlatformBackend
{
    const int SigTerm = 15;
    const int SigKill = 9;

    static readonly HashSet<string> ProtectedImages = new(StringComparer.OrdinalIgnoreCase)
    {
        "launchd", "kernel_task", "windowserver", "loginwindow", "finder", "dock",
        "systemuiserver", "controlcenter", "notificationcenter", "mds", "mds_stores",
        "coreaudiod", "bluetoothd", "configd", "opendirectoryd", "usereventagent",
        "sshd", "cfprefsd", "distnoted", "trustd", "securityd",
    };

    public string Name => "macOS";

    public string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "AgentBar");

    public string ConfigDirectory => DataDirectory;

    public bool IsProtectedSystemImage(string image) => ProtectedImages.Contains(image);

    public List<ProcInfo> SnapshotProcesses()
    {
        var output = RunTool("/bin/ps", "-axo pid=,ppid=,rss=,time=,lstart=,comm=");
        return output == null ? [] : ParsePsSnapshot(output);
    }

    public ProcDetail? ReadProcessDetails(ProcId id)
    {
        var output = RunTool("/bin/ps", $"-p {id.Pid} -o lstart=,args=");
        if (string.IsNullOrWhiteSpace(output)) return null;
        // ps prints the arguments only: the kernel knows the real path (spaces, a bare "claude" started through a link)
        return ParsePsDetail(output, id.CreateTime) is { } d ? d with { Path = ExecutablePath(id.Pid) ?? d.Path } : null;
    }

    static string? ExecutablePath(int pid)
    {
        try
        {
            var buf = new byte[4096];   // PROC_PIDPATHINFO_MAXSIZE
            var n = proc_pidpath(pid, buf, (uint)buf.Length);
            return n > 0 ? System.Text.Encoding.UTF8.GetString(buf, 0, n) : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }

    public List<Endpoint> SnapshotPorts()
    {
        var output = RunTool("/usr/sbin/lsof", "-i -n -P -F pPtTn");
        return output == null ? [] : ParseLsofPorts(output);
    }

    public SystemMemory ReadSystemMemory()
    {
        var totalStr = RunTool("/usr/sbin/sysctl", "-n hw.memsize");
        var vmStat = RunTool("/usr/bin/vm_stat", "");
        long.TryParse(totalStr?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var total);
        return ParseVmStat(total, vmStat ?? "");
    }

    public bool IsElevated(ProcId id)
    {
        var uid = RunTool("/bin/ps", $"-p {id.Pid} -o uid=")?.Trim();
        return uid == "0";
    }

    /// SIGTERM to the target only: a well-behaved CLI stops its own children.
    public bool RequestGentleClose(ProcId target, IReadOnlyList<ProcId> tree, string? helperExe = null)
    {
        if (ReadProcessDetails(target) == null) return false;
        return kill(target.Pid, SigTerm) == 0;
    }

    public bool OwnedByOtherUser(ProcId id) =>
        uint.TryParse(RunTool("/bin/ps", $"-p {id.Pid} -o ruid=")?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var uid) && uid != getuid();

    public bool ForceTerminate(ProcId id)
    {
        if (ReadProcessDetails(id) == null) return false;
        return kill(id.Pid, SigKill) == 0;
    }

    static string? RunTool(string fileName, string arguments)
    {
        try
        {
            using var p = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                }
            };
            // English month and day names in lstart, whatever the user's language; UTF-8 names stay readable
            p.StartInfo.Environment.Remove("LC_ALL");
            p.StartInfo.Environment["LC_TIME"] = "C";
            p.Start();
            p.ErrorDataReceived += (_, _) => { };
            p.BeginErrorReadLine();   // a full, unread stderr pipe would block the tool
            var stdout = p.StandardOutput.ReadToEndAsync();
            if (!stdout.Wait(4000) || !p.WaitForExit(1000))
            {
                try { p.Kill(); } catch { }
                return null;
            }
            return stdout.Result;
        }
        catch
        {
            return null;
        }
    }

    internal static List<ProcInfo> ParsePsSnapshot(string output)
    {
        var list = new List<ProcInfo>(256);
        foreach (var raw in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            // Format: PID PPID RSS TIME Day Mon DD HH:MM:SS YYYY COMM...
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 10) continue;
            if (!int.TryParse(tokens[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)) continue;
            if (!int.TryParse(tokens[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ppid)) continue;
            if (!long.TryParse(tokens[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rssKb)) continue;

            var cpuTicks = ParsePsTime(tokens[3]);
            var lstart = $"{tokens[4]} {tokens[5]} {tokens[6]} {tokens[7]} {tokens[8]}";
            var createTime = ParseLstart(lstart);
            var commPath = string.Join(' ', tokens.Skip(9));
            var image = Path.GetFileName(commPath);
            if (string.IsNullOrWhiteSpace(image)) image = commPath;
            var memBytes = Math.Max(0, rssKb) * 1024L;

            list.Add(new ProcInfo(pid, ppid, createTime, image, 0, 1, cpuTicks, memBytes, memBytes));
        }
        return list;
    }

    internal static ProcDetail? ParsePsDetail(string output, long expectedCreateTime)
    {
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(line)) return null;
        var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length < 6) return null;

        var lstart = $"{tokens[0]} {tokens[1]} {tokens[2]} {tokens[3]} {tokens[4]}";
        var createTime = ParseLstart(lstart);
        if (createTime == 0 || createTime != expectedCreateTime) return null;   // unreadable start time: identity unknown

        var args = string.Join(' ', tokens.Skip(5));
        var exe = tokens[5];
        return new ProcDetail(exe, args, false);
    }

    internal static long ParsePsTime(string time)
    {
        // Formats: "0:01.23", "12:34.56", "1-02:03:04"
        long days = 0;
        var rest = time;
        var dash = rest.IndexOf('-');
        if (dash > 0)
        {
            long.TryParse(rest[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out days);
            rest = rest[(dash + 1)..];
        }
        var parts = rest.Split(':');
        double totalSeconds = days * 86400.0;
        if (parts.Length == 2)
        {
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var m);
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s);
            totalSeconds += m * 60 + s;
        }
        else if (parts.Length == 3)
        {
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var h);
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var m);
            double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s);
            totalSeconds += h * 3600 + m * 60 + s;
        }
        return (long)(totalSeconds * 10_000_000.0);
    }

    internal static long ParseLstart(string lstart)
    {
        // Example: "Wed Dec  9 08:55:18 2026"
        string[] formats = ["ddd MMM d HH:mm:ss yyyy", "ddd MMM dd HH:mm:ss yyyy"];
        if (DateTime.TryParseExact(lstart, formats, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AllowInnerWhite, out var dt))
            return dt.ToUniversalTime().ToFileTimeUtc();
        return 0;
    }

    internal static SystemMemory ParseVmStat(long totalPhysicalBytes, string vmStatOutput)
    {
        long pageSize = 16384; // Apple Silicon default; overridden from header if present
        long freePages = 0, inactivePages = 0, speculativePages = 0, purgeablePages = 0, activePages = 0, wiredPages = 0;

        foreach (var raw in vmStatOutput.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Contains("page size of ", StringComparison.OrdinalIgnoreCase))
            {
                var idx = line.IndexOf("page size of ", StringComparison.OrdinalIgnoreCase) + 13;
                var end = line.IndexOf(' ', idx);
                if (end > idx && long.TryParse(line[idx..end], NumberStyles.None, CultureInfo.InvariantCulture, out var ps))
                    pageSize = ps;
                continue;
            }
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon].Trim();
            var valStr = line[(colon + 1)..].Trim().TrimEnd('.');
            if (!long.TryParse(valStr, NumberStyles.None, CultureInfo.InvariantCulture, out var pages)) continue;

            switch (key)
            {
                case "Pages free": freePages = pages; break;
                case "Pages inactive": inactivePages = pages; break;
                case "Pages speculative": speculativePages = pages; break;
                case "Pages purgeable": purgeablePages = pages; break;
                case "Pages active": activePages = pages; break;
                case "Pages wired down": wiredPages = pages; break;
            }
        }

        var available = (freePages + inactivePages + speculativePages + purgeablePages) * pageSize;
        if (totalPhysicalBytes == 0)
            totalPhysicalBytes = (freePages + inactivePages + speculativePages + activePages + wiredPages) * pageSize;
        available = Math.Min(available, totalPhysicalBytes);
        var used = Math.Max(0, totalPhysicalBytes - available);
        return new SystemMemory(totalPhysicalBytes, available, used, totalPhysicalBytes);
    }

    internal static List<Endpoint> ParseLsofPorts(string output)
    {
        var list = new List<Endpoint>();
        var currentPid = 0;
        Proto? currentProto = null;
        string? pendingName = null;
        TcpState? pendingState = null;

        void Flush()
        {
            if (currentPid > 0 && currentProto.HasValue && !string.IsNullOrWhiteSpace(pendingName))
            {
                if (TryParseLsofName(pendingName, currentProto.Value, pendingState, currentPid, out var ep))
                    list.Add(ep);
            }
            pendingName = null;
            pendingState = null;
        }

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Length < 2) continue;
            var tag = line[0];
            var val = line[1..];
            switch (tag)
            {
                case 'p':
                    Flush();
                    int.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out currentPid);
                    currentProto = null;
                    break;
                case 'P':
                    Flush();
                    currentProto = val.Equals("TCP", StringComparison.OrdinalIgnoreCase) ? Proto.Tcp
                        : val.Equals("UDP", StringComparison.OrdinalIgnoreCase) ? Proto.Udp
                        : null;
                    break;
                case 'n':
                    if (pendingName != null) Flush();
                    pendingName = val;
                    break;
                case 'T':
                    if (val.StartsWith("ST=", StringComparison.OrdinalIgnoreCase))
                        pendingState = MapLsofState(val[3..]);
                    break;
            }
        }
        Flush();
        return list;
    }

    static bool TryParseLsofName(string name, Proto proto, TcpState? state, int pid, out Endpoint ep)
    {
        ep = default!;
        // Examples: "127.0.0.1:3000", "*:8080", "[::1]:5173", "127.0.0.1:54321->127.0.0.1:3000"
        var arrow = name.IndexOf("->", StringComparison.Ordinal);
        var localPart = arrow >= 0 ? name[..arrow] : name;
        var remotePart = arrow >= 0 ? name[(arrow + 2)..] : null;

        if (!TryParseHostPort(localPart, out var localIp, out var localPort)) return false;

        IPAddress? remoteIp = null;
        var remotePort = 0;
        if (remotePart != null && TryParseHostPort(remotePart, out var rIp, out var rPort))
        {
            remoteIp = rIp;
            remotePort = rPort;
        }

        ep = new Endpoint(proto, localIp, localPort, proto == Proto.Tcp ? remoteIp : null, proto == Proto.Tcp ? remotePort : 0, proto == Proto.Tcp ? state : null, pid);
        return true;
    }

    static bool TryParseHostPort(string hostPort, out IPAddress ip, out int port)
    {
        ip = IPAddress.Any;
        port = 0;
        var lastColon = hostPort.LastIndexOf(':');
        if (lastColon <= 0) return false;
        var host = hostPort[..lastColon];
        var portStr = hostPort[(lastColon + 1)..];
        if (!int.TryParse(portStr, NumberStyles.None, CultureInfo.InvariantCulture, out port)) return false;

        if (host == "*") { ip = IPAddress.Any; return true; }
        if (host.StartsWith('[') && host.EndsWith(']')) host = host[1..^1];
        if (host == "*") { ip = IPAddress.IPv6Any; return true; }
        return IPAddress.TryParse(host, out ip!);
    }

    static TcpState MapLsofState(string s) => s.ToUpperInvariant() switch
    {
        "LISTEN" => TcpState.Listen,
        "ESTABLISHED" => TcpState.Established,
        "SYN_SENT" => TcpState.SynSent,
        "SYN_RCVD" => TcpState.SynReceived,
        "FIN_WAIT_1" => TcpState.FinWait1,
        "FIN_WAIT_2" => TcpState.FinWait2,
        "CLOSE_WAIT" => TcpState.CloseWait,
        "CLOSING" => TcpState.Closing,
        "LAST_ACK" => TcpState.LastAck,
        "TIME_WAIT" => TcpState.TimeWait,
        _ => TcpState.Closed,
    };

    [DllImport("libSystem.dylib", SetLastError = true)]
    static extern int kill(int pid, int sig);

    [DllImport("libSystem.dylib")]
    static extern uint getuid();

    [DllImport("libproc.dylib")]
    static extern int proc_pidpath(int pid, byte[] buffer, uint size);
}
