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
