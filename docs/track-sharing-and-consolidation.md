# Track Sharing, Pointouts & the Consolidation Hierarchy

> Read this before touching `ConsolidationEngine`, `ConsolidationState`, `AircraftStarsState.SharedState`, `AircraftEramState`,
> `StarsPointout`, `EramPointoutState`, the consolidation bodies (`SimulationEngine.Consolidate` / `Deconsolidate` /
> `TransferTracksForConsolidation` in `SimulationEngine.Consolidation.cs`, `ConsolidationRedirect`), or the `StarsConsolidation` CRC topic. This is the
> multiplayer scope-sharing layer that sits **on top of** the TRACK/DROP/HO/ACCEPT ownership state machine.

## Scope: two layers, not one

There are two distinct layers and this doc owns only the upper one.

- **Ownership state machine** — *who is tracking a target.* `AircraftTrack.Owner` / `HandoffPeer` / `Pointout`, mutated by
  `TrackEngine` (TRACK, DROP, HO, ACCEPT, CANCEL HO, POINTOUT, scratchpad, temp alt, …). These commands bypass `CommandDispatcher`
  entirely — see [command-pipeline.md](command-pipeline.md) (the track-command bypass section) and
  [command-handlers.md](command-handlers.md). Scenario **presets** reach `TrackEngine` the same way: an immediate `HO 2B` routes
  through `SimulationEngine.TryDispatchImmediateTrackPreset`, and a conditional `AT FIX HO 2B` is flagged on its `CommandBlock`
  (`HasTrackCommand`) and dispatched by `SimulationEngine.ProcessTriggeredTrackBlocks` when the trigger fires — never through
  `CommandDispatcher.ApplyCommand`'s no-dispatcher-arm (`default:`) arm (see [command-handlers.md](command-handlers.md), Triggered re-dispatch).
  The ownership and pointout commands infer the *acting* position from the track itself —
  the current `Owner` for HO/DROP/CANCEL/POINTOUT-initiate, the `HandoffPeer` for ACCEPT, the pointout `Recipient` for OK/PORJ, the
  pointout `Sender` for PORT — rather than checking the issuer's resolved identity (the `AS` prefix / active position /
  `StudentPosition` default). So an RPO ghosting many positions never needs `AS` for these. The exceptions still require an identity:
  TRACK (claims an *unowned* track, so there is no track state to infer from) and the no-arg `PO` (needs the issuer's position to tell
  an acknowledge from a retract).
- **Scope-sharing layer (this doc)** — *how attended positions absorb unattended ones, and how display state is shared between
  positions.* The TCP consolidation hierarchy, manual consolidation overrides, full-consolidation track transfer, handoff
  redirection, per-track shared display state, and STARS/ERAM pointouts.

Wire/broadcast plumbing (per-connection `CrcClientState`, the topic catalog, the WebSocket lifecycle, `CrcVisibilityTracker`) lives
in [crc-display-state.md](crc-display-state.md). The aircraft satellite objects (`AircraftTrack`, `AircraftStarsState`,
`AircraftEramState`) and the snapshot DTO tree are owned by [aircraft-data-model.md](aircraft-data-model.md) and
[snapshots-and-replay.md](snapshots-and-replay.md); this doc cross-links to them rather than redrawing them. Server room/hub
structure is in [server-rooms-and-hub.md](server-rooms-and-hub.md).

## Where the code lives (cross-repo map)

The consolidation **algorithm** is pure and lives in `Yaat.Sim`; the **server** files are thin wrappers that supply the
attended-position predicate, the manual-override store, and the CRC broadcast.

| Concern | File | Repo |
|---|---|---|
| Consolidation algorithm (walk-up / walk-down + manual-override pass) | `src/Yaat.Sim/Simulation/ConsolidationEngine.cs` | yaat |
| Manual-override store (room-scoped, thread-safe) | `src/Yaat.Sim/Simulation/ConsolidationState.cs` | yaat |
| TCP value type (hierarchy via `ParentTcpId`) | `src/Yaat.Sim/Tcp.cs` | yaat |
| Track ownership + STARS pointout state | `src/Yaat.Sim/AircraftTrack.cs`, `src/Yaat.Sim/StarsPointout.cs`, `src/Yaat.Sim/StarsPointoutStatus.cs` | yaat |
| Per-TCP shared STARS display state | `src/Yaat.Sim/AircraftStarsState.cs`, `src/Yaat.Sim/StarsTrackSharedState.cs` | yaat |
| ERAM display state + ERAM pointouts | `src/Yaat.Sim/AircraftEramState.cs`, `src/Yaat.Sim/EramPointoutState.cs` | yaat |
| Pure track-command logic (pointout accept/reject/retract) | `src/Yaat.Sim/Commands/TrackEngine.cs` | yaat |
| World-level override snapshot capture/restore | `src/Yaat.Sim/Simulation/SimulationEngine.cs` (`CaptureServerSnapshot` / `RestoreServerSnapshot`) | yaat |
| Override snapshot DTO | `src/Yaat.Sim/Simulation/Snapshots/ServerSnapshotDto.cs` (`ConsolidationOverrideDto`) | yaat |
| Facility-scoped algorithm wrappers (`GetConsolidationItems`, `GetConsolidationOwner`, `IsAutoConsolidation`) | `src/Yaat.Sim/Data/Vnas/ArtccConfigResolver.cs` | yaat |
| Server config-service facade | `../yaat-server/src/Yaat.Server/Data/ArtccConfigService.Consolidation.cs` | yaat-server |
| Attended-position registry + CRC-control test | `../yaat-server/src/Yaat.Server/Data/PositionRegistry.cs` | yaat-server |
| `CONS` / `DECON` command handlers + track transfer | `../yaat-server/src/Yaat.Server/Simulation/RoomEngine.cs` | yaat-server |
| Handoff / point-out consolidation redirect | `src/Yaat.Sim/Commands/ConsolidationRedirect.cs` (`TryRedirect`; the attendance answer is the host's) | Yaat.Sim |
| Auto-accept suppression for CRC-controlled targets | `src/Yaat.Sim/Simulation/SimulationEngine.TrackAutomation.cs` (`TickAutoAccept`, `TickDelayedHandoffs` — the `Attendance` gate; `TrackEngine.IsHandoffPeerControlledByCrc` is the shared check) | yaat |
| `StarsConsolidation` topic broadcast | `../yaat-server/src/Yaat.Server/Simulation/CrcBroadcastService.cs` (`BuildConsolidationData`, `BroadcastStarsConsolidationAsync`) | yaat-server |
| DTO mappers (shared state, STARS/ERAM pointouts, consolidation item) | `../yaat-server/src/Yaat.Server/Simulation/DtoConverter.cs` | yaat-server |
| CRC-side consolidate/deconsolidate + cleanup | `../yaat-server/src/Yaat.Server/Hubs/CrcClientState.Stars.cs`, `CrcClientState.Session.cs` | yaat-server |

## The TCP hierarchy and the consolidation algorithm

A `Tcp` (`Tcp.cs:5`) is `record Tcp(int Subset, string SectorId, string Id, string? ParentTcpId)`. The facility's TCP tree is a
forest expressed by `ParentTcpId` back-references — each TCP names its parent (or `null` if it is a root). The facility-level flag
`StarsConfiguration.AutomaticConsolidation` (read via `ArtccConfigRoot.IsAutoConsolidation`, `ArtccConfigResolver.cs:1139`) decides
whether unattended TCPs fold into their attended ancestors automatically.

`ConsolidationEngine.GetConsolidationItems(allTcps, autoConsolidate, isAttended, manualOverrides?)`
(`ConsolidationEngine.cs:19`) returns one `ConsolidationItem(Tcp, Owner, Children, BasicConsolidation)` per TCP. `isAttended` is
injected by the server as `tcp => PositionRegistry.IsPositionAttended(tcp, roomId)` so the algorithm stays free of server state.

Two graph walks do the work:

- **`ResolveOwner`** — walk **UP** from a TCP until an attended TCP is found; that attended TCP is the owner. Each hop checks, in
  order: a **manual override** on the current TCP (hop to its receiving TCP and re-evaluate), **attendance** (that TCP is the
  owner), then the natural **`ParentTcpId`** link. Overrides are consulted at *every* hop, not just on the starting TCP, so a
  descendant of an overridden non-leaf follows the override into the receiver rather than resolving to its natural attended
  ancestor — which is what keeps `Owner` in agreement with the `Children` lists the second pass builds (see below). Chained
  overrides (`1F → 1G`, `1G → 1X`) resolve through to the final receiver. When `autoConsolidate` is off, natural folding doesn't
  occur, but the natural-parent climb still runs so an *ancestor's* override can be discovered (issue #357 — a descendant of an
  overridden non-leaf follows the override even with auto off): an attended TCP reached naturally is **not** returned as owner —
  only the query start itself or an override receiver counts — and the walk stops at an unattended override receiver rather than
  continuing up the receiver's own chain (nobody works that airspace → `null`). Cycle-guarded with a visited set, which also
  bounds override chains that loop back on themselves.
- **`CollectConsolidatedDescendants`** — walk **DOWN** the children index (`childrenOf`, keyed by
  parent id) from an attended TCP, stopping at any child that is itself attended (it owns its own subtree). Optionally skips ids in
  an `excludeIds` set (used for manual overrides — see below).

### CRC ownership conventions (load-bearing)

These conventions are baked into the item shape and must be preserved:

- **`Owner == null` does NOT mean "unowned."** It means *this TCP is the root / owns itself (attended).* `Owner != null` means the
  TCP is consolidated under that owner. When `ResolveOwner` returns the TCP itself, the engine normalizes `Owner` to `null`.
- **Self is excluded from the `Children` list.** CRC injects the controller's own TCP (`OurTcp`) into the consolidated set
  automatically, so the engine filters `c.Id != tcp.Id` (`ConsolidationEngine.cs:70`) to avoid a duplicate.
- **When `autoConsolidate` is off**, no TCP folds into an attended ancestor *naturally* — auto-computed `Children` stay empty and
  a TCP with no override in play gets `Owner = null`. Manual overrides apply on top, and they move whole blocks: a descendant of
  an overridden non-leaf reports the override receiver as its `Owner` (via the ancestor-override climb in `ResolveOwner`), in
  agreement with the receiver's `Children`.

**Same position, `TrackOwner.MatchesPosition`.** Two owners are the same position when their callsigns match, unless both carry a `FacilityId` and the facilities differ (a same-named position at another facility is someone else); a side with no facility still matches on callsign. Otherwise they match on facility + subset + sector.

Ownership checks in both repos use it; yaat-server's `CrcClientState.MatchesPosition` only wraps it with logging. A position's owner carries its config facility (a tower TCP carries its TRACON's). **Twin positions:** a vNAS config can list one callsign under two facilities (ZOA lists `OAK_TWR` and 40+ other tower callsigns under both NCT and O90).

They are different positions; a lookup by callsign alone (`AS`, a handoff to a callsign) prefers the twin in the entering controller's or student's facility, else the first in the config (user ruling 2026-09-28). The AI staffing recognises the student's position by callsign plus facility (`TrackOwner.IsSamePositionByCallsign`, which skips the shared-TCP match so a ground student does not suspend the AI tower).

A recorded CRC command with a scenario loaded is written `AS {code}` with the code `RoomEngine.SelectionCodeFor` returns (`RoomEngine.AsPrefixed`), the shortest that resolves back to that position: the bare TCP (or ERAM) code when that alone does, so earlier recordings replay unchanged; else the bare callsign when it resolves back and is listed in one facility only (`AS NCT_APP`, a position whose TCP another position shares); else `AS <callsign>@<tcp>` (`AS OAK_TWR@1O` outside the student's facility, `AS OAK_GND@3O` for a cab position sharing the student's TCP), a code checked to resolve to that position both with no hint and under the student's facility, so replay and the live path pick the right twin. With no scenario the bare `TrackResolver.AsPrefixCode` is recorded.

`GetConsolidationOwner` is the single-TCP version used by handoff redirection and auto-accept suppression. It builds the `byId`
index and defers to the same `ResolveOwner` walk the item build uses, so the two can never disagree.

## Manual consolidation overrides

`ConsolidationState` (`ConsolidationState.cs:7`) is a **room-scoped, thread-safe** store of manual overrides — one instance per
`SimulationEngine` (`SimulationEngine.cs:55`). It keys `_overrides` by the **sending** TCP id; each entry is
`ManualOverride(string ReceivingTcpId, bool IsBasic)`. A given sending TCP can be consolidated into exactly one receiver.

- `Consolidate(receiving, sending, basic)` writes `_overrides[sending.Id] = new(receiving.Id, basic)`. It **returns false and writes
  nothing** when the pair would consolidate a TCP into itself or close a loop (`1F → 1G → 1X → 1F`), walking the override chain up
  from the prospective receiver to check. This is the only path that *adds* an override, so rejecting here keeps every writer safe —
  see the cycle footgun below for why a loop is dangerous rather than merely meaningless. Callers must surface the rejection
  (`SimulationEngine.Consolidate` refuses with "Circular consolidation" — one body for live, replay and reconstruction, so a rejected
  `CONS` is rejected on every run kind; `CrcMultiFuncConsolidate` issues the typed `CONS` / `CONS+` through `RecordAndDispatch` and shows the router's refusal).
- `Deconsolidate(tcp)` removes the override keyed by that TCP (the sender).
- `RemoveOverridesInvolving(tcpId)` removes the override *keyed by* the TCP **and** every override whose `ReceivingTcpId` equals it
  (sender OR receiver) — called on position deactivation/disconnect (`ConsolidationState.cs:49`).
- `Clear()` wipes all overrides — called on scenario load/unload (`ScenarioLifecycleService.cs:378`, also via
  `SimulationEngine.cs:276`).
- `Restore(overrides)` replaces the whole set during snapshot restore.

**Basic vs Full** is the `IsBasic` flag. *Basic* consolidation only changes how the hierarchy is displayed/owned for new traffic;
*Full* additionally transfers existing tracks and redirects in-flight handoffs (see next section). The boolean inverts at the
command boundary — `con.Full` becomes `!con.Full` passed as `basic` (`RoomEngine.cs:1298`).

### The two-pass override build in `GetConsolidationItems`

Manual overrides require a second pass because moving a TCP under a *different* receiver affects both ends of the relationship:

1. **First pass**: every TCP's owner comes from the same `ResolveOwner` walk, so a TCP with its own override resolves to that
   override's receiver (or onward to whoever owns the receiver), and a TCP *without* one still follows an override found on an
   ancestor. Overridden senders are additionally collected into `manuallyOverriddenIds` and **excluded** from every auto-computed
   `Children` walk (passed as `excludeIds` to `CollectConsolidatedDescendants`) so a sender isn't double-counted under both its
   natural ancestor and its override receiver.
2. **Second pass**: for each override, find the receiving TCP's result, resolve its *actual owner*
   (`receivingResult.Owner ?? receivingResult.Tcp` — the override re-attaches to the attended owner of the receiver, **not
   necessarily the receiver itself**), and append the sending TCP plus its non-attended descendants to that owner's `Children`.

The two passes must stay in agreement: pass 2 pulls an overridden non-leaf's unattended descendants into the receiver's
`Children`, so pass 1's ancestor-override hop is what makes those same descendants report the receiver as their `Owner`. Removing
either half reintroduces a scope whose `Owner` and `Children` contradict each other — and the agreement must hold for **both**
values of the auto flag: issue #299 was the auto-on contradiction, issue #357 the auto-off one (the ancestor-override climb was
gated behind `autoConsolidate`, so descendants resolved `Owner = null` while the receiver listed them). The one deliberate
exception is an override into an *unattended* receiver under auto-off: the receiver's `Children` keep the sender block (the
explicit CONS stays visible) while the block's `Owner` is `null` — no attended owner exists, so handoff redirection and
auto-accept suppression correctly treat that airspace as unstaffed.

## Full consolidation: track transfer & handoff redirection

When a `CONS+` (Full) command fires, `SimulationEngine.Consolidate` (`SimulationEngine.Consolidation.cs`) records the override and then calls
`TransferTracksForConsolidation(scenario, sendingTcp, receivingTcpCode)` — the same body on live, replay and reconstruction. Whether a subsector is attended is read from `SimulationEngine.Attendance` (`Attendance.IsTcpAttended`), the recorded attendance, so a replay spares the same subsectors the live session did. That method walks the world snapshot and:

It first resolves the **block of TCPs moving with the sender** via
`ConsolidationEngine.GetConsolidatedDescendants(allTcps, sendingTcp, isAttended, overrides)` — the sender plus every descendant that
is neither independently attended nor carrying its own override. Combining a sector takes its whole slice of airspace, subsectors
included, so a track owned by an unattended subsector transfers too. Matching the sender alone would strand those tracks on a
position that no longer works that airspace. Both walks then match **by `(Subset, SectorId)` value** against that set:

- **Transfers tracks**: any aircraft whose `Track.Owner` matches a moving TCP has its `Owner` reassigned to the receiving owner.
- **Redirects in-flight handoffs**: any aircraft whose `Track.HandoffPeer` matches a moving TCP gets `HandoffRedirectedBy` set to
  the original peer and `HandoffPeer` reassigned to the receiving owner. When the receiver already owns the track (same position,
  after the transfer above), the handoff is cleared instead (`HandoffPeer`, `HandoffRedirectedBy`, `HandoffInitiatedAt` null) and
  not counted as redirected.

**No handoff to oneself.** Every path that sets a handoff refuses one whose recipient is the track's owner's position, TCP included
(`TrackOwner.MatchesPosition`): positions sharing a TCP (a tower cab's GND, TWR and DEL) hand off by coordination, never by a
STARS/ERAM handoff.
`TrackEngine.ApplyHandoff` (every branch, the redirected recipient included) fails with `<callsign> is already owned by <owner>`,
`HOALL` to one's own position fails with `Cannot hand off to your own position <tcp>` and skips tracks the target already owns,
the consolidation transfer clears as above, and `TickDelayedHandoffs` drops a scenario handoff to the current owner (logged at
Information) — the auto-track case where `autoTrackConditions.positionId` is the student's own position.

If the ARTCC/facility can't be resolved the block degrades to the sender alone, preserving the old single-TCP behaviour.

Basic consolidation does neither — it only records the override and rebroadcasts the topic.

### Handoff redirection at issue time

Independently of full-consolidation transfer, when a controller issues a handoff to a TCP that is currently consolidated under
someone else, `TrackEngine.ApplyHandoff` redirects it. `ConsolidationRedirect.TryRedirect(target)` (`Commands/ConsolidationRedirect.cs`):

1. If the target TCP is already attended → no redirect.
2. Otherwise resolve `GetConsolidationOwner(... ConsolidationState)`; if the owner differs from the target, the handoff peer
   becomes the owner and `Track.HandoffRedirectedBy` records the originally-targeted TCP.

`TrackResolver.FindTcpForOwner` places the target's TCP from the scenario's ATC positions, then the student TCP, then the student facility's TCP table, so a TCP the scenario does not list as an ATC position (an unstaffed child TCP such as `1T`, consolidated under attended `1M`) still redirects.

The user sees `Handoff … to <code> (redirected to <ownerSubset><ownerSector>)`. Whether a TCP is attended is read from `SimulationEngine.Attendance` (`Attendance.IsTcpAttended`), the recorded attendance, so a replay redirects as the live session did. The
`ConsolidationRedirect` is built per dispatch by the router's `Track` arm (and by the server test harness's
`TrackCommandSeam.HandleHandoff` / `HandlePointOut`); a preset (immediate or deferred) and a triggered track block build the same redirect (`SimulationEngine.ConsolidationRedirectFor`, read at the tick the command runs), so they follow consolidation as typed input does.

`TrackEngine.ApplyPointOut` applies the same `TryRedirect` to the **pointout recipient**: a point-out
addressed to a TCP consolidated under someone else has its `Pointout.Recipient` set to the attended owner. Without this, the
controller working the combined position (acting under the owner's identity) can never match the literal child recipient and the
point-out sticks pending forever. Unlike the handoff path, the originally-targeted TCP is not preserved (`StarsPointout` has no
`RedirectedBy` field).

### Auto-accept suppression

The engine auto-accepts a handoff the student sends after `AutoAcceptDelay`, and one between two positions neither of which the student works after `MinimumAutoAcceptSeconds` (5 s); a handoff to the student is never auto-accepted, and a sector consolidated onto the student's TCP counts as the student's whether or not a CRC client is connected (`TrackEngine.IsStudentWorkedPosition`). The controller-AI `HandoffUnacceptedRule` reads the same predicate to time its anomaly: the room's delay + 60 s when the student is at either end, else `MinimumAutoAcceptSeconds` + 60 s. But if the handoff peer is **CRC-controlled** — an ERAM center whose sector is signed on, or a position whose TCP is attended directly or via consolidation — it must NOT auto-accept; the real CRC controller owns that action.
`SimulationEngine.TickAutoAccept` (`SimulationEngine.TrackAutomation.cs`) calls
`TrackEngine.IsHandoffPeerControlledByCrc(peer, scenario, Attendance, ConsolidationState)` (`Commands/TrackEngine.cs`), which asks two questions of the recorded attendance (`Simulation/Attendance.cs`), and skips the target when either is true.

`Attendance.IsTcpControlledByCrc` answers for the peer's TCP (an unlisted peer resolves through the facility's TCP table, so a handoff to an unattended child TCP is left to the attended TCP it consolidates into). `Attendance.IsEramOwnerAttended` answers for an ERAM center peer, matched by ERAM facility and sector id (`044` matches `44`). A peer that is neither an attended ERAM sector nor resolvable to an attended TCP counts as unattended.

The controller-AI `HandoffUnacceptedRule` calls the same check, so a withheld handoff to a CRC-attended position still raises the anomaly. The same consolidation check guards delayed scenario handoffs (`TickDelayedHandoffs`): a handoff to a
TCP consolidated under another attended TCP is held until that TCP activates (otherwise it would be a handoff to oneself).

## Per-track shared display state

Display state that one position sets and other positions can observe lives **per (aircraft, viewing-TCP)**, not globally.

### STARS — `AircraftStarsState.SharedState`

`AircraftStarsState.SharedState` (`AircraftStarsState.cs:37`) is `Dictionary<string tcpId, StarsTrackSharedState>`. Each
`StarsTrackSharedState` (`StarsTrackSharedState.cs:5`) carries `ForceFdb`, `IsHighlighted`, `LeaderDirection` (default `5`),
`QueriedUntilElapsedSeconds` (the query flash's expiry on the sim clock — CRC sends an absolute instant, `CrcClientState` converts it at receipt against the scenario's elapsed seconds, and `DtoConverter.MapSharedState` re-derives the wire `DateTime` at every broadcast, so a replay or rewind flashes for the seconds the record had left; snapshot schema 24), `WasPreviouslyOwned`, `TpaType`, and `TpaSize`. This is distinct from
`AircraftStarsState.GlobalLeaderDirection` (`AircraftStarsState.cs:36`), the facility-wide default leader direction set via the
`LeaderDirection` track command (`TrackEngine.HandleLeaderDirection`, where `5` resets to `null`).

`WasPreviouslyOwned` is the one field the sim writes on its own: when a handoff is accepted, the *previous* owner's `SharedState`
entry is flagged `WasPreviouslyOwned = true` so CRC keeps the datablock as a full datablock (white) until that controller slews to
acknowledge. Both accept paths go through `TrackEngine.MarkPreviousOwnerRetained` (`TrackEngine.cs`) — the auto-accept timer
(`SimulationEngine.TickAutoAccept`) and the manual `ACCEPT` / accept-all commands (`TrackEngine.HandleAccept`, `TrackEngine.DispatchGlobal`). The previous
owner's TCP is resolved via `TrackResolver.FindTcpForOwner`, so a previous owner with no scenario TCP (e.g. an unmodelled adjacent
facility) is a no-op.

`SharedState` maps to the wire on the `StarsTracks` topic: `DtoConverter.ToStarsTrack` writes `SharedState = MapSharedState(...)`
(`DtoConverter.cs:59`), where `MapSharedState` (`DtoConverter.cs:568`) converts each entry's `LeaderDirection`/`TpaType` ints into
their CRC enum types.

**`SharedState` is keyed by `Tcp.Id` (the ULID), never `Tcp.ToString()`.** `Tcp.Id` is the value CRC sends as `OurTcp.Id` and that
`ArtccConfigResolver.GetTcpForPosition(...).Id` returns; `Tcp.ToString()` is the human-readable `"{Subset}{SectorId}"` code (e.g. `"2S"`)
and is **not** a valid key. (Contrast the STARS *pointout* Recipient/Sender matching below, which *does* compare by `Tcp.ToString()`.) The
student-scope mirror shipped inert because `StarsDatablockClassifier.Classify` looked up `SharedState` by `studentTcp.ToString()` while
every writer keyed by `.Id`, so `IsHighlighted`/`LeaderDirection`/`WasPreviouslyOwned`/`ForceFdb` silently fell back to defaults — and the
classifier tests masked it by keying fixtures the buggy (reader) way. When testing a keyed lookup, key the fixture the way the real
*writer* does. `StarsTrackSharedState` also carries `IsRecentlyAcceptedIncomingPointout` (inbound wire Key 11; the nested re-broadcast
`common/StarsTrackSharedState` puts it at Key 7), consumed as a pointout on the `StarsDatablockColor.Pointout` render path.

### ERAM — `AircraftEramState`

`AircraftEramState` (`AircraftEramState.cs:9`) holds the ERAM-tier display overrides: `IsVci`, the per-sector `SectorDisplays` (leader direction and length, DRI halo and dwell lock for each (facility, sector), read through `DisplayFor`), the interim/procedure/local-interim/controller-entered altitude pile, the active `Pointouts`, and
`ForcedPointoutsTo` (a `List<Tcp>`). It maps onto the `EramDataBlocks` topic via `DtoConverter.ToEramDataBlock`
(`DtoConverter.cs:332`); `ForcedPointoutsTo` also rides the `StarsTrackDto` (`DtoConverter.cs:58`).

## Pointouts

### STARS pointouts — `AircraftTrack.Pointout`

A STARS pointout is a single `StarsPointout?` on `AircraftTrack.Pointout` (`AircraftTrack.cs:18`). `StarsPointout`
(`StarsPointout.cs:5`) carries `Recipient` (`Tcp`), `Sender` (`Tcp`), and a `StarsPointoutStatus` (`Pending` / `Accepted` /
`Rejected`, `StarsPointoutStatus.cs:3`). The lifecycle is implemented purely in `TrackEngine`:

- **Issue** — `HandlePointOut` (`TrackEngine.cs:174`) sets `Track.Pointout = new StarsPointout(target, sender)`; rejects if the
  issuer doesn't own the track or a pointout is already pending.
- **Accept** — `HandleAcknowledge` (`TrackEngine.cs:158`) sets `Status = Accepted`.
- **Reject** — `HandleRejectPointout` (`TrackEngine.cs:358`) sets `Status = Rejected`.
- **Retract** — `HandleRetractPointout` (`TrackEngine.cs:374`) clears `Track.Pointout` (sender only).
- **No-arg `PO`** — `HandlePointOutNoArgs` (`TrackEngine.cs:190`) is dual-purpose: if the issuer is the recipient it accepts, if the
  issuer is the sender it retracts.

Recipient/sender matching is by the **stringified TCP** `$"{Subset}{SectorId}"` (`Tcp.ToString()`, `Tcp.cs:11`), e.g.
`TrackEngine.cs:165`. STARS pointouts ride the `StarsTracks` topic via `DtoConverter.ToStarsTrack` →
`MapStarsPointout` (`DtoConverter.cs:45`, `DtoConverter.cs:887`).

**Recipient datablock color keys off `IsPending || IsRecentlyAcceptedIncomingPointout`, never `IsAccepted`.** `StarsDatablockClassifier`
colors the *recipient's* track yellow while the pointout is pending or was recently accepted (the transient, server-set
`IsRecentlyAcceptedIncomingPointout` flag above). It must **not** key off `StarsPointout.IsAccepted`: `HandleAcknowledge` flips the status
Pending→Accepted but never clears `Track.Pointout`, so an `IsAccepted` term would pin the recipient yellow forever after the student slews
to clear. (CRC's `IsAccepted` branch in `DisplayElementTracks` is the *sender/owner* 5-second "PO" indicator — a different thing.) Recipient
sequence: Yellow FDB (pending) → Yellow FDB (accepted) → Green PDB (recipient slews to clear). The flag is **server-originated** (CRC never
sets it true locally): `TrackEngine.AcceptIncomingPointout` (from `HandleAcknowledge` + the `PO` accept branch) sets
`SharedState[recipient.Id].IsRecentlyAcceptedIncomingPointout = true` on accept, and `TrackEngine.ClearDismissedIncomingPointout` drops the
stale accepted pointout on the true→false slew flip.

**The sender never sees yellow.** In CRC a pending pointout the track's sender issued draws in the sender's own colour with the `PO` mark; only the recipient's block is yellow. The Radar view matches it with datablock colour sync on (`TrackPresenter`: a pending pointout with `PointoutToTcpCode` set, which only a student-sent one has, keeps the student's colour; an enabled RPO tint still wins; with sync off every pending pointout is yellow). A sender's plain click on a pending pointout retracts it. After acceptance the sender sees `PO` for 5 s and its click is local only; the recipient's click clears the recently-accepted flag (`UpdateStarsSharedTrackState`).

**The terminal echoes only what happened.** `CrcClientState.Stars` writes "[CRC] {owner} acknowledged pointout" only when the entry really accepted the pointout (`Track.Pointout` is accepted and no error); a sender's other entry on the track echoes what it did (a handoff, say) and a failed one echoes nothing; a recipient's `UN` echoes "STARS: UN".

**An unanswered pointout stays pending, never timed out.** Outside solo mode a pointout to a position nobody works waits for the RPO's `OK` / `UN`, as on real STARS; `SimulationEngine.AfterTrackDispatch` (run on every `TrackEngine.Dispatch` path) announces it once on the terminal when it is filed, because 7110.65 §5-4-7.a.1 says that when the receiver takes no action the controllers revert to verbal procedures: non-response is never approval, so nothing answers it for the absent controller.

Solo mode is the one exception: `TickSoloPointoutApproval` (a sim spine step) acknowledges a pointout to a simulated, unattended, non-student recipient after the effective auto-accept delay, because nobody else is in the room to answer; the student's own position and an attended CRC recipient are left pending.

### ERAM pointouts — `AircraftEramState.Pointouts`

ERAM uses a **list** of `EramPointoutState` (`EramPointoutState.cs:9`) on `AircraftEramState.Pointouts`, each with originating /
receiving facility+sector strings and three lifecycle bits: `IsAcknowledged`, `IsRSideCleared`,
`IsDSideCleared` (R-side = radar controller, D-side = data controller). `EramPointoutState` mirrors vatsim-server-rs
`radar_state::PointoutState`. They map to the `EramDataBlocks` topic as `EramPointout` items in `DtoConverter.ToEramDataBlock`
(`DtoConverter.cs:365`); the wire id is synthesized as `PO_{callsign}_{origFac}_{origSector}_{recvSector}`. The training hub carries the list too, as `AircraftStateDto.EramPointouts` (`DtoConverter.TrainingEramPointouts`), for the Scope's line-0 `P`/`A` mark ([training-hub-contract.md](training-hub-contract.md)).

## Snapshot policy

Three different rules apply across this subsystem. Get the carrier wrong and state silently fails to round-trip:

| State | Carrier | Granularity |
|---|---|---|
| STARS `SharedState` (whole dictionary) | `AircraftStarsStateDto.SharedState` | **Per-aircraft** (`AircraftStarsState.ToSnapshot`, `AircraftStarsState.cs:67`) |
| STARS `Track.Pointout` | `AircraftTrackDto.Pointout` | **Per-aircraft** (`AircraftTrack.ToSnapshot`, `AircraftTrack.cs:29`) |
| ERAM `Pointouts` + `ForcedPointoutsTo` | `AircraftEramStateDto.Pointouts` / `.ForcedPointoutsTo` | **Per-aircraft** (`AircraftEramState.ToSnapshot`, `AircraftEramState.cs:48`/`64`) |
| Manual consolidation overrides | `ServerSnapshotDto.ConsolidationOverrides` (`ConsolidationOverrideDto`) | **World level** (`SimulationEngine.CaptureServerSnapshot`/`RestoreServerSnapshot`, `SimulationEngine.cs:311`/`344`) |

Consolidation overrides are **not** per-aircraft — they are a single dictionary captured from `ConsolidationState.GetSnapshot()` and
restored via `ConsolidationState.Restore(...)` at the world level. Everything else here hangs off `AircraftState` and round-trips per
aircraft.

ERAM pointouts **are** round-tripped — `EramPointoutState`'s own doc-comment (`EramPointoutState.cs:3`) states this, and
`AircraftEramState.ToSnapshot`/`FromSnapshot` serialize both `Pointouts` and `ForcedPointoutsTo`. (Earlier drafts of this subsystem
treated ERAM pointouts as runtime-only; that is no longer the case — trust the code, which serializes them.) For the snapshot DTO
tree, schema migrations, and the runtime-only `[JsonIgnore]` set, see [snapshots-and-replay.md](snapshots-and-replay.md).

## Broadcast cadence

The `StarsConsolidation` topic is a **full replacement**, not a delta. `BroadcastStarsConsolidationAsync`
(`CrcBroadcastService.cs:459`) rebuilds the entire item list for every subscribed client via `BuildConsolidationData`
(`CrcBroadcastService.cs:285`), which calls `GetConsolidationItems(...)` and maps each result through
`DtoConverter.ToStarsConsolidationItem` (`DtoConverter.cs:410`, also attaching `GetDefaultConsolidation` for the reset baseline). It
fires on topic subscribe, on `CONS`/`DECON` (`RoomEngine.cs:1319`/`1340`), on CRC-side consolidate/deconsolidate
(`CrcClientState.Stars.cs:830`/`854`), on position open/close (`CrcSessionLifecycle.cs:28`, `CrcWebSocketHandler.cs:103`), and on
scenario load/unload (`ScenarioLifecycleService.cs:175`/`383`). Consolidation is never broadcast to unbound (lobby) clients —
`BuildConsolidationData` returns `null` for a `null` room (`CrcBroadcastService.cs:290`).

Per-track shared state and pointouts do **not** have their own topic — they ride the per-aircraft `StarsTracks` and
`EramDataBlocks` datablock topics on the normal per-sim-second broadcast pass (see [tick-loop.md](tick-loop.md) and
[crc-display-state.md](crc-display-state.md)).

## Footguns & pitfalls

- **`Owner == null` is "owns itself," not "unowned."** Every consumer of `ConsolidationItem.Owner` must treat `null` as
  *attended root.* The second override pass relies on this when it does `receivingResult.Owner ?? receivingResult.Tcp`
  (`ConsolidationEngine.cs:115`). Treating `null` as "no owner" inverts the hierarchy.
- **Self-exclusion from `Children` is deliberate.** The engine filters out the TCP itself because CRC injects `OurTcp`
  automatically. Re-adding self produces a duplicate in the consolidated set on the scope.
- **`Tcp.Equals`/`GetHashCode` are by `Id` only** (`Tcp.cs:7`). Two `Tcp` records with the same `Id` but different `ParentTcpId`
  compare equal, and the `byId`/`childrenOf` dictionaries key on `Id`. Don't assume structural (whole-record) equality anywhere in
  the algorithm.
- **Two different matching styles, both by value.** Track transfer / handoff redirect compare ownership by `(Subset, SectorId)`
  (`RoomEngine.cs:1360`); pointout recipient/sender comparison uses the stringified `"{Subset}{SectorId}"` form
  (`TrackEngine.cs:165`). `Tcp` and `TrackOwner` are *different types* — a mismatch in either comparison silently fails to
  transfer/redirect rather than erroring.
- **Overrides leak unless cleaned up when a position is released.** `CrcClientState.CleanUpConsolidationOverrides` calls `RemoveOverridesInvolving(tcp.Id)` (sender OR receiver) for the released position's TCP on the primary's deactivate, a secondary's deactivate or close, and disconnect (`CleanUpReleasedConsolidationOverrides`, run by `CrcWebSocketHandler.ReleaseClient` after the registry drops the client's positions). It removes nothing while another active display still attends that TCP (`PositionRegistry.IsPositionAttended`, as `DropTracksForReleasedPosition` checks), so every caller updates the registry first, and a StarsConsolidation push follows the clean-up so CRC shows the cleaned hierarchy.
  Skip it and a stale override survives for the rest of the room session, silently reshaping the hierarchy.
- **A circular override is a safety hazard, not just nonsense.** `ResolveOwner` bails out to `null` when its visited set trips, and
  `null` means *"no attended owner"* to `ConsolidationRedirect.TryRedirect` (no redirect) and `PositionRegistry.IsTcpControlledByCrc`
  (**auto-accept suppression off**). A loop would therefore make the server auto-accept a handoff into a sector a live CRC
  controller is working — the machine taking a handoff out from under a human. `ConsolidationState.Consolidate` rejects the edge
  that would close the loop; don't add an override-writing path that bypasses it.
- **Ownership resolution walks descendants, so anything acting on a combine must too.** `GetConsolidationOwner` folds an overridden
  non-leaf's subsectors into the receiver. Any code that reacts to a `CONS` by matching only the *sending* TCP will silently miss
  those subsectors and disagree with the resolver — that's issue #299's defect, and `TransferTracksForConsolidation` had the same
  bug one layer down. Use `GetConsolidatedDescendants` for the moving block.
- **The override store is keyed by the *sending* TCP.** `Deconsolidate(tcp)` removes the entry where that TCP is the sender. To
  remove an override where the TCP is the *receiver*, you need `RemoveOverridesInvolving` — `Deconsolidate` alone won't do it.
- **Center→TRACON handoff codes carry a STARS-facility prefix (`Q2B`).** A handoff code like `Q2B` from an ERAM (Center) position is
  `singleCharacterStarsId` + TCP: `Q` is `facility.eramConfiguration.neighboringStarsConfigurations[].singleCharacterStarsId` (NCT → "Q"),
  `2B` is the TCP. `ArtccConfigResolver.ResolveEramToStarsHandoffCode(code)` strips the prefix, then `ResolveTcpCode(facility, rest)`; it is
  wired **last** in `TrackResolver.ResolveTcpToOwner` (the one resolver every run kind uses) so it never shadows a
  bare TCP. It models a facility-level `EramFacilityConfig`/`NeighboringStarsConfig` in `ArtccConfig.cs` (previously only the position-level
  `EramPositionConfig.sectorId` existed), extending STARS interfacility handoff-code resolution (see [crc-display-state.md](crc-display-state.md))
  to the Center→TRACON direction. Preset/triggered track commands themselves route via `SimulationEngine.ProcessTriggeredTrackBlocks` — see
  [command-handlers.md](command-handlers.md) "Triggered re-dispatch."
- **`SharedState` is per-(aircraft, viewing-TCP), not global.** Writing to the wrong TCP id (or to `GlobalLeaderDirection` when you
  meant a per-TCP entry, or vice versa) targets the wrong scope. `WasPreviouslyOwned` in particular is written into the *previous*
  owner's entry, not the new owner's (`TickProcessor.cs:1038`).
- **Three snapshot policies in one subsystem.** Per-aircraft for STARS shared state / STARS pointout / ERAM pointouts; world-level
  for consolidation overrides. A new consolidation-override field belongs in `ConsolidationOverrideDto` +
  `Capture`/`RestoreServerSnapshot`; a new per-track field belongs in the relevant `Aircraft*StateDto`. Wiring it into the wrong one
  means it round-trips on the wrong axis.
- **Full vs Basic inverts at the command boundary.** `con.Full` is passed to `ConsolidationState.Consolidate(... !con.Full)` as the
  `basic` flag. Only Full performs `TransferTracksForConsolidation`; Basic just records the override and rebroadcasts.
- **`StarsConsolidation` is full-replacement.** Unlike most CRC topics it does not accumulate deltas — each broadcast supplies the
  complete item list, so a missing item *removes* it from the scope. Don't try to send a partial update.

## File map

One entry per file; paths are relative to `src/Yaat.Sim/`.

```
# Track operations
TrackOwner.cs                  # Record: Callsign, FacilityId, Subset, SectorId, OwnerType
TrackOwnerType.cs              # Enum: Other, Eram, Stars, Caats, Atop
Tcp.cs                         # Record: Subset, SectorId, Id, ParentTcpId
StarsPointout.cs / StarsPointoutStatus.cs  # Pointout state
StarsDatablockClassifier.cs    # Pure: projects a track's STARS view for a TCP (color White/Green/Yellow/Cyan, level LDB/PDB/FDB, leader dir); mirrors CRC DisplayElementTracks. Used by DtoConverter to fill AircraftStateDto.Student* for the instructor radar
StarsPositionSymbol.cs         # Pure: the position symbol a STARS scope draws after an owner in another facility (`3Y(1)`); mirrors CRC TrackManager.UpdateOwnerPositionSymbol (same facility: the owner's sector letter; another STARS facility: first digit of its entry in the student facility's handoff list, else C; centre: its NAS id letter for a neighbouring centre or the ZOB case, else C; non-NAS: C). Tests: StarsPositionSymbolTests. Used by DtoConverter to fill AircraftStateDto.StudentOwnerSymbol
TrackCoordinationView.cs       # Pure: ActingPosition (the position a client acts as) and the handoff/pointout identities from AircraftUpdated judged against it (MatchesActing mirrors TrackOwner.MatchesPosition; IsHandoffToActing / IsHandoffFromActing / IsPointoutToActing). Read by the client's quick-list Cancel handoff / Acknowledge pointout rules and the Scope's handoff field click (Accept for a handoff to the acting position, Cancel for one from it); the quick list's Accept handoff shows for every handoff in progress
EramPointoutState.cs           # Per-aircraft ERAM pointout record (mirrors vatsim-server-rs radar_state::PointoutState)
EramSectorKey.cs               # (Facility, Sector) key for the per-aircraft ERAM FDB-open and point-out-minimize lists
                               # Round-tripped via the Eram satellite (AircraftEramStateDto.Pointouts/ForcedPointoutsTo), like other serialized ERAM state
TrackCorrelation.cs            # Static: whether a radar target is correlated with its flight plan (SquawksAssignedCode, IsEramCorrelated); association, not a per-update code match

# Coordination
CoordinationChannel.cs         # Channel config: ListId, Title, SendingTcps, Receivers, Items
CoordinationItem.cs            # Single coordination entry: status lifecycle, expiry, origin TCP
StarsCoordinationStatus.cs     # Enum: Unsent→Unacknowledged→Acknowledged→Recalled→Expiry→Void
TowerListTracker.cs            # The STARS tower P-lists: airports keyed by TowerListKey(facility, listId) from the ARTCC's TowerListConfigurations (ZOA's FAT and NCT both define P1), and per-list dwell
                               # entries (callsign, EnteredAtSeconds) Update() maintains from the world snapshot each tick; ClearSession / RestoreEntries are the
                               # snapshot seam (TowerListSnapshotMapper); a duplicate key is rejected at collect time, same-second entries read back in callsign order
```
