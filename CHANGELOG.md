# Changelog

All notable changes to AgentBar are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/); versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added
- Agent dock (Windows, optional): one icon per agent with its open sessions, waiting sessions and state, pinned agents
  in your own order, a searchable session list and the overview panel.
- Status island (Windows, optional): the agent that waits for you or has just finished, at the top of the primary
  screen.
- Settings > View on the primary screen: Strip (default), Dock or Island. The dock or the island takes the place of the
  taskbar strip.

### Fixed
- Showing a session goes to its own Windows Terminal window when that terminal has several windows.
- Only one overview panel is open at a time when strips are shown on every monitor.

### Changed
- High contrast: cards are opaque and have no shadow.
- Letter marks of command-line agents carry a small blue "c", so Antigravity and Antigravity CLI no longer look the same.

## [0.2.0] - 2026-12-22

### Added
- Linux and macOS app (Avalonia) next to the Windows one, on a shared core.
- "Check for updates" in About, only on click.
- MCP servers that outlive their session are listed as leftovers.
- Claude Code from the native Linux/macOS installer, the VS Code extension and Homebrew, Codex from Homebrew, and
  copies npm moved aside during an update are recognised.

### Fixed
- Sessions could not be closed because their own MCP servers counted as shared services. They now close together;
  shared services and other sessions stay protected.
- Auto-close retried a session that ignores the close forever; it now stops after two tries and says so once.
- Auto-close no longer offers the MCP servers of a live session, and sees when a service has connected clients.
- Time the PC slept or AgentBar was closed no longer counts as idle.
- One failing window or a locked audit log no longer stops scanning.
- Side cards keep refreshing after a click and show the result of a close.
- A Claude Code "idle" notification is no longer shown as waiting for you; Turkish folder names are read correctly.
- Closing an agent that drives a visible browser reaches the agent, not only the browser.
- Windows of removed monitors are released; the countdown card returns for the last 10 seconds.
- macOS process start times in other languages, settings files behind links, and malformed MCP requests.

### Security
- Updated Avalonia to 11.3.24 (Tmds.DBus.Protocol, GHSA-xrw6-gwf8-vvr9).

### Changed
- README rewritten with current screenshots (`docs/screenshots/`), architecture diagram and command reference.
- Added CONTRIBUTING.md, SECURITY.md and this changelog.

## [0.1.0] - 2026-11-30

First release.

### Added
- Taskbar strip with agent marks, session counts, agent memory, leftover count and "waiting for you" dot.
- Overview panel (RAM, CPU, commit, one row per agent) and side cards for sessions, idle sessions, services and
  ports, and details (activity, settings, hooks, AI, about).
- Recognition of 30+ coding agents and shared services, including Claude Code, Codex, Antigravity, Gemini CLI,
  OpenCode, GitHub Copilot CLI and Ollama; your own agents through settings.
- Session states and risk tags (working, idle, waiting, unsaved work, network port, shared process, high memory,
  GPU, elevated process, encoded PowerShell).
- Safe closing: plans tied to PID + creation time, hard guards, gentle close first, audit log written first.
- Closing idle sessions in one confirmation, and optional auto-close with a cancellable countdown.
- Leftover detection, service and port closing on purpose, temporary-file cleanup to the Recycle Bin.
- Optional hooks for Claude Code, Gemini CLI and Codex; optional AI explanation through OpenRouter; WSL, every
  monitor, stay awake, JSON / CSV export; Turkish and English UI; light and dark themes.

[Unreleased]: https://github.com/umutc6230/agentbar/compare/v0.2.0...HEAD
[0.2.0]: https://github.com/umutc6230/agentbar/compare/v0.1.0...v0.2.0
[0.1.0]: https://github.com/umutc6230/agentbar/releases/tag/v0.1.0
