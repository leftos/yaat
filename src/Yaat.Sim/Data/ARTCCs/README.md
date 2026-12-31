# Per-ARTCC user-submitted data

Each ARTCC sits at the top level; categories of user-submitted data live underneath:

```
ARTCCs/
  ZOA/
    CustomFixes/
      oak-landmarks.json
    FixPronunciations/
      ambiguous.json
      visual.json
    GatePronunciations/
    ProcedurePronunciations/
      zoa.json
    Airports/
      oak.json
    Scenarios/
    InitialContactTransfers/
      zoa-initial-contact-transfers.json
    SectorSlices/
      index.json
      LICENSE-vzoa.txt
      center/south/10.geojson
      tracon/fat/fatn-friant.geojson
    WakeDirectives/
      oak-wake-directives.json
    Procedures/
      koak-nimi.cifp
    Odps/
      MER.json
      NUL_.json
    SurfaceTempData/
      SFO.json
  ZMA/
    Airports/
      fll.json
```

Each loader scans `ARTCCs/*/{Category}/*.json` (`Procedures/` uses `*.cifp`; `Odps/` is read by `OdpLoader` as `{FAA ident}.json` (`{FAA ident}_.json` for a reserved Windows device name) and each file on its airport's first lookup; `SurfaceTempData/` is looked up by facility id rather than scanned; `SectorSlices/` reads its one `index.json` and the `.geojson` files it names). Files whose category folder doesn't match the loader are ignored — `Data/ARTCCs/ZOA/CustomFixes/foo.json` is read by `CustomFixLoader`, not by `AirportSidecarLoader`.

The categories below describe the JSON schema for each. None are required; an ARTCC folder may contain any subset.

---

## CustomFixes

Custom fix/landmark definitions that supplement the standard NavData from VNAS — facility-specific reference points, training waypoints, local landmarks.

Each file is a JSON array of fix definitions. Position is specified via either `lat`/`lon` or `frd` (not both).

### Lat/Lon format

```json
[
  {
    "name": "San Mateo Bridge Toll Plaza",
    "aliases": ["VP915", "TOLLPLAZA"],
    "lat": 37.61814825135482,
    "lon": -122.15262493420477
  }
]
```

### FRD (Fix-Radial-Distance) format

```json
[
  {
    "name": "10nm East of OAK",
    "aliases": ["OAK10E"],
    "frd": "OAK090010"
  }
]
```

FRD strings follow the format `{FIX}{radial:3}{distance:3}` — e.g., `OAK090010` means the OAK VOR, 090 radial, 10nm. The fix name is resolved against NavData at load time.

### Field reference

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `name` | string | Yes | Display name (informational) |
| `aliases` | string[] | Yes (min 1) | Identifiers for fix lookup. First alias is primary. |
| `lat` | number | If no `frd` | Latitude in decimal degrees (WGS84) |
| `lon` | number | If no `frd` | Longitude in decimal degrees (WGS84) |
| `frd` | string | If no `lat`/`lon` | Fix-Radial-Distance reference |
| `spokenPatterns` | string[] | No | Natural-language phrases for speech recognition |

### Speech recognition patterns

Custom fixes often have verbose multi-word names that controllers say naturally on the radio — "direct to the runway 30 numbers", "proceed to the toll plaza". The speech recognition pipeline can't pick these up through the normal `{fix}` rule capture because that only matches a single token. Adding a `spokenPatterns` array lets the pipeline collapse the multi-word phrase to the canonical alias before rule matching runs.

```json
{
  "name": "Oakland Runway 30 Numbers",
  "aliases": ["OAK30NUM"],
  "spokenPatterns": [
    "runway 30 numbers",
    "the runway 30 numbers",
    "oakland runway 30 numbers",
    "30 numbers"
  ],
  "lat": 37.70208081559119,
  "lon": -122.21521095379472
}
```

#### Pattern guidelines

- **Write numbers as digits.** The phraseology normalizer converts spoken numbers ("three zero") to digit form ("30") before custom-fix matching runs. Patterns must match the post-normalization tokens.
- **Include natural prefixed variants** like "the ..." and airport-prefixed forms like "oakland ...". Each variant is matched independently — longest match wins when multiple patterns overlap.
- **Keep patterns distinctive.** A pattern like "the approach" or "final" would collide with existing phraseology and swallow tokens that belong to real rules. Prefer compound phrases that are unambiguous to the specific fix.
- **Case is ignored.** Patterns are lowercased at load time and matched case-insensitively against normalized tokens.
- **One alias per pattern.** The first alias in the `aliases` array is used as the canonical form. If you need multiple aliases to have speech patterns, add the patterns to the entry with the primary alias.

When matched, the spoken phrase is replaced with the canonical alias as a single token. Downstream `{fix}` rule captures (e.g. `direct to {fix}`) see `OAK30NUM` and produce `DCT OAK30NUM` in the command input.

---

## FixPronunciations

Phonetic pronunciation hints for fixes whose spelling invites mispronunciation. A hint's forms are heard as the fix: a transcript that holds one collapses to the fix name, which `PhoneticFixMatcher` also normalizes, so downstream code sees the same `MapResult`.

The same forms feed the speech-to-text context layer, which hears a fix by every pronunciation, and solo pilot speech, which says a fix by its first pronunciation (`PhraseologyVerbalizer.SpellFix`).

Each file is a JSON array of pronunciation entries. Use lowercase space-separated phonetic spellings: "see rah", not "SEE-RAH" or "seerah".

```json
[
  {
    "fix": "SYRAH",
    "pronunciations": ["see rah"]
  },
  {
    "fix": "CEPIN",
    "pronunciations": ["seppin"]
  }
]
```

- `fix` — canonical fix name (case-insensitive; stored uppercase internally).
- `pronunciations` — array of phonetic variants. Multiple entries are useful for regional pronunciation differences (e.g., `["see rah", "sih rah"]`).
- `displayName` — optional human-readable name (e.g. `"Oakland Coliseum"` for `VPCOL`). Only an entry with a `displayName` shows in operator-facing text and pilot readbacks; a phonetic-only entry stays hidden from the display. An entry is skipped only when it has neither `pronunciations` nor a `displayName`.
- `generated` — optional, default `false`. Written as `true` by `tools/generate-speech-lexicon.py apply` on the model-proposed entries it creates. A generated one-word form is not a transcript collapse pattern: it still reaches pilot speech and the speech-to-text context, but "city" in a transcript stays "city". A generated multi-word form collapses as usual. Removing the flag once a human has checked the entry restores normal collapse.

### When to add a hint

Add a hint only when the recognizer is likely to misrecognize the fix name:

- The spelling is non-obvious (`SYRAH` → "sigh-rah" vs "see-rah").
- The canonical spelling looks like an unrelated common word (`NIKLZ` → "nickels").
- The fix is made-up letters with no natural reading.

Don't add hints for fixes whose spelling already decodes naturally.

---

## GatePronunciations

How controllers say an airport's gate and spot names, and the **named ground places** (FBOs, ramps, bays: "Signature", "Kaiser", "Super Bay") they name instead of a stand. One file per airport, scoped by `airportId` (ICAO or FAA: `KOAK` and `OAK` are the same airport).

```json
{
  "airportId": "KOAK",
  "gates": [ { "name": "SIG1", "pronunciations": ["signature one"] } ],
  "spots": [ { "name": "6B", "pronunciations": ["six bravo"] } ],
  "places": [ { "name": "SIGNATURE", "pronunciations": ["signature", "signature ramp"], "stands": ["SIG*"], "notes": "Signature FBO ramp." } ]
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `airportId` | string | Yes | The airport, ICAO or FAA form |
| `gates[].name` | string | Yes | Layout gate (parking) name, any case |
| `gates[].pronunciations` | string[] | Yes (≥1) | Spoken forms, lowercase words |
| `spots[].name` | string | Yes | Layout spot name, any case |
| `spots[].pronunciations` | string[] | Yes (≥1) | Spoken forms |
| `places[].name` | string | Yes | The place's name; it becomes the landmark's value (`KOAK/SIGNATURE`) |
| `places[].pronunciations` | string[] | Yes (≥1) | Spoken forms |
| `places[].stands` | string[] | No | The layout stands the place covers, exact names or a prefix ending in `*`. Informational: nothing reads it |
| `places[].notes` | string | No | Informational only |

Names and stand patterns are trimmed and upper-cased, pronunciations trimmed. Skipped with a warning: a file that does not parse or is `null`; a whole file whose `airportId` is blank; an entry whose name is blank; an entry with no non-blank pronunciation (blank pronunciations are dropped first); a stand pattern that is blank or has a `*` anywhere but at its end (the pattern alone is dropped, the place keeps the rest).

Files load in the ordinal order of their full path. Several files for one airport merge: a later file appends its forms to a gate or spot already named, and a place named again (case ignored) gains the later file's pronunciations and stands; a form already present is not added twice.

Who reads them: gate and spot forms reach the speech-to-text context only (`ContextEntityFactory.GroundEntities` adds "gate p", "parking p" and the bare form for a gate, "spot p" and the bare form for a spot, the bare form only when the layout name has a letter and the form is not a taxiway's bare form); pilot speech never says them. Each place becomes a speech-to-text landmark (`AirportContextBuilder.Build`), whether or not the airport's layout is loaded; a caller-supplied landmark with the same value wins.

---

## ProcedurePronunciations

The spoken base name of a SID or STAR whose CIFP code is a truncated name: `NIMI` is "nimitz", so `NIMI5` is said "nimitz five". Each file is a JSON array:

```json
[ { "procedure": "NIMI", "pronunciations": ["nimitz"] } ]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `procedure` | string | Yes | The base name: letters only, without the version digits (`NIMI`, not `NIMI5`), any case |
| `pronunciations` | string[] | Yes (≥1) | Spoken forms of the base name, lowercase words |

Skipped with a warning: a file that does not parse or is `null`; an entry whose `procedure` is blank or contains a digit; an entry with no non-blank pronunciation. Files load in the ordinal order of their full path, and a base name in several entries gathers every form, in load order.

Who reads them: pilot speech says the first pronunciation followed by the version (`PhraseologyVerbalizer.ProcedureName`, used in descend-via and climb-via check-ins); a base name without one is spelled like a fix. The speech-to-text context hears every pronunciation with the version, alone and with "departure" or "arrival", before the code-spelled form ("nimi five"), which it keeps.

---

## Airports

The unified per-airport ground sidecar. One JSON file per airport (`Airports/{airport}.json`) carrying every per-airport ground-routing override. Each file is scoped to one airport via `airportId` (ICAO or FAA — `KOAK` and `OAK` both match). All sections are optional; a file may carry any subset. Multiple files for the same airport are merged, in the load order given under [`standDeparture`](#standdeparture): for a per-name entry (a stand's `standDeparture`, a runway end's exit direction) the last file wins.

```json
{
  "airportId": "KOAK",
  "avoidTaxiways": [
    { "name": "S", "notes": "Perimeter/cargo ramp lead; not used for routine auto-taxi." }
  ],
  "taxiRoutes": [
    { "name": "TERMINAL to 30", "path": "T U W", "destinationRunway": "30", "tags": ["dep", "30"] }
  ]
}
```

Restart YAAT to pick up edits to these JSONs.

### `avoidTaxiways`

Taxiways the **automatic** pathfinder should avoid in route suggestions — the routes generated for the right-click "taxi to…" menu, `TAXIAUTO`/`TAXIALL`, the auto-extension of an explicit path into a parking, and any other auto-route. Use this where a taxiway is technically usable but locally undesirable for routine routing (e.g. a perimeter/cargo lead such as taxiway S at OAK).

The avoidance is **strict but not absolute**: an avoided taxiway is never used when any avoiding route to the destination exists, but it *is* used when the destination is only reachable through it (e.g. parking spots that hang off it). Explicit controller commands that name the taxiway — `TAXI S …` — are obeyed verbatim and never re-routed.

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `avoidTaxiways[].name` | string | Yes | Taxiway name to avoid, matched case-insensitively against the route's taxiway names |
| `avoidTaxiways[].notes` | string | No | Human-readable rationale (SOP reference, condition). Informational only |

Names are case-insensitive and de-duplicated per file. An entry with a blank name is skipped with a warning.

### `taxiRoutes`

Per-airport preset taxi routes surfaced in the right-click "Preset taxi route" submenu on the ground view. Each preset is a one-click shortcut for an SOP-aligned `TAXI` command — useful where the auto-router doesn't follow local best practice. The `path` is whatever you'd type after `TAXI` in the command bar.

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `taxiRoutes[].name` | string | Yes | Display name in the menu |
| `taxiRoutes[].path` | string | Yes | Whitespace-separated taxiway names |
| `taxiRoutes[].destinationRunway` | string | No | Runway hold-short (e.g. `"10R"`) |
| `taxiRoutes[].destinationParking` | string | No | Parking destination (e.g. `"G7"`) |
| `taxiRoutes[].destinationSpot` | string | No | Spot destination |
| `taxiRoutes[].tags` | string[] | No | Reserved for future menu filtering |

At most one of the three `destination*` fields may be set on a single route. Routes whose path can't be walked from the aircraft's current position are silently dropped from the menu — so a KOAK route won't surface when right-clicking an aircraft at KSFO.

### `implicitConnectors`

Short named connector taxiways that should be treated as authorized **only when the controller's cleared sequence places their two `between` taxiways adjacent**. A connector like SFO's `LF` is a letter-only taxiway, so by default a `TAXI L F` that bridges L and F via LF draws an "unauthorized taxiway" penalty/warning even though LF is the obvious connector. Listing it here authorizes it contextually — for `TAXI L F` (and `TAXI F L`) but not for `TAXI L A F`.

```json
"implicitConnectors": [
  { "connector": "LF", "between": ["L", "F"], "notes": "LF bridges L and F." }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `implicitConnectors[].connector` | string | Yes | Connector taxiway name to authorize, e.g. `"LF"` |
| `implicitConnectors[].between` | string[] | Yes | Exactly two taxiway names the connector bridges (unordered) |
| `implicitConnectors[].notes` | string | No | Human-readable rationale. Informational only |

Authorization is scoped to explicit `TAXI` clearances (it has no effect on auto-routes). Names are case-insensitive. An entry whose `between` is not exactly two non-blank names is skipped with a warning.

### `crossingPairs`

Two taxiways that face each other across a runway, declared a crossing of it from the airport diagram.

A clearance naming them adjacent (`TAXI A2 C2` or `TAXI C2 A2`) then holds short at the first taxiway's entry bar, runs along the runway centreline between the two joins (at most 300 ft) and turns onto the other, provided the aircraft can make the turn from the runway onto the second taxiway: a type whose turn limit forbids it (a B738 onto KCOS C2, a 150° reversal onto the high-speed exit) refuses `Unable, can't make the turn from A2 onto C2, request taxi instructions`.

Without the declaration the pathfinder refuses such a pair when either taxiway meets the runway less than 60° off its line (a high-speed exit), since it cannot tell a crossing from a reversal onto the runway; the declaration waives that one test. The example is hypothetical: YAAT ships no declaration, and KCOS A2/C2 across 17R/35L, where C2 is a 30° high-speed exit, refuses `Unable, A2 and C2 do not connect, request taxi instructions` until an ARTCC declares it.

```json
"crossingPairs": [
  { "taxiways": ["A2", "C2"], "runway": "17R/35L", "notes": "A2 and C2 face each other across 17R/35L." }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `crossingPairs[].taxiways` | string[] | Yes | Exactly two distinct taxiway names (unordered) |
| `crossingPairs[].runway` | string | Yes | The runway they cross, both ends as the layout names it, e.g. `"17R/35L"` |
| `crossingPairs[].notes` | string | No | Human-readable rationale. Informational only |

The declaration waives only the oblique-join rule: the two taxiways must still join the runway from opposite sides, within the offset-crossing bound (300 ft along the runway), with no square crossing already available. Names are case-insensitive. An entry whose `taxiways` are not two distinct non-blank names, whose `runway` is missing, or whose `runway` does not name both ends (`17R` alone, or three ends) is skipped with a warning.

### `oneWayEdges`

Taxiway segments that may only be taxied in one direction. Each constraint is an ordered `path` of waypoints; the **allowed travel direction is the order of the path** (first → last). `point` is `[lon, lat]` (GeoJSON order — copy-pasteable straight from the airport map), and `taxiway` is the taxiway you *expect* that vertex to land on (a validation hint — a warning is logged if a future map shifts the vertex off it).

```json
"oneWayEdges": [
  {
    "notes": "Taxiway A one-way NE-bound between the T9 crossing and the B-row",
    "block": "reverse",
    "path": [
      { "point": [-122.392652, 37.619842], "taxiway": "A" },
      { "point": [-122.392258, 37.620439], "taxiway": "A" }
    ]
  }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `oneWayEdges[].path` | object[] | Yes (≥2) | Ordered waypoints; allowed direction is first → last |
| `oneWayEdges[].path[].point` | number[2] | Yes | `[lon, lat]` of the vertex (GeoJSON order) |
| `oneWayEdges[].path[].taxiway` | string | No | Expected taxiway at this vertex (validation hint) |
| `oneWayEdges[].block` | string | No | `"reverse"` (default — one-way, forbid against-order) or `"both"` (closed segment / forbidden turn) |
| `oneWayEdges[].exemptWakeClasses` | string[] | No | Wake classes the constraint does not bind: `Small`, `Large`, `Heavy`, `Super` (case-insensitive). Absent, `null` or empty binds every aircraft. An unknown name is skipped with a warning; a list naming all four classes is kept but warned about, since the constraint then never applies |
| `oneWayEdges[].notes` | string | No | Human-readable rationale. Informational only |

Each waypoint is snapped to the nearest graph node; consecutive waypoints that are directly connected forbid that one edge, while two endpoints on the same taxiway have the whole span between them filled by a taxiway-restricted search. Consecutive waypoints **need not share a taxiway**, so the same construct expresses one-way transitions and forbidden turns across a junction; a path of N points traces a curve.

**Wake-class exemptions.** The pathfinder resolves the constraints per wake class: an aircraft whose class (from its type) is in `exemptWakeClasses` is not bound by that entry. A search with no aircraft behind it (the runway-exit walk, LayoutInspector, client-side route fallbacks) resolves them as `Large`.

Two entries over the same span combine: a `"reverse"` entry sets the one-way direction for most traffic, and a `"block": "both"` entry exempting every class but one closes the span to that one class. SFO's Terminal 1 south ramp uses both patterns:

```json
"oneWayEdges": [
  { "notes": "M1 ramp portion one-way inbound (NW); supers use M1 both ways", "block": "reverse", "exemptWakeClasses": ["Super"], "path": [ ... ] },
  { "notes": "M2 one-way outbound (SE)", "block": "reverse", "path": [ ... ] },
  { "notes": "M2 closed to supers both ways", "block": "both", "exemptWakeClasses": ["Small", "Large", "Heavy"], "path": [ ... ] }
]
```

**Enforcement.** Auto-routing (`TAXIAUTO`, right-click "taxi to…") never travels a one-way the wrong way — except, like avoided taxiways, when a destination is *only* reachable against it, in which case the route resolves with a warning. An explicit `TAXI` clearance that names the wrong-way taxiway is honored but flagged with a "Taxiing X against one-way direction" warning.

One-way taxiway restrictions are **local SOP / facility conventions** — they are not codified in FAA 7110.65. Author them from an ARTCC-approved SOP or LOA, not from a regulation reference.

### `adw`

Arrival/Departure Windows — one of the facility-directive aids 7110.65 §3-9-9.b permits in lieu of applying
the §3-9-8 intersecting-runway provisions, where converging centerlines cross within 1 NM of a departure
end. The window protects the arrival's missed approach from the converging departure; it does **not**
change IFR separation standards. Each entry is one published window for one arrival/departure runway pair.
YAAT draws the two ends of the window as reference marks in ground view and does nothing else with them:
no separation logic, no pilot behavior, no scoring.

```json
"adw": [
  {
    "arrivalRunway": "26R",
    "departureRunway": "30",
    "outerNm": 2.7,
    "innerNm": -0.1,
    "notes": "ZMA D11 Miami ATCT SOP 3-9.F — published as one row for arrivals 26L/26R."
  }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `adw[].arrivalRunway` | string | Yes | Landing runway end the window is measured along, e.g. `"26R"`. Zero-pad-normalized at load, so `"9"` and `"09"` are the same end |
| `adw[].departureRunway` | string | Yes | The converging runway end whose takeoff roll this window gates |
| `adw[].outerNm` | number | Yes | Outer range in nm from the landing threshold, outbound along the final approach course |
| `adw[].innerNm` | number | Yes | Inner range in nm from the same threshold; **negative means past the threshold, on the runway** |
| `adw[].notes` | string | No | The facility directive this window is published in. Informational, but do not author an entry without one |

Both ranges are signed against the outbound (final approach course) direction, so `2.7 / -0.1` reads as
"from 0.1 nm down the runway out to 2.7 nm on final". `outerNm` must be positive and exceed `innerNm`, the
two runways must differ, and both ranges must be within ±15 nm; an entry that fails any check is skipped
with a warning.

The origin is the **displaced** landing threshold — the airport map's runway LineString endpoints are
pavement ends, and the map's `threshold` property (e.g. `"0 - 957"`) is applied before the ranges are
measured. That matters: KMIA RWY 30's 957 ft displacement is larger than its own inner offsets. It also
means an entry is only as good as vNAS's displacement value; nothing here can detect a wrong one.

The final approach course is taken as the runway centerline bearing. That is exact for a straight-in
approach and wrong for an offset one — a 3° LDA offset displaces the true outer point ~860 ft laterally at
2.7 nm, a 10° offset ~2,850 ft. Every published ADW to date is on a straight-in; if one ever isn't, the
course needs to come from the procedure, not the pavement.

A published row covering two arrival runways (`"Arriving Runway 26L/26R"`) becomes **one entry per arrival
runway** — the geometry is per-runway.

ADWs are **facility-directive data**, not something to derive from runway geometry. Author them only from an
ARTCC-approved SOP or facility directive, and cite it in `notes`. The marks themselves carry no
applicability conditions, so anyone reading them should know the directive's own limits — at KMIA those are
1,000 ft ceiling / 3 SM visibility, arrivals between 120 and 170 kt groundspeed entering the window, and no
intersection departures while ADW is in use.

Worked example: [`ZMA/Airports/mia.json`](ZMA/Airports/mia.json).

### `exitDirections`

Default exit (turn-off) direction overrides, one per landing runway **end**. The airport map's
`turnoff` property carries a single value per physical runway and YAAT derives the reciprocal end by
flipping it — both landing directions vacate toward the same physical side. Where that assumption is
wrong (KMIA authors `turnoff: left` on `8L - 26R`, so 8L arrivals correctly vacate left but 26R
arrivals get the flipped right, while the facility wants 26R left too), this section pins the side
for a specific end without touching the other one.

```json
"exitDirections": [
  { "runway": "26R", "side": "left", "notes": "MIA facility request — 26R arrivals vacate left." }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `exitDirections[].runway` | string | Yes | Landing runway end the override applies to, e.g. `"26R"`. Zero-pad-normalized at load, so `"9"` and `"09"` are the same end |
| `exitDirections[].side` | string | Yes | `"left"` or `"right"`, relative to the landing aircraft's nose at rollout |
| `exitDirections[].arrivalClass` | string | No | `"ga"` or `"cargo"`: the entry applies only to that class of arrival. Absent, it applies to every arrival. A classed entry beats a class-less one for the same end |
| `exitDirections[].notes` | string | No | Facility rationale (SOP reference, request provenance). Informational only |

An override beats both the map-authored `turnoff` and the layout heuristics (high-speed exits,
parking proximity). It only sets the **default**: an explicit `EL`/`ER`/`EXIT` command on an
aircraft still wins, and when no exit on the overridden side can be reached, the exit search still
falls back to the other side rather than rolling out forever. An entry with a blank runway, a side
other than `left`/`right` or a class other than `ga`/`cargo` is skipped with a warning; a duplicate
runway and class within one file warns and the last entry wins.

An arrival's class is `cargo` when its three-letter operator is in the file's `cargoOperators` (judged first), and `ga` when its callsign is a registration (an N-number such as `N377L`, or 4-6 letters for a foreign registration without a hyphen) or its operator is in the file's `gaOperators` (e.g. `EJA`, `XOJ`). An airline or other unlisted operator is neither and keeps the runway's default side. A classed entry's side is a rule, not a preference: the aircraft slows and takes a 90° exit on that side even where the only high-speed exits are on the other (SFO 28R heavy cargo takes D).

An arrival whose flight-plan remarks name where it parks (`/V/ GATE F14, 28R`, `/V/ PARKING SIGNATURE, 28R`, `PARKING AT CUTTER`) exits toward that parking instead, ahead of every `exitDirections` entry. The side is the side of the landing runway the stand (any airport) or `parkingAreas` area lies on, measured from the threshold along the true heading; an area is the centroid of its stands, and parking within 250 ft of the extended centreline gives no side. An unknown stand falls to the area, then to the class entry, then to the runway default.

### `cargoOperators`

Three-letter ICAO operator codes whose arrivals count as `cargo` for an `exitDirections` entry.

```json
"cargoOperators": [ "FDX", "UPS", "DHK" ]
```

Codes are trimmed, upper-cased and de-duplicated; an entry that is not three letters warns and is skipped.

### `gaOperators`

Three-letter ICAO operator codes, typically bizjet and fractional operators, whose arrivals count as `ga` alongside registration callsigns. It decides both the `ga` exit side and the arrival parking pool: a listed operator parks off the gates, like a registration.

```json
"gaOperators": [ "EJA", "LXJ", "XOJ" ]
```

Codes are trimmed, upper-cased and de-duplicated; an entry that is not three letters warns and is skipped.

### `nonGateParking`

Layout stand names that are never arrival parking: runway and terminal markers a layout draws as parking nodes, and layout placeholders.

```json
"nonGateParking": [ "1", "2", "3", "4", "FAA", "GA", "TEXT" ]
```

Names are trimmed, upper-cased and de-duplicated; a blank entry warns (`nonGateParking[<i>] is blank, skipping`) and is skipped. The list applies only to an arrival's parking pick from the layout, for airline and general-aviation arrivals alike; a stand named by a `parkingAreas` entry and `TAXI … @GATE` are unaffected. A general-aviation arrival whose pool is then empty picks nothing and does not fall back to an airline gate: it calls clear of the runway and asks for taxi to parking with no spot named. SMF and FLL list their markers.

### `pushbackAtDiscretionStands`

Stands whose pushback is at the pilot's discretion: layout stand names, or prefixes ending in `*`.

```json
"pushbackAtDiscretionStands": [ "29", "41-*", "B*" ]
```

Patterns are trimmed, upper-cased and de-duplicated and match stand names case-insensitively; two files for one airport union their lists. A blank entry (`pushbackAtDiscretionStands[<i>] is blank, skipping`) or a `*` anywhere but at the end (`pushbackAtDiscretionStands[<i>] may only have a '*' at its end, skipping`) warns and is skipped.

`PushbackDiscretion.AppliesTo` answers true only for an aircraft still on a marked parking stand of its layout. No command or pilot call asks it, so the list changes nothing a user hears. OAK and SFO carry lists.

### `helipads`

Map `parking` points YAAT builds as helipads, for a map that ATCTrainer also loads and so cannot use the `helipad` type.

```json
"helipads": [ "H1", "H2" ]
```

Names are trimmed, upper-cased and de-duplicated; a blank entry warns (`helipads[<i>] is blank, skipping`) and is skipped. A listed name matches `parking` features case-insensitively, and the layout build makes each a helipad exactly as a `helipad` feature: larger connection radius, `PUSH` reads back "helipad", and it is never arrival parking. A name that matches no parking feature logs `Sidecar helipad {Name} at {AirportId} names no parking feature; ignored`.

The Airport Editor writes the list: tick **Helipad (YAAT sidecar)** on a selected parking and press Write sidecar (the checkout and file rules are those of `movementAreaTaxiways` below). A newly listed name joins the end, an unticked one leaves, and a changed list is rewritten on one line. A `helipads` value that is not a list leaves the file untouched. The layout build reads the list, so a change stales the airport's precompute-cache entry.

### `parkingAreas`

Parking areas a flight-plan remark may name instead of a stand (`/V/ PARKING SIGNATURE, 28R`), each with the layout stands it covers.

```json
"parkingAreas": [
  { "area": "Signature", "stands": ["SIG*"], "notes": "Signature FBO ramp." },
  { "area": "Plot {n}", "stands": ["{n}-*"], "notes": "Plot 9 is 9-3 to 9-9B." }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `parkingAreas[].area` | string | Yes | The area as remarks name it; case and spaces are ignored. `{n}` stands for a number the remark gives (`Plot {n}` matches `PLOT 9`) |
| `parkingAreas[].stands` | string[] | Yes | Layout stand names the area covers: exact names, or a prefix ending in `*`. `{n}` carries the remark's number into the pattern |
| `parkingAreas[].maxAdg` | string | No | The largest Airplane Design Group the area's stands take, `"I"` to `"VI"`. Replaces YAAT's estimate from the layout's stand spacing for those stands, above or below it. The Airport Editor's Gate area section sets it (`Not set: YAAT estimates it from the stand spacing` writes no key) |
| `parkingAreas[].airlines` | string[] | No | Three-letter ICAO operator codes that park in the area, trimmed, upper-cased and de-duplicated, in file order. The scenario editor's gate ranking (`GateRanking.Rank`) prefers the area for these airlines and leaves it out for others; a regional carrier flying for a mainline airline (SKW, ENY, RPA) needs its own code in the list, since the match is on the callsign's own operator. An untagged area takes any airline. The Airport Editor's Gate area section edits the list, checking each code (three ASCII letters; IATA codes refused; an unknown code warned about) |
| `parkingAreas[].notes` | string | No | Informational only |

The Airport Editor writes entries here: select a stand, set its Gate area section's airlines, size and stands, and press Write sidecar (the checkout and file rules are those of `movementAreaTaxiways` below). Only an entry it edited is re-serialized (its string lists on one line, its other keys, `notes` included, kept); a new area is appended at the end, an area left with no stands is deleted, and every other entry keeps its bytes. An entry the loader skips as invalid is kept as it is. A `parkingAreas` value that is not a list leaves the file untouched.

An entry with a blank area, no stands, a blank stand, a `*` anywhere but at a stand's end, or a `{n}` in a stand whose area has none warns and is skipped. A `maxAdg` that is not I to VI warns and is ignored: the area loads without it. An `airlines` code that is not three letters warns (`airlines[<j>] '<code>' is not a three-letter operator, skipping`) and is skipped: the area still loads. The first matching area wins; an area no entry matches gives no side. `TAXI … @GATE` and `TAXIAUTO @GATE` with an area-only remark use the same match to pick a free stand in the area that fits the aircraft type (the whole area when none fits); an area no entry matches, or one whose stands are all taken, refuses the command.

SFO sends GA and cargo arrivals on 28L and 28R out to the right. West-field cargo plots (2, 6, 9, 11, 12) lie left of both, so authors give them a parking remark.

### `exitCapacity`

How many aircraft may stand at once on an exit taxiway between two parallel runways: the stretch of the taxiway from one runway's exit hold-short to the parallel runway's hold-short reached along it. When that stretch is full, an arrival treats the exit as occupied and takes the next one. The behaviour, and what counts as an occupant, is in [`docs/landing-and-runway-exit.md`](../../../../docs/landing-and-runway-exit.md#exit-capacity-between-parallel-runways).

An entry takes one of two forms. The one-runway form (`runway` and `taxiway`) governs arrivals on that runway only. The crossovers form (`runways` and `crossovers`) governs each listed taxiway as one stretch shared by arrivals on both runways: every ground aircraft on it counts, whichever direction it travels and whichever form's rule is in force.

```json
"exitCapacity": [
  { "runway": "28R", "taxiway": "T", "maxAircraft": 2, "maxAircraftAboveCwt": 1, "cwtThreshold": "G" },
  { "runways": ["28R", "28L"], "crossovers": ["Q", "K", "D"], "maxAircraft": 2, "maxAircraftAboveCwt": 1, "cwtThreshold": "G" }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `exitCapacity[].runway` | string | One-runway form | Landing runway end the rule governs, e.g. `"28R"`. Zero-pad-normalized at load |
| `exitCapacity[].taxiway` | string | One-runway form | Exit taxiway that leads from `runway`'s hold-short to the parallel runway's |
| `exitCapacity[].runways` | string[] | Crossovers form | The two parallel runway ends the crossovers join, e.g. `["28R", "28L"]`. Exactly two, distinct after normalization |
| `exitCapacity[].crossovers` | string[] | Crossovers form | Taxiways that each run as one shared stretch from one runway's hold-short to the other's. At least one; none blank, none repeated. Each is a rule of its own with the limits below |
| `exitCapacity[].maxAircraft` | int | Yes | Capacity while the arrival and every occupant are at or below `cwtThreshold`. At least 1 |
| `exitCapacity[].maxAircraftAboveCwt` | int | Yes | Capacity once any of them is above `cwtThreshold` or has no known CWT. At least 1, and no more than `maxAircraft` |
| `exitCapacity[].cwtThreshold` | string | Yes | One CWT letter `A`–`I` (A heaviest, I lightest); a letter at or after it counts as at or below the threshold |
| `exitCapacity[].notes` | string | No | Facility rationale. Informational only |

An entry that fails any of the checks above is skipped with a warning at load, as is one that gives both forms (`runway` or `taxiway` together with `runways` or `crossovers`), a `null` for `runways` or `crossovers`, or a crossovers entry with a blank or repeated taxiway, a null taxiway, or other than two distinct runways. An entry that loads but does not resolve on the airport's live layout to exactly one hold-short-to-hold-short stretch logs an Error and is ignored for that layout, so exits there behave as if it were absent; a crossover must resolve to the same pair of bars when walked from each runway's side, or only that taxiway is ignored; `ExitCapacitySidecarTests` fails on such an entry. Worked example: [`ZOA/Airports/sfo.json`](ZOA/Airports/sfo.json).

### `climbOuts`

What IFR traffic flies after a low approach off an instrument approach, where the facility's SOP names it. With no entry the aircraft flies runway heading and climbs to field elevation plus 2,000 ft, rounded up to the next hundred.

```json
"climbOuts": [
  { "runway": "28R", "heading": 280, "altitude": 3000, "notes": "SOP paragraph" }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `climbOuts[].runway` | string | No | Runway end the entry is for, e.g. `"28R"`. Zero-pad-normalized at load. Omitted: the airport's default, used by every runway without its own entry |
| `climbOuts[].heading` | int | No | Magnetic heading, 1 to 360. Omitted: runway heading |
| `climbOuts[].altitude` | int | Yes | Altitude to climb to, feet MSL, above zero |
| `climbOuts[].notes` | string | No | SOP source. Informational only |

An entry that fails any of the checks above, or repeats a runway or the default within one file, is skipped with a warning at load. Across files the last one wins, per runway and for the default.

### `blockedTurns`

Corners where no aircraft may turn through, whichever way it comes. Each entry is an ordered `path` of at least three waypoints tracing an L through the corner's apex; the middle point is the apex. Unlike `oneWayEdges` there is no `block` field and no wake-class exemption: the block is always both ways and always hard. Neither auto-routing nor an explicit `TAXI` clearance may turn through the corner, and ground view hides the corner's fillet arc.

```json
"blockedTurns": [
  {
    "notes": "L/F south apex: no direct sharp turn between L and F. Aircraft use the LF connector instead.",
    "path": [
      { "point": [-122.373393, 37.614943], "taxiway": "L" },
      { "point": [-122.372604, 37.616132], "taxiway": "L" },
      { "point": [-122.372603, 37.616130], "taxiway": "F" },
      { "point": [-122.371012, 37.615463], "taxiway": "F" }
    ]
  }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `blockedTurns[].path` | object[] | Yes (≥3) | Ordered waypoints through the corner |
| `blockedTurns[].path[].point` | number[2] | Yes | `[lon, lat]` of the vertex (GeoJSON order) |
| `blockedTurns[].path[].taxiway` | string | No | Expected taxiway at this vertex (validation hint) |
| `blockedTurns[].notes` | string | No | Human-readable rationale. Informational only |

An entry with fewer than three points, or with a point that is not a two-number array, is skipped with a warning. Worked example: [`ZOA/Airports/sfo.json`](ZOA/Airports/sfo.json).

### `movementAreaTaxiways` / `nonMovementTaxilanes`

Overrides for the movement-area verdict YAAT infers from taxiway names and the airport map. A name in `movementAreaTaxiways` is treated as movement area; a name in `nonMovementTaxilanes` is treated as a ramp taxilane (non-movement). The verdict drives pilot discretion on ramps, tug moves and the router.

Use these only for a one-off exception checked against the real airport: anything the layout can show belongs in the inference rules ([`docs/ground/pathfinder.md`](../../../../docs/ground/pathfinder.md)). No shipped airport carries entries. The Airport Editor can write both lists (and `parkingAreas`, `cornerFillets` and `helipads`): pick a taxiway, mark it Movement area or Non-movement in its Properties panel and press Write sidecar (it needs the YAAT source checkout chosen in Settings › Ground › Sidecar checkout folder). It edits only these two keys (and the three named above) in `{ARTCC}/Airports/{faa id, lower case}.json`, or in the airport's last-loading sidecar when several files hold it, and creates the file with `airportId` and the key when the airport has none. Every other key keeps its text and its order, as does the file's line end, a new key goes at the end, and a name moved to one list is removed from the other. The `notes` the editor shows are not written. Run the precompute check before committing the file; it stales the push-target cache entry.

```json
"movementAreaTaxiways": [ { "name": "B7", "notes": "Controlled by ground, not the ramp tower." } ],
"nonMovementTaxilanes": [ { "name": "TC", "notes": "Ramp-controlled." } ]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `movementAreaTaxiways[].name` | string | Yes | Taxiway name to treat as movement area |
| `movementAreaTaxiways[].notes` | string | No | Human-readable rationale. Informational only |
| `nonMovementTaxilanes[].name` | string | Yes | Taxiway name to treat as a ramp taxilane |
| `nonMovementTaxilanes[].notes` | string | No | Human-readable rationale. Informational only |

Names are upper-cased and de-duplicated; a blank name is skipped with a warning. A name in both lists is movement area.

### `standDeparture`

Whether a stand is left by a push back, by taxiing out, or either way, overriding the answer the layout build derives from the stand's geometry (a stand whose way out to its taxiway lies within 90° of its heading is a taxi-out stand). A taxi-out stand gets no precomputed push targets; an `Either` stand gets them, since a tug push and a normal taxi-out are both normal there.

```json
"standDeparture": {
  "GA1": "TaxiOut",
  "CG2": "PushBack",
  "MTN1": "Either"
},
"standDepartureAreas": [
  { "runway": "28R", "side": "right", "departure": "TaxiOut", "notes": "North Field" }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `standDeparture.<stand>` | string | No | The key is the stand's name, matched case-insensitively and applied to every stand of that name. The value is `"PushBack"`, `"TaxiOut"` or `"Either"`, case-insensitive |
| `standDepartureAreas[].runway` | string | Yes | Runway end whose extended centerline divides the airport, e.g. `"28R"`. Zero-pad-normalized at load |
| `standDepartureAreas[].side` | string | Yes | `"left"` or `"right"` of that end's nose, on the infinite centerline through the landing threshold. A stand exactly on the line matches neither side |
| `standDepartureAreas[].departure` | string | Yes | `"PushBack"`, `"TaxiOut"` or `"Either"` |
| `standDepartureAreas[].notes` | string | No | Facility rationale. Informational only |

Precedence is the per-name `standDeparture`, then the first matching area rule (files concatenate in load order), then the layout's geometry. A rule is applied when the answer is read, never at layout build; the sidecar sections the layout build does read are [`standLeadIns`](#standleadins), whose vertex is the foot the geometry answer is classified from, [`spotEdges`](#spotedges), [`cornerFillets`](#cornerfillets) and [`helipads`](#helipads).

Files load in the ordinal order of each file's path relative to `Data/ARTCCs`, written with forward slashes, so `ZOA/Airports/B.json` loads before `ZOA/Airports/a.json` — an upper-case name or folder sorts before a lower-case one. This is the same order on every OS, never the filesystem's own listing order. Where two files disagree, the last file wins for a per-name `standDeparture` entry, and the first file's rule comes first among `standDepartureAreas`.

A blank stand name, a bad area entry or another value is skipped with a warning at load. A name that matches no stand on the airport's layout, or several, and an area rule naming no runway end on the layout, warn when the push targets are computed. Editing either section stales the airport's push-target cache entry. Worked example: [`ZOA/Airports/oak.json`](ZOA/Airports/oak.json) (North Field as an area, the MTN stands `Either`), and [`ZOA/Airports/sfo.json`](ZOA/Airports/sfo.json).

### `standLeadIns`

The taxiway a parking stand's connector joins, for a stand the vNAS map draws no lead-in line for, so the nearest-edge connector hangs it off the wrong taxiway. SFO's D12 hung off T6B, so `TAXI K A @D12` went through spot 6B.

```json
"standLeadIns": [
  { "stand": "D12", "taxiway": "A", "point": [-122.381946, 37.619622], "notes": "vNAS map draws no lead-in; D12 hangs off T6B without it" }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `standLeadIns[].stand` | string | Yes | The parking stand's name, matched case-insensitively. Only parking stands, never helipads or spots |
| `standLeadIns[].taxiway` | string | Yes | The taxiway the lead-in joins |
| `standLeadIns[].point` | number[2] | Yes | `[lon, lat]` (GeoJSON order) near the vertex to join |
| `standLeadIns[].notes` | string | No | Facility rationale. Informational only |

At layout build (before the gate-group connectors and the fillet pass) the stand connects to the vertex nearest `point` among the nodes with an edge of the named taxiway that a stand may connect to, within 0.15 nm of the point. A stand never connects to a runway centreline, a crossing link, or an edge touching a parking or helipad node. That connector (origin `GeoJson:parking-connector`) replaces the stand's nearest-edge one, and the vertex is the stand's foot for push classification.

An entry that fails a check is skipped with a warning at load: a blank stand or taxiway, a `point` that is not two numbers, or a second entry for the same stand in one file (the last entry wins; across files the last file wins). An entry whose stand names no parking stand on the layout or several, finds no vertex of its taxiway within 0.15 nm, or joins the taxiway at a node on the stand warns at layout build and keeps the nearest-edge connector. Editing this section stales the airport's layout and push-target cache entries, while any other sidecar edit stales the push-target entry alone. Worked example: [`ZOA/Airports/sfo.json`](ZOA/Airports/sfo.json).

### `spotEdges`

Named chains of points the layout build joins in order by straight edges, to link a taxi spot the vNAS map leaves unlinked to the network, or to draw a charted taxilane the map lacks. A spot with no edge cannot be routed to or from.

```json
"spotEdges": [
  {
    "name": "RAMP",
    "path": [ { "spot": "22" }, { "point": [-80.2951, 25.7945] }, { "junction": ["N", "N7"] } ],
    "notes": "The vNAS map draws no edge to spot 22."
  },
  {
    "name": "TC",
    "path": [ { "taxiway": "N", "near": [-80.2960, 25.7950] }, { "point": [-80.2965, 25.7960] } ]
  }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `spotEdges[].name` | string | Yes | The name every edge of the chain carries. `RAMP` for a plain spot link; a charted taxilane takes its chart name. Upper-cased. Never an `RWY`-prefixed name or a runway crossing-link name |
| `spotEdges[].path` | object[] | Yes | At least two points, in order; each consecutive pair is joined by one straight edge. There is no one-way field: every edge is two-way |
| `spotEdges[].path[].spot` | string | One resolver | A taxi spot's name, case-insensitive; a leading `$` is accepted |
| `spotEdges[].path[].junction` | string[2] | One resolver | Two different taxiway names; the point is the one node their edges share |
| `spotEdges[].path[].taxiway` | string | One resolver | A taxiway name, with `near`; the point is that taxiway's vertex nearest `near` |
| `spotEdges[].path[].near` | number[2] | With `taxiway` | `[lon, lat]` (GeoJSON order); the vertex must lie within 0.15 nm |
| `spotEdges[].path[].point` | number[2] | One resolver | `[lon, lat]` (GeoJSON order) of a node the chain passes through; an existing node within snap tolerance is reused, else a new one is made |
| `spotEdges[].notes` | string | No | Facility rationale. Informational only |

A point sets exactly one resolver (`taxiway` and `near` count as one). The chains are built after the stand connectors and before the fillet pass, so every stand keeps the connection it gets without them. A chain's edges carry its name and the origin `Sidecar:spot-edge`; a chain named for a taxiway the map already draws joins that taxiway's name, and a pair already joined by an edge of that name gets no second edge.

A charted lane is movement area or ramp by the usual inference from its name. To mark an apron lane non-movement, list its name in [`nonMovementTaxilanes`](#movementareataxiways--nonmovementtaxilanes). A plain `RAMP` link needs no entry.

An entry that fails a check is skipped whole with a warning at load: a missing name, fewer than two points, a point with no resolver or more than one, a `junction` that is not two different names, a `near` or `point` that is not two numbers, `taxiway` without `near` or the reverse, a blank spot or taxiway, an unknown key, or a reserved name (`RWY` prefix or a crossing-link suffix). A second entry with the same name and path in one file replaces the earlier one (across files the last file wins).

An entry that fails at layout build is likewise skipped whole with a warning and adds nothing: a spot, junction or `taxiway`/`near` that does not resolve (a spot matching several nodes, a junction whose taxiways share no node or several, no vertex within 0.15 nm), a point that resolves to a runway hold-short, parking, helipad or runway centreline node, a `point` within snap tolerance of a stand or helipad, or two consecutive points on one node.

Editing this section stales the airport's layout and push-target cache entries. Worked example: [`ZMA/Airports/mia.json`](ZMA/Airports/mia.json).

### `cornerFillets`

Per-corner overrides for the fillet arc a taxiway corner gets: suppress it, or set its radius, force it, or set its tangent distances. A corner is named by its apex and the two taxiway arms that meet there. The section is read, validated and carried to the fillet generator (`IFilletArcGenerator.Apply(layout, overrides)`), which applies `suppress`, `radiusFt`, `force` and `tangentFt` to the corner each matched entry names and nothing else.

```json
"cornerFillets": [
  { "apex": [-122.3731, 37.6149], "taxiways": ["L", "F"], "bearings": [32.5, 118.0], "radiusFt": 75, "note": "Charted radius." },
  { "apex": [-122.3742, 37.6155], "taxiways": ["A", "B"], "bearings": [10.0, 95.0], "suppress": true }
]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `cornerFillets[].apex` | number[2] | Yes | `[lon, lat]` (GeoJSON order) of the corner's junction |
| `cornerFillets[].taxiways` | string[2] | Yes | The two taxiway names of the arms, case-insensitive; the pair is unordered |
| `cornerFillets[].bearings` | number[2] | Yes | True degrees in `[0, 360)` from the apex along each arm, paired with `taxiways` in order |
| `cornerFillets[].suppress` | boolean | No | Draw no fillet at the corner. Wins over `radiusFt`, `force` and `tangentFt` on the same entry, which are ignored with a warning |
| `cornerFillets[].radiusFt` | number | No | Fillet radius in feet; greater than 0 |
| `cornerFillets[].force` | boolean | No | Fillet the corner even where the generator would skip it |
| `cornerFillets[].tangentFt` | number[2] | No | Pinned tangent distance in feet from the apex along each arm, paired with `taxiways` in order; each greater than 0 |
| `cornerFillets[].note` | string | No | Facility rationale. Informational only |

An entry that fails a check is skipped with a warning `{file}: {AIRPORT} cornerFillets[i]: {problem}, skipping`: a missing or mistyped member, a non-finite number, a bearing outside `[0, 360)`, a radius or tangent of 0 or less, an unknown key, or a null entry. An entry that suppresses and also sets `radiusFt`, `force` or `tangentFt` is no problem: it loads as a suppress, with the warning `{file}: {AIRPORT} cornerFillets[i]: suppress wins: {edits} ignored` (for example `suppress wins: radiusFt and tangentFt ignored`), and its fillet report row carries the same sentence. Two entries name the same corner when their apexes are within 1e-7 degrees, their taxiway pairs match (unordered, case-insensitive) and the bearings, paired with their taxiways, are within 1e-6 degrees; the later one wins, with the warning `duplicate of cornerFillets[j], last wins`, and across files the last file wins. The catalog hands the merged list to the layout build through `AirportSidecarCatalog.GetCornerFillets` and `LayoutInputs.CornerFillets`, and it is part of the layout sidecar hash (`AirportSidecarHash.OfLayoutSidecar`) only when the airport has an entry, so editing it stales the airport's layout cache entry.

The fillet pass matches each entry to a corner of the map before fillets are cut: the corner's junction must be within 10 ft of `apex`, its two arms must carry the `taxiways` names (either order, case-insensitive) and each arm's true bearing from the junction must be within 15 degrees of the entry's. An entry that matches no corner is orphaned (the map moved) and one that matches several corners, or whose corner another entry also names, is ambiguous; neither is applied anywhere. An exact match is applied to its corner only; the junction's other corners and neighbouring junctions keep the cuts they have without it.

- `suppress` leaves the pair a sharp corner: no arc, and the junction node and each arm's stub stay.
- `radiusFt` replaces the radius the edge types would give as the arc's ceiling; a short arm still gives a smaller radius than the entry names.
- `force` fillets the pair past the checks that would skip it (a collinear or near-straight pair, a near-hairpin, a radius under the floor, an intersection the generator does not fillet). A force is ignored, and the corner is built as if the entry did not force it, when the two arms reach the same far node, the turn is under 1 degree, the arc's tightest radius would be under 10 ft (no aircraft can steer it), or the cut would leave less than the shared-arm clear gap to a neighbouring junction's cuts. A force on a hand-drawn arc's shape point, a junction with fewer than two edges or a runway centerline projection never applies.
- `tangentFt` pins the arc's two tangent points at those distances from the apex along the arms. A pinned tangent cut is a fixed point: the shared-arm sizing between junctions never moves it, it is never redirected onto a node within 5 ft of it, and an unpinned cut within 5 ft of it moves onto it; otherwise the junction's other corners and the neighbouring junctions keep the cuts they have without the pin. The arc's radius is the one the two pins allow, so a `radiusFt` on the same entry is ignored, with the report warning `both tangents pinned: radiusFt ignored`. A pin that leaves less than the shared-arm clear gap of straight to a neighbouring junction's cuts is honoured, with the plan warning `PINNED_SHORT_STRAIGHT`.
- An override that pins one arm only (an entry's `tangentFt` always pins both; the generator's `CornerFilletOverride` takes either tangent alone) is mirrored onto the other arm at the same distance, clamped to that arm's far limit (5 ft short of its far node or of the first node along it another taxiway joins), a symmetric fillet. A `radiusFt` then gets the warning `one tangent pinned and mirrored: radiusFt ignored`, and a refusal of the mirrored pin names the arm it was mirrored onto.
- A pin the generator refuses takes the entry's other pin with it: the corner is built as if the entry pinned nothing, and the entry's force and radius still apply. The reasons are `PinTooClose` (under 5 ft from the apex), `PinBeyondArm` (more than the arm's length less 5 ft), `PinPastIntersection` (past 5 ft short of the first node along the arm another taxiway joins), `PinOnNode` (within about 1.2 ft of a node on the arm; the report names the node, and the pin is never snapped onto it), `PinOverlapsNeighbour` (the pinned cut reaches more than 5 ft past the neighbouring junction's cut on their shared arm), `PinConflict` (two pinned cuts would merge into one: two corners pin one arm within 5 ft of each other, or two pinned cuts, of one corner, one arm or two junctions, lie within 5 ft; both pins are refused) and `Unsteerable` (the arc built at the pins degrades to a chord or its tightest radius is under 10 ft; the report gives that radius, 0 for a chord). A pin is honoured at exactly 5 ft and at exactly its arm's far limit.
- An entry that only pins (no `force`, no `radiusFt`) on a pair the generator skips (collinear, near-hairpin, under the radius floor and the like) builds nothing, and the entry is rejected with the pair's skip reason. With `force` the corner is built at the pins.

The fillet report (`FilletStatistics.Report`) gives each matched entry an effect: applied, not reachable or rejected, with the reason and, for a corner too tight to steer, its radius.

The Airport Editor writes entries here with Write sidecar (`AirportSidecarWriter.WriteSidecar`; the checkout and file rules are those of `movementAreaTaxiways` below). Each edit is a `CornerFilletEdit` between the editor's baseline (`AirportSidecarWriter.ReadCornerFillets`: the checkout's file, else the loaded catalog) and its draft, corners keyed as above. An untouched entry keeps its bytes; a changed one is rewritten in its place with its `note` and other keys kept; an entry whose corner the draft removes, or leaves with no suppress, radius, force or pin, is deleted (every duplicate of the corner but the one the loader keeps goes too); a new corner is appended, its keys in the order `apex`, `taxiways`, `bearings`, then the edits. A `cornerFillets` value that is not a list, or an entry key spelled in another case, leaves the file untouched; an edit that pins one tangent only is refused, since an entry pins both or neither.

### `asdexLandingTaxiways`

The taxiways the ASDE-X safety logic raises its TAXIWAY LANDING alert on, for an airport where only some taxiways are configured for it. Absent, every taxiway of the airport's layout alerts. An empty list raises no taxiway-landing alert at all. YAAT ships no list; a shipped list is checked by `ShippedAsdexLandingTaxiwaysTests` against the airport's committed test layout (which must exist), and a name that layout's taxiways lack fails the test.

```json
"asdexLandingTaxiways": ["A", "B"]
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `asdexLandingTaxiways` | string[] | No | Taxiway names as the layout spells them, matched case-insensitively. Absent = any taxiway alerts; `[]` = none |

A blank entry is skipped with the warning `<file>: asdexLandingTaxiways[i] missing name, skipping`. Two sidecars for one airport union their lists (a file without the key adds nothing, and an airport whose every file omits it keeps any-taxiway alerting). The list is read when the alerts are evaluated; it is not recorded or snapshotted, so a replay across an edit of it can differ.

---

## Procedures

Verbatim ARINC 424 CIFP records pinning a SID, STAR, or approach that the **current** FAA CIFP no longer
carries. Unlike every other category here, these are not hand-authored JSON — they are unmodified records
copied out of a published CIFP cycle, so `CifpParser` reads a fragment exactly as it reads a full cycle file.

### When to add one

The FAA occasionally drops a still-charted procedure from the CIFP dataset. KOAK's NIMITZ SID (`NIMI5`) is
the motivating case: it vanished at cycle 2605 while remaining charted and flown, taking its published 315°
initial turn with it. YAAT already recovers such a procedure by walking cached prior AIRAC cycles, but that
only works for **~12 months** (`CifpPathResolver.MaxSupplementaryLookbackCycles`) and only on a machine that
happens to hold the right cycle — a freshly deployed server has one cycle and recovers nothing.

A committed fragment is permanent and identical on every deployment. Add one when a procedure your facility
actually uses has fallen out of the current cycle — and do it **while a cycle that still has it is reachable**.

### Generating a fragment

Never assemble one by hand. `tools/stash-procedure.py` finds the newest AIRAC source that still carries the
procedure and writes the fragment to the right ARTCC folder:

```bash
python tools/stash-procedure.py NIMI --airport KOAK              # find it and write the fragment
python tools/stash-procedure.py NIMI --airport KOAK --dry-run    # just report which cycles have it
python tools/stash-procedure.py BDEGA4 --airport KSFO --kind star --artcc ZOA
```

A bare name (`NIMI`) matches every version (`NIMI5`, `NIMI6`); an exact id matches only itself. The tool
searches, newest first: your local CIFP cache (`%LOCALAPPDATA%/yaat/cache/cifp/`), the repo's bundled cycle,
anything passed via `--search-path`, and — with `--fetch` — the FAA's server (which generally only serves the
current and next cycle, so past cycles usually 404). The owning ARTCC is inferred from existing
`Data/ARTCCs/*/` content referencing the airport; pass `--artcc` when that is ambiguous.

`--dry-run` is also how you check whether the FAA has **republished** a procedure: if it now appears in the
current cycle, the fragment is dead weight and should be deleted (YAAT logs a warning when this happens).

### Precedence

Procedure resolution is **current FAA cycle → ARTCC fragment → cached prior cycles**. The current cycle always
wins, so a republished procedure automatically takes over — including across a version bump (`NIMI5` → `NIMI7`),
which matches on the base name. Sitting above the prior-cycle chain is what makes the result deterministic
regardless of what a given machine has cached.

When a procedure resolves from a fragment, the instructor sees an advisory naming the supplying ARTCC.

Fragment SIDs and STARs are listed in the STT context when the current cycle lacks them (`NavigationDatabase.GetArtccFragmentSids` and `GetArtccFragmentStars`; prior cached cycles are never listed).

### Caveats

- **A pin does not expire — re-verify it against the chart.** The prior-cycle chain is self-limiting (it stops
  resolving after ~12 months), but a fragment resolves forever. Two things are caught for you: republication in
  the CIFP (the load-time shadow warning, and `--dry-run`) and a version bump (the current cycle wins on base
  name). Nothing catches a **chart amendment while the CIFP still omits the procedure** — if NIMITZ's initial
  turn changes from 315°, the pin keeps flying 315° silently. Whoever commits a fragment owns re-checking it
  against the published chart, not just watching for republication.
- **Terminal waypoints travel with the fragment.** `CifpParser` resolves RF arc-center fixes from the *same
  file*, so a procedure with arc legs needs the airport's `PC` terminal-waypoint records too. The tool emits
  them automatically.
- **Do not invent records from a chart.** A fragment must be extracted from a real published CIFP cycle.
  Hand-written ARINC 424 is unreviewable and will encode subtly wrong altitudes, courses, or path terminators.
  KOAK's three vector SIDs show why: OAK6, QUAKE2, and NIMI5 all chart as "climb heading X, then…", yet they
  use three different path terminators (`VD`, `VD`, `CA`), OAK6 and QUAKE2 disagree by 6° on runway 30's
  course, the coded course is 278.2° where the runway bearing is 278.0°, and the altitude is 409 ft MSL rather
  than "400". None of that is knowable from the chart.
- Lines that aren't valid CIFP records (the `#` provenance header, blanks) are ignored by the parser.
- Restart YAAT to pick up edits.

---

## Odps

The FAA's textual obstacle departure procedures (ODPs), one `{FAA ident}.json` per airport (`MER.json`, `O41.json`; an ident that starts with a digit keeps it, `1O2.json`), in every ARTCC's folder. An airport whose FAA ident is a reserved Windows device name (`CON`, `PRN`, `AUX`, `NUL`, `COM1`-`COM9`, `LPT1`-`LPT9`) is `{FAA ident}_.json` (`NUL_.json`) with its `airport` field bare; `OdpLoader` strips one trailing `_` for the airport key. Unlike the other categories these are generated, never hand-written: `tools/odp/build_textual_odps.py` extracts the FAA takeoff-minimums PDFs, parses each runway clause into coded legs and `export` writes the files (see `tools/odp/README.md`), re-run each chart cycle.

`CTO ODP{runway}` and `CTO VCOA{runway}` fly them; no other command does. A leg's `turn` on a `DF` leg, or `onCourseTurn`, is flown as published (the long way up to 270 degrees); the controller's `TL`/`TR` only fills a turn the data leaves open.

`OdpLoader` (`Data/Odps/`) reads a file into an `OdpAirport` on the airport's first lookup, indexed by FAA and ICAO id. A malformed entry gives a warning and marks the clause uncoded, never an exception, so the sim refuses it with the reason. Restart YAAT to pick up edits.

Top level: `schema` (`1`), `airport` (FAA ident), `icao` (or `null`), `artcc`, `cycle`, `volume`, and `procedures`, one entry per clause of the airport's text in clause order. Keys are camelCase.

| Procedure field | Meaning |
|---|---|
| `runway`, `text`, `textHash` | The runway designator (`"30"`, `"28R"`, `"ALL"`), the FAA wording and its SHA-256 |
| `status`, `guards`, `unparsed` | `"parsed"` when the whole clause is coded; guards or unparsed text mean the sim refuses the clause as not fully coded |
| `legs` | The coded legs in flying order: `type` (ARINC 424 path terminator: `VA`, `VI`, `VM`, `CA`, `CF`, `DF`, `VD`, `CD`, `FM`, `CI`, `HA`...), `turn` (`"L"`/`"R"`), `heading` (`null` on a `VA`/`VI` is runway heading), `course`, `fix`, `navaid`, `radial`, `dme`, `altitude` (`{atOrAbove, atOrBelow}`, feet or a symbol `MEA`/`MCA`/`MOCA`), `hold`, `speedMaxKias` (the highest indicated airspeed in knots, see the speed limits below), `interceptAfter`, `interceptAirway` |
| `hold` (on an `HA` leg) | `{inboundCourse, turn, side}`: the holding pattern a climb in a hold flies at the leg's fix, to the leg's altitude |
| `onCourse`, `onCourseTurn`, `onCourseDirection` | Whether the clause ends by proceeding on course, the turn onto it, and the direction its text names |
| `headingRange`, `headingRangeAlternatives`, `assignedHeading` | A clause that climbs on a range of headings (`{from, to, clockwise, turn, altitude, speedMaxKias}`) or ends on an assigned heading (`assignedHeading.turn` is the turn onto it, used when the range has none); `CTO ODP{runway} {hdg}` must name a heading in the range. The range's `turn`, else the `assignedHeading`'s, is the published turn, and `CTO ODP{runway} TL`/`TR` against it is refused |
| `referral`, `notAuthorised` | `{name, sidId}` for "use NAME DEPARTURE" (flown as the SID, as if assigned), and `{reason}` for a runway that does not authorise departures |
| `groups`, `crossings`, `routeAltitudes`, `minimumAltitudes` | Branches by course or route, crossings, altitudes that depend on the route after a fix, and the airway minimums (`MEA`, `MCA`, `MOCA`) behind each symbolic altitude, from NASR. A symbolic `MEA`/`MCA` altitude (a leg's or a crossing's) resolves by the leg MEA rule: a symbol with an `MCA` part (`MEA`/`MCA`, `n`/`MCA`) takes that airway's `MCA` published for the route's direction when there is one, else its `MEA`, and a number beside a symbol (`6500`/`MCA`, `4000`/`MEA`) flies at least the number; else the CTO altitude, else the MVA. A crossing is judged against the type's climb: `CTO ODP` is refused when the predicted still-air climb reaches the fix below the crossing altitude and no climb hold is published there. An aircraft that still arrives below the crossing in flight without a published hold climbs in a hold at the fix (right turns, inbound on the track it flew in) and continues once it crosses at or above the crossing. A group whose condition names two or more sectors is written with `sectors` (every sector, in text order) and no `sector`; a course in any of them matches. A course of flight that matches no group (and no group is `all others`) is not always refused: a `climb_gradient` note of kind `headings` or `other` covering the course opens it (flies no clause leg, joins the filed route straight, the gradient judged as below); else a clause with shared legs (the legs before the lowest group leg index) flies them then joins the filed route; else it is refused "no branch for the filed route", as is a null course of flight. A group whose `when` names an airway matches on the direction word alone, except TEX runway 27, where it matches only a route that leaves the anchor on that airway toward a fix within 90 degrees of the direction. A published "if unable to cross X at N, climb in the X holding pattern" hold is kept wherever the leg before it ends at X with the same N: an aircraft arriving below N holds, one at or above does not |
| `vcoa` | The climb in visual conditions over the airport, or `null` (below) |
| `notes` | Every other note, verbatim, one-key objects; `{"sector_altitudes": {"fix", "sectors": [{"from", "to", "at_or_above"}]}}` gives the altitude to cross the fix at or above by the radial it is left on: the hold at that fix climbs to the altitude of the sector holding the magnetic bearing from the fix to the next filed fix, else to the destination (`OdpRequest.Destination`), and a course in a climb-on-course sector flies no hold; a clause with the note and no route fix after it and no destination position is refused "no branch for the filed route" (the no-match rule under `groups` applies only to a course that exists), and a note whose fix has no hold is refused as crossing altitudes by radial sector; `{"climb_gradient": {"ft_per_nm", "to", "for", "applies": {"kind", "headings": [{"from", "to"}]}}}` is a climb of `ft_per_nm` feet per nautical mile to `to` feet MSL, `for` the FAA's words and `applies` what the extractor read from them: `kind` `all` (every departure), `other` (the headings outside the clause's own ranges), `headings` (the `headings` ranges, each read clockwise, ends included) or `noise_abatement` (never judged); a note whose `for` no form reads has no `applies` and leaves the clause partial. The type's still-air climb is judged against the line from the DER elevation plus 35 ft at `ft_per_nm` along the flown track, with no margin: an `all` gradient refuses `CTO ODP` when the climb falls below it, and a `headings` or `other` gradient opens a heading outside a heading range's own range (flown as a plain vectored heading, the range's turn and altitude not applying) when the climb meets it, else the heading is refused; `{"climb_to": "MEA"}` (or a string with an MEA part, `MEA/MOCA`) is a floor, not a leg altitude: the MEA at the path's last fix, judged like a leg altitude against the assigned altitude, else the filed one (the same below-assigned and below-filed refusals), and a floor in the climb; the MEA is the airway minimum for the segment the filed route leaves that fix by, read from this clause or any clause of the airport's file, else the CTO altitude, else the MVA at the fix rounded up, and with none of them `CTO ODP` is refused with the unknown-symbol text; `{"climb_in_hold_not_authorised": "turbojet"}` refuses a jet (`AircraftCategory.Jet`) whose predicted climb reaches the hold's fix below the hold altitude (LVS 32), any other type flying the hold; `{"turn_not_authorised": "Right"}` (the direction as a word, any case) bars that direction (`CTO ODP` flies the other way and refuses a `TR`), `{"turn_either": true}` leaves the first turn open to the controller's `TL`/`TR` over any turn the legs or range publish; a clause with an `expect_further_clearance` note, or a `conditional` note on an `HA` leg, is flown as that `HA` (with zero laps when the aircraft is already high), while a `conditional` note with no `HA` leg is refused as a conditional climb and `HF`/`HM` legs as a hold for further clearance. The other kinds are informational, read by nothing, so the sim flies the clause as its legs say: `diverse_departure`, `takeoff_minimums`, `requires`, `expect_radar_vectors`, `caution`, `avoid`, `notify`, `within_nm`, `or_as_assigned`, `or_radar_vectors`, `then_as_assigned_by_atc`, `use_published_departure`, `airway`, `vcoa_atc_approval`, `vcoa_notify_atc`, and a `climb_to` with no MEA part (`"assigned"`) |

`vcoa` is `{airport, atOrAbove, crossDirection, over, remainWithinNm, minimums, text, legs, onCourse, notes, unparsed}`:

- `airport` and `atOrAbove`: the airport to climb over as the text names it, and the altitude to cross it at or above (feet or a symbol).
- `crossDirection`: the compass word the text gives for crossing the airport (`"eastbound"`, `"south-westbound"`), or `null`. The pilot crosses within 45 degrees of it.
- `over` (optional): `{ident, navaid, radial, dme, course}`, the navaid or fix the climb crosses after the climb over the airport, when `airport` names one rather than an airport: `navaid`, `radial` and `dme` define a fix the text gives that way, and `course` is the magnetic course of the VCOA's first leg after it. A fix within 0.5 NM of the airport (BKE, CVO) is crossed by the climb over the field; a farther one is crossed on `course` at or above the VCOA altitude, the aircraft positioning first when the fix is off that course. `CTO VCOA` is refused when the fix is not in the navigation data, or has no `course`.
- `remainWithinNm` (optional): the distance in NM the VCOA publishes to remain within; it replaces 0.869 nautical miles per statute mile of the visibility in the clearance, the fit refusal, the leg's limit and the readback, and the orbit radius stays speed-based.
- `minimums`: `{ceilingFt, visibilitySm}`, the VCOA weather minimums: the runway's own VCOA minimums in the takeoff-minimums text (`2200-3 for climb in visual conditions`), else an "All runways" entry, else the minimums in its VCOA paragraph, else (for an ALL clause or a runway with no entry) the airport's VCOA minimums when every runway that publishes them agrees; `null` when none is published, and for a runway whose own entry is not a VCOA one and nothing else gives any. `CTO VCOA` is refused without them; the airport's weather below them refuses it too, and the climb's limit is the published `remainWithinNm`, else 0.869 nautical miles per statute mile of the published visibility, the climbing turns staying within it of the airport, and `CTO VCOA` is refused for a type that cannot fly the orbit within it at its minimum departure speed (in still air, then with the METAR's wind at the clearance; `VcoaOrbitFit`). The orbit banks no more than 30 degrees, and a turbine type that fits only below its climb speed is held to the fit speed (`VcoaOrbitFit.CeilingKias`) from liftoff until the aircraft reaches the VCOA's altitude.
- `legs` and `onCourse`: what the VCOA flies after crossing the airport, in the leg schema above; `onCourse` false means the route ends at the last leg's fix and loads the filed route there.
- `notes`: one-key objects; `{"vcoa_atc_approval": true}`, `vcoa_notify_atc`, `on_course_direction`, `caution` and `within_nm` are informational. A note that makes the climb depend on a branch YAAT cannot read (a `branch` or `on_course_when` whose condition names no sector, direction or airway; `applies_to_courses`; `legs_for_other_courses`), a radial-sector altitude (`sector_altitudes`) at a fix with no climb hold, or a `vcoa_remain_within` note with no `remainWithinNm` is refused as a feature YAAT does not fly yet, as are HF/HM legs, a leg that intercepts an airway, a conditional note on a VCOA with no HA leg. A `vcoa_remain_within` note with `remainWithinNm` is flown from it. A conditional note on an HA leg is flown as that HA.
  The VCOA's `on_course_when` and `branch` notes (`OdpVcoaGroups`, with their `leg` indexes into the VCOA's own `legs`) are its groups, chosen like a clause's by the course of flight from the anchor: a sector or direction in the condition matches by course, an airway in it (`V235 and V21 southbound`) by the airway the filed route leaves the anchor by, `all others` and `all other aircraft` are the fallback, and a route no group serves is refused "has no branch for the filed route". A `sector_altitudes` note on the VCOA applies to its climb hold at the note's fix as on a clause.
  A `climb_to` note with an MEA part on a VCOA is the same floor as on a clause, at the last fix of the VCOA's legs, and joins the VCOA's altitude and its legs' in the climb the assigned altitude is judged against.
  An altitude written as a number plus a symbol (`6500/MCA`, `4000/MEA`) flies at least the number, and a symbol with an MCA part (`MEA/MCA`, `n/MCA`) is the MCA published for the route's direction, else the MEA.

**Speed limits.** A leg's `speedMaxKias`, the range's `headingRange.speedMaxKias` and a `speed_max_kias` note with its `until` text (on a clause or a VCOA) are read by `OdpSpeedLimits`: each limit goes on the legs it holds on, with its end (the leg's end, established on the course, an altitude, or the climb in the hold). The limit is part of the procedure, so ATC cannot cancel it. `CTO ODP`/`CTO VCOA` is refused when the lowest limit on the flown path is below the type's minimum departure speed, and when an `until` text YAAT cannot read ends one. The aircraft flies each leg's limit as a held ceiling (`DepartureProcedurePhase.SpeedLimit.cs`).

A clause or VCOA the sim does not fly is refused with its reason (`CTO ODP`/`CTO VCOA` in [COMMANDS.md](../../../../COMMANDS.md)), never flown approximately.

---

## Scenarios

Per-scenario settings that ride beside the scenario JSON instead of inside it. The file name without `.json` is the scenario id — the scenario JSON's own `id` field, so `01H06NVK7VN8BS7MCDXHKJZ7MQ.json` belongs to the scenario whose `id` is `01H06NVK7VN8BS7MCDXHKJZ7MQ`. A scenario that names no `id` is identified by a hash of its JSON instead, which no author can predict, so it cannot have a sidecar. It is authored data committed by pull request, written by hand. The Scenario Editor never writes this folder: it keeps a working copy's sidecar in the same format beside the copy on that machine (`{store}/{ARTCC}/local/{id}.sidecar.json`), which the server does not read. A working copy made from a vNAS scenario starts with a copy of the file here for its id, taken once.

`ScenarioSidecarLoader` reads every ARTCC's `Scenarios/*.json`. It checks only the file and its token grammar, not the runway ends against the navigation database.

```json
{
  "activeRunways": {
    "OAK": ["D28L", "A28R", "30"]
  }
}
```

### `activeRunways`

Runway ends the room starts with, per airport. Each key is an airport id — FAA (`OAK`) or ICAO (`KOAK`), any case; they all name the same airport. Each entry is one token:

- a bare designator (`30`) — used for both departures and arrivals;
- a `D` prefix (`D28L`) — departures only;
- an `A` prefix (`A28R`) — arrivals only.

Each list element is exactly one token, so `["28L 28R"]` is one bad entry, not two good ones. Tokens are case-insensitive, and a single-digit designator is normalized to the two-digit form the navigation database uses (`1L` → `01L`). An empty list (`[]`, what `ARWY OAK NONE` gives) means the airport has no active runways: the scenario's room starts it with none, and the Scenario Editor's write keeps the entry as `"OAK": []`.

Anything this loader cannot read is skipped with a warning naming the file, and the rest of the file — and every other file — still loads: a file that does not parse, a null list, a null entry, a token that does not parse, an airport named twice in one file, or two files whose names differ only in case.

A room takes the sidecar's list as its starting runways unless it already carries an answer for that scenario (the mentor's answer to the load prompt, or a later `ARWY`), which a load of the same scenario and a restart start on instead; a rewind starts on what the session started on. A scenario with a sidecar is never prompted for its active runways. A load reports only the warnings from its own ARTCC's sidecars; those of other ARTCCs go to the server log.

### `studentLowestPosition`

The lowest position type a solo student works: `DEL`, `GND`, `TWR`, `APP` or `CTR`. A value that is none of these is skipped with a warning, and the room asks instead, as it does when the key is absent.

### Scenario parts

The sidecar can also carry the YAAT-only parts of the scenario, which the vNAS scenario format does not have. They use the scenario JSON's own shapes:

- `vfrArrivalGenerators` and `overflightGenerators` — lists of generators, each entry shaped as in the scenario JSON;
- `liveSession` — `true` or `false`;
- `aircraftGeneratorsEnabled` — an object from an IFR generator's `id` (a generator in the scenario JSON's `aircraftGenerators`, which stay in the JSON) to `true` or `false`, that generator's `enabled` flag;
- `aircraft` — an object from a scenario aircraft's `id` (never its callsign) to an object holding that aircraft's `yaatTaxiSeconds` (a whole number of seconds) and `yaatRpoNote` (a string).

```json
{
  "vfrArrivalGenerators": [{ "id": "oak-vfr-east", "bearingFrom": 45, "bearingTo": 135 }],
  "liveSession": false,
  "aircraftGeneratorsEnabled": { "oak-28r-arrivals": false },
  "aircraft": { "01H06NVK7VN8BS7MCDXHKJZ7MQ": { "yaatTaxiSeconds": 120, "yaatRpoNote": "Calls late" } }
}
```

The server merges these parts into the scenario JSON once, when it loads the scenario (`ScenarioSidecarMerge`). Precedence:

- a sidecar generator list replaces the scenario JSON's list of the same kind, whole; a kind the sidecar does not name keeps the JSON's list;
- the sidecar's `liveSession`, each enabled flag and each aircraft field win over the scenario JSON's value; a field the sidecar does not name keeps the JSON's;
- an enabled flag or an aircraft entry naming an `id` the scenario does not have is skipped with a warning.

The room stores, records and replays the merged JSON, so a rewind, a restore or a replay runs the scenario as it was loaded, and a later sidecar edit never changes a recording. A sidecar with none of these keys leaves the scenario JSON exactly as authored.

A generator entry, an enabled flag or an aircraft field that does not read is skipped with a warning naming the file and the entry; the rest of the file still loads.

Top-level properties YAAT does not recognize are ignored, so the file can carry settings a newer build understands without an older one refusing the scenario. The server reads the sidecar files again at each scenario load, so an edit applies from the next load.

### Writing the sidecar

`ScenarioSidecarWriter` writes the sidecar file beside a working copy (`{store}/{ARTCC}/local/{id}.sidecar.json`) and owns exactly these keys: `activeRunways`, `studentLowestPosition`, `liveSession`, `vfrArrivalGenerators`, `overflightGenerators`, `aircraftGeneratorsEnabled` and `aircraft`.

- A part the caller carries writes its key; a null part leaves the key as the file has it, present or absent. A key leaves the file only when the caller names it for removal.
- Every other key keeps its bytes and its place, as do the file's indentation and line ends (`SidecarJsonText`, the splicer `AirportSidecarWriter` shares). A new file is two-space-indented with LF.
- An emptied sidecar stays as `{}`; it is never deleted. A write that changes nothing writes nothing.
- It writes through `StoreFiles.WriteAtomically` and refuses, leaving the file untouched: a file that does not parse as strict JSON with an object root, a repeated key, and a key that spells an owned key in another case (the loader would read it and a write would add the owned twin).
- A file that exists is edited; a missing one is created beside the working copy. `ScenarioSidecarFiles.FindBundled` finds the file YAAT ships for an id in this folder (matched as the loader matches it), the one the store seeds a new working copy from.

`ScenarioArwyTriggers.Read(triggers, primaryAirportId, navDb)` gives the runways a scenario's `TimeOffset` 0 `ARWY` triggers set, in the `activeRunways` shape, for prefilling it. A room seeds an airport the sidecar lacks from the same triggers (`AtStart`, merged by `StartingRunways`; a sidecar entry wins even when it is `NONE`); an `ARWY {airport} NONE` trigger seeds nothing there.

---

## InitialContactTransfers

Facility-specific SOP rules for solo-training pilot initial contact. When a pilot's track is owned by another TCP, these rules decide whether the pilot can initiate contact with the student when a handoff is initiated, only after it is accepted, or without a track handoff.

Rules may match broad position-type pairs such as `APP` → `TWR`, or exact callsigns such as `SFO_APP` → `SFO_TWR`. If an ARTCC has no JSON rules in this category, YAAT uses fallback defaults matching the common training model: `APP` / `CTR` → `TWR` on handoff initiated, and `APP` → `APP` / `CTR` → `APP` on handoff accepted.

Each file is a JSON array of transfer rules:

```json
[
  {
    "fromPositionType": "APP",
    "toPositionType": "TWR",
    "contactAllowedWhen": "handoffInitiated"
  },
  {
    "fromPositionType": "CTR",
    "toPositionType": "TWR",
    "contactAllowedWhen": "handoffInitiated"
  },
  {
    "fromPositionType": "APP",
    "toPositionType": "APP",
    "contactAllowedWhen": "handoffAccepted"
  },
  {
    "airportId": "SFO",
    "fromPositionType": "APP",
    "toCallsign": "SFO_TWR",
    "contactAllowedWhen": "noHandoffNecessary",
    "notes": "NCT/SFO LOA: approach may transfer arrivals to SFO Tower without a STARS track handoff."
  }
]
```

### Field reference

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `airportId` | string | No | Airport the rule applies to; FAA and ICAO forms are normalized. Omit for ARTCC-wide behavior. |
| `fromPositionType` | string | If no `fromCallsign` | Originating controller position type (`APP`, `DEP`, `TWR`, `LC`, etc.; aliases normalize to `APP`, `TWR`, or `GND`). |
| `fromCallsign` | string | If no `fromPositionType` | Exact originating controller callsign, e.g. `"SFO_APP"`. |
| `toPositionType` | string | If no `toCallsign` | Student/controller position type receiving communications. |
| `toCallsign` | string | If no `toPositionType` | Exact receiving controller callsign, e.g. `"SFO_TWR"`. |
| `contactAllowedWhen` | string | Yes, unless the legacy `allowsWithoutTrackHandoff` is `true` | One of `handoffInitiated`, `handoffAccepted`, or `noHandoffNecessary`. Case, `-` and `_` are ignored, and `onHandoffInitiated`, `onHandoffAccepted`, `noHandoff` and `withoutHandoff` are accepted as alternate spellings. |
| `allowsWithoutTrackHandoff` | bool | No | Legacy form of `"contactAllowedWhen": "noHandoffNecessary"`: when `true` and `contactAllowedWhen` is empty, the rule means `noHandoffNecessary`. Write `contactAllowedWhen` in new rules. |
| `notes` | string | No | Human-readable SOP note/source. |

Restart YAAT to pick up edits to initial-contact transfer JSONs.

---

## SectorSlices

Sector polygons with their default owners, for the planned Ctrl+hover sector label on the radar: which sector, at which altitude, owns a point, given the room's active runways. An ARTCC with no `SectorSlices/index.json` has none. The shapes are vZOA's (zoa-center-tracon-visualizer, `src/polys`) used as-is, under the MIT notice in `ZOA/SectorSlices/LICENSE-vzoa.txt`; keep a `LICENSE*.txt` beside shapes taken from another project, since the build ships `Data/ARTCCs/**/LICENSE*.txt` and `**/*.geojson` to the output.

```
SectorSlices/
  index.json
  LICENSE-vzoa.txt
  center/{area}/{sector}.geojson
  tracon/{area}/{flow}-{sector}.geojson
```

`index.json` names the areas; every `shape` path is relative to the folder holding `index.json`:

```json
{
  "source": "where the shapes came from (informational)",
  "areas": [
    {
      "name": "Area South",
      "kind": "center",
      "sectors": [
        { "name": "10", "owner": { "facility": "ZOA", "positionId": "01GEDY..." }, "shape": "center/south/10.geojson" }
      ]
    },
    {
      "name": "FAT",
      "kind": "tracon",
      "defaultFlow": "FATN",
      "flowRules": [{ "flow": "FATS", "airport": "KFAT", "on": "any", "runways": ["11L", "11R"] }],
      "sectors": [
        {
          "name": "Friant",
          "owner": { "facility": "FAT", "positionId": "01GEAM..." },
          "shapes": { "FATN": "tracon/fat/fatn-friant.geojson", "FATS": "tracon/fat/fats-friant.geojson" }
        }
      ]
    }
  ]
}
```

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `areas[].name` | string | Yes | The area name. |
| `areas[].kind` | string | Yes | `center` (an ERAM area; its shapes never change) or `tracon` (a STARS area; its shapes depend on the flow). |
| `areas[].defaultFlow` | string | tracon only | The flow used when no rule matches. |
| `areas[].flowRules` | array | No | Ordered rules choosing a tracon area's flow from the room's active runways; the first match wins. |
| `flowRules[].flow` | string | Yes | The flow the rule selects. |
| `flowRules[].airport` | string | Yes | ICAO id of the airport whose active runways decide; matched by FAA id, so `KFAT` and `FAT` agree. |
| `flowRules[].on` | string | Yes | `arrival` counts the airport's arrival runway ends and those used for both; `any` counts every active runway end, departures included. |
| `flowRules[].runways` | string[] | Yes | Runway idents; any one active (and counted by `on`) selects the flow. Idents are normalised, so `9L` and `09L` agree. |
| `sectors[].name` | string | Yes | The sector name. |
| `sectors[].owner` | object | Yes | The vNAS position that owns the sector by default: `facility` (vNAS facility id) and `positionId` (vNAS position id). |
| `sectors[].shape` | string | center sector | Path of the sector's GeoJSON file. |
| `sectors[].shapes` | object | tracon sector | Path of the GeoJSON file per flow; each key must be `defaultFlow` or a rule's `flow`. A flow with no entry has no shape for that sector. |

A shape file is a GeoJSON `FeatureCollection` of `Polygon` features, one per vertical shelf, with `minAlt` and `maxAlt` properties in hundreds of feet MSL: `0` is the surface and `999` is unlimited. A point is in a shelf when it is inside the first ring and its altitude is between the two, both ends inclusive. Rings after the first (holes) are ignored with a warning.

`SectorSliceLoader.LoadAll` never throws: a malformed area, sector, rule, shape file or feature logs one warning and the rest loads. A center area uses no flow. Restart YAAT to pick up edits.

---

## WakeDirectives

Facility-specific solo-training Session Report rules for local wake waivers and wake-advisory directives. These rules do not change aircraft behavior or controller command parsing. They only adjust Session Report scoring for wake contexts that YAAT has already identified from runway, approach, and CWT geometry.

Each file is a JSON array of directive rules:

```json
[
  {
    "id": "example-local-wake-waiver",
    "airportId": "OAK",
    "runways": ["28R"],
    "operation": "departureBehindDeparture",
    "relation": "sameRunway",
    "precedingCwt": ["B"],
    "succeedingCwt": ["F"],
    "sourceRuleReferences": ["7110.65 §3-9-6(f)"],
    "effects": ["suppressWakeInterval", "requireWakeAdvisory"],
    "ruleReference": "7110.65 §2-1-20; facility directive",
    "notes": "Example only: replace with an ARTCC-approved SOP/LOA reference before use."
  }
]
```

### Field reference

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `id` | string | Yes | Stable directive identifier; must be unique within a file. |
| `airportId` | string | No | Airport the directive applies to; FAA and ICAO forms are normalized. Omit for ARTCC-wide behavior. |
| `runways` | string[] | No | Runway designators to match against either aircraft in the wake pair. Omit or empty for any runway. |
| `operation` | string | No | One of `any`, `departureBehindDeparture`, `departureBehindLanding`, `arrivalBehindDeparture`, `arrivalBehindLanding`, or `approachBehindArrival`. Defaults to `any`. |
| `relation` | string | No | One of `any`, `sameRunway`, `closeParallel`, `intersecting`, `projectedConverging`, or `oppositeDirection`. Defaults to `any`. |
| `precedingCwt` | string[] | No | Optional CWT category filter for the preceding aircraft (`A` through `I`). |
| `succeedingCwt` | string[] | No | Optional CWT category filter for the succeeding aircraft (`A` through `I`). |
| `sourceRuleReferences` | string[] | No | Optional filter for the underlying FAA rule reference generated by YAAT, e.g. `7110.65 §3-9-6(f)`. |
| `effects` | string[] | Yes | One or more of `suppressWakeInterval`, `requireWakeAdvisory`, or `suppressWakeAdvisory`. |
| `ruleReference` | string | No | Reference text included with directive-required advisory findings. |
| `notes` | string | No | Human-readable SOP/LOA note or provenance. |

`suppressWakeInterval` suppresses the Runway / Wake interval finding for a matching context. `requireWakeAdvisory` creates an Advisory / Visual missing-`CWT` finding for a matching context even when the generic wake interval is already satisfied. `suppressWakeAdvisory` suppresses only the missing-advisory finding; it does not suppress a Runway / Wake interval finding.

Do not add real facility waivers from memory. Checked-in rules should cite an ARTCC-approved local SOP, LOA, or facility directive.

Restart YAAT to pick up edits to wake directive JSONs.

---

## SurfaceTempData

Geometry drawn on a facility's CRC surface display — the ASDE-X or SAAB SAID "temp data" objects a
controller creates with the drawing tools: restricted areas, closed areas, and text labels. vZOA uses
this for the SFO 28L/28R extended final-approach centerlines and their per-mile marks, so local control
can confirm at a glance which parallel an arrival is lined up on.

**One file per facility, named for the vNAS facility id** (`SFO.json`, `OAK.json`, `NCT.json`) — not
scanned like the other categories, because the server looks the file up by the facility the CRC client
subscribed to.

These are the *defaults*: the server seeds every room from them the first time someone opens that
facility's display. Anything controllers draw afterwards is kept in the server's own writable facility
store and layered on top; deleting a seeded object records a tombstone there rather than editing this
file. Committing a change here therefore updates the baseline for rooms that have not overridden it.

To produce a file, draw the geometry in CRC and use **Tools → Export ASDE-X / SAID temp data...**
in the YAAT client, which writes exactly this schema, one file per facility.

```json
{
  "asdex": {
    "items": [
      {
        "id": "sfo-28r-final",
        "presetId": 1,
        "type": "RestrictedArea",
        "area": [[37.613517, -122.357130], [37.53, -122.20]]
      },
      {
        "id": "sfo-28r-m05",
        "presetId": 1,
        "type": "Text",
        "location": [37.59, -122.28],
        "line1": "5"
      }
    ],
    "presets": [
      { "id": 1, "dataId": "sfo-28r-final", "name": "FINALS", "active": true }
    ]
  },
  "said": {}
}
```

Both top-level sections are optional; a facility runs one surface system or the other.

### Item fields

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `id` | string | Yes | Stable identifier, unique within the facility. Controllers delete by this id, so keep it stable across edits. |
| `type` | string | Yes | `RestrictedArea`, `ClosedArea`, or `Text`. |
| `area` | number[][] | For areas | Outline as `[[lat, lon], …]`. CRC closes the ring itself but **fills** it, so the outline must enclose real area — draw a *line* as a thin quad, never as an out-and-back point list. A zero-area ring tessellates to nothing and throws in the client; the loader drops such rings. |
| `location` | number[] | For text | `[lat, lon]` anchor. |
| `line1`, `line2` | string | For text | The label text; `line2` renders below `line1`. |
| `presetId` | number | No | The SET (1–88) this object belongs to. Objects in a SET render only while that SET is active, so a controller can toggle the whole group off. Omit for an object that always renders. |

### Preset fields

| Field | Type | Required | Description |
|-------|------|----------|-------------|
| `id` | number | Yes | SET number, 1–88. Chosen by the author, exactly as a controller would type it in CRC. |
| `dataId` | string | Yes | Id of the item this SET holds. |
| `name` | string | Yes | SET label, 1–7 characters (CRC's limit). |
| `active` | bool | Yes | Whether the SET starts toggled on. |

Coordinates are decimal degrees, latitude first. Restart the server to pick up edits.

### Worked example — `ZOA/SurfaceTempData/SFO.json`

Three groups, one per flow, each in its own SET so a controller shows only the configuration in use.
All start active, matching the reference, where every group is on screen at once:

```bash
python tools/build-surface-temp-data.py --artcc ZOA --facility SFO --runways 28L 28R --set 1 --set-name 28FINAL
python tools/build-surface-temp-data.py --artcc ZOA --facility SFO --append --runways 10L 10R --set 2 --set-name 10FINAL --length 2.5
python tools/build-surface-temp-data.py --artcc ZOA --facility SFO --append --runways 19L --set 3 --set-name 19FINAL --length 2.5
```

Each runway gets its extended final-approach centerline out from the **landing** threshold with a mark
across it at each mile. 19L is alone — the reference draws no 19R overlay. Notes for anyone changing it:

- **The mark shape is copied from the reporter's screenshot**, measured against its own scale (the 750 ft
  between the parallels spans 22 px there). Each runway carries its own mark, centred on that runway's
  centerline and crossing it on both sides, ~547 ft long, leaving ~204 ft of the channel between the two
  runways unmarked. Reference measures 545–648 ft with a 136–307 ft gap. **The two runways' marks must
  never join into one bar** — the gap is what lets a controller tell the parallels apart.
- **No text.** The reference has none: no distance numerals, no runway ids. The marks are self-evident
  once you know they are a mile apart.
- **7 nm on the 28s** covers the approach gate, which sits ~1 nm outside the FAF and no closer than 5 nm
  from the threshold (7110.65 PCG, *approach gate*); vectors to intercept are issued at least 2 nm outside
  that (§5-9-1.a.1). Everything local control reads happens inside it, and drawing further only adds
  clutter. The reference is clipped by its inset window at 4.84 nm, so its true length is unknown.
- **2.5 nm on the 10s and 19L is approximate.** It is scaled off the whole-airport reference rather than
  measured against a known distance in it, so treat it as ±0.2 nm. Direction, mark shape, and the 1 nm
  spacing are verified; only the cutoff is an estimate. Rerun the generator with a different `--length`
  to correct it.
- **The origin is the displaced threshold.** The airport map's runway LineString endpoints are *pavement*
  ends — CIFP puts KSFO 28L/28R's landing thresholds ~300 ft downfield, which is what the map's
  `threshold: "0 - 300"` property records. The generator applies it.
- **West flow only.** These lines are meaningless — and actively misleading — on 10L/10R or 1L/1R
  operations, which is why the SET is named for the flow.
- **This is the *visual* reference, not the SOIA course.** SFO 28L/28R at 750 ft is a §5-9-9.a
  simultaneous-offset installation. When PRM/SOIA is running, an aircraft correctly flying the LDA PRM
  28L is on a 2.5–3.0° offset course that only converges onto this drawn centerline in the visual
  segment. It will look misaligned against the line and it is not — do not "fix" that.

The underlying requirement is 7110.65 §7-4-4.c.1: on parallels less than 2,500 ft apart, an aircraft must
report the preceding aircraft in sight **on the adjacent extended runway centerline** before visual
separation is applied. That report is what the overlay exists to support.
