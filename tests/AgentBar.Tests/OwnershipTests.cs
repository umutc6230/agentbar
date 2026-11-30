using System.Diagnostics;

namespace AgentBar.Tests;

public class OwnershipTests
{
    const long MB = 1 << 20;

    // pid, parent, created, image, private MB
    static ProcInfo P(int pid, int parent, long created, string image, long privMb = 100) =>
        new(pid, parent, created, image, 1, 1, 0, privMb * MB / 2, privMb * MB);

    static readonly ProcInfo Terminal = P(10, 4, 100, "WindowsTerminal.exe");
    static readonly ProcInfo Claude = P(20, 10, 200, "claude.exe", 500);
    static readonly ProcInfo Bash = P(21, 20, 210, "bash.exe", 10);
    static readonly ProcInfo Vite = P(22, 21, 220, "node.exe", 200);
    static readonly ProcInfo Esbuild = P(23, 22, 230, "esbuild.exe", 50);
    static readonly ProcInfo Codex = P(30, 21, 300, "codex.exe", 300);     // started from Claude's shell
    static readonly ProcInfo CodexShell = P(31, 30, 310, "pwsh.exe", 40);
    static readonly ProcInfo Mcp = P(24, 20, 240, "node.exe", 80);          // Claude's MCP server

    static ProcTree Tree(params ProcInfo[] ps) => new(ps);

    [Fact]
    public void BuildsTheTreeFromParentLinks()
    {
        var t = Tree(Terminal, Claude, Bash, Vite, Esbuild);
        Assert.Equal([Bash], t.Children(Claude.Id));
        Assert.Equal(Claude, t.Parent(Bash));
        Assert.Equal(
            new[] { Bash, Vite, Esbuild }.Select(p => p.Pid).Order(),
            t.Descendants(Claude.Id).Select(p => p.Pid).Order());
        Assert.False(t.IsOrphan(Esbuild));
    }

    [Fact]
    public void PidReuseMakesAnOrphanNotAChild()
    {
        // vite's parent bash (21) exited; a newer process got PID 21
        var newcomer = P(21, 4, 9_999, "notepad.exe");
        var t = Tree(Terminal, Claude, newcomer, Vite, Esbuild);

        Assert.Null(t.Parent(Vite));
        Assert.True(t.IsOrphan(Vite));
        Assert.Empty(t.Children(newcomer.Id));
        Assert.Equal([Esbuild], t.Descendants(Vite.Id));
    }

    [Fact]
    public void NestedAgentOwnsItsOwnSubtree()
    {
        var t = Tree(Terminal, Claude, Bash, Vite, Codex, CodexShell);
        var a = Ownership.Assign(t, [("claude", Claude.Id), ("codex", Codex.Id)]);

        Assert.Equal(new[] { 20, 21, 22 }, a.BySession["claude"].Select(p => p.Pid).Order());
        Assert.Equal(new[] { 30, 31 }, a.BySession["codex"].Select(p => p.Pid).Order());
        Assert.Empty(a.Shared);
        Assert.Equal((500 + 10 + 200 + 300 + 40) * MB, a.TotalPrivateBytes);
    }

    [Fact]
    public void SharedMcpIsMarkedAndCountedOnce()
    {
        var t = Tree(Terminal, Claude, Bash, Mcp, Codex, CodexShell);
        var a = Ownership.Assign(t, [("claude", Claude.Id), ("codex", Codex.Id)], [("codex", Mcp.Id)]);

        Assert.Contains(Mcp, a.BySession["claude"]);
        Assert.Contains(Mcp, a.BySession["codex"]);
        Assert.Equal([Mcp.Id], a.Shared);
        // each session shows it, the total counts it once
        Assert.Equal((300 + 40 + 80) * MB, a.PrivateBytes("codex"));
        Assert.Equal((500 + 10 + 80 + 300 + 40) * MB, a.TotalPrivateBytes);
        Assert.Equal(a.TotalPrivateBytes / 2, a.TotalWorkingSet);
    }

    [Fact]
    public void ExitedRootAndUnknownAssociationAreIgnored()
    {
        var t = Tree(Terminal, Bash);
        var a = Ownership.Assign(t, [("claude", Claude.Id)], [("claude", Mcp.Id)]);
        Assert.Empty(a.BySession);
        Assert.Equal(0, a.TotalPrivateBytes);
        Assert.Equal(0, a.PrivateBytes("claude"));
    }

    [Fact]
    public void RealChildShowsUpUnderUs()
    {
        using var child = Process.Start(new ProcessStartInfo("ping.exe", "-n 30 127.0.0.1")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
        })!;
        try
        {
            var t = new ProcTree(Processes.Snapshot());
            var me = t.Get(Processes.Snapshot().Single(p => p.Pid == Environment.ProcessId).Id)!;
            Assert.Contains(t.Children(me.Id), p => p.Pid == child.Id);
            var a = Ownership.Assign(t, [("test", me.Id)]);
            Assert.Contains(a.BySession["test"], p => p.Pid == child.Id);
        }
        finally
        {
            child.Kill();   // our own fixture process, nothing else
            child.WaitForExit();
        }
    }
}
