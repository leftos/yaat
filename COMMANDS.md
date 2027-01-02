# YAAT Command Reference

Complete reference for all YAAT commands. For a quick introduction to issuing commands, see [Getting Started](GETTING_STARTED.md#step-5-issue-your-first-command). For student-oriented solo workflow, see the [Solo Training Guide](SOLO_TRAINING.md).

## Table of Contents

- [Solo Training Command Differences](#solo-training-command-differences)
- [Command Basics](#command-basics)
  - [Selecting an Aircraft](#selecting-an-aircraft)
  - [Syntax](#syntax)
  - [Fix Arguments](#fix-arguments)
  - [Altitude Arguments](#altitude-arguments)
  - [Runway Designators](#runway-designators)
  - [Command Chaining](#command-chaining)
  - [Conditional Blocks](#conditional-blocks)
  - [Wait Commands](#wait-commands)
  - [The Conditional List](#the-conditional-list)
- [Quick Reference](#quick-reference)
  - [Heading](#heading)
  - [Altitude / Speed](#altitude--speed)
  - [Squawk / Transponder](#squawk--transponder)
  - [Navigation](#navigation)
  - [Ground](#ground)
  - [Helicopter](#helicopter)
  - [Hold](#hold)
  - [Approach / Procedures](#approach--procedures)
  - [Tower](#tower)
  - [Pattern](#pattern)
  - [Track Operations](#track-operations)
  - [Display Operations](#display-operations)
  - [Strip / Data Operations](#strip--data-operations)
  - [vTDLS (Pre-Departure Clearance)](#vtdls-pre-departure-clearance)
  - [ASDE-X Display State](#asde-x-display-state)
  - [Flight Plan](#flight-plan)
  - [Consolidation](#consolidation)
  - [Sim Control](#sim-control)
- [Detailed Command Documentation](#detailed-command-documentation)
  - [Ground Commands](#ground-commands)
  - [Helicopter Commands](#helicopter-commands)
  - [Tower Commands](#tower-commands)
    - [CTO Departure Modifiers](#cto-departure-modifiers)
  - [Pattern Commands](#pattern-commands)
  - [Approach Options](#approach-options)
  - [Approach Control Commands](#approach-control-commands)
  - [Direct To (DCT)](#direct-to-dct)
  - [Navigation Commands](#navigation-commands)
  - [Speed Management](#speed-management)
  - [Holding Patterns](#holding-patterns)
  - [Hold Commands](#hold-commands)
  - [Track Operations](#track-operations-1)
    - [Active Position](#active-position)
    - [Track Commands](#track-commands)
    - [Note](#note)
    - [Half-Strips](#half-strips)
    - [vTDLS (Pre-Departure Clearance)](#vtdls-pre-departure-clearance-1)
    - [Coordination (Rundown List)](#coordination-rundown-list)
  - [Consolidation](#consolidation-1)
  - [Delayed Aircraft Commands](#delayed-aircraft-commands)
  - [Hold for Release (HFR / REL)](#hold-for-release-hfr--rel)
  - [Active Runways (ARWY)](#active-runways-arwy)
  - [Timer (TIMER / TMR)](#timer-timer--tmr)
  - [Bookmarks (BM)](#bookmarks-bm)
  - [Add Aircraft (ADD)](#add-aircraft-add)
  - [Global Commands](#global-commands)
  - [Auto-Delete on Hold-Short](#auto-delete-on-hold-short)
  - [Force Override Commands](#force-override-commands)
  - [Warp Commands](#warp-commands)
  - [Say Commands](#say-commands)
- [Glossary](#glossary)
  - [Fix-Radial-Distance (FRD)](#fix-radial-distance-frd)

## Solo Training Command Differences

Most commands work the same in Solo Training and RPO mode. The differences below matter because Solo Training uses simulated pilot speech and Session Report evidence, while RPO mode keeps convenience shortcuts for a human operator.

| Situation | Solo Training form | RPO mode shortcut or behavior | Notes |
|-----------|--------------------|-------------------------------|-------|
| Traffic advisory | `RTIS <clock> <miles> <direction> <type> [altitude]` | `RTIS <callsign>`, bare `RTIS`, and `RTISF` are RPO conveniences | The structured form records the advisory content for Session Report scoring. Matching is tolerant — it resolves the best-matching traffic within realistic bands, altitude is optional, and a within-tolerance but imprecise call still counts (adds a low-severity coaching note). Accepted soft-fails still count as advisory proof because the instruction was issued. |
| Field advisory | `RFIS <clock> <miles>` | Bare `RFIS` and `RFISF` are RPO conveniences | The structured form gives the pilot field-position information, records visual-approach field proof, and runs the normal field-acquisition flow. |
| Safety alert | `SAFAL <clock> <miles> [L\|R] [C\|D]` | Same syntax | Resolves a target by clock position and whole-mile distance. It proves a safety alert for that recipient-target pair, but does not set traffic in sight or satisfy `FOLLOW`. |
| Wake advisory | `CWT`, `CTO ... CWT`, or `CLAND [NODEL] CWT` | Same syntax | Records caution-wake-turbulence proof. Bare `CWT` proves only when the Session Report sees exactly one current wake-advisory context for that aircraft. |
| VFR Class B entry | `CLBRV`, `CBRV`, or `BRAVO` | Same syntax | In Solo Training, this clears the aircraft into one Class B (the one it waits on, else the one it is inside, else the first it will enter within two minutes; nothing changes when there is none) and satisfies that Class B's entry gate; a vector, direct, pattern entry or approach clearance into the Bravo does too. The clearance is not good for another Class B, and ends on a full-stop landing or two minutes after the aircraft has left that Class B for good. |
| VFR remain outside Class B | `RMOB [minutes]` | Same syntax | In Solo Training, tells the pilot to remain outside that Class B (the one it waits on, else the nearest within 30 NM): it reads back "remain outside the bravo", holds at the boundary, takes no implicit clearance into it and ends any clearance for it until an explicit `CLBRV`. `minutes`, 1 to 60, is the time to expect clearance. See Track Operations. |
| Altitude into a Class B shelf | `CM`, `DM` or an at-or-above altitude at or above a shelf floor | Flown as given | In Solo Training, an uncleared VFR pilot in any airborne phase levels beneath the shelf and says "unable, that'd put us in the bravo, we can do 2000", once per command; `CLBRV` lifts the cap. An at-or-below restriction draws nothing. |
| Class C contact without a maneuver | `STBY`, `STANDBY`, `ROGER`, or `RGR` | Same syntax | In Solo Training, this can establish two-way communications for Class C when targeted at that aircraft. It does not satisfy a separate pending pilot request. |
| Say again | `AGAIN` or `AGAIN CS`, with or without an aircraft selected | Refused: no pilot speaks on the frequency | Solo Training only. With no aircraft the pilot whose call awaits a response, else the last to transmit, repeats; see Track Operations. |
| Pilot tuned to another position | A radio instruction is not heard: no readback, no action, and a terminal warning `N123AB is not on your frequency (on OAK_TWR)` | Heard: no pilot speaks | Applies to a connection signed in with the CID of a CRC session at the student position. Scope, track and strip entries, `APT`, verbatim `SAY` and `RFISF`/`RTISF` are exempt; see Working The Frequency in the Solo Training guide. |
| Visual follow | Structured `RTIS` first, then `FOLLOW` or `CVA ... FOLLOW` | RPO mode can use forced traffic-in-sight shortcuts | The aircraft must have reported the traffic in sight before visual follow behavior can start. |

Solo Training rejects the RPO-only forms with guidance such as `Use RTIS <clock> <miles> <direction> <type> [altitude] in solo training` or `RFISF is RPO-only; use RFIS <clock> <miles> in solo training`.

## Command Basics

Type commands in the command bar at the bottom of the YAAT window and press **Enter**.

### Selecting an Aircraft

Type the callsign (or any partial match that uniquely identifies one aircraft) before the command:

```
UAL123 FH 270
```

A partial match that fits several aircraft is not sent. In the command box, **Enter** then lists them so you can [pick one](USER_GUIDE.md#command-input); the same holds for a callsign argument such as the one after `FOLLOW`.

You can also select an aircraft without sending a command: type the callsign and press the aircraft select key (**Numpad +** by default). This selects the aircraft and clears the input.

If an aircraft is already selected (clicked in the grid or via the select key), you can omit the callsign:

```
FH 270
```

### Syntax

YAAT uses a unified command scheme that accepts aliases from both ATCTrainer and VICE. Commands are space-separated by default (e.g., `FH 270`), but numeric arguments can be written without a space when unambiguous (e.g., `FH270`, `H270`, `CM240`). This concatenation works for any verb with a numeric argument.

Commands typed with no separator between them are split greedily: each verb takes the longest run of words it accepts, backing off to a shorter run when the longer one leaves a tail that is not itself a command. So `DCT FOZZY CM 5200` is `DCT FOZZY, CM 5200` even though `CM` is also a fix name.

`H` is an alias of Fly Heading (`H 270` or `H270`); fly present heading is `FPH`, `FCH` or `FH PH`. `T` is shared: `T30L` is relative left 30°, `T30R` is relative right 30°.

Aliases are fully editable in **Settings › Command verbs**.

Commands beginning with `.` are client-local — they act on your own displays and are never sent to aircraft.

These are YAAT's [radar markers](USER_GUIDE.md#radar-markers) (`.ff <fix> [fix ...]`, `.marker`, `.markers` and `.nomarkers`, which pin and clear markers on the Radar that last had focus, else the main window's Radar; they echo `Radar markers updated`, `Radar markers updated; unknown fix: X` or `Radar markers cleared`),

the [distance measuring tool](USER_GUIDE.md#measuring-distance-and-bearing) (`.rbl`, `.norbl`, with `*T` accepted as the CRC STARS spelling of `.rbl` — `.rbl A B` / `*T A B` draws a line on the map surface that last took focus or a press (Radar or Ground; the Radar before any) between two named points, each a fix, an FRD, or a callsign),

the Radar's [toolbar commands](USER_GUIDE.md#radar-1) (`.scope range <0.125-256>` (`<0.25-1300>` under ERAM), `.scope profile <stars|eram|mixed>`, `.scope datablock <default|euroscope>`, `.scope brite <group> <value>`, `.scope map <id> <on|off>`, `.scope db <item> <value>`, `.view <ssa|ca|rpoq|crr|wxr|altim|code> <on|off|dock>`, `.view <ssa|ca|rpoq|crr|wxr|altim|code> tear <corner> <dx> <dy>`, `.view check <pos|emerg|on|off|dock>`), and any [CRC aliases](USER_GUIDE.md#crc-aliases) read from your CRC installation.

### Fix Arguments

A fix argument is a NavData fix name, an [FRD](#fix-radial-distance-frd) or a military route point. When none of those knows the name, a command addressed to an aircraft also accepts a terminal waypoint from the CIFP of that aircraft's destination airport, then its departure airport (`CFIX CFBMS` for an aircraft bound for KBCT). No other airport is searched, and an unknown name is refused. STAR body fixes and airway fixes are not affected.

A fix argument names an airport only by its full ICAO id (`KCCR`, `KPAO`). The bare letter FAA id of an airport that has an ICAO id (`CCR`, `PAO`) is an unknown name, unless a navaid of the same id exists in the US (`SAC`) or a NavData fix of that id lies within 1 NM of the airport (`DCT IAD` flies to the IAD fix). An FAA id with a digit (`O27`), or the letter id of an airport with no ICAO id (`HEY`), is still accepted. Command completion offers only the names that are accepted.

Commands and tools that name a location rather than a fix to fly to still take the bare airport id, alone or as an FRD anchor (`WARP PAO090005`): the typed `WARP` command, `ADD ... @`, [radar markers](USER_GUIDE.md#radar-markers), `.rbl` and ERAM/CRC location fields.

### Altitude Arguments

Altitude arguments (used by CM, DM, LV, GA and every other command that takes an altitude) accept three formats (a `GA` altitude must be at least 500 ft above the airport, or the go-around is refused):

| Format | Example | Result |
|--------|---------|--------|
| Hundreds (1-3 digits) | `050` | 5,000 ft |
| Feet (4+ digits) | `5000` | 5,000 ft |
| AGL (airport`+`altitude) | `KOAK+010` | 1,000 ft above KOAK field elevation |

A climb above the aircraft type's ceiling is refused whatever the format (see [Speed Management](#speed-management)).

The hundreds-vs-feet rule goes by the number of digits: one to three digits are hundreds of feet (`6` and `006` are 600 ft, `999` is 99,900 ft, the most the hundreds form reads), four or more are feet (`0500` is 500 ft, `5000` is 5,000 ft).
The number is digits only: a sign (`+050`), a space or zero is refused.
This applies to both numeric and AGL formats — `KOAK+010` means 1,000 ft AGL, `KOAK+1500` means 1,500 ft AGL.
The airport code can be FAA (e.g., `OAK`) or ICAO (e.g., `KOAK`), followed by `+` and the AGL value.

Every YAAT command that takes an altitude reads it this way: `CM`, `DM`, `LV`, `GA`, `CTO` and its forms, `CFIX` and a constrained `DCTF`, `CVIA`, `DVIA`, `LA`, `REPORT REACHING`/`LEAVING`, the `A` floor of a pattern entry, `CVA` and `CAR`, and the `VP` and `FP` VFR altitude.
`TA` and `CRUISE` read it too but keep the hundreds a data block carries, so they take whole hundreds only.
The exceptions are fields that keep another system's notation: `QQ`, `QR`, `QZ` and `PRA` read ERAM's hundreds fields, and the IFR altitude of `FP` and `DA` is a flight-plan field.
A command's canonical text (what a recording and the terminal keep) writes an altitude so it reads back as the same feet: from 1,000 ft up as feet (`5000`), below that a whole hundred as three-digit hundreds (`005`) and anything else as four-digit feet (`0550`).

### Runway Designators

Runways are written in FAA form, with the leading zero dropped for single-digit runways — type `8R` and `9`, not `08R` and `09`. Both are accepted everywhere a runway is taken (taxi, runway crossings, takeoff and landing clearances, and approaches, where `I8R` resolves the same as `I08R`), and YAAT displays runways the same way — on the radar datablock, in the aircraft list and context menus, on the ground map and hold-short labels, in pilot read-backs, and in the Session Report.

### Command Chaining

Commands can be combined using `,` (parallel) and `;` (sequential):

- **Parallel (`,`)** — execute simultaneously:
  ```
  CM 050, FH 090
  ```
  Climb to 5,000 ft **and** turn to heading 090 at the same time.

- **Sequential (`;`)** — execute in order, waiting for the previous block to complete:
  ```
  CM 050, FH 090; FH 180
  ```
  Climb and turn simultaneously. Once the lateral part of the first block is complete, turn to heading 180; the climb continues if it has not reached 5,000 yet. For altitude-specific sequencing, use `LV` or numeric `AT`.

- **Combined:**
  ```
  CM 014, FH 090; FH 180; DCT MYCOB
  ```
  Climb to 1,400 ft and turn to 090. Then turn to 180. Then proceed direct MYCOB.

- **`;` after a direct or `CFIX` waits for its last typed fix.** `DCT SUNOL ALTAM; CM 100` starts the climb when the aircraft reaches ALTAM, with the rest of its route still ahead, not when the whole route is flown out. A fix cut from the route unflown (`DEPART` from an earlier fix, a runway change) drops what waits behind the direct instead (see below).

- **`;` after a speed waits for the speed.** `SPD 170; DM 060` slows to 170 kt first and starts the descent only once it has slowed, which from a high speed can take a minute or two. `SPD 170, DM 060` slows and descends at once.

- **Word aliases (`AND` / `THEN`)** — `AND` is a case-insensitive alias for `,` and `THEN` is a case-insensitive alias for `;`. Both are substituted at parse time, so `CM 014 AND FH 090 THEN FH 180` is treated exactly like `CM 014, FH 090; FH 180`. The aliases are skipped inside `SAY` / `SAYF` literal text and a `STBY` / `STANDBY` reason, so `SAYF READING YOU LOUD AND CLEAR` is transmitted verbatim.

Chaining also works for the STARS ownership commands — track (`HO`, `ACCEPT`, `TRACK`, `DROP`, `PO`, …), coordination (`RD…`), strip, and TDLS — so `HO 3G; ACCEPT` initiates a handoff and then accepts an inbound one on a single line. These are immediate, so `;` and `,` both just run them in order; the response reads `<first> ; then <second>` for `;` and `<first>, <second>` for `,`.

**Failure mid-chain aborts the remainder.** Only the first block of a chain is validated when you send it; later blocks are validated when their turn comes.

If one of them fails then (unknown taxiway, unresolvable handoff position, …), the rest of *that* chain is discarded and an amber warning names both the failed command and the discarded ones — the follow-on instructions were premised on the failed one, so they must not execute as if it had succeeded. Conditionals queued by other, separate transmissions are unaffected. Each transmission's blocks advance on their own, so a pending conditional never holds a later transmission's chain.

**A `;` after a join or a departure waits for it.** `JRADO SNS264; DCT SHOEY` flies the join outbound first, then goes direct: the next block waits until the aircraft has intercepted the radial (within 3°) and reached the outbound heading.

After `DEPART` it waits until the fix is reached and the departure heading flown; after `JRADI` or `JAWY`, until the aircraft is established on the inbound course or tracking the airway (turned onto it, within 3° of the course to the active fix, not station passage or the airway's end). `LV 011 FH 329; JRADO SNS264; DCT SHOEY` runs all three in order.

**A later heading cancels a pending join.** A separate transmission that gives a heading (or any lateral instruction) before the aircraft joins drops the pending `JRADO`/`JRADI`/`JAWY`/`DEPART` and every later block of that transmission, including its altitude and speed parts: after `JRADO SNS264; DCT SHOEY, CM 070`, a typed `FH 360` drops the join, the DCT and the CM. A heading that fires from `AT` or a preset does the same when it fires. A heading or direct that replaces a running direct also drops what is queued behind it in its transmission (altitude, speed, squawk, frequency change, conditional items); the warning names each item (`queue cleared by FH 270 (lost: CM 050)`) and the aircraft keeps its last altitude.

**Chaining behind a hold or follow.** `HOLDP`, the VFR holds (`HPPL`/`HPPR`/`HPPH`/`HFIXL`/…), and `FOLLOW` install behavior that continues until you end it — an *untriggered* command chained behind one (`HOLDP OAK 180 1M R; FH 090`) cannot execute until the hold is cancelled or further clearance is issued, and the dispatch warns you so up front.

The chain still queues (the `FH 090` flies once the hold ends), and *conditional* tails (`HOLDP …; LV 40 FH 090`) fire normally during the hold. The ground follow `FOLLOWG` is different: it ends on its own at a runway hold-short it may not cross (or, once the lead departs or is deleted, when it comes to rest clear of any runway), so `FOLLOWG UAL123; CROSS 28R` chains normally with no warning.

When the auto-cross mode covers 28R the `CROSS` is redundant: it is dropped as the follow starts, also when the `FOLLOWG` waits for a condition (`AT F1 FOLLOWG UAL123; CROSS 28R`), and nothing waits behind the follow. Steps chained behind it (`FOLLOWG UAL123; CROSS 28R; HOLD`) run once the follower is across.

A bare `CROSS` right behind a `FOLLOWG` (`FOLLOWG UAL123; CROSS`) is for one runway: the one whose bar the aircraft stands at, else the next one on its way as the follow starts. It is dropped when the auto-cross mode covers that runway; otherwise it clears that runway and no other.

An `HS` of a runway chained right behind a `FOLLOWG` (`FOLLOWG UAL123; HS 28R`, `FOLLOWG UAL123; CROSS 28L; HS 28R`) is in force as the follow starts, whatever the auto-cross mode. An `HS` of a taxiway (`HS B`), a `CROSS` with its own `HS`, and any step with a condition (`AT F HS 28R`) stay queued behind the follow.

The same holds when the `FOLLOWG` itself waited for a crossing (`CROSS 1L; FOLLOWG UAL123; CROSS`). When a queued `FOLLOWG` starts, its `[Executing]` line also says what the chained `CROSS` cleared, what the chained `HS` holds, and each hold short the `FOLLOWG` ended (`HS 1R; FOLLOWG UAL2` behind another leader: `[Executing] Follow UAL2, hold short of runway 1R ended`).

**Commands that cannot be chained.** Sim-control and room-wide commands — `PAUSE`, `UNPAUSE`, `SIMRATE`, `SPAWN`, spawn/flight-plan creation, `TIMER`, `NOTE`/`RMK`, `CONSO`/`DECONSO`, the `…ALL` bulk commands, and similar — are rejected in a chain with *"{verb} cannot be part of a chained command"*. `DEL` and `DEST`/`APT` **do** chain (`CROSS 19R; DEL`, `AT 5000 APT OAK`), and so do `SQALL`, `SNALL` and `SSALL`, each running when its block runs (`SQALL; WAIT 30 SNALL`); a squawk beside a track, coordination, strip or TDLS command on the same line is refused with the same wording.

**A `,` sibling of a tower command is judged by the aircraft's phase.** In `CTO, SPD 230`, a later command the phase refuses refuses the whole transmission: the aircraft is not cleared for takeoff, nothing after a `;` queues, and the response is `unable speed 230 knots: aircraft is lined up and waiting on the runway; only CTO/CTOC, CM/DM, or DEL apply`. A sibling the phase allows applies.

A queued or conditional block is judged the same way when it fires: every command of it, the first one and a single-command block included, against the phase the aircraft is in then. A command the phase rejects refuses the block with the text it gets typed live, nothing of the block applies, and the rest of the transmission is discarded: `TAXI B3; AT B3 FH 270` warns `{callsign} AT B3 FH 270: aircraft is taxiing; only HOLD/RES, CROSS, HS, SPD, or FOLLOWG apply, or issue a new TAXI — rest of transmission discarded: …`, and a later command reads `unable {command}: {reason}`. Give a speed with a takeoff clearance as its own block (`CTO; SPD 230`).

**`APT` at the front of a `,` block applies first.** `APT OAK, ELB 28L 4, CLAND` moves the flight plan before the pattern entry resolves its runway, so the entry finds 28L at OAK. The destination change stays applied even if the manoeuvre is then refused, and the response says so (`Destination changed to KOAK; but Runway 35L not found at OAK`). Every other command in a `,` block keeps its place.

On an airborne aircraft `APT` also switches its ground layout to the new airport's, so the commands after it resolve names there (`APT OAK, LAND @HELI1` from a helicopter bound for KSFO lands at KOAK's HELI1); on the ground nothing moves. `APT` also sets the airport the pilot flies direct to when its route runs out (a scope or Flight Plan Editor destination change does not), and turns an aircraft already flying direct to the old one, or holding over it, toward the new airport.

An aircraft low over the field its current layout covers (within 0.3 nm of that layout, at or below 500 ft above the field) keeps that layout and only its destination changes. Scenario presets and triggered blocks (`LV 5 APT OAK, LAND @HELI1`) behave the same as typed commands.

### Conditional Blocks

Use `LV` (level at altitude) and `AT` (at fix) to trigger blocks on specific conditions instead of waiting for the previous block. Conditional blocks in a chain are watched while the earlier block continues, until YAAT reaches an ordinary untriggered block:

- **LV** — triggers when the aircraft reaches an altitude:
  ```
  LV 050 FH 270
  ```
  When reaching 5,000 ft, turn to heading 270.

- **AT** — triggers when the aircraft reaches a fix, intercepts a radial, reaches an [FRD](#fix-radial-distance-frd) point, or arrives at a ground entity (taxiway, named spot, parking, or two-taxiway intersection):
  ```
  AT SUNOL FH 180
  ```
  When reaching SUNOL (within 0.5 NM), turn to heading 180.

  ```
  AT SUNOL090 FH 270
  ```
  When crossing radial 090 from SUNOL, turn to heading 270. (Fix-Radial format: `{fix}{radial:3}`)

  ```
  AT SUNOL090020 FH 270
  ```
  When reaching 20 NM on the 090 radial from SUNOL (within 1.5 NM), turn to heading 270. (Fix-Radial-Distance format: `{fix}{radial:3}{distance:3}`)

  If an aircraft passes through an FRD point without triggering (misses by more than 1.5 NM but came within 5 NM), a warning message appears in the terminal: `Missed condition at SUNOL R090 D020 (closest: 2.3 NM)`.

  **Ground entities** (only fire while taxiing — the same `$` and `@` sigils used by `TAXI`/`PUSH`):

  | Form | Meaning | Example |
  |------|---------|---------|
  | `AT <taxiway>` | Fires the first time the aircraft turns onto that taxiway | `AT B SPD 10` |
  | `AT $<spot>` | Fires when the aircraft reaches the named spot/intersection node | `AT $5 RNS` |
  | `AT @<parking>` | Fires when the aircraft reaches the named parking spot | `AT @TERM2 FCA` |
  | `AT <t1>/<t2>` | Fires at the node where two named taxiways meet (closest to the aircraft when issued) | `AT B/C SPD 5` |

  The command goes in the same block as its condition: `AT SUNOL; DM 020` or `AT SUNOL, DM 020` is refused with `has no command before the ';' — did you mean 'AT SUNOL DM 020'?` (the `','` form for a comma), because the separator would leave the condition with nothing to trigger. The altitude form is refused the same way (`AT 5000; DM 020`). An `AT` fix condition on its own at the very end of the input is still accepted (`AT BRIXX,` reads as `AT BRIXX`), but a trailing bare `AT 5000` is refused: *"expects a command after the altitude"*.

  A malformed `AT` token is refused with the same words before it is sent: `AT A/B/C` ("AT intersection requires two taxiway names separated by '/'"), `AT A/A` ("… two distinct taxiways"), a bare `AT $` ("AT $ requires a spot name") and a bare `AT @` ("AT @ requires a parking name").

  **Disambiguation order:** sigils win first (`$` spot, `@` parking, `/` intersection), then bare digits stay altitudes (so `AT 30` is still 3,000 ft — to target SFO spot `30` use `AT $30`), then bare names try airborne fixes (`AT SUNOL`) before falling back to a taxiway. If the resolved entity is not present in the airport layout, the block is rejected with a `AT ground entity not found` warning.

- **GIVEWAY** / **BEHIND** — as a *condition prefix* (callsign followed by a command), gates that command until the named aircraft no longer conflicts (ground only):
  ```
  GIVEWAY SWA5456 TAXI S T U
  ```
  Wait for SWA5456 to pass, then taxi via S, T, U. The aircraft waits where it stands, without moving up; it is judged on the route the `TAXI` would build, so it also waits for SWA5456 to clear a node where the two routes cross or to leave the route it would drive head-on, whatever the headings, and moves up once released (`TAXI S T U GIVEWAY SWA5456` instead taxis up to the give-way point at once). Works with compound chains:
  ```
  BEHIND DAL423; TAXI S T U W
  ```
  A `BEHIND SWA5456 PUSH …` (also `PUSHF`, `PUSHP`) or `BEHIND SWA5456 FOLLOWG …` is judged the same way, on the path the aircraft would drive (the tow's, or the route `FOLLOWG` would take to join its lead's path). It releases once SWA5456 has passed that path along its own route, whatever the headings, or at once when its route never meets the path.

  It keeps waiting while SWA5456 drives no route (parked, holding or pushing) and the path gives no verdict. `FOLLOWG` also keeps waiting while its lead has no path to join yet, or while the follower stands ahead of the lead. These are judged once a second.

  A heading test decides instead, and only while SWA5456 drives a route, when there is no ground layout, the push would be refused, or `FOLLOWG` has no taxi path to its lead or no lead on the ground.

  On its own — `GIVEWAY SWA123` — it is instead an immediate instruction to give way to (yield to) that traffic on the current taxi route until it passes (see the Ground command table). You can also append it to a taxi clearance: `TAXI A A1 1R GIVEWAY KLM605` (comma optional) taxis via A, A1 to runway 1R while giving way to KLM605.

These work within compound chains:

```
CM 100; LV 050 FH 270; LV 100 DCT SUNOL
```

Climb to 10,000 ft. At 5,000 ft, turn to heading 270. At 10,000 ft, proceed direct SUNOL.

If you put a condition after a comma, YAAT promotes it to a new sequential block, so `CM 020, AT OAK30NUM CM 014` is treated like `CM 020; AT OAK30NUM CM 014`.

### Wait Commands

Use `WAIT` and `WAITD` to delay the next command in a `;` sequence by time or distance:

| Command | Effect |
|---------|--------|
| `WAIT 30` | Wait 30 seconds before executing the next block |
| `WAITD 4` | Fly 4 nautical miles before executing the next block |
| `WAIT 1NM` / `DELAY 1.5NM` | Same as `WAITD 1` / `WAITD 1.5`: a number with an `NM` suffix, attached or after a space (`WAIT 1 NM`, `WAIT .5NM`; any case, decimals allowed), is a distance |

These commands occupy their own block in a compound sequence and do not change the aircraft's heading, altitude, or speed. They simply delay progression to the next block.

A bare `WAIT n` or `WAITD n` (also `SQ 1200; WAIT 30`) instructs nothing, so it supersedes nothing: the queued blocks, the pending `WAIT` deferrals and the aircraft's phase stay as they were (on a VFR final it no longer cancels the approach), and no `queue cleared by WAIT` warning is printed. Only `WARP`, `WARPG` and `DEL` clear everything queued.

A track or coordination command after the wait (`WAIT 180; HO 4U`, `WAIT 30; RD POAK`) is held until the wait ends: the reply reads `Will execute in 180s: …`, the handoff goes out then, as the controller who typed it, and the line is recorded once as typed. A line that mixes a TDLS command (`WAIT 30; TDLSQ`), a coordination command with another command, or free text (`WAIT 30; RDTXT /1 HOLD, GO`) with other commands, or a bare `TRACK` beside others (`WAIT 30; TRACK; DM 050`), is not held: the special part runs at once.

**Examples:**

```
FH 270; WAIT 10; FH 090
```
Turn to heading 270, wait 10 seconds, then turn to heading 090.

```
WAITD 2; TL 180
```
Fly 2 nm, then turn left to heading 180.

```
LV 050 WAIT 10; FH 090
```
At 5,000 ft, wait 10 seconds, then fly heading 090.

```
AT TTE WAIT 170 DM 110
```
On crossing TTE, wait 170 seconds, then descend and maintain 11,000 ft. A `WAIT` placed after a fix or altitude condition starts counting once that condition is met, so the delay runs from the moment the aircraft reaches TTE — not from when the command was issued.

### The Conditional List

Commands gated by a precondition — `AT`/`LV` (altitude or fix), `ONHO` (on handoff), `ATFN` (intercept), `BEHIND` (give-way), and `WAIT`/`WAITD` (time/distance) — accumulate into a single **conditional list**: an unordered set of pending instructions that each fire when their own trigger is met.

Conditionals are **additive** — issuing one never cancels the others. A scenario or controller can pre-load `WAIT 120 RWY 18L TAXI N B`, `ONHO CM 120`, and `AT 6000 DCT MUNCH` on a departure and all three stand: it taxis at the 120s mark, climbs on handoff, and turns direct at 6,000 ft.

A freshly-issued **immediate** command (one with no precondition) still supersedes, but only on its own axes: it cancels the queued blocks and pending `WAIT`s that hold the same axis (lateral, vertical, speed or ground) and replaces the conflicting active control surface. When you re-issue an immediate command that conflicts with one already in flight, YAAT supersedes only the **same control surface** (altitude, lateral, or speed) — orthogonal active targets survive. For example, after `DM 020, DCT VPCOL`, re-issuing `DM 025` updates the altitude target but leaves `DCT VPCOL` flying.

A fresh `TAXI`, `TAXIAUTO`, `RTAXI`, `PUSH`, `PUSHM` or `PUSHP` (forced forms included) replaces the taxi plan queued behind the current movement, including a pending `WAIT`/`GIVEWAY` that would taxi the aircraft later, and the warning names what was dropped (`lost: WAIT 30 TAXI M4 M1`).

Deferred frequency changes, squawks, altitudes and speeds are kept. `HOLD`, `RES`, a lone `HS` or `CROSS`, and a mid-push `PUSH FACE`/`PUSH TAIL` leave the queued route alone, except that a runway `HS` takes that runway's crossing out of it.

A queued block or pending `WAIT` is judged on the axes it would hold while it waits, so `WAIT 120 CAPP I28R` survives `SPD 180` as `AT 2000 CAPP I28R` does, and an instruction on every axis still cancels only the queued work on an axis. `APT` takes no axis, and a squawk, ident, `CT`/frequency change leaves everything queued; a deferred squawk, frequency or destination change survives any vector, altitude or speed. Only `WARP`, `WARPG` and `DEL` clear everything, pilot-reaction delays included. Each cancelled `WAIT` is named in `queue cleared by {cmd} (lost: …)`, also when a pilot-reaction delay is on, where a command cancels at the moment it is sent exactly what it would cancel undelayed, and an older command still in its delay drops its own queued work on those axes when it fires.

An approach clearance or a pattern entry drops a queued or pending `EAPP`: an expected approach is advisory and the clearance has precedence (AIM 4-4-10.g); the warning names it.

A **queued pattern entry** (`ELD`/`ERD`/`ELC`/`ERC`/`ELB`/`ERB`/`EF`) or **queued approach clearance** (`CAPP`/`CVA`/`JFAC`/…) is lateral work for this purpose. After `DCT VPCOL; ERD 28R`, a vector — `RELR 20`, `FH 250`, or a fresh `DCT` — cancels the queued entry and warns which instruction was lost; `DM`/`CM` and `SPD` leave it queued.

A vector or a fresh `DCT` that replaces a direct the aircraft is flying also drops everything queued behind that direct in its transmission, so a queued `CM 050` does not start because the direct was replaced (`queue cleared by FH 270 (lost: CM 050)`). `ADCT`, `ADCTF` and `DEPART` from a fix still ahead keep the running direct, so what waits behind it stays queued with no warning; lateral work queued behind it is still dropped. A transmission that also holds a replacing heading or direct replaces the leg.

Once the direct has reached its last typed fix, a heading or direct that leaves the route drops the parts of that line still waiting for a fix on it (`DCT SUNOL; AT ALTAM CM 100`, past SUNOL, then `FH 270`), with the same warning.

A heading or direct that fires from its own condition does the same, and so does one with no condition of its own behind a conditional part (`LV 060 CM 090; FH 270`), before or after the fix.

A heading that fires ahead of an `AT PITTS …` part in its own line drops that part with the warning; what stands behind the heading stays.

A `DEPART` from a fix ahead, typed or fired, takes only the lateral work waiting behind the direct; altitudes waiting on their own stay.

`ADCT`, `ADCTF`, `CLAND`, `TG`, `SG`, `LA`, `COPT`, `EXT`, `SA`, `MNA` and `RWY`, typed or fired, drop nothing behind a direct.

`CVIA` and `DVIA` drop a speed waiting for a fix on the route, with the warning; the rest of the block stays, and when a speed was all the block held, its condition passes to the next part (`AT PITTS SPD 210; CM 10000` becomes `CM 10000` at PITTS). `DVIA SPD 210` restates a speed.

A direct or `CFIX` whose typed fix is cut from the route (a `DEPART` from an earlier fix, an `EAPP` or other runway change) drops what waits behind it, with `queue cleared by DEPART FESIK 270 (lost: CM 10000)`; it does not start when the route is flown out.

A part waiting for a cut fix goes the same way when it stands behind a direct or `CFIX` of its own line; one sent alone (`AT PITTS CM 100`) stays, as after a heading.

`CFIX` also leaves it queued: a crossing restriction annotates the route rather than replacing it, so a chain such as `CFIX NRRLI 210 280; CFIX WWAVS 160 280` stacks on the route without disturbing a queued clearance or an active `DCT`.

`SHOWAT` (alias `SHOWCOND`) lists the conditional list with what each entry waits on (`in 0:42` for a `WAIT`, counting down, `at PANES`, `after [1]`; the table is in the User Guide's conditional-list section); the same entries appear in the **Pending Cmds** column. To wipe the whole list, issue **`CXL`** (or `CLR`, `DELAT`, `DELCOND`, `DC`) as a follow-up command:

```
DM 025
CXL
```

`CXL` removes every pending conditional but does not touch the aircraft's currently active commands. To also drop an active `DCT` or heading hold, add `FPH` (fly present heading) before clearing:

```
DM 025, FPH
CXL
```

Use `DELAT 3` (or `DELCOND 3` / `DC 3` / `CXL 3` / `CLR 3`) to remove a specific conditional by its 1-based index from `SHOWAT` — including a pending `WAIT`/`BEHIND` deferral, not just precondition-gated queue blocks.

---

## Quick Reference

All commands grouped by category. Each table shows the primary command, aliases, and whether numeric concatenation is supported.

### Heading

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Fly heading | `FH 270`, `FH E` (VFR only; cardinal `N`/`NE`/`E`/`SE`/`S`/`SW`/`W`/`NW` flies magnetic 360/045/090/135/180/225/270/315) | `H` | `FH270`, `H270` |
| Turn left | `TL 180` | `L` | `TL180`, `L180` |
| Turn right | `TR 090` | `R` | `TR090`, `R090` |
| Relative left | `RELL 30` | `LT` | `T30L` |
| Relative right | `RELR 30` | `RT` | `T30R` |
| Fly present heading | `FPH` | `FCH`, `FH PH` | — |

### Altitude / Speed

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Climb and maintain | `CM 240` | — | `CM240` |
| Climb/maintain VFR at or above | `CM A025` | — | — |
| Climb/maintain VFR at or below | `CM B055` | — | — |
| Descend and maintain | `DM 050` | — | `DM050` |
| Maintain present altitude | `PA` | `CM PA` | — |
| Speed | `SPD 250` | `SPEED`, `DS`, `IS`, `SLOW`, `SL` | `SPD250` |
| Speed (force, override 5nm final) | `SPEEDF 180` | `SPDF`, `SLF` | — |
| Speed floor | `SPD 210+` | — | — |
| Speed ceiling | `SPD 210-` | — | — |
| Resume normal speed | `RNS` | `NS` | — |
| Resume published speed | `RPS` | — | — |
| Expedite climb/descent to altitude (or taxi/runway exit) | `EXP [alt]` | — | — |
| Resume normal rate | `NORM` | — | — |
| Reduce to final approach speed | `RFAS` or `SPD RFAS` | `FAS`, `SPD FAS` | — |
| Mach number | `MACH .82` | `M` | — |
| Maximum forward speed | `SMAX` | `BFS`, `MAXSPD` | — |
| Delete speed restrictions | `DSR` | — | — |

### Squawk / Transponder

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Squawk (exactly four octal digits) | `SQ 4521` | `SQUAWK` | `SQ4521` |
| Squawk the assigned code | `SQ` | — | — |
| Squawk VFR (same as `SQ 1200`; both silence the assigned-code mismatch flash) | `SQVFR` | `SQV` | — |
| Squawk normal | `SQNORM` | `SN`, `SQA`, `SQON` | — |
| Squawk standby | `SQSBY` | `SS`, `SQS` | — |
| Ident | `IDENT` | `ID`, `SQI`, `SQID` | — |
| Random squawk | `RANDSQ` | — | — |
| Squawk all (reset) | `SQALL` | — | — |
| Squawk normal all | `SNALL` | — | — |
| Squawk standby all | `SSALL` | — | — |

**IDENT.** `IDENT` squawks ident for 18 seconds, then clears itself. For that window a flashing `ID` appears on the
aircraft's YAAT radar datablock as well as on the student's CRC scope, so you can confirm the ident actually went out. It
is appended to the end of the altitude line (`230 25 D/B738 ID`) and shows on every datablock form — full, collapsed
limited/partial, minified, and the EuroScope tag. The Ground view does not show it.

**Automatic beacon-code assignment.** YAAT picks a discrete code for an aircraft in two places: when the aircraft **spawns with a flight plan** (`ADD` IFR, the arrival generator, scenario-file aircraft) and when a **flight plan is filed or amended** without an explicit code (`FP`, `VP`, `DA`).

Both take a free code at random from the beacon-code banks of the student's facility in the ARTCC config, or of the first facility above it that has any (a tower uses its TRACON's). A center's banks go by destination: the `Internal` ones for a flight bound for an airport of the ARTCC, the `External` ones for any other. A TRACON's go by flight rules: the `Ifr` or the `Vfr` banks, then the `Any` ones.

With no banks, or with all of them full, codes are given in order from `0001`. Codes in use are tracked, those a controller typed and those of flights still to spawn included, so none of them is given to another aircraft; a code is free again when the last aircraft that has it gets another or leaves. An aircraft that spawns **without** a flight plan (a VFR cold call) gets no assigned code and squawks `1200`.

Codes that would raise a false indication on a controller's scope are never assigned automatically, and `RANDSQ` never picks one either:

| Withheld | Why | Reference |
|----------|-----|-----------|
| Any code ending in `00` — `1200`, `4000`, `7500`, `7600`, `7700`, and every block code | Non-discrete | 7110.65 §5-2-3 … §5-2-7 |
| The entire `7500`–`7777` block | Every discrete code in the hijack, radio-failure, and emergency series raises the SPC / RF / EMRG indicator in STARS and ERAM — not only the three ending in `00` — and `7777` is the military interceptor code | AIM §4-1-20 |
| `1202`, `1203`, `1255`, `1276`, `1277` | VFR conspicuity codes ATC monitors: gliders, formation lead, firefighting, and SAR | 7110.65 §5-2-11 |
| `5000`–`5062` | DoD-allocated block | FAA Order JO 7110.66 (NBCAP) |

The restriction covers only codes YAAT chooses on its own. `SQ {code}` still makes an aircraft squawk any code you name — including a reserved one, which is how you stage a 7600 or 7700 scenario — and an explicit code typed into `FP` / `VP` / `DA` is honored as-is. Note that `RANDSQ` changes only the code the aircraft is *squawking*, simulating a pilot dialing the wrong code; the aircraft's assigned code is untouched, so `SQ` with no argument returns it to the assigned code.

### Navigation

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Direct to fix | `DCT SUNOL` | — | — |
| Proceed on course | `OC` | — | — |
| Turn left direct to | `TLDCT SUNOL` | — | — |
| Turn right direct to | `TRDCT OAK` | — | — |
| Force direct to | `DCTF SJC` | — | — |
| Append direct to | `ADCT SUNOL` | — | — |
| Append force DCT | `ADCTF SUNOL` | — | — |
| Cleared into military route | `CMTR IR149` | `CIR` | `CMTR IR149 50` · `CMTR IR149 B50` |
| Maintain route altitudes | `MTRA` | `MRA` | — |
| Cleared out of military route | `XMTR KTCM` | `EMTR` | `XMTR KTCM 240 VIA V495 SEA` |
| Say exit fix estimate | `SAYEXIT` | `SAYXF` | — |
| Cleared to conduct refueling | `CAR AR1` | `CREF` | `CAR AR1 240 310` |

### Ground

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Pushback | `PUSH` | — | `PUSH A`, `PUSH @4A`, `PUSH $7A`, `PUSH #1926`, `PUSH Y FACE S` |
| Tug move through points (one point re-plans a tow under way) | `PUSHM $6A $6B` | — | `PUSHM @D5 #503 $5A FACE E` |
| Push onto a taxiway, past a point | `PUSHP A G N` | — | `PUSHP A $24 FACE S`, `PUSHP Y @B14 TAIL S`, `PUSHP Y #1926 >N` |
| Forced push or pull; marked point | `PUSH $7A/PULL`, `PUSH ~lat/lon/hdg` | — | `PUSHM @F8 $7A/PULL`, `PUSH ~37.61523/-122.38604/090/PUSH` |
| Forced tug move (past YAAT's push checks) | `PUSHF $7A`, `PUSHMF $7A $7B` | — | `PUSHF A FACE N`, `PUSHMF @F8 $7A $7B FACE E` |
| Taxi | `TAXI S T U` | — | `TAXI 28R` (only at the runway), `TAXI B B5 EXP` (without delay) |
| Taxi auto-route | `TAXIAUTO 28R` | — | `TAXIAUTO @A12`, `TAXIAUTO $8`, `TAXIAUTO @GATE` (the stand in the flight-plan remarks), `TAXIAUTO @SIG*` (a free stand whose name starts with SIG), `TAXIAUTO 28R EXP` (without delay) |
| Taxi to parking (the remarks gate) | `TTP A B K` | — | `TTP A B K` (= `TAXI A B K @GATE`), `TTP A B HS 28L`, `TTP B K A EXP` |
| Taxi re-route (keeps the destination) | `RTAXI S T U` | — | `RTAXI B K A`, `RTAXI B HS 28L CROSS 1L`, `RTAXI B K A EXP` (without delay) |
| Hold position | `HOLD` | `HP` | — |
| Resume taxi | `RES` | `RESUME` | `RES CROSS 28R 28L HS 20` |
| Cross runway/HS | `CROSS 28R 28L` | `CROSS` (bare) | `CROSS 28R HS 20`, `CROSS 28L 28R EXP` (without delay), `CROSS EXP` |
| Clear the runway | `CLRWY` | `CLEARRWY` | — |
| Hold short | `HS B` | — | `HS C@J` — hold short of C at its crossing with J (target@taxiway; runway targets too: `HS 28R@J`); `HS $17` — hold short of taxi spot 17 |
| Assign runway | `RWY 30` | — | — |
| Exit left | `EL` | `EXITL` | `EL W2 EXP` |
| Exit right | `ER` | `EXITR` | `ER W5 EXP` |
| Exit taxiway | `EXIT A3` | — | `EXIT A3 EXP` |
| Follow (ground) | `FOLLOWG SWA123` | `FOLG` | — |
| Give way | `GIVEWAY SWA123` | `BEHIND`, `GW` | `TAXI A A1 1R GIVEWAY KLM605` |
| Taxi all | `TAXIALL 30` | — | — |
| Break conflict | `BREAK` | — | — |

### Helicopter

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Takeoff present pos (hover & hold) | `CTOPP` | `CTOPP +002` | — |
| Takeoff present pos heading | `CTOPP 270` | `CTOPP H270`, `CTOPP LT270`, `CTOPP RT270` | — |
| Takeoff present pos on course | `CTOPP OC` | — | — |
| Takeoff present pos direct | `CTOPP DCT FIX` | `CTOPP TLDCT FIX`, `CTOPP TRDCT FIX` | — |
| Air taxi | `ATXI @H1` | `ATXI $M1`, `ATXI 28L`, `ATXI 28L@J` | — |
| Land | `LAND @H1` | `LAND $M1`, `LAND J` | — |

### Hold

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Hold (360 left) | `HPPL` | — | — |
| Hold (360 right) | `HPPR` | — | — |
| Hold present pos | `HPP` | — | — |
| Left 360s at fix | `HFIXL SUNOL` | — | — |
| Right 360s at fix | `HFIXR SUNOL` | — | — |
| Hold at fix | `HFIX SUNOL` | — | — |

### Approach / Procedures

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Cleared approach | `CAPP ILS28R` | — | — |
| Join approach | `JAPP ILS28R` | — | — |
| Straight-in apch | `CAPPSI ILS28R` | `JAPPSI` | — |
| Forced approach | `CAPPF ILS28R` | `JAPPF`, `PTACF` | — |
| Pos/Turn/Alt/Clr | `PTAC 280 025 ILS30` | `PTAC L280 025 ILS30`, `PTAC PH PA` | — |
| Forced PTAC | `PTACF 280 025 ILS30` | `PTACF R280 025 ILS30`, `PTACF PH PA` | — |
| Join final | `JFAC ILS28R` | `JLOC`, `JF` | — |
| Join arrival | `JARR OAK.SALI2` | `ARR`, `STAR`, `JSTAR` | — |
| Join airway | `JAWY V25` | — | — |
| Join radial out | `JRADO SJC150` | `JRAD` | — |
| Join radial in | `JRADI SJC150` | `JICRS` | — |
| Cross fix | `CFIX SUNOL A034` | `CF` | — |
| Descend via | `DVIA` | — | — |
| Descend via, except maintain speed until fix | `DVXM 250 SUNOL` | — | — |
| Climb via | `CVIA` | — | — |
| Depart fix | `DEPART SUNOL 270` | `DEP`, `D` | — |
| Holding pattern | `HOLDP SUNOL 180 1M R` / `HOLDP SUNOL 180 R EFC 1530` | `HOLD` (with args) | The fix may be an FRD (`OAK106035`). Optional `EFC HHMM` or `EFC +minutes` states the expect-further-clearance time ([details](#holding-patterns)) |
| Expect approach | `EAPP I28R` / `EAPP VIS28R` | `EXPECT` | `VIS28R` expects a visual approach to runway 28R |
| Follow traffic | `FOLLOW UAL456` / `FOLLOW` | `FOL` | Needs `RTIS` first. Callsign optional — bare `FOLLOW` defaults to last in-sight traffic. Keeps the follower's approach, same-runway landing clearance, or go-around/closed-traffic climb; refused when the traffic is not ahead, departing, going around, on the ground, inbound elsewhere, landing another runway, or a super ([refusals](#follow-refusals)) |
| Follow traffic (forced) | `FOLLOWF UAL456` / `FOLLOWF` | `FOLF` | RPO-only; folds `RTISF` in, no prior `RTIS` needed, otherwise exactly `FOLLOW` (same refusals). Bare form follows a pending/last-called `RTIS` traffic |
| Visual approach | `CVA 28R` / `CVA OAK` | `VISUAL` | Requires field-in-sight first (`RFIS`). `CVA <airport>` without a runway only at an untowered field |
| Visual approach (forced) | `CVAF 28R` | `VISUALF` | RPO-only; folds `RFISF` (and `RTISF` when following) in |
| Report field | `RFIS 11 18` | `RFIS` (RPO shorthand) | Descriptive form required in solo training |
| Report field (forced) | `RFISF` | — | RPO-only |
| Report traffic | `RTIS 3 5 W B737 024` | `RTIS` (RPO shorthand) | Descriptive form required in solo training; altitude optional (`RTIS 3 5 W B737`) |
| Report traffic (relative) | `RTIS NR 2 C172` | — | VFR form: position off the nose (`NOSE`/`NL`/`NR`/`L`/`R`/`LR`/`RR`/`TAIL`) `<miles> <type>` |
| Report traffic (pattern) | `RTIS BASE R 2 28R M20P` | — | VFR form: `<leg> <L\|R> <miles> <rwy> <type>` (leg `UW`/`XW`/`DW`/`BASE`/`FINAL`; omit side for `FINAL`) |
| Report traffic (landmark) | `RTIS OVER VPCOL C172` | — | VFR form: `OVER <fix/VFR point> <type>` |
| Report traffic (forced) | `RTISF UAL456` / `RTISF` | — | RPO-only; bare form folds in a pending `RTIS` call |
| Report position | `REPORT BASE` / `REPORT MIDFIELD` / `REPORT 5 FINAL` / `REPORT SUNOL` | — | Pilot reports the event when it happens; pattern-leg and midfield reports repeat each circuit. Cancel with `REPORT OFF [leg\|MIDFIELD\|n FINAL\|fix]` |
| Report altitude | `REPORT REACHING 050` / `REPORT LEAVING FL250` | — | Pilot reports crossing or levelling at the altitude (`REACHING`), or once past it and moving away (`LEAVING`). The altitude takes the usual forms (`050`, `5000`, `FL250`, `KOAK+010`); a leading `A` is a plain altitude here, not "at or above", and `B` is not accepted. One-shot; a second one replaces the first |
| Safety alert | `SAFAL 12 1 L D` | — | Optional `L`/`R` and `C`/`D` action tokens |
| Wake advisory | `CWT` | — | Caution wake turbulence; phase-transparent proof command |
| List approaches | `APPS` | `APPS OAK` | — |

### Tower

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Line up and wait | `LUAW [runway]` | `POS`, `LU`, `PH` | Optional runway first (`LUAW 28L`), then an optional `WD`/`ND`/`IMM` suffix (without delay). A `CTO` given while it is still lining up rolls into the takeoff without stopping. |
| Cleared for takeoff | `CTO [runway] [heading] [altitude]…` | — | Optional runway first (1-2 digits and an optional L/C/R: `CTO 28L`, `CTO 4` = 04), a 3-digit heading (`CTO 28 330` = runway 28, heading 330), `CWT` and/or `IMM`/`WD`/`ND` (immediate) suffix; `ODP{runway}` and `VCOA{runway}` fly the runway's obstacle departure procedure (see [CTO Departure Modifiers](#cto-departure-modifiers)) |
| Cancel takeoff or line up and wait | `CTOC` | — | Also cancels those still waiting ([details](#tower-commands)). During a line-up the aircraft stops where it is; a fresh `CTO` resumes the line-up and departs, and a `LUAW` resumes it to the centerline |
| Cleared to land | `CLAND [runway]` | `CL`, `FS` | Optional runway; optional `CWT` suffix. A following aircraft can be cleared before it has a runway. During a low approach (`LA`), `CLAND <divergingRunway>` turns onto and lands the other runway ("change to runway N"). |
| Force landing | `CLANDF` | — | RPO-only override: implies clearance + forces touchdown, suppressing automatic go-arounds — or cancelling one already underway |
| Land and hold short | `LAHSO` | — | — |
| Cancel landing | `CLC` | `CTLC` | — |
| Go around | `GA` | — | — |
| Touch and go | `TG [rwy] [MLT/MRT [rwy] [alt]]` | — | The pattern modifier may name the runway (and altitude) for the circuit flown after the option: `TG MLT 28L`. A leading runway must be the one the aircraft is established for; another is refused. |
| Stop and go | `SG [MLT/MRT [rwy] [alt]]` | — | Same modifier as `TG`. |
| Begin takeoff (stop-and-go) | `GO` | — | — |
| Low approach | `LA [alt] [MLT/MRT [rwy] [alt]]` | — | Same modifier as `TG`. `LA {alt}` is a restricted low approach (7110.65 3-10-10): the aircraft never goes below `{alt}` (feet MSL, at least 500 ft above the airport or refused) — it climbs to it from below, or descends the glidepath to it from above and levels, crosses the threshold level, holds 10 s, then climbs out, with no too-high go-around at the missed approach point; the trailing `MLT`/`MRT` tail keeps its own pattern altitude. The altitude reads as every command's does ([Altitude Arguments](#altitude-arguments)): `LA 6` and `LA 006` are 600 ft, `LA 15` is 1,500 ft, `LA 600` is 60,000 ft. An altitude above the aircraft type's ceiling is refused when the command is issued, even queued, as `CM` is ("unable, maximum altitude"). Unrestricted, the aircraft levels off before the threshold (100 ft AGL piston and turboprop, 150 jet, 50 helicopter), crosses it level, holds 10 s, then climbs straight ahead to 1500 ft AGL. What it flies next depends on the aircraft: see [Low approach by IFR traffic](#low-approach-by-ifr-traffic). While the low approach is current, or the aircraft is on final at or below that height, `CLAND`/`TG`/`SG`/`COPT`/`LAHSO` on the same runway is refused ("Unable, too high to land, continuing low approach, Runway 28R") once it is at or past the aim point 1000 ft down the runway or above a 4° path to it; on any pattern leg, or above that height, they are accepted. `CLANDF` is not refused for height (only once past the runway's far end). |
| Cleared for option | `COPT [MLT/MRT [rwy] [alt]]` | — | Same modifier as `TG`: `COPT MLT 28L` = the option on the current runway, then left traffic for 28L. |

### Pattern

> **VFR only:** Pattern commands, traffic direction, VFR holds, touch-and-go, stop-and-go, cleared-for-option and a low approach with `MLT`/`MRT` are aimed at VFR aircraft; a bare `LA` goes to IFR aircraft too. How much of that set an IFR aircraft can receive is up to you — see [VFR commands for IFR aircraft](#vfr-commands-for-ifr-aircraft) below.
>
> By default only `EF` (make straight-in) works on an IFR aircraft; for the rest, give `CIFR` (Cancel IFR) first. The report commands `RFIS`/`RTIS` are available to both IFR and VFR aircraft. **Visual approaches (`CVA`) are IFR only** — VFR pattern aircraft join the pattern via the pattern-entry commands (`ELD`/`ERD`/`SI` etc.) above.

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Enter L downwind | `ELD` | — | — |
| Enter R downwind | `ERD` | — | — |
| Enter L crosswind | `ELC` | — | — |
| Enter R crosswind | `ERC` | — | — |
| Enter L base | `ELB` | — | — |
| Enter R base | `ERB` | — | — |
| Make straight-in | `EF` | — | — |
| Make L traffic | `MLT` | — | — |
| Make R traffic | `MRT` | — | — |
| Turn crosswind | `TC` | — | — |
| Turn downwind | `TD` | — | — |
| Turn base | `TB` | — | — |
| Extend leg | `EXT` | `EXTEND` | `EXT [leg]` |
| Short approach | `SA` | `MSA` | — |
| Normal approach | `MNA` | — | — |
| Left 360 | `L360` | `ML3`, `ML360` | — |
| Right 360 | `R360` | `MR3`, `MR360` | — |
| Left 270 | `L270` | — | — |
| Right 270 | `R270` | — | — |
| Cancel 270 | `NO270` | — | — |
| Cancel altitude floor | `CNCLALT` | — | — |
| Plan 270 | `P270` | `PLAN270` | — |
| Pattern size | `PS 1.5` | `PATTSIZE` | — |
| S-turns (init L) | `MLS` | — | — |
| S-turns (init R) | `MRS` | — | — |
| Offset pattern L | `OFL` | `OFFSETL` | `OFL [nm]` |
| Offset pattern R | `OFR` | `OFFSETR` | `OFR [nm]` |
| Circle airport | `CA` | `CIRCLE` | — |

#### VFR commands for IFR aircraft

Most arrivals at a busy field are visuals, and moving one to the parallel runway shouldn't take three
commands. **Settings ▸ Scenarios ▸ VFR commands for IFR aircraft** controls how much of the VFR-only
set you can give an IFR aircraft without cancelling IFR first:

| Setting | Effect |
|---------|--------|
| None: issue CIFR first | Every VFR-only command is refused for an IFR aircraft; `CIFR` first, as before. |
| Make straight-in (EF) only *(default)* | `EF` works on an IFR aircraft — move a visual arrival to another runway in one command. Everything else still needs `CIFR`. |
| All VFR commands | The whole VFR-only set works on an IFR aircraft. |

The cardinal form of `FH` (`FH E`, read back "proceeding eastbound") is part of the VFR-only set: an IFR aircraft is refused with `FH E is VFR only; use FH 090` unless this setting is All VFR commands.

The setting covers the pattern-entry and pattern-maneuver commands above, `TG` / `SG` / `COPT` / `LA` with `MLT`/`MRT`, the VFR holds (`HPP*` / `HFIX*`), `FOLLOW`, the `CM A`/`CM B` altitude restrictions, and the pattern-relative `CTO` modifiers (`MRC`/`MLC`, `MRD`/`MLD`, `MR{N}`/`ML{N}`, `MLT`, `MRT`). A bare `LA` (with or without an altitude) is accepted for an IFR aircraft under every setting.

Most of that set is legitimate for an IFR aircraft: 7110.65 §7-4-1.a.1 explicitly directs an IFR aircraft going around off a visual to "enter the traffic pattern for landing", §3-8-1's sequencing phraseology (`EXTEND DOWNWIND`, `MAKE SHORT APPROACH`, `CIRCLE THE AIRPORT`, `MAKE LEFT/RIGHT THREE-SIXTY`) carries no flight-rules qualifier. **All VFR commands** is nonetheless a permissive mode, and parts of it are not realistic for an IFR aircraft:

- **`CM A` / `CM B`** — the real IFR forms are `MAINTAIN VFR CONDITIONS ABOVE/BELOW (altitude)`
  (§7-1-2, only on pilot request) or VFR-on-top (§7-3-1). An at-or-above/below *band* also lets the
  aircraft drift vertically, which is incompatible with the IFR separation still owed under §7-4-1.
- **`TG` / `SG` / `COPT`** — these are VFR operations (cancel IFR first). An IFR aircraft given one flies the pattern and stays with the tower.
- **`CTO MRC`/`MLC`, `MRD`/`MLD`, `MR{N}`/`ML{N}`** — these peel a departing IFR aircraft toward the
  pattern at liftoff, abandoning its SID or filed route with no amended clearance (§4-3-2, §5-6-2).
(`CTO OC` and `CTO DCT`/`TLDCT`/`TRDCT` are **not** part of this set — they are ordinary IFR
clearances per §4-3-2 and §5-6-2 `CLEARED DIRECT`, and an IFR departure receives them regardless of
this setting.)

**The aircraft stays IFR.** Accepting one of these commands does not cancel the flight plan — the
datablock, strip, and filed altitude are unchanged. When a pattern entry retargets an IFR aircraft
to a runway, it is granted a **visual approach clearance** for that runway the way `CVAF` grants
one (the field-in-sight report is assumed): an IFR aircraft is on an IFR flight plan until it lands
or cancels (7110.65 §7-4-1), so it is never left flying a final with no clearance, and the
instrument approach it held — which does not authorize the new runway — is replaced rather than
silently dropped. The first time it happens for a given aircraft the
terminal notes it, so an accepted VFR-only command on an IFR target is never silent. It is a local
preference: it applies to the commands *you* issue, and other controllers in the room keep their own.

#### Low approach by IFR traffic

An IFR aircraft on an instrument approach is cleared to land (`CLAND`) or for a low approach (`LA`). An IFR aircraft with no active approach counts as on an instrument approach.

After the low approach ends at 1500 ft AGL it flies its climb-out: the airport sidecar's [`climbOuts`](src/Yaat.Sim/Data/ARTCCs/README.md#climbouts) heading and altitude for the runway, else runway heading and field elevation plus 2,000 ft, rounded up to the next hundred. The AI Tower, when it works the field, transfers a fixed-wing aircraft to departure.

7110.65 §4-8-12 has the controller issue climb-out instructions before the final descent. Give them with the `OTG` condition, with the clearance (`LA; OTG FH 270, CM 30`) or later on final (`LA`, then `OTG TR 270, CM 60`). The heading and altitude replace the climb-out's own once the low approach ends; with nothing said, the aircraft flies the climb-out above.

**A go-around flies the instruction.** For IFR traffic that is not in a traffic pattern, a go-around, commanded or pilot-started, flies the `OTG` heading and altitude from its start, in place of the published missed approach. A VFR aircraft, or an IFR one in closed traffic, keeps the instruction waiting for the climb-out after it.

- With a heading, it holds the final approach course to the missed approach point and turns there, or at 400 ft above the field if that is later; on a visual approach, which has no missed approach point, the runway threshold takes its place. The approach clearance ends. A relative turn is counted from the runway heading.
- Heading only: it climbs to the highest of its present altitude, the published missed approach altitude and 2,000 ft above the field. Altitude only: it flies the published missed approach at that altitude.
- An altitude under 500 ft above the airport is not used, with a warning. An aircraft above the altitude levels off where it is.
- `GA` with its own heading, `RH` or `MLT`/`MRT` drops the waiting heading and altitude given before it, with a warning `queue cleared by … (lost: on the go: …)`. With `CM xxx, GA` the aircraft keeps the `OTG` heading and flies the later of the two altitudes.
- A second `GA` with no heading, `RH` or circuit keeps the instruction the go-around is flying; an altitude given with it replaces an instructed one given earlier. A bare one also keeps an altitude given by a plain `CM` or `DM` since the go-around began.
- Instructions count from when you gave them, not from when a reaction delay or `WAIT` lets one take effect. Several waiting `OTG` instructions add up in the order given.
- An `OTG` heading or altitude given during the go-around climb applies to it at once. A heading alone keeps the climb altitude in force; the turn still waits for the missed approach point and 400 ft.
- `CLAND`, `CLANDF` and `LAHSO` drop every `OTG` instruction given before them, on any aircraft, with the rest of its transmission and the same warning.
- An approach clearance drops the `OTG` headings, altitudes and directs given before it, with the same warning. One given with the clearance or after it stays, as do speeds, frequency changes and squawks.
- Other parts of the instruction (a speed, a frequency change, a direct) and anything behind a `WAIT` stay queued.

`LA` with `MLT`/`MRT`, `LA` off a visual approach, a VFR `LA`, and `LA` followed by `CIFR` fly the pattern and stay with the tower.

### Track Operations

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Track | `TRACK` / `TRACK 3Y` | — | — |
| Drop | `DROP` | — | — |
| Handoff | `HO 3Y` | — | `HO3Y`; bare `HO` hands off to the student position |
| Force Handoff | `HOF 3Y` | — | `HOF3Y` |
| Accept | `ACCEPT` | `A` | — |
| Cancel | `CANCEL` | — | — |
| Accept all | `ACCEPTALL` | — | — |
| Handoff all | `HOALL 3Y` | — | — |
| Pointout | `PO 3Y` | — | Bare `PO` acknowledges/retracts a pending pointout involving you, else points out to the student position |
| Acknowledge | `OK` | — | — |
| Reject pointout | `PORJ` | — | — |
| Retract pointout | `PORT` | — | — |
| Convert pointout to handoff | `POHO` | — | STARS `**` + slew |
| Force quicklook | `FQL 1M 2B` | — | STARS `**(TCP)`; codes space-separated |
| Clear forced quicklook | `FQLCLR 1M` | — | Forced TCP's slew acknowledge |
| Ack conflict alert | `CAACK` | — | — |
| Inhibit conflict alert | `CAINH` | `CAI` | — |
| Suppress conflict alert pair | `CASUP UAL123` | — | STARS only; toggles the pair's active alert |
| Inhibit duplicate-beacon indication | `DBINH` | — | STARS owner slew on a DB-flagged track |
| Contact next controller | `CT TWR` / `CT 121.9` / `CT OAK_TWR` / `CT OAKLAND TOWER` / `CT 3O` / `CT` | `CONT`, `CON`, `CONTACT` | — |
| Monitor a position (ground only, no check-in) | `MON TWR` / `MON 121.9` / `MON OAK_TWR` / `MON OAKLAND TOWER` / `MON 3O` / `MON` | `MONITOR` | — |
| Frequency change approved | `FCA` | — | — |
| Cleared Bravo airspace | `CLBRV` | `CBRV`, `BRAVO` | — |
| Remain outside Bravo airspace (solo training) | `RMOB` / `RMOB 5` | — | Optional minutes to expect clearance, 1 to 60 |
| Acknowledge pilot contact | `STBY` / `STBY traffic pushing off gate S5` | `STANDBY`, `ROGER`, `RGR` | Optional reason after `STBY` or `STANDBY` only |
| Say again (solo training) | `AGAIN` / `AGAIN CS` | — | Unaddressed when nothing is selected, and `AGAIN CS` always |
| Ghost track (runway) | `GHOST N12345 28R` | — | Global; callsign in args |
| Ghost track (airport+runway) | `GHOST N12345 KOAK 28R` | — | Global; callsign in args |
| Ghost track (lat/lon) | `GHOST N12345 37.7 -122.2` | — | Global; callsign in args |

### Display Operations

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Leader direction | `LDR 3` | — | — |
| J-Ring | `JRING 3` (radius nm) / `JRING` (clear) | — | — |
| Cone | `CONE 5` (length nm) / `CONE` (clear) | — | — |
| Radar range | `.scope range 40` (0.125-256 nm, 0.25-1300 under ERAM; client-local) | — | — |
| Radar profile | `.scope profile eram` (`stars`, `eram`, `mixed`; the room's profile, which picks the bar, the target symbol, the zoom bands and the default datablock look, saved as the pick for the student position type, or for rooms without one; client-local) | — | Echoes `Radar profile ERAM`; a bad id answers `Unknown Radar profile '<id>'`, a missing one `Usage: .scope profile <stars\|eram\|mixed>`; `.scope profile euroscope` is retired and answers `retired: use .scope datablock euroscope`; the retired `.scope template` answers `retired: use .scope profile` |
| Radar datablock | `.scope datablock euroscope` (`default`, `euroscope`; the room's datablock setting: `euroscope` draws the EuroScope block, with its field clicks, flyouts, draw route and heading vector, on every track under any profile, while the bar, target symbol, pinned markers, conflict ring and typed-entry dialect follow the profile; saved as the pick for the student position type, or for rooms without one; client-local) | — | Echoes `Radar datablock EUROSCOPE`; a bad id answers `Unknown Radar datablock '<id>'`, a missing one `Usage: .scope datablock <default\|euroscope>` |
| Radar others' level | `.scope others full` / `.scope others partial` (the level of tracks the viewer does not own, pinned over the zoom band; client-local) | — | Echoes `Radar others FULL (pinned)`; a bad word answers `Usage: .scope others <full\|partial>` |
| Radar vector | `.scope vector 2` / `.scope vector own` (`0`, `0.5`, `1`, `1.5`, `2`, `2.5`, `3`, `4`, `8` minutes pins the vector length until `.scope auto`; `own` or `all` picks whose tracks draw a vector and never pins; client-local) | — | Echoes `Radar vector 2 MIN (pinned)` or `Radar vector OWN` / `ALL`; a bad value answers `Usage: .scope vector <0\|0.5\|1\|1.5\|2\|2.5\|3\|4\|8\|auto> \| .scope vector <own\|all>` |
| Radar vector unpin | `.scope vector auto` (unpins the vector length alone, so it follows the zoom band again; other pins and `own`/`all` stay; client-local) | — | Echoes `Radar vector AUTO` |
| Radar history | `.scope hist 5` (0-10 history dots per track, pinned until `.scope auto`; client-local) | — | Echoes `Radar history 5 (pinned)`; a bad value answers `Usage: .scope hist <0-10\|auto>` |
| Radar history unpin | `.scope hist auto` (unpins the history dot count alone, so it follows the zoom band again; other pins stay; client-local) | — | Echoes `Radar history AUTO` |
| Radar auto | `.scope auto` (clears every pin, so the zoom band's values apply again; client-local) | — | Echoes `Radar AUTO` |
| Radar rings | `.scope rings jring 3 N123AB` / `.scope rings cone 5 N123AB` (size 1.0-9.9 in tenths or 10-30 whole NM) / `.scope rings dri5 N123AB` / `.scope rings dri3 N123AB` / `.scope rings clear [N123AB]` (a kind the track already has at the same size is removed, at another size resized; one DRI per track; never saved or sent to the server) | — | Echoes `Radar J-ring 3.0 NM N123AB`, `Radar cone 5.0 NM N123AB removed`, `Radar DRI 5 NM N123AB`, `Radar rings cleared`; `DRI 3 needs FL230 or below` above FL230; `Unknown aircraft: <typed>`; a bad form answers `Usage: .scope rings <jring\|cone> <1.0-9.9\|10-30> <callsign> \| .scope rings <dri5\|dri3> <callsign> \| .scope rings clear [callsign]` |
| Radar PTL | `.scope ptl N123AB` / `.scope ptl clear [N123AB]` (toggles that track's predicted track line, drawn as its vector at the VECTOR length whatever `.scope vector own\|all` says; none at 0 minutes or for a stationary track; instructor-local, never saved or sent, cleared on unload, restart, rewind and when the aircraft is removed; STARS `MF R <callsign>` and bare `MF R` send it) | — | Echoes `Radar PTL N123AB`, `Radar PTL N123AB removed`, `Radar PTL cleared` or `Radar PTL cleared N123AB`; `Unknown aircraft: <typed>`; a bad form answers `Usage: .scope ptl {callsign} \| .scope ptl clear [callsign]` |
| Radar pilot lens | `.scope lens on` / `.scope lens off` (the lens's master switch); `.scope lens path on` / `.scope lens path off` (the intent path); `.scope lens queue on` / `.scope lens queue off` (the queued-commands badge: with the lens and queue on, every track with pending queued commands shows their count in magenta); `.scope lens checkin on` / `.scope lens checkin off` (the check-in tag: with the lens and checkin on, a track can show one magenta tag, `CALL <KIND>`, `VCI NO CALL`, `NO CALL` or `VCI UNSET`); `.scope lens path N123AB` (toggles that track's intent path; with the lens and its path on, the selected aircraft and every toggled track draw it in magenta; the switches are saved with the Radar's state and pref sets, the toggled tracks are not, and they drop with the aircraft and on unload, restart and rewind; client-local) | — | Echoes `Radar lens ON` / `OFF`, `Radar lens path ON` / `OFF`, `Radar lens queue ON` / `OFF`, `Radar lens checkin ON` / `OFF`, `Radar lens path N123AB` or `Radar lens path N123AB removed`; `Unknown aircraft: <typed>`; a bad form answers `Usage: .scope lens <on\|off> \| .scope lens <path\|queue\|checkin> <on\|off> \| .scope lens path <callsign>` |
| Radar TDM | `.scope tdm on` / `.scope tdm off` (top-down mode: draws aircraft on the ground and airborne ones below the display floor; saved with the Radar's state and pref sets; client-local; Ctrl+Shift+T in the Radar sends it) | — | Echoes `Radar TDM ON` / `Radar TDM OFF`; a missing or bad word answers `Usage: .scope tdm <on\|off>` |
| Radar bar | `.scope bar hide` / `.scope bar show` (hides the Radar bar so the scope fills the space, a SHOW tile at the top left brings it back; saved with the Radar's state and pref sets; client-local) | — | Echoes `Radar bar hidden` / `Radar bar shown`; a missing or bad word answers `Usage: .scope bar <hide|show>` |
| Radar MVA | `.scope mva on` / `.scope mva off` (the MVA altitude tint; saved in a pref set; client-local) | — | Echoes `.scope mva on` / `.scope mva off`; a missing or bad word answers `Usage: .scope mva <on\|off>` |
| Radar lock | `.scope lock on` / `.scope lock off` (on: the wheel does not zoom and a right drag does not pan; the RANGE spinner and `.scope range` still change the range; saved in a pref set; client-local) | — | Echoes `.scope lock on` / `.scope lock off`; a missing or bad word answers `Usage: .scope lock <on\|off>` |
| Radar center | `.scope center` (pans back to the facility's home centre, keeping the range; what DISPLAY's OFF CNTR runs; client-local) | — | Echoes `.scope center`; `The Radar has no home centre yet` while the facility has none; any extra word answers `Usage: .scope center` |
| Radar range ring | `.scope rr on` / `.scope rr off` (the range ring: concentric gray circles under the tracks, on at first; saved in a pref set; client-local), `.scope rr size 2` / `5` / `10` / `15` / `20` (the circles' spacing in NM, 5 at first; what the RR tile's SIZE spinner runs), `.scope rr place` (arms PLACE RR: the next left click on the map centres the ring there and turns it on; Esc cancels), `.scope rr center` (returns the ring to the facility's home centre; what RR CNTR runs) | — | Echoes `Radar RR ON` / `Radar RR OFF`, `Radar RR SIZE <n>`, `Radar RR PLACE: click the map`, `Radar RR CNTR`; a missing or bad word or size answers `Usage: .scope rr <on\|off\|place\|center> \| .scope rr size <2\|5\|10\|15\|20>`; on an ERAM Radar every form is refused with `Range rings are not available in ERAM mode` and changes nothing |
| Radar weather | `.scope wx on` / `.scope wx off` (the weather overlay: one METAR line per position airport at the bottom left, green mono; on at first; saved in a pref set; what DISPLAY's WX runs; client-local) | — | Echoes `Radar WX ON` / `Radar WX OFF`; a missing or bad word answers `Usage: .scope wx <on\|off>` |
| Radar FIX | `.scope fix on` / `.scope fix off` (the FIX overlay: gray crosses for the chart's fixes under the tracks, larger teal crosses with labels for the selected aircraft's programmed fixes, and a white label on the fix nearest the pointer; off at first; saved in a pref set with the pinned markers; what DISPLAY's FIX runs; client-local) | — | Echoes `Radar FIX ON` / `Radar FIX OFF`; a missing or bad word answers `Usage: .scope fix <on\|off>` |
| Radar DCNF | `.scope dcnf off` / `.scope dcnf snap` / `.scope dcnf free` (datablock deconfliction: overlapping datablocks spread apart; any letter case; a new Radar takes the saved default mode, off at first, and never writes it back; saved in a pref set; what DISPLAY's DCNF runs; client-local) | — | Echoes `Radar DCNF OFF` / `Radar DCNF SNAP` / `Radar DCNF FREE`; a missing or bad word answers `Usage: .scope dcnf <off\|snap\|free>` |
| Radar brightness | `.scope brite fdb 80` (`mapa`, `mapb`, `targets`, `fdb`, `alerts`, `hist`, `vector`, `rings`, `lens`, `lst`, `text` 0-100; `bcg1` to `bcg40` 0-100, one ERAM GeoMap BCG each; `line4` -20-0; `dwell` 0-20; any letter case; client-local), `.scope brite default` (resets every group to its default, every BCG to 12 and the ERAM BRIGHT menu's display brightness to CRC's defaults; what ERAM's Ctrl+Shift+B runs) | — | Echoes `.scope brite <group> <value>` / `.scope brite default`; a bad form answers `Usage: .scope brite <group> <value>: mapa, mapb, targets, fdb, alerts, hist, vector, rings, lens, lst, text 0-100; bcg1-bcg40 0-100; line4 -20-0; dwell 0-20 \| .scope brite default` |
| Radar RDB offset | `.scope rdb 90` (`45`, `90`, `135`, `180`, `225`, `270` or `315`: how far round from the leader ERAM's range data blocks turn; 180 at first; saved in a pref set; what ERAM's Ctrl+Shift+O runs with the next offset, 45 after 315; client-local) | — | Echoes `.scope rdb <offset>`; any other value answers `Usage: .scope rdb <45\|90\|135\|180\|225\|270\|315>` |
| Radar declutter | `.scope declutter 2` (`0` to `3`: ERAM's declutter level, 1 hides the ERAM bar and its SHOW tile, 2 also the CRR view, 3 also the MCA, the response area and the clock line and stops the entry keys; saved with the Radar's state and pref sets; ERAM's Ctrl+Shift+D steps it; client-local) | — | Echoes `DECLUTTER 2`; a missing or bad value answers `Usage: .scope declutter <0-3>` |
| Radar video map | `.scope map 10 on` / `.scope map clear` (a map's STARS id, then `on` or `off`; `clear` turns every map off; the Radar's own toggles; client-local) | — | An unknown id answers `Unknown video map: <id>`; while the ERAM profile shows a GeoMap both forms answer `ERAM shows GeoMaps: use MR` and change nothing |
| Radar datablock settings | `.scope db 4thline off` / `.scope db char 14` (`4thline`, `dwell`, `atpa`, `alertcones`, `monitorcones`, `caring`, `satcomm` then `on` or `off`; `char` 8-24; the Radar's own, saved only in a pref set and the Radar's saved state; client-local) | — | An unknown or unbuilt item answers `Unknown Radar DB item: <item>` |
| Radar view | `.view ssa on` / `.view ca off` / `.view ca dock` / `.view rpoq on` / `.view crr on` / `.view ssa tear tl 8 8` / `.view check pos` / `.view check emerg` (`ssa`, `ca`, `rpoq`, `crr`, `wxr`, `altim` or `code`, then `on`, `off`, `dock`, or `tear` with a corner `tl`, `tr`, `bl` or `br` and dx dy in pixels; `dock` and `tear` open a closed view; `check` also takes `pos` or `emerg`; client-local) | — | Opens or closes the SSA, the LA/CA/MCI list, the pilot lens's RPO queue (`rpoq`; starts closed), the ERAM CRR view (`crr`, a read-only list of each CRR group and its members' distances; starts closed) or ERAM's weather report, altimeter setting and beacon code lists (`wxr`, `altim`, `code`, filled by the `WR`, `AR` and `QB` entries; start closed), docks it in the Radar's views dock, or floats it at that place; `check` is the ERAM Check List view, where `pos` and `emerg` show the position relief or emergency check list, opening the view if closed, and `on` reopens the last list shown (`pos` at first); a bad form answers `Usage: .view <ssa\|ca\|rpoq\|crr> <on\|off\|dock> \| .view <ssa\|ca\|rpoq\|crr> tear <tl\|tr\|bl\|br> <dx> <dy> \| .view check <pos\|emerg\|on\|off\|dock>` |
| Radar pref set | `.scope pref save` / `.scope pref saveas SR-DAY` / `.scope pref load SR-DAY` / `.scope pref rename SR-DAY SR-NIGHT` / `.scope pref delete SR-NIGHT` (a name is 1-16 of A-Z 0-9 `-` `_`, any letter case, stored uppercase; Windows device names such as CON and COM1 are refused; sets belong to the viewer's facility; client-local) | — | Saves, loads, renames or deletes a named set of the Radar's range, centre, profile (a load switches to the set's profile), brightness, DB settings, maps, views, pins, FIX and pinned markers; `save` re-saves the active set; each echoes its canonical text, and a load appends ` (N maps not on this Radar)` for maps the Radar lacks; a bad form answers `Usage: .scope pref save \| .scope pref saveas <name> \| .scope pref load <name> \| .scope pref rename <old> <new> \| .scope pref delete <name>`, a missing set `Unknown pref set: <typed>`, a taken name `Pref set exists: NAME`, a bad name `Bad pref set name: <typed> (1-16 of A-Z 0-9 - _)`, `save` with no active set `No pref set is active: use .scope pref saveas <name>`, no active position `No facility: pref sets need an active position` |

### Strip / Data Operations

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Annotate strip box | `AN 3 RV` | `ANNOTATE`, `BOX` | Optional id-form: `AN STRIP_<id> 3 RV` targets a specific strip (e.g. a scanned copy) |
| Push strip to bay | `STRIP OAK/Ground 1/1/1` | — | Slash-compound `[facility/]bay[/rack[/index]]`, 1-based (`STRIP Local` files into the student's own bay of that name). Optional id-form: `STRIP STRIP_<id> OAK/Ground 1/1/1`. A scenario preset's `STRIP` is skipped while the session's "Run scenario strip moves" setting is off; a typed one always runs |
| Scan strip to external bay | `SCAN NCT/NCT/1` | — | Copies strip to external bay; original stays put |
| Delete strip | `STRIPD` | — | Optional id-form: `STRIPD STRIP_<id>` (required to remove a scanned copy) |
| Toggle strip offset | `STRIPO` | — | Optional id-form: `STRIPO STRIP_<id>` |
| Create half-strip | `HSC OAK/Ground 1/1 Hello\World` | `HALFSTRIPCREATE` | — |
| Amend half-strip | `HSA Hello\Updated\Body` | `HALFSTRIPAMEND` | Also accepts `HSA HSTRIP_<id> ...` (UI default — disambiguates duplicate first-line text) |
| Delete half-strip | `HSD Hello` | `HALFSTRIPDEL` | Also accepts `HSD HSTRIP_<id>` (UI default) |
| Auto-sort a rack | `RACKSORT OAK/Ground 1/1 ON` / `RACKSORT OAK/Ground 1/1 OFF` | — | Keeps the rack sorted by callsign, tails above airlines (see Half-Strips below); `facility/bay/rack`, rack 1-based; ON sorts at once, OFF leaves strips where they are |
| Move blank strip | `BLANKM BLANK_<id> OAK/Ground 1/2` / `BLANKM BLANK_<id> OAK/Ground 1/2/1` | — | Moves one blank by id, keeping its text and ink; without an index it goes on top of the rack |
| Scratchpad 1 | `SP1 OAK` / `SP1` (clear) | — | Max 3 chars (4 if the facility enables 4-char scratchpads); longer entries are rejected with `FORMAT`. |
| Scratchpad 2 | `SP2 I8R` / `SP2` (clear) | — | Max 3 chars (4 if the facility enables 4-char scratchpads); longer entries are rejected with `FORMAT`. |
| Note | `NOTE Watch wake` / `NOTE` (clear) | — | Instructor freetext datablock note (max 64 chars, preserves case/spaces; a scenario aircraft starts with its sidecar RPO note). Shown as an extra amber line on the radar and ground datablocks; not sent to CRC. |
| Temp altitude | `TEMPALT 120` | `TA`, `TEMP`, `QQ` | Whole hundreds of feet, `TA 120` or `TA 12000`; `TA 12050` is refused. `QQ` keeps ERAM's hundreds field |
| Cruise | `CRUISE 240` | `QZ` | Whole hundreds of feet, as `TA`. `QZ` keeps ERAM's hundreds field |
| Pilot reported altitude | `PRA 250` / `PRA 0` (clear) | — | — |
| On-handoff | `ONHO` | `ONH` | — |
| On hold-short | `ONHS` | — | Condition prefix only — use as `ONHS DEL` for auto-delete on reaching the hold-short after landing. |
| On the go | `OTG` | — | Condition prefix only — `OTG MLT 28L` fires the command once the aircraft is climbing out after its next touch-and-go, stop-and-go, low approach or go-around; dropped with "unable — landed full stop" if it lands full-stop instead. |

### vTDLS (Pre-Departure Clearance)

See [docs/vtdls.md](docs/vtdls.md) for the full lifecycle and pilot-side
semantics. Queue is auto-emitted on flight-plan creation at a TDLS-
configured facility, so controllers normally only see Send / Wilco / Dump.

Removing an aircraft removes its PDC without locking out a later aircraft of the same callsign. `TDLSQ`, `TDLSS` and `TDLSW` on a callsign with no aircraft are refused with *"Aircraft X not found"*.

| Command | Primary | Aliases | Notes |
|---------|---------|---------|-------|
| Queue PDC | `TDLSQ` | — | Auto-fired internally; controllers rarely type this. |
| Send PDC | `TDLSS Expect\|Sid\|Transition\|Climbout\|Climbvia\|InitialAlt\|ContactInfo\|DepFreq\|LocalInfo` | — | Nine `\|`-separated fields, empty between separators = null. Mandatory fields gated by facility config. |
| Force PDC Wilco | `TDLSW` | — | Manually marks Sent → Wilco. Auto-fires ~3 s after Send. |
| Dump PDC | `TDLSDUMP` | `TDLSD` | Removes the PDC; (facility, callsign) locks out further auto-queueing this session. Clearance must now be issued by voice. Also clears a PDC still listed for an aircraft that is gone. |
| Set ops config | `TDLSOPS <facility> <config>` | — | Global (no callsign). Selects the facility's active operational configuration by name or id; names may contain spaces. Only for facilities that use ops configs. |

### ASDE-X Display State

These mutate ASDE-X display state only; they never change the underlying scenario callsign, transponder code, aircraft type, or filed destination. CRC's ASDE-X DB editor (`Y`/`H` keys, F3/F4/F5/F12) sends the same mutations from the controller side.

| Command | Primary | Aliases | Notes |
|---------|---------|---------|-------|
| ASDE-X Scratchpad 1 | `ASDXSP1 OUT` / `ASDXSP1` (clear) | — | Independent of STARS `SP1`. |
| ASDE-X Scratchpad 2 | `ASDXSP2 R` / `ASDXSP2` (clear) | — | Independent of STARS `SP2`. |
| ASDE-X Callsign override | `ASDXCS UAL238` / `ASDXCS` (clear) | — | Display only; sim callsign unchanged. |
| ASDE-X Beacon override | `ASDXBCN 4321` / `ASDXBCN` (clear) | — | Empty clears beacon on display; unparseable falls back to sim transponder. |
| ASDE-X Category override | `ASDXCAT B` / `ASDXCAT` (clear) | — | Wake category. Falls back to derived CWT when cleared. |
| ASDE-X Aircraft type override | `ASDXTYPE B738` / `ASDXTYPE` (clear) | — | Display only. |
| ASDE-X Fix override | `ASDXFIX SEGUL` / `ASDXFIX` (clear) | — | Display only; falls back to AsdexConfig fix rules when cleared. |
| Tag (untermination) | `ASDXTAG` | — | Clears terminated bit so the per-tick reconciliation re-emits. |
| Terminate | `ASDXTERM` | — | Hides track on ASDE-X; emits one-shot delete to clients. |
| Suspend | `ASDXSUSP` | — | Sets `Status=Suspended` on ASDE-X track DTO. |
| Unsuspend | `ASDXUSUS` | — | Restores `Status=Associated`. |
| Inhibit alerts | `ASDXINHIB` | — | Suppresses safety-logic alerts for this aircraft on ASDE-X. |
| Enable all alerts (global) | `ASDXALERTS` | — | Clears alert inhibits across all aircraft in the room. |

### Flight Plan

| Command | Primary | Aliases | Notes |
|---------|---------|---------|-------|
| Change destination | `APT KSFO` | `DEST` | Changes aircraft destination airport. Accepts FAA (`OAK`) or ICAO (`KOAK`); resolves to canonical ICAO. Rejects unknown airports. A change to a different airport clears the arrival state for the old one — STAR, approach, and any pattern or approach being flown to a runway there (warned as `pattern to RWY 30R cancelled by APT OAK`), so a following `ERD`/`ELB`/`EF` resolves its runway at the new destination. `APT` to the airport the aircraft is already approaching or flying a pattern at only corrects the plan and keeps everything; with no arrival to cancel it is a flight-plan edit that takes no axis, so the direct, route, assigned heading and every queued block stand, and a STAR to the old airport (unless it also serves the new one) is cancelled: its published speeds and descend via end, its legs go wherever they sit in the route while a fix appended after it stays, an aircraft left with no route flies present heading, and the RPO is warned `STAR {id} cancelled by APT`; a departure's climb is never touched. On an airborne aircraft the ground layout switches to the new airport's, so a following `LAND @HELI1` or `ATXI` resolves names there; on the ground nothing moves; an aircraft low over the field its layout covers (within 0.3 nm, at or below 500 ft above the field) keeps that layout and only its destination changes. Scenario presets and triggered blocks behave as typed commands do. |
| Create IFR flight plan | `FP B738 220 KBOS DCT KJFK` | — | Altitude in hundreds (220 = FL220); `OTP/055` files VFR-on-top at 5,500 ft (an IFR plan with the OTP notation). `A170` files at or above FL170, and `170/SJC/110` files FL170 until SJC, then 11,000 ft. Type accepts equipment suffix (`B738/L`) — split into AircraftType and FaaEquipmentSuffix; a wake prefix (`H/B763/L`) is dropped. With no suffix typed, a new plan gets /A and an existing plan keeps its suffix. Departure/destination accept FAA (`OAK`) or ICAO (`KOAK`) — resolved to canonical ICAO when recognized; an unrecognized identifier (e.g. a non-US airport like `WSSS`) is kept as typed rather than rejected. Single-token route is treated as destination only (`FP C172 050 MOD`). Create-or-amend: if the aircraft already has a flight plan, the typed fields amend it in place. Auto-assigns a discrete beacon code if none was typed in the command; pilot keeps squawking their previous code until told `SQ`. |
| Create VFR flight plan | `VP C172 5500 KOAK DCT KJFK` | — | Altitude as an altitude argument: two or three digits are hundreds, four or more feet (`55`, `055` and `5500` are 5,500 ft); a bare `0` files none. Type accepts equipment suffix (`C172/G`) — split into AircraftType and FaaEquipmentSuffix; a wake prefix is dropped. With no suffix typed, a new plan gets /A and an existing VFR plan keeps its suffix. Departure/destination accept FAA (`MOD`) or ICAO (`KMOD`) — resolved to canonical ICAO when recognized; an unrecognized identifier (e.g. a non-US airport like `WSSS`) is kept as typed rather than rejected. Single-token route is treated as destination only (`VP C172 5500 MOD`). Create-or-amend (stars.md Table 23), but only over a VFR plan: if the aircraft already has a VFR flight plan the typed fields amend it in place, while an existing IFR plan (VFR-on-top included) is refused with DUP NEW ID rather than being converted to VFR. Auto-assigns a discrete beacon code; pilot keeps squawking their previous code until told `SQ`. |
| Flight Data (abbreviated FP) | `DA C172 065 4304` | — | CRC F6 key. In a STARS-profile Radar (and on Mixed with no owned track) a typed `DA` is CRC's STARS DA, sent to the server's flight data function, so this pilot command needs `$DA` there; it is unchanged everywhere else. Optional fields in any order, read as CRC's STARS reads them (Table 12 in `docs/crc/stars.md`; the CRC F6 key reads them the same way): type (2 to 4 alphanumerics starting with a letter, with optional equipment suffix `C172/G`; /A when none is typed), altitude (3 digits, hundreds of feet), beacon code (4 octal digits, 0-7 only), scratchpad 1 (a backtick or `Δ`, then up to 4 letters, digits, plus, period, asterisk, slash, backtick or `Δ`; `` `VFF ``), scratchpad 2 (`+`, then the same, `+VFF`), flight rules (`.V` VFR / `.P` VFR-on-top / `.E` IFR). A token that is none of these refuses the whole DA (`{token} is not a DA field (beacon, `SP1, +SP2, type, altitude, .V/.P/.E)`); a `DEP*ARR` token such as `KOAK*KAPC` is refused as `departure*destination is not a DA field` — it is never taken as the type. Creates VFR FP by default. Create-only: errors with DUP NEW ID if aircraft already has a flight plan. Auto-assigns a discrete beacon code if none was typed; pilot keeps squawking their previous code (e.g. 1200) until told `SQ`. |
| Set remarks | `REMARKS /V/ STUDENT` | `REM` | Sets flight plan remarks field |
| Cancel IFR | `CIFR` | — | Changes aircraft from IFR to VFR. Sets flight rules to VFR and clears filed altitude. Needed before issuing VFR-only commands (traffic pattern, VFR holds, touch-and-go, etc.) to an IFR aircraft, unless [VFR commands for IFR aircraft](#vfr-commands-for-ifr-aircraft) is set to allow them. It only flips the flight rules: an aircraft flying an approach keeps it. |

### Consolidation

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Active position | `AS 2B` | — | — |
| Consolidate | `CONS 1T 1F` | — | — |
| Consolidate full | `CONS+ 1T 1F` | — | — |
| Deconsolidate | `DECON 1F` | — | — |

### Sim Control

| Command | Primary | Aliases | Concatenated |
|---------|---------|---------|-------------|
| Pause | `PAUSE` | `P` | — |
| Unpause | `UNPAUSE` | `U`, `UN`, `UNP`, `UP` | — |
| Sim rate | `SIMRATE 2` | — | — |
| Delete aircraft | `DEL` | `X` | — |
| Assume live traffic | `ASSUME` | — | Rarely needed for an airborne shadow: any control command assumes it first (see [Live Traffic](#live-traffic-assume)) |
| Return to live traffic | `UNASSUME` | — | Releases an assumed aircraft to the feed; the shadow returns on the next update if the feed still tracks it |
| Auto-delete on hold-short | `ONHS DEL` | — | Queues a delete that fires when the aircraft reaches HoldingAfterExit after landing. Datablock shows a trailing `*` while armed. |
| Auto-delete after a crossing | `CROSS 19R; DEL` | — | Queues a delete that fires once the aircraft is clear of the far side of the runway it just crossed. Same `*` marker. |
| Cancel auto-delete | `NODEL` | — | Strips every queued delete — `ONHS DEL`, `CROSS …; DEL`, `AT <fix> DEL` — and re-arms `AutoDeleteExempt` so scenario-level auto-delete also won't touch the aircraft, the departure auto-delete distance included. Distinct from the `NODEL` *modifier* on `CLAND`/`TAXI`/`EL`/`ER`/`EXIT`/`LAND`, which sets the exempt flag at the time those commands are issued. |
| Delete conditional(s) | `DELAT` / `DELAT 2` | `DELCOND`, `DC`, `CXL`, `CLR` | — |
| Show conditional list | `SHOWAT` | `SHOWCOND` | — |
| Say | `SAY text` | `SAYF` | — |
| Say speed | `SSPD` | — | Aircraft reports current speed (includes Mach at/above FL240) |
| Say mach | `SMACH` | — | Aircraft reports current Mach number |
| Say expected approach | `SEAPP` | — | Aircraft reports expected approach |
| Say altitude | `SALT` | `VALT` | Aircraft reports its altitude: `Level X`, `Leaving X for Y`, or the plain present altitude inside a controller at-or-below band; never read back as a command |
| Say heading | `SHDG` | — | Aircraft reports heading (includes direct-to fix if navigating) |
| Say position | `SPOS` | — | Aircraft reports position relative to a route/DCT fix or sizeable airport |
| Spawn now | `SPAWN` | — | — |
| Spawn delay | `DELAY 120` | — | — |
| Hold for release | `HFR SJC` | — | Arms hold-for-release for an airport's IFR departures (global) |
| Disarm hold for release | `HFROFF SJC` | — | Releases the held departures and the queued spawns already due, keeping their spacing; `HFROFF SJC 2` releases one every 2 min until back on schedule (global) |
| Release departure | `REL SJC` | `CTOA` | `REL N123` releases a specific aircraft; `REL SJC 2` releases the field's queue 2 min apart (global) |
| Call for release | `CFR 1830` | — | Marks the selected departure released with a −2/+1 min CFR window; alerts the instructor if it departs outside it. `CFR` = immediate release; `CFR OFF` clears; `CFR CHECK` prints the window status |
| Active runways | `ARWY OAK 28L 28R` | — | Replaces an airport's active runways (`28L,28R` too); airport omitted = the primary airport. `D28L` departures only, `A28R` arrivals only, `30` both. `ARWY OAK` shows the list; `ARWY OAK NONE` clears it (global) |
| Wait (seconds) | `WAIT 30` | — | — |
| Wait (distance) | `WAITD 4` | — | `WAIT 4NM` and `DELAY 4NM` mean `WAITD 4` |
| Timer | `TIMER 5:00 text` | `TMR` | Countdown reminder; on expiry posts a green SAY (`text`, or `timer expired`). Global, or prefix a callsign. `TIMER CANCEL <id\|ALL>` cancels |
| Bookmark | `BM Go-around 28R` | `BOOKMARK` | Marks the current timeline position (global). `BM LIST`, `BM REN <id> <name>`, `BM DEL <id\|ALL>`, `BM GO <id>`, `BM NEXT`, `BM PREV` |
| Flag | `FLAG took the long way` | — | Bookmarks the current second with a note. Global, or prefix a callsign to name the aircraft (`SWA12 FLAG took the long way`) |
| Add aircraft | `ADD IFR H J ...` | — | — |
| Force heading | `FHN 270` | — | — |
| Force altitude | `CMN 240` / `DMN 240` | — | — |
| Force speed | `SPDN 250` or `SPDN RFAS` | `SLN`, `SPEEDN` | — |
| Set turn rate | `TRATE 3` | — | — |
| Warp | `WARP FRD [hdg] [alt] [spd]` | — | — |
| Warp ground | `WARPG location` | — | — |

---

## Detailed Command Documentation

### Ground Commands

| Command | Effect |
|---------|--------|
| `PUSH` | Push **straight back** from parking (a tug at 5 kt) — the nose keeps the stand heading. For a push that ends aligned for the taxi out, use one of the facing forms below (`PUSH Y A1`, `PUSH Y FACE S`, `PUSH $spot`). |
| `PUSH FACE E` / `PUSH >E` | Push back turning the nose onto east: a straight push-off first, then a rolling turn on the type's turn radius (the tight radius when the nose has to come round more than 135°). Every turn happens while moving — a tug never pivots a stopped aircraft. |
| `PUSH TAIL W` / `PUSH <W` | Push back with the tail pointing west (equivalent to `FACE E`) |
| `PUSH A` | Push back onto taxiway A. Off a stand whose own ramp lead-in reaches a ramp taxilane A, the aircraft first tries a push along the lead-in onto that junction, held there with the nose on the lead-in's bearing so the tail does not reach into A (a pushes-only plan; otherwise the rules below apply; not for a movement-area taxiway or `PUSHF`). When A runs **across** the push (its centreline meets the push line at 45° or more) the aircraft pushes straight back until it reaches it, nose still on the stand heading. When A runs **alongside** (within 45° of the push) it pushes off the stand and S-curves onto A's centreline, ending on A with the nose along it. When neither holds but the stand's own ramp lead-in turns onto the end of A through a fillet and the push lands in that corner, the aircraft pushes straight back and stops there, nose on the stand heading (SFO F5 `PUSH T7A`). Otherwise `Unable, taxiway A is not behind the aircraft`. Name the facing when it matters: `PUSH A A1` (face toward A1) or `PUSH A FACE E`. |
| `PUSH TE FACE E` | Push back onto TE's centreline lined up along whichever direction of TE is closest to east, and stop once lined up. When the push would run past a charted end of TE, the tug instead plans a faced push-pull stopping on that end (OAK 24 `PUSH TE FACE S`); a push that overshoots abeam TE is still refused |
| `PUSH TE TAIL W` | Same — `TAIL W` and `FACE E` resolve to the same alignment |
| `PUSH TE T` | Push back onto taxiway TE with the nose toward its junction with taxiway T, in whichever direction along TE turns the nose least. Near the junction the push stops with the nose one turn radius short of it. Farther away, T only picks the direction: the push ends as soon as the aircraft is lined up on TE at its exit, and when the junction is more than 1,500 ft away the readback adds `(T is <n> ft away; facing only)`. A tow of more than 500 ft to reach TE is accepted with `(taxiway TE is <n> ft away; long push)`. Swinging across the pavement of T, or of any taxiway meeting TE, within one fuselage length of where the aircraft lines up is part of the move and not refused |
| `PUSH $7A/PULL` / `PUSH @4A/PUSH` | Force how the tug moves the aircraft on that leg: `/PULL` tows it nose-first, `/PUSH` pushes it tail-first. Every move is that kind except the push-off from a stand, and a `/PUSH` onto a spot ends on the spot itself. Works on a `$spot`, `@gate`, `#node` or marked point, including each `PUSHM` point (`PUSHM @F8 $7A/PULL`). Refused with `Unable, spot 7A cannot be reached by a pull` when no plan of that kind fits; the pilot reads `pull forward to spot 7A` / `push back to spot 7A` |
| `PUSH ~37.61523/-122.38604/090` | Push to a marked point: any ramp position as latitude/longitude (decimal degrees) with an optional magnetic facing; add `/PUSH` or `/PULL` last to force the motion (`~37.61523/-122.38604/090/PULL`). Refused on a runway, a holding position or a movement-area taxiway (`Unable, the marked point is on taxiway A`), and when the whole aircraft would not end clear of one. The pilot reads `push to the marked point, face east` (`…, hold` without a facing) |
| `PUSH TE @B27` | Refused: a `@gate`, `$spot` or `#node` destination must be the first `PUSH` argument (`PUSH @B27`), never a later one |
| `PUSH #1926` | Push to ground node 1926 (the ground view's node id): parks when the node is a gate or helipad (no facing then), holds on it when it is a spot, holds there otherwise. Takes the same optional facing as `$spot` (`PUSH #1926 FACE E`, `PUSH #1926 A1`). Refused when the tow would take the aircraft past a movement-area taxiway at that node (every one at a junction) other than the taxiway it starts on: `Unable, the move to node 1926 would take the aircraft <n> ft past taxiway A`. `PUSHF` forces it, noting `(forced: tow runs past taxiway A, coordinate with ground)` |
| `PUSH @4A` | Push back to gate 4A and park there on the stand's own heading, the way a tug lines an aircraft up on a stand: pushed or pulled onto the stand's line from whichever side needs fewer reversals. A stand takes **no facing** — `PUSH @4A FACE NE` is refused. |
| `PUSH $7A` | Push onto spot 7A — the tug works the aircraft onto the spot's line from whichever side needs the fewest reversals (a push past the mark then a pull back, or a turn then a pull), always ending with a slow pull forward onto the mark, lined up **nose-out** toward the parent taxiway with the nosewheel on the mark. Off a gate it prefers to push straight back along the lead-in line, pivot onto the spot's lane and pull forward onto the mark. The aircraft is kept clear of the taxiways behind the alley (see below) |
| `PUSH $7A TAIL W` | Push onto spot 7A with tail pointing west (= face east), overriding the default nose-out facing |
| `PUSHM $6A $6B` | A tug move through two or more ramp points in order — `$spot`, `@gate`/`@helipad` or `#node` — planned as one chain of pushes and pulls with a pause at every reversal. The tow passes each point before the last within half a wingspan without stopping there, and the last point is where it stops. Ends as `PUSH` to the last target would (a gate parks, a spot or node holds). An optional trailing `FACE`/`TAIL` sets the final facing, except onto a gate. Issued to an aircraft already under tow it replaces the rest of the move. |
| `PUSHP A G N` | Push onto taxiway A and carry on along it until the whole aircraft is past G, then stop facing north: `PUSHP <taxiway> <point> <facing>`, strictly positional. The point is a crossing taxiway or a `$spot`, `@gate` or `#node` (a spot or gate counts at its lead-in's junction with A, else projected onto A; a node on A is itself, else projected). The facing is the nose (`N`, `FACE N`, `>N`) or the tail (`TAIL S`, `<S`) as a cardinal only, snapped onto the nearer of A's two directions; one more than 67.5° off both is refused (`Unable, A runs north-south, say facing north or south`). The nose and both wingtips stop at least the point's half object-free width (or the fillet tangent on the push side, if more) plus 5 ft past its clearance line, so no part of the aircraft is left across G. The tow flies chord legs along A (below) and has no forced form. Accepted at parking, holding after pushback, and from an aircraft stopped on a taxiway, taxiing (held or not), holding in position or holding short of a taxiway: there the push ends its hold, its taxi route and any stored takeoff, line-up or landing clearance, and the answer ends `(dropped: takeoff clearance for 28R) (taxi route cleared)`, each note only when it applies. A rolling aircraft is refused (`Unable, still taxiing; HOLD first`), as is one holding short of or over a runway, lined up or following (`Unable, cannot push from here`), one during a tow (`Unable, a push past a point cannot change a tow under way — PUSHM re-plans it, or TAXI out`) and during the tug's brake (`Unable, tug stopping`). The pilot reads `push onto A, past G, face north`, or `push back on A, past G, face north` when already on A (a node is no name a pilot says, so the spoken text drops its past clause). Also refused: `Unable, cannot find taxiway A near us`, `Unable, G is not behind us facing north`, `Unable, A ends before we clear G`, `Unable, G does not meet A`, `Unable, cannot find spot 24`, `Unable, cannot line up on taxiway A from here` (a tow whose last leg would stop more than 3 ft past its stop), `Unable, SKW3398 is close behind` (see below), and a whole tow past the 2,000 ft sanity guard |
| `PUSH` waiting on the stand | A `PUSH` (any form) or `PUSHM` that must wait for an aircraft that can move is accepted and waits on the stand, read back `(waits at the gate for UAL300)`, status "waiting to push"; it pushes by itself once the aircraft is clear. `RES` is refused naming that aircraft, `BREAK` starts it now (15 s), `PUSHF` replaces it with a forced push, and any other `PUSH` form re-plans it from the stand |
| `PUSH` to an aircraft under `HOLD` | Every new push (`PUSH`, `PUSHM`, `PUSHP` and the forced forms) is a new movement clearance and releases a `HOLD`, as `TAXI`, `RES` and `FOLLOWG` do; it leaves a `GIVEWAY` as it was. A mid-push `PUSH FACE`/`PUSH TAIL` amendment releases a `HOLD` too |
| `PUSHF $7A` / `PUSHMF $7A $7B` | A **forced** `PUSH` / `PUSHM`, for when YAAT refuses or stalls a push it shouldn't. It takes every `PUSH` / `PUSHM` form and reads back the same. It flies the planner's best shape without the taxiway checks, the parked-aircraft checks or the object-free-area clearance, and never stops for parked aircraft. It still yields to moving traffic, and it is still refused onto or across a runway or a runway holding position, past 2,000 ft, or with outlines already overlapping |
| `TAXI S T U W W1` | Taxi via taxiways S, T, U, W, W1. With no destination, the **final** taxiway gives no onward direction, so the aircraft taxis to where the route meets it and holds short of it, never in the intersection — the response notes it (e.g. `[holding short of W1: route ends at W1, no destination given]`). The same holds for a bare `TAXI B` given on C: the aircraft stays on C and holds short of B. Continue it with a follow-up `TAXI`, a destination (`RWY`/`@parking`), or a turn hint on the last taxiway (`TAXI C >D`), all of which commit a direction and taxi the full leg. `RES` and `CROSS` do not release this hold (`holding short of W1 where the route issued ends — issue a TAXI that includes W1`); where the route ends at a **runway's** bar, `CROSS` of that runway does release it and the aircraft crosses to the far bar, while `RES` is refused (`aircraft is holding short of 19R where the route issued ends; only CROSS, a new TAXI, or DEL apply`). Auto-cross All does not pre-clear that bar: the aircraft holds short there, and a `CROSS` given before it arrives extends the route across to the far bar. A route that **starts** on a runway's holding position, or with the aircraft rolling within a few hundred feet of it, holds short of that runway the same way and never crosses uncleared (readback `taxi via H, hold short of runway 19R`, no crossing); auto-cross All still crosses a runway the route is seen to cross, and a `TAXI` with a destination is unchanged. `CROSS 19R` or a bare `CROSS` while the aircraft rolls toward that start bar clears the whole crossing (both bars of the runway) and keeps the route's later holds; `CROSS` after an `HS` of that runway is accepted too, and `RES` is refused there. When the aircraft is rolling too fast to brake short of the hold, the answer is `Unable to hold short of W1, stopping` and it stops at its firm braking rate. |
| `TAXI B` / `TAXI B EXP` (on B) | A bare `TAXI` naming only the taxiway the aircraft is already on, with at most `EXP`/`NODEL` (no destination, further taxiway, node reference, turn hint, `HS` or `CROSS`), is refused: `TAXI B rejected: already on B; give a destination or a further taxiway`. The aircraft stays where it is, wherever it stands on B (including holding short of a runway), and the pilot says nothing. The same bare `TAXI B` to an aircraft holding short of B at the end of a route with no destination (`TAXI C B`, then `TAXI B`) is refused too, since it would only end at the same hold: `holding short of B: give a direction (>B or <B) or a destination`, or `holding short of B: B lies behind, give a destination` when B cannot be taken from where the aircraft stands. A directed `TAXI` (`TAXI B C`, `TAXI B 30`) is not bare; `TAXIAUTO` and a `TAXI` on the landing rollout are never refused as bare. |
| `TAXI TAXI B 28R` | A route that starts with a second `TAXI` is refused rather than read as a taxiway named TAXI: `TAXI given twice: send the route once, after a single TAXI`. The same applies to `TTP TAXI …` and `RWY 30 TAXI TAXI …`. Only the first route token is checked, so a real taxiway whose name looks like a command word still taxis. |
| `TAXI A2 C2` (KCOS, a declared crossing of 17R/35L; KOAK `TAXI D F` across 33) | A bare `TAXI` that crosses a runway, with no destination, ends on the far taxiway **clear of the runway**, not at the centreline: the route stops where the aircraft's tail and nose are both 10 ft past the far hold line, measured square to the line (half the aircraft's length plus 10 ft past the bar on a straight taxiway; AIM 4-3-21.b). The response notes it — `[holding short of 17R/35L at A2 — route ends on C2 clear of 17R/35L, no destination given]`, reading `crossing 17R/35L at A2 — …` once `CROSS` or auto-cross has cleared the bar. An `HS` before the crossing keeps it bare; `TAXI … HS 35L`, a destination or a further taxiway keeps the old behaviour. With no far hold line within 500 ft the route stops at the junction as before. When the taxiway has no room (a T, a runway centreline or another runway's bar comes first) the pilot refuses `Unable, no room on C2 to clear 17R/35L, request taxi instructions` and stays put. |
| `TAXI T U W 30` | Taxi via T, U, W to runway 30. The runway in a taxi clearance is normally a confirmation of the assigned departure runway (7110.65 §3-7-2), so naming a *different* one is honoured as a runway change rather than refused: the aircraft is re-assigned and the response warns. With a SID briefed (a SID initial altitude held, or a climb via in force from the departure clearance), the warning says the departure clearance for the old runway no longer applies and the SID runway transition follows the new runway once you re-issue the amended clearance, before the aircraft enters the runway (§4-3-2.c.1 NOTE 1); with only a stored takeoff clearance (a mid-taxi `CTO`/`LUAW`), it says that clearance is void (the warning names the clearance that made the change: "taxi clearance", or "takeoff clearance" / "line up and wait clearance" for the implicit taxi of a `CTO`/`LUAW` at a taxiway hold short) — a takeoff clearance is runway-specific (§3-9-10.a) and is cancelled explicitly (§3-9-11). An arrival taxiing across the field, or an aircraft with nothing briefed yet, gets no warning. |
| `TAXI T U W RWY 30` | Same as above (explicit RWY keyword) |
| `TAXI …` / `TAXIAUTO …` / `RTAXI …` / `CROSS` at a taxiway hold short, to an aircraft holding a stored clearance | A new taxi clearance replaces the aircraft's phases, so it drops a stored takeoff, line-up and wait or landing clearance, and the response ends by naming each one dropped, the takeoff or line-up clearance first: `(dropped: takeoff clearance for 28R)`, `(dropped: line up and wait clearance for 28R)`, `(dropped: takeoff clearance for 28R; landing clearance for 28R)`. The note also ends a zero-segment parking reply (`Taxi via @NEW7 (dropped: takeoff clearance for 28R)`). No takeoff or line-up clearance is named when the taxi changes the runway before any departure clearance was read (the runway-change warning already says it is void), nor for an `RTAXI`, which keeps or voids it itself, nor for the taxi a `CTO`/`LUAW` at a taxiway hold short issues. A landing clearance is not named once the aircraft has landed on it (rollout, runway exit, holding after the exit, a pull-up to the parallel's hold short, a follow or hold in position after landing), since the landing consumed it. |
| `TAXI A F1 B 1L` (SFO) | When the last taxiway carries no holding-position bar for the runway but a short numbered stub off it does (B runs past 01L's south end; the 1L bars are on M1 and A2, within 600 ft), the aircraft taxis the stub and the response notes it — `[via M1 — B reaches 1L through M1]` — with the stub in the route summary (`… B M1, RWY 1L`); the spoken readback stays the clearance as issued. A runway the taxiway does not serve is still refused (`Taxiway B does not reach runway 1R — specify a connecting taxiway.`); an unnamed letter taxiway is never taken as the stub. |
| `TAXI 28R` / `TAXI RWY 28R` | Runway only, no route: the aircraft must already be **at** runway 28R — standing at one of its hold-short bars, or a short (≤600 ft) straight run ahead on the taxiway it occupies to that bar. It holds short there (a following `LUAW`/`CTO` lines it up). Anywhere else the command is refused (`… is not at runway 28R — give a taxi route (TAXI <taxiways> 28R) or use TAXIAUTO 28R to auto-route`) so an under-specified clearance never sends an aircraft across the airport on a guessed route. Scenario presets use this form for departures spawned at their bar. An aircraft whose nose is already past the bar holds where it stands, while no part of it is on the runway and its main gear is within 100 ft of the bar: `… — holding in place (runway 28R assigned)`, with the warning `already past the 28R hold-short line — holding in place, clear of the runway`. |
| `TAXI C 33` / `TAXI C D 33` / `TAXI C 33 HS C` (standing at a bar of 33) | A route to a runway from a bar of that same runway, in the runway's departure half, holds there instead of walking on (OAK `TAXI C 33` from C's west bar). The aircraft holds where it stands even when its nose is already past the bar (no part of it on the runway, main gear within 100 ft of the bar), answering `Already at runway 33 — holding in place (runway 33 assigned)`. A named taxiway the bar does not touch is noted, not refused: `TAXI C D 33` notes `D not taxied — already holding short of runway 33`; an `HS C` on the taxiway it stands on notes `HS C not applied — already on C, holding short of runway 33`. An unknown taxiway is still refused, and an aircraft standing on the runway keeps the ordinary answers. |
| `TAXI $1` / `TAXI @B2` (no taxiways named) | From inside the ramp (at a gate, or pushed back onto the ramp), the aircraft stays inside the ramp: ramp taxilanes, at most one cut straight across the apron between them (clear of other aircraft and occupied stands), and at most one implied one-way lane (below). SFO, pushed off B2 onto M5: `TAXI $1` runs out along M2 and cuts across onto M1 short of spot 1, noting `[M1 not in clearance]`. When no route stays inside the ramp the TAXI is refused: `Unable, need a route to spot 1. To auto-route it: TAXIAUTO $1` (`@X` for a gate) — name the taxiways, or use `TAXIAUTO`. From the movement area the aircraft auto-routes as before, and the response warns `[taxiing via A — not in the route issued]` for each movement-area taxiway it drives. |
| `TAXIAUTO 28R` / `TAXIAUTO @A12` / `TAXIAUTO $8` | Auto-route (A* pathfinding) from wherever the aircraft stands to runway 28R, parking A12, or taxi spot 8, then behave exactly as the equivalent `TAXI` with that route — hold-short annotation, auto-crossing, readback. Unlike a bare `TAXI @A12`/`TAXI $8`, it is never kept inside the ramp and carries no warning about taxiways the route drives. A trailing `EXP` (`TAXIAUTO 28R EXP`) is "taxi without delay", as on `TAXI`. A runway destination holds at the full-length bar on the aircraft's own side of the runway (SFO 28R from the south holds at C's south bar, not the north one); an aircraft already at that bar holds there ("Already at runway 33 — holding short (runway 33 assigned)"). |
| `TTP A B K` / `TTP A B HS 28L` / `TTP B K A EXP` | Taxi to the gate in the flight-plan remarks along the named taxiways: expanded at parse time to `TAXI A B K @GATE` (`TAXI A B @GATE HS 28L`), so routing, the `@GATE` resolution (a parking-area remark included, free stand or ramp-edge hold), the readback, the echo, the log and the recording are `TAXI`'s own and show the expanded `TAXI`. Takes `TAXI`'s path arguments (`HS`, `CROSS`, `NODEL`, `EXP`); a runway in the path stays a path segment and a `$spot` stays a via. Refused: a bare `TTP` or a hold-short-only path (`TTP needs a taxi route; use TAXIAUTO @GATE to route automatically`), and a stand token or `RWY` (`TTP taxis to the gate in the flight plan remarks; use TAXI ... @{stand} for another stand`). A bare `/V/ E8` remark (no `GATE` keyword) counts as the gate when the airport's layout has a stand or helipad named E8. A flight plan with no remarks gate gets the `TAXI @GATE` refusal (`No gate in {callsign}'s flight plan remarks; name the stand with @`). Autocomplete after `TTP ` offers taxiway names and no stands. |
| `RTAXI B K A` / `RTAXI B K A HS 28L CROSS 1L` / `RTAXI B K A EXP` | Re-route a taxiing aircraft and **keep its destination**: the runway (with its hold short), the stand (`@B9`) or the spot (`$7A`) of the taxi route it holds, so only the path is retyped. A bare `TAXI A B` still means stop at the end of the path. The arguments are `TAXI`'s (`<path> [HS …] [CROSS …] [EXP]`, `NODEL` and turn hints too), and the route, routing, replace-plan rule, warnings and the pilot's readback are `TAXI`'s own: the readback is exactly the full `TAXI` the aircraft would have been given, including an `unable {taxiway}` lead-in for a taxiway it dropped and a covered `CROSS` in the same block. What it keeps: the destination, and `NODEL` (typed, or already requested by the aircraft). What it drops, for the controller to restate: not-yet-started `CROSS` clearances, explicit hold shorts, `EXP` and queued ground blocks (an `RTAXI` is a fresh ground clearance). A crossing under way is finished; an aircraft held short of a runway bar the new route still crosses stays held until `CROSS`. A stored `CTO`/`LUAW` is kept or voided by its own warning, so no dropped note names it; a stored landing clearance still shows in the dropped note. An aircraft held at the ramp edge of a full parking area keeps the area as its destination (`@GATE`): the `RTAXI` re-resolves it from the remarks and is not refused as complete. A trailing destination equal to the kept one (`RTAXI B K A 28L`) is accepted as redundant; a different one is refused: `RTAXI keeps runway 28L; use TAXI B K A 1L to change the runway` (`RTAXI keeps @B9; use TAXI … to change the destination` for a stand or spot). A stored `LUAW` or takeoff clearance is kept when the new route reaches the same runway entry (the same hold-short node), otherwise it is void and the warning reads `RTAXI reaches runway 28L at a different entry: the takeoff clearance issued for 28L is void and must be re-issued`. Refused to the instructor/RPO only, with no pilot "unable": `RTAXI rejected: not cleared to taxi; use TAXI` (no taxi route held), `RTAXI rejected: route has no destination to keep; give one with TAXI <path> <runway/@gate/$spot>` (a route that ended on a taxiway), and `RTAXI rejected: taxi to 28L complete; use TAXI` (the route is finished). The speech phrases "amended / new / revised taxi instructions, taxi via …" map to it. |
| `TAXI … @B*` / `TAXIAUTO @B*` | `@{prefix}*` in place of a stand id taxis to one free stand whose name starts with the prefix (case-insensitive): `TAXI A @B*`, `TAXIAUTO @SIG*`. Stands another aircraft holds, the stand the aircraft is parked on and the names the airport sidecar lists in `nonGateParking` are skipped, stands that fit the aircraft's type are preferred (every matching stand when none fits), and the same callsign and traffic give the same stand. The readback and result line name the picked stand exactly as `@B4` typed by hand would. When no stand is free, or nothing matches the prefix, the command is refused to the instructor/RPO: *No free stand matching B\* at this airport*. A bare `@*` is a usage error (*@\* needs a stand-name prefix: @B\* taxis to a free stand whose name starts with B*). `TTP` does not take it, and `TAXIALL` refuses it (*TAXIALL takes a stand name, not a prefix (@B\*); use TAXIAUTO @B\* per aircraft*). |
| `TAXI … @GATE` / `TAXIAUTO @GATE` | `GATE` in place of a stand id names the stand in the aircraft's flight-plan remarks (`/V/ GATE E8, 28R` → taxi to E8; a bare `/V/ E8` too, when the layout has a stand or helipad named E8, and a keyword remark wins over it), and the clearance resolves, reads back (`@E8`) and logs exactly as `@E8` typed by hand. A real stand or helipad named GATE on the layout still takes the token. When the remarks name only a parking area (`/V/ PARKING SIGNATURE, 28R`), the airport's sidecar `parkingAreas` entry gives the area's stands and the aircraft taxis to a free one that fits its type (the whole area when none fits), the same stand every time for a given callsign and set of taken stands; a typed `TAXI` reads back `taxi to SIGNATURE via C`, and `TAXIAUTO @GATE` reads back `taxi to SIGNATURE` too (the picked stand is never read). When every stand of the area that fits is taken the command is still cleared and reads back the same: the aircraft taxis to the area's ramp edge (the last movement-area node on its route) and on along the ramp taxilane until its tail clears every movement-area centreline by the wingtip clearance floor, never deeper into the ramp, then, unless a fitting stand freed during the taxi (rechecked once on arrival at the hold: the aircraft continues to that stand as an internal taxi, with no readback or report, and parks there), reports `{callsign}, holding on T421 at the SIGNATURE ramp, no parking available, request instructions` (`holding at the SIGNATURE ramp, …` with no usable lane). From that hold, or from anywhere in the ramp while the area is still full, `TAXI @GATE` or `RTAXI <lane>` keeps it where it is and the pilot repeats the report; with a fitting stand free the same clearance taxis it there. A full-area route that starts at a runway hold short keeps that hold short. Two refusals go to the instructor/RPO only, with no pilot "unable": *No gate in {callsign}'s flight plan remarks; name the stand with @* and *{callsign}'s remarks name parking area {AREA}, which matches no stand at this airport; name the stand with @*. |
| `TAXI B B5 EXP` / `TAXIAUTO 28R EXP` | Taxi **without delay** (7110.65 §3-7-2.j): `EXP` is written last, after any `HS`/`CROSS`/`RWY` list, and ends that list. The taxi speed cap rises ×1.3 and the aircraft accelerates at 1.5 kt/s (1.0 for a helicopter) instead of the 1.0 breakaway rate. A **Super or Heavy** gets no increase in speed or acceleration (7110.65 §3-7-3.a); an explicit `SPD` is still allowed. The readback and echo put `, without delay` after the route and before any hold-short clause: `Taxi via F, without delay, HS 01L/19R at F`. The pilot's readback of an expedited `TAXI` says one `without delay`, which covers every crossing it reads. The expedite lasts until `NORM`, `SPD`, `RNS`, `HOLD`, `HS`, `GIVEWAY`, a `TAXI`/`TAXIAUTO` without `EXP`, or a `RES` or `CROSS` without `EXP` that releases the aircraft from a stop; a bare `RES` to a rolling aircraft keeps it. A standalone ground `EXP` on a taxiing aircraft starts the same expedite. Under a commanded `SPD`, an expedited taxi accelerates at the normal rate. |
| `TAXI G D J` / `TAXIAUTO $1` (on the landing rollout) | Accepted while the aircraft is still rolling out. The route is stored and the aircraft leaves the runway by the exit it implies, then rolls on into the route with no "clear of the runway" call. See *TAXI or TAXIAUTO on the landing rollout* below. |
| `TAXI …` / `TAXIAUTO …` from a push-back stand | A jet or turboprop taxied off a stand that is normally left by a push is still cleared and taxis; the response ends with a note, `(26 normally needs a push first)`, for the instructor/RPO only. When an aircraft parked at its own stand blocks the first turn off the stand, the note reads `(29 needs a push first: the turn is blocked by SWA1905 at 27)` and the aircraft waits on its stand, nose-in and still on its gate, showing whom it waits for, until that aircraft is out of the turn, also after it was pushed, then taxis by itself. A scripted taxi waits too, without a note. While it waits any `PUSH` form works as from the gate and replaces the taxi, `RES` is refused (`Unable, waiting for SWA1905 at 27`; after a `HOLD` or `GIVEWAY` it releases that, and the aircraft stays on its gate, pushable, until the blocker has left, then taxis), and `BREAK` makes it go now (under a `HOLD` or `GIVEWAY` it is refused with the same answer as `RES`, or `Unable, holding; RES to taxi` once nothing blocks the turn, and the wait goes on: send `RES`, then `BREAK`). A `PUSH` drops a `GIVEWAY` and releases a `HOLD`. A blocker already under a tug still holds the taxi: the note then reads `(29 needs a push first: the turn is blocked by SWA1905)` with no pilot clause. The `TAXI` pilot readback is unchanged unless the turn is blocked: then the whole transmission ends `, we're blocked by the aircraft at gate 27, we'll wait` (a `TAXIAUTO` has no pilot readback). A `TAXI` that does not answer at once (`WAIT`, a delay, a queued block) gives the blocked note as an amber line. No note at a taxi-out or either-way stand, or for a piston or helicopter. |
| `TAXI …` / `TAXIAUTO …` after a bare `PUSH` | An aircraft held after a push whose route sets off at least 135° off its nose turns about to taxi. The taxi is made as cleared and a warning names the pushes that would have faced the route: `THY9WC pushed facing 212 on B and turns about to taxi; PUSH B B5 or PUSH B FACE NE would have faced the route`. The lane (`on B`) is named only while the aircraft stands on that taxiway (within 15 ft of one of its nodes or 25 ft of one of its edges); otherwise it reads `… pushed facing 212 and turns about to taxi; PUSH FACE NE would have faced the route`. The alternatives are `PUSH <lane> <next taxiway>` (when the clearance's next taxiway meets the lane) and `PUSH <lane> FACE <compass>`, joined by `or`; the `FACE` is the reverse of the nose when the nose lies within 45° of the lane's axis, else the compass of the route's first leg. A typed `TAXI` or `TAXIAUTO` applied at once puts it on its result line as ` (… would have faced the route)`, before any `(blocked by …)`. A `WAIT n TAXI …`, a `TAXI` delayed by the pilot's reaction, a scenario preset and a `TAXI` in a `;` block that fires later (`PUSH B ; TAXI B B5 $10`) raise it as one amber warning line when they fire, and their result lines carry none. A bare push's facing stays yours to give: the push is not changed and the pilot's readback is unchanged. |
| `RWY 30 TAXI T U W` | Same as above (RWY-first syntax) |
| `TAXI S T U HS 28L` | Taxi via S, T, U with explicit hold-short at runway 28L |
| `TAXI D C HS E RWY 28R` | Taxi via D, C, hold short of **taxiway** E, then continue to runway 28R. When the cleared taxiways already cross E on the way to the destination, the aircraft holds short there and carries on along them (SFO `TAXI T7A A A1 1R HS H` holds short of H on A, then A1 to 1R). Only when they don't — E is the way *to* the runway, as here — does the hold-short target also steer the route: it is taxied through (D→C→E), not detoured around, as if the command were `TAXI D C E HS E RWY 28R`. With no destination the target always steers (`TAXI A HS H` ends held short of H on A; `RES` and `CROSS` do not release that hold, only a new `TAXI` does). (Runway hold-short targets like `HS 28L` never add a routing waypoint.) |
| `TAXI C D J HS C@J` | Taxi via C, D, J and hold short of C **where J meets it** — the located hold-short form `target@taxiway`. Disambiguates which crossing binds when a looping route meets the target more than once: bare `HS C` here would bind the first C crossing (right where the aircraft starts), while `C@J` binds the C crossing on J and routes the aircraft down J to it. The location taxiway also steers the route (folded into the path like a taxiway HS target). Works with runway targets too: `HS 28R@J` holds at the 28R holding-position bar on J. |
| `HS B` to a held aircraft (Holding In Position, Holding After Exit, Holding After Pushback) | These three holds accept `HS`. With an assigned or stored route the hold short is placed on that route and the aircraft keeps holding. With no route the pilot reads back `hold short of B` and nothing is stored, except a runway (`HS 28R`), which is kept for the next `FOLLOWG`. An aircraft holding short of a runway with no route takes a runway `HS` the same way. So does one that was following and has had no new taxi since (after a `HOLD`, or with its leader gone), moving or not and whatever taxi route it still has, also inside a `CROSS` or `RES` that is itself accepted. An `HS` of the runway an aircraft is held at takes back a crossing not begun, and only a `CROSS` releases it then ([details](#hold-at-a-runway-bar)). An `HS` typed ahead of `TAXI`, `TAXIAUTO`, `RTAXI` or `CROSS` in the same transmission to a held aircraft with no route is refused to the instructor/RPO only: `Give HS after the taxi route, e.g. TAXIAUTO 30, HS B`. |
| `TAXI D F` (OAK, across 15/33) | D and F meet only across runway 15/33 (they join it from opposite sides, at most 300 ft apart along it), so the clearance means a crossing: the aircraft holds short of 15/33 on D, and a later `CROSS` carries it across onto F without stopping. Taxiways on the same side of the runway, joins further apart, a taxiway running along the runway, a join less than 60° off the runway's line (a high-speed exit), or a join that already has a taxiway straight across are not read this way. The readback never says "on 33" for a runway the route only crosses: `Taxi via E C D F HS 15/33 at D @OLD1` |
| `TAXI C3 S2` (SFO, two taxiways that do not connect) | When two named taxiways meet nowhere the aircraft may join them, the aircraft does not invent a route. Between two named taxiways it may silently use only a digit-named stub (`A1`, `AY3`), `RAMP` or a non-movement taxilane, or a taxiway the clearance names, never a lettered taxiway the clearance left out. It crosses a runway the clearance does not name only straight across (entry and exit on opposite sides, bending at most 45° at the centreline) and never runs along or turns on one, bar the first 150 ft to leave the runway the aircraft stands on. When no such connector exists the pilot refuses `Unable, C3 and S2 do not connect, request taxi instructions` (spoken: *"unable, C3 and S2 don't connect, request taxi"*) and stays where it is. Taxiways named in the clearance, the one the aircraft is on and the ones at its starting node count as named, and the way from a stand or ramp onto the first taxiway is not a connector. Two taxiways that do meet, but nowhere the aircraft can reach ahead, are refused `Unable, no route from E onto W ahead, request taxi instructions`, with `(intersection only directly behind, would require turn-about)` when the only junction is behind it. The first transition's allowances (the taxiway the aircraft is on) apply to the first named pair only, so a lead taxiway repeated later in the clearance gets none. The same refusals apply to a scenario-scripted `TAXI` and to `TAXIAUTO`, with an entry in the server log. Two taxiways facing each other across a runway where one is a high-speed exit are refused the same way (KCOS `TAXI A2 C2` over 17R/35L, C2 meeting the runway at 30°): name the runway, `TAXI A2 17R C2 C`, which reads back `Taxi via A2 on 17R C2 C`. An ARTCC's airport sidecar may declare such a pair a crossing of that runway (`crossingPairs`, [ARTCC_CUSTOMIZATION.md](ARTCC_CUSTOMIZATION.md)), and then `TAXI A2 C2` holds short and crosses for a type that can make the turn from the runway onto C2; a B738 cannot (a 150° reversal) and is refused `Unable, can't make the turn from A2 onto C2, request taxi instructions` (spoken *"unable the turn onto charlie two, request taxi instructions"*), a C172 crosses. YAAT ships no such declaration, so bare `TAXI A2 C2` is refused at KCOS. |
| `TAXI T421 C Z B M1 1L HS $17` | Taxi via T421, C, Z, B, M1 to runway 1L, holding short of **taxi spot 17** on the way (the `$spot` form inside `HS`). The aircraft stops just short of the spot node — here on Z at the C junction, SFO's west-end coordination point — and continues to 1L on `RES` / `CROSS`. Everything after `HS` is a hold-short target until the next keyword, so a spot or parking *destination* goes before `HS`: `TAXI K $8 HS $8` taxis to spot 8 and holds short of it; `TAXI A B HS 28R @A12` is rejected. |
| `TAXI A $7 @E2` | Taxi via A **through spot 7** to gate E2 — a `$spot` named before an `@gate` (or before another `$spot`) is a via the route must pass through, not a second destination. Only a trailing `$spot` is a destination (`TAXI T5 $5A`). A gate the route cannot reach from the via is refused by name: `Cannot reach parking 'E2' via 7B`; a spot the layout does not have refuses `Unknown spot 7X`. |
| `TAXI S T U @B12 NODEL` | Taxi via S, T, U to parking B12 (exempt from auto-delete) |
| `TAXI B K A T5A @D1` (SFO) | A ramp taxilane named last is driven, never swapped for its parallel sibling: the aircraft taxis down T5A, then cuts across the apron to D1 and rolls in on the stand's heading (see [Taxi to a stand or spot](#taxi-to-a-stand-or-spot) below). The readback is the clearance as issued — `Taxi via B K A T5A @D1`. |
| `TAXI G @SIG1` (OAK, from the 28R bar on G) | The gate's own short lead-in is implied: SIG1 hangs off D, which the clearance does not name, but the aircraft drives 635 ft of D and then only apron, so D is driven silently and the readback stays `Taxi via G @SIG1`. A lead-in longer than 1,000 ft needs its taxiway named. A lead-in is never implied across a runway holding position. |
| `TAXI T A @B2` (SFO) | A one-way ramp lane may be implied: the Terminal 1 south ramp is entered on M1 and left on M2 (M2 is one-way outbound), so the aircraft enters on M1 although the clearance does not name it. The readback names the lane (`Taxi via T A M1 @B2`) and the response notes `[M1 not in clearance]`. At most one lane is implied, and never across a runway holding position. Super-class aircraft use M1 both ways and never M2. |
| `TAXI A` (SFO, pushed off B2 onto M5) | When the first cleared taxiway is beyond a short hop from the aircraft, it taxis the ramp to it on its own (up to 4,000 ft over ramp taxilanes and apron, plus at most one implied one-way lane, never to a runway holding position): here out along M2 (a ramp taxilane) to A. A super, for which M2 is closed, leaves on M1 instead, with `[M1 not in clearance]`. |
| `TAXI D @NEW1` (OAK, from the E exit) | A clearance whose taxiways do not join up is taxied as far as it goes: E does not meet D (C joins them), so the aircraft holds short of C on E and the response notes `[Holding short of C: route to @NEW1 needs C, not in clearance]`. Continue with a `TAXI` that includes C (`TAXI C D @NEW1`); `RES` and `CROSS` are refused there. See [Incomplete clearances](#incomplete-clearances) below. |
| `RWY 28R TAXI F C HS 33` (OAK, from OLD1) | F and C never reach 28R; B does, off the east end of C. The aircraft taxis F and C (holding short of 33 on the way) and holds short of B: `[Holding short of B: route to RWY 28R needs B, not in clearance]`. |
| `TAXI M4 M1 A A1 RWY 1R` (from a gate or mid-lane) | When the **first** taxiway is a parallel ramp taxilane the ground map does not connect to the aircraft's own lane (SFO Terminal 1: M3 / M4 / M5 share one ramp with no painted connectors, and M4 only joins M1), the pilot cuts straight across the apron onto that lane and taxis the clearance as issued — from a gate whose alley opens onto M3, or while already rolling on M3. Only a lane with the same letter prefix (`M3` → `M4`, `M5`) within ~450 ft, with no runway and no other taxiway between, qualifies; a taxiway across the field or across a runway is still rejected with `Cannot taxi via …`. A gate-adjacent lane that is *not* such a sibling lane is omitted with the warning `unable via K — no ramp connection from the gate; taxiing via M3`. |
| `TAXI #42 #18 #95` | Taxi via exact node IDs (used by draw route; see ground view debug overlay). Consecutive adjacent nodes pin the route to those exact edges. Leading nodes the aircraft has already taxied past are dropped — a route drawn while the aircraft keeps moving starts from where it actually is, not where it was when you began drawing. |
| `TAXI A #42 B` | Mixed: walk taxiway A, A* to node 42, walk taxiway B |
| `TAXI >A B <C D` | Taxi via A, B, C, D with turn-direction hints: right onto A, left onto C (the `>`/`<` glyph biases which way the aircraft turns onto that taxiway) |
| `TAXI 28R G D` | Taxi **along** runway 28R, then taxiways G, D — a runway named as a path segment is taxied along its centerline (e.g. back-taxi). The aircraft taxis straight onto the cleared runway; a *different* runway the route crosses still holds short. Adding `HS` for the same runway (`TAXI F 33 D HS 33`) overrides the straight-on entry: the aircraft holds short at every 33 boundary on the route until each is cleared (`CROSS 33`), then proceeds onto/along it. |
| `TAXI 28R L` / `TAXI L` (aircraft at rest on a runway: holding in position, lined up, or held after a `LAHSO` stop) | The route starts where the aircraft stands, on the runway centreline, and runs along the runway to the turn-off; the bar of the runway it stands on is already crossed and is not read out as a crossing. The roll along that runway is left out of the readback unless the clearance names it (`TAXI E` reads "taxi via E"); at a runway crossing node, the runway stood on is the one along the aircraft's heading. A route whose first turn-off is behind the aircraft is a back-taxi: naming the runway first (`TAXI 28R L`) approves it, read back "back-taxi on runway 28R, taxi via L, hold short of runway 10R"; a bare `TAXI L` is answered "confirm back-taxi on runway two eight right to Lima?" and the aircraft keeps holding. A turn about on a runway is judged by the runway's half-width; a type that does not fit says "Unable, no room to turn around on runway 28R, request a route ahead". At the post-`LAHSO` hold a route that enters the `LAHSO` crossing runway is stored (see `CROSS` below). |
| `HOLD` / `HP` | Hold position — stop wherever on the ground. While the aircraft is taxiing into position after `LUAW`, it stops where it is instead of continuing onto the centerline; resume the line-up with `LUAW` or `CTO` (not `RES`). Rejected once the takeoff roll has begun — use `CTOC` to cancel the takeoff clearance. `HOLD` also ends a line-up or takeoff clearance released at the bar and not begun, and every `CTO`, `LUAW` and `RES` that still waits and was given before it, each with a warning (`Cancelled by the hold: WAIT 30 CTO 28R`); a clearance stored for an aircraft still taxiing stays, and `RES` goes on with it. A `LUAW` or `CTO` given after a `HOLD` ends the `HOLD`. In a solo room, after a `HOLD` has taken a clearance back, see "After a clearance is taken back" under [Tower Commands](#tower-commands). A stopped aircraft may reverse (turn 135° or more) on the spot only if its type's gear fits the taxiway; other types answer "unable, no room to turn around". A smaller turn is a corner every type takes, and an aircraft held after a pushback is never refused. If a re-clearance issued while the aircraft was still rolling resolves the long way around (with warnings), `HOLD` first and re-issue the `TAXI` — from a stop the direct about-face route resolves where the type can turn. To a `FOLLOWG` follower it breaks the follow off: a moving follower brakes to rest at its taxi brake rate (a piston or helicopter on a runway keeps the firmer 4.5 kt/s hold rate), then holds in position, and `RES` does not resume the follow (issue `FOLLOWG` or `TAXI`); inside the holding-position markings of a runway its follow is cleared across, it holds on that crossing, and a later `RES` finishes the crossing (braking to rest, then holding in position): it clears the crossed runway as far as it can, its tail 10 ft past the far bar, but its nose never passes another runway's hold bar, so a type too long for the space between two runways rests with its nose short of the next bar and its tail still on the first runway. It then counts as held short of the next runway only while its nose is short of that bar line, and with its tail still inside the crossed runway the pilot reports not clear of it ("holding short of runway 1R at F, not clear of runway 1L", or "Holding position, not clear of runway 1L") to a Ground or Tower solo student; at a bar with the follow armed, or mid-crossing with a follow behind, it drops the armed follow and keeps the hold or crossing, which ends at rest, tail clear, then holds in position. Held at a runway bar, the newest instruction counts: a `CROSS` of that runway given after the `HOLD` ends it and the aircraft crosses at once; a `CROSS` still waiting when the `HOLD` is given (`WAIT 30 CROSS 1L`, a condition, the pilot's reaction delay) clears the crossing as it comes due but leaves the `HOLD`, and `RES` starts the crossing ([details](#hold-at-a-runway-bar)). |
| `RES` / `RESUME` | Resume taxi after HOLD or release a runway hold-short (explicit or crossing). Also resumes an aircraft that is not held but was stopped or pinned to a crawl (5 kt or less) by the ground conflict detector — `Resume taxi — breaking ground conflict`, the same 15 s as `BREAK`; an aircraft the detector is only holding to a trail speed behind moving traffic is not stalled. To a **rolling** aircraft (not held, not stalled) with an active route, a bare `RES` **pre-clears** the next uncleared taxiway or spot hold-short ahead — `Continue taxi (past B)` / `Continue taxi (past spot 17)` — so it taxis through without stopping; later hold-shorts stay armed. If that next hold-short is a runway one (crossing or `HS 28R`) it is refused `Next hold short is runway 28R/10L; use CROSS` and stays armed, as is a taxiway-class bar standing at a runway hold-short node; if it is the departure runway's, the refusal is `Next hold short is departure runway 28R/10L; issue CTO or LUAW`; with no uncleared hold-short ahead, `No upcoming hold short to clear`; with no route, `Aircraft is not held`. An aircraft following another (`FOLLOWG`) is judged on the route it drives, which has no hold-short of the leader's, so it answers `No upcoming hold short to clear` (or `Aircraft is not held` while it waits for its lead); a bare `RES` short of a controller `HS` on the follow answers `Hold short of {target} stays until the aircraft holds there; RES then releases it`, and `RES` at the hold releases it. `RES` at a runway hold-short the aircraft is already holding at releases it, unless an `HS` of that runway was given there. Does not apply at the destination runway hold, or to an aircraft held while lining up — use CTO or LUAW. The one exception at the destination runway hold is a solo room [after a clearance is taken back](#tower-commands). Refused at the end of an incomplete clearance (`holding short of C where the route issued ends — issue a TAXI that includes C`). Refused `unable, request taxi instructions` only to an aircraft holding in the position a `HOLD` that broke off a `FOLLOWG` follow ended in, with nothing after it, or held short at a non-departure hold short whose only successor is that hold: issue a new `TAXI` or `FOLLOWG` (the menus offer no Resume taxi there). At a departure-runway bar the hold short's own refusal stands (`issue CTO or LUAW`); a follower stopped because its lead is gone is not a break-off, so `RES` gives `Resume taxi` while it is held and `Aircraft is not held` otherwise. Under a `HOLD` at a runway bar cleared before, `RES` starts the crossing, also at a route's end or a departure bar, and the pilot names the runway: "resume taxi, cross runway 1L". After an `HS` of the runway the aircraft is held at, `RES` does not release it ([details](#hold-at-a-runway-bar)). |
| `RES CROSS 28R 28L` | Resume taxi AND pre-clear listed crossings on the rest of the route (unordered set). Hold-shorts for any runway NOT in the list still stop the aircraft until a fresh CROSS. Fails the whole command if a listed runway has no matching upcoming crossing, or if it appears only as the destination runway. An aircraft whose follow a `HOLD` ended, held at or crossing one runway, is refused any other: `unable, request taxi instructions`, nothing changed. |
| `RES HS 20` / `RES HS B` | Resume taxi AND add a hold-short further on the route. Runway targets re-arm the route's entry-side hold-short for that runway, revoking whatever cleared it (AutoCross, an earlier `CROSS`); taxiway targets add a new hold-short at the first matching intersection. Fails the whole command — applying none of the targets — if any target doesn't appear on the upcoming route, or if the aircraft has already entered a named runway. |
| `RES CROSS 28R 28L HS 20` | Combine both modifiers in one command. CROSS and HS are independent and can appear in either order. |
| `CROSS` | Bare — clear the next uncleared hold-short on the route (first in route order), runway or taxiway, whether the aircraft is already holding short or still taxiing toward it. Clears exactly one hold-short; the aircraft still stops at any subsequent ones. Rolling toward the bar a route starts on, it clears that bar and the far bar of the same runway as one crossing. Stopped by a `HOLD` in a crossing already begun, it is for that crossing and ends the `HOLD`, never for the next bar. There, and at a runway bar with no route ahead, the pilot names the runway: "cross runway 1L". |
| `CROSS 28R` (held short of taxiway J) | At a **taxiway** hold short whose route never reaches 28R: the aircraft taxis on along J across 28R and holds past the far-side bar. Readback "cross runway 28R at J". If J reaches another runway first the pilot says "unable, need to cross runway {x}, holding short of J"; if J does not cross 28R the controller is told `CROSS 28R: taxiway J does not cross runway 28R`. Neither changes anything. |
| `CROSS 19R` / bare `CROSS` (an arrival on the rollout, during the runway exit, or after it with no taxi route) | For an arrival that has no taxi route. **During the exit**, when the exit's planned crossing is that runway (with an `HS {runway}` set, any runway on the exit's path up to and including the held one), it is accepted and read back "cross runway 19R at H": the aircraft pulls up and crosses without stopping at the near bar, and holds past the far bar. With the auto pull-up setting off, a pre-cleared crossing still pulls up (to that runway only) and hands off at speed. **On the rollout** before an exit is chosen it biases the exit toward that runway's side (same runway number, L/C/R order; an exit already instructed wins, and an `HS` already given is kept) and is read back "cross runway 19R"; after `EL`/`ER`/`EXIT {twy}, HS {rwy}` a `CROSS` of the held runway is accepted when that exit crosses it, parallel or not; a later rollout `TAXI` drops it and the side it chose. **After the exit with no route**, onto a taxiway or a runway, `CROSS 19R` is accepted when the first runway hold bar ahead along it is 19R's, at any distance: the aircraft taxis to the bar, crosses and holds past the far bar, read back "cross runway 19R at M" (on a runway, "cross runway 28L at runway 1L"). A bare `CROSS` crosses the runway whose bar is first ahead. The crossing arms the taxi-in call when the tail was still inside the landing runway. Refused: `CROSS 19R: exit {twy} does not lead to runway 19R`, `CROSS 19R: not holding short of runway 19R`, `CROSS 19R: no exit ahead leads to runway 19R`, `CROSS 19R: taxiway {twy} does not cross runway 19R` (after the exit, a first bar ahead that is another runway's, or none, draws "not holding short" when the taxiway has a bar of 19R, else "does not cross"); the landing runway and a `LAHSO` runway keep their own answers. A pre-cleared crossing the exit does not lead to is dropped with the warning `CROSS 19R dropped: exit {twy} does not lead to runway 19R`. |
| `CROSS 28R; CTO 28L` / `CROSS 28R, CTO 28L` (7110.65 3-9-10.e) | Cross, then take off, in one transmission (`LUAW 28L` likewise). 7110.65 allows it where an aircraft cannot cross and hold short before the departure runway. At a **taxiway** hold short the crossing is carried into the clearance's own taxi along J, so the aircraft crosses 28R on its way to 28L; a crossing that taxi cannot make is refused for the whole transmission (nothing applies). At a **runway-crossing** hold the one-block `,` form behaves as the `;` form: it crosses, then departs. With no runway named on the clearance or no route to carry the crossing, the controller is told `CROSS 28R: no departure route to carry the crossing`. The crossed runway in an "unable" line is spoken by its end parallel to the aircraft's runway when none is active. |
| `CROSS` / `CROSS 1L` / `CROSS 19R` / `CROSS 1L 19R` (held on the runway after a `LAHSO 1L` stop) | Releases the post-LAHSO hold: the pilot reads back "cross runway 1L", the LAHSO limit is voided and the aircraft takes its runway exit (a stored exit if one was given). A `TAXI` given at the hold whose route enters runway 1L is stored, not flown: the pilot reads it back with its hold short ("taxi via E, hold short of runway 1L"; a `TAXIAUTO`: "taxi to gate B2, holding short of runway 1L") and keeps holding, and the `CROSS` releases the hold and starts the stored route from where the aircraft stands (`CROSS EXP` expedited), clearing with it the holding position for 1L on the runway the aircraft stands on. A later `EXIT` naming a taxiway, or a `TAXI`, replaces the stored route; `TAXI … CROSS 1L`, a `CROSS` in the same line as the `TAXI` and a route that never enters 1L run at once; a `CROSS` given before the `TAXI` lapses with it, so that `TAXI` is stored until another `CROSS`. A `TAXI` stored on the landing rollout that reaches the hold is kept: after the `CROSS` the aircraft takes the first exit ahead from which the stored route joins; a route no exit ahead joins (SFO `TAXI V`) is dropped. Every runway named must be the held one (either end). `CROSS EXP` releases the hold and expedites the exit, read back with "without delay" once. A `CROSS` with hold-short targets (`CROSS HS B`, `CROSS 1L HS B`) answers "Unable, holding short of runway 1L; say crossing clearance without hold-short instructions"; one naming any other runway answers "Unable, holding short of runway 1L". The hold-short refusal is judged first, then the runway refusal, then the release; the hold stands on either refusal, and only the runway refusal has the pilot say unable. `EXIT`/`EL`/`ER` naming a taxiway, or a side alone, while held answers "Exit D, holding short of runway 1L (stored until cleared to cross)", the pilot reads back the exit with "holding short of runway 1L", and the aircraft keeps holding until the `CROSS`. `EXIT 1L` (the held runway) instead ends the hold and turns onto it (see *Exit onto another runway*). |
| `CROSS 28L` | Cross runway 28L (clears hold-short). Also crosses a runway that was the **destination** of the previous taxi (e.g. `TAXI B 28L` then `CROSS 28L`), whether the aircraft is holding short there or still taxiing toward it — it taxis across and holds in position once its tail is 10 ft past the far hold line (it keeps rolling straight ahead along the taxiway beyond the bar to get there). (Use `CTO`/`LUAW` instead to depart from it.) A later `TAXI` drops a `CROSS` not given with it. A `CROSS` that releases a hold (and a `RES` across an armed hold) on an aircraft with no ground layout is refused `No ground layout available` and leaves the route untouched. Held at the bar of 28L, or stopped in its crossing, by a `HOLD` given before, the aircraft crosses at once: the `CROSS` ends the `HOLD`, never a `GIVEWAY`. A `CROSS` of another runway leaves the `HOLD`. |
| `CROSS 28R 28L` | Clear/pre-clear **multiple** runway crossings in one command — for taxi routes that cross closely-spaced parallels (e.g. B across 28R/10L then 28L/10R at OAK). Satisfies the crossing the aircraft is holding short of and pre-clears the rest so it flows through without stopping. Strict and atomic like `RES CROSS`: every listed runway must be an upcoming crossing on the route and none may be the destination runway (use `CTO`/`LUAW` for that) — otherwise the whole command is rejected and nothing is applied. The destination-runway far-side crossing only works with the single-runway form. To a `FOLLOWG` follower a `CROSS` also ends an `HS` of each runway it names, for good: no later `FOLLOWG` brings it back. The runways are read against the route it drives (its follow route, then the leader's path ahead): a runway on it is pre-cleared, so the follower does not stop at that runway's bars until it has crossed it, and a runway off it (other than the one it holds short of) refuses the whole command with "unable, runway 28L is not on our route, request taxi instructions", leaving the follower held and following. At a held bar it crosses along its own route past the bar. Waiting at the bar of 1L for its leader with the crossing not begun, `CROSS 1R` or `CROSS 1R HS 1L` adds 1R to the follow the same way. Once a `HOLD` has ended the follow there is no route to read: a runway other than the one held at or being crossed refuses the whole command, its `HS` included, with `unable, request taxi instructions`. |
| `CROSS 28R HS 20` | Cross runway 28R and add a hold-short further on the route in one command. Runways before `HS` are crossings; targets after `HS` are hold-shorts (taxiway or runway) — the same grammar as `RES … CROSS … HS …`, applied through the shared crossing/hold-short engine. A refused command changes nothing: no runway is left pre-cleared and no hold-short added or re-armed. |
| `CROSS B` | Cross taxiway B (clears hold-short) |
| `CROSS 28L 28R EXP` / `CROSS EXP` | Cross **without delay**, `EXP` written last: bare `CROSS EXP` expedites the next hold-short's crossing, and `CROSS 28L 28R EXP` every listed runway. The expedite belongs to each crossing (each hold-short point the command releases or pre-clears carries it); it raises the speed cap ×1.3 and the acceleration to 1.5 kt/s (1.0 for a helicopter; no increase for a Super or Heavy). Issued to a rolling aircraft it expedites from issuance — the approach to the bar and the gap between the listed runways — and ends once the aircraft is clear of the last listed runway; issued mid-crossing it takes effect at once. A plain `CROSS` cancels the expedite on the crossings it names, including one under way. The pilot reads back `cross runway 28R without delay` (a bare `CROSS EXP` reads back as a bare `CROSS`). `CROSS HS {target} EXP` with no runway is refused: `CROSS EXP needs a runway to cross: CROSS <runway> [HS <target>] EXP, or bare CROSS EXP for the next hold short`. Anything that ends a route expedite (above) also clears every crossing expedite. |
| `TAXI G CROSS 28R` | Taxi via G, cross 28R, and hold just past it. With no taxiway named past the crossing, the crossed runway sets the direction — the aircraft heads toward and across it (even when G also crosses another runway behind), then holds clear on the far side. |
| `TAXI T6A A F CROSS 1L 1R RWY 28L` | Pre-clear **several** crossings inside one taxi clearance. `CROSS` keeps consuming runways until `HS` or `RWY`, so the aircraft taxis the whole route to 28L without stopping at 1L or 1R. Unlike the anchor form above, the destination runway sets the direction and `CROSS` is purely pre-clearance. |
| `TAXI B W 30; CROSS 28R` | A `CROSS` chained behind a `TAXI` is the inline `TAXI B W 30 CROSS 28R`: the crossing is cleared as the route is built, the aircraft does not stop at the bar, no `CROSS` is queued, and the pilot reads it once in the route. Several chained `CROSS` blocks fold in order, so all are cleared at once (to cross them one at a time, send the next `CROSS` after the first crossing). It stays a queued `CROSS` when it has a condition, an `HS`, `EXP` or another command beside it, names a taxiway or the `TAXI`'s own destination runway, or the `TAXI` has an `HS` or a `CROSS` beside it (`TAXI D J HS J; CROSS 28R`: hold short of J, then cross). A runway off the route warns and the taxi goes ahead. A later `CTO`/`LUAW` in the line still carries the crossing. With no destination, `TAXI D; CROSS 28L` routes past 28L. A `CROSS` given in an earlier transmission does not carry into a new `TAXI`. |
| `CROSS; HOLD` | Bare CROSS plus chained HOLD: cross the runway and halt once its tail is 10 ft past the far-side hold bars (HOLD fires only when CrossingRunwayPhase completes). To a moving `FOLLOWG` follower, `CROSS 1L 1R; HOLD` runs the `HOLD` once the follower is done with every runway named, in any order (its tail and wingtips past each runway's far bars). |
| `CROSS 19R; DEL` | Cross the runway, then delete the aircraft once it is clear of the far side — the one-command way to clear an arrival off the scope after a parallel crossing, with no taxi route to invent. Works both while the aircraft is holding short and as a pre-clear while it is still taxiing toward the crossing; either way the delete waits for the crossing to finish. The datablock shows the trailing `*` while it is armed, and `NODEL` cancels it. |
| `CLRWY` / `CLEARRWY` | Pull an aircraft holding short of a taxiway with its tail over a runway forward until it is just clear of the runway (½ a length past the bars), then hold. Only valid in that tail-over-runway hold — it arises when a hold-short of a taxiway sits closer than the aircraft's own length past a runway it just crossed (e.g. `TAXI G B HS B` across 01L/19R at SFO). Resolves the "runway not clear" warning. When the pull-forward would put the nose past another runway's holding position marking (a short crossover), it stops with the nose short of that marking instead and reports `holding short of runway 28L at K, not clear of runway 28R` (or `Holding position, not clear of runway 28R` when the nose is already past it); the aircraft stays an occupant of the runway it is still on. |
| `HS B` | Hold short at the next intersection with taxiway B. Issued to a rolling aircraft, `HS` brakes for the line on the segment it is on; if the aircraft is already inside the stop it can fly at its firm braking rate the response is `Unable to hold short of B, stopping` (pilot: "unable to hold short of bravo, stopping") and it stops as short of the intersection as it can. For a taxiway the aircraft can still stop short of before it enters that taxiway's wingtip clearance, the answer is the plain readback and it brakes firmly to the stop it can make, which may lie past the usual set-back point. Once stopped past the point after "unable", the pilot says "holding position on bravo"; stopped past it with no "unable" call made, "unable to hold short of alpha, holding position on charlie". To a `FOLLOWG` follower `HS` is a limit on the follow, never a cancel: a taxiway or spot target on its follow route or assigned route stops it there (`Holding Short`, the follow armed behind it, kept by the follow so a re-plan arms it again) and `RES` releases it with the follow resuming and no new `FOLLOWG`; a target on neither route is refused `No match for HS {target} in follow route or taxi route`. A taxiway or spot `HS` to an aircraft held short with a follow armed behind is kept by that follow. A runway target takes that runway out of the follower's crossing clearance (also inside `CROSS 28L HS 28R` and `RES HS 28R`), so a new `CROSS` or `RES CROSS` is needed, also under an auto-cross mode that covers the runway (held at that runway's bar with a crossing not begun, also under a `HOLD`, the crossing is taken back and it stays held; once the crossing has begun it is refused, a `HOLD` standing or not); an `HS 28R` of the taxi route or of the landing's exit goes along with a `FOLLOWG`; the hold short stands through a `HOLD`, a `GIVEWAY`, a leader that is gone and another `FOLLOWG` of the same leader, until a `CROSS` or `RES` names that runway, or a new `TAXI`, `TAXIAUTO` or `RTAXI`, a push, parking, a `LUAW` or `CTO` as it is applied, the takeoff or a `FOLLOWG` of another aircraft ends it; it is taken for any runway of the airport, whether or not the way ahead meets it yet, also inside `RES` and `CROSS`, and refused as having no match only for a runway the airport does not have; inside braking distance the answer is `Unable to hold short of runway {rwy}, stopping`, and past that runway's hold line it is refused `Already entered RWY {rwy}; use HOLD or issue a new TAXI`. |
| `HS C@J` | Hold short of C **at its crossing with taxiway J** (the located form, `target@taxiway`). Binds the target's crossing on the named location taxiway instead of the first crossing in route order — for routes that meet the target more than once. The target may be a taxiway (`C@J`) or a runway (`28R@J`); the location is always a taxiway. Accepted everywhere a hold-short target is: standalone `HS`, `TAXI … HS …`, `RES … HS …`, `CROSS … HS …`. |
| `HS $17` | Hold short of **taxi spot 17** — the `$spot` sigil names a spot node on the route (spots are the ramp/movement-area boundary points shown on the ground map). The aircraft stops with its nose at the spot mark (like a runway holding position — a spot is a painted point, so there is no crossing pavement to clear); released by `RES`, bare `CROSS`, or `CROSS $17`. A spot has no located (`@`) form. Accepted everywhere a hold-short target is; a route that never reaches the spot warns `HS $17 not applied`. |
| `HS 28L` | Hold short of runway 28L, at the entry side of the next crossing. The hold-short is the most recent instruction, so it takes back every clearance across 28L: AutoCross, an earlier `CROSS 28L` or the implicit first-crossing clearance on the taxi route; a release at the bar the aircraft has not yet left (a `CROSS` at its departure bar included), where it holds on; a crossing given on the rollout or in the exit; and one given for later behind `WAIT`, `WAITD`, `BEHIND`, `AT …` or another condition, or queued in a chain. The pending instruction is rewritten and keeps the rest (`TAXI E RWY 19R CROSS 28L` becomes `TAXI E RWY 19R, HS 28L`, a `CROSS` keeps its other runways), and a pending `TAXI`, `TAXIAUTO`, `RTAXI` or `RES` that names no crossing of 28L gets the `HS` behind it too, since from the runway's bar it would lead across. A bare `CROSS` behind a pending taxi counts as a crossing of 28L; behind a `RES`, which keeps the route, it is for the next bar of that route and stays when that is another runway's, with the `HS` behind it (`RES, CROSS` becomes `RES, CROSS, HS 28L`). Any other bare `CROSS` given for later is cancelled by every runway `HS`, `HS 28L@E` included, whatever bar is next now, since nobody knows which will be next when its time comes; so is one behind a `RES` while a `TAXI`, `TAXIAUTO` or `RTAXI` of another transmission waits. The terminal warns `Cancelled whole by the hold short: CROSS`, so give it again if it was for another runway. An `HS` of a runway the aircraft has entered, or one not on its way, is refused although it cancels such a `CROSS`, unless a pending taxi gets the `HS`. A bare `CROSS` is for the departure runway too where that bar is ahead, since it would take the aircraft across. Where the route the pending taxi then has meets no bar its `HS` names, typed with it or added to it, the taxi goes and the terminal warns `HS 28L not applied: not on the route`, at the first instruction that finds no such bar and once for each `HS` given. Where the pending instruction cannot be rewritten, the commands that clear the runway are cancelled whole, the taxi they belong to with them, with a warning that names each. A command still in the pilot's reaction delay is not touched, a line-up or takeoff clearance excepted. `HS 28L@E` takes back only the clearances at E: a pending taxi keeps its `CROSS 28L`, which may be for another taxiway, and gets `HS 28L@E` behind it; so does a `CROSS 28L` or `RES CROSS 28L` of another transmission, given before the taxi or after it, while both wait. Rejected once the aircraft has entered 28L (use `HOLD`, or issue a new `TAXI`). `HS` of the departure runway also ends a line-up or takeoff clearance for it whose line-up has not begun (stored for the taxi, released at the bar, or still waiting), with a warning (`Cancelled by the hold short: CTO 28L`); in a compound only the clearance and what depends on it go. A `CTO` or `LUAW` still queued with a `CROSS 28L` from its own transmission (`CROSS 28L; CTO 28R`, held short of a taxiway) loses that crossing and stays queued, with `Cancelled whole by the hold short: CROSS 28L`; when it comes due the pilot answers "unable, need to cross runway 28L". When the aircraft can no longer stop for the bar, the answer is `Unable to hold short of runway 28L, stopping`. With no such clearance and no `CROSS` there, `HS` of the departure runway changes nothing, since the aircraft already holds short of it. An `HS` of the runway whose bar the route starts on is read back ("hold short of runway 28L"). On the landing rollout or runway exit it also takes a runway the exit path crosses (see *Holding short after the exit*). |
| `RWY 30` | Assign runway 30 (override runway assignment without taxi) |
| `FOLLOWG SWA123` | Follow another aircraft on the ground. Works from parking (the aircraft starts up and falls in behind — no `TAXI` needed first), mid-taxi, or from any holding state (in position, after pushback, after a runway exit, holding short at a taxiway or spot bar). The follower taxis the taxiways, never cutting across the field: it plans a route onto the leader's taxi path (the taxiways the leader has just driven, the one it is on and the rest of its route), gives way where it joins until the leader has passed, then follows the leader's own taxiways, stopping nose to tail behind it (about 100 ft behind a small or prop leader, 150 ft behind a large jet, 250 ft behind a heavy, plus 100 ft for a small follower behind a jet). The assigned taxi route is left in place but not driven. It stops at every runway hold-short on its own follow route that it has no crossing for and the auto-cross mode does not cover (not at another runway's bar beside the route), never at a taxiway hold-short the leader was given, only at one the controller gives the follower with `HS` (see `HS B`). A runway it was told to hold short of, by an `HS` on its taxi route, its exit or an earlier follow, stays one to hold short of: a second `FOLLOWG` behind the same leader keeps it. A `FOLLOWG` behind another ends each one given while it followed the earlier leader and names it (`Follow UAL2, hold short of runway 1R ended`); one given while it followed nobody goes along. If the leader is deleted or departs, the follower drives clear past the hold line of any runway it is on, brakes to a stop and holds in position. Behind a leader holding at a runway's departure bar, a follower with no departure runway of its own that departs this airport holds at that bar as a departure hold, not a crossing, and once the leader rolls it taxis on to the bar. Holding short of a runway it is armed, not refused: the aircraft stays held (reading back "follow the traffic, hold short of runway 1R") until `CROSS`, or until the auto-cross mode covers the runway, then crosses and follows — `FOLLOWG SWA123; CROSS 1R` works as one transmission, and `CROSS 1L 1R` takes it across both. `RES` does not release an armed hold (issue `CROSS`). At a bar a `CROSS` has already released, where a `HOLD` keeps it, nothing is armed: `FOLLOWG` answers with no hold short, ends the `HOLD` and keeps the crossing clearance, so the aircraft crosses as its leader gets ahead. At the departure-runway bar before the route is finished it is refused (issue `LUAW` or `CTO`). The leader must exist and be on the ground. The aircraft must also be able to join the leader's taxi path: when no taxi route reaches that path the response is `unable, no taxi route to SWA123's route`, and when the aircraft already stands on the leader's route ahead of it, `unable, ahead of SWA123 on its route — issue HOLD, GIVEWAY or TAXI first` (the same check applies when the follow is armed at a runway hold-short). A leader still pushing back or parked, or not yet on a taxiway, has no path to check, so the follow is accepted and the aircraft holds in position until the leader taxis. Combine with a give-way condition (`BEHIND SWA123 FOLLOWG SWA123`) to wait until the leader passes before pulling out. |
| `GIVEWAY SWA123` | Give way to (yield to) SWA123 on the current taxi route until it passes; when SWA123 is merging onto that route ahead, the aircraft falls in behind it once SWA123 is on the taxiway into the merge and nearer it. As a condition prefix (`GIVEWAY SWA123 TAXI …`) it instead waits for SWA123 before running the command (see [Conditional Blocks](#conditional-blocks)). Can be appended to a taxi clearance: `TAXI A A1 1R GIVEWAY KLM605`. Where either aircraft has no route it does not release by geometry or timeout: it lasts until SWA123 is gone or airborne, `RES`, a new `TAXI`, or both routes exist and SWA123 has passed the meeting point; once SWA123 has stood still for 30 s the pilot says once "holding for SWA123, it appears stopped, request instructions" and keeps holding. On the landing rollout or runway exit it is accepted once a `TAXI` stored a route; it then stays pending, never slowing or stopping the aircraft on its landing runway, and applies once the aircraft is taxiing. |
| `TAXIALL 30` | Taxi every aircraft at parking to runway 30 (or `@parking` / `$spot`), each auto-routed from where it stands as `TAXIAUTO` would (`TAXIALL @GATE` sends each to the stand in its own flight-plan remarks); the response counts the aircraft that taxied and the ones that refused (global command, no callsign needed) |
| `BREAK` | Ignore ground conflicts for 15 seconds. Also starts a push that waits on its stand for an aircraft in its path now, for 15 s |

Every `PUSH` form, `PUSHM` and `PUSHP` is a **tug move**: a chain of pushes (tail-first) and pulls (nose-first) that the tug steers on the type's turn radius, turning only while rolling — never pivoting a stopped aircraft, never sliding sideways — and reversing only at explicit stop-and-reverse points, where it pauses about 5 s. Off a stand the first move is always a short straight push.

The tug runs at 5 kt, through turns as well as straights (the main gear moves slower than the tug through a turn — about 3.5 kt for a 737 on its normal turn radius); the last 30 ft of the creep onto a spot mark is at 3 kt.

The move is planned before it starts, and the plan is checked along the path the aircraft will actually fly: a move whose footprint would reach a **runway** or cross a **runway holding position**, or whose fuselage would cross a **taxiway it was not sent to**, is refused naming the leg and the pavement (`Unable, the move to spot 6A would put the aircraft on taxiway A`).

The taxiway straight behind the stand is exempt — the push clearance covers pushing onto it and pulling back off.

`PUSH` and `PUSHF` can also tow an aircraft stopped at a hold bar back off it; a push that would move it deeper toward the runway is refused.

A tug move is also refused when the aircraft already stands with its outline against a parked neighbour's (`Unable, SWA1 is up against SWA2 — their outlines overlap; reposition one of them before towing`).

A bare `PUSH` is a **straight-back push**: the tug reverses the aircraft onto the pavement behind it and the nose keeps the stand heading. That is deliberate — the alignment is part of the instruction, and it is the RPO's to give.

A bare `PUSH <taxiway>` pushes straight back onto a taxiway that lies **across** the push, and S-curves onto the centreline of one that runs **alongside** it (the split is 45° between the push line and the taxiway). Failing both, it pushes straight back to a taxiway's filleted end when the stand's own lead-in turns onto it there.

Use `PUSH <taxiway> <toward-taxiway>` (`PUSH Y A1`: onto Y, lined up along whichever direction of Y leads toward A1), `PUSH <taxiway> FACE <dir>` / `TAIL <dir>`, or `PUSH $spot` (nose-out by default) when the aircraft should end up pointed for its taxi. Pushback orientation accepts the eight compass points: `N`, `NE`, `E`, `SE`, `S`, `SW`, `W`, `NW`.

Use `FACE C` (or shorthand `>C`) to specify the nose direction, or `TAIL C` (`<C`) to specify the tail direction. When pushed onto a taxiway, the cardinal acts as a hint — the aircraft lines up along whichever of the taxiway's two directions is closest. For a spot the cardinal is the absolute facing; a gate takes none.

A `PUSH @gate` reaches the stand's line **directly**, pushed or pulled onto it from whichever side needs the fewest reversals (then the shortest path), like the tug working along the ramp lead line — it does not taxi there along the taxiway graph and never routes through a movement-area taxiway to reach the gate. It parks on the stand's own heading; `PUSH @gate FACE …` is refused.

A `PUSH $spot` lines the aircraft up straight on the marking the way a tug positions it onto a stand: it pushes *past* the spot to a staging point behind it, pauses, then creeps **forward** onto the mark so the **nosewheel** sits on it (the fuselage doesn't jut a half-length past the mark toward the adjacent taxiway).

Off a gate the preferred shape is **straight, then onto the lane**: the tug pushes straight back along the gate's lead-in line, pivots onto the spot's lane, then pulls forward onto the mark. With no facing given it ends **nose-out**, facing the parent taxiway ready to taxi — add `FACE <dir>` / `TAIL <dir>` to override. Like `@gate` it never routes onto a movement-area taxiway to get there.

**Alley pushes keep clear of the taxiways.** A push to a `$spot`, `@gate` or `#node` (and every `PUSHM`) keeps the whole aircraft — nose, tail and wingtips — outside the object-free area of every movement-area taxiway it passes, with a 5 ft margin: the zone either side of a taxiway's centreline that traffic taxiing on it must find clear (AC 150/5300-13B Table 4-1: 44.5 / 62 / 85.5 / 121.5 / 142.5 / 167.5 ft for groups I–VI).

The design group of each taxiway is estimated from the airport's widest runway and the spacing to the nearest parallel taxiway — SFO's taxiway A is group IV, so an alley push stays 126.5 ft from A's centreline. The taxiways the command names, the taxiway straight behind the gate, and one the aircraft already reaches into where it starts are not protected.

When no path stays clear the push is still flown, on the path that reaches in least, and the readback says so: `(right wing will foul taxiway A, coordinate with ground)`. A `PUSH <taxiway>`, a bare `PUSH` and `PUSH FACE` are not held to this.

A push past an aircraft parked at its own stand is planned round it, keeping 25 ft: the usual path, a longer straight back, the same stop reached with a pull forward, or another stop on the taxiway, at most 1,000 ft longer than the usual push. A bare `PUSH` prefers an end from which the first turn onto the taxilane clears every parked neighbour, with a longer straight back (up to 100 ft more); when none does, the readback adds `(taxi out blocked by UAL462 at D3)` in place of a holds-short or passes-close note for that aircraft. Where no path keeps 25 ft it may pass as close as 10 ft, and the RPO readback adds `(passes close to UAL300 at F10)`; with none at 10 ft it is refused, naming the aircraft (`Unable, … would swing into UAL300 at F10`).

A stop moved to clear the aircraft that leaves the nose 45° or more off the usual push's adds `(ends facing north, not south, to clear UAL300 at F10)`.

A push (a bare `PUSH`, `PUSH <taxiway>`, `PUSH FACE`/`TAIL`, or a push to a taxiway, spot or gate, or `PUSHM`; not `PUSHF`/`PUSHMF`) past an aircraft that is held or holding after its own push is accepted: the tug stops short of it until it moves, and the RPO readback adds `(holds short of SKW3398)` once per such aircraft. The pilot's readback is unchanged.

**What the readback says.** Each form reads back what the tug will do, and the pilot says the same sentence (without the parenthesised notes):

| Command | Readback |
|---|---|
| `PUSH` | `Push straight back (nose west)` — the end nose on the 8-point compass, RPO-only |
| `PUSH FACE E` / `PUSH TAIL W` | `Push back, face east` / `Push back, tail west` — a `TAIL` is never turned into a face |
| `PUSH A` | `Push straight back to taxiway A` when A runs across the push or the push lands on its filleted end; `Push onto A, nose along A` when it runs alongside |
| `PUSH A FACE E` / `PUSH A TAIL W` / `PUSH TE T` | `Push onto A, face east` / `Push onto A, tail west` / `Push onto TE, face taxiway T` |
| `PUSH #1926` | `Push to node 1926, hold` (`…, face east, hold` with a facing); a gate's node reads `Push to gate 4A, park`, a spot's node as `PUSH $spot` |
| `PUSH @4A` | `Push to gate 4A, park on the stand` (`helipad` for a helipad) |
| `PUSH $7A` | `Push to spot 7A (nose out toward A)` — the note names the taxiway the spot's lane joins and is dropped when a facing is given (`Push to spot 7A, tail west`) |
| `PUSHM $6A $6B` | `Push to spot 6B via spot 6A`; more points are listed in order (`via spot 6A and spot 6`, `via spot 6A, spot 6 and spot 5A`); a final facing appends `, face east`. `/PUSH` and `/PULL` are not read back on a `PUSHM` |
| `PUSH $7A/PULL` | `Pull forward to spot 7A` |
| `PUSH ~37.61523/-122.38604/045` | `Push to the marked point, face northeast` (`marked point 1`, `2`… when a `PUSHM` has several) |
| mid-push `FACE`/`TAIL` | `Push amended, tail west` |

A `PUSH` queued behind a `WAIT`, a condition or an earlier block is read back when issued, before the tug plans it, so the plan-dependent parts are left out: a bare `PUSH` reads `Push straight back` and `PUSH A` reads `Push to taxiway A`.

**RPO notes on a push readback.** A `PUSH`, `PUSHF`, a mid-push `FACE`/`TAIL` amendment, a `PUSHM` or a `PUSHMF` can carry notes in parentheses at the end of its readback. They appear on the RPO terminal only; the pilot never says them.

| Note | Meaning |
|------|---------|
| `(<part> will foul taxiway <X>, coordinate with ground)` | No path to the spot, gate or node keeps the aircraft outside X's object-free area; the push flies the one that reaches in least, and `<part>` (nose, tail, left wing, right wing) is what reaches in deepest. |
| `(forced: tow enters taxiway <X>, coordinate with ground)` / `(forced: tow runs past taxiway <X>, …)` | A `PUSHF` onto pavement a plain push refuses. |
| `(forced: <part> fouls taxiway <X>, coordinate with ground)` | A `PUSHF` whose path reaches into X's object-free area. |
| `(forced: passes <n> ft from <callsign>)` / `(forced: overlaps <callsign>)` | A `PUSHF` closer to a parked aircraft than a plain push allows; the figure is between modelled outlines, not skin to skin. |
| `(forced: nose swings <n>°, lane needs <m>°)` | A `PUSHF` onto a spot's lane swinging wider than a plain push allows. |
| `(forced: will not stop for parked aircraft)` | A `PUSHF` with parked aircraft nearby: the conflict detector won't stop it for them. |
| `(taxiway <X> is <n> ft away; long push)` | `PUSH <X> …` tows more than 500 ft across the ramp before the aircraft is lined up on X — accepted, but check the taxiway name. |
| `(<facing> is <n> ft away; facing only)` | The facing taxiway's junction with X is more than 1,500 ft from where the push ends, so it only chose which way the nose points along X; the push ends at the exit. |

A spot is not a stand, so a completed `PUSH $spot` leaves the aircraft **holding after pushback** rather than at parking: the aircraft list reads "holding position", the aircraft no longer names the gate it was pushed off, and a further `PUSH` or `PUSHM` is accepted from there without a `TAXI` in between. `PUSH @<gate>` parks it, as a push onto a stand should.

`PUSHM <target> <target> …` chains two or more targets into one tug move (`PUSHM $6A $6B`, `PUSHM @D5 #503 $5A FACE E`): the same `$spot` / `@gate` / `#node` tokens `WARPG` takes, and an optional final `FACE`/`TAIL` for the last target (not a gate). A single target is plain `PUSH`, except under tow (below). With no target it is refused. Every point before the last is a waypoint for the tug.

The aircraft passes within half its wingspan of it and keeps moving, so `PUSHM $7A $7B` from SFO F8 flies the same tow as `PUSH $7B`, which already passes 7A. The tow reverses at a waypoint only when the geometry needs it, and it stops only at the last point. Every point and the tow through them are checked and refused like a `PUSH` (`Unable, the move to spot 6B reaches a runway holding position`).

Only the last point takes a facing (`Unable, the marked point is passed through; only the last point takes a facing`). A point may lie on a movement-area node — a tug move onto a taxiway is real and coordinated — but the tow may not run along one. Each point is bounded to 2,000 ft from the previous one, a guard against a mis-click on the ground view rather than an aviation rule.

A `PUSHM` given to an aircraft already under tow replaces the rest of its move, and one target is enough there (`PUSHM $6A` re-plans the tow from where it is to 6A and ends holding after pushback, read back `Push to spot 6A`); at parking or holding after pushback one target is still refused (`Unable, a tug move needs at least two points — use PUSH to reach a single one`). A first leg that reverses the current motion stops and pauses first. The ground view's **Push route…** draw mode builds the command by clicking the points and previews the planned path — see the User Guide.

**Forcing a push.** `PUSHF` and `PUSHMF` are for the RPO whose aircraft YAAT won't push. When a plain `PUSH` or `PUSHM` is refused for a reason forcing gets past, the refusal ends with the command to use (`Unable, the move to spot 7A would swing into UAL12. To force it: PUSHF $7A`).

A forced tow skips the taxiway checks (entering or running past a taxiway it wasn't sent to), the parked-aircraft check, the object-free-area clearance and the swing limit, and the ground conflict detector does not stop it for parked aircraft for the whole tow.

Among the shapes it may fly, it prefers the one with the most room from parked aircraft. When no shape template fits, it tows onto the spot's line from a point behind it. It still yields to taxiing traffic, and it keeps the runway and runway-holding-position refusals (a push carries no crossing clearance), the 2,000 ft guard and the overlap refusal. The pilot's readback is the same as for `PUSH` / `PUSHM`; the RPO terminal adds a `(forced: …)` note for each check the tow overrode.

**`PUSHP` legs.** The tow along the push taxiway flies chord legs, not the taxiway's every drawn edge. A run of edges is one straight leg while every node stays within 5 ft of its chord, so a curve drawn as many short edges splits where it bows more than 5 ft.

Runs shorter than 100 ft after the join merge into one chord leg while every node of them stays within 5 ft of it.

The last leg flies the line of the nearest drawn edge of at least 5 ft back from the stop, over the whole push from the join, so a short stub at the stop cannot skew the final heading.

When that line misses the stop, or a node between that edge and the stop, by more than 5 ft, the last leg flies straight from that edge's start to the stop instead, and starts at that edge's start when every node from there to the stop lies within 5 ft of that straight line (otherwise where the nodes back from the stop first leave 5 ft of it, never before that edge's start, nor before the last straight run's first edge).

When every edge is shorter than 5 ft, it flies straight from the join to the stop. Either way the aircraft ends on the stop line, the line the last leg flies, facing along it.

Each leg but the last ends at its turn's lead point, one turn radius times tan(half the turn) short of the bend, so the arc is centred on the corner.

A leg shorter than the leads of the turns into and out of it is still flown, with a logged warning.

The `PUSHP` readback carries RPO notes: `(nose 173 ft past G)` (the nose's perpendicular distance from the point's clearance line at the end), or `(nose 173 ft clear of G)` when the push began already past the point.

The others: `(past point projected onto A)` when the point was projected onto the push taxiway; `(tows 700 ft; long push)` for a whole tow over 500 ft, in case the point was mistyped; and `(stops in taxiway B's clearance)` when the stop leaves the aircraft inside another taxiway's object-free area.

Off a stand, `PUSHP` also looks at every other aircraft stopped in the tow's way that is not at its own stand. One that leaves it under 5 ft to move refuses the push (`Unable, SKW3398 is close behind`), and so does one stopped but not parked or held that the tow cannot pass with wingtip room along the way it sets off, a taxi or `FOLLOWG` only when its route runs through the pushed aircraft; a taxi the push keeps its wingtip room from the whole way, the start included, does not refuse it, since it waits for the push. Such an aircraft refuses it within 205 ft, or at any distance when the push would bring the two into contact while more than 200 ft apart. One it can move partway toward adds `(holds short of SKW3398)`, held or not.

`GIVEWAY X PUSHP …` waits until X has passed the path the tow would take (see [Conditional Blocks](#conditional-blocks)), a `PUSHP` preset on a scenario aircraft makes the after-push initial call-up as `PUSH` does, and a `PUSHP` answers a pending pushback request.

While the stand push-off of a `PUSH` is still running — the short straight push before any turn — a **heading-only** `PUSH FACE C` / `PUSH TAIL C` / `PUSH >C` / `PUSH <C` amends the facing: the same push is re-planned on the new facing from the stand it started at, and the push-off carries on without a restart.

Once a turn has begun the amendment is rejected with `Unable, pushback turn in progress`; a push to a gate is never amended (`Unable, a pushback to a stand keeps the stand's heading`); a `PUSHM` carries no amendment, and a `PUSH FACE`/`PUSH TAIL` during a `PUSHP` tow is refused `Unable, a push past a point keeps its plan — PUSHM re-plans it, or TAXI out`. Any other `PUSH` during a tow is rejected (`only face/tail amendment accepted during pushback`; a `PUSHP` gets its own refusal, above) — redirect the tug with `PUSHM` (one target is enough), or `TAXI` out of it.

A `TAXI`, `TAXIAUTO`, `RTAXI`, `AIRTAXI`, `LAND` or `PUSHM` that clears a tow still moving does not stop it dead: the tug brakes it to rest at 1 kt/s (about 5 s and 21 ft from 5 kt) along the way it was moving, the aircraft list keeps showing "Pushback", and the new command starts from rest with no pause. During that brake `HOLD` reads back "during pushback", `RES` is accepted, any `PUSH` or `PUSHP` is refused (`Unable, tug stopping`), a `PUSHM` is planned from where the tow will stop, and a taxi's follow-ups (`HS`, `CROSS`, `SPD`, `FOLLOWG`) are answered as the taxi's. `DEL` mid-tow still stops it dead, and `WARP`/`WARPG` take the tug off at once.

Where two runways cross, a taxi **along** one holds short of the other at a holding position on the runway itself (SFO, along 1L across 28R); `CROSS`, `HS` and auto-cross treat it as any other crossing. The ground view's menus do not offer these positions, so type the `HS`.

Aircraft automatically hold short at all runway crossings along the taxi route. Use `CROSS` to clear a hold-short — either while already holding short, or in advance to pre-clear it before the aircraft arrives. `CROSS` works for both runway and taxiway hold-shorts. A bare `RES` to a rolling aircraft pre-clears the next taxiway or spot hold-short the same way, but never a runway one: `CROSS` stays the runway clearance.

It also crosses a runway the aircraft taxied **to** (its taxi destination): the runway is undesignated as a departure hold and the aircraft taxis across to the far side and holds in position. To depart from that runway instead, use `CTO` or `LUAW`.

When an aircraft lands and vacates **between two parallel runways** and the parallel runway's hold-short is the next thing along the same exit taxiway with no intersection in between (e.g. SFO 19L exit G → 19R, OAK 28L exit G/H → 28R), it automatically pulls up to hold short of the parallel runway.

A bare `CROSS` (or `CROSS 19R`) then takes it across without a prior `TAXI`. This auto-pull-up is on by default and can be disabled in **Settings**; it waits at the parallel for your clearance. Auto-cross never takes it across, even when turned on while it waits there. With auto-cross covering the parallel, a `TAXI` across it needs no `CROSS`.

A `CROSS 19R` given during the exit, while the exit's planned crossing is that runway, pre-clears it: the aircraft pulls up and crosses without stopping at the near bar, and with the setting off a pre-cleared crossing still pulls up, to that runway only. Given on the rollout before an exit is chosen, it biases the exit toward that runway's side.

After the exit with no route, `CROSS` takes the aircraft along its exit taxiway or runway to the first runway hold bar ahead, across that runway, and holds past the far bar.

Chain `DEL` onto the crossing — `CROSS 19R; DEL` — to have the aircraft remove itself once it is clear of the far side, so an arrival that only needed to get across the parallel never requires a taxi clearance at all. Anything chained after a `CROSS` waits for the crossing to complete, whether the aircraft is stopped at the hold bars or still taxiing toward them.

`HS` can be issued to a taxiing aircraft to add a hold-short point at the first upcoming intersection with the given taxiway or runway along the remaining route, or at the named taxi spot (`HS $17`) when the route passes through it.

Any hold-short target — in standalone `HS`, `TAXI … HS …`, `RES … HS …`, or `CROSS … HS …` — may be **located** with `@`: `C@J` means "hold short of C at its crossing with J" (mirroring the `28R@E` intersection-departure notation: the thing before the `@`, the location after).

Use it when the route meets the target more than once and the bare form would bind the wrong crossing — e.g. after `TAXI C D J`, a bare `HS C` binds the first C crossing at the start of the route, while `HS C@J` binds the far one where J re-crosses C and taxis the aircraft down J to it.

The location must be a taxiway; the target may be a taxiway or a runway (`28R@J` picks the 28R holding-position bar on J). Inside a `TAXI`, the location taxiway also steers the route the same way a taxiway HS target does. When a bare taxiway target that is also a cleared path element binds at the very start of the route (the aircraft holds immediately and never taxis), the TAXI echo warns and points at the `@` form.

A hold-short target may also be a **taxi spot**: `HS $17` (the same `$` sigil as a `$spot` taxi destination). Inside an `HS` clause every following token is a target until the next keyword (`RWY`, `CROSS`, `NODEL`), so `$17` there is a spot hold-short and `@A12` is rejected — put a spot or parking *destination* before `HS` (`TAXI K $8 HS $8`). Spots have no located form.

A `TAXI $spot` arrives **along the lane the spot sits on** and stops facing along it (nose at the mark), never across it — even when that means the long way round (SFO `TAXI $5A` from gate D2 taxis out to Alpha and back up T5A instead of cutting across the five alley). An aircraft stopped across its lane juts into the neighbouring lead-in lane and blocks it.

#### HOLD at a runway bar

The newest instruction counts. `CROSS` of the runway an aircraft is held at (bare, or by either end, `EXP` included) ends a `HOLD` given there, and the aircraft crosses at once. That holds on a taxi route, at a route's end, with no taxi route and after a `HOLD` ended a `FOLLOWG`, and for a crossing already begun that the `HOLD` stopped. `CROSS 1L; HOLD` and `CROSS 1L, HOLD` keep the `HOLD`, and so does a `CROSS` of another runway.

The newest is the one typed last, whenever it applies. A `CROSS` typed before the `HOLD` and due after it (`WAIT 30 CROSS 1L`, then `HOLD`) clears the crossing, and the aircraft stays at the bar until `RES` or a new `CROSS`. That holds at a taxiway bar and after a `LAHSO` stop too: the way on is cleared and the aircraft waits for `RES`.

Cleared and under a `HOLD`, the aircraft has not begun its crossing, so `HS 1L` still takes it back. Once the crossing has begun it is answered `Already entered RWY 1L; use HOLD or issue a new TAXI`.

An `HS` of the runway the aircraft is held at wins over `RES`, given before it or in it (`RES CROSS 1R HS 1L`): the `RES` ends the `HOLD`, and the aircraft stays at the bar until `CROSS 1L`. A bare `RES` answers `holding short of runway 1L, RES does not apply (issue CROSS)`; with no `HOLD` to end it is refused with the same words. A new `TAXI` forgets the `HS`.

#### Taxi to a stand or spot

A ramp taxilane the clearance names is driven, even when a parallel lane of the same ramp would reach the stand too (SFO `TAXI B K A T5A @D1` drives T5A, not T5B). From the named lane the aircraft leaves the painted line and crosses the apron to the stand: first to a point one fuselage length out on the stand's centreline, then in on the stand's heading, so it parks lined up with the stand.

The crossing is at most about 450 ft in all, never crosses a runway, and stays on that ramp's own pavement; when no point on the named lane qualifies, the aircraft crosses onto the stand's own lane and follows its lead-in instead (SFO `TAXI B4 T8 @F1`: F1 is 521 ft from T8, so the aircraft drives T8, then crosses onto T9). A route that reaches a stand only the long way round is shortened the same way, rolling in on the stand heading. A spot is always entered along its own lane (above).

On the way from the last cleared taxiway to a gate or spot the route uses only the cleared taxiways, ramp taxilanes and the apron — never a movement-area taxiway the clearance did not name.

The one exception is the destination's own **lead-in**: when a gate or spot hangs off an uncleared taxiway, the route drives only apron after it, and the run on it is no more than 1,000 ft, that taxiway is implied and driven silently (OAK `TAXI G @SIG1` drives 635 ft of D). The 1,000 ft limit is a leniency of the simulator; no FAA document gives a figure.

The TAXI response reads back the **clearance as issued**, and so does the pilot. Ramp taxilanes the driven route adds are not named (`TAXI B4 T8 @F1` reads back `Taxi via B B4 T8 @F1`, although the aircraft also drives T9), and neither is the numbered runway-entry connector a runway clearance implies (OAK `TAXI U W RWY 30` ends on W1, and neither the echo nor the pilot says W1).

That connector is implied only at the approach end of the runway direction cleared: its holding position must be the full-length entry, within 200 ft along the runway of the bar nearest the threshold. A numbered variant that reaches the runway mid-length or at the far end is driven but not implied, and is reported like any other uncleared taxiway (BZN `TAXI C RWY 12` ends on C3, a mid-runway entry: `[taxiing via C3 — not in the route issued]`).

The taxiway the aircraft is on is named when the route drives along it. Any other movement-area taxiway the route drives that the clearance did not name is reported: `[taxiing via T — not in the route issued]`.

#### Incomplete clearances

A `TAXI` whose taxiways do not reach its destination is not refused when one more taxiway would complete it. The aircraft taxis the route as issued as far as it goes and holds short of the missing taxiway; the response says what the route needs: `[Holding short of B: route to RWY 28R needs B, not in clearance]` (the destination reads as written — `RWY 28R`, `@OLD1`, `$9` — or, with no destination, as the clearance's last taxiway). This happens at either end of the route:

- **At the end** — the named taxiways stop short of the gate, spot or runway (OAK `RWY 28R TAXI F C HS 33` from OLD1 holds short of B; `TAXI C @OLD1` from C holds short of F, whose run to OLD1 is too long for an implied lead-in). For a runway the missing taxiway chosen is the one whose entry is nearest the threshold.
- **At the start** — the taxiway the aircraft is on does not reach the first cleared one (N9225L `TAXI D @NEW1` from the E exit: C joins E to D). The aircraft holds short of the missing link on the taxiway it occupies.

A hold comes before the missing taxiway is first driven. When the first cleared taxiway can only be reached by turning back over a taxiway the clearance does not name, the `TAXI` is refused and the aircraft stays where it is: `Unable, route to F from D needs K, not in clearance`. Naming the taxiway the aircraft is on first clears the turn round on it, and an aircraft on a stand, which has to turn to leave it, is not refused for this.

A runway-entry connector that is not a numbered variant of the last cleared taxiway is never implied, so it also ends in this hold. A hold that would fall on runway pavement moves back to the runway's near-side holding position, and the aircraft holds short of the runway there; the response names the runway but still the missing taxiway (SFO `TAXI A2 @B1`: `[Holding short of runway 01L/19R: route to @B1 needs M1, not in clearance]`). When no hold can be placed the `TAXI` is refused, naming the missing taxiway, with the resolver's own reason alongside when it has one: `Unable, route to G from E needs C, not in clearance`.

At the hold the pilot reports `holding short of C at E, request further taxi`. `RES` and `CROSS` are refused there (`holding short of C where the route issued ends — issue a TAXI that includes C`): the route goes no further, so the way on is a new `TAXI` that includes the missing taxiway (`TAXI C D @NEW1`). An `HS C` there keeps the aircraft where it is.

When a `TAXI` clearance ends on a taxiway with no downstream destination (no runway, parking `@`, spot `$`, or hold-short) — e.g. `TAXI G B` — and that final taxiway runs both ways from where the route reaches it, the aircraft stops at the intersection rather than guessing a direction along it. Issue a follow-up taxi to send it either way (e.g. `TAXI B Q A @F11`). A final taxiway that only leads one way from the junction is taxied normally.

When a `TAXI` clearance names a `CROSS <rwy>` but no taxiway, parking, or spot past it (e.g. `TAXI G CROSS 28R`), the crossed runway becomes the direction anchor: the route heads toward and across that runway and stops just past the far side, where the aircraft holds clear awaiting further instructions.

This resolves the direction even when the taxiway crosses more than one runway — `TAXI G CROSS 28R` from an aircraft that just exited the parallel 28L heads toward 28R, not back across 28L. (When the clearance also names a real destination, e.g. `RWY 30 TAXI G CROSS 28R`, the destination anchors direction and `CROSS 28R` is purely a crossing pre-clearance, as before.)

`CROSS` inside a `TAXI` accepts more than one runway — it keeps consuming runway tokens until `HS` or `RWY` ends the list. `TAXI T6A A F CROSS 1L 1R RWY 28L` therefore taxis the whole route to 28L without stopping at either crossing.

This is how a scenario preset clears crossings the file expects every aircraft to make — for instance a parallel pair that is closed for the current configuration — instead of leaving each departure holding short for a manual `CROSS`. Crossings cleared this way are owned by the clearance, not by the auto-cross mode (the session setting), so changing that mode later does not revoke them.

A runway may be named as a segment of the taxi path, not just as the destination — `TAXI 28R G D` taxis the aircraft **along** runway 28R's centerline, then turns off onto G and D (e.g. a back-taxi). The runway can appear first or mid-path. Because the clearance authorizes that runway, the route flows straight onto and along it with no hold-short at its entry; any *different* runway the route crosses still holds short as usual.

The named runway must physically intersect the adjacent taxiways — if it doesn't (e.g. `TAXI 28R W` where W never meets 28R), the command fails cleanly with "Taxiway W does not intersect runway 28R" rather than detouring. A turn glyph on a runway token has no effect (travel direction along the runway is fixed by the adjacent waypoints).

A taxiway token may carry an optional turn-direction hint: prefix `>` for a right turn or `<` for a left turn onto that taxiway (e.g. `TAXI >A B <C D` = right onto A, then B, left onto C, then D — no space between the glyph and the taxiway). The hint applies at the junction where the route turns onto the named taxiway: for the first taxiway it picks the start direction relative to the aircraft's current heading; for later taxiways it prefers the junction whose turn matches the hint.

Hints are a best-effort preference — when the geometry only admits the other direction the pathfinder still routes (it never strands the clearance) and the TAXI echo notes the unhonored turn (e.g. `[Unable left turn onto B — taxiing right instead]`), and an unprefixed taxiway keeps the pathfinder's own choice. (In a `PUSH` command the same `>`/`<` glyphs instead mean face/tail; they are turn hints only in `TAXI`.)

When you taxi to a hold-short point (via context menu or command), the runway is automatically assigned based on the closest threshold. Override with `RWY {id}` if needed.

A `TAXI` clearance does not need to name the taxiway the aircraft is already on. When the cleared taxiways begin with one the aircraft can turn onto directly from its current taxiway, or one that lies straight over a runway from it, that current taxiway is added to the route automatically — `TAXI W` from W5 routes as `TAXI W5 W`, `TAXI E RWY 28R` from C routes as `TAXI C E RWY 28R`, and `TAXI F` from D at Oakland routes as `TAXI D F`.

The current taxiway appears in the readback only when the route actually drives along it.

An aircraft whose current taxiway was never set occupies the movement-area taxiway nearest it, within 150 ft — except on a stand, where it occupies none however close a taxiway runs. Adding the taxiway does not clear a runway crossing. When the two taxiways lie across a runway with no straight way over between them, nothing is added.

An aircraft that is leaving or has just left a runway is implicitly cleared, when it receives a `TAXI` or `TAXIAUTO`, only past the hold-short bar it leaves that runway by; the same runway met again later on the route is held short of, and like a different runway still requires `CROSS`.

In a room with an RPO, the same holds for an aircraft holding short of a runway: a directed `TAXI` (one naming a destination or a further taxiway, such as `TAXI B C` from the 28L bar on B) keeps the implied crossing of the held runway only at the bar the aircraft is holding at (the same runway at another bar is held short of until `CROSS`), and the pilot reads it (*taxi via bravo, cross runway two eight left, hold short of runway two eight right*).

`TAXIAUTO` carries it too, and the response and read-back name it.

In a solo session, and for a `TAXI` from an AI controller, it clears nothing at a hold short: give `CROSS`.

A new `TAXI`, `TAXIAUTO` or `RTAXI` drops every `CROSS` not given with it, even one that has already released the hold short while the aircraft has not yet moved.

"Given with it" means the same transmission: the `CROSS` of the `TAXI` itself, or a `CROSS` in the same line, before or after it (`CROSS 28R, TAXI B`, `TAXI B; CROSS 28R`). A crossing under way (the nose past the runway's entry line) goes on. A refused `TAXI` drops nothing. A bare `TAXI` on the aircraft's own taxiway is refused instead (the `TAXI B` row of the Quick Reference).

A `CROSS` ahead of the `TAXI`, `TAXIAUTO` or `RTAXI` in the same line clears its runways on the new route in every form: one runway, several, bare (the runway whose hold short it releases), with an `HS`, or naming a taxiway too. A runway the new route does not cross is passed over with no message.

An `HS` in the `TAXI` wins over the `CROSS`. An `HS` given inside the `CROSS` does not carry to the new route: give it in the `TAXI`. `CROSS, TAXI B W RWY 30` is read back as one route: "runway 30, taxi via B, cross runway 28R, hold short of runway 28L".

The pilot's readback of a `TAXI` stops at the first hold short that stops the aircraft and says nothing past it, in the order route, crossings, hold short (7110.65 §3-7-2.b). A `CROSS` or `RES` in the same transmission as the `TAXI` that names only crossings the readback already reads adds no clause of its own. See [`docs/pilot-phraseology.md`](docs/pilot-phraseology.md).

The same holds for an aircraft partway across a runway: a `TAXI` given when its nose is past the runway's entry marking, or it is between the runway's bars, keeps that runway cleared, and the aircraft finishes crossing instead of stopping on it. Short of the marking the new route holds short as written.

A crossing is under way until the tail is past the far hold line. A `TAXI` repeated in that time names it again (`(cross 28R/10L)`, read back `cross runway 28R`), even when the new route has no hold short at that line; a route that enters the runway afresh is a new crossing.

A `TAXI` back over the runway just left, given once the nose is past the hold line with the tail still inside it, holds short of the runway. One that turns straight back across before the nose reaches that line crosses at once, and the response and read-back name the crossing.

A `TAXI` or `TAXIAUTO` to a stand another aircraft is parked on is still accepted, but the response ends with a bracketed note naming the occupant (`[stand FDX1 occupied by FDX440]`), and the aircraft holds short of the stand until it is free.

Ground aircraft automatically detect and avoid collisions — trailing aircraft slow down or stop to maintain safe separation. In a head-on or crossing conflict one aircraft holds and the other goes, by the ground priority order (a runway crosser still in the runway's holding area clears first). Use `BREAK` to temporarily override conflict avoidance for 15 seconds.

### Helicopter Commands

Helicopters are detected automatically from the ICAO type designator. They use tighter traffic patterns (500ft AGL), steeper glideslopes (6°), and can take off/land vertically from non-runway positions.

| Command | Effect |
|---------|--------|
| `CTOPP` | Cleared for takeoff, present position — vertical liftoff to a hover, **holds position** at 25 ft AGL awaiting further instructions (does not depart) |
| `CTOPP +002` | Hover and hold at a specified height — `+0XX` ft AGL relative to present position (`+001` = 100 ft, `+002` = 200 ft) |
| `CTOPP 270 050` | CTOPP, **depart**: lift vertically, then fly heading 270, climb to 5000 ft. Optional climb altitude on every directional form. |
| `CTOPP LT270 050` / `CTOPP RT090` | CTOPP depart with explicit turn direction to heading after the vertical climb |
| `CTOPP OC [alt]` | CTOPP, depart direct to flight-plan destination after the vertical climb |
| `CTOPP DCT FIX [alt]` / `CTOPP TLDCT FIX` / `CTOPP TRDCT FIX` | CTOPP, depart direct to fix after the vertical climb (optionally turning left/right) |
| `CTOPP, DCT A B` / `CTOPP, DCTF A` / `CTOPP, FH 270` / `CTOPP, DCT A, CM 050` | A direct (`DCT`, `DCTF`, `TLDCT`, `TRDCT`; one fix or several), a heading or a turn to a heading beside a CTOPP is a departure from present position ("Cleared for takeoff, present position, direct A"), in either order; a CM beside it is its altitude. `DCT` keeps the programmed-fix check, `DCTF` skips it. A filled slot (`CTOPP 270, DCT A`) is refused as with `CTO`. `CTOPP, CM 050` alone is refused: *unable climb: CTOPP holds in a hover; add a heading or a direct* |
| `ATXI @H1` | Air-taxi to helipad/parking spot H1 — airborne at 100 ft AGL, ~40 KIAS, descends and lands at the spot. The destination takes the same markers as a `TAXI` destination: `@` for a helipad or gate, `$` for a spot, and a bare token is always a runway, so `ATXI H1` is refused ("Unable, no runway H1, use @H1 for a helipad or gate, $H1 for a spot"). The helicopter flies the direct path, and the response warns once for each runway that path crosses, in the order it meets them (`Air taxi to H1 [direct path crosses runway 28R - 10L]`), since each crossing still needs its own clearance. On-airport only: a helicopter off the field or above 500 ft AGL answers "unable, we're N miles out, request landing at H1" (air taxi is a ground movement, AIM §4-3-17.b / 7110.65 §3-11-1.c) — use `LAND`. |
| `ATXI $M1` | Air-taxi to taxiway spot M1 and set down there, holding position — a spot is not a parking position. The `$` marker is required; `$9L` is the spot called 9L, never runway 9L. Reads back `Air taxi to spot M1`. |
| `ATXI 28L` / `ATXI 28L@J` | Air-taxi to runway 28L's **holding position**, never onto the pavement — an air taxi is a ground movement (AIM §4-3-17.b) and a ground movement to a runway ends holding short of it (7110.65 §3-11-1.c, AIM §4-3-18). A bare destination is always a runway (zero-padded, so `ATXI 9L` is runway 09L). Bare `28L` picks the full-length bar on the helicopter's own side of the runway (the same pick `TAXIAUTO` makes); `28L@J` picks the bar on taxiway J. The helicopter sets down with its nose at the marking as a departure holding short: `CTO`/`LUAW` line it up, `CROSS 28L` taxis it across, `RES` is refused. 28L becomes its departure runway, with the same runway-change warning a `TAXI` to a different runway gives. A landing clearance the helicopter held is named in a trailing note, as for `TAXI`: `Air taxi to runway 28R (holding short) (dropped: landing clearance for 28R)`. Readback names the runway ("air taxi to runway two eight left, at juliet"); a helicopter off the field answers "unable, we're N miles out, request landing runway 28L". |
| `LAND @H1` | Land at named spot H1: `@` looks the name up as a helipad, then a parking position, then a taxiway spot. On the field this is an air taxi to the spot; from off the field it is flown as an approach — hold the present altitude, descend to 500 ft AGL ahead of the airport, then a 6° final onto the spot, slowing through 90 and 60 kt (7110.65 §3-11-6). |
| `LAND $M1` | Land at taxiway spot M1 only (never a helipad or parking position of that name) and hold position there, as `ATXI $M1` does; no parking spot is set, so the helicopter is not reported parked |
| `LAND J` | Land on taxiway J at the nearest node within 1 nm (a bare token is a taxiway) |
| `LAND @H1 NODEL` | Land at H1, exempt from auto-delete |

While air-taxiing, inbound on an approach, or on final to a spot (`ATXI`/`LAND`), `HPP` hovers the helicopter in place (re-issue `ATXI`/`LAND` to continue); any normal airborne command (`FH`, a turn, `CM`/`DM`, `SPD`, `DCT`) pulls it out of the relocation and flies the new clearance (a bare heading holds the current altitude). A `SPD` assignment standing when `LAND` is issued is the inbound speed until final. The ground `HOLD`/`RES` verbs don't apply to an airborne helicopter.

Helicopters can also use all standard tower commands (`CTO`, `CLAND`, `LUAW`, `TG`, `SG`, `GA`) with runway assignments — they hover-taxi onto the runway, hold position, and take off/land like fixed-wing aircraft. This is typical for IFR operations. `CTO` requires a runway; `CTOPP` does not.

For hovering in place or at a fix, use `HPP` and `HFIX <fix>` (see [Hold Commands](#hold-commands) below — both are no-orbit variants intended for helicopters).

**Spawning helicopters:** Use the ADD command's `H` engine token: `ADD V S H @H1` spawns a light civil helicopter (R22/R44/B06) at helipad/parking spot H1. Name any other helicopter explicitly to override the default: `ADD V S H @H1 H60`. The `@` prefix marks a helipad/parking spawn. (Helicopters are also detected automatically from the ICAO type regardless of the engine token, so an explicit heli type still works with any engine.)

### Tower Commands

These commands control aircraft during takeoff, landing, and pattern operations. They require the aircraft to be in the phase system (e.g., spawned on a runway or on final approach from a scenario).

| Command | Effect |
|---------|--------|
| `LUAW` / `POS` / `LU` / `PH` | Line up and wait — aircraft holds on runway |
| `LUAW 28L` / `LUAW 28L WD` | Line up and wait on runway 28L, judged as `CTO 28L` is (see [CTO Departure Modifiers](#cto-departure-modifiers)). There is no `RWY` keyword: `LUAW RWY 28L` is refused. |
| `LUAW WD` / `LUAW ND` / `LUAW IMM` | Line up and wait, without delay — taxis briskly onto the runway, still stops and holds at the centerline. `WD`/`ND`/`IMM` are interchangeable. |
| `CTO` | Cleared for takeoff (default departure). F-15, F-16, F-18 and F-22 hold on the runway for an 8-second run-up before releasing brakes and never take a rolling takeoff |
| `CTO 28L` | Cleared for takeoff runway 28L (see [CTO Departure Modifiers](#cto-departure-modifiers)); takes modifiers and suffixes: `CTO 33 IMM`, `CTO 28L MRD`, `CTO 28L 050` (050 is a heading), `CTO 28 330` (runway 28, heading 330). `CTO RWY 28L` is refused |
| `CTO 060` | Cleared for takeoff, fly heading 060 (a heading is exactly three digits, 001-360; one or two digits are a runway) |
| `CTO 060 250` | Cleared for takeoff, fly heading 060, climb and maintain 25,000 ft |
| `CTO MRC` | Cleared for takeoff, right crosswind departure — flies upwind, turns crosswind, then departs on the crosswind heading (VFR only) |
| `CTO MRD` | Cleared for takeoff, right downwind departure — flies upwind, crosswind, downwind, then departs on the downwind heading (VFR only) |
| `CTO MR270` | Cleared for takeoff, right 270° departure (turn right 270° from runway heading) — VFR only |
| `CTO MR45` | Cleared for takeoff, turn right 45° from runway heading — VFR only |
| `CTO ML270` / `MLC` / `MLD` / `ML45` | Left-turn equivalents of MR270/MRC/MRD/MR{N} — VFR only |
| `CTO MRH` / `RH` | Cleared for takeoff, fly runway heading (holds runway heading, awaits vectors) — IFR and VFR |
| `CTO MSO` | The same runway-heading departure, read back as "straight-out departure" whatever the flight rules |
| `CTO H270` | Cleared for takeoff, fly heading 270 (shortest turn) |
| `CTO RH270` / `RT270` | Cleared for takeoff, turn right heading 270 |
| `CTO LH270` / `LT270` | Cleared for takeoff, turn left heading 270 |
| `CTO OC` | Cleared for takeoff, on course (direct to destination) |
| `CTO DCT SUNOL` | Cleared for takeoff, direct to fix SUNOL |
| `CTO TLDCT SUNOL` | Cleared for takeoff, turn left direct to fix SUNOL |
| `CTO TRDCT OAK` | Cleared for takeoff, turn right direct to fix OAK |
| `CTO, DCTF SUNOL` / `CTO, DCT A B C` | Cleared for takeoff, then the direct (or the fixes in order) flown at the departure turn gate, the height a `CTO DCT SUNOL` turns at (see CTO Departure Modifiers) |
| `CTO, TLDCT SUNOL` / `CTO, TRDCT SUNOL` | Cleared for takeoff with the turn direct as the clearance's own departure, exactly as `CTO TLDCT SUNOL` / `CTO TRDCT SUNOL`; beside a pattern exit (`CTO MRC, TLDCT SUNOL`) the turn direct queues and flies once the exit completes, as a `DCT` does; beside a clearance that already assigns another departure (a heading, runway heading, a direct, closed traffic) it is refused (`CTO MRH, TLDCT SUNOL`: `unable turn left, direct SUNOL: the takeoff clearance already assigns runway heading`) |
| `CTO MRT` / `CTOMRT` | Cleared for takeoff, make right traffic (closed pattern) — VFR only |
| `CTO MRT 28R` | Cleared for takeoff, make right traffic runway 28R (cross-runway pattern) — VFR only |
| `CTO MLT` / `CTOMLT` | Cleared for takeoff, make left traffic (closed pattern) — VFR only |
| `CTO MLT 28L` | Cleared for takeoff, make left traffic runway 28L (cross-runway pattern) — VFR only |
| `CTO ODP30` / `CTO ODP28L 330` / `CTO ODP30 050` / `CTO ODP32 TL` | Cleared for takeoff on the runway's FAA obstacle departure procedure, flown as the ARTCC's `Odps/` sidecar codes it (see [CTO Departure Modifiers](#cto-departure-modifiers)). An optional `TL` or `TR` right after `ODP{runway}` gives the turn direction where the procedure leaves it open. An optional three-digit heading follows `ODP{runway}` where the procedure climbs on a heading (required there), and an optional altitude ends the clearance; where it needs no heading the three digits are the altitude (`CTO ODP29L 080` = climb and maintain 8,000). IFR only |
| `CTO VCOA28R` / `CTO VCOA28R 050` / `CTO VCOA13 TR` | Cleared for takeoff with the runway's Visual Climb Over the Airport: the pilot climbs in visual conditions over the airport to the published altitude, then proceeds on course. An optional `TL` or `TR` right after `VCOA{runway}` sets the direction of the climbing turns. Refused where the runway publishes none. IFR only |
| `CTO CWT` / `CTO 270 CWT` / `CTO DCT SUNOL CWT` | Cleared for takeoff and caution wake turbulence. `CWT` can follow any `CTO` form. |
| `CTO IMM` / `CTO WD` / `CTO ND` / `CTO RT270 IMM` | Cleared for **immediate** takeoff — taxis briskly onto the runway and rolls without stopping at the centerline. `IMM`/`WD`/`ND` are interchangeable and can follow any `CTO` form (and combine with `CWT`). Super/Heavy aircraft still make a standing-start takeoff (no rolling start, per 7110.65 §3-9-5.3). |
| `CTOC` | Cancel takeoff clearance (7110.65 3-9-11), and every line-up and takeoff clearance not begun, wherever it waits: stored for the taxi, released at the bar, during a crossing, behind `WAIT`, `WAITD`, `BEHIND` or another condition, held for release, or in the pilot's reaction delay. The response names each, joined with "; ": "Cancel takeoff clearance (hold short, Runway 28R)", "Cancel line up and wait (hold short, Runway 28R)", "Cancel takeoff clearance (waiting: WAIT 30 CTO 28R)". In a compound only the clearance and what depends on it go. When nothing but a line-up clearance is cancelled short of the runway, the pilot reads back "hold short of runway 28R, line up and wait cancelled". By voice, "cancel line up and wait" (with or without "clearance" and the runway) is `CTOC`. While the aircraft is lining up onto the runway it stops immediately where it is (does not continue onto the centerline); a fresh `CTO` resumes the line-up and departs, and a `LUAW` resumes it to the centerline. If already lined up and waiting, it holds. To a taxiing aircraft holding a stored `CTO` or `LUAW` it re-arms the runway hold-short (the response carries the same instruction the pilot reads back, with the outcome in parentheses; a lined-up or lining-up aircraft says "(hold in position, Runway 28R)", a helicopter "(setting down and holding position)" or "(holding hover)"); when the aircraft is already inside its firm (max-effort) stopping distance of that bar it answers "Takeoff clearance cancelled, unable to hold short of runway 28R, stopping" (or "Line up and wait cancelled, …"), brakes at the firm rate and rests just past the hold line, and the instructor gets an amber warning naming how far past the line it stopped (nothing is scored). Mid-roll the pilot aborts below V1 (≈ Vr − 5 kts, indicated): the aircraft keeps accelerating for a ~2 s reaction, brakes at the max-effort rejected-takeoff rate on the centerline, reports "stopped on the runway, standing by", and holds in position awaiting a taxi instruction or a fresh clearance (`TAXI`, or `LUAW`/`CTO` again). In a solo room, a clearance taken back this way before the roll is not given again until you have [a word for the aircraft](#tower-commands) ("After a clearance is taken back"). At/past V1 the pilot answers "unable, past V1" and continues — unless another aircraft blocks the runway ahead beyond what the departure can safely overfly, in which case the pilot aborts anyway. Helicopters have no V1: mid-liftoff CTOC sets back down (below ~50 ft) or stops in a hover, awaiting instructions. |
| `CLAND` / `CL` / `FS` | Cleared to land (full stop) for an airborne aircraft established on an approach or pattern with an assigned runway. |
| `CLAND 28R` | Cleared to land on a named runway. For an aircraft that is **following** traffic but has no runway of its own (`RTIS`/`FOLLOW` issued, not yet sequenced onto final), the clearance is **armed** and applied automatically when the follower joins the traffic's runway final — it lands behind the traffic without a second `CLAND`. A bare `CLAND` while following inherits the lead's runway. If the named runway differs from the runway the follower actually joins, the clearance is not applied and the follower awaits an explicit `CLAND` on the actual runway. (Not for an enroute aircraft with no approach, no follow and no queued pattern entry — assign a pattern entry like `EF 28R` first.) |
| `CLAND` behind a queued pattern entry | The clearance is **pre-issued** when the pattern entry that would build the approach is still sitting in the command queue — `DCT VPCOL; ERD 28R` and then, while the aircraft is still en route to VPCOL, a separate `CLAND`. It becomes the standing clearance the moment the entry reaches its fix and builds the circuit, so the aircraft lands full-stop without a second `CLAND`. Applies to `TG` / `SG` / `LA` / `COPT` the same way, each building its own terminal (touch-and-go, stop-and-go, low approach, option). A bare verb adopts the runway the queued entry names; a runway that **contradicts** it is rejected outright ("… is queued to enter the pattern for runway 28R — re-issue the entry for runway 30, or CLC first"), and if the entry is later re-issued for a different runway the pre-issued clearance is voided with a warning. A clearance names a runway (7110.65 §3-10-5.a), so if neither the clearance nor the queued entry names one the clearance is refused. `CLC` cancels it. The Info column shows `CLAND 28R armed` (or `TG`/`SG`/`LA`/`COPT`) while it is pending. Works in one transmission too: `DCT VPCOL; ERD 28R; CLAND`. |
| `CLAND` under a held approach clearance | A `CAPP` given while the aircraft is still flying STAR fixes before the approach's connecting fix is held until the route empties. A `CLAND` given meanwhile is accepted ("Cleared to land, Runway 29R") and carried to the approach when it starts, so no second `CAPP` or `CLAND` is needed. A runway other than the held approach's is refused ("… is cleared for the I29RY approach to runway 29R; re-issue the approach for runway 11L first"). A new `CAPP` or a direct that replaces the held approach drops the landing clearance with it. |
| `CLAND 33` (during a low approach) | **Low approach, then land a diverging runway** (7110.65 §3-10-5 "change to runway"). If the aircraft is doing a low approach (`LA`) on one runway and `CLAND` names a *different*, diverging/non-intersecting runway, it flies the low pass, makes a sharp turn onto the new runway, and lands there — e.g. `LA` then `CLAND 33` at KOAK for a low approach 28R, land 33. The controller and pilot phraseology becomes "change to runway 33, cleared to land". Because runways like 28R/33 share a corner, the aircraft on 28R's final is always well off 33's final, so the turn is a tight, short-final intercept (not a straight-in) flown late and low — a light-aircraft (piston/helicopter) maneuver. Rejected with a pilot "unable" when the geometry doesn't allow a clean transition (runways near-parallel — use a sidestep; near-reciprocal — needs a re-entry; the turn can't be made; the aircraft is already past the new runway's final; or the runways physically intersect) or the aircraft is a jet/turboprop. Outside a low approach, `CLAND <otherRunway>` still rejects with "established for runway …". |
| `CLAND NODEL` | Cleared to land (exempt from auto-delete after landing) |
| `CLAND CWT` / `CLAND NODEL CWT` | Cleared to land and caution wake turbulence. |
| `CLANDF` | **Force landing — instructor/RPO override.** Grants landing clearance and forces the aircraft to land, suppressing every automatic go-around (unstable/balked approach, too high at the missed-approach point, no landing clearance) and flying its own descent and speed profile so it reaches a touchdown from any energy state (too high, too fast, off centerline). It lands and stops on the runway even when issued past the threshold: it aims at a point on the runway ahead of it, descends at up to 3,000 fpm (1,000 fpm below 100 ft AGL, more only when that cannot reach the runway), and slows to Vref plus the wind additive at 5 kt/s. On the rollout it brakes for the first exit it can make at 3–6 kt/s, or else stops 300 ft before the runway end; stopped with no exit ahead, it taxis back to the nearest exit behind it on its own until you give it any tower or ground instruction. If the aircraft is already going around (climbing out in the go-around phase), CLANDF cancels the go-around and re-establishes it on final for its assigned runway. After `LAHSO`, CLANDF keeps the hold-short point until it is cancelled explicitly, and the landing stops at the point (or, after "unable to hold short", exits beyond the crossing runway) instead of rolling to its last exit. Refused with "Unable, past the end of runway {id}" when the aircraft in its final approach, landing or go-around phase is already past the runway's far end. RPO-only — rejected in solo training. Cancelled by `GA` or `CLC` while airborne, or by the final approach ending without completing (vectored off it); ends when the landing rollout does. |
| `CWT` | Caution wake turbulence. Phase-transparent; in solo training it records wake-advisory proof when there is exactly one current wake context for the selected aircraft. |
| `LAHSO 33` | Cleared to land, hold short of runway 33 (LAHSO). Includes landing clearance. The aircraft exits at a taxiway before the hold-short point when it can make one; otherwise it coasts, then brakes continuously and evenly to stop with its nose short of the point and holds on the runway until `CROSS` (bare, or naming only that runway; no hold-short targets) releases it and it takes its runway exit (a stored exit if one was given). The hold-short stays in force after the landing hands off to the runway exit: an exit past the point is never taken, and an `EL`/`ER`/`EXIT` naming a taxiway that leaves the runway only past it is refused. The one exception is an exit onto the hold-short runway itself (`EXIT 1L`; see *Exit onto another runway*). When the aircraft cannot stop by the point (a committed exit before it excepted) the pilot calls *unable to hold short of runway 1L*, the hold-short is void, and the aircraft takes the first exit beyond the point without coming to rest on the crossing runway. A go-around, `TG`/`SG`/`LA`/`COPT` or `CLC` afterwards cancels the hold-short. The pilot declines the hold-short when the type's FAA LAHSO group minimum (JO 7110.118C Table 1, by field elevation) exceeds the available landing distance (the lesser of the distance to the hold-short point and the runway's landing distance available), and for a helicopter, a type missing from the FAA aircraft data or without a LAHSO group, or one needing over 8,000 ft (a letter of authorization). The landing clearance stands, the pilot reads back *cleared to land runway 28R, unable to hold short of runway 1L*, and the instructor line reads `Cleared to land, Runway 28R; unable to hold short runway 1L: B738 needs 7,000 ft, 5,412 ft available`. |
| `CLC` / `CTLC` | Cancel landing clearance. An aircraft cleared for an approach keeps the approach |
| `GA` | Go around (VFR: re-enter the traffic pattern; instrument: fly published missed approach; otherwise: runway heading, 2,000 AGL). A `GA` is never refused for position. Outside the final approach fix on an instrument approach (procedure turn, hold-in-lieu, or beyond the FAF distance along the final course) it ends the approach and flies present heading to the higher of the present altitude and 2,000 ft above the field. Within the FAF distance on any other approach leg, however far off course, a bare `GA` joins the final approach course (cut at most 30°), tracks it to the MAP, then flies the published missed approach (see [Approach Control Commands](#approach-control-commands)). Accepted in the air and during the landing rollout, but **refused once the aircraft has decelerated below the rejected-landing speed** (jets 60 kt, turboprops 50, pistons 40; helicopters have no floor) — *"aircraft is below the go-around speed gate after touchdown; GA is no longer available"*. Below that speed it can no longer get airborne, so it continues the rollout to its runway exit instead. |
| `GA MRT` | Go around, make right traffic (VFR/visual only) |
| `GA MLT` | Go around, make left traffic (VFR/visual only) |
| `GA 270` | Go around, fly heading 270, climb to 2,000 AGL (self-clear). On an instrument approach it ends the approach clearance and climbs to the highest of the aircraft's altitude, the published missed-approach altitude (the final holding altitude) and 2,000 ft above the field; on a visual approach it climbs to the higher of its altitude and the base climb-out |
| `GA 270 50` | Go around, fly heading 270, climb to 5,000 ft (a heading replaces the published missed approach) |
| `GA RH` | Go around, fly runway heading explicitly. It ends the approach clearance like `GA 270`, and outside the final approach fix flies runway heading instead of the present heading |
| `GA RH 50` | Go around, fly runway heading, climb to 5,000 ft (replaces the published missed approach) |
| `EL` / `EXITL` | Exit runway to the left. Requires a pending landing or active runway exit; rejected with feedback otherwise. Can be re-issued to change the exit until the aircraft starts turning off. |
| `ER` / `EXITR` | Exit runway to the right. Same precondition as `EL`. |
| `EXIT A3` | Exit runway at taxiway A3, or onto another runway with `EXIT 1L` or a bare `EXIT 4` (see below). Same precondition as `EL`. |
| `ER HS F` / `EL HS F` | An exit followed by a hold-short of `F`, as `ER, HS F`. `HS` is never read as the exit taxiway: `ER HS` alone is refused with *"ER: 'HS' is the hold-short command, not an exit taxiway"*. |
| *(no exit ahead)* | A landing with no exit available rolls to a planned stop (short of the last exit's turn-in, else 300 ft before the runway end) and, as that stop begins, says *"unable to exit, request back-taxi to {twy}"* (the nearest exit behind it), also when every exit ahead is occupied, then waits; clear it with `TAXI <rwy> <twy>` to back-taxi along the runway. |
| `EL NODEL` / `ER NODEL` / `EXIT A3 NODEL` | Exit with auto-delete exemption |
| `ER W5 EXP` / `EL EXP` / `EXIT A3 EXP` | Exit **without delay** — clear the runway as fast as possible. Takes the earliest reachable exit (instead of the first comfortable one), braking harder (max-effort) to make it, then brakes at max effort to the hold-short stop after the turn-off. High-speed exits keep their higher turn-off speed. `EXP` combines with `NODEL` in any order. |
| `EXP` (standalone) | On a just-landed aircraft (rolling out or exiting), expedites the runway exit — same behavior as the `EXP` modifier above, without changing the assigned side/taxiway. It does not bring back an exit the pilot has already said "unable" to. |

A side and a taxiway can be combined: `ER D` exits right at taxiway D, and giving the two as a sequence (`ER ; EXIT D`) does the same — a bare `EXIT <taxiway>` after `EL`/`ER` keeps the standing side. The side given with `EL`/`ER` is never overridden: if that taxiway only exists on the other side of the runway, the pilot says *"unable D"* and takes the next exit ahead on the instructed side. A plain `EXIT D` with no side may still turn off on either side.

**Exit onto another runway.** `EXIT {runway}` (`EXIT 1L` on the SFO 28R rollout) turns off onto a runway that crosses the landing runway ahead. The landing runway, by either of its ends, is not such a target. Reach and `EXP` are judged as for a taxiway exit, and the turn is flown at the standard exit speed whatever its angle.

A bare number (`EXIT 4`, `EXIT 30`) is that runway when no taxiway of that name exists and one such runway crosses ahead. When both 1L and 1R do, `EXIT 1` changes nothing: the terminal reads `Unable, say runway: 1L or 1R` and the pilot says "say again, runway one left or one right?".

**Holding short after the exit.** During the rollout or runway exit, `HS {runway}` takes any runway the exit path crosses (`EXIT D, HS 28L`): the aircraft holds at that runway's bar, even with the auto pull-up setting off, and reads back *"hold short of runway two eight left"*. A later `EXIT` keeps the hold-short.

A runway that neither the exit path nor a stored taxi route crosses is refused `No match for HS {target} in taxi route`. With an `HS` set, `CROSS` pre-clears runways on the exit path up to the held one.

With no side given (by it or a standing `EL`/`ER`) the aircraft takes the ramp side: the default side its parking or class gives (below), or the only side that runway goes. The pilot reads the side back, *"left on runway one left"* (terminal `Left on runway 1L`, with "without delay" under `EXP`); that side is not kept as your instruction.

A side typed on this command (`EL 1L`, `ER 1L`) is strict. A side standing from an earlier `EL`/`ER` applies only if the runway goes that way; otherwise the aircraft takes the side it does go and reads that back (*"left on runway four"*).

**Onto the `LAHSO` runway.** `EXIT 1L`, `EL 1L` or `ER 1L` naming the hold-short runway authorizes entering it, not crossing it. Held after the stop, it ends the hold and the aircraft turns onto 1L, read back *"left on runway one left"* with no "holding short".

Rolling, in the landing or the runway exit, it is accepted when the turn can be made at the normal exit speed; otherwise the pilot says "Unable runway 1L" and the hold-short stays. One given before touchdown is honoured the same way once rolling.

The hold-short stays in force for every other exit, and stopped, crossing 1L still takes `CROSS`. A `TAXI` across 1L given after the `EXIT 1L` replaces it and is stored until `CROSS`. If the turn is given up and the aircraft can no longer stop short of the point, the clearance is void with the usual *unable to hold short* call.

A runway exit the pilot cannot take is answered with one of the lines below. Nothing is stored, so the rollout takes an ordinary exit.

| Pilot says (terminal) | When |
|---|---|
| `Unable runway 1L` | The aircraft cannot slow in time. On final, also a runway that crosses before the forecast touchdown. |
| `Unable, runway 1R behind` | The crossing is already behind an aircraft on the ground, in any phase, including held after a `LAHSO` stop. |
| `Unable, runway 10R does not cross runway 28R` | The runway does not cross the landing runway. |
| `Unable runway 1L: no room short of 28L` | The aircraft cannot stop with its tail clear of the landing runway and its nose short of the next one. |
| `Unable left on runway 1L` | The runway does not go to the side typed on the command. |

The last four are answered when you issue the command, on final as well as on the ground ("behind" only on the ground).

The aircraft stops with its tail past the landing runway's holding position marking and its nose short of the next runway's (28L), and holds there for taxi instructions. It reports *clear of runway 28R on runway 1L*. `CROSS 28L` then crosses 28L along 1L, read back *"cross runway two eight left at runway one left"* (terminal `cross runway 28L at runway 1L`).

**Changing the exit late.** An exit can be reassigned right up until the aircraft starts turning off — on final, during the rollout, and while it is rolling down the centerline toward the exit it has already picked. Once it is turning (or within about four seconds of the turn, which is also the point where it could no longer brake for a different one), the pilot replies *"Unable, already turning off at D"* and keeps the exit it is on.

Naming a taxiway that is ahead but too close to brake for gets *"unable B"*, and one with no connection ahead at all gets *"Unable, no B ahead"*, rather than a silent substitution, so a late change never quietly sends the aircraft somewhere you did not ask for. A re-assigned aircraft adds power back up to taxi speed to reach the new exit instead of crawling down the runway.

**An exit the pilot cannot make.** An assigned exit that would need harder braking than the pilot will use — firm braking (jet and turboprop 5 kts/s, piston 4), or max effort with `EXP` — is refused, never braked for.

During the rollout `EXIT W3` gets *"unable W3"* instead of a readback and the aircraft carries on with its own plan; an exit read back on final that the aircraft can no longer make (a long float) gets *"unable W3"* as soon as the pilot knows it, and the aircraft takes a later exit. Under `LAHSO`, an exit past the hold-short point gets *"unable W3"* too, while a taxiway with no connection ahead on the runway gets *"Unable, no W3 ahead"*.

The pilot says "unable" once, and does not use W3 for the rest of that landing: a bare `EXP` does not bring it back, only a new `EXIT W3` (judged afresh) does. If the aircraft ends up stopped on the runway with W3 still ahead, it may taxi forward to it rather than ask for a back-taxi.

An exit is judged with the expedite it will run under: `EXIT W3 EXP` at max effort; `EXIT W3` repeated while an `EXP` stands keeps braking at max effort; `EXIT W4` without `EXP` while an `EXP` stands is judged at the firm rate and, if accepted, drops the expedite.

When an exit is assigned (via `EL`, `ER`, or `EXIT`), the aircraft maintains a higher rollout speed and only decelerates when kinematically necessary to reach the exit at the correct turn-off speed. High-speed exits (≤45° from runway heading) target ~30 kts; standard 90° exits target ~15 kts. Without an assigned exit, aircraft decelerate uniformly to 20 kts.

With no `EL`/`ER`/`EXIT`, an arrival picks its exit side in this order: toward where it parks when its flight-plan remarks name a gate or parking area (`REM /V/ GATE F14`, `/V/ PARKING SIGNATURE, 28R`, or a bare `/V/ F14` when the layout has a stand F14; a gate works at any airport with a ground layout, an area name needs the airport's `parkingAreas`, and parking within 250 ft of the extended centreline gives no side); else the side its facility sets for its class on that runway end (only SFO 28R has one: cargo, registration callsigns and listed bizjets exit right); else YAAT's own choice.

A side picked from the remarks or the class is kept: the aircraft slows for a 90° exit on that side rather than switching sides for a high-speed exit, and falls back to the other side only when no exit on its side is reachable.

The turn onto the exit keeps the braking the rollout chose it with, and the aircraft then stops at the hold-short at its normal taxi braking. Adding `EXP` ("without delay") raises the braking limit to a max-effort rate (jet ~7.5 kts/s vs the normal firm 5 kts/s; a piston 4.5 vs 4.0) so the pilot takes the earliest reachable exit and brakes at max effort all the way to the hold-short stop — reducing runway occupancy at the cost of a firmer rollout.

**TAXI or TAXIAUTO on the landing rollout.** Either command is accepted while the aircraft rolls out, and does the work of an `EXIT` plus the taxi: the route's first taxiway is the exit, judged at the firm braking rate, and the aircraft rolls from the exit into the route with no "clear of the runway" call. The strip and status "via" text, the route overlay and the next-crossing `CROSS` show the route from the moment it is accepted.

- The pilot reads the exit back ahead of the taxi: `TAXI J C B W RWY 30` is answered "exit right at J, taxi to runway 30 via C B W". The exit taxiway is left out of the taxi clause only at its leading position.
- `TAXI … EXP` / `TAXIAUTO … EXP` judge the exit at the max-effort braking rate and pick from the exits that limit makes. Under a standing `EXIT x EXP`, a `TAXI`/`TAXIAUTO` without `EXP` lists at that limit too and flies its pick with the exit expedite on.
- `TAXIAUTO` goes via the first exit the aircraft can make on either side. Re-crossing the landing runway is allowed (OAK 28R's left exit needs a back-taxi across 28L).
- A `TAXI` whose first taxiway does not touch the runway is resolved from the exits ahead: the first exit whose taxiway reaches that taxiway directly. The exits on the side of a standing `EL`/`ER` are tried first, then those on the side of the route, nearest first within each.
- A bare `EL`/`ER` on the side of the exit the `TAXI` implied, given while the route still waits, confirms that exit and keeps the route. Any other exit instruction is its own: one naming another taxiway drops the stored route.
- `GIVEWAY` is accepted once the `TAXI` stored a route. It waits: it never slows or stops the aircraft on its landing runway, and takes effect once the aircraft is taxiing.
- An exit too close to make gets *"unable {twy}."*, one already passed *"Unable, no {twy} ahead"*, and a route that stays on the landing runway is refused. A `TAXI` no exit joins gets *"unable {twy}."*. An exit whose taxiway crosses another runway's hold-short bar before reaching the route does not join it: `TAXIAUTO` tries the next exit, and a route still unreached when the exit completes is dropped with *"unable {twy}."*.
- With scenario auto-cross on (All runways, or Inactive runways only for the runways outside the active list), the runway crossings of the stored route are cleared, the landing runway's own re-crossing among them; an `HS` of a runway still holds it.
- The stored route is dropped by a go-around (a `CROSS` is then refused), by an exit that is given up or replaced by an `EXIT` naming another taxiway, and when the aircraft stops with no exit ahead.

**Occupied-runway advisories (7110.65 3-9-4).**

At airports without a full safety logic system, clearing an aircraft for a full-stop, touch-and-go, stop-and-go, low approach, or option while another aircraft is **holding in position or taxiing to line up** on the same runway draws an amber RPO warning naming the traffic — and the reverse: authorizing `LUAW` while an aircraft already holds one of those clearances (`CLAND`/`COPT`/`TG`/`SG`/`LA`/`LAHSO`/`CLANDF`, active or pre-issued) for that runway warns too.

The clearance itself always goes through — this is a mentor reminder, not enforcement. A departure that has **started its takeoff roll** no longer triggers it, and `CTO` with an arrival cleared to land never does (ordinary anticipated separation).

The advisory is suppressed at airports whose vNAS ARTCC config carries an ASDE-X safety-logic runway configuration with Safety Logic live (e.g. SFO) — there CRC's ASDE-X Safety Logic models the incursion itself. While the facility runs LIMITED, or no runway configuration is live, the advisory fires as at any non-ASDE-X airport.

A second `LUAW` on a runway that already has an aircraft holding in position (either end) warns everywhere: 7110.65 3-9-4.h forbids simultaneous line-up-and-wait on the same runway between sunrise and sunset unless the local assist/local monitor position is staffed.

`CTO` issued while another aircraft is **holding in position on that runway without its own takeoff clearance** also warns everywhere (7110.65 3-9-6 same-runway separation): an aircraft already lining up additionally will not taxi through the traffic — it stops behind the occupant and continues once the runway is clear.

**After a clearance is taken back.** In a solo room, once `CTOC`, `HS` or `HOLD` has taken back a line-up or takeoff clearance, the simulated tower does not clear the aircraft again, neither does a release, and a VFR departure at a field with no tower does not go by itself. That lasts until a `RES`, `LUAW`, `CTO`, `CTOPP` or new taxi is carried out; a later `REL` or `CT` does not count.

At the departure runway's hold line `RES` is then accepted: it ends a `HOLD`, the response is `Resume, holding short of runway 28R`, the pilot reads back the hold short and the aircraft stays there. A lined-up aircraft is still refused `RES`; give it `CTO`. In an RPO room, or when nothing was taken back, `RES` is refused there as usual.

**Refused takeoff clearance.** A pilot cleared for takeoff before it has left its departure bar refuses it for traffic that blocks the runway or is coming toward it and that it notices, from full length and intersections alike.

Arrivals on final and opposite-direction traffic in the air are always noticed; other aircraft by their size, what they do, their distance and the visibility ([USER_GUIDE.md](USER_GUIDE.md#warnings), "What a pilot notices"). The simulated and AI Tower count all of it. It says only "unable" and where the traffic is (the nearest, if several), with no readback of the clearance, and holds short without one; give `CTO` again once the traffic has gone.

- "unable, traffic on final": an arrival within about 30 seconds of the threshold, where it would go around at once, that has yet to pass the departing aircraft (one landing to hold short beyond it counts until it is down).
- "unable, opposite direction traffic": a departure or go-around in the air, coming from the other end. One told to hold counts until it has passed, turned away or left the centreline.
- "unable, traffic on the runway": everything else. That is an aircraft lined up and not yet rolling, or standing on the runway, ahead (unless it can line up ahead of it).

  It is also one taking off or landing that is rolling toward it, from the other end or from behind; one climbing out over it from behind; any aircraft taxiing along the runway, except one behind it moving away; one braking after a rejected takeoff; a stop-and-go ahead before its second roll; a landing rollout ahead that will hold short; and a helicopter low over the runway that comes toward it, or ahead of it hovers, lands or air-taxies along the runway.

A leader rolling ahead, a landing rollout or touch-and-go ahead that is moving away, and an aircraft crossing the runway do not stop it.

A `CTO` stored during the taxi is refused as the aircraft nears the bar, and it stops there. This does not depend on the automatic rejected takeoff setting. `LUAW` is never refused.

Where you work Tower the pilot's takeoff request opens again, with a ready call 120 seconds later (one refused while taxiing makes the ordinary ready call at the bar). In an RPO room it repeats "tower, holding short runway 28R, ready for departure." at its departure bar every 120 seconds until `CTO`, `LUAW`, a new taxi, `HOLD`, `CROSS`, or somebody answering for Tower.

The simulated tower clears it again in its turn, with the refused clearance's heading, circuit, exit and altitude unless that clearance was for another runway.

After a refusal at a crossing bar the aircraft departs from the runway it was taxiing to.

A pilot who declines lined up, before the takeoff roll begins ("unable, traffic on the runway"), stands on the runway without a clearance until given `CTO` again. The simulated tower does that once the runway is free and its usual delay has run from the refusal, with the same departure and altitude.

**Rolling clearance while still taxiing.**

`CTO` / `LUAW` issued while the aircraft is still taxiing to its destination runway — including while it is crossing another runway on the way there — is stored and applied when the taxi route reaches that runway: the destination hold-short (and any remaining crossings of the same runway) is pre-cleared, and with a `CTO` in hand the aircraft rolls straight through the line-up without stopping (Super/Heavy still make a standing-start takeoff per 7110.65 §3-9-5.3).

**A runway still to cross.** A `CTO` given while the route still has a runway to cross before the departure runway (7110.65 3-9-10.d) is taken as before. An RPO room shows an amber line such as `runway 28R still to cross — …(7110.65 3-9-10.d)`; Solo Training puts a finding in the [Session Report](SOLO_TRAINING.md#session-report) instead. A crossing already cleared counts until the aircraft is across.

Exempt: a `CROSS` of that runway in the same line (bare `CROSS` covers the first one), `LUAW`, an intersection departure at the runway it is held at, an aircraft lining up or lined up, a conditional `CTO` (`AT`, `LV`), AI controller and preset clearances, and an instructor's clearance in a solo room.

**`CTO` or `LUAW` while holding short of a taxiway** (`TAXI D C HS E RWY 28R`, the aircraft held short of E) is an implicit taxi onto that taxiway for an **intersection departure**: the aircraft is re-cleared `TAXI E RWY 28R`, taxis to the runway's hold line on E, lines up there, and with a `CTO` departs from there. The readback names the intersection ("cleared for takeoff runway 28R at echo", "line up and wait runway 28R at echo"); a `CTO` given at a hold short of a runway the route crosses reads back "at {taxiway}" the same way when that taxiway is an intersection departure point; a `CTO` given later to the aircraft lined up that way names it too.

The implicit taxi is judged with the room's traffic and active runways, as a typed `TAXI` is, but pre-clears no runway crossing. If an aircraft stands still on the way to the runway's hold line, on E or a taxiway beyond it, the clearance is refused at once: the pilot answers "unable, traffic on E" (the taxiway the traffic stands on), nothing moves, and the clearance is issued again once the way is clear.

`EXP` and a commanded taxi speed carry into that taxi (`LUAW WD` is "without delay", and its readback says so when the aircraft moves), and the runway-occupancy warning fires as for any `CTO` or `LUAW` that puts the aircraft on the runway. A `LUAW` to an aircraft with no assigned runway does not start this taxi. When E does not reach the assigned runway, or a `CTO` finds no assigned runway, it stays held and the clearance is stored on its route ("cleared for takeoff runway 28R, holding short of E", "line up and wait runway 28R, holding short of E"); `RES` or a new `TAXI` moves it on. When the route from E reaches the runway at another entry, the aircraft lines up and departs from that entry and the readback does not say "at".

#### CTO Departure Modifiers

All CTO modifiers accept an optional altitude suffix using the same format as CM/DM (see [Altitude Arguments](#altitude-arguments)) — except that on the closed-traffic modifiers `MLT`/`MRT` the first token competes with the runway slot: a 1–2 digit token there is a runway, so an altitude given without a runway needs three or more digits (`CTO MLT 015`); after a runway the shorthand works as usual (`CTO MLT 28R 15`).

A bare three-digit number (001-360) without a modifier prefix is a heading: `CTO 270` = fly heading 270, `CTO 270 050` = fly heading 270, climb to 5,000 ft. A one- or two-digit token is a runway (below), so `CTO 28 330` is runway 28, heading 330, and a heading below 100 keeps its leading zero (`CTO 090`).

`CTO [runway] [modifier] [altitude] [CWT] [IMM|WD|ND]` names the runway the clearance is for (7110.65 3-9-10.d/.e), e.g. `CTO 28L`, `CTO 33 IMM`, `CTO 28L MRD`, `CTO 4` (runway 04). The runway is the first argument only: a 1-2 digit token (01-36) with an optional L/C/R. There is no `RWY` keyword: `CTO RWY 28L`, or a `RWY` anywhere in the clearance, is refused ("CTO does not understand '…'"), and the `RWY 28L CTO` alias is gone. `LUAW` takes a runway the same way (`LUAW 28L`).

Speech "runway {rwy} cleared for takeoff", "runway {rwy} clear for takeoff", "cleared for takeoff runway {rwy}", "runway {rwy} at {taxiway}, cleared for takeoff" (3-9-10.b) and "runway {rwy} full length, cleared for takeoff" (3-9-10.c) become `CTO {rwy}`; the `LUAW` forms ("runway {rwy} line up and wait", "… at {taxiway}" 3-9-4.m, "… full length" 3-9-4.n) become `LUAW {rwy}`.

Where the aircraft is decides what the named runway does:

- **Holding short of a taxiway** (`CTO` and `LUAW` alike). If the taxiway reaches the named runway's hold line without crossing another runway, the aircraft departs that runway from that taxiway: the runway becomes the assigned runway and the pilot reads back "cleared for takeoff runway 33 at K". If it reaches the runway only by crossing another runway, the pilot says "unable, need to cross runway {rwy}, holding short of {taxiway}" and nothing changes. If the taxiway never reaches the named runway, the pilot asks "confirm runway {x}? we're holding short of {taxiway} for {assigned}" (no "for …" when no runway is assigned) and the aircraft stays held; the same question answers a taxi that cannot be worked out. A runway the airport lacks is refused with "Unknown runway {x}".
- **Holding short of a runway crossed on the way to the assigned runway.** Naming the runway held short of (either end) departs it from there. Naming the assigned runway beyond (either end) gets "unable, need to cross runway {held}" and nothing changes. Any other runway gets "confirm runway {x}? we're holding short of runway {held} for {assigned}". The runway held short of is named by its active end, else the nearer end. A bare `CTO`, `CTOMLT` or `LUAW` is judged as one naming the assigned runway: it gets "unable, need to cross runway {held}" and nothing changes, and `CROSS 28R, CTO` crosses and departs the assigned runway. With no assigned runway a bare clearance departs the runway held short of, as does one that names it; a crossing hold re-armed with `HS` answers alike.
- **Lined up, holding short of a runway, or taxiing.** A runway that is the same runway end as the assigned runway (else the one held short of, else the taxi route's destination, else the one lined up on) is a plain `CTO`. A different runway gets "confirm runway {x}? we're {lined up on|holding short of|taxiing to} runway {reference}" and nothing changes.

A bare `CTO`, `CTOPP` or `LUAW` that succeeds gives an IFR departure on a SID the altitude the SID transition's own vTDLS defaults give (the SID is found in the facility's SID list or any ops config; the transition is matched on the route token after the SID by first route point, then name, else the first). "CLIMB VIA SID EXC MAINT X" puts a climb via in force from takeoff with top X (as `CVIA` X); a plain "CLIMB VIA SID" climbs via to the SID's published top; otherwise the default initial altitude is a maintain (a "- - - -" placeholder is no value) held until you issue a climb (`CM`). With none of these the aircraft gets no altitude, and `CTO` or `CTOPP` (not `LUAW`) warns the instructor `no initial altitude for {callsign}; assign one` when the filed SID is in navdata. The facility's initial-altitude dropdown never takes part, and a hover `CTOPP` stores nothing. A `CTO` with an altitude, a `CM` before the `CTO`, or a `CVIA` given on the ground wins over the defaults; a `CTO` with an altitude after a `LUAW`'s climb via ends the climb via. A speed or crossing given on the ground survives the climb via. A refused clearance changes nothing. VFR departures are unaffected.

**Obstacle departure procedures (`CTO ODP{runway}`, `CTO VCOA{runway}`).** The runway is part of the token, with no space: `ODP30`, `VCOA28R`. A leading runway argument must be the same runway (`CTO 28L ODP28L`); another is refused `CTO names runway 28L and the obstacle departure of runway 30`. The aircraft flies an obstacle departure procedure only on these two forms: no other `CTO` form, and no SID, ever does.

The procedures are the FAA's textual ones, coded into the ARTCC sidecars under `Odps/` ([ARTCC_CUSTOMIZATION.md](ARTCC_CUSTOMIZATION.md)); an airport with no file has none. `ODP{runway}` takes an optional three-digit heading, accepted only where the procedure climbs on an assigned heading or a range of headings (then it is required, and must lie in the range, or in a heading the procedure's climb gradient opens that the type can climb), and an optional altitude. Where the procedure needs no heading, a three-digit argument is read as the altitude, through the altitude parser (up to three digits are hundreds of feet, four or more are feet): `ODP29L 080` climbs and maintains 8,000, and with a heading too the heading comes first (`ODP14 120 050`). A heading-less ODP given both a three-digit argument and an altitude is refused (`assigns no heading, so 080 is the altitude: 5,000 is one too many`). `VCOA{runway}` takes an optional altitude.

`TL` or `TR` (any case) may follow the procedure token, before the heading and altitude: `CTO ODP32 TL`, `CTO ODP27 TL 200 5000`, `CTO VCOA13 TR`. It is the controller's turn direction and governs only where the procedure leaves the turn open: a published turn (a direct-to-fix leg's "climbing left turn direct", a range of headings' turn, the assigned heading's turn, the turn onto course) is flown as published and a contradicting `TL`/`TR` is refused. A procedure that bars one direction (`turn_not_authorised`) is flown the other way, and refuses that direction. Where the procedure says either way (`turn_either`) the controller's turn is flown, else the aircraft turns the way the procedure does not bar, else the shorter way. The turn is flown on the range's leg, the first direct-to-fix leg, or the turn onto course; a VCOA's climbing turns follow it. A published turn on a direct-to-fix leg, ODP or charted SID, is flown that way when it is 270 degrees or less, else the shorter way.

The pilot reads back `obstacle departure procedure`, with `, heading 330` when one was given and `, flying the YUBBA1 departure` for a procedure that refers to a published departure (which is then flown as if assigned). A VCOA reads back `climb in visual conditions over the airport, remain within 3 miles of MER during the climb`, the miles being the published remain-within distance, else the published VCOA visibility (VBG 30 reads `remain within 4 miles`, SVW 17 and UTO 7 `remain within 3 miles`). Given a turn, the readback leads with it and drops the procedure words: `turn left heading 270, runway 32, cleared for takeoff` (`turn right, runway 13 at E, cleared for takeoff, remain within 3 miles of MER during the climb` for a VCOA), and keeps a VCOA's remain-within limit and the altitude.

- **What the pilot flies.** The coded legs, as path terminators (headings, courses, direct-to-fix and course-to-fix legs), then a turn on course and the filed route after the last leg. A crossing the procedure publishes is kept, and an altitude that is the MEA or MCA of the route is resolved from the filed route's airway. A crossing "at or above the MEA/MCA" resolves by the leg MEA rule: the airway MEA toward the next filed fix, else the altitude the clearance gives, else the MVA. An assigned altitude raises a published climb hold at the fix to it (`CTO ODP17 110` makes a hold at MOG climb to 11,000). Where the route leaves the procedure's MEA/MCA fix by no airway (a direct route), the climb is the assigned altitude when one is given, else the MVA at that fix (on the departure airport's own MVA chart) rounded up to the next 1,000 feet; a VCOA's legs take the same fallback. When the rounded MVA is what is flown, the RPO gets the amber warning `no MEA/MCA known for the route from {fix}; climbing to {alt}, the MVA {mva} rounded up; CM to change the climb`.
- **An airway intercept.** A leg that intercepts an airway (as at KOAK, where the climb flies to the airway) is resolved when the clearance is sent: the pilot flies the heading before it until it meets the first segment of the airway ahead, then follows the airway course (a published course-to-fix into a fix on the airway gets that airway course). The direction along the airway is the filed route's airway when the route files it, else, when the segment lies 75 to 105 degrees from the intercept heading, the direction nearer the course to the first filed fix the aircraft has not passed, else the 90-degree rule. An airway leg that an earlier leg has already made unnecessary, because that leg reaches its altitude, is left out (KMIT westbound). An intercept the clearance cannot resolve (no airway segment ahead of the heading, say) is refused `needs an airway intercept, which YAAT does not fly yet`. In flight the heading leg gives up when the aircraft is still short of the airway 25 NM from the runway end, logging a warning, rather than after a fixed time; it does so for a radial-line intercept too.
- **A climb in a holding pattern.** Flown at the procedure's fix: the standard entry for the side the aircraft arrives from, then it leaves on the first crossing of the fix at or above the exit altitude, or goes straight on when it reaches the fix already that high. Below 10,000 feet it stays at 250 knots, above it at no more than 310 knots or the charted maximum.
- **A VCOA.** Climbing turns centred on the airport, toward the on-course side (else left), inside the published remain-within distance, else 0.869 nautical miles per statute mile of the published VCOA visibility, banking no more than 30°: it flies wider rather than steeper. A turbine type whose fit speed is below its climb speed is held from liftoff to the speed that fits (never below its minimum departure speed, less the steady wind then at the aircraft) until it reaches the VCOA's altitude (an E75L at 12N 21 flies 156 KIAS in still air); a piston is not slowed. A climb the wind carries outside the limit is logged once, with no pilot call. At the published altitude it crosses the airport, on the published crossing direction (within 45°) where there is one, then flies the VCOA's own legs or goes on course.

  A VCOA published over a navaid or fix (BVU, MHV, SBS, BTM, PHNY) climbs over the airport the same way, then crosses the named navaid or fix at or above the VCOA altitude on the published course, positioning first when the fix is off that course. BKE and CVO are unchanged, the navaid being on the field.
  A VCOA with branches flies the one for the filed route's course of flight, measured from the branch anchor (the fix the shared legs end at, else the airport) to the first filed fix after it, else to the destination: a branch named by a sector (`radials 214 CW 296`, `bearings 150° CW 340°`) or a direction word matches by that course, a branch named by an airway (`V235 and V21 southbound`) by the airway the filed route leaves the anchor by, and "all other aircraft" is the fallback. A course on the end shared by two sectors takes the branch that holds over the one that climbs on course. A sector-altitudes note climbs the VCOA's hold at its fix to the altitude of the sector holding the bearing to the next filed fix, as in a clause (TTD runways 7 and 25 fly the BTG hold under `CTO ODP` the same way).
- **Cancelling it.** A heading, a turn or a `DCT` takes the aircraft off the procedure and it turns from present position. So does `OC` during a climb hold or the VCOA orbit, since the aircraft is not on course there; on the other legs a bare `OC` keeps the legs and the route after them. An altitude or speed command is additive and the procedure keeps flying. A heading or direct also ends the procedure's speed limit (below).
- **Speed limits.** The legs' published speed limits are flown as a speed ceiling from liftoff (takeoff, initial climb, then the procedure) until the aircraft is established on the leg (on a leg flown along a navaid's radial, within 10 degrees and 0.5 NM of the line), at the limit's altitude, at the climb hold's exit altitude or at the leg's end, then it accelerates back to its normal speed.
  - It slows early for a later leg's lower limit (an in-hold limit from 3 minutes before the hold fix).
  - `SPD` above the limit in force is refused `Unable, departure procedure speed limit {limit} knots`; `SPD` at or below it is flown and outlives the limit; `SPDN` and `SPEEDF` override it.
  - A `CFIX` speed above a limit is refused with the same text where the limit applies at the crossing fix: any fix in the airborne takeoff or an initial climb with no route queued; on the procedure, a speed above the lowest limit still held from the active leg up to the fix's leg, and the leg after the fix when its lower limit is in force on arrival (the aircraft slows to it before the fix; an ended limit, such as an altitude limit the aircraft is above or one a heading cancelled, does not count). A 90-knot in-hold limit on the leg after a fix refuses `CFIX OSI 051 120` below the hold exit altitude and accepts it at or above.
  - A fix on the route after the procedure is accepted, and the held ceiling caps the speed until the limit releases.
  - In a typed compound block an earlier command that releases the limit (`H270, SPD 115`, `H270, CFIX SFO 034 115`) clears the later speed, as it does when the block is queued.
  - The refusal names the limit that binds.
- **Refusals** go to the instructor/RPO and name the runway and airport, in this order of kind:
  - No procedure coded for the airport or runway (`No obstacle departure procedure is coded for runway 30 at MER`; `No VCOA is published for runway 28R at …`), a clause not fully coded (`is not fully coded`, with the FAA text), a runway the procedure does not authorise departures from.
  - A feature YAAT does not fly yet (`needs … which YAAT does not fly yet`). For `CTO ODP`: a choice between procedures for the runway, a hold for further clearance (`HF`/`HM` legs), crossing altitudes by radial sector (a note whose fix has no climb hold, as BFL's), a conditional climb (a conditional note with no climb hold to fly it as), a branch YAAT cannot read (a group whose condition no rule reads, quoted), an airway intercept the clearance cannot resolve, and a speed limit YAAT cannot read (below). For `CTO VCOA`: a hold for further clearance, a branch YAAT cannot read (a `branch` or `on_course_when` note whose condition names no sector, direction or airway, quoted; an `applies_to_courses` or `legs_for_other_courses` note), crossing altitudes by radial sector where the note's fix has no climb hold, an airway intercept (a VCOA's airway legs are never resolved), a conditional climb with no climb hold, a fix the VCOA crosses that YAAT cannot find (`The runway {r} VCOA at {apt} crosses {ident}, which YAAT cannot find in its navigation data`), a crossing in no published direction (`needs a crossing of {ident} in no published direction`), and a route no branch of the VCOA serves (`The runway {r} VCOA at {apt} has no branch for the filed route`). A filed charted obstacle departure that is not this runway's is refused too.
  - A leg naming a fix or navaid the navigation data lacks: `The runway {r} obstacle departure at {apt} names {fix}, which YAAT cannot find in its navigation data`.
  - A turn the procedure contradicts: `Unable right turn, right turns not authorized on the runway 32 departure at KMRY` (a barred turn), `Unable right turn, the runway 32 obstacle departure at KMRY turns left` (a published turn the other way), `Unable left turn, the runway 32 obstacle departure at KMRY flies the {SID} departure` (a referral), and `Unable left turn, the runway 32 obstacle departure at KMRY has no turn to choose` (no heading range, direct-to-fix leg or turn onto course to put it on).
  - A crossing the type's climb misses: `Unable to cross {fix} at or above {alt} on the runway {r} obstacle departure at {airport}`, when the type's predicted still-air climb reaches the crossing fix below the crossing altitude and no climb hold is published there, or when a published climb hold at the fix would have to climb above the type's ceiling. The prediction starts at 35 ft over the departure end, flies runway heading to 400 ft above it, then the legs (published turns as the sim flies them) at the type's own climb rate and initial climb speed under any leg speed limit, up to the type's ceiling. A path with a leg it cannot model (`VM`, `FM`, `CR`, `VR`, a VCOA's climb over the airport, a heading range) is accepted unjudged.
  - A climb gradient the type misses: a heading outside a heading range's own range is accepted where the procedure publishes a climb gradient for it (for those headings or `all other courses`) and the type's still-air climb meets it, else refused `Unable heading {hhh}, we can't make {N} feet per mile to {alt} on the runway {r} obstacle departure at {airport}`; a gradient for every departure the type falls below is refused `Unable {N} feet per mile to {alt} on the runway {r} obstacle departure at {airport}`. A filed route whose course of flight matches no published branch is flown when the procedure's climb gradient covers that course and the type meets it (straight onto the filed route, no procedure legs; refused with the gradient refusal when it does not), else after the procedure's shared initial legs when it has any, else refused `no branch for the filed route`; a route that gives no course of flight stays refused. The climb is judged along the flown track against a line from the departure end's elevation plus 35 ft at {N} feet per nautical mile, with no margin; a noise abatement gradient is never judged. A heading so opened flies as a plain vectored heading (no altitude, no speed limit, not ending on course; it turns the way you gave, else opposite a barred turn, else the shorter way), not the range's published turn and altitude.
  - A climb in a hold a jet may not make: where the procedure bars a climb in the hold to turbojets (LVS 32), a jet predicted to reach the hold's fix below the hold altitude is refused `Unable the runway {r} obstacle departure at {airport}, climb in hold not authorized for jets`.
  - A minimum altitude the filed route does not give and no MVA covers (`climbs to the MEA at … and no MEA is known for the filed route`; this includes a procedure or VCOA that climbs to the MEA of the route, whose MEA at its last fix is a floor for the assigned or filed altitude), and the heading rules (`needs an initial heading`, `outside the … obstacle departure`, `assigns no heading`).
  - An assigned altitude below the climb (`climbs to 2,200; climb and maintain 1,500 is below it`) or, with none assigned, a filed altitude below it; a VFR or SVFR aircraft (`CTO ODP is an IFR departure procedure; the aircraft is VFR`).
  - A published speed limit on the flown path below the type's minimum departure speed, a V2+10 floor (`The runway 8 obstacle departure at KIZA limits the speed to 150 KIAS, below the B738's minimum departure speed of 159 KIAS`; a VCOA reads `The runway 28R VCOA at MER limits ...`), or one whose end YAAT cannot read (`needs a speed limit YAAT cannot read ("{until}"), which YAAT does not fly yet`).
  - For a VCOA, no published VCOA minimums, and the departure airport's own weather below them (`needs a ceiling of 2,200 and visibility 3 miles for the climb in visual conditions; MER reports ceiling 1,500, visibility 10 miles`), judged once when the clearance is sent and not at all when the airport has no METAR.
  - For a VCOA, a type that cannot remain within the published remain-within distance of the airport, else 0.869 nautical miles per statute mile of the VCOA visibility at its minimum departure speed, flying the orbit at 30 degrees of bank at the VCOA altitude: in still air `The runway 28R VCOA at MER: unable VCOA, the {type} cannot remain within 3 miles of MER at its minimum departure speed of {floor} KIAS`, and when it fits in still air but not with the METAR's wind, judged when the clearance is sent (`CTO` only, not the flyout), `...unable to remain within 3 miles of MER with the wind, {wind} knots`.

The Cleared for takeoff flyout offers an `ODP` or `VCOA` row only where the sim would accept the command, the crossing refusal included.

Append `CWT` after any CTO form to include "caution wake turbulence" in the takeoff clearance and record wake-advisory proof: `CTO CWT`, `CTO 270 CWT`, `CTO DCT SUNOL CWT`.

Append `IMM` (or its interchangeable aliases `WD` / `ND`) after any CTO form for a **cleared for immediate takeoff** (AIM 4-4-13): the pilot taxis briskly onto the runway and begins the takeoff roll without stopping at the centerline — useful to fit a departure in ahead of an arrival. `CTO IMM`, `CTO RT270 IMM`, `CTO IMM CWT`.

The same modifier on `LUAW` (`LUAW WD`) gives a "line up and wait, without delay": the aircraft taxis briskly onto the runway but still stops and holds at the centerline. Super/Heavy aircraft still make a standing-start (non-rolling) takeoff per 7110.65 §3-9-5.3, and, like every ground expedite, get no taxi speed increase (7110.65 §3-7-3.a), so `IMM` changes nothing about their taxi onto the runway or their takeoff start.

**IFR aircraft** can use bare `CTO` (default SID/route departure), `CTO` with a numeric heading (`CTO 270`, `CTO H270`, `CTO RH270`, etc.), or `CTO RH` / `MRH` / `MSO` (runway heading — holds runway heading and awaits vectors, suppressing the SID; routinely issued to IFR departures; `MSO` reads back "straight-out departure", the others "fly runway heading").

Pattern-exit and other runway-relative modifiers (`MRC`, `MRD`, `MR{N}`, `OC`, `MLT`, `DCT`, etc.) are VFR-only — dispatch rejects them with a message naming the IFR restriction so the controller can reissue with a vector or let the SID run.

An IFR aircraft given `CTO RH` (or vectored off its SID) **rejoins** its filed SID when issued `DCT <SID fix>` followed by `CVIA` (climb via), which self-activates the filed SID and overlays its published crossing restrictions (see [Navigation Commands](#navigation-commands)).

After liftoff most assigned departure turns (`MR{N}`/`ML{N}`, `H{N}`, `RH{N}`, `DCT`, `OC`) are **deferred** to InitialClimbPhase. The aircraft holds runway heading until it reaches the minimum safe altitude — 400 ft above field elevation for IFR (TERPS criterion: AIM 5-2-9.e.1 / 7110.65 5-8-3, no turns below 400 ft AGL and no lateral past-DER requirement), or pattern altitude − 300 ft **and** past the departure end of runway for VFR (AIM 4-3-2) — then makes the single relative turn.

The named **pattern-exit departures** (`MRC`/`MRD`/`MLC`/`MLD`) instead fly the actual traffic pattern: a crosswind departure flies the upwind and turns crosswind; a downwind departure flies upwind, crosswind, and downwind. The aircraft then rolls out on the exit-leg heading and departs the area, climbing continuously toward its assigned/filed altitude (it does **not** level at pattern altitude). A later `CM`/`DM` replaces only that departure climb target: the pattern altitude and the crosswind turn point (pattern altitude less 300 ft) are left alone, so the turn still happens and a queued `DCT` follows. A `CM` below the turn altitude levels there and turns once past the departure end. After closed traffic (`MLT`/`MRT`) or in the pattern, `CM` still sets the pattern altitude.

**A direct beside a takeoff clearance.** `CTO, DCTF SUNOL` and `CTO, DCT A B C` clear the aircraft for takeoff and fly the direct at the departure turn gate (shown "after the departure turn"): IFR 400 ft above the field; VFR past the departure end and within 300 ft of pattern altitude (AIM 4-3-3, FIG 4-3-2 Key); or, when the initial climb levels under the gate, at the end of that climb (VFR also past the departure end).

A pattern-exit departure (`MRC`/`MLC`/`MRD`/`MLD`) with any direct flies the exit and then the direct. Closed traffic with a direct, and any other assigned departure with a direct (heading, relative turn, direct, runway heading, on course), is refused: `unable force direct SUNOL: the takeoff clearance already assigns <departure>`. `CTO, FH E` (a cardinal heading) is refused; give a numbered heading.

If the aircraft is no longer cleared for takeoff before the direct fires (`CTOC`, a rejected takeoff, a helicopter cancelled into a hover), the direct and the rest of its transmission are dropped: `{callsign} {source}: unable — no longer cleared for takeoff — rest of transmission discarded: {rest}`. A block waiting on `OTG` that the aircraft can no longer satisfy (a full-stop landing) is dropped with the same "rest of transmission discarded" wording. A pattern exit replaced before it completes (MLT/MRT, a pattern entry, a vector) drops the direct behind it with `{callsign} {source}: unable — the pattern exit was cancelled`.

Because these build real pattern legs, `EXT` / `EXT UPWIND` / `EXT CROSSWIND` work on them — e.g. "extend upwind" delays the crosswind turn for spacing. (`MR90`/`MR180` remain single relative turns; use the named `MRC`/`MRD` tokens for pattern departures.)

For a **radar-vectors SID** (e.g. NIMI6 off KOAK), the published departure heading is read from CIFP and held after liftoff. The filed route is picked up 5 seconds after the pilot is sent to a radar position (`CT` or `FCA`; an approach, departure or center position, or any position that is not tower, ground or delivery). A handoff (`HO`) alone, or a `CT` to a tower, ground or delivery position, keeps the heading.

If that published heading can't be resolved from the current FAA CIFP cycle — for example the procedure was renamed and is briefly absent from the cycle's data — the aircraft holds **runway heading** and awaits vectors instead of turning direct to the first enroute fix (FAA 7110.65 5-8-2). When a recently-superseded CIFP cycle is still cached, the published heading is recovered from it.

The "VFR only" modifiers below are subject to [VFR commands for IFR aircraft](#vfr-commands-for-ifr-aircraft):
an IFR departure gets them only when that setting is **All VFR commands**. Otherwise an IFR departure
accepts a bare `CTO`, `CTO` with an assigned heading, or `CTO RH`.

| Modifier | Departure type | VFR/IFR |
|----------|----------------|---------|
| *(none)* | Default departure — VFR: runway heading; IFR: navigates filed route ([SID](#glossary) expansion) | Both |
| `{N}` | Bare heading (1-360) — fly heading N (shortest turn) | Both |
| `H{N}` | Fly heading N (shortest turn) | Both |
| `RH{N}` / `RT{N}` | Turn right heading N | Both |
| `LH{N}` / `LT{N}` | Turn left heading N | Both |
| `MRH` / `MSO` / `RH` | Fly runway heading (straight out — holds runway heading, awaits vectors; suppresses the SID for IFR); on a `CTO`, `MSO` reads back "straight-out departure", `MRH` and `RH` "fly runway heading" | Both |
| `MRC` / `MLC` | Right/left **crosswind departure** — fly upwind, turn crosswind, then depart on the crosswind heading | VFR only |
| `MRD` / `MLD` | Right/left **downwind departure** — fly upwind, crosswind, downwind, then depart on the downwind heading | VFR only |
| `MR{N}` / `ML{N}` | Right/left turn of N degrees (1-359) from runway heading (single relative turn, not a pattern) | VFR only |
| `OC` | On course — navigate direct to destination airport | Both |
| `DCT {fix}` | Direct to named fix | Both |
| `TLDCT {fix}` | Turn left direct to named fix | Both |
| `TRDCT {fix}` | Turn right direct to named fix | Both |
| `MRT` / `MLT` | Make right/left closed traffic (enter pattern). Refused on the ground before a takeoff clearance (use `CTO MLT`) | VFR only |
| `MRT {rwy}` / `MLT {rwy}` | Cross-runway closed traffic (pattern for a different runway). Cancels any landing clearance held for the old runway | VFR only |
| `MRT [rwy] [alt]` / `MLT [rwy] [alt]` | Closed traffic with optional altitude override (e.g., `CTO MLT 28R 15` = left traffic 28R at 1,500 ft; `CTO MLT 33` = left traffic runway 33; `CTO MLT 015` = current runway at 1,500 ft). In the first slot a 1–2 digit token (with an optional L/C/R) is a runway, so a pattern altitude given alone needs three or more digits (`MLT 015` = 1,500 ft, `MLT 15` = runway 15); after a runway the altitude slot is unambiguous and the usual shorthand works (`MLT 15 15` = runway 15 at 1,500 ft). A runway the airport does not have is rejected. | VFR only |

**Cross-runway pattern** — `CTO MRT 28R` from runway 33 clears the aircraft for takeoff on runway 33 and enters right traffic for runway 28R. The aircraft lines up and departs on the **departure runway** (33), climbs the upwind on runway 33's extended centerline, then turns toward the assigned pattern side and joins the **pattern runway** (28R) downwind.

Downwind, base, and final are flown for the pattern runway (28R); subsequent circuits stay entirely on the pattern runway. (Per AIM 4-3-2: the departure/upwind leg belongs to the departure runway; downwind/base/final belong to the landing runway.)

**Altitude resolution** — when no altitude is specified, the target depends on flight rules and departure type:

1. Closed traffic → pattern altitude (1,000 ft AGL for props, 1,500 ft AGL for jets)
2. VFR with filed cruise altitude → cruise altitude
3. VFR without cruise → pattern altitude
4. IFR → self-clear at 1,500 ft AGL

**Navigation** — IFR `CTO` (default departure) automatically expands the filed route including [SID](#glossary) waypoints and navigates the aircraft along it. When CIFP data is available, SID legs include published altitude and speed constraints; SID via mode activates automatically so the aircraft follows the published climb profile.

Use `CM` to override (disables via mode), or `CVIA` to re-enable it. `CTO DCT {fix}` turns the aircraft toward the fix after liftoff. `CTO OC` navigates toward the destination airport.

The `GA` altitude argument uses the same format as CM/DM (see [Altitude Arguments](#altitude-arguments)). `RH` in the heading position means "runway heading." `GA` accepts heading only (`GA 270`), heading + altitude (`GA 270 50`), or pattern direction (`GA MRT`/`GA MLT`). A lone number is a heading, so `GA 030` is heading 030: there is no typed altitude-only `GA`, use `CM 050, GA`. `GA MRT`/`GA MLT` sets the aircraft into pattern mode (make right/left traffic) and climbs to pattern altitude.

**`GA` with `CM` in one block** — `CM 050, GA`, `GA, CM 050` and `GA 030, CM 050` are one go-around climbing to 5,000 ft, flown and read back as one: the first two as `GA 50`, the last as `GA 030 50` (heading 030). A `CM` ahead of a `GA` does not cancel the approach or draw the bare-`GA` refusal. The same holds for a queued block when it fires. A block whose go-around cannot take the altitude is refused whole when it is issued, nothing applied, also under a pilot reaction delay: a `GA` that already carries an altitude or a traffic pattern, a second altitude, or a `DM`, `PA`, forced or expedited altitude beside it. Beside a plain `CM` the refusal reads "GA with CM 5000: give one altitude, as GA 5000 or CM 5000, GA"; otherwise "GA with {other}: give the go-around one climb altitude, as CM then GA".

**Pattern re-entry** — a bare `GA` given to a VFR aircraft re-enters the traffic pattern: it climbs to 300 ft below pattern altitude, turns crosswind past the departure end, and flies a full circuit (AIM 4-3-2). The side is the one the controller last assigned — a persistent `MRT`/`MLT`, else the pattern the aircraft was already flying, else the runway's L/R suffix (28R implies right traffic when 28L exists), else left traffic.

The aircraft keeps its pre-go-around intent: one that was cleared to land tries to land again, one cycling touch-and-goes keeps cycling. Attach a heading (`GA 270`, `GA 270 50`) or an altitude (`CM 050, GA`) and the controller owns the climb-out instead — the aircraft flies the assignment and self-clears at 2,000 AGL without re-entering the pattern. The exception is an altitude-only `GA` (`CM 050, GA`) on an instrument approach with published missed fixes: it keeps the published missed approach and levels at the assigned altitude. IFR aircraft never auto-enter the pattern.

**Pattern direction during a go-around** — `MRT`/`MLT` issued while an aircraft is climbing out on a go-around converts the climb-out into a pattern go-around: it levels 300 ft below pattern altitude instead of running out to 2,000 AGL, drops any heading assigned by `GA 270`, drops the wait for the missed approach point, and flies the requested side.

**Pattern direction on the ground** — `MRT`/`MLT` (with or without a runway) issued to a departure still on the ground before a takeoff clearance (taxiing, holding short, crossing a runway, or lined up without a clearance) is refused: "Can't assign a traffic pattern before takeoff clearance; use CTO MLT 28L" ("use CTO MLT" when no runway was given; `MRT` likewise). It never moves the departure runway or the taxi route. An aircraft on the ground flying the circuit (landing, touch-and-go, stop-and-go, low approach, go-around) is not refused.

After a takeoff clearance, an on-ground `MRT`/`MLT` re-states the clearance as closed traffic and is flown exactly as `CTO MLT …` would: the aircraft departs the cleared runway, then flies the pattern. A bare `MLT`/`MRT` keeps the cleared pattern runway and pattern altitude; naming a different runway drops the pattern altitude. A takeoff with no takeoff runway is refused: "Can't change the traffic pattern: no takeoff runway for the cleared departure". Helicopters keep the plain behaviour (the side is recorded, no circuit is built).

**`CTO` chained with `MLT`/`MRT`** — `CTO, MLT 28L` and `CTO; MLT 28L` behave as `CTO MLT 28L`: the aircraft departs the runway it holds short of, then flies 28L's left pattern, and the readback names that departure runway. A `CTO` carrying another departure (heading, `RH`, `OC`, `DCT`, hover) chained with `MLT`/`MRT` is refused whole: "Conflicting departure instructions: … ; use CTO MLT 28L".

**Published missed approach** — When an aircraft on an instrument approach goes around — either automatically or via `GA` — it flies the published missed approach procedure from CIFP data. This includes climbing to the missed approach altitude, the final holding altitude (the highest "at" or at-or-above altitude over the missed fixes, hold included; with at-or-below altitudes only, the last one), held under an earlier "at" or at-or-below altitude until its fix and never descending to it, navigating through the MAP fix sequence, and entering a holding pattern at the final MAP fix if the procedure defines one.

A go-around on a published missed approach first tracks the final approach course, wind-corrected, to the missed approach point (the MAP fix, or the threshold when the MAP is a runway fix) and climbs meanwhile; it turns only past the MAP. A first leg to a fix hands over at the MAP or 400 ft above the field, whichever is later; a coded CA/VA/FA altitude turns at that altitude past the MAP, a CA or FA course held as a track in the wind and a VA heading flown as it is.

A go-around with its own heading, `RH` or `MLT`/`MRT` waits for no MAP; one flying an [`OTG` heading](#low-approach-by-ifr-traffic) does.

A coded VI or CI leg flies its heading or course until it intercepts the course into the next fix, then tracks it to the fix (one that can never intercept goes direct to the fix); a closing VM or FM leg after the last fix is flown until you vector the aircraft. A `DCT` to a missed fix flies direct to it.

Each missed-approach leg turns the way the procedure codes it, the long way round when the coded turn is over 150° (up to 270°). A fix followed by a coded turn of 170° or more is flown over before turning. After a `DCT` to a mid-missed fix, the turn there is the short way. On the approach and the missed approach, a fix the procedure publishes as fly-over is flown over before the turn, not anticipated.

The aircraft holds indefinitely until given further instructions. If the procedure has no holding leg, the aircraft completes the MAP fix sequence and awaits vectors. Visual approaches and pattern traffic have no published missed approach and use the generic go-around behavior instead.

**ATC override** — A `GA` with a heading (`GA 270`, `GA 270 50`), `RH` or `MLT`/`MRT` replaces the published missed approach: the aircraft flies the assigned heading or pattern instead, as it does a waiting [`OTG` heading](#low-approach-by-ifr-traffic).

An altitude alone (`CM 050, GA`) does not cancel it; the aircraft flies the published missed approach and levels at that altitude. A `CM`, `DM` or other altitude command issued while the aircraft is flying the missed approach keeps it; a heading command cancels it. A second bare `GA` keeps an altitude given by a plain `CM` or `DM` since the go-around began; one assigned before it began does not count.

**`GA` outside the final approach fix** — a `GA` is never refused for position. On an instrument approach outside the published final approach fix (in the procedure turn, in the hold-in-lieu, or beyond the FAF distance along the final course) it ends the approach and the pilot reads back "Go around": the aircraft flies the given heading (`RH`: runway heading), else its present heading, to the given altitude, else the higher of its present altitude and 2,000 ft above the field.

Within the FAF distance on any other approach leg, however far off the course, a bare or altitude-only `GA` joins the final approach course (cut at most 30°), tracks it to the missed approach point, then flies the published missed approach; a `GA` with a heading replaces the missed approach. A visual approach has no final approach fix. A queued or conditional `GA` is judged the same way when it fires.

Any `GA` altitude below field elevation plus 500 ft (the folded `CM xxx, GA` too, and one a `WAIT-` or condition fires) is refused whole: the instructor sees "GA {ft}: a go-around altitude must be at least 500 ft above the airport ({min} or higher)" and the pilot says "unable, {altitude} is too low for the go-around, request higher."

A `GA` with a heading or `RH` and no altitude climbs, on an instrument approach, to the highest of the aircraft's altitude, the published missed-approach altitude (the final holding altitude) and 2,000 ft above the field, and never descends; on a visual approach it climbs to the higher of its altitude and the base climb-out (field elevation plus 2,000 ft when none), never descending; the published missed-approach altitude does not apply there. `GA MLT`/`GA MRT` ends the approach clearance like a GA with a heading.

**Auto go-around** — When no landing clearance is issued by 200 ft AGL (minimums on an instrument approach), the aircraft goes around automatically and broadcasts a warning; this one is always on. The other automatic go-arounds (runway occupied, traffic spacing, approach quality) follow the session's three **Automatic go-arounds** checkboxes; see the User Guide. Instrument approaches fly the published missed approach; VFR and pattern traffic re-enter the pattern; IFR non-pattern traffic without MAP data flies runway heading at 2,000 AGL.

### Pattern Commands

Pattern-entry verbs (`ELD`, `ERD`, `ELB`, `ERB`, `EF`, `ELC`, `ERC`) require the aircraft to be airborne and rejected with feedback otherwise. For closed-traffic departures from the ground, use `CTO MLT 28R` / `CTO MRT 28R` instead, which sets up the pattern as part of takeoff clearance.

A pattern-entry verb re-shapes the approach geometry only — it preserves the aircraft's current landing clearance. An aircraft already cleared to land (`CLAND`) stays cleared for a full stop when re-sequenced; to clear a touch-and-go or the option instead, use `TG` / `COPT` (or `SG` / `LA`). With no landing clearance, closed traffic (`MRT`/`MLT`, `CTO MLT`/`MRT`, an option clearance, a `GA` into the traffic pattern) re-enters with a touch-and-go, while an arrival given `EF` again on final keeps its landing, as does an `EXT` rollback after it; closed traffic vectored off (`FH`) and then given `EF` makes a full stop.

A pattern entry that is still **queued** behind another instruction (`DCT VPCOL; ERD 28R`) also accepts a clearance ahead of time: `CLAND` / `TG` / `SG` / `LA` / `COPT` issued in that window is pre-issued against the queued entry and becomes the circuit's standing clearance the moment the entry builds it. See the `CLAND` rows in the Tower Commands table.

| Command | Effect |
|---------|--------|
| `ELD` / `ERD` | Enter left/right downwind. An aircraft still outside the pattern flies a 45°/extended-downwind entry to the abeam point (abeam the threshold); one already alongside the downwind (at or past the entry point, laterally near the track) joins from present position instead of backtracking to an entry point |
| `ELD 28R` / `ERD 28R` | Enter left/right downwind, assign runway |
| `ERD 29R 3` / `ELD 28R 3` | Enter left/right downwind at a downwind width of 3 NM off the runway centreline (0.25–10 NM). A width comes only after a runway, and a lone argument is always a runway (`ERD 4` is runway 4); a width out of range is rejected (`ELD 12.5` → `invalid downwind width '12.5' (0.25 to 10 NM)`). The width is for this circuit only: it survives a same-side `MLT`/`MRT` (also after `CLAND`) and `EXT`, and is dropped by a side or runway change (the current leg still flies to midfield at the width), a `PS`, the next circuit and a go-around. A width below the type's turn-radius floor is refused, the pilot naming the type's floor, for example `unable, can't turn it that tight, one point two mile downwind is the tightest we can do`. The readback gives the width, `enter right downwind runway two nine right, three mile downwind` (whole miles digit by digit); the RPO line reads `Enter right downwind, Runway 29R, 3 mile downwind` |
| `ERD 28R, CM 015` / `CM 015, ELD 28R` | A CM or DM beside a pattern entry (`ELD`/`ERD`/`ELC`/`ERC`/`ELB`/`ERB`), before or after it, is the altitude the entry and its circuit fly, on any aircraft. A later lone CM cancels the entry and drops it, and an entry to another runway drops it. Beside `EF` it is refused: *unable climb and maintain 1,500: a final entry flies the glideslope* |
| `ERD 29R A025` / `ELD 29R 3 A025` | Enter downwind at or above 2,500 ft: `A` plus 2–4 digits, read like `CM A025`, on `ELD`/`ERD`/`ELC`/`ERC`/`ELB`/`ERB`/`EF` and `CVA`/`CVAF` (`CVA 29R KFAT RIGHT A025`, `CVA 29R FOLLOW N123AB A025`). Never the first argument, one per command; on `CVA`/`CVAF` alone the `A` is optional when the first argument is a runway (`CVA 29R 025` is `CVA 29R A025`; after an airport, `CVA OAK 30` is still refused as a runway out of order), except a known airport id (`A39`, which is the airport) and the token right after `FOLLOW` (the callsign); `ELD`/`ERD`/`ELB`/`ERB`/`ELC`/`ERC`/`EF` need the `A`, since their bare numbers are widths and distances. The aircraft flies the normal path, no lower than the floor on every leg, climbing to it when below. Cancelled by `CNCLALT`, any lone `CM`/`DM` (`CM A`/`B`, `PA` and an expedite to an altitude included), `CMN`/`DMN`, a landing clearance (`CLAND`, `COPT`, `TG`, `SG`), any go-around, an instrument approach or military route clearance, and the next circuit. Kept by `LA` (it overflies at the floor), a rebuild (`MLT`/`MRT`/`L270`/`R270`/`L360`/`R360`/`EXT`/`PS`), a follow, break-off or hold, and a new entry or `CVA` without a token; a new token replaces it. The pilot asks once `still at or above 2,500, request lower` when the floor first stops a wanted descent and sits above the missed-approach-point check altitude (minimums, else threshold + 200 ft). At that point a floor at or below the check altitude is dropped and the aircraft lands; a higher one sends the pilot around, `going around, unable to descend`. The readback adds `, at or above two thousand five hundred` (`enter right downwind runway two niner right, at or above two thousand five hundred`; `CVA` reads `, at or above 2,500`) |
| `ELB` / `ERB` | Enter left/right base perpendicular to centerline from present position (base leg length = current cross-track) |
| `ELB 28R` / `ERB 28R` | Enter left/right base, assign runway (perpendicular from present position) |
| `ELB 28R 3` / `ERB 28R 3` | Enter left/right base, assign runway, projected to a fixed final distance (NM); a distance comes only after a runway, and a lone argument is always a runway (`ELB 4` is runway 4) |
| `EF` | Make straight-in (enter final) |
| `EF 28R` | Make straight-in, assign runway |
| `MLT` / `MRT` | Make left/right traffic (sets pattern direction). On the ground before a takeoff clearance it is refused: use `CTO MLT` |
| `MLT 28R` / `MRT 28R` | Make left/right traffic for a specific runway (cross-runway pattern). Issued on an active pattern leg of another runway the aircraft transitions leg to leg rather than re-entering: from the upwind it continues straight ahead and turns crosswind only beyond both departure ends (AIM 4-3-2), from a close parallel's downwind it crosses over at midfield at pattern altitude (opposite side) or slides onto the parallel's downwind (same side); crosswind and base keep the wrong-side midfield crossing. Voids a landing clearance held for the old runway. `MLT 33` names runway 33: In the first slot a 1–2 digit token (with an optional L/C/R) is a runway, so a pattern altitude given alone needs three or more digits (`MLT 015` = 1,500 ft, `MLT 15` = runway 15); after a runway the altitude slot is unambiguous and the usual shorthand works (`MLT 15 15` = runway 15 at 1,500 ft). A runway the airport does not have is rejected. |
| `OTG MLT 28L` / `OTG MRT 28R` | Same, but only once the aircraft is climbing out after its next touch-and-go / stop-and-go / low approach / go-around ("on the go"). Any command can follow `OTG`. If the aircraft lands full-stop instead, the queued command (and anything chained behind it) is dropped with an "unable — landed full stop" warning. |
| `TC` / `TD` / `TB` | Turn crosswind / downwind / base (advance to next leg). `TC` is also accepted during the takeoff roll / initial climb on a closed-traffic or pattern-exit departure (`CTO MR…` / `ML…`): it arms the crosswind turn, which fires the moment the aircraft reaches the upwind leg (~400 ft AGL, the safe-turn floor), turning crosswind earlier than the normal turn point. |
| `EXT` / `EXTEND` | Extend the current pattern leg (upwind, crosswind, or downwind — not base). Before the numbered leg becomes active — while navigating a pattern entry (after `ERD`/`ERC`/…) or during a touch-and-go ground roll — it extends the leg the aircraft is heading onto (the next queued upwind/crosswind/downwind). The pre-arm also reaches a pattern entry that is itself still queued behind another command (e.g. `EXT DOWNWIND` while `ERD 28R` sits queued behind `DCT VPCOL`), so the leg comes out extended when the entry later builds it. Given in the turn-off/climb-out of a touch-and-go, stop-and-go, low approach or pattern go-around, or on final before a planned one of those (an option included), it queues for the next circuit and the leg flies extended on it — a bare `EXT` extends that circuit's upwind, `EXT CROSSWIND`/`EXT DOWNWIND` the named leg. Commands queued for the next circuit share one slot: the last one given wins. |
| `EXT UPWIND` / `EXT UW` | Extend upwind. If aircraft has just started turning crosswind, cancels the turn and re-establishes the upwind leg. Also accepted before the upwind has begun — during a touch-and-go ground roll, on short final for a planned touch-and-go, or while holding short pre-takeoff — and arms the upcoming upwind so it extends without a second command after liftoff. |
| `EXT CROSSWIND` / `EXT CW` | Extend crosswind. Rolls the aircraft back from downwind to crosswind if issued one leg late. Also accepted before the crosswind is reached — while on upwind, while navigating a pattern entry (e.g. after `ERC`), or while a crosswind-or-earlier entry (`ERC`/`ELC`) is still queued behind another command — it pre-arms the upcoming crosswind so it extends automatically when the aircraft turns onto it. Given in the turn-off/climb-out of a touch-and-go, stop-and-go, low approach or pattern go-around, or on final before a planned one of those (an option included), it queues for the next circuit and the crosswind flies extended on it. |
| `EXT DOWNWIND` / `EXT DW` | Extend downwind. Rolls the aircraft back from base to downwind if issued one leg late. Also accepted before the downwind is reached — while on upwind or crosswind, while navigating a pattern entry (e.g. right after `ERD`), or while the pattern entry itself is still queued behind another command (e.g. `DCT VPCOL; ERD 28R`, then a separate `EXT DOWNWIND` before the aircraft reaches VPCOL) — it pre-arms the downwind so it extends automatically when the entry builds it. `>1`-leg rollbacks are still rejected, and a matching pattern entry must be queued or active — `EXT DOWNWIND` with nothing to extend is rejected. `MNA` cancels a pending pre-arm. Given in the turn-off/climb-out of a touch-and-go, stop-and-go, low approach or pattern go-around, or on final before a planned one of those (an option included), it queues for the next circuit and the downwind flies extended on it. While the downwind is extended, the pilot no longer voices the midfield-downwind "uncleared" reminder (and RPO mode no longer shows the matching warning) — extending the leg is itself a sequencing instruction. |
| `ELC` / `ERC` | Enter left/right crosswind |
| `ELC 28R` / `ERC 28R` | Enter left/right crosswind, assign runway |
| `SA` / `MSA` | Make short approach — compress the unflown pattern. Issue while on or before downwind/base; can be chained with `ERD`/`ERB` (e.g. `ERD 28R; SA`) to arm the upcoming leg, or issued separately while a pattern entry is still queued behind another command (e.g. `DCT VPCOL; ERD 28R`, then a separate `SA`) to pre-arm the downwind the entry builds. Given in the turn-off/climb-out of a touch-and-go, stop-and-go, low approach or pattern go-around, or on final before a planned one of those (an option included), it queues for the next circuit, which is flown short. |
| `MNA` | Make normal approach — clear an armed/active short approach or a pre-armed leg extension. Same chaining/queued-entry semantics as `SA`; issued while a pattern entry is still queued, it cancels any pending `EXT`/`SA` pre-arm for that entry. Given in the turn-off/climb-out of a touch-and-go, stop-and-go, low approach or pattern go-around, or on final before a planned one of those (an option included), it queues for the next circuit and cancels any extension queued for it (`EXT` leg or `EXT UPWIND`). |
| `L360` / `R360` (`ML3`/`ML360`, `MR3`/`MR360`) | Left/right 360° orbit in the pattern (resumes same leg after). Flies the orbit at holding speed, then resumes normal speed. Airborne only; there is no 360 departure form — clear for takeoff, then issue it once airborne. |
| `L270` / `R270` | Left/right 270° turn (immediate). Flies at holding speed, then resumes normal speed. Airborne only — for a 270° departure use `CTO MR270` / `CTO ML270`; the paired form `CTO, R270` is refused with that pointer. |
| `P270` / `PLAN270` | Plan a 270° turn at the next pattern turn point |
| `NO270` | Cancel a 270 in progress or a planned 270 |
| `CNCLALT` | Cancel the altitude floor an `A025` token set on a pattern entry or `CVA`. Replies `Altitude restriction canceled`, read back `altitude restriction canceled`; refused with `No altitude restriction to cancel` when none stands |
| `PS 1.5` / `PATTSIZE 1.5` | Set pattern size (0.25–10.0 NM downwind offset). A size below the aircraft's turn-radius minimum (roughly two pattern-turn radii at its downwind/base speeds) is still flown as told, down to the type's compressed floor (slower speeds and a 25° bank; a standing controller speed above the compressed one rules this out) and even over a neighbouring runway; below that floor the pilot gives an "unable" readback and the pattern is flown at the floor instead — a tighter pattern would overshoot the turn to final. Without a `PS`, a pattern that would cross another active runway is compressed automatically (see the [User Guide](USER_GUIDE.md)). |
| `MLS` / `MRS` | S-turns on final, before the FAF on an approach, or on a pattern exit's exit leg, initial left/right (default 2 turns). On the exit leg the aircraft resumes the exit heading and climb afterwards. Before the FAF the approach navigation resumes afterwards at the first fix not yet passed, and the aircraft keeps its ATC speed or approach speed through the turns |
| `MLS 3` / `MRS 4` | S-turns with specified count |
| `OFL` / `OFR` | Offset pattern left/right (default 0.5 NM perpendicular to current pattern heading) |
| `OFL 0.3` / `OFR 1.0` | Offset N NM (range 0.1–1.5) — one-shot lateral dogleg + parallel hold for in-pattern spacing |
| `CA` / `CIRCLE` | Circle the airport |
| `FOLLOW UAL123` | Follow traffic (VFR): sequence behind the lead — joins the lead's runway pattern on that runway's established circuit side, or falls in trail on its final |
| `FOLLOW` | Follow the most recently reported in-sight traffic (bare form — no callsign needed) |

All pattern entry commands (ELB, ERB, ELD, ERD, ELC, ERC, EF) accept an optional runway argument. ELB/ERB behave in two modes:

- **Without a distance** — the aircraft turns perpendicular to the extended centerline from its current position (matching 7110.65 §3-1-9 *"TURN BASE LEG NOW"*). The base-leg length equals the aircraft's current cross-track; the final turn fires at the aircraft's projection onto centerline. Rejected if the along-track from threshold is below the category floor (jets/turboprops 2.0 nm, pistons 1.0 nm, helicopters 0.5 nm) or the aircraft is past the threshold; the refusal names the present final distance, the minimum and the command with that distance, e.g. `"Unable, too close for base (0.8 NM final from present position, minimum 1 NM); add a distance, e.g. ERB 28R 1"`.

  Altitude is budgeted the way the base leg is flown: the aircraft's own base speed (a standing `SPD` assignment wins), descending over the base leg to the 3° glideslope altitude at the base-to-final rollout, at the category's maximum pattern descent rate (1500 fpm light aircraft / 2000 fpm jets, capped by a 7.5° / 6.5° path angle at the planned speed — slowing the aircraft down does not buy descent room).

  Up to 1.5× that rate the entry is still accepted but raises a controller-facing warning (`"… high for base to 28R — may need S-turns or a go-around"`) — the pilot may go around at the missed approach point. Beyond that it is rejected with `"Unable, too high for base"` — issue `DM` (descend maintain) first.
- **With a distance** (after the runway: `ELB 28R 3`) — the aircraft flies to a base entry point on the extended centerline at that NM from the threshold (offset by the standard pattern width), then flies the standard base leg. A distance below the category floor (the same floors as above) is refused and the aircraft keeps what it was doing, e.g. `"Unable, too close for base (0.3 NM final requested, minimum 1 NM); e.g. ERB 28R 1"`.

`EF` (make straight-in; spoken "straight-in approach" and "enter final" are still understood) joins the extended centerline where the aircraft can fly a stabilized straight-in:

- For an aircraft roughly **aligned** with the runway, it flies a straight-in from its current position (a shallow cut-in onto final).
- For a **diagonal** aircraft (heading outside the ~30° intercept envelope — 20° inside 2 nm, 45° helicopters; an airmanship analogy to 7110.65 §5-9-2 / TBL 5-9-1, not a VFR mandate) that has room for at least the category minimum final (jets/turboprops 2.0 nm, pistons 1.0 nm, helicopters 0.5 nm), the join is an **altitude-aware "make straight-in"**.

  The aircraft descends immediately on the diagonal cut-in toward the runway and joins final **as close to the threshold as it can** while still reaching the glideslope by the join — a shortcut.

  A lower aircraft (or one with a longer diagonal to descend on) shortcuts to the minimum final; a higher one — needing more descent room — joins a longer final. The join is **capped at the aircraft's along-track distance** so `EF` never routes the aircraft outbound / farther from the field.

  If the aircraft is too high to lose its altitude on the diagonal even at the capped join, the clearance still stands but a controller warning ("unable to descend for straight-in … — too high") is raised so the RPO can re-vector, descend it first, or pick another approach.
- For an aircraft **crossing** the final approach course (a base leg, or a diagonal cut-in) that is *inside* the category minimum final, a stabilized straight-in is no longer possible — so `EF` degrades to a **base entry**: the aircraft continues its base from its present position and turns final onto the target runway's centerline, no repositioning waypoint.

  This is the pattern-work runway change (7110.65 §3-10-5.c *"CHANGE TO RUNWAY (n), RUNWAY (n) CLEARED TO LAND"*), and it is what makes `EF 28L` work for an aircraft on a right base to the parallel 28R.

  Only the ¼-mile turn-to-final minimum applies (AIM FIG 4-3-2 note 3), not the straight-in floor — jets and turboprops cannot fly a pattern final that short, so they are refused. The base leg's side is taken from which side of the new centerline the aircraft is actually on, not from the runway's default pattern direction.
- **Already on final for the same runway:** `EF` for the runway the aircraft is already established on final for is redundant — it stays on its current approach ("continuing final") rather than re-sequencing, including mid base-to-final roll-out. `EF` never sends an aircraft on short final back outbound to re-enter.
- **Infeasible:** an aircraft inside the category minimum final that can fly neither a stabilized straight-in nor a base entry is rejected with "unable, short final" and continues its current approach. That covers an aligned aircraft too close in, a jet or turboprop on a short base, an aircraft that has already overshot the target centerline, and one too high to reach the glideslope by the base-to-final rollout even at 1.5× its maximum pattern descent rate.

  A runway change that can't be flown (a parallel too low to sidestep, or a non-parallel runway) likewise rejects rather than looping outbound — issue `GA` to go around and re-sequence if the switch is required.
- **Never outbound:** an aircraft *already tracking outbound* — on the downwind, which parallels the runway in the departure direction (AIM §4-3-2.c) — may legitimately be sent ahead to an entry point farther from the threshold and then turned onto final; that is just the rest of the pattern. Any aircraft with an inbound component is never routed to an entry point behind it.

**Runway changes void the landing clearance.** A landing clearance names a runway (7110.65 §3-10-5), so any pattern entry (`EF` / `ERB` / `ELB` / `ELD` / `ERD` / `ELC` / `ERC`) whose runway argument names a *different* runway than the standing clearance cancels it — reissue `CLAND`/`TG`/`SG`/`LA`/`COPT` for the new runway.

Re-entering the pattern for the same runway keeps the clearance. A **pre-issued** clearance (one waiting on a queued pattern entry) names a runway the same way: if the entry that finally builds is for a different runway, it is voided with an RPO warning instead of applying.

The instrument sidestep (`EF` to a closely-spaced parallel while established on `FinalApproach`) is exempt: there the approach clearance itself authorizes the landing on the parallel (7110.65 §4-8-7, AIM §5-4-19).

The **low-approach runway change** (`CLAND <divergingRunway>` during an `LA`) is the one case where `CLAND` *itself* performs the change-to-runway: it reassigns the runway, voids the low-approach clearance, and re-issues the landing clearance for the new runway in one step (7110.65 §3-10-5.a.3).

`P270` plans a 270° turn at the next pattern turn point without executing immediately — the "long way round" spacing turn. The turn is flown **opposite** the traffic pattern direction (right 270 for left traffic, left 270 for right traffic) so the aircraft turns away from the runway, sweeps ~270°, and rolls out on the same course a normal 90° pattern turn would have reached — adding spacing without cutting across final. Use `NO270` to cancel.

`PS` sets the pattern downwind offset distance. The crosswind extension and base extension scale proportionally. The override persists across pattern circuits.

`OFL` / `OFR` apply a one-shot lateral offset to the current pattern leg (upwind, crosswind, downwind, or base — not final; use `MLS`/`MRS` for final-leg spacing). The aircraft doglegs ~30° from the current pattern heading in the requested direction, acquires a parallel track offset by the specified distance, then resumes parallel flight. Direction is relative to the aircraft's current heading (`OFR` on left downwind for 28L widens the pattern, away from the runway).

Offset state lives on the active phase only — it discards on the next leg transition, so the next downstream leg resumes from the aircraft's actual offset position (a wider downwind naturally produces a longer base; an offset on base pushes the final-intercept point further out). A `FOLLOW` given on an offset upwind keeps flying the offset track until the crosswind turn.

Default offset is 0.5 NM (range 0.1–1.5 NM). Useful for in-pattern spacing when a faster aircraft is closing on slower traffic ahead and `EXT` isn't enough.

**Pattern direction persistence** — `MLT` / `MRT` / `CTO MLT` / `CTO MRT` / `GA MLT` / `GA MRT` set a persistent pattern-direction intent on the aircraft. The intent survives heading vectors (`FH` / `TR` / `TL`) that clear queued phases, and is **not** overridden by a single-approach clearance like `ERB 28L` / `ELB 28R` / `EF 28L`.

After a touch-and-go on the single-approach side, the auto-cycled next circuit reverts to the persistent MLT/MRT direction. `CLAND` (full-stop) and `LAHSO` clear the persistent intent; the aircraft auto-exits the runway after touchdown.

**Mid-pattern runway / direction switches** — `MLT 28L` (or `MRT 28R`) issued while the aircraft is on an active Upwind / Crosswind / Downwind / Base rebuilds the phase chain from the current leg with the new direction and runway.

If the aircraft is on the wrong physical side for the new pattern (e.g., on the upwind from a 28R touch-and-go when switched to 28L left traffic), a midfield-crossing leg is inserted automatically so the aircraft crosses to the correct side before joining downwind — equivalent to `ELD 28L` from that position.

`FOLLOW` is modelled as a VFR-tower sequencing command (7110.65 §7-6-9, §3-8-1), so an IFR aircraft gets it only when [VFR commands for IFR aircraft](#vfr-commands-for-ifr-aircraft) is set to **All VFR commands** — IFR traffic normally uses `CVA … FOLLOW`, which is the codified form (§7-4-3.c.2: clear for the visual when "the pilot reports the preceding aircraft in sight and is instructed to follow it to the same runway").

Telling an IFR aircraft to follow traffic is itself standard practice; the restriction here is about which YAAT verb models it. It requires the pilot to have reported the traffic in sight first (`RTIS` or the forced `RTISF` in RPO mode; structured `RTIS` in solo training) — a pilot cannot follow traffic they haven't visually acquired.

The one-shot **`FOLLOWF`** (`FOLF`, RPO-only, rejected in solo training) folds the `RTISF` into the follow, so you can issue it without a separate `RTIS`/`RTISF` first. A **bare `FOLLOWF`** (no callsign) also folds in a still-*pending* `RTIS` — the traffic the controller just called but the pilot hasn't yet visually acquired — so you don't have to re-type the callsign while the pilot is still looking.

Once `HasReportedTrafficInSight` is set, `FOLLOW` works from any airborne state — you do not need to put the follower in a pattern first. Behavior depends on where the follower and lead are:

- **Same-runway pattern member** (follower is already entering or flying the pattern for the lead's runway — including mid-`ERD`/`ELD`, and even during a wrong-side midfield crossing): the follow is recorded in place; the entry or leg continues unchanged and the pattern spacing below takes over. Traffic behind the follower in the landing sequence is refused (see [FOLLOW refusals](#follow-refusals)).

  While the lead is ahead of the follower in the pattern (on base or final to the same runway), the follower holds its base turn — extending the downwind past its normal base-turn point — until turning base would roll it out at least the category spacing behind the lead, so it sequences in trail instead of cutting inside and overtaking it.

  A VFR follower too close behind a lead on the same downwind keeps the follow and delays its base turn until it would roll out the pattern spacing behind, with no call. If it is still held 2 nm past its base point behind a lead on base, final or landing, or behind a lead holding its own downwind without an `EXT`, it says "unable to follow the traffic, extending downwind, request base turn" and flies an extended downwind until you turn it (`TB`); behind an `EXT` lead it keeps the follow (the 4 nm advisory below).

  The same in-trail leg-hold applies on the **upwind and crosswind** legs: rather than turning ahead of the traffic it is following, the follower extends its current leg to stay behind it. A follower **never turns on its own to break the hold** — past a 4 nm extension it reports "extending … unable to turn" and keeps flying the leg until you turn it or re-sequence it.
- **Pattern join** (follower is *not* in the lead's pattern — hand-flown on headings/direct, on some other phase, or flying a pattern to a different runway — and the lead is established toward a runway: entering or flying its pattern, on final, or landing): the follower joins the **lead's runway pattern from where it is**, on the runway's **established circuit side** (the lead's own traffic direction, or the runway's natural side — 28R with 28L present flies right traffic).

  An aircraft already alongside that downwind joins it directly rather than backtracking to an entry point; one on the wrong side crosses midfield at pattern altitude first (the standard AIM 4-3-3 wrong-side entry).

  The pattern-tight spacing (1.0/1.5/3.0 nm behind a piston/turboprop/jet lead) and leg-holds above then sequence it behind the lead. This is what makes "follow the traffic on final" work from a downwind: the follower continues the downwind, extends as needed, and turns base behind the traffic instead of turning toward it.
- **Straight-in sequencing** (lead is on final/landing and the follower is already positioned out on the approach corridor behind it — near the extended centerline on the arrival side, with no parallel runway's final in between): the follower falls in trail directly instead of flying a pattern.

  Once it is at least the in-trail minimum behind the lead and within a sane intercept of the extended centerline (≤ 1 nm cross-track, ≤ 30° intercept — a join that would cut across a closely-spaced parallel's final approach course is refused), it is sequenced onto that runway's final via `PatternEntryPhase → FinalApproachPhase → LandingPhase`.

  The follower descends on the glideslope behind the traffic, but **no landing clearance is set** — it holds for a separate `CLAND` (FAA 7110.65 §3-10-6) and goes around at minimums if never cleared.

  The clearance can also be issued **up front** while the follower is still being sequenced: `CLAND 28R` (or a bare `CLAND` to inherit the lead's runway) arms it, and it is applied automatically once the follower joins the runway final, so the follower lands behind the traffic without a second clearance.

  The in-trail minimum keeps it genuinely behind the traffic (AIM §4-3-4.d — never cut in front) at the 1.5 nm same-runway floor for a light single behind same/lighter traffic, raised to the CWT wake minimum (7110.65 Table 5-5-2) when the lead is heavier.

  If the lead lands before the follower has rolled onto final, the follower is still sequenced onto that runway's final rather than levelling off over the field. `FOLLOW` is rejected outright when the lead is a **super** (visual separation not authorized behind a super, 7110.65 §7-2-1).
- **Free pursuit** (lead is genuinely free-flying, or has no runway yet): the follower follows in trail along the lead's own path — nose on the lead while the lead flies straight, turning where the lead turned rather than cutting inside its turns (AIM §5-5-12, §4-4-14).

  When it is too close it slows to its approach speed and flies a shallow S-turn (30°, 45° when well short; 30° for turboprops and jets) to the pattern's outside, never toward the final or a parallel runway's final, and says "S-turning for spacing behind the traffic" (AIM §4-3-5), or "extending downwind for spacing behind the traffic" when it is extending the traffic's leg along the downwind.

  Spacing is the pattern spacing (1.0/1.5/3.0 nm behind a piston/turboprop/jet lead, more behind a heavier lead's wake) for a lead in or headed for the pattern, the final in-trail minimum for a lead on a straight-in, and the free-flight spacing otherwise. Altitude is left at whatever the controller last assigned. A `FOLLOW` onto the runway an option clearance armed (`COPT MLT 28L 20`) flies that clearance's pattern altitude; a `CM`/`DM` given during the follow takes precedence.

  When the lead starts its base, the follower joins that base **where the lead's began** — base, final and landing on the lead's runway, in its direction and at its final-turn distance, entering at the lower of the pattern altitudes (a controller-assigned altitude is kept) — once it is on the pattern side, clear of any parallel final and at least the pattern spacing behind.

  With no room to space, it extends past the lead's base turn point and turns base once spaced; if it still has no spacing 2 nm past that point, or it nears the final, it says "unable to follow the traffic, extending downwind, request base turn" and flies an extended downwind to the lead's runway until you turn it (`TB`, `ERB`/`ELB`, `EXT`).

  Any landing, touch-and-go, option, stop-and-go or low-approach clearance it holds carries onto whichever runway it joins. (When the lead is nearly stopped, its ground track is unreliable, so the follower simply points at it. If the lead enters a pattern, the follower auto-joins it once within 3 nm of the lead's downwind abeam point, within 5 nm of the lead, and on the correct side of the runway.)

- **Cross-runway re-sequence** (follower is flying a pattern to one runway, the lead is landing another — e.g. a 28L pattern told to follow traffic landing 28R): in-trail sequencing only means something on a shared runway, so `FOLLOW` **moves the follower onto the lead's runway** rather than leaving it on a pattern where nothing sequences — the pattern join above, on the lead's runway's established circuit side.

  A runway-specific landing clearance is **not** carried across (7110.65 §3-10-5.c — a runway change needs a new clearance), so re-issue `CLAND` for the new runway.

  This is refused once the follower is already on **base or final** — *"Unable, on base for runway 28L, request vectors to follow {T}"* (or *"on final"*) — because swinging a low, close-in aircraft onto a closely-spaced parallel would cross the original runway's final approach course (AIM §4-3-3 FIG 4-3-3 note 7; §4-3-5). Re-sequence it yourself with `ELB`/`ERB`, vector it, or send it around.
- **Cross-runway from an instrument approach** (follower on an approach to 28R, lead landing 28L): an IFR follower refuses wherever it is on the approach — *"Unable, on approach for runway 28R, {T} is landing runway 28L, request vectors"* — since a follow is only to the same runway (7110.65 §7-4-3.c.2).

  A VFR follower (a practice approach, or an aircraft with no flight plan) refuses the same way once established on final inside the final approach fix or 5 nm, whichever is closer (§5-7-1.b.4); outside that, or off the final, it is re-sequenced onto the lead's runway as above.
- **A new lead while already following** (a follower that broke off its base, or is turning out for spacing, told to follow different traffic to its runway): traffic ahead of it in the landing sequence is followed in place — no new pattern entry; traffic behind it, or still on a pattern entry other than a straight-in, is refused *"Unable, {T} is not ahead of us, request vectors"*; traffic landing another runway is refused *"Unable, {T} is landing runway {rwy2}, request vectors"*.

  A follower that did not start from base is re-sequenced behind traffic with a runway as before.
- **Following from a go-around or a closed-traffic climb** (a go-around that re-enters the pattern, or a closed-traffic departure once airborne): the climb is **kept** — same heading, the 400 ft turn restriction, altitude and next landing — and only the follow is recorded; the follower counts as on the upwind.

  Traffic behind it is refused *"Unable, on the go-around for runway {rwy}, {T} is not ahead of us, request vectors"* (or *"on upwind for runway {rwy}"* from a closed-traffic climb); two aircraft climbing out are ordered by how far out they are from the threshold. Traffic with no runway is followed only when it is ahead within 60° of the track or on the downwind the follower is about to fly; traffic queued for another runway re-sequences the follower onto that runway, as from the upwind.

  From a go-around that flies the **missed approach** instead, an IFR follower answers *"Unable, on the missed approach, request vectors"*, and a VFR one is turned into a pattern climb-out on the traffic's side with no landing clearance, then follows as above.

  Traffic whose go-around leaves the pattern, or that flies its missed, is refused from any follower: *"Unable, {T} is going around, request vectors"*, or *"Unable, {T} is holding, request vectors"* once it is in its published missed-approach hold. A pursuit that starts on the upwind or a climb-out holds the runway heading and its climb until it is past the departure end and at pattern altitude minus 300 ft, or a lower assigned altitude (AIM §4-3-2.c.1), before turning toward the traffic.
- **Following from an instrument approach** (follower on a course intercept, the approach's fixes, a procedure turn or a hold-in-lieu, told to follow traffic landing its runway or traffic with no runway): the approach is **kept** — same route, altitude and landing clearance; only the follow is recorded.

  Before final it spaces by speed, slowing toward the traffic's speed but never below its approach speed plus the wind additive, and never speeding up; the final-approach spacing takes over once it is on final. A VFR follower re-sequenced onto another runway from outside the final approach fix loses its landing clearance, and the RPO is told so.

  From its own **missed approach** an IFR follower answers *"Unable, on the missed approach, request vectors"*; a VFR one is re-sequenced into the lead's pattern with no landing clearance. Traffic that is going around or flying its missed is refused from an approach: *"Unable, {T} is going around, request vectors"*.

  If the traffic goes around while the follower is still on the approach, the follow ends and the approach continues; an IFR follower that loses sight of its traffic (anywhere but a visual approach) also tells the instructor *"{callsign} visual separation terminated — radar separation required"*.

Once a follower is **on final** behind the traffic and catches up to less than the desired in-trail spacing while still more than 5 nm from the threshold, it self-initiates one shallow S-turn for spacing (AIM §4-3-5) and reports it, then resumes the approach — slowing alone isn't always enough that far out.

Inside 5 nm it's committed to the approach: no lateral maneuvering, only the stabilized-approach speed and go-around logic. On downwind the follower instead extends the downwind (above), the usual pattern spacing tool. In all cases the follower only ever *slows* to maintain spacing — it never speeds up to chase a lead that is too far ahead (that's what extending the downwind is for).

Sometimes the follower **cannot** sequence behind much-slower traffic: its approach speed (on final with the whole wind additive, before it only the gust part) exceeds the lead's by more than 10 kt, so slowing cannot open the gap (e.g. a Cessna 210 told to follow a 56-kt Cessna 152).

When that is so and it is on base or final closing inside 0.8 nm of the still-airborne lead, it **breaks off the follow and goes around** ("unable to maintain separation, going around") rather than overtaking or cutting in front of that traffic (AIM §4-3-3). The go-around is the **Traffic spacing** automatic go-around; with it off the follower reports "unable to maintain separation" and drops the follow.

It climbs out and re-enters the pattern; re-sequence it (or break it out) and re-issue `FOLLOW` as needed.

A follower already **on base** that would roll out too close behind the traffic widens its base 30° away from the field, without a call, when that builds the spacing.

When it would roll out level with or ahead of the traffic, or a widen cannot build the spacing, it turns out to the downwind heading, says "turning downwind for spacing behind the traffic, request base turn", and turns base again behind the traffic once it has passed (or holds the downwind heading for your `TB`/`ERB`/`ELB` if it runs out of room; too close to the final turn to turn out, it goes around instead).

A follower flying free behind traffic it has caught up with does the same.

A free follower level with or ahead of traffic that is not yet on base or final makes no S-turn: it turns out to the side of the traffic's track it is on (never across it), holds parallel at its slowest speed until the traffic passes, then follows in behind. When the turn is more than 92° it says "we're ahead of the traffic, turning out to fall in behind" once. It does not join the traffic's pattern while ahead of it or too close, nor, with the traffic on base or final, from past the downwind abeam point off the downwind.

A free follower that can no longer keep spacing behind traffic on base or final within 5 NM of the runway warns "unable to maintain separation" and breaks off the same way, turning away from the field; farther out it re-enters by the downwind.

When the traffic disappears while the follower is already lined up on the final, it keeps flying the final at any distance instead of entering the downwind.

The callsign argument is **optional**. A bare `FOLLOW` defaults to the most recently reported in-sight traffic (the last callsign acquired via a successful traffic-in-sight command). An explicit callsign always overrides the stored value.

If no RTIS has succeeded yet, bare `FOLLOW` returns *"Unable, say traffic callsign"* without side effects. The forced bare **`FOLLOWF`** is the exception — it also resolves a still-*pending* `RTIS` target (traffic called but not yet acquired), not only a successfully acquired one.

Follow is cancelled automatically when the lead disappears, when the lead lands, when the follower itself goes around (automatic, `GA` or a missed approach — silently, with no "lost sight" call; the pilot asks for the next action), when the lead is reassigned to another runway while the follower has a runway of its own (an assigned runway, an approach or a circuit: the follower keeps it and its landing clearance, the pilot says nothing, and the instructor sees *"{callsign} follow of {T} ended — {T} now landing runway {rwy2}"*, plus *"{callsign} visual separation terminated — radar separation required"* for an IFR follower; a follower with no runway of its own keeps following onto the new runway), or when the follower **loses sight of the traffic** (a cloud layer moves between them). A lead that merely outpaces the follower never breaks off the follow — a growing gap *increases* separation and removes the overtake risk, so it is yours to re-sequence, not the pilot's to abandon (AIM §5-5-12.a.2 / §4-4-14 NOTE: the pilot reports only when it cannot maintain visual contact).

A follower that is already at minimum speed and still too close will also break off *only* when it has no lateral option left — if the traffic is ahead of it in the pattern on the same runway, it holds minimum speed and **extends its leg** instead of cutting in front (7110.65 §3-10-3.a.1: landing behind a jet, the traffic must be on the ground and clear before the follower crosses the threshold).

When the lead *lands*, the follower is sequenced onto its runway's final (straight-in case above) if a runway was captured and the follower is out on the approach side, aligned within the join limits; otherwise the follow is cancelled and the follower re-enters the pattern — it never joins the final from beyond the threshold.

Any subsequent vector command (`FH`, `CM`, `SPD`, etc.) clears the follow phase and returns control to the controller's direct targets. To retarget, just issue another `FOLLOW` with a different callsign — the existing phase updates in place. A repeated `FOLLOW` of the traffic already being followed changes nothing: the follower keeps its current maneuver.

For **IFR** visual approaches, use `CVA 28R FOLLOW AAL123` instead — a distinct clearance that requires the pilot to have reported the traffic in sight first (or the one-shot `CVAF`).

#### FOLLOW refusals

`FOLLOW` and `FOLLOWF` share every refusal; `FOLLOWF` skips only the traffic-in-sight check. A refused follow changes nothing: the phase list, landing clearance, current follow and any extension stay as they were, and a refused `FOLLOWF` does not mark the traffic in sight.

A command that cancels a published missed approach (its fixes or its hold), a VFR follower's accepted `FOLLOW` included, warns the RPO *"{Callsign} missed approach cancelled by {command}"*; any other go-around (re-entering the pattern, given a heading or altitude, off a visual, or with no published missed approach) warns *"{Callsign} go-around cancelled by {command}"*. Flying the published missed approach, including its hold, at or above the published missed altitude with nothing assigned, the aircraft holds its present altitude to the nearest 100 ft (never below the published altitude) instead of descending; below it, it climbs to the published altitude.

`{T}` is the traffic, `{rwy}` the follower's runway, `{rwy2}` the traffic's runway. Ahead or behind *in the landing sequence* is measured by the path each aircraft has left to fly to the threshold, traffic still entering the pattern along its entry path; two aircraft on the same leg are ordered by position.

| When | Response |
|---|---|
| The follower is on the ground (use `FOLLOWG`) | *"FOLLOW requires the aircraft to be airborne"*, or the ground phase's own rejection |
| The follower is landing, or on a touch-and-go or stop-and-go | The phase's own rejection, e.g. *"aircraft is committed to landing on stabilized approach / flare; only GA, EL/ER/EXIT, or DEL apply"* |
| No traffic in sight (`FOLLOW` only) | *"Traffic not in sight — issue RTIS first"* |
| Bare form with no traffic to default to (no last in-sight traffic; for `FOLLOWF`, no pending `RTIS` either) | *"Unable, say traffic callsign"* |
| `FOLLOWF` in solo training | *"FOLLOWF is RPO-only; use RTIS/RTISF in solo training"* |
| The traffic is a super (7110.65 §7-2-1) | *"Unable, visual separation not authorized behind super {T}"* |
| The traffic is departing: airborne in its takeoff, initial climb or departure procedure (a closed-traffic climb is not departing) | *"Unable, {T} is departing, request vectors"* |
| An IFR follower flying its own missed approach (a go-around that does not re-enter the pattern, or the published missed: its fixes or the hold they end in); a VFR follower is re-sequenced instead | *"Unable, on the missed approach, request vectors"* |
| The traffic is going around and leaving the pattern, or flying its missed; from an instrument approach, any go-around. From a pattern leg, a pattern climb or the follower's own missed approach, traffic sitting in its published missed-approach hold is refused as holding | *"Unable, {T} is going around, request vectors"*; for traffic in its missed-approach hold, *"Unable, {T} is holding, request vectors"* |
| The traffic is on the ground (a pattern-leg or pursuit follower accepts traffic rolling out on its own runway) | *"Unable, {T} has landed"* for traffic in its landing rollout, runway exit, touch-and-go, stop-and-go or helicopter landing; *"Unable, {T} is on the ground"* for any other |
| The traffic's runway or filed destination is at another airport than the one the follower works (its pursuit's return runway, else its assigned runway, else its filed destination) | *"Unable, {T} is inbound to {APT}, request vectors"* |
| From an instrument approach, the traffic lands another runway: an IFR follower anywhere on the approach, a VFR one only on the final inside the FAF or 5 nm, whichever is closer (outside that it is re-sequenced) | *"Unable, on approach for runway {rwy}, {T} is landing runway {rwy2}, request vectors"* |
| From base or final, the traffic lands another runway or is queued to enter another runway's pattern; from final, traffic with no runway | *"Unable, on {base\|final} for runway {rwy}, request vectors to follow {T}"* |
| Same-runway traffic behind the follower in the landing sequence, or with no place in it (a hold, a missed approach); from base or final, traffic still on a pattern entry unless it is a straight-in with the shorter path to the threshold; from downwind, an entrant whose downwind join point is more than 0.2 NM behind the follower | *"Unable, on {position} for runway {rwy}, {T} is not ahead of us, request vectors"* |
| From a pattern leg, traffic with no runway that is not ahead within ±60° of the follower's track (from upwind or crosswind, traffic on the downwind ahead is also accepted) | The same text, `{position}` also *"pattern entry"* for a follower on a pattern entry |
| From an instrument approach, traffic with no runway that is neither within ±60° of the track nor nearer the threshold than the follower | *"Unable, on approach for runway {rwy}, {T} is not ahead of us, request vectors"* |
| From a free pursuit, traffic with no runway outside ±60° of the track; from a pursuit that broke off its base or is turning out, new traffic behind it or on a pattern entry that is not a straight-in | *"Unable, {T} is not ahead of us, request vectors"* |
| From a pursuit that keeps a circuit (it broke off its base, is turning out, or returns to a pattern), new traffic landing another runway | *"Unable, {T} is landing runway {rwy2}, request vectors"* |

`{position}` is *upwind*, *crosswind*, *downwind*, *base*, *final*, *approach*, or *the go-around* (a closed-traffic climb reads *upwind*). A follower on a pattern entry is never refused for same-runway traffic; the pattern it is joining does the sequencing.

A downwind follower accepted behind an entrant that passes the entrant's join point before the entrant joins says *"unable to follow the traffic, extending downwind, request base turn"* and holds the downwind. A follow that re-sequences the follower and voids its landing clearance warns the RPO *"{Callsign} {summary} cancelled by FOLLOW, landing clearance RWY {oldRwy} cancelled"*.

### Approach Options

| Command | Effect |
|---------|--------|
| `TG` | Touch-and-go (establishes pattern mode if not already) |
| `TG MLT` / `TG MRT` | Touch-and-go, make left/right traffic on the go |
| `TG 28R` | Touch-and-go, runway 28R. Only the runway the aircraft is established for (or the queued pattern entry's, before it has a phase list) is accepted; another is refused with "Cannot clear for runway 30 — {callsign} is established for runway 28L", as `CLAND` is, and nothing changes |
| `TG 28R MLT` | Touch-and-go, runway 28R, make left traffic |
| `SG` | Stop-and-go (full stop then re-takeoff, establishes pattern mode) |
| `SG MLT` / `SG MRT` | Stop-and-go, make left/right traffic |
| `GO` | Begin takeoff roll immediately during a stop-and-go (bypasses auto-pause) |
| `LA` | Low approach (fly-through without touchdown, establishes pattern mode) |
| `LA 600` / `LA 6` / `LA KOAK+005` | Restricted low approach: never below the altitude, which must be at least 500 ft above the airport (7110.65 3-10-10). A three-digit altitude without a leading zero is feet as typed (`LA 600` = 600 ft, unlike `CM 150` = 15,000 ft). Below the minimum it is refused ("LA 5: a restricted low approach must be at least 500 ft above the airport (509 or higher) — 7110.65 3-10-10"). Readback "cleared low approach at or above six hundred, runway two eight right". Combines with the tail (`LA 600 MLT 28L 15`) and carries through a queued pattern entry and a `FOLLOW` join |
| `LA MLT` / `LA MRT` | Low approach, make left/right traffic |
| `COPT` | Cleared for the option |
| `COPT MLT` / `COPT MRT` | Cleared for the option, make left/right traffic |
| `COPT MLT 28L` / `TG MLT 28L 15` / `SG MRT 28R` / `LA MLT 28L` | The option (or touch-and-go / stop-and-go / low approach) on the current runway, then left/right traffic for the named runway — with an optional pattern altitude, as `CTO MLT 28R 15`. The clearance is flown on the runway the aircraft is established for; the next circuit is the runway transition described under `MLT 28R` in [Pattern Commands](#pattern-commands) (close parallels: climb straight ahead, crosswind beyond both departure ends; crossing runways: join through a midfield crossing). Readback: "Cleared for the option, Runway 28R, make left traffic Runway 28L". `TG 28R MLT 28L` names the landing runway first. |

TG, SG, LA, and COPT accept an optional `MLT`/`MRT` argument to set the traffic pattern direction on the go, optionally followed by the runway and pattern altitude for the circuit that follows (`COPT MLT 28L`, `TG MLT 28L 15`). An altitude given with another runway waits for that runway's transition circuit; any later altitude (`MLT 015`, a climb or descend, another modifier's altitude) replaces it, and a go-around clears it.

A `CM`/`DM` given in the pattern, or a runway-less option clearance with an altitude, holds the rest of the circuit (the queued legs too) at that altitude, not the published pattern altitude. A jet or turboprop's queued wrong-side midfield crossing adds or drops its teardrop to match the new altitude until it starts the crossing.

In the first slot a 1–2 digit token (with an optional L/C/R) is a runway, so a pattern altitude given alone needs three or more digits (`MLT 015` = 1,500 ft, `MLT 15` = runway 15); after a runway the altitude slot is unambiguous and the usual shorthand works (`MLT 15 15` = runway 15 at 1,500 ft).

On an aircraft cleared for an approach, `TG`, `SG` and `LA` keep the approach, like `CLAND` and `CLC`.

A runway the airport does not have is rejected. Without one, the side is inferred the way a go-around infers it: the side you last assigned, then the pattern the aircraft is already flying, then the runway's L/R suffix, then left traffic.

All four are also **pre-issuable** against a pattern entry that is still queued (`DCT VPCOL; ERD 28R` then `COPT`) — the clearance is applied when the entry builds its circuit, and any `MLT`/`MRT` takes effect immediately as the aircraft's standing pattern direction; a pattern runway named on it is applied when that entry builds its circuit. See the `CLAND` rows in the Tower Commands table for the full behavior.

### Approach Control Commands

Approach clearances use FAA [CIFP](#glossary) procedure data. Approach IDs can be full CIFP identifiers (e.g., `I28R`) or common shorthand (e.g., `ILS28R`, `RNAV17L`, `LOC30`, `VOR27`, `NDB16`; `RNAV17L` tries the `R` id first, then `H`). An approach's type is read from the CIFP route type of its final-approach legs, so a circling approach carries its real type but is typed by its exact id only. The runway number may be typed FAA-style without the leading zero — `I8R` resolves the same as `I08R`, and `ILS8R` the same as `ILS08R`.

| Command | Effect |
|---------|--------|
| `CAPP ILS28R` | Cleared ILS Runway 28R approach — navigates through the full procedure (IAF → IF → FAF → final) |
| `JAPP ILS28R` | Join ILS 28R approach at the approach fix on the aircraft's route, else the nearest IAF/IF ahead of the aircraft |
| `CAPPSI ILS28R` | Cleared straight-in ILS 28R (skips hold-in-lieu of procedure turn) |
| `JAPPSI ILS28R` | Join straight-in ILS 28R (skips hold-in-lieu) |
| `CAPPF ILS28R` | Forced approach clearance — marks the clearance as forced and, on the implied-PTAC branch, forces the capture on the implied-PTAC branch: the aircraft captures the FAC regardless of angle instead of busting through (overshoots and S-turns back). Approach scoring records `WasForced`. A `CAPPF DCT <fix>` to a final approach fix that is not an IAF is accepted at any turn angle (`CAPP` refuses over 90°, see Procedure turn). |
| `JAPPF ILS28R` | Forced join — marks the clearance as forced; approach scoring records `WasForced`. (Fix-based join path doesn't create an InterceptCoursePhase, so only the scoring tag applies.) |
| `PTAC 280 025 ILS30` | Position/Turn/Altitude/Clearance — turn heading 280, maintain 2,500, cleared ILS 30 |
| `PTAC L240 030 ILS28R` | PTAC with a forced turn direction: an `L` or `R` glued before the heading (any case: `PTAC r090 …`, `PTACF R180 040 RNAVZ28R`) makes the aircraft turn that way even the long way round; without one the shorter turn is unchanged. `PH` takes no direction (`PTAC LPH …` is refused: "PTAC turn direction needs a heading, not PH"). The reply reads `Turn left heading 240, descend and maintain 3000, cleared ILS runway 28R approach` (`Turn right …`; forced: the same with ` (forced)` trailing), and the pilot reads back *"turn left heading two four zero, descend and maintain three thousand, cleared ILS runway two eight right approach"* (7110.65 §5-6-2.a.1, §5-9-4.c.2; AIM 4-4-7.b.2). By voice, the "turn left/right heading …" PTAC phrases map to `PTAC L…`/`PTAC R…`; the "fly heading …" phrases map to the plain form |
| `PTAC PH PA ILS30` | PTAC keeping the assigned heading and altitude, explicit approach. `PH` means no new vector: while the aircraft is on no route and still steering to its assigned heading (mid-turn included), that heading stays and its turn direction stands, so a long-way turn is not reversed (7110.65 §5-9-4); with no assigned heading, a stale one (hold, procedure, a route behind it) or an aircraft no longer steering to it, `PH` takes the present heading and clears the turn direction. The reply reads `Fly present heading (250), descend and maintain 3000, cleared ILS runway 28R approach` (forced: ` (forced)` trailing); an explicit heading with no turn direction reads `Fly heading 280 …` |
| `PTAC PH PA` | PTAC with `PH` and `PA` as above, auto-resolve approach from expected approach or runway. `FPH` / `FCH` are unchanged: always the literal present heading |
| `PTAC 280 PA` | PTAC with explicit heading 280, `PA` altitude, auto-resolve approach. `PA` maintains the altitude still assigned (the last `CM`/`DM`/`CTO`/PTAC altitude, so on a `CTO 050` SID departure it reads "maintain 5000", unless a climb via or descend via was issued after it; a VFR `CM A…`/`CM B…` bound is not one); with none, it is the present altitude rounded to 100 ft toward the direction of travel (toward the altitude target when it is 50 ft or more away, else by vertical speed of 100 fpm or more, else the nearest 100 ft). The reply still reads "maintain {altitude}". Every PTAC records its altitude as the assigned altitude and cancels climb via, descend via, crossing floors and ceilings and expedite; a PTAC on a SID or STAR draws no "vectored off procedure without an altitude assignment" warning and no level-off. A standalone `PA` never keeps the assigned altitude (see [Speed Management](#speed-management)) |
| `PTACF 280 025 ILS30` | Forced PTAC — same as PTAC but forces the capture instead of busting through an intercept beyond the capture rule. Aircraft captures the FAC regardless of intercept cut, overshoots laterally, and S-turns back onto the localizer under `FinalApproachPhase` control. Use when vectoring onto final at a steep angle is intentional. All `PTACF` forms mirror `PTAC` (`PTACF PH PA ILS30`, `PTACF PH PA`, `PTACF 280 PA`, bare `PTACF`). |
| `JFAC ILS28R` | Join final approach course / localizer — **lateral only**: turn to intercept and track the final approach course while holding the last assigned altitude and speed. Does **not** authorize a glideslope descent; issue `CAPP` to clear the aircraft for the approach (begin the descent). |
| `APPS` | List available approaches for the aircraft's destination airport, each as "{readback name} ({CIFP id})", e.g. `ILS runway 30 (I30)`, `LOC BC B (LBC-B)` |
| `APPS OAK` | List available approaches at a specific airport |

`JFAC` also accepts aliases `JLOC` and `JF`. Unlike `CAPP`, `JFAC`/`JLOC` is a vector to join the localizer, not an approach clearance: the aircraft maintains its assigned altitude and speed and descends on the glideslope only after a subsequent `CAPP`. The reply and the pilot read "join the localizer runway 28R" for an ILS, LOC, LDA, SDF or IGS approach and "join the final approach course runway 28R" for any other, never "approach". `JRADO`/`JRADI` read "fly present heading, intercept the SJC 270 radial outbound" (or inbound), `JAWY` "fly present heading, join V334", and `RWY` "runway 28R".

**Rich approach forms** — All approach commands (CAPP, JAPP, CAPPSI, JAPPSI, CAPPF, JAPPF) support combining navigation with the clearance (note: `PTAC`/`PTACF` do not; they're always heading+altitude+clearance in one shot):

| Command | Effect |
|---------|--------|
| `CAPP AT SUNOL ILS28R` | Navigate to fix SUNOL, then fly the ILS 28R |
| `CAPP DCT SUNOL ILS28R` | Direct to SUNOL, then fly the ILS 28R |
| `CAPP DCT SUNOL CFIX A034 ILS28R` | Direct to SUNOL, cross at or above 3,400, then ILS 28R |
| `JAPP AT SUNOL ILS28R` | Navigate to SUNOL, then join ILS 28R at nearest fix |
| `JAPP DCT SUNOL ILS28R` | Direct to SUNOL, then join ILS 28R |
| `CAPPSI DCT SUNOL ILS28R` | Direct to SUNOL, then cleared straight-in ILS 28R |

**CFIX altitude prefixes:** `A034` = at or above 3,400, `B034` = at or below 3,400, `034` = at 3,400.

**Heading intercept (implied PTAC):** When an aircraft is being vectored (has an assigned heading **and no nav route**) and you issue a bare `CAPP` (no AT/DCT fix), the aircraft maintains its present heading and intercepts the final approach course — equivalent to an implied PTAC.

A hold clears the assigned heading when it starts, so an aircraft in a hold has no vector to intercept from. If the aircraft has a nav route (e.g. you previously issued `DCT FIX`) and its heading meets the final approach course at more than 90°, CAPP builds the published procedure instead. A heading that meets the course at 90° or less stays a vector even with a route (a `CFIX` puts one there): the aircraft builds no procedure turn or hold-in-lieu, joins the course at its cut like `JLOC` rather than busting through at 30°, and flies a `CFIX` crossing at an approach fix on the final ahead of the join after the intercept; a crossing at a fix the join is already past is dropped. AT/DCT fixes always override heading intercept, and a `CAPP DCT` to the procedure turn's fix still flies the course reversal.

The pilot asks for vectors when a `CAPP` on a vector, `PTAC`, `JFAC` or `JLOC` has not reached the centreline after the turn onto the heading, plus the time to the centreline, plus the larger of 60 s and 25% of that time, never under 180 s.

**Re-clearing the approach already cleared:** a plain `CAPP` (no `AT`/`DCT`/altitude, not `CAPPF`; bare, it means the active approach unless `EAPP` named a different one or a visual) for the approach the aircraft is already cleared for continues it where it is: on final, intercepting, flying the approach's fixes, or in a hold-in-lieu or procedure turn. It does not restart at the filed transition, fly another circuit or warn "approach cancelled by CAPP".

The reply reads `Cleared {id} approach, runway {rwy}` (the spoken form as for any `CAPP`), the speed cancellation above applies again, and the new transmission replaces pending `WAIT`s and conflicting queued blocks as any new transmission does.

`JFAC ILS28R, CAPP ILS28R` does the same on final or intercepting, and while the aircraft flies the approach's fixes it joins the final course and is then cleared in place. A different approach, `CAPPF`, an `AT`/`DCT`/altitude form, an ATC hold, a missed approach and a pattern circuit's final are handled as before.

The same visual clearance again changes nothing: `CVA {rwy}` for the visual the aircraft is already cleared for, or a bare `CAPP` with that visual expected, with the same `FOLLOW` traffic or none, keeps the path it flies (a pattern entry included), its speeds, its queued blocks and pending `WAIT`s and its landing clearance, re-checks no in-sight report or weather and warns nothing. The pilot reads it back as the first clearance (`Cleared visual approach runway {rwy}`).

A `FOLLOW` added, removed or changed, `CVAF` or `CAPPF`, an airport-level `CVA` (`CVA OAK`) and a different runway clear the visual afresh, with the "cancelled by" warning. A visual voided by a go-around or lost visual reference is no clearance to repeat, so `CVA {rwy}` after it is a new clearance.

**Deferred clearance altitudes:** a `CAPP` given while the aircraft is still on a STAR appends the approach's fixes after the STAR fix the approach joins (the connecting fix). The aircraft keeps its last assigned altitude until it is past that fix; after it the approach's published altitudes bind, including floors below the assigned altitude, while a ceiling above it never makes the aircraft climb. The assigned altitude stays shown. A `DCT`/`DCTF` onto the active procedure that skips the connecting fix moves it to the direct's fix (AIM 5-4-7.f), and clearing the same approach again past it keeps the approach altitudes in force. Under `DVIA` the STAR's altitudes drive the descent through the transition.

**In-trail speed restated with the clearance:** An approach clearance cancels previously assigned speeds (7110.65 §5-7-1.d).

When the simulated approach controller is holding the arrival to an in-trail speed reduction (the *Space arrivals behind traffic on the runway* setting), that reduction stays in force, so `CAPP` and `PTAC` (and their forced variants) restate it in the terminal log as §5-7-1.c requires: `NCT → UAL123: maintain 180 knots (in-trail spacing, restated with the approach clearance)`.

Nothing is restated when no reduction is in force, or when the standing instruction is the simulated tower's "reduce to final approach speed".

**Approach clearance and earlier speeds:** a clearance that applies (`CAPP`, `JAPP`, `CAPPSI`, `JAPPSI`, `CAPPF`, `JAPPF`, `PTAC`, `PTACF`, `CVA`) cancels the speed assigned before it: the assigned speed, floor, ceiling and Mach, the STAR's last crossed published speed, and the speed reverts of earlier crossing restrictions, so passing such a fix no longer restores a cancelled speed. Each fix whose crossing speed an earlier transmission set (`CFIX` with a speed, constrained `DCTF`, `DVIA SPD n FIX`) takes its published speed back, the cleared approach's (its cleared transition, then its common legs), else the active STAR's, else none; a pending clearance does so when it is issued. Crossing altitudes stay. A speed given anywhere in the clearance's own transmission, in its own block or in an earlier one (`SPD 180, CAPP ILS28R`, `SPD 180; CAPP ILS28R`, also `SPEEDF`, `MACH`, `RFAS`), is restated with it and stands, and so does a crossing speed of the clearance's own transmission on its fix; a refused clearance cancels nothing (7110.65 §5-7-1.c, d; AIM 4-4-12.g).

**Approach readbacks:** the pilot reads back the approach with its type and variant before the runway (7110.65 §4-8-1): `CAPP ILS28R` is *"cleared ILS runway two eight right approach"*, `CAPP RNAV28RZ` *"cleared RNAV Zulu runway two eight right approach"*. `CAPPSI` reads *"cleared straight in ILS …"*, `JAPP` *"join the ILS …"*, `JAPPSI` *"join the straight in ILS …"*. A `DCT` or `AT` fix and a `CFIX` crossing are read first (*"cleared direct sunol, cross sunol at or above three thousand four hundred, cleared ILS …"*). `PTAC` reads *"fly heading two four zero, descend and maintain three thousand, cleared ILS …"* (*"fly present heading"* for `PH`, "maintain" for `PA`), or *"turn left heading two four zero, …"* when the heading carries `L`/`R`. `EAPP` reads *"expect localizer runway two eight right approach"* for every type. A circling approach (no runway) is not cleared by `CAPP`.

**Intercept angle:** `PTAC` and `CAPP` on a heading are accepted at any angle; the pilot captures the course when the intercept is within the capture rule and otherwise busts through (below). `PTACF`/`CAPPF` force the capture at any angle. `JFAC`/`JLOC` have no limits: they are a vector, not an approach clearance, so the approach grade judges neither their angle nor their distance and no "Illegal intercept" warning is raised; a `JFAC`/`JLOC` capture made after a `CAPP` is graded like a `CAPP` one. The grade judges the angle per 7110.65 §5-9-1 TBL 5-9-1 (max 20° within 2 nm of the approach gate, max 30° beyond, 45° for helicopters beyond), see Approach scoring.

A `CAPP` issued on a vector steeper than that table (judged on the track made good in the wind) warns the instructor "CAPP {approach}: {cut}° intercept exceeds 7110.65 5-9-2 TBL 5-9-1 maximum {limit}°", with " — expect overshoot" when the cut is over 30°. A vectored `CAPP` cutting more than 30° (up to 90°) joins rather than busting through: it starts its turn at the lead a 30° cut needs, goes through the course and corrects back. When the far-side overshoot passes full-scale localizer deflection the pilot reports once, "went through the localizer, correcting back." ("the final approach course" without a localizer). `JLOC`/`JFAC`, `PTACF`, a `CAPP` with no vector and `CVA` joins are unchanged.

**Localizer bust-through detection:** When an aircraft on a heading intercept crosses the final approach course but its heading is too far off to capture, the pilot says "unable, passing through the localizer" and the approach is cancelled. "Too far off" is the capture rule: more than 30° (45° for a helicopter) from the final approach course and, on a straight-in, from the runway number too, the smaller of the two counting; the assigned heading counts against the runway number as well. The aircraft continues on its current heading. `PTACF`/`CAPPF` force the capture and never bust through.

**Entry fix:** A `CAPP` or `JAPP` whose route, `DCT` or `AT` fix lies on one of the approach's transitions enters the approach at that fix, never back at the transition's first fix, and lists no fix twice: with the aircraft past SNS, `SNS ZEBED ZEBED MINCK` becomes `ZEBED MINCK`. Adjacent legs at the same fix are one approach fix, with the arriving leg's altitude. `JAPP` prefers the approach fix on the route over the nearest IAF; with none on the route it joins at the nearest IAF/IF as before.

**Crossing carried into the approach:** A `CFIX` given before `CAPP`/`JAPP`, or in the clearance itself, at a fix the approach flies stays on that approach fix as the controller's crossing: its altitude always, its speed only when given in the same transmission as the approach clearance (7110.65 §5-7-1). It replaces the published restriction at that fix only; past it the published altitudes govern. A `CFIX` at a fix the approach does not fly is not carried.

**Hold-in-lieu:** When a procedure includes a hold-in-lieu of procedure turn at an IAF, `CAPP` or `JAPP` to that IAF (by route, `DCT` or `AT`) flies one circuit, starting when the aircraft reaches the fix, at the hold leg's published minimum altitude (KMRY I10R at ZEBED: 2,600) whatever crossing was given there, climbing to it when below; a `DM`/`CM` in the hold still wins. The fixes past the hold follow it, and until then the nav route lists them. `CAPPSI`/`JAPPSI`, a heading that intercepts the final approach course and a NoPT segment fly no circuit.

**Procedure turn (PI):** When the published approach has a charted procedure turn (e.g. KCCR X19R via the KTLIN transition), `CAPP` automatically engages it per AIM 5-4-9 when **any** of the following is true: (a) the aircraft is entering via the PI-bearing transition (e.g. KTLIN is in the nav route as the PT anchor), (b) you issued `DCT <fix>` to the PT anchor as part of CAPP, or (c) the aircraft's heading vs the inbound FAC exceeds 90° (no straight-in possible).

The aircraft crosses the fix, flies the published outbound radial, executes the 45°/180° course reversal at the published PT altitude (capped at 200 KIAS, AIM 5-4-9.c), and intercepts inbound on the FAC.

In the turn a `SPD` (including `+`/`-`) above 200 kt is refused by the pilot: "unable, procedure turn". `SPDN` and `SPEEDF` are flown above 200 kt, and the cap returns on the first tick after a later plain speed instruction replaces them.

`CAPP DCT <fix>` to the final approach fix when that fix is not also an initial approach fix is flown straight in, so when the turn there onto the final approach course exceeds 90° the pilot refuses "Unable, straight-in from present position, request vectors" (7110.65 4-8-1.a.3: a direct to the FAF is for an FAF that is also an IAF). `CAPPF` is accepted at any angle.

The leg to the PT fix flies the fix's published altitude only when the transition has a published leg into it. A turn flown first (any `JAPP`, a `CAPP` or `DCT` straight to the fix) holds the assigned or `CFIX` altitude, else the present altitude, to the fix; the fix releases a held altitude. From outbound until established inbound the aircraft flies the turn's minimum altitude, down to it and up to it; an altitude you hold below the minimum is kept, and the aircraft still turns inbound after the 1-minute outbound leg.

The PT is **not** engaged when the aircraft is on a NoPT transition (a published feeder marked NoPT — modeled in YAAT as any transition without a PI/HM/HF/HA leg) — the chart guarantees the geometry, so CAPP just navigates the inbound. `CAPPSI`/`JAPPSI` skip the PT but reject with an error when the intercept angle exceeds 90° and a course reversal is published — vector to final or use `CAPP` to fly the published procedure.

**Commands to an aircraft cleared for an approach** — what each does once `CAPP`/`JAPP` is in force, on any leg (intercept, fixes, procedure turn, hold-in-lieu, final):

- **Keep the approach:** every speed command including `SPDN` (plain `SPD`/`RFAS` are still refused with "unable" inside 5nm final, and a `SPD` above 200 kt in the procedure turn with "unable, procedure turn"), the landing and option clearances (`CLAND`, `CLANDF`, `LAHSO`, `COPT`, `TG`, `SG`, `LA`), `CLC`, the runway exits (`EL`, `ER`, `EXIT`), `FOLLOW`, a bare `WAIT`, and `CIFR`.
- **Cancel the approach:** a heading, `DCT`, or hold command, and a go-around with a heading, `RH` or `MLT`/`MRT` (an altitude-only one keeps it). A `GA` outside the final approach fix ends it as well.
- **Altitude assignments (`CM`, `DM`, `CMN`/`DMN`, `EXP <alt>`):** outside the final approach fix the approach is kept and the altitude is held "maintain until established" (AIM 5-4-7.f) in place of the published altitudes, even below a published step-down or the procedure turn's minimum.

  It is released and the published altitudes resume at glideslope capture, or when the aircraft sequences its next fix. An aircraft held above the glideslope keeps the altitude until it crosses the published final approach fix, then descends to the glideslope from above; one held below captures only when the glideslope comes within 50 ft of the held altitude. Inside the final approach fix the same command cancels the approach.
- **`GA`:** never refused for position. Outside the published final approach fix on an instrument approach (in the procedure turn, in the hold-in-lieu, or beyond the FAF distance along the final course) it ends the approach and flies the given heading else the present heading; within the FAF distance a bare or altitude-only `GA` joins the final course and flies the published missed approach. A `GA` altitude below field elevation plus 500 ft is refused whole. See *`GA` outside the final approach fix* under the Pattern commands.

"Inside the final approach fix" for the altitude rule means established on the final and no further out than the runway's published FAF distance (5nm when none is published), not the 5nm speed gate. For the `GA` rule it means within the cleared procedure's own FAF distance along its final approach course from the landing threshold (past the threshold counts as inside; with no procedure FAF, the runway's published FAF distance, then 5nm).

**Expect approach:** `EAPP I28R` tells the pilot to expect the ILS 28R approach. This sets the expected approach on the aircraft state (visible in the data grid), programs the approach fix names for display, and assigns the approach's runway as the aircraft's `DestinationRunway` — matching real-world phraseology where "expect ILS Runway 28R" implies arrival runway 28R. That runway outlives the STAR: a later heading or direct that ends the STAR keeps it.

If a STAR is already loaded, its runway-transition fixes for the new runway are appended to the live navigation route so the published radar-vector tail enters the route immediately, without waiting for `CAPP`. A `JARR` issued after `EAPP` (no prior `RWY`) picks up the runway transition too. Does not clear the aircraft for the approach.

`EAPP VIS28R [airport]` (alias `EXPECT`) expects a **visual approach** to runway 28R (7110.65 §4-7-10.d, "expect visual approach runway"): *"Expect visual approach runway 28R"*. The runway comes from the navigation data, not CIFP, so a runway with no published approach can be expected too; an unknown one is refused (*"Unknown runway 28R at OAK"*). Autocomplete offers `VIS{rwy}` for each runway end of the destination after the instrument approaches.

It writes what the procedure form writes — the expected approach (`VIS28R`), the `DestinationRunway`, and the STAR's runway transition. The pilot reads it back as *"expect visual approach runway two eight right"*, and `SEAPP` answers *"Expecting the visual approach runway 28R"*.

A visual expectation names no procedure: bare `CAPP` clears the expected visual rather than picking a CIFP approach for the runway, and bare `JFAC` is refused (*"Unable, expecting a visual approach; clear it with CVA"*). `CVA` (either form) sets the expected approach to the visual it clears.

A `CVA 28R` reads back *"cleared visual approach runway 28R"*, then *", left traffic"* / *", right traffic"* and *", follow the traffic"* when given (the RPO terminal names the callsign instead); a bare `CAPP` that clears an expected visual reads back the same way. `CVA`, `CVA <airport>`, `CVAF` and `CVAF <airport>` can all be typed; signature help shows the bare, Airport and Runway forms.

**Force direct to:** `DCTF` works like `DCT` but bypasses the check that the target fix must be on or ahead of the current route.

**Visual approach:** `CVA 28R` clears the aircraft for a visual approach to runway 28R. No CIFP procedure is required — the aircraft navigates visually. **Requires an IFR flight plan**; VFR pattern entry uses `ELD`/`ERD`/`SI`.

Per 7110.65 §7-4-3 the pilot must have reported **either** the field in sight (`RFIS`/`RFISF`) when number-one, **or** the preceding traffic in sight (`RTIS`/`RTISF`) when given a `FOLLOW` clause — a following aircraft need not report the field (§7-4-3.c.2 NOTE). Without the required report `CVA` is rejected (*"Field not in sight — issue RFIS first"* / *"Traffic not in sight — issue RTIS first"*). With the pilot-reaction delay on, the check runs when the clearance is issued, not after the delay: a `CVA` (or a bare `CAPP` that clears an expected visual, which runs the same code) without the report is refused at once, with no *"Pilot complying in Ns"* and no readback, and the solo pilot says *"unable the visual, negative field in sight."* / *"unable the visual, negative contact on the traffic."* The same holds for any delayed clearance the immediate command would refuse. If an earlier delayed command still pending on the aircraft carries a report or a forced clearance (`RFIS`, `RTIS`, `FOLLOWF`, `CVAF`, a pattern entry, `EAPP`, `APT`), the new one is judged when it fires, and a refusal then appears as a `[Deferred] could not apply` warning.

`CVA` takes `CVA [runway] [airport] [LEFT|RIGHT] [floor] [FOLLOW callsign]`, the runway first: `CVA 28R OAK` names the airport too, `CVA OAK` is the airport-level form, and a bare `CVA` uses the aircraft's destination. `FOLLOW` and `LEFT`/`RIGHT` are never read as a runway. An airport before the runway is refused (*"CVA takes the runway before the airport: CVA 28R OAK"*), as is any other stray argument (*"Unexpected CVA argument 'X'; expected CVA [runway] [airport] [LEFT|RIGHT] [floor] [FOLLOW callsign]"*).

**Airport-level `CVA`** ("cleared visual approach to (airport)", 7110.65 §7-4-3.c.4) is for a field with no control tower. At a **towered** field a bare `CVA` clears the visual to the runway of the expected approach (`EAPP VIS28R` or `EAPP I28R`) or the arrival runway already assigned; with none it is refused: *"Unable, say the runway for a visual approach to OAK"*.

At an untowered field the pilot picks the runway — the one the controller already named (the expected visual, else the destination runway, when the airport is the destination), else among the room's active arrival runways, else among every runway end of the airport.

Ends past the tailwind limit (10 kt dry, 5 kt wet) are dropped, then the end with the most headwind wins (the aircraft's track breaks ties); in calm (under 5 kt), variable or no wind the straight-in end most nearly aligned with the track wins. In live weather the wind is the airport's own reported wind and gust, else the nearest station's within 50 NM.

Landability is judged per end: an end the type cannot land on is skipped, and the other end of that runway can still be picked.

The reply names the pick (*"Cleared visual approach to OAK, landing runway 28R"*, read back as *"cleared visual approach to OAK, landing runway 28R"* with *left/right traffic* when given, and spoken with the field's name and no "Airport", e.g. *"…to Petaluma, landing runway two nine"*); with no landable runway it is *"Unable, no runway at OAK long enough to land"*, and `CVA OAK FOLLOW x` at an untowered field is *"Unable, FOLLOW needs a runway for a visual approach to OAK"*.

Towered means the airport has a tower facility (`Atct`, `AtctTracon`, `AtctRapcon`) in the room's own ARTCC config, a scenario roster ARTCC's config, or a geographic neighbour ARTCC's config; any other airport is untowered.

Visual separation is not authorized behind a **super**, so `CVA … FOLLOW` a super is refused. **Weather minimums are enforced** (7110.65 §7-4-3.b / AIM §5-5-11.b.1): `CVA` is rejected below a 1000 ft ceiling or 3 SM visibility (*"Unable, … weather below visual approach minimums"*).

The check uses the weather YAAT resolves for the destination — a field with no station of its own is judged on area weather interpolated from nearby stations (the §7-4-2 "reasonable assurance" proxy); only a scenario with no weather at all skips the gate entirely.

Note the practical envelope at exactly 1000/3: the pilot can hold the field in sight out to roughly 5 nm at pattern altitudes (farther from above the haze layer), so a 3 SM visual is a close-in conversion, not a 10-mile sequence.

A wide-angle join (>90° off the final course) additionally requires a reported ceiling of at least 2500 ft AGL — a **sim margin**, stricter than the regulation (a visual only requires "clear of clouds"), chosen because the fixed 2000 ft AGL IFR downwind would otherwise be built inside or scraping the deck and the pilot would immediately break off with nothing in sight (*"Unable, ceiling … too low for a visual pattern entry — vector for a closer join"*).

The one-shot **`CVAF`** (`VISUALF`, RPO-only, rejected in solo training) folds the required `RFISF`/`RTISF` into the clearance so no separate report is needed, and bypasses the weather gates. Pattern-entry geometry is sized for an IFR aircraft being vectored from cruise: downwind altitude is held at 2000 ft AGL above the field (clear of standard 1000 ft VFR pattern traffic), and parallel-runway pattern deconfliction does not apply. Options:

| Command | Effect |
|---------|--------|
| `CVA 28R` | Cleared visual approach runway 28R (requires RFIS first) |
| `CVA 28R OAK` | Visual approach runway 28R at OAK (the airport defaults to the destination) |
| `CVA OAK` | Airport-level visual approach: the pilot picks the runway at an untowered field; refused at a towered one (a bare `CVA` there clears the expected visual) |
| `CVA 28R LEFT` | Visual approach with left traffic pattern |
| `CVA 28R RIGHT` | Visual approach with right traffic pattern |
| `CVA 28R FOLLOW AAL123` | Visual approach following AAL123 (requires RTIS first; not authorized behind a super) |
| `CVA 28R RIGHT A025` | Visual approach flown no lower than 2,500 ft until cancelled (see the `A025` floor under pattern entry) |
| `CVA 28R 025` | The same floor without the `A`: a bare 2–4 digit token after the runway (not an airport id, not right after `FOLLOW`) is the at-or-above floor, as `CVA 28R A025` |
| `CVAF 28R` | Forced visual approach — bypasses the RFIS/RTIS prerequisites and the weather gates (RPO-only) |

The aircraft execution path depends on the angle between its heading and the final course. The heading is the assigned one (an `FH` in the same transmission or still standing, even mid-turn) when the aircraft, holding it, meets the runway's extended centerline ahead, before the threshold and within 30 nm of it; otherwise it is the current heading. The pattern-entry ceiling margin above judges the same angle:
- **Straight-in** (≤30° off final course): flies directly to final approach and landing. With no usable assigned heading the join stays the straight-in whatever the aircraft's place short of the threshold, and an aircraft established over the runway (between the threshold and the departure end, within 0.1 nm of the centerline and 5° of the course, at most 100 ft above the threshold) keeps it too
- **Angled join** (30°–90° off; up to 120° on a usable assigned heading): on a usable assigned heading, holds that heading and turns onto final where it meets the centerline (`FH 260, CVA 29R` at KFAT joins on 260). A pilot who has not reached the centerline by its predicted time (the turn onto the heading and the leg along it, plus a minute, at least three minutes) says *"unable to join the final for runway 29R, request vectors"* and the approach is cancelled; otherwise navigates to an intercept point (5 nm from the threshold for a jet, 3 nm for other types), then final. Inside that point, with the point behind the aircraft, an aircraft with no usable assigned heading holds its own heading and intercepts the final where that heading meets the extended centerline, when that is at least 1.5 nm (jet) / 1.0 nm (other) from the threshold, and does so outside the pattern-entry ceiling margin; otherwise it enters the pattern (all distances are YAAT judgement values). Past 90° and up to 120° off, a base vector joins the same way, with no pattern entry. When that join from an assigned heading is too high to descend onto the final (the base-descent check rates it Marginal or worse), the pilot refuses the clearance, *"Unable, too high for runway 29L, request vectors"*, and keeps the heading and altitude; `CVAF` and `FOLLOW` skip this check, and a join from the current heading keeps the 90° limit
- **Pattern entry** (>90° off from the current heading, >120° off a usable assigned heading, or past the join: beyond the landing threshold along the runway heading, or the angled case above with no own-heading intercept): enters downwind → base → final, never aimed behind the aircraft: it continues the downwind at its own offset, turns base now, or joins the downwind ahead holding its present altitude until abeam; a wrong-side aircraft (between parallels, or against a typed `LEFT`/`RIGHT`) rejoins the standard downwind (all YAAT judgement; see [approach-and-pattern-geometry.md](docs/approach-and-pattern-geometry.md))

`CAPP`, `CAPPSI` and `JAPP` judge their intercept angle (the procedure-turn trigger and the straight-in refusal) from a usable assigned heading the same way.

The `FOLLOW` option requires the pilot to have reported traffic in sight first (via `RTIS`/`RTISF` in RPO mode, or structured `RTIS` in solo training). The follower adjusts speed and extends downwind to maintain visual separation from the leader. See [Pattern Commands](#pattern-commands) for follow behavior details.

In solo training, a plain `CVA` clearance can produce a Session Report Advisory / Visual warning until the aircraft has reported the field in sight; `RFIS <clock> <miles>` records that proof and uses the same field-acquisition path as the visual-approach workflow.

**Field/traffic in sight:** Aircraft on an active visual approach automatically report "field in sight" or "traffic in sight" when detection conditions are met (forward hemisphere, within visibility range, below ceiling). Once on the visual, the pilot must keep **either** the field **or** the followed traffic in sight at all times (AIM §5-5-11.a.3).

Losing the traffic while still holding the field cancels the follow and hands separation back to the controller (*"lost sight of the traffic, field in sight"* plus a radar-separation-required warning) — the visual itself continues.

Losing the field while still following is legal and silent. Losing the **only** reference ends the visual: on short final (at/below 1000 ft AGL) the pilot goes around, announcing the reason (under the automatic go-around for the reference lost, **Traffic spacing** for the traffic and **Approach quality** for the field; off, the pilot reports the loss and keeps the approach); farther out the pilot levels off, holds present heading, and transmits *"unable the visual, lost sight of …, request vectors"* — the clearance is voided and a fresh `CVA` (after a new report) is required to resume.

RPO mode can still use shorthand `RFIS`, `RTIS <callsign>`, `RFISF`, and `RTISF`; solo-training students must use descriptive forms so the Session Report can score the actual advisory content.

`RTIS <clock> <miles> <direction> <type> [altitude]` issues FAA-style traffic information, resolves the best-matching target, records proof for that recipient-target pair, and then runs the same visual-acquisition behavior as callsign `RTIS`.

Matching is tolerant rather than exact (FAA 7110.65 §2-1-21; AIM §4-1-15): candidates must fall within realistic per-field bands — clock ±2 hours (±4, and de-weighted, when the recipient is itself maneuvering, since its clock reference is swinging), distance ±2 NM, direction within one octant, altitude ±500 ft — and the lowest-weighted-error candidate wins.

The altitude is **optional** (`RTIS 3 5 W B737` for "altitude unknown" VFR traffic). A call where every field is spot-on (clock within an hour, distance within a mile, exact direction, altitude within a hundred feet) scores clean; a within-tolerance but noticeably-off call still resolves and proves the advisory but adds a low-severity "traffic advisory imprecise" coaching note.

Example: `RTIS 3 5 W B737 024` renders *"Traffic, 3 o'clock, 5 miles, westbound, Boeing 737, 2,400, report it in sight."* `RFIS <clock> <miles>` renders *"Field's at your 11 o'clock, 18 miles, report it in sight."* and records field-in-sight proof for solo visual-approach scoring.

**VFR-style traffic advisories:** alongside the radar-style clock form, three simpler descriptive forms cover plain VFR-tower traffic calls. All three resolve the best-matching aircraft (same tolerant matching and graded "imprecise" coaching note as the clock form), then run the same visual-acquisition behavior, so they work as drop-in `RTIS` alternatives in both RPO and solo-training modes.

- **Relative position** — `RTIS <pos> <miles> <type>`, where `<pos>` is one of `NOSE`, `NL`, `NR`, `L`, `R`, `LR`, `RR`, `TAIL` (octants off the nose). Example: `RTIS NR 2 C172` renders *"Traffic, off your nose and to the right, 2 miles, a Cessna, report it in sight."* The relative-octant method is an intentional informal VFR-tower convention (not codified in 7110.65, which defines only clock and cardinal-compass azimuth); a target within one octant (±45°) and ±2 NM of the call resolves.
- **Pattern leg** — `RTIS <leg> <L|R> <miles> <rwy> <type>` (leg `UW`/`XW`/`DW`/`BASE`/`FINAL`; omit the side for `FINAL`). Example: `RTIS BASE R 2 28R M20P` renders *"Traffic, 2-mile right base for runway 28R, a Mooney, report it in sight."* (7110.65 §3-10-4). Each candidate is classified from its active pattern/final phase; the leg, side, and distance (±2 NM) must match.
- **Landmark / VFR reporting point** — `RTIS OVER <fix> <type>`, where `<fix>` is a navigation fix or VFR reporting point identifier (e.g. `VPCOL`). Example: `RTIS OVER VPCOL C172` renders *"Traffic, over Oakland Coliseum, a Cessna, report it in sight."* (7110.65 §2-1-21.b.1). A target within 2 NM of the reporting point resolves; the spoken friendly name comes from the fix's pronunciation data.

All three forms can be spoken via the speech recognizer ("traffic off your nose and to the right, two miles, a Cessna"; "traffic on a two-mile right base for runway two-eight right, a Mooney"; "traffic over the Oakland Coliseum, a Cessna") — landmark names resolve to their fix identifier through the pronunciation pre-pass.

`RTIS` and `RFIS` **fail soft**: if the pilot can't acquire the target on the first check, the command still succeeds, the pilot reports a diagnostic-free readback (e.g. *"Negative contact, LEAD, looking"* (the RPO terminal's line; the spoken and solo forms drop the traffic callsign), *"Negative contact, KOAK, on top, looking"*, *"in the turn, looking"*, *"the field is behind us, we'll look for it after the turn"*), and the pilot keeps re-checking acquisition each tick.

A traffic lookout (`RTIS`) is not open-ended: after two minutes of sim time, or when the airborne pilot touches down, the pilot stops looking and reports once "still negative contact on that traffic" (the RPO terminal adds the traffic's callsign). A new `RTIS` re-arms it. Field lookouts (`RFIS`) do not lapse.

When the target becomes acquirable — traffic enters the forward hemisphere, pilot rolls out of the turn, ownship descends through a deck, distance closes — the pilot reports *"traffic in sight"* / *"field in sight"* (announced via orange WRN notifications so the controller sees the resolution) and the look-state clears. The specific failure reason (cloud layer code, distance, hemisphere, bank state) is surfaced to the RPO through the command response only — never to the pilot readback.

A second visual-acquisition command replaces the prior looking state; target leaving the simulation, destination cleared, or an approach-procedure reset silently clear it. Hard failures are still hard: a structured `RTIS` with no traffic within tolerance, bare `RTIS` with no callsign, a callsign not on frequency, or `RFIS` with no destination / destination not in the nav database returns an immediate error.

(A structured `RTIS` no longer fails on ambiguity — it picks the best-matching traffic — but a `SAFAL` still requires an unambiguous target and fails rather than guess.) The forced variants `RTISF` / `RFISF` set the flag directly with no acquisition check and no looking state, and are rejected in solo training mode.

**Position reports (`REPORT`):** `REPORT <what>` asks the pilot to report an event back when it happens, rather than now (unlike `RFIS`/`RTIS`, which the pilot answers immediately). The pilot acknowledges on receipt (*"will report turning base"*) and voices the actual report when the event occurs, as a normal pilot radio transmission (terminal SAY line plus TTS).

- **Pattern leg** — `REPORT BASE`, `REPORT FINAL`, `REPORT CROSSWIND` (`XW`), `REPORT DOWNWIND` (`DW`). The pilot reports *"turning base runway 28R"* when the leg begins. **Repeats every circuit** — a closed-traffic aircraft reports the leg on each lap until cancelled or it lands full-stop (a touch-and-go keeps reporting). Rejected if the aircraft is not in the pattern.
- **Midfield downwind** — `REPORT MIDFIELD` (no alias). The pilot reports *"midfield left downwind runway 28R"* (right for right traffic) each circuit when the aircraft reaches midfield on the downwind. Armed late or joined late, the wording follows the position: *"left downwind runway 28R, past midfield"*, or *"…, abeam the numbers"* from abeam the threshold on. The readback is *"will report midfield downwind"*. When armed it replaces the unarmed midfield-downwind reminder.

  A join (midfield crossing, 45-degree entry, rebuilt leg) that hands over within 0.5 nm of midfield with `REPORT DOWNWIND` also armed gives this one call in place of *"turning downwind"*.

  A 360 or same-runway rebuild does not repeat it; a switch to the parallel's downwind reports once more with the new runway, and a crossover reports on the landing downwind. Rejected if the aircraft is not in the pattern; accepted inbound with a pattern entry queued, or on base in closed traffic.
- **N-mile final** — `REPORT 5 FINAL` (or `REPORT FINAL 5`). The pilot reports *"5-mile final runway 28R"* once, when the aircraft reaches that distance from the threshold. One-shot. Rejected if no runway is assigned; only fires for an aircraft inbound to land.
- **At a fix** — `REPORT SUNOL`. The pilot reports *"passing SUNOL"* once, when the aircraft reaches the fix. One-shot. The fix name is any 2+ character token that starts with a letter and holds letters and digits only (`REPORT OAK30NUM`), and is not a cancel or leg word; it is armed only if the nav database knows it, otherwise rejected.
- **Reaching an altitude** — `REPORT REACHING 050`. The altitude takes the same forms as other altitude arguments (`050`, `5000`, `FL250`, `KOAK+010`); unlike `CM A025`, a leading `A` is a plain altitude, not "at or above", and `B` is not accepted. The pilot acknowledges *"will report reaching 5,000"* and reports once, when the aircraft crosses the altitude between two samples or levels on it: *"level 5,000."* whenever it levels on the altitude, else *"passing 5,000 for 7,000."* (the assigned altitude; with none assigned the "for" part is dropped). It lapses silently when the assigned altitude stops short of the report altitude or reverses. An altitude beyond the one the transmission assigns is answered *"not instructed to climb 9,000"* (or *descend*) in place of the wilco and arms nothing, so a level aircraft holding its altitude cannot be told to report a different one.
- **Leaving an altitude** — `REPORT LEAVING 050`. The pilot acknowledges *"will report leaving 5,000"* and reports once, when the aircraft is 100 ft past the altitude and moving away: *"leaving 5,000 for 7,000."* (the "for" part dropped with no assigned altitude). It fires only after the aircraft has been within 100 ft of the altitude (at a sample, at the issue altitude, or crossed during the reaction delay). It stays armed while the aircraft holds the altitude, including a level aircraft waiting for a clearance, and lapses silently when the aircraft climbs or descends away without having come within 100 ft of it.
- **Already past** — "already through" is judged against the altitude the whole transmission assigns (the last altitude assignment in the REPORT's block, else the current assignment). `CM 090, REPORT REACHING 050` while descending through 4,500 reads back *"climb and maintain 9000, will report reaching 5,000"* and reports *"passing 5,000 for 9,000"* on the climb. A `REPORT REACHING` or `REPORT LEAVING` for an altitude the aircraft has already passed is answered *"already through 5,000"* in place of the wilco and arms nothing; a `REPORT REACHING` for the altitude the aircraft is level at is answered *"already level 5,000"*.
- **Reaction delay** — under a pilot reaction delay the answer read back at issue is final when the delay fires, and a crossing during the delay is reported on the first report pass after it. Every altitude `REPORT` in the first part of a transmission keeps its own issue-time answer.
- **Later or conditional part** — a `REPORT REACHING` or `REPORT LEAVING` after a `;` or behind a condition reads back as the plain wilco. When that part applies, an already-through, level or not-instructed answer is said at once (*"passing 5,000 for 3,000"*, *"leaving 5,000 for 9,000"*, *"level 5,000"*, *"not instructed to climb 9,000"*), routed like the armed reports (spoken in solo to a pilot tuned to an AI-staffed position), and nothing is armed.

  A second `REPORT REACHING` replaces the first reaching report, and a second `REPORT LEAVING` the first leaving report; the two are held separately.
- **Cancel** — bare `REPORT OFF` (or `REPORT OFF ALL`) cancels **all** standing reports for the aircraft (every armed pattern leg plus any pending n-mile-final, at-fix, reaching or leaving report).

  To cancel a **single** report, name it: a pattern leg (`REPORT OFF BASE`, `REPORT OFF FINAL`, `REPORT OFF CROSSWIND` (`XW`), `REPORT OFF DOWNWIND` (`DW`), `REPORT OFF MIDFIELD`), the N-mile-final report (`REPORT OFF 5 FINAL`, either order, whatever distance it was armed at; refused with *Unable, <callsign> is not reporting a mile final* when none is armed), or the at-fix report (`REPORT OFF SUNOL`, refused with *Unable, <callsign> is not reporting passing SUNOL* unless that fix is the armed one).

  `REPORT OFF FINAL` without a number is the turning-final pattern leg, not the N-mile report. A bare number or several names (`REPORT OFF 5`, `REPORT OFF SUNOL MENLO`) cancel everything. The name may come before or after the keyword — `REPORT BASE OFF` is equivalent to `REPORT OFF BASE`.

  The cancel keyword is interchangeable: `OFF`, `CANCEL`, `STOP`, and `NONE` all work (e.g. `REPORT CANCEL`, `REPORT STOP BASE`). A standing pattern-leg report keeps re-arming every circuit until you cancel it this way (or the aircraft lands full-stop), so cancel is the normal way to stop a lap-by-lap report you no longer need.

The leg keywords are the same whether arming or cancelling — `BASE`, `FINAL`, `CROSSWIND` (short form `XW`), `DOWNWIND` (short form `DW`), plus `MIDFIELD` — so `REPORT DW` arms and `REPORT OFF DW` cancels the downwind report.

`REPORT` is phase-transparent: arming or cancelling a report never disturbs the aircraft's pattern or approach phase. The reports route through the same pilot-speech pipeline as the automatic midfield-downwind and short-final calls, so they are shown to the RPO in instructor mode. In solo training the call goes to the position the pilot is tuned to; a pilot tuned away from the student gets a terminal warning instead of a spoken call.

**Safety alerts:** `SAFAL <clock> <miles> [L|R] [C|D]` issues an aircraft-conflict safety alert. Examples: `SAFAL 12 1`, `SAFAL 12 1 L`, `SAFAL 12 1 D`, and `SAFAL 12 1 R C`. The command resolves a target by clock position and distance, but it does not set traffic-in-sight and does not satisfy `FOLLOW` or `CVA FOLLOW`; it exists for 7110.65 §2-1-6 safety-alert proof in solo training.

**Wake advisories:** `CWT` issues "caution wake turbulence" without changing the aircraft's flight path. `CTO ... CWT` and `CLAND [NODEL] CWT` include the same advisory inside the takeoff or landing clearance readback. In solo training, these forms record wake-advisory proof. Bare `CWT` is intentionally conservative: it suppresses a missing-advisory finding only when the Session Report has exactly one current wake-advisory context for that aircraft.

**Bank angle affects initial acquisition:** A pilot in a turn cannot initially spot targets hidden by the high wing. Time your traffic calls for when the pilot can actually see the target — not during a turn that blocks the view. Once the pilot has the target in sight, they can track it through subsequent turns.

**Aircraft size affects detection range:** Larger aircraft are visible from farther away. A Super (A388) can be spotted at up to 15nm, while a Small (C172) is only visible at about 3nm. Detection range scales with the target aircraft's FAA wake turbulence group.

**Approach scoring:** When an aircraft completes an approach, the terminal shows an approach report evaluating the quality of the approach setup. Scored criteria include intercept angle (judged by the pilot's capture rule: the smaller of the heading against the final approach course and, on a straight-in, the heading and the assigned heading against the runway number; the report shows the angle against the course, and the establishment line adds "(N° by the runway number)" when the judged angle is at least 1° smaller), the minimum intercept distance (only for an aircraft vectored onto the final approach course; a final reached through the published procedure or a direct-to records the distance but is not graded on it; a `JFAC`/`JLOC` join captured with no approach clearance in force is graded on neither angle nor distance), the glideslope deviation as the aircraft crosses the final approach fix (on a visual, at the FAF's distance; measured from the cleared final approach course, so an offset course such as KDCA 19 is graded too; an `EF` sidestep to a parallel before the fix moves the report to the new runway), and on a vectored ILS or GLS the altitude where it joins the final course (more than one dot above the glideslope, or more than 100 ft under the chart's glideslope intercept altitude, each costs two demerits on top of the FAF term; visuals, pattern traffic and a `JFAC`/`JLOC` join with no approach clearance are not graded on it), final approach speed, and stabilization. The report's "GS @ FAF" column shows that deviation and "GS @ intercept" the one at the join; the landing line adds ", GS +500ft above at the intercept" (or below) when it was graded. An approach that never reached the FAF has no glideslope sample and gets no letter grade unless its intercept was breached (then it is graded on the intercept alone, a D): its Grade and "GS @ FAF" read "n/a", the landing line reads "Grade: n/a (GS n/a)", and the overall grade leaves it out.

The approach outcomes table in **Scenario > Session report** lists every approach report from the session, with its GS @ intercept and GS @ FAF columns.

### Direct To (DCT)

Navigate to one or more fixes:

```
DCT SUNOL
DCT SUNOL CEDES MYCOB
```

An identifier that names both an airport and a navaid means the navaid: `DCT SAC` flies to the SACRAMENTO VORTAC, `DCT KSAC` to Sacramento Executive. Use the ICAO form (`KSAC`, `KOAK`) for the airport. A bare letter id that names no navaid or fix, such as `PAO`, is refused rather than read as the airport (see [Fix Arguments](#fix-arguments)).

Fixes can also be specified as [FRD](#fix-radial-distance-frd) strings in the format `{fix}{radial:3}{distance:3}`:

```
DCT JFK090020
```

This means "the point on the 090 radial from JFK at 20 NM." The fix name must be 2+ characters, followed by exactly 3 digits for the radial (degrees) and 3 digits for the distance (NM). FRD works anywhere a fix name is accepted.

If the last fix in the list appears in the aircraft's filed route, the aircraft continues on its filed route from that point. That holds for a fix inside a filed SID or STAR and for one in the middle of a filed airway: the rest of the filed route stays behind the direct (`DCT`, `TLDCT`, `TRDCT`, `ADCT`, `DCTF`, `ADCTF`). A direct to the fix a STAR, airway or military route starts at flies the whole of it, its full enroute transition included. A `DCTF` with a crossing (`DCTF MAIDD/190`) keeps the rest of the filed route too, and the crossing applies to its own fix only. It is a direct, not a procedure clearance: no climb via or descend via follows from it.

When the route then reaches the filed STAR, an IFR aircraft has it active again laterally with its published speeds and no descend via (`DVIA` brings the altitudes), and a crossing speed you set stays. The destination runway in force is kept, and `DCT`, `DCTF`, `TLDCT` and `TRDCT` also fly that runway's transition, speeds only: not when the direct ends off the STAR, nor for a direct to another runway's transition. `ADCT`, `ADCTF` and `OC` do not add it. The speed published where the enroute transition meets the common route is flown after a direct to that fix, after `OC` and after `DVIA`. With a SID and a STAR both active, a speed crossed on the SID is not held as the STAR's.

**When the route runs out.** An airborne aircraft with no pending approach clearance, assigned heading or active military route, free-flying or in its departure climb, flies direct to its cleared destination at the altitude in force (IFR and VFR alike; an FM terminator's published course is flown first). A `DCT`, `ADCT` or `CFIX` given while the aircraft flies only that direct replaces it ("proceed direct X"), and a block queued behind a `DCT` runs once the cleared fixes are flown. An IFR aircraft that turns direct this way warns the instructor once: "{callsign}: reached the end of its route at {FIX}; now flying direct {destination}".

A VFR aircraft flies on past the airport. An IFR aircraft whose filed route ends at its cleared destination, or that was given `DCT <destination>`, holds the same way when it crosses the field, on the track it flew into it (no hold with an approach clearance pending or an assigned heading). A route whose last fix is a navaid sharing the airport's name but more than 1 nm from it (the SAC VORTAC for KSAC) turns direct to the airport first. An IFR aircraft on that direct, or on such a route end, slows to holding speed about 3 minutes out unless you assigned a speed, and holds over the airport at the altitude in force: right turns, inbound on the course it arrived on, standard legs (1 minute at or below 14,000 ft, 1½ minutes above).

Altitude and speed commands keep it holding; any lateral clearance (a heading, a direct, an approach clearance, a hold) ends the hold, and `APT` to another airport turns it direct to that airport.

In solo training with a radar student, the IFR pilot asks for further clearance within 5 minutes of the airport (`<n> min from <airport>, request further clearance.`), reports `holding over <airport>, <altitude>.` on reaching it, and repeats `holding over <airport>, <altitude>, request further clearance.` until a clearance moves it on. A pilot tuned away from the student's frequency waits to call until retuned. Otherwise it holds without calling.

**Route validation** — When **Validate DCT fixes against route** is enabled in Settings › Scenario defaults, DCT commands to fixes not in the aircraft's filed route or expected approach are rejected; the check covers only the fixes typed in the command (`DCT`, `TLDCT`, `TRDCT`, `ADCT`), never the filed route or STAR fixes chained after them, so a `DCT` to the first fix of the filed route is accepted. A typed fix that is not programmed is refused "Fix X not programmed — use DCTF to override". The fixes of a SID or STAR named in the filed route count as programmed, active or not, so a `DCT` to one needs no `DCTF`; the fixes of a cleared approach's missed approach count once the approach is cleared, not while it is only expected. The typed fixes are judged on the state before the direct's own phase clear. Use `DCTF` (force direct to) to override. Issue `EAPP` (Expect Approach) first to program approach fixes into the aircraft's route for validation purposes.

**On a cleared approach.** A `DCT`, `DCTF`, `TLDCT` or `TRDCT` to one fix of the cleared `CAPP`/`JAPP` approach that the aircraft has not yet flown keeps the approach clearance, with no "cancelled by" warning: the aircraft proceeds direct to the fix and flies the approach on from it (AIM 5-4-6.h). A fix before or at the hold-in-lieu still flies one circuit; a fix past it skips the hold. A fix on another transition of the approach switches to that transition and keeps the clearance, flying that transition's hold-in-lieu or procedure turn (none on a NoPT transition), and a fix a `JAPP` trimmed off is flown as part of the approach again. A `DCT` to the procedure turn's fix while in the turn changes nothing. With no assigned altitude, a direct that skips fixes holds the present altitude (rounded down to 100 ft) until the direct's fix. Established on the final, a fix ahead on the final course (within 30° of it) keeps the approach as flown and one behind cancels it. From a vectored intercept (`CAPP` on a heading, `PTAC`) a direct to a fix of the procedure outside the final approach fix keeps the clearance too: the aircraft flies to the fix and on along the approach, a fix that starts a transition switches to it, the hold-in-lieu fix flies one circuit unless straight-in, and the procedure turn's fix flies the turn; with no assigned altitude it holds the present altitude to the fix. The readback is the plain "Proceed direct to X" or "Turn left, direct X", without ", then filed route". A direct to several fixes keeps the clearance too when its last typed fix is a procedure fix a single-fix direct would keep, the typed procedure fixes are in procedure order and none of the lead-in procedure fixes has been flown (`DCT A B` with B after A on the filed route counts as two typed fixes); otherwise it cancels "cancelled by DCT". The aircraft flies the lead-in fixes first, then the approach from the last fix, with no hold at a lead-in IAF (the hold only when the IAF is the last fix); a held altitude stands through a lead-in from which no published segment is flown, and through every lead-in to a procedure turn flown first, and is released at the first published segment or the turn fix. The readback is "Proceed direct to A B". A plain `DCT` through an unprogrammed lead-in is still refused "Fix X not programmed — use DCTF to override". A block that also holds another command that clears the phase still cancels, as do a direct from a `JFAC`/`JLOC` or visual join, a direct from the intercept to a fix inside the final approach fix or off the procedure, and a missed-approach fix before the missed approach starts (except a lone direct to the missed-approach holding fix, below).

**On the missed approach.** During the go-around climb or the missed navigation, a `DCT`, `DCTF` (also queued or triggered) to a later fix of the published missed approach keeps the rest of the missed approach and its published hold, read back plain ("Direct REJOY"), with no "cancelled by" warning. A direct to a missed fix already flown (from the missed hold, an earlier missed fix) keeps the approach clearance too and re-flies the missed approach from that fix, then the hold: the passed fixes are flown again with their published restrictions only, a controller's crossing on a fix not yet passed and the assigned altitude carry, and the aircraft never descends above the published missed altitude to do it. A direct to several fixes whose last fix is on the missed approach keeps it: the earlier fixes first (an enroute fix is allowed), then the rest of the missed approach and its hold; typed missed fixes in published order, consecutive, whose first was flown re-fly from it. Out of order, with the last fix off the missed approach, or with a non-consecutive missed lead-in fix already flown, it cancels with the warning. In the missed hold, `DCTF {fix} {hold fix}` with a crossing at the hold fix honours the crossing. A missed lead-in climbs to a crossing floor set further on the missed approach. A direct to the current missed fix changes nothing, as does one to the hold fix on an entry's return leg, inbound, on the way to the fix or nearer than two standard-rate turn radii. From the missed hold's outbound side (entry outbound, turn outbound, outbound, turn inbound) and at least two turn radii out, a direct to the hold fix turns direct to it, in the hold's direction (`TLDCT`/`TRDCT` the way given), and re-enters the hold. A `CFIX` or constrained `DCTF` at the hold fix in the missed hold keeps the hold and the approach clearance: the crossing is clamped from the altitude in force (assigned, else the present altitude at or above the published missed altitude, else the published one) into its window, a maintain that differs from the result is cleared, a crossing speed is flown as an assigned speed, and a refused crossing answers unable. A `CFIX` or constrained `DCTF` to a missed fix keeps the missed approach and writes the crossing on that fix, with the same unable lines as on the approach: "not on our route", "unable, we're already past {fix}" (also for a missed fix already flown), and "no longer on our route" for a missed fix the direct skipped. The missed approach's first leg clears the passed fixes; a later missed leg forgets only its own. A direct to a fix off the missed approach cancels it and keeps climbing to the published missed altitude.

**Before the missed approach point.** A `DCT`/`DCTF` alone (live or queued) to a missed-approach fix of the cleared approach cancels the approach (same warning) and the aircraft flies to the fix; to the approach's missed-approach holding fix it also holds as charted: the published inbound course, direction and leg, indefinite, entered from the bearing to the fix. The altitude is the one held until established if any, else the present altitude at or above the published missed altitude, else a climb to it. With any other command in the same block it cancels with no hold, and a fix whose hold-in-lieu is running or ahead on the approach is that hold, not the missed one. The missed climb targets the assigned altitude, else the highest published floor over the missed fixes (the hold leg included) while below it, and the highest crossing floor ahead while below it; a maintain on the missed survives a crossing at the fix flown to whose floor is below it. The go-around that installs the published missed approach clears an altitude assigned before it.

A constrained `DCTF` (`DCTF FIX1/A040 FIX2`) and each `CFIX` in the same block as the direct keep the approach and are flown, in either typing order: a crossing at a lead-in, at the DCT's fix or at a fix further along the approach replaces the restriction there (AIM 4-4-10.g) but never breaks a published minimum (AIM 5-4-5.b.1). The pilot refuses a crossing below the published minimum, a speed the type cannot fly or one inside the final approach fix, and a fix not ahead, reading back "unable crossing FIX, reason" and changing nothing; the direct itself is read back as usual. After a lead-in crossing the aircraft holds a maintain given in the same transmission, else the crossed altitude, to the first approach fix; a later `CM`/`DM` or direct cancels the lead-in effect of earlier crossings, and only crossings given in the direct's own block are flown at a held lead-in. A crossing at the DCT's fix with a maintain in the same transmission flies the crossing to the fix and the published approach past it. A plain `DCT` while flying to an enroute lead-in's fix holds the present altitude. A `CFIX` alone on a cleared approach is unchanged. On the final (or inside the final approach fix) the same crossings are kept with the direct and judged where the aircraft is: outside the FAF a crossing at the FAF or before it is held as the assigned altitude until the FAF (one the present altitude already meets writes nothing, a later one replaces it), then the glideslope is captured; inside the FAF a crossing the final path meets within 100 ft is honoured, any other is "unable crossing FIX, established on the glideslope" (ILS), "on the glidepath" (GLS, RNAV) or "on the final approach course". A descent below a published minimum ahead through the FAF is "unable, the minimum altitude at FIX is N", and a crossing speed at a fix within 5 NM of the threshold is "unable crossing FIX, speed control ends five miles out".

### Navigation Commands

| Command | Effect |
|---------|--------|
| `DCT SUNOL` | Direct to fix SUNOL |
| `DCT SUNOL CEDES MYCOB` | Direct to multiple fixes in sequence |
| `OC` | Proceed on course (airborne, no argument) — see [Proceed on course](#proceed-on-course-oc) |
| `TLDCT SUNOL` | Turn left, direct to fix SUNOL |
| `TRDCT OAK` | Turn right, direct to fix OAK |
| `DCTF SJC` | Force direct to — bypasses route validation |
| `DCTF FIX1/A080 FIX2/050 FIX3` | Force direct to with inline altitude constraints |
| `ADCT SUNOL` | Append direct to — adds SUNOL to the end of the current route |
| `ADCTF SUNOL` | Append force direct to — appends without route validation |
| `JARR OAK.SALI2` | Join [STAR](#glossary): navigate to nearest fix on the SALI2 arrival into OAK |
| `JARR SALI2` | Join STAR by name (airport inferred from destination; version digit optional, e.g. `SALI`) |
| `JARR SALI2 KENNO` | Join STAR via specific entry fix KENNO |
| `JARR SALI2 28R` | Join STAR for landing runway 28R (selects the runway transition, sets the destination runway; the runway ends with the STAR unless an approach, pattern entry, `EAPP`, `JFAC`, `FOLLOW` or live traffic has set it since) |
| `JARR SALI2 KENNO 28R` | Join STAR via entry fix KENNO for runway 28R |
| `JARR OAK.SALI2 KENNO` | Join STAR with both airport qualifier and entry fix |
| `JAWY V25` | Join airway: intercept and join airway V25, following fixes in the direction of travel |
| `JRADO SJC150` | Join radial outbound: fly to SJC VOR, then outbound on the 150° radial |
| `JRADI SJC150` | Join radial inbound: intercept and fly inbound on the 150° radial to SJC |
| `CFIX SUNOL A034` | Cross specific fix SUNOL at or above 3,400 ft |
| `DVIA` | Descend via STAR — enables altitude/speed constraint following on active STAR and cancels a speed assigned earlier, unless a speed in force when it fires was applied in the same transmission or later (`SPD 250, DVIA`; 7110.65 §5-7-1.c); a speed still queued or refused does not count. A minimum the aircraft crossed at a published "at or above" speed stays |
| `DVIA 240` | Descend via STAR, except maintain FL240 (altitude floor), read as an altitude argument (`DVIA 24000` is the same); a token shaped like an altitude that does not read (`DVIA 0`, `DVIA +050`) is refused as `invalid DVIA altitude` rather than taken as a STAR name |
| `DVIA SPD 180 SUNOL` | Descend via STAR with speed restriction (maintain 180 knots at SUNOL) |
| `DVXM 250 SUNOL` | Descend via STAR, except maintain 250 knots until SUNOL: the 250 replaces every published speed up to and including SUNOL, the published altitudes still apply, and past SUNOL the next published speed beyond it governs (7110.65 §5-7-2.e) |
| `DVXM 250` | Descend via STAR, except maintain 250 knots: no published speed applies for the rest of the STAR, and the 250 stands past the STAR's end until ATC changes the speed |
| `DVXM M.78 SUNOL` | Descend via STAR, except maintain Mach 0.78 until SUNOL (also `DVXM .78 SUNOL`, and `DVXM M.78` with no fix); refused below FL240 with `Unable, Mach speeds are assigned at or above FL240` (7110.65 §5-7-1.g) |
| `CVIA` | Climb via SID — clears the assigned altitude, enables altitude/speed constraint following and climbs to the SID's top altitude, and cancels a speed assigned earlier, unless a speed in force when it fires was applied in the same transmission or later; a speed still queued or refused does not count; a minimum the aircraft crossed at a published "at or above" speed stays; self-activates the filed SID if none is active (e.g. after `CTO RH` or vectors) |
| `CVIA 190` | Climb via SID, except maintain FL190 (the top altitude is 19000 ft), read as an altitude argument (`CVIA 19000` is the same) |
| `DEPART SUNOL 270` | Depart fix SUNOL on heading 270. When SUNOL is ahead on the aircraft's route, the aircraft keeps flying the route to SUNOL, drops the fixes after it, and turns to 270 at SUNOL (readback "Depart SUNOL heading 270"); otherwise it proceeds direct to SUNOL and then turns (readback "Proceed direct SUNOL, depart SUNOL heading 270") |

#### Proceed on course (OC)

`OC` (also "on course" / "proceed on course" by speech, and the **Proceed on course** menu row) sends an airborne aircraft back to its filed route. It is distinct from `CTO OC` / `CTOPP OC`, which are takeoff modifiers; any takeoff clearance followed by "on course" by speech is `CTO … OC`.

- **IFR**: rejoins the filed route at the next fix ahead (the end fix of the closest route leg, whatever the aircraft's track), then flies the rest of the route. Readback "on course, direct {fix}" (variants "proceeding on course, direct {fix}, {callsign}"; a busy pilot says "direct {fix}").
- **Procedures**: an active SID or STAR, with its climb via / descend via, stays when no heading is assigned and the rejoin fix is on that procedure's body or filed transition; otherwise it ends. Ending a STAR (this, a heading, a direct) clears the destination runway only when the STAR's own runway transition set it (`JARR` with a runway, a scenario's on-STAR spawn with one); a runway an approach, pattern entry, `EAPP`, `JFAC`, `FOLLOW` or live traffic set stays. `APT` and the route's end clear it as before. When the remainder reaches the filed STAR it is re-activated with its published speeds (no descend via), including the speed published where the enroute transition meets the common route. Past the SID's end under a climb via, the aircraft keeps climbing to the via's top altitude. Still on the SID's coded legs (departure phase) it answers "Proceed on course: already on the {SID} departure".
- **No route fix ahead, or no route**: clearance-limit direct to the destination, where it holds. **VFR**: plain direct to the destination, flown past. Readback "on course".
- **Kept and cleared**: the assigned altitude and speed stay; the assigned heading and turn direction are cleared. A plain hold ends; a VFR aircraft leaves the pattern on upwind, crosswind, downwind or base.
- **Refused**: "Unable, short final" on a pattern final; "Unable, on the approach" in the approach phases; "Unable, cleared {approach} approach" or "Unable, cleared for the approach, say intentions" with an approach clearance; "Unable, on the route" on a military route; "OC is an airborne command: {callsign} is on the ground"; "OC: {callsign} has no filed route fix ahead and no destination to proceed to".
- **Menu**: **Proceed on course** shows for a VFR aircraft only with a destination different from its departure field, and for an IFR aircraft with a filed route or such a destination.

`JARR` also accepts aliases `ARR`, `STAR`, `JSTAR`. `JRADO` also accepts `JRAD`. `JRADI` also accepts `JICRS`. `DEPART` also accepts `DEP` and `D`.

`JAWY` intercepts and joins a named airway (e.g., V25, J80). The aircraft flies its present heading until it intercepts the airway segment, then turns onto the airway course and follows the fix sequence in the direction of travel. An airway the nav data splits into several records is joined on the record whose fix ahead is nearest the aircraft.

JARR supports CIFP altitude/speed constraints when available. The airport prefix (`OAK.`) is optional — when omitted, the aircraft's destination airport is used. The STAR name's version digit is optional (`SALI` resolves to the current `SALI2`).

The second argument is an entry fix (e.g. `KENNO`) unless it looks like a runway (e.g. `28R`, `27`), in which case it selects the runway transition and sets the landing runway; a third argument combines both (`JARR SALI2 KENNO 28R`). When the entry fix is omitted, the nearest fix ahead of the aircraft is used.

CFIX takes a fix and an altitude, as in ATCTrainer, plus an optional speed in knots: `CFIX {fix} {altitude} [{speed}]` targets a specific named fix (`CFIX SUNOL A110 250` crosses SUNOL at or above 11,000 at 250 knots). The altitude reads as an altitude argument (`040` and `4000` are 4,000 ft, `KOAK+010` is 1,000 ft above KOAK). Altitude prefixes: `A` = at or above, `B` = at or below, no prefix = at exactly; the whole token is read as an altitude first, so an airport code that starts with `A` or `B` (`BFI+010`) is not taken as a prefix. CFIX uses step-based descent/climb planning — the aircraft computes the exact vertical rate needed to arrive at the constraint altitude precisely at the fix.

CFIX is additive and applies in place: it stamps the restriction on the named fix without rerouting (the fixes ahead of it are kept), so multiple CFIX commands stack — each fix on the route retains its own restriction. If the named fix is not yet on the route (for example an aircraft being vectored with no STAR loaded), it is appended to the route, so a chain of CFIX builds a crossing profile in the order issued.

Restating a `CFIX` for a fix still on the route replaces that fix's crossing rather than adding another: `CFIX SUNOL 080; CFIX SUNOL 060` leaves the 6,000 crossing alone. A `CFIX` at a fix the aircraft has already passed is refused *"unable, we're already past {FIX}"*, and at a fix a `DCT` or other direct skipped behind its target *"unable, {FIX} is no longer on our route"* (a direct drops only the fixes before its first fix that was on the route). `OC` drops the fixes it skips the same way. A hold forgets its own fix, so a `CFIX` at the holding fix is accepted while it holds; once the aircraft leaves the hold, by its own end or by any other clearance, the fix counts as passed (a clearance that itself holds a `CFIX` at the holding fix excepted), and a new route or approach through the fix accepts it again. A go-around or missed approach, `WARP` and a live-traffic assume start the record again. A fix off the route is still appended, with a warning to the instructor. A SID's coded legs count as passed as each is flown.

**In a SID's climb window** — a departure still flying its SID's opening coded legs, holding a radar-vectors SID's heading, or below the 400 ft deferred-turn gate of a direct-to departure has not loaded its route yet. A CFIX there is accepted additively: the departure phase, its legs and its heading hold stay, the aircraft does not go direct to the fix, and the crossing goes on the route the departure loads afterwards and survives that handover. A fix on neither that route nor the coded legs (a filed-route token not on the route ahead, such as `CFIX OAK` on NIMI5 from KOAK) is refused *"unable, {FIX} isn't on our route"*. `DCT X, CFIX X …` or `FH nnn, CFIX X …` in the window stamps the live route. A crossing speed on a coded-leg fix is planned so the aircraft crosses that fix at it, and the speed it replaced returns at the fix, not at the handover; the reverts on the route apply at the handover; a vector, direct-to or phase clear that abandons the pending route restores the speed from before the CFIX at once, so an `SPD` in the same transmission holds, and a constrained `DCTF` after a window CFIX reverts past its fix to that earlier speed. A CFIX on a coded-leg fix is flown on that leg: an "at" or at-or-below crossing caps the climb until the aircraft sequences that fix, then the climb resumes to the climb via, else the assigned altitude, else the SID's hold altitude. Under a climb via the CFIX assigns no altitude, except an "at" or at-or-above floor above the via top, which is assigned. Off a via, an "at" or at-or-above crossing above the cleared altitude sets the assigned altitude and the aircraft stays there past the fix. A CFIX on a coded-leg fix the aircraft has already sequenced is refused *"unable, we're already past {FIX}"*. A CFIX in an initial climb with no route pending (a heading departure) still ends the initial climb.

**A later `CM` or `DM` cancels earlier crossing altitudes.** A maintain (`CM`/`DM`, 7110.65 4-2-5.b NOTE 1; AIM 4-4-10.g) cancels the altitude of every crossing set in an earlier transmission on the route the aircraft flies: the pending SID route while a SID handover is pending (see the climb window above), else the live route. The fix gets its published restriction back: the STAR's, else the SID's while a SID is active, else none; it does not bind until a later `DVIA`/`CVIA`. A crossing given in the maintain's own transmission stays (`CFIX X 110, CM 150`). Crossing speeds and their reverts stay (7110.65 4-5-7.h.11 NOTE 1): only a later speed instruction cancels them.

Past the fix, the aircraft goes back to the altitude it had before the CFIX only when that continues its direction of flight (a climb that was heading higher still, a descent that was heading lower still).

When going back would reverse the climb or descent (a descent to cross low, previously cleared to a higher altitude), it keeps the crossing altitude: that altitude becomes the assigned altitude the datablock shows, so a later approach clearance with no altitude does not climb it back (7110.65 §4-5-7.h.8 NOTE 2; 14 CFR 91.123; AIM 4-4-10.e and .g). An aircraft already at the crossing altitude keeps its revert.

The cleared altitude is the assigned altitude, else an IFR departure's TDLS maintain with no via or approach clearance. When it already lies beyond an at-or-above or at-or-below bound (above it, or below it), or strictly inside a window, the CFIX does not change it: the aircraft flies to the assigned altitude and keeps it past the fix. A bare at-or-above whose floor is at or below the altitude cleared or held (also the altitude part of a constrained `DCTF`) is likewise only a floor on the route: it writes no assigned altitude, the datablock shows none, and the aircraft keeps its level past the fix. A floor above the cleared or held altitude still assigns it and climbs.

While it is still on the wrong side of the bound it climbs or descends fast enough to make the crossing (never slower than its normal rate, at most twice it), then at its normal rate (`DM 120` then `CFIX X A110` stays at 12,000; `CM 140` then `CFIX PORTE A120` climbs straight to 14,000). A plain "at" crossing and `CVIA` behave as before. The flight planners treat any non-via bound on the route the same way.

**When a descent to a crossing starts** — A descent to a `CFIX` ceiling ("at", "at or below", `CFIX X Y`, `CFIX X B<alt>`) and a `DVIA` do not start at once: the aircraft stays level until a 3:1 top of descent for the controlling ceiling (300 ft per NM, plus 1 NM per 10 kt it must slow by the fix, counting published speed restrictions and 250 kt when the descent crosses 10,000 ft), then descends on that path, faster if a ceiling ahead needs it, at most twice its normal rate. An "at or above" never starts a descent. Under a `DVIA` the via's own bottom altitude counts as a ceiling. A plain `DM`, and a `DM` after a crossing or a `DVIA`, descends at once at the normal rate, as does a `DM X` with a `CFIX <fix> A<X>` in either order. `DM 240` with `CFIX <fix> A260` (a binding floor above the cleared altitude) descends at once to FL260, holds it to the fix, then continues to FL240. Climbs are unchanged (AIM 5-4-1.a.2(a)(1), 4-4-10.e: the descent is at the pilot's discretion).

The speed given with a CFIX reverts after the fix, except in a hold or inside the 5 nm final gate, where nothing is restored (7110.65 §5-7-1.b.3, b.4). A CFIX with a speed is refused inside the gate with `SPD`'s text; an altitude-only CFIX is accepted. A crossing speed on a fix inside the gate is cancelled when the aircraft reaches the gate (published speeds stay) and the aircraft does not accelerate. An accepted speed also ends a `SPEEDF`/`SPEEDN` override of the gate. A CFIX speed the type can fly neither now nor at the crossing altitude is refused as unable and changes nothing (see "Unable: a speed the type cannot fly" under Speed Management); an accepted one ends an `SPDN`'s lift of the speed limits, an altitude-only CFIX does not (it keeps it and `SMAX`'s hold). Under an assigned `SPD` or `SMAX` the aircraft keeps its present speed until the slowdown point for the crossing, then crosses the fix at it; a higher crossing speed applies at once. A Mach hold (a `MACH`'s, live traffic's, or `SMAX`'s above the changeover) stays live until the crossing speed takes over at the slowdown point (or the acceleration point for a higher speed), and is held again past the fix (see `MACH` under Speed Management). A `CFIX` speed above an obstacle departure procedure's speed limit is refused as `SPD` is there (see "Speed limits" under `CTO ODP`). A speed instruction given later than the `CFIX`, in another transmission, cancels the crossing's speed (see "Speed instructions and earlier crossing speeds" under Speed Management); one in the same transmission after it (`CFIX PMD 110 250, SPD 280`) leaves the crossing speed in force to the fix and applies past it.

A route change that drops the fix before the aircraft crosses it ends the crossing as if the fix were crossed: the speed it replaced comes back (the plain speed, else the Mach hold, else `SMAX` re-armed, else the `RNS`, `RPS` or `DSR` given with it). After `SPD 300; CFIX PMD 110 250; DCTF HEC` the aircraft goes back to 300 kt. This covers `DCT`, `DCTF`, `TLDCT`/`TRDCT` (also onto a later fix of the active SID or STAR), a constrained `DCTF` (with speed constraints the restored speed comes back past its own last speed fix, so a DCTF crossing HEC at 210 kt after that `CFIX` returns to 300 kt there), heading vectors (`FH`, `TL`, `TR`, `LT`, `RT`, `FPH`, `FHF`), the start of an `R360`/`L360`/`R270`/`L270` turn (it resumes to the speed the crossing replaced), `JRADO`, `JRADI`, `JAWY`, `JARR`, `JFAC`/`JLOC` and a military route load; `DEPART` keeps the fix and its `SMAX` re-arm, and `WARP` drops the revert silently. In a hold or inside the 5 nm final gate nothing is restored.

**Constrained DCTF** — `DCTF FIX1/A080 FIX2/050 FIX3` attaches altitude constraints inline. The `/` suffix uses the same CFIX altitude format, and a suffix that is not an altitude refuses the whole `DCTF` (`invalid altitude 'A0X'`) rather than leaving that fix unconstrained. All constraints are visible to the planner simultaneously, so the aircraft plans descent across multiple waypoints at once.

Past the last constrained fix the altitude revert follows the same rule as CFIX: it applies only when it continues the aircraft's direction of flight, otherwise the last crossing altitude stays assigned, except that an assigned altitude already meeting the last constraint's at-or-above, at-or-below or window bound is kept, as with CFIX.

A constrained DCTF crossing speed the type can fly neither now nor at that fix's crossing altitude (its assigned altitude when the fix has none) is refused as unable before anything changes, as for CFIX; an accepted one ends an `SPDN`'s lift of the speed limits, and under an assigned `SPD` or `SMAX` the aircraft keeps its present speed until the slowdown point for the crossing, then crosses the fix at it (a higher crossing speed applies at once), while a Mach hold stays live until the crossing speed takes over as for CFIX (a same-transmission `DVIA` leaves it live too), and is held again past the last fix whose speed the command sets, altitude-constrained or not; the speed revert sits on that fix too. A constrained DCTF with speeds is refused inside the 5 nm final gate as `SPD` is (altitude-only is accepted), and like CFIX it ends a forced speed's override of the gate.

A constrained `DCTF` onto consecutive fixes of the active STAR, in route order, keeps the STAR: the fixes before the first named are dropped and the crossings are stamped on the STAR's own fixes, overwriting only what the controller set (an altitude-only crossing keeps the fix's published speed, a speed-only one its published altitude). With a `DVIA` in the same transmission, in either order, the descend via stays in force; alone (or with a same-transmission `CVIA`) the `DCTF` ends the via but keeps the STAR, and a crossing altitude stays assigned past its fix when no altitude was assigned (AIM 4-4-10.e, 5-4-1.a.2). Fixes off the route, out of order or not consecutive replace the route and end the procedure.

A later `DVIA` supersedes a `CFIX` or constrained `DCTF` crossing (see **`DVIA` and earlier crossing restrictions** below), unless the crossing is given in the same transmission as the `DVIA`.

**SID/STAR via mode** — When CIFP procedure data is available, [SID](#glossary) and [STAR](#glossary) fixes carry published altitude and speed restrictions. Via mode controls whether the aircraft follows those restrictions:

| Procedure | Default | Enable via mode | Disable via mode |
|-----------|---------|-----------------|------------------|
| SID (after CTO) | **ON** — aircraft follows published climb restrictions | `CVIA` (re-enable after `CM`, `CTO RH`, or vectors) | `CM` or `DM` (any altitude command) |
| STAR (after JARR) | **OFF** — aircraft maintains altitude, follows lateral path only | `DVIA` (enable descent restrictions) | `DM` or `CM` (any altitude command) |

A SID's or STAR's published altitudes bind the aircraft only under a via: a climb via or descend via, or a SID departure with no altitude at all (treated as climb via).

A `CFIX` under a climb via or descend via is a temporary deviation: the aircraft makes the crossing, then keeps flying the chart as published from there, with the via still in force. To take an aircraft off the procedure, give `DCT {fix}` before the `CFIX {fix}`: the direct-to cancels the SID or STAR. Under the via a later `CFIX` (or the last constrained fix of a constrained `DCTF`) only changes that fix's crossing restriction and assigns no altitude, the via staying in force; only a maintain cancels it. The exception is an "at" or at-or-above floor above the climb via's top, which is assigned. Under a descend via an "at" or at-or-above `CFIX` whose floor lies above the present altitude is refused *"unable crossing {FIX} {at|at or above} {N,NNN}, we're descending via"*, and the crossing and the via stay as they were.

A maintain (`DM`/`CM`, a `CTO` altitude, a TDLS maintain value) without `CVIA`/`DVIA` leaves the published altitudes on the route but out of force, so the aircraft levels at its assigned altitude (`CTO 050` on CNDEL6 levels at 5,000 and no coded leg's crossing window holds it lower, and a later `CVIA` brings the restrictions ahead back); published speeds still apply. The "vectored off procedure without an altitude assignment" warning and the level-off on a direct-to an on-SID fix fire only when the block carries a heading or a direct-to (a `CFIX` alone on a SID departure flying its published altitudes draws neither) and the SID's published altitudes were in force before the command (a climb via, a descend via, or the no-data fallback), not after `CTO 050` or a TDLS maintain.

A controller's crossing (`CFIX`, constrained `DCTF`) always binds, and a `JARR` without `DVIA` holds the present altitude.

`DVIA` no longer requires a prior `JARR`: when no STAR is active, it activates the STAR filed in the flight-plan route and applies that STAR's published crossing restrictions before descending. When a STAR is already active, `DVIA` always overlays the STAR's published crossing restrictions onto the route in place (a `LVL` STAR spawn included); crossing values this transmission set are kept, and earlier `CFIX` crossings are superseded. The STAR's published speeds apply without `DVIA` (AIM 5-4-1.a.2(a)(3) NOTE 1; 7110.65 4-5-7 NOTE).

Symmetrically, `CVIA` no longer requires an active SID: when none is active — for example after `CTO RH` or being vectored off the SID — it activates the SID filed in the route and overlays its published crossing restrictions onto the current route. Issue `DCT <SID fix>` first to reload the lateral path, then `CVIA` to climb via.

`CVIA 190` and `DVIA 240` enable via mode with an altitude top/floor — "climb/descend via, except maintain." `FH`, `DCT`, and heading commands clear the entire procedure (lateral path + via mode).

**`CVIA` and the top altitude** — a `CVIA` clears the aircraft's assigned altitude (an interim altitude from before it is cancelled) and climbs to the SID's top altitude, resolved when the `CVIA` is issued, in this order:

1. `CVIA nnn`'s altitude.
2. The SID's ARTCC TDLS climb-via text "EXC MAINT n" (the TDLS `defaultClimbvia`), for the departure airport and filed transition. The SID's exact name is tried first; if the TDLS config has no value under it, another version of the same SID (a renumbered `OAK7` for a filed `OAK6`) is tried, and the filed transition is found the same way.
3. The SID's TDLS initial altitude (`defaultInitialAlt`), looked up the same way.
4. The SID's published climb via top, a stand-in for the charted top altitude, which CIFP does not code: the highest ceiling (at, at or below, between) published on the legs flown, or FL190 when there is none or an at-or-above floor on those legs sits above it. An at-or-above restriction is a floor, never a level-off altitude. With no identifiable enroute transition the legs are the common leg and the runway transition; enroute transitions' altitudes do not count.
5. The present altitude, with a warning in the log.

A TDLS-default climb via (a bare TDLS departure clearance, also an assumed live-traffic departure) works its top out again at each line-up or takeoff clearance, for the departure runway then set; a controller's `CVIA` keeps its top. A TDLS value is never raised by a published altitude, the target is never below the present altitude (a via clearance never commands a descent; use `DM`), and the PDC initial-altitude menu never takes part. In flight the target is the top altitude, lowered by an at, at-or-below or between restriction still ahead on the route; an at-or-above restriction never raises it. A filed altitude below the top lowers the top flown to it, but only a single altitude (a block at its ceiling): an "above" (A170), fix-qualified (100/FIX/350), VFR or VFR-on-top altitude gives no cap. The cap is taken when the altitude is filed and a later STARS or ERAM amendment never changes it. The top is never below the highest floor still ahead (an at, an at-or-above or a between's lower bound, published or a controller's `CFIX`, on the SID's coded legs, the pending route and the live route): the aircraft climbs to that floor, and past it holds the altitude it reached, never descending. An `OC` that ends the SID, or the via ending at the route's end, assigns the altitude held, never a lower cruise.

`CTO` with an altitude after a `CVIA` (or after the climb via a `LUAW` put in force), and any `CM`/`DM`, cancels the climb via; `DVIA` clears it. The pilot's check-in names the top ("for nnn") only for `CVIA nnn` or a TDLS "EXC MAINT" top, and the assigned altitude when no climb via is in force.

**`DVIA` and the assigned altitude** — `DVIA` clears the aircraft's assigned altitude: outside the procedure no altitude is assigned, and the datablock shows none, until a new `CM`/`DM`/`CFIX` gives one.

**`DVIA` and earlier crossing restrictions** — a descend via supersedes a `CFIX` or constrained `DCTF` crossing given before it (7110.65 §4-5-7.h; AIM 5-4-1.a.2). For each such fix the pending altitude/speed reverts are dropped, so passing it no longer restores what was assigned before, and the STAR's published restriction at that fix is restored (none where the STAR publishes none), read from the legs the aircraft flies: the enroute transition flown into the STAR's common legs (the one holding the run of route fixes just before the first common-leg fix, a filed-route token breaking a tie; other enroute transitions are not overlaid), the common route, then the runway transition for its runway. A `DVIA` or `CVIA` also cancels any speed assigned before it (7110.65 §5-7-1; AIM 4-4-12): the assigned speed, floor, ceiling and Mach are cleared, so the procedure's published speeds and the default schedule take the speed back. On a STAR the last published speed the aircraft crossed stays its ceiling until the next published speed restriction (AIM 5-4-1 NOTE 2). A speed assigned in the same block (`SPD 250, DVIA`, also `SPEEDF`, `MACH`, `RFAS`) is restated with the clearance and stands, in either order, unless it is still queued or was refused when the clearance fires.

A fix's speed is reset only when a transmission before the clearance set it (a `CFIX` with a speed, a constrained `DCTF` speed constraint or a `DVIA SPD n FIX`), when it carries a speed revert, or when the via procedure publishes that fix; every other fix keeps its speed, an approach's appended fixes and a STAR's fixes on a `CVIA` route included. A reset fix takes the pending or active approach clearance's published speed for it, else the via procedure's, else none. A crossing speed set in the clearance's own transmission keeps its fix, and past that fix the published speeds apply again. Under a `DVIA` or `CVIA` in force a controller's crossing speed ends at its fix (7110.65 §5-7-2.e): the fix's published speed is what the aircraft crossed, and a fix that publishes none records nothing; the assigned speed clears there or moves to the next controller crossing. An altitude-only `CFIX` sets no speed, so it leaves the fix's published speed to the procedure. `CVIA` also clears a `DSR`, as `DVIA` does.

A `CFIX` or constrained `DCTF` in the same transmission as the `DVIA`, before or after it (`,` or `;`), is restated with the via clearance: it keeps its restriction and takes no reverts, and a `CFIX` there sets no assigned altitude. If the transmission's `DVIA` is dropped before it fires (a later lateral command, `DELAT`/`DELCOND`, `NODEL`, a chain abort), the `CFIX` queued with it behaves like a lone `CFIX`, reverts included. `DVIA SPD <speed> <fix>` sets the speed on the fix and keeps its other fields, naming a fix off the route is refused before anything changes, and the speed is the controller's, so a later `DVIA`, `CVIA` or approach clearance gives the fix its published speed back.

**`DVXM`, descend via except a speed** — `DVXM <speed> [fix]` (or a Mach number, `M.78` / `.78`, at or above FL240) is a descend via that assigns the speed in the same transmission, so the via keeps it. The pilot reads back "descend via the SERFR4 arrival, except maintain 280 knots until EPICK" (or "Mach 0.78"); a `DVIA` reads "descend via the SERFR4 arrival" with ", except maintain 11000" or ", except cross EPICK at 250 knots". The STAR is the active one, else the filed one; with neither there is no readback.

Before and at the fix the assigned speed replaces every published speed while the published altitudes still bind; when the speed makes a published altitude impossible the pilot flies it with no call. Past the fix the assignment ends and the next published speed beyond it governs: a published speed at a fix passed during the exception, the named fix included, is not held as a ceiling and does not come back. With no fix there is no end: the speed stands past the STAR's end until ATC changes it.

A `CFIX` with a speed in the same transmission as a `DVXM` in knots to a fix is flown in route order, whichever of the two comes first: `CFIX SULRR A110 220, DVXM 250 LOHGN` crosses SULRR at 220, flies 250 from SULRR to LOHGN, then the published speeds. When the DVXM's fix comes before the crossing fix, the DVXM speed holds to its fix, the crossing is flown at its speed after it, then the published speeds.

A crossing at the DVXM's fix itself is flown at its crossing speed to that fix. With several crossings before the fix, the speed steps to each crossing's speed in turn, then the DVXM speed past the last one: `CFIX SULRR A110 220, CFIX KEENR A070 230, DVXM 250 LOHGN` flies 220 to SULRR, 230 to KEENR, then 250 to LOHGN.

A Mach `DVXM` is not flown this way: a `CFIX` with a speed after it in its transmission ends its exception. A `CFIX` in a later transmission still ends the DVXM's exception.

With no active or filed STAR it is refused as `DVIA` is (`No active STAR — descend via requires a STAR in the filed route`), and a fix that is not on the STAR part of the route (an enroute fix before the STAR, a fix off it, or one already passed) is refused with `Fix <fix> not found in current route`, both before anything changes.

A later `SPD`, `MACH`, `RNS`, `RPS`, `DSR`, `DVIA` or approach clearance before the fix cancels the pending end, and so does a `CFIX` with a speed in a later transmission, whose crossing then governs as any `CFIX` does. A vector or any direct (`DCT`, `DCTF`, a constrained `DCTF`, one that keeps the STAR included) ends the via and the exception but keeps the assigned speed (7110.65 §5-7-1.e); the end is never moved to another fix.

### Military Training Routes and Aerial Refueling

YAAT carries the DoD **AP/1B** routes: 648 IR/VR/SR training routes and 247 AR refueling tracks and anchors. A designator in a filed route (`SAT263043 IR149 LRD040028`) expands into the published points automatically; these commands are the clearances.

| Command | Effect |
|---------|--------|
| `CMTR IR149` | Cleared into IR149, maintain the route's published altitudes (7110.65 §9-2-6.a) |
| `CMTR IR149 50` | Cleared in, maintain 5,000 instead of the published block |
| `CMTR IR149 B50` | Cleared in, maintain at or below 5,000 — caps the block without lifting its floor |
| `MTRA` | Revert to the published altitude blocks after an assigned altitude |
| `XMTR KTCM` | Cleared out of the route to a clearance limit (§9-2-6.b) |
| `XMTR KTCM 240` | ...and maintain 24,000 after the route |
| `XMTR KTCM 240 VIA V495 SEA` | ...via a route of flight. The altitude goes **before** `VIA` |
| `SAYEXIT` | "Verify your exit fix estimate and requested altitude after exit" (§9-2-6.e) |
| `CAR AR1` | Cleared to conduct refueling along AR1 track at its published block (§9-2-13); an anchor reads "in the {X} anchor" |
| `CAR AR1 240 310` | ...maintain block 24,000 through 31,000 (without a block the RPO line shows the published one in parentheses and the pilot reads back only the clearance) |

**The altitude block flies itself.** A training route publishes a block per *segment*, so the aircraft works down through the published altitudes as it sequences the route with no further clearance. A refueling entry publishes one block for the whole track or anchor. `MTRA` restores the published profile after you have assigned something else.

**Speed.** AP/1B grants the 14 CFR 91.117(a) waiver, so an aircraft established on an IR or VR accelerates past 250 knots — 400 for a tactical jet. `SPD` overrides it. An SR is defined as 250 KIAS or less and never gets the waiver.

**`CMTR` and `CAR` are not interchangeable.** §9-2-6 covers IFR *training* routes; §9-2-13 covers refueling and has its own phraseology and a block altitude clause. Each verb rejects the other's routes and says which to use.

**VR and SR routes accept the command but are not clearances.** ATC issues no clearance into a VFR route, and an SR is not part of the MTR system at all. The aircraft is placed on the route as traffic and the reason is shown.

**One-way.** AP/1B routes prohibit course reversals, so an aircraft joins at the published entry point (or the first point still ahead of it), and a `DCT` back to a point it has already passed is rejected.

The protected corridor either side of the centerline is drawn on the radar under **Show nav route**, and the aircraft list's **MTR** column shows the route and its current block in controller shorthand (`IR149 050B060`).

### Speed Management

| Command | Effect |
|---------|--------|
| `SPD 210` | Exact speed: maintain 210 knots |
| `SPD 210+` | Speed floor: maintain 210 knots or greater |
| `SPD 210-` | Speed ceiling: do not exceed 210 knots |
| `SPEEDF 180` / `SPDF` / `SLF` | Force speed: assign a speed that overrides the 5nm-final restriction (`+`/`-` floor/ceiling supported). Unlike `SPDN` it converges via physics rather than teleporting IAS. Flown above 200 kt in a procedure turn, where a plain `SPD` is refused |
| `RPS` | Resume published speed: everything `RNS` does, and it also clears `DSR`, so the procedure's published speeds apply again. While taxiing it resumes the category taxi speed, as `RNS` does |
| `RNS` / `NS` | Resume normal speed: clears speed/floor/ceiling/Mach, preserves SID/STAR via mode and leaves a `DSR` in place. On a STAR it does not cancel the published speeds (AIM 4-4-12.f): the last "at" or "at or below" speed the aircraft crossed stays its ceiling until the next published speed restriction (AIM 5-4-1 NOTE 2), and a next published speed above the present one, or an "at or above" minimum, is targeted at once; a lower one is left to the planner's deceleration timing. An arrival on a long final that was slowed well below its approach profile speeds back up to it (outside roughly 15 NM; closer in it keeps slowing to its approach speed). When the arrival is already on its final approach speed profile — closer in than that, or within 10 knots of the profile speed — nothing changes, and the command answers `Resume normal speed — already on its final approach speed profile, no change` instead of `Resume normal speed` |
| `EXP` | Expedite the climb/descent already in progress. Climbs gain ~15% (thrust-limited) up to a per-category cap; descents roughly double (drag-limited) within a per-category band — e.g. a jet descent tops out at 4,000 fpm, a piston at 1,500. Requires an active climb or descent — rejected when the aircraft is level at its assigned altitude. On the ground with an assigned taxi route, raises the taxi speed cap by ~30% (jet 30→39 kts) and the acceleration to 1.5 kt/s (no increase for a Super or Heavy; mutually exclusive with a numeric `SPD` taxi speed); cleared by `NORM`, `SPD`, `RNS`, `HOLD`, `HS`, `GIVEWAY`, a `TAXI`/`TAXIAUTO` without `EXP`, or a `RES`/`CROSS` that releases the aircraft from a stop (see `TAXI … EXP` and `CROSS … EXP`). On a just-landed aircraft (rolling out or exiting), expedites the runway exit instead — earliest reachable exit + max-effort braking (see the exit commands above) |
| `EXP 50` | Assign 5,000 ft and expedite the climb/descent to it — one command, equivalent to `CM 50` (or `DM 50`) plus `EXP`. Rejected if the aircraft is already at that altitude. Like `CM`/`DM`, it cancels a pending `WAIT` climb or descent (a refused `EXP` clears nothing). On an aircraft cleared for an approach it follows the `CM`/`DM` rule (held until established outside the final approach fix, cancels the approach inside it; an "unable" leaves the approach in place), also as `CLAND, EXP 30`. To expedite *through* an intermediate altitude and resume the normal rate there, chain a level condition: `EXP; LV 50 NORM` |
| `NORM` | Resume normal vertical rate: clears expedite and any custom vertical rate |
| `RFAS` / `FAS` / `SPD RFAS` / `SPD FAS` | Reduce to final approach speed: sets speed to per-type approach speed (e.g., B738→144 kts). `SPD RFAS` is the same command as bare `RFAS` (normal deceleration, "unable" inside 5nm final); a trailing token (`SPD RFAS SUNOL`) is a parse error. `SPEEDF RFAS` is rejected: use `SPD RFAS`, or `SPDN RFAS` to set it instantly |
| `MACH .82` / `M .82` | Maintain Mach number (also accepts `0.82` or `82`); IAS adjusts with altitude. At or below FL240 the hold hands over to an IAS: at once when level there or descending to an altitude there, and on a descent that ends below FL240 when the aircraft reaches FL240 or the Mach's IAS reaches the lower of Vmo less 10 kt and the type's FL100 descent speed, whichever comes first. The IAS is the Mach's own at that moment, no higher than Vmo less 10 kt, and stands as an assigned speed. A `CFIX` with a speed and a constrained `DCTF` with a speed keep the Mach until the crossing speed takes over (the slowdown point for a lower crossing; for a higher one, when the Mach's IAS reaches it or at the acceleration point; at or below FL240 before that, the hold hands over to its IAS and slows at the slowdown point), then end it, held again past the fix (as a Mach above FL240, or as the IAS the handover would give at or below it); `WARP` ends it for good |
| `SMAX` / `BFS` / `MAXSPD` | Maintain maximum forward speed (7110.65 §5-7-2; VICE `SMAX`): the aircraft flies the fastest speed its type can fly, following it as altitude changes, a margin under the redline (AIM 4-4-12.c; 7110.65 §5-7-1.g NOTE 1): Vmo less 10 kt below the IAS/Mach changeover, Mmo less 0.02 above it, 0.9 × Vne for a helicopter (B738: 330 kt, M.80). For a piston airplane the margin is under its maximum structural cruising speed (Vno) at any altitude; for a type whose Vmo varies with altitude (Dash 8 Q400, CRJ, CL60, E170) it is under the Vmo at its present altitude, slowing ahead of a lower band when climbing or descending into it. Takes no argument. **SMAX departs from 14 CFR 91.117**: it lifts the 250 kt limit below 10,000 ft and the 200 kt limits under Class B and near Class C and towered Class D airports, while the type's own Vmo/Mmo still bind. Refused on the ground (`Maximum forward speed requires the aircraft to be airborne`), for a type with no known maximum (`Unable, no maximum speed is known for B738`) and inside 5nm final, as `SPD` is. It is an ATC speed assignment: `RNS`, `RPS`, `DSR`, an approach clearance, `DVIA`/`CVIA`, a new `SPD`/`SPEEDF`/`MACH`/`SPDN`/`RFAS` and the 5nm-final auto-cancel end it, as do `CFIX`, a constrained `DCTF` with a speed, and `WARP` (a crossing ends the SMAX assignment at once, but the aircraft keeps its present speed until the crossing's slowdown point and a Mach hold stays live until the crossing speed takes over); a crossing speed given while SMAX holds, or while it waits to come back, reverts to SMAX only past the route-order-last crossing fix with a controller-set speed, so every earlier crossing speed is flown first, and a later `SPD`, `MACH`, `RNS`, `RPS`, `DSR`, `SPDN` or `RFAS` given after the crossing restriction cancels that return (the later instruction stands). `SPD` and `MACH` are still refused past Vmo/Mmo, not the SMAX margin. The aircraft list's ASpd column shows `MAX 330` (`MAX M.80` above the changeover) and the EuroScope tag's speed field shows `SMAX` |
| `DSR` | Delete speed restrictions: clears all speed + suppresses via-mode speed at future waypoints; the aircraft resumes its normal speed schedule, so the next altitude command flies the type's schedule |
| `SPD 210; ATFN 10 SPD 180` | Maintain 210, then at 10nm final slow to 180 |
| `SPD 210 UNTIL 10` | Shorthand: maintain 210 until 10nm final, then cancel |
| `SPD 210 UNTIL 10; SPD 180 UNTIL 5` | Chained: maintain 210, at 10nm final slow to 180, at 5nm final cancel |
| `SPD 180 UNTIL AXMUL` | Fix-based: maintain 180 until reaching AXMUL, then resume normal speed |
| `SPD 180 AXMUL` | ATCTrainer alias for `SPD 180 UNTIL AXMUL` |

**Speed instructions and earlier crossing speeds** — a `SPD`, `SPEEDF`, `SPDN`, `MACH`, `SMAX`, `RNS`, `RPS`, `DSR` or `RFAS` from a later transmission than a crossing restriction cancels that crossing's speed (7110.65 §5-7-1; AIM 4-4-12.f.1), as an approach clearance does: each fix whose speed an earlier transmission set (`CFIX` with a speed, constrained `DCTF`, `DVIA SPD n FIX`) takes its published speed back, every pending speed revert is dropped, so passing the fix restores nothing, and the crossing altitude stays. The new instruction applies at the fix and past it. In the same transmission, after the crossing (`CFIX X 80 250, SPD 280`; `CFIX X 80 250, RNS`), the crossing speed stands to the fix and the instruction applies past it: `SPD 280`, a `SPD n+` / `SPD n-` bound, `MACH`, `SMAX`, `RNS`, `RPS` or `DSR` is what the aircraft goes back to past the route-order-last fix with a controller-set speed, and a bound or a `DSR` waits for the fix rather than overriding the crossing before it. A crossing speed restated on the same fix keeps the first revert. Within one transmission the last speed act wins: `CFIX X 020 180, SPEEDF 160` keeps the forced speed's revert, `SPEEDF 160, CFIX X 020 180` does not.

**Speed limits (14 CFR 91.117)** — an assigned speed above the limit (250 knots below 10,000 ft, 200 knots beneath a Class B shelf) is flown at the limit and taken up when the limit no longer applies — climbing through 10,000 ft or leaving the shelf — without a new instruction. A chained command behind it (`SPD 280; H 090`) advances once the aircraft has settled at the limit. This holds for an exact `SPD n` only: `SPD n+` / `SPD n-` bounds, a Mach hold and `SMAX` are not resumed as an assigned speed. `SMAX` is the one speed command that flies past 91.117.

**Obstacle departure speed limit** — an aircraft flying `CTO ODP`/`CTO VCOA` holds the legs' published speed limit as a ceiling: an exact or ceiling `SPD` above it is refused `Unable, departure procedure speed limit {limit} knots`, one at or below it is flown (an exact speed shows as exact, not "or less") and stays after the limit ends, and `SPDN`/`SPEEDF` override it. A VCOA's fit ceiling (the speed that keeps the orbit within the VCOA's distance at 30° of bank, held from liftoff until the aircraft reaches the VCOA's altitude, after which a `SPD` up to the type's speed is accepted; a leg's own published limit holds to its end) is judged the same way. `CFIX` speeds are refused the same way (see `CTO ODP`).

**200 knots near Class C and D (14 CFR 91.117(b))** — at or below 2,500 ft above the airport within 4 NM of a Class C or towered Class D airport, aircraft keep to 200 knots unless ATC assigns more: an exact `SPD` above 200, an `SPD n+` floor above 200, a controller crossing speed above 200 on a fix ahead, `SMAX` and `SPDN` each lift it, while an `SPD n-` ceiling or a Mach does not. Unlike the Class B limit, an assigned speed above 200 is flown, not held at the limit.

The same holds for the type's own maximum: every speed, whether assigned, a Mach hold, published or the automatic climb and descent schedule, is also held to the type's Vmo and Mmo, recomputed each tick, and an assignment held there is kept rather than cancelled.

**Unable: a speed the type cannot fly** — `SPD`, `SPEEDF`, `MACH`, a `CFIX` crossing speed and a constrained `DCTF` crossing speed are refused with an "unable" that names the speed the aircraft can fly, and change nothing (the aircraft keeps its speed and any earlier assignment):

- Past the maximum: `unable, 290 knots is the fastest we can do`; above the altitude where Mmo is the governing limit the pilot names a Mach number instead, `unable, Mach point eight two is the fastest we can do`. A `MACH` past Mmo is answered in Mach at any altitude, not in knots. The figure is rounded to 5 knots (the fastest down, the slowest up) or floored to the hundredth of a Mach, so it is always a speed the aircraft can fly.
- Below the minimum: the type's final approach speed, at every altitude, `unable, 140 knots is the slowest we can do`. A helicopter has no minimum, and a type whose minimum sits above its maximum is told only the fastest.
- A speed is refused only when the type can fly it neither at its present altitude nor at the altitude it is assigned (the cleared altitude, or the crossing altitude for a `CFIX`/`DCTF` fix). A speed it can fly at the assigned altitude is accepted and held at the limit until it gets there. A `MACH` is checked the same way, and any Mach number past Mmo is refused whatever the altitude. An altitude assigned later in the same comma block counts as the assigned altitude, so `SPD 280, DM 110` and `MACH .80, CM 330` are judged at 11,000 and 33,000 ft (a comma block carries no "then", so the order is the pilot's); the altitude is a `CM`, `DM`, forced altitude or an expedite to an altitude.
- `SPD n+` is checked against the maximum only and `SPD n-` against the minimum only. A type with no known limits refuses nothing, an aircraft on the ground is not checked, and a speed in a scenario preset is capped at the limit rather than refused.

**Floor and ceiling** — `SPD 210+` sets a minimum speed; the aircraft accelerates only if below 210 but maintains its current speed if already faster. `SPD 210-` sets a maximum; the aircraft decelerates only if above 210. Both are enforced continuously and respect the 250-knot limit below 10,000 ft. An exact speed command (`SPD 210`) clears any active floor or ceiling.

**Helicopter minimum** — a `SPD` value below 60 KIAS issued to an airborne helicopter is floored to 60 (the 7110.65 §5-7-3.5 minimum for radar-vectored helicopters), with a warning. Use a force-speed command (`SPEEDF` or the teleporting `SPDN`/`SPEEDN`) to command a lower speed.

**Taxi speed (ground)** — issued to a **taxiing** aircraft, `SPD {n}` sets its taxi speed to `n` knots — slower or faster than the category default (jet 30 / turboprop 25 / piston 20 / helo 15 kts). The value is clamped to 5 kts at the low end and to the expedite ceiling at the high end (jet 39 / turboprop 33 / piston 26 / helo 20 kts); corner slowdowns, hold-short braking, and conflict/give-way slowdowns still apply on top.

It is mutually exclusive with `EXP` (issuing either clears the other, and a crossing's expedite too); the cap applies to a runway crossing as well as the taxi (a `SPD` below the crossing's no-stop floor lowers the floor to it, so the crossing slows to the `SPD`, and `CROSS … EXP` does not lift it), and an expedited taxi or crossing under `SPD` accelerates at the normal rate. It persists across `HOLD`/`RES`. `SPD 0` (resume normal speed) restores the category default, as does a new `TAXI` clearance. Also fires from a conditional block, e.g. `AT B SPD 10` slows to 10 kts on reaching taxiway B.

**VFR altitude floor/ceiling (`CM A` / `CM B`)** — alongside the hard `CM 240` assignment, `CM A{altitude}` clears the aircraft to maintain VFR at or above the given altitude (floor) and `CM B{altitude}` at or below (ceiling). The altitude accepts shorthand or full notation via `AltitudeResolver` (`CM A025` = `CM A2500` = at or above 2,500 ft). The aircraft is free to drift inside the band; the boundary is what the controller assigns.

**Maintain present altitude (`PA`)** — `PA` alone is a `CM` at the present altitude rounded to 100 ft toward the direction of travel: toward the altitude target when it is 50 ft or more away, else by a vertical speed of 100 fpm or more, else the nearest 100 ft (descending through 7,230 it is 7,200; climbing through 4,530, 4,600). It never keeps an earlier assigned altitude, unlike `PTAC … PA`: it levels at present. The reply reads "Maintain {altitude}" and the pilot reads back "maintain {altitude}" whichever way the rounding went. Everything else is `CM`'s: the altitude is recorded as the assigned altitude, and it cancels climb via, descend via, earlier crossing altitudes, floors and ceilings and expedite; in the pattern it sets the pattern altitude, a hold or an intercept keeps flying, a final approach is cancelled, and it is refused on the ground and while landing as `CM` is. Unlike `CM`, it is refused while lining up, lined up and waiting or on the takeoff roll ("unable, on the runway — assign an altitude with CM") and airborne before the initial climb ("unable, below 400 ft AGL on the initial climb"). Where `PA` has no handler readback of its own (refused, queued behind a condition, in a later block, or beside another command's handler readback) the pilot reads back "maintain present altitude", never an altitude. It answers a pilot's request for lower as a denial (the pilot does not repeat it; see [Solo Training](SOLO_TRAINING.md) for the one later re-ask), and in a block it counts as an altitude assignment at the present altitude rounded (`REPORT REACHING 060, PA` while descending through 7,230 arms nothing). `PA` takes no argument (`PA 050` is refused).

**Altitude above the type's ceiling** — a climb to an altitude above the aircraft type's ceiling (`AircraftPerformance.Ceiling` from its profile) is refused when it is issued, the whole transmission with nothing applied or queued, and the pilot answers "unable 17000, maximum altitude 13000." (from FL180 up the forms read "unable FL200, maximum altitude FL180."). It applies to `CM` (and `CM A`), `DM`, `EXP` with an altitude, `CFIX` at or at-or-above, a constrained `DCTF`, `CVIA`, `CTO` with an altitude, `CTOPP`, `PTAC`, `CAPP` crossings, `CMTR` and `XMTR`, wherever the command sits: in a compound, behind `WAIT`, in a queued or conditional block, or behind a tower clearance. A `CVIA` is judged at the top it flies to: the lesser of its top (`CVIA nnn`, the SID's TDLS top, else the highest ceiling the SID publishes) and the filed cruise altitude, never below the highest floor the SID publishes on its flown legs (a P28A filed at 6,000 given `CVIA 150` on TECKY4 hears "Unable 13000, maximum altitude 12000."); a SID that publishes no ceiling is not judged. An altitude equal to the ceiling is flown, as is any descent (an aircraft above its ceiling may be cleared down), `PA`, a `CM B` or `CFIX B` bound, the force altitude, and any altitude for a type with no profile.

**Altitude clearances keep an assigned speed** — `CM`, `DM` and the VFR `CM A`/`CM B` forms do not end an ATC speed assignment (AIM 4-4-12.f). Only `RNS`, `RPS`, `DSR`, `DVIA`/`CVIA`, an approach clearance, a new speed or touchdown does: a landing, touch-and-go, stop-and-go or helicopter landing ends the assignment (and `SMAX`, a Mach hold, and a floor or ceiling) at touchdown, so a touch-and-go climbs out at the type's own speed. A go-around before touchdown keeps the assignment, but a go-around, low approach, procedure turn, military route or AR anchor that clears a `SPD n+` / `SPD n-` bound ends that speed with it.

**Published "at or above" floor** — while a SID or STAR is active, a minimum the aircraft crossed at a published "at or above" speed survives a re-issued `DVIA` or `CVIA`, `RNS` and `RPS` (7110.65 §5-7-1.d NOTE, §5-7-1.g NOTE 3), and gives way when the pilot slows for a lower published speed ahead. Past the procedure `RNS` and `RPS` clear it. A heading or direct command that applies (`FH`, `TL`, `TR`, `LT`, `RT`, `FPH`, `FHN`, `DCT`, `DCTF`, a constrained `DCTF`, `TLDCT`, `TRDCT`, `JRADO`, `JRADI`, `DEPART`, `JAWY`) ends the floor and the last-published-speed memory (7110.65 §5-7-1.e NOTE), unless an explicit ATC speed is in force; a refused one leaves them. A floor set by `SPD n+` is ATC's and is kept. An assigned speed above 250 kts kept into a descent below 10,000 ft is still capped at 250 (14 CFR 91.117).

**VFR aircraft** — an IFR aircraft gets it only when [VFR commands for IFR aircraft](#vfr-commands-for-ifr-aircraft) is set to **All VFR commands**, and it is not realistic there: the codified IFR forms are `MAINTAIN VFR CONDITIONS ABOVE/BELOW (altitude)` (7110.65 §7-1-2, only on pilot request) and VFR-on-top (§7-3-1), and a drift band conflicts with the IFR separation still owed. A plain `CM {altitude}` (or any other hard altitude assignment) clears any active floor or ceiling.

**ATFN (at final)** — `ATFN {distance}` is a compound-block condition that fires when the aircraft is within the specified distance (in NM) of the assigned runway threshold. Use it to set up staged speed reductions on approach: `SPD 210; ATFN 10 SPD 180; ATFN 5 RNS`.

**SPD UNTIL shorthand** — `SPD 210 UNTIL 10` expands to `SPD 210; ATFN 10 RNS`. When chained, intermediate blocks are generated automatically: `SPD 210 UNTIL 10; SPD 180 UNTIL 5` becomes `SPD 210; ATFN 10 SPD 180; ATFN 5 RNS`. Fix-based UNTIL is also supported: `SPD 180 UNTIL AXMUL` expands to `SPD 180; AT AXMUL RNS`.

**Traffic-pattern speeds** — each leg of the pattern has its own baseline speed (upwind/crosswind/downwind, then base, then final), and an aircraft joining a pattern targets the speed of the leg it actually joins: an `ELB`/`ERB` or `EF` entry slows toward base or final speed rather than accelerating to downwind speed first.

A speed **you** assign outranks those baselines and holds for the rest of the circuit — per 7110.65 §5-7-4 only the controller terminates a speed adjustment, so turning onto the next leg does not revert it. `RNS` hands the leg baselines back. The 5nm gate below applies only to an aircraft actually **on final**, so traffic on upwind, crosswind, downwind, or base accepts normal speed instructions even when it happens to be within 5nm of the threshold.

**Auto-cancel at the final gate** — Per 7110.65 §5-7-1.b.4, an ATC speed assignment is released — and a new speed instruction (`SPD`, `RFAS`, `RNS`, `DSR`, `MACH`, `SMAX`) declined with a pilot **"unable"** — when an aircraft is **inbound to land** on final inside the final approach fix or 5nm from the runway's landing threshold, whichever is closer to the runway (the controller can no longer adjust the speed; the pilot owns the approach speed). The final approach fix is the published FAF of the runway's instrument approach; a runway with none uses 5nm. Where the FAF is the closer point the refusal reads "Cannot assign speed inside the final approach fix [7110.65 §5-7-1.b.4]" (on the final approach phase, "unable, inside the final approach fix"), and a crossing speed at a fix inside it is refused with "unable crossing {FIX}, speed control ends at the final approach fix"; elsewhere the texts keep "5nm final" and "five miles out". Other entries in this file say "5nm final" for this gate.

On a runway with a displaced threshold the 5 miles are measured from the displaced (landing) threshold, not from the start of the pavement. The instruction is refused, not obeyed; the aircraft stays on its stabilized approach (it is never knocked off the final).

Inside the gate the aircraft never speeds back up: an arrival flying an approach or pattern slows to its own approach speed, and a hand-vectored arrival holds its last-assigned speed (or eases further down) but is never re-accelerated toward the descent default. (`RNS` issued on a long final, well outside the gate, does return a slowed arrival to its approach profile speed.)

This applies only on final — departures, go-arounds, and missed approaches climbing within 5nm of the field are **not** affected and accept normal speed assignments. To deliberately assign a speed to an arrival inside the 5nm gate (e.g. military or compression scenarios), use `SPEEDF`, which overrides the restriction and persists past the gate.

**DSR interaction** — `DSR` suppresses SID/STAR via-mode speed constraints at waypoints. The aircraft still follows altitude restrictions but ignores published speed restrictions. A new `SPD` command, `CVIA`, `DVIA`, or `RPS` clears the DSR flag (`RNS` leaves it in place).

**Approach fix speeds** — an approach fix keeps its published speed type. An "at or below" speed on an approach is a ceiling only: a slower aircraft keeps its own speed (a C172 on the KOAK I28R flies about 110 kt at GROVE, not 200) and a faster one slows at its usual point. An "at" speed is flown where the type can, else at the type's own speed; "at or above" is a floor. A follower never speeds up toward an "at" approach speed and keeps its spacing ceiling. A higher speed published beyond a maximum never takes the aircraft over that maximum first. A crossing speed you give (`CFIX`, a direct with speed, `DVIA SPD`) is still flown on an approach. SID and STAR speeds are unchanged.

### Holding Patterns

| Command | Effect |
|---------|--------|
| `HOLDP SUNOL 180 1M R` | Hold at SUNOL, 180° inbound, 1-minute legs, right turns |
| `HOLDP SUNOL 090 5 L` | Hold at SUNOL, 090° inbound, 5nm legs, left turns |
| `HOLDP SUNOL 184 R` | Hold at SUNOL, 184° inbound, right turns, standard legs (1 minute at or below 14,000 ft, 1.5 minutes above) |
| `HOLD SUNOL 180 1M R` | Same as HOLDP (parser detects holding pattern from arguments) |
| `HOLDP OAK106035 286 1M R` | Hold at the point 35 nm from OAK on its 106 radial |
| `HOLDP SUNOL 180 1M R EFC 1530` | The hold at SUNOL, with expect further clearance at 1530Z |
| `HOLDP SUNOL 180 R EFC +15` | The hold at SUNOL, with expect further clearance 15 minutes from now |

Hold format: `HOLDP {fix} {inbound_course} {leg_length} {L/R}` (three-token form: `HOLDP {fix} {inbound_course} {L/R|leg_length}`; direction defaults to right turns per 7110.65). Leg length ending in `M` is minutes; plain number is nautical miles. Legs are plain decimals read the same in every locale (`1.5M`); an exponent (`1e1`), a sign (`-1`) and `INFINITY` are refused. The inbound course is 001-360 (360 is north); `000` is refused.

The fix may be a full [fix-radial-distance](#fix-radial-distance-frd) (`OAK106035`). A fix's own name always wins, even one that looks like an FRD. A radial with no distance (`OAK106`) and an unknown anchor are "not found"; an anchor that gives no radial or no distance is refused by name ("WVI is a DME and cannot define a fix-radial-distance"). `HOLDP` takes no latitude and longitude.

The optional EFC pair `EFC HHMM` or `EFC +minutes` may follow the fix anywhere among the other arguments, in any case. `HHMM` is four digits, 0000-2359 with minutes under 60; `+minutes` is 1-99 and is converted to a Zulu time against the sim session clock when the hold is dispatched (a hold queued behind a condition converts when the block is issued, a `WAIT`-delayed hold when it fires). The EFC is refused when malformed (`invalid EFC '{v}': EFC must be HHMM (0000-2359) or +minutes (1-99)`), when it has no time (`EFC needs a time`) or when given twice (`duplicate EFC`). The result and the pilot readback then add "expect further clearance 1515" (spoken digit by digit); with no EFC the readback is unchanged. The pilot does not leave the hold at the EFC on its own: the hold ends only by a command, as before. `HPP`, `HFIX` and the 360s holds take no EFC, and the EFC is not shown as an ERAM hold annotation. The recording keeps the typed form (`EFC +15` or `EFC 1530`), so a replay converts a relative time again.

An omitted leg flies the altitude standard (AIM 5-3-8.j.4.a): 1 minute at or below 14,000 ft MSL, 1.5 minutes above. The altitude is the last altitude command (CM, DM, EXP with an altitude, or a forced altitude) after the HOLDP in the same block, else the assigned altitude, else the present one, taken when the hold is issued and not revisited as the aircraft climbs or descends; a queued hold is drawn and flown on the same leg.

The reply names the resolved leg ("Hold east of SUNOL on the 270 inbound course, left turns (1 min leg)"; a right turn is "(right turns, 1 min leg)", and a teardrop entry adds "(teardrop entry)").

The pilot reads the hold back: "hold east of SUNOL on the 270 inbound course, 10 mile leg, left turns, expect further clearance 1530". The direction is the compass point of the reciprocal of the inbound course, and at a VOR, VORTAC or TACAN the course is the radial held on ("on the 090 radial"). A leg is read only when typed (never the resolved standard one), and right turns and the entry are never read. A queued `HOLDP` reads back its EFC converted to Zulu when it was issued.

The hold takes the aircraft off its vector: the assigned heading is cleared when the hold starts (a queued hold keeps the vector until then), so a later `CAPP` builds the published procedure rather than an implied PTAC. Any RPO command (heading, altitude, approach, etc.) exits the hold.

An aircraft cleared to hold starts slowing to the maximum holding speed for the lower of its present altitude and the hold altitude when it is 3 minutes (at its present ground speed) from the fix (AIM 5-3-8.d), so it crosses the fix at or below it; a Mach hold or `SMAX` ends at that point. The maximum is a ceiling: an explicit `SPD` below it is kept through the entry and in the hold.

The explicit verb is `HOLDP`. However, `HOLD` followed by holding pattern arguments (fix name + inbound course + direction/leg) is automatically recognized as a holding pattern rather than a ground hold-position command.

### Hold Commands

| Command | Effect |
|---------|--------|
| `HPPL` / `HPPR` | Hold present position, left/right 360s |
| `HPP` | Hold present position (hover) — **helicopters only**; fixed-wing aircraft are rejected and should use `HPPL`/`HPPR` |
| `HFIXL {fix}` / `HFIXR {fix}` | Fly to fix, then left/right 360s |
| `HFIX {fix}` | Fly to fix, then hover — **helicopters only**; fixed-wing aircraft are rejected and should use `HFIXL`/`HFIXR` |

Starting any of these holds clears the assigned heading. Winged-aircraft holds (`HPPL`/`HPPR`, `HFIXL`/`HFIXR`) decelerate to holding speed while orbiting and resume normal speed when the hold is cancelled. Under a Mach hold (or `SMAX`) an aircraft keeps the Mach until it is 3 minutes (at its present ground speed) from the holding fix, where it ends and the aircraft slows to holding speed; a `MACH` given after the `HOLD` ends there likewise. A speed assigned during a hold, 360, 270 or S-turn stays: the maneuver neither slows the aircraft further (a hold reaching its fix) nor changes the speed when it ends. An altitude or speed command is flown without leaving the hold; any other command, such as a heading, clears it.

### Track Operations

Track operations control aircraft ownership, handoffs, and coordination.

These commands use STARS-style [TCP](#glossary) codes (e.g., "2B" = subset 2, sector B), ERAM center codes (e.g., "C44" = center sector 44), or ERAM→TRACON codes that name a neighboring terminal position by its single-character facility prefix plus TCP (e.g., "Q2B" = NorCal's Boulder sector — the prefix comes from the facility's vNAS `singleCharacterStarsId`).

They also take interfacility codes that hand off to an adjacent terminal facility (e.g., "Δ3" = Fresno, "Δ31H" = Fresno's Chandler sector — entered with the tilde/delta key in CRC and resolved from the facility's STARS handoff IDs).

#### Active Position

By default, you operate as the scenario's student position. Use `AS` to act as a different position:

| Command | Effect |
|---------|--------|
| `AS 2B` | Set your active position to TCP 2B (persistent until changed) |
| `AS OAK_GND` | Set your active position by callsign — for a position that shares its TCP with another |
| `AS NCT_APP@1M` | Set your active position by callsign and TCP — for a callsign the config uses on several TCPs |
| `N135BS AS 2B TRACK` | Act as 2B for this command only (prefix mode) |

Resolution order: per-command `AS` prefix > persistent active position > student position default.

A scenario preset may lead with `AS {tcp}`, bare or after `WAIT n` / `WAITD n` (`AS 2B RD …`, `WAIT 30 AS 2B RDACK …`): the command after it runs acting as that position, at once or when the wait ends, so track and coordination verbs (`RD`, `RDACK`, `RDH`, `RDR`, `RDAUTO`) work from a preset. A TCP that does not resolve warns `[Preset] could not apply: Unknown position: {tcp}`. A coordination verb in a preset with no `AS` warns `[Preset] could not apply: No active position — use AS to set one` (`[Deferred] …` when its wait ends). A preset led by `AS` runs on its own and is never joined into a `CFIX` composition.

A position argument resolves as a TCP code (`2B`), an ERAM sector (`C44`), an interfacility handoff code, and last as a position callsign (`OAK_GND`) or `callsign@tcp` (`NCT_APP@1M`). A CRC client's position is synced onto its RPO connection as that connection's own recorded `AS`, using the shortest of those forms that names the position exactly.

Ownership and pointout commands (`HO`, `ACCEPT`, `CANCEL`, `DROP`, `PO`, `OK`, `PORJ`, `PORT`) infer the acting position from the track itself — the current owner for `HO`/`CANCEL`/`DROP`/`PO`, the handoff target for `ACCEPT`, the pointout recipient for `OK`/`PORJ`, the pointout sender for `PORT` — so they never need an `AS` prefix.

`TRACK` claims an unowned track and so must say who is claiming it: either implicitly (your active position, the student position by default), via an `AS` prefix, or directly with a `TRACK [position]` argument (e.g. `TRACK 3Y` — a one-shot equivalent of `AS 3Y TRACK`). `AS` still matters for the no-argument `PO` while a pending pointout exists (your position tells an acknowledge from a retract); with no pending pointout it points out to the student position, like a bare `HO`. It also sets your persistent active position.

Changing your active position also updates the radar display:
- **DCB map shortcuts** switch to the position's configured 3x2 map group.
- **Weather airports** update to the position's STARS area's underlying airports.

#### Track Commands

| Command | Effect |
|---------|--------|
| `TRACK` | Initiate control — take ownership as your active position (the student position by default) |
| `TRACK 3Y` | Initiate control as a specific position — claims the track for TCP 3Y. Equivalent to `AS 3Y TRACK`, but one-shot: it does **not** change your persistent active position |
| `DROP` | Terminate control — release ownership (acts as the current owner) |
| `HO` | Hand off to the student position (no argument needed) |
| `HO 3Y` | Handoff to TCP 3Y (initiated from the current owner); refused when that position already owns the track. A TCP nobody is working goes to the attended position it is consolidated into, listed in the scenario or not (NCT `HO 1T` with 1T consolidated under 1M: `Handoff N123AB to 1T (redirected to 1M)`) |
| `HO C44` | Handoff to ERAM center sector 44 (initiated from the current owner) |
| `HO Q2B` | Handoff from a Center sector to a neighboring TRACON position named by its facility prefix + TCP (e.g. `Q2B` = NorCal Boulder); the bare TCP (`HO 2B`) also works |
| `HO Δ3` | Handoff to an adjacent terminal facility by its interfacility code (the Δ/tilde entry — e.g. `Δ3` to Fresno, `Δ31H` to Fresno's Chandler sector), decoded from the facility's STARS handoff IDs |
| `HOF 3Y` | Force handoff to TCP 3Y (transfers ownership regardless of current owner) |
| `ACCEPT` / `A` | Accept a pending inbound handoff (acts as the handoff target) |
| `CANCEL` | Retract a pending outbound handoff (acts as the current owner) |
| `ACCEPTALL` | Accept all pending inbound handoffs (global — no callsign needed) |
| `HOALL 3Y` | Handoff all your aircraft to TCP 3Y (global — no callsign needed); refused for a track that position already owns |
| `PO 3Y` | Point out to TCP 3Y; a TCP nobody is working goes to the attended position it is consolidated into, as for `HO 3Y` |
| `PO` | Point out to the student position; when a pending pointout involves you, acknowledges it as its recipient or retracts it as its sender |
| `OK` | Acknowledge a pending pointout |
| `PORJ` | Reject a pending inbound pointout |
| `PORT` | Retract your outbound pending pointout |
| `POHO` | Convert an incoming pointout to a handoff and accept it — ownership transfers to the pointout recipient (the STARS `**` + slew entry) |
| `FQL 1M 2B` | Force quicklook at the listed TCPs — each sees a forced FDB until it slews to acknowledge (the STARS `**`/`**(TCP)`/`**ALL` entries) |
| `FQLCLR 1M` | Clear TCP 1M's forced-quicklook entry (what a forced TCP's own slew does) |
| `CAACK` | Acknowledge conflict alerts for this aircraft |
| `CAINH` / `CAI` | Toggle conflict alert inhibit on/off |
| `CASUP UAL123` | Toggle the suppression of the active STARS conflict alert between this aircraft and UAL123 (either side of the pair suffices); a second CASUP restores it. Refused when the pair has no active STARS alert. The suppression ends with that alert, so a later conflict alerts again. Suppressing acknowledges the alert. ERAM STCA is not affected (use ERAM `CO`). Meant for an alert whose separation the sim cannot see (visual separation, dependent approaches). For aircraft routinely operating without standard separation (MARSA, formation), use `CAINH`. |
| `DBINH` | Inhibit the flashing duplicate-beacon indication on the owner's data block (what the owner's slew does in STARS) |
| `CT` | Tell pilot to contact the next controller — auto-resolves to the just-accepted handoff target (`CONT`, `CON` and `CONTACT` are aliases of `CT` in every form below) |
| `CT TWR` / `CT GND` | Tell pilot to contact the tower or ground of the aircraft's airport: the airport it is on. In the air it is the first of these: the airport of its approach or landing clearance; the runway it is taking off from; its STAR's destination; its SID's origin; its assigned runway's airport; a departure's origin or an arrival's destination. Where the airport has several on different frequencies, the one online in the scenario is taken, else the student's own; otherwise the command is refused with the frequencies to choose from (`two towers at OAK: 127.2 or 118.3, give the frequency`) |
| `CT DEP` / `CT APP` / `CT CTR` | Tell pilot to contact departure, approach or center: the handoff target of that kind, else the one such position online in the scenario (the student's own counts), else refused asking for the frequency. For a departure, `CT DEP` takes the departure frequency of its sent pre-departure clearance, then its SID's default, before an online position; for an arrival or overflight it takes the handoff target only |
| `CT OAKLAND TOWER` | Tell pilot to contact a position by its radio name (two or more words ending in tower, ground, departure, approach or center); several positions of one name narrow as the words above do |
| `CT OAK_TWR` / `CT CONT OAK_TWR` | Tell pilot to contact a specific position by callsign (use to disambiguate when two positions share a STARS scope, e.g. OAK_TWR vs OAK_GND on 3O) |
| `CT 121.9` | Tell pilot to contact a position by frequency in MHz (±5 kHz tolerance covers 25 kHz and 8.33 kHz spacing). A frequency several positions share goes to the student's own position first, then to the issuing position's facility (the student's by default), then to the aircraft's airport and the facility above it |
| `CT 3O` | Tell pilot to contact a position by TCP code; refused as ambiguous, naming the callsigns, when several positions share the TCP |
| `MON` / `MON TWR` / `MON OAK_TWR` / `MON 121.9` / `MON 3O` | Tell a pilot on the ground to monitor a position: the transfer of `CT`, with no check-in (FAA 7110.65 §2-1-17.e). Takes `CT`'s targets; `MONITOR` is an alias. An airborne aircraft is refused `Unable, MON is for ground hand-offs; use CT`; a queued or conditional `MON` is judged when it fires |
| `FCA` | Frequency change approved — VFR dismissal when there is no next controller (FAA 7110.65 §7-6-13) |
| `CLBRV` / `CBRV` / `BRAVO` | Cleared through/to enter/out of Bravo airspace. In solo training, clears the aircraft into one Class B (the one it waits on, else the one it is laterally inside, else the first it is projected to enter within 120 s; nothing changes when there is none) and satisfies that Class B's entry gate (FAA 7110.65 §7-9-2); a heading, direct, pattern entry or approach clearance into the Bravo also counts as the clearance there, and the pilot reads back "cleared into the bravo". The clearance is per Class B and never carries to another, so a pilot cleared into one asks again for a different one. Before the aircraft first enters it, only a full-stop landing or a new clearance ends it; after entry it ends once the aircraft has been outside it, with no re-entry projected within 120 s, for 120 s in a row. A touch-and-go, a frequency change and a vertical exit under a shelf keep it. |
| `RMOB [minutes]` | Remain outside Bravo airspace, expect clearance in `minutes` (1 to 60) when given (FAA 7110.65 §7-9-2.a, .c). Solo training only. The Class B is the one the pilot waits on, else one already told to remain outside, else the one `CLBRV` would pick, else the nearest within 30 NM; with none the pilot says "say again, we're not near the bravo". Outside it, the pilot reads back "remain outside the bravo, expect clearance in five minutes", holds at the boundary (a later vector into that Class B is read back as "heading zero niner zero takes us into the bravo, we're not cleared" and the pilot keeps holding), ends any clearance into it, and takes no implicit clearance into it or request of its own for it until an explicit `CLBRV`. An open Class B request is denied. A pilot that was waiting asks once, "any estimate on the bravo?", about five minutes later (the minutes plus one minute when given), and once more if unanswered; `STBY` leaves it holding silently and a second `RMOB` ends the asks. Already inside that Class B (3D), the pilot says "we're inside the bravo, say intentions" and keeps its clearance. A frequency change does not lift it |
| `STBY [reason]` / `STANDBY [reason]` / `ROGER` / `RGR` | Acknowledge pilot contact without issuing a maneuver. In solo training, satisfies the VFR Class C two-way-comms gate when targeted at that aircraft (AIM 3-2-4; FAA 7110.65 §7-8-4). `STBY` and `STANDBY` take an optional free-text reason (`STBY company B738 pushing off gate S5`), read as `Standby, <reason>`: a `STBY` that starts the line takes all the rest of it, `AND`, `THEN` and commas included (a `;` still starts a new block), so type other commands before it (`FH 270, STBY traffic pushing off gate S5`), where a comma ends the reason. `ROGER` and `RGR` take no text |
| `AGAIN` / `AGAIN CS` | Say again, solo training only (pilots speak on the frequency only there; elsewhere it is refused with "AGAIN is solo-training only; pilots speak on the frequency only in solo training"). The pilot repeats its whole last transmission (`AGAIN`) or only its call sign (`AGAIN CS`), after its own line if one is still waiting. A pilot that has not spoken says it did not say anything; one that has left your frequency is refused. A second request while one is pending is a no-op (`Say again already requested (N123AB)`). It answers nothing: the pilot's call stays unanswered, though your transmission counts as airtime on the frequency. To a pilot whose call was blocked, it instead has that pilot make the blocked call again 1 to 4 s later |
| `AGAIN` / `AGAIN CS` with no aircraft | Unaddressed say again ("Aircraft calling, say again" / "Aircraft calling, say again your call sign"). A typed `AGAIN CS` is always unaddressed, even with an aircraft selected; a bare `AGAIN` is unaddressed only when nothing is selected, and goes to the selected aircraft otherwise. The client sends it as the global verb `AGAINU` / `AGAINU CS`, which students do not type; voice can place it in the command box, where "aircraft calling, say again" or "station calling, say again" (optionally with a facility name and "your call sign") becomes `AGAINU` / `AGAINU CS` even with an aircraft selected. The pilot is the one whose call still awaits a controller response, else the one that transmitted last (ties to the lower call sign), skipping pilots that have left your frequency. The result names the pilot (`Say again → N123AB`, `Say again callsign → N123AB`) or reads `Say again: no pilot has called`. When calls have blocked each other, every blocked pilot instead calls again 1 to 4 s later, the result names them all, and other pilots wait until those calls are through |
| `BLOCKED` | "Blocked, say again": the same as the unaddressed say again above, even with an aircraft selected. A typed "BLOCKED, SAY AGAIN", alone or as "AIRCRAFT CALLING (facility), YOU WERE BLOCKED, SAY AGAIN", does the same, and so does saying "blocked, say again" |
| `STBY` / `STANDBY` with no aircraft | Unaddressed stand by ("Aircraft calling, stand by"), solo training only. Sent as `STBYU`; by voice, "aircraft calling (facility), stand by" does it even with an aircraft selected. With calls blocked, every blocked pilot waits 20 to 30 s to call again. Otherwise the pilot awaiting you, else the last to make its own call, holds its calls 20 to 30 s. The result names them (`Stand by → N123AB`) or reads `Stand by: no pilot has called`. It does not establish two-way communications |
| `GHOST N12345 28R` | Create ghost track off 28R (auto-stagger, scenario airport) |
| `GHOST N12345 KOAK 28R` | Create ghost track off 28R at KOAK |
| `GHOST N12345 37.7 -122.2` | Create ghost track at exact position |
| `AN 3 RV` / `BOX 3 RV` | Write "RV" in strip annotation box 3 (boxes 1-9) |
| `AN 3` | Clear strip annotation box 3 |
| `AN 3 ?` | Writes a checkmark (✓) in strip annotation box 3. Typing `?` in the inline annotation editor substitutes live; the server also normalizes any `?` on incoming AN commands (per CRC docs/crc/vstrips.md:130). |
| `STRIP Ground` | Push flight strip to "Ground" bay (first-available slot in rack 1) |
| `STRIP Ground/2/3` | Push flight strip to Ground bay rack 2, slot 3 (1-based) |
| `SCAN NCT` | Copy flight strip to external "NCT" bay; originator keeps the strip in place. External bays only — internal-bay SCAN errors. A bare external bay name works without its facility (`SCAN NC1` sends to `NCT/NC1`); a bare name two external facilities both own is refused. |
| `SCAN NCT/2/1` | Copy to external NCT bay, rack 2 slot 1. Repeat scans to the same bay stack as separate copies. |
| `HSC Ground Hello\World` | Create half-strip in Ground bay (rack defaults to 1) with two lines (`\` separates lines, max 6) |
| `HSC Ground/2 line2` | (with aircraft selected) Create half-strip in Ground rack 2 with callsign as line 1, "line2" as line 2 |
| `HSA Hello\Updated\Body` | Amend half-strip whose first line is "Hello" — replaces all lines with `Updated`, `Body` |
| `HSA Ground Hello\New` | Same, scoped to "Ground" bay (use to disambiguate when key matches in multiple bays) |
| `HSD Hello` | Delete half-strip whose first line is "Hello" (auto-search across bays) |
| `HSD Ground Hello` | Delete with explicit bay scope |
| `RACKSORT OAK/Ground 1/2 ON` | Keep rack 2 of OAK's "Ground 1" bay sorted: tail registrations (N1234) A-Z at the top, then airline callsigns (AAL2210) A-Z, strips with no callsign at the bottom. A strip moved into the rack lands in its sorted slot. Separators stay put and split the rack into separately sorted runs |
| `RACKSORT OAK/Ground 1/2 OFF` | Stop sorting the rack; strips stay where they are |
| `BLANKM BLANK_1 OAK/Ground 1/2` | Move blank strip `BLANK_1` to the top of rack 2 of OAK's "Ground 1" bay, from another rack, another bay or the printer. The strip keeps its id, text and ink |
| `BLANKM BLANK_1 OAK/Ground 1/2/1` | Same, to slot 1 (the bottom) of the rack |
| `SP1 OAK` | Set scratchpad 1 |
| `SP1` | Clear scratchpad 1 |
| `SP2 I8R` | Set scratchpad 2 |
| `SP2` | Clear scratchpad 2 |

STARS scratchpads hold at most **3 characters** (4 when the facility enables 4-character scratchpads). A longer entry is rejected with `FORMAT` and the existing value is left unchanged. The ASDE-X (`ASDXSP1`/`ASDXSP2`) and ERAM scratchpads are governed by their own rules and are not bound by this limit.

Scratchpads support **undo/toggle**: entering the same value again restores the previous value, and clearing an already-cleared scratchpad restores the previous value.

**Monitoring (`MON`).** The pilot reads back "Monitor tower, {callsign}" and repeats a frequency only when you gave one (`MON 121.9`). While it monitors it makes no initial call-up, ready-for-departure, lined-up or taxi-in call, and repeats no unanswered request.

Left unaddressed for 3 minutes at the hold line or clear of the runway, it makes that one call and goes quiet again. The next `CT`, `FCA` or `MON`, or an instruction from the monitored position, ends it ([User Guide](USER_GUIDE.md#solo-training)).

#### Note

| Command | Effect |
|---------|--------|
| `NOTE Watch wake, exam prep` | Set the instructor note shown on the aircraft's datablock |
| `NOTE` | Clear the note |

`NOTE` is an **instructor freetext annotation** distinct from STARS scratchpads. It preserves case and spaces, is capped at **64 characters** (longer text is truncated), and renders as an extra **amber line at the bottom of the datablock** on both the radar (STARS and EuroScope tag styles) and ground views.

A scenario aircraft starts with the RPO note its scenario sidecar holds (`yaatRpoNote`) as its note, a multi-line note made one line and cut to the cap; `NOTE` overwrites it. It follows the aircraft across views, reconnects, and recordings, but is **instructor-only — it is never projected onto the student CRC STARS/Tower scopes**. Besides the command, a note can be set by right-clicking the aircraft (Data Block → Note… on the radar; Note… on the ground and aircraft-list menus; or clicking the note line on a EuroScope tag).

#### Half-Strips

`HSC`, `HSA`, and `HSD` create / amend / delete free-form vStrips half-strips. They run in two modes:

- **Global** (no aircraft selected) — the user types every line of the half-strip.
- **Aircraft-scoped** (an aircraft is selected) — the callsign is automatically used as line 1 and as the lookup key for amend/delete.

Lines are separated by a literal backslash `\` and capped at 6 lines total.

**A bay reference may name its facility.** The wire form is `facility/bay[/rack[/index]]` — `OAK/Ground 1/2` is rack 2 of OAK's "Ground 1" bay. The facility segment is optional: a bare bay (`Local`, `Local/2`), as vNAS/ATCTrainer scenarios write it, is read as one of the student position's own bays. Bay names are only unique within a facility (SFO, SJC and PAO all own a bay called "Ground"), so a bare name that more than one of the student's own facilities owns, or (for every verb but `SCAN`) that only an external facility owns, fails with "Unknown strip bay or invalid rack/index"; qualify it to address that bay, and to address another facility's bays from its strips tab. A first segment that names an accessible facility is always read as the facility.

Bay names are matched case- and whitespace-insensitively, so `OAK/Ground 1` can be typed `OAK/Ground1`. Rack and index are 1-based; without a rack the strip lands on the first one. STRIP, SCAN, HSC, HSM, HSO, HSS, SEP, SEPE, SEPD, SEPM (`SEPM <id> [facility/]bay/rack/index`, all three required), RACKSORT (rack required, no index), BLANK, BLANKD, and BLANKM (`BLANKM <id> [facility/]bay[/rack[/index]]`) all take this same form, except that `HSC` and `RACKSORT` still require the facility. A bare name is read as one of the student's own bays on every verb but `SCAN`, whose target is an external bay: `SCAN NC1` names the external facility's bay, and a bare own bay (`SCAN Local`) is refused. `BLANKD` with a bare bay/rack searches only that rack, and with a bare bay the whole bay.

A scenario preset's `STRIP` or `HSM` (including one behind a `WAIT`) obeys the session setting "Run scenario strip moves": off, the move is skipped and the strip stays where it is; typed and CRC-driven moves are unaffected.

`HSA` and `HSD` do **not** require a bay. They search every accessible strip bay for a half-strip whose first line matches the lookup key (case-insensitive). If exactly one half-strip matches, it is amended or deleted; if more than one matches across bays, the command fails and lists the bay/rack pairs so the user can disambiguate by adding the bay explicitly.

**Bay vs. key disambiguation rule (HSA / HSD only):** the parser treats the first whitespace-separated token as a bay specifier *if and only if* it contains a `/` and no `\`. Otherwise the entire argument is the body. (A bay spec always carries the `facility/bay` slash, which is what makes this unambiguous.) Examples:

| Input | Bay? | Body |
|-------|------|------|
| `HSA key\new1\new2` | — | `key\new1\new2` (auto-search) |
| `HSA OAK/Ground 1 key\new1` | `OAK` / `Ground 1` | `key\new1` |
| `HSA OAK/Ground 1/2 key\new1` | `OAK` / `Ground 1` rack `2` | `key\new1` |
| `HSA key` | — | `key` (no `/`, so not a bay) |
| `HSA HSTRIP_<id> new1\new2` | — | `HSTRIP_<id>\new1\new2` (id-form lookup) |

Because of this rule, a single-token global delete like `HSD Ground` is interpreted as "delete the half-strip with first line `Ground`" (auto-search); the bay-scoped form is `HSD OAK/Ground 1 <key>`. Aircraft-scoped delete with no bay is just `HSD`.

**Strip-id form (UI default):** if the first token starts with `HSTRIP_` it is always treated as a strip id (lookup matches by `Id`, not by first-line text), never as a bay name. The strips UI and the CRC → canonical translator always emit this shape so two half-strips with the same first-line text remain individually addressable. Empty half-strips with no first-line text also work: `HSD HSTRIP_<id>`, `HSA HSTRIP_<id> line1\line2`, `HSO HSTRIP_<id>`, `HSS HSTRIP_<id>`.

`HSA HSTRIP_<id> …` is always a literal replacement of every line — even with an aircraft selected, the callsign is **not** prepended (put it in line 1 yourself). Mirrors the `SEP_<id>` and `BLANK_<id>` id-prefix handling on `SEPD` / `SEPE` / `SEPM` / `BLANKD` / `BLANKM`. Half-strip and separator ids are 8-char hex (e.g. `HSTRIP_aece26a3`); legacy 32-char GUID ids in older recordings keep working.

**Full-strip id form (UI default for STRIPD / STRIPO / AN / STRIP):** the four full-strip verbs accept an optional leading full-strip id token to address a specific strip. A full-strip id is `STRIP_<id>` (a departure or a scanned copy `STRIP_{callsign}_{shortGuid}` sharing its callsign with the original) or `ARRIVAL_{callsign}` (an arrival strip — the only way to move or delete one, since its id is not a bare callsign).

`STRIPD STRIP_<id>` / `STRIPD ARRIVAL_<id>` deletes a specific strip; `STRIPO …` toggles offset; `AN STRIP_<id> 3 RV` annotates; `STRIP STRIP_<id> OAK/Local 1/2/3` moves. Terminal users keep the bare callsign-keyed shorthand. Bare `STRIP {facility}/{bay}` moves an existing strip only — if no `STRIP_{callsign}` strip exists it errors rather than creating a blank one.

**`AN` and `STRIPO` require the strip to be in a bay.** Both are rejected while the strip is still in the printer ("…is still in the printer — move it to a bay first"): annotation boxes are edited in a bay and offset slides a strip within a rack, neither of which applies to an unfiled printer strip (matches vStrips, whose printer view only offers *Move to Bay*). Use `STRIP <facility>/<bay>` to file it first, or `STRIPD` to discard it — both still operate on printer strips.

**`RACKSORT` keeps a rack sorted.** `RACKSORT facility/bay/rack ON` sorts the rack at once and then keeps it sorted top to bottom: tail registrations (anything that is not three letters then a digit) A-Z, then airline callsigns A-Z, then strips with no callsign (blank strips, empty half strips) at the bottom, ties broken by strip id.

A full strip sorts by its callsign and a half strip by the text in its first line. A strip moved into the rack (`STRIP`, `SCAN`, `HSM`, a drag, a spawn) takes its sorted slot, and the move's response names the slot it landed in with `(auto-sorted)` when that is not the slot you asked for.

Separators keep the slot they were put in and split the rack into runs that sort independently. The flag survives a scenario restart and is part of snapshots and recordings. `RACKSORT … OFF` stops sorting and leaves the strips where they are. The result reads `Rack OAK/Ground 1/2 auto-sort on` (or `off`). In the Strips tab it is the rack's **Auto-sort this rack** menu item.

| `TA 120` / `TA 12000` | Set temporary altitude, FL120: read as an altitude argument, but a value that is not a whole hundred of feet (`TA 12050`) is refused; an ERAM `P` prefix (`TA P120`) is accepted and `TA 0` clears |
| `QQ 120` | ERAM's name for the same: a hundreds-only field, where a value of 1000 or more is feet cut to hundreds |
| `CRUISE 240` / `CRUISE 24000` | Set cruise altitude, read as `TA` reads it |
| `QZ 240` | ERAM's name for `CRUISE`: a hundreds-only field, as `QQ` |
| `PRA 250` | Set pilot reported altitude (in hundreds; `PRA 0` clears) |
| `ONHO` / `ONH` | Toggle on-handoff status |
| `LDR 3` | Set leader line direction (1-9; `LDR 5` = default) |
| `JRING 3` / `JRING` | Draw a TPA J-Ring of radius 3 NM on **your** radar (1-30 NM); bare `JRING` clears it |
| `CONE 5` / `CONE` | Draw a TPA Cone of length 5 NM along the target's track on **your** radar (1-30 NM); bare `CONE` clears it |

`JRING` and `CONE` are instructor-only proximity tools that emulate the STARS TPA J-Ring / Cone (`*J` / `*P`) on YAAT's own Radar. They are **never** drawn on the student's CRC scope — the student's automatic ATPA "P-cones" and their own manual TPA graphics are unaffected. The Cone's wedge angle defaults to the CRC-exact 2° and is adjustable under Settings › Radar › Overlays.

#### vTDLS (Pre-Departure Clearance)

Real vNAS exposes a separate web app, [vTDLS](https://tdls.virtualnas.net/),
that controllers use to issue PDCs. YAAT emulates this as both an in-client
tab and a browser app served from `/vtdls/` on the deployed server.

**Auto-queue:** When a flight plan is filed at a TDLS-configured facility
(e.g. KOAK, KSFO, KSJC, KSMF, KRNO under NCT), the server auto-emits a
`TDLSQ` internally. The Pending callsign appears in the DCL list without
controller action. Pre-files (CID with a filed plan but no active sim
aircraft) also generate entries.

**Send:** `TDLSS` ships the prepared clearance with nine `|`-separated
fields. The vTDLS UI's flight-plan editor builds the canonical string from
the dropdown selections. Mandatory-field validation (per facility) is
enforced before the Send button enables — typing the canonical bypasses
the UI but the server-side mandatory-field check still applies.

| Form                                       | Effect                                                              |
|--------------------------------------------|---------------------------------------------------------------------|
| `TDLSS Expect\|Sid\|...`                   | Issue PDC with the nine pipe-separated fields.                      |
| (empty between pipes)                      | Field is null on the server side.                                   |

After Send: an RPO-visible terminal entry fires (`[TDLS PDC sent at OAK]
Expect=10 MIN, SID=OAKLAND4.ALTAM, …`), and the pilot's clearance is
applied silently — no voice readback. Roughly 3 seconds later, the server
auto-fires `TDLSW` (Wilco). The controller can force this earlier with a
manual `TDLSW`.

**Dump:** `TDLSDUMP` (alias `TDLSD`) removes the PDC and locks out the
(facility, callsign) pair for the rest of the session. The pilot loses the
TDLS-silent flag, so a subsequent `CL` voice clearance behaves normally.

**Operational configurations:** some facilities split their SIDs across named
configurations, so an east/west runway split issues different departure
frequencies, maintain altitudes, or local info. `TDLSOPS OAK OAKE` selects one
for the whole room — it is a global command, not aircraft-scoped. The
configuration may be given by name (`OAKE`, or `Logan Sid` — names can contain
spaces and match case-insensitively) or by its id, which is what the vTDLS
footer menu sends. Facilities without ops configs reject the command.

Items time out at 2 hours after queue; the TTL sweep happens in
`TickProcessor.ProcessTdlsExpiry`. Snapshots preserve Pending/Sent items
and the Dumped lockout; per-facility configs are re-fetched from the vNAS
data-api on session restore.

#### Coordination (Rundown List)

Coordination commands manage departure releases between tower and approach controllers. Coordination channels are loaded from the [ARTCC](#glossary) config when a scenario is loaded.

| Command | Effect |
|---------|--------|
| `RD [listId]` | Send a departure release (auto-detect list if omitted) |
| `RDH [listId] [text]` | Hold a release without sending; or send a held release |
| `RDR [listId]` | Recall a sent release, or delete an unsent one |
| `RDACK [listId]` | Acknowledge a received release |
| `RDAUTO <listId> [ON|OFF]` | Toggle (or explicitly set) auto-acknowledge for a list (global — no callsign needed) |
| `RDDEL [listId]` | Delete an existing release outright (the CRC F13 re-entry form) |
| `RDPOS [listId] <line>` | Move a release to a 1-based line in the list |
| `RDTXT [/listId] <text>` | Set a held (unsent) release's message text; `/listId` names the list when the sender is on several |

The `text` of `RDH` and `RDTXT` is sent in capitals and runs to the end of the line, separators included: `RDTXT /1 HOLD, GO` sets the message `HOLD, GO` rather than chaining a `GO`. Put the message last when chaining (`HO 3G; RDTXT /1 HOLD, GO`).

`RDH` on an aircraft whose item on the list is already sent (Unacknowledged or Acknowledged) is refused like `RD`: `<callsign> already has a coordination item on list <id>`. `RDH` with text on an aircraft whose item is still Unsent is refused (`<callsign> already has an unsent item on list <id>: change its text with RDTXT, then send it with RDH`), as is the CRC hold-at-line entry with text; plain `RDH` still sends it. `RDH` or `RDR` naming a list from a position that does not send on it is refused: `TCP <tcp> is not a sender on list <id>`.

When `listId` is omitted, the server auto-detects the correct coordination list from the sender/receiver TCP. `RDACK` works without a list ID even when the TCP belongs to multiple lists, as long as there is only one unacknowledged release across all lists. A position answers for its own TCP's lists and those of every TCP consolidated under it.

Example flow using `AS` to role-play both sides:
```
AAL123 AS 1T RD PFAT        — Tower (1T) sends release on list PFAT
AAL123 AS 1F RDACK PFAT     — Approach (1F) acknowledges the release
```

Release lifecycle:
- **Unsent** — created via `RDH`, not yet sent to the receiver
- **Unacknowledged** — sent to receiver, awaiting acknowledgment
- **Acknowledged** — receiver has accepted; expires after 5 minutes (warning at 3 minutes)
- **Recalled** — sender recalled the release; removed after 10 seconds
- Coordination items are automatically removed when STARS acquires the aircraft (a `TRACK`, an autotrack, a flight-plan creator's autotrack); a departure acquired below the display floor keeps its item until it climbs above the floor
- `RD` on an item recalled within the last 10 seconds sends that same item again rather than adding a second one

### Consolidation

Consolidation commands manage STARS position consolidation, allowing one controller position to absorb responsibility for another position's airspace.

| Command | Effect |
|---------|--------|
| `CONS 1T 1F` | Consolidate positions 1T and 1F (1T absorbs 1F's airspace) |
| `CONS+ 1T 1F` | Full consolidation — includes all display settings and map groups |
| `DECON 1F` | Deconsolidate position 1F (restore it as an independent position) |

These are global commands — no aircraft selection is needed. TCP codes follow the same format as track operations (e.g., "2B" = subset 2, sector B).

### Delayed Aircraft Commands

These commands target aircraft in the delayed spawn queue (shown with "Delayed" status):

| Command | Effect |
|---------|--------|
| `SPAWN` | Spawn the selected aircraft immediately |
| `DELAY <n>` | Set spawn delay to N seconds from now (accepts M:SS, e.g., `DELAY 2:00`) |

### Hold for Release (HFR / REL)

Models the real-world departure-release coordination a TRACON provides to satellite towered
airports: an IFR departure may not take off until released. These are global commands — the airport
or callsign rides in the argument, no aircraft selection is needed.

| Command | Effect |
|---------|--------|
| `HFR <airport>` | Arm hold-for-release for an airport. Its **IFR** departures are then held until released — an airborne start doesn't appear until released; a start on the runway spawns on time **held** at its runway's lineup hold-short bar ("Holding short (held)"), or lined up where there is no bar ("Lined up (held)"), one at a time per airport; those at parking/taxiway taxi out and **hold short** of the runway (they never take the runway while held). VFR departures are unaffected. |
| `HFROFF <airport>` | Disarm the airport. Held departures there and queued spawns already due are released, keeping their spacing: the departures the hold delayed move later by the hold's length, at least 2 minutes apart, none before the `HFROFF`. A queued spawn not yet due is held again by a later `HFR`. |
| `HFROFF <airport> <minutes>` | As `HFROFF`, but releases one departure every `<minutes>` (1-30) until back on schedule (e.g. `HFROFF SJC 2`). |
| `REL <airport>` (alias `CTOA <airport>`) | Release the **next pending** departure at that field (earliest-scheduled first). |
| `REL <callsign>` | Release a specific held departure. |
| `REL <airport> <minutes>` | Release the field's **whole** held queue, auto-spaced by the given interval in minutes (e.g. `REL SJC 2` = one every two minutes). |

Released departures don't pop airborne instantly — a held runway/airborne departure appears after a 20–60 s delay; in solo training a held ground departure is auto-cleared for takeoff once it's holding short (after a short readback delay) and departs normally. In an RPO room a released departure is only released (the hold is lifted) and waits for the RPO's `CTO` or its timed preset.

In any room, a timed `CTO`, `CTOPP` or `LUAW` preset that comes due while the departure is held waits, and fires on the tick after `REL` or `HFROFF`. A takeoff or line-up clearance queued in a chain (e.g. `TAXIAUTO 28R; CTO`) or behind a trigger waits for the release the same way.

The **Hold for release** section of the Rundowns window (View › Bars › Rundowns…) shows the live rundown of what's held at each armed field with click-to-release buttons; a held departure also gets a one-click **Release (HFR)** icon, the first in the icon strip of its right-click menu (radar / ground / list).

In solo training with a radar (approach or center) student, an IFR departure that starts lined up at an untowered field asks for its release ("ready for departure, request release") without any `HFR`: it shows in the Rundowns window as "Lined up (held)", and `REL <callsign>`, `REL <airport>` or `HFROFF` (at an armed field) answers the request and auto-clears it for takeoff after the same short delay.

### Active Runways (ARWY)

Sets the room's active runways at an airport: the runway ends in use, each for departures, arrivals or both. A global command like `HFR`: the airport rides in the argument, no aircraft selection is needed, and it needs a loaded scenario. It is recorded and replays with the recording. The room keeps the last list set (or cleared) as its answer for the scenario, and a restart or a reload of the same scenario starts on it; a rewind starts on the list the session began with.

| Command | Effect |
|---------|--------|
| `ARWY <airport> <runway>…` | Replace the airport's active runways with the listed ends (`ARWY OAK 28L 28R`). Separate them with spaces or commas (`ARWY OAK 28L,28R`). The list replaces the old one whole; other airports are untouched. |
| `ARWY <runway>…` | The same for the scenario's primary airport (`ARWY 28L 28R`). |
| `ARWY <airport>` | Show the airport's active runways without changing them. |
| `ARWY <airport> NONE` | Clear the airport's list; the room has no active runways there until set again. `ARWY NONE` clears the primary airport's. |

The list also decides which end of a runway pilots name: a runway with an active end is named by that end (the nearer when both ends are listed), so with `ARWY OAK 10L 10R` a pilot reports runway one zero right, not two eight left.

The terminal text follows the same rule: with `ARWY OAK 10R`, a hold at that runway reads "Holding Short 10R" and the refusals, warnings and the CROSS menu item name 10R (`Cross runway 10R`); with no `ARWY` they name both ends or the nearest. A runway the aircraft landed on or departs from keeps its assigned end, and an end you type (`CROSS 19R`) is read back as typed.

The session's auto-cross mode clears every crossing it covers (**All**: every runway; **Inactive runways only**: every inactive one), so the controller never has to give `CROSS` for one, except after an `HS` of that runway.

Turning the mode on also sends an aircraft already holding at a covered crossing bar across. A bar where a route with no destination ends is no crossing and still holds, as does the parallel runway an arrival has pulled up to on its own after landing, until a `TAXI` or `CROSS`.

A `FOLLOWG` follower crosses every runway the mode covers too, rolling or held at the bar, with or without a taxi route of its own. It stops only at a runway you gave it an `HS` of, at its own departure runway, or to wait for its leader. A `FOLLOWG` given at a covered bar is its taxi clearance, so it crosses there, also at the bar an arrival pulled up to.

When the mode is turned off, or `ARWY` makes the runway active under **Inactive runways only**, a follower whose nose is not yet past the hold line stops at the bar; one past it goes on across.

Under the session's auto-cross mode **Inactive runways only**, the list also decides which crossings are pre-cleared: a crossing of a runway outside it needs no `CROSS`, and an `ARWY` re-checks the routes already assigned (with no list set, every runway counts as inactive). That mode is a training convenience; in real operations every runway crossing needs an explicit crossing clearance (FAA 7110.65 3-7-2.c).

A runway token is a bare end (`30`, used for both departures and arrivals), or one prefixed `D` for departures only (`D28L`) or `A` for arrivals only (`A28R`). The airport is its FAA id; the ICAO form (`KOAK`) is accepted too. Tokens are case-insensitive.

The reply names the airport and lists its ends upper-cased in the order given, designators zero-padded: `Active runways at SFO: D01R A28R 28L`, or `No active runways at OAK` for an empty list.

A refusal leaves the list as it was. An end the airport does not have is refused (`Unknown runway 01 at OAK`), as is a token that is not a runway (`Not a runway: 99`), an end listed twice, `NONE` beside other runways, an airport the navigation data does not know (`Unknown airport XYZQ`), and an omitted airport when the scenario has no primary airport (`No primary airport; name one: ARWY {airport} {runways}`). `ARWY` cannot be chained with other commands.

A scenario can run `ARWY` as a global trigger. At time 0 it only seeds the room's starting runways; at a later offset it changes the list when the clock reaches it and prints `[Trigger] …` in the terminal, or a `Warning` line when `ARWY` refuses the list. A restart starts on the starting runways plus any typed `ARWY`, not on what a trigger set, and the trigger fires again at its time.

The first token is taken as the airport when it does not read as a runway token (an optional `D`/`A`, one or two digits, an optional `L`/`C`/`R`) and is not `NONE`. A first token that has that shape is still the airport only when its number is above 36 (so it cannot be a runway, as in `A39`, `D41` or `D86`), the navigation data knows it as an airport, and only runway tokens or `NONE` follow: `ARWY D86 13 31` and `ARWY D86 D13` set runways at D86. A possible runway stays a runway even where an airport has that id: `ARWY 01L 01R 28L 28R` and `ARWY A30 D12` set the primary airport's runways. A lone `ARWY D86` still reads `D86` as a runway (departures, runway 86) at the primary airport, so the show form of such an airport is not available.

### Call for Release (CFR)

Models the Call-for-Release coordination a tower performs with the overlying TRACON/Center for a
departure that needs an approved release time. The instructor grants the release and YAAT tracks the
FAA compliance window, alerting if the departure gets airborne outside it. **Alert-only** — it never
blocks a takeoff and never changes aircraft behavior. Aircraft-scoped (select the departure first),
unlike the airport-scoped `HFR`/`REL`.

| Command | Effect |
|---------|--------|
| `CFR <HHMM>` | Release the selected on-ground departure with a window of **2 min before to 1 min after** the assigned Zulu time (FAA 7110.65 §4-3-4.e.5). E.g. `CFR 1830` → window 1828–1831Z. |
| `CFR` (no time) | **Immediate release** — the same −2/+1 window, assigned 2 min out so it **opens right now** (e.g. window 1800–1803Z). |
| `CFR OFF` (or `CANCEL`) | Clear the release window on the selected departure. |
| `CFR CHECK` (or `STATUS`) | Print the current window status to the terminal (opens-in / closes-in / expired), without changing it. |

The window is tracked against **real wall-clock UTC** and is purely an instructor aid, so it is
deliberately unaffected by pause / rewind / fast-forward (its alerts may be inconsistent while
scrubbing a replay). YAAT raises an instructor warning — an amber terminal line, plus a speech bubble
on the aircraft when warning bubbles are enabled — when the departure **departs after** the window
expires (late), **departs before** the window opens (early), or is **still holding for release** when
the window expires. Rejected if the aircraft is already airborne (nothing to release).

While a window is active, the **aircraft list** "Info" column shows a live amber `CFR M:SS` countdown badge for that departure (turning red `CFR EXP` past the window); while it is on the ground, the aircraft's right-click menu (radar / ground / list) also shows a **Check release window** icon in its icon strip that runs `CFR CHECK`.

### Timer (TIMER / TMR)

A countdown reminder. When it expires it posts a green SAY-style line to the terminal — the free-text
message, or **`timer expired`** when none is given. Timers count in **sim time** (they pause when the
sim is paused and scale with sim rate).

| Command | Effect |
|---------|--------|
| `TIMER <mm:ss\|seconds> [text]` | Set a **global** reminder (no aircraft selected). On expiry the terminal shows `TIMER → text` (or `TIMER → timer expired`). |
| `<callsign> TIMER <mm:ss\|seconds> [text]` | Set a timer **attributed to an aircraft** — on expiry the SAY is shown as `<callsign> → text`, like a normal SAY from that aircraft. |
| `TIMER CANCEL <id>` | Cancel a specific timer by its id (shown in the timers panel). |
| `TIMER CANCEL ALL` | Cancel every running timer. |

Duration accepts `mm:ss` (`5:00`, `1:30`) or bare seconds (`90`). The message is free text, may
contain commas and keeps the case typed. The **timers panel** on the command bar shows each running timer's live countdown
(`mm:ss`), its label, and a one-click cancel (`✕`); the panel button's caption is the soonest timer's
remaining time. `TMR` is an alias for `TIMER`.

### Bookmarks (BM)

Marks a moment on the session timeline — a go-around, a conflict, a teaching point — so you can scrub
back to it later. Bookmarks are shared room state: every RPO sees the same set, tagged with the
initials of whoever placed each one, and they are saved into recordings. `BOOKMARK` is an alias for
`BM`. All forms are global — no aircraft selection needed.

| Command | Effect |
|---------|--------|
| `BM` | Add an unnamed bookmark at the current position (the same thing **Ctrl+B** does). |
| `BM <name>` | Add a bookmark named `<name>` — the rest of the line is free text, may contain commas and keeps the case typed. |
| `BM ADD <name>` | Same, but forces `<name>` to be taken literally even if it starts with a sub-verb. |
| `BM LIST` | Print every bookmark (id, time, name, creator) to **your** terminal only. |
| `BM REN <id> <name>` | Rename a bookmark. Omit `<name>` to clear it back to unnamed. |
| `BM DEL <id>` | Delete one bookmark. |
| `BM DEL ALL` | Delete every bookmark. |
| `BM GO <id>` | Seek the timeline to that bookmark. |
| `BM NEXT` / `BM PREV` | Seek to the next / previous bookmark. |

Ids are server-minted and stable (`bm-3`). Type them bare (`BM DEL 3`) or in full (`BM DEL bm-3`);
both work. They are shown in the **Bookmarks ▾** list and by `BM LIST`.

`ADD`, `LIST`, `REN`/`RENAME`, `DEL`/`DELETE`, `GO`/`GOTO`, `NEXT` and `PREV` are reserved as the
first word, so `BM LIST` lists rather than creating a bookmark called "LIST". Use `BM ADD LIST` when
you really want that name.

`BM LIST`, `BM GO`, `BM NEXT` and `BM PREV` act on your own client — the listing goes to your
terminal only, and seeking moves your timeline. Adds, renames and deletes are shared with the room.

**`FLAG <note>`** adds a shared bookmark at the current second, named by the note. Prefix a callsign to say which aircraft it is about: `SWA12 FLAG took the long way` shows as `SWA12: took the long way` in the **Bookmarks ▾** list, the timeline tooltip and `BM LIST`. `FLAG ramp is gridlocked` names no aircraft, even with one selected. On a local server running AI controllers, a flag about an aircraft also keeps the AI's last reason for it, shown in the timeline tooltip.

The rest of the line is the note, commas and semicolons included, with or without a callsign, and keeps the case typed. Any room member may flag any aircraft, whoever controls it. `FLAG` works in every room and is never part of the recorded actions; a bare `FLAG` is refused.

### Add Aircraft (ADD)

Spawn an aircraft on demand without a scenario file. Requires an active scenario.

**Syntax variants:**

| Variant | Syntax | Example |
|---------|--------|---------|
| Airborne | `ADD {rules} {weight} {engine} -{bearing} {dist} {alt}` | `ADD IFR H J -270 15 10000` |
| At fix or FRD | `ADD {rules} {weight} {engine} @{fix_or_FRD} {alt}` | `ADD IFR L J @SUNOL 8000` · `ADD V S P @AAAME093002 035` |
| Lined up on runway | `ADD {rules} {weight} {engine} {runway}` | `ADD VFR S P 28R` |
| Departure on runway | `ADD {rules} {weight} {engine} {runway} {route}` | `ADD IFR S P 28R NIMI6.OAK.SAU` |
| On final | `ADD {rules} {weight} {engine} {runway} {dist}` | `ADD IFR L J 28R 8` |
| At parking/helipad | `ADD {rules} {weight} {engine} @{spot}` | `ADD VFR S H @H1` |
| Arrival on STAR | `ADD {rules} {weight} {engine} {wpt}.{star}[.{rwy}] [alt] [SP{spd}] [LVL] [airport]` | `ADD IFR H J TBARR.TBARR4.34R 230` |

**Parameters:**

| Parameter | Values |
|-----------|--------|
| Rules | `I`/`IFR` (instrument) or `V`/`VFR` (visual) |
| Weight | `S` (small/GA), `S+` (smallplus — regional/commuter), `L` (large/narrow-body), `H` (heavy) |
| Engine | `P` (piston), `T` (turboprop), `J` (jet), `H` (helicopter) |

**Position arguments:**
- **Airborne**: `-{bearing}` is degrees from the primary airport, `{dist}` is distance in NM, `{alt}` is the altitude (see below). Aircraft spawns heading toward the airport.
- **At fix or FRD**: `@{fix_or_FRD}` is a fix name or a fix/radial/distance string, `{alt}` is the altitude (required — see below). Aircraft spawns at the position heading toward the primary airport. Right-click anywhere on the Radar and **Copy FRD**, then paste it after `@` to spawn at that exact point (e.g. `ADD V S P @AAAME093002 035`).
- **Lined up**: `{runway}` is the runway designator (e.g., `28R`). Aircraft spawns on the runway threshold, ready for takeoff clearance. An IFR lined-up spawn files the primary airport as its departure, so it gets a departure strip and, where the facility has TDLS, a queued PDC like a scenario departure; the airborne, fix and parking forms file no departure airport.
- **Departure on runway**: `{runway}` plus a dot-joined `{route}` (e.g., `NIMI6.OAK.SAU`, converted to the filed route `NIMI6 OAK SAU`). Spawns lined up on the runway with the route filed and the departure airport set, so a subsequent `CTO` flies the filed SID. IFR only — the route is ignored for VFR. A numeric token after the runway is the on-final distance, not a route.
- **On final**: `{runway}` plus `{dist}` in NM. Aircraft spawns on final approach at that distance from the runway.
- **At parking/helipad**: `@{spot}` is a parking or helipad name (e.g., `@H1`, `@B12`). Aircraft spawns at ground level with no departure or destination filed (so no departure strip or PDC is printed for it — amend the flight plan first if you want one). Useful for helicopters and ground operations — use the `H` engine token (`ADD VFR S H @H1`) to spawn a helicopter. At an airport with no ground map this variant is refused with `<airport> has no ground map: only a runway spawn ready for departure is allowed`; the lined-up and departure-on-runway variants still work there.
**Altitude argument (`{alt}`):** the same reading as every other altitude in YAAT ([Altitude Arguments](#altitude-arguments)). One to three digits are hundreds of feet (`035` = 3500 ft, `005` = 500 ft, `230` = FL230); four or more digits are feet (`3500` = 3500 ft, `0500` = 500 ft). `{airport}+{hundreds}` is AGL above field elevation (`KOAK+010` = 1000 ft AGL). Zero and negative values are rejected.

- **Arrival on STAR**: a dotted `{waypoint}.{star}[.{runway}]` token (e.g. `TBARR.TBARR4.34R`) spawns an IFR aircraft already established on the arrival at the named waypoint, heading down the route. By default it **descends via** the STAR's published crossing restrictions from its current altitude; add `LVL` to hold the altitude until you issue `DVIA`. A `LVL` spawn still flies the STAR's published speeds, since a STAR clearance authorizes them without "descend via", but not its altitudes; `DVIA` then adds the published crossing altitudes.

  Optional trailing tokens, any order: a bare number = current altitude in hundreds (e.g. `230` = FL230; omit to auto-compute a realistic establishment altitude from the STAR profile); `SP{kts}` = speed override (e.g. `SP250`); `{airport}` = ICAO/FAA destination for multi-airport STARs (defaults to the primary scenario airport).

  Runway transition is optional — omit it (`TBARR.TBARR4`) to fly the common legs and resolve the runway portion later. IFR only. *Note:* descending-via at spawn is a trainer convenience — by the book (7110.65 §4-5-7 / AIM §5-4-1) an aircraft on a STAR holds its altitude until ATC issues "descend via", so use `LVL` when you want to issue the descent yourself.

**Optional trailing tokens:**
- Explicit aircraft type: `ADD IFR H J -090 20 15000 B77L`. With no `*airline`, an IFR spawn gets an airline that operates the type (the airport's own airlines first, weighted by arrivals, then any airline known to fly it), and the type is never changed; a type no airline is known to fly (general aviation, business jets, military) gets an N-number
- Explicit airline prefix: `ADD IFR L J -180 10 5000 *SWA`

**Valid weight/engine combinations:**

| | Piston (P) | Turboprop (T) | Jet (J) |
|---|---|---|---|
| Small (S) | C172, C182, P28A, SR22 | C208, PC12, BE20 | — |
| SmallPlus (S+) | — | AT72, DH8C, SF34, B190, B350 | C560, C56X, C680, LJ60, LJ45 |
| Large (L) | — | — | B737, B738, B739, A319, A320, A321, CRJ7, E170, E75L, E145, E135 |
| Heavy (H) | — | — | B763, B764, B772, B788, B744, A332, A333 |

Tiers track RECAT CWT category: Small = CWT I (light GA), SmallPlus = CWT H (upper-small business jets and commuter turboprops), Large = mainline narrow-body plus regional jets (CWT F/G), Heavy = wide-body. The SmallPlus turboprop pool keeps the CWT G commuter turboprops because their approach speeds stay short-field appropriate.

**Helicopters (H):** the `H` engine token spawns a helicopter. With no explicit type it auto-selects a light civil helicopter (R22, R44, B06). The weight token is cosmetic for helicopters — any weight resolves to the same light pool.

Name any other helicopter explicitly to override it (e.g. `ADD V S H @H1 H60`, `ADD V S H @H1 EC35`); the type drives the Helicopter category automatically. Helicopters spawned at a helipad/parking sit on the spot until you clear them (`CTOPP` for a present-position vertical departure, `ATXI` to air-taxi). See [Helicopter Commands](#helicopter-commands).

IFR aircraft get a random airline callsign (e.g., UAL1234); an explicit `*airline` always wins. VFR aircraft — and helicopters, which no scheduled airline operates — get an N-number (e.g., N1234A).

**Beacon codes.** An IFR spawn squawks a discrete code picked at random from the code banks of the student's facility, or of the first facility above it that has any: a center's `Internal` or `External` banks by destination, a TRACON's IFR banks, or in order from `0001` when there are none.

It is the same allocator that assigns a code when you file a flight plan, so it never duplicates a live aircraft's code and never lands on a reserved one. A VFR spawn is a cold call: no assigned code, squawking `1200` until you file a flight plan for it. See [Automatic beacon-code assignment](#squawk--transponder).

### Global Commands

These commands don't require an aircraft selection:

| Command | Effect |
|---------|--------|
| `PAUSE` / `P` | Pause the simulation |
| `UNPAUSE` / `U` / `UN` / `UNP` / `UP` | Resume the simulation |
| `SIMRATE <n>` | Set simulation speed (1, 2, 4, 8, 16) |
| `ADD ...` | Spawn an aircraft (see above) |
| `SQALL` | Reset all aircraft to their assigned squawk codes |
| `SNALL` | Set all aircraft transponders to mode C (normal) |
| `SSALL` | Set all aircraft transponders to standby |
| `ACCEPTALL` | Accept all pending inbound handoffs |
| `HOALL 3Y` | Handoff all your aircraft to TCP 3Y |
| `RDAUTO <listId> [ON|OFF]` | Toggle or set auto-acknowledge for a coordination list |
| `RDDEL [listId]` | Delete an existing coordination release |
| `RDPOS [listId] <line>` | Move a coordination release to a line |
| `RDTXT [/listId] <text>` | Set a held release's message text |
| `CONS` / `CONS+` / `DECON` | Consolidation commands (see [Consolidation](#consolidation)) |
| `TAXIALL 30` | Taxi every parked aircraft to runway 30, each auto-routed |
| `HFR <airport>` / `HFROFF <airport>` / `REL <airport>` | Arm, disarm and release hold-for-release (see [Hold for Release](#hold-for-release-hfr--rel)); a malformed one answers its usage error, e.g. `HFR requires an airport` or `HFROFF syntax: HFROFF {airport} [minutes 1-30]` |
| `ARWY [airport] <runways>` | Set or show the room's active runways (see [Active Runways](#active-runways-arwy)) |
| `ASDXALERTS` | Clear alert inhibits across all aircraft in the room |
| `GHOST <callsign> ...` | Create a ghost track; the callsign rides in the argument |

A scenario preset runs `DA`, `FP`, `VP`, `REMARKS`, `SQALL`, `SNALL` and `SSALL` as a typed line does, at once, behind `WAIT` / `WAITD` or in a chain. A preset `DA`, `FP` or `VP` reprints the aircraft's departure strip a moment later, on the next strip step. `PAUSE`, `UNPAUSE`, `SIMRATE`, `SPAWN` and a bare `AS` cannot run from a preset: each refuses with `{command} cannot run from a preset`, and a preset block holding one refuses whole.

### Live Traffic (ASSUME)

`ASSUME` takes control of a **live-traffic shadow** — a real aircraft mirrored from an external surveillance feed. Until it is
assumed, a shadow shows `LIVE` (or `LIVE CST` while its track is coasting); track, handoff and coordination commands work on it
as on any target.

**You rarely have to type it.** Any control command issued to an airborne shadow — a heading, an altitude, a squawk, a
chain of them — assumes the aircraft first and then applies, and the response says so:
`UAL123 assumed — Fly heading 070`. Four things still answer with
`ASSUME <callsign> first — live traffic is not controllable`, and typing `ASSUME` is what gets you past each: the read-only
`SAY*` / `SAYEXIT` queries (a question about an aircraft must not take control of it); a shadow **on the ground** (a surface
track carries too little to seed a taxi state, so the hand-off stays your explicit decision); and a command issued by a
scenario preset or an AI controller rather than by you; and a line of nothing but `WAIT` / `WAITD` and `SQALL` / `SNALL` / `SSALL`, which instructs no aircraft. (A flight-plan edit is refused too — it is never dispatched to the
aircraft — and `ASSUME`/`UNASSUME` cannot be chained: `ASSUME; H 180` is refused whole.)

`UNASSUME` is the way back: the aircraft leaves the simulation and is released to the feed, so the shadow re-appears at the
next feed update — **if the feed still tracks it**. It is a removal, not a swap: if the real flight has landed or left your
airspace since you took it, the aircraft is simply gone. Unlike `DEL` — which hides a shadow until live traffic is toggled
off and on — `UNASSUME` suppresses nothing. It refuses on an aircraft that is still live traffic
(`<callsign> is live traffic already`) or that never came from the feed (`<callsign> was not assumed from live traffic`).
Anything the simulation did to the aircraft while you had it — phases, clearances, the queue — is discarded with it.

The hand-off is never refused, typed or automatic. It converts the aircraft in place (same callsign, squawk, strips and track
ownership) and seeds a controllable state for whatever it is doing, in this order:

- **Clearances from the feed win**: an interim or assigned altitude, cleared heading, or cleared speed carried by the feed
  seeds the targets before anything is inferred.
- **Level** (last samples within 200 ft and ≤ 400 fpm): holds its altitude to the nearest 100 ft — no hemispheric snap. **Climbing**: keeps the observed rate to the assigned/filed altitude.

  A **climbing departure near its departure airport on a SID with published crossing restrictions** is assumed under a climb via. A feed interim altitude makes it "climb via, except maintain" that altitude, the published restrictions still capping the climb. A feed altitude other than the filed cruise is kept as a plain maintain, the published altitudes out of force. A departure observed level gets no climb via and keeps its altitude.
- **Descending**: keeps the rate to the assigned altitude, the next STAR restriction, or a floor near the destination (MVA / field + 2 000 ft); with none of those it levels off and tells you to assign an altitude.
- **In a hold** (a `HOLD` in the clearance or route, or a racetrack signature): heading and altitude are held; reissue the
  hold or a rejoin.
- **Established on a final** inside the approach gate: the coded approach is installed — no landing clearance is implied,
  so `CLAND` it (or it goes around like any arrival). Aligned in VMC but not established: a visual approach. Aligned but
  outside the gate: heading hold, with a note that it is on vectors to that runway's final.
- **On its filed route**: rejoins at the next fix ahead within a cone of its track (skipping at most one fix behind or abeam; vectors when none qualifies), then the remainder of the route; STAR
  restrictions come along near the destination.
- **Initial climb**: cleared heading, else runway heading. **No route ahead**: heading hold ("assumed on vectors").
- **VFR** (VFR plan or 1200 with no plan): maintains VFR — level at its altitude, or climbing/descending to the next VFR
  cruising altitude — no route.
- **Rolling takeoff**: keeps rolling; **landing** below 50 ft: lands (clearance implied); **rollout**: exits the runway;
  **on the surface**: a taxiable aircraft — `TAXI`, `HS`, `PARK` work as for any ground aircraft.
- 7700/7600 squawks are kept and noted. A coasting track is assumed from its dead-reckoned position, with a note.

The pilot says nothing at assume — the real crew has been on frequency all along. The terminal shows what was seeded
(e.g. `UAL123 assumed — direct SAC then the filed route, descending to 6000`) and any caveats as warnings.

### Auto-Delete on Hold-Short

For busy tower / local scenarios with a steady arrival flow, landing aircraft pile up at the post-runway hold-short and have to be manually deleted by the controller before they clog the scope. `ONHS DEL` queues a per-aircraft auto-delete that fires the moment the aircraft transitions into the `HoldingAfterExit` phase (i.e., it has rolled out, taken the runway exit, and stopped at the next intersecting taxiway).

| Command | Effect |
|---------|--------|
| `ONHS DEL` | Queue auto-delete for this aircraft. Fires when it reaches the hold-short after landing. Bypasses `AutoDeleteExempt` (controller explicitly asked). |
| `CROSS 19R; DEL` | Queue auto-delete behind a runway crossing — fires once the aircraft is clear of the far side. For arrivals that must cross a parallel before they can leave the scope (see [Ground Operations](#ground-operations)). |
| `NODEL` | Cancel **any** queued delete — however it was armed — and re-arm `AutoDeleteExempt` so scenario-level auto-delete also leaves the aircraft alone. Also keeps a departure from the session's *delete departures beyond (nm)* setting. |

`ONHS DEL` can be issued any time during the approach or rollout (typically during the landing rollout once an exit has been chosen). The runway counts as clear once the tail passes the exit's hold bar, even while still moving, and the pilot calls "clear of runway" only once stopped, a few seconds into `HoldingAfterExit`; the delete fires on entering that phase, so it normally removes the aircraft before the call is made.

`DEL` can be chained behind any condition or command this way — `ONHS DEL`, `CROSS 19R; DEL`, `AT FIXIE DEL` — and every form behaves the same: the delete sits in the queue, shows the marker, and is cancellable by `NODEL` until it fires.

The radar / Tower Cab datablock shows a trailing `*` on the callsign while a delete is armed, so you can see at a glance which aircraft are pre-marked. The `*` clears either when `NODEL` cancels the request or when the auto-delete itself removes the aircraft a moment later.

`NODEL` as a bare verb is distinct from the `NODEL` *modifier* on `CLAND` / `LAND` / `TAXI` / `EL` / `ER` / `EXIT`. The modifier sets `AutoDeleteExempt` at the time those commands are issued; the bare verb does the same plus strips every queued delete block.

Both forms also mark the aircraft as kept by the controller, which is the only thing that exempts it from the session's departure auto-delete distance (Settings › Scenario defaults › *Auto-delete departures beyond (nm)*, or *Delete departures beyond (nm)* in the Session settings panel).

That setting removes an airborne departure from the primary airport once it is farther than the set distance, tracked or not and whatever the arrival auto-delete mode. A plain `AutoDeleteExempt` does not protect it, because spawn sets that flag on every aircraft that starts on the ground.

### Force Override Commands

When you need to immediately correct an aircraft's state (rather than waiting for flight physics to gradually adjust):

| Command | Effect |
|---------|--------|
| `FHN 270` | Force heading: immediately set heading to 270° |
| `CMN 50` / `DMN 50` | Force altitude: immediately set altitude to 5,000 ft. On a SID's coded legs the aircraft holds the forced altitude and stays on the SID. |
| `SPDN 250` | Force speed: immediately set IAS to 250 knots (aliases: `SLN`, `SPEEDN`) |
| `SPDN RFAS` / `SPDN FAS` | Force final approach speed: immediately set IAS to the type's final approach speed (also via `SLN` and `SPEEDN`); the reply is `Force final approach speed (NNN kts)` |
| `TRATE 3` | Set turn rate: override default turn rate to 3°/sec (range 0.5–45; omit argument to clear) |

These commands set the aircraft's state immediately — no gradual transition. (The separate `** ` assignment-override prefix, as in `** UAL1 FH 270`, must start the line and be followed by a space; command autocomplete, argument suggestions and signature help work after it, and accepting a suggestion keeps the prefix.) Useful for RPO corrections when an aircraft is in the wrong state. With the pilot-reaction delay on, `FHN`, `CMN`/`DMN` and `SPDN` cut the overlapping part of an older command still in its delay, so it no longer undoes them; a plain `FH`, `CM` or `SPD` does the same at its own turn, and drops a lateral block whole. `TRATE` overrides the category-based turn rate for fine control over vectoring behavior.

Note: a force speed (`SPDN`, `SPDN RFAS`) never cancels an approach clearance, on any leg, inside 5nm final or in a procedure turn or hold included. A force altitude (`CMN`/`DMN`) follows the altitude rule under [Approach Control Commands](#approach-control-commands).

Note: `SPDN` and `SPDN RFAS` also lift every speed cap on the aircraft: the type's Vmo/Mmo and 14 CFR 91.117, the 200-knot Class B shelf included, so the aircraft flies the speed whatever it is.

The lift ends at the aircraft's next controller speed act: `SPD`, `SPEEDF`, `MACH`, `RFAS`, `DSR`, `RNS`, `RPS`, `DVIA`, `CVIA`, an approach clearance (the relaxed lateral-intercept `CAPP` included), a `CFIX` or constrained `DCTF` with a speed, or `WARP`. A refused speed, an altitude-only `CFIX`, `CM`/`DM`, a phase change and landing leave it in place. `SPEEDF` lifts nothing: it is refused past the limits like `SPD`.

Note: `SPDN` teleports IAS instantly. To assign a speed that overrides the 5nm-final restriction but still converges *gradually* via physics (the realistic controller instruction), use `SPEEDF` instead (see the Speed commands above).

### Warp Commands

Teleport an aircraft to a specific position:

| Command | Effect |
|---------|--------|
| `WARP OAK005002 020 050 120` | Warp to OAK 005°/2nm, heading 020, altitude 5,000 ft, speed 120 kts |
| `WARP SJC 180 100 250` | Warp to SJC fix, heading 180, altitude 10,000 ft, speed 250 kts |
| `WARP SJC` | Teleport to SJC keeping current heading, altitude, and speed |
| `WARP SJC 270` | Teleport to SJC and turn to 270; altitude/speed unchanged |
| `WARP SJC 5000` | Teleport to SJC and set altitude 5,000 ft; heading/speed unchanged |
| `WARP SJC 5000 220` | Teleport to SJC, altitude 5,000 ft, speed 220 kts; heading unchanged |
| `WARPG C B` | Warp to the intersection of taxiways C and B (ground aircraft only) |
| `WARPG #42` | Warp to node ID 42 (ground aircraft only; use Ctrl+D debug overlay to find IDs) |
| `WARPG @B12` | Warp to parking B12 (ground aircraft only) |
| `WARPG $9` | Warp to taxi spot 9 (ground aircraft only) |

**WARP** accepts a fix name or [FRD](#fix-radial-distance-frd) as the position, and also a bare airport id (`WARP PAO`, `WARP PAO090005`). A warp ends any Mach hold and `SMAX`. The trailing heading, altitude, and speed are optional — when omitted, the aircraft keeps its current value for that parameter (the radar context menu's Warp… flyout works the same way: a blank Heading, Altitude or Speed keeps the present value, and it takes the altitude as hundreds, feet or FL, sending hundreds).

Trailing tokens are matched left-to-right against `heading → altitude → speed`. A token fills `heading` only if it is an integer in 1–360; otherwise it skips heading and is tried against altitude (`AltitudeResolver`: shorthand hundreds, full feet, or AGL form), then speed.

So `WARP SJC 5000` sets altitude 5,000 ft (the value can't be a heading), and `WARP SJC 270` sets heading 270 (any value 1–360 is taken as a heading first). To set altitude alone in heading-overlap range, use full feet (e.g., `WARP SJC 5000`) rather than shorthand (`50`).

**WARPG** accepts two taxiway names (finds their intersection), a node reference (`#nodeId`), a parking (`@parking`), or a taxi spot (`$spot`) — matching the `@`/`$` prefixes used by `TAXI`/`PUSH`. Use the ground view debug overlay (Ctrl+D) to find node IDs. A warp that drops a stored takeoff, line-up or landing clearance names it (`(dropped: takeoff clearance for 30)`), as `PUSH`, `PUSHM` and `PUSHP` do.

A warp onto a **gate or helipad** parks the aircraft at that stand: it comes to rest on the stand's nose-in heading, the aircraft list names the stand, and `PUSH` is accepted straight away — the same state a scenario spawn or a taxi-in produces. `LUAW` and `CTO` are refused there, as at any stand. Every other target — a taxi spot, a taxiway intersection, a node on the pavement — leaves the aircraft holding in position with no stand, so a warp off a gate also clears the stand it was on.

### Say Commands

Make an aircraft broadcast information. Output uses spoken pilot phraseology per AIM 4-2-8/9/10/11 (digit-by-digit numbers, "thousand"/"hundred"/"flight level" altitudes, three-digit headings, "Mach point X").

| Command | Effect |
|---------|--------|
| `SAY text` | Aircraft broadcasts the text, sent in capitals (alias: `SAYF`) |
| `SSPD` | Aircraft reports current speed (e.g. `two five zero knots`; includes Mach at/above FL240) |
| `SMACH` | Aircraft reports current Mach number (e.g. `Mach point seven eight`) |
| `SEAPP` | Aircraft reports expected approach (e.g. `Expecting the ILS 19L approach`) or `Negative, no approach assigned`; for an expected visual, `Expecting the visual approach runway 28R` |
| `SALT` (alias `VALT`) | Aircraft reports altitude: `Level five thousand`, `Leaving five thousand three hundred for eight thousand`, or the plain present altitude when it is inside a controller at-or-below band. In solo training the answer is a pilot readback queued on the frequency after the readbacks of the commands before it; "say altitude" itself is never read back. Spoken "verify (your) altitude" maps to `SALT` |
| `SHDG` | Aircraft reports heading (e.g. `Heading two seven zero, direct MENLO`) |
| `SPOS` | Aircraft reports position relative to a fix on its filed route, DCT queue, or departure/destination airport, with a parenthetical airport reference when the anchor is a fix (e.g. `one two miles east of WAITZ (three zero miles east of KOAK)`). Falls back to the nearest sizeable airport when off-route. |

**Combine with `AT` for deferred reports.** Wrap any SAY-class verb in an `AT <fix>` condition to make the aircraft transmit when overflying that fix:

```
AT WAITZ SALT
AT MENLO SHDG
AT KRHV SAY position report
```

Triggered SAY transmissions fire when the aircraft passes within 0.5 NM of the fix (same threshold as any other `AT FIX` condition). They appear in the terminal as a `Say`-typed entry tagged to the aircraft's callsign.

---

## Glossary

| Term | Definition |
|------|-----------|
| **ARTCC** | Air Route Traffic Control Center — a facility managing a region of airspace (e.g., ZOA = Oakland Center) |
| **CIFP** | Coded Instrument Flight Procedure — FAA database of instrument approaches, SIDs, and STARs |
| **CRC** | Consolidated Radar Client — the VATSIM radar client that students use |
| **ERAM** | En Route Automation Modernization — the FAA's center radar system |
| **FAF** | Final Approach Fix — the point where the final descent to the runway begins |
| **IAF** | Initial Approach Fix — the starting point of an instrument approach |
| **IFR** | Instrument Flight Rules — flight conducted under instrument procedures |
| **MAP** | Missed Approach Point / Missed Approach Procedure |
| **ODP** | Obstacle Departure Procedure — the FAA's takeoff obstacle clearance procedure for a runway, from the textual takeoff minimums; `CTO ODP{runway}` flies it |
| **RPO** | Remote Pilot Operator — a YAAT user who controls simulated aircraft |
| **SID** | Standard Instrument Departure — a published departure procedure |
| **STAR** | Standard Terminal Arrival Route — a published arrival procedure |
| **STARS** | Standard Terminal Automation Replacement System — the FAA's terminal radar system |
| **TCP** | Terminal Control Position — a sector identifier in STARS (e.g., "2B") |
| **VCOA** | Visual Climb Over the Airport — an obstacle departure option: climb in visual conditions over the airport to a published altitude, then proceed on course; `CTO VCOA{runway}` flies it |
| **VFR** | Visual Flight Rules — flight conducted visually without instrument procedures |

### Fix-Radial-Distance (FRD)

A compact format for specifying a point in space relative to a navigation fix: `{fix}{radial:3}{distance:3}`.

- `OAK005002` = 005° radial from OAK at 2 NM
- `SJC090015` = 090° radial from SJC at 15 NM
- `JFK270050` = 270° radial from JFK at 50 NM

The fix name must be 2+ characters, followed by exactly 3 digits for the radial and 3 digits for the distance. FRD works anywhere a fix name is accepted (DCT, AT conditions, WARP, etc.). The radial is magnetic (aligned with the fix's magnetic variation; `AT` conditions, `JRADO` and `JRADI` use the station's published variation where one is on record), matching real-world VOR-radial convention (7110.65 §4-4-3).

A typed command refuses a radial or distance off a navaid that cannot give it: the FRD, `JRADO`/`JRADI`, `AT` radial and the other fix slots take a VOR/DME, VORTAC or TACAN, while a plain VOR gives no distance, a standalone DME no radial, and an NDB neither (`JRADO` and `JRADI` do accept an NDB as a bearing). The reply names the navaid, for example `WVI is a DME and gives no radial` or `VCV is a VOR without DME and gives no distance`. Fixes that are not navaids (waypoints, airports, custom fixes) are unaffected, and scenario files keep resolving any anchor.
