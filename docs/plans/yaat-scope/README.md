# YAAT Scope — a STARS × ERAM instructor radar

Design canvas (visual mocks, datablock anatomy, feature matrix, technical design): [`canvases/yaat-scope-design/`](../canvases/yaat-scope-design/index.html), published at https://claude.ai/artifact/Kr562HhSk9FKQbAnZVeWDb. Its six boards are iframes a script fills after load, so a full-page capture shows boards 2 to 6 blank: capture each board's iframe on its own.

Grounded in the CRC manuals `docs/crc/stars.md` and `docs/crc/eram.md`. The terms used here (YAAT Scope, profile, zoom band, dwell, pilot lens, scope entry) are defined in [`CONTEXT.md`](../../CONTEXT.md) § Radar display.

## Goal

An instructor radar that takes the strongest parts of STARS and ERAM without copying either one. The student's CRC display stays exact. This scope is for the instructor, so it can be easier to read.

- **Datablocks** have fixed fields and never time-share. Line 2 uses ERAM's altitude notation (`300C`, `100T253`, `230↓253`, `230XXXX`, `200B250`…) followed by the STARS right side: ground speed in tens, CWT category, `^` for RNAV, and the ATPA in-trail distance.
  - Line 3 is a single status slot, filled in priority order: SPC › handoff › recently accepted › beacon mismatch or NONE › FRZN › CST.
  - Line 4 shows ERAM's heading/speed/free-text notes, else the aircraft type, else a short destination; absent when empty.
  - Column 0 holds the VCI (on-frequency mark) and `R` (not your control).
  - There are four levels: Limited, Partial, Full, and Dwell (hover expands the block).
  - Held keys stand in for time-sharing: F1 shows beacon codes, F10 shows type and destination, Alt shows scratchpads.
- **Colors** follow STARS ownership on a STARS-template track (white yours, green others', amber inbound handoff, yellow point out, cyan highlight, red CA); an ERAM-template track draws in CRC's ERAM yellow, with no ownership colour. Brightness is set per group, as in ERAM.
- **Semantic zoom**: zoomed in it behaves like STARS (other controllers' blocks shown full, ATPA cones, rings). At medium range, others' blocks drop to partial and vector lines run 1 minute. Zoomed out it behaves like ERAM (vector lines 4 minutes, route lines, DRI halos). Band edges live in the profile. A manual change pins a value until AUTO is pressed.
- **Input**: four ways to enter a command, all feeding one command pipeline.
  - Type, then click the track (STARS). A `$` command gets the clicked track's callsign after the `$`.
  - Select the track, then type `$` and a YAAT command (`$DM 110` or `$ DM 110`). The Scope entry line reads only STARS and ERAM entries otherwise; other pilot commands go through the main command input.
  - Middle-click executes (ERAM).
  - Click a datablock field to open a menu. Field menus split scope data from pilot commands.
- **Toolbar** combines ERAM menus, STARS spinners, floating views (any view can be pulled onto the scope) and named pref sets. The views dock holds the views: the status area (SSA) and the lists.
- **Tools**: measure (range, bearing, time to fix), minimum separation, speed-to-time, rings (J-ring, cone or halo), CRR groups, and ERAM-style route display.

## Decisions

- **Aircraft state is shared, display state is not.** A Scope entry that changes the aircraft's state (a scratchpad, an assigned or interim altitude, a handoff) writes the same `AircraftStarsState` / `AircraftEramState` that CRC reads, so the student sees it. The instructor's display state (the dwell lock, leader directions, block offsets, VCI and every other per-scope display setting) stays on the instructor's scope and never changes the student's CRC display. CRC display state syncs into YAAT one way only, for the instructor to observe.
- **ERAM vs STARS altitudes.** When ERAM and STARS viewers are sent different flight-plan altitudes, the scope shows the profile's value and marks it when the other side differs. The dwell view lists both.

  The mark is a `≠` cell in the block colour right after the ERAM altitude. The STARS template carries no mark (its line 2 is the Mode C altitude, never the filed one), and its dwell view lists the ERAM altitude. Mock: [`canvases/scope-2c-iii/`](../canvases/scope-2c-iii/index.html).
- **Profile at room open.** The student position picks STARS or ERAM; no student, or both kinds, opens Mixed. The Mixed template draws each track in its owner's display kind: an ERAM-sector owner's track gets the ERAM block, a STARS position's the STARS block, and an unowned track the block of its zoom band's `unowned` look (STARS up to 120 NM, ERAM beyond). A manual pick per room type overrides this.

  The pick runs once, when the room's student position first arrives (room open or scenario load); a later `AS` keeps the profile, and the PROFILE menu changes it by hand. A position with an ERAM sector picks ERAM, a TRACON or tower position picks STARS, anything else picks Mixed. The manual pick is saved per student position type (GND, TWR, APP, CTR).
- **Viewer.** The viewer's ERAM sector (VCI, R, dwell lock, line-3 handoff text) is the instructor's active position: the scenario's student position by default, changed with the `AS` command.
- **Ground.** The Ground view stays as it is. Top-down mode (TDM) is a Ctrl+Shift+T toggle on the scope (Ctrl+T stays Take Control), never a zoom band.
- **Conflict alerts.** The scope mirrors the student's system rule: STARS 3 NM with a 5 s look-ahead, or ERAM's 4-minute probe that honours the datablock altitude.
- **Typing on the Scope.** While the Scope has focus, typed text goes into a preview area drawn on the Scope, as in CRC's STARS and ERAM scopes: Enter executes, and the response shows in a feedback area on the Scope. It reads the profile's CRC dialect entries, and a STARS key command (MIN, MF, INIT and the rest) only from its key press: the key sets a pending command whose prompt shows apart from the typed parameters, and a typed word is plain text; a YAAT command starts with `$` and goes to the YAAT command pipeline with the clicked or selected track as its callsign. Anything else sends nothing and answers `FORMAT - $ FOR A YAAT COMMAND`. The preview names which kind it read before you send. YAAT's main command line keeps its own input.
- **Field-menu pilot picks.** A plain click sends; Shift+click puts the command in the Scope preview (as `$ {callsign} {command}`) for Enter to run.
- **Pilot lens.** All pilot-lens overlays are off by default: the queued-commands badge, the intent path, check-in truth and the RPO queue view.
- **Rollout.** YAAT Scope is built as a new view beside today's Radar (reached from the View menu). The old Radar view is deleted once the new one reaches parity; no long-lived dual renderer.
- **EuroScope tag mode** survives as a template on the new engine. EuroScope tags keep their own EuroScope flyouts; only STARS and ERAM use the field menus.
- **Layout cost.** Each block's layout is cached and re-laid out only when a field changes.
- **Step 3 views.** The dock ships with the SSA and the Conflict alert list (LA/CA/MCI); the Tab list (CRC's FLIGHT PLAN list) and the other CRC lists are not part of step 3.
- **Step 3 toolbar, dock and pref sets** (orchestrator decisions from the canvas's boards 01, 04 and 06 and from CRC, open to the owner):
  - The bar follows the room's profile, not the template: CRC's STARS DCB (a black band of green bevelled tiles) under STARS, CRC's ERAM Master Toolbar under ERAM, and under Mixed the classic bar, one full-width row of buttons in one dark navy theme with a cyan active state. YAAT's own controls sit on the DCB's YAAT page and in the Master Toolbar's YAAT menu, and a CRC tile or button with no YAAT feature is dimmed.

    On the classic bar an opened menu is a tray below the bar, and the main row stays visible; a button shows once its behaviour exists, and later steps' buttons are absent, never disabled. There is no show/hide hotkey: each bar's HIDE button and `.scope bar hide|show` hide it to a SHOW tile and bring it back.
  - The dock is a fixed-width right-hand column that hides when no view is open in it. The SSA is a view, placed by default on the scope at its top-left (torn off), as the canvas draws it.
  - Views float as cards, anchored to the nearest corner as CRC's ERAM tear-offs are. A view moves by a left press on its card title, placed by a click and cancelled by Esc; `.view <ssa|ca|rpoq> tear|dock` are the verbs. Toolbar buttons do not tear off.
  - BRITE ships a group per layer the Scope draws (MAP A, MAP B, TARGETS, FDB, LINE 4, ALERTS, DWELL), scaling colour by value/100 as CRC does; defaults keep today's look (100, MAP B 60, LINE 4 0, DWELL 20), and DWELL lifts a dwelled track toward full brightness by CRC's rule. The SSA draws CRC's UTC time, the primary airport's altimeter, the tracking status and the range; fields whose data YAAT lacks are left out.
  - A pref set saves range, centre, maps, brightness, the DB settings and the views. Pref sets are kept per facility, as CRC keeps STARS pref sets. The Scope's current state also saves itself, and a pref set is a named snapshot on top. The instructor's dwell locks are not saved. The verbs are `.scope pref save|saveas|load|rename|delete`, and the saved state is written when the Scope closes or its facility changes and restored when the Scope opens for a facility.

## Architecture

- **`TrackPresenter`** (new, UI thread, pure): takes (AircraftModel, profile, zoom band, lens, selection, reveal key) and returns a `TrackPresentation` with the block level, a color token, and fields. Each field carries its slot, text, token and action. It has no Skia or Avalonia dependency, so it is unit-testable.
- **`DatablockTemplate` engine** (new): lays the fields out into lines and returns one `FieldRect` list that both drawing and hit-testing use. It carries the STARS, ERAM, Mixed and EuroScope templates, which ends the draw-vs-hit-test duplication described in `docs/radar-rendering.md`.
- **Render thread**: the render snapshot copies the rects; the render thread reads no StyledProperty. Layers draw back to front, each with its own brightness group: maps A/B, weather, rings, routes/tools, history, vectors, targets, blocks, alerts, pilot lens.
- **Actions**: a field action produces command text sent through `SendCommandAsync`, so a menu can do nothing the command line can't. Toolbar and view actions are dot commands (`.scope …`, `.view …`) and echo in the feedback line.
- **Profiles**: STARS, ERAM and Mixed ship as JSON files under `YaatPaths`; a pref set is the same shape holding one user's values. The shape carries the classic bar's button ids (`toolbar`, in `mixed.json` only, since the STARS and ERAM bars are fixed) and the open views (`views`).

## Build order

- [ ] 1. The new YAAT Scope view on the template engine, with the STARS, ERAM, Mixed and EuroScope templates, opened from the View menu beside today's Radar. Progress: the engine and the window (View > Windows > YAAT Scope: video maps, targets, leaders, STARS blocks, ERAM blocks and EuroScope tags, select, menu, pan, zoom) and the Mixed template have landed
- [ ] 2. ERAM altitude line, line-3 status slot, line-4 HSF, VCI, dwell. Progress: step 2a has landed — the ERAM datablock inputs on the wire, the ERAM template with its Template menu pick, and the altitude line; step 2b-ii has landed — the line-3 status slot, the HSF indicator and line 4; step 2b-iii has landed — column 0, the VCI mark and `R`; step 2c-i has landed — the block levels (Limited, Partial, Full) as a presenter input and the hover dwell with CRC's dwell emphasis; step 2c-iii has landed — the Mixed template, the altitude-mismatch mark and both altitudes on dwell; step 2c-ii has landed — the sector dwell lock with its Field-A toggle and the VCI hover preview, so step 2's 2c is complete
- [x] 3. Toolbar with menus, tear-offs and pref sets; views dock with the SSA and lists. Split into 3a (toolbar shell, RANGE, the template pick, `.scope` commands), then 3b (BRITE with DWELL, MAPS, DB) and 3e (the views dock), then 3c (tear-offs), then 3d (pref sets); all five parts have landed.
- [x] 4. Profiles and zoom bands (profile picked from the student position); one Vector control; one Rings tool; TDM toggle. Follow-up: TDM-only maps and the ground-target block landed (YAAT-2336).
- [ ] 5. Field menus split scope data from pilot commands (click sends, Shift+click stages); middle-click executes; measure, CRR, speed-to-time; CRC-dialect entries in the Scope's own preview area. Split into YAAT-2373 to YAAT-2381; design notes in [step-5-map.md](step-5-map.md)
- [ ] 6. Pilot lens (off by default): intent path, queued-commands badge, check-in truth, RPO queue view. Progress: step 6a has landed — the PILOT LENS menu and `.scope lens`, the LENS brightness group, and the intent path; step 6b has landed — the QUEUE toggle and the queued-commands badge; step 6c has landed — the CHECKIN toggle and the check-in tag; step 6d has landed — the RPO QUEUE view
- [ ] 7. Parity check against today's Radar, then delete the old view, `RadarDatablockLayout`, and the pieces the engine replaced

## Tests that matter

- Altitude notation: every row of ERAM Table 3 (`docs/crc/eram.md` § FDB Line 2) as a `TrackPresenter` test case.
- Line-3 priority order; the STARS FDB criteria (`docs/crc/stars.md` § Full Data Blocks), one test each.
- Geometry: for every drawn field, the hit-test returns the same rect.
- Zoom bands: a manual change stays pinned until AUTO.
- The ERAM/STARS altitude mismatch marker.
- Pilot lens: off draws nothing, the intent path draws only with the lens and PATH on, and LENS 0 draws nothing (`ScopeIntentPathTests`, `ScopeLensTests`); the queued-commands badge draws only with the lens and QUEUE on and counts only non-`[Active]` lines (`ScopeQueueBadgeTests`); the check-in tag shows the highest of CALL, VCI NO CALL, NO CALL and VCI UNSET, the last two only on the viewer's own tracks (`ScopeCheckInTests`).

## Reviews owed

- `aviation-sim-expert` on the CA mirroring, the ATPA display, the pilot-lens intent path, and the scope-entry vs pilot-command split.
- `csharp-reviewer` on each step.
