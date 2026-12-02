using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AgentBar;

/// The side card next to the panel: one agent's sessions with risk tags and a close button, the leftover
/// candidates, services and ports, or details (activity, settings, about). Closing is confirmed in here,
/// never in a system dialog.
public sealed partial class FlyoutWindow : CardWindow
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

    ScrollViewer? pageScroll;
    bool expandTrees;
    double? fixedTop;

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
            var ownerView = s.Processes.FirstOrDefault(x => x.Pid == p.Pid);
            var portKey = ownerView != null ? $"port:{ownerView.Id.Pid}:{ownerView.Id.CreateTime}:{p.Port}" : $"port:{p.Pid}:{p.Port}";
            if (ownerView != null && scan.All.FirstOrDefault(x => x.Id == ownerView.Id) is { } owner)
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
}
