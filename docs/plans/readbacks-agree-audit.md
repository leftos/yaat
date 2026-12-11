PROTOCOL: 1 overlay: docs/agents/explore.md absent, read CLAUDE.md; 2 README: skipped (pilot-phraseology.md is the named reference, docs/README.md not opened); 3 Task Index: rows read by grep (43/44/46/59/155-161/171-178 area: "An approach clearance ... reads back wrong", "Add an argument form to an existing command"), no row for "make RSP and readback agree"; 4 design docs: docs/pilot-phraseology.md read in full (Output forms, Routing, Conventions table, builder list, "TAXI has two independent readback outputs"); 5 source: done (read-only, no code run); 6 search: done, see TASK INDEX GAP.

# YAAT-192 audit: pilot readback vs RSP `CommandResult.Message`

Root: X:/dev/yaat (main). Source of truth read: ticket (Todo, label Pilot phraseology, milestone 2 Refinements and rulings), docs/pilot-phraseology.md, src/Yaat.Sim.

## How the two texts are produced

- RSP text = `CommandResult.Message`, a hand-written string at each handler return (`CommandDispatcher.Ok(...)`), or `CommandDescriber.DescribeNatural` for a few ground/strip paths (GroundCommandHandler.cs:10044, 10070, 8823).
- Terminal readback = `PilotResponder.BuildReadback` -> `VerbalizeForReadback` (Pilot/PilotResponder.cs:776-861): handler-supplied `CommandResult.PilotReadback` first (PilotResponder.cs:514-527), else a bespoke clause arm, else `PhraseologyVerbalizer.VerbalizeCore` (Pilot/PhraseologyVerbalizer.cs:159-316), which prints the first declared rule with the most satisfied captures (PickPreferredRule, PhraseologyVerbalizer.cs:69-107, SttOnly rules excluded, :55). Terminal is canonical: no band, personality or variant (doc line 22-ish "VerbalizeTerminal(cmd) has no personality or band").
- Only the PUSH family and a few handler readbacks (CancelTakeoff at DepartureClearanceHandler.cs:2823, LAHSO, exit-at-hold) are built once and used for both texts; every row below is a place with two independent strings.
- Doc's one general statement on the pair (docs/pilot-phraseology.md TAXI bullet, ~line 385-390): "TAXI has two independent readback outputs — don't conflate them ... Changing one does not change the other." The PUSH row (~line 255): "the push text is the RSP text less its RPO notes".

## Coverage (how it was checked)

- `CanonicalCommandType` has 272 members (Commands/CanonicalCommandType.cs).
- 104 of them have a non-STT-only rule in Speech/PhraseologyRules.cs (parsed all 391 `new([...], canon, Type)` rows by script, line-numbered). JoinStar, ReRouteTaxi, SayAgain, SayAgainUnaddressed have STT-only rules (no readback by rule).
- Another ~25 types have a bespoke clause arm in PilotResponder.VerbalizeForReadback (CTO, LUAW, CTL, LAHSO, TG, SG, LA, COPT, EXT pattern, REPORT, SMAX, military route, RMOB, push, follow-ground, give-way, approach family, PA) or in the verbalizer (cardinal FH, EAPP, TAXI/RES/CROSS direct renders, CROSSFIX, CM at-or-above/below).
- RSP side: every `Ok("...")`/`new CommandResult(true, ...)` site in Commands/*.cs (grep, 16 files), compared by reading both strings, not by running. About 60 commands were compared string-to-string; the rest are unmeasured and listed at the end. Aircraft-less commands (track, strip, ASDEX, coordination, TDLS, sim control, consolidate, flight-plan edit) have no pilot readback and were excluded, about 120 types.
- Nothing was executed (read-only run). Rows marked VERIFY rest on a static reading of the rule picker and need the red test first.
- "Kind": CONTENT = one text states something the other does not; WORDING = same content, different words/format.

## Audit table, grouped by handler file (disjoint briefs)

### Brief 1: Commands/FlightCommandHandler.cs (RSP) with Speech/PhraseologyRules.cs rows and Pilot/PhraseologyVerbalizer.cs arms

Done (YAAT-3524). Rows 1.4, 1.8 and 1.12 were misread: the altitude restriction and expedite readbacks are built in `PilotResponder` (`BuildAltitudeRestrictionClause`, `BuildExpediteClause`), not by the rule table, and the DCT readback renders "to". Later briefs confirm a readback by running `BuildReadback` on the command (the `ReadbackAgreementTests` table), not by reading the rules.

| # | Command | RSP text (built at) | Readback (at) | Difference | Kind | Doc says |
|---|---|---|---|---|---|---|
| 1.1 | Speed with `+`/`-` modifier (SPD 250+, 250-) | "Maintain 250 knots or greater" / "Do not exceed 250 knots" (FlightCommandHandler.cs:402-403) | "maintain 250 knots" (Rules:207; VerbalizeCore has no SpeedModifier arm, PhraseologyVerbalizer.cs:159-316; ExtractArgs SpeedArgs :719,1569) | Readback drops the floor/ceiling; the pilot reads back a different clearance | CONTENT | Doc silent on SPD+/-. AviationFloor.cs:22 treats "or greater/or less" as content a varied readback may never drop, so the RSP side is right |
| 1.2 | Speed (plain) | "Speed 250" (FCH:404) | "maintain 250 knots" (Rules:207, comment Rules:206 cites 7110.65 5-7-2.a.1) | verb | WORDING | doc silent; readback is the 7110.65 form |
| 1.3 | ClimbMaintain / DescendMaintain | AltitudeVerb picks by the aircraft's actual altitude: "Descend and maintain 3000" for a CM below present altitude (FCH:157, 302, 2674) | rule by command type: "climb and maintain 3000" (Rules:144; no altitude check in PilotResponder) | opposite verb when the controller's CM/DM disagrees with present altitude (CM 3000 while at 5000; DM 5000 while at 3000) | CONTENT | doc silent for CM/DM. Precedent: PilotResponder.BuildApproachClause says a PTAC altitude "is climb or descend against the present altitude" (PilotResponder.cs:865), doc PTAC row (~line 173) "descend and maintain three thousand", so the RSP style is the house style |
| 1.4 | ClimbMaintain with at-or-above/below (CM VFR restriction) | "Maintain VFR at or above 5,000" (FCH:279, 284) | "maintain at or above 5000" (PhraseologyVerbalizer.cs:183-191) | "VFR" word, thousands separator | WORDING | doc ~line 45: builder-built, no stance |
| 1.5 | FlyHeading with cardinal (FH E) | "Proceed east (heading 090)" (FCH:64-65) | "proceeding eastbound" (PhraseologyVerbalizer.cs:289-292) | verb, east vs eastbound, heading figure in parentheses | WORDING | doc line 174: "reads back **\"proceeding eastbound\"** ..., never \"heading\"" (AIM 4-3-2.d.3). Readback is right |
| 1.6 | FlyPresentHeading | "Fly present heading 270" plus " (was ...)" (FCH:125) | "fly present heading" (Rules:126) | heading figure only in the RSP | CONTENT (minor) | doc silent; PTAC doc says "fly present heading" with no figure for PH |
| 1.7 | RelativeLeft/Right | "Turn 20 degrees left, heading 250" (FCH:101, 113) | "turn 20 degrees left" (Rules:85, 95) | computed heading only in RSP (instructor aid) | WORDING (RPO parenthetical in spirit) | doc silent; Rules:82 comment cites 7110.65 5-6-2 form |
| 1.8 | Expedite with altitude | "Climb and maintain 5000, expedite climb" (FCH:985) | "expedite climb to 5000" (Rules:166) | the RSP states the altitude assignment then expedite; readback states only expedite | WORDING | doc line 45: expedite built directly in PilotResponder/Verbalizer; silent |
| 1.9 | NormalRate | "Resume normal rate" (FCH:995) | "normal rate" (Rules:271) | verb | WORDING | doc silent |
| 1.10 | DeleteSpeedRestrictions | "Speed restrictions deleted" (FCH:893) | "no speed restrictions" (Rules:260) | RSP reports the effect, readback echoes the instruction | WORDING | doc ~line 238 comment in rules: "delete speed restrictions keeps its words (7110.65 5-7-4.a)"; no RSP stance |
| 1.11 | ReduceToFinalApproachSpeed | "Reduce to final approach speed (180 kts)" (FCH:883) | "reduce to final approach speed" (Rules:264) | speed figure in parentheses (a deliberate omission: 7110.65 2-4-3 NOTE 1.a per Rules:238) | WORDING | readback right per Rules:238 comment |
| 1.12 | DirectTo (DCT) | "Proceed direct SUNOL, then filed route" + route suffix (FCH:2298-2299, 2336-2337) | "proceed direct SUNOL" (Rules:338) | "then filed route" and the route list are RSP only | WORDING / RPO aid | doc silent |
| 1.13 | AppendDirectTo | "Then direct SUNOL" (FCH:2310, 2348) | "when able direct SUNOL" (Rules:377) | different lead | WORDING | doc silent |
| 1.14 | Ident | "Ident" (FCH:1196) | "squawk ident" (Rules:897, first declared) | extra "squawk" | WORDING | doc silent |

Not different: TurnLeft/TurnRight (FCH:78,89 vs Rules:58,71, "(was ...)" is a parenthetical), Squawk/SquawkVfr/Normal/Standby, ResumeNormalSpeed/PublishedSpeed (FCH:741,748), Mach, SpeedMax.

### Brief 2: Commands/PatternCommandHandler.cs (RSP) with PilotResponder tower/pattern arms

Done (YAAT-3525). The RSP now follows the readback, with the assigned runway, the "(Nms final)" figure and the midfield-crossing note as parentheticals; the readback keeps its wording, with the 360/270 forms in digits on the Terminal.

| # | Command | RSP | Readback | Difference | Kind | Doc says |
|---|---|---|---|---|---|---|
| 2.1 | GoAround | "Go around, make left traffic, fly heading 270, climb to 3,000" (PatternCommandHandler.cs:4888-4909; CommandDescriber.cs:2245-2262 the same) | Rules:494-497 picked by PickPreferredRule; ExtractArgs has no GoAroundCommand arm (PhraseologyVerbalizer.cs:706-779) so {hdg} is never satisfied and the first zero-capture row wins: "go around make left traffic" (Rules:495), for every GA | VERIFY: by static reading every controller GA reads back as left traffic, whatever was issued; heading, runway heading and altitude never read back | CONTENT | doc silent (doc ~line 134 covers only the pilot-initiated "going around"). Test PilotResponderTests.cs:312 checks flavour only, not text |
| 2.2 | EnterLeft/RightDownwind/Base/Crosswind, EnterFinal | "Enter left downwind, Runway 28R" + ", 5nm final" + " (crossing midfield)" (PatternCommandHandler.cs:988; RunwayLabel at CommandDispatcher.cs:5420 uses the aircraft's assigned runway) | "enter left downwind runway 28R" only when the controller typed a runway (PhraseologyVerbalizer.cs:744-752) | RSP always names the assigned runway; readback names it only if typed; ", Nnm final" RSP only. "Make straight-in" vs "make straight in" (Rules:810) | WORDING + CONTENT (runway) | doc ~line 123/178: runway read back when "named"; silent on RSP |
| 2.3 | MakeLeft/RightTraffic | "Make left traffic, Runway 28R" (PCH:1170, 1364, 1447, 1514 + MidfieldCrossingLabel) | "make left traffic [runway X]" (Rules:812-817) | same runway rule | WORDING | as 2.2 |
| 2.4 | TouchAndGo, StopAndGo, LowApproach, ClearedForOption | "Cleared touch-and-go, Runway 28R, make left traffic runway 28L" (PCH:3847; ClearanceVerb PCH:3889-3897) | "cleared touch and go runway 28R, make left traffic runway 28L" (PilotResponder.cs:806-831, AppendTrafficPatternClause) | hyphens; "cleared for the option" same | WORDING | doc line 178 states the readback form |
| 2.5 | ClearedToLand | "Cleared to land, Runway 28R" (PCH:5009, 5099); "..., will land behind N123" (PCH:5038) | BuildClearedToLandClause (PilotResponder.cs:804) not read: UNMEASURED | | | |
| 2.6 | CancelLandingClearance | "Landing clearance cancelled, Runway 28R" (PCH:5726, 5737) | "cancel landing clearance" (Rules:486) | RSP is the outcome, readback is the instruction | WORDING | doc silent |
| 2.7 | HoldPresentPosition360 / HoldAtFix | "Hold present position, left" / "Hold at SUNOL, left" (PCH:3945, 3988) | "hold present position left turns" / "hold at SUNOL left turns" (Rules:858-863) | "turns" | WORDING | doc silent |
| 2.8 | Cancel270, Make360/270, PlanX | "Cancel planned 270" (PCH:3326), "Make left 360" (PCH:3575) | "cancel the two seventy", "make left three sixty" (Rules:835-841) | digits vs words in the Terminal form | WORDING | doc: Terminal is "digits for heading/altitude/speed"; silent on these |

### Brief 3: Commands/DepartureClearanceHandler.cs (RSP) with PilotResponder.BuildTakeoffClearanceClause / runway-instruction clauses

Done (YAAT-3526). The RSP now follows the readback: "Cleared for immediate takeoff" when the CTO said immediate, ", without delay" on a LUAW that said so, and "Cancel takeoff clearance (hold in position, Runway 28R)" with the outcome in parentheses (helicopters keep their own outcome words); the unable-to-stop answer is unchanged, and the readback keeps its wording.

| # | Command | RSP | Readback | Difference | Kind | Doc says |
|---|---|---|---|---|---|---|
| 3.1 | ClearedForTakeoff, immediate | "Cleared for takeoff runway 28R, fly runway heading, climb and maintain 3,000" (DepartureClearanceHandler.cs:1706-1711) | "cleared for immediate takeoff" lead when cto.Immediate (PilotResponder.cs:788-794) | RSP never says "immediate" (CommandDescriber.cs:2114-2116 does) | CONTENT | doc ~line 125: "The \"immediate\" lead and the departure instruction carry through unchanged" (readback side) |
| 3.2 | LineUpAndWait with WITHOUT DELAY | "Line up and wait runway 28R" (DepartureClearanceHandler.cs:1715) | appends "without delay" (PilotResponder.cs:786) | VERIFY: RSP lacks it (CommandDescriber.cs:2106-2110 has it) | CONTENT | doc ~line 126: "without delay following the runway clause when the clearance said it" |
| 3.3 | CancelTakeoffClearance | "Takeoff clearance cancelled, hold in position, Runway 28R" / "..., hold short" (DepartureClearanceHandler.cs:2840, 2869, 3014, 3028) | "cancel takeoff clearance" (Rules:478); the 2823 path uses the same text for both | outcome vs instruction | WORDING | doc silent |

### Brief 4: Commands/GroundCommandHandler.cs (+ partials) with PhraseologyVerbalizer taxi renderers

Done (YAAT-3527). The RSP now follows the readback: "Cross runway 28R", "Continue taxi (past B)", "Hold short of runway 28R", "Unable to hold short of runway 28R, stopping", "Exit left V", "Behind the traffic (N123)" and "Air taxi to runway 28L (holding short)"; the readbacks keep their wording.

| # | Command | RSP | Readback | Difference | Kind | Doc says |
|---|---|---|---|---|---|---|
| 4.1 | Taxi | "Taxi via ..." full resolved route (GroundCommandHandler.cs:1098, 1146; BuildTaxiReadback :4305) | route cut at the first stopping hold short with runway lead, crossings, hold short, destination clause (PhraseologyVerbalizer.cs:1237 RenderTaxiRouteReadback) | RSP says the whole route, readback only up to the first stop | CONTENT (by design) | doc ~385-390: two independent outputs, "Changing one does not change the other"; ~147: readbacks keep "the taxi route up to the first hold short that stops the aircraft, and nothing past it". Doc says the readback is right; RSP is a deliberately different output |
| 4.2 | Resume (taxiway/spot release) | "Continue taxi past B" (GroundCommandHandler.cs:9791) | "continue taxi" (doc ~154; handler readback :8219-8224) | "past B" RSP only | WORDING | doc ~154: readback "continue taxi", no identifier. Readback right |
| 4.3 | CrossRunway | "Cross 28R, without delay" (GroundCommandHandler.cs:8736, 8872, 8948, 9682) | "cross runway 28R" (Rules:1159; RenderCross :1445) | RSP omits the noun "runway" | WORDING | doc ~123: typed end echoed; silent on the noun |
| 4.4 | HoldPosition | "Hold position (on taxiway B)" (GroundCommandHandler.cs:8062-8082) | "hold position" (Rules:1152) or the on-runway clause (PilotResponder.cs:849) | place parenthetical RSP only | WORDING (RPO-style) | doc silent |
| 4.5 | HoldShort | "Hold short of {ToNatural}" (GroundCommandHandler.cs:9842) | "hold short of runway 28R" (Rules:1178) | noun | WORDING | doc ~147/RenderHoldShortTarget picks "runway" word per target; silent on the RSP |
| 4.6 | ExitLeft/Right/Taxiway | "Exit left at V" / "Exit at W3, without delay" (GroundCommandHandler.cs:11102-11110) | "exit left W3" (Rules:1190) | RSP inserts "at" | WORDING | doc ~139: "An exit instruction naming a taxiway is read back as given: exit W3, exit left W3". Readback right |
| 4.7 | AssignRunway | "Runway 28R" (GroundCommandHandler.cs:7922) | no rule (not in Rules; ExtractArgs has an arm, PhraseologyVerbalizer.cs:762, but no rule) | no readback | MISSING | doc silent |
| 4.8 | Pushback family | one sentence (GroundCommandHandler.cs:6580) | the same words (PushReadbackPhrases) | agree by design | agree | doc ~255 |
| 4.9 | FollowGround, GiveWay, AirTaxi, HoldShort-unable | RSP at GroundCommandHandler.cs:9917, 10097, 10139, 9842 | BuildFollowGroundClause, BuildGiveWayClause, Rules:870-884, BuildUnableHoldShortClause | UNMEASURED | | |

Done (YAAT-3530) for row 4.7: `RWY` reads back "runway 28R", built by `PilotResponder.MissingReadbackClause`; the RSP is unchanged.

### Brief 5: Commands/ApproachCommandHandler.cs (RSP) with ApproachReadbackName / PilotResponder.BuildApproachClause

Done (YAAT-3528). The RSP now follows the readback: the spoken approach name with DCT and crossing clauses first, force as a trailing " (forced)", the visual-approach side and follow words, "Expect visual approach runway 28R", and PTAC in the readback's words; the readback keeps its wording.

| # | Command | RSP | Readback | Difference | Kind | Doc says |
|---|---|---|---|---|---|---|
| 5.1 | ClearedApproach (CAPP/CAPPF) | "Cleared I28R approach, runway 28R", "Force: cleared ..." (ApproachCommandHandler.cs:529-533, 588-592, 644-648) | "cleared ILS runway 28R approach", with DCT, AT and crossing clauses first (ApproachCommandHandler.cs:168-188, 224-227) | raw procedure id vs spoken type/variant; RSP omits route and crossing | CONTENT | doc line 172: readback "cleared ILS runway two eight right approach" (7110.65 4-8-1). Readback right |
| 5.2 | ClearedApproachStraightIn, JoinApproach, JoinApproachStraightIn, JoinApproachForce | "Cleared straight-in I28R approach, runway 28R", "Join I28R approach, runway 28R" (ApproachCommandHandler.cs:794-798) | "cleared straight-in ILS runway 28R approach", "join the ILS runway 28R approach" (ApproachCommandHandler.cs:240-252) | same | WORDING | doc line 172 |
| 5.3 | ClearedVisualApproach (runway) | "Cleared visual approach runway 28R, follow N123" (ApproachCommandHandler.cs:1445-1449) | "cleared visual approach runway 28R, left traffic, follow the traffic" (ApproachCommandHandler.cs:1478, 1484-1485; RPO text names the callsign) | traffic side only in the readback; solo "the traffic" vs RSP callsign | CONTENT | doc line 55: side and follow are comma-led captures; solo Terminal says "the traffic" |
| 5.4 | ClearedVisualApproach (airport) | "Cleared visual approach to KOAK, landing runway 28R" (ApproachCommandHandler.cs:1645) | same plus "{traffic}" (ApproachCommandHandler.cs:1636) | side only in readback | CONTENT | doc line 55 |
| 5.5 | ExpectApproach | "Expecting I28R approach" (CommandDispatcher.cs:2271), "Expecting visual ..." (ApproachCommandHandler.cs:1689 via ApproachIds.ExpectingText) | "expect ILS runway 28R approach", "expect visual approach runway 28R" (PhraseologyVerbalizer.cs:205-233) | id vs spoken name | WORDING | doc line 171: readback form. Readback right |
| 5.6 | PositionTurnAltitudeClearance | no RSP Ok(...) found in the file: UNMEASURED | PtacReadback (ApproachCommandHandler.cs:266) | | | doc line 173 |

### Brief 6: Commands/NavigationCommandHandler.cs (RSP) and CommandDispatcher.cs inline cases

| # | Command | RSP | Readback | Difference | Kind | Doc says |
|---|---|---|---|---|---|---|
| 6.1 | HoldingPattern (HOLDP) | "Hold at SUNOL, 270 inbound, left turns, 1 min legs" (NavigationCommandHandler.cs:2061) | none: no rule, no clause arm; falls to VerbalizeDual -> null (PilotResponder.cs:860) | no readback at all | MISSING | docs silent; YAAT-193 touches HOLDP |
| 6.2 | ClimbVia / DescendVia / DescendViaExceptSpeed | "Climb via SID, except maintain 5,000" (NavigationCommandHandler.cs:2260-2265), "Descend via STAR ..." (:2757-2765) | ClimbVia rule "climb via sid except maintain 5000" (Rules:296-297) agrees. No DescendVia rule in Rules; JoinStar is STT-only | DescendVia has no readback by static reading | MISSING (VERIFY) | doc silent |
| 6.3 | JoinRadialOutbound/Inbound, JoinAirway, JoinFinalApproachCourse | RSP at NavigationCommandHandler.cs:51, 107, 1883 | no rule | no readback by static reading | MISSING (VERIFY) | doc silent |
| 6.4 | ClearedBravoAirspace | "Cleared into Bravo airspace" (CommandDispatcher.cs:2209) | five rules: through/to enter/into/out of/bare (Rules:525-529), no captures, first declared wins: "cleared through bravo airspace" | VERIFY: the readback may say "through" for every variant | CONTENT | doc: WithBravoClearance / airspace-database.md not read |
| 6.5 | Follow (airborne) | "Follow N123" (CommandDispatcher.cs:6934 and 10 more) | "follow the traffic" (FollowTrafficAirborne set; RPO text names the lead) | solo RSP names the callsign | WORDING | doc "Output forms": solo Terminal says "the traffic"; callsign survives "only in RpoTerminal" |
| 6.6 | WakeAdvisory | "Caution wake turbulence" (CommandDispatcher.cs:2329) | Rules:522 exists but doc says pilots do not read it back | | | doc ~line 124: "Pilots do **not** read back \"caution wake turbulence\"". Doc side: no readback |
| 6.7 | DepartFix, Report, military route, refueling, RMOB | RSP at NavigationCommandHandler.cs:203, 4091-4265; MilitaryRouteCommandHandler.cs:98-343 | Rules:404; BuildReportAnswerClause, BuildClearedIntoMilitaryRouteClause, BuildRemainOutsideBravoClause | DepartFix: the handler readback ("depart {fix} heading {hdg}", off route "proceed direct {fix}, depart {fix} heading {hdg}") and the RSP are one text; the rest UNMEASURED | | |

Done (YAAT-3530) for rows 6.1-6.3 (the missing readbacks). `HOLDP`, `DVIA`/`DVXM`, `JRADO`/`JRADI`, `JAWY` and `JFAC` now read back (`PilotResponder.MissingReadbackClause`, wording in docs/pilot-phraseology.md), and each RSP follows the readback with its RPO extras as trailing parentheticals: "Hold east of SUNOL on the 270 inbound course, left turns (1 min leg)", "Descend via the SERFR4 arrival, except maintain 11000", "Climb via SID, except maintain FL260" (was "26,000"), "Fly present heading, intercept the SJC 270 radial outbound", "Fly present heading, join V334 (V334: …)", "Join the localizer runway 28R (I28R)". Rows `ReadbackAgreementTests` covers each.

### Unmeasured (state in the brief, not silently skipped)

ClearedToLand, LandAndHoldShort details, FollowGround, GiveWay, AirTaxi, unable/refusal texts (every `CommandResult(false, ...)` versus `BuildUnable`; ~DefaultProducesPilotUnable, doc ~191), Report family, military/refueling, CVA refusals, PTAC RSP, ClearedTakeoffPresent, Warp-family, SpawnNow, Say* broadcasts. Queued/conditional readbacks (BuildClause chain, Covered, AsItFires) were not traced.

## Reading the table

- Content mismatches to fix first: 1.1, 1.3, 2.1 (VERIFY), 3.1, 3.2 (VERIFY), 5.1, 5.3, 5.4, 6.4 (VERIFY), plus MISSING 4.7, 6.1-6.3.
- Where the doc picks a side, it picks the readback: 1.5, 4.2, 4.6, 5.1, 5.2, 5.5. The RSP strings change.
- 1.1 is the one where the RSP is right and the readback must change.
- The doc never says RSP must equal the Terminal readback; it says the opposite for TAXI (two outputs). The ticket's "make them agree" therefore needs a ruling on which RSP additions (derived headings, "was" notes, full taxi route) are kept as RPO-only parentheticals.

## DEPENDS ON

Consumes no change from the listed items. File overlap to sequence against: YAAT-193 (HOLDP readback, row 6.1; CommandParser/CommandDispatcher), YAAT-93 and YAAT-90 (CommandDispatcher.cs, row 6.4-6.5 inline strings), YAAT-147/YAAT-149 (approach wording, ApproachCommandHandler.cs rows 5.x). YAAT-189, YAAT-135, YAAT-184: none.

## BRANCH

feat/readback-rsp-agree: large, six handler files plus Rules/Verbalizer/PilotResponder and many string-pinning tests (see below). Split by brief 1-6 is disjoint on handler files; Rules/Verbalizer/PilotResponder are shared by rows 1.1, 2.1, 3.x, 6.x and must go to one owner.

## OPEN DECISIONS

1. Direction per row: RSP follows the readback (doc picks readback in 1.5, 4.2, 4.6, 5.1, 5.2, 5.5), except 1.1 where the readback must gain the modifier. Confirm.
2. Mechanism: build both texts from one builder (as PUSH and CancelTakeoff at DepartureClearanceHandler.cs:2823 do: RSP = Terminal plus RPO notes) or keep two strings and add an agreement test. The first removes the drift class.
3. Which RSP extras stay as RPO-only notes: "(was ...)", derived heading (1.7), "then filed route" (1.12), "(crossing midfield)", ", Nnm final".
4. TAXI (4.1): doc says independent; either exempt TAXI from "agree" or change the doc rule.
5. Whether the pilot should read back commands that now have none (HOLDP, DescendVia, JoinRadial, AssignRunway) and in what words.
6. CM/DM verb (1.3): readback by present altitude (needs aircraft in the verbalizer's args) or RSP by command type.
7. Solo view of RSP: should the solo RSP also say "the traffic" (6.5, 5.3)?
8. Describer scope: CommandDescriber.DescribeNatural strings (e.g. CommandDescriber.cs:1213-1323, 2106-2262) are a third surface; include or not.

## FILES

- src/Yaat.Sim/Commands/FlightCommandHandler.cs:64-66, 101-125, 157, 279-284, 302, 402-404, 883-893, 985-995, 1196, 2298-2349
- src/Yaat.Sim/Commands/PatternCommandHandler.cs:988, 1170-1514, 3326-3599, 3847-3897, 3945-3988, 4888-4909, 5009-5099, 5726-5737
- src/Yaat.Sim/Commands/DepartureClearanceHandler.cs:1696-1716, 2823-2869, 3014-3028
- src/Yaat.Sim/Commands/GroundCommandHandler.cs:1098-1150, 4305, 7922, 8062-8082, 8736-8948, 9682, 9791, 9842, 11076-11110
- src/Yaat.Sim/Commands/ApproachCommandHandler.cs:168-300, 529-648, 794-798, 1445-1449, 1636-1645, 1689
- src/Yaat.Sim/Commands/NavigationCommandHandler.cs:51, 107, 1883, 2061, 2260-2265, 2757-2765
- src/Yaat.Sim/Commands/CommandDispatcher.cs:2209, 2271, 5417-5421, 6934 ff
- src/Yaat.Sim/Commands/CommandDescriber.cs:1213-1323, 2106-2262 (if in scope)
- src/Yaat.Sim/Speech/PhraseologyRules.cs:85-126, 144-166, 207-271, 296, 377, 478-486, 494-497, 525-529, 858-863, 897 (rule rows; SttOnly flags)
- src/Yaat.Sim/Pilot/PhraseologyVerbalizer.cs:159-316 (SpeedModifier arm), 706-779 (ExtractArgs: GoAround arm)
- src/Yaat.Sim/Pilot/PilotResponder.cs:776-861 (arms), 860 (default null)
- docs/pilot-phraseology.md (Conventions table lines ~117-178, the TAXI bullet ~385), COMMANDS.md only if a command's text is documented there.

## Proposed red-first tests (real navdata via TestVnasData.EnsureInitialized, KOAK/KSFO fixtures)

1. A table test over the covered commands: dispatch on a real KOAK/KSFO aircraft, then assert the RSP with parentheticals stripped equals `PilotResponder.BuildReadback(...).Terminal` (or lists a named exemption). Fails first on rows 1.1, 1.3, 2.1, 3.1, 5.1-5.4.
2. `SpeedFloorCeilingReadbackTests`: SPD 250+ and 250- read back "or greater"/"or less" (7110.65 5-7-2 wording) in Terminal and Tts.
3. `GoAroundReadbackTests`: bare GA, GA MLT, GA 270, GA RWY reads "go around", "go around make left traffic", "go around fly heading 270" (first confirms 2.1 is real).
4. `AltitudeVerbAgreementTests`: CM below present altitude and DM above it.
5. `TakeoffImmediateAndLuawWithoutDelayRspTests`: CTO IMM RSP says "immediate"; LUAW WD RSP says "without delay".
6. `ApproachRspNamesApproachLikeReadbackTests`: CAPP/CAPPSI/JAPP/EAPP RSP uses the spoken name; CVA RSP carries the traffic side.
7. `ClearedBravoReadbackTests`: into/through/out of read back the issued word.
8. `MissingReadbackTests`: HOLDP, DVIA, JRADO, AssignRunway.

At-risk existing tests that pin the current RSP strings (grep of tests/, file names only, unmeasured for exact assertions): Commands/FlyHeadingCardinalTests.cs; FlightCommandFeedbackTests.cs, ExpediteCommandTests.cs, ExecutingLineTests.cs, AppendDirectToTests.cs (Yaat.Sim.Tests); Simulation/ExpectedVisualReadersTests.cs, Commands/ExpectVisualApproachTests.cs; DepartureClearanceHandlerTests.cs, Simulation/Issue1790CtoMltRunwayTests.cs, Issue315LuawAfterCrossingTests.cs; Simulation/S3Fat3ClandUnderHeldCappTests.cs, LahsoEligibilityTests.cs; GroundCommandHandlerTests.cs ("Continue taxi past"), Commands/GroundCommandHandlerActiveEndTests.cs ("Hold position ("); Commands/CvaAirportLevelTests.cs, CvaGrammarTests.cs, CvaExpectedVisualTests.cs, Yaat3114SameVisualReissueTests.cs; BravoClearanceExpiryTests.cs; Pilot/PilotResponderTests.cs; Commands/ApproachClearanceReadbackTests.cs, ApproachClearanceVariantTests.cs, PtacVariantTests.cs; Simulation/GroundTaxi/PushReadbackNotesTests.cs; Commands/CommandDescriberHoldTests.cs. Scope text fixtures under tests (scope/*.txt) matched "Cleared touch-and-go|Make left traffic" and are goldens of RSP-adjacent text.

## DOC DRIFT

- docs/pilot-phraseology.md ~line 134 states the pilot's go-around is "just going around"; a controller GA readback (Rules:494-497) is not documented anywhere. Owner: pilot-phraseology.md.
- docs/pilot-phraseology.md ~line 22 says the Terminal readback is built "independently from the canonical command"; the code builds the PUSH and CancelTakeoff RSP from the same speech (GroundCommandHandler.cs:6580, DepartureClearanceHandler.cs:2823). Doc says RSP and readback are separate only for TAXI; no general rule exists. Owner: pilot-phraseology.md.
- docs/pilot-phraseology.md ~line 391 (flat route) versus a Task Index row for CAPP that names "ClearedApproachReadback"; consistent, no drift.

## TASK INDEX GAP

The answer took ~60 reads and searches beyond one Task Index row. Missing row: "Make a command's RSP message and pilot readback say the same thing" -> docs/pilot-phraseology.md (TAXI two-outputs bullet, handler-built readbacks) -> docs/command-handlers.md#handler-built-readbacks -> Commands/CommandDispatcher.cs (`Ok`, `HandlerReadback`) -> the owning *CommandHandler.cs -> Speech/PhraseologyRules.cs -> Pilot/PhraseologyVerbalizer.cs (VerbalizeCore) -> Pilot/PilotResponder.cs (VerbalizeForReadback) -> tests/Yaat.Sim.Tests/Pilot/PilotResponderTests.cs.

## MISSING ENTRY POINT

- docs/agents/explore.md absent (CLAUDE.md read instead).
- Terms RSP, HandlerReadback and "readback as applied" are used in a project sense in pilot-phraseology.md; no glossary entry for "RSP" was checked (docs/README.md not opened).
