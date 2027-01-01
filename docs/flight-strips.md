# YAAT Flight Strips

Reference for how flight strips (full and half) work end-to-end in YAAT.

Read this before changing anything under `src/Yaat.Sim/Simulation/Strips/` (`FlightStripState`, `StripMutations`, `StripRackSort`, `StripCommandHandler`, `StripRequests`, `StripChangeTracker`, `StripItemType`), `src/Yaat.Sim/Simulation/SimulationEngine.Strips.cs` (the auto-print steps, the deferred dispatch, the spawn hook, the amendment reprint), `src/Yaat.Sim/Data/Vnas/ArtccConfigResolver.cs` (bay lookup), the strip-related entries in `src/Yaat.Sim/Commands/`, or the strip editor's model under `src/Yaat.Sim/Authoring/Strips/` (`StripStep`, `StripPresets`, `StripSpawnPlacement`, `StripSpawnDefault`, `StripPrintSource`, `StripPreconditions`, `StripChecks`).

The same goes for these files in the sibling yaat-server repo: `src/Yaat.Server/Dtos/CrcDtos.Strips.cs`, `src/Yaat.Server/Simulation/StripBroadcaster.cs`, `src/Yaat.Server/Hubs/CrcClientState.Strips.cs`.

For the user-facing command surface, see [`COMMANDS.md`](../COMMANDS.md)
(quick-reference + detailed Half-Strips subsection). For CRC's own
vStrips manual — the authoritative reference for strip semantics,
UI behavior, and terminology — see [`docs/crc/vstrips.md`](crc/vstrips.md).

## Overview

CRC's vStrips is a web app that simulates paper flight progress strips;
YAAT reimplements it. The simulation engine (`Yaat.Sim`) owns the strip
state and every mutation of it on every run kind; the **yaat-server**
broadcasts what changed over the training hub
(`StripItemsChanged` for item deltas, `FlightStripsStateChanged` for the
full-state rebroadcast deletions need). Two YAAT-side displays
render it, both built on `Yaat.Client.Strips` and both talking to the
server over `/hubs/training`:

- the **Strips tab** in the Yaat.Client desktop app (instructor / RPO), and
- the browser **`/vstrips/`** app (`tools/Yaat.VStrips.Web`, hosted by
  yaat-server) that trainees open without installing anything.

Every UI action in either display funnels through `VStripsCanonicalBuilder`
into the same canonical strip commands a terminal user could type, so the
command pipeline is the only mutation path.

The server also speaks the CRC `FlightStrips` topic
(`CrcClientState.Strips.cs`, `StripCommandTranslator`) so a CRC-protocol
client could subscribe and mutate strips too; CRC's own vStrips does not
work against yaat-server, so treat that path as latent parity coverage
rather than the display users see. Two consequences:

- **Triage order for a strips bug:** trace the YAAT-side emit path first
  (`VStripsCanonicalBuilder` → `VStripsViewModel` → `_sendCommand` →
  `ServerConnection.SendCommandAsync`); check `StripCommandTranslator`
  second and treat it as parity, not the repro. A report that says "CRC
  vStrips" almost always means the `/vstrips/` web app.
- **User-facing wording** (CHANGELOG, USER_GUIDE): say "the Strips tab or
  the vStrips web app", never "CRC vStrips".

```
Strips tab / vstrips (instructor)     yaat-server                          Strips tab / vstrips (trainee)
─────────────────────────             ──────────────────                   ───────────────────────
user types "HSC Ground Hello\World"
   │
   │  SignalR: SendCommand(callsign, canonical, initials)
   ▼
CommandParser.Parse                   TrainingHub.SendCommand
   │                                   │
   │                                   ▼
   │                                  RoomEngine.SendCommandAsync
   │                                   │
   │                                   ▼
   │                                  ActionRouter → the Strip arm (Yaat.Sim)
   │                                   │
   │                                   ▼
   │                                  StripCommandHandler.HandleHalfStripCreate (Yaat.Sim)
   │                                   ├── ArtccConfig.GetAccessibleStripBay (ArtccConfigResolver)
   │                                   ├── StripItemRecord(HSTRIP_{hex}, HalfStripLeft, …)
   │                                   ├── engine.Strips.Items[id] = record
   │                                   ├── AppendStripToBay(state, bayId, rack, id)
   │                                   └── Strips.Changes marks the item (+ full state)
   │                                        │  drained by ActionRouter.Finish →
   │                                        │  RoomHost.OnStripsChanged → StripBroadcaster
   │                                        │  SignalR: StripItemsChanged [StripItemDto]
   │                                        │  (+ CRC WebSocket ReceiveStripItems for CRC-protocol subscribers)
   │                                        ▼
   │                                                                       every strips view renders the half-strip
   ▼
(command result returned over SignalR; YAAT client shows success/error in StatusText)
```

## Strip types

The supported types are defined in `src/Yaat.Server/Dtos/CrcDtos.Strips.cs`
as the `StripItemType` enum, and match CRC vStrips one-for-one:

| Value | Name | What it is |
|-------|------|------------|
| 0 | `DepartureStrip` | Full strip printed from a filed IFR departure flight plan. 18 annotation-aware field slots. |
| 1 | `ArrivalStrip` | Full strip auto-printed when an airborne aircraft is within 20 minutes of destination. Similar field layout. |
| 2 | `HandwrittenSeparator` | Rack separator with freeform label. |
| 3 | `WhiteSeparator` | Colored rack separators. |
| 4 | `RedSeparator` | — |
| 5 | `GreenSeparator` | — |
| 6 | `HalfStripLeft` | Freeform half-height strip, occupying the left side of a rack slot. |
| 7 | `HalfStripRight` | Same, slid to the right side. |
| 8 | `BlankStrip` | Blank full-size strip printed on demand. |

YAAT produces types `0` (via `STRIP`), `1` (auto), `2`–`8` (via `SEP`,
`HSC`, `HSS`, `BLANK`, etc.). Arrival strip auto-printing is triggered
by `SimulationEngine.TickAutoArrivalStrips` (a post-physics Sim step) when the arrival is within
`StripMutations.ArrivalAutoPrintMinutes` (default 20.0) of destination —
gated on the owning facility's vNAS `flightStripsConfiguration.enableArrivalStrips`
(e.g. ZOA's OAK ATCT has it off, so real vStrips never auto-prints arrivals
there). The manual "Request Strip" path (`RoomEngine.RequestFlightStripForAircraft`)
ignores the gate: an arrival candidate (airborne, destination = the scenario's
primary airport) prints an `ARRIVAL_{callsign}` arrival-format strip — re-enqueued
on repeat requests — while everything else stacks departure copies as before.

Both config flags travel to the client on `FlightStripsConfigDto`
(`EnableArrivalStrips`, `EnableSeparateArrDepPrinters`) and drive the printer
modal's carousel split in `StripPrinterViewModel.SeparateArrivalCarousel`:

| enableArrivalStrips | enableSeparateArrDepPrinters | Printer modal |
|---------------------|------------------------------|---------------|
| false | — | No arrival section; manual arrival requests land in the single carousel |
| true | false | Single unified carousel; arrivals print into it |
| true | true | Separate departure + arrival carousels (e.g. ZOA's NCT) |

### Departure strip auto-routing by student position

Where an auto-printed departure lands depends on the student's position
type (resolved from the callsign suffix in `DeterminePositionType`):

| Student type | Suffixes | Auto-print destination |
|--------------|----------|------------------------|
| Tower | `_TWR`, `_LOC` | First own bay whose name starts with "Ground" (case- and whitespace-insensitive). Falls back to printer queue if no Ground bay exists. |
| Ground | `_GND`, `_DEL` | Departure printer queue (student plays Clearance Delivery and physically picks the strip up). |
| Approach | `_APP`, `_DEP` | No spawn auto-print. `SimulationEngine.TickAutoApproachDepartureStrips` creates the strip on takeoff roll (`TakeoffPhase` / `HelicopterTakeoffPhase`) and places it directly in the bay whose name matches the student's position display name (e.g. "Friant" bay for FAT_F_APP). Mimics the tower's "rolling call" handoff. |
| Center / unknown | `_CTR`, other | Departure printer queue (current default). |

Tower routing uses `ArtccConfigResolver.FindFirstOwnBayWithNamePrefix` over
`SimScenarioState.ArtccConfig`; approach routing uses `FindPositionByCallsign` +
`FindFirstOwnBayWithNamePrefix` together. Both filter to **own** (non-external) bays so auto-routed
strips always land in the student's own facility, never in a linked
external bay.

#### Scenario-configured pre-placement (`flightStripConfigurations`)

A scenario's top-level `flightStripConfigurations` array pre-assigns specific
aircraft's departure strips to a bay/rack — e.g. a Ground scenario that drops its
departures straight into the Ground bay rather than making the student pull each one
off the printer. Each entry is `{ facilityId, bayId, rack, aircraftIds }`, where
`aircraftIds` are **scenario aircraft ULIDs** (`ScenarioAircraft.Id`) and `rack` is
0-based.

The runtime `AircraftState` only carries the **callsign** back to a config entry
(`AircraftState.ScenarioId` is the scenario/room id, not the per-aircraft ULID), so
`ScenarioLoader.Load` resolves the array into a callsign-keyed
`Dictionary<string, ScenarioStripBayAssignment>` (`ScenarioLoadResult.InitialStripBayByCallsign`),
carried onto `SimScenarioState.InitialStripBayByCallsign`.
`SimulationEngine.AfterAircraftSpawned` consults it (via `TryPlaceConfiguredStrip`) **before**
the position-type routing above: if the callsign is configured and the bay resolves as
accessible to the student position (`GetAccessibleStripBayById`), the strip is placed into
that bay via `RequestDepartureStripForAircraftIntoBay` and the default routing is skipped.
A rack beyond the bay's rack count clamps to the last rack, mirroring vStrips "Move to Bay".
If the bay isn't accessible/resolvable, it falls through to the position-type default.

### Manual strip requests & amendment reprints

Two flows print strips **on demand**, distinct from the idempotent auto-print
above:

- **Manual "Request Strip"** — the RPO/instructor Strips-tab button
  (`VStripsViewModel.RequestStripAsync` → `RoomEngine.RequestFlightStripForAircraft`)
  and the CRC vStrips *Request Strip* action (`CrcClientState.HandleRequestFlightStrip`)
  both **always print a fresh departure strip**, stacking a distinct copy when one
  already exists. This matches real vStrips ([`vstrips.md`](crc/vstrips.md)):
  repeated requests stack in the printer so a lost or late strip can be reprinted.
  The copy reuses the canonical `STRIP_{callsign}` id when free, otherwise mints
  `STRIP_{callsign}_{shortGuid}` (the same coexisting-copy id scheme as `SCAN`),
  so multiple strips for one aircraft render independently and stay individually
  addressable via the id-forms of `STRIPD` / `STRIPO` / `AN`.

  Both entry points mint the id first (`StripMutations.MintStripId`) and record a
  `RecordedStripRequest` carrying it through `RoomEngine.ApplyAndRecord`; the print itself is
  `StripRequests.PrintRequestedStrip` (Yaat.Sim), which the router applies on every run kind.
  Because the id is baked, a rewind that restored a snapshot already holding the strip finds the
  id present and prints nothing, while a from-scratch reconstruction (a live-room rewind, a bundle
  export) prints the strip under the same id; an arrival keeps its one fixed
  `ARRIVAL_{callsign}` strip and moves it to the printer-queue tail on every request. The print
  marks the change tracker; the room broadcasts it unless it is suppressed, so a rewind never
  re-pushes what clients already hold and tape playback pushes each print as it lands.

- **Flight-plan amendment** — `SimulationEngine.ReprintDepartureStripAfterAmendment`
  (run by the `FP` arm and by a `RecordedAmendFlightPlan`, live or replayed) prints a **new**
  departure strip carrying the bumped revision number rather than editing existing
  strips in place. The id it prints under is baked onto the record (`RecordedCommand.StripId`
  for the typed verb, `RecordedAmendFlightPlan.StripId` for a CRC or hub amendment), so a
  rewind across the amendment reprints the same copy and a record re-applied over a snapshot
  that already holds it prints nothing. Outdated departure copies still sitting in the **printer** are
  removed first; copies already moved into a bay rack are left untouched (the
  controller removes them by hand). This mirrors vStrips ([`vstrips.md`](crc/vstrips.md):
  "a revised flight strip … removes outdated flight strips … from the printer …
  bay strips are not automatically edited or deleted"). Because each amendment
  clears the prior printer copy before printing, the printer holds at most one
  departure strip per aircraft. The printer's facility and its destination-in-field-8 flag come from
  `StripSpawnDefault.DeparturePrintOwner`, the rule the spawn print uses too (a tower student's `Ground` bay owner, else the
  student's first own bay's owner), so a reprint and the spawn print agree; only the placement differs.

Both flows funnel through the non-idempotent
`StripMutations.PrintDepartureStripForAircraft`; the automatic triggers keep using
the idempotent `StripMutations.RequestDepartureStripForAircraft` / `…IntoBay` so
per-tick re-firing never duplicates a strip.

The printed field text is derived once, at print time, from the **session clock**:
the departure strip's proposed-departure time (`FieldValues[5]`, `StripMutations.FormatProposedDepartureTime`)
is `SimScenarioState.SimTimeUtc` as `HHmm`, and the arrival strip's ETA
(`FieldValues[7]`, `FormatEta`) is the session clock plus the minutes-to-arrival the
request computed. Neither reads `DateTime.UtcNow`, so a rewind or a bundle
reconstruction re-prints the text the live session showed; the client prefixes `P`
and never parses it.

`StripMutations.BuildDepartureStripFields` and `BuildArrivalStripFields` also take the clock as a `DateTime?`, so the strip editor can build a scenario aircraft's printed fields before any session exists: with no clock the proposed departure time and the ETA come back empty and every other field prints as the engine prints it.

## State model

Strip state is the engine's: `SimulationEngine.Strips`, typed as `FlightStripState`
(`src/Yaat.Sim/Simulation/Strips/FlightStripState.cs`). A fresh engine starts with empty bays (a
restart therefore starts from the scenario's own strips — `RecordingManager.RestartScenarioAsync`
re-issues only the user's separators, as fresh `SEP` commands recorded at t=0 of the new tape under the
restarting controller's connection, so they get new ids and every later rewind or export reproduces them, then the racks that were auto-sorted as fresh `RACKSORT … ON` commands, after the separators so a re-created separator is not snapped into a sorted rack; a rack in a bay the student position can no longer address is dropped with a warning, like a separator), the snapshot's server section carries it
(`ServerSnapshotDto.Strips`, `FlightStripSnapshotMapper`, which captures the items and the bays in ordinal id order so a capture of a restored state equals the first), and a rewind or bundle reconstruction
rebuilds it from the recorded strip requests plus the engine's auto-print bodies, after which the room
re-pushes the result to its clients (`RecordingManager.ResyncEngineStateAsync`). The mutation bodies are
the engine's too: `StripMutations`, `StripCommandHandler` (static, over the engine) and
`StripRequests` in `src/Yaat.Sim/Simulation/Strips/`, the auto-print steps as
`SimulationEngine.TickAutoArrivalStrips` / `TickAutoApproachDepartureStrips`, the deferred dispatch as
`TickStripDispatches`, the spawn hook as `AfterAircraftSpawned` and the amendment reprint as
`ReprintDepartureStripAfterAmendment` (`SimulationEngine.Strips.cs`). The router's `Strip` arm is a Sim
arm and `RecordedStripRequest` applies in the engine, so a bare engine, a client-side replay, a server
reconstruction and the live room run one body; the bays are pre-created by
`SimulationEngine.InitializeFromArtcc`, which the server's load and the Sim replay driver
both call. A room with no scenario has no strips, and the broadcasters send an empty full state for it.

**The broadcast seam.** The mutations do not broadcast. Each marks `FlightStripState.Changes`
(`StripChangeTracker`: changed item ids and a full-state flag — a print or edit marks the item, a move,
delete or printer-queue change marks the full state, a create marks both in that order). Two drains hand a
`StripChangeSet` to the host's `OnStripsChanged` (on `IStateChangeConsumer`, which both `IActionHost` and
`IHostConsumers` extend, beside `OnTdlsChanged`): `ActionRouter.Finish` after every routed action and
state record, and the `StateChanges` spine step after the post-physics steps. `RoomHost.OnStripsChanged`
→ `StripBroadcaster.BroadcastChanges`: the items first (so a client seeds the payload), then the full state
when flagged, and nothing while `TrainingRoom.IsBroadcastSuppressed` (a reconstruction; the room re-syncs
when it lands). The scenario load drains once at the end of `PopulateRoom`. `BareHost` discards the set.

The verbs that mint a Guid id at dispatch — `SEP`, `HSC`, `SCAN` — bake it onto their `RecordedCommand`
(`RecordedCommand.StripId`, through `BakedDraws.StripId` and the strip arm's `StripApplyResult`), so a
rewind or bundle reconstruction re-creates the strip under the live id and a later `SEPD` / `HSA` / `HSD`
that addresses it resolves; a host that already holds the baked id (a snapshot restore) creates nothing.
A typed live `BLANK` draws `BLANK_<n>` from the `NextBlankId` counter (deterministic) but bakes its id too, so a re-applied
record over a snapshot that already holds the blank creates no second one. The amendment reprint bakes the
id it printed under the same way (`RecordedCommand.StripId` for `FP`, `RecordedAmendFlightPlan.StripId`
for a derived amendment). A deferred, preset or triggered `SCAN` / `HSC` / `SEP` / `BLANK` fires from
`AircraftState.PendingStripDispatches`, which carries no record to bake onto, so `SimulationEngine.TickStripDispatches`
derives the id from state every run kind shares instead of drawing a Guid: `{prefix}{callsign}_{second}_{seq}`
(`STRIP_SWA1234_12_0`, `HSTRIP_…`, `SEP_…`, `BLANK_…`; `StripMutations.DeferredStripId`) — the elapsed second the dispatch fires in and a
0-based count of the id-minting dispatches for that callsign in that drain. A typed id has no underscore after its prefix (a hex run, or the decimal counter of a typed blank), so the
two forms never collide; a deferred blank does not advance `NextBlankId`. The id is passed as the baked id, so a dispatch that fires again over strips already holding it (a
same-room rewind) prints nothing (a deferred blank creates nothing and warns nothing). Pin: `DeferredStripIdDeterminismTests`. A preset's or `WAIT` payload's `DA` / `FP` / `VP` reprints the same way: the scripted flight-plan arm sets `AircraftState.PendingDepartureStripReprint` (`QueueDepartureStripReprint`) and `TickStripDispatches` prints it first, under a derived departure id, so it lands after a replay's load-time clear and bakes no id. The oracle cannot script the Guid verbs:
its live leg is a second run compared against the first run's log, and two runs never draw the same
Guid — `StripIdBakingTests` is their pin.

```csharp
public sealed class FlightStripState
{
    public object Gate { get; } = new();   // every multi-slice mutation runs under it

    // Every strip in the run, keyed by strip id.
    public ConcurrentDictionary<string, StripItemRecord> Items { get; } = new();

    // Bay -> rack -> row lists of strip ids. Row 0 is the rack's single row today.
    public ConcurrentDictionary<string, Dictionary<string, List<string>[]>> Bays { get; } = new();

    // Racks kept auto-sorted (RACKSORT), by bay id and 0-based rack. Bay layout: ClearSession keeps it, Reset clears it.
    public HashSet<(string BayId, int Rack)> AutoSortedRacks { get; } = [];

    public List<string> DeparturePrinterQueue { get; } = new();
    public List<string> ArrivalPrinterQueue { get; } = new();
    public int NextBlankId { get; set; } = 1;
}

public record StripItemRecord(
    string Id,                 // "STRIP_{callsign}" or "HSTRIP_{guid}"
    string? AircraftId,        // null for half-strips without an owning aircraft
    int Type,                  // StripItemType value
    bool IsOffset,
    string[] FieldValues,      // free-text lines (half-strip) or annotation fields (full strip)
    string FacilityId,         // bay's owning facility (ATCT for tower, not parent TRACON)
    string BayId,              // vNAS bay ULID
    int Rack,
    int Index,
    StripInk? Ink = null       // pen ink: the decoded strokes, null when the strip has none (see Strip ink)
);
```

`Items` is the flat lookup (`id → record`). `Bays` stores the rack layout: `Bays[bayId][rackKey]` is an array of row lists, where each row is a `List<string>` of strip ids. Today we only ever populate `Bays[bayId][rackKey] = [new List<string>()]` — one row per rack — and append new strips to row 0, so index 0 is the visual bottom and the newest strip stacks on top. If/when multi-row racks are supported by CRC, this layout already permits it.

A record's `Rack` / `Index` always match where its id sits in that row: every row mutation — a move (`MoveStripToBayRack`), an append (`AppendStripToBay`) and a delete (`DeleteStrip`) — rewrites the records of the rows it touches. `BLANKD`'s no-rack pick and `SEPD`'s numeric position read them, so a stale index would pick the wrong strip.

### Auto-sorted racks (`RACKSORT`)

`RACKSORT {facility}/{bay}/{rack} ON|OFF` (rack 1-based) flips a rack's membership in `FlightStripState.AutoSortedRacks` (`StripMutations.SetRackAutoSort`; a rack the bay does not hold yet is created, and the full state is marked). ON sorts the rack at once; OFF leaves every strip where it is. The result line reads `Rack {fac}/{bay name}/{rack} auto-sort on|off`. The command mints no id, so it bakes nothing.

The order is the pure `StripRackSort` (Yaat.Sim, shared with the client's optimistic drop). Read top to bottom, a full strip sorts by its callsign (`FieldValues[0]`) and a half strip by its box 1 text: tails first (anything that is not airline-shaped, which is exactly three letters then a digit), then airline callsigns, each A to Z, ordinal and case-insensitive, ties broken on the strip id.

Blank strips and strips whose key is empty sit at the bottom of their run in the order they already had. Separators are fixed: they split the rack into runs that sort independently, and a separator keeps the slot it was dropped at.

`StripMutations.ResortRackIfAuto` is the one re-sort, called from every site that can put a rack out of order: the end of `AppendStripToBay` and `MoveStripToBayRack` (destination rack only), the raw row add in `RequestDepartureStripForAircraftIntoBay` (a spawn lands sorted), `UpdateStripFields` (an `HSA` that changes box 1 re-keys the strip) and `SyncVacatedRows` (a separator that leaves merges the runs on either side of it).

A rack that is not flagged, or already in order, is left alone. A new code path that writes a rack row directly must end in `ResortRackIfAuto`.

`MoveStripToBayRack` returns the slot it inserted at (the requested index clamped to the row). When the destination is auto-sorted and the sort put the strip elsewhere, the move's result line (`STRIP`, `SCAN`, `HSM`, `SEP`, `SEPM`, blank create, `BLANKM`) names the slot it landed in and appends ` (auto-sorted)` in place of the requested slot.

`ClearSession` keeps the flag with `Bays`; `Reset` clears it. The snapshot carries it as `StripBayRackSnapshotDto.AutoSort` (additive, default false, no schema bump).

Why the sort is shaped this way: ties break on the strip id and comparison is ordinal, so the order is a pure function of the rack and a replay lands byte-for-byte. Separators split the rack because the controller placed them as fixed dividers (a run per shift, say), so the sort never moves a strip across one. A manual move into a sorted rack is accepted and snaps to the sorted slot, rather than refused, so a drag, push, `STRIP` or a CRC move never needs an error path and the client's optimistic drop agrees with the server. The flag is shared bay state like every strip edit: every Strips tab and `/vstrips/` viewer in the room sees the same sorted rack and banner. CRC has no auto-sort and the flag never reaches its wire; a CRC move into a sorted rack runs the same `STRIP` primitives and snaps.

### `StripBayConfig`

Defined in the vNAS ARTCC config (`src/Yaat.Sim/Data/Vnas/ArtccConfig.cs`).
A facility's `flightStripsConfiguration` has:

- `stripBays: List<StripBayConfig>` — the bays this facility owns.
  Each has `id` (ULID), `name` (display, may contain spaces), and
  `numberOfRacks` (default 3).
- `externalBays: List<ExternalStripBayConfig>` — `(facilityId, bayId)`
  pairs linking bays from other facilities so they appear in this
  facility's strip bay menu. Typically used to bridge an ATCT with its
  parent TRACON.

## Strip ink

Every strip kind (full, half, blank, every separator style) takes freeform pen ink: strokes drawn anywhere over the strip, the annotation boxes included, never transcribed to text. The ink is independent of the typed annotation boxes (`FieldValues`).

**One home: the decoded stroke list.** `StripItemRecord.Ink` is a `StripInk` (`Simulation/Strips/StripInk.cs`): an immutable list of `StripInkStroke` (palette colour 0-3 — black, red, green, blue — base width in tenths, a varying-width flag, points in 1/8 strip-pixel units on the 540x66 strip, one width delta per point when the width varies). Equality compares the strokes element by element. A null `Ink` means no ink.

**Bytes only at the edges.** The vNAS `Annotations` format (raw DEFLATE over version 1, a stroke count and the strokes; see [vnas-annotations-format.md](vnas-annotations-format.md)) is written and read by `StripInkCodec` alone, and appears only where the ink crosses a boundary: the `SendStripInk` hub argument, the recorded action, the snapshot, the YAAT hub's `StripItemDto.Annotations` and the CRC `StripItemDto` key 6.

**Strip space.** The format's strip is 540x66 (270x66 for a half strip) but the strip control lays out 535x74, so `StripInkStrokeBuilder` maps control pixels onto the format's space by ratio: the stored bytes then read the same in any vNAS-format reader, and `StripInkLayer` maps decoded points back by the inverse ratio. A half strip stores into its own 270x66 space, and a right half (whose cream side is the control's right column) has the control half width taken off every x first. Pressure maps linearly to a 1 to 3 px width and the stroke is simplified (Ramer-Douglas-Peucker, tolerance doubled until the point cap holds) before encoding.

The record keeps the decoded strokes rather than the bytes because re-DEFLATEing merged ink is not guaranteed byte-identical across zlib builds, and replay must reproduce state exactly. The snapshot oracle follows the same rule: `SnapshotTreeDiff.ToComparableNode` decodes each strip's snapshot `Annotations` back to strokes, so `SnapshotStateHash`, the tree diff and the soak's `FinalSnapshotSha256` never see codec bytes.

`StripInkCodec.Decode` never throws: it caps the inflated size at 1 MiB, reads varints of at most five bytes, and refuses a version other than 1, truncated data, more than 64 strokes, a point count the data cannot hold and trailing bytes. A client payload's refusal logs at Debug; a snapshot whose bytes fail to decode restores the strip without ink and logs a warning (`FlightStripSnapshotMapper`).

**Drawing a stroke.** A strips client calls the training hub's `SendStripInk(stripId, stroke)` with a payload holding exactly one stroke. `RoomEngine.AddStripInk` records a `RecordedStripInk(ElapsedSeconds, StripId, Stroke)` through `ApplyAndRecord`, so a stroke during tape playback is refused `ROOM REPLAYING` and leaves the tape alone, as every vStrips and CRC write is.

The router's apply case calls `StripMutations.AppendInk`, the one body live, replay and reconstruction share; the tape holds each stroke as sent, and a replay re-derives the merged ink stroke by stroke. A refused stroke is neither recorded nor broadcast. Any strip the client can see may take ink, printer-queue strips included.

Caps and refusals, in the order they are checked:

| Refusal | When |
|---|---|
| `Unreadable ink stroke` | the payload does not decode |
| `No such strip` | the strip id is not in the room (deleted, or never existed) |
| `Unreadable ink stroke` | the payload holds no stroke or more than one, a stroke with no points, a negative first point, or width deltas that do not match its varying flag |
| `Ink stroke too long (512 points max)` | the stroke has more than 512 points |
| `Strip ink is full (64 strokes)` | the strip already holds 64 strokes |

A stroke that lands answers `Ink stroke N added to {stripId}` and marks the strip changed, so it goes out on `StripItemsChanged` with the whole merged ink. No way to remove ink ships: no undo, clear or eraser.

**What keeps and drops ink.** Every `with` on the record keeps it: a move or push (`STRIP`), an offset (`STRIPO` / `HSO`), a slide (`HSS`), `AN`, `HSA`, `SEPE`, an auto-sort re-sort, the slot rewrite after a neighbour's delete. A `SCAN` copy carries the original's ink.

Every create starts clean: prints, the amendment reprint (a new strip; an inked strip already in a bay keeps its ink), `HSC`, `SEP`, `BLANK` and a CRC create. A delete, `ClearSession` and a snapshot restore's clear drop it. A CRC client's inbound `Annotations` on a create or update is ignored.

**Writing and drawing it in vStrips.** `VStripsView.Ink.cs` takes a pen press on a strip in the bays (full, half, blank, separators) before the drag gesture sees it, so a pen never drags a strip there (a finger or the mouse does); the printer queue and the Flight Strip Editor take no ink and a mouse and a pen's eraser end draw nothing. Shift+pen (offset) and Alt+pen (delete) draw nothing. On a half strip only the cream half takes ink. The pen's raw samples go through `StripInkStrokeBuilder` (`StripInkSpace` picks the strip's coordinate space, `StripInkPalette` the four colours) into one vNAS stroke (quadratic curves, round caps, 1-3 px pressure width), sent on pen lift through `VStripsViewModel.SendStripInkAsync` and the transport's `SendStripInkAsync`. `StripItemViewModel.Ink` decodes `Annotations` once per byte array and `StripInkLayer`, inside `FlightStripControl`, draws it for every client.

The colour is `VStripsViewModel.InkColourIndex`, picked on the strip menu's "PEN INK" row: per view, in memory, black at start. A pen tap draws a dot. A stroke whose moves never report the held tip (the left-button flag) keeps writing until the pen lifts; one whose moves reported it and then stop is dropped, the same held-flag latch as the strip drag (`_inkHeldFlagSeen`, `InkLiftedElsewhere`).

A pen held still for 500 ms opens the strip menu through `StripPressGesture` (inside an annotation box too, where a pen arms the long press a finger does not, but only on a bay strip: `CanArm` and `Press` take `penInks`, false for a printer-queue strip) and drops the stroke; a pen stroke over an annotation box does not focus it.

A finger that lands while a pen stroke or mouse press owns the press is a held contact (`TwoFingerGesture.Hold`): it never pans, pinches or presses, and every finger landing while one is down is held too, until all of them lift. A lone finger already resting when a stroke starts becomes a held contact as well (`TwoFingerGesture.HoldSolo`).

The PEN INK row is not a menu item to pick: hover, a click on its label or between the swatches, and Enter neither highlight it nor close the menu, and only a swatch picks a colour.

A sent stroke stays drawn by `StripInkLayer` (`AddSentStroke`, `SentStrokes`) until its own echo reaches the strip's `Ink`, so fast writing does not flicker; the stroke being written is its `LiveStroke`. A stroke awaiting its echo is dropped when the strip's ink is wiped or the view closes, and a refused stroke drops only itself.

At 64 strokes the view refuses before sending and shows a callout above the strip, its tail on the pen spot, for about 3 s ("Strip full: 64 pen strokes is the limit"); a server refusal shows its text and a failed send "Ink not sent: the server did not answer". Tests: `StripInkStrokeBuilderTests`, `StripItemInkTests`, `StripInkLayerRenderTests`, `VStripsPenInkTests`, `VStripsInkNoticeTests`.

## Bay resolution

### Gotcha: tower positions' `TrackOwner.FacilityId` is the parent TRACON

`ArtccConfigService.ResolvePosition` returns a `TrackOwner` whose
`FacilityId` is the **STARS facility** that owns the position's TCP.
For tower positions (OAK_TWR, SFO_TWR, etc.) STARS TCPs live on the
parent TRACON's `StarsConfiguration`, so the resolved `FacilityId` is
the TRACON — not the tower's own ATCT facility. That's correct for
handoff routing (which is how the field is mostly used elsewhere) but
**wrong for strip bay lookups**: controllers at a tower position see
their tower's flight strip bays, not the TRACON's.

The fix lives on the bay-resolver side, not the track-owner side.
Use:

```csharp
ArtccConfigRoot.GetAccessibleStripBay(string positionCallsign, string facilityId, string bayName)   // ArtccConfigResolver (Yaat.Sim)
```

(The server's `ArtccConfigService` forwards its per-ARTCC-id overloads onto the same extension methods over the
cached `ArtccConfigRoot`; the strip bodies read `SimScenarioState.ArtccConfig` directly.) This walks the facility tree looking for a facility that contains a
position whose callsign matches (e.g. "OAK_TWR" lives inside the OAK
ATCT facility), then resolves `facilityId`/`bayName` against the
**command-targetable** bay set. Matching is case- and
whitespace-insensitive so commands can refer to `Ground 1` as `Ground1`,
but the facility segment is a **hard filter**: `NCT/Ground 1` does not
fall back to OAK's "Ground 1".

### Three bay sets, deliberately different

| Resolver | Contents | Used for |
|---|---|---|
| `GetAllAccessibleStripBays(position)` | Own facility's bays + bays linked via `externalBays` | The **display** set for the position's own strips window (`BuildFlightStripsConfigDto`) |
| `GetAllCommandTargetableStripBays(position)` | Every bay of every facility in `GetAccessibleStripFacilities` | The **authorization** set for strip commands |
| `GetAccessibleStripFacilities(position)` | Own facility + descendants + facilities linked via `externalBays` | Which facilities open as strips tabs |

The command set is the broader one because a strips tab opened for
another accessible facility must be able to act on **all** of that
facility's bays, not just the ones the own facility happens to link.
Without that, an NCT student opening the SFO tab could not move a single
strip (SFO's "Ground" isn't in NCT's own+linked set), and an OAK student
opening the NCT tab could act on `NCT` and `NC4` but not `NC1`.

`GetStripBay(artccId, facilityId, bayName)` remains the raw
single-facility lookup; `FindFirstOwnBayWithNamePrefix` (spawn
auto-routing) is deliberately own-facility-only.

## Multi-facility strips tabs

`GetAccessibleStripFacilities` decides what **View → Strips → New Strips
Tab…**, the in-panel facility switcher, and the browser `/vstrips/` app
offer — they all read the one `GetAccessibleFacilities` hub RPC.

Three sources feed it:

1. The position's own facility (flagged `IsStudentFacility`).
2. Every **descendant** facility with strip bays — top-down consolidation,
   a TRACON working its child towers.
3. Every facility the own facility **links a bay from** via
   `externalBays`. In ZOA, OAK ATCT links two NCT bays (`NCT`, `NC4`) and
   two O90 bays for scanning strips outward, so both TRACONs open as their
   own tabs. One hop only — the linked facility's own external links are
   not followed.

Opening a linked facility's tab shows **all** of that facility's bays
(`BuildFlightStripsConfigDtoForFacility`), not just the linked ones: the
tab is that facility's workspace, and the link is only what makes it
reachable. Inside the tab those bays render as normal own bays
(`IsExternal = false`) and are selectable, which is what makes strips
scanned there readable at all — in the *owning* window an external bay
stays a push-only drop-zone (`SelectBayAsync` refuses it), because its
contents live on the other facility's page.

### Split view & mid-session seeding

An entry can split into two full panes around a draggable splitter
(`MainViewModel.SplitStripsEntryAsync` → `VStripsSplitHost`), each with its
own selected bay. The first split creates a second `VStripsViewModel`
(`entry.SecondaryVm`); re-orienting keeps it, unsplitting discards it. Both
hosts of an entry (hidden TabItem + popped-out window) build their own view
instances over the same VMs.

Any VM created mid-session — a split's secondary pane or a duplicate
facility tab — has missed every broadcast sent before it existed, and strips
state is broadcast-only (the initial full dump happens once per connection,
in `JoinRoom` → `SendInitialStateToClientAsync`; there is no re-fetch RPC on
`IStripsTransport`). `SeedFromPeer` therefore copies from a peer VM on the
same transport: the peer's **accumulated item-DTO cache**, its latest
full-state broadcast, and its METARs.

The cache (`_receivedItemsById`) matters because `StripItemsChanged` is an
**incremental delta** — a strip's full payload typically arrives once, when
it's printed — so "the last items broadcast" is never a usable seed (issue
#366). `ReconcileItems` records every DTO into the cache *unscoped* (no
`IsInScope` filter) so a seeded pane whose facility differs from the peer's
still gets the items it needs; `ReconcileFullState` prunes ids the server no
longer references so deleted strips can't resurrect through a seed or the
`ApplyBayConfig` re-apply. Footgun to keep in mind: `StripRackViewModel.
ReplaceAll` silently drops any id it can't resolve in the VM's `_items`
lookup — racks render empty rather than erroring when the item DTOs were
never seeded.

**Browser reconnect.** `tools/Yaat.VStrips.Web` (and `Yaat.VTdls.Web`) join the room on the new connection themselves: SignalR's automatic reconnect lands in the lobby only, so `MainView` rejoins the last room on `Reconnected` (the join resends the strips) and, after `Closed` (the automatic reconnect gave up), refreshes the session, connects again every 5 s and rejoins, or looks the room up again when none was joined. `VStripsViewModel` keeps its racks while `Reconnecting`, and `ApplyBayConfig` keeps the selected bay across the rejoin. While the connection is down the page calls `yaatRefreshSession` (`wwwroot/main.js`, which returns the HTTP status of `/auth/token`) every 5 s; a 401 stops the retries with "Sign-in expired — reload this page and sign in". The browser saves the selected bay per facility in localStorage (`yaat.vstrips.bay.{facilityId}`) and `ChooseInitialBay` restores it through `SavedBayIdForFacility` when the previous bay is not in the new config.

## Commands

Defined in `src/Yaat.Sim/Commands/`:

| Canonical type | Primary alias | Aliases | Record |
|----------------|---------------|---------|--------|
| `StripMove` | `STRIP` | — | `StripMoveCommand(Tokens)` |
| `StripScan` | `SCAN` | — | `StripScanCommand(Tokens)` |
| `Annotate` | `AN` | `ANNOTATE`, `BOX` | `StripAnnotateCommand(Box, Text)` |
| `HalfStripCreate` | `HSC` | `HALFSTRIPCREATE` | `HalfStripCreateCommand(BayName, Rack, Lines)` |
| `HalfStripAmend` | `HSA` | `HALFSTRIPAMEND` | `HalfStripAmendCommand(BayName, Rack, Tokens)` |
| `HalfStripDelete` | `HSD` | `HALFSTRIPDEL` | `HalfStripDeleteCommand(BayName, Rack, Tokens)` |
| `StripDelete` | `STRIPD` | — | `StripDeleteCommand(Callsign)` |
| `StripOffset` | `STRIPO` | — | `StripOffsetCommand(Callsign)` |
| `HalfStripMove` | `HSM` | — | `HalfStripMoveCommand(Tokens)` |
| `HalfStripOffset` | `HSO` | — | `HalfStripOffsetCommand(Tokens)` |
| `HalfStripSlide` | `HSS` | — | `HalfStripSlideCommand(Tokens)` |
| `SeparatorCreate` | `SEP` | — | `SeparatorCreateCommand(Type, BayName, Rack, Index, Label)` |
| `SeparatorDelete` | `SEPD` | — | `SeparatorDeleteCommand(BayName, LabelOrPosition)` |
| `RackSort` | `RACKSORT` | — | `RackSortCommand(FacilityId, BayName, Rack, On)` |
| `BlankCreate` | `BLANK` | — | `BlankCreateCommand(BayName, Rack, Index)` |
| `BlankDelete` | `BLANKD` | — | `BlankDeleteCommand(BayName)` |
| `BlankMove` | `BLANKM` | — | `BlankMoveCommand(StripId, DestTokens)` |

A bay reference on the wire is facility-qualified —
`facility/bay[/rack[/index]]`, e.g. `STRIP OAK/Ground 1/2/1` — or bare, as
vNAS/ATCTrainer scenarios write it (`STRIP Local`). The facility segment is
optional (see [`COMMANDS.md`](../COMMANDS.md) §Half-Strips for the
user-facing rules); `StripMutations.ResolveStripDest` peels it off the
first token before the greedy multi-word bay match, which is why the peel
works on the raw string rather than the token list — `O90/BAY Sutro/1/1`
tokenizes as `["O90/BAY", "Sutro/1/1"]`, so the qualifier and the first
word of the bay share a token. `StripMutations.FacilityQualifier` says
whether token 0 starts with the name of an accessible facility; when it does
not (no slash, or `Local/2`), the spec is a bare bay and resolves against the
position's own (non-external) bays, one owning facility at a time. A name two
own facilities both resolve is ambiguous and resolves to nothing ("Unknown strip bay or invalid rack/index"),
as does a bare name only an external facility owns, on every verb but SCAN.
STRIP, BLANK, BLANKD, HSM (destination and source scope), SEP, SEPM (`SEPM <id> [facility/]bay/rack/index`; a short spec answers "SEPM destination requires bay/rack/index (rack and index 1-based)"), BLANKM (`BLANKM <id> [facility/]bay[/rack[/index]]`, resolved as SEPM's destination)
and SEPE use this resolver, so they accept the bare form as an own bay.
SCAN's target is an external bay, so its bare form is the reverse: `SCAN NC1` names
the external facility's bay (`NCT/NC1`), a name two external facilities both own is refused,
and a bare own bay (`SCAN Local`) answers "Unknown strip bay or invalid rack/index: Local".
HSC and RACKSORT still require the facility. Scenario presets (`WAIT 30 STRIP Local`,
`STRIP Local/2`) are checked by the Scenario Editor against the student's own bay
(the Move check and the step list read the bare form like the engine), no longer "Not checked".

Recordings made before the qualifier was required are migrated in place by
`RecordingSchemaUpgrader` via `StripBayCanonicalQualifier`, which resolves
each recorded bay name against the recording's own embedded ARTCC config
and student position. The same pass runs `HalfStripEditCanonicalRewriter`,
which turns the retired `HSE <id> …` verb into `HSA <id> …`. Both rewrites
are idempotent (they share `CompoundCanonical.RewriteUnits` for `;`/`,`
compounds), so no schema-version gate is needed and re-running the upgrade
is a no-op.

Strip commands never interact with flight physics. Live and CRC-sourced strip
commands are classified by `TrackEngine.IsStripCommand`, which is checked in
the `ActionRouter` (the `Strip` kind) *before* the dispatcher so they bypass
aircraft phase gating and go straight to the Sim arm
(`StripCommandHandler.Handle(engine, parsed, callsign, bakedStripId)`). (Every strip verb — full strips, half-strips, separators, blanks —
also appears on `CommandDescriber.IsPhaseTransparent`, but for live commands that
list is not the routing mechanism — the pre-dispatcher `IsStripCommand` check is.
The list *is* load-bearing for the preset / deferred path below, which runs inside
the Sim's phase gate: `STRIP`/`SCAN`/`HSM` presets used to be refused while parked
(`WAIT 30 STRIP Local` at a gate, issue #396), taxiing, or holding short because only
`Annotate` and the half-strip create/amend/delete verbs were listed.)

### Preset / deferred / triggered strip commands

Presets and deferred payloads (`WAIT 2 ANNOTATE 10 ✓`) are dispatched **inside
`Yaat.Sim`** (`SimulationEngine.DispatchPresetCommands` / `ProcessDeferredDispatches`),
which never reach the router. `CommandDispatcher.ApplyCommand` **queues** any strip
command onto `AircraftState.PendingStripDispatches` (rather than failing on the
no-dispatcher-arm default), and the `StripDispatches` spine step
(`SimulationEngine.TickStripDispatches`, immediately before `AutoDelete`) drains
`World.DrainAllStripDispatches()` and runs each through `StripCommandHandler.Handle`
on every run kind, so a preset checkmark lands on the aircraft's auto-printed strip;
a failure is a `Warning` terminal line. Each queued entry is a `PendingStripDispatch` (`AircraftState.cs`: the `Command` and `IsScenarioScripted`, true for a preset, a block a preset created or a preset's `WAIT` deferral), and `DrainAllStripDispatches` returns `(Callsign, PendingStripDispatch)` pairs. While the session setting `SimScenarioState.RunScenarioStripMoves` is off, `TickStripDispatches` skips a scripted `StripMoveCommand` / `HalfStripMoveCommand` with a debug log line (`SkipsScenarioStripMove`); typed and CRC moves, annotations, offsets, `SCAN`, separators, half-strip create/amend and auto printing or bay placement are unchanged. Before this bridge existed, every preset
strip command failed with `[Deferred] could not apply: Unable to Annotate strip box …`.

### Full strip: `STRIP`, `AN`, `STRIPD`, `STRIPO`

All four are aircraft-scoped by default (resolve via the selected
callsign) and additionally accept an optional leading full-strip id
token so the strips UI / CRC translator can address a specific full
strip. A full-strip id is `STRIP_…` (a departure `STRIP_{callsign}`, or a
scanned copy `STRIP_{callsign}_{shortGuid}` sharing its callsign with the
original) or `ARRIVAL_{callsign}` (an arrival strip). `HandleStripMoveAsync`
recognizes both prefixes via `IsFullStripId`.

- `STRIP {bay}[/{rack}[/{index}]]` **moves** an existing full flight
  strip keyed by `STRIP_{callsign}` to the named bay — it never
  fabricates one. Rack and index are **1-based** on the wire and
  converted to 0-based internally — `rack 1` in the spec means
  `Racks[0]` in the code. Both default to the first rack / first slot
  when omitted. The slash-compound form removes the greedy-bay-match
  ambiguity that applied to the older space-separated syntax. If no
  `STRIP_{callsign}` strip exists (e.g. the callsign is an arrival,
  whose strip is keyed `ARRIVAL_{callsign}`), the command errors with
  `No flight strip for {callsign}` rather than synthesizing an empty
  phantom `DepartureStrip` (issue #278 — the old synthesis was the
  source of the "Move All to Bay" arrival spam). **Id form:**
  `STRIP {STRIP_<id>|ARRIVAL_<id>} {bay}[/{rack}[/{index}]]` moves the
  specific strip identified by id; the strip must already exist and the
  dispatch callsign is irrelevant. This is how arrival strips are moved
  out of the arrival printer (their `ARRIVAL_` id is not a bare
  callsign).
- `AN {box} [text]` writes (or clears) annotation text into one of
  boxes 1–9 on the aircraft's strip. Field index is `box + 9`. Accepts
  `AN 10`–`AN 18` as aliases for `AN 1`–`AN 9`.
  **Id form:** `AN STRIP_<id> {box} [text]` annotates a specific strip;
  the parser peels the id token before parsing the box and text.
- `STRIPD` deletes the full strip keyed by `STRIP_{callsign}`.
  **Id form:** `STRIPD STRIP_<id>` deletes a specific strip.
- `STRIPO` toggles the offset flag on the full strip.
  **Id form:** `STRIPO STRIP_<id>` toggles offset on a specific strip.

**`AN` and `STRIPO` require the strip to be in a bay.** Both reject a strip that
is still in the printer (`StripItemRecord.BayId` empty) with "…is still in the
printer — move it to a bay first" — annotation boxes are edited in a bay, and offset
slides a strip within a rack, neither of which applies to an unfiled printer strip
(matches vStrips, whose printer view only offers *Move to Bay*). Shared guard:
`StripCommandHandler.StripMustBeInBayError`. `STRIP` (to file it) and `STRIPD`
(to discard it) still operate on printer strips.

The strips UI always emits the id form so scanned copies are addressable;
terminal users keep the bare callsign-keyed shorthand, and old
recordings (which only carry the bare form) replay deterministically.

`HandleStripMove` resolves the bay using `ArtccConfig.GetAccessibleStripBay(positionCallsign, facilityId, bayName)`,
closing the tower-vs-TRACON facility gap. Tower students can now `STRIP`
against all bays visible to their tower position.

### `SCAN` — copy a strip into an external facility's bay

`SCAN {bay}[/{rack}[/{index}]]` copies the aircraft's full strip into an
external facility's bay while leaving the original strip in place — the
real-paper-strip "scan to receiving controller" workflow. The destination
**must** be marked `IsExternal=true` on the resolved `AccessibleBay`;
internal-bay SCAN errors out (use `STRIP` for in-facility moves).

Aircraft-scoped: requires a selected callsign and an existing `STRIP_{callsign}` record. The copy is a brand-new strip with id `STRIP_{callsign}_{shortGuid}` — keeping the `STRIP_` prefix means CRC vStrips renders it as a regular departure/arrival, and the GUID suffix prevents collision with the canonical `STRIP_{callsign}` record so multiple scans to the same bay stack as separate copies.

`FieldValues` is deep-copied at scan time, and the copy carries the original's pen ink (`Ink`, immutable, so the two share it safely). Subsequent `AN` / `STRIPO` or pen strokes on the originator do **not** propagate to the copy (and vice-versa — each facility owns its working copy after a scan).

The destination-facility check from `HandleStripMove` carries over:
if no attended position (`SimulationEngine.Attendance`, the recorded
CRC-client derivation) belongs to the receiving facility, the result message
includes a "no controller connected" warning so the sending controller knows
the coordination preview has no live receiver. It reads attendance rather than
sockets so a reconstruction reproduces the warning; a CRC client's *secondary*
positions are not in the attended set, so a facility staffed only as a
secondary still warns.

**Scope limits and known gaps:**

- No cascade: deleting the originator (`STRIPD` or aircraft removed) does
  **not** delete its scanned copies. Each copy is independent after the
  scan; the receiving CRC vStrips can drop it via its own
  `DeleteStripItem` path, and the id-form `STRIPD STRIP_<id>` /
  `STRIPO STRIP_<id>` / `AN STRIP_<id> …` verbs let the originating
  controller manage the copy directly.
- Half-strip scan is out of scope; spec full strips first.

### Half-strips: `HSC` / `HSA` / `HSD` / `HSM` / `HSO` / `HSS`

#### Dual-mode operation

Every half-strip verb works in **two modes** based on whether an
aircraft is selected at send time:

- **Global** (empty `callsign` at `SendCommand`): user provides every
  line of the half-strip explicitly. Used for freeform notes, VFR
  coordination without a flight plan, etc.
- **Aircraft-scoped** (non-empty `callsign`): the callsign is
  automatically used as line 1 / the lookup key. The user only
  provides lines 2–N.

The client routes this in `Yaat.Client/ViewModels/MainViewModel.cs`:
the normal command path requires a target aircraft, but when the
target is null *and* the compound's first canonical verb is `HSC`,
`HSA`, or `HSD` (`IsHalfStripVerb`), the client falls through and
sends the canonical with an empty callsign. The server then sees
`callsign == ""` and takes the global branch.

#### Line encoding

Lines are separated by a literal backslash `\` in both the user input
and the canonical form. YAAT's compound parser doesn't treat `\` as
anything special, so it flows through `CommandSchemeParser` untouched.
The cap is **6 lines total** (enforced at both parse and handler).

> Because YAAT's compound command parser splits on `,` and `;`, a
> half-strip line cannot contain those characters. Space is fine.

#### Bay / rack argument

Bay is **required** for `HSC` — you have to tell the server where to
put the new strip. It's **optional** for `HSA` / `HSD`: without a bay
they auto-search across every accessible strip bay for the position.

Rack is always optional; it defaults to the first rack. Syntax is
`{bay}[/{rack}]` with rack as a **1-based** integer, so
`HSC Ground1/2 foo` means "bay Ground 1, rack 2 (internal index 1),
line 1 = foo". The handler validates the converted 0-based rack
against `bayConfig.NumberOfRacks`.

#### Bay vs. key disambiguation rule (HSA / HSD only)

The parser can't tell at parse time whether the first whitespace-separated token is a bay name or part of the lookup key. The rule (`CommandParser.HeadIsBaySpec`):

> **The first whitespace-separated token is a bay specifier if and only if it contains a `/` AND contains no `\`.** Bay specifiers are facility-qualified (`FAC/Bay[/rack]`); anything else is half-strip content.

Examples:

| Input | Bay? | Tokens |
|-------|------|--------|
| `HSA` | — | `[]` |
| `HSA key` | — | `["key"]` |
| `HSA key\new1\new2` | — | `["key","new1","new2"]` (first token has `\`) |
| `HSA OAK/Ground key\new1` | `OAK/Ground` | `["key","new1"]` |
| `HSA OAK/Ground/2 key\new1` | `OAK/Ground` rack 2 | `["key","new1"]` |
| `HSD` | — | `[]` |
| `HSD key` | — | `["key"]` |
| `HSD OAK/Ground key` | `OAK/Ground` | `["key"]` |

Consequence: `HSD Ground` is "delete the half-strip whose first line is `Ground`", never a bay-scoped delete. Aircraft-scoped delete with no bay is always just `HSD`. The strip editor's `HSA` writer (`StripCommandText`) refuses a first line whose first word has a `/` and no `\`, or starts with `HSTRIP_`, since the parser would read it as a bay or an id.

Parsing for `HSA` is capped at 7 tokens total (1 lookup key + 6 new
lines). `HSD` is capped at 1 token.

**`HSTRIP_<id>` strip-id form is the default UI emit shape (HSA / HSD /
HSO / HSS / HSM):** the strips UI and `StripCommandTranslator` (CRC →
canonical) always pass `strip.Id` as the lookup token so two half-strips
with duplicate first-line text remain individually addressable. The
parser detects the `HSTRIP_` prefix and the server's
`FindHalfStripMatches` switches from first-line text matching to `Id`
matching. Terminal users typing `HSD <text>` still get the first-line
fallback for human-friendly entry. Half-strip ids are 8-char hex
(e.g. `HSTRIP_aece26a3`) so action logs and terminal output stay
readable; legacy 32-char GUID ids in older recordings keep working
(parser/handler match by prefix + exact id, not length). Mirrors
`SEP_` / `BLANK_` id-prefix handling on `SEPD` / `SEPE` / `SEPM` /
`BLANKD` / `BLANKM`.

The `HSA` id form is always a **literal** replacement of every line —
`HSA HSTRIP_<id> line0\line1\…` writes exactly those lines (empty entries
preserved) regardless of the dispatch callsign. That is what the inline 3×2
cell grid emits on every cell commit (all six slots), what the **Edit lines**
popup emits, and what the CRC → canonical translator emits for
`UpdateStripItem`. Recordings made while a separate `HSE` verb carried this
role are rewritten to the `HSA` id form by `HalfStripEditCanonicalRewriter`
inside `RecordingSchemaUpgrader`.

#### Server dispatch

`HandleHalfStripCreate`:

1. Resolve the bay via `ArtccConfig.GetAccessibleStripBay(studentCallsign, facilityId, bayName)`.
   Errors if the bay isn't in the position's accessible set.
2. Validate `rack < bayConfig.NumberOfRacks`.
3. Compose the `FieldValues` array:
   - Global mode: `userLines` verbatim.
   - Aircraft-scoped: `[callsign, …userLines]`.
4. Reject if the result would be empty (global, no lines) or longer
   than 6.
5. Generate a fresh 8-char hex id via `StripMutations.NewHalfStripId` (re-rolls on collision against the engine's existing ids; e.g. `HSTRIP_aece26a3`), unless the record carries a baked id, and build a `StripItemRecord`
   with `Type = HalfStripLeft (6)` and `FacilityId` set to the **bay's
   owning facility** (from the resolver), not the scenario's
   `StudentPosition.FacilityId`. This is the tower-vs-TRACON fix —
   the strip ends up scoped to the ATCT where the bay lives.
6. Insert into `Items`, append into `Bays[bayId]` via
   `AppendStripToBay`, and mark the change tracker (item, then full state).

`HandleHalfStripAmend`:

1. `ResolveOptionalBay(cmd.BayName)` — if the user gave a bay, resolve
   it via `GetAccessibleStripBay` (scopes the search and controls the
   error message); otherwise the scope is room-wide.
2. Branch on callsign:
   - **Global**: require `Tokens.Count >= 2` (key + at least one new
     line). `lookupKey = Tokens[0]`, `newLines = Tokens[1..]`.
   - **Aircraft-scoped**: `lookupKey = callsign`, `newLines = [callsign, ...Tokens]`.
     Empty `Tokens` is allowed; it clears lines 2+.
   - **Strip-id form** (`Tokens[0]` starts with `HSTRIP_`): always the global
     shape — `lookupKey = Tokens[0]`, `newLines = Tokens[1..]` literally, no
     callsign prepend — regardless of the dispatch callsign. The strips UI and
     the CRC translator send the full `FieldValues` (callsign line included), and
     `CrcClientState.HandleUpdateStripItem` dispatches with the strip's own
     `AircraftId`, so the id must win over the callsign here (#391).
3. `FindHalfStripMatches` enumerates `StripState.Items`, filters by
   type in `{HalfStripLeft, HalfStripRight}`, first-line case-insensitive
   equal to the lookup key, and optionally by bay and rack. The result:
   - 0 matches → `"No half-strip matching '{key}'{scopeSuffix}"`.
   - &gt;1 matches → `"Multiple half-strips match '{key}' — specify bay: bay1/rack, bay2/rack, …"`.
4. On a unique match, `StripMutations.UpdateStripFields` replaces the
   record's `FieldValues` under the state lock and marks the single
   updated item.

`HandleHalfStripDelete`:

1. Same bay resolution.
2. Decide the lookup key:
   - **Global**: require exactly 1 token; it becomes the key.
   - **Aircraft-scoped**: `cmd.Tokens.Count` must be 0 (user wrote
     `HSD`) or 1 with that token becoming the explicit key; otherwise
     default to the callsign.
3. Same find-exactly-one logic as amend.
4. On a unique match, `Items.TryRemove` and walk
   `Bays[existing.BayId]` to remove the id from its rack
   list. Marks the full state (not just the item) because the CRC topic
   is additive — deletions require the full-state rebroadcast, the same
   pattern used by `CrcClientState.Strips.cs::HandleDeleteStripItem`.

All three are one arm of the `ActionRouter`, so a recording tape that
contains half-strip commands replays through the same body.

#### `HSM` (half-strip move)

Moves a half-strip to a new bay/rack/index. Works in global and
aircraft-scoped modes:

- **Global**: `HSM [src-bay[/src-rack]] key dest-bay[/rack[/index]]`
  where the source half-strip is identified by its first line (lookup
  key). The dest-spec is slash-compound 1-based like every other
  vStrips verb.
- **Aircraft-scoped**: `HSM dest-bay[/rack[/index]]` moves the
  half-strip keyed by the aircraft callsign.

Bay names can be multi-word (e.g. `Local 1`). The parser emits raw
tokens to `HandleHalfStripMoveAsync`, which walks them backward and
resolves the destination greedily via `StripMutations.ResolveStripDest`
against the bay registry. The same greedy match runs forward across
the leading tokens to peel off an optional source-bay scope. Mirrors
the STRIP token-list pattern.

#### `HSO` (half-strip offset)

Toggles the `IsOffset` flag on a half-strip. Dual-mode:

- **Global**: `HSO [bay[/rack]] key` identifies the half-strip by key.
- **Aircraft-scoped**: `HSO [bay[/rack]]` toggles the callsign's strip.

#### `HSS` (half-strip slide)

Toggles a half-strip between `HalfStripLeft` and `HalfStripRight`.
Dual-mode:

- **Global**: `HSS [bay[/rack]] key` identifies the half-strip by key.
- **Aircraft-scoped**: `HSS [bay[/rack]]` toggles the callsign's strip.

#### `SEP` / `SEPE` / `SEPD` (separators)

Create, edit, and delete rack separators. All use the same
slash-compound 1-based dest-spec as the rest of the vStrips verbs:

- `SEP H|W|R|G bay[/rack[/index]] [label]` creates a separator of type
  Handwritten (H), White (W), Red (R), or Green (G). Label is optional
  freeform text (may contain spaces). Defaults to the first rack and
  first slot.
- `SEPE bay/rack/index new-label…` rewrites the separator at the given
  1-based slot in place — atomic, preserves the strip id. `new-label`
  may span multiple space-separated tokens.
- `SEPD bay[/rack] label-or-position` deletes a separator by its label
  (case-insensitive) or by a 1-based numeric position.

#### `RACKSORT` (auto-sort a rack)

`RACKSORT facility/bay/rack ON|OFF` — rack is 1-based and required, no index; the state is the last token, so a multi-word bay name stays whole. The rack must exist in the bay's configured count (`Rack N out of range`). See [Auto-sorted racks](#auto-sorted-racks-racksort) for the order and the re-sort sites.

#### `BLANK` / `BLANKD` (blanks)

Create, delete and move blank strips (`BLANKM` below):

- `BLANK [bay[/rack[/index]]]` creates a blank full-size strip. Without
  arguments, adds the blank to the printer queue (not a specific bay).
- `BLANKD bay[/rack]` deletes one blank from the specified bay/rack
  (blanks are fungible). Without a rack it searches every rack of the bay;
  either way it takes the lowest rack, then the lowest index, so a replay
  deletes the same blank. A facility qualifier's `/` does not count as a
  rack: a rack was given only when the reference carries more `/` than the
  qualifier (`StripMutations.FacilityQualifier`), so a bare `Local/2` is a
  rack and a bare `Local` is not.
- `BLANKD BLANK_<id>` deletes a blank by id, whether it is a typed `BLANK_<n>` or a deferred `BLANK_{callsign}_{second}_{seq}`. An older recording that deferred a blank and later deleted it by its counter id replays with that blank left in place.
- `BLANKM BLANK_<id> [facility/]bay[/rack[/index]]` moves a blank by id out of a rack or the printer queue, keeping its id, text and ink (`StripCommandHandler.HandleBlankMove` over `StripMutations.MoveStripToBayRack`, the destination resolved as `SEPM`'s). Without an index it appends at the rack's tail; a strip that is not a blank answers "is not a blank strip". The vStrips drop and the CRC move translator both emit it, so a moved blank is no longer deleted and re-created under a new id.

## Strip editor model

The YAATEdit strip editor's model lives in `src/Yaat.Sim/Authoring/Strips/` (UI-free, no room). It reads a scenario aircraft's strip steps out of its preset commands and writes them back; a strip step is one preset holding a strip command.

- **`StripStep`** (record): `Kind` (`StripStepKind`), `TimeOffsetSeconds` (the preset's time offset), `PresetId`, then the fields its kind uses: `FacilityId` / `BayName` / `Rack` / `Slot` (1-based) for a bay, `Box` / `Text` for an annotation, `Lines` for a half-strip. An external step also carries `SourceText`, `ConditionText` (its gates and its WAIT seconds: "at SUNOL", "after WAIT 5", "after WAIT 5, at SUNOL", "at SUNOL, then 5s"), `TargetKey` (the strip its command names, as typed; null when it names none) and `TargetsOtherStrip` (it provably names another strip: a full-strip id that is not its own or a half-strip callsign that is not this aircraft's, never an `HSTRIP_` id) and `DerivedTimeSeconds` (the second after spawn the engine fires it: the preset's offset plus its WAIT seconds, by `SimulationEngine.WaitPayloadFiringSecond`), `AtOrAfter` (the time is only its earliest: a block condition, a WAITD or an earlier gating block), `AppliesHere` (it provably targets this aircraft's strip: unscoped, keyed by its callsign or naming its strip id), `CannotPreview` (it targets the strip but `StripCommandText.TryFormat` cannot rebuild it, so `AppliesHere` is false), `PresetIndex` (its preset's place in the list, which orders a second's steps) and `FiresDeferred` (it is behind a WAIT, so it fires after every preset of its second).
- **`StripStepKind`** is one preset strip command each: `Move` (`STRIP`), `Annotate` (`AN`), `Offset` (`STRIPO`), `Delete` (`STRIPD`), `HalfCreate` (`HSC`), `HalfAmend` (`HSA`), `HalfMove` (`HSM`), `HalfOffset` (`HSO`), `HalfSlide` (`HSS`), `HalfDelete` (`HSD`), and `Other` for a strip command the editor shows but never writes (`SCAN`, separators, `RACKSORT`, blanks).
- **`StripBox`** is a closed set of annotation boxes in three spellings: the parser's canonical box (`1`..`9`, `8a`, `8b`), the one the editor writes (`10`..`18`, `8a`, `8b`) and the label.

**Owned vs external.** `StripPresets.Read(aircraft, primaryAirportId)` classifies every preset of the aircraft, by parsing it with `CommandParser.ParseCompound`, on every read (nothing is stored). A preset is an **owned strip step** when its whole command is one unconditional strip command in the editor's spelling: aircraft-scoped, no bay-scoped or `HSTRIP_` half-strip form, no lookup key, and for an arrival's full strip its `ARRIVAL_{callsign}` id. Any other preset holding a strip command (a condition, a compound, a keyed or bay-scoped form) is an **external strip step**, read with its source text and condition and never rewritten, one external step per strip command of the preset. `Read` returns both lists in preset order.

**Writing.** `StripPresets.Write(aircraft, primaryAirportId, steps, idFactory)` returns the aircraft's new preset list and leaves the aircraft unchanged (the caller assigns it). Every preset that is not an owned step is kept as the same object in its order; the owned block is replaced by the given steps sorted by time, then move and create, then annotate and amend, then offset and slide, then delete (ties keep the given order), where the first owned preset stood or appended when there was none. A step whose `PresetId` names an owned preset keeps that id and its extension data; every other step gets an id from `idFactory`. A step that cannot be written (an `Other` or external step, a missing bay, a rack or slot below 1, more than five half-strip lines, an `HSA` first word that would read back as a bay or id) throws `ArgumentException`. `StripCommandText` formats each kind and removes text the parser would split (`,`, `;`, their word aliases, and `\` inside a half-strip line).

**Renaming.** `StripCallsignRename.Rename(scenario, old, new)` (or the overload over a map of old to new callsigns) carries the strip references keyed to an old callsign across a rename, in every aircraft's presets: the `ARRIVAL_{callsign}` and `STRIP_{callsign}` ids a command names as its strip, and the `HSO` / `HSS` / `HSD` / `HSM` lookup keys, since ownership is derived from the callsign on every read and a bare rename would turn an aircraft's owned steps external.

Free text, other callsigns and ids the old one is only a prefix of stay as they are; a batch looks each token up once against the map as it stood, so renames never chain. It runs inside the same undo step as the rename, from the aircraft's callsign edit, the N-number finder, a found route's apply, Apply route and Update callsigns and routes (`ScenarioAircraftViewModel.Stamp.cs`), and `ScenarioSearch.Apply` for a replaced Callsign field. It returns the number of presets rewritten.

**Arrival or departure forms.** Only an aircraft the engine would give an arrival strip uses `AN` / `STRIP` / `STRIPO` / `STRIPD` with its `ARRIVAL_{callsign}` id: the loader places it (`ScenarioLoader.WillLoad`: a Coordinates start with coordinates, a FixOrFrd start whose fix resolves, a Parking, OnRunway or OnFinal start; an aircraft it drops, or an unknown start type, is never an arrival and gets no spawn target), it spawns airborne (`ScenarioLoader.IsAirborneSpawn`, sharing the loader's ground gate with `MapRequiredAirportIds`), is no live-traffic shadow, and is filed into the primary airport (`StripRequests.IsArrivalCandidate(AircraftState, string?)`, via `StripCommandText.IsArrival`). A parked, taxiing or on-runway aircraft filed into the primary airport, or one the loader drops, reads and writes the bare forms. A null primary airport means no aircraft is an arrival.

**Spawn placement.** `StripSpawnPlacement` edits the aircraft's entry in `Scenario.FlightStripConfigurations` (the pre-placement above), which is the placement's only home. `Set(scenario, aircraftId, facilityId, bayId, rack0, idFactory)` adds the aircraft to the entry with that facility, bay and rack (minting an entry through `idFactory`), removes it from every other entry and drops an entry left empty; it returns null when placed and otherwise the reason it refused, writing nothing: an unknown aircraft, an empty facility or bay id, a negative rack, or an arrival (whose strip never prints into a bay at spawn). `Get` resolves the bay as the loader does (the last entry with a bay naming the aircraft), `Clear` and `Prune` remove an aircraft from every entry.

**Default placement.** `StripSpawnDefault` says where a strip goes without a command, and the engine's print paths (`PrintSpawnStrip`, `TickAutoApproachDepartureStrips`, `TickAutoArrivalStrips`) and the editor both call it, so the editor says what the session does. `StripCheckInputs` carries what it reads (ARTCC config, student callsign and position type, primary airport); the engine builds it with `From(SimScenarioState)` and the editor with `From(Scenario, ArtccConfigRoot?)`. `Resolve(inputs, aircraft, assignment)` returns a `StripSpawnTarget` (`Kind` is a `StripSpawnTargetKind`: `Bay`, `DeparturePrinter`, `TakeoffRollBay`, `ArrivalPrinter`, `ArrivalStripsOff` or `None`; `Destination` is the editor's wording). A departure-strip aircraft (`IsDepartureStripAircraft`: no live-traffic shadow, filed out of the primary airport, so pattern traffic too) takes its configured spawn placement when the student can target that bay, else the default by the student's position type: Tower the first own `Ground` bay, Ground, Center and unknown the departure printer, Approach the position's bay on the takeoff roll. An approach student's airborne departure gets no strip, since it never makes a takeoff roll. An arrival gets the arrival printer, or `ArrivalStripsOff` when the student's facility does not enable arrival strips; a spawn placement never applies to it. These defaults are simulator behaviour, not FAA procedure.

**Print source.** `StripPrintSource.Resolve(aircraft, primaryAirportId, primaryApproach, displayDestinationAirportIds, arrivalEtaMinutes)` says what an aircraft's strip prints and from where (`StripPrintSourceKind`): `FlightPlan` (the scenario's plan, through the engine's own `StripMutations` builders), `DaPreset` or `FpPreset` (an aircraft with no plan whose first filing preset, a DA, or an FP or VP, files one), or `None`.

A filing preset's plan is amended as the engine amends it (`FlightPlanNormalization.FromCreateAbbreviatedCommand` for a DA, `FromCreateCommand` for an FP or VP), box 5 reads `StripPrintSource.UndrawnBeacon` when the filing gives no code, and the strip prints to the departure printer when the preset fires. The editor's print-source line names the verb and the time: "No flight plan: printed from the FP preset at T+0:30".

`FindFilingPreset` reads a DA, FP or VP as the scripted route does (`SimulationEngine.ScriptedPresetCommands`), so one behind a condition, after another block, with a departure*destination token or on an aircraft with a plan is none. The earliest firing one wins: a later filing preset only amends the plan it filed (a later DA answers DUP NEW ID), and a later reprint is not previewed.

Its time is the preset's offset, or behind a leading WAIT the second the engine fires its payload (`SimulationEngine.WaitPayloadFiringSecond`: offset + wait - 1 for a timed preset or a delayed spawn, where `SimulationEngine.SpawnsAtLoad` is false), and behind a WAITD its offset.

Offset-0 presets the engine joins into one compound behind a leading CFIX (`SimulationEngine.ComposesCfix`) are skipped, since the dispatcher refuses a filing verb inside that compound; a preset led by `AS {tcp}` never joins. An `AS {tcp}` preset is previewed as if its position exists: the editor has no position roster, so a preset the session refuses with "Unknown position" still shows as the print source.

**Preconditions and checks.** `StripPreconditions` holds the refusals the strip handlers and the editor share (`MustBeInBay`, `ResolveMoveDestination`, `ResolveBay`, `RackOutOfRange`, `LineCapError`), so the editor's wording is the handler's.

`StripChecks.Check(scenario, aircraft, inputs)` replays an aircraft's owned steps and its time-certain external steps (`StripViewAtTime.Applied`) in firing order over where its strip starts (the `StripSpawnTarget`), moving the strip as a move or a delete would, and judges each step by those preconditions: a step on a strip that is absent, a bay or rack the student cannot reach and an over-long half-strip are errors.

A planless aircraft's strip is absent until its filing preset (a DA, FP or VP) fires.

The half-strip steps are judged by `HalfStripState`, the one judge `StripChecks` and `HalfStripViewAtTime` share: an HSC needs a bay the student can target and a rack it has, and an over-long half-strip is an error; every other half verb with no half-strip fails "No half-strip matching '{callsign}'"; an HSM with a bad destination fails "Unknown strip bay or invalid rack/index" (checked before the lookup).

A second HSC is an error (`SecondHalfStripText`) after which every later half step fails "{callsign} has several half-strips; name the bay: …" (`HalfStripState.SeveralMatchText`).

Notes: an arrival's steps warn that its strip prints only when the aircraft is close (`ArrivalPrintText`), a spawn placement on an arrival and an arrival whose facility has arrival strips off warn, and a full-strip step before an approach student's takeoff roll warns (an error at time 0 or earlier; `TakeoffRollText`); a stored spawn placement that does nothing warns on the spawn-bay row, once per aircraft, for an aircraft that gets no strip at spawn (`NoSpawnStripText`: an overflight, an approach student's airborne departure; pattern traffic filed to its own field counts as a departure-strip aircraft) and for a bay the student position cannot target (`SpawnBayUnavailableText`: "{position} has no spawn bay {bay}; the YAAT default applies."), and an aircraft the loader drops gets neither; half steps skip the takeoff-roll and arrival-printer notes, since a half-strip never goes through the printer.

An aircraft whose owned steps are both full-strip and half-strip warns (`MixedStripKindsText`: "An aircraft has one or the other, not both"), without needing the ARTCC config or a student position.

Not checked: a full-strip step of pattern traffic that names its `ARRIVAL_` strip ("Not checked: pattern traffic also gets an arrival strip, and this step names it."), and every step when no ARTCC config is loaded or the scenario names no student position the config resolves (`NoConfigText`, `NoStudentText`). An external step that targets the strip but is only at-or-after its time is not replayed and gets a not-checked finding (`ConditionalStepText`), as one the editor cannot rebuild does (`CannotPreviewText`).

Such a conditional step that may move, delete or make the strip (a move, a delete, an HSC, HSM or HSD) and whose earliest time is at or before a later owned step may have changed the strip first, so that step's errors that depend on where the strip is or which half-strips exist become warnings naming it: the printer and no-strip errors, "No half-strip matching", "has several half-strips", the second HSC and the takeoff-roll error.

The warning is the error, without its full stop, followed by ", unless {the conditional step's preset text}, which runs at T+{its earliest time} or later, has changed the strip first." (`StripChecks.MayDifferText`). Destination, rack and line-cap errors stay errors, and the conditional step itself is still never replayed. An aircraft with no strip step and no spawn placement gets no finding. `ScenarioEditChecks` runs it per aircraft (see [scenario-validation.md](scenario-validation.md)).

**View at time.** `StripViewAtTime.Fold(owned, external, start, inputs, timeSeconds)` is the editor's full strip at a view time: the owned steps and the external steps that provably target this strip at a certain time (`AppliesHere`, not `AtOrAfter`, at their derived time) at or before the time, folded in firing order over the `StripStart`.

The `StripStart` is the `StripSpawnTarget` the strip starts at and the firing time of the aircraft's filing preset, a DA, FP or VP (`StripStart.FilingPrintSeconds`), before which a planless aircraft has no strip.

A second's steps fire as the engine fires them (`StripViewAtTime.Applied`, `FiringOrder`, `FiresLast`): presets by `SimulationEngine.SameSecondPresetRank` (timed presets later-listed first, offset-0 presets in list order), then the WAIT payloads (`FiresDeferred`) of that second; a step not yet written (no `PresetIndex`) goes after the read steps of its second, in its given order. `StripPresets.Write` orders its owned block so the steps fire in that order, and a box typed in rewrites the step the engine fires last.

Each step applies as its handler would: a move or a delete needs a strip in a printer or a bay, and a move a destination the student position can target with a rack the bay has (`StripPreconditions.ResolveMoveDestination`, the precondition `StripChecks` judges the same move by, so `Fold` takes the `StripCheckInputs`), so a refused move leaves the strip where it was; an annotation or an offset needs a strip in a bay, a delete ends the strip so nothing after it applies, and each offset toggles.

It returns a `StripView`: the `StripViewLocation` (`None`, `Printer`, `Bay`, `Pending`, `Deleted`), the bay, rack and slot, the offset, each box's text (a `?` shown as a check mark, as the engine prints it) and the editor's `Description` ("In OAK / Ground 1, rack 1", "In the departure printer", "Strip deleted", "No strip").

`HalfStripViewAtTime.Fold(owned, external, inputs, callsign, timeSeconds)` is the same fold for the half-strip: the owned and applying external half-strip steps at or before the time, in the same order, applied by `HalfStripState` (full-strip steps do not touch it, and where the full strip starts does not matter, since a half-strip skips the printer). It returns a `HalfStripView`: whether a half-strip exists, its user lines (the callsign line not included), facility, bay, rack, the 1-based slot its last move named, slid right, offset, and a `Description` ("In OAK / Local 1, rack 2, slot 1 · slid right · offset", "Half-strip deleted", "No half-strip"). A second HSC makes a second half-strip and the first stays the one shown.

### Flight Strip Editor window

The Scenario Editor's **Flight Strip Editor...** button on the Aircraft tab opens `FlightStripEditorWindow` over `FlightStripEditorViewModel` for the selected aircraft (one window per open copy; it follows the selection, re-reads after every edit, undo and redo, and closes with the copy and the editor).

Top to bottom: the header (strip kind and student position), the spawn row, the view time with -15 s and +15 s, the location text, the **Full strip** and **Half-strip** tabs, the timeline, the Add move row (Full strip tab only) and the strip checks. The action rows wrap rather than scroll sideways.

An aircraft has a full strip or a half-strip, never both: while its owned steps are all of one kind the other tab is disabled, with the tooltip "This aircraft has a half-strip. An aircraft has one or the other, not both." (or "a full strip"), and a newly selected aircraft opens on its kind's tab. Both kinds of step written by hand still load, and `StripChecks` warns.

- **The strip** (Full strip tab) is `FlightStripControl` at 1x with `IsAuthoring` on. Its printed boxes come from `StripPrintSource.Resolve` (the engine's own strip code with no clock; a planless aircraft's are its filing preset's, a DA, FP or VP); the view adds the placeholders `###` (CID), `####` (beacon), `P----` (proposed time; `----` for an arrival's ETA) and "(no flight plan)", which the control mutes. Annotation boxes come from the fold.

  Under the strip a print-source line says where it prints from (`PrintSourceText`: `FlightPlanSourceText`, or for a filing preset `FilingSourceText` "No flight plan: printed from the DA preset at T+0:30", with FP or VP in place of DA for an FP or VP preset, and `FilingSourceNoTimeText` when the preset has no firing time), and the hint `FullStripHintText` explains the boxes.

  With `StripPrintSourceKind.None` (`DrawsNoStrip`) a strip-sized dashed box shows `NoPrintSourceText` in place of the strip.
- **A box typed in** (Enter, Tab or focus loss; Escape cancels) updates the box's last `Annotate` step at exactly the view time (the one the fold shows), else adds one; the typed text is compared after `StripCommandText.CleanText`, so text the write would drop changes nothing.

  While the strip is not in a bay at the view time (in a printer, waiting for the takeoff roll, deleted) the boxes are read-only with the tooltip "The strip is not in a bay at this time" (`FlightStripControl.AnnotationLockText`).

  Every change writes `StripPresets.Write` as one undo step, and only when the owned steps differ by content from what `Read` returned (`StripStep` compares its `Lines` by reference, so they are compared apart), so a commit that changes nothing never respells a hand-typed preset.

  A step `StripCommandText.TryFormat` refuses writes nothing: the reason shows in the error line of what was edited (the box, the row's T+ or the move row) and the strip redraws, so no box keeps text that was not written; a write clears the errors.
- **The spawn row** offers YAAT's default (`StripSpawnDefault`'s text when no entry exists) and the bays the student position can target (`StripPreconditions.CommandTargetableBays`, another facility's bay marked "(other facility)"), with a 1-based rack; a pick is `StripSpawnPlacement.Set` or `Clear` as one undo step, and a refusal shows under the row. An arrival's row is read-only and says "Arrival strips print to the arrival printer".

  With no ARTCC config or no student position the pickers are disabled with `StripChecks.NoConfigText` or `NoStudentText` and a hint to set the student position on the General tab.
- **The half-strip panel** (Half-strip tab, from `FlightStripEditorViewModel.HalfStrip.cs`) is a second `FlightStripControl` drawn from `HalfStripViewAtTime` at the view time, dimmed to 0.55 while no half-strip exists then, with a status line ("No half-strip at this time. Type lines (optional), pick a bay and create one.", else the view's `Description`). The control's cells h1 to h5 are the user lines and h0 is the callsign YAAT writes. With none, typed lines are a draft the next **+ Create half-strip** ("Create in" bay and rack) writes as an `HalfCreate` at the view time; a Create at a time that holds an HSD is refused (`DeletedAtViewTimeText`), since the write ranks the delete after the create. With one, lines that differ from the shown ones go into the `HalfAmend` at the view time, else the `HalfCreate` there, else a new `HalfAmend`; **+ Move half** ("Move to" bay, rack and slot; 1 = bottom, 0 or blank also bottom, as HSM does), **+ Offset half**, **+ Slide half** and **+ Delete half** add `HalfMove`, `HalfOffset`, `HalfSlide` and `HalfDelete` steps at the view time.
- **The timeline** lists the owned full-strip and half-strip steps and the locked rows (rows "Half create", "Half amend", "Half move", "Half offset", "Half slide", "Half delete"; T+ parsed as the preset list's T+ column, `ScenarioFieldText.Time`; Show; Delete), the step at the view time highlighted. **Add move** writes a `Move` at the view time (slot 1 is the bottom; 0 or blank appends at the top, above the strips already there); **+ Offset** and **+ Delete strip** write `Offset` and `Delete`.

  A locked row (`FlightStripStepRowViewModel.IsLocked`) is an external full-strip or half-strip step, in firing order with the owned ones (`StripViewAtTime.FiringOrder`, `StripViewAtTime.FiringTime` for its time and for Show).

  It reads "Locked · {kind}", its `ConditionText`, its meaning then " ← {source preset text}" in dim monospace, and "not this strip ({key})" in orange when `TargetsOtherStrip`; a conditional step's time reads "at or after {m:ss}".

  It has Show but no Delete and no editable T+ (`CommitStepTime` and `RemoveStep` ignore it), and an "Edit in Preset Commands" link, on a second line under the row, that calls `FlightStripEditorContext.EditPreset`, which selects the preset in the Aircraft tab (`ScenarioPresetRowViewModel.IsSelected`, cleared by the next edit).

  `LockedRowsHintText` shows under the timeline while one is listed. External `SCAN`, `SEP`, `RSORT` and `BLANK` steps (`StripStepKind.Other`) are not rows.

  The render tests (`tests/Yaat.Client.UI.Render.Tests/Views/FlightStripEditorRenderTests.cs`) save their PNGs only with `YAAT_SAVE_RENDERS=1`.
- **The checks** are `StripChecks.Check` for the aircraft, with the Checks badge's severity marks.
- An edit made here reloads the General tab's strip placement rows, which read the same `FlightStripConfigurations`; **Remove aircraft** prunes the removed aircraft's placement (`StripSpawnPlacement.Prune`) in the same undo step, and **Duplicate** copies no placement.

**Hosting the strip control.** `FlightStripControl` commits its edited cells to the nearest ancestor implementing `IFlightStripHost` (`CommitAnnotation`, `CommitHalfStripCells`, `CommitSeparatorLabel`); outside one, a commit does nothing. `VStripsView` implements it by sending `AN`, `HSA` and `SEPE` through `VStripsViewModel`; `FlightStripEditorWindow` implements it by writing the box as a strip step.

`IsAuthoring` is the editor mode: the annotation boxes carry a pencil-blue outline and a tooltip, printed boxes 4 to 8 a tooltip, placeholders are muted, and half-strip line cells (h1 to h5) carry the outline and commit through `CommitHalfStripCells`, the callsign cell (h0) is read-only with the tooltip "YAAT writes the callsign", and separator cells are read-only and never commit.


## CRC protocol integration

The server ships strip state to CRC clients on the **FlightStrips**
topic. Two payload kinds:

- **Incremental item update** — `ReceiveStripItems` with
  `List<StripItemDto>`. Used for creates and mutations where a single
  item changes. Implemented in `BroadcastStripItemsAsync` on
  `RoomEngine.cs` (instructor-driven) and `CrcClientState.Strips.cs`
  (CRC-driven create/update).
- **Full-state snapshot** — `ReceiveFlightStripsState` with a
  `FlightStripsStateDto`. Used when the rack layout changes or items
  are deleted, because the topic is additive on the CRC side and
  deletes have to be expressed as "here is the complete set". Also
  served in response to `RequestFullFlightStripsState`.

`StripBroadcaster.BuildState` builds that DTO for both the CRC topic and the training hub, and sends one `ItemIds` row per rack from 0 up to the highest rack the bay holds, an empty row for a rack the bay does not: both CRC and the YAAT client place rows by position, so a row's index is its rack number.

Each `StripItemDto` carries the strip's pen ink at a trailing MessagePack key 6, `Annotations` from the newer vNAS messaging package (the installed CRC 3.4.1 knows keys 0-5 only and skips it): the raw-DEFLATE bytes `StripInkCodec` writes from the record's strokes, nil when the strip has none (see Strip ink). The training hub's JSON carries the same bytes as base64. A CRC client's inbound value is ignored.

The DTO also carries `AutoSortedRacks` (bay id to the rack numbers that are auto-sorted, which are row positions in that bay's `ItemIds`). It is marked `[IgnoreMember]`: the training hub's JSON carries it, and the `FlightStripsStateDto` MessagePack layout real CRC reads stays at its six keys.

Both broadcasts are routed through `_crcBroadcast.BroadcastToTopicSubscribersAsync`
with topic `"FlightStrips"` and no sub-id.

CRC can also drive strips itself — the hub partial
`CrcClientState.Strips.cs` handles `CreateStripItem`, `UpdateStripItem`,
`DeleteStripItem`, `MoveStripItem`, `RequestFullFlightStripsState`,
`RequestFlightStrip`, and `RequestBlankStrip`. They are only reachable
from a CRC-protocol client on `/hubs/client`, which no shipped strips
display uses (see Overview), so they are latent parity code: the server
acknowledges, mutates state, and rebroadcasts, but a strips bug is
reproduced through the training-hub path, not here.

## CRC → canonical translation

When CRC sends a strip mutation (e.g., `UpdateStripItem`), the handler in
`CrcClientState.Strips.cs` parses the MessagePack payload, converts vNAS
bay ULIDs to bay names via `ArtccConfigService.GetAccessibleStripBayById`,
builds a canonical command string via `StripCommandTranslator`, and
dispatches it through `RoomEngine.RecordAndDispatchStrip` with
`initials="CRC"`. The wire-format wrapper DTOs match vNAS
`messaging/Commands/` enum definitions for compatibility across systems.

## Yaat.Client strip view (continued)

Tests for strips run on the bare engine (`tests/Yaat.Sim.Tests/Simulation/Strips/StripStepTests.cs`:
the spawn hook per student type, the auto-print steps, `SEP`/`HSC` with baked ids, the deferred
dispatch, the `SCAN` staffing warning, the amendment reprint; `RunScenarioStripMovesTests.cs` in `tests/Yaat.Sim.Tests/Simulation/`: the setting skips only scripted moves), on the server
(`tests/Yaat.Server.Tests/HalfStripCommandTests.cs`, `StripIdBakingTests.cs`, `StripTdlsRewindTests.cs`,
…), in the parser suites (`tests/Yaat.Sim.Tests/HalfStripCommandParserTests.cs`,
`StripCommandParserTests.cs`) and in the client unit tests for `VStripsViewModel`. The engine owns the
state; the server broadcasts — both apps (embedded and standalone) consume identical payloads.

## vStrips clone work (completed)

All major vStrips features implemented in YAAT:

- **`STRIP` bay resolution** now uses `GetAccessibleStripBay`, closing
  the tower-vs-TRACON facility gap. Tower students can use `STRIP`
  against all accessible bays.
- **`HalfStripRight`** produced by `HSS` (half-strip slide toggle).
- **Separators** + **blanks** have full command surface via `SEP`, `SEPD`,
  `BLANK`, `BLANKD`.
- **Half-strip move/offset/slide** via `HSM`, `HSO`, `HSS`.
- **Full strip delete/offset** via `STRIPD`, `STRIPO`.
- **Auto-departure/auto-arrival** strip printing configured by scenario.
  Arrivals auto-print when within 20 minutes of destination
  (`StripMutations.ArrivalAutoPrintMinutes = 20.0`).
- **CRC → canonical translation** in `CrcClientState.Strips.cs` parses
  MessagePack invocations, converts bay IDs to names via
  `ArtccConfigService.GetAccessibleStripBayById`, builds canonical
  command strings via `StripCommandTranslator`, and dispatches through
  `RoomEngine.RecordAndDispatchStrip`. Wire-format wrapper DTOs
  match vNAS messaging/Commands/ enum layout.

## Yaat.Client strip view

The **embedded Strips tab** in Yaat.Client subscribes to
`FlightStripsStateChanged` and `StripItemsChanged` broadcasts,
reconciles via `ReconcileFullState`/`ReconcileItems`, and emits every
user action as a canonical command through `_sendCommand`. Supports
drag/drop, keyboard shortcuts, and offset/offset-reverse annotation.

### Strip drag mechanics

Strip drag in `VStripsView.axaml.cs` is a **pointer-capture gesture, not
`DragDrop.DoDragDropAsync`**. HTML5 drag-and-drop on Avalonia.Browser is
throttled to a few Hz and rejected outright on Firefox, and Windows
throttles `DragOver` to roughly 30 Hz, so the view tracks the pointer
itself and moves a ghost plus animated gap preview every frame. The
invariants below are load-bearing; each has a regression test in
`VStripsDragGestureTests`.

- **Capture on the view, never on the strip or its presenter.** Hiding a
  captured element releases capture. `StartPointerDrag` orders: capture →
  hide the source presenter → initial preview (`animate: false`, same
  frame as the hide) → ghost → `Focus()` (so Esc cancels).
- **Go `Idle` before releasing capture.** `CancelDrag` and `CompleteDrag`
  set `_dragState = Idle` *before* `Capture(null)`, because the view's own
  release echoes `PointerCaptureLost`, whose handler calls `CancelDrag`
  again and must see the drag as already over.
- **Resolve drop targets with `InputHitTest`, never `e.Source`.** Capture
  retargets `e.Source` to the captured element; hit-testing is
  capture-independent.
- **A mid-drag `SelectedBay` switch (bay-hover preview) rebuilds every rack
  container.** The presenter cache, preview transforms, and the hidden
  source's `IsVisible=false` die with the old containers, so returning to
  the origin bay would resurrect a visible copy of the dragged strip.
  `OnSelectedBayChangedDuringDrag` re-hides the fresh container (posted at
  Loaded priority) and re-targets `_draggingSourcePresenter`.
- **Gap preview is composition-only.** Presenters at or past the insertion
  index carry animated `TranslateTransform`s (no layout pass);
  `BuildUnshiftedBands` subtracts each transform's *current* Y so band
  math stays exact mid-animation. Drop and cancel clear the preview with
  `animate: false`, or the transforms survive into the optimistic reorder.
- **Drop settles before dispatch.** The ghost flies into the gap (~130 ms)
  before `MoveStripAsync` runs, and `_isSettling` blocks new presses in
  that window.
- **A drop is one move command per strip type.** `DispatchDropAsync` calls `MoveStripAsync`, which emits `STRIP`, `HSM`, `SEPM` or `BLANKM` by id and moves the strip optimistically; a blank is moved like the rest, never re-created, so it keeps its id, text and ink. A drop with no slot (an index of null) sends no index for `STRIP` and `BLANKM`, which append.
- **Drop slot is vStrips' rule, not a half-strip midpoint.** Racks render
  bottom-up (strip 0 at the bottom). `ComputeDropIndexFromBands`: a pointer
  anywhere in strip i's full band (the bottom slot is the whole bottom
  strip) inserts at i, so that strip and everything above it slide up; the
  empty space above the stack appends (the top); anywhere below strip 0
  inserts at 0. Hysteresis is measured from the band edge between the two
  indices.
- **Release outside every target returns the strip.** `CompleteDrag` with
  a `None` target plays `ReturnGhostToSourceAsync` (the ghost flies back
  to the source slot, nothing is dispatched) instead of dropping the ghost.
  The flight is skipped when the source rack is not shown (printer
  carousel, other bay). Esc (`CancelDrag`) still cancels at once with no
  flight.
- **The press or drag belongs to the pointer that made it (YAAT-3650).** A
  move, lift or capture loss from any other pointer leaves the press and the
  live drag alone, and a press by another pointer during a drag is ignored.
  A mouse press or drag, and a pen's in the printer queue, is never cancelled by fingers; in the bays a pen never presses a drag (it inks, see Strip ink), and fingers landing during its stroke are held and ignored until all lift.
- **A touch-display Mac drags as an emulated mouse.** Avalonia.Native reports `PointerType.Mouse` for a finger there, and AppKit's moves carry no held-button flag (`[NSEvent pressedMouseButtons]` ignores touch), so a drag must start from the first contact. `MovePress` and `MoveDrag` cancel on a buttonless move only when the gesture's earlier moves reported the left button held (the `_heldButton` `HeldButtonLatch` in `Input/`, its `ReleasedElsewhere`, shared with the other drags): a real mouse whose release was lost, or one released while the right button is held, still cancels, and a gesture whose moves never carry the flag keeps going. The long-press needs no touch pointer (see below), so a finger there opens the menus too; the two-finger pan and pinch need touch pointers, and the trackpad-style magnify event stands in for the pinch.
- **A mouse's left button long-presses too.** `StripPressGesture.CanArm` no longer excludes a mouse: a left press held still for 500 ms on a strip or empty rack space opens the strip or empty-rack menu (not inside an annotation box, not with Shift or Alt), and a move past the mouse's 2 px drag threshold cancels it. `IsPrimaryPress` (touch, pen, or the mouse's left button) arms it; a middle, back or forward press arms nothing and ends a pending one, and a right-press while the left is held cancels it so only the right-click menu opens.
- **A tap on empty rack space clears the selection.** `ArmLongPress` records the press (`_emptyRackTapPointerId`); `TrackEmptyRackTap` ends the tap once the pointer passes its type's drag threshold, and the lift (`ClearSelectionOnEmptyRackTap`) sets `SelectedStrip` to null for every pointer type. A pan, a long-press menu or a drag keeps the selection.
- **A trackpad or touch-display Mac pinch zooms the racks.** `OnRacksMagnify` (`PointerTouchPadGestureMagnifyEvent`) multiplies the zoom by 1 + `Delta.X` about the pointer through `ZoomRacksAbout`, clamped to the zoom buttons' range, and is ignored while two fingers pinch. The event has no end, so `IsZoomGestureActive` stays set until 300 ms after the last one (`MagnifyQuietTime`) and the zoom is saved once, as for the two-finger pinch.
- **A vertical wheel scrolls sideways racks sideways.** `OnRacksWheel` (tunnel phase, outside a drag) calls `TryScrollRacksSideways`: when the racks overflow only sideways and `|X| < |Y|`, the wheel moves them 50 px per notch (wheel down toward the right); horizontal wheels and racks that scroll downward keep the `ScrollViewer`'s own handling.
- **A second finger cancels the first finger's press or drag.** The strip
  returns to its slot, nothing is dispatched, and the long-press is dropped.
  The second contact needs no travel threshold. A finger already scrolling the
  racks joins the pinch: `EngageTwoFinger` captures it onto the view, which ends
  the `ScrollViewer` gesture's hold, and its stale position rebases the pinch on
  its next move.
- **Two fingers pan and pinch, wherever they land.** `TwoFingerGesture` (pure, `TwoFingerGestureTests`) tracks the contacts: the second is engaged, a third is ignored, and every finger stays owned, doing nothing, until all have lifted. After Esc (or another cancel) of a one-finger drag, a second finger cannot drag a strip.

  A finger that lands while a pen or mouse owns the press, or while a held contact (`Hold`, `IsHeld`, `Absorbs`) is down, is held apart: it never forms the gesture and never pans the racks (its press is handled, so a scrollbar thumb does not take it, and calls `PreventGestureRecognition()`, which keeps it from their scroll gesture).

  A lone finger already down when a pen stroke starts (a resting palm) is held from then on (`HoldRestingTouch`, `TwoFingerGesture.HoldSolo`): it is captured onto the view, which stops a pan it was already making.

  `ApplyTwoFingerStep` sets the zoom to the pinch scale times the zoom at the second contact (0.5 to 1.5, the zoom buttons' range) and scrolls the racks so the content under the fingers' previous midpoint lands under the new one. Gesture presses and lifts are handled, so a finger never focuses an annotation box.

  `VStripsViewModel.IsZoomGestureActive` holds while pinching, and the zoom is saved once when the pinch ends: the desktop's `StripsZoomPercent` preference, the browser's `localStorage` key `yaat.vstrips.zoomPercent` (through `BrowserStorage`), restored at start.

**Headless test protocol.** Drive the gesture through the real headless
mouse device (`window.MouseDown`/`MouseMove`/`MouseUp`), not hand-raised
routed events — those don't reproduce capture semantics. Pass
`RawInputModifiers.LeftMouseButton` on the mid-drag `MouseMove` calls of an ordinary mouse-drag test: a gesture whose moves carried the flag and then
stop carrying it cancels (the held-flag latch above), while one whose moves never carry it keeps going, as a touch-display Mac's does. A pen-ink test follows the same rule: a stroke's moves need the held flag only after one has carried it. The drop's
command dispatch arrives after the settle delay, so pump with
`WaitForCaptured` rather than asserting straight after `MouseUp`.

**In-view find (Ctrl+F).** The shared `FindController` (`src/Yaat.Client.Strips/Find/`)
drives a top-right `FindBarView`. `VStripsView` supplies a snapshot of the selected
bay's strips (racks left-to-right, each rack bottom-up) and a scroll-into-view callback;
`StripItemViewModel` implements `IFindableItem` (all non-empty `FieldValues`,
newline-flattened) and exposes `IsFindMatch`/`IsCurrentFindMatch` that
`FlightStripControl` binds to a cyan highlight (distinct from the yellow selection ring).
Search is scoped to the shown bay and refreshes on bay switch. Ctrl+F or the header zoom group's Find button (left of zoom-out) opens it with the input focused, F3/Shift+F3
(or Enter/Shift+Enter in the box) cycle matches, Esc closes. The same `FindController` /
`FindBarView` are reused by vTDLS — see [`vtdls.md`](vtdls.md).

**Auto-sorted racks in the view.** `ReconcileFullState` sets `StripRackViewModel.IsAutoSorted` from the broadcast's `AutoSortedRacks` (rack numbers equal `ItemIds` row positions, so no gap mapping).

The strip context menu ("Auto-sort this rack", a checkbox, after "Scan to" and before the Delete separator; absent for a printer strip) and the empty-rack menu (last item) send `VStripsCanonicalBuilder.BuildRackSort` with the opposite state; a full rack has no empty space to right-click, which is why the strip menu carries it too.

A sorted rack shows one "auto-sort on" banner at the visible top of the rack (a bottom banner would overlap the bottom strip). The banner sits in the rack template's `RackContent` grid, not in `RackStripsHost` (the drop maths reads that host's children), and `PinAutoSortBanners` holds it at the top of the viewport with a `TranslateTransform` driven from the racks scroll handler and layout updates, which carries zoom.

`OptimisticallyMove` places a drop into a sorted rack with the same `StripRackSort` the Sim uses, so the broadcast's `ReplaceAll` does not reshuffle.

**Sticky-bottom scroll.** `StickyScroll.PinnedBottomOffset` (pure, unit-tested) re-pins
the racks `ScrollViewer` to the bottom when a fresh strip grows the content while the
controller was already at the bottom, so the newest strip stays visible; scrolling up to
review older strips opts out until the controller returns to the bottom.

**Auto-focus on strip create.** When *this* client creates a half-strip
(`HSC`), a separator (`SEP`), or a blank strip (blank create), the new
strip's first editable field receives keyboard focus (text selected) so
the controller can type immediately — `h0` for a half-strip, the `sep`
label for a separator, annotation cell `1` for a blank. Each create method
arms a pending flag (`_pendingFocusOnNewHalfStrip` /
`_pendingFocusOnNewSeparator` / `_pendingFocusOnNewBlankField`) **before**
dispatch; the next `ReconcileItems` pass that constructs a new VM of the
matching category consumes it (`ConsumePendingFocus`) and sets
`StripItemViewModel.RequestFocusFirstCell`. `FlightStripControl` applies
the focus once in `TryApplyRequestedFocus` (`Dispatcher.Post` at `Loaded`
priority), called from both `OnAttachedToVisualTree` (rack realizes a new
container) and `OnDataContextChanged` (the printer carousel reuses one
control and swaps DataContext), guarded by a visual-root check so the
DataContext-set-before-attach ordering defers to the attach call.

The flag must be armed *before* dispatch because the server broadcasts the
new item (`StripItemsChanged` → `ReconcileItems`) before the `_sendCommand`
`InvokeAsync` completion resumes the create method's continuation — a flag
set after `await` is missed by that broadcast's reconcile (the cause of the
historical "half-strip focus never lands" bug). Flags are never armed for
remote/CRC-created strips, so focus is never stolen.

The same view is also served as a browser app at `/vstrips/` from
the yaat-server via the `tools/Yaat.VStrips.Web` WASM bundle, which
references only `Yaat.Client.Strips` and talks to the server through
its own SignalR `HubConnection`.

## Current-METAR bar

A collapsible METAR bar at the top of the strip view surfaces the active
training METAR to the strips audience (students on the browser app),
not just instructors/RPOs with a radar/METAR window.

- **Data path.** The room-wide `WeatherChanged` broadcast already carries
  the raw METAR strings. `IStripsTransport.MetarsChanged` exposes just
  that list to the strip view: `BrowserStripsTransport` subscribes to the
  `WeatherChanged` hub event (narrow `StripsWeatherDto` projection,
  registered in `YaatStripsHubJsonContext`); the desktop `ServerConnection`
  re-emits it from its existing `WeatherChanged` handler. `MetarsChanged`
  is named distinctly so it doesn't clash with `ServerConnection`'s richer
  `WeatherChanged` event.
- **Facility scope.** `FlightStripsConfigDto.UnderlyingAirports` carries the
  displayed facility's airports — resolved server-side by
  `ArtccConfigService.ResolveFacilityAirports` (a TRACON's
  `StarsConfiguration.InternalAirports`, or the union of its STARS areas'
  `UnderlyingAirports`), with the scenario's `PrimaryAirportId` folded in for
  a tower facility with no STARS. `VStripsViewModel.RebuildMetars` filters the
  room METARs to those airports (FAA↔ICAO matched via `MetarParser.ToIcao`),
  ordered with the primary airport first. Because the airport list rides on
  the per-facility config, the bar follows the facility switcher. With no
  resolvable airports it falls back to showing every loaded METAR.
- **No-weather default.** When connected with no weather loaded (empty METAR
  list), `RebuildMetars` synthesizes a standard default report per facility
  airport via `DefaultMetar.Build` (calm wind, 10SM, clear, 29.92) so the bar
  matches the desktop METAR panel instead of hiding. Gated on `IsConnected`,
  so a dropped connection leaves the bar empty rather than fabricating a stale
  report.
- **Join seed.** `RoomStateDto` doesn't carry METARs, so
  `TrainingHub.JoinRoom` calls `ITrainingBroadcast.SendInitialWeatherToClientAsync`
  (targeted at the joining connection, mirroring the strip/TDLS initial-state
  seed) so a client joining mid-scenario sees the METAR immediately. This
  benefits every client kind, not just the strips webapp.

## File map

One entry per file, grouped by project.

### Yaat.Client.Strips — WASM-clean strip layer (`src/Yaat.Client.Strips/`)

Foundation for the flight-strip view. Pure Avalonia + SignalR + CommunityToolkit.Mvvm — no Avalonia.Desktop, no Velopack, no file IO. The browser strips client (`tools/Yaat.VStrips.Web`) consumes only this assembly so its WASM publish closure stays free of Win32-only code. Yaat.Client.Core project-references Strips and exposes the shared types up to Yaat.Client.

```
Theming/
  Palette.axaml                 # The app palette: Dark and Light ThemeDictionaries of the Yaat* brushes (Surface, SurfaceRaised, ConsoleBackground, Border, Divider, Text, SubtleTextBrush, Accent, Success, Warning, Danger, ChipFill, ToggleOnFill, Link/LinkHover, the menu glyph families and context-menu keys). Merged by the desktop app and both web front-ends; views take its brushes as DynamicResource so a theme switch repaints them
  ThemeKeys.cs                  # Static: the palette's key names as constants (and the radar-menu class), so code paints by key rather than literal
  ThemeResources.cs             # Internal static: the one lookup of an application resource (a palette brush, a font size) for code that cannot use DynamicResource: Find, Require, RequireReachable, and Missing / WrongType, which log an error naming the key and return the exception to throw
  ThemeBind.cs                  # Static: binds a control property to a palette brush or a double resource (Brush / Double), resolved through the control so a theme-variant pin applies
  ThemePin.cs                   # Static: Dark (pins a single-theme surface such as the scope, ground and map canvases to Dark), RadarMenu (Dark plus the radar-menu class and RadarPalette) and FollowApp (clears a pin so an aircraft menu follows the app theme)
  RadarPalette.cs               # The pre-theming radar shades for the context-menu keys, merged by ThemePin.RadarMenu so radar menus and popups draw as before in every app theme
  Menus.axaml                   # Context-menu and flyout styles: row padding and height (UiMenuRowHeight), the type ramp (UiFontSizeSmall / UiFontSizeMenuHeader), the menu-header block, menu-section titles, hover/pressed fills, and the .radar-menu opt-outs

Logging/
  ConsoleLineLoggerProvider.cs  # ILoggerProvider that writes one text line per entry to Console.Out (browser DevTools console). Used by Yaat.VStrips.Web/Program.cs and AppLog.InitializeForBrowser.

Services/
  StripDtos.cs                  # StripItemType / StripItemDto / StripBayContentsDto / FlightStripsStateDto (ItemIds has one row per rack, so a row index is a rack number; AutoSortedRacks lists the auto-sorted racks per bay) / StripBayConfigDto / FlightStripsConfigDto — wire-format records for the strip surface. FlightStripsConfigDto carries the vNAS enableArrivalStrips / enableSeparateArrDepPrinters flags that drive the printer modal's carousel split.
  ClientProductTitle.cs         # Shared "(N) {FACILITY} - {product}[ (YAAT)]" tab/window/page title format for vStrips + vTDLS (desktop surfaces skip the YAAT suffix; browser pages include it).
  StripsTransportDtos.cs        # AccessibleFacilityDto (return of GetAccessibleFacilities / GetAccessibleTdlsFacilities; IsConsolidated marks a vTDLS parent page) + CommandResultDto (return of every strip command) + StripsWeatherDto (narrow WeatherChanged projection — raw METARs) + StripMetarEntry (parsed station + raw, for the METAR bar). Live here because the IStripsTransport surface returns/feeds them.
  NoStripsReason.cs             # Why a joined room has no strips to show (no scenario, or a position without strips), and the picker (NoStrips)
  IStripsTransport.cs           # Narrow contract VStripsViewModel depends on. IsConnected + transport-state events + StripsConfigChanged + FlightStripsStateChanged + StripItemsChanged + MetarsChanged (raw METARs for the current-METAR bar) + Get/RequestStrips RPC trio. ServerConnection (Core) and BrowserStripsTransport (here) both implement it.
  BrowserStripsTransport.cs     # WASM-side IStripsTransport. Owns its own HubConnection, wires JsonHubProtocol against YaatStripsHubJsonContext only, exposes auto-join helpers (FindRoomForMyCidAsync, JoinRoomAsync, SendCommandAsync, ConnectAsync, RoomAvailableForCid event) needed by tools/Yaat.VStrips.Web/MainView. Browser-only DTO subsets (BrowserRoomInfoDto, BrowserJoinRoomResultDto, BrowserScenarioLoadedDto, BrowserScenarioUnloadedDto) downscope the wire format so the WASM bundle ships only the fields the strip view reads.
  YaatStripsHubJsonContext.cs   # Source-generated JsonSerializerContext for the strip DTO subset. Inserted into the JsonHubProtocol resolver chain by both ServerConnection (alongside YaatHubJsonContext) and BrowserStripsTransport (alone).

ViewModels/
  VStripsViewModel.cs           # Root vStrips VM; manages strip bays, items, rack state. Ctor takes IStripsTransport + send-command delegate + Func<string>? getUserInitials. SendStripInkAsync sends one pen stroke; InkColourIndex is the picked pen colour. SavedBayIdForFacility is the host's saved bay lookup used by ChooseInitialBay.
  StripItemViewModel.cs         # Per-strip observable model: flight data, annotations, Ink (the decoded pen ink, cached per byte array)
  StripBayViewModel.cs          # Per-bay container: list of strips, visibility state
  StripRackViewModel.cs         # Rack (visual height) management per bay; IsAutoSorted mirrors the server's RACKSORT flag from each full-state broadcast
  StripPrinterViewModel.cs      # Auto-print on aircraft departure/arrival
  VStripsCanonicalBuilder.cs    # Build canonical strip commands from UI mutations (BuildRackSort: RACKSORT facility/bay/rack ON|OFF)

Find/                           # Shared in-view Find (Ctrl+F) — also reused by vTDLS
  IFindableItem.cs              # Row contract: GetFindText() + IsFindMatch/IsCurrentFindMatch flags. Implemented by StripItemViewModel and TdlsItemViewModel.
  FindMatcher.cs                # Pure matcher: whitespace-tokenized, case-insensitive AND over GetFindText().
  FindController.cs             # ObservableObject driving one view's find: query/visibility, match set (tracked by reference), Next/Previous/Close/Refresh + scroll-into-view callback. No Avalonia dep — unit-tested.

Ink/                            # Namespace Yaat.Client.Ink
  StripInkStrokeBuilder.cs      # Pen samples to one vNAS ink stroke: StripInkSample, StripInkSpace (the strip's coordinate space), StripInkPalette (black, red, green, blue), StripInkStrokeBuilder. Pure, unit-tested

Views/Find/
  FindBarView.axaml(.cs)        # Shared find-bar overlay (query box, match counter, ◀ ▶ ✕). DataContext is a FindController; hosted by VStripsView and VTdlsView.

Input/
  HeldButtonLatch.cs            # Struct (namespace Yaat.Client.Input) shared by the drag handlers, `VStripsView` among them: Reset at press, ReleasedElsewhere per move is true for a buttonless move only when the gesture's earlier moves reported the held button, so a touch-display Mac's flagless moves never end a drag.

Views/VStrips/
  VStripsView.axaml(.cs)        # Embedded vStrips UserControl. Pointer-capture strip drag (no OS DnD): display-rate ghost + animated drop-preview gap with index hysteresis, Esc cancel, wheel scroll + edge autoscroll mid-drag, drop-settle animation. Also hosts the FindBar overlay (Ctrl+F or the header's Find button, scoped to the shown bay), sticky-bottom rack scroll, the "Auto-sort this rack" menu item and the pinned top "auto-sort on" rack banner (PinAutoSortBanners).
  TwoFingerGesture.cs           # The touch contacts of the two-finger pan and pinch, free of Avalonia pointer events so they unit-test without a touch device: the first finger is solo, the second engages the gesture with no travel threshold, a third is ignored; each move reports the fingers' midpoint travel and the spacing ratio since the second contact. A finger landing while a pen or mouse owns the press is a held contact (Hold, IsHeld, Absorbs): it, and every finger landing while it is down, is ignored; HoldSolo makes a lone finger already down a held contact when a pen stroke starts. Used by VStripsView.
  StripPressGesture.cs          # The pointer-type decisions of a strip press, free of Avalonia pointer events so they unit-test without a touch device: drag threshold per pointer type (2 px mouse, 10 px touch and pen) and the long-press (500 ms; touch, pen and a mouse's left button) that opens the same menu a right-press opens (skipped with Shift or Alt, and inside an annotation TextBox for a finger or mouse; a pen arms there too where it inks over the box, a bay strip: CanArm and Press take penInks). ILongPressScheduler is the timer seam (DispatcherLongPressScheduler in production). Used by VStripsView.
  StickyScroll.cs               # Pure decision for the racks ScrollViewer sticky-bottom behavior — re-pin to bottom when content grows while the user was already at the bottom. Unit-tested.
  VStripsView.Ink.cs            # Pen ink in VStripsView: the strip menu's PEN INK colour row, the pen capture that writes and sends a stroke (a pen never drags in the bays; the eraser end, a mouse, Shift and Alt ink nothing) and the callout above a strip that refused one
  StripInkLayer.cs              # Draws a strip's decoded ink over it (quadratic curves, round caps, pressure width), then the sent strokes awaiting their echo (SentStrokes, removed one by one) and the LiveStroke being written; in FlightStripControl, no hit testing, the half strip's grey half takes none
  FlightStripControl.axaml(.cs) # Custom control rendering CRC-matching strip visuals (cream cells, barcode, handwriting, offset, disconnected ✗, selection ring, cyan find-match highlight, the ink layer); commits edited cells to its IFlightStripHost ancestor; IsAuthoring is the Flight Strip Editor mode
  IFlightStripHost.cs           # What FlightStripControl commits annotations, half-strip cells and separator labels to; VStripsView and the Scenario Editor's FlightStripEditorWindow implement it
  InlineTextEditPopup.axaml(.cs) # Shared popup editor for annotations, half-strip lines, separator labels

Resources/Fonts/                # JetBrainsMono-Regular.ttf, JetBrainsMono-Bold.ttf, JetBrainsMono-Italic.ttf, JetBrainsMono-BoldItalic.ttf, OFL.txt — embedded for cross-platform monospace consistency (Inter doesn't column-align); italic variants are needed so annotation cells (FontStyle=Italic + FontWeight=Bold) render real bold on WASM where Segoe Script / Lucida Handwriting aren't available

AppBuilderExtensions.cs         # WithJetBrainsMonoFont() — registers the embedded font collection at avares://Yaat.Client.Strips/Resources/Fonts. Called by tools/Yaat.VStrips.Web/Program.cs.
AppBuilderExtensions.cs         # WithYaatFonts() — Inter plus WithJetBrainsMonoFont(), the one call every host makes: Yaat.Client `Program`, both `.Web` front-ends and the UI and render test hosts. A host that skips it leaves `MonoFont` falling through to the system fallback, or to the headless stub font in tests.
```

### Yaat.VStrips.Web — Browser strip client (`tools/Yaat.VStrips.Web/`)

WebAssembly Avalonia client for flight strips. Hosted by yaat-server at `/vstrips/` so users open it in any browser without an install. References only Yaat.Client.Strips (no Avalonia.Desktop, no Velopack, no file IO) so the WASM publish closure stays small. Identity (CID, initials, ARTCC) flows in via URL query — first-time visitors fill a landing form that redirects with the params filled in.

```
Program.cs                       # Entry point. Wires SimLog to ConsoleLineLoggerProvider (browser DevTools console). Stores window.location.search + window.location.origin on App so MainView can decide live-connect vs. offline spike.
App.axaml(.cs)                   # XAML app root. Holds LocationSearch/LocationOrigin static strings populated by Program.Main.
MainView.axaml(.cs)              # Root view. Hosts VStripsView, handles auto-join via BrowserStripsTransport, surfaces the missing-identity landing form, saves the bay zoom to localStorage (once per pinch) and restores it at start, saves the selected bay per facility, rejoins the room after a reconnect and refreshes the session cookie while the connection is down.
BrowserStorage.cs                # JSImport wrapper over the browser's localStorage (GetItem, SetItem); holds the saved bay zoom ("yaat.vstrips.zoomPercent") and the saved bay per facility ("yaat.vstrips.bay.{facilityId}").
wwwroot/index.html               # WASM host page; loaded by yaat-server's static-file middleware at /vstrips/.
wwwroot/main.js                  # Boot script — passes window.location.search + origin into the WASM Main args.
wwwroot/app.css                  # Page chrome (status footer, landing form) and the touch rule (touch-action none, no long-press callout, no text selection, no overscroll) that keeps the browser from scrolling or zooming the page under a drag (vTDLS's app.css carries the same rule).
runtimeconfig.template.json      # net10.0-browser runtime config (JsonSerializerIsReflectionEnabledByDefault=true so SignalR JoinRoom works in WASM).
test/smoke.mjs                   # Headless WASM smoke test (Playwright).
test/live.mjs                    # Live-server smoke test against a running yaat-server instance.
test/touch-webkit.mjs            # Headless WebKit touch check (Playwright, iPad Pro 11 profile) of the vStrips and vTDLS apps: tap, 10 px touch drag, long-press menus, no page scroll or zoom under a drag, pan from a strip or its annotation box, rack scroll from empty space (starts after about 5 px), a second finger returning a dragged strip, two-finger pan and pinch (zoom saved in localStorage), and a finger already scrolling the racks joining a pinch. Its drag check runs only after a tap, so a first-ever drag is covered by `VStripsDragGestureTests` instead. Screenshots under .tmp/wk/. Rig lessons: the long-press menu opens below the press point and the right-click menu above it; a mouse press on a clipped bay button scrolls the bay bar into view, which can fake a scroll check; hand-built PointerEvents have an empty `getCoalescedEvents()` and trip Avalonia.Browser on ink strokes, so prefer trusted CDP touch in Chromium (834x1194, hasTouch, not mobile). Run npm install in test/ once, publish both web projects into the server's wwwroot (dotnet publish tools/Yaat.VStrips.Web -c Release, and tools/Yaat.VTdls.Web), build the server, and start it from src/Yaat.Server with ASPNETCORE_URLS=http://localhost:5131, ASPNETCORE_ENVIRONMENT=Development and Yaat__Auth__RequireVatsimAuth=false, its output to a log under .tmp: node tools/Yaat.VStrips.Web/test/touch-webkit.mjs http://localhost:5131 (--explore stops after the first screenshots).
```

### Yaat.Sim (`src/Yaat.Sim/`)

Paths are relative to `src/Yaat.Sim/`.

```
# Simulation/Strips/ — flight-strip state + command/tick logic, engine-owned (SimulationEngine.Strips, SimulationEngine.Strips.cs)
FlightStripState.cs            # The strips, the bay/rack layout and the two printer queues for one run. A fresh engine starts empty and the
                               # snapshot's server section carries it across a rewind, a restore or a reconstruction, so every run kind has the
                               # same strips at the same second. Mutations funnel through StripMutations under the single Gate lock
                               # (moves touch Items + source rack + dest rack together); Items/Bays are concurrent collections for read-only
                               # enumeration only. StripItemRecord: one strip (id, aircraft id, type, offset, field values, facility/bay/rack/index, pen ink).
                               # Changes (StripChangeTracker) records what StripMutations touched since the host's last drain — transient, not
                               # snapshotted, cleared by ClearSession alongside the session state. AutoSortedRacks (bay id + 0-based rack): the racks
                               # kept sorted by RACKSORT — bay layout, so ClearSession keeps it and Reset clears it.
StripRackSort.cs               # Pure rack order for an auto-sorted rack (StripRackSortEntry, StripRackSort.Sort / IsAirlineShaped): tails then airline
                               # callsigns A-Z top-down, keyless strips at the segment bottom, separators fixed; shared with the client's optimistic drop
StripItemType.cs               # What a strip item is: a printed departure/arrival strip, one of the four separator styles, half of a split strip, or a
                               # blank — the vStrips wire numbering; StripItemRecord.Type stores it as an int so the schema doesn't move when this enum
                               # gains a member
StripInk.cs                    # A strip's pen ink: StripInk (immutable stroke list, MaxStrokes 64, MaxPointsPerStroke 512), StripInkStroke, StripInkPoint;
                               # value equality over the lists. The one home of the ink; bytes exist only at the edges (StripInkCodec)
StripInkCodec.cs               # StripInk <-> the vNAS Annotations bytes (raw DEFLATE): Encode, and a Decode that never throws on hostile input
                               # (1 MiB inflate cap, bounded varints, version/count/truncation checks) and returns StripInkDecodeResult(Ink, Error)
StripChangeTracker.cs          # The broadcast seam for FlightStripState: StripChangeSet (ChangedItemIds, FullState — what the host broadcasts from) and
                               # StripChangeTracker itself (MarkChanged/MarkFullState; Drain takes everything accumulated and resets).
                               # IStateChangeConsumer.OnStripsChanged (Spine/IStateChangeConsumer.cs) is the interface both IActionHost and IHostConsumers
                               # share, so the router (after every routed action) and the post-physics StateChanges spine step (for what the tick steps
                               # produced) each reach it once. Transient — never snapshotted, cleared by FlightStripState.ClearSession.
StripMutations.cs              # Stateless strip mutation helpers (create/move/annotate/delete/print-queue logic) over FlightStripState, holding Gate for
                               # every multi-slice update and recording what changed into FlightStripState.Changes; shared by StripCommandHandler, the
                               # engine's auto-print hooks (SimulationEngine.Strips.cs) and StripRequests. MintStripId draws a manual request's id
                               # (ARRIVAL_{callsign} fixed; STRIP_{callsign} when free, else a hex-suffixed duplicate); NewScanStripId draws a SCAN copy's
                               # id; IsSeparatorType is the shared predicate for the four separator styles. SetRackAutoSort / ResortRackIfAuto: the
                               # RACKSORT flag and the one re-sort every row-writing mutation ends in; MoveStripToBayRack returns the slot it inserted at.
                               # AppendInk: one pen stroke onto a strip (caps and refusals, see Strip ink), the RecordedStripInk applier
StripCommandHandler.cs         # Single dispatch point for every canonical strip verb (STRIP, SCAN, STRIPD, STRIPO, AN, HSC, HSA, HSD, HSM, HSO, HSS, SEP,
                               # SEPD, SEPE, SEPM, RACKSORT, BLANK, BLANKD, BLANKM) against the engine's Strips, on every run kind. StripApplyResult(Result, StripId): the verdict, and
                               # for a creating verb (SEP/HSC/SCAN/BLANK) the id it minted or reused — the ArmTable strip arm bakes a non-null one onto the
                               # record so replay creates the item under the same id
StripRequests.cs               # The manual "Request Strip" body: StripRequestPlan (aircraft/scenario/facility/format/ETA) + ResolveStripRequest (the
                               # training-hub form vs. a CRC facility's departure request resolve the same plan) + PrintRequestedStrip (the
                               # RecordedStripRequest applier — an ARRIVAL_ id reprints and requeues, a STRIP_ id prints nothing if the engine already
                               # holds it) + IsArrivalCandidate + ResolveAirportPosition (ETA reference point)

# Authoring/Strips/ — the strip editor's model: strip steps read from and written to a scenario aircraft's presets (tests in tests/Yaat.Sim.Tests/Authoring/Strips/)
Authoring/Strips/StripStep.cs           # StripStep: one strip step (kind, time offset, preset id, bay, annotation box and text, half-strip lines; an external step's source text, condition, derived time, AtOrAfter, AppliesHere, CannotPreview, PresetIndex, FiresDeferred, TargetKey, TargetsOtherStrip)
Authoring/Strips/StripStepKind.cs       # StripStepKind: one preset strip command each (Move, Annotate, Offset, Delete, the six half-strip kinds) plus Other, which the editor shows but never writes
Authoring/Strips/StripBox.cs            # StripBox: the closed set of annotation boxes in their canonical, written and label spellings; FromCanonical
Authoring/Strips/StripCommandText.cs    # TryFormat writes a step as its one preset command; IsArrival / ArrivalStripId decide the arrival forms by the engine's own rule; MaxHalfStripUserLines
Authoring/Strips/StripPresets.cs        # Read → owned and external steps of an aircraft's presets; Write → the new preset list, owned block replaced and everything else kept
Authoring/Strips/StripCallsignRename.cs # Rename(scenario, old, new) / Rename(scenario, map) → the ARRIVAL_{callsign} / STRIP_{callsign} ids and HSO / HSS / HSD / HSM keys named by an old callsign, rewritten in every aircraft's presets; called inside the rename's undo step
Authoring/Strips/StripPrintSource.cs   # Resolve → what an aircraft's strip prints and from where (StripPrintSourceKind: FlightPlan, DaPreset, FpPreset, None); FindFilingPreset reads a DA, FP or VP as the scripted route does, its time by SimulationEngine.WaitPayloadFiringSecond; UndrawnBeacon
Authoring/Strips/StripSpawnPlacement.cs # Set / Get / Clear / Prune: an aircraft's spawn bay in Scenario.FlightStripConfigurations
Authoring/Strips/StripViewAtTime.cs     # The strip editor's view at a time: owned and applying external steps folded in the engine's firing order over the StripStart (StripView, StripViewLocation); Applied, FiringOrder, FiresLast, FiringTime (public)
Authoring/Strips/HalfStripViewAtTime.cs # The half-strip's view at a time: owned and applying external half-strip steps folded by HalfStripState (HalfStripView)
Authoring/Strips/HalfStripState.cs      # One aircraft's half-strip as its owned half steps move it, judged as the handlers do; the judge StripChecks and HalfStripViewAtTime share
Authoring/Strips/StripCheckInputs.cs    # StripCheckInputs: ARTCC config, student callsign and position type, primary airport; From(SimScenarioState) for the engine, From(Scenario, ArtccConfigRoot?) for the editor
Authoring/Strips/StripSpawnDefault.cs   # Resolve → the StripSpawnTarget of an aircraft (configured bay, else the default by student position type; arrival printer for an arrival); IsDepartureStripAircraft / IsDepartureScenarioAircraft; IsArrivalPrintDue; DefaultText; shared by the engine's print paths and the editor
Authoring/Strips/StripSpawnTarget.cs    # StripSpawnTarget: Kind, Bay, Rack, FacilityId, ShowDestination, IsConfigured; Destination is the editor's wording; None
Authoring/Strips/StripSpawnTargetKind.cs # StripSpawnTargetKind: None, Bay, DeparturePrinter, TakeoffRollBay, ArrivalPrinter, ArrivalStripsOff
Authoring/Strips/StripPreconditions.cs  # The refusals StripCommandHandler and StripChecks share: MustBeInBay, ResolveMoveDestination, ResolveBay, CommandTargetableBays, RackOutOfRange, LineCapError, IsFullStripId
Authoring/Strips/StripChecks.cs         # Check(scenario, aircraft, inputs) → ScenarioEditIssue list: the owned steps replayed over the strip's start and judged by StripPreconditions, plus the arrival, takeoff-roll and spawn-placement notes; run by ScenarioEditChecks
```
