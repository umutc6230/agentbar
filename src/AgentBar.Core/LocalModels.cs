using System.Text.Json;

namespace AgentBar;

/// One model currently loaded in memory by a local model server (Ollama or LM Studio).
/// Queried read-only on 127.0.0.1 only when the matching service process is already running.
public sealed record LocalModelInfo(string ServerId, string ServerName, string Name, long SizeBytes, long VramBytes, DateTime? ExpiresUtc);

public static class LocalModels
{
    static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromMilliseconds(800) };

    /// Queries localhost endpoints for Ollama and LM Studio if those services are present in the scan.
    /// Never reaches external networks and never blocks the scan on failure.
    public static List<LocalModelInfo> Query(ScanResult scan)
    {
        var list = new List<LocalModelInfo>();
        var ollama = scan.Sessions.FirstOrDefault(s => s.Agent == "ollama");
        if (ollama != null)
        {
            var port = ollama.Ports.FirstOrDefault(p => p.Proto == "tcp")?.Port ?? 11434;
            if (GetLocal(port, "/api/ps") is { } json)
                list.AddRange(ParseOllamaPs(json));
        }
        var lms = scan.Sessions.FirstOrDefault(s => s.Agent == "lmstudio");
        if (lms != null)
        {
            var ports = lms.Ports.Where(p => p.Proto == "tcp").Select(p => p.Port).Distinct().ToList();
            if (!ports.Contains(1234)) ports.Insert(0, 1234);
            foreach (var port in ports.Take(2))
            {
                if (GetLocal(port, "/api/v0/models") is not { } json) continue;
                var loaded = ParseLmStudioModels(json);
                if (loaded.Count > 0) { list.AddRange(loaded); break; }
            }
        }
        return list;
    }

    static string? GetLocal(int port, string path)
    {
        if (port is < 1 or > 65535) return null;
        try
        {
            using var res = Http.GetAsync($"http://127.0.0.1:{port}{path}").GetAwaiter().GetResult();
            if (!res.IsSuccessStatusCode) return null;
            return res.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }
        catch (Exception) { return null; }
    }

    /// Parses Ollama's GET /api/ps response: {"models":[{"name":"...","size":...,"size_vram":...,"expires_at":"..."}]}.
    public static List<LocalModelInfo> ParseOllamaPs(string json)
    {
        var list = new List<LocalModelInfo>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("models", out var models) || models.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var m in models.EnumerateArray())
            {
                var name = Str(m, "name") ?? Str(m, "model");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var size = Long(m, "size");
                var vram = Long(m, "size_vram");
                DateTime? expires = null;
                if (Str(m, "expires_at") is { } exp && DateTimeOffset.TryParse(exp, out var dto))
                    expires = dto.UtcDateTime;
                list.Add(new LocalModelInfo("ollama", "Ollama", name, size, vram, expires));
            }
        }
        catch (Exception) { }
        return list;
    }

    /// Parses LM Studio's GET /api/v0/models response, keeping only models with state == "loaded".
    public static List<LocalModelInfo> ParseLmStudioModels(string json)
    {
        var list = new List<LocalModelInfo>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                return list;
            foreach (var m in data.EnumerateArray())
            {
                if (!string.Equals(Str(m, "state"), "loaded", StringComparison.OrdinalIgnoreCase)) continue;
                var name = Str(m, "id") ?? Str(m, "name");
                if (string.IsNullOrWhiteSpace(name)) continue;
                var size = Long(m, "size_bytes");
                if (size == 0) size = Long(m, "size");
                var vram = Long(m, "vram_bytes");
                if (vram == 0) vram = Long(m, "size_vram");
                list.Add(new LocalModelInfo("lmstudio", "LM Studio", name, size, vram, null));
            }
        }
        catch (Exception) { }
        return list;
    }

    static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    static long Long(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) && n > 0 ? n : 0;
}
