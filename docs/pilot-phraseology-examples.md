# Pilot Phraseology Examples — Reference Corpus

Source corpus for populating `PhraseologyRule.PilotVariants` over time. Compiled by Leftos
from prior ATC-app work; the items marked `[Complete]` were canonical readbacks in that app.
Used by YAAT's pilot AI (`src/Yaat.Sim/Pilot/PilotResponder.cs`) once the inversion machinery
ships in M10.1 and shortcut population begins in M10.x.

**Convention used below:**

- **BATC Line** — the formal, textbook ATC readback (matches the `PhraseologyRule.Pattern`
  inversion verbatim — what the controller would say and what M10.1's verbalizer emits).
- **Shorter** — common abbreviation / drop-words form. Pilot still legal phraseology.
- **Less strict** — informal but common variant; deviates from textbook order/structure.
- **Verbose** — conversational form. Uses fillers like "alright", "we'll", "thanks".
- **Variation** — alternate phrasing, similar length to the textbook.

The shortcuts depend on capture-name conventions in `PhraseologyRule` patterns. Where a
shortcut needs a different number formatting (e.g. "thirty-five" for 3500 instead of "three
thousand five hundred"), it uses a suffixed capture form like `{alt-tens}` or `{hdg-paired}`
that the verbalizer formatter knows how to render.

---

## Frequency / Contact

```
[Complete]
BATC Line: Ground 121.9 when ready, N696CL.
Shorter: Ground .9 when ready, N969CL.
(FAA phraseology says that 121 can be implied when referring to Airport frequencies.)
Shorter: .9 when ready, N969CL.
Shorter: Ground .9, N969CL.
Verbose: Ground on 121.9 when ready, N696CL.
Verbose: We'll contact ground 121.9 when ready, N696CL, thanks.
```

```
[Complete]
BATC Line: Contact Taipei Control 124.6, N696CL.
Variation: Taipei Control on 124.6, N696CL.
Shorter: Control on 124.6, N696CL.
Shorter: Control 124.6, N696CL.
Shorter: 124.6, N696CL.
```

## Taxi / Ground

```
[Complete]
BATC Line: Runway 28 taxi via S1, E, N696CL.
Shorter: Runway 28 via S1, E, N696CL.
Shorter: Runway 28 taxi S1, E, N696CL.
Less strict: Taxi S1, E to runway 28, N696CL.
Verbose: Alright, we'll taxi to runway 28 via S1, E, N696CL.
```

```
[Complete]
BATC Line: Ramp 27 taxi via A, B. Hold short runway 33, N696CL.
Shorter: Ramp 27 via A, B, short runway 33, N696CL.
```

```
[Complete]
BATC Line: Cross runway 33 at B. Continue taxi via B, C, G, N696CL.
Shorter: Cross 33 at B, then B, C, G, N696CL.
```

```
BATC Line: Exit right at A, N696CL.
Shorter: Right on A, N696CL.
```

```
(AI Ground, reasoned standby)
BATC Line: N696CL, stand by, company 737 pushing off gate S5.
Variation: N696CL, stand by, traffic pushing off gates S5 and S6.
Variation: N696CL, stand by, Airbus taxiing into the alley behind you.
Shorter: N696CL, stand by.
```

## Direct / Navigation

```
[Complete]
BATC Line: Roger. Cleared direct APU, resume own navigation, N696CL.
Shorter: Direct APU, resume own navigation, N696CL.
Shorter: Direct APU, own nav, N696CL.
Verbose: Alright, we'll head direct APU, then resume own navigation, N696CL, thanks.
```

```
[Complete]
BATC Line: Cleared direct to XLN, N696CL.
Shorter: Direct XLN, N696CL.
```

## Climb / Descend

```
BATC Line: Climb to FL190, N696CL.
Less strict: Up to FL190, N696CL.
```

```
BATC Line: [Climb/Descend] maintain FL190
Shorter: [Up/Down] to 190
Shorter: FL190
Verbose: We'll [climb/descend] and maintain FL190
```

```
BATC Line: [Climb/Descend] maintain 4,500
Shorter: Up/down to 4,500
Shorter: Up/down to 4.5 ("four point five")
Shorter: 4,500 (it's clear that this can't be anything except a non-flight level altitude)
```

```
[Complete]
BATC Line: OVG9ZA, Runway 34, descend to 4,900, N696CL.
Variation: OVG9ZA, Runway 34, down to 4,900, N696CL.
Shorter; OVG9ZA, Runway 34, 4,900, N696CL.
Verbose: Alright, we'll descend via OVG9ZA arrival to 4,900 feet, [Airport Name] runway 34, N696CL.
```

```
[Complete]
BATC Line: N696CL, ready for descent.
Verbose: [ATC Callsign], N696CL, we're approaching our top-of-descent and are ready for lower.
Variation: N696CL, we're at top-of-descent.
Variation: N696CL, top-of-descent.
```

```
[Complete]
BATC Line: Bali Center, Supergreen 695, crossing 9,800 for 12,000 direct LEBAH.
Shorter: Bali Center, Supergreen 695, 9.8 for 12, direct LEBAH.
```

## Heading

```
BATC Line: Turn [left/right] heading 200
Shorter: [Left/Right] 200
Shorter: Heading 200
Shorter: 200 ("two-zero-zero")
Verbose: Turning [left/right] to heading 200
```

A VFR aircraft given a cardinal (`FH E`) answers "proceeding eastbound" (northbound through northwestbound), not a heading.

## Speed

```
BATC Line: Maintain 250 knots
Shorter: 250 knots
Shorter: Speed 250 ("speed two fifty" / "speed two five zero")
Verbose: We'll maintain speed 250 knots
Verbose: [Slowing down / Speeding up] to 250 knots
Verbose / Playful: [Warp speed ahead / on the brakes], 250 knots
```

## Approach / Arrival

```
[Complete]
BATC Line: Zhuhai, N696CL, FL112 with information India.
Shorter: Zhuhai, N696CL, FL112 with India.
Variation: Zhuhai, N696CL, FL112, we have India.
Variation: Zhuhai, N696CL, FL112, we have India on-board.
```

```
[Complete]
BATC Line: QNH 1016 expect the ILS-Z 34 with the GUBLO transition, N696CL.
Shorter: 1016, expect the ILS-Z 34 with the GUBLO transition, N696CL.
Shorter: 1016, expect ILS-Z 34 from GUBLO, N696CL.
Shorter: 1016, expect ILS-Z 34 via GUBLO, N696CL.
```

```
BATC Line: Cleared direct GUBLO, cross GUBLO at or above 4,900, cleared ILS-Z 34, N696CL.
Shorter: Direct GUBLO, cross at or above 4,900, cleared ILS-Z 34, N696CL.
Shorter: Direct GUBLO at or above 4,900, cleared ILS-Z 34, N696CL.
Shorter: Direct GUBLO at or above 4.9, cleared ILS-Z 34, N696CL.
```

---

## Cross-cutting modifiers

Things that wrap around or modify any of the above readbacks. These are NOT simple
`PilotVariants` row entries — they need a small modifier layer in the verbalizer that
reads aircraft / context state.

### "Thanks" / "Alright" sprinkles (personality)

When the radio is quiet, a pilot may sprinkle `", thanks"` (before or after the callsign,
sometimes both) as a suffix, or `"Alright, "` as a prefix. Ties into a future
`PilotPersonality` enum and per-tick "radio busyness" measurement.

```
Example: Left heading 200, N696CL, thanks.
Example: Left heading 200, thanks, N696CL.
Example: Alright, we'll turn left heading 200, N696CL, thanks.
```

### Drop leading 1 in frequencies when radio is busy

When the radio is busy, pilots are much more likely to drop the leading 1 in frequency
readbacks AND switch to grouped-digit speech: `"twenty-two seventy-five"` instead of
`"one two two point seven five"`. **Implemented** for the spoken contact readback only
(`SpokenFormDraws.DrawGroupedContactFrequency`, `PhraseologyVerbalizer.FrequencyToWords(double, bool)`;
see `docs/solo-training-pilot-speech.md`).

### FAA: drop trailing 5 in `.XX5`

FAA controller training (per 8.33 kHz spacing): the trailing `.XX5`/`.XX0` digit can be
dropped because there's never both `.XX0` and `.XX5` sharing the first 5 digits. Phrased as
"only the first two decimal digits". **Likely don't implement — would confuse users.** Note
here so future readers know the rule exists but is intentionally elided.

### Shortened GA callsigns — FAA

After initial contact, FAA domestic GA callsigns (e.g. `N835LC`, but **NOT** foreign GA like
`CLDTS`) can be shortened to `N` + last 3 chars: `"N5LC"`. Also `[type] [last-3]`:
`"Cessna 5LC"`, `"Bonanza 5LC"`.

**Implemented:** the `N` + last three form, spoken ("november three alpha bravo"), gated on
`HasControllerAcknowledgedInitialContact` and drawn by `SpokenFormDraws`
(see `docs/solo-training-pilot-speech.md`). **Not implemented:** the `[type] [last-3]` form,
which would need an aircraft-type lookup for the `[type] 5LC` spoken form.

Foreign GA callsigns are NEVER shortened by FAA controllers in spoken transmissions.

### Shortened GA callsigns — ICAO

After initial contact, ICAO callsigns shorten to first letter + last two letters:
`"D-IACG"` → `"Delta Charlie Golf"`. Requires the same initial-contact state plus a
locale flag (`PilotLocale.Faa` / `PilotLocale.Icao`). **Not implemented**: the first-letter-plus-last-two form is out of scope per [solo-training-pilot-speech.md](solo-training-pilot-speech.md#activity-aware-readback-shortening) (Rejected alternatives), unlike the N-number shortening above.

---

## Pilot-initiated utterances (no controller equivalent)

These don't invert from `PhraseologyRule` because no controller phrase produces them.
They live in `PilotResponder` directly as pilot-only templates, fired by phase transitions
or proactive timers (M10.4):

- **Top-of-descent ready:** `"Center, N696CL, ready for descent."`
- **With you / on frequency:** `"NorCal Approach, N696CL, descending to ten thousand."`
- **Going around volunteered (M10.5):** `"Going around, N696CL."`
- **Unable (M10.5):** `"Unable, N696CL."` / `"Unable, we're at the gate, N696CL."`
- **Pre-handoff sign-off (M10.4):** `"Departure on 125.35, N696CL, good day."`
- **Pushback re-ask:** `"Oakland Ground, still waiting on pushback at gate S7."` / spoken `"Oakland Ground, november one two three alpha bravo, still waiting on pushback at gate sierra seven."` — the one short form after `STBY` (150 s) or silence (120 s), repeated at every re-ask, with no ATIS.

### Spawn check-ins (M10.1 + M10.1.1)

Fired by phase entry hooks (or after a short delay) when `SoloTrainingMode` is on. Both IFR
and VFR aircraft fire these — VFR ramp departures call ground too, etc. Templates live in
`PilotResponder` (`BuildReadyToTaxi`, `BuildHoldingShortReady`, `BuildLinedUpReady`,
`BuildOnFinal`); the ready-to-taxi, holding-short, lined-up and on-final words come from `PilotWords` in `src/Yaat.Phraseology/`.

The ATIS letter comes from `PilotResponder.ResolvePrimaryFieldAtisLetter` (the scenario's `AtisLetter`, defaulting to Alpha), and the ", with information X" clause is dropped when the ARTCC config has no ATIS position at the primary field.

| Phase | Trigger | Template |
|---|---|---|
| `AtParkingPhase` | 5 s after spawn | `"[N696CL] ground, november six niner six charlie lima at the ramp, with information Alpha, ready to taxi."` |
| `HoldingShortPhase` (DestinationRunway reason — the assigned departure runway, not an intermediate crossing) | `OnStart` | `"[N696CL] tower, november six niner six charlie lima holding short runway two eight right, ready for departure."` |
| `LinedUpAndWaitingPhase` | 90 s after entry, no `DepartureClearance` (FAA controller-reassert interval) | `"[N696CL] tower, november six niner six charlie lima runway two eight right, ready."` |
| `FinalApproachPhase` (spawn-on-final, IFR with active approach) | `OnStart`, gated by `!HasMadeInitialContact` | `"[AAL123] tower, american one twenty three, ILS two eight right."` |
| `FinalApproachPhase` (spawn-on-final, VFR or no approach) | `OnStart`, gated by `!HasMadeInitialContact` | `"[N696CL] tower, november six niner six charlie lima three-mile final runway two eight right, with information Alpha."` |

The IFR-with-approach branch derives the spoken approach name from `ApproachClearance.ApproachId`:
- `I28R` → "ILS two eight right"
- `R28R-Y` → "RNAV Yankee two eight right"
- `VIS28R` → "visual approach runway two eight right"
- `V28R` → "VOR two eight right" / `L28R` → "localizer two eight right" / `N28R` → "NDB two eight right"
- Unrecognized prefix → NATO-spelled fallback

The VFR/no-approach branch uses `Math.Round(GeoMath.DistanceNm(position, threshold))`,
clamped to a minimum of 1 — an aircraft spawning at 0.3 nm reads back "one-mile final".

### Airborne-spawn check-ins (M10.1.2)

When an aircraft is first ticked airborne and `!HasMadeInitialContact`,
`PilotProactive.TickAirborneCheckIn` fires a one-shot check-in into
`PendingNotifications`. Branches on `Scenario.StudentPositionType` (canonical codes:
`TWR`/`APP`/`CTR`/`GND`) × `aircraft.FlightPlan.IsVfr` × VFR intent (inbound /
transit / no-destination).

A VFR check-in is the full initial call: facility, callsign, type, position, altitude and request. The type is the ICAO designator in the terminal form and the first spoken name ("skyhawk") in the spoken one, dropped when the aircraft has no type. "one mile" is singular. The position is distance and direction from the primary airport, and the VFR columns of the table below differ in the request clause.

**Direction** uses an 8-point compass quantizer (north / northeast / east / southeast
/ south / southwest / west / northwest) over the bearing **from the airport to the
aircraft** — i.e. "five miles south" means the aircraft is south of the airport.
**Heading-bound** uses a 4-point quantizer (northbound / eastbound / southbound /
westbound) over the aircraft's true heading. **Altitude** renders via
`AtcNumberParser.AltitudeToWords`: sub-FL180 as "N thousand [M hundred]", FL180+ as
"flight level X X X" (digit-by-digit). **Distance words** are single words for 1–9
("five miles") and digit-by-digit for ≥10 ("one zero miles", "one five miles").
**Airport** in Center templates is NATO-spelled ("KOAK" → "kilo oscar alpha kilo").

| Student position | IFR | VFR landing at the primary airport | VFR not landing there, track enters a Class B within 300 s | VFR not landing there, no Class B ahead |
|---|---|---|---|---|
| `TWR` | Direct-to-tower (rare): `"[callsign] tower, [spoken] runway [rwy], with information Alpha."` (drops " runway [rwy]" when destination runway unknown) | `"[callsign] tower, [spoken], [type], [dist] miles [direction] at [altitude], inbound for landing, with information Alpha."` | `"[callsign] tower, [spoken], [type], [dist] miles [direction] at [altitude], request transition [heading]bound[ to [destination]]."` (never Bravo wording to a tower) | same as the Class B column |
| `APP` | sub-FL180: `"[callsign] approach, [spoken] level [altitude], with information Alpha."` / FL180+: `"... [spoken] flight level [FL], with information Alpha."` | `"[callsign] approach, [spoken], [type], [dist] miles [direction] at [altitude], request landing, with information Alpha."` | `"[callsign] approach, [spoken], [type], [dist] miles [direction] of [airport-spelled] at [altitude], request Bravo transition [heading]bound[ to [destination]]."` | `"... request flight following to [destination]."`, or with no destination `"... request flight following, VFR [heading]bound."` |
| `CTR` | FL180+: `"[callsign] center, [spoken] flight level [FL]."` (no ATIS suffix — Class A enroute) / sub-FL180: `"... [spoken] level [altitude], with information Alpha."` | Center does not handle landings: the request is the Class B or flight-following form of the columns to the right | `"[callsign] center, [spoken], [type] at [altitude], [dist] miles [direction] of [airport-spelled], request Bravo transition [heading]bound[ to [destination]]."` | `"... request flight following to [destination]."`, or `"... request flight following, VFR [heading]bound."` |
| `GND` | skip | skip | skip | skip |

To approach or center, a destination that is the Class B's own airport or inside its surface area makes the request flight following to that destination, not a Bravo transition (AIM 3-2-3.d.2). A Bravo check-in is recorded as that Class B's airspace-entry request, so the pilot does not ask for the same Class B a second time; any other VFR check-in is recorded as an `InitialContact` request. The direction of flight (`[heading]bound`) is the four-point quantizer over the aircraft's present heading. Position is anchored `"of [airport-spelled]"` for approach not landing and center, and bare for a tower, which the field itself anchors.

**Unanswered check-in.** A VFR check-in no controller answers draws one re-call 45 s after the last asking: `"[facility], [callsign], how do you hear me?"` (AIM 4-2-3.a.3), not the whole call again. Any controller transmission to the aircraft answers it, `STBY` and `ROGER` included; a scripted timed preset does not. After the re-call the request closes silently. It never holds back the Class B request or "unable to hold".

An ATC-assigned heading or speed that stands is stated too (AIM 4-4-12.l), heading first, after the
altitude/runway clause and before the ATIS suffix (IFR) or the intent (VFR); nothing is added when none
stands. Examples: `"..., level one two thousand, heading two seven zero, assigned two five zero knots, with
information Alpha."`, `"..., assigned maximum forward speed, ..."`, `"..., assigned Mach point seven eight, ..."`;
a floor or ceiling reads "assigned two five zero knots or greater" / "or less". The terminal form digits:
"heading 270", "assigned 250 knots", "assigned Mach .78".

Skip cases: `StudentPositionType` null or unrecognized; `HasMadeInitialContact` already set;
`SoloTrainingMode` off; aircraft on ground; airport position lookup returns null.
