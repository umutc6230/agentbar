namespace AgentBar;

/// Error log in the app data folder (logs\agentbar.log, about 1 MB, one older file kept), so a crash or a failing
/// scan can be diagnosed afterwards. Only errors and where they happened: no command lines, prompts or keys.
public static class Log
{
    const long MaxBytes = 1 << 20;
    static readonly object Lock = new();
    static string? lastRepeat;

    public static string Path { get; set; } = System.IO.Path.Combine(AppData.Dir, "logs", "agentbar.log");

    public static void Error(string where, Exception? e = null, string? message = null)
    {
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                var info = new FileInfo(Path);
                if (info.Exists && info.Length > MaxBytes) File.Move(Path, Path + ".1", overwrite: true);
                File.AppendAllText(Path, $"{DateTime.UtcNow:O} {where}: {message}{(message != null && e != null ? " " : "")}{e}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // logging must never take the app down
        }
    }

    /// Logs only when the text differs from the last repeated error (a scan failing every 5 s logs once).
    public static void ErrorOnce(string where, Exception e)
    {
        var key = where + e.Message;
        lock (Lock)
        {
            if (key == lastRepeat) return;
            lastRepeat = key;
        }
        Error(where, e);
    }

    /// Clears the repeat filter after a success, so the same error is logged again if it comes back.
    public static void Recovered()
    {
        lock (Lock) lastRepeat = null;
    }

    /// Unhandled exceptions on any thread and unobserved task exceptions go to the log.
    public static void CatchUnhandled()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Error("unhandled", e.ExceptionObject as Exception, e.IsTerminating ? "terminating" : null);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Error("task", e.Exception);
            e.SetObserved();
        };
    }
}
