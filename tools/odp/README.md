# Textual obstacle departure procedures

`build_textual_odps.py` downloads the FAA d-TPP takeoff-minimums PDFs for a cycle, extracts their text and segments it into one record per airport, with the DEPARTURE PROCEDURE text split by runway. It is the first half of coding the textual ODPs into the ARTCC sidecars; the `parse` command turns the runway clauses into coded legs.

## Command

```
uv run tools/odp/build_textual_odps.py extract --volumes SW-2 SW-4 [--cycle 2612] [--cache-dir .tmp/odp] --out <dir>
```

`uv run` reads the script's PEP 723 header, which pins `pdfplumber`; nothing is added to the repo's `pyproject.toml`. The example names two volumes; the refresh below runs every volume the metafile lists (`SW-1` to `SW-4`, `AK-1`, `PC-1` and the rest). The volume an airport is in comes from the metafile's per-city `volume` attribute, not from its state, because California is split across SW-2 and SW-3.

The run is deterministic for a cycle and is repeated each cycle, so a refresh is one command.

## Refresh

```
uv run tools/odp/refresh_odps.py [--cycle YYNN] [--cache-dir .tmp/odp] [--out src/Yaat.Sim/Data/ARTCCs]
```

One command refreshes every ARTCC's Odps files for a cycle: it reads every TAKEOFF MINIMUMS volume the cycle's d-TPP metafile lists, extracts and parses them under `<cache-dir>/extract/<cycle>` and `<cache-dir>/legs/<cycle>`, and exports every ARTCC that has a folder under `--out`, printing the export's summary. It always runs every volume, since the export removes the files it did not write in each named ARTCC's folder.

An airport whose ARTCC has no folder under `--out` is not exported and is listed in the export's summary. Nothing is written outside `--cache-dir` and `--out`.

`uv run tools/odp-cycle-status.py [--state <json>] [--decline YYNN]` compares the committed Odps cycle with the edition the FAA APRA dtpp info API reports as current: exit 0 when in sync (or the newer cycle was declined, recorded under `odpCycleDeclined` in the state file), exit 10 when the FAA's edition is newer, exit 2 on an error (`odp-cycle: error: ...`).

## Cycle

Without `--cycle`, the tool asks the FAA APRA API (`https://external-api.faa.gov/apra/dtpp/info?edition=current`) for the current edition: the cycle is the last two digits of `editionDate`'s year followed by `editionNumber` zero-padded, so `11/26/2026` with edition 12 is `2612`. When the API cannot be reached, it says why on stderr and takes the AIRAC cycle in effect today and uses the `cycle` attribute of that cycle's metafile root.

## Downloads

Everything is cached under `<cache-dir>/<cycle>/` and reused when present:

- `d-TPP_Metafile.xml` from `https://aeronav.faa.gov/d-tpp/<cycle>/xml_data/`. It maps each airport's FAA ident to its ICAO ident and names each volume's takeoff-minimums PDF: the `MIN` records whose `chart_name` is `TAKEOFF MINIMUMS`.
- One `<VOL>TO.PDF` per volume from `https://aeronav.faa.gov/d-tpp/<cycle>/`.

## Extraction

The PDFs carry a text layer. Per page, pdfplumber's words are grouped into columns: a gutter is the widest vertical gap in word coverage in the middle fifth of the page, and a page without one is read as a single column. The FAA pages are set as one justified column. Each column is read top to bottom. The rotated effective-date strips at the page edges and the running header and footer are dropped.

Words that abut with no gap are joined, because pdfplumber ends a word where its font changes (the volumes set the `fl` ligature in another font). Lines whose words are all bold are kept marked, since the airport headings are bold.

## Segmentation

- An airport starts at a bold `CITY, ST` line paired with `AIRPORT NAME (ID)`, in either order (military fields put the name first). A second airport of the same city is headed by its name line alone. A heading whose name line ends `(CON'T)` continues the airport from the previous page; one that names an airport with no earlier heading is warned about on stderr with the number of lines dropped.
- A block title opens each part: `TAKEOFF MINIMUMS AND (OBSTACLE) DEPARTURE PROCEDURES` or `DIVERSE VECTOR AREA (RADAR VECTORS)`. The amendment line under it (`AMDT …`, `ORIG …`, a bare date, or the Julian date alone, `(23110) (USAF)`) is the record's `amdt`, the takeoff block's when there are both.
- The section headings are `TAKEOFF MINIMUMS:`, `DEPARTURE PROCEDURE:`, `VCOA:` and `TAKEOFF OBSTACLE NOTES:`, with the misspellings the volumes carry. A line holding only a heading's words is that heading without its colon (`TAKEOFF OBSTACLE NOTES`); a heading with text after it on the line needs the colon. An older entry's `VCOA Rwy N:` line inside the procedure opens the VCOA section. The diverse vector area text sits directly under its block title.
- Line breaks are joined (a trailing hyphen closes up), whitespace is collapsed, and `Rwy N (CON'T),` continuation prefixes are dropped.

## Runway clauses

`departure_by_runway` maps a runway designator (`"30"`, `"28R"`, `"ALL"`) to its clauses in the order the procedure gives them, one per runway head that names the runway. Each clause is `{"text", "takeoff_minimums"}`: the clause as written, runway prefix included, less any takeoff-minimum text, and that text (`null` when there is none):

- A clause starts at `Rwy N,`, `Rwys N, M,` or `All Rwys` / `All runways` at the start of the text or after a sentence end, or at `Rwy N,` straight after a word, where the volume dropped the full stop (`... before proceeding on course Rwy 26, climb ...`). A runway named mid-sentence without the comma (`south southwest of Rwy 4.`) is not a head. `Rwys 26, 30,` gives the same clause to both runways, `1L/R` gives `1L` and `1R`, and `5/23` gives both ends, `5` and `23`.
- A runway named by a second head gets a second clause, never one joined text: `Rwy 18, climb ... before turning west on course. Rwys 18, 36, climb ... before turning east on course.` gives runway 18 two clauses and runway 36 one. The second head is often the visual climb over airport (`Rwy 13, ... or... Rwys 13, 31,...for climb in visual conditions: ...`).
- A shared tail after the last clause is appended to every clause that ends in an ellipsis, and goes in at the "thence…" of a clause whose "thence…" an "or ..." alternative follows (`Rwy 17, climbing right turn heading 042° thence … or for climb in visual conditions ...`). With neither anywhere, every clause gets it at its end.

  It starts at an ellipsis that opens a word (`…all aircraft`), at the second half of a doubled ellipsis (`thence......climb`), at a sentence after the last `thence…`, or at `All aircraft`.
- `Use XXXX DEPARTURE.` gives `referral` `"XXXX"`, with `(RNAV)` and `(OBSTACLE)` qualifiers dropped and several referrals joined with `"; "`. Any runway clauses that follow a referral are still split.
- Takeoff-minimum text that the volume set inside the procedure leaves the clause for its `takeoff_minimums`: a ceiling-visibility (`300-1½`, `6700-3*`), a standard-minimums climb gradient (`std w/min climb of 214'/NM to 500`), the two joined by `or`, and `Alternatively, with std takeoff mins and ... prior to DER`. Several pieces are joined with `"; "`.

  A climb gradient without `std` (`w/min climb of 302'/NM to 600`, `or min climb of 320' per NM to 5100 for all other courses`) is part of the procedure and stays. A course sector `(270-050)` is not a ceiling-visibility.
- Text no runway clause claims is filed under `"ALL"`, because the volumes' preamble says takeoff minimums and departure procedures apply to all runways unless otherwise specified. This covers a procedure that names no runway and a leading note such as `Diverse departures NA.`.

## Output

`<out>/<cycle>/<VOL>.json`, UTF-8 with LF line ends and 2-space indent:

```json
{
  "cycle": "2612",
  "volume": "SW-2",
  "source_pdf": "SW2TO.PDF",
  "airports": [
    {
      "ident": "MER",
      "icao": "KMER",
      "city": "ATWATER",
      "state": "CA",
      "name": "CASTLE",
      "amdt": "AMDT 1A 15DEC11 (11349) (FAA)",
      "referral": null,
      "departure_by_runway": {
        "13": [{"text": "Rwy 13, climb heading 126° to 2500 …", "takeoff_minimums": null}],
        "31": [{"text": "Rwy 31, climb heading 306° to 1100 before turning right.", "takeoff_minimums": null}]
      },
      "sections": {"takeoff_minimums": "…", "departure_procedure": "…", "vcoa": null, "obstacle_notes": "…", "diverse_vector_area": null}
    }
  ]
}
```

Airports are sorted by FAA ident; an absent section is `null`. When a heading gives only the ICAO ident, the FAA ident comes from the metafile. When the metafile has no ICAO ident, `icao` is the one the heading gives, else `null`.

## Summary

One line per volume:

```
SW-2: <airports> airports, <n> with a departure procedure, <n> referrals, <n> runway clauses, <n> unsplit
```

An airport is unsplit when the text filed under `"ALL"` still names a runway or a `Use … DEPARTURE` referral, which means a clause start was missed. Each one is listed on a following line as `  unsplit <ident>`.

## Tests

```
uv run --with pdfplumber==0.11.11 pytest tools/tests/test_build_textual_odps.py
```

The fixtures in `tools/tests/fixtures/odp/` are single pages cut from the cycle 2612 SW2TO.PDF (public domain), with their records written by hand from the page text.

## Parsing the runway clauses into legs

```
uv run tools/odp/build_textual_odps.py parse --in <extract out>/<cycle> --out <dir>
```

The parser reads every `<VOL>.json` the extractor wrote for a cycle (a folder with none is an error naming it) and writes `<out>/<cycle>/<VOL>.legs.json`. It is deterministic and pure: regular expressions over the clause text, no network, no model. It prints one line per volume and a NAS total, then the 20 most frequent remainder patterns NAS-wide (numbers made `N`, idents made `ID`) with their count and the number of airports they come from:

```
SW-2: <n> clauses, <n> parsed (<p>%), <n> partial (<p>%), <n> unparsed (<p>%)
...
TOTAL: <n> clauses, <n> parsed (<p>%), <n> partial (<p>%), <n> unparsed (<p>%)
top remainder patterns (remainders, airports, pattern):
     10    5  ID
```

### Output

```json
{"cycle": "2612", "volume": "SW-2", "airports": [{"ident": "MER", "icao": "KMER", "referral": null, "clauses": ["<clause>"]}]}
```

A clause:

| Field | Meaning |
|---|---|
| `runway` | The runway key from `departure_by_runway` (`"30"`, `"28R"`, `"ALL"`). A runway with two clauses has two clause records, in order. An airport-level referral with no `"ALL"` clause becomes an `"ALL"` clause carrying it. |
| `text` | The clause as the extractor wrote it, runway prefix included. |
| `status` | `parsed`: every word except filler went into a leg or a field, and no guard fired. `partial`: legs or fields came out but words remain, or a guard fired. `unparsed`: nothing came out. |
| `guards` | Why a clause whose words were all read still cannot be flown as coded: `dangling_thence` (a "thence…" nothing follows, its shared tail missing, in the IFR path, or in a VCOA path with no shared tail), `vm_before_leg` (a heading leg with no altitude that another leg follows: no path terminator ends it), `hold_without_pattern` (a climb in a hold whose pattern the text never gives; a VCOA hold takes the pattern the IFR text gives at the same fix; with none, the export gives a no-pattern hold the course of the leg that reaches its fix, right turns, so the hold stays flown). Any guard makes the clause `partial`. |
| `legs` | The coded legs in flying order (below). |
| `on_course` | True when the text ends on course after the last leg ("before proceeding on course", "for direction of flight", "before turning", "then as filed", ...). |
| `heading_range` | `{"from", "to", "clockwise", "turn", "altitude", "leg"}` when the controller assigns the heading ("climb on a heading between 100° CW to 325° from DER", "diverse departures authorized 300° to 120° CW"). `turn` is the turn the text gives, `altitude` the "to ALT" that follows. A second range joined by "or" goes in `notes` as `heading_range`. |
| `vcoa` | `{"airport", "at_or_above", "text", "legs", "on_course", "notes", "unparsed"}` from the clause's own "for climb in visual conditions cross X airport at or above ALT ..." text, else from the VCOA section's text for the runway (or for all runways). `legs` (the leg schema below) are what the VCOA flies after the crossing. |
| `referral` | `"NAME"` for "Use NAME DEPARTURE" (RNAV and OBSTACLE qualifiers dropped). |
| `unparsed` | The words the parser did not consume, runs joined with `" \| "`. |
| `notes` | A list of one-key objects (below). The extractor's takeoff-minimum text is the note `takeoff_minimums`, so it never counts as unparsed. |

A leg has every key, `null` where the text gives nothing: `type` (ARINC 424 path terminator), `turn` (`"L"`/`"R"`), `heading`, `course`, `fix` (`{"ident", "navaid", "radial", "dme"}`; `navaid`, `radial` and `dme` only for a DME fix such as `NIKOL INT/BIH 38.46 DME`), `navaid`, `radial`, `dme`, `altitude` (`{"at_or_above", "at_or_below"}`), `hold` (`{"inbound_course", "turn", "side"}`, side as written: `"W"`, `"NE"`), `speed_max_kias`, `source` (the words the leg came from).

Altitudes are feet MSL as written. A heading of `000` is coded `360`. `"MEA"`, `"MCA"`, `"MOCA"` stay symbolic; `"MEA/MCA"` ("MEA/MCA", "MCA or MEA") and `"4000/MEA"` ("4000 or MEA") mean the highest of the parts.

### Shapes

| Text | Legs and fields |
|---|---|
| climb heading H to ALT | `VA` heading H, at or above ALT |
| climb heading H to ALT and / to intercept NAV R-NNN | `VA` heading H to ALT, then the course leg on the radial with note `intercept_after` `{"leg"}`: hold the heading to ALT, then turn to intercept the radial (a 30-45° cut, turning back if the radial was crossed), not direct to the fix. Without an altitude on the heading ("climb heading H to intercept NAV R-NNN") the heading leg is `VI` |
| climbing left turn to ALT on heading H direct FIX | `VA` heading H to ALT, then `DF`: the heading leg ends where the direct leg begins |
| climb to ALT on a heading between A CW B | `heading_range` with that `altitude`; no runway-heading leg |
| climb runway heading / straight ahead to ALT | `VA` heading `null`, note `runway_heading` (the loader fills the runway's heading) |
| climb to ALT then ... (no leg of its own before "then") | a runway-heading `VA` to ALT |
| climbing left/right turn ... | the turn of the next leg |
| before turning left/right (last) | `on_course`, note `turn_on_course` |
| before proceeding/turning north(bound) ... | `on_course`, note `on_course_direction` |
| heading H, then a radial (intercept, "and NAV R-NNN") | `VI` heading H |
| heading H, nothing after | `VM`; a heading with no altitude that another leg follows is `VM` too, and the clause gets the guard `vm_before_leg` |
| heading H to NAV nn DME | `VD` |
| direct FIX | `DF` |
| intercept / via / on / and NAV R-NNN [outbound] to FIX | `CF` course NNN to FIX |
| ... NAV R-NNN to NAV R-NNN/NAV2 R-MMM (two radials' crossing, no fix named; RIV 32 only in cycle 2612) | the open leg on NAV R-NNN is `CR`: course NNN, `navaid` NAV2 and `radial` MMM, the radial whose crossing ends it. With a fix named after it ("JLI VORTAC R-263/OCN VORTAC R-083 to ROBNN") it is a `CF` to the fix |
| climb to ALT heading H, at the NAV R-NNN turn left heading H2 (LAX 25L/R only in cycle 2612) | the heading leg is `VR` heading H to ALT, `navaid` NAV and `radial` NNN the radial whose crossing ends it; the turn and H2 are the next leg |
| NAV R-NNN westbound / northeast bound (no fix) | the course the direction word gives along the radial: R-088 westbound is 268, R-231 northeast bound is 051; the radial when the word agrees with it within 90°. A direction in "until established on R-336 southeast bound" sets that leg's course the same way |
| ... R-297 to 7200, then right turn to intercept R-297 to BKE | two legs: `CA` to 7200, then `CF` to BKE with the turn. A radial named again without "intercept" ("... to 7000. All aircraft proceed on R-221 to GLL") is the same leg |
| climb to airway MEA for direction of flight direct YAK | "for direction/route of flight" before a leg qualifies the altitude; it is not on course |
| NAV R-NNN to NAV, NAV R-NNN inbound, NAV R-NNN direct NAV | `CF` course NNN+180 to the navaid |
| NAV R-NNN to ALT, no fix | `CA` |
| a speed note "until established direct NAV" with a no-fix leg on NAV's radial before it | the last such leg in the current branch flies inbound (course = radial + 180) and holds the speed limit; it does not fire when the search back first reaches a leg whose fix is NAV (a direct leg to NAV keeps the limit), and it matches case-insensitively |
| a no-fix NAV R-NNN leg whose text runs straight into "direct NAV" or "NAV ... holding" of its own navaid ("FAI VORTAC R-090 to 5000 direct FAI", "HZN R-220 to 8000. Continue climb in HZN VORTAC holding pattern") | the leg flies inbound (course = radial + 180); a turn, heading, other radial, other direct, "on course" or an "all other"/"aircraft" branch between ("BLH R-120, then climbing left turn direct BLH VORTAC") leaves it on the radial, and so does a navaid whose ident is the departure airport's own (the station stands on the field) |
| NAV R-NNN to NAV nn DME | `CD` |
| a radial named again ("intercept TFD R-063, then via R-063 to TFD") | the same leg |
| NNN° bearing from / on course NNN° | `CF` course NNN, ended by the fix that follows; "bearing to NDB" ends at the NDB |
| a course with no fix and no altitude | `CI` when a leg of its own group follows, else `FM` (a branch's last course leg is `FM`; the shared legs before the groups lead into them) |
| intercept V27 / V-23/T-261 / V107-301 | a course leg with `course` `null` and note `intercept_airway` (the loader takes the airway's course); `CF` when a fix follows, else `FM` |
| cross FIX at or above ALT, depart FIX at or above ALT, at or above / at/above / at or below ALT, MCA ALT | the altitude of that fix's leg (or the last leg) |
| cross FIX at or above: NAV R-a CW R-b or R-c CW R-d ALT. All others ALT2 (TTD 7/25 only in cycle 2612) | note `sector_altitudes`: the sectors joined by "or" share the altitude after them, and "all others" is every radial they leave out, clockwise from the end of the first sector; an open leg on FIX's own radial ends at FIX, flown inbound (`CF`, course = radial + 180); when the leg before already ends at FIX ("on BTG R-329 within 10 NM to cross BTG VORTAC"), the open leg reads as an `HA` at FIX instead: inbound course = radial + 180, right turns, no side, the highest sector altitude, and no `repeated_fix` guard |
| cross FIX at or above: R-351 CW R-048, 2900; ... | note `sector_altitudes`; when the crossing belongs to a climb in a hold, the hold's leg also carries the highest sector altitude as its altitude, and the sim replaces it with the altitude of the sector holding the bearing from the fix to the next filed fix (else the destination); a note whose fix has no hold (a crossing alone, BFL) is still refused |
| if unable to cross FIX at ALT, continue climb in FIX holding pattern | the words add nothing: the crossing and the `HA` after it already code the climb in the hold to ALT (the sim keeps the hold where the leg before it ends at FIX with the same ALT, and skips it for an aircraft that arrives at or above ALT) |
| reverse course to the left/right | the turn of the leg that follows (the direct back to the fix) |
| continue to the FIX holding pattern | `HA` at the fix, as the climb-in-hold rules above |
| climb in FIX holding pattern, continue climb-in-hold, and hold, (hold W, LT, 084° inbound) | `HA` at the fix (or the last leg's fix) with `hold`; the "to ALT" / "to cross FIX at or above ALT" that follows is its altitude |
| continue climb to ALT in FIX holding pattern | `HA` with that altitude |
| aircraft departing FIX on ROUTE cross FIX at or above ALT | note `route_altitude` |
| aircraft departing ... / departures via ... / eastbound on V264 ... climb on course | note `on_course_when` `{"when", "leg"}`; the condition is route words only (airways, radials, bearings, sectors, fixes, directions), so an instruction after it ("aircraft departing on V23 intercept BTG R-175 ...") is a `branch` and its legs |
| continue climb to ALT on V27 | note `airway` + `climb_to` |
| to MEA of intended route, to assigned altitude | note `climb_to` (an `HA` in the same segment takes it as its altitude) |
| to FIX [INT] to MEA for route of flight before proceeding on course (no hold at FIX; RXE 35 only, since RXE 17's text differs only by ", if not at MEA ..." and is coded by the HA rule) | note `cross` `{"fix", "at_or_above": "MEA"}` beside the `climb_to` `"MEA"` note, on course |
| on V25-87, (V16) | note `airway` |
| use NAME DEPARTURE, see NAME DEPARTURE | `referral`, no legs |
| NA, departure NA at night, NA-Terrain | note `not_authorised` (+ `reason`) |
| diverse departure(s) NA / authorized | note `diverse_departure` |
| min climb of 320'/NM to 5100 for all other courses | note `climb_gradient` `{ft_per_nm, to, for, applies}` (a `std w/min climb` reaches the parser as `takeoff_minimums`); `applies` is `{"kind": "all"}` for no "for" text, `other` for "all other courses/headings", `noise_abatement`, or `headings` with `headings: [{from, to}]` (clockwise) for "headings A through B", "headings from A CW B" or "a heading between A CW to B"; a "for" no form reads leaves `applies` off and the clause partial. Two gradients glued in one sentence (D76 24) are two notes |
| do not exceed 200 KIAS until ... | the last leg's `speed_max_kias`, note `speed_max_kias` + `until`. "until established on R-NNN": on the leg before the R-NNN leg, or on the R-NNN leg itself when a `VA` precedes it (the intercept turn is in it) or it is the IFR path's first leg; in a VCOA, a limit that ends on its first leg holds on the visual climb (no leg). "until completion of turn" after a heading range: on the range (`heading_range.speed_max_kias`) |
| All other courses: ... | note `legs_for_other_courses` `{"leg"}`: the legs from that index fly when the heading range does not apply |
| All others / all other aircraft, after a branch or an on-course condition | note `branch` `{"when": "All others", "leg"}`; elsewhere it is filler |
| direct BIG VORTAC or DJN NDB | the first fix is the leg's; note `alternative_fixes` `["DJN"]` |
| to ELF NDB or to intercept CDB VORTAC R-090 to CDB VORTAC | the first route is the legs; note `alternative` with the other route's words |
| ... before proceeding on course or... (the clause ends on "or") | note `or_next_clause`: the runway's next clause is the alternative (usually the VCOA) |
| Westbound aircraft ..., aircraft eastbound on G12 ..., for aircraft departing V-382 southeast bound, northwest bound climb ..., Takeoff Eastbound, Departures via GUP R-243 CW R-189 ... | note `branch` `{"when", "leg"}`: the legs from index `leg` on fly only for those aircraft, until the next branch. A direction that a radial or airway leg flies (`northwest bound via EHF R-324`, `southeast bound on MCG R-104`) is not a branch |
| turbojet climb ..., non-turbojet climb ... (LAX 25L/R only in cycle 2612) | note `branch` `{"when": "turbojet" or "non-turbojet", "leg"}`; the legs after a shared tail (`thence... ...`) stay in the last branch, and the sim refuses the clause as a branch it cannot read |
| then on / via / to / for assigned route (or airway), for vectors to assigned route, MEA of intended route | `on_course` |
| maintain ATC assigned altitude | note `climb_to` `"assigned"` |
| climb and maintain at or above ALT, when at or above ALT, to at or above ALT | the altitude of the last leg |
| cross / depart FIX at or above ALT when FIX's leg already has another altitude | note `cross` `{"fix", "at_or_above"}`; in a group, the group note's `cross` |
| climbing left turn to BGQ VORTAC (a turn, no open course) | `DF` |
| turn left/right | note `turn_either` |
| a turn with nothing after it ("Rwy 5, left turn.") | `on_course`, note `turn_on_course` |
| before right turn, prior to left turn, prior to turn | `on_course`, note `turn_on_course` when the turn is given; a "climb to ALT" before it is its runway-heading `VA` |
| on course 234 to ADK NDB/DME | `CF` course 234 (a course number after "on course" is not on course) |
| expect further clearance | note `expect_further_clearance` |
| pilots shall notify X prior to flying this departure procedure | note `notify` |
| if not at MEA by CIM VORTAC | note `conditional` |
| turn left to assigned heading within 3 DME of NTD TACAN, then on assigned heading, right turn to departure heading only | note `assigned_heading` `{"turn", "within_dme", "navaid"}` |
| right turns on departure NA | note `turn_not_authorised` |
| to avoid R-7105 ... | note `avoid` |
| within 10 NM to cross ... | note `within_nm` |
| when departing on courses between 333 CW to 162 from DER, for courses between ... | note `applies_to_courses` with the `leg` its sentence starts at |
| obtain ATC approval when requesting IFR clearance (with or without "for VCOA") | note `vcoa_atc_approval` |
| south and west departures (180° CW 270°) | note `applies_to_courses` with `leg` |
| NOTE: Climb in hold not authorized for turbojet aircraft | note `climb_in_hold_not_authorised`: `"turbojet"` (in place of the `caution` the NOTE: rule would give) |
| expect RADAR vectors ..., (RADAR/DME required), CAUTION:/NOTE: ..., use published departure procedures, obtain ATC approval for VCOA ..., if required / if not at ALT, or as assigned | notes `expect_radar_vectors`, `requires`, `caution`, `use_published_departure`, `vcoa_atc_approval`, `conditional`, `or_as_assigned` |

### VCOA in a clause

Once "for climb in visual conditions ... cross X at or above ALT" opens, the words that follow are the VCOA's until a shared-tail marker: a doubled ellipsis (`thence... ...all aircraft`, `thence.... ...`) or "all aircraft". The VCOA's own words after the crossing and the shared tail are coded into `vcoa.legs`, and the IFR legs are the words before the VCOA plus the shared tail.

A VCOA with no legs of its own whose words end "before proceeding on course" shares that with an IFR path that has legs and no on-course of its own (`... to GAL VOR/DME, or for climb in visual conditions cross Ruby at or above 2400 before proceeding on course`).

A VCOA that crosses a navaid instead of an airport (`cross BKE VOR/DME at or above 6900, then climb-in-hold`) crosses and holds at that navaid, which the head reads as the VCOA's `airport` (the on-field `BKE VOR/DME` form). The VCOA section's text is coded the same way.

The head may name the first leg between the airport and "at or above": `cross Lewistown Muni airport direct LWT VOR/DME at or above 5900` has `airport` "Lewistown Muni" and a `DF` leg to LWT as the VCOA's first leg, and `cross Dean Meml airport heading 353 at or above ...` a heading leg. The head reads a direct-to fix only before a heading, never after one (`VCOA_HEAD_RE`, `_vcoa_rest` in `build_textual_odps.py`).

A branch's legs never take words from the branch before it: holds, crossings and fixes are looked up within the branch, and a crossing at a fix the branch has no leg at gives the branch its own copy of the last leg ending there (`Northeast bound on V514-538 cross TNP VORTAC at or above 7900`: its own TNP hold to 7900).

Only a hold is copied; a crossing at a fix a direct or course leg already reached, like a second crossing at a leg that already has an altitude, is the `cross` `{"fix", "at_or_above"}` on the note of the group open since the last shared-tail marker, each group its own (a second crossing at another fix in the same group is left unread); with no group open it is the clause's note `cross`.

A turn still pending when the first group opens, given before it or after the shared legs ("climbing right turn, thence... ...aircraft departing ..."), is every group's first turn, unless the group opens in the same sentence as the on-course words that turn ("climb heading 270° to 2000 before turning right for courses between 300° CW 090°"); after a "." or ";" the turn is shared ("... before turning right. All other courses climb direct ABC.").

When a branch, a sector (`applies_to_courses`) or an other-courses group ends on course, its note gets `on_course` and `turn_on_course` ("... to 6600 before turning right. All other courses, ..."); an `on_course_when` group, on course by its own words, gets `turn_on_course` only. A sector or `on_course_when` group that opens after another group closes that group the same way.

A branch named by a direction ("Westbound", "Westbound aircraft", "Westbound departures", "Westbound (270° CW 360°) departures", "aircraft departing V-382 southeast bound") sets the course of its own radial legs that end at no fix and have no direction word of their own, by the same 90° rule (KOA 35: 066, inbound to MUE); a radial leg that ends at a fix keeps the radial's course ("eastbound climb on MUE R-246 to ABBEY INT": 246).

A name with more in it ("Westbound on V23", "Takeoff Westbound", HOM's "northeast through southwest bound (020 CW 210)") sets no direction. The direction ends where the next group opens (a branch, a sector, an `on_course_when` group, all other courses) and where the shared tail begins (a doubled ellipsis or "all aircraft").

In a group: a radial named again after a branch is a new leg, and a "climb to ALT" in a branch with no leg yet is the branch's `climb_to`.

Filler (consumed without a field): punctuation, ellipses, `then`, `thence`, `and`, `climb`, `climbing`, `continue`, `all aircraft`, `all other aircraft`, `all others`. `then`, `thence`, an ellipsis and a sentence end close a segment, which is what a "climb to ALT" with no leg of its own belongs to.

Shapes with one airport in cycle 2612 are kept because they are FAA phraseology the rest of the NAS uses too: "straight ahead" (runway heading), "at/above", "MCA ALT", "heading to NAV nn DME", "expect further clearance" (ATC phraseology), "pilots shall notify ... prior to" (the VCOA notification's wording), "turn to FIX", "or to intercept" (the route alternative), an "or" ending a clause (the alternative connector DDH and HII carry inside one clause).

The volumes' typesetting slips are read as the intended text: "heading of 249", "013°course", "lnbound", "GAL VOR/DME-072" (radial 072), a hold detail with no space after its comma, a hold side named against another navaid ("NE PMD VORTAC"), and an NDB hold's "104° bearing inbound".

The residue (route- or aircraft-type-specific branches, takeoff-minimum text that leaked into the procedure, radial-radial fixes, sea lanes) is coded by hand.

### Tests

```
uv run --with pdfplumber==0.11.11 pytest tools/tests/test_parse_textual_odps.py
```

Every clause text in the tests is copied from the cycle 2612 extractor output. Each shape has rows from two airports (or one, with the reason above), and the non-example rows are neighbouring real texts a rule must not match.

## Export into the ARTCC sidecars

```
uv run tools/odp/build_textual_odps.py export --legs <parse out>/<cycle> --artcc ZOA [--artcc ZLA ...] [--cache-dir .tmp/odp] --out src/Yaat.Sim/Data/ARTCCs
```

The export (`odp_export.py`) reads every `<VOL>.legs.json` of a parse cycle directory and writes one `<out>/<ARTCC>/Odps/<FAA ident>.json` per airport the named ARTCCs are responsible for; an ident that is a reserved Windows device name (`CON`, `PRN`, `AUX`, `NUL`, `COM1`-`COM9`, `LPT1`-`LPT9`) is written `<FAA ident>_.json` with its `airport` field bare, and `OdpLoader` strips one trailing `_` for the airport key.

An airport whose ARTCC was not named, or has no folder under `--out` in a refresh, is not exported and is listed in the summary. `--artcc` values are upper-cased; one that is not a `RESP_ARTCC_ID` in NASR stops the run with exit 2 and `unknown ARTCC <value>: not a RESP_ARTCC_ID in NASR` before anything is written or removed. A file in a named ARTCC's `Odps` folder that the run did not write is deleted and listed.

Output is UTF-8, LF, 2-space indent and fixed key order, so two runs over the same input are byte-identical.

### NASR

`nasr.py` reads the FAA 28-day NASR CSV subscription of the cycle's effective date, `https://nfdc.faa.gov/webContent/28DaySub/extra/<DD>_<Mon>_<YYYY>_CSV.zip` (cycle 2612 is `26_Nov_2026_CSV.zip`). It is downloaded once into `<cache-dir>/<cycle>/` and reused; nfdc answers 503 to the default urllib User-Agent, so the download sends a browser one. Six tables are read:

- `APT_BASE.csv`: `RESP_ARTCC_ID` by `ARPT_ID` decides which ARTCC an airport belongs to (`ICAO_ID` is accepted too).
- `APT_RWY_END.csv`: a runway end's `TRUE_ALIGNMENT` by `ARPT_ID` and `RWY_END_ID` (a leading zero ignored), less the airport's `APT_BASE` `MAG_VARN`, is the runway's magnetic heading the fix-less radial check below measures from.
- `AWY_SEG_ALT.csv`: the airway segments that leave a fix. A row whose `FROM_POINT` is the fix leads toward its `TO_POINT` on `MAG_COURSE`; a row whose `TO_POINT` is the fix leads toward its `FROM_POINT` on `OPP_MAG_COURSE`. Airway-gap rows (`AWY_SEG_GAP_FLAG` `Y`) are skipped, and a blank course is unknown.

  The MEA is whichever of `MIN_ENROUTE_ALT` and `MIN_ENROUTE_ALT_OPPOSITE` has a `_DIR` direction (`W BND`, `NE BND`) within 90° of that course, either column being either direction; with no direction set it is `MIN_ENROUTE_ALT`, and with the course unknown (or no direction within 90°) the higher. Where neither is published (T routes), `GPS_MIN_ENROUTE_ALT` and `GPS_MIN_ENROUTE_ALT_OPPOSITE` are read the same way.

  The MCA is the highest `MIN_CROSS_ALT` (or `MIN_CROSS_ALT_OPPOSITE`) of the same airway whose `MIN_CROSS_ALT_NAV_PT` is the fix and whose direction (`W BND`) is within 90° of the segment's course; a blank direction applies both ways, and no MCA in NASR means none is published. The MOCA is `MIN_OBSTN_CLNC_ALT`.
- `NAV_BASE.csv` and `FIX_BASE.csv`: the positions the intercept-course check below measures from. Only a `VOR`, `VORTAC`, `VOR/DME` or `TACAN` row answers for a radial's navaid (never a VOT, NDB or marker sharing the ident). A NASR directory passed to the export must hold both, besides `APT_BASE.csv`, `APT_RWY_END.csv`, `AWY_SEG_ALT.csv` and `DP_BASE.csv`.
- `DP_BASE.csv`: a "Use NAME DEPARTURE" referral resolves to the part before the dot of `DP_COMPUTER_CODE` (`BACHS2.BACHS` gives `BACHS2`) of the rows whose `DP_NAME`, or `DP_NAME` followed by `AMENDMENT_NO` (`BINAL TWO`), equals the name (spaces removed, case ignored, typographic apostrophes read as plain ones) and whose `SERVED_ARPT` lists the airport. A name matching several codes, or none, stays unresolved.

### Intercept courses

The parser's `CF` course along a navaid's radial to a fix is checked against NASR positions, VCOA legs included, because a radial named without a direction word does not say whether the fix lies toward or away from the navaid. The course is kept when the text gives a direction after the radial (inbound, outbound, a compass word). A leg to the navaid itself, or to a fix within 0.01 NM of it, flies inbound (radial + 180).

Otherwise it flies inbound when the previous position lies beyond the fix along the navaid-to-fix line, else outbound (the radial). The previous position is the airport for the clause's first leg with a fix, else the nearest earlier fix. When a position is not found, the course stays as parsed.

Every leg, a direction-cued one included, is also checked against its radial: when the bearing from the navaid to the fix differs from the radial plus the navaid's NASR magnetic variation by more than 5°, the leg is reported off-radial and kept as parsed. A clause naming the fix as the crossing of two radials ("JLI R-263/OCN R-083 to ROBNN") is parsed as a `CF` on the first navaid's radial.

### Fix-less radial legs

A `CA` or `CI` leg on a navaid's radial that ends at no fix, coded outbound (course = radial) and whose text has no direction word (inbound, outbound, a compass word), is checked against the heading flown into it. That heading is the previous heading leg's (the runway's when it flies runway heading) or the previous course leg's course; for the clause's first leg, the runway's magnetic heading from NASR. The first leg of a later branch or group is flown into from the leg before the groups (the runway's when there is none), not from the group before it. A VCOA's first leg, a leg after a leg to its own navaid (the station is passed), a leg after any other leg, and a leg in a branch named by a direction ("Northbound departures") are not checked.

d is the signed turn from that heading to the coded course, -180 to +180, positive right. The leg flies the reciprocal (radial + 180) under:

- rule A, when its published turn is right and d lies between -165 and -15, or left and d lies between +15 and +165 (a turn under 15° is a tidy-up, one over 165° a deliberate reversal);
- rule B, when the leg has no turn word, is not in a VCOA (which climbs over the airport, not off the runway), and |d| is over 90.

### File

| Field | Meaning |
|---|---|
| `schema`, `airport`, `icao`, `artcc`, `cycle`, `volume` | `1`, the FAA ident, the ICAO id or `null`, the ARTCC, and the parse output's cycle and volume. |
| `procedures` | One per parsed clause, in clause order. |

A procedure keeps the clause's `runway`, `text`, `status`, `guards`, `unparsed` and `legs`, adds `textHash` (the SHA-256 of `text`), and moves the notes the sim flies onto fields:

`onCourse`, `onCourseTurn`, `onCourseDirection`, `headingRange`, `headingRangeAlternatives`, `assignedHeading`, `referral` (`{name, sidId}`), `notAuthorised` (`{reason}`), `orNextClause`, `alternatives`, `alternativeFixes`, `groups`, `crossings`, `routeAltitudes`, `minimumAltitudes` and `vcoa`. The `vcoa` object is `{airport, atOrAbove, crossDirection, over, remainWithinNm, minimums, text, legs, onCourse, notes, unparsed}`:

`crossDirection` is the compass word the text gives for crossing the airport (`eastbound`, `south-westbound`) or `null`, `minimums` is `{ceilingFt, visibilitySm}`, the VCOA minimums of the runway's own text (a minimums phrase written after "for climb in visual conditions" ends at punctuation or the end, or before "for", "or", "remain" or "and"), else an "All runways" entry, else the minimums in the runway's VCOA paragraph.

`over` is `{ident, navaid, radial, dme, course}`, the navaid or fix a VCOA crosses when `airport` names one ("BLD VORTAC", "MARRG", "WAVOR (LHS 023/29 DME)") and NASR knows the ident near the airport: `navaid`, `radial` and `dme` only when the text defines the fix from a navaid, and `course` the magnetic course of the VCOA's first leg after it. `remainWithinNm` is the NM a `vcoa_remain_within` note publishes ("Remain within 4 NM"). Each is written only when the data has it.

A runway with its own non-VCOA entry and nothing else gets none; for an ALL clause or a runway with no entry, the airport's VCOA minimums when every runway that publishes them agrees.

The text read (`2200-3 for climb in visual conditions`, fractions such as `2 1/2` read, and the NAS variants: a space around the hyphen or before the fraction, "and" for the hyphen, a comma before "for", no "for", "or VCOA", "for a climb", singular "condition") or `null` with the summary line `  no VCOA minimums <ident> <runway>`, and a `vcoa_atc_approval` note in `notes` records the "obtain ATC approval" the text gives before the VCOA.

Every other note stays in `notes` as written; `runway_heading` is dropped because a heading leg with `heading: null` already means runway heading.

- Keys are camelCase; leg altitudes are `{atOrAbove, atOrBelow}`, holds `{inboundCourse, turn, side}`.
- Each leg carries `interceptAfter` (from the `intercept_after` note) and `interceptAirway` (an `intercept_airway` note goes onto the first course leg whose course is null; one with no such leg stays a note).
- A group is `{kind, when, leg, onCourse, turnOnCourse, cross, sector}`, `kind` being `branch`, `onCourseWhen`, `appliesToCourses` or `legsForOtherCourses`. An `onCourseWhen` group is on course by its own words; `sector` is set for `appliesToCourses`, whose `when` is the direction text. A `when` that names two or more sectors ("R-091 CW R-140 and R-231 CW R-280") is written with `sectors`, every sector in text order, and no `sector`.
- `minimumAltitudes` has one entry per fix and symbol (`MEA`, `MEA/MCA`, `6500/MCA`, …) that an IFR leg, a crossing or a group crossing gives: `{fix, symbol, segments: [{airway, toward, mea, mca, moca}]}`. A leg with no fix names its navaid; a leg with neither has `fix: null`. An entry is an unknown minimum when no segment gives every MEA or MOCA its symbol names (for an MCA-only symbol, when there is no segment): NASR publishing no MCA means there is none.

### Summary

One line per ARTCC, then the unresolved referrals, the unknown minimum altitudes and the removed files:

```
ZOA: <airports> airports, <n> procedures, <n> parsed, <n> referrals (<n> unresolved), <n> minimum altitudes (<n> unknown)
  unresolved referral <ident> <runway> <name>
  unknown minimum altitude <ident> <runway> <fix> <symbol>
  removed <path>
```

The course check reports on stderr:

- `odp-export: no position for <ident> (<airport> Rwy <rwy>[ VCOA]); course left at <course>` for each leg it could not place;
- then `odp-export: <n> intercept legs checked, <k> course reversed, <m> off-radial`, followed by `, <f> fix-less radial legs flipped` when a fix-less radial leg flipped;
- then one line per reversed leg, `  <airport> Rwy <rwy>[ VCOA] CF <fix> <navaid> R-<radial>: <old> -> <new>`;
- one line per off-radial leg, `odp-export: <airport> Rwy <rwy>[ VCOA] CF <fix> lies <n> deg off <navaid> R-<radial>`;
- one line per flipped fix-less radial leg, `odp-export: <airport> Rwy <rwy>[ VCOA] <type> <navaid> R-<radial>: <old> -> <new> (rule A|B)`;
- and one line per ARTCC whose airports were not exported because it was not asked for, `odp-export: <n> airports of <artcc> not exported (<idents>)`.

### Tests

```
uv run --with pdfplumber==0.11.11 pytest tools/tests/test_export_textual_odps.py
```

The NASR fixtures in `tools/tests/fixtures/odp/nasr/` are row cuts of the cycle 2612 subscription: each table's header and the rows the tests use.
