# Facility SOP knowledge (`FacilityOps`)

The layer of controller knowledge *above* generic 7110.65 — a facility's own runway configurations, selection rules,
and assignment policy — codified as checked-in JSON the controller AI consults as an **overlay**: the brains run their
generic, 7110.65-conservative rules everywhere and refine decisions where a knowledge file exists. Design and roadmap:
[`docs/plans/controller-ai/10-facility-knowledge.md`](plans/controller-ai/10-facility-knowledge.md).

## Files and lifecycle

- One file per facility under `src/Yaat.Sim/Data/FacilityOps/` (`KOAK.json`, `KSFO.json`), copied to the output directory as
  content (the same mechanism as `AircraftProfileOverrides.json`).
- `FacilityOpsDatabase` (`src/Yaat.Sim/ControllerAi/Knowledge/`) is a process-wide static like `NavigationDatabase`:
  `Initialize(directory, navigation)` at startup — `ServerDataBootstrap.InitializeNavigationAsync` on the server and
  the headless tools, `TestVnasData.EnsureInitialized` in tests — `SetInstance` for hand-built sets, `For(airportId)`
  (FAA or ICAO form) at every consult site (the Ground brain's `RunwayInUseState`, and `ImpliedActiveRunways`, which
  runs the same `FacilityRunwayKnowledge.Select` step to offer a scenario's active runways). No file for an airport ⇒ `null` ⇒ the generic rule.
- Parsing is strict (`FacilityOpsJson.Options`: unknown properties and unknown enum values are errors) and
  `FacilityOpsValidator` cross-checks against navdata: every airport and runway must resolve, configuration names must
  be declared, a partner coupling must name runways at the partner, `runwaySelection` must be exactly one whole form (and a preference takes no couplings), a preference's order must be non-empty without repeats, its limits positive and its waiver's runways real, a flow stretch needs a resolving runway, two different ends and a positive cost, every entry needs a `source` citation. A failure
  throws `FacilityOpsValidationException` listing every problem — **a bad runway id stops the server**, by design.
  `FacilityOpsTests.EveryCommittedFile_Validates…` runs the same check in CI.

## Schema (version 1)

```
FacilityOps           { schemaVersion, facilityId, airportId, sourceDocument, runwayConfigurations[], runwaySelection?, runwayAssignmentPolicy[], againstTheFlow[], setOutAheadOff[], crossesNoRunwayOff[], borrowedStretches[] }
RunwayConfiguration   { name, runways: { <airportId>: { departure[], arrival[] } }, source }
RunwaySelectionPolicy { calmWindBelowKt, calmConfiguration, windAlignedCandidates[], partnerCouplings[], source }   // wind form
                      { preference, source }                                                                  // preference form
RunwayPreference      { order[], limits, waiver? }
RunwayWindLimits      { crosswindDryKt, crosswindWetKt, tailwindDryKt, tailwindWetKt, source }
RunwayWaiver          { landing[], departing[], crosswindDryKt, tailwindDryKt, tailwindWetKt, source }
PartnerCoupling       { partnerAirportId, partnerConfiguration, useConfiguration, source }
RunwayAssignmentRule  { id, runways[], effect: Exclude, applies: AircraftPredicate, source }
AircraftPredicate     { category?: Jet|Turboprop|Piston|Helicopter, sopClass?: P|T|J, mtowOverLb?, engineCount? }
AgainstFlowStretch    { runway, taxiway, from, to, costNm, exceptFrom[], arrivalsOnly?, toRunway?, source }
RunwaySide            { runway, side: left|right }
SourcedRunwaySide     { runway, side: left|right, source }
BorrowedStretch       { name, taxiway, from, to, owner: Local, whileDeparting[], source }
```

A **configuration is the unit of knowledge**: it carries every airport's runway sets it names (OAK's SFOW/OAKE/SFOE
transcribe SFO's runways too), so a partner given as a configuration name resolves directly and the coupling rule can
be validated. Sections the plan defines but nothing consumes yet (departure tables, release rules, missed-approach
tables, crossing approvals, pattern preferences, jurisdiction overrides, sector/LOA contracts) are simply absent —
additive later, no renames.

**Aircraft classes** (`SopAircraftClassifier`, NCT SOP 1-7): a jet or a four-engine turboprop is **J**, another non-jet
with a profile cruise TAS ≥ 180 kt is **T**, the rest **P** — from the type's performance profile (type-intrinsic,
never the filed speed; it carries any `AircraftProfileOverrides.json` correction, so a sourced `cruiseSpeed` there can move a type across 180 kt), the category baseline when no profile exists. Predicates match on every stated field; an
unknown MTOW counts as "over" for a class-T aircraft (the heavier turboprops the rule is after), an unknown engine
count never matches.

## How the Ground brain uses it

`RunwayInUseState` (on `AiControllerService`, one decision per airport) resolves in this order and then **holds the
decision** while the reported wind stays within 30° / 5 kt of the wind it was made in and the precipitation state is
unchanged — a runway change is a supervisor decision (7110.65 §3-5-1.a; OAK 4-2.b.ii makes it a coordinated event), and
a weather timeline hands the world a new profile every second, so the memo keys on the wind, never on the object:

1. `ControllerAiConfig.RunwayInUse` — the session's runway designator for the primary airport (SoakRunner `--runway`).
2. `ControllerAiConfig.RunwayConfigurations[airport]` — a named configuration from the airport's file (`--runway-config
   KOAK=OAKE`), kept as set; when it fails the usability gate the impossible tailwind goes on the ledger as an
   informational `KnowledgeConflict`. The same map answers the coupling rule's question about a partner (`KSFO=SFOE`).
3. **Knowledge:** `FacilityRunwayKnowledge.Select`, by the file's form of `runwaySelection`. A preference form is chosen as under [Order of preference](#order-of-preference). A wind form goes to `FacilityRunwaySelector.Select` in SOP order — a partner coupling first (`KSFO` in `SFOE` or `19/19` ⇒ `SFOE`;
   the partner's own file decides when it has one), then the calm configuration below `calmWindBelowKt`, then the
   wind-aligned candidate with the best headwind over its departure runways (ties to the calm configuration, then the
   declared order). Headwind is `S·cos Δ` with `S` fixed, so the best headwind over a set *is* the smallest angle over
   that set — literally the SOP's "most nearly aligned" (a facility whose candidates are not reciprocal sets will need
   its own formulation). Thresholds read the **gust** when one is reported (05G18 is not a calm day), and a variable
   wind is calm for selection but a full-speed tailwind on every end for the gate. Then `RunwayUsabilityGate` prunes
   any departure runway carrying more tailwind than **10 kt dry** (the common transport-category certificated limit)
   / **5 kt with precipitation reported** (stricter than this is FAA Order 8400.9's unwaived figure, 5 kt for a clear, dry runway and calm when it is not) — and only when *none* survives files
   `AiAnomalyKind.KnowledgeConflict` and lets the generic rule decide. Arrival runways are not gated. **The more
   conservative wins**, and a knowledge-file bug is a finding.
4. Generic `RunwayInUseResolver` (7110.65 §3-5-1).

Per aircraft, `FacilityRunwayAssigner.AssignDepartureRunway` applies the assignment policy over the configuration's
departure runways (OAK 3-4: jets, turboprops over 17,000 lb and four-engine recips stay off the 28s); when nothing is
left the whole set stands (the policy is a request — 3-4.b's deviation clause). An aircraft the policy constrains gets
the **longest** remaining pavement first (OAKE keeps 10L at 5,448 ft next to 12 at 10,513 ft; OAK 4-1.f only says
jets may use either), everyone else the nearest departure threshold, and the designator breaks the tie. The rationale
strings name the SOP paragraph that fired, so a soak finding traces to the line.

## Order of preference

`FacilityRunwayPreference` takes the first configuration of `preference.order` that departs something at the airport and whose landing and departing runways there are all within `limits`, judged on the gust, dry or wet (precipitation reported). With no wind reported, or a variable one, that is the first of the order. When none is within limits, the one with the best headwind over its landing runways is used and a `KnowledgeConflict` is filed. `RunwayUsabilityGate` does not prune a preference's choice.

A `waiver` replaces the limits for the runway ends it lists, separately for landing and departing; a waived runway that is wet keeps the general wet crosswind limit.

KSFO's order is 28/01 (`SFOW`), 28/28, 19/10 (`SFOE`), 19/19, 10/10, 01/01. Its limits are 20 kt of crosswind dry and 15 wet, and 5 kt of tailwind dry and 3 wet. Landing and departing the 28s, and departing the 01s, are waived to 25 kt of crosswind dry and 10 kt of tailwind (SFO ATCT SOP 1-5). The SOP's night order is not modelled.

## One-way taxi flow

An `againstTheFlow` entry names a stretch of `taxiway` between its junctions with `from` and `to` that costs a route `costNm` extra each time it enters it driving from `from` toward `to`, while `runway` is in use for departures or arrivals. The other way is the flow. It is a cost, never a ban.

AI Ground's first route choice reads it (`ControllerAi/Host/TaxiFlow`): when the router's route drives a stretch against the flow, the same ends on the map are searched once more with the cost added; [controller-ai/core.md](controller-ai/core.md) says where that search starts and when the router's route is kept. A held push judges routes by the same choice. A reroute round traffic and a person's `TAXI` or `TAXIAUTO` do not. A reroute does keep to a side the facility crosses no runway from (`crossesNoRunwayOff`).

An aircraft that starts on a taxiway in `exceptFrom` (a runway's exit) drives the stretch free.

A stretch binds every aircraft unless one of these fields narrows it. `arrivalsOnly` binds a route to a stand, a spot or a helipad. `toRunway` binds a route to a hold-short bar of that runway; a bar names both ends of its pavement. The loader refuses a stretch with both, since it would bind nobody.

A stretch whose junctions or taxiway run are not on the airport map binds nobody and logs a warning.

At KOAK with runway 30 in use, U and B between W and T are costed toward T, except from W3.

At KSFO with 28R in use, A is costed counterclockwise from A1 to B4, and B is costed toward E on both sides of it: from B4 and from M1. Each stretch is one piece between two neighbouring connectors, so a route pays for every piece it drives against the flow.

For arrivals only, A is also costed clockwise from F1 to M1 and B from H to M1, so that an arrival rides B; between H and F1 the counterclockwise cost of A binds arrivals alone, since a departure to the 28s drives it to reach F.

## Setting out ahead off a runway

A `setOutAheadOff` entry names a runway end and a `side` of it, seen along its landing direction. An arrival just off that end and standing on that side is not turned about while another route to its stand, spot or helipad sets out ahead; [controller-ai/core.md](controller-ai/core.md) says how that route is searched. The loader requires the runway to exist and the side to be `left` or `right`.

KSFO lists the left of 28L. An arrival that left to the right may have its stand back across the runway, where every way ahead leads round the field.

## Crossing no runway off a runway

A `crossesNoRunwayOff` entry names a runway end, a `side` of it and its `source`. An arrival just off that end and standing on that side, whose stand, spot or helipad lies across that runway's centreline from that side and whose route there drives onto a runway's hold-short bar, is taxied by a way that drives onto none while one exists; [controller-ai/core.md](controller-ai/core.md) says how it is searched. The loader requires the runway to exist, the side to be `left` or `right` and the source to be given.

KSFO lists the left of 28L, so that an arrival for the north side which left that way goes round the west end by B, Z and C. One that left to the right holds between the runways, and crosses 28R. A reroute round traffic for the one that goes round the west end keeps to the rule too: where B, Z or C is blocked and no other way crosses no runway, the aircraft waits (`TaxiFlow.KeepsOffTheRunways`).

## Stretches another position owns

A `borrowedStretches` entry names a stretch of `taxiway` between its junctions with `from` and `to` that belongs to `owner` while a runway end in `whileDeparting` is a departure runway in use. It binds a taxi either way along the stretch. `Local` is the only owner. The loader requires a name no other entry has, a taxiway, two different ends, at least one runway, runways that exist and a `source`.

KSFO lists the west end: Z between C and Z2, Local's while 28L or 28R departs.

AI Ground adds a hold short to the `TAXI` of an aircraft whose route drives an edge of the stretch while it is borrowed (`ControllerAi/Host/StretchRows`, `RouteService`): short of the bounding taxiway when the route comes along the stretch's own taxiway (`HS Z2` from the south), short of the stretch's taxiway when it turns onto it (`HS Z` from C).

A route that only crosses the taxiway at an end gets none, and neither does one that starts inside the stretch. The hold is added to the route already chosen, so it never changes the way. A person's `TAXI` or `TAXIAUTO` gets none.

Near that hold Ground asks Local (`BorrowStretch`), again every 120 s, and releases the aircraft with `RES` on an approval that is still safe.

While nobody works the tower, Ground judges that alone. Local approves (`ApproveStretch`) while no departure off a `whileDeparting` end is cleared for takeoff, rolling, or airborne with its tail not yet past the stretch (`TickStretchChecks`, `StretchDepartures`), whatever its phase. A go-around or a low approach counts from the threshold. A departure that is itself held short of the stretch does not count, since it cannot take off before it is let through.

While the stretch is borrowed, any uncleared hold short at its entry is such a wait, whoever gave it. Once its runways no longer depart, Ground releases an aircraft unasked, but only from a hold it gave itself or has asked about, and only once no departure is in the way.

Any other hold there may be an instructor's, and after a rewind Ground no longer knows its own. It leaves the aircraft, and once it has stood there 120 s and the stretch is clear it says so once (`ForgottenHolds`).

## Authoring

- Transcribe operational facts only, each with its `source` (`"OAK ATCT SOP 4-2.c"`); the PDFs stay out of the repo
  (VATSIM training artifacts, "For Simulation Use Only") — `sourceDocument` + the `zoa-reference-cli` `sop` catalog
  re-locate them.
- Enums over free text wherever a brain branches; no speculative fields.
- Run `pwsh tools/gate.ps1 -Log .tmp/test.log -TimeoutSeconds 30 -Slot heavy -- dotnet test --project tests/Yaat.Sim.Tests -- --filter-class "*.Knowledge.*"` — `FacilityOpsTests` and
  `OakRunwayKnowledgeTests` pin the OAK transcription (4-2 selection, 4-2.c coupling, 3-4 assignment, the gate); `SfoRunwayKnowledgeTests` pins SFO's order of preference and wind limits.
