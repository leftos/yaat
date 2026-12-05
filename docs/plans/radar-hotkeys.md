# Plan: STARS and ERAM hot keys in the Radar view

## Answer in brief

- The Radar already has a STARS/ERAM keyboard layer: `ScopeView` (src/Yaat.Client/Views/Scope/ScopeView.axaml.cs) takes typed text, Enter, Backspace, Up/Down history, Esc, Ctrl+M, Ctrl+Shift+T and Ctrl+R, plus the key table's rows (`ScopeKeyTable`), which later slices filled. The rows below the inventory say which of CRC's keys are still unbound.
- There is no F-key to canonical-command binding anywhere in the client (so no "TC on F4"). `rg` for `Key.F`/`"F<n>"` under src/Yaat.Client finds only the key table's seeds (`ScopeKeyTable`), the SendKeys test parser (`SendKeysParser`) and the global key map (`SharpHookKeyMap`). Settings only accepts a bare F-key as a rebind of a fixed action (`SettingsViewModel`).
- `End` (STARS MIN) is the cheapest high-value key: the entry parser already understands `MIN` (`StarsEntryParser`, ScopeViewModel.MinSep.cs). It only needed a key seed, one row in `ScopeKeyTable`, plus a decision on how `MIN` starts (see Slice 1).
- Two clashes are real: the focus-input key (backtick, `OemTilde`) against CRC's Δ/ERAM clear-weather backtick, and Ctrl+Shift+T used by two YAAT features at once. Ctrl+T (YAAT take control) deliberately replaces CRC's Ctrl+T top-down toggle already.

## How the Radar handles keys today (code map)

| Layer | File | What it does |
| --- | --- | --- |
| App-wide window hotkeys | src/Yaat.Client/Views/WindowHotkeys.cs (class handler, Bubble) | Focus input, always on top, measure (Ctrl+M), take control, quick bookmark, pop-outs, Settings. Runs only if no earlier handler set Handled |
| Radar tunnel handler | `ScopeView` (AddHandler Tunnel on the top level; `OnTopLevelKeyDown`) | Esc chain, Ctrl+M, Ctrl+Shift+T (TDM). Only while the Scope has focus (`IsKeyFocusInside`): always in a pop-out, only on Scope focus when docked |
| Canvas key path | `ScopeCanvas` raises `EntryKeyDown`; `ScopeView` subscribes `OnCanvasKeyDown` | `RunKeyHooks` (route drawing, ScopeView.Features.cs), then `RunEntryKey` |
| Text typing | ScopeView `OnCanvasTextInput` -> `ScopeViewModel.TypeEntryText` (ScopeViewModel.Entry.cs) | STARS uppercases printable ASCII; ERAM and Mixed drop control characters only; ERAM maps `[` `]` backtick `~` (src/Yaat.Client/Views/Scope/Entries/ScopeEramKeys.cs) |
| Key table | `ScopeView.RunScopeKey` (canvas `EntryKeyDown` -> `ScopeView.OnCanvasKeyDown` -> `RunEntryKey`) -> `ScopeViewModel.StartKeyEntry` (ScopeViewModel.Entry.cs) over `ScopeKeyTable` (Views/Scope/Entries/ScopeKeyTable.cs) | Built (slices 0 and 1, then 7): F3 INIT, F4 TERM, F5 HND, F7 MF, F11 CA and End MIN, each with exactly no modifier (Shift, Ctrl or Alt pass on); slice 2 added the ERAM rows, F1 QF, F2 QP, F3 QT, F4 QX, F5 QZ, F6 QU, F7 QL, F8 QQ, F9 QB, Shift+F1 DM and Shift+F8 QR; slice 7 added the ERAM action rows PgUp and PgDn (vector), Ctrl+Shift+B (brightness default), Ctrl+Shift+O (RDB offset) and Ins (insert toggle); on Mixed the dialect is the selected track's owner's (`MixedKeyDialect`), or with no or an unowned track the one dialect that binds the key; EuroScope gets false; the seed replaces the preview, drops a pending *T anchor and resets entry history |
| Editing keys | `ScopeView.RunEditingKey`, `RunLayoutKey` | Ctrl+R recall and Ctrl+Del clear response (`ActionModifier`; ERAM and Mixed), Left/Right and Ctrl+PgUp/PgDn caret moves (ERAM and Mixed), Enter runs, Back, Up/Down history; other Ctrl/Alt/Meta chords pass on; Ins, PgUp, PgDn, Ctrl+Shift+B and Ctrl+Shift+O are key-table action rows (slice 7); no Home, End or Del handling |
| Bar Esc | src/Yaat.Client/Views/Scope/Toolbar/Dcb/StarsDcbBar.cs, Toolbar/Eram/EramBar.cs | Esc closes DCB submenu or ERAM menu; the Scope's Esc chain leaves it alone while a submenu is open (`ScopeView.OnTopLevelKeyDown`) |
| Esc chain | ScopeView.Features.cs (`HandleEscape`) | anchor, measure prompt, canvas modes, VM modes, entry, drag, measure, tools, rings |
| Field popups | src/Yaat.Client/Views/Scope/FieldMenus/ScopeDataPopupBase.cs | Esc closes |
| YAAT shortcuts, defaults | src/Yaat.Client.Core/Services/UserPreferences.cs | AircraftSelect `Add` (numpad +, only in the command input: CommandInputView.axaml.cs), FocusInput `OemTilde`, TakeControl Ctrl+T, AlwaysOnTop Ctrl+Shift+T, QuickBookmark Ctrl+B, PopOutRadar Ctrl+Shift+R, OpenSettings Ctrl+, , PTT RightCtrl (global hook, MainWindow.axaml.cs) |
| Fixed chords | WindowHotkeys.cs (`FixedChordsFor`) | Ctrl+M measure, Ctrl+F (Strips, vTDLS, Notes), Ctrl+H, Ctrl+D (ground debug overlay), Ctrl+Shift+N |

User-facing table of the Radar keys: USER_GUIDE.md, the Radar key table. Settings keybind clash check: docs/client-settings-and-menus.md, the Hotkeys paragraph.

## STARS inventory (docs/crc/stars.md, "STARS Keys" table at :1030-1065, plus prose)

Status codes: BOUND = works in YAAT Radar today; PARTIAL; NONE = nothing happens; NOSIM = CRC itself does not simulate it.

| Key | CRC action | YAAT Radar today | Clash |
| --- | --- | --- | --- |
| F1 (hold) | Beacon code readout ("beaconator"); replaces callsigns with beacon/ADS-B callsign, forces PDB to FDB, shows LDB/FDB on filtered tracks (stars.md:735, :994) | NONE; also the canvas has no KeyUp hook (only EntryKeyDown), so hold semantics need a new up event | none |
| Ctrl+F1 CNTR | Re-center scope | NONE | none |
| Ctrl+F2 MAPS | Open DCB MAPS submenu | NONE (entry word MAPS is parsed but `Unsupported`, StarsEntryParser.cs) | none |
| Ctrl+F3 BRITE | Open DCB BRITE submenu | NONE | none |
| Ctrl+F4 LDR | DCB LDR function | NONE | none |
| Ctrl+F5 CHAR SIZE | Open CHAR SIZE submenu | NONE | none |
| Ctrl+F7 SHIFT | Toggle main/aux DCB | NONE | none |
| Ctrl+F8 DCB | Toggle DCB display | NONE (bar hide exists: ScopeViewModel.Toolbar.cs `SetBarHidden`) | none |
| Ctrl+F9 RNG RING | DCB RR function | NONE | none |
| Ctrl+F10 RANGE | DCB RANGE function; `RANGE` entry word exists (StarsEntryParser.cs) | NONE | none |
| Ctrl+F11 WX | WX toggle | NONE | none |
| Ins PREF SET | DCB PREF function | NONE | none |
| F2 TRK RPOS | Track reposition ("RP" in preview) | BOUND (slice 6): seeds `RP `; the three click forms complete it | none |
| F3 INIT CNTL | Initiate track: F3, callsign, slew (stars.md:412) | BOUND (ScopeViewModel.Entry.cs) | none |
| F4 TERM CNTL | Drop track (stars.md:414) | BOUND (:261) | none inside Radar; F4 is "Dump the selected item" in another window (USER_GUIDE.md, view unmeasured) |
| F5 HND OFF | Handoff, accept, recall | BOUND (:262) | none |
| F6 FLT DATA | Abbreviated flight plan, "DA" (stars.md:761, :996) | Built: F6 starts `DA `; the text goes to the server's FlightData STARS function, with its readout (YAAT-3460); the implied `<AID>(fields)` form is not parsed (unmeasured) | none |
| F7 MULTI FUNC | Multifunction entry | BOUND (:263) | none |
| backtick Δ | Delta (scratchpad prefix) | Typed text only if the key reaches the canvas | CLASH: FocusInputKey `OemTilde` (UserPreferences.cs) is handled at Bubble by WindowHotkeys.cs in the Scope window and the docked main window, so the backtick moves focus to the command box instead of typing Δ (code reading, not run) |
| F9 VFR PLAN | VFR flight plan, "VP" (stars.md:741) | Built: F9 starts `VP `, sent to the server's VfrPlan STARS function, with its readout (YAAT-3459) | none |
| F11 CA | Conflict alert entry | BOUND (:264) | none |
| F13 or Shift+F3 | Coordination list functions (stars.md:1330-1363) | Built: F13 and Shift+F3 start `CO `; the text goes to the server's Coordination STARS function (bare `CO` acknowledges the single pending message), and the RUNDOWN list renders (src/Yaat.Client/Views/Scope/RundownRows.cs) (YAAT-3461) | Shift+F3 is Strips/vTDLS "previous match" (USER_GUIDE.md; different window, no clash in Radar) |
| End MIN | Min separation (stars.md:1065) | NONE as a key; the `MIN` word is typed and parsed (StarsEntryParser.cs, ScopeViewModel.MinSep.cs) | none |
| Home + slew | Private message asking a pilot to contact on your primary (stars.md:1441) | NONE | none |
| F8, F10, F12, F14, F16, CORE, SIGN ON, SITE, MODE, TRK SUSP, TGT GEN | Not simulated by CRC | n/a | n/a |
| Alt+F12, Shift+F12, Shift+Alt+F12 | Secondary display sign-in/out, activate (stars.md:907-909) | NONE; secondary displays do not exist in YAAT | none |
| Ctrl+D | Display Settings window (stars.md:988) | NONE in Radar (Ctrl+D is the ground debug overlay, GroundView.axaml.cs, Ground view only) | none in Radar |
| Ctrl+T | Toggle top-down mode (stars.md:954, :1244) | Remapped: YAAT puts TDM on Ctrl+Shift+T (ScopeView.axaml.cs) | CLASH with design: Ctrl+T is YAAT Take control (UserPreferences.cs, WindowHotkeys.cs) |
| Ctrl+mouse wheel | Range 3 NM per step; plain wheel 1 NM (stars.md:1245-1246) | Wheel zooms (USER_GUIDE.md); Ctrl+wheel is the MVA key held (ScopeCanvas.MapTools.cs); exact steps unmeasured | possible, unmeasured |
| Ctrl+Shift+click | Start a track (stars.md:939) | Ctrl+click opens flight-plan editor (USER_GUIDE.md) | partial overlap, mouse not key |
| Esc | DCB submenu: Esc/DONE closes (stars.md:80) | BOUND, Esc chain (ScopeView.Features.cs) | none |
| Enter | Execute preview | BOUND (ScopeView.axaml.cs) | none |
| Backspace, Up, Down | Edit, history | BOUND (:363-365) | none |
| Space, digits, letters | Typed into preview | BOUND via text input | numpad: see below |
| Numpad | none documented in stars.md or eram.md (rg for keypad/numpad/numeric: no hit) | Numpad digits arrive as text and type; AircraftSelect `Add` (numpad +) is the command input's only (CommandInputView.axaml.cs), not the Radar's | none |

## ERAM inventory (docs/crc/eram.md; the key table is at :1540-1561, extra notes in the prose)

| Key | CRC action | YAAT Radar today | Clash |
| --- | --- | --- | --- |
| F1 | Start QF (flight-plan readout) | BOUND (slice 2) | none |
| Shift+F1 | Start DM | NONE | none |
| F2 | Start QP | NONE | none |
| Shift+F2 | Start QD | NONE: CRC-local, YAAT does not implement it; unbound (YAAT-3409) | none |
| F3 | Start QT | NONE | F3 is STARS INIT only on STARS |
| F4 | Start QX | NONE | none |
| F5 | Start QZ | NONE | none |
| F6 | Start QU | NONE | none |
| F7 | Start QL | NONE | none |
| Shift+F7 | Start WR | NONE: CRC-local, YAAT does not implement it; unbound (YAAT-3409) | none |
| F8 | Start QQ | NONE | none |
| Shift+F8 | Start QR | NONE | none |
| F9 | Start QB | NONE | none |
| F10 (hold) | Show aircraft type in FDB while held (eram.md:675) | NONE; needs a KeyUp | none |
| Ctrl+R | Recall last command | BOUND (`ScopeView.RunLayoutKey`, ERAM and Mixed per USER_GUIDE.md) | none |
| Ctrl+T | Toggle top-down mode (eram.md:1452, :1558) | Remapped to Ctrl+Shift+T | same Ctrl+T clash as STARS |
| Ctrl+Del | Clear Response Area (eram.md:98, :1559) | BOUND (slice 7; ERAM and Mixed, the entry stays; Esc still clears entry and response together) | none |
| Ctrl+Shift+B | Reset default brightness (eram.md:1560) | BOUND (slice 7; `.scope brite default`) | none |
| Ctrl+Shift+O | Cycle RDB offset (eram.md:844, :1561) | BOUND (slice 7; `.scope rdb`, saved in pref sets) | none |
| Ctrl+Shift+D | Cycle declutter levels (eram.md:1433) | NONE; split out of slice 7 (YAAT-3430) | none (Ctrl+D alone is Ground only) |
| Ctrl+D | Display Settings (eram.md:1574) | NONE | none in Radar |
| Esc | Clear Preview and Feedback areas (eram.md:58); also cancels a view reposition (eram.md:30) | BOUND (entry and response; view move: TearoffLayer, ScopeTearoffLayer.cs) | none |
| Enter | Execute (eram.md:46) | BOUND | none |
| Ctrl+Enter | Cursor to start of next Preview line (eram.md:54) | NONE | none |
| Left/Right/Up/Down arrows | Move the Preview cursor (eram.md:50) | Left/Right BOUND (slice 7); Up/Down are bound to history, not cursor | semantic clash: Up/Down walk history (`ScopeView.RunEditingKey`) |
| Ctrl+PgUp / Ctrl+PgDn | Cursor to start / end of Preview (eram.md:52) | BOUND (slice 7) | none |
| Ins | Toggle overstrike / insert mode (eram.md:60) | BOUND (slice 7; ERAM, and Mixed unless a STARS-owned track is selected) | none |
| PgUp / PgDn | Longer / shorter velocity vector (PTL) lines (eram.md:708) | BOUND (slice 7; steps the VECTOR ladder) | none |
| Alt (held) | Extra GeoMap filters / BCGs in toolbar (eram.md:1277, :1318); Alt+wheel zooms at cursor (eram.md:346) | Alt+drag is YAAT measure (USER_GUIDE.md; ScopeCanvas.cs) | mouse-modifier overlap only |
| Ctrl+Shift+click | Start a track (eram.md:1429) | Ctrl+click opens the flight-plan editor | partial overlap, mouse |
| backtick, [, ], ~ | Type clear weather, up arrow, down arrow, overcast (eram.md:684) | BOUND for typing (ScopeEramKeys.cs) | CLASH for backtick with FocusInputKey, same as STARS (WindowHotkeys.cs) |
| Numpad | none documented | none | none |

## Clashes with YAAT shortcuts, in one list

1. Backtick (`OemTilde`), YAAT focus-input key, against STARS Δ and ERAM clear-weather/free-text marker (eram.md:684, StarsEntryParser Δ scratchpad prefix, stars.md:768). The Scope window and the docked main window both count as focus-input scope (WindowHotkeys.cs `IsFocusInputScope`). Whether the canvas types it first or the hotkey swallows it was not run; the canvas's KeyDown handler does not handle OemTilde (ScopeView.axaml.cs), so the Bubble class handler sees it. Verify with a test before building anything that relies on it.
2. Ctrl+Shift+T: YAAT always-on-top (UserPreferences.cs, WindowHotkeys.cs) and the Radar's TDM toggle (ScopeView.axaml.cs). The Scope's tunnel handler runs first when the Scope has focus, so TDM wins there and always-on-top works elsewhere. docs/client-settings-and-menus.md says Ctrl+Shift+T "stays always-on-top" and USER_GUIDE.md says TDM, with no mention of each other.
3. Ctrl+T: CRC's TDM toggle (stars.md:954, eram.md:1452); YAAT take control (WindowHotkeys.cs, only when an aircraft is selected). YAAT already moved TDM to Ctrl+Shift+T; the plan keeps that.
4. Up/Down: ERAM moves the Preview cursor; YAAT walks entry history (ScopeView.axaml.cs). Changing this changes STARS too.
5. Ctrl+D: STARS/ERAM Display Settings vs ground debug overlay (Ground only, no Radar clash today).
6. F-keys as configurable hotkeys: Settings lets a user bind a bare F-key to any configurable action (SettingsViewModel.cs); the clash check only compares configured keys and FixedChords (WindowHotkeys.cs), so a new Radar-owned key is not seen unless added to FixedChords. WindowHotkeys is Bubble and the Radar's handlers run first, so a Radar F-key wins over a user's rebind inside the Radar.
7. Ctrl+B quick bookmark, Ctrl+, Settings, Ctrl+Shift+R pop-out Radar, Ctrl+M measure, RightCtrl PTT: no CRC counterpart in either table; no clash. Ctrl+F is Strips/vTDLS/Notes only.
8. Docked focus rule: with the Radar docked, Radar keys only act while focus is inside it (ScopeView.axaml.cs). The command box owns F-keys otherwise; a key meant to work "from anywhere" would have to go through WindowHotkeys like Ctrl+T.

## Ranking (value to an instructor running a STARS or ERAM scope, against cost)

Cost: S = one table line, M = new handler/state, L = new feature.

| Rank | Key | Value | Cost | Why |
| --- | --- | --- | --- | --- |
| 1 | STARS End (MIN) | High: the item's headline key; two-click separation check | S: add a word seed; `MIN` parses, MinSep state exists | Needs a decision whether End seeds `MIN ` and waits for the two track clicks |
| 2 | ERAM F1-F9 and Shift+F1/F8 command starters (Shift+F2/F7 unbound, YAAT-3409) | High for ERAM: QF/QP/QT/QX are the daily commands; F-keys are how ERAM controllers start them | S-M: the seeding mechanism exists; new rows for ERAM; built as slice 2, every seeded word is in `EramEntryVerbs.All` | Entry on ERAM is free text, so the key only seeds text |
| 3 | STARS F9 / F6 / F2 / F13 | Medium: VFR plan (VP), flight data (DA), reposition (RP), coordination | M-L: each needs a parser word and a server-side action (StarsEntryParser.cs has none) | Not just keys |
| 4 | STARS F1 beaconator (hold), ERAM F10 type (hold) | Medium-high for a trainer reading beacons and types | M: needs a KeyUp path and a render override (DatablockText.cs) | Hold semantics are new |
| 5 | STARS Ctrl+F1..F11 DCB shortcuts and Ins PREF | Medium: mouse clicks do the same today | M: each routes to an existing bar command; Ctrl+Fn are free in YAAT | Cheap per key once a bar-command dispatcher exists |
| 6 | ERAM Ctrl+Del, Ctrl+Shift+B, Ctrl+Shift+O, Ctrl+Shift+D | Low-medium | S-M each | Each has an existing action somewhere (response clear, brightness, RDB offset); declutter may not exist |
| 7 | ERAM PgUp/PgDn velocity vector length | Medium | M: global PTL length not in the Scope | PTL feature exists per track |
| 8 | Preview cursor keys: Left/Right, Ins, Ctrl+Enter, Ctrl+PgUp/PgDn, Home (STARS) | Low: instructor rarely edits in place | L: the entry model was append-only (built as slice 7: `EntryCaret`, `IsEntryInsert` in ScopeViewModel.Entry.cs) | Up/Down clash |
| 9 | Home+slew pilot contact message, secondary display F12 chords, Ctrl+D settings window | Low | L or n/a | Not meaningful to YAAT |

## Proposed build order

Slice 0 (built; prereq, one small change): a key-table seam. Replace the hard-coded switch (ScopeViewModel.Entry.cs) with a per-profile table (STARS, ERAM) with modifiers in the key, and make `RunStarsFunctionKey` (ScopeView.axaml.cs) look up by key+modifier instead of only unmodified. Pin it with a test next to the existing F-key tests (test locations: docs/test-map.md, unmeasured). This enables Slices 1, 2, 5.

Slice 1 (built; STARS End = MIN, the item's example): add End to the table, seeding `MIN ` (or `MIN` then waits); decide Enter vs click behaviour with ScopeViewModel.MinSep.cs `TryRunMinSep`/`CompletesMinSep`. Update USER_GUIDE.md.

Slice 2 (built; ERAM F-key starters): ERAM rows in `ScopeKeyTable` for F1-F9, Shift+F1 DM and Shift+F8 QR, seeding `QF ` etc.; Mixed uses `ScopeViewModel.MixedKeyDialect` (the selected track's dialect, else the only dialect that binds the key). Every seeded word is in `EramEntryVerbs.All`, the gate the ERAM entry passes. Shift+F2 (QD) and Shift+F7 (WR) are CRC-local commands YAAT does not implement, so they stay unbound (YAAT-3409).

Slice 3 (built; clash fixes): the Radar dialect key (`UserPreferences.DialectKey`, default Ctrl+backtick while another key is the bare backtick, else the bare backtick, rebindable, in the clash check) types the backtick on the Scope, and the always-on-top hotkey is removed so Ctrl+Shift+T is the Radar TDM key alone. The backtick policy chosen: a separate rebindable key, not a swallowed OemTilde and not a changed focus-input default.

Slice 4 (built; hold keys): `ScopeKeyTable` keeps a separate hold list (`Holds`, `FindHold`) outside the word lookup; `ScopeViewModel.HoldKeyDialect` picks the dialect (`ScopeKeyTable.OnlyHoldDialectOf` on Mixed with no owned track).

The canvas holds each readout by its own key (ScopeCanvas.HoldKeys.cs, `IsReadoutHeld`), so the two are independent: each ends on its own key's release, and `ReleaseReadouts` ends both on focus loss, window deactivation, detach, DataContext change and a profile change.

On Mixed, F1 holds with a STARS-owned track selected, F10 with an ERAM-owned track or none.

STARS F1 swaps the callsign slot for the beacon code in `TrackPresenter` and forces an associated track's block Full in `ScopeRenderer.LevelFor`; ERAM F10 sets `EramLine4Type` in `ScopeCanvas.BuildDisplayOptions`.

Slice 5 (built; STARS Ctrl+F-key DCB shortcuts, Ins PREF, as `ScopeKeyAction` rows in `ScopeKeyTable`, Ctrl+F10 RANGE seeding its word, and a typed `MAPS {n}` toggling the map; Ctrl+F4 LDR and Ctrl+F11 WX answer NOT SUPPORTED): route each to the DCB bar's existing handler (StarsDcbBar.cs); Ctrl+F1 CNTR to the centre/range recentre in ScopeViewModel.

Slice 6 (STARS function words F2/F6/F9/F13): parser words and server commands; a separate plan item each (they are commands, not keys). F9 (YAAT-3459), F6 (YAAT-3460), F13 (YAAT-3461) and F2 RP (YAAT-3462) are built.

Slice 7 (built; ERAM editing and display keys): Ctrl+Del, Ctrl+Shift+B and Ctrl+Shift+O, PgUp/PgDn, Ins as a `ScopeKeyAction` row, then the caret keys (Left/Right, Ctrl+PgUp/PgDn) and Ctrl+Del in `ScopeView.RunLayoutKey`; the entry caret and insert mode live in `ScopeViewModel.Entry.cs`. Ctrl+Shift+D (declutter) is split out to YAAT-3430.

## Decisions (owner rulings)

- Backtick: a dialect key that CRC puts on backtick (the STARS Δ character, the ERAM clear-weather marker) uses backtick when no YAAT keybind holds it, else Shift+backtick, and the user can set it to another key in Settings. Backtick is YAAT's focus-input key by default, so the STARS Δ default is Shift+backtick.
- The new Radar hot keys work only while the Radar view has keyboard focus, like the STARS function keys today.
- On a profile that mixes STARS and ERAM, a dialect-specific key follows the selected track's dialect.
- Every slice below is booked as its own issue, planned in vNext+1.

## Tests that pin today's behaviour

ScopeEntryTests (tests/Yaat.Client.UI.Tests/Views/ScopeEntryTests.cs) drives the keys through the canvas, `ScopeKeyTableTests` (tests/Yaat.Client.Tests/Views/Scope/ScopeKeyTableTests.cs) pins the table's rows and exact-modifier match.

## Doc updates a build touches

USER_GUIDE.md (Radar keys table), docs/radar-rendering.md (ScopeView, ScopeViewModel.Entry rows), docs/client-settings-and-menus.md (Ctrl+Shift+T), CHANGELOG.md.
