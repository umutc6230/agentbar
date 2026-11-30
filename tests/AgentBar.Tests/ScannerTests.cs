using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace AgentBar.Tests;

public class ScannerTests
{
    static ProcInfo P(string image, int pid, int parent, long created) => new(pid, parent, created, image, 1, 1, 0, 0, 0);

    static Signature Sig(string id, bool groupByParent = false) =>
        new(id, id, AgentKind.Agent, ["x.exe"], GroupByParent: groupByParent);

    [Fact]
    public void GroupByParentMergesSiblingsOnlyForThatAgent()
    {
        // as seen on Windows: app-server's parent is a ChatGPT.exe helper, exec-server's the main ChatGPT.exe
        var explorer = P("explorer.exe", 9, 0, 1);
        var chatgpt = P("ChatGPT.exe", 1, 9, 10);
        var chatgptHelper = P("ChatGPT.exe", 7, 1, 15);
        var appServer = P("codex.exe", 2, 7, 20);
        var execServer = P("codex.exe", 3, 1, 30);
        var otherChatgpt = P("ChatGPT.exe", 8, 9, 12);   // a second app instance: its own session
        var otherCodex = P("codex.exe", 10, 8, 40);
        var claudeHost = P("claude.exe", 4, 0, 10);
        var claudeA = P("claude.exe", 5, 4, 20);
        var claudeB = P("claude.exe", 6, 4, 30);
        var tree = new ProcTree([explorer, chatgpt, chatgptHelper, appServer, execServer, otherChatgpt, otherCodex,
            claudeHost, claudeA, claudeB]);
        var codex = new AgentMatch(Sig("codex", groupByParent: true), false);
        var claude = new AgentMatch(Sig("claude-code"), false);

        var groups = Sessions.Group(tree,
            [(execServer, codex), (appServer, codex), (otherCodex, codex), (claudeA, claude), (claudeB, claude)]);

        var c = Assert.Single(groups, g => g.Root == appServer);   // the older one leads
        Assert.Equal([execServer], c.ExtraRoots);
        Assert.Single(groups, g => g.Root == otherCodex && g.ExtraRoots.Count == 0);
        Assert.Equal(2, groups.Count(g => g.Match.Signature.Id == "claude-code"));
    }

    [Fact]
    public void ScanShowsOurChildAndPortUnderOurSession()
    {
        // make this test process an "agent" so its child and its port must show up in its session
        using var me = Process.GetCurrentProcess();
        var sig = new Signature("test-agent", "Test agent", AgentKind.Agent, [me.ProcessName + ".exe"]);
        using var child = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
        })!;
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var scan = Scanner.Run([sig], cpuIntervalMs: 200);

            var s = Assert.Single(scan.Sessions, x => x.RootPid == Environment.ProcessId);
            Assert.Equal("test-agent", s.Agent);
            Assert.True(s.ImageOnly);
            Assert.Contains(s.Processes, p => p.Pid == child.Id && p.ParentPid == Environment.ProcessId);
            Assert.Contains(s.Ports, p => p.Port == port && p.Proto == "tcp" && p.Class == AddressClass.Loopback);
            Assert.True(s.PrivateBytes > 0);
            Assert.True(scan.System.AgentPrivateBytes >= s.PrivateBytes);
            Assert.InRange(scan.System.AvailablePhysical, 1, scan.System.TotalPhysical);
            Assert.Null(scan.System.Capacity.Sessions);   // no session history yet

            var json = Program.ToJson(scan);
            Assert.Contains("\"agent\": \"test-agent\"", json);
            Assert.DoesNotContain("-n 30", json);          // command lines never leave the scanner
            Assert.DoesNotContain("commandLine", json, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            listener.Stop();
            child.Kill();   // our own fixture process, nothing else
            child.WaitForExit();
        }
    }

    [Fact]
    public void BuiltinScanOfThisMachineFindsNoSessionTwice()
    {
        var scan = Scanner.Run(cpuIntervalMs: 200);
        Assert.Equal(scan.Sessions.Count, scan.Sessions.Select(s => s.Key).Distinct().Count());
        Assert.All(scan.Sessions, s => Assert.Equal(s.RootPid, s.Processes[0].Pid));
        Assert.True(scan.System.AgentPrivateBytes <= scan.Sessions.Sum(s => s.PrivateBytes));
    }
}
