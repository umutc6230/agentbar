// Avalonia port of src/AgentBar/PanelWindow.cs: keep both in step so every OS shows the same panel.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AgentBar.Desktop;

/// The card both windows share: rounded, shadowed, theme coloured, never activated.
public abstract class CardWindow : Window
{
    public const double Shadow = 14;
    protected readonly Border Card;
    public double CardWidth { get; }

    protected CardWindow(double width, string title)
    {
        CardWidth = width;
        SystemDecorations = SystemDecorations.None;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        CanResize = false;
        SizeToContent = SizeToContent.Manual;
        Width = width + 2 * Shadow;
        Title = title;
        // the same shadow as WPF's DropShadowEffect (blur 22, 4 px down, 35 %), drawn by the card itself
        Card = new Border { CornerRadius = new CornerRadius(12), Margin = new Thickness(Shadow), BorderThickness = new Thickness(0.5) };
        Content = new Grid { Children = { Card } };
        AddHandler(PointerPressedEvent, (_, _) => { pressed = true; byKeyboard = false; }, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => pressed = false, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(KeyDownEvent, (_, _) => byKeyboard = true, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) => pressed = false;
    }

    /// WPF-style placement in device-independent pixels; Avalonia positions windows in physical pixels.
    public double Left
    {
        get => Position.X / DesktopScaling;
        set => Position = new PixelPoint((int)Math.Round(value * DesktopScaling), Position.Y);
    }

    public double Top
    {
        get => Position.Y / DesktopScaling;
        set => Position = new PixelPoint(Position.X, (int)Math.Round(value * DesktopScaling));
    }

    /// The work area of the screen the point (in DIPs) is on, in DIPs.
    public Rect WorkAreaAt(Point p)
    {
        var screen = Screens.ScreenFromPoint(new PixelPoint((int)(p.X * DesktopScaling), (int)(p.Y * DesktopScaling))) ?? Screens.Primary;
        if (screen == null) return new Rect(0, 0, 1280, 800);
        var w = screen.WorkingArea;
        return new Rect(w.X / screen.Scaling, w.Y / screen.Scaling, w.Width / screen.Scaling, w.Height / screen.Scaling);
    }

    bool pressed, byKeyboard;

    /// False during a mouse press: replacing the card then would lose the click.
    protected bool CanRefresh => !pressed;

    protected void Paint(Control body)
    {
        var place = byKeyboard ? FocusPlace() : null;
        Card.Background = Look.PanelBackground;
        Card.BorderBrush = Look.PanelBorder;
        Card.BoxShadow = new BoxShadows(new BoxShadow { OffsetY = 4, Blur = 22, Color = Color.FromArgb((byte)(Look.Light ? 45 : 89), 0, 0, 0) });
        Card.Child = body;
        if (place is { } f)
            Dispatcher.UIThread.Post(() => Controls(f.Name).ElementAtOrDefault(f.Index)?.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
    }

    /// Keyboard users keep their place when the card is redrawn: the same control, found again by its name.
    (string? Name, int Index)? FocusPlace()
    {
        if (FocusManager?.GetFocusedElement() is not Border b || !Card.IsVisualAncestorOf(b)) return null;
        var name = Avalonia.Automation.AutomationProperties.GetName(b);
        return (name, Controls(name).TakeWhile(x => x != b).Count());
    }

    IEnumerable<Border> Controls(string? name) =>
        Card.GetVisualDescendants().OfType<Border>().Where(b => b.Focusable && Avalonia.Automation.AutomationProperties.GetName(b) == name);

    protected double MeasureHeight(double max)
    {
        Card.MaxHeight = max;
        var root = (Control)Content!;
        root.Measure(new Size(Width, double.PositiveInfinity));
        return Math.Min(max + 2 * Shadow, Math.Ceiling(root.DesiredSize.Height) + 1);
    }

    public static Control Hairline() => new Rectangle { Height = 0.5, Fill = Look.Fg(0.12) };

    public static TextBlock Caps(string text) => Look.Text(text.ToUpper(L.Culture), 10, Look.Secondary, FontWeights.SemiBold);

    public static Border Button(string title, Action action, IBrush? fg = null, bool enabled = true)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 3, 7, 3), Background = Brushes.Transparent,
            Child = Look.Text(title, 12, fg ?? Look.Primary, FontWeights.Medium), Opacity = enabled ? 1 : 0.45,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow, VerticalAlignment = VerticalAlignment.Center,
        };
        Avalonia.Automation.AutomationProperties.SetName(b, title);
        b.PointerEntered += (_, _) => { if (enabled) b.Background = Look.Fg(0.1); };
        b.PointerExited += (_, _) => b.Background = Brushes.Transparent;
        BindAction(b, action, enabled);
        return b;
    }

    internal static void BindAction(Border control, Action action, bool enabled = true)
    {
        control.Focusable = enabled;
        control.PointerReleased += (_, e) =>
        {
            if (!enabled) return;
            e.Handled = true;
            if ((TopLevel.GetTopLevel(control) as Window) is { } window) window.Activate();
            control.Focus();
            action();
        };
        control.KeyDown += (_, e) =>
        {
            if (!enabled || e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            action();
        };
        control.GotFocus += (_, e) => { if (e.NavigationMethod == NavigationMethod.Tab) control.BorderBrush = Look.Accent; };
        control.LostFocus += (_, _) => control.BorderBrush = Brushes.Transparent;
        control.BorderThickness = new Thickness(1);
        control.BorderBrush = Brushes.Transparent;
    }

    /// A small rounded label; colour carries the severity, the text says it too.
    public static Border Chip(string text, Severity sev)
    {
        var fg = sev switch { Severity.Danger => Look.Hot, Severity.Warn => Look.Warn, _ => Look.Secondary };
        return new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, 3, 4, 0),
            BorderBrush = fg, BorderThickness = new Thickness(0.8), Child = Look.Text(text, 10.5, fg),
        };
    }

    /// A clickable rounded chip (e.g. a local port that opens in the browser).
    public static Border LinkChip(string text, Severity sev, Action click, string? tooltip = null)
    {
        var fg = sev switch { Severity.Danger => Look.Hot, Severity.Warn => Look.Warn, _ => Look.Accent };
        var b = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, 3, 4, 0),
            BorderBrush = fg, BorderThickness = new Thickness(0.8), Background = Brushes.Transparent,
            Cursor = Cursors.Hand, Child = Look.Text(text, 10.5, fg),
        };
        if (tooltip != null) ToolTip.SetTip(b, tooltip);
        b.PointerEntered += (_, _) => b.Background = Look.Fg(0.08);
        b.PointerExited += (_, _) => b.Background = Brushes.Transparent;
        BindAction(b, click);
        return b;
    }

    /// A clickable full-width row with a hover tint and a chevron.
    public static Border Row(Control content, Action click, bool chevron = true, IBrush? restBg = null, IBrush? borderBrush = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(content);
        if (chevron)
        {
            var c = Look.Text("›", 15, Look.Tertiary).With(t => { t.Margin = new Thickness(6, -2, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; });
            Grid.SetColumn(c, 1);
            g.Children.Add(c);
        }
        var bg = restBg ?? Brushes.Transparent;
        var b = new Border
        {
            CornerRadius = new CornerRadius(borderBrush != null ? 7 : 6),
            Padding = new Thickness(borderBrush != null ? 7 : 6, borderBrush != null ? 5 : 4, borderBrush != null ? 7 : 6, borderBrush != null ? 5 : 4),
            Margin = new Thickness(6, borderBrush != null ? 2 : 0, 6, borderBrush != null ? 2 : 0),
            Background = bg,
            BorderBrush = borderBrush ?? Brushes.Transparent,
            BorderThickness = new Thickness(borderBrush != null ? 1 : 0),
            Cursor = Cursors.Hand, Child = g,
        };
        if (restBg != null)
        {
            b.PointerEntered += (_, _) => b.BorderBrush = Look.Fg(0.32);
            b.PointerExited += (_, _) => b.BorderBrush = borderBrush ?? Brushes.Transparent;
        }
        else
        {
            b.PointerEntered += (_, _) => b.Background = Look.Fg(0.07);
            b.PointerExited += (_, _) => b.Background = Brushes.Transparent;
        }
        BindAction(b, click);
        return b;
    }
}

/// The hover panel: compact rows (system, leftovers, one row per agent, services). Each row opens the side
/// flyout with the details, risk tags and the close action.
public sealed class PanelWindow : CardWindow
{
    readonly Watcher watcher;
    readonly DispatcherTimer tick;
    TextBlock? ageText;
    ScrollViewer? bodyScroll;
    public readonly FlyoutWindow Flyout;

    public PanelWindow(Watcher watcher) : base(288, "AgentBar panel")
    {
        this.watcher = watcher;
        Flyout = new FlyoutWindow(watcher, this);
        tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            RenderAge();
            watcher.Closer.PruneExpired(DateTime.UtcNow);
        });
        this.GetObservable(IsVisibleProperty).Subscribe(new Watch<bool>(visible =>
        {
            if (visible) tick.Start();
            else { tick.Stop(); Flyout.Close(force: true); }
        }));
        watcher.Changed += () => { if (IsVisible && CanRefresh) { Render(); Relayout?.Invoke(); } };
        watcher.SettingsChanged += () => { if (IsVisible) { Render(); Relayout?.Invoke(); } };
        watcher.Closer.Changed += () => { if (IsVisible) { Render(); Relayout?.Invoke(); } };
    }

    /// Set by the strip: re-lay the panel after its height changed.
    public Action? Relayout { get; set; }

    /// Optional active auto-close countdown running in the background after its toast auto-hid.
    public Func<(int Count, int SecondsLeft, long ReclaimableBytes, string Summary, Action Cancel, Action ConfirmNow)?>? ActiveCountdown { get; set; }

    /// Called when the user clicks the quick-jump attention banner in the panel.
    public Action<AttentionItem>? JumpToSession { get; set; }

    public void Render()
    {
        var offset = bodyScroll?.Offset.Y ?? 0;
        Paint(Body());
        bodyScroll?.ScrollToVerticalOffset(offset);
    }

    internal Rect CurrentWorkArea { get; private set; } = new(0, 0, 1280, 800);

    public void Place(Rect anchor, Rect workArea)
    {
        CurrentWorkArea = workArea;
        var h = MeasureHeight(workArea.Height - 16);
        double x, y;
        if (anchor.Width > anchor.Height)
        {
            x = Math.Min(Math.Max(anchor.Left + anchor.Width / 2 - CardWidth / 2, workArea.Left + 8), workArea.Right - CardWidth - 8);
            y = anchor.Top < workArea.Top + workArea.Height / 2 ? anchor.Bottom + 5 : anchor.Top - 5 - (h - 2 * Shadow);
        }
        else
        {
            x = anchor.Left < workArea.Left + workArea.Width / 2 ? anchor.Right + 5 : anchor.Left - 5 - CardWidth;
            y = Math.Max(workArea.Top + 8, Math.Min(anchor.Bottom - (h - 2 * Shadow), workArea.Bottom - (h - 2 * Shadow) - 8));
        }
        Left = x - Shadow;
        Top = Math.Max(workArea.Top, y - Shadow);
        Height = h;
        if (Flyout.IsVisible) Flyout.PlaceBeside();
    }

    Control Body()
    {
        var col = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        var header = new StackPanel();
        header.Children.Add(Header());
        header.Children.Add(Hairline());
        if (CloseStatusBanner(watcher.Closer.Snapshot()) is { } banner)
            header.Children.Add(banner);
        if (CountdownBanner() is { } cdBanner)
            header.Children.Add(cdBanner);
        if (AttentionBanner() is { } attBanner)
            header.Children.Add(attBanner);
        var scan = watcher.Last;
        if (scan == null)
        {
            col.Children.Add(Look.Text(L.T("İlk tarama yapılıyor...", "Scanning..."), 12, Look.Secondary).With(t => t.Margin = new Thickness(12, 8, 12, 8)));
            header.Children.Add(col);
            return header;
        }
        col.Children.Add(SystemBlock(scan));

        var residues = watcher.Residues.Where(r => r.Score >= 40).ToList();
        var agents = scan.Sessions.Where(s => s.Kind == AgentKind.Agent).GroupBy(s => s.Agent).ToList();
        var services = scan.Sessions.Where(s => s.Kind == AgentKind.Service).ToList();

        col.Children.Add(Hairline());
        col.Children.Add(Caps(L.T("Ajanlar", "Agents")).With(t => t.Margin = new Thickness(12, 7, 12, 2)));
        if (agents.Count == 0)
            col.Children.Add(Look.Text(L.T("Açık ajan yok.", "No agents running."), 12, Look.Secondary).With(t => t.Margin = new Thickness(12, 2, 12, 6)));
        foreach (var g in agents.OrderByDescending(g => g.Sum(s => s.PrivateBytes)))
            col.Children.Add(AgentRow(g.Key, g.ToList(), scan.System.TotalPhysical));

        var idle = PanelRows.BulkIdle(scan, watcher.IdleFor, watcher.HookFor);
        if (agents.Count > 0)
        {
            // always here, so the one place to close idle sessions is easy to find; empty list explains why
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(Look.Text(L.T($"Boştaki oturumlar ({idle.Count})", $"Idle sessions ({idle.Count})"), 12,
                idle.Count > 0 ? Look.Hot : Look.Secondary, FontWeights.SemiBold).With(t => t.VerticalAlignment = VerticalAlignment.Center));
            if (idle.Count > 0)
            {
                var gain = Look.Text(L.T($"~{L.Bytes(PanelRows.ReclaimableBytes(idle))} kazanılır", $"~{L.Bytes(PanelRows.ReclaimableBytes(idle))} to free"), 11, Look.Secondary)
                    .With(t => { t.Margin = new Thickness(6, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; });
                Grid.SetColumn(gain, 1);
                line.Children.Add(gain);
            }
            col.Children.Add(Row(line, () => Flyout.Open(FlyoutWindow.Page.Idle, null)).With(r => r.Margin = new Thickness(6, 2, 6, 0)));
        }
        if (watcher.WslAgents.Count > 0)
        {
            var line = Look.Text("WSL  " + string.Join(", ", watcher.WslAgents.GroupBy(w => w.Name).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)), 12, Look.Primary)
                .With(t => { t.Margin = new Thickness(12, 3, 12, 3); ToolTip.SetTip(t, string.Join("\n", watcher.WslAgents.Select(w => $"{w.Distro}: {w.Name} PID {w.Pid} {L.Bytes(w.RssBytes)}"))); });
            col.Children.Add(line);
        }
        if (residues.Count > 0 || services.Count > 0 || scan.All.Count > 0) col.Children.Add(Hairline().With(h => h.Margin = new Thickness(0, 4, 0, 4)));
        if (residues.Count > 0)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(Marks.Image("residue", "", 13, Look.Warn).With(m => m.Margin = new Thickness(0, 0, 8, 0)));
            line.Children.Add(Look.Text(L.T($"{residues.Count} kalıntı adayı", $"{residues.Count} leftover candidates"), 12.5, Look.Warn, FontWeights.SemiBold));
            col.Children.Add(Row(line, () => Flyout.Open(FlyoutWindow.Page.Residues, null)));
        }
        if (services.Count > 0 || scan.Sessions.Any(s => s.Ports.Any(p => p.Proto == "tcp")))
        {
            var ports = scan.Sessions.SelectMany(s => s.Ports).Count(p => p.Proto == "tcp");
            var idleSvcCount = PanelRows.IdleServices(scan, watcher.IdleFor, watcher.GpuFor).Count;
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(Look.Text(L.T("Servisler ve portlar", "Services and ports"), 12.5, Look.Primary, FontWeights.SemiBold)
                .With(t => t.VerticalAlignment = VerticalAlignment.Center));
            var parts = new List<string>();
            if (services.Count > 0) parts.Add(L.T($"{services.Count} servis", $"{services.Count} svc"));
            if (idleSvcCount > 0) parts.Add(L.T($"{idleSvcCount} boşta", $"{idleSvcCount} idle"));
            if (ports > 0) parts.Add(L.T($"{ports} port", $"{ports} ports"));
            var meta = Look.Text(string.Join(" · ", parts), 11, idleSvcCount > 0 ? Look.Warn : Look.Secondary)
                .With(t => { t.Margin = new Thickness(6, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; });
            Grid.SetColumn(meta, 1);
            line.Children.Add(meta);
            col.Children.Add(Row(line, () => Flyout.Open(FlyoutWindow.Page.Services, null)));
        }
        var topRam = PanelRows.MemoryHogs(scan, watcher.Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase), maxGroups: 1).FirstOrDefault();
        if (topRam != null)
        {
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(Look.Text(L.T("RAM yükleri", "Memory loads"), 12.5, Look.Primary, FontWeights.SemiBold)
                .With(t => t.VerticalAlignment = VerticalAlignment.Center));
            var topName = topRam.Image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && topRam.Image.Length > 4
                ? topRam.Image[..^4] : topRam.Image;
            var meta = Look.Text($"{topName} {L.Bytes(topRam.PrivateBytes)}", 11, topRam.ShareOfPhysical >= 0.15 ? Look.Warn : Look.Secondary)
                .With(t => { t.Margin = new Thickness(6, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.MaxWidth = 128; });
            Grid.SetColumn(meta, 1);
            line.Children.Add(meta);
            col.Children.Add(Row(line, () => Flyout.Open(FlyoutWindow.Page.Memory, null)));
        }
        col.Children.Add(Hairline().With(h => h.Margin = new Thickness(0, 4, 0, 0)));
        var frame = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        frame.Children.Add(header);
        var footer = Footer();
        DockPanel.SetDock(footer, Dock.Bottom);
        frame.Children.Add(footer);
        bodyScroll = new ScrollViewer
        {
            Content = col, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxHeight = Math.Max(60, CurrentWorkArea.Height - 100),
        };
        Look.StyleScrolling(bodyScroll);
        frame.Children.Add(bodyScroll);
        return frame;
    }

    Control? AttentionBanner()
    {
        var items = watcher.AttentionItems;
        if (items.Count == 0) return null;
        var first = items[0];
        var waiting = first.Kind == AttentionKind.Waiting;
        var tint = waiting ? Look.Warn : Look.Accent;
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 6, 5, 6), Margin = new Thickness(10, 6, 10, 2),
            Background = Look.Tint(tint, 0.11),
            BorderBrush = Look.Tint(tint, 0.45),
            BorderThickness = new Thickness(1),
        };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = (waiting ? L.T("⏳ Onay bekliyor", "⏳ Waiting") : L.T("✓ İşi bitti", "✓ Finished"))
            + " · " + first.Session.Name
            + (first.Project is { } proj ? $" ({proj})" : "");
        row.Children.Add(Look.Text(label, 11.5, Look.Primary, FontWeights.SemiBold)
            .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(t, label); }));
        var btnTitle = items.Count > 1
            ? L.T($"Sonraki ({items.Count})", $"Next ({items.Count})")
            : L.T("Öne getir", "Focus");
        var btn = Button(btnTitle, () =>
        {
            if (JumpToSession != null) JumpToSession(first);
            else if (watcher.Last is { } scan && first.Session.Processes.Count > 0)
            {
                watcher.Attention.MarkSeen(first);
                if (!Native.FocusLauncher(scan, first.Session.Processes[0].Id))
                    Flyout.Open(FlyoutWindow.Page.Agent, first.Session.Agent);
            }
        }, tint).With(b => { b.Padding = new Thickness(6, 2, 6, 2); b.Margin = new Thickness(4, 0, 0, 0); });
        Grid.SetColumn(btn, 1);
        row.Children.Add(btn);
        box.Child = row;
        return box;
    }

    Control? CountdownBanner()
    {
        if (ActiveCountdown?.Invoke() is not { } cd) return null;
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 6, 7, 5), Margin = new Thickness(10, 6, 10, 2),
            Background = Look.Tint(Look.Warn, 0.11),
            BorderBrush = Look.Tint(Look.Warn, 0.45),
            BorderThickness = new Thickness(1),
        };
        var sp = new StackPanel();
        var ramTip = PanelRows.ReclaimRamLabel(cd.ReclaimableBytes) + " · " + cd.Summary;
        sp.Children.Add(Look.Text(
            L.T($"⏱ {cd.Count} boşta oturum · ~{L.Bytes(cd.ReclaimableBytes)} · {cd.SecondsLeft} sn",
                $"⏱ {cd.Count} idle session(s) · ~{L.Bytes(cd.ReclaimableBytes)} · {cd.SecondsLeft} s"),
            11.5, Look.Warn, FontWeights.SemiBold).With(t => ToolTip.SetTip(t, ramTip)));
        var actions = new Grid { Margin = new Thickness(0, 2, -4, -1) };
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var summary = Look.Text(cd.Summary, 10.5, Look.Secondary)
            .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.Margin = new Thickness(0, 0, 4, 0); });
        actions.Children.Add(summary);
        var cancelBtn = Button(L.T("İptal", "Cancel"), cd.Cancel, Look.Secondary);
        Grid.SetColumn(cancelBtn, 1);
        actions.Children.Add(cancelBtn);
        var nowBtn = Button(L.T("Şimdi kapat", "Close now"), cd.ConfirmNow, Look.Warn);
        Grid.SetColumn(nowBtn, 2);
        actions.Children.Add(nowBtn);
        sp.Children.Add(actions);
        box.Child = sp;
        return box;
    }

    Control? CloseStatusBanner(IReadOnlyList<CloseJob> jobs)
    {
        if (jobs.Count == 0) return null;
        var host = new StackPanel { Margin = new Thickness(10, 6, 10, 2) };
        var running = jobs.Where(j => j.State == CloseJobState.Running).ToList();
        var needsForce = jobs.Where(j => j.State == CloseJobState.NeedsForce && j.PendingForcePlan is { } fp && !fp.Expired(DateTime.UtcNow)).ToList();

        if (running.Count > 0)
        {
            var primary = running[0];
            string text;
            double? fraction = null;
            if (running.Count > 1)
            {
                var cur = primary.CurrentItem ?? primary.Label;
                text = L.T($"Kapatılıyor ({running.Count} işlem) · {cur}", $"Closing ({running.Count} tasks) · {cur}");
            }
            else if (primary.IsBulk)
            {
                var cur = primary.CurrentItem ?? primary.Label;
                text = L.T($"Kapatılıyor ({primary.Completed}/{primary.Total}) · {cur}",
                    $"Closing ({primary.Completed}/{primary.Total}) · {cur}");
                if (primary.Completed > 0) fraction = (double)primary.Completed / primary.Total;
            }
            else
            {
                text = L.T($"Kapatılıyor · {primary.Label}", $"Closing · {primary.Label}");
            }

            var box = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 6, 9, 7),
                Background = Look.Tint(Look.Accent, 0.11),
                BorderBrush = Look.Tint(Look.Accent, 0.42),
                BorderThickness = new Thickness(1),
            };
            var sp = new StackPanel();
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(Look.Spinner(13, Look.Accent).With(s => s.Margin = new Thickness(0, 0, 7, 0)));
            var label = Look.Text(text, 11.5, Look.Primary, FontWeights.Medium)
                .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(t, text); });
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            sp.Children.Add(row);
            sp.Children.Add(Look.AnimatedProgressBar(fraction, 2.5, Look.Accent).With(p => p.Margin = new Thickness(0, 6, 0, 0)));
            box.Child = sp;
            host.Children.Add(box);
        }

        if (needsForce.Count > 0)
        {
            var job = needsForce[0];
            var box = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 6, 7, 5),
                Margin = new Thickness(0, running.Count > 0 ? 4 : 0, 0, 0),
                Background = Look.Tint(Look.Hot, 0.10),
                BorderBrush = Look.Tint(Look.Hot, 0.5),
                BorderThickness = new Thickness(1),
            };
            var sp = new StackPanel();
            sp.Children.Add(Look.Text(L.T($"⚠ Nazik kapatma yetmedi · {job.Label}", $"⚠ Gentle close failed · {job.Label}"),
                11.5, Look.Primary, FontWeights.SemiBold).With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(t, job.Label); }));
            var actions = new DockPanel { Margin = new Thickness(0, 3, -4, -1), LastChildFill = false };
            var sec = Math.Max(0, (int)(job.PendingForcePlan!.ExpiresUtc - DateTime.UtcNow).TotalSeconds);
            actions.Children.Add(Look.Text(L.T($"{sec} sn", $"{sec} s"), 10.5, Look.Tertiary).With(t => t.VerticalAlignment = VerticalAlignment.Center));
            var forceBtn = Button(L.T("Zorla kapat", "Force close"), () =>
            {
                var protect = watcher.Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase);
                watcher.Closer.ConfirmForce(
                    job.Id,
                    (p, f) => Actions.Execute(p, f, watcher.ScanBlocking, userProtected: protect),
                    onAfterExecute: watcher.ScanNow);
            }, Look.Hot);
            DockPanel.SetDock(forceBtn, Dock.Right);
            actions.Children.Add(forceBtn);
            var dismissBtn = Button(L.T("Vazgeç", "Cancel"), () => watcher.Closer.Dismiss(job.Id), Look.Secondary);
            DockPanel.SetDock(dismissBtn, Dock.Right);
            actions.Children.Add(dismissBtn);
            sp.Children.Add(actions);
            box.Child = sp;
            host.Children.Add(box);
        }

        if (running.Count == 0 && needsForce.Count == 0)
        {
            var done = jobs[0];
            var ok = done.State == CloseJobState.Done;
            var tint = ok ? Look.Good : Look.Warn;
            var firstLine = (done.Outcome ?? "").Split('\n')[0];
            var box = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 5, 5, 5),
                Background = Look.Tint(tint, 0.10),
                BorderBrush = Look.Tint(tint, 0.4),
                BorderThickness = new Thickness(1),
            };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Look.Text(firstLine, 11.5, Look.Primary, FontWeights.Medium)
                .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.Wrap; ToolTip.SetTip(t, done.Outcome); }));
            var close = Button("✕", () => watcher.Closer.Dismiss(done.Id), Look.Secondary)
                .With(b => { b.Padding = new Thickness(5, 1, 5, 1); b.Margin = new Thickness(4, 0, 0, 0); });
            Grid.SetColumn(close, 1);
            row.Children.Add(close);
            box.Child = row;
            host.Children.Add(box);
        }

        return host.Children.Count > 0 ? host : null;
    }

    Control Header()
    {
        var g = new Grid { Margin = new Thickness(12, 8, 8, 7) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Marks.Image("agentbar", "AgentBar", 15, Look.Primary).With(m => m.Margin = new Thickness(0, 0, 8, 0)));
        var title = Look.Text("AgentBar", 13, Look.Primary, FontWeights.SemiBold).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        Grid.SetColumn(title, 1);
        g.Children.Add(title);
        ageText = Look.Text("", 11, watcher.Error != null ? Look.Warn : Look.Tertiary).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(6, 0, 4, 0); });
        if (watcher.Error is { } err) ToolTip.SetTip(ageText, L.T("Son tarama başarısız: ", "Last scan failed: ") + err);
        Grid.SetColumn(ageText, 2);
        g.Children.Add(ageText);
        var scan = Button(L.T("Tara", "Scan"), watcher.ScanNow);
        Grid.SetColumn(scan, 3);
        g.Children.Add(scan);
        RenderAge();
        return g;
    }

    void RenderAge()
    {
        if (ageText == null) return;
        var age = watcher.LastOkUtc is { } t ? L.T($"{PanelRows.Age(DateTime.UtcNow - t)} önce", $"{PanelRows.Age(DateTime.UtcNow - t)} ago") : "";
        ageText.Text = watcher.Error != null ? "⚠ " + age : age;
    }

    /// RAM, CPU and commit side by side: label, value, a thin bar; one summary line below.
    Control SystemBlock(ScanResult scan) => SystemBlock(scan, watcher.Awake, watcher.LoadedModels,
        () => Flyout.Open(FlyoutWindow.Page.Memory, null),
        () => Flyout.Open(FlyoutWindow.Page.Services, null));

    static Control SystemBlock(ScanResult scan, bool awakeNow, IReadOnlyList<LocalModelInfo> models, Action? openMemory = null, Action? openServices = null)
    {
        var s = scan.System;
        var level = StripModel.From(scan, false).Level;
        var ramFill = level switch { MemoryLevel.Critical => Look.Hot, MemoryLevel.Low => Look.Warn, _ => Look.Accent };
        var g = new Grid { Margin = new Thickness(12, 8, 12, 2) };
        for (var i = 0; i < 3; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
        void Cell(int col, string label, double? frac, IBrush fill, string tip, Action? click = null)
        {
            var sp = new StackPanel
            {
                Margin = new Thickness(col == 0 ? 0 : 6, 0, col == 2 ? 0 : 6, 0),
                Background = Brushes.Transparent,
                Cursor = click != null ? Cursors.Hand : Cursors.Arrow,
            };
            ToolTip.SetTip(sp, tip);
            if (click != null) sp.PointerReleased += (_, e) => { e.Handled = true; click(); };
            var top = new DockPanel();
            top.Children.Add(Look.Text(label, 11, Look.Secondary));
            var v = Look.Text(frac is { } f ? $"%{Math.Round(f * 100):F0}" : "-", 11.5, Look.Primary, FontWeights.SemiBold)
                .With(t => t.HorizontalAlignment = HorizontalAlignment.Right);
            DockPanel.SetDock(v, Dock.Right);
            top.Children.Insert(0, v);
            sp.Children.Add(top);
            sp.Children.Add(new Track(frac ?? 0, 3, fill) { Margin = new Thickness(0, 3, 0, 0) });
            Grid.SetColumn(sp, col);
            g.Children.Add(sp);
        }
        Cell(0, "RAM", 1 - (double)s.AvailablePhysical / Math.Max(1, s.TotalPhysical), ramFill,
            L.T($"{PanelRows.Gb(s.AvailablePhysical)} boş / {PanelRows.Gb(s.TotalPhysical)} · RAM yüklerini görmek için tıkla",
                $"{PanelRows.Gb(s.AvailablePhysical)} free of {PanelRows.Gb(s.TotalPhysical)} · Click to view memory loads"), openMemory);
        Cell(1, "CPU", s.Cpu / 100, Look.Accent, L.T("Tüm çekirdekler", "All cores"));
        Cell(2, "Commit", (double)s.CommitUsed / Math.Max(1, s.CommitLimit), Look.Accent,
            $"{PanelRows.Gb(s.CommitUsed)} / {PanelRows.Gb(s.CommitLimit)}");

        var c = s.Capacity;
        var cap = c.Sessions is { } n ? L.T($"yeni oturum ~{n}", $"~{n} more sessions") : L.T("yeni oturum: veri az", "capacity: not enough data");
        if (awakeNow) cap += L.T(" · uyku engelli", " · staying awake");
        var summary = Look.Text(L.T($"{PanelRows.Gb(s.AvailablePhysical)} boş · ajanlar {L.Bytes(s.AgentPrivateBytes)} · {cap}",
            $"{PanelRows.Gb(s.AvailablePhysical)} free · agents {L.Bytes(s.AgentPrivateBytes)} · {cap}"), 11, Look.Tertiary)
            .With(t =>
            {
                t.Margin = new Thickness(12, 5, 12, 8);
                t.TextTrimming = TextTrimming.CharacterEllipsis;
                ToolTip.SetTip(t, L.T($"Ajan belleği private bytes'tır (fiziksel RAM değil). Kapasite {c.Samples}/{Capacity.MinSamples} örnekle hesaplanır.",
                    $"Agent memory is private bytes (not physical RAM). Capacity needs {Capacity.MinSamples} samples, has {c.Samples}."));
            });
        var sp = new StackPanel();
        sp.Children.Add(g);
        sp.Children.Add(summary);
        if (models.Count > 0)
        {
            var totalVram = models.Sum(m => m.VramBytes);
            var text = models.Count == 1
                ? $"🧠 {models[0].ServerName} · {models[0].Name}" + (models[0].VramBytes > 0 ? $" · VRAM {L.Bytes(models[0].VramBytes)}" : "")
                : L.T($"🧠 {models.Count} yerel model yüklü", $"🧠 {models.Count} local models loaded")
                    + (totalVram > 0 ? $" · VRAM {L.Bytes(totalVram)}" : "");
            var tip = string.Join("\n", models.Select(m => $"{m.ServerName}: {m.Name}" + (m.VramBytes > 0 ? $" (VRAM {L.Bytes(m.VramBytes)})" : "")));
            var modelLine = Look.Text(text, 11, Look.Accent)
                .With(t => { t.Margin = new Thickness(12, -3, 12, 7); t.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(t, tip); t.Cursor = openServices != null ? Cursors.Hand : Cursors.Arrow; });
            if (openServices != null) modelLine.PointerReleased += (_, e) => { e.Handled = true; openServices(); };
            sp.Children.Add(modelLine);
        }
        return sp;
    }

    Control AgentRow(string agent, List<SessionView> sessions, long totalPhysical)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        var first = sessions[0];
        g.Children.Add(Marks.Image(agent, first.Name, 14, AgentColour(agent)).With(m => { m.Margin = new Thickness(0, 0, 8, 0); m.VerticalAlignment = VerticalAlignment.Center; }));
        var name = Look.Text(first.Name, 12.5, Look.Primary, FontWeights.SemiBold).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        if (sessions.Count > 1) name.AddRun(new Run($"  ×{sessions.Count}") { Foreground = Look.Secondary, FontWeight = FontWeights.Normal });
        var states = sessions.Select(s => PanelRows.State(s, watcher.IdleFor(s.Key), watcher.HookFor(s))).ToList();
        int working = states.Count(x => x == SessionState.Working), idleN = states.Count(x => x == SessionState.Idle);
        var waitingN = states.Count(x => x == SessionState.Waiting);
        var parts = new List<string>();
        if (waitingN > 0) parts.Add(L.T($"{waitingN} onay bekliyor", $"{waitingN} waiting"));
        if (working > 0) parts.Add(L.T($"{working} çalışıyor", $"{working} working"));
        if (idleN > 0) parts.Add(L.T($"{idleN} boşta", $"{idleN} idle"));
        if (parts.Count > 0)
            name.AddRun(new Run("  " + string.Join(" · ", parts)) { Foreground = Look.Tertiary, FontWeight = FontWeights.Normal, FontSize = 10.5 });
        var growing = sessions.Any(s => watcher.TrendFor(s.Key)?.Growing == true);
        var worst = sessions.SelectMany(s => PanelRows.Tags(s, watcher.IdleFor(s.Key), watcher.HookFor(s), watcher.SameProject(s), watcher.GpuFor(s), watcher.TrendFor(s.Key))).Select(t => t.Sev).DefaultIfEmpty(Severity.Info).Max();
        if (worst > Severity.Info)
            name.AddRun(new Run("  ●") { Foreground = worst == Severity.Danger ? Look.Hot : Look.Warn, FontSize = 9 });
        Grid.SetColumn(name, 1);
        g.Children.Add(name);
        double? cpu = sessions.All(s => s.Cpu != null) ? sessions.Sum(s => s.Cpu!.Value) : null;
        var c = Look.Text(PanelRows.Cpu(cpu), 11.5, Look.Secondary).With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; });
        Grid.SetColumn(c, 2);
        g.Children.Add(c);
        var totalBytes = sessions.Sum(s => s.PrivateBytes);
        var r = Look.Text((growing ? "↗" : "") + L.Bytes(totalBytes), 11.5, growing ? Look.Warn : Look.Primary).With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; });
        Grid.SetColumn(r, 3);
        g.Children.Add(r);
        if (watcher.Settings.PixelLoadGlow)
        {
            var load = LoadGlow.ForBytes(totalBytes, totalPhysical, cpu, growing, Look.Light);
            return Row(g, () => Flyout.Open(FlyoutWindow.Page.Agent, agent), restBg: Look.PixelRadialBackground(load), borderBrush: Look.LoadBorder(load));
        }
        return Row(g, () => Flyout.Open(FlyoutWindow.Page.Agent, agent));
    }

    public static IBrush AgentColour(string agent) => agent switch
    {
        "claude-code" => Look.Claude,
        "gemini" => Look.Accent,
        _ => Look.Primary,
    };

    Control Footer()
    {
        var g = new Grid { Margin = new Thickness(6, 4, 6, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Button(L.T("Ayrıntılar", "Details"), () => Flyout.Open(FlyoutWindow.Page.Details, null)));
        var login = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        login.Children.Add(Look.Text(L.T("Girişte başlat", "Launch at login"), 11.5, Look.Secondary));
        login.Children.Add(Switch(Login.Enabled, on => { try { Login.Enabled = on; } catch (Exception) { } Render(); }));
        Grid.SetColumn(login, 1);
        g.Children.Add(login);
        var quit = Button(L.T("Çık", "Quit"), () => (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown());
        Grid.SetColumn(quit, 2);
        g.Children.Add(quit);
        return g;
    }

    public static Control Switch(bool on, Action<bool> changed)
    {
        var knob = new Ellipse
        {
            Width = 11, Height = 11, Fill = Brushes.White, Margin = new Thickness(1),
            HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        var b = new Border
        {
            Width = 24, Height = 13, CornerRadius = new CornerRadius(6.5), Margin = new Thickness(6, 0, 0, 0),
            Background = on ? Look.Accent : Look.Fg(0.22), Child = knob, Cursor = Cursors.Hand,
        };
        BindAction(b, () => changed(!on));
        return b;
    }
}
