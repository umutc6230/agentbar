using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AgentBar;

public sealed partial class FlyoutWindow
{
    // AI (optional): settings state and per-session explanations
    readonly Ai ai = new();
    List<ModelInfo> aiModels = [];
    string aiSearch = "";
    bool aiFreeOnly = true;
    string? aiNote;
    bool aiConfirmDelete;
    readonly Dictionary<string, string> aiAnswers = [];
    readonly HashSet<string> aiBusy = [];

    enum DetailsTab { Activity, Settings, Hooks, Ai, About }
    DetailsTab detailsTab;
    bool restoreTabFocus;
    bool showProcPicker;
    bool showAdvancedSettings;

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
                Content = list, MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Margin = new Thickness(0, 0, 0, 2),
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
        var section = new StackPanel { Margin = new Thickness(0, 2, 0, 6) };
        section.Children.Add(Theme.Text(title, 11.5, Theme.Primary, FontWeights.Medium));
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

    static Border SectionCard(string? heading, StackPanel body)
    {
        var wrap = new StackPanel();
        if (heading != null)
            wrap.Children.Add(Caps(heading).With(t => t.Margin = new Thickness(0, 0, 0, 6)));
        wrap.Children.Add(body);
        return new Border
        {
            CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(10, 4, 10, 4),
            Background = Theme.Fg(0.035), BorderBrush = Theme.Fg(0.08), BorderThickness = new Thickness(1),
            Child = wrap,
        };
    }

    static FrameworkElement SwitchRow(string label, string? hint, bool value, Action<bool> onChange)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 3, 0, 3) };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(Theme.Text(label, 11.5, Theme.Primary).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.Wrap; }));
        var sw = PanelWindow.Switch(value, onChange);
        sw.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(sw, 1);
        row.Children.Add(sw);
        sp.Children.Add(row);
        if (hint != null)
            sp.Children.Add(Theme.Text(hint, 10.5, Theme.Tertiary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 0); }));
        return sp;
    }

    static Border PillChip(string text, bool active, Action onClick, string? tooltip = null)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 3, 4, 0),
            Cursor = Cursors.Hand,
            Background = active ? Theme.Accent : Theme.Fg(0.07),
            BorderBrush = active ? Theme.Accent : Theme.Fg(0.14),
            BorderThickness = new Thickness(1),
            Child = Theme.Text(text, 10.5, active ? Brushes.White : Theme.Primary, active ? FontWeights.SemiBold : FontWeights.Normal),
        };
        if (tooltip != null) b.ToolTip = tooltip;
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        BindAction(b, onClick);
        return b;
    }

    void ToggleProtectedImage(string image)
    {
        var list = watcher.Settings.ProtectedImages.ToList();
        var idx = list.FindIndex(x => string.Equals(x, image, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) list.RemoveAt(idx);
        else list.Add(image);
        watcher.Settings = watcher.Settings with { ProtectedImages = list };
        SaveSettings();
        Render();
    }

    void DetailsPage(StackPanel into)
    {
        if (detailsTab == DetailsTab.Activity)
        {
            var logBody = new StackPanel();
            var log = Audit.Read().Where(e => e.Result != "started").OrderByDescending(e => e.AtUtc).Take(12).ToList();
            if (log.Count == 0)
                logBody.Children.Add(Theme.Text(L.T("Henüz müdahale yok.", "No actions yet."), 11.5, Theme.Secondary));
            foreach (var e in log)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = Theme.Text($"{e.AtUtc.ToLocalTime():dd.MM HH:mm}  {e.Image} ({e.Pid})", 11, Theme.Primary)
                    .With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; t.ToolTip = e.Detail; });
                row.Children.Add(left);
                var ok = e.Result == "Success";
                var status = Theme.Text(ok ? L.T("✓ Başarılı", "✓ Success") : e.Result, 10.5, ok ? Theme.Secondary : Theme.Warn)
                    .With(t => t.Margin = new Thickness(6, 0, 0, 0));
                Grid.SetColumn(status, 1);
                row.Children.Add(status);
                logBody.Children.Add(row);
            }
            into.Children.Add(SectionCard(L.T("Son 12 işlem", "Last 12 actions"), logBody));

            var toolsBody = new StackPanel();
            var acts = new WrapPanel { Margin = new Thickness(-6, 0, -6, 0) };
            acts.Children.Add(Button(L.T("Geçici dosyalar...", "Temporary files..."), () => Open(Page.Temp, null), Theme.Accent));
            acts.Children.Add(Button(L.T("JSON aktar", "Export JSON"), () => { outcome = Export.Write(watcher, json: true); Render(); }, Theme.Accent));
            acts.Children.Add(Button(L.T("CSV aktar", "Export CSV"), () => { outcome = Export.Write(watcher, json: false); Render(); }, Theme.Accent));
            acts.Children.Add(Button(L.T("Kayıt klasörü", "Log folder"), () =>
            {
                System.IO.Directory.CreateDirectory(AppData.Dir);
                Process.Start(new ProcessStartInfo("explorer.exe", AppData.Dir) { UseShellExecute = true });
            }, Theme.Secondary));
            if (!confirmPurge)
                acts.Children.Add(Button(L.T("Geçmişi sil...", "Clear history..."), () => { confirmPurge = true; Render(); }, Theme.Hot));
            else
            {
                acts.Children.Add(Theme.Text(L.T("Tüm etkinlik silinsin mi?", "Delete all activity?"), 11, Theme.Warn).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(6, 0, 4, 0); }));
                acts.Children.Add(Button(L.T("Vazgeç", "Cancel"), () => { confirmPurge = false; Render(); }));
                acts.Children.Add(Button(L.T("Sil", "Delete"), () =>
                {
                    var n = Audit.Prune(DateTime.UtcNow, TimeSpan.Zero);
                    confirmPurge = false;
                    outcome = L.T($"{n} kayıt silindi.", $"{n} entries deleted.");
                    Render();
                }, Theme.Hot));
            }
            toolsBody.Children.Add(acts);
            if (outcome != null && page == Page.Details)
                toolsBody.Children.Add(Theme.Text(outcome, 11, Theme.Tertiary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
            into.Children.Add(SectionCard(L.T("Araçlar ve dışa aktar", "Tools & export"), toolsBody));
        }
        if (detailsTab == DetailsTab.Settings)
        {
            var automatic = L.T("Otomatik (Windows)", "Automatic (Windows)");

            // Card 1: Display & language
            var appearanceBody = new StackPanel();
            appearanceBody.Children.Add(PreferenceRow(L.T("Arayüz dili", "Display language"), watcher.Settings.Language,
                [(null, automatic), ("tr", "Türkçe"), ("en", "English")],
                (settings, value) => settings with { Language = value }));
            appearanceBody.Children.Add(PreferenceRow(L.T("Tema", "Theme"), watcher.Settings.Appearance,
                [(null, automatic), ("light", L.T("Açık", "Light")), ("dark", L.T("Koyu", "Dark"))],
                (settings, value) => settings with { Appearance = value }));
            var view = watcher.Settings.AgentDock ? "dock" : watcher.Settings.StatusIsland ? "island" : null;
            appearanceBody.Children.Add(PreferenceRow(L.T("Ana ekrandaki görünüm", "View on the primary screen"), view,
                [(null, L.T("Şerit", "Strip")), ("dock", "Dock"), ("island", L.T("Ada", "Island"))],
                (settings, value) => settings with { AgentDock = value == "dock", StatusIsland = value == "island" }));
            appearanceBody.Children.Add(Theme.Text(view switch
            {
                "dock" => L.T("Ekranın altında açık ajanlar; tıklayınca oturumuna gider.",
                    "Open agents at the bottom of the screen; a click goes to the session."),
                "island" => L.T("Ekranın üstünde bekleyen ya da biten ajan (hook gerekir). Açık oturum yokken şerit görünür.",
                    "The agent that waits or finished, at the top of the screen (needs hooks). Without open sessions the strip shows."),
                _ => L.T("Görev çubuğunda, bildirim alanının solunda.", "On the taskbar, left of the notification area."),
            }, 10.5, Theme.Tertiary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, -3, 0, 6); }));
            appearanceBody.Children.Add(SwitchRow(
                L.T("Kartlarda piksel yük vurgusu", "Pixel load glow on cards"),
                L.T("Ajan, servis ve RAM kartlarında yüke göre piksel radyal arkaplan gösterir.",
                    "Shows a load-based pixel radial background on agent, service and RAM cards."),
                watcher.Settings.PixelLoadGlow, on =>
                {
                    watcher.Settings = watcher.Settings with { PixelLoadGlow = on };
                    SaveSettings();
                    watcher.NotifySettingsChanged();
                    Render();
                }));
            appearanceBody.Children.Add(SwitchRow(L.T("Tüm monitörlerde göster", "Show on every monitor"), null, watcher.Settings.AllMonitors, on =>
            {
                watcher.Settings = watcher.Settings with { AllMonitors = on };
                SaveSettings();
                Screens.Apply();
                Render();
            }));
            into.Children.Add(SectionCard(L.T("Görünüm ve dil", "Display & language"), appearanceBody));

            // Card 2: Auto-close idle
            var autoBody = new StackPanel();
            autoBody.Children.Add(SwitchRow(
                L.T("Boştakileri geri sayımla kapat", "Auto-close idle (countdown)"),
                L.T("Eşiği geçen boşta oturumlar için geri sayım çıkar; İptal demezsen nazikçe kapatır.",
                    "Shows a countdown for idle sessions; closes gently unless you click Cancel."),
                watcher.Settings.AutoCloseIdle, on =>
                {
                    watcher.Settings = watcher.Settings with { AutoCloseIdle = on };
                    SaveSettings();
                    Render();
                }));

            if (watcher.Settings.AutoCloseIdle)
            {
                autoBody.Children.Add(SwitchRow(
                    L.T("Boştaki servisleri de dahil et", "Include idle services"),
                    L.T("Aktif TCP bağlantısı veya GPU kullanımı olan servislere dokunulmaz.",
                        "Services with active TCP connections or GPU use are never touched."),
                    watcher.Settings.AutoCloseServices, on =>
                    {
                        watcher.Settings = watcher.Settings with { AutoCloseServices = on };
                        SaveSettings();
                        Render();
                    }));

                autoBody.Children.Add(Theme.Text(L.T("Boşta eşiği", "Idle threshold"), 11, Theme.Secondary).With(t => t.Margin = new Thickness(0, 4, 0, 1)));
                var minRow = new WrapPanel();
                foreach (var mins in new[] { 15, 30, 45, 60, 120 })
                    minRow.Children.Add(PillChip(L.T($"{mins} dk", $"{mins}m"), watcher.Settings.AutoCloseIdleMinutes == mins, () =>
                    {
                        watcher.Settings = watcher.Settings with { AutoCloseIdleMinutes = mins };
                        SaveSettings();
                        Render();
                    }));
                autoBody.Children.Add(minRow);
                var rules = watcher.Settings.IdleMinutesByAgent ?? new();
                var agents = (watcher.Last?.Sessions.Select(s => s.Agent) ?? []).Union(rules.Keys).Order();
                foreach (var id in agents)
                {
                    var value = rules.GetValueOrDefault(id);
                    autoBody.Children.Add(Theme.Text(id, 11, Theme.Secondary));
                    var options = new WrapPanel();
                    foreach (var minutes in new[] { 0, 15, 30, 60, 120 })
                        options.Children.Add(PillChip(minutes == 0 ? L.T("Genel", "Default") : L.T($"{minutes} dk", $"{minutes}m"),
                            value == minutes, () =>
                            {
                                var updated = new Dictionary<string, int>(rules);
                                if (minutes == 0) updated.Remove(id);
                                else updated[id] = minutes;
                                watcher.Settings = watcher.Settings with { IdleMinutesByAgent = updated };
                                SaveSettings();
                                Render();
                            }));
                    autoBody.Children.Add(options);
                }

                autoBody.Children.Add(Theme.Text(L.T("Geri sayım süresi", "Countdown duration"), 11, Theme.Secondary).With(t => t.Margin = new Thickness(0, 5, 0, 1)));
                var secRow = new WrapPanel();
                foreach (var secs in new[] { 30, 60, 120 })
                    secRow.Children.Add(PillChip(L.T($"{secs} sn", $"{secs}s"), watcher.Settings.AutoCloseCountdownSeconds == secs, () =>
                    {
                        watcher.Settings = watcher.Settings with { AutoCloseCountdownSeconds = secs };
                        SaveSettings();
                        Render();
                    }));
                autoBody.Children.Add(secRow);
            }
            into.Children.Add(SectionCard(L.T("Otomatik kapatma", "Auto-close idle"), autoBody));

            // Card 3: Exclusions & protection (interactive running-process pickers)
            var protectBody = new StackPanel();
            var exemptList = (watcher.Settings.AutoCloseExempt ?? []).ToList();
            var exemptSet = exemptList.ToHashSet(StringComparer.OrdinalIgnoreCase);

            protectBody.Children.Add(Theme.Text(L.T("Otomatik kapatmadan muaf (tıkla ekle/çıkar)", "Never auto-close (click to add/remove)"), 11, Theme.Secondary));
            var exemptChips = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
            foreach (var item in exemptList)
                exemptChips.Children.Add(PillChip($"🛡 {item} ×", true, () => ToggleServiceExempt(item),
                    L.T("Muafiyetten kaldırmak için tıkla", "Click to remove from exempt list")));
            if (exemptList.Count == 0)
                exemptChips.Children.Add(Theme.Text(L.T("Henüz ekli yok.", "None added yet."), 10.5, Theme.Tertiary).With(t => t.Margin = new Thickness(0, 2, 0, 2)));
            protectBody.Children.Add(exemptChips);

            var runningNames = (watcher.Last?.Sessions ?? [])
                .Select(s => s.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(n => !exemptSet.Contains(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (runningNames.Count > 0)
            {
                protectBody.Children.Add(Theme.Text(L.T("Şu an açık olanlardan ekle:", "Add from currently running:"), 10.5, Theme.Tertiary).With(t => t.Margin = new Thickness(0, 4, 0, 1)));
                var pickRow = new WrapPanel();
                foreach (var name in runningNames)
                    pickRow.Children.Add(PillChip($"+ {name}", false, () => ToggleServiceExempt(name),
                        L.T($"{name} otomatik kapatmadan korunur", $"Protect {name} from auto-close")));
                protectBody.Children.Add(pickRow);
            }

            protectBody.Children.Add(Hairline().With(h => h.Margin = new Thickness(0, 8, 0, 6)));

            var protList = watcher.Settings.ProtectedImages.ToList();
            var protSet = protList.ToHashSet(StringComparer.OrdinalIgnoreCase);
            protectBody.Children.Add(Theme.Text(L.T("Ek korunan süreçler (elle bile kapanmaz)", "Protected images (blocked even manually)"), 11, Theme.Secondary));
            var protChips = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
            foreach (var img in protList)
                protChips.Children.Add(PillChip($"🔒 {img} ×", true, () => ToggleProtectedImage(img),
                    L.T("Korumayı kaldırmak için tıkla", "Click to unprotect")));
            if (protList.Count == 0)
                protChips.Children.Add(Theme.Text(L.T("Ek korunan süreç yok.", "No extra protected images."), 10.5, Theme.Tertiary).With(t => t.Margin = new Thickness(0, 2, 0, 2)));
            protectBody.Children.Add(protChips);

            var procPickerBtn = Button(showProcPicker ? L.T("Süreç listesini gizle", "Hide running processes") : L.T("Çalışan süreçlerden seç...", "Pick from running processes..."),
                () => { showProcPicker = !showProcPicker; Render(); }, Theme.Accent)
                .With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, 3, 0, 0); });
            protectBody.Children.Add(procPickerBtn);

            if (showProcPicker)
            {
                var runningImages = (watcher.Last?.Sessions ?? [])
                    .SelectMany(s => s.Processes.Select(p => p.Image))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(img => !protSet.Contains(img))
                    .OrderBy(img => img, StringComparer.OrdinalIgnoreCase)
                    .Take(16)
                    .ToList();
                var imgRow = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
                foreach (var img in runningImages)
                    imgRow.Children.Add(PillChip($"+ {img}", false, () => ToggleProtectedImage(img)));
                if (runningImages.Count == 0)
                    imgRow.Children.Add(Theme.Text(L.T("Eklenebilecek ajan/servis süreci yok.", "No other running agent/service images."), 10.5, Theme.Tertiary));
                protectBody.Children.Add(imgRow);

                var addBox = new TextBox
                {
                    Text = "", Margin = new Thickness(0, 4, 0, 0), FontSize = 11,
                    Background = Theme.Fg(0.06), Foreground = Theme.Primary, BorderBrush = Theme.PanelBorder, Padding = new Thickness(5, 3, 5, 3),
                    ToolTip = L.T("İmaj adı yazıp Enter'a bas (ör. node.exe)", "Type an image name and press Enter (e.g. node.exe)"),
                };
                addBox.PreviewMouseDown += (_, _) => { Native.Activate(this); addBox.Focus(); };
                addBox.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    var v = addBox.Text.Trim();
                    if (v.Length > 0 && !protSet.Contains(v)) ToggleProtectedImage(v);
                    e.Handled = true;
                };
                protectBody.Children.Add(Theme.Text(L.T("Elle ekle (imaj adı + Enter):", "Add manually (image name + Enter):"), 10.5, Theme.Tertiary).With(t => t.Margin = new Thickness(0, 4, 0, 0)));
                protectBody.Children.Add(addBox);
            }
            into.Children.Add(SectionCard(L.T("Dokunulmayacaklar ve koruma", "Exclusions & protection"), protectBody));


            // Card 4: Notifications & system
            var sysBody = new StackPanel();
            sysBody.Children.Add(SwitchRow(
                L.T("Genel kısayol (Ctrl+Alt+A)", "Global shortcut (Ctrl+Alt+A)"),
                L.T("Onay bekleyen veya işi biten ajanın penceresini öne getirir; bekleyen yoksa paneli açar.",
                    "Focuses the next waiting or finished agent window; toggles the panel when none waits."),
                watcher.Settings.GlobalHotkey, on =>
                {
                    watcher.Settings = watcher.Settings with { GlobalHotkey = on };
                    SaveSettings();
                    watcher.NotifySettingsChanged();
                    Render();
                }));
            sysBody.Children.Add(SwitchRow(L.T("Bildirimler", "Notifications"), L.T("Onay bekleyen oturum, bellek artışı, kalıntı", "Waiting sessions, memory growth, leftovers"), watcher.Settings.Notifications, on =>
            {
                watcher.Settings = watcher.Settings with { Notifications = on };
                SaveSettings();
                Render();
            }));
            sysBody.Children.Add(SwitchRow(
                L.T("Ajan çalışırken uykuya geçme", "Stay awake while an agent works"),
                L.T("Yalnız bir ajan CPU kullanırken uyku engellenir; ekran kapanabilir.",
                    "Blocks sleep only while an agent uses CPU; the display may still turn off."),
                watcher.Settings.KeepAwake, on =>
                {
                    watcher.Settings = watcher.Settings with { KeepAwake = on };
                    SaveSettings();
                    watcher.ScanNow();
                    Render();
                }));
            sysBody.Children.Add(SwitchRow(
                L.T("WSL içindeki ajanları göster", "Show agents inside WSL"),
                L.T("Yalnız çalışan WSL dağıtımları taranır (salt okunur).",
                    "Only running WSL distributions are scanned (read-only)."),
                watcher.Settings.Wsl, on =>
                {
                    watcher.Settings = watcher.Settings with { Wsl = on };
                    SaveSettings();
                    watcher.ScanNow();
                    Render();
                }));
            into.Children.Add(SectionCard(L.T("Bildirimler ve sistem", "Notifications & system"), sysBody));

            // Card 5: Advanced (collapsible)
            var advBody = new StackPanel();
            advBody.Children.Add(Button(showAdvancedSettings ? L.T("Gelişmiş ayarları gizle", "Hide advanced settings") : L.T("Gelişmiş ayarlar (özel ajanlar, geçici klasörler)...", "Advanced (custom agents, temp folders)..."),
                () => { showAdvancedSettings = !showAdvancedSettings; Render(); }, Theme.Secondary)
                .With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, -2, 0, -2); }));
            if (showAdvancedSettings)
            {
                advBody.Children.Add(Theme.Text(L.T("Kendi ajanların (imaj=Ad, virgülle; ör. aider.exe=Aider):", "Your own agents (image=Name, comma separated; e.g. aider.exe=Aider):"), 10.5, Theme.Secondary)
                    .With(t => { t.Margin = new Thickness(0, 6, 0, 2); t.TextWrapping = TextWrapping.Wrap; }));
                advBody.Children.Add(EditBox(string.Join(", ", watcher.Settings.CustomAgents ?? []), text =>
                    watcher.Settings = watcher.Settings with { CustomAgents = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList() })
                    .With(b => b.Margin = new Thickness(0, 0, 0, 2)));

                advBody.Children.Add(Theme.Text(L.T("Geçici dosya temizliğine eklenecek klasörler (virgülle):", "Extra folders for temp-file cleanup (comma separated):"), 10.5, Theme.Secondary)
                    .With(t => { t.Margin = new Thickness(0, 6, 0, 2); t.TextWrapping = TextWrapping.Wrap; }));
                advBody.Children.Add(EditBox(string.Join(", ", watcher.Settings.TempFolders ?? []), text =>
                    watcher.Settings = watcher.Settings with { TempFolders = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList() })
                    .With(b => b.Margin = new Thickness(0, 0, 0, 2)));
            }
            into.Children.Add(SectionCard(null, advBody));

            if (outcome != null) into.Children.Add(Note(outcome, Theme.Warn));
        }
        if (detailsTab == DetailsTab.Hooks)
        {
            var introBody = new StackPanel();
            introBody.Children.Add(Theme.Text(L.T("Kurulursa ajan onay beklediğinde haber verir ve proje klasörünü gösterir. Ayar dosyası yedeklenir (.agentbar.bak), mevcut hook'ların korunur.",
                "Notifies you when an agent waits for approval and shows its project folder. Settings are backed up (.agentbar.bak); your existing hooks stay intact."), 11, Theme.Secondary)
                .With(t => t.TextWrapping = TextWrapping.Wrap));
            into.Children.Add(SectionCard(L.T("Ajan hook'ları", "Agent hooks"), introBody));

            foreach (var t in HookInstaller.Targets)
            {
                var hooked = HookInstaller.InstalledExe(t.Path);
                var on = hooked != null;
                var self = Environment.ProcessPath ?? "AgentBar.exe";
                // the hook runs the exe it was installed from: a moved or deleted copy silently breaks it
                var stale = on && !string.Equals(hooked, self, StringComparison.OrdinalIgnoreCase);
                var exists = System.IO.File.Exists(t.Path) || System.IO.Directory.Exists(System.IO.Path.GetDirectoryName(t.Path));
                var row = new Grid();
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = new StackPanel();
                left.Children.Add(Theme.Text(t.Name, 12, Theme.Primary, FontWeights.SemiBold));
                left.Children.Add(Theme.Text(
                    stale ? (System.IO.File.Exists(hooked)
                            ? L.T("● Kurulu, başka bir AgentBar kopyasını çalıştırıyor", "● Installed, runs another AgentBar copy")
                            : L.T("● Kurulu ama gösterdiği AgentBar.exe yok: güncelle", "● Installed, but its AgentBar.exe is gone: update it"))
                        : on ? L.T("● Kurulu", "● Installed") : exists ? L.T("○ Kurulabilir", "○ Available") : L.T("Araç bulunamadı", "Tool not found"),
                    10.5, stale ? Theme.Warn : on ? Theme.Accent : Theme.Tertiary).With(x => x.TextWrapping = TextWrapping.Wrap));
                row.Children.Add(left);
                var btn = stale
                    ? Button(L.T("Güncelle", "Update"), () => { outcome = HookInstaller.Install(t, self); Render(); }, Theme.Accent)
                    : on
                    ? Button(L.T("Kaldır", "Remove"), () => { outcome = HookInstaller.Uninstall(t); Render(); }, Theme.Hot)
                    : Button(L.T("Kur", "Install"), () => { outcome = HookInstaller.Install(t, self); Render(); }, Theme.Accent, exists);
                btn.Margin = new Thickness(6, 0, -6, 0);
                Grid.SetColumn(btn, 1);
                row.Children.Add(btn);
                var sp = new StackPanel();
                sp.Children.Add(row);
                into.Children.Add(SectionCard(null, sp));
            }

            var mcpBody = new StackPanel();
            mcpBody.Children.Add(Theme.Text(
                L.T("Ajanların port, RAM boşluğu ve proje çakışması sorması için salt okunur yerel MCP (--mcp). Süreç kapatma yetkisi yoktur.",
                    "Read-only local MCP (--mcp) so agents can check ports, RAM headroom and project conflicts. Never terminates processes."),
                11, Theme.Secondary).With(t => t.TextWrapping = TextWrapping.Wrap));
            var mcpExe = Environment.ProcessPath ?? "AgentBar.exe";
            mcpBody.Children.Add(Button(L.T("MCP yapılandırmasını kopyala", "Copy MCP config"), () =>
            {
                try
                {
                    Clipboard.SetText(McpServer.ConfigSnippet(mcpExe));
                    outcome = L.T("MCP JSON yapılandırması panoya kopyalandı.", "MCP JSON config copied to clipboard.");
                }
                catch (Exception e) { outcome = L.T("Kopyalanamadı: ", "Could not copy: ") + e.Message; }
                Render();
            }, Theme.Accent).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, 4, 0, -2); }));
            into.Children.Add(SectionCard(L.T("MCP sunucusu (salt okunur)", "MCP server (read-only)"), mcpBody));

            if (outcome != null && page == Page.Details) into.Children.Add(Note(outcome, Theme.Tertiary, 11));
        }
        if (detailsTab == DetailsTab.Ai) AiSection(into);
        if (detailsTab == DetailsTab.About)
        {
            var prodBody = new StackPanel();
            prodBody.Children.Add(Theme.Text($"AgentBar {Program.Version} · Apache-2.0", 12, Theme.Primary, FontWeights.SemiBold));
            prodBody.Children.Add(Theme.Text(L.T("Ürün sahibi: Umut Çelik", "Product Owner: Umut Çelik"), 11.5, Theme.Secondary).With(t => t.Margin = new Thickness(0, 3, 0, 4)));
            var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-7, 0, 0, -2) };
            links.Children.Add(Button("X @umutc6230", () => Theme.Open("https://x.com/umutc6230"), Theme.Accent));
            links.Children.Add(Button("GitHub umutc6230", () => Theme.Open("https://github.com/umutc6230"), Theme.Accent));
            prodBody.Children.Add(links);
            prodBody.Children.Add(Button(L.T("Güncellemeleri denetle", "Check for updates"), async () =>
            {
                update = (false, L.T("Denetleniyor...", "Checking..."));
                Render();
                update = await Updates.Check(Program.Version);
                Render();
            }, Theme.Accent).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, 2, 0, 0); }));
            if (update is { } u)
                prodBody.Children.Add(u.Newer
                    ? Button(u.Text + " ↗", () => Theme.Open(Updates.ReleasesPage), Theme.Warn).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, 4, 0, 0); })
                    : Theme.Text(u.Text, 11, Theme.Secondary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 6, 0, 0); }));
            into.Children.Add(SectionCard(L.T("Hakkında", "About"), prodBody));

            var privBody = new StackPanel();
            privBody.Children.Add(Theme.Text(L.T("Süreçler yerel olarak taranır. Telemetri gönderilmez. İsteğe bağlı AI özelliği OpenRouter kullanır ve API anahtarını ortamdan veya yerel kasadan (DPAPI) okuyabilir.",
                "Process scans run locally. No telemetry is sent. Optional AI uses OpenRouter and reads its API key from the environment or local DPAPI vault."), 11, Theme.Secondary)
                .With(t => t.TextWrapping = TextWrapping.Wrap));
            into.Children.Add(SectionCard(L.T("Gizlilik", "Privacy"), privBody));
        }
    }
}
