using System.Net;
using System.Text;
using Xunit;

namespace AgentBar.Core.Tests;

public sealed class LinuxBackendTests
{
    [Fact]
    public void ParseProcStat_HandlesSpacesAndParensInComm()
    {
        var boot = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).ToFileTime();
        var line = "4242 (Web Content (1)) S 1000 4242 1000 0 -1 4194304 100 0 0 0 150 50 0 0 20 0 4 0 12345 10485760 512 18446744073709551615";
        var p = LinuxPlatformBackend.ParseProcStat(line, boot, 100, 4096);

        Assert.NotNull(p);
        Assert.Equal(4242, p!.Pid);
        Assert.Equal(1000, p.ParentPid);
        Assert.Equal("Web Content (1)", p.Image);
        Assert.Equal(4, p.Threads);
        Assert.Equal(200 * 100_000L, p.CpuTime);
        Assert.Equal(512 * 4096L, p.WorkingSet);
        Assert.Equal(boot + 12345 * 100_000L, p.CreateTime);
    }

    [Fact]
    public void ParseCmdline_JoinsNulSeparatedArgs()
    {
        var raw = Encoding.UTF8.GetBytes("/usr/bin/node\0/home/user/.npm-global/lib/node_modules/@anthropic-ai/claude-code/cli.js\0--model\0sonnet\0");
        var cmd = LinuxPlatformBackend.ParseCmdline(raw);
        Assert.Equal("/usr/bin/node /home/user/.npm-global/lib/node_modules/@anthropic-ai/claude-code/cli.js --model sonnet", cmd);
        Assert.Null(LinuxPlatformBackend.ParseCmdline([]));
    }

    [Fact]
    public void ParseMemInfo_ReadsPhysicalAndCommit()
    {
        var text = """
            MemTotal:       16384000 kB
            MemFree:         2048000 kB
            MemAvailable:    8192000 kB
            SwapTotal:       4096000 kB
            SwapFree:        4096000 kB
            CommitLimit:    12288000 kB
            Committed_AS:    6144000 kB
            """;
        var m = LinuxPlatformBackend.ParseMemInfo(text);
        Assert.Equal(16384000L * 1024, m.TotalPhysical);
        Assert.Equal(8192000L * 1024, m.AvailablePhysical);
        Assert.Equal(6144000L * 1024, m.CommitUsed);
        Assert.Equal(12288000L * 1024, m.CommitLimit);
    }

    [Fact]
    public void ParseProcNet_ParsesIpv4ListenAndMapsInodeToPid()
    {
        var text = """
              sl  local_address rem_address   st tx_queue rx_queue tr tm->when retrnsmt   uid  timeout inode
               0: 0100007F:0BB8 00000000:0000 0A 00000000:00000000 00:00000000 00000000  1000        0 98765 1 0000000000000000 100 0 0 10 0
            """;
        var map = new Dictionary<long, int> { [98765] = 4321 };
        var eps = LinuxPlatformBackend.ParseProcNet(text, Proto.Tcp, ipv6: false, map);

        var ep = Assert.Single(eps);
        Assert.Equal(Proto.Tcp, ep.Proto);
        Assert.Equal(IPAddress.Loopback, ep.Local);
        Assert.Equal(3000, ep.LocalPort);
        Assert.Equal(TcpState.Listen, ep.State);
        Assert.Equal(4321, ep.Pid);
        Assert.True(ep.IsListener);
    }

    [Fact]
    public void ParseIsRootFromStatus_DetectsUidZero()
    {
        Assert.True(LinuxPlatformBackend.ParseIsRootFromStatus("Name:\tsshd\nUid:\t0\t0\t0\t0\n"));
        Assert.False(LinuxPlatformBackend.ParseIsRootFromStatus("Name:\tclaude\nUid:\t1000\t1000\t1000\t1000\n"));
    }
}

public sealed class MacOsBackendTests
{
    [Fact]
    public void ParsePsSnapshot_ParsesStandardMacOsOutput()
    {
        var output = """
              501     1  24576   0:02.50 Wed Dec  9 08:55:18 2026 /usr/local/bin/ollama
             1200   501 102400   1:15.00 Wed Dec  9 08:56:00 2026 /Users/dev/.local/bin/claude
            """;
        var procs = MacOsPlatformBackend.ParsePsSnapshot(output);

        Assert.Equal(2, procs.Count);
        Assert.Equal(501, procs[0].Pid);
        Assert.Equal("ollama", procs[0].Image);
        Assert.Equal(24576L * 1024, procs[0].WorkingSet);
        Assert.Equal(25_000_000L, procs[0].CpuTime);

        Assert.Equal(1200, procs[1].Pid);
        Assert.Equal(501, procs[1].ParentPid);
        Assert.Equal("claude", procs[1].Image);
        Assert.True(procs[0].IsParentOf(procs[1]));
        Assert.NotEqual(0, procs[0].CreateTime);
    }

    [Fact]
    public void ParsePsDetail_RejectsMismatchedCreateTime()
    {
        var line = "Wed Dec  9 08:56:00 2026 /Users/dev/.local/bin/claude --resume";
        var expected = MacOsPlatformBackend.ParseLstart("Wed Dec  9 08:56:00 2026");

        var ok = MacOsPlatformBackend.ParsePsDetail(line, expected);
        Assert.NotNull(ok);
        Assert.Equal("/Users/dev/.local/bin/claude", ok!.Path);
        Assert.Contains("--resume", ok.CommandLine);

        Assert.Null(MacOsPlatformBackend.ParsePsDetail(line, expected + 1));
    }

    [Fact]
    public void ParseVmStat_ComputesAvailableFromPageSize()
    {
        var vmStat = """
            Mach Virtual Memory Statistics: (page size of 16384 bytes)
            Pages free:                               10000.
            Pages active:                             50000.
            Pages inactive:                           20000.
            Pages speculative:                         5000.
            Pages wired down:                         15000.
            Pages purgeable:                           5000.
            """;
        var total = 16L << 30;
        var m = MacOsPlatformBackend.ParseVmStat(total, vmStat);

        Assert.Equal(total, m.TotalPhysical);
        Assert.Equal((10000L + 20000 + 5000 + 5000) * 16384, m.AvailablePhysical);
        Assert.Equal(total - m.AvailablePhysical, m.CommitUsed);
    }

    [Fact]
    public void ParseLsofPorts_ParsesListenEstablishedAndUdp()
    {
        var lsof = """
            p1200
            PTCP
            n127.0.0.1:5173
            TST=LISTEN
            n127.0.0.1:54321->127.0.0.1:5173
            TST=ESTABLISHED
            p1300
            PUDP
            n*:5353
            """;
        var eps = MacOsPlatformBackend.ParseLsofPorts(lsof);

        Assert.Equal(3, eps.Count);
        Assert.True(eps[0].IsListener);
        Assert.Equal(5173, eps[0].LocalPort);
        Assert.Equal(1200, eps[0].Pid);
        Assert.Equal(TcpState.Established, eps[1].State);
        Assert.Equal(Proto.Udp, eps[2].Proto);
        Assert.Equal(5353, eps[2].LocalPort);
    }
}

public sealed class CrossPlatformAgentsTests
{
    [Fact]
    public void MatchesUnixExtensionlessAgentBinaries()
    {
        var claude = new ProcInfo(100, 1, 1000, "claude", 0, 1, 0, 100, 100);
        var claudeDetail = new ProcDetail("/home/dev/.local/bin/claude", "/home/dev/.local/bin/claude", false);
        Assert.True(Agents.IsCandidate(claude));
        var m1 = Agents.Match(claude, claudeDetail);
        Assert.NotNull(m1);
        Assert.Equal("claude-code", m1!.Signature.Id);

        var nodeClaude = new ProcInfo(101, 1, 1000, "node", 0, 1, 0, 100, 100);
        var nodeDetail = new ProcDetail("/usr/bin/node", "node /usr/local/lib/node_modules/@anthropic-ai/claude-code/cli.js", false);
        Assert.True(Agents.IsCandidate(nodeClaude));
        var m2 = Agents.Match(nodeClaude, nodeDetail);
        Assert.NotNull(m2);
        Assert.Equal("claude-code", m2!.Signature.Id);

        var ollama = new ProcInfo(102, 1, 1000, "ollama", 0, 1, 0, 100, 100);
        Assert.True(Agents.IsCandidate(ollama));
        var m3 = Agents.Match(ollama, new ProcDetail("/usr/local/bin/ollama", "ollama serve", false));
        Assert.NotNull(m3);
        Assert.Equal(AgentKind.Service, m3!.Signature.Kind);
    }
}
