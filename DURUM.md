# agentbar - DURUM

guncel: 2026-11-30 | son arac: Codex | dal: main

## Ne
AI coding agent'larinin (Claude Code, Codex, OpenCode, Gemini, Ollama) surec, port, RAM ve kalinti
adaylarini gorev cubugundaki seritten gosteren denetleyici. Arayuz LimitBar (projects\limitbar-win) ile ayni
kalip: serit + 328 px hover paneli. Stack: C# .NET 8 WPF (onerilen). Ayrinti: PRD.md.

## Calistir / test
- `dotnet build -c Release` / `dotnet test -c Release --no-build`
- `src\AgentBar\bin\Release\net8.0-windows\AgentBar.exe --probe | more` (JSON, alanlar README'de)

## Asama
- [x] PRD v2.0 yazildi (Desktop\AgentWatch_PRD.md v1.0 incelendi, bar arayuzune cevrildi)
- [x] Paketleme: tek exe, LimitBar gibi (fd + standalone, %LOCALAPPDATA%\Programs\AgentBar\) - 2026-11-30
- [x] LimitBar kodu: kopyala-uyarla, dosya basina kaynak notu - 2026-11-30
- [x] Ayri uygulama (LimitBar'a eklenmez); serit LimitBar'in soluna - 2026-11-30
- [x] Ad AgentBar, lisans Apache-2.0 (LimitBar kodu MIT, THIRD_PARTY_NOTICES.md), repo private baslar - 2026-11-30
- [ ] Kapsam disi birakildi: Codex/OpenCode/Gemini olay yuzeyleri (resmi belge dogrulanmadi; Codex notify yalniz tur bitti)
- [x] git init + GitHub private repo umutc6230/agentbar (commit e-postasi noreply, repo-yerel ayar)
- [x] THIRD_PARTY_NOTICES.md (AB-001 ile eklendi)
- [x] AB-001 iskelet: AgentBar.sln, src/AgentBar (WinExe WPF, Program: --version/--help), tests/AgentBar.Tests
  (xUnit, 2 test), app.manifest + Program.Out LimitBar'dan, THIRD_PARTY_NOTICES.md, ci.yml (build+test).
  Yerelde build 0 uyari, test 2/2. Tek ornek mutex ve release job'u serit/paketleme ile (M1, AB-015) gelecek.
- [x] Uygulama ikonu (AB-009, assets/AgentBar.ico)
- [x] AB-002 surec toplayici (test 7/7, 3 kosuda kararli; 10 tarama ortalamasi < 50 ms assert'i geciyor): src/AgentBar/Processes.cs (`ProcId`, `ProcInfo`, `Processes.Snapshot()` tek
  NtQuerySystemInformation(5) cagrisi, x64 ofsetleri), `ProcInfo.IsParentOf` (ctime kurali).
  Testler tests/AgentBar.Tests/ProcessesTests.cs: kendi surecini System.Diagnostics.Process ile capraz kontrol,
  baslatilan ping cocugunun ParentPid'i, sentetik PID yeniden kullanimi, 10 taramanin ortalamasi < 50 ms.
  Dogrulama: `dotnet test -c Release`.
- [x] AB-003 yol + komut satiri (test 22/22, 3 kosu; kapanmis ama handle'i acik surec GetProcessTimes cikis
  zamaniyla "yok" sayiliyor): src/AgentBar/ProcDetails.cs (`ProcDetails.Read(ProcId)`: OpenProcess
  QUERY_LIMITED, GetProcessTimes ile ctime dogrulama, QueryFullProcessImageNameW, NtQueryInformationProcess 60),
  src/AgentBar/Secrets.cs (`Secrets.Mask`). Testler: ping cocugunun yolu/argumanlari, yanlis ctime -> null,
  tum sureclerde istisna yok, maskeleme kaliplari. Dogrulama: `dotnet test -c Release`.
- [x] AB-004 agac + sahiplik (test 28/28, 3 kosu): src/AgentBar/ProcTree.cs (`ProcTree`: Children, Parent, Descendants, IsOrphan;
  IsParentOf ile), src/AgentBar/Ownership.cs (`Ownership.Assign`: her surec en yakin kok oturuma, ek iliskiler
  ayri; iki oturumdaki surec Shared; toplam RAM tekil). Testler tests/AgentBar.Tests/OwnershipTests.cs:
  agac, pid-reuse yetim, ic ice kok (claude > codex), shared-mcp, tek sayim, gercek ping cocugu.
  Dogrulama: `dotnet test -c Release`.
- [x] AB-005 adaptorler (test 51/51; gercek sistemde 7 Claude Code, Ollama tek kok, OpenCode servis, Codex;
  Claude masaustu ve MCP'ler ajan sayilmadi): src/AgentBar/Agents.cs (veri tabanli `Signature` listesi: imaj + yol/komut satiri
  isareti + haric tutma; `Agents.IsCandidate`, `Agents.Match`, `Agents.Roots` ayni adaptorun ic ice
  sureclerini tek oturum sayar). Imzalar bu makineden (2026-11-30): Claude Code npm + masaustu gomulu,
  Codex npm + masaustu app-server, OpenCode serve (servis), Ollama (servis), Gemini npm, agy, grok.
  Testler tests/AgentBar.Tests/AgentsTests.cs (kullanici adi anonim fixture'lar). Dogrulama: dotnet test.
- [x] AB-006 kaynak (test 60/60, 3 kosu; oturum tepe bellek ornekleri henuz toplanmiyor, state.json ile
  AB-008/M1'de): src/AgentBar/Resources.cs (`SystemMemory.Read` GlobalMemoryStatusEx: fiziksel + commit;
  `CpuSampler.Sample` iki snapshot arasi CPU zamani / gecen sure x cekirdek, ilk ornek null, sistem CPU = 100 -
  Idle; `Capacity.Estimate` PRD 7.4 formulu, < 5 ornek null, commit siniri). Testler
  tests/AgentBar.Tests/ResourcesTests.cs. Dogrulama: dotnet test.
- [x] AB-007 portlar (test 75/75, 3 kosu; MIB_UDP6ROW_OWNER_PID 28 bayt, 24 degil): src/AgentBar/Ports.cs (`Ports.Snapshot()` GetExtendedTcpTable/UdpTable IPv4+IPv6,
  `Endpoint` + `AddressClass` loopback/any/lan). Testler tests/AgentBar.Tests/PortsTests.cs: yalniz loopback
  dinleyici (0.0.0.0 firewall sorusu acar, kullanilmaz), IPv6, bagli baglanti, UDP, port bayt sirasi, sure.
  Dogrulama: dotnet test.
- [x] AB-008 --probe (test 78/78; gercek makinede 520 surec, 12 oturum, 1,25 sn (1 sn CPU araligi dahil),
  JSON'da komut satiri yok; Codex masaustu tek oturum: kural "ayni ebeveyn uygulama", ebeveyn ayni imajla
  yukari cikilir). M0 TAMAM: src/AgentBar/Scanner.cs (`Scanner.Run(signatures?, cpuInterval)` -> `ScanResult`:
  System + Sessions[] (proc agaci, CPU, RAM, dinleyen/UDP portlar); `Sessions.Group`: Signature.GroupByParent
  (yalniz Codex masaustu) ayni ebeveynli kokleri tek oturum yapar, Claude/TermFlow kardesleri ayri kalir).
  Program --probe JSON (komut satiri yok, ev dizini ~). Testler ScannerTests.cs: testhost imzasiyla
  entegrasyon (ping cocugu + loopback dinleyici oturumda), gruplama, JSON'da arguman yok. Dogrulama: dotnet test
  + gercek `AgentBar.exe --probe`.
- [x] AB-009 serit (test 87/87; MSIX disinda calisti, koyu gorev cubugunda ekran goruntusuyle dogrulandi):
  assets/AppIcon.svg + AgentBar.ico (surec agaci: kok + cocuk teal, kopuk bagli kalinti turuncu), Ui.cs,
  StripModel.cs (servisler seritte yok), StripWindow.cs (LimitBar seridi varsa onun soluna), Watcher.cs
  (5 sn, ScanNow), Program: argumansiz tek ornek + serit. DOGRULANMADI: acik tema, dikey gorev cubugu,
  LimitBar yan yana (LimitBar kapaliydi), "ajan yok" durumu.
- [x] AB-010 panel (ekran goruntusuyle dogrulandi, koyu tema): src/AgentBar/PanelWindow.cs (LimitBar'dan: kart, Place, Hairline, FooterButton, Switch;
  bolumler: baslik + Tara, sistem Track'leri + kapasite, oturumlar (tikla -> satir ici agac, en cok 8 dugum),
  servisler, dinleyen portlar, alt satir: girişte baslat + cik), src/AgentBar/PanelRows.cs (agac sirasi ve
  derinlik, testli), StripWindow: hover 150 ms / ayrilinca 250 ms / tikla-sabitle / disari tikla (LimitBar
  Track). Panel acikken Watcher.Interval 2 sn. Dogrulama: test + MSIX disi + panel ekran goruntusu.
- [x] AB-011 kalinti (Residues.cs; puan: canli kok altinda gorulmus 50 + yetim 15 + port 10, ImageOnly -20),
  seritte turuncu halka + sayi, ToastWindow (yeni aday, 10 dk bekleme).
- [x] AB-012/013 Actions.cs: Guard (hard guard), Plan (60 sn), Execute (kimlik+guard yeniden, once audit,
  WM_CLOSE / --ctrl-c yardimcisi, ikinci onayla Terminate), Audit (jsonl, 30 gun, fail-closed).
- [x] Panel kompakt yeniden tasarim (kullanici istegi): ana panel 288 px (RAM/CPU/Commit tek satir, ajan
  basina tek satir, kalinti ve servis ozet satirlari) + FlyoutWindow yan kart (oturum basina baslatici, risk
  etiketleri, surec agaci, "Oturumu kapat..." panel ici onay; kalintilar; servis/port; ayrintilar: etkinlik,
  gecmisi sil, ayarlar, hakkinda). settings.json + state.json (tepe bellek -> kapasite).
- [x] AB-015 ci.yml release job (v* etiketi), README (kurulum, guvenli kapatma, gizlilik, kaldirma),
  %LOCALAPPDATA%\Programs\AgentBar\AgentBar.exe (fd, 500 KB) MSIX disindan kuruldu ve oradan calisiyor.
- Test 105/105. Acik tema ekran goruntusuyle dogrulandi (sonra koyuya geri alindi). Servis/port kapatma (servis yalniz bilerek secilince), oturum durumu (Calisiyor / Bosta / Izleniyor), bostaki oturumlari toplu kapatma (30+ dk, liste duzenlenebilir), bosta sureleri state.json ile yeniden baslatmaya dayanikli. DOGRULANMADI: dikey gorev cubugu (Windows 11 desteklemiyor), LimitBar yan yana, kapatma akisinin gercek bir
  ajan kalintisinda elle denenmesi (yalniz test fixture'lari kapatildi), CI (GitHub fatura sorunu).
- Bilinen sinir: Ctrl+C, yeni surec grubunda baslamis surecin alt surecleri tarafindan yok sayilir; nazik
  kapatma cogu dev server'da NeedsForce'a duser (README'de yazili).

## Son oturum (2026-11-30)
M0 + M1 tamamlandi (AB-001..015). PRD yazildi. Kaynak: Desktop taslagi + limitbar-win kodu (StripWindow, PanelWindow, Ui, Spawn, Store).
Proje kuruldu: AGENTS.md + CLAUDE.md (gitignore'da), README, LICENSE (Apache-2.0), .gitignore (LimitBar'dan).
M0 (AB-001..008) bitti; M1'den AB-009 serit bitti. Ekran yakalama betigi scratchpad'de (strip-shot.ps1:
yalniz serit dikdortgeni, PowerShell'de FindWindowEx'e $null gecmez, EnumWindows kullan).

## Siradaki adim
- [x] P1 (kullanici 2026-11-30, test 111/111, kuruldu): Hooks.cs (`--hook` -> events\<pid>-<ctime>.json,
  yalniz Notification/UserPromptSubmit/Stop/SessionEnd: her arac cagrisinda exe baslatmamak icin; "onay
  bekliyor" CPU geri gelince kalkar), HookInstaller (Ayrintilar > Hook'u kur/kaldir, yedek .agentbar.bak),
  seritte turuncu nokta + bildirim, proje etiketi, ayni projede N oturum uyarisi, JSON/CSV disa aktar
  (Belgeler\AgentBar), kullanici ajan kurallari (imaj=Ad), "One getir", WSL (istege bagli, salt okunur).
  2026-11-30: kullanici bostaki Claude masaustu oturumlarini toplu kapatti, CALISTI (claude.exe adla korunma hatasi 920c93a ile duzeldi). Hook kullanicinin settings.json'ina kuruldu (yedek .agentbar.bak), test olayiyla dogrulandi.
  Bostaki oturumlari kapat satiri artik hep gorunur; 5+ dk bostakiler listelenir, 30+ dk isaretli gelir.
  Aktiflik yalniz gercek CPU ile isaretlenir (acilista herkes "calisiyor" gorunme hatasi duzeldi).
  DOGRULANMADI: hook uctan uca (kullanicinin settings.json'una kurulmadi; kullanici Ayrintilar'dan kurar),
  WSL (makinede calisan dagitim denenmedi), "One getir" elle.
  Kapsam disi: Codex/OpenCode olaylari, GPU, managed launch/Job Object, uyku engelleme, dosya temizligi.
- [x] Kalan (kullanici 2026-11-30, test 118/118, kuruldu "eksik kalanlara devam"): Power.cs uyku engelleme (istege bagli, ajan Calisiyor iken
  PowerSetRequest SystemRequired, bitince birak), Gpu.cs (PDH: GPU Engine Utilization + GPU Process Memory
  Dedicated, pid bazli; oturum etiketi ve servis satiri). Atlananlar: Codex notify (yalniz tur bitti), managed
  launch, dosya temizligi, AI aciklama.
- [x] Gecici dosya temizligi (kullanici 2026-11-30, test 124/124, junction/geri donusum testli): Cleanup.cs. Kurallar: %TEMP%\playwright*, %TEMP%\puppeteer*,
  %LOCALAPPDATA%\npm-cache\_npx\* + kullanicinin ekledigi klasorler. Aday: en yeni dosyasi 24 sa'ten eski.
  Atla: calisan surec kullaniyor (yol/komut satiri, bellekte), reparse point, .git, kok disina cikan final yol.
  Silme: yalniz Geri Donusum Kutusu (SHFileOperation FOF_ALLOWUNDO, dialog yok), oncesinde yeniden dogrula,
  audit. UI: Ayrintilar > Gecici dosyalar karti (sec + tek onay). Olcum: playwright* 1218 klasor (390 eski).
- [x] 2026-11-30: --scan-temp / --clean-temp (kullanici istegiyle 416 bos Playwright klasoru Geri Donusum Kutusu'na
  tasindi, hatasiz). Antigravity IDE (language_server.exe, IDE korunur). Tum kurulu ajanlar: Copilot CLI, Qwen,
  Pi, OpenClaude, dsh, Magnitude, Codebuff, Freebuff, Command Code, Claude/Agent Forge, WrongStack, Cline CLI,
  Amp, Agent Desktop, Droid, Goose, Crush, Aider, CrewAI, Hermes, Tiny Agents; servis: LM Studio, LiteLLM, CCR,
  TermFlow (GroupByParent). Windsurf/Trae/Qoder/PearAI klasorleri bos (kaldirilmis). Test 138/138.
- [x] FR-G01 guvenlik gozlemleri (test 146/146, kuruldu): oturum agacinda yukseltilmis (elevated) surec ve kodlanmis PowerShell
  (-enc/-EncodedCommand) -> ProcessView.Elevated/Encoded (bellekte, saklanmaz) -> Warn etiketleri. Test + kurulum.
- [x] Son 4 madde (kullanici 2026-11-30 "bunlari ekle", test 156/156): WSL gercek Ubuntu ile dogrulandi (sonra durduruldu); Gemini+Codex hook (belgeyle dogrulandi; Codex /hooks trust ister; OpenCode yok); tum monitorler (tek monitorde DOGRULANMADI); AI aciklama (OpenRouter, DPAPI, canli: ernie-5.5-flash:free calisti; bazi :free modeller data_collection deny ile 404).
  - [ ] WSL gercek dogrulama: Ubuntu kisa sure baslatilir, icinde exec -a claude sleep ile test sureci, AgentBar
    --probe-wsl, sonra wsl --terminate Ubuntu (eski durumuna doner).
  - [ ] Olaylar: Gemini (~/.gemini/settings.json hooks: Notification ToolPermission, BeforeAgent, AfterAgent,
    SessionEnd; timeout ms), Codex (~/.codex/hooks.json PermissionRequest/UserPromptSubmit/Stop, kullanici /hooks
    ile trust etmeli). Hooks.Receive en yakin ajan atasini imzayla bulur. OpenCode: olay adlari belgede
    dogrulanamadi (404) -> eklenmez.
  - [ ] Ikinci monitor: Shell_SecondaryTrayWnd basina serit (istege bagli ayar).
  - [ ] AI aciklama: AiSettings (OpenRouter, anahtar DPAPI secrets.bin, /api/v1/key dogrula, /api/v1/models cache
    24 sa, ucretsiz filtresi, Test), oturum kartinda "AI ile acikla" (yalniz redakte ozet; komut satiri/yol yok,
    data_collection deny). Brain karari 2026-11-15-ai-ayarlari-standardi.md.
- [x] 2026-11-30 kullanici AI ayarlarini goremedi: Ayrintilar karti ekrandan tasiyordu, kaydirma cubugu gizliydi. Sekmeler (Etkinlik/Ayarlar/Hook'lar/AI/Hakkinda) + gorunur kaydirma. Testler gercek audit.jsonl'e PING.EXE yaziyordu (paralel statik yol); [Collection("audit")], 12 test girdisi kullanicinin kaydindan silindi (yedek: audit.jsonl.before-test-cleanup). KURULUM NOTU: kopyalamadan once Stop-Process -Name AgentBar.
- Calisan surec: kurulu AgentBar.exe acik; derlemeden once Stop-Process -Name AgentBar.

## Acik sorunlar
- GitHub Actions calismiyor: hesap odemesi/harcama limiti (job hic baslamiyor). Kullanici Billing'den duzeltecek.

## Dokunulmayacak kararlar
- Onaysiz surec kapatma yok; hard guard'lar ayarlardan gevsetilemez.
- Kimlik bilgisi, ortam degiskeni, prompt, kaynak kod okunmaz/saklanmaz.
- Native dialog yok; onay panel icinde.
- Paketleme bicimi tek exe (kullanici karari 2026-11-30); tekrar sorulmaz.
- LimitBar kodu kopyala-uyarla, ortak kutuphane yok (kullanici karari 2026-11-30).
- AgentBar ayri uygulama, LimitBar'a eklenmez (kullanici karari 2026-11-30).
- Ad AgentBar (eski taslak adi AgentWatch), lisans Apache-2.0, repo private baslar (kullanici karari 2026-11-30).

[x] 2026-11-30 Codex, main: arayuz ve davranis incelemesi. Release 156/156. Son oturum: panel ve yan kartlar canli orneklendi, tum sayfa yollari koddan kontrol edildi. Siradaki adim: toplu onay hedeflerini sabitle, form ve kaydirma durumunu koru, sekme gecisinde panel konumunu sabitle.

[x] 2026-11-30 Codex, main: inceleme duzeltmeleri uygulandi. Toplu onay hedefleri sabitlendi, ayar/AI formlari periyodik yenilemeden ayrildi, sekme ve kaydirma yerlesimi, klavye eylemleri, monitor calisma alani ve tekil klasor secimi guncellendi. Release testleri 156/156. Siradaki adim: yeni derlemeyi canli GUI ve karisik DPI ile dogrula, teslim icin kullanici onayi.

[x] 2026-11-30 Codex: yan kartlar tekrar ana panelin alt kenarina hizalandi. 156/156 test, kurulu EXE hash ve canli Ayrintilar/ana panel konumu dogrulandi.

[x] 2026-11-30 Codex: Ayarlar dil secimi (Otomatik, Turkce, English) eklendi, yeniden acilista Windows UI dili veya tercih uygulanir. Release 162/162. Siradaki adim: teslim onayi, ardindan kurulu GUI dil dogrulamasi.

[x] 2026-11-30 Codex: dil destegi 1729fc3 ile main dalina gonderildi. v0.1.0 Release iki EXE ve SHA256 dosyasi yenilendi. Kurulu EXE hash ve tr-TR Windows uzerinde Otomatik secimi canli dogrulandi. Ingilizce seciminin kurulu arayuzde yeniden baslatma akisi ayrica dogrulanmadi.

[x] 2026-11-30 Codex: dil secimi kaydedildigi anda serit, ana panel, acik Ayrintilar ve sag tik menusune uygulanir. Kayit hatasinda eski tercih korunur. 162 Release testi gecti. Siradaki adim: teslim onayi ve kurulu arayuzde canli dil degisimi.
