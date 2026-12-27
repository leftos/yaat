# 13 — Plan layer: scan, plan, act, monitor

Part of [Controller AI + Soak Harness](README.md). Replaces the isolated per-aircraft decision model of [03](03-decision-framework.md) for sequencing work: a position keeps one plan for all its traffic, executes it step by step, and keeps scanning so it can re-plan as the plan plays out or conditions change. Safety reflexes stay outside the plan.

## Why

Priority-ordered rules that each judge one aircraft (03) make isolated decisions. ATC does not work that way: sequencing arrivals means choosing an order, how to achieve it, and where to make departure gaps, more of them as the departure queue grows. Isolated decisions lead to gridlock and conflicts; a seen example is two aircraft each waiting for the other (YAAT-4409).

## The loop (per AI position)

1. **Picture.** Each scan rebuilds a derived traffic picture from world state: arrival ETAs to the threshold and their spacing, the departure queue (at the hold short, taxiing toward it, estimated ready time), the runway occupancy timeline, ground flows and predicted conflicts. It is re-derivable, so replay stays deterministic.
2. **Plan.** One plan for the position. For Local it is the **runway schedule**: the arrival order, which gaps carry departures, the levers that make those gaps, and the departure releases. Each step records the assumptions it depends on (an arrival's position and speed, a departure's readiness).
3. **Act.** An executor issues each step when its trigger comes due. The frequency is a scheduled resource: one transmission at a time, the most urgent first (03's pacing still applies).
4. **Monitor.** Each scan compares the picture with the plan's assumptions; a deviation past tolerance (spacing closing, a slow roll, a go-around, non-compliance, a new arrival or departure) repairs the plan.
5. **Reflexes.** Go-around, cancel takeoff clearance and the runway crossing gate run every tick, outside the planner, and override it.

## Planner

**Hybrid.** Hand-written strategies propose a few candidate plans (SOP orderings, gap patterns); a cost function chooses among them. Cost terms: arrival delay, departure delay and queue length, fairness (oldest wait), safety margins, and a change cost. The planner records why it chose, for watch mode and coaching (YAAT-4211).

**Commitment is a tunable slider.** The change cost weighs revising an issued clearance against keeping it, from frozen (issued clearances never revised by the planner) to fully re-plannable (amend a taxi, cancel a landing clearance when a better plan appears). Reflexes override it for safety at any setting.

## Scan cadence

A regular scan every few seconds, seeded per position, plus an immediate rescan on a trigger: a go-around, a pilot call, a deviation past tolerance.

## Local's levers

- Its own: VFR pattern extension, S-turns, 360s, sequencing behind traffic; for IFR, landing order and go-arounds; and the occasional RFAS (reduce to final approach speed) outside a 5-mile final.
- Coordination: it asks the approach position for gaps or in-trail spacing as a coordination message. An AI Approach applies it; a human approach position (RPO or student) sees it as an RPO request.

## Departure gaps

Dynamic with a facility floor: the gap demand grows with the queue length and the oldest wait, never below the facility minimum in FacilityOps. The cost function trades arrival delay against departure delay.

## Coordination across positions

Local publishes its runway schedule and departure demand on the coordination bus; Ground meters pushes and taxi to that demand; Local asks Approach for gaps. Plans, not single handoffs, travel between positions.

## What carries over

- The rules of 03 split into reflexes and the guarded executors of plan steps.
- The per-aircraft memo becomes the record of which plan steps have run.
- TowerPlan ([tower-traffic-roles.md](tower-traffic-roles.md)), GroundWaitGraph, GroundReservations and RunwayCrossingGate become inputs to the picture or the plan.

## Order of work

The Local runway schedule is the first slice. The open sequencing rules of the Local brain (departure corridors, go-around protection and alerts, releases through the rundown, landing on anticipated separation, keeping a departure on frequency during a conflict alert) wait for it and are rebuilt on it as plan steps or reflexes. Ground's flow plan follows, metered to Local's published schedule.

## Review

aviation-sim-expert (the loop, the levers and the gap policy against 7110.65 and the coaching lessons), oracle (determinism, replay, per-scan cost, the reflex/plan boundary) and game-designer (how the plan and its reasons appear in watch mode and coaching) judge this design before it is built.

## Open questions

- The cost function's weights and the tolerances that trigger a repair (to be measured in soak).
- How a coordination request to a human approach position is shown and answered.
- Where the commitment slider is set (per position in ControllerAiConfig, an instructor control, or both).
