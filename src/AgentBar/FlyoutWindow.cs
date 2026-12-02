using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentBar;

/// The side card next to the panel: one agent's sessions with risk tags and a close button, the leftover
/// candidates, services and ports, or details (activity, settings, about). Closing is confirmed in here,
/// never in a system dialog.
public sealed class FlyoutWindow : CardWindow
{
    public enum Page { Agent, Residues, Services, Details, Idle, Temp }

    enum Stage { None, Confirm, Running, NeedsForce, ConfirmForce, Done }

    readonly Watcher watcher;
    readonly PanelWindow panel;
    readonly DispatcherTimer countdown;
    Page page;
    string? agent;
    readonly HashSet<string> trees = [];

    ActionPlan? plan;
    TextBlock? expirationText;
    string? planKey;   // the session key or residue PID the plan belongs to
    Stage stage;
    string? outcome;
    bool confirmPurge;

    // AI (optional): settings state and per-session explanations
    readonly Ai ai = new();
    List<ModelInfo> aiModels = [];
    string aiSearch = "";
    bool aiFreeOnly = true;
    string? aiNote;
    bool aiConfirmDelete;
    readonly Dictionary<string, string> aiAnswers = [];
    readonly HashSet<string> aiBusy = [];

    // bulk close of idle sessions
    enum Bulk { None, Confirm, Running, Done }
    Bulk bulk;
    List<SessionView> bulkTargets = [];
    ScrollViewer? pageScroll;
    bool expandTrees;
    double? fixedTop;
    readonly HashSet<string> bulkSkip = [];
    readonly HashSet<string> bulkSeen = [];
    string? bulkOutcome;

    public FlyoutWindow(Watcher watcher, PanelWindow panel) : base(318, "AgentBar details")
    {
        this.watcher = watcher;
        this.panel = panel;
        countdown = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) =>
        {
            if (plan != null && stage is Stage.Confirm or Stage.ConfirmForce && plan.Expired(DateTime.UtcNow)) { stage = Stage.None; plan = null; planKey = null; Render(); }
            if (plan is { } current && expirationText != null && stage is (Stage.Confirm or Stage.ConfirmForce))
                expirationText.Text = TimeRemaining(current);
        }, Dispatcher);
        watcher.Changed += () => { if (IsVisible && page is not Page.Details and not Page.Temp && !Holding && !IsKeyboardFocusWithin) Render(); };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Cancel(); e.Handled = true; } };
    }

    /// True while a confirmation is waiting: the panel must stay open.
    public bool Holding => IsVisible && (stage is Stage.Confirm or Stage.ConfirmForce or Stage.Running or Stage.NeedsForce || bulk is Bulk.Confirm or Bulk.Running
        || temp is TempStage.Confirm or TempStage.Running or TempStage.Scanning);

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
        outcome = null;
        confirmPurge = false;
        bulk = Bulk.None;
        bulkSkip.Clear();
        bulkOutcome = null;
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
        Hide();
    }

    void Cancel()
    {
        if (stage == Stage.Running || bulk == Bulk.Running || temp == TempStage.Running) return;
        if (bulk == Bulk.Confirm) bulk = Bulk.None;
        if (temp == TempStage.Confirm) temp = TempStage.List;
        confirmPurge = aiConfirmDelete = false;
        stage = Stage.None;
        plan = null;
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
        var offset = pageScroll?.VerticalOffset ?? 0;
        Paint(Body());
        pageScroll?.ScrollToVerticalOffset(offset);
        if (IsVisible) PlaceBeside();
    }

    FrameworkElement Body()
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
            _ => L.T("Ayrıntılar", "Details"),
        };
        var head = new Grid { Margin = new Thickness(12, 8, 8, 7) };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(Theme.Text(title, 13, Theme.Primary, FontWeights.SemiBold).With(t => t.VerticalAlignment = VerticalAlignment.Center));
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
                default: DetailsPage(content); break;
            }
        }
        if (page == Page.Details) DetailsTabs(col);
        pageScroll = new ScrollViewer
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false,
            MaxHeight = Math.Max(60, panel.CurrentWorkArea.Height - 140),
            Height = page == Page.Details ? Math.Clamp(panel.CurrentWorkArea.Height - 140, 60, 460) : double.NaN,
        };
        Theme.StyleScrolling(pageScroll);
        col.Children.Add(pageScroll);
        return col;
    }

    static TextBlock Note(string text, Brush? fg = null, double size = 11.5) =>
        Theme.Text(text, size, fg ?? Theme.Secondary).With(t => { t.Margin = new Thickness(12, 4, 12, 4); t.TextWrapping = TextWrapping.Wrap; });

    // MARK: agent sessions

    void AgentPage(ScanResult scan, StackPanel into)
    {
        var sessions = scan.Sessions.Where(s => s.Agent == agent && s.Kind == AgentKind.Agent).OrderByDescending(s => s.PrivateBytes).ToList();
        if (sessions.Count == 0) { into.Children.Add(Note(L.T("Bu ajandan açık oturum kalmadı.", "No sessions of this agent are left."))); return; }
        for (var i = 0; i < sessions.Count; i++)
        {
            if (i > 0) into.Children.Add(Hairline().With(h => h.Margin = new Thickness(12, 4, 12, 4)));
            into.Children.Add(SessionBlock(scan, sessions[i]));
        }
    }

    FrameworkElement SessionBlock(ScanResult scan, SessionView s)
    {
        var sp = new StackPanel { Margin = new Thickness(12, 4, 10, 2) };
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var name = Theme.Text(s.Launcher is { } l ? $"{s.Name} · {l}" : s.Name, 12.5, Theme.Primary, FontWeights.SemiBold)
            .With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = s.Path; });
        top.Children.Add(name);
        var ram = Theme.Text(L.Bytes(s.PrivateBytes), 12, Theme.Primary);
        Grid.SetColumn(ram, 1);
        top.Children.Add(ram);
        sp.Children.Add(top);
        sp.Children.Add(Theme.Text(L.T($"PID {s.RootPid} · {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} önce başladı · {s.Processes.Count} süreç · CPU {PanelRows.Cpu(s.Cpu)}",
            $"PID {s.RootPid} · started {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} ago · {s.Processes.Count} processes · CPU {PanelRows.Cpu(s.Cpu)}"), 11, Theme.Secondary)
            .With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));
        var tags = new WrapPanel();
        foreach (var (text, sev) in PanelRows.Tags(s, watcher.IdleFor(s.Key), watcher.HookFor(s), watcher.SameProject(s), watcher.GpuFor(s))) tags.Children.Add(Chip(text, sev));
        sp.Children.Add(tags);

        if (planKey == s.Key && stage != Stage.None) { sp.Children.Add(ConfirmBlock()); return sp; }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-7, 3, 0, 0) };
        var open = trees.Contains(s.Key);
        buttons.Children.Add(Button(open ? L.T("Ağacı gizle", "Hide tree") : L.T("Süreç ağacı", "Process tree"), () =>
        {
            if (!trees.Remove(s.Key)) trees.Add(s.Key);
            Render();
        }, Theme.Accent));
        var root = scan.All.FirstOrDefault(p => p.Id == s.Processes[0].Id);
        if (AiKey.ApiKey != null && watcher.Settings.AiModel is { } model)
            buttons.Children.Add(Button(aiBusy.Contains(s.Key) ? L.T("AI düşünüyor...", "AI thinking...") : L.T("AI ile açıkla", "Explain with AI"), () =>
            {
                if (!aiBusy.Add(s.Key)) return;
                var summary = Ai.Summary(s, watcher.IdleFor(s.Key), PanelRows.Tags(s, watcher.IdleFor(s.Key), watcher.HookFor(s), watcher.SameProject(s), watcher.GpuFor(s)));
                Render();
                ai.Explain(AiKey.ApiKey!, model, summary).ContinueWith(t => Dispatcher.Invoke(() =>
                {
                    var r = t.Result;
                    aiAnswers[s.Key] = r.Ok
                        ? r.Text + (r.Truncated ? L.T("\n(yanıt kesildi)", "\n(answer cut off)") : "")
                            + $"\n{r.Seconds:0.0} sn" + (r.Cost is { } c ? $" · ${c:0.####}" : "")
                        : "⚠ " + r.Text;
                    aiBusy.Remove(s.Key);
                    Render();
                }));
            }, Theme.Accent, !aiBusy.Contains(s.Key)));
        buttons.Children.Add(Button(L.T("Öne getir", "Show"), () =>
        {
            if (!Native.FocusLauncher(scan, s.Processes[0].Id)) { outcome = L.T("Bu oturumun penceresi bulunamadı.", "No window found for this session."); Render(); }
        }, Theme.Accent));
        buttons.Children.Add(Button(L.T("Oturumu kapat...", "Close session..."), () =>
        {
            if (root == null) return;
            StartPlan(Actions.Plan(root, $"{s.Name} PID {s.RootPid}", s.Key, scan, DateTime.UtcNow, UserProtected()), s.Key);
        }, Theme.Hot, root != null && !Holding));
        sp.Children.Add(buttons);
        if (aiAnswers.TryGetValue(s.Key, out var answer))
            sp.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 5, 8, 6), Margin = new Thickness(0, 2, 0, 4),
                Background = Theme.Fg(0.05), BorderBrush = Theme.Accent, BorderThickness = new Thickness(1, 0, 0, 0),
                Child = new StackPanel
                {
                    Children =
                    {
                        Theme.Text(L.T("AI önerisi (yalnız bilgi; bir şey yapmaz)", "AI suggestion (information only; does nothing)"), 10, Theme.Accent, FontWeights.SemiBold),
                        Theme.Text(answer, 11, Theme.Primary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 0); }),
                    },
                },
            });
        if (open) sp.Children.Add(TreeBlock(s));
        return sp;
    }

    FrameworkElement TreeBlock(SessionView s)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 2, 0, 4) };
        foreach (var (p, depth) in PanelRows.Tree(s.Processes).Take(expandTrees ? int.MaxValue : 14))
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(46) });
            var prefix = depth == 0 ? "" : new string(' ', (depth - 1) * 3) + "└ ";
            var t = Theme.Text(prefix + p.Image, 11, Theme.Secondary).With(x => { x.TextTrimming = TextTrimming.CharacterEllipsis; x.ToolTip = $"PID {p.Pid}"; });
            if (p.Shared) t.Inlines.Add(new System.Windows.Documents.Run(L.T("  paylaşılan", "  shared")) { Foreground = Theme.Warn });
            if (p.Elevated) t.Inlines.Add(new System.Windows.Documents.Run(L.T("  yönetici", "  admin")) { Foreground = Theme.Warn });
            if (p.Encoded) t.Inlines.Add(new System.Windows.Documents.Run(L.T("  kodlanmış komut", "  encoded command")) { Foreground = Theme.Warn });
            g.Children.Add(t);
            var c = Theme.Text(PanelRows.Cpu(p.Cpu), 11, Theme.Tertiary).With(x => x.HorizontalAlignment = HorizontalAlignment.Right);
            Grid.SetColumn(c, 1);
            g.Children.Add(c);
            var r = Theme.Text(L.Bytes(p.PrivateBytes), 11, Theme.Tertiary).With(x => x.HorizontalAlignment = HorizontalAlignment.Right);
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
            "Processes that outlived their agent session. Being a candidate does not mean they are unneeded."), Theme.Tertiary, 11));
        foreach (var r in list)
        {
            var key = $"residue:{r.Proc.Pid}:{r.Proc.CreateTime}";
            var sp = new StackPanel { Margin = new Thickness(12, 6, 10, 2) };
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(Theme.Text($"{r.Proc.Image} · PID {r.Proc.Pid}", 12.5, Theme.Primary, FontWeights.SemiBold));
            var ram = Theme.Text(L.Bytes(r.Proc.PrivateBytes), 12, Theme.Primary);
            Grid.SetColumn(ram, 1);
            top.Children.Add(ram);
            sp.Children.Add(top);
            sp.Children.Add(Theme.Text(L.T($"{r.SessionName} oturumu {PanelRows.Age(DateTime.UtcNow - r.RootExitedUtc)} önce kapandı",
                $"{r.SessionName} session ended {PanelRows.Age(DateTime.UtcNow - r.RootExitedUtc)} ago"), 11, Theme.Secondary));
            var tags = new WrapPanel();
            tags.Children.Add(Chip(L.T($"ilişki {r.Level} ({r.Score})", $"relation {r.Level} ({r.Score})"), r.Score >= 70 ? Severity.Warn : Severity.Info));
            foreach (var why in r.Reasons) tags.Children.Add(Chip(why, Severity.Info));
            sp.Children.Add(tags);
            if (planKey == key && stage != Stage.None) sp.Children.Add(ConfirmBlock());
            else
            {
                var b = Button(L.T("Kapat...", "Close..."), () =>
                    StartPlan(Actions.Plan(r.Proc, $"{r.Proc.Image} PID {r.Proc.Pid}", null, scan, DateTime.UtcNow, UserProtected()), key), Theme.Hot, !Holding);
                b.Margin = new Thickness(-7, 3, 0, 0);
                b.HorizontalAlignment = HorizontalAlignment.Left;
                sp.Children.Add(b);
            }
            into.Children.Add(sp);
        }
    }

    // MARK: confirmation

    void StartPlan(ActionPlan p, string key)
    {
        plan = p;
        planKey = key;
        stage = Stage.Confirm;
        outcome = null;
        Render();
    }

    FrameworkElement ConfirmBlock()
    {
        var p = plan!;
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 6, 0, 4),
            BorderThickness = new Thickness(1), BorderBrush = stage == Stage.Done ? Theme.PanelBorder : Theme.Hot, Background = Theme.Fg(0.04),
        };
        var sp = new StackPanel();
        box.Child = sp;
        if (stage == Stage.Done)
        {
            sp.Children.Add(Theme.Text(outcome ?? "", 12, Theme.Primary).With(t => t.TextWrapping = TextWrapping.Wrap));
            sp.Children.Add(Button(L.T("Tamam", "OK"), Cancel).With(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 6, -6, 0); }));
            return box;
        }
        if (stage == Stage.Running)
        {
            sp.Children.Add(Theme.Text(L.T("Kapatılıyor, en çok 5 sn...", "Closing, up to 5 s..."), 12, Theme.Secondary));
            return box;
        }
        var force = stage is Stage.NeedsForce or Stage.ConfirmForce;
        sp.Children.Add(Theme.Text(force ? L.T("Nazik kapatma işe yaramadı", "The gentle close did not work") : L.T("Kapatılsın mı?", "Close it?"),
            12.5, Theme.Primary, FontWeights.SemiBold));
        if (p.Blocked is { } why)
        {
            sp.Children.Add(Theme.Text("🔒 " + why, 11.5, Theme.Warn).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
            sp.Children.Add(Button(L.T("Vazgeç", "Cancel"), Cancel).With(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 6, -6, 0); }));
            return box;
        }
        var names = p.Tree.GroupBy(x => x.Image).Select(g => g.Count() > 1 ? $"{g.Key} ×{g.Count()}" : g.Key);
        sp.Children.Add(Theme.Text(L.T($"Kapanacak {p.Tree.Count} süreç: ", $"{p.Tree.Count} processes close: ") + string.Join(", ", names), 11, Theme.Secondary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        if (watcher.Last?.Sessions.FirstOrDefault(x => x.Key == p.SessionKey)?.Agent == "antigravity")
            sp.Children.Add(Theme.Text(L.T("Antigravity: IDE açık kalır, yalnız ajan motoru ve açtığı terminal/sunucular kapanır. IDE motoru büyük ihtimalle yeniden başlatır; süren ajan işi kesilir.",
                "Antigravity: the IDE stays open; only its agent engine and the terminals/servers it started close. The IDE will likely restart the engine; running agent work stops."), 11, Theme.Warn)
                .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        if (planKey?.StartsWith("svc:") == true)
            sp.Children.Add(Theme.Text(L.T("Paylaşılan servis: diğer ajanlar bunu kullanıyor olabilir.", "Shared service: other agents may be using it."), 11, Theme.Hot)
                .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        if (p.Ports.Count > 0)
            sp.Children.Add(Theme.Text(L.T($"Boşalacak port: {string.Join(", ", p.Ports)}", $"Ports freed: {string.Join(", ", p.Ports)}"), 11, Theme.Secondary));
        sp.Children.Add(Theme.Text(force
                ? L.T("Zorla kapatma (TerminateProcess) süreci anında bitirir. Kaydedilmemiş iş kaybolur, geri alınamaz.",
                    "Force close (TerminateProcess) ends it at once. Unsaved work is lost; this cannot be undone.")
                : L.T("Önce nazik kapatma denenir (pencere kapatma ya da Ctrl+C). Kaydedilmemiş iş kaybolabilir, geri alınamaz.",
                    "A gentle close comes first (window close or Ctrl+C). Unsaved work may be lost; this cannot be undone."),
            11, Theme.Warn).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
        var row = new DockPanel { Margin = new Thickness(0, 6, -6, 0), LastChildFill = false };
        expirationText = Theme.Text(TimeRemaining(p), 10.5, Theme.Tertiary).With(t => t.VerticalAlignment = VerticalAlignment.Center);
        row.Children.Add(expirationText);
        var go = Button(force ? L.T("Zorla kapat", "Force close") : L.T("Kapat", "Close"), () => Run(force), Theme.Hot);
        DockPanel.SetDock(go, Dock.Right);
        row.Children.Add(go);
        var cancel = Button(L.T("Vazgeç", "Cancel"), Cancel);
        DockPanel.SetDock(cancel, Dock.Right);
        row.Children.Add(cancel);
        sp.Children.Add(row);
        if (stage == Stage.NeedsForce) stage = Stage.ConfirmForce;
        return box;
    }

    static string TimeRemaining(ActionPlan plan)
    {
        var seconds = Math.Max(0, (int)(plan.ExpiresUtc - DateTime.UtcNow).TotalSeconds);
        return L.T($"Plan {seconds} sn geçerli", $"Valid for {seconds} s");
    }

    void Run(bool force)
    {
        var p = plan!;
        stage = Stage.Running;
        Render();
        var protect = watcher.Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase);
        Task.Run(() => Actions.Execute(p, force, watcher.ScanBlocking, userProtected: protect)).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            var (result, detail) = t.IsFaulted ? (ActionResult.Failed, t.Exception?.GetBaseException().Message ?? "") : t.Result;
            if (result == ActionResult.NeedsForce)
            {
                // a fresh window for the second confirmation
                plan = p with { ExpiresUtc = DateTime.UtcNow + ActionPlan.Ttl };
                stage = Stage.NeedsForce;
            }
            else
            {
                stage = Stage.Done;
                outcome = result switch
                {
                    ActionResult.Success => "✓ " + detail,
                    ActionResult.AlreadyExited => "✓ " + detail,
                    _ => "⚠ " + detail,
                };
            }
            watcher.ScanNow();
            Render();
        }));
    }

    ISet<string> UserProtected() => watcher.Settings.ProtectedImages.ToHashSet(StringComparer.OrdinalIgnoreCase);

    // MARK: services and ports

    void ServicePage(ScanResult scan, StackPanel into)
    {
        foreach (var s in scan.Sessions.Where(s => s.Kind == AgentKind.Service))
        {
            var sp = new StackPanel { Margin = new Thickness(12, 4, 10, 4) };
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(Theme.Text(s.Name, 12.5, Theme.Primary, FontWeights.SemiBold));
            var ram = Theme.Text(L.Bytes(s.PrivateBytes), 12, Theme.Primary);
            Grid.SetColumn(ram, 1);
            top.Children.Add(ram);
            sp.Children.Add(top);
            if (watcher.GpuFor(s) is { } g && (g.Util >= 1 || g.Vram > 0))
                sp.Children.Add(Theme.Text($"GPU %{g.Util:F0} · VRAM {L.Bytes(g.Vram)}", 11, Theme.Primary));
            sp.Children.Add(Theme.Text(L.T($"PID {s.RootPid} · {s.Processes.Count} süreç · paylaşılan servis, kalıntı sayılmaz",
                $"PID {s.RootPid} · {s.Processes.Count} processes · shared service, never a leftover"), 11, Theme.Secondary).With(t => t.TextWrapping = TextWrapping.Wrap));
            var key = "svc:" + s.Key;
            if (planKey == key && stage != Stage.None) sp.Children.Add(ConfirmBlock());
            else if (scan.All.FirstOrDefault(p => p.Id == s.Processes[0].Id) is { } root)
                sp.Children.Add(Button(L.T("Servisi kapat...", "Close service..."),
                    () => StartPlan(Actions.Plan(root, $"{s.Name} PID {s.RootPid}", s.Key, scan, DateTime.UtcNow, UserProtected()), key),
                    Theme.Hot, !Holding).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, 2, 0, 0); }));
            into.Children.Add(sp);
        }
        var ports = scan.Sessions.SelectMany(s => s.Ports.Where(p => p.Proto == "tcp").Select(p => (s, p))).OrderBy(x => x.p.Port).ToList();
        into.Children.Add(Hairline().With(h => h.Margin = new Thickness(0, 4, 0, 4)));
        into.Children.Add(Caps(L.T("Dinleyen portlar", "Listening ports")).With(t => t.Margin = new Thickness(12, 2, 12, 4)));
        if (ports.Count == 0) into.Children.Add(Note(L.T("Ajan ya da servise ait dinleyen port yok.", "No listening ports of agents or services.")));
        foreach (var (s, p) in ports)
        {
            var g = new Grid { Margin = new Thickness(12, 1, 12, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(Theme.Text($":{p.Port}", 12, Theme.Primary, FontWeights.Medium));
            var portKey = $"port:{p.Pid}:{p.Port}";
            if (scan.All.FirstOrDefault(x => x.Pid == p.Pid) is { } owner)
            {
                var close = Button(L.T("Süreci kapat…", "Close process…"), () =>
                    StartPlan(Actions.Plan(owner, $":{p.Port} {owner.Image} PID {owner.Pid}", s.Key, scan, DateTime.UtcNow, UserProtected()), portKey),
                    Theme.Hot, !Holding);
                close.ToolTip = L.T("Portu tutan süreci (ve altındakileri) kapatır.", "Closes the process holding the port (and what it started).");
                Grid.SetColumn(close, 3);
                g.Children.Add(close);
            }
            var o = Theme.Text($"{s.Name} · {p.Pid}", 11, Theme.Secondary).With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.VerticalAlignment = VerticalAlignment.Center; });
            Grid.SetColumn(o, 1);
            g.Children.Add(o);
            var loop = p.Class == AddressClass.Loopback;
            var c = Theme.Text(loop ? L.T("yalnız bu makine", "local only") : L.T("⚠ ağa açık", "⚠ network"), 11, loop ? Theme.Tertiary : Theme.Warn)
                .With(t => t.VerticalAlignment = VerticalAlignment.Center);
            if (!loop) c.ToolTip = L.T("Tüm arayüzlerde ya da bir ağ adresinde dinliyor. Firewall durumu bilinmiyor; internete açık olduğu anlamına gelmez.",
                "Listening on all interfaces or a network address. Firewall state unknown; not necessarily reachable from the internet.");
            Grid.SetColumn(c, 2);
            g.Children.Add(c);
            into.Children.Add(g);
            if (planKey == portKey && stage != Stage.None) into.Children.Add(ConfirmBlock().With(b => b.Margin = new Thickness(12, 2, 12, 4)));
        }
    }

    // MARK: idle sessions, closed in one go

    void IdlePage(ScanResult scan, StackPanel into)
    {
        var all = bulk == Bulk.Confirm ? bulkTargets : PanelRows.BulkIdle(scan, watcher.IdleFor, watcher.HookFor);
        if (bulk == Bulk.None)
            foreach (var session in all)
                if (bulkSeen.Add(session.Key) && !PanelRows.PreSelected(watcher.IdleFor(session.Key)))
                    bulkSkip.Add(session.Key);
        var limit = PanelRows.Age(PanelRows.BulkIdleAfter);
        into.Children.Add(Note(L.T($"Tüm ajanlarda 5 dk'dan uzun süredir CPU kullanmayan oturumlar. {limit}'dan uzun boşta olanlar işaretli gelir; kalmasını istediklerinin işaretini kaldır.",
            $"Sessions of every agent with no CPU use for 5+ minutes. Those idle for over {limit} come ticked; untick the ones to keep."), Theme.Tertiary, 11));
        if (all.Count == 0 && bulk != Bulk.Done)
        {
            into.Children.Add(Note(L.T("Şu an boşta oturum yok. Bir oturum 5 dk CPU kullanmayınca burada görünür (AgentBar o süre boyunca açık olmalı).",
                "No idle sessions right now. A session shows up here after 5 minutes without CPU use (while AgentBar runs).")));
            return;
        }
        foreach (var s in all)
        {
            var on = bulk == Bulk.Confirm || !bulkSkip.Contains(s.Key);
            var idle = watcher.IdleFor(s.Key) ?? TimeSpan.Zero;
            var row = new Grid { Margin = new Thickness(12, 3, 12, 3), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.Children.Add(Theme.Text(on ? "☑" : "☐", 14, on ? Theme.Hot : Theme.Secondary).With(t => t.Margin = new Thickness(0, -1, 8, 0)));
            var text = new StackPanel();
            text.Children.Add(Theme.Text(s.Launcher is { } l ? $"{s.Name} · {l}" : s.Name, 12, Theme.Primary, FontWeights.SemiBold));
            text.Children.Add(Theme.Text(L.T($"PID {s.RootPid} · {PanelRows.Age(idle)} boşta · {s.Processes.Count} süreç",
                $"PID {s.RootPid} · idle {PanelRows.Age(idle)} · {s.Processes.Count} processes"), 11, Theme.Secondary));
            Grid.SetColumn(text, 1);
            row.Children.Add(text);
            var ram = Theme.Text(L.Bytes(s.PrivateBytes), 12, Theme.Primary);
            Grid.SetColumn(ram, 2);
            row.Children.Add(ram);
            System.Windows.Automation.AutomationProperties.SetName(row, (on ? L.T("Seçili ", "Selected ") : L.T("Seçili değil ", "Not selected ")) + s.Name + " " + s.RootPid);
            var selectable = new Border { Child = row, Background = Brushes.Transparent };
            if (bulk == Bulk.None)
                BindAction(selectable, () => { if (!bulkSkip.Remove(s.Key)) bulkSkip.Add(s.Key); Render(); });
            into.Children.Add(selectable);
        }
        var chosen = bulk == Bulk.Confirm ? bulkTargets : all.Where(s => !bulkSkip.Contains(s.Key)).ToList();
        var box = new StackPanel { Margin = new Thickness(12, 6, 12, 2) };
        switch (bulk)
        {
            case Bulk.Running:
                box.Children.Add(Theme.Text(L.T("Kapatılıyor...", "Closing..."), 12, Theme.Secondary));
                break;
            case Bulk.Done:
                box.Children.Add(Theme.Text(bulkOutcome ?? "", 12, Theme.Primary).With(t => t.TextWrapping = TextWrapping.Wrap));
                box.Children.Add(Button(L.T("Tamam", "OK"), () => { bulk = Bulk.None; Render(); }).With(b => b.HorizontalAlignment = HorizontalAlignment.Right));
                break;
            case Bulk.Confirm:
                var size = L.Bytes(chosen.Sum(s => s.PrivateBytes));
                box.Children.Add(Theme.Text(L.T($"{chosen.Count} oturum ve açtıkları süreçler kapanacak ({size}). Önce nazik kapatma denenir, kapanmayan zorla kapatılır. Kaydedilmemiş iş kaybolabilir, geri alınamaz.",
                    $"{chosen.Count} sessions and what they started will close ({size}). Gentle first, then forced. Unsaved work may be lost; this cannot be undone."),
                    11.5, Theme.Warn).With(t => t.TextWrapping = TextWrapping.Wrap));
                var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, -6, 0) };
                btns.Children.Add(Button(L.T("Vazgeç", "Cancel"), () => { bulk = Bulk.None; Render(); }));
                btns.Children.Add(Button(L.T($"{chosen.Count} oturumu kapat", $"Close {chosen.Count} sessions"), () => RunBulk(chosen), Theme.Hot, chosen.Count > 0));
                box.Children.Add(btns);
                break;
            default:
                box.Children.Add(Button(L.T($"Seçili {chosen.Count} oturumu kapat...", $"Close {chosen.Count} selected..."), () => { bulkTargets = chosen; bulk = Bulk.Confirm; Render(); }, Theme.Hot, chosen.Count > 0 && !Holding)
                    .With(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 0, -6, 0); }));
                break;
        }
        into.Children.Add(box);
    }

    void RunBulk(List<SessionView> chosen)
    {
        bulk = Bulk.Running;
        Render();
        var protect = UserProtected();
        Task.Run(() =>
        {
            int ok = 0, failed = 0, skipped = 0;
            var why = new List<string>();
            foreach (var s in chosen)
            {
                var fresh = watcher.ScanBlocking();
                // still there and still quiet? it may have woken up or exited since the list was drawn
                var now = fresh.Sessions.FirstOrDefault(x => x.Key == s.Key);
                var root = now == null ? null : fresh.All.FirstOrDefault(p => p.Id == now.Processes[0].Id);
                if (now == null || root == null) { skipped++; why.Add(L.T("kapanmış", "already exited")); continue; }
                if (!PanelRows.BulkIdle(fresh, watcher.IdleFor, watcher.HookFor).Any(x => x.Key == s.Key)) { skipped++; why.Add(L.T("yeniden çalışıyor", "working again")); continue; }
                var plan = Actions.Plan(root, $"{s.Name} PID {s.RootPid} (bulk idle)", s.Key, fresh, DateTime.UtcNow, protect);
                if (plan.Blocked != null) { skipped++; why.Add(plan.Blocked); continue; }
                var (r, _) = Actions.Execute(plan, false, watcher.ScanBlocking, userProtected: protect);
                if (r == ActionResult.NeedsForce)
                    (r, _) = Actions.Execute(plan with { ExpiresUtc = DateTime.UtcNow + ActionPlan.Ttl }, true, watcher.ScanBlocking, userProtected: protect);
                if (r is ActionResult.Success or ActionResult.AlreadyExited) ok++; else { failed++; why.Add(r.ToString()); }
            }
            return (ok, failed, skipped, why);
        }).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            var (ok, failed, skipped, why) = t.IsFaulted ? (0, chosen.Count, 0, [t.Exception?.GetBaseException().Message ?? ""]) : t.Result;
            bulkOutcome = L.T(
                $"✓ {ok} kapandı" + (failed > 0 ? $" · ⚠ {failed} kapanmadı" : "") + (skipped > 0 ? $" · {skipped} atlandı" : ""),
                $"✓ {ok} closed" + (failed > 0 ? $" · ⚠ {failed} failed" : "") + (skipped > 0 ? $" · {skipped} skipped" : ""))
                + (why.Count > 0 ? "\n" + string.Join("\n", why.GroupBy(w => w).Select(g => $"{g.Count()} × {g.Key}")) : "");
            bulk = Bulk.Done;
            bulkSkip.Clear();
            watcher.ScanNow();
            Render();
        }));
    }

    // MARK: AI settings

    void AiSection(StackPanel into)
    {
        into.Children.Add(Caps(L.T("AI açıklaması (isteğe bağlı)", "AI explanation (optional)")).With(t => t.Margin = new Thickness(12, 2, 12, 2)));
        into.Children.Add(Note(L.T("OpenRouter ile bir oturumu açıklatır. Gönderilen yalnız ajan adı, durum, süreç adları, port numaraları ve etiketler; komut satırı, dosya yolu, proje adı gönderilmez. Veri toplamayan sağlayıcılar istenir. Anahtar bu bilgisayarda şifreli (DPAPI) saklanır.",
            "Explains a session through OpenRouter. Only the agent name, state, process names, port numbers and tags are sent; never command lines, paths or project names. Providers that keep data are excluded. The key is stored encrypted for this Windows user (DPAPI)."), Theme.Tertiary, 10.5));

        var key = AiKey.ApiKey;
        var keyRow = new DockPanel { Margin = new Thickness(12, 2, 6, 2), LastChildFill = true };
        if (key != null)
        {
            if (!aiConfirmDelete && !AiKey.FromEnvironment)
                keyRow.Children.Add(Button(L.T("Sil...", "Delete..."), () => { aiConfirmDelete = true; Render(); }, Theme.Accent).With(b => DockPanel.SetDock(b, Dock.Right)));
            else if (aiConfirmDelete)
            {
                var yes = Button(L.T("Sil", "Delete"), () => { AiKey.Delete(); aiConfirmDelete = false; aiNote = L.T("Anahtar silindi.", "Key deleted."); Render(); }, Theme.Hot);
                var no = Button(L.T("Vazgeç", "Cancel"), () => { aiConfirmDelete = false; Render(); });
                DockPanel.SetDock(yes, Dock.Right);
                DockPanel.SetDock(no, Dock.Right);
                keyRow.Children.Add(yes);
                keyRow.Children.Add(no);
            }
            keyRow.Children.Add(Theme.Text(L.T("Anahtar: ", "Key: ") + AiKey.Mask(key) + (AiKey.FromEnvironment ? L.T(" (ortam değişkeninden)", " (from environment)") : ""), 11.5, Theme.Primary)
                .With(t => t.VerticalAlignment = VerticalAlignment.Center));
            into.Children.Add(keyRow);
        }
        else
        {
            var box = new PasswordBox { Margin = new Thickness(12, 2, 6, 2), FontSize = 11.5, Background = Theme.Fg(0.06), Foreground = Theme.Primary, BorderBrush = Theme.PanelBorder, Padding = new Thickness(4, 2, 4, 2) };
            box.PreviewMouseDown += (_, _) => { Native.Activate(this); box.Focus(); };
            var save = Button(L.T("Doğrula ve kaydet", "Check and save"), () =>
            {
                var k = box.Password.Trim().Trim('"', '\'');
                if (k.Length < 10) { aiNote = L.T("Anahtar çok kısa.", "Key too short."); Render(); return; }
                aiNote = L.T("Doğrulanıyor...", "Checking...");
                Render();
                ai.Validate(k).ContinueWith(t => Dispatcher.Invoke(() =>
                {
                    if (t.Result is { } err) aiNote = "⚠ " + err;
                    else
                    {
                        try { AiKey.Save(k); aiNote = L.T("Anahtar doğrulandı ve kaydedildi.", "Key checked and saved."); }
                        catch (Exception e) { aiNote = L.T("Kaydedilemedi: ", "Could not save: ") + e.Message; }
                    }
                    Render();
                }));
            }, Theme.Accent);
            DockPanel.SetDock(save, Dock.Right);
            keyRow.Children.Add(save);
            keyRow.Children.Add(Theme.Text(L.T("OpenRouter anahtarı:", "OpenRouter key:"), 11.5, Theme.Secondary).With(t => t.VerticalAlignment = VerticalAlignment.Center));
            into.Children.Add(keyRow);
            into.Children.Add(box);
        }

        // model picker: search, free only, a few matches, the chosen one
        var chosen = watcher.Settings.AiModel;
        into.Children.Add(Theme.Text(L.T("Model: ", "Model: ") + (chosen ?? L.T("seçilmedi", "none")), 11.5, chosen == null ? Theme.Secondary : Theme.Primary, FontWeights.SemiBold)
            .With(t => { t.Margin = new Thickness(12, 4, 12, 1); t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 6, 0) };
        tools.Children.Add(Button(aiModels.Count == 0 ? L.T("Modelleri getir", "Load models") : L.T("Yenile", "Refresh"), () =>
        {
            aiNote = L.T("Model listesi alınıyor...", "Loading models...");
            Render();
            var refresh = aiModels.Count > 0;
            ai.Models(refresh).ContinueWith(t => Dispatcher.Invoke(() =>
            {
                var (models, at, warning) = t.Result;
                aiModels = models;
                aiNote = warning ?? (at is { } a ? L.T($"{models.Count} model · güncelleme {PanelRows.Age(DateTime.UtcNow - a)} önce", $"{models.Count} models · updated {PanelRows.Age(DateTime.UtcNow - a)} ago") : null);
                Render();
            }));
        }, Theme.Accent));
        tools.Children.Add(Theme.Text(L.T("  yalnız ücretsiz", "  free only"), 11, Theme.Secondary).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        tools.Children.Add(PanelWindow.Switch(aiFreeOnly, on => { aiFreeOnly = on; Render(); }));
        into.Children.Add(tools);
        if (aiModels.Count > 0)
        {
            // live search: refills only the list, so the box keeps focus while typing
            var search = new TextBox
            {
                Text = aiSearch, Margin = new Thickness(12, 2, 12, 2), FontSize = 11.5, Background = Theme.Fg(0.06),
                Foreground = Theme.Primary, BorderBrush = Theme.PanelBorder, Padding = new Thickness(4, 2, 4, 2),
            };
            System.Windows.Automation.AutomationProperties.SetName(search, L.T("Model ara", "Search models"));
            search.PreviewMouseDown += (_, _) => { Native.Activate(this); search.Focus(); };
            var count = Theme.Text("", 10.5, Theme.Tertiary).With(t => t.Margin = new Thickness(12, 0, 12, 2));
            var list = new StackPanel();
            void Fill()
            {
                list.Children.Clear();
                var matches = aiModels.Where(m => (!aiFreeOnly || m.Free)
                        && (aiSearch.Length == 0 || m.Id.Contains(aiSearch, StringComparison.OrdinalIgnoreCase) || m.Name.Contains(aiSearch, StringComparison.OrdinalIgnoreCase)))
                    .OrderByDescending(m => m.Id == chosen).ThenByDescending(m => m.Free).ThenByDescending(m => m.Context).ToList();
                count.Text = L.T($"{aiModels.Count} modelden {matches.Count} tanesi gösteriliyor", $"Showing {matches.Count} of {aiModels.Count} models");
                foreach (var m in matches)
                {
                    var line = new DockPanel { LastChildFill = true };
                    var meta = Theme.Text($"{m.Context / 1000}K · {m.PriceText}", 10.5, Theme.Tertiary).With(t => t.VerticalAlignment = VerticalAlignment.Center);
                    DockPanel.SetDock(meta, Dock.Right);
                    line.Children.Add(meta);
                    line.Children.Add(Theme.Text(m.Name, 11.5, m.Id == chosen ? Theme.Accent : Theme.Primary, m.Id == chosen ? FontWeights.SemiBold : FontWeights.Normal)
                        .With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = m.Id; }));
                    list.Children.Add(Row(line, () =>
                    {
                        watcher.Settings = watcher.Settings with { AiModel = m.Id };
                        try { watcher.Settings.Save(); } catch (Exception) { }
                        Render();
                    }, chevron: false));
                }
                if (matches.Count == 0) list.Children.Add(Note(L.T("Eşleşen model yok.", "No matching model.")));
            }
            search.TextChanged += (_, _) => { aiSearch = search.Text; Fill(); };
            Fill();
            into.Children.Add(Note(L.T("Model ara", "Search models")));
            into.Children.Add(search);
            into.Children.Add(count);
            // the whole list, in its own scroll area with a visible bar (the wheel works too)
            var scroll = new ScrollViewer
            {
                Content = list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 6, 2),
            };
            scroll.PreviewMouseWheel += (_, e) =>
            {
                scroll.ScrollToVerticalOffset(scroll.VerticalOffset - e.Delta / 3.0);
                e.Handled = true;   // keep the outer card from taking the wheel
            };
            Theme.StyleScrolling(scroll);
            into.Children.Add(scroll);
        }
        if (key != null && chosen != null)
            into.Children.Add(Button(L.T("Test et", "Test"), () =>
            {
                aiNote = L.T("Deneniyor...", "Testing...");
                Render();
                ai.Explain(key, chosen, """{"agent":"Test","kind":"Agent","idle_minutes":45,"memory_mb":900,"processes":["node.exe x2"],"listening_ports":["5173 (Loopback)"],"tags":["Idle 45 min"]}""")
                    .ContinueWith(t => Dispatcher.Invoke(() =>
                    {
                        var r = t.Result;
                        aiNote = r.Ok
                            ? L.T($"✓ Çalışıyor · {r.Seconds:0.0} sn · {r.TokensIn}/{r.TokensOut} token", $"✓ Works · {r.Seconds:0.0} s · {r.TokensIn}/{r.TokensOut} tokens")
                                + (r.Cost is { } c ? $" · ${c:0.####}" : "") + (r.Truncated ? L.T(" · yanıt kesildi", " · cut off") : "")
                            : "⚠ " + r.Text;
                        Render();
                    }));
            }, Theme.Accent).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(6, 2, 0, 0); }));
        if (aiNote != null) into.Children.Add(Note(aiNote, Theme.Tertiary, 11));
    }

    // MARK: temporary files

    enum TempStage { None, Scanning, List, Confirm, Running, Done }
    TempStage temp;
    List<TempCandidate> tempFound = [];
    HashSet<string> tempInUse = [];
    readonly HashSet<string> tempSkip = [];
    readonly HashSet<string> expandedTempGroups = [];
    string? tempOutcome;

    void TempPage(StackPanel into)
    {
        into.Children.Add(Note(L.T("Ajanların geride bıraktığı eski geçici klasörler: Playwright/Puppeteer tarayıcı profilleri, npx önbellekleri ve Ayarlar'da eklediğin klasörler. 24 saattir değişmeyen, hiçbir çalışan sürecin kullanmadığı klasörler listelenir. Seçtiklerin Geri Dönüşüm Kutusu'na taşınır; kalıcı silme yok.",
            "Old temporary folders agents leave behind: Playwright/Puppeteer browser profiles, npx caches and folders you add in Settings. Only folders unchanged for 24 h and used by no running process are listed. The ones you pick go to the Recycle Bin; nothing is deleted permanently."), Theme.Tertiary, 11));
        if (temp is TempStage.None)
        {
            into.Children.Add(Button(L.T("Tara", "Scan"), ScanTemp, Theme.Accent).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(6, 2, 0, 0); }));
            return;
        }
        if (temp is TempStage.Scanning) { into.Children.Add(Note(L.T("Taranıyor...", "Scanning..."))); return; }
        if (tempFound.Count == 0 && temp != TempStage.Done) { into.Children.Add(Note(L.T("Temizlenecek eski geçici klasör yok.", "No old temporary folders to clean."))); return; }

        foreach (var g in tempFound.GroupBy(c => c.Rule))
        {
            var chosenInGroup = g.Count(c => !tempSkip.Contains(c.Path));
            var all = chosenInGroup == g.Count();
            var head = new Grid { Margin = new Thickness(12, 5, 12, 1), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(Theme.Text(all ? "☑" : chosenInGroup == 0 ? "☐" : "◩", 14, chosenInGroup > 0 ? Theme.Hot : Theme.Secondary).With(t => t.Margin = new Thickness(0, -1, 8, 0)));
            var name = Theme.Text(L.T($"{g.Key} · {g.Count()} klasör", $"{g.Key} · {g.Count()} folders"), 12, Theme.Primary, FontWeights.SemiBold);
            Grid.SetColumn(name, 1);
            head.Children.Add(name);
            var size = Theme.Text(L.Bytes(g.Sum(c => c.Bytes)) + (g.Any(c => c.Truncated) ? "+" : ""), 12, Theme.Primary);
            Grid.SetColumn(size, 2);
            head.Children.Add(size);
            if (temp == TempStage.List)
                head.MouseLeftButtonUp += (_, _) =>
                {
                    foreach (var c in g) { if (all) tempSkip.Add(c.Path); else tempSkip.Remove(c.Path); }
                    Render();
                };
            into.Children.Add(head);
            var expanded = expandedTempGroups.Contains(g.Key);
            into.Children.Add(Button(expanded ? L.T("Klasörleri gizle", "Hide folders") : L.T("Klasörleri göster", "Show folders"), () =>
            {
                if (!expandedTempGroups.Remove(g.Key)) expandedTempGroups.Add(g.Key);
                Render();
            }));
            if (expanded)
                foreach (var candidate in g)
                {
                    var check = new CheckBox
                    {
                        IsChecked = !tempSkip.Contains(candidate.Path), IsEnabled = temp == TempStage.List,
                        Content = Note(candidate.Path, Theme.Primary, 10.5), ToolTip = candidate.Path,
                        Margin = new Thickness(20, 0, 8, 0),
                    };
                    check.Click += (_, _) =>
                    {
                        if (check.IsChecked == true) tempSkip.Remove(candidate.Path);
                        else tempSkip.Add(candidate.Path);
                        Render();
                    };
                    into.Children.Add(check);
                }
            var oldest = g.Min(c => c.NewestUtc);
            into.Children.Add(Theme.Text(L.T($"{System.IO.Path.GetDirectoryName(g.First().Path)} · en eskisi {PanelRows.Age(DateTime.UtcNow - oldest)} önce",
                $"{System.IO.Path.GetDirectoryName(g.First().Path)} · oldest {PanelRows.Age(DateTime.UtcNow - oldest)} ago"), 10.5, Theme.Tertiary)
                .With(t => { t.Margin = new Thickness(34, 0, 12, 2); t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        }

        var chosen = tempFound.Where(c => !tempSkip.Contains(c.Path)).ToList();
        var box = new StackPanel { Margin = new Thickness(12, 6, 12, 2) };
        switch (temp)
        {
            case TempStage.Running:
                box.Children.Add(Theme.Text(L.T("Geri Dönüşüm Kutusu'na taşınıyor...", "Moving to the Recycle Bin..."), 12, Theme.Secondary));
                break;
            case TempStage.Done:
                box.Children.Add(Theme.Text(tempOutcome ?? "", 12, Theme.Primary).With(t => t.TextWrapping = TextWrapping.Wrap));
                box.Children.Add(Button(L.T("Yeniden tara", "Scan again"), ScanTemp, Theme.Accent).With(b => b.HorizontalAlignment = HorizontalAlignment.Right));
                break;
            case TempStage.Confirm:
                box.Children.Add(Theme.Text(L.T($"{chosen.Count} klasör ({L.Bytes(chosen.Sum(c => c.Bytes))}) Geri Dönüşüm Kutusu'na taşınacak. Her biri taşınmadan hemen önce yeniden kontrol edilir; oradan geri alabilirsin.",
                    $"{chosen.Count} folders ({L.Bytes(chosen.Sum(c => c.Bytes))}) go to the Recycle Bin. Each is checked again right before; you can restore them from there."), 11.5, Theme.Warn)
                    .With(t => t.TextWrapping = TextWrapping.Wrap));
                var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, -6, 0) };
                btns.Children.Add(Button(L.T("Vazgeç", "Cancel"), () => { temp = TempStage.List; Render(); }));
                btns.Children.Add(Button(L.T("Taşı", "Move"), () => RunTemp(chosen), Theme.Hot, chosen.Count > 0));
                box.Children.Add(btns);
                break;
            default:
                box.Children.Add(Button(L.T($"Seçili {chosen.Count} klasörü temizle...", $"Clean {chosen.Count} selected..."), () => { temp = TempStage.Confirm; Render(); },
                    Theme.Hot, chosen.Count > 0).With(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 0, -6, 0); }));
                break;
        }
        into.Children.Add(box);
    }

    void ScanTemp()
    {
        temp = TempStage.Scanning;
        tempSkip.Clear();
        Render();
        var scan = watcher.Last;
        var folders = watcher.Settings.TempFolders ?? [];
        Task.Run(() =>
        {
            var inUse = Cleanup.PathsInUse(scan?.All ?? Processes.Snapshot());
            var found = Cleanup.Find([.. Cleanup.BuiltinRules(), .. Cleanup.UserRules(folders)], inUse, DateTime.UtcNow);
            return (inUse, found);
        }).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            (tempInUse, tempFound) = t.IsFaulted ? ([], []) : t.Result;
            temp = TempStage.List;
            Render();
        }));
    }

    void RunTemp(List<TempCandidate> chosen)
    {
        temp = TempStage.Running;
        Render();
        Task.Run(() =>
        {
            // processes may have started since the scan: look again before moving anything
            var inUse = Cleanup.PathsInUse(Processes.Snapshot());
            int ok = 0;
            long freed = 0;
            var why = new List<string>();
            foreach (var c in chosen)
            {
                if (Cleanup.Recycle(c, inUse) is { } err) why.Add(err);
                else { ok++; freed += c.Bytes; }
            }
            return (ok, freed, why);
        }).ContinueWith(t => Dispatcher.Invoke(() =>
        {
            var (ok, freed, why) = t.IsFaulted ? (0, 0L, [t.Exception?.GetBaseException().Message ?? ""]) : t.Result;
            tempOutcome = L.T($"✓ {ok} klasör Geri Dönüşüm Kutusu'na taşındı ({L.Bytes(freed)})", $"✓ {ok} folders moved to the Recycle Bin ({L.Bytes(freed)})")
                + (why.Count > 0 ? "\n" + string.Join("\n", why.GroupBy(w => w).Select(g => $"{g.Count()} × {g.Key}")) : "");
            tempFound = tempFound.Where(c => System.IO.Directory.Exists(c.Path)).ToList();
            temp = TempStage.Done;
            Render();
        }));
    }

    // MARK: details

    /// A text box in a never-activated window: activates it while editing, saves when focus leaves.
    TextBox EditBox(string text, Action<string> save)
    {
        var box = new TextBox
        {
            Text = text, Margin = new Thickness(12, 0, 12, 2), FontSize = 11.5,
            Background = Theme.Fg(0.06), Foreground = Theme.Primary, BorderBrush = Theme.PanelBorder, Padding = new Thickness(4, 2, 4, 2),
        };
        box.PreviewMouseDown += (_, _) => { Native.Activate(this); box.Focus(); };
        box.LostKeyboardFocus += (_, _) =>
        {
            save(box.Text);
            SaveSettings();
        };
        return box;
    }

    bool SaveSettings()
    {
        try { watcher.Settings.Save(); return true; }
        catch (Exception ex)
        {
            outcome = L.T("Ayarlar diske yazılamadı: ", "Could not save settings: ") + ex.Message;
            Dispatcher.BeginInvoke(() => { if (IsVisible && detailsTab == DetailsTab.Settings) Render(); });
            return false;
        }
    }

    enum DetailsTab { Activity, Settings, Hooks, Ai, About }
    DetailsTab detailsTab;
    bool restoreTabFocus;

    /// Short tabs instead of one long page: every part is one click away, nothing hides below the screen edge.
    void DetailsTabs(StackPanel into)
    {
        var bar = new WrapPanel { Margin = new Thickness(8, 2, 8, 6) };
        foreach (var (tab, title) in new[]
                 {
                     (DetailsTab.Activity, L.T("Etkinlik", "Activity")), (DetailsTab.Settings, L.T("Ayarlar", "Settings")),
                     (DetailsTab.Hooks, L.T("Hook'lar", "Hooks")), (DetailsTab.Ai, "AI"), (DetailsTab.About, L.T("Hakkında", "About")),
                 })
        {
            var selected = tab == detailsTab;
            var b = new Border
            {
                CornerRadius = new CornerRadius(6), Padding = new Thickness(8, 3, 8, 3), Margin = new Thickness(0, 0, 4, 2), Cursor = Cursors.Hand,
                Background = selected ? Theme.Accent : Theme.Fg(0.07),
                Child = Theme.Text(title, 11.5, selected ? Brushes.White : Theme.Primary, selected ? FontWeights.SemiBold : FontWeights.Normal),
            };
            System.Windows.Automation.AutomationProperties.SetName(b, title);
            if (selected && restoreTabFocus)
                b.Loaded += (_, _) => b.Focus();
            BindAction(b, () =>
            {
                detailsTab = tab;
                outcome = null;
                pageScroll = null;
                restoreTabFocus = true;
                Render();
                restoreTabFocus = false;
            });
            bar.Children.Add(b);
        }
        into.Children.Add(bar);
    }

    FrameworkElement PreferenceRow(string title, string? preference, (string? Value, string Label)[] options,
        Func<Settings, string?, Settings> change)
    {
        var section = new StackPanel { Margin = new Thickness(12, 2, 12, 6) };
        section.Children.Add(Theme.Text(title, 11.5, Theme.Primary));
        var choices = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        var preferred = options.Any(option => option.Value == preference) ? preference : null;
        foreach (var (value, label) in options)
        {
            var option = new RadioButton
            {
                Content = label, IsChecked = value == preferred, Foreground = Theme.Primary, GroupName = title,
                Margin = new Thickness(0, 2, 10, 2), FontSize = 11.5,
            };
            option.PreviewMouseDown += (_, _) => Native.Activate(this);
            option.Checked += (_, _) =>
            {
                var previous = watcher.Settings;
                watcher.Settings = change(previous, value);
                outcome = null;
                if (SaveSettings())
                    Dispatcher.BeginInvoke(watcher.ApplyAppearance);
                else
                    watcher.Settings = previous;
            };
            choices.Children.Add(option);
        }
        section.Children.Add(choices);
        return section;
    }

    void DetailsPage(StackPanel into)
    {
        if (detailsTab == DetailsTab.Activity)
        {
        into.Children.Add(Caps(L.T("Son 12 işlem", "Last 12 actions")).With(t => t.Margin = new Thickness(12, 4, 12, 4)));
        var log = Audit.Read().Where(e => e.Result != "started").OrderByDescending(e => e.AtUtc).Take(12).ToList();
        if (log.Count == 0) into.Children.Add(Note(L.T("Henüz müdahale yok.", "No actions yet.")));
        foreach (var e in log)
            into.Children.Add(Theme.Text($"{e.AtUtc.ToLocalTime():dd.MM HH:mm}  {e.Image} {e.Pid}  {(e.Result == "Success" ? L.T("Başarılı", "Success") : e.Result)}", 11, e.Result == "Success" ? Theme.Secondary : Theme.Warn)
                .With(t => { t.Margin = new Thickness(12, 1, 12, 1); t.ToolTip = e.Detail; t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        var acts = new WrapPanel { Margin = new Thickness(6, 4, 6, 0) };
        acts.Children.Add(Button(L.T("Geçici dosyalar...", "Temporary files..."), () => Open(Page.Temp, null), Theme.Accent));
        acts.Children.Add(Button(L.T("JSON aktar", "Export JSON"), () => { outcome = Export.Write(watcher, json: true); Render(); }, Theme.Accent));
        acts.Children.Add(Button(L.T("CSV aktar", "Export CSV"), () => { outcome = Export.Write(watcher, json: false); Render(); }, Theme.Accent));
        acts.Children.Add(Button(L.T("Kayıt klasörü", "Log folder"), () =>
        {
            System.IO.Directory.CreateDirectory(AppData.Dir);
            Process.Start(new ProcessStartInfo("explorer.exe", AppData.Dir) { UseShellExecute = true });
        }, Theme.Accent));
        if (!confirmPurge)
            acts.Children.Add(Button(L.T("Geçmişi sil...", "Clear history..."), () => { confirmPurge = true; Render(); }, Theme.Accent));
        else
        {
            acts.Children.Add(Theme.Text(L.T("Tüm etkinlik silinsin mi?", "Delete all activity?"), 11.5, Theme.Warn).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(6, 0, 4, 0); }));
            acts.Children.Add(Button(L.T("Vazgeç", "Cancel"), () => { confirmPurge = false; Render(); }));
            acts.Children.Add(Button(L.T("Sil", "Delete"), () =>
            {
                var n = Audit.Prune(DateTime.UtcNow, TimeSpan.Zero);
                confirmPurge = false;
                outcome = L.T($"{n} kayıt silindi.", $"{n} entries deleted.");
                Render();
            }, Theme.Hot));
        }
        into.Children.Add(acts);
        if (outcome != null && page == Page.Details) into.Children.Add(Note(outcome, Theme.Tertiary, 11));

        }
        if (detailsTab == DetailsTab.Settings)
        {
        into.Children.Add(Caps(L.T("Ayarlar", "Settings")).With(t => t.Margin = new Thickness(12, 2, 12, 4)));
        var automatic = L.T("Otomatik (Windows)", "Automatic (Windows)");
        into.Children.Add(PreferenceRow(L.T("Arayüz dili", "Display language"), watcher.Settings.Language,
            [(null, automatic), ("tr", "Türkçe"), ("en", "English")],
            (settings, value) => settings with { Language = value }));
        into.Children.Add(PreferenceRow(L.T("Tema", "Theme"), watcher.Settings.Appearance,
            [(null, automatic), ("light", L.T("Açık", "Light")), ("dark", L.T("Koyu", "Dark"))],
            (settings, value) => settings with { Appearance = value }));
        var notify = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 2, 12, 2) };
        notify.Children.Add(Theme.Text(L.T("Kalıntı bildirimleri", "Leftover notifications"), 11.5, Theme.Primary));
        notify.Children.Add(PanelWindow.Switch(watcher.Settings.Notifications, on =>
        {
            watcher.Settings = watcher.Settings with { Notifications = on };
            SaveSettings();
            Render();
        }));
        into.Children.Add(notify);

        var autoIdleRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6, 12, 2) };
        autoIdleRow.Children.Add(Theme.Text(L.T("Boştakileri geri sayımla kapat", "Auto-close idle (countdown)"), 11.5, Theme.Primary));
        autoIdleRow.Children.Add(PanelWindow.Switch(watcher.Settings.AutoCloseIdle, on =>
        {
            watcher.Settings = watcher.Settings with { AutoCloseIdle = on };
            SaveSettings();
            Render();
        }));
        into.Children.Add(autoIdleRow);
        into.Children.Add(Note(L.T("Eşiği geçen boşta oturumlar için geri sayımlı bildirim çıkar; İptal demezsen nazikçe kapatır.",
            "Shows a countdown notice for idle sessions; closes gently unless you click Cancel."), Theme.Tertiary, 10.5));

        if (watcher.Settings.AutoCloseIdle)
        {
            var autoSvcRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 4, 12, 2) };
            autoSvcRow.Children.Add(Theme.Text(L.T("Boştaki servisleri de dahil et", "Include idle services"), 11.5, Theme.Primary));
            autoSvcRow.Children.Add(PanelWindow.Switch(watcher.Settings.AutoCloseServices, on =>
            {
                watcher.Settings = watcher.Settings with { AutoCloseServices = on };
                SaveSettings();
                Render();
            }));
            into.Children.Add(autoSvcRow);

            into.Children.Add(Theme.Text(L.T("Boşta eşiği (dk) / Geri sayım (sn) (ör. 45 / 60):", "Idle threshold (min) / Countdown (sec) (e.g. 45 / 60):"), 11, Theme.Secondary)
                .With(t => { t.Margin = new Thickness(12, 4, 12, 2); t.TextWrapping = TextWrapping.Wrap; }));
            into.Children.Add(EditBox($"{watcher.Settings.AutoCloseIdleMinutes} / {watcher.Settings.AutoCloseCountdownSeconds}", text =>
            {
                var parts = text.Split(['/', ',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                var mins = parts.Length > 0 && int.TryParse(parts[0], out var m) ? Math.Clamp(m, 5, 1440) : watcher.Settings.AutoCloseIdleMinutes;
                var secs = parts.Length > 1 && int.TryParse(parts[1], out var s) ? Math.Clamp(s, 10, 300) : watcher.Settings.AutoCloseCountdownSeconds;
                watcher.Settings = watcher.Settings with { AutoCloseIdleMinutes = mins, AutoCloseCountdownSeconds = secs };
            }));
        }

        into.Children.Add(Theme.Text(L.T("Dokunulmayacaklar (ajan, servis veya imaj, virgülle; ör. Ollama, Claude Code):", "Never auto-close (agent, service or image, comma separated; e.g. Ollama, Claude Code):"), 11, Theme.Secondary)
            .With(t => { t.Margin = new Thickness(12, 6, 12, 2); t.TextWrapping = TextWrapping.Wrap; }));
        into.Children.Add(EditBox(string.Join(", ", watcher.Settings.AutoCloseExempt ?? []), text =>
            watcher.Settings = watcher.Settings with { AutoCloseExempt = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList() }));
        into.Children.Add(Theme.Text(L.T("Ek korunan süreçler (virgülle):", "Also protect these images (comma separated):"), 11, Theme.Secondary)
            .With(t => t.Margin = new Thickness(12, 6, 12, 2)));
        var box = new TextBox
        {
            Text = string.Join(", ", watcher.Settings.ProtectedImages), Margin = new Thickness(12, 0, 12, 2), FontSize = 11.5,
            Background = Theme.Fg(0.06), Foreground = Theme.Primary, BorderBrush = Theme.PanelBorder, Padding = new Thickness(4, 2, 4, 2),
        };
        // a never-activated window cannot take typing: let this one box activate it while editing
        box.PreviewMouseDown += (_, _) => { Native.Activate(this); box.Focus(); };
        box.LostKeyboardFocus += (_, _) =>
        {
            var list = box.Text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            watcher.Settings = watcher.Settings with { ProtectedImages = list };
            SaveSettings();
        };
        into.Children.Add(box);

        into.Children.Add(Theme.Text(L.T("Kendi ajanların (imaj=Ad, virgülle; ör. aider.exe=Aider):", "Your own agents (image=Name, comma separated; e.g. aider.exe=Aider):"), 11, Theme.Secondary)
            .With(t => { t.Margin = new Thickness(12, 6, 12, 2); t.TextWrapping = TextWrapping.Wrap; }));
        into.Children.Add(EditBox(string.Join(", ", watcher.Settings.CustomAgents ?? []), text =>
            watcher.Settings = watcher.Settings with { CustomAgents = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList() }));

        into.Children.Add(Theme.Text(L.T("Geçici dosya temizliğine eklenecek klasörler (virgülle; ör. C:\\tmp\\agent-runs):", "Extra folders for temporary-file cleanup (comma separated):"), 11, Theme.Secondary)
            .With(t => { t.Margin = new Thickness(12, 6, 12, 2); t.TextWrapping = TextWrapping.Wrap; }));
        into.Children.Add(EditBox(string.Join(", ", watcher.Settings.TempFolders ?? []), text =>
            watcher.Settings = watcher.Settings with { TempFolders = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList() }));

        var wsl = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6, 12, 2) };
        wsl.Children.Add(Theme.Text(L.T("WSL içindeki ajanları göster", "Show agents inside WSL"), 11.5, Theme.Primary));
        wsl.Children.Add(PanelWindow.Switch(watcher.Settings.Wsl, on =>
        {
            watcher.Settings = watcher.Settings with { Wsl = on };
            SaveSettings();
            watcher.ScanNow();
            Render();
        }));
        into.Children.Add(wsl);
        into.Children.Add(Note(L.T("Yalnız çalışan WSL dağıtımları taranır. İşlem salt okunurdur.", "Only running WSL distributions are scanned. The scan is read-only."), Theme.Tertiary, 10.5));
        var monitors = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6, 12, 2) };
        monitors.Children.Add(Theme.Text(L.T("Tüm monitörlerde göster", "Show on every monitor"), 11.5, Theme.Primary));
        monitors.Children.Add(PanelWindow.Switch(watcher.Settings.AllMonitors, on =>
        {
            watcher.Settings = watcher.Settings with { AllMonitors = on };
            SaveSettings();
            Screens.Apply();
            Render();
        }));
        into.Children.Add(monitors);
        var awake = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6, 12, 2) };
        awake.Children.Add(Theme.Text(L.T("Ajan çalışırken uykuya geçme", "Stay awake while an agent works"), 11.5, Theme.Primary));
        awake.Children.Add(PanelWindow.Switch(watcher.Settings.KeepAwake, on =>
        {
            watcher.Settings = watcher.Settings with { KeepAwake = on };
            SaveSettings();
            watcher.ScanNow();
            Render();
        }));
        into.Children.Add(awake);
        if (outcome != null) into.Children.Add(Note(outcome, Theme.Warn));
        into.Children.Add(Note(L.T("Yalnız bir ajan çalışırken (CPU kullanırken) uyku engellenir; ekran kapanabilir. İş bitince ya da AgentBar kapanınca serbest bırakılır.",
            "Sleep is blocked only while an agent works (uses CPU); the display may still turn off. Released when work stops or AgentBar quits."), Theme.Tertiary, 10.5));


        }
        if (detailsTab == DetailsTab.Hooks)
        {
        into.Children.Add(Caps(L.T("Ajan hook'ları", "Agent hooks")).With(t => t.Margin = new Thickness(12, 2, 12, 2)));
        into.Children.Add(Note(L.T("Kurulursa ajan onay beklediğinde haber verir ve proje klasörünü gösterir. Ayar dosyası yedeklenir (.agentbar.bak), mevcut hook'ların korunur. Her araç çağrısında çalışmaz.",
            "Tells you when an agent waits for you and shows its project folder. The settings file is backed up (.agentbar.bak); your hooks stay. Never runs on every tool call."), Theme.Secondary, 11));
        foreach (var t in HookInstaller.Targets)
        {
            var row = new DockPanel { Margin = new Thickness(12, 1, 6, 1), LastChildFill = true };
            var on = HookInstaller.Installed(t.Path);
            var exists = System.IO.File.Exists(t.Path) || System.IO.Directory.Exists(System.IO.Path.GetDirectoryName(t.Path));
            var btn = on
                ? Button(L.T("Kaldır", "Remove"), () => { outcome = HookInstaller.Uninstall(t); Render(); }, Theme.Accent)
                : Button(L.T("Kur", "Install"), () => { outcome = HookInstaller.Install(t, Environment.ProcessPath ?? "AgentBar.exe"); Render(); }, Theme.Accent, exists);
            DockPanel.SetDock(btn, Dock.Right);
            row.Children.Add(btn);
            row.Children.Add(Theme.Text(t.Name + "  " + (on ? L.T("· kurulu", "· installed") : exists ? L.T("· kurulabilir", "· available") : L.T("· araç bulunamadı", "· tool not found")), 11.5,
                on ? Theme.Primary : Theme.Secondary).With(x => x.VerticalAlignment = VerticalAlignment.Center));
            into.Children.Add(row);
        }
        if (outcome != null && page == Page.Details) into.Children.Add(Note(outcome, Theme.Tertiary, 11));

        }
        if (detailsTab == DetailsTab.Ai) AiSection(into);
        if (detailsTab == DetailsTab.About)
        {
        into.Children.Add(Caps(L.T("Hakkında", "About")).With(t => t.Margin = new Thickness(12, 2, 12, 2)));
        into.Children.Add(Note($"AgentBar {Program.Version} · Apache-2.0", Theme.Secondary, 11));
        into.Children.Add(Note(L.T("Ürün sahibi: Umut Çelik", "Product Owner: Umut Çelik"), Theme.Primary, 11.5));
        var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 6, 0) };
        links.Children.Add(Button("X @umutc6230", () => Theme.Open("https://x.com/umutc6230"), Theme.Accent));
        links.Children.Add(Button("GitHub umutc6230", () => Theme.Open("https://github.com/umutc6230"), Theme.Accent));
        into.Children.Add(links);
        into.Children.Add(Note(L.T("Süreçler yerel olarak taranır. Telemetri gönderilmez. İsteğe bağlı AI özelliği OpenRouter kullanır ve API anahtarını ortamdan veya yerel kasadan okuyabilir. Aktarılan oturum alanları AI sekmesinde listelenir.",
            "Process scans run locally. No telemetry is sent. Optional AI uses OpenRouter and can read its API key from the environment or local vault. See the AI tab for the session fields sent."), Theme.Tertiary, 10.5));
        }
    }
}
