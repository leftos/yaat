# Command Pipeline

> Read this before touching `MainViewModel.SendCommandAsync`, `CommandSchemeParser`, `CommandDispatcher`, `RoomEngine.SendCommandAsync`, or any `*CommandHandler.cs`. Walks an example command end-to-end.

## Worked example: `UA H180 AT FIX1`

The instructor types `UA H180 AT FIX1`. By the end of the tick, `ControlTargets.TargetTrueHeading = 180` is queued behind a "reach FIX1" trigger. Here's every step.

### 1. Client input — `MainViewModel.SendCommandAsync`

(`src/Yaat.Client/ViewModels/MainViewModel.cs`)

- Input starting with `.` (or the `CRC ` force-alias prefix) never enters this pipeline — it is a client-local dot command: YAAT's scope markers first, then CRC aliases. See [client-mainviewmodel.md](client-mainviewmodel.md) § `SendCommandAsync`.
- Macro expansion (`TypedCommandText.TryExpandMacros`, over `MacroExpander`) runs before callsign resolution, so `#climb 5` could become `CM 5000`.
- The first whitespace-delimited token is the **partial callsign**. `CallsignPrefixResolver.Resolve` matches `"UA"` against `Aircraft.Callsign` (exact, then substring via `CallsignMatcher`); when multiple aircraft match, the status bar shows an ambiguity message listing the candidates and the command is not sent.

  A leading token that is a known command verb (e.g. `CM`) is never treated as a partial callsign — only an exact callsign match overrides it — so `CM 020` is a climb/maintain for the selected aircraft even when live callsigns like `CMD2` contain the substring.
- Optional `**` override prefix bypasses assignment-ownership checks.
- `CallsignArgumentResolver.TryRewrite` rewrites partial callsigns inside arguments (e.g. `FOLLOW UA` → `FOLLOW UAL123`).
- Client-side gates run on the canonical text before it is sent: the VFR command gate (`VfrCommandGate`), and the mirrors of the router's two chain refusals, `CompoundPolicy.FindNonCompoundableInChain` and `CompoundPolicy.FindTakeoffPairedWithImmediateTurn` (the same predicates the server uses, so the verdicts cannot drift).
- Sends via SignalR: `SendCommand(callsign, command, initials)` — three strings, JSON-serialized.

The client **does** canonicalize before sending: `SendCommandAsync` runs `CommandSchemeParser.ParseCompound` and transmits `compound.CanonicalString`, not the raw input.

The server re-parses that canonical string with `CommandParser.ParseCompound` and is authoritative for execution — but any shape the client canonicalizer produces is what the server sees, so canonicalizer bugs (e.g. issue #335, where a condition-led `WAIT` compound was split into a top-level unconditioned payload block) change runtime behavior on the interactive path even when the direct server parse is correct.

### 2. Parsing — `CommandSchemeParser.ParseCompound`

(`src/Yaat.Sim/Commands/CommandSchemeParser.cs`)

Compound syntax:

| Operator | Meaning |
|---|---|
| `;` | sequential — next block runs after current block completes |
| `,` | parallel — blocks run concurrently (subject to dimension conflicts) |
| `LV <alt>` | block fires when aircraft passes that altitude |
| `AT <fix>` | block fires when aircraft sequences that fix |
| `ATFN`, `ONHO`, `GIVEWAY` … | other deferred triggers (see `BlockTrigger`) |

`H180 AT FIX1` parses to a single `ParsedBlock`:
- `Condition = AtFixCondition("FIX1", …)` (queued as a `BlockTrigger` of type `ReachFix`)
- `Commands = [ FlyHeadingCommand(180) ]`

`ToCanonical()` normalizes aliases (`H` → `FH`, etc.) and produces a stable string used for recording and replay.

### 3. Hub — `TrainingHub.SendCommand`

(`yaat-server: src/Yaat.Server/Hubs/TrainingHub.Commands.cs`)

Resolves the connection's `RoomEngine`, opens a room scope, and delegates to `RoomEngine.SendCommandAsync(connectionId, callsign, command, initials)`.

### 4. RoomEngine routing — `RoomEngine.SendCommandAsync`

(`yaat-server: src/Yaat.Server/Simulation/RoomEngine.cs`)

The room's part is **policy and echo**; the command itself is routed by Yaat.Sim's `ActionRouter`, the same route a
Sim replay, a server reconstruction and the bare test engine take:

```
SendCommandAsync(connectionId, callsign, command, initials)
  ↓ "** " force-override prefix; aircraft-assignment enforcement (room policy)
  ↓ IsStudentConnection (StudentIssuer): is the issuer the student? -> ActionInput.IssuedByStudent, recorded on RecordedCommand.IssuedByStudent; ActionInput.ChecksNavaidCapability (every connection but the controller AI's) opts the parse into the navaid-capability refusal, recorded on RecordedCommand.ChecksNavaidCapability
  ↓ IssueLive → ActiveSim.Actions.Issue(ActionInput, LiveRoomHost)
  │    (a command typed during tape playback first takes control: the tape is cut at the current second)
  │    ↓ ExtractAsPrefix → strips "AS <tcp>", returns asOverrideTcp
  │    ↓ refuse a chain with a non-compoundable verb, or a takeoff clearance paired with an immediate turn (`CTO, R270`); split a scoped-special compound into units (`RouteUnits`)
  │    ↓ RecordedCommandClassifier.Classify → ArmTable.For(kind)
  │    ↓ resolve the scope (Aircraft: FindAircraft, else "Aircraft 'X' not found") and the identity
  │    ↓ ActionArms aviation arm, solo training: a radio instruction from the student (ArmContext.IssuedByStudent) to a pilot tuned elsewhere
  │      is not heard (TryRefuseNotOnFrequency: nothing applies, a terminal warning follows the echo; solo-training-pilot-speech.md)
  │    ↓ run the row: a Sim body (ActionArms, StripCommandHandler, TdlsCommandHandler, CoordinationCommandHandler, BookmarkCommandHandler,
  │      TransportCommandHandler — IActionHost has no body slot); the body notifies the host's consumers
  │    ↓ record the text with its verdict (RecordedCommand.Accepted), accepted or not
  ↓ terminal echo: "Command" (or "Strip" for a strip verb) + "Response" / "Error"; a global or
    position-scoped command echoes with no callsign
  ↓ FlushTerminalEntries — the SAY-class and spawn lines the sim queued
```

Adding a new verb means giving it a `RecordedCommandKind` and an `ArmTable` row whose body is the engine's (`IActionHost`
carries consumers only — no body slot); nothing is added to `SendCommandAsync`. The CRC handlers issue through the same router
(`RecordAndDispatch` / `RecordAndDispatchStrip` / `RecordAndDispatchFlightPlan`, each prefixing `AS {tcp}` where the
identity must round-trip), so a CRC-entered command and a typed one are one arm.

#### One routing table

Every entry point — the typed terminal, the CRC handlers, the AI sink, Sim replay, server reconstruction, tape playback,
the bare test engine — goes through this table and nothing else (ADR [0007](adr/0007-one-action-router.md)). *Scope* is
what the router resolves before the arm runs: `Global` resolves nothing (an empty callsign applies), `Callsign` hands the
arm the text, `Aircraft` requires a present aircraft (else the identical "Aircraft 'X' not found" on every run kind),
`Position` resolves the acting position. Every body is a *Sim* body: `IActionHost` has no body slot left, so the room,
the bare host and the replay host differ only in what their consumers do with what a body touched. `Never` means the verb is not written to the action
log and the router ignores it from a record.

| Kind | Verbs | Scope | Body | Recorded |
|---|---|---|---|---|
| `Compound` | every dispatcher-owned verb or chain (`IsAviationCommand`; also an unparseable multi-verb chain or malformed aircraft verb) | Aircraft | Sim: `CommandDispatcher.DispatchCompound` + `ApplyPostDispatch` | Text |
| `Say` | `SAY*` | Aircraft | Sim: the aviation arm | Text |
| `SayAgainUnaddressed` | `AGAINU` | Global | Sim: `ActionArms.SayAgainUnaddressed` | Text |
| `SayStandByUnaddressed` | `STBYU` | Global | Sim: `ActionArms.SayStandByUnaddressed` | Text |
| `ShowQueued` | `SHOWAT` / `SHOWCOND` | Aircraft | Sim: `ConditionalList.ToLines` → `OnQueuedCommandsShown` | Never |
| `FlightPlan` | `FP` / `VP` / `DA` / `REMARKS` | Callsign | Sim: `SimulationEngine.AmendFlightPlan` fresh, recording a `RecordedAmendFlightPlan` that carries the state; from a record only the creator tag (the amendment record replays the plan) | Text |
| `Delete` | `DEL` | Callsign | Sim: `SimulationEngine.DeleteAircraft` | Text |
| `Unassume` | `UNASSUME` | Callsign | Sim: `ActionArms.Unassume` — `SimulationEngine.DeleteAircraft` without the feed suppression a `DEL` records, so the next sync re-spawns the shadow | Text |
| `DeleteQueued` | `DELAT` / `DELCOND` | Aircraft | Sim: `ConditionalList.Delete` | Text |
| `TrackOwnership` | `TRACK`, `DROP`, `HO`, `ACCEPT`, `PO`, `ACK`, `CAACK`, `INHCA`, scratchpads, `TEMPALT`, cruise, leader / J-ring / cone, ASDE-X edits … (`TrackEngine.IsTrackCommand` minus `AS`) | Aircraft | Sim: `TrackEngine.Dispatch` (+ scratchpad rules, `RemoveCoordinationOnRadarAcquisition`, the ghost-drop tails) | Text |
| `GhostTrack` | `GHOST` | Callsign | Sim: `TrackEngine.CreateGhostTrack` | Text |
| `Reposition` | `RPOSLOC` / `RPOSMOVE` | Aircraft | Sim: `TrackEngine.RepositionToLocation` / `RepositionMove` | Text |
| `Strip` | `STRIP*`, `AN`, `SEPM`, `HSC` … (`TrackEngine.IsStripCommand`) | Callsign | Sim: `StripCommandHandler.Handle` (bakes the id a creating verb minted) | Text |
| `Coordination` | `RD`, `RDH`, `RDR`, `RDACK`, `RDDEL`, `RDPOS`, `RDTXT` | Aircraft | Sim: `CoordinationCommandHandler.Handle` | Text |
| `GlobalCoordination` | `RDAUTO` | Position | Sim: `CoordinationCommandHandler.HandleGlobal` | Text |
| `Consolidate` / `Deconsolidate` | `CONS` / `CONS+` / `DECON` | Global | Sim: `SimulationEngine.Consolidate` / `Deconsolidate` | Text |
| `SpawnNow` / `SpawnDelay` | `SPAWN` / `SPAWNDELAY` | Callsign | Sim: `SimulationEngine.SpawnNow` / `SpawnDelay` | Text |
| `SquawkAll` | `SQALL` / `SNALL` / `SSALL` | Global | Sim: `SimulationEngine.SquawkAll` | Text |
| `AcceptAllHandoffs` / `InitiateHandoffAll` | `ACCEPTALL` / `HOALL` | Position | Sim: `TrackEngine.DispatchGlobal` | Text |
| `Note` | `NOTE` | Aircraft | Sim: `aircraft.Note` | Text |
| `Timer` | `TIMER` | Callsign | Sim: `TimerCommandApplier.Apply` | Text |
| `HoldForRelease` / `DisarmHoldForRelease` / `ReleaseDeparture` | `HFR` / `HFROFF` / `REL` | Global | Sim: `HeldReleaseService.Arm` / `Disarm` / `Release` | Text |
| `ActiveRunways` | `ARWY` | Global | Sim: `ActionArms.ActiveRunways` (replaces `SimScenarioState.ActiveRunways` for one airport, or only answers it) | Text |
| `TaxiAll` | `TAXIALL` | Global | Sim: `SimulationEngine.TaxiAll` | Text |
| `Tdls` | `TDLSQ` / `TDLSS` / `TDLSW` / `TDLSDUMP` | Aircraft | Sim: `TdlsCommandHandler.Handle` | Text |
| `TdlsOps` | `TDLSOPS` | Global | Sim: `SimulationEngine.ApplyTdlsOpConfig` | Text |
| `AsdexEnableAllAlerts` | `ASDXALERTS` | Global | Sim: `SimulationEngine.EnableAllAsdexAlerts` | Text |
| `AddAircraft` | `ADD` | Global | Sim: `SimulationEngine.AddAircraft` (derives the spawn; a baked snapshot is the authority) | Text |
| `Cfr` | `CFR` | Aircraft | Sim: `CfrDepartureService.Apply` | Text |
| `SetActivePosition` | bare `AS` | Position | Sim: `SimulationEngine.SelectPosition` | Text |
| `Bookmark` | `BM` | Global | Sim: `BookmarkCommandHandler.Handle` | Never |
| `Flag` | `FLAG` | Global | Sim: `BookmarkCommandHandler.HandleFlag` (the dispatch callsign, when not empty, is the aircraft the flag names) | Never |
| `Transport` | `PAUSE` / `UNPAUSE` / `SIMRATE` | Global | Sim: `TransportCommandHandler.Handle` (`SimulationEngine.Pause` / `Resume` / `SetSimRate`) | Never |
| `MalformedGlobal` | a verb sent without a selection (see below) whose arguments the parser rejects, e.g. `HFROFF` with no airport | Global | Sim: `ActionArms.MalformedGlobal` (answers the parser's reason) | Never |

Two kinds are matched before the family predicates that also contain them: a bare `AS` (a member of the track family, but
it addresses the issuing connection's position, not an aircraft) and `RDAUTO` (a member of the coordination family,
addressed to a position). The CRC entries that write state no verb covers are not rows here — they are derived records
(`RecordedStarsSharedStateChange`, `RecordedClearanceChange`, `RecordedHoldAnnotationChange`, `RecordedEramEntry`,
`RecordedEramCrrGroup`, `RecordedStripRequest`, `RecordedAsdexSafetyLogicChange`), applied by `ActionRouter.ApplyRecorded`
through their Sim applier; see [snapshots-and-replay.md](snapshots-and-replay.md) § RecordedAction.

#### Verbs sent without a selection

`CommandScopes.SendsWithoutSelection(CanonicalCommandType)` (`Yaat.Sim`) names the typed verbs the desktop client sends with an empty callsign whatever is selected: every verb whose recorded kind has `Global` or `Position` scope (read off `RecordedCommandClassifier.ScopeOf`, so the client and the router cannot disagree), plus `GHOST` (its callsign rides in the argument) and `TIMER` (an empty callsign is the room timer).

`FLAG` is Global, so a selected aircraft never attaches to it; only a typed callsign prefix names one. `CFR` and the other aircraft-scoped verbs are not in it.

`AGAINU` (the unaddressed say again) and `STBYU` (the unaddressed stand by) are Global verbs students need not type: `MainViewModel.AsUnaddressedAnswer` rewrites to `AGAINU` a typed `AGAIN CS` (always), a bare `AGAIN` (only with nothing selected) and a whole-line "BLOCKED, SAY AGAIN" (always), and to `STBYU` a bare `STBY` / `STANDBY` with nothing selected, before the global check. Each arm picks its pilots from snapshotted state, so the callsign-free record replays onto the same ones.

The client routes them through `MainViewModel.GlobalCommandHandlerFor`, its one table of handlers; a test holds the table and `SendsWithoutSelection` to the same set. [client-mainviewmodel.md](client-mainviewmodel.md) has the client's step order.

When the single-command parser rejects a body whose first token is such a verb, `RecordedCommandClassifier.Classify` returns `MalformedGlobal` (Global scope, `Parsed` null) instead of the aircraft-scoped `Compound`, so the controller reads the parser's own reason (`HFR requires an airport`) rather than `Aircraft '' not found`. Only a single command qualifies: a body containing a `;` or `,` chain separator stays a `Compound` whatever verb leads it, so a failing chain such as `REL OAK; FH 2X0` still answers `Aircraft '' not found`.

The router records **every** routed command with its verdict (`RecordedCommand.Accepted`); the draws a fresh action
made — the pilot-reaction delay (see [Deferred dispatch](#deferred-dispatch--wait-behind-and-the-command-run-delay)),
the `REL` spawn jitter (`SpawnJitterSeconds`), the aircraft an `ADD` generated (`SpawnedAircraft`), the `CFR` clock
(`IssuedAtUtc`) — are baked onto the record so a replay uses them instead of drawing (see
[snapshots-and-replay.md](snapshots-and-replay.md)).

The connection id also says **who** issued the command: an AI-controller position dispatches under
`AiConnectionId.Format(positionId)` (`"AI:{positionId}"`, `Commands/DispatchOrigin.cs`), and the aviation arm derives
`DispatchOrigin.ControllerAi` from it — the dispatch runs with `IsScenarioScripted: true` and `IsControllerAi: true` (not the student establishing
contact) and `ApplyPostDispatch` skips two-way-comms registration and evaluator scoring. Because the origin is derived
from the recorded connection id, a reconstruction or tape playback (the router's `Apply` under the server's `RoomHost`) replays an AI command exactly as it ran live.

`RecordingPolicy.Never` keeps these kinds out of the action log. They include `PAUSE`/`UNPAUSE`/`SIMRATE` (transport state, not simulation state), `BM` (bookmarks are timeline-global metadata that the rewind paths carry over verbatim, so replaying an add would duplicate every bookmark on each rewind) and `FLAG` (a bookmark, for the same reason).

It also keeps out `SHOWAT`/`SHOWCOND` (a read-only query the host shows the issuing connection alone) and `MalformedGlobal` (a refusal that changes nothing). The router never applies any of them from a record, so the legacy records older recordings carry stay inert.

### 5. CommandDispatcher.DispatchCompound

(`src/Yaat.Sim/Commands/CommandDispatcher.cs`)

`DispatchCompound(aircraft, compound, ctx)` is the entry point for non-track, non-coordination, non-strip commands. `Dispatch(command, aircraft, ctx)` is a wrapper that puts one verb in an unconditional block and calls it.

A lone typed `ASSUME` is answered first (`LiveTrafficAssumer.Assume`). Then a live-traffic shadow (`aircraft.IsShadow`) is **assumed right here before anything else** (`TryAssumeShadow`), and the same compound falls through to the rest of this list, with `{callsign} assumed — ` prefixed onto the one result message — so even a phase-transparent command takes the aircraft rather than bouncing off it. A compound the dispatcher then refuses hands the aircraft back (`LiveTrafficAssumer.Rollback`), so the refusal reads plain.

Two things are refused ahead of that gate: a flight-plan edit or a lone global squawk (`CompoundPolicy.IsScriptedArmCommand`, never dispatched to an aircraft at all; `{command} runs from a typed line or a preset, not as an aircraft command`; a squawk in a chain is refused with the chain wording where `DispatchContext.ScriptedArm` is null) and a chain carrying a verb `CompoundPolicy.FindRefusedInChain` names, such as `ASSUME`/`UNASSUME` (the router's wording). The shadow itself still refuses four cases (`ASSUME {callsign} first — live traffic is not controllable`): a compound whose every command is a `SAY*` query (a read-only question must not take control as a side effect), a scenario-scripted dispatch (`ctx.IsScenarioScripted`: taking a real aircraft is the RPO's decision, never a preset's or an AI controller's), a shadow on the ground, and a compound of nothing but `WAIT` / `WAITD` gates and room-wide squawks, which instructs no aircraft (see [live-traffic.md](live-traffic.md)).

It then checks for a leading `WAIT`/`WAITD`/`BEHIND` and short-circuits to a **deferred dispatch** (see [Deferred dispatch](#deferred-dispatch--wait-behind-and-the-command-run-delay)); otherwise the big moves:

1. **Transparent-block peel.** A `;`-sequenced compound led by an all-transparent block (`SQ; SQNORM; PUSH; …`) peels the head block off, applies it immediately via `ApplyTransparentCompound`, and re-dispatches the remainder fresh — so the phase gate is driven by the first block that actually contains a phase-interactive command, not by a lone squawk that a restrictive phase (AtParkingPhase) would reject (issue #407). Inside a `,` block only a leading `APT` is peeled the same way (`APT OAK, ELB 28L 4, CLAND`), because the entry behind it resolves its runway at the airport the flight plan names when it runs.

   Unlike a `,` block (atomic, gated before anything applies), a sequential head may commit before a later block fails.
2. **Phase gate.** If `aircraft.Phases?.CurrentPhase` exists, route through `DispatchWithPhase`. The phase's `CanAcceptCommand` is consulted (see [phases.md](phases.md)). `Rejected` returns immediately. `ClearsPhase` defers clearing until validation passes.

   A boundary hold standing in front of a running phase is lifted out of the list before everything in this list, and around a queued block's body, so the command is judged against the held phase and the hold goes back only if that phase survived ([phases.md](phases.md#a-boundary-hold-in-front-of-a-running-phase)).

   A TAXI or TAXIAUTO on the landing rollout is answered before the gate: `TryApplyTowerCommand` calls `GroundCommandHandler.TryTaxi` / `TryTaxiAuto`, which hand an aircraft whose current phase is `LandingPhase` to `GroundCommandHandler.RolloutTaxi.cs` (an instructed exit plus a route stored on `PhaseList.TaxiRoute`; [landing-and-runway-exit.md](landing-and-runway-exit.md) § TAXI on the rollout).
3. **Dry-run validation.** Only the **first block** — and only when it is unconditioned — is run on a clone of the aircraft (`DryRunValidate`). If it fails (e.g. unknown fix, illegal intercept), the user gets the error and **state is unchanged**. Later blocks (and anything behind a condition) are validated only when they fire; a fire-time failure discards the rest of that compound's chain and warns — see [command-chaining.md](command-chaining.md#abort-on-fire-time-failure).
4. **Additive vs. supersede.** `IsConditionalIncoming` checks whether the incoming compound's first block carries a precondition (`AT`/`LV`/`ATFN`/`ONHO`/`ONHS`/…; a leading `WAIT`/`BEHIND` with a payload was already siphoned to deferred dispatch, while a bare `WAIT`/`WAITD` is not and reaches step 5). A **conditional** incoming command is purely additive — it skips both queue clearing and the deferral cancel (`CommandDispatcher.CancelDeferralsOnAxes`), appending its triggered block so sibling conditionals and pending WAIT/BEHIND deferrals survive. Only a **fresh immediate** command supersedes.
5. **Dimension-aware queue clearing** (immediate commands only). New blocks declare which dimensions they touch (`Lateral | Vertical | Speed | Ground`). `ClearConflictingBlocks` removes queued blocks whose dimensions overlap; non-conflicting blocks survive. Mixed-dimension blocks may be split via `SplitBlockNonConflicting`.

   A compound that claims no dimension (`None`: a bare `WAIT` or `WAITD`, `SQ 1200; WAIT 30`) instructs nothing, so it supersedes nothing: the queue and the pending deferrals stay, and a bare `WAIT` keeps the current phase unless the phase refuses it. `WARP` declares every dimension and still clears the whole queue; `SPDN RFAS` takes the speed dimension, like `SPDN`.

   A block's pilot readback is final only once the whole block has run: a `TAXI` in a block with a `CROSS` or `RES` that names only crossings its route readback already reads has that readback rebuilt from the route's final state, and the covered commands add no clause (`BlockTaxiReadback` in `CommandDispatcher.cs`, applied by both the queued-block closure and `ApplyTowerDriverSiblings`; [command-handlers.md](command-handlers.md#handler-built-readbacks)).

   When a **deferred dispatch fires** its payload (`ctx.PreserveConditionals`, set by `SimulationEngine.ProcessDeferredDispatches`), clearing runs with `preserveTriggeredBlocks: true`: the firing payload still supersedes conflicting *untriggered* work but keeps every triggered conditional — so a WAIT-deferred taxi clearance executing does not wipe the departure's queued `ONHO`/`AT` airborne instructions.
6. **Apply or enqueue.** Blocks with no trigger apply immediately via `ApplyCommand`. Blocks with a trigger (LV, AT, …) are wrapped in `CommandBlock` and pushed onto `aircraft.CommandQueue`.

> **The conditional list.** `ConditionalList` (`src/Yaat.Sim/Commands/ConditionalList.cs`) enumerates an aircraft's pending precondition-gated work as one unified list — pending `CommandQueue` trigger blocks **plus** `DeferredDispatch`es (WAIT/WAITD/BEHIND, excluding internal reaction-delay timers) — with shared numbering. `Items(aircraft, nowSeconds)` gives each entry as a `PendingCommandItem` (number, reason, command, `FiresAtSeconds`): the reason is what the entry waits on (its condition, the earlier block it follows, `for release`, the phase it follows, `next`), and a running WAIT/WAITD or deferral timer is sent as the scenario second it ends, which stays the same while it counts down.
>
> It backs `SHOWAT`/`SHOWCOND`, the "Pending Cmds" column, the expanded row, the queue badge and the RPO QUEUE card (the server sends `Items` as `pendingItems` through `DtoConverter.ToTrainingDto`; the change-tracker fingerprint holds the items, whose `FiresAtSeconds` does not change while a timer runs, so a parked aircraft is not re-sent each second; the client subtracts its scenario clock in `AircraftModel.RefreshPendingText`), and `DELAT`/`DELCOND`/`DC` deletion (`ConditionalList.Delete`, run by the `DeleteQueued` arm, `ActionArms.DeleteQueued`, on every run kind).
>
> Two intentional simplifications (per aviation review, 7110.65 §4-2-5): additive coexistence assumes conditionals are on independent control axes — same-axis stacking won't auto-resolve to last-wins; and a fresh immediate command clears *all* pending conditionals, where strict amended-clearance rules would only amend the matching axis.

`ApplyCommandCore` (wrapped by `ApplyCommand`) is a thin routing switch over command type → `FlightCommandHandler`, `NavigationCommandHandler`, `ApproachCommandHandler`, `DepartureClearanceHandler`, `GroundCommandHandler`, `PatternCommandHandler`, `FlightPlanCommandHandler`, etc. See `Commands/CanonicalCommandType.cs` for the complete enum and `Commands/CommandRegistry.cs` for each verb's registration.

For what happens *inside* the dispatcher and each handler — the two switch surfaces (`ApplyCommand` vs `TryApplyTowerCommand`), the handler read/write contract, and the per-domain effect cheat-sheet — see [command-handlers.md](command-handlers.md).

**Flight-plan commands (VP / FP / DA / REMARKS) are the router's flight-plan arm, not the dispatcher's.**

`FlightPlanNormalization` (Yaat.Sim) splits `C172/G` into `AircraftType` + `EquipmentSuffix`, canonicalizes departure/destination via `NavigationDatabase.TryResolveAirport` (an unknown identifier passes through), and treats a single-token route as destination-only (`VP C172 5500 MOD` → `Destination=KMOD`, `Departure=null`).

The arm files through `SimulationEngine.AmendFlightPlan`, records the `RecordedAmendFlightPlan` the state travels in, and tags the filing identity as `FlightPlan.CreatedByOwner` (the STARS auto-track acquires the aircraft when it squawks its assigned code).

`DA` is create-only (`DUP NEW ID`).

`VP` and `FP` are the same `CreateFlightPlanCommand` under two spellings — the canonical carries the rules, so `VP` is the VFR filing and `FP` the IFR/OTP one — and the create-or-amend rule keys on **both** sides: a VFR filing over an existing non-VFR plan is refused `DUP NEW ID` (it would silently convert the plan to VFR and drop its cruise altitude), while `FP` amends whatever is on file and is the only typed way to edit an IFR plan wholesale.

An unknown callsign is refused. The canonical text carries the rules (`VP …` for VFR, `FP … OTP/NNN` for VFR-on-top) so it round-trips. On the server, `RoomEngine.RecordAndDispatchFlightPlan` (the CRC STARS entry) first issues a `GHOST` at the click position for an unknown callsign — STARS creates an unsupported data block — and issues a `DROP` for it if the plan is refused; both are recorded actions in their own right.

### 6. CommandQueue & triggers — `CommandQueue.cs`

> **The chaining contract — when a `;` chain advances, per command category, and what happens when a block fails — is written up in [command-chaining.md](command-chaining.md).** Read it before changing anything about block completion, advancement, or fire-time failure handling.

A queued `CommandBlock` carries:

- `BlockTrigger` — `ReachAltitude`, `ReachFix`, `InterceptRadial`, `OnHandoff`, `GiveWay`, `AtGroundEntity`, …
- `Commands` — `TrackedCommand[]` (the actual heading/altitude/speed payloads).
- `Dimensions` — which axes this block touches, for selective clearing.
- `ApplyAction` — closure `(AircraftState, bool firedFromQueue) → CommandResult` that runs when the trigger fires; the bool is false when the dispatch applies the block on the spot and true when `FlightPhysics.ApplyBlock` fires it from the queue, where no one reads the result line.
- `SourceCommandText` — the canonical compound string (snapshot/replay support).
- `TransmissionId` — the transmission that queued the block; its blocks form one chain with its own frontier. `IsPassed` — the queue has advanced past the block. `IsNavigationFollowUp` — the block a `JRADO`/`JRADI`/`JAWY`/`DEPART` dispatch inserted behind itself. All three are snapshotted (`CommandBlockDto`, the last two only when true, no schema bump).
- `GivenInTransmission` — the transmission a delayed instruction was given in, kept when it fires (null without a delay); `GivenTransmissionId` orders instructions by it. Snapshotted.

Each tick, the `UpdateCommandQueue` step of `FlightPhysics.Update` checks each transmission's frontier block (its first block not passed; see [command-chaining.md](command-chaining.md)): an unapplied one's trigger, and when met the closure runs. `ReadyToAdvance` gates lateral changes until they're complete; altitude/speed continue in parallel when paired with lateral work.

While the current block is still running, `ApplyReadyConditionalBlocks` scans the contiguous conditional blocks behind it, within its own transmission, so `AT`, `LV`, `ATFN`, radial/FRD, and handoff triggers can fire without waiting for the current target to complete. Active phases still skip ordinary queue advancement, but run the same triggered-block scan; fix and ground triggers can also fire through `NotifyFixSequenced` and `NotifyGroundEntityReached`.

Exception: while the current phase is a terminal command-waiting phase (`Phase.IsIdleAwaitingCommands` — AtParking, HoldingAfterPushback, HoldingAfterExit, HoldingInPosition, HoldingShort, LinedUpAndWaiting), `AdvanceQueueWhileIdle` also applies untriggered blocks in strict `;` order: the phase never completes on its own, so the queue is the aircraft's only source of progress (issue #407 — `PUSH; SQ; SQNORM; TAXI …` used to strand forever in HoldingAfterPushback).

A block stays queued when the idle phase rejects a non-transparent command and the block holds no phase-clearing command to wait for; a rejected command ahead of the clearing one (`PUSH; FH 270, TAXI B3`) does not hold it, since no wait could make it apply: the block fires when the push ends and its own gate refuses it whole, one warning, as the same line typed now is. The commands after the clearing one apply against the phase it installs, and one whose own apply fails takes the fire-time abort ([command-chaining.md](command-chaining.md#abort-on-fire-time-failure)). The acceptance pre-check (`FlightPhysics.IdlePhaseAcceptsBlock`) judges what the phase gate judges: it skips WAITs and every command `CommandDispatcher.ReachesPhaseGate` says never reaches the gate (unsupported verbs, the transparent family, the report family, `WARP`/`WARPG`), and reads `FOLLOWF` as `FOLLOW` (`CommandDispatcher.PhaseGateType`), so a `WARP` queued behind a pushback applies when the push ends. Untriggered WAITs count down before firing.

### 7. Effect on the aircraft

Handlers don't move aircraft directly — they write to `ControlTargets` (the autopilot panel):

- `FlightCommandHandler.ApplyHeading(cmd, ac)` → `ac.Targets.TargetTrueHeading = cmd.MagneticHeading.ToTrue(ac.Declination)`.
- `FlightCommandHandler.ApplyClimbMaintain` / `ApplyDescendMaintain` → `ac.Targets.TargetAltitude = …`.
- `FlightCommandHandler.ApplyMaintainPresentAltitude` (`PA`) → the same `ApplyClimbMaintain` at the present altitude rounded toward travel.
- `FlightCommandHandler.ApplyDirectTo(cmd, ac, validateDctFixes)` → updates `ac.Targets.NavigationRoute`.

**Navigation route supersession:** When a controller instruction replaces routing context, stale procedure fixes are removed from `NavigationRoute` rather than left appended:

- **EAPP / RWY (arrival)** — `ExtendActiveStarWithRunwayTransition` drops fixes exclusive to other STAR runway transitions before appending the new transition. `SelectRunwayTransitionLegsToAppend` joins the transition at its last fix already on the route and appends only the legs after it, so a fix the aircraft has already flown never comes back; with no transition fix on the route it appends the whole transition only when the route is empty or ends on the STAR's common route. Scenario and `ADD` arrival spawns (`ArrivalRouteResolver.AppendStarRunwayTransition`) use the same join.
- **Deferred CAPP** — a second clearance replaces the approach tail after the STAR connecting fix (not `InsertRange` on top of the old tail).
- **Immediate CAPP / JAPP / JFAC / PTAC** — `ClearExistingPhases` clears `PendingClearance` so an old deferred clearance cannot activate when the route empties; **JFAC** also clears the queued route.
- **DCT on active STAR** — `TryPreserveProcedure` truncates before the fix, then scrubs other-runway-transition fixes when `DestinationRunway` is set.
- **APT (destination change)** — `ClearArrivalProcedureState` clears STAR, pending approach, expected approach, and the live route when the airport changes.

`FlightPhysics.Update` reads `ControlTargets` next tick and turns/climbs/accelerates accordingly. See [tick-loop.md](tick-loop.md).

## Typed command arguments — overloads by declared type

The registry names each argument's type instead of a prose hint (`src/Yaat.Sim/Commands/Arguments/`), with one small validator per type, and arguments bind to record fields by type.

A slot that takes a runway or an altitude is two overloads, resolved the way a compiler resolves them: the token is tried against each viable overload's declared type — `RunwayArgument` is 1–2 digits plus an optional `L`/`C`/`R`, `AltitudeArgument` is 3 or more digits — and there is no combined runway-or-altitude type.

A runway the airport lacks is rejected at dispatch, not at parse. The pattern modifiers use it; the audit of the remaining argument slots is open ([plans/typed-command-arguments.md](plans/typed-command-arguments.md)).

## `DispatchContext` — bundled call-site state

(`src/Yaat.Sim/Commands/DispatchContext.cs`)

Threaded through `DispatchCompound` and every handler. Holds:

| Field | Purpose |
|---|---|
| `GroundLayout` | taxiway graph for ground commands |
| `Rng` | deterministic RNG (snapshotable) |
| `Weather` | wind/visibility for visual detection (RTIS/RFIS) |
| `FindAircraft` | callsign → `AircraftState?` lookup for relative commands |
| `ValidateDctFixes` | strict mode for direct-to off-route fixes |
| `AutoCrossRunwayMode` | which runway crossings to pre-clear (Off / All / InactiveOnly, the last judged against `ActiveRunways`) |
| `SoloTrainingMode`, `SoloRpoCommandsAllowed`, `RpoShowPilotSpeech` | scenario flags |
| `ScriptedArm` | required, nullable: the engine's scripted route (`ApplyScriptedArm`) for a room-wide squawk a chain carries; null in a test harness, where such a chain is refused; the dry run swaps in one that answers success without running the body |
| `IsScenarioScripted` | the dispatch is a scenario preset, the automated tower or an AI controller, never the student establishing contact (see `DispatchOrigin`) |
| `IsControllerAi` | an AI controller issued the dispatch (`IsScenarioScripted` is then true too), so its `CT`/`MON`/`FCA` retunes the pilot where a preset's does not; kept on the queued `CommandBlock` or `DeferredDispatch` |
| `FacilityHint` | the issuing position's facility, else the student position's, which `CT` and `MON` use to resolve a callsign listed under more than one facility and to choose among positions on one frequency (after the student's own); kept on the queued `CommandBlock` or `DeferredDispatch` so it applies when that fires |
| `AtcPositions` | the scenario's resolved positions, empty outside a scenario; a `CT` / `MON` facility word takes the `AutoConnect` ones as online |
| `TerminalEmitter` | broadcasts SAY-class verbs to the terminal log; **null in dry-run / tests**, otherwise SAYs would fire twice |
| `SpeechContextFor` | aircraft → `PilotSpeechContext` for the CT/MON/FCA readbacks a handler builds: the engine's `PilotSpeechContextFor` on its sites, `PilotSpeechContext.Canonical` on non-answering paths and in tests |
| `PreserveConditionals` | true when a deferred dispatch fires its payload (`SimulationEngine.ProcessDeferredDispatches`), and on the context a snapshot restore rebuilds queued-block closures with (`CommandDispatcher.RehydrateRestoredBlock`); makes a fired payload preserve pending triggered conditionals + sibling deferrals instead of superseding them. Every other call site passes false |

Adding a new contextual flag to handlers? Add it to `DispatchContext`, set it at the call sites in `SimulationEngine` / `RoomEngine`, and read from `ctx`. Don't pass it as a parameter — the bundle exists to avoid signature creep.

## Track command bypass — `TrackEngine`

`TRACK`, `DROP`, `HO`, `ACCEPT`, `CANCEL HO`, `POINTOUT`, scratchpad, temp alt, cruise, `AS <tcp> …` — these change ownership and STARS-track metadata, not flight controls, and bypass `CommandDispatcher`.

**One switch, every run kind.** `TrackEngine.Dispatch` (`Yaat.Sim`) is the track table, run by the `ActionRouter`'s
`TrackOwnership` arm (`Simulation/Actions/ActionArms.Track`) for the live room, a Sim replay, a server reconstruction
and the bare test engine alike; its identity guard is `TrackEngine.RequiresIdentity`. `ApplyHandoff` / `ApplyPointOut`
land an unattended target on its attended consolidation owner through the `ConsolidationRedirect` built from the engine's
`Attendance` (typed input, presets, immediate or deferred, and triggered track blocks alike: `SimulationEngine.ConsolidationRedirectFor`) — the recorded input the live room syncs from `PositionRegistry` and every other run kind replays, so a
rewind redirects exactly as live did. The arm
also runs the tails a track verb has beyond the track itself, on every run kind: a `TRACK` applies the facility's
scratchpad rules and voids the aircraft's coordination items (`SimulationEngine.RemoveCoordinationOnRadarAcquisition`), an `INHCA` drops the aircraft's active
conflicts, a `DROP` of a ghost lifts the overlay (`OnGhostOverlayRemoved`) or deletes the phantom (`OnAircraftDeleted`).
`ACCEPTALL` / `HOALL`, `GHOST` and `RPOSLOC` / `RPOSMOVE` are the `GlobalTrack`, `GhostTrack` and `Reposition`
arms over `TrackEngine.DispatchGlobal` / `CreateGhostTrack` / `RepositionToLocation` / `RepositionMove`; `CAACK` is a
table arm like every other verb (`AcknowledgeConflictAlert`, over the conflict-alert set the `TrackDispatchContext`
carries), so a preset, a triggered block and a deferred payload acknowledge exactly as the router's `Track` arm does; `CONS` / `CONS+` / `DECON` are the `Consolidate` / `Deconsolidate` arms over
`SimulationEngine.Consolidate` / `Deconsolidate` (the canonical full form is `CONS+ {receiving} {sending}` — `ConsolidationCanonicalRoundTripTests`; the CRC console's `C{receiving}{sending}[+]` and bare `C` are issued as that text through `RecordAndDispatch`, so a console consolidation is recorded and moves the sender's consolidated block exactly as the typed form does). yaat-server has no track handler of its own — a CRC click is issued as
`AS {tcp} <verb>` text through the same router; its test harness's `TrackCommandSeam` wraps the leaves for tests that act
on a resolved aircraft directly.
Add a track verb once, in `TrackEngine.Dispatch`, and test it in `Yaat.Sim.Tests`.

**One identity, one map (tick-path step 3d-2).** Who a command acts as is resolved once, in Yaat.Sim, on every run kind: `TrackResolver.ResolveIdentity(scenario, selections, connectionId, asOverrideTcp)` — the `AS` override, else an AI connection's own position (`AiConnectionId`, resolved from `scenario.ArtccConfig`), else the position the connection selected with a bare `AS`, else the student.

The selections live in one `PositionSelections` (`Simulation/Actions/`): `SimulationEngine.PositionSelections`, which the server room owns for its lifetime and hands to every engine it creates (`TrainingRoom.PositionSelections`, set in `PopulateRoom`), written by `SimulationEngine.SelectPosition` (live `AS`, Sim replay, server reconstruction, the CRC position sync) and snapshotted in `ServerSnapshotDto.PositionSelections`.

TCP arguments resolve through one chain too — `TrackResolver.ResolveTcpToOwner(scenario, code)`: student TCP → scenario ATC positions → facility TCP → ERAM code (`C44`) → STARS interfacility handoff code (`` `31H ``) → ERAM-to-STARS prefixed code (`Q2B`) → position callsign (`OAK_GND`) or `callsign@tcp` (`NCT_APP@1M`, for a config that uses one callsign on several TCPs) — reading `scenario.ArtccConfig`, so replay resolves every code live does.

A CRC client's position is synced onto its RPO connection as that connection's own recorded `AS`, `RoomEngine.SyncCrcPositionToRpo` choosing the shortest of those forms that resolves back to exactly the position.

**Compound concatenation.** Because these commands are single-command-parsed (not run through `ParseCompound`), a compound that *includes* one — `HO 3G; ACCEPT` — would otherwise swallow the `;`/`,` tail into the first command's argument.

`CompoundPolicy.TrySplitSpecialCompound` (Yaat.Sim) detects this (parse succeeds, ≥2 commands, ≥1 is track/coordination/strip/TDLS, none is in the splitter's bail set — the rejection set plus `DEL`/`APT`, which have chain semantics) and produces the ordered `CompoundUnit`s.

A result of exactly one unit equal to the input is not a split (`WAIT 1 AN 1 ✓` expands to two commands but is one dispatch unit — the aviation arm builds the `WAIT` block and the strip verb queues onto `PendingStripDispatches` when it fires), so the caller stays on the single-command path instead of re-routing the same text forever.

A line the dispatcher would defer behind its leading `WAIT`/`WAITD` (`CommandDispatcher.DefersBehindLeadingWait`) is not split either: `WAIT 180; HO 4U` is one unit, the deferral holds the handoff, and it goes out when the wait ends. Some held payloads keep the split, because the deferral cannot fire them as typed: any TDLS verb (no fire route exists for one), a coordination verb mixed with any other command (the dispatcher has no arm for it), a free-text message (`WAIT 30; RDTXT /1 HOLD, GO`), whose words the dispatcher would parse as commands, and a track verb that needs the issuer's identity (a bare `TRACK`) anywhere but in one unconditional all-track block (`WAIT 30; TRACK; DM 050`), since only the all-track fire route reads the deferral's identity.

A **free-text coordination message** (`CompoundPolicy.IsFreeTextSpecial`: `RDTXT`, and `RDH <list> <text>`) swallows every `;`/`,` after it — `RDTXT /1 HOLD, GO` is one message, not a message plus a `GO`, and wherever the message starts inside a chain (`HO 3G; RDTXT /1 HOLD, GO`, `SP1 ABC, RDTXT /1 HOLD, GO`) the message unit runs to the end of the line.

The bail-set and non-compoundable scans see only the commands ahead of it, so a message word that happens to be a verb (`…, DEL`) is not a chained command.

The scratchpad verbs are deliberately not free text (a STARS scratchpad is 3–4 alphanumerics, so `SP1 ABC, HO 3G` is a chain), nor are `AN` and the half-strip verbs (`AN 1 X; SQVFR` and the `HSA …; AN 3 RV` recording rewrite pin them as chains).

The `ActionRouter` routes each unit in turn through `RouteUnits` (so each records its own `RecordedCommand` and replay stays per-unit), on every run kind; `RoomEngine.SendCommandAsync` issues the whole line once and echoes it once.

One combined `Command` echo + one combined `Response` is emitted, joined with `" ; then "` (across `;` blocks) / `", "` (parallel), matching `CommandDispatcher`. Aviation-only blocks in the compound are kept whole and still flow through the aviation arm → `DispatchCompound`, preserving their triggers.

**Non-compoundable rejection.** A genuinely multi-command compound containing a rejection-set command (PAUSE, spawn, flight-plan ops, room-wide commands — `CompoundPolicy.IsNonCompoundable` in Yaat.Sim, the single predicate shared with the client's pre-send check in `MainViewModel`) is rejected outright with *"{verb} cannot be part of a chained command"* instead of falling through to the single-command router, where the queued unit would no-op at fire time. `SQALL` / `SNALL` / `SSALL` are the exception (`CompoundPolicy.IsChainableGlobal`): `CompoundPolicy.FindRefusedInChain` refuses them only beside a scoped special (a track, coordination, strip or TDLS verb), whose units the router would split apart from the scripted route.

Only a line whose whole-line parse is a genuinely free-text command (`NOTE`/`RMK`/`FLAG`, or a coordination special carrying text) is exempt from the chain walk; a structured verb whose parser accepts any tail (`HO 3G; PAUSE`, `SP1 ABC; PAUSE`, `ACCEPT 3G; PAUSE`) no longer counts as "accepted whole" and is refused like any other chain.

The walk runs over the `NormalizeSeparatorAliases` output — `THEN`→`;`, `AND`→`,`, one alias table in `CommandSchemeParser.SeparatorAliases` — and maps unit offsets back onto the typed line so a free-text tail keeps its spacing (`CompoundPolicy.MapNormalizedToOriginal`; a line it cannot reconcile is logged and routed as a single command), so `HO 3G THEN ACCEPT` splits like `HO 3G; ACCEPT`.

`RDTXT` text is literal to the normalizer; `RDH` text is not (its message is optional, so `RDH 1 THEN SQVFR` stays a chain and an alias word inside a hold message fails loudly on the unknown tail); `DEL` and `DEST`/`APT` are deliberately **not** in the rejection set — they have real chain semantics (`CROSS 28R; DEL`, `AT 5000 APT OAK`).

## Coordination command bypass — `CoordinationCommandHandler` (`Simulation/Coordination/`)

`RD`, `RDH`, `RDR`, `RDACK`, `RDAUTO`, `RDDEL`, `RDPOS`, `RDTXT` — STARS coordination items between TCPs. Channels are loaded from the ARTCC config by `SimulationEngine.InitializeFromArtcc` into `SimScenarioState.CoordinationChannels` (snapshotted). The router's `Coordination` / `GlobalCoordination` arms run the static handler over the engine on every run kind; a new item's id is `{ListId}-{SequenceNumber}`, so a replay or reconstruction holds the same item as live.

`SimulationEngine.TickCoordinationTimers` (post-physics) expires an acknowledged release `SimScenarioState.CoordinationAckExpirySeconds` (180 s) after the ack, flags the departure-expiration warning once `CoordinationExpiryWarningSeconds` (120 s) remain, and reverts a recalled item to Unsent after `CoordinationRecallLingerSeconds` (10 s).

The sender keeps the item with its text, and CRC draws an Unsent item only at its origin TCP (`docs/crc/stars.md` §Recalled), so no per-viewer split is needed; a later `RDH` re-sends it, `RDR` deletes it, and `RD` is refused while it stands. Once the item is sent (any status but Unsent or Recalled), `RDH` is refused too with `RD`'s text (`<callsign> already has a coordination item on list <id>`), typed or from CRC. `RDH` with text on an Unsent item is refused too (`<callsign> already has an unsent item on list <id>: change its text with RDTXT, then send it with RDH`), typed or from CRC (`/ ## TEXT` only creates a held message); plain `RDH` sends it. `RDH` and `RDR` that name a list refuse a position that does not send on it (`TCP <tcp> is not a sender on list <id>`), as the list-less form does. Any STARS acquisition of the departure removes the aircraft's items (`RemoveCoordinationOnRadarAcquisition`): the `TRACK` arm, the deferred autotrack, the `.AUTOTRACK` claim of an airborne departure and the flight-plan creator's autotrack. A departure acquired below the display floor keeps them, marked `AircraftTrack.RemoveCoordinationAtFloor`, until it climbs above the floor and STARS displays it. A handoff accept moves an owned track and removes nothing.

Every mutation sets the engine's coordination dirty flag, drained as `IStateChangeConsumer.OnCoordinationChanged()` — the live room re-pushes the whole `StarsCoordination` topic. A consolidation change (a position activating, deactivating or disconnecting) re-pushes it too, for that room only and right after the consolidation push, because CRC builds a list's items only when a coordination push arrives, judged by the consolidated set it holds then: a position that logs on later gets its lists.

CRC's F13 entries (`CrcClientState.CrcCoordination` in yaat-server `CrcClientState.Stars.cs`) build the verb, fill a list-less sender verb with the sender's single list (`CoordinationCommandHandler.InferSenderListId`), and issue its canonical text through `RoomEngine.RecordAndDispatch`, so every entry is a recorded `AS {tcp} RD…` command a rewind re-applies.

A position answers for the lists of its own TCP and of every TCP consolidated under it (`CoordinationAuthority`: `AnswersFor`, `IsSender`, `IsReceiver`, over the engine's attendance and manual overrides), the one rule the engine's verbs and the F13 entry both judge by, so a list whose receiver consolidated into the active position is that position's to acknowledge.

A bare FLID resolves sender first: a position that is both sender and receiver on a list is shown it as its sender, so an existing item is its to delete, not acknowledge. A receiver's bare FLID with no list is CRC's one-pending shorthand, standing for the single unacknowledged message across every list the position receives on; any other count answers `AMB MSG`, as bare `<F13><ENTER>` does.

`RD` for an aircraft whose recalled item is still inside its linger sends that item again in place, under the same id, never a second entry; only the item's own sender revives it.

The canonical forms round-trip through the parser (`CoordinationCanonicalRoundTripTests`): `RDH {list} {text}` carries the held text, and a list-qualified modify is `RDTXT /{list} {text}` — a leading `/token` is the list, a message never starts with a slash.

## Deferred dispatch — WAIT, BEHIND, and the command-run delay

(`DeferredDispatch` in `src/Yaat.Sim/DeferredDispatch.cs`; ticked by `SimulationEngine.ProcessDeferredDispatches`)

Distinct from the CommandQueue (§6): a queued `CommandBlock` holds *part* of an already-dispatched compound behind a trigger and writes `ControlTargets` when the trigger fires. A `DeferredDispatch` instead holds the **entire un-dispatched compound** and re-runs it through `DispatchCompound` from scratch when its timer/condition expires — phases, queue clearing, and validation all happen fresh at fire time, not at issue time (a command-run delay also gets the issue-time check below). Each aircraft owns a `DeferredDispatches` list (snapshot-serialized). A scenario preset that leads with `AS {tcp}` (`WAIT n AS 2B RD …`) carries the position as `DeferredDispatch.ActingAs`; `FireDeferredDispatch` dispatches the payload acting as it, and the snapshot restores it. A typed line's deferral carries the issuer's identity there the same way (the aviation arm sets `DispatchContext.ActingAs`), and the payloads that read it act as the controller who typed it: one unconditional block of track verbs (`WAIT 30; TRACK`, `WAIT 30; HO 4U, SP1 ABC`) and a sole coordination verb (`WAIT 30; RD POAK`). Track verbs in a mixed payload infer their position from the track instead.

Three things create a deferred dispatch:

1. **`TryDeferLeadingWait`** (inside `DispatchCompound`, before the phase gate) — a leading `WAIT n` (seconds) or `WAITD nm` (flying miles). The WAIT is stripped; the remaining blocks become the payload.
2. **`TryDeferGiveWay`** (inside `DispatchCompound`) — a leading `BEHIND <callsign>` give-way condition. The payload dispatches once the named aircraft has passed.
3. **Command-run delay** — `ReactionDelayPolicy.Decide` + `SimulationEngine.DeferForReaction` (`Simulation/Actions/`), called by the `ActionRouter`'s aviation arm *around* `DispatchCompound` (not inside it), on every run kind.

   The configurable pilot-reaction delay (issue #180): when active, the whole compound is deferred a sampled `[min,max]` seconds, carrying the dispatch's facility hint; the controller gets an immediate "Pilot complying in Ns" acknowledgement and the aircraft acts when the timer expires.

   **Judged at issue.** Before deferring, `ActionArms` calls `CommandDispatcher.JudgeAtIssue` (types in `Commands/IssueJudgement.cs`), which dry-runs the first block on a clone the aircraft's earlier delayed commands have been dispatched on, following the immediate dispatch's routing and context. It returns the refusal, if any, and the axes the undelayed dispatch would supersede. A command the immediate dispatch would refuse (a `CVA`/bare `CAPP` clearing a visual with the field not in sight, and the other dry-run checks) is refused when it is issued with the immediate refusal's result: the Error line, the solo pilot's "unable", no "Pilot complying in Ns", no readback, no deferral and no supersede. The refusal is skipped while an earlier reaction deferral on the aircraft carries `RFIS`, `RFISF`, `RTIS`, `RTISF`, `FOLLOWF`, `CVAF`, a pattern entry, `EAPP` or `APT`, whose effect is not on the aircraft yet; the command is then judged when it fires. A command that is not refused goes through `CommandDispatcher.SupersedeAtIssue` (see the clears-on-supersede invariant below) and is then deferred; `DeferForReaction` only adds the deferral.

   In **solo training mode** that acknowledgement is suppressed (empty `CommandResult` message → no terminal `Response`) so the student can't read off the exact sampled delay — the pilot's read-back is the acknowledgement instead.

**A WAIT *after* a condition is NOT a deferred dispatch.** `TryDeferLeadingWait` only fires when the first block has no precondition.

`<condition> WAIT n <cmd>` (e.g. `AT TTE WAIT 170 DM 110`, or the scenario-preset shape `CFIX TTE 140; AT TTE WAIT 170 DM 110`) instead becomes a single queued `CommandBlock` with the trigger *and* `IsWaitBlock`/`WaitRemainingSeconds`.

`CommandParser.ParseBlock` merges the leading WAIT and its payload into one conditioned block, and `FlightPhysics.ApplyOrCountdownWait` holds the payload until the wait counts down *after* the trigger fires — so `DM 110` runs `n` seconds after the fix, not on it (issue #286).

Blocks sequenced after it with `;` (a trailing `RNS`) are held behind the counting-down wait by `ApplyReadyConditionalBlocks`/`NotifyFixSequenced` so they run once it completes, honoring `;` sequencing even when a perpetual CFIX `Navigation` block keeps the queue pinned at index 0.

`ProcessDeferredDispatches` (a per-tick step) ticks every aircraft's `DeferredDispatches` each 0.25 s sub-tick — decrementing seconds, accumulating distance, or evaluating the give-way condition — and re-dispatches the payload through `DispatchCompound` on expiry. A give-way judged by the path a push or `FOLLOWG` would drive is evaluated only on the first sub-tick of each second ([conflict-and-visual-detection.md](conflict-and-visual-detection.md), Deferred form).

WAIT/BEHIND/distance expiries emit a `[Deferred] … →` terminal line; reaction delays fire silently (the controller already saw the acknowledgement at issue time). A deferral whose fire-time dispatch is refused anyway (state changed during the delay, or the issue-time check was skipped) still emits `[Deferred] could not apply: …`; that backstop stays.

A fired deferral's or queued block's read-back (a contact's, most often) is awaited on its frequency as an immediate command's is, a scenario preset's excepted ([solo-training-pilot-speech.md](solo-training-pilot-speech.md#awaited-readback-after-dispatch)).

**Dispatch order and the pushback hold.** Ready deferrals dispatch in the order their timers expired, with insertion order breaking ties. A countdown keeps running below zero while its command is held, so ascending `RemainingSeconds` is expiry order, and the snapshot carries it across a restore; `PendingCommandText` clamps it to zero for display, and a command still listed with no time left shows `after pushback` under a `PushbackPhase`, else `next`.

The hold: while the aircraft's current phase is a `PushbackPhase`, a scenario-scripted deferral (`DeferredDispatch.IsScenarioScripted`) whose payload would clear that phase is held until the phase ends, and once one is held, every scripted deferral the pushback would reject (`CommandDispatcher.ReachesPhaseGate` and a `Rejected` answer) is held too.

Scripted commands that never reach the gate (`SN`, squawk, strip ops) fire on time, and instructor-typed commands are not held. A newly held command emits "{command} held until pushback completes" on the terminal. Details in [ground/pushback.md](ground/pushback.md).

**Replacing and withdrawing a pending AI push.** A pending AI push is a reaction-delayed, scenario-scripted deferral holding a `PUSH`, `PUSHM` or `PUSHP` (`ActionArms.IsPendingAiPush`).

After a command dispatches successfully, `ActionArms.RemoveSupersededAiPushes` removes the ones that were pending before it: an accepted push from any origin replaces them, and an accepted `HP` from an AI position withdraws them. A refused command, a `STBY` and an RPO's `HP` remove none, and RPO-issued deferrals are never removed.

A withdrawal also returns the satisfied pushback request to standby with the usual follow-up. Both log at debug level: `[AiPush] {Callsign}: pending AI push '{Old}' replaced by '{New}'` and `... withdrawn by HP`. Which pushes AI Ground re-checks is in [plans/controller-ai/04-ground-brain.md](plans/controller-ai/04-ground-brain.md) (Rule 0).

**Non-standard payloads at fire time.** A ready payload that is a *pure track* compound (e.g. `WAIT 5 SP1 …`) is routed through `TryDispatchImmediateTrackPreset` → `TrackEngine.Dispatch` before `DispatchCompound`, mirroring the immediate-preset path (`DispatchSinglePreset`, which also tries `TryDispatchImmediateCoordinationPreset`) — otherwise the transparent-command fast-path would send a track command to `ApplyCommand`'s no-dispatcher-arm default and fail.

**Flight-plan and global verbs in a preset.** A preset (immediate, timed or behind a bare `WAIT` / `WAITD`) that is one unconditional block of `DA`, `FP`, `VP`, `REMARKS`, `SQALL`, `SNALL` or `SSALL` runs through the scripted route (`SimulationEngine.ScriptedArms.cs`: `TryApplyScriptedPreset` from `TryDispatchRoutedPreset`, `TryApplyScriptedArms` from `FireDeferredDispatch`): each command goes through its `ArmTable` row on the bare host with `ArmContext.IsScripted` set, the same arm body a typed line runs, so what it changes reaches a live room through the tick's state-change step. The route records nothing, since a replay dispatches the preset again and a record would apply it twice; a record an arm appends anyway is logged as an error and dropped. An arm that would write strip state inline queues it instead: a preset flight-plan edit sets `AircraftState.PendingDepartureStripReprint`, which `TickStripDispatches` prints (see [flight-strips.md](flight-strips.md)). `PAUSE`, `UNPAUSE`, `SIMRATE`, `SPAWN` and a bare `AS` answer `{command} cannot run from a preset` (`IsRefusedInPreset`), and a block holding one refuses whole, a `WAIT` payload at issue time. A compound of any other shape stays with the dispatcher, which refuses a flight-plan edit at its public entries; a squawk in a chain with other commands runs when its block applies, through `DispatchContext.ScriptedArm` (the engine's `ScriptedArmFor`, set on every engine-built context and acting as the preset's position), and a chain that holds `PAUSE`, `UNPAUSE`, `SIMRATE` or `SPAWN` refuses whole as before.

*Strip* payloads (e.g. `WAIT 2 ANNOTATE 10 ✓`) do reach `DispatchCompound`, but `ApplyCommand` queues them onto `AircraftState.PendingStripDispatches` for the host to apply (strip state is host-owned — see [flight-strips.md](flight-strips.md)) rather than failing. Before these two routes existed, every deferred/preset strip command and every deferred *transparent*-track command failed with `[Deferred] could not apply: …`.

### Command-run delay specifics

- **Scope.** Applies to anything reaching the standard dispatch path: flight/nav/approach/hold/ground plus squawk/ident/say. Track/coordination/strip commands are routed away earlier (see above) and never reach it. *Pure* frequency-change/contact compounds (`ContactCommand` / `FrequencyChangeApprovedCommand` / `AcknowledgePilotContactCommand`) are exempt — AIM 4-2-3 expects a pilot to switch frequency ASAP — while a mixed compound (`FH 270; CON TWR`) is delayed as a whole.

  Commands carrying explicit timing (leading `WAIT`/`WAITD`/`BEHIND`) are not additionally reaction-delayed.

  **Instructor verbs are never delayed:** a compound containing *any* command whose `CommandRegistry` category is `"Sim Control"` (`FHN`/`CMN`/`SPDN`/`WARP`/`WARPG`/`TRATE`, a chained `DEL`/`NODEL`, and the rest of that category — `ASSUME`/`UNASSUME`, `TIMER`, `BM`, `FLAG`, `SPAWN`/`SPAWNDELAY`, `CFR`/`HFR`/`REL`, `ARWY`) dispatches immediately as a whole (`FHN 270; SPD 210` included) — the instructor sets the state, no pilot is in the loop.

  The category is therefore a sim-timing decision, not just a menu grouping: `CommandRunDelayTests.SimControlCategory_MembershipIsPinned` fails when a verb joins or leaves it, so the change is made deliberately. A compound carrying an `UnsupportedCommand` (a mistyped `MLS 99`, `PS abc`) is also dispatched at once so `DispatchCompound` refuses it immediately instead of after a "Pilot complying in Ns" acknowledgement (it has no canonical type, so the check runs before the category lookup).

  `WAIT`/`WAITD` share that category but are timing modifiers, so `ContainsInstructorAction` skips them: a WAIT in the first block (bare or conditioned, `AT TTE WAIT 170 DM 110` included) is already exempt through the explicit-timing rule, and a WAIT later in a chain (`FH 090; AT 4000 WAIT 10 FH 270`) must not turn the whole chain immediate — that compound still takes the reaction delay.
- **Replay determinism.** Live sampling draws from a *dedicated* `SimulationWorld.ReactionDelayRng`, never the shared `World.Rng`, so it can't perturb the RNG sequence driving emergent events (go-arounds, generator spawns).

  The sampled value is baked into `RecordedCommand.ReactionDelaySeconds`; `ReactionDelayPolicy.Decide` returns a baked value unconditionally (the router passes it from the record), so a replay recreates the deferral and never re-samples — re-sampling would draw from a divergent RNG state and break determinism.
- **Report pledges.** A reaction-delayed compound whose first part holds `REPORT REACHING` / `REPORT LEAVING` carries the pilot's issue-time answer for each as a `ReportPledge` (trigger, altitude, `PilotProactive.ReportAltitudeAnswer`, issue altitude) on its `DeferredDispatch` (`PilotProactive.PledgesAtIssue`, snapshot-serialized). When the delay fires, `DispatchContext.ReportPledges` hands them to the first block's `REPORT` handler: the answer read back is final (a wilco arms, any other answer arms nothing), and the arming samples from the issue altitude, so a crossing during the delay is reported on the first report pass after it.
- **Issue order.** `ReactionDelayPolicy.Decide` clamps each new reaction delay so it fires no sooner than any already-pending one, and `ProcessDeferredDispatches` applies ready deferrals in expiry order with insertion order as the tiebreak — so two rapid commands always take effect in the order issued.

### The clears-on-supersede invariant

`DispatchCompound` cancels by axis (`CommandDispatcher.CancelDeferralsOnAxes`, in `CommandDispatcher.Supersede.cs`): a **new** controller command cancels the pending WAIT/BEHIND deferrals whose payload holds an axis it takes now, and a reset (WARP, WARPG, DEL) cancels every one; a pilot-reaction delay is kept so commands issued in a row still fire in order, and a deferred squawk, frequency or other-axis change survives. A deferred **re-dispatch** must *not* cancel its siblings, so `ProcessDeferredDispatches` detaches the surviving (not-yet-ready) deferrals across the dispatch and restores them afterward. Without this, two stacked reaction-delayed (or WAIT) commands would wipe each other when the first fires.

When the pilot-reaction delay stands in for the dispatch, a command cancels at issue exactly what it would cancel with the delay off. `CommandDispatcher.JudgeAtIssue` judges it on a dry-run clone that the earlier delayed commands have been dispatched on and returns the axes superseded; `CommandDispatcher.SupersedeAtIssue` then removes the controller's `WAIT`/`BEHIND` deferrals and the unapplied queue blocks on those axes with one `queue cleared by` warning naming both. A `WAIT` the same command would not cancel undelayed stays. A conditional incoming (`CommandDispatcher.IsConditionalIncoming`) is additive and supersedes nothing, and a re-issued visual clearance supersedes only what its no-op dispatch would.

Older commands still inside their own reaction delay are not cancelled: `SupersedeAtIssue` stamps each with an `Overtake` in `DeferredDispatch.OvertakenBy` (a snapshot of the newer command's axes and name, in issue order). When a stamped deferral fires, its own unapplied blocks and `WAIT`/`BEHIND` deferrals on those axes go, with the same warning. An expected approach (`EAPP`) is still dropped only when the delay ends. With the pilot-reaction delay on, `FHN`, `CMN` and `SPDN` cut the overlapping part of an older command still in its delay (`CommandDispatcher.OvertakeAtOnce` stamps an `Overtake` with `CutsImmediatePart`, and `CommandDispatcher.CutOvertaken` removes the cut commands from the payload before it dispatches, at the fire, in the dry-run clone and in `PendsADryRunPrecondition`), so it no longer undoes them; a plain `FH`, `CM` or `SPD` does the same at its own turn, and drops a lateral block whole. A snapshot restore brings back only what is still pending of a command cut in part (`KeptSourceText` rewrites the stored source text).

## Pitfalls

- **Heading/altitude/speed are NOT track commands.** They take the router's aviation arm → `CommandDispatcher`. Track commands are STARS ownership ops. Easy to confuse because both involve callsigns.
- **Two parsers, one truth.** Client parses for autocomplete; server parses for execution. The server is authoritative — don't trust client-side parse results for behavior.
- **Records include rejects.** The `ActionRouter` records every fresh command it routes, accepted or not, with `RecordedCommand.Accepted` — the live room, the CRC entry points and the Sim entry points alike; a replay that reaches the other verdict logs a `replay-fidelity` warning. Never "fix" replay drift by skipping records.
- **`APT` is an aviation command, recorded as text.** A bare `APT` takes the aviation arm → the dispatcher's `ChangeDestination` arm (`FlightPlanCommandHandler.TryChangeDestination`, which clears the STAR / pending approach / route through `ClearArrivalProcedureState`) on every run kind, and the engine reprints the strip (`ReprintDepartureStripAfterAmendment`); the chained form `AT 5000 APT OAK` was always that arm.

  `ChangeDestination` is phase-transparent, so a parked or holding aircraft's plan can be edited without the phase refusing or clearing. Do not move `APT` to the `FlightPlan` kind: replaying it as an amendment would lose the procedure clear.
- **Dry-run uses a clone — make handlers idempotent on a clone.** Anything `ApplyCommand` does must work on a snapshot copy without affecting the live aircraft. If a handler writes to non-cloned state (a singleton, a sibling aircraft), dry-run will leak.
- **`TerminalEmitter` must be nulled in dry-run.** SAY-class verbs broadcast via `ctx.TerminalEmitter`; if dry-run forgets to null it, SAYs fire twice. See the `project_dispatch_context_terminal_emitter` memory.
- **Phase clearing is post-validation.** `ClearsPhase` does not immediately clear — validation runs first on a clone, then the phase is cleared, then commands apply. This protects against half-applied compound commands.
- **Dimension-aware clearing isn't all-or-nothing.** A new heading command clears queued lateral blocks but leaves a queued altitude block alone. If you find yourself adding `aircraft.CommandQueue.Clear()` to a handler, you're probably bypassing this design.
- **`SimulationWorld.AddAircraft` is replacement-safe.** It drops any same-callsign entry (case-insensitive) before appending and logs a warning. Spawn wins over a pre-existing user-typed VP/DA ghost — don't add per-call-site dedup. A logged replacement is expected when a scenario spawn collides with a ghost; two scenario spawn paths firing for one callsign is a bug.
- **A deferred re-dispatch must not cancel sibling deferrals.** `DispatchCompound` cancels the deferrals on a new command's axes (`CancelDeferralsOnAxes`) to supersede pending WAITs, so `ProcessDeferredDispatches` detaches and restores the survivors around a re-dispatch. If you rework deferred dispatch, keep that — otherwise a firing WAIT or command-run delay silently wipes the others. See [Deferred dispatch](#deferred-dispatch--wait-behind-and-the-command-run-delay).

## File map

One entry per file; paths are relative to `src/Yaat.Sim/`.

```
# Commands/
Commands/CanonicalCommandType.cs    # Enum of every command type
Commands/ParsedCommand.cs           # Discriminated union records; CompoundCommand/ParsedBlock/BlockCondition; includes server-only commands (DEL, PAUSE, ADD, etc.)
Commands/CommandDefinition.cs       # ArgMode enum, CommandDefinition/CommandOverload/CompoundModifier records; command metadata includes solo-pilot unable eligibility
Commands/CommandRegistry.cs         # Single source of truth: CommandDefinition per type (label, category, aliases, overloads, modifiers, pilot-unable eligibility)
Commands/CommandScheme.cs           # CanonicalCommandType → CommandPattern (aliases only); Default() from registry
Commands/CommandSchemeParser.cs     # Parse/ParseCompound (;/, syntax); ExpandSpeedUntil; concatenation fallback; ToCanonical()
Commands/CommandSchemeParser.SendingPicks.cs  # Partial of CommandSchemeParser: where a route-fix alias stands in a line (its part, its piece), and so whether it waits for its part (StaysForItsPart), is a takeoff clearance's (IsInTakeoffClearance) or a condition's fix (IsFixOfACondition); SeparateParts
Commands/CommandSchemeParser.TypedText.cs  # Partial of CommandSchemeParser: KeepTypedNote keeps the case typed in a FLAG note, a BM name, a NOTE and a TIMER message
Commands/RouteFixAliasNames.cs      # RouteFixAlias and the `&rte`, `&rteN`, `&nav`, `&navN` slot names (Parse / IsAlias / IsFlown); every other name is null
Commands/RouteFixAliasText.cs       # TryPickOnSending: the aliases of a line picked on sending (client and ActionRouter), those of a waiting part left standing
Commands/ConditionalList.cs         # Unified conditional list: pending queue trigger blocks + DeferredDispatches (WAIT/WAITD/BEHIND)
                                    # Enumerate/Items/ToLines/Delete — backs SHOWAT/SHOWCOND, the pending-command displays, DELAT/DELCOND/DC; Items gives each entry's reason; excludes reaction-delay deferrals
Commands/PendingCommandItem.cs      # PendingCommandItem(Number, Reason, Command, FiresAtSeconds) — the wire record for one conditional-list entry, shared by server and client; PendingCommandText composes the reason ("in 0:42") and the "[n] reason: command" line at a scenario second
Commands/DispatchContext.cs         # Record: GroundLayout, Rng, Weather, FindAircraft/ListAircraft, ValidateDctFixes, AutoCrossRunwayMode, PreserveConditionals, IsScenarioScripted, ScriptedArm, SpeechContextFor,
                                    # TransmissionId (set by the dispatcher and the block's apply action only: a DVIA's crossing-restriction scoping, and the transmission a speed is stamped with),
                                    # SessionStartUtc (the session clock for pilot speech that names a time of day — SAYEXIT's estimate; never DateTime.UtcNow),
                                    # AsdexSafetyLogicConfigs (required: the room's live Safety Logic configuration per facility, for RunwaySafetyAdvisor's stand-down)
Commands/DispatchOrigin.cs          # DispatchOrigin (Human | ControllerAi) + AiConnectionId ("AI:{positionId}" synthetic connection id; origin derived from it live and on replay)
                                    # Bundled at SimulationEngine/RoomEngine call sites; threaded through all internal helpers
Commands/AirwayBracketing.cs        # Static Find / FindOnAirway / AheadFix: the airway segment a JAWY from a position and heading brackets, read by NavigationCommandHandler and by the client's Join airway flyout
Commands/VfrCommandPolicy.cs        # VfrCommandsForIfr enum (None/EnterFinalOnly/All) + classification of VFR-only commands
                                    # (RequiresVfr pattern set, IsVfrOnlyDeparture CTO modifiers, FOLLOW, CM A/B). The dispatcher
                                    # does NOT gate on flight rules — the desktop client enforces this against the setting (issue #317)
Commands/CommandDescriber.cs        # Static: DescribeCommand, DescribeNatural (the queue and history text, in the readback's words), DescribeInstruction (the same in imperative form, for refusal text), classification helpers
                                    # GetDimension, GetCommandDimension, GetCompoundDimensions for queue clearing; strip family
                                    # commands are phase-transparent (STRIP/STRIPD/SCAN/etc., half-strip, separators, blanks)
                                    # InstallsIndefiniteHoldPhase: HP/VFR-hold/FOLLOW installers → dispatch-time chain warning
Commands/CompoundPolicy.cs          # Shared client+server chained-command policy: IsRadioInstruction (the commands a pilot tuned elsewhere does not hear), IsNonCompoundable rejection set +
                                    # IsChainableGlobal (SQALL/SNALL/SSALL ride a chain) / IsRefusedInChain / FindRefusedInChain ("{verb} cannot be part of a chained command"; a global squawk beside a scoped special too); DEL/DEST excluded (they chain);
                                    # ASSUME/UNASSUME are in the set (a spaced "ASSUME ; H 180" parses as one UnsupportedCommand and slips this
                                    # pre-check, so CommandDispatcher carries its own guard with the same message)
                                    # IsFlightPlanCommand: identifies DA/FP/VP/REMARKS (flight-plan amend commands that bypass dispatch); IsScriptedArmCommand adds SQALL/SNALL/SSALL: the verbs a typed line or a preset runs through
                                    # its router arm body (SimulationEngine.ScriptedArms.cs), which the dispatcher refuses alone and runs in a chain through DispatchContext.ScriptedArm
Commands/TrafficAdvisoryCandidate.cs  # TrafficAdvisoryCandidate (the matcher's per-aircraft input: position, heading, track, type, IsManeuvering, AssignedRunwayId, PatternPosition; From/FromAll build it from AircraftState) + PatternPosition (leg, side, distance) — plain data, so a client with the hub DTO can build one too
Commands/TrafficAdvisoryMatcher.cs  # Public. Shared RTIS/SAFAL target matching over TrafficAdvisoryCandidate: clock + VFR relative-octant/pattern-leg/landmark forms, best-candidate-by-weighted-error + Exact/Imprecise grade
Commands/AltitudeResolver.cs        # The one altitude reading every YAAT command shares: ParseNumber (digits only, 1-3 digits hundreds, 4+ feet), Resolve (a number or AIRPORT+number AGL → feet MSL), FormatFeetToken / FormatHundredsToken (the canonical writers' tokens, which read back as the same feet). ERAM-named fields (QQ, QZ, QR, PRA) keep their own hundreds readers in CommandParser
Commands/CfrWindow.cs               # CFR types: ReleaseWindow, CfrAlertKind, CfrAction/CfrPhase, FAA-fixed −2/+1 window constants (7110.65 §4-3-4.e.5)
Commands/CfrWindowResolver.cs       # Pure HHMM→absolute-UTC window resolver (nearest-instant) + CfrAlertEvaluator (early/late/expired-grounded)
Commands/NodeRefToken.cs            # Parses user-typed `#<id>` node-reference tokens used in TAXI clearances; co-located with the parser since the token format is grammar, not routing
Commands/RouteChainer.cs            # After DCT to on-route fix, appends remaining route fixes
Commands/RampZeroSegmentRoll.cs     # A ramp-confined `TAXI $spot`/`TAXI @gate` whose start node is the destination while the aircraft stands 50 ft or more from it: `Plan` rolls it onto the destination along the destination's own lane when it faces it (straight leg, or along the fillet arc), else routes it inside the ramp from the destination's nearest neighbour, else null (refused). Called by `GroundCommandHandler.ResolveRampConfinedRoute`
Commands/PatternFloorToken.cs       # `PatternFloorToken.TryStrip`: pulls the optional `A025` altitude-floor token (A + 2-4 digits, never the first argument) out of a pattern entry's or CVA's arguments; `TryStripWithBareFloor` (CVA/CVAF) also takes bare 2-4 digits, except after `FOLLOW`
Commands/DepartureCommandParser.cs  # Departure-specific command parsing; ParsePatternModifierArgs shared by MLT/MRT pattern modifiers and CTO option clearances, resolved through Commands/Arguments/CommandArgumentResolver.cs
Commands/ParkedStandDeparture.cs    # ParkedStandDeparture.Of: how an aircraft parked at its stand (AtParkingPhase) leaves it, PushBack, TaxiOut or Either — StandDepartures.StandDepartureOf for a parking stand (the layout's answer, overridden by the airport sidecar), TaxiOut for a helipad. Read by GroundCommandHandler (the RPO note on a live PUSH/PUSHM at a taxi-out stand, and on a live TAXI/TAXIAUTO of a jet or turboprop at a push-back stand) and by yaat-server's DtoConverter (AircraftDto.StandDeparture, which the client menus read to hide push entries).
Commands/PushbackDiscretion.cs      # PushbackDiscretion.AppliesTo: true while the aircraft is still on a parking stand (StandPresence.IsStillOnStand) that the airport sidecar's pushbackAtDiscretionStands marks (AirportSidecarCatalog.IsPushbackAtDiscretion). No command or pilot call asks it.
Commands/TrackEngine.cs             # Pure domain logic for STARS track ops: Track, Drop, Handoff, Accept, Cancel, PointOut, Acknowledge,
                                    # RejectPointout, RetractPointout, Scratchpad1/2, TempAlt, Cruise, PilotReportedAlt,
                                    # InhibitConflictAlert, LeaderDirection, JRing, Cone. All methods mutate AircraftState directly.
                                    # Dispatch(parsed, ac, identity, scenario, redirect): top-level switch routing any track ParsedCommand to
                                    # the right HandleX/ApplyX; ApplyHandoff / ApplyPointOut land an unattended target on its attended consolidation owner
                                    # through the ConsolidationRedirect (null = nobody answers attendance = no redirect) and ApplyHandoff re-points an
                                    # inbound handoff its recipient re-addresses. The ActionRouter's TrackOwnership arm (Simulation/Actions/) runs it on
                                    # every run kind — the live room, a Sim replay, a server reconstruction, the bare test engine (yaat-server has
                                    # no track handler; its test harness's TrackCommandSeam wraps the leaves). DispatchGlobal(cmd, world, scenario, identity): ACCEPTALL / HOALL;
                                    # AcknowledgeConflictAlert(ac, conflicts): CAACK on the engine's conflict-alert set; ApplySharedState(ac, tcpId, dto): a position's
                                    # per-TCP shared display state replaced whole + the dismissed point-out cleared (the RecordedStarsSharedStateChange applier)
Commands/TrackEngine.Ghost.cs       # The STARS display-object bodies: CreateGhostTrack → GhostTrackOutcome (result + the created phantom; a phantom staggered 0.1 nm/ghost off the runway threshold along the
                                    # reciprocal, or an overlay on an existing aircraft that never steals another position's track), RepositionToLocation /
                                    # RepositionMove (park / re-associate an unsupported datablock; ParkedDataBlockId is the "RPOS" wire-id prefix the server's
                                    # broadcast layer uses). The ActionRouter arms call these on every run kind
Commands/EramEntryEngine.cs         # The one body for the ERAM keyboard entries that write per-track ERAM state, applied from a RecordedEramEntry on every run kind:
                                    # TRACK [/OK] (owner guard unless forced; clears the handoff, unfreezes), FREEZE {lat} {lon} (altitude snapshotted at apply),
                                    # QQ / QQ L / QQ [R|L|P]{alt} (interim tiers, hundreds of feet), QR {ddd} (CERA; 000 clears), QS * | */ | /* | /{speed} | {heading} | `{text}
                                    # (the HSF fields in CRC's canonical forms — ParseHsfHeading / ParseHsfSpeed; free text 1–8 alphanumerics; a bare QS {FLID} is not an HSF entry but toggles the acting sector's fourth-line suppression, recorded as LINE4), LF [{label}]
                                    # (CRR membership; bare = clear), VCI {sector} (on-frequency toggle), LEADER {facility} {sector} [D{1-9}] [L{0,1,2,3,5}] (that sector's data-block offset), DWELL {facility} {sector} 1|0 (that sector's dwell lock, absolute), LINE4 {facility} {sector} 1|0 (that sector's fourth-line suppression, absolute),
                                    # HANDOFF {code} [/OK] (sector adapted, then owner only — /OK forces for another sector of the same ARTCC, never a STARS or
                                    # external owner — and a target that already owns the track is refused; then TrackEngine.ApplyHandoff), PO {fromFac}
                                    # {fromSec} {toFac} {toSec}… / POACK / POCLEAR (point-outs; the hub decides who may acknowledge or clear, the Sim refuses
                                    # a repeated or missing point-out), DRI {facility} {sector} [J|T] (that sector's halo; bare = clear), HM / QH {field 21} [{field 310}] (hold annotation, in
                                    # EramEntryEngine.Hold.cs). Apply takes an EramEntryContext (identity, scenario, consolidation redirect).
                                    # A refusal's CommandResult.Message is an EramEntryErrors id, optionally a space then the field in error; success messages
                                    # are free text. The live CRC handler keeps the wire parsing, FLID / scope / FDB validation and feedback and records the
                                    # entry through RoomEngine.ApplyAndRecord
Commands/EramEntryEngine.Hold.cs    # The HM / QH hold rules: field-21/310 parsing (ParseHoldFields validates each location against a NavigationDatabase through
                                    # EramFixResolver.ParseLocation; ParseRecordedHoldFields is the shape-only read replay uses), the merge with the stored AircraftHoldAnnotation,
                                    # the EFC edit, holding instructions and the present-position fix; RefuseHoldEntry is the validation the handler runs first
Commands/EramHoldEntry.cs           # The parsed hold entry: EramHoldEntry, EramHoldData, EramHoldingInstructions, EramHoldDataKind, EramEfcEdit
Commands/EramEntryContext.cs        # What an ERAM entry is applied with: the acting identity, the scenario, and the consolidation redirect a handoff reads
Commands/EramEntryErrors.cs         # Error ids EramEntryEngine answers a refused entry with (id alone, or id + space + the field in error, e.g. `MsgCofieFormat 12.5X`);
                                    # each is an id from docs/eram/error-responses.yaml — yaat-server maps the id back to CRC's error-table text (EramErrors), so
                                    # the Sim carries no display wording. The All list backs yaat-server's EramReferenceConformanceTests, which holds every id
                                    # to the reference.
Commands/EramEntryVerbs.cs          # `EramEntryVerbs`: the ERAM entry verbs yaat-server dispatches (All), read by the server so a verb with no dispatch arm fails loudly and by the Radar so
                                    # an entry with one of them as its first word reads as ERAM; Readouts (QF, LA-LE, UR) and BareReadouts (SM, RK with no operands) only answer and write nothing,
                                    # `IsReadoutEntry` says so for an entry's tokens (they never take control of a tape in playback).
Commands/ConsolidationRedirect.cs   # Where a handoff or point-out addressed to an unattended TCP lands: TryRedirect(target) → the attended position whose
                                    # airspace absorbed it (GetConsolidationOwner over the facility hierarchy + ConsolidationState), null when the target is
                                    # attended or has no other owner. Built per dispatch from the scenario, the engine's ConsolidationState and Attendance
Commands/TrackResolver.cs           # AS-prefix extraction (e.g. "AS 3Y ACCEPT" → "ACCEPT" + "3Y" override); the one TCP→TrackOwner chain (student TCP →
                                    # scenario ATC → facility TCP → ERAM code → STARS interfacility handoff code → ERAM-to-STARS prefix → position callsign or callsign@tcp, reading
                                    # scenario.ArtccConfig); owner→TCP lookup; ResolveIdentity(scenario, selections, connectionId, asOverride) — the one
                                    # identity resolver (AS override → AI connection's position → selection → student); AsPrefixCode(owner) — the code an
                                    # "AS {code}" prefix names an owner by (C{sector} / {subset}{sector} / callsign), so a CRC-issued command round-trips its identity
Commands/RunwaySafetyAdvisor.cs     # Non-blocking 7110.65 3-9-4/3-9-6 occupied-runway advisories (PendingWarnings → amber terminal; never prefixed with the callsign): landing-family clearance
                                    # (pavement test = RunwayOccupancy.IsOnPavement for holding-in-position occupants; live-traffic shadows by
                                    # RunwayOccupancy.Classify geometry; WarnIfTrafficOnFinal = 3-9-4.d shadows within 6 nm on LUAW; WarnIfLandedTrafficBlocksTakeoff = 3-9-6.b arrival not yet clear on CTO;
                                    # WarnIfAnotherHoldingInPosition = 3-9-4.h second LUAW on the same pavement, not safety-logic gated)
                                    # (CLAND/COPT/TG/SG/LA/LAHSO/CLANDF) with traffic holding in position / taxiing to line up on the runway, and the reverse
                                    # (LUAW with a landing-family clearance outstanding — only while that arrival is airborne; touchdown ends 3-9-4.c). WarnIfRunwayOccupiedForTakeoff = 3-9-6.a/b: takeoff clearance
                                    # issued with another aircraft holding in position or a live-traffic shadow on/landing on the runway.
                                    # WarnIfStoppedTrafficOnRunway = 3-10-3.a.1/3-9-6.a third occupant kind (#411): traffic frozen on the pavement by a
                                    # HOLDPOSITION/GIVEWAY hold directive (Ground.IsImmobile + IsOnPavement, e.g. a stopped runway crossing); moving crossings stay silent. A GIVEWAY still pending on an arrival's landing rollout or exit (AircraftState.HasGiveWayPendingOnLandingRunway) never stops it, so that arrival counts as landed traffic (WarnIfLandedTrafficBlocksTakeoff), not stopped traffic.
                                    # Suppressed only when AsdexSafetyLogicSeed.OccupiedRunwayAlertingIsLive: the airport's facility (ArtccConfigResolver.FindAirportFacility)
                                    # has an ASDE-X config with runway configurations and the room's live DispatchContext.AsdexSafetyLogicConfigs entry is on one of them
                                    # (CRC Safety Logic covers the incursion there); LIMITED or no live entry still warns
Commands/FlightPlanNormalization.cs # Flight-plan input normalization shared by the typed FP/VP/DA verbs (the router's flight-plan arm) and the CRC editor: type/suffix split
                                    # (default suffix A), FAA→ICAO airport canonicalization (unknown identifiers pass through; the amend variant keeps the clear sentinel),
                                    # route split (single token = destination), FromCreateCommand / FromCreateAbbreviatedCommand → the FlightPlanAmendment a typed verb files
Commands/FlightPlanEcho.cs          # The two-line filed-plan readout (callsign type/equipment beacon; departure destination altitude or NO ROUTE) STARS shows and the
                                    # terminal repeats; HasRoute(command) for the second line. A pure function of the aircraft, rebuilt by the CRC readout after the arm ran

# Commands/Arguments/ — typed positional command arguments (docs/plans/typed-command-arguments.md)
Commands/Arguments/CommandArgumentType.cs      # Enum of migrated argument slot types (Runway, Altitude); grows as more slots move onto typed arguments (docs/plans/typed-command-arguments.md). Every member needs a validator in CommandArgumentResolver; where two types compete at one overload position the resolver's precedence decides (Runway before Altitude)
Commands/Arguments/RunwayArgument.cs           # Shape validator: 1-2 digits with an optional L/C/R suffix, normalized through RunwayIdentifier.NormalizeDesignator (shape only — whether the airport has the runway is a dispatch-time check)
Commands/Arguments/AltitudeArgument.cs         # Shape validator: everything AltitudeResolver reads (1-3 digit hundreds, 4+ digit feet, AGL form). Overlaps RunwayArgument on 2-digit tokens by design — the resolver's precedence, not the validator, makes a 1-2 digit token a runway where both types are candidates
Commands/Arguments/CommandArgumentResolver.cs  # Resolves a token list against a command's overload shapes like compiler overload resolution: each token is tried against the types the still-viable shapes declare at that position, in precedence order, narrowing the viable set; one survivor binds (CommandArgumentValue(Type, Token, Value) + ValueOf<T>/TokenOf), none is a failure naming what was expected. An altitude-only position takes the full altitude grammar, so MLT 15 15 is runway 15 at 1,500 ft

# Simulation/Actions/ — the action router: a controller action is routed once, in Yaat.Sim (ADR 0007; § one routing table)
ActionRouter.cs                # SimulationEngine.Actions. Issue(ActionInput, host) for a fresh command, Apply(RecordedCommand, host) for a recorded one,
                               # ApplyRecorded(RecordedAction, host) for any recorded action (spawn / live-traffic / amendment — reprints the departure strip
                               # under its baked StripId, then drains what that touched into the host — / weather / setting / generators /
                               # the derived state records — shared state, clearance, hold annotation via their Sim appliers, an ERAM entry via EramEntryEngine
                               # with the identity code resolved, a CRR group / safety-logic push via their engine bodies, a strip request via
                               # StripRequests.PrintRequestedStrip — a refusal is a replay-fidelity warning; ApplyStateRecord drains the strip/TDLS mutations
                               # into the host after its own body, same as Finish does for a routed command), IssueDerived(record, host)
                               # for a derived record produced now (same body, appended to the log only when it applied — the server's ApplyAndRecord).
                               # Stages: strip the AS prefix → refuse a chain with a non-compoundable verb → split a scoped-special compound into units
                               # → classify → resolve scope (Aircraft: FindAircraft or the identical "Aircraft 'X' not found") and identity → run the
                               # ArmTable row → record (fresh: through RecordAction, accepted or not) or compare verdicts (recorded: the replay-fidelity
                               # warning when Accepted disagrees) → drain what the strip/TDLS/coordination mutations touched into the host (DrainStateChangesInto,
                               # IStateChangeConsumer.OnStripsChanged/OnTdlsChanged/OnCoordinationChanged) before the result returns. LastTrace is the parity test's observable. Overloads without a host use the bare host.
                               # WouldRecord(command) answers the policy question — whether the arm routing that text fresh would record it — without running
                               # it: the mirror of the stages above (AS prefix, the two chain refusals, the scoped-special split, the ArmTable row's
                               # RecordingPolicy), changed with them. Policy, not outcome: a replay-profile engine appends nothing whatever it answers.
                               # It is what the server gates its implicit take-control on, so pressing play on a rewound timeline replays the tape instead of
                               # truncating it (RoomEngine.IssueLive); the client asks it before prompting.
ArmTable.cs (in ActionArm.cs)  # ActionArm (kind, scope, RecordingPolicy, Run) + ArmTable.For(kind) — one row per
                               # RecordedCommandKind, scope asserted equal to the classifier's at construction; RecordingPolicy.Never = ShowQueued + Bookmark + Flag + Transport + MalformedGlobal;
                               # ArmContext is what a body sees (engine, host, input, remainder, parsed, resolved aircraft/identity) and writes its draws
                               # (ReactionDelaySeconds, SpawnJitterSeconds, SpawnedAircraft, IssuedAtUtc, StripId — the id a creating strip verb minted) into,
                               # so the router bakes them onto the record
ActionArms.cs                  # The Sim bodies: Aviation (ParseCompound → TryRefuseNotOnFrequency, a student radio instruction to a pilot tuned elsewhere is not heard → ReactionDelayPolicy → defer or DispatchCompound → ApplyPostDispatch; a landing clearance
                               # caches the ground layout, a successful APT reprints the departure strip (ReprintDepartureStripAfterAmendment) and bakes the
                               # id onto the record), ShowQueued (ConditionalList lines to
                               # OnQueuedCommandsShown, never recorded), FlightPlan (FP/VP/DA/RMK: FlightPlanNormalization → SimulationEngine.AmendFlightPlan →
                               # ReprintDepartureStripAfterAmendment (its id baked onto RecordedAmendFlightPlan.StripId, so a replay reprints under it instead
                               # of minting a second copy) + the filing identity as FlightPlan.CreatedByOwner; DA is create-only (DUP NEW ID) and a VFR filing (VP)
                               # over an existing IFR/OTP plan is DUP NEW ID, never converted — FP, the IFR/OTP spelling, amends anything; from a record only
                               # the creator tag is applied — the amendment recorded beside it carries the plan), Delete (a shadow → SimulationEngine.HideLiveTraffic),
                               # Unassume (UNASSUME: an AssumedFromLiveTraffic aircraft leaves as DEL does, minus the suppression and the removal record, so the
                               # next ShadowTrafficSync re-spawns the shadow), DeleteQueued, Note, SpawnNow/SpawnDelay, SetActivePosition (OnPositionSelected with the typed code), Track
                               # (TrackEngine.Dispatch; CAACK to TrackEngine.AcknowledgeConflictAlert; the tails on every run kind — TRACK applies the facility's
                               # scratchpad rules + RemoveCoordinationOnRadarAcquisition, INHCA drops the aircraft's active conflicts, ASDE-X TERM and a recorded CRC terminate → OnAsdexTrackTerminated / OnSaidTrackTerminated, a ghost's
                               # DROP lifts the overlay (OnGhostOverlayRemoved) or removes the phantom (OnAircraftDeleted)), GlobalTrack (ACCEPTALL/HOALL via
                               # TrackEngine.DispatchGlobal), GhostTrack (a created phantom is handed to OnAircraftSpawned), Reposition, SquawkAll, HFR/HFROFF/REL (baked jitter else ReleaseJitterRng), Cfr (baked clock else now),
                               # ActiveRunways (ARWY: replaces, clears or shows the named or primary airport's SimScenarioState.ActiveRunways; a refusal
                               # changes nothing), Timer, TaxiAll, AddAircraft (SimulationEngine.AddAircraft; bakes the spawned aircraft onto a fresh record),
                               # Consolidate/Deconsolidate (SimulationEngine.Consolidate / Deconsolidate; OnConsolidationChanged),
                               # Coordination/GlobalCoordination (CoordinationCommandHandler.Handle / HandleGlobal over the engine — Sim arms)
IActionHost.cs                 # The action-path view of a host, part of ISimulationHost and IStateChangeConsumer: no Apply* slot is left — every
                               # recorded state change has an engine body — only the consumers a Sim arm or applier notifies (OnAircraftSpawned, OnAircraftDeleted(callsign, lastState),
                               # OnPositionSelected(conn, owner, tcpCode), OnGhostOverlayRemoved, OnAsdexTrackTerminated, OnStripsChanged(StripChangeSet) /
                               # OnTdlsChanged(TdlsChangeSet) / OnCoordinationChanged() (IStateChangeConsumer, shared with IHostConsumers — the router drains all three after every routed
                               # action; strips, TDLS and coordination themselves crossed whole into Yaat.Sim, so this is only
                               # the broadcast the host still owes), OnTimersChanged, OnConsolidationChanged, OnHeldDeparturesChanged, OnActiveRunwaysChanged (an ARWY set or clear), OnAsdexSafetyLogicConfigsChanged(facilityIds) (the one channel a changed ASDE-X configuration reaches the displays through), OnWeatherChanged,
                               # OnQueuedCommandsShown). No defaults: a new consumer fails the build in every host until each has answered. BareHost + ReplayHost
                               # discard them; yaat-server's RoomHost answers with the room's broadcasts and gives a fresh action the room's tails (spawn hooks and
                               # broadcasts, display config, CRC broadcasts) that a replaying room skips
ActionInput.cs                 # ActionInput (callsign, command, connection id, initials, Baked; init-only IssuedByStudent, the host's issue-time verdict) + BakedDraws (reaction delay, spawn jitter, spawned aircraft,
                               # issued-at clock, strip id, issued-by-student) — the values a live run drew or decided, read back from the record so no other run draws or decides them
ActionOutcome.cs               # ActionOutcome (result, the record produced, trace) + ActionTrace (kind, scope)
ActionRefusals.cs              # HostOnly (no arm in the track table for the verb) / NoScenario / AircraftNotFound — the results for an action no body on this run can apply
ReactionDelayPolicy.cs         # Decide(scenario, world, aircraft, compound, baked): baked wins; else null when no range is active, the compound carries
                               # an unsupported verb (refused at once by DispatchCompound rather than delayed), explicit leading timing
                               # (WAIT/WAITD/BEHIND), is purely comm (CON/MON/FCA/ACK/AGAIN), or contains any "Sim Control" instructor verb
                               # (FHN/CMN/SPDN/WARP/WARPG/TRATE/DEL — WAIT/WAITD skipped); else sample ReactionDelayRng and clamp to the latest
                               # pending reaction deferral so issue order is preserved
ActionScope.cs                 # Global / Callsign / Aircraft / Position — what the action router resolves before an arm runs (a property of the RecordedCommandKind)
PositionSelections.cs          # connection id → the TrackOwner a bare AS selected; one lock-guarded map per engine (the server room owns one instance for
                               # its lifetime and hands it to every engine it creates); Snapshot()/Restore() back ServerSnapshotDto.PositionSelections
```
