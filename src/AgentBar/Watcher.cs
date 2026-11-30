using System.Windows.Threading;

namespace AgentBar;

/// Scans in the background and hands each result to the UI thread. A failed scan keeps the last good result
/// and reports why, so the strip can show it is degraded instead of going blank.
public sealed class Watcher
{
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly CpuSampler cpu = new();
    readonly CancellationTokenSource stop = new();

    public ScanResult? Last { get; private set; }
    public string? Error { get; private set; }
    public DateTime? LastOkUtc { get; private set; }

    /// Raised on the UI thread after every scan.
    public event Action? Changed;

    /// PRD 7.4 FR-R04: 2 s while the panel is open, 5 s otherwise.
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(5);

    CancellationTokenSource wait = new();

    public void Start() => Task.Run(Loop);

    public void Stop() => stop.Cancel();

    /// Ends the current wait: the next scan starts now (one loop, never a second one).
    public void ScanNow() => wait.Cancel();

    async Task Loop()
    {
        while (!stop.IsCancellationRequested)
        {
            ScanResult? result = null;
            string? error = null;
            try
            {
                result = Scanner.Run(cpu: cpu);
            }
            catch (Exception e)
            {
                error = e.Message;
            }
            await ui.InvokeAsync(() =>
            {
                if (result != null)
                {
                    Last = result;
                    LastOkUtc = result.AtUtc;
                }
                Error = error;
                Changed?.Invoke();
            });
            wait = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            try { await Task.Delay(Interval, wait.Token); } catch (OperationCanceledException) { }
        }
    }
}
