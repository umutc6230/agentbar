using System.Net;
using System.Text.Json;
using Xunit;

namespace AgentBar.Tests;

public class AutoIdleTests
{
    static SessionView MakeSession(string key, string agent, string name, AgentKind kind, int pid, string image)
    {
        var proc = new ProcessView(pid, 1, 1000, image, 0.0, 100_000_000, 100_000_000, false);
        return new SessionView(key, agent, name, kind, false, pid, DateTime.UtcNow.AddHours(-2), null, 0.0, 100_000_000, 100_000_000, [proc], []);
    }

    static ScanResult MakeScan(IReadOnlyList<SessionView> sessions, IReadOnlyList<Endpoint>? endpoints = null)
    {
        var sys = new SystemView(16_000_000_000, 8_000_000_000, 8_000_000_000, 32_000_000_000, 5.0, 100_000_000, 0, new CapacityEstimate(null, 0, 0, 0, null));
        return new ScanResult(DateTime.UtcNow, 10, sessions.Count, sys, sessions)
        {
            Endpoints = endpoints ?? [],
        };
    }

    [Fact]
    public void Disabled_ReturnsNoCandidates()
    {
        var tracker = new AutoIdleTracker();
        var s = MakeSession("claude:10:1000", "claude", "Claude Code", AgentKind.Agent, 10, "claude.exe");
        var scan = MakeScan([s]);
        var settings = Settings.Default with { AutoCloseIdle = false };

        var found = tracker.SelectCandidates(scan, settings, _ => TimeSpan.FromMinutes(60), _ => null, _ => null, DateTime.UtcNow);
        Assert.Empty(found);
    }

    [Fact]
    public void IdleAgentAboveThreshold_Selected_BelowThreshold_Skipped()
    {
        var tracker = new AutoIdleTracker();
        var s1 = MakeSession("claude:10:1000", "claude", "Claude Code", AgentKind.Agent, 10, "claude.exe");
        var s2 = MakeSession("codex:20:1000", "codex", "Codex", AgentKind.Agent, 20, "codex.exe");
        var scan = MakeScan([s1, s2]);
        var settings = Settings.Default with { AutoCloseIdle = true, AutoCloseIdleMinutes = 45 };

        var found = tracker.SelectCandidates(scan, settings,
            k => k == s1.Key ? TimeSpan.FromMinutes(50) : TimeSpan.FromMinutes(20),
            _ => null, _ => null, DateTime.UtcNow);

        Assert.Single(found);
        Assert.Equal(s1.Key, found[0].Session.Key);
    }

    [Fact]
    public void WaitingForInput_IsNeverSelected()
    {
        var tracker = new AutoIdleTracker();
        var s = MakeSession("claude:10:1000", "claude", "Claude Code", AgentKind.Agent, 10, "claude.exe");
        var scan = MakeScan([s]);
        var settings = Settings.Default with { AutoCloseIdle = true, AutoCloseIdleMinutes = 30 };

        var found = tracker.SelectCandidates(scan, settings, _ => TimeSpan.FromMinutes(90),
            _ => new HookState("Notification", null, DateTime.UtcNow), _ => null, DateTime.UtcNow);

        Assert.Empty(found);
    }

    [Fact]
    public void ExemptListAndProtectedImages_AreNeverSelected()
    {
        var tracker = new AutoIdleTracker();
        var s1 = MakeSession("claude:10:1000", "claude", "Claude Code", AgentKind.Agent, 10, "claude.exe");
        var s2 = MakeSession("ollama:20:1000", "ollama", "Ollama", AgentKind.Service, 20, "ollama.exe");
        var s3 = MakeSession("codex:30:1000", "codex", "Codex", AgentKind.Agent, 30, "codex.exe");
        var scan = MakeScan([s1, s2, s3]);
        var settings = Settings.Default with
        {
            AutoCloseIdle = true,
            AutoCloseServices = true,
            AutoCloseIdleMinutes = 30,
            AutoCloseExempt = ["Claude Code", "ollama.exe"],
            ProtectedImages = ["codex.exe"],
        };

        var found = tracker.SelectCandidates(scan, settings, _ => TimeSpan.FromMinutes(120), _ => null, _ => null, DateTime.UtcNow);
        Assert.Empty(found);
    }

    [Fact]
    public void Services_OnlyIncludedWhenEnabled_AndNotBusy()
    {
        var tracker = new AutoIdleTracker();
        var idleSvc = MakeSession("ollama:20:1000", "ollama", "Ollama", AgentKind.Service, 20, "ollama.exe");
        var gpuSvc = MakeSession("lmstudio:21:1000", "lmstudio", "LM Studio", AgentKind.Service, 21, "lms.exe");
        var tcpSvc = MakeSession("opencode:22:1000", "opencode", "OpenCode", AgentKind.Service, 22, "opencode.exe");
        var established = new Endpoint(Proto.Tcp, IPAddress.Loopback, 4096, IPAddress.Loopback, 55123, TcpState.Established, 22);
        var scan = MakeScan([idleSvc, gpuSvc, tcpSvc], [established]);

        var offSettings = Settings.Default with { AutoCloseIdle = true, AutoCloseServices = false, AutoCloseIdleMinutes = 30 };
        Assert.Empty(tracker.SelectCandidates(scan, offSettings, _ => TimeSpan.FromMinutes(60), _ => null, _ => null, DateTime.UtcNow));

        var onSettings = offSettings with { AutoCloseServices = true };
        var found = tracker.SelectCandidates(scan, onSettings, _ => TimeSpan.FromMinutes(60), _ => null,
            s => s.Key == gpuSvc.Key ? (15.0, 2_000_000_000) : null, DateTime.UtcNow);

        Assert.Single(found);
        Assert.Equal(idleSvc.Key, found[0].Session.Key);
    }

    [Fact]
    public void SnoozedSession_SkippedUntilExpiry()
    {
        var tracker = new AutoIdleTracker();
        var s = MakeSession("claude:10:1000", "claude", "Claude Code", AgentKind.Agent, 10, "claude.exe");
        var scan = MakeScan([s]);
        var settings = Settings.Default with { AutoCloseIdle = true, AutoCloseIdleMinutes = 30 };
        var now = DateTime.UtcNow;

        tracker.Snooze([s.Key], now);
        Assert.Empty(tracker.SelectCandidates(scan, settings, _ => TimeSpan.FromMinutes(60), _ => null, _ => null, now.AddMinutes(10)));
        Assert.Single(tracker.SelectCandidates(scan, settings, _ => TimeSpan.FromMinutes(60), _ => null, _ => null, now.AddMinutes(31)));
    }

    [Fact]
    public void Settings_OldJsonWithoutAutoCloseFields_DeserializesWithSafeDefaults()
    {
        var oldJson = """{"ProtectedImages":["node.exe"],"Notifications":true}""";
        var loaded = JsonSerializer.Deserialize<Settings>(oldJson)!;

        Assert.False(loaded.AutoCloseIdle);
        Assert.False(loaded.AutoCloseServices);
        Assert.Equal(45, loaded.AutoCloseIdleMinutes);
        Assert.Equal(60, loaded.AutoCloseCountdownSeconds);
        Assert.Null(loaded.AutoCloseExempt);
    }

    [Fact]
    public void ServiceState_RespectsTcpAndGpuBusy()
    {
        var idleSvc = MakeSession("opencode:20:1000", "opencode-server", "OpenCode server", AgentKind.Service, 20, "opencode.exe");
        var gpuSvc = MakeSession("ollama:21:1000", "ollama", "Ollama", AgentKind.Service, 21, "ollama.exe");
        var tcpSvc = MakeSession("termflow:22:1000", "termflow", "TermFlow Agent IDE", AgentKind.Service, 22, "TermFlow Agent IDE.exe");
        var established = new Endpoint(Proto.Tcp, IPAddress.Loopback, 47321, IPAddress.Loopback, 55123, TcpState.Established, 22);
        var scan = MakeScan([idleSvc, gpuSvc, tcpSvc], [established]);

        Assert.Equal(SessionState.Idle, PanelRows.ServiceState(idleSvc, scan, TimeSpan.FromMinutes(12), null));
        Assert.Equal(SessionState.Working, PanelRows.ServiceState(gpuSvc, scan, TimeSpan.FromMinutes(12), (8.0, 96L << 20)));
        Assert.Equal(SessionState.Working, PanelRows.ServiceState(tcpSvc, scan, TimeSpan.FromMinutes(12), null));
        Assert.Equal(SessionState.Watching, PanelRows.ServiceState(idleSvc, scan, null, null));

        var idleList = PanelRows.IdleServices(scan, _ => TimeSpan.FromMinutes(12), s => s.Key == gpuSvc.Key ? (8.0, 96L << 20) : null);
        Assert.Single(idleList);
        Assert.Equal(idleSvc.Key, idleList[0].Key);
    }

    [Fact]
    public void GroupedTcpPorts_OrdersNetworkExposedFirstAndIgnoresUdp()
    {
        var localSvc = MakeSession("ollama:20:1000", "ollama", "Ollama", AgentKind.Service, 20, "ollama.exe") with
        {
            Ports =
            [
                new PortView("tcp", "127.0.0.1", 11435, AddressClass.Loopback, 20),
                new PortView("udp", "127.0.0.1", 5353, AddressClass.Loopback, 20),
            ],
        };
        var netSvc = MakeSession("termflow:21:1000", "termflow", "TermFlow Agent IDE", AgentKind.Service, 21, "TermFlow Agent IDE.exe") with
        {
            Ports =
            [
                new PortView("tcp", "127.0.0.1", 59041, AddressClass.Loopback, 21),
                new PortView("tcp", "0.0.0.0", 47321, AddressClass.Any, 21),
            ],
        };
        var scan = MakeScan([localSvc, netSvc]);

        var grouped = PanelRows.GroupedTcpPorts(scan);
        Assert.Equal(2, grouped.Count);
        Assert.Equal(netSvc.Key, grouped[0].Session.Key);
        Assert.Equal(47321, grouped[0].Ports[0].Port);
        Assert.Equal(59041, grouped[0].Ports[1].Port);
        Assert.Single(grouped[1].Ports);
        Assert.Equal(11435, grouped[1].Ports[0].Port);
    }

    [Fact]
    public void DesktopChatApps_AreNotBlockedByBackgroundHttpsTcp()
    {
        var tracker = new AutoIdleTracker();
        var claude = MakeSession("claude-desktop:40:1000", "claude-desktop", "Claude Desktop", AgentKind.Service, 40, "claude.exe");
        var chatgpt = MakeSession("chatgpt-desktop:41:1000", "chatgpt-desktop", "ChatGPT Desktop", AgentKind.Service, 41, "ChatGPT.exe");
        var https1 = new Endpoint(Proto.Tcp, IPAddress.Loopback, 51000, IPAddress.Parse("160.79.104.10"), 443, TcpState.Established, 40);
        var https2 = new Endpoint(Proto.Tcp, IPAddress.Loopback, 51001, IPAddress.Parse("172.64.155.209"), 443, TcpState.Established, 41);
        var scan = MakeScan([claude, chatgpt], [https1, https2]);
        var settings = Settings.Default with { AutoCloseIdle = true, AutoCloseServices = true, AutoCloseIdleMinutes = 30 };

        var found = tracker.SelectCandidates(scan, settings, _ => TimeSpan.FromMinutes(45), _ => null, _ => null, DateTime.UtcNow);
        Assert.Equal(2, found.Count);
    }
}
