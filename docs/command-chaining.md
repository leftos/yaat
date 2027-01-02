# Command Chaining — the completion & advancement contract

How a chained compound (`CM 050; FH 220`) actually progresses: what "the current command is done"
means per command category, which of the three advancement regimes applies, and what happens when a
block fails after it was accepted. Read this before changing `FlightPhysics.UpdateCommandQueue`,
`CommandBlock` completion, or any fire-time failure handling. Companion docs:
[command-pipeline.md](command-pipeline.md) (input → queue), [command-handlers.md](command-handlers.md)
(dispatcher internals), [phases.md](phases.md) (phase/queue interaction).

## The three advancement regimes

`FlightPhysics.UpdateCommandQueue` (its step in the `FlightPhysics.Update` order, [tick-loop.md](tick-loop.md)) picks one of three behaviors from
`aircraft.Phases?.CurrentPhase`:

- **A — free-flying (no phase).** The current applied block's per-command completion predicates run (`UpdateBlockCompletion`), and `CommandBlock.ReadyToAdvance` gates passing the block (`CommandBlock.IsPassed`). A block containing a lateral command (Heading/Navigation) advances on the lateral alone — altitude/speed siblings run concurrently and never block the next instruction; a block with no lateral command requires all its commands complete.

  Each transmission's chain steps on its own frontier (see below). While a frontier runs, `ApplyReadyConditionalBlocks` scans the contiguous *triggered* run behind it, within its own chain, so `AT`/`LV`/`ATFN`/… can fire early. A direct or `CFIX` is finished at its last typed fix, so the block behind it starts there with the rest of the route still ahead (see "A direct finishes at its last typed fix" below).
- **B — active phase.** The phase owns `ControlTargets`; completion tracking does not run. Only
  *triggered* blocks fire (per-tick scan plus the event paths `NotifyFixSequenced`,
  `NotifyGroundEntityReached`, and the `NotifyPhaseAdvanced` head-block hook). Untriggered
  `;`-blocks wait for the phase to end.
- **C — idle phase** (`Phase.IsIdleAwaitingCommands`: AtParking, HoldingAfterPushback, HoldingAfterExit, HoldingInPosition, HoldingShort, LinedUpAndWaiting). These phases never complete on their own, so `AdvanceQueueWhileIdle` additionally applies *untriggered* blocks in strict `;` order (issue #407). A block stays queued when the idle phase rejects one of its commands that reaches the phase gate (`CommandDispatcher.ReachesPhaseGate`; `FOLLOWF` counts as `FOLLOW`) and the block holds no phase-clearing command. With one, a rejected command ahead of it (`PUSH; FH 270, TAXI B3`) does not hold the block: it fires when the push ends and is refused whole at its gate, with one warning.

  The commands after that one apply against the phase it installs, so `PUSH; TAXIAUTO 30, HS B` taxis after the push although HoldingAfterPushback rejects a bare `HS` (issue #475). A later command whose own apply fails takes the [fire-time abort](#abort-on-fire-time-failure). A fired block judges every command at the phase gate against the phase then current (`CommandDispatcher.FiredGateRefusal`), the first and a single-command block's included; a refusal discards the rest of the chain like any fire-time failure.

**A block holds only behind an unfired predecessor of its own transmission.** The queue has no single cursor: every block carries the `TransmissionId` of the transmission that queued it, and each transmission's chain advances on its own frontier, its first block not yet passed (`CommandQueue.FrontierOf`, `IsFrontier`).

`CommandBlock.IsPassed` is set when the queue advances past a block and never cleared; `CommandQueue.CurrentBlockIndex` is derived (the first block not passed) and read-only. `CommandQueue.TrimPassedPrefix`, called once at the top of `UpdateCommandQueue` for every queue, then removes the leading passed blocks (never the `Applying` block, and never a passed block behind an unpassed one), so a long chain's applied prefix does not pile up and `CurrentBlockIndex` counts only the blocks that remain. `IsPassed` is set by `StepChainFrontier`, which runs only with no phase, and by `FlightPhysics.ApplyBlock` at apply when `FlightPhysics.PassesAtApply` holds: the block is purely Ground, every command Immediate, it carries no track command, and a phase is active. Such a block has handed its effect to the phase, so the trim drops it during a taxi. Any other block applied under an active phase is never passed and never trimmed: a failed or deferred apply never passes, a WAIT or a tower clearance (lateral/vertical axes) does not pass at apply, and a dispatch-time apply is unchanged. A block a fresh compound preserves, and the compound's own chain, therefore never hold each other: a pre-armed `AT 1000 CM 5000` fires, and `TAXI D; SQ 1234` does not wait behind an unmet `AT 5000 CM 7000`.

All three advancement sites scope to the chain: regime A steps each chain's frontier in frontier order (at most one block passed per chain per tick), `ApplyReadyConditionalBlocks` and `AdvanceQueueWhileIdle` track state per transmission (`TransmissionSet` over stack storage; a queue with more unpassed blocks than it holds tracks them in a heap array, and the small id sets elsewhere count every id as held once full).

A chain that waits never holds another. Blocks with no id (hand-built, or restored from before ids) form one chain under id 0. Both counter-cases (the pre-armed block and the chain behind it) are pinned by tests. `SHOWAT` shows another transmission's running block as `[Active]`, unnumbered and not deletable. A block held behind an earlier one of its chain shows `after [n]` (or `after active`), with its own condition after it when that is still unmet.

**Follow-on blocks hold the chain.** `JRADO`, `JRADI`, `JAWY` and `DEPART` each queue a block that fires at the intercept or the fix.

It is inserted directly behind the block being applied (`CommandQueue.InsertFollowUp`, the block in `CommandQueue.Applying`), carries the parent's `TransmissionId`, and is marked `CommandBlock.IsNavigationFollowUp` (set by the four builders, snapshotted; a block the controller typed in the same shape, such as `AT OAK120 JRADO OAK120`, is an ordinary conditional), so the next `;` block of the chain waits behind it.

It waits until the `JRADO` intercept has applied and the outbound heading is reached, until `DEPART`'s fix is reached and its heading flown, and, for `JRADI` and `JAWY`, until the aircraft is established: the follow-on's `TrackedCommandType.Established` completes once the intercept has applied and the true ground track is within `RadialInterceptDeg` of the course to the active fix (or the route is flown out).

`Established` counts as lateral and is appended to the enum. The four builders set `Dimensions = Lateral`, so a restored follow-on is lateral too; a follow-on restored from before `IsNavigationFollowUp` is a conditional, and one from before `Established` keeps its saved kind and waits for the fix.

**A later lateral instruction discards the pending join.** A heading, or any later lateral instruction from another transmission, supersedes the pending lateral block of a chain: `PartitionQueue` drops that block whole and every later unapplied block of its transmission, altitude and speed parts included, nothing split off (`JRADO SNS264; DCT SHOEY, CM 070` then `FH 360` drops the join, the DCT and the CM).

Unapplied blocks of that chain before the superseded block split as before (`CM 050; SPD 100; DCT OAK` then `FH` keeps the speed). A heading that fires from a condition or preset (`AT 5000 FH 090`) does the same to other transmissions' pending follow-ons when it fires (`CommandQueue.DiscardFollowUpsSupersededBy`). Only an incoming lateral instruction drops the chain; vertical and speed supersede keep the per-block split.

A heading or direct that replaces a running direct drops every unapplied block queued behind it in that transmission too (altitude, speed, squawk, frequency change, conditional items), so none starts because the leg was replaced; one warning names each item (`queue cleared by FH 270 (lost: CM 050)`) and the aircraft keeps its last altitude. `ADCT`, `ADCTF` and `DEPART` from a fix still ahead keep the running direct, so what waits behind it stays queued with no warning; lateral work queued behind it is still dropped (`SupersedeScan`, `SupersededAxes.KeptLegAxes`). A transmission that also holds a replacing heading or direct replaces the leg.

A heading or direct that fires from its own condition before the typed fix does the same to the other transmissions' chains: `DCT FESIK; CM 100` running and `AT OAK DCTF SUNOL` firing before FESIK drops the CM with `queue cleared by AT OAK DCTF SUNOL (lost: CM 100)`, as a typed `DCTF SUNOL` does (`CommandQueue.DiscardFollowUpsSupersededBy`, `FlightPhysics.DiscardSupersededByFiring`).

A second part with no condition or `WAIT` is immediate for supersede, as it acts when the dispatch runs, but a flown-route alias in it (`&nav`) is picked when that part runs (`CommandDispatcher.PickFixes`). A `DEPART` from a fix such an alias still names always counts as flying the running leg and keeps it (`FliesRunningLegOn`).

A later `CM`/`DM` does not touch the queue for crossings: it cancels the altitude of every ATC crossing an earlier transmission stamped on the route (`CFIX`; on the pending SID route or the live one), leaving the crossing speeds and their reverts to a later speed instruction. A crossing stamped in the maintain's own transmission stays, so `CFIX X 110, CM 150` keeps the crossing.

**A direct finishes at its last typed fix.** A direct (`DCT`, `DCTF`, a constrained `DCTF`, `TLDCT`, `TRDCT`, `ADCT`, `ADCTF`) or a `CFIX` is finished when the aircraft sequences the last fix the controller typed (`TypedFixCount` of the command; the last fix of a constrained `DCTF`; the `CFIX`'s own fix), whatever route follows it.

The part behind it starts there, not when the route is flown out: `DCT SUNOL; CM 100` climbs at SUNOL, `DCT SUNOL ALTAM; CM 100` at ALTAM, `CM 050; CFIX SUNOL 100; SPD 210` slows at SUNOL. Every other navigation command keeps the route rule (finished when no route is left to fly), and a direct flown under an active phase stays the phase's.

`CommandDispatcher.TrackApplied` writes the fix on the tracked command (`TrackedCommand.CompletesAtFix`) when its block applies, from the commands that applied, so a `&nav` alias is already picked.

`FlightPhysics.SequenceFix` sets the mark (`TrackedCommand.HasReachedFix`, through `CommandQueue.MarkReachedFix`) at the fly-by turn, once no target of that name is left on the route: a name is matched by name, so a fix that stands twice is reached at its last place, and the clearance-limit direct marks nothing. A route that holds no target of that name when the block applies sets the mark at once.

A fix cut from the route is never sequenced, so it is never reached. A `DEPART` from an earlier fix, or an `EAPP` or other runway change, that takes the typed fix of a running direct or `CFIX` off the route drops what waits behind it, and a part waiting for the cut fix that stands behind a direct or `CFIX` of its own line, with `queue cleared by DEPART FESIK 270 (lost: CM 10000)`; the part does not start when the shortened route is flown out.

The drop is made where the cut is made (`CommandDispatcher.DropBehindCutFixes`, `CommandQueue.TakeBehindCutFixes`), so a typed, a fired and a reaction-delayed command all go through it. A part sent alone (`AT PITTS CM 100`) survives a cut, as it survives a heading, and what stands behind the `DEPART` or `EAPP` in its own line stays. A name counts as cut only when no target of that name is left on the route.

`TrackedCommand.HasReachedFix` is the only home of "reached"; `FlightPhysics.IsNavigationFinished` reads it or an empty route. Both fields are snapshotted and omitted when empty, so a direct restored from an older snapshot finishes when its route is flown out.

When the queue passes a block holding such a direct (`CommandQueue.Pass`), it marks the transmission's unapplied blocks `CommandBlock.FollowsFinishedDirect`.

A frontier whose own trigger is unmet normally holds its chain with no lookahead; behind a finished direct whose route is still flown (`CommandQueue.KeepsLookaheadOpen`) every conditional behind the frontier is still checked each tick, as while the direct ran (`DCT FESIK; AT PITTS SPD 210; LV 100 FH 270` fires the heading at 10,000 ft with PITTS still ahead). With the route flown out the old rule returns.

The pending list reads the same (`ConditionalList.HolderOf`): those parts show their own condition and no `after [n]`.

**What a later instruction drops behind a finished direct.** Past the typed fix the direct is finished, not replaced, so the replace rule above no longer applies; what it costs the parts still waiting is judged by the route it takes away.

A heading or direct, or any lateral instruction that leaves the route (`CommandDispatcher.LeavesRoute`), drops the first block of that transmission still waiting for a fix on the route (a `ReachFix` trigger) and every unapplied block after it, under the same `queue cleared by …` warning (`DCT SUNOL; AT ALTAM CM 100`, past SUNOL, then `FH 270`). A block waiting on another condition (`LV`, `WAIT`), and any before the first waiting block, stay.

The route judged is the one the aircraft really has (`NavigationCommandHandler.RouteToResume`): the pending route of a SID handover, or the route an orbit outside an airspace boundary put aside, else the live one.

A heading or direct with no condition of its own behind a conditional part of its line (`LV 060 CM 090; FH 270`) costs another line's direct the same as a conditional one.

`ADCT`, `ADCTF`, `DEPART` from a fix on the route and an approach clearance leave the route and drop nothing of this kind (lateral work queued behind the direct is still judged as behind a running one, and an altitude waiting on its own stays, typed or fired); a `DEPART` or a runway change drops by the cut rule above. `CLAND`, `TG`, `SG`, `LA`, `COPT`, `EXT`, `SA`, `MNA` and `RWY`, typed or fired, drop nothing behind a direct.

`CVIA` and `DVIA`, typed or fired, drop a speed waiting for a fix on the route, behind a direct or alone, with the same warning (`CommandDispatcher.CancellingWaitingSpeeds`, as they cancel the speed in force). The rest of its block stays, and `DVIA SPD 210` restates a speed.

A block that held only the speed hands its condition to the next part of the line when that part has none of its own (`CommandQueue.RemovePassingItsCondition`), so that part still starts at the fix and the pending list shows it as `at PITTS: CM 10000`. `DVXM` is unchanged.

An instruction that fires from a condition costs the same (`CommandQueue.LostWithRoute`), judged after it applied by what it did: it left the route only when the aircraft flies to another target or a phase took the route over (`FlownBefore.IsLeftBy`), so a fired instruction that arms or assigns and leaves the route alone drops nothing.

It ends the other transmissions' navigation commands still running (`CompleteReplacedLegs`) and drops, from its own line, the parts ahead of it waiting for a lost fix (`DCT FESIK; AT PITTS SPD 210; LV 100 FH 270`, the heading fires before PITTS: the `AT PITTS` part goes with the warning); what stands behind it stays.

Blocks with no transmission id are skipped by both. `JAWY` with no fix behind the aircraft sets its trigger radial to the bearing from the first fix to the aircraft, so the intercept fires on the next tick and the aircraft goes direct to the first fix.

## Completion per command category

Classification happens once, at block build time: `CommandDescriber.ClassifyCommand` maps each
parsed command to a `TrackedCommandType`. `ClassifyCommandCompletenessTests` pins every type that
classifies `Immediate` to a curated allowlist — a new command silently falling into the
`_ => Immediate` fallback fails the test.

| TrackedCommandType | Complete when | Notes |
|---|---|---|
| `Heading` | `NavigationRoute` empty and heading within 0.5° of target | `IsHeadingReached` |
| `Altitude` | `Targets.TargetAltitude` nulled (within 10 ft) **or the aircraft is on the ground** | on-ground: `UpdateAltitude` early-returns, so a pre-issued climb counts as accepted-and-pending — the chain advances while the target stays armed for departure (while a ground phase owns the aircraft completion tracking does not run, so `FlightPhysics` marks each applied block's pending Altitude command complete there, for a climb queued behind a lined-up aircraft's chain) (the standard pre-departure "maintain" clearance, 7110.65 §4-3-2.e / AIM §4-4-10.g). Speed deliberately gets **no** such escape: `UpdateSpeed` runs on the ground and genuinely converges, so its target nulls normally — the asymmetry is intentional |
| `Speed` | `Targets.TargetSpeed` nulled (within 2 kt), or `FlightPhysics.IsSpeedAssignmentHeldAtSpeedLimit` | An assignment above the speed limit (14 CFR 91.117 or the type's Vmo/Mmo) keeps its target standing at the cap; the block completes once IAS settles within 2 kt of `min(limit, SpeedCeiling)` (`SPD 210; H 090` under a Class B shelf advances at 200) |
| `Navigation` | A direct or `CFIX`: its last typed fix was sequenced (`TrackedCommand.HasReachedFix`); any navigation command: no route left to fly (`!HasRouteToFly`; the clearance-limit direct does not count) | `FlightPhysics.IsNavigationFinished`; 0.5 nm arrival / turn anticipation; see "A direct finishes at its last typed fix" |
| `Immediate` | instantly on apply | one-shot commands, and **every phase-installing command** — see below |
| `Wait` | countdown elapsed (`WaitRemainingSeconds` / `WaitRemainingDistanceNm`) | |

**Phase-installing commands** (pattern entries, approaches, taxi, takeoff/landing, holds, military
routes, …) classify `Immediate`, and that is irrelevant to chaining: the moment their handler
installs a `PhaseList`, regime B/C takes over and anything queued behind them is governed by the
*phase's* lifetime, not by a completion predicate.

**Indefinite-hold installers.** Untriggered blocks chained behind a command that installs an
open-ended phase never fire until further clearance ends it, so dispatch warns at issue time
(`CommandDispatcher.WarnIndefiniteHoldChain`, predicate
`CommandDescriber.InstallsIndefiniteHoldPhase`, pinned by `IndefiniteHoldMarkerTests`). The chain
still queues — "after the hold, do X" is preserved — and *triggered* tails still fire mid-phase.
The warning set is per-**command**, not per-phase, because several of these phases have exits:

- **Warned:** `HOLDP` (HoldingPatternPhase with `MaxCircuits = null` — the self-completing
  `MaxCircuits = 1` HILPT is installed by CAPP/JAPP, not by HOLDP), the HPP*/HFIX* VFR holds
  (VfrHoldPhase never self-completes), and `FOLLOW` (VfrFollowPhase exits only on
  lead-landed/lead-lost — the warning is conservative but correct for continued following).
- **Not warned:** `FOLLOWG` — FollowingPhase self-completes on *both* of its exits (runway
  hold-short reached, lead departed) into an `IsIdleAwaitingCommands` phase where chained blocks
  fire, so `FOLLOWG X; CROSS 28R` is a working idiom (its designed terminus, even); and `CAR` —
  only the refueling *anchor* case (AerialRefuelingAnchorPhase) is open-ended, and anchor-vs-track
  can't be resolved at dispatch classification time.

A real hold ends with further clearance, not by itself (7110.65 §4-6-1.c requires an EFC when
delay is expected; §4-6-2.a requires the clearance beyond the fix) — which is why pre-queuing an
untriggered tail behind a hold deserves a warning: it is not an EFC, and no controller pre-issues
the onward clearance to fire at an unspecified future moment.

**A block chained behind a moving follower's `CROSS`.** `CROSS 1L 1R; HOLD` to a `FOLLOWG` follower that is moving has no `CrossingRunwayPhase` to wait for: its `AfterRunwayCrossing` trigger carries every runway the `CROSS` named (`BlockTrigger.FollowCrossingRunways`), and fires once the current `FollowingPhase` is done with all of them, in any order: each runway's crossing clearance spent, the follower's tail and wingtips past that runway's bars.

Blocks chained after it then fire by the normal rules. A taxi `CROSS`'s trigger still waits for the `CrossingRunwayPhase`.

A `CROSS` that releases a hold with no ground layout (the aircraft's and the dispatch context's both absent) is refused `No ground layout available`, so a block chained behind it never gets an `AfterRunwayCrossing` trigger to wait on.

**A `CROSS` before a `CTO`/`LUAW` in one transmission.** Held short of a *taxiway*, `CROSS 28R; CTO 28L` and the one-block `CROSS 28R, CTO 28L` (7110.65 3-9-10.e) are the same thing: the CROSS installs nothing (`DispatchContext.CrossFeedsFollowingClearance`) and the clearance's implicit taxi crosses its runways (`CommandBlock.CrossingsClearedInTransmission`); a crossing that taxi cannot make refuses the whole transmission up front.

While such a clearance is queued, an `HS` of a carried runway takes that crossing off it and leaves it queued (`CommandDispatcher.HoldShortLater.cs`, `TakeOffCarriedCrossing`), so the pilot answers that he needs to cross when it comes due.

Held short of a *runway*, `CommandDispatcher.NormalizeCrossThenClearanceAtCrossingHold` splits the one-block form into the `;` form first, so the clearance waits behind the crossing like any chained block.

**A `CROSS` behind a `TAXI`.** `CommandDispatcher.TaxiFold.cs` folds `TAXI B W 30; CROSS 28R` into the inline `TAXI B W 30 CROSS 28R`: the crossing is cleared as the route is built, the aircraft does not stop at the bar, no `CROSS` is queued behind the taxi, and the pilot says it once in the route. Several chained `CROSS` blocks fold in order, so all are cleared at once. The `CROSS` stays a queued block when it has a condition, an `HS`, `EXP` or another command beside it, names a taxiway or the `TAXI`'s own destination runway, or the `TAXI` has an `HS` or a `CROSS` beside it (`TAXI D J HS J; CROSS 28R` holds short of J, then crosses); a runway off the route warns and the taxi goes ahead. A later `CTO`/`LUAW` in the line still carries the crossing, and with no destination `TAXI D; CROSS 28L` routes past 28L. The pending-command list, the `[Deferred]` line and `BEHIND`'s release test read a waiting line as it will fire (`CommandDispatcher.DeferredPayloadAsFired`), so a waiting takeoff clearance with a sibling shows as one clearance.

## Abort on fire-time failure

`DryRunValidate` runs only the first, unconditioned block before a compound is accepted. Every
later block is validated by its own handler at fire time, and **a fire-time failure aborts the
remainder of that compound's chain** — the follow-on instructions were premised on the failed one,
and the FAA model for a partially-invalidated clearance is re-issuance, not fragment survival
(7110.65 §4-2-5.b "restate all applicable altitude restrictions"; AIM §4-4-10.g — omission from an
amended clearance cancels). `CommandQueue.DiscardChainRemainder` removes every later,
not-yet-applied block with the same `TransmissionId` (for blocks with no id, the same `SourceCommandText` — blocks
queued by *other* transmissions survive; a transmission whose first block fails at dispatch removes only its own blocks, `RemoveTransmission`), marks the failed block's commands complete so the queue
advances past it, and one warning names both the failure and the discarded commands. A discarded or refused speed stamps no `ControlTargets.AssignedSpeedTransmissionId`, so a via or approach clearance of the same transmission does not treat it as restated: `NavigationCommandHandler.SpeedStandsUnderClearance` judges the speed in force when the clearance fires.

A waiting part dropped for a flown-route alias that names nothing is the other exception: `FlightPhysics.ApplyBlock` asks `CommandDispatcher.PickHeldFixes` first and, when the block names nothing, drops that block alone (`DropBlock`: it counts applied and passed, its track commands included), one warning `{callsign} dropped {part} ({alias}: {reason})` names it, and the blocks behind it of its chain still run.

A fired `WAIT`/`BEHIND` deferral does the same through `CommandDispatcher.PickFixes` in `SimulationEngine.FireReadyDeferral`: its part with nothing to name is left out and the rest dispatches.

One block is not a fire-time failure: a CTO, CTOPP or LUAW block for a departure under a hold for release (`Ground.HeldForRelease`). `FlightPhysics.ApplyBlock` leaves it unapplied with its chain intact (`WaitsForRelease`) and returns `BlockApplyOutcome.Deferred`, not `Failed`: nothing is discarded.

At the triggered sites (`ApplyReadyConditionalBlocks`, the idle scan's triggered branch, the fix and ground-node Notify loops) a deferred block is skipped like an unmet trigger, so triggered blocks behind it still fire; an untriggered deferred block stops the idle scan as an unfinished regime-C block does.

The first time a block waits, the terminal shows `{callsign} {block} waits for the release`. It fires once `REL` or `HFROFF` lifts the hold ([hold-for-release.md](hold-for-release.md), "Runway-entry gate").

Ownership: `FlightPhysics.ApplyBlock` owns the abort for every apply path (all three regimes, both
Notify event paths, `NotifyPhaseAdvanced`); `SimulationEngine.ProcessTriggeredTrackBlocks` invokes
the same discard when a triggered **track** command fails at `TrackEngine.Dispatch`
(`AT FIX HO 2B; FH 090` must not fly the heading after a failed handoff). Callers of a failed apply
**stop scanning the queue for the rest of the tick** — the discard mutated the block list, and
latched triggers make the re-scan next sub-tick lossless. Per-path regression matrix:
`ChainAbortAndCompletionTests`. Note that a *typed* compound containing a track verb never reaches
`DispatchCompound` whole: the action router (and the live server before it) splits it with
`CompoundPolicy.TrySplitSpecialCompound` into units that dispatch independently, so `DCT OAK; AT OAK
HO ZZ9; SQ` applies the `SQ` at issue time. The path that hands a triggered track verb its chain-mates
is a scenario preset (`DispatchPresetCommands` → `DispatchSinglePreset`, which tries `TryDispatchImmediateTrackPreset` and `TryDispatchImmediateCoordinationPreset` first and otherwise calls `DispatchCompound` directly), which is the path the
track-failure test drives. A preset led by `AS {tcp}` (`PresetActingAs.Split`) dispatches on its own, acting as that position, and is never joined into a `CFIX` composition. A preset that is one block of flight-plan or global verbs (`DA`, `FP`, `VP`, `REMARKS`, `SQALL`, `SNALL`, `SSALL`) never reaches `DispatchCompound`: `TryApplyScriptedPreset` runs it through the scripted route first, and a `WAIT` payload of such a block does the same when it fires (see [command-pipeline.md](command-pipeline.md)). A preset chain that mixes a squawk with aircraft commands does reach it, and the squawk's block runs through `DispatchContext.ScriptedArm`.

Parallel (`,`) semantics: `BuildApplyAction` short-circuits at the first failing sibling — earlier
siblings stay applied, the block as a whole counts failed, and the chain remainder is discarded. A command the then-current phase rejects at its gate (`FiredGateRefusal`, the live path's refusal text) is not a fire-time failure of that kind: a block of several commands is judged on a dry-run copy first (`FiredBlockRefusal`) and a rejection refuses the whole block, applying nothing of it; a single-command block is refused the same way at its one apply.
Triggered and sequential blocks get identical abort treatment. Partial application matches how a
partially-unable clearance plays out: the pilot flies what they accepted and says "unable" to the
specific item (AIM §4-4-7.c accept/refuse; 7110.65 §2-1-18.c UNABLE) — a turn already begun is not
un-flown because a later element of the same transmission was unworkable.

## Non-compoundable commands

A genuinely multi-command compound containing a command from `CompoundPolicy.IsNonCompoundable`
(PAUSE, spawn, flight-plan ops, room-wide/global commands) is rejected up front on both sides —
server (`RoomEngine.SendCommandAsync`) and client (`MainViewModel`, same shared predicate) — with
*"{verb} cannot be part of a chained command"*. `DEL` and `DEST`/`APT` are deliberately excluded:
they chain correctly through the queue (`CROSS 28R; DEL` #311, `AT 5000 APT OAK`). A line the
single-command parser accepts whole (free-text `NOTE …`) is not a chain.

The room-wide squawks `SQALL`/`SNALL`/`SSALL` (`CompoundPolicy.IsChainableGlobal`) are the exception to the rejection set: a chain may carry them, typed, in a preset or behind `WAIT`/`WAITD`, and each runs through the engine's scripted route (`DispatchContext.ScriptedArm`) when its block runs, at once for the first block and at its gate for a later one. `CompoundPolicy.FindRefusedInChain` is the one verdict the router, the dispatcher and the client's pre-send check read: it names every `IsRefusedInChain` verb (the rejection set but those squawks, so `PAUSE`, `UNPAUSE`, `SIMRATE`, spawn and `SetActivePosition` stay refused), and a global squawk beside a scoped special (a track, coordination, strip or TDLS verb) with the same wording, because the router would split that line into units that never reach the scripted route. A context built without `ScriptedArm` (a test harness) refuses the squawk in a chain the same way.

The same two sites refuse a *parallel* block that pairs a takeoff clearance with an immediate turn
(`CTO, R270`, also `CTOPP`/`GO`; `CompoundPolicy.FindTakeoffPairedWithImmediateTurn`) with *"… cannot be
paired with a takeoff clearance — for a 270° departure use CTO MR270 or CTO ML270"* (for a 360: clear for
takeoff, then issue it once airborne — `CTO 360` is a heading): it is a mis-spelling
of the departure modifier, and applied as typed it would roll the aircraft and reject (or, before the
handler guard, wedge) the turn. The sequential `CTO; R270` is deliberate and allowed — the turn queues
until airborne. `L270`/`R270`/`L360`/`R360` themselves refuse an aircraft on the ground
(`PatternCommandHandler.TryMakeTurn`).

A direct beside a plain takeoff clearance (`CTO, DCTF SUNOL`, `CTO, DCT A B C`; `CommandDispatcher.FoldDepartureSiblings`) is queued as a block that waits for `BlockTriggerType.AfterDepartureTurnGate` (label "after the departure turn"): IFR 400 ft above the field; VFR past the departure end and within 300 ft of pattern altitude (AIM 4-3-3, FIG 4-3-2 Key).

Once the initial climb was seen (`CommandBlock.TriggerClimbObserved`) and it ended under the gate, the direct fires at once (VFR also past `CommandBlock.TriggerDepartureEnd`).

A CTOPP takes its siblings at once (`CommandDispatcher.FoldPresentTakeoffSiblings`), never queued, since it has no departure turn gate: a direct (`DCT`, `DCTF`, `TLDCT`, `TRDCT`, one fix or several), a heading or a turn to a heading beside it makes it a departure from the present position (`CTOPP, DCT SUNOL` is `CTOPP DCT SUNOL`), and a CM beside a CTOPP that departs is its altitude. `DCT` keeps the programmed-fix check, `DCTF` skips it, and a slot already filled is refused as a CTO refuses it. A CTOPP with only a CM is refused *"unable climb: CTOPP holds in a hover; add a heading or a direct"*; anything else beside the liftoff that would clear it is refused at the gate.

A CM or DM beside a pattern entry (`ELD`/`ERD`/`ELC`/`ERC`/`ELB`/`ERB`), before or after it in the block, is the altitude the entry and its circuit fly (`CommandDispatcher.OrderEntryAltitudes` puts it behind the entry; `CM 015, ERD 28R` is `ERD 28R, CM 015`). A later lone CM cancels the entry and ends that altitude, and an entry to another runway drops it (`AircraftPattern.AltitudeOverrideFor`). Beside `EF` it is refused *"unable climb and maintain 1,500: a final entry flies the glideslope"*.

A pattern-exit departure (`MRC`/`MLC`/`MRD`/`MLD`) with any direct flies the exit, then the direct. Closed traffic with a direct, and any other assigned departure (heading, relative turn, direct, runway heading, on course) with a direct, is refused whole with *"unable force direct X: the takeoff clearance already assigns {departure}"*; `CTO, FH E` (a cardinal heading) is refused.

A block whose trigger can no longer fire (`CTOC`, a rejected takeoff, a helicopter cancelled into a hover) is marked `TriggerMissed` and dropped with the rest of its transmission: `{callsign} {source}: unable — no longer cleared for takeoff — rest of transmission discarded: {rest}`; the `OTG` missed block (landed full stop) uses the same "rest of transmission discarded" format (`FlightPhysics.DiscardMissedTriggerBlocks`). A direct behind a pattern exit fires only once the `PatternExitPhase` completed; an exit replaced before it completes (MLT/MRT, a pattern entry, a vector) drops the direct with `{callsign} {source}: unable — the pattern exit was cancelled — rest of transmission discarded: {rest}` (`CommandBlock.TriggerPatternExitObserved`). A reaction-delayed vector drops the waiting direct as an immediate one does.

An `OTG` block can also be taken before it fires. An IFR go-around outside a traffic pattern removes its heading and altitude and flies them; what is left stays queued (`CommandDispatcher.TakeOnTheGoClimbOut`, [phases.md](phases.md)).

A `GA` with its own lateral instruction drops the lateral and altitude commands of the block and its chain, as does a later approach clearance (`DropOnTheGoGivenBefore`). A later `CLAND`, `CLANDF` or `LAHSO` drops the whole block and its chain (`CommandDispatcher.EndingOnTheGo`). Each warns `queue cleared by …`.

Earlier and later go by when the controller gave each instruction, not by when a delay let it apply. Both drops also cut transmissions still deferred (`CutPendingOnTheGo`), rewriting their source text so that a snapshot restore does not bring the cut part back. Text that cannot be written to read back is kept whole, with a warning in the log.

A takeoff clearance chained with `MLT`/`MRT` (`CTO, MLT 28L`, or an unconditioned next block `CTO; MLT 28L`) is the opposite case: `CommandDispatcher.FoldTrafficDirectionIntoTakeoffClearance` rewrites it at dispatch time into the closed-traffic modifier `CTO MLT 28L` (recorded text and client parse unchanged). Only a plain `CTO` folds; one carrying another departure is refused whole with *"Conflicting departure instructions: … ; use CTO MLT 28L"*. A standalone `MLT`/`MRT` on the ground before a takeoff clearance is refused by `PatternCommandHandler`.

Both parsers (`CommandSchemeParser.ParseCompound` on the client, `CommandParser.ParseCompound` on the server) also refuse
a bare condition — an `AT` block with no command of its own — that has another block or command after it (`AT SUNOL; DM 020`,
`AT SUNOL, DM 020`), with *"AT has no command before the ';' — did you mean 'AT SUNOL DM 020'?"*
(`CommandSchemeParser.EmptyConditionFailure`, shared). Split at the separator, the condition would trigger nothing and the
command would run as an ordinary block. A bare condition that ends the input (`AT BRIXX`, `CM 050; AT BRIXX`, and `AT BRIXX,` canonicalizes to `AT BRIXX`) stays
accepted on the client; a bare altitude condition (`AT 5000`) at the end is still refused there, and `AT 5000; DM 020` gets
the empty-condition failure like a fix. The token-shape refusals (`AT A/B/C`, `AT A/A`, `AT $`, `AT @`) are one helper,
`CommandParser.AtConditionTokenShapeFailure`, called by both `ParseAtCondition` and the client's `ParseBlockToCanonical`, so
the words cannot drift. `LV`, `ATFN`, `ONHS` and `OTG` never reach this case: each refuses a missing command in its own branch.

## Historical failure classes (what regressions look like)

1. **Single-path fixes** (#294): `UpdateCommandQueue` has parallel scan paths (current-block,
   lookahead, idle, two Notify events) — a fix applied to one must be checked against the others.
   The abort design counters this by living inside `ApplyBlock` itself.
2. **Client canonicalizer drift** (#335): server-side condition/WAIT/compound-policy changes need
   the client mirror updated in lockstep — bugs otherwise reproduce only on the typed path. Shared
   predicates (`CompoundPolicy`) remove the drift by construction.
3. **Dimension-table drift** (#296/#336/#422): `GetCommandDimension` and `GetQueuedCommandDimension`
   answer two different questions and drifted apart for ~50 verbs. **Closed by construction**:
   both sides are declared per verb as `CommandDefinition.FiredDimension` and `QueuedDimension`, `required`
   properties, so the compiler rejects a new command that does not state them. `GetCommandDimension` keeps code arms only for
   the instance-sensitive verbs (`CTO`/`CTOPP`, `CFIX`, `EXP`) and returns the registry value for every other verb;
   `QueuedCommandDimensionTests` pins every verb's fired value and `QueuedDimension_IsNeverBroaderThanFiredDimension` the invariant that binds them.

   The two axes to keep straight:

   - **Fired** — what the command seizes once it runs. A landing clearance and a go-around take everything; a surface
     clearance (taxi, pushback, hold-short, crossing, exit instruction, air taxi) takes `Ground` only, so
     queued airborne work — a pre-departure altitude, a pre-armed departure turn — survives the taxi phase
     (§3-7-2 vs §4-3-2.e / §5-8-2.a). The takeoff family follows the same rule with one extra step: `LUAW`,
     `CTOC` and `GO` fire `Ground` alone, and a takeoff clearance adds only the airborne axes its own text
     assigns — `CTO RH` / `CTO LT270` → `Ground | Lateral`; `CTO MLT`/`MLC` (a circuit) and any `CTO`/`CTOPP`
     carrying an altitude → plus `Vertical`; a bare `CTOPP` → `Ground | Vertical` (the hover height is an
     altitude, no track is given). No member of the family ever claims `Speed` (§3-9-10.a, §5-8-2.a,
     AIM 4-4-10.g; §5-7-1.d names the clearances that cancel a speed and a takeoff clearance is not among
     them). `CommandDescriber.TakeoffClearanceDimension` is the arm.
   - **Queued** — what it occupies while it waits, i.e. which incoming commands displace it first. A
     pattern entry takes all three axes when it fires, but while it waits it is only a lateral plan.

   `CommandDimension.Ground` is a fourth axis, deliberately outside `AllAirborne`: 7110.65 §3-7-2 taxi
   clearances and §5-6-2 vectors are disjoint clearance domains. §5-8-2.a *requires* the initial heading
   be assigned before departure, so a takeoff clearance sharing the `Lateral` bit would be deleted by the
   very heading that accompanies it. Surface verbs therefore both queue *and* fire as `Ground`, which keeps them
   reachable by a fresh surface clearance while a vector, an altitude or a speed cannot touch them.

   Blocks a fresh compound preserves (`ClearConflictingBlocks` survivors) are re-inserted *ahead* of the
   compound's own new blocks, not behind them: a survivor's trigger predates the transmission, and behind an
   untriggered chain-mate it was never examined again (`ApplyReadyConditionalBlocks` stops at the first
   untriggered block while a phase is active), so `AT 1000 CM 5000` then `CTO; SQ 1234` fires the climb. Each
   transmission advances on its own frontier, so neither side holds the other.

   A single-block fresh taxi or pushback clearance (`TAXI`, `TAXIAUTO`, `RTAXI`, `PUSH`, `PUSHM`, forced forms) given during a phase supersedes like a multi-block compound for ground work: it drops queued `Ground` blocks and cancels pending or expired `WAIT` / `GIVEWAY` deferrals carrying surface work, and the `lost:` warning names the cancelled deferrals. Deferrals with no ground axis stay. `HOLD`, `RES`, a lone `HS` / `CROSS`, `AIRTAXI`, `FOLLOWG` and a mid-push `PUSH FACE` / `PUSH TAIL` keep the chain.

   `CTOC`, a runway `HS` and `HOLD` do cut line-up and takeoff clearances (`HOLD` a waiting `RES` too) out of queued blocks and deferrals, with what depends on them (`CommandDispatcher.TakeBackClearance.cs`).

   Note the word `None` means the same thing on both sides, no axis: an *incoming* `None` (a bare `WAIT`) supersedes nothing in `ClearConflictingBlocks`, and a *queued* `None` is superseded by nothing.
4. **Split-block metadata loss** (#281): `SplitBlockNonConflicting` rebuilds a partially-superseded
   block; every `CommandBlock` field must be re-derived or copied. `SplitBlockPreservationTests`
   pins the full property set by reflection. `TransmissionId` belongs to the transmission that queued the kept commands, so the rebuilt block copies it rather than taking the superseding transmission's; so do `CrossingsClearedInTransmission`, `CrossFeedsFollowingClearance`, `RunwaysCrossedInTransmission` and `GivenBeforeHold`, which are serialized and never recomputed from `SourceCommandText`, since a repeated or split block cannot be placed in its transmission from the text.

   A queued block dropped before it applied (a later lateral command, `DELAT`/`DELCOND`, `NODEL`, a fire-time chain abort) needs no bookkeeping for a DVIA or CVIA it held: a CFIX takes no reverts only when a via clearance of its own transmission has already applied (`AircraftProcedure.StarViaTransmissionId` / `ClimbViaTransmissionId`, read by `NavigationCommandHandler.ViaAppliedInTransmission`), so a CFIX queued beside a dropped or refused via clearance fires as a lone CFIX would, with its reverts.
5. **Idle-phase stranding** (#407/#311): a new "waiting for a command" ground phase must override
   `IsIdleAwaitingCommands` or untriggered chains behind it strand forever.
6. **One TRACK table** (#199, CASUP): every run kind — the live room included — dispatches a track
   verb through `TrackEngine.Dispatch` via the router's `Track` arm; add a verb there and nowhere
   else (the live/replay divergences of #199 and CASUP came from a second, server-side table).
7. **Restore rehydration**: a queued block's `ApplyAction` is a closure; snapshot restore rebuilds
   it from `SourceCommandText` (`RehydrateRestoredQueueBlocks`) — without it a restored block fires
   as a silent no-op.
