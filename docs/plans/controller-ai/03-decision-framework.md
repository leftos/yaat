# 03 — Decision-Policy Framework

Part of [Controller AI + Soak Harness](README.md). Covers how per-position rules are organized,
determinism, pacing, and rejection/anomaly handling. The concrete rule sets live in
[04](04-ground-brain.md) and [05](05-tower-brain.md).

## Organization: priority-ordered guarded rules + per-aircraft intent memo

Each brain = an ordered rule list evaluated over its jurisdiction set, plus an `AiAircraftMemo` per
(position, callsign):

```csharp
interface IDecisionRule
{
    int Priority { get; }                  // fixed; safety first
    bool Applies(AircraftState ac, AiAircraftMemo memo, AiTickContext ctx);
    void Act(AircraftState ac, AiAircraftMemo memo, AiTickContext ctx);  // emits via Sink, updates memo
}
```

- Rules are ordered by fixed priority: **safety rules first** (go-around, cancel takeoff clearance)
  — these run every tick unconditionally, even for aircraft marked stuck. Routine rules (answer
  requests, clearances, handoffs, CTs) run below, subject to pacing.
- The memo carries a small intent state machine per role (Ground:
  `AwaitingTaxiRequest → TaxiIssued → AtHoldShort → HandedToLocal → …`), last command + when, retry
  count, in-flight flag. States are chosen so each is re-derivable from world state
  ([01](01-architecture.md) — the `Reset()` contract).

Why this hybrid over the pure alternatives: pure guarded rules re-derive intent every tick (fragile
pacing, re-issue storms); pure FSMs duplicate the world model the phases already are. The memo FSM
tracks only *what I last said and what I'm waiting for*; the guards read the world.

## Determinism

- **Stable iteration:** the snapshot is sorted `StringComparer.Ordinal` by callsign before rule
  evaluation; brains tick in the fixed order of [01](01-architecture.md) (Ground → Local → Approach
  → Center, ordinal PositionId within role).
- **No random stream:** every draw is a pure function of what it is for, so AI variability never perturbs
  pilot/physics RNG draws and there is no stream to snapshot. The gap after a transmission comes from
  `ControllerAiConfig.Seed`, the position id and the position's transmission count (`Pacing.GapSeconds`);
  `Reset()` restarts the count.
- **Stateless think time:** per-aircraft think-time jitter is an FNV-1a draw on the callsign and the rule
  (`Pacing.ThinkSeconds`).
- **Determinism regression test (CA0 acceptance, permanent):** same scenario + seed twice →
  byte-identical action logs.

## Pacing (a frequency is serial)

`AiPacing` per position:

- Minimum inter-transmission gap (default ~5 s, jittered ±2 s).
- Per-decision think time: 2–8 s from event observation to transmission; for an answer to a pilot request, from when the request's call was heard.
- At most **one transmission per position per tick**.

Result: no every-tick spam, realistic cadence, bounded per-tick work.

## Rejection and anomaly handling

`AiCommandOutcome` failures become `AiAnomaly` records in an `AiAnomalyLog` on scenario state:

| Kind | Meaning |
|---|---|
| `CommandRejected` | dispatcher/phase rejected an AI command the brain believed valid, or the sink refused it as not something a student could say |
| `StuckAircraft` | immobile in jurisdiction beyond threshold |
| `DepartureQueueStalled` | a departure queue's front standing at the departure bar beyond threshold with aircraft behind it; one for the queue |
| `LongWait` | a taxi request AI Ground has heard still without a taxi long after its first ask |
| `UnansweredPilotRequest` | open pilot request past the follow-up horizon while AI-staffed, or a taxi request AI Ground holds in a circle of waits it cannot break, or has no route in words for |
| `HandoffUnaccepted` | HO pending past the patience watchdog |
| `ConflictAlertInAiJurisdiction` | CA pair involving AI-controlled traffic |
| `CoordinationTimeout` | bus request unanswered |
| `ForgottenHold` | an aircraft still at a hold short of a free stretch whose hold AI Ground does not know as its own |
| `KnowledgeConflict` | facility knowledge names runways that violate the tailwind limits |
| `PushbackHeld` | a parked aircraft's pushback request AI Ground keeps answering with standby |
| `RuleFailed` | a rule threw; the tick's commands are dropped, and the brains and the coordination bus cleared (the runway choice stays) |
| `CommandAbandoned` | AI Ground or AI Local gave an aircraft up after repeated refusals; open until it leaves the jurisdiction, is forgotten, or is at a parking stand with no pushback or taxi request open and no command waiting out its delay |

- **Bounded retry:** a rule may retry a rejected command at most **2** times with pacing backoff;
  then the controller gives the aircraft up (`GaveUp`; safety rules still apply) and instructs it no more: `GivenUpRule` opens `CommandAbandoned`, and
  Ground answers its pilot's taxi or pushback request with `STBY`, once per asking. A standby carried out does not reset the count of refusals. An unexpected
  rejection is *the product* for the soak harness — retrying forever would mask bugs.
- Hosts drain the log: the soak harness turns entries into findings
  ([08](08-detectors-and-findings.md)); live rooms show each as a warning terminal line with initials AI and a timeline bookmark ([controller-ai.md](../../controller-ai.md), Problems the AI notices).
- **Decision log:** every issued command carries an `AiIntent` tag (position, triggering rule,
  rationale) recorded alongside the outcome (a live room shows it as the command's **Why line**) — the triage flow uses it to attribute
  separation findings (AI misjudgment vs sim bug).

## House-rule obligations

- Every decision rule is TDD'd (failing test first, real navdata via
  `TestVnasData.EnsureInitialized()`, real airport layouts).
- Every rule set gets `aviation-sim-expert` review before implementation and re-review after.
- **A suppressed alert is acknowledged, not resolved** (7110.65 §5-13-1c.2). A brain that reads `AiTickContext.EramConflicts` or the STARS conflict set never re-alerts on a suppressed alert (ERAM `CO`, STARS `CASUP`) and still separates the pair.

## CA0 observer thresholds (2026-09-01)

| Rule | Opens when | Closes when |
|---|---|---|
| `StuckAircraftRule` | a movement phase (taxi, pushback, crossing, clear-runway, runway exit, follow, air-taxi, line-up, takeoff) shows < 50 ft net displacement from its last progress anchor for 180 s — 600 s while the ground-conflict detector has it yielding (`Ground.SpeedLimit` set: a departure queue is sequencing, 7110.65 §3-8-1). A controller-ordered stop (`Ground.Hold`, or a hold for release while in `HoldingShortPhase`) never counts, nor does an aircraft queued for departure (its queue is judged as one, below) | the aircraft moves ≥ 50 ft, enters a non-movement phase, is ordered to hold, joins a departure queue, or leaves |
| `StuckAircraftRule` (departure queue) | the front of an airport and runway end's queue, the aircraft longest at a departure bar, has stood there 180 s (600 s if it yielded in that time), counted from no earlier than its release, with at least one behind to open. Watched by the airport's AI Local, else its AI Ground; never while a person works the tower (who paces the queue), nor for a front held for release (AIM 5-2-7) | that front moves on, or a person takes the tower |
| `UnansweredPilotRequestRule` | a request this role answers (taxi → Ground; takeoff/landing → Local; approach/airspace entry → radar) is still open after the controller has heard its call and the pilot has then had to ask again (`LastRequestedAtSeconds > ControllerHeardAtSeconds`; the pilot's own clock — `NormalFollowUpDelaySeconds` 120 s, re-based to 90 s by a STANDBY — so an acknowledged wait never counts). A takeoff request is never overdue while the departure is held for release (AIM 5-2-7). A taxi request held in a circle of waits, or with no route in words (`TaxiChooser`), is flagged at once, acknowledged or not | the request is answered or dropped |
| `LongWaitRule` | (Ground) a heard taxi request is still without a taxi 300 s after its first ask for a landed arrival off its stand, 600 s for any other aircraft, whatever was answered and whatever the phase (P/CG STAND BY included). A request garbled every time so far does not count; pushback requests are the pushback rule's | the request is answered or dropped, or the aircraft leaves |
| `HandoffUnacceptedRule` | (radar roles) a handoff to or from the position is pending longer than its auto-accept delay + 60 s (the room's `AutoAcceptDelay` when the student is at either end, else `MinimumAutoAcceptSeconds`, 5 s; a house threshold — §2-1-17.a is qualitative); never for an aircraft on the ground or a live-feed-owned track; a handoff auto-accept withholds (below field + 1,500 ft or coasting) is skipped unless the receiver is CRC-attended (directly or by consolidation) or the student's position | accepted, recalled, or the aircraft leaves |
| `ConflictAlertInAiJurisdictionRule` | a terminal conflict alert names an aircraft in the position's jurisdiction (one episode per AI position involved) | the engine clears the alert or a controller acknowledges it |
| `CommandRejected` (service) | the dispatcher rejects an AI command, at once or when its reaction delay ends, or the sink refuses it | point event |

## CA1 notes (2026-09-01)

- **Pacing is constants, not config** (`AiPacing`): `MinGapSeconds` 5 jittered ± 2 s by an addressed draw, `ThinkMinSeconds`/`ThinkMaxSeconds`
  2–8 s from `Pacing.ThinkSeconds` (stateless), and `IssuedThisTick` — one transmission per position
  per tick. `AiRuleScope.TryIssue` is the emission path for a rule outside the core, over the position's `Desk`: it starts the aircraft's think-time clock for the rule (`AiAircraftMemo.
  Observe`), and once the think time and the gap have elapsed issues the request and marks it in flight. An answer to a pilot request goes through `TryAnswer`, which runs the think time from when the request's call was heard and never issues on the tick the rule first notices it.
- **Memo FSM** (`AiAircraftMemo`): `GroundIntent` {None, PushIssued, TaxiIssued, CrossingRequested, CrossingIssued, HandedToLocal, TaxiInIssued}
  (`HandedToLocal` is not stored: it is read from the core's standing instruction, and setting another intent lets the transfer be made again),
  `InFlight` + `IssuedAtSeconds` + `EffectDeadlineSeconds` (reaction delay + 15 s; a command with no outcome by then counts as
  rejected; an accepted one has no deadline), `Rejections` / `NextAttemptAtSeconds` (backoff 10 s × rejections) / `GaveUp` (after `MaxRetries` = 2 retries), the
  think-time observation, and the crossing bookkeeping. `AircraftMemos.SettleOutcomes` (shared by the Ground and Local brains) reports the host's outcomes to the desk by instruction
  number before any rule runs. Every intent re-derives from world state after `Reset()`; the accepted cost is timing (a duplicate `CT`).
- **`CoordinationTimeout`** joins the anomaly kinds: Ground asked a staffed Local for a crossing (one terminal line per bar) and the request
  still has no approval and the bar is uncleared 120 s later; closes when the crossing is cleared or the aircraft leaves.
- **Stuck watchdog refinement:** the yield state is sticky for the stall (`AiAircraftMemo.YieldedDuringStall`) — the ground-conflict
  detector lifts its limit a moment before the aircraft rolls, and a five-minute queue wait must not read as a 180 s non-yield stall.
