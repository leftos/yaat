# 13 — Plan layer: scan, plan, act, monitor

Part of [Controller AI + Soak Harness](README.md). Replaces the isolated per-aircraft decision model of [03](03-decision-framework.md) for sequencing work: a position keeps one plan for all its traffic, executes it step by step, and keeps scanning so it can re-plan as the plan plays out or conditions change. Reflexes and guards stay outside the plan.

## Why

Priority-ordered rules that each judge one aircraft (03) make isolated decisions. ATC does not work that way: sequencing arrivals means choosing an order, how to achieve it, and where to make departure gaps, more of them as the departure queue grows. Isolated decisions lead to gridlock and conflicts (CA1's opposite-flow gridlock on taxiway W is the seen case).

The plan avoids conflicts by ATC means only: a sim defect (a detector or phase deadlock) is never worked around by the planner and still surfaces as a soak finding.

## Three tiers

- **Reflexes act.** Go-around for safety, cancel takeoff clearance (before the roll with a stated reason; after the roll only for safety, 7110.65 §3-9-11), the safety alert (§2-1-6), traffic advisories (§2-1-21), wrong-surface alignment (§3-10-5) and the line-up-and-wait watchdog (about 90 s, §3-9-4 NOTE).

  They run first each tick on their own path: no think time beyond a fixed reaction of 1 s or less, no transmission gap, and they may break into the radio exchange lock ([11](11-radio-model.md)). A reflex sent in a tick ends the executor's turn for that tick and marks the plan dirty. When a reflex fires it names any plan step whose assumption was broken at that moment.
- **Guards veto.** At the moment of issue, against the live world: the takeoff, landing and line-up-and-wait gates of [14](14-tower-gates.md) and the runway crossing gate.

  The planner's predicted gaps use the same separation predicates as the guards, including anticipated separation (§3-9-5 takeoff, "reasonable assurance it will exist when the aircraft starts takeoff roll"; §3-10-6.a landing, "will exist when the aircraft crosses the landing threshold"; none while a line-up-and-wait operation is running, §3-10-6.b). A veto that lasts past a step's latest time is a deviation and repairs the plan.
- **The plan sequences.** Everything below.

## The loop (per AI position)

1. **Picture.** Rebuilt from world state when the plan is dirty or on a scan: arrival times at the threshold (with the slowdown on final and the wind; the existing helpers, never physics on cloned aircraft), their spacing, the departure queue in its physical order at the hold short and its IFR run-down order, each departure's readiness and release status and window, the runway occupancy timeline (arrival roll-outs and crossings included), ground flows and predicted conflicts.

   It reads every aircraft bound for Local's airports within a time horizon, not only those in jurisdiction, so arrivals still with Approach are planned for; the executor acts only on aircraft in jurisdiction.
2. **Plan (`RunwaySchedule` for Local).** Per runway, with dependencies between runways: the arrival order, the slots (departures, crossings, arrival roll-outs), the levers that make the gaps, and missed-approach path protection (no departure released into the path a go-around would fly, on the same runway or a corridor runway).

   Each step records its trigger (a live check with a latest time), the assumptions it depends on with their tolerances, and its opening and closing steps (an extension owns its base turn).
3. **Act.** The executor runs every tick: it checks each due step's trigger and the cheap assumption checks, and issues through the guards. A timed step is issued at its cut-off minus the transmission, readback and pilot reaction, so it lands at the gap. Think time is applied once, when a step is planned or repaired, and the transmission gap counts from the end of the readback.

   The frequency queue is ordered by §2-1-2 (separation and safety first), then launch, load, cross, clear. Each issued step records when it was due, when it was sent and why it waited.
4. **Monitor.** A deviation past tolerance (spacing closing, a slow roll, a go-around, non-compliance, a new arrival or departure, a lasting guard veto, an aircraft the brain gave up on) marks the plan dirty. Tolerances are enter/exit pairs.

Planning runs only on a scan or a trigger, at most once per position per tick; the executor and monitor run every tick.

## Planner

**Hybrid.** Hand-written strategies propose candidate plans; a cost function chooses. Strategies are named as controller technique (first-come-first-served, SOP ordering, gap patterns), because their names are the first half of every explanation.

- **Hard constraints, not costs:** §2-1-4 operational priority (distress, MEDEVAC, AIR EVAC and HOSP on request, presidential aircraft); the cut-off distances; the IFR order on final, which Approach sets (only a go-around or a request to Approach changes it); missed-approach path protection; the physical queue order.
- **Cost terms**, each something a developer can complain about in controller terms: arrival delay, departure delay and queue length, fairness (oldest wait), safety margins, and the change cost. A planned go-around costs more than every other lever, so it is chosen only when nothing else is feasible.
- **Bounded work.** Arrival ordering uses constrained position shifting: an aircraft moves at most one or two places from first-come-first-served order. Candidates are capped at a constant. The budget is counted in work units, never wall time.
- **Deterministic.** Ties break by cost, then strategy rank, then candidate key; costs are rounded to integers before comparing; planning is single-threaded per room; `Stopwatch` and `DateTime` are banned in `Yaat.Sim.ControllerAi`.

## Commitment

A tunable control with named steps: **Frozen, Firm, Flexible, Fluid**, mapping to weights on revising what the plan has already set in motion. The plan is split into issued, next to issue and tentative; a change counts as a repair only when the issued or next-to-issue part changes, and a new plan must beat the current one by a margin at every setting. Each aircraft has a revision cap (a `PlanChurn` anomaly when hit).

No setting unlocks a revision 7110.65 lacks: a takeoff clearance is cancelled before the roll only with a stated reason and after the roll only for safety (§3-9-11); a SID or runway at the hold short is amended only with time for the crew to reprogram, never a heavy's.

A landing clearance is withdrawn by a go-around, or cancelled by AI Tower to line a departure up (NT6: cancel, "continue", line up, clear again once the departure rolls), only when the arrival is far enough out for the departure to line up and roll.

The revisions available are the takeoff-or-hold-short alternate, cancel before the roll with a reason, that landing clearance cancel, go-around, and "continue".

It is set per position in `ControllerAiConfig` (snapshotted). It can also be changed live, as a recorded action so a re-run matches: by the developer in watch mode, and by an instructor for an AI position in a training room. A change applies to steps not yet issued. Training rooms default to Firm.

## Scan

A regular scan whose time is computed without RNG state: offset = FNV-1a(seed, positionId) mod period, so positions stay independent and a rewind keeps the same scan times.

Triggers mark the plan dirty: an arrival crossing a cut-off distance, a departure passing landmarks or reaching the hold short, a lander slowing to taxi speed, a release received or about to expire, a first call that needs an answer or "continue" (§3-10-1), a wind or runway change, an emergency, a go-around, a deviation past tolerance.

## "Has run" is an effect on the aircraft

Each step type defines an effect visible on `AircraftState` (`ClearedToLand`, `TowerPlan`, an assigned speed after RFAS, the 360, S-turn or extension phase, the `Follow` target). A step has run when its effect is visible, so after a rewind or a human handing a position back to the AI the planner still sees what is issued. The per-aircraft memo keeps only the in-flight and retry ledger, keyed by step id.

An aircraft the brain gave up on is a fixed obstacle on its observed path, and a rejected step type is dropped from its candidates.

## Local's levers

- Its own, per §3-8-1: VFR pattern extension, S-turns and 360s (VFR only, never on the final approach course with traffic behind, and facility bans in FacilityOps), MAKE SHORT APPROACH, and NUMBER and FOLLOW (after the pilot reports the traffic in sight, with the §2-1-20 wake caution behind a heavier aircraft).

  Also CIRCLE THE AIRPORT, line up and wait, "cleared for takeoff or hold short / taxi off the runway" as the bailout in place of a go-around, planning the lander's exit, "continue", and landing order among VFR traffic.
- RFAS (reduce to final approach speed), occasionally, outside a 5-mile final and not inside the final approach fix (§5-7-1.b.4): the minimum adjustment, on the gap's follower, never alternating slower and faster, with compression checked on every aircraft behind it.
- Coordination: a request to the approach position for gaps or in-trail spacing, sent while the arrivals are still with Approach (spacing takes distance to build), with fixed contents ("request N miles in trail" or "gap behind (callsign) for N departures"). An AI Approach applies it; a human approach position sees it as a recorded RPO request answered approved or unable.

  The plan counts on a gap only once it is approved, keeps a fallback (S-turn, 360, no gap), and a silent answer becomes a `CoordinationTimeout`. One standing request per arrival stream, cancelled when no longer needed.

## Departure gaps

A gap is sized in time at the threshold: the lander's runway occupancy plus the departure's time from takeoff clearance until §3-10-3.a.2 is met (about 45-60 s), with groundspeed and wind applied; about 5 NM at the threshold fits one operation. Departure-to-departure spacing inside a gap comes from §3-9-6 (distance and wake), §5-8-3 (diverging headings), miles-in-trail restrictions, release windows (§4-3-4) and the run-down order.

The gap demand grows with the queue length and the oldest wait, never below the facility floor in FacilityOps, which is this physical minimum.

## Coordination across positions

Local publishes its runway schedule and departure demand on the coordination bus, stamped with its publisher and time; a consumer treats an entry from a publisher no longer AI-active, or an old entry, as no schedule and falls back. Ground meters pushes and taxi to that demand.

A human on Ground sees the schedule as coordination lines at the rate a real Local would pass them on ("next gap after the Southwest on a 3-mile final, have two ready"), and the plan relies on readiness it observes, not on Ground obeying the schedule. The student sees only what real coordination would show; the developer or instructor sees the whole plan.

## The plan record

Each plan version has a number and its ordered schedule. Each step lists the aircraft and action, its trigger, its assumptions and tolerances, and the strategy that proposed it. Each repair records its trigger (which assumption broke, measured against expected), the old and new order, and the change in each cost term.

The record keeps the best plan each strategy proposed and the cost terms that decided the choice, rendered in controller terms ("SOP order; gap behind N123 at 7 mi for SWA12 (oldest wait 6:10); runner-up 'gap behind AAL4' lost on arrival delay +40 s"). Every issued command's intent points to a plan version and step, or names the reflex that issued it.

The record is written as a separate trace stream beside `anomalies.jsonl` and into the recording archive, never into the action log: replay reads it and never acts on it, and `bug_bundle.py history` shows it. No sim, pilot or replay-run detector code reads the plan or the bus. Watch mode and coaching pause on plan events that are not transmissions: a plan adopted, a repair, a reflex override, a request to Approach.

## Names

`TowerPlan` ([tower-traffic-roles.md](tower-traffic-roles.md)) is per-aircraft sim state, snapshotted and written by every controller's commands. The position plan (`RunwaySchedule` for Local) is brain memory that never replays, and the plan layer changes sim state only through the commands it issues.

## Order of work

0. Land the YAAT-4206 chain (LocalBrain and TowerPlan) on feat/controller-ai.
1. The [14](14-tower-gates.md) takeoff, landing and line-up-and-wait gates as pure, tested predicates, with anticipated separation.
2. The picture, a first-come-first-served planner, the executor, the reflex path and the plan record: a gate-to-gate soak.
3. The cost function, a second strategy bounded by position shifting, and the plan record in recordings.
4. The levers, each with an effect visible on the aircraft and its closing step.
5. The commitment control.
6. The coordination bus, Ground metering and Approach requests, after the bus phase of [12](12-milestone-v1-scope.md).

Every slice adds to the determinism test, a test that an AI-driven recording replays with the AI off to the same final snapshot, and the planning cost in work units in `report.json`. A shared planner interface waits until Ground's flow plan exists.

## Success criteria

- Every AI command points to a plan step or a reflex.
- Every repair names its trigger.
- Every flag in a coaching session can be sorted from the trace alone into picture, missing strategy, weight, executor or pacing, or reflex.
- Repairs per arrival stay under a ceiling in soak, and reflex go-arounds (tagged apart from planned ones) stay rare.

## Open questions

- The cost weights and repair tolerances: a named, versioned constants set like `AiPacing`, its id in `report.json` and the trace, tuned in soak. Starting points: repair when an arrival time moves 10 s or spacing 0.5 NM; a slow roll is no roll about 15 s after takeoff clearance.
- Whether the request command to a human approach position has an engine handler, so headless brain tests can exercise it.
