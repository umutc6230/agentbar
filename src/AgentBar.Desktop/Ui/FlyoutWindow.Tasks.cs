// Avalonia port of src/AgentBar/FlyoutWindow.Tasks.cs: keep both in step so every OS shows the same panel.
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
    // bulk close of idle sessions
    const string IdleBulkKey = "bulk:idle";
    enum Bulk { None, Confirm }
    Bulk bulk;
    List<SessionView> bulkTargets = [];
    readonly HashSet<string> bulkSkip = [];
    readonly HashSet<string> bulkSeen = [];

    // temporary files cleanup
    enum TempStage { None, Scanning, List, Confirm, Running, Done }
    TempStage temp;
    List<TempCandidate> tempFound = [];
    HashSet<string> tempInUse = [];
    readonly HashSet<string> tempSkip = [];
    readonly HashSet<string> expandedTempGroups = [];
    string? tempOutcome;

    // MARK: idle sessions, closed in one go

    void IdlePage(ScanResult scan, StackPanel into)
    {
        var all = bulk == Bulk.Confirm ? bulkTargets : PanelRows.BulkIdle(scan, watcher.IdleFor, watcher.HookFor);
        if (bulk == Bulk.None)
            foreach (var session in all)
                if (bulkSeen.Add(session.Key) && (!PanelRows.PreSelected(watcher.IdleFor(session.Key)) || AutoIdleTracker.IsExempt(session, watcher.Settings)))
                    bulkSkip.Add(session.Key);

        var chosen = bulk == Bulk.Confirm ? bulkTargets : all.Where(s => !bulkSkip.Contains(s.Key)).ToList();
        into.Children.Add(IdleSummaryCard(all, chosen, scan.System.TotalPhysical));
        if (outcome != null) into.Children.Add(Note(outcome, Look.Warn));

        var idleJob = watcher.Closer.FindLatestByKey(IdleBulkKey);
        if (all.Count == 0 && idleJob == null)
        {
            var empty = new Border
            {
                CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(10, 4, 10, 4),
                Background = Look.Fg(0.03), BorderBrush = Look.Fg(0.08), BorderThickness = new Thickness(1),
                Child = new StackPanel
                {
                    Children =
                    {
                        Look.Text(L.T("✓ Şu an boşta ajan oturumu yok.", "✓ No idle agent sessions right now."), 12, Look.Primary, FontWeights.SemiBold),
                        Look.Text(L.T("Bir oturum 5 dk boyunca CPU kullanmayınca (ve onay beklemiyorsa) burada görünür.",
                            "A session appears here after 5 minutes without CPU use (and not waiting for input)."), 11, Look.Secondary)
                            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 3, 0, 0); }),
                    },
                },
            };
            into.Children.Add(empty);
            return;
        }

        foreach (var s in all)
            into.Children.Add(IdleSessionCard(scan, s, bulk == Bulk.Confirm || !bulkSkip.Contains(s.Key)));

        into.Children.Add(IdleActionCard(chosen, scan.System.TotalPhysical));
    }

    Control IdleSummaryCard(List<SessionView> all, List<SessionView> chosen, long totalPhysical)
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
        var title = all.Count > 0
            ? L.T($"{all.Count} boşta oturum · {chosen.Count} seçili", $"{all.Count} idle {(all.Count == 1 ? "session" : "sessions")} · {chosen.Count} selected")
            : L.T("Boşta oturum yok", "No idle sessions");
        top.Children.Add(Look.Text(title, 12, all.Count > 0 ? Look.Warn : Look.Primary, FontWeights.SemiBold));
        if (all.Count > 0)
        {
            var ram = Look.Text(L.Bytes(PanelRows.ReclaimableBytes(all)), 11.5, Look.Secondary);
            Grid.SetColumn(ram, 1);
            top.Children.Add(ram);
        }
        sp.Children.Add(top);

        if (chosen.Count > 0 && bulk == Bulk.None && watcher.Closer.FindLatestByKey(IdleBulkKey) == null)
            sp.Children.Add(Look.Text(PanelRows.ReclaimRamLabel(PanelRows.ReclaimableBytes(chosen), totalPhysical), 11.5, Look.Accent, FontWeights.SemiBold)
                .With(t => t.Margin = new Thickness(0, 3, 0, 0)));

        var st = watcher.Settings;
        var limit = PanelRows.Age(PanelRows.BulkIdleAfter);
        var autoLine = st.AutoCloseIdle
            ? L.T($"⏱ {st.AutoCloseIdleMinutes} dk boşta kalan ajanlar geri sayımla kapatılır.",
                $"⏱ Agents idle for {st.AutoCloseIdleMinutes} min close with a countdown.")
            : L.T($"⏱ Otomatik kapatma kapalı. {limit}+ boşta olanlar aşağıda hazır seçilir.",
                $"⏱ Auto-close is off. Sessions idle {limit}+ come pre-selected below.");
        sp.Children.Add(Look.Text(autoLine, 11, st.AutoCloseIdle ? Look.Accent : Look.Tertiary)
            .With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 3, 0, 0); }));

        var actions = new WrapPanel { Margin = new Thickness(-7, 4, 0, -2) };
        if (!st.AutoCloseIdle)
            actions.Children.Add(Button(L.T($"Oto-kapatmayı aç ({st.AutoCloseIdleMinutes} dk)", $"Enable auto-close ({st.AutoCloseIdleMinutes}m)"), () =>
            {
                watcher.Settings = watcher.Settings with { AutoCloseIdle = true };
                SaveSettings();
                Render();
            }, Look.Accent));
        actions.Children.Add(Button(L.T("Ayarlar", "Settings"), OpenDetailsSettings, Look.Secondary));
        if (all.Count > 1 && bulk == Bulk.None)
        {
            var allSelected = chosen.Count == all.Count;
            actions.Children.Add(Button(allSelected ? L.T("Seçimi temizle", "Clear selection") : L.T("Tümünü seç", "Select all"), () =>
            {
                if (allSelected) foreach (var s in all) bulkSkip.Add(s.Key);
                else bulkSkip.Clear();
                Render();
            }, Look.Secondary));
        }
        sp.Children.Add(actions);
        return box;
    }

    Control IdleSessionCard(ScanResult scan, SessionView s, bool on)
    {
        var idle = watcher.IdleFor(s.Key) ?? TimeSpan.Zero;
        var exempt = AutoIdleTracker.IsExempt(s, watcher.Settings);
        var hook = watcher.HookFor(s);

        var glowOn = watcher.Settings.PixelLoadGlow;
        var load = glowOn ? LoadGlow.ForService(s, scan.System.TotalPhysical, watcher.GpuFor(s), watcher.TrendFor(s.Key), Look.Light) : default;

        var card = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 6), Margin = new Thickness(10, 3, 10, 3),
            Background = glowOn ? Look.PixelRadialBackground(load) : (on ? Look.Fg(0.055) : Look.Fg(0.025)),
            BorderBrush = glowOn ? Look.LoadBorder(load, on) : (on ? Look.Fg(0.22) : Look.Fg(0.08)),
            BorderThickness = new Thickness(1),
            Cursor = bulk == Bulk.None ? Cursors.Hand : Cursors.Arrow,
        };
        var sp = new StackPanel();
        card.Child = sp;

        // Top row: checkbox + name (+ distinct launcher) + RAM
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        top.Children.Add(Look.Text(on ? "☑" : "☐", 14, on ? Look.Hot : Look.Tertiary)
            .With(t => { t.Margin = new Thickness(0, -1, 7, 0); t.VerticalAlignment = VerticalAlignment.Center; }));

        var titleBlock = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }.Tip(s.Path);
        titleBlock.AddRun(new Run(s.Name) { FontSize = 12.5, Foreground = Look.Primary, FontWeight = FontWeights.SemiBold });
        if (s.Launcher is { } l && !string.Equals(l, s.Name, StringComparison.OrdinalIgnoreCase))
            titleBlock.AddRun(new Run($" · {l}") { FontSize = 11.5, Foreground = Look.Secondary });
        Grid.SetColumn(titleBlock, 1);
        top.Children.Add(titleBlock);

        var ram = Look.Text(L.Bytes(s.PrivateBytes), 12, Look.Primary, FontWeights.SemiBold)
            .With(t => { t.Margin = new Thickness(8, 0, 0, 0); t.VerticalAlignment = VerticalAlignment.Center; });
        Grid.SetColumn(ram, 2);
        top.Children.Add(ram);
        sp.Children.Add(top);

        // Chips: idle duration, project, ports, exempt
        var chips = new WrapPanel { Margin = new Thickness(21, 1, 0, 2) };
        chips.Children.Add(Chip(L.T($"○ Boşta · {PanelRows.Age(idle)}", $"○ Idle · {PanelRows.Age(idle)}"),
            PanelRows.PreSelected(idle) ? Severity.Warn : Severity.Info));
        if (hook?.Project is { } proj)
            chips.Children.Add(Chip("📁 " + proj, Severity.Info));
        foreach (var p in s.Ports.Where(p => p.Proto == "tcp").OrderBy(p => p.Class == AddressClass.Loopback ? 1 : 0).ThenBy(p => p.Port).Take(2))
            chips.Children.Add(Chip(p.Class == AddressClass.Loopback ? $":{p.Port}" : L.T($"⚠ :{p.Port}", $"⚠ :{p.Port}"),
                p.Class == AddressClass.Loopback ? Severity.Info : Severity.Warn));
        if (exempt)
            chips.Children.Add(Chip(L.T("🛡 Korumalı", "🛡 Protected"), Severity.Info));
        sp.Children.Add(chips);

        // Meta line
        sp.Children.Add(Look.Text(L.T(
            $"PID {s.RootPid} · {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} önce başladı · {s.Processes.Count} süreç",
            $"PID {s.RootPid} · started {PanelRows.Age(DateTime.UtcNow - s.StartedUtc)} ago · {s.Processes.Count} {(s.Processes.Count == 1 ? "proc" : "procs")}"),
            10.5, Look.Tertiary).With(t => { t.Margin = new Thickness(21, 0, 0, 0); t.TextTrimming = TextTrimming.CharacterEllipsis; }));

        if (bulk == Bulk.None)
        {
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 2, 0, -2) };
            actions.Children.Add(Button(L.T("Öne getir", "Show"), () =>
            {
                if (!Native.FocusLauncher(scan, s.Processes[0].Id)) { outcome = L.T("Bu oturumun penceresi bulunamadı.", "No window found for this session."); Render(); }
            }, Look.Accent));
            actions.Children.Add(Button(exempt ? L.T("Korumayı kaldır", "Unprotect") : L.T("Koru", "Protect"), () =>
            {
                ToggleServiceExempt(s.Name);
                if (!exempt) bulkSkip.Add(s.Key);
                Render();
            }, exempt ? Look.Accent : Look.Secondary));
            sp.Children.Add(actions);

            Avalonia.Automation.AutomationProperties.SetName(card, (on ? L.T("Seçili ", "Selected ") : L.T("Seçili değil ", "Not selected ")) + s.Name + " " + s.RootPid);
            BindAction(card, () => { if (!bulkSkip.Remove(s.Key)) bulkSkip.Add(s.Key); Render(); });
        }
        return card;
    }

    Control IdleActionCard(List<SessionView> chosen, long totalPhysical)
    {
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(10, 6, 10, 4),
            Background = Look.Fg(0.04),
            BorderBrush = bulk == Bulk.Confirm ? Look.Hot : Look.PanelBorder,
            BorderThickness = new Thickness(1),
        };
        var sp = new StackPanel();
        box.Child = sp;
        var idleJob = watcher.Closer.FindLatestByKey(IdleBulkKey);
        if (idleJob is { State: CloseJobState.Running })
        {
            var status = idleJob.CurrentItem is { } cur
                ? L.T($"Seçili oturumlar kapatılıyor ({idleJob.Completed}/{idleJob.Total}) · {cur}",
                    $"Closing selected sessions ({idleJob.Completed}/{idleJob.Total}) · {cur}")
                : L.T($"Seçili oturumlar kapatılıyor ({idleJob.Completed}/{idleJob.Total})...",
                    $"Closing selected sessions ({idleJob.Completed}/{idleJob.Total})...");
            return RunningCloseCard(status, (double)idleJob.Completed / Math.Max(1, idleJob.Total))
                .With(b => ((Border)b).Margin = new Thickness(10, 6, 10, 4));
        }
        if (idleJob is { State: CloseJobState.Done or CloseJobState.Failed })
        {
            sp.Children.Add(Look.Text(idleJob.Outcome ?? "", 11.5, Look.Primary).With(t => t.TextWrapping = TextWrapping.Wrap));
            sp.Children.Add(Button(L.T("Tamam", "OK"), () => watcher.Closer.Dismiss(idleJob.Id)).With(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 4, -6, 0); }));
            return box;
        }
        var chosenBytes = PanelRows.ReclaimableBytes(chosen);
        switch (bulk)
        {
            case Bulk.Confirm:
                var gain = PanelRows.ReclaimRamLabel(chosenBytes, totalPhysical);
                sp.Children.Add(Look.Text(L.T($"{chosen.Count} oturum ve açtıkları süreçler kapanacak · {gain}. Önce nazik kapatma denenir, zorla kapatma için ayrıca onay istenir. Kaydedilmemiş iş kaybolabilir, geri alınamaz.",
                    $"{chosen.Count} sessions and what they started will close · {gain}. Force close requires separate approval. Unsaved work may be lost; this cannot be undone."),
                    11, Look.Warn).With(t => t.TextWrapping = TextWrapping.Wrap));
                var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, -6, -2) };
                btns.Children.Add(Button(L.T("Vazgeç", "Cancel"), () => { bulk = Bulk.None; Render(); }));
                btns.Children.Add(Button(L.T($"{chosen.Count} oturumu kapat", $"Close {chosen.Count} sessions"), () => RunBulk(chosen), Look.Hot, chosen.Count > 0));
                sp.Children.Add(btns);
                break;
            default:
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var freed = L.Bytes(chosenBytes);
                row.Children.Add(Look.Text(chosen.Count > 0
                        ? L.T($"{chosen.Count} seçili · ~{freed} RAM kazanılır", $"{chosen.Count} selected · ~{freed} RAM to free")
                        : L.T("Kapatmak için oturum seç", "Select sessions to close"),
                    11.5, chosen.Count > 0 ? Look.Primary : Look.Tertiary, chosen.Count > 0 ? FontWeights.Medium : FontWeights.Normal)
                    .With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.Wrap; }));
                var closeBtn = Button(L.T("Kapat...", "Close..."), () => { bulkTargets = chosen; bulk = Bulk.Confirm; Render(); }, Look.Hot, chosen.Count > 0 && !Holding)
                    .With(b => b.Margin = new Thickness(6, 0, -6, 0));
                Grid.SetColumn(closeBtn, 1);
                row.Children.Add(closeBtn);
                sp.Children.Add(row);
                break;
        }
        return box;
    }

    void RunBulk(List<SessionView> chosen)
    {
        var list = chosen.ToList();
        bulk = Bulk.None;
        bulkTargets = [];
        bulkSkip.Clear();
        var protect = UserProtected();
        var label = L.T($"{list.Count} boşta oturum", $"{list.Count} idle sessions");
        watcher.Closer.StartBulk(IdleBulkKey, label, list.Count, progress =>
        {
            int ok = 0, failed = 0, skipped = 0;
            var why = new List<string>();
            for (var i = 0; i < list.Count; i++)
            {
                var s = list[i];
                progress(i, s.Name);
                var fresh = watcher.ScanBlocking();
                // still there and still quiet? it may have woken up or exited since the list was drawn
                var now = fresh.Sessions.FirstOrDefault(x => x.Key == s.Key);
                var root = now == null ? null : fresh.All.FirstOrDefault(p => p.Id == now.Processes[0].Id);
                if (now == null || root == null) { skipped++; why.Add(L.T("kapanmış", "already exited")); continue; }
                if (!PanelRows.BulkIdle(fresh, watcher.IdleFor, watcher.HookFor).Any(x => x.Key == s.Key)) { skipped++; why.Add(L.T("yeniden çalışıyor", "working again")); continue; }
                var p = Actions.Plan(root, $"{s.Name} PID {s.RootPid} (bulk idle)", s.Key, fresh, DateTime.UtcNow, protect);
                if (p.Blocked != null) { skipped++; why.Add(p.Blocked); continue; }
                var (r, detail) = watcher.Closer.GentleBulkItem(p, watcher.ScanBlocking, protect);
                if (r is ActionResult.Success or ActionResult.AlreadyExited) ok++; else { failed++; why.Add(detail); }
                progress(i + 1, s.Name);
            }
            return (ok, failed, skipped, why);
        }, _ => watcher.ScanNow());
        Render();
    }

    // MARK: temporary files

    void TempPage(StackPanel into)
    {
        if (!Cleanup.Supported)
        {
            into.Children.Add(Note(L.T("Geçici dosya temizliği şimdilik yalnız Windows'ta var: klasörleri geri alınabilir biçimde Geri Dönüşüm Kutusu'na taşır. Bu sistemde Çöp'e taşıma henüz eklenmedi, bu yüzden hiçbir şey taşınmaz.",
                "Temporary file cleanup is Windows-only for now: it moves folders to the Recycle Bin, where they can be restored. Moving to the Trash on this system is not built yet, so nothing is moved."), Look.Secondary));
            return;
        }
        into.Children.Add(Note(L.T("Ajanların geride bıraktığı eski geçici klasörler: Playwright/Puppeteer tarayıcı profilleri, npx önbellekleri ve Ayarlar'da eklediğin klasörler. 24 saattir değişmeyen, hiçbir çalışan sürecin kullanmadığı klasörler listelenir. Seçtiklerin Geri Dönüşüm Kutusu'na taşınır; kalıcı silme yok.",
            "Old temporary folders agents leave behind: Playwright/Puppeteer browser profiles, npx caches and folders you add in Settings. Only folders unchanged for 24 h and used by no running process are listed. The ones you pick go to the Recycle Bin; nothing is deleted permanently."), Look.Tertiary, 11));
        if (temp is TempStage.None)
        {
            into.Children.Add(Button(L.T("Tara", "Scan"), ScanTemp, Look.Accent).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(6, 2, 0, 0); }));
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
            head.Children.Add(Look.Text(all ? "☑" : chosenInGroup == 0 ? "☐" : "◩", 14, chosenInGroup > 0 ? Look.Hot : Look.Secondary).With(t => t.Margin = new Thickness(0, -1, 8, 0)));
            var name = Look.Text(L.T($"{g.Key} · {g.Count()} klasör", $"{g.Key} · {g.Count()} folders"), 12, Look.Primary, FontWeights.SemiBold);
            Grid.SetColumn(name, 1);
            head.Children.Add(name);
            var size = Look.Text(L.Bytes(g.Sum(c => c.Bytes)) + (g.Any(c => c.Truncated) ? "+" : ""), 12, Look.Primary);
            Grid.SetColumn(size, 2);
            head.Children.Add(size);
            if (temp == TempStage.List)
                head.PointerReleased += (_, _) =>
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
                        Content = Note(candidate.Path, Look.Primary, 10.5),
                        Margin = new Thickness(20, 0, 8, 0),
                    };
                    ToolTip.SetTip(check, candidate.Path);
                    check.Click += (_, _) =>
                    {
                        if (check.IsChecked == true) tempSkip.Remove(candidate.Path);
                        else tempSkip.Add(candidate.Path);
                        Render();
                    };
                    into.Children.Add(check);
                }
            var oldest = g.Min(c => c.NewestUtc);
            into.Children.Add(Look.Text(L.T($"{System.IO.Path.GetDirectoryName(g.First().Path)} · en eskisi {PanelRows.Age(DateTime.UtcNow - oldest)} önce",
                $"{System.IO.Path.GetDirectoryName(g.First().Path)} · oldest {PanelRows.Age(DateTime.UtcNow - oldest)} ago"), 10.5, Look.Tertiary)
                .With(t => { t.Margin = new Thickness(34, 0, 12, 2); t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        }

        var chosen = tempFound.Where(c => !tempSkip.Contains(c.Path)).ToList();
        var box = new StackPanel { Margin = new Thickness(12, 6, 12, 2) };
        switch (temp)
        {
            case TempStage.Running:
                box.Children.Add(Look.Text(L.T("Geri Dönüşüm Kutusu'na taşınıyor...", "Moving to the Recycle Bin..."), 12, Look.Secondary));
                break;
            case TempStage.Done:
                box.Children.Add(Look.Text(tempOutcome ?? "", 12, Look.Primary).With(t => t.TextWrapping = TextWrapping.Wrap));
                box.Children.Add(Button(L.T("Yeniden tara", "Scan again"), ScanTemp, Look.Accent).With(b => b.HorizontalAlignment = HorizontalAlignment.Right));
                break;
            case TempStage.Confirm:
                box.Children.Add(Look.Text(L.T($"{chosen.Count} klasör ({L.Bytes(chosen.Sum(c => c.Bytes))}) Geri Dönüşüm Kutusu'na taşınacak. Her biri taşınmadan hemen önce yeniden kontrol edilir; oradan geri alabilirsin.",
                    $"{chosen.Count} folders ({L.Bytes(chosen.Sum(c => c.Bytes))}) go to the Recycle Bin. Each is checked again right before; you can restore them from there."), 11.5, Look.Warn)
                    .With(t => t.TextWrapping = TextWrapping.Wrap));
                var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, -6, 0) };
                btns.Children.Add(Button(L.T("Vazgeç", "Cancel"), () => { temp = TempStage.List; Render(); }));
                btns.Children.Add(Button(L.T("Taşı", "Move"), () => RunTemp(chosen), Look.Hot, chosen.Count > 0));
                box.Children.Add(btns);
                break;
            default:
                box.Children.Add(Button(L.T($"Seçili {chosen.Count} klasörü temizle...", $"Clean {chosen.Count} selected..."), () => { temp = TempStage.Confirm; Render(); },
                    Look.Hot, chosen.Count > 0).With(b => { b.HorizontalAlignment = HorizontalAlignment.Right; b.Margin = new Thickness(0, 0, -6, 0); }));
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
        }).ContinueWith(t => Dispatcher.UIThread.Invoke(() =>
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
        }).ContinueWith(t => Dispatcher.UIThread.Invoke(() =>
        {
            var (ok, freed, why) = t.IsFaulted ? (0, 0L, [t.Exception?.GetBaseException().Message ?? ""]) : t.Result;
            tempOutcome = L.T($"✓ {ok} klasör Geri Dönüşüm Kutusu'na taşındı ({L.Bytes(freed)})", $"✓ {ok} folders moved to the Recycle Bin ({L.Bytes(freed)})")
                + (why.Count > 0 ? "\n" + string.Join("\n", why.GroupBy(w => w).Select(g => $"{g.Count()} × {g.Key}")) : "");
            tempFound = tempFound.Where(c => System.IO.Directory.Exists(c.Path)).ToList();
            temp = TempStage.Done;
            Render();
        }));
    }
}
