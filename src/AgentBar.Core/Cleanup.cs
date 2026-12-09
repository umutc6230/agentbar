using System.IO;
using System.Runtime.InteropServices;

namespace AgentBar;

/// A temporary folder an agent left behind (PRD FR-C06). <paramref name="Rule"/> says which pattern found it.
public sealed record TempCandidate(string Path, string Rule, string Root, long Bytes, int Files, DateTime NewestUtc, bool Truncated);

/// Finds old temporary folders agents leave behind and moves chosen ones to the Recycle Bin. Never deletes
/// permanently, never follows a junction or symlink, never touches anything outside an allowed root, a git
/// repository, or a folder a running process uses.
public static class Cleanup
{
    public static readonly TimeSpan MinAge = TimeSpan.FromHours(24);
    const int MaxFilesWalked = 20_000;

    public sealed record Rule(string Name, string Root, string Pattern);

    /// Built-in patterns: browser profiles of Playwright / Puppeteer MCP servers and npx package caches.
    public static IReadOnlyList<Rule> BuiltinRules()
    {
        var temp = System.IO.Path.GetTempPath();
        var npx = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "npm-cache", "_npx");
        return
        [
            new("Playwright", temp, "playwright*"),
            new("Puppeteer", temp, "puppeteer*"),
            new(L.T("npx önbelleği", "npx cache"), npx, "*"),
        ];
    }

    /// User folders from settings: every old child of each folder is a candidate.
    public static IEnumerable<Rule> UserRules(IEnumerable<string> folders) =>
        folders.Where(f => f.Length > 3 && Directory.Exists(f)).Select(f => new Rule(System.IO.Path.GetFileName(f.TrimEnd('\\')), f, "*"));

    /// Old, unused candidates. <paramref name="inUse"/> holds paths running processes point at (lower case).
    public static List<TempCandidate> Find(IEnumerable<Rule> rules, IReadOnlyCollection<string> inUse, DateTime nowUtc)
    {
        var result = new List<TempCandidate>();
        foreach (var rule in rules)
        {
            if (!Directory.Exists(rule.Root) || IsReparse(rule.Root)) continue;
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateDirectories(rule.Root, rule.Pattern).ToList(); }
            catch (Exception) { continue; }
            foreach (var dir in entries)
            {
                if (Check(dir, rule.Root, inUse) != null) continue;
                var (bytes, files, newest, truncated) = Measure(dir);
                // a walk cut short has not seen every file: it cannot prove the folder is old, nor its size
                if (truncated || newest == null || nowUtc - newest.Value < MinAge) continue;
                result.Add(new TempCandidate(dir, rule.Name, rule.Root, bytes, files, newest.Value, truncated));
            }
        }
        return result.OrderByDescending(c => c.Bytes).ToList();
    }

    /// Why this folder must not be removed, or null. Run again right before removing it.
    public static string? Check(string dir, string root, IReadOnlyCollection<string> inUse)
    {
        string full, rootFull;
        try
        {
            full = System.IO.Path.GetFullPath(dir).TrimEnd('\\');
            rootFull = System.IO.Path.GetFullPath(root).TrimEnd('\\');
        }
        catch (Exception) { return L.T("Geçersiz yol", "Invalid path"); }
        if (!Directory.Exists(full)) return L.T("Klasör yok", "Folder is gone");
        if (!full.StartsWith(rootFull + "\\", StringComparison.OrdinalIgnoreCase)) return L.T("İzin verilen kökün dışında", "Outside the allowed root");
        if (IsReparse(full)) return L.T("Bağlantı (junction/symlink), izlenmez", "A link (junction/symlink), never followed");
        // the final path must stay inside the root even if a parent is a link
        if (FinalPath(full) is not { } real || FinalPath(rootFull) is not { } realRoot)
            return L.T("Gerçek yolu çözülemedi", "Its real path could not be resolved");
        if (!real.StartsWith(realRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            return L.T("Gerçek yolu kökün dışına çıkıyor", "Its real path leaves the root");
        if (Directory.Exists(System.IO.Path.Combine(full, ".git"))) return L.T("Git deposu", "A git repository");
        var lower = full.ToLowerInvariant() + "\\";
        if (inUse.Any(u => (u + "\\").StartsWith(lower, StringComparison.Ordinal) || u.Contains(lower, StringComparison.Ordinal)))
            return L.T("Çalışan bir süreç kullanıyor", "A running process uses it");
        return null;
    }

    /// Size, file count and newest write time, without following links; stops after a bounded number of files.
    static (long Bytes, int Files, DateTime? Newest, bool Truncated) Measure(string dir)
    {
        long bytes = 0;
        var files = 0;
        DateTime? newest = Directory.GetLastWriteTimeUtc(dir);
        var stack = new Stack<string>([dir]);
        while (stack.TryPop(out var d))
        {
            try
            {
                foreach (var e in new DirectoryInfo(d).EnumerateFileSystemInfos())
                {
                    if (e.LastWriteTimeUtc > newest) newest = e.LastWriteTimeUtc;
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (e is DirectoryInfo sub) stack.Push(sub.FullName);
                    else if (e is FileInfo f) { bytes += f.Length; files++; }
                    if (files >= MaxFilesWalked) return (bytes, files, newest, true);
                }
            }
            catch (Exception)
            {
                // a locked subfolder: count what we could, the newest time stays conservative
                newest = DateTime.UtcNow;
            }
        }
        return (bytes, files, newest, false);
    }

    static bool IsReparse(string path)
    {
        try { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
        catch (Exception) { return true; }
    }

    /// Paths running processes point at: their image folders and every path-like token of their command lines
    /// (read in memory, dropped after). Lower case.
    public static HashSet<string> PathsInUse(IEnumerable<ProcInfo> processes)
    {
        var set = new HashSet<string>();
        foreach (var p in processes)
        {
            if (ProcDetails.Read(p.Id) is not { } d) continue;
            if (d.Path is { } path) set.Add(path.ToLowerInvariant());
            if (d.CommandLine is { } cmd)
                foreach (var token in cmd.Split('"', ' '))
                    if (token.Length > 3 && token[1] == ':') set.Add(token.ToLowerInvariant().Replace('/', '\\'));
        }
        return set;
    }

    /// Moves one folder to the Recycle Bin after checking it again; audited. Returns null on success.
    /// shortcut: moving to the Trash exists only for the Windows Recycle Bin; Linux/macOS show the page as unavailable.
    public static bool Supported => OperatingSystem.IsWindows();

    public static string? Recycle(TempCandidate c, IReadOnlyCollection<string> inUse)
    {
        if (!Supported) return L.T("Bu sistemde desteklenmiyor", "Not supported on this system");
        if (Check(c.Path, c.Root, inUse) is { } why) return why;
        if (WouldNotRecycle(c) is { } nuke) return nuke;
        try { Audit.Write(new AuditEntry(DateTime.UtcNow, "recycle", System.IO.Path.GetFileName(c.Path), 0, 0, "started", c.Rule)); }
        catch (Exception e) { return L.T("Denetim kaydı yazılamıyor: ", "Audit log not writable: ") + e.Message; }
        var op = new ShFileOp
        {
            Func = 3,   // FO_DELETE
            From = c.Path + "\0\0",
            // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT: Recycle Bin, no dialogs.
            // FOF_WANTNUKEWARNING: last line of defence if the checks above missed a case; Windows then asks
            // instead of deleting for good without a word (FOF_NOCONFIRMATION alone allows that).
            Flags = 0x0040 | 0x0010 | 0x0400 | 0x0004 | 0x4000,
        };
        var rc = SHFileOperationW(ref op);
        var ok = rc == 0 && !op.Aborted && !Directory.Exists(c.Path);
        try { Audit.Write(new AuditEntry(DateTime.UtcNow, "recycle", System.IO.Path.GetFileName(c.Path), 0, 0, ok ? "Success" : "Failed", $"{c.Rule} {c.Bytes} bytes")); }
        catch (Exception) { }
        return ok ? null : L.T($"Taşınamadı (kod {rc})", $"Could not move it (code {rc})");
    }

    /// Why the Recycle Bin would not keep this folder (Windows would then delete it for good), or null.
    internal static string? WouldNotRecycle(TempCandidate c)
    {
        try
        {
            var root = System.IO.Path.GetPathRoot(System.IO.Path.GetFullPath(c.Path))!;
            var drive = new DriveInfo(root);
            var (nuke, max) = BinSettings(root);
            return RecycleRefusal(drive.DriveType, nuke, max, drive.TotalSize, c.Bytes, c.Truncated);
        }
        catch (Exception e)
        {
            return L.T("Geri Dönüşüm Kutusu denetlenemedi: ", "Could not check the Recycle Bin: ") + e.Message;
        }
    }

    /// Pure rule, kept apart for tests. <paramref name="maxBytes"/>: the bin's size limit on this volume, if set.
    internal static string? RecycleRefusal(DriveType drive, bool nukeOnDelete, long? maxBytes, long volumeBytes, long folderBytes, bool truncated)
    {
        if (drive != DriveType.Fixed) return L.T("Bu sürücüde Geri Dönüşüm Kutusu yok, kalıcı silinirdi", "No Recycle Bin on this drive, it would be deleted for good");
        if (nukeOnDelete) return L.T("Geri Dönüşüm Kutusu kapalı (dosyaları hemen sil), kalıcı silinirdi", "The Recycle Bin is off (delete immediately), it would be deleted for good");
        if (truncated) return L.T("Boyutu ölçülemedi (çok fazla dosya), kalıcı silinebilirdi", "Its size is unknown (too many files), it could be deleted for good");
        // Windows' default bin size is about 5 % of the volume; stay 10 % under the limit
        var limit = maxBytes ?? volumeBytes / 20;
        if (folderBytes > limit / 10 * 9) return L.T("Geri Dönüşüm Kutusu'na sığmaz, kalıcı silinirdi", "Too large for the Recycle Bin, it would be deleted for good");
        return null;
    }

    /// The user's Recycle Bin settings for the volume of <paramref name="root"/>: per volume, global and policy.
    static (bool Nuke, long? MaxBytes) BinSettings(string root)
    {
        if (!OperatingSystem.IsWindows()) return (true, null);
        const string BitBucket = @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket";
        var sb = new System.Text.StringBuilder(64);
        var guid = GetVolumeNameForVolumeMountPointW(root, sb, (uint)sb.Capacity)
            && System.Text.RegularExpressions.Regex.Match(sb.ToString(), @"\{[0-9A-Fa-f-]+\}") is { Success: true } m ? m.Value : null;
        using var global = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(BitBucket);
        using var volume = guid != null ? Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{BitBucket}\Volume\{guid}") : null;
        using var policy = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer");
        var nuke = (volume?.GetValue("NukeOnDelete") ?? global?.GetValue("NukeOnDelete")) is int n && n != 0
            || policy?.GetValue("NoRecycleFiles") is int p && p != 0;
        long? max = volume?.GetValue("MaxCapacity") is int mb ? mb * (1L << 20) : null;
        return (nuke, max);
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetVolumeNameForVolumeMountPointW(string mountPoint, System.Text.StringBuilder name, uint size);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ShFileOp
    {
        public IntPtr Hwnd;
        public uint Func;
        [MarshalAs(UnmanagedType.LPWStr)] public string From;
        [MarshalAs(UnmanagedType.LPWStr)] public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool Aborted;
        public IntPtr NameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? ProgressTitle;
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHFileOperationW(ref ShFileOp op);

    /// The path with every link resolved, or null.
    static string? FinalPath(string path)
    {
        var h = CreateFileW(path, 0, 7, IntPtr.Zero, 3, 0x02000000 /* BACKUP_SEMANTICS: open a directory */, IntPtr.Zero);
        if (h == new IntPtr(-1)) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024);
            var n = GetFinalPathNameByHandleW(h, sb, (uint)sb.Capacity, 0);
            if (n == 0 || n >= sb.Capacity) return null;
            var s = sb.ToString();
            return s.StartsWith(@"\\?\UNC\") ? @"\\" + s[8..] : s.StartsWith(@"\\?\") ? s[4..] : s;
        }
        finally
        {
            CloseHandle(h);
        }
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string name, uint access, uint share, IntPtr sec, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern uint GetFinalPathNameByHandleW(IntPtr h, System.Text.StringBuilder path, uint size, uint flags);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
}
