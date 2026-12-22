using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentBar;

/// Read-only Model Context Protocol (MCP) server over stdio JSON-RPC 2.0 (`AgentBar --mcp`).
/// Lets AI coding agents query memory headroom, listening TCP ports, project conflicts and running
/// sessions before starting dev servers or heavy tasks. Never exposes command lines, environment
/// variables, prompts or any process-termination tool.
public sealed class McpServer
{
    public const string DefaultProtocolVersion = "2024-11-05";
    static readonly JsonSerializerOptions CompactJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    static readonly JsonSerializerOptions PrettyJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    readonly string version;
    readonly Func<ScanResult> scanProvider;
    readonly Func<ScanResult, IReadOnlyDictionary<ProcId, HookState>> hookProvider;
    readonly Func<ScanResult, IReadOnlyList<LocalModelInfo>> modelProvider;

    ScanResult? cachedScan;
    DateTime cachedAtUtc = DateTime.MinValue;

    public McpServer(
        string version,
        Func<ScanResult>? scanProvider = null,
        Func<ScanResult, IReadOnlyDictionary<ProcId, HookState>>? hookProvider = null,
        Func<ScanResult, IReadOnlyList<LocalModelInfo>>? modelProvider = null)
    {
        this.version = version;
        if (scanProvider != null)
        {
            this.scanProvider = scanProvider;
        }
        else
        {
            var cpu = new CpuSampler();
            var initialized = false;
            this.scanProvider = () =>
            {
                var settings = Settings.Load();
                var peaks = SavedState.Load().SessionPeaks;
                if (!initialized)
                {
                    cpu.Sample(Processes.Snapshot(), DateTime.UtcNow.Ticks);
                    Thread.Sleep(150);
                    initialized = true;
                }
                return Scanner.Run(settings.Signatures(), cpu: cpu, sessionPeaks: peaks);
            };
        }
        this.hookProvider = hookProvider ?? (scan => Hooks.Read(scan.All));
        this.modelProvider = modelProvider ?? LocalModels.Query;
    }

    /// Runs the stdio loop on the process's standard streams (UTF-8 without BOM; never writes logs to stdout).
    public static int RunStdio(string version)
    {
        try
        {
            using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
            using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
            new McpServer(version).Run(reader, writer);
            return 0;
        }
        catch (Exception e)
        {
            Log.Error("mcp", e);
            return 1;
        }
    }

    /// Ready-to-paste MCP client configuration JSON for Claude Code, Codex, Cursor, etc.
    public static string ConfigSnippet(string exePath)
    {
        var obj = new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["agentbar"] = new
                {
                    command = exePath,
                    args = new[] { "--mcp" },
                },
            },
        };
        return JsonSerializer.Serialize(obj, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        });
    }

    /// Processes JSON-RPC requests until EOF. Supports both newline-delimited JSON (MCP stdio standard)
    /// and Content-Length framed messages for compatibility with older clients.
    public void Run(TextReader input, TextWriter output)
    {
        while (ReadMessage(input, out var framed) is { } message)
        {
            var response = HandleMessage(message);
            if (response == null) continue;
            if (framed)
            {
                var bytes = Encoding.UTF8.GetByteCount(response);
                output.Write($"Content-Length: {bytes}\r\n\r\n{response}");
            }
            else
            {
                output.WriteLine(response);
            }
            output.Flush();
        }
    }

    static string? ReadMessage(TextReader input, out bool framed)
    {
        framed = false;
        while (true)
        {
            var line = input.ReadLine();
            if (line == null) return null;
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (line.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
            {
                framed = true;
                if (!int.TryParse(line["Content-Length:".Length..].Trim(), out var len) || len <= 0 || len > 1024 * 1024)
                    return null;
                // Consume remaining headers until the blank line.
                string? header;
                while ((header = input.ReadLine()) != null && header.Length > 0) { }
                // the length counts UTF-8 bytes, not characters
                var body = new StringBuilder();
                for (var bytes = 0; bytes < len && input.Read() is >= 0 and var c;)
                {
                    body.Append((char)c);
                    bytes += c < 0x80 ? 1 : c < 0x800 || char.IsSurrogate((char)c) ? 2 : 3;
                }
                return body.Length > 0 ? body.ToString() : null;
            }
            return line;
        }
    }

    /// Handles a single JSON-RPC 2.0 request and returns a serialized JSON response, or null for notifications.
    public string? HandleMessage(string rawJson)
    {
        JsonNode? root;
        try { root = JsonNode.Parse(rawJson); }
        catch (Exception)
        {
            return ErrorResponse(null, -32700, "Parse error");
        }
        if (root is not JsonObject req)
            return ErrorResponse(null, -32600, "Invalid Request");

        var hasId = req.TryGetPropertyValue("id", out var idNode) && idNode != null;
        var method = req["method"] is JsonValue mv && mv.TryGetValue<string>(out var name) ? name : null;
        if (string.IsNullOrEmpty(method))
            return hasId ? ErrorResponse(idNode, -32600, "Invalid Request: missing method") : null;

        // JSON-RPC notifications have no id and must not receive a response.
        if (!hasId || method.StartsWith("notifications/", StringComparison.Ordinal))
            return null;

        var @params = req["params"] as JsonObject;
        try
        {
            return method switch
            {
                "initialize" => ResultResponse(idNode, HandleInitialize(@params)),
                "ping" => ResultResponse(idNode, new JsonObject()),
                "tools/list" => ResultResponse(idNode, HandleToolsList()),
                "tools/call" => ResultResponse(idNode, HandleToolCall(@params)),
                _ => ErrorResponse(idNode, -32601, $"Method not found: {method}"),
            };
        }
        catch (Exception e)
        {
            return ErrorResponse(idNode, -32603, e.Message);
        }
    }

    object HandleInitialize(JsonObject? @params)
    {
        var requested = @params?["protocolVersion"]?.GetValue<string>();
        var proto = !string.IsNullOrWhiteSpace(requested) ? requested : DefaultProtocolVersion;
        return new
        {
            protocolVersion = proto,
            capabilities = new { tools = new { } },
            serverInfo = new { name = "agentbar", version },
            instructions = "Read-only local awareness for AI coding agents: check memory headroom, listening TCP ports, project conflicts and active sessions. Never exposes command lines, secrets or process termination.",
        };
    }

    static object HandleToolsList()
    {
        var ro = new { readOnlyHint = true, destructiveHint = false, idempotentHint = true, openWorldHint = false };
        return new
        {
            tools = new object[]
            {
                new
                {
                    name = "get_memory_headroom",
                    description = "Read-only system RAM, commit, CPU, agent memory totals, capacity estimate for starting more agent sessions, and loaded local Ollama/LM Studio models.",
                    inputSchema = new { type = "object", properties = new { }, additionalProperties = false },
                    annotations = ro,
                },
                new
                {
                    name = "list_active_ports",
                    description = "List listening TCP ports held by AI agents/services, or check whether a specific TCP port is already in use on this machine before starting a dev server.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["port"] = new { type = "integer", minimum = 1, maximum = 65535, description = "Optional TCP port number to check specifically." },
                            ["include_all_listening"] = new { type = "boolean", description = "If true, include non-agent system listening TCP ports too (default false)." },
                        },
                        additionalProperties = false,
                    },
                    annotations = ro,
                },
                new
                {
                    name = "check_project_conflicts",
                    description = "Check whether multiple live AI agent sessions are working in the same project folder (based on hook working directories). Optionally pass project_path to check one folder.",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["project_path"] = new { type = "string", description = "Optional folder path to check for active sessions." },
                        },
                        additionalProperties = false,
                    },
                    annotations = ro,
                },
                new
                {
                    name = "list_sessions",
                    description = "List live AI coding agent sessions and local AI services with redacted metadata (never includes command lines, environment variables or full paths).",
                    inputSchema = new
                    {
                        type = "object",
                        properties = new Dictionary<string, object>
                        {
                            ["kind"] = new { type = "string", @enum = new[] { "all", "agent", "service" }, description = "Filter by session kind (default: all)." },
                        },
                        additionalProperties = false,
                    },
                    annotations = ro,
                },
            },
        };
    }

    object HandleToolCall(JsonObject? @params)
    {
        var name = @params?["name"]?.GetValue<string>();
        var args = @params?["arguments"] as JsonObject;
        if (string.IsNullOrWhiteSpace(name))
            return ToolText("Missing tool name.", isError: true);

        return name switch
        {
            "get_memory_headroom" => ToolJson(GetMemoryHeadroom()),
            "list_active_ports" => ToolJson(ListActivePorts(args)),
            "check_project_conflicts" => ToolJson(CheckProjectConflicts(args)),
            "list_sessions" => ToolJson(ListSessions(args)),
            _ => ToolText($"Unknown read-only tool: {name}", isError: true),
        };
    }

    ScanResult FreshScan()
    {
        var now = DateTime.UtcNow;
        if (cachedScan != null && now - cachedAtUtc < TimeSpan.FromSeconds(2))
            return cachedScan;
        cachedScan = scanProvider();
        cachedAtUtc = now;
        return cachedScan;
    }

    object GetMemoryHeadroom()
    {
        var scan = FreshScan();
        var s = scan.System;
        var level = StripModel.From(scan, false).Level;
        var models = modelProvider(scan);
        return new
        {
            platform = PlatformBackend.Current.Name,
            scannedUtc = scan.AtUtc,
            pressureLevel = level.ToString().ToLowerInvariant(),
            totalPhysicalMb = ToMb(s.TotalPhysical),
            availablePhysicalMb = ToMb(s.AvailablePhysical),
            commitUsedMb = ToMb(s.CommitUsed),
            commitLimitMb = ToMb(s.CommitLimit),
            cpuPercent = s.Cpu,
            agentPrivateMb = ToMb(s.AgentPrivateBytes),
            servicePrivateMb = ToMb(s.ServicePrivateBytes),
            estimatedMoreSessions = s.Capacity.Sessions,
            capacitySamples = s.Capacity.Samples,
            loadedLocalModels = models.Select(m => new
            {
                server = m.ServerName,
                name = m.Name,
                sizeMb = ToMb(m.SizeBytes),
                vramMb = ToMb(m.VramBytes),
                expiresUtc = m.ExpiresUtc,
            }).ToList(),
        };
    }

    object ListActivePorts(JsonObject? args)
    {
        var scan = FreshScan();
        int? requestedPort = null;
        if (args?["port"] is JsonValue pv && pv.TryGetValue<int>(out var pNum) && pNum is >= 1 and <= 65535)
            requestedPort = pNum;
        var includeAll = args?["include_all_listening"] is JsonValue iv && iv.TryGetValue<bool>(out var inc) && inc;

        var procByPid = scan.All.GroupBy(p => p.Pid).ToDictionary(g => g.Key, g => g.First());
        var ownerByPid = new Dictionary<int, SessionView>();
        foreach (var s in scan.Sessions)
            foreach (var pvProc in s.Processes)
                ownerByPid.TryAdd(pvProc.Pid, s);

        var sessionPorts = scan.Sessions
            .SelectMany(s => s.Ports.Where(p => p.Proto == "tcp").Select(p => new
            {
                port = p.Port,
                addressClass = p.Class.ToString().ToLowerInvariant(),
                pid = p.Pid,
                image = procByPid.TryGetValue(p.Pid, out var pr) ? pr.Image : null,
                ownerSession = s.Name,
                ownerAgent = s.Agent,
                ownerKind = s.Kind.ToString().ToLowerInvariant(),
            }))
            .OrderBy(x => x.port)
            .ToList();

        if (requestedPort is { } target)
        {
            var holders = scan.Endpoints
                .Where(e => e.IsListener && e.LocalPort == target)
                .DistinctBy(e => (e.LocalPort, e.Pid, e.Class))
                .Select(e => new
                {
                    port = e.LocalPort,
                    addressClass = e.Class.ToString().ToLowerInvariant(),
                    pid = e.Pid,
                    image = procByPid.TryGetValue(e.Pid, out var pr) ? pr.Image : null,
                    ownerSession = ownerByPid.TryGetValue(e.Pid, out var os) ? os.Name : null,
                    ownerKind = ownerByPid.TryGetValue(e.Pid, out var ok) ? ok.Kind.ToString().ToLowerInvariant() : "other",
                })
                .ToList();
            return new
            {
                scannedUtc = scan.AtUtc,
                requestedPort = target,
                inUse = holders.Count > 0,
                holders,
            };
        }

        if (includeAll)
        {
            var all = scan.Endpoints
                .Where(e => e.IsListener)
                .DistinctBy(e => (e.LocalPort, e.Pid, e.Class))
                .OrderBy(e => e.LocalPort)
                .Select(e => new
                {
                    port = e.LocalPort,
                    addressClass = e.Class.ToString().ToLowerInvariant(),
                    pid = e.Pid,
                    image = procByPid.TryGetValue(e.Pid, out var pr) ? pr.Image : null,
                    ownerSession = ownerByPid.TryGetValue(e.Pid, out var os) ? os.Name : null,
                    ownerKind = ownerByPid.TryGetValue(e.Pid, out var ok) ? ok.Kind.ToString().ToLowerInvariant() : "other",
                })
                .ToList();
            return new { scannedUtc = scan.AtUtc, count = all.Count, ports = all };
        }

        return new { scannedUtc = scan.AtUtc, count = sessionPorts.Count, ports = sessionPorts };
    }

    object CheckProjectConflicts(JsonObject? args)
    {
        var scan = FreshScan();
        var hooks = hookProvider(scan);
        var filterPath = args?["project_path"]?.GetValue<string>();
        var normFilter = NormPath(filterPath);

        var withCwd = new List<(SessionView Session, string NormCwd, string Project, HookState Hook)>();
        foreach (var s in scan.Sessions.Where(s => s.Kind == AgentKind.Agent))
        {
            var h = s.Processes.Select(p => hooks.TryGetValue(p.Id, out var x) ? x : null).OfType<HookState>().MaxBy(x => x.AtUtc);
            if (h?.Cwd is not { Length: > 0 } cwd) continue;
            withCwd.Add((s, NormPath(cwd)!, h.Project ?? Path.GetFileName(cwd.TrimEnd('\\', '/')), h));
        }

        var groups = withCwd
            .GroupBy(x => x.NormCwd, StringComparer.OrdinalIgnoreCase)
            .Select(g => new
            {
                project = g.First().Project,
                sessionCount = g.Count(),
                hasConflict = g.Count() > 1,
                sessions = g.Select(x => new
                {
                    agent = x.Session.Agent,
                    name = x.Session.Name,
                    rootPid = x.Session.RootPid,
                    waitingForInput = x.Hook.InputRequired,
                    privateMb = ToMb(x.Session.PrivateBytes),
                    ports = x.Session.Ports.Where(p => p.Proto == "tcp").Select(p => p.Port).Distinct().ToList(),
                }).ToList(),
                normCwd = g.Key,
            })
            .ToList();

        if (normFilter != null)
        {
            var hit = groups.FirstOrDefault(g => string.Equals(g.normCwd, normFilter, StringComparison.OrdinalIgnoreCase));
            return new
            {
                scannedUtc = scan.AtUtc,
                project = Path.GetFileName(normFilter),
                activeSessionCount = hit?.sessionCount ?? 0,
                hasConflict = (hit?.sessionCount ?? 0) > 1,
                sessions = hit?.sessions ?? [],
            };
        }

        var conflicts = groups.Where(g => g.hasConflict).Select(g => new
        {
            g.project,
            g.sessionCount,
            g.sessions,
        }).ToList();

        return new
        {
            scannedUtc = scan.AtUtc,
            trackedProjects = groups.Count,
            conflictCount = conflicts.Count,
            conflicts,
        };
    }

    object ListSessions(JsonObject? args)
    {
        var scan = FreshScan();
        var hooks = hookProvider(scan);
        var kindFilter = args?["kind"]?.GetValue<string>()?.ToLowerInvariant() ?? "all";
        var filtered = scan.Sessions.Where(s => kindFilter switch
        {
            "agent" => s.Kind == AgentKind.Agent,
            "service" => s.Kind == AgentKind.Service,
            _ => true,
        });

        var list = filtered.Select(s =>
        {
            var h = s.Processes.Select(p => hooks.TryGetValue(p.Id, out var x) ? x : null).OfType<HookState>().MaxBy(x => x.AtUtc);
            return new
            {
                agent = s.Agent,
                name = s.Name,
                kind = s.Kind.ToString().ToLowerInvariant(),
                rootPid = s.RootPid,
                startedUtc = s.StartedUtc,
                cpuPercent = s.Cpu,
                privateMb = ToMb(s.PrivateBytes),
                processCount = s.Processes.Count,
                launcher = s.Launcher,
                project = h?.Project,
                waitingForInput = h?.InputRequired == true,
                ports = s.Ports.Where(p => p.Proto == "tcp").Select(p => new
                {
                    port = p.Port,
                    addressClass = p.Class.ToString().ToLowerInvariant(),
                }).ToList(),
            };
        }).ToList();

        return new
        {
            scannedUtc = scan.AtUtc,
            count = list.Count,
            sessions = list,
        };
    }

    static string? NormPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return path.Trim().Replace('/', '\\').TrimEnd('\\');
    }

    static double ToMb(long bytes) => Math.Round(bytes / (1024.0 * 1024.0), 1);

    static object ToolJson(object payload) => ToolText(JsonSerializer.Serialize(payload, PrettyJson), isError: false);

    static object ToolText(string text, bool isError) => new
    {
        content = new[] { new { type = "text", text } },
        isError,
    };

    static string ResultResponse(JsonNode? id, object result) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["result"] = result,
        }, CompactJson);

    static string ErrorResponse(JsonNode? id, int code, string message) =>
        JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["error"] = new { code, message },
        }, CompactJson);
}
