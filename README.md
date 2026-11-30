# AgentBar

**See what your AI coding agents leave running, on the Windows taskbar.** One glance shows which agents
(Claude Code, Codex, OpenCode, Gemini CLI, Ollama) are open, how much memory they use and which processes or
ports outlived their session. Hover for the process tree, ports and leftover candidates; close a leftover only
after you confirm it.

**Status:** planning. No code yet. The product spec is in [PRD.md](PRD.md) (Turkish).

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
