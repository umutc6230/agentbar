using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace AgentBar.Desktop;

public sealed class PanelWindow : Window
{
    readonly Action _onRefresh;
    readonly Action _onToggleLanguage;

    readonly TextBlock _titleText;
    readonly TextBlock _sysSummary;
    readonly ProgressBar _ramBar;
    readonly StackPanel _listHost;
    readonly Border _confirmBanner;
    readonly TextBlock _confirmText;
    readonly Button _confirmGentleBtn;
    readonly Button _confirmForceBtn;
    readonly Button _confirmCancelBtn;
    readonly TextBlock _statusText;

    string _activeTab = "sessions";
    ScanResult? _lastScan;
    IReadOnlyList<ResidueCandidate> _lastResidues = [];
    Settings _lastSettings = Settings.Default;
    ProcInfo? _pendingClose;

    static readonly IBrush BgDark = new SolidColorBrush(Color.Parse("#111318"));
    static readonly IBrush CardDark = new SolidColorBrush(Color.Parse("#191C24"));
    static readonly IBrush BorderDark = new SolidColorBrush(Color.Parse("#272B36"));
    static readonly IBrush AccentTeal = new SolidColorBrush(Color.Parse("#14B8A6"));
    static readonly IBrush AccentOrange = new SolidColorBrush(Color.Parse("#F59E0B"));
    static readonly IBrush TextMuted = new SolidColorBrush(Color.Parse("#94A3B8"));

    public PanelWindow(Action onRefresh, Action onToggleLanguage)
    {
        _onRefresh = onRefresh;
        _onToggleLanguage = onToggleLanguage;

        Title = $"AgentBar · {PlatformBackend.Current.Name}";
        Width = 380;
        Height = 560;
        MinWidth = 340;
        MinHeight = 420;
        Background = BgDark;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        Closing += (_, e) =>
        {
            e.Cancel = true;
            Hide();
        };

        // Header
        _titleText = new TextBlock
        {
            Text = $"AgentBar · {PlatformBackend.Current.Name}",
            FontSize = 15,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var refreshBtn = SmallButton(L.T("Tara", "Scan"), () => _onRefresh());
        var langBtn = SmallButton("TR/EN", () => _onToggleLanguage());

        var header = new DockPanel { Margin = new Thickness(14, 12, 14, 8) };
        DockPanel.SetDock(langBtn, Dock.Right);
        DockPanel.SetDock(refreshBtn, Dock.Right);
        header.Children.Add(langBtn);
        header.Children.Add(refreshBtn);
        header.Children.Add(_titleText);

        // System summary card
        _sysSummary = new TextBlock
        {
            Text = L.T("Taranıyor...", "Scanning..."),
            FontSize = 12,
            Foreground = TextMuted,
        };
        _ramBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Height = 6,
            Foreground = AccentTeal,
            Margin = new Thickness(0, 6, 0, 0),
        };
        var sysCard = new Border
        {
            Background = CardDark,
            BorderBrush = BorderDark,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12, 8),
            Margin = new Thickness(14, 0, 14, 8),
            Child = new StackPanel { Children = { _sysSummary, _ramBar } },
        };

        // Tabs
        var tabs = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            Margin = new Thickness(14, 0, 14, 8),
            Children =
            {
                TabButton("sessions", L.T("Oturumlar", "Sessions")),
                TabButton("services", L.T("Servisler", "Services")),
                TabButton("residues", L.T("Kalıntılar", "Residues")),
                TabButton("memory", "RAM"),
                TabButton("about", L.T("Hakkında", "About")),
            }
        };

        // In-app confirmation banner (no native dialogs)
        _confirmText = new TextBlock
        {
            FontSize = 12,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.Wrap,
        };
        _confirmGentleBtn = SmallButton("SIGTERM", () => ExecutePendingClose(force: false));
        _confirmForceBtn = SmallButton("SIGKILL", () => ExecutePendingClose(force: true));
        _confirmCancelBtn = SmallButton(L.T("İptal", "Cancel"), () =>
        {
            _pendingClose = null;
            if (_confirmBanner != null) _confirmBanner.IsVisible = false;
        });

        _confirmBanner = new Border
        {
            IsVisible = false,
            Background = new SolidColorBrush(Color.Parse("#2B1F16")),
            BorderBrush = AccentOrange,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            Margin = new Thickness(14, 0, 14, 8),
            Child = new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    _confirmText,
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 6,
                        Children = { _confirmGentleBtn, _confirmForceBtn, _confirmCancelBtn }
                    }
                }
            }
        };

        // Main list
        _listHost = new StackPanel { Spacing = 6, Margin = new Thickness(14, 0, 14, 12) };
        var scroller = new ScrollViewer { Content = _listHost };

        // Status footer
        _statusText = new TextBlock
        {
            FontSize = 11,
            Foreground = TextMuted,
            Margin = new Thickness(14, 6, 14, 10),
        };

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(sysCard, Dock.Top);
        DockPanel.SetDock(tabs, Dock.Top);
        DockPanel.SetDock(_confirmBanner, Dock.Top);
        DockPanel.SetDock(_statusText, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(sysCard);
        root.Children.Add(tabs);
        root.Children.Add(_confirmBanner);
        root.Children.Add(_statusText);
        root.Children.Add(scroller);

        Content = root;
    }

    public void Update(ScanResult scan, IReadOnlyList<ResidueCandidate> residues, Settings settings)
    {
        _lastScan = scan;
        _lastResidues = residues;
        _lastSettings = settings;

        var usedRam = Math.Max(0, scan.System.TotalPhysical - scan.System.AvailablePhysical);
        var ramPct = scan.System.TotalPhysical > 0 ? usedRam * 100.0 / scan.System.TotalPhysical : 0;
        var cpuStr = scan.System.Cpu.HasValue ? $"{scan.System.Cpu.Value:F0}%" : "-";
        _sysSummary.Text = $"RAM {L.Bytes(usedRam)} / {L.Bytes(scan.System.TotalPhysical)} ({ramPct:F0}%)  ·  CPU {cpuStr}";
        _ramBar.Value = Math.Clamp(ramPct, 0, 100);
        _statusText.Text = $"{L.T("Son tarama", "Last scan")}: {scan.AtUtc.ToLocalTime():HH:mm:ss}  ·  {scan.All.Count} {L.T("süreç", "processes")}";

        RenderList();
    }

    void RenderList()
    {
        _listHost.Children.Clear();

        if (_activeTab == "about")
        {
            RenderAbout();
            return;
        }

        if (_lastScan == null)
        {
            _listHost.Children.Add(MutedNote(L.T("Henüz tarama yapılmadı.", "No scan yet.")));
            return;
        }

        switch (_activeTab)
        {
            case "sessions":
                RenderSessions(_lastScan.Sessions.Where(s => s.Kind == AgentKind.Agent).ToList());
                break;
            case "services":
                RenderSessions(_lastScan.Sessions.Where(s => s.Kind == AgentKind.Service).ToList());
                break;
            case "residues":
                RenderResidues();
                break;
            case "memory":
                RenderMemoryHogs();
                break;
        }
    }

    void RenderSessions(List<SessionView> items)
    {
        if (items.Count == 0)
        {
            _listHost.Children.Add(MutedNote(L.T("Aktif kayıt bulunamadı.", "No active items found.")));
            return;
        }

        foreach (var s in items)
        {
            var ports = s.Ports.Count > 0 ? $" · :{string.Join(", :", s.Ports.Select(p => p.Port).Distinct().Take(4))}" : "";
            var launcher = string.IsNullOrWhiteSpace(s.Launcher) ? "" : $" · {s.Launcher}";
            var sub = $"PID {s.RootPid} · {s.Processes.Count} proc · {L.Bytes(s.PrivateBytes)}{ports}{launcher}";
            var rootProc = _lastScan?.All.FirstOrDefault(p => p.Pid == s.RootPid)
                ?? new ProcInfo(s.RootPid, 0, s.StartedUtc.ToFileTimeUtc(), s.Name, 0, 1, 0, s.WorkingSet, s.PrivateBytes);
            _listHost.Children.Add(ItemCard(s.Name, sub, rootProc));
        }
    }

    void RenderResidues()
    {
        if (_lastResidues.Count == 0)
        {
            _listHost.Children.Add(MutedNote(L.T("Kalıntı adayı yok.", "No residue candidates.")));
            return;
        }

        foreach (var r in _lastResidues)
        {
            var reason = string.Join(", ", r.Reasons);
            var sub = $"PID {r.Proc.Pid} · {L.Bytes(r.Proc.PrivateBytes)} · {reason}";
            _listHost.Children.Add(ItemCard(r.Proc.Image, sub, r.Proc, AccentOrange));
        }
    }

    void RenderMemoryHogs()
    {
        if (_lastScan == null) return;
        var groups = _lastScan.All
            .Where(p => p.PrivateBytes > 0)
            .GroupBy(p => p.Image, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Image: g.Key, Total: g.Sum(x => x.PrivateBytes), Count: g.Count(), Top: g.OrderByDescending(x => x.PrivateBytes).First()))
            .OrderByDescending(x => x.Total)
            .Take(20);

        foreach (var g in groups)
        {
            var sub = $"{g.Count} proc · {L.Bytes(g.Total)} · PID {g.Top.Pid}";
            _listHost.Children.Add(ItemCard(g.Image, sub, g.Top));
        }
    }

    void RenderAbout()
    {
        var card = new Border
        {
            Background = CardDark,
            BorderBrush = BorderDark,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(12),
            Child = new StackPanel
            {
                Spacing = 8,
                Children =
                {
                    new TextBlock { Text = $"AgentBar v{Program.Version} ({PlatformBackend.Current.Name})", FontWeight = FontWeight.SemiBold, Foreground = Brushes.White },
                    new TextBlock { Text = L.T("AI coding agent süreç, port, RAM ve kalıntı denetleyicisi.", "AI coding agent process, port, RAM and residue monitor."), FontSize = 12, Foreground = TextMuted, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = L.T("Ürün sahibi: Umut Çelik", "Product Owner: Umut Çelik"), FontSize = 12, FontWeight = FontWeight.SemiBold, Foreground = AccentTeal },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        Spacing = 8,
                        Children =
                        {
                            SmallButton("X @umutc6230", () => OpenUrl("https://x.com/umutc6230")),
                            SmallButton("GitHub umutc6230", () => OpenUrl("https://github.com/umutc6230")),
                        }
                    }
                }
            }
        };
        _listHost.Children.Add(card);
    }

    Border ItemCard(string title, string subtitle, ProcInfo target, IBrush? titleBrush = null)
    {
        var protectedProc = Guard.AlwaysProtected(target, _lastSettings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase));
        var closeBtn = SmallButton(
            protectedProc ? L.T("Korumalı", "Protected") : L.T("Kapat", "Close"),
            () => RequestClose(target));
        closeBtn.IsEnabled = !protectedProc;

        var dock = new DockPanel();
        DockPanel.SetDock(closeBtn, Dock.Right);
        dock.Children.Add(closeBtn);
        dock.Children.Add(new StackPanel
        {
            Spacing = 2,
            Children =
            {
                new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = titleBrush ?? Brushes.White },
                new TextBlock { Text = subtitle, FontSize = 11, Foreground = TextMuted, TextWrapping = TextWrapping.Wrap },
            }
        });

        return new Border
        {
            Background = CardDark,
            BorderBrush = BorderDark,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 8),
            Child = dock,
        };
    }

    void RequestClose(ProcInfo target)
    {
        _pendingClose = target;
        _confirmText.Text = L.T(
            $"{target.Image} (PID {target.Pid}) kapatılsın mı? Önce nazik SIGTERM gönderilir.",
            $"Close {target.Image} (PID {target.Pid})? Gentle SIGTERM is recommended first.");
        _confirmBanner.IsVisible = true;
    }

    void ExecutePendingClose(bool force)
    {
        if (_pendingClose == null) return;
        var target = _pendingClose;
        _pendingClose = null;
        _confirmBanner.IsVisible = false;

        var ok = force
            ? PlatformBackend.Current.ForceTerminate(target.Id)
            : PlatformBackend.Current.RequestGentleClose(target.Id);

        _statusText.Text = ok
            ? L.T($"Sinyal gönderildi: {target.Image} (PID {target.Pid})", $"Signal sent: {target.Image} (PID {target.Pid})")
            : L.T($"Kapatılamadı: {target.Image} (PID {target.Pid})", $"Could not close: {target.Image} (PID {target.Pid})");
        _onRefresh();
    }

    Button TabButton(string id, string label)
    {
        var btn = SmallButton(label, () =>
        {
            _activeTab = id;
            RenderList();
        });
        return btn;
    }

    static Button SmallButton(string label, Action onClick)
    {
        var b = new Button
        {
            Content = label,
            FontSize = 11,
            Padding = new Thickness(8, 4),
            Margin = new Thickness(4, 0, 0, 0),
        };
        b.Click += (_, _) => onClick();
        return b;
    }

    static TextBlock MutedNote(string text) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = TextMuted,
        Margin = new Thickness(4, 12, 4, 4),
    };

    static void OpenUrl(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch { }
    }
}
