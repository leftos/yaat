# 02 — Positions, Jurisdiction, and Handoffs

Part of [Controller AI + Soak Harness](README.md). Covers position identity, the jurisdiction query,
gate-to-gate ownership flows, precedence against the existing auto-services, partial staffing, and
GC↔LC coordination.

## Identity

Each AI position is a real `TrackOwner` (Callsign, FacilityId, Subset, SectorId, OwnerType) resolved
from ArtccConfig by `AiPositionResolver` ([01](01-architecture.md)). AI positions use the real
machinery — TRACK/HO/ACCEPT/DROP/PO for radar ownership, HFR/REL for departure releases, the RD
family for configured coordination items — so the track-sharing, consolidation, and release code
paths get exercised (that is soak coverage, not overhead), and a human can staff any one position
with everything else continuing to work.

## Jurisdiction — the missing scoping query

Nothing in the codebase answers "which position is responsible for this aircraft" today. New
`PositionJurisdiction.Resolve(aircraft, staffedPositions, layout) → AiPositionConfig?` in
`AiWorldView` — the single shared, unit-testable mapping:

- **Radar roles (Approach/Center):** trivially `Track.Owner` — the real machinery scopes for free;
  radar brains act only on tracks their identity owns.
- **Tower-cab roles** (`AircraftState.TunedPosition` records only a transfer to a position, so an untuned ground aircraft carries no role): deterministic inference from phase family + location + `RunwayOccupancy.ClassifyBest`:
  - **Ground** owns: `AtParking` with an open taxi request, pushback phases, taxiing phases,
    holding-short **not** at the departure runway, or at it while still on Ground's frequency (or tuned to nothing, and not to the student, where a person works Tower), **aircraft crossing a runway under a
    Local-approved crossing** (§3-1-3.a/c — the crosser stays on Ground's frequency; Local
    approves, Ground issues the `CROSS` and reports completion), arrivals past runway exit that
    received `CT`.
  - **Local** owns: holding short at the departure runway post-`CT`, LUAW/rolling departures,
    `ShortFinal`/`OnFinal`/landing/rollout, pattern phases, go-arounds, **and the runway itself** —
    approving/denying crossings and withholding clearances while one is in progress (§3-1-3
    opening: primary responsibility for operations on the active runway).
- The GC→LC transfer marker is the **`CT` command**, which retunes the pilot (`AircraftState.TunedPosition`); at the
  departure bar, jurisdiction reads that.
- Aircraft assigned to a specific human connection (`Room.AircraftAssignments`) are excluded from
  all AI jurisdiction.

Open verification (CA0): exact `CT` canonical semantics (what it does to pilot behavior and pending
requests) before relying on it as the transfer trigger.

## Gate-to-gate flows

### Departures

| Stage | Actor | Mechanism |
|---|---|---|
| Parked, ready-to-taxi check-in open | **AI Ground** | `TAXI <rwy>` (pathfinder routes; phases hold short of runways automatically) |
| Route crosses an active runway | AI Ground ↔ AI Local | Coordination bus request → `CROSS` on approval (below) |
| Last crossing done, at or nearing the departure bar | AI Ground | `CT` (contact tower); memo → handed-to-Local |
| Pre-takeoff departure instructions | AI Local (or omitted) | §3-9-3.a.1 — the departure frequency may be omitted when a SID with a published departure frequency is assigned (the normal soak case); the beacon code comes from the flight plan. A non-SID departure with no modeled frequency issuance files an anomaly |
| Held for release (`Ground.HeldForRelease`) | AI radar (or human) | Real HFR/REL machinery unchanged; AI Local never issues LUAW/CTO to a held aircraft (checks the flag first — a dispatcher rejection here would be a false anomaly) |
| Runway entry / takeoff | **AI Local** | `LUAW` / `CTO` per gates ([05](05-tower-brain.md)) |
| About 1/2 mile beyond the runway end (§3-9-3.b.1) | AI Local | `CT` to departure frequency |
| Radar acquisition | existing `ProcessDeferredAutoTrack` | **Kept** — it models NAS auto-acquire; the AI departure-radar position simply *is* the configured auto-track owner |
| Approach → Center | **AI Approach** | Real `HO`; **AI Center** ACCEPTs via its own rule after a deterministic delay |

### Arrivals (reverse)

Center ACCEPTs the inbound handoff, descends, HOs to Approach; Approach vectors and clears the
approach (CA5 — until then arrivals spawn established on final per scenario), `CT`s to tower;
**AI Local** issues `CLAND` per gates, monitors rollout (runway exit is already autonomous in
phases), `CT`s the rolled-out arrival to ground — except where clearing the landing runway requires
entering another runway, in which case Local retains the aircraft and issues the exit + crossing
itself before the `CT` (§3-10-9.b.2, both positions protecting the intersection per §3-10-9.c);
**AI Ground** then answers the taxi-in request and taxis to parking. Tower-cab positions never radar-track arrivals — the track drops per existing
surface rules; the tower-list step (`SimulationEngine.TickTowerLists`) and visual detection are unaffected.

## GC↔LC coordination (crossings; 7110.65 §3-1-3.a–c)

Real GC/LC crossing coordination is verbal interphone. §3-1-3 governs: Ground must obtain Local's
approval before authorizing a crossing, the coordination must name the point/intersection
(§3-1-3.a), Local's authorization must specify runway + point preceded by "cross" (§3-1-3.b), and
Ground must advise Local when the coordinated operation is complete (§3-1-3.c). YAAT's RD channels
model *departure* coordination items, not crossings, and there is no crossing-request command
today. Design:

- **AI↔AI:** a typed, deterministic `AiCoordinationBus` (in-sim, owned by `AiControllerService`). Ground posts a request naming the runway end and the taxiway (§3-1-3.a) beside its `[AI-COORD]` request line. Local approves once the crossing is safe, on an `[AI-COORD]` line naming both again (§3-1-3.b), and otherwise leaves the request open without a denial.
  Ground checks the same conditions again before it issues `CROSS`; Local withdraws an unused approval that is no longer safe. Approvals take think time and no transmission slot. When the approver stops being AI-active its unused approvals are dropped. The *resulting* `CROSS` command is what replays re-drive; the bus itself carries no replay obligation.
  Local approves against the crossing gate (**§3-7-2.g**, [05](05-tower-brain.md) crossing approvals), not its takeoff/landing gates, and also withholds while another aircraft holds a takeoff clearance for the runway (one its holder can use now: not held for release, no crossing of another runway still ahead whose clearance has not been issued, not behind the crosser at its bar, and not waiting on the crosser) and has not started its roll.
  It also withholds a crossing that would free the crosser's own takeoff clearance onto another runway that a second aircraft's crossing claims (`RunwayClaims.Of`), unless a crossing of a third runway is still left on the way there.
  A claimant does not count if it waits on the crosser, is queued behind it, or is stuck short of its own bar of that runway behind another aircraft holding there uncleared. Each of these keeps two aircraft, or two queues, from waiting on each other for ever.
  Local also serves first come, first served (§2-1-4): a newer request stays open without a word while an older unused one at the field is for a departure safe to cross but for claims, and the newer crossing would claim the runway that departure would take off from. A departure that could not go first anyway does not count: one waiting on the newer crosser, behind it on its taxiway, held for release, or kept back only by the claim of an aircraft that waits on that crosser.
  The hold is bounded: 120 s after it began, the first newer crossing found safe is approved and the time starts again, so a circle of waits through the departure is undone. The time runs on while either runway closes for a moment. Claims that together end within the 120 s let nobody past the departure; overlapping ones that outlast it let one past each time. Withdrawals and Ground's own check ignore the order, and with no Tower staffed Ground clears without a request.
  Ground's own crossing, on a combined position or an inactive runway, asks the same, and also waits while another aircraft holds a takeoff clearance for that runway it can use. Local looks for unsafe unused approvals again after it approves, so two conflicting approvals never both stand after a tick.
  Not built: the completion report (§3-1-3.c, which lets Local re-open the runway without inferring completion from occupancy) with its `CoordinationCompleteMissing` anomaly ([03](03-decision-framework.md)), a denial, counts, conditions and cancel.
- **AI Ground + human Local:** the AI cannot "call" a human. v1 rule: hold the crosser short and
  emit one paced terminal request line ("GC requests cross 28L at F for N123AB"); the human either
  issues `CROSS` themselves or the room's `AutoCrossRunway` setting handles it. In a room that is not solo, somebody with no position counts as that human (`IAiStaffing.PersonWorksUnstaffedTower`). Unanswered past a
  watchdog threshold → anomaly (in a solo-training context this is the student's job, so it surfaces
  as a reminder, not a bug).
- **Deliberately deferred:** promoting crossing requests to a first-class canonical command with a
  proper UI affordance. Do not block v1 on it.
- **Audible and visible (YAAT-1539):** AI controllers speak with their own TTS voices, and coordination (crossing requests, approvals, completion reports, other coordination) is spoken on an interphone channel as well as shown, so a student, developer or mentor monitoring the room hears two AI controllers coordinate. Design it with CA2 and the per-frequency radio model ([11](11-radio-model.md)).

The RD channels get exercised from CA5 on, when AI radar positions participate in configured
departure-coordination flows; AI positions honor `RDACK`/`RDAUTO` semantics via decision rules
rather than the server timers where they are the receiving party.

## Precedence vs the existing auto-services (the critical integration)

The server already "plays" unstaffed positions. An AI-staffed position must be treated like a
*human-staffed* one by those services, or they race the brain:

- `SimulationEngine.TickAutoAccept` (was `TickProcessor.ProcessAutoAccept`): skips CRC-controlled TCPs
  (`TrackEngine.IsHandoffPeerControlledByCrc`, shared with `HandoffUnacceptedRule`) and the solo `StudentPosition`.
  Not built: a third skip for AI-staffed peers (`SimScenarioState.IsAiStaffed` answers the question), with the AI brain
  accepting on its own after a deterministic 5–15 s delay drawn from the AI's seed.
- `TickSoloPointoutApproval` (was the auto-ack): in solo mode it approves a point-out to a recipient no CRC client attends
  after the auto-accept delay; outside solo a point-out has no timeout. Not built: the same skip for an AI-staffed
  recipient, and AI acknowledging pointouts by rule.
- Engine auto-CTO (`SimulationEngine.ProcessDueDepartures`): solo rooms only. Not built: suppression at airports
  whose Local position is AI-staffed, so that the AI Local issues the CTO itself with real sequencing.
- `ProcessDeferredAutoTrack` / `ProcessFlightPlanCreatorAutoTrack`: **unchanged** — auto-track *to*
  an AI position is exactly right (it is NAS behavior, and both already respect "don't overwrite an
  existing owner").

## Partial staffing (human takes over one position)

`IAiStaffing` (Yaat.Sim interface):

- Server implementation composes `PositionRegistry.IsTcpControlledByCrc` (with consolidation), the
  solo `StudentPosition`, and the `ControllerAiConfig` enable set. A position is AI-controlled iff
  enabled in config **and** not human-held. A human connecting to an AI position's TCP suspends that
  brain (memos retained for the session; `Reset()` on resume so intent re-derives). In a room that is not solo it also
  says a person works an unstaffed tower (`PersonWorksUnstaffedTower`).
- Headless implementation is pure config.

**CA0a notes (2026-09-01, from the implementation + aviation review):**

- Tower-cab positions at one airport usually share a TCP (OAK_GND / OAK_TWR / OAK_DEL are all `3O`), so
  `TrackResolver.ResolveTcpToOwner` and `PositionRegistry.IsTcpControlledByCrc` cannot tell them apart:
  staffing and roster logic compare cab positions by **callsign / position id**, never by
  `TrackOwner.MatchesPosition`, and cab positions issue no track verbs in v1.
- `_DEL` stays out of `ControlRole.Ground` unless a `RoleOverrides` entry puts it there (this matches
  the classifier's fold only for the *pilot* call name, not for staffing): a taxi request must never be
  addressed to "… Clearance Delivery" (AIM TBL 4-2-1; CD does not issue taxi, AIM 4-3-14.c). Likewise a
  `DEP` position keeps its own "… Departure" call name rather than the `APP` fold.
- Pilot-side contact goes through `PilotContactRoster` (see `docs/solo-training-pilot-speech.md`): tower-cab AI
  positions are matched on the airport the call is physically made at, every candidate obeys the ARTCC's
  initial-contact transfer SOP, and the AI contact latch is per position id.

**CA0b jurisdiction notes (2026-09-01, aviation-reviewed):**

- `PositionJurisdiction.RoleForPhase` maps the phase family to Ground / Local; on top of it, an aircraft on a
  runway's pavement and aligned with it (`RunwayOccupancy.IsAlongRunway`: back-taxi, `CLRWY` pull-forward, an
  on-runway hold) is Local's whatever ground phase drives it — §3-1-3.a.4 gives every use of the runway other than a
  crossing to local control. A crossing (on the pavement, not aligned) stays Ground's.
- Partial staffing falls through: when no staffed cab position covers the phase family, the AI radar position that
  owns the track is responsible (an AI approach keeps its arrivals through final and its departures through the
  initial climb when nobody plays the tower). Aircraft assigned to a human connection (`Room.AircraftAssignments`)
  are outside every AI jurisdiction (`IAiStaffing.IsAssignedToHuman`).
- A runway exit becomes Ground's the moment the aircraft leaves the centerline (AIM 4-3-21.b/c has the pilot stay with
  the tower until fully clear and told to change). A hold-short at the departure runway is Local's by its phase, and
  stays with the AI Ground position whose frequency the pilot is still on. Where a person works Tower, a pilot tuned to nothing counts as still on it, unless it is on the student's frequency (`AircraftState.TunedToStudent`).

With a human neighbor, AI positions interact exactly as with any controller: `HO` and wait for a
manual ACCEPT (patience watchdog → reminder line; in soak → `HandoffUnaccepted` anomaly), ACCEPT the
human's handoffs after the deterministic delay, honor the human's HFR/REL, and never command
aircraft under the human's jurisdiction.

**CA1 notes (2026-09-01):**

- The GC→LC transfer is issued once every crossing is behind (`HandToLocalRule`): 1,200 ft short of the departure bar, or
  at that bar when the last crossing ends there. Jurisdiction reads the tuned position, with no memo coupling.
- An AI-controller `CT`/`FCA` retunes the pilot (`AircraftState.TunedPosition`, `DispatchContext.IsControllerAi`); a scenario preset's does not. From any origin, one naming the student's position puts the pilot on the student's side. A scripted or AI-controller transfer never stamps `CompletionReason.HandedOff`. The readback still lands on the RPO lane in an instructor room (`DispatchContext` carries no roster).
- `IAiStaffing.IsHumanHeld(AiPositionConfig)` asks by position (cab positions share a TCP); the crossing rule's "is Local staffed" check
  uses it together with `ActivePositions` and `PersonWorksUnstaffedTower`.
- Rule 2 with a staffed Local is a terminal request line and a coordination-bus request, with `CoordinationTimeout` while unapproved. An AI Local approves on the bus; a human Local answers by clearing the crossing.
- A taxiway stretch that belongs to Local while its runways depart (San Francisco's west end, `borrowedStretches` in [facility-ops-knowledge.md](../../facility-ops-knowledge.md)) is coordinated the same way, one aircraft per request. Ground's `TAXI` holds short of it, `BorrowStretchRule` asks near the hold and releases with `RES`, and an AI Local approves on the bus while no departure is in the way. A human Local answers by typing `RES` for the aircraft.
- `InitialClimbPhase.UpdateRvSidHeadingHold` releases an RV-SID heading hold 5 s after the pilot is tuned away from the student to any position that does not classify as tower cab (TWR, GND, DEL). An AI Local's `CT <departure>` therefore releases it, and a transfer to a tower-cab position does not.
