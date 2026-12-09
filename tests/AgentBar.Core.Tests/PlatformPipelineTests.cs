using System.Diagnostics;
using Xunit;

namespace AgentBar.Core.Tests;

/// The close pipeline and the scanner on a fake platform: what Linux / macOS now run instead of raw signals.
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

    sealed class FakeBackend(string dir) : IPlatformBackend
    {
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

        public List<Endpoint> SnapshotPorts() => [];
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
