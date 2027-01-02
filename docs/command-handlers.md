# Command Handlers

> Read this before editing anything in `src/Yaat.Sim/Commands/CommandDispatcher*.cs` (the partial-class files) or any `*CommandHandler.cs`. This is the inside-the-dispatcher
> companion to [command-pipeline.md](command-pipeline.md), which walks one command end-to-end through client → parser → `RoomEngine` → dispatcher →
> queue and stops at "`ApplyCommandCore` is a thin routing switch → handlers." This doc opens that box: the two switch surfaces, the handler read/write
> contract, and the per-domain effect cheat-sheet.

## Scope

- [command-pipeline.md](command-pipeline.md) owns the **flow** (how a command travels), the four `RoomEngine` paths, and the `CommandQueue` trigger
  machinery. Don't re-read those here.
- [phases.md](phases.md) owns the `CanAcceptCommand` / `CommandAcceptance` contract (`Allowed` / `Rejected` / `ClearsPhase`) and the `PhaseList`
  install/clear lifecycle. This doc references that contract; it does not restate it.
- [tick-loop.md](tick-loop.md) owns when triggered blocks fire (the `UpdateCommandQueue` step).
- [architecture/command-parsing.md](architecture/command-parsing.md) owns the "which files to add a new command" index (enum → registry → scheme → parser). This doc covers the rest of the chain:
  which switch arm, which handler, dimension classification, VFR/IFR gating, dry-run safety, and phase-acceptance wiring.

This doc covers **`src/Yaat.Sim/Commands/`** only. The entry point is `CommandDispatcher.DispatchCompound`; everything below is what happens after a
compound has been parsed and routed to the standard (non-track, non-coordination, non-strip) path.

## The two switch surfaces

A command's effect is dispatched through one of **two** giant `switch` statements, one in `CommandDispatcher.ApplyCommand.cs` and one in `CommandDispatcher.TowerCommands.cs` (`CommandDispatcher` is a `static partial class`; the file map lists each part). Knowing which one a verb belongs in is
the single most important thing to get right.

| Switch | Signature | Handles |
|---|---|---|
| `ApplyCommandCore` | `CommandDispatcher.ApplyCommand.cs` | Airborne / nav / flight / squawk / say / approach-clearance / pattern-entry verbs. The general arm. |
| `TryApplyTowerCommandCore` | `CommandDispatcher.TowerCommands.cs` | Phase-interactive tower & ground verbs (CTO, LUAW, CLAND, pattern turns, TAXI, CROSS, hold-short, exits). |

`ApplyCommand` (in `CommandDispatcher.cs`) is what callers call: it runs `ApplyCommandCore`, stamps the transmission id on an assigned speed and emits the procedure advisory. `ApplyCommandCore` is the fallback: it returns a real `CommandResult` for everything it knows, and a `NoDispatcherArm` result
(its `default:` arm) for anything it doesn't. `TryApplyTowerCommand` likewise wraps `TryApplyTowerCommandCore` (advisory; a successful tower or ground instruction ends a CLANDF rollout's licence to backtrack) and is *nullable*: it returns a `CommandResult` when it recognizes the verb
and `null` (the Core's `default:` arm) when it doesn't — `null` means "not a tower verb, let the caller try `ApplyCommand`."

### Why some verbs live in both

Several verbs appear in **both** switches: `ClearedToLandCommand`, `LandAndHoldShortCommand`, `CancelLandingClearanceCommand`, `GoAroundCommand`,
all pattern-entry verbs (`EnterLeftDownwind`, …), pattern turns (`MakeLeft360`, …), `PatternSize`, the hold-orbit verbs, `AirTaxiCommand`,
`LandCommand`, `ClearedTakeoffPresentCommand`. They land in the same `PatternCommandHandler` / `GroundCommandHandler` / `DepartureClearanceHandler`
method either way — the duplication exists because the command can arrive **with or without an active phase**:

- **With a phase** (e.g. `CLAND` arriving while in `FinalApproachPhase`): `DispatchWithPhase` calls `TryApplyTowerCommand` first.
- **Without a phase** (e.g. `EF 28L` issued to a free-flying aircraft, or a *triggered* block re-firing after the phase has been cleared):
  `ApplyCommand` handles it.

Both arms hand the helicopter verbs (`ATXI`, `LAND`, `CTOPP`) the dispatch context's **resolved** layout (`ctx.GroundLayout` — the aircraft's cached layout, else `SimulationEngine.ResolveGroundLayout` from its flight plan / airport), never the raw `aircraft.Ground.Layout`: an airborne spawn has no cached layout, so reading the raw one would refuse `LAND @spot` with "No airport ground layout available".

An `APT X` on an airborne aircraft (alone, or at the front of a `,` block) also switches its ground layout to X's, so the commands after it resolve names at X; on the ground nothing moves. An aircraft low over the field its current layout covers (within 0.3 nm of that layout, at or below 500 ft above the field) keeps that layout and only its destination changes. Scenario presets and triggered blocks (`LV 5 APT OAK, LAND @HELI1`) behave the same as typed commands. An aircraft on the ground at, or landing at, a field runs on that field's layout alone (`AircraftState.AirportId` becomes the landing field at touchdown), and on none at a field the scenario loaded no ground map for: a layout is never fetched for an airport first named mid-session.

Flight-plan verbs (`DA`, `FP`, `VP`, `REMARKS` — `CompoundPolicy.IsFlightPlanCommand`) and the global squawks (`SQALL`, `SNALL`, `SSALL`; with the flight-plan verbs, `IsScriptedArmCommand`) have **no** arm in either switch and are refused at the dispatcher's
public entries: they are the `ActionRouter`'s flight-plan arm (`RecordedCommandKind.FlightPlan`) on every run kind — a fresh one files through
`SimulationEngine.AmendFlightPlan` and records the `RecordedAmendFlightPlan` that carries its effect; from a record only the creator tag is applied. A scenario preset or `WAIT` payload of such verbs runs the same arm body through `SimulationEngine.ApplyScriptedArm`, which records nothing.

`BreakConflictCommand` (`BREAK`) and `GoCommand` (`GO`) are the inverse case: they have an arm **only** in `TryApplyTowerCommandCore`, never in
`ApplyCommandCore`. `RES` on an aircraft that is not held but is stalled by the ground conflict detector (`Ground.SpeedLimit` at or below
`GroundConflictDetector.SlowTaxiSpeedKts`) performs `TryBreakConflict` itself and answers `Resume taxi — breaking ground conflict`, so the
controller's "resume" to a stuck aircraft does what `BREAK` does (`GroundCommandHandler.IsDetectorStalled`); a higher cap (trail speed) still refuses `Aircraft is not held` (a rolling aircraft on an active route is pre-cleared instead, below). `BREAK` is classified as a ground command (`CommandDescriber.IsGroundCommand`, `CommandDescriber.cs`); `GO` is in neither
`IsGroundCommand` nor `IsTowerCommand` (`CommandDescriber.cs`). Both reach `TryApplyTowerCommand` only when a phase is active: a directly-typed
`BREAK`/`GO` parses into a `CompoundCommand` and flows through `DispatchCompound` → the phase gate (`DispatchWithPhase`) → `TryApplyTowerCommand`.
(The single-command `Dispatch` entry point — used by the engine-level `TaxiAll` fan-out and by tests — is a thin wrapper that puts the verb in
one unconditional block and calls `DispatchCompound`; there is no second dispatch path.)

A bare `RES` (no `CROSS`/`HS`) to an aircraft that is not in `HoldingShortPhase`, on the ground, not immobile, not detector-stalled and driving an incomplete route (`FollowingPhase.DrivenRouteOf`) takes the arm ahead of `groundResume` in `TryApplyTowerCommandCore`, `GroundCommandHandler.TryPreClearNextTaxiwayHoldShort`: it clears the route's next uncleared taxiway or spot hold short (`TaxiRoute.NextUnclearedHoldShortAhead`, `TaxiRoute.IsTaxiwayClassHoldShort`) and answers `Continue taxi past B` / `Continue taxi past spot 17`, with a handler-built `PilotReadback` of "continue taxi" (see [Handler-built readbacks](#handler-built-readbacks)).

Later bars stay armed.

**Ground expedite ("without delay").** `EXP` is a reserved last token on `TAXI`, `TAXIAUTO` and `CROSS` (`GroundCommandParser`: it ends an `HS`/`CROSS`/`RWY` list; `CROSS HS {target} EXP` with no runway is refused). A TAXI/TAXIAUTO `EXP` and the standalone ground `EXP` set the route expedite `AircraftGroundOps.IsExpeditingTaxi`; a `CROSS … EXP` marks each `HoldShortPoint.IsExpedited` it releases or pre-clears, and the `CrossingRunwayPhase` built there carries it (`IsExpedited`).

`GroundCommandHandler.EndRouteExpedite` clears the route expedite and every crossing expedite on the route, and is called by everything that ends one: `NORM`, `SPD`, `RNS`, `RPS`, `HOLD`, `HS`, `GIVEWAY`, a TAXI/TAXIAUTO without `EXP`, a `RES` or `CROSS` without `EXP` that releases the aircraft from a stop, and a rollout route the exit cannot join.

A bare `RES` to a rolling aircraft (`TryPreClearNextTaxiwayHoldShort`) and a `CROSS` pre-clearance while rolling leave the route expedite running. A plain `CROSS` cancels the expedite on the crossings it names.

The speed cap and acceleration come from `CategoryPerformance.TaxiSpeedCap` / `TaxiAccelOverride` (×1.3 and `ExpediteTaxiAccelRate`; `IsSuperOrHeavy` by wake class gets neither; a commanded `SPD` wins the cap and is reached at the normal rate), published by `TaxiingPhase` (also for the approach to a pre-cleared expedited bar, via `TaxiRoute.NextHoldShortAhead`) and `CrossingRunwayPhase`.

On the rollout, a `TAXI`/`TAXIAUTO` `EXP` judges the implied exit and the makeable-exit list at the expedite braking limit (`LandingPhase.EvaluateImpliedExit` / `MakeableExitsAhead` take `expedite`); under a standing `EXIT x EXP`, one without `EXP` lists at that limit too and keeps the exit expedite on. The TAXI readback and echo place `, without delay` through `TaxiRoute.ToSummary(…, withoutDelay)`.

The refusals, in the order the handler tests them, each leaving the bar armed:

- No uncleared bar ahead: `No upcoming hold short to clear`.
- The bar ending an incomplete route (`HoldShortReason.RouteIncomplete`) or a no-destination route (`HoldShortPoint.EndsNoDestinationRoute`): the incomplete-route refusal (`HoldingShortPhase.RouteIncompleteMessage`), a new `TAXI` being the way on.
- The destination runway's bar (`HoldShortReason.DestinationRunway`): `Next hold short is departure runway {rwy}; issue CTO or LUAW`.
- Any other runway bar (crossing, explicit `HS 28R`): `Next hold short is runway {rwy}; use CROSS`.

Runway-node hardening: a bar that is taxiway-class by reason and target name is still refused as a runway bar (the same `use CROSS` text) when `GuardsARunway` finds its node is a layout `GroundNodeType.RunwayHoldShort` node, or another uncleared runway-class bar on the route shares its node. The layout node type is the ground truth the target-name test can only approximate.

The route is the one the aircraft drives, not `AssignedTaxiRoute`: a `FOLLOWG` follower drives its follow or clearing route, and the assigned route `FOLLOWG` leaves in place is stale. `CROSS` and `RES CROSS` to a follower read that driven route too (`GroundCommandHandler.FollowerRouteOf`: its follow route, then the lead's path), pre-clearing runways on it and refusing any off it ([ground/navigator.md](ground/navigator.md#followg-driving-the-follow-route)).

`HOLD` to a `FOLLOWG` follower breaks the follow off: a moving follower brakes to rest at its taxi brake rate (a piston or helicopter on a runway keeps the 4.5 kt/s hold brake rate), then holds in position, and `RES` does not resume the follow. Inside the holding-position markings of a runway its follow is cleared across, `HOLD` makes a held crossing, and a later `RES` finishes it: the aircraft brakes at the taxi rate to rest, then holds in position.

The crossing makes its best effort to clear the crossed runway (tail half its length plus 10 ft past the far bar) but its nose never passes another runway's hold bar, cleared or not, so a type too long for the space between two runways rests with its nose short of the next bar and its tail on the first runway.

It counts as held short only while its nose rests short of that bar line (`ClearRunwayPhase.IsNosePastBar`, as `CLRWY` judges it), and a tail still inside the crossed runway makes the pilot report not clear of it ("holding short of runway {other} at {taxiway}, not clear of runway {crossed}", or "Holding position, not clear of runway {crossed}") to a Ground or Tower solo student, the aircraft staying an occupant of the crossed runway ([ground/navigator.md](ground/navigator.md)).

With the follow armed behind a bar hold, or queued behind a crossing, `HOLD` drops the armed follow and keeps the hold or crossing; the kept chain ends with `HoldingInPosition`, and a crossing in it ends at rest, tail clear.

`RES` is refused "unable, request taxi instructions" (`GroundCommandHandler.HasNothingToResume`, checked in `CommandDispatcher` before the hold-short release and again in `TryResumeTaxi`) only when the hold in position is the break-off's (`HoldingInPositionPhase.EndsBrokenOffFollow`) with nothing after it, or at a non-departure hold short, not cleared across, whose only successor is that hold.

Cleared across such a bar before its follow ended, the aircraft has its crossing to resume: `RES` builds and starts it (`BuildEndedFollowsCrossing`).

`HOLD` at a runway bar against a `CROSS`, `RES` or `HS` there is `GroundCommandHandler.BarHold.cs`: `TryCrossRunway`, the one place every `CROSS` passes, ends the `HOLD` when the `CROSS` is for the runway held at or begun (`IsForTheRunwayHeldAt`) or starts the crossing from a stand.

`CommandDispatcher.ApplyCross` takes `TryCrossKeepingHold` for one given before the `HOLD` (`DispatchContext.GivenBeforeHold`, `HoldNewerThan`) ([ground/navigator.md](ground/navigator.md#followg-driving-the-follow-route)), and puts the `HOLD` back over any taxi the `CROSS` started, at a taxiway bar or after a LAHSO stop.

**`RES` and `HS` at a runway bar** are `GroundCommandHandler.BarResume.cs`. An `HS` of the runway held at (`HeldBarAmong`), typed or carried in a `RES` or `CROSS`, asks nothing of the taxi route: `HoldingShortPhase.HoldShortHere` takes back a crossing not begun and marks the hold (`IsToldToHoldShort`).

A later `RES` at a hold so marked ends a `HOLD` and leaves the aircraft at the bar (`TryResumeToldToHoldShort`). With no `HOLD` to end it is refused, and `RefusesResumeTaxi`, which the hub publishes, is true.

In a solo room, a bare `RES` at the departure bar to an aircraft whose clearance was taken back (`AircraftGroundOps.AwaitsWordAfterTakeBack`, set in `CommandDispatcher.TakeBackClearance.cs`) is `TryResumeAfterTakeBack`: accepted, ends a `HOLD`, answers `Resume, holding short of runway 28R` and leaves the aircraft at the bar.

At a departure-runway bar the hold short's own refusal stands ("issue CTO or LUAW"), and a lead-gone stop is not a break-off: `RES` there gives "Resume taxi" when held and "Aircraft is not held" otherwise. The hub carries the refusal as `ResumeTaxiRefused` so the menus hide "Resume taxi".

A follower's driven route carries no hold short of the leader's, so a bare `RES` to one answers `No upcoming hold short to clear`, or `Aircraft is not held` while it waits for its lead with neither route. A controller `HS` on the follow route (`TryFollowerHoldShort`, `IsFollowerControllerHold`) is not pre-cleared by a bare `RES`: it answers `Hold short of {target} stays until the aircraft holds there; RES then releases it`. The hub's `BareResPreClearsAhead` flag is `GroundCommandHandler.BareResMayPreClearAhead`, false for a follower whose next bar is such a hold; `HasTaxiwayHoldShortAhead` still reports that bar. With no route at all `RES` still answers `Aircraft is not held`.

`RES` at a runway bar the aircraft is already holding short of (`HoldingShortPhase`) is not this arm (its `currentPhase is not HoldingShortPhase` guard): the held runway bar is released by `RES`, unless an `HS` of that runway was given there.

> If you add a phase-interactive verb to **only** `ApplyCommandCore`, an immediate dispatch may work, but a *queued/triggered* instance of that verb that
> re-fires after a phase transition will hit the no-dispatcher-arm fallback in `BuildApplyAction` (see [Triggered re-dispatch](#triggered-re-dispatch-buildapplyaction)). Add it to both, or to `TryApplyTowerCommandCore` only if it always requires a phase.

## `DispatchCompoundCore` control flow

`DispatchCompound` is a wrapper around `DispatchCompoundCore`. Before the core it answers a lone typed `ASSUME`, refuses a flight-plan edit and a chain carrying a rejection-set verb, stamps one transmission id on the compound (`ctx.TransmissionId`, handed back by `RewindTransmission` when the transmission is refused), and runs the live-traffic shadow gate (`TryAssumeShadow`, rolled back by `LiveTrafficAssumer.Rollback` when the compound is then refused; see [command-pipeline.md](command-pipeline.md) § `CommandDispatcher.DispatchCompound`). After the core it records initial-contact state. Core runs these steps **in order**; the first one that produces a non-null result short-circuits:

Route planning (`PlanDispatchRoute`) first asks `PlanAboveCeilingRefusal` (`AboveCeilingAtIssue` in `CommandDispatcher.DryRun.cs`) whether any command of any block, queued, conditional or deferred ones included, climbs the aircraft above its type's ceiling (`FlightCommandHandler.RefuseAboveCeiling`, `NavigationCommandHandler.RefuseClimbViaAboveCeiling` for a climb via). If one does, the whole transmission is refused at issue, before any of the steps below, so a leading WAIT, a give-way, the phase gate and `JudgeAtIssue` all meet the same refusal. The handlers of the same commands apply the same check, so a block fired later is judged by the rule that judged it at issue.

1. **Leading-WAIT defer** — `TryDeferLeadingWait`. A bare leading `WAIT <n>` / `WAITD <nm>` extracts the timer and stores the remaining
   blocks as a `DeferredDispatch` that re-dispatches fresh when the timer expires. Phases and the queue are untouched.
2. **GiveWay defer** — `TryDeferGiveWay`. A leading `GIVEWAY <callsign>` condition defers the whole compound; the aircraft stays in its
   current phase. With `ctx.FindAircraft` wired, an unresolved target callsign is hard-rejected so a typo can't silently fire via the "target gone"
   shortcut.
3. **All-transparent fast path** — `IsAllTransparent` → `ApplyTransparentCompound`. If every command in the compound is
   phase-transparent (per `CommandDescriber.IsPhaseTransparent`) and has no condition, apply each directly and return. **This fires whether or not a
   phase is active** — see the footgun about queue-wiping below.
3a. **Transparent-head peel** — a `;` compound led by an all-transparent block, or a `,` block led by `APT`, applies that head at once (`PeelTransparentHead`) and re-dispatches the remainder fresh; see the mixed-parallel-block footgun below.
3b. **Pure pattern-modifier reroute** — a compound whose every block is a single-command, no-condition `EXT`/`SA`/`MNA`
   (`compound.Blocks.All(IsImmediatePhaseModifierBlock)`, `CommandDispatcher.cs`) on an aircraft with **no active phase** is applied directly via
   `ApplyTransparentCompound` too — `EXT DOWNWIND; SA` included, the last-armed modifier winning the single `PendingEntryModifier` slot. These are
   tower commands → dimension `All`, which overlaps the queued entry's lateral axis (a `None` compound supersedes nothing), so without this the queue clear
   (step 7) would destroy a queued pattern entry the moment their dispatcher arm makes dry-run succeed. Applying directly pre-arms the queued entry
   (`AircraftPattern.PendingEntryModifier`, consumed by `TryEnterPattern` when it builds the circuit) without touching the queue. With an active
   phase the phase gate (step 4) already returns before the wipe, so this reroute is scoped to the no-phase case only. A modifier-*led mixed*
   compound (`EXT DOWNWIND; CLAND`) is not rerouted; it is protected by dry-run (step 5) modelling the same pre-application queue clear on the clone,
   so it is rejected before any real mutation instead of wiping the entry and then failing (#296).
3c. **Pre-issued landing/option clearance reroute** — a compound of only single-command, no-condition `CLAND`/`TG`/`SG`/`LA`/`COPT` blocks
   (`IsPendingLandingClearanceBlock`) on an aircraft with **no `PhaseList` at all** *and* an unfired pattern entry in the queue
   (`PatternCommandHandler.HasQueuedPatternEntry`) is likewise applied via `ApplyTransparentCompound`. Same footgun as 3b, opposite dimension: these are
   tower commands → `CommandDimension.All`, which overlaps the queued entry too. Today they survive only because `DryRunValidate` rejects
   them first; the moment the handler starts pre-issuing, dispatch would reach the clear and destroy the entry the clearance is meant to attach to.
   Applying directly stores `AircraftPattern.PendingLandingClearance`, which `TryEnterPattern` folds into `standingClearance` when it builds the circuit.
   The `HasQueuedPatternEntry` guard keeps a clearance with nothing queued on the ordinary dry-run-guarded path and its ordinary rejection.
4. **Phase gate** — after the lateral-join upgrade (`TryUpgradeLateralJoinInPlace`), the takeoff-clearance fold (`FoldTrafficDirectionIntoTakeoffClearance`), the CROSS-then-clearance split (`NormalizeCrossThenClearanceAtCrossingHold`) and the carried-crossing refusal (`RefuseCarriedCrossings`), if `aircraft.Phases?.CurrentPhase` exists, route through `DispatchWithPhase`. See [the phase gate](#the-phase-gate).
5. **Dry-run validation** — `DryRunValidate` runs the first block on a clone whose queue has first been cleared the way step 7 will
   clear it. If it fails, return the error; **real state is unchanged**.
6. **Post-validation phase clear** — only now (after dry-run passes) does the deferred `ClearsPhase` actually clear the `PhaseList`
   (`CommandDispatcher.ClearPhaseChain`).
7. **Dimension-aware queue clearing** — `SupersedeForTransmission` (see [Queue clearing by axis](#queue-clearing-by-axis)) removes queued blocks whose axes overlap the incoming command's, cancels the pending WAITs on those axes and drops an overtaken `EAPP`;
   non-conflicting blocks survive and are re-appended. A compound the phase gate (step 4) lets through to the phase path runs the same clearing there, under the rule in [the phase gate](#the-phase-gate).
8. **Enqueue + apply first block** — `EnqueueBlocks` appends the new blocks; the first new block with no trigger is applied immediately via
   `ApplyBlock`. Triggered blocks wait for the physics tick.

### Queue clearing by axis

A fresh unconditional transmission supersedes queued work only on the axes it takes now. One rule serves the main path, the phase path, the pilot-reaction deferral and the firing of a deferral, so none of them clears more than another.

- **Incoming axes.** `CommandDescriber.GetUnconditionalDimensions` ORs the `CommandDimension` of every unconditional block; a conditional block later in the line is additive and takes none until it fires. `APT` is `None` (a destination change is a flight-plan edit, not a lateral instruction), as are a squawk, ident, contact and frequency change, `CANCEL IFR` and `EAPP`; `FHN`, `CMN`/`DMN`, `SPDN` and `PS` carry Lateral, Vertical, Speed and Lateral.
- **Reset-only wipe.** `CommandDefinition.IsReset` marks `WARP`, `WARPG` and `DEL`; `ClearForIncoming` wipes every unapplied block for them (`WipeQueue`) and `CancelDeferralsOnAxes` cancels every deferral, reaction delays included. There is no wipe for "every airborne axis": an instruction on all of them goes through `ClearConflictingBlocks` command by command like any other, so a queued block that holds no axis survives it.
- **Deferrals by queued axis.** `CancelDeferralsOnAxes` cancels a pending WAIT / BEHIND deferral when `CommandDescriber.GetQueuedCompoundDimensions` of its payload overlaps the incoming axes, so `WAIT 120 CAPP I28R` survives `SPD 180` as `AT 2000 CAPP I28R` does. A pilot-reaction delay is kept unless the incoming is a reset. Under a reaction delay the same cancel runs at issue: `CommandDispatcher.JudgeAtIssue` returns the axes the undelayed dispatch would supersede and `SupersedeAtIssue` applies them to the queue blocks and WAITs with one warning; an older command still in its own delay is stamped (`DeferredDispatch.OvertakenBy`) and cancels its own blocks on those axes when it fires. An instructor verb (`FHN`, `CMN`/`DMN`, `SPDN`) takes effect at once, so `OvertakeAtOnce` stamps the older delayed commands with an overtake that also cuts the part they would apply at once (`CutOvertaken`).
- **Running leg.** A heading or direct that replaces a running direct also drops the unapplied blocks queued behind it (`SupersedeScan.NoteRunningLeg`), the conditionals of a firing deferral excepted; `ADCT`, `ADCTF` and `DEPART` from a fix still ahead fly the leg on (`SupersededAxes.KeptLegAxes`) and take only their own axes from what waits behind it, a `DEPART` typed or fired included.

  A direct past its typed fix is finished, not a running leg: a later instruction that leaves the route (`LeavesRoute`) drops the first block waiting for a fix on it with the rest of its transmission (`SupersededAxes.LeftRoute`), and a cut typed fix drops what waits behind the direct (`DropBehindCutFixes`); see [command-chaining.md](command-chaining.md).
- **An altitude `EXP`** is an altitude assignment: `SupersedeForExpedite` drops the queued vertical blocks and the pending WAIT / BEHIND deferrals that hold an altitude, as `CM` does; a refused `EXP` clears nothing.
- **`EAPP` dropped by approach and pattern clearances.** `DropExpectedApproaches` runs when an unconditional block is an approach command or a pattern entry (`ClearsForApproachOrPattern`): it drops every unapplied `EAPP` from the queue (a mixed block is split around it) and cancels a pending WAIT / BEHIND holding one. `EAPP` itself stays `None`, so nothing else touches it. It runs on the main path, on both phase-path branches (multi-block and single block) and for a firing deferral.
- **One warning.** `EmitQueueClearWarning` names the dropped blocks, the cancelled WAITs and the dropped `EAPP` in a single `queue cleared by … (lost: …)`.

## The phase gate

`DispatchWithPhase` (`CommandDispatcher.PhaseGate.cs`) decides what an active phase does with the block's **driver** command:

0. **Pick the driver.** `FindPhaseGateDriverIndex` selects the first *phase-interactive* (non-broad-transparent) command in the parallel
   block — **not** blindly `Commands[0]`. A block only reaches the gate because it holds at least one non-transparent command (`IsAllTransparent`
   claims the rest), so gating on a leading transparent sibling would let any phase that doesn't whitelist it reject the whole block. `SQ, SQNORM,
   PUSH` at parking is the canonical case: `AtParkingPhase` rejects `Squawk`, so the batch failed even though each verb succeeded on its own.
1. **Conditional leading block** (`AT FIX` / `LV alt` / distance-final / on-handoff / ground-entity) → return `null` so the compound takes the normal
   `DryRunValidate` + `EnqueueBlocks` path and the block waits for its `BlockTrigger`. The active phase must not be torn down by a block that hasn't
   fired yet.
2. **`UnsupportedCommand`** → hard reject. Never let an unsupported verb interact with phases — it used to map to `FlyHeading` and destroy
   pattern state. (`CommandDescriber.ToCanonicalType` *throws* on `UnsupportedCommand`, so the transparency probe guards it.)
3. **Phase-transparent command** → return `null`. `IsPhaseTransparentCommand` (`CommandDispatcher.PhaseGate.cs`) is a **narrow** dispatcher-local
   list — RFIS/RTIS and their forced variants, `Report`, `SafetyAlert`, `WakeAdvisory`, and `CancelAutoDelete` (NODEL). These are pure status setters that must
   never clear a phase; routing them through normal dispatch lets `NavigationCommandHandler` apply them without disturbing the phase.
4. **Sim-control bypass** → return `null`. `IsSimControlBypass` is just `Warp` / `WarpGround` — destructive teleports that wipe
   phase/queue/route *inside the handler*, so the gate has nothing to protect.

   The idle-queue acceptance pre-check (`FlightPhysics.IdlePhaseAcceptsBlock`) skips exactly what steps 2-4 skip (`ReachesPhaseGate` false) and reads `FollowForce` as `Follow` through `PhaseGateType`, so a queued `WARP` never waits on an idle phase that rejects it. It holds a block only when a command is rejected and none clears the phase: a rejected command ahead of the clearing one is refused whole at the fire, not waited on.
5. **Tower command** → `TryApplyTowerCommand` on the driver. If it returns non-null, the result is used and every **sibling** command in the same block is then applied via `ApplyParallelSibling` — transparent siblings through `ApplyCommand`, the rest through `ApplyNonTransparentSibling`.

   That decides a sibling the way a lone command is decided: `UnsupportedCommand` refuses the compound; a command that never reaches the gate (`ReachesPhaseGate` false: the phase-transparent family and `Warp` / `WarpGround`) applies via `ApplyCommand`; a tower handler with an arm for it claims it through `TryApplyTowerCommand`; otherwise `JudgeSiblingAtPhaseGate` asks the active phase's `CanAcceptCommand`.

   Its verdicts: `Rejected` is a gate refusal. A block of more than one command is judged first on a dry-run copy of the aircraft (`TowerBlockDryRunRefusal`), and the first later command the then-current phase rejects at its gate (`SiblingGateRefusal`) or whose own handler fails refuses the whole transmission, `unable {command}: {reason}`, before the driver applies; `ClearsPhase` skips the sibling; `Allowed` applies it and notifies the phase (`NotifyPhaseCommandAccepted`).

   A fired queued block is judged the same way: every command, the driver and a single-command block included, is judged against the then-current phase (`FiredGateRefusal`: `JudgeDriverAtPhaseGate` for the driver, `SiblingGateRefusal` for a later command) and a rejection refuses the block with the live text. A block of several commands is judged whole on a dry-run copy first (`FiredBlockRefusal`), so nothing of it applies.

   `CTO, SPD 230` on a lined-up aircraft is therefore refused whole with `unable speed 230 knots: {reason}`: no takeoff clearance, and nothing of a `;` transmission queues.

   This is how `EF 28L, CLAND` applies both clauses, and why `PUSH, SQ 0233` keeps the squawk: a squawk has no tower arm, so a tower-only sibling loop would skip it.

   **A direct beside a takeoff clearance.** `FoldDepartureSiblings` (a dispatch-time rewrite, with the `MLT`/`MRT` fold) judges the departure siblings of a plain `CTO`.

   `CTO, DCTF X` and `CTO, DCT A B C` keep the clearance plain and queue the direct as a block with `AtDepartureTurnGateCondition` (`BlockTriggerType.AfterDepartureTurnGate`, labelled "after the departure turn"): it fires at the height a single-fix `CTO, DCT X` turns at ([flight-physics.md](flight-physics.md), trigger types). A pattern-exit departure (`MRC`/`MLC`/`MRD`/`MLD`) with any direct flies the exit and then the direct.

   Closed traffic with a direct, and any other assigned departure (heading, relative turn, direct, runway heading, on course) with a direct, is refused `unable force direct X: the takeoff clearance already assigns {departure}`; `CTO, FH E` (a cardinal heading) is refused.

   **Siblings of a CTOPP and of a pattern entry.** `FoldPresentTakeoffSiblings` folds a direct, a heading or a turn to a heading into a CTOPP as its departure (never queued), and a CM into its altitude when it departs; a CTOPP with only a CM is refused (`ClimbBesideHover`). The phase gate lets nothing else that would clear the just-installed liftoff stand beside it (`IsJustInstalledLiftoff`). `OrderEntryAltitudes` moves a CM/DM ahead of a pattern entry behind it, and `JudgeSiblingAtPhaseGate` lets that altitude through (`IsAltitudeOfTheEntry`) instead of reading it as clearing the entry's phase; beside `EF` it is refused. `AircraftPattern` remembers the runway the altitude was given for, so an entry to another runway drops it.
6. Otherwise consult the phase's acceptance verdict:
   - **`Rejected`** → return the reason; state unchanged.
   - **`ClearsPhase`** → return the `PhaseShouldBeCleared` sentinel so `DispatchCompoundCore` can validate *before* clearing.
   - **`Allowed`** → return `null` (fall through to normal dispatch). Phase notification is deferred to `BuildApplyAction` after a successful apply.

**Approach pre-check, ahead of step 5.** With `PhaseList.ActiveApproach` set and a current phase on an instrument-approach leg (`ApproachAltitudeHold.IsApproachPhase`), the gate decides two cases before the phase's own `CanAcceptCommand`, which sees only the command type.

A bare `WAIT` / `WaitDistance` returns `null` (it only queues a pause, so the approach stays), and an altitude assignment (CM, DM, ForceAltitude, `EXP <alt>`) takes `ApproachAltitudeVerdict` (`KeepAndHold` returns `null` and the altitude is held once it applies; `CancelApproach` returns `PhaseShouldBeCleared`).

The verdict is read by the same rule on the transparent fast path (`ApplyTransparentCommand`), for a parallel sibling (`ApplyParallelSibling`) and for a fired block (`ApplyBlockCommand`, which `BuildApplyAction` calls per command); a cancel is dry-run first (`RefusedApproachCancel`) so an unable leaves the approach, phases and queue untouched.

A `GA` is never refused for position: outside the published final approach fix `PatternCommandHandler.TryGoAround` flies it off the approach (`AsFlownOutsideTheFaf`), and an altitude below field elevation plus 500 ft is refused whole (`GoAroundAltitudeTooLow`). See [phases.md](phases.md#commands-on-an-aircraft-cleared-for-an-approach).

**Supersede on the phase path.** When the gate lets a compound through, `DispatchWithPhase` clears queued work only for a compound of more than one block (the clear by axis of the main path) or a single block that is a *fresh* ground-movement clearance: `TAXI`, `TAXIAUTO`, `RTAXI`, `PUSH`, `PUSHM`, `PUSHP` and their forced forms (`IsFreshGroundMovementClearance`); for an `RTAXI` the dispatcher clears the phase chain but keeps the stored departure clearance for the handler to carry or void.

`PUSH` is fresh only from a phase other than `PushbackPhase`, so a mid-push `PUSH FACE x` / `PUSH TAIL x` amends the push and keeps the chain. `AIRTAXI` and `FOLLOWG` are outside the fresh set (owner scope), as are `HOLD`, `RES`, a lone `HS` and a lone `CROSS`; they keep the queue, with no `lost:` warning.

A fresh clearance runs `ClearConflictingBlocks` with the compound's dimensions (queued `Ground` work goes, queued altitude and speed stay) and `CancelSupersededDeferrals`, which cancels pending or already-expired `WAIT` / `GIVEWAY` deferrals whose payload dimension overlaps `Ground` (`All` included), so none fires over the new clearance.

For a single fresh clearance, deferrals with no ground axis (`CT`, `SQ`, altitude, speed) and pilot-reaction delays are kept, and a firing deferral (`ctx.PreserveConditionals`) cancels nothing. A single block the phase takes without superseding still drops a queued or pending `EAPP` when it is an approach clearance or pattern entry (`DropExpectedApproaches`).

`EmitQueueClearWarning` reports the dropped blocks and the cancelled deferrals (named by source text, e.g. `(lost: WAIT 30 TAXI M4 M1)`) in one `queue cleared by … (lost: …)` warning, also when only deferrals were cancelled. A dropped unconditional block whose commands all appear among the incoming compound's unconditional commands is not reported; a repeat only inside a conditional incoming block still is.

### The two sentinels

Both are `CommandResult` values detected by identity/substring, **not** exceptions:

- `PhaseShouldBeCleared` (`CommandDispatcher.cs`) — a private static `CommandResult` instance. `DispatchCompoundCore` and `BuildApplyAction` test
  it with `ReferenceEquals`. Clearing is deferred until after `DryRunValidate` succeeds so an invalid command never destroys pattern/approach state.
  The clear sequence (build a `PhaseContext` via `BuildMinimalContext`, capture a `PhaseClearSummary`, `Phases.Clear(ctx)`, null out `Phases`, reset
  turn-rate overrides, `AirborneFollowHelper.ClearFollowState`, `ResumeAssignedAltitudeAfterPhaseClear`, then the "… cancelled by …" warning) is
  `CommandDispatcher.ClearPhaseChain(aircraft, cancelledBy)`, called from `DispatchCompoundCore` (immediate dispatch), the triggered re-dispatch,
  and `ApproachCommandHandler.ClearArrivalProcedureState` (an `APT` to an airport other than the one an arrival — approach, pattern, go-around or
  landing clearance — is flown to; a departure's chain is never torn down, and an `APT` to the airport already being arrived at clears nothing; with no arrival intent it is a flight-plan edit that takes no axis, and a STAR to the old airport is cancelled by `CancelStarForNewDestination`: its legs go wherever they sit in the route, an appended fix stays, its published speeds end).
- `CommandResult.NoDispatcherArm` — set true by `ApplyCommandCore`'s `default:` arm, which also logs the command type (for bug triage) and
  returns a plain user-facing message: a ground command to an airborne aircraft → "… requires the aircraft to be on the ground", otherwise
  "Unable to …". `DryRunApplyCommand` and `WithRejectedCommand` branch on the typed flag (no message-string parsing) to know a verb fell
  through to no arm, so a no-arm failure isn't mislabeled with a rejected command type.

> Returning a generic `CommandResult(false, …)` where one of these sentinels is expected silently breaks the tower-fallback routing.

## The handler contract

Every per-domain handler follows the same read/write rules:

- **Read** the live `AircraftState` (position, heading, flight plan, current phase, procedure state).
- **Write** one of:
  - `aircraft.Targets.*` (`ControlTargets`, `src/Yaat.Sim/ControlTargets.cs`) — the autopilot panel. Lateral: `TargetTrueHeading`,
    `AssignedMagneticHeading`, `PreferredTurnDirection`, `NavigationRoute` (get-only list). Vertical: `TargetAltitude`, `AssignedAltitude`,
    `AltitudeFloor`, `AltitudeCeiling`. Speed: `TargetSpeed`, `AssignedSpeed`, `SpeedFloor`, `SpeedCeiling`, `TargetMach`, `HasExplicitSpeedCommand`.
  - `aircraft.Procedure.*` (SID/STAR via-mode, active procedure IDs, `DestinationRunway`, written only through `AircraftProcedure.SetDestinationRunway(runway, fromStar)`; `ClearActiveStar` clears it only when `DestinationRunwayFromStar` is set).
  - A fresh `PhaseList` installed on `aircraft.Phases` (approach/pattern/ground handlers do this).
- **Return** `CommandResult(true, message)` on success or `CommandResult(false, reason)` on failure. Success messages are joined for the RPO. A handler that knows the pilot's own words sets `PilotReadback` (success) or `PilotUnable` (refusal) on the result; see [Handler-built readbacks](#handler-built-readbacks).
- **Never move the aircraft directly.** Physics reads `Targets` next tick and turns/climbs/accelerates toward them ([tick-loop.md](tick-loop.md)).

The convention is: **command handlers set `Assigned*`; physics reads them.** `ApplyHeading` (`FlightCommandHandler.cs`) is the canonical example —
it clears the active procedure, clears `NavigationRoute`, sets `TargetTrueHeading` (true) + `AssignedMagneticHeading` (magnetic) + clears
`PreferredTurnDirection`, then returns `Ok(...)`. It does **not** touch `aircraft.TrueHeading`.

### The Force* exception

`ApplyForceHeading` (`FlightCommandHandler.cs`), `ApplyForceAltitude`, `ApplyForceSpeed`, and the WARP verbs deliberately **teleport** by writing
`aircraft.TrueHeading` / `aircraft.TrueTrack` / `Altitude` / `Position` directly, in addition to the targets. These are the sim-control bypasses
(`IsSimControlBypass`) that skip the phase gate because the handler wipes phase/queue/route itself.

### Handler-built readbacks

A handler that resolves something the command text does not say (the goal a `PUSH` reaches, the bar a bare `RES` released) returns the pilot's words on `CommandResult.PilotReadback`, a `HandlerReadback(Command, Speech)` record: `Speech` is the clause (a `PilotSpeechText`, no callsign) and `Command` is the `CanonicalCommandType` of the command whose handler built it (`Pushback` / `PushbackMulti` for `PushAccepted`, `Resume` for the `RES` pre-clear).

`PilotResponder.BuildReadbackAsApplied` swaps `Speech` in for the clause of the compound's first command of that type (`IsCommandOfType`, by `CommandDescriber.ToCanonicalType`) and uses it once; a later command of the same type takes the next unused handler readback of its type, else reads back from its own parsed form, and a command of another type never takes it. A block can carry several (`CommandResult.PilotReadback` is the first, `MorePilotReadbacks` the rest, `PilotReadbacks` all of them, `WithPilotReadbacks` sets the list): every handler-built readback a captured block produces is kept, so "OC, PA" reads "on course, maintain 7200". The tower (phase-gated) path still reads only the driver's readback. The type tag is what lets a compound carry a pre-cleared `RES` and a `PUSH` without one clause landing on the other.

A `TAXI` builds its own route readback (`GroundCommandHandler.RouteReadback`, cut at the first hold short that stops the aircraft) and a `CROSS`/`RES` that releases a bar on a route in progress builds the continuation readback (`RouteContinuationReadback`: the crossing and the queued route up to the next stop). `CommandResult.TaxiRouteReadback` also carries what a TAXI's readback was read from (route, layout, the clearance as worded), so the block can read it again.

A block whose `CROSS` or `RES` names only crossings the TAXI readback already reads (`GroundCommandHandler.IsCoveredByRouteReadback`: runway-only, every bar of each named runway cleared on the route and at or before the readback's first stop) gets the TAXI readback rebuilt from the route's final state by `BlockTaxiReadback.Settle` (which replaces the block's TAXI readback and passes the others through), after the whole block has run, in both block runners (the normal block path and `ApplyTowerDriverSiblings`).

Both runners call `SettleBlock`, which judges a bare `CROSS` as the `CROSS` of the runway it cleared (`CommandResult.BareCross`).

The rebuild reads the named runway ends and an expedited `CROSS`'s "without delay", reads a bar only an uncovered command cleared as uncleared (the walk ends silently there and that command keeps its own clause), and lists the covered commands in `HandlerReadback.Covers`; `PilotResponder` drops each covered command's clause (matched by reference).

`CommandResult.PilotUnable` is the refusal counterpart and is a bare `PilotSpeechText`; it needs no tag because a refusal belongs to the one command that failed.

## Per-domain effect cheat-sheet

| Domain | Handler | What it mutates / installs |
|---|---|---|
| **Flight** | `FlightCommandHandler` | Heading/alt/speed/squawk/turn-rate. Heading verbs call `ClearActiveProcedure` + clear `NavigationRoute` + set `Assigned*` + `PreferredTurnDirection`. CM/DM, the VFR altitude restriction (`CM A`/`CM B`) and force altitude each cancel both the climb via (`SidViaMode`, `SidViaCeiling`, `ClimbViaTargetFt`) and the descend via (`StarViaMode`, `StarViaFloor`) through `CancelViaClearances` (PTAC calls it too) and set `TargetAltitude`/`AssignedAltitude`. `PA` (`ApplyMaintainPresentAltitude`) is a CM at the present altitude rounded to 100 ft toward travel (`ApproachCommandHandler.PresentAltitudeRoundedToTravel`), read back "maintain {alt}" whichever way it rounded, and refused on the runway (`LineUpPhase`, `LinedUpAndWaitingPhase`) and in `TakeoffPhase`. A vector ends a climb via through `ClearActiveProcedure`; a route ending at the SID's last constrained fix does not (`FlightPhysics.ClearProcedureState` keeps a climb via below its top), and reaching the top flown (`FlightPhysics.FlownClimbViaTopFt`: the top capped at a lower filed cruise, never below a floor still ahead) within 20 ft with no route left does (`FlightPhysics.ApplyClimbViaAltitude`, leaving the round altitude held, `HeldClimbViaTopFt`, as `AssignedAltitude`, never the lower cruise). Force* teleport. |
| **Navigation** | `NavigationCommandHandler` | JRADO/JRADI/DEPART/CROSS multi-fix routing, STAR (`DispatchJarr`) and airway (`DispatchJawy`) resolution into `Targets.NavigationRoute`, climb/descend-via mode. `DispatchClimbVia` clears `AssignedAltitude`, supersedes earlier crossings the same way (with the SID's published restrictions, `ActiveSidRestrictions`) and sets `ClimbViaTargetFt` from `ResolveClimbViaTarget`: `CVIA nnn`, else the SID's TDLS "EXC MAINT" altitude, else its TDLS `defaultInitialAlt`, else the highest altitude published on the flown legs, else present altitude with a warning; never below present altitude, never from the PDC initial-altitude menu. Both via handlers also cancel the ATC speed assigned before them (`CancelEarlierAssignedSpeed`: `FlightCommandHandler.CancelAssignedSpeedKeepingProcedureFloor`, which keeps a minimum crossed at a published "at or above" speed, then `RestoreCrossedPublishedCeiling` on a STAR) unless `SpeedStandsUnderClearance` finds the speed in force accepted in the clearance's own transmission or a later one (`ControlTargets.AssignedSpeedTransmissionId`, stamped in `CommandDispatcher.ApplyCommand` when SPD, SPEEDF, the forced final-approach speed, MACH or RFAS applies and cleared by `FlightCommandHandler.CancelAssignedSpeed`; judged when the clearance fires, so a speed of the same transmission that has not fired, never fires or is refused does not stand; a crossing speed does not count; 7110.65 5-7-1.c), and `SupersedeEarlierCrossingRestrictions` judges the speed half on `NavigationTarget.SpeedTransmissionId` apart from the altitude half on `CrossingTransmissionId`: a fix's speed resets only when an earlier transmission stamped it, it carries a speed revert, or the via procedure publishes the fix, to the pending or active approach clearance's published speed (`ClearedApproachSpeeds`), else the via procedure's, else none. `DispatchDescendViaExceptSpeed` (DVXM) refuses before any change (no STAR, a fix off the STAR part of the route, a Mach below FL240), applies the speed or Mach through `ApplySpeed`/`ApplyMach`, stamps it with its transmission so the `DispatchDescendVia` it then runs keeps it, and puts the end on the named fix (`PlaceExceptSpeedEnd`, `SpeedResumeKind.ExceptSpeed`); with no fix there is no end. `DVIA SPD n FIX` sets only the speed stamp and is refused before any cancel when the fix is off the route; `DispatchClimbVia` clears `SpeedRestrictionsDeleted` as `DispatchDescendVia` does. Both apply the first constrained fix through `FlightPhysics.ApplyViaClearanceFixConstraints` (`ApplyFirstConstrainedFix`): a lower speed there is left to the speed planner, a higher one or an at-or-above floor applies at once. `DispatchDescendVia` clears `AssignedAltitude`, ends any climb via (`ClimbViaTargetFt`, `SidViaCeiling`, and `SidViaMode`, which switches descent planning off) and, through `SupersedeEarlierCrossingRestrictions`, drops the pending reverts of every CFIX / constrained-DCTF crossing from an earlier transmission and restores the STAR's published altitude restriction at that fix (`PublishedStarRestrictions`, overlaying only the enroute transition `FlownEnrouteTransitions` finds, the same check DVXM uses for its fix); a CFIX or constrained DCTF in the DVIA's own transmission (same `DispatchContext.TransmissionId`) keeps its crossing, and the DVIA records its transmission in `AircraftProcedure.StarViaTransmissionId` (`DispatchClimbVia` does the same in `ClimbViaTransmissionId`). `DispatchCrossFix` takes no reverts and leaves `AssignedAltitude` alone only when `ViaAppliedInTransmission` finds a via clearance of its own transmission already applied, so a CFIX queued beside a via clearance that was dropped (`DELAT`, `DELCOND`, a lateral split, a chain abort) or refused keeps its reverts, and one given while an earlier transmission's via is in force sets `AssignedAltitude` and captures reverts. Its altitude reverts (and those of the last constrained fix of a constrained DCTF in `FlightCommandHandler`) are captured only when `AltitudeRevertReversesTravel` is false, i.e. going back continues the direction of flight from present altitude toward the crossing altitude; otherwise none is stored, the crossing altitude is assigned (DCTF sets `AssignedAltitude` to it directly) and an aircraft already at the crossing altitude keeps its revert. When the cleared altitude (`NavigationCommandHandler.ClearedAltitude`: the assigned altitude, else the TDLS "maintain" a bare CTO stored in `SidInitialAltitudeFt` for an IFR flight with no via clearance in force and no active or pending approach clearance) already lies strictly beyond an at-or-above or at-or-below crossing bound, or strictly inside a window (equal to the bound does not count; `NavigationCommandHandler.CrossingBoundMetByClearance`), the CFIX (and a constrained DCTF's last fix) leaves `AssignedAltitude` as it is and the aircraft flies to it, at the bound-crossing rate while still on the wrong side of the bound (`FlightPhysics.BoundCrossingRate`), then at the normal rate; under any via mode the rule never applies; a plain "at" crossing and an aircraft with no cleared altitude (no assignment and no maintain) are unchanged; a crossing above the maintain is not met, so it assigns the crossing altitude and climbs, and a DCTF's last fix is judged the same way. Activating a TDLS climb via (`OverlayPublishedRestrictions`) that restores a fix's published altitude over an earlier crossing also clears that fix's altitude reverts; its speed reverts stay. Speed reverts are unaffected. The stamps clear wherever their via mode clears and when `RewindTransmission` rolls back a refused transmission. A route change that clears or truncates `Targets.NavigationRoute` (JRADO/JRADI/JAWY, JARR, JFAC/JLOC here; DCT, heading vectors and DCTF in `FlightCommandHandler`; the MTR route load) takes the pending speed reverts first (`TakePendingSpeedReverts`) and applies them once its new state is in place (`ApplyTakenSpeedReverts`, or `ClearRouteApplyingSpeedReverts` for a plain clear), so a crossing speed does not outlive its dropped fix; a constrained DCTF with crossing speeds applies them on the emptied route and carries what they restored past its own last speed fix, and `MakeTurnPhase` applies them when a 360/270 turn starts. RFIS/RTIS visual-acquisition (need `ctx.Weather`/`ctx.FindAircraft`). `DispatchJfac`/`DispatchHoldingPattern` install a fresh `PhaseList`. |
| **Approach** | `ApproachCommandHandler` | CAPP/JAPP/PTAC/CVA/`EAPP VIS` (`TryExpectVisualApproach`; CVA is runway-first or airport-level, a runway-less one clears the expected visual at a towered field (else is refused, via `DispatchContext.ToweredAirports`) and otherwise gets a pilot-chosen runway; `CVA 28R` and a bare `CAPP` that clears an expected visual carry a handler-built `PilotReadback`; a visual expectation `VIS28R` in `Approach.Expected` names no CIFP procedure, so bare CAPP clears it and bare JFAC is refused) (JFAC/JLOC are `NavigationCommandHandler.DispatchJfac` — see Navigation row). Deferred clearance → `aircraft.Approach.PendingClearance`; immediate → `aircraft.Phases = new PhaseList { AssignedRunway, ActiveApproach }`. Procedure-turn engagement (see [phases.md](phases.md)). PTAC (`TryPtac`: `ResolvePtacHeading`, then `ApplyPtacTargets`) turns the way an `L`/`R` before its heading says, setting `Targets.PreferredTurnDirection` (without one the shorter turn stands, and `PH` keeps the earlier direction), and reads it back as "turn left heading …" (`PtacReadback`); it sets `TargetAltitude` and `AssignedAltitude` to its altitude (`ResolvePtacAltitude`: explicit, else for `PA` the assigned altitude when no via was issued after it, else the present altitude rounded toward the direction of travel) and clears both via modes, the altitude floor/ceiling and expedite. Every approach clearance runs through `CommandDispatcher.ApplyApproachClearance`, which cancels the previously assigned speed (`CancelSpeedsForApproachClearance`, §5-7-1.d; it also ends `LastCrossedPublishedSpeedKts`), restores the pre-clearance speed when the clearance is refused or `SpeedStandsUnderClearance` finds the speed restated, and on success drops every fix's speed reverts (`DropSpeedReverts`) and gives each fix whose speed an earlier transmission stamped its published speed back (`RestorePublishedSpeedsOfEarlierCrossings`: `ClearedApproachSpeeds`, read from the clearance's `ApproachClearance.TransitionName` transition then the common legs, else the active STAR's, else none; a pending clearance restores when issued), keeping its own transmission's crossing speeds (`KeepTransmissionCrossingSpeed`). A later transmission's SPD, SPEEDF, SPDN, MACH, SMAX, RNS, RPS, DSR or RFAS cancels the speed half of earlier crossings the same way (`NavigationCommandHandler.CancelEarlierCrossingSpeeds`, called from the `FlightCommandHandler` apply methods once the speed state is set): published speeds back through `RestorePublishedSpeedsOfEarlierCrossings`, every speed revert dropped (`DropSpeedReverts`, per fix `ClearSpeedReverts`), crossing altitudes kept. An instruction in the crossing's own transmission leaves the crossing speed in force and `PlaceSameTransmissionRevert` puts what the instruction set on the route as the one pending revert, on the last controller-set fix: `NavigationTarget.RevertResume` (`SpeedResumeKind` Normal/Published/Deleted for RNS/RPS/DSR, applied past the fix by `FlightCommandHandler.ApplySpeedResume`) via `PlaceResumeRevert`, SMAX's re-arm (`PlaceSpeedMaxRevert`), the Mach hold (`PlaceMachRevert`), else the plain speed, assignment and bounds (`PlacePlainRevert`: `RevertSpeedFloor`/`RevertSpeedCeiling`, restored past the fix only when captured, so a live bound with no capture survives). A CFIX restating a crossing speed on the same fix keeps the first revert (keyed off `SpeedTransmissionId`, or `FlightPhysics.IsControllerSetSpeed` for a fix with no stamp, such as one from a block restored without a transmission id). CAPP and PTAC restate a standing same-runway in-trail reduction via `RestateStandingInTrailReduction` (§5-7-1.c — see [approach-and-pattern-geometry.md](approach-and-pattern-geometry.md#construction-call-sites)). `IsOnFinal(aircraft, runway, layout)` tests against the landing threshold of the layout it is given. `ClearArrivalProcedureState` tears down STAR/pending/expected/route on airport change. |
| **Pattern** | `PatternCommandHandler` | `TryEnterPattern`, pattern direction/turn/extend/size/offset/S-turn mods, option ops (T&G/S&G/low-approach/option), hold-orbit/hover, CLAND/LAHSO/CLC/GA. The entries and `CVA` take an optional `A025` at-or-above floor and `CNCLALT` cancels it (`PatternFloorToken.TryStrip`, `PatternAltitudeFloor`; see [approach-and-pattern-geometry.md](approach-and-pattern-geometry.md)). Builds/mutates pattern `PhaseList`. Classified **VFR-only** by `VfrCommandPolicy.RequiresVfr`, except an `LA` with no traffic pattern; the client is what gates it. |
| **Departure** | `DepartureClearanceHandler` | CTO/LUAW/CTOC state machine. `TryCancelTakeoff` (`DepartureClearanceHandler.Cancel.cs`) cancels the clearance the aircraft holds, a line-up clearance included (`TakeBackInHand`); ones that still wait are the dispatcher's (`CommandDispatcher.TakeBackClearance.cs`, which `CTOC`, a runway `HS` and `HOLD` share). `TryDepartureClearance` branches on current phase: `HoldingShort` / `Taxiing` (stores clearance for later) / `LineUp` / `HoldingInPosition`. Installs `LineUp → [LinedUpAndWaiting] → Takeoff → InitialClimb` tower phases; stores `Phases.DepartureClearance`. A CTO, or a LUAW with a runway assigned, to an aircraft holding short of a **taxiway** (`GroundCommandHandler.HeldShortTaxiway`) goes through `TakeoffFromTaxiwayHold`: an implicit `TAXI {twy} RWY {assigned}` (expedite and a commanded taxi speed carried over; the dispatcher's `TaxiDispatch` supplies the world's aircraft and the active runways, with auto-cross forced off), then the clearance is stored on the new route. Before installing, `TrafficOnImplicitTaxi` resolves the route with `GroundCommandHandler.ResolveTaxiRoute` (nothing installed) and asks `TaxiPathTraffic.StandingOnPathAhead` for aircraft at rest on it up to the destination runway's bar; one found refuses the clearance at once as `PilotUnable` (`PilotResponder.BuildUnableTrafficOnTaxiway`, naming the taxiway the traffic stands on) and the aircraft stays held. The result's `TaxiwayHoldTakeoff` (`IntersectionDeparture` / `OtherEntry` / `StaysHeld`) is what `CommandDispatcher.ApplyClearedForTakeoff` (CTO) or the LUAW case (`PilotResponder.BuildLineUpAndWaitAtTaxiwayHold`) builds the readback from, and a taxiway that does not reach the assigned runway (or no assigned runway) keeps the hold, `StaysHeld`. A LUAW that lines up at the intersection sets `PhaseList.LineUpIntersectionTaxiway`, which the later CTO readback names ("at E"); the takeoff roll, a cancelled clearance, or leaving line-up and wait by anything but the takeoff clears it. Pattern-relative modifiers classified **VFR-only** by `VfrCommandPolicy.IsVfrOnlyDeparture`; the client is what gates them. |
| **Ground** | `GroundCommandHandler` | Taxi/pushback/hold-short/cross/exit/follow/give-way/break/go. The routing methods (`TryTaxi`, `TryTaxiAuto`, `TryReRouteTaxi`, `TryPushback`, `TryHoldShort`, `TryFollow`, `TryAirTaxi`, `TryLand`, `TryCrossRunway`, `TryApplyRouteCrossingsAndHoldShorts`) take an `AirportGroundLayout? groundLayout`; the rest (`TryAssignRunway`, `TryHoldPosition`, `TryResumeTaxi`, `TryGiveWay`, `TryBreakConflict`, `TryGo`, `TryExitCommand`) don't. `TryApplyRouteCrossingsAndHoldShorts` (plans the listed crossings and the explicit hold-shorts first, then applies both, so a refusal changes nothing) is the shared engine behind both `RES … CROSS … HS …` and multi-runway `CROSS … HS …`; single-runway `CROSS` keeps its own path (immediate-satisfy + destination-runway far-side crossing). On the phase path the layout is `ctx.GroundLayout` (see `TryApplyTowerCommandCore`); on the `ApplyCommandCore` path (AirTaxi/Land/CTOPP) it is `aircraft.Ground.Layout`. Installs/mutates ground `PhaseList`. `TryReRouteTaxi` (`RTAXI`, `ReRouteTaxiCommand` wrapping the typed `TaxiCommand`) copies the held route's destination (`DestinationParking` / `DestinationSpot`, or the `DestinationRunway` hold short) and NODEL into a `TaxiCommand` and runs it through `TryTaxiCore` with `ClearsHeldCrossing` false, so routing, warnings and replace-plan rule are TAXI's; the result's `ReRouteAppliedAs` is the applied TAXI, which the readback builder swaps in for the RTAXI. A stored LUAW/CTO is kept when the new destination-runway hold sits on the same node, else voided with a pending warning (`CarryStoredDepartureClearance`), and no dropped-clearance note names it (`TaxiCoreOptions.KeepsStoredDepartureClearance`); refusals are operator guidance, never a pilot "unable". `TryTaxi` resolves through `TaxiPathfinder.ResolveExplicitPathDetailed` so it can react to the structured `PathfindingFailure`; every pathfinder call passes the aircraft's category and wake class (`WakeTurbulenceData.WakeClassForType`, which selects the one-way constraints that bind). A plain `TAXI` naming no taxiway, only a gate/helipad/spot, from inside the ramp (`RampLaneReposition.StartsOffMovementArea`) is **ramp-confined** (`ResolveRampConfinedRoute`: the ramp graph, else one cut across the ramp via `RampLaneReposition.TryPlanRampConfinedRoute`, else a spot line-up that stays inside the ramp); with none it is refused with `Unable, need a route to spot X. To auto-route it: TAXIAUTO $X` (`RampConfinedRefusal`) and no recovery below runs. `TAXIAUTO`/`TAXIALL` (`TaxiCoreOptions.IsTaxiAuto`) are never confined and carry no uncleared-taxiway advisory; a plain TAXI's readback (`BuildTaxiReadback`, `TaxiReadbackInputs`) warns `taxiing via X — not in the route issued` for each uncleared movement-area taxiway and names the route's `ImpliedLanes`. See [`ground/pathfinder.md`](ground/pathfinder.md#a-bare-taxi-to-a-gate-or-spot-from-the-ramp-stays-in-the-ramp). Recovery ladder, in order: (1) a **first** cleared taxiway that is a parallel sibling ramp lane the map does not connect (SFO M3 → M4 / M5, from a gate or mid-lane) is honoured by a free-space cut across the apron onto it — `RampLaneReposition.TryPlan` returns a route whose first segment is a `VirtualNode` leg, see [`ground/pathfinder.md`](ground/pathfinder.md) (issue #396); (1b) a `@parking` / `$spot` clearance whose **last** cleared lane is a ramp taxilane the map does not join to the stand's sibling lane (OAK `TAXI V T TE @22`) — `DestinationUnreachable` blaming no taxiway — is honoured by taxiing the lane to the point nearest the stand and cutting across the apron onto the stand's lane (`RampLaneReposition.TryPlanDestinationCut`, issue #400), readback unchanged; (2) a parking start whose first cleared taxiway is `TaxiwayNotConnected`, is **not** such a lane, but lies within `GateAdjacentTaxiwayMaxFt` (450 ft) with no runway centerline between (`AirportGroundLayout.RunwayCenterlineBetween`) is retried without it and warned `unable via K — no ramp connection from the gate; taxiing via M3` (`TryDropGateLeadOut`); (3) the older contradictory-via drop for `@parking`/`$spot` destinations (`TryDropContradictoryVia`) runs right after it. Both return a `DroppedTaxiwayRoute` whose `DroppedName` becomes the `CommandResult.EffectiveCommand` the solo readback verbalizes and whose `Command` is the clearance as applied (used for the route summary's runway/turn-hint context). |
| **Military routes** | `MilitaryRouteCommandHandler` | CMTR/MTRA/XMTR/SAYEXIT (7110.65 §9-2-6) and CAR (§9-2-13). Kept out of `NavigationCommandHandler`, which is already large; military routes are a self-contained domain with their own database dependency. Installs a fresh `PhaseList` holding `MilitaryRoutePhase` (training route or refueling track) or `AerialRefuelingAnchorPhase` (anchor orbit). Picks which published direction of a refueling track is meant from the aircraft's position — the clearance does not say. Takes `DispatchContext` for `ListAircraft`, used to warn when a second aircraft is cleared into an occupied route. `CMTR` on a refueling track and `CAR` on a training route each point at the other. See [military-training-routes.md](military-training-routes.md). |
| **Contact** | `ContactCommandHandler` | CT / MON / FCA — pure pilot-speech, **no flight-control mutation**. Resolves a target position to a frequency via `ctx.ArtccConfig` (a facility word or radio name through `FacilityWordResolver`, which reads the aircraft's airport from `ContactAirport.Of`, `ctx.StudentPosition` and `ctx.AtcPositions`; else a frequency, callsign or TCP code, a shared frequency ordered by `FindPositionsByFrequency`), queues a pilot readback, sets `aircraft.TunedPosition` (a resolvable target's position, the track owner for a bare CT, else `TrackOwner.Elsewhere`; for a student or AI-controller command, while a scenario preset's leaves the tuning alone; any origin naming the student's callsign puts the pilot back on the student, `TunedPosition` null), and stamps `CompletedAtSeconds`/`CompletionReason = HandedOff` on the first CT/MON/FCA. `HandleMonitor` shares CT's target resolution, is refused airborne and sets the monitoring mark ([solo-training-pilot-speech.md](solo-training-pilot-speech.md) "Monitoring pilots"). |
| **Flight plan** | `FlightPlanCommandHandler` | `TryChangeDestination` (APT/DEST) only — canonicalizes the airport via `NavigationDatabase.TryResolveAirport`, rejects unknowns, and clears arrival-procedure state when the destination actually changes. Reached through `ApplyCommandCore`'s `ChangeDestinationCommand` arm (`CommandDispatcher.ChangeDestination`) for the bare, preset and conditional forms alike; the router's aviation arm records the bare form as text. |

**A later maintain cancels only the `Atc`-sourced crossing altitudes of earlier transmissions.** A CM/DM (`NavigationCommandHandler.CancelEarlierCrossingAltitudes`) walks the route it acts on, the pending SID route while a handover is pending, else the live route, and for each `Atc` crossing stamped before its transmission puts back the procedure's published restriction (the SID's while pending; on the live route the STAR's, else the SID's while `ActiveSidId` names one, else none) and drops the altitude reverts. The crossing's speed and speed reverts stay, and so does a crossing of the maintain's own transmission: the controller's maintain supersedes the controller's earlier crossings, never the chart's. Crossing speeds are cancelled only by a later speed instruction (`CancelEarlierCrossingSpeeds`).

## VFR / IFR gating is classification here, enforcement in the client

**The dispatcher does not gate on flight rules.** It applies whatever it is given to whatever aircraft
it is given. Since issue #317 the VFR-only restriction is a controller preference
(`VfrCommandsForIfr`: `None` / `EnterFinalOnly` / `All`, default `EnterFinalOnly`) that the desktop
client enforces before a command reaches the wire. What lives in Yaat.Sim is the *classification*:

`src/Yaat.Sim/Commands/VfrCommandPolicy.cs`

- `RequiresVfr(command)` — the long list of pattern/option/hold verbs (ELD…EF, MLT/MRT, TC/TD/TB, EXT,
  SA/MNA, the 360/270 orbits, PS, MLS/MRS, OFL/OFR, CA, TG/SG/COPT, LA with a traffic pattern, HPP\*/HFIX\*).
- `IsVfrOnlyDeparture(departure)` — the three pattern-relative departure modifiers: a relative turn
  off runway heading (`MR{N}`/`ML{N}`), a pattern-exit departure (`MRC`/`MLC`, `MRD`/`MLD`), and
  closed traffic (`MLT`/`MRT`). Given to an IFR departure they abandon its SID or filed route with no
  amended clearance. Everything else — bare `CTO`, an assigned heading, `CTO RH`, present-position
  hover, `OC`, and `DCT`/`TLDCT`/`TRDCT` — is a routine IFR clearance and is never gated.
- `IsVfrOnly(command)` — the union: the above plus `FOLLOW` and `CM A`/`CM B`.
- `AllowsForIfr(command, mode)` — whether an IFR aircraft may receive it under a given mode.

Client side, two independent surfaces consume that:

- `Yaat.Client/Services/VfrCommandGate.cs` — typed, speech-mapped, and favorite/macro commands, wired
  into `MainViewModel.SendCommandAsync`. It re-parses the canonical string through `CommandParser` to
  get typed commands, so no verb list is duplicated.
- `Yaat.Client.Core/ContextMenus/AircraftCommandApplicability.cs` — the right-click menus, which enforce by not
  offering the item. Menu send paths call `Connection.SendCommandAsync` directly and never reach
  `SendCommandAsync`, so both surfaces are needed.

> A new pattern-ish verb must be added to `VfrCommandPolicy.RequiresVfr`, or the client will offer and
> forward it for IFR traffic regardless of the controller's setting. Scenario presets, solo training,
> and any non-desktop front-end are ungated by design — they behave as `All`.

## Dimension classification

`ClearConflictingBlocks` is dimension-aware. Each command declares which axes it seizes when it fires as `CommandDefinition.FiredDimension` on its registry row (`Lateral`, `Vertical`, `Speed`, `Ground`, `All`, or `None`; `QueuedDimension` beside it is the waiting side), and `CommandDescriber.GetCommandDimension` returns it. Tower commands are `All`; ground (surface) commands
are `Ground`; ClimbVia/DescendVia and DepartFix are `Lateral | Vertical`; holds are `Lateral`. A new heading command clears queued lateral blocks
but leaves a queued altitude block alone; mixed-dimension blocks are split via `SplitBlockNonConflicting`.

**CrossFix is not lateral; DepartFix is.** `DispatchCrossFix` stamps the restriction on the fix when it is already on the route and appends it when it
is not, leaving every other fix and restriction untouched — so `CFIX` is `Vertical` (plus `Speed` only when a speed was given) and a hand-built
descend-via chain never cancels the lateral work the aircraft is flying toward. `DispatchDepartFix` does the opposite: it replaces `NavigationRoute` and sets a departure heading, so it stays lateral.
A fix ahead on the route keeps the route to it: the fixes after it are dropped, and the fix is rebuilt at its route position (keeping its crossing restrictions) rather than moved, so a STAR's published FM course on that terminating leg no longer overrides the heading at the fix (readback "Depart {fix} heading {hdg}"). A fix not on the route clears the route and installs the fix alone, going direct (readback and RSP "Proceed direct {fix}, depart {fix} heading {hdg}", 7110.65 5-6-2.a.1; `NavigationCommandHandler.DepartFixResult` builds both, the RSP being the readback sentence-cased). `HOLDP` still goes direct.

**A vector or `DEPART` ends the STAR's published restrictions.** A heading verb calls `ClearActiveProcedure` (the STAR, its descend via and the last published speed end) and clears `NavigationRoute`, so the published altitude and speed restrictions that rode on the route's fixes go with it, and a crossing speed on a dropped fix reverts rather than outliving it (`ClearRouteApplyingSpeedReverts`). `DEPART` clears the route at the depart fix the same way, but a crossing-restriction speed the controller stamped on that fix is an ATC-assigned speed, not a published one, so `BuildDepartBlock` keeps it as the aircraft's `SpeedCeiling` through the turn (7110.65 5-7-1: only an approach or a via clearance cancels it).

**Incoming vs. queued is a different question.** `GetCommandDimension` (the registry's `FiredDimension`) answers "what does this command seize when it fires" — which is what the
*incoming* compound is measured by. What a block that is still *waiting in the queue* occupies is `CommandDescriber.GetQueuedCommandDimension` (the registry's `QueuedDimension`), and
`SplitBlockNonConflicting`'s per-command keep test must use that one. The two diverge for pattern entries, approach clearances, and holds
(`HPP*`/`HFIX*`/`HP`): an incoming `ERD` or `CAPP` takes all three axes (so issuing one clears the whole queue),
but one sitting behind a `DCT` or `AT` condition is only a lateral plan — a fresh vector or DCT replaces it and must cancel it, while an altitude or
speed assignment issued on the way to the fix must not.

Only the instance-sensitive verbs are decided in code, because their dimension depends on an argument: `CTO`/`CTOPP` (`TakeoffClearanceDimension`: the departure instruction and assigned altitude), `CFIX` (`Vertical`, plus `Speed` when given) and `EXP` (`Vertical` with an altitude, else `None`). Every other verb returns its registry `FiredDimension`; the push verbs (`PushDefinition`/`PushMultiDefinition`) fire `Ground` and a pattern entry fires `All`, fixed in the registry helpers. `ClassifyCommand` no longer affects the fired value.

> Never call `aircraft.Queue.Clear()` / `aircraft.CommandQueue.Clear()` inside a handler to "reset" state — that defeats parallel-block survival.

> A queued block's per-command dimensions must never all read `None` when the block reports a conflict in aggregate: the block then survives every
> supersede, and the moment the block ahead of it is marked complete-because-superseded the queue advances straight into it. That is exactly how
> `RELR 20` used to turn an aircraft 20° right and then hand it back to the downwind it had just been vectored off.

## Dry-run safety

`DryRunValidate` (`CommandDispatcher.DryRun.cs`) clones the aircraft (`AircraftState.FromSnapshot(aircraft.ToSnapshot(), ctx.GroundLayout)`) and runs
**only the first block** on the clone via `DryRunApplyCommand`, which tries `TryApplyTowerCommand` first (if phases are active) then
`ApplyCommand`. The dry-run context overrides `Rng = new Random(0)`, `AutoCrossRunwayMode = AutoCrossRunwayMode.Off`, and crucially
`TerminalEmitter = null`. `ValidateDctFixes` stays as dispatched: the real path clears pending work before applying the first block, so a DCT-fix rejection that only surfaced there would destroy unrelated queue state.

> Handlers must be **clone-safe**: any write to a singleton, a sibling aircraft, or anything not on the cloned `AircraftState` leaks out of the
> dry-run. `TerminalEmitter` is nulled specifically so SAY-class verbs (the `SayAltitude` arm and its siblings in `ApplyCommandCore`) don't broadcast phantom pilot transmissions on the
> throwaway clone.

**The dry-run models the real path's queue clear.** Right after building the clone, `DryRunValidate` runs
`ClearConflictingBlocks(clone, GetCompoundDimensions(compound), …)` so a block whose apply *reads the queue* (a pattern modifier scanning for a queued
entry) is validated against the same post-clear queue the real aircraft will present. Without it a modifier-led compound passed dry-run against the
intact clone queue and then failed on the real aircraft after the wipe had already destroyed the queued entry — a silent wipe-then-fail (#296).
Mutating `clone.Queue` is safe: the clone is a discarded snapshot round-trip. A conditional first block returns before any of this — "fire-time
evaluation owns this" — so a missing handler arm behind `AT`/`LV` is never caught here (see "Adding a new command's effect", step 6).

## Triggered re-dispatch (`BuildApplyAction`)

`BuildApplyAction` (`CommandDispatcher.FiredBlock.cs`) builds the closure stored on a queued `CommandBlock` and run when its trigger fires
([tick-loop.md](tick-loop.md), the `UpdateCommandQueue` step). It captures the parsed commands and the `DispatchContext`, then for each command:

1. If a phase is active, try `TryApplyTowerCommand` first (mirroring the user-typed path). This is why queued tower verbs (`TAXI … ; CTO MRT`) re-fire
   correctly after a phase transition instead of hitting the no-dispatcher-arm fallback.
2. If `TryApplyTowerCommand` returns the `PhaseShouldBeCleared` sentinel, run the same phase-clear sequence as `DispatchCompoundCore`, then apply via
   `ApplyCommand` against the cleared state. We're already past validation here (the block was enqueued through the same dispatcher).
3. Otherwise fall back to `ApplyCommand`.
4. After a *successful* apply, call `NotifyPhaseCommandAccepted`.

The closure takes `(AircraftState, bool firedFromQueue)`: the dispatcher's `ApplyBlock` passes false, `FlightPhysics.ApplyBlock` true, and the bool reaches `TryApplyTowerCommand`.

`ResultReachesController(ctx, firedFromQueue)` is false for a scripted command, a deferred payload firing (`PreserveConditionals`: `WAIT`, `BEHIND`, the pilot's reaction delay) and a queued block firing; the `TAXI`/`TAXIAUTO` handler (`TaxiDispatch.ResultReachesController`) then sends the push turn-about warning and the route's own warnings (`GroundCommandHandler.RouteWarningsFor`: one-way, not-in-clearance, occupied stand) through `PendingWarnings` instead of the result line. A scenario preset's success therefore echoes no `[Preset] <warning>` line; `ReportPresetOutcome` reports only a failure.

**Track commands are excluded from the closure.** `TrackEngine.IsTrackCommand` verbs (`HO`/`TRACK`/`DROP`/`ACCEPT`/…)
have no arm in `ApplyCommandCore`, so a triggered `AT FIX HO 2B` would hit the no-dispatcher-arm fallback. `CreateBlock`
therefore omits track commands from the `ApplyAction` and flags the block `HasTrackCommand`; when the trigger fires,
`SimulationEngine.ProcessTriggeredTrackBlocks` (run inside `TickPhysics`, shared by the standalone sim and the
server tick) dispatches them through `TrackEngine.Dispatch` — the one path with the live `SimScenarioState` and
ARTCC config needed to resolve the target. `TrackApplied` guards against the per-sub-tick scan re-firing and
survives snapshot restore (the post step re-parses `SourceCommandText` when `ParsedCommands` is dropped by
`FromSnapshot`). Immediate (unconditional) track-command presets are routed straight to `TrackEngine.Dispatch` by
`SimulationEngine.TryDispatchImmediateTrackPreset` before they ever reach `DispatchCompound`.

## Phase-acceptance notification

`NotifyPhaseCommandAccepted` (`CommandDispatcher.PhaseGate.cs`) releases phase-internal holds (e.g. the RV-SID runway-heading hold in `InitialClimbPhase`)
by calling `currentPhase.OnCommandAccepted(...)` — but **only after a command actually applied**, so a later validation/apply failure doesn't release
internal state prematurely. It is called both on immediate dispatch (after `DispatchWithPhase` returns `Allowed`) and at trigger-fire time in
`BuildApplyAction`.

> The Unsupported / phase-transparent / sim-control-bypass guards inside `NotifyPhaseCommandAccepted` look redundant for immediate dispatch but are
> **load-bearing for the triggered-block path** — queued blocks reach this helper without the pre-filtering `DispatchWithPhase` applies. The in-code
> comment warns against removing them.

## `DispatchContext` — bundled call-site state

`DispatchContext` (`src/Yaat.Sim/Commands/DispatchContext.cs`) is a `sealed record` of `required` properties threaded through every dispatch path and handler. Its fields
and which domains read them:

| Field | Read by |
|---|---|
| `GroundLayout` | The graph-routing `GroundCommandHandler` methods (via the phase path's `TryApplyTowerCommandCore`); the dry-run clone constructor; `ConvertGroundEntityCondition`. |
| `Rng` | `ApplyRandomSquawk` and anything needing deterministic randomness; overridden to `Random(0)` in dry-run. |
| `Weather` | RFIS/RTIS visual acquisition (nullable; commands fail gracefully when absent). |
| `FindAircraft` / `ListAircraft` | RTIS/FOLLOW relative-traffic lookups; GiveWay target validation; `RunwaySafetyAdvisor` occupied-runway scans (nullable). |
| `ValidateDctFixes` | `ApplyDirectTo` strict off-route fix check; forced off in the transparent path. |
| `AutoCrossRunwayMode` | `TryTaxi` / `TryTaxiAuto` auto-crossing-clearance behavior (with `ActiveRunways` for `InactiveOnly`); forced `Off` in dry-run. |
| `SoloTrainingMode` / `RpoShowPilotSpeech` | CT/MON/FCA pilot-speech routing. |
| `SoloTrainingMode` / `SoloRpoCommandsAllowed` | `RefusesRpoOnly`: the RPO-only verbs (`FOLLOWF`, the forced RTIS forms) are refused in solo training unless the scenario allows them. |
| `IsScenarioScripted` | The shadow gate refuses to take a live-traffic aircraft for a scripted dispatch; `DispatchOrigin` carries the AI/preset origin. |
| `TerminalEmitter` | SAY-class verbs broadcast through it; **nulled in dry-run / parser tests** so SAYs don't fire twice. |
| `ArtccConfig` | `ContactCommandHandler` target → frequency resolution; `RunwaySafetyAdvisor` safety-logic gate (nullable). |
| `AsdexSafetyLogicConfigs` | `RunwaySafetyAdvisor` safety-logic gate: the room's live Safety Logic configuration per facility (`AsdexSafetyLogicSeed.Empty` outside a scenario), read with `ArtccConfig` by `AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive`. |
| `ScenarioElapsedSeconds` | CT/MON/FCA handoff-completion stamp. |
| `SpeechContextFor` | `ContactCommandHandler`'s CT/MON/FCA readbacks (callsign form, contact frequency form): the engine's `PilotSpeechContextFor` on its sites, `PilotSpeechContext.Canonical` on non-answering paths and in tests. |
| `AtcPositions` | The scenario's resolved positions (empty outside a scenario): `FacilityWordResolver` takes the `AutoConnect` ones as online. |

The core fields are `required` so a future addition breaks at the compiler, not silently at runtime. **Add a new contextual flag here and set
it at the `SimulationEngine` / `RoomEngine` call sites — never pass it as a handler parameter.** The bundle exists to avoid signature creep.

## Non-blocking controller advisories (`PendingWarnings`)

Handlers that want to warn the RPO **without failing the command** append a string to `AircraftState.PendingWarnings`. The strings are drained every
tick (`SimulationWorld.DrainAllWarnings` → yaat-server `TickProcessor.BroadcastWarnings`) and broadcast as `"Warning"` terminal entries, rendered
amber in the client — so the advisory surfaces on the tick *after* the command's own response, decoupled from `CommandResult.Message`. The
string must not repeat the aircraft's callsign: the broadcast is per-aircraft and the client renders the entry as `<callsign>: <text>`. Its users:

- `SimulationEngine.JudgeTakeoffBeforeCrossing` (`Simulation/SimulationEngine.TakeoffCrossing.cs`) — 7110.65 3-9-10.d: in an RPO room, a human's unconditioned takeoff clearance with a runway still to cross on the way to the departure runway (`SituationFlagCalculator.RunwaysStillToCross`). Solo mode records a [finding](solo-training-evaluation.md#runway--wake--takeoff-clearance-with-a-runway-still-to-cross) instead.
- `MilitaryRouteCommandHandler.WarnIfRouteOccupied` — a second aircraft cleared onto an occupied MTR (7110.65 9-2-6.a).
- `GroundCommandHandler.PushTurnAboutNote` — a TAXI or TAXIAUTO after a push that must turn about (YAAT-718), when its result line does not reach the RPO (`ResultReachesController` false: scripted, deferred or fired from the queue); the text starts at "pushed facing …". An immediate typed TAXI carries the full sentence on its result line instead.
- `RunwaySafetyAdvisor` (`src/Yaat.Sim/Commands/RunwaySafetyAdvisor.cs`) — 7110.65 3-9-4 occupied-runway advisories: a landing-family clearance
  (CLAND/COPT/TG/SG/LA/LAHSO/CLANDF) onto a runway with traffic holding in position or taxiing to line up, and the reverse (LUAW while a still-airborne arrival
  holds a landing-family clearance for the runway — touchdown ends it, 3-9-4.a), plus `WarnIfTrafficOnFinal` on LUAW for live-traffic shadows within 6 nm of the
  final (3-9-4.d) and shadow occupants by geometry. Gated on the airport's vNAS ARTCC config and the room's live Safety Logic: suppressed only when
  `AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive` (reading `DispatchContext.AsdexSafetyLogicConfigs`) finds the airport's facility with an ASDE-X config with runway configurations and a live entry on one of them (CRC's Safety Logic covers the incursion there). While that facility runs LIMITED, or the room holds no live entry for it, the advisories fire.
  `WarnIfAnotherHoldingInPosition` (also on LUAW) is the 3-9-4.h reminder — a second aircraft lined up on the same pavement while the first
  still awaits its takeoff clearance — and is not safety-logic gated (the sim has no daylight or LA/LM staffing state, so it always fires).
  `WarnIfRunwayOccupiedForTakeoff` (#409) fires on CTO when another aircraft is holding in position on the runway without its own takeoff
  clearance (or a shadow occupies the surface): 3-9-6 same-runway separation. Also not safety-logic gated — the separation rule applies
  regardless of ASDE-X equipage. Called from `TryDepartureClearance` only when the aircraft is entering the runway now (hold-short,
  holding-in-position, mid-line-up, or taxiing onto the taxiway it held short of for an intersection departure — a CTO stored during taxi, or at a taxiway hold where the aircraft stays held, doesn't warn) and from `TryClearedForTakeoff` (CTO to an already-LUAW
  aircraft, the dual-LUAW case). A preceding arrival not yet clear of the runway — rolling out, on a rolling touch-and-go, stopped for a
  stop-and-go, exiting along the centerline, or airborne over the pavement — draws the 3-9-6 advisory (`WarnIfLandedTrafficBlocksTakeoff`; 3-9-6.b for the airborne-over-the-runway case, the parent paragraph for the on-surface bucket, which also catches a rejected takeoff),
  which is what covers the departure once touchdown has ended the arrival's 3-9-4.c hold on LUAW. An occupant that already holds its takeoff
  clearance, a rolling departure, and an arrival still on final all stay silent (anticipated separation, 3-9-5).
  This is why `PatternCommandHandler`'s clearance methods, `DepartureClearanceHandler.TryDepartureClearance`, and
  `DepartureClearanceHandler.TryClearedForTakeoff` take the full `DispatchContext`.

## Adding a new command's effect

Enum + registry + scheme + parser are covered in [architecture/command-parsing.md](architecture/command-parsing.md). Inside the dispatcher:

1. **Pick the switch arm.** Phase-interactive tower/ground verb → `TryApplyTowerCommandCore` (and `ApplyCommandCore` too if it can arrive without a phase or
   be queued/triggered). Plain airborne/nav/flight verb → `ApplyCommandCore`.
2. **Write the handler.** Read `AircraftState`, write `Targets.*` / `Procedure.*` or install a `PhaseList` (via `BuildMinimalContext` for the
   `PhaseContext`), return `CommandResult`. Keep it clone-safe.
3. **Declare the dimensions** on the verb's registry row (the `QueueDimensions` passed to `Bare`/`Cmd`: `FiredDimension` and `QueuedDimension`, both required) so dimension-aware queue
   clearing works; `ClassifyCommand` still maps the `TrackedCommandType` but does not set the fired value. A verb that seizes more axes when it fires than it occupies while it waits — anything that installs its own phase chain — declares the narrower `QueuedDimension`, or a queued instance of it will survive every supersede. Only a verb whose dimension depends on an argument gets a code arm in `GetCommandDimension`.
4. **Classify VFR/IFR** if applicable: add pattern/option verbs to `VfrCommandPolicy.RequiresVfr`; add departure-clearance modifiers to
   `VfrCommandPolicy.IsVfrOnlyDeparture`. The client gate and the context menus both read from there.
5. **Wire phase acceptance** — give the relevant phase a `CanAcceptCommand` arm (`Allowed` / `Rejected` / `ClearsPhase`, see [phases.md](phases.md)).
   A pure status verb that must never clear a phase goes in `CommandDescriber.IsPhaseTransparent` (broad list, fast path) and/or the dispatcher-local
   `IsPhaseTransparentCommand` (narrow list, phase gate). Put it on the **broad** list if it may ever ride alongside an interactive verb in a parallel
   block — that list is also what excludes it from driving the phase gate (see the two-lists footgun below).
6. **Verify the triggered path** — if the verb can be queued behind a trigger (`AT FIX` / `LV alt`), confirm `BuildApplyAction` re-dispatches it
   correctly (tower verbs need a `TryApplyTowerCommandCore` arm to avoid the no-dispatcher-arm fallback). The completeness tests (registry / scheme /
   describer per `CanonicalCommandType`) do not cover this: a verb can pass all of them, be documented, and have a working handler yet be broken
   behind any condition because nothing checks that an `ApplyCommandCore` arm exists. `DryRunValidate` returns early for a conditional first block, so
   the missing arm surfaces only as a "Triggered block failed during apply" warning mid-session, never at dispatch. A verb with its own
   `RecordedCommandKind` (a router arm that is not the aviation arm) gets no exemption — that arm sees only the bare, single-verb form, and scenario
   presets bypass the router entirely (`SimulationEngine.DispatchSinglePreset` → `DispatchCompound`). Always ask what happens when the verb arrives
   via a preset or behind `AT`/`LV`.
7. **Give it display names** — add an arm for the new `ParsedCommand` in **both** `CommandDescriber.DescribeCommand` (canonical short form) and
   `CommandDescriber.DescribeNatural` (user-friendly text). Without them the command falls through to the record's `ToString()` and leaks raw text
   like `"DeleteCommand { }"` into every queued-block description, the RPO ack, `SHOWAT`/`DELAT`, and the client "Pending Cmds" column (issue #226).
   `CommandDescriberCompletenessTests` enforces both switches cover every subtype, so a missing arm fails the build.
8. **Classify its tower plan write** — add the new `CanonicalCommandType` to `TowerPlanWriter.WriteOf` (`Situation/TowerPlanWriter.cs`): `PlanWrite.Nothing` unless the command states what the aircraft does after the runway. The switch has no discard arm, so the build fails until it is listed.

## Footguns / Pitfalls

- **The chaining contract lives in [command-chaining.md](command-chaining.md)** — per-category completion, the three advancement regimes, the fire-time abort-remainder rule, and the historical regression classes. A handler failure returned from a queued block's fire-time apply now discards that compound's remaining blocks.
- **Two switch surfaces, not one.** Add a phase-interactive verb to only `ApplyCommandCore` and a queued/triggered instance hits the
  no-dispatcher-arm fallback when it re-fires after a phase transition. Tower verbs that can be queued need an arm in **both** `ApplyCommandCore` and `TryApplyTowerCommandCore`.
- **`PhaseShouldBeCleared` is a sentinel value, not an exception** — detected by `ReferenceEquals`. The no-dispatcher-arm case is the typed
  `CommandResult.NoDispatcherArm` flag. Returning a generic failure where one is expected silently breaks tower-fallback routing.
- **Phase clearing is deferred until after dry-run.** `DispatchWithPhase` returns the sentinel rather than clearing in place; clearing before
  validation would destroy pattern/approach state on a command that then fails. Immediate dispatch, the triggered re-dispatch in
  `BuildApplyAction`, and `ClearArrivalProcedureState` (APT to another airport) all clear through `CommandDispatcher.ClearPhaseChain`.
- **Dry-run runs the first block on a clone.** Handlers must be clone-safe: any write to a singleton, a sibling aircraft, or off-clone state leaks
  out. `TerminalEmitter` is nulled in the dry-run context specifically so SAY-class verbs don't broadcast phantom pilot transmissions.
- **Never call `Queue.Clear()` in a handler.** Queue clearing is dimension-aware (`ClearConflictingBlocks` + `SplitBlockNonConflicting`); a handler
  that wipes the whole queue defeats parallel-block survival (a heading command should preserve a queued altitude block).
- **Build queued blocks only through `CreateBlock`.** Both the enqueue path (`EnqueueBlocks`) and the supersede-split path
  (`SplitBlockNonConflicting`) construct a `CommandBlock` from a list of `ParsedCommand`s; every field derivable from those commands
  (`Commands`, `Dimensions`, `HasTrackCommand`, `IsWaitBlock`, and the `ApplyAction`'s filtered command list) is derived inside `CreateBlock`.
  Hand-rolling a second construction site is how the split path twice lost `HasTrackCommand` and silently dropped a queued handoff. A caller
  rebuilding an existing block must still copy that block's live `WaitRemaining*` countdown and `TrackApplied` guard across — those are runtime
  state, not derivable from the commands. The condition label (`"at OAK: "`) is likewise not derivable: `BuildConditionLabels` produces it once
  from the `BlockCondition`, and `CreateBlock` stores it on the block as `DescriptionPrefix`/`NaturalDescriptionPrefix` so a split can re-apply it
  verbatim instead of re-deriving it from the lossy `BlockTrigger`.
- **Handlers write `ControlTargets`, never position — except Force\*.** `ApplyForceHeading`/`ApplyForceAltitude`/`ApplyForceSpeed`/WARP teleport by
  writing `aircraft.TrueHeading`/`Altitude`/`Position` directly. They are sim-control bypasses that skip the phase gate because they wipe
  phase/queue/route inside the handler.
- **VFR/IFR gating is classification in Yaat.Sim, enforcement in the client.** The dispatcher applies whatever it is given.
  `VfrCommandPolicy.RequiresVfr` lists the pattern/option verbs and `IsVfrOnlyDeparture` the pattern-relative CTO modifiers; the desktop client
  checks them against the controller's `VfrCommandsForIfr` setting. A new pattern-ish verb omitted from `RequiresVfr` reaches IFR traffic
  regardless of that setting.
- **Two different "transparent" lists.** `CommandDescriber.IsPhaseTransparent` (`CommandDescriber.cs`) is the **broad** list used by the
  `IsAllTransparent` fast path (squawk, ident, say, RFIS/RTIS, NODEL, CT/FCA, expedite, the entire strip / half-strip / separator / blank
  family, …). Keep the strip family complete against `TrackEngine.IsStripCommand`: a strip type missing from the broad list sends a preset or
  deferred `STRIP <bay>` into the phase gate, where `AtParkingPhase` / `TaxiingPhase` reject it (issue #396). A verb on this list is applied directly by
  `ApplyTransparentCompound`, which **skips `ClearConflictingBlocks`** — so it neither consults phases nor wipes the queue. The single exception is
  `EXP <alt>`, which assigns an altitude: `NeedsVerticalSupersede` routes it through `ClearConflictingBlocks` with `CommandDimension.Vertical` so a
  pending `CM`/`DM` cannot later override the clearance it just issued. That exception is deliberately keyed on the command type rather than on
  "has a dimension" — pattern modifiers (`EXT`/`SA`/`MNA`) are transparent *and* classify as `All`, so a dimension-based rule would clear the very
  queued pattern entry they exist to modify. The dispatcher-local `IsPhaseTransparentCommand` (`CommandDispatcher.PhaseGate.cs`) is a **narrow** subset used by the phase gate to
  fall through to normal dispatch (apply via the handler without clearing the active phase). They are not interchangeable. The real hazard runs the
  other way: a "harmless" status verb that is **omitted** from the broad list but whose `GetCommandDimension` resolves to `None` falls through to
  normal dispatch. There a `None` compound supersedes nothing in `ClearConflictingBlocks`, so the queue survives; the hazard is the phase gate,
  where the active phase's `CanAcceptCommand` can refuse the verb or clear the phase for it (N435C in S2-OAK-5 was the queue-wipe form of this).
  The **broad** list has a second job inside the gate: it is what `FindPhaseGateDriverIndex` uses to skip transparent siblings when picking the
  command the phase's `CanAcceptCommand` is asked about. Adding a status verb to only the narrow list therefore still lets it wrongly drive the gate
  when it leads a mixed parallel block.
- **A mixed parallel block gates on its interactive command, not its first.** `PUSH, SQ, SQNORM` is one block of three parallel commands. Because
  `PUSH` is not transparent, the block loses the `IsAllTransparent` fast path and reaches the gate — where the *driver* (`PUSH`) is checked against
  `CanAcceptCommand`, and the transparent siblings after it are applied via `ApplyParallelSibling`. Regression coverage:
  `PhaseTransparentCommandTests.ParallelBlock_*_AtParking_AppliesAll`. Order within the block does not matter, with one exception. Two heads are
  **peeled** by `DispatchCompoundCore` before the gate (`PeelTransparentHead`): a leading all-transparent `;` block (`SQ; SQNORM; PUSH; …`, issue
  #407 — before the peel, a lone leading `SQ` fell through `FindPhaseGateDriverIndex`'s fallback, drove the gate, and `AtParkingPhase` rejected the
  whole compound), and a leading `APT` inside a `,` block (`APT OAK, ELB 28L 4, CLAND` → head `APT OAK`, remainder `ELB 28L 4, CLAND`). The head
  applies immediately and the remainder re-dispatches fresh. The `,` peel is APT-only on purpose: a pattern entry resolves its runway at whichever
  airport the flight plan names when it runs, so `APT` typed first must land first — while other transparent verbs (`TR`, `EXP`, `DELAT`, …) are
  not order-free, and peeling `TR 3, FH 090` would apply the turn rate before the `FH` phase clear wipes it. The price is that a peeled head
  commits before the rest of its own block can fail (`Destination changed to KOAK; but Runway 35L not found at OAK`), as a `;` head always did.
  Regression coverage: `SequentialTransparentCompoundTests`, `AptCancelsPatternAtOtherAirportTests`,
  `PhaseTransparentCommandTests.ParallelBlock_LeadingTurnRate_SurvivesPhaseClear`.
- **Installing a phase has a lifecycle.** Build a fresh `PhaseList`, `Clear()` the old one with a `PhaseContext`, `Add` phases, then `Start()` with
  another `PhaseContext` (see `DispatchJfac`, `CommandDispatcher.TryAirborneFollow`, whose install sequence is `InstallVfrFollowPhase`; `DispatchHoldingPattern`). Use
  `BuildMinimalContext` to construct the `PhaseContext`. Skip the `Clear()`/`Start()` and you leave stale phase indices or unstarted phases.
- **A go-around leaves nothing for `ReplaceApproachEnding` to swap.** `GoAroundHelper.InstallGoAroundPhases` → `PhaseList.ReplaceUpcoming`
  deletes every pending landing phase, so while `GoAroundPhase` is current `ReplaceApproachEnding` (which only replaces a *pending*
  `Landing`/`HelicopterLanding`/`TouchAndGo`/`StopAndGo`/`LowApproach`) finds nothing, and `GoAroundPhase` is not in `TryForceLanding`'s
  `alreadyLandingOrFinal` set — even though `GoAroundPhase.CanAcceptCommand` allows `ForceLanding`. `TryForceLanding` therefore special-cases the
  go-around: it re-establishes `[FinalApproachPhase { SkipInterceptCheck = true }, landing]`, advances into it, and sets `ForceLanding` — the same
  machinery the too-high-on-final CLANDF already uses. A CLANDF during a go-around must reverse the climb-out immediately, not be refused with
  "no approach or pattern to land from". Tests: `ForcedLandingCommandTests.Handler_DuringGoAround_*`, `ClandfGoAroundReversalE2ETests`.
- **Transitioning into a new phase from inside a handler needs a real context *now*.** With no `PhaseContext` in scope, mirror `TryGoAround`:
  `var ctx = CommandDispatcher.BuildMinimalContext(aircraft, activeRunways)` (the room's active runways, `ActiveRunways.Empty` for an airborne or pattern handler; pass a ground layout only when the new phase starts on the ground), then
  `phases.ReplaceUpcoming([...]); phases.AdvanceToNext(ctx); FlightPhysics.NotifyPhaseAdvanced(aircraft)`. `AdvanceToNext` runs `OnEnd`/`OnStart`
  at the call site, not on the next tick, so the context has to satisfy the incoming phase's `OnStart` (`FinalApproachPhase` needs `ctx.Runway`,
  which `BuildMinimalContext` fills from `AssignedRunway`).
- **A ground result that names a runway takes the room's `ActiveRunways` and names it by its active end.** The hold-short and CROSS texts ("Cannot cross destination runway 1R; use LUAW or CTO", "Next hold short is runway 1R; use CROSS", "Hold position (already short of 1R)", "No crossing route found for 1R", the bare-CROSS echo) go through `GroundCommandHandler.RunwayNamed` (`HoldingShortPhase.ActiveEndOf`), which returns null with no active end so the caller keeps the combined id.
  A handler that builds such a text without `activeRunways` in reach gets it as a parameter. A typed end is echoed as typed, and the aircraft's own runway keeps its assigned end.
- **`NotifyPhaseCommandAccepted` releases internal phase state only after a successful apply.** Its Unsupported/transparent/sim-control guards are
  load-bearing for the queued-block path even though they look redundant for immediate dispatch — the in-code comment warns against removing them.
- **APT/DEST is one dispatch route, and phase-transparent.** A bare `DEST KOAK`, a preset and a conditional form (`AT 5000 DEST KOAK`) all reach
  `ApplyCommand`'s `ChangeDestinationCommand` arm (`FlightPlanCommandHandler.TryChangeDestination`); the router's aviation arm records the bare
  form as text and tells the host to reprint the strip. `ChangeDestination` is in `IsPhaseTransparent`, so a parked or holding aircraft's plan can
  be edited without the phase refusing or clearing; the sim-side mutation reaches CRC via the flight-plan change tracker on the next tick.
- **A queued `CommandBlock.ApplyAction` closure is NOT serialized — it is rehydrated on the next physics tick.**
  `CommandBlock.FromSnapshot` (`CommandQueue.cs`) persists `SourceCommandText`, `FacilityHint` (the creating dispatch's resolved facility; a supersede-split keeps the replaced block's), `IsControllerAi` (an AI controller's dispatch built the block, so its `CT` retunes the pilot) and `IsScenarioScripted` (whether the dispatch that built the block was a preset or AI controller rather than the student; for a block rebuilt by a supersede-split, the superseding dispatch's flag).
  `SimulationEngine.RehydrateRestoredQueueBlocks` (top of `TickPrePhysics`, whose passes read what is queued, and of `TickPhysics`, before
  `World.Tick` can fire the queue; both shared by the standalone sim/replay and the live server) re-parses that text, matches the block's sub-block by its serialized `Description` (longest suffix match),
  and rebuilds `ParsedCommands` + `ApplyAction` via `CommandDispatcher.RehydrateRestoredBlock` with a fresh engine `DispatchContext` carrying the block's `IsScenarioScripted` and `IsControllerAi`, so a restored scripted block fires as it did live, and the block's `FacilityHint` (else the student position's facility), so its `CT` resolves a callsign or a frequency as it did live. A block
  that cannot be recovered (text no longer parses / no description match) is **dropped with an RPO warning** rather than left to fire as a
  silent no-op.

  The follow-up blocks that `NavigationCommandHandler` queues (JRADO, JRADI, DEPART's reach-fix block, the airway intercept after JAWY) serialize their `SourceCommandText` too, and `CommandDispatcher.TryRebuildQueuedNavigationBlock` rebuilds them from the same factory that built them live (`BuildJradoInterceptBlock`, `BuildJradiInterceptBlock`, `BuildDepartBlock`, `BuildAirwayInterceptBlock`), keeping the serialized trigger.

  Each is inserted directly behind the block being applied (`CommandQueue.InsertFollowUp`), carries its parent's `TransmissionId`, and is flagged `CommandBlock.IsNavigationFollowUp`, which the snapshot keeps; a snapshot from before the flag restores them as ordinary conditionals.

  Applying the re-parsed instruction instead would set its immediate half and queue a second block. The factory's description must equal the saved `Description`, else the ordinary path runs.

  A JAWY block's fix sequence is rebuilt from its saved trigger (`PlanAirwayInterceptsFromTrigger`) and accepted only when the rebuilt description equals the saved one; otherwise the block is dropped with the RPO warning.

  It never resolves the trigger's own fix position, so a trigger naming a fix this navdata lacks drops the block rather than throwing. A block with no `SourceCommandText` is dropped the same way. Rehydration does not recover `DescriptionPrefix`/`NaturalDescriptionPrefix` (cosmetic: a post-restore supersede-split loses
  the "At FIXIE: " label, not the trigger). Long-lived deferred behavior still belongs on the aircraft (as the `REPORT` armed flags do on
  `AircraftApproachState`) — rehydration protects queued instructions, it doesn't make closures a durable store. Track commands are
  additionally re-dispatched by `ProcessTriggeredTrackBlocks` (see "Triggered re-dispatch" above).
- **`CTO` and `LUAW` take a runway as their first argument, with no `RWY` keyword.** The server resolves the departure runway from `aircraft.Phases.AssignedRunway`
  (`DepartureClearanceHandler.TryClearedForTakeoff`) unless the clearance names one. `DepartureCommandParser.SplitLeadingRunway` reads the first token as a runway when `RunwayArgument.TryParse` accepts it (1-2 digits, 01-36, optional L/C/R); a bare CTO heading is exactly three digits (001-360), so `CTO 28 330` is runway 28, heading 330. `CTO RWY 28L` and a `RWY` anywhere else are refused (`"CTO does not understand …"`, `"LUAW does not understand …"`); there is no `RWY 28L CTO` alias, and `CommandSchemeParser`'s multi-command splitter keeps a `CTO`/`LUAW` whole when `RWY` follows it so the refusal reads as one command. `CTO 28L [args]` and `LUAW 28L [WD]` parse to a `ClearedForTakeoffCommand` / `LineUpAndWaitCommand` carrying the runway, which `DepartureClearanceHandler.ClearNamingRunway` judges before the clearance applies: at a taxiway hold short `TakeoffOnNamedRunwayFromTaxiwayHold` (`ClassifyNamedRunwayReach`, then `DepartFromTaxiwayOnNamedRunway`, which assigns the runway once the implicit taxi is installed and keeps it if the clearance then fails to store); at the hold short of a runway crossed on the way to the assigned one `JudgeAtCrossingHold` (the named runway overlaps the one held short of: the clearance goes ahead; overlaps the assigned one: unable, need to cross; neither: the confirm query); elsewhere the named runway is matched end for end (`IsSameRunwayEnd`) against `ReferenceTakeoffRunway`, and with no reference the clearance goes ahead and assigns the named runway. A named runway that cannot be judged, or whose implicit taxi fails, draws the confirm query and changes nothing. The crossing runway is named by `RunwayCrossingEnd.Spoken`. A runway is also valid for `CTO` as the optional 2nd token after `MLT`/`MRT` (`CTO MRT 28R`). Context-menu convention: show the runway in the
  **label** (`Cleared for takeoff {ToDisplayDesignator(rwy)}`) but send the **bare verb** — appending the runway the way `CROSS` menus do is the
  #229 bug that hit the Ground and aircraft-list menus. New Ground/DataGrid takeoff or line-up items pass `Cmd("CTO")`/`Cmd("LUAW")`, never a runway.
- **A `CROSS` in the same transmission as a `CTO`/`LUAW` is carried into the clearance at a taxiway hold short.** `CommandDispatcher.ApplyCross` is the one CROSS entry point. Held short of a taxiway (`GroundCommandHandler.HeldShortTaxiway`) with a takeoff or line-up clearance later in the transmission (`DispatchContext.CrossFeedsFollowingClearance`), it installs nothing: the clearance's implicit taxi (`DepartureClearanceHandler.ImplicitTaxi`) crosses the runways `DispatchContext.CrossingsClearedInTransmission` lists. Both context fields are rebuilt per block by `ForTransmissionBlock` and per command by `ForBlockCommand`, and ride on `CommandBlock` (`CrossingsClearedInTransmission`, `CrossFeedsFollowingClearance`) so a queued, split or restored block keeps them.

  A `TAXI`, `TAXIAUTO` or `RTAXI` reads a second list, `DispatchContext.RunwaysCrossedInTransmission`: the runways every `CROSS` ahead of it cleared, whatever its form. `ApplyCrossNamingRunways` reports them on `CommandResult.RunwaysClearedToCross` (a bare one's resolved before it applies), `AfterCrossing` adds them to the context, and `CommandBlock.RunwaysCrossedInTransmission` carries them to later blocks (`HandCrossingsToLaterBlocks`).

  `WithCrossingsGivenAhead` puts them on `TaxiDispatch.RunwaysCrossed`, cleared on the new route after `ApplyCrossKeywords` (`ClearCrossingsGivenAhead`; one the route does not cross is passed over in silence), and sets `TaxiDispatch.CrossGivenWithTaxi` when they include the held runway, which carries the held crossing as `ClearsHeldCrossing` does.

  `CommandDispatcher.RefuseCarriedCrossings` runs first over the whole transmission, so a crossing the taxi cannot make refuses everything (`DepartureClearanceHandler.RefuseCarriedCrossings`; no runway or no route to carry it: `CROSS {rwy}: no departure route to carry the crossing`). A `CROSS` alone to a taxiway hold short whose route never reaches the runway is `GroundCommandHandler.TryCrossFromTaxiwayHold`: a `TAXI {taxiway} CROSS {runway}` along the held taxiway.

  At a runway-crossing hold, `CommandDispatcher.NormalizeCrossThenClearanceAtCrossingHold` splits a one-block `CROSS x, CTO|LUAW y` into the `;` form's two blocks, so the clearance waits for the crossing (`AttachAfterRunwayCrossingTrigger`) instead of being judged against the hold short the CROSS releases.

  A `CROSS` that releases a hold, and a `RES` across an armed hold, plans its crossing on `GroundCommandHandler.ResolvedLayout` (the aircraft's layout, else the dispatch context's, never written back). With neither it answers `No ground layout available` before the route's pre-clears land, so the route is untouched, and no `AfterRunwayCrossing` trigger attaches (`CommandDispatcher` declines it as a backstop).
- **`CTO RH` is allowed for IFR; `CVIA` self-activates the filed SID.** `RunwayHeadingDeparture` is in `VfrCommandPolicy.IsVfrOnlyDeparture`'s allowed
  set — after `CTO RH` the aircraft holds runway heading with no SID loaded (`ActiveSidId` stays null). `CVIA` (`NavigationCommandHandler.DispatchClimbVia`; `InitialClimbPhase` and `DepartureProcedurePhase` accept it without clearing, and read `FlightPhysics.ClimbViaAltitude` as their target)
  then self-activates the filed SID when `ActiveSidId is null` via `TryActivateFiledSid` + `OverlaySidRestrictions` — a mirror of the arrival-side
  `DVIA`/`TryActivateFiledStar`. Two-step rejoin: `DCT <SID fix>` reloads the lateral remainder, then `CVIA` overlays the published crossing
  restrictions. **Footgun:** `OverlaySidRestrictions` must read the persistent `Procedure.DepartureRunway`, not `Phases.AssignedRunway` — a `CVIA`
  issued after the `DCT` (or any command that cleared the phases) finds `aircraft.Phases` null (`AssignedRunway` gone), but the DCT-loaded
  `NavigationRoute` survives.
- **Runway lookups key off the physical/operational airport, not filed flight-plan fields.** `CommandDispatcher.ResolveRunway` (used by `RWY`,
  `TAXI … <rwy>`, and the CTO/LUAW hold-short resolution) derives the airport in physical-first order — `Phases.AssignedRunway.AirportId` →
  `AircraftState.AirportId` → `Ground.Layout.AirportId` → `FlightPlan.Departure` → `FlightPlan.Destination` (last resort). An aircraft on the
  ground departs on the airport its wheels are on, never on a filed destination; this mirrors `SimulationEngine.ResolveGroundLayout`. **Footgun:** do
  not reorder the flight-plan fields ahead of the physical airport — a VFR plan filed with only a destination (e.g. KAPC while parked at OAK) would
  then send every runway lookup to the wrong airport and reject `CTO`/`RWY`/`TAXI`-to-runway (`VfrDestinationOnlyRunwayResolutionTests`).
- **Runway *identity* stays zero-padded everywhere; de-pad only at display.** FAA drops the leading zero ("8R", "9") but the sim keys identity on
  the padded canonical ("08R", "09"). `RunwayIdentifier.NormalizeDesignator` pads (identity); `ToDisplayDesignator` strips (display; token-aware —
  handles "26L/08R", "RWY 08R", comma-joined queue text). Keep padded in `RunwayInfo.Designator`, `ClearedRunwayId`, command args, wire DTOs, and
  **all** comparisons/lookups. De-padding the stored `RunwayInfo.Designator` silently breaks `RunwayInfo.IsEnd1` (wrong threshold geometry),
  `NavigationCommandHandler.LookupRunwayTransition` (drops STAR transitions), `AirportGroundLayout.FindRunway`, `ApproachGateDatabase`, CIFP
  key-building (`"RW"+Designator`), and old-recording replay. `CommandDescriber.DescribeCommand` (canonical, shared with the CRC FP/STARS amendment
  code) is machine-facing — never de-pad it; de-pad at display sites (`PhraseologyVerbalizer.SpellRunway`, `AircraftStatusDescriber`, menu labels,
  `RunwayDisplayConverter`). Use `RunwayIdentifier.Contains` (end-exact) for hold-short matching, never `RunwayId.ToString().Contains(x)` (accepts
  the opposite end).

## File map

One entry per file; paths are relative to `src/Yaat.Sim/`.

```
# Commands/
Commands/CommandDispatcher.cs       # The spine of the static partial class (the part files below hold the rest): DispatchCompound (phase interaction), DispatchCompoundCore/DispatchCompoundBody and the route planning (PlanDispatchRoute, DispatchRoute), Dispatch, ApplyCommand (wraps ApplyCommandCore: stamps the speed's transmission id, emits the procedure advisory), Ok, OperatorGuidanceRefusal, PhaseShouldBeCleared, the result types (CommandResult, BlockTaxiReadback)
                                    # IsConditionalIncoming: conditional commands are additive (no clear); only immediate supersede
                                    # RejectScriptedArmCommand: refuses DA/FP/VP/REMARKS at both public entries (the server applies flight-plan edits; replay skips them)
Commands/ContactCommandHandler.cs   # CT / MON / FCA: target resolution (handoff target, facility word or radio name, frequency, callsign, TCP), pilot retune and read-back
Commands/FacilityWordResolver.cs    # TWR/GND/DEP/APP/CTR and radio names to the position or handoff peer for the aircraft, else a refusal naming the frequencies
Commands/FacilityWord.cs            # The five facility words: callsign suffix, radio-name ending, matching
Commands/ContactAirport.cs          # ContactAirport.Of: the airport and leg (departure, arrival, overflight) a facility word means for an aircraft
Commands/BlockTaxiReadback.BareCross.cs  # Partial of BlockTaxiReadback: a bare CROSS beside a TAXI read as the CROSS of the runway it cleared (ObserveApplied, SettleBlock)
Commands/CommandDispatcher.TransmissionCrossings.cs  # Carries the runways a transmission's CROSS commands cleared to the TAXI behind them (ApplyCrossNamingRunways, AfterCrossing, HandCrossingsToLaterBlocks, WithCrossingsGivenAhead)
Commands/CommandDispatcher.ApplyCommand.cs  # ApplyCommandCore, the per-verb switch (passes ctx.GroundLayout to CTOPP/ATXI/LAND handlers), with AssignsSpeed, CheckVectoringWarning, WithRejectedCommand
Commands/CommandDispatcher.TowerCommands.cs  # TryApplyTowerCommand and TryApplyTowerCommandCore, the nullable tower and ground switch: CROSS, takeoff clearances (ApplyClearedForTakeoff), landing and option clearances
Commands/CommandDispatcher.PhaseGate.cs  # DispatchWithPhase and the phase gate: deferral behind a leading WAIT or give-way, ApproachAltitudeVerdict, ReachesPhaseGate, IsPhaseTransparentCommand, sibling judging, NotifyPhaseCommandAccepted
Commands/CommandDispatcher.DryRun.cs  # DryRunValidate (the clone), DryRunApplyCommand, JudgeAtIssue (the issue-time refusal and superseded axes of a reaction-delayed command)
Commands/CommandDispatcher.FiredBlock.cs  # BuildApplyAction and the fire-time apply of a queued block (ApplyCapturedBlock, ApplyBlockCommand, ApplyUnclaimed, FiredDirectCancelsTheApproach); ApplyQueueFiredBlock arms the read-back gate
Commands/CommandDispatcher.HoldShortLater.cs  # A runway HS also takes its crossings out of what was given for later: HoldShortNowAndLater (the standalone HS arm), deferrals behind WAIT/WAITD/BEHIND and unapplied queued blocks (not a reaction delay), each rewritten in canonical text and parsed anew so a snapshot restores the same one, else cut whole, the taxi with its crossing, with a warning that names each. A queued LUAW or CTO loses a carried crossing of the runway and stays queued (TakeOffCarriedCrossing), warned where it would have taken the aircraft across. An HS at a taxiway keeps a CROSS or RES that names the runway beside a waiting taxi, whichever was given first, and goes behind it. A bare CROSS that waits is for whatever bar is next by then, so every runway HS takes it back, with or without a taxiway or a taxi beside it, and the warning names it (RunwayEntryHomes.IsForWhateverBarIsNext, which the simulated tower's list reads too: it counts for each runway ahead on the present route, the departure runway's bar included, and at every same-side bar while a taxi of another transmission waits). Such a CROSS alone does not make an HS of a runway already entered or not on the route succeed (TakenBack.IsAnsweredBy): the HS is refused and the CROSS still goes. Behind a taxi or a RES of its own transmission it is for that taxi's route, or for the next bar, where the HS goes behind it. An HS that finds no bar when it fires is warned of at the first such block, once per transmission that gave it (AircraftState.HoldShortsNotApplied, not in the snapshot). Which commands clear the runway is read by RunwayEntryHomes.IsTakenBack
Commands/CommandDispatcher.TakeBackClearance.cs # What CTOC, a runway HS and HOLD take back of the line-up and takeoff clearances not begun, held or waiting (TakeBackForCancel, TakeBackForHoldShort, TakeBackForHold), with the warnings and the line-up read-back
Commands/CommandDispatcher.OnTheGo.cs  # Takes a waiting OTG heading and altitude for the go-around that flies them (TakeOnTheGoClimbOut); EndingOnTheGo (CLAND/CLANDF/LAHSO) and DropOnTheGoGivenBefore (approach clearance, GA with its own climb-out) end earlier ones
Commands/CommandDispatcher.OnTheGoPending.cs  # CutPendingOnTheGo: takes OTG instructions out of transmissions still deferred (reaction delay, WAIT, WAITD, BEHIND)
Commands/CommandDispatcher.HeldFixes.cs  # PickFixes (the flown-route aliases of the parts that act now, one warning per part dropped) and PickHeldFixes (a queued block about to fire), DroppedPartWarning
Commands/FlownAliasFix.cs           # The fix lookup of an argument that may be a flown-route alias still to be picked (a stand-in position), and the takeoff clearance's refusal
Commands/FlownRouteFixes.cs         # NamesOf the route being flown; Pick / PickFiled: the fixes an alias names or why it names none (AliasPick)
Commands/CommandDispatcher.Queue.cs  # ApplyBlock, CreateBlock, EnqueueBlocks, condition conversion (ConvertCondition), the queue partition (ClearConflictingBlocks: dimension-aware selective clearing, preserveTriggeredBlocks for deferred firing; SplitBlockNonConflicting: splits mixed-dimension blocks on partial conflicts), RehydrateRestoredBlock, RewindTransmission
Commands/CommandDispatcher.Supersede.cs  # What a new transmission overtakes: ClearForIncoming / CancelDeferralsOnAxes / DropExpectedApproaches (the queue clear by axis; a reset wipes, IsReset), the overtakes of commands still in a reaction delay (SupersedeAtIssue, OvertakeAtOnce, CutOvertaken, ApplyOvertakes), IsFreshGroundMovementClearance, and the phase-transparent applies (ApplyTransparentCompound, ChangeDestination)
                                    # PeelTransparentHead: a leading all-transparent `;` block, or a leading APT inside a `,` block (`APT OAK, ELB 28L 4`), applies first and the remainder re-dispatches fresh; RehydrateRestoredBlock matches a peeled remainder by command-count suffix
Commands/CommandDispatcher.PhaseChain.cs  # ClearPhaseChain: the one phase-teardown path (immediate dispatch, triggered re-dispatch, APT to another airport), ClearPhaseChainForBlock, ReplacePhaseChain, the missed-approach hold installs
Commands/CommandDispatcher.ApproachClearance.cs  # Approach clearance applied or continued in place: PlanClearApproachInPlace, ClearApproachInPlace, JoinThenClear, ApplyApproachClearance (the published speed floor)
Commands/CommandDispatcher.TakeoffFold.cs  # Folds trailing clearances, runway crossings and traffic directions into the takeoff and crossing clearances they belong to (FoldDepartureSiblings, FoldIntoTakeoffClearance)
Commands/CommandDispatcher.TaxiFold.cs  # Folds a chained "; CROSS rwy" behind a TAXI into the TAXI's own crossing clearance so the route is built with it cleared (conditions, HS, EXP, a taxiway or the destination runway keep it queued)
Commands/CommandDispatcher.Follow.cs  # TryAirborneFollow: same-runway pattern-leg FOLLOW = in-place retarget; lead established toward a runway = pattern-aware install on the follower's own side (#352), except a follower already in the final-approach corridor (CanJoinLeadFinalDirectly) keeps the direct VfrFollowPhase in-trail join; the refusals and the sequencing geometry
Commands/CommandDispatcher.FollowPursuit.cs  # A follower routed to a runwayless lead (TryRouteRunwaylessLead), resequenced after a missed approach or go-around (MissedGoAroundResequence), the join direction (ChooseFollowJoinDirection), InstallVfrFollowPhase
Commands/CommandDispatcher.FollowFold.cs  # The crossings and runway hold shorts chained right behind a FOLLOWG that the follow takes as it starts (TakeChained, TakeBehindFollow, TakeQueuedBehindFollow)
Commands/CommandDispatcher.Resolvers.cs  # Airport, runway, field-elevation and taxiway-intersection resolution, BuildMinimalContext
Commands/AltitudeDirection.cs       # Whether a CM/DM assignment climbs, descends or is already level against the aircraft's actual altitude (Descends, IsLevelAt, MaintainVerb): the one verb the RSP and the pilot readback both use
Commands/FlightCommandHandler.cs    # Heading, altitude, speed, squawk, direct-to, warp, wait/say commands; a constrained direct-to's plain speed revert carries the Mach mark (ConstrainedDirectSpeedFromMach)
Commands/FlightCommandHandler.RunwayUse.cs # Partial of FlightCommandHandler: DropOpenRunwayUse, the runway use and the entry bar a WARP/WARPG forgets
Commands/NavigationCommandHandler.cs # Multi-block navigation (a fix's plain speed revert is a PlainSpeedRevert: speed, assignment, its Mach mark, bounds): JRADO/JRADI, depart/cross fix, JARR STAR resolution,
                                    # JAWY airway intercept, CVIA/DVIA (CVIA clears the assigned altitude and climbs to the SID's top altitude, ResolveClimbViaTarget; DVIA SPD fix; each supersedes earlier CFIX/DCTF crossings), JFAC, holding pattern, RFIS/RTIS/SAFAL, list approaches
Commands/ApproachCommandHandler.cs  # Approach clearance logic (CAPP/JAPP/PTAC/CAPPSI/JAPPSI/CAPPF/JAPPF/PTACF forced variants/CVA visual approach, runway-first or airport-level with the pilot picking the runway at an untowered field; TryExpectVisualApproach for EAPP VIS28R; ClearedApproachReadback/JoinApproachReadback/PtacReadback build the CAPP/CAPPSI/JAPP/JAPPSI/PTAC readbacks; RunwayVisualReadback the runway CVA's readback and spoken captures, shared with PilotResponder); RF/AF arc expansion in BuildApproachFixes
Commands/CvaPatternEntry.cs         # The pattern entry of a CVA more than 90 degrees off the final or past the join (`CvaPatternEntry`, request `CvaPatternEntryRequest`): cases A-D by position and heading, the base distance, the wrong-side rejoin; sets `DownwindPhase.HoldAltitudeUntilAbeamFt`
Commands/ApproachDirectCrossings.cs # The crossings a kept DCT on a cleared approach carries: a constrained DCTF's own and each CFIX of its block (`CrossingsOf`, `IsCarriedCrossing`; a CFIX in a kept block is applied with the direct, not alone). `Stamp` writes each on the first chain fix of its name ahead as the controller's (`CrossingTransmissionId`, `HoldAfterAltitudeFt`), keeping a published floor (`WithPublishedFloor`), and refuses as unable a crossing below the floor, an unflyable or inside-final speed, or a fix not ahead (`CrossingUnable`, read back "unable crossing FIX, reason", no trace left); `ClearMarksAhead`, `HoldAfterOwnCrossings`, `ReleaseForOwnCrossingFlownTo` and `MaintainedBefore` settle a same-transmission maintain, whatever its typing order
Commands/ApproachFinalCrossings.cs  # The crossings of a DCT the cleared approach keeps on the final or inside the FAF (`Write`, `IsInsideFaf`, `PathMeets`, `EstablishedUnable`, `HigherMinimumAhead`): no chain fix to write on, so each is judged where the aircraft is at issue. Outside the FAF it is held as the assigned altitude until the FAF (`ApproachAltitudeHold`); inside it the 3-degree path must meet it within `PathBandFt` or it is unable ("established on the glideslope / glidepath / final approach course"); a descent below a published minimum ahead through the FAF and a speed at a fix within 5 NM are unable
Commands/ApproachDirectTo.cs        # A DCT/DCTF/TLDCT/TRDCT to one not-yet-flown fix of the cleared CAPP/JAPP chain (several typed fixes too when the last is a keepable procedure fix, in procedure order, with no lead-in fix flown; `DirectToCommand.TypedFixCount`), or from a vectored CAPP/PTAC intercept to a fix outside the FAF (`FindRebuild`, `IsInsideFaf`), keeps the approach: KeepsApproach (block-wide, asked before the phase clear), TryKeep (re-points the chain via PhaseList.SkipAheadTo + ApproachNavigationPhase.RejoinAt), HoldAssignedOrPresentAltitude (the assigned altitude while it still governs, else the present one; nothing held when the skip stays on the published path, ApproachOnPath); readback FlightCommandHandler.DirectToReadback
Commands/ApproachOnPath.cs          # OnPublishedPath: whether a kept DCT on a cleared approach skips only fixes on the published path (each skipped leg within 5 degrees of the direct track, each skipped fix within 1 NM of it); on the path the descent by the published altitudes continues, off it ApproachDirectTo holds the present altitude. Debug log category "ApproachOnPath"
Commands/GoAroundAltitudeFold.cs      # A GA and one plain CM in one block are one GA carrying that altitude (`FoldBlock`, a typed transmission's blocks by `FoldTransmission` before the phase gate, a queued block again when it fires); a GA that cannot take the altitude (it carries one or a pattern, a second altitude, a DM/PA/forced/expedited altitude) is refused whole, at issue even under a reaction delay (`CommandDispatcher.JudgeAtIssue`)
Commands/DepartureClearanceHandler.cs  # Departure clearance + CIFP SID resolution, ClearedTakeoffPresent (CTOPP); carries a `CTO ODP` / `CTO VCOA` (OdpDeparture, VcoaDeparture) into the takeoff: the route OdpRouteResolver built, kept fresh when the filed route changes, the readback words; `CommandDispatcher.TowerCommands.cs` judges it first (`OdpRouteResolver.ResolveTakeoffClearance`) and adds the VCOA's remain-within limit
Commands/DepartureClearanceHandler.Cancel.cs # Partial of DepartureClearanceHandler: CTOC for the clearance the aircraft holds (TryCancelTakeoff, TakeBackInHand), from the taxi to the takeoff roll, and the unable-to-hold-short answer (CannotStopForItsBar)
Commands/DepartureClearanceHandler.FromPosition.cs # Partial of DepartureClearanceHandler: LineUpFromPosition, CTO/LUAW for an aircraft holding in position (no LineUpPhase for a declined, lined-up pilot at a field with no ground layout)
Commands/OdpRouteResolver.cs        # CTO ODP{rwy}: Bind reads a three-digit argument as the altitude where the clause needs no heading; judges the airport's coded Odps clause (Judge: no procedure, not coded, a choice or feature YAAT does not fly, MEA unknown, a heading or an altitude below the climb, VFR, a speed limit below the type's minimum departure speed) and builds the route: ODP legs (ToCifpLeg, ProcedureLegResolver flyHolds, the on-course turn and join), a referral flown as its SID
Commands/OdpRouteResolver.Vcoa.cs   # Partial of OdpRouteResolver: CTO VCOA{rwy}: judges the airport's coded Odps VCOA (RefuseVcoa: no VCOA, not fully coded, no published minimums, a choice or feature YAAT does not fly, MEA unknown, an altitude below the climb, VFR, VCOA minimums and the airport's METAR, a speed limit below the type's minimum departure speed, a type that cannot fit the orbit within the VCOA visibility's distance: RefuseVcoaFit) and builds the route: the VCOA's ClimbOverAirport then its legs, VcoaRemainWithin
Commands/OdpAvailability.cs         # The same judgement on plain inputs, for a menu: Odp, Vcoa (ignores the weather), PublishesSidFor, HeadingAccepted over OdpRequest; read by TakeoffFlyout and the sim
Commands/OdpVcoaGroups.cs          # A VCOA's groups (branches) from its own on_course_when / branch notes: condition, leg index and the radial or bearing sector it names; OdpGroupSelector.SelectVcoa picks among them
Commands/OdpGroupSelector.cs        # Picks the clause's group (branch) by the course of flight of the filed route (sector, direction within 90 degrees, all others); DirectionBearing of a published crossing direction; OdpPath: the legs a clause flies
Commands/OdpAirwayIntercepts.cs     # Resolves each ODP airway leg at clearance time into a CA anchored on the airway segment (OdpPath.AirwayLines) the previous heading meets first, with the direction rule (the filed airway; else the direction nearer the course to the first filed fix not yet passed when the segment lies 75-105 degrees from the heading; else 90 degrees); a CF into a fix on the airway gets the airway course; a leg an earlier leg's altitude makes unnecessary is left out; a VCOA path with an airway leg is refused
Commands/OdpTurnRules.cs             # The controller's TL/TR on CTO ODP/VCOA against the clause: Barred (`turn_not_authorised`), Published (range, assigned-heading, first legs' or on-course turn; null with `turn_either`), FirstTurn/OpenTurn, Refuse (the barred, contradicting, referral and no-turn-to-choose refusals), WithFirstTurn (writes an open turn on the first DF or the turn onto course), the TL/TR token and L/R letter
Commands/OdpSpeedLimits.cs           # Reads an ODP's speed notes (`speed_max_kias` + `until`, the leg and heading-range `speedMaxKias`) onto the path legs as ProcedureSpeedLimit with the end each names; RefuseBelowFloor refuses a limit below AircraftPerformance.MinimumDepartureSpeedKts, and one whose until text is unreadable
Commands/OdpClimbPredictor.cs       # The altitude a type reaches at an ODP's crossing fixes: a still-air, one-second-step climb from 35 ft over the departure end, runway heading to 400 ft above it, then the legs at the type's climb rate and initial climb speed (for a type whose climb rate decays to its ceiling, `min(InitialClimbRate, 1.15 × ClimbRate)` up to the 400 ft) under a leg's speed limit, published turns flown as the sim flies them, to the type's ceiling; a leg it cannot model (VM, FM, CD, VD, CR, VR, a climb over the airport) makes the climb unpredictable; one walker serves `AltitudeAtCrossing` (the altitude at the crossing) and `AltitudeAlongTrack` (a sample a second with the distance along the track, for the climb gradient)
Commands/OdpClimbPerformance.cs     # RefuseCrossings: the `Unable to cross {fix} at or above {alt}` refusal when the predicted climb misses a crossing (the aircraft that still arrives low in flight is not refused then: `DepartureProcedurePhase` climbs in a hold at the fix, see [phases.md](phases.md)), or a climb hold at the fix would climb above the type's ceiling; also RefuseHeadingGradient and RefuseAllGradients, the climb gradient judge (`Unable heading {hhh}, we can't make {N} feet per mile to {alt}`; the still-air climb along the track against the gradient's line, `OdpClimbGradient` in `OdpFile.cs`); read by OdpRouteResolver.Judge and OdpAvailability
Commands/OdpMinimumAltitudes.cs     # Resolves an ODP path's altitudes for the filed route: route altitudes, then MEA/MCA/MOCA symbols from the airway minimums of the segment the route leaves the fix by (a symbolic crossing resolves by the same leg MEA rule onto ProcedureLeg.CrossingAtOrAboveFt, and a CTO altitude raises a climb hold at the fix), and for an MEA/MCA no airway gives (a direct route) the altitude the clearance gives, else the MVA at the fix rounded up to 1,000 ft (OdpMvaClimb, the RPO's warning)
Commands/GroundCommandHandler.cs    # Ground operation command logic (taxi, pushback, hold short, helicopter landing @spot). Owns the pre-pathfinder path rewrites: the HS-taxiway fold (HoldShortTaxiwaysToFold / AugmentPathWithHoldShortTaxiways — applied only when the as-cleared route fails AsClearedRejectionReason, or the command has no destination), the current-taxiway prepend, TrimPassedNodeRefPrefix (drops drawn #nodes the aircraft already taxied past), ResolveSpotVias (rewrites every non-trailing $spot in the path to its #nodeId so the route is forced through it, refusing an unknown name; LastSpotViaName names the via — not the graph node — in a DestinationUnreachable refusal), and the post-resolve IsPlausibleNodeRefResolution guard. Also drops an unreachable gate-adjacent lead-out taxiway (TryDropGateLeadOut: within GateAdjacentTaxiwayMaxFt, no runway between) and routes the rest with a warning naming the lane used (issue #396). For LAND/ATXI (TryLand/TryAirTaxi): IsOnFieldForAirTaxi (on the ground, or within the layout's node bounding box + 0.3 nm and ≤ 500 ft AGL) keeps the AirTaxi chain on the field; off the field LAND installs HelicopterApproachPhase and ATXI is refused ("unable" — air taxi is a surface movement, 7110.65 §3-11-3 NOTE). An ATXI destination resolves through TryResolveAirTaxiDestination → AirTaxiDestination (Parking / Spot / Runway) by its marker, the TAXI destination markers carried as AirTaxiCommand.TargetKind: `@` a helipad or gate, `$` a spot, a bare token always a runway (DescribeUnresolvedAirTaxiDestination words the refusal of a bare non-runway token with the `@`/`$` hint): a runway resolves to its holding-position bar (ResolveRunwayHoldShortNode — nearest the threshold, or the bar incident to the `@taxiway`), set back half a fuselage (WithHoldShortSetback), and ends in a DestinationRunway HoldingShortPhase with the departure runway assigned; a spot ends in HoldingInPositionPhase. The flown path is the direct one; RunwaysCrossedByAirTaxi lists each runway the straight path crosses, in path order (the destination runway only when its bar is across it from the helicopter), and the success line carries one "direct path crosses runway X" warning per runway. CaptureDepartureRunwayAssignment / ApplyDepartureRunway / WarnIfDepartureRunwayChanged give TAXI and ATXI the same runway assignment and the §3-7-2 runway-change warning. PUSH/PUSHM plan around parked or held neighbours within 400 ft of the start pose (ParkedNeighboursNear → TugRequest.ParkedNeighbours; skips a neighbour the aircraft already touches where it stands, since that one gets OverlapRefusal's own message instead). WithPushNotes appends the accepted TugPlan's Warnings (a TugFoulsTaxiwayWarning naming the outline part reaching in deepest, a TugLongPushWarning for a long tow onto a named taxiway) and a far-facing-junction note as RPO-only parentheticals on the PUSH/PUSHM/FACE-amendment readback — never spoken, since the pilot's readback is verbalized from the command, not this text. RES/TryResumeTaxi also breaks a ground-conflict stall or crawl (Ground.SpeedLimit at or below GroundConflictDetector.SlowTaxiSpeedKts) the same as BREAK, not just a HOLD/GIVEWAY. HS marks a bar the aircraft cannot brake to in time at the firm rate (MarkUnmakeableHoldShort → TaxiingPhase.IsHoldShortUnmakeable) HoldShortPoint.Unable and answers "unable to hold short of X — stopping"; NotifyTaxiHoldShortsChanged re-aims a taxi already under way at a bar just armed or re-armed instead of letting it drive on to the segment's junction node. The TAXI readback names only the clearance as issued (BuildTaxiReadback/ReadbackTaxiwayFilter over TaxiRoute.ToSummary's filtered overload): a ramp taxilane or movement-area taxiway the driven path adds is left out of speech, and a movement-area one is instead warned (WarnUnclearedMovementAreaTaxiways, RouteMaterialiser.NotInRouteIssuedWarning) unless it is the runway-entry connector the clearance implies (ImpliedRunwayEntryConnector: a numbered variant of the last cleared taxiway reaching the destination-runway bar at its approach end, IsApproachEndBar) or the gate's/spot's short implied lead-in (SegmentExpander.ImpliedDestinationLeadIn), both driven and read back silently. OccupiedTaxiway (now given the ground layout) also credits an aircraft standing on pavement with no CurrentTaxiway recorded: it projects the aircraft's position onto the layout's nearest taxi edge, within RampLaneReposition.CurrentLaneMaxFt, and counts that taxiway as occupied unless the aircraft is on a stand (issue #454). Issue #461: when the clearance's taxiways do not join up, ApplyMissingTaxiwayFallbacks runs last — CheckStartReachesFirstCleared holds the aircraft short of the missing link on the taxiway it occupies (or, with no route at all or one that turns back to reach it, refuses naming the link) when the start cannot reach the clearance's first taxiway over the cleared/occupied taxiways and apron; failing that, TryHoldShortOfMissingTaxiway tries appending one more uncleared movement-area taxiway off the last cleared taxiway (a runway destination prefers the entry nearest the threshold, else the better route) and, when the augmented clearance reaches the destination, cuts the route at the first node on it (HoldShortBeforeTaxiway, kept off runway pavement by KeepOffRunwayPavement) and ends it at a HoldShortReason.RouteIncomplete hold instead of refusing the TAXI outright. PUSHF/PUSHMF (ForcedPushback/ForcedPushbackMulti) plan the same request with TugRequest.Forced set; a plain PUSH/PUSHM the planner refuses that the forced form would be installed for (planned as a throwaway probe and checked against the same install refusal — the start overlap for a new tow, none for an amendment — never installed itself: PlannerRefusal/ForcedFormWouldInstall) appends "To force it: <command>" to the refusal text. An installed forced tow logs each rule its plan overrode (LogForcedOverrides) and WithPushNotes appends one RPO-only parenthetical per TugPlan.ForcedOverrides entry (ForcedNote) after the plan's ordinary Warnings notes; the tow sets AircraftGroundOps.ForcedTowIgnoresParked on install and on every re-plan (a mid-push FACE amendment, a PUSHM redirect), which PushbackPhase clears when its last move completes or anything else ends the move
                                    # TAXI takes its start node from AirportGroundLayout.FindTaxiStartNode (FOLLOWG's planner only as a fallback: FollowRoutePlanner.StartOf). FOLLOWG (TryFollow, and ArmFollowBehindRunwayHold at a
                                    # runway bar) probes the follow with FollowRoutePlanner.PlanForCommand (Plan, but a follower standing at a node of the lead's route ahead of it away from a runway bar is FollowerAhead) before installing it (RejectUnjoinableFollow): NoPath → "unable, no taxi
                                    # route to {lead}'s route", FollowerAhead → "unable, ahead of {lead} on its route — issue HOLD, GIVEWAY or TAXI first"; Joinable and
                                    # WaitForLead go ahead, and the probe is skipped with no layout or no lead lookup
Commands/GroundCommandHandler.BarHold.cs  # Partial of GroundCommandHandler: HOLD at a runway bar against the CROSS, RES and HS given there, and the departure clearances and RES a HOLD takes back (HoldPosition, HoldNewerThan, TryCrossRunway, TryCrossKeepingHold, TakeBackCrossing), and what an aircraft whose follow a HOLD ended may cross (HasEndedFollow, SecondRunwayRefusal)
Commands/GroundCommandHandler.BarResume.cs  # Partial of GroundCommandHandler: RES and HS at the runway bar held at (RefusesResumeTaxi, HasNothingToResume, TryResumeToldToHoldShort, TryResumeAtBarCleared, TryResumeAfterTakeBack, ResumeAtHoldShort, TryHoldShortAtHeldBar), and the readbacks that name the runway a bare RES or CROSS enters
Commands/GroundCommandHandler.CarriedCrossing.cs  # Partial of GroundCommandHandler: what a new TAXI/TAXIAUTO route keeps cleared of the runway the aircraft is at, on or crossing (CarryPriorRunwayCrossing, CarriedCrossing).
                                    # A held bar carries only if TaxiDispatch.ClearsHeldCrossing (never solo, AI controller or RTAXI) or a CROSS came with the TAXI (TaxiDispatch.CrossGivenWithTaxi), a CROSS in an earlier transmission lapsing with the TAXI; CommandResult.CarriedCrossingLabel names it, and CarriedCrossingLine: its terminal line
                                    # Also RunwaysClearedBy (what a CROSS clears) and ClearCrossingsGivenAhead (the CROSS runways ahead of a TAXI, on its new route)
Commands/GroundCommandHandler.FollowAutoCross.cs  # Partial of GroundCommandHandler: FOLLOWG and CROSS/HS/RES to a follower against auto-cross and its runway hold shorts (FollowGround, RunwayHoldShortRefusal, HoldFollowShortOf, LiftCrossedRunwayHoldShorts)
Commands/GroundCommandHandler.FollowWay.cs  # Partial of GroundCommandHandler: a follower's way before its route is planned (NextRunwayOnFollow, ClearFollowAcross)
Commands/GroundCommandHandler.HoldPasses.cs  # Partial: bar passed out, then in (landing bar clear, route cuts, parking routes)
Commands/GroundCommandHandler.HoldShortAtTheBar.cs  # Partial of GroundCommandHandler: HoldShort, what a typed HS takes back beyond TryHoldShort: the release of the hold the aircraft has not left at a crossing bar (or a departure bar a CROSS released), with the taxi queued again behind it; a released follow or LAHSO hold; the crossing given on the rollout; the stored route. NextToCross: the hold short a bare CROSS clears
Commands/GroundCommandHandler.RolloutTaxi.cs  # Partial of GroundCommandHandler: a TAXI/TAXIAUTO on the landing rollout (TryTaxiOnRollout, TryTaxiFromMakeableExit). The route's first taxiway (or, for a TAXIAUTO, the first makeable exit) is the implied exit, judged by LandingPhase.EvaluateImpliedExit and instructed like EXIT; the route is stored on PhaseList.TaxiRoute (+ StoredTaxiDestinationRunway), landing bar cleared, auto-cross applied as on any route. JoinStoredRoute decides whether an exit reaches the route; TryStartStoredTaxiRoute starts it when RunwayExitPhase completes the exit, or drops it with "unable {twy}."
Commands/GroundCommandHandler.RouteReadback.cs  # Partial of GroundCommandHandler: TaxiRouteReadbackSource, what a TAXI's route readback is read from, and UnreadCrossing, the crossing under way the route has no hold short to read it from
Commands/GroundCommandHandler.Log.cs  # GroundCommandHandler's [LoggerMessage] methods (GroundCommandHandlerLog), in a sibling file because the class is large (docs/logging.md)
Commands/GroundCommandHandler.RampEdgeHold.cs  # Partial of GroundCommandHandler: a TAXI/TAXIAUTO `@GATE` to a full parking area (`TaxiCommand.HoldAtAreaRampEdge`). `CutAtAreaRampEdge` cuts the route at the last movement-area segment and carries it along the ramp taxilane only to the first node where the tail clears every movement-area centreline by the wingtip floor, never deeper; the route holds no stand and sets `TaxiRoute.DestinationParkingArea`
Commands/GroundCommandHandler.CrossRouteless.cs  # Partial of GroundCommandHandler: `CROSS {rwy}` to an arrival with no taxi route (TryCrossRoutelessOrRefuse; BuildCrossingFromBar). On rollout it biases the exit to that side (PhaseList.CrossExitPreference); during the exit it pre-clears the parallel crossing, or with an HS set any crossing up to the held runway (PhaseList.PreClearedCrossing, moved onto the pull-up route's bar by RunwayExitPhase); held short of the parallel or at a route-end runway bar it crosses along the taxiway to past the far bar
Commands/GroundCommandHandler.CurrentTaxiway.cs  # Partial of GroundCommandHandler: the taxiway the aircraft occupies (OccupiedTaxiway) and the taxiway put in front of a clearance that does not name it (CurrentTaxiwayPrepend, over a junction or straight over a runway; PrependTaxiwayJoiningPath, junction only)
Commands/GroundCommandHandler.MissingTaxiwayHold.cs  # Partial of GroundCommandHandler: ApplyMissingTaxiwayFallbacks, where a route needing a taxiway the clearance does not name is held (before it is first driven), the refusal when that would turn the aircraft back, and the second resolve from the occupied taxiway (StartOnOccupiedTaxiway)
Commands/GroundCommandHandler.MissingTaxiwayReach.cs  # Partial of GroundCommandHandler: the destination's reach set for `TryHoldShortOfMissingTaxiway` (two breadth-first floods from the destination node, the second passing the lead-in names and one-way lanes the first found). A missing-taxiway candidate is resolved only when it or a cleared taxiway is in the set; a runway TAXI skips it. Sound only while every hard-exclusion search tests the router's resolved taxiway name
Commands/GroundCommandHandler.PushTurnAboutNote.cs  # Partial of GroundCommandHandler: the RPO warning a TAXI/TAXIAUTO earns when an aircraft held after a push (HoldingAfterPushbackPhase) must turn about to take the route (PushTurnAboutResultNote, read before the phases reset). Names the lane only while the aircraft stands on it, and the pushes that would have faced the route (PUSH lane next, PUSH lane FACE compass); goes on the TAXI's result line when TaxiDispatch.ResultReachesController, else to PendingWarnings
Commands/GroundCommandHandler.TaxiOffStand.cs  # Partial of GroundCommandHandler: what a TAXI/TAXIAUTO off a stand normally pushed back from does and answers about its first turn. PushBackStandTaxiedFrom reads the stand before the phases reset; JudgeStandTurn, once the taxi has started, asks GroundConflictDetector.FindStandTurnBlocker which aircraft at its stand would stop the navigator's first slow turn, starts TaxiingPhase.StartStandWait for it (a scripted taxi too), and returns the RPO note (BlockedTurnNote: parenthesised on a response that reaches the controller, else PendingWarnings) and the pilot's remark (BlockedTurnRemark, CommandResult.PilotRemark, which ends the whole transmission). ResumeRefusedWhileWaitingOnStand refuses RES while the aircraft waits and the turn is blocked ("Unable, waiting for SWA1905 at 27"), BreakRefusedWhileHeldOnStand refuses BREAK while a HOLD or GIVEWAY keeps it waiting, and SpendBreakOnStandHold spends a BREAK when a HOLD or GIVEWAY reaches a waiting aircraft; DropWaitingTaxi drops the route when a push replaces the taxi. The taxi is never refused
Commands/GroundCommandHandler.DroppedClearances.cs  # Partial of GroundCommandHandler: the `(dropped: …)` note naming each stored takeoff, line-up or landing clearance a fresh phase list drops (DroppedClearancesNote; DroppedClearancesForTug for a push or a warp), leaving out a landing clearance already used (HasLandedOnItsClearance)
Commands/GroundCommandHandler.PushCloseBehind.cs  # Partial of GroundCommandHandler: the aircraft stopped in a PUSHP tow's way off a stand; CloseBehindRefusal refuses a tow that cannot move, WarningsWithThoseBehind names whom it holds short of
Commands/GroundCommandHandler.PushPast.cs  # Partial of GroundCommandHandler: `PUSHP <twy> <X> <facing>` (TryPushbackPast).
                                    # ResolvePushPast reads the push line (PushPastLine: the join, the facing snapped onto the taxiway), X (ResolvePastPoint: a taxiway junction, a spot or gate lead-in junction, a node, else the projection onto the line) and the stop past it (the airframe judged along the stop line, nose and wingtips clear of X's clearance line).
                                    # PushPastLegs flies chord legs along the taxiway's edges (5 ft chord bound, short runs merged, the last leg re-split on the stop line), each leg ending at its turn's lead point.
                                    # The last leg flies the line of the nearest drawn edge of at least 5 ft back from the stop, over the whole push from the join, so a short stub at the stop cannot skew the final heading.
                                    # When that line misses the stop, or a node between that edge and the stop, by more than 5 ft, the last leg flies straight from that edge's start to the stop instead,
                                    # and starts at that edge's start when every node from there to the stop lies within 5 ft of that straight line (otherwise where the nodes back from the stop first leave 5 ft of it, never before that edge's start, nor before the last straight run's first edge); when every edge is shorter than 5 ft, it flies straight from the join to the stop. Either way the aircraft ends on the stop line, the line the last leg flies, facing along it.
                                    # The tow installs through InstallTugMove with KeptPlan PushPast and the RPO notes of the readback
Commands/GroundCommandHandler.PushPastOffers.cs  # Partial of GroundCommandHandler: FindPushPastOffers / FindPushPastOfferAt, the points behind a stopped aircraft that PUSHP takes now, each with its command and planned tow, for a menu to offer
Commands/GroundCommandHandler.PushPathPreview.cs  # Partial of GroundCommandHandler: PreviewPushPath, the ground-graph route a deferred PUSH/PUSHF/PUSHP would tow along, nothing installed; a deferred BEHIND is judged on it (SimulationEngine.DeferredCommands.cs)
Commands/GroundCommandHandler.PushTaxiing.cs  # Partial of GroundCommandHandler: which aircraft states a PUSHP starts from (PushPastPhaseRefusal), the over-runway and on-the-push-taxiway tests, and what a push ends on an aircraft that taxied (EndTaxiForPush)
Commands/PatternCommandHandler.cs   # Pattern operation command logic (extend, rock wings, GoAround, CTL, sequence, etc.); EF loop detection via turn-arc geometry, same-runway continue no-op, never-route-outbound reject, and the pattern retarget that degrades a too-close EF into a base entry; runway-changing entries void the landing clearance; pre-arms EXT/SA/MNA and landing/option clearances behind a still-queued pattern entry; present-position downwind join (IsAtOrPastDownwindEntry) when the aircraft is already alongside the downwind between the entry point and the base turn (#352); BuildActiveLegChain / ResolveFlownRunway / ResolveOptionClearancePattern resolve pattern and option clearance routing
Commands/HoldLegAltitude.cs        # The altitude a HOLDP's standard leg is judged at: the last altitude assignment in the hold's own block (CM/DM/forced/expedite, not PA), else the assigned, else present altitude; read by NavigationCommandHandler.DispatchHoldingPattern and NavRouteOverlayProjector so the flown and drawn legs agree
Commands/FlightPlanCommandHandler.cs # Flight-plan amendment validation: TryChangeDestination resolves FAA/ICAO airport input via NavigationDatabase.TryResolveAirport,
                                    # writes canonical ICAO to FlightPlan.Destination, rejects unknown airports; clears the arrival procedure state the old destination had,
                                    # cancelling (ClearPhaseChain + "cancelled by APT OAK" warning) a pattern/approach/go-around flown to another airport; APT to the
                                    # airport it is already arriving at is a plan correction that keeps everything; a departure's chain is never touched.
                                    # The dispatcher's ChangeDestination arm (phase-transparent, so a bare APT edits a parked or holding aircraft's plan) on every run kind
Commands/MilitaryRouteCommandHandler.cs # Military training route (AP/1B) commands; occupancy/route advisories go to PendingWarnings (never prefixed with the aircraft's own callsign)
```
