# Radar datablock layout and states

What a datablock says and where it goes: its lines and flash slots, IDENT, conflict and beacon-code alerts, the student-scope view and deconfliction. Part of [radar-rendering.md](radar-rendering.md).

## Datablock and tag layout

The Scope lays each block out once, in `ScopeFrame`, from the text `TrackPresenter` builds for the track's template (`ScopeTemplates.cs`, `DatablockTemplate.cs`, `FieldRect.cs`); the renderer, the hit tests and the deconfliction all read that one layout. The Radar engine section of [radar-datablocks.md](radar-datablocks.md) lists the files and the STARS, ERAM and EuroScope slots. The STARS full block's lines, top to bottom:
1. Callsign (`*`-suffixed for VFR), then the `(LDB)`/`(PDB)` mark when it shows, then ` PO` (the `PointoutMark` slot) while a point-out of the track is pending. The pending point-out also turns the whole block steady yellow (`ScopeBlockColor.StudentPointout`, set in `TrackPresenter.BlockColorFor` whatever the recipient and whatever `SyncStudentDatablockColors` says), above the RPO tint and below the middle-click highlight; ERAM and EuroScope blocks show neither. The mark is not clickable.
2. Altitude-hundreds + speed-tens + CWT/type, with a flashing `ID` appended while the aircraft is identing
   (see **IDENT** below).
3. Beacon-code mismatch (`SquawkLine`, e.g. `1200 0301`) — the reported code solid, then the assigned code
   dim-pulsing, when they differ (see **Beacon-code mismatch** below). Empty when the codes match / it's suppressed.
4. Owner + flashing handoff + scratchpads (`.sp1 +sp2`) + `[assignedTo]`.
   The owner text is `AircraftModel.OwnerDisplay`, which carries the student scope's position symbol after an owner in
   another facility (`3Y(1)`, during a handoff `3Y(1) >1F`) unless the symbol repeats the owner's first or last letter or digit (a centre sector `C44` stays bare); see [crc-display-state.md](crc-display-state.md#trackowner--how-ownership-broadcasts).
   The `.sp1` slot renders `DatablockText.EffectiveScratchpad1(ac)` — the controller-entered `Scratchpad1` when
   set, otherwise the server-resolved `AutoScratchpad1` (the STARS destination fallback). The two render identically,
   deliberately: CRC does not distinguish them, so the instructor mirror shows exactly what the student's scope shows.
   See [crc-display-state.md](crc-display-state.md#automatic-primary-scratchpad) for the gating rules. The same helper
   backs the EuroScope template and `DatablockText.BuildCollapsedLines`, so all three stay in lockstep.
5. `ModeC` (rendered struck-through) when the transponder is in Standby.
6. `NoLndgClnc` warning (red, flashing).
7. Conflict alert (`ConflictLine`, red, flashing) — `CA 2.4/800` / `MCI 2.4/800`. See **Conflict alerts** below.
8. Instructor note (amber) at the bottom of the block.

An ATPA in-trail distance (steady, state-coloured) sits at the right end of line 2 when the aircraft is the trailing member of an ATPA pair and ATPA is on. See [ATPA cones](radar-tools.md#atpa-cones).

The EuroScope template is the upstream four-line tag: owner initials (or `--`) + callsign + the owner sector (`OwnerSector`, from `OwnerDisplay`, blank while unowned) + the flashing handoff (`>` and the target sector, its own field right after the sector, shown only while a handoff is set); type/CWT + destination + the next fix (`NextFix`: `FixList.NextFix`, or the placeholder `COPX` while the aircraft flies to none) + a flashing `ID` while identing; current altitude + assigned altitude `(NNN)` + assigned speed `Snnn`/`ASP` + assigned heading `Hnnn`/`AHDG`; `Rrwy` + scratchpads (only when at least one is set); then the beacon-code mismatch, `ModeC`, `NoLndgClnc`, the conflict alert, the note and, last, a pending point-out's sectors (`PointoutSectors`, `PO 1M>2N` in the STARS point-out yellow, only while both codes are known) as needed. Each but the point-out is a clickable field with a `ScopeFieldAction`, and an empty assigned field still emits its placeholder (`ASP`, `AHDG`, `(---)`) so the click target stays stable when nothing is assigned. The frozen text of this block is `tests/Yaat.Client.Tests/Views/Scope/Golden/euroscope-block.json`, which `ScopeTemplateParityTests` compares the template with, as `Golden/stars-full-block.json` does for the STARS block.

### Flash slots

The handoff indicator, the `NoLndgClnc` warning, the conflict alert, and the `ID` ident token blink on the shared 500 ms cycle (`MapBlink`). A flashing field **reserves its width and line slot even when the flash is off-phase** (the text is built unconditionally while the condition holds, and the renderer blanks it on the off-phase), so the datablock height and the hit-rect width don't pulse with the flash.

The conflict field reserves the same way, but note **what** it measures: the reserved width comes from the *stable* text
(`DatablockText.BuildConflictLine` called unconditionally while the conflict is active), not from the currently-drawn string. The field
carries live separation values that change as the pair moves, so measuring the drawn string would collapse the rect to
zero on every off-phase.

### IDENT

`ID` blinks fully on/off on the shared 500 ms cycle, and it **reserves its width the same way `NoLndgClnc` reserves its
line slot** — the reservation lives in the *string*. Every builder
(`TrackPresenter`'s line 2, `BuildCollapsedLines`, the minified line) appends the token unconditionally while the ident is
active, so measurement and hit-testing always see it; only the renderer skips drawing it on the off-phase. Because it
is the **last** token on its line, skipping it shifts nothing to its right.

It is **appended after** the CWT/type token (`230 25 D/B738 ID`), not substituted for it — CRC's `BuildFdb` suppresses
`track.Category` while identing, but YAAT keeps the type because the instructor mirror is also a diagnostic surface. The
block widens for the duration.

All the block forms show it — STARS full, collapsed LDB/PDB, minified, and the EuroScope tag. The **Ground view**
does not, matching CRC: `DtoConverter.ToAsdexTrack` carries no ident field.

State arrives as `AircraftModel.IsIdenting` (from `AircraftStateDto.IsIdenting`); the sim clears it after
`AircraftTransponder.IdentDurationSeconds` (18 s). See [training-hub-contract.md](training-hub-contract.md) for the wire
side and why the field must stay in `TrainingDtoFingerprint`.

### Conflict alerts

`ConflictLine` (STARS) and the EuroScope conflict field render when
`AircraftModel.ConflictPeerCallsign` is set and the `ShowConflictAlerts` preference is on.
`ScopeRenderer.DrawConflictRing` additionally strokes a geo-anchored 3 nm ring around the target (projected vertices, not a pixel-scaled circle) so the radius stays true at any zoom.

On the Scope, with `ShowConflictAlerts` on, a track in a conflict pair draws its block Full whatever the zoom band's others level (`ScopeFrame.IsForcedFullForConflict`: any STARS pair, or an ERAM-template block in a gate-shown ERAM pair that flashes it). A STARS pair's CA line is steady at half ALERTS brightness while `ConflictSuppressed` (`ScopeFieldStyle.Dimmed`), steady at full brightness once `ConflictAcknowledged`, and flashing otherwise. `ScopeRenderer.DrawConflictRing` strokes the 3 NM ring (`ScopeRingGeometry.StarsConflictRingNm`) at the ALERTS brightness, halved for a suppressed pair. A CA inhibit's answer is `ScopeViewModel.CaInhibitAnswer`, and `TrackPresenter.WithCaInhibitMark` adds the filled triangle after the callsign on an inhibited track's STARS full block.

The CA line and the STARS ring are STARS pairs only. An ERAM STCA pair (`ConflictAlertDto.Kind` `Eram`) never sets
`ConflictPeerCallsign`; `MainViewModel.EramConflictAlerts` hands it to the Scope (`ScopeCanvas.EramConflicts`), where a
track drawn with the ERAM template flashes its whole datablock on the blink phase, with no CA line, when
`ScopeEramConflictGate` passes the pair for the viewer's ERAM facility and sector (no facility passes every pair; a sector in the pair's `HiddenSectors` for that facility does not) and
`ShowConflictAlerts` is on. The Mode C intruder does not flash, and the Ground level never does. The Scope also rings each gate-shown member but the intruder (5 NM, 3 NM when both are at or below FL230) while the DB menu's CA RING is on; a STARS CA line on an ERAM-template block shows only for an unsuppressed STARS pair.

Two things about this field are unlike every other datablock field:

- **`ConflictPeerCallsign` does not come from `AircraftDto`.** Conflict alerts are room-level *pair* state delivered by
  the separate `ConflictAlertsChanged` broadcast and projected onto both members of each STARS pair by
  `MainViewModel.ApplyConflictAlerts`; an aircraft in several STARS pairs shows its most urgent one (`MainViewModel.StarsPairFor`: unsuppressed and unacknowledged first, then unsuppressed, then the first suppressed, in broadcast order). It must never be assigned in `AircraftModel.FromDto`/`UpdateFromDto`, or the next
  per-aircraft update would clobber it between conflict broadcasts. `MainViewModel.SeedConflictPeer` covers the reverse
  race (broadcast arrives before the aircraft's first update), picking the pair the same way.
- **Separation is computed per frame, not carried on the wire.** The broadcast is signature-guarded and only fires when
  the pair set changes, so DTO-carried values would freeze at the moment the conflict opened. `BuildConflictLine`
  derives them from the pair's live positions instead, which is why the layout needs the peer `AircraftModel` passed in
  — `ScopeRenderer` resolves it from a per-frame callsign index (`Peer`).

`BuildConflictLine` quantizes each altitude to hundreds **before** differencing rather than differencing and rounding —
otherwise the field can read `200` while the two truncated altitude readouts above it are `100` apart. The label follows
the P/CG split that 7110.65 §5-14-6 treats as distinct alert types: `MCI` when either member is untracked *and*
uncorrelated, `CA` otherwise. It classifies the **pair**, so both datablocks always agree.

The 3 nm radius is the detector's lateral trigger (`ConflictAlertDetector.HorizontalNm`), **not** a separation minimum —
those vary (3 / 5 / 2.5 nm under §5-5-4). Keep the two in step if the detector threshold ever changes. Two 3 nm rings
overlap from 6 nm apart, so the overlap is not the alert condition; the peer's *symbol* inside the ring is.

### Beacon-code mismatch (squawk mismatch)

`AircraftCommandApplicability.TryGetSquawkMismatch(ac, out reported, out assigned)` (`Yaat.Client.Core/ContextMenus`, over `IMenuAircraft`) is the **single shared gate** used by the Scope's STARS datablock and EuroScope tag (`TrackPresenter`), the ERAM status line (`EramStatusLine`), **and the ground view datablock** (`Ground/GroundRenderer.cs` `DataBlockLayout.SquawkLine`, drawn through the static `TargetColors.DrawSquawkMismatchLine` overload — see [ground-rendering.md](ground-rendering.md#datablock-composition)), so a change to the gate or the pulse treatment lands on every surface at once. The same gate decides the quick-command strip's Squawk assigned code (`ShowsSquawkAssigned`, see [client-context-menus.md](client-context-menus.md#when-a-quick-command-shows)). It emulates CRC STARS (`DisplayElementTracks.BuildFdb`): when an aircraft is squawking a code that differs from its ATC-assigned code, the block shows the **reported code solid** followed by the **assigned code**, and the renderer draws the assigned token **dim-pulsing** — dimmed to ~25% brightness on the 500 ms off-phase (`TargetColors.DimColor`, mirroring CRC's `ApplyColorBrightness(color, 25)`), *not* fully blanked like the handoff / `NoLndgClnc` flash. The reported code stays solid.

The gate returns true only when **all** hold: an assigned code exists (`AssignedBeaconCode > 0`); reported ≠ assigned;
the transponder is actively squawking (`TransponderMode` is not `Standby`/`Off`); and the reported code is not a
special-purpose/emergency code (`7400/7500/7600/7700/7777`). A VFR aircraft still squawking `1200` after being assigned a
discrete code **does** surface — that is the primary case. Because the mismatch *condition* never flashes (only the
assigned token's brightness pulses), the reserved line slot and width stay stable across the cycle, so the
rect never pulses. Both codes format with `.ToString("0000")` (the raw octal-as-decimal beacon convention).

The assigned code reaches the client via `AircraftDto.AssignedBeaconCode` (see
[training-hub-contract.md](training-hub-contract.md)). On the Scope two consumers read the gate: `TrackPresenter`'s `Squawk` slot (STARS and EuroScope; `SquawkText` builds `1200 0301`, and `AlertFields` dims the assigned tail on the off-phase only) and `EramStatusLine.Beacon` (ERAM line 3, which shows the reported code, for a correlated track only). A normal (matching) aircraft shows nothing.

**YAAT flashes at any datablock level; CRC only in an FDB.** The mismatch line is an RPO aid, so — unlike CRC, which builds it only inside a Full Data Block — YAAT surfaces it at FDB/PDB/LDB alike (an assigned-but-not-yet-squawked code is worth flagging to the RPO regardless of who tracks the aircraft). It is therefore **not** gated on track ownership. Instead a per-aircraft latch, `AircraftDto.CommandedSquawkVfr` (server `Transponder.CommandedSquawkVfr`), turns the flash off: it latches when the pilot is told to squawk VFR (`SQVFR`/`SQV`, or `SQ 1200`) — at which point the stale assigned discrete code is noise the
RPO should ignore — and releases when a new beacon code is assigned (Flight Plan Editor recycle, `RequestNewBeaconCode`, an FP amendment, or a CRC beacon assign) or the pilot is told `SQ` any other code or `SQ` alone (back to the assigned code). "Squawk VFR" is a pilot instruction only; it does not change `AssignedCode`. `TryGetSquawkMismatch` returns false while the latch is set, so the Scope's `Squawk` slot is empty (style `None` in both flash phases) and ERAM line 3's status is empty for a correlated Mode C aircraft latched by `SQVFR`/`SQV`/`SQ 1200`; releasing the latch brings `1200 0301` back. `TrackPresenterTests` pins this (`Squawk_Mismatch_IsHidden_WhileCommandedSquawkVfr`, `Squawk_Mismatch_Returns_WhenTheLatchIsReleased`) and `EramStatusLineTests` pins the ERAM side (`Mismatch_IsHidden_WhileCommandedSquawkVfr`).

## Student-scope datablock view

When the scenario has a student position, the server projects how that student's STARS scope shows each track —
computed by `StarsDatablockClassifier` (Yaat.Sim) and carried on `AircraftStateDto.StudentDatablockColor` /
`StudentDatablockLevel` / `StudentLeaderDirection`, surfaced on `AircraftModel`. `TrackPresenter` consumes these, gated
by `UserPreferences` toggles that `ScopeCanvas` passes into the frame's display options:

- **`SyncStudentDatablockColors`** (default on) — colors the datablock from `StudentDatablockColor`
  (Owned→white, Unowned→green, Pointout→yellow, Highlighted→cyan) as the base color, below an RPO assignment tint but above
  the ground/white defaults.
- **`MarkStudentLimitedDatablocks`** (default on) — appends `(LDB)`/`(PDB)` to the callsign line for the student's
  Limited/Partial levels (`DatablockText.StudentLevelMarker`).
- **`SyncStudentLeaderDirection`** (default off) — places the block in the student's per-track leader direction (only per-track assignments reach the server; CRC keeps its STARS default leader direction in its local pref set and never sends it) via
  `ResolveBlockOffset`/`LeaderDirectionOffset`; a manual drag offset always wins, and the data block's right-click
  **Display > Reset datablock position** clears the manual offset (`ScopeViewModel.ResetDataBlockPosition`).

The projection is null when there is no student position, so the renderer falls back to its prior behavior.

## Datablock deconfliction

`DatablockDeconfliction` (`Views/Map/DatablockDeconfliction.cs`) is a **pure, UI-agnostic** helper shared by the Scope and
ground views that repositions overlapping datablocks so labels stay readable. It is **opt-in** per view via a 3-way
`DatablockDeconflictMode` (`Off` / `CompassSnap` / `FreeForm`, persisted globally as `UserPreferences.RadarDeconflictMode`
/ `GroundDeconflictMode`, cycled by the DCNF button). `CompassSnap` greedily snaps each block to one of the eight STARS
leader directions with previous-frame hysteresis (no jitter), and — when the base ring can't separate a dense cluster —
onto the same directions at successively longer leader rings (`LeaderExtraRings` × `LeaderRingStep`); the leader line is
drawn to the block edge by the renderer, so it stretches to follow. `FreeForm` runs damped rect repulsion seeded from the
prior frame. Its separation step does **not** blindly use the minimum-translation axis: for every colliding pair (and for a
movable block against a pinned one) it compares the minimum translation with a *hop* along the other axis that also
returns the block to its preferred placement, and takes whichever leaves the block(s) closer to preferred
(`PairSeparation` / `Separation` / `MoveCost`). Pure minimum translation always separates same-row blocks along X, so a
block whose anchor was travelling along that row — a departure rolling past a holding aircraft — was shoved back exactly as
fast as its anchor advanced and dragged hundreds of pixels from its aircraft, taking the other block with it (#402). A
hard `ClampLeader` cap at the outermost compass ring (`LeaderGap + LeaderExtraRings × LeaderRingStep`) is the safety net
behind that choice, and `SymbolPush` expels anchors using the padded rect so a block parks beside its symbol rather than
hugging it. Both bias the layout toward the aircraft's lateral order — a soft order-inversion penalty in `CompassSnap`'s
cost and a gentle restoring force in `FreeForm` keep repositioned blocks reading in the same left-to-right / top-to-bottom
order as their anchors — and both are deterministic given the same inputs + previous result.

**Where it runs (and why):** the pass runs on the **UI thread** while the canvas builds the frame (`ScopeCanvas.BuildFrame`; the ground equivalent likewise), not on the render thread. The hit-test path reads the same frame, so it sees the **same** resolved offsets the draw used, or clicking/dragging a deconflicted block would break. The
result persists across frames as the stability seed for the next pass. When the mode is `Off` the pass is skipped entirely and the map is empty — existing
placement is untouched.

**Offset precedence** (extended in `DatablockText.ResolveBlockOffset`): **manual drag > deconfliction > leader
direction > default**. Manually-dragged blocks are *pinned* (immovable obstacles others avoid). A non-overlapping block resolves to its preferred
offset, so deconfliction only moves labels that actually collide. `ScopeDeconfliction` assembles the input list (anchor,
rect-at-origin, preferred offset, pinned/priority flags) from the same layout the hit-test reads.

`ScopeDeconfliction` (`Views/Scope/ScopeDeconfliction.cs`) runs the engine for the Scope: `ScopeCanvas` builds each frame through it, so the rings, the CRR readout and the hit-test follow the moved block, a manually dragged block is pinned and a hidden block is left out. Free-form advances one damped step per drawn frame (a hit-test's build reuses the last frame's offsets, so a click lands where the block is drawn); Snap runs on every build. The Scope's mode (`ScopeViewModel.DeconflictMode`) is its own: a new Scope takes `UserPreferences.RadarDeconflictMode` and never writes it back, and a pref set keeps it.

**Free-form limit (shared engine):** a same-row pair whose anchors are closer than about the block width less twice its height settles crossed, with a sliver of overlap, on the Ground view and the Scope alike; `CompassSnap` separates them.

**Readout nudges** sit on top of that precedence on the Ground view: after the deconfliction pass, `GroundCanvas` places the range/bearing readouts (`RblReadoutPlacement.PlaceAll`, see step 9 of the [render order](radar-rendering.md#render-order-one-frame)) and keeps the nudges they gave auto-placed blocks in a separate map (callsign → `RblNudge`: the delta and the readout slot that made it, so each readout's hysteresis keeps only its own nudges), never in the deconfliction offsets, so a nudge does not seed the next deconfliction pass.

The ground hit-test reads the same layer (`ResolvedDataBlockOffset` with the nudge included), so a nudged block is clicked and dragged where it is drawn. A manually dragged block is never nudged. The Scope places readouts with `PlaceAll` but moves no block.
