# AgentBar - Ürün Gereksinimleri Dokümanı (PRD)

> **AI coding agent'ları için görev çubuğunda çalışan denetleyici**
> Sürüm: 2.0 (bar arayüzü) | Tarih: 30.11.2026 | Durum: Geliştirme öncesi taslak
> Platform: Windows 10/11 x64 | Dil: Türkçe + İngilizce
> Ürün sahibi: Umut Çelik · [X @umutc6230](https://x.com/umutc6230) · [GitHub umutc6230](https://github.com/umutc6230)

Bu doküman iki kaynaktan üretildi:

1. `Desktop\AgentWatch_PRD.md` (v1.0 taslağı: Tauri + React dashboard). Güvenlik çekirdeği, kimlik modeli,
   kalıntı puanlaması ve kabul kriterleri büyük ölçüde korundu.
2. `projects\limitbar-win` (winlimitbar): görev çubuğu şeridi, hover paneli, Job Object, ACL güven
   kontrolü ve tema kodu. **AgentBar arayüzü ve davranışı LimitBar ile aynı kalıbı izler.**

v1.0 taslağından neyin neden değiştiği Bölüm 19'da.

---

## 0. Öncelik ve dil sözlüğü

| Öncelik | Anlam |
|---|---|
| P0 | MVP yayınından önce zorunlu |
| P1 | İlk kararlı sürüm (v1) |
| P2 | Genişletme |

**MUST** = zorunlu, **SHOULD** = güçlü öneri, **MAY** = isteğe bağlı. Sayısal eşikler hedeftir, benchmark
sonucu değildir.

## 1. Özet

AgentBar, Claude Code, Codex, OpenCode, Gemini CLI gibi AI coding agent'larının bilgisayarda bıraktığı
süreçleri, portları ve kaynak tüketimini **görev çubuğundaki küçük bir şeritten** gösterir. Tek bakışta: kaç
ajan açık, ne kadar RAM yiyorlar, kalıntı aday var mı, onay bekleyen var mı. Fareyi üstüne getirince LimitBar
ile aynı tasarımda bir panel açılır: oturumlar, süreç ağacı, portlar, kalıntı adayları ve güvenli kapatma.

Denetleyici kendisi bir LLM değildir. Tespit ve karar deterministik kuraldır. Hiçbir süreç kullanıcı onayı
olmadan kapatılmaz; sadece uzun süre sessiz kaldığı için hiçbir şey "takıldı" sayılmaz.

## 2. Problem

AI coding agent'ları terminal, shell, Node/Python çalışma zamanları, dev server'lar, test süreçleri, MCP
sunucuları ve yerel model sunucularıyla birlikte çalışır. Ajan kapanınca bunların bir kısmı yaşamaya devam
eder: açık kalan `vite` portu, sahipsiz `node.exe`, unutulan Playwright Chromium'u, gereksiz MCP sunucusu.
Birden fazla ajan aynı projede çalışırsa port ve dosya çakışması oluşur.

Görev Yöneticisi süreçleri gösterir ama **hangi sürecin hangi ajan oturumuna ve projeye ait olduğunu**
göstermez. 20 tane `node.exe` arasından hangisinin güvenle kapatılabileceği belli değildir.

Bu bilgi sürekli açık bir pencerede değil, göz ucuyla bakılan bir yerde lazım: görev çubuğunda.

## 3. Hedefler ve hedef dışı

### 3.1 Hedefler

- G1: Açık ajan oturumlarını ve süreç ağaçlarını kanıtla birlikte göstermek.
- G2: Ajan kapandıktan sonra kalan süreç/port adaylarını gerekçesiyle göstermek.
- G3: Ajanların toplam CPU/RAM tüketimini ve yeni oturum için yaklaşık kapasiteyi göstermek.
- G4: Kullanıcı onayıyla, kimliği yeniden doğrulanmış tek bir hedefi güvenle kapatmak.
- G5: Denetleyicinin kendisinin hafif olması (Bölüm 12): izlediği ajanlardan daha çok kaynak yememesi.

### 3.2 Hedef dışı (MUST NOT)

- Antivirüs, EDR, firewall veya genel sistem temizleyicisi olmak.
- Sohbet içeriğini, prompt'u, düşünce zincirini, terminal çıktısını, kaynak kodu okumak.
- TLS trafiğini çözmek, API anahtarı/token/cookie/Credential Manager okumak, tuş kaydı tutmak.
- Başka süreçlere kod enjekte etmek, ajanın kendi izin sistemini atlatmak, onayı otomatik vermek.
- Otomatik `git reset/clean`, proje dosyası silme, paket kaldırma, başka kullanıcının süreçlerini kapatma.
- Zamanlanmış otomatik kill veya tek tıkla toplu temizlik (MVP'de hiç yok).
- Token/limit takibi: **LimitBar zaten yapıyor.** AgentBar bunu tekrar etmez (Bölüm 7.12).

## 4. Ürün ilkeleri

1. **Önce gözlem, sonra öneri, en son müdahale.** Tarama hiçbir şeyi kendiliğinden kapatmaz.
2. **Deterministik çekirdek.** Sınıflandırma ve eylem kararı kuraldır; LLM yalnızca P2'de, kapalı varsayılan,
   açıklama katmanıdır.
3. **Kanıtla uyarı.** Her uyarıda kaynak, zaman, güven seviyesi ve gerekçe görünür.
4. **Bilinmeyen bilinmeyendir.** Ölçülemeyen değer 0 gösterilmez; LimitBar'daki gibi tire ile gösterilir.
5. **Yerel ve en az yetki.** Ağ isteği yok, telemetri yok, yönetici yetkisi yok.
6. **Göz ucu arayüzü.** Şerit tek bakışta okunur; ayrıntı panelde, nadir iş ayrı pencerede.

## 5. Kullanıcılar ve hikâyeler

| Persona | İhtiyaç |
|---|---|
| Tek geliştirici | Aynı makinede Claude Code/Codex/OpenCode oturumlarını görmek |
| 8-16 GB RAM'li geliştirici | Yeni oturum açmadan önce kapasiteyi görmek |
| Paralel ajan kullanan | Aynı projede çalışan ajanları ve port çakışmasını görmek |
| Yerel model kullanıcısı | Ollama'yı ajanlardan ayrı, paylaşılan servis olarak görmek |

| ID | Hikâye | Öncelik |
|---|---|---|
| US-01 | Görev çubuğuna bakınca kaç ajanın açık olduğunu görmek istiyorum. | P0 |
| US-02 | Şeridin üstüne gelince oturumları, CPU/RAM'i ve süreç ağacını görmek istiyorum. | P0 |
| US-03 | Ajan kapandıktan sonra kalan süreç adaylarını nedenleriyle görmek istiyorum. | P0 |
| US-04 | Kapatmadan önce neyin kapanacağını, hangi portun boşalacağını görmek istiyorum. | P0 |
| US-05 | Yeni oturum açabilecek RAM'im var mı, yaklaşık görmek istiyorum. | P0 |
| US-06 | Açık localhost portlarının hangi oturuma ait olduğunu görmek istiyorum. | P0 |
| US-07 | Claude Code onay beklerken şeritte işaret görmek istiyorum. | P1 |
| US-08 | Aynı projede iki ajan çalışınca uyarı almak istiyorum. | P1 |
| US-09 | WSL içindeki ajanları da görmek istiyorum. | P1 |
| US-10 | Yaptığım müdahalelerin geçmişini görmek, dışa aktarmak ve silmek istiyorum. | P0 |

## 6. Arayüz (LimitBar kalıbı)

### 6.1 Yerleşim ve davranış (LimitBar ile aynı, MUST)

| Davranış | Kural | LimitBar kaynağı |
|---|---|---|
| Konum | Görev çubuğunda, bildirim alanının (`TrayNotifyWnd`) hemen solunda; dikey görev çubuğunda ortalanmış, 28 px yükseklik | `StripWindow.Position`, `Native.Taskbar` |
| Pencere tipi | Şeffaf, kenarsız, `WS_EX_TOOLWINDOW` + `WS_EX_NOACTIVATE`, topmost; görev çubuğunda düğme yok, odak çalmaz | `Native.MakeToolWindow` |
| Üstte kalma | 250 ms zamanlayıcıyla yeniden konumlanır (Explorer yeniden başlasa da) | `keepOnTop` |
| Hover | Fare şeride girince panel açılır; çıkış 50 ms imleç yoklamasıyla izlenir (WPF `MouseLeave` aktiflenmeyen pencerede güvenilmez) | `hover` + `Track()` |
| Tıklama | Tıklama paneli sabitler; tekrar tıklama ya da dışarı tıklama kapatır | `Clicked()`, `clickClosed` |
| Sağ tık | Menü: Şimdi tara, Ayrıntılar..., Ayarlar..., Bildirimleri sustur (1 saat), Hakkında, Çıkış | `AboutMenu()` |
| Panel yönü | Görev çubuğu altta ise yukarı, üstte ise aşağı, dikeyse yana açılır; çalışma alanından taşmaz | `PanelWindow.Place` |
| Tema | Windows açık/koyu temasını izler, `UserPreferenceChanged` ile anında değişir | `Theme.Reload` |
| Native dialog | `MessageBox` yok. Onay ve hata panel içinde ya da uygulamanın kendi penceresinde | BRAIN-POLICY |

### 6.2 Şeritte ne görünür

Şerit en fazla ~180 px genişlikte kalır. Soldan sağa:

| Görünen | Anlam |
|---|---|
| Ajan işareti (Claude/Codex/OpenCode/Gemini/Ollama logosu) | O ajandan en az bir canlı oturum var |
| İşaretin yanında küçük sayı `2` | O ajandan 2 oturum açık (1 ise sayı yok) |
| İşaret %50 soluk | Tüm oturumları `IDLE_CANDIDATE` (uzun süre düşük aktivite; takıldı demek değil) |
| İşaretin sağ üstünde turuncu nokta | Doğrulanmış onay bekleme (`INPUT_REQUIRED`, yalnız hook'lu ajanlarda, P1) |
| `3.8G` | Ajan süreçlerinin private bytes toplamı (fiziksel RAM değil, panelde açıklanır) |
| `3.8G` turuncu / kırmızı | Kullanılabilir RAM rezervin 2 katının / rezervin altında (Bölüm 7.4) |
| Süpürge işareti + `7` (turuncu) | 7 kalıntı adayı; 0 ise hiç görünmez |
| üst simge `!` | Toplayıcı kısmen çalışıyor (erişim hatası, kayıp örnek); ayrıntı panelde |
| Yalnız soluk AgentBar işareti | Hiç ajan yok; şerit kaybolmaz ki menüye ulaşılsın |
| 5'ten fazla ajan tipi | İşaretler yerine `6 ajan` metni |

Renk tek başına bilgi taşımaz: her renkli durumun panelde metni ve `AutomationProperties.Name` karşılığı
vardır (ekran okuyucu: "3 ajan, 3,8 GB, 7 kalıntı adayı").

```text
Görev çubuğu (sağ taraf, temsili):
... [ (C)2 (X) (O)  3.8G  ⌫7 ]  ^  TR  🔊  14:02
       │    │   │     │     └ kalıntı adayı
       │    │   │     └ ajan RAM toplamı (private bytes)
       │    │   └ OpenCode
       │    └ Codex (soluk = boşta adayı)
       └ Claude Code, 2 oturum
```

### 6.3 Hover paneli

Kart genişliği LimitBar ile aynı: **328 px**, köşe 16 px, gölge, yarı saydam arka plan (`Theme.PanelBackground`).
Yükseklik içeriğe göre, en fazla çalışma alanının %80'i; aşarsa bölümler kendi içinde kayar. Her bölüm
arasında LimitBar'daki ince ayraç (`Hairline`). Değerler panel açıkken 2 sn'de bir yenilenir.

```text
┌────────────────────────────────────────┐
│ (göz) AgentBar        2 sn önce [Tara]│
├────────────────────────────────────────┤
│ RAM   ██████████░░░░░░  8.2 / 16 GB boş │
│ CPU   ███░░░░░░░░░░░░░  %12             │
│ Commit ██████░░░░░░░░░  21 / 40 GB      │
│ Yeni oturum: ~2 (orta güven, 18 örnek)  │
├────────────────────────────────────────┤
│ OTURUMLAR                     CPU   RAM │
│ (C) Claude Code · proje-a     %4   720M │
│     Çalışıyor · 42 dk · managed         │
│   ▸ claude.exe                          │
│     ├ bash.exe                          │
│     └ node.exe  vite  :5173             │
│ (C) Claude Code · proje-b     %0   510M │
│     Onay bekliyor · hook                │
│ (X) Codex · ?                 %1   480M │
│     Bilinmiyor · observed               │
├────────────────────────────────────────┤
│ KALINTI ADAYLARI (2)                    │
│ node.exe · :3000          yüksek ilişki │
│   Kök oturum 6 dk önce kapandı [İncele] │
│ chrome.exe (headless) ×4    orta ilişki │
│   Playwright, kök kapandı      [İncele] │
├────────────────────────────────────────┤
│ PORTLAR                                 │
│ :5173 node  Claude/proje-a   loopback   │
│ :3000 node  (kalıntı)        loopback   │
│ :8080 python Codex          ⚠ 0.0.0.0   │
├────────────────────────────────────────┤
│ Girişte başlat (o)   Ayrıntılar   Çıkış │
└────────────────────────────────────────┘
```

Bölüm kuralları:

- **Başlık:** son başarılı tarama yaşı; toplayıcı kısmen çalışıyorsa altında tek satır neden
  ("12 sürece erişilemedi, değerler eksik").
- **Sistem:** RAM, CPU, commit çubukları LimitBar'ın `Track` bileşeniyle. Kapasite satırı tahmin
  yapılamıyorsa "Yeni oturum: tahmin için yeterli veri yok" yazar, sayı uydurmaz.
- **Oturumlar:** satıra tıklayınca süreç ağacı satır içinde açılır (en fazla 8 düğüm, fazlası "+3 daha").
  Paylaşılan süreç `paylaşılan` etiketiyle gösterilir. Satır sağ tıkı: "Pencereye git" (P1),
  "Durdur..." (yalnız managed veya nazik kapatma destekleyen oturum).
- **Kalıntı adayları:** en çok 3 satır, fazlası "Tümü (7)" ile Ayrıntılar penceresinde. Korumalı hedef
  kilit simgesi ve nedeniyle görünür, kapat düğmesi yoktur.
- **Portlar:** yalnız ajan ağacına ya da kalıntıya bağlı dinleyen portlar. Loopback dışı bağlantı
  (`0.0.0.0`, `::`, LAN IP) uyarı simgesiyle; tooltip: "Tüm arayüzlerde dinliyor. Firewall durumu bilinmiyor;
  internete açık olduğu anlamına gelmez."
- **Alt satır:** Girişte başlat anahtarı (LimitBar `Toggle`, HKCU Run), Ayrıntılar, Çıkış.
- **Ürün sahibi** satırı Hakkında görünümünde (sağ tık > Hakkında) ve README'de.

### 6.4 Panel içi onay görünümü (müdahale)

"İncele" ya da "Durdur..." tıklanınca panel sabitlenir (hover çıkışıyla kapanmaz) ve içeriği onay görünümüne
geçer. Native dialog yoktur.

```text
┌────────────────────────────────────────┐
│ ← Geri            Süreci kapat          │
├────────────────────────────────────────┤
│ node.exe  PID 12345                     │
│ Başlangıç 13:58:02 · C:\...\proje-a     │
│                                         │
│ Neden aday:                             │
│  + Doğrulanmış soy: claude.exe → node   │
│  + Kök oturum 6 dk önce kapandı         │
│  + Proje dizini eşleşmesi               │
│  İlişki: 85 / 100 (yüksek)              │
│                                         │
│ Kapanacaklar: node.exe, esbuild.exe     │
│ Boşalacak port: 3000                    │
│ Yöntem: önce Ctrl+C, 5 sn yanıt yoksa   │
│ zorla kapatma için ikinci onay istenir  │
│                                         │
│ ⚠ Geri alınamaz. Kaydedilmemiş iş       │
│   kaybolabilir.                         │
│                                         │
│ Plan 52 sn geçerli                      │
│              [Vazgeç]   [Kapat]         │
└────────────────────────────────────────┘
```

- Sonuç aynı görünümde: `kapandı / kısmen / başarısız / engellendi / süresi doldu / zaten kapanmıştı`.
  Kapanmayan alt süreçler ayrıca listelenir; başarısızlık gizlenmez.
- Zorla kapatma ayrı ikinci onaydır; hard guard'ı hiçbir onay aşamaz.
- Klavye: Esc = Vazgeç, Enter odaktaki düğme. Varsayılan odak **Vazgeç**'tedir.

### 6.5 Ayrıntılar penceresi

Nadiren açılan, normal (aktiflenebilen) bir pencere; LimitBar `SettingsWindow` kalıbı, kodla kurulan UI.
Hedef 720x520, en küçük 560x420. Sekmeler:

| Sekme | İçerik | Öncelik |
|---|---|---|
| Oturumlar | Tüm oturumlar, filtre (ajan, durum, kaynak), tam süreç ağacı, kanıt listesi | P0 |
| Kalıntılar | Tüm adaylar, puan dökümü, korumalılar ayrı | P0 |
| Portlar | Tüm TCP dinleyen / UDP bağlı uç noktalar, sahip süreç, adres sınıfı | P0 |
| Etkinlik | Müdahale denetim kaydı (audit), uyarı geçmişi, arama, JSON/CSV dışa aktar, geçmişi sil | P0 |
| Ayarlar | Ajan adaptörleri aç/kapa, kullanıcı tanıma kuralı (deneme modu), koruma listesi, örnekleme profili, bildirimler, saklama süresi, hook kurulumu (P1), dil | P0 |
| Projeler | İzlenen proje kökleri, olası çakışmalar | P1 |
| Hakkında | Sürüm, lisans, ürün sahibi + X ve GitHub linkleri, veri klasörünü aç | P0 |

### 6.6 Bildirim

Windows toast yerine **uygulamanın kendi küçük bildirim kartı**: şeridin üstünde 280 px genişlikte, 6 sn
sonra kaybolan, tıklanınca ilgili panel bölümünü açan bir kart. Kurallar:

- Aynı olay için tekrar bildirim yok (dedup anahtarı), tür başına 10 dk bekleme, "1 saat sustur".
- Bildirim türleri: yeni kalıntı adayı (P0), RAM rezerv altı (P0), doğrulanmış onay bekleme (P1),
  aynı projede ikinci ajan (P1).
- Tam ekran uygulama/oyun açıkken ve Windows "Odaklanma" açıkken gösterilmez (P1:
  `SHQueryUserNotificationState`).

### 6.7 Görsel dil

- Font: `Segoe UI Variable Text, Segoe UI` (LimitBar `Theme.Font`). Şerit sayıları 12 px, üst simgeler 8.5 px.
- Renkler LimitBar `Theme` paletinden: `Primary`, `Secondary`, `Tertiary`, `Hot` (kırmızı), `Accent` (mavi).
  Yeni: `Warn` turuncu (açık `#FF9500`, koyu `#FF9F0A`). Ajan işaretleri LimitBar `Marks` (simple-icons CC0);
  OpenCode ve Ollama işaretleri lisansı uygun kaynaktan eklenir.
- Açık ve koyu temada WCAG AA kontrast. Animasyon yok; "hareketi azalt" ayarına gerek kalmaz.
- Türkçe/İngilizce metinler tek sözlük dosyasında; sayı ve saat biçimi sistem diline göre.

### 6.8 Boş ve hata durumları

| Durum | Görünen |
|---|---|
| Hiç ajan yok | Şerit: soluk AgentBar işareti. Panel: "Açık ajan yok. Son kalıntı taraması: temiz." |
| İlk örnek henüz alınmadı | CPU yerine tire, "Ölçülüyor..." |
| Sürece erişim reddedildi | O alan tire, satırda kilit simgesi, tooltip "Erişim yok (başka kullanıcı ya da yükseltilmiş süreç)" |
| Toplayıcı çöktü/yavaşladı | Şeritte `!`, panel başlığında neden ve son başarılı örnek zamanı |
| Audit yazılamıyor | Tüm kapat düğmeleri pasif: "Denetim kaydı yazılamıyor, müdahale kapalı" |
| Görev çubuğu bulunamadı (Explorer yeniden başlıyor) | Şerit gizlenir, 250 ms döngüde yeniden konumlanır |

## 7. Fonksiyonel gereksinimler

### 7.1 Ajan keşfi

- **FR-D01 (P0):** Süreç envanteri tek bir `NtQuerySystemInformation(SystemProcessInformation)` çağrısıyla
  alınır: PID, parent PID, oluşturulma zamanı, imaj adı, CPU zamanları, working set, private bytes. Süreç
  başına handle açılmaz. Kimlik anahtarı `(pid, creation_time)`; PID tek başına kullanılmaz.
- **FR-D02 (P0):** Yalnız aday süreçler için (bilinen imaj adları + ajan ağacındaki süreçler) ek bilgi
  `PROCESS_QUERY_LIMITED_INFORMATION` ile alınır: tam yol (`QueryFullProcessImageName`), komut satırı
  (`NtQueryInformationProcess`, `ProcessCommandLineInformation`, Windows 8.1+; PEB okuma ya da enjeksiyon
  yok). Komut satırı yalnız bellekte işaret çıkarmak için kullanılır, saklanmaz, loglanmaz.
- **FR-D03 (P0):** Yalnız imaj adına (`node.exe`, `python.exe`, `powershell.exe`) bakarak ajan ilan
  edilmez. Ajan tespiti adaptör imzasıyla yapılır (Bölüm 8).
- **FR-D04 (P0):** Oturum kaynağı ayrı gösterilir: `managed` (AgentBar başlattı, P1), `observed`
  (dışarıda başladı, kanıtla eşlendi), `unclassified` (yetersiz kanıt; ajan sayılmaz).
- **FR-D05 (P0):** Adaptör tek tek kapatılabilir. Kullanıcı kendi kuralını ekleyebilir (imaj adı + yol +
  komut satırı işareti); kural önce deneme modunda eşleşmeleri gösterir. Kullanıcı kuralı korumaları
  gevşetemez.

### 7.2 Oturum durumları

| Durum | Kanıt | Öncelik |
|---|---|---|
| `DISCOVERED` | Süreç bulundu, ilişki kesinleşmedi | P0 |
| `RUNNING` | Canlı kök süreç ve CPU/IO aktivitesi ya da hook olayı | P0 |
| `IDLE_CANDIDATE` | 10 dk'dan uzun süre ağaçta CPU < %0,5; **kesin boşta değil** | P0 |
| `INPUT_REQUIRED` | Yalnız doğrulanmış hook olayıyla (Claude Code `Notification`) | P1 |
| `EXITED` | Kök sürecin çıkışı gözlendi | P0 |
| `RESIDUE_CANDIDATE` | Çıkıştan sonra ilişkili canlı süreç kaldı | P0 |
| `UNKNOWN` | Erişim kesildi ya da durum belirlenemiyor | P0 |

Hook yoksa "Onay bekliyor" asla gösterilmez; `RUNNING` ya da `IDLE_CANDIDATE` kalır.

### 7.3 Süreç ağacı ve sahiplik

- **FR-P01 (P0):** Ağaç parent PID ile kurulur. Windows ölü ebeveynin PID'ini çocuğa yeniden atamaz;
  bu yüzden **çocuğun oluşturulma zamanı ebeveyninkinden önceyse ilişki kurulmaz** (PID yeniden kullanılmış).
- **FR-P02 (P0):** Her süreç `owned`, `associated`, `shared`, `unknown`, `protected` sınıfından birini alır.
  İki oturumda görülen süreç toplam RAM'de bir kez sayılır, iki oturumda da `paylaşılan` etiketi taşır.
- **FR-P03 (P0):** `conhost.exe`, `OpenConsole.exe` ve terminal süreçleri (Windows Terminal, VS Code)
  ağaçta gösterilir ama kalıntı sayılmaz; terminal ajanın ebeveyni olabilir, çocuğu değildir.
- **FR-P04 (P1):** AgentBar'tan başlatılan (managed) oturumlar Job Object'e alınır (LimitBar `Child`
  kalıbı) ama `KILL_ON_JOB_CLOSE` **kapalıdır**: AgentBar kapanınca ajan ölmez. Dışarıda başlamış süreç
  sonradan job'a alınmaz.
- **FR-P05 (P0):** Erişim hatası ya da tarama sırasında kapanan süreç hata sayılmaz; `unknown` işaretlenir.

### 7.4 Kaynak ve kapasite

- **FR-R01 (P0):** Sistem: toplam/kullanılabilir RAM (`GlobalMemoryStatusEx`), commit kullanımı/limiti
  (`GetPerformanceInfo`), toplam CPU. Ajan: süreç başına working set ve private bytes. Panel tooltip'i
  "private bytes fiziksel RAM değildir; paylaşılan sayfalar sayılmaz" açıklamasını yapar.
- **FR-R02 (P0):** CPU yüzdesi iki örnek arasındaki CPU zamanı farkı / (geçen süre x mantıksal çekirdek).
  İlk örnekte tire.
- **FR-R03 (P0):** Kapasite tahmini:

```text
reserve        = max(1.5 GiB, toplam_fiziksel_ram * 0.15)
kullanilabilir = max(0, bos_fiziksel_ram - reserve)
oturum_basi    = p90(gozlenen_oturum_tepe_private_bytes)   # en az 5 oturum örneği
ek_oturum      = floor(kullanilabilir / oturum_basi)
```

  5'ten az örnek varsa sayı gösterilmez. Commit boşluğu `oturum_basi`'nden azsa ek_oturum = 0 ve uyarı.
  Ollama modeli yüklüyse satıra "yerel model X GB tutuyor" eklenir. Örnek sayısı ve güven satırda yazar.
- **FR-R04 (P0):** Örnekleme profilleri: panel açık 2 sn, kapalı 5 sn, pilde ya da ajan yokken 15 sn.
  Port tablosu 10 sn'de bir. Geçmiş için bellekte 30 dk'lık halka tampon.
- **FR-R05 (P1):** GPU bellek (paylaşılan / ayrılmış ayrı) yalnız ölçülebiliyorsa; ölçülemiyorsa tire.

### 7.5 Kalıntı tespiti

- **FR-C01 (P0):** Kalıntı adayı = bir ajan oturumunun ağacında görülmüş, kök süreç çıktıktan sonra yaşamaya
  devam eden süreç. Windows'ta Unix "zombie" kavramı yoktur; arayüzde "yetim süreç adayı" denir.
- **FR-C02 (P0):** Kök çıktıktan sonra 60 sn bekleme süresi. Bu sürede kapanan süreç aday olmaz.
- **FR-C03 (P0):** İlişki puanı (0-100, kırpılır):

| Kanıt | Puan |
|---|---:|
| Managed job üyeliği | +50 |
| Oluşturulma zamanıyla doğrulanmış soy (ajan kökünden iniyor) | +25 |
| Hook olayı ile açık ilişki (P1) | +25 |
| Proje dizini eşleşmesi | +10 |
| Yalnız imaj adı benzerliği | +5 |
| Başka canlı oturumla paylaşım | -50 |
| Erişim kısıtlı ya da çelişkili kimlik | -40 |

  `0-39 düşük`, `40-69 orta`, `70-100 yüksek`. Yalnız **orta ve yüksek** aday şeritte sayılır. Yüksek puan
  "kapatmak güvenli" demek değildir; hard guard'lar puandan önce çalışır.
- **FR-C04 (P0):** Bilinen paylaşılan servisler (Ollama, Docker Desktop, VS Code, IDE dil sunucuları,
  `ssh-agent`, kullanıcının koruma listesi) hiçbir zaman kalıntı sayılmaz.
- **FR-C05 (P0):** Aday kartı: kök çıkış zamanı, süreç kimliği, son CPU aktivitesi, port, proje, puan
  dökümü, koruma durumu, önerilen adım.
- **FR-C06 (P1):** Geçici dosya kalıntısı yalnız kullanıcının açıkça eklediği dizinlerde, önizleme ile;
  `.git`, kaynak kod, `node_modules`, junction/reparse point hedefleri hariç. Silme yerine Geri Dönüşüm
  Kutusu. Kalıcı silme yok.

### 7.6 Güvenli müdahale

- **FR-A01 (P0):** İki aşama: `Plan` ve `Uygula`. Plan; hedef `(pid, creation_time)`, kapanacak alt süreçler,
  boşalacak portlar, risk ve yöntem içerir, **60 sn** geçerlidir. Uygulamadan hemen önce kimlik ve korumalar
  yeniden doğrulanır; değişmişse işlem engellenir ve audit'e yazılır.
- **FR-A02 (P0) Hard guard'lar (ayarlardan gevşetilemez):**
  - OS kritik süreçleri, `SYSTEM`/başka kullanıcı süreçleri, yükseltilmiş süreçler, AgentBar'un kendisi.
  - Paylaşılan servisler, başka canlı oturuma bağlı süreçler, koruma listesi. İstisna (kullanıcı kararı
    2026-12-22): oturumun kendi başlattığı MCP sunucuları oturumla birlikte kapanır.
  - Düşük ilişki puanlı, kimliği doğrulanamayan ya da oluşturulma zamanı değişen süreçler.
  - Etki alanı bilinmeyen ağaç kapatması.
  - Canlı bir ajanın kök süreci (yalnız managed oturumda "Durdur" ile, ayrı akış).
- **FR-A03 (P0) Yöntem sırası:**
  1. Nazik kapatma: penceresi olan süreçte `WM_CLOSE`; konsol sürecinde Ctrl+C. Ctrl+C için AgentBar
     **kendi yardımcı alt sürecini** (`AgentBar.exe --ctrl-c <pid> <creation_time>`) başlatır; yardımcı
     hedefin konsoluna `AttachConsole` ile bağlanıp `GenerateConsoleCtrlEvent` gönderir. Ana WPF süreci
     hiçbir konsola bağlanmaz.
  2. 5 sn içinde çıkmazsa panel ikinci onay ister: "Zorla kapat (TerminateProcess)".
  3. Ağaç kapatma alttan üste, her düğüm ayrı yeniden doğrulanarak.
- **FR-A04 (P0):** Kapatma sonrası yeniden tarama; sonuç `success / partial / failed / blocked / expired /
  already_exited`. Port hâlâ doluysa "kısmen" denir.
- **FR-A05 (P0):** Audit kaydı yazılamazsa müdahale yapılmaz (fail-closed).
- **FR-A06 (P0):** MVP'de toplu temizlik, zamanlanmış kill ve sessizlik nedeniyle kill yoktur.

### 7.7 Port ve MCP

- **FR-N01 (P0):** `GetExtendedTcpTable(TCP_TABLE_OWNER_PID_ALL)` ve `GetExtendedUdpTable(UDP_TABLE_OWNER_PID)`,
  IPv4 + IPv6. TCP dinleyen, TCP bağlı ve UDP bağlı ayrı.
- **FR-N02 (P0):** Adres sınıfı: loopback (`127.0.0.0/8`, `::1`), joker (`0.0.0.0`, `::`), LAN. Joker ve
  LAN uyarı simgesi alır; "internete açık" iddiası yapılmaz.
- **FR-N03 (P0):** Port kapatılmaz; sahip süreç gösterilir, müdahale 7.6 akışıyla süreç üzerinden yapılır.
- **FR-N04 (P0):** Port çakışması: iki farklı oturumun ağacındaki süreçler aynı portu dinlemeye çalışıyorsa
  ya da kalıntı bir portu tutarken yeni oturumun dev server'ı başka porta kaydıysa bilgi uyarısı (ikinci durum P1).
- **FR-N05 (P1):** MCP sunucusu tespiti: ajan kökünün doğrudan çocuğu olan ve komut satırında bilinen MCP
  işaretleri (`mcp`, `@modelcontextprotocol/`, `npx ... server`) taşıyan süreç `MCP` etiketi alır. Stdio
  MCP port açmayabilir. Birden çok oturumla paylaşılıyorsa kapatma önerilmez.

### 7.8 Hook entegrasyonu (P1)

- **FR-H01:** Claude Code'un belgelenmiş hook olayları (`SessionStart`, `SessionEnd`, `Notification`,
  `Stop`) için hook komutu `AgentBar.exe --hook` olur. Komut stdin'den JSON okur, **yalnız** şu alanları
  tutar: olay adı, `session_id`, `cwd`, olay türü kodu. Bildirim metni, prompt, araç girdisi atılır.
  Olay, aynı kullanıcıya ACL'li bir named pipe (`\\.\pipe\agentbar-<kullanıcı SID>`) ile ana sürece gider;
  ana süreç kapalıysa olay düşer, hook ajanı asla bekletmez (en fazla 300 ms).
- **FR-H02:** Hook kurulumu Ayarlar'dan açık onayla yapılır: `~/.claude/settings.json` önce yedeklenir,
  mevcut hook'lar korunur (üzerine yazılmaz, listeye eklenir), "Kaldır" yedeğe değil yalnız AgentBar
  girdilerini silmeye dayanır. LimitBar'ın `statusLine` ayarına dokunulmaz.
- **FR-H03:** Codex (`notify` ayarı), OpenCode (plugin/event), Gemini CLI hook yüzeyleri **resmi belgelerden
  doğrulanmadan** desteklenmiş sayılmaz; doğrulanana kadar keşif yalnız süreç gözlemiyle yapılır.
- **FR-H04:** Pipe'a gelen olay hiçbir eylem tetikleyemez; yalnız durum ve proje etiketi günceller. Boyut
  sınırı 8 KB, saniyede en fazla 20 olay, `session_id` eşleşmeyen `Notification` reddedilir.

### 7.9 Proje ve çakışma

- **FR-F01 (P0):** Proje etiketi; hook `cwd`'si (P1) ya da managed başlatma dizini (P1) ya da Claude Code
  `~/.claude/projects/<kodlanmış-yol>/` altındaki en son değişen oturum dosyasının **klasör adı ve mtime'ı**
  ile (içerik okunmaz; LimitBar `Store.Activity` kalıbı) düşük güvenle tahmin edilir. Bilinmiyorsa `?`.
- **FR-F02 (P1):** Aynı projede iki canlı oturum: "olası çakışma" bilgisi. Aynı repo ama farklı git worktree
  ise uyarı verilmez.
- **FR-F03 (P1):** İsteğe bağlı dosya izleyici (`FileSystemWatcher`) yalnız kullanıcının seçtiği köklerde;
  `.git`, `node_modules`, `bin`, `obj`, `target`, `.venv` hariç. Dosya içeriği okunmaz. Olay hangi sürecin
  yazdığını kanıtlamaz; arayüz "olası çakışma" der, "X ajanı değiştirdi" demez.
- **FR-F04 (P1):** Git durumu salt okunur; checkout/reset/clean/commit asla yapılmaz.

### 7.10 Güvenlik gözlemleri

- **FR-G01 (P0):** Kural bazlı bilgi uyarıları: ajan ağacında loopback dışı dinleyen port, ajan ağacında
  beklenmedik yükseltilmiş süreç, ajan ağacında `curl`/`powershell -enc` gibi kodlanmış komut işareti (P1).
  Kötü amaçlı yazılım tespiti iddiası yoktur.
- **FR-G02 (P0):** Ortam değişkenleri hiç okunmaz. Komut satırı yalnız bellekte; ekranda gösterilecekse
  anahtar/token kalıpları (`sk-`, `ghp_`, `--token=`, `Bearer`, uzun base64) maskelenir.

### 7.11 Geçmiş, audit, dışa aktarma

- **FR-L01 (P0):** Her plan ve sonucu audit'e yazılır: zaman, eylem, hedef imaj adı + PID + oluşturulma
  zamanı, sonuç, hata kodu. Komut satırı ve yol maskelenir.
- **FR-L02 (P0):** Etkinlik sekmesinden JSON/CSV dışa aktarma (önizlemeli) ve kapsamlı silme
  ("son 24 saat / tümü"), silinen kayıt sayısı gösterilir.

### 7.12 Token ve limitler

- **FR-T01:** AgentBar token/limit ölçmez. LimitBar kuruluysa **P2**'de LimitBar'ın
  `%LOCALAPPDATA%\limitbar\state.json` dosyası salt okunur okunup panelde tek satır ("Claude 5s %23 ·
  Codex %41") gösterilebilir. LimitBar yoksa satır gizlenir.

### 7.13 Komut satırı

| Bayrak | İş |
|---|---|
| `--probe` | Tek tarama yapar, oturum/süreç/port/kalıntı sonucunu JSON yazar (LimitBar `--probe` kalıbı, M0'ın çıktısı) |
| `--hook` | Claude Code hook alıcısı (P1) |
| `--ctrl-c <pid> <ctime>` | Nazik kapatma yardımcısı (iç kullanım) |
| `--version`, `--help` | Sürüm ve yardım; `--help` ürün sahibi satırını içerir |

## 8. Desteklenecek ajanlar

Aşağıdaki imzalar **geliştirme hedefidir**. Her biri gerçek kurulumdan alınmış fixture ile doğrulanmadan
"destekleniyor" yazılmaz.

| Ajan | Windows imzası (doğrulanacak) | Bilinen çocuklar | P0 | P1 |
|---|---|---|---|---|
| Claude Code | `~\.local\bin\claude.exe` (yerel kurulum) ya da `node.exe` + `@anthropic-ai\claude-code\cli.js` (npm) | `bash.exe` (Git Bash), dev server'lar, MCP | Süreç keşfi | Hook olayları |
| Codex CLI | `node.exe` + `@openai\codex\bin\codex.js` → `vendor\...\codex.exe` | sandbox yardımcıları, shell | Süreç keşfi | `notify` (doğrulanacak) |
| OpenCode | `opencode.exe` / npm shim | LSP, MCP | Süreç keşfi | Event yüzeyi (doğrulanacak) |
| Gemini CLI | `node.exe` + `@google\gemini-cli` | MCP | Deneysel | Hook (doğrulanacak) |
| Antigravity `agy`, Grok | LimitBar `Cli.Find` klasörleri | - | Deneysel | - |
| Ollama | `ollama.exe serve`, `ollama app.exe`, runner süreçleri, port 11434 | model runner | **Paylaşılan servis**, kalıntı olmaz | Yüklü model belleği |
| Cline / Roo / Cursor / VS Code | IDE süreci tek başına ajan sayılmaz | - | - | Eklenti entegrasyonu gerekir |
| Özel CLI | Kullanıcı kuralı | - | P0 | - |

**MVP uyumluluk kapısı:** Claude Code, Codex CLI, OpenCode için en az bir güncel sürümde fixture + elle test;
Ollama için paylaşılan servis senaryosu.

Adaptör sözleşmesi (C#, AB-005'te veri tabanlı yapıldı; `src/AgentBar/Agents.cs`):

```csharp
public sealed record Signature(
    string Id, string Name, AgentKind Kind, string[] Images,   // AgentKind: Agent | Service
    string[]? PathHas = null, string[]? CmdHas = null, string[]? CmdNot = null);

AgentMatch? Agents.Match(ProcInfo p, ProcDetail? d);   // ilk eşleşen imza; ImageOnly = zayıf kanıt
```

Yerleşik imzalar ve kullanıcı kuralları (FR-D05) aynı `Signature` kaydıdır; ayrı sınıf yazılmaz. İmza süreç
kapatamaz, yalnız kanıt üretir. Hook, nazik kapatma gibi yetenekler (P1) imzaya alan olarak eklenecek.
Aynı ajanın iç içe süreçleri (npm `codex.js` → `codex.exe`) tek oturumdur; farklı ajan iç içe ise ayrı oturum.

## 9. Mimari

### 9.1 Teknoloji

| Katman | Seçim | Neden |
|---|---|---|
| Uygulama | **C# .NET 8 WPF, kodla kurulan UI (XAML yok)** | LimitBar ile aynı; şerit/panel/tema kodu hazır ve sahada doğrulanmış |
| Native API | P/Invoke (`ntdll`, `kernel32`, `iphlpapi`, `user32`) | Ek bağımlılık yok |
| Depolama | JSON + JSONL (P0), `Microsoft.Data.Sqlite` yalnız gerekirse (P1) | MVP verisi küçük; audit için append-only JSONL yeterli |
| Test | xUnit (LimitBar.Tests kalıbı) | Mevcut altyapı |
| CI | GitHub Actions `windows-latest`: build + test; `v*` etiketinde release | LimitBar workflow'u |
| İsteğe bağlı AI (P2) | Kapalı varsayılan; açılırsa `brain/decisions/2026-11-15-ai-ayarlari-standardi.md` | Tek OpenAI uyumlu istemci, OpenRouter varsayılan, Ollama/LM Studio aynı katmandan |

Tauri + React neden seçilmedi: Bölüm 19, madde 2.

### 9.2 LimitBar'dan yeniden kullanım

| LimitBar dosyası | AgentBar'ta |
|---|---|
| `StripWindow.cs` (`Native.Taskbar`, `MakeToolWindow`, `SetTopmost`, hover/pin) | Şerit penceresi; içerik değişir, davranış aynı |
| `PanelWindow.cs` (kart, gölge, yerleşim, `Hairline`, `Toggle`) | Panel iskeleti; bölümler yeni |
| `Ui.cs` (`Theme`, `Marks`, `Track`) | Tema, ajan işaretleri, çubuklar; `Warn` rengi eklenir |
| `Spawn.cs` (`Child` Job Object, `Cli.Trusted` ACL kontrolü, `Paths`) | Managed başlatma (P1), atomik yazım, veri klasörü |
| `Settings.cs`, `SettingsWindow.cs` | Ayarlar sekmesi kalıbı |
| `Program.cs` (`--probe`, `AttachConsole` çıktısı, tek örnek) | CLI bayrakları |

**Paylaşım biçimi: kopyala-uyarla (karar 2026-11-30, ürün sahibi).** Dosyalar AgentBar reposuna kopyalanır,
namespace `AgentBar` olur, iki uygulama bağımsız sürümlenir. Kopyalanan her dosyanın başına tek satır kaynak
notu yazılır (`// limitbar-win <commit> StripWindow.cs'ten uyarlandı`), böylece LimitBar'da düzeltilen bir
şerit/konum hatası AgentBar'a elle taşınabilir. AgentBar Apache-2.0'dır; kopyalanan dosyalar MIT olarak
kalır ve lisans metinleri `THIRD_PARTY_NOTICES.md`'de durur (Bölüm 18).

### 9.3 Bileşenler

```mermaid
flowchart LR
    A[Collector<br/>NtQuerySystemInformation<br/>GetExtendedTcp/UdpTable<br/>GlobalMemoryStatusEx] --> B[Correlator<br/>soy, adaptör kanıtı, paylaşım]
    H[Hook pipe P1] --> B
    B --> C[Session store<br/>durum makinesi]
    B --> D[Residue engine<br/>puan + hard guard]
    C --> E[Snapshot]
    D --> E
    E --> F[Strip]
    E --> G[Panel]
    G --> P[Planner]
    P --> Q[Panel içi onay]
    Q --> X[Executor<br/>yeniden doğrula, WM_CLOSE / Ctrl+C yardımcısı / Terminate]
    X --> L[(audit.jsonl)]
    X --> A
```

### 9.4 Çalışma modeli

- Tek süreç. Toplayıcı arka plan iş parçacığında zamanlayıcıyla çalışır, sonucu değişmez (immutable)
  `Snapshot` olarak UI iş parçacığına verir (LimitBar `Store.Changed` kalıbı). UI saniyede en fazla bir kez
  yeniden çizilir.
- Tarama sürerken yeni tarama başlamaz (LimitBar `SemaphoreSlim queue`).
- Tek örnek: ikinci `AgentBar.exe` açılırsa çıkar (named mutex).
- Kapanışta yalnız izleme durur; hiçbir ajan ya da alt süreç kapanmaz.
- Yeniden açılışta eski oturum kayıtları `(pid, creation_time)` ile yeniden doğrulanır; tutmayan kayıt
  geçmişe taşınır.

### 9.5 WSL (P1)

Opt-in, dağıtım bazlı, salt okunur: yalnız **çalışan** dağıtımda `wsl.exe -d <ad> -e ps -eo ...` 30 sn'de bir.
Kapalı dağıtım taranmak için başlatılmaz. Kimlik `(dağıtım, boot_id, pid, başlama)`. `vmmem`/`VmmemWSL`
toplamı ile Linux süreçleri çift sayılmaz. Docker, SSH, bulut ajanları P2.

## 10. Veri ve depolama

Veri klasörü: `%LOCALAPPDATA%\agentbar\` (tek exe kararı, Bölüm 16).

| Dosya | İçerik | Saklama |
|---|---|---|
| `settings.json` | Ayarlar, adaptör aç/kapa, kullanıcı kuralları, koruma listesi | Kalıcı |
| `state.json` | Açık oturumların `(pid, ctime)` kimliği, oturum tepe bellek örnekleri (kapasite için) | Atomik yazım, açılışta yeniden doğrulanır |
| `audit.jsonl` | Müdahale planları ve sonuçları | 30 gün, ayarlanabilir; yazım `FlushToDisk` |
| `history.jsonl` | Oturum başlangıç/bitiş, uyarılar | 14 gün |
| `logs\` | Tanılama (maskelenmiş) | 7 gün, 10 MB |

Toplam bütçe 50 MB; dolunca önce geçmiş kırpılır, audit sessizce silinmez. Saklanmayanlar: komut satırı,
ortam değişkenleri, prompt, kaynak kod, dosya içeriği.

## 11. Güvenlik, gizlilik, tehdit modeli

| Tehdit | Kontrol |
|---|---|
| PID yeniden kullanımı / TOCTOU | `(pid, creation_time)`, 60 sn plan ömrü, uygulamadan hemen önce yeniden doğrulama, mümkünse handle'ı plan boyunca açık tutma |
| Yanlış süreç kapatma | Hard guard, paylaşım tespiti, tek hedef, açık onay, varsayılan odak Vazgeç, fail-closed |
| Sahte hook olayı | Kullanıcı SID'li ACL'li pipe, boyut/hız sınırı, olay eylem tetikleyemez |
| Komut satırındaki sırlar | Saklanmaz; gösterimde maskelenir; dışa aktarma önizlemeli |
| Yetki yükseltme | Normal kullanıcı; yükseltilmiş yardımcı yok; yükseltilmiş süreçlere dokunulmaz |
| Ctrl+C yardımcısının kötüye kullanımı | Yardımcı yalnız ana süreç tarafından başlatılır, hedefi `(pid, ctime)` ile kendisi de doğrular, başka iş yapmaz |
| Hook kurulumunun ayarları bozması | Yedek, ekle-kaldır (üzerine yazma yok), JSON doğrulaması |
| İstemsiz ağ erişimi | Ağ kodu yok; P2 AI açılırsa yalnız kullanıcının seçtiği uç nokta, anahtar OS kasasında |
| LLM prompt injection (P2) | LLM eylem yetkisi yok, çıktı "AI önerisi" etiketiyle salt metin |
| Tedarik zinciri | NuGet bağımlılığı yok ya da sürümü sabit; release'te SHA256SUMS |

## 12. Fonksiyonel olmayan gereksinimler

Referans profil: Windows 11 x64, Ryzen 7 5700U sınıfı, 16 GB RAM, 3 aktif ajan, 300-500 süreç.

| Metrik | Hedef | Ölçüm |
|---|---|---|
| Boşta CPU (panel kapalı) | ortalama ≤ %0,5 | 10 dk, ısınma sonrası |
| Panel açık CPU | ortalama ≤ %2 | 3 ajan, 10 dk |
| Private bytes | ≤ 60 MB | 1 saat çalışma sonrası |
| Exe boyutu | framework bağımlı ≤ 1 MB | `dist\` |
| Tek tarama süresi | p95 ≤ 50 ms (port dahil ≤ 100 ms) | `--probe` 30 çalıştırma |
| Yeni sürecin şeritte görünmesi | p95 ≤ 6 sn (panel kapalı) | 50 olay |
| Panel açılma | ≤ 150 ms | hover'dan çizime |
| 24 saat | çökme yok, bellek sürekli büyümüyor | soak testi |
| Ağsız | tüm P0 çalışır | ağ kapalı test |
| Tespit doğruluğu | fixture setinde precision ≥ %95, recall ≥ %90 | etiketli fixture |
| Yanlış kapatma | korumalı fixture'larda 0 | güvenlik testleri |

Hedef aşılırsa ölçüm tanımı değiştirilmez; örnekleme veya çizim iyileştirilir.

## 13. Kabul kriterleri

| ID | Ölçüt | Öncelik |
|---|---|---|
| AC-01 | Claude Code açıkken şeritte Claude işareti, panelde oturum ve kök süreç görünür. | P0 |
| AC-02 | Sıradan bir `node server.js` ajan ağacında değilse ajan sayılmaz. | P0 |
| AC-03 | Ajanın başlattığı dev server panelde ağaçta ve Portlar'da aynı oturuma bağlı görünür. | P0 |
| AC-04 | Kök kapanıp çocuk yaşarsa 60 sn sonra kanıtlı aday görünür, şeritte sayı artar. | P0 |
| AC-05 | Çocuk başka canlı oturumla paylaşılıyorsa kapat düğmesi yok, neden yazıyor. | P0 |
| AC-06 | Onay verilmeden hiçbir süreç kapanmaz. | P0 |
| AC-07 | Onaydan sonra hedefin `creation_time`'ı değişirse işlem engellenir, audit'e yazılır. | P0 |
| AC-08 | 60 sn'yi geçen plan uygulanmaz. | P0 |
| AC-09 | Erişim reddedilen süreç çökme olmadan tire ve kilitle görünür. | P0 |
| AC-10 | Bir süreç iki oturumdaysa toplam RAM'de bir kez sayılır. | P0 |
| AC-11 | 5'ten az örnekte kapasite sayısı gösterilmez. | P0 |
| AC-12 | Audit yazılamazsa kapat düğmeleri pasiftir. | P0 |
| AC-13 | AgentBar kapatılınca hiçbir ajan ya da alt süreç kapanmaz. | P0 |
| AC-14 | Yeniden açılışta eski PID kayıtları yeniden doğrulanır; yeniden kullanılmış PID eşleşmez. | P0 |
| AC-15 | Komut satırında `sk-...` içeren fixture log ve dışa aktarımda maskelenir. | P0 |
| AC-16 | Hook yokken "Onay bekliyor" hiç gösterilmez. | P0 |
| AC-17 | Ollama, ajan kapandıktan sonra kalıntı sayılmaz. | P0 |
| AC-18 | Şerit dikey/üst/alt görev çubuğunda ve %100/%150 DPI'da doğru konumlanır. | P0 |
| AC-19 | Açık ve koyu temada şerit ve panel okunur (ekran görüntüsüyle doğrulanır). | P0 |
| AC-20 | Hiçbir yerde `MessageBox` çağrısı yok. | P0 |
| AC-21 | Claude Code onay isteyince 2 sn içinde şeritte turuncu nokta çıkar. | P1 |
| AC-22 | Eşleşmeyen `session_id`'li ya da 8 KB'yi aşan pipe olayı reddedilir. | P1 |
| AC-23 | Kapalı WSL dağıtımı taranmak için başlatılmaz. | P1 |

## 14. Test stratejisi

- **Birim:** kimlik eşleştirme, soy doğrulama (ctime kuralı), puanlama, hard guard, kapasite formülü,
  maskeleme, plan ömrü, durum geçişleri, adaptör imzaları (gerçek komut satırı fixture'larıyla).
- **Entegrasyon:** testin kendi başlattığı fixture süreçleri: `fake-agent.exe → child → grandchild`,
  geçici localhost dinleyicisi, Ctrl+C'yi dinleyen ve dinlemeyen çocuk, erişim reddi simülasyonu,
  yazılamaz audit dosyası.
- **Arayüz:** şerit konumu (yatay/dikey, DPI), panel açılma/kapanma, onay görünümü; her görsel adımda
  ekran görüntüsü (BRAIN-POLICY görsel döngüsü), açık + koyu tema.
- **Performans:** `--probe` süreleri, 24 saat soak, 500 süreç + hızlı süreç doğumu.
- Güvenlik testleri gerçek sistem süreçlerini kapatmaz; yalnız fixture süreçleri hedef alınır.

| Fixture | Beklenen |
|---|---|
| `agent-root > child > grandchild` | Doğru ağaç, kök çıkınca aday |
| `ordinary-node-app` | Ajan sayılmaz |
| `shared-mcp` (iki oturum) | Paylaşım etiketi, kapatma engelli |
| `shared-ollama` | Kalıntı yok |
| `pid-reuse` (mock ctime) | Eski plan engelli |
| `access-denied` | Tire, çökme yok |
| `long-silent-task` | Sessizlik nedeniyle aday değil |
| `secret-in-cmdline` | Maskelenir |
| `audit-readonly` | Müdahale engelli |
| `ctrl-c-ignorer` | 5 sn sonra ikinci onay istenir |

## 15. Yol haritası

| Aşama | Teslim | Çıkış kapısı |
|---|---|---|
| M0 - Toplayıcı | `AgentBar.exe --probe`: süreç, ağaç, port, bellek, 3 adaptör, fixture'lar | AC-02/03/09/10 birim+entegrasyon testi; tarama süresi ölçüldü |
| M1 - Salt okunur şerit | Şerit + panel (sistem, oturumlar, portlar), tema, girişte başlat | AC-01/16/18/19/20, ekran görüntüleri |
| M2 - Kalıntı motoru | Kök çıkış takibi, puan, paylaşım, kalıntı bölümü, bildirim kartı | AC-04/05/11/14/17 |
| M3 - Güvenli müdahale | Plan/onay/uygula, Ctrl+C yardımcısı, audit, Ayrıntılar penceresi (Etkinlik) | AC-06/07/08/12/13/15, güvenlik fixture'ları |
| M4 - MVP yayın | Ayarlar, dışa aktar/sil, TR/EN, paketleme, README, soak raporu | Tüm P0 AC + performans raporu |
| M5 - v1 | Claude hook, managed başlatma, proje çakışması, WSL, Codex/OpenCode olayları | P1 AC |
| M6 - Genişletme | LimitBar satırı, isteğe bağlı AI açıklaması, ikinci monitör | - |

### 15.1 İlk backlog

| Ticket | İş | Bağımlılık | Bitti ölçütü |
|---|---|---|---|
| AB-001 | Proje iskeleti (sln, WPF exe, xUnit, CI) | - | CI'da build + test yeşil |
| AB-002 | `ProcInfo` + `NtQuerySystemInformation` toplayıcı | 001 | 500 süreçte tarama < 50 ms, PID+ctime testleri |
| AB-003 | Komut satırı + yol okuma (aday süreçler) | 002 | Erişim reddi tire, sırlar bellekte kalır |
| AB-004 | Soy kurma (ctime kuralı), paylaşım | 002 | `pid-reuse` ve `shared-mcp` testleri |
| AB-005 | Adaptörler: Claude Code, Codex, OpenCode, Ollama | 003 | Gerçek kurulumdan fixture, negatif test |
| AB-006 | CPU/RAM örnekleme, sistem belleği, kapasite | 002 | Formül testleri, ilk örnek tire |
| AB-007 | TCP/UDP toplayıcı | 002 | Test dinleyicisi doğru PID |
| AB-008 | `--probe` JSON | 004-007 | Çıktı şeması belgeli |
| AB-009 | Şerit (LimitBar'dan uyarlama) | 008 | Yatay/dikey/DPI ekran görüntüsü |
| AB-010 | Panel: sistem, oturumlar, ağaç, portlar | 009 | Açık/koyu ekran görüntüsü |
| AB-011 | Kalıntı motoru + bölüm + bildirim kartı | 004, 010 | AC-04/05/17 |
| AB-012 | Planner + hard guard | 011 | Korumalı hedef planlanamaz |
| AB-013 | Executor + Ctrl+C yardımcısı + audit | 012 | Yalnız fixture kapanır, audit yazılır |
| AB-014 | Ayrıntılar penceresi (Oturumlar, Kalıntılar, Portlar, Etkinlik, Ayarlar, Hakkında) | 013 | Dışa aktar/sil testleri |
| AB-015 | Paketleme + README + soak | 014 | Teslim klasöründen açılıp denendi |

## 16. Paketleme ve yayın

- **Biçim: tek exe, LimitBar gibi (karar 2026-11-30, ürün sahibi).**
  - `dotnet publish -c Release -r win-x64 -p:PublishSingleFile=true` ile iki çıktı:
    `AgentBar-win-x64.exe` (framework bağımlı, .NET 8 Desktop Runtime gerekir) ve
    `AgentBar-win-x64-standalone.exe` (runtime gömülü).
  - Kurulum yeri `%LOCALAPPDATA%\Programs\AgentBar\`; yönetici yetkisi gerekmez. Veri
    `%LOCALAPPDATA%\agentbar\`. "Girişte başlat" HKCU Run anahtarına yazar (LimitBar ile aynı).
  - Kaldırma: önce Girişte başlat kapatılır, iki klasör silinir (README'de adım adım).
  - Yayından önce exe gerçekten açılıp şerit ve panel denenmeden "bitti" denmez.
- Claude masaüstü MSIX sandbox'ı: ilk deneme ve doğrulama paket dışında başlatılır
  (`Invoke-CimMethod Win32_Process`), yoksa veri `LocalCache` altına gider.
- GitHub Releases: changelog, SHA256SUMS, bilinen sınırlar. Kod imzası yoksa README'de SmartScreen notu.
- Kaldırma ajanlara, repolara, Claude ayarlarına dokunmaz (hook kuruluysa önce "Hook'u kaldır" önerilir).
- AI araç dosyaları (`CLAUDE.md`, `AGENTS.md`, `.claude/` vb.) repoya push edilmez.

## 17. Riskler

| Risk | Olasılık / etki | Azaltma |
|---|---|---|
| Ajan imzaları sürümle değişir | Yüksek / Orta | Adaptör + fixture + sürüm matrisi; eşleşmezse `unclassified` |
| Yanlış sahiplik, yanlış kapatma | Orta / Çok yüksek | Hard guard, ctime, paylaşım, tek hedef, fail-closed |
| Ctrl+C yardımcısı bazı terminallerde çalışmaz | Orta / Orta | 5 sn sonra açık ikinci onay; sonuç dürüstçe raporlanır |
| Hook olmadan onay bekleme bilinmez | Kesin / Orta | Arayüzde iddia yok; P1 hook |
| Şerit Windows güncellemesiyle bozulur (görev çubuğu sınıf adları) | Orta / Yüksek | LimitBar ile aynı kod, tek yerde düzeltme; bulunamazsa sağ tık menüsü için tepsi simgesi yedeği (P1) |
| Kullanıcı güvenlik yazılımı sanar | Orta / Orta | README ve Hakkında'da kapsam açık |
| Görev çubuğunda iki şerit (LimitBar + AgentBar) kalabalık ya da üst üste biner | Orta / Düşük | Ayrı uygulama kararı verildi. AgentBar konumlanırken `LimitBar` başlıklı şerit penceresini (`FindWindow(null, "LimitBar")`) arar; varsa onun soluna, yoksa bildirim alanının soluna yerleşir |

## 18. Açık kararlar

- [x] Paketleme: tek exe, LimitBar gibi (Bölüm 16)
- [x] LimitBar kodu: kopyala-uyarla (Bölüm 9.2)
- [x] AgentBar ayrı uygulama; LimitBar'a eklenmez (karar 2026-11-30). Şerit LimitBar şeridinin soluna yerleşir.
- [x] Ad: **AgentBar** (karar 2026-11-30). Marka ve GitHub ad uygunluğu yayından önce kontrol edilecek.
- [x] Lisans: **Apache-2.0** (karar 2026-11-30). LimitBar'dan kopyalanan kod MIT kalır: `THIRD_PARTY_NOTICES.md`
  içinde LimitBar (Umut Çelik) ve dancik/limitbar MIT metinleri, simple-icons CC0 notu.
- [x] Repo: **private başlar** (karar 2026-11-30), MVP sonrası public yapılır. Private iken DURUM.md repoda
  commit edilir; public'e geçerken `.git/info/exclude`'a alınır.
- [ ] Codex, OpenCode, Gemini CLI hook/event yüzeylerinin resmi belgelerden doğrulanması.

## 19. Masaüstü taslağının (v1.0) incelemesi

Taslağın güçlü yanları korundu: ilkeler, `(pid, creation_time)` kimliği, plan/uygula + 60 sn ömür, hard
guard'lar, ilişki puanı tablosu, durum makinesi, fixture listesi, kabul kriterleri. Değişenler:

1. **Arayüz:** 1200x800 dashboard + tray popup yerine LimitBar şeridi + 328 px hover paneli + nadir açılan
   Ayrıntılar penceresi. İstenen buydu, günlük kullanım da göz ucu bakışa dayanıyor.
2. **Tauri + React + WebView2 yerine WPF:** taslak kendi risk tablosunda WebView'ın 100 MB tray hedefini
   aşabileceğini kabul ediyor. Kaynak yiyen ajanları izleyen aracın kendisi hafif olmalı. Ayrıca 28 px
   yüksekliğinde, şeffaf, odak çalmayan, görev çubuğuna yapışan pencere LimitBar'da WPF ile çözülmüş ve
   sahada çalışıyor; WebView ile bunu yeniden çözmek gereksiz risk. 10 crate'lik Rust workspace MVP için
   fazla.
3. **Ürün sahibi atfı** eksikti; eklendi (başlık, Hakkında, README, `--help`).
4. **Paketleme** NSIS/MSI olarak sabitlenmişti; kural gereği önce portable/exe sorulacak.
5. **14 tablolu SQLite** MVP için ağır; P0'da JSON + JSONL yeterli, SQLite gerekirse P1.
6. **Süreç envanteri:** taslak Toolhelp + süreç başına `GetProcessTimes` öneriyor. Tek
   `NtQuerySystemInformation` çağrısı parent PID, oluşturulma zamanı, CPU ve bellek bilgisini handle açmadan
   tek seferde veriyor.
7. **Komut satırı:** taslak PEB okumayı kapsam dışı bırakıyor ama Node tabanlı ajanları (Codex, Gemini, npm
   Claude) ayırt etmek için komut satırı şart. `ProcessCommandLineInformation` (Windows 8.1+) PEB okumadan,
   enjeksiyonsuz veriyor.
8. **Nazik kapatma:** taslak "graceful shutdown" diyor ama Windows'ta konsol süreçlerine Ctrl+C göndermenin
   nasıl yapılacağını tanımlamıyor. GUI sürecinin konsola bağlanmaması için ayrı yardımcı alt süreç eklendi.
9. **Yetim kuralı:** Windows ölü ebeveyn PID'ini çocuğa yeniden atamadığı için "çocuğun ctime'ı < ebeveynin
   ctime'ı ise ilişki yok" kuralı açıkça yazıldı.
10. **Claude Code hook'ları** belgelenmiş ve mevcut; `INPUT_REQUIRED` en azından Claude için somut bir P1 işi
    olarak tanımlandı (alanlar, pipe, kurulum/kaldırma). LimitBar'ın `statusLine`'ına dokunulmaması kuralı
    eklendi.
11. **Token Monitor** LimitBar ile çakışıyordu; AgentBar'tan çıkarıldı, P2'de LimitBar verisi salt okunur
    okunabilir.
12. **İsteğe bağlı AI** yalnız Ollama olarak tanımlanmıştı; AI ayarları standardına (OpenRouter varsayılan,
    Ollama aynı katmandan, anahtar OS kasasında) bağlandı.
13. Biçim: taslakta em dash kullanılıyordu; bu sürümde yok.

## 20. Coding agent'a uygulama talimatı

1. Önce `DURUM.md`'yi oku; bu PRD'nin P0 kapsamını ve hard guard'larını değiştirmeden önce karar kaydı aç.
2. M0'dan başla: yalnız `--probe`. Arayüz M0 kapısı geçmeden yazılmaz.
3. Gerçek Windows'ta doğrulanamayan şeyi mock ile yap ve mock olduğunu yaz; uydurma hook/API alanı kullanma.
4. Kimlik, plan, onay ve audit bitmeden gerçek süreç kapatma kodu ekleme; testlerde yalnız testin kendi
   başlattığı fixture süreçlerini kapat.
5. Komut satırı, ortam değişkeni, prompt, kaynak kod loglama.
6. Arayüzde her anlamlı adımda ekran görüntüsü al (açık + koyu, yatay + dikey görev çubuğu), sorunları düzelt.
7. LimitBar kodunu uyarlarken davranışı koru: hover yoklaması, tıkla-sabitle, dışarı tıkla kapat.

---

Ürün sahibi: Umut Çelik · [X](https://x.com/umutc6230) · [GitHub](https://github.com/umutc6230)
