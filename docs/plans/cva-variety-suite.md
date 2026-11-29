# YAAT-3143 consult: CVA from a variety of situations, judged on measurements

Consult only. Owner framing (binding): a CVA lets the pilot establish and get down to the runway at their discretion, by whatever lateral and vertical path it takes to get there safely. Every threshold below is a test assertion on a recorded trace; most are sim judgement calls, because the FAA publications in this repo say very little about how a visual approach is flown. Where a publication speaks, the exact text is quoted.

## 0. What the publications actually say (and who they bind)

| Source (local file) | Binds | Scope | Text |
|---|---|---|---|
| AIM 5-4-23.a | pilot (guidance) | IFR, in VMC | "authorizes a pilot to proceed visually and clear of clouds to the airport. The pilot must have either the airport or the preceding identified aircraft in sight." ... "pilots are encouraged to use other available navigational aids to assist in positive lateral and vertical alignment with the runway." |
| AIM 5-4-23.f | pilot | IFR | "A visual approach is not an IAP and therefore has no missed approach segment. If a go-around is necessary for any reason, aircraft operating at controlled airports will be issued an appropriate clearance or instruction by the tower" |
| AIM 5-4-23.g | pilot | IFR | "It is the pilot's responsibility to advise ATC as soon as possible if a visual approach is not desired." (basis for an "unable" at issue) |
| AIM 5-4-23.e | pilot | IFR | "When visually following a preceding aircraft, acceptance of the visual approach clearance constitutes acceptance of pilot responsibility for maintaining a safe approach interval and adequate wake turbulence separation." |
| 7110.65 7-4-1 | controller | IFR | "An aircraft unable to complete a landing from a visual approach must be handled as any go-around" |
| 7110.65 7-4-4.c.2(d) NOTE 1 / AIM 5-4-23.c NOTE | controller | IFR parallel ops | "The intent of the 30 degree intercept angle is to reduce the potential for overshoots of the extended centerline of the runway and preclude side-by-side operations with one or both aircraft in a 'belly-up' configuration during the turn." Binds the controller's heading, not the pilot's own join. |
| AIM 2-1-2.a.4 (VASI), 2-1-2.b (PAPI) | pilot | all | "Descent, using the VASI [PAPI], should not be initiated until the aircraft is visually aligned with the runway." PAPI obstruction clearance "within plus or minus 10 degrees of the extended runway centerline and to 3.4 NM from the runway threshold" (VASI: 4 NM). |
| AIM 2-1-2.a.2 | pilot | all | "normal glide path angles are three degrees, angles at some locations may be as high as 4.5 degrees" |
| AIM 4-3-3 FIG 4-3-2/4-3-3 key 3 | pilot (recommended practice) | pattern, any rules | "Complete turn to final at least 1/4 mile from the runway." |
| AIM 4-3-3 FIG 4-3-3 key 7 | pilot | parallel runways | "Do not overshoot final or continue on a track which will penetrate the final approach of the parallel runway." |
| AIM 4-3-3.a | pilot | pattern | props 1,000 ft AGL; "Large and turbine-powered aircraft enter the traffic pattern at an altitude of not less than 1,500 feet AGL" |
| AIM 4-3-3.b | pilot | pattern | "A pilot may vary the size of the traffic pattern depending on the aircraft's performance characteristics." |
| AIM 7-4-8.d.1/.d.2 (md items 4.1/4.2) | pilot, super/heavy/large jet | all | "make every attempt to fly on the established glidepath, not above it" ... "fly as closely as possible to ... the extended centerline of the runway" |
| AIM 7-4-8.e.1 (md item 5.1) | pilot, lighter aircraft behind strong-wake aircraft | **visual approaches only** | "Pilots of lighter aircraft should fly on or above the glidepath." 3-to-1: "3,000 feet at 10 miles ... 1,500 feet at 5 miles, 1,200 feet at 4 miles" |
| AIM 3-2-4 (Class C, "Aircraft Speed" item) = 14 CFR 91.117(c) | pilot, regulatory | all | "no person may operate an aircraft at or below 2,500 feet above the surface within 4 nautical miles of the primary airport of a Class C airspace area at an indicated airspeed of more than 200 knots" (KOAK and KFAT are both Class C) |
| P/CG TOUCHDOWN ZONE | definition | all | "The first 3,000 feet of the runway beginning at the threshold." |
| AIM 5-4-16 (SOIA text) | design criterion, not a pilot rule | SOIA only | aircraft "can be stabilized by 500 feet above ground level (AGL) on the extended centerline" (the only "stabilized by 500 ft" sentence in the local AIM) |

**Silent:** no local publication defines a stabilized-approach gate for a visual approach, a bank limit, a descent-rate limit on final, an overshoot allowance for a pilot's own join, a total-turn limit, or a "too high, go around" rule. The stabilized-approach criteria industry uses (FSF ALAR Briefing Note 7.1; FAA AC 120-71B; FAA InFO 11009 endorses FSF) are **not in the local refs and were not re-read this session**. They bind Part 121/135 operators through their SOPs, not Part 91 pilots or ATC. As recalled, they are: stabilized by 1,000 ft above airport elevation in IMC and 500 ft in VMC; on the correct flight path with only small heading and pitch changes; IAS between Vref and Vref+20; sink rate no greater than 1,000 fpm; landing configuration. YAAT already cites them (LandingPhase "FSF ALAR Briefing Note 7.1; FAA InFO 11009"). Use them as anchors and label them "industry SOP, not local".

14 CFR 91.129(e) (Class D, applied to Class C by 91.130) requires an airplane on a runway served by a VGSI to "maintain an altitude at or above the glide slope until a lower altitude is necessary for a safe landing". That is recalled, not in local refs; confirm the subparagraph before citing it in code.

## 1. Thresholds (named, per category)

Categories: **J** jet (B738/A320 class), **T** turboprop (DH8D/AT76 class), **S** light single (C172/PA28 class). Vapp = AircraftPerformance.FinalApproachSpeedKts for the type; Vref = TypeVrefKts. Distances are to the landing threshold; AGL is above threshold elevation.

### 1a. Stable gate (asserted the first time the aircraft passes the gate height inbound)

| Name | J | T | S | Basis |
|---|---|---|---|---|
| GateHeightAglFt | 500 | 500 | 300 | J/T: industry VMC gate (not local); S: judgement (FSF's 300 ft wings-level figure for circling, recalled, not local) |
| GateMinDistanceNm (hard floor, wherever height says) | 1.0 | 0.8 | 0.25 | S: AIM 4-3-3 key 3 "at least 1/4 mile"; J/T judgement (~500 ft on 3 deg = 1.6 nm; 1.0 allows a steeper visual) |
| GateTrackErrorDeg (track vs runway course) | 10 | 10 | 15 | judgement; FinalApproachPhase.IsAlignedToleranceDeg is 10 |
| GateCrossTrackNm | 0.10 | 0.10 | 0.10 | judgement; tightens to LandingPhase.StabilizedXteNm 0.08 at the threshold (existing) |
| GateBankDeg | 15 | 15 | 15 | judgement; matches LandingPhase.StabilizedBankDeg |
| GateDescentFpmMax | 1,000 | 1,000 | 800 | industry "no greater than 1,000 fpm" (not local); S judgement. Note LandingPhase.StabilizedVsiFpm is -1,200 today: a sim allowance above the industry figure |
| GatePathAngleDeg (angle from aircraft to the touchdown aim point) | 2.5 to 3.5 | 2.5 to 3.5 | 2.0 to 4.5 | AIM 2-1-2.a.2 (3 deg normal, up to 4.5 at some sites; 3.5+ costs runway for high-performance aircraft). Below 2.5 = PAPI all-red region (judgement); S may fly steeper power-off approaches (judgement) |
| GateSpeedBandKts (IAS minus Vapp) | -5 to +10 | -5 to +10 | -5 to +10 | +10 matches LandingPhase.StabilizedVappMarginKts (judgement); industry band Vref..Vref+20 |

### 1b. Whole-trace limits (from CVA issue to touchdown or go-around)

| Name | J | T | S | Basis |
|---|---|---|---|---|
| MaxBankDeg | 30 | 30 | 30 | judgement (transport practice 25 normal, 30 max; AIM 5-3-5 (md item 3) example uses a 25 deg bank; Airplane Flying Handbook "no more than 30" on base-to-final, not local). Allow +2 deg for TurnModel.Ramp overshoot |
| MaxBankBelowGateDeg | 15 | 15 | 20 | judgement |
| MaxDescentFpmAboveGate | 3,000 | 2,000 | 1,200 | judgement (AIM 4-4-10 descents "between 500 and 1,500 fpm" to an assigned altitude is the only local rate text and it does not govern a visual) |
| MaxDescentFpmBelow1000Agl | 1,500 | 1,200 | 1,000 | judgement |
| NoClimbAfterGate | climb > 100 ft above any earlier altitude after the gate = fail (unless go-around) | all | judgement (glidepath-vs-lookahead ruling: below path the pilot reduces descent, does not climb back) |
| NotBelowPathInsideNm | inside 3.4 nm, not more than 100 ft below the 3 deg path to the aim point while not yet at the flare | all | AIM 7-4-8.e.1 (lighter behind strong wake, visual), 91.129(e) VGSI at/above (recalled), PAPI 3.4 NM coverage (AIM 2-1-2.b); 100 ft tolerance judgement |
| SpeedClassC | IAS <= 200 kt inside 4 nm and at/below 2,500 AGL | all | 14 CFR 91.117(c), AIM 3-2-4 (binding; spawn J at 200 or less in these cases) |
| ExcessTurnDeg (cumulative unsigned heading change minus the geometric minimum turn from the CVA position to the runway course) | 90 | 90 | 90 | judgement. Exceeding it without a spoken pilot advisory = "loop" |
| No360WithoutAdvisory | a closed 360 (heading passes through 360 cumulative in one direction) must be preceded by a pilot transmission (S-turn/360 advisory) | all | AIM 4-3-5-style "advise" practice (see follow-spacing memory); judgement for the sim |
| ReversalDeg | no turn-direction reversal of more than 30 deg each way, except the final roll-out correction inside 20 deg of the runway course | all | judgement |
| CenterlineOvershootNm (max cross-track on the far side after first crossing the extended centerline) | 0.5 (join beyond 3 nm) / 0.25 (inside 3 nm) | 0.4 / 0.2 | 0.25 / 0.15 | judgement; and never more than half the parallel runway spacing (AIM 4-3-3 key 7). Measured from navdata at KOAK 28L/28R and KFAT 29L/29R |
| JoinInsidePapiCone | the first point at which the track is within GateTrackErrorDeg of course is inside the +/-10 deg cone of the threshold | all | AIM 2-1-2.a.4/.b obstruction-clearance cone (applies only with a VGSI; judgement for the sim) |
| DescentAfterAlignment | when the aircraft is above its altitude at CVA issue minus 300 ft and at or below 1,500 AGL (J) / 1,000 AGL (S), it must not descend below pattern altitude before track error <= 45 deg | all | AIM 2-1-2 "should not be initiated until ... visually aligned" (VGSI descent), AIM 4-3-3 key 2 "Maintain pattern altitude until abeam approach end" (pattern); judgement for the threshold |
| LandsOnClearedRunway | touchdown point inside the cleared runway's polygon, first touchdown within the touchdown zone | all | P/CG TOUCHDOWN ZONE ("first 3,000 feet"); controller rule 7110.65 7-4-3.c phraseology names the runway |
| TimeToTouchdownMax | (straight-line distance + 2 nm) / (Vapp ground speed) x 2 | all | judgement: catches an aircraft that wanders |

## 2. Situations (KOAK and KFAT, real navdata)

KOAK: 30 for J/T (long runway), 28R for S (north field, parallel to 28L). KFAT: 29R primary, 29L parallel. Wind calm unless the case says so. Positions are relative to the cleared runway threshold, with a heading only where the case says FH.

| # | Field/rwy | Start (relative to threshold) | Alt AGL | Speed | Heading | Cat | What a real pilot flies | Expect |
|---|---|---|---|---|---|---|---|---|
| 1 | KOAK 30 | 10 nm on extended centerline | 3,000 | 210 | none | J | Slow to 180 then Vapp by ~5 nm, intercept the 3 deg path at ~9.5 nm (3,000 ft) and ride it down | land |
| 2 | KOAK 30 | 4 nm on centerline | 1,300 | 180 | none | J | On path (3 deg ~ 1,270 ft at 4 nm), configure immediately, Vapp by 1,000 AGL | land |
| 3 | KFAT 29R | 12 nm, 30 deg off centerline left side, FH pointing at a 30 deg intercept | 4,000 | 210 | FH (30 deg intercept) | J | Hold FH to the centerline (YAAT-3107 ruling), turn on, descend on path once aligned | land |
| 4 | KFAT 29R | same as 3, mirrored right side, no FH | 4,000 | 210 | none | J | Own-nav: turn toward a join point ~6-8 nm final, descend while converging | land |
| 5 | KOAK 30 | 8 nm abeam, 90 deg to the course (base position), 6 nm out along course | 3,000 | 200 | none | T | Turn to a 45-60 deg intercept, join ~5 nm, path from there | land |
| 6 | KOAK 28R | Left downwind, 1 nm abeam, midfield | 1,000 | 90 | none | S | Fly the pattern: downwind, base abeam-to-45 deg past the threshold, final >= 1/4 nm | land |
| 7 | KOAK 28R | Right downwind (opposite side, crossing 28L's final to turn), 1.5 nm abeam | 1,000 | 90 | none | S | Right base; must not overshoot into 28L's final (AIM 4-3-3 key 7) | land, overshoot <= half spacing |
| 8 | KFAT 29R | Left base, 3 nm final equivalent, 3 nm lateral | 1,500 | 160 | none | T | Turn final with lead, no bust-through | land |
| 9 | KFAT 29R | Crosswind position past the departure end, 2 nm beyond, 1 nm lateral | 1,500 | 180 | none | J | Downwind on the near side, base, final ~4 nm; a jet extends | land |
| 10 | KOAK 30 | Abeam the field midpoint, 3 nm lateral, flying opposite direction (downwind-like) | 2,000 | 200 | none | J | Downwind, descend after abeam threshold, base turn at ~45 deg behind, final ~3-4 nm | land |
| 11 | KFAT 29R | Directly over the field, crossing perpendicular | 2,500 | 200 | none | J | Continue out, teardrop or downwind entry, final 4-5 nm; total turn large but one direction | land, ExcessTurn measured vs geometric min |
| 12 | KOAK 30 | Behind the runway: 5 nm past the departure end on the extended centerline, flying inbound toward the field (same direction as landing traffic would depart, i.e., heading opposite to the landing direction) | 3,000 | 210 | none | J | Offset to one side, downwind past the field, 180 to a 5-6 nm final; or a teardrop | land |
| 13 | KFAT 29R | Head-on from beyond the far end: 8 nm off the departure end, flying the reciprocal of the landing course (toward the field) | 3,000 | 200 | none | T | Same as 12 but closer energy; offset and a downwind | land |
| 14 | KOAK 30 | High and fast, straight-in: 8 nm, 6,000 ft (path angle ~7 deg), 250 kt | 6,000 | 250 | none | J | Slow, speedbrake, ~2,500 fpm; may fit on path by ~4 nm. If not, the pilot asks for a 360 or S-turns, or tells ATC unable | land if path angle at gate in band; else go-around or advisory |
| 15 | KOAK 30 | High and close: 3 nm, 3,000 ft (~9.5 deg), 200 kt | 3,000 | 200 | none | J | Not landable safely; "unable" at issue (AIM 5-4-23.g) or request a 360 / pattern; never a 3,000 fpm dive below 1,000 AGL | refuse or advisory+maneuver; a landing that breaks gate limits = fail |
| 16 | KFAT 29R | Low and slow: 10 nm, 1,000 AGL (below the 3 deg path of ~3,180 ft), Vapp+10 | 1,000 | Vapp+10 | none | T | Hold altitude until intercepting the path (~3 nm), then descend; no climb required | land |
| 17 | KOAK 28R | Low and slow: 5 nm, 500 AGL | 500 | 75 | none | S | Hold altitude until intercepting the path (~1.6 nm). Surface obstacles not modelled | land |
| 18 | KOAK 30 | FOLLOW: lead B738 on 5 nm final, follower 9 nm, 20 deg off course | 3,000 | 210 | none | J (follower), J lead | Fly behind the lead, match speed, keep >= ~3 nm, touch down only after the lead is clear | land; go-around if lead still on runway |
| 19 | KFAT 29R | FOLLOW: lead heavy (B763) on 4 nm final, follower small S at 6 nm | 2,000 | 100 | none | S behind heavy | Stay at or above the lead's path (AIM 7-4-8.e.1), land beyond the lead's touchdown point | land; NotBelowPath vs the lead's flown path |
| 20 | KOAK 30 | Abeam the threshold, 1.5 nm lateral, same direction as landing | 1,500 | 200 | none | J | Too close for a jet to turn directly; extend downwind 3-4 nm, base, final | land, ExcessTurn small (no 360) |
| 21 | KOAK 28R | Same as 20 | 1,000 | 90 | none | S | Short pattern: turn base at 45 deg past threshold | land |
| 22 | KFAT 29R | 15 nm, 60 deg off course, FH that intercepts at 60 deg | 5,000 | 250 | FH (60 deg) | J | Hold FH to the centerline (assigned heading basis), lead the turn, descend from path intercept | land, overshoot <= 0.5 nm |

The 22 cases cover every bullet in YAAT-3143's scope. Every category appears; the high/low and FOLLOW cases are split so a type sees its own limit.

## 3. Cases a real pilot refuses or goes around from (the test expects that, not a landing)

- **Case 15 (3 nm, 3,000 AGL, jet).** The required path angle (~9.5 deg) is far outside AIM 2-1-2.a.2's 4.5 deg ceiling. Expect an "unable" at issue under AIM 5-4-23.g, or an advisory and a self-maneuver (360 or pattern) before the gate. Pass = refusal, or a maneuver that meets the 1a gate, or a go-around before 500 AGL. Fail = a touchdown that breaks a 1a limit.
- **Case 14 (8 nm, 6,000 ft, 250 kt, jet).** Borderline: 6,000 ft over 8 nm needs about 7 deg, and slowing to 200 kt by 4 nm (91.117(c)) uses some of the room. A jet with speedbrakes can lose ~1,000 ft per nm while slowing only with difficulty. Expect either an on-path state by the gate, or an advisory plus a 360/S-turn, or a go-around at the gate. All three pass. A landing past a busted gate fails.
- **Cases 18/19 (FOLLOW).** Go-around if the lead has not cleared the runway when the follower is at about 0.5 nm or 200 AGL. The controller rule is 7110.65 3-10-3 (landed-distance relief only behind Cat I/II); for the pilot it is AIM 5-4-23.e responsibility. The existing FinalApproachPhase.AutoGoAroundAgl is 200 ft.
- **Any case that reaches GateHeightAglFt outside the 1a limits.** Under industry SOP an unstable approach below the gate requires a go-around (not local; FSF/AC 120-71B). The test treats a go-around there as the correct result, and a landing as a defect.
- **Cases 16/17 (low).** Not refusals. The pilot holds altitude until intercepting the path. A go-around there is a defect.
- **No local publication** states a too-high or too-close refusal criterion. The 4.5 deg and gate values are sim judgement calls anchored on AIM 2-1-2.a.2 and industry SOP.

## 4. Notes for the test author (sim-side, measured or unmeasured)

- Existing gates the tests should agree with: LandingPhase.StabilizedBankDeg 15, StabilizedXteNm 0.08, StabilizedVsiFpm -1,200 (looser than the industry 1,000; either align it or set the test's at-threshold limit to 1,200 and the 500 ft gate to 1,000), StabilizedSpeedFactor 1.3·Vref vs Vapp+10. VisualApproachHelper.CommittedAglFt 1,000. FinalApproachPhase's too-high check is MAP-based (MapAltitudeFt, else threshold+200) and is not a visual-approach criterion.
- Unmeasured: whether YAAT today issues any geometric "unable" at CVA issue for cases like 15 (the YAAT-3094 refusal is for field or traffic not in sight only), and whether YAAT models terrain. The Oakland hills east of KOAK are relevant to an eastern straight-in to 28R/28L, and the Sierra foothills east of KFAT to an eastern join. If terrain is not modelled, record minimum AGL over the route as data, not as a check.
- Record capture angle from the intercept leg, not the mid-turn heading (YAAT-3111 ruling).
- Cases 3 and 22 use FH: the join is judged from the assigned heading (YAAT-3107). Cases with no FH are pilot own-nav, and no 30 deg limit applies to the pilot (7-4-4 binds the controller).
