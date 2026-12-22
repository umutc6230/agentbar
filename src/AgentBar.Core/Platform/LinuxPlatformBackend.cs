using System.Globalization;
using System.Net;
using System.Runtime.InteropServices;

namespace AgentBar;

public sealed class LinuxPlatformBackend : IPlatformBackend
{
    const int SigTerm = 15;
    const int SigKill = 9;
    const long DefaultClkTck = 100;
    const long DefaultPageSize = 4096;

    static readonly HashSet<string> ProtectedImages = new(StringComparer.OrdinalIgnoreCase)
    {
        "systemd", "init", "kthreadd", "sshd", "dbus-daemon", "dbus-broker",
        "xorg", "xwayland", "gnome-shell", "plasmashell", "kwin_wayland", "kwin_x11",
        "sway", "hyprland", "pipewire", "wireplumber", "pulseaudio", "networkmanager",
        "systemd-journald", "systemd-logind", "systemd-udevd", "polkitd", "login",
        "gdm", "gdm3", "sddm", "lightdm", "dockerd", "containerd",
    };

    public string Name => "Linux";

    public string DataDirectory
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            var root = string.IsNullOrWhiteSpace(xdg)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share")
                : xdg;
            return Path.Combine(root, "agentbar");
        }
    }

    public string ConfigDirectory
    {
        get
        {
            var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
            var root = string.IsNullOrWhiteSpace(xdg)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config")
                : xdg;
            return Path.Combine(root, "agentbar");
        }
    }

    public bool IsProtectedSystemImage(string image) => ProtectedImages.Contains(image);

    public List<ProcInfo> SnapshotProcesses()
    {
        var list = new List<ProcInfo>(256);
        var bootTicks = BootTime.Value;
        var pageSize = Environment.SystemPageSize > 0 ? Environment.SystemPageSize : DefaultPageSize;

        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories("/proc"); }
        catch { return list; }

        foreach (var dir in dirs)
        {
            var name = Path.GetFileName(dir);
            if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                continue;
            try
            {
                var stat = File.ReadAllText(Path.Combine(dir, "stat"));
                var info = ParseProcStat(stat, bootTicks, DefaultClkTck, pageSize);
                if (info != null) list.Add(info);
            }
            catch
            {
                // Process exited or permission denied between enumeration and read.
            }
        }
        return list;
    }

    public ProcDetail? ReadProcessDetails(ProcId id)
    {
        var dir = $"/proc/{id.Pid}";
        if (!Directory.Exists(dir)) return null;

        try
        {
            var bootTicks = BootTime.Value;
            var stat = File.ReadAllText(Path.Combine(dir, "stat"));
            var info = ParseProcStat(stat, bootTicks, DefaultClkTck, DefaultPageSize);
            if (info == null || info.CreateTime != id.CreateTime) return null;
        }
        catch
        {
            return null;
        }

        string? path = null;
        string? cmd = null;
        var denied = false;

        try
        {
            var target = File.ResolveLinkTarget(Path.Combine(dir, "exe"), returnFinalTarget: false);
            path = target?.FullName;
        }
        catch (UnauthorizedAccessException) { denied = true; }
        catch { }

        try
        {
            var raw = File.ReadAllBytes(Path.Combine(dir, "cmdline"));
            cmd = ParseCmdline(raw);
        }
        catch (UnauthorizedAccessException) { denied = true; }
        catch { }

        return new ProcDetail(path, cmd, denied || (path == null && cmd == null));
    }

    public List<Endpoint> SnapshotPorts()
    {
        var inodeToPid = BuildSocketInodeMap();
        var list = new List<Endpoint>(128);
        ReadProcNet("/proc/net/tcp", Proto.Tcp, ipv6: false, inodeToPid, list);
        ReadProcNet("/proc/net/tcp6", Proto.Tcp, ipv6: true, inodeToPid, list);
        ReadProcNet("/proc/net/udp", Proto.Udp, ipv6: false, inodeToPid, list);
        ReadProcNet("/proc/net/udp6", Proto.Udp, ipv6: true, inodeToPid, list);
        return list;
    }

    public SystemMemory ReadSystemMemory()
    {
        var text = File.ReadAllText("/proc/meminfo");
        return ParseMemInfo(text);
    }

    public bool IsElevated(ProcId id)
    {
        try
        {
            var status = File.ReadAllText($"/proc/{id.Pid}/status");
            return ParseIsRootFromStatus(status);
        }
        catch
        {
            return false;
        }
    }

    /// SIGTERM to the target only: a well-behaved CLI stops its own children.
    public bool RequestGentleClose(ProcId target, IReadOnlyList<ProcId> tree, string? helperExe = null)
    {
        if (ReadProcessDetails(target) == null) return false;
        return kill(target.Pid, SigTerm) == 0;
    }

    public bool OwnedByOtherUser(ProcId id)
    {
        try { return ParseRealUid(File.ReadAllText($"/proc/{id.Pid}/status")) is { } uid && uid != getuid(); }
        catch { return false; }   // gone or unreadable: kill() reports EPERM for another user's process anyway
    }

    /// The real uid from /proc/<pid>/status ("Uid:" then real, effective, saved and fs uids).
    internal static uint? ParseRealUid(string statusText)
    {
        foreach (var line in statusText.Split('\n'))
        {
            if (!line.StartsWith("Uid:", StringComparison.Ordinal)) continue;
            var parts = line[4..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 0 && uint.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var uid) ? uid : null;
        }
        return null;
    }

    public bool ForceTerminate(ProcId id)
    {
        if (ReadProcessDetails(id) == null) return false;
        return kill(id.Pid, SigKill) == 0;
    }

    // Once per run: the kernel moves btime when the clock is set, which would change every process identity.
    static readonly Lazy<long> BootTime = new(ReadBootTimeFileTime);

    static long ReadBootTimeFileTime()
    {
        try
        {
            foreach (var line in File.ReadLines("/proc/stat"))
            {
                if (line.StartsWith("btime ", StringComparison.Ordinal)
                    && long.TryParse(line.AsSpan(6).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var unixSec))
                {
                    return DateTimeOffset.FromUnixTimeSeconds(unixSec).ToFileTime();
                }
            }
        }
        catch { }
        return DateTimeOffset.UnixEpoch.ToFileTime();
    }

    static Dictionary<long, int> BuildSocketInodeMap()
    {
        var map = new Dictionary<long, int>(256);
        IEnumerable<string> dirs;
        try { dirs = Directory.EnumerateDirectories("/proc"); }
        catch { return map; }

        foreach (var dir in dirs)
        {
            var name = Path.GetFileName(dir);
            if (!int.TryParse(name, NumberStyles.None, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
                continue;
            var fdDir = Path.Combine(dir, "fd");
            IEnumerable<string> fds;
            try { fds = Directory.EnumerateFileSystemEntries(fdDir); }
            catch { continue; }

            foreach (var fd in fds)
            {
                try
                {
                    var link = File.ResolveLinkTarget(fd, returnFinalTarget: false)?.Name;
                    if (link != null && link.StartsWith("socket:[", StringComparison.Ordinal) && link.EndsWith(']'))
                    {
                        if (long.TryParse(link.AsSpan(8, link.Length - 9), NumberStyles.None, CultureInfo.InvariantCulture, out var inode))
                            map.TryAdd(inode, pid);
                    }
                }
                catch { }
            }
        }
        return map;
    }

    static void ReadProcNet(string path, Proto proto, bool ipv6, Dictionary<long, int> inodeToPid, List<Endpoint> into)
    {
        if (!File.Exists(path)) return;
        try
        {
            var text = File.ReadAllText(path);
            into.AddRange(ParseProcNet(text, proto, ipv6, inodeToPid));
        }
        catch { }
    }

    internal static ProcInfo? ParseProcStat(string statLine, long bootTimeFileTime, long clkTck, long pageSize)
    {
        var open = statLine.IndexOf('(');
        var close = statLine.LastIndexOf(')');
        if (open <= 0 || close <= open) return null;

        if (!int.TryParse(statLine.AsSpan(0, open).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
            return null;

        var comm = statLine.Substring(open + 1, close - open - 1);
        var rest = statLine[(close + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (rest.Length < 22) return null;

        int.TryParse(rest[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var ppid);
        int.TryParse(rest[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sessionId);
        long.TryParse(rest[11], NumberStyles.None, CultureInfo.InvariantCulture, out var utime);
        long.TryParse(rest[12], NumberStyles.None, CultureInfo.InvariantCulture, out var stime);
        int.TryParse(rest[17], NumberStyles.Integer, CultureInfo.InvariantCulture, out var threads);
        long.TryParse(rest[19], NumberStyles.None, CultureInfo.InvariantCulture, out var startTicks);
        long.TryParse(rest[21], NumberStyles.Integer, CultureInfo.InvariantCulture, out var rssPages);

        var tickTo100Ns = 10_000_000L / Math.Max(1, clkTck);
        var createTime = bootTimeFileTime + startTicks * tickTo100Ns;
        var cpuTime = (utime + stime) * tickTo100Ns;
        var memBytes = Math.Max(0, rssPages) * pageSize;

        return new ProcInfo(pid, ppid, createTime, comm, sessionId, Math.Max(1, threads), cpuTime, memBytes, memBytes);
    }

    internal static string? ParseCmdline(byte[] raw)
    {
        if (raw.Length == 0) return null;
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i <= raw.Length; i++)
        {
            if (i == raw.Length || raw[i] == 0)
            {
                if (i > start)
                    parts.Add(System.Text.Encoding.UTF8.GetString(raw, start, i - start));
                start = i + 1;
            }
        }
        return parts.Count == 0 ? null : string.Join(' ', parts);
    }

    internal static SystemMemory ParseMemInfo(string text)
    {
        long memTotal = 0, memAvail = 0, memFree = 0, swapTotal = 0, swapFree = 0, committedAs = 0, commitLimit = 0;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            var colon = line.IndexOf(':');
            if (colon <= 0) continue;
            var key = line[..colon];
            var valPart = line[(colon + 1)..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (valPart.Length == 0 || !long.TryParse(valPart[0], NumberStyles.None, CultureInfo.InvariantCulture, out var kb))
                continue;
            var bytes = kb * 1024L;
            switch (key)
            {
                case "MemTotal": memTotal = bytes; break;
                case "MemAvailable": memAvail = bytes; break;
                case "MemFree": memFree = bytes; break;
                case "SwapTotal": swapTotal = bytes; break;
                case "SwapFree": swapFree = bytes; break;
                case "Committed_AS": committedAs = bytes; break;
                case "CommitLimit": commitLimit = bytes; break;
            }
        }
        if (memAvail == 0 && memFree > 0) memAvail = memFree;
        if (commitLimit == 0) commitLimit = memTotal + swapTotal;
        if (committedAs == 0) committedAs = Math.Max(0, (memTotal - memAvail) + (swapTotal - swapFree));
        return new SystemMemory(memTotal, memAvail, committedAs, commitLimit);
    }

    internal static List<Endpoint> ParseProcNet(string text, Proto proto, bool ipv6, IReadOnlyDictionary<long, int> inodeToPid)
    {
        var list = new List<Endpoint>();
        var lines = text.Split('\n');
        for (var i = 1; i < lines.Length; i++)
        {
            var cols = lines[i].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (cols.Length < 10) continue;
            if (!TryParseHexEndpoint(cols[1], ipv6, out var localIp, out var localPort)) continue;
            if (!TryParseHexEndpoint(cols[2], ipv6, out var remoteIp, out var remotePort)) continue;
            if (!long.TryParse(cols[9], NumberStyles.None, CultureInfo.InvariantCulture, out var inode)) continue;
            var pid = inodeToPid.TryGetValue(inode, out var p) ? p : 0;

            TcpState? state = null;
            if (proto == Proto.Tcp && int.TryParse(cols[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var st))
                state = MapLinuxTcpState(st);

            list.Add(new Endpoint(
                proto,
                localIp,
                localPort,
                proto == Proto.Tcp ? remoteIp : null,
                proto == Proto.Tcp ? remotePort : 0,
                state,
                pid));
        }
        return list;
    }

    internal static bool ParseIsRootFromStatus(string statusText)
    {
        foreach (var raw in statusText.Split('\n'))
        {
            if (raw.StartsWith("Uid:", StringComparison.Ordinal))
            {
                var cols = raw[4..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (cols.Length > 0 && cols[0] == "0") return true;
                return false;
            }
        }
        return false;
    }

    static bool TryParseHexEndpoint(string token, bool ipv6, out IPAddress ip, out int port)
    {
        ip = IPAddress.None;
        port = 0;
        var sep = token.IndexOf(':');
        if (sep <= 0) return false;
        var hexIp = token[..sep];
        var hexPort = token[(sep + 1)..];
        if (!int.TryParse(hexPort, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out port)) return false;

        if (!ipv6)
        {
            if (hexIp.Length != 8 || !uint.TryParse(hexIp, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var addr))
                return false;
            ip = new IPAddress(addr);
            return true;
        }
        else
        {
            if (hexIp.Length != 32) return false;
            var bytes = new byte[16];
            for (var word = 0; word < 4; word++)
            {
                if (!uint.TryParse(hexIp.AsSpan(word * 8, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var w))
                    return false;
                bytes[word * 4 + 0] = (byte)(w & 0xFF);
                bytes[word * 4 + 1] = (byte)((w >> 8) & 0xFF);
                bytes[word * 4 + 2] = (byte)((w >> 16) & 0xFF);
                bytes[word * 4 + 3] = (byte)((w >> 24) & 0xFF);
            }
            ip = new IPAddress(bytes);
            return true;
        }
    }

    static TcpState MapLinuxTcpState(int st) => st switch
    {
        0x01 => TcpState.Established,
        0x02 => TcpState.SynSent,
        0x03 => TcpState.SynReceived,
        0x04 => TcpState.FinWait1,
        0x05 => TcpState.FinWait2,
        0x06 => TcpState.TimeWait,
        0x07 => TcpState.Closed,
        0x08 => TcpState.CloseWait,
        0x09 => TcpState.LastAck,
        0x0A => TcpState.Listen,
        0x0B => TcpState.Closing,
        _ => TcpState.Closed,
    };

    [DllImport("libc", SetLastError = true)]
    static extern int kill(int pid, int sig);

    [DllImport("libc", SetLastError = true)]
    static extern uint getuid();
}
