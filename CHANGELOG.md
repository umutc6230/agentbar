# Changelog

All notable changes to AgentBar are listed here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/); versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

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

[Unreleased]: https://github.com/umutc6230/agentbar/compare/v0.1.0...HEAD
[0.1.0]: https://github.com/umutc6230/agentbar/releases/tag/v0.1.0
