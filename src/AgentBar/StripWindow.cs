// limitbar-win eec98df src/LimitBar/StripWindow.cs'ten uyarlandi (MIT, THIRD_PARTY_NOTICES.md)
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace AgentBar;

/// The strip on the taskbar, just left of the notification area (or of LimitBar's strip): one mark per running
/// agent, its session count, and the agents' memory. Hover opens the panel after 150 ms, leaving the strip or
/// the panel closes it after 250 ms; a click pins it open (click again, or click elsewhere, to close).
/// Neither window is ever activated.
public sealed class StripWindow : System.Windows.Window
{
    readonly Watcher watcher;
    readonly Border item;
    readonly DispatcherTimer keepOnTop, hover;
    Native.RECT lastTaskbar, lastNeighbour;
    public readonly PanelWindow Panel;
    readonly ToastWindow toast = new();
    readonly AutoIdleTracker autoIdle = new();
    bool pinned;
    DateTime? enteredAt, leftAt;
    bool clickClosed;   // closed by a click: no hover re-open until the cursor leaves the strip
    int lastClickEpoch;

    /// The panel stays open while this is true (a confirmation is on screen).
    public Func<bool>? HoldPanel { get; set; }

    /// The taskbar this strip sits on: zero for the primary one, else a Shell_SecondaryTrayWnd (another monitor).
    readonly IntPtr secondaryTray;
    bool Primary => secondaryTray == IntPtr.Zero;

    /// The agent dock and the status island; the primary strip owns the only ones.
    readonly DesktopViews? views;
    /// Neither the strip nor a view in its place is on screen: a full-screen app is in front.
    bool Away => !IsVisible && views?.Showing != true;
    Func<Rect>? panelOpener;          // the part of the dock or the island the panel hangs on; null: this strip
    static StripWindow? panelOwner;   // the strip whose panel was opened last: only one panel at a time
    const int HotkeyId = 0x4142;
    const int WmHotkey = 0x0312;
    bool hotkeyRegistered;

    public StripWindow(Watcher watcher, IntPtr secondaryTray = default)
    {
        this.watcher = watcher;
        this.secondaryTray = secondaryTray;
        Panel = new PanelWindow(watcher)
        {
            Relayout = PlacePanel,
            JumpToSession = item => JumpToAttention(item),
            ActiveCountdown = () => toast.IsCountdownActive
                ? (toast.CountdownItems.Count, toast.CountdownSecondsLeft,
                    PanelRows.ReclaimableBytes(toast.CountdownItems.Select(i => i.Session)),
                    string.Join(", ", toast.CountdownItems.Take(2).Select(i => i.Session.Name)),
                    toast.CancelCountdown, toast.ConfirmCountdownNow)
                : null,
        };
        toast.CountdownChanged += () => { if (Panel.IsVisible) { Panel.Render(); PlacePanel(); } };
        HoldPanel = () => Panel.Flyout.Holding;
        hover = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Input, (_, _) => Track(), Dispatcher);
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Title = "AgentBar";
        item = new Border
        {
            // nearly transparent, so the whole strip takes the hover and the click
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), CornerRadius = new CornerRadius(4),
            Padding = new Thickness(7, 0, 7, 0), VerticalAlignment = VerticalAlignment.Stretch,
        };
        Content = item;
        keepOnTop = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => Position(), Dispatcher);
        item.ContextMenu = Menu();
        item.ContextMenuOpening += (_, _) =>
        {
            HidePanel(evenIfPinned: true);
            clickClosed = true;
            var menu = item.ContextMenu;
            menu.PlacementTarget = item;
            var r = Native.Rect(new WindowInteropHelper(this).Handle);
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var workArea = MonitorWorkArea();
            menu.Placement = r.Top / scale < workArea.Top + workArea.Height / 2
                ? System.Windows.Controls.Primitives.PlacementMode.Bottom
                : System.Windows.Controls.Primitives.PlacementMode.Top;
        };
        void Appearance()
        {
            item.ContextMenu = Menu();
            Render();
            if (Panel.IsVisible) PlacePanel();
            Panel.Flyout.RefreshAppearance();
        }
        watcher.AppearanceChanged += Appearance;
        item.MouseEnter += (_, _) => hover.Start();
        item.MouseLeftButtonUp += (_, _) => Clicked();

        SourceInitialized += (_, _) =>
        {
            Native.MakeToolWindow(this);
            if (Primary)
            {
                HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook(WndProc);
                ApplyHotkey();
            }
            Render();
            views?.Apply();
            keepOnTop.Start();
        };
        Closed += (_, _) =>
        {
            // strips of other monitors are rebuilt on every display change: leave nothing of the old one behind
            UnregisterHotkey();
            keepOnTop.Stop();
            hover.Stop();
            watcher.AppearanceChanged -= Appearance;
            watcher.SettingsChanged -= ApplyHotkey;
            watcher.Changed -= Render;
            watcher.Changed -= Notify;
            toast.CancelCountdown();
            views?.Dispose();
            if (panelOwner == this) panelOwner = null;
            Panel.Close();
            toast.Close();
        };
        watcher.SettingsChanged += ApplyHotkey;
        watcher.Changed += Render;
        if (Primary) views = new DesktopViews(watcher, this);   // before Notify: it asks whether the island shows the event
        toast.Clicked = () => { ShowPanel(pin: true); if (Panel.IsVisible) Panel.Flyout.Open(FlyoutWindow.Page.Residues, null); };
        watcher.Changed += Notify;
        void Notify()
        {
            if (!Primary || Away || watcher.Last == null) return;   // one notice, not one per screen
            var wa = MonitorWorkArea();
            if (toast.IsCountdownActive && toast.CountdownItems.Any(i => !watcher.StillIdle(watcher.Last, i)))
                toast.CancelCountdown();
            if (watcher.Error == null && watcher.Settings.AutoCloseIdle && !toast.IsCountdownActive)
            {
                var idleCandidates = autoIdle.SelectCandidates(
                    watcher.Last, watcher.Settings, watcher.IdleFor, watcher.HookFor, watcher.GpuFor, DateTime.UtcNow);
                if (idleCandidates.Count > 0)
                {
                    toast.OfferAutoClose(idleCandidates, watcher.Settings.AutoCloseCountdownSeconds, StripRect(),
                        confirm: items => watcher.RunAutoClose(items, autoIdle,
                            (title, text) => { if (!Away) toast.ShowInfo(title, text, StripRect(), MonitorWorkArea()); }),
                        cancel: items => autoIdle.Snooze(items.Select(i => i.Session.Key), DateTime.UtcNow),
                        workArea: wa);
                    return;
                }
            }
            if (!watcher.Settings.Notifications || Panel.IsVisible || toast.IsCountdownActive) return;
            var waiting = watcher.Last.Sessions.Where(s => watcher.HookFor(s)?.InputRequired == true)
                .Select(s => (s.Key + watcher.HookFor(s)!.AtUtc.Ticks, s.Name + (watcher.HookFor(s)!.Project is { } p ? " · " + p : ""))).ToList();
            if (views?.IslandShows == true) toast.SkipWaiting(waiting.Select(w => w.Item1));
            else if (toast.OfferWaiting(waiting, StripRect(), wa, onClick: () => JumpToAttention())) return;
            if (watcher.History.NextGrowth(watcher.Last.Sessions, watcher.TrendFor) is { } growth)
                toast.ShowInfo(L.T("Bellek kullanımı artıyor", "Memory usage rising"), growth, StripRect(), wa);
            else toast.Offer(watcher.Residues, StripRect(), wa);
        }
        if (Primary) SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.BeginInvoke(() => { watcher.ApplyAppearance(); });
    }

    void ApplyHotkey()
    {
        if (!Primary) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        UnregisterHotkey();
        if (watcher.Settings.GlobalHotkey)
            hotkeyRegistered = Native.RegisterQuickJumpHotkey(hwnd, HotkeyId);
    }

    void UnregisterHotkey()
    {
        if (!hotkeyRegistered) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero) Native.UnregisterQuickJumpHotkey(hwnd, HotkeyId);
        hotkeyRegistered = false;
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == HotkeyId)
        {
            handled = true;
            JumpToAttention();
        }
        return IntPtr.Zero;
    }

    /// Focuses the next waiting/finished agent session; if none waits, toggles the panel.
    public void JumpToAttention(AttentionItem? specific = null)
    {
        var scan = watcher.Last;
        AttentionItem? target;
        if (specific != null)
        {
            watcher.Attention.MarkSeen(specific);
            target = specific;
        }
        else
        {
            target = watcher.Attention.Next(watcher.AttentionItems);
        }

        if (target == null || scan == null)
        {
            if (Panel.IsVisible) HidePanel(evenIfPinned: true);
            else ShowPanel(pin: true);
            return;
        }

        if (target.Session.Processes.Count > 0 && Native.FocusLauncher(scan, target.Session.Processes[0].Id))
        {
            HidePanel(evenIfPinned: true);
            var title = target.Kind == AttentionKind.Waiting
                ? L.T("⏳ Öne getirildi", "⏳ Focused")
                : L.T("✓ Öne getirildi", "✓ Focused");
            var label = target.Session.Name + (target.Project is { } proj ? " · " + proj : "");
            if (!Away) toast.ShowInfo(title, label, StripRect(), MonitorWorkArea());
        }
        else
        {
            ShowPanel(pin: true);
            if (Panel.IsVisible) Panel.Flyout.Open(FlyoutWindow.Page.Agent, target.Session.Agent);
        }
        views?.Refresh();   // a finished turn that was jumped to leaves the island now, not after the next scan
    }

    /// The dock, the island and their list: goes to this session and no other. Its finished turn counts as seen only
    /// once its window is in front; a prompt keeps waiting until the agent itself reports an answer.
    internal FocusResult GoTo(SessionView session, AttentionItem? item = null)
    {
        if (watcher.Last is not { } scan) return FocusResult.NoWindow;
        var result = Native.FocusSession(scan, session);
        if (result == FocusResult.Closed) watcher.ScanNow();
        if (result != FocusResult.Shown) return result;
        item ??= watcher.AttentionItems.FirstOrDefault(i => i.Session.Key == session.Key);
        if (item != null) watcher.Attention.MarkSeen(item);
        if (HoldPanel?.Invoke() != true) HidePanel(evenIfPinned: true);
        views?.Refresh();
        return result;
    }

    /// The overview button of the dock and the island: the same panel as the strip's, hung on that button.
    internal void TogglePanel(Func<Rect> opener)
    {
        if (Panel.IsVisible) { HidePanel(evenIfPinned: true); return; }
        panelOpener = opener;
        ShowPanel(pin: true);
        if (!Panel.IsVisible) panelOpener = null;   // another screen's panel is busy with a confirmation
    }

    /// The strip's own rectangle, in device-independent units.
    Rect MonitorWorkArea()
    {
        var scale = VisualTreeHelper.GetDpi(this);
        return Native.WorkArea(new WindowInteropHelper(this).Handle, scale.DpiScaleX, scale.DpiScaleY);
    }

    Rect StripRect()
    {
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var r = Native.Rect(new WindowInteropHelper(this).Handle);
        return new Rect(r.Left / scale, r.Top / scale, r.Width / scale, r.Height / scale);
    }

    void PlacePanel()
    {
        Panel.Render();
        PlaceOnly();
    }

    void PlaceOnly() => Panel.Place(panelOpener?.Invoke() ?? StripRect(), MonitorWorkArea(), aboveOrBelow: panelOpener != null);

    /// The cursor is on what the panel hangs on: that click is the opener's own business.
    bool OverOpener(Native.POINT p)
    {
        if (panelOpener == null) return false;
        var r = panelOpener();
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        return new Rect(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale).Contains(p.X, p.Y);
    }

    public void ShowPanel(bool pin = false)
    {
        if (!Panel.IsVisible)
        {
            if (panelOwner is { } other && other != this && other.Panel.IsVisible)
            {
                // a pinned panel or a confirmation on another screen is not dropped for a passing cursor
                if (other.HoldPanel?.Invoke() == true || (other.pinned && !pin)) return;
                other.HidePanel(evenIfPinned: true);
            }
            panelOwner = this;
            watcher.Interval = TimeSpan.FromSeconds(2);   // PRD FR-R04: faster while someone is looking
            watcher.ScanNow();
            PlacePanel();
            Panel.Show();
            if (panelOpener == null) item.Background = Theme.Fg(0.1);
        }
        if (pin)
        {
            pinned = true;
            Native.ClearClicks(out lastClickEpoch);
            hover.Start();
        }
    }

    public void HidePanel(bool evenIfPinned)
    {
        if (pinned && !evenIfPinned) return;
        if (HoldPanel?.Invoke() == true && !evenIfPinned) return;
        pinned = false;
        leftAt = null;
        panelOpener = null;
        Panel.Hide();
        watcher.Interval = TimeSpan.FromSeconds(5);
        item.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
    }

    void Clicked()
    {
        if (pinned)
        {
            HidePanel(evenIfPinned: true);
            clickClosed = true;
            return;
        }
        ShowPanel(pin: true);
    }

    /// Hover and outside clicks, by polling the cursor while the strip is hovered or the panel is open: WPF's
    /// MouseLeave is unreliable on never-activated layered windows. Stops itself once idle.
    void Track()
    {
        var p = Native.Cursor();
        var overItem = IsVisible && Native.Rect(new WindowInteropHelper(this).Handle).Contains(p);
        var overPanel = Panel.IsVisible && (Native.Rect(new WindowInteropHelper(Panel).Handle).Contains(p)
            || Panel.Flyout.IsVisible && Native.Rect(new WindowInteropHelper(Panel.Flyout).Handle).Contains(p));
        var now = DateTime.Now;
        enteredAt = overItem ? enteredAt ?? now : null;
        if (!overItem) clickClosed = false;
        if (!Panel.IsVisible)
        {
            if (!overItem) hover.Stop();
            else if (!clickClosed && now >= enteredAt!.Value.AddMilliseconds(150)) ShowPanel();
            return;
        }
        if (pinned || Panel.Flyout.IsVisible || HoldPanel?.Invoke() == true)
        {
            // a confirmation on screen survives the cursor leaving, but not a click elsewhere
            if (Native.MousePressed(ref lastClickEpoch) && !overItem && !overPanel && !OverOpener(p) && !Native.OwnMenuOpen())
                HidePanel(evenIfPinned: true);
            return;
        }
        leftAt = overItem || overPanel ? null : leftAt ?? now;
        if (leftAt is { } l && now >= l.AddMilliseconds(250)) HidePanel(evenIfPinned: false);
    }

    void Render()
    {
        var model = StripModel.From(watcher.Last, watcher.Error != null, watcher.Residues.Count(r => r.Score >= 40), s => watcher.HookFor(s)?.InputRequired == true);
        System.Windows.Automation.AutomationProperties.SetName(item, model.Describe());
        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

        if (model.Agents.Count == 0)
        {
            row.Children.Add(Marks.Image("agentbar", "AgentBar", 14, Theme.Tertiary));
        }
        else if (model.TooMany)
        {
            row.Children.Add(Theme.Text(L.T($"{model.Agents.Count} ajan", $"{model.Agents.Count} agents"), 12, Theme.Primary)
                .With(t => t.VerticalAlignment = VerticalAlignment.Center));
        }
        else
        {
            for (var i = 0; i < model.Agents.Count; i++)
            {
                var a = model.Agents[i];
                var cell = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Margin = new Thickness(i > 0 ? 7 : 0, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                };
                var mark = new Grid();
                mark.Children.Add(Marks.Image(a.Agent, a.Name, 13, Theme.Primary));
                if (a.Waiting)
                    mark.Children.Add(new System.Windows.Shapes.Ellipse
                    {
                        Width = 6, Height = 6, Fill = Theme.Warn, HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, -3, 0),
                    });
                cell.Children.Add(mark);
                if (a.Sessions > 1)
                    cell.Children.Add(Theme.Text(a.Sessions.ToString(), 9, Theme.Secondary, FontWeights.SemiBold)
                        .With(t => { t.Margin = new Thickness(1.5, 0, 0, 6); t.VerticalAlignment = VerticalAlignment.Center; }));
                row.Children.Add(cell);
            }
        }

        if (watcher.Last != null)
        {
            var ram = Theme.Text("", 12.5,
                model.Level switch { MemoryLevel.Critical => Theme.Hot, MemoryLevel.Low => Theme.Warn, _ => Theme.Primary },
                model.Level == MemoryLevel.Ok ? FontWeights.Normal : FontWeights.SemiBold);
            ram.Inlines.Add(new Run(L.Bytes(model.AgentBytes)));
            if (model.Degraded)
                ram.Inlines.Add(new Run("!") { FontSize = 8.5, FontWeight = FontWeights.Black, BaselineAlignment = BaselineAlignment.Superscript });
            ram.Margin = new Thickness(9, 0, 0, 0);
            ram.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(ram);
        }
        if (model.Residues > 0)
        {
            var res = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            res.Children.Add(Marks.Image("residue", "", 11, Theme.Warn));
            res.Children.Add(Theme.Text(model.Residues.ToString(), 12.5, Theme.Warn, FontWeights.SemiBold).With(t => { t.Margin = new Thickness(3, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; }));
            row.Children.Add(res);
        }
        item.Child = row;
        Position(force: true);
        if (Panel.IsVisible) PlaceOnly();
    }

    /// Sits on the taskbar just left of the notification area, or of LimitBar's strip when it runs; re-asserted
    /// every 250 ms because clicking the taskbar raises it above every other topmost window. Hidden while a
    /// full-screen app is in front.
    void Position(bool force = false)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var covered = Native.FullScreenAppInFront();
        views?.Follow(covered);
        if (covered)
        {
            toast.CancelCountdown();   // never close something on a countdown nobody can see
            if (IsVisible || Panel.IsVisible) HidePanel(evenIfPinned: true);
            if (IsVisible) Hide();
            return;
        }
        // the dock or the island stands in for the strip; it comes back when they have nothing to show
        var replaced = views?.Showing == true;
        if (replaced == IsVisible) { if (replaced) Hide(); else Show(); }
        Native.RECT tb, notify;
        if (Primary) tb = Native.Taskbar(out notify);
        else
        {
            // another monitor's taskbar: no notification area; keep clear of its clock at the right end
            if (!Native.IsWindow(secondaryTray)) { Close(); return; }
            tb = Native.Rect(secondaryTray);
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            notify = tb with { Left = tb.Right - (int)(150 * dpi) };
        }
        var neighbour = (Primary ? Native.LimitBarStrip(tb) : null) ?? notify;
        if (!force && tb.Equals(lastTaskbar) && neighbour.Equals(lastNeighbour) && Native.IsTopmostAbove(hwnd))
            return;
        lastTaskbar = tb;
        lastNeighbour = neighbour;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        item.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var wDip = Math.Ceiling(item.DesiredSize.Width);
        var horizontal = tb.Width >= tb.Height;
        // shortcut: a vertical taskbar gets a fixed 28-pt-high strip above the tray (or LimitBar's strip).
        var hPx = horizontal ? tb.Height : (int)(28 * scale);
        var wPx = (int)Math.Ceiling(wDip * scale);
        var x = horizontal ? neighbour.Left - wPx - (int)(4 * scale) : tb.Left + (tb.Width - wPx) / 2;
        var y = horizontal ? tb.Top : neighbour.Top - hPx;
        Width = wDip;
        Height = hPx / scale;
        Native.SetTopmost(hwnd, x, y, wPx, hPx, show: !replaced);   // notice cards open here even while it is hidden
    }

    /// Right-click: version, who made it, quit. Settings and details come with the panel (M1).
    internal ContextMenu Menu()
    {
        var m = new ContextMenu();
        MenuItem Item(string header, Action? a = null)
        {
            var i = new MenuItem { Header = header, IsEnabled = a != null };
            if (a != null) i.Click += (_, _) => a();
            m.Items.Add(i);
            return i;
        }
        Item($"AgentBar {Program.Version}");
        Item(L.T("Ürün sahibi: Umut Çelik", "Product Owner: Umut Çelik"));
        Item("X: @umutc6230", () => Theme.Open("https://x.com/umutc6230"));
        Item("GitHub: umutc6230", () => Theme.Open("https://github.com/umutc6230"));
        m.Items.Add(new Separator());
        Item(L.T("Bekleyen ajana atla (Ctrl+Alt+A)", "Jump to waiting agent (Ctrl+Alt+A)"), () => JumpToAttention());
        Item(L.T("Şimdi tara", "Scan now"), watcher.ScanNow);
        Item(L.T("AgentBar'dan çık", "Quit AgentBar"), () => Application.Current.Shutdown());
        return m;
    }
}

static partial class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
        public readonly bool Contains(POINT p) => p.X >= Left && p.X < Right && p.Y >= Top && p.Y < Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }

    [DllImport("user32")] static extern short GetAsyncKeyState(int key);
    [DllImport("user32")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    // Shared click counter across multiple StripWindow instances (multi-monitor) so GetAsyncKeyState's
    // process-global 0x0001 bit is never consumed by one window at the expense of another.
    static int clickEpoch;
    static bool wasButtonDown;

    public static bool MousePressed(ref int seenEpoch)
    {
        var state = GetAsyncKeyState(0x01) | GetAsyncKeyState(0x02);
        var downNow = (state & 0x8000) != 0;
        var tappedSinceLastRead = (state & 0x0001) != 0;
        if ((downNow && !wasButtonDown) || (!downNow && tappedSinceLastRead))
            clickEpoch++;
        wasButtonDown = downNow;
        if (seenEpoch == clickEpoch && !downNow) return false;
        seenEpoch = clickEpoch;
        return true;
    }

    /// Drops the "pressed since last call" bit left over from the click that pinned the panel.
    public static void ClearClicks(out int currentEpoch)
    {
        var state = GetAsyncKeyState(0x01) | GetAsyncKeyState(0x02);
        wasButtonDown = (state & 0x8000) != 0;
        currentEpoch = clickEpoch;
    }

    public static POINT Cursor() { GetCursorPos(out var p); return p; }

    /// A context menu or tooltip of ours is in front (clicking it must not close the panel).
    public static bool OwnMenuOpen()
    {
        GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
        return pid == Environment.ProcessId;
    }

    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string? cls, string? title);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string? cls, string? title);
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32")] static extern int GetSystemMetrics(int i);
    [DllImport("user32", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    [DllImport("user32", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr h, int i, IntPtr v);

    const int GWL_EXSTYLE = -20;
    const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    static readonly IntPtr HWND_TOPMOST = new(-1);
    const uint SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;

    /// Hidden from Alt+Tab, never activated by a click.
    public static void MakeToolWindow(System.Windows.Window w)
    {
        var h = new WindowInteropHelper(w).Handle;
        var ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
        SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MonitorInfo
    {
        public int Size;
        public RECT Bounds;
        public RECT Work;
        public uint Flags;
    }

    [DllImport("user32")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32", EntryPoint = "GetMonitorInfoW")] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    public static Rect WorkArea(IntPtr window, double scaleX, double scaleY)
    {
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(window, 2), ref info)) return SystemParameters.WorkArea;
        var r = info.Work;
        return new Rect(r.Left / scaleX, r.Top / scaleY, (r.Right - r.Left) / scaleX, (r.Bottom - r.Top) / scaleY);
    }

    public static RECT Rect(IntPtr h) { GetWindowRect(h, out var r); return r; }

    [DllImport("user32")] public static extern bool IsWindow(IntPtr h);

    /// Taskbars on the other monitors (Shell_SecondaryTrayWnd), in z-order.
    public static List<IntPtr> SecondaryTaskbars()
    {
        var list = new List<IntPtr>();
        for (var h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_SecondaryTrayWnd", null); h != IntPtr.Zero;
             h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null))
            list.Add(h);
        return list;
    }

    /// The primary taskbar and its notification area (falls back to the bottom-right of the screen).
    public static RECT Taskbar(out RECT notify)
    {
        var tray = FindWindow("Shell_TrayWnd", null);
        if (tray == IntPtr.Zero || !GetWindowRect(tray, out var tb))
        {
            int w = GetSystemMetrics(0), h = GetSystemMetrics(1);
            tb = new RECT { Left = 0, Top = h - 48, Right = w, Bottom = h };
        }
        var n = tray == IntPtr.Zero ? IntPtr.Zero : FindWindowEx(tray, IntPtr.Zero, "TrayNotifyWnd", null);
        if (n == IntPtr.Zero || !GetWindowRect(n, out notify))
            notify = tb with { Left = tb.Right - 200, Top = tb.Bottom - 48 };
        return tb;
    }

    /// LimitBar's strip, if it runs: a visible top-level window titled "LimitBar" that lies inside the taskbar
    /// band (its hover panel has the same title but opens outside the band).
    public static RECT? LimitBarStrip(RECT tb)
    {
        for (var h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, null, "LimitBar"); h != IntPtr.Zero;
             h = FindWindowEx(IntPtr.Zero, h, null, "LimitBar"))
        {
            if (!IsWindowVisible(h) || !GetWindowRect(h, out var r) || r.Width <= 0) continue;
            if (r.Top >= tb.Top && r.Bottom <= tb.Bottom && r.Left >= tb.Left && r.Right <= tb.Right) return r;
        }
        return null;
    }

    public static void SetTopmost(IntPtr h, int x, int y, int w, int hgt, bool show = true) =>
        SetWindowPos(h, HWND_TOPMOST, x, y, w, hgt, SWP_NOACTIVATE | (show ? SWP_SHOWWINDOW : 0));

    /// True when nothing topmost and visible sits above `h` (the taskbar raises itself when clicked).
    public static bool IsTopmostAbove(IntPtr h)
    {
        var tray = FindWindow("Shell_TrayWnd", null);
        for (var w = GetWindow(h, 3 /* GW_HWNDPREV */); w != IntPtr.Zero; w = GetWindow(w, 3))
            if (w == tray) return false;
        return true;
    }

    [DllImport("user32")] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    /// Registers Ctrl+Alt+A as a global quick-jump shortcut; false if already taken by another app.
    public static bool RegisterQuickJumpHotkey(IntPtr hwnd, int id) =>
        RegisterHotKey(hwnd, id, 0x0001 /* ALT */ | 0x0002 /* CONTROL */ | 0x4000 /* NOREPEAT */, 0x41 /* A */);

    public static void UnregisterQuickJumpHotkey(IntPtr hwnd, int id) => UnregisterHotKey(hwnd, id);

    public static bool FullScreenAppInFront()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || !IsWindowVisible(fg) || !GetWindowRect(fg, out var r)) return false;
        var cls = new System.Text.StringBuilder(64);
        GetClassName(fg, cls, cls.Capacity);
        if (cls.ToString() is "WorkerW" or "Progman" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return false;
        return r.Left <= 0 && r.Top <= 0 && r.Right >= GetSystemMetrics(0) && r.Bottom >= GetSystemMetrics(1);
    }
}
