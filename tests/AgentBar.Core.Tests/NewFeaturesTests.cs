using System.Net;
using System.Text.Json;
using Xunit;

namespace AgentBar.Core.Tests;

public sealed class NewFeaturesTests
{
    static ScanResult MakeScan(params SessionView[] sessions)
    {
        var now = DateTime.UtcNow;
        var all = sessions.SelectMany(s => s.Processes.Select(p =>
            new ProcInfo(p.Pid, p.ParentPid, p.CreateTime, p.Image, 1, 1, 0, p.WorkingSet, p.PrivateBytes))).ToList();
        var endpoints = sessions.SelectMany(s => s.Ports.Select(p =>
            new Endpoint(Proto.Tcp, p.Class == AddressClass.Loopback ? IPAddress.Loopback : IPAddress.Any, p.Port, null, 0, TcpState.Listen, p.Pid))).ToList();
        var sys = new SystemView(16L << 30, 8L << 30, 10L << 30, 32L << 30, 15.0,
            sessions.Where(s => s.Kind == AgentKind.Agent).Sum(s => s.PrivateBytes),
            sessions.Where(s => s.Kind == AgentKind.Service).Sum(s => s.PrivateBytes),
            new CapacityEstimate(3, 2L << 30, 1L << 30, 8, null));
        return new ScanResult(now, 12, all.Count, sys, sessions) { All = all, Endpoints = endpoints };
    }

    static SessionView MakeSession(string key, string agent, string name, AgentKind kind, int pid, long privBytes,
        double? cpu = 0.0, int[]? ports = null, AddressClass addrClass = AddressClass.Loopback)
    {
        var proc = new ProcessView(pid, 1, 1000 + pid, agent + ".exe", cpu, privBytes, privBytes, false);
        var portViews = (ports ?? []).Select(p => new PortView("tcp", addrClass == AddressClass.Loopback ? "127.0.0.1" : "0.0.0.0", p, addrClass, pid)).ToList();
        return new SessionView(key, agent, name, kind, false, pid, DateTime.UtcNow.AddMinutes(-20), @"C:\secret\path\claude.exe",
            cpu, privBytes, privBytes, [proc], portViews, "Terminal");
    }

    // --- 1. AttentionQueue & Ports.LocalUrl ---

    [Fact]
    public void AttentionQueue_PrioritizesWaitingBeforeFinished_AndCyclesRoundRobin()
    {
        var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var s1 = MakeSession("claude:1", "claude-code", "Claude Code", AgentKind.Agent, 101, 400L << 20);
        var s2 = MakeSession("codex:2", "codex", "Codex", AgentKind.Agent, 102, 500L << 20);
        var s3 = MakeSession("gemini:3", "gemini", "Gemini CLI", AgentKind.Agent, 103, 300L << 20);
        var scan = MakeScan(s1, s2, s3);

        var hooks = new Dictionary<string, HookState>
        {
            [s1.Key] = new("Stop", @"C:\proj\a", now.AddMinutes(-1)),
            [s2.Key] = new("PermissionRequest", @"C:\proj\b", now.AddSeconds(-30)),
            [s3.Key] = new("Notification", @"C:\proj\c", now.AddMinutes(-2)),
        };

        var q = new AttentionQueue();
        var items = q.Collect(scan, s => hooks.GetValueOrDefault(s.Key), _ => TimeSpan.FromMinutes(6), now);
        Assert.Equal(3, items.Count);
        // Oldest waiting first (s3), then newer waiting (s2), then finished (s1)
        Assert.Equal(s3.Key, items[0].Session.Key);
        Assert.Equal(AttentionKind.Waiting, items[0].Kind);
        Assert.Equal(s2.Key, items[1].Session.Key);
        Assert.Equal(s1.Key, items[2].Session.Key);
        Assert.Equal(AttentionKind.Finished, items[2].Kind);

        Assert.Equal(s3.Key, q.Next(items)?.Session.Key);
        Assert.Equal(s2.Key, q.Next(items)?.Session.Key);
        Assert.Equal(s1.Key, q.Next(items)?.Session.Key);

        // Once s1 (Finished) was jumped to, it is marked seen and no longer collected
        var after = q.Collect(scan, s => hooks.GetValueOrDefault(s.Key), _ => TimeSpan.FromMinutes(6), now);
        Assert.Equal(2, after.Count);
        Assert.DoesNotContain(after, x => x.Session.Key == s1.Key);

        // A newer Stop event on s1 shows up again
        hooks[s1.Key] = new("Stop", @"C:\proj\a", now.AddSeconds(-5));
        var again = q.Collect(scan, s => hooks.GetValueOrDefault(s.Key), _ => TimeSpan.FromMinutes(6), now);
        Assert.Contains(again, x => x.Session.Key == s1.Key && x.Kind == AttentionKind.Finished);
    }

    [Fact]
    public void AttentionQueue_IgnoresOldFinishedAndWorkingSessions()
    {
        var now = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var oldFin = MakeSession("claude:1", "claude-code", "Claude Code", AgentKind.Agent, 201, 400L << 20, cpu: 0);
        var busyFin = MakeSession("codex:2", "codex", "Codex", AgentKind.Agent, 202, 400L << 20, cpu: 12);
        var scan = MakeScan(oldFin, busyFin);

        var hooks = new Dictionary<string, HookState>
        {
            [oldFin.Key] = new("Stop", @"C:\proj\a", now.AddMinutes(-15)),
            [busyFin.Key] = new("AfterAgent", @"C:\proj\b", now.AddMinutes(-1)),
        };

        var q = new AttentionQueue();
        var items = q.Collect(scan, s => hooks.GetValueOrDefault(s.Key), _ => TimeSpan.FromMinutes(6), now);
        Assert.Empty(items);
    }

    [Theory]
    [InlineData(5173, "http://localhost:5173")]
    [InlineData(80, "http://localhost:80")]
    [InlineData(65535, "http://localhost:65535")]
    [InlineData(0, null)]
    [InlineData(-1, null)]
    [InlineData(65536, null)]
    public void Ports_LocalUrl_ValidatesPortRange(int port, string? expected) =>
        Assert.Equal(expected, Ports.LocalUrl(port));

    // --- 2. LocalModels & MemoryTrendTracker ---

    [Fact]
    public void LocalModels_ParsesOllamaPs_AndHandlesInvalidJson()
    {
        const string json = """
        {
          "models": [
            {
              "name": "qwen2.5-coder:14b",
              "size": 9500000000,
              "size_vram": 8900000000,
              "expires_at": "2026-12-09T13:15:00Z"
            }
          ]
        }
        """;
        var models = LocalModels.ParseOllamaPs(json);
        Assert.Single(models);
        Assert.Equal("ollama", models[0].ServerId);
        Assert.Equal("qwen2.5-coder:14b", models[0].Name);
        Assert.Equal(9500000000L, models[0].SizeBytes);
        Assert.Equal(8900000000L, models[0].VramBytes);
        Assert.NotNull(models[0].ExpiresUtc);

        Assert.Empty(LocalModels.ParseOllamaPs("{broken"));
    }

    [Fact]
    public void LocalModels_ParsesLmStudio_OnlyLoadedModels()
    {
        const string json = """
        {
          "data": [
            { "id": "llama-3.2-3b", "state": "not-loaded" },
            { "id": "deepseek-r1-14b", "state": "loaded", "size_bytes": 8000000000, "vram_bytes": 7500000000 }
          ]
        }
        """;
        var models = LocalModels.ParseLmStudioModels(json);
        Assert.Single(models);
        Assert.Equal("lmstudio", models[0].ServerId);
        Assert.Equal("deepseek-r1-14b", models[0].Name);
        Assert.Equal(7500000000L, models[0].VramBytes);
    }

    [Fact]
    public void MemoryTrendTracker_DetectsSustainedGrowth_AndIgnoresShortSpikes()
    {
        var t0 = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);
        var tracker = new MemoryTrendTracker();

        tracker.Record("s1", 400L << 20, t0);
        Assert.Null(tracker.Analyze("s1", t0));

        // 2 minutes later: +300 MB is still under MinGrowthWindow (4 min), so not flagged yet
        tracker.Record("s1", 700L << 20, t0.AddMinutes(2));
        var shortSpike = tracker.Analyze("s1", t0.AddMinutes(2));
        Assert.NotNull(shortSpike);
        Assert.False(shortSpike!.Growing);

        // 6 minutes later: +350 MB (> 256 MB and > 25%) -> Growing == true
        tracker.Record("s1", 750L << 20, t0.AddMinutes(6));
        var sustained = tracker.Analyze("s1", t0.AddMinutes(6));
        Assert.NotNull(sustained);
        Assert.True(sustained!.Growing);
        Assert.Equal(350L << 20, sustained.DeltaBytes);
        Assert.True(sustained.RateMbPerMin > 50);

        // PanelRows.Tags surfaces a warning chip for growing sessions
        var session = MakeSession("s1", "claude-code", "Claude Code", AgentKind.Agent, 301, 750L << 20);
        var tags = PanelRows.Tags(session, TimeSpan.FromMinutes(1), trend: sustained);
        Assert.Contains(tags, t => t.Text.StartsWith("↗ +", StringComparison.Ordinal) && t.Sev == Severity.Warn);

        // Prune drops exited sessions
        tracker.Prune(new HashSet<string>());
        Assert.Null(tracker.Analyze("s1", t0.AddMinutes(7)));
    }

    // --- 3. Read-only MCP Server (`--mcp`) ---

    [Fact]
    public void McpServer_InitializeListAndCallAllReadOnlyTools()
    {
        var now = DateTime.UtcNow;
        var s1 = MakeSession("claude:1", "claude-code", "Claude Code", AgentKind.Agent, 401, 600L << 20, ports: [5173]);
        var s2 = MakeSession("codex:2", "codex", "Codex", AgentKind.Agent, 402, 500L << 20);
        var svc = MakeSession("ollama:3", "ollama", "Ollama", AgentKind.Service, 403, 900L << 20, ports: [11434]);
        var scan = MakeScan(s1, s2, svc);

        var hooks = new Dictionary<ProcId, HookState>
        {
            [s1.Processes[0].Id] = new("Notification", @"C:\Projects\app\", now),
            [s2.Processes[0].Id] = new("UserPromptSubmit", @"C:/Projects/app", now),
        };
        var models = new List<LocalModelInfo>
        {
            new("ollama", "Ollama", "qwen2.5-coder:14b", 9L << 30, 8L << 30, now.AddMinutes(5)),
        };

        var mcp = new McpServer("0.2.0", () => scan, _ => hooks, _ => models);

        // 1. initialize
        var initJson = mcp.HandleMessage("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26"}}""");
        using (var doc = JsonDocument.Parse(initJson!))
        {
            Assert.Equal("2025-03-26", doc.RootElement.GetProperty("result").GetProperty("protocolVersion").GetString());
            Assert.Equal("agentbar", doc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        }

        // 2. notification returns null
        Assert.Null(mcp.HandleMessage("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));

        // 3. tools/list: exactly 4 read-only tools, zero destructive tools
        var listJson = mcp.HandleMessage("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        using (var doc = JsonDocument.Parse(listJson!))
        {
            var tools = doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
            Assert.Equal(4, tools.Count);
            foreach (var t in tools)
            {
                Assert.True(t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
                Assert.False(t.GetProperty("annotations").GetProperty("destructiveHint").GetBoolean());
            }
        }

        static string ExtractToolText(string rpcResponse)
        {
            using var doc = JsonDocument.Parse(rpcResponse);
            return doc.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        }

        // 4. get_memory_headroom includes loaded local models
        var memText = ExtractToolText(mcp.HandleMessage("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"get_memory_headroom","arguments":{}}}""")!);
        Assert.Contains("qwen2.5-coder:14b", memText);
        Assert.Contains("\"estimatedMoreSessions\": 3", memText);

        // 5. list_active_ports for specific port (5173 in use, 9999 free)
        var busyText = ExtractToolText(mcp.HandleMessage("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"list_active_ports","arguments":{"port":5173}}}""")!);
        Assert.Contains("\"inUse\": true", busyText);
        Assert.Contains("Claude Code", busyText);
        var freeText = ExtractToolText(mcp.HandleMessage("""{"jsonrpc":"2.0","id":5,"method":"tools/call","params":{"name":"list_active_ports","arguments":{"port":9999}}}""")!);
        Assert.Contains("\"inUse\": false", freeText);

        // 6. check_project_conflicts normalizes slashes and finds the 2-session conflict
        var conflictText = ExtractToolText(mcp.HandleMessage("""{"jsonrpc":"2.0","id":6,"method":"tools/call","params":{"name":"check_project_conflicts","arguments":{"project_path":"C:/Projects/app/"}}}""")!);
        Assert.Contains("\"hasConflict\": true", conflictText);
        Assert.Contains("\"activeSessionCount\": 2", conflictText);

        // 7. list_sessions filters by kind and never leaks full paths or command lines
        var agentsText = ExtractToolText(mcp.HandleMessage("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"list_sessions","arguments":{"kind":"agent"}}}""")!);
        Assert.Contains("\"count\": 2", agentsText);
        Assert.DoesNotContain("Ollama", agentsText);
        Assert.DoesNotContain(@"C:\secret\path", agentsText);

        // 8. error handling
        var unknownTool = mcp.HandleMessage("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"kill_process","arguments":{}}}""");
        Assert.Contains("\"isError\":true", unknownTool!);
        var unknownMethod = mcp.HandleMessage("""{"jsonrpc":"2.0","id":9,"method":"resources/list"}""");
        Assert.Contains("-32601", unknownMethod!);
        var badJson = mcp.HandleMessage("{not-json");
        Assert.Contains("-32700", badJson!);
    }

    [Fact]
    public void McpServer_Run_SupportsBothNdjsonAndContentLengthFraming()
    {
        var scan = MakeScan();
        var mcp = new McpServer("0.2.0", () => scan, _ => new Dictionary<ProcId, HookState>(), _ => []);

        // NDJSON
        var ndInput = new StringReader("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}\n");
        var ndOutput = new StringWriter();
        mcp.Run(ndInput, ndOutput);
        Assert.Contains("\"id\":1", ndOutput.ToString());
        Assert.DoesNotContain("Content-Length:", ndOutput.ToString());

        // Content-Length framing
        const string body = "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\"}";
        var clInput = new StringReader($"Content-Length: {body.Length}\r\n\r\n{body}");
        var clOutput = new StringWriter();
        mcp.Run(clInput, clOutput);
        Assert.StartsWith("Content-Length:", clOutput.ToString());
        Assert.Contains("\"id\":2", clOutput.ToString());

        // ConfigSnippet produces valid JSON with --mcp
        var snippet = McpServer.ConfigSnippet(@"C:\Tools\AgentBar.exe");
        using var doc = JsonDocument.Parse(snippet);
        var server = doc.RootElement.GetProperty("mcpServers").GetProperty("agentbar");
        Assert.Equal(@"C:\Tools\AgentBar.exe", server.GetProperty("command").GetString());
        Assert.Equal("--mcp", server.GetProperty("args")[0].GetString());
    }

    // --- 4. Idle close RAM reclaim estimate ---

    [Fact]
    public void ReclaimableBytes_CountsSharedProcessesOnceAndFallsBackWhenEmpty()
    {
        var shared = new ProcessView(900, 1, 5000, "node.exe", 0.0, 300L << 20, 300L << 20, true);
        var own1 = new ProcessView(901, 1, 5001, "claude.exe", 0.0, 200L << 20, 200L << 20, false);
        var own2 = new ProcessView(902, 1, 5002, "codex.exe", 0.0, 400L << 20, 400L << 20, false);
        var s1 = new SessionView("k1", "claude-code", "Claude Code", AgentKind.Agent, false, 901, DateTime.UtcNow, null, 0.0, 500L << 20, 500L << 20, [own1, shared], []);
        var s2 = new SessionView("k2", "codex", "Codex", AgentKind.Agent, false, 902, DateTime.UtcNow, null, 0.0, 700L << 20, 700L << 20, [own2, shared], []);
        var synthetic = new SessionView("k3", "gemini", "Gemini", AgentKind.Agent, false, 903, DateTime.UtcNow, null, 0.0, 100L << 20, 100L << 20, [], []);

        // 200 + 300 (once) + 400 = 900 MiB, not 1200 MiB
        Assert.Equal(900L << 20, PanelRows.ReclaimableBytes([s1, s2]));
        Assert.Equal(1000L << 20, PanelRows.ReclaimableBytes([s1, s2, synthetic]));
        Assert.Equal(0L, PanelRows.ReclaimableBytes([]));
    }

    [Fact]
    public void ReclaimRamLabel_FormatsBytesAndOptionalPercentageInBothLanguages()
    {
        try
        {
            L.Configure("tr");
            Assert.Equal("~1.5G RAM kazanılır (%9)", PanelRows.ReclaimRamLabel((long)(1.5 * (1L << 30)), 16L << 30));
            Assert.Equal("~64M RAM kazanılır", PanelRows.ReclaimRamLabel(64L << 20, 32L << 30));
            Assert.Equal("~512M RAM kazanılır", PanelRows.ReclaimRamLabel(512L << 20));

            L.Configure("en");
            Assert.Equal("~1.5G RAM to free (9%)", PanelRows.ReclaimRamLabel((long)(1.5 * (1L << 30)), 16L << 30));
            Assert.Equal("~64M RAM to free", PanelRows.ReclaimRamLabel(64L << 20, 32L << 30));
        }
        finally
        {
            L.Configure(null);
        }
    }
}
