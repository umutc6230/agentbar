# agentbar - DURUM

guncel: 2026-11-30 | son arac: Claude Code (Opus 5.5) | dal: main

## Ne
AI coding agent'larinin (Claude Code, Codex, OpenCode, Gemini, Ollama) surec, port, RAM ve kalinti
adaylarini gorev cubugundaki seritten gosteren denetleyici. Arayuz LimitBar (projects\limitbar-win) ile ayni
kalip: serit + 328 px hover paneli. Stack: C# .NET 8 WPF (onerilen). Ayrinti: PRD.md.

## Calistir / test
- Henuz kod yok. M0 hedefi: `AgentBar.exe --probe` (JSON).

## Asama
- [x] PRD v2.0 yazildi (Desktop\AgentWatch_PRD.md v1.0 incelendi, bar arayuzune cevrildi)
- [x] Paketleme: tek exe, LimitBar gibi (fd + standalone, %LOCALAPPDATA%\Programs\AgentBar\) - 2026-11-30
- [x] LimitBar kodu: kopyala-uyarla, dosya basina kaynak notu - 2026-11-30
- [x] Ayri uygulama (LimitBar'a eklenmez); serit LimitBar'in soluna - 2026-11-30
- [x] Ad AgentBar, lisans Apache-2.0 (LimitBar kodu MIT, THIRD_PARTY_NOTICES.md), repo private baslar - 2026-11-30
- [ ] Kalan acik madde: Codex/OpenCode/Gemini hook yuzeylerinin resmi belgeden dogrulanmasi (M5 oncesi)
- [x] git init + GitHub private repo umutc6230/agentbar (commit e-postasi noreply, repo-yerel ayar)
- [ ] THIRD_PARTY_NOTICES.md: LimitBar kodu ilk kopyalandiginda (AB-009) eklenecek
- [ ] M0 toplayici (AB-001..AB-008)

## Son oturum (2026-11-30)
PRD yazildi. Kaynak: Desktop taslagi + limitbar-win kodu (StripWindow, PanelWindow, Ui, Spawn, Store).
Proje kuruldu: AGENTS.md + CLAUDE.md (gitignore'da), README, LICENSE (Apache-2.0), .gitignore (LimitBar'dan).

## Siradaki adim
- AB-001: sln + WPF exe + xUnit + CI (LimitBar workflow'undan uyarla).

## Dokunulmayacak kararlar
- Onaysiz surec kapatma yok; hard guard'lar ayarlardan gevsetilemez.
- Kimlik bilgisi, ortam degiskeni, prompt, kaynak kod okunmaz/saklanmaz.
- Native dialog yok; onay panel icinde.
- Paketleme bicimi tek exe (kullanici karari 2026-11-30); tekrar sorulmaz.
- LimitBar kodu kopyala-uyarla, ortak kutuphane yok (kullanici karari 2026-11-30).
- AgentBar ayri uygulama, LimitBar'a eklenmez (kullanici karari 2026-11-30).
- Ad AgentBar (eski taslak adi AgentWatch), lisans Apache-2.0, repo private baslar (kullanici karari 2026-11-30).
