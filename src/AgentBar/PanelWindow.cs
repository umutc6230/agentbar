// limitbar-win eec98df src/LimitBar/PanelWindow.cs'ten uyarlandi (MIT, THIRD_PARTY_NOTICES.md)
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgentBar;

/// The card both windows share: rounded, shadowed, theme coloured, never activated.
public abstract class CardWindow : System.Windows.Window
{
    public const double Shadow = 14;
    protected readonly Border Card;
    readonly Border shadow;
    public double CardWidth { get; }

    protected CardWindow(double width, string title)
    {
        CardWidth = width;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = width + 2 * Shadow;
        Title = title;
        shadow = new Border
        {
            CornerRadius = new CornerRadius(12), Margin = new Thickness(Shadow), Background = Brushes.Black,
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Direction = 270, Opacity = 0.35 },
        };
        Card = new Border { CornerRadius = new CornerRadius(12), Margin = new Thickness(Shadow), BorderThickness = new Thickness(0.5) };
        var root = new Grid();
        root.Children.Add(shadow);
        root.Children.Add(Card);
        Content = root;
        SourceInitialized += (_, _) => Native.MakeToolWindow(this);
        PreviewKeyDown += (_, _) => byKeyboard = true;
        PreviewMouseDown += (_, _) => byKeyboard = false;
    }

    bool byKeyboard;

    /// False during a mouse press: replacing the card then would lose the click.
    protected static bool CanRefresh => Mouse.LeftButton != MouseButtonState.Pressed;

    protected void Paint(FrameworkElement body)
    {
        var place = byKeyboard ? FocusPlace() : null;
        Card.Background = Theme.PanelBackground;
        Card.BorderBrush = Theme.PanelBorder;
        shadow.Opacity = Theme.HighContrast ? 0 : Theme.Light ? 0.5 : 1;
        Card.Child = body;
        if (place is { } f)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Controls(Card, f.Name).ElementAtOrDefault(f.Index)?.Focus());
    }

    /// Keyboard users keep their place when the card is redrawn: the same control, found again by its name.
    (string Name, int Index)? FocusPlace()
    {
        if (Keyboard.FocusedElement is not Border b || !Card.IsAncestorOf(b)) return null;
        var name = System.Windows.Automation.AutomationProperties.GetName(b);
        return (name, Controls(Card, name).TakeWhile(x => x != b).Count());
    }

    static IEnumerable<Border> Controls(DependencyObject under, string name)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(under); i++)
        {
            var child = VisualTreeHelper.GetChild(under, i);
            if (child is Border { Focusable: true } b && System.Windows.Automation.AutomationProperties.GetName(b) == name) yield return b;
            foreach (var x in Controls(child, name)) yield return x;
        }
    }

    protected double MeasureHeight(double max)
    {
        Card.MaxHeight = max;
        var root = (FrameworkElement)Content;
        root.Measure(new Size(Width, double.PositiveInfinity));
        // Ceil + 1 DIP absorbs HiDPI window pixel rounding so fitting content never spawns a 1 px scroll bar.
        return Math.Min(max + 2 * Shadow, Math.Ceiling(root.DesiredSize.Height) + 1);
    }

    public static FrameworkElement Hairline() => new Rectangle { Height = 0.5, Fill = Theme.Fg(0.12) };

    public static TextBlock Caps(string text) => Theme.Text(text.ToUpper(L.Culture), 10, Theme.Secondary, FontWeights.SemiBold);

    public static Border Button(string title, Action action, Brush? fg = null, bool enabled = true)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(7, 3, 7, 3), Background = Brushes.Transparent,
            Child = Theme.Text(title, 12, fg ?? Theme.Primary, FontWeights.Medium), Opacity = enabled ? 1 : 0.45,
            Cursor = enabled ? Cursors.Hand : Cursors.Arrow, VerticalAlignment = VerticalAlignment.Center,
        };
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        b.MouseEnter += (_, _) => { if (enabled) b.Background = Theme.Fg(0.1); };
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        BindAction(b, action, enabled);
        return b;
    }

    internal static void BindAction(Border control, Action action, bool enabled = true)
    {
        control.Focusable = enabled;
        control.MouseLeftButtonUp += (_, e) =>
        {
            if (!enabled) return;
            e.Handled = true;
            if (Window.GetWindow(control) is { } window) Native.Activate(window);
            control.Focus();
            action();
        };
        control.KeyDown += (_, e) =>
        {
            if (!enabled || e.Key is not (Key.Enter or Key.Space)) return;
            e.Handled = true;
            if (!e.IsRepeat) action();
        };
        control.IsKeyboardFocusedChanged += (_, _) =>
            control.BorderBrush = control.IsKeyboardFocused ? Theme.Accent : Brushes.Transparent;
        control.BorderThickness = new Thickness(1);
        control.BorderBrush = Brushes.Transparent;
    }

    /// A small rounded label; colour carries the severity, the text says it too.
    public static Border Chip(string text, Severity sev)
    {
        var fg = sev switch { Severity.Danger => Theme.Hot, Severity.Warn => Theme.Warn, _ => Theme.Secondary };
        return new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, 3, 4, 0),
            BorderBrush = fg, BorderThickness = new Thickness(0.8), Child = Theme.Text(text, 10.5, fg),
        };
    }

    /// A clickable rounded chip (e.g. a local port that opens in the browser).
    public static Border LinkChip(string text, Severity sev, Action click, string? tooltip = null)
    {
        var fg = sev switch { Severity.Danger => Theme.Hot, Severity.Warn => Theme.Warn, _ => Theme.Accent };
        var b = new Border
        {
            CornerRadius = new CornerRadius(4), Padding = new Thickness(5, 1, 5, 1), Margin = new Thickness(0, 3, 4, 0),
            BorderBrush = fg, BorderThickness = new Thickness(0.8), Background = Brushes.Transparent,
            Cursor = Cursors.Hand, Child = Theme.Text(text, 10.5, fg),
        };
        if (tooltip != null) b.ToolTip = tooltip;
        b.MouseEnter += (_, _) => b.Background = Theme.Fg(0.08);
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        BindAction(b, click);
        return b;
    }

    /// A clickable full-width row with a hover tint and a chevron.
    public static Border Row(FrameworkElement content, Action click, bool chevron = true, Brush? restBg = null, Brush? borderBrush = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(content);
        if (chevron)
        {
            var c = Theme.Text("›", 15, Theme.Tertiary).With(t => { t.Margin = new Thickness(6, -2, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; });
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
            b.MouseEnter += (_, _) => b.BorderBrush = Theme.Fg(0.32);
            b.MouseLeave += (_, _) => b.BorderBrush = borderBrush ?? Brushes.Transparent;
        }
        else
        {
            b.MouseEnter += (_, _) => b.Background = Theme.Fg(0.07);
            b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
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
        }, Dispatcher);
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) tick.Start();
            else { tick.Stop(); Flyout.Close(force: true); }
        };
        void Refresh() { if (IsVisible && CanRefresh) { Render(); Relayout?.Invoke(); } }
        watcher.Changed += Refresh;
        watcher.SettingsChanged += Refresh;
        watcher.Closer.Changed += Refresh;
        Closed += (_, _) =>
        {
            watcher.Changed -= Refresh;
            watcher.SettingsChanged -= Refresh;
            watcher.Closer.Changed -= Refresh;
            Flyout.Close();
        };
    }

    /// Set by the strip: re-lay the panel after its height changed.
    public Action? Relayout { get; set; }

    /// Optional active auto-close countdown running in the background after its toast auto-hid.
    public Func<(int Count, int SecondsLeft, long ReclaimableBytes, string Summary, Action Cancel, Action ConfirmNow)?>? ActiveCountdown { get; set; }

    /// Called when the user clicks the quick-jump attention banner in the panel.
    public Action<AttentionItem>? JumpToSession { get; set; }

    public void Render()
    {
        var offset = bodyScroll?.VerticalOffset ?? 0;
        Paint(Body());
        bodyScroll?.ScrollToVerticalOffset(offset);
    }

    internal Rect CurrentWorkArea { get; private set; } = SystemParameters.WorkArea;

    /// <param name="aboveOrBelow">The opener is a part of the dock or the island: never beside it, whatever its shape.</param>
    public void Place(Rect anchor, Rect workArea, bool aboveOrBelow = false)
    {
        CurrentWorkArea = workArea;
        double h, x, y;
        if (aboveOrBelow || anchor.Width > anchor.Height)
        {
            var from = new DipRect(anchor.X, anchor.Y, anchor.Width, anchor.Height);
            var work = new DipRect(workArea.X, workArea.Y, workArea.Width, workArea.Height);
            h = MeasureHeight(Math.Max(120, Math.Min(workArea.Height - 16, EdgeLayout.CardRoom(from, work))));
            (x, y) = EdgeLayout.PlaceCard(from, work, CardWidth, h - 2 * Shadow);
        }
        else
        {
            h = MeasureHeight(workArea.Height - 16);
            x = anchor.Left < workArea.Left + workArea.Width / 2 ? anchor.Right + 5 : anchor.Left - 5 - CardWidth;
            y = Math.Max(workArea.Top + 8, Math.Min(anchor.Bottom - (h - 2 * Shadow), workArea.Bottom - (h - 2 * Shadow) - 8));
        }
        Left = x - Shadow;
        Top = Math.Max(workArea.Top, y - Shadow);
        Height = h;
        if (Flyout.IsVisible) Flyout.PlaceBeside();
    }

    FrameworkElement Body()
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
            col.Children.Add(Theme.Text(L.T("İlk tarama yapılıyor...", "Scanning..."), 12, Theme.Secondary).With(t => t.Margin = new Thickness(12, 8, 12, 8)));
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
            col.Children.Add(Theme.Text(L.T("Açık ajan yok.", "No agents running."), 12, Theme.Secondary).With(t => t.Margin = new Thickness(12, 2, 12, 6)));
        foreach (var g in agents.OrderByDescending(g => g.Sum(s => s.PrivateBytes)))
            col.Children.Add(AgentRow(g.Key, g.ToList(), scan.System.TotalPhysical));

        var idle = PanelRows.BulkIdle(scan, watcher.IdleFor, watcher.HookFor);
        if (agents.Count > 0)
        {
            // always here, so the one place to close idle sessions is easy to find; empty list explains why
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(Theme.Text(L.T($"Boştaki oturumlar ({idle.Count})", $"Idle sessions ({idle.Count})"), 12,
                idle.Count > 0 ? Theme.Hot : Theme.Secondary, FontWeights.SemiBold).With(t => t.VerticalAlignment = VerticalAlignment.Center));
            if (idle.Count > 0)
            {
                var gain = Theme.Text(L.T($"~{L.Bytes(PanelRows.ReclaimableBytes(idle))} kazanılır", $"~{L.Bytes(PanelRows.ReclaimableBytes(idle))} to free"), 11, Theme.Secondary)
                    .With(t => { t.Margin = new Thickness(6, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; });
                Grid.SetColumn(gain, 1);
                line.Children.Add(gain);
            }
            col.Children.Add(Row(line, () => Flyout.Open(FlyoutWindow.Page.Idle, null)).With(r => r.Margin = new Thickness(6, 2, 6, 0)));
        }
        if (watcher.WslAgents.Count > 0)
        {
            var line = Theme.Text("WSL  " + string.Join(", ", watcher.WslAgents.GroupBy(w => w.Name).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key)), 12, Theme.Primary)
                .With(t => { t.Margin = new Thickness(12, 3, 12, 3); t.ToolTip = string.Join("\n", watcher.WslAgents.Select(w => $"{w.Distro}: {w.Name} PID {w.Pid} {L.Bytes(w.RssBytes)}")); });
            col.Children.Add(line);
        }
        if (residues.Count > 0 || services.Count > 0 || scan.All.Count > 0) col.Children.Add(Hairline().With(h => h.Margin = new Thickness(0, 4, 0, 4)));
        if (residues.Count > 0)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal };
            line.Children.Add(Marks.Image("residue", "", 13, Theme.Warn).With(m => m.Margin = new Thickness(0, 0, 8, 0)));
            line.Children.Add(Theme.Text(L.T($"{residues.Count} kalıntı adayı", $"{residues.Count} leftover candidates"), 12.5, Theme.Warn, FontWeights.SemiBold));
            col.Children.Add(Row(line, () => Flyout.Open(FlyoutWindow.Page.Residues, null)));
        }
        if (services.Count > 0 || scan.Sessions.Any(s => s.Ports.Any(p => p.Proto == "tcp")))
        {
            var ports = scan.Sessions.SelectMany(s => s.Ports).Count(p => p.Proto == "tcp");
            var idleSvcCount = PanelRows.IdleServices(scan, watcher.IdleFor, watcher.GpuFor).Count;
            var line = new Grid();
            line.ColumnDefinitions.Add(new ColumnDefinition());
            line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            line.Children.Add(Theme.Text(L.T("Servisler ve portlar", "Services and ports"), 12.5, Theme.Primary, FontWeights.SemiBold)
                .With(t => t.VerticalAlignment = VerticalAlignment.Center));
            var parts = new List<string>();
            if (services.Count > 0) parts.Add(L.T($"{services.Count} servis", $"{services.Count} svc"));
            if (idleSvcCount > 0) parts.Add(L.T($"{idleSvcCount} boşta", $"{idleSvcCount} idle"));
            if (ports > 0) parts.Add(L.T($"{ports} port", $"{ports} ports"));
            var meta = Theme.Text(string.Join(" · ", parts), 11, idleSvcCount > 0 ? Theme.Warn : Theme.Secondary)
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
            line.Children.Add(Theme.Text(L.T("RAM yükleri", "Memory loads"), 12.5, Theme.Primary, FontWeights.SemiBold)
                .With(t => t.VerticalAlignment = VerticalAlignment.Center));
            var topName = topRam.Image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && topRam.Image.Length > 4
                ? topRam.Image[..^4] : topRam.Image;
            var meta = Theme.Text($"{topName} {L.Bytes(topRam.PrivateBytes)}", 11, topRam.ShareOfPhysical >= 0.15 ? Theme.Warn : Theme.Secondary)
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
        Theme.StyleScrolling(bodyScroll);
        frame.Children.Add(bodyScroll);
        return frame;
    }

    FrameworkElement? AttentionBanner()
    {
        var items = watcher.AttentionItems;
        if (items.Count == 0) return null;
        var first = items[0];
        var waiting = first.Kind == AttentionKind.Waiting;
        var tint = waiting ? Theme.Warn : Theme.Accent;
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 6, 5, 6), Margin = new Thickness(10, 6, 10, 2),
            Background = Theme.Tint(tint, 0.11),
            BorderBrush = Theme.Tint(tint, 0.45),
            BorderThickness = new Thickness(1),
        };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = (waiting ? L.T("⏳ Onay bekliyor", "⏳ Waiting") : L.T("✓ İşi bitti", "✓ Finished"))
            + " · " + first.Session.Name
            + (first.Project is { } proj ? $" ({proj})" : "");
        row.Children.Add(Theme.Text(label, 11.5, Theme.Primary, FontWeights.SemiBold)
            .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = label; }));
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
        }, tint).With(b => { b.Padding = new Thickness(6, 2, 6, 2); b.Margin = new Thickness(4, 0, 0, 0); b.ToolTip = L.T("Kısayol: Ctrl+Alt+A", "Shortcut: Ctrl+Alt+A"); });
        Grid.SetColumn(btn, 1);
        row.Children.Add(btn);
        box.Child = row;
        return box;
    }

    FrameworkElement? CountdownBanner()
    {
        if (ActiveCountdown?.Invoke() is not { } cd) return null;
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 6, 7, 5), Margin = new Thickness(10, 6, 10, 2),
            Background = Theme.Tint(Theme.Warn, 0.11),
            BorderBrush = Theme.Tint(Theme.Warn, 0.45),
            BorderThickness = new Thickness(1),
        };
        var sp = new StackPanel();
        var ramTip = PanelRows.ReclaimRamLabel(cd.ReclaimableBytes) + " · " + cd.Summary;
        sp.Children.Add(Theme.Text(
            L.T($"⏱ {cd.Count} boşta oturum · ~{L.Bytes(cd.ReclaimableBytes)} · {cd.SecondsLeft} sn",
                $"⏱ {cd.Count} idle session(s) · ~{L.Bytes(cd.ReclaimableBytes)} · {cd.SecondsLeft} s"),
            11.5, Theme.Warn, FontWeights.SemiBold).With(t => t.ToolTip = ramTip));
        var actions = new Grid { Margin = new Thickness(0, 2, -4, -1) };
        actions.ColumnDefinitions.Add(new ColumnDefinition());
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var summary = Theme.Text(cd.Summary, 10.5, Theme.Secondary)
            .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.Margin = new Thickness(0, 0, 4, 0); });
        actions.Children.Add(summary);
        var cancelBtn = Button(L.T("İptal", "Cancel"), cd.Cancel, Theme.Secondary);
        Grid.SetColumn(cancelBtn, 1);
        actions.Children.Add(cancelBtn);
        var nowBtn = Button(L.T("Şimdi kapat", "Close now"), cd.ConfirmNow, Theme.Warn);
        Grid.SetColumn(nowBtn, 2);
        actions.Children.Add(nowBtn);
        sp.Children.Add(actions);
        box.Child = sp;
        return box;
    }

    FrameworkElement? CloseStatusBanner(IReadOnlyList<CloseJob> jobs)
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
                Background = Theme.Tint(Theme.Accent, 0.11),
                BorderBrush = Theme.Tint(Theme.Accent, 0.42),
                BorderThickness = new Thickness(1),
            };
            var sp = new StackPanel();
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(Theme.Spinner(13, Theme.Accent).With(s => s.Margin = new Thickness(0, 0, 7, 0)));
            var label = Theme.Text(text, 11.5, Theme.Primary, FontWeights.Medium)
                .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = text; });
            Grid.SetColumn(label, 1);
            row.Children.Add(label);
            sp.Children.Add(row);
            sp.Children.Add(Theme.AnimatedProgressBar(fraction, 2.5, Theme.Accent).With(p => p.Margin = new Thickness(0, 6, 0, 0)));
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
                Background = Theme.Tint(Theme.Hot, 0.10),
                BorderBrush = Theme.Tint(Theme.Hot, 0.5),
                BorderThickness = new Thickness(1),
            };
            var sp = new StackPanel();
            sp.Children.Add(Theme.Text(L.T($"⚠ Nazik kapatma yetmedi · {job.Label}", $"⚠ Gentle close failed · {job.Label}"),
                11.5, Theme.Primary, FontWeights.SemiBold).With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = job.Label; }));
            var actions = new DockPanel { Margin = new Thickness(0, 3, -4, -1), LastChildFill = false };
            var sec = Math.Max(0, (int)(job.PendingForcePlan!.ExpiresUtc - DateTime.UtcNow).TotalSeconds);
            actions.Children.Add(Theme.Text(L.T($"{sec} sn", $"{sec} s"), 10.5, Theme.Tertiary).With(t => t.VerticalAlignment = VerticalAlignment.Center));
            var forceBtn = Button(L.T("Zorla kapat", "Force close"), () =>
            {
                var protect = watcher.Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase);
                watcher.Closer.ConfirmForce(
                    job.Id,
                    (p, f) => Actions.Execute(p, f, watcher.ScanBlocking, userProtected: protect),
                    onAfterExecute: watcher.ScanNow);
            }, Theme.Hot);
            DockPanel.SetDock(forceBtn, Dock.Right);
            actions.Children.Add(forceBtn);
            var dismissBtn = Button(L.T("Vazgeç", "Cancel"), () => watcher.Closer.Dismiss(job.Id), Theme.Secondary);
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
            var tint = ok ? Theme.Good : Theme.Warn;
            var firstLine = (done.Outcome ?? "").Split('\n')[0];
            var box = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 5, 5, 5),
                Background = Theme.Tint(tint, 0.10),
                BorderBrush = Theme.Tint(tint, 0.4),
                BorderThickness = new Thickness(1),
            };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Theme.Text(firstLine, 11.5, Theme.Primary, FontWeights.Medium)
                .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.Wrap; t.ToolTip = done.Outcome; }));
            var close = Button("✕", () => watcher.Closer.Dismiss(done.Id), Theme.Secondary)
                .With(b => { b.Padding = new Thickness(5, 1, 5, 1); b.Margin = new Thickness(4, 0, 0, 0); });
            Grid.SetColumn(close, 1);
            row.Children.Add(close);
            box.Child = row;
            host.Children.Add(box);
        }

        return host.Children.Count > 0 ? host : null;
    }

    FrameworkElement Header()
    {
        var g = new Grid { Margin = new Thickness(12, 8, 8, 7) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Marks.Image("agentbar", "AgentBar", 15, Theme.Primary).With(m => m.Margin = new Thickness(0, 0, 8, 0)));
        var title = Theme.Text("AgentBar", 13, Theme.Primary, FontWeights.SemiBold).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        Grid.SetColumn(title, 1);
        g.Children.Add(title);
        ageText = Theme.Text("", 11, watcher.Error != null ? Theme.Warn : Theme.Tertiary).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(6, 0, 4, 0); });
        if (watcher.Error is { } err) ageText.ToolTip = L.T("Son tarama başarısız: ", "Last scan failed: ") + err;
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
    FrameworkElement SystemBlock(ScanResult scan) => SystemBlock(scan, watcher.Awake, watcher.LoadedModels,
        () => Flyout.Open(FlyoutWindow.Page.Memory, null),
        () => Flyout.Open(FlyoutWindow.Page.Services, null));

    static FrameworkElement SystemBlock(ScanResult scan, bool awakeNow, IReadOnlyList<LocalModelInfo> models, Action? openMemory = null, Action? openServices = null)
    {
        var s = scan.System;
        var level = StripModel.From(scan, false).Level;
        var ramFill = level switch { MemoryLevel.Critical => Theme.Hot, MemoryLevel.Low => Theme.Warn, _ => Theme.Accent };
        var g = new Grid { Margin = new Thickness(12, 8, 12, 2) };
        for (var i = 0; i < 3; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
        void Cell(int col, string label, double? frac, Brush fill, string tip, Action? click = null)
        {
            var sp = new StackPanel
            {
                Margin = new Thickness(col == 0 ? 0 : 6, 0, col == 2 ? 0 : 6, 0),
                ToolTip = tip,
                Background = Brushes.Transparent,
                Cursor = click != null ? Cursors.Hand : Cursors.Arrow,
            };
            if (click != null) sp.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
            var top = new DockPanel();
            top.Children.Add(Theme.Text(label, 11, Theme.Secondary));
            var v = Theme.Text(frac is { } f ? $"%{Math.Round(f * 100):F0}" : "-", 11.5, Theme.Primary, FontWeights.SemiBold)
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
        Cell(1, "CPU", s.Cpu / 100, Theme.Accent, L.T("Tüm çekirdekler", "All cores"));
        Cell(2, "Commit", (double)s.CommitUsed / Math.Max(1, s.CommitLimit), Theme.Accent,
            $"{PanelRows.Gb(s.CommitUsed)} / {PanelRows.Gb(s.CommitLimit)}");

        var c = s.Capacity;
        var cap = c.Sessions is { } n ? L.T($"yeni oturum ~{n}", $"~{n} more sessions") : L.T("yeni oturum: veri az", "capacity: not enough data");
        if (awakeNow) cap += L.T(" · uyku engelli", " · staying awake");
        var summary = Theme.Text(L.T($"{PanelRows.Gb(s.AvailablePhysical)} boş · ajanlar {L.Bytes(s.AgentPrivateBytes)} · {cap}",
            $"{PanelRows.Gb(s.AvailablePhysical)} free · agents {L.Bytes(s.AgentPrivateBytes)} · {cap}"), 11, Theme.Tertiary)
            .With(t =>
            {
                t.Margin = new Thickness(12, 5, 12, 8);
                t.TextTrimming = TextTrimming.CharacterEllipsis;
                t.ToolTip = L.T($"Ajan belleği private bytes'tır (fiziksel RAM değil). Kapasite {c.Samples}/{Capacity.MinSamples} örnekle hesaplanır.",
                    $"Agent memory is private bytes (not physical RAM). Capacity needs {Capacity.MinSamples} samples, has {c.Samples}.");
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
            var modelLine = Theme.Text(text, 11, Theme.Accent)
                .With(t => { t.Margin = new Thickness(12, -3, 12, 7); t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = tip; t.Cursor = openServices != null ? Cursors.Hand : Cursors.Arrow; });
            if (openServices != null) modelLine.MouseLeftButtonUp += (_, e) => { e.Handled = true; openServices(); };
            sp.Children.Add(modelLine);
        }
        return sp;
    }

    FrameworkElement AgentRow(string agent, List<SessionView> sessions, long totalPhysical)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        var first = sessions[0];
        g.Children.Add(Marks.Image(agent, first.Name, 14, AgentColour(agent)).With(m => { m.Margin = new Thickness(0, 0, 8, 0); m.VerticalAlignment = VerticalAlignment.Center; }));
        var name = Theme.Text(first.Name, 12.5, Theme.Primary, FontWeights.SemiBold).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        if (sessions.Count > 1) name.Inlines.Add(new System.Windows.Documents.Run($"  ×{sessions.Count}") { Foreground = Theme.Secondary, FontWeight = FontWeights.Normal });
        var states = sessions.Select(s => PanelRows.State(s, watcher.IdleFor(s.Key), watcher.HookFor(s))).ToList();
        int working = states.Count(x => x == SessionState.Working), idleN = states.Count(x => x == SessionState.Idle);
        var waitingN = states.Count(x => x == SessionState.Waiting);
        var parts = new List<string>();
        if (waitingN > 0) parts.Add(L.T($"{waitingN} onay bekliyor", $"{waitingN} waiting"));
        if (working > 0) parts.Add(L.T($"{working} çalışıyor", $"{working} working"));
        if (idleN > 0) parts.Add(L.T($"{idleN} boşta", $"{idleN} idle"));
        if (parts.Count > 0)
            name.Inlines.Add(new System.Windows.Documents.Run("  " + string.Join(" · ", parts)) { Foreground = Theme.Tertiary, FontWeight = FontWeights.Normal, FontSize = 10.5 });
        var growing = sessions.Any(s => watcher.TrendFor(s.Key)?.Growing == true);
        var worst = sessions.SelectMany(s => PanelRows.Tags(s, watcher.IdleFor(s.Key), watcher.HookFor(s), watcher.SameProject(s), watcher.GpuFor(s), watcher.TrendFor(s.Key))).Select(t => t.Sev).DefaultIfEmpty(Severity.Info).Max();
        if (worst > Severity.Info)
            name.Inlines.Add(new System.Windows.Documents.Run("  ●") { Foreground = worst == Severity.Danger ? Theme.Hot : Theme.Warn, FontSize = 9 });
        Grid.SetColumn(name, 1);
        g.Children.Add(name);
        double? cpu = sessions.All(s => s.Cpu != null) ? sessions.Sum(s => s.Cpu!.Value) : null;
        var c = Theme.Text(PanelRows.Cpu(cpu), 11.5, Theme.Secondary).With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; });
        Grid.SetColumn(c, 2);
        g.Children.Add(c);
        var totalBytes = sessions.Sum(s => s.PrivateBytes);
        var r = Theme.Text((growing ? "↗" : "") + L.Bytes(totalBytes), 11.5, growing ? Theme.Warn : Theme.Primary).With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; });
        Grid.SetColumn(r, 3);
        g.Children.Add(r);
        if (watcher.Settings.PixelLoadGlow)
        {
            var load = LoadGlow.ForBytes(totalBytes, totalPhysical, cpu, growing, Theme.Light);
            return Row(g, () => Flyout.Open(FlyoutWindow.Page.Agent, agent), restBg: Theme.PixelRadialBackground(load), borderBrush: Theme.LoadBorder(load));
        }
        return Row(g, () => Flyout.Open(FlyoutWindow.Page.Agent, agent));
    }

    public static Brush AgentColour(string agent) => agent switch
    {
        "claude-code" => Theme.Claude,
        "gemini" => Theme.Accent,
        _ => Theme.Primary,
    };

    FrameworkElement Footer()
    {
        var g = new Grid { Margin = new Thickness(6, 4, 6, 2) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Button(L.T("Ayrıntılar", "Details"), () => Flyout.Open(FlyoutWindow.Page.Details, null)));
        var login = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        login.Children.Add(Theme.Text(L.T("Girişte başlat", "Launch at login"), 11.5, Theme.Secondary));
        login.Children.Add(Switch(Login.Enabled, on => { try { Login.Enabled = on; } catch (Exception) { } Render(); }));
        Grid.SetColumn(login, 1);
        g.Children.Add(login);
        var quit = Button(L.T("Çık", "Quit"), () => Application.Current.Shutdown());
        Grid.SetColumn(quit, 2);
        g.Children.Add(quit);
        return g;
    }

    public static FrameworkElement Switch(bool on, Action<bool> changed)
    {
        var knob = new Ellipse
        {
            Width = 11, Height = 11, Fill = Brushes.White, Margin = new Thickness(1),
            HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left,
        };
        var b = new Border
        {
            Width = 24, Height = 13, CornerRadius = new CornerRadius(6.5), Margin = new Thickness(6, 0, 0, 0),
            Background = on ? Theme.Accent : Theme.Fg(0.22), Child = knob, Cursor = Cursors.Hand,
        };
        BindAction(b, () => changed(!on));
        return b;
    }
}
