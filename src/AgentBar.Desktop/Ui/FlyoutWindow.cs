// Avalonia port of src/AgentBar/FlyoutWindow.cs: keep both in step so every OS shows the same panel.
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

/// The side card next to the panel: one agent's sessions with risk tags and a close button, the leftover
/// candidates, services and ports, or details (activity, settings, about). Closing is confirmed in here,
/// never in a system dialog.
public sealed partial class FlyoutWindow : CardWindow
{
    public enum Page { Agent, Residues, Services, Details, Idle, Temp, Memory }

    enum Stage { None, Confirm, Done }

    readonly Watcher watcher;
    readonly PanelWindow panel;
    readonly DispatcherTimer countdown;
    Page page;
    string? agent;
    readonly HashSet<string> trees = [];

    ActionPlan? plan;
    TextBlock? expirationText;
    string? planKey;   // the session key or residue PID the plan belongs to
    string? planLabel; // concise label shown in background close notifications
    Stage stage;
    string? outcome;
    (bool Newer, string Text)? update;   // result of the last "check for updates" click
    bool confirmPurge;

    ScrollViewer? pageScroll;
    bool expandTrees;
    double? fixedTop;

    public FlyoutWindow(Watcher watcher, PanelWindow panel) : base(336, "AgentBar details")
    {
        this.watcher = watcher;
        this.panel = panel;
        countdown = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            if (plan != null && stage == Stage.Confirm && plan.Expired(DateTime.UtcNow)) { stage = Stage.None; plan = null; planKey = null; planLabel = null; Render(); }
            if (plan is { } current && expirationText != null && stage == Stage.Confirm)
                expirationText.Text = TimeRemaining(current);
            watcher.Closer.PruneExpired(DateTime.UtcNow);
        });
        void Refresh() { if (IsVisible && page is not Page.Details and not Page.Temp && !Holding && CanRefresh) Render(); }
        watcher.Changed += Refresh;
        watcher.Closer.Changed += Refresh;
        AddHandler(KeyDownEvent, (_, e) => { if (e.Key == Key.Escape) { Cancel(); e.Handled = true; } }, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    /// True while a confirmation is waiting: the panel must stay open.
    /// Confirmed close operations run in the background via Watcher.Closer and never block closing the window.
    public new bool Holding => IsVisible && (stage == Stage.Confirm || bulk == Bulk.Confirm
        || svcBulk == Bulk.Confirm || memConfirmImage != null || temp is TempStage.Confirm or TempStage.Running or TempStage.Scanning);

    public void Open(Page p, string? agentId)
    {
        if (IsVisible && page == p && agent == agentId && !Holding) { Close(force: true); return; }   // second click toggles
        if (Holding) return;
        fixedTop = null;
        pageScroll = null;
        page = p;
        agent = agentId;
        stage = Stage.None;
        plan = null;
        planKey = null;
        planLabel = null;
        outcome = null;
        confirmPurge = false;
        bulk = Bulk.None;
        bulkSkip.Clear();
        svcBulk = Bulk.None;
        svcBulkTargets = [];
        memConfirmImage = null;
        memConfirmProcs = [];
        if (p == Page.Services)
            serviceTab = watcher.Last?.Sessions.Any(s => s.Kind == AgentKind.Service) == false ? ServiceTab.Ports : ServiceTab.Services;
        if (p == Page.Temp && temp is not TempStage.Running) temp = TempStage.None;
        bulkSeen.Clear();
        Render();
        Show();
        PlaceBeside();
        countdown.Start();
    }

    public void Close(bool force)
    {
        if (!force && Holding) return;
        countdown.Stop();
        stage = Stage.None;
        plan = null;
        planKey = null;
        planLabel = null;
        Hide();
    }

    void Cancel()
    {
        if (temp == TempStage.Running) return;
        if (bulk == Bulk.Confirm) bulk = Bulk.None;
        if (svcBulk == Bulk.Confirm) svcBulk = Bulk.None;
        if (memConfirmImage != null) { memConfirmImage = null; memConfirmProcs = []; }
        if (temp == TempStage.Confirm) temp = TempStage.List;
        confirmPurge = aiConfirmDelete = false;
        stage = Stage.None;
        plan = null;
        planKey = null;
        planLabel = null;
        Render();
    }

    /// Beside the panel: on its left when there is room, else on its right; bottom-aligned, kept on screen.
    public void PlaceBeside()
    {
        var wa = panel.CurrentWorkArea;
        var h = MeasureHeight(wa.Height - 16);
        var panelLeft = panel.Left + Shadow;
        var panelRight = panelLeft + panel.CardWidth;
        var x = panelLeft - 6 - CardWidth >= wa.Left + 4 ? panelLeft - 6 - CardWidth : panelRight + 6;
        x = Math.Clamp(x, wa.Left + 4, Math.Max(wa.Left + 4, wa.Right - CardWidth - 4));
        var panelBottom = panel.Top + panel.Height - Shadow;
        var cardHeight = h - 2 * Shadow;
        var y = Math.Clamp(panelBottom - cardHeight, wa.Top + 8, Math.Max(wa.Top + 8, wa.Bottom - cardHeight - 8));
        fixedTop = y;
        Left = x - Shadow;
        Top = y - Shadow;
        Height = h;
    }

    internal void RefreshAppearance()
    {
        if (!IsVisible || Holding) return;
        aiAnswers.Clear();
        Render();
    }

    void Render()
    {
        var offset = pageScroll?.Offset.Y ?? 0;
        Paint(Body());
        pageScroll?.ScrollToVerticalOffset(offset);
        if (IsVisible) PlaceBeside();
    }

    Control Body()
    {
        var scan = watcher.Last;
        var col = new StackPanel();
        var title = page switch
        {
            Page.Agent => scan?.Sessions.FirstOrDefault(s => s.Agent == agent)?.Name ?? agent ?? "",
            Page.Residues => L.T("Kalıntı adayları", "Leftover candidates"),
            Page.Services => L.T("Servisler ve portlar", "Services and ports"),
            Page.Idle => L.T("Boştaki oturumlar", "Idle sessions"),
            Page.Temp => L.T("Geçici dosyalar", "Temporary files"),
            Page.Memory => L.T("RAM yükleri", "Memory loads"),
            _ => L.T("Ayrıntılar", "Details"),
        };
        var head = new Grid { Margin = new Thickness(12, 8, 8, 7) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Look.Text(title, 13, Look.Primary, FontWeights.SemiBold).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        var close = Button("✕", () => Close(force: false));
        Grid.SetColumn(close, 1);
        head.Children.Add(close);
        col.Children.Add(head);
        col.Children.Add(Hairline());

        var content = new StackPanel { Margin = new Thickness(0, 4, 0, 8) };
        if (scan == null) content.Children.Add(Note(L.T("Tarama bekleniyor...", "Waiting for a scan...")));
        else
        {
            switch (page)
            {
                case Page.Agent: AgentPage(scan, content); break;
                case Page.Residues: ResiduePage(scan, content); break;
                case Page.Services: ServicePage(scan, content); break;
                case Page.Idle: IdlePage(scan, content); break;
                case Page.Temp: TempPage(content); break;
                case Page.Memory: MemoryPage(scan, content); break;
                default: DetailsPage(content); break;
            }
        }
        if (page == Page.Details) DetailsTabs(col);
        if (page == Page.Services) ServiceTabs(scan, col);
        if (page == Page.Memory) MemoryTabs(scan, col);
        pageScroll = new ScrollViewer
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
            MaxHeight = Math.Max(60, panel.CurrentWorkArea.Height - 140),
            Height = page is Page.Details or Page.Services or Page.Memory ? Math.Clamp(panel.CurrentWorkArea.Height - 140, 60, 480) : double.NaN,
        };
        Look.StyleScrolling(pageScroll);
        col.Children.Add(pageScroll);
        return col;
    }

    static TextBlock Note(string text, IBrush? fg = null, double size = 11.5) =>
        Look.Text(text, size, fg ?? Look.Secondary).With(t => { t.Margin = new Thickness(12, 4, 12, 4); t.TextWrapping = TextWrapping.Wrap; });

    // MARK: agent sessions

    void AgentPage(ScanResult scan, StackPanel into)
    {
        var sessions = scan.Sessions.Where(s => s.Agent == agent && s.Kind == AgentKind.Agent).OrderByDescending(s => s.PrivateBytes).ToList();
        if (outcome != null) into.Children.Add(Note(outcome, Look.Warn));
        if (sessions.Count == 0) { into.Children.Add(Note(L.T("Bu ajandan açık oturum kalmadı.", "No sessions of this agent are left."))); return; }
        for (var i = 0; i < sessions.Count; i++)
            into.Children.Add(SessionBlock(scan, sessions[i]));
    }

    Control SessionBlock(ScanResult scan, SessionView s)
    {
        var trend = watcher.TrendFor(s.Key);
        var gpu = watcher.GpuFor(s);
        var glowOn = watcher.Settings.PixelLoadGlow;
        var load = glowOn ? LoadGlow.ForService(s, scan.System.TotalPhysical, gpu, trend, Look.Light) : default;
        var card = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 6), Margin = new Thickness(10, 3, 10, 3),
            Background = glowOn ? Look.PixelRadialBackground(load) : Look.Fg(0.035),
            BorderBrush = glowOn ? Look.LoadBorder(load) : Look.Fg(0.08),
            BorderThickness = new Thickness(1),
        };
        var sp = new StackPanel();
        card.Child = sp;
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = Look.Text(s.Launcher is { } l ? $"{s.Name} · {l}" : s.Name, 12.5, Look.Primary, FontWeights.SemiBold)
            .With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(t, s.Path); });
        top.Children.Add(name);
        var ramBox = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (trend is { Samples.Count: >= 3 })
        {
            var spark = Look.Sparkline(trend.Samples, trend.Growing ? Look.Warn : Look.Tertiary)
                .With(x =>
                {
                    x.Margin = new Thickness(6, 0, 6, 0);
                    ToolTip.SetTip(x, trend.DeltaBytes >= 0
                        ? L.T($"Son {PanelRows.Age(trend.Window)}: +{L.Bytes(trend.DeltaBytes)} (+{trend.RateMbPerMin:0.#} MB/dk)", $"Last {PanelRows.Age(trend.Window)}: +{L.Bytes(trend.DeltaBytes)} (+{trend.RateMbPerMin:0.#} MB/min)")
                        : L.T($"Son {PanelRows.Age(trend.Window)}: -{L.Bytes(-trend.DeltaBytes)}", $"Last {PanelRows.Age(trend.Window)}: -{L.Bytes(-trend.DeltaBytes)}"));
                });
            ramBox.Children.Add(spark);
        }
        ramBox.Children.Add(Look.Text(L.Bytes(s.PrivateBytes), 12, trend?.Growing == true ? Look.Warn : Look.Primary));
        Grid.SetColumn(ramBox, 1);
        top.Children.Add(ramBox);
        sp.Children.Add(top);
        sp.Children.Add(Look.Text(L.T($"PID {s.RootPid} · {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} önce başladı · {s.Processes.Count} süreç · CPU {PanelRows.Cpu(s.Cpu)}",
            $"PID {s.RootPid} · started {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} ago · {s.Processes.Count} processes · CPU {PanelRows.Cpu(s.Cpu)}"), 11, Look.Secondary)
            .With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
        var tags = new WrapPanel();
        foreach (var (text, sev) in PanelRows.Tags(s, watcher.IdleFor(s.Key), watcher.HookFor(s), watcher.SameProject(s), watcher.GpuFor(s), trend))
        {
            if (text.StartsWith(':') && int.TryParse(text[1..], out var portNum) && Ports.LocalUrl(portNum) is { } url)
                tags.Children.Add(LinkChip($"{text} ↗", sev, () => Look.Open(url), L.T($"Tarayıcıda aç: {url}", $"Open in browser: {url}")));
            else
                tags.Children.Add(Chip(text, sev));
        }
        sp.Children.Add(tags);

        if (ActiveJobBlock(s.Key) is { } jobBlock) { sp.Children.Add(jobBlock); return card; }
        if (planKey == s.Key && stage != Stage.None) { sp.Children.Add(ConfirmBlock()); return card; }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-7, 3, 0, 0) };
        var open = trees.Contains(s.Key);
        buttons.Children.Add(Button(open ? L.T("Ağacı gizle", "Hide tree") : L.T("Süreç ağacı", "Process tree"), () =>
        {
            if (!trees.Remove(s.Key)) trees.Add(s.Key);
            Render();
        }, Look.Accent));
        var root = scan.All.FirstOrDefault(p => p.Id == s.Processes[0].Id);
        if (AiKey.ApiKey != null && watcher.Settings.AiModel is { } model)
            buttons.Children.Add(Button(aiBusy.Contains(s.Key) ? L.T("AI düşünüyor...", "AI thinking...") : L.T("AI ile açıkla", "Explain with AI"), () =>
            {
                if (!aiBusy.Add(s.Key)) return;
                var summary = Ai.Summary(s, watcher.IdleFor(s.Key), PanelRows.Tags(s, watcher.IdleFor(s.Key), watcher.HookFor(s), watcher.SameProject(s), watcher.GpuFor(s)));
                Render();
                ai.Explain(AiKey.ApiKey!, model, summary).ContinueWith(t => Dispatcher.UIThread.Invoke(() =>
                {
                    var r = t.Result;
                    aiAnswers[s.Key] = r.Ok
                        ? r.Text + (r.Truncated ? L.T("\n(yanıt kesildi)", "\n(answer cut off)") : "")
                            + $"\n{r.Seconds:0.0} sn" + (r.Cost is { } c ? $" · ${c:0.####}" : "")
                        : "⚠ " + r.Text;
                    aiBusy.Remove(s.Key);
                    Render();
                }));
            }, Look.Accent, !aiBusy.Contains(s.Key)));
        buttons.Children.Add(Button(L.T("Öne getir", "Show"), () =>
        {
            if (!Native.FocusLauncher(scan, s.Processes[0].Id)) { outcome = L.T("Bu oturumun penceresi bulunamadı.", "No window found for this session."); Render(); }
        }, Look.Accent));
        buttons.Children.Add(Button(L.T("Oturumu kapat...", "Close session..."), () =>
        {
            if (root == null) return;
            StartPlan(Actions.Plan(root, $"{s.Name} PID {s.RootPid}", s.Key, scan, DateTime.UtcNow, UserProtected()), s.Key, s.Name);
        }, Look.Hot, root != null && !Holding));
        sp.Children.Add(buttons);
        if (aiAnswers.TryGetValue(s.Key, out var answer))
            sp.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 5, 8, 6), Margin = new Thickness(0, 2, 0, 4),
                Background = Look.Fg(0.05), BorderBrush = Look.Accent, BorderThickness = new Thickness(1, 0, 0, 0),
                Child = new StackPanel
                {
                    Children =
                    {
                        Look.Text(L.T("AI önerisi (yalnız bilgi; bir şey yapmaz)", "AI suggestion (information only; does nothing)"), 10, Look.Accent, FontWeights.SemiBold),
                        Look.Text(answer, 11, Look.Primary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 0); }),
                    },
                },
            });
        if (open) sp.Children.Add(TreeBlock(s));
        return card;
    }

    Control TreeBlock(SessionView s)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
        foreach (var (p, depth) in PanelRows.Tree(s.Processes).Take(expandTrees ? int.MaxValue : 14))
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            var prefix = depth == 0 ? "" : new string(' ', (depth - 1) * 3) + "└ ";
            var t = Look.Text(prefix + p.Image, 11, Look.Secondary).With(x => { x.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(x, $"PID {p.Pid}"); });
            if (p.Shared) t.AddRun(new Run(L.T("  paylaşılan", "  shared")) { Foreground = Look.Warn });
            if (p.Elevated) t.AddRun(new Run(L.T("  yönetici", "  admin")) { Foreground = Look.Warn });
            if (p.Encoded) t.AddRun(new Run(L.T("  kodlanmış komut", "  encoded command")) { Foreground = Look.Warn });
            g.Children.Add(t);
            var c = Look.Text(PanelRows.Cpu(p.Cpu), 11, Look.Tertiary).With(x => x.HorizontalAlignment = HorizontalAlignment.Right);
            Grid.SetColumn(c, 1);
            g.Children.Add(c);
            var r = Look.Text(L.Bytes(p.PrivateBytes), 11, Look.Tertiary).With(x => x.HorizontalAlignment = HorizontalAlignment.Right);
            Grid.SetColumn(r, 2);
            g.Children.Add(r);
            sp.Children.Add(g);
        }
        if (s.Processes.Count > 14) sp.Children.Add(Button(expandTrees ? L.T("Daha az göster", "Show fewer") : L.T($"{s.Processes.Count - 14} süreç daha göster", $"Show {s.Processes.Count - 14} more processes"), () => { expandTrees = !expandTrees; Render(); }));
        return sp;
    }

    // MARK: leftovers

    void ResiduePage(ScanResult scan, StackPanel into)
    {
        var list = watcher.Residues.Where(r => r.Score >= 40).ToList();
        if (list.Count == 0) { into.Children.Add(Note(L.T("Kalıntı adayı yok.", "No leftover candidates."))); return; }
        into.Children.Add(Note(L.T("Ajan oturumu kapandıktan sonra yaşamaya devam eden süreçler. Aday olmaları gereksiz oldukları anlamına gelmez.",
            "Processes that outlived their agent session. Being a candidate does not mean they are unneeded."), Look.Tertiary, 11));
        foreach (var r in list)
        {
            var key = $"residue:{r.Proc.Pid}:{r.Proc.CreateTime}";
            var glowOn = watcher.Settings.PixelLoadGlow;
            var load = glowOn ? LoadGlow.ForBytes(r.Proc.PrivateBytes, scan.System.TotalPhysical, null, false, Look.Light) : default;
            var card = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 6), Margin = new Thickness(10, 3, 10, 3),
                Background = glowOn ? Look.PixelRadialBackground(load) : Look.Fg(0.035),
                BorderBrush = glowOn ? Look.LoadBorder(load, r.Score >= 70) : Look.Fg(0.08),
                BorderThickness = new Thickness(1),
            };
            var sp = new StackPanel();
            card.Child = sp;
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(Look.Text($"{r.Proc.Image} · PID {r.Proc.Pid}", 12.5, Look.Primary, FontWeights.SemiBold));
            var ram = Look.Text(L.Bytes(r.Proc.PrivateBytes), 12, Look.Primary);
            Grid.SetColumn(ram, 1);
            top.Children.Add(ram);
            sp.Children.Add(top);
            sp.Children.Add(Look.Text(L.T($"{r.SessionName} oturumu {PanelRows.Age(DateTime.UtcNow - r.RootExitedUtc)} önce kapandı",
                $"{r.SessionName} session ended {PanelRows.Age(DateTime.UtcNow - r.RootExitedUtc)} ago"), 11, Look.Secondary));
            var tags = new WrapPanel();
            tags.Children.Add(Chip(L.T($"ilişki {r.Level} ({r.Score})", $"relation {r.Level} ({r.Score})"), r.Score >= 70 ? Severity.Warn : Severity.Info));
            foreach (var why in r.Reasons) tags.Children.Add(Chip(why, Severity.Info));
            sp.Children.Add(tags);
            if (ActiveJobBlock(key) is { } jobBlock) sp.Children.Add(jobBlock);
            else if (planKey == key && stage != Stage.None) sp.Children.Add(ConfirmBlock());
            else
            {
                var b = Button(L.T("Kapat...", "Close..."), () =>
                    StartPlan(Actions.Plan(r.Proc, $"{r.Proc.Image} PID {r.Proc.Pid}", FindOwningSessionKey(scan, r.Proc.Id), scan, DateTime.UtcNow, UserProtected()), key, r.Proc.Image), Look.Hot, !Holding);
                b.Margin = new Thickness(-7, 3, 0, 0);
                b.HorizontalAlignment = HorizontalAlignment.Left;
                sp.Children.Add(b);
            }
            into.Children.Add(card);
        }
    }

    // MARK: confirmation

    void StartPlan(ActionPlan p, string key, string label)
    {
        plan = p;
        planKey = key;
        planLabel = label;
        stage = Stage.Confirm;
        outcome = null;
        Render();
    }

    Control? ActiveJobBlock(string key)
    {
        var job = watcher.Closer.FindByKey(key);
        if (job == null) return null;
        if (job.State == CloseJobState.Running)
            return RunningCloseCard(L.T("Kapatılıyor, en çok 5 sn...", "Closing, up to 5 s..."), fraction: null);
        if (job.State == CloseJobState.NeedsForce && job.PendingForcePlan is { } fp && !fp.Expired(DateTime.UtcNow))
            return ForceConfirmBlock(job, fp);
        return null;
    }

    static Control RunningCloseCard(string text, double? fraction)
    {
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 6, 0, 4),
            BorderThickness = new Thickness(1), BorderBrush = Look.Tint(Look.Accent, 0.45), Background = Look.Tint(Look.Accent, 0.08),
        };
        var sp = new StackPanel();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Look.Spinner(13, Look.Accent).With(s => s.Margin = new Thickness(0, 0, 8, 0)));
        row.Children.Add(Look.Text(text, 11.5, Look.Primary, FontWeights.Medium).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        sp.Children.Add(row);
        sp.Children.Add(Look.AnimatedProgressBar(fraction, 2.5, Look.Accent).With(p => p.Margin = new Thickness(0, 7, 0, 0)));
        box.Child = sp;
        return box;
    }

    Control ForceConfirmBlock(CloseJob job, ActionPlan p)
    {
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 6, 0, 4),
            BorderThickness = new Thickness(1), BorderBrush = Look.Hot, Background = Look.Tint(Look.Hot, 0.07),
        };
        var sp = new StackPanel();
        box.Child = sp;
        sp.Children.Add(Look.Text(L.T("Nazik kapatma işe yaramadı", "The gentle close did not work"), 12.5, Look.Primary, FontWeights.SemiBold));
        var names = p.Tree.GroupBy(x => x.Image).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key);
        sp.Children.Add(Look.Text(L.T($"Kapanacak {p.Tree.Count} süreç: ", $"{p.Tree.Count} processes close: ") + string.Join(", ", names), 11, Look.Secondary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        sp.Children.Add(Look.Text(L.T($"Zorla kapatma ({ForceName}) süreci anında bitirir. Kaydedilmemiş iş kaybolur, geri alınamaz.",
            $"Force close ({ForceName}) ends it at once. Unsaved work is lost; this cannot be undone."), 11, Look.Warn)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        var row = new DockPanel { Margin = new Thickness(0, 6, -6, 0), LastChildFill = false };
        row.Children.Add(Look.Text(TimeRemaining(p), 10.5, Look.Tertiary).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        var go = Button(L.T("Zorla kapat", "Force close"), () => ConfirmForceJob(job.Id), Look.Hot);
        DockPanel.SetDock(go, Dock.Right);
        row.Children.Add(go);
        var cancel = Button(L.T("Vazgeç", "Cancel"), () => watcher.Closer.Dismiss(job.Id));
        DockPanel.SetDock(cancel, Dock.Right);
        row.Children.Add(cancel);
        sp.Children.Add(row);
        return box;
    }

    void ConfirmForceJob(Guid jobId)
    {
        var protect = UserProtected();
        watcher.Closer.ConfirmForce(
            jobId,
            (p, f) => Actions.Execute(p, f, watcher.ScanBlocking, userProtected: protect),
            onAfterExecute: watcher.ScanNow);
    }

    Control ConfirmBlock()
    {
        var p = plan!;
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 6, 0, 4),
            BorderThickness = new Thickness(1), BorderBrush = stage == Stage.Done ? Look.PanelBorder : Look.Hot, Background = Look.Fg(0.04),
        };
        var sp = new StackPanel();
        box.Child = sp;
        if (stage == Stage.Done)
        {
            sp.Children.Add(Look.Text(outcome ?? "", 12, Look.Primary).With(t => t.TextWrapping = TextWrapping.Wrap));
            sp.Children.Add(Button(L.T("Tamam", "OK"), Cancel).With(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 6, -6, 0); }));
            return box;
        }
        sp.Children.Add(Look.Text(L.T("Kapatılsın mı?", "Close it?"), 12.5, Look.Primary, FontWeights.SemiBold));
        if (p.Blocked is { } why)
        {
            sp.Children.Add(Look.Text("🔒 " + why, 11.5, Look.Warn).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
            sp.Children.Add(Button(L.T("Vazgeç", "Cancel"), Cancel).With(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 6, -6, 0); }));
            return box;
        }
        var names = p.Tree.GroupBy(x => x.Image).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key);
        sp.Children.Add(Look.Text(L.T($"Kapanacak {p.Tree.Count} süreç: ", $"{p.Tree.Count} processes close: ") + string.Join(", ", names), 11, Look.Secondary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        if (watcher.Last?.Sessions.FirstOrDefault(x => x.Key == p.SessionKey)?.Agent == "antigravity")
            sp.Children.Add(Look.Text(L.T("Antigravity: IDE açık kalır, yalnız ajan motoru ve açtığı terminal/sunucular kapanır. IDE motoru büyük ihtimalle yeniden başlatır; süren ajan işi kesilir.",
                "Antigravity: the IDE stays open; only its agent engine and the terminals/servers it started close. The IDE will likely restart the engine; running agent work stops."), 11, Look.Warn)
                .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        if (planKey?.StartsWith("svc:") == true)
            sp.Children.Add(Look.Text(L.T("Paylaşılan servis: diğer ajanlar bunu kullanıyor olabilir.", "Shared service: other agents may be using it."), 11, Look.Hot)
                .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        if (p.Ports.Count > 0)
            sp.Children.Add(Look.Text(L.T($"Boşalacak port: {string.Join(", ", p.Ports)}", $"Ports freed: {string.Join(", ", p.Ports)}"), 11, Look.Secondary));
        sp.Children.Add(Look.Text(OperatingSystem.IsWindows()
            ? L.T("Önce nazik kapatma denenir (pencere kapatma ya da Ctrl+C). Kaydedilmemiş iş kaybolabilir, geri alınamaz.",
                "A gentle close comes first (window close or Ctrl+C). Unsaved work may be lost; this cannot be undone.")
            : L.T("Önce nazik kapatma denenir (SIGTERM). Kaydedilmemiş iş kaybolabilir, geri alınamaz.",
                "A gentle close comes first (SIGTERM). Unsaved work may be lost; this cannot be undone."), 11, Look.Warn)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        var row = new DockPanel { Margin = new Thickness(0, 6, -6, 0), LastChildFill = false };
        expirationText = Look.Text(TimeRemaining(p), 10.5, Look.Tertiary).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        row.Children.Add(expirationText);
        var go = Button(L.T("Kapat", "Close"), () => Run(false), Look.Hot);
        DockPanel.SetDock(go, Dock.Right);
        row.Children.Add(go);
        var cancel = Button(L.T("Vazgeç", "Cancel"), Cancel);
        DockPanel.SetDock(cancel, Dock.Right);
        row.Children.Add(cancel);
        sp.Children.Add(row);
        return box;
    }

    static string ForceName => OperatingSystem.IsWindows() ? "TerminateProcess" : "SIGKILL";

    static string TimeRemaining(ActionPlan plan)
    {
        var seconds = Math.Max(0, (int)(plan.ExpiresUtc - DateTime.UtcNow).TotalSeconds);
        return L.T($"Plan {seconds} sn geçerli", $"Valid for {seconds} s");
    }

    void Run(bool force)
    {
        var p = plan!;
        var key = planKey ?? p.Target.Id.ToString();
        var label = planLabel ?? p.Title;
        // Hand off to Watcher.Closer so closing continues in the background even if the flyout or panel closes.
        stage = Stage.None;
        plan = null;
        planKey = null;
        planLabel = null;
        var protect = UserProtected();
        watcher.Closer.StartSingle(
            p, force, key, label,
            (actionPlan, isForce) => Actions.Execute(actionPlan, isForce, watcher.ScanBlocking, userProtected: protect),
            onAfterExecute: watcher.ScanNow);
        Render();
    }

    ISet<string> UserProtected() => watcher.Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase);
}
