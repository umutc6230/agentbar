// Avalonia port of src/AgentBar/FlyoutWindow.Details.cs: keep both in step so every OS shows the same panel.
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
using System.Diagnostics;

namespace AgentBar.Desktop;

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

    /// Screenshot aid (Linux/macOS build only): AGENTBAR_OPEN=page[:tab or agent], e.g. details:settings, agent:codex.
    internal void OpenFromSpec(string spec)
    {
        var parts = spec.Split(':', 2);
        if (!Enum.TryParse<Page>(parts[0], true, out var p)) return;
        if (p == Page.Details && parts.Length > 1 && Enum.TryParse<DetailsTab>(parts[1], true, out var tab)) detailsTab = tab;
        Open(p, p == Page.Agent && parts.Length > 1 ? parts[1] : null);
    }
    bool restoreTabFocus;
    bool showProcPicker;
    bool showAdvancedSettings;

    // MARK: AI settings

    void AiSection(StackPanel into)
    {
        into.Children.Add(Caps(L.T("AI açıklaması (isteğe bağlı)", "AI explanation (optional)")).With(t => t.Margin = new Thickness(12, 2, 12, 2)));
        into.Children.Add(Note(L.T("OpenRouter ile bir oturumu açıklatır. Gönderilen yalnız ajan adı, durum, süreç adları, port numaraları ve etiketler; komut satırı, dosya yolu, proje adı gönderilmez. Veri toplamayan sağlayıcılar istenir." + (AiKey.CanSave ? " Anahtar bu bilgisayarda şifreli (DPAPI) saklanır." : " Anahtar OPENROUTER_API_KEY ortam değişkeninden okunur."),
            "Explains a session through OpenRouter. Only the agent name, state, process names, port numbers and tags are sent; never command lines, paths or project names. Providers that keep data are excluded." + (AiKey.CanSave ? " The key is stored encrypted for this Windows user (DPAPI)." : " The key is read from the OPENROUTER_API_KEY environment variable.")), Look.Tertiary, 10.5));

        var key = AiKey.ApiKey;
        var keyRow = new DockPanel { Margin = new Thickness(12, 2, 6, 2), LastChildFill = true };
        if (key != null)
        {
            if (!aiConfirmDelete && !AiKey.FromEnvironment)
                keyRow.Children.Add(Button(L.T("Sil...", "Delete..."), () => { aiConfirmDelete = true; Render(); }, Look.Accent).With(b => DockPanel.SetDock(b, Dock.Right)));
            else if (aiConfirmDelete)
            {
                var yes = Button(L.T("Sil", "Delete"), () => { AiKey.Delete(); aiConfirmDelete = false; aiNote = L.T("Anahtar silindi.", "Key deleted."); Render(); }, Look.Hot);
                var no = Button(L.T("Vazgeç", "Cancel"), () => { aiConfirmDelete = false; Render(); });
                DockPanel.SetDock(yes, Dock.Right);
                DockPanel.SetDock(no, Dock.Right);
                keyRow.Children.Add(yes);
                keyRow.Children.Add(no);
            }
            keyRow.Children.Add(Look.Text(L.T("Anahtar: ", "Key: ") + AiKey.Mask(key) + (AiKey.FromEnvironment ? L.T(" (ortam değişkeninden)", " (from environment)") : ""), 11.5, Look.Primary)
                .With(t => t.VerticalAlignment = VerticalAlignment.Center));
            into.Children.Add(keyRow);
        }
        else if (!AiKey.CanSave)
            into.Children.Add(Note(L.T("Anahtar yok. OPENROUTER_API_KEY ortam değişkenini ayarlayıp AgentBar'ı yeniden başlat.",
                "No key. Set the OPENROUTER_API_KEY environment variable and restart AgentBar."), Look.Warn));
        else
        {
            var box = new TextBox { PasswordChar = '•', Margin = new Thickness(12, 2, 6, 2), FontSize = 11.5, Background = Look.Fg(0.06), Foreground = Look.Primary, BorderBrush = Look.PanelBorder, Padding = new Thickness(4, 2, 4, 2) };
            box.OnPreviewPointerDown(() => { Native.Activate(this); box.Focus(); });
            var save = Button(L.T("Doğrula ve kaydet", "Check and save"), () =>
            {
                var k = (box.Text ?? "").Trim().Trim('"', '\'');
                if (k.Length < 10) { aiNote = L.T("Anahtar çok kısa.", "Key too short."); Render(); return; }
                aiNote = L.T("Doğrulanıyor...", "Checking...");
                Render();
                ai.Validate(k).ContinueWith(t => Dispatcher.UIThread.Invoke(() =>
                {
                    if (t.Result is { } err) aiNote = "⚠ " + err;
                    else
                    {
                        try { AiKey.Save(k); aiNote = L.T("Anahtar doğrulandı ve kaydedildi.", "Key checked and saved."); }
                        catch (Exception e) { aiNote = L.T("Kaydedilemedi: ", "Could not save: ") + e.Message; }
                    }
                    Render();
                }));
            }, Look.Accent);
            DockPanel.SetDock(save, Dock.Right);
            keyRow.Children.Add(save);
            keyRow.Children.Add(Look.Text(L.T("OpenRouter anahtarı:", "OpenRouter key:"), 11.5, Look.Secondary).With(t => t.VerticalAlignment = VerticalAlignment.Center));
            into.Children.Add(keyRow);
            into.Children.Add(box);
        }

        // model picker: search, free only, a few matches, the chosen one
        var chosen = watcher.Settings.AiModel;
        into.Children.Add(Look.Text(L.T("Model: ", "Model: ") + (chosen ?? L.T("seçilmedi", "none")), 11.5, chosen == null ? Look.Secondary : Look.Primary, FontWeights.SemiBold)
            .With(t => { t.Margin = new Thickness(12, 4, 12, 1); t.TextTrimming = TextTrimming.CharacterEllipsis; }));
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 6, 0) };
        tools.Children.Add(Button(aiModels.Count == 0 ? L.T("Modelleri getir", "Load models") : L.T("Yenile", "Refresh"), () =>
        {
            aiNote = L.T("Model listesi alınıyor...", "Loading models...");
            Render();
            var refresh = aiModels.Count > 0;
            ai.Models(refresh).ContinueWith(t => Dispatcher.UIThread.Invoke(() =>
            {
                var (models, at, warning) = t.Result;
                aiModels = models;
                aiNote = warning ?? (at is { } a ? L.T($"{models.Count} model · güncelleme {PanelRows.Age(DateTime.UtcNow - a)} önce", $"{models.Count} models · updated {PanelRows.Age(DateTime.UtcNow - a)} ago") : null);
                Render();
            }));
        }, Look.Accent));
        tools.Children.Add(Look.Text(L.T("  yalnız ücretsiz", "  free only"), 11, Look.Secondary).With(t => t.VerticalAlignment = VerticalAlignment.Center));
        tools.Children.Add(PanelWindow.Switch(aiFreeOnly, on => { aiFreeOnly = on; Render(); }));
        into.Children.Add(tools);
        if (aiModels.Count > 0)
        {
            // live search: refills only the list, so the box keeps focus while typing
            var search = new TextBox
            {
                Text = aiSearch, Margin = new Thickness(12, 2, 12, 2), FontSize = 11.5, Background = Look.Fg(0.06),
                Foreground = Look.Primary, BorderBrush = Look.PanelBorder, Padding = new Thickness(4, 2, 4, 2),
            };
            Avalonia.Automation.AutomationProperties.SetName(search, L.T("Model ara", "Search models"));
            search.OnPreviewPointerDown(() => { Native.Activate(this); search.Focus(); });
            var count = Look.Text("", 10.5, Look.Tertiary).With(t => t.Margin = new Thickness(12, 0, 12, 2));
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
                    var meta = Look.Text($"{m.Context / 1000}K · {m.PriceText}", 10.5, Look.Tertiary).With(t => t.VerticalAlignment = VerticalAlignment.Center);
                    DockPanel.SetDock(meta, Dock.Right);
                    line.Children.Add(meta);
                    line.Children.Add(Look.Text(m.Name, 11.5, m.Id == chosen ? Look.Accent : Look.Primary, m.Id == chosen ? FontWeights.SemiBold : FontWeights.Normal)
                        .With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(t, m.Id); }));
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
            Look.StyleScrolling(scroll);
            into.Children.Add(scroll);
        }
        if (key != null && chosen != null)
            into.Children.Add(Button(L.T("Test et", "Test"), () =>
            {
                aiNote = L.T("Deneniyor...", "Testing...");
                Render();
                ai.Explain(key, chosen, """{"agent":"Test","kind":"Agent","idle_minutes":45,"memory_mb":900,"processes":["node.exe x2"],"listening_ports":["5173 (Loopback)"],"tags":["Idle 45 min"]}""")
                    .ContinueWith(t => Dispatcher.UIThread.Invoke(() =>
                    {
                        var r = t.Result;
                        aiNote = r.Ok
                            ? L.T($"✓ Çalışıyor · {r.Seconds:0.0} sn · {r.TokensIn}/{r.TokensOut} token", $"✓ Works · {r.Seconds:0.0} s · {r.TokensIn}/{r.TokensOut} tokens")
                                + (r.Cost is { } c ? $" · ${c:0.####}" : "") + (r.Truncated ? L.T(" · yanıt kesildi", " · cut off") : "")
                            : "⚠ " + r.Text;
                        Render();
                    }));
            }, Look.Accent).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(6, 2, 0, 0); }));
        if (aiNote != null) into.Children.Add(Note(aiNote, Look.Tertiary, 11));
    }

    // MARK: details

    /// A text box in a never-activated window: activates it while editing, saves when focus leaves.
    TextBox EditBox(string text, Action<string> save)
    {
        var box = new TextBox
        {
            Text = text, Margin = new Thickness(12, 0, 12, 2), FontSize = 11.5,
            Background = Look.Fg(0.06), Foreground = Look.Primary, BorderBrush = Look.PanelBorder, Padding = new Thickness(4, 2, 4, 2),
        };
        box.OnPreviewPointerDown(() => { Native.Activate(this); box.Focus(); });
        box.LostFocus += (_, _) =>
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
            Dispatcher.UIThread.Post(() => { if (IsVisible && detailsTab == DetailsTab.Settings) Render(); });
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
                Background = selected ? Look.Accent : Look.Fg(0.07),
                Child = Look.Text(title, 11.5, selected ? Brushes.White : Look.Primary, selected ? FontWeights.SemiBold : FontWeights.Normal),
            };
            Avalonia.Automation.AutomationProperties.SetName(b, title);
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

    Control PreferenceRow(string title, string? preference, (string? Value, string Label)[] options,
        Func<Settings, string?, Settings> change)
    {
        var section = new StackPanel { Margin = new Thickness(0, 2, 0, 6) };
        section.Children.Add(Look.Text(title, 11.5, Look.Primary, FontWeights.Medium));
        var choices = new WrapPanel { Margin = new Thickness(0, 3, 0, 0) };
        var preferred = options.Any(option => option.Value == preference) ? preference : null;
        foreach (var (value, label) in options)
        {
            var option = new Radio
            {
                Content = label, IsChecked = value == preferred, Foreground = Look.Primary, GroupName = title,
                Margin = new Thickness(0, 2, 10, 2), FontSize = 11.5,
            };
            option.OnPreviewPointerDown(() => Native.Activate(this));
            option.IsCheckedChanged += (_, _) =>
            {
                if (option.IsChecked != true) return;
                var previous = watcher.Settings;
                watcher.Settings = change(previous, value);
                outcome = null;
                if (SaveSettings())
                    Dispatcher.UIThread.Post(watcher.ApplyAppearance);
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
            Background = Look.Fg(0.035), BorderBrush = Look.Fg(0.08), BorderThickness = new Thickness(1),
            Child = wrap,
        };
    }

    static Control SwitchRow(string label, string? hint, bool value, Action<bool> onChange)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 3, 0, 3) };
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(Look.Text(label, 11.5, Look.Primary).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.TextWrapping = TextWrapping.Wrap; }));
        var sw = PanelWindow.Switch(value, onChange);
        sw.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(sw, 1);
        row.Children.Add(sw);
        sp.Children.Add(row);
        if (hint != null)
            sp.Children.Add(Look.Text(hint, 10.5, Look.Tertiary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 2, 0, 0); }));
        return sp;
    }

    static Border PillChip(string text, bool active, Action onClick, string? tooltip = null)
    {
        var b = new Border
        {
            CornerRadius = new CornerRadius(5), Padding = new Thickness(7, 2, 7, 2), Margin = new Thickness(0, 3, 4, 0),
            Cursor = Cursors.Hand,
            Background = active ? Look.Accent : Look.Fg(0.07),
            BorderBrush = active ? Look.Accent : Look.Fg(0.14),
            BorderThickness = new Thickness(1),
            Child = Look.Text(text, 10.5, active ? Brushes.White : Look.Primary, active ? FontWeights.SemiBold : FontWeights.Normal),
        };
        if (tooltip != null) ToolTip.SetTip(b, tooltip);
        Avalonia.Automation.AutomationProperties.SetName(b, text);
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
                logBody.Children.Add(Look.Text(L.T("Henüz müdahale yok.", "No actions yet."), 11.5, Look.Secondary));
            foreach (var e in log)
            {
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition());
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var left = Look.Text($"{e.AtUtc.ToLocalTime():dd.MM HH:mm}  {e.Image} ({e.Pid})", 11, Look.Primary)
                    .With(t => { t.TextTrimming = TextTrimming.CharacterEllipsis; ToolTip.SetTip(t, e.Detail); });
                row.Children.Add(left);
                var ok = e.Result == "Success";
                var status = Look.Text(ok ? L.T("✓ Başarılı", "✓ Success") : e.Result, 10.5, ok ? Look.Secondary : Look.Warn)
                    .With(t => t.Margin = new Thickness(6, 0, 0, 0));
                Grid.SetColumn(status, 1);
                row.Children.Add(status);
                logBody.Children.Add(row);
            }
            into.Children.Add(SectionCard(L.T("Son 12 işlem", "Last 12 actions"), logBody));

            var toolsBody = new StackPanel();
            var acts = new WrapPanel { Margin = new Thickness(-6, 0, -6, 0) };
            acts.Children.Add(Button(L.T("Geçici dosyalar...", "Temporary files..."), () => Open(Page.Temp, null), Look.Accent));
            acts.Children.Add(Button(L.T("JSON aktar", "Export JSON"), () => { outcome = Export.Write(watcher, json: true); Render(); }, Look.Accent));
            acts.Children.Add(Button(L.T("CSV aktar", "Export CSV"), () => { outcome = Export.Write(watcher, json: false); Render(); }, Look.Accent));
            acts.Children.Add(Button(L.T("Kayıt klasörü", "Log folder"), () =>
            {
                System.IO.Directory.CreateDirectory(AppData.Dir);
                Look.Open(AppData.Dir);
            }, Look.Secondary));
            if (!confirmPurge)
                acts.Children.Add(Button(L.T("Geçmişi sil...", "Clear history..."), () => { confirmPurge = true; Render(); }, Look.Hot));
            else
            {
                acts.Children.Add(Look.Text(L.T("Tüm etkinlik silinsin mi?", "Delete all activity?"), 11, Look.Warn).With(t => { t.VerticalAlignment = VerticalAlignment.Center; t.Margin = new Thickness(6, 0, 4, 0); }));
                acts.Children.Add(Button(L.T("Vazgeç", "Cancel"), () => { confirmPurge = false; Render(); }));
                acts.Children.Add(Button(L.T("Sil", "Delete"), () =>
                {
                    var n = Audit.Prune(DateTime.UtcNow, TimeSpan.Zero);
                    confirmPurge = false;
                    outcome = L.T($"{n} kayıt silindi.", $"{n} entries deleted.");
                    Render();
                }, Look.Hot));
            }
            toolsBody.Children.Add(acts);
            if (outcome != null && page == Page.Details)
                toolsBody.Children.Add(Look.Text(outcome, 11, Look.Tertiary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 0); }));
            into.Children.Add(SectionCard(L.T("Araçlar ve dışa aktar", "Tools & export"), toolsBody));
        }
        if (detailsTab == DetailsTab.Settings)
        {
            var automatic = L.T("Otomatik (sistem)", "Automatic (system)");

            // Card 1: Display & language
            var appearanceBody = new StackPanel();
            appearanceBody.Children.Add(PreferenceRow(L.T("Arayüz dili", "Display language"), watcher.Settings.Language,
                [(null, automatic), ("tr", "Türkçe"), ("en", "English")],
                (settings, value) => settings with { Language = value }));
            appearanceBody.Children.Add(PreferenceRow(L.T("Tema", "Theme"), watcher.Settings.Appearance,
                [(null, automatic), ("light", L.T("Açık", "Light")), ("dark", L.T("Koyu", "Dark"))],
                (settings, value) => settings with { Appearance = value }));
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
            // "Show on every monitor" is about the Windows taskbar strip; the tray icon has no per-monitor copy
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

                autoBody.Children.Add(Look.Text(L.T("Boşta eşiği", "Idle threshold"), 11, Look.Secondary).With(t => t.Margin = new Thickness(0, 4, 0, 1)));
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
                    autoBody.Children.Add(Look.Text(id, 11, Look.Secondary));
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

                autoBody.Children.Add(Look.Text(L.T("Geri sayım süresi", "Countdown duration"), 11, Look.Secondary).With(t => t.Margin = new Thickness(0, 5, 0, 1)));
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

            protectBody.Children.Add(Look.Text(L.T("Otomatik kapatmadan muaf (tıkla ekle/çıkar)", "Never auto-close (click to add/remove)"), 11, Look.Secondary));
            var exemptChips = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
            foreach (var item in exemptList)
                exemptChips.Children.Add(PillChip($"🛡 {item} ×", true, () => ToggleServiceExempt(item),
                    L.T("Muafiyetten kaldırmak için tıkla", "Click to remove from exempt list")));
            if (exemptList.Count == 0)
                exemptChips.Children.Add(Look.Text(L.T("Henüz ekli yok.", "None added yet."), 10.5, Look.Tertiary).With(t => t.Margin = new Thickness(0, 2, 0, 2)));
            protectBody.Children.Add(exemptChips);

            var runningNames = (watcher.Last?.Sessions ?? [])
                .Select(s => s.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(n => !exemptSet.Contains(n))
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (runningNames.Count > 0)
            {
                protectBody.Children.Add(Look.Text(L.T("Şu an açık olanlardan ekle:", "Add from currently running:"), 10.5, Look.Tertiary).With(t => t.Margin = new Thickness(0, 4, 0, 1)));
                var pickRow = new WrapPanel();
                foreach (var name in runningNames)
                    pickRow.Children.Add(PillChip($"+ {name}", false, () => ToggleServiceExempt(name),
                        L.T($"{name} otomatik kapatmadan korunur", $"Protect {name} from auto-close")));
                protectBody.Children.Add(pickRow);
            }

            protectBody.Children.Add(Hairline().With(h => h.Margin = new Thickness(0, 8, 0, 6)));

            var protList = watcher.Settings.ProtectedImages.ToList();
            var protSet = protList.ToHashSet(StringComparer.OrdinalIgnoreCase);
            protectBody.Children.Add(Look.Text(L.T("Ek korunan süreçler (elle bile kapanmaz)", "Protected images (blocked even manually)"), 11, Look.Secondary));
            var protChips = new WrapPanel { Margin = new Thickness(0, 2, 0, 2) };
            foreach (var img in protList)
                protChips.Children.Add(PillChip($"🔒 {img} ×", true, () => ToggleProtectedImage(img),
                    L.T("Korumayı kaldırmak için tıkla", "Click to unprotect")));
            if (protList.Count == 0)
                protChips.Children.Add(Look.Text(L.T("Ek korunan süreç yok.", "No extra protected images."), 10.5, Look.Tertiary).With(t => t.Margin = new Thickness(0, 2, 0, 2)));
            protectBody.Children.Add(protChips);

            var procPickerBtn = Button(showProcPicker ? L.T("Süreç listesini gizle", "Hide running processes") : L.T("Çalışan süreçlerden seç...", "Pick from running processes..."),
                () => { showProcPicker = !showProcPicker; Render(); }, Look.Accent)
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
                    imgRow.Children.Add(Look.Text(L.T("Eklenebilecek ajan/servis süreci yok.", "No other running agent/service images."), 10.5, Look.Tertiary));
                protectBody.Children.Add(imgRow);

                var addBox = new TextBox
                {
                    Text = "", Margin = new Thickness(0, 4, 0, 0), FontSize = 11,
                    Background = Look.Fg(0.06), Foreground = Look.Primary, BorderBrush = Look.PanelBorder, Padding = new Thickness(5, 3, 5, 3),
                };
                ToolTip.SetTip(addBox, L.T("İmaj adı yazıp Enter'a bas (ör. node.exe)", "Type an image name and press Enter (e.g. node.exe)"));
                addBox.OnPreviewPointerDown(() => { Native.Activate(this); addBox.Focus(); });
                addBox.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    var v = addBox.Text.Trim();
                    if (v.Length > 0 && !protSet.Contains(v)) ToggleProtectedImage(v);
                    e.Handled = true;
                };
                protectBody.Children.Add(Look.Text(L.T("Elle ekle (imaj adı + Enter):", "Add manually (image name + Enter):"), 10.5, Look.Tertiary).With(t => t.Margin = new Thickness(0, 4, 0, 0)));
                protectBody.Children.Add(addBox);
            }
            into.Children.Add(SectionCard(L.T("Dokunulmayacaklar ve koruma", "Exclusions & protection"), protectBody));


            // Card 4: Notifications & system
            var sysBody = new StackPanel();
            if (!OperatingSystem.IsWindows())
                sysBody.Children.Add(Look.Text(
                    L.T("Bekleyen ajana atlamak için tepsi menüsünü veya panel üst bandını kullanın (global kısayol Windows'a özeldir).",
                        "Use the tray menu or panel banner to jump to a waiting agent (global hotkey is Windows-only)."),
                    10.5, Look.Tertiary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 0, 0, 4); }));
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
            if (OperatingSystem.IsWindows()) sysBody.Children.Add(SwitchRow(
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
                () => { showAdvancedSettings = !showAdvancedSettings; Render(); }, Look.Secondary)
                .With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, -2, 0, -2); }));
            if (showAdvancedSettings)
            {
                advBody.Children.Add(Look.Text(L.T("Kendi ajanların (imaj=Ad, virgülle; ör. aider.exe=Aider):", "Your own agents (image=Name, comma separated; e.g. aider.exe=Aider):"), 10.5, Look.Secondary)
                    .With(t => { t.Margin = new Thickness(0, 6, 0, 2); t.TextWrapping = TextWrapping.Wrap; }));
                advBody.Children.Add(EditBox(string.Join(", ", watcher.Settings.CustomAgents ?? []), text =>
                    watcher.Settings = watcher.Settings with { CustomAgents = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList() })
                    .With(b => b.Margin = new Thickness(0, 0, 0, 2)));

                advBody.Children.Add(Look.Text(L.T("Geçici dosya temizliğine eklenecek klasörler (virgülle):", "Extra folders for temp-file cleanup (comma separated):"), 10.5, Look.Secondary)
                    .With(t => { t.Margin = new Thickness(0, 6, 0, 2); t.TextWrapping = TextWrapping.Wrap; }));
                advBody.Children.Add(EditBox(string.Join(", ", watcher.Settings.TempFolders ?? []), text =>
                    watcher.Settings = watcher.Settings with { TempFolders = text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList() })
                    .With(b => b.Margin = new Thickness(0, 0, 0, 2)));
            }
            into.Children.Add(SectionCard(null, advBody));

            if (outcome != null) into.Children.Add(Note(outcome, Look.Warn));
        }
        if (detailsTab == DetailsTab.Hooks)
        {
            var introBody = new StackPanel();
            introBody.Children.Add(Look.Text(L.T("Kurulursa ajan onay beklediğinde haber verir ve proje klasörünü gösterir. Ayar dosyası yedeklenir (.agentbar.bak), mevcut hook'ların korunur.",
                "Notifies you when an agent waits for approval and shows its project folder. Settings are backed up (.agentbar.bak); your existing hooks stay intact."), 11, Look.Secondary)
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
                left.Children.Add(Look.Text(t.Name, 12, Look.Primary, FontWeights.SemiBold));
                left.Children.Add(Look.Text(
                    stale ? (System.IO.File.Exists(hooked)
                            ? L.T("● Kurulu, başka bir AgentBar kopyasını çalıştırıyor", "● Installed, runs another AgentBar copy")
                            : L.T("● Kurulu ama gösterdiği AgentBar.exe yok: güncelle", "● Installed, but its AgentBar.exe is gone: update it"))
                        : on ? L.T("● Kurulu", "● Installed") : exists ? L.T("○ Kurulabilir", "○ Available") : L.T("Araç bulunamadı", "Tool not found"),
                    10.5, stale ? Look.Warn : on ? Look.Accent : Look.Tertiary).With(x => x.TextWrapping = TextWrapping.Wrap));
                row.Children.Add(left);
                var btn = stale
                    ? Button(L.T("Güncelle", "Update"), () => { outcome = HookInstaller.Install(t, self); Render(); }, Look.Accent)
                    : on
                    ? Button(L.T("Kaldır", "Remove"), () => { outcome = HookInstaller.Uninstall(t); Render(); }, Look.Hot)
                    : Button(L.T("Kur", "Install"), () => { outcome = HookInstaller.Install(t, self); Render(); }, Look.Accent, exists);
                btn.Margin = new Thickness(6, 0, -6, 0);
                Grid.SetColumn(btn, 1);
                row.Children.Add(btn);
                var sp = new StackPanel();
                sp.Children.Add(row);
                into.Children.Add(SectionCard(null, sp));
            }

            var mcpBody = new StackPanel();
            mcpBody.Children.Add(Look.Text(
                L.T("Ajanların port, RAM boşluğu ve proje çakışması sorması için salt okunur yerel MCP (--mcp). Süreç kapatma yetkisi yoktur.",
                    "Read-only local MCP (--mcp) so agents can check ports, RAM headroom and project conflicts. Never terminates processes."),
                11, Look.Secondary).With(t => t.TextWrapping = TextWrapping.Wrap));
            var mcpExe = Environment.ProcessPath ?? "agentbar";
            mcpBody.Children.Add(Button(L.T("MCP yapılandırmasını kopyala", "Copy MCP config"), () =>
            {
                _ = CopyMcpConfigAsync(mcpExe);
            }, Look.Accent).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, 4, 0, -2); }));
            into.Children.Add(SectionCard(L.T("MCP sunucusu (salt okunur)", "MCP server (read-only)"), mcpBody));

            if (outcome != null && page == Page.Details) into.Children.Add(Note(outcome, Look.Tertiary, 11));
        }
        if (detailsTab == DetailsTab.Ai) AiSection(into);
        if (detailsTab == DetailsTab.About)
        {
            var prodBody = new StackPanel();
            prodBody.Children.Add(Look.Text($"AgentBar {Program.Version} · Apache-2.0", 12, Look.Primary, FontWeights.SemiBold));
            prodBody.Children.Add(Look.Text(L.T("Ürün sahibi: Umut Çelik", "Product Owner: Umut Çelik"), 11.5, Look.Secondary).With(t => t.Margin = new Thickness(0, 3, 0, 4)));
            var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-7, 0, 0, -2) };
            links.Children.Add(Button("X @umutc6230", () => Look.Open("https://x.com/umutc6230"), Look.Accent));
            links.Children.Add(Button("GitHub umutc6230", () => Look.Open("https://github.com/umutc6230"), Look.Accent));
            prodBody.Children.Add(links);
            prodBody.Children.Add(Button(L.T("Güncellemeleri denetle", "Check for updates"), async () =>
            {
                update = (false, L.T("Denetleniyor...", "Checking..."));
                Render();
                update = await Updates.Check(Program.Version);
                Render();
            }, Look.Accent).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, 2, 0, 0); }));
            if (update is { } u)
                prodBody.Children.Add(u.Newer
                    ? Button(u.Text + " ↗", () => Look.Open(Updates.ReleasesPage), Look.Warn).With(b => { b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(-7, 4, 0, 0); })
                    : Look.Text(u.Text, 11, Look.Secondary).With(t => { t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 6, 0, 0); }));
            into.Children.Add(SectionCard(L.T("Hakkında", "About"), prodBody));

            var privBody = new StackPanel();
            privBody.Children.Add(Look.Text(AiKey.CanSave
                ? L.T("Süreçler yerel olarak taranır. Telemetri gönderilmez. İsteğe bağlı AI özelliği OpenRouter kullanır ve API anahtarını ortamdan veya yerel kasadan (DPAPI) okuyabilir.",
                    "Process scans run locally. No telemetry is sent. Optional AI uses OpenRouter and reads its API key from the environment or local DPAPI vault.")
                : L.T("Süreçler yerel olarak taranır. Telemetri gönderilmez. İsteğe bağlı AI özelliği OpenRouter kullanır ve API anahtarını OPENROUTER_API_KEY ortam değişkeninden okur.",
                    "Process scans run locally. No telemetry is sent. Optional AI uses OpenRouter and reads its API key from the OPENROUTER_API_KEY environment variable."), 11, Look.Secondary)
                .With(t => t.TextWrapping = TextWrapping.Wrap));
            into.Children.Add(SectionCard(L.T("Gizlilik", "Privacy"), privBody));
        }
    }

    async Task CopyMcpConfigAsync(string exe)
    {
        try
        {
            var clip = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clip != null)
            {
                await clip.SetTextAsync(McpServer.ConfigSnippet(exe));
                outcome = L.T("MCP JSON yapılandırması panoya kopyalandı.", "MCP JSON config copied to clipboard.");
            }
            else
            {
                outcome = L.T("Pano erişilemedi.", "Clipboard is not available.");
            }
        }
        catch (Exception e) { outcome = L.T("Kopyalanamadı: ", "Could not copy: ") + e.Message; }
        Dispatcher.UIThread.Post(Render);
    }
}
