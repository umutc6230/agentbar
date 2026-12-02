using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AgentBar;

public sealed partial class FlyoutWindow
{
    // bulk close of idle sessions
    enum Bulk { None, Confirm, Running, Done }
    Bulk bulk;
    List<SessionView> bulkTargets = [];
    readonly HashSet<string> bulkSkip = [];
    readonly HashSet<string> bulkSeen = [];
    string? bulkOutcome;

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

    // MARK: temporary files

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
}
