# ARTCC Customization Guide

How an ARTCC's own data shapes what YAAT does: the airport maps and configuration you already maintain in vNAS, and the facility-specific files that live in the YAAT repository. This guide is for facility engineers and training staff, not developers.

## Table of Contents

- [What this guide covers](#what-this-guide-covers)
- [The airport map (vNAS training airports)](#the-airport-map-vnas-training-airports)
- [Airport sidecars](#airport-sidecars)
- [The other ARTCC folders](#the-other-artcc-folders)
- [vNAS data admin settings YAAT uses](#vnas-data-admin-settings-yaat-uses)
- [Not for ARTCC staff](#not-for-artcc-staff)
- [Submitting a change](#submitting-a-change)
- [Glossary](#glossary)

## What this guide covers

Facility data reaches YAAT by two routes, and which one applies decides how long a change takes.

| Data | Where you edit it | How it reaches users |
|------|-------------------|----------------------|
| Airport ground map (parking, taxiways, runways, spots) | vNAS data admin, training airports | Live. The YAAT server re-reads the map at most every 30 minutes; a room that is already running keeps the map it started with, a new room gets the fresh one |
| ARTCC config (positions, STARS, ERAM, ASDE-X, strips, TDLS, video maps) | vNAS data admin | Live. The server re-reads it every 30 minutes; the desktop client caches the parts it reads for up to 6 hours |
| Training scenarios and weather | vNAS data admin | Live. A scenario is fetched in full each time it is loaded; the scenario list is cached for 5 minutes |
| Video maps and tower cab imagery | vNAS data admin | Live. The client re-checks video maps every 30 minutes |
| Airport sidecars, custom fixes, fix, gate and procedure pronunciations, initial-contact transfers, sector slices, wake directives, CIFP fragments, obstacle departure procedures, surface temp data | Files in this repository under `src/Yaat.Sim/Data/ARTCCs/{ARTCC}/` | Needs a YAAT release (the client installer) and a yaat-server deploy. Both read the files once at startup |

If a behaviour looks wrong, first decide which route owns it. A taxiway that is missing from the map is a vNAS fix. A taxiway the auto-router should avoid is a sidecar entry.

## The airport map (vNAS training airports)

YAAT downloads each airport's map from the vNAS training-airports endpoint and builds the ground network from it. The server fetches and parses the map; clients receive the finished layout from the server. Coordinates are `[longitude, latitude]`. Every feature needs `type`, `name` and a geometry; a feature missing one can stop the airport map loading. The authoring details are in [`docs/ground-layout-generation.md`](docs/ground-layout-generation.md).

If the map is unreachable, YAAT falls back to its last downloaded copy. An airport with no map is reported to the instructor and has no ground layout.

### What YAAT reads

| Feature `type` | Properties YAAT reads | What it changes in the sim |
|----------------|-----------------------|----------------------------|
| `parking` (Point) | `name`; `heading` (degrees true, optional; left out, YAAT derives a nose-in heading from the spot's connection to the nearest taxiway) | The parking spot an aircraft can start at, be taxied to (`@name`) and park on, facing `heading`. A spot is connected to the nearest taxiway edge within about 0.15 nm; one farther away is left unconnected. Names that are letters followed by digits (`A12`) also join the spot named by the letters (`A`) when it is within about 0.24 nm |
| `helipad` (Point) | `name`, `heading` | Like parking, with a larger connection radius. A YAAT-only type: ATCTrainer's maps document only `runway`, `taxiway`, `parking` and `spot` (vNAS accepts a `helipad` upload, but ATCTrainer most likely ignores it). For a map used by both, author the point as `parking` and list it in the sidecar's [`helipads`](#helipads) |
| `spot` (Point) | `name` | A named point usable as a taxi destination (`$name`) and hold position |
| `taxiway` (LineString) | `name` | The edge name used by `TAXI` clearances, route readouts and the movement-area classification. The name `RAMP` is special. Vertices within about 10 ft snap together and crossings of different taxiways become junctions. Two separate pavements must not share a name |
| `runway` (LineString) | `name` in the form `28R-10L` (both ends, in that order) | Runway geometry, centerline edges, hold-short lines at every crossing taxiway, landing rollout and exits |
| `runway` | `holdShortDistance` (feet from the centerline) | Where hold-short lines sit. Without it YAAT computes the offset from the runway width |
| `runway` | `threshold`, for example `"0 - 957"` (displaced-threshold feet per end, in the order of the name) | The landing datum for approaches, flare, pattern and landing spacing, and the origin of ADW marks. Absent means no displacement |
| `runway` | `turnoff`, `"left"` or `"right"` relative to the first-named end | Default exit side for arrivals. The second end gets the opposite side; correct it per end with the `exitDirections` sidecar section |
| `runway` | `noTurnoff`: two lists of taxiway names, one per end in name order | Taxiways arrivals on that end must not use as exits |
| `runway` | `patternAltitude` (feet AGL), `patternSize` (nm) | The airport's established traffic pattern when the controller gives none. Absent means the aircraft category defaults |

A feature with any other `type` is ignored and logged.

### What YAAT ignores

These properties appear in real maps and look as if they should matter, but YAAT does not read them:

- On taxiways: `holdShortDistance`, `circular`, `turnoff`, `heading` and `threshold`. Hold-short distance, exits and thresholds are read from `runway` features only.
- On parking: `turnoff` and `threshold`.
- `heading` on anything but parking and helipads. Runway heading comes from the line itself.
- Polygon features of any kind, and hold-line, apron, ramp-boundary or movement-area features. None exist for YAAT.

Movement area is not drawn in the map. YAAT infers it per taxiway name: single-letter taxiways and runways are movement area, a name with a runway hold-short on it is movement area, a name with a parking gate one edge off it is a ramp taxilane, and so on. The full rule list is in [`docs/ground/pathfinder.md`](docs/ground/pathfinder.md); a one-off exception is a sidecar entry (below).

Hold-short lines are computed from the runway width or `holdShortDistance`, and the fillet arcs at junctions are generated by YAAT.

To check what YAAT made of a map, use the layout inspector (`tools/Yaat.LayoutInspector`, or ask a maintainer to run it) rather than guessing from the sim.

## Airport sidecars

An airport sidecar is a JSON file that adds local ground rules the map cannot express. It lives at `src/Yaat.Sim/Data/ARTCCs/{ARTCC}/Airports/{airport}.json`, one file per airport, keyed by `airportId` (ICAO or FAA, `KOAK` and `OAK` both work). Every section is optional and a file may carry any subset. Key case does not matter. Restart YAAT to pick up edits.

The full field tables are in [`src/Yaat.Sim/Data/ARTCCs/README.md`](src/Yaat.Sim/Data/ARTCCs/README.md); the examples below are minimal. Cite the SOP or LOA behind each entry in its `notes`. A file that cannot be read, or an entry that fails its checks, is skipped with a warning in the log and the rest still loads.

### avoidTaxiways

The automatic router (right-click "taxi to...", `TAXIAUTO`, `TAXIALL`) stops using the taxiway unless the destination can only be reached through it. An explicit `TAXI S ...` is obeyed as typed. Details: [`avoidTaxiways`](src/Yaat.Sim/Data/ARTCCs/README.md#avoidtaxiways).

```json
"avoidTaxiways": [ { "name": "S", "notes": "Cargo ramp lead; not used for routine taxi." } ]
```

### taxiRoutes

Adds entries to the Ground view's right-click "Preset taxi route" menu: one click sends the `TAXI` command you wrote. A preset that cannot be walked from the aircraft's position is left out of the menu without a message, so test each one in the sim. Details: [`taxiRoutes`](src/Yaat.Sim/Data/ARTCCs/README.md#taxiroutes).

```json
"taxiRoutes": [ { "name": "TERMINAL to 30", "path": "T U W", "destinationRunway": "30" } ]
```

### implicitConnectors

A short connector taxiway (such as `LF` between L and F) is normally flagged as unauthorized when the clearance does not name it. Listing it makes `TAXI L F` legal without naming `LF`; `TAXI L A F` is still flagged. It affects explicit clearances only. Details: [`implicitConnectors`](src/Yaat.Sim/Data/ARTCCs/README.md#implicitconnectors).

```json
"implicitConnectors": [ { "connector": "LF", "between": ["L", "F"] } ]
```

### crossingPairs

Two taxiways that face each other across a runway, declared a crossing from the airport diagram. Without the declaration the pair is refused when one taxiway is a high-speed exit meeting the runway at a shallow angle: KCOS A2 and C2 across 17R/35L (C2 is 30° off the runway) refuse `Unable, A2 and C2 do not connect, request taxi instructions`, and YAAT ships no declaration for them.

With the entry below in a KCOS sidecar, `TAXI A2 C2` holds short of the runway on A2 and crosses onto C2 for an aircraft that can make the turn: the crossing still needs a turn the aircraft's type can make from the runway onto the second taxiway, and a type whose turn limit forbids it (a B738 onto C2, a 150° reversal onto the high-speed exit) refuses `Unable, can't make the turn from A2 onto C2, request taxi instructions`.

The runway is required, the pair is unordered, and only that one refusal is waived, for that pair across that runway. Details: [`crossingPairs`](src/Yaat.Sim/Data/ARTCCs/README.md#crossingpairs).

```json
"crossingPairs": [ { "taxiways": ["A2", "C2"], "runway": "17R/35L" } ]
```

### oneWayEdges

Marks taxiway stretches that may be taxied one way only. The allowed direction is the order of the points (first to last). Auto-routing never goes against it unless the destination is reachable no other way; an explicit `TAXI` that does is allowed with a warning. `exemptWakeClasses` lets a wake class ignore the restriction. These are local conventions, so source them from an SOP or LOA. Details: [`oneWayEdges`](src/Yaat.Sim/Data/ARTCCs/README.md#onewayedges).

```json
"oneWayEdges": [
  {
    "notes": "Taxiway A one-way northeast-bound",
    "path": [ { "point": [-122.392652, 37.619842], "taxiway": "A" }, { "point": [-122.392258, 37.620439], "taxiway": "A" } ]
  }
]
```

### blockedTurns

Forbids one corner outright, in both directions: neither the auto-router nor an explicit `TAXI` may turn through it, and Ground view hides the corner's fillet arc. The path is at least three points with the corner's apex in the middle. Details: [`blockedTurns`](src/Yaat.Sim/Data/ARTCCs/README.md#blockedturns).

```json
"blockedTurns": [
  {
    "notes": "No direct sharp turn between L and F; use LF.",
    "path": [ { "point": [-122.373393, 37.614943], "taxiway": "L" }, { "point": [-122.372604, 37.616132], "taxiway": "L" }, { "point": [-122.371012, 37.615463], "taxiway": "F" } ]
  }
]
```

### standLeadIns

Joins a parking stand to a named taxiway's vertex, for a stand the map draws no lead-in line for and the nearest taxiway edge is the wrong one (SFO's D12 hung off T6B without it, so `TAXI K A @D12` went through spot 6B). The stand connects to the vertex of that taxiway nearest `point`, within 0.15 nm; a bad entry warns at load or layout build and the stand keeps its nearest-edge connector.

Like `spotEdges` and unlike every other section, an edit changes the layout, so the airport's precompute-cache entry must be regenerated. Details: [`standLeadIns`](src/Yaat.Sim/Data/ARTCCs/README.md#standleadins).

```json
"standLeadIns": [ { "stand": "D12", "taxiway": "A", "point": [-122.381946, 37.619622], "notes": "vNAS map draws no lead-in" } ]
```

### spotEdges

Links a taxi spot the map leaves unlinked to the taxiway network, or draws a charted taxilane the map lacks, as a named chain of points joined in order by straight two-way edges. Each point is a `spot`, a `junction` of two taxiways, a `taxiway` with a `near` point, or a bare `point`. A plain link is named `RAMP`; a charted lane takes its chart name, and an apron lane is marked non-movement by listing that name in `nonMovementTaxilanes`.

A bad entry is skipped whole with a warning at load or layout build, and an edit changes the layout, so the airport's precompute-cache entry must be regenerated. Details: [`spotEdges`](src/Yaat.Sim/Data/ARTCCs/README.md#spotedges).

```json
"spotEdges": [ { "name": "RAMP", "path": [ { "spot": "22" }, { "junction": ["N", "N7"] } ], "notes": "The vNAS map draws no edge to spot 22." } ]
```

### cornerFillets

Names one taxiway corner by its apex, the two taxiways that meet there and each arm's true bearing from the apex, to suppress its fillet arc or set its radius or tangent distances. `suppress` leaves the corner sharp, `radiusFt` caps the arc's radius and `force` fillets a corner YAAT would otherwise skip; each changes only the corner it names, and a force is ignored where the arc could not be steered. `tangentFt` pins both tangent points at those distances from the apex, and a pin the geometry cannot honour is refused with a reason in the fillet report. On one entry `suppress` wins over a radius, a force or a pin.

An entry that fails its checks is skipped with a warning in the log, and an entry that matches no corner, or more than one, is never applied. A change edits the layout, so the airport's precompute-cache entry must be regenerated. The Airport Editor writes these entries with **Write sidecar** (see [`movementAreaTaxiways` and `nonMovementTaxilanes`](#movementareataxiways-and-nonmovementtaxilanes)). Details: [`cornerFillets`](src/Yaat.Sim/Data/ARTCCs/README.md#cornerfillets).

```json
"cornerFillets": [ { "apex": [-122.3731, 37.6149], "taxiways": ["L", "F"], "bearings": [32.5, 118.0], "radiusFt": 75, "note": "Charted radius." } ]
```

A tangent pin:

```json
"cornerFillets": [ { "apex": [-122.3731, 37.6149], "taxiways": ["L", "F"], "bearings": [32.5, 118.0], "tangentFt": [60, 45], "note": "Charted tangent points." } ]
```

### adw

Draws the two ends of a published Arrival/Departure Window as reference marks in Ground view. Nothing else acts on them: no separation logic, no pilot behaviour, no scoring. Ranges are measured from the displaced landing threshold, so the map's `threshold` property must be right. Author an entry only from a facility directive. Details: [`adw`](src/Yaat.Sim/Data/ARTCCs/README.md#adw).

```json
"adw": [ { "arrivalRunway": "26R", "departureRunway": "30", "outerNm": 2.7, "innerNm": -0.1, "notes": "Miami ATCT SOP 3-9.F" } ]
```

### exitDirections

Sets the default turn-off side for arrivals on one landing runway end, ahead of the map's `turnoff` and YAAT's own heuristics. An explicit `EL`, `ER` or `EXIT` command still wins, and if no exit on that side is reachable the aircraft falls back to the other side. An entry can name an `arrivalClass` (`"ga"` for general aviation, `"cargo"` for operators listed in `cargoOperators`) so only those arrivals use it, and an arrival whose flight-plan remarks say where it parks (`/V/ GATE F14, 28R`) exits toward that parking first. Details: [`exitDirections`](src/Yaat.Sim/Data/ARTCCs/README.md#exitdirections).

```json
"exitDirections": [ { "runway": "26R", "side": "left", "notes": "Facility request: 26R vacates left." } ]
```

### helipads

Builds each listed `parking` point as a helipad while the map keeps the ATCTrainer parking type: it gets the larger connection radius, `PUSH` reads it back as a helipad, and it is never arrival parking. Details: [`helipads`](src/Yaat.Sim/Data/ARTCCs/README.md#helipads).

```json
"helipads": [ "H1", "H2" ]
```

In the Airport Editor, the **Helipad (YAAT sidecar)** checkbox on a selected parking sets this, and **Write sidecar** writes it.

### cargoOperators, gaOperators, nonGateParking and parkingAreas

`nonGateParking` lists layout stand names that are never arrival parking, such as runway or terminal markers and layout placeholders (`"1"`, `"FAA"`, `"TEXT"`); an arrival's parking is never picked from them. It does not touch `parkingAreas` stands or `@GATE`. A general-aviation arrival with no non-gate spot left to pick calls clear of the runway and asks for taxi to parking without naming a spot. `cargoOperators` lists the three-letter airline codes (`"FDX"`, `"UPS"`) whose arrivals count as cargo for an `exitDirections` entry. `gaOperators` lists the bizjet operator codes (`"EJA"`, `"XOJ"`) that count as general aviation, like a registration callsign, for an `exitDirections` entry and for arrival parking (off the gates); an airline not listed is not GA. `parkingAreas` names the areas a flight-plan remark may give instead of a stand (`/V/ PARKING SIGNATURE, 28R`) and the stands each covers, so YAAT can tell which side of the runway the aircraft parks on and where `@GATE` taxis it (a free stand in the area). An area may also give `maxAdg` (`"I"` to `"VI"`), the largest aircraft design group its stands take; it replaces YAAT's estimate from how far apart the layout draws the stands, whether that estimate is larger or smaller, and an invalid value is warned about and ignored. It may also list `airlines`, the three-letter operator codes that park there; The scenario editor's gate ranking prefers the area for them and leaves it out for other airlines. Details: [`cargoOperators`](src/Yaat.Sim/Data/ARTCCs/README.md#cargooperators), [`gaOperators`](src/Yaat.Sim/Data/ARTCCs/README.md#gaoperators), [`nonGateParking`](src/Yaat.Sim/Data/ARTCCs/README.md#nongateparking), [`parkingAreas`](src/Yaat.Sim/Data/ARTCCs/README.md#parkingareas).

```json
"cargoOperators": [ "FDX", "UPS" ],
"gaOperators": [ "EJA", "XOJ" ],
"nonGateParking": [ "1", "2", "FAA" ],
"parkingAreas": [ { "area": "Signature", "stands": ["SIG*"] } ]
```

### pushbackAtDiscretionStands

Marks the stands whose pushback is at the pilot's discretion, by stand name or by a prefix ending in `*`. YAAT reads the list, but no command or pilot call behaves differently for a marked stand. Details: [`pushbackAtDiscretionStands`](src/Yaat.Sim/Data/ARTCCs/README.md#pushbackatdiscretionstands).

```json
"pushbackAtDiscretionStands": [ "29", "41-*", "B*" ]
```

### exitCapacity

Limits how many aircraft may stand on an exit taxiway between two parallel runways. When the stretch is full, or too short for the arrival's length plus a stop gap behind the aircraft already on it, an arrival treats that exit as occupied and takes the next one. The `crossovers` form names a runway pair and a list of taxiways; each taxiway is one stretch shared by arrivals on both runways, counting aircraft in both directions. The entry must resolve to exactly one hold-short-to-hold-short stretch on the live map, or it is logged as an error and ignored. Details: [`exitCapacity`](src/Yaat.Sim/Data/ARTCCs/README.md#exitcapacity).

```json
"exitCapacity": [ { "runways": ["28R", "28L"], "crossovers": ["Q", "K", "T"], "maxAircraft": 2, "maxAircraftAboveCwt": 1, "cwtThreshold": "G" } ]
```

### climbOuts

What IFR traffic flies after a low approach off an instrument approach: a magnetic heading (omit it for runway heading) and an altitude in feet MSL, for one runway end or, with no `runway`, as the airport's default. With no entry it flies runway heading to field elevation plus 2,000 ft, rounded up to the next hundred. Details: [`climbOuts`](src/Yaat.Sim/Data/ARTCCs/README.md#climbouts).

```json
"climbOuts": [ { "runway": "28R", "heading": 280, "altitude": 3000, "notes": "SOP paragraph" } ]
```

### movementAreaTaxiways and nonMovementTaxilanes

Overrides YAAT's inferred verdict for a taxiway name, either way: movement area, or ramp taxilane. The verdict drives how pilots behave on ramps, tug moves and routing. Use it only for a real exception that the inference rules cannot see. A name in both lists is movement area. Details: [`movementAreaTaxiways` / `nonMovementTaxilanes`](src/Yaat.Sim/Data/ARTCCs/README.md#movementareataxiways--nonmovementtaxilanes).

You do not have to edit the JSON by hand: in a YAAT source checkout, the Airport Editor (Tools › Airport editor…) marks a taxiway Movement area or Non-movement, or tags a stand's gate area with airlines, a size and stands, in its Properties panel.

**Write sidecar** writes just these two lists, the `parkingAreas` entries it edited, the `cornerFillets` entries for corner fillet overrides and the `helipads` list into the airport's sidecar, creating the file when the airport has none and leaving every other key as it was.

Set the checkout under Settings › Ground › Sidecar checkout folder, then open a pull request with the changed file.

```json
"nonMovementTaxilanes": [ { "name": "TC", "notes": "Ramp-controlled." } ]
```

### asdexLandingTaxiways

Limits the ASDE-X safety logic's TAXIWAY LANDING alert to the taxiways your facility has configured for it. Without the list every taxiway alerts; an empty list `[]` turns the taxiway-landing alert off for the airport. Names are matched case-insensitively and a blank name is skipped with a warning. Details: [`asdexLandingTaxiways`](src/Yaat.Sim/Data/ARTCCs/README.md#asdexlandingtaxiways).

```json
"asdexLandingTaxiways": [ "A", "B" ]
```

## The other ARTCC folders

Each folder sits under `src/Yaat.Sim/Data/ARTCCs/{ARTCC}/` and is read at startup. Schemas are in [`src/Yaat.Sim/Data/ARTCCs/README.md`](src/Yaat.Sim/Data/ARTCCs/README.md).

| Folder | What it is | Effect |
|--------|------------|--------|
| `CustomFixes/` | Facility landmarks and training waypoints, each at a latitude and longitude or an FRD (anchored on a navaid, a fix or an airport's ICAO id, such as KPAO090005; a bare airport id such as PAO is not a fix), with aliases and optional spoken phrases | The alias works in `DCT`, routes and fix autocomplete, and spoken phrases map to it in speech recognition. An alias that clashes with a real fix is skipped |
| `FixPronunciations/` | Phonetic hints for fixes that are easy to mishear, and optional display names | Helps speech recognition; pilot voices speak a fix by its first pronunciation; a `displayName` also appears in operator text and pilot readbacks |
| `GatePronunciations/` | How controllers say an airport's gate and spot names, and named ground places (FBOs, ramps, bays) | Helps speech recognition. Schema: [GatePronunciations](src/Yaat.Sim/Data/ARTCCs/README.md#gatepronunciations) |
| `ProcedurePronunciations/` | How controllers say a SID, STAR or approach name | Helps speech recognition. Schema: [ProcedurePronunciations](src/Yaat.Sim/Data/ARTCCs/README.md#procedurepronunciations) |
| `InitialContactTransfers/` | When a solo-training pilot may make initial contact with the student: at handoff initiated, at handoff accepted, or with no handoff | Overrides the built-in defaults for the ARTCC, by position type or exact callsign |
| `SectorSlices/` | Sector polygons by altitude shelf, each sector's default owning position, and for a TRACON the flow rules that pick its shapes from the active runways. ZOA ships vZOA's polygons | The data behind the radar's sector label (the label itself arrives separately). No effect on aircraft or scoring. To add your ARTCC: put an `index.json` and the GeoJSON shapes in `SectorSlices/`, with the source's license as `LICENSE*.txt`. Schema and flow-rule semantics: [SectorSlices](src/Yaat.Sim/Data/ARTCCs/README.md#sectorslices) |
| `WakeDirectives/` | Local wake waivers and advisory rules | Changes Session Report scoring only; aircraft behaviour is unchanged. Add a rule only from an approved SOP or LOA |
| `Procedures/` | Verbatim CIFP records for a SID, STAR or approach the FAA dropped from the current cycle | Keeps the procedure available. Generated with `tools/stash-procedure.py`, never hand-written. It does not expire, so re-check it against the chart |
| `Odps/` | The FAA's textual obstacle departure procedures (ODPs) and VCOAs for the ARTCC's airports, one `{FAA ident}.json` each (`{FAA ident}_.json` when the ident is a reserved Windows device name such as `NUL`): legs, climbs in a holding pattern, headings, crossings, speed limits and the VCOA's crossing direction and weather minimums | `CTO ODP{runway}` and `CTO VCOA{runway}` fly them; no other command does, and one YAAT cannot fly is refused with the reason. Generated each chart cycle by `tools/odp`, never hand-written. Schema: [Odps](src/Yaat.Sim/Data/ARTCCs/README.md#odps) |
| `SurfaceTempData/` | ASDE-X and SAID temp data (restricted areas, closed areas, text) per facility, in `{FACILITY}.json` | Baseline drawings on the surface display. Export it from the client menu Tools, Export ASDE-X / SAID Temp Data |

Approach gates are computed from the CIFP, not authored: YAAT works out the distance from the final approach fix to the threshold for each approach. There is no gate file to edit. A `Procedures/` fragment feeds the computation.

## vNAS data admin settings YAAT uses

These are edited in vNAS data admin and take effect without a YAAT release (with the cache delays above). Upstream documentation is mirrored in [`docs/vnas-data-admin/`](docs/vnas-data-admin/README.md), and a full real ARTCC config is in [`docs/vnas-artcc-config-examples/zoa.json`](docs/vnas-artcc-config-examples/zoa.json).

| Group | Settings YAAT reads | What it drives |
|-------|---------------------|----------------|
| Positions | Callsign, frequency, radio name, starred, STARS TCP id, area and color set, ERAM sector id; the child facility tree (facility types) and neighboring facility ids | The position picker, the student position, radio names and frequencies, CRC session positions, track ownership; which airports are towered (an `Atct`, `AtctTracon` or `AtctRapcon` facility in the room's own, a scenario roster ARTCC's or a neighboring center's config; ids match as FAA or ICAO, `ANC` or `PANC`), which decides whether `CVA <airport>` needs a runway |
| ERAM | NAS id, neighboring STARS configurations (handoff prefix, Field E letter and format, STARS ids), conflict alert floor, ASR sites, airport single characters, position relief and emergency check lists; the ARTCC's visibility centers | Handoff prefixes, the Field E id of a handoff to a STARS facility, Mode C intruder floor, reduced-separation symbol. The check lists show in the Radar's Check List view; the airport characters and ERAM display center (the average of the visibility centers) reach the client but are not shown yet |
| STARS | Automatic consolidation, TCPs, areas (visibility center, surveillance range, underlying airports, tower lists), internal airports, lists, handoff ids, ATPA volumes, beacon code banks, scratchpad rules and 4-character scratchpad, destination display options | Airport-to-facility mapping, scope center and range, tower lists, ATPA cones, squawk pools, automatic scratchpads |
| Tower cab, ASDE-X, SAID | Aircraft visibility ceiling, tower location, video map id; ASDE-X visibility range and ceiling, fix rules, destination-as-fix; SAAB configuration | Tower cab target visibility and view center, surface display visibility and labels |
| Flight strips | Strip bays, external bays, destination airport ids, arrival strips, separate arrival and departure printers | vStrips bays, access and printing |
| TDLS | Clearance-form options: DCL operation configs, SIDs and transitions, value lists, mandatory fields, defaults | The vTDLS clearance form; `$FREQ` in a contact-info or local-info value or a transition default is filled with the student position's frequency ("CTC $FREQ FOR PUSH" reads "CTC 121.100 FOR PUSH"), left as written when the student position has no frequency; the top altitude of a bare `CVIA` (a SID transition's climb-via text "EXC MAINT n", else its initial altitude; "except" also reads EXCPT, EXCEPT, EXPT or EXP and "maintain" also MAINTAIN or MTN, and a sent PDC's Climbvia text is read the same way); an initial altitude or EXC MAINT altitude reads as "5000", "10,000", "5000FT", "5000 FT" or "FL190", with a leading MAINTAIN and a trailing period allowed, and any other text is no altitude |
| Video maps | Map list, map groups, per-TCP defaults, ids, names, tags, brightness categories | The radar video map list and defaults |
| Scenarios and weather | Scenario aircraft, starting conditions, flight plans, preset commands, generators, ATC positions, student position, minimum rating; weather profiles | Scenario loading and the weather picker. Preset commands must parse as YAAT commands; known exceptions are in [`docs/scenario-validation-known-failures.md`](docs/scenario-validation-known-failures.md) |

YAAT also supports two scenario generator types that vNAS scenarios do not have, `vfrArrivalGenerators` and `overflightGenerators`. They are YAAT extensions, set in YAAT's own generator editor, not in the vNAS scenario format.

These, with an aircraft's taxi time and RPO note, the live-session settings, the active runways, the student's lowest position and the IFR generators' on/off switches, live in a scenario sidecar, `src/Yaat.Sim/Data/ARTCCs/{ARTCC}/Scenarios/{scenario id}.json`, which the server merges into the scenario at load.

You do not write a working copy's sidecar by hand: the Scenario Editor opens each scenario merged with its sidecar and splits them again on Save, writing these settings to the sidecar kept beside the working copy on this machine (`{scenario id}.sidecar.json` in the `local` folder of the scenario store in the YAAT data folder).

A working copy made from a vNAS scenario, and a copy made by **Add the server version as a new copy**, start with a copy of the sidecar YAAT ships for that scenario id, taken once; after that the local file is the author's own.

Its General tab edits `activeRunways` (one runway list per airport), `studentLowestPosition` and `liveSession`; the lowest-position picker lists only levels up to the student position's own, and a stored value above it is ignored by the room and warned about in Checks; a save writes `activeRunways` or `studentLowestPosition` only when it changed, and clearing one removes its key. Scenario authoring never uses the Sidecar checkout folder setting, which is the Airport Editor's alone.

Test in Room runs the editor's sidecar in place of the server's bundled one, and Duplicate copies the source copy's local sidecar to the new id (an import under a new id copies none). To share a scenario with its sidecar, **Export JSON** of a copy that has one writes a zip of the scenario and its sidecar, and **Import** reads it back, storing the sidecar in the `local` folder beside the new copy.

YAAT reads these fields but does nothing with them, so changing them has no effect: STARS `configurationPlans`, `terminalSectors`, `impliedCompoundCommands`, `rnavPatterns`, `rpcs`, `recatEnabled`, `ssaAirports`, `ldbBeaconCodesInhibited`, `pdbGroundSpeedInhibited`, `displayRequestedAltInFdb`, `useVfrPositionSymbol`; ASDE-X `defaultRotation`, `defaultZoomRange`, `runwayConfigurations[].holdShortRunwayPairs`; `defaultPositionId`; flight strips `displayBarcodes` and `lockSeparators`.

This list comes from a search for readers of each field name, so a field read indirectly would not appear.

Fix, airway and airport positions (NavData) and aircraft specifications come from vNAS configuration and the FAA, not from your ARTCC's data admin; a change to those goes to vNAS.

## Not for ARTCC staff

These are maintained by the YAAT maintainers and are not facility-specific:

- **Aircraft profile overrides** (`src/Yaat.Sim/Data/AircraftProfileOverrides.json`): per-type performance corrections, global to every facility, backed by POH or AFM figures. If a type flies visibly wrong, report it with the source numbers; see [`docs/aircraft-performance.md`](docs/aircraft-performance.md).
- **FacilityOps** (`src/Yaat.Sim/Data/FacilityOps/`): the facility SOP's runway configurations, used by the controller AI. Staff supply the SOP; a maintainer authors the file, because the schema is strict and a bad runway id stops the server. See [`docs/facility-ops-knowledge.md`](docs/facility-ops-knowledge.md).
- **Generated data**: airline fleets, airport airlines, minimum vectoring altitudes (MVA), military routes, airspace boundaries and the precompute cache are rebuilt by scripts from FAA and other sources. A wrong value is a data-source issue: file an issue instead of editing.

## Submitting a change

Anyone with a GitHub account can propose a change to the ARTCC folders. A pull request that only touches `src/Yaat.Sim/Data/ARTCCs/` and `CHANGELOG.md` doesn't need an issue assigned to you first, unlike code changes ([Pull requests from outside contributors](CONTRIBUTING.md#pull-requests-from-outside-contributors)).

1. Fork [leftos/yaat](https://github.com/leftos/yaat) and create a branch.
2. Edit or add the file under `src/Yaat.Sim/Data/ARTCCs/{ARTCC}/...`, following the schema in [`src/Yaat.Sim/Data/ARTCCs/README.md`](src/Yaat.Sim/Data/ARTCCs/README.md). Cite the SOP, LOA or facility directive in the entry's `notes`.
3. Run the sidecar tests: `dotnet test -- --filter-class "*Sidecar*"` for airport sidecars, and `--filter-class "*.CustomFixTests"` or `--filter-class "*.FixPronunciationTests"` for those folders. The tests check the shipped files, but a mistyped value can still load with only a log warning, so also run YAAT with your edit and read the log.
4. Open a pull request with the template: link the issue as `Refs #N` (not `Closes`), describe the test plan, and add a bullet to `CHANGELOG.md` under `## Unreleased`.

Load warnings are written only to the client log (`%LOCALAPPDATA%/yaat/yaat-client.log`) and the server log (`yaat-server.log`); nothing appears in the UI. A skipped entry is therefore easy to miss, so search the log for `Airport sidecar:` after loading the airport. Because the files ship inside the installer and the server image, your change reaches users with the next YAAT release and server deploy.

If you cannot build YAAT, open an issue instead, with the SOP or LOA text and the airport, and a maintainer can write the entry.

## Glossary

- **ADW (Arrival/Departure Window)**: A facility-published range along a landing runway's final approach course that protects an arrival's missed approach from a converging departure; YAAT only draws its ends.
- **CIFP**: The FAA's Coded Instrument Flight Procedures data, the source of SIDs, STARs and approaches.
- **CWT (Consolidated Wake Turbulence)**: The FAA wake category letters A to I, A heaviest.
- **Facility Engineer**: The vNAS data admin role that edits a facility's configuration, maps and scenarios.
- **FRD (Fix-Radial-Distance)**: A point given as a fix, a three-digit radial and a three-digit distance, such as `OAK090010`.
- **Movement area**: Taxiways and runways under ATC control, as opposed to ramp taxilanes; YAAT infers it from taxiway names unless a sidecar overrides it.
- **ODP (Obstacle Departure Procedure)**: The FAA's takeoff obstacle clearance procedure for a runway, from the textual takeoff minimums; `CTO ODP{runway}` flies it from the airport's `Odps/` file.
- **Sector slice**: One vertical layer of an ARTCC or TRACON sector's airspace: a polygon with a floor and a ceiling, owned by a vNAS position; a TRACON sector's shape can change with the runway flow.
- **Sidecar**: A JSON file in this repository, beside the vNAS airport map, that adds per-airport ground rules the map cannot express.
- **TCP (Terminal Control Position)**: A STARS position identifier that owns tracks, such as `1A`.
- **VCOA (Visual Climb Over the Airport)**: An obstacle departure option: climb in visual conditions over the airport to a published altitude, then proceed on course; `CTO VCOA{runway}` flies it.
