# YAAT Codex Instructions

`CLAUDE.md` is the canonical project instruction file. Read it first and treat it as the source of truth for YAAT architecture, build/test commands, review gates, and workflow rules. This file only maps those rules into Codex-native behavior.

## Canonical Sources

- Project rules: `CLAUDE.md`
- Project skills: `.claude/skills/`
- Claude agent source prompts: `.claude/agents/`
- Local reference material: `.claude/reference/`

Do not move or fork those sources casually. When a Claude-only feature has no Codex-native entrypoint, read the canonical Claude file directly and follow it.

## YAAT Rules To Preserve

- Run from the YAAT repo root; the sibling server repo is `..\yaat-server`.
- Do not inspect, print, summarize, copy, or expose secrets or credential files such as `.env`, `.key`, `.pem`, `.pfx`, `.p12`, `credentials`, or `secrets`.
- Tooling or scripts may load environment variables from those files into the process environment when needed for local commands, as long as secret values are not displayed in tool output, included in prompts, written to logs, committed, or otherwise surfaced to the agent/user conversation.
- Prefer loading only the specific variables needed for the task. Verify secret presence with boolean checks only; never echo or print secret values.
- Do not perform unsafe deletes or resets. Never use `git reset --hard` or broad checkout/revert commands unless explicitly requested.
- Run every `dotnet build`, `dotnet test`, and `dotnet run` through the gate: `pwsh tools/gate.ps1 -Log .tmp/<name>.log -TimeoutSeconds <n> -Slot heavy -- <command...>`. It keeps the full output in the log and prints only the tail; never pipe to `tee`.
- The gate's `-TimeoutSeconds` catches hangs: 30 for a filtered `dotnet test`, 120 for an unfiltered one, 300 for a build. Never add a `timeout` wrapper of your own.
- Do not run bare `dotnet format`; use the configured hooks or project-approved formatting commands from `CLAUDE.md`.
- Never pass `-q`, `-v q`, `--nologo`, or extra quieting flags to `dotnet format`.
- Build after edits (`Directory.Build.props` treats warnings as errors): `pwsh tools/gate.ps1 -Log .tmp/build.log -TimeoutSeconds 300 -Slot heavy -- dotnet build`.
- For broad verification, prefer `pwsh tools/test-all.ps1` because it covers both YAAT and `yaat-server`; call it bare, it re-runs itself under one heavy gate.
- Keep the owning subsystem doc's `## File map` (listed in `docs/README.md`) the task rows in the owning area doc (`docs/architecture/<area>.md`) and the `docs/architecture.md` Layers current before commits.

## Claude Concepts In Codex

- Claude skills that are format-compatible are linked into Codex by `tools/setup-codex.ps1`.
- Claude agents do not map to user-defined Codex subagents in this environment. Read the agent prompt directly and follow it inline: `.claude/agents/aviation-sim-expert.md`, `.claude/agents/csharp-reviewer.md`, `.claude/agents/architecture-updater.md`.
- Claude slash commands do not map directly. Read the command file directly and follow it inline: `.claude/skills/prepare-release/SKILL.md`.
- Claude hooks are not linked into Codex. Their behavior is restated here and checked by `tools/setup-codex.ps1`.

## Mandatory Aviation Review

Any change touching aviation logic needs the aviation realism review flow from `CLAUDE.md`. Follow `.claude/agents/aviation-sim-expert.md` and the local FAA references under `.claude/reference/faa/`. Do not web-search for FAA 7110.65 or AIM content that is already available locally.

## Local Setup

Run `tools/setup-codex.ps1 -WhatIf` to preview local Codex setup, then `tools/setup-codex.ps1` to create local skill junctions and register MCP servers. The setup script writes only user-local Codex state and never commits tokens.

Use `tools/codex-yaat.ps1` to launch Codex from the YAAT repo while adding `..\yaat-server` as an extra readable/writable directory. The wrapper intentionally does not set model or reasoning flags so `~/.codex/config.toml` remains authoritative.

## Cursor Cloud specific instructions

### Repository layout

Both repos live under `/agent/repos/` as siblings:
- `/agent/repos/yaat` — client + Yaat.Sim shared library
- `/agent/repos/yaat-server` — ASP.NET Core server (references `../yaat/src/Yaat.Sim/`)

### Building

Both repos use `.slnx` solution format and target `net10.0`. The `wasm-tools` workload is required for the `Yaat.VStrips.Web` project — run `dotnet workload restore` from the yaat repo root if the workload is missing.

Standard build/test commands from `CLAUDE.md` apply. Key commands:
- `pwsh tools/gate.ps1 -Log .tmp/build.log -TimeoutSeconds 300 -Slot heavy -- dotnet build`
- `pwsh tools/gate.ps1 -Log .tmp/test.log -TimeoutSeconds 120 -Slot heavy -- dotnet test`
- `pwsh tools/test-all.ps1` for cross-repo verification

### Running the server

```bash
cd /agent/repos/yaat-server
pwsh ../yaat/tools/gate.ps1 -Log .tmp/server-run.log -TimeoutSeconds 3600 -StallSeconds 3600 -Slot heavy -- dotnet run --project src/Yaat.Server
```

The dev profile (`launchSettings.json`) binds to **port 5130** (`http://localhost:5130`), not port 5000 (which is the production/Docker default). The client's auto-connect default is `http://localhost:5000`, so when connecting the client, use `http://localhost:5130`.

### Running the client

```bash
cd /agent/repos/yaat
DISPLAY=:1 dotnet run --project src/Yaat.Client
```

The client is an Avalonia desktop GUI app. It requires a display server (`DISPLAY=:1` is available on the Cloud VM). When connecting, set the server URL to `http://localhost:5130`, provide a VATSIM CID (e.g. `1234567`), initials, and ARTCC (e.g. `ZOA`).

### Lint checks

- `dotnet format style --verify-no-changes` — style check (per-repo)
- `dotnet format analyzers --verify-no-changes` — analyzer check (per-repo)
- `csharpier check <repo-path>` — CSharpier formatting check (global tool)

Do NOT run bare `dotnet format`; always use `dotnet format style` or `dotnet format analyzers` separately.
