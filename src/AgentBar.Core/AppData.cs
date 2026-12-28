using System.Text.Json;
using System.Text.Json.Serialization;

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
        // a linked settings file (dotfiles) stays a link: replace what it points to
        if (File.Exists(path) && File.ResolveLinkTarget(path, returnFinalTarget: true) is { } target) path = target.FullName;
        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";   // two writers must not share one
        var how = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows() && File.Exists(path)) how.UnixCreateMode = File.GetUnixFileMode(path);
        try
        {
            using (var w = new StreamWriter(tmp, new System.Text.UTF8Encoding(false), how)) w.Write(text);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(tmp); } catch (Exception) { }
            throw;
        }
    }
}

/// settings.json: what the user changed. Hard guards are not here: they cannot be relaxed.
/// <param name="CustomAgents">The user's own agents as "image=Name" (matched by file name only).</param>
/// <param name="Wsl">Look inside running WSL distributions (off by default; starts no distribution).</param>
/// <param name="KeepAwake">Keep the PC from sleeping while an agent works (off by default).</param>
/// <param name="AgentDock">Windows: the dock at the bottom of the primary screen instead of the strip (off by default).</param>
/// <param name="StatusIsland">Windows: the capsule at the top of the primary screen instead of the strip (off by default).</param>
/// <param name="DockPins">Agent ids pinned to the dock, in the user's order. Only ids, never paths or commands.</param>
public sealed record Settings(List<string> ProtectedImages, bool Notifications, List<string>? CustomAgents = null, bool Wsl = false, bool KeepAwake = false,
    List<string>? TempFolders = null, bool AllMonitors = false, string? AiModel = null, string? Language = null, string? Appearance = null,
    bool AutoCloseIdle = false, bool AutoCloseServices = false, int AutoCloseIdleMinutes = 45, int AutoCloseCountdownSeconds = 60, List<string>? AutoCloseExempt = null,
    bool GlobalHotkey = true, bool PixelLoadGlow = true, Dictionary<string, int>? IdleMinutesByAgent = null,
    bool AgentDock = false, bool StatusIsland = false, [property: JsonConverter(typeof(LenientStrings))] List<string>? DockPins = null)
{
    static string FilePath => Path.Combine(AppData.Dir, "settings.json");

    public static Settings Load()
    {
        if (!File.Exists(FilePath)) return Default;
        try { return Parse(ReadRetrying(FilePath)); }
        catch (JsonException e)
        {
            // keep the broken file: the next save would otherwise replace the user's lists with the defaults unseen
            try { File.Copy(FilePath, FilePath + ".bad", overwrite: true); } catch (Exception) { }
            Log.ErrorOnce("settings", e);
            return Default;
        }
        catch (Exception e)
        {
            unread = true;
            Log.ErrorOnce("settings", e);
            return Default;
        }
    }

    static bool unread;   // the file exists but could not be opened: keep a copy before the first save replaces it

    /// Another program (backup, antivirus) may hold the file for a moment; falling back to the defaults would let the
    /// next save drop the user's protected list.
    static string ReadRetrying(string path)
    {
        for (var left = 5; ; left--)
        {
            try { return File.ReadAllText(path); }
            catch (IOException) when (left > 0) { Thread.Sleep(100); }
        }
    }

    public static readonly Settings Default = new([], true);

    /// A hand-written file may leave out the list: a null list would break every scan.
    internal static Settings Parse(string json)
    {
        if (JsonSerializer.Deserialize<Settings>(json) is not { } s) return Default;
        if (s.ProtectedImages == null) s = s with { ProtectedImages = [] };
        return s.DockPins == null ? s : s with { DockPins = DockModel.CleanPins(s.DockPins) };
    }

    /// Built-in signatures plus the user's own "image=Name" rules (never able to override a built-in).
    public IReadOnlyList<Signature> Signatures()
    {
        var custom = (CustomAgents ?? []).Select(r => r.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(p => p.Length == 2 && p[0].Length > 0 && p[1].Length > 0
                && (!OperatingSystem.IsWindows() || p[0].EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            .Select(p => new Signature("custom:" + p[0].ToLowerInvariant(), p[1], AgentKind.Agent, [p[0]]));
        return [.. Agents.Builtin, .. custom];
    }

    public void Save()
    {
        if (unread && File.Exists(FilePath)) File.Copy(FilePath, FilePath + ".bad", overwrite: true);
        unread = false;
        AppData.WriteAtomic(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}

/// Reads the strings of a list and skips anything else: one bad pin must not cost the user every other setting.
sealed class LenientStrings : JsonConverter<List<string>>
{
    public override List<string>? Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) { reader.Skip(); return null; }
        var list = new List<string>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType == JsonTokenType.String) list.Add(reader.GetString()!);
            else reader.Skip();
        }
        return list;
    }

    public override void Write(Utf8JsonWriter writer, List<string> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var s in value) writer.WriteStringValue(s);
        writer.WriteEndArray();
    }
}

/// state.json: peak memory of finished agent sessions (capacity estimate, PRD 7.4) and when each live
/// session last used CPU, so idle times survive a restart. Keys are agent:pid:creation-time, so a reused PID
/// never inherits an old entry. IdleSince is when the idle stretch began as of SavedUtc.
public sealed record SavedState(List<long> SessionPeaks, Dictionary<string, DateTime>? LastActive = null,
    Dictionary<string, DateTime>? IdleSince = null, DateTime? SavedUtc = null)
{
    /// Only a quick restart (an update) keeps the idle time: over a longer gap nobody saw whether the session worked.
    static readonly TimeSpan QuickRestart = TimeSpan.FromMinutes(5);

    /// The start of the session's idle stretch, moved on by the time AgentBar was closed; null to start over.
    public DateTime? ResumeIdle(string key, DateTime nowUtc) =>
        SavedUtc is { } at && nowUtc >= at && nowUtc - at <= QuickRestart && IdleSince?.TryGetValue(key, out var since) == true
            ? since + (nowUtc - at) : null;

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
