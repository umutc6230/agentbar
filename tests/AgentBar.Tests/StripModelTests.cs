namespace AgentBar.Tests;

public class StripModelTests
{
    const long GiB = 1L << 30;

    static SessionView S(string agent, AgentKind kind = AgentKind.Agent) =>
        new($"{agent}:{Guid.NewGuid()}", agent, agent, kind, false, 1, DateTime.UtcNow, null, null, GiB, GiB, [], []);

    static ScanResult Scan(double freeGiB, params SessionView[] sessions) => new(
        DateTime.UtcNow, 10, 300,
        new SystemView(16 * GiB, (long)(freeGiB * GiB), 0, 32 * GiB, 5, 3 * GiB, GiB,
            new CapacityEstimate(null, (long)(2.4 * GiB), 0, 0, null)),
        sessions);

    [Fact]
    public void GroupsAgentSessionsInAFixedOrderAndLeavesServicesOut()
    {
        var m = StripModel.From(Scan(8, S("codex"), S("claude-code"), S("claude-code"),
            S("ollama", AgentKind.Service), S("opencode-server", AgentKind.Service), S("my-tool")), false);
        Assert.Equal(["claude-code", "codex", "my-tool"], m.Agents.Select(a => a.Agent));
        Assert.Equal(2, m.Agents.Single(a => a.Agent == "claude-code").Sessions);
        Assert.Equal(4, m.SessionCount);
        Assert.False(m.TooMany);
        Assert.Equal(3 * GiB, m.AgentBytes);
    }

    [Theory]
    [InlineData(8.0, MemoryLevel.Ok)]
    [InlineData(4.0, MemoryLevel.Low)]       // below 2 x 2.4 GiB
    [InlineData(2.0, MemoryLevel.Critical)]  // below the reserve
    public void MemoryLevelFollowsTheReserve(double freeGiB, MemoryLevel expected) =>
        Assert.Equal(expected, StripModel.From(Scan(freeGiB, S("codex")), false).Level);

    [Fact]
    public void NoScanAndNoAgentsShowNothing()
    {
        Assert.Empty(StripModel.From(null, false).Agents);
        Assert.Empty(StripModel.From(Scan(8), false).Agents);
    }

    [Fact]
    public void MoreThanFiveAgentKindsCollapse()
    {
        var m = StripModel.From(Scan(8, S("a"), S("b"), S("c"), S("d"), S("e"), S("f")), true);
        Assert.True(m.TooMany);
        Assert.True(m.Degraded);
    }

    [Theory]
    [InlineData(512L << 20, "512M")]
    [InlineData((long)(3.8 * (1L << 30)), "3.8G")]
    [InlineData(12L << 30, "12G")]
    public void BytesAreShort(long bytes, string expected) => Assert.Equal(expected, L.Bytes(bytes));
}

public class TagTests
{
    const long GiB = 1L << 30;

    static SessionView S(double? cpu, long bytes, params PortView[] ports) =>
        new("k", "claude-code", "Claude Code", AgentKind.Agent, false, 1, DateTime.UtcNow, null, cpu, bytes, 0, [], ports);

    [Fact]
    public void BusySessionWarnsAboutUnsavedWork()
    {
        var tags = PanelRows.Tags(S(12, GiB), TimeSpan.Zero);
        Assert.Equal(Severity.Danger, tags[0].Sev);
    }

    [Fact]
    public void IdleBigSessionWithAnOpenPortGetsItsTags()
    {
        var tags = PanelRows.Tags(S(0, 2 * GiB, new PortView("tcp", "0.0.0.0", 8080, AddressClass.Any, 1), new PortView("tcp", "127.0.0.1", 5173, AddressClass.Loopback, 1)),
            TimeSpan.FromMinutes(20));
        Assert.DoesNotContain(tags, t => t.Sev == Severity.Danger);
        Assert.Equal(2, tags.Count(t => t.Sev == Severity.Warn));   // network port, high memory
        Assert.Contains(tags, t => t.Text == ":5173");
        Assert.Equal(4, tags.Count);                                   // + idle
    }

    [Fact]
    public void UnknownIdleTimeIsWatchingNotIdle()
    {
        var tags = PanelRows.Tags(S(0, GiB), null);
        Assert.Equal(SessionState.Watching, PanelRows.State(S(0, GiB), null));
        Assert.Single(tags);
    }

    [Theory]
    [InlineData(12.0, 60, SessionState.Working)]   // CPU right now
    [InlineData(0.0, 1, SessionState.Working)]     // busy a minute ago
    [InlineData(0.0, 3, SessionState.Watching)]    // quiet, but not long enough to call it idle
    [InlineData(0.0, 6, SessionState.Idle)]
    public void StateFollowsCpuAndQuietTime(double cpu, int idleMinutes, SessionState expected) =>
        Assert.Equal(expected, PanelRows.State(S(cpu, GiB), TimeSpan.FromMinutes(idleMinutes)));

    [Fact]
    public void BulkListTakesOnlyLongIdleAgentSessions()
    {
        SessionView K(string key, AgentKind kind = AgentKind.Agent, double cpu = 0) =>
            new(key, "claude-code", "Claude Code", kind, false, 1, DateTime.UtcNow, null, cpu, GiB, 0, [], []);
        var scan = new ScanResult(DateTime.UtcNow, 1, 1, new SystemView(16 * GiB, 8 * GiB, 0, 32 * GiB, 0, 0, 0, new CapacityEstimate(null, GiB, 0, 0, null)),
            [K("old"), K("older"), K("recent"), K("busy", cpu: 9), K("ollama", AgentKind.Service), K("unknown")]);
        var idle = new Dictionary<string, TimeSpan>
        {
            ["old"] = TimeSpan.FromMinutes(45), ["older"] = TimeSpan.FromHours(3), ["recent"] = TimeSpan.FromMinutes(10),
            ["busy"] = TimeSpan.FromHours(2), ["ollama"] = TimeSpan.FromHours(5),
        };
        var list = PanelRows.BulkIdle(scan, k => idle.TryGetValue(k, out var v) ? v : null);
        Assert.Equal(["older", "old", "recent"], list.Select(s => s.Key));   // longest idle first; never services, busy or unknown
        Assert.Equal([true, true, false], list.Select(s => PanelRows.PreSelected(idle[s.Key])));   // only 30+ min come ticked
        var waiting = PanelRows.BulkIdle(scan, k => idle.TryGetValue(k, out var v) ? v : null,
            s => s.Key == "old" ? new HookState("Notification", null, DateTime.UtcNow) : null);
        Assert.DoesNotContain(waiting, s => s.Key == "old");   // never close a session that waits for an answer
    }
}
