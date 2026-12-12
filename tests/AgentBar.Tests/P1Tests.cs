using System.Text.Json.Nodes;

namespace AgentBar.Tests;

[CollectionDefinition("isolated hook environment", DisableParallelization = true)]
public class HookEnvironmentCollection { }

[Collection("isolated hook environment")]
public class P1Tests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "agentbar-p1-" + Guid.NewGuid().ToString("N"));

    public P1Tests() => Directory.CreateDirectory(dir);

    public void Dispose()
    {
        try { Directory.Delete(dir, true); } catch (Exception) { }
    }

    static SessionView S(double cpu = 0) => new("k", "claude-code", "Claude Code", AgentKind.Agent, false, 1, DateTime.UtcNow, null, cpu, 1 << 20, 0, [], []);

    [Fact]
    public void NotificationMeansWaitingAndBeatsEverythingElse()
    {
        var waiting = new HookState("Notification", @"C:\work\agentbar", DateTime.UtcNow);
        Assert.Equal(SessionState.Waiting, PanelRows.State(S(cpu: 30), TimeSpan.FromHours(1), waiting));
        var tags = PanelRows.Tags(S(), TimeSpan.FromHours(1), waiting, sameProject: 2);
        Assert.Equal(Severity.Danger, tags[0].Sev);
        Assert.Contains(tags, t => t.Text.Contains("agentbar"));
        Assert.Contains(tags, t => t.Sev == Severity.Warn && t.Text.Contains('2'));
        Assert.Equal(SessionState.Idle, PanelRows.State(S(), TimeSpan.FromHours(1), waiting with { Event = "Stop" }));
    }

    [Fact]
    public void InstallerKeepsOtherHooksAndRemovesOnlyOurs()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, """
            {
              // the user's own settings
              "model": "opus",
              "statusLine": { "type": "command", "command": "LimitBar.exe --statusline" },
              "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "my-hook.cmd" } ] } ],
                         "Notification": [ { "hooks": [ { "type": "command", "command": "notify.cmd" } ] } ] }
            }
            """);
        HookInstaller.Install(@"C:\Apps\AgentBar.exe", path);
        HookInstaller.Install(@"C:\Apps\AgentBar.exe", path);   // twice: no duplicates
        var root = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal("opus", root["model"]!.GetValue<string>());
        Assert.Contains("LimitBar", root["statusLine"]!.ToJsonString());
        Assert.Equal(2, root["hooks"]!["Notification"]!.AsArray().Count);
        Assert.Single(root["hooks"]!["Stop"]!.AsArray().Where(x => x!.ToJsonString().Contains("AgentBar")));
        Assert.Null(root["hooks"]!["PreToolUse"]);   // never on every tool call
        Assert.True(HookInstaller.Installed(path));
        Assert.True(File.Exists(path + ".agentbar.bak"));

        HookInstaller.Uninstall(path);
        root = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.False(HookInstaller.Installed(path));
        Assert.Contains("notify.cmd", root["hooks"]!["Notification"]!.ToJsonString());
        Assert.Contains("my-hook.cmd", root["hooks"]!["Stop"]!.ToJsonString());
        Assert.Null(root["hooks"]!["PreToolUse"]);
    }

    [Fact]
    public void GeminiAndCodexGetTheirOwnFormats()
    {
        var gemini = Path.Combine(dir, "gemini.json");
        var codex = Path.Combine(dir, "hooks.json");
        File.WriteAllText(codex, """{ "hooks": { "Stop": [ { "hooks": [ { "type": "command", "command": "mine.cmd", "timeout": 10 } ] } ] } }""");
        var g = HookInstaller.Targets.Single(t => t.Id == "gemini") with { Path = gemini };
        var c = HookInstaller.Targets.Single(t => t.Id == "codex") with { Path = codex };
        HookInstaller.Install(g, @"C:\\A\\AgentBar.exe");
        HookInstaller.Install(c, @"C:\\A\\AgentBar.exe");

        var gj = JsonNode.Parse(File.ReadAllText(gemini))!;
        Assert.Equal(5000, gj["hooks"]!["Notification"]![0]!["hooks"]![0]!["timeout"]!.GetValue<int>());   // milliseconds
        Assert.NotNull(gj["hooks"]!["AfterAgent"]);
        var cj = JsonNode.Parse(File.ReadAllText(codex))!;
        var ours = cj["hooks"]!["PermissionRequest"]![0]!["hooks"]![0]!;
        Assert.Equal(5, ours["timeout"]!.GetValue<int>());                                                // seconds
        Assert.True(ours["async"]!.GetValue<bool>());                                                     // never holds Codex
        Assert.Equal(2, cj["hooks"]!["Stop"]!.AsArray().Count);                                            // the user's hook stays
        HookInstaller.Uninstall(c);
        Assert.Contains("mine.cmd", File.ReadAllText(codex));
        Assert.DoesNotContain("AgentBar", File.ReadAllText(codex));
    }

    [Fact]
    public void CodexPermissionRequestMeansWaiting() =>
        Assert.True(new HookState("PermissionRequest", null, DateTime.UtcNow).InputRequired);

    [Fact]
    public void BrokenSettingsAreLeftAlone()
    {
        var path = Path.Combine(dir, "settings.json");
        File.WriteAllText(path, "{ not json");
        var msg = HookInstaller.Install(@"C:\Apps\AgentBar.exe", path);
        Assert.Equal("{ not json", File.ReadAllText(path));
        Assert.False(string.IsNullOrEmpty(msg));
    }

    [Fact]
    public void HookReceiverNeverThrowsOnGarbage()
    {
        // A test runner launched from a coding agent can have a real agent ancestor.
        var original = Environment.GetEnvironmentVariable("AGENTBAR_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("AGENTBAR_DATA_DIR", dir);
            Assert.Equal(0, Hooks.Receive(new StringReader("not json")));
            Assert.Equal(0, Hooks.Receive(new StringReader("""{"hook_event_name":"Something"}""")));
            Assert.Equal(0, Hooks.Receive(new StringReader("""{"hook_event_name":"Notification","cwd":"C:\\x","message":"secret prompt text"}""")));
            foreach (var file in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
                Assert.DoesNotContain("secret prompt text", File.ReadAllText(file));
        }
        finally
        {
            Environment.SetEnvironmentVariable("AGENTBAR_DATA_DIR", original);
        }
    }

    [Fact]
    public void WslPsLinesBecomeAgents()
    {
        var ps = """
              1   1200 /sbin/init
            412 512000 node /home/u/.npm-global/lib/node_modules/@anthropic-ai/claude-code/cli.js --resume x
            520 204800 /home/u/.local/bin/claude
            600   4096 vim notes-about-claude.md
            700 102400 /usr/local/bin/ollama serve
            800   2048 ps -eo pid=,rss=,args=
            """;
        var found = Wsl.Parse("Ubuntu", ps).ToList();
        Assert.Equal([412, 520, 700], found.Select(a => a.Pid).Order());
        Assert.Equal(204800L * 1024, found.Single(a => a.Pid == 520).RssBytes);
        Assert.DoesNotContain(found, a => a.Pid == 600);   // a word in an argument is not an agent
    }

    [Theory]
    [InlineData("pid_1234_luid_0x00000000_0x0000D1E1_phys_0_eng_0_engtype_3D", 1234)]
    [InlineData("pid_88_luid_0x0_0x1_phys_0", 88)]
    [InlineData("_Total", null)]
    public void GpuInstanceNamesGiveThePid(string instance, int? pid) => Assert.Equal(pid, Gpu.Pid(instance));

    [Fact]
    public void GpuSamplingNeverThrows()
    {
        using var g = new Gpu();
        Assert.Empty(g.Sample());   // first sample primes the counters
        Thread.Sleep(300);
        Assert.All(g.Sample(), kv => Assert.InRange(kv.Value.Util, 0, 100));
    }

    [Fact]
    public void KeepAwakeSetsAndReleases()
    {
        using var k = new KeepAwake();
        k.Set(true);
        Assert.True(k.Held);
        k.Set(false);
        Assert.False(k.Held);
    }

    [Fact]
    public void GpuShowsAsATagOnlyWhenItMatters()
    {
        Assert.DoesNotContain(PanelRows.Tags(S(), null, gpu: (0, 0)), t => t.Text.StartsWith("GPU"));
        Assert.Contains(PanelRows.Tags(S(), null, gpu: (62, 4L << 30)), t => t.Text.StartsWith("GPU") && t.Sev == Severity.Warn);
    }

    [Theory]
    [InlineData("powershell -EncodedCommand SQBFAFgAIAAoAE4AZQB3AA==", true)]
    [InlineData("pwsh.exe -enc SQBFAFgAIAAoAE4AZQB3AA==", true)]
    [InlineData("powershell -e SQBFAFgAIAAoAE4AZQB3AA==", true)]
    [InlineData("powershell /ec SQBFAFgAIAAoAE4AZQB3AA==", true)]
    [InlineData("powershell -ExecutionPolicy Bypass -File build.ps1", false)]
    [InlineData("powershell -NoProfile -Command \"Get-Process -Name explorer\"", false)]
    public void EncodedPowerShellIsRecognised(string cmd, bool expected) => Assert.Equal(expected, Security.EncodedCommand(cmd));

    [Fact]
    public void OurOwnProcessElevationIsReadable()
    {
        using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
        var admin = new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        Assert.Equal(admin, Security.IsElevated(Environment.ProcessId));
    }

    [Fact]
    public void ElevatedOrEncodedProcessesGetWarnTags()
    {
        var s = S() with { Processes = [new ProcessView(1, 0, 1, "pwsh.exe", 0, 1, 1, false, Elevated: true, Encoded: true)] };
        var tags = PanelRows.Tags(s, null);
        Assert.Equal(2, tags.Count(t => t.Sev == Severity.Warn));
    }

    [Fact]
    public void SecurityInspectCachesByProcIdAndPrunesExitedProcesses()
    {
        var me = Processes.Snapshot().Single(p => p.Pid == Environment.ProcessId);
        var first = Security.Inspect(me);
        var second = Security.Inspect(me);
        Assert.Equal(first, second);
        Assert.True(Security.CachedCount >= 1);

        var fake = me with { Pid = -999999, CreateTime = 123456789 };
        _ = Security.Inspect(fake);
        var beforePrune = Security.CachedCount;
        Security.Prune([me]);
        Assert.True(Security.CachedCount < beforePrune);
    }

    [Fact]
    public void ToastPlacementStaysInsideMonitorWorkAreaOnAllEdges()
    {
        var wa = new System.Windows.Rect(1920, 0, 1920, 1040);   // secondary monitor on the right
        // strip near the far left edge of the secondary monitor
        var leftStrip = new System.Windows.Rect(1922, 1040, 60, 40);
        var (lx, ly) = ToastWindow.PlaceToast(leftStrip, wa, 280, 90);
        Assert.True(lx >= wa.Left + 8);
        Assert.True(lx + 280 <= wa.Right - 8);
        Assert.True(ly >= wa.Top + 8 && ly + 90 <= wa.Bottom - 8);

        // vertical taskbar on the left edge
        var vertStrip = new System.Windows.Rect(0, 500, 48, 28);
        var primaryWa = new System.Windows.Rect(48, 0, 1872, 1080);
        var (vx, vy) = ToastWindow.PlaceToast(vertStrip, primaryWa, 280, 90);
        Assert.True(vx >= primaryWa.Left + 8);
        Assert.True(vy >= primaryWa.Top + 8 && vy + 90 <= primaryWa.Bottom - 8);
    }

    [Fact]
    public void CustomAgentRulesBecomeSignatures()
    {
        var s = Settings.Default with { CustomAgents = ["aider.exe=Aider", "broken", "x=NoExe", "goose.exe = Goose "] };
        var custom = s.Signatures().Where(x => x.Id.StartsWith("custom:")).ToList();
        Assert.Equal(["Aider", "Goose"], custom.Select(c => c.Name));
        var ids = s.Signatures().Select(x => x.Id).ToList();
        Assert.True(ids.IndexOf("claude-code") < ids.IndexOf("custom:aider.exe"));   // built-ins first, never overridden
    }
}
