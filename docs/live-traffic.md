# Live traffic shadows — `src/Yaat.Sim/LiveTraffic/`

> Read this before touching `AircraftLiveTraffic`, `LiveTrafficKinematics`, `AircraftState.IsShadow`, the shadow branch in
> `SimulationWorld.Tick`, or the `RecordedLiveTrafficSample` / `RecordedLiveTrafficRemoval` actions.

A **shadow** is an `AircraftState` that mirrors a real aircraft from an external surveillance feed. Its kinematics come
from *samples*, not from `FlightPhysics`; it has no phases, an empty command queue, and rejects every controller
command until it is assumed (which converts it in place into an ordinary simulated aircraft). The sim is feed-agnostic:
it sees `LiveTrafficSample`s for a callsign and never knows where they came from beyond `LiveTrafficSource`.

## Design decisions

Taken in issue #150, then revised by an adversarial review, whose decisions are the ones below. The feed-structure reference throughout was vatsim-server-rs, which already ingests SWIM for CRC.

- **Our own FAA SWIM subscription, not a re-publisher.** vatsim-server-rs by default reads a third-party NATS broker that re-publishes the raw XML and fetches flight plans from a separate indexing service; YAAT subscribes to SCDS itself and indexes SFDPS flight plans by GUFI in its own correlator, so no third-party hop sits between the FAA and the server.
- **Solace SMF, not AMQP.** SCDS delivers over Solace SMF only: JMS is the authorized client, the Solace .NET SMF API is a permitted but helpdesk-unsupported exception (compression mandatory), and AMQP is not offered. The draft assumed AMQP 1.0; research corrected it before any transport code was written.
- **A C# port inside yaat-server, not a Rust sidecar.** The ingest (parser, correlator, LADD filter) is a port of vatsim-server-rs's logic into a hosted service that owns the process-wide `LiveTrafficStore`: rooms read that store in-process on the tick thread, one subscription serves every room, and rooms never touch the feed.
- **Live-only v1, recorded from day one.** SCDS offers no history to cloud subscribers (no Lost Message Retrieval), so "start in the past" could only come from YAAT's own raw log; v1 shipped live-only, but every applied sample was a `RecordedLiveTrafficSample` from the start so rewind, bookmarks and bug bundles reproduce shadow traffic. The raw log later made the DVR possible (*Live sessions* below).
- **An assumed aircraft flies its flight plan**, rejoining the route from its last sample; a VFR-coded shadow assumes into a VFR state, never an IFR heading hold.
- **Shadows are first-class runway users** (review decision A1): they occupy runways and feed the runway advisories, ground conflict and the evaluator — no "visible but inert" middle ground, where a trainee would be rewarded for clearing a departure under a real one-mile final (§3-9-4, §3-10-3). The review recommended excluding traffic around the room's airports for v1; the owner chose the bigger option.
- **No warp with live traffic**: real traffic cannot be accelerated, so `WARP` above 1× is refused while live traffic is on, and live traffic cannot be enabled while warped.
- **Shadows skip the spawn hooks on both paths.** `AfterAircraftSpawned` (the TDLS auto-queue and the spawn strip hooks) runs for no live-traffic shadow, whether the feed spawns it (`SimulationEngine.SpawnShadow` via `TickLiveTrafficSync`) or a recorded sample spawns it on replay (`ActionRouter` hands it over through `host.OnLiveTrafficSpawned`, as the live sync does, when `ApplyRecordedLiveTrafficSample` returns true). `ReplayDriver`'s t=0 loop skips shadows already in the world. Running the hooks on both was the rejected alternative.
- **A shadow climbs to a pilot-side filed altitude.** The feed's filed altitude is captured at spawn into `AircraftState.FiledCruiseAltitudeFt` (`ClearToFiledAltitude`) and kept as is at assume (a shadow whose feed filed none keeps none, so a controller `CRUISE`/`QZ`/`++` before the assume never becomes its climb), and an assumed shadow with no cleared altitude climbs to that, never to `FlightPlan.Altitude.CruiseFeet`, which STARS `CRUISE`, ERAM `QZ`/`AM ALT` and CRC's editor can change on a shadow not yet assumed (the scope-entries rule: what a scope entry changes is the controller's copy, never the pilot's).

  `LiveTrafficAssumer.SeedVertical` seeds its climb from `FiledCruiseAltitudeFt`. The same pilot-side cleared-copy pattern supplies the destination for the direct-to-destination leg ([flight-physics.md](flight-physics.md#lateral-navigation--turn-anticipation-updatenavigation)).
- **Conflict alerts are gated**, never shadow↔shadow (real pairs are separated by things the sim cannot see), shadow↔simulated only for an IFR shadow off the approach corridors (an unowned uncorrelated shadow also, on ERAM only: `LiveShadowCorrelation.IsUncorrelated`), with per-alert STARS `CASUP` (*Shadows as runway and ground participants* below).

## File map

| File | Role |
|---|---|
| `LiveTraffic/LiveTrafficSample.cs` | `LiveTrafficSample` (one observation: sim-clock time, lat/lon, altitude, GS, true track, optional VS, source, beacon, optional `FlightRules`; `Instance` + `ObservedAtUtc` are the feed provenance for bundles), `LiveTrafficSource` (`Stars` 4.5 s sweep / `Eram` 12 s / `Asdex` 1 s — `Asdex` means on the ground), `LiveTrafficRemovalReason`. |
| `LiveTraffic/LiveShadowCorrelation.cs` | `LiveShadowCorrelation`: `IsUncorrelated(isUnknownRules, hasFlightPlan, code)` (Unknown rules, or no flight-plan record on a code that is not a VFR conspicuity code, whatever rules the feed carried) and `IsVfrConspicuityCode` (§5-2-11.a: 1200/1202/1203/1255/1277). The one judge both `ConflictAlertDetector.IsShadowPairEligible` and the client's `AircraftModel.IsUnlinkedShadow` use. |
| `LiveTraffic/AircraftLiveTraffic.cs` | The satellite on `AircraftState.LiveTraffic`: last sample fields, `FloorAltitudeFt` (nearest field elevation within 5 nm at the last sample — the dead-reckoning floor), `SecondsSinceSample` (the dead-reckoning clock `Advance` projects by), `AppliedAtSimSeconds` + per-tick `DeliverySilenceSeconds` (the freshness clock — coast, removal, ghost rules), a bounded `History` of the last 24 samples (vertical-speed derivation, level/hold detection at assume), the feed's latest clearance fields (assigned/interim altitude, cleared heading/speed, clearance text), `IsCoasting`, `ExternalId`, `FlightRulesAmended` (a controller amended the shadow's flight rules, so the feed's no longer apply). `ToSnapshot`/`FromSnapshot` ↔ `AircraftLiveTrafficDto`. |
| `LiveTraffic/LiveTrafficKinematics.cs` | `CreateShadow`, `Apply(ac, sample)`, `Resync(simNow)`, `Advance(ac, dt, weather, simTime)`: dead-reckons a shadow from its latest sample and writes the air vector (heading + IAS) so the computed `GroundSpeed` equals the sampled GS under the room wind; coast timing (coasts after `CoastAfterSeconds` of delivery silence, 45 s for every source, or when the feed flags the coast). |
| `Simulation/Snapshots/AircraftLiveTrafficDto.cs` | Nullable `AircraftSnapshotDto.LiveTraffic`: a shadow aircraft's last sample + dead-reckoning clock; null for simulated aircraft and for older snapshots (no schema bump). |
| `Simulation/RecordedAction.cs` | `RecordedLiveTrafficSample(Callsign, Sample, SpawnState?)`, `RecordedLiveTrafficRemoval(Callsign, Reason)`. |
| `LiveTraffic/LiveTrafficAssumer.cs` | `ASSUME`: the in-place hand-off from shadow to simulated aircraft (below): feed clearances first, then level/climb/descent, hold, final/visual, route rejoin (`NextFixAhead`), initial climb, VFR, runway/surface kinds. Never refused. Also run implicitly by `CommandDispatcher.DispatchCompound`'s shadow gate for any non-SAY command to a shadow; stamps `AircraftState.AssumedFromLiveTraffic`, the marker `UNASSUME` (`ActionArms.Unassume`) requires. |
| `LiveTraffic/ILiveTrafficFeedPort.cs` | The feed port the host implements (BeginSecond → LiveTrafficFeedSecond, ShadowStatus, EndSecond) + LiveTrafficFeedTrack, LiveTrafficShadowStatus, EmptyLiveTrafficFeedPort (always inert; BareHost/ReplayHost) |
| `LiveTraffic/LiveTrafficFilter.cs` | Shared live-traffic filter model (rules VFR/IFR/both, flight-plan airport list, radius); canonical-string TryParse/Serialize/Describe; carried on SimScenarioState.LiveTrafficFilter |
| `LiveTraffic/LiveTrafficOwnerResolver.cs` | Real-world ownership on shadows: sample owner/pending fields -> TrackOwner via the scenario's ArtccConfig (TCP/ERAM-sector match, synthetic fallback) + HandoffPeer pending display; feed yields to any ordinary Track.Owner write (OwnerFromLiveFeed). |

## Contract

- **`ac.IsShadow` ⇔ `ac.LiveTraffic != null`.** Assuming sets it to null; nothing else may.
- **Tick bypass** (`SimulationWorld.Tick`, per-aircraft loop): a shadow gets `LiveTrafficKinematics.Advance` and the
  `HasBeenAirborne` latch, then `continue` — no `PreTick` (PhaseRunner), no `FlightPhysics.Update`. The latch still runs
  because it decides `FlightPlanStatus.Proposed` vs `Active` in the CRC projection.
- **Positions are re-derived, never integrated.** `Advance` accumulates `SecondsSinceSample += dt` and projects
  `SamplePosition` along `SampleTrueTrack` by `SampleGroundSpeed · t`; altitude = `SampleAltitude + SampleVerticalSpeed · t/60`.
  Applying the same samples at the same sim seconds therefore reproduces the same motion — that is what makes replay exact.
  Motion is 4 Hz because the clock is the physics `dt`, not the per-second `ElapsedSeconds`.
- **Air vector, not track = heading.** `AircraftState.GroundSpeed` is *computed* from IAS→TAS along `TrueHeading` plus the
  cached `WindComponents`. `Advance` therefore writes `TrueHeading = dir(G − W)` and `IndicatedAirspeed = TasToIas(|G − W|)`
  with `W` the room wind at altitude (an airborne shadow samples it at its own position, from the GFS grid where the weather carries one; a surface shadow stays on the layers), so `ac.GroundSpeed == SampleGroundSpeed` under any wind and every GS-derived readout
  (datablock, strips, ATPA closure, change-tracker fingerprint) agrees with the motion on the scope. The room wind is not
  the real atmosphere, so the derived IAS carries the wind-model error; accepted. On the surface (`Asdex`) IAS carries
  the wheel speed and heading = track. `Advance` also fills the caches `FlightPhysics.Update` would own:
  `FlightPhysics.RefreshDeclinationCache` (magnetic readouts, and the declination that turns a gridded wind magnetic) and `WindComponents`. The declination is on the session's magnetic-model date, which `Advance` and `Resync` take as `magneticModelDateUtc`, so a replay on another day samples the same wind.
- **A sample is aged to the second it is applied in.** `SimulationEngine.ApplyLiveTrafficSample` / `ApplyRecordedLiveTrafficSample`
  call `LiveTrafficKinematics.Resync(ac, ElapsedSeconds, weather, magneticModelDateUtc)` after `Apply`: `SecondsSinceSample = now − ObservedAtSimSeconds`,
  then `Advance(0)`. A sample that was already 6 s old when it arrived (feed latency) therefore puts the target where the aircraft
  is now, and replay — same sample, same second — ages it identically.
- **Fresh samples win.** `Apply` adopts a newer sample unconditionally (jump > 0.3 nm is logged at Debug), resets the
  clock and the coast flag, refreshes the beacon, and derives vertical speed from Δalt/Δt (EMA-smoothed against the
  previous derived value) when the feed has none. A sample not newer than the stored `ObservedAtSimSeconds` is ignored
  (out of order, or a lower-priority source arriving late). Sample time is **sim seconds**, never wall-clock.
- **Coast, don't freeze.** The authentic coast is the source's own flag (`LiveTrafficSample.SourceCoasting`: STARS
  `coasting` status, ERAM `coastIndicator`) — CST at once. **Delivery silence** past `CoastAfterSeconds` (STARS 45 s,
  ERAM 45 s, ASDE-X 45 s; measured from `AppliedAtSimSeconds`, the second the last new sample was applied, cached per
  tick as `DeliverySilenceSeconds`) is only a backstop for a pipe that went quiet: SCDS publishes *selectively* — healthy
  tracks measure per-track delivery gaps of p50 8 / p90 22 / p99 45 s (TAIS and ASDE-X; SFDPS p99 16 s),
  so short silence usually means "unchanged" and a tight silence-CST fires constantly on healthy traffic.
  While coasting the aircraft keeps dead-reckoning (a frozen target displayed as a normal track is a
  3.75 nm lie at 450 kt). Never measured from observation age: SCDS delivers observations ≈ 10 s late (terminal) /
  ≈ 50 s late (en-route), so an observation-age coast would mark every live track CST permanently.
  `LiveTrafficKinematics.Apply` seeds `AppliedAtSimSeconds` with the observation second (zero-latency baseline for
  direct kinematics use); the engine's two apply paths stamp the actual second, identically live and on replay.
  Dead reckoning clamps: a climb/descent projects only to the feed's interim/assigned altitude (never past a level-off
  by more than the data supports), and an ASDE-X surface sample is never extrapolated past
  `AsdexProjectionCapSeconds` (15 s) — a frozen surface target beats a straight-line taxi through turns.
  Removal is the feed host's decision (`SimulationEngine.RemoveLiveTraffic`).
- **A command assumes the shadow first.** The gate at the top of `CommandDispatcher.DispatchCompound` (every entry funnels
  through it: the router, presets, a deferred WAIT payload, the AI sink, replay) calls `LiveTrafficAssumer.Assume` for any
  compound that is not a lone `ASSUME`, then falls through to `DispatchCompoundCore` for the same compound; the result's
  message is prefixed `{callsign} assumed — ` so one line says both things happened (`CommandDispatcher.TryAssumeShadow`).
  A command the seeded state then refuses rolls the assume back (`LiveTrafficAssumer.Rollback` with the `AssumeUndo` token
  `Assume` captured before seeding: the satellite, the field (`AirportId`), the null phase list, the tower plan, the targets/procedure/approach snapshots and the
  pending warning/observation/transmission lists), so the aircraft is a shadow again and the refusal carries no prefix; the
  rollback is a pure function of the aircraft and the token — no draw, no record, no host call — so a replay re-derives it.
  A `;`-sequenced compound whose earlier block succeeded and wrote outside that set keeps the write, the same partial-commit
  property ordinary aircraft have. A typed `ASSUME` is never rolled back.
  Three cases keep the old refusal `ASSUME <cs> first — live traffic is not controllable`, and each is a case where taking a
  real aircraft would be wrong: a compound whose every command is a **read-only query** (`SAY*` plus `SAYEXIT`); a
  **scripted dispatch** (`DispatchContext.IsScenarioScripted` — a scenario preset or an AI controller must never take a
  real aircraft on its own); and a **shadow on the ground**, which the client offers no assume for either
  (`AircraftCommandApplicability.CanAssume`). A typed `ASSUME` is answered before the gate and is honoured in all three.
  Two more refusals are checked *ahead* of the gate, with their own wording: a flight-plan edit, which is never dispatched
  to an aircraft at all, and a chain carrying a rejection-set verb, so the gate cannot take an aircraft the chain then
  fails on. Track, coordination, strip and
  delete commands never reach the dispatcher and stay allowed on a shadow (tracking a real target is normal work).
  No new recording surface: `Assume` draws no RNG and mints no id, so a replayed `FH 070` re-derives the same hand-off at
  the same second (`LiveTrafficAutoAssumeReplayTests`).
- **Status**: `AircraftStatusDescriber` shows `LIVE` / `LIVE CST` and nothing else for a shadow.
- **Pilot AI**: `SimulationEngine.TickPilotProactive` skips shadows. The transponder pool never assigns to a shadow — its
  code is whatever the feed reported. A removed shadow is not a completion (`CompletionReason` stays `Active`).

## `ASSUME` / `UNASSUME` — `LiveTrafficAssumer`

`CommandDispatcher.Dispatch`/`DispatchCompound` route a lone `AssumeCommand` to `LiveTrafficAssumer.Assume(aircraft, ctx)`
*before* the shadow gate; every other command reaches the same call through the gate itself (§ Contract), so typing `ASSUME`
is the explicit form of what any instruction does anyway. It goes
through the router's aviation arm like any other instruction, so it is recorded as a `RecordedCommand` and replays through the
same dispatcher in both brains with no extra arm. **Never refused** (owner decision): the RPO always gets control; on a
non-shadow it fails with "not live traffic".

`UNASSUME` is the way back — its own `RecordedCommandKind.Unassume` row (`ActionArms.Unassume`, callsign-scoped) rather than
the dispatcher's. It removes the aircraft exactly as `DEL` does (`SimulationEngine.DeleteAircraft(callsign, "UNASSUME")` —
the completion detail is a required parameter so a debrief row says which verb removed it) but **without** the two things that
would stop the feed re-supplying it: the callsign never enters `SimScenarioState.SuppressedLiveTraffic`, and no
`RecordedLiveTrafficRemoval` is written. The next `ShadowTrafficSync.Sync` therefore re-spawns
the shadow **while the store still tracks the callsign** — the aircraft is released to the feed, not restored from it, and
if the real flight has since landed or left scope the removal is simply a delete. The arm deliberately does not check the
store first: that is the live host's, so a guard on it would make the verb succeed live and fail on replay; the message
says what was promised instead ("released to the live feed — the shadow returns on the next update if the feed still
tracks it"). Refused on an aircraft that is still a shadow
("is live traffic already") or that was never assumed from the feed ("was not assumed from live traffic"); the marker is
`AircraftState.AssumedFromLiveTraffic`, set as `Assume` clears the satellite and snapshot-serialized (bool, false default,
no schema bump). Deliberately a flag and not the feed identity: `LiveTrack.ExternalId` is `EramGufi ?? SfdpsGufi`, so a
TAIS- or ASDE-X-only track has none, and keying the refusal on an id would strand exactly those aircraft.

Both verbs are lone-command verbs (`CompoundPolicy.IsNonCompoundable`): a chain carrying one is refused with
`{verb} cannot be part of a chained command` before anything is dispatched. Two guards, because neither covers the other's
case. The router's pre-check catches `H 070; UNASSUME`, but not `ASSUME ; H 180` — written with a space before the
separator the leading token is the bare verb, `CommandParser.Parse` reads the whole line as that verb with `; H 180` as its
argument, and an argument no arm accepts comes back as an `UnsupportedCommand`, which is a successful single-command parse
and exactly where `CompoundPolicy.TryParseGenuineCompound` bails (a pre-existing property of the walker, not of these
verbs — `PAUSE ; H 180` reads the same way). `DispatchCompound`'s own guard catches that form, and covers a direct dispatch
— a deferred payload, a reconstruction — that never passes the pre-check at all. It refuses the whole rejection set, not
just these two: without it, `PAUSE ; H 180` to a shadow would have the gate take a real aircraft and then fail on the
missing `PAUSE` arm.

Order of business: `Advance(0)` to make the pose current → `LiveTraffic = null`, the aircraft cleared to its filed destination (`ClearToFiledDestination`, as a scenario spawn is), queue and deferred dispatches cleared →
squawk note (7700/7600) → coasting note → `SeedState`:

1. **Runway kind** via `RunwayOccupancy.ClassifyByGeometry` over the room layout's, destination's and departure's runways
   (`RunwayOccupancy.AlignedEnd` orients each pavement to the track). On the ground: `Departing` → `TakeoffPhase`;
   `OnSurface` > 30 kt → `RunwayExitPhase`; otherwise a phase-less ground aircraft (`Ground.Layout` attached,
   `GroundSpawnSnap` when off-runway) with `TargetSpeed` = wheel speed; the layout's airport becomes the aircraft's field (`AirportId`), so it taxis on its own field's layout. Airborne `Landing` (< 50 ft) → `LandingPhase`
   with `LandingClearance = ClearedToLand` (the real aircraft has one; §3-10-5).
2. **VFR** (`LiveTrafficAssumer.IsVfr`: the shadow's plan says VFR, its rules are Unknown, or it has no plan and squawks 1200; a plan-less shadow on a discrete code reads Unknown, so it takes this step too). A shadow still Unknown at ASSUME is seeded VFR below 18 000 ft and IFR at or above it (Class A, `LiveTrafficAssumer.ClassAFloorFt`; the IFR seed runs first, so such a shadow takes the IFR steps below with its route and filed altitude).

   Its plan's rules become `"VFR"` or `"IFR"`, and only a plain single filed altitude (or a VFR one with an altitude) takes their kind (`AircraftFlightPlan.ApplyFlightRulesRekindingAltitude`, the rule the live apply path uses); a block, VFR-on-top, above or fix-qualified altitude keeps its form, the ERAM assigned altitude is kept, and the rest of the plan stays.

   The amber note "Flight rules were unknown from the feed; seeded VFR" (or "…; seeded IFR (Class A)") goes to `PendingWarnings`; this applies whichever seed branch runs, and a rollback of a refused auto-assume puts `"UNKNOWN"`, the filed altitude, its fix-passage flags and the ERAM assigned altitude back.

   Then: heading hold (feed cleared heading first); level → altitude to the 100 ft, climbing/descending → keep the rate to the next §91.159 VFR cruising altitude (`NextVfrCruisingAltitude`, odd/even thousands + 500 by magnetic course; a descent that would end below 3 500 ft MSL levels instead). Done.
3. **Hold**: the feed's own flag (`LiveTrafficSample.AirborneHold`, ERAM `airborneHold`, with `HoldFix` named in the
   warning), else a `HOLD` token in `ClearanceText` or the filed route, or ≥ 270° of accumulated turn over ≤ 90 s of
   history within 3 nm → heading + altitude hold and a "reissue holding or a rejoin" warning (§4-6-1). Done.
4. **Lateral**, first match wins: established on a final (inside the approach gate = `ApproachGateDatabase`
   min-intercept − `InterceptPaddingNm`, displaced threshold honoured; ≤ 10° off the final, ≤ 0.3 nm cross-track, not
   climbing) → `ApproachCommandHandler.TryClearedApproach` with the runway as the `DestinationRunway` hint (no landing
   clearance implied); else inside the gate, ≤ 30°/≤ 1 nm, field VMC (≥ 1 000 ft / 3 sm from the room METAR, VMC assumed
   when unknown) → visual approach with field-in-sight set; else aligned within 10 nm → heading hold + "on vectors to the
   runway final" warning. Then **initial climb** (climbing ≥ 300 fpm, < 3 nm of the track-aligned departure runway end,
   ≤ 30° aligned) → feed cleared heading else runway heading, filed SID activated when the route names one (a feed controller altitude is the interim, or the assigned altitude when it differs from the filed cruise). A climb via goes in force (summary "initial climb runway {rwy} heading {hdg}, {SID} restrictions active") only on a SID with published crossing restrictions that is not a radar-vectors SID, for a departure observed climbing with no feed controller altitude, or with a feed interim, read as "climb via SID except maintain {interim}" (the windows keep capping). An assigned-only feed altitude is a plain maintain: SID active, published altitudes out of force ("…, {SID} active, maintain {alt}"). A radar-vectors SID, or one with no published altitudes, gets no climb via ("…, {SID} active")
   (§5-6-3: never turned direct to an enroute fix off the runway — this deliberately precedes the rejoin). Then the filed
   route: `NextFixAhead` (closest leg → its end fix, one skip when that fix is abeam/behind, ±45° of track,
   ≥ max(2 nm, 30 s)) installs `NavigationRoute` from that fix; `ArrivalRouteResolver.ApplyAltitudeProfile` within 30 nm
   of the destination, `TryActivateFiledSid` within 30 nm of the departure. Else heading hold with an "assumed on vectors"
   warning.
5. **Speed** (after lateral, so a STAR speed restriction cannot clobber it): below 10 000 ft the seed is clamped between
   the type's approach speed and 250 KIAS (§5-7-1.b.4 — an arrival slowed for the approach is never sped back up;
   §91.117); above, 0.75–1.25× the type's default (the seed itself applies no Vmo/Mmo; once assumed, physics holds the aircraft to them like any other). Feed `ClearedSpeedKts` overrides; `TargetMach` from the
   air vector at/above FL240.
6. **Vertical** (skipped when an approach was installed — the approach owns the vertical path): level when the last 3 samples span ≤ 200 ft and |VS| ≤ 400 fpm (Mode C is 100-ft quantised), or while coasting → altitude to the 100 ft (never a hemispheric snap).

   A feed controller altitude is taken as the assigned and target altitude even when the aircraft is observed level or above it. A departure observed level with no feed altitude keeps the level altitude as assigned and gets no climb via.

   A climb via in force (step 4) lets the published altitudes drive the climb, capped by the feed interim when there is one. With no interim, its top is `NavigationCommandHandler.PublishedClimbViaTopFt`, the highest ceiling on the SID's published legs, else FL190, never below present altitude, and the altitude flown is that top capped in flight by `ClimbViaCruiseCapFt` (the filed single altitude or block ceiling), never below a floor still ahead (`FlightPhysics.FlownClimbViaTopFt`).

   Climbing → keep the rate to interim/assigned/filed, else the next 1 000 ft up. Descending → keep the rate to interim/assigned, else the first at/at-or-below restriction on the installed route below the aircraft, else `max(MVA floor, destination elevation + 2 000 ft rounded up)`; when none of those exist (no MVA coverage, no destination) the aircraft is **levelled off** with a warning rather than seeded an unbounded descent (§5-6-1.a.3).

   Targets are rounded *down* to the 100 ft so a descending aircraft never gets a target above itself. `AssignedAltitude` mirrors the target.

Nothing is transmitted at assume. The `CommandResult` message summarises the seeded state; caveats go to
`PendingWarnings` (amber). Tests: `LiveTrafficAssumeTests`.

## Shadows as runway and ground participants

- **Ground conflict** (`GroundConflictDetector`): a moving shadow classifies as `MovementState.External` — an obstacle
  every simulated ground aircraft yields to (closing-proximity stop/trail limits, crossing resolution; in a mutual stop the
  simulated aircraft is always the holder), never a subject (`ApplyMinLimit` returns for shadows). A stopped shadow is
  `Stationary` (passable with wingtip clearance, like a parked aircraft). A coasting surface track whose delivery silence
  exceeds `LiveTrafficKinematics.CoastGraceFraction` (0.6) of its source's removal window (STARS 54 s; an ASDE-X track reaches its 36 s grace before it coasts, so it drops at the 45 s coast) is dropped from the
  sweep (`LiveTrafficKinematics.IsPastCoastGrace`, which the on-final advisory shares) so a dead feed target cannot pin traffic (explicitly ended tracks are removed promptly anyway). Runway priority:
  the detector writes the per-tick `[JsonIgnore]` flag `Ground.ExternalOnRunway` from `RunwayOccupancy.ClassifyBest` over
  the layout airport's runways (`RunwayOccupancy.AirportRunways`), and `IsOnRunwayByPhase` reads it for shadows.

  A running push or pull within `PushbackBufferFt` of a moving shadow is judged by swept paths, the shadow's a straight line along its heading: where they share a zone the tow holds short of it and the shadow is never limited.
  Where the tow is already in that zone the older pushback or crossing rules judge the pair ([conflict-and-visual-detection.md](conflict-and-visual-detection.md), A push against a routed taxier).
- **Runway advisories** (`RunwaySafetyAdvisor`): a shadow **on the runway surface** (`RunwayOccupancy.Classify` =
  `OnSurface`: lined up, holding, or a landed rollout) makes a landing-family clearance warn "live traffic on runway —
  not clear" (3-10-3.a / 3-10-5.e; `WarnIfLiveTrafficOnRunway`, both overloads); a shadow the observer latched as
  `LandedOnRunway` is named as a rollout and cites 3-10-3.a.1 alone. A coasting shadow is named "CALLSIGN [coasting]" in these warnings and, since dead reckoning cannot say it is landing, rolling out or rolling, draws only the plain "live traffic on runway" warning. A shadow still airborne on the final
  is sequencing (3-10-6.a), not an occupant, and belongs to `WarnIfTrafficOnFinal` (called on LUAW from
  `DepartureClearanceHandler`): the closest shadow on that runway's final within `OnFinalAdvisoryNm` (6 nm) is the
  3-9-4.d traffic to issue to the LUAW aircraft (one-way; the text gives the phrase). A coasting shadow stays named (3-6-3.c, with the `[coasting]` note) until `IsPastCoastGrace`: its silence passes 0.6 × `RemovalAfterSeconds` (STARS 54 s, ERAM 90 s, ASDE-X 36 s). `RunwayOccupancy.IsOnFinal` = approach
  side, ≤ 30° off the final course, cross-track inside a 10° wedge (0.3–1 nm), not climbing; `ClosestFinal` picks one
  runway between parallels (OAK 28L/28R are 0.4 nm apart). Simulated arrivals stay covered by their clearance state.
- **Solo evaluator** (`SoloTrainingEvaluator.ResolveShadowRunwayUse`): a shadow's runway is the one it geometrically uses
  at its destination (else departure) airport via `ClassifyBest` (`Crossing` included — on the pavement is not clear),
  and its `RunwayUseKind` stands in for the phase: `Departing` → departure roll; `OnFinal` (synthesized from
  `ClosestFinal` within 6 nm, matching a simulated arrival's `FinalApproachPhase` window) / `ShortFinal` / `Landing` →
  arrival approach; `Landing|OnSurface` → landing after threshold; not clear while `Landing|OnSurface|Crossing`. After
  liftoff the observer's `DepartedOnRunway` latch keeps it a `Departing` on the latched runway within 1 nm of the
  departure end, so the §3-9-6 / §3-10-3.a.2 landmarks are scored. Airborne separation already included shadows.
- **Runway-use observer** (`SimulationEngine.TickLiveTrafficRunwayUse`, a post-physics spine step right after `TickTaxiEdgeTrails`, once per second on
  every run kind): classifies each shadow against the primary airport, else its destination/departure
  airport. The edge airborne `Landing` → on the ground stamps `CompletionReason.Landed` and sets
  `LiveTraffic.LandedOnRunway`, which makes `Classify` read the rollout as `OnSurface` (geometry cannot tell an 80-kt
  rollout from a takeoff roll); it clears once airborne again or off the pavement. The edge `Departing` → airborne sets
  `DepartedOnRunway` (cleared on the ground or > 1 nm past the departure end). `LatchedRunwayAirport/Designator` remember
  which runway. All are serialized so a restored room keeps the edge state; the later feed removal records a
  `CompletedAircraftRecord` for the debrief.
- **Last runway use** (`RecordShadowRunwayUse`, part of the observer): the observer writes a shadow's `AircraftState.LastRunwayUse`, which departure wake intervals run from. A surface roll opens a use with its start time (place unknown), and liftoff closes it. A touch-and-go records the liftoff with no roll. A full-stop landing or a rejected takeoff (stopped, or off its runway) clears it.

  A departure first seen climbing out over a runway, within 1 nm past its far end, is recorded with its roll start estimated from the type's time to airborne. One that has already descended (a go-around) or a rotorcraft gets no roll. A recent use of the same runway end is left alone.

  Nothing is written, so no wake is owed, for a departure first seen beyond that window. While the track coasts or is silent too long (`GroundAccelerationMaxSilenceSeconds`), no use is created or changed; only a landing clears one. No runway operation is counted and the pose is not touched.
- **Conflict alerts** (`ConflictAlertDetector.IsPairEligible`, shared by `EramConflictDetector`): never shadow↔shadow
  (real pairs are separated by things the sim cannot see — visual, dependent approaches, MARSA — and inter-source
  offsets would manufacture continuous alerts); shadow↔simulated only when the shadow is IFR (filed, not VFR), not
  coasting, its observation is at most `ShadowCaMaxSampleAgeSeconds` (30 s) old — past that the dead-reckoned position
  error rivals the separation standard, which sidelines ERAM shadows (SFDPS delivers ≈ 35–70 s behind) — and not inside
  an internal-airport approach corridor.
  An uncorrelated shadow (`LiveShadowCorrelation.IsUncorrelated`: Unknown rules, or no flight-plan record on a code that is not a VFR conspicuity code, whatever rules the feed carried) never pairs on the STARS pass; on the ERAM pass (`ConflictAlertPath.Eram`) it pairs only while unowned (`ConflictAlertDetector.IsShadowPairEligible`), which makes it a Mode C intruder against a tracked simulated aircraft, and an owned one never pairs
  (`IsPairEligible` takes the `ConflictAlertPath`, and the same 30 s, coasting and corridor gates apply).
  `CASUP <other>` (a track command, so it works on a shadow) toggles the suppression of the pair's active STARS alert from either side (`ActiveConflict.Suppressed`, replayed as an ordinary recorded track command); it no longer silences ERAM STCA for the pair, which is `CO`'s job. Tests: `LiveTrafficConflictAlertTests`.
- **Roll start** (`RunwayOccupancy.IsRolling`): a surface shadow aligned on the pavement is `Departing` past 35 kt, or past
  20 kt while accelerating ≥ 2.5 kt/s over the last 4 s of feed samples (`LiveTrafficKinematics.GroundAcceleration`, a
  least-squares slope of the reported ground speeds — positions are too noisy; `History` now carries `GroundSpeedKts`).
  `GroundAcceleration` is null when the feed itself flags the coast (`SourceCoasting`) or the newest sample is over `GroundAccelerationMaxSilenceSeconds` (10 s) old; a silence-derived coast alone does not void it while samples are fresh.
  That halves the jet-vs-light-single spread of the §3-9-6 / §3-10-3 clocks and seeds `TakeoffPhase` on `ASSUME` earlier.
  A decelerating rejected takeoff drops back to `OnSurface`, and `OccupiedRunwayGoAround.WillBeFlying` projects the
  occupant to rotation speed with the measured acceleration (type ground acceleration when there is none), so an RTO
  never reads as "about to be airborne". The landing-clearance advisory names a rolling shadow separately with the
  3-10-3.a.2 landmark wording.
- **Rotorcraft** (`RunwayOccupancy.ClassifyAirborneRotorcraft`): a helicopter shadow over the pavement below the 100 ft
  air-taxi ceiling is a surface movement (§3-11-3 NOTE) — `Landing` when descending, `OnSurface` below hover-taxi speed
  or along the axis, `Crossing` across it at air-taxi speed; never `ShortFinal` or `Departing`. A preceding rotorcraft has
  no §3-10-3 landmark exception in `OccupiedRunwayGoAround`, and the landing-clearance advisory treats a shadow still in
  the air over the runway (`Landing`) as not clear. `ASSUME` on a descending helicopter installs `HelicopterLandingPhase`.
- Not yet: arrival-runway inference for display, follow-helper lead runway. Tests: `LiveTrafficParticipationTests`.

## Recording and replay

`SimulationEngine.ApplyLiveTrafficSample(callsign, sample, spawnState)` applies a sample (creating the aircraft from
`spawnState` — a shadow's `ToSnapshot()` — when it does not exist) and records `RecordedLiveTrafficSample`; the spawn
state rides only on the creating sample. `RemoveLiveTraffic(callsign, reason)` removes a shadow and records
`RecordedLiveTrafficRemoval`. Both are no-ops for assumed aircraft, and neither records while replaying or in playback
(same guard as `RecordGeneratedAircraftSpawn`).

**The suppressed set is Sim scenario state.** `SimScenarioState.SuppressedLiveTraffic` (callsigns, case-insensitive) holds
every shadow the instructor hid with `DEL`. Live, the `DEL` arm calls `SimulationEngine.HideLiveTraffic`: it adds the
callsign, removes the shadow as `Deleted` (world, beacon, recorded removal) and drops any delayed-queue entry under it; the
room teardown (hub delete, CRC disconnect, assignment) runs through the ordinary `IActionHost.OnAircraftDeleted` consumer.
On replay the recorded removal applies first — it is recorded inside the arm, ahead of the `RecordedCommand` — and
`ApplyRecordedLiveTrafficRemoval` does the same suppress-and-dequeue when `Reason == Deleted`, so the replayed `DEL` text
refuses at the aircraft-exists guard. A feed-sourced removal (`Stale`, `Dropped`, `OutOfScope`, `Disabled`, `Reanchored`)
suppresses nothing: that shadow is meant to come back when the feed re-supplies it. `TickLiveTrafficSync` skips a
suppressed callsign, and on every second live traffic is off it clears the set, before asking the feed port anything — so
the off/on toggle un-hides on every run kind alike. The set rides the snapshot as `ScenarioSnapshotDto.SuppressedLiveTraffic`
(ordinal-sorted, null when empty; restore replaces it; no schema bump): a snapshot-seeded rewind and a planned-restart
restore both start with the set as of their second, and a rewind landing after an off/on toggle shows the shadow again, as
the live run did. Pins: `LiveTrafficRemovalSuppressionTests`, `LiveTrafficSyncStepTests` (round trip, the disabled-second
clear), `LiveTrafficReplayServerTests` (rewinds, the toggle case), `SessionPersistenceTests.PreparedRestart_KeepsADeletedShadowHidden`.

**Samples are pre-tick actions.** Live, samples land in pre-physics of second *t*; `SimulationEngine.IsPreTickAction`
therefore lists `RecordedLiveTrafficSample` next to `RecordedAircraftSpawn`, and every Sim-side replay loop (`Replay`,
`ReplayOneSecond`, `ReplayOneSubTick`) applies them before `TickPrePhysics` of their second. Applying them after the
second would put every replayed second one sample behind and would create the aircraft *after* that second's physics.
Removals apply after the second like other actions. Callers of `ApplyLiveTrafficSample` on a live host must call it from
pre-physics with `ElapsedSeconds` already at the current second so the recorded second matches this placement.

The server hosts mirror this through the same spine step: `ReconstructionHost.ApplyPreTickRecordedActions` applies each
second's pre-tick actions (`SimulationEngine.IsPreTickAction` — `RecordedAircraftSpawn` and `RecordedLiveTrafficSample`, the
latter via `SimulationEngine.ApplyRecordedLiveTrafficSample`, public for this) in `OpenSecond`, after `BeginSecond` (the
`ElapsedSeconds` increment) and before pre-physics, and skips them when the generic post-second cursor reaches them; forward
tape playback does the same through the `LiveRoomHost`, whose `ApplyPreTickRecordedActions` is
`RecordingManager.ApplyPreTickPlaybackActions(second)`. The increment must come first: `ApplyRecordedLiveTrafficSample` resyncs against `ElapsedSeconds`, and a sample carrying
feed latency resynced at *t−1* dead-reckons one second behind the live session (#404 — invisible with zero-latency samples
because of the `max(0, …)` clamp in `LiveTrafficKinematics.Resync`). Removals apply post-second. A spawn-carrying sample also
drops the callsign from the change tracker so a recurring callsign is first-seen again. The live sync stays inert during both
(`IsBroadcastSuppressed` / `IsPlaybackMode`) — otherwise it would spawn unrecorded shadows on top of the tape.

**Feed status.** `ShadowTrafficSync.BroadcastStatusIfChanged` (post-physics) computes `LiveTrafficStatusDto(FeedConfigured,
Connected, LastMessageAgeSeconds, TracksInScope)` from `LiveTrafficStore.FeedConfigured` / `ReportFeedState`
and the room's last scoped query, keeps it on `RoomLiveTrafficState.LastStatus` (seeded to joiners via `RoomStateDto`; before
the first tick `TrainingHub.BuildRoomState` synthesises one from the store so a joiner learns the gate immediately), and
broadcasts `LiveTrafficStatusChanged` immediately when the feed flags or the count change, else at most every 5 s while the
age moves. Client: `ServerConnection.LiveTrafficStatusChanged` → `MainViewModel.LiveTrafficStatus` (display is the client step).

**Server gate.** `FeedConfigured` is the per-deployment `LiveTrafficOptions.Enabled` flag (`LiveTraffic:Enabled`, env
`LiveTraffic__Enabled`; default false, `appsettings.Development.json` turns it on, `docker-compose.yml` reads
`LIVE_TRAFFIC_ENABLED`). `SimControlService.SetLiveTrafficEnabled(true)` refuses with "not enabled on this server" when it is
off (disabling is always allowed); the client binds the session checkbox's `IsVisible` to `MainViewModel.LiveTrafficAvailable`
(`LiveTrafficStatus?.FeedConfigured == true`, reset on `ClearRoomState`), so a gated server never shows the toggle.
`tools/bug_bundle.py actions` / `history` render the live-traffic actions compactly (`LIVE` / `LIVERM` / `LIVEST` tags).
**Export scrub:** when a LADD list is in force (`ILaddListSource`, the ingest service), `RecordingManager.ExportRecordingArchive`
runs `LaddRecordingScrubber` first — a listed shadow becomes `LADD01`, `LADD02`, … on every action, command text, chat and
terminal line, its spawn state loses the feed identity, and the snapshots are regenerated from the scrubbed actions. Replay stays
deterministic (the shadow still flies); the live room's own log is untouched. Covers the aircraft listed *after* it was in a
room, which the parse-time filter cannot.
Every sample also carries its feed provenance — `Instance` (the TRACON / ARTCC / airport that produced the observation) and
`ObservedAtUtc` (the source's own time) — and the room records a `RecordedLiveTrafficStatus` (wall clock, connected, message
age, in-scope count) with every status broadcast while live traffic is on. Neither affects replay; they are what maps a
bundle's sim seconds back to the real-world feed window (see *Reproducing a report* below).

## Server room integration (yaat-server `src/Yaat.Server/LiveTraffic/`)

- **`LiveTrafficStore`** — process-wide singleton of `LiveTrack`s (one immutable record per real aircraft, up to one `LiveView`
  per source; `Freshest` picks the latest). 1° grid index on the freshest position; `Query(ILiveTrafficScope, buffer)`. Written by
  the SWIM ingest below; tests fill it directly.
- **`RoomLiveTrafficScope.Build`** — what the room sees. The student's *own* facility is found by position callsign in the
  facility tree (`TrackOwner.FacilityId` is the STARS facility — a tower position's owner is its TRACON). Center room → the
  `ArtccBoundaryDatabase` polygon + 30 nm, no ceiling. Tower / TRACON room → 25 nm around each of the facility's towers ∪ their
  Class B/C volumes, under `max(tower-cab aircraftVisibilityCeiling, Class B/C top + 2 000)` (tower; AIM 3-2-4 — the outer
  area runs up to the delegated airspace ceiling) or 15 000 ft (TRACON; delegated airspace tops out ~10–17k). No facility or
  geometry → 60 nm around the primary airport under the TRACON ceiling. A non-zero `LiveTrafficCeilingFt` setting always wins.
  Reviewed by aviation-sim-expert. The boundaries are the FAA NASR ARB LOW+HIGH strata (one ring each, union for
  containment) built by `tools/build-artcc-boundaries.py` (re-run per 28-day cycle; Honolulu, San Juan and the oceanic centers
  carry a single UNLIMITED volume; Guam has no ARB segments and is absent), so the 30 nm buffer only covers the handoff band.
- **`LiveTrafficFilter`** (`Yaat.Sim.LiveTraffic`, shared) — which traffic the room shadows, carried on `SimScenarioState.LiveTrafficFilter` as a canonical string (`RULES=VFR;APT=OAK,SFO;MATCH=DEP;NOPLAN=1;CENTER=SUNOL;RADIUS=15`, empty = everything; `TryParse`/`Serialize`/`Describe`).

  Set via `LiveSessionRequestDto.Filter` at Start Live Session or the hub's `SetLiveTrafficFilter` mid-session; `SimControlService.SetLiveTrafficFilter` validates (parse + radius-centre resolution) and canonicalizes before recording it as a `RecordedSettingChange`, so recorded values always parse.

  Two parts gate the per-track spawn/refresh path. The rules part is `LiveTrafficFilterMatcher.Matches` via `LiveTrafficAircraftFactory.RulesOf`: the plan's own rules answer, else the track's own rules signal (`LiveTrack.Rules`, which a TAIS flight-rules signal sets with no other plan data; the latest signal wins); rules still Unknown read VFR on a §5-2-11.a VFR conspicuity code (`LiveShadowCorrelation.IsVfrConspicuityCode`: 1200/1202/1203/1255/1277); Unknown rules on a discrete or missing code = **Unknown** — usually VFR flight following on an assigned code or an uncorrelated IFR plan, so a one-sided rules filter excludes it rather than guessing; only "both" shows it.

  **Flight rules on the shadow.** The shadow keeps the same three states in `AircraftFlightPlan.FlightRules`: `"VFR"`, `"IFR"` or `"UNKNOWN"` (`AircraftFlightPlan.UnknownRules`, `IsUnknownRules`; neither `IsVfr` nor IFR).
  A live shadow's rules are Unknown until a source gives a signal (TAIS `flightRules`, an SFDPS `initialFlightRules`, or a `vfr`/`vfrPlus` altitude), so an ERAM-only flight with plain altitudes stays Unknown.
  `CreateShadow` writes `LiveTrafficAircraftFactory.FlightRulesString(RulesOf(track))` and kinds the filed altitude with it: `PlannedAltitude.Vfr` only for VFR, the plain `PlannedAltitude.Ifr` for IFR and Unknown (only the VFR kind draws a VFR marker), `None` with nothing filed.
  Every sample carries the same string (`LiveTrafficSample.FlightRules`; null in older recordings = no change).
  `SimulationEngine.ApplyLiveTrafficFlightRules`, on the live apply and its replay twin alike, takes a changed value onto the plan and re-kinds a single filed altitude; only a plain single altitude changes kind (`AircraftFlightPlan.ApplyFlightRulesRekindingAltitude`): a block, VFR-on-top, above or fix-qualified altitude keeps its form, and the ERAM assigned altitude survives.

  A controller amendment that changes the rules (`ApplyClearanceFields` → `ApplyFlightRulesAmendment`) sets `AircraftLiveTraffic.FlightRulesAmended`, carried in the snapshot, and from then on the feed no longer changes that shadow's rules.
  A typed ERAM altitude entry (`QZ`, `AM` altitude, `DM`, filing) counts as a rules amendment, since ERAM derives the rules from the altitude typed.
  A flight-plan editor save (CRC's editor and YAAT's own) carries rules only when its altitude text changed, so a save that leaves the altitude as it was amends no rules; an amendment carrying the rules the plan already has is no rules amendment either.

  An **unowned** shadow with Unknown rules is never correlated (`TrackCorrelation.IsEramCorrelated`, which feeds the ERAM target symbol and `AircraftDto.EramIsCorrelated`), whatever it squawks, while its plan data stays on it for `ASSUME`; an owned one correlates through its track as any other.
  That unlinked look is a YAAT display rule for live traffic, not ERAM behaviour: ERAM correlates by code and track (7110.65 §5-2-1.b.2 NOTE).
  The hub's `AircraftDto.FlightRules` carries `"UNKNOWN"` as is; scenario export still writes an Unknown shadow as VFR (`TrainingHub.ShadowFlightPlan`).

  The flight-plan-airport part matches FAA↔ICAO twins via `NavigationDatabase.AirportIdsMatch` (the navdata's pairs, so `HNL`/`PHNL` match); no-plan targets are excluded unless `NOPLAN=1`, and a plan that doesn't carry the *side being asked about* — TAIS plans often hold a single airport — falls to the same toggle instead of hard-missing. A shadow that stops matching is torn down promptly (`Filtered`, one aggregated terminal line naming the count).

  The radius part **replaces the lateral scope** (`RoomLiveTrafficScope.Build` swaps in a single circle at `ResolveFilterCenter` — airport, fix, or FRD — keeping the ceiling; the surface airport survives only if the primary airport lies inside the radius, so distant ground targets aren't stamped with the wrong field), letting a room watch a fix outside its facility's footprint — the set-filter terminal line warns that the home field is no longer covered.

  Aviation-reviewed; the deferred findings (gating CA to the facility volume) are tracked as YAAT-108 (STARS CA ownership gate) and YAAT-3616 (SFDPS census).
- **The sync** — the last pre-physics step, so a sample lands at second *t*, is recorded at *t*, and replays pre-tick at *t*.
  It is split at a feed port (tick-path 04e): `SimulationEngine.TickLiveTrafficSync` (Sim) runs the per-track gates, spawn vs
  refresh and the removal tiers below; the room's port, `ShadowTrafficSync.FeedFor(room)` (server), owns everything that needs
  the wall clock or the store — scope, filter matching, the time anchor, DVR store selection and the inert cases — and the
  server's `OnShadowSpawned` / `OnShadowRemoved` / `OnCallsignInUse` / `OnFilteredOut` / `OnReacquired` consumers do the
  broadcasts and terminal lines. Inert while `IsBroadcastSuppressed` (rewind reconstruction) or in tape
  playback — the recorded samples own the world then. **Time anchor**: `(wallUtc, ElapsedSeconds)` set on the first sync and
  re-set whenever the cadence breaks (elapsed did not advance by exactly one, or > 5 s of wall clock passed — pause, rewind,
  stall); a sample lands at `anchor.Elapsed + (ObservedAtUtc − anchor.Wall)`, clamped to ≤ now. Per track (callsign order): a
  callsign owned by a simulated or assumed aircraft is skipped with one terminal line; a `DEL`-suppressed one is skipped; a new
  one spawns through `SimulationEngine.ApplyLiveTrafficSample` with the `LiveTrafficAircraftFactory` template (type from the
  feed, else the FP, else `ZZZZ`; reported beacon `MarkUsed`; no track owner; `ExternalId` = GUFI; surface tracks get the primary
  `AirportId`) handed over through `OnLiveTrafficSpawned` (the room joins it and broadcasts the spawn; no `AfterAircraftSpawned`); an existing shadow just gets the sample.
- **Removal** — tiered, **explicit lifecycle first, silence last, never observation age**: (1) a store row present but
  *viewless* was ended by the feed itself (TAIS `terminated`/`drop`, SFDPS `DROPPED`/`COMPLETED`) → removed promptly
  (`Dropped`; a landed arrival must not dead-reckon down the runway for a backstop window) — a row *absent* is not that
  signal (a freshly opened DVR replay store starts empty; the live store only forgets at reap) and falls to the backstop;
  (2) a track the store still delivers but outside the room's scope → removed at `SimulationEngine.LiveTrafficOutOfScopeRemovalSeconds`
  (15 s, `OutOfScope`); (3) the silence backstop (`LiveTrafficKinematics.RemovalAfterSeconds`: STARS 90 s, ERAM 150 s,
  ASDE-X 60 s — generous because SCDS publishes selectively, see the coast bullet) removes a shadow with no *new* sample
  applied (`AircraftLiveTraffic.AppliedAtSimSeconds`) for the window (`Stale`, or `Dropped` when the row is gone too).
  The spawn/refresh gate mirrors the backstop: a view not delivered (`LiveView.ReceivedAtUtc`) within its source's window
  is skipped. A feed repeating the same old view still ages out — repeats are never newer than the stored sample, so they
  refresh nothing — and the correlator's stale skip (`StaleMultiple` with `StaleSkipFloor` = 60 s) bounds how old the
  observation behind a fresh delivery can be. The driving view per track is `ShadowTrafficSync.PreferredView`: the ASDE-X
  view while it is still delivered (surface vs airborne must not flap on the ~1 s observation-ordering margin between
  products), else `Freshest`. Teardown mirrors auto-delete in order: `RemoveLiveTraffic`
  (world + recording) → assignments → delayed queue → change tracker → beacon `Release` → `AircraftDeleted` + CRC disconnect.
  `DEL` on a shadow removes it as `Deleted` and adds it to `SimScenarioState.SuppressedLiveTraffic` until live traffic is
  toggled (snapshotted, so rewinds and restarts keep it — see *Recording and replay*);
  turning the setting off removes every shadow as `Disabled` (assumed aircraft stay).
- **Real-world ownership** — the feed's controlling position becomes the shadow's `TrackOwner`.

  The correlator reads TAIS `cps` gated by `ocr` (ownership change reason): a completed state makes cps the owner, but `ocr=pending` makes cps the **receiving** sector of an in-progress handoff (vatsim-server-rs parity — applying cps unconditionally jumps ownership at handoff-initiate); cps shape decides the kind (2-char digit+sector = a sector at the publishing TRACON, one letter = the overlying centre).

  SFDPS `controllingUnit`/`controllingSector` set the ERAM owner and the handoff element the pending one.

  All four ride on `LiveTrafficSample` (recorded → replays reproduce the datablocks) and `LiveTrafficOwnerResolver` (Yaat.Sim) resolves them against the scenario's ArtccConfig into a `TrackOwner` plus the `HandoffPeer`/`OnHandoff` pending display. The owner is the real position callsign when a TCP/sector matches, synthetic with the right subset/sector otherwise.

  The room's own centre matches an ERAM sector anywhere in its tree by number, so `032` = `32`, and the owner takes the matched position's configured sector id, while another centre's sector matches only under a facility node with that centre's id and otherwise stays synthetic, e.g. `ZLA_32`, never the room's same-numbered position.

  **The feed yields silently**: `AircraftTrack.Owner`'s setter clears `OwnerFromLiveFeed` on any ordinary write, so a controller's TRACK takes the target and only a DROP (owner back to null) lets the feed re-apply; `SimulationEngine.TickAutoAccept` skips feed-owned tracks so real-world handoffs complete only when the feed says so.

  `RoomControllerCollector.Collect` fills the CRC OpenPositions topic and the client controller list with synthesized "Real World" positions (ARTCC root + student facility subtree, radar-capable only) during live sessions, so owned tracks point at positions that exist. Tests: `ShadowOwnershipTests`.
- **Real-world scratchpads** — TAIS `scratchPad1`/`scratchPad2` ride `LiveTrack.ScratchPad1/2` →
  `LiveTrafficSample.Scratchpad1/2` (recorded, so replays reproduce them) and land on `AircraftStarsState.Scratchpad1/2`
  in `LiveTrafficOwnerResolver.Apply` under the same feed-yield gate as ownership: null = the feed has never said
  (leave the pad alone), empty = the feed cleared it, and a controller's TRACK stops feed writes until DROP.
  Tests: `ShadowScratchpadTests`.
- **Real-world display state** (same conveyor + feed-yield gate; tests: `ShadowDisplayStateTests`) — TAIS `lld`
  (leader-line direction; kept only from the owning TRACON — anti-flap — and a placeholder means back to default) →
  `GlobalLeaderDirection`; TAIS `assignedBeaconCode` → `Transponder.AssignedCode` (the FP beacon, distinct from the
  reported code); SFDPS `enRoute/pointout` (one entry per `receivingUnit`; en-route state without the element clears,
  a message without en-route state says nothing) → `AircraftEramState.Pointouts`. Owner precedence: a coarse owner
  (single-letter centre cps, no facility) never replaces a specific one, for owner and pending alike; a completed
  ocr still ends a pending handoff even when its coarse owner write is skipped.
- **Wire** — `AircraftStateDto.IsLiveTraffic` / `LiveTrafficStale` / `LiveTrafficSource` / `AssumedFromLiveTraffic` / `LiveTrafficAgeSeconds` (+ client
  `AircraftDto`), all five in `TrainingDtoFingerprint`. `LiveTrafficAgeSeconds` is `DeliverySilenceSeconds` floored to a 5 s step (null for a non-shadow), so it rebroadcasts once per step, not per tick. `AssumedFromLiveTraffic` mirrors the `AircraftState` marker `UNASSUME`
  gates on, so a client can offer the verb; it co-varies with `IsLiveTraffic` today (`Assume` and its rollback write both). Shadows are excluded from auto-TDLS, auto arrival strips and the rolling-call strip
  (`StripSpawnDefault.IsDepartureStripAircraft` / `IsArrivalCandidate` / `IsApproachDepartureCandidate`).

### Live sessions (no authored scenario)

`TrainingHub.StartLiveSession(LiveSessionRequestDto)` → `RoomEngine.StartLiveSessionAsync`: refuses (a failed
`LoadScenarioResult` whose first warning is the reason) when the server has no feed (`SimControlService.LiveTrafficFeedConfigured`),
the position is not in the room's ARTCC, or the airport is unknown to the nav database (FAA/ICAO twin accepted); otherwise
`LiveSessionScenario.Build` serializes a zero-aircraft `Scenario { Id = live:<artcc>:<position>:<airport>, LiveSession = true }`
that goes through the ordinary scenario load, `RoomEngine.StartLiveSessionGuardedAsync` then `ScenarioLifecycleService.CommitPreparedScenario` (so facility resolution, ground layout, recording and
rewind are untouched), then `SetLiveTrafficEnabled(true)`, the ceiling, and `Resume`. `Scenario.LiveSession` (JSON `liveSession`)
→ `ScenarioLoadResult.IsLiveSession` → `SimScenarioState.IsLiveSession` (set at every state construction site: `SimulationEngine`,
`ScenarioLifecycleService` load + rewind) → `IsLiveSession` on `LoadScenarioResult` / `ScenarioLoadedDto` / `RoomStateDto`. It is
a property of the loaded scenario, not a session setting: it survives rewinds and recordings because the JSON does.
`GetArtccFacilityTree(artccId)` returns the `FacilityTreeDto` tree the picker uses: `AirportId` only when the facility id
resolves as an airport (`LiveSessionScenario.IsKnownAirport` — an `AtctTracon` like MC1 is not one), `PrimaryAirportId` =
`ArtccConfigService.PrimaryFacilityAirport` (first underlying airport of the first STARS area: SJC for NCT in the current ZOA config, whose Area A lists the South Bay first; SMF for MC1),
`Airports` = `ResolveFacilityAirports`. The picker's default is the airport the position's callsign names when the facility offers it (`LiveSessionAirportDefaults.PositionAirport`: `OAK_APP` → OAK, `SFO_B_APP` → SFO; `NCT_APP` names none), else own airport → STARS primary → the busiest child's preference. Time model: a paused live session freezes its shadows (the tick loop skips the room);
`RoomTickLoopService.ProcessRoomSecond` at the tape end calls `TakeControl` and keeps running for a live session (instead of
pausing) — the tape's future was only feed samples the store re-supplies; `RoomEngine.GoLive` (hub `GoLive`) = `TakeControl` +
`Resume`, refused outside a live session. **Rejoining real time is a reacquire, not a teleport** (aviation review): when
`ShadowTrafficSync.Anchor` finds the sync non-continuous and the wall gap since `RoomLiveTrafficState.LastSyncWallUtc` (kept across
a rewind's `Reset`) exceeds `ReacquireGapSeconds` (15 s) — or is unknown — `ReacquireAfterGap` removes
every shadow (`LiveTrafficRemovalReason.Reanchored`) so the same second re-spawns them from the store with fresh history (no derived
vertical speed, ground-roll detection or CA prediction straddles the gap), and prints `live traffic rejoined — real traffic moved on
mm:ss; N shadows re-acquired from the feed`. Gaps under 15 s keep their shadows; the next sample re-places them.

**DVR (behind real time).** A live session that pauses does not jump: the first sync after a gap longer than `ReacquireGapSeconds` opens a `RoomLiveTrafficReplay` at `LastSyncWallUtc` (`ShadowTrafficSync.TryStartReplay`; the shadows the room holds are consistent with that instant and are kept).

The replay is a private `LiveTrafficStore` + `SwimTrackCorrelator` + `SwimIngestPipeline` (the LADD list in force) on a `ManualClock`, fed by a background task from `SwimRawLogFollower` — the raw-log directory read as one stamp-ordered stream that follows the hour file the writer is still appending to — starting `LeadIn` (10 min) before the instant so plans and sticky state exist; `IsReady` flips once the lead-in is applied (until then the sync returns early and the badge says PREPARING).

While a replay is on, the sync's "now" is `replay.TargetUtc`, the source store is the replay's, and each synced second calls `replay.Advance(1 s)`; a paused room advances nothing, so pause = DVR and resume continues behind real time. `LiveTrafficReplayFactory` (DI singleton) opens replays from `SwimOptions.RawLog`, refuses an instant outside `Window()` (oldest file hour .. now) or past `MaxConcurrent` (2), and a refusal falls back to the live reacquire with the reason on the terminal.

`RoomEngine.SeekLiveTrafficAsync(utc)` (hub `SeekLiveTraffic`, `StartLiveSession.StartUtc`) drops every non-shadow aircraft (they belong to the timeline being left), removes the shadows (`Reanchored`), opens a fresh replay there and records `RecordedSettingChange("LiveTrafficFeedTimeUtc")` (a no-op on replay — the recorded samples drive it).

The deletions a `SEEK` makes are not replayed: `SimulationEngine.RecordedAppliers` treats `LiveTrafficFeedTimeUtc` as diagnostic, so a replay does not re-run them, and the disconnect coasts they register inherit the gap.

`GoLive` disposes the replay and sets `RoomLiveTrafficState.RejoinLive` so the next sync reacquires from the shared store instead of opening another replay.

`LiveTrafficStatusDto` carries `FeedTimeUtc`, `BehindSeconds` (null while live) and `Preparing`; the client badge shows `LIVE −mm:ss` / `PREPARING`, and clicking it opens `LiveTrafficDvrFlyout` (window from `GetLiveTrafficWindow`, slider + HH:mm → `SeekLiveTraffic`, Go Live).

Replays are disposed on Go Live, seek, live traffic off and room close (`TrainingRoomManager.RemoveRoom`). Tests: `SwimRawLogFollowerTests`, `LiveTrafficDvrTests`. Scrubbing inside the server's raw-log window ("DVR") is built as described here; its design record is in yaat-server's git history (the deleted plan `docs/plans/live-traffic-swim/09-live-sessions.md` §2).

Surface coverage is a property of the feed, not the sim: SMES (ASDE-X/ASSC) publishes surface tracks only for its
equipped airports — 43 in the program; KSFO is one, KOAK is not — so no feed populates the OAK ground view in a live
session, and only brief TAIS rollout tails reach the surface there.

## SWIM ingest (yaat-server `src/Yaat.Server/LiveTraffic/Swim/`)

The feed is the FAA SWIM Cloud Distribution Service (SCDS): two Solace queues, nationwide — STDDS (TAIS terminal tracks +
TRACON flight-plan blocks, SMES/ASDE-X surface position reports) and SFDPS (FIXM en-route tracks + full flight plans). Design and
measurements: yaat-server `docs/plans/live-traffic-swim/04-swim-ingest.md`; deployment: yaat-server `SELF_HOSTING.md`.

- **Transport** — `SwimIngestHostedService` runs, per configured product (`Swim:Stdds` / `Swim:Sfdps`, only while
  `LiveTraffic:Enabled`), a `SolaceSwimFeedSource` (Solace .NET API, AutoAck queue flow, TLS against the bundled DigiCert root,
  exponential reconnect) feeding a bounded drop-oldest channel, and a worker that appends the raw body to the rolling
  `SwimRawLogWriter` window (Brotli per product-hour, one stream per file — a restart inside the hour opens a file named by its first message's second rather than appending — size/age capped; the only history SCDS offers), peeks the root element for
  metrics, parses, and correlates. `SwimReplaySource` drives the same pipeline from raw-log files (the parser/correlator harness
  and the seam for the repro harness in plan 07).
- **Parsing** — `SwimMessageParser` dispatches on the document element's local name (`TATrackAndFlightPlan`, `asdexMsg`,
  `MessageCollection`) to one forward-only `XmlReader` pass each; unknown children are skipped, unknown roots and malformed bodies
  yield null. Every element a parser walks past unread is counted by `parent/child` path (`SwimSchemaDrift`; `unreadElements`
  on `/admin/live-traffic`, listed by `Yaat.SwimSlice summary`) — a new path after a schema revision is a field that moved.
  Emptied FIXM attributes (`nasRouteText=""`, `arrivalPoint=""`) read as absent, never as a value, and `ZZZZ`
  never replaces a real airport. TAIS plan semantics (wire evidence): the single `<airport>` follows the plan
  `<type>` — `A` arrival = destination, `P` proposed departure = **origin**, `E` enroute = none — and `flightRules` `E` is
  the enroute-hosted **IFR** plan (`V` = VFR, `P` = VFR-on-top, also IFR; an absent `flightRules` states nothing). SFDPS states rules by `initialFlightRules` (`VFR`/`IFR`) or by the altitude element (`vfr`/`vfrPlus` = VFR, `vfrOnTopPlus` = IFR; `simple`/`block`/`altFixAlt` state nothing), the altitude winning within one message. Records are partial by design (TAIS sends track-only, plan-only and enhanced-data-only records; ASDE-X partial
  reports carry a position and little else; every SFDPS message is a delta), so the typed records under `Messages/` are nullable
  throughout. Fixtures in `tests/Yaat.Server.Tests/LiveTraffic/Swim/Fixtures/` are real messages from the 2026-08-28 capture
  (airline callsigns only, ICAO24s replaced).
- **Privacy (LADD)** — the SCDS agreement obliges subscribers to filter aircraft on the FAA's Limiting Aircraft Data Displayed
  list (registration, call sign, Mode S address, historical data included). `LaddList.Load` reads the deployment's `yaat-ladd/1`
  JSON (`LiveTraffic:LaddListPath`, built by yaat-server `tools/refresh-ladd.py`, shipped by `deploy-ladd.ps1`) and **fails
  closed**: a missing, unreadable, empty or > 45-day-old list makes the ingest service log `SWIM ingest refused`, set
  `FeedConfigured=false` (room toggle hidden) and never open a flow. `LaddFilter.Apply` runs between parse and correlate and drops
  every TAIS record, ASDE-X report or SFDPS flight carrying a listed identity, so blocked aircraft never reach the correlator's
  indices, the store, a recording or a room; identities accumulate across monthly lists (ever listed = blocked), which is what
  makes replaying an old raw log safe with the current list. The list itself is restricted data: never in the repo or the image.
- **Correlation** — `SwimTrackCorrelator` keys tracks by callsign and resolves identity-less records through
  `(TRACON, track number)`, `(airport, ASDE-X track)`, ICAO24 and ERAM GUFI indices learned from earlier records. One `LiveView`
  per source with **sticky instance** ownership (another TRACON/ARTCC may overwrite only after 12 s / 24 s / 2 s of silence),
  backwards-position (radar sources only — surface turnarounds are real) and older-observation skips, a **stale skip** for positions already 5× the source timeout old when they
  arrive (a durable queue draining its backlog after a reconnect — the record's identity and plan parts still apply), TAIS `terminated`+`delete` and `drop` status dropping the STARS view, track-number
  reuse under a new callsign dropping the old flight's view (turnaround), SFDPS `DROPPED`/`COMPLETED`/`CANCELLED` ending the ERAM
  view, vehicles / `UNKN` / `OPS*` / `PO\d+` ignored. ASDE-X also tracks arrivals on final and departures after liftoff, and
  the ASDE-X view means "on the surface" (`LiveTrafficSample.IsOnGround`), so a report whose Mode S ground bit (`status/gbs`)
  is clear and whose altitude is more than 400 ft above the field (`AirportElevationLookup`, uncorrected pressure altitude
  hence the margin) drops the surface view and leaves STARS/ERAM in charge until the aircraft is back on the ground. An ERAM
  **callsign amendment** (`flightIdentificationPrevious`; never inferred from a GUFI seen under another callsign)
  folds the old entry into the new callsign — views the new one lacks, empty plan fields, every index key — and retires
  the old, so a target never shows twice. An ASDE-X full report whose callsign disagrees with the radar entry holding its Mode S address (a wrong-beacon name) goes to that radar entry, **callsign only** (no type, GUFI, airports or revival), when that entry's own STARS or ERAM record named it with that address, the target is on its live non-coasting radar track (STARS first: live ≤ 12 s, observation gap ≤ 15 s, projected distance ≤ 0.5 NM; ERAM only when no STARS view is live: ≤ 24 s, ≤ 60 s, ≤ 1.0 NM — engineering values measured on a captured hour and reviewed by the aviation expert, not FAA values) and the named flight is not itself on a live radar track there. The ASDE-X track key and its partial reports move with it, and later full reports repeating the same name follow while their address is absent or matches, until the radar entry loses the key or is evicted; `PO\d+` names are never checked and partial reports never run the check. Counters `asdexCallsignOverridden` / `asdexCallsignOffRadarTrack`. A GUFI-keyed flight-plan index (SFDPS publishes plans hours ahead; 6 h TTL)
  fills route / filed altitude / speed / equipment into tracks fill-if-empty when TAIS or ASDE-X links the GUFI. A plan's **rules** (`LiveFlightPlan.Rules`, `LiveTrackRules`) are tri-state: a message stating rules stamps them with the correlator's receipt time (`RulesSignalAt`), the latest signal wins across messages and feeds, and `AbsorbFrom` and the GUFI fill take the other side's rules only when its signal is strictly later; a plan with no signal reads **Unknown**. A rules signal that arrives without other plan data (a TAIS record with only `flightRules`) is kept on the track itself (`LiveTrack.Rules`), the latest signal winning, and `RulesOf` reads it when the plan has none. `Reap()` (every
  60 s) removes views past 10× their timeout, evicts viewless tracks together with every index entry (10 min after the last
  activity, or 6 h for an entry whose plan is still waiting to activate — an ERAM COMPLETED/DROPPED/CANCELLED marks the entry
  `Ended` so a finished flight never lingers for the plan TTL), and expires uncorrelated plans; every change is published to
  `LiveTrafficStore` as an immutable `LiveTrack`. `SwimCorrelatorSoakTests` drives generated nationwide-shaped traffic under
  a fake clock (a small fleet for 9 simulated hours on every run; the full fleet for 24 h under the `Nightly` trait) and asserts
  that store, plan index and identity indices plateau; 2 % of its flights send a wrong ASDE-X name. Soak counters are not deterministic (generator addresses come from `string.GetHashCode`, randomized per process), so compare runs by ratio. The generator never sends a departure-TRACON drop/terminate and in-run spawns get no SFDPS plan ahead of time, so plan-less key resolution is far more frequent than on the real feed. Its output lines print only via `dotnet run --show-live-output on`; they and the capture-replay output carry both override counters.
- **Health** — `LiveTrafficStore.ReportFeedState` (any product connected, last message time) feeds the room status broadcasts;
  meter `Yaat.Server.Swim` carries message counts by root element, drops, broker lag, handle time and store gauges; a
  `SWIM store: …` log line every minute summarises the correlator's counters (including `ASDE-X callsign overridden {N} / off radar track {N}`).

## Reproducing a report (yaat-server plan 07)

"Live traffic did something odd at 17:42Z at NCT" is answered offline from the server's rolling raw log, never by waiting
for the sky to repeat itself:

1. `python tools/bug_bundle.py live-status <bundle> --callsign X` — the feed-health series over the session and, from the
   callsign's samples, the UTC window and facility instance to slice by (prints the `swim-slice.ps1` line to run).
2. `.\swim-slice.ps1 -From <utc> -To <utc> -Artcc ZOA -Facility NCT` — copies the raw-log hour files covering the window
   off the droplet's `yaat-swim-raw` volume (must be inside the retention window; SCDS has no history) and runs yaat-server
   `tools/Yaat.SwimSlice cut`: the facility's TAIS and ASDE-X batches, the SFDPS flights inside its geometry, and every
   flight-plan message for the callsigns/GUFIs the slice carries (from before the window too, so correlation is warm).
3. `dotnet run --project tools/Yaat.SwimSlice -- trace --callsign X <slice>` (yaat-server) — the raw TAIS/ASDE-X/SFDPS records
   for the callsign interleaved with the correlator's decisions (view written, sticky-rejected, backwards, unresolved, rekeyed,
   dropped, terminated, ended, evicted; `CallsignOverridden` "now R (STARS 0.08 nm)" / "now R (continuing)" and `CallsignKept` "radar has R; why" noted under the ASDE-X callsign) and the store's final view of it. `tools/swim-plan-questions.py` Q2x prints the override gap/distance distributions (counts only).
4. A test: `SwimSliceReplay.Load(files, store, ladd, clock)` + `AdvanceTo(utc)` asserts on the store at an instant;
   `SwimReplayHarness.Attach(room, files, ladd)` + `StepRoom(n)` pushes the slice through a real `RoomEngineTestHarness` room
   (its own store and clock) so shadows spawn, coast and get removed exactly as live. Fix; keep a regression fixture only as a
   hand-built raw log from the scrubbed parser fixtures (`SwimReplayHarness.WriteRawLog`).

Raw captures and slices are FAA data: they live under yaat-server `.tmp/` and are never committed or attached to issues.
The same `SwimIngestPipeline` (parse → LADD → correlate) runs live ingest, the harness and the capture test, so what the
harness shows is what the server did.

## Client (yaat `src/Yaat.Client*`)

- **Model** — `AircraftModel.IsLiveTraffic` / `LiveTrafficStale` / `LiveTrafficSource` / `AssumedFromLiveTraffic` / `LiveTrafficAgeSeconds`, copied in `FromDto`
  and `UpdateFromDto`. The Aircraft List **Age** column (after Info, blank for a simulated aircraft, sorted with blanks last by `LiveTrafficAgeSortComparer`) and the menu header's `Last update {N} s ago ({SOURCE})` row (`SharedMenuGroups.AddHeader`, ` · coasting` while stale, frozen at open) read it; `IMenuAircraft` carries `LiveTrafficStale`, `LiveTrafficSource` and `LiveTrafficAgeSeconds` for the row.
  The assume hand-off flips `IsLiveTraffic` in the same `AircraftUpdated`, so every surface below re-evaluates at once.
- **Applicability** — `AircraftCommandApplicability.IsControllable(ac)` (`!IsLiveTraffic || CanAssume(ac)`) gates every maneuver predicate; `CanAssume(ac)` = airborne shadow, which any manoeuvre command auto-assumes server-side (`CommandDispatcher.TryAssumeShadow`), so the menus offer it the All Commands tree a simulated aircraft gets.

  Its situation is Live traffic, whose quick commands are "Assume control" / "Assume and track" (two commands — the server doesn't couple `ASSUME` and `TRACK`); `SharedMenuGroups.AddLiveTrafficAssume` (`Yaat.Client.Core/ContextMenus/`; every view through `AircraftMenuBuilder` / `ClientMenuHost`) also opens All Commands with them.

  The one builder leaves out for an airborne shadow what the server refuses — Ask pilot (read-only queries, `CanAskPilot`) and Edit flight plan (refused ahead of the gate, `CanEditFlightPlan`); Warp goes through the command path and auto-assumes like any other verb — and keeps a surface shadow (not assumable) to Track / Data Block / the view section (Display) / Favorites / All Commands holding only Coordination / Delete.

  `CanUnassume(ac)` = a simulated aircraft that was assumed from the feed (`AssumedFromLiveTraffic && !IsLiveTraffic` — the `ActionArms.Unassume` gate); "Release to live feed" (sends `UNASSUME`) closes All Commands after Warp… on every view (`SharedMenuGroups.AddSimControl`).
- **Bulk assume** — `AssumeLiveTrafficWindow` (session flyout "Assume Live Traffic…", shown while live traffic is on) and the aircraft-list multi-select item "Assume selected live traffic (n)" call the `AssumeLiveTraffic` hub method.

  The server picks candidates (`ShadowAssumeSelector`): every shadow for All, those within `RadiusNm` of a resolved airport/fix/FRD for WithinRadius, both narrowed by the Both / VFR / IFR rules (`RulesOf(AircraftState)`, the store's three-state reading: the shadow's VFR or IFR rules answer, with or without a plan; Unknown rules read VFR on a VFR conspicuity code and otherwise Unknown, which only Both takes), or the listed callsigns for Selected.

  It skips on-ground shadows always and stale ones for All / WithinRadius (an unattended bulk action does not take a coasting track; a hand-picked one does), then issues one recorded `ASSUME` per aircraft under a single room gate. The client prints `Assumed X of Y live aircraft (n on the ground, n stale, n refused)`.
- **Unlinked shadow** — `AircraftModel.IsUnlinkedShadow` is a live-traffic shadow that is uncorrelated (`LiveShadowCorrelation.IsUncorrelated`: Unknown rules, or no flight-plan record on a code that is not a VFR conspicuity code) and unowned, judged from `HasFlightPlanRecord` on the training DTOs so the client and `ConflictAlertDetector` read the same bit; it draws as an unlinked track, not a linked one with a flight plan. The Aircraft List Rules column and the info label read it as `UNK` (`AircraftModel.FlightRulesDisplay`; the plan string stays `UNKNOWN`).

  On a STARS template it takes the Limited block (beacon code, Mode C, ident) even when dwelled or in a conflict; on an ERAM template it takes the beacon LDB (beacon in the callsign slot, Mode C, the special-purpose-code label), likewise dwelled or not.

  A EuroScope tag keeps its level. It shows no reported/assigned squawk line, and neither the MVA tint nor STARS MSAW applies to Unknown rules (`StarsTrackDto.IsMsawInhibited` is true for them, owned or not); an owned shadow draws as an owned track, and `ASSUME` seeds its rules (step 2).
- **Rendering** — `ScopeRenderer` draws a shadow's symbol as a dashed outline circle;
  `TargetColors.StaleAlpha` (128) applies to symbol and datablock when `LiveTrafficStale`. `GroundRenderer.DrawAircraft`
  uses the stroke `_shadowAircraftPaint` for shadows with the same stale alpha. Datablock content is untouched (`Status` = `LIVE` /
  `LIVE CST` from `AircraftStatusDescriber`).
- **Aircraft List** — `MainViewModel.IsAircraftVisible(ac, showOnlyActive, filter, LiveTrafficListFilter)`; the tri-state
  (`All` / `HideLive` / `OnlyLive`, `Yaat.Client.Models.LiveTrafficListFilter`) persists via `UserPreferences.LiveTrafficListFilter`
  and is picked from the status-bar indicator's context flyout (three radio adapters `LiveTrafficListShowAll/HideLive/OnlyLive`).
- **Live sessions** (`MainViewModel.LiveSession.cs`) — **Scenario > Start Live Session…** opens `LiveSessionWindow` (facility
  `TreeView` from `GetArtccFacilityTreeAsync`, positions of the selected facility starred-first, airport combo from
  `LiveSessionAirportDefaults.Resolve` — the tower-cab airports under the position's facility, falling back to the whole ARTCC —
  and a ceiling). It returns a `LiveSessionChoice` (persisted as `UserPreferences.LastLiveSession` for pre-selection);
  `StartLiveSessionAsync` sends `LiveSessionRequestDto`, applies the `LoadScenarioResultDto` through `ApplyScenarioResult`
  like any load, then runs `LoadLiveWeatherCommand`. `IsLiveSession` mirrors the server flag from all three activation DTOs
  (`ApplyScenarioResult`, `OnScenarioLoaded`, `ApplyRoomState`; cleared in `ClearScenarioState`) and drives the timeline badge
  (`LiveSessionBadgeText`: `LIVE` / `PAUSED` / `PLAYBACK` / `LIVE · feed lost`, `DescribeLiveSession` is the pure projection)
  plus `ShowGoLive` (paused or playback) — `GoLiveCommand` → `GoLiveAsync`. A live session hides the scenario `PLAYBACK`
  badge and Take Control (`ShowPlaybackBadge` / `ShowTakeControl`). `CanStartLiveSession` = `CanLoadScenario && LiveTrafficAvailable`.
- **Filters UI** — `LiveTrafficFilterEditor` (Views/, structured fields over the canonical string; `SetFilterText` /
  `TryGetFilterText` with inline error) is hosted by `LiveSessionWindow`'s **Filters** tab (with the ceiling, which moved
  there from the Position row; `LiveSessionChoice.Filter` persists it) and by `LiveTrafficFilterWindow`, opened from
  **Live Traffic Filters…** in the session-settings flyout; applying sets `SessionLiveTrafficFilter` →
  `SetLiveTrafficFilterAsync` (refusals land in the status bar), and `SessionLiveTrafficFilterSummary` shows the
  `Describe()` form under the button.
- **Session flyout / status bar** — `SessionLiveTrafficEnabled` + `SessionLiveTrafficCeilingFt` (both under the echo guard;
  a refused enable reverts the checkbox and prints the reason). The sim-rate picker binds `IsEnabled` to
  `!SessionLiveTrafficEnabled` (`SimRateToolTip`). `LiveTrafficStatusText` (`FormatLiveTrafficStatus`) renders
  `LiveTrafficStatusDto` as `LIVE · n tracks · age s` / `LIVE · disconnected` / `LIVE · not configured`, visible only while the
  session flag is on (`IsLiveTrafficStatusVisible`).

## Tests

`tests/Yaat.Client.Tests/`: `AircraftCommandApplicabilityTests` (shadow → only Assume; surface shadow → nothing; assumed →
normal; `CanUnassume` only for an assumed simulated aircraft), `AircraftModelAssumedFromLiveTrafficTests` (DTO → model, both edges), `AircraftViewFilterTests` (tri-state), `LiveTrafficStatusTextTests`;
`tests/Yaat.Client.UI.Tests/ViewModels/MainViewModelLiveSessionTests` (badge projection, Go Live chrome) and
`Services/LiveSessionAirportDefaultsTests` (tower / TRACON / center airport defaults). yaat-server
`tests/Yaat.Server.Tests/LiveTraffic/LiveSessionTests`: the synthesized scenario round-trips through `ScenarioLoader`, `StartLiveSessionAsync`
loads + enables + resumes, refusals (no feed / unknown position / unknown airport), the facility tree, the live-session tape-end rule
against `RoomTickLoopService.ProcessRoomSecond` (and the authored-scenario pause it keeps), `GoLive`.

`tests/Yaat.Sim.Tests/LiveTraffic/`: `LiveTrafficKinematicsTests` (dead reckoning, 4 Hz motion, air vector under a
100-kt crosswind, coast timing, out-of-order/jump samples, derived VS, surface pose, snapshot round trip, status,
pilot-AI skip), `LiveTrafficCommandGateTests`, `LiveTrafficReplayTests` (live run vs `Replay` vs `ReplayOneSecond`
positions identical to 0.001 nm).
