PROTOCOL: 1 overlay: docs/agents/explore.md absent, read CLAUDE.md; 2 docs/README.md: read (first 6000 chars); 3 Task Index: skipped, causes came from the sites the descriptions name plus searches; 4 design docs: skipped, no decide item was traced to one; 5 source: spot checks only; 6 tree search: done (git grep, git log).

# YAAT-4278 part 3 of 5

Main at yaat 76c1813e5, yaat-server 845ba125. All 213 open bugs read. All projects covered. No Linear or repo edits.

**Headline:** 3 confident duplicate sets, no issue proven already fixed, no cancel candidate with evidence, 40 decide items, 36 cause groups.

**Limits:** Commit messages in both repos were searched for every ID; the hits were planning snapshots, bookings of the issue, or partial work. Code was checked for a subset only, so "not listed as fixed" is not "verified still broken" for the rest. Comments were read only for the duplicate members and a few others (YAAT-4116, 1963, 4283, 3449, 3448, 1470, 1975, 1848, 1920).

Spot-checked and still open on main: 3889, 3808, 4234, 4197, 595, 3237, 2711, 3605, 3162, 627, 1688, 1097, 370, 486, 860, 4116, 1800, 260, 2726, 4288, 422, 3739, 1198, 2713 (no csproj copies the OpenFlights licence).

## Solo training: simulated controllers and call-ups

### Cause groups
- **Solo calls routed or gated by the wrong context** (YAAT-512, YAAT-2009): Pilot transmissions are raised on paths that do not know the solo flags or the tuned position: BuildMinimalContext at dispatch, and direct PilotResponder.QueueSoloPilotTransmission in FinalApproachPhase
- **Terminal Say entries and voicing** (YAAT-3020, YAAT-1492): What gets voiced is decided by terminal entry kind and by which flush path sends it (RoomEngine.FlushTerminalEntries vs TickProcessor.BroadcastTerminalEntries; TIMER entry in SimulationEngine.Presets)
- **Departure ground call-up and request tracking** (YAAT-1190, YAAT-1198, YAAT-4255, YAAT-2238): What a pilot asks ground or delivery for and what closes it (InitialCallupCall, PilotRequestTracker, ReleasedToGround)

### Duplicates
none

### Likely fixed
none

### Decide items
- YAAT-337: Keep the solo auto-takeoff tied to the release request object, or add a dedicated flag? Options: (a) Add a snapshotted flag; (b) Leave as is until something records a request in the window. Recommended: Flag (issue calls it sturdier); fragile, not broken.
- YAAT-1492: Is every solo SAY answer voiced? Options: (a) Voice all, typed and deferred; (b) Voice none of the typed ones and do not meter them. Recommended: Voice all (issue title; the meter already counts them).
- YAAT-2009: Should a VFR pattern short-final reminder be suppressed when the pilot is tuned away? Options: (a) Warning only unless tuned to student or an AI position; (b) Keep speaking it. Recommended: Suppress (YAAT-1934/1545 ruling cited in the issue).
- YAAT-2238: What should a parking taxi request do at a layout with no parking? Options: (a) Record taxi-in with no parking, left to the instructor; (b) Do not offer taxi to parking. Recommended: First (matches what YAAT-183 does for an empty pool).
- YAAT-4116: May the AI watchdog treat a sector consolidated onto the student as the student? Options: (a) Yes, read TrackEngine.IsStudentWorkedPosition; (b) No, keep. Recommended: Yes. Now unblocked: the predicate is in TrackEngine (TrackEngine.cs:263) and HandoffUnacceptedRule.cs:98-104 still uses MatchesPosition.

### Cancel candidates
none

## Navigation data and route geometry

### Cause groups
- **CIFP navaid tables keyed by ident alone or first record** (YAAT-3508, YAAT-3513): NavigationDatabase/CifpParser navaid dictionaries are keyed by ident (or ident, region), first record wins
- **CIFP field-code mapping** (YAAT-3605, YAAT-3162): CifpParser maps ARINC 424 codes to the wrong enum (waypoint description; altitude description)

### Duplicates
- Keep YAAT-2809, duplicate YAAT-2844. Cross-project (Navigation data and route geometry / Approaches and holds). 2809: "No wind correction: BuildJradoInterceptBlock ... sets TargetTrueHeading = trueRadial". 2844: "the JRADO follow-on flies a heading equal to the radial with no wind correction". A comment on 2809 shows YAAT-924 already closed into it for the same bullet.

### Likely fixed
none

### Decide items
- YAAT-4000: Route across a charted airway break: refuse or fly direct with a message? Options: (a) Refuse with a message; (b) Fly direct and say so. Recommended: None stated.
- YAAT-947: JAWY on a military route: refuse or add a one-way guard? Options: (a) Refuse, point to CMTR; (b) Add the guard. Recommended: Refuse (issue; the flyout already does).

### Cancel candidates
none

## Docs, agent tooling and repo hygiene

### Cause groups
- **docs-lint dead links and anchors** (YAAT-1434, YAAT-1491): Copied upstream manuals and subsystem docs carry anchors and links that resolve nowhere
- **Stale comments and doc lines** (YAAT-350, YAAT-422): Text not updated with the code

### Duplicates
none

### Likely fixed
none

### Decide items
none

### Cancel candidates
none

## Crossing speeds and speed revert

### Cause groups
- **Delete-speed-restrictions silences controller speeds** (YAAT-1763, YAAT-1848, YAAT-1920): FlightPhysics speed planner and PublishedSpeedApplies treat a controller crossing speed like a published one under SpeedRestrictionsDeleted
- **Speed revert capture and restore** (YAAT-1813, YAAT-1846, YAAT-1849, YAAT-1918): NavigationCommandHandler.CaptureSpeedRevert/PlaceMachRevert/DispatchDepartFix and FlightPhysics.RestoreSpeedPastFix each handle only some revert shapes
- **Final-gate release and crossing cancel** (YAAT-1800, YAAT-1801, YAAT-1803): FlightPhysics.AutoCancelSpeedAtFinal / CancelControllerCrossingSpeedsInsideFinalGate (FlightPhysics.Triggers.cs)
- **Ended published speed survives** (YAAT-1671, YAAT-1819, YAAT-1913): LastCrossedPublishedSpeedKts / SpeedCeiling / rebuilt route keep a published speed after a vector or direct ended it
- **Legacy id-0 and transmission-id stamping** (YAAT-1764, YAAT-1803, YAAT-1921): Which crossing a speed cancels is judged by transmission id; id-0 and deferred blocks break it

### Duplicates
none

### Likely fixed
none

### Decide items
- YAAT-1764: Does a deferred speed cancel crossings by issue time or fire time? (aviation ruling) Options: (a) Issue time; (b) Fire time. Recommended: Issue time (the code comment describes it).
- YAAT-1813: What does DEPART do with a speed revert held by another route fix? (aviation) Options: (a) Apply it now, like DCT; (b) Drop it. Recommended: Apply now (consistent with DCT, inference).
- YAAT-1920: Under DSR, and for CFIX plus RPS in one transmission, when do a later crossing speed and the resume apply? (aviation) Options: (a) Crossing binds; resume takes effect at E; (b) Keep today. Recommended: First (issue cites 5-7-4.d and the consult table).
- YAAT-1921: Still support id-0 legacy crossing blocks? Options: (a) Stamp a synthetic id on restore; (b) Drop the id-0 path. Recommended: None stated.
- YAAT-1803: How is an id-0 controller crossing marked at the final gate? (settle with 1921) Options: (a) Separate controller-set flag; (b) Synthetic id. Recommended: Synthetic id if 1921 keeps support.
- YAAT-1653: Is the 280 to 293 kt acceleration after DVIA, DSR, RPS a defect? Options: (a) Investigate then fix; (b) Close as expected. Recommended: Investigate first.

### Cancel candidates
none

## Server: CRC, ERAM, vEDST and rooms

### Cause groups
- **Post-reconstruction resync and lifecycle drains** (YAAT-3889, YAAT-649, YAAT-1489): State the rewind or pause path does not re-push or drain (TickProcessor latches, EramCoastStore, RoomEngine.DrainStateChangesToRoom)
- **CRC/vEDST joined-session state** (YAAT-1003, YAAT-1017, YAAT-1021, YAAT-1125, YAAT-1324, YAAT-1865): CrcClientState Join/Session: pushes decided outside _joinedGate or off the push chain
- **Reads and writes outside the room gate** (YAAT-960, YAAT-2243, YAAT-3622): Hub or periodic paths read mutable room state without the room lock
- **Deletes and removals that miss a cleanup** (YAAT-4234, YAAT-4197, YAAT-2242, YAAT-1122): Track/target delete paths that skip one output (ASDE-X track list reset, ghost delete, TDLS mark, stale release)
- **CRC topic subscriptions and conflict re-send (YAAT-108(b) pass)** (YAAT-3619, YAAT-3620, YAAT-3621): CrcBroadcastService / CrcClientState topic handling keyed by name, not facility or owner
- **/vnas and dev-auth gating** (YAAT-2711, YAAT-3613, YAAT-3237): VnasCompatEndpoints and TrainingHub auth gates

### Duplicates
none

### Likely fixed
none

### Decide items
- YAAT-1865: Does a repeat session-started push to a joined client matter? Options: (a) Skip joined clients; (b) Accept. Recommended: Skip (cheap; same site as 1003).
- YAAT-3804: Read a two-digit implied entry as a TCP? (needs CRC precedence from the decompile) Options: (a) Widen after checking CRC; (b) Keep scratchpad. Recommended: Check CRC first.
- YAAT-2930: Should line numbers skip held values on wrap? Options: (a) Skip held; (b) Match STARS if it reuses. Recommended: Skip held, after checking docs/crc/stars.md.
- YAAT-2601: Which per-room ARTCC config reads must use the pinned config? Options: (a) All per-room sites; (b) Rule site by site. Recommended: Site by site (issue).

### Cancel candidates
none

## Direct-to, CFIX and crossings on approach

### Cause groups
- **Kept or rebuilt approach loses or keeps wrong crossing data** (YAAT-1033, YAAT-3209, YAAT-3211, YAAT-3448, YAAT-3451): ApproachCommandHandler.CarryControllerCrossings and ApproachDirectTo rebuild/lead-ins
- **Constrained direct ends a descend via** (YAAT-3857, YAAT-3858): FlightCommandHandler.TakeRouteForConstrainedDirect
- **Dry run at issue differs from fire-time verdict** (YAAT-3847, YAAT-3449, YAAT-3448): CommandDispatcher.FiredBlock / FlightPhysics.ApplyBlock

### Duplicates
none

### Likely fixed
none

### Decide items
- YAAT-1033: What altitude holds after a clearance with an at-or-above / at-or-below crossing? (aviation) Options: (a) Honour the prefix; (b) Keep bare altitude. Recommended: Honour the prefix (title).
- YAAT-3407: After a DCT rebuild from an intercept, resume normal speed or keep 1.3 x FAS? (aviation) Options: (a) Resume normal speed; (b) Keep slowed. Recommended: None stated.

### Cancel candidates
none

## Taxi routing and airport layouts

### Cause groups
- **Turn-about rule not applied on every taxi path** (YAAT-863, YAAT-1392, YAAT-1387): Start bridges, TAXIAUTO, bare TAXI and headingless searches judge reversals differently (SegmentExpander, AutoRouter, TurnAboutFit)
- **Detour-connector licensing** (YAAT-919, YAAT-932, YAAT-1273, YAAT-4136): SegmentExpander bridge search (BridgeDropReason, ClearedBefore, UnclearedRunAfterNm, runway fallback)
- **Destination-runway bar handling at or past the bar** (YAAT-1905, YAAT-1906): Bare TAXI {rwy} and TAXI {route} {rwy} judge the start bar differently
- **Lead-in lane and zero-length leg naming** (YAAT-865, YAAT-872): Junction-vertex lead-outs (RampLaneReposition.LeadOut)

### Duplicates
none

### Likely fixed
none

### Decide items
- YAAT-1615: Which start node wins when a position is on a straight edge and on an arc ending at the bar? Options: (a) The arc; (b) The straight edge (today). Recommended: The arc (inference from the symptom).
- YAAT-1906: TAXI {route} {rwy} while on or past the destination runway: what should happen? (aviation) Options: (a) Hold and say it is on the runway; (b) Refuse; (c) Query. Recommended: None; the issue rules out crossing.

### Cancel candidates
none

## Traffic pattern and airborne FOLLOW

### Cause groups
- **Restart copy of a pattern leg drops per-leg state** (YAAT-1055, YAAT-2725, YAAT-2726, YAAT-4288, YAAT-4289): PatternCommandHandler.ClonePatternPhase (Upwind/Crosswind/Base arms copy only Waypoints) and DownwindPhase.CloneForResume; YAAT-4283 (In Progress) is changing it
- **Pattern and approach state not cleared on leaving** (YAAT-955, YAAT-1084, YAAT-1090, YAAT-2054, YAAT-1844): No shared clear point for assigned heading, approach clearance, armed reports, pending modifiers, pattern route fixes
- **Controller altitude not honoured** (YAAT-1500, YAAT-2255, YAAT-2257, YAAT-1085, YAAT-2726, YAAT-4288): Phases overwrite or ignore Targets.AssignedAltitude / ceiling (VfrFollowPhase, TakeoffPhase, UpwindPhase.AtLegalTurnAltitude, pattern go-around)
- **FOLLOW turn-out and final join geometry** (YAAT-2196, YAAT-2273, YAAT-2216, YAAT-257): VfrFollowPhase.TurnOut / final-join gate
- **FOLLOW sequencing and fall-in path measure** (YAAT-2148, YAAT-1817, YAAT-1818, YAAT-2793, YAAT-2794, YAAT-2789, YAAT-2786): AirborneFollowHelper (LegRemainingNm, IsLeadAheadAcrossLegs, FallInSteer, LeadPathTrail.Project)
- **Pattern descent timing and speed (CVA suite)** (YAAT-3154, YAAT-3156, YAAT-3157, YAAT-3810, YAAT-1816, YAAT-1821, YAAT-2425): PatternEntryPhase / DownwindPhase / BasePhase start descent and turn late

### Duplicates
- Keep YAAT-2726, duplicate YAAT-4288. 2726: "DownwindPhase.OnStart and UpwindPhase.OnStart re-target pattern altitude, so a CM/DM given on the leg before the 360 is overwritten". 4288: "after the 360 the resumed leg aims for pattern altitude again". Carry 4288's upwind/crosswind fix note over, and check YAAT-4283's commit (not on main as read) first.
- Keep YAAT-2725, duplicate YAAT-1055. 2725: "the resumed leg's copy runs OnStart, and PatternReportHelper.EmitTurningLeg voices the armed turning {leg} report again". 1055: "the cloned leg's OnStart says turning downwind again". 2725 carries the owner ruling; move 1055's extra cases (same-runway rebuild, midfield reminder, dropped RejoinTrack/ExitAtMidfield/ShortApproachArmed, in its body and comment) onto it, or keep 1055 and copy the ruling.

### Likely fixed
none

### Decide items
- YAAT-2196: Turn the long way outward from headings converging past 90 degrees? (aviation before brief) Options: (a) Reviewer fix plus band in TurnOutCircuitFor; (b) Heading-aware band only; (c) Leave. Recommended: Reviewer fix (stated; owner approved booking, not the fix).
- YAAT-2273: Where may the turn-out base turn start? (aviation) Options: (a) Minimum offset from centreline; (b) Extend downwind until room. Recommended: None stated.
- YAAT-1500: Should every follow-built circuit honour a CM/DM? (aviation) Options: (a) Yes, as BaseJoinAltitudeFt does; (b) No. Recommended: Yes (issue).
- YAAT-1085: Which altitude on a pattern go-around with a heading off an instrument approach? (aviation) Options: (a) Pattern climb-out altitude; (b) Missed-approach altitude. Recommended: Pattern altitude (matches the visual branch).
- YAAT-1084: Does a bare GA into the pattern drop the approach clearance? (aviation check) Options: (a) Clear it; (b) Keep and fly the published missed. Recommended: Clear.
- YAAT-1090: Does leaving the pattern clear armed leg and midfield reports? Options: (a) Clear; (b) Keep and fix the comment. Recommended: Clear (the code comment and YAAT-1032 decision 8 say so).
- YAAT-2054: When do queued next-circuit modifiers lapse? Options: (a) On CLAND, vector/direct, DEL; (b) Never. Recommended: Lapse (issue).
- YAAT-1844: What does the aircraft fly after CM/DM ends pattern entry? (aviation) Options: (a) Present heading; (b) Remaining route without the pattern fixes. Recommended: None stated.
- YAAT-969: Refuse FOLLOW of traffic other than the reported one? (aviation) Options: (a) Refuse, FOLLOWF forces; (b) Accept. Recommended: Refuse (title, AIM 4-4-14).
- YAAT-1047: Should the 45-degree join be abeam midfield? (measure, then aviation) Options: (a) Move to midfield; (b) Keep. Recommended: Midfield (AIM 4-3-3 as cited).
- YAAT-1817: Cap crosswind widening and hand spacing to the downwind: what size cap? Options: (a) Small measured margin past pattern width; (b) Keep 4 nm. Recommended: Small margin (ruling in issue; size open).
- YAAT-4287: Should S-turns on downwind or base resume the leg? (aviation) Options: (a) Resume, as a 360 does; (b) Skip to next leg. Recommended: Resume (issue).
- YAAT-4289: Should the 360 resume set the boundary-hold resume flags? (aviation) Options: (a) Yes: silent and rejoin centreline; (b) No. Recommended: Yes (2725 ruling already settles the silence).
- YAAT-2726: Carry the leg CM/DM through a 360 or S-turn (flagged as an owner behaviour change)? Options: (a) Carry it; (b) Re-target pattern altitude. Recommended: Carry (boundary-hold path already does).

### Cancel candidates
none

## Bug reports and feature requests

### Cause groups
none

### Duplicates
none

### Likely fixed
none

### Decide items
none

### Cancel candidates
none

## Taxi navigator: speed, braking and turns

### Cause groups
- **Stop distance on arcs and past a node** (YAAT-689, YAAT-1470, YAAT-1975): TaxiRoute.RemainingDistanceFt measures the chord to the end node, unsigned; TickBezier ignores the override stop
- **Turn from rest or entry alignment ends off the centreline** (YAAT-467, YAAT-2750, YAAT-1883, YAAT-685, YAAT-2110): GroundNavigator.SetupSegment / BuildEntryAlignmentArc
- **Mid-curve fillet entry and playback** (YAAT-488, YAAT-685, YAAT-1883, YAAT-4267): GroundNavigator entry offset / Bezier resume and step
- **Turn-about verdict depends on where judged** (YAAT-912, YAAT-1974, YAAT-734, YAAT-735, YAAT-1304, YAAT-1972, YAAT-510, YAAT-4256): Turn-about gate and GroundNavigator use different bounds (pavement, hold lines, tie-breaks, category)
- **Speed set or ceiling ignored outside TaxiingPhase** (YAAT-314, YAAT-860, YAAT-868, YAAT-1308): Ground phases set speed or cap directly (ClearRunwayPhase, FollowingPhase still TaxiSpeed; TaxiingPhase)

### Duplicates
none

### Likely fixed
none

### Decide items
- YAAT-1746: Which speed does a straight line-up segment publish? Options: (a) TaxiCornerSpeed; (b) Plan MaxSpeedKts. Recommended: None stated.
- YAAT-1972: Refuse ground turn-about for skid helicopters if the data can tell? Options: (a) Refuse, suggest ATXI; (b) Record that ATXI covers it. Recommended: Refuse if the FAA ACD shows gear type.
- YAAT-1974: Which bound judges a rolling turn-about on a runway? Options: (a) Runway half-width; (b) Taxiway (TDG) half-width. Recommended: Runway (inference: it is on runway pavement).
- YAAT-2276: Should the unable-stop cap rescan after an AT-node arrival? Options: (a) Rescan and re-baseline replays; (b) Keep byte-identical. Recommended: Rescan (BrakeForUnclearedBar already does).
- YAAT-4256: Is each turn-about mismatch a navigator defect or a wrong primitive/cap? Options: (a) Fix navigator; (b) Fix primitive/cap. Recommended: None stated.

### Cancel candidates
none

## Partial overlaps (move the shared part, do not close)
- YAAT-1975 item 1 is YAAT-1470 (RemainingDistanceFt past a node, TaxiRoute.cs:111-116). Keep item 1 on 1470 and leave 1975 the node-arrival sub-tick.
- YAAT-3448 item 3 is YAAT-3449 (queued crossing refusal unspoken). 3448 itself says to split when worked.
- YAAT-1848 is YAAT-1920 item 1 and one scenario of YAAT-1763 (controller crossing speed under DSR). Cross-project: YAAT-3717 is the approach-chain sibling.
- YAAT-4289's repeated "turning crosswind" call is YAAT-2725; its centreline rejoin is separate.
- YAAT-1003 and YAAT-1865 share NotifyWaitingDirectClientsAsync (CrcClientState.Session.cs:106, :218) with different triggers, so grouped, not merged.
- YAAT-627 is related to YAAT-1154 (other project), a different formatting path.

## Note outside the five sections
- YAAT-1963: yaat-server docs/README.md already lists the entries under "Reference docs in the yaat repo" and marks vedst.md as yaat's. That heading predates the rigcheck scan the issue cites, so it is not proven fixed; a rerun of rigcheck settles it.

## DOC DRIFT
- yaat docs/aircraft-data-model.md:109 says only two [JsonIgnore] fields exist; YAAT-422 counts more in AircraftState.cs and AircraftGroundOps.cs (not recounted here). Doc wrong; owner docs/aircraft-data-model.md (already tracked by YAAT-422).

## TASK INDEX GAP
none (a backlog triage, not a locate-the-code question; the Task Index was not consulted)

## MISSING ENTRY POINT
none

```json
{"groups":[{"project":"Solo training: simulated controllers and call-ups","name":"Solo calls routed or gated by the wrong context","cause":"Pilot transmissions are raised on paths that do not know the solo flags or the tuned position: BuildMinimalContext at dispatch, and direct PilotResponder.QueueSoloPilotTransmission in FinalApproachPhase","ids":["YAAT-512","YAAT-2009"]},{"project":"Solo training: simulated controllers and call-ups","name":"Terminal Say entries and voicing","cause":"What gets voiced is decided by terminal entry kind and by which flush path sends it (RoomEngine.FlushTerminalEntries vs TickProcessor.BroadcastTerminalEntries; TIMER entry in SimulationEngine.Presets)","ids":["YAAT-3020","YAAT-1492"]},{"project":"Solo training: simulated controllers and call-ups","name":"Departure ground call-up and request tracking","cause":"What a pilot asks ground or delivery for and what closes it (InitialCallupCall, PilotRequestTracker, ReleasedToGround)","ids":["YAAT-1190","YAAT-1198","YAAT-4255","YAAT-2238"]},{"project":"Navigation data and route geometry","name":"CIFP navaid tables keyed by ident alone or first record","cause":"NavigationDatabase/CifpParser navaid dictionaries are keyed by ident (or ident, region), first record wins","ids":["YAAT-3508","YAAT-3513"]},{"project":"Navigation data and route geometry","name":"CIFP field-code mapping","cause":"CifpParser maps ARINC 424 codes to the wrong enum (waypoint description; altitude description)","ids":["YAAT-3605","YAAT-3162"]},{"project":"Docs, agent tooling and repo hygiene","name":"docs-lint dead links and anchors","cause":"Copied upstream manuals and subsystem docs carry anchors and links that resolve nowhere","ids":["YAAT-1434","YAAT-1491"]},{"project":"Docs, agent tooling and repo hygiene","name":"Stale comments and doc lines","cause":"Text not updated with the code","ids":["YAAT-350","YAAT-422"]},{"project":"Crossing speeds and speed revert","name":"Delete-speed-restrictions silences controller speeds","cause":"FlightPhysics speed planner and PublishedSpeedApplies treat a controller crossing speed like a published one under SpeedRestrictionsDeleted","ids":["YAAT-1763","YAAT-1848","YAAT-1920"]},{"project":"Crossing speeds and speed revert","name":"Speed revert capture and restore","cause":"NavigationCommandHandler.CaptureSpeedRevert/PlaceMachRevert/DispatchDepartFix and FlightPhysics.RestoreSpeedPastFix each handle only some revert shapes","ids":["YAAT-1813","YAAT-1846","YAAT-1849","YAAT-1918"]},{"project":"Crossing speeds and speed revert","name":"Final-gate release and crossing cancel","cause":"FlightPhysics.AutoCancelSpeedAtFinal / CancelControllerCrossingSpeedsInsideFinalGate (FlightPhysics.Triggers.cs)","ids":["YAAT-1800","YAAT-1801","YAAT-1803"]},{"project":"Crossing speeds and speed revert","name":"Ended published speed survives","cause":"LastCrossedPublishedSpeedKts / SpeedCeiling / rebuilt route keep a published speed after a vector or direct ended it","ids":["YAAT-1671","YAAT-1819","YAAT-1913"]},{"project":"Crossing speeds and speed revert","name":"Legacy id-0 and transmission-id stamping","cause":"Which crossing a speed cancels is judged by transmission id; id-0 and deferred blocks break it","ids":["YAAT-1764","YAAT-1803","YAAT-1921"]},{"project":"Server: CRC, ERAM, vEDST and rooms","name":"Post-reconstruction resync and lifecycle drains","cause":"State the rewind or pause path does not re-push or drain (TickProcessor latches, EramCoastStore, RoomEngine.DrainStateChangesToRoom)","ids":["YAAT-3889","YAAT-649","YAAT-1489"]},{"project":"Server: CRC, ERAM, vEDST and rooms","name":"CRC/vEDST joined-session state","cause":"CrcClientState Join/Session: pushes decided outside _joinedGate or off the push chain","ids":["YAAT-1003","YAAT-1017","YAAT-1021","YAAT-1125","YAAT-1324","YAAT-1865"]},{"project":"Server: CRC, ERAM, vEDST and rooms","name":"Reads and writes outside the room gate","cause":"Hub or periodic paths read mutable room state without the room lock","ids":["YAAT-960","YAAT-2243","YAAT-3622"]},{"project":"Server: CRC, ERAM, vEDST and rooms","name":"Deletes and removals that miss a cleanup","cause":"Track/target delete paths that skip one output (ASDE-X track list reset, ghost delete, TDLS mark, stale release)","ids":["YAAT-4234","YAAT-4197","YAAT-2242","YAAT-1122"]},{"project":"Server: CRC, ERAM, vEDST and rooms","name":"CRC topic subscriptions and conflict re-send (YAAT-108(b) pass)","cause":"CrcBroadcastService / CrcClientState topic handling keyed by name, not facility or owner","ids":["YAAT-3619","YAAT-3620","YAAT-3621"]},{"project":"Server: CRC, ERAM, vEDST and rooms","name":"/vnas and dev-auth gating","cause":"VnasCompatEndpoints and TrainingHub auth gates","ids":["YAAT-2711","YAAT-3613","YAAT-3237"]},{"project":"Direct-to, CFIX and crossings on approach","name":"Kept or rebuilt approach loses or keeps wrong crossing data","cause":"ApproachCommandHandler.CarryControllerCrossings and ApproachDirectTo rebuild/lead-ins","ids":["YAAT-1033","YAAT-3209","YAAT-3211","YAAT-3448","YAAT-3451"]},{"project":"Direct-to, CFIX and crossings on approach","name":"Constrained direct ends a descend via","cause":"FlightCommandHandler.TakeRouteForConstrainedDirect","ids":["YAAT-3857","YAAT-3858"]},{"project":"Direct-to, CFIX and crossings on approach","name":"Dry run at issue differs from fire-time verdict","cause":"CommandDispatcher.FiredBlock / FlightPhysics.ApplyBlock","ids":["YAAT-3847","YAAT-3449","YAAT-3448"]},{"project":"Taxi routing and airport layouts","name":"Turn-about rule not applied on every taxi path","cause":"Start bridges, TAXIAUTO, bare TAXI and headingless searches judge reversals differently (SegmentExpander, AutoRouter, TurnAboutFit)","ids":["YAAT-863","YAAT-1392","YAAT-1387"]},{"project":"Taxi routing and airport layouts","name":"Detour-connector licensing","cause":"SegmentExpander bridge search (BridgeDropReason, ClearedBefore, UnclearedRunAfterNm, runway fallback)","ids":["YAAT-919","YAAT-932","YAAT-1273","YAAT-4136"]},{"project":"Taxi routing and airport layouts","name":"Destination-runway bar handling at or past the bar","cause":"Bare TAXI {rwy} and TAXI {route} {rwy} judge the start bar differently","ids":["YAAT-1905","YAAT-1906"]},{"project":"Taxi routing and airport layouts","name":"Lead-in lane and zero-length leg naming","cause":"Junction-vertex lead-outs (RampLaneReposition.LeadOut)","ids":["YAAT-865","YAAT-872"]},{"project":"Traffic pattern and airborne FOLLOW","name":"Restart copy of a pattern leg drops per-leg state","cause":"PatternCommandHandler.ClonePatternPhase (Upwind/Crosswind/Base arms copy only Waypoints) and DownwindPhase.CloneForResume; YAAT-4283 (In Progress) is changing it","ids":["YAAT-1055","YAAT-2725","YAAT-2726","YAAT-4288","YAAT-4289"]},{"project":"Traffic pattern and airborne FOLLOW","name":"Pattern and approach state not cleared on leaving","cause":"No shared clear point for assigned heading, approach clearance, armed reports, pending modifiers, pattern route fixes","ids":["YAAT-955","YAAT-1084","YAAT-1090","YAAT-2054","YAAT-1844"]},{"project":"Traffic pattern and airborne FOLLOW","name":"Controller altitude not honoured","cause":"Phases overwrite or ignore Targets.AssignedAltitude / ceiling (VfrFollowPhase, TakeoffPhase, UpwindPhase.AtLegalTurnAltitude, pattern go-around)","ids":["YAAT-1500","YAAT-2255","YAAT-2257","YAAT-1085","YAAT-2726","YAAT-4288"]},{"project":"Traffic pattern and airborne FOLLOW","name":"FOLLOW turn-out and final join geometry","cause":"VfrFollowPhase.TurnOut / final-join gate","ids":["YAAT-2196","YAAT-2273","YAAT-2216","YAAT-257"]},{"project":"Traffic pattern and airborne FOLLOW","name":"FOLLOW sequencing and fall-in path measure","cause":"AirborneFollowHelper (LegRemainingNm, IsLeadAheadAcrossLegs, FallInSteer, LeadPathTrail.Project)","ids":["YAAT-2148","YAAT-1817","YAAT-1818","YAAT-2793","YAAT-2794","YAAT-2789","YAAT-2786"]},{"project":"Traffic pattern and airborne FOLLOW","name":"Pattern descent timing and speed (CVA suite)","cause":"PatternEntryPhase / DownwindPhase / BasePhase start descent and turn late","ids":["YAAT-3154","YAAT-3156","YAAT-3157","YAAT-3810","YAAT-1816","YAAT-1821","YAAT-2425"]},{"project":"Taxi navigator: speed, braking and turns","name":"Stop distance on arcs and past a node","cause":"TaxiRoute.RemainingDistanceFt measures the chord to the end node, unsigned; TickBezier ignores the override stop","ids":["YAAT-689","YAAT-1470","YAAT-1975"]},{"project":"Taxi navigator: speed, braking and turns","name":"Turn from rest or entry alignment ends off the centreline","cause":"GroundNavigator.SetupSegment / BuildEntryAlignmentArc","ids":["YAAT-467","YAAT-2750","YAAT-1883","YAAT-685","YAAT-2110"]},{"project":"Taxi navigator: speed, braking and turns","name":"Mid-curve fillet entry and playback","cause":"GroundNavigator entry offset / Bezier resume and step","ids":["YAAT-488","YAAT-685","YAAT-1883","YAAT-4267"]},{"project":"Taxi navigator: speed, braking and turns","name":"Turn-about verdict depends on where judged","cause":"Turn-about gate and GroundNavigator use different bounds (pavement, hold lines, tie-breaks, category)","ids":["YAAT-912","YAAT-1974","YAAT-734","YAAT-735","YAAT-1304","YAAT-1972","YAAT-510","YAAT-4256"]},{"project":"Taxi navigator: speed, braking and turns","name":"Speed set or ceiling ignored outside TaxiingPhase","cause":"Ground phases set speed or cap directly (ClearRunwayPhase, FollowingPhase still TaxiSpeed; TaxiingPhase)","ids":["YAAT-314","YAAT-860","YAAT-868","YAAT-1308"]}],"duplicates":[{"keep":"YAAT-2809","dups":["YAAT-2844"],"evidence":"Cross-project (Navigation data and route geometry / Approaches and holds). 2809: \"No wind correction: BuildJradoInterceptBlock ... sets TargetTrueHeading = trueRadial\". 2844: \"the JRADO follow-on flies a heading equal to the radial with no wind correction\". A comment on 2809 shows YAAT-924 already closed into it for the same bullet."},{"keep":"YAAT-2726","dups":["YAAT-4288"],"evidence":"2726: \"DownwindPhase.OnStart and UpwindPhase.OnStart re-target pattern altitude, so a CM/DM given on the leg before the 360 is overwritten\". 4288: \"after the 360 the resumed leg aims for pattern altitude again\". Carry 4288's upwind/crosswind fix note over, and check YAAT-4283's commit (not on main as read) first."},{"keep":"YAAT-2725","dups":["YAAT-1055"],"evidence":"2725: \"the resumed leg's copy runs OnStart, and PatternReportHelper.EmitTurningLeg voices the armed turning {leg} report again\". 1055: \"the cloned leg's OnStart says turning downwind again\". 2725 carries the owner ruling; move 1055's extra cases (same-runway rebuild, midfield reminder, dropped RejoinTrack/ExitAtMidfield/ShortApproachArmed, in its body and comment) onto it, or keep 1055 and copy the ruling."}],"fixed":[],"decide":[{"id":"YAAT-337","question":"Keep the solo auto-takeoff tied to the release request object, or add a dedicated flag?","options":["Add a snapshotted flag","Leave as is until something records a request in the window"],"recommended":"Flag (issue calls it sturdier); fragile, not broken"},{"id":"YAAT-1492","question":"Is every solo SAY answer voiced?","options":["Voice all, typed and deferred","Voice none of the typed ones and do not meter them"],"recommended":"Voice all (issue title; the meter already counts them)"},{"id":"YAAT-2009","question":"Should a VFR pattern short-final reminder be suppressed when the pilot is tuned away?","options":["Warning only unless tuned to student or an AI position","Keep speaking it"],"recommended":"Suppress (YAAT-1934/1545 ruling cited in the issue)"},{"id":"YAAT-2238","question":"What should a parking taxi request do at a layout with no parking?","options":["Record taxi-in with no parking, left to the instructor","Do not offer taxi to parking"],"recommended":"First (matches what YAAT-183 does for an empty pool)"},{"id":"YAAT-4116","question":"May the AI watchdog treat a sector consolidated onto the student as the student?","options":["Yes, read TrackEngine.IsStudentWorkedPosition","No, keep"],"recommended":"Yes. Now unblocked: the predicate is in TrackEngine (TrackEngine.cs:263) and HandoffUnacceptedRule.cs:98-104 still uses MatchesPosition"},{"id":"YAAT-4000","question":"Route across a charted airway break: refuse or fly direct with a message?","options":["Refuse with a message","Fly direct and say so"],"recommended":"None stated"},{"id":"YAAT-947","question":"JAWY on a military route: refuse or add a one-way guard?","options":["Refuse, point to CMTR","Add the guard"],"recommended":"Refuse (issue; the flyout already does)"},{"id":"YAAT-1764","question":"Does a deferred speed cancel crossings by issue time or fire time? (aviation ruling)","options":["Issue time","Fire time"],"recommended":"Issue time (the code comment describes it)"},{"id":"YAAT-1813","question":"What does DEPART do with a speed revert held by another route fix? (aviation)","options":["Apply it now, like DCT","Drop it"],"recommended":"Apply now (consistent with DCT, inference)"},{"id":"YAAT-1920","question":"Under DSR, and for CFIX plus RPS in one transmission, when do a later crossing speed and the resume apply? (aviation)","options":["Crossing binds; resume takes effect at E","Keep today"],"recommended":"First (issue cites 5-7-4.d and the consult table)"},{"id":"YAAT-1921","question":"Still support id-0 legacy crossing blocks?","options":["Stamp a synthetic id on restore","Drop the id-0 path"],"recommended":"None stated"},{"id":"YAAT-1803","question":"How is an id-0 controller crossing marked at the final gate? (settle with 1921)","options":["Separate controller-set flag","Synthetic id"],"recommended":"Synthetic id if 1921 keeps support"},{"id":"YAAT-1653","question":"Is the 280 to 293 kt acceleration after DVIA, DSR, RPS a defect?","options":["Investigate then fix","Close as expected"],"recommended":"Investigate first"},{"id":"YAAT-1033","question":"What altitude holds after a clearance with an at-or-above / at-or-below crossing? (aviation)","options":["Honour the prefix","Keep bare altitude"],"recommended":"Honour the prefix (title)"},{"id":"YAAT-3407","question":"After a DCT rebuild from an intercept, resume normal speed or keep 1.3 x FAS? (aviation)","options":["Resume normal speed","Keep slowed"],"recommended":"None stated"},{"id":"YAAT-1615","question":"Which start node wins when a position is on a straight edge and on an arc ending at the bar?","options":["The arc","The straight edge (today)"],"recommended":"The arc (inference from the symptom)"},{"id":"YAAT-1906","question":"TAXI {route} {rwy} while on or past the destination runway: what should happen? (aviation)","options":["Hold and say it is on the runway","Refuse","Query"],"recommended":"None; the issue rules out crossing"},{"id":"YAAT-2196","question":"Turn the long way outward from headings converging past 90 degrees? (aviation before brief)","options":["Reviewer fix plus band in TurnOutCircuitFor","Heading-aware band only","Leave"],"recommended":"Reviewer fix (stated; owner approved booking, not the fix)"},{"id":"YAAT-2273","question":"Where may the turn-out base turn start? (aviation)","options":["Minimum offset from centreline","Extend downwind until room"],"recommended":"None stated"},{"id":"YAAT-1500","question":"Should every follow-built circuit honour a CM/DM? (aviation)","options":["Yes, as BaseJoinAltitudeFt does","No"],"recommended":"Yes (issue)"},{"id":"YAAT-1085","question":"Which altitude on a pattern go-around with a heading off an instrument approach? (aviation)","options":["Pattern climb-out altitude","Missed-approach altitude"],"recommended":"Pattern altitude (matches the visual branch)"},{"id":"YAAT-1084","question":"Does a bare GA into the pattern drop the approach clearance? (aviation check)","options":["Clear it","Keep and fly the published missed"],"recommended":"Clear"},{"id":"YAAT-1090","question":"Does leaving the pattern clear armed leg and midfield reports?","options":["Clear","Keep and fix the comment"],"recommended":"Clear (the code comment and YAAT-1032 decision 8 say so)"},{"id":"YAAT-2054","question":"When do queued next-circuit modifiers lapse?","options":["On CLAND, vector/direct, DEL","Never"],"recommended":"Lapse (issue)"},{"id":"YAAT-1844","question":"What does the aircraft fly after CM/DM ends pattern entry? (aviation)","options":["Present heading","Remaining route without the pattern fixes"],"recommended":"None stated"},{"id":"YAAT-969","question":"Refuse FOLLOW of traffic other than the reported one? (aviation)","options":["Refuse, FOLLOWF forces","Accept"],"recommended":"Refuse (title, AIM 4-4-14)"},{"id":"YAAT-1047","question":"Should the 45-degree join be abeam midfield? (measure, then aviation)","options":["Move to midfield","Keep"],"recommended":"Midfield (AIM 4-3-3 as cited)"},{"id":"YAAT-1817","question":"Cap crosswind widening and hand spacing to the downwind: what size cap?","options":["Small measured margin past pattern width","Keep 4 nm"],"recommended":"Small margin (ruling in issue; size open)"},{"id":"YAAT-4287","question":"Should S-turns on downwind or base resume the leg? (aviation)","options":["Resume, as a 360 does","Skip to next leg"],"recommended":"Resume (issue)"},{"id":"YAAT-4289","question":"Should the 360 resume set the boundary-hold resume flags? (aviation)","options":["Yes: silent and rejoin centreline","No"],"recommended":"Yes (2725 ruling already settles the silence)"},{"id":"YAAT-2726","question":"Carry the leg CM/DM through a 360 or S-turn (flagged as an owner behaviour change)?","options":["Carry it","Re-target pattern altitude"],"recommended":"Carry (boundary-hold path already does)"},{"id":"YAAT-1746","question":"Which speed does a straight line-up segment publish?","options":["TaxiCornerSpeed","Plan MaxSpeedKts"],"recommended":"None stated"},{"id":"YAAT-1972","question":"Refuse ground turn-about for skid helicopters if the data can tell?","options":["Refuse, suggest ATXI","Record that ATXI covers it"],"recommended":"Refuse if the FAA ACD shows gear type"},{"id":"YAAT-1974","question":"Which bound judges a rolling turn-about on a runway?","options":["Runway half-width","Taxiway (TDG) half-width"],"recommended":"Runway (inference: it is on runway pavement)"},{"id":"YAAT-2276","question":"Should the unable-stop cap rescan after an AT-node arrival?","options":["Rescan and re-baseline replays","Keep byte-identical"],"recommended":"Rescan (BrakeForUnclearedBar already does)"},{"id":"YAAT-4256","question":"Is each turn-about mismatch a navigator defect or a wrong primitive/cap?","options":["Fix navigator","Fix primitive/cap"],"recommended":"None stated"},{"id":"YAAT-1865","question":"Does a repeat session-started push to a joined client matter?","options":["Skip joined clients","Accept"],"recommended":"Skip (cheap; same site as 1003)"},{"id":"YAAT-3804","question":"Read a two-digit implied entry as a TCP? (needs CRC precedence from the decompile)","options":["Widen after checking CRC","Keep scratchpad"],"recommended":"Check CRC first"},{"id":"YAAT-2930","question":"Should line numbers skip held values on wrap?","options":["Skip held","Match STARS if it reuses"],"recommended":"Skip held, after checking docs/crc/stars.md"},{"id":"YAAT-2601","question":"Which per-room ARTCC config reads must use the pinned config?","options":["All per-room sites","Rule site by site"],"recommended":"Site by site (issue)"}],"cancel":[]}
```
