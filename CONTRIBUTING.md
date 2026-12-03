# Contributing to AgentBar

Thanks for helping. AgentBar closes processes on people's machines, so safety comes before features.

## Reporting a problem

Open an issue with:

- Windows version and AgentBar version (`AgentBar.exe --version`)
- what you expected and what happened, with steps to reproduce
- for detection problems: how the agent was installed (npm, installer, desktop app) and a **sanitized**
  `AgentBar.exe --probe` excerpt

Never paste command lines, API keys, tokens or unsanitized logs into a public issue.

## Development

Windows x64 with the .NET 8 SDK:

```powershell
dotnet build -c Release
dotnet test -c Release --no-build
```

- Branches: `feature/<name>`, `fix/<name>`, `refactor/<name>`. Small commits with an imperative message.
- Every change that touches process actions, guards or cleanup comes with tests for the protection rules it
  relies on. Tests may only close processes they started themselves.
- Tests that change shared static state (for example the audit log path) go in the same xUnit `[Collection]`.
- New agent signatures: add a fixture to `tests/AgentBar.Tests/AgentsTests.cs` with the real (anonymized) path
  and command line, plus a negative case that must not match.
- UI changes: check light and dark themes, Turkish and English, and attach a screenshot to the pull request.
- No native message boxes; confirmations stay inside AgentBar's own cards.

## Pull requests

Describe what changed and why, link the issue, and say how you tested it. The CI workflow builds and runs all
tests on Windows; it must pass.
