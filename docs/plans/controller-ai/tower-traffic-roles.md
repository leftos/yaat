# Tower traffic roles: who is departing, arriving or staying in the pattern

Design for YAAT-4206 (AI Tower hands a departure to departure control about 1/2 mile past the runway end; minimal LocalBrain), after seven fix rounds each found another case where "is it arriving?" was inferred wrongly from the phase list. The owner asked to zoom out and rethink it.

## Why the inference keeps failing

`TowerCabPhases.IsArriving` answers two questions from the phase list: which side of the runway the aircraft is on (a physical event: liftoff, touchdown, threshold crossing), and whether the tower keeps it or transfers it afterwards (what the controller said: the departure instruction, the pattern, the option's climb-out). The phase list describes the flight path and is rebuilt at many sites (new PhaseList, Phases.Clear, Phases = null), so each rebuild loses the evidence: a cleared chain, a lingering ActiveApproach, the pattern-exit legs, a 360, a 360 on the exit leg (ClonePatternPhase has no PatternExitPhase branch). `TowerCabPhases.IsArrivalSide` and `SituationClassifier` already disagree on `PatternExitPhase`.

## What the FAA references say (aviation consult)

7110.65 never defines departure or arrival as a role; it says when an aircraft at the runway switches: 3-8-2 (touch-and-go at touchdown, stop-and-go at the complete stop, low approach at threshold crossing, thereafter departing) and 4-8-12 (practice approaches: arriving until touchdown or threshold; climb-out instructions before final descent). Turns, 360s, 270s, S-turns, extended downwinds and the current leg never change the role (3-8-1, AIM 4-3-5). A pattern-exit departure is a departure from its takeoff clearance, not pattern traffic (P/CG CLOSED TRAFFIC; AIM 4-3-3). A closed-traffic aircraft becomes an arrival again when it is sequenced or cleared for its next landing or option, not when it turns base (a convention; 7110.65 is silent). A transition is transient throughout. Who owns communications is separate and changes only at a transfer (2-1-17a; 3-9-3b.1 "about 1/2 mile beyond the runway end ... provided further communication with you is not required"). Owner ruling on VFR departures (on YAAT-4218): "VFR departures stay with the tower while in the tower's delegated airspace . if they want flight following they'll be told to contact departure once near the edge of the airspace after a successful radar handoff , or to a neighboring tower . if they don't want flight following they are told to squawk vfr and change to advisory, and they will stay on advisory until reaching B/C/D airspace again and need to talk to a tower ."

Events a simulator must record: the takeoff clearance and its departure instruction; liftoff; closed traffic approved or ended; a landing-type clearance or sequence (cleared to land, option, touch-and-go, stop-and-go, low approach); the option flown; runway events (touchdown, complete stop, low-approach threshold crossing, clear of the runway); a go-around or missed approach; climb-out instructions; VFR flight-following status; the transfer of communications; surface-area entry and exit; the spawn role.

## Alternatives

- **A. A persisted role enum (Departure / Pattern / Arrival / None) written where intent changes.** Snapshotted, rebuilt exactly on replay. Fails where the role flips at a runway event, not a command: options and low approaches need the runway events to write the role and decide Departure or Pattern a second time, which is what rounds 4-6 kept patching; a missed writer leaves a stale role; the pattern exit still needs a "not due yet" sub-state.
- **B. Derive the role from the clearances the aircraft holds** (departure clearance, ActiveApproach, landing clearance, pattern direction, moved off PhaseList with an issue order). Reflects exactly what the pilot was told, but those fields have dozens of writers today (a large refactor of approach, pattern auto-cycle and go-around code), and choosing between coexisting clearances is still inference (a lingering ActiveApproach was round 5's bug).
- **C (recommended by the oracle). Store the controller's plan for after the runway, and latch runway events separately.** A runway-event latch written only at the physical event (LiftoffRunway as a plain fact never cleared; a runway-operation counter; a new low-approach threshold-crossing event, missing today). A snapshotted `TowerPlan` on the aircraft written only where the controller states intent: AfterRunway (Transfer, Keep, FullStop), TransferAt (RunwayEndHalfMile, ExitHeading, PastThreshold), the runway, and the operation count it was written at. One hook in `CommandDispatcher.ApplyCommand` classifies every command through an exhaustive switch over `CanonicalCommandType` (a new command left unclassified fails the build), plus the named non-command writers (the go-around installer shared by GA and the automatic go-around, spawn paths, the pattern exit's completion). The role is a pure function of the plan, the runway-operation count, on-ground and the tuned position; readers (the AI Tower's hand-to-departure rule, the pilot's airborne check-in) keep their own policy (IFR, category, the military 2,500 ft rule, the 10 NM radius). It removes IsArriving, IsFlyingAPatternExit, IsOnAPatternExitLeg, ClearLiftoffRunwayOnArrival, WasArriving, the nine approach-clearance clears, IsClosedTraffic, DepartureWatch, WatchedLiftoff and RearmForANewLiftoff. Failure mode: a missed writer, limited because the dangerous direction (a stale Transfer) is still guarded by the readers (tuned to radar, on the ground, 10 NM).
- **D. Today's approach, centralised in one phase classifier.** Not recommended: it fails where the rebuild sites throw the evidence away.

The oracle's strongest disagreement with the orchestrator's first position (A): the option clearance cannot decide the role, since it is given while arriving and the climb-out's role is decided by the climb-out instruction or pattern intent and switches at the runway event; storing the plan at clearance time and letting runway events only count keeps every decision in one place.

## Case table (expected role over time; C against today)

| Case | Expected | C | Today |
|---|---|---|---|
| IFR CTO: runway heading, heading, SID, RV-SID | Departure; due 0.5 NM clear; transferred | yes | yes (latched) |
| Chain cleared just past the runway (FH, CFIX, HOLD) | Departure stays | yes | yes via LiftoffRunway |
| Closed traffic (MLT/MRT) | Pattern every lap; cleared to land: Arrival; landed: none | yes (Keep) | yes on pattern phases; an FH vector on IFR pattern work makes it transferable |
| Touch-and-go, stop-and-go or option (VFR operations) | Pattern; kept by the tower | yes (Keep) | yes |
| IFR low approach off an instrument approach | Arrival, Departure at the threshold, transferred | yes (new event) | never transferred |
| Second approach clearance while ActiveApproach lingers | Departure to Arrival | yes (new stamp) | yes (nine clear sites) |
| IFR low approach climb-out after being brought back | transferred, Arrival, transferred again | yes | yes (count re-arm) |
| IFR CTO MRC/MRD | Departure, not due on the legs, due on the exit heading | yes (ExitHeading) | yes (round 6) |
| 360 or S-turns on the exit's upwind/crosswind | unchanged | yes | yes, via a hand list (round 7) |
| 360 on the exit leg | unchanged; due on the exit heading | yes, with the ClonePatternPhase fix | round-7 bug |
| VFR pattern exit, or VFR CTO | Departure, kept by the tower until FCA/CT (owner's VFR ruling) | yes (reader filter) | checks in with radar once the exit completes |
| Full stop | Arrival, touchdown, none (surface) | yes | yes |
| VFR go-around or pattern re-entry | Arrival to Pattern | yes | yes |
| IFR missed approach | Arrival, then Departure once past the landing threshold | yes, once also 1/2 mile clear (PastThreshold) | never transferred |
| Leaves the pattern VFR (FH out, then FCA) | Pattern until FCA/CT, then none | yes | FH clears phases; the pilot may call radar early |
| VFR transition | none (tower's only by tuned position) | same | same |
| Airborne spawn | none, or what its preset command writes | yes | yes |
| Rewind, snapshot restore, brain reset | restored from the aircraft | yes | yes |

A keep plan remembers closed traffic itself (`TowerPlan.ClosedTraffic`): `Assigned` when it was given on its own (`MLT`, `CTO MLT`) or has been flown, `WithClearance` while the clearance it came with (`LA MLT`) is still to be flown. A later bare `LA` keeps an assigned circuit and replaces a clearance's; an approach clearance that rebuilds the arrival ends both. Amending a flight plan to VFR writes the plan `CIFR` writes.

## Steps (recommended C, under YAAT-4206 on feat/controller-ai; nothing has shipped, so the inference is replaced, not landed first)

1. Settle the case table with the owner's open questions (below).
2. Add the state: the runway-event latch (with the low-approach threshold crossing), TowerPlan, the snapshot round trip, and RoleOf as a pure function with a table-driven test over the case table.
3. Add the writers: the ApplyCommand hook with the exhaustive classification, plus the named non-command writers; one test per writer.
4. Switch the readers (HandToDepartureRule, PilotProactive) and delete the inference in the same change.
5. Optional: show the derived role in the aircraft status line so an instructor or agent can see a stale role.

## Decided

- Owner ruling: there is no IFR option. IFR traffic on an instrument approach is cleared to land or for a low approach, and after the low approach it flies its climb-out and is transferred. IFR traffic on a visual approach that does not land, a low approach included, has gone around and stays with the tower. A touch-and-go, stop-and-go or option always keeps the aircraft with the tower.
- Owner rulings: the model is C (the controller's plan for after the runway, plus latched runway events; the role is computed from both); after an IFR missed approach the AI Tower transfers the aircraft to approach per its climb-out, at the same 1/2 mile point as a departure (`PastThreshold`: past the landing threshold and 1/2 mile clear of the runway, or, turned before the threshold, 1/2 mile clear of the runway and the extended final); AI position jurisdiction reads the role for airborne traffic, so a SID departure stays with Local until it is transferred (surface jurisdiction stays positional, 7110.65 3-1-3).
- Owner ruling (on YAAT-4218): VFR departures stay with the tower inside its delegated airspace; with flight following they are sent to departure near the edge after a radar handoff, or to a neighbouring tower; without it they squawk VFR and change to advisory. Until YAAT-4218 builds that, a VFR departure still checks in with a radar student by itself.
- Orchestrator decision: ClonePatternPhase gains its missing PatternExitPhase branch as the first step, since the 360-on-the-exit-leg row needs it under any model.

Outside the item: ClonePatternPhase has no PatternExitPhase branch (a precondition for the 360-on-the-exit-leg row under any alternative); SituationClassifier and IsArrivalSide disagree on PatternExitPhase.
