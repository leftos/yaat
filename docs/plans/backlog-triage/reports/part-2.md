PROTOCOL: 1 overlay: docs/agents/explore.md absent, read CLAUDE.md (late, before writing); 2 docs/README.md: done; 3 Task Index: skipped, causes were located from the descriptions' file and method names plus rg; 4 design docs: skipped, rulings were read in issue comments for candidates only; 5 source: done, spot checks only; 6 tree search: done with rg and git log.

# YAAT-4278 part 2 of 5

Coverage: all eight projects, 203 open bugs read from .tmp/4278/part-2.json. Likely-fixed checks were targeted, not exhaustive: every ID was searched in both repos' main commit messages (only plan snapshots and 2f9b0412d cite any), and code was read for a subset. An issue not listed as fixed is not thereby verified open. "Cancel" has no entries.

Partly done, not listed as fixed: YAAT-1916 (GA Mmo already removed, per YAAT-1957's text; TP2M figures remain), YAAT-1810, YAAT-3435, YAAT-826 (remaining evaluator bullet is YAAT-1337). YAAT-1226 may be absorbed by the YAAT-4270 ruling, but 4270 is about scoring and 1226 about a terminal warning, so it is grouped, not merged.

## Speed control and performance limits

### Cause groups

- **Static takeoff and ground acceleration data**: Takeoff-roll behaviour keys on per-type profile data most types lack (groundAccelRate, staticRunUpSeconds, IsHeavy). YAAT-3030, YAAT-3503, YAAT-3435
- **AircraftProfileDatabase sibling and override gaps**: Profile lookup borrows another type or an override-only entry. YAAT-3441, YAAT-3503, YAAT-1956
- **Wrong or borrowed rows in AircraftProfiles.json**: Profile JSON data is corrupt, zero, borrowed or flat. YAAT-3031, YAAT-560, YAAT-1917, YAAT-1956, YAAT-1584, YAAT-3975
- **Speed envelope and Mach limits**: Class Vmo/Mmo figures and ApplyMach / ProfileScheduleFloor judge limits without per-type data. YAAT-1916, YAAT-1917, YAAT-1957, YAAT-1810, YAAT-3105
- **FlightPhysics speed planner lead and lookahead**: UpdateSpeedPlanning / PlanFixSpeed timing and ceilings. YAAT-1684, YAAT-2740
- **FinalApproachPhase configuration stages ignore assigned or released speed**: FinalApproachPhase.OnStart runs TickPreConfigurationStages / latches _spacingCeilingKts without checking HasExplicitSpeedCommand. YAAT-3763, YAAT-3765
- **Approach-chain crossing speed lifecycle**: ApproachNavigationPhase fixes carry crossing stamps that no cancel path on the route reaches. YAAT-3717, YAAT-3719
- **Climb rate and ceiling data**: Climb rate has no decay or ceiling for some types. YAAT-3975, YAAT-3976

### Duplicates

none

### Likely fixed

- YAAT-1051: Commit 4a00513fe "fix: end speed control at the FAF when it is closer than 5 NM" (YAAT-3520, Done, "Landed 4a00513fe"). src/Yaat.Sim/Commands/FlightCommandHandler.cs InsideFinalGate (about :569-590) judges FinalApproachFix.SpeedAdjustLimitNm = min(published FAF, 5 NM); RefuseInsideFinalGate (about :609) words it by that limit. tests/Yaat.Sim.Tests/SpeedAdjustWindowTests.cs added. YAAT-3470 had been closed into 1051 on 2026-12-08, so 1051 can close against 3520. The two-wordings remark in 1051 was not re-checked.

### Decide items

- YAAT-1397: Should an unloaded aircraft table throw or only log in AircraftCategorization.Categorize? Options: Throw when tables are unloaded; keep Jet for unknown types / Error log and keep Jet. Recommended: Throw (the issue says the silent default hid a test failure).
- YAAT-1810: What does a maneuver resume to when the standing speed is an or-greater/or-less bound? Options: Type default speed clamped within the bound / Keep pinning at the bound. Recommended: Within the bound (issue); aviation call first.
- YAAT-3516: Which heavies get the 91.117(d) minimum-safe-speed waiver, and at what speeds? Options: Listed types with sourced per-type speeds / All CWT A-D above a weight rule / No waiver. Recommended: none favoured; aviation review.
- YAAT-3719: Does a controller crossing speed on the approach chain end at its fix and the assigned speed resume? Options: Ends at the fix, assigned speed resumes / Crossing speed stands after the fix. Recommended: none stated; the title's "end at the fix under an ATC speed" points to resume; aviation review.
- YAAT-1868: Should planned climbs to a far fix be at least the profile rate? Options: max(profile, needed), capped at twice standard / Keep gentle rate. Recommended: max(profile, needed) (issue, AIM 4-4-10).
- YAAT-1946: What caps holding speed at altitude? Options: Lower of AIM cap and SMAX at the holding altitude / Lower of AIM cap and Vmo band. Recommended: AIM cap vs SMAX (issue).
- YAAT-1584: What source sets Vr for types whose FAS comes from the ACD? Options: Scale Vr with the ACD correction / Per-type sourced override / Leave profile Vr. Recommended: none; issue asks to count affected types first.

### Cancel candidates

none

## Server: coordination, auto-accept and auto-track

### Cause groups

- **Departure auto-track and coordination mark lifecycle**: AircraftTrack flags (AirportAutoTrackConsumed, RemoveCoordinationAtFloor) not set or cleared on every path. YAAT-3258, YAAT-2848, YAAT-3035

### Duplicates

none

### Likely fixed

none

### Decide items

- YAAT-3258: Does parking a ghost datablock consume the airport auto-track? (reproduce first) Options: Park consumes it, as DROP does / Allow re-acquire. Recommended: Consume (parity with YAAT-3249).

### Cancel candidates

none

## Approaches and holds

### Cause groups

- **InterceptCoursePhase capture, ceiling and timeout**: InterceptCoursePhase uses one lead, one flat timeout and a ceiling without the wind additive. YAAT-3754, YAAT-3778, YAAT-3791, YAAT-3793, YAAT-2424
- **Approach clearance rebuild and deferred clearance**: CommandDispatcher / ApplyApproachClearance rebuild paths lose or keep state. YAAT-2305, YAAT-2309, YAAT-1854, YAAT-3163
- **Approach altitude floors across phases and rebuilds**: ApproachNavigationPhase reads restrictions from the running phase only. YAAT-3420, YAAT-2309
- **S-turn resume during approach**: PatternCommandHandler.TryMakeSTurns resume drops the intercept or skips fix sequencing. YAAT-3727, YAAT-3728
- **Holding speed and leg timing**: HoldingPatternPhase.HoldingTargetSpeed / install-time leg length. YAAT-4200, YAAT-2068
- **Hold entry, hold end and route state**: HoldingPatternPhase clears and re-adds the route (OnStart, EndHold). YAAT-3205, YAAT-2722, YAAT-2362, YAAT-2235, YAAT-2069, YAAT-1854
- **Go-around and missed approach dispatch**: GoAroundPhase / missed-approach trigger and GA fold paths differ. YAAT-3726, YAAT-3759, YAAT-3774, YAAT-4201

### Duplicates

- Keep YAAT-3147, duplicate YAAT-1886. Cross-project (Approaches and holds / Backlog). 3147: "VerticalSpeed stays 0 while ApproachNavigationPhase moves the altitude"; 1886: "VerticalSpeed reads 0 on a pre-FAF continuous descent". Carry 1886's fix recipe (DesiredVerticalRate on the glidepath branch) into 3147.

### Likely fixed

none

### Decide items

- YAAT-1854: What do HOLD, or a different approach, do to a pending deferred approach clearance? Options: Hold flown, clearance stands for after the hold / Hold cancels the clearance. Recommended: none; aviation ruling.
- YAAT-2069: APT in a clearance-limit hold with a runway already assigned at the new airport: which wins? Options: End the hold and fly the direct / Keep the hold. Recommended: none stated.
- YAAT-2068: Do leg length and holding speed follow the altitude in force each circuit? Options: Leg at next outbound turn, speed at once / Fixed at entry. Recommended: Follow (issue, AIM 5-3-8.j).
- YAAT-2235: What does a same-field IFR departure do after takeoff under the route-end hold? (reproduce first) Options: Fly the route and expect vectors / Hold over the field. Recommended: none; aviation review.
- YAAT-2362: Does a fix on a SID's pending route count as on the route for HOLDP (and DEPART)? Options: Yes / Live route only. Recommended: none.
- YAAT-3793: Overshoot report when a crossing precedes the join: watch it in ApproachNavigationPhase, or keep that chain on the uncapped lead? Options: Watch in ApproachNavigationPhase / Uncapped lead and advisory only. Recommended: Watch it (keeps the existing owner ruling's scope).
- YAAT-4201: Which definition of inside the FAF applies everywhere? Options: Cleared procedure's FAF, falling back to table or 5 nm / Runway-table FAF or 5 nm. Recommended: Procedure FAF (issue).
- YAAT-2722: Should hold entry re-add the clearance-limit fix to the route? Options: Do not re-add / Re-add but sequence independently of tick phase. Recommended: none.
- YAAT-3979: Does a DF leg after a large turn sequence abeam, or only once established or reached? Options: Only once established toward the fix or reached / Abeam as today. Recommended: Established (implied by the issue; aviation review).

### Cancel candidates

none

## Airport layout data and sidecars

### Cause groups

- **Sidecar loader null tolerance**: AirportSidecarLoader reads sections and entries with no null check. YAAT-2142, YAAT-3171
- **GeoJsonParser leniency and culture**: GeoJsonParser.ClassifyFeatures / SanitizeJson / number parsing and warnings. YAAT-2956, YAAT-2686, YAAT-573, YAAT-637
- **Snap index and bar seating stale nodes**: RunwayCrossingDetector edits nodes/edges that CoordinateIndex, lead-ins or snapshots still hold. YAAT-2117, YAAT-1459, YAAT-1340
- **OAK 15/33 and SFO runway geometry source**: Layout geometry disagrees with CIFP/navdata. YAAT-1284, YAAT-2021, YAAT-1306

### Duplicates

- Keep YAAT-2142, duplicate YAAT-3171. 2142: "a null entry inside one ... throws a NullReferenceException in AirportSidecarLoader" (lists ParkingAreas); 3171: "A null element inside a sidecar's parkingAreas list ... throws a NullReferenceException".

### Likely fixed

none

### Decide items

- YAAT-1284: Which source sets the layout runway extent and threshold, vNAS or CIFP? Options: CIFP thresholds override the layout / vNAS layout as drawn / CIFP only where layout has no displaced threshold data. Recommended: none.
- YAAT-1612: Is a junction arc between a ramp and a taxiway ramp? Options: Yes if either name is RAMP / Only if both. Recommended: none.
- YAAT-3829: Should the parser drop a coordinate far off the field with a warning? Options: Drop with warning / Keep and report upstream. Recommended: Drop with warning (check the live map first).

### Cancel candidates

none

## STT tuning

### Cause groups

- **Speech warm/swap status**: SpeechRecognitionService status is set unconditionally around PrewarmAsync/WarmAsync. YAAT-1673, YAAT-1674, YAAT-1733, YAAT-1732
- **Speech model install failures not surfaced**: SttModelCardViewModel.StateText / installer StatusMessage. YAAT-1694, YAAT-1732, YAAT-1634
- **CUDA backend replace or delete while loaded**: Installer and loader do not guard an in-use native set. YAAT-1629, YAAT-1633, YAAT-1760
- **ContextDecoder callsign resolution**: ContextDecoder.Callsign candidate selection and lead-ins. YAAT-1594, YAAT-1597, YAAT-1709, YAAT-1711
- **Phraseology templates for altitude and speed**: PhraseologyRules / PhraseologyMapper templates. YAAT-4038, YAAT-345, YAAT-226, YAAT-3878
- **Speech benchmark and eval tooling**: SttBenchRunner / sandbox runners measurement and fault reporting. YAAT-1718, YAAT-1737, YAAT-1723, YAAT-1555

### Duplicates

- Keep YAAT-1732, duplicate YAAT-1694. 1732: "A failed download (Failed: ...) shows only in the log, not on the model card"; 1694: "A failed or refused model download shows no text in the Settings > Speech model row". Carry 1694's GPU-to-CPU restart wording.

### Likely fixed

none

### Decide items

- YAAT-3878: When a clause is not understood, refuse the whole line or send the rest with a warning? Options: Refuse the line / Send the rest and warn. Recommended: none; issue names it as the owner's choice (speech fillers argue for warn).
- YAAT-3048: Confirm the aviation-review mapping of "contact NorCal departure [freq]" to CT before building. Options: Confirm as reviewed / Change mapping. Recommended: Confirm (issue: orchestrator decision open to owner).
- YAAT-1633: How is the Linux CUDA provider protected from a re-pin? Options: Hold a handle or shared lock until first recognizer / Installer refuses replace while a shared lock is held. Recommended: none.
- YAAT-1737: GPU benchmark rows off Windows: skip with a reason, or read VRAM via NVML? Options: Skip with reason / Read via nvidia-smi/NVML. Recommended: none; skip is the smaller change.
- YAAT-1629: Fix the LM-Kit uninstall refusal now, or wait for LM-Kit removal (YAAT-1574)? Options: Close as moot when 1574 lands / Fix now. Recommended: Decide with 1574's schedule; 1574 is open and LM-Kit is still referenced.

### Cancel candidates

none (YAAT-1629 would become moot only if YAAT-1574 lands; it has not)

## Scenarios, spawning and fleets

### Cause groups

- **Due spawns and phase-less aircraft against RunwayStartGate**: RunwayStartGate / RunwayOccupancy classification at spawn. YAAT-3600, YAAT-3601
- **Spawn path omits state the other paths set**: ScenarioLoader / ArrivalRouteResolver / RecordedAppliers drop fields. YAAT-2361, YAAT-3124, YAAT-2146

### Duplicates

none

### Likely fixed

none

### Decide items

- YAAT-3838: Which scenario initialization triggers besides SQALL/SNALL/SSALL/ARWY should run? Options: Run ADD at its time, warn on the rest / Warn on all others. Recommended: Run ADD (issue says likely); count verbs first.

### Cancel candidates

none

## Runway safety and solo scoring

### Cause groups

- **Runway occupancy lifetime of airborne and exiting aircraft**: RunwayOccupancy.ClassifyByPhase / ClassifyByPosition end or start a runway use at the wrong moment. YAAT-1369, YAAT-1336, YAAT-1474, YAAT-4249, YAAT-1971, YAAT-816, YAAT-3343, YAAT-1377
- **Solo evaluator keys on AssignedRunway and every aircraft**: SoloTrainingEvaluator.TryBuildState and pair loop. YAAT-1337, YAAT-826, YAAT-4270, YAAT-1226, YAAT-235, YAAT-1355
- **Low approach and option judged differently per judge**: RunwaySafetyAdvisor, SameRunwaySeparation and SoloTrainingEvaluator each decide. YAAT-1787, YAAT-1355, YAAT-1377
- **RunwaySafetyAdvisor gates and occupant filter**: WarnIfRunwayOccupied* context, stand-down and occupant tests. YAAT-818, YAAT-1218, YAAT-1480, YAAT-1481, YAAT-699
- **ASDE-X safety logic configuration and hold bars**: SimulationEngine.Asdex stores pushes unvalidated and rebuilds on a narrow key. YAAT-1490, YAAT-1498, YAAT-1502
- **ASDE-X roles per facility and runway pair**: AsdexRunwayUsers / LandedOnRunway / handover. YAAT-1497, YAAT-1582, YAAT-1610
- **Solo evaluation student-traffic filter**: Scoring has no notion of whose traffic it is. YAAT-4270, YAAT-4271, YAAT-4272, YAAT-1226

### Duplicates

- Keep YAAT-1369, duplicate YAAT-1336. 1369: "an airborne departure ... stops being a runway user at 400 ft AGL"; 1336: "A departure past 400 ft AGL that has not yet crossed the runway end or turned is not a phase occupant of any runway". Carry 1336's two DepartureRunway loose ends.

### Likely fixed

none

### Decide items

- YAAT-1333: Same-runway category fallback for a type missing from the FAA table? Options: Derive from profile weight/engines / Keep Category III. Recommended: Derive (issue).
- YAAT-1355: One departing-ahead CTO policy: apply the same 3-9-6.a warning and window to every preceding departure? Options: Same rule and projection window for all / Keep the 3-9-5 anticipation for ordinary departures. Recommended: none.
- YAAT-1610: Does ASDE-X keep CONVERGING in a two-arrival handover with no replacement alert? Options: Keep CONVERGING / Drop, matching vNAS. Recommended: Decide against the vNAS probe (issue).
- YAAT-1971: Do FoulingBar and HoldingAfterExitPhase judge against the exit's own bar? Options: Yes, as IsVacating does / Keep nearest-bar with the 200 ft cap. Recommended: Exit bar (consistency with YAAT-1930); aviation review.
- YAAT-4249: When does an exiting arrival stop counting as on the runway for a crossing release? Options: Once past the hold line / At exit-path start (today). Recommended: Past the hold line (issue cites 7110.65 3-10); aviation gate.
- YAAT-4270: Residual: do losses after transfer or before first contact score, and do positions below the student's own count? Options: Score only owned/tuned at time of loss / Include a grace window after transfer. Recommended: Map decisions 4-6, not settled; main rule already ruled 2026-12-26.
- YAAT-4271: Model the 3 NM en route exceptions now, or 5 NM flat for Center-worked pairs? Options: 5 NM flat / Model exceptions. Recommended: 5 NM flat first (smaller); owner.
- YAAT-4272: Residual: on-screen form of "not graded". Options: Mock with lanes, then pick. Recommended: Ask with a mock (ruled 2026-12-26).

### Cancel candidates

none

## SIDs, STARs and climb/descend via

### Cause groups

- **IFR 400 ft turn gate**: InitialClimbPhase.IfrTurnAglFloor measured from field elevation. YAAT-3536, YAAT-3537, YAAT-3925, YAAT-2652
- **InitialClimbPhase deferred turn release**: _deferredTurnApplied set on release paths. YAAT-1858, YAAT-3519, YAAT-2652
- **DepartureProcedurePhase leg flying (course, sequence, declination)**: Coded-leg steering and sequencing in DepartureProcedurePhase. YAAT-1483, YAAT-1795, YAAT-1798, YAAT-2446, YAAT-3961, YAAT-4029, YAAT-1836
- **Climb via stays or is dropped wrongly**: Only altitude handlers cancel a climb via; vector and hold paths leave it. YAAT-1479, YAAT-1824, YAAT-1822, YAAT-3104
- **SidViaMode early return in vertical planning**: FlightPhysics.UpdateDescentPlanning returns on SidViaMode and the climb scan leaves the old target. YAAT-1845, YAAT-1870
- **Revert capture on restated or capped crossings**: NavigationCommandHandler CFIX revert/speed-ceiling capture and OverlayPublishedRestrictions. YAAT-1765, YAAT-3944, YAAT-1395
- **Published altitudes read from the wrong or all transitions**: FlownSidLegs / ceiling judge read passed or unidentified transitions. YAAT-1826, YAAT-3981
- **ODP cancellation and altitude rules**: AltitudeRestrictionInForce and ODP cancel paths do not separate graphic ODP, textual ODP and SID. YAAT-1850, YAAT-1861, YAAT-3947
- **Textual ODP extractor and export data**: tools/odp/build_textual_odps.py attributes words to the wrong group or writes false for unset. YAAT-3929, YAAT-3969, YAAT-3887, YAAT-3934
- **ODP runtime resolution**: OdpRouteResolver / ProcedureLegResolver / OdpAirport.ClausesFor / ResolveClimbCeiling. YAAT-3910, YAAT-3986, YAAT-3991, YAAT-3994, YAAT-3982

### Duplicates

- Keep YAAT-3925, duplicate YAAT-3536. 3925: "the sim's gate that starts DepartureProcedurePhase ... is field elevation + 400 ft"; 3536: "InitialClimbPhase.ArmTurnGate / TurnGateReached put the IFR turn gate at 400 ft above _fieldElevation".
- Keep YAAT-1850, duplicate YAAT-1861. 1850: "a CTO with an altitude (a maintain) on a graphic ODP drops the ODP's published obstacle altitudes"; 1861: "If an (OBSTACLE) procedure with such a leg reaches this phase, a controller altitude must not lift its window". Carry 1861's coded-leg site.

### Likely fixed

none

### Decide items

- YAAT-1479: What altitude does a climb-via aircraft vectored off the SID keep? Options: Present altitude / Climb-via top / Last cleared crossing altitude. Recommended: none; aviation ruling.
- YAAT-1824: What does a HOLD without an altitude do to a climb via in force? Options: Cancel the via, hold present altitude / Keep climbing to the via top. Recommended: none; aviation ruling.
- YAAT-1857: Bare CFIX to a fix off the route while vectored: refuse, or keep heading with crossing pending? Options: Refuse "not on our route" / Keep heading, crossing pending. Recommended: Either, never a direct-to (issue); note the large at-risk test set.
- YAAT-1871: Does an abandoned coded-leg CFIX apply its altitude revert? Options: Same revert as sequencing / New lateral clearance governs. Recommended: none.
- YAAT-2652: Hold a DCT/OC turn in InitialClimbPhase until the 400 ft gate? Options: Hold until the gate / Turn at once (today). Recommended: Hold (issue cites 7110.65 4-3-2); owner rules.
- YAAT-2861: After DVXM ends before a lower CFIX crossing, may the aircraft speed up briefly? Options: Target no faster than held / Keep. Recommended: No speed-up (matches the stated ruling).
- YAAT-3947: Does an altitude below a published ODP altitude cancel a textual ODP, given ODP altitudes cannot be cancelled (YAAT-1850, AIM 5-2-9.h.11)? Options: Cancel per 5-2-9.h.3 for textual ODPs only / Keep in force per h.11. Recommended: none; ask aviation-sim-expert for 1850, 1861 and 3947 together.
- YAAT-3991: Is an ODP ALL clause appended to runway clauses or only a fallback? Options: Append when it adds a hold at a shared last fix / Fallback only. Recommended: none; survey other airports, aviation review.
- YAAT-3994: What does a textual ODP with no altitude given climb to? Options: Crossing or MEA floor / Type ceiling / Refuse and ask for altitude. Recommended: Crossing/floor (ResolveClimbCeiling ignores them today).
- YAAT-3981: Busted climb-via floor: finish the climb to the floor, or round? Options: Finish to the floor / Round and level. Recommended: none.
- YAAT-3982: After a destination amendment, which destination picks the ODP sector? Options: Client carries ClearedDestination / Amendment re-clears destination (needs aviation ruling). Recommended: Carry ClearedDestination.

### Cancel candidates

none

## DOC DRIFT

none found (no subsystem doc was compared against code).

## TASK INDEX GAP

none: this was a backlog triage, not a code task with one Task Index row.

## MISSING ENTRY POINT

none

## JSON

```json
{"groups":[{"project":"Speed control and performance limits","name":"Static takeoff and ground acceleration data","cause":"Takeoff-roll behaviour keys on per-type profile data most types lack (groundAccelRate, staticRunUpSeconds, IsHeavy)","ids":["YAAT-3030","YAAT-3503","YAAT-3435"]},{"project":"Speed control and performance limits","name":"AircraftProfileDatabase sibling and override gaps","cause":"Profile lookup borrows another type or an override-only entry","ids":["YAAT-3441","YAAT-3503","YAAT-1956"]},{"project":"Speed control and performance limits","name":"Wrong or borrowed rows in AircraftProfiles.json","cause":"Profile JSON data is corrupt, zero, borrowed or flat","ids":["YAAT-3031","YAAT-560","YAAT-1917","YAAT-1956","YAAT-1584","YAAT-3975"]},{"project":"Speed control and performance limits","name":"Speed envelope and Mach limits","cause":"Class Vmo/Mmo figures and ApplyMach / ProfileScheduleFloor judge limits without per-type data","ids":["YAAT-1916","YAAT-1917","YAAT-1957","YAAT-1810","YAAT-3105"]},{"project":"Speed control and performance limits","name":"FlightPhysics speed planner lead and lookahead","cause":"UpdateSpeedPlanning / PlanFixSpeed timing and ceilings","ids":["YAAT-1684","YAAT-2740"]},{"project":"Speed control and performance limits","name":"FinalApproachPhase configuration stages ignore assigned or released speed","cause":"FinalApproachPhase.OnStart runs TickPreConfigurationStages / latches _spacingCeilingKts without checking HasExplicitSpeedCommand","ids":["YAAT-3763","YAAT-3765"]},{"project":"Speed control and performance limits","name":"Approach-chain crossing speed lifecycle","cause":"ApproachNavigationPhase fixes carry crossing stamps that no cancel path on the route reaches","ids":["YAAT-3717","YAAT-3719"]},{"project":"Speed control and performance limits","name":"Climb rate and ceiling data","cause":"Climb rate has no decay or ceiling for some types","ids":["YAAT-3975","YAAT-3976"]},{"project":"Server: coordination, auto-accept and auto-track","name":"Departure auto-track and coordination mark lifecycle","cause":"AircraftTrack flags (AirportAutoTrackConsumed, RemoveCoordinationAtFloor) not set or cleared on every path","ids":["YAAT-3258","YAAT-2848","YAAT-3035"]},{"project":"Approaches and holds","name":"InterceptCoursePhase capture, ceiling and timeout","cause":"InterceptCoursePhase uses one lead, one flat timeout and a ceiling without the wind additive","ids":["YAAT-3754","YAAT-3778","YAAT-3791","YAAT-3793","YAAT-2424"]},{"project":"Approaches and holds","name":"Approach clearance rebuild and deferred clearance","cause":"CommandDispatcher / ApplyApproachClearance rebuild paths lose or keep state","ids":["YAAT-2305","YAAT-2309","YAAT-1854","YAAT-3163"]},{"project":"Approaches and holds","name":"Approach altitude floors across phases and rebuilds","cause":"ApproachNavigationPhase reads restrictions from the running phase only","ids":["YAAT-3420","YAAT-2309"]},{"project":"Approaches and holds","name":"S-turn resume during approach","cause":"PatternCommandHandler.TryMakeSTurns resume drops the intercept or skips fix sequencing","ids":["YAAT-3727","YAAT-3728"]},{"project":"Approaches and holds","name":"Holding speed and leg timing","cause":"HoldingPatternPhase.HoldingTargetSpeed / install-time leg length","ids":["YAAT-4200","YAAT-2068"]},{"project":"Approaches and holds","name":"Hold entry, hold end and route state","cause":"HoldingPatternPhase clears and re-adds the route (OnStart, EndHold)","ids":["YAAT-3205","YAAT-2722","YAAT-2362","YAAT-2235","YAAT-2069","YAAT-1854"]},{"project":"Approaches and holds","name":"Go-around and missed approach dispatch","cause":"GoAroundPhase / missed-approach trigger and GA fold paths differ","ids":["YAAT-3726","YAAT-3759","YAAT-3774","YAAT-4201"]},{"project":"Airport layout data and sidecars","name":"Sidecar loader null tolerance","cause":"AirportSidecarLoader reads sections and entries with no null check","ids":["YAAT-2142","YAAT-3171"]},{"project":"Airport layout data and sidecars","name":"GeoJsonParser leniency and culture","cause":"GeoJsonParser.ClassifyFeatures / SanitizeJson / number parsing and warnings","ids":["YAAT-2956","YAAT-2686","YAAT-573","YAAT-637"]},{"project":"Airport layout data and sidecars","name":"Snap index and bar seating stale nodes","cause":"RunwayCrossingDetector edits nodes/edges that CoordinateIndex, lead-ins or snapshots still hold","ids":["YAAT-2117","YAAT-1459","YAAT-1340"]},{"project":"Airport layout data and sidecars","name":"OAK 15/33 and SFO runway geometry source","cause":"Layout geometry disagrees with CIFP/navdata","ids":["YAAT-1284","YAAT-2021","YAAT-1306"]},{"project":"STT tuning","name":"Speech warm/swap status","cause":"SpeechRecognitionService status is set unconditionally around PrewarmAsync/WarmAsync","ids":["YAAT-1673","YAAT-1674","YAAT-1733","YAAT-1732"]},{"project":"STT tuning","name":"Speech model install failures not surfaced","cause":"SttModelCardViewModel.StateText / installer StatusMessage","ids":["YAAT-1694","YAAT-1732","YAAT-1634"]},{"project":"STT tuning","name":"CUDA backend replace or delete while loaded","cause":"Installer and loader do not guard an in-use native set","ids":["YAAT-1629","YAAT-1633","YAAT-1760"]},{"project":"STT tuning","name":"ContextDecoder callsign resolution","cause":"ContextDecoder.Callsign candidate selection and lead-ins","ids":["YAAT-1594","YAAT-1597","YAAT-1709","YAAT-1711"]},{"project":"STT tuning","name":"Phraseology templates for altitude and speed","cause":"PhraseologyRules / PhraseologyMapper templates","ids":["YAAT-4038","YAAT-345","YAAT-226","YAAT-3878"]},{"project":"STT tuning","name":"Speech benchmark and eval tooling","cause":"SttBenchRunner / sandbox runners measurement and fault reporting","ids":["YAAT-1718","YAAT-1737","YAAT-1723","YAAT-1555"]},{"project":"Scenarios, spawning and fleets","name":"Due spawns and phase-less aircraft against RunwayStartGate","cause":"RunwayStartGate / RunwayOccupancy classification at spawn","ids":["YAAT-3600","YAAT-3601"]},{"project":"Scenarios, spawning and fleets","name":"Spawn path omits state the other paths set","cause":"ScenarioLoader / ArrivalRouteResolver / RecordedAppliers drop fields","ids":["YAAT-2361","YAAT-3124","YAAT-2146"]},{"project":"Runway safety and solo scoring","name":"Runway occupancy lifetime of airborne and exiting aircraft","cause":"RunwayOccupancy.ClassifyByPhase / ClassifyByPosition end or start a runway use at the wrong moment","ids":["YAAT-1369","YAAT-1336","YAAT-1474","YAAT-4249","YAAT-1971","YAAT-816","YAAT-3343","YAAT-1377"]},{"project":"Runway safety and solo scoring","name":"Solo evaluator keys on AssignedRunway and every aircraft","cause":"SoloTrainingEvaluator.TryBuildState and pair loop","ids":["YAAT-1337","YAAT-826","YAAT-4270","YAAT-1226","YAAT-235","YAAT-1355"]},{"project":"Runway safety and solo scoring","name":"Low approach and option judged differently per judge","cause":"RunwaySafetyAdvisor, SameRunwaySeparation and SoloTrainingEvaluator each decide","ids":["YAAT-1787","YAAT-1355","YAAT-1377"]},{"project":"Runway safety and solo scoring","name":"RunwaySafetyAdvisor gates and occupant filter","cause":"WarnIfRunwayOccupied* context, stand-down and occupant tests","ids":["YAAT-818","YAAT-1218","YAAT-1480","YAAT-1481","YAAT-699"]},{"project":"Runway safety and solo scoring","name":"ASDE-X safety logic configuration and hold bars","cause":"SimulationEngine.Asdex stores pushes unvalidated and rebuilds on a narrow key","ids":["YAAT-1490","YAAT-1498","YAAT-1502"]},{"project":"Runway safety and solo scoring","name":"ASDE-X roles per facility and runway pair","cause":"AsdexRunwayUsers / LandedOnRunway / handover","ids":["YAAT-1497","YAAT-1582","YAAT-1610"]},{"project":"Runway safety and solo scoring","name":"Solo evaluation student-traffic filter","cause":"Scoring has no notion of whose traffic it is","ids":["YAAT-4270","YAAT-4271","YAAT-4272","YAAT-1226"]},{"project":"SIDs, STARs and climb/descend via","name":"IFR 400 ft turn gate","cause":"InitialClimbPhase.IfrTurnAglFloor measured from field elevation","ids":["YAAT-3536","YAAT-3537","YAAT-3925","YAAT-2652"]},{"project":"SIDs, STARs and climb/descend via","name":"InitialClimbPhase deferred turn release","cause":"_deferredTurnApplied set on release paths","ids":["YAAT-1858","YAAT-3519","YAAT-2652"]},{"project":"SIDs, STARs and climb/descend via","name":"DepartureProcedurePhase leg flying (course, sequence, declination)","cause":"Coded-leg steering and sequencing in DepartureProcedurePhase","ids":["YAAT-1483","YAAT-1795","YAAT-1798","YAAT-2446","YAAT-3961","YAAT-4029","YAAT-1836"]},{"project":"SIDs, STARs and climb/descend via","name":"Climb via stays or is dropped wrongly","cause":"Only altitude handlers cancel a climb via; vector and hold paths leave it","ids":["YAAT-1479","YAAT-1824","YAAT-1822","YAAT-3104"]},{"project":"SIDs, STARs and climb/descend via","name":"SidViaMode early return in vertical planning","cause":"FlightPhysics.UpdateDescentPlanning returns on SidViaMode and the climb scan leaves the old target","ids":["YAAT-1845","YAAT-1870"]},{"project":"SIDs, STARs and climb/descend via","name":"Revert capture on restated or capped crossings","cause":"NavigationCommandHandler CFIX revert/speed-ceiling capture and OverlayPublishedRestrictions","ids":["YAAT-1765","YAAT-3944","YAAT-1395"]},{"project":"SIDs, STARs and climb/descend via","name":"Published altitudes read from the wrong or all transitions","cause":"FlownSidLegs / ceiling judge read passed or unidentified transitions","ids":["YAAT-1826","YAAT-3981"]},{"project":"SIDs, STARs and climb/descend via","name":"ODP cancellation and altitude rules","cause":"AltitudeRestrictionInForce and ODP cancel paths do not separate graphic ODP, textual ODP and SID","ids":["YAAT-1850","YAAT-1861","YAAT-3947"]},{"project":"SIDs, STARs and climb/descend via","name":"Textual ODP extractor and export data","cause":"tools/odp/build_textual_odps.py attributes words to the wrong group or writes false for unset","ids":["YAAT-3929","YAAT-3969","YAAT-3887","YAAT-3934"]},{"project":"SIDs, STARs and climb/descend via","name":"ODP runtime resolution","cause":"OdpRouteResolver / ProcedureLegResolver / OdpAirport.ClausesFor / ResolveClimbCeiling","ids":["YAAT-3910","YAAT-3986","YAAT-3991","YAAT-3994","YAAT-3982"]}],"duplicates":[{"keep":"YAAT-3925","dups":["YAAT-3536"],"evidence":"3925: \"the sim's gate that starts DepartureProcedurePhase ... is field elevation + 400 ft\"; 3536: \"InitialClimbPhase.ArmTurnGate / TurnGateReached put the IFR turn gate at 400 ft above _fieldElevation\"."},{"keep":"YAAT-3147","dups":["YAAT-1886"],"evidence":"Cross-project (Approaches and holds / Backlog). 3147: \"VerticalSpeed stays 0 while ApproachNavigationPhase moves the altitude\"; 1886: \"VerticalSpeed reads 0 on a pre-FAF continuous descent\". Carry 1886's fix recipe (DesiredVerticalRate on the glidepath branch) into 3147."},{"keep":"YAAT-2142","dups":["YAAT-3171"],"evidence":"2142: \"a null entry inside one ... throws a NullReferenceException in AirportSidecarLoader\" (lists ParkingAreas); 3171: \"A null element inside a sidecar's parkingAreas list ... throws a NullReferenceException\"."},{"keep":"YAAT-1850","dups":["YAAT-1861"],"evidence":"1850: \"a CTO with an altitude (a maintain) on a graphic ODP drops the ODP's published obstacle altitudes\"; 1861: \"If an (OBSTACLE) procedure with such a leg reaches this phase, a controller altitude must not lift its window\". Carry 1861's coded-leg site."},{"keep":"YAAT-1369","dups":["YAAT-1336"],"evidence":"1369: \"an airborne departure ... stops being a runway user at 400 ft AGL\"; 1336: \"A departure past 400 ft AGL that has not yet crossed the runway end or turned is not a phase occupant of any runway\". Carry 1336's two DepartureRunway loose ends."},{"keep":"YAAT-1732","dups":["YAAT-1694"],"evidence":"1732: \"A failed download (Failed: ...) shows only in the log, not on the model card\"; 1694: \"A failed or refused model download shows no text in the Settings > Speech model row\". Carry 1694's GPU-to-CPU restart wording."},{"keep":"YAAT-853","dups":["YAAT-3030"],"evidence":"Cross-project (Backlog / Speed control). 853: \"A Super or one of those heavies counts as eligible for a rolling takeoff\"; 3030: \"Give the A388 and every CWT A-D type a standing start ... (A388 rolls today)\". LineUpPhase.cs:934 still returns true for a null profile. Move 3030's A388-profile ask to YAAT-490."}],"fixed":[{"id":"YAAT-1051","evidence":"Commit 4a00513fe \"fix: end speed control at the FAF when it is closer than 5 NM\" (YAAT-3520, Done, \"Landed 4a00513fe\"). src/Yaat.Sim/Commands/FlightCommandHandler.cs InsideFinalGate (about :569-590) judges FinalApproachFix.SpeedAdjustLimitNm = min(published FAF, 5 NM); RefuseInsideFinalGate (about :609) words it by that limit. tests/Yaat.Sim.Tests/SpeedAdjustWindowTests.cs added. YAAT-3470 had been closed into 1051 on 2026-12-08, so 1051 can close against 3520. The two-wordings remark in 1051 was not re-checked."}],"decide":[{"id":"YAAT-1397","question":"Should an unloaded aircraft table throw or only log in AircraftCategorization.Categorize?","options":["Throw when tables are unloaded; keep Jet for unknown types","Error log and keep Jet"],"recommended":"Throw (the issue says the silent default hid a test failure)"},{"id":"YAAT-1810","question":"What does a maneuver resume to when the standing speed is an or-greater/or-less bound?","options":["Type default speed clamped within the bound","Keep pinning at the bound"],"recommended":"Within the bound (issue); aviation call first"},{"id":"YAAT-3516","question":"Which heavies get the 91.117(d) minimum-safe-speed waiver, and at what speeds?","options":["Listed types with sourced per-type speeds","All CWT A-D above a weight rule","No waiver"],"recommended":"none favoured; aviation review"},{"id":"YAAT-3719","question":"Does a controller crossing speed on the approach chain end at its fix and the assigned speed resume?","options":["Ends at the fix, assigned speed resumes","Crossing speed stands after the fix"],"recommended":"none stated; the title's \"end at the fix under an ATC speed\" points to resume; aviation review"},{"id":"YAAT-1868","question":"Should planned climbs to a far fix be at least the profile rate?","options":["max(profile, needed), capped at twice standard","Keep gentle rate"],"recommended":"max(profile, needed) (issue, AIM 4-4-10)"},{"id":"YAAT-1946","question":"What caps holding speed at altitude?","options":["Lower of AIM cap and SMAX at the holding altitude","Lower of AIM cap and Vmo band"],"recommended":"AIM cap vs SMAX (issue)"},{"id":"YAAT-1584","question":"What source sets Vr for types whose FAS comes from the ACD?","options":["Scale Vr with the ACD correction","Per-type sourced override","Leave profile Vr"],"recommended":"none; issue asks to count affected types first"},{"id":"YAAT-3258","question":"Does parking a ghost datablock consume the airport auto-track? (reproduce first)","options":["Park consumes it, as DROP does","Allow re-acquire"],"recommended":"Consume (parity with YAAT-3249)"},{"id":"YAAT-1854","question":"What do HOLD, or a different approach, do to a pending deferred approach clearance?","options":["Hold flown, clearance stands for after the hold","Hold cancels the clearance"],"recommended":"none; aviation ruling"},{"id":"YAAT-2069","question":"APT in a clearance-limit hold with a runway already assigned at the new airport: which wins?","options":["End the hold and fly the direct","Keep the hold"],"recommended":"none stated"},{"id":"YAAT-2068","question":"Do leg length and holding speed follow the altitude in force each circuit?","options":["Leg at next outbound turn, speed at once","Fixed at entry"],"recommended":"Follow (issue, AIM 5-3-8.j)"},{"id":"YAAT-2235","question":"What does a same-field IFR departure do after takeoff under the route-end hold? (reproduce first)","options":["Fly the route and expect vectors","Hold over the field"],"recommended":"none; aviation review"},{"id":"YAAT-2362","question":"Does a fix on a SID's pending route count as on the route for HOLDP (and DEPART)?","options":["Yes","Live route only"],"recommended":"none"},{"id":"YAAT-3793","question":"Overshoot report when a crossing precedes the join: watch it in ApproachNavigationPhase, or keep that chain on the uncapped lead?","options":["Watch in ApproachNavigationPhase","Uncapped lead and advisory only"],"recommended":"Watch it (keeps the existing owner ruling's scope)"},{"id":"YAAT-4201","question":"Which definition of inside the FAF applies everywhere?","options":["Cleared procedure's FAF, falling back to table or 5 nm","Runway-table FAF or 5 nm"],"recommended":"Procedure FAF (issue)"},{"id":"YAAT-2722","question":"Should hold entry re-add the clearance-limit fix to the route?","options":["Do not re-add","Re-add but sequence independently of tick phase"],"recommended":"none"},{"id":"YAAT-3979","question":"Does a DF leg after a large turn sequence abeam, or only once established or reached?","options":["Only once established toward the fix or reached","Abeam as today"],"recommended":"Established (implied by the issue; aviation review)"},{"id":"YAAT-1284","question":"Which source sets the layout runway extent and threshold, vNAS or CIFP?","options":["CIFP thresholds override the layout","vNAS layout as drawn","CIFP only where layout has no displaced threshold data"],"recommended":"none"},{"id":"YAAT-1612","question":"Is a junction arc between a ramp and a taxiway ramp?","options":["Yes if either name is RAMP","Only if both"],"recommended":"none"},{"id":"YAAT-3829","question":"Should the parser drop a coordinate far off the field with a warning?","options":["Drop with warning","Keep and report upstream"],"recommended":"Drop with warning (check the live map first)"},{"id":"YAAT-3878","question":"When a clause is not understood, refuse the whole line or send the rest with a warning?","options":["Refuse the line","Send the rest and warn"],"recommended":"none; issue names it as the owner's choice (speech fillers argue for warn)"},{"id":"YAAT-3048","question":"Confirm the aviation-review mapping of \"contact NorCal departure [freq]\" to CT before building.","options":["Confirm as reviewed","Change mapping"],"recommended":"Confirm (issue: orchestrator decision open to owner)"},{"id":"YAAT-1633","question":"How is the Linux CUDA provider protected from a re-pin?","options":["Hold a handle or shared lock until first recognizer","Installer refuses replace while a shared lock is held"],"recommended":"none"},{"id":"YAAT-1737","question":"GPU benchmark rows off Windows: skip with a reason, or read VRAM via NVML?","options":["Skip with reason","Read via nvidia-smi/NVML"],"recommended":"none; skip is the smaller change"},{"id":"YAAT-1629","question":"Fix the LM-Kit uninstall refusal now, or wait for LM-Kit removal (YAAT-1574)?","options":["Close as moot when 1574 lands","Fix now"],"recommended":"Decide with 1574's schedule; 1574 is open and LM-Kit is still referenced"},{"id":"YAAT-3838","question":"Which scenario initialization triggers besides SQALL/SNALL/SSALL/ARWY should run?","options":["Run ADD at its time, warn on the rest","Warn on all others"],"recommended":"Run ADD (issue says likely); count verbs first"},{"id":"YAAT-1333","question":"Same-runway category fallback for a type missing from the FAA table?","options":["Derive from profile weight/engines","Keep Category III"],"recommended":"Derive (issue)"},{"id":"YAAT-1355","question":"One departing-ahead CTO policy: apply the same 3-9-6.a warning and window to every preceding departure?","options":["Same rule and projection window for all","Keep the 3-9-5 anticipation for ordinary departures"],"recommended":"none"},{"id":"YAAT-1610","question":"Does ASDE-X keep CONVERGING in a two-arrival handover with no replacement alert?","options":["Keep CONVERGING","Drop, matching vNAS"],"recommended":"Decide against the vNAS probe (issue)"},{"id":"YAAT-1971","question":"Do FoulingBar and HoldingAfterExitPhase judge against the exit's own bar?","options":["Yes, as IsVacating does","Keep nearest-bar with the 200 ft cap"],"recommended":"Exit bar (consistency with YAAT-1930); aviation review"},{"id":"YAAT-4249","question":"When does an exiting arrival stop counting as on the runway for a crossing release?","options":["Once past the hold line","At exit-path start (today)"],"recommended":"Past the hold line (issue cites 7110.65 3-10); aviation gate"},{"id":"YAAT-4270","question":"Residual: do losses after transfer or before first contact score, and do positions below the student's own count?","options":["Score only owned/tuned at time of loss","Include a grace window after transfer"],"recommended":"Map decisions 4-6, not settled; main rule already ruled 2026-12-26"},{"id":"YAAT-4271","question":"Model the 3 NM en route exceptions now, or 5 NM flat for Center-worked pairs?","options":["5 NM flat","Model exceptions"],"recommended":"5 NM flat first (smaller); owner"},{"id":"YAAT-4272","question":"Residual: on-screen form of \"not graded\".","options":["Mock with lanes, then pick"],"recommended":"Ask with a mock (ruled 2026-12-26)"},{"id":"YAAT-1479","question":"What altitude does a climb-via aircraft vectored off the SID keep?","options":["Present altitude","Climb-via top","Last cleared crossing altitude"],"recommended":"none; aviation ruling"},{"id":"YAAT-1824","question":"What does a HOLD without an altitude do to a climb via in force?","options":["Cancel the via, hold present altitude","Keep climbing to the via top"],"recommended":"none; aviation ruling"},{"id":"YAAT-1857","question":"Bare CFIX to a fix off the route while vectored: refuse, or keep heading with crossing pending?","options":["Refuse \"not on our route\"","Keep heading, crossing pending"],"recommended":"Either, never a direct-to (issue); note the large at-risk test set"},{"id":"YAAT-1871","question":"Does an abandoned coded-leg CFIX apply its altitude revert?","options":["Same revert as sequencing","New lateral clearance governs"],"recommended":"none"},{"id":"YAAT-2652","question":"Hold a DCT/OC turn in InitialClimbPhase until the 400 ft gate?","options":["Hold until the gate","Turn at once (today)"],"recommended":"Hold (issue cites 7110.65 4-3-2); owner rules"},{"id":"YAAT-2861","question":"After DVXM ends before a lower CFIX crossing, may the aircraft speed up briefly?","options":["Target no faster than held","Keep"],"recommended":"No speed-up (matches the stated ruling)"},{"id":"YAAT-3947","question":"Does an altitude below a published ODP altitude cancel a textual ODP, given ODP altitudes cannot be cancelled (YAAT-1850, AIM 5-2-9.h.11)?","options":["Cancel per 5-2-9.h.3 for textual ODPs only","Keep in force per h.11"],"recommended":"none; ask aviation-sim-expert for 1850, 1861 and 3947 together"},{"id":"YAAT-3991","question":"Is an ODP ALL clause appended to runway clauses or only a fallback?","options":["Append when it adds a hold at a shared last fix","Fallback only"],"recommended":"none; survey other airports, aviation review"},{"id":"YAAT-3994","question":"What does a textual ODP with no altitude given climb to?","options":["Crossing or MEA floor","Type ceiling","Refuse and ask for altitude"],"recommended":"Crossing/floor (ResolveClimbCeiling ignores them today)"},{"id":"YAAT-3981","question":"Busted climb-via floor: finish the climb to the floor, or round?","options":["Finish to the floor","Round and level"],"recommended":"none"},{"id":"YAAT-3982","question":"After a destination amendment, which destination picks the ODP sector?","options":["Client carries ClearedDestination","Amendment re-clears destination (needs aviation ruling)"],"recommended":"Carry ClearedDestination"}],"cancel":[]}
```
