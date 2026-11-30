// limitbar-win eec98df src/LimitBar/PanelWindow.cs'ten uyarlandi (MIT, THIRD_PARTY_NOTICES.md)
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace AgentBar;

/// The hover panel: a 328 pt card with the system, agent sessions (click one for its process tree), services
/// and their ports. Never activated, so it never steals focus from the app you are in.
public sealed partial class PanelWindow : System.Windows.Window
{
    public const double CardWidth = 328;
    public const double Shadow = 14;
    const int MaxTreeRows = 8;

    readonly Watcher watcher;
    readonly Border card;
    readonly Border shadow;
    readonly DispatcherTimer tick;
    readonly HashSet<string> expanded = [];

    public PanelWindow(Watcher watcher)
    {
        this.watcher = watcher;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        ResizeMode = ResizeMode.NoResize;
        Width = CardWidth + 2 * Shadow;
        Title = "AgentBar panel";
        shadow = new Border
        {
            CornerRadius = new CornerRadius(16), Margin = new Thickness(Shadow), Background = Brushes.Black,
            Effect = new DropShadowEffect { BlurRadius = 22, ShadowDepth = 4, Direction = 270, Opacity = 0.35 },
        };
        card = new Border
        {
            CornerRadius = new CornerRadius(16), Margin = new Thickness(Shadow), BorderThickness = new Thickness(0.5),
        };
        var root = new Grid();
        root.Children.Add(shadow);
        root.Children.Add(card);
        Content = root;
        SourceInitialized += (_, _) => Native.MakeToolWindow(this);
        // the "2 s ago" text stays current while open
        tick = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => RenderAge(), Dispatcher);
        IsVisibleChanged += (_, _) => { if (IsVisible) tick.Start(); else tick.Stop(); };
        watcher.Changed += () => { if (IsVisible) Render(); };
    }

    /// Set by the strip: re-lay the panel after its height changed.
    public Action? Relayout { get; set; }

    TextBlock? ageText;

    public void Render()
    {
        card.Background = Theme.PanelBackground;
        card.BorderBrush = Theme.PanelBorder;
        shadow.Opacity = Theme.Light ? 0.5 : 1;
        card.Child = Body();
    }

    FrameworkElement Body()
    {
        var col = new StackPanel();
        col.Children.Add(Header());
        var scan = watcher.Last;
        if (scan == null)
        {
            col.Children.Add(Hairline());
            col.Children.Add(Note(L.T("İlk tarama yapılıyor...", "Scanning...")));
        }
        else
        {
            col.Children.Add(Hairline());
            col.Children.Add(SystemSection(scan));
            var agents = scan.Sessions.Where(s => s.Kind == AgentKind.Agent).ToList();
            var services = scan.Sessions.Where(s => s.Kind == AgentKind.Service).ToList();
            col.Children.Add(Hairline());
            col.Children.Add(agents.Count == 0
                ? Note(L.T("Açık ajan yok.", "No agents running."))
                : SessionsSection(agents));
            if (ExtraSections(scan) is { } extra)
                foreach (var e in extra) { col.Children.Add(Hairline()); col.Children.Add(e); }
            if (services.Count > 0)
            {
                col.Children.Add(Hairline());
                col.Children.Add(ServicesSection(services));
            }
            var ports = scan.Sessions.SelectMany(s => s.Ports.Select(p => (Session: s, Port: p)))
                .Where(x => x.Port.Proto == "tcp").OrderBy(x => x.Port.Port).ToList();
            if (ports.Count > 0)
            {
                col.Children.Add(Hairline());
                col.Children.Add(PortsSection(ports));
            }
        }
        col.Children.Add(Hairline());
        col.Children.Add(Footer());
        return col;
    }

    /// Lays the card out above (or below, for a top taskbar) `anchor`, in device-independent units.
    public void Place(Rect anchor, Rect workArea)
    {
        var root = (FrameworkElement)Content;
        var maxCard = workArea.Height - 16;
        card.MaxHeight = maxCard;
        shadow.MaxHeight = maxCard;
        root.Measure(new Size(Width, double.PositiveInfinity));
        var h = root.DesiredSize.Height;
        double x, y;
        if (anchor.Width > anchor.Height)
        {
            // horizontal taskbar: centred under / over the strip
            x = Math.Min(Math.Max(anchor.Left + anchor.Width / 2 - CardWidth / 2, workArea.Left + 8), workArea.Right - CardWidth - 8);
            y = anchor.Top < workArea.Top + workArea.Height / 2 ? anchor.Bottom + 5 : anchor.Top - 5 - (h - 2 * Shadow);
        }
        else
        {
            // vertical taskbar: beside the strip, bottom-aligned with it, kept on screen
            x = anchor.Left < workArea.Left + workArea.Width / 2 ? anchor.Right + 5 : anchor.Left - 5 - CardWidth;
            y = Math.Max(workArea.Top + 8, Math.Min(anchor.Bottom - (h - 2 * Shadow), workArea.Bottom - (h - 2 * Shadow) - 8));
        }
        Left = x - Shadow;
        Top = Math.Max(workArea.Top, y - Shadow);
        Height = h;
    }

    static FrameworkElement Hairline() => new Rectangle { Height = 0.5, Fill = Theme.Fg(0.12) };

    static FrameworkElement Note(string text, Brush? fg = null) =>
        Theme.Text(text, 12, fg ?? Theme.Secondary).With(t => { t.Margin = new Thickness(12, 9, 12, 10); t.TextWrapping = TextWrapping.Wrap; });

    static TextBlock Caps(string text) => Theme.Text(text.ToUpper(L.Culture), 10, Theme.Secondary, FontWeights.SemiBold);

    // MARK: header

    FrameworkElement Header()
    {
        var g = new Grid { Margin = new Thickness(12, 9, 8, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Marks.Image("agentbar", "AgentBar", 16, Theme.Primary).With(m => m.Margin = new Thickness(0, 0, 8, 0)));
        var title = Theme.Text("AgentBar", 13, Theme.Primary, FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(title, 1);
        g.Children.Add(title);
        ageText = Theme.Text("", 11, Theme.Tertiary);
        ageText.VerticalAlignment = VerticalAlignment.Center;
        ageText.Margin = new Thickness(8, 0, 6, 0);
        Grid.SetColumn(ageText, 2);
        g.Children.Add(ageText);
        var scan = FooterButton(L.T("Tara", "Scan"), true, watcher.ScanNow);
        Grid.SetColumn(scan, 3);
        g.Children.Add(scan);
        RenderAge();

        if (watcher.Error is not { } err) return g;
        var sp = new StackPanel();
        sp.Children.Add(g);
        sp.Children.Add(Theme.Text(L.T("Son tarama başarısız: ", "Last scan failed: ") + err, 11, Theme.Warn)
            .With(t => { t.Margin = new Thickness(12, 0, 12, 8); t.TextWrapping = TextWrapping.Wrap; }));
        return sp;
    }

    void RenderAge()
    {
        if (ageText == null) return;
        ageText.Text = watcher.LastOkUtc is { } t
            ? L.T($"{PanelRows.Age(DateTime.UtcNow - t)} önce", $"{PanelRows.Age(DateTime.UtcNow - t)} ago")
            : "";
    }

    // MARK: system

    static FrameworkElement SystemSection(ScanResult scan)
    {
        var s = scan.System;
        var sp = new StackPanel { Margin = new Thickness(12, 8, 12, 9) };
        var model = StripModel.From(scan, false);
        var ramFill = model.Level switch { MemoryLevel.Critical => Theme.Hot, MemoryLevel.Low => Theme.Warn, _ => Theme.Accent };
        var usedRam = s.TotalPhysical - s.AvailablePhysical;
        sp.Children.Add(Meter("RAM", L.T($"{PanelRows.Gb(s.AvailablePhysical)} boş / {PanelRows.Gb(s.TotalPhysical)}",
            $"{PanelRows.Gb(s.AvailablePhysical)} free of {PanelRows.Gb(s.TotalPhysical)}"),
            (double)usedRam / Math.Max(1, s.TotalPhysical), ramFill));
        sp.Children.Add(Meter("CPU", L.T("tüm çekirdekler", "all cores"), (s.Cpu ?? 0) / 100, Theme.Accent, s.Cpu == null)
            .With(m => m.Margin = new Thickness(0, 6, 0, 0)));
        sp.Children.Add(Meter("Commit", $"{PanelRows.Gb(s.CommitUsed)} / {PanelRows.Gb(s.CommitLimit)}",
            (double)s.CommitUsed / Math.Max(1, s.CommitLimit), Theme.Accent).With(m => m.Margin = new Thickness(0, 6, 0, 0)));

        var agentsLine = L.T($"Ajanlar {L.Bytes(s.AgentPrivateBytes)}", $"Agents {L.Bytes(s.AgentPrivateBytes)}")
            + (s.ServicePrivateBytes > 0 ? L.T($" · servisler {L.Bytes(s.ServicePrivateBytes)}", $" · services {L.Bytes(s.ServicePrivateBytes)}") : "");
        sp.Children.Add(Theme.Text(agentsLine, 11, Theme.Secondary).With(t =>
        {
            t.Margin = new Thickness(0, 8, 0, 0);
            t.ToolTip = L.T("Private bytes: işlemin kendine ayırdığı bellek. Fiziksel RAM değildir; paylaşılan sayfalar sayılmaz.",
                "Private bytes: memory committed by the process. Not physical RAM; shared pages are not counted.");
        }));
        var c = s.Capacity;
        var capacity = c.Sessions is { } n
            ? L.T($"Yeni oturum: ~{n} ({c.Samples} örnek{(c.Limit == "commit" ? ", commit sınırı" : "")})",
                $"New sessions: ~{n} ({c.Samples} samples{(c.Limit == "commit" ? ", commit bound" : "")})")
            : L.T($"Yeni oturum: tahmin için yeterli veri yok ({c.Samples}/{Capacity.MinSamples} örnek)",
                $"New sessions: not enough data yet ({c.Samples}/{Capacity.MinSamples} samples)");
        sp.Children.Add(Theme.Text(capacity, 11, Theme.Secondary).With(t => t.Margin = new Thickness(0, 2, 0, 0)));
        return sp;
    }

    static FrameworkElement Meter(string label, string detail, double fraction, Brush fill, bool unknown = false)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(118) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(Theme.Text(label, 12, Theme.Primary, FontWeights.SemiBold));
        left.Children.Add(Theme.Text(detail, 11, Theme.Tertiary).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
        g.Children.Add(left);
        if (!unknown)
        {
            var track = new Track(fraction, 5, fill) { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(track, 1);
            g.Children.Add(track);
        }
        var pct = Theme.Text(unknown ? "-" : $"%{Math.Round(fraction * 100):F0}", 13, Theme.Primary, FontWeights.Medium);
        pct.HorizontalAlignment = HorizontalAlignment.Right;
        pct.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(pct, 2);
        g.Children.Add(pct);
        return g;
    }

    // MARK: sessions

    FrameworkElement SessionsSection(IReadOnlyList<SessionView> sessions)
    {
        var sp = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
        sp.Children.Add(ColumnsHeader(L.T($"Oturumlar ({sessions.Count})", $"Sessions ({sessions.Count})")));
        var list = new StackPanel();
        foreach (var s in sessions) list.Children.Add(SessionRow(s));
        // many sessions scroll inside the card instead of pushing the panel off screen
        sp.Children.Add(new ScrollViewer
        {
            Content = list, MaxHeight = Math.Max(180, SystemParameters.WorkArea.Height * 0.4),
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false,   // wheel scrolls; a bar would cover the RAM column
        });
        return sp;
    }

    static FrameworkElement ColumnsHeader(string title)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        g.Children.Add(Caps(title));
        var cpu = Caps("CPU").With(t => t.HorizontalAlignment = HorizontalAlignment.Right);
        Grid.SetColumn(cpu, 1);
        g.Children.Add(cpu);
        var ram = Caps("RAM").With(t => t.HorizontalAlignment = HorizontalAlignment.Right);
        Grid.SetColumn(ram, 2);
        g.Children.Add(ram);
        return g;
    }

    FrameworkElement SessionRow(SessionView s)
    {
        var open = expanded.Contains(s.Key);
        var sp = new StackPanel();
        var row = new Border { CornerRadius = new CornerRadius(6), Padding = new Thickness(4, 4, 4, 4), Margin = new Thickness(-4, 0, -4, 0), Cursor = Cursors.Hand, Background = Brushes.Transparent };
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        g.Children.Add(new Border
        {
            Width = 18, Margin = new Thickness(0, 1, 8, 0), VerticalAlignment = VerticalAlignment.Top,
            Child = Marks.Image(s.Agent, s.Name, 15, AgentColour(s.Agent)),
        });
        var titles = new StackPanel();
        titles.Children.Add(Theme.Text($"{(open ? "▾" : "▸")} {s.Name}", 12.5, Theme.Primary, FontWeights.SemiBold));
        var where = s.Path is { } p ? System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(p) ?? "") : "";
        var sub = L.T($"PID {s.RootPid} · {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} · {s.Processes.Count} süreç",
            $"PID {s.RootPid} · {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} · {s.Processes.Count} processes")
            + (s.ImageOnly ? L.T(" · zayıf kanıt", " · weak evidence") : "");
        titles.Children.Add(Theme.Text(sub, 11, Theme.Secondary).With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = s.Path; }));
        Grid.SetColumn(titles, 1);
        g.Children.Add(titles);
        var cpu = Theme.Text(PanelRows.Cpu(s.Cpu), 12, Theme.Primary).With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Top; });
        Grid.SetColumn(cpu, 2);
        g.Children.Add(cpu);
        var ram = Theme.Text(L.Bytes(s.PrivateBytes), 12, Theme.Primary).With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Top; });
        Grid.SetColumn(ram, 3);
        g.Children.Add(ram);
        row.Child = g;
        row.MouseEnter += (_, _) => row.Background = Theme.Fg(0.07);
        row.MouseLeave += (_, _) => row.Background = Brushes.Transparent;
        row.MouseLeftButtonUp += (_, _) =>
        {
            if (!expanded.Remove(s.Key)) expanded.Add(s.Key);
            Render();
            Relayout?.Invoke();
        };
        System.Windows.Automation.AutomationProperties.SetName(row, $"{s.Name}, PID {s.RootPid}, {L.Bytes(s.PrivateBytes)}");
        sp.Children.Add(row);
        if (open) sp.Children.Add(TreeBlock(s));
        return sp;
    }

    static FrameworkElement TreeBlock(SessionView s)
    {
        var sp = new StackPanel { Margin = new Thickness(26, 0, 0, 6) };
        var rows = PanelRows.Tree(s.Processes);
        foreach (var (p, depth) in rows.Take(MaxTreeRows))
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            var prefix = depth == 0 ? "" : new string(' ', (depth - 1) * 3) + "└ ";
            var name = Theme.Text($"{prefix}{p.Image}", 11, Theme.Secondary)
                .With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = $"PID {p.Pid}"; });
            if (p.Shared) name.Inlines.Add(new System.Windows.Documents.Run(L.T("  paylaşılan", "  shared")) { Foreground = Theme.Warn });
            g.Children.Add(name);
            var cpu = Theme.Text(PanelRows.Cpu(p.Cpu), 11, Theme.Tertiary).With(t => t.HorizontalAlignment = HorizontalAlignment.Right);
            Grid.SetColumn(cpu, 1);
            g.Children.Add(cpu);
            var ram = Theme.Text(L.Bytes(p.PrivateBytes), 11, Theme.Tertiary).With(t => t.HorizontalAlignment = HorizontalAlignment.Right);
            Grid.SetColumn(ram, 2);
            g.Children.Add(ram);
            sp.Children.Add(g);
        }
        if (rows.Count > MaxTreeRows)
            sp.Children.Add(Theme.Text(L.T($"+{rows.Count - MaxTreeRows} süreç daha (Ayrıntılar)", $"+{rows.Count - MaxTreeRows} more (Details)"), 11, Theme.Tertiary));
        foreach (var port in s.Ports.Where(p => p.Proto == "tcp"))
            sp.Children.Add(Theme.Text($":{port.Port} {ClassText(port.Class)}", 11, port.Class == AddressClass.Loopback ? Theme.Tertiary : Theme.Warn));
        return sp;
    }

    static Brush AgentColour(string agent) => agent switch
    {
        "claude-code" => Theme.Claude,
        "gemini" => Theme.Accent,
        _ => Theme.Primary,
    };

    // MARK: services and ports

    static FrameworkElement ServicesSection(IReadOnlyList<SessionView> services)
    {
        var sp = new StackPanel { Margin = new Thickness(12, 8, 12, 9) };
        sp.Children.Add(Caps(L.T("Paylaşılan servisler", "Shared services")).With(t => t.Margin = new Thickness(0, 0, 0, 4)));
        foreach (var s in services)
        {
            var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            g.Children.Add(Marks.Image(s.Agent, s.Name, 13, Theme.Secondary).With(m => m.Margin = new Thickness(2, 0, 9, 0)));
            var ports = string.Join(" ", s.Ports.Where(p => p.Proto == "tcp").Select(p => $":{p.Port}"));
            var t = Theme.Text(s.Name + (ports.Length > 0 ? "  " + ports : ""), 12, Theme.Primary)
                .With(x => { x.TextTrimming = TextTrimming.CharacterEllipsis; x.VerticalAlignment = VerticalAlignment.Center; });
            t.ToolTip = L.T("Paylaşılan servis: bir ajan kapandı diye kalıntı sayılmaz.", "Shared service: never treated as a leftover.");
            Grid.SetColumn(t, 1);
            g.Children.Add(t);
            var ram = Theme.Text(L.Bytes(s.PrivateBytes), 12, Theme.Primary).With(x => x.HorizontalAlignment = HorizontalAlignment.Right);
            Grid.SetColumn(ram, 2);
            g.Children.Add(ram);
            sp.Children.Add(g);
        }
        return sp;
    }

    static string ClassText(AddressClass c) => c switch
    {
        AddressClass.Loopback => L.T("yalnız bu makine", "this machine only"),
        AddressClass.Any => L.T("tüm arayüzler", "all interfaces"),
        _ => L.T("yerel ağ adresi", "network address"),
    };

    static FrameworkElement PortsSection(IReadOnlyList<(SessionView Session, PortView Port)> ports)
    {
        var sp = new StackPanel { Margin = new Thickness(12, 8, 12, 9) };
        sp.Children.Add(Caps(L.T("Dinleyen portlar", "Listening ports")).With(t => t.Margin = new Thickness(0, 0, 0, 4)));
        foreach (var (s, p) in ports.Take(8))
        {
            var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Theme.Text($":{p.Port}", 12, Theme.Primary, FontWeights.Medium));
            var owner = Theme.Text($"{s.Name} · PID {p.Pid}", 11, Theme.Secondary).With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; });
            Grid.SetColumn(owner, 1);
            g.Children.Add(owner);
            var cls = Theme.Text((p.Class == AddressClass.Loopback ? "" : "⚠ ") + ClassText(p.Class), 11,
                p.Class == AddressClass.Loopback ? Theme.Tertiary : Theme.Warn).With(t => t.VerticalAlignment = VerticalAlignment.Center);
            if (p.Class != AddressClass.Loopback)
                cls.ToolTip = L.T("Tüm arayüzlerde dinliyor. Firewall durumu bilinmiyor; internete açık olduğu anlamına gelmez.",
                    "Listening on all interfaces. Firewall state unknown; this does not mean it is reachable from the internet.");
            Grid.SetColumn(cls, 2);
            g.Children.Add(cls);
            sp.Children.Add(g);
        }
        if (ports.Count > 8) sp.Children.Add(Theme.Text($"+{ports.Count - 8}", 11, Theme.Tertiary));
        return sp;
    }

    // MARK: footer

    FrameworkElement Footer()
    {
        var g = new Grid { Margin = new Thickness(8, 6, 8, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        g.Children.Add(FooterButton(L.T("Ayrıntılar", "Details"), true, () => OpenDetails?.Invoke()));

        var login = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        login.Children.Add(Theme.Text(L.T("Girişte başlat", "Launch at login"), 12, Theme.Primary));
        login.Children.Add(Switch(Login.Enabled, on =>
        {
            try { Login.Enabled = on; } catch (Exception) { }
            Render();
        }));
        Grid.SetColumn(login, 1);
        g.Children.Add(login);

        var quit = FooterButton(L.T("Çık", "Quit"), true, () => Application.Current.Shutdown());
        Grid.SetColumn(quit, 2);
        g.Children.Add(quit);
        return g;
    }

    /// Set by the app: opens the details window.
    public Action? OpenDetails { get; set; }

    static FrameworkElement FooterButton(string title, bool enabled, Action action)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(6), Padding = new Thickness(6, 4, 6, 4), Background = Brushes.Transparent,
            Child = Theme.Text(title, 12, Theme.Primary), Opacity = enabled ? 1 : 0.5, Cursor = Cursors.Hand,
        };
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        b.MouseEnter += (_, _) => b.Background = Theme.Fg(0.1);
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, _) => { if (enabled) action(); };
        return b;
    }

    /// The mini switch.
    static FrameworkElement Switch(bool on, Action<bool> changed)
    {
        var knob = new Ellipse
        {
            Width = 13, Height = 13, Fill = Brushes.White, Margin = new Thickness(1),
            HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Effect = new DropShadowEffect { BlurRadius = 2, ShadowDepth = 0.5, Opacity = 0.3 },
        };
        var b = new Border
        {
            Width = 26, Height = 15, CornerRadius = new CornerRadius(7.5), Margin = new Thickness(6, 0, 0, 0),
            Background = on ? Theme.Accent : Theme.Fg(0.22), Child = knob, Cursor = Cursors.Hand,
        };
        System.Windows.Automation.AutomationProperties.SetName(b, L.T("Girişte başlat", "Launch at login"));
        b.MouseLeftButtonUp += (_, _) => changed(!on);
        return b;
    }

    /// Residues and the confirmation view hook in here (AB-011+).
    partial void Extra(ScanResult scan, List<FrameworkElement> into);

    List<FrameworkElement>? ExtraSections(ScanResult scan)
    {
        var list = new List<FrameworkElement>();
        Extra(scan, list);
        return list.Count > 0 ? list : null;
    }
}
