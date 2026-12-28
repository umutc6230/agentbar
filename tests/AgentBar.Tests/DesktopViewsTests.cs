using System.Reflection;
using System.Windows;
using System.Windows.Threading;

namespace AgentBar.Tests;

/// The dock, the island and the picker as real windows, fed with made-up scans; no process is looked at or closed.
[Collection("isolated hook environment")]   // both move AGENTBAR_DATA_DIR
public sealed class DesktopViewsTests : IDisposable
{
    const long GiB = 1L << 30;
    readonly string? before = Environment.GetEnvironmentVariable("AGENTBAR_DATA_DIR");
    readonly string dir = Directory.CreateTempSubdirectory("agentbar-views-").FullName;

    public DesktopViewsTests() => Environment.SetEnvironmentVariable("AGENTBAR_DATA_DIR", dir);

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("AGENTBAR_DATA_DIR", before);
        Directory.Delete(dir, recursive: true);
    }

    internal static void RunSta(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { error = ex; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) throw new AggregateException(error);
    }

    internal static void Pump() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    // a PID no process has (they are multiples of 4): the session counts as closed when it is clicked
    internal static SessionView S(string agent, string name, int n) => new($"{agent}:{n}", agent, name, AgentKind.Agent, false, 1_000_001 + 4 * n,
        DateTime.UtcNow.AddMinutes(-n), null, 0, GiB, GiB, [new ProcessView(1_000_001 + 4 * n, 1, n, "x.exe", 0, GiB, GiB, false)], []);

    internal static ScanResult Scan(params SessionView[] sessions) => new(DateTime.UtcNow, 1, 1,
        new SystemView(16 * GiB, 8 * GiB, 0, 32 * GiB, 0, sessions.Length * GiB, 0, new CapacityEstimate(null, GiB, 0, 0, null)), sessions);

    internal static Watcher MakeWatcher(Settings settings)
    {
        var ui = Dispatcher.CurrentDispatcher;
        return new Watcher(a => ui.InvokeAsync(a).Task, a => ui.BeginInvoke(a)) { Settings = settings };
    }

    internal static void Publish(Watcher w, ScanResult scan, params (SessionView Session, string Event, int MinutesAgo)[] hooks)
    {
        void Set(string property, object value) => typeof(Watcher).GetProperty(property)!.GetSetMethod(nonPublic: true)!.Invoke(w, [value]);
        Set("Last", scan);
        Set("HookStates", hooks.ToDictionary(h => h.Session.Processes[0].Id, h => new HookState(h.Event, null, DateTime.UtcNow.AddMinutes(-h.MinutesAgo))));
        typeof(Watcher).GetMethod("RaiseChanged", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(w, null);
    }

    static int Handlers(Watcher w) => new[] { "Changed", "SettingsChanged", "AppearanceChanged" }
        .Sum(e => (typeof(Watcher).GetField(e, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w) as Delegate)?.GetInvocationList().Length ?? 0);

    internal static DesktopViews Views(StripWindow strip) =>
        (DesktopViews)typeof(StripWindow).GetField("views", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(strip)!;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void EachViewFollowsItsOwnSetting(bool dock, bool island) => RunSta(() =>
    {
        var w = MakeWatcher(Settings.Default with { AgentDock = dock, StatusIsland = island });
        var strip = new StripWindow(w);
        Publish(w, Scan(S("codex", "Codex", 1)));
        w.NotifySettingsChanged();
        Pump();
        Assert.Equal(dock, Views(strip).Dock is { IsVisible: true });
        Assert.Equal(island, Views(strip).Island is { IsVisible: true });
        Assert.Equal(island, Views(strip).IslandShows);
        strip.Close();
    });

    [Fact]
    public void TwentyTimesOnAndOffLeavesNothingBehind() => RunSta(() =>
    {
        var w = MakeWatcher(Settings.Default);
        var strip = new StripWindow(w);
        Publish(w, Scan(S("codex", "Codex", 1), S("codex", "Codex", 2)));
        var handlers = Handlers(w);
        var gone = new List<WeakReference>();
        for (var i = 0; i < 20; i++) Toggle(w, strip, gone);
        Assert.Equal(handlers, Handlers(w));
        for (var i = 0; i < 5 && gone.Any(g => g.IsAlive); i++) { Pump(); GC.Collect(); GC.WaitForPendingFinalizers(); }
        // WPF itself may hold on to the window that was last under input
        Assert.True(gone.Count(g => g.IsAlive) <= 2, $"{gone.Count(g => g.IsAlive)} of {gone.Count} closed windows are still referenced");
        strip.Close();
        Assert.Equal(0, Handlers(w));
    });

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Toggle(Watcher w, StripWindow strip, List<WeakReference> gone)
    {
        w.Settings = w.Settings with { AgentDock = true, StatusIsland = true };
        w.NotifySettingsChanged();
        w.NotifySettingsChanged();   // a second notice must not open a second pair
        Pump();
        var v = Views(strip);
        gone.Add(new WeakReference(v.Dock));
        gone.Add(new WeakReference(v.Island));
        Assert.True(v.Dock!.IsVisible && v.Island!.IsVisible);
        w.Settings = w.Settings with { AgentDock = false, StatusIsland = false };
        w.NotifySettingsChanged();
        Pump();
        Assert.True(v.Dock == null && v.Island == null);
    }

    [Fact]
    public void AFullScreenAppHidesBoth_AndTheyReturnAsSet() => RunSta(() =>
    {
        var w = MakeWatcher(Settings.Default with { AgentDock = true, StatusIsland = true });
        var strip = new StripWindow(w);
        var v = Views(strip);
        Publish(w, Scan(S("codex", "Codex", 1)));
        w.NotifySettingsChanged();
        v.Follow(fullScreen: true);
        Assert.False(v.Dock!.IsVisible || v.Island!.IsVisible || v.IslandShows);
        Publish(w, Scan(S("codex", "Codex", 1), S("gemini", "Gemini CLI", 2)));   // a scan meanwhile must not bring them back
        Assert.False(v.Dock.IsVisible || v.Island!.IsVisible);
        v.Follow(fullScreen: false);
        Assert.True(v.Dock.IsVisible && v.Island!.IsVisible);
        strip.Close();
    });

    [Fact]
    public void ChoosingAViewInSettingsReplacesTheStrip_WhichReturnsWhenThereIsNothingToShow() => RunSta(() =>
    {
        L.Configure("en");
        var w = MakeWatcher(Settings.Default with { Language = "en" });   // choosing applies the language again
        var strip = new StripWindow(w);
        var v = Views(strip);
        Publish(w, Scan(S("codex", "Codex", 1)));
        strip.Show();
        void Position() => typeof(StripWindow).GetMethod("Position", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(strip, [true]);
        void Expect(bool bar, bool dock, bool island)
        {
            Pump();
            Position();
            Assert.Equal((bar, dock, island), (strip.IsVisible, v.Dock is { IsVisible: true }, v.Island is { IsVisible: true }));
        }
        Expect(bar: true, dock: false, island: false);

        var flyout = strip.Panel.Flyout;
        var tab = typeof(FlyoutWindow).GetField("detailsTab", BindingFlags.NonPublic | BindingFlags.Instance)!;
        strip.ShowPanel(pin: true);
        // a click of the real mouse elsewhere on the desktop would close the panel under the test
        ((DispatcherTimer)typeof(StripWindow).GetField("hover", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(strip)!).Stop();
        tab.SetValue(flyout, Enum.Parse(tab.FieldType, "Settings"));
        flyout.Open(FlyoutWindow.Page.Details, null);
        void Choose(string label)
        {
            Pump();
            Radios(flyout).Single(r => (string)r.Content == label).IsChecked = true;
            Pump();
            Assert.True(Radios(flyout).Single(r => (string)r.Content == label).IsChecked);
        }
        Choose("Dock");
        Expect(bar: false, dock: true, island: false);
        Assert.True(Settings.Load().AgentDock);
        Assert.True(flyout.IsVisible);   // the settings stay open while the strip goes
        Choose("Island");
        Expect(bar: false, dock: false, island: true);
        Publish(w, Scan());
        Expect(bar: true, dock: false, island: false);
        Publish(w, Scan(S("codex", "Codex", 1)));
        Expect(bar: false, dock: false, island: true);
        Choose("Strip");
        Expect(bar: true, dock: false, island: false);
        strip.Close();
        L.Configure(null);
    });

    static IEnumerable<System.Windows.Controls.RadioButton> Radios(DependencyObject under)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(under); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(under, i);
            if (child is System.Windows.Controls.RadioButton r) yield return r;
            foreach (var x in Radios(child)) yield return x;
        }
    }

    [Fact]
    public void ViewsStayInTheWorkAreaWithoutFocusOrTaskbarButton() => RunSta(() =>
    {
        var w = MakeWatcher(Settings.Default with { AgentDock = true, StatusIsland = true });
        var strip = new StripWindow(w);
        var v = Views(strip);
        Publish(w, Scan(S("codex", "Codex", 1)));
        w.NotifySettingsChanged();
        Pump();
        var work = Native.PrimaryWorkArea();
        foreach (var window in new Window[] { v.Dock!, v.Island! })
        {
            var r = Native.Rect(new System.Windows.Interop.WindowInteropHelper(window).Handle);
            Assert.True(r.Left >= work.X && r.Right <= work.Right && r.Top >= work.Y && r.Bottom <= work.Bottom);
            Assert.False(window.IsActive || window.ShowInTaskbar || window.ShowActivated);
        }
        strip.Close();
    });

    [Fact]
    public void TheIslandHidesWithoutSessions_TheDockKeepsItsPanelButton() => RunSta(() =>
    {
        var w = MakeWatcher(Settings.Default with { AgentDock = true, StatusIsland = true });
        var strip = new StripWindow(w);
        var v = Views(strip);
        Publish(w, Scan());
        w.NotifySettingsChanged();
        Pump();
        Assert.True(v.Dock!.IsVisible);
        Assert.False(v.Island!.IsVisible);
        strip.Close();
    });

    [Fact]
    public void AClosedSessionLeavesTheListWithANote_AndNoOtherIsChosen() => RunSta(() =>
    {
        var w = MakeWatcher(Settings.Default with { AgentDock = true });
        var strip = new StripWindow(w);
        var a = S("codex", "Codex", 1);
        var b = S("codex", "Codex", 2);
        Publish(w, Scan(a, b), (b, "PermissionRequest", 1));
        w.NotifySettingsChanged();
        var picker = Views(strip).Picker;
        picker.OpenAgent(() => new Rect(400, 700, 40, 48), "codex");
        Assert.Equal([b.Key, a.Key], picker.RowsShown.Select(r => (string)r.Tag));   // waiting first
        Assert.Equal(FocusResult.Closed, strip.GoTo(a));
        picker.OpenAgent(() => new Rect(400, 700, 40, 48), "codex", (a.Key, FocusResult.Closed));
        Assert.Equal([b.Key], picker.RowsShown.Select(r => (string)r.Tag));
        Assert.Single(w.AttentionItems);   // looking and failing consumed nothing
        strip.Close();
    });

    [System.Runtime.InteropServices.DllImport("user32", EntryPoint = "SendMessageW")]
    static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

    [Fact]
    public void ALeftClickWhileTheListIsOpenIsNotLost() => RunSta(() =>
    {
        var w = MakeWatcher(Settings.Default with { AgentDock = true, StatusIsland = true });
        var strip = new StripWindow(w);
        var v = Views(strip);
        Publish(w, Scan(S("codex", "Codex", 1)));
        w.NotifySettingsChanged();
        v.Picker.OpenAgent(() => new Rect(400, 700, 40, 48), "codex");
        foreach (var window in new Window[] { v.Dock!, v.Island! })
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            // WM_MOUSEACTIVATE for WM_LBUTTONDOWN on the client area must be answered with MA_NOACTIVATE
            Assert.Equal(3, SendMessage(hwnd, 0x21, hwnd, 0x0201_0001));
            Assert.True(v.Picker.IsVisible);
        }
        strip.Close();
    });

    [Fact]
    public void TheSearchTextIsForgottenWhenTheListCloses() => RunSta(() =>
    {
        var w = MakeWatcher(Settings.Default with { AgentDock = true });
        var strip = new StripWindow(w);
        Publish(w, Scan(S("codex", "Codex", 1), S("gemini", "Gemini CLI", 2)));
        w.NotifySettingsChanged();
        var picker = Views(strip).Picker;
        picker.OpenAgent(() => new Rect(400, 700, 40, 48), "codex");
        picker.SearchBox!.Text = "gemini";
        Assert.Equal(["gemini:2"], picker.RowsShown.Select(r => (string)r.Tag));
        picker.Dismiss();
        picker.OpenAgent(() => new Rect(400, 700, 40, 48), "codex");
        Assert.Equal("", picker.SearchBox!.Text);
        Assert.Equal(["codex:1"], picker.RowsShown.Select(r => (string)r.Tag));
        strip.Close();
    });

    [Fact]
    public void APromptShownOnTheIslandGetsNoCardLater() => RunSta(() =>
    {
        var toast = new ToastWindow();
        toast.SkipWaiting(["k1"]);
        Assert.False(toast.OfferWaiting([("k1", "Codex")], new Rect(0, 0, 100, 40)));
        toast.Close();
    });
}
