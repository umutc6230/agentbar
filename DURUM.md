# agentbar - DURUM

guncel: 2026-11-30 | son arac: Claude Code (Opus 5.5) | dal: main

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
- [ ] Kalan acik madde: Codex/OpenCode/Gemini hook yuzeylerinin resmi belgeden dogrulanmasi (M5 oncesi)
- [x] git init + GitHub private repo umutc6230/agentbar (commit e-postasi noreply, repo-yerel ayar)
- [ ] THIRD_PARTY_NOTICES.md: LimitBar kodu ilk kopyalandiginda (AB-009) eklenecek
- [x] AB-001 iskelet: AgentBar.sln, src/AgentBar (WinExe WPF, Program: --version/--help), tests/AgentBar.Tests
  (xUnit, 2 test), app.manifest + Program.Out LimitBar'dan, THIRD_PARTY_NOTICES.md, ci.yml (build+test).
  Yerelde build 0 uyari, test 2/2. Tek ornek mutex ve release job'u serit/paketleme ile (M1, AB-015) gelecek.
- [ ] Uygulama ikonu yok (app-icon-design skill'i ile, M1'de)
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
- [ ] AB-011 kalinti: Residues.cs (ResidueTracker: oturum kokunun cikisini gorur, 60 sn sonra o oturumda
  goruldugu halde yasayan surecleri aday yapar; puan: canli kok altinda gorulmus +50, yetim +15, port +10,
  ImageOnly -20, paylasim -50), seritte turuncu sayi, Toast.cs bildirim karti (dedup, 10 dk bekleme).
- [ ] AB-012/013 mudahale: Guard.cs (hard guard), Actions.cs (Plan 60 sn TTL, Execute: kimlik + guard yeniden
  dogrulama, once audit yaz yoksa engelle, WM_CLOSE / --ctrl-c yardimcisi (konsol paylasiliyorsa iptal) /
  ikinci onayla TerminateProcess alttan uste), Audit.cs (audit.jsonl, 30 gun).
- [ ] Panel ici onay gorunumu (Esc = Vazgec, varsayilan odak Vazgec, geri sayim).
- [ ] AB-014 DetailsWindow (Oturumlar, Kalintilar, Portlar, Etkinlik + disa aktar/sil, Ayarlar, Hakkinda),
  Settings.cs (settings.json), state.json (oturum tepe bellegi -> kapasite).
- [ ] AB-015 publish (fd + standalone), %LOCALAPPDATA%\Programs\AgentBar'a MSIX disindan kurulum ve deneme,
  README kurulum/guvenlik/kaldirma, ci.yml release job, push.
- Kullanici 2026-11-30: "uygulamanin tamamini yap, her adimda sorma". Her adim commit, sonda push.

## Son oturum (2026-11-30)
PRD yazildi. Kaynak: Desktop taslagi + limitbar-win kodu (StripWindow, PanelWindow, Ui, Spawn, Store).
Proje kuruldu: AGENTS.md + CLAUDE.md (gitignore'da), README, LICENSE (Apache-2.0), .gitignore (LimitBar'dan).
M0 (AB-001..008) bitti; M1'den AB-009 serit bitti. Ekran yakalama betigi scratchpad'de (strip-shot.ps1:
yalniz serit dikdortgeni, PowerShell'de FindWindowEx'e $null gecmez, EnumWindows kullan).

## Siradaki adim
- AB-010 panel: limitbar-win PanelWindow.cs (328 px kart, yerlesim) + StripWindow hover/tikla/disari-tikla
  (Track, ClearClicks, MousePressed) kopyala-uyarla. Bolumler: sistem (RAM/CPU/commit Track), oturumlar (satir
  ici agac), servisler, portlar, alt satir (girişte baslat, cikis). Panel acikken Watcher.Interval 2 sn.
  Acik temayi ve "ajan yok" durumunu da ekran goruntusuyle dogrula.
- Calisan surec: AgentBar.exe (src\AgentBar\bin\Release\...) MSIX disinda acik birakildi; derlemeden once
  `Stop-Process -Name AgentBar`.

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
