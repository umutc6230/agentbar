using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace AgentBar.Desktop;

/// The Linux / macOS front end: the Windows panel and side cards, opened from a tray (menu bar) icon instead of
/// the taskbar strip. Scanning, toasts and the idle auto-close work as they do on Windows.
public sealed class App : Application
{
    Watcher? watcher;
    PanelWindow? panel;
    TrayIcon? tray;
    readonly ToastWindow toast = new();
    readonly AutoIdleTracker autoIdle = new();

    public override void Initialize() => Styles.Add(new FluentTheme());

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            // log and keep the tray running instead of vanishing
            Log.Error("ui", e.Exception);
            e.Handled = true;
        };

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var w = watcher = new Watcher(a => Dispatcher.UIThread.InvokeAsync(a).GetTask(), a => Dispatcher.UIThread.Post(a)) { ReloadTheme = Look.Reload };
            L.Configure(w.Settings.Language);
            Look.Reload(w.Settings.Appearance);
            panel = new PanelWindow(w)
            {
                Relayout = PlacePanel,
                JumpToSession = item => JumpToAttention(item),
                ActiveCountdown = () => toast.IsCountdownActive
                    ? (toast.CountdownItems.Count, toast.CountdownSecondsLeft,
                        string.Join(", ", toast.CountdownItems.Take(2).Select(i => i.Session.Name)),
                        toast.CancelCountdown, toast.ConfirmCountdownNow)
                    : null,
            };
            toast.CountdownChanged += () => { if (panel.IsVisible) { panel.Render(); PlacePanel(); } };
            toast.Clicked = () => { ShowPanel(); panel.Flyout.Open(FlyoutWindow.Page.Residues, null); };
            panel.Deactivated += (_, _) => DispatcherTimer.RunOnce(HideIfIdle, TimeSpan.FromMilliseconds(250));
            panel.Flyout.Deactivated += (_, _) => DispatcherTimer.RunOnce(HideIfIdle, TimeSpan.FromMilliseconds(250));
            w.AppearanceChanged += () =>
            {
                if (panel.IsVisible) PlacePanel();
                panel.Flyout.RefreshAppearance();
                RebuildMenu();
            };
            w.Changed += Notify;
            if (Environment.GetEnvironmentVariable("AGENTBAR_OPEN") is { Length: > 0 } spec)
            {
                void OpenOnce() { w.Changed -= OpenOnce; panel.Flyout.OpenFromSpec(spec); }
                w.Changed += OpenOnce;
            }
            w.Changed += UpdateTray;
            if (PlatformSettings is { } ps) ps.ColorValuesChanged += (_, _) => w.ApplyAppearance();

            tray = new TrayIcon { Icon = TrayImage(), ToolTipText = "AgentBar" };
            tray.Clicked += (_, _) => TogglePanel();
            RebuildMenu();
            tray.IsVisible = true;
            desktop.Exit += (_, _) => { w.Stop(); tray.Dispose(); };

            w.Start();
            // first run: show the panel once, so a desktop without a tray area still shows AgentBar
            ShowPanel();
        }

        base.OnFrameworkInitializationCompleted();
    }

    static WindowIcon? TrayImage()
    {
        try { return new WindowIcon(AssetLoader.Open(new Uri("avares://agentbar/Assets/AgentBar.ico"))); }
        catch (Exception) { return null; }
    }

    void RebuildMenu()
    {
        if (tray == null || watcher == null) return;
        var open = new NativeMenuItem(L.T("Paneli aç / gizle", "Show / hide panel"));
        open.Click += (_, _) => TogglePanel();
        var jump = new NativeMenuItem(L.T("Bekleyen ajana atla", "Jump to waiting agent"));
        jump.Click += (_, _) => JumpToAttention();
        var scan = new NativeMenuItem(L.T("Şimdi tara", "Scan now"));
        scan.Click += (_, _) => watcher.ScanNow();
        var quit = new NativeMenuItem(L.T("Çık", "Quit"));
        quit.Click += (_, _) => (ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
        tray.Menu = [open, jump, scan, new NativeMenuItemSeparator(), quit];
    }

    void JumpToAttention(AttentionItem? specific = null)
    {
        if (watcher == null || panel == null) return;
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
            TogglePanel();
            return;
        }

        if (target.Session.Processes.Count > 0 && Native.FocusLauncher(scan, target.Session.Processes[0].Id))
        {
            HidePanel();
            var title = target.Kind == AttentionKind.Waiting
                ? L.T("⏳ Öne getirildi", "⏳ Focused")
                : L.T("✓ Öne getirildi", "✓ Focused");
            var label = target.Session.Name + (target.Project is { } proj ? " · " + proj : "");
            toast.ShowInfo(title, label, TrayRect(), WorkArea());
        }
        else
        {
            ShowPanel();
            panel.Flyout.Open(FlyoutWindow.Page.Agent, target.Session.Agent);
        }
    }

    void UpdateTray()
    {
        if (tray == null || watcher?.Last is not { } scan) return;
        var agents = scan.Sessions.Where(s => s.Kind == AgentKind.Agent).ToList();
        var residues = watcher.Residues.Count(r => r.Score >= 40);
        tray.ToolTipText = (agents.Count > 0
            ? $"AgentBar · {agents.Count} {L.T("ajan", "agents")} · {L.Bytes(agents.Sum(s => s.PrivateBytes))}"
            : $"AgentBar · {L.T("Ajan yok", "No agents")}")
            + (residues > 0 ? L.T($" · {residues} kalıntı", $" · {residues} leftovers") : "");
    }

    /// Where the tray sits: the corner of the screen next to the bar that took space from the work area
    /// (macOS menu bar and GNOME top bar: top right; Windows and KDE taskbars: bottom right).
    Rect TrayRect()
    {
        var screen = panel!.Screens.Primary;
        if (screen == null) return new Rect(1180, 770, 100, 30);
        double s = screen.Scaling;
        var wa = new Rect(screen.WorkingArea.X / s, screen.WorkingArea.Y / s, screen.WorkingArea.Width / s, screen.WorkingArea.Height / s);
        var top = screen.WorkingArea.Y > screen.Bounds.Y || OperatingSystem.IsMacOS();
        return top ? new Rect(wa.Right - 140, wa.Top - 28, 120, 28) : new Rect(wa.Right - 140, wa.Bottom, 120, 28);
    }

    Rect WorkArea() => panel!.WorkAreaAt(TrayRect().Center);

    void PlacePanel()
    {
        if (panel == null) return;
        panel.Render();
        panel.Place(TrayRect(), WorkArea());
    }

    void ShowPanel()
    {
        if (panel == null || watcher == null || panel.IsVisible) return;
        watcher.Interval = TimeSpan.FromSeconds(2);   // PRD FR-R04: faster while someone is looking
        watcher.ScanNow();
        PlacePanel();
        panel.Show();
        panel.Activate();   // the user asked for it (tray click); a never-activated transparent window may not paint
    }

    void HidePanel()
    {
        if (panel == null || watcher == null) return;
        panel.Hide();
        watcher.Interval = TimeSpan.FromSeconds(5);
    }

    void TogglePanel()
    {
        if (panel?.IsVisible == true) HidePanel();
        else ShowPanel();
    }

    /// Clicking elsewhere closes the panel, as on Windows, unless a confirmation is waiting.
    void HideIfIdle()
    {
        if (panel == null || !panel.IsVisible || panel.IsActive || panel.Flyout.IsActive || panel.Flyout.Holding) return;
        HidePanel();
    }

    void Notify()
    {
        if (watcher?.Last is not { } scan || panel == null) return;
        var wa = WorkArea();
        if (watcher.Settings.AutoCloseIdle && !toast.IsCountdownActive)
        {
            var idle = autoIdle.SelectCandidates(scan, watcher.Settings, watcher.IdleFor, watcher.HookFor, watcher.GpuFor, DateTime.UtcNow);
            if (idle.Count > 0)
            {
                toast.OfferAutoClose(idle, watcher.Settings.AutoCloseCountdownSeconds, TrayRect(),
                    confirm: RunAutoClose,
                    cancel: items => autoIdle.Snooze(items.Select(i => i.Session.Key), DateTime.UtcNow),
                    workArea: wa);
                return;
            }
        }
        if (!watcher.Settings.Notifications || panel.IsVisible || toast.IsCountdownActive) return;
        var waiting = scan.Sessions.Where(s => watcher.HookFor(s)?.InputRequired == true)
            .Select(s => (s.Key + watcher.HookFor(s)!.AtUtc.Ticks, s.Name + (watcher.HookFor(s)!.Project is { } p ? " · " + p : ""))).ToList();
        if (!toast.OfferWaiting(waiting, TrayRect(), wa, onClick: () => JumpToAttention())) toast.Offer(watcher.Residues, TrayRect(), wa);
    }

    /// The same background run as the Windows strip: gentle close only, audited, results in the panel banner.
    void RunAutoClose(IReadOnlyList<AutoIdleCandidate> items)
    {
        if (watcher?.Last is not { } scan || items.Count == 0) return;
        var w = watcher;
        var list = items.ToList();
        var protectedSet = w.Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        autoIdle.Snooze(list.Select(i => i.Session.Key), DateTime.UtcNow);
        var label = list.Count == 1 ? list[0].Session.Name : L.T($"{list.Count} boşta oturum", $"{list.Count} idle sessions");
        w.Closer.StartBulk("auto:idle", label, list.Count, progress =>
        {
            int ok = 0, failed = 0, skipped = 0;
            var why = new List<string>();
            for (var i = 0; i < list.Count; i++)
            {
                var item = list[i];
                progress(i, item.Session.Name);
                var rootView = item.Session.Processes.FirstOrDefault(p => p.Pid == item.Session.RootPid) ?? item.Session.Processes.FirstOrDefault();
                var root = rootView != null ? scan.All.FirstOrDefault(p => p.Id == rootView.Id) : null;
                if (root == null) { skipped++; continue; }
                var plan = Actions.Plan(root, $"auto-idle: {item.Session.Name}", item.Session.Key, scan, DateTime.UtcNow, protectedSet);
                if (plan.Blocked != null) { skipped++; why.Add(plan.Blocked); continue; }
                var (res, _) = Actions.Execute(plan, force: false, w.ScanBlocking, userProtected: protectedSet);
                if (res is ActionResult.Success or ActionResult.Partial or ActionResult.AlreadyExited) ok++;
                else { failed++; why.Add(res.ToString()); }
                progress(i + 1, item.Session.Name);
            }
            return (ok, failed, skipped, why);
        }, closed =>
        {
            w.ScanNow();
            if (closed > 0)
                Dispatcher.UIThread.Post(() => toast.ShowInfo(
                    L.T($"{closed} boşta oturum kapatıldı", $"{closed} idle session(s) closed"),
                    string.Join(", ", list.Take(3).Select(i => i.Session.Name)), TrayRect(), WorkArea()));
        });
    }
}
