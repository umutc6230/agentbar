using System.Text.Json;
using Xunit;

namespace AgentBar.Core.Tests;

/// The agent dock, the session picker, the status island and their settings, without any window.
public sealed class DockModelTests
{
    static readonly DateTime Now = new(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
    static readonly IReadOnlyList<Signature> Known = Settings.Default.Signatures();

    static ProcessView P(int pid, long bytes = 100L << 20) => new(pid, 1, 1000 + pid, "x.exe", 0, bytes, bytes, false);

    static SessionView S(string agent, string name, int pid, AgentKind kind = AgentKind.Agent, params ProcessView[] procs)
    {
        IReadOnlyList<ProcessView> all = procs.Length > 0 ? procs : [P(pid)];
        var bytes = all.Sum(p => p.PrivateBytes);
        return new SessionView($"{agent}:{pid}", agent, name, kind, false, pid, Now.AddMinutes(-pid), @"C:\secret\x.exe", 0, bytes, bytes, all, []);
    }

    static ScanResult Scan(params SessionView[] sessions) => new(Now, 1, 1,
        new SystemView(16L << 30, 8L << 30, 0, 32L << 30, 0, sessions.Where(s => s.Kind == AgentKind.Agent).Sum(s => s.PrivateBytes), 0,
            new CapacityEstimate(null, 1L << 30, 0, 0, null)), sessions);

    static SessionState Quiet(SessionView _) => SessionState.Idle;
    static HookState? NoHook(SessionView _) => null;

    // MARK: grouping and pins

    [Fact]
    public void ThreeCodexAndOneClaudeAreTwoIcons_AndPinningAddsNoThird()
    {
        var scan = Scan(S("codex", "Codex", 1), S("codex", "Codex", 2), S("codex", "Codex", 3), S("claude-code", "Claude Code", 4),
            S("ollama", "Ollama", 5, AgentKind.Service));
        var items = DockModel.Items(scan, null, Known, Quiet);
        Assert.Equal(["claude-code", "codex"], items.Select(i => i.Agent));
        Assert.Equal(3, items.Single(i => i.Agent == "codex").Sessions);

        var pinned = DockModel.Items(scan, DockModel.Pin(null, "codex"), Known, Quiet);
        Assert.Equal(["codex", "claude-code"], pinned.Select(i => i.Agent));   // pins first
        Assert.True(pinned[0].Pinned && pinned[0].Sessions == 3);
        Assert.False(pinned[1].Pinned);
    }

    [Fact]
    public void AnInactivePinStaysWithItsName_AndUnknownOnesAreLeftOut()
    {
        var items = DockModel.Items(Scan(), ["gemini", "removed-agent", "ollama"], Known, Quiet);
        var one = Assert.Single(items);   // ollama is a service, not an agent
        Assert.Equal(("gemini", false, true), (one.Agent, one.Active, one.Pinned));
        Assert.Equal("Gemini CLI", one.Name);
        Assert.Empty(DockModel.Items(null, null, Known, Quiet));
    }

    [Fact]
    public void StatesAndMemoryAreSummed_ASharedProcessOnce()
    {
        var shared = P(99, 300L << 20);
        var a = S("codex", "Codex", 1, AgentKind.Agent, P(1), shared);
        var b = S("codex", "Codex", 2, AgentKind.Agent, P(2), shared);
        var c = S("codex", "Codex", 3);
        var item = Assert.Single(DockModel.Items(Scan(a, b, c), null, Known,
            s => s == a ? SessionState.Waiting : s == b ? SessionState.Working : SessionState.Idle));
        Assert.Equal((3, 1, 1), (item.Sessions, item.Working, item.Waiting));
        Assert.Equal(600L << 20, item.Bytes);
        Assert.Equal("-", DockModel.Memory(0));
    }

    [Fact]
    public void BrokenAndRepeatedPinsAreSiftedOut()
    {
        Assert.Equal(["codex", "custom:my tool.exe"], DockModel.CleanPins([" Codex ", null, "", "codex", "a\nb", new string('x', 200), "custom:my tool.exe"]));
        Assert.Equal(["codex"], DockModel.Pin(["codex"], "codex"));
        Assert.Equal(["gemini"], DockModel.Unpin(["codex", "gemini"], "codex"));
        Assert.Equal(DockModel.MaxPins, DockModel.CleanPins(Enumerable.Range(0, 500).Select(i => $"a{i}")).Count);
    }

    [Theory]
    [InlineData("a", 0, "a,b,c")]
    [InlineData("a", 1, "a,b,c")]     // the gap right after itself is where it already is
    [InlineData("a", 2, "b,a,c")]
    [InlineData("a", 3, "b,c,a")]
    [InlineData("c", 0, "c,a,b")]
    [InlineData("b", 99, "a,c,b")]
    [InlineData("zz", 0, "a,b,c")]
    public void ReorderMovesToTheGap(string agent, int gap, string expected) =>
        Assert.Equal(expected, string.Join(',', DockModel.Reorder(["a", "b", "c"], ["a", "b", "c"], agent, gap)));

    [Fact]
    public void ReorderKeepsPinsThatAreNotOnScreen() =>
        // "x" is hidden (an agent no longer known), "c" sits in the +N menu
        Assert.Equal(["x", "b", "a", "c"], DockModel.Reorder(["a", "x", "b", "c"], ["a", "b"], "a", 2));

    [Fact]
    public void OverflowGivesUpOneSlotForTheMoreButton()
    {
        var items = Enumerable.Range(0, 6).Select(i => new DockItem($"a{i}", $"A{i}", 1, 0, 0, 1, false)).ToList();
        Assert.Equal((6, 0), Count(DockModel.Fit(items, 6)));
        Assert.Equal((4, 2), Count(DockModel.Fit(items, 5)));
        Assert.Equal((0, 6), Count(DockModel.Fit(items, 1)));
        Assert.Equal((0, 6), Count(DockModel.Fit(items, 0)));
        static (int, int) Count((List<DockItem> A, List<DockItem> B) f) => (f.A.Count, f.B.Count);
    }

    // MARK: session picker

    [Fact]
    public void WaitingSessionsComeFirst_LongestWaitOnTop_TheRestByStart()
    {
        var s = Enumerable.Range(1, 4).Select(i => S("codex", "Codex", i)).ToArray();
        var hooks = new Dictionary<string, HookState>
        {
            [s[0].Key] = new("PermissionRequest", null, Now.AddMinutes(-1)),
            [s[2].Key] = new("PermissionRequest", null, Now.AddMinutes(-9)),
        };
        var rows = DockModel.Rows(Scan([.. s, S("gemini", "Gemini CLI", 9)]), "codex", null,
            x => hooks.ContainsKey(x.Key) ? SessionState.Waiting : SessionState.Working, x => hooks.GetValueOrDefault(x.Key));
        Assert.Equal([3, 1, 4, 2], rows.Select(r => r.Session.RootPid));   // 4 started before 2
    }

    [Theory]
    [InlineData("gemini", "30")]          // by agent, across agents
    [InlineData("102", "102")]            // by PID
    [InlineData("ihale", "101")]          // by project, accents and case ignored
    [InlineData("codex İHALE", "101")]    // every word must match
    [InlineData("nothing", "")]
    [InlineData("  ", "102,101")]         // blank: the opened agent only
    public void SearchFindsByAgentPidOrProject(string query, string pids)
    {
        var scan = Scan(S("codex", "Codex", 101), S("codex", "Codex", 102), S("gemini", "Gemini CLI", 30));
        var rows = DockModel.Rows(scan, "codex", query, Quiet,
            s => s.RootPid == 101 ? new HookState("Stop", Path.Combine("secret", "İhale-Takip"), Now) : null);
        Assert.Equal(pids, string.Join(',', rows.Select(r => r.Session.RootPid)));
        Assert.All(rows, r => Assert.DoesNotContain("secret", r.Project ?? ""));
    }

    // MARK: island

    [Fact]
    public void AWaitingCodexStaysOnTheIslandWhenClaudeFinishes()
    {
        var codex = S("codex", "Codex", 1);
        var claude = S("claude-code", "Claude Code", 2);
        var scan = Scan(codex, claude);
        var hooks = new Dictionary<string, HookState>
        {
            [codex.Key] = new("PermissionRequest", null, Now.AddMinutes(-3)),
            [claude.Key] = new("Stop", null, Now),
        };
        var queue = new AttentionQueue();
        IReadOnlyList<AttentionItem> Collect() => queue.Collect(scan, s => hooks.GetValueOrDefault(s.Key), _ => TimeSpan.FromMinutes(6), Now);

        var island = IslandModel.From(scan, Collect())!;
        Assert.Equal(codex.Key, island.Event!.Session.Key);
        Assert.Equal(1, island.More);
        Assert.StartsWith("Codex · ", island.Text);

        // looking (collecting any number of times) consumes nothing
        Assert.Equal(2, Collect().Count);

        // a session found closed goes at once, without waiting for the next scan
        var after = IslandModel.From(scan, Collect(), new HashSet<string> { codex.Key })!;
        Assert.Equal((claude.Key, AttentionKind.Finished, 0), (after.Event!.Session.Key, after.Event.Kind, after.More));
    }

    [Fact]
    public void TheIslandSummarisesWithoutAnEvent_AndHidesWithoutASession()
    {
        var island = IslandModel.From(Scan(S("codex", "Codex", 1), S("codex", "Codex", 2), S("gemini", "Gemini CLI", 3)), [])!;
        Assert.Null(island.Event);
        Assert.Equal((2, 3, 300L << 20), (island.Agents, island.Sessions, island.Bytes));
        Assert.Contains("300M", island.Text);
        Assert.Null(IslandModel.From(Scan(S("ollama", "Ollama", 1, AgentKind.Service)), []));
        Assert.Null(IslandModel.From(null, []));
    }

    [Fact]
    public void QuietCpuAloneIsNeverReportedAsAnEvent()
    {
        var scan = Scan(S("codex", "Codex", 1));
        var items = new AttentionQueue().Collect(scan, NoHook, _ => TimeSpan.FromHours(1), Now);
        Assert.Null(IslandModel.From(scan, items)!.Event);
    }

    // MARK: settings

    [Fact]
    public void AnOldSettingsFileKeepsEverythingAndStartsWithBothViewsOff()
    {
        var s = Settings.Parse("""{"ProtectedImages":["node.exe"],"Notifications":false,"AllMonitors":true,"Language":"tr","GlobalHotkey":false}""");
        Assert.False(s.AgentDock);
        Assert.False(s.StatusIsland);
        Assert.Null(s.DockPins);
        Assert.Equal(["node.exe"], s.ProtectedImages);
        Assert.True(!s.Notifications && s.AllMonitors && !s.GlobalHotkey && s.Language == "tr");
        Assert.False(Settings.Default.AgentDock || Settings.Default.StatusIsland);
    }

    [Theory]
    [InlineData("""["codex","CODEX",7,null,{"a":[1]},"","gemini"]""", "codex,gemini")]
    [InlineData("\"codex\"", null)]
    [InlineData("""{"codex":1}""", null)]
    [InlineData("null", null)]
    public void BadPinsNeverCostTheOtherSettings(string pins, string? expected)
    {
        var s = Settings.Parse("{\"ProtectedImages\":[\"node.exe\"],\"Notifications\":false,\"AgentDock\":true,\"DockPins\":" + pins + ",\"Language\":\"en\"}");
        Assert.Equal(expected, s.DockPins == null ? null : string.Join(',', s.DockPins));
        Assert.True(s.AgentDock && s.Language == "en" && s.ProtectedImages.Count == 1);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void TheTwoViewsAreSavedIndependently_AndPinsAreIdsInOrder(bool dock, bool island)
    {
        var json = JsonSerializer.Serialize(Settings.Default with { AgentDock = dock, StatusIsland = island, DockPins = ["gemini", "codex"] });
        var s = Settings.Parse(json);
        Assert.Equal((dock, island), (s.AgentDock, s.StatusIsland));
        Assert.Equal(["gemini", "codex"], s.DockPins);
        Assert.Contains("\"DockPins\":[\"gemini\",\"codex\"]", json);
    }

    // MARK: placement

    public static TheoryData<int, int, double> Screens() => new()
    {
        { 1920, 1080, 1.0 }, { 1920, 1200, 1.25 }, { 1920, 1080, 1.5 }, { 3840, 2160, 2.0 }, { 1024, 768, 1.0 }, { 1366, 768, 2.0 }, { 800, 600, 2.0 },
    };

    [Theory]
    [MemberData(nameof(Screens))]
    public void TheViewsStayInsideTheWorkAreaAtEveryScale(int width, int height, double scale)
    {
        var taskbar = (int)(48 * scale);
        var work = new PxRect(0, 0, width, height - taskbar);
        var slots = EdgeLayout.DockSlots(width, scale);
        var widest = slots * EdgeLayout.Cell + EdgeLayout.DockExtras + 2 * EdgeLayout.Pad;
        var dock = EdgeLayout.Place(work, scale, widest, EdgeLayout.DockHeight + 2 * EdgeLayout.Pad, top: false);
        var island = EdgeLayout.Place(work, scale, 360, EdgeLayout.IslandHeight + 2 * EdgeLayout.Pad, top: true);
        Assert.True(widest * scale <= width, "a full dock fits without being cut");
        Assert.Equal(work.Bottom, dock.Bottom);
        Assert.Equal(work.Y, island.Y);
        foreach (var r in new[] { dock, island })
        {
            Assert.True(r.X >= work.X && r.Right <= work.Right && r.Y >= work.Y && r.Bottom <= work.Bottom);
            Assert.True(Math.Abs(r.X - work.X - (work.Right - r.Right)) <= 1, "centred");
        }
        Assert.Equal((int)Math.Ceiling(64 * scale), dock.Height);
    }

    [Fact]
    public void AnAutoHidingTaskbarKeepsItsBandFree()
    {
        var screen = new PxRect(0, 0, 1920, 1080);
        var free = new PxRect(0, 0, 1920, 1032);
        Assert.Equal(free, EdgeLayout.ClearOfTaskbar(screen, screen, new PxRect(0, 1078, 1920, 48)));   // slid out
        Assert.Equal(free, EdgeLayout.ClearOfTaskbar(screen, screen, new PxRect(0, 1032, 1920, 48)));   // slid in
        Assert.Equal(free, EdgeLayout.ClearOfTaskbar(free, screen, new PxRect(0, 1032, 1920, 48)));     // always shown
        Assert.Equal(screen, EdgeLayout.ClearOfTaskbar(screen, screen, new PxRect(0, 0, 60, 1080)));    // at the side
        Assert.Equal(screen, EdgeLayout.ClearOfTaskbar(screen, screen, new PxRect(0, 0, 1920, 48)));    // at the top
    }

    [Theory]
    [InlineData(20, 3, 1)]     // half a cell in: rounds to the nearer gap
    [InlineData(-50, 3, 0)]
    [InlineData(500, 3, 3)]
    [InlineData(81, 3, 2)]
    public void ADropFindsTheNearestGap(double x, int pins, int gap) => Assert.Equal(gap, EdgeLayout.DropGap(x, pins));

    [Fact]
    public void CardsOpenTowardsTheRoomAndNeverLeaveTheScreen()
    {
        var work = new DipRect(0, 0, 1536, 912);
        var dock = new DipRect(700, 856, 40, 48);
        var island = new DipRect(700, 8, 130, 34);
        var (_, up) = EdgeLayout.PlaceCard(dock, work, 300, 200);
        Assert.Equal(dock.Y - 5 - 200, up);
        var (_, down) = EdgeLayout.PlaceCard(island, work, 300, 200);
        Assert.Equal(island.Bottom + 5, down);
        foreach (var x in new[] { -20.0, 0, 1500, 1600 })
        foreach (var h in new[] { 100.0, 895 })
        foreach (var y in new[] { 8.0, 860 })
        {
            var (cx, cy) = EdgeLayout.PlaceCard(new DipRect(x, y, 40, 40), work, 300, h);
            Assert.True(cx >= 0 && cx + 300 <= work.Right && cy >= 0 && cy + h <= work.Bottom);
        }
        var room = EdgeLayout.CardRoom(dock, work);
        var (_, top) = EdgeLayout.PlaceCard(dock, work, 300, room);
        Assert.True(top >= 0 && top + room <= dock.Y);   // the tallest card does not cover its opener
    }
}
