# AgentBar

**See what your AI coding agents leave running, on the Windows taskbar.** One glance shows which agents
(Claude Code, Codex, OpenCode, Gemini CLI, Ollama) are open, how much memory they use and which processes or
ports outlived their session. Hover for the process tree, ports and leftover candidates; close a leftover only
after you confirm it.

<img src="assets/icon-256.png" alt="AgentBar icon" width="88">

[![Release](https://img.shields.io/github/v/release/umutc6230/agentbar)](https://github.com/umutc6230/agentbar/releases/latest)
![Windows x64](https://img.shields.io/badge/Windows-x64-0078D4)
![.NET 8 and WPF](https://img.shields.io/badge/.NET_8-WPF-512BD4)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue)](LICENSE)

[Download AgentBar](https://github.com/umutc6230/agentbar/releases/latest) · [Installation](#install) · [Configuration](#configuration) · [Build and test](#build-and-test)

**Product Owner: Umut Çelik** · [X @umutc6230](https://x.com/umutc6230) · [GitHub umutc6230](https://github.com/umutc6230)

## Contents

- [Screenshots](#screenshots)
- [What you see](#what-you-see)
- [Features](#features)
- [Closing things safely](#closing-things-safely)
- [Install](#install)
- [Configuration](#configuration)
- [Privacy](#privacy)
- [Scanner output](#scanner-output---probe)
- [Architecture](#architecture)
- [Build and test](#build-and-test)
- [Contributing](#contributing)
- [License](#license)

## Screenshots

| Taskbar overview | Appearance settings |
| --- | --- |
| <img src="assets/screenshots/overview.png" alt="AgentBar overview with RAM, CPU, commit, and session rows" width="380"> | <img src="assets/screenshots/settings.png" alt="AgentBar settings with language and theme choices" width="380"> |

The Details card keeps the same size across Activity, Settings, Hooks, AI, and About. Scroll within the card to reach longer settings or lists.

## What you see

The strip sits on the taskbar, just left of the notification area (or of [LimitBar](https://github.com/umutc6230/winlimitbar) when it runs).

| On the strip | Meaning |
|---|---|
| agent mark + small number | that agent runs, in that many sessions |
| `11G` | memory of all agent sessions (private bytes, each process once) |
| amber / red number | free RAM is below 2 x / below the reserve (max of 1.5 GB and 15 % of RAM) |
| amber ring + number | leftover candidates: processes that outlived their agent session |
| amber dot on a mark | a Claude Code session waits for you (needs the hook, see below) |
| `!` | the last scan failed; numbers are from the one before |

Hover for the panel, click to pin it, click elsewhere to close. The panel is compact: RAM / CPU / commit on one
line, one row per agent ("Claude Code ×7 · 1 working · 6 idle"), then leftovers, **Close idle sessions**,
services and WSL. A row opens a side card next to the panel.

## Features

- **Sessions.** Every agent session with what started it (TermFlow, Claude desktop, Terminal, VS Code...), its
  PID, age, process tree, CPU, memory and **Show** (brings that window to the front).
- **State and risk tags.** `● Working` (CPU in the last 2 min), `○ Idle · 2 h` (no CPU for 5+ min),
  `⏳ Waiting for you`, plus: may have unsaved work, port open to the network, shared process, high memory,
  GPU / VRAM, weak evidence, project folder, several sessions in one project.
- **Close idle sessions.** One list for every agent: sessions idle for 5+ minutes, those idle for 30+ come
  ticked. Untick what to keep, confirm once; each one is checked again right before it closes and the result
  says what was skipped and why. Sessions waiting for you are never listed.
- **Auto-close idle with countdown (optional).** Details > Settings > Auto-close idle: shows a live countdown
  card above the strip (with **Cancel** and **Close Now**) once a session exceeds your idle threshold. Cancel
  snoozes that session for 30 minutes; otherwise AgentBar runs a gentle close only (never force-terminating
  without explicit panel confirmation). Optionally includes idle shared services (skipping any with active TCP
  connections or GPU load) and honours your **Never auto-close** exempt list.
- **Leftovers.** Processes still alive 60 s after their agent session ended (a dev server, a headless browser),
  with a relation score and the reasons behind it.
- **Services and ports.** Ollama, an OpenCode server and every listening port of agents and services, with
  local-only / network marks. A service or a port's process can be closed when you pick it on purpose.
- **Claude Code hook (optional).** Details > Hooks > Install, or `AgentBar.exe --install-hook`. Adds four entries
  to `~/.claude/settings.json` (Notification, UserPromptSubmit, Stop, SessionEnd), keeps your own hooks and
  writes a `.agentbar.bak` backup. Never on every tool call, so it does not slow Claude down. Remove with
  Details > Hooks > Remove or `--uninstall-hook`.
- **Temporary files.** Details > Activity > Temporary files: old Playwright / Puppeteer browser profiles, npx caches and
  folders you add in Settings. Only folders unchanged for 24 h and used by no running process are listed; links
  (junctions, symlinks) and git repositories are never touched. The ones you pick go to the **Recycle Bin**
  (never deleted permanently), each checked again right before it moves.
- **Agent hooks (optional).** Besides Claude Code: **Gemini CLI** (`~/.gemini/settings.json`: Notification for tool
  permission, BeforeAgent, AfterAgent, SessionEnd) and **Codex** (`~/.codex/hooks.json`: PermissionRequest,
  UserPromptSubmit, Stop, as async hooks that never hold Codex; trust them once with `/hooks` in Codex). Formats
  checked against the official docs. OpenCode is not included: its event names could not be verified.
- **Every monitor (optional).** Settings > Show on every monitor puts a strip on each taskbar.
- **AI explanation (optional).** Details > AI: an OpenRouter key (checked, then stored encrypted with
  Windows DPAPI; never shown again), a model from the live list (free-only filter), Test. Each session card then
  has **Explain with AI**: only the agent name, state, process names, port numbers and tags are sent (never command
  lines, paths or project names), with `data_collection: deny`. The answer is labelled as an AI suggestion and
  can not trigger anything.
- **GPU.** Per-process GPU % and dedicated VRAM from the counters Task Manager uses.
- **Stay awake (optional).** Blocks sleep only while an agent is working; released when it stops or AgentBar quits.
- **Your own agents.** Details > Settings: `aider.exe=Aider, goose.exe=Goose`. Built-in agents cannot be overridden.
- **WSL (optional).** Agents inside running distributions, read only; a stopped distribution is never started.
- **Export.** JSON or CSV of the current sessions and the action log to `Documents\AgentBar` (no command lines).
- Light and dark taskbar themes; Turkish or English by the Windows display language.

Agents recognised out of the box:

- **Claude Code** (npm, native installer, the copy the Claude desktop app runs), **Codex** (npm, desktop app),
  **OpenCode**, **Gemini CLI**, **Antigravity** (the IDE's agent engine, and the `agy` CLI), **Grok Build**
- **GitHub Copilot CLI**, **Qwen Code**, **Pi**, **OpenClaude**, **DeepSeek dsh**, **Magnitude**, **Codebuff**,
  **Freebuff**, **Command Code**, **Claude Forge**, **Agent Forge**, **WrongStack**, **Cline CLI**, **Amp**,
  **Agent Desktop**, **Factory Droid**, **Goose**, **Crush**, **Aider**, **CrewAI**, **Hermes Agent**, **Tiny Agents**
- Shared services: **Ollama**, **LM Studio**, **LiteLLM proxy**, **Claude Code Router**, **OpenCode server**,
  **TermFlow Agent IDE**

Agents inside an editor's extension host (Copilot Chat, Cline or Roo in VS Code) cannot be told apart from the
editor from outside, so they are not listed. Add anything else with Settings > Your own agents.

## Closing things safely

- Nothing is closed without your confirmation, and never just because it has been quiet.
- Every close is planned first: the exact process (PID + creation time), everything below it and the ports that
  free up. The plan is valid for 60 s and is checked again right before acting.
- Hard guards that settings cannot relax: system and shell processes, shared tools (Ollama, VS Code, Docker...),
  other users' processes, processes of another live session, AgentBar itself.
- A gentle close comes first (window close, or Ctrl+C through a helper that refuses consoles shared with anything
  else). If that does not work within 5 s you get a second confirmation for a force close. Note: processes
  started inside a new process group ignore Ctrl+C, so the gentle step often cannot stop dev servers.
- Every action is written to `%LOCALAPPDATA%\agentbar\audit.jsonl` (30 days) before it happens. If the log
  cannot be written, nothing is done.

## Install

Requirements: Windows 10/11 x64. Download from Releases:

- `AgentBar-win-x64.exe`: needs the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0).
- `AgentBar-win-x64-standalone.exe`: no runtime needed (larger).

Check it against `SHA256SUMS.txt`, put it in `%LOCALAPPDATA%\Programs\AgentBar\` and run it. The exe is not
code-signed, so SmartScreen may ask once. Turn on **Launch at login** in the panel (per-user `Run` key, no admin).

Or build it:

```powershell
dotnet publish src/AgentBar -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

## Configuration

Open **Details → Settings** to configure AgentBar. Preferences are stored per Windows user.

| Setting | Behavior |
| --- | --- |
| Display language | Automatic follows the Windows display language. Turkish Windows uses Turkish, and other Windows languages use English. Choose **Türkçe** or **English** to override it. |
| Theme | **Automatic (Windows)** follows the Windows taskbar theme. Select **Light** or **Dark** to override it. |
| Auto-close idle (countdown) | Off by default. Prompts with a countdown notice before gently closing idle sessions; optionally includes idle services and skips entries in **Never auto-close**. |
| Protected processes | Add executable names that AgentBar should leave running. |
| Custom agents | Add names with entries such as `aider.exe=Aider`. |
| Extra cleanup folders | Add folders to scan for eligible temporary files. Review the candidates before confirming. |
| Notifications, WSL, multiple monitors, wake behavior | Enable each feature independently. WSL inspection only queries running distributions. |

Changes to language and theme apply immediately.

## Privacy

AgentBar scans processes locally, sends no telemetry, and runs without administrator rights. It reads process command lines to identify agents and does not include them in logs, probe output, or exports. Optional hooks record event names, timestamps, and project directories, without prompts or tool input.

Optional AI features connect to OpenRouter when you request a model list, test, or explanation. AgentBar can read its OpenRouter API key from `OPENROUTER_API_KEY` or the local Windows DPAPI store. Session explanations send the agent name, state, process names, port numbers, and tags. The prompt excludes command lines, file paths, project names, and source code.

Settings, session history, audit events, and hook events live in `%LOCALAPPDATA%\agentbar`. Review local paths and process names before sharing exported diagnostics.

## Uninstall

Remove the hook (Details > Hooks > Remove, or `AgentBar.exe --uninstall-hook`), turn off Launch at login, quit
AgentBar (panel > Quit), then delete `%LOCALAPPDATA%\Programs\AgentBar` and
`%LOCALAPPDATA%\agentbar`.

## Scanner output (--probe)

```powershell
dotnet build -c Release
src\AgentBar\bin\Release\net8.0-windows\AgentBar.exe --probe | more
```

`--probe` takes two process snapshots one second apart (for CPU) and prints JSON:

| Field | Meaning |
|---|---|
| `system` | Physical RAM and commit (bytes), machine CPU % (100 = all cores), `agentPrivateBytes` (agent sessions, each process once), `servicePrivateBytes` (shared services such as Ollama), `capacity` (null until enough session history) |
| `sessions[]` | One per agent session: `agent` (`claude-code`, `codex`, `opencode`, `gemini`, ...), `kind` (`agent` or `service` such as Ollama), `imageOnly` (matched by file name only: weak evidence), `rootPid`, `path` (home shown as `~`), `cpu`, `privateBytes` |
| `sessions[].processes[]` | Root first, then everything it started: `pid`, `parentPid`, `image`, `cpu`, `privateBytes`, `shared` (also used by another session) |
| `sessions[].ports[]` | Listening TCP and bound UDP ports of those processes, with `class`: `loopback`, `any` (all interfaces) or `lan` |

Unknown values are `null`, never 0. Command lines are read only to recognise agents and never printed.

## Architecture

AgentBar is a native Windows desktop application built with C#, .NET 8, and WPF. The scanner samples Windows processes and network endpoints, identifies supported agents, and groups descendants by session. The watcher keeps recent activity and feeds the taskbar strip, overview panel, and details card. The action planner validates process identity and applies protection rules before a confirmed operation.

| Location | Purpose |
| --- | --- |
| [src/AgentBar](src/AgentBar) | WPF windows, process scanner, session model, hooks, and action planning |
| [tests/AgentBar.Tests](tests/AgentBar.Tests) | xUnit coverage for process detection, ownership, localization, cleanup, and safety guards |
| [assets](assets) | Application icon and screenshots |
| [.github/workflows](.github/workflows) | Windows build, tests, and release packaging |

## Build and test

Use the .NET 8 SDK on Windows x64.

```powershell
dotnet build -c Release
dotnet test -c Release --no-build
```

The release workflow packages a framework-dependent and a standalone Windows x64 executable and generates a SHA-256 manifest. Use the standalone build on systems without the .NET 8 Desktop Runtime.

## Contributing

Open an issue with the Windows version, AgentBar version, and steps to reproduce. For agent detection issues, include the agent distribution type and a sanitized executable name or `--probe` excerpt. Contributions that change process actions should include tests for the relevant protection rules.

For a possible security vulnerability, use GitHub's private vulnerability reporting when available. Avoid posting credentials, command lines, or unsanitized logs in public issues.

## License

AgentBar is distributed under the [Apache License 2.0](LICENSE). The taskbar strip and panel build on the MIT-licensed [LimitBar for Windows](https://github.com/umutc6230/winlimitbar). See [third-party notices](THIRD_PARTY_NOTICES.md) for attribution.
