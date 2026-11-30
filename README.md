# AgentBar

**See what your AI coding agents leave running, on the Windows taskbar.** One glance shows which agents
(Claude Code, Codex, OpenCode, Gemini CLI, Ollama) are open, how much memory they use and which processes or
ports outlived their session. Hover for the process tree, ports and leftover candidates; close a leftover only
after you confirm it.

![AgentBar icon](assets/icon-256.png)

**Product Owner: Umut Çelik** · [X @umutc6230](https://x.com/umutc6230) · [GitHub umutc6230](https://github.com/umutc6230)

## What you see

The strip sits on the taskbar, just left of the notification area (or of [LimitBar](https://github.com/umutc6230/winlimitbar) when it runs).

| On the strip | Meaning |
|---|---|
| agent mark + small number | that agent runs, in that many sessions |
| `11G` | memory of all agent sessions (private bytes, each process once) |
| amber / red number | free RAM is below 2 x / below the reserve (max of 1.5 GB and 15 % of RAM) |
| amber ring + number | leftover candidates: processes that outlived their agent session |
| `!` | the last scan failed; numbers are from the one before |

Hover for the panel, click to pin it, click elsewhere to close. The panel shows RAM / CPU / commit, one row per
agent, leftovers and shared services. A row opens a side card: every session with what started it
(TermFlow, Claude desktop, Terminal...), its process tree, **risk tags** (working / may have unsaved work,
port open to the network, shared process, high memory, idle time) and **Close session**.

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

## Privacy

No network requests, no telemetry, no admin rights. Command lines are read only to recognise agents and are
never stored, logged or printed; environment variables, credentials, prompts and source code are never read.
Stored: `settings.json`, `state.json` (peak memory of past sessions, for the capacity estimate) and the audit
log, all in `%LOCALAPPDATA%\agentbar`.

## Uninstall

Turn off Launch at login, quit AgentBar (panel > Quit), then delete `%LOCALAPPDATA%\Programs\AgentBar` and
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

**Product Owner: Umut Çelik** · [X @umutc6230](https://x.com/umutc6230) · [GitHub umutc6230](https://github.com/umutc6230)

## Principles

- Observe first, suggest second, act last. A scan never closes anything by itself.
- Nothing is closed without your confirmation, and never just because it has been quiet for a while.
- Local only: no network requests, no telemetry, no admin rights. No credentials, environment variables,
  prompts or source code are read.

## License

Apache-2.0, see [LICENSE](LICENSE). The taskbar strip and panel code will be adapted from
[LimitBar for Windows](https://github.com/umutc6230/winlimitbar) (MIT); its notice will be kept in
`THIRD_PARTY_NOTICES.md`.
