# Plan: STARS and ERAM hot keys in the Radar view

PROTOCOL: 1 overlay: none (no docs/agents/explore.md), read CLAUDE.md; 2 README: skipped (docs/README.md not opened, grepped docs/radar-rendering.md and docs/client-settings-and-menus.md directly); 3 Task Index: skipped (docs/architecture.md not opened, so no row was checked); 4 design docs: none read (docs/plans/yaat-scope/README.md not opened); 5 source: done, from the files radar-rendering.md and rg named; 6 tree search: done for key handling (rg over src/Yaat.Client for Key., KeyDown, KeyModifiers). Everything below is read from source or docs this run unless marked unmeasured. Nothing was run, so the clash behaviours are read from code, not observed.

## Answer in brief

- The Radar already has a STARS/ERAM keyboard layer: `ScopeView` (src/Yaat.Client/Views/Scope/ScopeView.axaml.cs) takes typed text, Enter, Backspace, Up/Down history, Esc, Ctrl+M, Ctrl+Shift+T, Ctrl+R, and on STARS only the unmodified F3, F4, F5, F7 and F11. That is the only key-to-function mapping. Nothing else in CRC's two key tables is bound.
- There is no F-key to canonical-command binding anywhere in the client (so no "TC on F4"). `rg` for `Key.F`/`"F<n>"` under src/Yaat.Client finds only the STARS entry seeds (src/Yaat.Client/ViewModels/ScopeViewModel.Entry.cs:260-264), the SendKeys test parser (src/Yaat.Client/Automation/Handlers/SendKeysParser.cs:243) and the global key map (src/Yaat.Client/Services/SharpHookKeyMap.cs:108-126). Settings only accepts a bare F-key as a rebind of a fixed action (src/Yaat.Client/ViewModels/SettingsViewModel.cs:1800-1803).
- `End` (STARS MIN) is the cheapest high-value key: the entry parser already understands `MIN` (src/Yaat.Client/Views/Scope/Entries/StarsEntryParser.cs:390, ScopeViewModel.MinSep.cs). It only needs a key seed, one line in the table at ScopeViewModel.Entry.cs:258-266 plus a decision on how `MIN` starts (see Slice 1).
- Two clashes are real: the focus-input key (backtick, `OemTilde`) against CRC's Δ/ERAM clear-weather backtick, and Ctrl+Shift+T used by two YAAT features at once. Ctrl+T (YAAT take control) deliberately replaces CRC's Ctrl+T top-down toggle already.

## How the Radar handles keys today (code map)

| Layer | File | What it does |
| --- | --- | --- |
| App-wide window hotkeys | src/Yaat.Client/Views/WindowHotkeys.cs:98 (class handler, Bubble) | Focus input, always on top, measure (Ctrl+M), take control, quick bookmark, pop-outs, Settings. Runs only if no earlier handler set Handled (WindowHotkeys.cs:103) |
| Radar tunnel handler | src/Yaat.Client/Views/Scope/ScopeView.axaml.cs:212 (AddHandler Tunnel on the top level), body :238-280 | Esc chain, Ctrl+M, Ctrl+Shift+T (TDM). Only while the Scope has focus (`IsKeyFocusInside`, :299-310): always in a pop-out, only on Scope focus when docked |
| Canvas key path | src/Yaat.Client/Views/Scope/ScopeCanvas.cs:566-570 raises `EntryKeyDown`; ScopeView.axaml.cs:91 subscribes `OnCanvasKeyDown` (:327) | `RunKeyHooks` (route drawing, ScopeView.Features.cs:98), then `RunEntryKey` (:337-370) |
| Text typing | ScopeView `OnCanvasTextInput` -> `ScopeViewModel.TypeEntryText` (ScopeViewModel.Entry.cs:215-228) | STARS uppercases printable ASCII; ERAM and Mixed drop control characters only; ERAM maps `[` `]` backtick `~` (src/Yaat.Client/Views/Scope/Entries/ScopeEramKeys.cs:15-45) |
| STARS function keys | ScopeView.axaml.cs:337-342 -> `ScopeViewModel.StartStarsFunctionEntry` (ScopeViewModel.Entry.cs:238-254) and `StarsFunctionWord` (:258-267) | F3 INIT, F4 TERM, F5 HND, F7 MF, F11 CA; unmodified only; STARS profile only (ERAM, Mixed, EuroScope get false); clears the entry and any pending *T anchor |
| Editing keys | ScopeView.axaml.cs:344-370 | Ctrl+R recall (`ActionModifier`; the user guide says ERAM and Mixed), Enter runs, Back, Up/Down history; other Ctrl/Alt/Meta chords pass on; no Left/Right, Home, End, Ins, Del, PgUp, PgDn handling |
| Bar Esc | src/Yaat.Client/Views/Scope/Toolbar/Dcb/StarsDcbBar.cs:354, Toolbar/Eram/EramBar.cs:371 | Esc closes DCB submenu or ERAM menu; the Scope's Esc chain leaves it alone while a submenu is open (ScopeView.axaml.cs:262-267) |
| Esc chain | ScopeView.Features.cs:105-116 (`HandleEscape`) | anchor, measure prompt, canvas modes, VM modes, entry, drag, measure, tools, rings |
| Field popups | src/Yaat.Client/Views/Scope/FieldMenus/ScopeDataPopupBase.cs:355,713 | Esc closes |
| YAAT shortcuts, defaults | src/Yaat.Client.Core/Services/UserPreferences.cs:3662-3669,3156-3167 | AircraftSelect `Add` (numpad +, only in the command input: CommandInputView.axaml.cs:187), FocusInput `OemTilde`, TakeControl Ctrl+T, AlwaysOnTop Ctrl+Shift+T, QuickBookmark Ctrl+B, PopOutRadar Ctrl+Shift+R, OpenSettings Ctrl+, , PTT RightCtrl (global hook, MainWindow.axaml.cs:355) |
| Fixed chords | WindowHotkeys.cs:35-38,44-52 | Ctrl+M measure, Ctrl+F (Strips, vTDLS, Notes), Ctrl+H, Ctrl+D (ground debug overlay), Ctrl+Shift+N |

User-facing table of the Radar keys: USER_GUIDE.md:262-290. Settings keybind clash check: docs/client-settings-and-menus.md:83,103.

## STARS inventory (docs/crc/stars.md, "STARS Keys" table at :1030-1065, plus prose)

Status codes: BOUND = works in YAAT Radar today; PARTIAL; NONE = nothing happens; NOSIM = CRC itself does not simulate it.

| Key | CRC action | YAAT Radar today | Clash |
| --- | --- | --- | --- |
| F1 (hold) | Beacon code readout ("beaconator"); replaces callsigns with beacon/ADS-B callsign, forces PDB to FDB, shows LDB/FDB on filtered tracks (stars.md:735, :994) | NONE; also the canvas has no KeyUp hook (only EntryKeyDown), so hold semantics need a new up event | none |
| Ctrl+F1 CNTR | Re-center scope | NONE | none |
| Ctrl+F2 MAPS | Open DCB MAPS submenu | NONE (entry word MAPS is parsed but `Unsupported`, StarsEntryParser.cs:388) | none |
| Ctrl+F3 BRITE | Open DCB BRITE submenu | NONE | none |
| Ctrl+F4 LDR | DCB LDR function | NONE | none |
| Ctrl+F5 CHAR SIZE | Open CHAR SIZE submenu | NONE | none |
| Ctrl+F7 SHIFT | Toggle main/aux DCB | NONE | none |
| Ctrl+F8 DCB | Toggle DCB display | NONE (bar hide exists: ScopeViewModel.Toolbar.cs `SetBarHidden`) | none |
| Ctrl+F9 RNG RING | DCB RR function | NONE | none |
| Ctrl+F10 RANGE | DCB RANGE function; `RANGE` entry word exists (StarsEntryParser.cs:389) | NONE | none |
| Ctrl+F11 WX | WX toggle | NONE | none |
| Ins PREF SET | DCB PREF function | NONE | none |
| F2 TRK RPOS | Track reposition ("RP" in preview) | NONE; no `RP` word in StarsEntryParser.cs:384-393 | none |
| F3 INIT CNTL | Initiate track: F3, callsign, slew (stars.md:412) | BOUND (ScopeViewModel.Entry.cs:260) | none |
| F4 TERM CNTL | Drop track (stars.md:414) | BOUND (:261) | none inside Radar; F4 is "Dump the selected item" in another window (USER_GUIDE.md:307, view unmeasured) |
| F5 HND OFF | Handoff, accept, recall | BOUND (:262) | none |
| F6 FLT DATA | Abbreviated flight plan, "DA" (stars.md:761, :996) | NONE; no `DA` word, but the implied `<AID>(fields)` form is not parsed either (unmeasured) | none |
| F7 MULTI FUNC | Multifunction entry | BOUND (:263) | none |
| backtick Δ | Delta (scratchpad prefix) | Typed text only if the key reaches the canvas | CLASH: FocusInputKey `OemTilde` (UserPreferences.cs:3663) is handled at Bubble by WindowHotkeys.cs:117 in the Scope window and the docked main window, so the backtick moves focus to the command box instead of typing Δ (code reading, not run) |
| F9 VFR PLAN | VFR flight plan, "VP" (stars.md:741) | NONE | none |
| F11 CA | Conflict alert entry | BOUND (:264) | none |
| F13 or Shift+F3 | Coordination list functions (stars.md:1330-1363) | NONE; Shift+F3 is explicitly refused: the table is unmodified-only (ScopeView.axaml.cs:337-342); the RUNDOWN list renders (src/Yaat.Client/Views/Scope/RundownRows.cs) | Shift+F3 is Strips/vTDLS "previous match" (USER_GUIDE.md:316; different window, no clash in Radar) |
| End MIN | Min separation (stars.md:1065) | NONE as a key; the `MIN` word is typed and parsed (StarsEntryParser.cs:390, ScopeViewModel.MinSep.cs) | none |
| Home + slew | Private message asking a pilot to contact on your primary (stars.md:1441) | NONE | none |
| F8, F10, F12, F14, F16, CORE, SIGN ON, SITE, MODE, TRK SUSP, TGT GEN | Not simulated by CRC | n/a | n/a |
| Alt+F12, Shift+F12, Shift+Alt+F12 | Secondary display sign-in/out, activate (stars.md:907-909) | NONE; secondary displays do not exist in YAAT | none |
| Ctrl+D | Display Settings window (stars.md:988) | NONE in Radar (Ctrl+D is the ground debug overlay, GroundView.axaml.cs:241, Ground view only) | none in Radar |
| Ctrl+T | Toggle top-down mode (stars.md:954, :1244) | Remapped: YAAT puts TDM on Ctrl+Shift+T (ScopeView.axaml.cs:274) | CLASH with design: Ctrl+T is YAAT Take control (UserPreferences.cs:3664, WindowHotkeys.cs:150-158) |
| Ctrl+mouse wheel | Range 3 NM per step; plain wheel 1 NM (stars.md:1245-1246) | Wheel zooms (USER_GUIDE.md:283); Ctrl+wheel is the MVA key held (ScopeCanvas.MapTools.cs:164); exact steps unmeasured | possible, unmeasured |
| Ctrl+Shift+click | Start a track (stars.md:939) | Ctrl+click opens flight-plan editor (USER_GUIDE.md:281) | partial overlap, mouse not key |
| Esc | DCB submenu: Esc/DONE closes (stars.md:80) | BOUND, Esc chain (ScopeView.Features.cs:105) | none |
| Enter | Execute preview | BOUND (ScopeView.axaml.cs:362) | none |
| Backspace, Up, Down | Edit, history | BOUND (:363-365) | none |
| Space, digits, letters | Typed into preview | BOUND via text input | numpad: see below |
| Numpad | none documented in stars.md or eram.md (rg for keypad/numpad/numeric: no hit) | Numpad digits arrive as text and type; AircraftSelect `Add` (numpad +) is the command input's only (CommandInputView.axaml.cs:187), not the Radar's | none |

## ERAM inventory (docs/crc/eram.md; the key table is at :1540-1561, extra notes in the prose)

| Key | CRC action | YAAT Radar today | Clash |
| --- | --- | --- | --- |
| F1 | Start QF (flight-plan readout) | NONE (StartStarsFunctionEntry returns false off STARS, ScopeViewModel.Entry.cs:241-244) | none |
| Shift+F1 | Start DM | NONE | none |
| F2 | Start QP | NONE | none |
| Shift+F2 | Start QD | NONE | none |
| F3 | Start QT | NONE | F3 is STARS INIT only on STARS |
| F4 | Start QX | NONE | none |
| F5 | Start QZ | NONE | none |
| F6 | Start QU | NONE | none |
| F7 | Start QL | NONE | none |
| Shift+F7 | Start WR | NONE | none |
| F8 | Start QQ | NONE | none |
| Shift+F8 | Start QR | NONE | none |
| F9 | Start QB | NONE | none |
| F10 (hold) | Show aircraft type in FDB while held (eram.md:675) | NONE; needs a KeyUp | none |
| Ctrl+R | Recall last command | BOUND (ScopeView.axaml.cs:350, ERAM and Mixed per USER_GUIDE.md:272) | none |
| Ctrl+T | Toggle top-down mode (eram.md:1452, :1558) | Remapped to Ctrl+Shift+T | same Ctrl+T clash as STARS |
| Ctrl+Del | Clear Response Area (eram.md:98, :1559) | NONE (Esc clears entry and response together) | none |
| Ctrl+Shift+B | Reset default brightness (eram.md:1560) | NONE | none |
| Ctrl+Shift+O | Cycle RDB offset (eram.md:844, :1561) | NONE | none |
| Ctrl+Shift+D | Cycle declutter levels (eram.md:1433) | NONE | none (Ctrl+D alone is Ground only) |
| Ctrl+D | Display Settings (eram.md:1574) | NONE | none in Radar |
| Esc | Clear Preview and Feedback areas (eram.md:58); also cancels a view reposition (eram.md:30) | BOUND (entry and response; view move: TearoffLayer, ScopeTearoffLayer.cs:302) | none |
| Enter | Execute (eram.md:46) | BOUND | none |
| Ctrl+Enter | Cursor to start of next Preview line (eram.md:54) | NONE; the YAAT preview has no cursor movement at all (only a caret at the end) | none |
| Left/Right/Up/Down arrows | Move the Preview cursor (eram.md:50) | Up/Down are bound to history, not cursor; Left/Right NONE | semantic clash: Up/Down walk history (ScopeView.axaml.cs:364-365) |
| Ctrl+PgUp / Ctrl+PgDn | Cursor to start / end of Preview (eram.md:52) | NONE | none |
| Ins | Toggle overstrike / insert mode (eram.md:60) | NONE; the preview only appends | none |
| PgUp / PgDn | Longer / shorter velocity vector (PTL) lines (eram.md:708) | NONE; YAAT has per-track PTLs (ScopeViewModel.Ptl.cs) but no global length key | none |
| Alt (held) | Extra GeoMap filters / BCGs in toolbar (eram.md:1277, :1318); Alt+wheel zooms at cursor (eram.md:346) | Alt+drag is YAAT measure (USER_GUIDE.md:282; ScopeCanvas.cs:994) | mouse-modifier overlap only |
| Ctrl+Shift+click | Start a track (eram.md:1429) | Ctrl+click opens the flight-plan editor | partial overlap, mouse |
| backtick, [, ], ~ | Type clear weather, up arrow, down arrow, overcast (eram.md:684) | BOUND for typing (ScopeEramKeys.cs:15-45) | CLASH for backtick with FocusInputKey, same as STARS (WindowHotkeys.cs:117) |
| Numpad | none documented | none | none |

## Clashes with YAAT shortcuts, in one list

1. Backtick (`OemTilde`), YAAT focus-input key, against STARS Δ and ERAM clear-weather/free-text marker (eram.md:684, StarsEntryParser Δ scratchpad prefix, stars.md:768). The Scope window and the docked main window both count as focus-input scope (WindowHotkeys.cs:187-188 `IsFocusInputScope`). Whether the canvas types it first or the hotkey swallows it was not run; the canvas's KeyDown handler does not handle OemTilde (ScopeView.axaml.cs:327-370), so the Bubble class handler sees it. Verify with a test before building anything that relies on it.
2. Ctrl+Shift+T: YAAT always-on-top (UserPreferences.cs:3665, WindowHotkeys.cs:124) and the Radar's TDM toggle (ScopeView.axaml.cs:274). The Scope's tunnel handler runs first when the Scope has focus, so TDM wins there and always-on-top works elsewhere. docs/client-settings-and-menus.md:83 says Ctrl+Shift+T "stays always-on-top" and USER_GUIDE.md:271 says TDM, with no mention of each other.
3. Ctrl+T: CRC's TDM toggle (stars.md:954, eram.md:1452); YAAT take control (WindowHotkeys.cs:150-158, only when an aircraft is selected). YAAT already moved TDM to Ctrl+Shift+T; the plan keeps that.
4. Up/Down: ERAM moves the Preview cursor; YAAT walks entry history (ScopeView.axaml.cs:364-365). Changing this changes STARS too.
5. Ctrl+D: STARS/ERAM Display Settings vs ground debug overlay (Ground only, no Radar clash today).
6. F-keys as configurable hotkeys: Settings lets a user bind a bare F-key to any configurable action (SettingsViewModel.cs:1800-1803); the clash check only compares configured keys and FixedChords (WindowHotkeys.cs:44-52), so a new Radar-owned key is not seen unless added to FixedChords. WindowHotkeys is Bubble and the Radar's handlers run first, so a Radar F-key wins over a user's rebind inside the Radar.
7. Ctrl+B quick bookmark, Ctrl+, Settings, Ctrl+Shift+R pop-out Radar, Ctrl+M measure, RightCtrl PTT: no CRC counterpart in either table; no clash. Ctrl+F is Strips/vTDLS/Notes only.
8. Docked focus rule: with the Radar docked, Radar keys only act while focus is inside it (ScopeView.axaml.cs:299-310). The command box owns F-keys otherwise; a key meant to work "from anywhere" would have to go through WindowHotkeys like Ctrl+T.

## Ranking (value to an instructor running a STARS or ERAM scope, against cost)

Cost: S = one table line, M = new handler/state, L = new feature.

| Rank | Key | Value | Cost | Why |
| --- | --- | --- | --- | --- |
| 1 | STARS End (MIN) | High: the item's headline key; two-click separation check | S: add a word seed; `MIN` parses, MinSep state exists | Needs a decision whether End seeds `MIN ` and waits for the two track clicks |
| 2 | ERAM F1-F9 and Shift+F1/F2/F7/F8 command starters | High for ERAM: QF/QP/QT/QX are the daily commands; F-keys are how ERAM controllers start them | S-M: the seeding mechanism exists; new table for ERAM; which words are accepted by the ERAM entry builder is unmeasured (ScopeEramEntryBuilder.cs) | Entry on ERAM is free text, so the key only seeds text |
| 3 | STARS F9 / F6 / F2 / F13 | Medium: VFR plan (VP), flight data (DA), reposition (RP), coordination | M-L: each needs a parser word and a server-side action (StarsEntryParser.cs:384-393 has none) | Not just keys |
| 4 | STARS F1 beaconator (hold), ERAM F10 type (hold) | Medium-high for a trainer reading beacons and types | M: needs a KeyUp path and a render override (DatablockText.cs) | Hold semantics are new |
| 5 | STARS Ctrl+F1..F11 DCB shortcuts and Ins PREF | Medium: mouse clicks do the same today | M: each routes to an existing bar command; Ctrl+Fn are free in YAAT | Cheap per key once a bar-command dispatcher exists |
| 6 | ERAM Ctrl+Del, Ctrl+Shift+B, Ctrl+Shift+O, Ctrl+Shift+D | Low-medium | S-M each | Each has an existing action somewhere (response clear, brightness, RDB offset); declutter may not exist |
| 7 | ERAM PgUp/PgDn velocity vector length | Medium | M: global PTL length not in the Scope | PTL feature exists per track |
| 8 | Preview cursor keys: Left/Right, Ins, Ctrl+Enter, Ctrl+PgUp/PgDn, Home (STARS) | Low: instructor rarely edits in place | L: the entry model is append-only (ScopeViewModel.Entry.cs `SetEntry`, `BackspaceEntry`) | Up/Down clash |
| 9 | Home+slew pilot contact message, secondary display F12 chords, Ctrl+D settings window | Low | L or n/a | Not meaningful to YAAT |

## Proposed build order

Slice 0 (prereq, one small change): a key-table seam. Replace the hard-coded switch (ScopeViewModel.Entry.cs:258-267) with a per-profile table (STARS, ERAM) with modifiers in the key, and make `RunStarsFunctionKey` (ScopeView.axaml.cs:337-342) look up by key+modifier instead of only unmodified. Pin it with a test next to the existing F-key tests (test locations: docs/test-map.md, unmeasured). This enables Slices 1, 2, 5.

Slice 1 (STARS End = MIN, the item's example): add End to the table, seeding `MIN ` (or `MIN` then waits); decide Enter vs click behaviour with ScopeViewModel.MinSep.cs `TryRunMinSep`/`CompletesMinSep`. Update USER_GUIDE.md:275.

Slice 2 (ERAM F-key starters): ERAM table F1-F9 plus the Shift variants, seeding `QF ` etc. Needs a decision on Mixed (a Mixed profile can hold either dialect, and `StartStarsFunctionEntry` returns false there: ScopeViewModel.Entry.cs:241) and a check that ScopeEramEntryBuilder accepts every seeded word.

Slice 3 (clash fixes, can go first): decide the backtick policy (Radar swallows OemTilde when the Scope has focus, or the focus-input key defaults to something else), and add a note that Ctrl+Shift+T is shared. Needs a failing test first (CLAUDE.md TDD rule).

Slice 4 (hold keys): add a KeyUp event on ScopeCanvas next to `EntryKeyDown` (ScopeCanvas.cs:566); F1 beacon readout and ERAM F10 type readout as render-time overrides in the datablock text path (src/Yaat.Client/Views/Map/DatablockText.cs).

Slice 5 (STARS Ctrl+F-key DCB shortcuts, Ins PREF): route each to the DCB bar's existing handler (StarsDcbBar.cs); Ctrl+F1 CNTR to the centre/range recentre in ScopeViewModel.

Slice 6 (STARS function words F2/F6/F9/F13): parser words and server commands; a separate plan item each (they are commands, not keys).

Slice 7 (ERAM editing and display keys): Ctrl+Del, Ctrl+Shift+B/O/D, PgUp/PgDn, then cursor keys last.

## Decisions (owner rulings)

- Backtick: a dialect key that CRC puts on backtick (the STARS Δ character, the ERAM clear-weather marker) uses backtick when no YAAT keybind holds it, else Shift+backtick, and the user can set it to another key in Settings. Backtick is YAAT's focus-input key by default, so the STARS Δ default is Shift+backtick.
- The new Radar hot keys work only while the Radar view has keyboard focus, like the STARS function keys today.
- On a profile that mixes STARS and ERAM, a dialect-specific key follows the selected track's dialect.
- Every slice below is booked as its own issue, planned in vNext+1.

## Tests that pin today's behaviour

Not located this run (docs/test-map.md not opened); `rg` the test project for `StartStarsFunctionEntry` and `OnTopLevelKeyDown` before Slice 0.

## Doc updates a build touches

USER_GUIDE.md:262-290 (Radar keys table), docs/radar-rendering.md (ScopeView, ScopeViewModel.Entry rows), docs/client-settings-and-menus.md:83 (Ctrl+Shift+T), CHANGELOG.md.

DOC DRIFT
- docs/client-settings-and-menus.md:83 says Ctrl+Shift+T "stays always-on-top"; USER_GUIDE.md:271 and ScopeView.axaml.cs:274 use the same chord for Radar TDM. Code is right (both exist, Radar wins with focus); the owner is client-settings-and-menus.md plus the user guide, which should name the overlap.
- docs/crc/stars.md:954 and docs/crc/eram.md:1452 give Ctrl+T for TDM; YAAT binds Ctrl+T to take control and TDM to Ctrl+Shift+T. Not drift in the CRC copies (they are CRC's reference); the user guide should say the key differs.
- ScopeView.axaml.cs:54 and ScopeViewModel.Entry.cs:241 say function keys pass on for ERAM; consistent with code, but the user guide row at :275 does not say STARS only for all F-keys; it does ("On the STARS profile"). No drift found there.

TASK INDEX GAP
- The Task Index (docs/architecture.md) was not read, so no row was judged. The answer took many reads beyond one doc (WindowHotkeys.cs, ScopeView.axaml.cs, ScopeViewModel.Entry.cs, ScopeCanvas.cs, UserPreferences.cs, StarsEntryParser.cs, the two crc docs). A row "Add or change a Radar key (STARS/ERAM function or hot key)" should list: src/Yaat.Client/Views/Scope/ScopeView.axaml.cs (OnTopLevelKeyDown, RunEntryKey), src/Yaat.Client/ViewModels/ScopeViewModel.Entry.cs (StartStarsFunctionEntry), src/Yaat.Client/Views/Scope/Entries/StarsEntryParser.cs, src/Yaat.Client/Views/WindowHotkeys.cs, USER_GUIDE.md Radar keys table.

MISSING ENTRY POINT
- none found, but docs/README.md and docs/architecture.md were not opened, so unchecked. "Radar" versus "Scope" is explained at docs/radar-rendering.md:9.
