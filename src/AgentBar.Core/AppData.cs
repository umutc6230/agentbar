using System.Text.Json;

namespace AgentBar;

/// Platform application data directory (settings, state, audit).
/// Windows: %LOCALAPPDATA%\agentbar
/// Linux: $XDG_DATA_HOME/agentbar or ~/.local/share/agentbar
/// macOS: ~/Library/Application Support/AgentBar
public static class AppData
{
    /// AGENTBAR_DATA_DIR overrides it: a separate settings/audit folder for trying a build next to the real one.
    public static string Dir => Environment.GetEnvironmentVariable("AGENTBAR_DATA_DIR") is { Length: > 0 } d ? d : PlatformBackend.Current.DataDirectory;

    public static void WriteAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }
}

/// settings.json: what the user changed. Hard guards are not here: they cannot be relaxed.
/// <param name="CustomAgents">The user's own agents as "image=Name" (matched by file name only).</param>
/// <param name="Wsl">Look inside running WSL distributions (off by default; starts no distribution).</param>
/// <param name="KeepAwake">Keep the PC from sleeping while an agent works (off by default).</param>
public sealed record Settings(List<string> ProtectedImages, bool Notifications, List<string>? CustomAgents = null, bool Wsl = false, bool KeepAwake = false,
    List<string>? TempFolders = null, bool AllMonitors = false, string? AiModel = null, string? Language = null, string? Appearance = null,
    bool AutoCloseIdle = false, bool AutoCloseServices = false, int AutoCloseIdleMinutes = 45, int AutoCloseCountdownSeconds = 60, List<string>? AutoCloseExempt = null,
    bool GlobalHotkey = true, bool PixelLoadGlow = true, Dictionary<string, int>? IdleMinutesByAgent = null)
{
    static string FilePath => Path.Combine(AppData.Dir, "settings.json");

    public static Settings Load()
    {
        if (!File.Exists(FilePath)) return Default;
        try { return Parse(File.ReadAllText(FilePath)); }
        catch (JsonException e)
        {
            // keep the broken file: the next save would otherwise replace the user's lists with the defaults unseen
            try { File.Copy(FilePath, FilePath + ".bad", overwrite: true); } catch (Exception) { }
            Log.ErrorOnce("settings", e);
            return Default;
        }
        catch (Exception e)
        {
            Log.ErrorOnce("settings", e);
            return Default;
        }
    }

    public static readonly Settings Default = new([], true);

    /// A hand-written file may leave out the list: a null list would break every scan.
    internal static Settings Parse(string json) => JsonSerializer.Deserialize<Settings>(json) is { } s
        ? s.ProtectedImages == null ? s with { ProtectedImages = [] } : s
        : Default;

    /// Built-in signatures plus the user's own "image=Name" rules (never able to override a built-in).
    public IReadOnlyList<Signature> Signatures()
    {
        var custom = (CustomAgents ?? []).Select(r => r.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(p => p.Length == 2 && p[0].Length > 0 && p[1].Length > 0
                && (!OperatingSystem.IsWindows() || p[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            .Select(p => new Signature("custom:" + p[0].ToLowerInvariant(), p[1], AgentKind.Agent, [p[0]]));
        return [.. Agents.Builtin, .. custom];
    }

    public void Save() => AppData.WriteAtomic(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
}

/// state.json: peak memory of finished agent sessions (capacity estimate, PRD 7.4) and when each live
/// session last used CPU, so idle times survive a restart. Keys are agent:pid:creation-time, so a reused PID
/// never inherits an old entry.
public sealed record SavedState(List<long> SessionPeaks, Dictionary<string, DateTime>? LastActive = null)
{
    const int Keep = 50;
    static string FilePath => Path.Combine(AppData.Dir, "state.json");

    public static SavedState Load()
    {
        try { return JsonSerializer.Deserialize<SavedState>(File.ReadAllText(FilePath)) ?? new([]); }
        catch (Exception) { return new([]); }
    }

    public void Add(long peak)
    {
        SessionPeaks.Add(peak);
        if (SessionPeaks.Count > Keep) SessionPeaks.RemoveRange(0, SessionPeaks.Count - Keep);
        Save();
    }

    public void Save()
    {
        try { AppData.WriteAtomic(FilePath, JsonSerializer.Serialize(this)); } catch (Exception) { }
    }
}
