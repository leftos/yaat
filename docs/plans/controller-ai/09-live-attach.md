# 09 — Live-Room Attach Mode (dev-only)

Part of [Controller AI + Soak Harness](README.md). Enabling AI positions in a live dev room so the
user can watch the AI control a session in the client — primarily for debugging the AI itself.

## Gating (defense in depth — never on public servers)

- Config key **`Yaat:ControllerAi:Enabled`**, default false, with **`Yaat:ControllerAi:Positions`**, whose one accepted value is `GND`; any other value stops the server at startup.
- A server running as `Production` ignores the flag and logs a warning (`ServerApp.ResolveControllerAiHosting`).
- No deployed env file sets it; `appsettings.Local.json` is where a developer turns it on locally.
- No hub method can enable it: the gate is process-level. A room on a server that may not run the AI turns a tape's configuration off in its first live second, as a recorded setting change, and logs a warning.

## Staffing in a room

Every fresh scenario load on an enabled server staffs AI Ground at the primary airport's first Ground position ([controller-ai.md](../../controller-ai.md), Running in a room). Restart, rewind, recording load and checkpoint restore keep what the tape recorded. A live-traffic session is not staffed.

A person who holds the position stands the AI down, and it starts with no memory when they leave ([02](02-positions-and-handoffs.md) partial staffing).

In a room that is not solo, somebody in the room counts as working an unstaffed Tower: AI Ground asks for runway crossings and hands departures to Tower rather than working a combined cab.

The terminal shows what the AI says with each command and why ([controller-ai.md](../../controller-ai.md), What the controller says and why).

Not built:

- A mentor/instructor-only room command (working name `AIPOS <position> ON|OFF`; exact verb owned by the core plan and registered like any command) routed through `RoomEngine`, mutating `ControllerAiConfig.EnabledPositionIds` as a recorded setting change.
- `RoomSoakMonitor.Attach` hooking the shared detector set into the room's tick when the first position turns on. Detectors are O(aircraft) per sim-second and fit the 800 ms budget — the solo evaluator already runs in the same slot.

## Surfacing findings

Not built. `SoakFindingBroadcastSink`: findings → `TerminalBroadcast` warning lines (amber in the client
terminal) + structured server log. The runner and attach mode share `RoomSoakMonitor` and all
detectors — only the sink differs (files vs broadcast).

## Recording

Nothing new: the room's normal `RecordingManager` path applies, AI commands are recorded like human
ones ([01](01-architecture.md) dispatch contract), and the user saves via the existing recording UI.
Appending soak findings as bookmarks on export is a nice-to-have follow-up.
