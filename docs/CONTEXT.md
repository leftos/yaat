# YAAT

Instructor/RPO client and training server for VATSIM air traffic control training. `Yaat.Sim` owns
the simulation; every other project is a way of driving or displaying it.

This glossary fixes the words that have caused real confusion. It is a glossary, not a spec — no
implementation detail, no decisions. Decisions live in [`docs/adr/`](adr/).

## Simulation execution

**Sim-second**:
One second of simulated time, structured as PrePhysics, four physics sub-ticks, PostPhysics, and the
end-of-second steps. The unit every run advances by.
_Avoid_: tick (ambiguous between the sim-second and one physics sub-tick — say which)

**Spine**:
The single ordered definition of the simulation-affecting steps in a sim-second. There is exactly
one, it lives in `Yaat.Sim`, and every run iterates it rather than keeping its own list.
_Avoid_: pipeline, tick list, post-physics list

**Step**:
One member of the spine.
_Avoid_: stage, phase (phase means an aircraft's flight phase in this codebase and nothing else)

**Segment**:
One of the five parts of a sim-second the spine is entered by: begin, open, pre-physics, physics, post-physics,
end-of-second. A run that cannot advance a whole second at once (the sub-tick replay step) composes segments.
_Avoid_: phase, stage

**Host**:
The collaborator a run supplies to the spine: it provides each step's arguments and consumes each
step's results. One meaning in the simulation, reclaimed from six unrelated prior uses; the controller AI's is **Host (controller AI)**.
_Avoid_: sink, adapter, driver

**Run profile**:
What kind of run this is and, consequently, what is allowed to differ from any other run. Separate
from the host on purpose, so a step can ask its host for an argument without being able to ask it
whether this is a replay.
_Avoid_: mode, context, environment

**Run kind**:
A value of the run profile: live, replay, test, or soak.

**State-equivalence**:
The contract between runs: given the same inputs, every run kind produces the same world state.

**Oracle**:
The mechanical test of state-equivalence — it runs one scenario under several run kinds and compares
the resulting state, rather than relying on anyone having classified the steps correctly.

**Recorded input**:
A value the simulation consumes but does not derive, captured so a replay reproduces it rather than
recomputing it. Attendance is the first of these.

**Live checkpoint**:
A compressed snapshot a live room keeps every 60 sim-seconds, so a rewind or seek re-runs at most a minute instead of the whole session; kept for the session, never exported.

**Attendance**:
Which controller positions are currently being worked. Live, it derives from connections; everywhere
else it is a recorded input.
_Avoid_: staffing (staffing means which positions the controller AI has been configured to work)

**Wire projection**:
The server-side mapping between a simulation concept and the CRC wire records that carry it. The
projection is the server's; the concept is the simulation's.

**Coast**:
The interval during which a track that has gone away is still displayed before its delete is emitted.
Measured in sim-seconds.

**Joined session**:
A second connection to the CRC hub (such as vEDST) that attaches to a session another client (CRC) started, via `JoinSession`. It sees that session's position, room and active state but holds no position of its own, so it never counts toward attendance.

**Resource pin**:
The airport layouts and ARTCC configs a room's scenario load used, held on the room so a restart, rewind, export or session restore rebuilds the simulation from the same data rather than the live vNAS caches. It is replaced only by the next scenario or recording load, and cleared by an unload.

A recording archive load or a session restore seeds it from the archive's bundled layouts and missing-map airports, and reads only the airports the archive lacks from the live caches. Once seeded it is sealed: an airport first named mid-session has no layout in it (runways only), is never fetched and never joins the pin.
_Avoid_: snapshot (that is the simulation state, not its reference data)

**Bundled layout**:
An airport's parsed ground layout, with the source GeoJSON it was parsed from, written into a recording archive or a room checkpoint (`layouts/`, `airport-geojson/`, keyed by the layout's own airport ID). Every airport the room pinned is bundled, whether or not an aircraft referenced it, so a replay or restore runs on the graph its snapshots were taken on.

**Local layout override**:
An airport map file (GeoJSON) a member uploads for one scenario load, pinned for that room in place of the airport's vNAS map and carried into its recordings and checkpoints.

**Missing-map airport**:
An airport the room pinned with no ground map (vNAS had none for it, or its map could not be fetched or parsed), listed by FAA code in an archive's `MissingLayoutAirportIds` so a load pins it with no map too instead of fetching one live.

**Layout format version**:
The format an archive's bundled layouts were written in (`LayoutFormatVersion`, `RecordingArchive.CurrentLayoutFormatVersion`). A load reads bundled layouts only in the current format; in an older or newer one, or none recorded, those airports are pinned from the live layouts, except a local layout override, which is parsed again from its bundled GeoJSON; its missing-map airports are still kept.

**Resource manifest**:
What a scenario JSON will make the server fetch — its ARTCC, the roster's neighbouring ARTCCs and every airport it names — read without loading anything (`ScenarioResourceManifest`).

**Map-required airport**:
An airport in the resource manifest whose full ground map the load needs: the primary airport, and each airport an aircraft parks at or spawns on the ground at. A missing map there is a load warning; elsewhere it is not.

**Active end** (of a runway):
The end of a runway the room's active runways list; a pilot names a runway by its active end (the nearer when both are listed, the nearest end when neither is), except a runway the aircraft landed on or departs from, which keeps its assigned end (`RunwayCrossingEnd.Spoken`). The terminal messages, the "Holding Short 1R" phase name and status line, the warnings, the CROSS menu item and the AI Ground controller's CROSS name a runway the same way, and a typed end is echoed as typed.

**Active runways**:
The runway ends a room is using, per airport, each for departures, arrivals or both (`ActiveRunways`): room state, not the controller AI's single runway-in-use guess.

**Carried answer** (of the active runways):
The mentor's answer to the load prompt, or the last live `ARWY`, kept on the room per scenario (an answer of `NONE` is an empty list). A load of the same scenario starts on it; a restart starts on the list in use, and a rewind on what the session started on (`InitialActiveRunways`).

**Carried crossing**:
The runway-crossing hold short a new `TAXI` or `TAXIAUTO` route starts with already cleared, because of the runway the aircraft is at, on or crossing (`GroundCommandHandler.CarriedCrossing`): the bar it leaves by (not one it later comes back over), a crossing under way or released, or, in a room with an RPO, the bar it holds short of. A later bar of the same runway takes its own `CROSS`.

**ScenarioAnswers**:
The room's store of per-scenario answers (`TrainingRoom.ScenarioAnswers`): the carried active runways and the lowest position worked, each keyed by normalized scenario id; only a load reads them.

**Implied active runways**:
The runway ends a loaded scenario implies per airport, read from its aircraft (loaded phases, expected approach, parsed preset commands, never dispatched) and its arrival generators, else the primary airport's facility knowledge (`ImpliedActiveRunways.For`). With no sidecar naming runways it pre-fills the mentor's prompt; the room takes it only where it names every runway.

**Towered airport**:
An airport with a tower facility (`Atct`, `AtctTracon`, `AtctRapcon`) in the room's own ARTCC config, a scenario roster ARTCC's config or a geographic neighbour ARTCC's config (`ToweredAirports`); every other airport is untowered. An id matches in either spelling (`OAK`/`KOAK`) and, outside the CONUS, through the navigation data's FAA/ICAO pairing (`ANC`/`PANC`). It decides whether an airport-level `CVA` needs a runway, and rides the recording as `towered-airports.json.br`.

**Scenario sidecar**:
An authored per-scenario JSON file, `Data/ARTCCs/{ARTCC}/Scenarios/{scenario id}.json`, carrying settings the vNAS scenario lacks (its active runways, the lowest position a solo student works, the YAAT-only kinds); unlike the per-airport ground sidecar, and not the working copy's `{id}.meta.json` (see Working copy), which the store keeps beside the copy. The Scenario Editor never writes that folder: a working copy's own sidecar is `{id}.sidecar.json` in the store's `local` folder, beside the copy, seeded once from the bundled file for its id when the copy is made from the vNAS mirror.

**Pre-fill** (of the load prompt):
The implied active runways shown in the session-setup prompt's runway rows (`ActiveRunwaysSetupDto.Prefill`) for the mentor to edit or accept; a guess, not the room's list until OK sends it.

**Session-setup prompt**:
The questions a scenario load, or switching solo training on, puts to its client in the "Session setup" popup (`SessionSetupPromptDto`): the mentor's active runways and the solo student's positions it works. A section is absent when it does not apply or is already settled.

**Preset**:
A command the scenario gives one aircraft (`presetCommands`), dispatched at load or at its `timeOffset`, and scripted rather than spoken by the student: it does not count as the student's contact with the pilot.

**Runway spawn**:
An aircraft the scenario starts lined up on a runway (`OnRunway`), as opposed to a ground spawn at a stand or on a taxiway.
_Avoid_: runway departure (any departure ends up on a runway), on-runway aircraft

**Spawns win whole**:
At an airport that any loaded aircraft gives a runway, the implied active runways are exactly the ends those aircraft use; facility knowledge and the generic rule are not consulted there.

**Prepare / commit**:
The two halves of a scenario load. Prepare reads the manifest, fetches the resources and builds the aircraft without touching the room or holding its tick gate; commit swaps the prepared scenario into the room under the gate, CPU only.

**Load flag**:
The per-room marker (`TrainingRoom.LoadingBy`) a scenario, live-session or recording load holds from before its fetches until after its broadcast. While it is held a second load, unload, restart, rewind, recording load and room close are refused, so nothing can change the room between prepare and commit.

**Step table**:
The list of a scenario load's steps (read, ARTCC configuration, airport layouts, build aircraft, set up the room, re-apply weather, and for a live session start live traffic), each with a state, a detail line and its problems, sent whole to the loader in every progress event and drawn by the client's load overlay.

## Controller actions

**Action**:
One thing a controller did to the simulation — a typed command, a CRC keyboard entry, an AI position's
instruction — as one text, one issuer and one verdict. The unit the action log holds.
_Avoid_: command (a command is the text; an action is the text plus who issued it and what it did), event

**Action router**:
The single route every action takes, on every run kind, from text to effect. There is exactly one,
it lives in `Yaat.Sim`, and no entry point decides anything the router decides.
_Avoid_: dispatch chain, handler chain, command pipeline (the pipeline is the whole path from keyboard to aircraft)

**Ops config**:
A TDLS operational configuration of a facility (SFO, OAK, BOS): its own SIDs, each transition with its own defaults, so an east/west runway split issues different clearances. A bare `CTO` finds the departure's SID in the facility's SID list or in any ops config, not only the active one.

**RPO room**:
Any room not in solo training (`!SoloTrainingMode`), an instructor room with no pilot operator included: a person, not the sim, launches its departures and answers for its pilots.
_Avoid_: instructor room (as a contrast to RPO room; the code draws no line between them)

**RPO-only command**:
A command only a pilot operator may give, because it makes a pilot do something no controller instruction can, such as
FOLLOWF, CVAF, RFISF, RTISF or CLANDF. Solo training refuses them unless the scenario's recorded `SoloRpoCommandsAllowed`
flag is set (`DispatchContext.RefusesRpoOnly`).

**Kind**:
What sort of action a text is, decided once by the router before anything runs. Every text has exactly
one kind; a text with none is an error, never a default.
_Avoid_: category, verb type

**Arm**:
The router's body for one kind: either simulation logic, or a slot the host fills because the state
is still the host's.
_Avoid_: handler, branch, case

**Armed report**:
A pilot report the controller has requested (`REPORT` a pattern leg, a mile final, a fix, or reaching or leaving an altitude) that the sim holds until the pilot makes it or it is cancelled. Carried on the wire as `ArmedReports`.

**Scope**:
What the router resolves before an arm runs — nothing, a callsign, a present aircraft, or the acting
position. A property of the kind, not of the recorded text.
_Avoid_: target, addressee

**Sent without a selection**:
A typed verb the desktop client sends with an empty callsign whatever aircraft is selected, because the room or the issuing position (or, for GHOST and TIMER, its own argument) addresses it: `CommandScopes.SendsWithoutSelection`. A malformed one is refused with the parser's reason, never as a missing aircraft.
_Avoid_: global command (`CommandDefinition.IsGlobal` is a different question: the pilot never answers Unable)

**Altitude in force**:
A route altitude restriction that drives the aircraft now, decided by its restriction source (`AltitudeRestrictionInForce`): a controller's crossing always, a pattern-phase point while that phase flies, a published approach altitude once an approach clearance is active or a deferred one's connecting fix is behind the aircraft, a published SID or STAR altitude only under a climb via or descend via. A maintain leaves the published altitudes on the route but out of force.
_Avoid_: active restriction (a restriction's speed applies whether or not its altitude is in force)

**Chain frontier**:
A transmission's first block the queue has not passed (`CommandQueue.FrontierOf`, keyed by `CommandBlock.TransmissionId`). Each transmission's chain advances on its own frontier, so one chain never holds another.
_Avoid_: cursor (the queue has none; `CurrentBlockIndex` is only the first block not passed)

**Clearance-limit direct**:
The route target (`NavigationTarget.IsClearanceLimitDirect`) an airborne aircraft flies to its cleared destination when its route runs out. It is not a fix the controller cleared: a route holding only it counts as no route (`ControlTargets.HasRouteToFly`), and a fix appended to the route replaces it.
_Avoid_: destination fix

**Clearance-limit hold**:
The hold an IFR aircraft enters over its cleared destination on reaching the end of the clearance-limit direct (`HoldingPatternPhase.IsClearanceLimitHold`): inbound on the course the direct arrived on, right turns, standard leg. A solo pilot reports it and asks for further clearance; a lateral clearance ends it.
_Avoid_: destination hold

**Cleared destination**:
The airport the pilot was cleared to (`AircraftState.ClearedDestination`): the filed destination at spawn, then `APT`, or at a live-traffic assume. Pilot-side: a scope or Flight Plan Editor amendment of the filed destination never changes it.
_Avoid_: filed destination (that is the scope-editable `FlightPlan.Destination`)

**Connecting fix** (of a deferred approach clearance):
The STAR or route fix a `CAPP` given while the aircraft is still on the STAR joins at (`PendingApproachInfo.ConnectingFix`), or the fix of a later direct that skips it. The approach's published altitudes bind only once the aircraft is past it; until then it keeps its last assigned altitude.
_Avoid_: join fix

**Filed cruise altitude (pilot's copy)**:
The altitude the pilot filed when the aircraft was created (`AircraftState.FiledCruiseAltitudeFt`): what a departure with no assigned altitude and no SID altitude climbs to.

Taken at spawn (a live-traffic assume keeps the shadow's and never takes one, so a shadow whose feed filed none stays unset), and, while unset, by the first filing that carries an altitude (any amendment with a route, departure, destination or type, which every editor save is). Pilot-side: once taken, a later STARS `++ddd`, `CRUISE`/`QZ`, ERAM `QZ`/`AM`/`DM` or Flight Plan Editor altitude change updates the plan, never the climb.
_Avoid_: filed altitude (that is the scope-editable `FlightPlan.Altitude`)

**Climb-via cap**:
The altitude a climb via is capped at (`AircraftState.ClimbViaCruiseCapFt`), recorded at filing beside the filed cruise altitude from the filed altitude's form: a single altitude caps at itself, a block at its ceiling; an above form, a fix-qualified form, VFR and VFR-on-top give none. No amendment changes it.

**Finished direct**:
A direct or `CFIX` whose aircraft has sequenced its typed fix (`TrackedCommand.HasReachedFix`), whatever route is still ahead. The part queued behind it starts there, not when the route is flown out; a fix cut from the route unflown never finishes it, and cutting it drops what waits behind the direct.
_Avoid_: completed direct (a direct also completes when no route is left to fly)

**Flag**:
A timeline bookmark with a note: the `FLAG <note>` command places it at the current second, about the aircraft typed before the verb or about none; a right-click's Flag… places it at the second of the click or of the clicked terminal line. A flag about an aircraft also carries the AI controller's last reason for it by that second, when there is one. It is never recorded in the action log.

**Latent restriction**:
A published route altitude or speed restriction the radar Show-nav-route overlay draws dimmed because it is on the route but does not bind now. An altitude (`AltitudeRestrictionInForce.IsShownLatent`) is latent when it is not in force by its restriction source, or is a published restriction above a climb via's "except maintain" top or below a descend via's bottom.

A published SID or STAR speed (`NavRouteSpeedLatency.LatentAlongRoute`, judged by `FlightPhysics.PublishedSpeedApplies`) is latent when an ATC speed or a delete-speed-restrictions is in force at that fix, judged fix by fix past crossings that revert or resume. A controller's crossing speed is never latent.
_Avoid_: inactive restriction, cancelled restriction (a maintain does not delete it, and a later via clearance makes it bind again)

**Navigation follow-on**:
The block a `JRADO`, `JRADI`, `JAWY` or `DEPART` dispatch inserts directly behind itself (`CommandQueue.InsertFollowUp`, flagged `CommandBlock.IsNavigationFollowUp`) to fire at the intercept or the fix, so the next `;` block waits behind it. A later lateral instruction discards it with its chain; a block the controller typed in the same shape is an ordinary conditional.
_Avoid_: conditional (a typed `AT OAK120 JRADO OAK120` is one; a follow-on is part of its immediate instruction)

**On the go**:
Climbing out again after a touch-and-go, stop-and-go, low approach or go-around, which an `OTG` instruction waits for. An IFR go-around outside a traffic pattern flies the waiting heading and altitude from its start (`OnTheGoClimbOut`).
_Avoid_: on the missed (the published missed approach, which those replace)

**On the published path**:
A kept DCT's skip of fixes on a cleared approach's published path: every skipped leg is within 5 degrees of the direct track and every skipped fix within 1 NM of it (a YAAT convention, `ApproachOnPath.OnPublishedPath`). A direct on the path keeps descending by the published altitudes; one off it holds the present altitude to the DCT fix (AIM 5-4-7.f).
_Avoid_: on course, on the final course (that is the final approach course, not the published path)

**Restriction source**:
Who wrote a route altitude restriction (`CifpAltitudeRestriction.Source`, a `CifpAltitudeRestrictionSource`): Procedure (a SID's or STAR's published restriction, the default), Approach (a published approach-segment altitude inserted with an approach clearance), Atc (a controller's crossing, from a CFIX or constrained DCTF), or System (a point a phase inserts as the pilot's own plan: pattern entry, teardrop re-entry). It decides whether the altitude is in force.
_Avoid_: crossing stamp (that one is the transmission id `CrossingTransmissionId`, which names the transmission, not the writer)

**Running leg**:
The applied, unfinished lateral command at a transmission's chain frontier (`CommandDispatcher.IsRunningLeg`): the direct or vector the aircraft is flying now. A heading or direct that replaces it drops what waits behind it; `ADCT`, `ADCTF` and `DEPART` from a fix ahead fly it on. A direct past its typed fix is a finished direct, no longer a running leg.

**Runway operation**:
The event at which an aircraft has used the runway: a liftoff off it, a touch-and-go's touchdown, a stop-and-go's complete stop, a full-stop touchdown on it, or a low approach's crossing of the landing threshold.

**SID initial altitude**:
The TDLS `DefaultInitialAlt` of a SID transition: the "maintain" altitude a bare `CTO`, `CTOPP` or `LUAW` gives a departure on that SID when the transition's TDLS default carries no climb via (`AircraftProcedure.SidInitialAltitudeFt`). A "- - - -" placeholder is no value. The facility's `InitialAlts` dropdown is never it.
_Avoid_: initial-altitude cap, SID hold altitude

**Speed restated in transmission**:
The fact that the speed in force was accepted in the DVIA, CVIA or approach clearance's own transmission or a later one (`ControlTargets.AssignedSpeedTransmissionId` at or after the clearance's transmission id, tested by `NavigationCommandHandler.SpeedStandsUnderClearance`), which then leaves that speed standing instead of cancelling it (7110.65 5-7-1.c, d).

Judged when the clearance fires: a speed of the same transmission that has not fired yet, never fires or is refused restates nothing. A crossing speed does not count.
_Avoid_: speed in block

**Speed revert**:
The speed a `CFIX` or constrained `DCTF` with a speed restores once the aircraft passes its crossing fix (`NavigationTarget.RevertSpeed` and kin). Not applied in a hold or inside the final gate (`FlightCommandHandler.SpeedRevertForbidden`).
_Avoid_: speed restore

**Speed stamp**:
The transmission id (`NavigationTarget.SpeedTransmissionId`) of the transmission that set a fix's crossing speed: a CFIX carrying a speed, a constrained DCTF's speed constraint, or a `DVIA SPD n FIX`. Null when the speed is the procedure's or there is none, so an altitude-only CFIX leaves it alone.

A DVIA, CVIA or approach clearance in the same transmission keeps the speed; a later one gives the fix its published speed back, and crossing a stamped fix is never remembered as a published speed. The fix's crossing altitude has its own stamp, `CrossingTransmissionId`.
_Avoid_: crossing stamp (that one answers for the altitude only)

**Top altitude** (of a SID):
The altitude a climb via climbs to, held in `AircraftProcedure.ClimbViaTargetFt`: the SID's ARTCC TDLS "EXC MAINT" altitude, else its TDLS initial altitude, else the highest altitude the SID publishes on the legs flown (the common leg and runway transition when no enroute transition is identifiable; CIFP does not code the charted top).

`CVIA nnn` names it directly. A bare `CTO`, `CTOPP` or `LUAW` whose SID transition's TDLS default is a climb via puts it in force from takeoff with the same top ("EXC MAINT X" as `CVIA X`). An ATC-assigned one (`CVIA nnn`, a TDLS EXC MAINT) is what the check-in reports ("for nnn").
_Avoid_: ceiling (`SidViaCeiling` is only the assigned "except maintain" altitude, and a restriction ahead can lower the target below the top)

**Tower plan**:
The controller's stated intent for an aircraft after the runway (transfer to departure, keep in the pattern, or land to a full stop). An aircraft about which the controller has stated nothing has none, and a full-stop touchdown clears it. A transfer or keep plan is in effect at once or after the next runway operation, and pending until then.

**Tower traffic role**:
What an aircraft is to the tower at a moment: departure, pattern, arrival or none, computed from its tower plan, its runway operations, whether it is on the ground and whom it is tuned to, and never stored.

**Transfer point**:
Where a departure becomes due for transfer to departure control, as its tower plan says: about 1/2 mile beyond the runway end, never on a pattern exit's legs, or for a missed approach off an instrument approach once past the landing threshold and 1/2 mile clear.

**Transmission id**:
The per-aircraft number (`CommandQueue.LastTransmissionId`) every accepted transmission takes (a refused one hands it back), shared by every block that transmission queues and stamped on the fixes a CFIX, a constrained DCTF or a `DVIA SPD n FIX` constrains and, when a speed command applies, on the assignment in force (`ControlTargets.AssignedSpeedTransmissionId`).

A descend via compares it to tell a crossing restated in its own transmission, which it keeps, from an earlier one, which it supersedes. A DVIA or CVIA stamps it on the aircraft (`AircraftProcedure.StarViaTransmissionId` / `ClimbViaTransmissionId`) so a CFIX of the same transmission knows the via clearance has applied.
_Avoid_: command id, sequence number (a transmission is the whole `;`/`,` text sent to one aircraft at once)

**Typed fix**:
A fix the controller typed in a direct (`TypedFixCount` of the command), as against the filed route's remainder the parser appends behind it. The last one is where the direct is finished.

**Waiting part**:
A part of a line (the text between two semicolons) that does not act as the line is sent: every part but the first, and a first part behind a `WAIT` or a condition. A `&nav` alias in it is picked when the part runs, from the route flown then; one that names nothing drops the part alone with a warning (docs/command-chaining.md, Abort on fire-time failure).
_Avoid_: deferred part (a deferral is the `WAIT`/`BEHIND` record the simulator holds)

**Baked draw**:
A value a live action drew — a reaction delay, a spawned aircraft, a strip id — carried on its record
so every later run reuses it instead of drawing again.
_Avoid_: cached value, seed

**Derived record**:
A record of a state change no verb names, written by whatever made the change so that a later run
reproduces it.
_Avoid_: synthetic action, side-effect record

**Replay fidelity**:
The property that a recorded action reaches the same verdict when re-applied as it did live. A
difference is reported, never hidden by dropping the record.
_Avoid_: determinism (determinism is the same-seed, same-world property of the simulation itself)

## Ground movement

**Break-off** (of a follow):
A `HOLD` given to a `FOLLOWG` follower ends the follow: the aircraft brakes to rest and holds in position, and `RES` does not resume the follow. A follower inside a runway's holding position marking holds on the crossing it was cleared across and finishes it at rest; one that comes to rest with its tail still inside a runway reports not clear of it (`FollowingPhase.BreakOff`, `HoldingInPositionPhase.AfterFollowBreakOff`, docs/ground/navigator.md).

**Circle of waits** (AI Ground):
A taxi request whose blocking traffic waits, through any chain of the **Wait graph**, a physical yield or a give-way order, on the asker itself, so a standby would never end (`TaxiChoice`).
_Avoid_: wait cycle (aircraft already stopped, found by the ground conflict detector)

**Corner fillet override**:
A sidecar `cornerFillets` entry that edits the fillet of one taxiway corner, named by the corner's pre-fillet apex, its two taxiways and each arm's true bearing from the apex. It carries up to four edits: `suppress`, `radiusFt`, `force` and `tangentFt` (docs/ground/fillet-generator.md, "Per-corner overrides").

**Crossing claim**:
A runway crossing that claims a runway before the crosser is on it: approved between the AI positions, or cleared across a bar the aircraft holds at or is near (`RunwayClaims`). The controller AI holds back a crossing that would free a takeoff clearance onto a claimed runway (`CrossingSafety`, which leaves some claimants out), and a newer one whose claim would keep an older asker waiting to depart. The takeoff and landing gates stay closed while another aircraft's crossing claims the judged runway.

**Crossing ledger**:
The record of the runway crossings the positions of one run have asked of each other and approved, held in the controller AI's core (`CrossingLedger`).

**Crossing release**:
The point at which a departing, landing or back-taxiing aircraft stops closing the controller AI's runway crossing: a departure past the crossing point by its own length, or airborne and turned away from the runway (`CrossingGate`, docs/runway-fouling.md).

It also covers an arrival with its landing roll complete, past the point by the lander margin and not coming back, or vacated, or turning off onto an exit wholly before the point; a back-taxi past the point by the lander margin, moving away on a route that leaves the runway ahead.

**Crossing traffic**:
To the takeoff gate, the other aircraft using a runway whose pavement or flight path crosses the departure's (`CrossingTrafficRow`): not an aircraft crossing the departure's own runway, which is a **Crossing claim** or a **Surface use**.

**Deferred request** (AI Ground):
A taxi request whose think time had run when the position could not transmit; if it still cannot be answered when next reached, it gets a plain `STBY`, once per asking (`TaxiDeferrals`).

**Departure bar**:
The hold-short bar where a departure's taxi route ends at its departure runway.

**Edge kind**:
What sort of wait an edge of the ground conflict detector's wait-for graph is (`EdgeKind`): `Hard` (a stop no order chose), `Trail` (behind a moving blocker) or `Priority` (an order named the holder); recorded, not yet read (docs/conflict-and-visual-detection.md).

**Fillet report**:
What one fillet pass did at each corner (built, chord-degraded or skipped, with the reason and the radii) and how it matched each corner fillet override (matched, orphaned when no corner fits, ambiguous when several do) and what effect it had (an override effect); returned on `FilletStatistics.Report`, never stored on the layout (docs/ground/fillet-generator.md, "The fillet report").

**Forced corner**:
A corner a corner fillet override's `force` plans past the checks that would skip it; refused, and the override `Rejected`, where the arc could not be steered (`ForcedCornerCheck`, docs/ground/fillet-generator.md, "Per-corner overrides").

**Full-length band**:
The runway's hold-short bars within 200 ft along-track of the one nearest the requested threshold; the bars `RouteMaterialiser.OrderFullLengthLineupBars` treats as full-length lineup points, ranked by the aircraft's side of the runway (docs/ground/pathfinder.md, "Full-length lineup bar order").

**Given-up exit**:
A taxiway a landing aircraft has said "unable" to: it is skipped by every exit search while the aircraft rolls, for the rest of that landing, until an accepted `EXIT` names it again; once stopped on the runway the aircraft may still taxi to it (`PhaseList.GivenUpExitTaxiways`, docs/landing-and-runway-exit.md).
_Avoid_: missed exit (an exit passed without an instruction is not given up)

**Grid hand-off** (of a tug move):
What a tug move that runs on into the next one passes it: its end point on the grid and the distance the last sub-tick carried past it (`PushbackPhase.HandOnTheGrid`, docs/ground/pushback.md).
_Avoid_: handoff (that is the radar track transfer)

**Grid step** (of a tug move):
One 1 ft arc of a tug move's fixed path (`TugKinematics.GridStepFt`), flown alike by the planner and the runtime; a sub-tick can end part-way along it (`TugGridStep`), and a move completes only at its end (docs/ground/pushback.md).
_Avoid_: step (a member of the spine)

**Ground priority order**:
The one order that decides who holds and who goes between two ground aircraft: relations, then global keys, then pair-local keys, then the callsign (`GroundConflictDetector.PriorityHolder`, docs/conflict-and-visual-detection.md).

**Head-on** (AI Ground):
Two routes driving the same pavement in opposite directions at overlapping times, or at a time that cannot be told; AI Ground never issues a taxi with one (`RouteConflicts`).

**Inactive runway** (AI Ground):
A runway AI Ground crosses without asking a staffed Local: the room's active runways for the airport are listed (not empty) and name neither end, and no takeoff or landing on it is still ahead (`RunwayCrossing`).

**Initial call-up**:
The first call a spawned aircraft makes on its own to get moving: a ground spawn's "ready to taxi" (or, for an uncleared IFR departure, its clearance request to the lowest position the student works), or an untowered runway spawn's release request to a radar student. Whether and when an aircraft makes it is decided once, at scenario load, as its `InitialCallupPlan` (`InitialCallupClassifier`, docs/solo-training-pilot-speech.md); an aircraft the loader did not arm never makes one.
_Avoid_: check-in (a check-in is the call on a frequency change), initial contact (an airborne check-in still follows a release request)

**Intersection departure**:
A takeoff from a taxiway's hold line on the runway, short of the full runway length, in place of the runway end's entry. A `CTO` given while holding short of a taxiway makes one: the aircraft is re-cleared onto that taxiway to the runway's hold line on it, and the readback names it ("cleared for takeoff runway 28R at echo"). A taxiway that does not reach the assigned runway keeps the hold (`TaxiwayHoldTakeoffOutcome`). Classified per runway end by `RunwayEntryPoint`.
_Avoid_: intersection takeoff (the AIM's term for the same departure; the code and docs say departure)

**Late-parked** (aircraft, of a push):
An aircraft that parks at a stand inside a waiting push's path after the push was accepted, so the plan never judged it (`AircraftGroundOps.TowJudgedNeighbours`). The push waits for it on its stand and the RPO is warned once to give a new `PUSH`; it counts only while it is at parking or waits on its stand under a `TAXI` (docs/ground/pushback.md, A push waiting on its stand).

**Noticed traffic**:
An aircraft on the runway ahead that a pilot cleared for takeoff would see, by its size, what it does, its distance and the visibility; only noticed traffic makes him refuse or reject (`RunwayTrafficNotice`). The towers and the separation rules count every aircraft.

**Override effect**:
What a matched corner fillet override did to the layout, one per override in the fillet report (`FilletOverrideEffect`): `Applied` (the edits shaped the corner), `NotReachable` (the junction has fewer than two edges, is a runway centerline projection, or is one the pass does not fillet and the override does not force) or `Rejected` (a force or pin was refused and the pass planned again without it).

**Path cross**:
The first zone two aircraft's remaining paths share, where their outlines come under the pair's floor, as entry and exit along each path (`GroundOutlineSweep.PathCrossPath`), with each side's last clear sample before it, where a hold stops.

**Pinned tangent**:
A corner fillet override's `tangentFt`: the two distances, one per arm, from the corner's apex at which the arc's tangent points are fixed, so the arc's radius is the one the pins allow; refused, and the override `Rejected`, when the geometry cannot honour them (docs/ground/fillet-generator.md, "The pinned-tangent pass").

**Pre-clear**:
A clearance for a hold short still ahead of a rolling aircraft, set before it reaches the bar so it taxis through without stopping: `CROSS` for a runway crossing, a bare `RES` for the next taxiway or spot bar (`GroundCommandHandler.TryPreClearNextTaxiwayHoldShort`, docs/command-handlers.md). Only the one bar named is cleared; later bars stay armed.
_Avoid_: release (a release lifts a hold the aircraft is already stopped at)

**Pushback at the pilot's discretion**:
A mark on a stand, from the airport sidecar's `pushbackAtDiscretionStands`, that holds for an aircraft only while it is still on that stand (`PushbackDiscretion.AppliesTo`).

**Pushed aircraft** (AI Ground):
An aircraft a tug is pushing, or one still holding where its push ended (`RouteConflicts.IsPushed`).

**Request queue** (AI Ground):
The pilot requests, runway crossings and transfers to Local AI Ground has to serve, derived afresh each tick, most urgent first: by urgency tier, then crossings and transfers (by distance to the bar) before requests (by first ask) (`GroundRequestQueue`). A held pushback reserves its ramp area and stand alley against other pushbacks and taxi requests (see **Reservation**).
_Avoid_: departure queue (aircraft holding short of a runway)

**Reservation** (AI Ground):
The ramp area and stand alley a held pushback keeps for itself on one tick: a push there decided after it, or a taxi request whose route enters the alley, wherever it stands in the queue, stands by (`GroundReservations`).
_Avoid_: hold (the standby an entry gets because of a reservation or of traffic)

**Spot edge**:
An edge a sidecar `spotEdges` chain adds at layout build, linking a taxi spot the vNAS map leaves unlinked to the network, or drawing a charted taxilane the map lacks; a plain link is a RAMP edge, a charted lane carries its chart name.
_Avoid_: stand lead-in (that joins a parking stand, not a spot)

**Spot line-up**:
The route a `TAXI … $spot` from the ramp is re-planned into: across the apron, a ~90° turn onto the spot's lane on the ramp side, and a slow pull onto the mark facing the movement-area taxiway the lane joins (`RampLaneReposition.TryPlanSpotLineUp`, docs/ground/pathfinder.md).
_Avoid_: ramp cut (a ramp cut is a free-space shortcut between lanes; a line-up decides which way the aircraft ends facing)

**Stored taxi route**:
The route a `TAXI` or `TAXIAUTO` given on the landing rollout keeps behind the instructed exit: held on `PhaseList.TaxiRoute` from acceptance, shown to the controller at once, and started when `RunwayExitPhase` completes the exit, or dropped (a go-around, a given-up or replaced exit, a stop with no exit ahead). The active route stays `Ground.AssignedTaxiRoute` (`GroundCommandHandler.RolloutTaxi.cs`, docs/landing-and-runway-exit.md).
_Avoid_: queued taxi (a queued `;` block waits for the exit to finish and routes from the hold-short)

**Tail-clear point**:
Where a runway exit or `CLRWY` stops the aircraft's reference point past the vacated runway's hold-short bar: half its length plus 10 ft along the graph, so every part is past the holding position marking (`RunwayTailClearance.PastBarFt`, docs/landing-and-runway-exit.md). Cut back to short of another runway's bar when a crossover is too short.

**Tail-inside**:
Stopped or moving with the tail still inside the vacated runway's holding position marking, because the exit's stop was cut back at another runway's bar: the aircraft is not clear of the runway and stays an occupant of it (`RunwayTailClearance.Stop.TailInsideLine`, `RunwayOccupancy.IsTailInsideRunwayState`, docs/landing-and-runway-exit.md "Crossovers too short to clear").
_Avoid_: stopped inside the holding distance (that is a named exit whose own bar is short of the standoff)

**Taxi graph**:
An airport layout's taxiway network (`AirportGroundLayout.HasTaxiGraph`: it has nodes). An airport has none when there is no layout at all or the map carries runway features only (FAT, RNO, SJC): a landing there rolls to a stop on the runway and the aircraft is auto-deleted, and the call-up classification is `None`.

**Urgency tier**:
An entry's rank in AI Ground's request queue, 1 the most urgent: 1, a tail still inside a runway, or a crossing for an aircraft moving to its bar; 2, stopped at a crossing bar, or a taxi request held after a runway exit or `CLRWY`; 3, a transfer to Local; 4, a taxi request held after a push or stopped on the movement area; 5, any other taxi request; 6, pushback. A request first asked more than 300 s ago ranks one tier higher, once.

**Wingtip-clearance floor**:
The least distance from a taxiway hold-short holder's nose to the centreline of the taxiway it holds short of: the half-span of the widest aircraft the airport can take, judged by its widest runway, plus 25 ft (`HoldShortAnnotator.WingtipClearanceFloorFt`, docs/ground/hold-short-placement.md).
_Avoid_: setback (the setback is where the aircraft's centre stops; the floor is a minimum the nose must keep)

**Route-incomplete hold**:
Where a TAXI whose taxiways do not reach its destination ends: the aircraft taxis the route as issued and holds short of the one taxiway the route still needs, and the controller is told which (`HoldShortReason.RouteIncomplete`, docs/ground/pathfinder.md).

Only a new TAXI that includes that taxiway moves it on. A TAXI with no destination that meets its last taxiway ends the same way, held short of that taxiway rather than in the intersection (`HoldShortPoint.EndsNoDestinationRoute`, docs/ground/hold-short-placement.md); `RES` and `CROSS` do not release it.
_Avoid_: explicit hold-short (that is the controller's `HS`; this one is the resolver's), partial route

**Implied lead-in**:
An uncleared movement-area taxiway a TAXI to a gate or spot may still drive, because the destination hangs off it: only apron follows it and no more than 1,000 ft of it is driven (`SegmentExpander.MaxImpliedLeadInFt`, docs/ground/pathfinder.md). The readback leaves it out.
_Avoid_: connector (a connector bridges two cleared taxiways), lead-out

**One-way lane**:
A taxiway carried by any span of the airport's sidecar `oneWayEdges`, whatever the span's direction or wake-class exemptions (`OneWayResolver.GetOneWayLaneTaxiways`, docs/ground/pathfinder.md). The only kind of uncleared movement-area taxiway the resolver may imply beyond a lead-in.

**Implied one-way lane**:
One one-way lane a gate or spot extension, a start leg or a ramp-confined route drives uncleared because the one-way rules leave it the only way (SFO `TAXI T A @B2` enters on M1), never past a runway holding position. The readback names it and the controller is told `M1 not in clearance` (`TaxiRoute.ImpliedLanes`, docs/ground/pathfinder.md).
_Avoid_: implied lead-in (a lead-in is the stand's own short approach, left out of the readback)

**Start leg**:
The auto-routed drive over nonmovement pavement from the start to the first cleared taxiway, used only when the hop-limited start bridge cannot reach it: at most 4,000 ft, at most one implied one-way lane, never to a runway holding position (`SegmentExpander.TryAutoRoutedStartLeg`, docs/ground/pathfinder.md).
_Avoid_: bridge (the start bridge is the short hop-limited search tried first), approach leg (the free-space drive to the route's first node)

**Ramp edge**:
Where a parking area's ramp begins on an arrival's route: the end of the route's last movement-area segment. An `@GATE` taxi to a full parking area holds at the first ramp-lane node from there whose tail clears every movement-area centreline by the wingtip floor, never deeper (`GroundCommandHandler.CutAtAreaRampEdge`, task rows in docs/architecture/command-handlers.md).

**Ramp side**:
The side of the landing runway an arrival's own parking or class puts it on; a bare `EXIT {runway}` turns that way where the runway goes there (`ArrivalExitSide.Resolve`, docs/landing-and-runway-exit.md).

**Ramp-confined route**:
The route of a plain TAXI naming only a gate or spot, issued inside the ramp: ramp taxilanes, at most one cut across the apron and one implied one-way lane, no other movement-area taxiway; with none the TAXI is refused and TAXIAUTO suggested (`RampLaneReposition.TryPlanRampConfinedRoute`, docs/ground/pathfinder.md).

**Roll-in**:
The last part of a direct stand cut: the apron crossing ends one fuselage length out on the stand's centreline (the approach point), and a second straight leg runs in on the stand heading so the aircraft parks lined up (`RampLaneReposition.RollInApproachNode`, docs/ground/pathfinder.md).
_Avoid_: line-up (a line-up faces a spot along its lane), pull-in

**Object-free half-width**:
How far either side of a movement-area taxiway's centreline an alley push (a push to a spot, stand or node) keeps the aircraft's whole outline, plus a 5 ft margin: the taxiway's design-group centreline-to-object separation (AC 150/5300-13B Table 4-1), the group derived from the airport's widest runway and the nearest parallel taxiway (`AirplaneDesignGroups.TaxiwayObjectFreeHalfWidthFt`, `TugTaxiwayClearance`, docs/ground/pushback.md).
_Avoid_: wingtip-clearance floor (that is a hold-short holder's nose-to-centreline minimum), OFA (the full object-free area is twice this)

**Across / alongside**:
The two ways a `PUSH <taxiway>` reaches its taxiway: across (the taxiway crosses the push line, so the tug pushes straight back to it) or alongside (the taxiway runs beside the stand, so the tug turns the aircraft onto its centreline, nose along it) — `TugPlan.TaxiwayApproach`, docs/ground/pushback.md. The readback says which.
_Avoid_: onto (both end on the taxiway)

**Nose-out taxiway**:
The movement-area taxiway a spot's lane joins, which a push or line-up onto the spot faces by default (`AirportGroundLayout.TryGetSpotOutboundTaxiway`); a `PUSH $spot` names it in its RPO note.
_Avoid_: exit taxiway (an exit leaves a runway)

**Stand alley**:
The ramp pavement and sibling ramp taxilanes that serve a stand, short of the junctions at its mouth; AI Ground holds a push while a taxier is about to enter it, and a held push reserves it (`PushOffStandRule.AlleyNodes`).
_Avoid_: ramp area (the wider test for one push at a time)

**Stand lead-in**:
A sidecar `standLeadIns` entry naming the taxiway vertex a parking stand's connector joins, for a stand the vNAS map draws no lead-in line for; it replaces the stand's nearest-edge connector at layout build and its vertex is the foot the stand's `StandDeparture` is classified from (SFO D12 joins A). A different thing from the implied lead-in, which is a route's uncleared approach taxiway.
_Avoid_: implied lead-in

**StandDeparture**:
Whether a stand is left by a push back, by taxiing out, or either (`PushBack` / `TaxiOut` / `Either`). The layout build stores the geometric answer on each parking node; an airport sidecar's `standDeparture` map overrides it by stand name and its `standDepartureAreas` rules by runway side; `StandDepartures.StandDepartureOf` is the one place it is read.

**Either stand**:
A stand where a tug push and a normal taxi-out are both normal (`StandDeparture.Either`): it gets precomputed push targets, a push off it carries no taxi-out RPO note, the client keeps the push entries, and AI Ground still answers ready-to-taxi with a `TAXI`.
_Avoid_: taxi-out stand (that one hides the push entries)

**Stand-departure area rule**:
A sidecar `standDepartureAreas` entry that classifies every stand on one side (left or right of the nose) of a runway end's extended centerline through its landing threshold, the first matching rule winning; a per-name `standDeparture` beats it and the layout's geometry yields to it (KOAK: right of 28R is the North Field, `TaxiOut`).

**Wait cycle**:
Ground aircraft stopped waiting for one another in a circle, none of which can leave it by itself. The ground conflict detector reports each to the RPO once and changes nothing (`GroundConflictDetector.WaitGraph.cs`, docs/conflict-and-visual-detection.md).

**Wait graph** (AI Ground):
The record of what each AI Ground hold waits on, waiter to aircraft, carried tick to tick (the core's `WaitGraph`, behind `GroundWaitGraph`); a **Reservation** never holds an aircraft its push reaches through any chain of these waits.
_Avoid_: wait-for graph (the ground conflict detector's, see **Edge kind** and **Wait cycle**)

**Wait on the stand**:
An aircraft cleared to taxi that stays on its stand, nose-in and still on its gate, because an aircraft parked in its way blocks its first turn (`TaxiingPhase.WaitsOnStand`). It is held at 0 with the blocker as its yield target, counts as parked for everyone else (`StandPresence.IsStillOnStand`), takes any `PUSH` as from the gate, refuses `RES`, and taxis by itself once its turn is clear, or on `BREAK` (`GroundConflictDetector.JudgeStandWaits`, docs/ground/pushback.md).
_Avoid_: hold (a controller `HOLD` is a different state a `RES` releases)

**Taxi-out stand**:
A stand whose aircraft park facing their way out, so they leave under their own power and get no precomputed push targets: its lead-in edge runs out within 90° of the stand's heading, or the sidecar says `TaxiOut`.
_Avoid_: power-out stand (a power-back is a different thing)

**Nose-in stand**:
A stand whose aircraft park facing in, tail to the way out, so a jet leaves it by a push; the opposite of a taxi-out stand (`StandDeparture.PushBack`). A TAXI off one is still made: its turn off the stand can be blocked by an aircraft parked at the next stand, which the answer names and which the taxiing aircraft waits for (see **Wait on the stand**; `GroundCommandHandler.TaxiOffStand.cs`, docs/ground/pushback.md).
_Avoid_: push-back stand (the departure class is `StandDeparture.PushBack`; this is the way the aircraft faces)

**Usual taxi out**:
The way a stand usually taxis out: its lead-out lane to the one end that meets a movement-area taxiway (`UsualTaxiOut`). A bare push is judged by the first turn the navigator flies toward it from the push's end (docs/ground/pushback.md).

**Straight-then-line**:
The preferred shape of a push off a stand onto a spot: straight back along the stand's lead-in line, a pivot onto the spot's lane timed to land tangent on it, then the pull forward onto the mark (the planner's T0 candidate, docs/ground/pushback.md).
_Avoid_: three-point turn (that turns the nose first, then reverses onto the line)

**Stepped push**:
The fallback push onto a spot's lane when no other shape keeps clear of a taxiway: the push-off, a short push straight, a push turn through part of the pivot, then the lane capture — turning a little at a time instead of swinging the aircraft round (the planner's T4 candidate, docs/ground/pushback.md).

**Overswing**:
A fouling push candidate whose nose swings more than the spot lane's own rotation + 10°, or more than 5° against the lane's turn; the alley clearance drops it while any other candidate remains (docs/ground/pushback.md).

**Swing band**:
The limit on how far a lane push may turn the nose: its running rotation stays within 100° past the turn to the final facing (the requested FACE/TAIL, else the lane's nose-out), or either way round for a requested facing more than 150° away; a candidate outside is dropped while another survives (docs/ground/pushback.md).

**Angled push-off**:
A push off a stand whose first move turns 15°, 30° or 45° with the tail away from a parked neighbour, tried when the straight push-off's shapes come too close to it (docs/ground/pushback.md).

**Extended straight**:
A straight-then-line push whose straight back is lengthened in 20 ft steps so the turn onto the lane happens clear of a parked neighbour, always turning the lane's way (docs/ground/pushback.md).

**Extrapolated sweep**:
The swept path of a mover with no route to read (a routeless mover, a moving live-traffic shadow): a straight line along its heading as far as a routed taxier's sweep reaches (`GroundConflictDetector.ExtrapolatedSweep`).

**Multi-point path**:
The last push shape tried past a parked neighbour: push straight past the lane, push turn toward it, pull forward, push adjust onto the lane, creep pull onto the mark (the planner's T5 candidate, docs/ground/pushback.md).

**Empty-stand footprint**:
The outline an aircraft of the pushing type would occupy parked on an empty neighbouring stand; push shapes that stay out of it rank first (docs/ground/pushback.md).

**At stand** (of a neighbour):
A parked aircraft still At Parking (`TugParkedNeighbour.AtStand`): it will not move out of a push's way, so the push is planned round it, passed close or refused, where one held or holding after its own push is waited for (docs/ground/pushback.md).

**Outline floor**:
The least clearance a tug move's outline may keep from a parked or held neighbour: `min(pair buffer, clearance at the move's start, row clearance) − 0.5 ft`, never under 0.5 ft (`GroundOutlineSweep.FloorFt`); the planner and the conflict detector hold a tow to it by one sweep (docs/ground/pushback.md).

**Row anchor**:
The pose a tow started from (`TugRowAnchor.TowStartPose`), from which its outline is slid along its own nose axis to read the row clearance; set when a tug move is installed, carried through continuations, snapshotted and cleared when the tow ends (docs/ground/pushback.md).

**Row clearance**:
The least clearance the mover's outline keeps from a neighbour as it slides from the row anchor along its nose axis: the row's own wingtip gap, which lowers the outline floor for a neighbour on a staggered stand beside it (`GroundOutlineSweep.RowClearanceFt`, docs/ground/pushback.md).

**Tight pass**:
A push accepted past an aircraft at its stand at less than the usual 25 ft, down to 10 ft (`TugMovePlanner.TightPassBufferFt`), because no path keeps the usual floor from it; the readback says `(passes close to …)` and the detector holds the tow to the smaller floor against that aircraft alone (docs/ground/pushback.md).

**Turned stop**:
A push onto a taxiway moved to another stop on it to clear an aircraft at its stand, which leaves the nose 45° or more off the usual push's; the readback says `(ends facing north, not south, to clear …)` (docs/ground/pushback.md).

**Tug move**:
An aircraft moved by a tug, off its stand or from where it stopped on a taxiway: every `PUSH` form, `PUSHM` and `PUSHP`. It is planned as a chain of pushes (tail first) and pulls (nose first), each flown by its own `PushbackPhase` (docs/ground/pushback.md).
_Avoid_: taxi (an aircraft under tow follows no taxi route)

**Aimed line over a fillet**:
The straight a taxi flies in place of a fillet's curve when a node-aimed entry-alignment arc rolls out pointing at the fillet's far node from off the curve: from where the aircraft stands straight to that node (`GroundNavigator.InstallAimedLineOverFillet`, docs/ground/navigator.md). It survives a snapshot (`GroundNavigatorDto.OnAimedLineOverFillet`).
_Avoid_: lead-in (a lead-in is the along-tangent shortfall before a curve the aircraft is flying)

**Meeting point** (of a straight-over leg):
Where the two taxiways' lines, each drawn outward from its join of the runway along its straight edge, cross; a Continue leg runs along the first line to it and on along the second (`StraightOverGeometry.Meet`, docs/ground/pathfinder.md).

**Mid-edge start**:
Where a TAXI issued to an aircraft standing on a straight taxiway edge begins: the route is planned from both ends of the occupied edge and the one that does not drive back over it is kept, the end ahead winning ties; an aircraft on a fillet arc starts at the arc's end ahead (docs/ground/pathfinder.md).

**Turn about (from the far end / in place)**:
A taxi route that opens by reversing the aircraft on the taxiway edge it stands mid-way along, toward that edge's far node (`TaxiRoute.TurnAboutShape` / `TurnAboutTargetNodeId`; while unflown, `TaxiTurnAboutShape` / `TaxiTurnAboutTargetNodeId` on the training hub, which the ground view's overlay draws as sent). A type whose gear fits makes it on any clearance; one that does not refuses it on a controller's clearance, and on a scripted one makes it only when no route ahead resolves.
*From the far end* (`FromFarEnd`): the route re-planned from the far node won, with or without a free-space leg back to that node.
*In place* (`InPlace`): the route from the node ahead was kept, and its first segment drives the occupied edge backwards.
_Avoid_: U-turn (a U-turn reverses over a junction's fillets, not along the taxiway)

**Turn-about jog**:
The short arc that opens a turn about on a taxiway, turned against the reversal's sense at the type's turn-about radius (60° for an aircraft on the centreline), so that the reversal arc after it is centred on the centreline and the whole turn stays within about one radius either side of it (`PathPrimitiveBuilder.TurnAboutJogDeg`, docs/ground/navigator.md). A helicopter takes none, and nor does a reversal re-aimed past the bend.
_Avoid_: S-turn, offset (the jog is a single arc, not a lateral shift)

**Turn-entry point**:
The point a standard runway exit's turn begins, short of its branch point by R·tan(min(Δ, 120°)/2) for the category's main-gear turn radius R and the exit angle Δ (`RolloutBraking.TurnEntryLeadNm`). The rollout judges, plans, hands off and declares an exit missed against it; a high-speed exit has none and is judged at the branch.

**Offset line** (also *roll-out hold*):
The straight after a turn about's reversal, held on the taxiway edge's bearing the reversal rolled out on, a turning radius off the centreline (a diameter for a helicopter) on the inside of the turn the route makes at the node, to abeam that node, instead of steering back out to the centreline first.
`GroundNavigator.HoldsRollOutBearing` decides it and `TryLayTurnAboutRollOutLine` lays it (docs/ground/navigator.md). Among its conditions: a straight of at most six turning radii, no bar at the node, and the main gear inside the type's TDG half-width. The node turn from it is fitted to the offset so it exits on the outgoing centreline.

**Offset runway crossing**:
Two cleared taxiways with no junction of their own that both join one runway's centreline, from opposite sides, at most `MaxOffsetRunwayCrossingFt` (300 ft, a sim convention) apart along it, neither joining the runway at less than 60° off its line and neither join already having a taxiway straight across (OAK D and F across 15/33). `TAXI D F` routes D, across the runway, onto F as one crossing held short at D's bar (`SegmentExpander.TryRouteAcrossOffsetRunway`, docs/ground/pathfinder.md).
_Avoid_: runway taxi, detour (a detour is the connector bridge the crossing replaces)

**Operation** (solo scoring):
A takeoff or landing the solo evaluator's runway tracker detects and judges: a departure's roll start, or a landing's threshold crossing (a touch-and-go, stop-and-go, option or low approach included). Not the public `Training.OperationKind` debrief label (docs/solo-training-evaluation.md).

**Re-aim past the bend**:
A turn about's reversal aimed, with no jog, at a node on the leg out of the bend at its aim node, instead of turning about to that node, when the bend runs back against the reversal by more than 90° and the cut keeps the main gear within the type's TDG half-width of the two taxiways' centrelines (`GroundNavigator.ReAimPastTheBend`, docs/ground/navigator.md). Never past a bar.

**Remaining sweep**:
The swept path an aircraft has left to travel, built per kind by the adapters in `GroundConflictDetector.Sweeps.cs` (a `RemainingSweep`).

**Set-back chord** (of a straight-over leg):
The leg's straight diagonal between a point set back on each taxiway's line, taken when the lines are near-parallel (under 45°) or meet behind the first bar or past the second; the set-back is the smallest that brings the larger corner down to 45° (`StraightOverKind.Chord`, docs/ground/pathfinder.md).

**Square stop line**:
The straight after a turn about laid on the taxiway's centreline through a stop, from abeam the aircraft or from abeam the offset line's start when a hold short is issued on that line, and steered in its last look-ahead window at a point past the stop, so the aircraft stops on the centreline square to the bar (`GroundNavigator.LayStraightSquareToStop`, docs/ground/navigator.md).

**Stitched join** (of an offset runway crossing):
A taxiway's join of a runway centreline through a (taxiway end node, centreline node) pair linked by a `RWY…:link` edge (CMH E4 and F3 over 10L/28R), against a direct join where the taxiway edge meets the centreline itself; the 300 ft is measured between the two centreline nodes, side and obliqueness on the taxiway's own edge (`SegmentExpander.StitchedRunwayJoins`, docs/ground/pathfinder.md).

**Straight-over leg** (of an offset runway crossing):
The virtual path flown across the runway from a real node on the first taxiway to a real node on the second, measured on the taxiways' own lines rather than along the centreline, so the turn judged is the one flown: a Continue to the meeting point or a set-back chord (`StraightOverGeometry`, `SegmentExpander.RouteStraightOver`, docs/ground/pathfinder.md). When none is built the crossing takes the route along the centreline.

**Taxiway design group (TDG)**:
The FAA's grouping of aircraft by main-gear width and cockpit-to-main-gear distance (1A, 1B, 2A, 2B, 3–6), read from the FAA aircraft characteristics database; AC 150/5300-13B Table 4-2 sets each group's taxiway width, of which half (12.5 ft for 1A/1B, 17.5 for 2A/2B, 25 for 3/4, 37.5 for 5/6) is the pavement a turn about is checked against. The ground layout carries no TDG, so a taxiway is assumed to be of the aircraft's own group.

**Gear fit** (for a turn about):
Whether a type has room to turn about on a taxiway of its own TDG (`TurnAboutFit.Evaluate`, docs/ground/pathfinder.md): its pivot radius is R = max(MGW/2, 0.466 × wheelbase), MGW the main-gear width, and it fits when its outer main tyre (R + MGW/2) and its nose gear (√(R² + wheelbase²)) both stay within its TDG half-width. With either figure missing only a TDG 1A non-jet fits; a type with no record fits only as a piston or helicopter.
A non-jet whose wheelbase is 0.48 to 0.9 of its length is a taildragger (the FAA record marks no tailwheel; its wheelbase runs main gear to tailwheel): it pivots on a braked main wheel, R = MGW/2, and fits when its tail-swing radius √(wheelbase² + (MGW/2)²) plus MGW is within its taxiway's width. A non-jet whose wheelbase is 0.9 of its length or more has an unusable record and is judged by its category. A PA18, C120 or C140 fits; a C180, DHC2 or wide-track twin (PA31, C402) does not.
A type that does not fit refuses a controller's TAXI that would need a turn about, in either shape, at any heading: "Unable, no room to turn around on C, request a route ahead". A C172 or C208 fits; a C25A, AT76, B738, DH8D or CRJ2 does not.
_Avoid_: lined-up jet (neither the heading nor the category decides it)

**Fouler / fouling**:
An aircraft on the ground off a runway's pavement with a body part past that runway's hold line, so the runway is not clear for a departure's roll or an arrival's threshold crossing (`RunwayUseKind.Fouling`, docs/conflict-and-visual-detection.md).

An approaching aircraft fouls with its nose more than 5 ft past the line; a leaving one fouls only when stopped or restricted with its tail still inside. A fouler is not on the runway: it draws an advisory, and makes an arrival go around only close to the centreline. The solo scorer counts it as a runway user at a takeoff's roll start or a landing's threshold crossing.

**Hold bar** (ASDE-X):
A safety-logic line CRC draws at a runway's edge across a taxiway entrance or a crossing runway, lit (Active) while the runway is in use and hidden (Suppressed) otherwise (`AsdexHoldBar`, docs/crc-display-state.md). Not the painted hold-short node of the ground layout: see *Hold-short node*.

**Arrival-alert inhibit** (of a tower position, ASDE-X):
A tower position a CRC display marked so the facility's arrival alerts are inhibited for it. It lapses 180 sim seconds after it was set and clears when the facility's runway configuration changes; it suppresses no alert (`AsdexSafetyLogicConfig.InhibitStartSeconds`, docs/crc-display-state.md).

**Superseded configuration** (ASDE-X runway configuration):
A runway configuration id an `ARWY` re-pick moved a facility away from, remembered for 10 sim seconds. A CRC push naming it inside that window comes from a display that has not yet seen the re-pick, so it is not a choice (`AsdexSafetyLogicConfig.SupersededConfigurationIds`).

**Hold line**:
The runway holding position marking (AIM 2-3-5.a.1). The code's "bar" is its graph node, a `RunwayHoldShort` node (`RunwayHoldBars`).

**Hold-line footprint**:
The body an aircraft carries past a runway's hold line for the turn-about check: nose and tail half its length ahead of and behind the main-gear position, both wingtips half its span abeam (`AircraftBody`, `HoldLineFootprint`). A part is past a line on the runway's pavement, or nearer its centreline than the runway's bars within 200 ft along the runway of one of them.
A turn about, from rest or rolling, that would carry any part past a line is not flown: the aircraft holds short and says "unable, no room to turn around on C, holding short of runway 28R" (docs/ground/navigator.md).

**Hold-short node** (also *hold-short bar*):
The ground layout's node at a runway's painted hold line (`RunwayHoldShort`, `RunwayHoldBars`), where a taxiing aircraft stops short. It is layout geometry, always there; the ASDE-X *Hold bar* is a separate synthesised line, one per such node, that lights only while the runway is in use.

**Holding distance**:
How far from a runway's centerline its holding position markings sit: its base separation S (*Standoff*), `GroundRunway.HoldShortStandoffFt`. An aircraft is clear of the runway only with its tail past a bar at this distance.

**LIMITED configuration** (ASDE-X):
The runway configuration id CRC uses when no named configuration applies: `limited`, empty, or an id that is none of the facility's `runwayConfigurations`. Only closed-runway alerts are raised under it; a named configuration raises every kind (`AsdexSafetyLogicSeed.NamesRunwayConfiguration`, docs/crc-display-state.md).

**Occupant** (ASDE-X):
An aircraft inside a runway's footprint, on the ground or airborne below 200 ft above the runway, at any speed, track or role (`AsdexRunwayUsers.Occupies`). It is the other party of an occupied-runway alert; on the ground below its rolling speed (60 kt as an arrival, 50 kt otherwise) it has role Other and is not a *Runway user (ASDE-X)*.

**Paint-paired bar**:
A runway hold-short node seated on the painted hold bar the tower-cab videomap draws on its taxiway, at that bar's distance from the centerline (D_paint) instead of the rule's D (`RunwayPaintPairing`, `GroundNode.PaintSegmentIndex`). It is always its runway's hold line, never a short bar (docs/ground/hold-short-placement.md).

**Pair memory** (ASDE-X):
After a pair raised an OPP DIR alert, the record that keeps it from raising RWY OCCUPIED until one of the two leaves the runway (`SimScenarioState.AsdexOppDirPairs`, docs/crc-display-state.md); snapshotted, never broadcast.

**Runway rank**:
Who gives way to whom across a runway in the ground-conflict pass (`GroundConflictDetector.ComputeRank`): a runway user (taking off, landing, rolling out, lined up on the pavement) outranks an aircraft vacating the runway, which outranks everything else; the lower rank yields (7110.65 3-1-3, AIM 4-3-21.a).

**Runway user**:
An aircraft taking off, landing, rolling out, lined up on the pavement, or crossing it: the one that outranks an aircraft vacating the runway in the ground-conflict pass (`RunwayRank.RunwayUser`). The solo scorer also counts one on, crossing or past the hold line of a runway ahead of another's takeoff roll or landing threshold crossing as a "Runway not clear" finding (docs/solo-training-evaluation.md).

**Runway user (ASDE-X)**:
The one rule every ASDE-X alert kind and every *Hold bar* reads (`AsdexRunwayUsers`, docs/crc-display-state.md): an aircraft tracking along the runway that is either an arrival inside 6,000 ft of the threshold along the extended centreline (within 1,000 ft laterally, below 1,500 ft above field), or over the footprint at its rolling speed or more (60 kt for an arrival, 50 kt for anything else), on the ground or below 200 ft above the runway. Lined-up and stopped aircraft are not users. Not the ground-conflict *Runway user* above.

**Runway-edge holding position**:
A holding position painted on one runway short of another that crosses it (`GroundNode.EdgeOfRunway` names the runway it is painted on, `RunwayId` the one it protects); a taxi along the first holds there.

**Short bar**:
A runway hold-short node nearer the centreline than the runway's holding distance, a dead-end fallback where the taxiway ends or merges before reaching it (`GroundNode.IsShortBar` true, set by `RunwayCrossingDetector.MarkShortBars`); the runway's hold line is the node at S or D (docs/ground/hold-short-placement.md). A route that passes the holding distance without a bar keeps the short bar.

**Snap band**:
How far from the rule's centerline standoff D a painted bar's snap point may sit for the bar to pair with a crossing: 60 ft inside to 100 ft outside, and at least the runway's half-width plus 50 ft from the centerline (`RunwayPaintPairing.InBand`). A bar outside it is not that crossing's hold line (docs/ground/hold-short-placement.md).

**Standoff (S, D)**:
The hold-short placement rule (`HoldShortStandoff`). **S** is a runway's base separation: feet from its centreline to the nearest point of the hold line, from the authored `holdShortDistance` or the rule by width, length, ILS category and elevation. **D** is where the taxiway's centreline meets that line, `D = S + (W_twy / 2) · |cos θ|` for a taxiway at angle θ to the runway, so an angled taxiway's bar sits farther out than S (docs/ground/hold-short-placement.md).

**Stub** (of a hold bar):
The length of the bar's taxiway the bar's painted line marks: within half the taxiway width of its axis and, along it, from the runway's near edge back to the stub cut. An aircraft whose main gear is on the stub is judged against the painted line extended; off it, against the standoff line (docs/runway-fouling.md).

**Stub cut**:
Where a stub ends, measured back from the bar along the taxiway axis (`RunwayHoldBars.StubCutFt`): the first node back where a straight edge of another taxiway joins, less that taxiway's half-width proxy; fillet arcs never set it, and with no straight joiner it is the end of the bar taxiway's chain.

**Vacating** (a runway):
The pilot sense, not the controller's: an aircraft on the ground leaving a runway whose tail is still over the strict paved half-width or inside the hold line (`RunwayOccupancy.IsVacating`), moving or stopped, until the tail is out. Moving, it has right of way over taxiing traffic; held, only against traffic coming head-on into its way out.

**Bridge progress** (of a detour connector):
What a connector search carries along a partial route so each bridge rule can judge the next move: the edge it arrived on, the feet used of the start runway, and whether it has touched the transition's first taxiway (`BridgeProgress` on `PartialRoute`). The search and the post-hoc filter judge with the same progress, and the search's closed-set key includes it.

**Continuation past a short bar**:
An uninstructed runway exit whose own bar is a dead-end fallback inside the holding distance carries on to the same runway's bar on the joining taxiway, e.g. OAK P → J's 28R bar (docs/landing-and-runway-exit.md).

**Exit ahead**:
A named exit the arrival can make, as the Exit left / Exit right flyouts list it (`ExitAheadDto`, the `ExitsAhead` field): a taxiway on a side that an `EL <twy>` / `ER <twy>` would be accepted for, with its distance rounded to 100 ft and a flag for the exit it means to take. Computed on the rollout and, as a forecast from the landing threshold, on the last miles of final (docs/landing-and-runway-exit.md).

**Exit capacity segment**:
The stretch of an exit taxiway between a landing runway's exit hold-short and the parallel runway's hold-short, capped by a sidecar `exitCapacity` rule; when it is full an arrival treats that exit as occupied (`ExitCapacitySegment`, docs/landing-and-runway-exit.md). A crossover segment is one such stretch shared by both runways' arrivals: either hold-short is an exit bar, and aircraft in both directions count against it.

**Exit pass** (of a hold line):
The pass on which a route leaves a runway over a bar it later comes back over; the bar's hold short does not hold the aircraft on it (`TaxiRoute.IsExitPass`).

**Arrival class**:
The group an arrival falls in for a sidecar `exitDirections` entry's `arrivalClass`: `ga` (a registration callsign, or an operator in the sidecar's `gaOperators`, which also pools it as non-gate for arrival parking) or `cargo` (an operator in the sidecar's `cargoOperators`); cargo is judged first (`ArrivalExitSide.Classify`).

**Parking remark**:
A flight-plan remark naming where an arrival parks (`/V/ GATE F14, 28R`, `/V/ PARKING SIGNATURE, 28R`); its stand, or a sidecar `parkingAreas` area, sets the arrival's default exit side ahead of its arrival class (`FlightPlanParking`) and is what its taxi-in call asks for when a free stand can be had (`ArrivalParkingPicker`).

**Forced rollout**:
The rollout of a CLANDF forced landing: graph exits only at 3–6 kt/s, else a stop short of the runway end, and, once stopped with no exit ahead, a backtrack to the exit behind without asking until any tower or ground command arrives (`PhaseList.ForcedRollout`, docs/landing-and-runway-exit.md).

**Runway-exit backstop**:
What `RunwayExitPhase` does with an aircraft stopped on the runway with no exit ahead: a forced rollout backtracks to the exit behind it; any other aircraft holds, waits for an occupied or full exit, or requests a back-taxi (docs/landing-and-runway-exit.md).

**Pushback hold**:
A scenario-scripted deferred command that would end an active pushback, or that the pushback would reject once one is held, waits until the pushback phase ends (`SimulationEngine.ProcessDeferredDispatches`, docs/ground/pushback.md).

**Pushback zone hold**:
A conflict-detector stop of a running push or pull short of the zone its swept path shares with the other mover's (`GroundConflictDetector.HoldTugShortOfZone`).
_Avoid_: pushback hold (that defers a scripted command)

**Taxi edge trail**:
The straight taxi edges a ground aircraft has driven, oldest first, kept to about 3,000 ft and sampled once per sim-second, so consecutive edges need not meet (`AircraftGroundOps.TaxiEdgeTrail`, docs/tick-loop.md).

**Lead's path**:
What a `FOLLOWG` follower joins: its lead's taxi edge trail with the gaps filled, the edge the lead is on, and the lead's remaining route: its assigned route, or, for a lead that is itself a follower, its driven route while its follow is current, never its stale assigned route (`FollowRoutePlanner`, docs/ground/navigator.md).

**Merge node**:
The node of the lead's path a `FOLLOWG` follower's goal-set search reaches first, where it joins the lead's path (`FollowRoutePlan.Joinable`, docs/ground/navigator.md); also called the merge point. A follower standing behind the lead on the edge the lead is on joins at that edge's start in the lead's direction, behind the follower, with no route to it.
The lead's edge into the merge (`LeadEdgeIntoMerge`) is the lead's path edge that ends at it, which the give-way stop keeps clear of with the lead's first edge out.

**Lead-in segment**:
The edge a `FOLLOWG` follower (or a follower's clearing route) stands mid-way along, facing the node its route starts at, put in front of the route as its first segment so the aircraft drives on from where it stands (`FollowRoutePlanner.LeadInSegment`, docs/ground/navigator.md).
_Avoid_: implied lead-in (an uncleared taxiway a TAXI to a stand drives), lead-in line (a stand's own approach line), lead's edge into the merge (that is the lead aircraft's edge, not the follower's)

**Follow route**:
The taxi route a `FOLLOWG` follower drives through its own navigator: its route to the merge node, then the lead's path from there (`FollowingPhase.FollowRoute`, docs/ground/navigator.md). It never replaces the follower's assigned route.
_Avoid_: assigned route (the one `FOLLOWG` leaves in place, which the follower does not drive)

**Clearing route**:
The taxi route a `FOLLOWG` follower drives off a runway when it has no follow route while inside that runway's hold line, its lead gone or no plan to join: to the nearest of the runway's bars ahead and on past it, then braked along to rest once its tail and wingtips are past the hold line (`FollowingPhase.ClearingRoute`, docs/ground/navigator.md).

**Driven route**:
The taxi route an aircraft actually drives: a follower's follow route or clearing route while a follow is its current phase, else its assigned route (`FollowingPhase.DrivenRouteOf`). The ground conflict detector reads every aircraft's route through it.

**Meet point**:
The first junction two aircraft's driven routes both reach within the 1,500 ft look-ahead (`GroundConflictDetector.FindSharedUpcomingNode`, the junction a `GIVEWAY` gives way short of), sent per aircraft as `MeetPoints` (`GroundMeetPointDto`: the other callsign, node id, position). It is the server's prediction of where routes meet, with no ETA test, and says nothing about who gives way.

**Stop gap**:
The nose-to-tail distance a `FOLLOWG` follower stops at behind its lead, keyed by both aircraft: about 100 ft behind a small or prop lead, 150 ft behind a large or 757-class jet, 250 ft behind a heavy or super, plus 100 ft for a small or helicopter follower behind a jet (`FollowGap.StopGapFt`, a judgement value).
_Avoid_: follow distance (the gap is nose to tail along the path, not centre to centre)

**Close-follow band**:
The stop gap plus 150 ft: inside it, behind a lead moving away, a `FOLLOWG` follower is no slower than the lead, with a walking-pace floor to close up (`FollowGap.CloseFollowBandFt`).

**Goal-set search**:
One A* pass to whichever of several goal nodes is cheapest to reach, rather than one search per goal (`AutoRouter.RunToGoals`, `TaxiPathfinder.FindRouteToNearestGoal`, docs/ground/pathfinder.md).

**Lead chain**:
The aircraft a `FOLLOWG` follower is never limited against by the ground conflict detector: its lead, that lead's lead while it is following too, and so on, read from each aircraft's current phase only (`GroundConflictDetector.IsInLeadChainOf`, docs/conflict-and-visual-detection.md). A sibling follower of the same lead is not in the chain.

**Closing** (a lead closing on its follower):
A lead in a follower's lead chain that the detector limits like any other aircraft because it is pushing toward the follower, or re-entering its own taxi edge trail with the follower standing on it (retracing, returning over a fillet arc, or turned about on its newest edge) (`GroundConflictDetector.ClosingOnFollower`).

**Lost route**:
The follow route a `FOLLOWG` follower keeps after a lead re-route joins nothing, while it brakes to rest along it rather than drive a clearing route (`FollowingPhase.IsBrakingLostRoute`, docs/ground/navigator.md).

**Clear-of-runway end** (of a bare crossing):
Where a `TAXI` that crosses a runway with no destination ends: on the far taxiway with the aircraft's tail and nose both `RunwayTailClearance.MarginFt` past the far bar, instead of at the centreline join (`SegmentExpander.EndClearOfCrossedRunway`, `ClearOfRunwayEnds`, docs/ground/pathfinder.md).

**Far bar**:
The crossed runway's holding-position marking on the side the aircraft leaves by; a crossing is complete only when the whole aircraft is past it. The route search finds it on the final taxiway, bounded by cross-track from the runway centreline, not by distance along the taxiway (`SegmentExpander.FindFarBar`).

**Tail clear** (of a runway exit, crossing or `CLRWY` stop):
The point where every part of a leaving aircraft is past the runway holding-position marking (AIM 4-3-21.b). YAAT stops the aircraft `RunwayTailClearance.MarginFt` (10 ft) past that point, so its tail is clear with a margin rather than on the line (`RunwayTailClearance`, docs/landing-and-runway-exit.md).

**Tail clearance** (of a crossing):
The distance past the far bar the crossing phase carries the aircraft so its tail is clear of the runway: half the aircraft's length (`CrossingRunwayPhase.AppendTailClearance`). A bare crossing's end adds the nose to that test and a 10 ft margin.

## Airborne following

**Free pursuit**:
A VFR follower trailing its lead along the lead's recorded ground path in `VfrFollowPhase`, rather than flying a pattern leg (docs/approach-and-pattern-geometry.md).

**Pending pursuit**:
A free pursuit armed on a go-around or closed-traffic climb whose follower accepted FOLLOW of a lead with no runway; it starts when the climb hands over to the upwind, and a cancelled follow disarms it (docs/approach-and-pattern-geometry.md).

**Climb-out gate**:
The hold on a pursuit that starts on the departure leg: runway heading and climb until past the departure end and at or above TPA − 300, the upwind's own crosswind-turn rule (docs/approach-and-pattern-geometry.md).

**Excursion (S-turn)**:
A pursuing follower's shallow turn 30° or 45° off the lead's track, to the pattern's outside, to lengthen a gap that is short; capped at an offset from the lead's track (docs/approach-and-pattern-geometry.md).

**Base widen**:
A follower on base flying 30° off its base heading away from the field, down to 1.5 turn radii from the extended centerline, to roll out farther behind its lead (`BaseFollowSpacing`, docs/approach-and-pattern-geometry.md).
_Avoid_: excursion (that is the pursuit's S-turn)

**Behind in sequence**:
A same-runway lead that comes after the follower in the landing order: on a shared leg by position along it, on different legs by leg order, and for a follower on base, final or an instrument approach by remaining path to the threshold (no tolerance); FOLLOW of such a lead is refused (docs/approach-and-pattern-geometry.md, *Sequence order*).

**Lead-ahead gate**:
The command-time checks that refuse a FOLLOW whose lead is not ahead of the follower: behind in sequence, outside the ±60° cone, on the ground, or bound for another airport (docs/approach-and-pattern-geometry.md, *Sequence refusals*; the full list is COMMANDS.md *FOLLOW refusals*).

**Downwind box**:
The area an upwind or crosswind follower accepts a lead with no runway in, outside the ±60° cone: along the downwind line from the downwind turn point to 3 NM past the base turn point, on the circuit side, tracking with the downwind (`CommandDispatcher.IsLeadInDownwindBox`, docs/approach-and-pattern-geometry.md).

**Judgement figure**:
A value or rule the aviation review set where 7110.65 and the AIM give no figure; the docs mark it so a later change knows it is a modelling choice, not a regulation (docs/approach-and-pattern-geometry.md, *FOLLOW rulings a change must respect*).

**Turn-out**:
A follower level with or ahead of its lead turning to the downwind heading with one call, holding an offset band, and turning base behind the lead once it has passed (`VfrFollowPhase`, docs/approach-and-pattern-geometry.md).

## Approach clearances

**Altitude floor** (pattern):
The "at or above" altitude an `A025` token puts on a pattern entry or `CVA`, held on `PhaseList.PatternAltitudeFloorFt`: every leg and the final target the higher of their own altitude and the floor on the same lateral path, until `CNCLALT`, a `CM`/`DM`, a landing clearance, a go-around or the next circuit cancels it (`PatternAltitudeFloor`, docs/approach-and-pattern-geometry.md, *Altitude floor*).

**Armed pattern runway**:
The runway an option clearance's pattern modifier names (`COPT MLT 28L` flown on 28R), held on `PhaseList.PatternRunway` until the circuit for it is built; a pattern entry or a FOLLOW join onto it satisfies the arming.

**Deferred pattern altitude**:
The altitude of that modifier (`COPT MLT 28L 20`), or the runway change's clear when it has none, held on `PhaseList.TransitionPatternAltitude` for the armed runway's circuit rather than the one being flown. A later altitude assignment replaces it.

**Established (on the expected final)**:
An airborne aircraft on the final course of its expected approach by geometry alone, with no clearance (`SituationFlags.EstablishedOnExpectedFinal`, `ExpectedFinalGeometry`, docs/client-context-menus.md, *When a quick command shows*); it offers Cleared {approach}. Distinct from `PhaseList.IsEstablishedOnApproach`, which is true only for an aircraft already cleared for an approach.

**Final gate**:
The 7110.65 §5-7-1.b.4 limit (`FinalApproachFix.SpeedAdjustLimitNm`: the published FAF distance or 5 nm from the landing threshold, whichever is closer to the runway; 5 nm with no published FAF) inside which an arrival on final takes no ATC speed assignment: `SPD`, a `CFIX` or constrained `DCTF` speed are refused, controller speeds are released and no speed revert is applied. A forced speed (`SPEEDF`/`SPEEDN`) overrides it.
_Avoid_: 5 nm gate

**Held phase**:
The running phase directly behind an `AirspaceBoundaryHoldPhase` that `PhaseList.InsertHoldInFront` stood in front of it: still Active, not ticked, no `OnEnd` while held. `PhaseList.HeldPhase` finds it; `EffectivePhase` and `EffectiveIndex` read it for a reader that asks what the aircraft is flying (docs/phases.md, *A boundary hold in front of a running phase*).

**Held until established**:
A controller's altitude (CM, DM, forced altitude, `EXP <alt>`) given outside the published final approach fix to an aircraft cleared for an approach: the approach stays and the altitude is flown in place of the published altitudes until glideslope capture, until approach navigation sequences its next fix, or, when held above the glideslope, until the aircraft crosses the published FAF
(`ApproachClearance.AltitudeHeldUntilEstablished`, docs/phases.md, *Commands on an aircraft cleared for an approach*).

**Hold lift**:
Taking the boundary hold out of the list (`PhaseList.LiftHold`) for the span of a controller command or the engine's visual-reference loss pass, so the held phase is `CurrentPhase` while it is judged; `PutBackHold` restores the hold only if the held phase survived (docs/phases.md, *A boundary hold in front of a running phase*).

**Inside the FAF**:
Established on the final and no further out than a limit measured to the landing threshold. For the speed gate and the FOLLOW refusal the limit is the published FAF capped at 5 NM (`FinalApproachFix.IsInside`); for the altitude hold it is the published FAF uncapped (`FinalApproachFix.IsInsidePublishedFaf`, docs/approach-and-pattern-geometry.md). The go-around's rule is distance only (`FinalApproachFix.IsWithinFafDistanceOnCourse`).

**Level hold** (over the runway):
An arrival over the runway holding its height until an unfinished turn onto final is done, then descending at the glidepath rate (`LandingPhase.LevelHold.cs`, docs/landing-and-runway-exit.md). Not a low approach's level segment.

**Pattern compression**:
A traffic pattern flown narrower, at slower speeds and a 25° bank, because its normal size would cross another active runway; all or nothing, and only down to the type's compressed floor (`PatternCompression`, docs/approach-and-pattern-geometry.md, *Pattern compression*).

**Self-release**:
A boundary hold in front of a held phase ending itself, uncleared, because the held phase's remaining path (through the resume the hold would install) clears the held Class B by one orbit radius (`PilotProactive`, `BravoPathPredictor.PredictResume`; docs/airspace-database.md, *Path lookahead and self-release*).

**Protected corridor** (of a runway):
A runway's pavement plus its extended centerline 1 NM past each end, which pattern compression keeps a circuit's legs out of and the "crosses runway" warning tests (`PatternCompression`).

## Aircraft performance

**Crab removal**:
The 2 s after a crabbed touchdown in which the nose swings onto the runway while the aircraft rolls along its steering target (`GroundFrame.TouchDown`, `FlightPhysics.CrabRemoval.cs`, docs/landing-and-runway-exit.md).

**Crossover** (IAS/Mach crossover):
The altitude at which a constant Mach number and a constant indicated airspeed coincide. Above it the Mach number is the lower limit of the two, so a type's Mmo, not its Vmo, is the fastest it may fly; below it Vmo governs. It moves with the figures, so a refused speed names a Mach number above it and knots below.

**Mmo**:
A type's maximum operating Mach number (`AircraftPerformance.MaxOperatingMach`), null for a helicopter. With Vmo it is the fastest the type may be flown: a speed past it is refused as unable and physics holds every speed to it.

**Roll-in (turn)**:
Under the ramp turn model, the time an airborne turn takes to go from wings level to its full turn rate (`CategoryPerformance.RollInSeconds`: jet 5 s, turboprop 4 s, piston 3 s, helicopter 2 s, judgement values). The roll-out mirrors it, so the wings are level on the target heading; a turn-start point moves back by the lead the roll-in costs (`TurnShape.LeadNm`). Not the stand roll-in (the last leg into a parking stand, under Ground movement). See `docs/flight-physics.md`, Heading integration.

**Terminal speed cylinder**:
The airspace 14 CFR 91.117(b) holds to 200 KIAS: 4 NM around a Class C primary or towered Class D airport, from the field up to 2,500 ft AGL, less any Class B (and, for Class D, Class C) airspace over it (`TerminalSpeedCylinders`). An ATC speed above 200 kt lifts it; a Mach handed over to an IAS does not. See `docs/airspace-database.md`.

**Top of descent**:
The point where a descend via or a controller's crossing ceiling starts the aircraft down: the latest, over every in-force ceiling ahead, of the 3:1 distance (300 ft per NM, `FlightPhysics.TopOfDescentFtPerNm`) plus 1 NM per 10 kt it must slow by the ceiling's fix. Until then the aircraft holds level; a plain `DM` has none and descends at once. See `docs/flight-physics.md`, Vertical integration.

A pilot's "top of descent" in a request for lower is a second computation: the point where the aircraft meets its descent profile to the field or to a STAR altitude ahead (`PilotProactive.DescentProfileFt`). It only times the call and never starts a descent. See `docs/solo-training-pilot-speech.md`, Descent request.

**Turn model**:
The scenario setting (`SimScenarioState.TurnModel`) for how aircraft enter and leave a turn: `Instant` (the full rate from the first tick, stopping dead on the heading) or `Ramp` (a roll-in and roll-out; a rolling non-helicopter's nose-wheel steering ramps too, `CategoryPerformance.GroundSteerRampSeconds`). A fresh live load flies `Ramp`; a recording, checkpoint or rebuild keeps its own, and one made before the field existed reads `Instant`.

**Vmo**:
A type's maximum operating indicated airspeed in KCAS, from a type-certificate or OpenAP override figure or its pybada speed envelope class, raised to what the type's own profile schedule flies. See `docs/aircraft-performance.md`, Speed limits.

## Pilot speech

**Awaited readback**:
A pilot's queued reply that a frequency's readback gate is holding for: it airs on that frequency ahead of other pilots' lines, whatever the pilot is tuned to.

**Aviation floor**:
The content a varied spoken clause may never drop, add or reorder against its canonical clause (headings, runways, altitudes with their unit words, speeds, squawks, hold-short and crossing), checked by `AviationFloor.HoldsTemplate` for rule variant rows (the **value floor**) and `AviationFloor.Holds` for clause builders that only produce strings; a clause that fails it is spoken canonical (docs/pilot-phraseology.md, Variant floor).

**Builder variant set**:
The variant rows of a clause a readback builder renders itself instead of reading a rule (an altitude restriction, an expedite, a cross-fix restriction, an approach clearance, join or expect, a visual clearance, an airborne follow), a `BuilderVariantSet` in `PhraseologyRules.BuilderVariantSets`; the builder returns its canonical with its set and `VerbalizeBuilderClause` picks among the canonical and the band's rows.
_Avoid_: variant row (a rule's own `PilotVariantSet` row)

**Center-worked pair**:
In solo scoring, two IFR aircraft a center (`CTR`) student is scored on against 5 NM: at least one is not owned by a STARS position. "Handed over" marks an aircraft that came from an approach control (a STARS position owned it before any ERAM position did) and has not yet grown clear of the center's traffic (`IfrSeparationMinima`; docs/solo-training-evaluation.md).

**Chained readback**:
A readback of two or more commands (a CAPP with a route or crossing before it included): it never takes a chatty row or the quiet "alright," / ", thanks" flavour, a quiet frequency speaks the normal-band words and a busy one keeps its terse rows on every clause. A single command, conditioned or not, is not chained.

**Check-in butt-in**:
A second solo pilot's initial-contact check-in keying up 3 s after the last transmission while the frequency still waits for the controller's answer to the first, on a seeded 10% draw (`SpokenFormDraws.DrawCheckInButtIn`); ground and departure first calls never do it. See [solo-training-pilot-speech.md](solo-training-pilot-speech.md#check-in-butt-in).

**Comma-led capture**:
A spoken capture value that begins with ", " (the visual clearance's `{side}` ", left traffic" and `{follow}` ", follow the traffic"): the renderer attaches it to the text before it with no space, and an empty one leaves the next comma in place (`PhraseologyVerbalizer.Append`, `RenderVariantTemplate`).

**Dead-air share**:
The share of the last 60 s in which nobody was transmitting on the solo frequency, from the pilot and controller transmission intervals with overlaps counted once: 70% or more is quiet, 35% to under 70% normal, under 35% busy (`FrequencyActivityMeter.DeadAirShare`, docs/solo-training-pilot-speech.md).

**Effective band**:
The load band a pilot speaks at: the frequency's load band shifted by the pilot's trait, terse one step busier and chatty one quieter, clamped to quiet..busy (`PilotTraits.EffectiveBand`); the speech-rate nudge still uses the raw band (docs/solo-training-pilot-speech.md).

**Compared row**:
A row of `ReadbackAgreementTests` that dispatches one transmission and requires the RSP (parentheticals stripped) to appear in the pilot's Terminal readback; a row can instead be an **exempt row**, named with its reason (TAXI, solo traffic callsigns, ADCT), and the command describer is held to the same rows (`DescriberExemptions`, docs/pilot-phraseology.md).

**Exchange**:
An awaited read-back or controller response held on a frequency, one `ExchangeState` in `FrequencyState`'s list.

**Frequency key**:
Which position's `FrequencyState` a pilot speaks on: the callsign of its tuned position, or the empty default key for the student's side (`SimulationWorld.FrequencyKeyFor`).

**Garble**:
Two pilot calls keyed together on one frequency, so neither is received; each pilot then makes a re-call. The solo student sees `(blocked)`, the instructor and RPO the words marked `(garbled)`. See [solo-training-pilot-speech.md](solo-training-pilot-speech.md#colliding-calls).

**Group form**:
A number said as grouped words ("eleven thousand", "two fifty") rather than as separate digits ("one one thousand", "two five zero"); a pilot readback speaks it only on a busy frequency, through a variant row's `{alt:group}` / `{spd:group}` capture, and never for a flight level (`PhraseologyVerbalizer.AltitudeGroupWords`, `SpeedGroupWords`, docs/solo-training-pilot-speech.md).

**Handler readback**:
A readback clause a command handler builds itself and returns on `CommandResult.PilotReadback` (`HandlerReadback`), because it names what the handler resolved (an approach clearance's approach); it may carry a builder variant set and the spoken captures (`Variants`, `Captures`) so a varied pilot picks its final clause from the band's rows.

**Heard request**:
A pilot request whose call a controller has heard: its line has finished airing clean, or it waits for no airing. The controller AI answers only a heard request (`PilotPendingRequest.IsHeardBy`). See [solo-training-pilot-speech.md](solo-training-pilot-speech.md#colliding-calls).

**Held canonical**:
A clause spoken as its canonical text in every load band because it has no shorter form that keeps its meaning (a military route clearance, the Class B clearance, LAHSO, a cross-fix restriction with a speed, a circling approach clearance, CVA, airborne FOLLOW, PTAC); only the callsign position or an acknowledgement word may change.

**Load band**:
How busy a frequency is, in three steps (quiet, normal, busy), judged by the dead-air share of the last 60 s (`FrequencyLoadBand`, docs/solo-training-pilot-speech.md).

**Lowest position worked**:
The lowest position type a solo student works (`SimScenarioState.StudentLowestWorkedLevel`, CTR > APP > TWR > GND > DEL): the student works its own position and every type below it down to this one, answers the pilot calls those types take, and the sim plays the rest. The sidecar, the session-setup prompt or the Session settings panel's "Positions you work" row sets it, and `ScenarioAnswers` carries it per scenario.

**Phonemize**:
Turn TTS text into IPA phoneme codepoints with espeak-ng (`EspeakPhonemizer`, NuGet piper.phonemize) before synthesis; sherpa-onnx 2.0 has no text frontend for Piper, Kitten or Matcha and renders silence without it (docs/solo-training-pilot-speech.md).

**Phraseology library**:
`Yaat.Phraseology` (`src/Yaat.Phraseology/`): the words controllers and pilots say, kept apart from the simulation so that another game can share them.

It holds the spellers that read no data and what controllers say on the ground (`ControllerWords`) and the words of pilots' first call-ups, their clearance, release, taxi-in and closed-traffic requests, and their airborne check-ins and on-final, approach-assignment, re-call and say-again calls, and their position and altitude reports and follow and spacing calls (`PilotWords`).

One transmission is an `Utterance` of items. The library references no other project.

**Pilot trait**:
How much a pilot says on the frequency regardless of load: terse (25%), normal (50%) or chatty (25%), derived from the callsign and the scenario seed and never stored. Terse speaks at the next busier load band, chatty at the next quieter, clamped to quiet..busy (`PilotTrait`, `PilotTraits.EffectiveBand`, docs/solo-training-pilot-speech.md).

**Readback gate**:
The hold on the frequency an instruction was spoken on, between a controller instruction and the pilot's queued reply (readback, "unable", contact/handoff readback or pattern-size reply): other pilots' calls wait until that reply is on air, replies to several instructions in instruction order, released 8 s after the frequency frees for that pilot if the reply never queues (`FrequencyState.ExpectReadback`).
The reply to a deferred command (`WAIT`, the reaction delay) or a queued block is held for from when it fires: a student's or mentor's on the student's frequency, an AI controller's on the one the pilot was tuned to before, a scenario preset's on none. One frequency awaits a reply, the first that armed it. Snapshotted while the reply is still queued.

**Re-call**:
The same words a pilot says again a few seconds after its call was garbled, unprompted or when the controller's answer times it (`PilotTransmission.IsRecall`). Not a say-again repeat, which the controller asks for.

**Simulated tower**:
The tower the sim plays without a word at a towered airport where the solo student does not work the tower and no AI tower covers it (`PilotContactRoster.TowerIsSimulatedAt`): no tower call reaches the student, it clears a departure the student transferred for takeoff once the runway is clear, clears arrivals to land and sends them around when the runway is not clear. It also orders a pilot who gave up his takeoff off the runway.

**Student**:
In solo training, every hub connection signed in with the VATSIM CID of a CRC session at the student position, as primary or secondary and matched by callsign (`StudentIssuer`, decided by yaat-server in `RoomEngine.SendCommandAsync` and carried on `ActionInput.IssuedByStudent`). Not the same as `SimScenarioState.StudentPosition`, the position itself (docs/solo-training-pilot-speech.md).
The verdict is null when the room cannot tell (no CRC session at the student position, or a connection with no CID) and in the standalone engine: a null verdict counts for solo scoring, and only true makes the not-heard rule act.

**Student's side**:
The frequency the solo student talks on: the empty default frequency key (`SimulationWorld.DefaultFrequencyKey`), which a pilot with no tuned position, or one tuned to the student's position by `CT` or `MON`, speaks on.

**Student's traffic**:
In solo scoring, an aircraft whose track a position the student works owns, or one that has made initial contact and is tuned to such a position (`SessionGradability.IsStudentTraffic`; docs/solo-training-evaluation.md).

**Told to leave**:
A pilot marked `TrackOwner.Elsewhere` whose `CT`, `MON` or `FCA` still waits out its reaction delay (`AircraftState.IsToldToLeave`, read from the flag on the pending deferral that marked it, `DeferredDispatch.MarkedToldToLeave`, which is snapshotted). It makes no call-up or check-in of its own meanwhile (AIM 4-2-3).

**Tuned position**:
The position a pilot is tuned to (`AircraftState.TunedPosition`, a `TrackOwner`, snapshotted; null reads as the student's side). In solo training an aircraft spawned airborne starts tuned to its track owner and one spawned on the ground on the student's position.

The student's or an AI controller's `CT` or `MON` sets it to the target (the track owner when no target is given), their `FCA` and a `CT` to no resolvable position set `TrackOwner.Elsewhere`, and a pilot's initial call to an AI-staffed position tunes it to that position.

It returns to the student when the student accepts a handoff from another position (STARS accept and `**` convert, the ERAM `QT` convert), when the pilot makes its initial call or check-in to the student, and when a contact of any origin names the student's callsign. A scenario preset's `CT` elsewhere leaves it alone, and no student instruction other than `CT`/`MON`/`FCA` retunes it.
In solo training, a human's `CT`, `MON` or `FCA` held by a reaction delay sets `TrackOwner.Elsewhere` at issue on a pilot not already tuned away, and the real target is set when the contact fires. If that deferral fires without retuning the pilot, the mark is dropped and the pilot is back on the student's side, even with another contact still waiting; a frequency change that took effect stands whatever is refused after it.

An instruction to a pilot tuned elsewhere is not heard (docs/solo-training-pilot-speech.md). `IsTunedAwayFrom(student)` is the "left the student's frequency" test, by callsign (a null student counts any tuning as away). Track ownership and tuning are distinct, and judging the student reads each for its own question (whose traffic, whose frequency).

**Unaddressed say again**:
The controller's say again sent with no callsign (`AGAINU` / `AGAINU CS`, a Global verb the client sends for a typed `AGAIN CS`, for a bare `AGAIN` with nothing selected and for "BLOCKED, SAY AGAIN"): with calls blocked, every blocked pilot calls again; otherwise the pilot still on the frequency whose call awaits a controller response repeats, else the one that transmitted last (`PilotRepeat.PickUnaddressedTarget`, docs/solo-training-pilot-speech.md).

**Unaddressed stand by**:
The controller's stand by sent with no callsign (`STBYU`, a Global verb the client sends for a bare `STBY` with nothing selected): with calls blocked, every blocked pilot waits; otherwise the pilot who called does. It establishes no communications (docs/solo-training-pilot-speech.md).

**Value floor**:
The aviation floor for a rule's variant rows, checked by value rather than by rendered text: a row must carry the rule pattern's captures in the same order and the same ordered keyword classes, and only a busy row may drop climb/descend or the word runway on a runway clearance (`AviationFloor.HoldsTemplate`, enforced at test time over every row, docs/solo-training-pilot-speech.md).

**Variant row**:
One alternative spoken wording of a rule's readback, a template over the rule pattern's own `{capture}` placeholders listed under a load band in the rule's `PilotVariantSet` (`PilotVariant`, `PhraseologyRule.PilotVariants`); a Varied pilot's seeded pick chooses among the band's renderable rows (docs/solo-training-pilot-speech.md).

## Speech decoding

**Bare form**:
A runway, taxiway or gate spoken form that does not start with its noun ("three zero", "whiskey four"); the context decoder accepts one only after a lead-in word, since a bare number or NATO word usually means something else (docs/speech-context-decoder.md).

**Leading candidate**:
A callsign candidate whose span starts within the first tokens of a transmission and scores at least the say-again floor; when any candidate leads, no trailing one can be the addressee (`ContextDecoder`).

**Named place**:
A ground destination a controller names that is not a stand (an FBO, ramp or bay: "Signature", "Super Bay"), held in an airport's `GatePronunciations` file and spoken to the context decoder as a landmark entity.

**Opener**:
A word a prefixless callsign may directly follow ("tower", "roger", "correction"), listed in `ContextPhraseWords.Openers`.

**Prefixless form**:
A callsign spoken form without its telephony or "november": a flight number alone or a GA last three. It takes the address only at the start of a transmission or after an opener; every other callsign form is a **prefixed form**.

**Traffic lead-in**:
A word showing that the callsign after it is traffic and not the addressee ("follow", "behind"), listed in `ContextPhraseWords.TrafficLeadIns`.

## Live traffic

**Shadow**:
An aircraft spawned from a live real-world feed (SWIM/TAIS) that follows the feed rather than the simulation until someone assumes it (`AircraftState.IsShadow`, docs/live-traffic.md).
_Avoid_: live aircraft (ambiguous with a simulated aircraft in a live session), ghost

**Joined session**:
A direct CRC-hub connection (vEDST, no negotiate id) that has called `JoinSession` on a same-CID CRC session, its **primary**: it reads the primary's room, position and ERAM sector, registers no position of its own, and may call only an allowlist of hub methods (docs/crc-display-state.md).

**Unknown rules**:
The flight-rules reading (`LiveTrackRules.Unknown`) of a live track whose plan states none and whose beacon is no VFR conspicuity code, or that has no plan: a rules filter passes it only on "both", and the shadow keeps it as `UNKNOWN` until `ASSUME` seeds it VFR or IFR (docs/live-traffic.md).

**Unlinked shadow**:
An unowned live shadow whose rules are Unknown: ERAM never correlates it and the Radar draws it as an unlinked track (STARS Limited block, ERAM beacon LDB, `UNK` in the Rules column) (docs/live-traffic.md).

## ERAM commands

**Message type descriptor**:
The short name of an ERAM command variant that CRC shows under `ACCEPT` when the command succeeds, e.g. `INTERIM ALT` for `QQ` (docs/eram/README.md).
_Avoid_: readback, echo

**FLID**:
Flight identification: the field of an ERAM command that names the aircraft, as a callsign, a computer ID (CID), a beacon code, or a click on the track.

**Implied command**:
An ERAM entry typed without a command ID, such as `<FLID>` alone to accept a handoff or `<sector> <FLID>` to start one; spelled out, it is `QN` (or `QZ`).

**Cofie**:
"Contents of field in error": the text of the field an ERAM error is about, placed in front of the error, as in `AB12 FORMAT`.

**`/OK`**:
The ERAM logic-check override: added to a command, it lets the command act on a track the sector doesn't own, or past a check it would otherwise fail.

**SRS**:
The FAA's ERAM EDSM software requirements specification (Vol 1 Book 2, the appendices) that `docs/eram/` (its [rulings.md](eram/rulings.md) above all) cites by section and printed page; the maintainer keeps the PDF outside the repo.

**FDB / LDB**:
Full data block / limited data block: the two ERAM data block formats a sector sees for a track. An LDB is paired (the track has a flight plan) or unpaired.

**CERA**:
Controller-entered reported altitude: an altitude the controller types (`QR`, or `QQ R`) as the aircraft's reported altitude. It outranks Mode C in Field B/C and shows with a `#` until deleted.

**Field B / Field E**:
Data block fields named by the SRS: Field B is the assigned or interim altitude with the vertical-status character, Field E the time-shared slot for handoff/point-out sector, ground speed, destination and special codes.

**MCI**:
Mode C intruder: an untracked target reporting Mode C altitude, drawn with its own symbol and eligible for conflict alerts against tracked IFR aircraft.

## Radar display

**Radar**:
The instructor's radar view that mixes STARS, ERAM and EuroScope presentation (docs/plans/yaat-scope/README.md); it is the main window's Radar tab. The menus, windows and docs call it the Radar; the code word is Scope (`ScopeViewModel`, `ScopeCanvas`, `Views/Scope/`, `MainViewModel.Scope.cs`) and the typed verbs stay `.scope` and `.view`.
_Avoid_: Scope in menus and docs, and scope alone (the router's **Scope** is a different thing)

**Primary Scope (the Radar)**:
The one `ScopeViewModel` the main view model builds at startup (`MainViewModel.PrimaryScope`) and keeps until the app exits: shown as the main window's Radar tab, or in its own window while popped out.

**Extra Radar window**:
Another Radar window ("YAAT Radar #2", "#3", …; View › Windows › New radar window…) over a `ScopeViewInstance` with its own `ScopeViewModel` and state, saved in its own slot of the facility's current state; the primary Scope is the implicit #1, and extra windows are not reopened at startup.

**Layout**:
A saved, named window arrangement in the desktop client (View › Layout): window geometries, the pop-out windows (the Scope's included), extra Radar/Ground windows, Aircraft list columns, favorite sets and the open Strips/vTDLS tabs; never radar, ground or terminal view settings.
_Avoid_: window profile (its old name); Profile (a Radar display file)

**Alert cones (Radar)**:
The DB menu's ALERT CONES toggle (`.scope db alertcones`): whether an ATPA pair in the Warning or Alert state draws its cone on the Scope; on at open. The Monitor state has its own toggle, **Monitor cones**, and ATPA DIST gates only the in-trail distance text.

**Altitude limits (ERAM)**:
The two altitude blocks, one for targets and one for limited data blocks, outside which the Radar hides them (CRC's ALT LIM menu and `QD` entry). A full data block is never hidden by them.

**Altitude-mismatch mark**:
The `≠` cell after the altitude on an ERAM block's line 2 in Radar while the ERAM plan altitude and the filed altitude are both set and differ (never on a VFR or OTP plan); YAAT-only, CRC has no such marker. The dwelled block names the other side's altitude on an extra line (`TrackPresenter.EramAltitudeDiffers`).

**`$` prefix (Radar)**:
The marker that starts a YAAT command on the Scope's entry line (`$DM 110`, `$ UAL1 DM 110`, `$ ** UAL1 FH 270`): what follows goes to the YAAT command pipeline, and a click's callsign goes right after it. An entry that is neither a dialect entry nor a `$` one sends nothing and answers `FORMAT - $ FOR A YAAT COMMAND`, or `<first word> FORMAT` where the ERAM side answers. The old `PILOT` word is no longer a prefix.

**BCG**:
Brightness control group: an ERAM GeoMap's brightness setting that a map feature is assigned to.

**Brightness group (Radar)**:
One BRITE spinner's setting (`ScopeBrightnessGroup`): MAP A, MAP B, TARGETS, FDB, ALERTS (0 to 100 percent) or the modifiers LINE 4 (-20 to 0) and DWELL (0 to 20), each scaling the colours of the layer it names; per Radar window, kept in pref sets and the saved state, never sent to the server.

**Check List view (Radar)**:
ERAM's one view for the ARTCC's position relief (POS CHECK) or emergency (EMERG CHECK) check list, showing one at a time, whose items highlight on a press (`CheckListViewModel`, `.view check`).

**Compact text (Radar)**:
A Scope kind's datablock text drawn in the system monospace font at the Radar's CHAR size, which an ERAM block's **Font size** steps up from (`ScopeTextStyle.Compact`, the default for STARS and for ERAM); the other style is **Realistic text**.
_Avoid_: normal text

**COPX (Radar)**:
The EuroScope tag's next-fix field, after the destination: the fix the aircraft flies to, or the text `COPX` while it flies to none. A left click opens the COPX point list, a row per fix ahead that sends `DCTF` with the fix (`FixList.RemainingRoute`, `EuroScopeCopxFlyout`).

**CRC alias (YAAT)**:
A line in a `.aliases` file that CRC, and YAAT's dot handlers, expand into a command; not a CRC dialect.

**CRC dialect (Radar)**:
The typed-entry grammar of the Scope's profile as CRC's own scope reads it (STARS entries such as `+100` or `INIT`, ERAM verbs such as `QQ`); the preview reads it beside `$` YAAT commands and dot commands; a YAAT command needs its `$`, so the dialect never competes with one. Not a CRC alias.

**CRR group (ERAM)**:
A named ERAM continuous range readout group (`LF`): a point and its member aircraft, each shown its distance to the point in a range data block; listed on the Radar's CRR view.

**Datablock setting (Radar)**:
The room's choice of datablock, beside the Scope profile: Default draws the profile's own block (STARS, ERAM, or each owner's under Mixed), EuroScope draws the EuroScope block, with its field clicks, flyouts, draw route and heading vector, on every track under any profile; the bar, target symbol, pinned markers, conflict ring and typed-entry dialect keep following the profile; picked and saved per student position type like the profile, changed with the DATABLOCK menu or `.scope datablock`, and carried by a pref set (`ScopeDatablockKind`).

**Declutter level (Radar)**:
ERAM's display level, 0 to 3, which Ctrl+Shift+D steps (on release) and `.scope declutter` sets: 1 hides the ERAM bar and its SHOW tile, 2 also the CRR view (its open state kept), 3 also the MCA, the Response Area and the clock line, and the entry takes no keys but Ctrl+Shift+D. Per Radar, saved in pref sets and the saved state; targets, datablocks, maps and weather lines never change, and the STARS layout ignores it.

**Dialect (Radar)**:
The STARS or ERAM command language a Radar key or typed entry is read in: the profile's own, and on Mixed the selected track's owner's (a STARS-owned track reads STARS, an ERAM-owned one ERAM); with no track or an unowned one a key acts in the only dialect that binds it, and a key both bind passes on.

**Display brightness (ERAM)**:
The values the ERAM Scope's BRIGHT menu steps on CRC's own display BCGs (PR TGT, LDB, TOOLBAR and the like), apart from the BRITE brightness groups and the GeoMap BCGs; per Radar window, kept in pref sets and the saved state, never sent to the server.

**ERAM cursor (Radar)**:
The drawn pointer the Scope shows in place of the arrow under the ERAM template, sized by CURSOR SIZE (`EramCursor`).

**Feedback area (Radar)**:
The part of the Scope's entry area that shows the outcome of a sent entry (ACCEPT or the echo, a red error, or the handler's text); on STARS it replaces the Preview area, on ERAM/Mixed it is the lower half of the MCA, under the Preview area, and it clears on the next key (STARS), the next entry sent (ERAM/Mixed) or Esc.

**Field menu (Radar)**:
The pick menu a left click on a datablock field opens (`ScopeFieldMenus`): the one entry for that field from the shared menu catalog, with its submenu or flyout already open; a row sends for the clicked aircraft, or stages it when picked with Shift held. A middle click on an ERAM block with an empty preview opens it too.

An ERAM altitude, default Field E (airport letter and ground speed) and each line-4 token open a popup (Scope data column beside PILOT column) instead; an ERAM altitude, heading and speed follow the Field-menu style.

A STARS block's fields open one only with the "STARS field menus" setting on (`scopeStarsFieldMenus`, default off, as in CRC's STARS); off, a click on them only selects the track, and the note field still opens its box. With it on, a STARS altitude and ground speed follow the Field-menu style too.

**Field style**:
A per-field draw flag in Radar (`ScopeFieldStyle`: dim tail, strikethrough) that the presenter sets and the renderer reads; it never changes a field's rect.

**Field-menu style (Radar)**:
The "ERAM field menus" setting (`ScopeFieldMenuStyle`): what a click on an ERAM block's altitude, heading or speed opens. Simple (CRC) is CRC's compact FDB menu (`CrcMenuPopup`), Tabbed (the default) is the SCOPE DATA and PILOT columns one at a time behind an ERAM | PILOT tab strip, Side by side shows both columns.

Tabbed and Simple open on the remembered mode: the column (ERAM or PILOT) the last command sent or staged from either came from (`scopeFieldMenuLastMode`, kept locally, never in the settings bundle); switching tabs alone does not change it. On a STARS block (with "STARS field menus" on) Tabbed is a popup with one PILOT tab, Simple is CRC's compact menu in STARS colours with no chip, and neither touches the remembered mode.

**Block level**:
How much of a Radar datablock shows: Limited, Partial, Full, or Dwell (Full with the hover emphasis); YAAT's scale, composed from CRC's ERAM paired LDB, enhanced LDB and FDB and the STARS levels (`ScopeBlockLevel`).

**FieldRect**:
One laid-out datablock field in Radar: its slot, screen rect, text, color token and field style; `DatablockTemplate` returns one list of them per block, and drawing and hit-testing both read it.

**Font size (ERAM)**:
The per-kind size CRC's FONT menu steps for ERAM-template blocks (`EramFontSizes`: FDB, LDB, RDB), stepped from the ERAM text size preference under Realistic text and from CHAR under Compact text; size 1 leaves that base. LINE4 (-2 to 0) sizes an FDB's line 4 relative to the FDB size.

**GeoMap**:
An ERAM display's named set of video maps whose features are grouped into filters; one is shown at a time.

**GeoMap filter**:
A toggle that shows or hides the GeoMap features assigned to its number.

**Ground-target block**:
The two-line block the Radar draws for an on-ground aircraft in top-down mode on the STARS and ERAM templates: the aircraft ID, then the destination (else the beacon code) and the pilot's aircraft type; the same at every zoom level and on dwell (`ScopeBlockLevel.Ground`).

**HSF (ERAM)**:
The heading, speed and free-text notes of an ERAM track, entered with `QS`; while any is set the datablock shows the ↴ HSF indicator after line 3's Field E and line 4 shows the notes.

**Kind label (Radar)**:
The words the Preview area shows before the entry to say how it will be read (`$ FH fly heading`, `DOT .scope`, `STARS +100 temporary altitude`); `ScopeEntryClassifier` picks it. A STARS entry's label is `STARS <first word> <gloss>`, an ERAM entry's `ERAM <first word>`; the Scope's STARS entries are read by shape and by the pending key (a hotkey-started entry), not by verb; a typed word that spells a key command is plain text.

**MCA (Message Composition Area)**:
ERAM's boxed text entry area at the bottom left of the display; in Radar on ERAM and Mixed, the box under the Response Area that holds the Preview area over the Feedback area.

**Mixed (Radar template)**:
The Mixed profile's datablock look, which draws each track in its owner's block: an ERAM sector's owner gets the ERAM block, a STARS position's the STARS block, an owner with no sector code the ERAM block, an unowned track the look its zoom band's `unowned` field names (STARS up to 120 NM, ERAM beyond, as shipped); a routing id resolved per track (`ScopeOwnerKind.Resolve`), not a template of its own.

**Monitor (`MON`)**:
The ground hand-off with no check-in (7110.65 §2-1-17.e): `CT`'s transfer, after which the pilot listens on the position and withholds its ground calls until addressed. The mark is `AircraftState.MonitoringUntilAddressed` (`Pilot/MonitoringCall.cs`, docs/solo-training-pilot-speech.md "Monitoring pilots"). Not the ATPA Monitor state below.

**Monitor cones (Radar)**:
The DB menu's MONITOR CONES toggle (`.scope db monitorcones`): whether an ATPA pair in the Monitor state draws its cone on the Scope; on at open. The Warning and Alert states have their own toggle, **Alert cones**.

**OTHERS level (Radar)**:
The level (Full or Partial) that tracks the viewer does not own draw at: the zoom band's `othersLevel` for the current range (ERAM Partial, STARS Limited, EuroScope tags unchanged) until the OTHERS button or `.scope others` pins it; the viewer's own tracks and the one under the cursor stay Full.

**PILOT column (Radar)**:
The right column of an ERAM popup (gold, "sends a pilot command"): the Maintain altitude panel on the altitude popup, Fly heading and Assign speed on the fourth-line ones (none on the free-text popup); a row click sends for the clicked aircraft and Shift+click stages `$ {callsign} {command}`; beside the Scope data column.

**Pin (Radar)**:
A value set by hand over the zoom band's default (others' level, vector minutes, history, rings) that stands until AUTO or `.scope auto` clears every pin; kept in pref sets and the saved state (`pinOthersLevel`, `pinVectorMin`, `pinHistory`, `pinRings`) and across a profile change.

**Pref set (Radar)**:
A named snapshot of a Radar's range, centre, template, profile, maps, brightness, display settings and open views, kept per facility (the viewer's facility) and managed by `.scope pref` and the PREF button. The Scope's own state saves itself per facility, and per scenario, as the same record and comes back when the Scope opens for that facility or the scenario loads, and a pref set is a named copy on top.

**Press ladder (Radar)**:
The ordered list of rungs a pointer press on the Scope runs through (`ScopeCanvas.RunPressLadder`); the first rung that handles the press ends it, so an interactive mode inserted at the wrong place steals clicks from a lower rung. The release ladder and the move hooks are the same shape.

**Preview area (Radar)**:
The part of the Scope's entry area that shows the entry being typed, with its Kind label and a trailing `_`; on STARS one unboxed area at the top left below the SSA's default place, on ERAM/Mixed the upper half of the MCA.

**Radar dialect key**:
The rebindable Radar key (Settings > Keys, `UserPreferences.DialectKey`, `radarDialectKey`) that types a backtick at the entry with the Scope focused: CRC's STARS delta, or the ERAM clear-weather marker. Defaults to Ctrl+backtick while another key (Focus command input, by default) is the bare backtick, else the bare backtick; Shift+backtick on ERAM still types the overcast marker.

**RADAR FILTER (ERAM)**:
ERAM's toggles that re-admit targets, histories and limited data blocks the altitude limits or the no-Mode-C rule leave out (`EramRadarFilters`); none hides anything.

**Range data block (RDB)**:
The small text beside an ERAM full data block's target giving the track's distance to its CRR group's point, in the group's colour, placed by CRC's RdbOrientation table.

**Realistic text (Radar)**:
A Scope kind's datablock text drawn in Terminus Bold at CRC's text size for it (`ScopeTextStyle.Realistic`; STARS 0-6, ERAM 0-4), in fixed glyph cells and with CRC's row pitches, ignoring CHAR (an ERAM block's **Font size** steps up from the ERAM size); chosen per kind in Settings › Appearance › Radar datablock text, so a Mixed Radar can draw one kind realistic and the other compact.

**Response Area (RA)**:
ERAM's message area above the MCA; in Radar on ERAM and Mixed an empty box above the MCA, kept for readouts.

**Rung (Radar)**:
One step of the press, release or move ladder: a partial method of `ScopeCanvas` that a feature implements in its own file (`PressBlockHide`, the heading-vector press, the draw-route press) and that reports whether it handled the event.

**Scope data column (Radar)**:
The left column of an ERAM popup (cyan, "runs an ERAM entry"). On the altitude popup (`ScopeDataAltitudePopup`) it is an altitude box and rows for the FP altitude, interim, local interim, procedure, interim plus CERA and CERA-only entries and the three clears. On the fourth-line popups (`ScopeDataHsfPopup`) it is a Heading, Speed or Free text section: a box opening on the stored value, a Set row and a Clear row (Clear all HSF for free text).

Each row shows its entry; a row click runs it at once, Shift+click stages the bare entry in the Preview area. Beside the PILOT column.

**SSA (Radar)**:
The status area, a view of the Scope, open by default and floating at the scope's top-left: two lines in CRC's format, the UTC time with the primary airport's altimeter and id, then `OK/OK/NA FUSED {range}NM` (or `NA/NA/NA` in red when not in a room with an active position) (`SsaLines`).

**Status slot (Radar)**:
ERAM line 3's Field E, after the CID: the first applicable of special-purpose code, handoff, recently accepted, beacon mismatch or `NONE`, `FRZN`, `CST`, else the destination's airport letter and the ground speed; never time-shared.

**Target symbol (Radar)**:
The glyph an ERAM-template track draws at its target for the return's state: `\` correlated beacon, `/` uncorrelated beacon, V for 1200, X or + for a primary, three bars for ident, none while coasting (`EramTargetGlyph`, `EramSymbolState.TargetOf`). Distinct from the *Track symbol*.

**TDM (Radar)**:
Top-down mode: the Scope's TDM toggle (button, `.scope tdm on|off`, Ctrl+Shift+T in the Radar window) that draws on-ground aircraft (with the ground-target block on STARS and ERAM), below-the-display-floor aircraft and the TDM-only maps; a saved display setting, not a pin.

**TDM-only map**:
A video map vNAS flags `TdmOnly` (an airport diagram): the Radar draws it only while TDM is on, even with its toggle on.

**Tear-off (Radar)**:
A view pulled out of the dock onto the scope as its floating card (left press on its title to move it, `▸` to dock it again), anchored to the nearest scope corner by a dx/dy distance (`ScopePlacement`) and set by `.view … tear` (`ScopeTearoffLayer`).

**Template (Radar)**:
A C# description of a datablock's lines: which fixed named slots each line places, their separators and gaps; selected by id ("stars", "eram", "euroscope", or "mixed", which routes each track to its owner's template) and picked by the Scope profile and the datablock setting (`ScopeViewModel.TemplateId` is the EuroScope template on every track while the setting is EuroScope, else follows the profile kind); the Scope has no Template button.

**Tile (Radar)**:
One button of the Scope's toolbar or of a tray: a full-height tile on the bar, or a half tile stacked in a pair with another; a tray's tiles are half height with one line.
_Avoid_: cell, chip

**Toolbar (Radar)**:
The full-width navy row of buttons across the top of the Radar window (`Views/Scope/Toolbar/`), one theme for every template with a cyan active state; a menu button opens a tray below the bar while the main row stays visible, and every action is also a `.scope` or `.view` dot command.

**TrackPresenter**:
The pure Radar step from an aircraft's model, template id, ATPA peer, flash phase and selection to a `TrackPresentation`: slotted fields, each with its text, stable text, color token, click action and field style.

**Track symbol (Radar)**:
The track-position symbol an ERAM-template track draws under a Full or Dwell block, over its *Target symbol*: a flat diamond (correlated with a destination), a free D, a coast hash or a frozen bow-tie (`EramTrackSymbol`, `EramSymbolState.TrackOf`).

**Tray (Radar)**:
The grid of a menu button's children shown under the toolbar while the main row stays visible: two rows of one-line tiles filled column by column, continued in a further two-row block when wider than the window.

**Viewer (Radar)**:
The position the Scope is viewed from: the instructor's active position (the scenario's student position by default, changed with `AS`), whose ERAM sector decides VCI, R and the handoff text (`ScopeViewer`).

**Views dock (Radar)**:
The fixed-width right-hand column of the Scope under the toolbar that holds its docked views and hides when none is docked: each view a card opened and closed by the VIEWS tray or `.view`, and floating off the dock when torn off (`Views/Scope/Dock/`); the Tab list is planned (docs/plans/yaat-scope/README.md).

**Zoom band**:
A range interval in a profile (e.g. up to 30 NM, 30–120 NM, beyond) that sets defaults such as other controllers' block level, vector length and history count; the Scope's band is the first whose `maxNm` is null or at least the range (inclusive); its `unowned` (`stars` or `eram`) is the look an unowned track draws in on the Mixed template. A manual change pins the value until AUTO.

**Swept position**:
An aircraft's ERAM position as of its last 12 s sweep (`EramSweptPosition` in yaat-server's `AircraftChangeTracker`): what CRC's ERAM display shows, and where a coverage coast and a QT without a location start from, rather than the live position.

**Dwell**:
ERAM's hover emphasis on a data block; in Radar, hovering a track (within 8 px of its symbol, or on its block) shows the block's Full content drawn on top, undimmed and boxed, and moving off releases it.

**Dwell lock**:
A hold of an ERAM data block at Dwell, toggled by left-clicking its callsign (Field A). Two locks exist: the student's per-sector lock set in CRC (the server keeps it per aircraft and sector, and the Scope shows it only for its viewer's ERAM sector), and the instructor's local Scope lock, which lives on that scope only, needs no ERAM position and is never sent to CRC.

**Pilot lens**:
Radar overlays drawn from simulation truth rather than from what the controller's system shows: the aircraft's intended path (PATH), queued pilot commands (QUEUE, a count badge with the pending lines on hover), actual check-in state (CHECKIN, a tag: an open request, no call, VCI mismatch), the RPO queue view. Off by default; the PILOT LENS menu (`.scope lens`) switches it.

**Min sep**:
The STARS minimum separation readout on the Radar (`MIN`): for one pair of tracks, the lateral closest approach their current ground tracks and speeds project, drawn as the predicted points and boxed as `0.00 NM`, or `NO XING` over the current distance when they do not close. One pair at a time, the Scope's own, never saved; not a conflict alert.

**Scope entry**:
Data a controller types into their display's automation (ERAM `QQ`, a STARS scratchpad, `CRUISE`/`QZ`): it changes what the displays show and never moves the aircraft, unlike a pilot command. A cruise-altitude entry changes the plan and never the climb (Filed cruise altitude (pilot's copy)).

**Nudge**:
A range/bearing readout pushing an auto-placed data block (one at its default or deconflicted placement, never a manually dragged one) just far enough aside to stay readable, capped at the leader's maximum length; the block returns once the readout no longer needs the room (`RblReadoutPlacement`).

**App tool**:
A YAAT client method marked `[AutomationTool]` that the client-driver MCP lists (`list_app_tools`) and calls by name (`call_app_tool`): a setup action such as framing the radar or loading a recording, done directly rather than through the UI.

**Recording mark**:
A labelled moment in a client-driver recording (`record_mark`, or `wait_until`'s `stop_recording`), saved in `<clip>-marks.json` beside the MP4 with its wall time, its seconds into the clip and the scenario's sim seconds, so an edit can find the moment again.

**Situation**:
A named bucket of aircraft phases and state (Taxiing, Holding short, Final, IFR arrival…) that picks an aircraft menu's quick commands.
_Avoid_: phase (one situation spans several phases)

**Quick commands**:
The short, user-editable list of commands an aircraft's right-click menu shows first for its current situation; the rest sit under All commands.
_Avoid_: favorites (the Favorite commands submenu is the user's own typed commands, the same in every situation)

**Alias (menu alias)**:
The command verb a menu row shows beside its label, right-aligned and dimmed, so a mouse user learns what to type: the row's verb as the controller's command scheme spells it (the primary verb), `A / B` for a row sending two verbs and `A …` for three or more.

**All commands**:
The aircraft menu's submenu holding every command for the aircraft, grouped by task category in one fixed order, each shown by its catalog predicate alone; the quick commands are a filtered pick from it.

**Armed behind**:
The pending state the For section's Behind {traffic}, then taxi… sets on a Ground view (`GroundViewModel.ArmedBehind`): the aircraft's next taxi from that view's point menu or a drawn route is sent as `BEHIND {traffic} …`, and nothing is sent until then.

**Assign self as RPO**:
Makes the user the RPO of an aircraft, from the aircraft menus, `TAKE` or the Take control key (Ctrl+T); **Unassign self as RPO** gives it up, **Assign RPO** gives it to another room member and **Unassign RPO** leaves it to nobody. It is who works the aircraft in the room, never its track.
_Avoid_: take control, give control (**Take control** ends a playback)

**Task category**:
One of the seven groups All commands sorts its commands into, in this order: Runway, Taxi, Vectors, Approach, Pattern, Pilot reports, Track and coordination (`MenuCategory`; `MenuCategories.Of` gives a catalog id's category, `Label` the group's header). Live traffic (Assume items) and Sim (Warp, Delete) are categories too, for the quick commands only. An id in none (Favorites, Command…, Note…, the spawn, point-menu and For-section items) is in `MenuCategories.Uncategorized`.

**Icon strip**:
The glyph buttons at the top of an aircraft menu, six to a row: every glyph-bearing quick command, grouped by task category (each group a strip segment under its category label); the rest show as text below it. A point menu opens with its own flat, unlabelled icon strip of the ground point items that apply. The Show quick command icons setting turns every strip off and lists those commands as text rows instead.

**State line**:
The dimmed, disabled row under an aircraft menu's title that says what the aircraft is doing now, as segments joined with ` · ` (`Approach · 3,000 ft · 180 kt · KOAK rwy 30`, `Taxiing · C · KOAK`, `Landing · runway 28R · 62 kt`); a segment with no value is left out, and with none left there is no row (`SharedMenuGroups.StateLineItem`, phase names from `PhaseDisplayNames`).

**Label line**:
The state line's row while an icon strip's icon is pointed at (or keyboard-focused): it shows the entry's name and the command it sends in place of the state line, scrolling as a marquee when too long, and is blank at rest on a menu with no state line (`QuickCommandLabelLine`).

**Quick-list visibility rule**:
A rule that hides a quick command in its situation by the server's situation flags or `NextCrossingRunway` (Cross only when a runway lies next on the taxi route, Cancel takeoff clearance only before V1); quick list only, All commands keeps the entry (`AircraftCommandApplicability.Shows*`, applied by `QuickCommandResolver`).

**Quick-list widening**:
A rule that admits a quick command in a phase its catalog predicate leaves out, once a sim acceptance test proves the sim takes the command there (`AircraftCommandApplicability.Widens*`); quick list only.

**Catalog entry (menu catalog)**:
One command the aircraft menus can offer, with a stable ID (`<group>.<item>`, never reused), a label, a default flight-rules filter, an applicability predicate and a builder (`MenuCatalogEntry` in `Yaat.Client.Core/ContextMenus/`); quick commands are lists of these IDs.

**Category label**:
The small upper-case name (RUNWAY, TAXI, ..., LIVE TRAFFIC, SIM) with a tick and a trailing rule that heads a strip segment on the icon strip, ending in "…" when the segment is too narrow for it (`QuickCommandStrip`, text from `MenuCategories.Label`); a wrapped category's later rows and the uncategorised icons have none.

**Menu host**:
The surface that owns an aircraft menu (radar, ground, aircraft list) as a catalog entry's builder sees it (`IMenuHost`): sending the command text, and whatever popups or reads the entry needs.

**Runway entry (Taxi to runway)**:
A runway hold short the Taxi to runway flyout offers as one title line with its variants under it, reached by the shortest route from the aircraft: the **full-length entry** at the runway's end, or an **intersection entry** whose runway remaining (shown as `~N ft avail`) is at least the type's takeoff distance (`TaxiRouteRow`, `GroundViewModel.GetTaxiToRunwayChoices`); the client's own ranking, separate from `RunwayEntryPoint`, the Sim classifier behind a queued departure's `28R@E`.

**Chip**:
The small button under a flyout row that sends a variant of the row's command: a facing under a Push back to… target (`PUSH TE FACE N`) or another holding position under an Air taxi runway row (`ATXI 28R@E`). Its accessible name is its command.

**Click context (menu click)**:
What a right-click gives an aircraft menu (`MenuClick`): the aircraft the menu commands, the previously selected aircraft that sends the relative items (null when it is the clicked one), the clicked point on a point click (`MenuPoint`: a map position, a taxi node, a runway end; null on an aircraft click), and the list's selected rows (`[]` on the canvases).

**Command row**:
A clickable, templated context-menu row that sends a command: an optional glyph, the name, a detail, a distance and the command text (`MenuCommandRow`, drawn by `MenuCommandRowTemplate`); the Preset taxi route (the taxiways under the name) and Exit left / right rows are command rows; the Follow…, Give way to… and Hold short of… rows draw their own layouts.

**Glyph row**:
A clickable context-menu row led by a quick-command glyph, with a label, an optional dimmed note and the command text (`MenuGlyphRow`, drawn by `MenuGlyphRowTemplate`); a dimmed one stays clickable. The pattern entries' runway flyout rows are glyph rows, the glyph rotated to the runway's true course less 270°.

**Handoff code**:
The shortest code that names exactly one position to `HO` in the room's scenario (the TCP or ERAM code, else the callsign, else `callsign@code`), sent by the server on each `OnlineControllerDto` (`RoomEngine.SelectionCodeFor`) and by the Initiate handoff… flyout as the row's command; null with no scenario loaded.

**Hold key (Radar)**:
A Radar key whose readout shows only while the key is held (`ScopeKeyTable.Holds`, `ScopeCanvas.IsReadoutHeld`): STARS F1 shows beacon codes in place of callsigns and forces Full blocks, ERAM F10 shows the aircraft type on line 4. It starts no entry word. The two readouts are independent: each ends when its own key is released, and losing focus, window deactivation or a profile change ends both.

**Hold short ladder**:
The Hold short of… designed flyout (`HoldShortLadder`): the aircraft's route from where it is to where it ends as a list of **stops**, each a bar along the route (runway bars two amber lines, taxiway bars teal dashed) with its name, where, distance and `HS` command, nearest first, under a line for the aircraft itself (`now, taxiing on D`) and over a dimmed, unclickable last row for where the route ends (`Spot 5 · route ends here`). Holding short, it starts after the held bar.

**Hotkey-started entry (Radar)**:
A STARS entry a key press begins (F3 `IC`, F7 `F`, End `MIN`, Ctrl+F10 `RANGE` and the rest of the key table's STARS words): the key makes its command pending (`ScopeViewModel.EntryKey`) and the Preview area draws CRC's prompt apart from the parameters typed after it. Backspace never deletes the prompt, Esc cancels it, and command history recalls the key with the text. Typed words are plain text, so typing `MIN` or `INIT` starts nothing, and ERAM's keys type their word as text instead.

**Landable (runway end) / short runway end**:
A runway end is landable for a physical aircraft type when its landing distance available is at least 1.15 times the type's landing distance, and short otherwise (`RunwayLandability`); a type with no figure, a helicopter and a `VEH*` type are always landable. The pattern entries' flyout lists landable ends first and marks short ones "short".

**Designed flyout**:
A quick command's strip flyout built from rows with their own layout (glyph or badge, label, what it sends) instead of a copy of a context submenu; the same rows serve the entry's All commands submenu. Cleared for takeoff, the pattern entries' runway flyout, Push back to…, Follow…, Give way to…, Hold short of…, Preset taxi route, Taxi to runway, Air taxi, Land, Exit left, Exit right, Cleared approach and Expect approach are designed flyouts.

**Detail row**:
A disabled, dimmed label row in a menu that sends nothing (`SharedMenuGroups.DetailRow`), such as the point menu's FRD, distance and bearing line; not a command row.

**Map cue**:
What a pointed or focused menu row draws on the Radar (`MapCue`, sent through `IMenuHost.SetMapCue`): a solid ring on the aircraft the row names, a dashed bearing line to it from the commanded aircraft labelled with its clock position and miles, and a dashed ring on the aircraft the call resolves to when that is another one, with the named aircraft's datablock highlighted. It clears when the menu closes; the radar and Scope counterpart of the **scope preview**, which only the ground views draw.

**Point menu**:
The menu a right-click on empty map (radar) or on a taxi node, runway threshold or runway surface (ground) opens for the selected aircraft: on the ground, an icon strip of the taxi items that apply, then the shared `point.*` items its state allows (Fly heading, Direct to, Hold, Taxi here, Taxi to runway, Push to, Custom taxi, Warp here), then the view's own point items (markers, Measure, FRD, Draw taxi route from the node).

**Primary verb**:
The first alias of a command in the controller's command scheme (`CommandPattern.PrimaryVerb`), the verb the command bar completes to and a menu row shows as its **alias**.

**Scope preview**:
What a pointed or focused Give way to… / Follow… row draws on the ground views (`ScopePreview`, sent through `IMenuHost.SetScopePreview`): a ring on the row's aircraft, the commanded aircraft's route solid and the row aircraft's dashed, and, for Give way to…, the **meet point** ringed in amber. A pointed or focused Hold short of… stop draws the bar boxed and the aircraft's route solid to it, with no ring. It clears when the menu closes and is not drawn on the radar or the Scope.

**Scope profile**:
A Radar display file (STARS, ERAM or Mixed; `scope/profiles/{stars,eram,mixed}.json`) that picks the bar, the target symbol, the default datablock look (the renderer's template: stars, eram, mixed per owner), the zoom bands, the typed-entry dialect, the toolbar order and the views order;

picked once per room when the student position first arrives (an ERAM sector is ERAM, a TRACON or ATCT position STARS, else Mixed, or the profile last picked by hand for that position type) and changed with the PROFILE menu or `.scope profile` (the datablock setting beside it has its own DATABLOCK menu and `.scope datablock`), and the STARS profile until the room has one;

a pref set is the same shape with one user's values.

**Staffed position**:
A position in the room's controller list that has a controller signed on (a live CRC client or a scenario auto-connect position, `OnlineControllerDto.IsActive`), as against a standby one. The Initiate handoff… and Point out… flyouts list only staffed positions.

**Stage (a menu pick)**:
To put a Scope field menu row's command in the Scope's Preview area as `$ {callsign} {command}` instead of sending it, so Enter runs it; done by Shift+click on the row (`ClientMenuHost.Stage`, `ScopeEntryStaging`). A Shift+click that produces a bare ERAM entry (a Scope data row, the HSF indicator, the VCI cell) stages that text with the track as the pick (`ScopeViewModel.StageEramText`). Not the spine's "step".

**Strip flyout**:
The flyout a quick-command strip button opens, holding the items moved out of that command's menu item (`QuickCommandStrip`); items that follow live data stay current in it through `IStripFlyoutContent`.

**Strip segment**:
A run of one task category's icons on one icon-strip row (`QuickCommandStripSegment`); a row holds one or more segments, neighbouring partial groups sharing a row with a thin rule between, and packing is `QuickCommandStripLayout.Pack`. Not the sim-second **Segment** above.

**Tab strip**:
The row of tabs at the top of a designed flyout, each a runway or group, with a state beside its label: nothing when its rows are known, a spinner while they are searched, a dimmed `none` when there are none (`FlyoutTabStrip`, `FlyoutTabState`); the arrow keys move between tabs without wrapping; Taxi to runway has one tab per runway end.

**View section**:
The few canvas-only items a view adds to the shared aircraft menu, which the builder places last in All commands after a separator, or at the root of the point menu (the Radar's Display and Draw route, the ground's Display; the aircraft list has none); they have no catalog entry and never sit on a quick-command list. The Radar's Draw route has a catalog twin, Draw route… (`MenuIds.RouteDraw`), which arms the same route drawing and sits on the VFR quick-command lists; the canvas item itself stays out of the catalog.

**Menu session**:
The session settings an aircraft menu's predicates read (`MenuSession`): the user's initials, solo training mode and the VFR-commands-for-IFR mode.

**For section**:
The block at the top of an aircraft's menu, under its header, while another aircraft is selected: `For {selected} (selected)`, a line saying where the clicked aircraft is from the selected one, and the items sent as the selected aircraft (Report in sight and Follow in the air; Follow, Give way to and, sending nothing until a destination is picked, Behind, then taxi on the ground), then `For {clicked}` over the clicked aircraft's own items (`SharedMenuGroups.AddForSection`).

**Traffic row**:
One other aircraft as a menu's traffic list shows it, seen from the aircraft the menu commands: in the air a `MenuAirborneTrafficRow` (a `MenuTrafficRow`: callsign and type, distance, clock position, altitude difference; plus direction of flight and pattern leg), on the ground a `MenuGroundTrafficRow` (callsign, type, distance in feet, state such as `taxiing on W · ahead`).

**Gone row**:
A Follow… or Give way to… row whose aircraft has left the ground, a Hold short of… stop the route has left, or a Preset taxi route row the host no longer returns, while the pointer holds the open flyout's list in place: dimmed, reading `gone`, disabled, skipped by the keyboard and sending nothing.

**Live refill**:
A strip flyout's once-a-second rebuild from the host's data while it is open (`FlyoutLiveTick`): rebuilt nearest first with the pointer outside, held in place with gone rows and teal-edged newcomers with the pointer inside (Follow…, Give way to…, Hold short of…, Preset taxi route).

## CRC hub connections

**Direct connection**:
A CRC hub socket identified by its own YAAT `access_token` (vEDST, Tower Cab 3D) rather than by a CRC negotiate: it never joins the lobby or attendance, and reaches a session only through `JoinSession`, with a primary of the same CID or, for Tower Cab 3D, a room session (docs/vatsim-auth.md).

**Primary**:
The CRC connection whose session a direct connection joins; the joiner reads the primary's room.

**Negotiated joiner**:
A direct connection that also negotiated first (Tower Cab 3D): it keeps its negotiate id as its connection token, so it can register for UDP entity updates, while its CID comes from its access token.

**RD list**:
A STARS coordination (rundown) list: the items a tower sends a departure on, to the receiving sector (`CoordinationChannel`, the `RD` verbs). A position shows the lists of its own TCP and of every TCP consolidated under it, and an item leaves the list when STARS acquires the departure. Not the hold-for-release rundown.

**Room session**:
The synthetic `room:<roomId>` session `GetSessions` offers a Tower Cab 3D connection whose CID has no CRC primary: joining it attaches the connection to the room its CID joined most recently (`TowerCabRooms`, docs/vatsim-auth.md).

**Rundown (hold-for-release)**:
The live list of departures held at each armed field (`HeldDeparturesChanged`, the Rundowns window's Hold for release section), in docs/hold-for-release.md. Not an RD list.

**RUNDOWN list**:
The Radar view's overlay that merges the room's RD lists (every channel, unfiltered by position) into one screen-space list with a channel column, the user can drag (`ScopeRundownList`, docs/radar-profiles.md). Not the hold-for-release rundown.

**Rundowns window**:
The View › Bars › Rundowns… window: one section per STARS RD list that has items, each row a coordination line with a right-click menu like the RUNDOWN list's, then the hold-for-release rundown's Release next and Release buttons while a field is armed (`RundownsWindow`, docs/client-file-map.md). Not the Radar view's RUNDOWN list.

**Tower Cab member**:
A Tower Cab 3D connection listed in Room members (`ClientKind.TowerCab`, keyed by its CRC client id): it never counts toward attendance or OpenPositions, is never persisted, and a kick of its CID removes it with the CID's other connections.

## CRC driver hook

The startup hook in the private yaat-server repo that lets the client-driver MCP drive CRC with no real input; detail in yaat-server `docs/crc-driver-hook.md`.

**Breach**:
The state the hook enters when its fence finds CRC connected to a non-loopback environment: it brings every CRC window to the front and refuses every verb except `hello`, `status`, `profiles` and `dialog_list` (invariant 3 in yaat-server `docs/crc-driver-hook.md`).

**CBT veto**:
The hook's `WH_CBT` procedure on CRC's main thread returning 1 for `HCBT_ACTIVATE`, so no CRC window ever becomes the active or foreground window; it is what holds, because WPF resets `WS_EX_NOACTIVATE` after a window is created (yaat-server `docs/crc-driver-hook.md`, invariant 3).

**DCB**:
The STARS Display Control Bar, the button strip around the scope; the hook refuses a `click` inside it and allows no DCB F-keys, since they move the real cursor (yaat-server `docs/crc-driver-hook.md`, invariant 4).

**Epoch** (of the CRC driver hook):
The session, network client, hub connection and connected host CRC is on; when it changes, the hook sends Escape to every InputManager and closes the menus and dialogs it opened (yaat-server `docs/crc-driver-hook.md`, invariant 10).

**Fence**:
The check, `Fence.Check`, run in the same dispatcher operation as each input, that CRC is connected to a loopback environment; it fails closed, and a non-loopback find is a breach (yaat-server `docs/crc-driver-hook.md`, invariants 1 and 2).

**Slew**:
Selecting an ASDE-X target as clicking its icon does; `asdex_slew` calls `InputManager.HandleIconSlew` directly because the real hover reads the owner's cursor (yaat-server `docs/crc-driver-hook.md`).

## Client settings

**Field advisory flyout**:
Report field in sight… in RPO and in solo training: the user types the clock and miles of the destination field (or sets them on the clock dial and Miles stepper) and Enter sends `RFIS {clock} {miles}`; the true values are pre-filled and followed unless the solo pre-fill setting leaves them for the student, and the sim records any value, so the flyout never grades it (docs/client-context-menus.md).

**Import clash**:
An incoming named entry (a macro, a favorite set, a layout) that matches an existing one under Merge, resolved per entry by Skip, Overwrite or Rename.

**Info column**:
The Aircraft list column that shows an aircraft's contextual summary (`SmartStatus`): the server describes the phase, clearance and next intention once per broadcast and the client displays the text verbatim; a pending alert is prepended.

**Room-only setting**:
A session setting with no default in Settings › Scenario defaults: it belongs to the room, and any RPO in it changes it only in the Session settings panel or on its own button or window (live traffic; releases). Scenario defaults lists them in its "Set in the room, not here" card (USER_GUIDE.md "Scenario defaults").
_Avoid_: flyout-only setting (releases live in the Rundowns window, not the flyout)

**Route-fix alias**:
A `&rte`, `&rteN`, `&nav` or `&navN` name in command text that stands for the fixes of the filed route or of the route the aircraft is flying, replaced by fixes: `&rte` names when the line is sent, `&nav` too in a part that acts at once and when the part runs in a Waiting part (docs/command-chaining.md, Abort on fire-time failure); it is no macro parameter and no favorite field.

**Section link**:
A button in a Settings section that opens the section where a shared setting lives (its one home), such as Radar's font-size link to Appearance; it carries that setting's search aliases, so a search finds the setting at its home and at each link (docs/client-settings-and-menus.md).

**Session settings**:
The panel the gear on the command input opens, which shows and changes the room's live session settings for every RPO in it; Settings › Scenario defaults holds the user's defaults that a scenario load sends to it (docs/client-settings-and-menus.md).

**Settings bundle**:
A `.yaat-settings.zip` holding a `manifest.json` and one file per item type (preferences, macros, command verbs, favorites, grid layout, layouts), each in its single-item format; the Import / Export hub reads and writes it. Preferences travel only by an allowlist of Settings-section keys, each validated on import.
_Avoid_: settings backup, profile (a layout is not a bundle)

**Solo advisory flyout**:
Report traffic in sight… in a solo session: the student types the advisory as they would say it (clock, miles, direction, type, altitude, or a pattern or reporting-point form) and Enter sends the structured `RTIS`; its ghost is the grey hint under the box naming the next part, its Builder sets the same call by part, and no row sends anything (docs/client-context-menus.md).

**Solo advisory settings**:
The two client-only solo settings, "Pre-fill traffic advisories" (True values or Left for the student) and "Live advisory check" (grade the student's advisory as they type): a default in Settings › Scenario defaults › Solo pacing and advisories and a session copy in the Session settings panel that never leaves the client and reseeds from the default on a room change or a scenario or recording load (docs/client-settings-and-menus.md). Not the load prompt's **Pre-fill**.

**Sound cue**:
A short sound the terminal plays for a live SAY or WRN entry (Settings › Terminal › Sounds): the SAY cue also covers RPO pilot-speech lines and stays silent only when the pilot voice speaks the line (voice on, volume above 0, the line `Voiced`), in a solo session a pilot line off the student's frequency plays none, and the same cue within 500 ms plays once (docs/client-settings-and-menus.md).

## Session access

**Training staff**:
A controller holding a VATUSA mentor (MTR), facility engineer (FE), training administrator (TA), air traffic manager (ATM) or deputy air traffic manager (DATM) role at their home facility; with instructor-rated controllers, they can run training sessions (docs/vatsim-auth.md).

## Controller AI

**Ask (controller AI)**:
A pilot's request to the ground controller that is still open, as the picture says it (`PilotAsk`, `AskKind`): to taxi out or to taxi in.

**Bar (controller AI)**:
A place on a taxi route where the aircraft stops until it is cleared on (`HoldBar`): a runway crossing, the departure runway or another hold short. Not the ASDE-X **Hold bar**.

**Borrowed stretch**:
A stretch of taxiway that belongs to another position while named runways depart, so that Ground asks for it before an aircraft taxis through (`borrowedStretches` in a facility file, `BorrowedStretch`): SFO's **West end** is one.

**Broken-off use**:
What a **Use to come** becomes when its aircraft turns away short of the threshold (`LastRunwayUse.IsBrokenOff`). It leaves no wake and is no traffic from the other end; only the crossing-runway rows still see the aircraft by it.

**Coded form**:
The text of an AI standby's reason as the command carries it after `STBY`, with airlines and types as codes (`traffic SWA on W`), beside its written and spoken words (`SaidReason`).

**Combined cab**:
An airport where nobody works Local, so Ground works the runway itself and there is no tower to transfer to (§2-1-17.a; `CabStaffing`).

**Commitment**:
How readily an AI position's plan revises what it has already set in motion, in named steps (Frozen, Firm, Flexible, Fluid); no step unlocks a revision 7110.65 lacks (docs/plans/controller-ai/13-plan-layer.md).

**Conditional taxi (controller AI)**:
A taxi AI Ground issues with the one aircraft in its way named: give way short of where the routes meet, or wait in place behind it (`TrafficCondition`, `Rules/ConditionalTaxi`).

**Conductor**:
The list of a position's rules in the order they run, which the core is to hold: Local's is there (`LocalConductor`), while `GroundBrain` still conducts in `Yaat.Sim` (docs/plans/controller-ai/15-shared-core.md).

**Coordination bus**:
The in-memory record of what AI positions have asked of and approved for each other, standing in for the interphone: AI Ground's requests for a runway crossing or a **Borrowed stretch** and AI Local's approvals (`AiCoordinationBus`, the host's shell over the **Crossing ledger** and the owner of the stretches' ledger). Unrelated to the STARS coordination channels of the RD lists.

**Core (controller AI)**:
`Yaat.ControllerAi`, the part of the controller AI that decides from the picture and answers with instructions, and references nothing of `Yaat.Sim` (docs/controller-ai/core.md).

**Desk**:
One controller's clock, frequency pacing and memory of each aircraft, with the numbering of what it says; it lasts as long as the position and its rules keep no state of their own (`Desk`).

**Developer**:
The person flagging an AI controller's decisions in watch mode or a coaching session; not "mentor" or "instructor", which are VATSIM roles.

**Episode (AI anomaly)**:
One problem of one AI position and subject in the anomaly log, from the second it opens until it closes; while it is open the same problem is not recorded again (`AiAnomalyLog`). Not a soak run's episode.

**Field frame**:
The flat plane a ground layout's places are given to the core in, as feet east and north of the airport reference point (`FieldPoint`, `FieldFrame`).

**Guard**:
A check that vetoes an AI command at the moment of issue against the live world (a takeoff, landing or line-up-and-wait gate, the runway crossing gate), using the same separation predicates as the plan.

**Host (controller AI)**:
Whatever runs the core: it fills the picture, words the instructions and carries them out. In this repo, `Yaat.Sim` (`ControllerAi/Host/`); not the **Host** of a sim-second.

**Instruction number**:
The number the core gives each instruction, from one counter shared by a run's positions and never set back; the host's outcome or report is matched by it (`InstructionNumbers`).

**Instruction report**:
The host's answer to one instruction number: accepted, carried, refused or dropped (`InstructionReport`).

**Landing gate**:
The check of whether an arrival may be cleared to land to a full stop now, giving every reason it may not and when each ends (`LandingGate`, docs/plans/controller-ai/14-tower-gates.md).

**Landing leader**:
Another aircraft that uses the runway in a judged arrival's direction, or may do so before it: a departure, another arrival or an aircraft in position (`LandingLeader`).

**Last runway use**:
What an aircraft last did as a departure on a runway (a takeoff, touch-and-go, stop-and-go, low approach or go-around), with its times; wake turbulence intervals behind it run from these. It may be a **Use to come** or a **Broken-off use**.

**Leader row**:
Another aircraft that is, was or will be a departure, or uses the runway from its other end, as the judged departure or arrival sees it (`LeaderRow`): its wake facts, its use from the other end and its spacing ahead.

**Leg (taxi route)**:
One stretch of a taxi route in the picture, ending at a place and a distance from the route's start, with the place it starts at, its length, the line it is driven along in the **Field frame** and the corner a curve cuts (`RouteLeg`).

**One-way flow**:
The direction an airport's taxi traffic keeps on a stretch while a runway is in use; driving it the other way costs AI Ground's first route choice extra (`againstTheFlow`, docs/facility-ops-knowledge.md). Not a **One-way lane**.

**Picture**:
The plain record of the traffic at one instant that the core decides from (`TrafficPicture`, `RunwayPicture` for one runway, `TakeoffQuestion` for one takeoff, `LandingQuestion` for one landing), filled by the host from world state; derived, never stored. In the plan-layer design it also holds arrival times, the departure queue, runway occupancy, ground flows and predicted conflicts.

**Place (controller AI)**:
What an aircraft is doing where it is, as the picture says it: parked, pushing, taxiing, holding short and so on (`Place`, `PlaceKind`).

**Plan record**:
The trace of an AI position's plan versions, steps, repairs and the runner-up it rejected, written beside the recording and never replayed.

**Reflex**:
An AI action outside the plan that runs first each tick on its own path (a safety go-around, a cancelled takeoff, a safety alert, a traffic advisory).

**Route conflict (controller AI)**:
Where a taxi route about to be issued meets another aircraft: a head-on, an occupied taxiway or a junction on the movement area reached at about the same time (`RouteConflictKind`, `Routes/RouteConflicts`).

**Route number**:
The name the picture gives the taxi route an aircraft is assigned, which may be another than the one it drives: kept while the route is, extensions included, 0 for none, and compared for equality only (`AircraftPicture.RouteNumber`, `RouteRows.NumberOf`).

**Route service**:
The host's search for taxi routes as the core asks it (`IRouteSearch`, `Host/RouteService`): it finds a route and puts it into words.

**Runway user**:
One aircraft's use of a runway as the core sees it (`RunwayUser`): what it is doing on or over it and where, from which the crossing gate decides.

**RunwaySchedule**:
The AI Local's plan: per runway, the arrival order and the departure, crossing and roll-out slots; brain memory, unlike `TowerPlan`, which is per-aircraft sim state.

**Shared words**:
The project that makes what controllers and pilots say, as a written and a spoken text, for yaat and other games alike (`Yaat.Phraseology`); built for the spellers, controllers' ground words, pilots' first call-ups, their clearance, release, taxi-in and closed-traffic requests, and their airborne check-ins, on-final, approach-assignment, re-call and say-again calls, position and altitude reports and follow and spacing calls, the rest planned (docs/plans/controller-ai/16-shared-words.md).

**Standby cause**:
Why the controller AI's core leaves a request waiting, as far as the crew is told (`StandbyCause`).

**Standing instruction**:
An instruction a core rule gave at the desk and that keeps the rule from acting for the aircraft again, until it is refused, dropped or cleared (`AircraftMemory.MarkStanding`).

**Student speech**:
What an AI position may issue: only what a student on it could say on the frequency or enter at the scope. An RPO shortcut, a forced verb or an instructor verb is refused by every AI command sink (`StudentSpeech`).

**Surface use**:
One aircraft's use of a runway's surface as a departure from that runway or an arrival to it sees it (`SurfaceUse`): what the takeoff and landing gates judge. The crossing gate's counterpart is the **Runway user**.

**Takeoff gate**:
The AI Tower's check of whether a departure may be cleared for takeoff now, giving every reason it may not and when each ends (docs/plans/controller-ai/14-tower-gates.md).

**Taxi choice**:
The core's answer to a taxi request: a route to issue, perhaps with a **Conditional taxi**'s condition, a standby, or a wait for a reserved alley (`TaxiChoice`).

**Ticket** (controller AI):
The number the route service gives a route it found, good only with the service that gave it, so within one tick, and never saved or given twice (`RouteInMind.Ticket`).

**Use to come**:
A **Last runway use** not yet made: a go-around or low approach that ended short of its landing threshold and flies on toward it (`LastRunwayUse.IsToCome`).

**Watch mode**:
A person watching the controller AI work a room in the client, reading each command's reason and flagging moments for feedback (docs/plans/controller-ai/09-live-attach.md).

**Why line**:
An AI controller's reason for a command, shown in the terminal as a dim indented line under it (terminal kind `Why`).

## Tooling

**Accurate mode**:
The `SttMode` that weighs several hypotheses (beam search over the n-best, 4 paths) against the room's callsigns, fixes and taxiways; a callsign it is not sure of is never staged ("Say again"). The default; a native without n-best support runs Fast (`SttMode`, docs/speech-recognition-pipeline.md).

**Airport list**:
`src/Yaat.Sim/Data/PrecomputeCache/airports.txt`, the airports the precompute cache covers: those a training scenario names as `primaryAirportId` or on an aircraft's `airportId` that have a vNAS ground map. The maintainer tool computes and checks them, and `--refresh-airports` rebuilds the list.

**Airports in flight**:
How many airports a precompute tool compute run works on at once, each holding its parsed layout (`--airports-in-flight`, default 4); `--parallel` caps the stands planned at once across all of them.

**Algorithm hash**:
The part of a precompute cache key that names the code that produced an entry: a hash of the source files that feed the computation, generated at build time (`PrecomputeSourceHashes`). The layout and push-target halves have separate hashes, so a change to the push-target planner alone, or to an airport's sidecars, invalidates only push targets; the tug planner's `Tug*.cs` files are in the push set alone.

**Area**:
A part of YAAT with its own doc, `docs/architecture/<area>.md`, holding its task rows, footguns and test locations; the Areas table of `docs/architecture.md` lists them.

**At-risk tests**:
The tests outside a sim-behaviour brief's file list that pin the behaviour it changes; the brief names each with a ruling (update the expectation, keep it green unedited, or stop and report), as the `yaat-nextup` profile's Brief shape says.

**Automation mode**:
The client's mode for being driven by an agent without disturbing the user, on when `YAAT_AUTOMATION=1` (`AutomationMode.IsEnabled`, `AutomationGate.SuppressActivation`).

Every window the client builds shows never-activated and stays in its Normal state; dialogs and message boxes open non-modal through `DialogPresenter` (message boxes through `MessageBoxPresenter`) with their owner disabled, popups draw inside their window, the client never activates itself or sets `Topmost`, and the global push-to-talk key hook and Discord Rich Presence are off (yaat-server `docs/client-driver-mcp.md`).

**Backstop**:
The gate's last-resort kill at five times the ceiling in wall time (`gate: BACKSTOP`); with a low "machine free" figure the machine was busy, and the run is re-run once alone.

**Bailout taxiway** (SFO):
A short taxiway stub beside a departure runway's threshold (F2 off 28L, C2 off 28R) that a departure already lined up is taxied off by when it will not make the gap ahead of an arrival, in place of a go-around (`docs/plans/controller-ai/coaching/sfo-local-video-lessons.md` T12, K9).

**Bench clip**:
One of the short committed synthetic clips (16 kHz mono PCM16, with the words it says) every benchmark row transcribes, so rows compare on the same audio (`src/Yaat.Client/Speech/BenchClips/`, docs/speech-recognition-pipeline.md).

**Benchmark row**:
One model in one mode on one device, measured over the bench clips: load time, latency percentiles and memory, or the one line saying why it has none (`SttBenchJob` in, `SttBenchResult` out, docs/speech-recognition-pipeline.md).

**Benchmark run**:
One whole sweep of benchmark rows: each downloaded model in each mode on each device, run one child process at a time and shown in the Speech Benchmark window (`SttBenchService.RunAsync`; its result is the last run, docs/speech-recognition-pipeline.md). Not a **Benchmark row**, which is one measurement of the sweep.

**Class key**:
What groups the scenario sweep's findings across scenarios: the finding's source (load failure, refused preset, log error and so on) plus what one defect shares, such as its kind or its message with the scenario's names masked (`SweepFinding.ClassKey`, yaat-server).

**Cloaked window**:
A window the client has hidden from the desktop with a DWM cloak (`DWMWA_CLOAK`) while it keeps rendering, so window capture still records it; an automation-mode client cloaks every window before its first show when `YAAT_CLOAK=1` (`launch_yaat` `cloaked`), and the app tool `set_cloaked` toggles it on a running client (yaat-server `docs/client-driver-mcp.md`).

**Coaching session**:
A live session in which the owner trains Claude as a solo student: Claude works a position in an automation-mode client, scans the traffic about every 10 sim seconds, and before each instruction pauses and explains its picture and the instruction it would give, which it sends only after the owner rules. The `atc-coaching` skill runs it; its logs and lessons live in `docs/plans/controller-ai/coaching/`.

**Collection weight**:
A Sim test collection's measured seconds in `tests/Yaat.Sim.Tests/collection-weights.json`, keyed by the class full name for a default collection and by the name for a `[Collection]` one; `CollectionWeightOrderer` starts collections heaviest first, and a collection missing from the table weighs 0 and runs last.

**Corpus WER**:
The word error rate of the STT stage alone over a set of real recordings, pooled over every reference word (total substitutions, deletions and insertions divided by total reference words), not averaged per clip (`--corpus-wer`, docs/speech-recognition-pipeline.md).

**Crossover** (SFO):
A taxiway between the closely spaced parallels 28R and 28L (Q, T, D, K, E, L) whose length between the two runways' hold bars decides how many exiting arrivals can hold short of the far runway clear of the near one (`docs/plans/sfo-local-technique-tests.md`; sidecar `exitCapacity`).
_Avoid_: crossover alone where the IAS/Mach crossover could be meant

**Departure corridor** (SFO):
The airspace from the approach ends of runways 1 clockwise to abeam Fullers Point (Point San Bruno), overhead SFO included, that Local keeps clear of VFR transitions while launching runway 28 departures (SFO ATCT SOP 4-7.b; `sfo-local-video-lessons.md` K20).

**Design-group entry**:
One push-target set per stand per airplane design group (ADG I-VI), planned with the group's envelope; an aircraft reads the entry for its own group.

**Design-group envelope**:
A synthetic footprint (`ADG-I` to `ADG-VI`) for one airplane design group: the greatest length, wingspan (capped at the group's ceiling), wheelbase and main gear width over the group's fixed-wing FAA records, each taken separately (`DesignGroupEnvelopes`).

**Discovery file**:
`%TEMP%/yaat-automation/<pid>.json`, written by the pipe host on start and deleted on exit, naming the pid, pipe name, process name, start time and protocol version, so a driver finds every running client's pipe; files whose process is gone, or whose pid now runs another program, are swept on start.

**Evergreen test**:
A recording test that pins behaviour which must keep holding on today's airport (a regression test for a sim, pathfinder or parser fix). It runs on today's layout (`TestData/<id>.geojson`) through `RecordingGroundData.Evergreen(why)` and is maintained as the layout changes; when a parser change renumbers nodes, its fixture's recorded `#id` TAXI commands and snapshot routes are remapped to today's ids.

**Fast mode**:
The `SttMode` that decodes greedily and takes the best guess only, at the lowest latency (`SttMode`, docs/speech-recognition-pipeline.md).

**Feature marker**:
`branch: feat/<name>` on a `docs/plans/MAIN.md` line; every item under that line lands on the `feat/<name>` branch (in yaat and yaat-server) instead of `main` (user-level `nextup`, §3 "Feature branches").

**Feature PR**:
The draft pull request from a marker's `feat/<name>` into `main`, one per repo, opened with the marker; CI runs on each push to it, and `/ship` Phase 2F merges it with `--rebase` once every line under the marker is done.

**File map**:
The `## File map` section that ends a subsystem doc: one entry per file the doc owns, as a fenced tree or a file table; the place a new, moved or removed file is recorded (`docs/README.md` lists the docs, with the file-map docs for files no subsystem doc owns at the end of its Subsystem docs list).

**Flush**:
Crossing every arrival held short of a runway at once, in a burst of crossing clearances, when each will be past the far hold marking before the next arrival crosses that runway's threshold (`sfo-local-video-lessons.md` T11).

**Gate**:
`tools/gate.ps1`, the gate wrapper: runs one build or test command with its whole output in a log under `.tmp/`, the tail on screen and the command's own exit status, and kills it (exit 124) when it stalls, passes its ceiling on the load-adjusted clock, or reaches the backstop.

It hands every call to the installed `gate.exe`, and on a machine without one runs the command directly; it is called as `pwsh tools/gate.ps1 -Log <log> -TimeoutSeconds <seconds> -Slot heavy|light -- <command...>` from PowerShell or Bash.

**Gate area**:
The Airport Editor's name for one sidecar `parkingAreas` entry, edited in the Properties panel's Gate area section (airlines, `maxAdg` size and stands) and written by Write sidecar (`AirportEditorGateAreaPanel`, `GateAreaRules`).

**Golden (menu golden)**:
A committed text snapshot of an aircraft right-click menu for one view and one situation fixture (`tests/Yaat.Client.UI.Tests/Goldens/menu/{scope,ground,list}/<fixture>.txt`, written by `MenuTreeSnapshot`); `MenuGoldenTests` fails when a menu differs from its golden (the test process pins the magnetic evaluation day to the one the goldens were rendered on, so bearings do not follow the run date), and `YAAT_MENU_GOLDEN_REGENERATE=1` rewrites them.

**Heavy slot**:
One of the `(logical processors - 1) / 4` slots (`heavy` in `%LOCALAPPDATA%\gate\slot-counts.json` overrides the count, live) for a gate whose command keeps many threads busy: a build, a `dotnet test` or `dotnet run` that builds first, `test-all.ps1` (which gates itself). Every yaat gate call is heavy.

**Horizon (scenario sweep)**:
The sim-seconds the scenario sweep runs one scenario: its last scheduled event plus a tail, held between a floor (higher for a scenario with a generator) and a cap; a scenario whose schedule passes the cap is marked capped (`SweepHorizon`, yaat-server).

**Injected file picker**:
The file picker an automation-mode client uses in place of the native dialog (`InjectedFilePickerService`, built by `FilePickerFactory`): each open or save call takes the oldest answer an agent queued with `queue_file_pick` (a path or a cancel), and fails at once on an empty queue, so no dialog ever opens (yaat-server `docs/client-driver-mcp.md`).
_Avoid_: file dialog (none opens)

**Launch, load, cross, clear**:
The tower transmission priority the SFO Local video teaches: takeoff clearances first, then line up and wait, then runway crossings, then landing clearances (`sfo-local-video-lessons.md` T6).

**Layout set**:
The source files whose hash is a precompute key's layout algorithm hash: `Data/Airport` minus `Precompute/`, the `Tug*.cs` planner files and a few pathfinder/navigator helpers, plus a few files outside it (`PrecomputeLayoutSource` in `Yaat.Sim.csproj`).

**Light slot**:
One of the `(logical processors - 1) / 2` slots (`light` in `%LOCALAPPDATA%\gate\slot-counts.json` overrides the count, live) for a gate whose command keeps one or two threads busy: a `dotnet test --no-build` filtered to one class, a small script.

**Live check**:
The re-fly and sweep of a cached push target when an aircraft's Push Back To menu opens: the stored moves are flown again with the aircraft's own outline and turn radius and swept against the parked or held aircraft about it (`PushTargetLiveCheck.Check`). The verdict is Clear, Blocked (by a named neighbour) or Unflyable.

**Load-adjusted clock**:
The clock a gate's ceiling (the `-TimeoutSeconds` of `tools/gate.ps1`) counts on: every few seconds it advances by the share of the machine other work left free, so it keeps wall time on an idle machine and slows while other agents load it.

**LPT**:
Longest-processing-time-first, the greedy schedule that hands the heaviest remaining job to the next free worker; `tools/analyze-test-schedule.py` simulates it over a TRX, and `CollectionWeightOrderer` makes the real run follow it.

**Native set**:
The sherpa-onnx native libraries a process loads, CPU or CUDA (`SherpaNativeLoader.LoadedSet`); a process loads one set, so a CPU and a GPU benchmark row run in separate processes, and the figures in `stt-reference.json` name the CI-built native commit they were measured on (docs/speech-recognition-pipeline.md).

**Never-activated window**:
A window shown with `ShowActivated = false` that the client never activates afterwards, so it opens behind the user's foreground window without taking focus; automation mode shows every window this way.

**Node id**:
The pipe host's stable id for a window, popup or element, issued by its `NodeRegistry` and kept for as long as the element lives, so a driver can name the same element across calls.

**Offline check / online check**:
The precompute tool's `--check`. Offline, it compares each listed airport's committed entry key with the build-time source hashes, the sidecar hash and the layout format version; online (`--check --online`), it also compares the GeoJSON MD5 and NavData serial with what vNAS serves now. A missing or stale entry is a warning, never a failure.

**Ouroboros** (controller-voice ouroboros):
The speech sandbox's self-test (`--atc-ouroboros`): it synthesises controller transmissions from templates with a TTS voice, runs them through speech recognition and the phraseology mapper, and scores each case against the template's expected command (`tools/Yaat.SpeechSandbox/Corpus/atc-ouroboros-baseline.json`).

**Ouroboros**:
A synthetic round trip through the speech pipeline: a known canonical command is rendered to speech with Piper, fed through speech recognition and the rule mapper, and the recovered canonical is compared with the one it started from. `--ouroboros` speaks pilot readbacks; `--atc-ouroboros` speaks controller transmissions across every phraseology rule family and diffs each family's pass rate against a committed baseline (`tools/Yaat.SpeechSandbox`, docs/speech-recognition-pipeline.md).

**Pause trigger**:
An event that makes an automation-mode client pause its room's sim on its own, armed with the app tool `arm_pause_triggers` (`PauseTriggerMonitor`): a pilot's call or report (not a readback), a warning or a new conflict, a new aircraft, a taxiing aircraft stopping for 5 sim seconds, or an optional heartbeat. A coaching session's safety net between scans; each firing is logged for `get_pause_events`.

**Pipe host**:
The client's in-process automation endpoint (`src/Yaat.Client/Automation/AutomationHost.cs`), started on Windows in automation mode: a named pipe `yaat-automation-<pid>` open to the current user only, speaking line-delimited JSON requests `{id, method, params}` and answering a result or a coded error with a recovery hint; derived from Zafiro.Avalonia.Mcp (yaat-server `docs/client-driver-mcp.md`).

**Precompute cache**:
Per-airport results computed offline from static inputs and shipped with YAAT (`src/Yaat.Sim/Data/PrecomputeCache/{FAA}.json.br`): the parsed ground layout and the per-stand push targets. An entry is used only when its key matches the current inputs; otherwise the reader plans the result live (the client's Push back to… submenu does).

**Push long**:
A pushback that ends farther than the aircraft's own lead-in line, typically across an alley to the far spot or deeper along the taxiway, so it leaves room for an arrival turning into a neighbouring gate (`docs/plans/controller-ai/coaching/sfo-video-lessons.md` G8).

**Push plan store**:
`PushPlanStore`, the plan of each push-back stand a parked jet or turboprop sits on (`PushTargetEntry` for the stand and its design group), made off the tick and read by AI Ground's push rule. A server room owns one for every engine it builds; a scenario load's prepare and a reload fill it, a spawn adds to it only while AI Ground is active, and a stand it lacks is planned on the tick.

**Push set**:
The source files whose hash is a precompute key's push-target algorithm hash: all of `Data/Airport` except `Precompute/`, so the tug planner included, plus the push-target `Precompute/` types and a few files outside it (`PrecomputePushTargetSource`); it moves whenever the layout hash does.

**Push-target seed**:
The shipped precompute entry for an aircraft's stand and design group (`PushTargetSeed`), which first fills the Push back to… submenu, every target the aircraft flies and none yet checked against the aircraft about, before the client's own live plan lands and replaces it in place; a stand with no current entry, and any held aircraft, show `Computing targets…` instead.

**Quick look**:
A STARS function that shows another position's tracks with full data blocks without a handoff; SFO Local quick-looks the NCT final sectors because arrivals are never handed off to the tower (SFO ATCT SOP 4-4.b.ii; `sfo-local-video-lessons.md` K18).

**RTF** (real-time factor):
A TTS model's synthesis time divided by the duration of the audio it produced; below 1.0 it synthesises faster than the audio plays (`--tts-bench`, docs/speech-recognition-pipeline.md).

**Scenario sweep**:
A headless run of training scenarios, each in a room of its own with nobody controlling, that returns every load, spawn and preset failure as a finding (yaat-server `src/Yaat.Server/Sweep/`).

**Screen** (TTS benchmark):
The cheap first phase of `--tts-bench`: 3 readback lines, 1 voice, at 8, 4 and 2 threads, each count a cold load in its own process. A count passes at p90 first audio of 1.5 s or less and median RTF under 1.0; a model that passes or is marginal goes on to the full run (docs/speech-recognition-pipeline.md).

**Self-gating** (of `tools/test-all.ps1`):
A bare run that is not already inside a gate re-invokes itself once under one heavy `tools/gate.ps1` run (900 s, 2700 s with `-Full`), so the builds, the test suites and the stall watchdog route to the builder as one run; a run inside a gate runs directly. Callers never wrap it in the gate themselves.

**Session owner**:
The process whose pid and creation time key a client-driver session: the MCP front the driver runs under (`YAAT_DRIVER_SESSION_OWNER`, set by `launch.ps1`), or the driver itself when run unfronted (`smoke.ps1`, `live-check.ps1`). The driver refuses to start when the front is gone.

**Session record**:
The per-session JSON file `%LOCALAPPDATA%/yaat/client-driver-mcp/sessions/<ownerPid>-<ownerTicks>.json` listing the apps the session launched (pid, creation time, image, appDataDir), written by atomic replace under a named mutex; `launch_yaat` adds the client and `stop_process` removes it.

**Shard**:
One of the processes `tools/test-all.ps1` splits a test project into, a suite of its own that runs the classes matching its prefixes in `tools/test-shards.json`; the last shard of a project runs every other class.

**Slot**:
A place machine-wide a gate must hold to run, of the kind its `-Slot` names, from one of two pools that never wait on each other: heavy slots and light slots. A gate that finds every slot of its kind held logs `gate: waiting for a heavy slot` (or `... light slot`) and waits; a gate inside another gate takes none and uses its parent's.

**Spawn origin**:
What the scenario editor's spawn planner treats as one source of aircraft when it spaces spawn times: the departure airport for a ground start, the fix for an airborne start, and the destination runway for On Final starts. Two aircraft of one origin never spawn closer than the minimum separation, which also keeps clear of aircraft the run does not schedule (their delays never change) (`SpawnSchedule.OriginKey`).

**Spawn plan**:
Every input of the scenario editor's spawn planner (filter, mode, band rows or workload settings and control points, planning length, working time, minimum gap, seed, order, remedy) saved as one versioned plan file, `"version": 1` (`SpawnPlan`, `SpawnPlanFile`); a plan from another version is refused and an airport the scenario lacks matches nothing.

**Speech telemetry**:
Push-to-talk samples (audio, per-stage transcripts, scenario context) that opted-in users' clients upload to the official yaat-server, which stores them for developers to pull with `tools/speech_telemetry.py` (docs/speech-recognition-pipeline.md).

**Stall**:
A gate run whose log has not grown and whose processes (with any MSBuild or compiler server started during the run) have used no CPU for 120 s (`-StallSeconds`); the gate kills it as hung (`gate: STALLED`).

**Stall watchdog**:
`tools/TestAllWatchdog.ps1`, run by `tools/test-all.ps1`: a test host whose tree (itself plus its descendants) has shown no CPU, descendant change or held thread for 90 s, ahead of the gate's 120 s stall kill, is named, dumped with `dotnet-dump` into `.tmp/dumps/` and killed, and the run fails (`test-all: STALLED <name> pid <pid> in suite <suite>: no CPU for 90 s`).

**Stay-put target**:
A push target planned from a held pose that ends within 10 ft and 10° of that pose (`PushTargetPlanner.StayPutDistanceFt`, `StayPutHeadingDeg`), such as a push to the spot the aircraft sits on; it would leave the aircraft where it is, so the held plan drops it.

**SttOnly rule**:
A phraseology rule the speech mapper matches but `PhraseologyVerbalizer` never speaks: it covers how speech recognition writes a phrase (a misheard or split word), not how a pilot says it.

**Task Index**:
The task rows of the area docs (`docs/architecture/<area>.md`), in yaat and in yaat-server: each maps a kind of change to the files to read for it, in order; the first stop before searching source.

**Version-pinned test**:
A recording test that pins behaviour which only makes sense on the airport as recorded (a restored mid-taxi route, recorded node ids). It runs on the archive's bundled layout through `RecordingGroundData.VersionPinned(archivePath, why)`, and its fixture's ids are never remapped.

**WER** (word error rate):
The edits (substituted, deleted and inserted words) a transcript needs to match its reference, divided by the reference's word count, after both pass through `WerTextNormalizer` (`WerScorer`).

**Workload curve**:
Control points, workload percent over scenario time, that the scenario editor's spawn planner turns into spawn times: a busier stretch spawns closer together, within the interval limits the author sets (`WorkloadCurve`, `SpawnSchedule.WalkSlots` and `FillSlots`).

**West end** (SFO):
The taxiways round the approach ends of San Francisco's runways 10, west of the far ends of the 28s, by which an aircraft gets between the north field and the rest without crossing a runway (an arrival off 28L to the left reaches a north-side stand by B, Z and C). The SOP's West End is taxiway Z from C to Z2: Local owns it when landing the 10s, departing the 28s or when given, and Ground requests it by count ("once around the west end") (SFO ATCT SOP 3-1.a.vi; `sfo-video-lessons.md` S10).

## Bug report privacy

**Identity ledger**:
The room's append-only record of everyone ever bound to it (creator, hub members, CRC controllers, pulled RPOs, Tower Cab viewers), keyed by CID and holding every set of initials and every name each was seen with; kept after they leave and across a restart, and the source of the participant list (`RoomIdentityLedger`, yaat-server).

**Participant list**:
The `LogParticipant` list, one per person in the identity ledger's first-seen order, that every artifact of a bug report bundle is pseudonymised with, so a person has one pseudonym in the server log, the recording and the client logs; the client builds a local one only when the server's is unavailable (`SessionLogAnonymizer.BuildParticipants`).

**Pseudonym**:
The stand-in for a person in a bug report bundle, `A0`, `A1`, … by the person's index in the participant list (`SessionLogAnonymizer.Pseudonym`); a person the list does not hold becomes `??`, never a pseudonym-shaped guess.

**Server name**:
The deployment name a server stamps into the recordings it exports (`Yaat:ServerName`, e.g. `yaat1.leftos.dev`), so a bug report bundle says whose server log to read; not the **Host** above, which is the simulation host.

## Weather

**Layer 0**:
The lowest wind layer of a weather profile; see **Surface wind layer**.

**Smoothed wind**:
The wind vector averaged over the present second and the six before it, which the crab on final and in the landing is computed from (`FlightPhysics.SmoothedWindCorrectionAngleDeg`, docs/weather-and-wind.md).

**Station core**:
The circle round a reporting station, under **station surface winds**, inside which its wind alone is flown: the smaller of 3 NM and a third of the distance to its nearest other station.

**Station surface winds**:
Each reporting airport's own METAR wind, flown near that airport and blended by distance in between (`SurfaceWindField`), in weather marked `stationSurfaceWinds`, which live weather alone sets.

**Surface wind layer**:
A weather profile's lowest wind layer (layer 0): the wind the runway in use, the reported METAR, approach speeds and the ground read. Under **station surface winds** those read the stations, and it counts only where no station serves. Live weather builds it at 0 ft by averaging METARs.
_Avoid_: ground wind

**Wind frame mark**:
The `windDirectionsAreTrue` property of weather JSON: its wind directions are true. Weather without it holds magnetic numbers and is flown as they stand.
_Avoid_: true-wind flag, wind version

**Wind grid**:
A GFS forecast subset (UGRD, VGRD and TMP on isobaric levels over a lat/lon box) that live weather flies above its surface wind layer. It is named by the SHA-256 of its raw GRIB2 bytes (`WeatherProfile.WindGridHash`), so the weather text, a snapshot and a recording all refer to the same grid by that hash, and the bytes live once in `WindGridRegistry` and in the recording archive.
_Avoid_: GFS layer, forecast layer

**Wind grid pin**:
A hold on a registered wind grid that keeps `WindGridRegistry` from evicting it (the registry keeps at most eight unpinned grids). A Sim-hosted scenario, a loaded recording, a replay and a server room (its weather, tape, snapshots and pending upload) each own their pins, and releasing the last pin on a grid makes it evictable again.
_Avoid_: lock, resource pin (that holds a room's airport layouts and ARTCC configs)

## Facility data

**ARTCC config**:
One ARTCC's whole vNAS configuration (facility tree, positions, airports, maps) as data-api serves it at `/api/artccs/{ID}`, held on disk at `cache/artcc/{ID}.json` under `YaatPaths` and read by `ArtccConfigSource` and `ArtccAirportResolver`; not the `Data/ARTCCs/{ARTCC}/` sidecar folder.

**Beacon code bank**:
A run of discrete beacon codes a facility's config sets aside for its flights: a center's ERAM banks are Internal or External with a priority, a TRACON's STARS banks are for IFR, VFR or any flight.
_Avoid_: beacon pool (the pool is the session's allocator, which draws from the banks)

**Child STARS facility** (of a facility):
A descendant facility in the ARTCC config tree that has a facility-level STARS configuration or a position with one (in ZOA, NCT's tower facilities such as OAK and SFO); a STARS conflict alert owned by a facility is also shown to its child STARS facilities (`ArtccConfigResolver.StarsViewingFacilities`).

**Facility word**:
`TWR`, `GND`, `DEP`, `APP` or `CTR` as the target of `CT` or `MON`: it names a kind of position, and `FacilityWordResolver` picks the one that works the aircraft's airport. A **radio name** ("Oakland Tower") is the spoken name a vNAS position carries, also accepted as a target.

**ILS/DME**:
The DME paired with an ILS localizer; `CifpParser` parses it (type `ILS/DME`) but `LoadCifpNavaids` never makes it a fix or any lookup.

**Navaid capability**:
What a loaded CIFP navaid gives, read from its ARINC 424 class field into `NavaidCapabilities`: Radial (VOR, VOR/DME, VORTAC, TACAN), Distance (VOR/DME, VORTAC, TACAN, DME) and Bearing (an NDB). A typed command that needs one a navaid lacks is refused; a fix that is not a loaded navaid is never refused.

**Position id**:
A vNAS position's own id inside its facility's config, the one a scenario stores for a controller position; a position is identified by ARTCC, facility and position id together, never by callsign (one callsign can sit under two facilities).

**Sidecar**:
A JSON file under `src/Yaat.Sim/Data/ARTCCs/{ARTCC}/` that adds facility rules beside what the vNAS data supplies; the airport sidecar (`Airports/{airport}.json`) carries per-airport ground-routing overrides ([`ARTCC_CUSTOMIZATION.md`](../ARTCC_CUSTOMIZATION.md)).

**Sidecar checkout**:
The clone (or worktree) of the yaat repository the Airport Editor's Write sidecar writes airport sidecars into (the Scenario Editor does not use it), chosen per machine in Settings › Ground and never carried in a settings bundle; `YaatCheckout.Validate` accepts a folder holding `yaat.slnx` and `src/Yaat.Sim/Data/ARTCCs` with an ARTCC folder in it, with or without `.git`.

**Standalone DME**:
A DME station with no VOR (CIFP type `DME`): it loads as a named fix and gives distance but no radials, so it is never a radial navaid or an FRD anchor, and a typed radial off it is refused.

**Tower-cab videomap**:
The vNAS GeoJSON map CRC Tower Cab draws over the satellite image, named by the facility's `towerCabConfiguration.videoMapId`; `TowerCabVideoMap.Read` keeps its two-point line segments (painted hold-short bars), and `LayoutInputs.VideoMap` carries them to the layout build (null = none).
_Avoid_: video map (the radar's facility video maps are a different thing)

**Wind form** and **preference form** (of `runwaySelection`):
The two ways a facility's file picks its runway configuration: by the wind's alignment (with a calm-wind configuration and partner couplings), or by the SOP's order of preference within wind limits (docs/facility-ops-knowledge.md).

## Scenario authoring

**Auto-merged**:
A difference only one side made, which the merge takes by itself.

**Base version**:
The text both sides of a merge started from; none in a two-way merge.

**Clash**:
A difference both sides made, which the author must choose.

**Compare**:
Opening the merge window over two scenarios: the import clash's Compare… (the file against the scenario holding its id) or Compare with… (any two scenarios of the ARTCC, mine a working copy). Two-way unless mine is compared with its own server scenario; Apply writes mine, and over an id only the server holds it makes that scenario's working copy.

**Cumulative difficulty tier**:
A Scenario Metrics hourly-rate tier that rolls the lower levels in: Easy counts the Easy aircraft, Medium the Easy and Medium ones, Hard all three (`ScenarioMetrics`); a custom level is reported alone and a blank one is in no tier.

**Merged view**:
A working copy and its scenario sidecar's YAAT-only parts as one scenario, which the Scenario Editor opens and edits, the sidecar being the local one beside the working copy (`ScenarioSidecarFiles.Read`, `ScenarioEditSession.Open`); a save splits it back into the two files. With sidecar writing off (`ScenarioSidecarOff`) the view is the copy alone.

**Move** (of YAAT-only parts):
A save's step of taking the YAAT-only kinds out of the merged view into the scenario sidecar, leaving the rest in the working copy (`ScenarioSidecarSplit.Split`); a save that moves parts out of the copy takes one backup even with backups at 0.

**N-number store**:
The SQLite file of the registered aircraft the N-number finder searches (`NNumberStore`, `registry/nnumber.sqlite` under the app data folder): built from the FAA registry files to a `.tmp` file and moved into place, so every open store is disposed before a rebuild; `Near` answers as `NNumberIndex.Near` does.

**NAIPPlus**:
The USGS National Map aerial imagery service the Airport Editor draws under a map, fetched as Web Mercator tiles and credited to the USGS.

**Notes sheet**:
A scenario summary sheet (CSV or TSV with CALLSIGN and NOTES columns, optionally TYPE and SPAWN DELAY as checks) the Scenario Editor's Aircraft tab reads with Import notes… into the aircraft's RPO notes (`NotesSheet.Parse`), one undo step.

**Path ratio**:
A published route's expanded length (departure airport, every fix, arrival airport, great-circle legs summed) divided by the airport-to-airport great circle; `NavdataRouteSource` ranks by it and drops routes above 1.25 (or beyond the great circle plus 50 NM on a short hop), a judgement call and not an FAA limit (`PublishedRouteInfo.Ratio`).

**Preferred route**:
A route the FAA publishes for an origin and destination pair in its preferred IFR routes file (PFR, in the NASR 28-day subscription), of a type such as high, low or tower en route (TEC); `PreferredRouteSource` offers it with the FAA's notes in `FoundRoute.Preferred` (`PreferredRouteInfo`). Not the same as a published SID and STAR pairing (`PublishedRouteInfo`).

**Procedure fixup**:
The Scenario Editor's one reviewable list of out-of-date SIDs and STARs in a scenario's routes, nav paths, JARR/ARR/STAR/JSTAR presets and ADD spawn triggers (`ProcedureFixup.Analyze`), each judged at the filed airport (a SID at the departure, a STAR at the destination, current cycle plus ARTCC fragments). A row is AUTO (a rename, selected), SUGGEST (a transition change, unselected), LIST (read-only, the author acts) or REFUSE (never rewritten); nothing changes until the selected rows are applied (`ProcedureFixup.Apply`; `AnalyzeArtcc` and `ApplyArtcc` do both across an ARTCC's working copies, leaving a copy open in the editor to the editor). Not the same as the validator's procedure findings, which cover nav paths only.

**Registered near**:
How the N-number finder places an aircraft: the distance from the airport to the centroid of its owner's ZIP code, since the registry holds no aircraft position.

**Route history**:
The routes, aircraft types and airline prefixes yaat-server has seen in live SWIM flight plans, kept in a rolling window of per-day buckets (`RouteHistoryIndex`) and offered by `RouteHistorySource`; a full callsign is never kept, only a three-letter airline prefix.

**Route library**:
The per-user folder of named routes the author composed (`RouteLibrary`: one `{guid}.json` per `SavedRoute` under `YaatPaths` `routes/`), each tagged with its ARTCC and holding geometry only; not a route source, which finds real-world routes between two airports.

**Route source**:
One provider of candidate routes for a departure and destination pair (an `IRouteSource`, such as the csko source), whose routes `RouteFinder` merges, checks against navdata and orders; a source that fails is reported beside the others' routes, never fatal.

**RPO sheet**:
The Excel workbook an RPO reads during a session: a Summary sheet, then one sheet per chosen scenario with arrivals on the left and departures on the right (`RpoSheet` builds the rows from working copies, `RpoSheetWriter` writes the .xlsx).

**Satellite window**:
A window the Scenario Editor's Tools menu opens over the open copy (the spawn planner and the route composer): modeless and owned by the editor, one at a time, refreshed after each edit made in the editor, and closed with the copy or the editor (`ScenarioEditorWindow.Satellites.cs`, `ScenarioEditorViewModel.Satellites.cs`).

**Server changed**:
The marker (`ScenarioBadge.ServerChanged`) on a working copy whose origin server scenario has a newer version in the server mirror than the one the copy started from; the copy itself is never touched. Not the same as Modified (the copy's own content differs from its base) or Gone from server (the server no longer lists the origin).

**Server mirror**:
The on-disk copy of an ARTCC's scenarios exactly as vNAS last served them (`scenarios/{ARTCC}/server/{id}.json` under `YaatPaths`), rewritten by a download of the Scenario Editor.

**Snap target**:
A point on an airport map the editor's cursor can snap to (a `SnapTargetKind`: parking, spot, helipad, runway vertex or taxiway vertex) within `SnapOptions.ThresholdFt` feet; the vertex being dragged is never one.

**Stamp** (of a file):
The lower-case hex SHA-256 of a file's decoded text, or `absent` when there is no file (`ScenarioFileStamp`); a writer takes the stamp its caller last read or wrote and refuses with `ChangedOnDisk` when the file no longer has it (`LocalScenarioStore.TrySaveWorkingCopy`, `ScenarioSidecarWriter.Write`). Not a speed stamp.

**Stamp profile**:
A saved set of aircraft fields a route stamp writes onto scenario aircraft beside the route (flight plan, starting conditions, presets, auto-track, STAR aliases and random-value pools), one JSON file per profile under `stamp-profiles/` in the YAAT data folder (`StampProfile`, `StampProfileStore`); its preset text may hold stamp tokens such as `{CS}` (`StampTokens`).

**Tile cache**:
The Airport Editor's store of USGS imagery tiles (`UsgsImageryTileCache`): a disk copy per tile under `cache/imagery/usgs-naipplus/` and a memory cache of the tiles in view.

**Two-way merge**:
A merge with no base version, where every difference is chosen.

**Working copy**:
A locally edited scenario (`scenarios/{ARTCC}/local/{id}.json` with an `{id}.meta.json` sidecar (the store's per-copy record, not the scenario sidecar) and, for a server-origin copy, an `{id}.base` file holding the server text it started from), kept apart from the server mirror and never deleted or overwritten by a download.

**YAAT-only kind**:
A kind of scenario part the vNAS format has no place for, which YAAT keeps in the scenario sidecar and folds into the scenario JSON at a fresh load and when the Scenario Editor opens a copy (`ScenarioSidecarMerge.Merge`): `vfrArrivalGenerators`, `overflightGenerators`, `liveSession`, `aircraftGeneratorsEnabled` and an aircraft's `yaatTaxiSeconds` and `yaatRpoNote`. An ATCTrainer-compatible export drops them.

## Soak testing

**Alley gridlock** (ground throughput):
A **Circle of waits** (ground throughput) with a member standing where its push ended, as when an arrival and a departure just pushed into its ramp alley wait for each other (`WaitCircleKind.Alley`).

**Baseline (soak)**:
A run of a scenario with no known pathology, whose findings are each checked to measure the detectors' false-positive rate.

**Circle of waits** (ground throughput):
Aircraft standing at a run's last sample, each stopped, or waiting with its push on its stand for another aircraft, 120 s or more, that wait for each other in a circle, through the sim's ground waits or AI Ground's (`GroundStandstill.Circles`).
_Avoid_: **Gridlock** (the soak detector's cycle of yield targets alone)

**Clean run** (ground throughput):
A run with no tick exception, script failure, HardFailure or Progress finding, and no `WARP`, `WARPG`, `DEL`, `BREAK` or push sent by anyone but the controller AI or the soak runner (`GroundThroughputCleanRun`).
_Avoid_: Verdict (the soak's pass or fail)

**False-positive rate**:
Detector findings that report no sim or AI defect, divided by all HardFailure and Progress findings.

**Finding**:
One problem a soak detector reports: a condition with its first and last sim-time, however many sim-seconds it persisted.
_Avoid_: anomaly (the controller AI's own ledger entry, which a detector may turn into a finding)

**Gate delay** (ground throughput):
The seconds a departure spends on its stand, from the first second it is seen there until it leaves.

**Gate-in**:
An arrival that has touched down and reached a stand, one removed by auto-delete as it parks included.

**Gridlock**:
Aircraft on the ground each yielding to the next in a closed cycle, all stopped, for long enough that the soak harness reports it.

**Orphaned flight**:
An airborne aircraft holding its altitude, heading and speed while it flies ever farther from the last fix of its route (or, with an empty route and an assigned heading, its flight-plan destination), so nothing is going to bring it anywhere.

**Positive control**:
A run or test with a known real pathology, which a detector must report to show it can fire.

**Stuck at the end** (ground throughput):
An aircraft whose stop still open at a run's last sample is 900 s or longer (`GroundStandstill.StuckAtEndSeconds`).

**Verdict**:
A soak run's pass or fail: fail on a tick exception, a script line that threw, or a finding whose tier reaches `--fail-on`.

## Flight strips

**Auto-sorted rack**:
A rack flagged by `RACKSORT` so its strips stay in order: tail registrations, then airline callsigns, each A to Z top-down, keyless strips at the bottom, separators fixed in place and splitting the rack into runs that sort on their own. A move into it lands in its sorted slot.
_Avoid_: sorted rack (a rack can happen to be in order without the flag)

**Bay**:
One named strip area of a facility (Ground 1, Local) holding a fixed number of racks; vNAS configures it, and bay names are unique only within a facility.

**External strip step**:
A preset of a scenario aircraft that holds a strip command the strip editor does not own (it has a condition, sits in a compound, or uses a keyed or bay-scoped form); the editor shows it with its source text and never rewrites it; one that provably targets the aircraft's strip at a certain time is folded into the strip at its derived time, the second the engine fires it.
_Avoid_: foreign step

**Half-strip step**:
An owned strip step of one of the six half-strip kinds (HSC, HSA, HSM, HSO, HSS, HSD); an aircraft's owned steps are of one kind, full-strip or half-strip, and the editor warns when they are mixed.

**Ink**:
A strip's freeform pen drawing, a list of strokes kept as decoded data on the strip record (`StripInk`) and as vNAS `Annotations` bytes only on the wire; never text, and separate from the typed annotation boxes.
_Avoid_: annotation (the typed boxes are annotations)

**Owned strip step**:
A preset of a scenario aircraft whose whole command is one unconditional strip command in the editor's spelling, with its time in the preset's time offset; the strip editor reads and writes these, derived on every read and never stored.

**Rack**:
One column of strips in a bay, numbered from 1 in commands and from 0 in the engine; index 0 is its visual bottom and the newest strip stacks on top.

**Spawn bay**:
The bay and rack a scenario aircraft's departure strip is in when it spawns, held only in the scenario's `flightStripConfigurations` entry that names the aircraft; with none, YAAT's default placement for the student position applies, and an arrival never has one.
_Avoid_: spawn placement in a sidecar (the configurations are its one home)

**Strip timeline**:
The Flight Strip Editor's list of an aircraft's owned full-strip and half-strip steps in time order, each a preset command at its T+.

**Stroke**:
One pen line of a strip's ink, from pen down to pen up: a palette colour (black, red, green, blue) and its points with pressure; sent as one unit, and a strip holds at most 64.

**View at time**:
The Flight Strip Editor's strip at a time after spawn: the owned steps at or before it folded over where the strip starts (`StripViewAtTime.Fold`, or `HalfStripViewAtTime.Fold` for the half-strip); a box typed in records its step at that time.

## vTDLS

**Highlight** (vTDLS):
The row the vTDLS keyboard points at in the active list: Up/Down move it, Enter opens it, drawn inverted. Not the selection, which is the open row; tests and older docs that say "highlight" for a clicked row mean the selection.
_Avoid_: selection (the open row is a different thing)

## Releases

**Feature showcase**:
A Markdown page with one short section and one screenshot per major feature a release introduces or reworks (`docs/releases/whats-new-next.md`, renamed `whats-new-<version>.md` at the cut). Every minor or major release ships one, and a revision release none; `prepare-release` step 2.11 checks it.

**Hotfix**:
A release that ships only the items in the Linear release `vHotfix`, ahead of `vNext` and without the rest of `main`: built from `hotfix/v<version>` branches in both repos, cut at the last release and holding cherry-picked (`-x`) commits, tagged `v<version>`, and deleted after the tag is pushed (`prepare-release`, "Hotfix or regular").

**vHotfix**:
The Linear release in the yaat pipeline holding the issues a hotfix will ship (`linear release add yaat --hotfix <ID>`). While it holds an open issue it fences the repo ahead of `vNext`; completing the hotfix turns it into the released `<version>`.
