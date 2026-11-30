# AgentBar

**See what your AI coding agents leave running, on the Windows taskbar.** One glance shows which agents
(Claude Code, Codex, OpenCode, Gemini CLI, Ollama) are open, how much memory they use and which processes or
ports outlived their session. Hover for the process tree, ports and leftover candidates; close a leftover only
after you confirm it.

**Status:** milestone M0 (scanner) done; the taskbar strip (M1) is next. The product spec is in
[PRD.md](PRD.md) (Turkish).

## Try the scanner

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
