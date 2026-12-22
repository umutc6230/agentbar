// Avalonia port of src/AgentBar/FlyoutWindow.Services.cs: keep both in step so every OS shows the same panel.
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

namespace AgentBar.Desktop;

public sealed partial class FlyoutWindow
{
    const string SvcBulkKey = "bulk:services";

    enum ServiceTab { Services, Ports }

    ServiceTab serviceTab;
    Bulk svcBulk;
    List<SessionView> svcBulkTargets = [];

    void ServiceTabs(ScanResult? scan, StackPanel into)
    {
        var svcCount = scan?.Sessions.Count(s => s.Kind == AgentKind.Service) ?? 0;
        var tcpPorts = scan?.Sessions.SelectMany(s => s.Ports).Where(p => p.Proto == "tcp").ToList() ?? [];
        var hasNetworkPort = tcpPorts.Any(p => p.Class != AddressClass.Loopback);
        var bar = new WrapPanel { Margin = new Thickness(10, 4, 10, 6) };
        foreach (var (tab, title) in new[]
                 {
                     (ServiceTab.Services, L.T($"Servisler ({svcCount})", $"Services ({svcCount})")),
                     (ServiceTab.Ports, L.T($"Portlar ({tcpPorts.Count})", $"Ports ({tcpPorts.Count})") + (hasNetworkPort ? " ⚠" : "")),
                 })
        {
            var selected = tab == serviceTab;
            var b = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 0, 6, 0), Cursor = Cursors.Hand,
                Background = selected ? Look.Accent : Look.Fg(0.07),
                Child = Look.Text(title, 11.5, selected ? Brushes.White : Look.Primary, selected ? FontWeights.SemiBold : FontWeights.Normal),
            };
            Avalonia.Automation.AutomationProperties.SetName(b, title);
            BindAction(b, () =>
            {
                if (Holding) return;
                serviceTab = tab;
                pageScroll = null;
                Render();
            });
            bar.Children.Add(b);
        }
        into.Children.Add(bar);
    }

    void ServicePage(ScanResult scan, StackPanel into)
    {
        if (serviceTab == ServiceTab.Ports) PortsTab(scan, into);
        else ServicesTab(scan, into);
    }

    void ServicesTab(ScanResult scan, StackPanel into)
    {
        var services = scan.Sessions.Where(s => s.Kind == AgentKind.Service).ToList();
        if (services.Count == 0)
        {
            into.Children.Add(Note(L.T("Çalışan arka plan servisi yok.", "No background services are running.")));
            return;
        }

        var idleServices = PanelRows.IdleServices(scan, watcher.IdleFor, watcher.GpuFor);
        var idleKeys = idleServices.Select(s => s.Key).ToHashSet();
        var activeServices = services.Where(s => !idleKeys.Contains(s.Key)).OrderByDescending(s => s.PrivateBytes).ToList();
        var closableIdle = idleServices.Where(s => !AutoIdleTracker.IsExempt(s, watcher.Settings)).ToList();

        into.Children.Add(ServiceSummaryCard(services, idleServices, activeServices, closableIdle, scan.System.TotalPhysical));

        if (idleServices.Count > 0)
        {
            var idleRam = L.Bytes(PanelRows.ReclaimableBytes(idleServices));
            into.Children.Add(Caps(L.T($"Boşta ({idleServices.Count} · {idleRam})", $"Idle ({idleServices.Count} · {idleRam})")).With(t => t.Margin = new Thickness(12, 6, 12, 2)));
            foreach (var s in idleServices) into.Children.Add(ServiceCard(scan, s, SessionState.Idle));
        }

        if (activeServices.Count > 0)
        {
            into.Children.Add(Caps(L.T($"Aktif ve izleniyor ({activeServices.Count})", $"Active & watching ({activeServices.Count})"))
                .With(t => t.Margin = new Thickness(12, idleServices.Count > 0 ? 8 : 6, 12, 2)));
            foreach (var s in activeServices)
                into.Children.Add(ServiceCard(scan, s, PanelRows.ServiceState(s, scan, watcher.IdleFor(s.Key), watcher.GpuFor(s))));
        }
    }

    Control ServiceSummaryCard(List<SessionView> all, List<SessionView> idle, List<SessionView> active, List<SessionView> closableIdle, long totalPhysical)
    {
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(10, 2, 10, 4),
            Background = Look.Fg(0.045), BorderBrush = Look.PanelBorder, BorderThickness = new Thickness(1),
        };
        var sp = new StackPanel();
        box.Child = sp;

        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var summaryText = idle.Count > 0
            ? L.T($"{idle.Count} boşta · {active.Count} aktif", $"{idle.Count} idle · {active.Count} active")
            : L.T($"{all.Count} servis çalışıyor", $"{all.Count} services running");
        top.Children.Add(Look.Text(summaryText, 12, idle.Count > 0 ? Look.Warn : Look.Primary, FontWeights.SemiBold));
        var ram = Look.Text(L.Bytes(PanelRows.ReclaimableBytes(all)), 11.5, Look.Secondary);
        Grid.SetColumn(ram, 1);
        top.Children.Add(ram);
        sp.Children.Add(top);

        var svcJob = watcher.Closer.FindLatestByKey(SvcBulkKey);
        var closableGain = closableIdle.Count > 0
            ? PanelRows.ReclaimRamLabel(PanelRows.ReclaimableBytes(closableIdle), totalPhysical)
            : null;
        if (closableGain != null && svcBulk == Bulk.None && svcJob == null)
            sp.Children.Add(Look.Text(closableGain, 11.5, Look.Accent, FontWeights.SemiBold)
                .With(t => t.Margin = new Thickness(0, 3, 0, 0)));

        var st = watcher.Settings;
        var autoOn = st.AutoCloseIdle && st.AutoCloseServices;
        var autoLine = autoOn
            ? L.T($"⏱ Boştaki servisler {st.AutoCloseIdleMinutes} dk sonra geri sayımla kapatılır.",
                $"⏱ Idle services close after {st.AutoCloseIdleMinutes} min with a countdown.")
            : L.T("⏱ Otomatik kapatma servisler için kapalı. Korumalı servislere dokunulmaz.",
                "⏱ Auto-close is off for services. Protected services are never touched.");
        sp.Children.Add(Look.Text(autoLine, 11, autoOn ? Look.Accent : Look.Tertiary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 3, 0, 0); }));

        if (svcJob is { State: CloseJobState.Running })
        {
            var status = svcJob.CurrentItem is { } cur
                ? L.T($"Boştaki servisler kapatılıyor ({svcJob.Completed}/{svcJob.Total}) · {cur}",
                    $"Closing idle services ({svcJob.Completed}/{svcJob.Total}) · {cur}")
                : L.T($"Boştaki servisler kapatılıyor ({svcJob.Completed}/{svcJob.Total})...",
                    $"Closing idle services ({svcJob.Completed}/{svcJob.Total})...");
            sp.Children.Add(RunningCloseCard(status, (double)svcJob.Completed / Math.Max(1, svcJob.Total)));
            return box;
        }
        if (svcJob is { State: CloseJobState.Done or CloseJobState.Failed })
        {
            sp.Children.Add(Look.Text(svcJob.Outcome ?? "", 11.5, Look.Primary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 6, 0, 0); }));
            sp.Children.Add(Button(L.T("Tamam", "OK"), () => watcher.Closer.Dismiss(svcJob.Id)).With(b => b.HorizontalAlignment = HorizontalAlignment.Right));
            return box;
        }
        if (svcBulk == Bulk.Confirm)
        {
            var gain = PanelRows.ReclaimRamLabel(PanelRows.ReclaimableBytes(svcBulkTargets), totalPhysical);
            var names = string.Join(", ", svcBulkTargets.Select(s => $"{s.Name} ({L.Bytes(s.PrivateBytes)})"));
            sp.Children.Add(Look.Text(L.T($"{svcBulkTargets.Count} boştaki servis kapatılacak · {gain}: {names}. Önce nazik kapatma denenir, zorla kapatma için ayrıca onay istenir.",
                $"{svcBulkTargets.Count} idle services will close · {gain}: {names}. Force close requires separate approval."), 11, Look.Warn)
                .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 6, 0, 0); }));
            var confirmBtns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 5, -6, 0) };
            confirmBtns.Children.Add(Button(L.T("Vazgeç", "Cancel"), () => { svcBulk = Bulk.None; Render(); }));
            confirmBtns.Children.Add(Button(L.T($"{svcBulkTargets.Count} servisi kapat", $"Close {svcBulkTargets.Count} services"), () => RunServiceBulk(svcBulkTargets), Look.Hot, svcBulkTargets.Count > 0));
            sp.Children.Add(confirmBtns);
            return box;
        }

        var actions = new WrapPanel { Margin = new Thickness(-7, 4, 0, -2) };
        if (!autoOn)
            actions.Children.Add(Button(L.T($"Oto-kapatmayı aç ({st.AutoCloseIdleMinutes} dk)", $"Enable auto-close ({st.AutoCloseIdleMinutes}m)"), () =>
            {
                watcher.Settings = watcher.Settings with { AutoCloseIdle = true, AutoCloseServices = true };
                SaveSettings();
                Render();
            }, Look.Accent));
        actions.Children.Add(Button(L.T("Ayarlar", "Settings"), OpenDetailsSettings, Look.Secondary));
        if (closableIdle.Count > 0)
            actions.Children.Add(Button(L.T($"Boştakileri kapat ({closableIdle.Count})...", $"Close idle ({closableIdle.Count})..."), () =>
            {
                svcBulkTargets = closableIdle;
                svcBulk = Bulk.Confirm;
                Render();
            }, Look.Hot, !Holding).With(b => ToolTip.SetTip(b, closableGain)));
        sp.Children.Add(actions);
        return box;
    }

    Control ServiceCard(ScanResult scan, SessionView s, SessionState state)
    {
        var idle = watcher.IdleFor(s.Key);
        var gpu = watcher.GpuFor(s);
        var trend = watcher.TrendFor(s.Key);
        var exempt = AutoIdleTracker.IsExempt(s, watcher.Settings);
        var autoOn = watcher.Settings.AutoCloseIdle && watcher.Settings.AutoCloseServices;
        var key = "svc:" + s.Key;

        var glowOn = watcher.Settings.PixelLoadGlow;
        var load = glowOn ? LoadGlow.ForService(s, scan.System.TotalPhysical, gpu, trend, Look.Light) : default;

        var card = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 6), Margin = new Thickness(10, 3, 10, 3),
            Background = glowOn ? Look.PixelRadialBackground(load) : Look.Fg(0.035),
            BorderBrush = glowOn ? Look.LoadBorder(load, state == SessionState.Idle) : (state == SessionState.Idle ? Look.Fg(0.16) : Look.Fg(0.08)),
            BorderThickness = new Thickness(1),
        };
        var sp = new StackPanel();
        card.Child = sp;

        // Title + launcher + RAM
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleBlock = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }.Tip(s.Path);
        titleBlock.AddRun(new Run(s.Name) { FontSize = 12.5, Foreground = Look.Primary, FontWeight = FontWeights.SemiBold });
        var hasDistinctLauncher = s.Launcher is { } l && !string.Equals(l, s.Name, StringComparison.OrdinalIgnoreCase);
        var origin = hasDistinctLauncher ? $" · {s.Launcher}" : s.Launcher == null ? L.T(" · Arka plan", " · Background") : "";
        if (origin.Length > 0)
            titleBlock.AddRun(new Run(origin) { FontSize = 11.5, Foreground = s.Launcher != null ? Look.Secondary : Look.Tertiary });
        top.Children.Add(titleBlock);
        var ramBox = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        if (trend is { Samples.Count: >= 3 })
            ramBox.Children.Add(Look.Sparkline(trend.Samples, trend.Growing ? Look.Warn : Look.Tertiary)
                .With(x => x.Margin = new Thickness(0, 0, 6, 0)));
        ramBox.Children.Add(Look.Text(L.Bytes(s.PrivateBytes), 12, trend?.Growing == true ? Look.Warn : Look.Primary, FontWeights.SemiBold));
        Grid.SetColumn(ramBox, 1);
        top.Children.Add(ramBox);
        sp.Children.Add(top);

        // Status & context chips
        var chips = new WrapPanel { Margin = new Thickness(0, 1, 0, 2) };
        if (state == SessionState.Idle && idle != null)
            chips.Children.Add(Chip(L.T($"○ Boşta · {PanelRows.Age(idle.Value)}", $"○ Idle · {PanelRows.Age(idle.Value)}"), Severity.Warn));
        else if (state == SessionState.Working)
        {
            var detail = gpu is { Util: > 1.0 } ? $" · GPU %{gpu.Value.Util:F0}" : "";
            chips.Children.Add(Chip(L.T("● Aktif", "● Active") + detail, Severity.Danger));
        }
        else
            chips.Children.Add(Chip(L.T("İzleniyor...", "Watching..."), Severity.Info));

        if (s.Launcher == null && state == SessionState.Idle)
            chips.Children.Add(Chip(L.T("Başlatıcı kapalı", "Launcher closed"), Severity.Warn)
                .With(c => ToolTip.SetTip(c, L.T("Bu servisi başlatan uygulama artık çalışmıyor; arka planda açık kalmış.", "The app that started this service is no longer running; it stayed open in the background."))));

        foreach (var p in s.Ports.Where(p => p.Proto == "tcp").OrderBy(p => p.Class == AddressClass.Loopback ? 1 : 0).ThenBy(p => p.Port).Take(3))
        {
            var loop = p.Class == AddressClass.Loopback;
            var url = Ports.LocalUrl(p.Port);
            var text = loop ? $":{p.Port} ↗" : L.T($"⚠ :{p.Port} ağa açık ↗", $"⚠ :{p.Port} network ↗");
            var tip = (url != null ? L.T($"Tarayıcıda aç: {url}", $"Open in browser: {url}") : "")
                + (!loop ? L.T("\nTüm arayüzlerde ya da bir ağ adresinde dinliyor. Firewall durumu bilinmiyor.", "\nListening on all interfaces or a network address. Firewall state unknown.") : "");
            chips.Children.Add(url != null
                ? LinkChip(text, loop ? Severity.Info : Severity.Warn, () => Look.Open(url), tip)
                : Chip(text, loop ? Severity.Info : Severity.Warn));
        }
        if (gpu is { Vram: > 0 })
            chips.Children.Add(Chip($"VRAM {L.Bytes(gpu.Value.Vram)}", Severity.Info));
        if (trend is { Growing: true })
            chips.Children.Add(Chip($"↗ +{L.Bytes(trend.DeltaBytes)} / {PanelRows.Age(trend.Window)}", Severity.Warn));
        foreach (var m in watcher.LoadedModels.Where(m => string.Equals(m.ServerId, s.Agent, StringComparison.OrdinalIgnoreCase)))
        {
            var label = $"🧠 {m.Name}" + (m.VramBytes > 0 ? $" · VRAM {L.Bytes(m.VramBytes)}" : "");
            var chip = Chip(label, Severity.Info);
            var tipParts = new List<string> { m.Name };
            if (m.SizeBytes > 0) tipParts.Add(L.T($"Toplam boyut: {L.Bytes(m.SizeBytes)}", $"Total size: {L.Bytes(m.SizeBytes)}"));
            if (m.VramBytes > 0) tipParts.Add($"VRAM: {L.Bytes(m.VramBytes)}");
            if (m.ExpiresUtc is { } exp && exp > DateTime.UtcNow)
                tipParts.Add(L.T($"Boşaltma: {PanelRows.Age(exp - DateTime.UtcNow)} sonra", $"Unloads in {PanelRows.Age(exp - DateTime.UtcNow)}"));
            ToolTip.SetTip(chip, string.Join("\n", tipParts));
            chips.Children.Add(chip);
        }
        if (exempt)
            chips.Children.Add(Chip(L.T("🛡 Korumalı", "🛡 Protected"), Severity.Info));
        else if (s.OwnedServer)
            chips.Children.Add(Chip(L.T("🔗 Oturuma bağlı", "🔗 Part of a session"), Severity.Info));
        else if (autoOn)
            chips.Children.Add(Chip(L.T("⏱ Oto-kapanır", "⏱ Auto-close"), Severity.Info));
        sp.Children.Add(chips);

        // Concise metadata
        sp.Children.Add(Look.Text(L.T(
            $"PID {s.RootPid} · {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} önce başladı · {s.Processes.Count} süreç · CPU {PanelRows.Cpu(s.Cpu)}",
            $"PID {s.RootPid} · started {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} ago · {s.Processes.Count} {(s.Processes.Count == 1 ? "proc" : "procs")} · CPU {PanelRows.Cpu(s.Cpu)}"),
            10.5, Look.Tertiary).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));

        // Inline active job, confirmation, or compact action bar
        if (ActiveJobBlock(key) is { } jobBlock)
        {
            sp.Children.Add(jobBlock);
            return card;
        }
        if (planKey == key && stage != Stage.None)
        {
            sp.Children.Add(ConfirmBlock());
            return card;
        }

        var actions = new DockPanel { Margin = new Thickness(-7, 3, -6, 0), LastChildFill = false };
        var open = trees.Contains(s.Key);
        actions.Children.Add(Button(open ? L.T("Ağacı gizle", "Hide tree") : L.T("Ağaç", "Tree"), () =>
        {
            if (!trees.Remove(s.Key)) trees.Add(s.Key);
            Render();
        }, Look.Accent));

        actions.Children.Add(Button(exempt ? L.T("Korumayı kaldır", "Unprotect") : L.T("Koru", "Protect"), () => ToggleServiceExempt(s.Name),
            exempt ? Look.Accent : Look.Secondary).With(b => ToolTip.SetTip(b, L.T("Otomatik ve toplu boşta kapatmadan korur.", "Protects from automatic and bulk idle close."))));

        if (scan.All.FirstOrDefault(p => p.Id == s.Processes[0].Id) is { } root)
        {
            var closeBtn = Button(L.T("Kapat...", "Close..."),
                () => StartPlan(Actions.Plan(root, $"{s.Name} PID {s.RootPid}", s.Key, scan, DateTime.UtcNow, UserProtected()), key, s.Name),
                Look.Hot, !Holding);
            DockPanel.SetDock(closeBtn, Dock.Right);
            actions.Children.Add(closeBtn);
        }
        sp.Children.Add(actions);

        if (open) sp.Children.Add(TreeBlock(s));
        return card;
    }

    void ToggleServiceExempt(string name)
    {
        var list = (watcher.Settings.AutoCloseExempt ?? []).ToList();
        var idx = list.FindIndex(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) list.RemoveAt(idx);
        else list.Add(name);
        watcher.Settings = watcher.Settings with { AutoCloseExempt = list };
        SaveSettings();
        Render();
    }

    void OpenDetailsSettings()
    {
        if (Holding) return;
        detailsTab = DetailsTab.Settings;
        Open(Page.Details, null);
    }

    void RunServiceBulk(List<SessionView> chosen)
    {
        var list = chosen.ToList();
        svcBulk = Bulk.None;
        svcBulkTargets = [];
        var protect = UserProtected();
        var label = L.T($"{list.Count} boşta servis", $"{list.Count} idle services");
        watcher.Closer.StartBulk(SvcBulkKey, label, list.Count, progress =>
        {
            int ok = 0, failed = 0, skipped = 0;
            var why = new List<string>();
            for (var i = 0; i < list.Count; i++)
            {
                var s = list[i];
                progress(i, s.Name);
                var fresh = watcher.ScanBlocking();
                var now = fresh.Sessions.FirstOrDefault(x => x.Key == s.Key);
                var root = now == null ? null : fresh.All.FirstOrDefault(p => p.Id == now.Processes[0].Id);
                if (now == null || root == null) { skipped++; why.Add(L.T("kapanmış", "already exited")); continue; }
                if (PanelRows.ServiceState(now, fresh, watcher.IdleFor(now.Key), watcher.GpuFor(now)) != SessionState.Idle)
                {
                    skipped++;
                    why.Add(L.T("yeniden aktif", "active again"));
                    continue;
                }
                var p = Actions.Plan(root, $"{s.Name} PID {s.RootPid} (bulk idle service)", s.Key, fresh, DateTime.UtcNow, protect);
                if (p.Blocked != null) { skipped++; why.Add(p.Blocked); continue; }
                var (r, detail) = watcher.Closer.GentleBulkItem(p, watcher.ScanBlocking, protect);
                if (r is ActionResult.Success or ActionResult.AlreadyExited) ok++; else { failed++; why.Add(detail); }
                progress(i + 1, s.Name);
            }
            return (ok, failed, skipped, why);
        }, _ => watcher.ScanNow());
        Render();
    }

    void PortsTab(ScanResult scan, StackPanel into)
    {
        var groups = PanelRows.GroupedTcpPorts(scan);
        if (groups.Count == 0)
        {
            into.Children.Add(Note(L.T("Ajan ya da servise ait dinleyen TCP port yok.", "No listening TCP ports of agents or services.")));
            return;
        }

        var netCount = groups.Sum(g => g.Ports.Count(p => p.Class != AddressClass.Loopback));
        if (netCount > 0)
        {
            var warn = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(10, 2, 10, 4),
                Background = Look.Fg(0.045), BorderBrush = Look.Warn, BorderThickness = new Thickness(1),
                Child = Look.Text(L.T($"⚠ {netCount} port ağa açık dinliyor (yalnız bu makine değil). Güvenlik duvarı durumu bilinmiyor.",
                    $"⚠ {netCount} port(s) listen on the network (not local-only). Firewall state unknown."), 11, Look.Warn).With(t => t.TextWrapping = TextWrapping.Wrap),
            };
            into.Children.Add(warn);
        }

        foreach (var (s, ports) in groups)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 6), Margin = new Thickness(10, 3, 10, 3),
                Background = Look.Fg(0.035), BorderBrush = Look.Fg(0.08), BorderThickness = new Thickness(1),
            };
            var sp = new StackPanel();
            card.Child = sp;

            var head = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var ownerTitle = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            ownerTitle.AddRun(new Run(s.Name) { FontSize = 12, Foreground = Look.Primary, FontWeight = FontWeights.SemiBold });
            if (s.Launcher is { } l && !string.Equals(l, s.Name, StringComparison.OrdinalIgnoreCase))
                ownerTitle.AddRun(new Run($" · {l}") { FontSize = 11, Foreground = Look.Tertiary });
            head.Children.Add(ownerTitle);
            var count = Look.Text(L.T($"{ports.Count} port", ports.Count == 1 ? "1 port" : $"{ports.Count} ports"), 11, Look.Tertiary)
                .With(t => { t.Margin = new Thickness(6, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; });
            Grid.SetColumn(count, 1);
            head.Children.Add(count);
            sp.Children.Add(head);
            sp.Children.Add(Hairline().With(h => h.Margin = new Thickness(0, 0, 0, 3)));

            foreach (var p in ports)
            {
                var g = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                g.ColumnDefinitions.Add(new ColumnDefinition());
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var url = Ports.LocalUrl(p.Port);
                if (url != null)
                {
                    var openPort = Button($":{p.Port} ↗", () => Look.Open(url), Look.Accent)
                        .With(b =>
                        {
                            b.Padding = new Thickness(4, 1, 5, 1);
                            b.Margin = new Thickness(-4, 0, 4, 0);
                            ToolTip.SetTip(b, L.T($"Tarayıcıda aç: {url}", $"Open in browser: {url}"));
                        });
                    g.Children.Add(openPort);
                }
                else
                {
                    g.Children.Add(Look.Text($":{p.Port}", 12, Look.Primary, FontWeights.SemiBold).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 6, 0); }));
                }

                var loop = p.Class == AddressClass.Loopback;
                var scope = Look.Text(
                    loop ? L.T($"yalnız bu makine · PID {p.Pid}", $"local only · PID {p.Pid}")
                        : L.T($"⚠ ağa açık · PID {p.Pid}", $"⚠ network · PID {p.Pid}"),
                    11, loop ? Look.Secondary : Look.Warn)
                    .With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; });
                if (!loop) ToolTip.SetTip(scope, L.T("Tüm arayüzlerde ya da bir ağ adresinde dinliyor. Firewall durumu bilinmiyor; internete açık olduğu anlamına gelmez.",
                    "Listening on all interfaces or a network address. Firewall state unknown; not necessarily reachable from the internet."));
                Grid.SetColumn(scope, 1);
                g.Children.Add(scope);

                var ownerView = s.Processes.FirstOrDefault(x => x.Pid == p.Pid);
                var portKey = ownerView != null ? $"port:{ownerView.Id.Pid}:{ownerView.Id.CreateTime}:{p.Port}" : $"port:{p.Pid}:{p.Port}";
                var portJob = ActiveJobBlock(portKey);
                if (portJob == null && ownerView != null && scan.All.FirstOrDefault(x => x.Id == ownerView.Id) is { } owner)
                {
                    var close = Button(L.T("Kapat...", "Close..."), () =>
                        StartPlan(Actions.Plan(owner, $":{p.Port} {owner.Image} PID {owner.Pid}", s.Key, scan, DateTime.UtcNow, UserProtected()), portKey, $":{p.Port} {owner.Image}"),
                        Look.Hot, !Holding);
                    close.Margin = new Thickness(4, 0, -6, 0);
                    ToolTip.SetTip(close, L.T("Portu tutan süreci (ve altındakileri) kapatır.", "Closes the process holding the port (and what it started)."));
                    Grid.SetColumn(close, 2);
                    g.Children.Add(close);
                }

                sp.Children.Add(g);
                if (portJob != null) sp.Children.Add(portJob);
                else if (planKey == portKey && stage != Stage.None) sp.Children.Add(ConfirmBlock());
            }

            into.Children.Add(card);
        }
    }
}
