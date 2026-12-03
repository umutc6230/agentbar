# Security Policy

## Supported versions

| Version | Supported |
| --- | --- |
| 0.1.x | Yes |

## Reporting a vulnerability

Please report security issues privately through GitHub's
[private vulnerability reporting](https://github.com/umutc6230/agentbar/security/advisories/new). Do not open a
public issue for them.

Include the AgentBar version, Windows version, what an attacker could do and the steps to reproduce. You should
get a first answer within a few days.

## Scope

AgentBar is a local tool: it lists processes, reads command lines in memory to recognise agents, and can close
processes after the user confirms. Especially relevant reports:

- closing a process that a guard should protect (system, shell, another user's, another live session's)
- acting on a reused PID (identity is PID + creation time)
- a hook payload, settings file or AI answer that leads to an action or to code execution
- command lines, API keys or other secrets reaching logs, exports, `--probe` output or the AI request
- the temporary-file cleanup leaving its allowed folders (links, junctions, path tricks)

Out of scope: what a user can already do with their own account, such as closing their own processes from Task
Manager.
