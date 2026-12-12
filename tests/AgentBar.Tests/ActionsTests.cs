using System.Diagnostics;

namespace AgentBar.Tests;

public class ResidueTests
{
    const long GiB = 1L << 30;
    static readonly int Session = Process.GetCurrentProcess().SessionId;

    static ProcInfo P(int pid, int parent, long created, string image = "node.exe") => new(pid, parent, created, image, Session, 1, 0, 0, 1 << 20);

    static ProcessView V(ProcInfo p) => new(p.Pid, p.ParentPid, p.CreateTime, p.Image, 0, p.PrivateBytes, 0, false);

    static SessionView S(string key, AgentKind kind, params ProcInfo[] procs) =>
        new(key, "claude-code", "Claude Code", kind, false, procs[0].Pid, DateTime.UtcNow, null, 0, 0, 0, [.. procs.Select(V)], []);

    static ScanResult Scan(IReadOnlyList<ProcInfo> all, params SessionView[] sessions) =>
        new(DateTime.UtcNow, 1, all.Count, new SystemView(16 * GiB, 8 * GiB, 0, 32 * GiB, 0, 0, 0, new CapacityEstimate(null, 2 * GiB, 0, 0, null)), sessions)
        {
            All = all,
            Endpoints = [new Endpoint(Proto.Tcp, System.Net.IPAddress.Loopback, 5173, System.Net.IPAddress.Any, 0, TcpState.Listen, 22)],
        };

    static readonly ProcInfo Term = P(10, 4, 100, "WindowsTerminal.exe");
    static readonly ProcInfo Claude = P(20, 10, 200, "claude.exe");
    static readonly ProcInfo Cmd = P(21, 20, 210, "cmd.exe");
    static readonly ProcInfo Vite = P(22, 21, 220);
    static readonly ProcInfo Esbuild = P(23, 22, 230, "esbuild.exe");

    [Fact]
    public void DescendantMustStillBeOwnedAccessibleAndInTree()
    {
        var plan = new ActionPlan(Guid.NewGuid(), Claude, [Claude, Vite], [], "test", "c", DateTime.UtcNow.AddMinutes(1), null);
        var scan = Scan([Claude, Cmd, Vite], S("c", AgentKind.Agent, Claude, Vite));
        ProcDetail Read(ProcId _) => new("test", null, false);
        Assert.NotNull(Actions.CheckTree(plan, scan, null, _ => new(null, null, true)));
        Assert.NotNull(Actions.CheckTree(plan, scan, new HashSet<string> { Vite.Image }, Read));
        Assert.NotNull(Actions.CheckTree(plan, Scan([Claude, Vite]), null, Read));
        Assert.NotNull(Actions.CheckTree(plan, Scan([Claude, Cmd, Vite], S("other", AgentKind.Agent, Vite)), null, Read));
    }

    [Fact]
    public void LeftoverAppearsOnlyAfterTheGracePeriod()
    {
        var t = new ResidueTracker();
        var t0 = DateTime.UtcNow;
        Assert.Empty(t.Update(Scan([Term, Claude, Cmd, Vite, Esbuild], S("c", AgentKind.Agent, Claude, Cmd, Vite, Esbuild)), t0));

        // claude and its cmd exit; vite and its esbuild live on
        var after = new[] { Term, Vite, Esbuild };
        Assert.Empty(t.Update(Scan(after), t0.AddSeconds(5)));
        var found = t.Update(Scan(after), t0.AddSeconds(5) + ResidueTracker.Grace);

        var r = Assert.Single(found);   // esbuild is listed under vite, not twice
        Assert.Equal(Vite, r.Proc);
        Assert.Equal(75, r.Score);       // seen under the agent 50 + orphan 15 + port 10
        Assert.Equal([5173], r.Ports);
    }

    [Fact]
    public void LiveSessionsServicesAndProtectedImagesAreNeverLeftovers()
    {
        var t = new ResidueTracker();
        var t0 = DateTime.UtcNow;
        var other = P(30, 10, 300, "codex.exe");
        t.Update(Scan([Term, Claude, Cmd, Vite], S("c", AgentKind.Agent, Claude, Cmd, Vite)), t0);
        // vite is now owned by another live session (shared)
        var later = Scan([Term, Vite, other], S("x", AgentKind.Agent, other, Vite));
        Assert.Empty(t.Update(later, t0.AddMinutes(5)));

        var t2 = new ResidueTracker();
        var conhost = P(24, 20, 240, "conhost.exe");
        t2.Update(Scan([Term, Claude, conhost], S("c", AgentKind.Agent, Claude, conhost)), t0);
        Assert.Empty(t2.Update(Scan([Term, conhost]), t0.AddMinutes(5)));
    }

    [Fact]
    public void GuardsBlockWhatMustNotClose()
    {
        var all = new[] { Term, Claude, Vite };
        var scan = Scan(all, S("c", AgentKind.Agent, Claude, Vite));
        var alive = new ProcDetail("x", null, false);
        Assert.NotNull(Guard.Blocked(Term, alive, scan, null));                       // terminal: protected
        Assert.NotNull(Guard.Blocked(Vite, alive, scan, null));                       // owned by a live session
        Assert.Null(Guard.Blocked(Vite, alive, scan, "c"));                           // ...unless that session is the one being closed
        Assert.NotNull(Guard.Blocked(Vite, null, scan, "c"));                         // gone or reused PID
        Assert.NotNull(Guard.Blocked(Vite, new ProcDetail(null, null, true), scan, "c"));
        Assert.NotNull(Guard.Blocked(Vite with { Pid = Environment.ProcessId }, alive, scan, "c"));
        Assert.NotNull(Guard.Blocked(Vite, alive, scan, "c", new HashSet<string>(["node.exe"], StringComparer.OrdinalIgnoreCase)));
    }

    [Fact]
    public void ClaudeCodeSessionRootIsClosable()
    {
        // claude.exe is both Claude Code and (capitalised) the Claude desktop app: the name alone must not protect it
        var scan = Scan([Term, Claude, Cmd], S("c", AgentKind.Agent, Claude, Cmd));
        Assert.Null(Guard.Blocked(Claude, new ProcDetail("x", null, false), scan, "c"));
        Assert.False(Guard.AlwaysProtected(Claude with { Image = "Claude.exe" }));
        Assert.False(Guard.AlwaysProtected(Claude with { Image = "codex.exe" }));
        Assert.True(Guard.AlwaysProtected(Claude with { Image = "Antigravity.exe" }));   // the IDE itself is never a target
        Assert.False(Guard.AlwaysProtected(Claude with { Image = "language_server.exe" }));
    }

    [Fact]
    public void AServiceClosesOnlyWhenChosenOnPurpose()
    {
        var ollama = P(40, 10, 400, "ollama.exe");
        var runner = P(41, 40, 410, "ollama.exe");
        var scan = Scan([Term, Claude, ollama, runner], S("c", AgentKind.Agent, Claude), S("svc", AgentKind.Service, ollama, runner));
        var alive = new ProcDetail("x", null, false);
        Assert.NotNull(Guard.Blocked(ollama, alive, scan, null));      // never by accident
        Assert.NotNull(Guard.Blocked(ollama, alive, scan, "c"));       // nor as part of an agent session
        Assert.Null(Guard.Blocked(ollama, alive, scan, "svc"));        // the user picked this service
        Assert.True(Guard.AlwaysProtected(ollama));                     // and it is never a leftover
        Assert.NotNull(Guard.Blocked(Term, alive, scan, "svc"));       // the shell stays protected even then
    }
}

/// Real processes: only ping.exe children this test starts itself.
/// Shares the static Audit.Path with CleanupTests: never in parallel, or one class resets it to the real log while the other writes.
[Collection("audit")]
public class ActionsTests : IDisposable
{
    readonly string auditDir = Path.Combine(Path.GetTempPath(), "agentbar-test-" + Guid.NewGuid().ToString("N"));
    readonly string oldAudit = Audit.Path;

    public ActionsTests() => Audit.Path = Path.Combine(auditDir, "audit.jsonl");

    public void Dispose() => Audit.Path = oldAudit;

    static Process Ping() => Process.Start(new ProcessStartInfo("ping.exe", "-n 60 127.0.0.1")
    {
        CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
    })!;

    static ScanResult ScanOnly(ProcInfo target) => Scanner.Run([new Signature("none", "none", AgentKind.Agent, ["no-such.exe"])], cpuIntervalMs: 0) with { };

    [Fact]
    public void ForceCloseEndsOnlyThePlannedProcessAndIsAudited()
    {
        using var child = Ping();
        try
        {
            var scan = ScanOnly(null!);
            var target = scan.All.Single(p => p.Pid == child.Id);
            var plan = Actions.Plan(target, "test", null, scan, DateTime.UtcNow);
            // Hosted Windows runners launch elevated children. Even our fixture must be refused there.
            if (Security.IsElevated(child.Id))
            {
                Assert.NotNull(plan.Blocked);
                Assert.Equal(ActionResult.Blocked, Actions.Execute(plan, force: true, () => ScanOnly(target)).Result);
                Assert.False(child.HasExited);
                Assert.DoesNotContain(Audit.Read(), entry => entry.Pid == child.Id && entry.Result == "started");
                return;
            }
            Assert.Null(plan.Blocked);
            var (r, _) = Actions.Execute(plan, force: true, () => ScanOnly(target));
            Assert.Equal(ActionResult.Success, r);
            Assert.True(child.WaitForExit(3000));
            var log = Audit.Read();
            Assert.Contains(log, e => e.Pid == child.Id && e.Result == "started");
            Assert.Contains(log, e => e.Pid == child.Id && e.Result == "Success");
            Assert.DoesNotContain(log, e => e.Detail.Contains("-n 60"));   // no command lines
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    [Fact]
    public void ExpiredOrChangedPlansDoNothing()
    {
        using var child = Ping();
        try
        {
            var scan = ScanOnly(null!);
            var target = scan.All.Single(p => p.Pid == child.Id);
            var plan = Actions.Plan(target, "test", null, scan, DateTime.UtcNow);
            Assert.Equal(ActionResult.Expired, Actions.Execute(plan with { ExpiresUtc = DateTime.UtcNow.AddSeconds(-1) }, true, () => scan).Result);
            // same PID, different creation time: a reused PID must never be hit
            var reused = plan with { Target = target with { CreateTime = target.CreateTime + 1 } };
            Assert.Equal(ActionResult.AlreadyExited, Actions.Execute(reused, true, () => scan).Result);
            Assert.False(child.HasExited);
        }
        finally
        {
            child.Kill();
        }
    }

    [Fact]
    public void NoAuditNoAction()
    {
        using var child = Ping();
        try
        {
            var scan = ScanOnly(null!);
            var target = scan.All.Single(p => p.Pid == child.Id);
            var plan = Actions.Plan(target, "test", null, scan, DateTime.UtcNow);
            Directory.CreateDirectory(auditDir);
            Audit.Path = auditDir;   // a directory: every write fails
            var (r, _) = Actions.Execute(plan, true, () => scan);
            Assert.Equal(ActionResult.Blocked, r);
            Thread.Sleep(300);
            Assert.False(child.HasExited);
        }
        finally
        {
            child.Kill();
        }
    }

    [Fact]
    public void GentleCloseFallsBackToForce()
    {
        using var child = Ping();   // its own hidden console, nothing else attached
        try
        {
            var scan = ScanOnly(null!);
            var target = scan.All.Single(p => p.Pid == child.Id);
            var plan = Actions.Plan(target, "test", null, scan, DateTime.UtcNow);
            // Hosted Windows runners launch elevated children. Even our fixture must be refused there.
            if (Security.IsElevated(child.Id))
            {
                Assert.NotNull(plan.Blocked);
                Assert.Equal(ActionResult.Blocked, Actions.Execute(plan, force: false, () => ScanOnly(target)).Result);
                Assert.False(child.HasExited);
                Assert.DoesNotContain(Audit.Read(), entry => entry.Pid == child.Id && entry.Result == "started");
                return;
            }
            var exe = Path.Combine(AppContext.BaseDirectory, "AgentBar.exe");
            var (r, _) = Actions.Execute(plan, force: false, () => scan, exe);
            // a process whose ancestor was started in a new process group inherits "ignore Ctrl+C" (the test
            // runner is one): then the gentle step reports NeedsForce and the second confirmation closes it
            Assert.Contains(r, new[] { ActionResult.Success, ActionResult.NeedsForce });
            if (r == ActionResult.NeedsForce)
                Assert.Equal(ActionResult.Success, Actions.Execute(plan with { ExpiresUtc = DateTime.UtcNow.AddMinutes(1) }, true, () => scan).Result);
            Assert.True(child.WaitForExit(3000));
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    [Fact]
    public void HelperRefusesASharedConsole()
    {
        using var child = Ping();
        try
        {
            var target = Processes.Snapshot().Single(p => p.Pid == child.Id);
            // allowed list without the target itself: the console holds a process outside the plan
            var code = Actions.CtrlCHelperExit(Path.Combine(AppContext.BaseDirectory, "AgentBar.exe"), target, [1]);
            Assert.Equal(3, code);
            Thread.Sleep(300);
            Assert.False(child.HasExited);
        }
        finally
        {
            child.Kill();
        }
    }

    [Fact]
    public void AuditPrunesOldEntries()
    {
        var now = DateTime.UtcNow;
        Audit.Write(new AuditEntry(now.AddDays(-40), "close", "a.exe", 1, 1, "Success", ""));
        Audit.Write(new AuditEntry(now, "close", "b.exe", 2, 2, "Success", ""));
        Assert.Equal(1, Audit.Prune(now));
        Assert.Equal("b.exe", Assert.Single(Audit.Read()).Image);
    }
}
