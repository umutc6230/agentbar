using System.Net;
using System.Text;
using Xunit;

namespace AgentBar.Core.Tests;

[Collection("platform backend")]   // PlatformPipelineTests swaps the backend these read
public sealed class DeepReviewTests
{
    static string? Match(string image, string? path, string? cmd = null) =>
        Agents.Match(new ProcInfo(100, 1, 1000, image, 0, 1, 0, 100, 100), new ProcDetail(path, cmd, false))?.Signature.Id;

    [Fact]
    public void RecognisesNativeEditorAndHomebrewInstalls()
    {
        Assert.Equal("claude-code", Match("claude", "/home/u/.local/share/claude/versions/2.1.0"));
        Assert.Equal("claude-code", Match("claude", "/Users/u/Library/Application Support/Claude/claude-code/2.1.0/claude"));
        Assert.Equal("claude-code", Match("claude.exe", @"C:\Users\u\.vscode\extensions\anthropic.claude-code-2.1.296-win32-x64\resources\native-binary\claude.exe"));
        Assert.Equal("claude-code", Match("claude.exe", @"C:\Users\u\AppData\Roaming\npm\node_modules\@anthropic-ai\.claude-code-YBAH2raL\bin\claude.exe.old.1797912039596"));
        Assert.Equal("codex", Match("codex", "/opt/homebrew/Caskroom/codex/0.80.0/codex-aarch64-apple-darwin"));
        Assert.Null(Match("claude", "/Applications/Claude.app/Contents/MacOS/Claude"));
    }

    [Fact]
    public void OpenCodeServerNeedsTheSubcommand()
    {
        Assert.Equal("opencode-server", Match("opencode.exe", null, "\"C:\\x\\opencode.exe\" serve --port 4096"));
        Assert.Equal("opencode-server", Match("opencode", null, "/usr/bin/opencode serve"));
        Assert.Equal("opencode", Match("opencode.exe", null, "opencode.exe run \"fix the serve command\""));
    }

    [Fact]
    public void TermFlowsOwnMcpServersAreMcpServersTheIdeIsNot()
    {
        const string exe = @"C:\Users\u\AppData\Local\Programs\TermFlow Agent IDE\TermFlow Agent IDE.exe";
        Assert.Equal("mcp-server", Match("TermFlow Agent IDE.exe", exe, $"\"{exe}\" \"C:\\Users\\u\\AppData\\Roaming\\TermFlow Agent IDE\\mcp\\memory-server.cjs\""));
        Assert.Equal("termflow", Match("TermFlow Agent IDE.exe", exe, $"\"{exe}\""));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("permission_prompt", true)]
    [InlineData("ToolPermission", true)]
    [InlineData("elicitation_dialog", true)]
    [InlineData("idle_prompt", false)]
    [InlineData("auth_success", false)]
    public void OnlyQuestionsCountAsWaiting(string? type, bool asks) => Assert.Equal(asks, Hooks.AsksUser(type));

    [Fact]
    public void AnIgnoredCloseIsTriedTwiceThenLeftAlone()
    {
        var p = new ProcessView(20, 1, 1000, "claude.exe", 0, 1 << 20, 1 << 20, false);
        var s = new SessionView("k", "claude-code", "Claude Code", AgentKind.Agent, false, 20, DateTime.UtcNow, null, 0, 1 << 20, 1 << 20, [p], []);
        var scan = new ScanResult(DateTime.UtcNow, 1, 1, new SystemView(1, 1, 1, 1, 0, 0, 0, new CapacityEstimate(null, 0, 0, 0, null)), [s]);
        var tracker = new AutoIdleTracker();
        int Offered(ScanResult r) => tracker.SelectCandidates(r, Settings.Default with { AutoCloseIdle = true }, _ => TimeSpan.FromHours(1), _ => null, _ => null, DateTime.UtcNow).Count;
        Assert.False(tracker.Ignored("k"));
        Assert.Equal(1, Offered(scan));
        Assert.True(tracker.Ignored("k"));
        Assert.Equal(0, Offered(scan));
        Assert.Equal(0, Offered(scan with { Sessions = [] }));   // it exited: forgotten
        Assert.Equal(1, Offered(scan));
    }

    [Fact]
    public void McpSurvivesAMethodThatIsNotTextAndCountsBytes()
    {
        var scan = new ScanResult(DateTime.UtcNow, 1, 0, new SystemView(1, 1, 1, 1, 0, 0, 0, new CapacityEstimate(null, 0, 0, 0, null)), []);
        var mcp = new McpServer("t", () => scan, _ => new Dictionary<ProcId, HookState>(), _ => []);
        Assert.Contains("-32600", mcp.HandleMessage("""{"jsonrpc":"2.0","id":1,"method":5}""")!);

        string Framed(string body) => $"Content-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";
        var output = new StringWriter();
        mcp.Run(new StringReader(Framed("""{"jsonrpc":"2.0","id":2,"method":"ping","params":{"x":"Çalışma 日本 🚀"}}""") + Framed("""{"jsonrpc":"2.0","id":3,"method":"ping"}""")), output);
        Assert.Contains("\"id\":2", output.ToString());
        Assert.Contains("\"id\":3", output.ToString());
    }

    [Fact]
    public void MacStartTimeInAnotherLanguageIsNotAnIdentity() =>
        Assert.Null(MacOsPlatformBackend.ParsePsDetail("Sal 22 Ara 08:55:18 2026 /usr/bin/claude", 0));

    [Fact]
    public void OwnExecutablePathIsReadable()
    {
        var me = Processes.Snapshot().Single(p => p.Pid == Environment.ProcessId);
        Assert.Equal(Path.GetFileName(Environment.ProcessPath), Path.GetFileName(ProcDetails.Read(me.Id)!.Path));
    }

    [Fact]
    public void AtomicWriteLeavesNoTempFileAndKeepsLinksAndModes()
    {
        var dir = Directory.CreateTempSubdirectory("agentbar-atomic-").FullName;
        try
        {
            var real = Path.Combine(dir, "real.json");
            AppData.WriteAtomic(real, "1");
            Parallel.For(0, 20, i => { try { AppData.WriteAtomic(real, i.ToString()); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } });
            Assert.Equal([real], Directory.GetFiles(dir));
            if (OperatingSystem.IsWindows()) return;   // links need a privilege there
            File.SetUnixFileMode(real, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            var link = Path.Combine(dir, "link.json");
            File.CreateSymbolicLink(link, real);
            AppData.WriteAtomic(link, "linked");
            Assert.NotNull(File.ResolveLinkTarget(link, false));
            Assert.Equal("linked", File.ReadAllText(real));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(real));
        }
        finally { Directory.Delete(dir, true); }
    }

    sealed class Reply(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken c) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    [Theory]
    [InlineData("v0.3.0", true)]
    [InlineData("v0.2.0", false)]
    [InlineData("v0.1.0", false)]
    [InlineData("nightly", false)]
    public async Task UpdateCheckComparesVersions(string tag, bool newer) =>
        Assert.Equal(newer, (await Updates.Check("0.2.0", new Reply($$"""{"tag_name":"{{tag}}"}"""))).Newer);
}
