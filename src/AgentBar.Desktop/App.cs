using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace AgentBar.Desktop;

public sealed class App : Application
{
    PanelWindow? _panel;
    TrayIcon? _tray;
    DispatcherTimer? _timer;
    readonly CpuSampler _cpu = new();
    readonly ResidueTracker _residues = new();

    public override void Initialize()
    {
        Styles.Add(new FluentTheme());
        RequestedThemeVariant = ThemeVariant.Dark;
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            _panel = new PanelWindow(TriggerScan, ToggleLanguage);
            _tray = BuildTrayIcon(desktop);
            _tray.IsVisible = true;

            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            _timer.Tick += (_, _) => TriggerScan();
            _timer.Start();

            TriggerScan();
            _panel.Show();
        }

        base.OnFrameworkInitializationCompleted();
    }

    TrayIcon BuildTrayIcon(IClassicDesktopStyleApplicationLifetime desktop)
    {
        var openItem = new NativeMenuItem(L.T("Paneli aç / gizle", "Show / hide panel"));
        openItem.Click += (_, _) => TogglePanel();

        var scanItem = new NativeMenuItem(L.T("Şimdi tara", "Scan now"));
        scanItem.Click += (_, _) => TriggerScan();

        var langItem = new NativeMenuItem(L.T("Dil değiştir (TR/EN)", "Switch language (TR/EN)"));
        langItem.Click += (_, _) => ToggleLanguage();

        var quitItem = new NativeMenuItem(L.T("Çıkış", "Quit"));
        quitItem.Click += (_, _) =>
        {
            _timer?.Stop();
            _tray?.Dispose();
            desktop.Shutdown();
        };

        var menu = new NativeMenu();
        menu.Add(openItem);
        menu.Add(scanItem);
        menu.Add(langItem);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(quitItem);

        var tray = new TrayIcon
        {
            ToolTipText = $"AgentBar ({PlatformBackend.Current.Name})",
            Menu = menu,
        };
        tray.Clicked += (_, _) => TogglePanel();
        return tray;
    }

    void TogglePanel()
    {
        if (_panel == null) return;
        if (_panel.IsVisible)
        {
            _panel.Hide();
        }
        else
        {
            _panel.Show();
            _panel.Activate();
            TriggerScan();
        }
    }

    void ToggleLanguage()
    {
        var s = Settings.Load();
        var next = s.Language == "en" ? "tr" : "en";
        s = s with { Language = next };
        s.Save();
        L.Configure(next);
        TriggerScan();
    }

    void TriggerScan()
    {
        Task.Run(() =>
        {
            try
            {
                var settings = Settings.Load();
                var scan = Scanner.Run(settings.Signatures(), cpu: _cpu);
                var residues = _residues.Update(scan, DateTime.UtcNow, settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase));
                Dispatcher.UIThread.Post(() =>
                {
                    _panel?.Update(scan, residues, settings);
                    if (_tray != null)
                    {
                        var agentCount = scan.Sessions.Count(s => s.Kind == AgentKind.Agent);
                        var agentRam = scan.Sessions.Where(s => s.Kind == AgentKind.Agent).Sum(s => s.PrivateBytes);
                        _tray.ToolTipText = agentCount > 0
                            ? $"AgentBar · {agentCount} {L.T("ajan", "agents")} · {L.Bytes(agentRam)}"
                            : $"AgentBar · {L.T("Ajan yok", "No agents")}";
                    }
                });
            }
            catch
            {
                // Keep UI alive even if a transient scan error occurs.
            }
        });
    }
}
