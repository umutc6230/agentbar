using System.Diagnostics;
using Xunit;

namespace AgentBar.Core.Tests;

/// The close pipeline and the scanner on a fake platform: what Linux / macOS now run instead of raw signals.
[Collection("platform backend")]
public sealed class PlatformPipelineTests : IDisposable
{
    static readonly int Session = Process.GetCurrentProcess().SessionId;   // Windows hosts: Guard checks the session
    readonly string dir = Path.Combine(Path.GetTempPath(), "agentbar-pipeline-" + Guid.NewGuid().ToString("N"));
    readonly string oldAudit = Audit.Path;
    readonly FakeBackend fake;
    readonly IDisposable scope;

    public PlatformPipelineTests()
    {
        Directory.CreateDirectory(dir);
        Audit.Path = Path.Combine(dir, "audit.jsonl");
        fake = new FakeBackend(dir);
        scope = PlatformBackend.Use(fake);
    }

    public void Dispose()
    {
        scope.Dispose();
        Audit.Path = oldAudit;
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }

    // unique pids and creation times so static per-process caches never see them twice
    static int nextPid = 910_000 + Random.Shared.Next(50_000);
    static ProcInfo Proc(string image, int parent = 1) =>
        new(Interlocked.Increment(ref nextPid), parent, 133_000_000_000_000_000 + nextPid, image, Session, 1, 0, 1 << 20, 1 << 20);

    ScanResult Scan() => Scanner.Run(Agents.Builtin, cpu: new CpuSampler());

    [Fact]
    public void ScannerMatchesExtensionlessUnixImages()
    {
        var node = Proc("node");
        fake.Add(node, "node /usr/lib/node_modules/@anthropic-ai/claude-code/cli.js");
        var s = Assert.Single(Scan().Sessions);
        Assert.Equal("claude-code", s.Agent);
        Assert.Equal(node.Pid, s.RootPid);
    }

    [Fact]
    public void GentleCloseGoesThroughBackendAndIsAudited()
    {
        var root = Proc("node");
        var child = Proc("esbuild", root.Pid);
        fake.Add(root, "node /usr/lib/node_modules/@anthropic-ai/claude-code/cli.js");
        fake.Add(child, "esbuild --service");
        fake.ExitOnGentle = true;
        var scan = Scan();
        var plan = Actions.Plan(root, "test", scan.Sessions[0].Key, scan, DateTime.UtcNow);
        Assert.Null(plan.Blocked);
        Assert.Equal(2, plan.Tree.Count);

        var (r, _) = Actions.Execute(plan, force: false, Scan);

        Assert.Equal(ActionResult.Success, r);
        Assert.Equal([root.Pid], fake.Gentle);
        Assert.Empty(fake.Forced);
        Assert.Equal(["started", "Success"], Audit.Read().Select(e => e.Result));
    }

    [Fact]
    public void ForceOnlyAfterGentleFailsAndBottomUp()
    {
        var root = Proc("node");
        var child = Proc("vite", root.Pid);
        fake.Add(root, "node /usr/lib/node_modules/@anthropic-ai/claude-code/cli.js");
        fake.Add(child, "node vite");
        var scan = Scan();
        var plan = Actions.Plan(root, "test", scan.Sessions[0].Key, scan, DateTime.UtcNow);

        Assert.Equal(ActionResult.NeedsForce, Actions.Execute(plan, force: false, Scan).Result);
        Assert.Empty(fake.Forced);

        Assert.Equal(ActionResult.Success, Actions.Execute(plan with { ExpiresUtc = DateTime.UtcNow.AddMinutes(1) }, force: true, Scan).Result);
        Assert.Equal([child.Pid, root.Pid], fake.Forced);
    }

    [Fact]
    public void NoAuditNoAction()
    {
        var root = Proc("node");
        fake.Add(root, "node /usr/lib/node_modules/@anthropic-ai/claude-code/cli.js");
        var scan = Scan();
        var plan = Actions.Plan(root, "test", scan.Sessions[0].Key, scan, DateTime.UtcNow);
        Audit.Path = dir;   // a directory: every write fails

        Assert.Equal(ActionResult.Blocked, Actions.Execute(plan, force: true, Scan).Result);
        Assert.Empty(fake.Forced);
        Assert.Empty(fake.Gentle);
    }

    [Fact]
    public void AnotherLiveSessionBlocksTheClose()
    {
        var a = Proc("node");
        var shared = Proc("mcp-server", a.Pid);
        fake.Add(a, "node /usr/lib/node_modules/@anthropic-ai/claude-code/cli.js");
        fake.Add(shared, "mcp-server");
        var scan = Scan();
        // closing the child alone, not as part of its session: it belongs to a live agent
        var plan = Actions.Plan(shared, "test", null, scan, DateTime.UtcNow);
        Assert.NotNull(plan.Blocked);
    }

    const string ClaudeCmd = "node /usr/lib/node_modules/@anthropic-ai/claude-code/cli.js", McpCmd = "node /x/node_modules/@playwright/mcp/cli.js";

    [Fact]
    public void ASessionClosesWithTheMcpServersItStarted()
    {
        ProcInfo claude = Proc("node"), sh = Proc("sh", claude.Pid), mcp = Proc("node", sh.Pid), browser = Proc("chrome", mcp.Pid);
        fake.Add(claude, ClaudeCmd);
        fake.Add(sh, "sh");
        fake.Add(mcp, McpCmd);
        fake.Add(browser, "chrome");
        var scan = Scan();
        var server = Assert.Single(scan.Sessions, s => s.Agent == "mcp-server");
        var session = Assert.Single(scan.Sessions, s => s.Agent == "claude-code");
        Assert.Equal(session.Key, server.Owner);
        Assert.Equal("Claude Code", server.Launcher);

        var plan = Actions.Plan(claude, "test", session.Key, scan, DateTime.UtcNow);
        Assert.Equal(4, plan.Tree.Count);
        Assert.Equal(ActionResult.Success, Actions.Execute(plan, force: true, Scan).Result);
        // the same server is never closed on behalf of someone else
        Assert.NotNull(Guard.Blocked(mcp, new ProcDetail("x", null, false), scan, "other"));
        Assert.NotNull(Guard.Blocked(mcp, new ProcDetail("x", null, false), scan, null));
    }

    [Fact]
    public void AModelServerStartedFromTheSessionKeepsRunning()
    {
        ProcInfo claude = Proc("node"), lms = Proc("lms", claude.Pid), worker = Proc("worker", lms.Pid);
        fake.Add(claude, ClaudeCmd);
        fake.Add(lms, "lms server");
        fake.Add(worker, "worker");
        var scan = Scan();
        var plan = Actions.Plan(claude, "test", scan.Sessions.Single(s => s.Agent == "claude-code").Key, scan, DateTime.UtcNow);
        Assert.Equal([claude.Pid], plan.Tree.Select(p => p.Pid));
        Assert.Equal(ActionResult.Success, Actions.Execute(plan, force: true, Scan).Result);
        Assert.Equal([claude.Pid], fake.Forced);
    }

    [Fact]
    public void AnotherAgentInsideTheSessionStillBlocksIt()
    {
        ProcInfo claude = Proc("node"), codex = Proc("node", claude.Pid);
        fake.Add(claude, ClaudeCmd);
        fake.Add(codex, "node /x/node_modules/@openai/codex/bin/codex.js");
        var scan = Scan();
        var plan = Actions.Plan(claude, "test", scan.Sessions.Single(s => s.Agent == "claude-code").Key, scan, DateTime.UtcNow);
        Assert.Equal(ActionResult.Blocked, Actions.Execute(plan, force: true, Scan).Result);
        Assert.Empty(fake.Forced);
    }

    [Fact]
    public void AnMcpServerIsIdleOnlyOnceItsSessionIsGoneAndThenALeftover()
    {
        ProcInfo claude = Proc("node"), mcp = Proc("node", claude.Pid);
        fake.Add(claude, ClaudeCmd);
        fake.Add(mcp, McpCmd);
        var settings = Settings.Default with { AutoCloseIdle = true, AutoCloseServices = true };
        List<string> Offered(ScanResult scan) => [.. new AutoIdleTracker().SelectCandidates(
            scan with { Sessions = [.. scan.Sessions.Select(s => s with { Cpu = 0 })] }, settings, _ => TimeSpan.FromHours(2), _ => null, _ => null, DateTime.UtcNow).Select(c => c.Session.Agent)];
        var residues = new ResidueTracker();
        var t0 = DateTime.UtcNow;

        var live = Scan();
        Assert.Equal(["claude-code"], Offered(live));
        Assert.Empty(PanelRows.IdleServices(live, _ => TimeSpan.FromHours(2), _ => null));
        Assert.Empty(residues.Update(live, t0));

        fake.Exit(claude);
        var after = Scan();
        Assert.Equal(["mcp-server"], Offered(after));
        residues.Update(after, t0);
        var left = Assert.Single(residues.Update(after, t0 + ResidueTracker.Grace));
        Assert.Equal(mcp.Id, left.Proc.Id);
        var key = after.Sessions.Single().Key;
        Assert.Null(Actions.Plan(mcp, "test", key, after, DateTime.UtcNow).Blocked);
    }

    [Fact]
    public void EstablishedClientsReachTheBusyCheckButNotThePortList()
    {
        var lms = Proc("lms");
        fake.Add(lms, "lms server");
        Endpoint Tcp(int port, int remote, TcpState state) => new(Proto.Tcp, System.Net.IPAddress.Loopback, port, System.Net.IPAddress.Loopback, remote, state, lms.Pid);
        fake.Sockets = [Tcp(1234, 0, TcpState.Listen), Tcp(1234, 50001, TcpState.TimeWait)];
        var quiet = Scan();
        Assert.False(AutoIdleTracker.IsServiceBusy(quiet.Sessions[0], quiet, null));

        fake.Sockets = [Tcp(1234, 0, TcpState.Listen), Tcp(1234, 50001, TcpState.Established)];
        var busy = Scan();
        Assert.True(AutoIdleTracker.IsServiceBusy(busy.Sessions[0], busy, null));
        Assert.Equal(1234, Assert.Single(busy.Sessions[0].Ports).Port);

        // both ends are its own: nobody else is using it
        fake.Sockets = [Tcp(1234, 50001, TcpState.Established), Tcp(50001, 1234, TcpState.Established)];
        var self = Scan();
        Assert.False(AutoIdleTracker.IsServiceBusy(self.Sessions[0], self, null));
    }

    static Watcher NewWatcher() => new(a =>
    {
        try { a(); return Task.CompletedTask; }
        catch (Exception e) { return Task.FromException(e); }
    }, a => a()) { Interval = TimeSpan.FromMilliseconds(20) };

    [Fact]
    public async Task AFailingHandlerOrALockedAuditLogDoesNotStopScanning()
    {
        var oldLog = Log.Path;
        Log.Path = Path.Combine(dir, "test.log");
        File.WriteAllText(Audit.Path, "");
        using var locked = File.Open(Audit.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var w = NewWatcher();
        var scans = 0;
        var enough = new TaskCompletionSource();
        w.Changed += () => throw new InvalidOperationException("one bad render");
        w.Changed += () => { if (++scans == 5) enough.TrySetResult(); };
        try
        {
            w.Start();
            await enough.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally
        {
            w.Stop();
            Log.Path = oldLog;
        }
    }

    [Fact]
    public void TimeNobodyWatchedIsNotIdleTime()
    {
        var claude = Proc("node");
        fake.Add(claude, ClaudeCmd);
        var scan = Scan();
        var key = scan.Sessions[0].Key;
        var now = DateTime.UtcNow;
        var w = NewWatcher();
        // idle for 10 min, then the PC sleeps for 8 h
        for (var m = 0; m <= 10; m++) w.Track(scan, now.AddHours(-8).AddMinutes(m - 10));
        w.Track(scan, now);
        Assert.InRange(w.IdleFor(key)!.Value.TotalMinutes, 9.5, 11);
        w.Stop();
    }

    [Fact]
    public void AQuickRestartKeepsIdleTimeALongGapDoesNot()
    {
        var now = DateTime.UtcNow;
        var s = new SavedState([], null, new() { ["k"] = now.AddMinutes(-40) }, now.AddMinutes(-2));
        Assert.Equal(now.AddMinutes(-38), s.ResumeIdle("k", now));
        Assert.Null(s.ResumeIdle("other", now));
        Assert.Null((s with { SavedUtc = now.AddHours(-3) }).ResumeIdle("k", now));
        Assert.Null((s with { SavedUtc = null }).ResumeIdle("k", now));
    }

    sealed class FakeBackend(string dir) : IPlatformBackend
    {
        public List<Endpoint> Sockets = [];
        public void Exit(ProcInfo p) { lock (procs) procs.RemoveAll(x => x.Id == p.Id); }
        readonly List<ProcInfo> procs = [];
        readonly Dictionary<int, string> cmd = [];
        public bool ExitOnGentle;
        public readonly List<int> Gentle = [], Forced = [];

        public void Add(ProcInfo p, string commandLine)
        {
            lock (procs) procs.Add(p);
            cmd[p.Pid] = commandLine;
        }

        public string Name => "Fake";
        public string DataDirectory => dir;
        public string ConfigDirectory => dir;
        public List<ProcInfo> SnapshotProcesses() { lock (procs) return [.. procs]; }

        public ProcDetail? ReadProcessDetails(ProcId id)
        {
            lock (procs)
                return procs.FirstOrDefault(p => p.Id == id) is { } p ? new ProcDetail("/usr/bin/" + p.Image, cmd[p.Pid], false) : null;
        }

        public List<Endpoint> SnapshotPorts() => Sockets;
        public SystemMemory ReadSystemMemory() => new(16L << 30, 8L << 30, 8L << 30, 32L << 30);
        public bool IsElevated(ProcId id) => false;
        public bool IsProtectedSystemImage(string image) => false;
        public bool OwnedByOtherUser(ProcId id) => false;

        public bool RequestGentleClose(ProcId target, IReadOnlyList<ProcId> tree, string? helperExe = null)
        {
            Gentle.Add(target.Pid);
            if (ExitOnGentle) lock (procs) procs.RemoveAll(p => tree.Contains(p.Id));
            return true;
        }

        public bool ForceTerminate(ProcId id)
        {
            Forced.Add(id.Pid);
            lock (procs) return procs.RemoveAll(p => p.Id == id) > 0;
        }
    }
}

public sealed class UidTests
{
    [Fact]
    public void ParsesRealUid()
    {
        Assert.Equal(1000u, LinuxPlatformBackend.ParseRealUid("Name:\tclaude\nUid:\t1000\t0\t0\t0\n"));
        Assert.Equal(0u, LinuxPlatformBackend.ParseRealUid("Uid:\t0\t0\t0\t0"));
        Assert.Null(LinuxPlatformBackend.ParseRealUid("Name:\tx\n"));
    }
}

public sealed class SettingsParseTests
{
    [Fact]
    public void MissingListBecomesEmpty()
    {
        var s = Settings.Parse("""{"Appearance":"light"}""");
        Assert.Empty(s.ProtectedImages);
        Assert.Equal("light", s.Appearance);
        Assert.Same(Settings.Default, Settings.Parse("null"));
    }
}
