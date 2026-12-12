// Avalonia port of src/AgentBar/FlyoutWindow.Memory.cs: keep both in step so every OS shows the same panel.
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
using System.IO;

namespace AgentBar.Desktop;

public sealed partial class FlyoutWindow
{
    enum MemoryFilter { All, Closable, NonAgent, History }

    MemoryFilter memFilter;
    readonly HashSet<string> memExpanded = new(StringComparer.OrdinalIgnoreCase);
    string? memConfirmImage;
    List<ProcInfo> memConfirmProcs = [];

    static string MemoryGroupKey(string image) => "memgrp:" + image.ToLowerInvariant();
    static string MemoryProcKey(ProcId id) => $"mem:{id.Pid}:{id.CreateTime}";

    static string DisplayAppName(string image) =>
        image.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && image.Length > 4
            ? image[..^4]
            : image;

    void MemoryTabs(ScanResult? scan, StackPanel into)
    {
        var all = scan == null ? [] : PanelRows.MemoryHogs(scan, UserProtected());
        var closableCount = all.Count(g => !g.Protected);
        var nonAgentCount = all.Count(g => g.OwnerKind == null);

        var bar = new WrapPanel { Margin = new Thickness(10, 4, 10, 6) };
        foreach (var (tab, title) in new[]
                 {
                     (MemoryFilter.All, L.T($"Tümü ({all.Count})", $"All ({all.Count})")),
                     (MemoryFilter.Closable, L.T($"Kapatılabilir ({closableCount})", $"Closable ({closableCount})")),
                     (MemoryFilter.History, L.T("Geçmiş ve projeler", "History & projects")),
                     (MemoryFilter.NonAgent, L.T($"Ajan dışı ({nonAgentCount})", $"Non-agent ({nonAgentCount})")),
                 })
        {
            var selected = tab == memFilter;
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
                memFilter = tab;
                pageScroll = null;
                Render();
            });
            bar.Children.Add(b);
        }
        into.Children.Add(bar);
    }

    void MemoryPage(ScanResult scan, StackPanel into)
    {
        if (memFilter == MemoryFilter.History)
        {
            var h = watcher.History;
            var charts = new StackPanel();
            if (h.Cpu.Length < 2) charts.Children.Add(Note(L.T("Örnekler toplanıyor…", "Collecting samples…")));
            else
            {
                charts.Children.Add(Look.Text($"RAM   {L.Bytes(h.Ram.Last())}   ·   {L.Bytes(h.Ram.Min())} – {L.Bytes(h.Ram.Max())}", 11, Look.Primary));
                charts.Children.Add(Look.Sparkline(h.Ram, Look.Accent, 214, 34));
                charts.Children.Add(Look.Text($"CPU   {h.Cpu.Last()/10d:0.0}%   ·   {h.Cpu.Min()/10d:0.0} – {h.Cpu.Max()/10d:0.0}%", 11, Look.Primary));
                charts.Children.Add(Look.Sparkline(h.Cpu, Look.Warn, 214, 34));
            }
            into.Children.Add(SectionCard(L.T("Sistem", "System") + $" · {h.Window:mm\\:ss}", charts));
            foreach (var project in ResourceHistory.Projects(scan, watcher.HookFor))
            {
                var name = project.Folder.Length == 0 ? L.T("Proje bilinmiyor", "Unknown project") : project.Folder;
                var usage = new StackPanel();
                usage.Children.Add(Note(name));
                var cpu = project.Cpu is double value ? $"{value:0.0}%" : "—";
                usage.Children.Add(Look.Text($"{L.Bytes(project.Bytes)}   ·   CPU {cpu}", 12, Look.Primary));
                into.Children.Add(SectionCard(L.T($"{project.Sessions} oturum", $"{project.Sessions} sessions"), usage));
            }
            if (scan.Sessions.Count == 0) into.Children.Add(Note(L.T("Oturum yok", "No sessions")));
            return;
        }
        var protect = UserProtected();
        var all = PanelRows.MemoryHogs(scan, protect);
        var filtered = memFilter switch
        {
            MemoryFilter.Closable => all.Where(g => !g.Protected).ToList(),
            MemoryFilter.NonAgent => all.Where(g => g.OwnerKind == null).ToList(),
            _ => all,
        };

        into.Children.Add(MemorySummaryCard(scan, filtered));

        if (filtered.Count == 0)
        {
            into.Children.Add(Note(L.T("Bu filtrede gösterilecek RAM yükü yok.", "No memory consumers match this filter.")));
            return;
        }

        foreach (var g in filtered)
            into.Children.Add(MemoryGroupCard(scan, g, protect));
    }

    static Control MemorySummaryCard(ScanResult scan, List<MemoryGroup> shown)
    {
        var s = scan.System;
        var usedFrac = 1 - (double)s.AvailablePhysical / Math.Max(1, s.TotalPhysical);
        var level = StripModel.From(scan, false).Level;
        var ramFill = level switch { MemoryLevel.Critical => Look.Hot, MemoryLevel.Low => Look.Warn, _ => Look.Accent };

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
        top.Children.Add(Look.Text(
            L.T($"RAM %{Math.Round(usedFrac * 100):F0} · {PanelRows.Gb(s.AvailablePhysical)} boş",
                $"RAM {Math.Round(usedFrac * 100):F0}% · {PanelRows.Gb(s.AvailablePhysical)} free"),
            12, level == MemoryLevel.Ok ? Look.Primary : ramFill, FontWeights.SemiBold));
        var total = Look.Text(PanelRows.Gb(s.TotalPhysical), 11.5, Look.Secondary);
        Grid.SetColumn(total, 1);
        top.Children.Add(total);
        sp.Children.Add(top);

        sp.Children.Add(new Track(usedFrac, 3.5, ramFill) { Margin = new Thickness(0, 5, 0, 5) });

        var shownSum = L.Bytes(shown.Sum(g => g.PrivateBytes));
        sp.Children.Add(Look.Text(
            L.T($"Listelenen {shown.Count} uygulama: {shownSum} (private bytes). Sistem ve korunan süreçlere dokunulmaz.",
                $"{shown.Count} apps listed: {shownSum} (private bytes). System and protected processes cannot be closed."),
            10.5, Look.Tertiary).With(t => t.TextWrapping = TextWrapping.Wrap));
        return box;
    }

    Control MemoryGroupCard(ScanResult scan, MemoryGroup g, ISet<string> protect)
    {
        var grpKey = MemoryGroupKey(g.Image);
        var singleProc = g.Closable.Count == 1 ? g.Closable[0] : null;
        var singleKey = singleProc != null ? MemoryProcKey(singleProc.Id) : null;
        var fill = g.ShareOfPhysical >= 0.15 ? Look.Hot : g.ShareOfPhysical >= 0.07 ? Look.Warn : Look.Accent;

        var glowOn = watcher.Settings.PixelLoadGlow;
        var load = glowOn ? LoadGlow.ForMemoryGroup(g, Look.Light) : default;

        var card = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 7, 10, 6), Margin = new Thickness(10, 3, 10, 3),
            Background = glowOn ? Look.PixelRadialBackground(load) : Look.Fg(0.035),
            BorderBrush = glowOn ? Look.LoadBorder(load, g.ShareOfPhysical >= 0.15) : (g.ShareOfPhysical >= 0.15 ? Look.Tint(Look.Hot, 0.35) : Look.Fg(0.08)),
            BorderThickness = new Thickness(1),
        };
        var sp = new StackPanel();
        card.Child = sp;

        // Top row: app name + count + RAM + % share
        var top = new Grid();
        top.ColumnDefinitions.Add(new ColumnDefinition());
        top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleBlock = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center }.Tip(g.Image);
        titleBlock.AddRun(new Run(DisplayAppName(g.Image)) { FontSize = 12.5, Foreground = Look.Primary, FontWeight = FontWeights.SemiBold });
        if (g.Processes.Count > 1)
            titleBlock.AddRun(new Run($"  ×{g.Processes.Count}") { FontSize = 11, Foreground = Look.Secondary });
        top.Children.Add(titleBlock);

        var pct = Math.Round(g.ShareOfPhysical * 100);
        var ramText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        ramText.AddRun(new Run(L.Bytes(g.PrivateBytes)) { FontSize = 12, Foreground = Look.Primary, FontWeight = FontWeights.SemiBold });
        if (pct >= 1)
            ramText.AddRun(new Run(L.T($"  %{pct:F0}", $"  {pct:F0}%")) { FontSize = 10.5, Foreground = Look.Tertiary });
        Grid.SetColumn(ramText, 1);
        top.Children.Add(ramText);
        sp.Children.Add(top);

        // Share bar
        sp.Children.Add(new Track(g.ShareOfPhysical, 2.5, fill) { Margin = new Thickness(0, 4, 0, 2) });

        // Chips
        var chips = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
        if (g.OwnerLabel is { } owner)
        {
            var prefix = g.OwnerKind == AgentKind.Service ? L.T("Servis: ", "Service: ") : L.T("Ajan: ", "Agent: ");
            chips.Children.Add(Chip(prefix + owner, Severity.Info));
        }
        if (g.Protected)
            chips.Children.Add(Chip(L.T("🛡 Korumalı", "🛡 Protected"), Severity.Info));
        else if (g.Closable.Count < g.Processes.Count)
            chips.Children.Add(Chip(L.T($"{g.Closable.Count}/{g.Processes.Count} kapatılabilir", $"{g.Closable.Count}/{g.Processes.Count} closable"), Severity.Warn));
        if (chips.Children.Count > 0) sp.Children.Add(chips);

        // Metadata line
        sp.Children.Add(Look.Text(L.T(
            $"{g.Image} · {g.Processes.Count} süreç · çalışma kümesi {L.Bytes(g.WorkingSet)}",
            $"{g.Image} · {g.Processes.Count} {(g.Processes.Count == 1 ? "proc" : "procs")} · working set {L.Bytes(g.WorkingSet)}"),
            10.5, Look.Tertiary).With(t => t.TextTrimming = TextTrimming.CharacterEllipsis));

        // Active group close job?
        var grpJob = watcher.Closer.FindLatestByKey(grpKey);
        if (grpJob is { State: CloseJobState.Running })
        {
            var status = L.T($"Kapatılıyor ({grpJob.Completed}/{grpJob.Total}) · {DisplayAppName(g.Image)}",
                $"Closing ({grpJob.Completed}/{grpJob.Total}) · {DisplayAppName(g.Image)}");
            sp.Children.Add(RunningCloseCard(status, grpJob.Completed > 0 ? (double)grpJob.Completed / grpJob.Total : null));
            return card;
        }
        if (grpJob is { State: CloseJobState.Done or CloseJobState.Failed })
        {
            sp.Children.Add(Look.Text(grpJob.Outcome ?? "", 11.5, Look.Primary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 5, 0, 0); }));
            sp.Children.Add(Button(L.T("Tamam", "OK"), () => watcher.Closer.Dismiss(grpJob.Id)).With(b => b.HorizontalAlignment = HorizontalAlignment.Right));
            return card;
        }

        // Active single-process job or inline single confirmation?
        if (singleKey != null)
        {
            if (ActiveJobBlock(singleKey) is { } jobBlock) { sp.Children.Add(jobBlock); return card; }
            if (planKey == singleKey && stage != Stage.None) { sp.Children.Add(ConfirmBlock()); return card; }
        }

        // Inline group confirmation?
        if (string.Equals(memConfirmImage, g.Image, StringComparison.OrdinalIgnoreCase))
        {
            sp.Children.Add(MemoryGroupConfirmBlock(g));
            return card;
        }

        // Action bar
        var actions = new DockPanel { Margin = new Thickness(-7, 3, -6, 0), LastChildFill = false };
        var expanded = memExpanded.Contains(g.Image);
        actions.Children.Add(Button(
            expanded ? L.T("Süreçleri gizle", "Hide processes") : L.T($"Süreçler ({g.Processes.Count})", $"Processes ({g.Processes.Count})"),
            () =>
            {
                if (!memExpanded.Remove(g.Image)) memExpanded.Add(g.Image);
                Render();
            }, Look.Accent));

        if (!g.Protected)
        {
            var closeLabel = g.Closable.Count > 1
                ? L.T($"Tümünü kapat ({g.Closable.Count})...", $"Close all ({g.Closable.Count})...")
                : L.T("Kapat...", "Close...");
            var closeBtn = Button(closeLabel, () =>
            {
                if (singleProc != null && singleKey != null)
                {
                    var sessionKey = FindOwningSessionKey(scan, singleProc.Id);
                    StartPlan(Actions.Plan(singleProc, $"{singleProc.Image} PID {singleProc.Pid}", sessionKey, scan, DateTime.UtcNow, protect), singleKey, DisplayAppName(singleProc.Image));
                }
                else
                {
                    memConfirmImage = g.Image;
                    memConfirmProcs = g.Closable.ToList();
                    Render();
                }
            }, Look.Hot, !Holding);
            DockPanel.SetDock(closeBtn, Dock.Right);
            actions.Children.Add(closeBtn);
        }
        sp.Children.Add(actions);

        if (expanded)
            sp.Children.Add(MemoryProcessesList(scan, g, protect));

        return card;
    }

    Control MemoryGroupConfirmBlock(MemoryGroup g)
    {
        var box = new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 6, 0, 2),
            BorderThickness = new Thickness(1), BorderBrush = Look.Hot, Background = Look.Fg(0.04),
        };
        var sp = new StackPanel();
        box.Child = sp;

        var bytes = L.Bytes(memConfirmProcs.Sum(p => p.PrivateBytes));
        sp.Children.Add(Look.Text(L.T($"{DisplayAppName(g.Image)} kapatılsın mı?", $"Close {DisplayAppName(g.Image)}?"),
            12.5, Look.Primary, FontWeights.SemiBold));
        sp.Children.Add(Look.Text(L.T(
            $"{memConfirmProcs.Count} süreç kapanacak ({bytes}). Önce nazik kapatma denenir, zorla kapatma için ayrıca onay istenir. Kaydedilmemiş iş kaybolabilir, geri alınamaz.",
            $"{memConfirmProcs.Count} processes will close ({bytes}). Force close requires separate approval. Unsaved work may be lost; this cannot be undone."),
            11, Look.Warn).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));

        var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, -6, -2) };
        btns.Children.Add(Button(L.T("Vazgeç", "Cancel"), () => { memConfirmImage = null; memConfirmProcs = []; Render(); }));
        btns.Children.Add(Button(L.T($"{memConfirmProcs.Count} süreci kapat", $"Close {memConfirmProcs.Count} procs"),
            () => RunMemoryGroupClose(g.Image, memConfirmProcs), Look.Hot, memConfirmProcs.Count > 0));
        sp.Children.Add(btns);
        return box;
    }

    Control MemoryProcessesList(ScanResult scan, MemoryGroup g, ISet<string> protect)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 4, 0, 2) };
        sp.Children.Add(Hairline().With(h => h.Margin = new Thickness(0, 0, 0, 4)));
        var serviceChosen = g.OwnerKind == AgentKind.Service;

        foreach (var p in g.Processes.Take(15))
        {
            var key = MemoryProcKey(p.Id);
            var jobBlock = ActiveJobBlock(key);
            var row = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(Look.Text($"PID {p.Pid}", 11, Look.Secondary).With(t => t.VerticalAlignment = VerticalAlignment.Center));
            var ram = Look.Text(L.Bytes(p.PrivateBytes), 11, Look.Primary)
                .With(t => { t.HorizontalAlignment = HorizontalAlignment.Right; t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(0, 0, 4, 0); });
            Grid.SetColumn(ram, 1);
            row.Children.Add(ram);

            var canClose = !Guard.AlwaysProtected(p, protect, serviceChosen);
            if (canClose && jobBlock == null)
            {
                var btn = Button(L.T("Kapat...", "Close..."), () =>
                {
                    var sessionKey = FindOwningSessionKey(scan, p.Id);
                    StartPlan(Actions.Plan(p, $"{p.Image} PID {p.Pid}", sessionKey, scan, DateTime.UtcNow, protect), key, $"{DisplayAppName(p.Image)} ({p.Pid})");
                }, Look.Hot, !Holding).With(b => b.Margin = new Thickness(2, 0, -6, 0));
                Grid.SetColumn(btn, 2);
                row.Children.Add(btn);
            }
            sp.Children.Add(row);

            if (jobBlock != null) sp.Children.Add(jobBlock);
            else if (planKey == key && stage != Stage.None) sp.Children.Add(ConfirmBlock());
        }

        if (g.Processes.Count > 15)
            sp.Children.Add(Look.Text(L.T($"ve {g.Processes.Count - 15} süreç daha...", $"and {g.Processes.Count - 15} more processes..."),
                10.5, Look.Tertiary).With(t => t.Margin = new Thickness(0, 3, 0, 0)));

        return sp;
    }

    static string? FindOwningSessionKey(ScanResult scan, ProcId id) =>
        scan.Sessions.FirstOrDefault(s => s.Processes.Any(x => x.Id == id))?.Key;

    void RunMemoryGroupClose(string image, List<ProcInfo> targets)
    {
        var list = targets.ToList();
        memConfirmImage = null;
        memConfirmProcs = [];
        var protect = UserProtected();
        var pidSet = list.Select(p => p.Pid).ToHashSet();
        // Close top-level processes of this image first so apps like browsers exit gracefully via WM_CLOSE.
        var ordered = list.OrderBy(p => pidSet.Contains(p.ParentPid) ? 1 : 0).ThenByDescending(p => p.PrivateBytes).ToList();
        var label = DisplayAppName(image);

        watcher.Closer.StartBulk(MemoryGroupKey(image), label, ordered.Count, progress =>
        {
            int ok = 0, failed = 0, skipped = 0;
            var why = new List<string>();
            for (var i = 0; i < ordered.Count; i++)
            {
                var p = ordered[i];
                progress(i, $"{label} ({p.Pid})");
                if (ProcDetails.Read(p.Id) == null)
                {
                    // Already exited (e.g. closed along with its parent window)
                    skipped++;
                    progress(i + 1, label);
                    continue;
                }
                var fresh = watcher.ScanBlocking();
                var live = fresh.All.FirstOrDefault(x => x.Id == p.Id);
                if (live == null) { skipped++; progress(i + 1, label); continue; }
                var sessionKey = FindOwningSessionKey(fresh, live.Id);
                var plan = Actions.Plan(live, $"{live.Image} PID {live.Pid} (RAM)", sessionKey, fresh, DateTime.UtcNow, protect);
                if (plan.Blocked != null) { skipped++; why.Add(plan.Blocked); progress(i + 1, label); continue; }
                var (r, detail) = watcher.Closer.GentleBulkItem(plan, watcher.ScanBlocking, protect);
                if (r is ActionResult.Success or ActionResult.AlreadyExited) ok++;
                else { failed++; why.Add(detail); }
                progress(i + 1, label);
            }
            return (ok, failed, skipped, why);
        }, _ => watcher.ScanNow());
        Render();
    }
}
