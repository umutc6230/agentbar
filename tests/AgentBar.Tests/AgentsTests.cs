using Xunit.Abstractions;

namespace AgentBar.Tests;

/// Fixtures: image, path and (masked, shortened) command line seen on a real Windows 11 machine on
/// 2026-11-30, user name replaced with "u".
public class AgentsTests
{
    const string Npm = @"C:\Users\u\AppData\Roaming\npm\node_modules";
    const string Node = @"C:\Program Files\nodejs\node.exe";

    static ProcInfo P(string image, int pid = 100, int parent = 1, long created = 1_000) =>
        new(pid, parent, created, image, 1, 1, 0, 0, 0);

    static ProcDetail D(string path, string cmd) => new(path, cmd, false);

    public static TheoryData<string, string, string, string> Agents => new()
    {
        // claude code, npm package (native binary in bin\)
        { "claude.exe", $@"{Npm}\@anthropic-ai\claude-code\bin\claude.exe",
          $@"{Npm}\@anthropic-ai\claude-code\bin\claude.exe --model opus --resume 31e35168 --settings ""x.json""", "claude-code" },
        // claude code run by the Claude desktop app's Code tab
        { "claude.exe", @"C:\Users\u\AppData\Roaming\Claude\claude-code\2.1.330\9424831ad51c\claude.exe",
          @"C:\Users\u\AppData\Roaming\Claude\claude-code\2.1.330\9424831ad51c\claude.exe --output-format stream-json", "claude-code" },
        // claude code, native installer
        { "claude.exe", @"C:\Users\u\.local\bin\claude.exe", "claude", "claude-code" },
        // codex, npm: node wrapper and the vendor binary it starts
        { "node.exe", Node, $@"""{Node}"" ""{Npm}\@openai\codex\bin\codex.js""", "codex" },
        { "codex.exe", $@"{Npm}\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin\codex.exe",
          "codex.exe", "codex" },
        // codex desktop app
        { "codex.exe", @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1120.6357.0_x64__2p2nqsd0c76g0\app\resources\codex.exe",
          @"""C:\Program Files\WindowsApps\OpenAI.Codex_26.1120.6357.0_x64__2p2nqsd0c76g0\app\resources\codex.exe"" -c features.code_mode_host=true app-server", "codex" },
        // opencode in server mode, opencode interactive
        { "opencode.exe", $@"{Npm}\@opencode\cli\bin\opencode.exe", $@"{Npm}\@opencode\cli\bin\opencode.exe serve --service", "opencode-server" },
        { "opencode.exe", $@"{Npm}\@opencode\cli\bin\opencode.exe", $@"{Npm}\@opencode\cli\bin\opencode.exe", "opencode" },
        // ollama tray app and server
        { "ollama app.exe", @"C:\Users\u\AppData\Local\Programs\Ollama\ollama app.exe", @"""C:\Users\u\AppData\Local\Programs\Ollama\ollama app.exe""", "ollama" },
        { "ollama.exe", @"C:\Users\u\AppData\Local\Programs\Ollama\ollama.exe", @"C:\Users\u\AppData\Local\Programs\Ollama\ollama.exe serve", "ollama" },
        // gemini cli, npm
        { "node.exe", Node, $@"""{Node}"" ""{Npm}\@google\gemini-cli\bundle\gemini.js""", "gemini" },
        // Antigravity IDE agent engine
        { "language_server.exe", @"C:\Users\u\AppData\Local\Programs\antigravity\resources\bin\language_server.exe",
          @"C:\Users\u\AppData\Local\Programs\antigravity\resources\bin\language_server.exe", "antigravity" },
        // more installed CLIs (paths as on this machine, user name anonymised)
        { "copilot.exe", $@"{Npm}\@github\copilot\node_modules\@github\copilot-win32-x64\copilot.exe", "copilot.exe", "copilot" },
        { "node.exe", Node, $@"""{Node}"" ""{Npm}\@qwen-code\qwen-code\cli.js""", "qwen" },
        { "node.exe", Node, $@"""{Node}"" ""{Npm}\@mariozechner\pi-coding-agent\dist\cli.js""", "pi" },
        { "node.exe", Node, $@"""{Node}"" ""{Npm}\@gitlawb\openclaude\bin\openclaude.js""", "openclaude" },
        { "node.exe", Node, $@"""{Node}"" ""{Npm}\codebuff\index.js""", "codebuff" },
        { "node.exe", Node, $@"""{Node}"" ""{Npm}\@musistudio\claude-code-router\dist\cli.js"" start", "ccr" },
        { "droid.exe", @"C:\Users\u\bin\droid.exe", "droid", "droid" },
        { "goose.exe", @"C:\Users\u\.local\bin\goose.exe", "goose session", "goose" },
        { "hermes-agent.exe", @"C:\Python312\Scripts\hermes-agent.exe", "hermes-agent", "hermes" },
        { "TermFlow Agent IDE.exe", @"C:\Users\u\AppData\Local\Programs\TermFlow Agent IDE\TermFlow Agent IDE.exe", "x", "termflow" },
        // grok build
        { "grok.exe", @"C:\Users\u\.grok\bin\grok.exe", "grok", "grok" },
        // desktop AI apps and standalone MCP servers (managed as services)
        { "claude.exe", @"C:\Program Files\WindowsApps\Claude_6.28899.6.0_x64__pzs8sxrjxfjjc\app\Claude.exe",
          @"""C:\Program Files\WindowsApps\Claude_6.28899.6.0_x64__pzs8sxrjxfjjc\app\Claude.exe"" --type=renderer", "claude-desktop" },
        { "chatgpt.exe", @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1120.6357.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe", "ChatGPT.exe", "chatgpt-desktop" },
        { "windows-mcp.exe", @"C:\Users\u\AppData\Roaming\Claude\Claude Extensions\ant.dir.cursortouch.windows-mcp\windows-mcp.exe", "windows-mcp.exe", "windows-mcp" },
        { "node.exe", Node, $@"""{Node}"" ""{Npm}\npm\bin\npx-cli.js"" -y @modelcontextprotocol/server-pdf --stdio", "mcp-server" },
        { "node.exe", Node, $@"""{Node}"" {Npm}\rea-agents\scripts\rea.mjs mcp", "mcp-server" },
    };

    [Theory]
    [MemberData(nameof(Agents))]
    public void RecognisesRealAgentProcesses(string image, string path, string cmd, string expected)
    {
        var p = P(image);
        Assert.True(AgentBar.Agents.IsCandidate(p));
        Assert.Equal(expected, AgentBar.Agents.Match(p, D(path, cmd))?.Signature.Id);
    }

    public static TheoryData<string, string, string> NotAgents => new()
    {
        // ordinary node and python work
        { "node.exe", Node, $@"""{Node}"" server.js" },
        { "python.exe", @"C:\Python312\python.exe", @"python -m http.server 8000" },
        // sandbox service is not an agent binary
        { "codex-windows-sandbox-service.exe", @"C:\Windows\codex-windows-sandbox-service.exe", "" },
        // a node app that merely has "cline" or "pi" somewhere in a word is not an agent
        { "node.exe", Node, $@"""{Node}"" C:\work\pipeline\incline-tool\index.js" },
        // the Antigravity IDE window and another editor's language server are not agents
        { "antigravity.exe", @"C:\Users\u\AppData\Local\Programs\antigravity\Antigravity.exe", "Antigravity.exe" },
        { "language_server.exe", @"C:\Tools\other-ide\language_server.exe", "language_server.exe" },
        // a grok.exe that is not Grok Build
        { "grok.exe", @"C:\Tools\grok.exe", "grok pattern.txt" },
    };

    [Theory]
    [MemberData(nameof(NotAgents))]
    public void OrdinaryProcessesAreNotAgents(string image, string path, string cmd) =>
        Assert.Null(AgentBar.Agents.Match(P(image), D(path, cmd)));

    [Fact]
    public void AntigravityAndItsCliAreToldApart()
    {
        string Name(string id) => AgentBar.Agents.Builtin.First(s => s.Id == id).Name;
        Assert.True(AgentBar.Agents.IsCli(Name("agy")));
        Assert.False(AgentBar.Agents.IsCli(Name("antigravity")));
    }

    [Fact]
    public void WithoutPathOnlyImageOnlySignaturesMatch()
    {
        Assert.Null(AgentBar.Agents.Match(P("claude.exe"), null));              // could be the desktop app
        Assert.Null(AgentBar.Agents.Match(P("claude.exe"), new ProcDetail(null, null, true)));
        var oc = AgentBar.Agents.Match(P("opencode.exe"), null);
        Assert.Equal("opencode", oc?.Signature.Id);
        Assert.True(oc!.ImageOnly);
        Assert.False(AgentBar.Agents.Match(P("codex.exe"), D(@"C:\x\@openai\codex\codex.exe", "codex"))!.ImageOnly);
    }

    [Fact]
    public void SameAgentNestedIsOneSessionOtherAgentNestedIsTwo()
    {
        var codexNode = P("node.exe", pid: 10, parent: 1, created: 100);
        var codexExe = P("codex.exe", pid: 11, parent: 10, created: 110);
        var shell = P("pwsh.exe", pid: 12, parent: 11, created: 120);
        var claude = P("claude.exe", pid: 13, parent: 12, created: 130);   // codex ran claude
        var tree = new ProcTree([codexNode, codexExe, shell, claude]);
        var codexSig = AgentBar.Agents.Builtin.First(s => s.Id == "codex");
        var claudeSig = AgentBar.Agents.Builtin.First(s => s.Id == "claude-code");
        var matches = new Dictionary<ProcId, AgentMatch>
        {
            [codexNode.Id] = new(codexSig, false),
            [codexExe.Id] = new(codexSig, false),
            [claude.Id] = new(claudeSig, false),
        };

        var roots = AgentBar.Agents.Roots(tree, matches).Select(r => r.Proc.Pid).Order();
        Assert.Equal(new[] { 10, 13 }, roots);
    }

    [Fact]
    public void ThisMachineScanDoesNotThrowAndFindsOnlyCandidates()
    {
        var snap = Processes.Snapshot();
        var tree = new ProcTree(snap);
        var matches = new Dictionary<ProcId, AgentMatch>();
        foreach (var p in snap.Where(AgentBar.Agents.IsCandidate))
            if (AgentBar.Agents.Match(p, ProcDetails.Read(p.Id)) is { } m) matches[p.Id] = m;
        // what was found, for `dotnet test --logger "console;verbosity=detailed"`; no command lines
        foreach (var (p, m) in AgentBar.Agents.Roots(tree, matches))
            output.WriteLine($"{p.Pid,6} {p.Image,-16} {m.Signature.Id}{(m.ImageOnly ? " (image only)" : "")}");
        Assert.All(matches.Keys, id => Assert.True(AgentBar.Agents.IsCandidate(tree.Get(id)!)));
    }

    readonly ITestOutputHelper output;

    public AgentsTests(ITestOutputHelper output) => this.output = output;
}
