# Changelog

## Unreleased

### Added

- In solo sessions with nobody on Ground, the simulated Tower clears a pilot who rejected a takeoff across each runway on the way back.
- In RPO sessions, a takeoff rejected at 120 knots or more shows a warning that the brakes are hot.
- CTO with a runway still to cross on the taxi route shows the RPO an amber line naming it; the clearance is taken as before.
- In solo sessions, that CTO costs 6 points in the session report; wait until the aircraft is across.
- A pilot told to go behind another aircraft names it in the read-back, such as "behind the Hawaiian heavy".
- An IFR aircraft cleared LA on an instrument approach climbs out on runway heading, or the airport's own climb-out, instead of joining the pattern.
- LA works for IFR aircraft in every VFR-commands setting, typed or from the right-click menus.
- FLAG and a note, or Flag… in an aircraft's or terminal line's right-click menu, bookmarks the moment on the timeline and names the aircraft.
- With AI Ground on, a stalled departure queue gives one warning for the whole queue, and a taxi request left waiting for minutes gives its own.
- With only AI Ground staffed, somebody in the room works Tower: Ground asks in the terminal before crossing a runway in use, and you answer with CROSS.
- When AI Ground gives an aircraft up after three refusals, a notice names the last command and reason, and the pilot is told to stand by.
- With one aircraft rolling in the way, AI Ground gives the taxi at once with "give way to" or "behind" that aircraft, instead of a standby.
- In solo sessions, a pilot who rejects a takeoff leaves the runway by himself, asks Ground for taxi back, and is cleared again when sent to Tower.
- `HS {runway}` takes back every crossing of that runway the aircraft was given, waiting ones too; at a released bar it used to be read back and crossed.
- AI Ground lets an aircraft cross a runway behind a landing arrival once it has slowed or turned off past the crossing point, and holds it for back-taxiing traffic.
- STBY and STANDBY take an optional reason, and AI Ground's pushback standby names the traffic holding it, such as "company B738 pushing off gate S5".
- AI Ground re-checks a push before the tug starts, sends it to another clear spot if its own is blocked, or holds the aircraft until one clears.
- At San Francisco, AI Ground taxis an arrival that left 28L to the left for the north side round the west end, with no runway to cross.
- AI Ground hands a departure to Tower before answering taxi and pushback requests, after runway exits and crossings.
- AI Ground keeps a held pushback's ramp and alley clear, answering other taxi requests that would enter it with a STAND BY naming the push.
- With Local staffed, AI Ground crosses a runway that is neither listed active nor used for a takeoff or landing itself, once it is clear, without asking Local.

### Changed

- A departing pilot refuses or rejects only for traffic near enough to notice; a warning tells you when a takeoff roll begins with the runway not clear.
- A San Francisco scenario without its own active runways is offered the SOP's preferred configuration for the wind, such as landing 28 and departing 01.
- AI Ground sends a departure to Tower only once its last runway crossing is done, and the pilot stays on Ground's frequency until then.
- At San Francisco, AI Ground holds aircraft short of the west end while the 28s depart, asks AI Local, and releases each with RES.
- An IFR aircraft that goes around outside the pattern flies its OTG heading and altitude; a heading replaces the published missed approach.
- At SFO, general aviation and cargo arrivals with no stand in their remarks leave 28L to the right, at D, as they do on 28R.
- An arriving pilot asks Ground for the stand or parking area in the flight plan remarks when it is free.
- A pilot told GIVEWAY, alone or after a taxi, reads back "give way to" the traffic; one told BEHIND, or GIVEWAY before a command, still says "behind".

### Fixed

- CTOC takes back every unused line-up or takeoff clearance, also one waiting behind WAIT, a condition or a hold for release, and names it.
- HS of the departure runway and HOLD cancel a line-up or takeoff clearance not yet begun, where the pilot used to read back and go anyway.
- HOLD cancels a CTO, LUAW or RES still waiting behind WAIT or a condition.
- After CTOC, HS or HOLD in a solo session, the simulated Tower clears that aircraft again only once you give RES, LUAW, CTO or a new taxi.
- Saying "cancel line up and wait" takes the clearance back; it was heard as line up and wait.
- "Exit at" in Exit left and Exit right no longer lists exits too short to hold an aircraft clear of the runway.
- Push and taxi route previews use the airport's real runways, so the stops they draw match where the aircraft stops.
- CROSS of the runway an aircraft is held at ends a HOLD given there, and the aircraft crosses at once instead of reading it back and staying.
- HS given at a runway hold short takes back a crossing not yet begun, and RES no longer crosses that runway; only CROSS does.
- CROSS 1R HS 1L to an aircraft following another keeps both: it holds short of 1L, and later crosses 1R.
- In solo sessions, a VFR pilot at an untowered field who declines takeoff for traffic on the runway goes once it is free, instead of waiting forever.
- At an airport with no ground map, a pilot who declined takeoff while lined up now goes on your next CTO instead of staying put.
- Two YAAT programs starting at the same moment no longer fail on the data cache they share.
- Text typed with BM, NOTE and TIMER keeps the case you typed it in.
- The Bookmarks list shows each bookmark's whole text, and a timeline tick names every bookmark of its second.
- A pilot told to taxi while still leaving a runway no longer reads back a crossing of it that nobody gave.
- HS also takes back a CROSS of that runway given for later, with WAIT, BEHIND or AT, and a TAXI still waiting holds short of it too.
- After a 360 on a pattern exit's upwind or crosswind the aircraft keeps its departure climb, extension and offset instead of levelling at pattern altitude.
- After a 360 or S-turns on a pattern exit's final leg the aircraft resumes its exit heading and climb; an assigned speed survives the exit leg.
- A pilot at the hold line refuses a takeoff clearance, such as "unable, traffic on final", for traffic blocking the runway or coming toward it.
- In solo sessions, the tower's own takeoffs, released departures included, wait for earlier wakes and for aircraft cleared on the same or a crossing runway.
- AI Ground notices when its instruction fails after the pilot's reaction delay, and stops after three tries instead of repeating it.
- A PUSH now releases a HOLD on the aircraft, as TAXI does, so the tow no longer sits braked waiting for RES.

## v0.22.3-beta [2027/01/01]

### Highlights

- In solo sessions, two pilots calling at once block each other; answer with SAY AGAIN, BLOCKED or STBY to sort them out.
- "Hold at {point}…" on the map menu sends an aircraft into a real holding pattern, with its course, legs and turns drawn first.
- When a typed callsign matches several aircraft, Enter lists them and a number key picks the one you meant.
- Winds blow from their real direction, live weather follows each airport's own report, and arrivals hold the centreline in a crosswind.

### Added

- In solo sessions two pilots calling at once block each other: the student sees "(blocked)", and their check-in or request waits for the re-call.
- A blocked call is answered with SAY AGAIN to the callsign, BLOCKED to release every blocked pilot, or STBY with no aircraft selected to hold them.
- The ground view's For section offers "Behind {traffic}, then taxi…": the next destination you pick sends BEHIND {traffic} TAXI to it.
- The ground view's menu fades while it covers the taxi route you point at; the row under the mouse stays solid.
- In solo sessions, the pilot voice speaks only pilots on your own frequency; the terminal still shows every pilot's lines.
- An airport sidecar's `helipads` list builds named parking as helipads, so a map can keep ATCTrainer's parking type; the Airport Editor flags them.
- When a typed callsign matches several aircraft, Enter lists them above the command line; a number key, or arrows and Enter, picks one and sends.
- PUSHP also moves an aircraft stopped on a taxiway, or holding short of one, back past a point behind it; the answer names an aircraft close behind.
- The map menu's "Hold at {point}…" opens a flyout with course, legs, turns and a drawing, and sends a real holding pattern.
- HOLDP takes a fix-radial-distance, as in HOLDP OAK106035 286 1M R.
- In RPO sessions, IFR arrivals say when they near and pass their top of descent; the setting is on for CTR students and off for APP.

### Changed

- Speech and typed solo commands no longer use a language model; when the rules miss, the command box keeps the callsign and your words to correct.
- The legacy Whisper speech engine is gone; if you had picked it, YAAT uses the default speech model, which Settings > Speech downloads.
- YAAT no longer downloads or uses a language model for speech; one downloaded earlier stays in the LM-Kit folder in your user data, and you can delete it.
- The GPU runtime YAAT once downloaded for its old speech engine is deleted at startup; the one today's speech model uses stays.
- A new TAXI drops any CROSS not given in the same line.
- Auto-cross clears every crossing its setting covers, the landing runway's too, and releases aircraft already waiting at one; only HS still holds them.
- Auto-cross also takes an aircraft on FOLLOWG across each runway it covers; only HS holds it, for any runway of the airport, until CROSS, RES, TAXI or another lead.
- The scenario windows use one name for each field, and grayed controls say what they need.
- The Airport Editor lists a map's issues in plain words, naming the taxiway or runway, and its menus, tooltips and notices are reworded to match.
- TAXI is refused, naming the missing taxiway, when its first taxiway can only be reached by turning back over one the clearance leaves out.
- After landing, TAXI never clears a later crossing of that runway, even over the same hold line; in solo, TAXI from a hold short crosses nothing.
- In solo sessions, the session report says "Not graded", not an A, when you had traffic but gave no command and made no scope entry.
- On a taxi route back over the line it leaves a runway by, HS and CROSS {runway} mean the way back, and TAXI with CROSS reads the crossing back.
- On such a route the ground view's crossing choices, "Hold short of…" list and drawn routes also stop on the way back, not on the way out.
- Light aircraft add half the gust to their approach speed and nothing for headwind; helicopters add nothing; a variable wind's gust now counts.
- An aircraft following another goes around from final when its real approach speed, wind included, would keep closing on it.
- In Discord, an edited GitHub comment now updates in its thread, and a long one is split over several messages instead of cut off.
- Menus, buttons, tooltips and errors read in one style: sentence case, one name for each thing, and errors that say why and what to do.
- "Take control" of an aircraft is now "Assign self as RPO", and the map menu's "Hold at…" is now "Left 360s at…" or "Right 360s at…".
- Delete and clear questions name their action on the button, and a grayed button says what it needs.
- Solo training findings cite the current FAA Order JO 7110.65CC, in force since December 24, 2026.
- The Settings window reads in the same style and explains what each setting does; two settings that did nothing are gone.
- Load Scenario lists and loads only scenarios of ARTCCs you are authorized for, whatever room you are in; a scenario file from elsewhere is refused.
- "Download for offline use" is gone from Load Scenario, and Create room no longer asks for an ARTCC.
- Loading a recording into a room needs a mentor, training staff or an instructor, as loading a scenario does.
- With FIX on, a right-click within 12 pixels of a drawn fix takes that fix in the whole Radar menu, exactly where its label shows.
- Beacon codes come at random from the facility's own banks, a center's Internal or External by destination, and no two aircraft share one.

### Fixed

- In solo sessions, "request lower" no longer comes early for an "at or above" STAR altitude, and a CFIX that needs no descent no longer silences it.
- In CRC's ERAM data block, a climbing or descending aircraft keeps its arrow until it levels off, with no - or + flashing just before.
- In CRC's ERAM display, QU with a fix shows the amended route line, and keeps the filed SID or STAR from a fix on it.
- ERAM's controller list shows the Q and F prefixes for NCT and Fresno positions when you work ZOA, and other centers' TRACON letters likewise.
- A CRR group in ERAM takes more than four aircraft; one entry still takes up to four.
- PUSH, PUSHM, PUSHP and WARPG name a stored clearance they drop, and an arrival pushed back before its taxi call still makes it.
- The unsaved-changes question in the scenario windows says that discarding loses the edits; its No used to do so without saying it.
- A full scenario export says which of YAAT's own parts are in the file and which stay in the scenario sidecar; it used to call them all kept.
- TAXI onto a taxiway straight across a runway, such as TAXI F from D at OAK, crosses there instead of turning back.
- Aircraft can taxi to and from stands whose lead-in line splits off beside a neighbouring stand's, such as SFO E3T.
- In solo sessions, an arriving pilot no longer asks for a gate no taxi route reaches, or for one another arrival has already asked for.
- When a pilot turns out to be unable to follow an instruction they had read back, their request opens again and they call again.
- In solo sessions, a pilot told to change frequency makes no more calls to you, and takes none of your commands, while the change is pending.
- In solo sessions, a delayed or queued CT, MON or FCA is read back on the frequency it was given on, and your other pilots wait for it.
- A BEHIND {traffic} PUSH or FOLLOWG waits until the traffic has passed the push or follow path, instead of starting as headings cross.
- In solo sessions, the session report scores only the traffic you work and counts only your own commands, not a mentor's or an AI's.
- In solo sessions, IFR traffic a center student works is scored against 5 NM, not 3; pairs handed up by approach and growing are spared.
- RTIS, RTISF, FOLLOW and FOLLOWF naming the aircraft's own callsign are refused instead of sending the pilot looking for itself.
- In vStrips, a palm already resting on the racks when a pen stroke starts, or landing on the scrollbar during one, no longer scrolls them.
- Completing a callsign by typing in front of it, such as `asa` before `1225`, picks that aircraft, not the first match of the letters typed.
- Winds blow from their real direction, no longer turned by the magnetic variation; a direction typed into a weather layer is now true, like a METAR.
- In live weather, flight near an airport, approach speeds, the runway in use and re-issued METARs follow its own reported wind, not a center-wide average.
- In a crosswind, arrivals crab to hold the centreline, capture the glideslope and land, instead of drifting off and going around over the runway.
- A TAXI repeated while an aircraft crosses a runway keeps that crossing, and names it, until its tail is past the far hold line.
- Speech input takes "one zero thousand" as 10,000 feet, not 1,000, even when it is heard as "one zero zero zero".
- `CT` and `MON` take `TWR`, `GND`, `DEP`, `APP`, `CTR` or a radio name such as `OAKLAND TOWER`, and ask for the frequency when two positions fit.
- Speech input takes "contact" and "monitor" with a facility or frequency, "push onto alfa, face southwest" and "behind Delta 512, taxi via alfa".
- Speech input understands phrases it used to miss, such as "squawk V F R", "clear for the approach" and "push back face southeast".
- The ERAM Radar is drawn with true north up, as in CRC, instead of magnetic north; headings and bearings still read magnetic.
- In Discord, the thread of a closed report gets its check mark also when the title is long.

## v0.22.2-beta [2026/12/26]

### Highlights

- EXIT {runway} turns a landing aircraft off onto a crossing runway, and CROSS then takes it across the next hold bar.
- Ground aircraft stuck waiting for each other get one amber RPO line naming them, with a command to free them.
- The ERAM Radar matches CRC far more closely: data blocks, menus, NEXRAD precipitation and ERAM-worded refusals.
- Fix arguments name an airport by its ICAO id, such as KPAO; a bare PAO is refused unless a fix of that name is within 1 NM.

### Added

- EXIT {runway} turns a landing aircraft off onto a crossing runway on the ramp side, and it holds short of the next runway, as after a taxiway exit.
- The pilot refuses an EXIT {runway} it cannot fly with the runway reason: behind, does not cross, no room, or too late.
- EXIT {runway} to a LAHSO lander, stopped or rolling, turns it onto that runway; the hold-short still bars every other exit past it.
- After any runway exit, CROSS or CROSS {runway} taxis the aircraft along to the first runway hold bar ahead and across it.
- EXIT takes a bare runway number, such as EXIT 1, and the pilot asks which runway when parallels share the number.
- HS {runway} during the rollout, with or after an exit, is read back with the exit; the aircraft holds short there until a CROSS of that runway.
- Ground aircraft stopped waiting for each other now get one amber RPO line naming them, what each is doing, and a command to free them.
- Loading a scenario can use local airport map files in place of their vNAS maps, so a facility engineer can test a new layout without publishing it.
- Where two runways cross, each now has holding positions on its edge, so an aircraft taxiing along one holds short of the other.
- MON {position} tells a ground aircraft to monitor a position: the pilot reads it back, makes no check-in, and waits to be called.

### Changed

- Fix arguments name an airport by its ICAO id, such as KPAO; a bare PAO is refused unless a fix of that name lies within 1 NM.
- CON and CONTACT now hand an aircraft off like CT; consolidation is typed CONS and CONS+, and older recordings and saved settings are converted.

### Fixed

- With a ground aircraft selected, right-clicking another offers Follow and Give way to it only when the selected aircraft can take them.
- A radar-vectors SID departure keeps its heading after a CT to tower, ground or delivery, and joins its route 5 s after a CT or FCA to a radar position.
- A DCT, route or ODP fix naming a navaid the navdata no longer has, such as CCR, is refused instead of flying to the airport.
- A taxiing aircraft stopped beside a parked or held one now taxis away when its path leads clear, instead of waiting forever.
- An arrival back-taxiing on the runway after a forced rollout stops short now keeps the AI Tower from clearing a crossing until it has vacated.
- Load Live Weather now works in Honolulu (ZHN) scenarios, using the scenario's airport, and converts surface wind to magnetic correctly for Hawaii, Guam and Puerto Rico.
- Deleting an aircraft now removes its vTDLS entry, and TDLSDUMP clears an entry whose aircraft is already gone.
- Taxiers, followers and runway crossers no longer stop for a push or pull whose path they never meet; where paths meet, the waiting aircraft holds clear.
- A queued or delayed CT to a callsign two facilities share now resolves the same position after a snapshot restore or a delay as when it was issued.
- A pilot still waiting for pushback after a STAND BY now asks again briefly, "still waiting on pushback at gate S7", without repeating the ATIS.
- In vStrips, a palm resting on the racks during a pen stroke or a mouse drag no longer scrolls them.
- On an ERAM datablock, a handoff to a STARS position shows that position's id, formed as CRC does, instead of UNK.
- The ERAM Radar answers its own refusals in ERAM wording, such as NOT ADAPTED, FH FORMAT or FLID NOT STORED, instead of YAAT's English.
- The ERAM Radar's BRIGHT menu sets each brightness group on its own with CRC's defaults, and PR and UNP targets and history step separately.
- An ERAM full data block shows only the altitude on line 2, and the CID, airport letter and ground speed on line 3, as CRC does.
- The ERAM Radar starts at 300 NM centred on the ARTCC, as CRC does, and zooms out to 1300 NM.
- An ERAM full data block shows a point out as a yellow P or a white A above line 1, as CRC does.
- The ERAM Radar draws the room's NEXRAD precipitation under its maps, in CRC's ERAM colours.
- An ERAM data block no longer shows STARS's VFR star; DB FIELDS > SAT COMM shows CRC's SatComm star after a satcom-equipped callsign.
- The ERAM Radar draws Mode C intruder and reduced-separation targets with their own symbols, as CRC does.
- CRC's NEXRAD precipitation now shows in rooms with live weather, and clears at once when an authored weather preset is loaded.
- The ERAM Radar's WR, AR and codes-only QB entries fill the WX REPORT, ALTIM SET and CODE views, as in CRC.
- The ERAM Radar's FONT menu sizes FDB, LDB, RDB and LINE 4 text on their own, as CRC does, not by the STARS character size.
- The ERAM Radar's CHECK LISTS menu opens the ARTCC's position relief and emergency check lists in a Check List view, as CRC does.
- The ERAM Radar's ALT LIM menu and the QD entry set target and LDB altitude limits that hide targets and limited data blocks outside them, as CRC does.
- The ERAM Radar's RADAR FILTER items and CURSOR SIZE work as in CRC; targets with no Mode C stay hidden until ALL PRIM or SELECT BEACON brings them back.
- The ERAM Radar's WX button opens CRC's Weather menu, whose NX LVL picks the NEXRAD levels drawn, instead of toggling the STARS weather lines.
- A pushback tug turns through smooth arcs and stops exactly where its planned push ends, so a planned push no longer stalls short of a neighbour.
- A push held within 20 ft of its end beside any aircraft resting off a stand now finishes short there, not only beside one that finished its own push.
- A handoff to an ERAM center a CRC controller is working is no longer auto-accepted, and an unaccepted one raises the unaccepted-handoff alert.
- A stand given to an arrival during its landing rollout is no longer picked for a second arrival, by AI Ground or by that arrival's pilot.
- Where two ground aircraft meet, one order decides who waits in every case, and an aircraft crossing a runway clears it before taxiing traffic.
- In solo sessions, pilots handed to another position no longer hold up your frequency; each position's pilots take turns only with each other.
- Textual ODPs follow the FAA's current edition; at Buchanan Field (KCCR), runways 1L/R and 32L/R now refer to the CONCORD ONE departure.

## v0.22.1-beta [2026/12/21]

### Highlights

- A center position's ERAM Radar draws its GeoMaps, switched with MR, with GEOMAP filters and MAP BRIGHT brightness groups, as in CRC.
- During a Timeline Bar replay, a bubble on the Radar and Ground views shows each RPO or CRC command as it was issued.
- Every command reads an altitude the same way: one to three digits are hundreds of feet, four or more are feet.
- Scenario aircraft can carry an RPO note from the Scenario Editor, shown in YAAT only and importable from a CSV sheet.

### Fixed

- A center position's ERAM Radar draws its GeoMaps, not STARS maps, switched with MR, with GEOMAP filters and MAP BRIGHT brightness groups, as in CRC.
- The Radar's ERAM profile no longer draws range rings or offers range-ring controls, and its BRITE RINGS item now reads TOOLS.
- In CRC's ERAM controller list, another sector of your own center shows by its sector number, such as 14 instead of C14.
- Commands with an altitude below 1,000 ft, such as CM 005 or EXP 0550, now echo and replay at that altitude.
- A go-around refused beside a climb suggests a form that keeps the go-around's own heading, pattern or missed approach.
- With Run scenario strip moves off, the terminal says each scenario strip move it skipped.
- In vStrips, a finger that lands while a palm from a pen stroke still rests pans, pinches and drags nothing until every finger lifts.
- In vStrips, pressing Esc during a one-finger strip drag no longer lets a second finger drag a strip.
- vStrips pen ink keeps each stroke drawn until the server has it, so fast writing no longer flickers.
- A pen held on a printer-queue strip's text box in vStrips no longer opens the strip menu; bay strips still do.
- The PEN INK row of the vStrips strip menu no longer highlights or closes the menu; only a colour swatch acts.
- A STARS interfacility handoff to a neighbouring ARTCC's position on the scenario roster (Fresno to Bakersfield) now starts instead of showing ILL POS.
- ARWY accepts an airport whose id looks like a runway, such as ARWY D86 13 31, ARWY D86 D13 and ARWY D86 NONE.
- CVA takes its floor without the A after a runway, such as CVA 29R 025 or CVA 29R FAT 025.
- A pilot cleared for a visual approach from a base heading joins final directly, or says "unable, too high, request vectors" and holds the heading.
- The aircraft list's right-click menu acts on the clicked aircraft after switching tabs, instead of the one right-clicked before.
- During tape playback, CRC and vStrips entries that would change the room are refused with ROOM REPLAYING instead of discarding the rest of the tape.
- A user pulled into a room reads "Pulled into {room} by {instructor initials}" in the status bar; other automatic joins read "Joined {room}".

### Added

- VFR quick-command lists offer Draw route… beside Draw heading… to draw a route on the Radar; customised lists gain both once.
- In solo training at a radar position, a SID departure levelled below its heading or course leg's altitude asks once for higher: at once under a PDC hold, after a minute otherwise.
- During a Timeline Bar replay, a blue bubble at each aircraft on the Radar and Ground views shows each RPO or CRC command, track actions included; a toggle turns them off.
- The terminal lists each STARS track action and data-block edit from CRC or the Scope, such as a handoff or scratchpad, under the acting position.
- A scenario aircraft's RPO note from the Scenario Editor shows as its live note in YAAT at spawn, never in CRC; notes hold 64 characters.
- The Scenario Editor's Aircraft tab imports RPO notes from a CSV or TSV notes sheet and lists rows it could not use.
- When a member takes control of a replaying room, every member's terminal says who took control and at which second.
- A departure on a charted SID turns the published way onto its first direct-to fix, such as left to FESKO on KWMC FESKO1.

### Changed

- Every YAAT command reads an altitude the same way: one to three digits are hundreds of feet, four or more are feet, so LA 006 is 600 ft.
- TA and CRUISE take whole hundreds (TA 50 or TA 5000), and an LA above the aircraft's ceiling is refused when issued.

## v0.22.0-beta [2026/12/20]

### Highlights

- Pilots fly obstacle departures and VCOAs on the takeoff clearance (CTO ODP{rwy}, CTO VCOA{rwy}), offered in the Cleared for takeoff menu.
- A push beside a parked aircraft plans around it: an angled or longer push, waiting at the gate, or stopping before its wings or tail hit.
- vStrips works with a finger, a trackpad or a mouse: a Find button, long-press menus, pinch zoom and first-touch drags on touch-display Macs.
- Instructors and training staff can be pulled into a room as an RPO.

### Added

- A departure reaching an obstacle departure's crossing fix too low climbs in a hold there, and the pilot reports entering and leaving it.
- CTO VCOA{rwy} crosses the navaid or fix a VCOA names after the climb over the airport, and keeps a VCOA's published remain-within distance.
- A pilot cleared to climb above its type's ceiling answers "unable, maximum altitude" and the whole transmission is refused.
- CTO ODP{rwy} and VCOA{rwy} fly obstacle departures' speed limits, climb holds, MEA climbs, sector altitudes, airway intercepts, branches, gradients and turns, refusing unflyable types.
- A taxiing aircraft held by traffic under tow tells the RPO once: at once when the tow sits at its spot, after a minute otherwise.
- Unticking a favorite's "Show on bar", in its right-click edit menu or the Favorites Editor, keeps it in the Favorites Panel but off the bar.
- In vStrips, holding the left mouse button still on a strip or empty rack for half a second opens its menu, as a long-press does on touch.
- In vStrips, a tap or click on empty rack space clears the selected strip.
- A trackpad pinch over vStrips zooms the racks, as the two-finger pinch does on a touch screen.
- A Find button left of the vStrips zoom buttons opens the find bar, for touch screens without a keyboard.

### Fixed

- Pistons, turboprops and the H60 climb more slowly as they get higher and level off at their service ceiling.
- A climb via levels at a filed single or block altitude below the SID's top; above, fix-qualified and OTP filings and amendments never cap it.
- Instructors and training staff can now be pulled into a room as an RPO, listed as "(instructor)" in the lobby; a refused pull says why.
- TAXI after a push beside a parked aircraft no longer holds the aircraft for good when its turn about keeps clear of it.
- A tow or push now stops for a parked aircraft beside or behind it that its wings or tail would hit, not only one ahead.
- A taxiing aircraft whose turn would pass too close to an aircraft under tow holds before the turn and lets the tow finish first.
- A bare PUSH that no straight push clears now tries a push angled up to 8° from the stand, read back as "Push back angled 6° left".
- A push with an aircraft in its path now waits at the gate, reads "waiting to push", and starts once the path clears.
- A plain PUSH beside a parked aircraft pushes further back when that clears the taxi-out turn it will fly, else notes "(taxi out blocked by …)".
- TAXI after a push beside a parked aircraft no longer reports the taxiway unreachable when it can start from another nearby point.
- A push stuck beside an aircraft that finished its own push now finishes short near its end, or holds with a notice until that aircraft leaves.
- vStrips on a touch-display Mac drags a strip from the first touch instead of needing a tap on it first.
- A vertical mouse wheel or trackpad swipe over vStrips racks that only overflow sideways now scrolls them sideways.
- vStrips pen ink keeps a stroke from a pen that does not report its tip as held.
- On a touch-display Mac, dragging a datablock, the RUNDOWN list or a favorite, and the Airport Editor's Space pan no longer stop at the first move.
- Dragging a favorite on the favorites bar to reorder it works again.
- Airways published in several pieces, like V23 near Red Bluff or V20 and V35 in Washington, now expand in routes and work with JAWY.

## v0.21.6-beta [2026/12/16]

### Highlights

- Queued commands show what they are waiting on, with a live countdown for timers.
- Favorites can hold fields you fill in from the command box before sending.
- The EuroScope tag shows the next fix with a list of fixes to send a direct to, and point outs waiting for an answer.
- "Draw heading…" lets you pick a heading on the Radar with a turn preview.

### Added

- Each queued command shows what it waits on in the Aircraft List, the Scope's queue badge, RPO QUEUE and SHOWAT, with a live countdown for timers in the first three.
- A favorite can hold fields such as &alt: clicking it loads the command box, Tab steps through the fields, and Enter sends once they are filled.
- The EuroScope tag shows the aircraft's next fix after its destination; clicking it opens a COPX list whose fixes send a direct.
- The EuroScope tag shows a point out waiting for an answer as a yellow last line, "PO 1M>2N", naming the sectors it is from and to.
- In commands, macros and favorites, &rte and &nav (or &rte1, &nav1) stand for filed or remaining route fixes; a waiting part picks &nav when it runs.
- "Draw heading…" in the aircraft menu and quick commands starts a heading on the Radar with a turn preview; click to send it.

### Changed

- A part behind DCT or CFIX, such as "DCT SUNOL; CM 100", starts when the aircraft reaches the last fix you typed, not at the end of the route.
- CVIA and DVIA cancel a speed still waiting for a fix, with a warning, as they cancel a speed in force; "DVIA SPD 210" restates one.
- The Push back to… menu opens at once; a push that a parked aircraft blocks turns grey, with the reason, once it is checked.

### Fixed

- RTIS with a clock position, such as "RTIS 3 5 N C172", is sent as typed even when live callsigns contain that number.
- An aircraft's solo debrief note names its current top finding when a longer-running one overtakes it.
- Loading a centre scenario that names no airport no longer opens an Active Runways prompt that can only be cancelled.
- Dropping a blank strip into another vStrips rack moves it, with its text and ink, instead of leaving a copy behind.
- TAXI follows each taxiway as drawn at airports such as ATL, LAX, MDW and SEA, and holds short on both names of a shared taxiway.
- A scenario's ARWY trigger set for after the start now changes the room's active runways at its time, and again after a restart.
- CRC aliases no longer go missing when Settings is applied while they are still loading.
- A direct to a fix inside the filed SID, STAR or airway is accepted without DCTF and keeps the rest of the filed route.
- Once an approach is cleared, DCT takes the fixes of its missed approach without DCTF.
- With the pilot-reaction delay on, a new command cancels an older AT or WAIT on the same axis when sent, as without the delay.
- A bare CTO or LUAW while holding short of a runway the aircraft only crosses is refused instead of using that runway.
- Departures on SIDs at airports such as Denver, Atlanta and Burbank level at the published initial altitude instead of climbing to their filed cruise.
- A heading or direct that replaces a direct drops what was queued behind it, naming each item, instead of starting its climb or descent.
- With the pilot-reaction delay on, FHN, CMN and SPDN are no longer undone by an older command still in its delay.
- EXP with an altitude cancels a pending WAIT climb or descent, as CM does.
- A direct to the fix where a STAR transition or airway starts flies all of it, and DCTF with a crossing keeps the filed route.
- A direct onto the filed STAR flies its published speeds without a descend via, as OC does.
- Arrivals spawned on a STAR fly the speeds and crossings of the transition they join, and start no lower than its first crossing.
- A TAXI given at or just short of a runway holds short of it until CROSS, instead of crossing it uncleared.
- An altitude given with a pattern entry, such as "ERD 28R, CM 015", is flown on the entry instead of being dropped.
- CTOPP with a direct or a heading departs on it instead of dropping it and hovering.
- A queued "PUSH; FH 270, TAXI B3" is refused with a warning when the push ends instead of waiting forever.
- "TAXI B W 30; CROSS 28R" clears the crossing at once, as "TAXI B W 30 CROSS 28R" does, instead of stopping at the bar first.
- A PUSH past a parked aircraft is planned round it, passes as close as 10 ft, or is refused naming it, where it used to stop mid-push, including the pushes AI Ground gives; a push planned with almost no room to spare can still stop.
- PUSH to a spot, stand or taxiway past an aircraft holding after its own push is accepted and waits, instead of being refused.
- A TAXI off a gate whose turn a parked aircraft blocks says so, waits nose-in until it has left, and can be replaced by a PUSH.

## v0.21.5-beta [2026/12/14]

### Highlights

- Pattern entries and CVA take a downwind width and an "at or above" altitude, such as "ERD 29R 3 A025"; CNCLALT cancels the altitude.
- Go-arounds fly the published missed approach as charted: along the final to the missed approach point, turning as coded, over fly-over fixes.
- The Radar adds CRC's LLL, RR, WX and PREF keys, Home and Ctrl+F6, with STARS middle click and ERAM target clicks working as in CRC.
- Browser vStrips and vTDLS keep their room and strips across a dropped connection.

### Added

- ERD and ELD take an optional downwind width after the runway, such as "ERD 29R 3", for that circuit only, read back as "three mile downwind".
- Pattern entries and CVA take an "at or above" altitude after the runway, such as "ERD 29R A025"; the aircraft stays at or above it until cancelled.
- CNCLALT cancels that restriction, as do CM, DM, a landing clearance or a go-around; left in place, the pilot asks lower once, then goes around.
- The Radar adds CRC's LLL, RR, WX and PREF prompt keys, Home for .CONTACTME, Ctrl+F6 for .FP, and ERAM QD and WR.
- "CTO, TLDCT SUNOL" and "CTO, TRDCT SUNOL" clear for takeoff with the turn and direct as the departure, as "CTO TLDCT SUNOL" does.
- Issuing a CAPP on a vector steeper than 7110.65 allows shows a terminal warning with the cut and the limit.
- Hold short (HS) works on a FOLLOWG follower as a limit on the follow: it holds there, and CROSS or RES resumes the follow.

### Changed

- On the Radar, a STARS middle click with an entry acts as a left click, an ERAM target click with an empty preview inserts its callsign, and a right drag from a track pans.
- On the Radar, only a key press starts STARS key commands such as MIN, MF and INIT, shown with CRC's prompt; typed words start nothing.
- ELB and ERB take a final distance only after the runway, such as "ELB 28R 3"; a lone number such as "ELB 4" is a runway.
- GA is never refused for position: outside the final approach fix the aircraft flies present heading and climbs to at least 2,000 ft above the field.
- Any go-around inside the final approach fix while off the course joins it before the published missed approach; a GA altitude under 500 ft above the airport is refused.
- Approach types come from the CIFP data: RNP, localizer back course and circling approaches show and read back their real type, and RNAV shorthand prefers RNAV (GPS).
- APPS lists each approach by its spoken name with its id, such as "ILS runway 30 (I30)", and SEAPP names the published approach.
- A go-around on a published missed approach tracks the final approach course to the missed approach point before turning, and an ILS go-around waits for the runway threshold.
- A missed approach whose first leg goes to a fix turns toward it at the missed approach point once 400 ft above the field, climbing on, instead of flying runway heading to the full altitude.
- A go-around with only an altitude keeps the published missed approach on every approach that has one, levelling at that altitude.
- A missed approach turns each leg the way the procedure codes it, the long way round when coded, flying over a fix before a turn of 170° or more, instead of always taking the shorter turn.
- ASDE-X counts a landing aircraft as a runway user until it slows below 60 kt, matching vNAS; departures still count from 50 kt.
- ASDE-X raises one OPP DIR LANDER, under one alert id, for an arrival against an aircraft rolling toward it near its own runway end, matching vNAS.
- A CAPP on a radar vector holds its heading to the final, flying any crossing ahead; a cut over 30° overshoots, reported once, then corrects back.

### Fixed

- A visual approach that enters the pattern keeps its 2,000 ft AGL circuit through MLT, MRT, EXT and PS on the same runway.
- In the CRC Controller List, another facility's STARS positions show your facility's handoff number before their TCP, such as 11M for NCT from FAT.
- Browser vStrips and vTDLS keep their room and strips across a dropped connection, remember the chosen bay, and say when the session has expired.
- Closing, deactivating or disconnecting a CRC position drops the consolidation (CON) overrides naming its sector, unless another controller still works that sector.
- STARS ATPA cones honour the approach volume's altitude floor and ceiling, so aircraft above or below the volume get no cone.
- In STARS, typing a callsign and slewing a target with no flight plan files a VFR plan and starts the track, as vNAS does.
- In STARS, slewing a typed runway such as 29L sets scratchpad 1 instead of ILL POS; only a digit plus letter, like 2B, hands off.
- DCT, TLDCT, TRDCT and ADCT to a fix on the filed route are no longer refused for the route fixes chained after it, such as a filed STAR's.
- A vectored approach intercept still closing on the course no longer gives up after a fixed 3 minutes.
- PUSH onto a taxiway that ends short of the push, such as Oakland stand 24 PUSH TE FACE S, pushes back, turns near the taxiway and pulls onto its end.
- The approach report grades the glideslope at the final approach fix on an offset final course, and at the new runway after a sidestep before the fix.
- A wildcard taxi such as "@2*" and a gate-area taxi pick any free stand of the aircraft's design group, so tightly spaced stands like Oakland's take their usual airliners.
- Speed adjustments on final stop at the final approach fix when it is closer than 5 NM, as 7110.65 5-7-1 says, for SPD, crossing speeds and auto-cancel alike.
- A visual approach cleared past its join point flies the pattern, or joins on its own heading when that meets the final in time, instead of flying back to a join point behind it.
- A queued or conditional block whose first command the aircraft cannot take when it fires is refused with the live warning, and the rest is discarded.
- Re-issuing the same visual approach clearance while pilot reaction delay is on keeps pending WAIT commands, as it does without the delay.
- Report field in sight (RFIS) works with the field overhead, abeam or up to 150° off the nose, and close in at any bearing.
- A visual approach cleared from an assigned heading holds that heading until it meets the final at any angle, turning straight in only when already lined up.
- A hold with an altitude command after it in the same block, such as "HOLDP SUNOL 184 R, DM 150", flies the leg that altitude needs, as drawn.
- The approach report's separation is measured only to arrivals still on final, not to aircraft that already landed, went around or left.
- A final approach that starts close in flies the wind-corrected approach speed, and a follower whose lead lands no longer speeds up on the intercept.
- A PUSHP past a taxiway ends lined up on its centreline even where the drawn layout leaves a short stub edge at the stop.
- A go-around with a climb in the same block, such as "CM 050, GA" inside the final approach fix, flies one go-around at that altitude.
- A missed approach climbs to its final holding altitude, holding under an earlier at-or-below altitude until that fix, instead of stopping at the first fix's altitude.
- Published missed approaches fly VI/CI legs to the intercept and VM/FM legs until vectored, and no longer turn back on an FA leg.
- Aircraft on an approach or missed approach fly over a fix the procedure publishes as fly-over before turning, instead of turning up to 0.6 NM short of it.
- A go-around holds a published CA or FA missed-approach course in a crosswind instead of drifting off it before the turn.
- After a rewind or a recording restore mid-approach, a go-around flies the published missed approach again.
- A scenario's scripted PUSHP that falls due during a running tow beside a held TAXI now waits for the tow to end, like other scripted commands.
- An aircraft spawned on the runway shows its departure runway in the Info column and flies its SID's runway transition.

## v0.21.4-beta [2026/12/11]

### Highlights

- In vStrips, write on strips with a pen in four colours, synced to every client showing the strip.
- The browser vStrips and vTDLS apps work on touch tablets: press and hold for menus, drag strips, two fingers pan and pinch zoom.
- Auto go-around is three checkboxes (Runway occupied, Traffic spacing, Approach quality), and arrivals no longer go around for an occupant that clears in time.
- Hold short (HS) works on aircraft holding in position, after exit or after pushback.

### Added

- Hold short of works on aircraft holding in position, after exit or after pushback; an HS typed before its TAXI is refused with a hint.
- Settings import and export carry the YAAT Scope's pref sets and saved views, merging pref sets by name, and an open Scope picks up its imported view at once.
- In vStrips, a pen writes ink on any strip in four colours picked from the strip menu, synced to every client showing the strip.
- In vStrips on a touch tablet, two fingers pan the racks and pinch the bay zoom anywhere, strips included; the browser remembers the zoom.
- The browser vStrips and vTDLS apps work on a touch tablet: press and hold opens menus, and a strip drags after a short move.
- A "Run scenario strip moves" setting lets the instructor turn off scenario-scripted strip pushes and push strips by hand; typed and CRC moves still work.
- The Aircraft List has an Age column, and a live-traffic aircraft's right-click menu shows when it last updated, e.g. "Last update 25 s ago (ASDE-X)".

### Changed

- Auto go-around is now three checkboxes, Runway occupied, Traffic spacing and Approach quality, each turning off its go-arounds, simulated towers included.
- The pilot lens heading arrow follows the aircraft's own turn as an arc, at the rate it actually turns, then points along the new heading.
- STARS conflict alerts show only to the facility owning one of the aircraft and its child facilities, follow handoffs, and unowned pairs show to nobody, the instructor's Scope included.
- Live-traffic aircraft with unknown flight rules show "UNK" and get no MSAW or STARS CA; ASSUME seeds them VFR, or IFR from FL180.
- Unowned live-traffic aircraft with unknown rules, or no flight plan on a non-VFR code, draw unlinked and stay ERAM Mode C intruders; feed flight rules show even without other plan data.
- Live-traffic aircraft that stop updating stay in landing and line-up warnings, marked coasting; ASDE-X targets now coast after 45 seconds.

### Fixed

- A CTO MSO readback says "straight-out departure"; MRH and RH keep "fly runway heading", whatever the flight rules.
- SALT inside an at-or-below altitude band answers the present altitude after the readback, never reading back "say altitude"; VALT and "verify altitude" work too.
- In solo sessions the pilot no longer speaks instructor hints such as "Traffic not in sight — issue RTIS first"; they show in the terminal only.
- A student on a tower position with no STARS TCP now gets its own top row, and its facility first, in the Initiate handoff and Point out flyouts.
- In a solo room, instructors see the traffic's callsign in pilot readbacks, such as "follow N2468K"; the student still sees "follow the traffic".
- An aircraft on an approach keeps its ATC-assigned speed past a fix with a published speed limit; a controller crossing speed there is still flown.
- On a computer set to a language that writes decimals with a comma, pilot readbacks, command responses and range lines use a decimal point, and clocks a colon.
- Line up and wait and takeoff readbacks name a downfield intersection ("runway 1R at M"); bars at runway's full-length entrance are no longer called intersections.
- Arrivals no longer go around for an occupant that clears the runway in time; a moving occupant is judged at about 100 ft.
- A departure on a SID with a radar-vector segment checks in "climbing to" its cleared altitude, not "climbing via", unless climb via was issued.
- S-turns (MLS, MRS) given on an approach before the final approach fix are flown at approach speed, then the approach resumes at the next fix.
- A missed approach starting with a climb-to-altitude leg (SFO ILS 19L) turns at that altitude once past the missed approach point.
- A YAAT Scope pref-set or saved-state file that holds something this build cannot read is copied to a `.bak` before YAAT saves over it.
- The pilot lens draws a published restriction not yet in force at full brightness with a dashed underline, so it stays readable at low LENS brightness.
- A mistyped `.scope` or `.view` command shows its usage or refusal in red on the Scope entry.
- The Scope entry's dialect label updates as soon as the selected track's owner changes between STARS and ERAM, without a keystroke.
- Zooming the Scope out with the mouse wheel stops at 256 NM without sliding the map, and the range readout matches the picture.
- Clicking a Scope view card's close or dock button no longer takes typing away from the Scope entry.
- A touch or pen drag on a Scope, ERAM or DCB bar tile no longer pans the bar or drops the tile's press; the bars scroll by their chevrons.
- A Scope aircraft menu, tag field menu or flyout closes when its aircraft is deleted or the traffic is cleared.
- Show nav route draws a SID's heading-to-manual leg from the aircraft and nothing past it, and the present heading once a route ends.
- The ERAM clear-weather mark in Scope entries and popups draws as a circle, not a lowercase o; mono text now uses its intended JetBrains Mono.
- A live-traffic surface target that ASDE-X labels with another flight's callsign takes the radar's callsign when the two positions agree, instead of becoming a phantom.
- After a rewind or replay, the session settings show the scenario's own auto-delete override instead of a stale room setting.
- In solo sessions, a low approach past the threshold at a rewind or restore still sets the wake spacing for the arrival behind it.
- A recording saved from a Test in Room session reloads with that scenario's own airport settings, not the bundled ones.
- ASDE-X no longer raises RWY OCCUPIED for an aircraft lining up or crossing behind a departure or lander already past it.
- ASDE-X alerts sound only at positions with the alerted runway end enabled, as vNAS does, not at the opposite end's positions too.
- Pilots read back an aerial refueling clearance in an anchor, and a VR or SR route entry, in the same words as the controller's instruction.
- Pilots read back DEPART instructions; for a fix off the route both the response and readback name it twice: "proceed direct SUNOL, depart SUNOL heading 270".
- After a wake turbulence caution, the pilot answers "roger" with its callsign instead of repeating the caution.
- When two instructions in one transmission each build their own readback, the pilot reads back both, so a PA beside OC states the altitude.
- Holding aircraft track the inbound course with wind correction and turn at the fix, instead of flying direct to it and turning half a mile early.
- A hold's maximum speed comes from the lower of the present and holding altitudes, so an arrival descending into a hold slows to that band.

## v0.21.3-beta [2026/12/10]

### Fixed

- A scenario route of FRDs off a VOR, such as `SFO145002`, loads as filed instead of being replaced by the SID named after the VOR.
- Scenario presets and typed strip commands accept a bay without its facility, such as `STRIP Local`, filing the strip into the student's own bay.

## v0.21.2-beta [2026/12/07]

### Highlights

- ERAM Radar: Ctrl+Shift+D steps through CRC's declutter levels.
- Pilot readbacks and command responses now use the same words, with new readbacks for HOLDP, descend via, and radial and airway joins.
- Aircraft keep to 200 knots near Class C and towered Class D airports, and unexpedited descents follow a realistic angle.
- The Radar and Ground views show the Zulu time and the scenario's elapsed time.

### Added

- ERAM Radar: Ctrl+Shift+D steps CRC's declutter levels, hiding the toolbar, then CRR, then the entry and clock; `.scope declutter 0-3` sets it.
- The pilot reads back HOLDP, descend via, radial and airway joins, JFAC and RWY, and their responses use the same words.
- The Radar and Ground views show the real-world Zulu time and the scenario's elapsed time on one line above the weather, e.g. "1523/41  +00:42:17".
- The EuroScope tag shows the ATPA in-trail distance at the end of its altitude line while ATPA DIST is on.
- Aircraft keep to 200 knots at or below 2,500 ft within 4 NM of Class C and towered Class D airports unless ATC assigns more.
- CTO with a direct in the same transmission flies the direct at the departure turn, or after a pattern exit; conflicting departures are refused.
- HOLDP takes EFC HHMM or EFC +minutes; the pilot reads back the expect-further-clearance time and stays in the hold.

### Changed

- A CFIX under a climb or descend via changes only that fix's crossing and keeps the via; one needing a climb under a descend via is refused.
- In a procedure turn an SPD above 200 knots is refused "unable, procedure turn", while SPDN and SPEEDF are flown.
- CAPP direct to a final approach fix that is not an IAF is refused when the turn onto final exceeds 90 degrees; CAPPF flies it.
- Live-traffic aircraft you take control of at cruise Mach slow for published SID and STAR fix speeds; a Mach you assign still overrides them.
- Takeoff and line-up responses follow the pilot's readback: "Cleared for immediate takeoff", "…, without delay", and "Cancel takeoff clearance (hold in position, Runway 28R)".
- Approach clearance responses follow the pilot's readback, such as "Cleared ILS runway 28R approach (forced)" and visual clearances that name the traffic side.
- Ground command responses follow the pilot's readback, such as "Cross runway 28R", "Hold short of runway 28R", "Exit left V" and "Continue taxi (past B)".
- The aircraft list's Info column uses plain wording and shows a departure's intentions through takeoff and every circuit leg, such as "Final 28R, closed traffic".
- Pattern command responses use the pilot's readback wording, such as "Enter left downwind (Runway 28L)" and "Hold present position, left turns"; terminal readbacks show 360s and 270s as digits.
- The main window's menu headers sit closer together.
- CM or DM to the altitude the aircraft is already at reads back and responds "Maintain 5000" instead of "Climb and maintain 5000".
- The RPO Class B warning reads "present course enters the SFO Class B" or "cleared path enters" instead of naming a pattern leg such as Upwind.
- ELB/ERB too close for base, or given a distance below the aircraft's minimum, is refused naming the minimum and the command to use, such as "ERB 28R 1".
- The Scenario Editor's Aircraft tab uses YAATEdit's layout again: the aircraft list across the top and the selected aircraft's fields across the page below it.
- A room left with only vStrips or vTDLS tabs open pauses and closes 5 minutes after the last YAAT or CRC client leaves; the tabs are told why.
- Command responses and the queue and history views use the pilot's readback wording, such as "Maintain 250 knots", "Expect ILS runway 28R approach" and "Cleared through Bravo airspace".
- A transmission whose later command the aircraft's new phase rejects is refused whole; a direct given with CTO is dropped with a warning if its takeoff is cancelled.
- F-15, F-16, F/A-18 (type F18) and F-22 departures hold on the runway for an 8-second run-up before releasing brakes, and never take a rolling takeoff.
- Recordings made before this version that delete a queued BLANK by its id replay with that blank strip left in place.
- A loaded recording's terminal shows only the lines playback has reached; later lines appear as playback reaches them and leave on Take Control.
- Descents not expedited, and outside the pattern and final approach, are no steeper than 4° (5° for turboprops), and descents catching up to a crossing no steeper than 6° (7°).

### Fixed

- TG with a runway other than the one the aircraft is established for is refused, as CLAND is, instead of touching down on its assigned runway.
- The speed menu of an aircraft with no flight plan lists its own type's speeds instead of 150-350 knots.
- STARS MF Y follows the slew: with a track slewed the word is its scratchpad text; with none it names an aircraft, else NO TRK.
- GIVEWAY to traffic that is just starting to taxi holds until it has passed; a pilot held behind stopped traffic asks for instructions after 30 seconds.
- A bare stand in an arrival's remarks, such as "/V/ C3" in S1-SFO-3, now gives its Ground View gate and TTP target when the airport has that stand.
- A runway start due while its runway is occupied waits and spawns once it is clear, one per runway at a time, at load too.
- A rewound or restored session continues runway crossings exactly as the original run did, instead of briefly letting nearby traffic through.
- RES to an aircraft held with HOLD at a runway hold short now releases the hold, so it crosses instead of sitting frozen.
- Aircraft cleared to hold slow to the holding speed 3 minutes before the fix and keep a slower assigned speed.
- After a LAHSO hold on a CLANDF rollout, CROSS lets the aircraft exit where it can join the TAXI given on the rollout instead of dropping it.
- A taxiing aircraft that nearly stops at a corner no longer swings wide past its taxiway centreline as it speeds back up.
- PRA 0 clears the pilot-reported altitude instead of being refused, so a STARS 000 entry from CRC clears it too.
- A taxiing aircraft no longer keeps every applied ground command, such as a CROSS, in its command queue for the rest of the taxi.
- A refused ELB, ERB, ELD, ERD or EF naming another runway no longer switches the aircraft to that runway.
- Aircraft holding short of a runway stop with the nose behind the hold line even when off the taxiway centreline, and stop at once if already past it.
- An IFR arrival leaving a hold or a cancelled approach keeps its arrival quick commands, such as Expect approach, instead of the enroute set.
- ADD with an aircraft type and no airline now picks an airline that flies that type, preferring the airport's own carriers.
- Save As in the Arrival Generators editor saves into the room's loaded scenario whoever loaded it, and refuses if that scenario changed since the editor opened.
- A scenario load's progress table no longer shows an earlier, superseded load's progress.
- An instrument approach whose missed approach point is the runway now takes its minimums as 200 ft above the threshold for the no-landing-clearance warning and go-around.
- A WARP queued behind a pushback now applies when the push ends instead of waiting in the queue forever.
- An aircraft reaching the procedure-turn distance limit on the outbound leg now turns back on the manoeuvring side and joins the inbound course.
- A queued or preset BLANK that fires again after a rewind no longer stacks a second blank strip.
- Procedure-turn, hold and final approach courses use their navaid's own magnetic variation, so approaches like KDNV ILS 21 and KMFD NDB 32 fly the charted course.
- A CRC command from a cab position sharing the student's TCP, such as OAK_GND beside an OAK_TWR student, now acts and replays as that position.
- A recorded REL with an interval replays with the same spacing instead of 60 times longer.
- A taxi route preview for an aircraft already holding at a runway bar keeps that hold-short bar.
- After a rewind, every client shows the weather in force at the rewound time, and a restart keeps it.
- Pilots read back SPD 250+, SPD 250- and go-arounds as issued, and say climb or descend by their actual altitude.
- A refused CROSS with a hold short (CROSS 28L HS K) leaves the runway uncleared instead of half-applying.
- Bare CROSS releases the next hold short along the route, not one farther on that was added later.
- An aircraft whose transponder is Off shows as a primary target with no code or altitude on ERAM, STARS and ASDE-X, as Standby does.

## v0.21.1-beta [2026/12/05]

### Highlights

- STARS and ERAM Radar keys work as in CRC: function-key entries, DCB shortcuts, caret editing and hold-to-show readouts.
- Settings → Appearance adds Light and Match system themes beside Dark (by Ethan M., GitHub braukStauter).
- PUSHP pushes an aircraft back along a taxiway past a point, and PA holds the present altitude.
- A DCT on a cleared or missed approach keeps the clearance and flies the published altitudes.

### Added

- PA, or CM PA, tells an airborne aircraft to maintain its present altitude, rounded to the nearest 100 ft in its direction of travel.
- FH PH works the same as FPH, fly present heading.
- Handoffs between two sectors the student does not work auto-accept after 5 seconds, even with auto-accept off, unless a CRC controller receives them.
- Handoffs to the student's position never auto-accept, whatever the auto-accept settings.
- The auto-accept settings say they govern the student's outgoing handoffs.
- The Scenario Editor's strip checks warn when an aircraft's spawn bay is unavailable to the student position or unused because no strip prints at spawn.
- The Radar View's Ctrl+hover label lists the sector slices over the point with their facility, highlighting the hovered aircraft's slice.
- On STARS, End starts a MIN entry; on Mixed, the STARS function keys and End work unless an ERAM-owned track is selected.
- On ERAM, F1-F9, Shift+F1 and Shift+F8 start their CRC entries (QF, QP, QT, QX, QZ, QU, QL, QQ, QB, DM, QR).
- On ERAM, Ctrl+Del clears the response, PgUp/PgDn step the vector length, Ctrl+Shift+B resets brightness and Ctrl+Shift+O turns range data blocks.
- On ERAM, the entry caret moves with Left/Right and Ctrl+PgUp/PgDn, and Ins toggles insert; typing overstrikes by default, as in CRC.
- On STARS, F9 starts a VP entry filing a VFR plan, and F6 a DA entry filing flight data, each showing CRC's two-line readout.
- On STARS, F13 and Shift+F3 start a CO coordination entry; the T, TE and TI list-title toggles are accepted with no effect.
- On STARS, F2 starts an RP track reposition: type a FLID then click a track, or click a track then the map or a second track.
- On STARS, holding F1 shows beacon codes in place of callsigns with full data blocks; on ERAM, holding F10 shows aircraft types on line 4.
- In the Radar View, a settable dialect key (default Ctrl+backtick) types the STARS Δ or the ERAM clear-weather marker; Ctrl+Shift+T no longer toggles always-on-top.
- On STARS, Ctrl+F1-F11 and Ins work the DCB as in CRC (Ctrl+F2, a map number, Enter toggles a video map), and typed MAPS entries toggle maps.
- PUSHP {taxiway} {point} {facing} pushes an aircraft back along a taxiway and past a point, stopping with the whole airframe clear of it.
- EuroScope datablocks show the owning sector after the callsign, with the flashing handoff target beside it; clicking either opens the handoff popup.
- Settings → Appearance offers Dark, Light and Match system themes, plus a TDLS theme that follows the app theme by default (by Ethan M., GitHub braukStauter).

### Changed

- In a STARS Radar, a typed DA is CRC's flight data entry; YAAT's abbreviated flight plan command takes `$DA` there.
- Menus, fonts and padding share one themed style, with 22 px menu rows and a restyled aircraft menu header (by Ethan M., GitHub braukStauter).

### Fixed

- Taxiing aircraft finishing a turn no longer swing past the new centreline, such as when lining up on KSFO 28L from F.
- Aircraft stopping at a hold line no longer lean toward the turn beyond it.
- A DCT along the published approach course keeps the aircraft descending by the published altitudes; off it, the assigned altitude is held to the fix.
- On an approach, aircraft descend to meet at-or-below, window and mandatory altitudes by their fix through the FAF, instead of treating them as floors.
- A DCT on a cleared approach to a fix on another transition, or to one a JAPP trimmed off, keeps the approach clearance.
- A DCT from a vectored approach intercept to a fix of the cleared procedure keeps the clearance, flying its hold-in-lieu or procedure turn there.
- A multi-fix DCT on a cleared approach keeps the clearance when its last fix is on the procedure, flying the earlier fixes first.
- A DCT to any missed-approach fix, ahead or already flown, or a multi-fix DCT ending on one, keeps the missed approach and its hold.
- On a missed approach, aircraft climb to the highest published missed altitude, or the assigned one, instead of levelling at the first fix's; above it they hold their altitude.
- In a missed-approach hold, DCT to the hold fix from the outbound side re-enters the hold, and a crossing at the hold fix keeps the hold.
- Before the missed approach point, a lone DCT to the missed-approach holding fix cancels the approach and holds there as charted.
- Cancelling a go-around warns "missed approach cancelled" when the published missed follows it, else "go-around cancelled".
- A DCT or DCTF with a crossing keeps the approach clearance, on the final too; inside the FAF a crossing off the path reads back unable.
- A crossing the pilot cannot fly, below the published minimum or at an unflyable speed, is read back as unable and changes nothing.
- A procedure turn flown first holds the assigned or present altitude to its fix, then flies the turn's minimum until established inbound.
- The Airport Editor's property panel shows every runway property, so a missing one can be added, and an empty box clears an optional one.
- Preferred routes and filed cruise altitudes pick TEC class letters by the aircraft's cruise speed, so a slow turboprop like a C208 files the Q altitude.
- Navdata routes never begin or end a procedure at a VFR waypoint, whatever the equipment suffix.
- A route composer click within 0.1 NM of a fix writes that fix, even where the map does not draw it.
- The flight strip editor no longer treats an aircraft the scenario cannot load as an arrival.
- The Scenario Editor no longer warns about an aircraft type that YAAT flies as a similar type.
- The Radar View's SSA shows the real-world UTC time and keeps running while the scenario is paused.
- Taxiing aircraft keep taxi speed through gentle curves like KSFO's L-F connector and B1 S-bend, tracking bends within 5 ft of the centreline instead of cutting them.
- Landing aircraft turn off onto high-speed exits like KSFO 28R's T at exit speed, and one held on its exit stops short of the next runway's bar.
- A queued or conditional DCT that no longer keeps the cleared approach cancels it when it fires, as a typed one does, instead of doing nothing.
- The Scenario Editor asks about an ARTCC the server stopped listing only after any open question, never again once kept, and never downloads it twice.
- A save that lands during a Scenario Editor export keeps the copy marked Unexported, and a zip carries the YAAT-only settings it exported.
- A Scenario Editor copy with no unsaved edits shows an import that replaced it while it was opening, instead of the older text.
- Discard at a Scenario Editor ARTCC switch drops the edits only when the switch happens, and asks again if the copy changed meanwhile.
- A Scenario Editor unsaved-changes question answered after an import reloaded the copy is judged again over what is open, and Cancel always stops.
- An A380 rolls like a loaded long-haul jet, rotating at 150 kt and lifting off about 6,000 ft down the runway.
- CRC's ASDE-X raises TAXIWAY LANDING only for an arrival tracking within 30° of the taxiway, not one crossing it at a runway end.
- An aircraft lining up from a taxiway hold short for `LUAW` or `CTO` turns onto the runway without spinning in place first.
- On STARS, the Radar View answers like CRC: an accepted entry shows nothing and clears the preview, and a refusal shows CRC's short code.

## v0.21.0-beta [2026/12/02]

### Highlights

- Tools › Scenario Editor: write and check scenarios inside YAAT, with undo, live problem flags, YAAT-only settings and Test in Room.
- Tools › Airport Editor: open an airport's ground map over imagery, see the taxi graph YAAT builds, probe taxi routes and tune corner fillets.
- Find and turn on video maps by number or name from the STARS DCB's MAP LIST tile or the MAPS tray's SEARCH button.
- Arrivals no longer go around for a runway occupant that will clear in time.

### Added

- The Radar View's STARS DCB has a MAP LIST tile, and the classic MAPS tray a SEARCH button, opening a list to find video maps by number or name and turn them on or off.
- YAAT-only buttons on the STARS, MIXED and ERAM toolbars show a tooltip saying what each one does.
- An IFR aircraft whose route runs out warns you once in the terminal as it turns direct to its destination.
- The Airport Editor exports its map as GeoJSON (Ctrl+S), warns before overwriting a file's comments, and asks before closing with unsaved edits.
- The Airport Editor marks taxiways as movement or non-movement area and writes the marks into the airport's sidecar in a YAAT source checkout.
- The Airport Editor tags gate areas with airlines and a largest design group, tints their stands on the map, and Ctrl+click adds or removes a stand.
- The Airport Editor's Graph toggle draws the ground graph YAAT builds from the map, with its issues, disconnected stands and a live issue count.
- The Airport Editor's Probe mode draws the route a large jet would taxi between two clicked nodes, listing its taxiways, hold-shorts and length.
- The Scenario Editor's Flight Strip Editor shows a strip or half-strip at any time and sets its bay, boxes and moves.
- The Flight Strip Editor lists other presets' strip commands as locked rows linked to their preset, and shows where a strip's printed boxes come from.
- An ARTCC's `cornerFillets` sidecar entries can remove a taxiway corner's curve, set its radius, pin its tangent points, or add one the generator skipped.
- The Airport Editor's Fillet mode shows every taxiway corner's fillet, why a corner was skipped, any override on it, and overrides that match no corner.
- In the Airport Editor's Fillet mode, a selected corner's fillet can be removed, resized, forced or pinned by dragging its tangent points, with undo.
- The Airport Editor's Write sidecar also writes corner fillet overrides into the airport's sidecar, and asks before closing with any left unwritten.
- Tools › Scenario Editor lists, creates, imports and saves scenario copies in the background for each ARTCC you may edit, with undo and live problem flags beside each field.
- The Scenario Editor's Test in Room loads a working copy into the room with its scenario sidecar's settings, asking first when a scenario is already running.
- The Scenario Editor picks an aircraft's parking stand by clicking it on the airport map, no room needed.
- The Scenario Editor's preset and trigger command boxes suggest commands as you type and show the command's signature; Tab accepts a suggestion.
- The Scenario Editor's live checks also flag unknown types, airline-fleet mismatches, held departures, missing ARWY triggers, unrecognised ratings, unprefixed names and generator range errors.
- The Scenario Editor's live checks flag an airport vNAS has no ground map for, and a parking spot that isn't on its airport's map.
- The Scenario Editor's status bar counts its live-check findings by severity; click it for the full list and jump to any finding's field.
- The Scenario Editor's Apply Route stamps a route onto an aircraft, or refreshes the selected aircraft's callsigns and routes in one undo step, showing warnings.
- The Scenario Editor's Tools › Scenario metrics shows the open scenario's counts, interval and hourly rates, and cumulative difficulty tiers, following each edit.
- The Scenario Editor's Tools › Export RPO sheet writes an Excel workbook of chosen working copies: a summary sheet, then each scenario's arrivals and departures.
- The Scenario Editor's Tools › Search and replace previews find-and-replace pairs across an ARTCC's scenarios, with route checks, and writes only the ticked rows.
- The Scenario Editor's Tools › Procedure fixup lists out-of-date SIDs and STARs in one scenario or every working copy of an ARTCC and rewrites the ticked ones.
- The Scenario Editor's Tools › N-number finder lists real N-numbers registered near the primary airport, by type, to give an aircraft a local callsign.
- The Scenario Editor's route composer writes a clicked point as an FRD off a VOR/DME, VORTAC or TACAN within its service volume, else as a lat/lon point.
- The Scenario Editor's Aircraft tab duplicates or removes every selected aircraft as one undo step, asking before it removes more than one.
- The Scenario Editor keeps timestamped backups of a working copy before a save, import, merge or delete replaces it; Settings sets how many.
- The Scenario Editor keeps YAAT-only settings in a sidecar beside the working copy and asks before overwriting a file changed on disk.
- The Scenario Editor's JSON export notices, RPO sheet and merge checks also read YAAT-only settings kept in the scenario's sidecar.
- Duplicating a scenario copy also copies its sidecar, and a new working copy starts from the sidecar YAAT ships for that scenario.
- Export JSON writes a zip of the scenario and its sidecar when the copy has YAAT-only settings, and Import reads that zip back.
- The Scenario Editor's General tab edits active runways per airport, the student's lowest position and the live-session flag, each marked YAAT-only.
- The Scenario Editor's live checks flag a flight-strip preset step that would fail in the room, such as moving a strip the aircraft never gets.
- The Scenario Editor badges every YAAT-only setting, and its status bar says whether the scenario stays ATCTrainer-compatible, listing what does not.
- Tools › Airport Editor opens an airport map from the vNAS cache, a file or a folder, over its vNAS satellite image or USGS aerial tiles, and shows each feature's properties when clicked.
- Load Scenario's ARTCC tab can download an ARTCC's scenarios for offline use, and lists the downloaded ones when the server's list is unavailable.
- `TAXI … @B*` and `TAXIAUTO @B*` taxi an arrival to a free stand whose name starts with B and fits its type; the readback names the stand.

### Changed

- EUROSCOPE is now a Radar datablock setting beside PROFILE, so any profile can draw Euroscope datablocks; saved EuroScope picks become STARS with Euroscope datablocks.
- The Radar View's `.ff` markers draw as CRC STARS find-fix symbols with labels, dimmed by the new LST brightness (on ERAM, TARGETS and TEXT).
- The Aircraft List Info column leads with `DVIA {STAR}` or `CVIA {SID}` for an aircraft descending or climbing via its procedure.
- The Radar View keeps its saved view, favourite maps and METAR stars per student position (per scenario without one), so a position starts fresh.
- A left click on a STARS track runs the entry in the preview on that track, as CRC does; `MIN` and `*T` still wait for their clicks.
- Signing in to vEDST on a YAAT server now carries vEDST's PKCE and state checks through, so a leaked login code can no longer be reused.
- A scenario whose time-0 ARWY triggers set runways at every airport the prompt would list now starts on them without asking the mentor.

### Fixed

- Arrivals no longer go around for a moving runway occupant that will clear in time, deciding about 15 s from the threshold instead of 30.
- The STARS DCB's six map tiles and MAPS submenu show the student position's map group, as CRC does, instead of the facility's lowest-numbered maps.
- A STARS DCB tile lit by a setting, such as OTHERS or AUTO, no longer goes dark when you hover over it or click it.
- A dialog opened from a window pinned on top, such as naming a new favorites set in the Favorites Editor, opens above it instead of hidden behind it.
- STARS TERM CNTL (F4) or DROP on a departure the airport auto-track picked up now sticks, instead of the track being taken back within a second.
- CAPP and JAPP join the approach at the fix on the aircraft's route instead of flying back to the transition's start, listing each fix once.
- A crossing given with CFIX before CAPP or JAPP stays in force at that fix through the approach clearance.
- A hold-in-lieu at the approach's first fix starts on reaching the fix and is flown at its published altitude.
- A `DCT` to a fix ahead on a cleared approach keeps the approach clearance; a fix before a hold-in-lieu still flies it, one past it skips it.
- Restating `CFIX` for a fix already on the route replaces its crossing, so the aircraft no longer loops back to cross the fix again.
- A `CFIX` at a fix the aircraft already passed or a direct skipped is refused, and one off the route is added with a warning.
- A new instruction cancels only queued AT and WAIT blocks on its own axes, naming each lost one, so `DCT` no longer drops an unrelated `AT 2000 APT MRY`.
- With datablock colour sync on, a pointout the student sent shows in the student's colour, and the terminal no longer reports it acknowledged when the student hands the track off.
- A horizontal scroll or wheel tilt on the Radar View or Ground View no longer zooms out.
- Leaving a room clears its weather from the client, and rejoining narrows the Radar View's weather stations to the student position again.

## v0.20.2-beta [2026/11/29]

### Highlights

- The Radar can tint aircraft assigned to other RPOs in their own colour (Settings › Radar).
- Settings › Radar › Toolbar Scale sizes the STARS DCB, ERAM toolbar and YAAT Scope bar separately.
- Unspoken SAY and pilot lines and WRN warnings play a soft sound, on by default (Settings › Terminal › Sounds).
- The approach grade checks the glideslope at the final approach fix and marks down an ILS joined above it.

### Added

- The Radar can tint aircraft assigned to other RPOs in their own colour (Settings › Radar, off by default); the Unassigned tint now covers only aircraft no RPO holds.
- Settings › Radar › Toolbar Scale sizes the STARS DCB, ERAM toolbar and YAAT Scope bar separately, from 50 to 300 percent.
- SAY and pilot-speech lines that aren't spoken aloud, and WRN warnings, now play a soft sound in every session, on by default; change or turn it off in Settings › Terminal › Sounds.
- `HFROFF <airport> <minutes>` releases the held departures one every N minutes until they are back on schedule.
- EAPP's autocomplete offers a visual approach to each runway, such as `VIS28R`, after the published approaches.

### Changed

- A visual approach cleared after a heading (`FH 260, CVA 29R`) holds that heading and turns onto final where it meets the centerline, instead of entering the pattern.
- CAPP and JAPP judge the procedure turn and the straight-in limit from the assigned heading when it meets the final approach course.
- The approach grade measures the glideslope as the aircraft crosses the final approach fix; an approach that never reaches it shows "n/a" unless its intercept was marked down.
- The approach grade marks down an ILS joined above the glideslope or below its intercept altitude, shown in the Session Report's new GS @ intercept column.
- An approach flown on the published procedure, a held clearance or a direct-to is no longer marked down for the minimum intercept distance.
- The approach grade judges intercept angles by the pilot's rule (runway number or course), and a JFAC or JLOC join without an approach clearance is neither graded nor warned as an illegal intercept.
- With a pilot reaction delay set, a command the pilot would refuse, such as a visual approach without the field or traffic in sight, is refused when you issue it, not answered "Pilot complying" and warned later.
- The old audible alert on pilot transmissions (off by default) is replaced by the SAY sound, which is on for everyone whatever the old setting was.
- Under HFR, the first due runway departure spawns on time, held at its hold-short, and HFROFF keeps the scenario's spacing instead of bunching them.
- A RUNDOWN entry's Modify… opens with the entry's current message filled in and selected, on the Radar and in the Rundowns window.
- Typed commands refuse a radial, distance or FRD off a navaid that cannot give it, such as a DME distance off a plain VOR.

### Fixed

- Clearing an aircraft again for the visual approach it is already flying keeps its path, speeds and queued commands, with no "cancelled" warning.
- `WAIT 180; HO 4U` holds the handoff until the wait ends and keeps the aircraft's queued preset blocks, such as an AT-fix descent.
- A bare WAIT or WAITD no longer clears the aircraft's queued commands or cancels its visual approach on final.
- SPDN RFAS replaces only queued speed instructions instead of clearing the aircraft's whole queue.
- An instrument approach clearance keeps the pilot's field-in-sight report, so a later CVA needs no new RFIS.
- At a towered field a bare CVA clears the visual to the expected approach's runway instead of asking for the runway.
- Aircraft held by an RPO who leaves, disconnects or is kicked show as unassigned on the other RPOs' screens at once.
- A later CM or DM cancels an earlier crossing altitude on the aircraft's route, so it no longer levels at the old crossing (speeds still stand).
- The terminal's "[Executing]" line for a block held behind a WAIT now reads "Wait 30 seconds done; executing …", not as if the wait were starting.
- A heading or direct after EAPP VIS{runway} (or another approach or pattern assignment) keeps that runway instead of clearing it with the STAR.
- A second EF on final no longer turns an arrival's landing into a touch-and-go; closed traffic still does touch-and-goes.
- The take control (Ctrl+T) and quick bookmark keys work from every window, including a popped-out Radar, terminal or aircraft list.
- Command autocomplete, argument suggestions and signature help work after the `** ` force-override prefix.
- Standalone TACANs and DMEs, such as Moffett (NUQ) and Watsonville (WVI), are known fixes for routes, holds and readbacks, spoken "Moffett TACAN" and "Watsonville DME".
- DA takes only the fields CRC lists and refuses a token it cannot read, such as KOAK*KAPC, instead of filing it as the aircraft type.
- Scenario presets run DA, FP, VP, REMARKS, SQALL, SNALL and SSALL, also after WAIT, instead of refusing them as server-applied.
- SQALL, SNALL and SSALL can be chained with other commands, typed or in a preset, such as `WAIT 5 SQALL`.
- HFR holds departures again after an HFROFF and a new HFR; HFROFF releases only the held departures already due, and the rest keep their schedule.
- On macOS, Settings › Keys no longer reports a clash with the Notes window's find and replace keys, which are Cmd chords there.
- The Notes window puts the caret in its text when it opens or is brought forward, so find and replace work without clicking first.

## v0.20.1-beta [2026/11/26]

### Highlights

- Radar: the PROFILE button alone picks the datablock look, with a new EUROSCOPE profile for EuroScope-style tags.
- Hawaii, Alaska and Guam airports have their approaches, SIDs, STARs, ground layouts and weather.
- RDH and RDR refuse the cases that used to send the wrong rundown item or drop its text.
- In a narrow Radar, the STARS DCB and the ERAM toolbar scroll so every button stays reachable.

### Changed

- Radar: the profile alone picks the datablock look; the TEMPLATE control and `.scope template` are gone, and PROFILE gains EUROSCOPE for EuroScope-style tags.
- Radar: until the room's profile arrives, the Radar runs the STARS profile, with the STARS DCB instead of the classic bar.
- Settings › Radar's EuroScope-style tags option is gone; if it was on, the EuroScope profile becomes your pick in every room, once.
- Radar: a profile picked by hand in a room without a student position is remembered for later rooms without one.

### Fixed

- `RDH` with text on a release that has not been sent is refused, pointing to `RDTXT` then `RDH`, instead of sending it and dropping the text.
- Radar: with Realistic scope text, the ERAM HSF, VCI and ≠ marks and the climb and descend arrows draw crisp in Terminus like the rest of the datablock.
- `RDH` on an aircraft whose rundown item was already sent is refused with RD's message instead of adding a second item.
- `RDH` and `RDR` naming a rundown list are refused from a position that does not send on that list.
- Preset and triggered handoffs and point-outs to an unstaffed position follow STARS consolidation, as typed ones do.
- The RUNDOWN list shows an entry's STARS line number as soon as the aircraft gets one, as CRC does.
- Radar: the STARS DCB's YAAT page lights OTHERS while the others level is pinned and AUTO while any band pin is set.
- Radar: popping the Radar out while it is the only docked tab, then docking it back, leaves the STARS DCB on its Main page.
- Radar: a sideways touchpad swipe scrolls a narrow STARS DCB, and PageUp and PageDown reach your key bindings while a bar tile has focus.
- Radar: in a narrow Radar the ERAM Master Toolbar scrolls with the wheel or a swipe, its open menus moving with it, so YAAT and HIDE TOOLBAR stay reachable.
- Hawaii, Alaska and Guam airports (PHNL, PHOG, PANC, PGUM) have their approaches, SIDs and STARs, by ICAO or FAA id.
- Aircraft filed to PHNL, PHOG or PANC get the airport's ground layout, so they push back and taxi; scenarios there load the vNAS ground map.
- Weather for Hawaii and Alaska airports reads the right station, PHNL rather than KHNL.

## v0.20.0-beta [2026/11/26]

### Highlights

- Radar: the STARS profile shows CRC's STARS DCB and the ERAM profile CRC's ERAM Master Toolbar; YAAT's own controls sit behind a YAAT tile or menu.
- Rundowns: the room's STARS rundown lists show on the Radar as one RUNDOWN list, and View › Bars › Rundowns… opens them in a window with hold-for-release.
- Radar: ERAM-template tracks draw in CRC's ERAM look, and datablocks can use Terminus text at CRC's sizes.
- Solo: uncleared VFR pilots respect Class B: they stay under its shelves, orbit outside and ask for the bravo; `RMOB` keeps them out.

### Added

- Radar: the room's STARS rundown lists show as one RUNDOWN list in CRC's colours; drag it anywhere and right-click an entry to act on it.
- View › Bars › Rundowns… opens a window of the room's rundown lists and hold-for-release, which replaces the command bar's Releases button.
- Radar: under the ERAM profile the Radar bar is CRC's ERAM Master Toolbar; its menus reach today's Scope features, fit narrow windows, the rest dimmed.
- `.scope hist auto` and `.scope vector auto` unpin just the history count or the vector length, back to the zoom band's value.
- Radar: the STARS profile's Radar bar is CRC's STARS DCB with latching spinners, submenus and the Aux page; a narrow bar scrolls with the wheel.
- Radar: a YAAT tile on the STARS DCB and a YAAT menu on the ERAM toolbar hold the YAAT-only controls, range rings and brightness included.
- Radar: HIDE on any Radar bar, or `.scope bar hide`, folds it to a small SHOW tile; pref sets remember it.
- Radar: a pending point-out, whoever it is addressed to, shows its STARS block full and steady yellow with `PO` after the callsign.
- `DVXM 250 SUNOL` (or `DVXM 250`, `DVXM M.78 SUNOL`) clears a descend via, except maintain a speed until a fix; published speeds resume past it.
- RPO sessions warn the instructor, at the clearance or in flight, when an uncleared VFR pattern or approach path will enter a Class B; the pilot flies on.
- Radar: ERAM-template tracks draw CRC's ERAM look: a target glyph per state, track symbols, glyph history, CRC's leader and ERAM yellow.
- Settings › Appearance › Scope text draws STARS and ERAM datablocks Compact or Realistic: Terminus Bold at CRC's text sizes, sized per kind.
- View › Layout › Save layout "{name}" saves the current windows over the layout you last loaded; YAAT remembers which one across restarts.
- `TAXI … @B*` and `TAXIAUTO @B*` taxi an arrival to a free stand whose name starts with B and fits its type; the readback names the stand.
- Solo: a pattern entry, approach or `PTAC` clearance whose path enters an uncleared Class B is read back "that'll take us into the bravo, request bravo clearance".
- Solo: `RMOB` or `RMOB {minutes}` keeps a VFR pilot outside the Class B, holding at its boundary until `CLBRV`; it asks once for an estimate.
- Quick commands offer Ident for an airborne aircraft no STARS or ERAM facility tracks yet.
- RPO sessions: the terminal announces a point-out to a position nobody is working, so the RPO can answer it with `OK` or `UN`.
- Radar: each scenario keeps its own Scope view, its range, centre and maps, restored when the scenario loads instead of the facility's.
- The Notes window gains find (Ctrl+F) and replace (Ctrl+H), a word and character count, Save as and, on Windows, Print.

### Changed

- `CFIX {fix} A{alt}` at or below the aircraft's cleared or held altitude is only a floor: it assigns nothing, and the aircraft keeps its level.
- Solo: a VFR pilot's first call names its type and asks for a transition, Bravo transition or flight following, and re-calls once if unanswered.
- Quick commands offer Accept handoff for every handoff in progress, including one from your own position, beside Cancel handoff.
- Aircraft taxiing, rolling out, exiting a runway or lining up now ease their nose into and out of turns, following the taxi route through bends and fillets, and turn more gently at high speed.
- Radar: on the Mixed template, tracks nobody owns draw as STARS tracks up to 120 NM range and as ERAM tracks beyond.
- `ADCT` and `ADCTF` responses now list the aircraft's whole route after the appended fixes.

### Removed

- Radar: toolbar buttons no longer tear off onto the scope; `.scope tearoff` and the DEL TEAROFF tiles are gone. View cards still float.

### Fixed
- Scenario presets may lead with `AS {tcp}`, also after `WAIT` or `WAITD`: `AS 1Z RD PMRY` now releases acting as 1Z instead of failing.
- Presets and chained commands no longer stall behind an unrelated earlier instruction: each transmission's commands now advance on their own.
- A `;` after `JRADO`, `JRADI`, `JAWY` or `DEPART` now waits until the aircraft joins the radial, is established on it, or reaches the fix.
- A heading given before a `JRADO`, `JRADI`, `JAWY` or `DEPART` takes effect cancels the pending join and the rest of that transmission.
- `JAWY` with no airway fix behind the aircraft now intercepts the airway instead of possibly never turning onto it.
- The Follow traffic menu now offers traffic a VFR aircraft has reported in sight, instead of greying it out.
- Arrivals descending via a STAR or cleared to cross a fix hold their altitude and speed until top of descent, changing speed only just before each restriction.
- Every release package now ships NOTICE and the bundled fonts' licence texts beside the program.
- Solo: uncleared VFR pilots now stay under a Class B shelf in the pattern, approaches, go-arounds and departures, saying unable once per altitude into it.
- Solo: an uncleared VFR pattern or approach whose path enters a Class B orbits outside, asks for the bravo, then resumes once cleared or clear.
- Solo: a pattern entry or approach to an airport outside the Class B no longer clears a waiting VFR pilot into that Bravo or answers its request.
- AI Ground no longer holds a jet's push on standby for a tow in its ramp area that is itself stopped for that jet.
- An aircraft given a route that turns back on itself at a fix now flies to the fix before turning, instead of turning up to 5 nm short.
- Solo: a Class B clearance (`CLBRV` or an implied one) now covers only that Bravo and ends two minutes after leaving it or at a full-stop landing.
- Solo: a VFR pilot waiting at the Class B boundary now says it is orbiting outside, or level below, the bravo when it asks again.
- A FOLLOW pilot no longer turns back against the downwind when its lead turns base from a fix.
- A FOLLOW pilot ahead of its lead now turns out to fall in behind, instead of S-turning and cutting the lead off.
- `SEP` with a rack past the bay's last now names the rack you typed in its out-of-range error, not one less.
- After a Shift+F12 switch of the active STARS position, CRC now redraws every track's ownership instead of keeping the old sector's tracks white.
- Departures on a SID whose transition ends in a fly-heading, expect-vectors leg, such as LOUPE1, now fly that heading instead of turning for the next fix.
- A point-out to a position nobody is working now stays pending until answered instead of being dropped; solo sessions approve it after a short delay.
- CRC rundown (RD) lists now consolidate to the position working a consolidated TCP, and appear for a position that signs on later.
- An acknowledged CRC rundown item is removed once STARS tracks the departure, at the latest when it climbs into radar coverage.
- Recalling a CRC rundown item already on the list re-sends it instead of adding a second, flashing entry.

## v0.19.3-beta [2026/11/23]

### Fixed

- A handoff to a neighbouring center's sector (`J30` from Tampa) now reaches the scenario's controller working that sector.
- Loading a scenario no longer warns about a neighbouring center vNAS has no config for, such as ZWY.

## v0.19.2-beta [2026/11/22]

### Fixed

- vStrips and vTDLS in CRC download a compressed copy of their program once and keep it, instead of the full 33 MB on every load.

## v0.19.1-beta [2026/11/21]

### Added

- Settings › Radar › STARS field menus (off by default, as in CRC) lets a STARS datablock field click open a menu, in the ERAM field-menus style.
- Settings › Radar › ERAM field menus picks CRC-style compact menus, a tabbed ERAM | PILOT popup (default, opening on your last tab) or side by side.

### Fixed

- The Radar's VECTOR and `.scope vector` take half-minute lengths again (0.5 to 3, then 4 and 8), and an old Radar's PTL setting carries over.
- EuroScope datablocks on the Radar open their compact flyouts again, sized by the restored Radar Tag Flyouts font setting; Shift-click stages a row.

## v0.19.0-beta [2026/11/20]

### Highlights

- A new Radar replaces the old one, with STARS, ERAM or EuroScope datablocks, a CRC STARS-style toolbar, and pop-out and extra windows.
- Radar conflict alerts draw CA rings, flash ERAM blocks and label list rows CA, MCI or ERAM, following the facility's and sector's settings.
- PILOT LENS shows each track's intent path, queued commands and check-in state, and the RPO QUEUE view lists pending calls.
- `OC` puts an airborne aircraft back on course, `REPORT REACHING` / `REPORT LEAVING` add altitude reports, and aircraft now roll into turns.

### Added

- `REPORT REACHING {altitude}` and `REPORT LEAVING {altitude}`, also as Reaching and Leaving rows in the Report when… menu: the pilot reads back, then calls "level 5,000" or "leaving 5,000 for 3,000".
- An owner in another facility shows the symbol the student's STARS scope draws, as in `3Y(1)`, unless it repeats the owner's first or last character.
- The aircraft menu's quick commands offer Accept handoff, Cancel handoff and Acknowledge pointout while one is pending for the position you act as.
- VFR aircraft get an Altitude… quick command: pick thousands and hundreds to send `CM`, `CM A` or `CM B`, with VFR cruising altitudes outlined.
- IFR aircraft given EAPP, or established on their expected approach's final course, get a one-click Cleared {approach} quick command that sends `CAPP`.
- Airport sidecars accept a `nonGateParking` list of stand names arrivals never ask for (markers, layout placeholders).
- A Notes window (View → Bars → Notes…) keeps training notes until cleared (Clear asks first); Stamp or Ctrl+Shift+N inserts the sim time and selected callsign.
- Favorite buttons can be cut and pasted onto another slot, and Delete settings empties a button into a blank of the same place and size.
- VFR aircraft accept `FH E` and the other compass points ("proceed eastbound"), fly that heading and read back "proceeding eastbound"; IFR aircraft take it only under the VFR-commands-for-IFR setting.
- A new Radar replaces the old one in the main tab, pop-out and extra windows, drawing video maps with STARS, ERAM or EuroScope datablocks.
- The Radar pops out into its own window and back (View > Windows > Radar, Ctrl+Shift+R), and New Radar window opens more, each keeping its own state.
- Layouts save and reopen the Radar's pop-out and its extra windows; copying another scenario's views brings its Ground view settings.
- Saved layouts and window positions from before the new Radar open a Radar window wherever an old Radar window used to be.
- A scenario's old Radar maps, range, centre, fixes, pins and brightness carry into the new Radar on first load at a facility with none saved.
- A CRC STARS-style toolbar of compact tiles, with tear-offs, per-facility pref sets and profiles picked from the student position, runs the Radar.
- Zoom bands set others' block level, vector length and history dots until pinned, and VECTOR and HIST controls set them by hand.
- DISPLAY tiles toggle MVA with its Ctrl readout, LOCK, OFF CNTR, a range ring, the METAR (WX), chart fixes (FIX) and datablock deconfliction (DCNF).
- A TOOLS tray's Rings tool places Radar-only J-rings, cones and DRI halos; Ctrl+M, Alt-drag or .rbl draw measure lines, and STARS MIN shows minimum separation.
- A measure started in one Radar or Ground window is finished, shown and cancelled only in that window.
- A datablock field click (ERAM: middle-click) opens a menu pairing scope-data entries such as QZ and QS with the matching pilot commands.
- Clicking an ERAM block's HSF or VCI cell sends QS or QN //, toggling the fourth line's HSF data for CRC too.
- Commands typed on the Radar show in CRC's preview and feedback areas, STARS entries read by CRC's grammar; left-click fills a track, middle-click runs it.
- The PILOT LENS draws tracks' intent paths, queued-command counts and check-in tags, and the RPO QUEUE view lists pending calls and queued commands.
- The Radar draws ERAM CRR range data blocks with a CRR view, STARS per-track predicted track lines (MF R) and, under TDM (Ctrl+Shift+T), ground targets.
- The aircraft menu with its Display submenu, the map point menu, Draw route and the EuroScope elastic heading vector work on the Radar.
- Drag a Radar datablock to move it, Shift+click to hide it, Ctrl+click for its flight plan, and right-click stacked targets to pick one.
- Speech bubbles, menu cues, .marker diamonds and dashed live-traffic shadows draw on the Radar.
- An ERAM datablock on the Radar flashes whole while its pair's conflict alert shows on the student's ERAM, following the facility's and the sector's CA settings.
- Radar conflict alerts keep the pair's blocks full, draw CA rings (ERAM rings under the DB menu's CA RING) and label list rows CA, MCI or ERAM.
- Suppressed Radar CAs draw steady and dimmed, acknowledged ones steady; a CA inhibited from the Radar marks the STARS block and says "(student display)".
- The Radar's DB menu splits ATPA into DIST, ALERT CONES and MONITOR CONES, and STARS blocks show the in-trail distance at line 2's end.
- `OC` (menu: Proceed on course) puts an airborne aircraft on course: IFR rejoins its filed route at the next fix ahead, VFR heads direct to its destination.

### Changed

- In a new session, airborne aircraft roll into and out of turns over a few seconds, so small heading changes no longer snap; recordings made before keep instant turns.
- Settings > Radar "Show conflict alerts" is now on by default.
- A departure with no assigned altitude climbs to its filed altitude, even one filed after takeoff clearance; later STARS or ERAM amendments change only the plan.
- New favorite buttons go to the set showing in the bar, asking which when several show, and no longer turn a hidden Global back on.
- An IFR arrival whose route ends at its destination, or that was sent `DCT` to the field, now slows to holding speed and holds over the airport; in solo training it also asks for further clearance.
- A VFR follower losing spacing behind traffic on base or final within 5 NM turns out to the downwind heading and requests a base turn.
- A VFR follower lined up on a long final whose traffic disappears keeps flying the final instead of entering the downwind.

### Fixed

- ERAM handoff sector labels, the Ground View fix and the student owner symbol no longer change when ARTCC data refreshes mid-session.
- The heading-select preview arc now matches the turn the aircraft flies: its type's own turn rate, after a short straight roll-in.
- An aircraft cleared for an approach after a crossing restriction at a fix where a transition begins now enters there, instead of turning for an earlier transition's first fix.
- Loading a layout saved with a maximized window now restores that window on its saved screen, and saving while maximized keeps its normal size and position.
- A small mouse slip while clicking a EuroScope tag's heading field no longer sends a heading you did not pick.
- A new beacon code is no longer drawn for an aircraft without a flight plan: STARS answers NO FLIGHT, ERAM QB and DQ answer NO FLIGHT PLAN.
- Show nav route's heading arrow on the Radar now starts at the aircraft as it moves, not where the route was first drawn.
- ERAM `LC`, `LD` and `LE` measure from the scenario's clock, so their speeds and times hold at any sim rate and after a pause.
- A quick-command flyout such as Fly heading or Maintain altitude no longer closes as the pointer reaches it after crossing All Commands or Favorite Commands.
- An arrival given `PTAC` or `CAPP` after a speed keeps that speed instead of speeding up on the intercept, and a slow type like the C421 no longer goes around at its own approach speed.
- `CAPP` to an aircraft already cleared and established on that approach continues it instead of restarting at its transition and hold-in-lieu.
- In solo training, an arrival cleared for an approach it will join from its route, or told what to expect with `EAPP`, no longer asks for an approach assignment.
- Where MVA charts overlap, the radar's MVA tint, Ctrl readout and menus show its own facility's chart, so KFAT reads Fresno's 1,900 ft.
- A scenario whose student works an ERAM sector shows that sector (such as `C44`) as the active position instead of none.
- A crosswind or downwind departure (`CTO MRC`, `CTO MRD`) given `CM` on the roll still turns crosswind and flies its queued `DCT`.
- A VFR arrival turned away from the field to set up its pattern entry keeps the VFR arrival quick commands instead of switching to flight following.
- Solo-training arrivals ask for lower once well above a normal descent path, not near the field, and repeat at most twice, so requests no longer flood the frequency.
- A VFR aircraft whose route runs out, after a `DCT` for example, flies straight on again instead of turning direct to its destination.
- `SQ` accepts only a four-digit code of 0-7, so `SQ 123` is refused instead of squawking 0123.
- vTDLS no longer re-sends an item after a flight-plan amendment that changes nothing the item shows.
- `CFIX`, `AT`, `DCT` and other fix arguments accept the destination's or departure's CIFP terminal waypoints, so `CFIX CFBMS` works for a KBCT arrival.
- The Create Room ARTCC box keeps the ARTCC you last used instead of jumping to the first in the list, and leaving a room no longer changes it.
- Arriving airliners at SMF and FLL no longer ask for runway or terminal markers as gates, and GA arrivals never ask for an airline gate.
- A GA arrival with no fitting parking asks ground for "taxi to parking" and waits for the instructor to assign a spot.
- A route ending at a navaid named like the destination airport, such as SAC for KSAC, now continues direct to the field instead of flying straight on.
- Scenario arrivals on a STAR ending in radar vectors, such as BRIXX4 into KSJC, fly the published heading at its last fix instead of turning direct to the airport.
- `DEPART {fix} {heading}` to a fix already on the route flies the route to it, then the heading, instead of going direct.
- Exported scenarios keep a VFR aircraft's at-or-above or at-or-below altitude (`CM A050`, `CM B050`) instead of a plain or reversed climb or descent.
- `DCT FOZZY CM 5200` and similar lists no longer swallow `CM` as a fix name, and `ER HS F` now means exit right, then hold short of F.
- The command bar refuses a bare `AT 5000;`, a malformed `AT` intersection or `AT ,` with the same message the server gives.
- Controllers whose VATUSA home facility is Honolulu (HCF) now get ZHN as their ARTCC, plus Guam (ZUA), so their scenarios list and load again.

## v0.18.4-beta [2026/11/13]

### Highlights

- Rewinds and seeks in long sessions are much faster, and everyone in the room sees who is rewinding and how far along it is.
- vTDLS works like the real one: keyboard navigation, Facility Menu departure frequencies, clearable fields, and departures fly the altitude in their PDC.
- Facility engineers, training administrators and air traffic managers can now run sessions, like mentors and instructors.
- Airports without a ground map show their runways in the Ground View, and naming one mid-session no longer stalls the room.

### Added

- The Ground View shows an airport with no ground map as its runways, each end labelled, so you can watch aircraft land and depart there.
- Airport sidecars accept a `spotEdges` section that links taxi spots and adds charted apron taxilanes the vNAS map lacks.
- `ATXI` warns the instructor about each runway the helicopter's direct path crosses, in the order it meets them.
- Everyone in a room sees a progress overlay naming who rewinds and to where, and the timeline stays locked until the jump finishes.

### Changed

- At an airport with no ground map, `ADD` allows only a runway spawn ready for departure; a parking or spot spawn is refused.
- Timeline jumps in a long session are much faster: a rewind or seek re-runs at most a minute, and skipping ahead in playback continues from where you are.
- A tow cleared mid-move by `TAXI`, `PUSHM` or another clearance now brakes to rest over about 5 s, still shown as Pushback, instead of stopping dead.
- Closed traffic or a follow from one runway to a widely spaced parallel now flies upwind and crosswind past both runway ends instead of crossing midfield.
- A departure flies the altitude in the PDC sent to it from vTDLS, climb via or maintain, instead of the facility default; a voice altitude still overrides it.
- A vTDLS climb via written "EXCPT MTN", "EXP MTN" or "EXPT MAINTAIN", as some facilities write it, now levels the departure at that altitude.
- Pushback and tug planning keep taxiway clearances from AC 150/5300-13B, so an SFO alley push now stays 126.5 ft from taxiway A.
- A push or tow of a small aircraft past a small parked neighbour (both ADG I or II) now keeps 10 ft wingtip clearance, not 25 ft.
- A tow to a `#node` is refused when it would leave the aircraft past a taxiway at that node, except the taxiway it starts on.
- A taxiway drawn under two names, such as FLL A and A1, now holds short at the same bar on both, so neither reaches the runway around it.
- Long-wheelbase aircraft, from the A380, 777 and 747 to the 757, A321, MD-80 and Q400, now turn on the ground on a radius set by their wheelbase, rounding corners wider and slower.
- Every vTDLS dropdown can be cleared back to `- - - -`, and Climb via and Maintain clear each other both ways, as in vTDLS.
- Choosing a SID or transition in vTDLS fills all seven fields from it, emptying any it has no default for.
- vTDLS picks the SID and transition from any filed route fix that starts a transition, not only a SID named first.
- `ATXI` to a spot reads "Air taxi to spot D1", and its autocomplete offers runways, `@` stands and `$` spots instead of bare taxiways.
- A climb via from vTDLS, default or sent PDC, works its top out again for the runway in its line-up or takeoff clearance; a controller's `CVIA` keeps its top.
- A push route drawn to one point on an aircraft already under tow now re-plans the tow there (`PUSHM` to that point) instead of being refused.
- A running FOLLOW ends with an RPO note when its lead is moved to another runway, unless the follower has no runway of its own.
- On an approach, a slower aircraft or a follower keeps its own speed at a published maximum fix speed instead of speeding up to it, keeping its spacing.
- A new `TAXI`, `TAXIAUTO`, `RTAXI`, `ATXI` or `CROSS` names any stored takeoff, line-up or landing clearance it drops: "(dropped: takeoff clearance for 28R)".
- A tug now slows before each turn of a tow, so it no longer surges to 6-12 kt entering a tight turn; tows take up to 3 s longer.
- Facility engineers, training administrators and air traffic managers at your home facility can now run sessions, as mentors and instructors can.
- `TAXI` and `RTAXI` autocomplete offers `RWY`, `@` and `$` right after the command, so the no-route `TAXI RWY 28R` form is suggested.
- A FOLLOW behind a straight-in lead turns out on its own side at a towered field, never toward a parallel runway or across the final.
- A pattern follower too close behind its traffic on the downwind extends and turns base late instead of breaking off the follow.
- A downwind follower held 2 NM past its base point behind traffic on base, final, or holding the downwind now says "unable to follow, extending downwind, request base turn".
- A follower whose FOLLOW ends off the pattern rejoins the circuit ahead, by the final, base or downwind, instead of turning back toward the field.
- A follower already extending the traffic's downwind for spacing now says "extending downwind for spacing" instead of reporting S-turns.

### Fixed

- An aircraft on the upwind given `CM` or `DM` below pattern altitude now turns crosswind past the runway end at that altitude instead of flying on.
- `FOLLOW` given on the upwind keeps an `OFL`/`OFR` offset until the crosswind turn instead of swinging back to the centerline.
- A command naming an airport the scenario did not load no longer stalls every room; that airport has its runways but no ground map.
- An aircraft that lands at a field other than the one it started at now taxis, shows and despawns as at the field it is on.
- Rewinding a loaded recording or replaying a bug bundle from mid-session keeps aircraft waiting to spawn on course, with strips and vTDLS items in their order.
- A `TAXI` re-issued to a moving aircraft whose taxiway hold short it can no longer stop for now brakes firmly and reports holding position past it.
- vTDLS keys work as in vTDLS: arrows move a highlight, Enter opens it, Tab cycles lists and fields, Esc opens the Facility Menu, Ctrl+Alt+arrows change facility.
- vTDLS's Facility Menu has Temp. Dep Freqs, Override Dep Freq and "Add current frequency to Temp. Dep Freqs", as in vTDLS, feeding the Dep Freq list.
- In vTDLS, clicking another row while a clearance or PDC review is open does nothing, as in vTDLS, so the open clearance is kept until Cancel or Send.
- FOLLOW accepts a straight-in entrant ahead of a follower on base or final, and refuses an entrant a downwind follower has already passed.
- A FOLLOW that moves a pattern follower to another runway now warns the RPO that its landing clearance is cancelled.
- An IFR aircraft in its published missed-approach hold now refuses FOLLOW as on the missed approach, instead of leaving the hold.
- A command that cancels a missed approach now warns "missed approach cancelled", and FOLLOW behind a lead in that hold says it "is holding".
- A FOLLOW refused because the lead is on the ground says "has landed" when the lead is still in its landing roll or exit.
- A runway armed by `COPT MLT`/`MRT` survives a FOLLOW, so the follower still returns to that circuit at its deferred altitude.
- A FOLLOW past, upwind of or abeam the threshold no longer joins the lead's final; spacing on final is measured along it.
- Pasting a copied Favorites button onto a blank slot fills that slot, and pasting onto a button replaces it, keeping the grid's layout.
- vStrips leaves the equipment suffix empty for a scenario flight plan filed without one, as vNAS does, instead of showing /A.
- A climb via whose SID publishes no top, such as SFO TRUKN2, now climbs to FL190 instead of levelling at an "at or above" altitude.
- Taxiing aircraft slow to a tight turn's own speed before they enter it, so stand roll-ins and turns off an offset line no longer swing in too fast.
- An aircraft cleared across a runway crosses even when traffic blocks the far side, and the RPO is warned when it stops on the runway.
- At MIA, every ramp spot links to the taxiways along its charted lanes, so taxi and push routes reach spots that had none.
- A multi-point push route whose stand, spot or node no longer exists now refuses in the same words as a single-point push.
- A push that would carry the aircraft well past a taxiway's dead end is refused, measured from the end the airport chart shows.
- Aircraft at Oakland stands PCM1-PCM3 taxi out under their own power instead of needing a pushback.
- In solo training, a pilot on another frequency waits until it is back on the student's before asking for further clearance or reporting holding.
- A follow ends when the follower goes around, so it no longer reports losing sight of its lead or chases it round the pattern.
- vTDLS no longer stops opening pending clearances after a sent PDC was reviewed; a refresh is no longer needed.
- An auto-sorted vStrips rack no longer covers its bottom strip with a second "auto-sort on" banner.
- Dragging a vStrips strip now drops at any strip's slot across its full height, and a release outside every rack slides the strip back.
- A TAXI whose first taxiway is a ramp taxilane, such as SFO `TAXI M4 M1` after a push onto M5, now drives it or is refused.
- vTDLS shows in its footer why a clearance could not open, send or dump, instead of leaving the row highlighted with nothing open.
- vTDLS disables Send and Dump while disconnected and hides Dump on a sent PDC, as vTDLS does.
- Browser vTDLS rejoins its room after a reconnect and reloads its page when a scenario is loaded or unloaded.
- A sent PDC keeps its SID and transition, in its text and its vTDLS review, at ops-config airports like OAK and SFO, across ops config changes.
- `$FREQ` in vTDLS contact and local info is replaced with the student position's frequency.
- vTDLS no longer lists airborne arrivals, departed or tracked aircraft, and an expired PDC no longer comes back as a new DCL row.
- Amending an aircraft's departure airport moves its vTDLS entry to the new airport's facility.
- A `TAXI $spot` or `TAXI @gate` from the ramp just short of that spot or gate rolls straight onto it ("Taxi to spot 2") instead of looping out over the taxiways.
- A taxi route joining a taxiway at a corner now rounds the corner's fillet instead of pivoting square at the junction, as from SFO stand 9-9 onto A.

## v0.18.3-beta [2026/11/11]

### Highlights

- `TAXI … @GATE`, `TAXIAUTO @GATE` and `TTP` taxi an arrival to the gate in its flight-plan remarks, or to a free stand in its parking area.
- In solo training, each pilot is tuned to one position: an instruction to a pilot on another frequency is not heard, and reports go only where it is tuned.
- An aircraft whose route runs out turns direct to its destination airport, where an IFR one holds.
- Shift+click an aircraft in the Ground or Radar View to hide or show its datablock.

### Added

- The Favorites Global set can be turned off from its row in the Sets flyout; adding a button to Global turns it back on.
- Copy and Paste in the right-click Edit Favorite flyout copy a favorite button after another one, in any set.
- Shift+click on an aircraft in the Ground or Radar View hides or shows its datablock; each view's background menu gains Show all datablocks.
- In solo training, an instruction the student gives a pilot still on another position's frequency is not heard: no readback, and the instructor sees "not on your frequency".
- In solo training, a pilot moves to the student's frequency when the student accepts its handoff, when it checks in with the student, or when it is told to contact the student.
- In solo training, an airborne pilot sent to another position's frequency does not check in with the student; the instructor sees "check-in held, tuned to …" once.
- In solo training, a pilot's reports, such as "clear of the runway" or a pattern report, are spoken only on the student's or an AI controller's frequency.
- In solo training, an IFR aircraft nearing or holding over its clearance limit asks the radar student for further clearance.
- `TAXI … @GATE` and `TAXIAUTO @GATE` taxi an arrival to its remarks' gate, or to a free fitting stand in their parking area, read back by the area's name.
- `@GATE` to a full parking area holds the arrival at the ramp edge, reporting no parking, unless a fitting stand frees before it gets there.
- The Ground View datablock shows `GATE F14` under the type line when the flight-plan remarks name a gate, until the aircraft parks there.
- `RTAXI {taxiways}` re-routes a taxiing aircraft along new taxiways to the same destination; the pilot reads back the full taxi clearance.
- `TTP {taxiways}` taxis an arrival along the named taxiways to its remarks' gate, sent and read back as `TAXI {taxiways} @GATE`.

### Changed

- An aircraft whose route runs out turns direct to its destination airport, where an IFR one holds; `APT` changes it.
- A destination amended from the scope or the Flight Plan Editor no longer changes where the pilot flies, including an on-course departure.
- A bare `PO` points the aircraft out to the student's position, as a bare `HO` hands it off, unless a pending point-out involves you.
- A pattern aircraft's quick commands offer cleared for the option, touch-and-go, stop-and-go and low approach on final as well as downwind, each with its own icon.
- A pilot's taxi readback to a stand or spot names it first and says "gate" for a gate: "taxi to gate foxtrot one four via alpha, bravo".
- A bare `PUSH` onto a ramp taxilane pushes back along the stand's lead-in and stops on the taxilane, keeping the tail off the taxiway beyond.
- A runway `TAXI` that reaches the runway on a numbered connector mid-length or at the far end, such as BZN `TAXI C RWY 12` via C3, now warns that connector as not issued.

### Fixed

- A `TAXI` to a stand or spot that misses a taxiway no longer stalls the simulation while it works out where to hold short.
- A STARS handoff or point-out to an unstaffed TCP now goes to the position it is consolidated into, such as 1T to 1M, and is not auto-accepted away from it.
- `EXT` of any leg, `SA` and `MNA` given during a touch-and-go, stop-and-go, low approach or pattern go-around, or on final before one, apply to the next circuit instead of being refused.
- `CROSS` takes an arrival across the parallel runway without a `TAXI`: on the rollout, during the turn-off, or holding short after a short crossover.
- Auto-cross no longer clears the runway hold line a `TAXI` ends at, and `CROSS` with nothing to cross is refused instead of answered with no movement.
- An aircraft cleared to taxi just after a pushback turns straight onto its route instead of jumping sideways when its route opens with a short ramp line.
- A `CTOC` too close to the hold line is answered "unable to hold short, stopping"; the aircraft brakes hard and the instructor sees how far it overran.
- A preset, `WAIT`-deferred or AI controller `TAXI` shows its route warnings, such as running against a one-way lane, on the instructor's amber line.
- An aircraft taxiing to a ramp spot along a final leg that curves stops with its nose at the spot marking, not short of it.
- `TAXI TAXI A F 28L` is refused as "TAXI given twice" instead of "Cannot find taxiway TAXI in layout".
- At SFO, a clearance naming G and L, A and F, C and Z, or S and Z next to each other may route through the short connector between them (GL, AF, CZ, ZS).
- Two taxiing aircraft whose paths cross judge each other by the route ahead, not the nose; when both would stop, the one with the other on its right holds.
- Aircraft taxiing along a nearly straight taxiway no longer brake at small bends beside a junction (SFO C, SFO A).
- An aircraft given a spot line-up from past the spot turns about beyond the spot and lines up, instead of looping behind it.
- An aircraft taxiing into a stand turns onto the lead-in line and rolls in lined up, instead of swinging wide past the stand heading.
- A pushback flies the path the tug planned, instead of swinging wide in its turns and running past the lane where it should stop.
- A stand whose airport map gives no heading faces away from its taxilane instead of north, so roll-in and pushback plans fit it.
- An arrival past a STAR's first fix no longer turns back to it when `EAPP` or `RWY` adds the runway transition, or when it spawns on the STAR.
- An incomplete `TAXI` that stops at a runway's hold line names that runway in its note, and still the taxiway the route needs.
- `CLAND` after a `CAPP` the aircraft holds while still on its STAR is accepted and kept, instead of "no active phase sequence" until a second `CAPP`.
- An arrival whose STAR ends on a published heading, such as KFAT ALTTA9 to 11L, flies that heading after the last fix instead of heading for the airport.

## v0.18.2-beta [2026/11/09]

### Highlights

- `LAHSO` landings brake evenly to the hold-short point and stop there; a pilot whose type can't hold short declines it.
- "Show nav route" dims altitude and speed restrictions the current clearance doesn't bind, and draws queued holds and orbits dashed.
- Aircraft fly their type's published speed limits, including limits that change with altitude, and `SMAX` follows them.
- A landing counts as clear of the runway once its tail passes the exit's hold bar, so following arrivals are cleared sooner.

### Added

- A pilot given `LAHSO` declines the hold-short, landing without it, when its type has no FAA LAHSO group or the group needs more runway.
- The "Show nav route" overlay dims published altitude and speed restrictions the current clearance does not bind, judged fix by fix; controller crossings never dim.
- The "Show nav route" overlay draws a hold queued at a fix ahead as a dashed racetrack, and VFR and airspace-boundary orbits as dashed circles.
- In solo training, a pilot's first airborne call states its assigned heading and speed: "level one two thousand, heading two seven zero, assigned two five zero knots".
- A bare `TAXI` to a turn-off behind an aircraft on a runway is answered "confirm back-taxi"; naming the runway first (`TAXI 28R L`) approves it.

### Fixed

- Automatic arrival spacing behind an airborne same-runway leader allows the sim's measured runway occupancy: 75 s behind a jet or turboprop, 70 s behind a piston.
- Signature help for a command typed after a callsign (`UAL1 FH`) appears only once a space follows the command, as it does without one.
- A landing counts as clear of the runway once its tail passes the exit's hold bar, even on a shallow high-speed exit such as SFO 28R Q; the pilot calls clear once stopped.
- With automatic pull-up to the parallel runway, an exiting arrival taxis straight on to the parallel's hold-short, braking evenly, instead of stopping past the exit bar first.
- A `TAXI` to an aircraft holding on a runway starts where it stands and follows the runway to its turn-off, instead of jumping to a nearby taxiway.
- After a `LAHSO` stop, a `TAXI` whose route crosses the LAHSO runway is held until `CROSS`, the pilot reading back the hold short.
- `LAHSO` on a runway's second-named end, such as SFO 28R, measures the hold-short point and available distance from that landing end, not the far end.
- A `LAHSO` landing keeps its hold-short after turning toward an exit, never stops on the crossing runway, and calls "unable to hold short" when it cannot stop.
- Under `LAHSO`, a landing brakes evenly to the hold-short point instead of coasting at 40 kt and braking hard at the end.
- `SMAX` holds piston airplanes under their maximum cruising speed at any altitude, and common GA, turboprop and helicopter types fly their published limits.
- `CLANDF` after `LAHSO` stops at the hold-short point instead of rolling through it to the last exit or back-tracking across the crossing runway.
- After a `LAHSO` stop, `CROSS` releases the hold and an `EXIT` given while holding is kept for when it crosses.
- Under `LAHSO`, a landing no longer picks a shallow high-speed exit whose turn-off would cross the hold-short marking before leaving the runway.
- Types whose top speed varies with altitude (Dash 8 Q400, CRJ, Challenger 604, E170 and others) fly, refuse speeds and fly `SMAX` against the limit at their altitude.
- The Learjet 60, Gulfstream V, Fokker 50, KC-135, C-5M, C-141 and UH-60 fly their published speed limits instead of their class's.
- Angled hold-short bars near a second runway sit just outside that runway's holding area instead of falling back to the minimum standoff.
- A `DVIA`, `CVIA` or approach clearance keeps the assigned speed only when that speed actually applied with it or later, not one still queued or refused.
- Aircraft without an assigned speed hold their climb or descent airspeed to the crossover, then fly Mach, instead of exceeding their own climb Mach.
- A `CFIX` the departure's TDLS maintain already meets no longer assigns its crossing altitude, so the aircraft keeps flying the maintain.
- A landing with no reachable exit rolls to a planned stop on the remaining runway and asks to back-taxi, instead of steering toward a ramp or taxiway.
- A taxiing aircraft restored partway round a turn, from a rewind or an older recording, keeps following the turn instead of veering off it.
- A pilot who cannot see traffic answers "negative contact, looking" without naming the traffic's callsign on frequency.
- A takeoff clearance to an aircraft holding at an intersection departure point is read back with its taxiway: "cleared for takeoff runway 28R at J".
- The runway-change warning says whether the takeoff, line up and wait, or taxi clearance named the other runway.
- A pilot unable to fly an assigned speed names its limit rounded to 5 kt, and an unflyable `MACH` is answered in Mach.
- A speed given with an altitude in the same command block (`SPD 280, DM 110`) is judged at that altitude, not the present one.
- A command given with `CTO` or another tower command in one block (`CTO, SPD 230`) is applied or answered "unable" with a reason, never silently dropped.
- The Assign speed flyout offers only speeds the pilot would accept on its type.
- An aircraft holding at a bar painted closer to the runway than standard sends an arrival around only once it is well past that bar.
- A landing at an airport whose map has runways but no taxiways rolls to a stop and completes, instead of waiting on the runway forever.
- An aircraft established on the glidepath shows its descent as vertical speed, instead of 0.
- `TAXI C 33` to an aircraft whose nose is already past its 33 bar holds it in place, instead of crossing the runway's end to the far bar.
- `TAXI C D 33` and `TAXI C 33 HS C` from the aircraft's own 33 bar hold there with a note, instead of saying it cannot reach D or C.
- `FHN`, `CMN`, `DMN` and `SPDN` replace only queued commands for their own heading, altitude or speed, instead of clearing the whole queue.

## v0.18.1-beta [2026/11/05]

### Highlights

- In solo training, `AGAIN` and `AGAIN CS` ask a pilot to repeat its last transmission or its callsign.
- In solo training as approach, departure or center, IFR arrivals left level call "request lower" near their top of descent.
- `LA 600` clears an altitude-restricted low approach, and low approaches now level off before the threshold before climbing out.
- Assigned altitudes and crossing speeds are flown as given: without `CVIA` or `DVIA`, SID and STAR altitudes no longer move the aircraft, and `CFIX` and direct-to speeds resume correctly past the fix.

### Added

- In solo training, `AGAIN` asks a pilot to repeat its last transmission word for word, and `AGAIN CS` asks for its callsign only. With no aircraft selected, the pilot whose call awaits you, else the last to call, answers; spoken "aircraft calling, say again" always reaches that pilot.
- In solo training as approach, departure or center, an IFR arrival left level with no descent clearance calls "request lower" near its top of descent, and asks again until answered.
- `LA 600` clears an altitude-restricted low approach ("at or above 600"). The aircraft never goes below it, and the clearance is refused under 500 ft above the airport.

### Fixed

- A `CFIX` during a SID's opening legs is flown as a crossing at its fix, keeping the SID; an off-route or already passed fix is refused.
- A SID departure released with a `CTO` altitude or a TDLS "maintain" is no longer held below it at a SID leg's crossing altitude.
- `PTAC … PA` on a SID departure released with a `CTO` altitude keeps that altitude.
- `ASSUME` of a climbing live-traffic SID departure climbs via the SID, except maintain the feed's interim; a feed's assigned altitude below cruise is kept instead.
- Without `CVIA` or `DVIA`, an aircraft told to climb or descend and maintain levels there; a SID's or STAR's published altitudes no longer move it.
- With several crossings ahead, a climbing or descending aircraft levels at the nearest limiting crossing and resumes toward its assigned altitude once past that fix.
- `JARR` without `DVIA` keeps the aircraft at its altitude while it flies the STAR's route and published speeds.
- After a `CAPP` given on a STAR, the aircraft keeps its assigned altitude until it joins the approach, then descends for the approach's altitudes.
- A bare `CTO` takes a SID departure's altitude from its transition's TDLS clearance (climb via, except maintain, or maintain), never the initial-altitude dropdown.
- A bare `CTO` on a filed SID with no TDLS altitude warns the instructor: "no initial altitude for (callsign); assign one".
- A bare `CVIA` with no transition in the route climbs to the SID's common-route top, not an altitude from a transition the aircraft won't fly.
- An aircraft held short of a runway behind traffic crossing it is no longer released early because the crossing aircraft's stop was misjudged.
- When navigation data finishes loading after a scenario loads, the main radar centres on the scenario's airport instead of the facility area's centre, unless it was already panned or zoomed.
- A speed assigned during a 360, 270, S-turn or VFR hold stands: reaching the hold fix or ending the maneuver no longer changes it.
- A departure leg that ends on a VOR radial turns where the chart puts that radial, measured with the VOR's published variation.
- A hold-short stop that falls on a curved taxiway fillet sits on the painted curve, not up to 15 feet off the pavement.
- A direct-to with crossing speeds returns the aircraft to its earlier speed after the last fix that carries a speed.
- A direct-to with crossings onto the active STAR's fixes keeps the STAR from there, and the descend via too when `DVIA` shares the transmission.
- In a hold or inside 5 miles on final, passing a crossing fix keeps the holding or approach speed instead of returning to an earlier speed.
- A controller crossing speed on a fix inside 5 miles final ends at the 5-mile point, and the aircraft never speeds up afterwards.
- Under `SPD`, `MACH` or `SMAX`, an aircraft holds its assigned speed or Mach until it must change speed for a controller's crossing, then crosses the fix at it.
- An aircraft holding a Mach keeps it until the holding fix, then flies its holding speed in the pattern.
- A direct-to with crossing speeds is refused inside 5 miles final, as `SPD` is; one with altitudes only is accepted.
- `MLT` and `MRT` on the ground before a takeoff clearance are refused, so they never move the departure runway or re-route the taxi.
- `CTO, MLT 28L` and `CTO; MLT 28L` fly as `CTO MLT 28L`: the aircraft departs the runway its readback names, then flies the pattern.
- `MLT` or `MRT` after a takeoff clearance, still on the ground, flies the closed traffic from the cleared runway, keeping its pattern runway and altitude.
- A widebody holding at an angled hold bar no longer reads as fouling the runway when its wingtip sits beside the painted line.
- Traffic taxiing past a runway's end, or on a parallel taxiway through a short stub, no longer reads as fouling that runway.
- In solo training, pilot voices say approach names as charted ("ILS runway two eight right", "VOR Alpha") instead of spelling them letter by letter.
- `CROSS` at a hold short is refused when the aircraft has no airport ground layout, instead of releasing the hold with no crossing planned.
- An aircraft cleared for takeoff while lining up behind `LUAW` rolls into its takeoff without slowing, and `CTOC` during that line-up stops it, braking onto the centerline when a `LUAW` releases it again.
- `CLANDF` is cancelled when the aircraft is vectored off the final approach, and refused once it has flown past the runway's far end.
- In solo sessions, rewinding, or a room restored after a server restart, restores the frequency as it was. Pilots no longer speak lines from the abandoned timeline, and a pilot still awaiting a reply keeps its turn.
- On a low approach (`LA`), the aircraft levels off before the threshold, at 100 ft (150 ft for a jet). It holds that height for about 10 seconds before climbing out, instead of descending as if to land.
- An aircraft held level over the runway on a low approach answers "unable, too high to land" to `CLAND`, `TG`, `SG`, `COPT` or `LAHSO`, and continues its low approach.
- If YAAT stops while updating the GPU speech-recognition runtime, the next start puts the previous copy back instead of leaving GPU speech uninstalled.
- The DH8C and Q400 (DH8D) are held to their certified maximum speeds.
- Aircraft with no FAA approach speed, such as the C-5M and F/A-18, fly their real approach speed instead of one about 20% too fast.
- An aircraft leaving a runway still counts as on it until its tail, not its nose, has passed the exit's hold-short marking.
- A hold short handed over too late to stop for after a runway crossing gets an immediate "unable to hold short, stopping" from the pilot.
- A crossing pilot no longer reports clear of the runway on an offset crossing while its tail is still inside the far hold-short marking.
- `SPD` below the runway-crossing speed caps the crossing, even with `CROSS … EXP`.
- A speed instruction given after a `CFIX` crossing speed now replaces that speed, instead of the crossing restoring the old speed past the fix.
- A speed instruction sent with a `CFIX` (`CFIX PMD 110 250, RNS`) takes effect past the fix, after the crossing speed.
- Restating a crossing speed on the same fix keeps the speed to resume past it.
- An aircraft on an extended upwind told to follow traffic already on crosswind holds its upwind until behind it, instead of cutting inside.
- A runway no traffic pattern could clear, such as 33 beside Oakland 28R right traffic, no longer shrinks the pattern or draws the pilot's crossing warning.
- In solo training, an IFR departure cleared to a maintain checks in "leaving 2,000, climbing to 5,000" instead of "climbing via" its SID; climb and descent check-ins now say "climbing to" or "descending to".
- `DVIA` given while an aircraft is still on its departure procedure now starts the descent along the arrival.
- A route change, 360 or 270 that drops a crossing fix, direct-tos with crossing speeds included, returns the aircraft to the speed the crossing replaced.
- A crossing that needs a steep climb or descent is met by the time the fix is passed, and pattern entries reach pattern altitude before turning in.
- A departure climbing via its SID whose route ends at a SID ceiling fix climbs on to its top altitude instead of levelling at that fix.

## v0.18.0-beta [2026/11/02]

### Highlights

- Speech recognition runs a new, more accurate model by default (rasr-parakeet), with Fast and Accurate modes on CPU or GPU.
- Settings › Speech benchmarks each speech model on your machine and applies the one you pick.
- Aircraft in closed traffic tighten their pattern to stay clear of another runway's corridor, or warn that they cross it.
- CRC's ASDE-X raises vNAS's opposite-direction and converging alerts, and its alert texts and triggers now match vNAS.

### Added

- An aircraft in closed traffic tightens its pattern to stay clear of another runway's corridor, or warns once that its pattern crosses it.
- An ARTCC's airport file can list the taxiways that raise CRC's ASDE-X taxiway-landing alert; an airport without a list alerts on any taxiway.
- Speech recognition now runs rasr-parakeet by default, in Fast or Accurate mode on CPU or GPU, downloaded from Settings › Speech.
- Without the speech model downloaded, the status bar links to Settings › Speech; Speech Debug shows the model, mode, device and each press's callsign decode.
- In Accurate speech mode an unclear callsign is never staged: the status bar says "Say again" and Enter sends nothing until you edit the text.
- Settings › Speech and Speech Debug say why speech recognition fell back from the GPU to the CPU when the model loaded.
- Settings › Speech can benchmark each downloaded speech model on this machine, beside reference accuracy figures, and apply the row you pick.
- `CROSS 28R` held short of a taxiway crosses along it past the far bar; `CROSS 28R, CTO 28L` carries the crossing into the takeoff.
- CRC's ASDE-X raises vNAS's opposite-direction alerts (`OPP DIR TAXI`, `OPP DIR DEPARTURE`, `OPP DIR LANDER`) for aircraft closing head-on along a runway.
- CRC's ASDE-X raises `CONVERGING` when a landing meets a departure, or another landing, on a converging runway, naming both runway ends.

### Changed

- `CTO` and `LUAW` take the runway as their first argument (`CTO 28L`, `CTO 28 330`); `RWY` is refused, and older recordings replay as recorded.
- In solo training, pilot voices say Bay Area fixes, SIDs and STARs by their radio names ("Nimitz Five", SERFR "surfer"), and Accurate speech mode hears them.
- Speech recognition expects GA callsigns by the type names controllers use: Twin Comanche, Archer, Warrior and Stationair.
- The solo pilot voice loads at startup, and a speech model changed in Settings loads after Apply, both in the background without freezing the window.

### Fixed

- A `CFIX` or constrained `DCTF` speed replaces a `MACH` hold until its fix, and the Mach resumes past it; `WARP` ends the hold.
- A `MACH` hold hands over to an indicated airspeed at or below FL240 instead of riding the type's maximum speed down the descent.
- An `HS` too late for the usual set-back stop is accepted when the aircraft can still stop with its wingtips short of the painted marking.
- An aircraft that stops past a hold-short bar reports holding position on its taxiway, never "holding short", and still calls ready to taxi.
- Speech recognition no longer fails on a transmission that carries ten or more spoken digits in a row.
- A bare `CVIA` climbs to the facility's TDLS altitude even when a new navdata cycle renumbered the filed SID (NUEVO8 to NUEVO9).
- `CAPP` after `JFAC` or `JLOC` cancels assigned speeds like any approach clearance, keeping and restating a standing in-trail reduction.
- An arrival given a crossing below its altitude no longer climbs toward a higher STAR window beyond that fix.
- On a STAR or SID, with or without `DVIA`/`CVIA`, an aircraft holds its speed and slows just in time for each published speed restriction.
- A descending aircraft slows to 250 knots before crossing 10,000 ft, levelling briefly at 10,000 when it is too fast to slow in time.
- A `TAXI … HS {taxiway}` with no destination taxis to the hold-short bar and holds there, instead of stopping short and never holding.
- `TAXI C 33` given to an aircraft already holding at a runway 33 bar on C holds it there instead of crossing the runway's end.
- A crossing between taxiways that meet a runway at offset points goes straight over, and only its sharpest corner decides whether the type fits.
- A speed given with an approach clearance, `CVIA` or `DVIA` in one transmission is kept, in any order and across a rewind.
- Under `DVIA` or `CVIA`, a controller's crossing speed ends at its fix; the aircraft then flies the procedure's published speed, not a lasting ceiling.
- A crossed published "at or above" speed survives a re-issued `DVIA`, `CVIA`, `RNS` or `RPS`, ending on a heading, a direct or leaving the procedure.
- An aircraft handed to the student without a flight plan now arrives with a filed VFR plan and discrete code, so its handoff works.
- `GIVEWAY X TAXI …` waits in place until X has passed wherever the two routes cross or meet head-on, at any angle, then moves up.
- `LUAW` at a taxiway hold short taxis onto it and lines up at the intersection, named in the readback and the later `CTO` ("at echo").
- `CTO` at a taxiway hold short is refused with "unable, traffic on E" while another aircraft stands on that taxiway; re-issue it once clear.
- The taxi that `CTO` or `LUAW` starts from a taxiway hold short accounts for traffic and active runways, and pre-clears no crossing.
- `CTO 33` or `LUAW 33` at a taxiway or crossing hold uses 33 when reachable; one needing a crossing first is refused, anything else queried.
- CRC's ASDE-X alerts read as vNAS sends them (`RWY OCCUPIED`, `RWY CLOSED`, `RWY CLOSED, GO AROUND`), one per conflicting pair, with no `RWY INCURSION` alert.
- CRC's ASDE-X alerts fire as vNAS's do: departures from 50 kt, arrivals from about 1 NM out, never a lined-up or stopped aircraft.
- A `TAXI` given on a curved fillet that ends at a runway hold bar now stops the nose at the hold line, not past it.
- An assigned speed or `SMAX` now ends at touchdown, so a touch-and-go or stop-and-go climbs out at pattern speed.
- An exact `SPD` held back by the 250-knot limit below 10,000 feet or the aircraft's top speed is flown again once that limit lifts.
- A jet or turboprop flying base very slowly (after `SPDN` or a scenario speed) no longer halts the simulation, descending as steeply as drag allows.
- Clicking a runway's threshold marker in the Ground view taxis to that end's full-length hold short, not the one nearest the aircraft.
- Clicking a taxiway point between a runway and its hold line offers that exit's hold short for departure, not a taxi stopping past the line.

## v0.17.2-beta [2026/10/30]

### Highlights

- Pilots, terminal messages and menus name a runway by its active end ("1L", not "19R").
- Solo: frequency busyness follows how much dead air is left, and other pilots wait for your readback before keying up.
- `HOLD` to a `FOLLOWG` follower ends the follow, and a follower holds and crosses only along its lead's path.
- Ground view: right-clicking a runway end's marker offers taxi for departure, and the right-click picker lists the hovered target first.

### Changed

- In solo sessions, how busy the frequency sounds now follows how little dead air is left, counting your transmissions and pilots' say answers, not how many calls were made.
- In solo sessions, a second airborne pilot now and then checks in a few seconds after the first, before you have answered it.
- `HOLD` to a `FOLLOWG` follower (after `CROSS 1L 1R; HOLD`, once clear) ends the follow; `RES` answers "unable, request taxi instructions" until `TAXI` or `FOLLOWG`.
- A `HOLD` mid-crossing stops short of the next runway's hold line; an aircraft left with its tail on the crossed runway reports not clear of it.
- Pilots, terminal messages, status lines and the Cross menu name a runway by its active end when the active runway list names one ("1L", not "19R"); a typed end is echoed.

### Fixed

- A taxi across a runway through linked taxiway stubs, such as CMH `TAXI E4 F3`, is accepted as one crossing and reads back without "on 10L".
- At an ASDE-X airport on LIMITED safety logic, RPO occupied-runway warnings and solo line-up scoring apply again, as on any non-ASDE-X airport.
- CRC's ASDE-X display no longer keeps closed runways or safety-logic alerts after a rewind, a scenario restart or an unload.
- An IFR departure flying a SID's coded legs with no altitude assigned levels at the SID's initial altitude, instead of climbing toward cruise.
- `CMN` during a SID's coded legs holds the forced altitude and keeps the aircraft on the SID, instead of cancelling it.
- In solo sessions, other pilots no longer cut in before the pilot you just instructed has read back.
- A pilot who can't see called traffic stops looking after two minutes or on landing, and says it still has no contact, instead of reporting it in sight minutes later.
- CRC's ASDE-X arrival-alert inhibit for a tower position now lapses after 3 minutes and clears when the runway configuration changes, as on vNAS.
- An `ARWY` change to an ASDE-X airport's runway configuration is no longer reverted when a CRC display that hasn't caught up closes a runway or inhibits alerts.
- Playing back a recording now shows its recorded ASDE-X closed runways, inhibits and runway-configuration changes on CRC.
- A wrong-side jet or turboprop pattern entry adds or drops its teardrop when the pattern altitude changes before it crosses midfield.
- A `CM`/`DM`, or an option clearance with an altitude, given in the pattern now holds the rest of the circuit at that altitude, not the published one.
- A `FOLLOW` onto the runway an option clearance armed (`COPT MLT 28L 20`) flies that clearance's pattern altitude, and a `CM`/`DM` during the follow takes precedence.
- After a rewind, restart or recording load, a saved recording starts on the weather the session began with, not the room's weather at that moment.
- A rewind replays the session's weather as it was at that second, including a weather clear, so replays and exports match the live run.
- A room whose checkpoint fails to restore after a planned server restart is removed instead of being left half-built.
- Typing one run-delay bound or the auto-accept delay no longer undoes another instructor's change to the other half; it shows at once.
- Speech recognizes "maintain maximum forward speed" as `SMAX`.
- The ground view's Taxi here to a point past a runway crossing is accepted, holding short of the crossed runway, instead of refused.
- Right-clicking a runway end's marker on the ground view offers taxi for departure on that runway, instead of a nearby taxiway point's crossing choices.
- The ground view's right-click picker lists what the cursor is on first: the hovered datablock, else the hovered parking spot or stand.
- With the ground view's YAAT layout hidden, a click near a runway end no longer opens that end's menu, since no marker is drawn there.
- A `FOLLOWG` follower holds short only at hold lines on its own path, not at another runway's hold line beside it, so its Cross crosses where the lead did.
- Push to now offers pushes of up to 700 ft (was 600), so a stand like KOAK 5 offers its push onto S with both facings.
- A `FOLLOWG` follower's `CROSS` crosses along its follow route and refuses a runway not on it; a `CROSS` for a runway ahead pre-clears it.
- A runway crossing that ends where its route runs out no longer stops with the nose past another runway's hold line.

## v0.17.1-beta [2026/10/29]

### Highlights

- Hold-short bars now sit on the tower-cab map's painted hold lines, or back from the runway by the standoff its painted lines measure.
- Aircraft refuse speeds they cannot fly and never exceed their type's limits; `SMAX` flies their maximum forward speed.
- Right-click menus open flyouts, All Commands is grouped by task, and every row shows the command you would type.
- Solo pilots sound more natural: readbacks get terser and quicker as the frequency gets busy.

### Added

- Favorites have an **All** category, whose favorites show on every tab.
- In solo sessions, the Session setup popup asks which positions you work below your own; Session settings › Positions you work changes it later.
- A scenario sidecar can settle the solo student's lowest worked position with `studentLowestPosition`, so the student is not asked.
- In solo sessions, when you work Delivery or Ground, an uncleared IFR departure asks you for its clearance before pushback; aircraft a preset already moved count as cleared.
- Turning off Show quick command icons (Settings › Input › Quick commands) lists the right-click menu's quick commands as text rows under category labels.
- Quick commands offer Squawk normal to an aircraft on standby on the ground, and Squawk assigned code to one squawking the wrong code.
- The quick-command strip shows every command with an icon, six to a row, grouped under small category labels.
- `SPD RFAS` reduces to final approach speed as `RFAS` does, and `SPDN RFAS` sets that speed at once.
- Auto cross-runway has a third choice, Inactive runways only: crossings of runways not named active are pre-cleared, routes already under way included, and active ones held short.
- `REPORT MIDFIELD` has a pattern aircraft report midfield downwind on every circuit until cancelled with `REPORT OFF MIDFIELD`.
- Bug report bundles record which YAAT server the session ran on, so a report can be traced to that server's logs.
- Renaming a GitHub issue renames its linked Discord thread to match, keeping the resolved mark and retrying when Discord limits renames.
- `REPORT OFF 5 FINAL` and `REPORT OFF SUNOL` cancel just the mile-final or fix report, and `REPORT` accepts long reporting-point names such as `OAK30NUM`.
- `PTAC L240 030 ILS28R` and `PTACF R180 …` force the turn direction, and the pilot reads back "turn left heading two four zero".
- The Favorites Editor's Duplicate to... copies the selected favorites into another set as independent copies, and Duplicate set... copies a whole set.
- The favorites bar's Sets menu orders Global, airport, scenario and named sets with ▲/▼ arrows, and layouts and favorites exports keep that order.
- `RPS` resumes published speeds, also undoing a `DSR`, and on a STAR holds the last published speed crossed until the next restriction.
- `SMAX` (`BFS`, `MAXSPD`) flies the aircraft's maximum forward speed, just under its redline and past the 250 kt limit, shown as `MAX 330`.

### Changed

- Aircraft refuse speeds they cannot fly, naming their limit, and never exceed their type's certified Vmo/Mmo or Vne; `SPDN` still forces any speed.
- Older jets fly slower, more realistic approach speeds.
- An assigned speed now outlasts `CM`, `DM` and VFR altitude clearances; only `RNS`, `RPS`, `DSR`, a via clearance, an approach clearance or a new speed ends it.
- A bare `TAXI B` to a crossing taxiway holds short of B instead of stopping in the intersection; one rolling too fast to stop says unable.
- `CTO` while holding short of a taxiway that reaches the runway now makes an intersection departure from it, read back as "at echo".
- A taxi readback stops at the first hold short and reads every runway crossing explicitly; a covered `CROSS` joins the taxi's readback.
- Generated hold-short bars sit on the tower-cab map's painted hold lines, or where no line is painted, back by the standoff the runway's painted lines measure.
- Hold short of… offers a stop before each turn onto a taxiway the route names, such as T on a route S T U W.
- The Session setup popup offers an airport whose scenario implies only arrival runways those runways for departures and arrivals both.
- In solo sessions, a scenario's IFR runway-spawn departure at an untowered field no longer departs on its own; it waits lined up for release.
- Join STAR opens a flyout with a tab per STAR, and the menus' "(other)" list items are gone.
- Cleared visual, offered to IFR aircraft only, lists only visual approaches: the aircraft's own runway first, then landing runways, the others under Non-arrival runways….
- Pattern entries open a runway flyout on the assigned runway, and Cleared for takeoff ends in a Custom box.
- Squawk opens a flyout led by a code box that refuses an invalid code, and Ask pilot to say… ends in a Custom box.
- Scratchpad… opens a flyout led by a box holding the present scratchpad, held to the facility's length, then Clear Scratchpad 1 and 2.
- Warp… opens a flyout of fix, heading, altitude and speed boxes, where heading, altitude and speed are optional; it is offered to airborne aircraft only.
- Report when… opens one flyout: Stop rows for armed reports, turn reports, mile-final chips, a fix box, and nearby reporting points (VFR) or route fixes (IFR).
- One Report when… quick command replaces At N-mile final… and At fix… in the default lists, with a dot while a report is armed.
- All Commands groups commands by task, such as Runway, Taxi and Vectors; Track, Data Block, Squawk, Display and Draw route move into it.
- Every right-click menu command row shows the command you would type, in your command scheme's own alias.
- In solo sessions, your own transmissions count toward how busy pilots judge the frequency, and a rewind keeps that judgement.
- In solo sessions, pilots speak about 10% faster than your Speech Speed setting while the frequency is busy.
- In solo sessions, the terminal always shows the full readback; only the spoken one shortens on a busy frequency, keeping every number and direction.
- In solo sessions, an N-number pilot may read back with a short callsign ("november three alpha bravo") once you've acknowledged its call.
- In solo sessions, pilots on a busy frequency often read back a contact frequency grouped, such as "twenty five thirty five" for 125.35.
- Solo pilots vary spoken readbacks, approach, PTAC, visual and follow clearances included, with frequency load: chattier when quiet, terser when busy ("cleared ILS two eight right"); speeds read digit by digit.
- A readback of two or more instructions never uses chatty wording, and stays terse on a busy frequency.
- A climb or descent given outside the final approach fix keeps an aircraft's approach, held until established; inside the fix it still cancels the approach.
- A bare `GA` in a procedure turn, a hold or outside the final approach fix is refused, the pilot asking for vectors.
- `GA RH`, `GA MLT` and `GA MRT` end an approach clearance, as a go-around with a heading does.
- The Favorites Editor's Add to... button is now Link to..., since the favorite it adds is the same one in both sets.

### Fixed

- Aircraft crossing a runway now brake onto a hold short or route end just past the far side instead of overrunning it or stopping dead.
- A server built from older source than the client now logs each request it refused and says to update, instead of failing silently (Save Bug Report Bundle).
- A touch-and-go counts as a departure once it lifts off, and a stop-and-go once stopped, in auto go-arounds, takeoff warnings and solo scoring.
- A takeoff clearance warns when a touch-and-go or low approach is still inbound over the runway from the opposite direction.
- A low approach above 400 ft no longer holds the runway for the simulated tower or a runway crossing.
- An aircraft whose crossing ends at the far hold line rolls straight on until its tail is clear, instead of stopping inside the line where no command could move it.
- An aircraft cleared for closed traffic onto another runway no longer counts as on its takeoff runway once it flies the pattern, so arrivals there stop going around for it.
- An open favorites edit or add flyout stays open when the bar refreshes, such as when the selected aircraft is deleted.
- A bare `TAXI` naming only the aircraft's own taxiway is refused, instead of crossing the runway it was holding short of.
- An arrival exiting SFO 28R onto Q pulls up to hold short of 28L, so a bare `CROSS` works there as it does at K.
- A bare `TAXI B` given just past a hold-short bar taxis the way the aircraft faces instead of turning back across the runways.
- `GIVEWAY` holds the aircraft short of where its route meets the traffic's, however far off or crossing at any angle, until the traffic has passed.
- `TAXI C 28R` from an SFO gate holds at C's own full-length 28R bar instead of turning onto C2, 582 ft up the runway.
- A solo student on Ground no longer gets tower calls; a simulated tower clears your transferred departures for takeoff and clears arrivals to land.
- In solo sessions, a refused RPO-only command such as `CLANDF` shows only its terminal error; the pilot no longer reads the refusal back as "unable".
- An aircraft finishing a runway crossing behind stopped or slowing traffic brakes to a normal stop behind it, instead of stopping dead.
- An aircraft cleared across a runway starts its crossing at the hold line, not up to 90 ft short, so `GIVEWAY` stops it before the runway.
- `TAXI` and `TAXIAUTO` to a runway, and `ATXI`, end at the full-length holding position on the aircraft's own side, never across the runway.
- A landing aircraft that reads back a standard exit now takes it, instead of answering "unable" at the turn and rolling to a later exit.
- An aircraft leaving a runway by an exit, a crossing or `CLRWY` brakes smoothly to rest with its tail 10 ft past the hold-short line.
- An automatic exit skips a crossover too short to clear; an explicit exit or `CLRWY` there stops short of the next runway and reports not clear.
- Right-click menus and flyouts open on top of a window pinned always on top, such as a pinned Ground View, instead of behind it.
- One CRC, vEDST or Tower Cab client losing its network no longer freezes every room on the server; the stalled client is dropped instead.
- A rewind no longer doubles a scenario's VFR arrival and overflight generators, so those aircraft keep spawning at their authored rate.
- `SPDN` and the other speed commands keep an aircraft's approach clearance on every leg, final and procedure turn included.
- `TG`, `SG`, `LA`, `CLC`, runway exits, `FOLLOW`, a bare `WAIT` and `CIFR` keep an aircraft's approach clearance.
- A go-around with a heading and no altitude climbs or keeps its altitude, never descending.
- An `EXP` to an altitude the pilot is unable to fly leaves the approach in place.
- Popping out a second vStrips tab while the vTDLS tab is selected no longer leaves the main window showing a blank tab.
- `SPDN` cancels an assigned Mach, so the aircraft keeps the forced speed instead of returning to the Mach.
- A spoken "disregard" no longer drops the instruction after it when the retracted part had a misheard runway.
- Speech recognizes a GA callsign said last whose final letter was misheard ("…, november 9225 lien" for N9225L), as it already did when said first.
- A crossing restriction at or above or at or below with a speed, such as `CFIX SUNOL A049 250`, now reads back its speed.
- A crossing restriction given with `DVIA` or `CVIA` keeps the altitude to resume after the fix when that via clearance is deleted or refused before it starts.
- A crossing restriction no longer climbs or descends an aircraft back to an altitude it already left once it is past the fix.
- An at-or-above or at-or-below crossing the assigned altitude already satisfies keeps that altitude: `DM 120; CFIX X A110` stays at 12,000.
- Admin views no longer show stray delayed spawns while a room rewinds or loads a recording.
- Changing a pilot's voice type updates CRC's ASDE-X, SAID, ground and parked STARS displays at once, even for an aircraft standing still.
- CRC's ASDE-X safety logic works from scenario load, on the runway configuration the active runways select, and follows active-runway changes.
- Under CRC's LIMITED runway configuration, ASDE-X raises only closed-runway alerts, as CRC does.
- ASDE-X safety alerts reach only their own facility's displays and name the runway end the arrival or departure is using.
- CRC's ASDE-X display shows the green hold bars at the loaded airport, lit while an arrival inside 1 NM or a rolling departure uses the runway.
- Warp… no longer sends an aircraft at 800 ft to 80,000 ft.
- Solo pilots read back approach clearances with their approach and runway, such as `cleared ILS runway two eight right approach`, for CAPP, CAPPSI, JAPP, PTAC and EAPP.
- `DVIA` and `CVIA` cancel a speed assigned earlier, crossing speeds included, and resume published speeds; a speed given with them, such as `SPD 250, DVIA`, stands.
- An approach clearance cancels a speed assigned earlier, crossing speeds included, unless restated with it, such as `SPD 210, CAPP I30`, and flies the approach's published speeds.
- `RNS` on a STAR holds the last published speed crossed until near the next restriction, instead of speeding up to the default.

## v0.17.0-beta [2026/10/22]

### Highlights

- Most right-click commands open live flyouts instead of lists or popups: headings, altitudes, speeds, fixes, approaches, holds, airways and traffic.
- Ground flyouts preview the route as you point: Taxi to runway, Hold short of, Give way, Follow, exits and preset taxi routes.
- Load Live Weather fetches NOAA GFS winds aloft that vary across the airspace.
- Bug report bundles hide names, VATSIM IDs and server addresses, and keep the last three sessions' client logs.

### Added

- Airport sidecars can name the taxiway a stand's lead-in joins (`standLeadIns`), for stands the ground map draws no lead-in line to.
- Load Live Weather fetches NOAA GFS winds aloft that vary across the airspace; saved files keep the grid, and the METAR window names the source.
- The right-click menu offers Resume taxi for an aircraft held while taxiing or following.
- A feed tool's room list shows each room's member count, aircraft count and whether it is paused.
- A server run from source accepts VATSIM sandbox sign-ins for the feed tools' room list.
- Helicopters get Air taxi and Land quick commands, each opening a live flyout of pads, parking, spots and runway holding positions with a filter box.
- `LAND $spot` lands a helicopter at a taxiway spot and holds it there.
- `EAPP VIS28R` tells a pilot to expect a visual approach to a runway, and a later bare `CAPP` clears that visual.
- `CVA {airport}` clears a visual approach to an airport without a tower; the pilot picks the landing runway by wind and active runways and reads it back.
- Solo training scores a takeoff or landing cleared with another aircraft on, crossing, lining up on or past the hold line of that runway.
- `TAXI`, `TAXIAUTO` and `CROSS` take a trailing `EXP` for "without delay": the pilot reads it back and taxis or crosses faster, supers and heavies excepted.
- A `TAXI` after a push that leaves the aircraft facing away from the route warns that it turns about, naming the `PUSH` that would have faced it.
- vStrips racks can be auto-sorted (`RACKSORT`, or Auto-sort this rack): tail numbers then airlines A–Z, a moved strip landing in its sorted slot.
- Settings › Terminal can clear the terminal whenever a scenario loads or restarts, keeping the load's own warnings; it is off by default.
- The docked terminal keeps the size you drag it to across restarts and pop-outs, and saved layouts remember it.

### Changed

- Report field in sight is a quick command for IFR aircraft holding or going around too, and gives way to Cleared visual once the pilot reports the field.
- In solo training, a jet or turboprop parked at a push-back stand asks "request pushback" instead of calling ready to taxi; `PUSH` or `TAXI` answers it.
- A `PUSH` whose path passes too close to a parked aircraft is still accepted, and its readback warns "(holds short of {callsign})".
- The right-click menu names the pointed quick-command icon in the line under its title, with no gap above the icons, and Command… and Note… follow the icons.
- Release (HFR) and Check release window are the first icons in the menu's quick-command strip, also on a delayed spawn's menu.
- Give way to… and Follow… open live flyouts of nearby ground traffic, refreshed each second; Follow adds a filter, and an empty list says why.
- Pointing at a Give way to… or Follow… row previews both routes on the ground view, ringing where they meet, and highlights that aircraft on the radar.
- Hold short of… opens a live ladder of the bars on the aircraft's route, nearest first; pointing at a stop highlights its bar and previews the route there.
- Preset taxi route opens a live flyout of the airport's presets, nearest first, each showing its taxiways, distance and command; pointing previews the route.
- Taxi to runway opens one tabbed flyout, a tab per runway end listing its entries; a tab whose search failed retries only when clicked or entered.
- Exit left and Exit right open live flyouts of the exits ahead with distance and turn-off angle; on final an Exit at box suggests the runway's exits.
- Every approach command (Cleared, Expect, Join, straight-in, force, Join final course) opens a tabbed flyout, a tab per runway, under the default approach.
- A ground point menu's Taxi here and Taxi to runway open flyouts of routes with distance and runways crossed, targets nearest the click first.
- Fly heading and the turn commands open one flyout with a compass rose, a heading box, left and right degree chips and Present heading.
- Maintain altitude opens a live flyout: an altitude box over the marked altitude list with its MVA line; Temporary altitude and Cruise open one-box flyouts.
- Assign speed and Speed… open one live flyout: a knots box, Resume normal and final approach speed, and knots and Mach chips.
- Direct to and Append direct to open a live flyout: fix box, route ahead with distance and bearing, nearest matching fixes as you type.
- Cross fix and Depart fix open live flyouts: a fix box with altitude and optional speed, or heading, sending complete `CFIX` and `DEPART` commands.
- Hold at fix opens a live flyout: inbound course defaulting to the arrival course, leg chips opening on the altitude standard, turns, and a spoken-style caption.
- Join airway opens a live flyout: an airway box, the filed airways, then airways nearby, each naming the fix the aircraft joins after intercepting.
- Join radial outbound and inbound open one flyout: nearby VORs with the radial the aircraft is on, a radial box and a compass rose.
- Left and right 360s at fix share one fix flyout with a side toggle, offered to VFR aircraft aloft.
- PTAC… opens a live flyout: a PTAC / Forced toggle, heading and altitude boxes that leave `PH` / `PA` when empty, and the destination's approaches.
- Report traffic in sight… and Follow traffic… open live flyouts of the eight nearest airborne aircraft; pointing at a row rings it on the radar.
- In solo training, Report traffic in sight… opens a flyout where the student types the advisory, helped by a builder and an optional live check.
- Report field in sight… opens a flyout to give the field's clock and miles, pre-filled with the true values in RPO; Enter sends `RFIS {clock} {miles}`.
- Follow traffic… is offered to any VFR aircraft aloft and in All Commands › Approach; traffic not reported in sight is greyed unless Force is on.
- Initiate handoff… and Point out… open flyouts of the staffed positions grouped by facility, yours first, each row showing code, name and frequency.
- All Commands › Hold offers Hold at fix… to IFR aircraft in the air, opening the same flyout as the quick command.
- `APT` given to an airborne aircraft also switches it to the new airport's ground map, so a following `LAND` or `ATXI` resolves names there.
- `PTAC PH` keeps an assigned heading the aircraft is still turning to, and its turn direction, reading back "Fly heading"; `FPH` is unchanged.
- `CM` and `DM` cancel any climb via or descend via, not only the one in their own direction.

### Fixed

- Tower Cab 3D always joins the room it is currently offered, even when its user switches rooms while it connects.
- Clicking the highlighted first entry of a pick list, such as Cleared visual or Join STAR, sends it instead of doing nothing.
- vTDLS in light mode shows its editor's dropdowns and buttons, which vanished on the white panel in the browser; both modes now look the same on desktop and browser.
- A bare `CVIA` clears the assigned altitude and climbs to the SID's top altitude from the ARTCC's TDLS settings, never to filed cruise or the takeoff altitude.
- `DVIA` clears the assigned altitude and replaces an earlier `CFIX` restriction with the STAR's, so nothing reverts to the old altitude; same-transmission crossings stay.
- `PTAC … PA` keeps the assigned altitude, else the present altitude rounded toward the climb or descent, never a STAR target, and records it as assigned.
- A `TAXI` across a runway with no destination ends on the far taxiway once the whole aircraft is past the hold line, not on the runway.
- A hold (`HOLDP`, `HPP`, `HFIX`) clears the assigned heading when it starts, so the data block drops it and a later `CAPP` flies the procedure.
- `HOLDP` flies the inbound course as the magnetic course it was issued, not as a true course several degrees off.
- `HOLDP` without a leg flies the altitude standard, 1½-minute legs above 14,000 ft, and `1.5M` legs parse on comma-decimal systems.
- Fix/radial/distance points, and `JRADO`, `JRADI` and `AT` radials, use the navaid's published magnetic variation, so `OAK135015` lands on SIWBI.
- A strip moved into a rack above an unused, empty rack shows in that rack on vStrips and CRC, not one rack lower.
- A `TAXI` between taxiways that do not meet refuses "do not connect" instead of detouring along a runway or an unnamed lettered taxiway (SFO `TAXI C3 S2`).
- A `TAXI` whose only junction is behind the aircraft refuses "no route … ahead", and a declared runway crossing a type cannot turn onto refuses "can't make the turn".
- An aircraft cleared onto a taxiway from a spot or the ramp no longer makes a U-turn through a fillet behind it to get there (SFO spot 10).
- A taxi to SFO gate D12 off taxiway A comes straight in from A instead of through the spot 6B alley.
- `TAXI C D F` at Oakland goes up D, holds short of 15/33 there, then crosses onto F, instead of detouring along C.
- Taxiing traffic gives way to an aircraft still leaving a runway, unless it stands in that aircraft's way out; a held one blocks only head-on traffic.
- A runway crossing keeps to an assigned `SPD` instead of always crossing at the normal taxi speed.
- An aircraft counts as clear of a runway only once every part of it, not just its main gear, is past the edge or hold line.
- `CVA 28R OAK` keeps its airport, `CVA FOLLOW` no longer reads as a runway, and a visual approach clearance reads back its runway.
- The web vStrips and vTDLS no longer fail when a timer is set or a conflict alert opens or clears in their room.
- At SFO, 28L and 28R arrivals now share crossover taxiway space, so an arrival no longer exits onto a crossover it cannot fully clear.
- An aircraft stopped short of a runway whose turn around would swing its nose or wingtips past the hold line holds and says unable instead.
- Instructions queued to run later (`JRADO`, `JRADI`, `DEPART`, an airway intercept) survive a rewind or a restored session instead of silently vanishing.
- A ground follower whose route meets its leader head-on waits short of the merge for the leader to pass instead of driving into it.
- `FOLLOWG` given to an aircraft already ahead of its leader on the leader's route is refused.
- A `FOLLOWG` follower behind a lead holding to depart holds short of that runway for departure, not as a crossing, and taxis on to the bar once the lead rolls.
- An aircraft crossing a runway behind stopped traffic brakes at its normal taxi rate, hard only when it must, instead of stopping abruptly.
- An aircraft cleared across a runway holds short when the far side has no room, says "holding short of runway X, traffic ahead", and goes once room opens.
- `HS` of a taxiway met at a shallow merge holds short before the earlier intersection and says how far back, instead of stopping on the crossed taxiway.
- A `TAXI` re-route given while an aircraft is crossing a runway keeps the crossing cleared, so it finishes crossing instead of holding inside the bars.
- `TAXI` to a stand another aircraft occupies names the occupant in the readback, and the aircraft stops short of it instead of getting stuck on it.
- `HOLD` during a runway crossing brakes firmly, reads back "holding position on runway X" when it cannot stop short, and no longer stops dead past the runway.
- `HS` to a taxiing aircraft answers "unable" only when a firm stop cannot make the line, then brakes firmly as short as it can.
- `EXIT W3`, `EL W3` and `ER W3` are read back as given ("exit left W3") instead of "exit when if able at on to W3".
- Loading, rewinding or seeking a recording runs on the recording's session settings, and a setting changed mid-recording reaches every client's Session Settings.
- After loading a recording, "No landing clnc" follows the recording's session, not your Auto Cleared-to-Land preference.
- `TAXI` and `TAXIAUTO` during the landing rollout take the exit the route implies and roll on into the route, instead of jumping the aircraft.
- With auto-cross turned on mid-session, an arrival still waits for your `CROSS` before re-crossing the runway it landed on.
- Two aircraft pushing back into each other no longer both stop for good: one keeps pushing while the other holds.
- The room title's ARTCC label now follows the room when a scenario or recording is loaded or unloaded.
- In replay, stepping by quarter seconds spawns delayed aircraft and fires timed presets in the same second as stepping by whole seconds.
- In replay, a recorded live-traffic aircraft appears once, with no extra PDC or printed strip the live session never had.
- ERAM coverage-loss coasts keep their 24 s through rewinds and aircraft removal, and a low handoff still shown as a normal track is auto-accepted.
- A rewind or replay during a line-up or clear-the-runway turn continues on the original path instead of restarting the turn.
- Bug report bundles include the client logs of the previous three sessions, so reopening YAAT before saving one no longer loses the session's log.
- Bug report bundles hide names, VATSIM IDs, initials, your Windows user folder and server addresses in the recording and logs, including people who left.
- Client log lines carry the full date, time and UTC offset instead of the time of day alone.
- An auto-delete no longer closes the Flight Plan Editor; deleting the aircraft it shows clears the editor and leaves it open.
- Scenario > Session Report opens its window instead of failing with an error.
- With RPO "show pilot speech" on, the terminal and speech bubble show the pilot's written line, not the spelled-out spoken form.
- An aircraft past a runway's hold line now fouls that runway: clearances onto it warn, and one sitting close in sends arrivals around.
- A number typed into the session settings flyout is sent once you stop typing, press Enter or leave the box, instead of once per digit.
- Solo traffic advisory replies spell out directions and positions, such as "westbound", "off your nose and to the right" and "on final".

## v0.16.3-beta [2026/10/15]

### Fixed

- After a push-back, `TAXI` turns the aircraft around instead of answering "unable, no room to turn around", and only a full reversal needs taxiway room.

## v0.16.2-beta [2026/10/11]

### Highlights

- `RES` pre-clears a taxiing aircraft's next taxiway or spot hold short before it stops, and the right-click menu offers Resume taxi.
- Tower Cab 3D joins your YAAT room without CRC and shows in Room Members.
- Arrivals exit toward the gate or parking their remarks name.
- A kick removes all of a person's connections and lasts through a planned restart.

### Added

- On request, the server operator can delete one user's uploaded speech recordings and saved restart rooms in a single step.
- A taxiing aircraft's right-click quick commands offer Resume taxi when a taxiway or spot hold short lies ahead.
- A feed consumer such as vTBFM can list the YAAT rooms its VATSIM user may see: their ARTCC's rooms and rooms they are in.
- Tower Cab 3D joins its user's YAAT room without CRC and shows in Room Members.

### Changed

- `RES` pre-clears a taxiing aircraft's next taxiway or spot hold short before it stops there; only `CROSS` pre-clears a runway hold short.
- A kick removes all of a person's connections until pulled back, tells CRC why, and survives a planned restart.
- The server now deletes opt-in speech recordings after 12 months, restart snapshots once restored (7 days at most), and log lines after 90 days.
- Arrivals whose remarks name their gate or parking exit toward it; on SFO 28R, cargo, registration-callsign and listed bizjet arrivals exit right.
- At SFO, listed bizjet operators asking to taxi in are sent to non-gate parking, like registration-callsign aircraft.
- The Join Room list names each room's ARTCC by its loaded scenario, else its creator's; the room title shows the same label as of joining.
- A taxiing aircraft held back by a parked or held neighbour shows the "→CALLSIGN (auto)" ground datablock badge.

### Fixed

- `PUSH` onto a taxiway whose end curves into the stand's lead-in, such as SFO F5's `PUSH T7A`, pushes straight back instead of being refused.
- Pilot position reports and terrain-height checks no longer miss a nearby airport lying due east or west of the aircraft.
- `HFROFF` releases held departures that had not spawned yet, so in solo an untowered IFR runway departure no longer asks again for release.
- A fresh `TAXI` or `PUSH` replaces the earlier queued taxi plan and pending ground `WAIT`/`GIVEWAY` instructions, so stale ones no longer fire later.
- Signing in while VATSIM is down reports VATSIM as unavailable instead of failing with a server error.
- A ramp taxi no longer routes through a neighbour's occupied stand and waits there forever; the reply names a blocked start.
- A pattern altitude given with TG, SG, LA or COPT now applies before a wrong-side pattern join, avoiding an unneeded teardrop.
- An option clearance naming another runway and altitude (`COPT MLT 28L 20`) keeps this circuit's altitude, applying the new one from the 28L circuit.
- The context menu's Temporary altitude, Cruise, Squawk and Speed popups refuse unreadable input with a message instead of crashing on `FL230` or `23,000`.
- The context menu no longer offers the For section while a delayed spawn is selected.
- The ground view's Hold short of… menu no longer lists the runway the taxi already ends at, whose row did nothing.
- The context menu's heading pickers and Warp popup start from the datablock's magnetic heading, so an unchanged Warp no longer turns the aircraft.
- Cleared visual approach defaults to the runway of an expected approach written in shorthand, such as `R28L` at KOAK.
- On ERAM, a tracked aircraft that squawks 1200 stays correlated, and an untracked filed aircraft on standby shows as an uncorrelated primary.
- `CTO` signature help no longer lists a "360 overhead" departure; `CTO 360` is cleared for takeoff, fly heading 360.
- Ground view: Taxi here to a taxiway node or intersection now stops at that node instead of the junction before it.
- Ground view: right-clicking a runway centerline node opens the runway menu, with taxi to either end for departure.
- In solo, a pilot told `FOLLOW` in the air now reads back "follow the traffic".
- CRC's SAID shows an aircraft without a flight plan, or off its assigned code as after `RANDSQ`, as unidentified: teal icon, callsign only.
- CRC's ERAM shows an untracked aircraft squawking a code other than its assigned one as uncorrelated, or a Mode C intruder in the conflict-alert band.
- A taxi restored from a recording or server restart whose route no longer fits the airport holds in position, taking ground commands and menus.

## v0.16.1-beta [2026/10/10]

### Changed

- Quick-command icons are larger in the right-click menu and drawn brighter on darker buttons, in menus and Settings alike.

## v0.16.0-beta [2026/10/09]

### Highlights
- Right-click menus lead with quick-command icons for the situation; their choices open beside the menu: Taxi to runway, Push back to, Cleared for takeoff, pattern-entry runways, exits ahead and smarter pickers.
- Settings is a searchable sidebar with OK, Apply and Cancel; Tools › Import / Export saves or loads every setting in one file, and the View menu groups windows, bars and layouts.
- Active runways: `ARWY` sets them for the room, a mentor is asked for them when loading a scenario, and Scenario › Active Runways… shows them.
- Solo departures call clearance delivery for their clearance, and IFR departures at untowered fields ask a radar student for release.

### Added

- Every aircraft right-click menu shows a state line under its title: phase, altitude, speed and runway, or taxiway and airport on the ground.
- A range/bearing measurement's label moves clear of data blocks and aircraft, pushing auto-placed data blocks aside while every side is covered.
- An aircraft's right-click menu leads with situational quick-command icons, named as you point, whose choices open beside the menu; others sit under All Commands.
- Right-clicking a taxiway, runway or the radar map with an aircraft selected leads with icons, such as Taxi here, Push to or Hold left.
- A ground aircraft's menu offers Taxi to runway: each runway's full-length entry, then intersections long enough for the type, with route and runway left.
- The point menu's title names the aircraft and the place, "UAL238 · B738 → HS 30 at W3", and the radar adds its distance and bearing.
- The radar point menu's Fly heading shows which way and how far the aircraft turns, such as "FH 270 · left turn, 40°".
- Report traffic in sight… lists the five nearest airborne aircraft with their clock position, distance and altitude.
- Quick commands show only what the aircraft can take: Cross names its runway and waits for the rollout to slow; Cancel takeoff stops at V1.
- Exit left and Exit right list the named exits ahead with distances, the planned one marked; on final, distances are from the threshold.
- Settings → Input → Quick commands edits each situation's right-click quick commands: add, reorder by dragging, reset, and add custom commands with their own label.
- Settings is a searchable sidebar of sections with links between related settings, a Reset section button on each, and OK, Apply and Cancel.
- Ctrl+Shift+L, G, R, E, C and M pop out or dock each view, and Ctrl+Shift+F toggles the favorites bar, from any YAAT window.
- Settings › Keys warns when two actions share a key and blocks OK until one changes.
- Ctrl+, opens Settings from any window; each view's right-click menu opens its section, and the mic and live-traffic status menus link to their settings.
- Settings › Speech has a Speed slider for the solo pilot voice, 0.75× to 1.5×; pilots now speak at 1.1× by default.
- Settings › Scenario defaults sets the solo parking call-up interval and arrival generator rate for new rooms, and lists the settings only the room changes.
- Tools › Import / Export… saves or loads your settings, macros, verbs, favorites, columns and layouts in one file; each feature's Import and Export buttons open it.
- Import / Export backs up all your settings to YAAT's backups folder before each import, and says what each item's import will change.
- With a solo student on clearance delivery, departures call for their IFR clearance, or a VFR departure naming a direction and altitude, instead of "ready to taxi".
- A beacon code (`SQ`, `RANDSQ`, `SQVFR`) or a PDC sent with `TDLSS` answers a departure's clearance request, so the pilot stops repeating it.
- In solo radar sessions, IFR departures starting lined up at untowered fields with no scripted takeoff ask for their release and wait in the Releases flyout until `REL` or `HFROFF`.
- In solo training with a radar student, unscripted runway departures at towered fields, or VFR at untowered ones, depart unprompted; RPOs launch them manually.
- Load Scenario's Local Files tab can load one scenario file directly and lists recent scenarios, marking moved or deleted files missing; Remove drops one.
- `ARWY OAK 28L 28R` sets an airport's active runways for the room (`D`/`A` prefixes for departures or arrivals only); `ARWY OAK` shows them, `ARWY OAK NONE` clears them.
- Loading a scenario in an RPO room asks the mentor for its active runways, pre-filled from its spawns, presets and expected approaches; a restart keeps them.
- Scenario › Active Runways… lets anyone in the room see and change the active runways, one row per airport.
- Each room serves its traffic as a VATSIM-style datafeed for tools like vTBFM; Tools › Copy traffic feed URL copies its address.
- Getting Started and the User Guide show screenshots of every step, including the terminal, timeline, taxi routes, vTDLS, Settings, Import / Export, layouts and CRC's environment list.
- Each ARTCC's scenario validation post on Discord lists airports whose ground map won't load or drops features, such as a misspelled feature type.
- Airport sidecars can set the stand departure for every stand on one side of a runway (`standDepartureAreas`), and a stand can be `Either`.

### Changed

- The Track submenu lists only what the track's state allows: Initiate Track, or handoff, point out and drop, Accept and Cancel, Acknowledge.
- `BREAK` echoes "Ignore ground conflicts (15 s)" in the terminal, matching its quick command.
- The ground view's Hold short of… lists every bar along the route nearest first, with its distance, one row per runway named by its active end.
- Pattern entries pick their runway from a flyout: active runways first, each drawn turned to its runway, and runways too short for the aircraft dimmed "short".
- Cleared for takeoff opens a flyout: VFR departures, turn direct a typed fix, and an initial altitude pre-filled from a filed VFR altitude.
- Approach menus offer the expected approach, or the assigned runway's ILS, in one click, and list the rest grouped by runway and type.
- Assign speed lists the aircraft type's own speed range, Mach numbers at FL240 and above, and Resume normal speed and Final approach speed.
- Maintain opens at the aircraft's altitude, marks climbs and descents, ends at its type's ceiling, greys altitudes below the MVA and jumps to typed altitudes.
- Right-clicking another aircraft puts the selected aircraft's traffic actions, such as Report in sight and Follow, in a For section at the top.
- Ground Follow… and Give way to… list traffic with type, state and distance, grouped Moving and Parked, highlighting the aircraft you point at.
- Direct to… lists the aircraft's route from the fix it is navigating to on, then the rest of its filed route and its destination.
- A taxi node's right-click offers Push route… and Push to only when a tug can move the aircraft there.
- Push back to… lists taxilanes, taxiways and spots a tug can reach, even after a push, with distances, facing chips and forced pushes past blockers.
- The radar map's right-click shows the MVA as a dimmed "MVA 2,000 ft (sector 9)" line, and no line outside charted coverage.
- The View menu groups its items into Windows, Bars and Layout submenus, each item showing its hotkey.
- View › Layout replaces Window Profiles and Copy View Settings: a layout saves the window arrangement and open Strips and vTDLS tabs; saved profiles carry over.
- The session flyout's auto-accept is a checkbox with a 0–60 second delay, matching its Settings default.
- The session flyout's auto cleared-to-land and arrival spacing switches name the student's position, such as "Auto cleared-to-land (TWR)".
- The scenario setup dialog starts from your Settings solo pacing defaults without changing them, and a load without the dialog uses them too.
- In RPO rooms, a released departure with no scripted takeoff waits for the RPO's `CTO`; in any room, a takeoff preset held back for release fires as soon as it is released.
- Piston aircraft brake at most 4.0 kt/s for an assigned exit and 4.5 with `EXP`, down from 5.0.
- An assigned exit the pilot can't make gets "unable W3" instead of a readback, and isn't used that landing unless reassigned or once stopped.
- Taxiway turn-arounds depend on the aircraft's gear: types whose gear fits the taxiway turn tightly, while larger types, business jets included, answer "unable, no room to turn around".
- A rolling aircraft turned around on a taxiway brakes to pivot speed first, stops short of runway hold lines, and says unable without room.
- An aircraft exiting a runway onto a sharply angled taxiway turns off at corner speed instead of turning around on the taxiway.
- `FOLLOWG` answers "unable" when no taxi route reaches the leader's path, or when the follower is already ahead of the leader on it.
- `PUSH` and `PUSHF` can tow an aircraft stopped at a hold bar back off it, and refuse a push that moves it deeper toward the runway.
- Menus offer no Push back or push targets at taxi-out stands, such as all of KOAK's North Field; a typed `PUSH` there still works, with an RPO note.
- A typed `TAXI` or `TAXIAUTO` for a jet or turboprop on a push-back stand gets an RPO note, "(26 normally needs a push first)".
- KOAK's South Field remote stands push back, and its MTN stands offer both a push and a normal taxi-out.

### Fixed

- `HFR`, `HFROFF`, `REL`, `ASDXALERTS` and `GHOST` work with no aircraft selected, and a mistyped one says what is wrong instead of "Aircraft '' not found".
- A taxiing aircraft keeps its speed through a node where the taxiway runs straight on, instead of slowing to a crawl for a few seconds.
- Aircraft crossing a runway in trail no longer pile up on it: the leader keeps going and only the aircraft behind it slows.
- An aircraft turning about on a taxiway rolls out along the centreline toward its next turn instead of pirouetting when that turn doubles back.
- An aircraft told to `FOLLOWG` taxies the taxiways behind its leader, squaring off corners too tight for it, and stops at runway hold-short lines.
- A `FOLLOWG` aircraft that loses its leader takes up its own route, or holds and says it lost the traffic; one stopped over a runway says so.
- A leader that turns back toward its `FOLLOWG` follower slows to keep clear of it instead of driving into it.
- A replayed recording or restored session uses the airport maps it was saved with, even after vNAS changes them.
- A landed aircraft turning off onto its exit keeps the braking it used on the rollout, instead of braking hard for the turn.
- Aircraft types missing from the FAA database push back, stop at gates and yield on the ramp using their wake category's length, not a fixed guess.
- Spoken "climb via SID except maintain" stays a climb-via when the SID word is misheard, instead of becoming a plain climb.
- Speech understands "pushback on to", and a crossing altitude followed by a digit-by-digit speed ("one four thousand two four zero knots").
- A pilot told to follow or give way to taxiing traffic reads it back: "follow the traffic", "behind the traffic".
- A taxiing aircraft slowing for converging traffic brakes smoothly instead of losing 10 kt in an instant.
- An aircraft following traffic on the ground brakes to a stop at a runway hold-short line instead of stopping dead.
- An aircraft told to `GIVEWAY` taxis on and brakes to a stop just clear of the other aircraft's path, instead of stopping dead where it was.
- An aircraft told to `HOLD`, `GIVEWAY` or `TAXI` close to a runway hold-short line brakes firmly and stops at it instead of rolling past.
- The hold-short warning for an aircraft following traffic on the ground names the taxiway it is holding on.
- A rewind or replay that resumes mid-turn on the ground carries on through the same turn instead of starting it again.
- A takeoff or line-up clearance queued for an aircraft held for release, in a timed preset or a chain such as `TAXIAUTO 28R; CTO`, now waits for the release instead of being dropped.
- In solo sessions, an aircraft never calls "ready to taxi" once it has taxied off its stand or parked at one.
- In solo sessions, an aircraft scripted to taxi to the runway or to parking, including after a `WAIT`, never calls "ready to taxi".
- In solo sessions, an aircraft scripted to push back calls "ready to taxi" once pushed back, naming the gate it left or the spot it reached.
- In solo sessions, an aircraft scripted to taxi to a spot or taxiway hold short calls "ready to taxi" from there 10–20 seconds after stopping.
- A solo aircraft spawned on a taxiway names it, "on taxiway K, ready to taxi", and asks for taxi to parking when already at its destination.
- An aircraft starting lined up on the runway with a scripted `SAY` line says only that, never also "tower, runway 28R, ready".
- A loaded solo recording comes up in solo mode, so its replay speaks every pilot line and keeps its recorded conflict-alert inhibits.
- `EF` reads back and shows as "make straight-in", per 7110.65; "straight-in approach" and "enter final" are still understood when spoken.
- An aircraft told to `FOLLOW` traffic keeps pattern spacing instead of the radar wake minimum, so a Cessna following a jet turns base about 3 NM behind it, not 4–6.
- A track never flashes a handoff to the position that already owns it: an auto-tracked arrival owned by the student stays owned, and `HO`/`HOALL` to your own position is refused.
- A pilot following traffic no longer says "the traffic's on the ground, breaking off the follow" when its lead lands; the follow simply ends.
- The Quick bookmark key can be rebound again.
- In CRC's STARS display, a stopped aircraft's history trail now shrinks onto its target instead of freezing where it last moved.
- The timeline rail draws bookmark and finding ticks at their times instead of all at its left edge.
- After a rewind, the timeline slider sits at the playhead instead of jumping back to the start.
- A `WAIT` or `BEHIND` command holding a direct-to on the filed route does the same after a rewind as it did live, keeping or cancelling the STAR alike.
- After a rewind, a scenario preset's queued command still fires as scripted, so it no longer counts as the student's instruction or first contact.
- A `TAXI` on a taxiway starts on that taxiway, not a parallel one, turns around within its width, and the ground view draws the turn.
- Asking an aircraft `SAYEXIT` no longer cancels the commands queued for it, such as a pending `AT 5000 SPD 180`.
- Airports whose vNAS ground map has comments, numeric stand names or capitalised keys, such as CMH, LBB and TTN, now load their ground layout.

## v0.15.0-beta [2026/10/02]

### Highlights
- Loading a scenario shows each step's progress and names anything missing, such as an airport map; other members see who is loading.
- `FOLLOW` works from an approach, any pattern leg or a climb-out: pilots keep their spacing, and say why when they can't follow.
- New ERAM entries: `FP`, `CA`/`RK`, `SM`, `SW`, `WX` and `UR`. ERAM targets now update every 12 seconds, as on the real system.
- **Scenario → File Bug Report…** opens a prefilled GitHub issue with the bug report bundle ready to drag in.

### Added

- ERAM `FP` files a flight plan for an aircraft without one, drawing a beacon code if none is given; `SP` answers NOT ADAPTED.
- Loading a scenario or starting a live session shows each step's progress, and keeps the panel open naming anything missing, such as an airport map.
- While a member loads a scenario, the terminal and every client say who is loading, and load, unload, restart and rewind are disabled.
- ERAM `CA` turns conflict alert and MCI alerts on or off for the center or for chosen sectors, and `RK` reads the settings back.
- ERAM `SM` sends a sector message that `SM` reads back and `SM DE` clears, and `SW` sends significant weather to the facility's sectors.
- ERAM `WX` enters weather reports for up to 16 stations.
- The instructor terminal shows every ERAM command a CRC controller enters, as it does STARS commands; readouts show the command only.
- ERAM `UR` reads out the upper winds at a picked or typed location, for the standard FD levels, a block, a bound or the altitudes you type.
- CRC and vEDST get a fix-radial-distance such as `PALVO287009` for a point they look up, instead of raw coordinates.
- A vEDST private message to an aircraft shows in the terminal as a chat line on that aircraft; one to an unknown recipient is refused.
- Turning on speech recognition offers to send your push-to-talk recordings to the YAAT developers; change it anytime in Settings → Speech.
- Scenario → File Bug Report... asks what went wrong, opens a prefilled GitHub issue, and shows the bug report bundle to drag in.
- At SFO, arrivals enter the Terminal 1 south ramp on M1 and leave on M2; supers use M1 both ways.
- A plain `TAXI` naming no taxiways, issued on a taxiway, warns about each taxiway it drives that the clearance did not name.
- TowerCab 3D can join your CRC session on a YAAT server, signing in with VATSIM, and shows its Tower Cab traffic.

### Changed

- CRC's Tower Cab and TowerCab 3D receive aircraft position updates over UDP, as on vNAS; new aircraft and removals still arrive over the hub connection.
- A pilot on an instrument approach told to `FOLLOW` same-runway traffic keeps the approach and its landing clearance, slowing before final to hold spacing.
- `FOLLOW` is refused, with the pilot's reason, for traffic behind, on the ground, departing, going missed, bound elsewhere, or landing another runway from base or final.
- Repeating `FOLLOW` for the traffic already being followed keeps the aircraft's current maneuver, and a refused `FOLLOWF` leaves the traffic not in sight.
- A pilot on final or an approach follows same-runway traffic by distance to the runway, so a long straight-in can follow an aircraft on close base.
- A pilot on an instrument approach told to `FOLLOW` traffic landing another runway answers unable; on a VFR practice approach, only inside the final approach fix.
- A pilot going around into the pattern, or climbing out on closed traffic, also to another runway, told to `FOLLOW` keeps its climb; traffic behind it or going around is refused.
- A pilot told to `FOLLOW` from the upwind or a climb-out flies past the runway end and near pattern altitude before turning toward the traffic.
- A pilot on an approach told to `FOLLOW` traffic still entering the pattern judges whether it is ahead by the path that traffic has left to fly.
- A pilot already following told to `FOLLOW` different traffic ahead in the landing sequence switches to it in place; traffic behind or landing another runway gets unable.
- `ATXI` needs `@` for a helipad or gate and `$` for a spot; a bare name such as `ATXI 27` is always a runway.
- A plain `TAXI $spot` or `TAXI @gate` from the ramp stays in the ramp, cutting across taxilanes, or is refused with a `TAXIAUTO` hint.
- `TAXI A` from a stand several taxilanes from A taxis across the ramp to reach it instead of being refused.
- In solo sessions, handoffs to the automated positions are accepted after at least 5 seconds instead of 3.
- Handoffs of an aircraft on the ground, below 1,500 ft above its field, or on a coast track are no longer auto-accepted; they wait until it climbs into coverage.

### Fixed

- A deleted aircraft's coasting track on CRC's ERAM, ASDE-X and SAID displays now ends on sim time, and a rewind, restart or reload clears it.
- CRC's ASDE-X and SAID displays show aircraft right after a paused scenario load, spawn or warp, and a display opened mid-session shows exactly the room's tracks.
- Speech recognition understands spoken 270s and 360s, Class B clearances, and "cleared visual approach runway…" with a scenario loaded.
- Speech recognition maps gate and parking names spelled "alfa" ("taxi to gate golf alfa five") and traffic calls heard as "…miles of Boeing".
- Spoken "follow", "behind" and "give way to" a full callsign now target that traffic; "behind" means give way, not follow.
- Wrong-side jet and turboprop pattern entries at a field with no authored pattern altitude join downwind directly instead of climbing into a teardrop.
- Right-clicking a parking spot beside a parked aircraft, or overlapping aircraft on the ground or radar view, opens a list to pick the one you meant.
- An aircraft holding short of a taxiway or runway stops at the hold line instead of rolling up to the intersection when the line sits well back.
- `TAXI TE T U HS T` reads back the route as issued, and its wingtip warning names the crossing taxiways, not T straight ahead.
- A push from a stand beside a parked aircraft on a staggered neighbouring stand no longer stops for good after a few feet.
- A queued taxi with a hold short, such as `PUSH; TAXIAUTO 30, HS B`, now taxis when the push ends instead of waiting forever.
- The Ground View's taxi route overlay follows the aircraft's heading, so a one-taxiway route such as `TAXI S HS B` is no longer drawn the wrong way.
- Pattern traffic holds pattern altitude until abeam and descends on through base; an extended or held downwind levels off instead of sinking toward the runway.
- A climb or descent you assign on the downwind stays in force instead of being replaced by the pattern descent.
- An aircraft on a charted SID keeps a climb or descent you assign, and a vector off the SID no longer stalls it at a crossing altitude.
- A new aircraft taking a just-removed aircraft's callsign always gets its ERAM data block and tracks on CRC displays.
- vEDST joining a controller's session as it ends is refused, instead of staying attached to a session with no position.
- An airport map the server already holds stays loaded, reported as a cached copy, when a refresh cannot reach vNAS or gets a broken map.
- The server's admin endpoints take the admin password only in the `X-Yaat-Admin-Password` header; a `?password=` query is refused.
- Joining a room just as it closes no longer leaves you, or your CRC display, attached to the closed room.
- A long-running room picks up ARTCC config changes to ASDE-X, SAID and Tower Cab airports, and CRC drops targets at an airport a config no longer lists.
- A CRC display or TowerCab 3D that subscribes to the same data twice receives each update once, not once per subscription.
- A room whose creation or first join fails is closed at once instead of lingering in the room list.
- A CRC ERAM display that connects while a track is coasting now shows that track and its data block.
- ERAM `VP` and `AM TYP`, and the CRC flight plan editor, store a lower-case aircraft type or equipment suffix in upper case.
- A pattern follower sequences behind traffic on an instrument approach or a go-around, and aircraft on one leg are ordered by position, not who joined first.
- ERAM `QF`, `FR` and a bare `AM` show the flight plan line in ERAM's column order: filed speed before the altitude, remarks last.
- An altitude-only flight plan amend no longer strips the equipment suffix from CRC's equipment field, and CRC gets each type's real wake category.
- A scenario flight plan filed with a heavy or formation prefix (`H/A306/L`, `2/C130/G`) reads its type and suffix correctly and keeps them on export.
- ERAM `AM TYP` and `VP` keep a formation count and heavy indicator such as `2H/F16`, and `AM TYP` refuses a malformed type field.
- A CRC flight plan edit whose equipment ends in `/` no longer clears the filed equipment suffix.
- `FOLLOWF` keeps the aircraft's pattern leg, approach and landing clearance and gets the same refusals as `FOLLOW`; only the traffic-in-sight step is skipped.
- Loading a scenario or a recording no longer pauses other rooms while it downloads ARTCC and airport data, and an unreadable one keeps the current scenario running.
- A room restored after a server restart keeps the ARTCC data, neighbouring centers included, it was running with.
- `CLANDF` issued past the threshold lands the aircraft and stops it on the runway instead of rolling off the far end.
- An aircraft stopped on the runway with no exit ahead asks for a back-taxi and waits; after `CLANDF` it backtracks to an exit on its own.
- At SFO, a 28R arrival no longer turns off onto a full T: two aircraft only when both are CWT G or smaller.
- A scenario's timed `TAXI` waits for the pushback to finish, and scripted commands behind it wait too, instead of cutting the tug off mid-push.
- ASDE-X and SAID history dots collapse onto an aircraft that stops instead of freezing where it was rolling.
- Two rooms loading scenarios from the same ARTCC at once no longer leave the second room's positions unresolved.
- A CRC message larger than 64 KB is no longer cut short, and CRC gets an answer when it unsubscribes or a command fails on the server.
- The aircraft list and the Flight Plan Editor show a Mach or classified cruise speed (`M078`, `SC`) instead of nothing.
- FOLLOW behind a lead that has no runway yet trails it nose-on, S-turns for spacing when too close, joins the lead's base where it began, and from a pattern leg climbs to pattern altitude and rejoins its own pattern if the lead is lost.
- A FOLLOW aircraft on base too close to its lead widens its base, or turns downwind for spacing and asks for a base turn; it never joins final from beyond the threshold.
- A follower that cannot build spacing extends its downwind, says it is unable to follow and asks for a base turn.
- `WAIT 2NM`, `WAIT 2 NM` and `WAIT .5NM` wait a distance, like `WAITD`.
- ERAM shows `X`/`XXX` for an aircraft whose transponder is in standby, and a stopped target shows no `000` ground speed.
- ERAM emergency and special-code text (EMRG, RDOF, HIJK) blinks for 30 seconds instead of for as long as the code is squawked.
- ERAM `DM` takes a departure point, time and altitude and the `*` and `/OK` suffixes, marks the flight plan active, and `QF` shows the departure.
- ERAM `QL` accepts only sector numbers 01–128 or `ALL`, at most five per entry, and matches `044` to sector 44.
- ERAM `LA` and `LB` print range, bearing and flying time in the real system's format, and `LA` measures to a radar site.
- ERAM `QT /OK` taking another sector's track shows that sector `K`, and retracting a handoff shows you `O`.
- ERAM `QQ` checks its fields like the real system: a three-digit interim altitude, `L` for a local interim, a two-character override, and at most 15 flight IDs.
- ERAM `QS` free text accepts `- + = * / _ . ,` as well as letters and digits.
- ERAM `QS` edits only your own tracks unless you add `/OK`, and applies the same entry to several flights, such as `QS /250 UAL123/AAL456`.
- ERAM data blocks show `-` or `+` for an aircraft that drifts off an altitude it had reached, instead of a climb or descent arrow.
- A STARS temporary altitude no longer shows as the ERAM interim altitude.
- ERAM `DQ` requests a discrete beacon code, `FR` reads out a flight plan like `QF`, `RS` removes a flight strip, and `RM` is accepted.
- ERAM leader direction and length, the DRI halo and the dwell lock belong to each sector, so two ERAM sectors in one room no longer share them; a dwell click is recorded and takes control of a room that is playing back.
- ERAM targets and tracks move every 12 seconds, staggered per aircraft, with a history dot per update; handoffs and other changes still show at once.
- ERAM conflict alert runs every 5 seconds and alerts on a Mode C intruder, 1200 included, only between the conflict-alert floor (12,500 ft by default) and 99,500 ft.
- ERAM draws an uncorrelated target as a Mode C intruder only inside that band; below it a 1200 code draws as a VFR target.
- ERAM flight IDs follow the SRS format: a two-character ID is a letter and a digit, Mode C intruder IDs are reserved, and 15 is the most per entry.
- ERAM `QB` and `LF` refuse a beacon code as the flight ID, and `QB` changes a qualifier or voice type for several flights at once.
- ERAM `AM =EQP` (or `AM =24`) reads out the filed equipment codes.
- A flight plan created from CRC keeps a fix-qualified altitude (`170/SJC/110`) or an at-or-above altitude (`A170`).
- ERAM `QF` shows the assigned beacon code, the CID and the controlling sector, and reads the ERAM assigned altitude, or `-` when the flight plan has none.
- ERAM `QS` takes every speed form, such as `/78`, `/.78`, `/M.78`, `/+50` and `/PS`, shows knots as `S250`, and takes heading and speed together.
- After an ERAM handoff is accepted, the handing-off sector keeps its full data block until it toggles it, and `<FLID>` toggles STARS-owned tracks too.
- A scenario's auto-track cleared altitude shows as the ERAM assigned altitude, so the data block shows Mode C instead of a stuck `#` reported altitude.
- ERAM hands off to a neighbouring center's sector, such as `L25` for ZLA sector 25, or `L00` to the center itself.

## v0.14.0-beta [2026/09/28]

### Highlights
- CRC's ERAM answers entries like the real system: an ACCEPT readout, or a specific error such as NOT YOUR CONTROL instead of FORMAT.
- New ERAM entries: `LD`/`LE`, `QX /R` and `QX FP`, `CO`, `QT … CT` coasting, `HM`/`QH` holds, and fix-qualified `AM ALT`.
- Procedure turns fly their published courses and step down to the final approach fix.
- Aircraft exiting OAK 28R onto P, or onto COS B1, hold at the right runway marking instead of stopping inside the holding area.

### Added

- ERAM `LD` reads out when an aircraft reaches a fix along its route, and `LE` the speed change to cross a fix at a time.
- ERAM `QX /R` surrenders control of a track and `QX FP` removes its flight strip; `QX` rejects an unknown action instead of dropping the track.
- ERAM `CO` suppresses a pair's conflict alert until that alert ends, and a second `CO` restores it.
- ERAM `QT … CT` coasts a track at the entered speed and altitude, on the entered heading or along its route, until `QT` or `QX`.
- ERAM `HM` and `QH` record a hold (fix, direction, turns, leg and EFC), shown in `QF` and the flight plan CRC displays.
- ERAM `QT … C` lets the sector a track was pointed out to take the track, clearing that point-out; `/OK` takes it without one.
- ERAM `QF` reads out only the flight plan fields named before the flight ID, such as `QF ALT BCN AAL123`.
- ERAM `RF`, `QA` and `QV` check their fields and answer ACCEPT; `RF` is no longer taken for a handoff to a sector named RF.
- ERAM `AM ALT` takes `ABV/170` and `170/SJC/110`, whose second altitude Field B and `QF` show once the aircraft passes the fix; pilots never fly it.
- ERAM `AM SPD` takes a Mach (`M078`) or `SC`, and `AM RMK` edits the interfacility and intrafacility remarks separately.
- ERAM `AM` takes several field/value pairs in one entry and changes nothing when any of them is invalid.
- ERAM `AM` amends the requested altitude (RAL), heavy indicator (SAI), number of aircraft (NUM) and ICAO equipment (EQP); `QF` shows RAL, SAI and NUM.
- ERAM `AM` deletes the beacon code, remarks, SAI or NUM with `-`, or by leaving the last field's value off.

### Changed

- A bare id naming both an airport and a navaid, such as SAC or CCR, now means the navaid in routes, DCT and scenario positions; write KSAC.
- A procedure turn flies its published courses, turns back through a true 180°, intercepts at up to 45°, then descends through the step-downs to the final approach fix.
- VOR and NDB approach courses use the station's own magnetic variation, so KCCR's VOR 19R final is 189° true instead of 185°.
- `EL` and `ER` never turn off on the other side: when the named exit is only there, the pilot says "negative on the exit" and takes the next exit on the instructed side.
- ERAM `QT /OK` takes a track only if it is untracked, your own, or owned by another sector of your center; otherwise NOT YOUR CONTROL.
- A position with the same callsign at a different facility no longer counts as the track's owner in STARS or ERAM.
- A callsign listed under two facilities, such as OAK_TWR under NCT and O90, resolves to the one in your own facility for `AS`, `CT`, handoffs and point-outs.
- A frozen ERAM track leaves the aircraft's radar target on the scope, where the aircraft really is.
- A beacon code shared by two aircraft no longer addresses either of them in ERAM or STARS entries; use the callsign instead.
- STARS `CASUP` suppresses the pair's current conflict alert until it ends, and no longer silences ERAM's alert; use `CO` there.

### Fixed

- Missed-approach holds and holds in lieu of a procedure turn are flown on their published inbound course instead of its reciprocal.
- CRC's STARS conflict alerts stay correct after a rewind, restart or recording load, and a `CAINH` from YAAT or playback now clears them.
- Arrivals leaving OAK 28R on P no longer stop half inside the runway's holding area; they turn onto J and hold past J's 28R marking.
- Taxiways ending at another taxiway near a runway (OAK P, MIA T8, LAX A4, SEA D) no longer carry a hold-short line of their own; the joining taxiway's line serves both.
- An exit onto COS B1 holds past runway 13/31 at the 17R/35L marking instead of stopping on runway 13.
- An exit that stops inside a runway's holding area makes no "clear of the runway" call and still counts as occupying the runway.
- CRC's ERAM view answers an accepted command with ACCEPT, the command's name and the aircraft, and keeps the Response Area for readouts.
- A rejected ERAM command shows one specific error, such as FLID NOT STORED, NOT YOUR CONTROL or ALT FORMAT, instead of FORMAT.
- ERAM checks typed flight IDs and track picks like the real system, rejecting bad formats, non-discrete codes, duplicate flights and the wrong kind of target.
- ERAM `RD` by computer ID or lower-case callsign toggles the same route line as the callsign.
- ERAM `QT`, `QH`, `QZ`, `QR`, `QU`, `LA`, `LB`, `LC` and `LF` check every field in the real system's order and answer its error, such as SPD FORMAT or DUPLICATED ACTION.
- ERAM `LA`, `LB`, `LC` and `QU` accept typed latitude/longitude, and a picked track adds its ground speed to `LA` and `LB`.
- ERAM `LC` rejects an arrival time less than 3 minutes or 8 hours or more ahead with INVALID TIME.
- An ERAM handoff from a sector that doesn't own the track answers NOT YOUR CONTROL; `/OK` forces it for another sector of the same center.
- ERAM `QN <sector> <FLID>` initiates a handoff, and a handoff to the sector that already owns the track answers SECTOR IS OWNER.
- ERAM `QR` changes only the owning sector's reported altitude unless `/OK` is given, takes exactly three digits, and `QR 000` clears it.
- ERAM `QS` free text takes 1–8 letters and digits, and `QN` rejects a leader direction outside 1–9 or a length other than 0, 1, 2, 3 or 5.
- Amending an aircraft whose callsign is over 7 characters answers an error instead of reporting success and changing nothing.
- Rewinding a session keeps ERAM on-frequency toggles, data-block leader changes, handoffs, point-outs, DRI halos, minimized point-outs and open full data blocks.
- ERAM `AM ALT` answers INVALID BLOCKED ALT for a block whose top is not above its floor.
- A voice-type change from CRC's toggle now survives a rewind.
- After a rewind, ERAM scopes drop the abandoned run's conflict alerts and show the ones active at the new time.
- ERAM `QP J 3` toggles the reduced 3 NM halo, like `QP T`, and checks its reduced-DRI field.
- ERAM `QP` points out to up to four sectors, rejecting bad, unadapted or repeated ones; `QB <code> <qualifier>` sets both at once.
- ERAM `QP`, `QB`, `QF`, `VP` and `AM` check every field like the real system, and `AM` and `QB` accept `/OK`.
- An ERAM `/OK` override edits another sector's track only inside the same center; another center's or a STARS position's track answers NOT YOUR CONTROL.
- ERAM `QZ` with a two-digit sector hands the track off, `QZ /OK` amends another sector's altitude, and `QH F` freezes at a clicked location.
- Settings and favorites save reliably when changed in quick succession, instead of sometimes failing with "Access to the path is denied".

## v0.13.6-beta [2026/09/26]

### Highlights
- Solo training warns when pilot voice isn't set up, including at the first unpause.
- In solo training, VFR pilots request a Class B clearance before the boundary, and a vector into Class B clears them in.
- Landing jets and turboprops brake harder and take an earlier high-speed exit when none is assigned.
- Amending a flight plan in CRC keeps the aircraft type and equipment suffix.

### Added

- A red banner warns when a solo training session has no pilot voice set up, with a button to its settings.
- The first unpause of a solo session without pilot voice asks you to set it up or start anyway.
- In solo training, VFR pilots ask for a Class B clearance about two minutes before the boundary and repeat the request if unanswered.

### Changed

- Landing jets and turboprops brake harder on the rollout and take an earlier high-speed exit when no exit is assigned.
- With no exit assigned, landing aircraft pass a 90° exit they cannot make at normal braking and take the next high-speed exit.
- Touch-and-go aircraft slow less on the runway before accelerating again.
- Light single-engine aircraft slow to 5 knots for sharp taxi turns and reversals instead of taking them at 10.
- Aircraft types missing from the FAA database get lengths closer to their wake category's real aircraft for ground spacing and runway exits.
- `FOLLOWG` to an aircraft holding short of a runway is accepted: it stays held until `CROSS`, then crosses and follows.
- A Shift+drag in a drawn push route shows the new point and its facing arrow while you drag.
- Dragging a drawn push route point's marker moves that point; spots, gates and nodes snap to the nearest node.

### Fixed

- Amending a flight plan in CRC no longer blanks the aircraft type, and changing only the type keeps the equipment suffix.
- In solo training, VFR aircraft vectored toward Class B no longer turn back at the boundary; the vector clears them in and they read back "cleared into the bravo".
- A landing aircraft that can reach no exit at normal braking brakes firmly for the next one instead of stopping on the runway.
- Rewinding to a point saved against an older airport layout no longer sends a landing aircraft down a broken exit path.
- Copying view settings with pop-outs now also pops out or docks the Controllers and METAR windows.
- Importing a macro file that cannot be read shows an error beside the Import button instead of doing nothing.
- In a drawn push route, adding a point after a Shift+dragged one drops the earlier point's facing instead of refusing the route.

## v0.13.5-beta [2026/09/25]

### Highlights
- `PUSHF` and `PUSHMF` force a push YAAT would refuse; a refused `PUSH` ends with the `PUSHF` command to use.
- Pushes to a spot back straight out and turn onto the lane in steps, or angle past a parked neighbour, instead of swinging round or refusing.
- `PUSHM` tows through every point but the last without stopping, and drawn push routes can place marked points and force push or pull on each leg.
- **Scenario > Export Room as Scenario…** saves every aircraft in the room, live traffic included, as a new scenario.

### Added

- `PUSHF` and `PUSHMF` force a push YAAT would refuse or stall, skipping its taxiway and parked-aircraft checks; runways and holding positions still refuse.
- A refused `PUSH` or `PUSHM` that forcing would get past ends with the `PUSHF` command to use.
- `PUSH` and `PUSHM` targets take `/PUSH` or `/PULL` to force how the tug moves the aircraft on that leg, e.g. `PUSH $7A/PULL`.
- `PUSH ~37.61523/-122.38604/090` pushes to any ramp position given as latitude/longitude with an optional facing; the pilot reads it back as "the marked point".
- In the Ground View's push-route drawing, Shift+click places a marked point anywhere on the ramp, and Shift+drag sets its facing.
- Right-clicking a drawn push point's marker chooses Push, Pull or the planner's choice for the leg ending there; the last point's menu also sends the route.
- **Scenario > Export Room as Scenario…** saves every aircraft in the room, live traffic included, as a new scenario file.
- After an export, a review window lists aircraft that could not be captured faithfully, with the reason and a Copy button.
- **Assume Live Traffic…** in the session flyout assumes every airborne live aircraft, or those within a radius, optionally VFR or IFR only.
- Selecting several live aircraft in the Aircraft List offers **Assume selected live traffic** on right-click.
- Settings and the session flyout take a distance beyond which departures from the primary airport are deleted automatically; blank keeps them.
- Departures removed that way appear in the debrief as "Departed".
- The terminal's filter box has a ✕ button that clears it.
- `PUSH #<node>` pushes to any ground node by its id, as `PUSHM` already could.
- Holding Ctrl in the Ground View labels the nearest ground node with its `#id`, type and name.

### Changed
- A push to a spot backs straight out before turning onto the spot's lane, and keeps clear of the neighbouring taxiway where it can.
- Where no push shape keeps clear of the taxiway, the tug turns onto the lane in steps instead of swinging the aircraft round.
- A push past a parked neighbour angles off the stand or pushes further back before turning, instead of refusing or swinging the aircraft round.
- `PUSHM` passes through every point but the last without stopping, as one tow, instead of pushing to each point in turn.
- Push shapes that stay out of an empty neighbouring stand are preferred.
- `PUSH <taxiway> <facing>` ends lined up with the nose toward the facing taxiway, stopped short of the junction instead of on it.
- Tugs keep a steady 5 kt through turns, so pushes finish sooner.
- A push that will foul a taxiway, runs long to reach its taxiway, or faces a distant junction adds a note to the terminal.
- Each `PUSH` and `PUSHM` form reads back what the tug will do ("Push back, tail west", "Push to spot 7A"), and the pilot says the same.
- A `TAIL` facing stays `TAIL` in the command's text instead of turning into the opposite `FACE`.
- After a push onto a taxiway, the next `TAXI` starts on that taxiway.
- A TAXI whose named route does not reach its destination taxis as far as cleared and holds short of the missing taxiway, saying which one it needs.
- The TAXI readback repeats the clearance as issued; ramp lanes the route adds are not read back, and other added taxiways are flagged.
- A pilot holding short where an incomplete route ends asks for further taxi.
- A short cut across the ramp to a stand now rolls in on the stand's heading, so the aircraft parks lined up.
- Taxiway connectors between two taxiways, or with a runway hold bar, count as movement area; lanes serving gates count as ramp.
- Right-clicking an airborne live-traffic aircraft offers the full command menu; picking a command assumes the aircraft first, as typing one does.
- The radar's Ctrl MVA tooltip appears and clears as Ctrl is pressed or released, without moving the pointer.
- `NODEL` also keeps a departure from being deleted by the departure distance setting.
- Aircraft types missing from the aircraft database are sized by wake category for ground spacing, runway-exit stopping points and same-runway arrival spacing.
- The terminal's filter box is wide enough to show a full airline callsign.
- `JAPP` and `CVA` restate a standing in-trail speed reduction with the clearance, as `CAPP` and `PTAC` already do.
- Arriving airliners pick real terminal gates at airports whose gates carry a concourse letter, such as SFO, MIA and FLL.
- Pilots name a ramp that is a word without a noun: "at kilo ramp", "taxi to Signature".

### Fixed
- A pilot calling ready to taxi from a gate names it as written and says it phonetically: "at gate F8", spoken "gate foxtrot eight".
- A CRC client joining a running session no longer risks a server error from reading state the simulation is updating.
- Loading a recording clears the previous run's flight strips and PDCs from every client's screen.
- A live-traffic aircraft deleted with `DEL` stays hidden after a rewind or a planned server restart, until live traffic is turned off and on.
- A CRC position picked while a recording plays back is kept after a later rewind.
- `BLANKD` with a rack number past the bay's racks says the rack is out of range.
- `BLANKD` and `SEPD` pick the strip at its current position after strips are moved, added or deleted ahead of it.
- A strip created by a preset or delayed `SCAN`, `HSC` or `SEP` keeps the same id after a rewind or in a bug report.
- `PUSH $7A` and `PUSH $7B` from SFO gate F8 are no longer refused.
- A taxi starting just short of a curved junction no longer fails with an internal error.
- A taxi whose first turn aims past a hold-short now stops at the painted bar, not on the junction.
- A TAXI naming a numbered taxilane such as T5A now drives that lane instead of its parallel sibling.
- An aircraft holding short of a taxiway starts its next `TAXI` on that taxiway, instead of rejoining the named taxiway across the airport.
- A re-issued `TAXI` follows the route as cleared instead of crossing a runway twice, as SFO `TAXI A F 28L` from B did.
- `TAXI >B` turns onto B over the corner curve instead of overshooting past 90° and correcting back.
- A `TAXI` that begins along the taxiway the aircraft is on no longer reads back "not in the route issued" for it.
- `TAXI` a bare taxiway with no destination, from a taxiway it crosses, now turns onto it and continues along it instead of stopping at the junction.
- `TAXI` to a spot from the ramp lines the aircraft up on the spot facing out of the ramp, turning onto the spot's lane just short of it.
- The Ground view's push route draws the planned tow from the first point clicked, and a single point sends as a plain `PUSH`.
- A push onto a taxiway may sweep across the connectors meeting it, as SFO `PUSH A F1` from D7 does; it refuses only for a runway or for swinging far past the taxiway.
- An aircraft holding short of a taxiway stops far enough back to clear the wingtips of traffic crossing on it, instead of blocking it.
- The Ground view's push-route preview refuses a move that would swing into a parked aircraft, as sending it would, instead of showing it as fine.
- `TAXI` to a spot or gate from a stand that first needs a turn onto a neighbouring lane ends at that spot or gate instead of holding short.
- `SQ 1200` silences the radar's assigned-code mismatch flash as `SQV` does; squawking any other code, or a bare `SQ`, brings it back.
- `BLANKD <facility>/<bay>` without a rack deletes a blank from any rack of the bay, taking the lowest rack first.
- CRC's tower cab is re-sent every aircraft every 10 seconds, so one that failed to appear shows up instead of staying missing.
- Two rooms using the same callsign no longer disturb each other's CRC displays.
- Aircraft on slightly converging parallel taxiways slow for each other while there is still room to stop, instead of passing too close.
- `WARPG` works on arrivals that have landed, instead of refusing with "No airport layout loaded for this aircraft".
- The Ground View shows the weather of the airport it depicts, or "No METAR for SFO" when there is none, instead of the first station in the list.
- The Radar View shows "No METAR for …" when its position's airports have no METAR, instead of listing every station.
- Weather readouts match Alaska, Hawaii and Pacific airports such as HNL to their METARs.
- `TAXI` works for an aircraft holding beside a spot marker not joined to any taxiway, such as SFO spot 30, instead of failing every route.
- `PUSH <taxiway> TAIL <direction>` or `FACE <direction>` at the end of a taxiway faces the way asked, instead of the opposite way.
- An aircraft giving way to traffic merging onto its route ahead falls in behind once that traffic is on its last taxiway into the merge.
- `AT SUNOL; DM 020` and `AT SUNOL, DM 020` are refused with a suggestion to write `AT SUNOL DM 020`, instead of queuing a condition with nothing to trigger.
- `CLRWY` and runway crossings pull an aircraft type YAAT has no dimensions for fully clear of the holding position, sized by its wake category.
- A command chained after a LAHSO landing takes effect when the aircraft stops short, instead of waiting for the next command.

## v0.13.4-beta [2026/09/21]

### Highlights
- `PUSH` to a spot or gate plans around aircraft parked or held nearby, or refuses naming the aircraft in the way.
- A hold-short issued while taxiing brakes for the line on the current segment; one too close to make answers "unable to hold short, stopping".
- Aircraft on neighbouring parallel taxiways pass each other instead of slowing or stopping.
- `APT` to a different airport cancels the old pattern or approach, so `ELB`/`ERD`/`EF` resolve the new runway.

### Fixed
- `TAXI A $7B @E2` routes through spot 7B to gate E2 (read back as "via A, spot 7B"), or is refused by name when the gate cannot be reached that way, instead of parking the aircraft at the spot while reporting it at the gate.
- A taxi that ends anywhere other than the gate it named leaves the aircraft holding position, not parked at that gate.
- `TAXI $spot` arrives along the spot's own lane, joining it at least a fuselage length out, and stops facing along it, instead of cutting across the ramp and stopping across the lane with its nose over the neighbouring one.
- Aircraft on neighbouring parallel taxiways no longer slow to a crawl or stop for each other as they pass; the wingtip-room test that already let traffic pass a parked aircraft now also applies to a mover on a parallel lane.
- `PUSH $spot` and `PUSH @gate` are planned around aircraft parked or held nearby: the tug takes a swing that clears them, or the push is refused naming the aircraft in the way, instead of stopping dead mid-manoeuvre.
- A hold-short issued to a taxiing aircraft brakes for the painted line on the taxiway segment it is on, instead of driving on to the intersection and stopping in it.
- A hold-short the aircraft is already too close to make is answered "unable to hold short of Tango, stopping": it brakes to a stop short of the intersection and the response says the line was not made.
- `RES` to an aircraft stopped or crawling under the ground conflict detector resumes it by breaking the conflict, instead of refusing with "Aircraft is not held".
- `APT` to a different airport cancels a pattern or approach to the old one, so a following `ELB`/`ERD`/`EF` resolves its runway at the new destination instead of failing with "not found".
- `APT` typed at the front of a `,` block applies before the manoeuvre in the same block, so `APT OAK, ELB 28L 4, CLAND` works in one line.
- `APT` to the airport an aircraft is already approaching or flying a pattern at only corrects the flight plan; the approach or pattern is kept.

## v0.13.3-beta [2026/09/21]

### Highlights
- Your Discord status shows the scenario you are running; turn it off in Settings → Identity.
- Right-click an aircraft you assumed from live traffic and pick **Release to live feed** to hand it back.
- Aircraft held to the 200- or 250-knot limits take their assigned speed back once the limit no longer applies, and slow to it on their own when unassigned.
- A `LAHSO` lander stops short of the hold-short point, or exits at a taxiway before it.

### Added
- Right-click an aircraft you assumed from live traffic and pick **Release to live feed** to hand it back to the feed, the same as `UNASSUME`.
- Your Discord status shows the scenario you are running — its name, ARTCC and airport, with an elapsed timer — while Discord is open on the same computer. On by default; turn it off in Settings → Identity (#439).

### Fixed
- Rewinding to before a CRC ASDE-X safety-logic change (a closed runway, inhibited arrival alerts) undoes it, instead of keeping the newest configuration.
- **Edit Aircraft Generators…** shows the room's generators and positions after joining or reconnecting to a room, instead of opening empty (#442).
- `RNS` to an arrival slowed on a long final speeds it back up to its approach profile.
- `RNS` to an arrival already on its final approach speed profile says so instead of answering as if it had sped the aircraft up.
- The simulated approach controller says "resume normal speed" or "resume published speed" when it lifts an in-trail speed reduction.
- An approach clearance issued while an in-trail speed reduction is in force restates the speed.
- `PTAC` issued while an in-trail speed reduction is in force restates the speed, as `CAPP` does.
- When an in-trail speed reduction is lifted from an arrival that still holds an assigned speed with no published restriction ahead, the simulated approach controller restates it ("maintain 210 knots") instead of saying "resume published speed".
- An arrival not yet cleared for its approach that drifts off the final course for a few seconds keeps its in-trail speed reduction, instead of hearing "resume normal speed" followed by "reduce speed to" again.
- The helicopter minimum-speed warning cites 7110.65 §5-7-3.e.
- On a runway with a displaced threshold, the 5-mile final window for speed assignments and the in-trail spacing of arrivals are measured from the landing threshold — at every airport in the scenario, not only the primary one.
- Rewinding keeps an aircraft at a secondary airport on that airport's ground layout.
- `DMN` works as an alias of `CMN` (force altitude), as it does in ATCTrainer.
- `TAXIAUTO @` and `TAXIALL @` autocomplete parking and helipad names.
- Taxiway autocomplete works on every `TAXI` route token, not just the first.
- `CROSS`, `CTO`, `CLAND`, `EL` and `ER` offer their modifier keywords (`HS`, `IMM`, `NODEL`, …) before the first argument is typed.
- `PUSH TE @B27` is refused with a message saying the `@gate`/`$spot` destination comes first, instead of pushing toward a taxiway named `@B27`.
- A `LAHSO` lander brakes to a stop with its nose short of the hold-short point instead of coasting across it.
- A `LAHSO` lander exits at a taxiway before the hold-short point when it can make one, and holds on the runway only when it cannot.
- A go-around, `TG`/`SG`/`LA`/`COPT` or `CANCLAND` after `LAHSO` cancels the hold-short.
- Aircraft held down to 200 or 250 knots by the 14 CFR 91.117 speed limits take their assigned speed back up once the limit no longer applies.
- Aircraft with no assigned speed slow to the 200- or 250-knot limit on their own.
- The radar datablock's clickable and draggable area no longer extends one row below the drawn block when its conflict peer or ATPA lead is filtered out of the draw (#443).

## v0.13.2-beta [2026/09/18]

### Highlights
- Generated arrivals spawn behind the arrivals on their runway's final, no longer 28–48 nm out behind outbound departures or VFR traffic.
- A generated arrival waits a few seconds rather than appearing within 3 nm and 1,000 ft of other traffic.
- A generated arrival the simulated approach controller slowed speeds back up once it no longer needs to.
- Auto arrival spacing is off by default for Tower; updating from 0.13.1 turns the Tower setting off once.

### Changed
- A generated arrival waits a few seconds rather than appearing within 3 nm and 1,000 ft of other traffic.
- Auto arrival spacing behind traffic on the runway is off by default for Tower; updating from 0.13.1 turns the Tower setting off once.

### Fixed
- Generated arrivals spawn behind the arrivals on their runway's final, no longer 28–48 nm out behind departures or VFR traffic flying outbound along it.
- A generated arrival far behind its leader flies its normal approach speed instead of being held to the leader's speed plus 20 knots.
- A generated arrival the simulated approach controller slowed speeds back up once it no longer needs to, until its handoff to you begins.
- With you on Approach or Center, the simulated approach controller no longer adjusts generated arrivals' speeds.

## v0.13.1-beta [2026/09/17]

### Highlights
- The simulated approach controller spaces a scripted arrival from 20 nm out on its expected approach, before the approach clearance fires.
- Inside 10 nm, with a student on Ground, the simulated tower tells a trailing arrival to reduce to final approach speed, and the instruction holds to touchdown.
- An aircraft vacating a runway holds taxi speed down a chorded exit and brakes only for the stop; an E175 clears SFO 28R at T in 28 s instead of 39 s.
- **Auto arrival spacing behind traffic on the runway** is a new Simulation Shortcuts setting per student position (GND and TWR, both on by default); turn it off to deliver scenario arrivals exactly as scripted.

### Added
- **Auto arrival spacing behind traffic on the runway** — a Simulation Shortcuts setting, per student position (GND and TWR, both on by default) like auto-cleared-to-land, and a session checkbox, that switch the simulated approach controller's in-trail spacing of scenario arrivals off so they are delivered exactly as scripted. With the student on Approach or Center the student is the approach controller: the spacing does not run and the session checkbox is greyed out.

### Changed
- The simulated approach controller now spaces a scripted arrival from 20 nm out on its expected approach, instead of waiting for the approach clearance to fire.
- The simulated approach controller adjusts an arrival's speed only until the arrival is 10 nm out or the tower student accepts its handoff, whichever comes first. A reduction already given stays in force across the boundary and across the handoff, as it would for a real receiving controller, until the student assigns a speed or the arrival is 5 nm out; it is not withdrawn at the boundary or on accept.
- A generated arrival the simulated approach controller was spacing behind its leader keeps its assigned speed when the student accepts its handoff, instead of accelerating on that tick; the speed lapses on the student's own speed command or at 5 nm.
- Inside 10 nm, when the student is working a Ground position, the simulated tower tells a trailing arrival to reduce to final approach speed instead of holding it at the 170-kt approach floor; the instruction stays in force to touchdown. A student on any other position gets no tower-level speed instruction.
- The terminal log shows the tower's "reduce to final approach speed" line, attributed to the scenario's tower position.

### Fixed
- An aircraft vacating a runway no longer slows at every bend of a chorded exit taxiway: it holds taxi speed down the exit and brakes only for the stop, so an E175 clears SFO 28R at T in 28 s instead of 39 s. Taxi over any short-chord taxiway is brisker for the same reason.
- The simulated approach controller's prediction of when a leader already on its exit will be clear now matches how the aircraft actually taxis it, instead of assuming one long brake from where it stands; fewer trailing arrivals are slowed or sent around behind a leader that will be clear in time.
- The departure-queue readout names the departure end for every aircraft in a line; an aircraft whose hold-short bar was named by the combined pavement id showed "10R/28L" while the aircraft ahead of it showed "28L".
- A LUAW line-up restored from a snapshot mid-turn now rolls out far enough to finish the swing onto the runway heading, instead of a fixed 80 ft that could leave it ~10° off.

## v0.13.0-beta [2026/09/17]

### Highlights
- **Tug moves.** `PUSHM $6A $6B` pushes or pulls an aircraft through two or more ramp points; **Push route…** on the ground view plans one by clicking, with each leg coloured by push or pull.
- Every pushback rolls the way a tug moves an aircraft: it turns only while moving, pauses at each reversal, starts and brakes at towbar rates, and a tug icon shows on the ground view.
- Pressing play after rewinding the timeline replays the recording instead of discarding everything past that point.
- A cleared departure rolls through the runway holding position into its line-up and starts the takeoff roll as it straightens onto the centerline, instead of stopping and re-accelerating.

### Added
- Issuing a command during playback asks for confirmation before it ends the replay and discards the rest of the timeline.
- An automatic go-around for traffic names the blocking aircraft, and why it blocked, in the terminal log.
- The terminal log shows the simulated approach controller's in-trail speed reductions.
- **Tug moves.** `PUSHM $6A $6B` walks an aircraft through two or more ramp points, working out per leg whether the tug pushes it back or pulls it forward.
- **Push route.** Right-click the ground view, pick **Push route…**, then click each ramp point; every leg draws coloured by whether the tug pushes or pulls.
- The push-route preview draws the path the tug will actually drive, with a dot at every point where it stops and reverses.
- A tug move that would put the aircraft on a runway, across a runway holding position, or along a taxiway it was not sent to is refused, naming the leg and the pavement.
- A `PUSH` or `PUSHM` for an aircraft already standing with its outline against a parked neighbour's is refused naming both aircraft.
- A `PUSHM` given to an aircraft already under tow replaces the rest of its move.
- The ground view draws the tow tug on its towbar ahead of the nose while an aircraft is pushed or towed, swinging with the nose-gear steering.

### Changed
- Every pushback and tug move now rolls the way a tug moves an aircraft: it turns only while moving on the type's turn radius, never pivots in place or slides sideways, and pauses about 5 s at each reversal.
- A `PUSH $spot` ends nose-out with a slow pull forward onto the mark, reached from whichever side needs the fewest reversals; an intermediate spot in a `PUSHM` is reached the same way.
- `PUSH FACE` and `PUSH TAIL` facings are now true headings resolved from the cardinal, not magnetic; at SFO the push ended about 13° off before.
- `PUSH @gate` parks on the stand's own heading and refuses a `FACE`/`TAIL` or facing taxiway.
- A bare `PUSH <taxiway>` pushes straight back onto a taxiway that lies across the push and S-curves onto the centreline of one that runs alongside it, ending on the taxiway either way; before, it stopped short of a taxiway that was not square behind the stand.
- A mid-push `PUSH FACE` amendment is accepted only during the straight push-off from the stand, before any turn has begun.
- A pushback past an aircraft parked at the next gate is judged by sweeping both aircraft's outlines along the rest of the move instead of by a two-half-wingspan rule, so a gate push whose neighbour sits beside its tail is no longer held (issue #222).
- A tow that would run into a parked aircraft stops where the two outlines would meet, tug included, and shows the parked aircraft as what it waits for.
- The pulls of a tug move run at 5 kt, the same as its pushes.
- Every push and tug move now picks up speed at 0.3 kt/s and brakes at 1 kt/s, the pace of a tug on a towbar, instead of the aircraft's own taxi rates (a stand push-off takes about 17 s to reach 5 kt).
- A tug eases off before a turn inside a move and eases onto its 1 kt crawl over the last 20 ft before a stop, rather than dropping onto either speed at the boundary.
- `HOLD` during a push or tug move brakes the aircraft to a stop over about 5 s instead of freezing it in place.
- A tow closing on a parked aircraft brakes at the towbar rate to its stop instead of halting from 5 kt in one instant, and the parked aircraft shows as what it waits for from the moment braking starts.
- A tow now sees a parked aircraft that a later leg of the same continuous move would run into, and starts braking one stopping distance before it rather than at the leg boundary.
- Taxiing traffic gives way only to the first leg of a push off a stand; a tow that has already reversed once (the second leg of a `PUSHM`, the push half of a three-point turn) yields to taxiing traffic like any other ramp mover instead of holding it for the length of the alley.
- A recording made before the spot-pushback change replays its spot pushback as a tug move too; the old phase that rotated the aircraft in place at 5°/s is gone.
- The ERAM `VP` keyboard amends an existing VFR flight plan instead of rejecting every plan with `DUP NEW ID`.
- ERAM `VP` refuses another sector's track with `NOT YOUR TRACK`, like the other flight-data edits.
- Filing from the CRC flight-plan editor on an aircraft that already has a plan amends it, keeping the dialog's speed, remarks and beacon.
- The flight-plan editor refuses that amendment with `ILL TRK` when another position owns the track.

### Fixed
- A taxi clearance whose consecutive taxiways do not meet no longer bridges them through a connector behind the aircraft: the detour ranks candidate connectors by pavement cost plus a reversal charge against the aircraft's heading instead of the bridge's raw length, so SFO `TAXI Y A A1 1R` after `PUSH Y A1` leaves taxilane Y through AY3 ahead of the nose rather than turning around in the alley for AY2.
- `VP` refuses an existing IFR or VFR-on-top flight plan with `DUP NEW ID` instead of converting it to VFR.
- Pressing play after rewinding the timeline replays the recording instead of discarding everything past that point; pausing, bookmarking and `SHOWAT` are equally safe.
- A CRC client connecting, starting a session or changing position while the timeline is in playback leaves the recording intact.
- Taking control clears the PLAYBACK badge on every connected client's timeline.
- Selecting a climb-via in the vTDLS editor clears and greys out the Maintain box, including when an amendment brings a climb-via SID.
- A SID transition defining both a climb-via and an initial altitude fills only the climb-via, leaving Maintain blank.
- A climb-via satisfies a facility that marks Maintain mandatory, so Send unlocks without an interim altitude.
- A PDC drops any field holding the `- - - -` placeholder, so no clearance goes out reading `MAINT - - - -`.
- A mandatory vTDLS field holding the `- - - -` placeholder counts as unset and keeps Send locked.
- An aircraft cleared onto a taxiway behind it turns around the way the route's next turn unwinds, instead of circling 270° at SFO spot 9.
- A turnaround rolls out pointing at the junction it is heading for, rather than a turning circle's width to one side of the taxiway.
- An aircraft leaving a gate no longer turns back toward a short ramp leg its turn out of the stand already carried it past.
- `WARPG` onto a gate or helipad parks the aircraft at that stand, so `PUSH` works without an intervening `TAXI`.
- An aircraft warped onto a gate rests on the stand's nose-in heading, so a following pushback starts with its tail down the alley.
- `WARPG` off a gate clears the recorded stand, so the Aircraft List and pilot phraseology stop naming a gate the aircraft has left.
- `TAXI $<spot>` to an aircraft already on that spot leaves it holding in position, matching a `TAXI $<spot>` it has to drive.
- A `TAXI` ending where the aircraft already stands names a taxi spot with its own token — `Taxi via $5A`.
- A completed `PUSH $<spot>` leaves the aircraft holding after pushback, so it can be pushed again from the spot; `PUSH @<gate>` still parks.
- The ground view's push items, on the aircraft and on a parking or spot node, are offered for an aircraft resting after a pushback, not only one at a stand.
- "Resume taxi" appears in the ground-map and Aircraft List menus only while the aircraft is actually held.
- The held-departures rundown reads "Pushing back (held)" mid-push and "Pushed back (held)" on a ramp spot, instead of "At gate (held)".
- Scenario arrivals are spaced by the simulated approach controller when the aircraft ahead will not clear the runway in time.
- An arrival no longer goes around when the aircraft ahead will have taxied clear of the runway before it crosses the threshold.
- An intersection departure lining up from a taxiway that crosses its runway follows the painted pavement onto the centerline instead of creeping across the junction on a synthetic diagonal.
- An aircraft that is already cleared for takeoff no longer brakes to a stop at the runway holding position and re-accelerates; it crosses the holding position rolling and flows into the line-up.
- A line-up runs its straight sections at taxi speed and takes the turn onto the runway at the speed that turn's own geometry allows, instead of holding one slow speed throughout.
- A takeoff clearance starts the roll as the aircraft straightens onto the centerline, rather than after a further 80 ft of taxi.
- Piston and helicopter aircraft accelerate from a standstill on the ground at the same rate as jets and turboprops, which is what their breakaway thrust allows.
- An aircraft held part-way through a turn — by `HOLD`, `GIVEWAY`, a cancelled takeoff clearance, or a session restored into a hold — no longer jumps backwards when the hold lifts.
- A held aircraft no longer takes a hold-short, stops at its parking spot, or finishes its taxi route while it is held; those happen on the tick the hold lifts.
- A takeoff clearance cancelled during line-up and then replaced by `LUAW` brakes onto the centerline instead of running to the end of the line-up at takeoff-flow speed.
- **Push back, face \<taxiway\>** on the ground view's right-click menu pushes the aircraft to that facing instead of failing.
- Taxi clearances onto SFO's ramp spot sub-lanes (`T5A`, `T6B`) get the same across-the-apron routing recovery as other ramp lanes.
- A taxi clearance to a ramp stand the map connects only via the taxiway cuts across the apron from the nearest stand.
- A `PUSH` with a facing echoes it as a cardinal (`PUSH $7A FACE E`) instead of a heading the command bar will not accept.
- `PUSH TE T` and `PUSH A A1` keep the facing taxiway in the echo instead of dropping it.

## v0.12.34-beta [2026/09/15]

### Highlights
- A taxi clearance whose last taxiway reaches the runway only through a short numbered stub (SFO `TAXI A F1 B 1L` via M1) now resolves.
- Two aircraft pushing back into adjacent ramp alley lanes no longer stop each other.
- A taxiing aircraft gives way to a pushback already in its lane instead of both freezing until `BREAK`.
- `FOLLOWG` works from a taxiway or spot hold-short, and a follower takes its departure-queue number directly behind its leader.

### Fixed
- A taxi clearance whose last taxiway reaches the runway only through a short numbered stub (SFO `TAXI A F1 B 1L` via M1) resolves, and the response notes the stub.
- Two aircraft pushing back into adjacent ramp alley lanes (SFO spots 5A/5B) no longer stop each other; a pusher still stops for traffic it cannot clear laterally.
- `FOLLOWG` applies to an aircraft holding short at a taxiway or spot bar; at a runway bar the refusal names the working `CROSS <rwy>; FOLLOWG <leader>` form.
- The ground datablock departure-queue number ranks an aircraft told to follow another directly behind its leader when it is bound for the same bar and within 600 ft of it, and keeps its number when the leader lines up; the Aircraft List status of a following aircraft shows the same number.
- A followed aircraft reaching its own departure runway holds as a departure, so `RES` no longer releases it onto the runway; it no longer stops at the far-side bar of a runway it is leaving.
- A taxiing aircraft that meets a pushback whose tail is already in its lane gives way and holds while the push completes, instead of both freezing until `BREAK`; a push still on its stand waits for traffic already rolling past, and an aircraft clearing or crossing a runway is never held for a ramp push. The held pushback, and the aircraft holding for one, show the aircraft they are waiting for on the ground datablock (`→CS (auto)`) like taxi yields do.
- An aircraft stopped beside a parked aircraft is released when the lane it will drive clears that aircraft by wingtip room, even though its nose still points at it.

## v0.12.33-beta [2026/09/15]

### Highlights
- `LUAW` from a hold-short just past a taxiway node lines up directly instead of pivoting a full circle first. (GitHub #438)
- The radar datablock and the Aircraft List flag aircraft whose actual type differs from the type filed in the flight plan. (GitHub #438)
- Scenario validation reports actual-vs-filed aircraft type mismatches.
- CRC's ERAM Ground Target shows the aircraft's actual type and heavy symbol, as the real one does.

### Added
- **Settings > Display > Radar Display > Highlight filed-vs-actual aircraft type mismatches** (on by default) tints the datablock type token amber when the aircraft flying is not the type its flight plan files. (GitHub #438)
- The Aircraft List gains a **Filed** column showing the flight plan's aircraft type, in amber, only when it differs from the actual type.
- Scenario validation lists aircraft whose actual type differs from the flight plan's (an `A388` filed as `B744`) in the CLI report and the Discord scenario-validation posts.

### Fixed
- CRC's ERAM Ground Target shows the aircraft's actual type and heavy symbol, as the real Ground Target does, instead of the filed type.
- `LUAW` from a hold-short a few feet past a taxiway node lines up directly instead of first pivoting a full circle in place at 3 kt. (GitHub #438)
- A line-up that follows the taxiway onto the runway no longer tugs the nose toward the runway heading during its first roll forward.
- A formation count filed ahead of the type (`2/C130/G`) no longer hides the aircraft type from the performance, weight-class and strip lookups.

## v0.12.32-beta [2026/09/14]

### Fixed
- Every message box in the client failed silently since v0.10.0-beta — the favorites import prompt and summary, the delete confirmations in the favorites editor and window profiles, the CRC-configure and check-for-updates notices — because the MessageBox.Avalonia package had been pinned back to an Avalonia 11 build that cannot load under Avalonia 12. Importing favorites now shows the add/replace prompt and the summary again. (GitHub #437)

## v0.12.31-beta [2026/09/14]

### Highlights
- **View > New Radar Window** / **New Ground Window** open extra, independent copies of the view centred on an airport you choose, restored on launch and saved in window profiles.
- The Radar View draws STARS ATPA cones and in-trail distances for arrivals on the same final (**Settings > Radar > Show ATPA cones and in-trail distance**).
- **Settings > Commands** can import and export your command verbs as a `.yaat-verbs.json` file.
- Importing favorites asks whether to add to your current ones or replace everything, and **View > Show Favorites Bar** hides the bar.

### Added
- **View > Show Favorites Bar** hides the favorites bar (in the main window, or the Terminal window when popped out); window profiles save the setting.
- Window profiles record whether the pop-out Favorites Panel is open, and a panel left open reopens on the next launch.
- **Settings > Commands** gains **Import…** / **Export…** to share your command verbs as a `.yaat-verbs.json` file; an import replaces only the commands the file lists.
- Importing favorites asks whether to add them to your current ones or replace everything, with a **Save Current As…, then Replace All** option that exports a library zip first.
- **View > New Radar Window** / **New Ground Window** ask which airport to base the window on, then open an extra, independent copy of the view centred there (own centre, range, zoom, filters and datablock positions; one shared selected aircraft), restored on launch and saved in window profiles.
- The Radar View shows STARS ATPA: with **Settings > Radar > Show ATPA cones and in-trail distance** on, an arrival in trail on a final gets a cone toward its leader (blue / yellow / orange for Monitor / Warning / Alert) and its in-trail distance in the datablock.

### Fixed
- Solo scoring: a facility-directive "Wake turbulence advisory missing" finding for an arrival behind a landing is one finding per encounter, clears on a correct CWT call, and no longer re-fires every second.
- Speech: "cleared into IR149, maintain route altitudes" now maps to `CMTR IR149` instead of dropping the route designator.
- Radar View: an aircraft appearing in a newly loaded scenario no longer inherits a conflict-alert field left over from the previous scenario.
- Ground View: loading a recording restores the saved center and zoom for that scenario, as loading the scenario itself does.

## v0.12.30-beta [2026/09/11]

### Highlights
- A taxi clearance to an aircraft off the taxiway network, after a plain `PUSH` or short of a junction, drives it onto the route instead of pivoting and jumping onto the first fillet.
- `FH` then `CAPP` joins the localizer instead of busting through, and a pilot who cannot intercept says so on frequency.
- Typing `@` or `$` in a `TAXI` or `PUSH` clearance autocompletes the airport's stands and taxi spots, and the Aircraft List names the stand an aircraft is parked at.
- At an airport with no ground layout a landed aircraft stops on the runway and *On landing* auto-delete removes it.

### Fixed
- Typing `@` in a `TAXI` or `PUSH` clearance now autocompletes the airport's parking and helipad stands (`TAXI C D @NEW1`), and `$` its taxi spots; previously the popup offered nothing after the sigil.
- The Aircraft List Info column names the stand for a scenario aircraft spawned at parking (`At parking A4` instead of a bare `At parking`), and a solo-training pilot at such a stand calls up with the stand name instead of "at the ramp".
- A taxi clearance off a stand clears the aircraft's recorded parking spot, so a stale stand name no longer counts as occupied when an arrival picks its parking.
- A `Coordinates`/`FixOrFrd` ground departure at a high-elevation field no longer spawns airborne: field elevation (and the ground layout) now resolve from the aircraft's `airportId` first — the same order `LoadOnRunway`/`LoadOnFinal` and `FieldElevationResolver` use — and fall back to the scenario's primary airport, instead of only the filed departure, which is absent for the cold-call spawns real scenarios author. (#427)
- `FH 260` then `CAPP` for runway 29 joins the localizer instead of busting through, including on vNAS approach ids such as `I29RY`.
- The runway-number intercept leniency compares magnetic with magnetic and applies only on aligned straight-in finals, not offset LDA/SDF/back-course approaches.
- "Unable, passing through the localizer" is a pilot transmission (amber, green with pilot speech shown, spoken in solo mode) instead of a grey response line.
- An aircraft that flies parallel to the final and never reaches it says "unable to intercept the localizer, request vectors".
- A crossing restriction's computed descent rate is dropped once a vector (`FH`, `DCT`, `CAPP`) removes the fix, so `DM` and `EXP` set the normal rate again.
- At an airport with no ground layout a landed aircraft stops on the runway and *On landing* auto-delete removes it instead of leaving it in the exit phase forever.
- A landed aircraft stopped on a layout-less runway no longer reports "clear of runway".
- A taxi clearance to an aircraft off any taxiway node (after a plain `PUSH`, or stopped short of a junction) drives it onto the route instead of pivoting and jumping onto the first fillet.
- Virtual route nodes take their id from their position, so two same-seed runs and a restored snapshot serialise the same taxi route.
- The ground overlay draws free-space route legs (the drive from the aircraft onto its route, the ramp-lane cuts) that it previously skipped.
- An aircraft entering a taxiway fillet off the painted centerline converges onto it over the next few dozen feet instead of stepping sideways in one tick.
- An aircraft that reaches a fillet short of its start rolls up to it at its own speed instead of being slid onto the curve.
- The navigator never writes a position farther than the aircraft drove in a tick; the test suite fails on any such jump (`GroundNavigator.ThrowOnTeleport`).
- A session restored from a snapshot taken mid-fillet resumes from where the aircraft stands instead of jumping back to the corner's entry node.
- A runway crossing's tail-clearance follows the taxi route past the far side, so a route that turns right after the crossing no longer skips the fillet.
- A landing aircraft cleared to taxi while rolling out gets a route that starts where it is and rolls to the exit, instead of being placed on the exit fillet.
- The runway-crossing speed floor no longer overrides the fillet speed cap; a jet slows to the curve's safe speed through a tight crossing fillet.
- A crossing that reaches an uncleared runway holding position within a fuselage length past the far side stops at the far-side bar instead of rolling through it.

## v0.12.29-beta [2026/09/10]

### Fixed
- Instructor overrides (`FHN`, `CMN`, `SPDN`, `WARP`, `WARPG`, `TRATE`, `DEL`) act immediately under a command run delay, even when chained with a pilot instruction; a mistyped verb is refused at once instead of after a "Pilot complying" acknowledgement.

## v0.12.28-beta [2026/09/09]

### Highlights
- A takeoff roll spools up from breakaway thrust instead of leaping to full acceleration, and turboprops and pistons roll at their own rates: a C172 now uses ~1,120 ft to rotate while a B738 still lifts off in ~3,560 ft.
- Taxiing from a standstill accelerates at a realistic breakaway rate instead of 5 kt/s, and ground speed no longer jumps as it nears its target.
- `ATXI 28L` / `ATXI 28L@J` air-taxis a helicopter to the runway holding position, ready for `CTO`, `LUAW` or `CROSS`; a taxi clearance naming a different runway warns that it is a runway change.
- A takeoff clearance chained with another command keeps a pre-armed departure turn or altitude, and `THEN`/`AND` chains split into the same units as their `;`/`,` forms.

### Fixed
- A takeoff roll no longer leaps to full acceleration on the first tick: thrust spools from a part-power (breakaway) rate to the type's steady rate over the first seconds (jet 1.0 → 5.0 kt/s over 5 s, turboprop 0.8 → 4.0 over 4 s, piston 0.5 → 2.7 over 3 s), so a B738 cleared for takeoff from line up and wait creeps for the first few seconds and still reaches 145 kt in ~31 s / ~3,560 ft.

  A rolling takeoff that arrives already moving picks up the spool where its speed implies. Turboprops and pistons no longer roll at the jet rate (every profile carried a placeholder 5 kt/s): a C172 now uses ~1,120 ft to rotate instead of 610. The same-runway separation, rejected-takeoff and preceding-departure predictors project on the same ramp.
- Taxiing from a standstill accelerates at a realistic breakaway rate (1.0 kt/s for jets and turboprops, 0.6 for pistons and helicopters) instead of 5 kt/s: the navigator and physics were each integrating speed toward the same target, and the navigator's nominal 3 kt/s was never what the aircraft did.

  Physics is now the only integrator of ground speed (pushback and runway-exit re-acceleration use the same taxi rates), braking curves execute at the rate they were planned with, and speed no longer jumps by up to 2 kt when it nears its target on the ground. An aircraft told to follow another closes up to its stop gap at walking pace behind a stopped lead instead of freezing at the follow distance.
- A lining-up aircraft pinned behind a lined-up-and-waiting one no longer creeps toward it one sub-tick in four: the ground conflict detector treats an aircraft commanding forward speed as a mover even while a stop has it at 0 kt.
- A command typed at a live-traffic aircraft that its seeded state refuses (a taxi to an airborne one, say) no longer leaves the aircraft assumed: the assume is undone and the refusal reads as it would for any aircraft.
- Two STARS facilities that share a tower P-list id (ZOA's FAT and NCT both define `P1`) keep separate lists: the coordination lists no longer re-broadcast every second on every ZOA room, dwell order is stable, and snapshots no longer differ each second.
- Rewinding to an exact snapshot ("test my fix" mode) re-pushes the flight strips, PDCs, coordination lists and CRR groups as the rewound engine holds them, instead of leaving the abandoned run's view on every client.
- A server running without VATSIM login (`RequireVatsimAuth` off) lists every vNAS ARTCC in the Create Room picker, so a dev session can open a room for any ARTCC.
- Rewinding or opening a bug bundle onto an aircraft mid-landing restores the landing it was flying — a piston no longer flares and rolls out on jet speeds, and the plan survives a snapshot taken before the aircraft's first tick.
- After the recall interval a recalled STARS coordination message reverts to Unsent at the sender with its text intact, as CRC shows it, instead of vanishing from every list; a new `RD` while that item stands is refused, and a re-sent one no longer skips the release chime.
- A strip moved with `STRIP`, `HSM` or `SEPM`, or copied with `SCAN`, reaches the receiving facility's vStrips as a strip and not as an empty slot.
- A chain headed by a handoff, scratchpad or accept verb (`HO 3G; PAUSE`, `SP1 ABC; PAUSE`, `ACCEPT 3G; PAUSE`) is refused as a chain instead of stuffing the rest of the line into the position or scratchpad, and `THEN`/`AND` chains (`HO 3G THEN ACCEPT`) split into the same units as their `;`/`,` forms.
- A takeoff clearance (`CTO`, `CTOPP`, `LUAW`, `CTOC`, `GO`) chained with another command no longer cancels a pre-armed departure turn or altitude (`AT 2000 TL 270`); it supersedes only the heading or altitude its own text assigns, never a speed. A queued block that survives a chained clearance now fires ahead of the chain's remaining commands instead of being stranded behind them.
- `ATXI 28L` (or `ATXI 28L@J` for the bar on taxiway J) air-taxis a helicopter to the runway's holding position and holds it short as a departure, ready for `CTO`, `LUAW` or `CROSS`, instead of setting it down on the pavement; `ATXI $spot` holds at the spot instead of parking there.
- A taxi or air-taxi clearance naming a runway other than the assigned departure runway warns that it is a runway change and that the departure clearance issued for the old runway no longer applies, instead of switching silently.
- `TAXIALL` routes every parked aircraft to the destination from where it stands, instead of moving only the aircraft already at the runway; `TAXIAUTO $spot` auto-routes to a taxi spot.
- The pilot reads back an air taxi to a runway with the runway ("air taxi to runway two eight left, at juliet"), and speech input accepts "air taxi to runway 28L at taxiway J".

## v0.12.27-beta [2026/09/08]

### Highlights
- A command typed at a live-traffic aircraft assumes it automatically; `UNASSUME` hands it back to the feed.
- vTDLS follows flight-plan amendments, applies a SID's defaults when you pick one, shows the aircraft type once, and lets you select and copy its text.
- Rewinds, bug bundles and client-side replays now carry the session settings, CRR groups, ASDE-X/SAID edits, query flashes and lined-up departures the live room had.
- A planned server restart keeps every room's timeline bookmarks.

### Added
- A command issued to a live-traffic shadow assumes it first and then applies (`FH 070` to a shadow answers `UAL123 assumed — Fly heading 070`), so you no longer type `ASSUME` before the first instruction; a `SAY` query alone, a surface shadow, and anything a preset or AI controller sends still refuse, since a question or a script must not take control of a real aircraft.

  `UNASSUME <callsign>` undoes an accidental assume: the simulated aircraft is removed and the feed's shadow reappears on the next update while the feed still tracks it. Neither verb chains, and a chained `PAUSE ; FH 090` typed at a shadow is refused before it can take the aircraft.

### Changed
- The Favorites add / edit / batch flyouts no longer offer a per-favorite Width: the panel fills its grid cells and the inline bar never used it, so the spinner only changed exported JSON. Height stays (it sets the row height in the pop-out panel). Existing favorite files that carry a width still load.
- A STARS coordination release that was acknowledged now shows its "about to expire" warning for the last 30 seconds of its 3-minute life instead of the last 2 minutes, matching the CRC manual's wording.
- `PAUSE`, `UNPAUSE`, `SIMRATE` and the `BM` bookmark verbs are simulation bodies now (the server only relays the result), so a client-side replay or a headless room accepts them like any other command. With no scenario loaded they answer "No active scenario" instead of reporting success and doing nothing.

### Fixed
- Picking a SID or transition in the vTDLS editor applies that transition's Facility-Engineer defaults (expect, climbout, climb via, maintain, contact, departure frequency, local info) to the clearance the way the real vTDLS does; it used to fill only the fields still blank, so a SID change kept the previous SID's values.
- The vTDLS editor's SID, transition and altitude boxes keep a minimum width instead of being squeezed by the wide climb-via box.
- The Flight Plan Editor's Amend button is fully visible again; the ICAO EQ field had pushed it off the end of the row at the window's saved width, and the window now refuses to shrink below the row.
- A local dev server (`RequireVatsimAuth=false`) lets the dev user open a room for any ARTCC and load its scenarios; a dev session minted without an ARTCC was refused on every room create with "Your ARTCC couldn't be determined".
- vTDLS shows the aircraft type once with its equipment suffix (`B77W/L`), not `B77W/L/L`, when the scenario filed the suffix inside the type.
- A flight-plan amendment (the flight-plan editor, `FP`/`VP`/`DA`, `APT`, a cruise-altitude change or a CRC edit) refreshes the aircraft's vTDLS entry the way it already reprinted its strip, and an open vTDLS editor shows the amended plan in place (re-selecting the SID and transition when the route changed) instead of keeping the one it opened with; vTDLS kept showing the original route and altitude until the page reconnected.

  The PDC's ACARS `EQUIPMENT` line also shows the type once with its suffix.
- vTDLS flight-plan text is selectable: the header block (callsign, beacon, route, type, remarks, CID, cruise level) and the footer status can be highlighted and copied, as on the real vTDLS web page. The DCL/PDC list rows stay click-to-select.
- The vTDLS flight-plan editor resolves the SID transition from the filed route for every SID whose transition is named after its fix (`SNTNA2 ORRCA` now, not only `TRUKN2 ORRCA`); it used to depend on the facility config also filling the transition's optional first-route-point field.
- Rewinding a live session to before a `DEL` on a live-traffic shadow no longer brings the shadow back: the replayed removal re-suppresses the callsign, so the feed does not re-add an aircraft the controller deleted.
- A client-side replay or bug bundle reproduces the ASDE-X and SAID datablock edits (tags, scratchpads, suspends, alert inhibits, terminates) and `ASDXALERTS` the way the live room applied them; before, only the live server rebuilt them.
- A replayed or rewound session shows a STARS query flash for the seconds it had left at that point in the session, not one that expired with the original wall clock, and a military-route exit-fix estimate (`SAYEXIT`) reads the session clock instead of the real time of day.
- A rewind or bug-bundle snapshot that lands while a departure is still lining up no longer leaves it parked on the runway at zero speed: the line-up rebuilds from where the aircraft is (rolling on, or holding in position for `LUAW`) instead of faulting every second.
- A planned server restart keeps every room's timeline bookmarks (ids, names and times); the checkpoint never wrote them before.
- `CAACK` behind a `WAIT`, inside a chained block (`FH 090, CAACK`) or in a scenario preset acknowledges the conflict alert; it silently did nothing there before. A track verb that has no body on that path now warns instead of being dropped.
- ERAM CRR groups survive a rewind, a bug bundle and a client-side replay: the group definitions are simulation state now (snapshotted beside the tower lists) instead of room state only the live server rebuilt; a rewind or restart re-pushes the groups it rebuilt and clears the ones it no longer holds, so CRC never keeps a phantom group it cannot delete. A planned-restart checkpoint written before this build loses its CRR groups.
- A recording now carries the session settings that were already on when the scenario loaded (auto go-around on an occupied runway, auto cross, solo mode and the rest), so a bug bundle's snapshots, a rewind into another room and a client-side replay run the session as it was flown.

  Before, only a setting toggled mid-session was recorded, and every exported bundle's snapshots were regenerated with the defaults — the S2-OAK-4 bundle spoke a traffic-on-the-runway go-around at t=1100 while its own snapshots showed the trigger off and a later go-around for a missing landing clearance.

## v0.12.26-beta [2026/09/08]

### Highlights
- Pattern modifiers name any runway (`MLT 33`, `CTO MLT 33`, `COPT MLT 28L`), and the new `OTG` prefix fires a command after the aircraft's next touch-and-go, low approach or go-around.
- Replaying a recording, rewinding or opening a bug bundle now rebuilds the flight strips, PDCs, coordination lists and STARS display state as the live session had them.
- A departure no longer rolls through a preceding departure on the same runway, and a taxi clearance no longer cancels a pre-armed departure turn or altitude.
- The Favorites panel follows the selected aircraft (Ground tab for a ground target, Air for an airborne one) and packs its buttons edge to edge.

### Added
- Pattern modifiers name any runway: `MLT 33`, `CTO MLT 33`, `COPT MLT 15`. In the first slot a 1–2 digit token (with an optional L/C/R) is a runway, so a pattern altitude given alone needs three or more digits (`MLT 015`); after a runway the shorthand still works (`CTO MLT 28R 15`). A runway the airport does not have is rejected.
- `COPT`, `TG`, `SG` and `LA` accept the `CTO` pattern modifiers with a runway and altitude (`COPT MLT 28L`, `TG MLT 28L 15`): the clearance is flown on the current runway and the next circuit transitions into the named runway's pattern. Pre-issued clearances carry the runway too. A go-around instead of the option cancels the armed runway and warns the RPO to re-issue; the pilot reads the pattern runway back.
- `OTG` ("on the go") condition prefix: `OTG MLT 28L` fires the command once the aircraft is climbing out after its next touch-and-go, stop-and-go, low approach or go-around, so a runway or direction change can be given together with the option it is about to fly; if the aircraft lands full-stop instead, the command (and anything chained behind it) is dropped with "unable — landed full stop".
- The Discord server shows progress towards YAAT's monthly hosting cost, fed by Ko-fi: a sidebar ticker channel, a pinned progress embed listing this month's supporters (surplus rolls into the next month), and One-time / Monthly Supporter roles claimed through Ko-fi.
- `FP` accepts `OTP/055` as the altitude to file a VFR-on-top plan.
- `RDTXT /DR EXPECT 28R` sets a held release's text on a named coordination list; `AS OAK_GND` and `AS NCT_APP@1M` select a position by callsign when its TCP is shared.

### Changed
- Coordination (`RD`/`RDH`/`RDR`/`RDACK`/`RDDEL`/`RDPOS`/`RDTXT`/`RDAUTO`, the release-expiry timers and the removal on `TRACK`) is simulation logic now: a replay, a rewind or a bug bundle rebuilds the STARS coordination lists as the live session had them, under the same item ids, and a rewind re-syncs CRC's lists when it lands.
- The STARS tower lists keep each aircraft's entry time through a rewind, a bug bundle and a session restore, so the list order matches the live session.
- The PDC lifecycle (auto-queue on spawn, send, the three-second auto-WILCO, the two-hour expiry, removal on track, `TDLSOPS`) and the flight-strip logic (every strip verb, the auto-printed departure and arrival strips, the preset and deferred strip commands, the amendment reprint) are simulation logic now, so replaying a recording in the client rebuilds the strips, DCL and PDC lists as the live session had them instead of leaving them empty.
- One session clock: a session's start instant is pinned at load (the server's clock; a restart re-pins it) and rides the recording, so a replay or a rewound bundle computes its magnetic declinations from the day the session started (it used the day the server *process* started) and every later time-of-day readout derives from the same instant. Bug-bundle manifests carry it as `SessionStartUtc`.
- PDC timestamps and the strip proposed-departure / ETA text read the session clock, so a rewind or a bundle reconstruction shows the times the live session showed. A departure strip's PDT is the session time at print (it was real time plus the elapsed seconds, ten minutes ahead at t=600); the PDC two-hour expiry and the three-second auto-WILCO count sim seconds, so a paused room expires nothing and a 4× room expires after two sim hours.
- The reported-METAR observation clock (the :53 routine issuance and SPECI look-backs) runs on the session clock, so the :53 grid follows sim time rather than real time; after a rewind the rebuilt issuer resumes that grid, carries the routine already issued instead of reverting to the loaded METAR text until the next :53, and no longer re-stamps every station on its first tick.
- A CRC-console full consolidation (`C1N1R+`) moves the sender's consolidated descendants and respects attendance, like the typed `CON+`.
- `ATXI` to a helicopter off the airport or above 500 ft AGL is refused ("unable, request landing at …"); air taxi stays an on-field movement.
- A recorded command whose outcome on playback differs from the live session logs a replay-fidelity warning.
- A flight plan filed by typing `FP`, `VP` or `DA` tags the filing position as its creator, so the STARS auto-track acquires the aircraft when it squawks its assigned code, as a CRC-entered plan does.
- Recordings and bug bundles include the commands the live session refused, with their verdict.
- Typing any command during playback takes control of the session, whether or not the command is accepted.
- `INHCA` and `CAACK` typed without an active position apply instead of being refused, as they always did on playback.

### Fixed
- A departure no longer rolls through a preceding departure on the same runway: at a standstill the pilot declines the clearance until the aircraft ahead has crossed the runway end or is airborne with the 7110.65 §3-9-6 spacing (3,000 / 4,500 / 6,000 ft by category; a departure ahead that has rejected its takeoff never counts as airborne), and once rolling the takeoff is rejected when the roll would reach a leader still on the runway.

  The Category I behind Category II spacing is 3,000 ft (was 4,500) in the solo-training evaluator too.
- A live session pre-selects the airport the chosen position names (`OAK_APP` → OAK, `SFO_B_APP` → SFO) instead of the facility's first STARS-area airport, which put NCT positions on SJC.
- The Favorites panel switches to the **Ground** tab when a ground aircraft is selected and to **Air** for an airborne one (Vehicle and Airport stay manual), and its buttons sit edge to edge in the grid, filling from the top-left, instead of floating in oversized cells.
- With a pilot-reaction delay set, a new immediate instruction cancels a pending `WAIT`/`BEHIND` at once; the superseded `WAIT` no longer fires later and overrides the newer heading, altitude or speed.
- A coordination message with a `,` or `;` in it (`RDTXT /1 HOLD, GO`, `RDH 1 EXPECT DELAY; CALL`) is sent whole: the text used to be cut at the separator and the tail dispatched to the aircraft as a command whenever it happened to parse as one (`GO`, `HDG 280`). The message runs to the end of the line, also when it follows another chained command (`HO 3G; RDTXT /1 HOLD, GO`). Scratchpad, `AN` and half-strip text still chain on `,`/`;`.
- `R270`, `L270`, `R360` and `L360` are refused for an aircraft on the ground instead of wedging it: `CTO, R270` used to arm an airborne 270 ahead of the takeoff roll, the aircraft never moved, and `CTO`/`CTOC` were refused until a `WARPG`. The paired form is now refused before anything applies, with a pointer to `CTO MR270` / `CTO ML270` (a 360 has no departure form; clear for takeoff and issue it once airborne); `CTO; R270` still queues the turn until airborne.
- A chain led by a pattern modifier (`EXT DOWNWIND; CLAND 28R`) issued after a queued pattern entry (`AT FIX ERD 28R`) is no longer refused with "No upcoming downwind leg to extend" when the queue is only partly superseded (a pilot reaction delay, or an incoming command on a single axis): the pre-dispatch validation dropped the queued entry from its working copy before checking for it.
- A bare `FOLLOWF` typed while a traffic call is still pending is no longer refused with "Unable, say traffic callsign": the pre-dispatch validation ran on a copy of the aircraft that had no record of the pending call.
- A chained surface clearance (`TAXI D; CROSS 28L`, `PUSH; TAXI …`, an exit instruction in a chain) no longer cancels the aircraft's queued altitude, speed and heading instructions — a pre-armed departure turn or altitude survives the taxi phase (7110.65 §3-7-2 taxi clearances never amend the departure clearance). `GO`, `CTOPP`, `APT`, `FOLLOW` and helicopter `LAND` no longer clear the whole command queue when issued.
- `RWY` to an airborne aircraft no longer clears its queued altitude and speed instructions (it re-assigns the runway and cancels only queued lateral plans), applies to an aircraft that is not yet in a phase instead of answering "Unable to Assign runway", and a `TAXI` or `TAXIAUTO` rejected because the aircraft is airborne no longer empties the command queue on its way out.
- Typing a strip, track, coordination or TDLS command behind a condition prefix (`WAIT 1 AN 1 ✓`, `AT FIX HO 3G`) no longer crashes the server: the compound splitter treated the single-unit result as a compound and re-routed it forever.
- Rewinding across a flight-plan amendment (`FP`, or an amendment from CRC's flight-plan editor) no longer stacks a duplicate departure strip in the printer: the reprint keeps the id the live session gave it.
- Rewinding a session restores the flight strips and PDCs as they were at the target time — including the clearance a sent PDC carried and its pending auto-acknowledge — and re-sends them to every Strips and TDLS view; restarting a scenario starts from the scenario's own strips and PDCs instead of carrying the previous run's. Strips and the TDLS session are now part of every recording, bundle and session checkpoint.
- Leaving a room empties the Strips and TDLS views, docked or popped out, so the previous room's strips can no longer be moved or printed; restarting a scenario keeps only the separators you placed, and a rewind after the restart keeps them too (#424).
- Rewinds and bug-report bundles re-create separators, half-strips, blank strips and scanned strip copies under the ids the session gave them, so a later edit, move or delete of one of them replays correctly (each was re-created under a fresh random id before).
- Bug-report bundles and rewinds reproduce the departure strip and PDC of an aircraft added with `ADD` during the session, re-apply the TDLS actions the session recorded (they were skipped on reconstruction before), and drop the room assignment of an aircraft that was deleted.
- A `FOLLOW` keeps its sequencing hold when the lead reaches the runway on a helicopter landing, a stop-and-go or a low approach (#418): only a full-stop landing and a touch-and-go counted as being ahead in the pattern, so the follower stopped holding and closed on traffic still over the runway.
- A jet or turboprop crossing midfield to enter a pattern from the wrong side crosses at 1,500 ft above the field (or its own pattern altitude if higher) instead of 500 ft above its already-elevated pattern altitude.
- `MLT`/`MRT` that switches runways reports "(crossing midfield)" when the transition crosses the field, as pattern entries do.
- A jet or turboprop sent across the field by `MLT`/`MRT` from the wrong side flies the same teardrop descent to pattern altitude that a wrong-side pattern entry does, instead of joining the downwind at its crossing height.
- An aircraft on one runway's upwind told `MLT`/`MRT` to a close parallel (OAK 28R → 28L) continues its upwind and turns crosswind only beyond both departure ends into the new runway's pattern, instead of turning across the field to the new downwind; from the parallel's downwind it crosses over at midfield at pattern altitude (opposite side) or re-intercepts the offset downwind (same side). A takeoff clearance onto a parallel's pattern (`CTO 28R MLT 28L`) flies the same transition.
- `MLT`/`MRT` with a runway now also moves the pattern runway, so the circuit built after the next go-around or touch-and-go belongs to the runway named, not the one the aircraft was told to leave.
- A fresh vector or `DCT` cancels a queued `MLT`/`MRT` (#422): the pattern-direction command waiting behind a condition survived the supersede and turned the aircraft back into the pattern the vector had taken it out of.
- A fresh vector cancels a queued pattern modifier (`EXT`, `TD`, `SA`, `L360`, `P270`, `CA`) or landing option (`TG`, `SG`, `LA`, `COPT`) instead of letting it fire later.
- A vector or an altitude assignment no longer cancels a queued taxi, hold-short, pushback or takeoff clearance.
- A restated altitude cancels a queued crossing restriction (`CFIX`), and a vector leaves it alone.
- The pilot's "midfield downwind" reminder fires at midfield of the downwind leg instead of abeam the landing threshold.
- Restoring a room after a planned server restart no longer stalls every other room's tick until the restore finishes.
- A point-out nobody acknowledges is withdrawn after 30 seconds and the initiator is told to coordinate verbally, instead of being acknowledged on the absent controller's behalf (7110.65 §5-4-7); a point-out to your own position in solo mode still waits for you even when the room's student TCP did not resolve.
- A room restored after a planned server restart can no longer be advanced by the tick loop while its restore is still in progress.
- Replaying a recording in the client auto-tracks a departure appearing on STARS over an `autoTrackAirportIds` airport, and a `.AUTOTRACK` change made mid-session, as the live session did; rewinds and bundle reconstructions reproduce both.
- Replaying a recording in the client auto-tracks an aircraft squawking the beacon its flight plan was filed with, as the live session did.
- Replaying a recording in the client runs delayed handoffs, auto-accept and the point-out timeout, so track ownership follows the live session between snapshots instead of snapping to it at each restore.
- Rewinding or exporting a bundle reproduces which positions a CRC client was working at each second, so auto-accept, point-out withdrawal, delayed handoffs and consolidations decide as they did live instead of as if nobody (a bundle) or today's clients (a rewind) were signed on.
- A window snapped against a screen edge stays there across launches instead of reopening at the screen's top-left corner. (#408)
- A window profile applied to an already-maximized window now saves the profile's position, so it returns there after a restart.
- Replaying or playing back a recording whose generators never fired no longer invents generator traffic the session never had.
- Replaying a recording no longer raises conflict alerts on aircraft established on final that the live session correctly stayed quiet about. Approach-corridor suppression was configured per host, so only the live server had it.
- Replaying or playing back a recording removes aircraft the live session auto-deleted, when it did, and rebuilds a solo session's evaluation findings.
- Radar and surface history trails are rebuilt during playback and rewind instead of appearing only after a snapshot restore.
- Wind from a weather timeline now reaches aircraft as a smooth per-second change instead of 1° / 0.5 kt steps, and identically on playback.
- A pattern aircraft told to follow traffic on final turns base once that traffic has passed and the spacing will work out, instead of waiting for it to touch down.
- A helicopter cleared to land at a spot from off the airport flies an approach — holding its altitude, descending to 500 ft AGL near the field, then a 6° final onto the spot — instead of dropping to 100 ft AGL miles out.
- Bundle snapshots and rewinds keep a holding or hovering aircraft in its hold across a flight-plan amendment, instead of replaying the amendment's CRC echo as a pilot command that cancels it.
- A helicopter with no active phase accepts `LAND @spot`, `ATXI`, and `CTOPP` from the air; the airport is resolved from its flight plan instead of refusing with "No airport ground layout available".
- Replaying or rewinding a recording resolves STARS interfacility handoff codes (`` `31H ``) the way the live session did, instead of failing the handoff.
- After a rewind, `AS` position selections and track ownership match the live session at that time: recorded `AS`, `ACCEPTALL` and `HOALL` replay, and later selections are dropped.
- Playing back a recording applies the squawk-all (`SQALL`/`SNALL`/`SSALL`) and `CFR` commands the live session issued, instead of dropping them.
- Playing back a recording spawns the aircraft an `ADD` command generated — same callsign, beacon code and CID — and taxis the parked aircraft a `TAXIALL` moved, instead of dropping both.
- Playing back a recording reproduces the `ACCEPTALL`/`HOALL`, ghost-track, datablock-reposition and conflict-alert acknowledgements the live session issued.
- Playing back a recording reproduces the position consolidations (`CON`, `CON+`, `DECON`) the live session issued, including a full consolidation's track transfers.
- Rewinding a session or exporting a bug bundle applies the `ADD`, `TAXIALL`, squawk-all, `CON`/`DECON` and `ASDXALERTS` commands the live session issued, instead of dropping them.
- Rewinding a session honours the pilot reaction delay each command had live, so aircraft respond when they did instead of seconds early.
- Playing back a recording reproduces the pilot read-backs, "unable" responses and frequency gates the live session had.
- Rewinding a session or exporting a bug bundle reproduces the STARS per-position display state, departure clearances, hold annotations, ERAM keyboard entries (`QT`, `QH`, `QQ`, `QR`, `QS`, `LF`) and CRR groups CRC set, instead of dropping them.
- Rewinding or exporting a bundle reproduces the flight strips an instructor or CRC vStrips requested by hand and the ASDE-X safety-logic configuration (closed runways) CRC pushed. A same-room rewind no longer stacks a duplicate copy of a requested strip, and a strip requested from CRC vStrips now reaches the instructor's Strips tab and the vStrips web app immediately.
- Rewinding a session or exporting a bug bundle applies a typed `APT` destination change with the arrival-procedure clear it had live, instead of only the new destination.
- Rewinding a session or exporting a bug bundle reproduces the CRC F13 coordination entries, the STARS console consolidations (`C1N1R`, `C1N1R+`, bare `C`) and a CRC client's position sync onto its RPO, instead of dropping them.
- Rewinding a session or exporting a bug bundle places the unsupported data block a CRC-entered flight plan created where the controller clicked, instead of losing it.

## v0.12.25-beta [2026/09/02]

### Highlights
- A departure rolling toward an aircraft blocking its runway now rejects the takeoff, brakes to a stop, and holds in position.
- After clearing the runway, pilots call ground naming the parking they picked ("clear of runway 28R at W, taxi to gate 29"); a solo Ground student answers with a taxi clearance.
- Mentors granted access to another ARTCC's scenarios can pick that ARTCC when creating a room.
- Taxiing aircraft follow the painted fillet through corners instead of pivoting square at the junction and swinging back.
- Scenarios that keep spawning traffic now delete arrivals when they reach their parking spot, so the field does not fill up; Settings > Auto-Delete Aircraft still overrides.

### Added
- After landing and clearing the runway, pilots call ground ("clear of runway 28R at W, taxi to gate 29") naming the parking they picked; a solo Ground student answers with a taxi clearance to it, and the pilot asks again every two minutes until someone does.
- Mentors the server operator has granted access to another ARTCC's scenarios can pick that ARTCC when creating a room; the scenario list, live-session picker, weather, and CRC alias file then follow the room's ARTCC.
- A departure rolling toward an aircraft blocking its runway now rejects the takeoff, brakes to a stop, and holds in position (on by default).
- A cleared departure that hasn't started rolling declines the clearance ("unable, traffic on the runway") when another aircraft blocks the runway ahead.
- Solo training scores a rejected takeoff for a runway occupant, a stop that can't clear the traffic, and a runway overrun.

### Changed
- Scenarios that keep spawning traffic (timed spawns or generators) but leave `autoDeleteMode` unset now delete arrivals when they reach their parking spot, so the field does not fill up; static scenarios keep them, and Settings > Auto-Delete Aircraft still overrides.

### Fixed
- The server now refuses to open a room, or fetch a catalog scenario, for an ARTCC the signed-in controller isn't entitled to, instead of trusting the client's ARTCC.
- The Load Scenario dialog's "scenarios hidden" note no longer refers to the retired training access key.
- An aircraft on an extended downwind holds altitude past the base-turn point instead of climbing back toward pattern altitude.
- Occupied-runway advisories (landing/option and takeoff clearances) now warn about traffic frozen on the runway by `HOLDPOSITION` or `GIVEWAY`, such as a stopped crossing.
- `CTOC` mid-roll aborts realistically: reaction delay, maximum braking on the centerline, a "stopped on the runway" report, then holding in position.
- `CTOC` at or past V1 draws "unable" and the takeoff continues — unless the runway is blocked ahead beyond what the departure can overfly.
- `CTOC` during a helicopter liftoff sets it back down (low) or stops it in a hover (established) instead of failing.
- Aircraft removed with `DEL` now appear in the Session Report Aircraft tab as dropped instead of vanishing.
- Recordings and bug bundles replay with the magnetic declination of the day they were made, so a replay months later reproduces the original headings and positions exactly instead of drifting with the magnetic model.
- In solo training, answering a "ready to taxi" call with `TAXIAUTO` now closes the pilot's request instead of leaving the pilot re-asking every two minutes.
- The `LUAW` "holds a landing clearance" warning (7110.65 3-9-4.c) fires only while the arrival is still airborne; a landed aircraft rolling out no longer triggers it.
- Runway-safety and military-training-route advisories no longer repeat the aircraft's callsign at the start of the message.
- `CTO` issued while a preceding arrival is not yet clear of the runway (rolling out, touch-and-go, stop-and-go, exiting, or airborne over it) draws the 3-9-6 advisory.
- A landing clearance over a live-traffic shadow that has landed and is still rolling out names it as a rollout and cites 7110.65 3-10-3.a.1, instead of the generic occupied-runway wording.
- Taxiing aircraft follow the painted fillet through corners instead of pivoting square at the junction centre and swinging back onto the centerline.
- A fillet that is gentle for most of its length is taxied at speed and slowed only for its tight stretch.
- `TAXIAUTO` no longer detours around a runway end when the direct route across the runway is cheaper.
- Explicit taxi routes no longer resolve through fillets too tight for any aircraft to steer; OAK `TAXI F 33 D` back-taxis the runway between F and D again.
- An aircraft crawling in a queue on a long straight after a corner no longer logs a spurious circling error and jumps ahead to the next node.
- After a corner, a taxiing aircraft a few feet off the centerline slides back onto it instead of swinging its nose across the line and hunting.

## v0.12.24-beta [2026/08/31]

### Highlights
- Typing a position after `ADD`'s `@` shows a live preview — parsed breakdown, validation, and an altitude hint.
- An aircraft on short final that isn't lined up with its runway goes around instead of continuing to land.
- Jets and turboprops fly the traffic pattern 500 ft above the airport's published pattern altitude.
- Pattern turns to final no longer overshoot onto a parallel runway, and pattern descents touch down at the aiming point.

### Added
- Typing a fix/radial/distance after `ADD`'s `@` shows a live preview — parsed breakdown, unknown-fix and radial-range validation, and a required-altitude hint.
- A commanded pattern size (`PS`) tighter than the aircraft can turn draws a pilot "unable" call and is flown at the flyable minimum.
- An aircraft on short final that is not lined up with its assigned runway goes around ("we're not lined up") instead of continuing to the flare.

### Fixed
- `ADD` with a pasted Copy FRD position now redirects to the working form — `@{FRD} {altitude}` — instead of a generic bearing or runway error.
- `ADD` signature help lists every position variant — at fix/FRD, parking, on runway, on final, departure with route — not just bearing and STAR arrival.
- Pattern-entry aircraft no longer overshoot the turn to final onto a parallel runway — pattern width now scales with the aircraft's turn radius.
- Jets and turboprops fly the traffic pattern 500 ft above an airport's published pattern altitude (1,500 ft AGL by default); helicopters keep their 500 ft pattern.
- Pattern descents aim at the glide-path intercept for the turn to final, so aircraft touch down at the aiming point, and an extended downwind holds altitude instead of sinking toward the nominal base turn.

## v0.12.23-beta [2026/08/31]

### Highlights
- An aircraft cleared for takeoff no longer taxis through traffic holding in position on the runway — it stops behind and departs once clear, and `CTO` warns about the conflict up front.
- Chained commands are hardened: a failure mid-line discards the rest with a warning, holds warn that trailing commands wait, and sim-control commands are rejected in chains — with a new plain-language chaining walkthrough in the user guide.
- The `ADD` command's `@` position autocompletes the primary airport's parking, helipad, and spot names.
- Live traffic (internal testing): shadows show their real-world controllers — ownership, handoffs, scratchpads, leader lines, beacon codes — and live sessions gain traffic filters. (#408 window-restore fix also ships.)

### Added
- Live traffic (internal testing): shadows show their real-world controllers — feed ownership, pending handoffs, scratchpads, leader lines, assigned beacon codes and point-outs; TRACK/ASSUME take over silently.
- Live traffic (internal testing): traffic filters in Start Live Session and the session flyout — VFR/IFR, flight-plan airports (dep/dest), or a radius around any airport/fix/FRD.
- Chaining commands behind `HOLDP`, a VFR hold, or `FOLLOW` warns up front that the trailing commands wait for the hold to end; conditional tails still fire during it.
- The user guide gains a plain-language command-chaining walkthrough: when the next step starts, what happens on failure, what can't be chained.
- The ADD command's `@` position now autocompletes the primary airport's parking, helipad, and spot names instead of navdata fixes.
- `CTO` with traffic holding in position on the runway draws an amber same-runway-separation warning, alongside the existing occupied-runway advisories.

### Fixed
- An aircraft cleared for takeoff no longer taxis through traffic holding in position on the runway — it stops behind and departs once the runway is clear.
- Live traffic (internal testing): enroute IFR plans are no longer labeled VFR, TAIS-only departures get the right origin airport, and no-plan discrete-code targets lean VFR.
- Live traffic (internal testing): shadow aircraft no longer churn in and out or show `LIVE CST` on healthy tracks — coast and removal follow the feed's own coast and drop signals.
- Live traffic: landed arrivals disappear promptly instead of dead-reckoning down the runway, and taxiing aircraft no longer flick airborne during brief surface-update lapses.
- Live traffic: surface (ASDE-X) reports are no longer half-discarded at ingest, and dead-reckoned climbs and descents level off at the feed's assigned altitude.
- A chained command failing mid-line discards the rest of the line with a warning naming the dropped commands, instead of running them anyway.
- An altitude issued on the ground no longer stalls the rest of a chain — the climb stays assigned for after departure.
- Sim-control commands (`PAUSE`, `SPAWN`, `SIMRATE`, ...) in a chain are rejected with a clear error instead of silently doing nothing.
- `CASUP` (conflict-alert pair suppression) works when typed live, not just in replays.
- `HOLDP` documentation shows the argument order the parser accepts (`fix inbound leg turn`).
- The in-app command cheatsheet no longer claims bare `SQ` squawks a random code — it returns the aircraft to its assigned code.
- A window that opens offset from where it was saved (reported as the edge-snapped main window drifting off the left screen edge on the day's first launch) snaps back to its saved spot right after opening, and the client log now records every window restore, save, and early move for diagnosis. (#408)

## v0.12.22-beta [2026/08/30]

### Highlights
- Simulated arrivals go around on short final when another aircraft is on their runway — new session setting, on by default.
- `HOLD` stops a taxiing aircraft, and commands sequenced after `PUSH` or a hold-short taxi now execute. (#407)
- Free-form datablock deconfliction (DCNF F) settles dense clusters of parked aircraft into a stable, readable layout. (#406)
- In development: live real-world traffic (FAA SWIM) and live sessions — internal testing only, not yet enabled on the public server.

### Added
- Simulated arrivals go around on short final ("going around, traffic on the runway") when another aircraft is on their runway, honoring the 7110.65 3-10-3 landmark exceptions behind a landed or departing aircraft. New session setting **Auto go-around on occupied runway**, on by default.
- `LUAW` on a runway that already has an aircraft holding in position draws an RPO reminder (7110.65 3-9-4.h: simultaneous line up and wait needs the local assist/monitor staffed).
- **Work in progress — internal testing only; not yet enabled on the public server.** Session flyout gains a **Live Traffic (SWIM)** toggle (shown only on servers that enable it) with a server-side altitude ceiling; `WARP` above 1× is refused while it is on.

  With it on, real aircraft inside the room's airspace (the tower's or TRACON's airports and Class B/C, or the center's boundary) appear as read-only shadow targets that follow the feed, coast when it drops out, and disappear when they leave; `DEL` hides one.

  Shadows draw with a dashed position symbol (an outline silhouette on the Ground View) and fade while coasting; their right-click menus offer **Assume control** / **Assume and track** (`ASSUME`) to take one over as a simulated aircraft, plus the usual track, coordination and display items — everything else is refused until assumed.

  The status bar shows the feed's health (`LIVE · 42 tracks · 3 s`) while the toggle is on; right-click it to show, hide, or show only live traffic in the Aircraft List.

  The sim-rate picker locks at 1× while live traffic is on. Recordings and bug bundles replay live traffic exactly as it was seen, and rewinding keeps the shadows in step. Servers that enable it feed the shadows from the FAA SWIM data service — terminal, en-route and surface surveillance nationwide, with flight-plan details filled in — and keep a rolling window of the raw feed for replaying reported problems; the self-hosting guide covers the subscription and settings.

  Aircraft on the FAA's LADD privacy list are filtered out before anything sees them, and a server refuses to run the feed at all without a current list. Bug bundles record the feed's health over the session and, for every shadow sample, which facility produced it and when, so a report can be traced back to the raw feed. Center rooms scope live traffic by the FAA's published ARTCC boundaries, and exported bundles pseudonymise any aircraft that is on the LADD list at export time.
- **Work in progress — internal testing only; not yet enabled on the public server.** **Scenario > Start Live Session...** opens a room on real traffic with no authored scenario: pick the facility and position to work, the airport the Ground View shows (a tower offers itself, a TRACON its towers, a center every tower — your last choice is remembered) and an optional ceiling; the room opens at that position with live traffic on, the clock running and the current live weather loaded.

  A live session shows a `LIVE` / `PAUSED` / `PLAYBACK` badge by the timeline (`LIVE · feed lost` when the server loses the feed) and a **Go Live** button that drops back into real time from a pause or a rewind; reaching the end of a rewound tape runs on into live traffic instead of pausing.

  Pausing a live session works like a DVR on servers that keep a feed log: resume continues from the moment you paused, behind real time (`LIVE −02:00`); click the badge to scrub anywhere in the server's feed log (up to about a day back) or **Go Live** to rejoin now, and **Start Live Session...** can open a session at a past UTC time.
- Airport sidecars can override the default runway exit direction per runway end (`exitDirections`); KMIA 26R arrivals now vacate left per facility request.

### Fixed
- Command-bar autocomplete highlights the top match as you type; Enter (with auto-expand on) inserts it — `EXT DOWN` sends `EXT DOWNWIND` without Tab.
- Free-form datablock deconfliction (DCNF F) settles a dense cluster of parked aircraft into a stable, readable layout — extending leaders outward when the normal span can't fit every block — instead of piling the datablocks into an overlapping stack that reshuffles endlessly. Snap mode (DCNF S) gains the same extended leaders for clusters its normal rings can't separate. (#406)
- `HOLD` actually stops a taxiing aircraft — it brakes to a halt, and while still rolling it keeps its place in ground conflict resolution. (#407)
- Squawk commands ahead of `PUSH` (`SQ; SQNORM; PUSH; ...`) no longer get the whole compound rejected as "parked with engines off". (#407)
- Commands sequenced after `PUSH` or a taxi ending at a hold-short now execute (`PUSH; SQ; SQNORM; TAXI B5 HS B`) instead of stranding. (#407)
- Quitting YAAT no longer hangs when the global keyboard hook fails to stop.
- CRC ASDE-X Safety Logic no longer flags a back-taxiing aircraft as a runway incursion, and measures an arrival's height from its runway rather than the field elevation.
- A helicopter air-taxiing over, hovering on, or settling onto a runway counts as runway traffic for the occupied-runway warnings, ground yielding, and the auto go-around.
- Generated overflights that fly out of the scenario now appear in the session report's Aircraft tab as "Transited" instead of vanishing without a row.

### Changed
- Loading a recording or bug bundle for replay is faster.
- Procedure lookups (SIDs, STARs, approaches) read only the airport's CIFP records instead of scanning the whole file, so scenario loads and approach resolution are faster.

## v0.12.21-beta [2026/08/26]

### Highlights
- Ground View controls bar sits above the map instead of overlapping the weather readout. (#403)
- Free-form datablock deconfliction (DCNF F) hops blocks over/under a passing aircraft and settles them back beside their own aircraft instead of dragging them away. (#402)
- `ERB`/`ELB` without a distance no longer refuses a light aircraft at 2500 ft a few miles out as "too high for base"; steep-but-flyable entries get a warning instead. (#401)
- `TAXI … <ramp lane> @<stand>` crosses the apron to the stand's lane when the cleared lane doesn't reach it (OAK `TAXI V T TE @22`), and Ground View draws the crossing. (#400)

### Fixed
- Ground View controls bar sits above the map and scrolls sideways when the window is narrow, no longer overlapping the weather readout; the pop-out window has a minimum size. (#403)
- Free-form datablock deconfliction (DCNF F) no longer drags a datablock away when a departure rolls past another aircraft; blocks hop over/under and settle back beside their aircraft. (#402)
- Ground View: dragging a datablock that deconfliction had repositioned starts from where the block is drawn instead of jumping to the default slot.
- `ERB`/`ELB` without a distance no longer refuses a light aircraft at 2500 ft a few miles out as "too high for base" — the budget uses the aircraft's own (or assigned) base speed and only the altitude above the glideslope at the base-to-final turn.
- A base entry that is steep but flyable is accepted with a "high for base — may need S-turns or a go-around" warning instead of refused.
- Aircraft entering base from present position fly one continuous descent to the final turn instead of diving and levelling off.
- `TAXI … <ramp lane> @<stand>` whose lane never reaches the stand's sibling lane (OAK `TAXI V T TE @22`) now crosses the apron to it instead of dropping the lane. (#400)
- Ground View draws that apron crossing on the taxi-route overlay.
- Rewinding a recording mid-taxi to a stand keeps the aircraft parking on arrival.

### Changed
- Ramp-lane apron crossings apply to any ramp taxilane (multi-letter like OAK TE/TC, or lettered-numbered like SFO M4), not only numbered ones.

## v0.12.20-beta [2026/08/25]

### Highlights
- Arrivals on a long final no longer hold 1.6·Vref (a 747 at 251 kt, a 737 at 230) from 14 nm all the way to 6 nm: uncontrolled pilots now fly a clean speed of about Vref+70 (capped 240 kt heavies / 220 narrowbodies / 210 regional jets), configure to roughly Vref+45 by about 9 nm (varies per aircraft), then 1.3·Vref by 5 nm and Vref by 2–5 nm as before.

### Fixed
- Arrivals spawned on a long final (`OnFinal` beyond 10 nm, e.g. every arrival in S2-SFO-3 | High Intensity) spawned at 1.6·Vref — 251 kt for a B744, above the 250-kt limit below 10,000 ft — and held that speed until ~6.5 nm before slowing.

  Speeds are now additive on Vref like airline flap schedules: clean ≈ Vref+70 capped by weight class (240/220/210), an approach-flap stage ≈ Vref+45 settled by a per-aircraft 9 ± 1.5 nm gate (8 ± 1 for turboprops; pistons have no intermediate stage), then the existing 1.3·Vref-by-5-nm and Vref-by-2–5-nm stages. Spawns at 4–6 nm start at 1.3·Vref and inside 4 nm at Vref+8 instead of exactly Vref. Generator in-trail spacing uses the same schedule as its speed ceiling.

## v0.12.19-beta [2026/08/25]

### Highlights
- `HS $<spot>` for a spot whose name matches a runway number (e.g. spot "9" at an airport with runway 9/27) no longer stops the aircraft at that runway's crossing or reads back a phantom "hold short of runway 9". (#398)

### Fixed
- A `HS $<spot>` clause whose spot name matches a runway number (e.g. a spot named "9" at an airport with runway 9/27) no longer plants a phantom hold-short on that runway's crossing — the crossing stays a normal runway crossing (auto-crossable), and only the spot itself is held short of. (#398)

## v0.12.18-beta [2026/08/24]

### Highlights
- Taxiing onto a parallel ramp taxilane the ground map doesn't connect (SFO Terminal 1 M3/M4/M5) now cuts across the apron and continues as cleared instead of dropping the taxiway with an "unable via" warning. (#396)

### Fixed
- A taxi onto a parallel ramp taxilane the ground map does not connect to the aircraft's lane (SFO `TAXI M4 …` / `TAXI M5 …` from a Terminal 1 gate, or while already rolling on M3) has the pilot cut across the apron onto that lane and continue as cleared, instead of dropping it with an "unable via M4" warning. The Ground View route overlay follows the crossing. (#396)

## v0.12.17-beta [2026/08/23]

### Highlights
- Pilots read back taxi clearances to a gate, parking position, or spot ("taxi via alpha, bravo to parking bravo one two"), and voice input accepts "taxi to parking/gate/spot …" with cross and hold-short clauses.
- `HS $17` holds short of a taxi spot: autocomplete offers the airport's spots, the pilot reads back "hold short of spot one seven", and voice input accepts it. (#394)
- Ground view datablocks show the beacon-code mismatch line (`1200 0301`) just like the radar datablock. (#397)
- Scenario departure presets from gates and runway bars taxi as intended: a route-less `TAXI 1L` holds short at the bar, and gate routes that previously stayed parked now taxi. (#393, #396)

### Added
- Ground view datablocks show a beacon-code mismatch line (`1200 0301` — reported code solid, assigned code pulsing) just like the radar datablock, so a departure still squawking the wrong code is visible on the surface display before it reaches the scope. (#397)
- Pilots read back a route-less taxi clearance (`TAXI 1L`, `TAXIAUTO 1L`) as "taxi to runway one left", and speech input accepts "taxi to runway two eight right".
- Pilots read back taxi clearances to a parking position or spot — "taxi via alpha, bravo to parking bravo one two" — ahead of any cross or hold-short clause, with word-like names spoken as words (`CARGO1` → "cargo one").
- Speech input accepts "taxi to parking/gate/spot …" before or after the route, with cross and hold-short clauses, and validates the name against the loaded airport's parking and spot names.
- `HS` autocomplete offers the airport's taxi spots (`$17`); pilots read back "hold short of spot one seven" and voice input accepts it, rejecting spot names the airport doesn't have.

### Changed
- Everything after `HS` in a taxi clearance is a hold-short target: a spot or parking destination goes before `HS` (`TAXI K $8 HS $8`), and `HS @A12` is rejected.
- Pilot taxi readbacks pause before the restrictions — "taxi via bravo, charlie, hold short of runway two eight right".

### Fixed
- Taxi clearances no longer detour back to a hold-short taxiway the cleared route already crosses (SFO `TAXI T7A A A1 1R HS H` now stays on A to A1).
- **Edit lines** on a half-strip (Strips tab or the vStrips web app) keeps each line separate instead of collapsing them into one, and no longer writes the strip id or a duplicate callsign into aircraft-scoped half-strips.
- Taxi clearances to a gate or spot now echo the pathfinder's warnings (unapplied hold-shorts, taxiways not in the route, connector notices) like runway clearances.
- Scenario departures spawned at their runway bar with a route-less `TAXI 1L` preset hold short of 1L (and line up on `POS`) instead of taxiing the runway's length to the reciprocal end.
- A route-less `TAXI <rwy>` is honoured only when the aircraft is already at that runway; anywhere else it is refused with a pointer at `TAXI <route> <rwy>` or `TAXIAUTO <rwy>`.
- Strip presets (`STRIP`, `SCAN`, `HSM`, separators, blanks, …) fire while an aircraft is parked, taxiing, or holding short instead of being refused by the ground phase gate.
- `TAXI A RWY 28R @B12` is rejected as contradictory instead of assigning a takeoff runway to a ramp-bound aircraft.
- Scenario departures at a gate whose lead-out reaches the first cleared taxiway more than three graph hops away (SFO B4 → `TAXI M3 …`) now taxi instead of staying parked.
- A TAXI from a gate whose first taxiway is a neighbouring ramp lane the ground map cannot reach (SFO B20S → `TAXI M4 M1 …`) taxis via the rest of the route and warns `unable via M4 — no ramp connection from the gate; taxiing via M3`.
- A scripted preset that fails when it fires shows `[Preset] could not apply: …` in the terminal, and a scripted taxi echoes its route warnings.
- In solo training the pilot reads back a taxi route as actually taxied when a cleared taxiway was dropped ("unable mike four, taxi via mike one…").
- `TAXI … HS $17` holds the aircraft with its nose at taxi spot 17 and continues on `RES` or `CROSS`, instead of taxiing straight to the runway.

## v0.12.16-beta [2026/08/22]

### Highlights
- Clicking any YAAT window brings all YAAT windows to the front together, like CRC (toggleable in Settings, on by default).

### Added
- Clicking any YAAT window brings all YAAT windows to the front, like CRC — toggleable under Settings → General → Windows (on by default).

## v0.12.15-beta [2026/08/21]

### Highlights
- The full STARS F13 departure-release grammar works from the CRC keyboard — acknowledge, tower hold, send, recall, reorder, modify, and delete.
- STARS handoff and pointout entries reach parity: redirect a received handoff, recall or accept with `HND OFF`, convert a pointout to a handoff with `**`, and force quicklook.
- STARS consolidation (`F7 C`), global leader direction (`F7 L##`), voice-type (`F9`), and temporary-altitude clear entries now work from the CRC keyboard.
- CRC's TAB list shows proposed departures and the VFR list shows pre-target VFR plans; flight-plan entries validate like the live network.

### Fixed
- Clearing a STARS temporary altitude (`F7 M` with `Δ000`, or a bare/`0` `TA`) blanks the data block's altitude line instead of leaving `A000` forever.
- STARS pilot-reported altitude (`F7 Y`) shows the entered value in the data block instead of `000*`.
- Inhibiting conflict alerts on a STARS track (`CA` + slew, or `CA K <FLID>`) removes the active CA from CRC scopes instead of leaving the other aircraft's data block flashing.
- STARS consolidation from the CRC keyboard works: `F7 C(RECEIVING)(SENDING)` (basic), with `+` (full), and bare `F7 C` (release) — these entries previously did nothing, silently.
- The STARS global leader-direction entry (`F7 L##` + slew) sets the track's leader line for all positions, honoring CRC's Invert Numeric Keypad setting.
- Unrecognized STARS `F7` sub-function entries show FORMAT instead of silently appearing to succeed.
- STARS keyboard commands accept a tabular-list line number as the FLID (`TERM CNTL`, `HND OFF`, `CA K`, `F7 M`/`Y`), per the STARS FLID definition.
- A STARS controller receiving a handoff can redirect it to another controller by entering the new handoff ID and slewing the track (implied or via `HND OFF`), instead of being rejected with ILL TRK.
- `HND OFF` + slew recalls an outgoing handoff (or accepts an inbound one) instead of returning INVALID ENTRY.
- TCP shorthand (single letter or subset digit) works on the `HND OFF` and pointout entry paths, matching the implied path.
- A bare `C` + slew hands off to the host ARTCC when exactly one center position is open.
- The STARS `**` family works: bare `**` converts an incoming pointout to an accepted handoff, and `**` / `**(TCP)` / `**ALL` (slew or keyboard) force quicklook — the forced TCP clears it by slewing the track. These entries previously misrouted into a pointout to `*` or a scratchpad write. RPOs get the same actions as `POHO`, `FQL`, and `FQLCLR`.
- The full STARS `F13` coordination grammar works from CRC: receiver acknowledge (typed, bare `F13` single-pending, `A*`/`M*` auto-ack) and the tower hold `/`, send-held, recall, reorder `##`, modify-text, and delete forms — re-entering an existing release now deletes it instead of appending a duplicate. RPOs get `RDDEL`, `RDPOS`, `RDTXT`, and explicit `RDAUTO <list> ON|OFF`.
- A rejected (`UN`'d) pointout clears when the sender slews the track, instead of flashing UN forever.
- Only the pointout's recipient can reject it with `UN` + slew; third-party positions get ILL TRK.
- Pointouts to simulated (unattended) positions auto-acknowledge after the auto-accept delay, matching handoff behavior — they no longer flash at the sender indefinitely in solo training.
- The STARS voice-type entry (`F9` + `V`/`R`/`T` + slew) sets the track's voice type instead of returning FORMAT.
- Slewing an owned STARS track that squawks a different discrete code than assigned accepts the observed code as the assigned one, clearing the mismatch indication.
- Slewing an owned STARS track with a flashing duplicate-beacon indication inhibits the flash (`DBINH` for RPOs).
- An aircraft squawking standby shows a primary-only STARS track (no beacon readout, RDR altitude field) instead of keeping its full code and Mode-C altitude.
- STARS data blocks no longer force the requested-altitude `R###` timeshare on every IFR track; CRC's own area configuration decides, as on the live network.
- Deactivating or closing a secondary STARS display drops the tracks that position owns (unless another controller works the same position in an active display).
- The implied STARS aircraft-type amend works: `F16*` (asterisk-padded) or a bare known 4-character type + slew modifies the flight plan's type instead of misrouting into a pointout or scratchpad write.
- CRC's TAB list shows proposed departures and the VFR list shows pre-target VFR plans: a flight plan is now Proposed until the aircraft first becomes airborne, then Active (landed arrivals stay Active).
- The STARS VFR-plan entry (`F9`, and the terminal `VP`/`FP` commands) amends an existing flight plan in place instead of rejecting with DUP NEW ID; `DA` stays create-only.
- The explicit `F6`/`F9` + scope-click forms spawn the unsupported track at the click location instead of at 0°N 0°E.
- DA's `.P` flight-rules indicator files VFR-on-top (OTP, an IFR plan) instead of flattening to plain VFR.
- STARS flight-plan entries reject what the live network rejects with FORMAT: AIDs shorter than 3 characters (no more 1-character ghost tracks), non-octal beacon codes, unrecognized DA fields, and malformed or trailing VFR-plan altitude tokens.
- `INIT CNTL` honors the typed FLID (mismatched FLID + slew rejects with ILL TRK), requires a flight plan (NO FLIGHT), and rejects an already-owned track with the STARS vocabulary DUP TRK.

## v0.12.14-beta [2026/08/20]

### Highlights
- The Flight Plan Editor gains an ICAO EQ field for field-10a equipment codes; satcom-equipped aircraft light the SATCOMM `*` on ERAM data blocks.
- ERAM round-up: the on-frequency indicator (VCI), fourth-line heading/speed/free-text entry, live route lines and CRR groups, and middle-click actions now work.
- vStrips and vTDLS tab, window, and browser titles show a pending-count prefix (e.g. `(3) OAK - vStrips`).
- ASDE-X safety alerts display in CRC and play their aural phrases.

### Added
- vStrips and vTDLS tab, window, and browser-page titles show the facility and a pending-count prefix, e.g. `(3) OAK - vStrips`.
- Server log files survive restarts and redeploys as rotated generations; `tools/fetch-server-logs.ps1 -Files` downloads them.
- The Flight Plan Editor has an ICAO EQ field for field-10a equipment codes; satcom codes (J5–J7, M1–M3) light ERAM's SATCOMM `*`.

### Fixed
- Splitting a strips window (or opening a duplicate facility tab) mid-session shows all existing strips, not just the most recently changed ones.
- `MLT`/`MRT` to a departure that finished its climb-out enters the pattern instead of rewinding the aircraft into its already-completed runway crossing.
- The Flight Plan Editor reflects incoming flight-plan amendments while open, refreshing untouched fields and preserving in-progress edits.
- vStrips shows an arrival printer only at facilities whose vNAS config enables arrival strips; shared-printer facilities get one unified carousel.
- Requesting a strip for an inbound aircraft prints an arrival-format strip (ETA fields) instead of a departure copy.
- Middle-clicking an ERAM target completes the pending command on that aircraft, and middle-clicking a limited data block expands it.
- The ERAM on-frequency indicator (VCI) works — toggled per sector by clicking its spot or with `//`, and rendered on the data block.
- ERAM fourth-line heading/speed/free-text entry works from the click menus and typed `QS` forms (`H270`, `20L`/`20R`, `PH`, `/S250`, `250+`).
- ERAM route lines (`RD`/`QU`) and CRR groups (`LF`) draw, update, and expire live instead of only showing what existed at sign-on.
- ASDE-X safety alerts display in CRC and play their aural phrases.
- CRC's Invert Numeric Keypad (ERAM) setting is honored for data-block positioning and leader-direction digits.
- ERAM display edits (dwell lock, leader position, interim altitudes, pointouts, data-block expand) appear immediately while the sim is paused.
- Setting an aircraft's voice type from CRC applies instead of being ignored.
- Hold annotations support the full 8-direction compass rose, so displayed hold directions match what was entered.
- `AM <FLID> RTE ...[` / `...]` departure and destination swaps work when typed in CRC's ERAM.
- ERAM data blocks show the recently-lost-Mode-C `X`/`XXX` forms when an aircraft squawks standby after reporting Mode C.
- The ERAM Field-E accepted indicator (`O`/`K` + sector) shows on the transferring sector's display after a handoff accept or forced take.
- Beacon codes assigned via ERAM `QB`, `AM BCN`, or a `VP` filing auto-list in the assigning sector's CODE view.

## v0.12.13-beta [2026/08/19]

### Highlights
- Scenario ATC positions from neighboring ARTCCs now show in the controllers list, own their aircraft at spawn, and hand off to the student automatically.
- Long sessions no longer stutter when a cached airport layout expires — layouts refresh in the background and scenario load pre-warms every referenced airport.
- `DEST`/`APT` works behind conditions and in scenario preset commands.
- ERAM data blocks respect each controller's leader-length setting instead of forcing length 3 on handoff.

### Fixed
- Scenario ATC positions from a neighboring ARTCC now appear in the controllers list, own their aircraft at spawn, and auto-handoff to the student.
- Scenario load warns in the terminal when an ATC position can't be resolved instead of dropping it silently.
- ERAM data blocks use each controller's own leader-length setting when no per-track override is set, instead of forcing length 3 on handoff.
- `DEST`/`APT` works behind conditions and in scenario preset commands (e.g. `AT 5000 DEST KDEN`) instead of failing when the trigger fires.
- Airports with no published vNAS ground map are remembered instead of being re-requested from the network every half hour of a session.
- Airport ground layouts refresh in the background and scenario load pre-warms every referenced airport, so long sessions no longer stutter when a cached layout expires mid-flight.
- Procedure lookups at airports with no published SIDs, STARs, or approaches no longer scan every cached prior-cycle CIFP file (a mid-session pause at fields like HDN).

## v0.12.12-beta [2026/08/18]

### Fixed
- `MLT`/`MRT` given to a departure still on the ground only records the pattern side — the aircraft no longer accelerates down the runway without rotating.
- `CTO`/`LUAW` issued while the aircraft is crossing a runway en route to its departure runway is accepted as a rolling clearance.

## v0.12.11-beta [2026/08/17]

### Fixed
- Applying a window profile brings every saved window to the front, un-minimizing as needed, and returns focus to the main window. (#365)
- Window profiles capture each window's minimized, maximized, and always-on-top state and restore it on apply. (#365)
- Favorites panel stays on the selected category tab after adding, editing, or deleting a favorite or changing the column count. (#364)

## v0.12.10-beta [2026/08/17]

### Fixed
- An ASDE-X "Edit DB Fields" change (callsign, beacon, category, aircraft type, or fix override) on a stationary aircraft now reaches already-connected CRC clients immediately instead of waiting for the aircraft to move. (#362)
- Setting a PDC clearance or hold annotation, or dumping an aircraft from TDLS, now reaches already-connected CRC clients immediately — previously the change stayed invisible to peers until an unrelated flight-plan field was amended. (#363)

## v0.12.9-beta [2026/08/16]

### Highlights
- Located hold-short syntax `HS C@J` — hold short of a taxiway or runway at a specific crossing, supported in typed commands, pilot speech, and the Ground View "Hold short of..." menu (#358)
- Command-bar autocomplete now offers the airport's taxiway names for taxi routes, hold-short targets, and exits
- Windows stay where you put them — edge-snapped windows no longer shift on profile load, minimized tool windows restore when re-opened, and off-screen positions are rescued with DPI awareness (#359–#361)
- `CONS` of a non-leaf TCP with automatic consolidation disabled now redirects unattended subsectors' handoffs to the receiver (#357)

### Added
- Located hold-short syntax `HS C@J` — holds short of C at its crossing with J, not the first C the route meets, and taxis the aircraft along J to it. (#358)
- Runway targets take the same form: `HS 28R@J` arms the 28R holding-position bar on J; accepted in `TAXI … HS`, standalone `HS`, `RES … HS`, and `CROSS … HS`. (#358)
- Pilot speech reads back and recognizes the located form ("hold short of charlie at juliet"). (#358)
- The Ground View "Hold short of..." menu lists one entry per crossing when the route meets a target on more than one taxiway ("Taxiway X at A" → `HS X@A`), and the hover preview stops at that crossing. (#358)
- The TAXI echo warns when a located hold-short binds nothing (wrong location taxiway) and when a bare taxiway hold-short binds right at the start of the route, suggesting the `@` form. (#358)

### Fixed
- `CONS` of a non-leaf TCP on a facility with automatic consolidation disabled now redirects its unattended subsectors' handoffs to the receiver and suppresses server auto-accept there. (#357)
- Favorites Panel: the "Cols" spinner no longer clips its down arrow outside the control's border and now actually shows the column count, and it keeps the same 8px gap from the Blank button as the rest of the header; the W/H boxes in the add/edit favorite flyouts are likewise wide enough to show 3-digit values. (#359)
- A minimized Flight Plan Editor, Favorites Panel, or other reusable tool window now restores and comes to the front when re-opened. (#360)
- Windows placed at a screen edge no longer shift inward and overlap their neighbors when a window profile loads or the app restores them at startup. (#361)
- Saving a profile or quitting while a window is minimized no longer records a far-off-screen position; already-poisoned entries snap back on-screen.
- Window restore and off-screen rescue account for monitor DPI scaling.
- A taxiway hold-short target in a taxi readback is no longer spoken as a runway ("hold short of charlie", not "hold short of runway charlie").
- Standalone `HS` commands now produce a pilot readback (they were silent).
- A TAXI command's canonical and prose descriptions carry the full clearance — destination runway, crossings, hold-shorts, `NODEL` — instead of only the path and parking.
- Command-bar autocomplete offers the loaded airport's taxiway names for taxiway arguments (`HS` targets, `TAXI` routes, exits) — they were runway-only — and an `HS`/`CROSS` modifier slot suggests its own argument type.
- `CROSS <taxiway>` reads back as "continue taxiing" — the release for a taxiway hold-short — instead of the uncodified "cross runway bravo".
- Spoken/terminal phonetic spelling for J follows the ICAO/AIM "juliett"; speech recognition still accepts the common "juliet".

## v0.12.8-beta [2026/08/15]

### Highlights
- **File > Exit** now shows the confirm-exit dialog and shuts down cleanly instead of force-quitting — no more permanently wedged process after the windows close (#347)
- Quitting can no longer hang forever — a stuck shutdown logs the wedge and exits after 10 seconds (#347)
- Approving a pilot's "request closed traffic" with left/right closed traffic (`MLT`/`MRT`) now satisfies the request — no more repeated calls every two minutes (#355)
- A spoken runway crossing with a conversational "for" (e.g. "cross runway for two eight right") now maps directly to `CROSS 28R` instead of falling back to the slower LLM recovery

### Fixed
- Approving a solo-training pilot's "request closed traffic" with **left/right closed traffic approved** (`MLT`/`MRT`) now satisfies the request — the pilot no longer re-announces "request closed traffic" every two minutes after it was already granted. (#355)
- A spoken runway crossing with a conversational "for" before the runway (e.g. "cross runway for two eight right") now maps directly to `CROSS 28R` instead of falling back to the slower LLM recovery — the filler word was being mistaken for the runway and poisoning the retry that had already resolved it correctly.
- **File > Exit** now behaves like closing the main window: it shows the confirm-exit dialog when a scenario session is active and, once confirmed, runs the full shutdown teardown. It used to force-quit past both — skipping the dialog and the teardown — which could leave the process permanently wedged after the windows closed, with the "YAAT is not responding" warning as the only sign of life. (#347)
- Quitting can no longer hang forever: if process teardown doesn't finish within 10 seconds of the windows closing, YAAT logs the wedge and exits. (#347)
- Windows/OS shutdown is no longer blocked by (or bypasses) the confirm-exit dialog — an OS- or application-initiated close proceeds straight to teardown. (#347)

### Added
- A hard UI freeze on Windows now also writes a small minidump (`yaat-freeze-<timestamp>.dmp`, next to `yaat-client.log`, newest 3 kept) capturing every thread's native call stack — the freeze warning lists it to attach to a bug report. The quit path also logs each shutdown stage so freeze reports show exactly how far it got. (#347)
## v0.12.7-beta [2026/08/13]

### Highlights
- Named favorite command sets — Global, per-airport, per-scenario, and custom sets (e.g. "S1 Training") with a full editor, import/export, and window-profile integration (#354)
- A taxi route never travels along a runway the clearance didn't include — contradictory clearances resolve to a sane route with a warning
- `HS` for a runway the taxi route travels along now arms a hold-short at each boundary instead of being silently dropped
- A taxi clearance ending on a bare taxiway holds where the route meets it instead of guessing a direction down it

### Changed
- A `TAXI` clearance ending on a taxiway with no destination or turn hint (e.g. `TAXI C D` after landing) now taxis to where the route meets that final taxiway and holds there, instead of committing the aircraft down the taxiway in a guessed direction (`TAXI C D` at OAK used to walk the full length of D to the 15/33 boundary). The response says where the aircraft will hold: `Taxi via E C [holding at the C/D intersection — route ends at D, no destination given]`.

### Fixed
- An explicit `HS` for a runway the taxi route also travels **along** (e.g. `TAXI F 33 D C B RWY 28R HS 33`) is no longer silently dropped — the aircraft now holds short at each 15/33 boundary until cleared across/onto it, instead of rolling onto the runway unimpeded, and the response echoes each armed hold-short with its location (`… HS 33 at C, HS 33 at F RWY 28R`).
- A taxi route never travels **along** a runway the clearance didn't put in the path. `TAXI C D @GA1` at OAK (GA1 is a right turn east on C; D leads away northwest) used to satisfy the contradiction by taxiing the full length of C, entering 10L at C1, and back-taxiing the entire runway — it now resolves to the sane `E C @GA1` route and warns `[unable via D — no route via D reaches @GA1; D omitted]`. Genuine runway *crossings* are unaffected.
- A `CROSS` runway in a taxi clearance that matches no crossing on the resolved route, or an `HS` target the route never meets, now adds a warning to the response instead of being silently inert.

### Added
- Favorite commands live in sets on one level — **Global**, per-airport, per-scenario, and named sets (e.g. "S1 Training") loaded/unloaded via the **Sets** button. (#354)
- A favorite can belong to several sets at once — the same favorite everywhere, one edit updates every appearance; the add/edit dialogs pick its sets with checkboxes.
- The **Favorites Editor** (Sets → Manage sets…) manages every set plus a "Not in any set" view — add, move, remove, reorder, rename, delete. (#354)
- Window profiles remember which favorite sets are loaded. (#354)
- **Export** shares one set or the whole library as a zip of per-favorite JSON files; **Import** merges shared sets, libraries, or single favorites.
- Each favorite and set is its own JSON file named after its label in the YAAT data folder; existing favorites migrate automatically.

## v0.12.6-beta [2026/08/13]

### Highlights
- `FOLLOW` on traffic on final now sequences the follower through the pattern behind it, instead of turning it around onto a parallel offset track.
- `ERD`/`ELD` issued to an aircraft already alongside the downwind joins from present position instead of U-turning back to the entry point.
- The Aircraft List auto-scrolls to the selected aircraft.
- `LUAW` no longer warns about an arrival that went around — a go-around voids the landing clearance.

### Added
- The Aircraft List now auto-scrolls to the selected aircraft, so selecting one on the Ground or Radar view (or by typing its callsign) brings its row into view without manual scrolling. (#351)

### Fixed
- Authorizing `LUAW` no longer warns about an arrival that went around — a go-around voids the landing clearance until the aircraft is re-cleared. (#353)
- Telling an aircraft in the pattern to `FOLLOW` traffic on final no longer turns it around onto a parallel offset track — a follower that isn't already in the pattern now joins the lead's runway pattern (on that runway's established circuit side, crossing midfield at pattern altitude when arriving from the wrong side) and sequences behind via the normal downwind holds, instead of free-pursuing straight into trail.

  A follower already positioned out on the final-approach corridor still falls in trail directly. (#352)
- `ERD`/`ELD` issued to an aircraft already alongside the downwind (at or past the midfield entry point) now joins the downwind from present position instead of commanding a U-turn back to an entry lead-in behind it. Aircraft further out on the extended downwind still fly the normal 45°/extended entry. (#352)
- A same-runway `FOLLOW` issued during a wrong-side pattern entry (midfield crossing or teardrop re-entry) no longer discards the entry — the crossing continues and the downwind sequencing takes over once established. (#352)
- A follower joining traffic on final never captures the final through a closely-spaced parallel runway's approach course (e.g. cutting across OAK 28L's final to reach 28R).

## v0.12.5-beta [2026/08/12]

### Highlights
- Dragged datablock positions — and highlight, hide/show, and mini-datablock choices — now stick across tab switches and pop-outs.

### Fixed
- Ground and Radar views keep dragged datablock positions (and highlight, hide/show, and mini-datablock choices) across docked-tab switches and pop-outs, resetting only on scenario load. (#350)

## v0.12.4-beta [2026/08/12]

### Highlights
- Telling a held aircraft to follow another aircraft on the ground now releases the hold so it actually moves.

### Fixed
- Telling a held aircraft to follow another aircraft on the ground (`FOLLOWG` or the Follow… context menu) now releases the hold so it actually moves — previously the command was acknowledged but the aircraft stayed frozen at 0 kt until a `TAXI` or `RES`.

## v0.12.3-beta [2026/08/11]

### Highlights
- Quitting no longer hangs the app when the push-to-talk keyboard hook gets stuck shutting down.
- Closing a pop-out window by its title-bar X no longer risks a freeze.
- Server operators can force-close a stuck training room without restarting the server.

### Added
- Server operators can now force-close a stuck training room without restarting the server (`POST /admin/rooms/{roomId}/close`, or `deploy-to-droplet.ps1 -KillRoom <roomId>`) — for rooms held open by a crashed or stuck client that never disconnects. Everyone still connected is evicted with a "closed by the server administrator" notice.
- The "YAAT is not responding" warning now also writes every thread's activity to the log (Windows), so freeze reports pinpoint the cause.

### Fixed
- Quitting no longer hangs the app forever when the system-wide push-to-talk keyboard hook gets stuck shutting down.
- Closing a pop-out window by its title-bar X no longer risks a freeze from the same window being closed twice.

## v0.12.2-beta [2026/08/11]

### Highlights
- The terminal now warns (amber) when a landing-type clearance (`CLAND`, `COPT`, `TG`, `SG`, `LA`, `LAHSO`, `CLANDF`) is issued while another aircraft is holding in position or taxiing to line up on that runway — and when `LUAW` is authorized while such a clearance already stands (7110.65 3-9-4). A reminder, not enforcement; suppressed at ASDE-X safety-logic airports like SFO where CRC covers it.

### Added
- The terminal now warns (amber) when a landing-family clearance (`CLAND`/`COPT`/`TG`/`SG`/`LA`/`LAHSO`/`CLANDF`) is issued while another aircraft is holding in position or taxiing to line up on the same runway — and the reverse, when `LUAW` is authorized while an aircraft already holds one of those clearances for that runway (7110.65 3-9-4).

  The command still goes through; this is an RPO/mentor reminder, not enforcement. Suppressed at airports whose vNAS ARTCC config carries an ASDE-X safety-logic runway configuration (e.g. SFO), where CRC's Safety Logic covers the incursion.

## v0.12.1-beta [2026/08/10]

### Highlights
- `FOLLOWG` now works from parking, mid-taxi, and any holding state — a parked aircraft starts up and falls in behind the leader with no `TAXI` route needed, and the ground right-click menu offers **Follow...** on those aircraft too.

### Added
- `FOLLOWG` now works on a parked, actively-taxiing, or any holding aircraft (in position, after pushback, after a runway exit) — previously only holding-in-position accepted it. A parked aircraft starts up and falls in behind the leader — no `TAXI` route needed first — including as the payload of a deferred `BEHIND SWA123 FOLLOWG SWA123` clearance, and a taxiing aircraft drops its route and follows.

  The leader is validated when the command is issued: an unknown, airborne, or self target is rejected instead of leaving the aircraft stranded holding in place. The ground right-click menu now offers **Follow...** on all of those phases too (**Give way to...** only where a taxi route can exist).

## v0.12.0-beta [2026/08/10]

### Highlights
- Winds can now be variable and gusty — gusts make groundspeed readouts wobble, a ±Var arc makes the direction wander, and VRB produces light-and-variable wind roaming the whole circle.
- Wind and air density now shape takeoff rolls and landing rollouts — headwinds lift off earlier, tailwinds and high-elevation airports need more runway.
- Re-issued METARs observe the simulated wind like a real ASOS — 2-minute mean, VRB/gust groups, and PK WND remarks.
- Losing sight on a visual approach now has real consequences (go-around or level off and request vectors), and `CVA` enforces the 1000 ft / 3 SM weather minimums.

### Added
- Winds can now be variable and gusty instead of perfectly steady. A wind layer with gusts makes groundspeed readouts genuinely wobble (each aircraft decorrelated, so tight in-trail spacing degrades on gusty days like it should), a new ±Var (°) field makes the direction wander within that arc (visible crab hunting on final), and a VRB checkbox produces light-and-variable wind that roams the whole circle. Steady layers behave exactly as before.
- METAR `VRB` winds and the `dddVddd` variable-direction group (e.g. `21015KT 180V240`) are parsed everywhere METARs are read, shown in the radar/ground wind readouts, and — along with gusts — mined from live-weather stations into the simulated surface wind (VRB stations no longer dropped from the average).
- Re-issued METARs observe the simulated wind like a real ASOS: they report the 2-minute mean (successive reports differ slightly), code `VRB`/`dddVddd`/gust groups per the FMH-1 rules instead of stripping them, add a `PK WND` remark when the 10-minute peak exceeds 25 kt, and fire squall SPECIs. Wind-shift SPECIs now respect the 15-minute time bound, so a slow veer never triggers one.
- Pilots fly gusty-day approach speeds: Vref plus half the steady headwind plus the full gust increment (capped at 20 kt, Boeing/Airbus technique), with the gust part kept to touchdown — final-approach speeds and spacing behave accordingly.
- Wind and air density now shape takeoff rolls and landing rollouts: a 20 kt headwind lifts off about a quarter runway earlier and shortens the rollout, a tailwind lengthens both, and high-elevation airports need more runway. Surface-radar groundspeed at rotation reads correctly (previously ~headwind too high).

### Fixed
- Live weather no longer skews the simulated surface wind by one magnetic declination — METAR text winds are true north (only the spoken ATIS/ASOS form is magnetic) and are now converted when building the wind layer, like the winds-aloft layers always were.
- Typing the `GW` give-way shorthand (e.g. `GW 152SP TAXI C`) no longer corrupts the callsign in the sent command — the alias now resolves partial callsigns exactly like the spelled-out `GIVEWAY`/`BEHIND` forms.
- A pilot on a visual approach now genuinely loses sight of the field or the followed traffic when reported visibility collapses below the distance to it (fog, heavy haze) and reports it — while a lead merely opening the gap, or the field falling behind the nose, still never breaks an established contact. A follow in progress breaks off the same way.
- `RTIS` now finds traffic up to 110° off the nose — a shallow over-the-shoulder look, per the AIM's recommended scan for an alerted traffic search — instead of cutting off exactly at abeam, so a "traffic, four o'clock" call slightly behind the wing line can resolve.
- A pilot on a visual approach following traffic no longer falsely reports "lost sight of the traffic" when the lead merely opens the gap (pulls ahead beyond visual detection range). The per-tick maintained-contact check is now weather-only, matching the field-in-sight path.
- Release announcements post to Discord once instead of twice (server-affecting releases had announced both from the publish event and from an explicit dispatch since v0.11.6).
- A visual-approach follower is judged against one weather picture: the traffic-in-sight checks that run every second now use the nearest reporting station to the aircraft (like the follow logic already did) instead of the destination airport's METAR, ending the spurious "lost sight of the traffic" / "traffic in sight" flapping when the two disagreed in multi-airport scenarios.
- Losing sight on a visual approach now has real consequences (AIM §5-5-11.a.3 — the pilot must always have either the airport or the preceding traffic in sight). Losing the lead while still holding the field cancels the follow — without freezing the pattern leg — with "lost sight of the traffic, field in sight" and a radar-separation-required warning for the instructor; the visual itself continues.

  Losing the only reference ends the approach: on short final the pilot goes around, speaking the reason; farther out the pilot levels off, holds present heading, and asks for vectors. Either way the clearance is voided, so a passing weather flicker can no longer silently resume an approach the controller believes is dead — a fresh `CVA` is required.
- A follower that loses the field while still watching its traffic stays quietly on the visual (the field report was never required on a `FOLLOW` clearance) instead of transmitting "lost sight of the field".
- Issuing `CVA` no longer erases the field/traffic report it was predicated on, so the pilot stops re-reporting "field in sight" seconds after every visual approach clearance.
- A go-around on a visual approach — automatic or via `GA` — now voids the visual clearance, so the climb-out no longer silently re-reports the field against a dead approach.
- The legally-clearable 1000 ft / 3 SM visual approach is now flyable: surface visibility caps field acquisition as a slant-range envelope (more of the field is visible from above a haze layer, per 7110.65 §7-5-7's flight-vs-ground-visibility note) instead of a hard 2.6 nm ceiling that made the field unreportable before the aircraft was practically at the threshold. Point-traffic spotting keeps the strict surface figure.
- `CVA` enforces the 7110.65 §7-4-3.b weather minimums: rejected below a 1000 ft ceiling or 3 SM visibility (using the destination's METAR, or area weather from nearby stations when the field has none), and a wide-angle join is rejected when the ceiling would put its 2000 ft AGL downwind inside the deck ("vector for a closer join"). A scenario with no weather still allows the clearance, and `CVAF` bypasses the gates.

## v0.11.7-beta [2026/08/08]

### Highlights
- The METAR window lists stations alphabetically, and starring a station favorites it for the current scenario, pinning it to the top.
- "Use Live Weather" works again when any station reports variable (VRB) wind — one malformed station no longer wipes out the whole METAR feed.
- A queued conditional VFR hold (e.g. `AT 5000 HPPR`) is cancelled by a superseding vector or direct-to instead of re-entering the orbit once its trigger fires.
- The divider in a split Strips view is a wide grip bar that brightens on hover, clearly distinct from bay dividers.

### Added
- The METAR window lists stations alphabetically; a star next to each station favorites it for the current scenario, pinning favorites to the top.

### Fixed
- A queued conditional VFR hold (`HPPL`/`HPPR`/`HPP`/`HFIXL`/`HFIXR`/`HFIX`, e.g. `AT 5000 HPPR`) is now cancelled by a superseding vector or direct-to instead of re-entering the orbit once its trigger fires. Altitude and speed assignments still leave the queued hold in place.
- "Use Live Weather" no longer produces default weather (altimeter 29.92, calm wind, empty METAR tab) whenever any station in the ARTCC reports a variable wind direction (`VRB`) — the METAR feed now accepts `VRB` and keeps the remaining stations even if one station's data is malformed.
- If the METAR feed is unavailable when loading live weather, the terminal now shows a warning ("METARs unavailable — winds aloft only") instead of silently reporting success.
- The divider between the two panes of a split Strips view is a wide grip bar that brightens on hover, clearly distinct from bay dividers.

## v0.11.6-beta [2026/08/07]

### Highlights
- Approaches, SIDs, and STARs keep every published waypoint — fixes that exist only in the FAA CIFP (like CFMLD on the GSO ILS Y/Z 32) no longer silently drop.
- Scenario presets like `WAIT n SAY …` keep their message even when it contains "AND" or "THEN".
- "Report the field in sight" and "report traffic in sight" respond at realistic ranges — 10SM visibility means 10 or more, the field counts up to 120° off the nose, and called-out traffic is spotted at type-appropriate distances.

### Fixed
- Approaches, SIDs, and STARs no longer silently drop waypoints that exist in the FAA CIFP but are missing from vNAS navdata (computer navigation fixes like CFMLD on the GSO ILS Y/Z 32). The procedure's own CIFP coordinates are used, so the flown path, missed-approach point distance, and drawn route include every published fix.
- A scenario preset of the form `WAIT n SAY <message>` parses again when the message contains the words "AND" or "THEN" (e.g. ZTL's AIRBOSS briefings with "…AND THEN, TYPE F4…"). Previously the words were rewritten into command separators, corrupting the message or failing the whole preset with "empty command". The same protection applies after condition prefixes (`AT FIX SAY …`, `LV`, `ATFN`, `ONHO`/`ONH`/`ONHS`).
- A clear-day "10SM" METAR no longer caps visual acquisition at 8.7 nm — reported visibility of 10 miles or more means "10 or more", not a limit.
- Pilots can call the field in sight up to 120° off the nose — a field just past abeam on downwind no longer reads as "behind us".
- "Report traffic in sight" resolves at realistic alerted-search ranges — a called-out Cessna at 2.7 nm, a 737 at 10 nm, heavies at 12 nm.
- Exotic heavy types absent from FAA dimensions data (AN-22, B-52 class) use the heavy detection range, not the smaller 757 value.
- Traffic-in-sight checks use the weather where the aircraft is flying — overflights with no destination no longer see through local cloud decks.

## v0.11.5-beta [2026/08/07]

### Highlights
- "Cleared VOR runway N approach" now resolves the published VOR approach instead of being rejected as unknown.
- A `<condition> WAIT n <command>` compound (e.g. `AT TTE WAIT 170 DM 110`) fires the delayed command n seconds after the condition again.

### Fixed
- Clearing a **VOR approach** to a numbered runway ("cleared VOR runway N approach") now resolves the published approach. VOR approaches are charted as `S`/`D` type codes in the FAA data, so the "VOR" shorthand previously matched nothing and was rejected as unknown at most airports.
- A typed `<condition> WAIT n <command>` compound (e.g. `AT TTE WAIT 170 DM 110`, `LV 050 WAIT 5 DM 110`, `ONHO WAIT 30 CM 360`) fires its delayed command n seconds after the condition again. Previously the delayed command lost its condition on the way to the server and only fired once the aircraft's current instruction finished — on a STAR arrival, never.

## v0.11.4-beta [2026/08/06]

### Highlights
- A Strips tab or window can be split side by side or stacked — each pane picks its own bay, and the layout persists.
- The same facility can be opened in multiple Strips tabs or windows, each keeping its own selected bay.
- The strips printer button shows a red badge with the waiting departure/arrival strip counts, matching CRC.
- Server deploys now interrupt active sessions for only a couple of minutes instead of ~10.

### Added
- The same facility can be opened in multiple Strips tabs or windows — each keeps its own selected bay, and duplicate tabs are numbered.
- A Strips tab or window can be split side by side or stacked (View → Strips, or right-click the tab) — each pane picks its own bay; the layout persists.
- The strips printer button shows a red badge with the departure/arrival strip counts, matching CRC.
- The strips bay-button row scrolls horizontally under the mouse wheel when it overflows the window — including mid-drag, so hidden bays stay reachable.

### Changed
- The vStrips header matches CRC: taller bar, large bay drop zones, and square trash and printer icon buttons.
- The strips facility button shows the short facility ID (e.g. OAK); the full name is in its tooltip.
- Server deploys now interrupt active sessions for only a couple of minutes instead of ~10 — the server build moved off the live machine, which also stops deploys from slowing the server down while they build.

### Fixed
- Disconnecting clears the strip printer's departure and arrival carousels instead of leaving stale strips until the next update.

## v0.11.3-beta [2026/08/05]

### Highlights
- Dragging a flight strip is smooth — it follows the pointer at display rate, holds the exact spot you grabbed it by, and settles into its slot on release.
- Esc cancels a drag in progress; the scroll wheel scrolls the racks mid-drag, with auto-scroll near the rack edge.
- Drop targets light up — the trash zone, and bay buttons in yellow, so a transfer to another bay is clearly distinct from repositioning.
- The vStrips and vTDLS web apps are compiled ahead-of-time for faster rendering and lower input latency — and dragging now works on Firefox.

### Changed
- Dragging a flight strip — in the vStrips web app and the in-app Strips tab — is smooth: the strip follows the pointer at display rate (no more stutter), holds the exact spot you grabbed it by, lifts slightly with a shadow on pickup, and settles into its slot on release.
- The drop gap slides open and closed as you move along a rack instead of popping, and it no longer flickers when hovering right at the boundary between two slots.
- **Esc** cancels a strip drag in progress — the strip snaps back and nothing moves.
- The scroll wheel scrolls the racks mid-drag, and holding a dragged strip near the edge of the rack area auto-scrolls toward it.
- The trash zone lights up while a dragged strip hovers over it.
- Hovering a dragged strip over a bay button lights the button up in yellow and fades the strip out of the way, making "this drop transfers to another bay" clearly distinct from repositioning within the current bay.
- The dragged strip's ghost renders at the racks' zoom level instead of always full-size.
- The vStrips and vTDLS web apps are compiled ahead-of-time, for faster rendering and lower input latency in the browser.

### Fixed
- Dragging strips in the vStrips web app works on Firefox.

## v0.11.2-beta [2026/08/04]

### Highlights
- `.rbl A B` (or `*T A B`) draws a measurement line between two typed points — fixes, FRDs, or callsigns in any combination, with a callsign endpoint latching to the aircraft.
- Measurement lines belong to the view they were drawn in — a radar measurement no longer shows on the ground view; numbering stays shared.
- A measurement with an off-screen endpoint keeps its reading visible where the line exits the screen.

### Added
- `.rbl A B` (or `*T A B`, the CRC STARS spelling) draws a measurement line between two typed points — each endpoint can be a fix, an FRD, or a callsign in any combination (`.rbl OAK MOD`, `*T UAL123 OAK169015`). Callsigns take the usual partial matching, and a callsign endpoint latches to the aircraft. `*T` is accepted everywhere `.rbl` is: `*T` arms the tool, `*T 3` removes measurement 3.

### Changed
- Measurement lines belong to the view they were drawn in — a radar measurement no longer shows on the ground view and vice versa. The numbering stays shared, so measurement 3 means the same line everywhere.
- A measurement whose far end is off-screen keeps its bearing/distance reading visible: the label moves to where the line exits the screen instead of disappearing with the endpoint.

## v0.11.1-beta [2026/08/03]

### Highlights
- `EXP 014` clears the aircraft to 1,400 and expedites in one command — and expediting is now direction-aware: descents roughly double, climbs gain ~15%, within per-category limits.
- Aircraft level off realistically, winding the vertical rate down through the last 1,000 ft instead of cutting to level in one tick.
- Clearing an aircraft to land while its pattern entry is still queued now works — `DCT VPCOL; ERD 28R` then `CLAND` arms the clearance and applies it when the aircraft enters the pattern. `TG`, `SG`, `LA`, and `COPT` too.
- An aircraft squawking ident shows a flashing `ID` on its radar datablock for 18 seconds.

### Changed
- `EXP 014` clears the aircraft to 1,400 and expedites the descent to it, in one command.
- `EXP; LV 050 NORM` expedites through 5,000 ft and then resumes the normal rate.
- Expediting is direction-aware: descents roughly double up to per-category limits (a jet tops out at 4,000 fpm), climbs gain ~15%.
- Aircraft level off realistically: the vertical rate winds down through the last 1,000 ft to the assigned altitude (1,500 down to 500 fpm) instead of cutting from full rate to level in one tick.
- Expediting no longer steepens a glidepath or a computed crossing-restriction descent — an explicitly commanded vertical rate is flown as-is.
- An aircraft re-routed while still rolling toward a runway hold-short bar now brakes and holds at it, instead of taxiing across the runway without a crossing clearance.
- Twin turboprops climb at realistic rates — a King Air 350 at ~2,500 fpm instead of 3,500.

### Fixed
- An aircraft squawking ident shows a flashing `ID` on its radar datablock for 18 seconds, on every datablock form and the EuroScope tag.
- Vectoring an aircraft cancels a queued pattern entry or approach clearance — `DCT VPCOL; ERD 28R` then `RELR 20` holds the vector.
- A `CFIX` crossing restriction stacks onto the route without cancelling a queued direct, pattern entry, or approach clearance.
- `EXP` issued to a level aircraft reports that there is no climb or descent to expedite.
- Pilots read back an expedite in the right direction — "expedite descent", "taxi without delay", "exit without delay".
- Altitude-triggered conditional blocks such as `LV 050 NORM` fire reliably at high climb and descent rates.
- Clearing an aircraft to land while its pattern entry is still queued behind another instruction now works. `DCT VPCOL; ERD 28R` followed by `CLAND` is accepted, and the clearance applies on its own when the aircraft reaches the fix and enters the pattern — no second `CLAND` a minute later. `TG`, `SG`, `LA` and `COPT` work the same way, and all five can also be given in one transmission (`DCT VPCOL; ERD 28R; CLAND`).
- A bare `CLAND` in that window adopts the runway the queued entry names; a runway that contradicts it is rejected on the spot, with the two ways out, rather than quietly ignored later. The Aircraft List shows `CLAND 28R armed` while the clearance is waiting, the pilot reads the runway back, and `CLC` cancels it.
- A command queued behind another instruction no longer vanishes across a rewind or a restored session. `DCT VPCOL; ERD 28R` rewound before the fix reached VPCOL used to mark the entry applied while silently doing nothing — the aircraft just flew on. Queued commands are now rebuilt on restore, and one that genuinely cannot be recovered is dropped with a warning instead of pretending it ran.
- Jets descend at realistic profile rates — the approach and top-of-descent rates were swapped, so a 737 descended at 800 fpm near the airport and 1,500 fpm at cruise.

## v0.11.0-beta [2026/08/03]

### Highlights
- Military training routes and aerial refueling from the DoD AP/1B — file `IR149` or `AR1` in a route and the aircraft flies the published points and altitude blocks on its own.
- Five new clearances — `CMTR`, `MTRA`, `XMTR`, `SAYEXIT`, `CAR` — plus an **MTR** column in the Aircraft List and the route's protected corridor under **Show nav route**.
- Aircraft land at a runway's displaced threshold on a real 3° glidepath, touching down on the aiming point markings instead of short of the threshold.
- Ground View draws a facility's published Arrival/Departure Window marks, toggled with the new **ADW** button; KMIA ships with the four windows from its ATCT SOP.

### Added
- Military training routes and aerial refueling from the DoD AP/1B publication: 648 IR/VR/SR training routes and 247 AR refueling tracks and anchors. A designator in a filed route (`SAT263043 IR149 LRD040028`) expands into the published points, and the aircraft flies the published altitude block — segment by segment on a training route, one block per entry on a refueling track.
- `CMTR` clears an aircraft into a training route, `MTRA` restores the published altitudes after you assign something else, `XMTR` clears it back out to a limit and altitude, and `SAYEXIT` asks for its exit fix estimate.
- `CAR` clears a tanker to conduct refueling along a track or in an anchor, with an optional altitude block. Refueling anchors are orbited on the published pattern until you clear the aircraft out.
- Aircraft established on an IR or VR now accelerate past 250 knots, which is what the routes exist for; `SPD` still overrides.
- The Aircraft List has an **MTR** column showing the route and its current block in controller shorthand (`IR149 050B060`), and **Show nav route** draws the route's protected corridor on the radar using the published widths.
- All five clearances are read back by the pilot, in both the terminal and spoken forms.
- Clearing a second aircraft into an occupied route, or assigning an altitude outside the published block, now warns you.
- Ground View draws a facility's published Arrival/Departure Window marks; KMIA ships with the four windows from the Miami ATCT SOP.
- The new **ADW** toolbar button shows or hides the marks.

### Fixed
- An IFR aircraft that goes around no longer flies a VFR traffic pattern circuit when it was given `MLT`/`MRT` earlier in the session; it climbs runway heading and waits for instructions.
- Aircraft land at a runway's displaced threshold instead of the pavement end — at KSJC 30L a jet no longer touches down 832 ft short of where landings may begin.
- The traffic pattern's downwind-abeam and base turn follow a displaced threshold; the departure end and crosswind turn stay at the pavement.
- LAHSO hold-short distances are the available landing distance from the displaced threshold, and solo-training runway scoring measures arrivals from it.
- The final approach glidepath crosses the threshold at a wheel crossing height instead of aiming at the surface, so aircraft descend on a real 3° path and touch down at the runway's aiming point markings. Jets now land ~1,370 ft in rather than floating to ~1,700 ft.
- A runway's length is its physical pavement everywhere it is used, instead of one end's published landing distance applied to both directions. Line-up geometry, departure path projection and solo-training runway scoring no longer lose the pavement behind a displaced threshold — 2,414 ft of it at KSJC 12R/30L.
- The approach glidepath is referenced to the elevation of the runway end being landed on, instead of airport elevation. On a sloped runway the two directions no longer share one datum — at Aspen the thresholds are 140 ft apart.
- Helicopters vectored to intercept a final approach course at 30–45° now join it, and the approach report no longer grades that intercept illegal.

## v0.10.2-beta [2026/07/31]

### Highlights
- Opening Settings no longer freezes the app.
- The client log keeps the previous three sessions, so the log survives reopening YAAT after a freeze.
- YAAT now tells you when it has stopped responding, and points at the log file to attach to a bug report.

### Fixed
- Opening **Settings** no longer freezes the app; the speech model lists and GPU panel fill in a moment after the window opens.

### Changed
- `yaat-client.log` keeps the previous three sessions as `.log.1`–`.3`, so reopening YAAT after a freeze preserves the log for bug reports.
- If the app stops responding for over 15 seconds, it says so and points at the log to attach to a bug report (Windows).

## v0.10.1-beta [2026/07/30]

### Highlights
- Measure distance and bearing between two points or aircraft on the radar and ground views — Alt+drag, **Ctrl+M**, the **RBL** button, or `.rbl`.
- A measurement endpoint dropped on an aircraft latches to it, so the reading updates live as the aircraft flies or taxis.
- **Help > Check for Updates...** checks for a new release on demand and reports the outcome, including when you're already on the latest version.
- A taxi route drawn while the aircraft is still moving follows exactly the taxiways you drew, instead of looping around whole blocks.

### Added
- **Help > Check for Updates...** checks for a new release on demand and reports the outcome, including when you're already on the latest version.
- Measure distance and bearing between two points or aircraft on the radar and ground views — Alt+drag, **Ctrl+M**, the **RBL** button, or `.rbl`.
- A measurement endpoint dropped on an aircraft latches to it, so the reading updates live as the aircraft flies or taxis.
- Up to 15 measurements show at once and are shared by both views; the radar reads nautical miles, the ground view feet.
- `.rbl <n>` removes one measurement and `.norbl` removes them all; right-clicking a line offers **Remove measurement**.

### Fixed
- Ground view right-drag pans from anywhere on the surface, including from on top of an aircraft, datablock, or node.
- A taxi route drawn while the aircraft is still moving follows exactly the taxiways you drew, instead of looping around whole blocks.
- The taxi readback drops `RAMP`, and a runway taxied along reads as the end you're heading toward (`on 28R`) rather than `28R/10L`.

## v0.10.0-beta [2026/07/30]

### Highlights
- Move an IFR arrival flying a visual to another runway in one command — `EF 28L`, with no `CIFR` first. A new **Settings > Scenarios > VFR commands for IFR aircraft** choice sets how much of the VFR-only set IFR aircraft accept.
- Speech recognition now defaults to a Whisper model fine-tuned on air-traffic-control radio — it hears rapid clearances and three-digit headings the old general-purpose model garbled, and it's a faster, smaller download.
- Drawings on CRC's ASDE-X and SAAB SAID displays now reach the server and stick, surviving scenario reloads, server restarts, and later rooms. SFO ships marked final-approach centerlines, and **Tools** can export or reset the geometry.
- Restarting a scenario, rewinding, or loading a recording now updates every RPO in the room — and a restart keeps your session settings and loaded weather.

### Added
- **Tools > Export ASDE-X / SAID Temp Data...** saves the drawn geometry as one file per facility, ready to commit to the project.
- **Tools > Reset ASDE-X / SAID Temp Data to Defaults...** discards everything drawn and restores the geometry shipped with the project.
- ARTCCs can ship surface geometry under `Data/ARTCCs/{ARTCC}/SurfaceTempData/{FACILITY}.json`, generated from runway data by `tools/build-surface-temp-data.py`.
- SFO ships final-approach centerlines marked at each mile for 28L/28R, 10L/10R, and 19L, one toggleable set per flow.
- `EF 28L` moves an IFR arrival flying a visual to another runway in one command, with no `CIFR` first.
- **Settings > Scenarios > VFR commands for IFR aircraft** sets how much of the VFR-only set an IFR aircraft accepts: EF only (default), all, or none.
- An IFR aircraft keeps its flight plan when it takes a VFR-only command, and the terminal notes the first one per aircraft.
- The setting is per-controller — other RPOs keep their own — and the right-click menus follow yours.
- A pattern entry that moves an IFR aircraft to a runway also clears it for the visual to that runway, and `CTO OC` / `CTO DCT`/`TLDCT`/`TRDCT` work on IFR departures.

### Changed
- Speech recognition now defaults to a Whisper model fine-tuned on air-traffic-control radio speech, which recognized ATC phraseology clearly better than the previous general-purpose model in side-by-side testing (it correctly hears rapid clearances like "descend and maintain" and three-digit headings that the old model garbled) — and it's faster and a smaller download (~1.5 GB).

  It appears in Settings → Speech as "Whisper Medium · ATC fine-tune ★ Recommended" and downloads on first use. The previous default (`whisper-large-turbo3`) is removed from the model picker; if your settings still point at it, it keeps working but shows as a custom source until you switch.
- The local AI engine behind speech recognition (LM-Kit) was updated. If you had downloaded the optional CUDA acceleration pack, YAAT falls back to Vulkan until you re-download the pack from Settings → Speech → Acceleration.

### Fixed
- Speech recognition's AI fallback now works out of the box. The default fallback model shipped as one that never produced a command under YAAT's command grammar, so any phrase the rule engine didn't recognize silently returned nothing until you manually picked the recommended model in Settings → Speech. The recommended model is now the default.
- Saying "descend and maintain four thousand" no longer produces a wrong-direction climb command when the speech recognizer fuses "descend and" into the single word "descendant" — it now maps to descend-and-maintain.
- A spoken heading like "fly heading two seven zero" misheard by the recognizer as "to 7-0" no longer drops the heading from the command. A "to" between "heading" and a two-digit number is now recovered as the spoken digit "two" (270), and dropped as filler before a full three-digit heading.
- Speech recognition's vocabulary hint had grown past the recognizer's prompt-length cap, which silently dropped the number-format examples and part of the command vocabulary from it. The hint is now ordered so the number and phonetic-alphabet vocabulary always survive the cap.
- Longer spoken instructions recovered by the AI fallback, such as a taxi route with several taxiways and a hold-short, are no longer discarded by an internal length check.
- A general-aviation callsign whose spoken suffix letter the speech recognizer garbles beyond recognition (for example "november 9225 lima" heard as "november 9225 lien") now resolves to the right aircraft when exactly one active callsign matches the heard digits with 1-2 more trailing letters. Previously the command went to an unknown "N9225" and had to be re-addressed by hand.
- Restarting a scenario keeps your session settings — auto cleared-to-land, auto cross-runway, auto pull-up, solo training mode, the delays, and auto-delete.
- Restarting a scenario, or loading a different one, keeps the weather you loaded.
- Restarting a scenario clears the previous run's aircraft from the scope instead of leaving them frozen where they were, for everyone in the room.
- Rewinding the timeline updates the scope for everyone in the room, not just whoever scrubbed — other RPOs kept showing aircraft the rewind had removed.
- Loading a recording switches every RPO in the room to it. Previously only the RPO who opened the file saw it; everyone else stayed on the old scenario.
- `CROSS <rwy>; DEL` removes the aircraft once it is clear of the far side, whether issued at the hold bars or while taxiing toward them.
- `NODEL` cancels any queued delete — `ONHS DEL`, `CROSS …; DEL`, `AT <fix> DEL` — not just the post-landing hold-short form.
- The datablock `*` marker shows for every armed delete, not only `ONHS DEL`.
- Areas, closed areas, and text drawn on CRC's ASDE-X or SAAB SAID display now reach the server instead of being silently discarded.
- Drawn surface geometry persists across scenario reloads, server restarts, and later rooms instead of vanishing with the display that drew it.
- A departure re-taxied across one runway to a parallel one holds short of its new departure runway, and a plain `LUAW` lines it up.
- An aircraft crossing a runway onto the next one's hold line stops short of the markings instead of a half-fuselage past them.
- An aircraft holding short of a runway and then re-routed across it — for example a departure at the 28L bar on Foxtrot given `TAXI F C HS 10R RWY 28R` at SFO — now holds where it is instead of taxiing over the runway first and stopping at the hold-short line on the far side. Previously it drove across without a crossing clearance, which at SFO meant crossing 28L with another aircraft lined up and waiting on it.
- A straight-in final flown without an approach clearance is no longer graded against the instrument-approach intercept rules.

## v0.9.18-beta [2026/07/29]

### Highlights
- Your CRC aliases work in YAAT's command box — `.C172`, `.FbC`, `.PRC` and your ARTCC's shortcuts run as-is, with nothing to re-author.
- The Room Members list names the app behind every connection — YAAT Client, Flight Strips, or vTDLS — and fills in the moment you join, so a member count you don't recognize is explainable.
- A room left with only vStrips or vTDLS browser tabs pauses itself instead of running traffic nobody is working.
- YAAT checks a server's supported client versions before connecting, so an out-of-date client is told what it needs instead of failing in confusing ways.

### Added
- YAAT checks the server's supported client versions before connecting: too old and it stops with the version you need, behind-but-working and it offers a dismissible update prompt. An unreachable or older server never blocks you.
- The Room Members list names the app behind every connection — YAAT Client, Flight Strips, or vTDLS — with the time it joined, so a member count you don't recognize is explainable.
- Aliases from your CRC installation work in the command box — `.C172`, `.FbC`, `.PRC` and your ARTCC's shortcuts, with nothing to re-author.
- Aliases print to the terminal (`.echo`, including multi-line reference cards), pin scope markers (`.ff`/`.marker`/`.markers`/`.nomarkers`), and open URLs (`.openurl`); other CRC verbs report that they aren't supported.
- Type `CRC .NAME` to reach an alias a YAAT command shadows, `.reloadaliases` to re-read the files, and set a custom alias folder in **Settings > Macros**.

### Changed
- A room left with only vStrips or vTDLS browser tabs, and no CRC student, pauses itself — nobody connected can work the traffic. Resume it as you would any paused room.

### Fixed
- The Room Members list fills in as soon as you join a room, instead of staying empty until somebody else joined or left.
- Rewinding or replaying an aircraft that has already turned off the runway keeps it taxiing to the hold-short instead of turning back onto the runway.
- A new aircraft that reuses an auto-deleted aircraft's callsign appears on CRC scopes immediately.
- Auto-deleting an assigned aircraft releases its controller assignment instead of leaving a phantom entry in the assignment list.
- Direct to, Warp, and Copy FRD from the radar right-click anchor on a real navaid instead of producing `OAK169001231001`.
- The Show Fixes overlay no longer paints thousands of nav-data fixes whose names are FRD strings; they remain typeable in commands.

## v0.9.17-beta [2026/07/25]

### Highlights
- **Scenario > Restart Scenario** re-runs the loaded scenario from the top with new traffic — available to every room member, not just mentors.
- Speed instructions to traffic-pattern aircraft work again, and a speed you assign holds through the rest of the circuit.
- Solo training pilots stop repeating requests you have already cleared, so the frequency keeps moving.
- KOAK's NIMITZ SID flies its published 315° initial turn on every install — ARTCCs can pin procedures the FAA has dropped from the CIFP.

### Added
- ARTCCs can pin a procedure the FAA dropped from the CIFP under `Data/ARTCCs/{ARTCC}/Procedures/*.cifp`, keeping it available on every install.
- `tools/stash-procedure.py` captures such a procedure from whichever AIRAC cycle still carries it.
- **Scenario > Restart Scenario** re-runs the loaded scenario from the start with new traffic, available to every room member.

### Fixed
- Solo training: an aircraft cleared for takeoff stops re-announcing "holding short, ready for departure" once airborne.
- Solo training: your clearances close a pilot's pending request, so they stop repeating it and other pilots stop waiting to speak.
- Solo training: a VFR aircraft under a Class B or C shelf levels off beneath it and stays on course.
- Solo training: an aircraft holding clear of airspace turns away from the boundary and can be vectored out of the hold.
- Solo training: an aircraft says "unable" with an altitude it can hold when you assign one that would enter airspace it isn't cleared into.
- Aircraft flying beneath a Class B shelf are limited to 200 knots.
- A rejected `DCT` to an un-programmed fix no longer discards the aircraft's queued conditionals and pending `WAIT`/`BEHIND` commands.
- `GA` is refused once an aircraft slows below the go-around speed gate after touchdown, instead of lifting it off the runway.
- Aircraft accelerate along a long straight taxiway leg between two corners instead of crawling its whole length at cornering speed.
- Rewinding or replaying while an aircraft is turning off the runway keeps it following the exit instead of abandoning it mid-turn.
- Rewinding or replaying keeps a pending `WAIT` counting down from where it was, and no longer drops a pending `BEHIND` clearance.
- `CLRWY` stays available after a rewind or replay for an aircraft holding short with its tail still over a runway.
- A speed change that supersedes part of a conditional clearance no longer strands the rest of that clearance in the queue.
- A speed assignment to an aircraft crossing midfield or flying a teardrop re-entry no longer cancels the rest of its pattern.
- An aircraft joining the final approach course laterally (`JFAC`/`JLOC`) keeps its assigned speed until you clear it for the approach.
- The 200-knot procedure-turn limit is released when the aircraft leaves the turn, instead of capping it for the rest of the session.
- Changing an aircraft's landing runway during a low approach no longer leaves it capped at approach speed for the rest of the session.
- A go-around off the landing rollout no longer carries the ground braking rate onto the re-flown pattern.
- Aircraft joining a pattern directly on base or final slow to that leg's speed instead of speeding up to downwind speed first.
- A speed you assign to pattern traffic holds through the rest of the circuit instead of reverting to the standard leg speed at the next turn.
- Speed instructions to traffic-pattern aircraft are accepted again; the "inside 5nm final" restriction now applies only to aircraft actually on final.
- The `ONH` shorthand for `ONHO` works as a condition prefix instead of being rejected before it is sent.
- Changing an aircraft's runway exit is honored right up until it starts turning off, and refused with a reason after that.
- Naming a runway exit the aircraft cannot reach is refused with the reason, instead of quietly substituting a different one.
- Pilot "unable" replies read as clean phraseology instead of starting with stray punctuation.
- Re-placing a ghost target moves it on the student's STARS scope instead of leaving it at the first location.
- Popping the Radar or Ground view in and out no longer leaves a hidden copy of it redrawing in the background.
- KOAK's NIMITZ SID flies its published 315° initial turn on every install, not just machines holding an older AIRAC cycle.
- Load and Unload Scenario are greyed out for non-mentors instead of appearing available and then doing nothing.
- A rejected scenario action now reports the reason in the terminal rather than only in the status bar.

### Changed
- The terminal is popped out and docked from **View > Pop Out Terminal**, like every other panel, instead of a button in its own header.

## v0.9.16-beta [2026/07/24]

### Added
- Departures not going full length show their intersection on the ground datablock and Info column (`28R@E #1`).

### Fixed
- Sorting the aircraft list by a column header works again, and deleting an aircraft no longer removes unrelated rows from the list.

## v0.9.15-beta [2026/07/23]

### Fixed
- Clicking, dragging, or creating strips in the Strips tab works again instead of failing with "Unknown strip bay" — these actions now fill the bay's facility.

## v0.9.14-beta [2026/07/23]

### Highlights
- **See each departure's place in the runway queue** — a departure holding for a runway now shows the runway and its number in line (`UAL123 28R #1`) on the Ground View datablock and in the Info column.
- **Landing aircraft take high-speed exits at realistic speed** — jets carry ~30 kt through a shallow rapid-exit turnoff instead of crawling to ~15 kt, then slow smoothly to the hold-short.
- **Crisper radar scope** — video maps, range rings, leader lines, and markers render hard-edged to match CRC's STARS display.
- **Solo training arrivals ask for their approach** — IFR arrivals proactively request an approach and follow up if you don't answer.

### Added
- Departures queued for a runway show the runway and their place in line on the ground datablock callsign (`UAL123 28R #1`) and in the Info column.

### Fixed
- Rapid-exit (high-speed) turnoffs are taken at their real design speed — a jet now carries ~30 kt through a shallow exit like KOAK runway 30's W4/W5 instead of slowing to ~15 kt for the turn. The junction fillets at ≤45° runway exits widen to a true rapid-exit radius (~600 ft where the surrounding geometry allows).
- After the turnoff, aircraft decelerate smoothly to the hold-short instead of accelerating back toward rollout speed on the exit straight and then braking hard at the line.
- An aircraft that picks its exit mid-rollout (its committed exit occupied or no longer valid) turns off cleanly instead of fighting to hold the runway heading through the turn.
- Data block clicks and drags land on the block at any data block font size, on both the radar and Ground View.
- In solo training, IFR arrivals now proactively request an approach and pilots follow up on unanswered requests.

### Changed
- Radar scope lines — video maps, range rings, leader lines, and markers — now render crisp and hard-edged to match CRC's STARS display.
- Refreshed the UI toolkit — controls, dialogs, and menus may look slightly different; Ground View rendering is unchanged.

## v0.9.13-beta [2026/07/22]

### Highlights
- **Open a Strips tab for any facility you scan strips to** — at KOAK that's NorCal (NCT) and Oakland Bay (O90) — and read, move, create, and delete strips there instead of scanning into a bay you couldn't open.
- **vTDLS consolidated parent page** — working a parent TRACON top-down, one page now merges every child facility's DCL and PDC lists (NCT over OAK/SFO/SJC/SMF/RNO), each row prefixed with its facility.
- **Typed strip commands now name the bay's facility** (e.g. `STRIP OAK/Ground 1/2`), so tabs opened for other facilities can address their own bays; clicking and dragging fills the facility in for you.

### Added
- **Strips tabs for the facilities you scan strips to.** A facility your own config links a bay from is now openable as its own Strips tab — at KOAK that's NorCal (NCT) and Oakland Bay (O90), so a strip scanned there can finally be read instead of disappearing into a write-only drop-zone. **View → Strips → New Strips Tab…** lists them, and the tab shows all of that facility's bays, where you can move, create, and delete strips.
- **vTDLS consolidated parent page.** Working a parent TRACON top-down, the parent itself is now offered as a `(consolidated)` entry — one page merging every child facility's DCL and PDC lists (NCT over OAK/SFO/SJC/SMF/RNO). Each row is prefixed with its facility, and selecting an item switches the editor to that airport's SIDs, mandatory fields, and Ops Config.

### Changed
- **Strip commands name the bay's facility**: the bay token is now `facility/bay[/rack[/index]]` (e.g. `STRIP OAK/Ground 1/2/1`, `HSC NCT/NC4/1 note`). Bay names are only unique within a facility, so a tab opened for another facility could not otherwise address its own bays. Clicking and dragging in the Strips tab emits the right facility for you; only typed commands change.

## v0.9.12-beta [2026/07/22]

### Highlights
- **vTDLS shows SIDs again at facilities that use operational configurations** — the SID dropdown came up empty wherever a facility had moved its SIDs into ops configs.
- **Pick the active vTDLS operational configuration** from the **Ops Config** menu in the footer, or with `TDLSOPS <facility> <config>` — SIDs and their defaults follow it.
- **Manage timeline bookmarks from the command box** with the new **`BM`** verb — place, list, rename, delete, and jump between them.
- **A parked aircraft's hold and give-way badges, remarks, and route and altitude assignments update right away** on the instructor's display instead of only once it starts moving.

### Added
- vTDLS supports operational configurations: pick the active one from the **Ops Config** menu in the footer, or type `TDLSOPS <facility> <config>`, and SIDs plus their defaults follow it.
- Timeline bookmarks can be managed from the command box with the new **`BM`** verb — place, list, rename, delete, and jump between them.
- The **Bookmarks ▾** list shows each bookmark's id, so you can name one in a `BM` command.

### Fixed
- vTDLS shows SIDs again at facilities that moved them into operational configurations, where the SID dropdown came up empty.
- vTDLS dropdowns show `- - - -` when nothing is selected or the facility offers no values, instead of a blank box.
- A stationary aircraft's hold/give-way badges, remarks, and route and altitude assignments now update on the instructor's display immediately, not only once it moves.
- The vTDLS **Send** button re-enables as soon as you fill in the last missing mandatory field.
- vTDLS clearance fields now pre-fill from the SID transition's defaults even when the facility's dropdown list formats the value differently (`119.2` vs `119.200`).
- The vTDLS footer status updates as you change a dropdown instead of lagging up to a second behind, and names only the fields still blank.
- The vTDLS footer status is legible in light mode instead of rendering white on a near-white bar.

## v0.9.11-beta [2026/07/19]

### Highlights
- **Conflict alerts on the Radar View** — both datablocks flash a red `CA` field with live separation (`CA 2.4/800`) and each target gets a 3 nm ring. Enable them in **Settings > Display > Radar Display**.
- **The radar datablock shows the destination airport** in the primary scratchpad slot when no scratchpad is set, matching the student's STARS scope.
- **Load Live Weather** now fetches real-world METARs for your ARTCC's airports instead of reporting "No airports found for ARTCC".
- **CRC Tower Cab shows only traffic near its own field**, up to that tower's configured visibility ceiling instead of a fixed 4000 ft.

### Added
- Conflict alerts show on the Radar View — both datablocks flash a red `CA` field and each target gets a 3 nm ring.
- The conflict field carries live separation: `CA 2.4/800` means 2.4 nm horizontally, 800 ft vertically.
- Conflicts involving an untracked, uncorrelated target show `MCI` instead of `CA`, matching the STARS distinction.
- Conflict alerts cover VFR and untracked traffic; enable them in **Settings > Display > Radar Display**.
- The radar datablock shows the destination airport in the primary scratchpad slot when no scratchpad is set, matching the student's STARS scope.

### Fixed
- Handoffs and point-outs to a subsector now go to the position that combined its parent sector.
- A full `CONS` now transfers tracks owned by the combined sector's subsectors, not just the sector itself.
- `CONS` refuses a combination that would form a loop, such as combining 1F into 1G then 1G into 1F.
- Ghosting a departure (`GHOST`) no longer hides the aircraft from the CRC Tower Cab, ASDE-X, SAID, and ground displays until it climbs through 100 ft.
- CRC Tower Cab shows aircraft up to each tower's configured visibility ceiling instead of a fixed 4000 ft above the field.
- A CRC Tower Cab now only shows traffic within range of its own field instead of every cab in the ARTCC receiving the same aircraft, and altitudes read against its own field elevation.
- **Load Live Weather** now fetches real-world METARs for your ARTCC's airports instead of reporting "No airports found for ARTCC".
- **Load Live Weather** no longer stays greyed out when navigation data finishes loading after you join a room.
- The status bar now reports when navigation data finishes loading, or why it failed.
- Clearing a primary scratchpad sticks — facility scratchpad rules no longer refill it when the track is re-acquired.

## v0.9.10-beta [2026/07/15]

### Highlights
- **Chain track, handoff, and strip commands on one line** — e.g. `HO 3G; ACCEPT` hands off one aircraft and accepts an inbound handoff in a single entry, the same way flight commands already chain.
- **Chained pattern modifiers before a queued entry now stick** — e.g. `EXT DOWNWIND; SA` is honored instead of dropped, so the leg comes out extended and short when the aircraft enters the pattern.
- **Ground View taxi routes stop at the hold-short** — the taxi-route line for an aircraft taxiing to a runway ends at the hold-short bar instead of running down the whole taxiway.
- **Solo training transcript no longer doubles a callsign** — a pilot repeating an unanswered request shows its callsign once.

### Fixed
- Chaining pattern modifiers (e.g. `EXT DOWNWIND; SA`) before a queued pattern entry fires now pre-arms them and keeps the queued entry instead of dropping it.
- The Ground View taxi-route line for an aircraft taxiing to a runway now stops at the hold-short bar instead of running past it down the whole taxiway.
- Track, coordination, strip, and TDLS commands can be chained with `;` / `,` like flight commands — e.g. `HO 3G; ACCEPT` hands off then accepts an inbound handoff on one line.
- In solo training, a pilot repeating an unanswered request no longer shows its callsign twice in the radio transcript.

## v0.9.9-beta [2026/07/14]

### Highlights
- **`CROSS` now clears multiple runways at once** — `CROSS 28R 28L` clears both crossings, and `CROSS 28R HS 20` also holds short.
- **Low approach, then land a different runway** — after a low approach, clearing a light aircraft to a diverging runway (`LA` then `CLAND 33`) flies the low pass, then turns onto that runway to land.
- **Timeline bookmarks now sync across the room** — every RPO sees the same bookmarks, each tagged with who placed it, and anyone can rename or delete them.
- **Departures cleared for takeoff while still taxiing now fly the SID's initial heading** — instead of turning straight toward the first fix.

### Added
- `CROSS` accepts multiple runways and hold-shorts in one command — `CROSS 28R 28L` clears both crossings, and `CROSS 28R HS 20` also holds short.
- Clearing a light aircraft to a different runway during a low approach (e.g. `LA` then `CLAND 33`) flies the low pass, then turns onto that runway to land.

### Changed
- **Timeline bookmarks now sync across the room** — every RPO sees the same bookmarks, each tagged with who placed it, and anyone can rename or delete them.

### Fixed
- `EXT` (extend leg), `SA` (short approach), and `MNA` (normal approach) can now be issued while a pattern entry is still queued behind another command — e.g. after `DCT VPCOL; ERD 28R`, a separate `EXT DOWNWIND` is honored and the downwind comes out already extended when the aircraft enters the pattern, instead of being rejected with "requires an active runway assignment". The queued entry is no longer wiped by the follow-up command.
- `RTIS` rejects a callsign that isn't traffic on frequency, instead of reading back "traffic in sight" for a typo or leftover command text.
- A manually placed STARS ghost track (an unsupported data block typed on the scope, e.g. `1 DA`) no longer appears on the ASDE-X, SAAB SAID, or Tower Cab surface displays, and terminating control of one now removes it cleanly instead of leaving a lingering phantom target that trips conflict alerts.
- `P270` (plan a 270 at the next pattern turn) now turns the aircraft the long way round — away from the runway and back onto final — to open spacing.
- Aircraft cleared for takeoff while still taxiing now fly the SID's initial departure heading instead of turning straight toward the first fix.
- A `WAIT`-staggered scenario preset with a trailing `;`-command on the same fix (e.g. `AT FIX WAIT 30 …; AT FIX …`) now runs that trailing command in every case — previously it was still dropped when the aircraft was being vectored rather than flying a route.
- An aircraft told to `FOLLOW` traffic that is holding out on the downwind now turns base behind it, instead of cutting in front onto final.
- A `FOLLOW` cancelled mid-pattern — lost sight, traffic gone, or spacing lost — now holds heading for your next instruction instead of turning base on its own.

## v0.9.8-beta [2026/07/12]

### Highlights
- **New VFR traffic generators.** Spawn GA traffic inbound to the field (VFR arrivals) or transiting your airspace (overflights), and start or stop any stream mid-session.
- **Realistic VFR spawning.** Generated VFR traffic never appears inside Class B or C airspace or within separation of existing aircraft, and overflights fly the correct cruising altitude for their course.
- **The app is now called "YAAT".** The desktop app, Start-menu shortcut, and macOS application are renamed from "YAAT Client" on your next update.
- **Favorite buttons work again.** Clicking a favorite command in the bar or the pop-out panel runs its command, and tool windows no longer stay pinned above the main window.

### Added
- **VFR arrival generators.** Generate GA traffic inbound to the field on a bearing arc, with distance, altitude, direct-to fix, and initial descent rate.
- **Overflight generators.** Generate VFR traffic transiting the airspace, with the bearing arc it arrives on and the arc it leaves on.
- **Active toggle on every generator**, to start or stop a traffic stream mid-session regardless of its start-offset and max-time window.
- Generated VFR traffic never spawns inside Class B or C airspace, nor within standard radar separation of an aircraft already flying.
- Overflights fly the correct VFR cruising altitude for their course, and are removed once past their exit distance unless you hold the track.
- The Favorites Panel now shows which aircraft your next favorite will act on and the result of your last click.

### Changed
- **Scenario > Edit Arrival Generators...** is now **Edit Aircraft Generators...**, with a tab per generator kind and Save As writing all three.
- Applying generator edits keeps each surviving generator's spawn cadence, instead of re-phasing every stream.
- The app is now called just **YAAT**, not "YAAT Client". The Windows Start-menu shortcut, the Add/Remove Programs entry, and the macOS application are renamed on your next update; the download filenames are unchanged.
- The **YAAT Local** (`http://localhost:5000`) entry is no longer a default. **File > Connect...** starts with only **YAAT1**, and **Tools > Configure CRC Environments** (and the standalone `yaat-crc-config` tool and `Setup-CrcEnvironment.ps1`) add only the **YAAT1** entry to CRC. If you run a server yourself, add it with the Connect dialog's **Add** button, or pass `-Servers` to `Setup-CrcEnvironment.ps1`. Entries you already have are left alone.

### Fixed
- A generator with a blank **Max time** keeps producing traffic for the whole session, instead of expiring an hour after you apply an edit.
- Clicking a favorite command button runs its command, in both the favorites bar and the pop-out Favorites Panel.
- The Favorites Panel, Flight Plan editor, Speech Debug, and Session Report windows no longer stay pinned above the main window.
- Scenario presets that stagger a maneuver with `WAIT` (e.g. `AT TTE WAIT 170 DM 110` — descend 170 seconds after crossing TTE) now hold the aircraft for the full delay before the maneuver fires, with any `;`-sequenced command (a trailing `RNS`) running once the wait finishes.

## v0.9.7-beta [2026/07/08]

### Highlights
- Intel Macs are supported. The macOS client now ships a separate Intel package alongside the Apple Silicon one; Apple Silicon installs update automatically.
- A VFR aircraft told to go around re-enters the traffic pattern instead of climbing straight out to 2,000 ft.
- `EF <rwy>` for an aircraft too close in for a straight-in continues its base and turns final onto the runway you named, instead of flying outbound down the final.
- `MRT 30` / `MLT 30` for a runway the aircraft was not cleared to land on now cancels its landing clearance, so it can no longer touch down on a runway you never cleared it for.

### Added
- **Intel Mac support.** The macOS client now ships as two packages — `YaatClient-<ver>-osx-arm64-Setup.pkg` for Apple Silicon and `YaatClient-<ver>-osx-x64-Setup.pkg` for Intel — each with a matching portable zip. The installer refuses the package that doesn't match your Mac. Apple Silicon installs update to the new package automatically; nothing to reinstall. macOS 14 (Sonoma) or newer is required on both architectures.

### Fixed
- A VFR aircraft told to go around now re-enters the traffic pattern, levelling 300 ft below pattern altitude and turning crosswind past the departure end, instead of climbing straight out to 2,000 ft AGL. It rejoins on the side it was last assigned — a `MRT`/`MLT`, else the pattern it was already flying, else the runway's L/R side. `GA` with a heading or altitude (`GA 270`) still hands the climb-out to you.
- `MRT` / `MLT` issued to an aircraft that is already going around now turns it back toward the pattern instead of leaving it in the climb.
- A go-around into the pattern now levels at the airport's published pattern altitude for that runway, and honours a pattern altitude set with `MRT 28R 15`, rather than always using the aircraft category's default.
- `MRT 30` / `MLT 30` for a runway the aircraft was not cleared to land on now cancels its landing clearance, so it can no longer touch down on a runway you never cleared it for. Re-clear it for the new runway.
- `TG`, `SG`, `LA`, and `COPT` given without a traffic-pattern side now pick the same side a go-around would — the side you last assigned, then the one the aircraft is already flying, then the runway's — instead of always defaulting to left traffic.
- A queued conditional command that pairs a maneuver with a handoff — `AT OAK FH 270, HO 2W` — no longer loses the handoff when a later command supersedes the maneuver half. Issuing `FH 090` before the aircraft reached OAK cancelled the queued turn but also silently dropped the queued `HO`, and then reported a spurious `Unable to …` when the fix was crossed. The handoff now still fires on reaching the fix.
- When a later command supersedes part of a queued conditional command, the surviving half keeps its condition label in the command queue. `AT OAK FH 270, HO 2W` followed by `FH 090` used to leave the handoff showing as a bare `HO 2W`, with nothing to say it was still waiting on OAK; it now reads `at OAK: HO 2W`.
- `EF <rwy>` to an aircraft too close in for a straight-in continues its base and turns final onto the runway you named, instead of flying outbound down the final.
- `EF <rwy>` refuses "unable, short final" when the base turn can't be flown — a jet or turboprop, an aircraft past the centerline, or one too high to descend.
- `EF <rwy>` for the runway an aircraft is already on final for continues the approach, even mid base-to-final turn.
- A pattern entry (`EF` / `ERB` / `ELB` / `ELD` / `ERD` / `ELC` / `ERC`) naming a different runway than the aircraft is cleared to land on cancels the clearance.
- A rejected pattern entry, such as `ERB` when the aircraft is too close for a base, leaves its current approach intact.

## v0.9.6-beta [2026/07/08]

### Highlights
- Holding short of a runway now works as instructed — `HS 28L` stops the aircraft on the entry side and overrides **Auto-cross runway** or an earlier `CROSS`, and `RES HS` applies all its targets or none.
- An aircraft following traffic landing ahead of it now extends its leg and waits until that traffic is on the ground and clear, instead of cutting in front or breaking off the follow.
- Spawned IFR aircraft squawk a realistic beacon code drawn from the facility's own code banks — no two aircraft share a code, and no aircraft is given one that raises a false alert on a controller's scope.
- `ADD` altitudes now use the same shorthand as every other altitude argument — `ADD VFR S P -360 15 035` spawns at 3,500 ft instead of 35 ft.

### Changed
- `FOLLOW` re-sequences the follower onto the traffic's runway when that traffic is landing a different runway; refused once established on base or final.

### Fixed
- `HS <rwy>` and `RES HS <rwy>` now stop the aircraft at the runway when **Auto-cross runway** is on.
- `HS <rwy>` holds on the entry side of the runway instead of stopping past it.
- `HS <rwy>` overrides an earlier `CROSS` for the same runway, and is rejected once the aircraft has entered it.
- A runway crossing cleared by `CROSS` while the aircraft is still taxiing toward it now transits the runway properly.
- `RES HS` with several targets applies all of them or none.
- `RES HS <taxiway>` stops the aircraft short of the intersection rather than on it.
- `RES CROSS <rwy>` / `RES HS <target>` now name the runway crossing or added hold-short in both the response and the pilot's readback (e.g. `RES CROSS 28L` responds "Resume taxi (cross 28L)" and the pilot reads back "resume taxi, cross runway 28L") instead of replying with just "Resume taxi".
- Aircraft List **Info** column warnings like "No landing clnc" now prepend to the aircraft's status instead of replacing it, so the phase stays visible.
- Parallel commands mixing a transponder verb with a ground or tower verb now all take effect, such as `SQ, SQNORM, PUSH TE T` at parking.
- An aircraft following traffic landing ahead of it extends its downwind, turning base only after that traffic is on the ground and clear.
- `FOLLOW` persists when the traffic is faster; only losing sight of the traffic breaks off the follow.
- `ADD` altitudes now use the same shorthand as every other altitude argument: `ADD VFR S P -360 15 035` spawns at 3500 ft instead of 35 ft. Full feet (`3500`) and AGL (`KOAK+010`) work too, on both the airborne and at-fix variants.
- `ADD` now rejects extra position arguments instead of silently dropping them — `ADD VFR S P @BERKS 0 035` reported a successful spawn while placing the aircraft at 0 ft.
- Spawned IFR aircraft now squawk a beacon code drawn from the facility's configured code banks — the same code filing a flight plan would assign — instead of a random one, and two aircraft can no longer be assigned the same code. Applies to `ADD`, the arrival generator, and scenario-file aircraft.
- Aircraft are never assigned a beacon code that raises a false alert on a controller's scope. The whole 7500-7777 block — the 7500 (hijack), 7600 (radio failure), and 7700 (emergency) series — plus the monitored VFR conspicuity codes (1202, 1203, 1255, 1276, 1277) and the military 5000-5062 block are now withheld; previously only codes ending in `00`, plus 7777, were.

## v0.9.5-beta [2026/07/08]

### Highlights
- Follow traffic now sequences on the upwind and crosswind legs — an aircraft told to follow traffic stays in trail on upwind and crosswind too, not just downwind, extending its leg instead of turning ahead of the traffic it's following.
- Unloading a scenario no longer crashes when the Ground view's tower-cab background image is shown.
- Runway-exit hold-short bars now sit at a consistent distance from the runway — high-speed exit taxiways no longer stop aircraft closer to the runway, and each runway's published hold-short distance is used where available.

### Changed
- A pattern aircraft told to **follow** traffic now sequences behind it on the **upwind and crosswind** legs as well as downwind — it extends its current leg to stay in trail instead of turning ahead of the traffic it was told to follow. It never turns on its own to break the hold: past a 4 nm extension it reports "extending … unable to turn" and keeps flying the leg until you turn or re-sequence it.

### Fixed
- Unloading a scenario no longer crashes the client when the Ground view's satellite (tower-cab) background image is shown.
- Runway-exit hold-short bars now sit at a consistent distance from the runway regardless of the exit taxiway's angle, so high-speed exits no longer stop aircraft closer to the runway.
- Hold-short distances now use each runway's published value from the airport data where available, instead of estimating from runway width for every runway.

## v0.9.4-beta [2026/07/07]

### Highlights
- **Adjust taxi speed** — issue `SPD {n}` to a taxiing aircraft to taxi faster or slower than normal; `SPD 0` restores the default.
- **Separate Departure and Arrival strip sections** — the flight-strip printer now splits departures and arrivals, each with its own Move to Bay and Move All to Bay button.
- **No more UI freezes in busy sessions** — sessions with many aircraft (especially with route overlays shown) no longer stutter with periodic multi-second freezes.
- **Smoother macOS graphics** — YAAT renders on Metal by default on Apple Silicon (lower CPU), with a new **Settings → Display → Graphics** selector to switch renderers.

### Added
- Taxi speed is now adjustable — issue `SPD {n}` to a taxiing aircraft to taxi at `n` knots, slower or faster than normal (`SPD 0` restores normal).
- macOS: a **Settings → Display → Graphics** selector to choose the graphics renderer (Automatic, Metal, OpenGL, or Software); takes effect after restart.
- A **Settings → Display → Scroll / zoom sensitivity** slider (10–100%) slows mouse-wheel and trackpad zoom on the Radar and Ground views, taming a too-fast Mac trackpad.

### Changed
- macOS now renders on Metal by default instead of OpenGL, reducing CPU use on Apple Silicon Macs.
- The flight-strip printer modal now shows separate **Departure** and **Arrival** sections, each with its own **Move to Bay** and **Move All to Bay** button.

### Fixed
- Busy sessions with many aircraft no longer cause periodic multi-second UI freezes, most noticeable with taxi-route or nav-route overlays shown.
- A taxi clearance holding short of a *taxiway* (e.g. `TAXI D C HS E RWY 28R`) now routes through that taxiway instead of detouring around it.
- An `ER`/`EL` exit side is now honored when followed by a bare `EXIT <taxiway>` — `ER` then `EXIT D` exits right at taxiway D.
- Scenarios that pre-assign departure strips to a bay now place them there as each aircraft spawns, rather than in the printer queue.
- Annotating (`AN`) or offsetting (`STRIPO`) a flight strip still in the printer is now rejected with a reminder to move it to a bay first.
- Appending `GIVEWAY <callsign>` to a taxi clearance now works — `TAXI A A1 1R GIVEWAY KLM605` (comma optional) taxis the route and gives way to that traffic.

## v0.9.3-beta [2026/07/07]

### Added
- App freezes are now recorded in `yaat-client.log` with their duration and memory state — attach that log (and, on macOS, any hang report) when reporting a UI lockup.

### Fixed
- An arrival cleared onto a STAR with a single-digit runway (runways 1–9, e.g. `JARR BDEGA 1R`) now flies the published runway-transition legs and shows them on the **Show nav route** overlay and STARS programmed-fix highlighting, instead of silently dropping the transition. Scenario aircraft spawned on such a STAR are fixed the same way. Previously only the zero-padded form (`01R`) resolved the transition.

## v0.9.2-beta [2026/07/06]

### Highlights
- **Show nav route on the radar** — right-click **Display → Show nav route** now draws the exact path an aircraft is flying (DME/RF arcs, holding racetracks, procedure-turn reversals, and departure climb legs included), with each fix labeled with its crossing altitude and speed restriction.
- **No aircraft is ever assigned a reserved squawk** — the emergency codes (7500/7600/7700), 7777, and any code ending in "00" are excluded at spawn, on `RANDSQ`, and when a flight plan is filed, so a departure can't spawn already squawking 7600.
- **Departures track onto the scope at the right time** — a departure is no longer auto-tracked the instant its wheels leave the ground; it becomes owned once it climbs onto the display, and a closed-traffic pattern aircraft is no longer handed to the departure controller.
- **Squawk VFR clears the beacon-mismatch flash** — telling an aircraft to squawk VFR (`SQVFR`/`SQV`) now stops the data block's assigned-code flash instead of pulsing the stale code indefinitely.

### Added
- The radar right-click **Display → Show nav route** (renamed from "Show flight path") now draws the exact lateral path an aircraft is flying — DME and RF arcs included, where it previously drew a straight line across the arc — and labels each fix with any crossing altitude and speed restriction, whether you set it with `CFIX` or it comes published on the SID, STAR, or approach the aircraft is flying.
- **Show nav route** now also draws an aircraft's active procedure geometry — holding-pattern racetracks, procedure-turn reversals, and departure-procedure coded climb legs — each labeled with its climb-to or crossing restriction (including DME-arc altitude windows).

### Fixed
- A DME arc (AF leg) with no charted turn direction no longer risks sweeping the long way around the navaid — the shorter arc is chosen — so aircraft on those procedures fly and display the correct curve.
- Placing a ghost track (unsupported data block) on an aircraft no longer leaves a stray blue dot at the aircraft's real position on CRC STARS.
- Aircraft are never assigned a reserved or non-discrete beacon code — the emergency SPCs 7500/7600/7700, 7777, and any block code ending in "00" — whether at spawn, on `RANDSQ`, or when a flight plan is filed. Previously a departure could spawn already squawking a code like 7600.
- The radar data block's beacon-code mismatch flash now stops once an aircraft is told to squawk VFR (`SQVFR`/`SQV`), instead of pulsing the stale assigned code against the aircraft's `1200` indefinitely. It resumes if a new beacon code is later assigned (e.g. recycled from the Flight Plan Editor). An assigned-but-not-yet-squawked code still flashes, as before.
- A departure is no longer auto-tracked to a radar position the instant its wheels leave the ground — it becomes owned only once it climbs onto the STARS display, past the acquisition floor. A closed-traffic pattern aircraft that never leaves the tower's airspace is no longer handed to the departure controller before it appears on the scope.
- Amending a flight plan or requesting a new beacon code in CRC's Flight Plan Editor for an aircraft whose radar track is owned by another position now shows `ILL TRK` in the STARS preview area instead of silently doing nothing.
- Clearing a field — including the departure or destination airport — in an existing flight plan through CRC's Flight Plan Editor now applies instead of being silently ignored.

## v0.9.1-beta [2026/07/06]

### Highlights
- **Continuous Range Readout groups on Center scopes** — create a CRR group with the `LF` command (anchored to a fix, FRD, lat/long, or a click); each grouped aircraft's data block shows its live range to the group.
- **Conflict Data Blocks for untracked intruders** — a Center scope now shows a `TFC` block for a squawking, untracked Mode-C intruder predicted to lose separation with one of your tracks, and your track's data block flashes.
- **Track edits are sector-protected on Center** — `QZ`, `QQ`, `QU`, and `AM` now reject another sector's track with `NOT YOUR TRACK` unless you own it (override with `/OK`, `/TT`, or `///`).

### Fixed
- A CRC controller on an ERAM (Center) position can now create Continuous Range Readout (CRR) groups with the `LF` command — anchored to a fix, FRD, lat/long, or a clicked location — and each grouped aircraft's full data block shows a Range Data Block with the live distance to the group. The CRR view's color menu and clear/delete round-trips work too. Previously `LF` was rejected and the CRR group topic was never published.
- ERAM (Center) scopes now show a Conflict Data Block (CDB) for an uncorrelated Mode-C intruder — a squawking, untracked target with no flight plan — when it is predicted to lose separation with one of your tracked aircraft: the intruder renders as a `TFC` block with its beacon code and reported altitude, and your tracked aircraft's data block flashes. Previously an uncorrelated intruder never triggered a conflict indication.
- A CRC controller on an ERAM (Center) position can no longer amend the flight data of a track owned by another sector: `QZ` (assigned altitude), `QQ` (interim altitude), `QU` (route direct), and `AM` (flight-plan amendment) now reject `NOT YOUR TRACK` unless you own the track.

  Override the same-facility check with `/OK` on `QU` or `/TT`/`///` on `QQ`; `QZ` and `AM` have no override, so take the track first (`QT`). An untracked target stays freely editable. Previously any sector could rewrite any track's altitude, route, or flight plan.

## v0.9.0-beta [2026/07/05]

### Highlights
- **ERAM (Center) keyboard commands now work** — a controller on a CRC Center position can hand off and accept tracks, set assigned and interim altitudes, amend routes and flight plans, edit data blocks, and assign beacon codes from the keyboard. Previously every ERAM keyboard entry was rejected.
- **Center scopes get conflict alerts and lifelike tracks** — ERAM data blocks flash on a short-term conflict alert, show target-history trails, and coast or freeze like a real en-route scope when an aircraft drops below radar coverage.
- **"Rewind to this moment" in the terminal** — right-click any terminal line to scrub a replay to the moment that command, chat, or radio call happened; loading a recording now repopulates the full terminal history so every line stays scrubbable.
- **Radar data block flags a beacon-code mismatch** — when an aircraft squawks a code other than the one assigned, the block shows the reported code with the assigned code pulsing beside it, matching CRC STARS.

### Added
- Right-click a terminal line → **Rewind to this moment** scrubs the replay to the scenario-second that command, chat, or SAY happened.
- The terminal header's timestamp button cycles each line's time display between wall-clock, scenario-elapsed, and both.
- Loading a recording or bug bundle repopulates the full terminal history — including chat — so every line stays scrubbable.

### Fixed
- `CM 020` and other commands whose verb appears inside a live callsign (e.g. `CMD2`) now apply to the selected aircraft instead of failing with "matches multiple aircraft".
- `CLANDF` (force landing) now works on an aircraft that is going around, cancelling the go-around and bringing it back down onto its assigned runway.
- `MLT`/`MRT` to an aircraft on the upwind leg no longer cuts it left across the field — it continues upwind and turns for the requested side.
- An aircraft with a VFR plan to only a destination can now be assigned a runway and cleared for takeoff from its parked airport.
- The `ADD` command's `H` engine token now spawns a helicopter instead of failing with "Invalid engine type 'H'". `ADD V S H @H1` drops a light civil helicopter (R22/R44/B06) on helipad or parking spot H1; name a type to override it (e.g. `ADD V S H @H1 H60`). The weight token is cosmetic for helicopters.
- The `ADD` command's weight-token hint now reads `S/S+/L/H` instead of the incorrect `H/J/L/S`.
- A CRC controller working an ERAM (Center) position can now hand off tracks from the keyboard: type the receiving sector ID before an aircraft's FLID to initiate a handoff, a bare FLID to accept an inbound handoff or recall an outbound one, or `/OK` before the FLID to force-take a track owned by another sector. Previously every ERAM keyboard handoff was rejected, even though the underlying handoff logic already existed.
- ERAM implied commands now work on a Center position instead of returning FORMAT: `//` toggles an aircraft's on-frequency indicator, a `1`–`9` repositions its data block, `/0`–`/3` sets its leader-line length, and a bare FLID cycles the data block between a limited and a full data block.
- `QX <FLID>` now drops an ERAM track (only the owning sector, or any sector with `/OK`), and clears the track's pending handoff state cleanly. Dropping previously worked only through a non-standard form that left a stale handoff behind.
- ERAM `QZ` and `QQ` altitude commands were swapped: `QZ` now sets the assigned (flight-plan) altitude — including `QZ VFR` and `QZ OTP` — and `QQ` sets the interim altitude, with `QQ R`/`L`/`P` for reported/local-interim/procedure altitudes and the bare forms to clear them. Previously each set the other's altitude field.
- An ERAM full data block no longer lingers as a ghost after its aircraft is removed — the data block's create and delete now use the same identifier, so CRC can clear it.
- ERAM data blocks now render per sector: a track owned by another sector shows as a limited data block instead of a full data block, and Quick Look (`QL`) promotes a quick-looked sector's tracks (and an inbound handoff) to full data blocks. Previously every sector saw every track as a full data block.
- ERAM (Center) data blocks now flash on a short-term conflict alert, and a controller on a Center position receives the conflict-alert list, when two tracked aircraft are predicted to lose separation within the next four minutes — using the en-route standard (5 miles laterally, or 3 miles at or below FL230, and 1,000 feet vertically) and taking each aircraft's assigned/interim data-block altitude into account.

  Alerts are scoped to your own ERAM facility. Previously ERAM published no conflict alerts at all, so its data blocks never flashed.
- An ERAM interim, procedure, or local-interim altitude entered with `QQ` now shows at the correct flight level in CRC. The value was stored in feet instead of hundreds of feet, so `QQ 150` rendered as a nonsensical altitude on the data block.
- Removing an aircraft that was in a conflict alert now clears that alert from every CRC controller in the room, not just one of them. In a room with multiple controllers the alert could otherwise linger on the others' STARS/ERAM displays until they reconnected.
- ERAM `QZ` now accepts a block altitude in the `<floor>B<ceiling>` form (hundreds of feet, e.g. `QZ 200B250` for a FL200–FL250 block), shown as `200B250` on the aircraft's data block. The floor must be below the ceiling. Previously only a single assigned altitude could be entered and the block form was rejected as a format error.
- ERAM `QR <altitude> <FLID>` now sets the controller-entered reported altitude (CERA) shown on the data block, instead of toggling the route-line display. `QR` was mis-wired to route display (which is `QU`), so a Center controller could not enter a reported altitude at all.
- ERAM radar targets now report ground speed to CRC — it was previously blank on the ERAM target.
- The ERAM `QN` leader-line command now accepts the numeric keypad direction (`1`–`9`) that CRC sends, in addition to the spelled-out compass point (`N`, `NE`, …). A numeric direction was previously rejected as a format error.
- ERAM point-out acknowledge and clear now work from the keyboard: the receiving sector acknowledges a point-out with `QP A <sector> <FLID>`, and the initiating sector (not the receiver) clears an acknowledged point-out — the clear authorization was backwards.
- A received ERAM point-out now forces the aircraft's data block to a full data block, so its yellow P / white A indicator is visible even on a track you don't control; `QP <FLID>` minimizes it back to a limited data block. A point-out to another ARTCC's sector (e.g. `ZLA15`) is now attributed to that facility instead of your own.
- ERAM commands now accept a typed FLID — an aircraft's callsign, computer ID (CID), or assigned beacon code typed after a verb (e.g. `QQ 150 234`) — instead of only a slewed data block. Previously a typed FLID was rejected, and a FLID resolved by callsign only.
- ERAM radar targets now render the correct symbol from the aircraft's transponder and the facility's ERAM configuration (conflict-alert floor, single-sensor ASR sites) instead of always a correlated beacon: a standby transponder shows a primary target with no Mode C altitude, an identing aircraft shows the ident symbol, and uncorrelated traffic distinguishes a Code-1200 VFR target, an uncorrelated beacon, and a Mode C intruder.

  A correlated target within single-sensor (ASR) radar coverage shows the reduced-separation symbol. A special-purpose beacon code (hijack 7500, radio-fail 7600, emergency 7700, ADIZ 1276, UAS lost-link 7400, AFIO 7777) now blinks its data-block indicator.
- ERAM (Center) scopes now show target-history trails — the row of past radar-return positions behind each target, styled by the target's symbol and limited by the display's history count. Previously ERAM tracks had no history trail.
- ERAM (Center) tracks now coast and freeze like a real en-route scope. When a tracked aircraft drops below Center radar coverage or disconnects, its flight-plan track keeps showing for 24 seconds as a coast track (**CST** in the data block) that dead-reckons forward along its last heading and speed — the radar target disappears while the track and data block remain — before it is removed; the track resumes normally if the aircraft climbs back into coverage.

  `QH F <location> <FLID>` freezes a track at a location (**FRZN**), parked and unpaired from its target and exempt from coasting, and starting track on it — the `TRACK` command or CRC's `QT` — unfreezes it. Previously ERAM tracks were always drawn as normal and never coasted or froze.
- A coasting radar track now dead-reckons on both STARS and ERAM: after losing radar coverage it continues straight ahead along its last heading and speed (matching real radar) instead of following the aircraft's true position, and snaps back to the live target when it is reacquired.

  Its history trail (the past-position dots behind it) is dropped for the duration of the coast, since with no returns the trail would otherwise reveal the aircraft's real path. Previously a STARS coast track tracked the aircraft's actual position while it was below coverage.
- An ERAM (Center) controller who hands a track off now sees a handoff-accepted confirmation on the data block: once the receiving sector accepts, the transferring controller's data block briefly shows `O` followed by the accepting sector (`OUNK` when it is off-facility), or `K` when the track was force-taken with `/OK`, then reverts to a limited data block after 30 seconds. Previously the transferring controller got no on-scope confirmation that the handoff had been accepted.
- The ERAM (Center) `QU` route command now draws an aircraft's actual filed route as a line through its fixes, out to the requested number of minutes (`QU 30 UAL123`) or all the way to the destination with `/M` (marked with an underlined X).

  `QU <FLID>` toggles a single aircraft's route line, bare `QU` clears the sector's route lines, several aircraft can be requested at once (`QU 30 UAL123/AAL456`), and lines auto-remove 30 seconds after the last one was drawn. Previously `QU` drew only a straight dead-reckoning line off the aircraft's heading.
- `QU <fix> <FLID>` on a Center position now amends an aircraft's route direct to the specified fix (or a left-clicked location): it drops the fixes before the target, inserts a fix-radial-distance for the aircraft's present position, and keeps the rest of the filed route. Previously `QU` could not amend a route at all.
- A user kicked from a training room can no longer rejoin it on their own from the room list — they stay out until an instructor pulls them back in. A kicked user drops into the room's lobby so the instructor can pull them back with the existing Pull button. The room's creator can no longer be kicked, so a host can't be locked out of the room they created. Previously a kicked user could immediately rejoin from the room list.
- A Center controller can now amend a flight plan from the ERAM keyboard with `AM`: `AM <FLID> TYP`/`BCN`/`SPD`/`ALT`/`RMK` (or the field numbers `3`/`4`/`5`/`8`/`11`) edits the aircraft type, assigned beacon code, filed cruise speed, assigned altitude, or remarks, and `AM <FLID> RTE …` splices the route — replace a leg with a dotted fix list, or use `[`/`]` to swap the departure/destination airport.

  `AM <FLID>` on its own reads the flight plan back. Previously every `AM` was rejected as a format error.
- `VP <aircraft type> <route> <FLID>` now files a VFR flight plan for an existing Center radar track that has none, and `DM <FLID>` (activate flight plan) is accepted rather than rejected — YAAT flight plans are already active, so it is a graceful no-op. Both previously returned a format error.
- `QB` now assigns a beacon code, equipment suffix, or voice type from the ERAM keyboard: `QB <FLID>` auto-assigns a discrete code, `QB <code> <FLID>` assigns a specific code, `QB <suffix> <FLID>` sets the equipment suffix, and `QB /v`/`/r`/`/t <FLID>` sets the pilot's voice type (full voice / receive-only / text-only). Previously the `QB` keyboard command was rejected as a format error.
- A pilot who files receive-only or text-only in the flight-plan remarks (`/r/` or `/t/`) now shows the correct voice type on the ERAM data block, with full voice assumed when no marker is present. The voice type stays in sync with the remarks whenever they are edited.
- The ERAM (Center) `QS` command now edits the data block's fourth-line heading/speed/free-text (HSF) fields instead of the STARS scratchpad: `QS 270 <FLID>` sets an assigned heading (a 3-digit magnetic heading), `QS /250` (or `QS /M82` for a Mach number) sets an assigned speed, `` QS `<text> `` sets free text, and `QS */` / `QS /*` / `QS *` delete the heading / speed / all of them.

  A bare `QS <FLID>` toggles the fourth-line display. Previously `QS` wrote the STARS scratchpad and the ERAM heading and speed fields were always blank.
- A Center controller can now toggle a separation halo (distance reference indicator) around a target from the ERAM keyboard: `QP J <FLID>` draws the standard 5-mile circle and `QP T <FLID>` the reduced-separation 3-mile circle; repeating the command removes it. Previously `QP J` / `QP T` were misread as a point-out to a sector named "J" or "T".
- The ERAM `LA` / `LB` / `LC` track-range commands now return a readout on a Center position instead of a format error: `LA` gives the distance and magnetic bearing between two points (adding ground speed and flying time when the first is a track, or a true bearing with `T`), `LB` does the same between a fix and a location or track, and `LC <fix>/<time> <track>` gives the ground-speed adjustment needed to cross a fix at a specified Zulu time.
- The ERAM `QQ` interim-altitude command now accepts its `/TT` and `///` logic-check overrides, and a slash-separated FLID list (`QQ 110 UAL123/AAL456/DAL789`) to set the same altitude on several tracks at once. Previously the override tokens were not recognized and a multi-aircraft entry affected only one track.
- An ERAM data block now shows the non-RVSM indicator based on the aircraft's filed equipment suffix — only `/L`, `/Z`, `/W` and the ATC failure suffixes are RVSM — instead of treating every aircraft as RVSM-capable.
- An ERAM Top-Down (Center) ground target no longer depicts a Boeing 757 with the heavy aircraft icon, matching real ERAM (unlike ASDE-X). Other heavy types are unaffected.
- Fix-radial-distance (FRD) positions are now referenced to magnetic north instead of true north, matching real-world VOR-radial convention (7110.65 §4-4-3). Radar-cursor FRD readouts, pilot position reports, and the ERAM route-amendment anchor now show the magnetic radial, and scenario aircraft placed by a fix-radial-distance now spawn at the correct magnetic bearing — roughly 13–14° off from before on the US West Coast.
- Autotrack now recognizes a departure filed under either its FAA or ICAO identifier for every airport — including non-CONUS airports such as Anchorage (ANC/PANC), Honolulu (HNL/PHNL) and San Juan (SJU/TJSJ) — not just the CONUS `K` prefix. Previously a mismatch between the filed identifier and the autotrack-list identifier skipped auto-tracking outside the lower 48.
- The built-in flight plan editor's **BCN** box now shows the aircraft's assigned squawk, and updates live when you recycle the beacon (↻) or file a new plan while the editor is open. Previously it stayed `0000` even after a squawk was generated and shown on the strip.
- A bare `FOLLOWF` or `RTISF` issued while a traffic call is still pending now follows (or acquires) that called traffic instead of rejecting.
- The radar data block now flags a beacon-code mismatch — when an aircraft squawks a code other than the one assigned to it, the block shows the reported code followed by the assigned code pulsing beside it (on both the STARS data block and the EuroScope tag), matching CRC STARS. It catches a VFR aircraft still on 1200 after being assigned a discrete code, or a wrong code dialed in; it stays hidden while the transponder is standby/off and for emergency/special codes (7500/7600/7700).
- A departure filed on a fixed-path RNAV SID whose route lists the departure airport's own on-field navaid right after the SID (e.g. `HUSSH2 OAK SYRAH` at OAK) no longer turns back over the field after takeoff. The departure route now drops that redundant on-field navaid instead of flying to it, and when the next fix names a published enroute transition it flies the full transition (for `HUSSH2 ... SYRAH`, the SYRAH transition via REBAS and TAMMM).

## v0.8.10-beta [2026/07/03]

### Highlights
- **Taxi routes on the ground view** — draw an aircraft's taxi route on the ground view: on hover, for every taxiing aircraft at once, or pinned per aircraft via the right-click **Taxi route** submenu.
- **ASDE-style fix on the surface display** — the ground datablock and a new Aircraft List **Fix** column now show a departure's exit fix (or the destination), matching a real tower surface display.
- **Airport layouts pick up vNAS map corrections** — updated taxiway layouts published to vNAS now reach the simulation mid-session, instead of staying pinned to the first copy downloaded.
- **Fewer crashes** — looking up an unknown callsign in CRC's flight plan editor, removing an aircraft from the list, or an unexpected error no longer closes the client.

### Added
- **Taxi routes on the ground view.** Two new **Settings > Display** options control when an aircraft's taxi route is drawn on the ground view: **"Show taxi route when hovering an aircraft"** (on by default) temporarily draws the route of whichever aircraft the mouse is over, and **"Show all taxiing aircraft's routes"** (off by default) draws every taxiing aircraft's route at once.

  Right-click an aircraft and use the **Taxi route** submenu to override one aircraft — **Always show**, **Always hide**, or **Follow "Show all"** — independently of the global setting.
- **Warp a ground aircraft to a taxi spot.** `WARPG $9` now teleports a ground aircraft to taxi spot 9, matching the `$spot` form `TAXI`/`PUSH` already accept. `WARPG` previously took only two taxiway names, a node id (`#42`), or a parking (`@B12`).
- **Ground-view command hints on hover.** Hovering a taxi spot or parking node on the ground view now shows the token that references it in a command — `$9` for taxi spot 9, `@F7` for parking F7 — so you can read straight off the map how to `TAXI`/`PUSH`/`WARPG` to it.

### Changed
- The Ground View datablock — and a new **Fix** column in the Aircraft List — now show the ASDE-style fix instead of the destination airport: a departure's exit fix or the destination, chosen per the airport's ASDE-X/SAID facility configuration (falling back to the destination when no fix rule applies). This matches how a real ASDE-X / tower surface display labels each target.

### Fixed
- Looking up a callsign with no flight plan in CRC's flight plan editor — including an unknown or mistyped callsign — no longer crashes CRC.
- Fixed a crash that could occur when an aircraft was removed from the aircraft list.
- An unexpected error on the app's UI thread no longer closes the client — it is logged and the app keeps running.
- Departures lining up for takeoff now follow the taxiway and its painted lead-on line onto the runway centerline, instead of cutting the corner across the taxiway/runway junction (e.g. Oakland RWY 33 from taxiway C).
- Scenario preset strip commands (e.g. auto-checking a departure-strip box shortly after spawn) now apply to the aircraft's strip.
- Track commands scheduled behind a `WAIT` — scratchpad, temporary altitude, and similar — now apply when the wait expires.
- A single-taxiway clearance to a terminal gate (e.g. SFO `TAXI B @F1`) now routes directly to the ramp instead of looping the long way around.
- An aircraft leaving a ramp spot on a clearance via multiple taxiways (e.g. an Oakland GA parking given `TAXI D C B 28R`) now taxis straight out onto the first taxiway instead of doubling back through the ramp and spinning.
- A taxi clearance whose two named taxiways meet only through a connecting taxiway (e.g. SFO `TAXI A B1`, where A and B1 are bridged by Q) now taxis through the connector (`A Q B1`) instead of dropping the named taxiways and routing a different way.
- Airport ground layouts now pick up map corrections published to vNAS instead of reusing the first-downloaded copy indefinitely — the freshness check relied on an HTTP method the vNAS server rejects, so an updated taxiway layout never reached the simulation until the on-disk cache was cleared by hand.
- Other cached vNAS data — video maps and ARTCC facility configs — likewise now refreshes when it changes server-side instead of staying pinned to the first copy for the whole session; their in-memory caches previously never re-checked.
- A VFR aircraft cleared for a pattern-exit departure (`CTO MRC`/`MRD`/`MLC`/`MLD`) with no filed cruise altitude and no assigned altitude now climbs to pattern altitude instead of descending straight back into the ground after liftoff.
- An aircraft joining a traffic pattern after crossing midfield (e.g. `ELD`/`ERD` to a runway on the far side, or a cross-runway closed-traffic departure) now re-intercepts the correct downwind track instead of holding a too-close downwind and overshooting the turn to final onto the parallel runway.

## v0.8.9-beta [2026/07/03]

### Highlights
- **Realistic touchdown points** — aircraft now land at a proper aiming point down the runway (light aircraft near the numbers, turboprops in the touchdown zone) instead of right on the threshold.
- **Smoother, realistic taxi turns** — aircraft slow down for corners and turn at a speed-appropriate rate instead of whipping the nose around or braking hard on the far side.
- **Taxi and pushback routing goes direct** — routes to terminal gates and ramp spots no longer loop the wrong way around, even through complex intersections.
- **Arrivals slow to final approach speed at varied distances** — instead of every arrival reducing at the same ~2 NM point, the arrival stream spreads out like the live network.

### Changed
- Pushing an aircraft onto a ramp spot (`PUSH $7A`) now lines it up straight on the marking the way a tug does — reversing past the spot then pulling forward so the nosewheel sits on the mark, ending nose-out toward the parent taxiway ready to taxi. Previously it stopped centered on the spot at an arbitrary heading, jutting a half-fuselage toward the adjacent taxiway. Add `FACE <dir>` to override the facing.
- **Arriving aircraft now vary how far out they slow to final approach speed.** Instead of every arrival reducing to its final approach speed at the same tight ~2 NM from the runway, each aircraft picks its own distance — most settle around 2–3.5 NM, but some slow to final approach speed as far as 5 NM out, reproducing the live-network spread where virtual pilots reduce early and compress the arrival stream. The distance is fixed per aircraft and reproduces the same way in replays.

### Fixed
- A taxi clearance to a terminal gate via named taxiways (e.g. SFO `TAXI B K A @F10`) now routes directly instead of looping the long way around.
- Pushing an aircraft back to a spot or gate (`PUSH $5A`, `PUSH @B13`) now reverses straight there instead of routing onto an adjacent taxiway and back.
- Taxiing via a taxiway through a complex intersection no longer sends the aircraft the wrong way. Previously, e.g. `TAXI C D @NEW1` at Oakland could turn an aircraft the wrong way onto C — away from the parking — looping across a runway before doubling back to the spot; it now heads directly to the destination.
- Aircraft taxiing a lane change across a short cross taxiway between two parallel taxiways (e.g. SFO `A F1 B`) now round the turns smoothly along the taxiway fillets and flow through at a steady low speed — instead of pivoting square at the junction, aligning with the connector, then accelerating and braking hard for the second turn.
- Aircraft no longer accelerate through a taxiway corner and brake hard on the far side; a taxi turn is now held to a safe cornering speed for its radius the whole way around.
- Landing aircraft now touch down at a realistic aiming point down the runway instead of right on the threshold — light single-engine aircraft land near the numbers and turboprops land in the touchdown zone, rather than on the threshold marks. A high or rushed approach that reaches the threshold still too high to land now hands off to the flare/go-around logic instead of continuing straight past the runway and climbing away.
- Aircraft no longer whip their nose around at unrealistically high rates when turning at low taxi speed — ground turn rate is now coupled to how fast the aircraft is actually rolling, so a near-stationary aircraft turns slowly (a 120° turn takes several seconds, not ~2) and jets pivot more ponderously than light aircraft. Aircraft also no longer carry full taxi speed through tight ramp/fillet corners.
- An aircraft taxiing to a ramp parking spot now stops with its nose at the spot marking instead of centered on it, so it no longer juts a half-fuselage toward the adjacent taxiway and slows traffic taxiing past (e.g. SFO's tightly-spaced spot 7 ramp off taxiway A).

## v0.8.8-beta [2026/07/02]

### Highlights
- **Find in flight strips and vTDLS** — press Ctrl+F to search every visible field and jump between matches with F3.
- **Import and export favorite command buttons** — share your favorites as `.yaat-favorites.json` files to hand presets to other controllers.
- **One-step forced visual approach and follow** — `CVAF` / `FOLF` clear a visual approach or a visual follow without a prior "field in sight" / "traffic in sight" report (RPO-only).
- **Visual approaches now require the field in sight** — `CVA` is rejected until the pilot reports the airport with `RFIS`; when following traffic, reporting that traffic in sight is enough.

### Added
- **Forced visual-approach and follow clearances.** `CVAF <rwy>` (`VISUALF`) and `FOLLOWF [callsign]` (`FOLF`) clear a visual approach or a visual follow in one step, without first getting the pilot to report the field or traffic in sight — they fold the `RFISF`/`RTISF` in. Both are RPO-only and rejected in solo training, matching `RFISF`/`RTISF`.
- **Find in the flight-strips and vTDLS windows.** Press **Ctrl+F** to open a find bar; matching entries are highlighted and the view scrolls to the current match. **F3** / **Shift+F3** (or **Enter** / **Shift+Enter** in the find box) jump to the next / previous match, and **Esc** closes it. The search matches every visible field — callsign, route, remarks, beacon code, annotations, SID — not just the callsign. In the flight-strips window it searches the bay you're viewing.
- The flight-strips rack view now sticks to the bottom: when you're scrolled to the bottom and a new strip arrives, the view stays pinned to the bottom so the newest strip stays visible instead of being pushed below the fold. Scrolling up to review older strips leaves the view where you put it.
- Import and export favorite command buttons as `.yaat-favorites.json` files to share them — export all or the current tab, append or replace on import.

### Changed
- **A visual approach (`CVA`) now requires the pilot to have the airport in sight first** (7110.65 §7-4-3) — report it with `RFIS` (or force it with `RFISF`/`CVAF`), otherwise the clearance is rejected with "Field not in sight — issue RFIS first".

  When following traffic (`CVA … FOLLOW`), reporting that traffic in sight is enough (the pilot need not also see the field), and following a **super** is refused. Previously `CVA` was accepted regardless and a missing report only showed up as an advisory in the solo-training report.

### Fixed
- Creating a flight plan to a different airport for a parked aircraft no longer breaks its taxi commands with "Cannot find taxiway … in layout".

## v0.8.7-beta [2026/07/02]

### Added
- Help → About now has an optional **Support the dev on Ko-fi** link, with a note making clear that YAAT is free and donating is entirely optional.

### Fixed
- Requesting a flight strip that already exists prints a duplicate that stacks in the printer, so a lost or late strip can be reprinted.
- Amending a flight plan prints a new revised strip and clears stale printer copies, leaving strips already filed into a bay untouched.

## v0.8.6-beta [2026/07/02]

### Highlights
- **Call for Release (CFR) windows** — release a departure around an assigned Zulu time with the FAA −2/+1 min compliance window, a live countdown badge, and an amber alert if it departs outside it.
- **Per-aircraft command recall** — with an aircraft selected, Up/Down in the command line walk only the commands you sent to that aircraft (plus global ones like `PAUSE`); remembered across restarts.
- **Terminal strip-traffic channel (STRP)** — a new toggle hides flight-strip command echoes and their feedback in one click, with its own customizable color.
- **Re-route a holding or following aircraft** — right-clicking one that's holding in position or following another on the ground now offers Preset/Draw taxi route without resuming its taxi first.

### Added
- **Call for Release (CFR) release-time window.** `CFR <HHMM>` releases the selected departure with the FAA −2/+1 min compliance window around the assigned Zulu time (7110.65 §4-3-4.e.5); bare `CFR` releases immediately, `CFR OFF` clears it, and `CFR CHECK` prints the window status.

  It never blocks a takeoff — if the departure gets airborne outside the window, or is still holding when it expires, YAAT posts an amber instructor warning (plus an aircraft bubble when warning bubbles are on). While a window is active the Aircraft List shows a live `CFR M:SS` countdown badge in the Info column. The window tracks real-world time, so it's unaffected by pausing or scrubbing the timeline.
- Right-clicking an aircraft that is holding in position or following another aircraft on the ground now offers **Preset taxi route** and **Draw taxi route...**, so you can re-route it from its current position without first resuming its taxi. These options were previously available only for parked, actively-taxiing, and holding-short aircraft.
- Command recall (Up/Down arrow in the command line) now filters to the selected aircraft: pressing Up walks through only the commands you sent to that aircraft, plus global commands like `PAUSE`. With no aircraft selected, recall shows every command as before. Recall is remembered per aircraft across restarts.
- The terminal has a new **STRP** channel toggle (alongside CMD/RSP/…) that hides flight-strip command echoes and their feedback in one click, so routine strip traffic no longer buries requests and commands. Strip lines get their own color (customizable under Settings → terminal colors), and Shift+Click solos the channel like the others.

### Fixed
- Undoing a terminal channel solo (Shift+Click to restore) while scrolled to the newest line no longer jumps the terminal to the top — it stays pinned to the bottom. This also applies to any terminal filter change made while scrolled to the bottom.
- Saving Settings no longer resets a customized **vTDLS** terminal color back to its default. The Settings dialog was not loading the saved vTDLS color, so opening Settings and saving overwrote it with the default.
- Pushing an aircraft back from a gate no longer stalls when another aircraft is parked at the adjacent gate. Ground-conflict avoidance treated the parked neighbor as a hazard and pinned the pushback to a stop, forcing the controller to repeatedly issue `BREAK` to inch it out. A pushback now clears an aircraft parked at an adjacent gate on its own, while still stopping if it would actually back into another aircraft.
- A taxi clearance routed through a taxiway whose name ends in **L**, **C**, or **R** (for example `TAXI W B T TC @10` at Oakland, where `TC` is a ramp connector) is no longer rejected as if that taxiway were a runway ("Taxiway T does not reach runway TC"). A trailing token is now treated as a destination runway only when it is an actual runway number, optionally with an L/C/R suffix (e.g. `28R`, `9L`), so taxiway names like `TC` stay in the taxi path.
- Aircraft now honor charted climb restrictions on SID legs defined by a DME distance, such as the Oakland **COAST9**'s "cross the OAK 4 DME between 1400 and 2000". The aircraft levels off at the window's top altitude until it passes the DME point, then resumes the climb. Previously the sim dropped these legs entirely and the aircraft climbed straight through the restriction.
- When one aircraft is stopped ahead of another on a taxiway and the two are merging onto the same lane, giving the lead aircraft its taxi clearance no longer causes the follower behind it to drive forward through it. The trailing aircraft now holds behind the one it is following while the lead proceeds, instead of the two swapping so the follower was released into the stopped lead — a situation that previously required a manual `BREAK` to recover.
- Right-clicking a departure on the ground map or in the aircraft list and choosing **Cleared for takeoff** (or **Line up and wait**) now clears the aircraft instead of failing with "Unrecognized: CTO 28R". These menu items were appending the runway to a command that takes none; they now send the bare clearance, with the runway shown in the menu label only (the aircraft's assigned runway is used automatically).
- A Delete command queued behind a condition (for example auto-delete on hold-short, `ONHS DEL`) now shows a readable name — "Delete aircraft" — in the command feedback and Pending Commands list, instead of the raw `DeleteCommand {}` text. Other commands that could surface the same way when queued behind a condition were given readable names too.
- After a timeline rewind or recording reload, an aircraft established on final still records its landing in the session's approach report and runway spacing stats.
- Sending `EF` (enter final) to an aircraft already on short final for that runway no longer sends it looping outbound to re-enter — it now continues its approach. A pattern-entry or runway switch that can't be flown from short final is rejected ("unable, short final") and the aircraft stays on its current approach instead of touring the airspace.
- When an aircraft reports traffic in sight (after `RTIS`), the RPO/instructor readback now reads `traffic (N456) in sight` instead of `traffic in sight, N456`, which looked like the reporting aircraft was stating its own callsign was N456. The spoken transmission and the solo-student view are unchanged (they never name the traffic's callsign).

## v0.8.5-beta [2026/07/01]

### Fixed
- Typing a bare command such as `TB` (turn base), `TC`, or `TD` no longer selects an aircraft whose callsign merely contains those letters.

  Complete commands now take priority over partial (substring) callsign matches — both when the command is sent (it reaches the selected aircraft instead of being swallowed) and in the autocomplete dropdown, where the command is listed above matching callsigns so Enter and Tab pick it without needing Escape first. An exact callsign match still selects the aircraft.

## v0.8.4-beta [2026/06/29]

### Highlights
- **Coordinate-staged IFR departures start on the ground and taxi** — a "ready to taxi" departure placed at map coordinates with a preset `TAXI` route now follows it instead of flying off on unpause; no more recovering each one by hand.
- **Arrival generators no longer all fire at once on startup** — with several randomized-interval generators, arrivals trickle in across the runways instead of appearing as a simultaneous burst.
- **STARS ATPA in-trail cones stay within their own volume** — cones no longer appear between arrivals in separate ATPA volumes (e.g. Oakland 30 vs 28R), and reduced 2.5 NM spacing applies only inside the volume's final-approach distance.
- **Clearer command rejections** — a command that can't apply in the aircraft's current state (e.g. a ground command issued to an airborne aircraft) now reads plainly instead of showing an internal "no dispatcher arm" diagnostic.

### Fixed
- IFR departures staged at map coordinates at field elevation (with a preset `TAXI` command) now start on the ground and taxi via their preset route, instead of flying off in their spawn heading the moment the simulation is unpaused. Scenarios commonly place "ready to taxi" departures this way rather than at a named parking spot; previously each one had to be recovered by hand — setting its airport, warping it onto a taxiway, and re-issuing the taxi.
- When a scenario has several arrival generators with randomized intervals, they no longer all spawn an arrival on the very first tick of the simulation. The first generator still starts on schedule; each additional one now begins at a random point within its first interval, so the initial arrivals trickle in across the runways instead of appearing as a simultaneous burst at startup.
- A command that can't be applied to an aircraft in its current state now gives a plain rejection message instead of an internal "no dispatcher arm" diagnostic. The most common case — a ground command such as taxi issued to an airborne aircraft — now reads "… requires the aircraft to be on the ground".
- STARS ATPA in-trail cones no longer appear between arrivals that belong to different ATPA volumes (for example one aircraft on final to runway 30 and another to 28R at Oakland, which sit in the separate O30 and O28 volumes). Each arrival is now assigned to a single ATPA volume and only compared against other aircraft in that same volume, instead of being pulled into a neighboring volume whose geometry happened to overlap its final.
- STARS ATPA reduced (2.5 NM) final separation now applies only within the volume's configured final-approach distance (typically 10 NM of the threshold); beyond that distance the required spacing reverts to 3.0 NM. It was previously applied across the whole volume.
- STARS ATPA scratchpad "Ineligible" rules now keep the matched track as a spacing reference for the aircraft behind it (with no cone of its own), instead of removing it from the sequence entirely the way an "Exclude" rule does.

## v0.8.3-beta [2026/06/28]

### Fixed
- On a CRC SAAB SAID surface display, suspending a track now marks it suspended on the display instead of hiding the aircraft, the same as ASDE-X. CRC has fixed the crash that rendering a suspended SAID track used to trigger, so the temporary workaround that hid suspended SAID tracks has been removed.

## v0.8.2-beta [2026/06/27]

### Added
- **"Fly runway heading" (`CTO RH`) now works for IFR departures.** Runway heading used to be a VFR-only takeoff modifier, but it's routinely issued to IFR aircraft too (for example departing off parallels). The aircraft holds runway heading after takeoff and awaits vectors instead of turning onto its SID. `CTO MRH` and `CTO MSO` behave the same way.
- **An IFR aircraft on runway heading (or vectored off its SID) can rejoin its filed SID.** Send it direct to a fix on the SID (`DCT <fix>`), then `CVIA` (climb via): climb via now activates the SID filed in the route and restores its published altitude/speed crossing restrictions, even when no SID was active.
- The radar **Cleared for takeoff** menu now has a default clearance plus a **Fly runway heading** item that works for IFR as well as VFR; **Fly on course** appears only for VFR aircraft, where it's valid.

## v0.8.1-beta [2026/06/26]

### Highlights
- **Non-mentor controllers can join as RPOs** — any signed-in VATSIM controller can now connect; an instructor pulls them into a room to work the position.
- **Your ARTCC is set automatically** — it now comes from your VATSIM/VATUSA profile when you sign in (the ARTCC field is gone from the connect dialog and Settings), and updates on its own if you transfer facilities.
- **One Room Members window** — the separate Members and Students dialogs are now a single window that lists everyone in the room and lets you pull RPOs and CRC students from their lobbies.
- **Sessions reconnect through a server restart** — the client keeps retrying for up to 15 minutes during a deploy, so your session resumes automatically instead of giving up after about 40 seconds.

### Added
- **Non-mentor controllers can now join a session as an RPO.** A deployed server used to admit only mentors and instructors; now any signed-in VATSIM controller can connect, and an instructor pulls them into a room. While waiting, an RPO sees a "waiting for room assignment" screen; once pulled in they work the position like any room member but can't create rooms or load/unload scenarios.

### Changed
- The **Members** and **Students** dialogs are now a single **Room Members** window — it lists everyone in the room (with Kick) alongside a CRC lobby and a YAAT lobby you can pull people from, all in one place.
- Your ARTCC is now filled in automatically from your VATSIM/VATUSA profile when you sign in — the ARTCC field is gone from the connect dialog, the web sign-in pages, and Settings. US controllers get their home ARTCC from VATUSA; everyone else falls back to their VATSIM subdivision. If you transfer facilities it updates on its own within about an hour, no re-sign-in needed.

### Fixed
- With datablock deconfliction on, an aircraft's datablock no longer lingers pinned to the edge of the ground (or radar) display after you pan its symbol out of view. The deconfliction pass was clamping the stray block back inside the viewport every frame, leaving a floating label with no aircraft under it; a symbol panned off-screen now drops its datablock along with the icon.
- The desktop client now keeps trying to reconnect through a full server restart instead of giving up after ~40 seconds. A server deployment is down for roughly 7–10 minutes while it rebuilds, but the client used to abandon reconnection almost immediately and leave you to reconnect by hand; it now retries for up to 15 minutes, so your session resumes automatically when the server comes back.

  The "server restarting" banner also shows a realistic downtime estimate (~10 minutes) instead of a 30-second countdown that implied the server would be right back.
- Suspending a track on a CRC SAAB SAID surface display no longer crashes CRC; the aircraft is hidden and reappears when un-suspended.
- Un-terminating (tagging) a track on a CRC SAAB SAID surface display redisplays it immediately, even when the aircraft is stationary.
- On a CRC ASDE-X display, un-terminating (tagging) or suspending a stationary track now updates immediately instead of waiting for the aircraft to move.

## v0.8.0-beta [2026/06/26]

### Highlights
- **Sign in with VATSIM** — connecting now verifies you through VATSIM in your browser instead of asking for your CID; your name and controller rating come from VATSIM. The vStrips and vTDLS pages sign in the same way.
- **Scenario access follows your verified VATSIM rating** — higher-rating scenarios open automatically based on your rating, and the manual training-access-key field is gone.
- **Deployed servers admit only mentors and instructors** — you can connect with a VATUSA mentor role or a VATSIM Instructor rating (I1/I2/I3+); students connect with CRC as before.
- **Taxiing along a named runway works again** — a clearance like `TAXI 28R G D` back-taxis along the runway, then turns off onto the taxiways.

### Added
- **Sign in with VATSIM.** Connecting to a server now authenticates you through VATSIM Connect in your browser instead of asking you to type your CID — your CID, name, and controller rating come from VATSIM and are verified. Your sign-in is remembered between launches. The vStrips and vTDLS browser pages sign in the same way. After your first sign-in, your ARTCC is pre-filled from your VATSIM subdivision and your operating initials are suggested from your name (both still editable in Settings).

### Changed
- **Scenario access now follows your verified VATSIM rating** instead of a per-ARTCC training key. Scenarios marked Student3 / Controller1 / Instructor1 are available to controllers at or above that rating, and the manual "Training access key" field has been removed.
- **Deployed servers now admit only mentors and instructors.** You can connect if you hold a VATUSA mentor role, or if your VATSIM rating is Instructor (I1/I2/I3) or higher; lower ratings without a mentor role are turned away at connect. Students being trained connect with CRC, which is unaffected.

### Fixed
- Aircraft can taxi **along** a runway named as a segment of a `TAXI` clearance again — e.g. `TAXI 28R G D` taxis along runway 28R's centerline, then turns off onto taxiways G and D (a back-taxi). The recent ground-movement (taxi pathfinder) rewrite regressed this: naming a runway anywhere but the destination was rejected with "Cannot find taxiway 28R in layout."

  The aircraft taxis straight onto the cleared runway (no hold-short at its entry), while a *different* runway the route crosses still holds short, and the readback uses runway phraseology ("taxi … on runway two eight right …", per 7110.65 §3-7-2.a). If the named runway doesn't actually meet the adjacent taxiway, the clearance is rejected with a clear "does not intersect" message instead of detouring.
- A `TAXI` clearance to a parking (`@`) or spot (`$`) destination that hangs off the far end of the final taxiway no longer sends the aircraft the wrong way down that taxiway and then detours the long way back to reach it — another regression from the ground-movement rewrite.

  The final-taxiway junction is now steered toward the destination (as it already was for runway destinations), so e.g. OAK `TAXI G D @NEW1` taxis straight up D to NEW1 instead of looping down C, across E, back over runway 28R, and around via H.

## v0.7.27-beta [2026/06/25]

### Highlights
- **Rewinding the timeline no longer leaves stale STARS ghost tracks** on connected CRC clients — scrubbing back in time used to push phantom tracks that lingered until a CRC reconnect.
- **Live winds aloft above 24,000 ft are now applied** — aircraft cruising in the flight levels under live weather were getting the 24,000 ft wind instead of the real higher-altitude wind.
- **Flight-strip annotations survive a flight-plan amendment** — the lower-right boxes (`9`, `8a`, `8b`) are no longer erased when an aircraft's flight plan is amended.

### Fixed
- Rewinding with the timeline bar no longer leaves stale STARS ghost tracks on connected CRC clients. Scrubbing back in time briefly let the periodic CRC broadcast catch the simulation mid-reconstruction and push tracks for aircraft that weren't present at the rewound time; those phantom tracks lingered on STARS until the controller disconnected CRC and reconnected. The display now stays in sync with the rewound state without a reconnect.
- Live winds aloft above FL240 (the 30,000 / 34,000 / 39,000 ft levels) are now decoded instead of silently dropped. The FAA winds-aloft (FD) bulletin omits the temperature sign at those levels — always-negative aloft — so groups like `257840` arrived as 6 characters and were rejected by the decoder; aircraft cruising in the flight levels under live weather were getting wind clamped to the 24,000 ft layer. Scenario weather was unaffected.
- Flight-strip annotations in the lower-right boxes (`9`, `8a`, `8b`) are no longer erased when the aircraft's flight plan is amended. The strip rebuild that runs on each amendment was truncating those three boxes, and the loss propagated to the CRC/vStrips display.

## v0.7.26-beta [2026/06/23]

### Highlights
- **CRC STARS commands now work from the keyboard, not just by slewing the data block** — accepting, recalling, and initiating handoffs, dropping tracks, toggling conflict-alert inhibit, and the `M`/`Y` multifunction entries (scratchpads, temporary/pilot-reported/amended altitudes, beacon assignment, Mode-C inhibit) all now work by typing the aircraft's callsign.
- **STARS Track Reposition (`TRK RPOS`, F2) now works** — park an aircraft's data block away from its target and slew it back onto the target to re-associate.
- **STARS command rejections now use the real STARS error codes** — `NO TRK` and `ILL TRK`, matching CRC, instead of YAAT's non-standard `TRACK NOT FOUND` / `NOT YOUR TRACK`.
- **Solo training: a departure the scenario clears for takeoff now checks in** after takeoff when it comes under your control, instead of climbing away in silence.

### Fixed
- Accepting a STARS handoff from the keyboard now works in CRC. Pressing the handoff key and Enter while a handoff flashes to you — or typing the aircraft's callsign and the handoff key — now accepts the inbound handoff, instead of being rejected with "TRACK NOT FOUND". (Slewing the data block already worked.) The same keyboard entry also recalls a pending outbound handoff you own, and `<HND OFF> <position> <callsign>` initiates a handoff without slewing.
- More CRC STARS commands now work by keyboard (typing the callsign), not only by slewing the data block — they previously returned "TRACK NOT FOUND":
  - Drop track: `<TERM CNTL>` + callsign drops the named track; `<TERM CNTL>ALL` drops every track you own.
  - Conflict alert: `<CA>K` + callsign toggles CA inhibit for the named track.
- CRC STARS multifunction `M` and `Y` track entries are now honored (both keyboard-with-callsign and slew forms): scratchpad 1 and 2 (set and clear), pilot-reported altitude, temporary altitude, amended filed/requested altitude, assigned beacon code, and Mode-C display inhibit. Previously these multifunction entries were silently ignored.
- CRC STARS Track Reposition (`<TRK RPOS>`, F2) now works. Slewing a tracked aircraft's data block and clicking a screen location parks the data block there as an unsupported data block (owned by you), while the radar target stays on scope as a bare unassociated track at its real position; slewing the parked data block back onto its own target re-associates it. Previously the command was silently ignored.
- CRC STARS command rejections now use the real STARS error codes — `NO TRK` when the referenced track isn't found and `ILL TRK` when you don't own it (or the operation is invalid for that track) — instead of YAAT's non-standard `TRACK NOT FOUND` / `NOT YOUR TRACK`.
- Amending an aircraft's beacon code (via the Flight Plan Editor's beacon field, or a STARS entry) now changes only the *assigned* code, not the code the aircraft is actually squawking. A controller assigns a beacon; the pilot keeps squawking their current code until told to squawk the new one, so the data block correctly shows a beacon mismatch until they comply — instead of the transponder silently snapping to the new code.
- In solo training, a departure cleared for takeoff by the scenario (a runway-spawn aircraft with a `CTO` preset, or one whose hold-for-release you lift and the automated tower then clears) now makes its initial check-in call after takeoff when it comes under your control, instead of climbing away in silence.

  The scripted/automated takeoff clearance was being treated as if you had already been talking to the pilot, which suppressed the check-in. A takeoff clearance you issue yourself while the aircraft is on the ground still does not produce a redundant check-in.

## v0.7.25-beta [2026/06/22]

### Highlights
- **Speed changes on short final no longer cancel the approach** — a speed instruction (`RFAS`, `SPD`, `RNS`, `DSR`, or a Mach assignment) given to an aircraft established within 5 nm of the runway now draws an "unable" and the aircraft stays on the glidepath, instead of tearing down the whole approach.
- **Line-up-and-wait and takeoff clearances no longer occasionally drive off the airport** — fixed an intermittent case where the aircraft taxied straight across the runway instead of pivoting onto the centerline.
- **`EXT` right after a pattern-entry clearance now works** — extending a leg (e.g. `EXT DOWNWIND` right after `ERD`, or a bare `EXT`) before the aircraft reaches the pattern now arms and fires on arrival, instead of being rejected.
- **More realistic pilot radio calls** — heavy/super appended to the callsign, correct check-in altitudes in solo training, "lost sight of" instead of "negative contact", and fixes named when reporting position.

### Fixed
- Extending a pattern leg right after a pattern-entry clearance now works. Issuing `EXT DOWNWIND` (or bare `EXT`) immediately after `ERD` — while the aircraft is still flying toward the pattern — arms the extension so it takes effect when the aircraft reaches the downwind, instead of being rejected with "Extend applies on upwind, crosswind, or downwind". Bare `EXT` extends whichever leg the entry leads onto (downwind after `ERD`/`ELD`, crosswind after `ERC`/`ELC`).
- An aircraft told to line up and wait, or cleared for takeoff, no longer occasionally taxis straight across the runway and off the airport instead of turning onto the centerline. When the line-up maneuver crossed perpendicular to the runway, the spot at which it should pivot onto the centerline could fall between two simulation steps and be skipped, so the aircraft kept going. This was intermittent — it hit roughly 1 in 10 departures with no obvious trigger.
- Aircraft checking in with the student after a handoff (solo training) now report their altitude correctly.

  The altitude is rounded to the nearest hundred feet and uses flight-level form above 18,000 ft, and the vertical state is spoken properly: an arrival descending via a STAR now checks in "leaving FL253, descending via the [arrival]" and a climbing departure "leaving … climbing …" / "climbing via the [SID]", instead of always saying "level" at an unrounded altitude (e.g. "level 25331"). Check-in transmissions also now include the aircraft's callsign in the displayed text.
- In solo training mode, handoffs to the student's own position are no longer auto-accepted — the student accepts them by hand, as in a real session. Handoffs between the automated (AI) positions still auto-accept, never faster than 3 seconds, so background traffic keeps flowing even when auto-accept is switched off.
- Stacking several `CFIX` crossing restrictions on one aircraft no longer logs spurious "queue cleared (lost: …)" warnings; every restriction was always applied and flown.
- On a routeless (vectored) aircraft, a chain of `CFIX` commands builds the crossing profile in the order issued.
- Pilots flying heavy or super aircraft now identify themselves with "heavy"/"super" after the callsign (e.g. "American Twenty-Two heavy") in their radio calls and readbacks, matching standard phraseology.
- The "with information [letter]" a pilot states on check-in now follows the field's ATIS: the letter comes from a single scenario value (Alpha by default) and the phrase is dropped entirely when the primary field has no ATIS, instead of always being spoken as "Alpha".
- When a pilot loses sight of the field or of traffic they were following, they now say "lost sight of …" instead of "negative contact …" — the latter is the phrase for traffic never acquired, not for losing a visual already established.
- Pilots no longer echo "caution wake turbulence" when reading back a takeoff or landing clearance — it is a controller advisory, not a pilot readback item. The advisory still appears on the controller's issued command.
- A pilot's fix-passage report now uses the fix's friendly name spoken aloud and its display name in text (e.g. "passing Lake Chabot") instead of the raw fix code ("passing VPCBT").
- An arriving pilot's reminder when no approach has been issued is now a brief "request approach assignment" prompt instead of the invented "N miles to land runway X" — the pilot names neither runway nor approach type, which the controller assigns for the airport's current configuration.
- A departing pilot's ready-to-taxi call now states its operation and destination ("IFR to San Francisco, ready to taxi") when a destination is filed.
- A pilot's go-around call no longer speaks the internal reason aloud (e.g. "(no landing clearance)"); the reason stays in the controller-facing text only. The spoken call is the standard "going around."
- A VFR pilot requesting closed traffic now states its altitude rounded to the nearest hundred feet, instead of an exact figure.
- When a pilot reports traffic in sight, or breaks off following traffic (lost sight of it, can't keep up, can't maintain separation, sequencing tight, S-turning for spacing), they no longer speak the other aircraft's callsign — a pilot identifies traffic from the controller's position/type call, not by callsign.

  The spoken call and the solo student's view now read "traffic in sight", "lost sight of the traffic", "unable to maintain separation, breaking off the follow", and so on; the other aircraft's callsign still appears in the RPO/instructor view as a diagnostic of which traffic was meant.
- The RPO pilot-speech panel no longer shows an internal "[CALLSIGN]" prefix on traffic/field-in-sight and follow break-off transmissions.
- Datablock deconfliction (the **DCNF** auto-declutter) now fully separates tightly-packed labels and keeps them in order.

  In Snap mode it lengthens a label's leader line when the eight compass directions at the normal distance can't clear the overlap, instead of leaving labels on top of each other; and in both Snap and Free modes the repositioned labels keep the same left-to-right / top-to-bottom order as the aircraft they belong to, instead of crossing over. Applies to both the radar and ground views.
- A speed instruction (`RFAS`, `SPD`, `RNS`, `DSR`, or a Mach assignment) issued to an aircraft already established on final approach within 5 nm of the runway no longer cancels the approach. The pilot now replies "unable" and stays on the glidepath, instead of the whole approach being torn down — which left the aircraft levelling off and forced you to re-clear it to land.
- The warning shown when a command does cancel an instrument approach now reads "approach to RWY XX" instead of mislabelling it "pattern to RWY XX" (a label reserved for VFR closed traffic).

## v0.7.24-beta [2026/06/22]

### Fixed
- Scenario auto-handoffs between automated control positions now work. A preset such as `AT SERFR HO 2B` on an aircraft owned by an autocontroller — for example background traffic being handed from Center to the approach controller — silently failed instead of starting the handoff. The handoff is now initiated and the receiving automated position accepts it, the same way the autotrack-driven handoffs already did.
- Center-to-TRACON handoff targets written with a facility prefix now resolve. A handoff to a neighboring TRACON position can be named by its single-character facility prefix plus TCP code (e.g. `Q2B` for NorCal's Boulder sector), matching how the target appears in ERAM, in addition to the bare TCP code (`2B`).

## v0.7.23-beta [2026/06/22]

### Highlights
- **Ctrl+F8 toggles the radar DCB** — hide the Display Control Bar to give the scope more room; remembered between sessions.
- **Local scenarios flagged in Load Recent** — recent scenarios loaded from a file now show a **(Local)** prefix, distinguishing them from vNAS ARTCC catalog entries.
- **Push-to-talk no longer intermittently drops commands** — releasing PTT just as an aircraft spawned or was removed, or pressing it before startup finished loading, could abort recognition.
- **vNAS scenario edits apply immediately** — reloading a scenario from the ARTCC catalog now picks up edits right away, instead of being stuck on a cached copy for up to 24 hours.

### Added
- Radar view: **Ctrl+F8** toggles the DCB (Display Control Bar), hiding it to give the scope more room. Matches CRC's DCB toggle; the state is remembered between sessions.
- The **Load Recent Scenario** menu now marks entries loaded from a local file with a **(Local)** prefix, so it's clear at a glance which recent scenarios came from a file versus the vNAS ARTCC catalog.

### Fixed
- Push-to-talk voice commands no longer intermittently fail to produce a command. Releasing PTT at the moment an aircraft spawned or was removed — or pressing PTT before navigation data finished loading at startup — could abort speech recognition before it issued anything.
- Edits made to a scenario in vNAS now take effect immediately when you reload the scenario from the ARTCC catalog. The server previously cached each scenario's contents for up to 24 hours, so changes to an existing scenario would not appear until that cache expired or the server was restarted.

## v0.7.22-beta [2026/06/20]

### Highlights
- **Immediate takeoff** — append `IMM` (or `WD`/`ND`) to `CTO` for a brisk taxi onto the runway and a rolling start, to fit a departure in ahead of an arrival; `LUAW WD` is the line-up-and-wait equivalent (still holds at the centerline).
- **Pre-arm a pattern-leg extension** — issue `EXT CROSSWIND` / `EXT DOWNWIND` before the aircraft reaches that leg and it extends automatically on arrival; `MNA` cancels a pending pre-arm.
- **360s and S-turns on final no longer land short** — an aircraft given `L360`/`R360` or `MLS`/`MRS` on final now re-intercepts the approach and touches down on the runway, instead of descending to the ground well before the threshold.

### Added
- `EXT CROSSWIND` / `EXT DOWNWIND` can be issued before the aircraft reaches that leg (e.g. while still on upwind) to pre-arm the extension, which then fires automatically on arrival; `MNA` cancels a pending pre-arm.
- Cleared for **immediate** takeoff — append `IMM` (or the interchangeable `WD`/`ND`) to `CTO`, e.g. `CTO IMM` or `CTO RT270 IMM`. The aircraft taxis briskly onto the runway and begins its takeoff roll without stopping at the centerline, to fit a departure in ahead of an arrival. The same suffix on `LUAW` (`LUAW WD`) gives a "line up and wait, without delay" — a brisk taxi onto the runway that still stops and holds at the centerline. Super and Heavy aircraft still make a standing-start takeoff.

### Fixed
- An aircraft told to fly a 360 (`L360`/`R360`) or make S-turns (`MLS`/`MRS`) on final for spacing no longer abandons the approach and lands far short of the runway. It now re-intercepts the final approach after the maneuver and touches down on the runway — previously it descended straight to the ground from wherever the maneuver ended, touching down well before the threshold and rolling up to "exit" onto a taxiway at the approach end (e.g. Bravo at KOAK runway 28L).

## v0.7.21-beta [2026/06/19]

### Highlights
- **New `REPORT` command** — have an aircraft call out an event when it happens: a pattern leg (`REPORT BASE`/`FINAL`, repeats each circuit), a distance on final (`REPORT 5 FINAL`), or a fix (`REPORT SUNOL`). Cancel with `REPORT OFF` or the radar right-click menu.
- **Speech bubbles can stay on screen until clicked** — an opt-in alternative to the timed auto-dismiss, for both pilot/SAY and WARN bubbles.
- **Recordings and bug reports record their build version** — both the client and server simulation version, so a report can be matched against the build that produced it.
- **`FOLLOW` no longer overflies much-slower traffic** — the follower slows to stay behind, and when it genuinely can't keep spacing it reports "unable to maintain separation" and goes around instead of ending up on top of the aircraft it was told to follow.

### Added
- New `REPORT` command has an aircraft report an event when it happens — `REPORT BASE`/`FINAL` (repeats each circuit), `REPORT 5 FINAL`, or `REPORT SUNOL` — cancellable with `REPORT OFF [leg]` and on the radar right-click menu.
- Recordings and bug report bundles now record the version they were captured with — both your client's version and the server's simulation version — so a report can be matched against the build that produced it.
- Speech bubbles can now stay on screen until clicked to dismiss — an opt-in alternative to the timed auto-dismiss, covering both SAY/pilot and WARN bubbles.

### Fixed
- An aircraft told to taxi while still rolling out from landing (e.g. `TAXI G D J` right after touchdown) no longer calls "holding short" of — and stops at — the runway it just landed on. The taxi clearance now treats rolling off the landing runway as clearing it, not as a runway crossing to hold for. Crossings of any other runway later on the route still require a separate clearance.
- Turning speech bubbles on or off now updates the Ground view immediately, matching the Radar view, instead of only after the Ground view is reopened.
- `TC` (turn crosswind) issued during the initial climb after a closed-traffic or pattern-exit departure now turns the aircraft crosswind early, at ~400 ft AGL.
- A departure lining up from a taxiway that meets the runway at a steep angle (e.g. Bravo onto Oakland's 28R) now turns onto the centerline instead of taxiing to the runway end and doubling back.
- An aircraft taxiing off a runway onto a taxiway that bends sharply near the runway (e.g. OAK runway 28R onto taxiway G) now rounds the bend instead of circling it before continuing.
- During recording playback, the timeline clock and slider now advance continuously while playing, instead of freezing until you pause or unpause. Because the displayed time was stale, the +15/−15 skip buttons (and dragging the timeline) computed their target from the wrong time, so returning to "the same" timestamp could land on a different aircraft position each time — these are now consistent.
- An aircraft that has just landed no longer lingers as a coasting track on the controller's CRC STARS (or ERAM) radar scope. Its terminal-radar track is now dropped the moment it touches down and moves to the surface display, instead of coasting — which, at faster simulation rates, could leave a stale "coast" target sitting on the aircraft for up to a minute while it taxied.
- A point-out to a sector that is combined into another position no longer gets stuck. Previously the controller working the combined position could not accept it, leaving the target flashing in point-out status indefinitely. The point-out is now directed to whoever is working that combined position, so they can acknowledge it.
- An aircraft told to `FOLLOW` much-slower traffic to the same runway (e.g. a faster single told to follow a Cessna 152) no longer overtakes it and ends up directly on top.

  The follower now slows to stay behind where it can, and when it genuinely cannot keep spacing — its approach speed is simply faster than the traffic's — it reports "unable to maintain separation" and goes around instead of overflying the aircraft it was told to follow. Followers also no longer speed up to chase a lead that is too far ahead (they extend the downwind instead).
- An aircraft flying a VFR traffic pattern (closed traffic / touch-and-goes) now turns crosswind at the departure end of the runway and flies the runway's published pattern altitude on every circuit, instead of stretching a long upwind out toward the parallel runway — most visible at a smaller specified pattern such as KOAK runway 28L.

## v0.7.20-beta [2026/06/17]

### Fixed
- An aircraft taxiing or holding short on the ground no longer appears on the controller's CRC STARS (or ERAM) radar scope. Aircraft on the airport surface now stay on the surface display (ASDE-X / SAAB SAID) until they are airborne, matching real terminal radar.

## v0.7.19-beta [2026/06/17]

### Fixed
- Manually consolidating a position into one TCP while a position below it in the hierarchy is consolidated into a different TCP no longer shows the lower position consolidated under both owners at once on the STARS scope. The nested position now follows only its own consolidation.
- An aircraft sent around (`GA`) and then given a heading (`FH`) during the missed-approach climb now holds the published missed-approach altitude, instead of reverting to the altitude it was last cleared to for the approach — which could leave it leveling off too low or climbing past the missed-approach altitude.
- Saying "expedite" after an altitude over voice (e.g. "climb and maintain five thousand, expedite") no longer drops the word and mangles the altitude into a bogus runway. Speech recognition was mistaking long words that end in a runway-suffix sound ("expedite", "tonight") for a "left"/"right"/"center" runway designator.

## v0.7.18-beta [2026/06/15]

### Highlights
- **Bug reports capture the server side automatically** — a bug report bundle now embeds your session's server log even on a remote server, anonymized to your training room.
- **Deleting an aircraft no longer risks crashing a trainee's CRC** — removing an aircraft that was on a CRC ASDE-X or SAAB SAID surface display no longer leaves an orphaned, clickable target that could crash CRC.
- **Departures keep climbing after a heading** — a heading given just after takeoff (`FH`) no longer cancels the climb, so the aircraft continues to its assigned altitude.
- **Hold-short on the taxi route crosses fully** — an aircraft told to hold short of a runway on the taxiway it is taxiing now crosses completely and stops clear when cleared, instead of stopping on the runway.

### Added
- Bug report bundles now embed your session's server log even when connected to a remote server, scoped to your training room with participants (CIDs, names, initials) anonymized.

### Fixed
- The per-airport wind readout in the Radar and Ground weather overlays now ends in `KT` (e.g. `23005KT`, `36008G18KT`, `00000KT`), matching standard METAR notation and the wind already shown elsewhere in the app.
- Variable-direction wind in the Radar and Ground weather overlays now shows the `VRB` token (e.g. `VRB04KT`) instead of dropping the direction and showing only the speed.
- The flashing red `NoLndgClnc` datablock warning now clears when an aircraft on final without a landing clearance is sent around with `GA` — instead of continuing to flash after the go-around. It also clears whenever the aircraft is otherwise taken off the approach.
- Deleting an aircraft (`DEL`) while it was on a CRC ASDE-X or SAAB SAID surface display no longer leaves a clickable, orphaned surface target that could crash the controller's CRC when clicked. The track still coasts for 45 seconds (or drops at its destination field), but its radar target is removed the moment the aircraft is deleted.
- Fix-name suggestions — the `AT` / `DCT` autocomplete dropdown and the radar right-click **Cross fix** / **Depart fix** / **Direct to** menus — now list the aircraft's current navigation route first, then its filed route, and put the destination airport ahead of the departure airport (an aircraft is unlikely to be turned back toward where it departed).
- Typing a callsign before an `AT <fix>` condition (e.g. `N428KK AT …`) now draws the fix suggestions from that aircraft's route instead of whichever aircraft is selected on the radar, so the fix it's flying direct to actually appears in the dropdown.
- A `DCT` (proceed direct) issued after a relative turn (`RELR` / `RELL` / `RT` / `LT`) now turns the shortest way to the fix. Previously the relative turn's forced direction carried over into the direct-to, so the aircraft kept turning the long way around instead of proceeding direct, and a follow-up `DCT` couldn't recover it without first breaking the turn with a heading command.
- A departing aircraft given a heading (`FH`) just after takeoff keeps climbing to its assigned altitude instead of leveling off a few hundred feet up. The heading instruction no longer cancels the climb clearance.
- An aircraft told to hold short of a runway that lies on the single taxiway it is taxiing (e.g. `TAXI J HS 28R`, where Juliet crosses 28R) now crosses the runway completely and stops just clear on the far side when cleared to `CROSS`, instead of stopping partway across — on the runway — and having to be re-issued a taxi instruction.
- A `TAXI` command with a turn-direction hint (e.g. `TAXI >J` or `TAXI <J`) now echoes the turn in the controller response — "Taxi via right on J" / "left on J" — matching the pilot's spoken readback, instead of dropping it from the response.

## v0.7.17-beta [2026/06/14]

### Highlights
- **Friendly waypoint names in responses and readbacks** — commands, pilot readbacks, and `AT <fix>` conditions now show a named reporting point's plain-language name next to its identifier (e.g. "Cross LAKE CHABOT (VPCBT) at 3,000").
- **Pilots speak a navaid's real facility type** — "Mendocino VORTAC", an NDB, or a TACAN, instead of always saying "VOR".
- **CRC surface displays no longer risk a dropped connection** — opening an ASDE-X or SAAB SAID display (or its Safety Logic alerts) no longer hits a server-side race that could drop the connection.

### Added
- Commands that reference a named visual reporting point or landmark — fixes with a friendly name in the per-ARTCC data, like `VPCBT` ("Lake Chabot") or `OAK30NUM` ("Oakland Runway 30 Numbers") — now show that name alongside the identifier in command responses, pilot readbacks, and `AT <fix>` conditions (e.g. "Cross LAKE CHABOT (VPCBT) at 3,000"). Plain fixes are unchanged.

### Fixed
- Pilot speech and position reports speak a navaid's real facility type — "Mendocino VORTAC", an NDB, a TACAN — instead of always saying "VOR".
- `HFIXL` / `HFIXR` hold-at-fix responses read "left/right 360s", matching `HPPL` / `HPPR` and standard 360 phraseology.
- A CRC client subscribing to the ASDE-X or SAAB SAID surface display — or its Safety Logic alerts — no longer risks a dropped connection from a server-side race between the subscription and the per-tick surface-track coast and alert updates.

## v0.7.16-beta [2026/06/13]

### Highlights
- **Crosswind and downwind departures fly the real pattern** — `CTO MRC` / `MRD` / `MLC` / `MLD` now fly the actual traffic pattern (upwind → crosswind → downwind), so `EXT` extends a leg for spacing instead of being rejected.
- **Radar-vectors SIDs keep working when the FAA cycle drops a procedure** — an aircraft cleared for takeoff on a procedure missing from the current CIFP (like the NIMITZ off Oakland) again flies its published initial heading, recovered from a recently cached cycle.
- **Closed-traffic takeoffs survive a rewind or reconnect** — a `CTO MRT` / `MLT` clearance issued while the aircraft is still taxiing no longer reverts to a straight-out departure.

### Fixed
- A `CTOPP` present-position departure now holds the helicopter over its spot during the vertical liftoff instead of drifting it forward before climbing out.
- **Crosswind and downwind departures (`CTO MRC` / `CTO MRD` / `MLC` / `MLD`) now fly the actual traffic pattern** — upwind, then crosswind, then downwind for a downwind departure — climbing out continuously, so `EXT` / `EXT UPWIND` can extend a leg for spacing instead of being rejected with "Extend applies on upwind, crosswind, or downwind".
- A closed-traffic takeoff clearance (`CTO MRT` / `MLT`) issued while an aircraft is still taxiing now survives a rewind or reconnect instead of reverting to a straight-out departure.
- An aircraft cleared for takeoff (`CTO`) on a radar-vectors SID whose coded data is missing from the current FAA CIFP — whether the procedure is still charted (like the NIMITZ departure at Oakland) or was retired — again flies the procedure's published initial heading (e.g. the charted right turn to 315°) instead of holding runway heading and waiting to be vectored.

  YAAT now recovers the procedure's coded legs from a recently cached AIRAC cycle and posts a terminal note when it does, so you can verify the heading against current charts. The same recovery applies to STARs and approaches whose CIFP data is missing.

## v0.7.15-beta [2026/06/12]

### Highlights
- **Datablock deconfliction** — the new **DCNF** button on the Radar and Ground views automatically spreads apart overlapping aircraft labels so they stay readable in busy traffic (a runway queue, a gate cluster, a downwind line).
- **Active-position selector** — a dropdown in the command bar shows which controller position you're working as and lets you switch with a click, instead of typing `AS [position]`.
- **Scope markers** — pin a fix, NAVAID, or any radar point with `.ff`/`.marker`/`.markers` or a right-click "Pin marker here"; clear them with `.nomarkers`.
- **ASDE-X Safety Logic alerts** — CRC's ASDE-X surface display now flags runway incursions: closed-runway, occupied-runway, taxi-onto-active-runway, and taxiway landings.

### Added
- Pin fixes, NAVAIDs, or any radar point with `.ff`/`.marker`/`.markers` or a right-click "Pin marker here"; `.nomarkers` clears them.
- **Datablock deconfliction on the Radar and Ground views** — an opt-in mode that automatically moves overlapping aircraft datablocks apart so labels stay readable in busy traffic (a runway queue, a gate cluster, a downwind line).

  The new **DCNF** button (on the Radar DCB, next to MVA, and on the Ground filter bar) cycles each view independently through three settings: off, **Snap** (each label snaps to one of eight leader directions, like a real scope), and **Free-form** (labels slide freely until separated).

  Datablocks you have dragged by hand stay put and the rest route around them; right-click a dragged label and choose "Reset datablock position" to hand it back to automatic placement. The choice is remembered per view across sessions.
- **Active-position selector in the terminal input bar** — a dropdown to the left of the command box shows the TCP you are currently operating as (the scenario's primary position by default) and lists the other online controllers' positions. Pick one to switch to it (the same as running `AS [TCP]`). The indicator follows whenever you change position with a standalone `AS [TCP]`, and stays put for a one-shot `AS [TCP] [command]`, so you can always see who you are acting as.

### Fixed
- CRC ASDE-X now raises Safety Logic alerts for closed-runway, occupied-runway, taxi-onto-active-runway, and taxiway-landing incursions.
- ASDE-X and SAID surface tracks coast for 45 seconds when an aircraft disconnects, or drop at their destination field.
- ASDE-X and SAID targets now draw position-history trails.
- The SAAB SAID surface display now shows traffic up to 2,500 ft AGL, including at high-elevation airports.
- Clicking a radar datablock that shows an assigned-to or handoff indicator no longer misses near its right edge, and the selection box no longer flickers with the handoff flash.
- Clicking an airborne aircraft's datablock on the Ground view no longer misses on its altitude line.
- **`TRACK [position]` now claims the track for the named position** — with an aircraft selected, typing `TRACK 3Y` (or any sector's TCP) now tracks it under that position, the way the command's hint advertises, instead of silently tracking it under your own active position. It is a one-shot equivalent of `AS 3Y TRACK` and does not change your persistent active position.

## v0.7.14-beta [2026/06/12]

### Fixed
- Ground "draw taxi route" → "Copy to command input" pastes a readable, editable command pinned to your drawn endpoint, so the aircraft taxis exactly what you drew.

## v0.7.13-beta [2026/06/11]

### Highlights
- Force a landing with `CLANDF` — make an aircraft land even when it would normally go around (too high, too fast, off centerline, or no landing clearance). Also a "Force landing" right-click item; cancel with `GA` or `CLC`.
- The ground "draw taxi route" tool now taxis the exact route you drew, instead of cutting to a parallel taxiway or skipping the turn into a parking stand.
- A runway-exit preference (`EL` / `ER` / `EXIT`) now survives a rewind or reconnect, so the aircraft still exits where you assigned it.
- The MVA datablock tint no longer flags an aircraft established on an approach (which descends below the MVA by design).

### Added
- **Force a landing with `CLANDF`** — a new RPO/instructor command (also a "Force landing" right-click menu item on the radar, ground, and aircraft-list views) that makes an aircraft land even when it would otherwise go around.

  It clears the aircraft to land and drives it down onto the runway no matter how high, fast, or off-centerline the approach is, suppressing the automatic go-around (unstable approach, too high at the missed-approach point, or no landing clearance). Call it back off with `GA` or by cancelling the landing clearance (`CLC`). Not available in solo training.

### Fixed
- A runway-exit preference (`EL` / `ER` / `EXIT <taxiway>`) now survives a rewind or reconnect instead of being dropped, so the aircraft still exits where you assigned it.
- The MVA datablock tint no longer flags an aircraft established on an approach, which the procedure descends below the MVA by design.
- **The ground "draw taxi route" tool now taxis the exact route you drew** — previously it could send the aircraft down a parallel taxiway (you drew V, it taxied U) or skip the turn into a parking stand and continue straight ahead, because only the waypoints you clicked were committed and the simulator re-routed between them.

  The tool now commits the full drawn path, so the aircraft follows it faithfully; ending a drawn route inside a parking stand or spot now taxis the aircraft in and parks it.

## v0.7.12-beta [2026/06/11]

### Added
- **Favorite video maps on the Radar view** — right-click any map in the MAP list to mark it a favorite for the whole ARTCC, for the scenario's primary airport, or for just this scenario. Favorited maps show a ★ and sort to the top of the list so the handful you actually use are always within reach, instead of hunting through dozens of maps every session.

  Favorites only pin and sort — they do not turn maps on by themselves — and are remembered across sessions, so a map favorited for an ARTCC stays starred in every scenario in that ARTCC.
- **Minimum Vectoring Altitude (MVA) awareness on the Radar view** — YAAT now knows the FAA-charted MVA for every facility the FAA publishes (148 TRACONs and centers nationwide) and surfaces it three ways.

  An airborne IFR aircraft's datablock altitude is drawn red when it is below the MVA for its position and amber when within 100 ft of it (both the STARS datablock and the EuroScope tag); holding Ctrl while moving the cursor shows the MVA floor and sector under the pointer; and right-clicking empty map space lists the MVA at that point.

  VFR aircraft (MSAW-inhibited by default) and positions outside charted coverage show no indicator. The datablock tint defaults on for Approach/Center scenarios and off for Ground/Tower (configurable per position type in Settings → Display → Overlays), and can be toggled live with the new MVA button on the Radar DCB. (7110.65 §5-6-1.)

## v0.7.11-beta [2026/06/10]

### Highlights
- The `NoLndgClnc` warning flashes earlier — an aircraft on a visual final without a landing clearance flashes the red datablock line from 2 nm out instead of 1 nm.
- The Ground view keeps a departing or arriving aircraft in sight up to the cloud ceiling (or 6,000 ft in clear skies), like the view from the tower, instead of dropping it at a fixed 4,000 ft.
- Flight plans created in CRC's Flight Plan Editor now get a beacon code, and the recycle-beacon button works.
- Chat messages no longer pop up command autocomplete — a line starting with `'`, `/`, or `>` won't trigger a suggestion list.

### Changed
- **The `NoLndgClnc` radar warning flashes earlier** — an aircraft on a visual final without a landing clearance now flashes the red `NoLndgClnc` datablock line from 2 nm out instead of 1 nm, while the AI pilot still calls "short final" at 1 nm as before. Aircraft on an instrument approach are unchanged (already flashing ~3.8 nm out).
- **The Ground view keeps an aircraft in sight up to the cloud ceiling or 6,000 ft** — like looking out the tower window, a departing or arriving aircraft now stays on the Ground view until it climbs through the reported cloud ceiling (or 6,000 ft above the field when the sky is clear), instead of dropping off at a fixed 4,000 ft. It still only shows traffic within 10 nm of the field.

### Fixed
- **Flight plans created in CRC's Flight Plan Editor now get a beacon code** — a discrete VFR or IFR squawk, and the recycle-beacon button works. (7110.65 §5-2-7.1.)
- **Chat messages no longer trigger command autocomplete** — when the command line starts with a chat prefix (`'`, `/`, or `>`), the autocomplete and signature-help popups stay closed, so chat text that happens to read like a command no longer pops a suggestion list.
- **Creating a vStrips strip focuses its first field** — new half-strips, separators, and blank strips drop your cursor into the first editable field so you can type immediately.
- **A departure no longer flickers off the Ground view at rotation** — a pre-tagged (autotrack) departure used to vanish from the Ground view for a couple of seconds the moment it lifted off, reappearing once it climbed through about 100 ft; it now stays in view continuously through liftoff.
- **The Radar view no longer shows a departure before its altitude reads `001`** — an airborne departure now appears on YAAT's Radar view only once its displayed altitude reaches `001` (about 100 ft above the field, adjusted for field elevation), matching when CRC STARS begins the track, instead of popping up the instant the wheels leave the ground.

## v0.7.10-beta [2026/06/09]

### Highlights
- Spawn an arrival already established on a STAR — `ADD I H J TBARR.TBARR4.34R` drops an IFR aircraft onto the arrival at a named waypoint, descending via the procedure, with no need to spawn far out and edit a flight plan.
- Departures and go-arounds can be assigned a speed near the field again — the "no speed inside 5 nm final" rule no longer blocks a climbing departure or go-around.
- VFR aircraft told to FOLLOW now trail behind their traffic instead of pointing straight at the lead and closing, opening the gap with a shallow S-turn when they get too close.
- The Cirrus Vision Jet (SF50) climbs and cruises at realistic speeds — ~170 knots in the climb and ~300 knots in cruise, instead of a generic 250-knot jet climb.

### Added
- **Spawn an aircraft already established on an arrival (STAR)** — the `ADD` command has a new variant, `ADD I {wt} {eng} {waypoint}.{star}[.{runway}] [altitude] [SP{speed}] [LVL] [airport]` (e.g. `ADD I H J TBARR.TBARR4.34R 230`), that drops in an IFR aircraft already on the arrival at the named waypoint. By default it descends via the STAR's published crossings from its current altitude; add `LVL` to hold the altitude until you issue `DVIA`.

  The altitude is optional (a realistic establishment altitude is computed from the STAR profile if omitted), as are the runway transition, the speed (`SP###`), and the destination airport for multi-airport STARs (defaults to the primary scenario airport). Lets instructors inject arrivals without spawning far out and editing a flight plan. (#197)
- **`SPEEDF` — force a speed inside 5 nm final** — a new speed command that assigns a maintain-speed even when an arrival is inside the 5 nm final-approach gate where a normal `SPD` is refused (e.g. military or compression scenarios). It accepts `+`/`-` floor/ceiling like `SPD` (`SPEEDF 180`, `SPEEDF 170+`) and, unlike the `SPDN`/`SPEEDN` teleport, eases the aircraft to the speed via normal physics. Aliases: `SPDF`, `SLF`.
- **Per-type aircraft performance can be corrected by contributors** — a new overrides file lets a contributor fix how a specific aircraft type climbs, descends, and approaches when the built-in estimate is wrong; the corrected values are authoritative. See `docs/aircraft-performance.md`.

### Changed
- **VFR follow flies a trail instead of chasing the lead** — A VFR aircraft told to `FOLLOW` traffic now settles into a trail behind it and tracks parallel to the lead's path, rather than pointing its nose straight at the other aircraft and continuously closing.

  It uses lateral course as a spacing tool, not just speed: it eases into position when well behind, and when it gets too close while already at approach speed it makes a shallow S-turn to open the gap. On final more than 5 nm out, a follower that has caught up too close behind its traffic makes one shallow S-turn for spacing and reports it; inside 5 nm it stays committed to the approach as before. (AIM §5-5-12, §4-3-5.)

### Fixed
- **Departures and go-arounds can be assigned a speed near the airport again** — the 7110.65 "no speed inside 5 nm final" rule was being applied to any aircraft within 5 nm of its runway, so a departing aircraft (a Vision Jet climbing out at 160–180 kt, for example) or an aircraft going around had its `SPD` commands rejected and any assigned speed silently dropped a moment later.

  The restriction now applies only to aircraft actually inbound on an arrival approach; departures, go-arounds, and missed approaches keep their assigned speed. (Reported on Discord; 7110.65 §5-7-1.b.4 / §5-7-3.4.)
- **An arrival slowed near the airport no longer speeds back up at 5 nm** — when an aircraft assigned a speed (or told to reduce to final approach speed) reaches the 5 nm final where the controller can no longer adjust it, it now holds that speed or eases down to its approach speed instead of re-accelerating toward its normal descent speed. (7110.65 §5-7-1.b.4 / §5-7-1.d.)
- **The Cirrus Vision Jet (SF50) climbs and cruises at realistic speeds** — with no performance profile it was using the generic jet default and climbing at 250 kt; it now climbs ~170 KIAS and cruises ~300 KTAS with a 31,000 ft ceiling.
- **Interfacility handoffs from CRC are now recognized as handoffs** — when a controller hands a track to an adjacent terminal facility in CRC STARS using the triangle/delta entry (the `` ` ``/tilde key, e.g. `Δ3` to Fresno, `Δ31H` to Fresno's Chandler sector, `Δ11N` to Travis North), YAAT now initiates the handoff to that facility instead of storing the code as the aircraft's primary scratchpad.

  The handoff-number → facility/sector mapping is read from the ARTCC configuration's STARS handoff IDs, so it follows each facility's real adaptation. A delta entry that doesn't match a configured handoff code is rejected (`ILL POS`) rather than written to the scratchpad.

## v0.7.9-beta [2026/06/09]

### Added
- **SAAB SAID surface display** support for CRC 2.17 — a CRC client connected to a YAAT training room can now open a SAID display at a SAID-configured airport and see live surface targets and tracks, edit data-block fields (callsign, beacon, category, type, fix, scratchpads), tag / terminate / suspend tracks, and place restricted-area / closed-area / text temporary-data overlays and presets, exactly the way ASDE-X already works.

  SAID display state survives scenario reload and session checkpoints and is wiped when a scenario unloads. (CRC 2.17 introduced SAID alongside ASDE-X; YAAT now emits the four SAID topics so the new display renders against a training room.)

### Fixed
- On CRC's **ASDE-X** display, surface targets and tracks now show their **ground speed** — the velocity/predictor vector and the data-block speed field were drawing zero-length and `00` because the server left the ASDE-X ground-speed field unset. (A latent gap since ASDE-X support shipped, surfaced while adding SAID.)

## v0.7.8-beta [2026/06/08]

### Highlights
- A point-out you send now shows the recipient's sector as `3E*` on the data block — outstanding outgoing point-outs are visible at a glance.
- A point-out the student accepts on CRC stays yellow until they clear it, instead of turning green the moment it's accepted.
- Accepting a handoff with `ACCEPT` keeps the previous controller's data block white until they slew it, matching STARS.
- `ONHO` instructions now fire when a handoff is accepted by the auto-accept timer or accept-all, not just a manual accept.

### Added
- The instructor **Radar View** now marks a pending point-out the student sent to another position with the recipient's sector and an asterisk — e.g. `3E*` — on the owner/scratchpad data block line, so you can see at a glance which tracks have an outstanding outgoing point-out.

### Fixed
- A point-out the student accepts on CRC now stays **yellow** until they slew it a second time to clear it — on both CRC and the instructor's **Radar View** — instead of turning green the moment it's accepted. Clearing it returns the data block to green.
- When a handoff is accepted with the `ACCEPT` command (rather than by the auto-accept timer), the previous controller's data block now stays a white full data block until they slew it — the way STARS shows a just-accepted handoff — instead of immediately turning into a green partial data block. The auto-accept path already behaved this way; the manual `ACCEPT` (and accept-all) now matches it.
- An `ONHO` (on-handoff) instruction — e.g. `ONHO CM 120` (climb when handed off) or `ONHO DEL` — now fires when the handoff is accepted by the auto-accept timer or accept-all, not only when an RPO accepts it by hand.

## v0.7.7-beta [2026/06/08]

### Highlights
- Call out traffic three simpler ways — off the nose (`RTIS NR 2 C172`), by pattern leg (`RTIS BASE R 2 28R M20P`), or by landmark (`RTIS OVER VPCOL C172`), typed or spoken, alongside the radar clock form.
- Traffic advisories in solo training no longer have to be pin-point — a call a mile or a hundred feet off still counts, the altitude is optional, and a slightly-off call adds a coaching note instead of failing.
- IFR departures turn off the runway at 400 ft AGL instead of holding runway heading until past the departure end — a much earlier turn on long, high-elevation runways like Aspen.
- Saving a bug-report bundle from a solo session is fast again — a 90-second session now saves in well under a second instead of over a minute and a half.

### Added
- **VFR-style traffic advisories** — three simpler ways to point out traffic alongside the radar-style `RTIS <clock> <miles> <direction> <type>`: relative to the aircraft's nose (`RTIS NR 2 C172` → "Traffic, off your nose and to the right, 2 miles, a Cessna"), by pattern leg (`RTIS BASE R 2 28R M20P` → "Traffic, 2-mile right base for runway 28R, a Mooney"), and by landmark or VFR reporting point (`RTIS OVER VPCOL C172` → "Traffic, over Oakland Coliseum, a Cessna").

  Each can be typed or spoken to the speech recognizer, resolves the traffic you most likely mean, and feeds the same Session Report scoring as the clock form.

### Changed
- In **solo training**, a structured traffic advisory (`RTIS <clock> <miles> <direction> <type> [altitude]`) no longer has to be a pin-point match to count.

  It now resolves the traffic you most likely mean within realistic tolerances — a whole mile or a hundred feet off is treated as a correct call, the clock is allowed more slack (and a lot more when the aircraft you're talking to is itself turning, since its clock reference is swinging), and when two aircraft are both near your call the closest-matching one is chosen.

  The altitude is now optional (`RTIS 3 5 W B737` is accepted) for "altitude unknown" VFR traffic. A call that lands within tolerance but is noticeably off still counts but adds a low-severity "traffic advisory imprecise" coaching note so the Session Report reflects how accurate it was. (FAA 7110.65 §2-1-21; AIM §4-1-15.)

### Fixed
- At **SFO**, taxiing aircraft no longer cut the sharp corner where taxiways **L** and **F** meet at the south end — they take the curved **LF** connector instead, for automatic taxi routes and for explicit `TAXI L F` / `TAXI F L` clearances alike (a far-off aircraft still crosses normally where the connector would be a needless detour).

  The corner-cutting fillet arc that used to be drawn across that apex is also removed from the **Ground View**, matching the painted layout — there is no taxiway line across the apex, only the connector.
- Replaying, rewinding, or saving a bug-report bundle of a **solo training** session no longer diverges from how the session actually played out: a VFR arrival you vectored or cleared into Class B/C airspace stays in the airspace instead of spuriously orbiting outside it in the reconstructed snapshots.

  Reconstructing a recording now re-establishes the two-way communication your recorded instructions created (it previously dispatched the instruction but skipped marking comms), and replaying a recording in the client restores the recorded student position — so boundary holds, pilot check-ins, and traffic advisories play back as they happened live.
- IFR departures on a SID or an assigned heading now begin their turn off the runway at **400 ft AGL** instead of holding runway heading until they have physically flown past the departure end of the runway. On long, high-elevation runways (e.g. Aspen RWY 33 on the LINDZ ONE) the old behavior delayed the turn to ~1,000 ft AGL — long enough to matter for opposite-direction operations.

  The turn now starts at ~400 ft above field elevation, per TERPS (AIM 5-2-9 / 7110.65 5-8-3). VFR pattern departures are unchanged: they still climb past the departure end of the runway before turning crosswind (AIM 4-3-2).
- Saving a bug report bundle from a **solo training** session is fast again — a 90-second solo session that took over a minute and a half to save now saves in well under a second.

  Generating the recording's embedded replay snapshots re-runs the whole session, and solo mode's per-tick airspace-boundary and separation checks were scanning the entire national Class B/C airspace database (≈500 volumes) for every aircraft on every tick. The same per-tick work also slowed live solo sessions; both are fixed.

## v0.7.6-beta [2026/06/08]

### Fixed
- In **solo training mode**, a VFR arrival worked by approach but never handed off to a tower student (as in the OAK VFR-sequencing scenarios) no longer orbits outside Class B/C airspace indefinitely.

  Any instruction that works the aircraft — a direct, a vector, an approach clearance, a sequencing call — or a request for the pilot to report something (`SALT` say altitude, `SSPD` say speed, and the other directed `SAY` reports) now counts as establishing two-way communication, so it stops holding and enters the airspace. Previously only a pattern-entry command got them in.
- A direct (`DCT`) issued to an aircraft while it is holding outside Class B/C airspace is now honored once the hold releases — the aircraft proceeds to the fix you named instead of snapping back to its original route.

## v0.7.5-beta [2026/06/07]

### Highlights
- **Expedite a runway exit** — `EXP` makes a landing aircraft take the earliest exit and brake hard to clear the runway as fast as possible.
- **`HOLD` now stops an aircraft lining up after `LUAW`** — it stops where it is and stays lined up instead of rolling onto the centerline.
- **Speed commands no longer cancel a turn, hold, or approach in progress** — adjusting speed during a 360, S-turns, a holding pattern, or an approach intercept keeps the maneuver running.
- **A pattern-entry command after `CLAND` keeps the landing clearance** — `EF`/`ERB` and friends no longer turn a cleared full-stop into a touch-and-go.

### Added
- **Expedite a runway exit** — `EXP` on a landing aircraft (`ER EXP`, `ER W5 EXP`, `EL EXP`, `EXIT A3 EXP`, or a bare `EXP` while rolling out) clears the runway fast: takes the earliest reachable exit, brakes harder (jet ~7.5 kts/s vs the normal firm 5) to make it, keeps speed up at high-speed exits, and brakes firmly to the hold-short stop. Combines with `NODEL`; the controller phrase is "exit … without delay".

### Fixed
- In **solo training mode**, an aircraft holding short of a runway it must cross en route to its departure runway no longer reports "ready for departure" — it waits for a crossing clearance, and that call is reserved for the assigned departure runway (e.g. it stays quiet at 15/33 while taxiing to 28R at KOAK).
- A simulated pilot's spoken hold-short of a crossing runway now names only the nearer runway end — "holding short runway one five" instead of "one five slash three three".
- Selecting an aircraft on the radar no longer recolors its data block text and leader line to white — they keep the color they have when unselected (green for an on-ground track, the RPO assignment tint, or the student-scope color). The white rectangular border still marks the selected aircraft, and its position symbol still brightens.
- STARS ghost / "unsupported" tracks no longer appear on the **Ground View** — a ghost track is a STARS-only concept with no surface return, so it does not belong on the surface display.

  A real aircraft still taxiing that was tagged with a ghost overlay (so it autotracks once airborne) stays visible on the Ground View while it is on the ground; only after it gets airborne does its ghost drop off the Ground View. Phantom data blocks (a STARS flight plan with no aircraft) never show on the Ground View at all.
- `CTO`/`CTOPP` now reject an unrecognized argument — unknown modifier, bad `DCT`/`TRDCT` fix, or trailing junk — instead of silently clearing a plain runway-heading takeoff.
- `EXIT`, `LAND`, and `EXP` now reject a malformed trailing token — a mistyped `NODEL` (no longer silently auto-deleting the aircraft) or an unparseable expedite altitude.
- Unloading a scenario now wipes all its session state — flight strips, pending/sent PDCs, ASDE-X temporary data, ERAM route lines, and STARS line numbers — on every surface including connected CRC clients, while preserving your ERAM display preferences (velocity-vector length, CRR color, quick-look sets).
- The **focus command input** hotkey (default `` ` ``) now works from any YAAT window while the app is focused — the pop-out Radar, Ground, Aircraft List, Controllers, METAR, Terminal, and Favorites windows, plus the Flight Strips and TDLS windows — instead of only the main window. When the terminal is popped out, the hotkey focuses and brings forward the pop-out terminal's input rather than the hidden main-window input.
- Generated arrivals to the same runway no longer bunch up on final — a faster arrival behind a slower one is slowed to hold separation until you take the track.
- An aircraft told to extend its downwind (`EXT`) no longer triggers the midfield-downwind "uncleared" reminder — the pilot stops voicing it in solo training and the matching orange warning stops in RPO mode. Extending the downwind is itself a sequencing instruction, so the reminder was a false positive. Aircraft already cleared (`CLAND`/`COPT`) were already exempt; once an extended aircraft turns base or starts a fresh, uncleared lap the reminder applies again as before.
- On the radar, an aircraft's data-block leader line now draws thicker than its PTL, so the two stay distinguishable when both extend from the target.
- A pattern-entry command (`EF`, `ERB`, `ELB`, …) issued to an aircraft that is already cleared to land no longer cancels the landing clearance and turns the approach into a touch-and-go. The aircraft stays cleared for a full-stop landing — for example `CLAND` then `EF 28R` then `ERB 28R` now lands rather than touching and climbing away. Use `TG` or `COPT` to clear a touch-and-go or the option.
- `ER`/`EL` with both a taxiway and `NODEL` (e.g. `ER W5 NODEL`) now applies the auto-delete exemption and the correct named exit, instead of reading `W5 NODEL` as the taxiway name.
- Arrival generators set to the **SmallPlus** weight category no longer spawn regional jets (CRJ7/CRJ9/E170/E75L/E145/E135) onto short runways such as Oakland's North Field 28R (5,448 ft). SmallPlus now generates upper-small business jets (Citation Excel/XLS/Sovereign, Learjet 60/45) and commuter turboprops; the regional jets now spawn from **Large** generators on the long runways instead (the CRJ900 is back in the mix, since it's no longer competing for a short runway).
- A randomize-weight **Large** (mainline) arrival generator now spawns mostly airliners — mainline narrow-bodies and regional jets — with only an occasional business jet, instead of about a quarter business jets.
- A speed command (`RFAS`, `RNS`, `DSR`, `SPD`, or a Mach change) no longer cancels an in-progress 360/270 turn, S-turns, holding pattern, procedure turn, approach intercept, or VFR hold — it adjusts speed while the maneuver keeps running.
- `HOLD` (hold position) now stops an aircraft that is taxiing onto the runway after `LUAW`. Previously the aircraft ignored the hold and continued onto the centerline; now it stops where it is and stays lined up. Resume the line-up with `LUAW` or `CTO` (a plain `RES` no longer applies). `HOLD` issued once the takeoff roll has begun is rejected, with a reminder to use `CTOC` to cancel the takeoff clearance.

## v0.7.4-beta [2026/06/06]

### Highlights
- **Single-digit runways now display in FAA form** — `8R` and `9` instead of `08R` and `09` — on the radar, in lists and menus, on the ground map, and in pilot read-backs.
- **Right-click menus now match each aircraft's state** — no takeoff clearance for an airborne arrival, runway exits for one that just landed, and VFR-only items hidden for IFR aircraft.
- **`CROSS` works after a taxi that ended at a runway** — `TAXI B 28R` then `CROSS 28R` takes the aircraft across and holds it in position.
- **Solo training hides the pilot's comply time** — the student hears only the read-back, with no "complying in Ns" acknowledgement.

### Changed
- In **solo training mode**, the command-run delay no longer shows the "Pilot complying in Ns" acknowledgement — the student hears only the pilot's read-back and can't tell exactly how long the aircraft will take to comply. Instructor/RPO sessions still get the explicit acknowledgement.
- Single-digit runways now display in FAA form without a leading zero everywhere — `8R` and `9` instead of `08R` and `09` — in the radar datablock, aircraft-list columns, context menus, ground-map and hold-short labels, pilot read-backs (including the simulated pilot's spoken read-backs in solo training, e.g. "runway eight right" instead of "runway zero eight right"), command results, and the session report.

### Fixed
- In **solo training mode**, the radio `SAY` transcript now shows the simulated pilot's read-backs and reports in a compact controller form (e.g. `runway 8R taxi via B C D`, `fly heading 270`) with the callsign in the transcript's callsign column, instead of echoing the full spelled-out spoken phonetics.
- `CLAND 8R` (or any single-digit runway clearance) is no longer rejected for an aircraft established on that runway, and an armed `CLAND` for a following aircraft now lands it when it joins the single-digit runway's pattern. Previously the FAA-form `8R` failed to match the runway's `08R`-style designator.
- Right-click context menus (aircraft list, ground view, radar view) now show only the commands that fit the aircraft's state — airborne arrivals no longer offer "Line up and wait" or "Cleared for takeoff", departures no longer offer landing clearances, and a landed aircraft is offered runway exits.
- VFR-only tower clearances — touch-and-go, stop-and-go, low approach, cleared for the option, and pattern maneuvers — are now hidden for IFR aircraft.
- An aircraft cleared for takeoff (`CTO`) at a hold short facing nearly opposite the runway, as at KMIA 8R, now lines up and departs instead of freezing.
- `CROSS <rwy>` now works when the runway was the destination of the aircraft's previous taxi (e.g. `TAXI B 28R` then `CROSS 28R`) — both while it is still taxiing toward the runway and once it is holding short of it. The aircraft taxis across to the far side and holds in position. Previously it was rejected with "Cannot cross destination runway 28R; use LUAW or CTO".
- A runway named without its leading zero (e.g. `RWY 8R`, `TAXIAUTO 9`) no longer mis-routes ground taxi. Single-digit runway designators now match the airport's `08R`-style runway edges instead of silently failing, which previously steered auto-taxi to a different hold-short than the same runway written as `08R`.
- Aircraft landing on a single-digit runway (e.g. KMIA runway 9) now exit at a mid-field taxiway on the airport-designated turn-off side instead of rolling nearly the full runway length, even narrowbodies like a 737. The runway's authored turn-off side and no-turn-off taxiways were being dropped for single-digit runways, so the exit search fell back to a heuristic that could commit the aircraft to a single exit near the departure end.
- A manually spawned delayed aircraft (`SPAWN`) is now preserved through rewind and recording replay. Previously the spawn was dropped whenever the session was reconstructed, so the aircraft vanished after a rewind-and-resume and never appeared in saved bug-report bundles.
- A taxi clearance to a departure runway that lies beyond a runway crossing now routes all the way to the runway. For example `RWY 9 TAXI P S HS 12` at KMIA, where taxiway S crosses runway 12 on the way to runway 9, now holds short of 12 with runway 9 still the destination; `CROSS 12` then continues the taxi toward runway 9 instead of stopping just past the runway.

  `HS <rwy>` is a hold-short marker en route, not the end of the taxi. The route stays on the cleared taxiways and crosses each intervening runway (e.g. `RWY 30 TAXI C B W HS 28R` at KOAK crosses 28R then 28L to reach runway 30).
- A track on which the **student** has just accepted an incoming pointout now turns yellow on your radar to match the student's scope, completing the student-scope color mirror added in v0.7.3 — previously this one case kept your own default color even with student-scope sync on.

## v0.7.3-beta [2026/06/06]

### Highlights
- **Clear an aircraft to land on a specific runway** — `CLAND 28R`, including one still following traffic (cleared up front, then lands behind the traffic).
- **Cross a runway after a completed taxi** — `CROSS <rwy>` now works from a hold-short where the previous taxi route ended.
- **The radar now mirrors the student's STARS scope** — each datablock takes the student's color and (optionally) leader-line direction as intended; previously this shipped inert and every datablock kept your own default.
- **VFR sequencing holds behind an extending lead** — an aircraft told to follow traffic that is then sent to extend its pattern stays behind it instead of turning base early and rolling out ahead.

### Added
- `CROSS <rwy>` now moves aircraft across a runway from a hold-short even when the previous taxi route ended there.
- `CLAND 28R` clears an aircraft to land on a named runway — including one still following traffic, which is cleared up front and lands behind the traffic when it joins the final without a second clearance.
- The session-settings (⚙) flyout adds a **Show Pilot Speech (RPO)** toggle to switch sim-initiated pilot reports between green pilot speech and orange warnings live.
- Saved bug-report bundles now include original airport GeoJSON, and bundle tools can extract it for replay debugging.

### Fixed
- Taxi routes to a runway now consistently stop at the near-side hold-short when matching hold-shorts are reachable on multiple sides.
- A VFR aircraft told to follow traffic that is then sent to extend its pattern now stays behind it, instead of turning base early and rolling out on final ahead of the aircraft it was sequencing behind.
- The radar now mirrors the **student's** STARS scope as intended: each datablock takes the student's color (cyan when the student highlights a track; white/green/yellow by who owns it, including yellow for a pointout the student accepted) and, with the **leader-direction** option enabled (Settings > Display > Student Scope Sync), follows the student's leader line.

  The feature had shipped inert — every datablock kept the instructor's own default color and placement no matter what the student did on their scope — because the student's per-position scope state was never matched to the aircraft.
- Saving the Settings window no longer alters the running session; its scenario/simulation settings are load-time defaults, and live changes go through the gear flyout.
- The session-settings flyout's Command Run Delay range fields are no longer clipped — the values and spinner buttons now display fully.
- `TAXIAUTO` to MIA's south D-gates now routes through the closer concourse alley instead of taxiway N.

## v0.7.2-beta [2026/06/05]

### Highlights
- **Instructor range rings and cones** — `JRING 3` draws a 3 NM ring and `CONE 5` a 5 NM track-projection cone around a target on your own radar (1–30 NM); also on the radar **Display** menu.
- **Approach cones now appear in CRC STARS** — arrivals established on final get the automatic ATPA approach cone drawn ahead of them, shaded as the gap to the aircraft they're following tightens.
- **Rewind keeps track ownership** — scrubbing the timeline and resuming no longer reverts every aircraft back to you; each keeps the controller it had at the rewind point.

### Added
- The ground view no longer draws fillet corners no aircraft can taxi (sharp >155° hairpins the pathfinder never routes), reducing clutter.
- Instructor TPA J-Rings and Cones now draw on your own radar. `JRING 3` (or the radar **Display → J-ring** menu) draws a 3 NM ring around a target; `CONE 5` (or **Display → Cone**) draws a 5 NM cone projecting along its track — both sized 1–30 NM and labelled with the distance, emulating the STARS `*J` / `*P` proximity tools.

  They are instructor-only and never appear on the student's CRC. The cone's wedge matches CRC's razor-thin 2° by default and is adjustable under **Settings → Display → Overlays**. (Previously `JRING`/`CONE` drew nothing and discarded the size; the manual cone also leaked onto the student's scope.)

### Fixed
- Rewinding or scrubbing the session timeline and then resuming no longer hands every aircraft back to your position and reverts track ownership to the start of the recording — aircraft keep the ownership they had at the rewind point (e.g. a departure already handed to Center stays with Center instead of flashing a handoff to you). Saved bug-report bundles also now capture correct track ownership in their snapshots.
- Automatic ATPA approach cones ("P-cones") now appear in CRC STARS for arrivals established on final — the variable-length cone STARS draws ahead of a trailing aircraft toward the one it is following, sized to the required wake/radar separation and shaded monitor, caution, or alert as the gap tightens.

  They previously never appeared at any facility, because the server never told CRC which cone to draw, the approach volumes were oriented down the runway instead of up the final (so no arrival was ever counted as inside one), and parallel-runway volumes were mis-aligned by the airport's magnetic variation.

## v0.7.1-beta [2026/06/04]

### Highlights
- **Descend via the STAR** — `DVIA` now descends arrivals on their STAR's published crossing restrictions, even without a prior `JARR`, instead of firing silently and leaving them level.
- **`JARR` by landing runway** — `JARR TEJAS5 27` selects that runway's STAR transition and sets the destination runway.
- **Final approach lines up with the centerline** — ILS finals no longer track about a degree off to one side of the localizer.
- **Departures hold their SID's initial altitude** — an IFR departure cleared without an altitude climbs to and holds its SID's published initial altitude until you climb it.

### Added
- Ground view aircraft datablocks now show the CWT wake category alongside the type as `cwt/type` (e.g. `E/B738`), matching the radar view.
- `JARR` now accepts the landing runway as an argument — `JARR TEJAS5 27` selects that runway's STAR transition and sets the destination runway; combine it with an entry fix as `JARR TEJAS5 RIDLR 27`.
- IFR departures cleared without an altitude (e.g. a `CTO` with only a heading) now climb to and hold their SID's published initial altitude from the facility's vTDLS configuration (e.g. KIAH 4,000 ft, KHOU 5,000 ft) until you issue a climb; a later `CM` supersedes it.

### Fixed
- Arrivals now descend via the STAR: `DVIA` ("descend via") activates the STAR filed in the aircraft's route and applies its published crossing restrictions even without a prior `JARR`, instead of firing silently and leaving the aircraft level.
- `JARR` accepts a STAR name without its version digit (`TEJAS` resolves to the current `TEJAS5`).
- Final approach courses now line up with the runway centerline. They are converted from the published magnetic course using the airport's charted magnetic variation rather than the live value, so an aircraft no longer tracks about a degree off to one side of the localizer on a long final.
- A deferred or preset command that can't apply when it finally fires now reports a warning in the terminal instead of vanishing silently.
- Right-clicking a pop-out window (Aircraft List, Ground, Radar, Controllers, METAR, Terminal, Favorites) no longer opens an "Always On Top" context menu over the window body. Toggle Always on Top from Settings, the configurable hotkey, or — on Windows — the title-bar system menu (right-click the title bar or click the window icon).
- A `TAXI` clearance with a `CROSS <rwy>` clause is no longer rejected with "can't reach <taxiway> without crossing runway" when the crossed runway lies on an earlier named taxiway and a later taxiway follows (e.g. `TAXI C B CROSS 33`); the route now continues onto the last taxiway instead of stopping at the runway.
- A VFR aircraft told to **FOLLOW** traffic that is on a straight-in final (e.g. an IFR arrival on the ILS) is now sequenced onto that runway's final behind the traffic and descends there to await a landing clearance, instead of trailing it level at pattern altitude and flying over the runway when the traffic lands.
- The Aircraft List, sorted by any column with **Only Active** on, now slots a newly-active aircraft into sorted position instead of dropping it at the bottom.
- A command issued at the same instant the server advances a simulation tick could be applied mid-physics, occasionally producing behaviour that didn't match the deterministic replay — for example an aircraft cleared for takeoff that never started its roll. Command application is now serialized against the tick, so live behaviour matches replay.
- Ground view: with an aircraft selected, right-clicking anywhere now offers the taxi-route and **Warp here** menu by snapping to the nearest node, instead of only when the click lands within a node's hit radius — so you can warp an aircraft onto an open stretch of runway or taxiway that has no node directly under the cursor.
- Rewinding the timeline no longer loses why an aircraft is holding short (destination runway vs. runway crossing), which could break automatic departure release after `REL` and the runway-crossing commands after a rewind.
- Cross-runway closed-traffic departures (e.g. `CTO MRT 28R` from runway 33) line up and depart on the departure runway, then join the other runway's pattern.
- Cancelling a takeoff clearance (`CTOC`) mid-line-up holds the aircraft in position immediately; a fresh `CTO` resumes the line-up and departs.
- Two taxiing aircraft converging onto the same taxiway intersection (a merge) no longer deadlock nose-to-nose with both stopped — the one farther from the intersection now holds while the nearer one taxis through, then follows it in trail.
- `EF` (enter final) now flies an altitude-aware straight-in — a diagonal aircraft descends and cuts in close to the threshold instead of a fixed ~3-mile base, joining a longer final (or warning the controller) only when too high to descend in time.

## v0.7.0-beta [2026/06/04]

### Highlights
- Command run delay — optionally make aircraft pause a configurable random moment before complying with each instruction, simulating pilot readback time (off by default).
- Aircraft now read back taxi clearances aloud — route, hold-shorts, runway crossings, and destination — instead of taxiing silently.
- Generated arrivals now pick airlines in proportion to each airport's real traffic, so dominant carriers appear about as often as they actually arrive.
- More font-size controls (Settings → Display): separate Terminal and Interface sizes, plus Strips and vTDLS page zoom, remembered across restarts.

### Added
- **Command run delay** — optionally make aircraft take a configurable random delay before complying with each instruction (Settings > General or the command-bar flyout), simulating pilot readback/setup time; off by default, with an immediate "complying in Ns" acknowledgement.
- **Tools → Open TDLS in Browser** — opens the server's web vTDLS with your CID, initials, ARTCC, and room prefilled, mirroring Open Strips in Browser.
- An aircraft that lands and vacates between two parallel runways now auto-holds short of the parallel runway, so one `CROSS` takes it across; on by default (toggle in Settings).
- The command cheatsheet (**Help → Command Cheatsheet**) and User Guide now list keyboard shortcuts grouped per view alongside the command reference.
- **More font-size controls** (Settings → Display): separate Terminal and Interface sizes, plus Strips and vTDLS page-zoom percents (50–200%, remembered across restarts).
- The conditional list (`SHOWAT`/`SHOWCOND`) and **Pending Cmds** column now include pending `WAIT`/`BEHIND` commands; delete any conditional by index with `DELAT N` (aliases `DELCOND`/`DC`).
- **Per-airport taxi rules** — facility data can declare one-way taxiway segments and named connectors; auto-taxi avoids wrong-way routing and flags a wrong-way `TAXI` (SFO now recognizes the LF connector).
- Approach clearances and autocomplete accept the runway number without a leading zero — `CAPP I8R` resolves like `I08R` across `CAPP`/`JAPP`/`PTAC`.

### Changed
- Take Control during recording playback now confirms before ending the replay; Cancel or Esc keeps you in playback.
- A plain `SPD` below 60 KIAS to a helicopter is now floored to 60 (7110.65 §5-7-3.5) with a warning; use `SPEEDN` to command lower.
- A relocating helicopter (`ATXI`/`LAND`) now swings onto the destination spot faster as it slows toward the hover.
- The trainer now warns when a taxi clearance can't clear a runway (tail left over the bars), and arrivals avoid planning to use the blocked exit.
- **`CLRWY`** (alias `CLEARRWY`) — pull an aircraft holding with its tail over a runway forward until just clear, then hold; clears the "runway not clear" warning.
- **Per-taxiway turn hints** — prefix a taxiway with `>`/`<` in `TAXI` for a right/left turn onto it (e.g. `TAXI >A B <C D`); best-effort, with the echo noting any unhonored turn.
- Aircraft now read back taxi clearances aloud — route, hold-shorts, runway crossings, destination runway, and turn hints — instead of staying silent.
- Generated arrivals pick their airline in proportion to each airport's actual carrier traffic, so dominant carriers appear about as often as they really arrive and rare ones stay rare.

### Fixed
- Arrival generators now sustain a realistic in-trail stream paced by their configured time interval and the wake-turbulence minimum, instead of emitting a long line of aircraft at once.
- Arrival generators set to **SmallPlus** now spawn the regional/commuter feed (regional jets, commuter turboprops) instead of mainline narrow-bodies; Large is mainline-only and `ADD` gains an `S+` token.
- A generator's **Randomize weight** now varies the class around the configured weight, bounded to nearby classes — a Small/SmallPlus generator stays light and mixes in general-aviation (N-number) traffic, while a Large/Heavy generator never drops below the regional feed — so a short-runway generator no longer spawns a mainline jet; previously it ignored the configured weight and used a fixed 15%-small/85%-large split.
- The arrival-generator editor's **Runway** field is now an editable box with suggestions that always lists the runways already configured, even before the ground layout finishes loading.
- Aircraft from an arrival generator with an **AutoTrack** config now spawn already owned by the configured position with the scratchpad set and hand off to the student after the delay, like scenario-loaded aircraft.
- Arrival generators with no **max time** now run the whole session instead of stopping after an hour, and those with no **in-trail distance** space at the radar/wake minimum instead of a fabricated 5 NM.
- A scenario aircraft handed off with an inherited datablock now carries its interim and cleared altitudes on the ERAM datablock instead of dropping the interim altitude.
- Generated arrivals no longer spawn under defunct or foreign airlines mislabeled onto US airports (e.g. SalamAir at Oakland); the airport-airline crosswalk now resolves carrier codes correctly.
- Wake-turbulence separation on final now uses the FAA per-type CWT mile-based minima (7110.65 Table 5-5-2) instead of a coarse four-class approximation, so in-trail spacing is correct for each pair.
- Rewinding or replaying the timeline now preserves active **TIMER** countdowns and **hold-for-release** state and reproduces departure-release (`REL`) timing exactly.
- Aircraft flying a charted SID with heading legs (e.g. **LINDZ ONE** out of Aspen) now fly the published climb, turn, and course to the fix instead of turning direct at 400 ft AGL.
- Arrivals on a STAR that ends with a "fly the published course, expect vectors" leg now fly that outbound course and hold it awaiting vectors, instead of keeping whatever heading they arrived on.
- Playing a recording past a mid-session weather change or flight-plan amendment no longer hangs or ends playback early; rewinding no longer duplicates those actions.
- Dynamic METARs no longer stop updating after you scrub the timeline, load a recording, or restore a session; time-based weather keeps evolving and re-issuing observations (live-fetched weather is untouched).
- With no weather profile loaded, the vStrips METAR bar and the radar/ground winds-and-altimeters overlay now show the standard default report (calm, 10SM, clear, 29.92) instead of staying blank.
- Amending a flight plan with a non-US destination (e.g. `KSFO → WSSS`) via CRC or the `FP`/`VP` commands no longer silently reverts — international destinations are kept as filed.
- A helicopter told to air-taxi or land at a spot (`ATXI`/`LAND @spot`) now turns toward the spot, flies to it, and sets down — even if given a heading or altitude first.
- An airborne helicopter mid-air-taxi (or on final to a spot) can now be redirected with a normal airborne command (`FH`, turn, `CM`/`DM`, `SPD`, `DCT`); `HPP` hovers it in place.
- Two aircraft whose taxi routes cross at a junction no longer freeze into a mutual deadlock — one holds and the other proceeds; a genuine nose-to-nose head-on still stops both.
- A taxiing aircraft is no longer braked to yield for crossing traffic that will clear the junction well before it arrives; the ground slowdown applies only when both would reach the shared point together.
- Naming the taxiway an aircraft is already on as the first taxiway in a clearance (e.g. `TAXI M4 M2 …` from M4) no longer rejects it as "unreachable."
- Re-routing an aircraft holding at the dead-end of a short connector or spot (e.g. `TAXI B B1 …`) no longer rejects the clearance as "transition infeasible"; the route bridges onto the first cleared taxiway.
- A taxi clearance ending on a taxiway with no destination (e.g. `TAXI G B`) now stops at that intersection instead of turning a random way, and a final-taxiway hold-short (e.g. `TAXI B K HS 10R`) now heads toward the hold-short.
- A taxi clearance that holds short of a taxiway it also taxis along (e.g. `TAXI G B HS B`) no longer echoes the hold-short dozens of times; each taxiway hold-short is listed once.
- An aircraft holding short of a taxiway just past a runway crossing no longer spins ~180° back toward the runway to reach the line — it stops at the hold line as it arrives, tail still over the runway.
- `TAXI <twy> CROSS <rwy>` with no taxiway named past the crossing now uses the crossed runway to set direction, instead of sometimes resolving back across the runway behind it.
- Clicking a sent clearance in the vTDLS **PDC** list now re-opens it read-only — every field disabled, no Send — so a sent PDC can't be edited or resent (Dump still works).
- vTDLS clearances now leave the **PDC** list once the aircraft is tracked on STARS by any controller, instead of lingering until the 2-hour timeout.
- Replaying a recording now shows the controller's commands in the terminal as forward playback reaches them — the same `[Command]` lines you see live — instead of silent maneuvers.
- The aircraft-list **Hdg** column now reads magnetic to match **AHdg**, all UI headings show as 3-digit numbers (`090`, `360`), and the spoken heading readback (`SHDG`) reports magnetic too.
- Loading a scenario from the server catalog now prompts for difficulty (and shows solo-training pacing controls) when offered, instead of silently loading the hardest difficulty with default pacing.
- Arrivals cleared for a single-digit runway (e.g. runway **2** at KMSY) are no longer set up on the opposite end and stuck — the designator is now zero-padded to match the airport's runway data.
- Departures with on-handoff or at-altitude presets (`ONHO`, `AT`) now auto-taxi instead of staying parked, and queued conditional commands no longer cancel each other.
- `JFAC`/`JLOC` is now a lateral-only vector — the aircraft intercepts and tracks the localizer while holding its assigned altitude and speed, descending on the glideslope only once you issue `CAPP`.
- `JFAC`/`JLOC` now joins the localizer from any vector instead of blowing through it — a steep or late intercept is flown as a join that corrects back onto centerline rather than reporting "unable, passing through localizer."
- Issuing `CAPP` to an aircraft already established on a `JFAC`/`JLOC` join now authorizes the descent in place instead of cancelling and re-clearing it, removing the spurious "… cancelled by CAPP" warning.
- Arrivals now hold their crossing-restriction speeds after crossing a "cross at" fix (e.g. "cross GUSHR at 210") instead of accelerating back to 250.
- Aircraft no longer slow to near-zero on final from a speed limit misread on certain RNAV approaches (e.g. IAH RNAV 08R); the approach data now parses correctly and a minimum-speed floor prevents unflyable commands.
- Published "at or above" crossing speeds (e.g. "cross HHART at or above 230") are now flown as a floor instead of being read as a maximum that wrongly capped the aircraft.
- Multiple "cross at" (CFIX) restrictions now stack — a second cross-fix restriction no longer drops earlier ones — and CFIX applies in place instead of rerouting past fixes already ahead.
- An aircraft vectored to an ILS no longer starts down the glideslope before it's established on the localizer — it holds altitude until within ~5° and on centerline, then captures; pattern, visual, and forced (PTAC) intercepts are unaffected.

## v0.6.0-beta [2026/06/01]

### Highlights
- Hold for release — hold a satellite field's IFR departures and release them on your schedule with `HFR`/`REL`, plus a Releases panel and one-click release from the radar menu.
- Timeline bookmarks — mark moments on the timeline (a go-around, a conflict) and scrub back to them later; saved into recordings for debriefs.
- Timers — set countdown reminders with `TIMER`, global or attributed to an aircraft, with a live countdown button on the command bar.
- Controllers and METAR tabs — see the room's online controllers and each airport's METAR without opening CRC; both dockable and poppable into their own windows.

### Added
- **Timers** — set a countdown reminder with `TIMER <mm:ss|seconds> [message]` (alias `TMR`). When it expires it posts a green SAY line — your message, or `timer expired` if you didn't give one. Use it bare as a global instructor reminder (`TIMER 5:00 release the next SWA`), or prefix a callsign to attribute it to an aircraft (`N172SP TIMER 2:00 ready to copy`).

  Timers count in sim time (they pause with the sim and scale with sim rate). A timers button on the command bar shows the soonest one's live countdown; its flyout lists every running timer with one-click cancel, and you can also cancel with `TIMER CANCEL <id>` / `TIMER CANCEL ALL`.
- **Timeline bookmarks** — mark highlight moments on the timeline and scrub back to them later. Click the **🔖** button to add a bookmark at the current position with an optional name (or press **Ctrl+B** for a quick unnamed one; the key is configurable in Settings).

  Bookmarks show as gold ticks on the rail (click to seek, right-click to rename/delete), with **◀🔖 / 🔖▶** buttons to step between them and a **Bookmarks ▾** list to jump/rename/delete. They work in both live and playback modes and are saved into the recording and bug report bundle, so they reappear when you load that recording for a debrief.
- **Hold for release** — you can now hold a satellite airport's IFR departures until you release them, modeling the release coordination a TRACON gives towered fields. `HFR <airport>` arms a field (e.g. `HFR SJC`); its IFR departures are then held — ones that would appear airborne/lined-up wait off-scope, and ones taxiing out hold short of the runway instead of taking it.

  Release the next one with `REL <airport>` (or `CTOA <airport>`), a specific aircraft with `REL <callsign>`, or the whole field's queue auto-spaced with `REL <airport> <minutes>` (e.g. `REL SJC 2`). A **Releases** flyout on the command bar shows what's holding at each field with click-to-release buttons, and a held departure gets a one-click "Release (HFR)" item in its radar right-click menu. VFR departures are never held.
- A **Controllers** tab shows the online controllers in the current room — both live CRC-connected controllers and the scenario's auto-connect ATC positions — without opening CRC. It uses CRC's layout: grouped by facility, with each row showing the handoff/sector ID, position name, and frequency; inactive positions are dimmed and the callsign + controller name appear in a hover tooltip. The list updates as controllers connect/disconnect and as scenarios load/unload.
- A **METAR** tab shows the METAR for each airport in the active weather (scenario default or a loaded override), selectable for copy. With no weather loaded it shows default standard conditions (calm wind, 10SM, clear, 29.92) for each scenario airport.
- Controllers and METAR are dockable tabs that can be popped out into their own windows (**View > Pop Out Controllers / Pop Out METAR**).
- Pop-out windows (Aircraft List, Ground, Radar, Controllers, METAR, Terminal, Favorites) now have a right-click **Always On Top** toggle, in addition to the Settings keybind.
- METARs for loaded weather are now reconstructed from the live simulated conditions and re-issued like real observations: a routine report each hour at :53Z, plus an off-cycle SPECI when the wind, visibility, ceiling, or precipitation changes significantly. Live-fetched weather keeps its real METARs unchanged.
- When the simulator automatically slows one ground aircraft for another (a converging or in-trail conflict), the slowed aircraft's ground datablock now shows a "→{callsign} (auto)" badge so it's clear which traffic it's slowing for, instead of an unexplained slowdown. The right-click menu spells it out as "Yielding to" (converging) or "Following" (in trail). A controller-issued give-way still takes precedence.
- The browser flight-strips app (`/vstrips/`) now shows a collapsible METAR bar at the top with the current training METAR for the facility you're viewing — the airport for a tower, or all of a TRACON's airports — so students working strips in the browser see the weather too, not just instructors and RPOs. It follows the facility switcher and updates as the weather changes; click the chevron to expand from the primary airport to every airport.
- The radar can now mirror what the **student** sees on their STARS scope. By default each datablock takes the student's STARS color — white for tracks the student owns, green for tracks owned by another controller, yellow for a pointout to the student, cyan for a track the student highlighted — and is marked "(LDB)" or "(PDB)" when the student sees only a limited or partial data block.

  Two opt-in extras (Settings > Display > Student Scope Sync) go further: collapse the datablock to the reduced form the student actually sees, and orient the leader line to the student's leader direction. A datablock you've dragged keeps its position; "Reset to student position" in its right-click Display menu snaps it back. With no student position in the scenario, datablocks render as before.
- You can now pin a freetext **note** to an aircraft — `NOTE Watch wake` (or right-click → Note… on the radar, ground, or aircraft list, or click the note line on a EuroScope tag). It shows as an amber line at the bottom of the aircraft's datablock on both the radar and ground views, follows the aircraft across views, and persists through reconnects and recordings. Notes are instructor-only and never shown on the students' CRC scopes. Max 40 characters; a bare `NOTE` clears it.
- `L360`/`R360` now also accept the ATCTrainer aliases `ML3`/`ML360` and `MR3`/`MR360`.

### Changed
- The Aircraft List highlights the selected row clearly (even after focus leaves the grid), and alternating row shading can be toggled from the Choose Columns dialog.
- Tight delay maneuvers — 360s (`L360`/`R360`), 270s (`L270`/`R270`), and VFR holds (`HPPL`/`HPPR`, `HFIXL`/`HFIXR`) — now fly at a slow holding speed and resume normal speed when finished, instead of orbiting at whatever speed the aircraft was already doing.
- **View > Copy View Settings** is now a comparison dialog instead of a submenu. It shows your current view settings beside the source's, grouped into sections (map position, video maps, range, PTL, brightness, labels, filters, and more) with the differing ones highlighted, and you tick exactly which sections to copy.

  The source can be another scenario or a saved window profile — so you can also copy window geometry, pop-out/dock states, and the Aircraft List column layout. Map-position rows are flagged when the source scenario is a different airport.
- Creating a half-strip (right-click an empty rack → Add half-strip, or Ctrl+Shift+H) now puts the cursor in its first cell so you can type immediately.

### Fixed
- Track ownership and pointout commands no longer require an `AS <TCP>` prefix when the track belongs to a position other than your own.

  `HO`, `ACCEPT`, `CANCEL`, `DROP`, `PO`, and the pointout responses `OK`/`PORJ`/`PORT` now act on behalf of the relevant position read from the track itself — the current owner, the handoff target for `ACCEPT`, or the pointout recipient/sender — so an instructor/RPO ghosting several positions can work tracks directly, and the radar right-click Handoff/Accept/Drop buttons now work on any track. `TRACK` (claims an untracked aircraft) and the no-argument `PO` still use your active position.
- A `TAXI` clearance no longer has to name the taxiway the aircraft is already on. Continuing onto the next taxiway — `TAXI E RWY 28R` from an aircraft holding short on C, or `TAXI W` to one that just exited onto W5 — now succeeds instead of failing "unreachable" or warning "not in authorized path" for the occupied taxiway, and the readback no longer shows stray junction labels like "C - E". An aircraft given a `TAXI` just after a runway exit is also cleared to finish crossing that same runway.
- A `DCT` (proceed direct) issued right after a 360° orbit (`L360`/`R360`) now turns the aircraft the short way to the fix, not the long way around.
- ATPA volumes now honor their configured excluded TCP list — aircraft tracked by a position in a volume's excluded-TCP list are no longer paired for in-trail spacing in that volume. Previously the exclusion list was silently ignored and every aircraft in the volume was sequenced.
- An aircraft told to give way now resumes more reliably: it keeps holding while the other aircraft's taxi route still crosses its path ahead (instead of releasing the instant the other is no longer dead ahead), breaks a mutual give-way standstill once the other has been stopped a while and there's room to pass, and auto-resumes after 5 minutes if the named traffic never comes (e.g. a mistyped callsign) rather than waiting forever.
- The browser flight-strips (`/vstrips/`) and TDLS apps no longer swallow the browser's refresh shortcuts — F5 and Ctrl+R (Cmd+R on macOS) now reload the page as expected.
- Fixed-wing aircraft no longer hover on `HPP`/`HFIX`; the hover holds are rejected for them with guidance to `HPPL`/`HPPR` / `HFIXL`/`HFIXR` (helicopters still hover).
- `SPEEDN` is now accepted as an alias for force speed (`SPDN`), alongside `SLN`.
- A mistyped command after a callsign now names the unrecognized verb in the error instead of the callsign (e.g. `N929AW BOGUS` blames `BOGUS`, not `N929AW`).
- Scrubbing the replay timeline no longer leaves stale aircraft on CRC's STARS and Tower Cab views — tracks that aren't active at the scrubbed time are now cleared, and the open-position and consolidation displays are refreshed. Each track's owning controller is also preserved through a scrub in sessions recorded from this version onward.

## v0.5.0-beta [2026/05/31]

### Highlights
- Smoother ground handling — the taxi, turn, and corner logic was rebuilt, so aircraft follow the pavement more realistically and far fewer get stuck spinning in place or wandering off the taxiway.
- Taxiing aircraft's speech bubbles now show on the Radar view when no Ground view is up for their airport, so you don't miss ground prompts — plus new options for longer bubble duration and amber warning bubbles.
- The Aircraft List Info column shows each departing aircraft's lateral clearance and climb target at a glance (e.g. "Departing 28R, hdg 270, ↑ 3,000").
- Right-click another aircraft without changing your selection to issue traffic calls to the aircraft you're working — "report in sight" and "follow" on the radar, "give way to" and "follow" on the ground.

### Added
- `PUSH FACE` / `PUSH TAIL` during an active pushback amends the target facing in place, accepted until the nose begins rotating to the prior target. (#167)
- A taxiing aircraft's speech bubble now appears on the Radar view when no Ground view is showing that airport — including when the Ground view is docked but a different tab is in focus — so prompts from aircraft on the ground aren't missed. (#169)
- Option (Settings > Display > Overlays) to always show ground aircraft speech bubbles on the Radar view, even when a Ground view for that airport is open and in focus. (#169)
- Speech bubbles gained a duration multiplier (Settings > Display > Overlays) to scale how long they stay on screen. (#170)
- Optional amber WARN-message speech bubbles (Settings > Display > Overlays) overlay warning-channel messages on the aircraft, distinct from the green SAY/pilot bubbles. (#170)
- The Aircraft List Info column shows a departing aircraft's lateral clearance and climb target, e.g. "Departing 28R, hdg 270, ↑ 3,000" or "Departing 28R, right traffic, ↑ 1,400". (#171)
- With an aircraft selected, right-clicking a *different* aircraft now offers traffic actions issued to the selected aircraft that reference the one you clicked: in the radar view, "report in sight" (RTIS) and — once it has that traffic in sight — "follow"; in the ground view, "give way to" and "follow". Right-clicking a different aircraft no longer changes the selection, so you can point out and sequence traffic without reselecting.
- `ADD` can spawn a departure lined up on a runway with a filed route: `ADD IFR S P 28R NIMI6.OAK.SAU` files the route `NIMI6 OAK SAU` and sets the departure airport, so a subsequent `CTO` flies the filed SID. The route is a dot-joined token after the runway; a numeric token there is still the on-final distance.
- ARTCCs can mark per-airport taxiways the auto-router avoids in auto-taxi and "taxi to…" routing (e.g. OAK taxiway S), using one only when a destination is otherwise unreachable; explicit `TAXI` commands naming the taxiway are unaffected.

### Changed
- The ground-movement stack — taxi pathfinder, corner-fillet geometry, and ground navigator — was rebuilt from scratch using everything learned since the first release, for more realistic taxiing and far fewer aircraft stuck spinning in place or wandering off the pavement.

### Fixed
- Ghosting an aircraft (STARS AID + slew) that is already tracked by another position no longer steals the track from that position; the ghost is rejected with an ownership error. Ghosting an untracked aircraft, or one you already own, still works.
- ERAM `QT` (start track) and `QT D` (drop track) no longer take or drop a track owned by another sector without authorization; both are rejected unless the `/OK` logic-check override is included, which forcefully steals the track as documented.
- A helicopter given a bare `CTOPP` now lifts straight up into a hover and holds position (25 ft AGL) awaiting further instructions, instead of accelerating forward and drifting off along its parked heading. `CTOPP +0XX` holds at a higher AGL, and the directional forms (`CTOPP <hdg>` / `OC` / `DCT FIX`) now climb vertically before turning to depart.
- Training sessions paused for over an hour are now retired from the server even with users connected, ejecting them back to the room list with a notice.
- An IFR aircraft cleared for takeoff on a radar-vectors SID (e.g. NIMI6 off KOAK) no longer turns direct to the first enroute fix when the SID's published departure heading is missing from the current FAA CIFP cycle — for example during a procedure rename (NIMI5 → NIMI6) when the new id is briefly absent from the cycle's data. It now holds runway heading and awaits vectors, and recovers the published heading from a recently-cached prior CIFP cycle when one is available.
- Holding `F1` in CRC STARS (the beaconator) now shows aircraft callsigns, and CRC ERAM data blocks show the callsign instead of the beacon code.
- Aircraft cleared to cross a runway with `CROSS` now follow the painted taxi line through the crossing instead of cutting diagonally across the runway surface when the taxiway curves through the crossing (e.g. SFO H across 01L/19R).
- Aircraft cleared to cross a runway now cross at normal taxi speed and keep rolling all the way across, instead of slowing to a lower crossing speed or braking toward a stop at the far side before continuing onto the next taxiway.
- A runway crossing cleared before the aircraft reaches the hold line — an early `CROSS`, or an auto-cross taxi — is now flown as a proper crossing that tracks the painted taxi line across, instead of taxiing straight through; an aircraft still clearing the runway it just landed on is no longer treated as a new crossing of that runway.
- Ground taxi-route previews (the right-click route options and the route-drawing preview) now use the aircraft's actual performance category instead of always assuming a jet, so a turboprop, piston, or helicopter preview matches the route the taxi command will actually produce.
- When two aircraft's ground paths cross, the conflict resolver now stops one and lets the other proceed at normal taxi speed instead of slowing both to a crawl; an aircraft clearing the runway keeps priority over a taxiing aircraft crossing its path, and an aircraft giving way holds steadily instead of creeping forward.
- An aircraft still exiting the runway it just landed on, when given a TAXI whose route crosses that same runway, now taxis clear to finish its exit instead of incorrectly holding short of the runway it is leaving.
- Commands that combine a verb with a modifier — `RES CROSS 28L`, `RES HS B`, `CLAND NODEL` — are now accepted when typed in the command box, instead of being rejected with a misleading "callsign is not a recognized command" error; previously the modifier form only worked when split into separate commands (e.g. `RES; CROSS 28L`).
- An aircraft pre-cleared across an upcoming runway with a sequential `RES; CROSS <rwy>` no longer briefly flashes "holding short" of that runway before crossing — the crossing clearance now applies as soon as the aircraft resumes taxiing, rather than waiting until it reaches the hold line.
- Conflict alerts now fire between VFR aircraft at the standard STARS thresholds (3 NM / 1,000 ft), matching CRC, instead of only when their targets were nearly merged.
- The right-click **Command** entry on the radar, ground, and flight-list views now opens a focused popup you can type a command into.
- A VFR pattern aircraft told to FOLLOW traffic that is ahead of it (turning base or on final) now extends its downwind to fall in behind that traffic, instead of turning base at its own normal point and overtaking the aircraft it was told to follow. If it reaches its maximum downwind extension before it has spacing, it turns base and reports that the spacing is tight so you can re-sequence.
- The right-click menu for an aircraft holding short now offers to cross the runway it is actually holding short of, once. Previously the ground-map menu could repeat a nearby runway several times (e.g. four "Cross 28R" entries while holding short of 15/33), and the aircraft-list menu offered the departure runway instead of the one being held.
- A STARS primary or secondary scratchpad now rejects entries longer than the facility limit (3 characters, or 4 if enabled) instead of storing them, so a full callsign can no longer be set as one.
- A VFR aircraft with no filed destination now picks up your field as its implicit destination on pattern entry or landing, so it exits the runway and taxis after landing.

## v0.4.0-beta [2026/05/27]

### Highlights
- New vTDLS tab and browser app for pre-departure clearances. Auto-binds to the scenario's primary airport, switches between TDLS facilities, F12 sends the PDC, and the pilot accepts silently — no voice readback required.
- Speech recognition learned a large batch of FAA phraseology: cleared/expect LOC, LOC BC, VOR, and LDA approaches; named SID/STAR phraseology ("eagul five arrival" → EAGUL5); climb-via-SID; cross-fix altitude restrictions; pattern-entry approvals; runway-exit "turn left/right (taxiway)"; and several §3-7 taxi/ground synonyms.
- Opt-in speech-sample capture and Speech Debug window. Saves push-to-talk recordings with full pipeline traces (mic → Whisper → callsign → rule → LLM → final); multi-select export bundles selected recordings into a `.yaat-speech-sample.zip` to send to the devs.
- Compound commands accept `AND` and `THEN` as plain-English aliases for `,` and `;` — `CM 014 AND FH 090 THEN FH 180` works the same as the punctuation form; preserved inside `SAY` / `SAYF` text.

### Added
- Speech-sample capture and sharing: opt-in capture saves push-to-talk recordings and pipeline traces locally, the new Speech Debug window shows each session as a flowchart (mic → Whisper → callsign → rule → LLM → final) with playback and per-stage detail, and multi-select export bundles ticked recordings into a `.yaat-speech-sample.zip` to send to the devs — please share misrecognitions and false matches so we can keep improving speech recognition.
- Compound commands accept `AND` for `,` and `THEN` for `;` (case-insensitive); text inside `SAY` / `SAYF` is preserved verbatim.
- Bare `CROSS` clears the next uncleared hold-short on the taxi route, whether already holding short or still taxiing. `CROSS <target>` now also accepts taxiway and intersection names.
- `CROSS; HOLD` halts the aircraft right after it clears the far-side runway hold bars, so ground control can pick it up between parallel runways.
- Speech recognition understands cross-fix altitude restrictions ("cross CEPIN at/above/below five thousand", "at and maintain five thousand at two five zero knots" per §5-7) and chains "cross fix … cleared (type) approach". Pilot AI reads them back with the matching modifier.
- Speech recognition understands "climb via SID" and "climb via SID except maintain (altitude)" (FAA 7110.65 §4-3, §4-5, AIM §4-4). Pilot AI reads these back.
- Speech recognition understands "cleared (localizer / localizer back course / V-O-R / L-D-A) (runway) approach" (FAA 7110.65 §4-8), extending the existing ILS/RNAV forms. GLS still pending.
- Speech recognition tolerates adverbial wedges before takeoff/land clearances ("runway 28R shortened…", "full length…", "wind 270 at 15…", "at C5 intersection departure…", "change to runway 28R…") per FAA 7110.65 §3-9-7/10, §3-10. Modifiers are consumed; reduced landing distance is not modeled.
- Speech recognition understands pattern-entry approvals "straight in / left traffic / right traffic approved" (FAA 7110.65 §3-10-1).
- Speech recognition understands §3-7 taxi/ground synonyms: "continue taxiing via …" / "proceed via …" (= "taxi via …"), "across runway …" (= "cross runway …"), "hold for wake turbulence/traffic" (= "hold position"), and "behind (callsign)" (= "follow … on ground").
- Speech recognition understands "depart (fix) heading (degrees)" (FAA 7110.65 §5-6-6) and the "option approved" shorthand for "cleared for the option" (§3-10-11).
- Speech recognition understands "caution wake turbulence (traffic info)" (FAA 7110.65 §2-1-20); trailing traffic description is dropped.
- Speech recognition understands "expect (localizer / localizer back course / V-O-R / L-D-A) (runway) approach" (FAA 7110.65 §4-7-5), extending the existing ILS/RNAV/visual forms.
- Speech recognition understands named SID/STAR phraseology: "descend via the (STAR) arrival [, (transition) transition]", "(STAR) arrival" / "cleared (STAR) arrival", and "climb via the (SID) departure [except maintain (alt)]" (FAA 7110.65 §4-5, §4-7, §5-2, §5-5, AIM §5-4). Spoken names like "eagul five" / "eagle five" fuzzy-match to canonical CIFP IDs (EAGUL5), scoped to the aircraft's filed airports and the loaded ground layout.
- Speech recognition understands "maintain (speed) until (fix)" (FAA 7110.65 §5-7) and "cruise (altitude)" (§4-5, §6-6, AIM §4-4). `CRUISE`, `TAL`, and pilot-reported altitude now accept either shorthand-hundreds or literal-feet input.
- Speech recognition understands runway-exit instructions: "[if able] turn left/right (taxiway)" (FAA 7110.65 §3-10-9) and informal variants like "exit left/right [on (taxiway)] [if/when able]". Captured taxiway names are validated against the scenario's taxiway list.
- vTDLS pre-departure clearance: new **vTDLS** tab next to **Strips** in YAAT Client, plus a `/vtdls/` browser app on yaat-server. Auto-binds to the scenario's primary airport; Facility Menu switches between TDLS facilities; persistent dark mode. Nine-field PDC editor; Send (F12) broadcasts the pilot's ACARS message on a dedicated **TDLS** terminal channel. **View → vTDLS → New vTDLS Tab…** opens additional facilities in tabs or pop-outs for top-down TRACON ops.

### Removed
- The standalone **YAAT Flight Strips** installer (`YaatVStrips-*`) is no longer published — the same view ships inside YAAT Client as the Strips tab, and the browser version at `/vstrips/` stays available.

### Fixed
- A rejected `DCT`/`ADCT`/`FDCT` (e.g. to an unprogrammed fix) during an RV SID initial climb no longer drops the published vectors heading hold.
- Misheard NATO suffix letters in GA tail numbers (Whisper's "gulf" for "golf") no longer truncate the callsign; "november three four six gulf" resolves to N346G.
- Tower and pattern clearances accept runway-prefixed phrasing — "runway 28R cleared for takeoff" matches "cleared for takeoff runway 28R" (CTO, CLAND, LUAW, TG, LAHSO, MLT/MRT, ELD/ERD/ELB/ERB).
- "Make straight-in" and "enter straight-in" tower instructions parse to EF with the runway captured, with or without trailing "approach" (AIM 4-3-3).
- Arrival generators no longer silently drop spawns when a scenario's weight/engine combo has no curated aircraft types (e.g. Large+Piston) — the generator falls back to the nearest engine-matching bucket.
- Pop-out state (including the Terminal) and window positions now survive every app exit, including `Ctrl+C` in the launch script, File > Exit, and the confirm-exit dialog after closing with a scenario loaded.
- TAXI right after `PUSH A FACE …` no longer makes the aircraft spin a loop when it was already pointing the right way.
- `PUSH <taxiway>` now positions the aircraft on the taxiway itself instead of stopping short on the curved fillet from the parking ramp.
- Large jets at OAK JSX1 (and other tight nose-in parking spots) no longer orbit the ramp endpoint forever — the slow-turn alignment now fires for the narrower segments these spots use.

## v0.3.7-beta [2026/05/25]

### Fixed
- `DCT`/`ADCT`/`FDCT`/`AFDCT`/`TRDCT`/`TLDCT` (including queued `AT FIX`/`LV` variants) during an RV SID initial climb now amends the route instead of trapping the aircraft in the climb.
- Planned-restart session save now works when the checkpoint directory is a volume mount point — the swap stays inside a subdirectory so the mount point itself is never renamed.
- A server crash between the checkpoint swap's two renames recovers on the next start instead of deleting the orphaned data and losing the session.

## v0.3.6-beta [2026/05/23]

### Highlights
- Opt-in speech bubbles overlay SAY commands and RPO pilot transmissions on the Radar and Ground views — click a bubble to dismiss it.
- `ONHS DEL` auto-deletes a landing aircraft when it reaches its post-runway hold-short; `NODEL` cancels the queue and exempts the aircraft from scenario auto-delete too.
- Lateral commands (`ADCT`/`DCT`/`H`/`TL`/`TR`) issued during initial climb now amend the heading or route alongside the CTO-assigned altitude instead of cancelling the climb.
- Bare `CTO` on radar-vectors SIDs holds the published vectors heading all the way through the initial climb instead of dropping the hold around 400 ft AGL.

### Added
- Opt-in speech bubbles (Settings → Display → Overlays) overlay SAY commands and RPO pilot transmissions on the Radar and Ground views — click a bubble to dismiss it early.
- `ONHS DEL` queues an auto-delete that fires the instant a landing aircraft reaches its post-runway hold-short, with a trailing `*` on the datablock while armed.
- `NODEL` bare verb cancels a queued `ONHS DEL` and exempts the aircraft from scenario-level auto-delete too.

### Fixed
- `RES, CROSS <rwy>` while holding short of a different runway now pre-clears the upcoming crossing instead of failing with "Not holding short".
- The Strips workspace now outlines the currently-selected bay button in white so it's obvious at a glance which bay drives the rack area.
- Aircraft active in the scenario stay in the Aircraft List when a student drops a ghost track on them in CRC STARS (AID + slew).
- Issuing `ADCT`/`DCT`/`H`/`TL`/`TR` during initial climb no longer cancels the climb — heading and route amendments now apply alongside the CTO-assigned altitude.
- Radar datablock and tag now show the wake-turbulence class (e.g. `I/SR22`) for VFR cold-call aircraft and others without a filed flight plan type.
- Radar-vectors SID departures cleared with a bare `CTO` (no altitude assignment) now hold the published vectors heading all the way through the initial climb instead of dropping the hold around 400 ft AGL and turning direct to the first enroute route fix.
- Chained `EXT` / `EXT UPWIND` after a tower command (e.g. `COPT; EXT UPWIND` on final approach) now arms the upcoming upwind instead of being silently dropped.
- `DCT VPCBT; ERB 28R` and `AT VPCBT ERB 28R` no longer reject at typing time — deferred commands check feasibility when the trigger fires.
- Terminal panel filter box is wider, and clearing it now scrolls back to the bottom instead of jumping to the top.

## v0.3.5-beta [2026/05/23]

### Highlights
- New `OFL` / `OFR` commands dogleg a pattern aircraft 0.1–1.5 NM left or right for in-pattern spacing on upwind, crosswind, downwind, or base.
- Sequential commands like `TAXI E RWY 28R; CTO MRT` now auto-fire the takeoff clearance when the aircraft reaches the hold-short.
- `CM`, `DM`, and `SPD` issued mid-orbit or mid-S-turn now apply alongside the maneuver instead of cancelling it.
- Aircraft taxied to a destination runway via an angled connector (e.g. OAK W1 to RWY 30) now line up properly so the follow-up `CTO` rolls instead of stalling.

### Added
- `OFL` / `OFR` (`OFFSETL` / `OFFSETR`) doglegs a pattern aircraft 0.5 NM left or right (range 0.1–1.5 NM) for in-pattern spacing on upwind, crosswind, downwind, or base.

### Fixed
- Sequential compounds like `TAXI E RWY 28R; CTO MRT` now auto-fire the queued takeoff clearance when the aircraft reaches the hold-short.
- Session Report **Aircraft** tab now refreshes the Operation column (Departure / Arrival / Transit), filed route, and aircraft type the moment a flight plan is amended — previously the row stayed on the pre-amend values until some other aircraft event happened to invalidate the cache.
- A planned-restart prepare that fails partway through (disk full, I/O error, retry after a prior failure) no longer destroys prior session checkpoints or leaves rooms stuck paused. The server now writes checkpoints to a sibling staging directory and only swaps them into the live path after every room saves; on any failure, the live directory is left intact and paused rooms resume automatically.
- `EXT` (and `EXT UPWIND`) now arm the upcoming upwind when issued during a touch-and-go ground roll, pre-T/G final approach, or pre-takeoff.
- Issuing `CM`/`DM`/`SPD` to an aircraft mid-orbit (after `R360`/`L360`/`R270`/`L270`) or mid-S-turn (`ST`) no longer cancels the turn — altitude and speed clearances now apply alongside the lateral maneuver instead of tearing it down.
- `EF` on a parallel runway defaults to the side that keeps the downwind clear of the sibling (28R → right, 28L → left), so subsequent `COPT` or auto-go-around cycles stop overflying the parallel.
- Aircraft taxied to a destination runway via an angled connector (e.g. OAK W1 to RWY 30) no longer end up on the runway centerline during taxi, so the follow-up `CTO` lines up and rolls instead of stalling at the threshold.

## v0.3.4-beta [2026/05/22]

### Fixed
- Radar-vectors SID departures cleared with `CTO` during taxi hold the published vectors heading instead of turning direct to enroute fixes when the assigned runway was not set at clearance time.
- Radar-vectors departures on transitions with climb-before-vectors legs hold runway heading until 400 ft AGL, then apply the published vectors course.
- Amending a flight plan to add a runway-specific SID after an early `CTO` refreshes the stored departure clearance and vectors heading.

### Added
- Training sessions now survive planned server restarts. When the server announces a restart, an amber banner appears at the top of the main, radar, and ground windows with a live countdown ("Server restarting for planned maintenance — session resumes in ~30s"), command input freezes, and the active room id is remembered.

  After the server comes back, the client auto-rejoins to the same room with the scenario paused at the moment of save (aircraft, route, phase, strips, ASDEX, ERAM, line numbers, and in-flight RD/RDH coordination items intact); the banner briefly flashes green ("Reconnected to your room — session resumed at T+182s") then dismisses. The droplet deploy script (`deploy-to-droplet.ps1`) opts in by default — pass `-SkipSessionSave` for an emergency deploy that drops active rooms.

## v0.3.3-beta [2026/05/22]

### Highlights
- Changing the expected approach runway now updates the STAR transition on the navigation route instead of leaving fixes from the previous runway.
- Re-issuing approach, runway, or routing commands no longer leaves obsolete STAR or approach fixes stacked on the route.
- Assigning a runway to an airborne arrival refreshes the STAR transition; changing destination clears arrival routing without canceling departure taxi.

### Fixed
- `EAPP` for a different runway removes STAR fixes from the prior runway transition instead of leaving the old path in the route.
- Superseding `CAPP`, `RWY`, `DCT`, `APT`, or `JFAC` (and a second deferred `CAPP`) drops stale approach fixes from the navigation route instead of stacking them.
- Airborne `RWY` assigns the arrival runway and refreshes the STAR transition; `APT` to a new airport clears arrival routing without canceling departure taxi.

## v0.3.2-beta [2026/05/21]

### Highlights
- Session Report now has an **Aircraft** tab — one row per aircraft that passed through your airspace, with operation, filed route, status, finding counts, and a one-line coaching note. Rows stay listed after landing, handoff, or drop.
- **Finding and command markers** on the rewind timeline bar — color-coded ticks (red Safety, amber Warning, blue Coach) for findings, plus grey ticks for every dispatched command. Click any marker to rewind. From the Aircraft tab, "Show on Timeline" filters the rail to a single callsign and jumps to its spawn time.
- `EAPP` now assigns the destination runway and extends the active STAR — telling a pilot to "expect ILS 30" sets arrival runway 30 and threads the STAR's runway-transition fixes into the live route, matching real-world phraseology.
- **"Show flight path"** now draws procedure vector tails and expected approaches on the radar — a 5 nm arrow off the last STAR fix for radar-vector procedures (WNDSR2, NIMI5, …), and a separate IAF/transition → FAF → threshold line for any aircraft with `EAPP` set but not yet cleared.

### Added
- Session Report → **Aircraft** tab — one row per aircraft that has entered the session, showing operation (Departure/Arrival/Transit), filed route, spawn/completion times, status (Active / Landed RW / Handed off …), finding counts broken out by severity, and a one-line coaching note. Aircraft stay listed in the tab after landing, handoff, or drop so you can review every aircraft that passed through your airspace.
- **Marker overlay on the rewind timeline bar** — finding markers from the session report render as color-coded ticks (red Safety, amber Warning, blue Coach) above the scrub slider. Click a marker to rewind to that moment; hover for the finding title and timestamp. Refreshes every 5 seconds while a scenario is loaded.
- Session Report Aircraft tab → **Show on Timeline** — selects an aircraft, clicks the button, and the main timeline bar filters markers to that callsign's findings only and rewinds to that aircraft's spawn time. A "Filter: <callsign> ×" pill on the timeline bar clears the filter.
- **Command markers on the timeline rail** — each successfully-dispatched aircraft command shows up as a thin grey tick on the marker rail at the time it was issued. Click to rewind, hover to see the canonical command and recipient. Findings and commands share the rail; commands sit slightly lower so they don't compete with the colored finding ticks. The active filter (when set from the Aircraft tab) also narrows command markers to the selected callsign.
- **`EAPP` now assigns the destination runway and extends the active STAR** — telling a pilot to expect a specific approach (e.g. `EAPP I30`) sets `DestinationRunway` to that approach's runway, matching real-world phraseology where "expect ILS Runway 30 approach" implies arrival runway 30.

  If a STAR is already loaded, its runway-transition fixes for the new runway (e.g. HOPTA → ALLXX → CRSEN on WNDSR2 RW30) are appended to the live navigation route — so the published radar-vector tail enters the route immediately, without waiting for `CAPP`. A `JARR` issued after `EAPP` (no prior `RWY`) also picks up the runway transition now. Bare `CAPP` still resolves from `ExpectedApproach` and commits the runway as before.
- **Show flight path now displays vectors and expected approaches** — for an aircraft on a STAR that ends in a published radar vector (the trailing `FM`/`VM`/`VA` leg on procedures like KOAK's WNDSR2, OAKES3, EMZOH4, PIRAT3), the radar draws a 5 nm arrow off the last STAR fix on the published heading. Same treatment for radar-vector SIDs and for pure-heading aircraft with no upcoming fix.

  Additionally, if `ExpectedApproach` is set but the approach hasn't been cleared yet, the expected approach is drawn as a separate, non-connecting line — IAF/transition → FAF → runway threshold, with the FAC extended backward 5 nm when no transition is named so you can see where to vector the aircraft. Both segments share the aircraft's allocated path color.

## v0.3.1-beta [2026/05/21]

### Fixed
- Radar-vectors SIDs (NIMI5/6 out of KOAK) no longer turn the aircraft toward the post-SID route the moment radar identity moves to departure — the heading hold now releases on the actual `CT`/`FCA` handoff, so tower students get the full window between liftoff and frequency change to work comms before the turn starts.

## v0.3.0-beta [2026/05/19]

### Highlights
- Rating-gated training scenarios. ARTCC scenarios marked `Student3`, `Controller1`, or `Instructor1` (OTS, advanced, or instructor material) stay hidden in the picker until you enter a training access key — facility TAs hand out keys per ARTCC.
- Inline "N scenarios hidden — requires training access key" note on the ARTCC tab when scenarios you don't have a key for exist for your facility.
- New `Settings → Identity → Training access key` field. Three hierarchical tiers (S3, C1, I1) — a higher-tier key automatically unlocks everything below it.

### Added
- `Settings → Identity → Training access key` — masked field for the per-ARTCC key your facility TA hands out. One key, no prefix; the server tells the client which tiers it unlocks. Three tiers exist (S3, C1, I1); a higher-tier key hierarchically unlocks all lower-tier scenarios as well.
- Server-side scenario enumeration for the ARTCC tab. The client receives only the scenarios its key unlocks; hidden ones never reach the wire. Local-tab JSON loads are unchanged — no key required, dev workflow preserved.
- Inline "N scenarios hidden" affordance on the ARTCC tab when one or more scenarios were filtered by the gate.

### Changed
- `LoadScenarioWindow` ARTCC tab fetches from the YAAT server instead of vNAS directly. The rating dropdown is gone (server filter supersedes it); the facility dropdown stays.
- ARTCC-tab loads send only the scenario id to the server, not the JSON body. The server resolves the canonical scenario data from its own catalog and applies the rating gate against that — client-side edits to a downloaded scenario file no longer affect the gate decision on this path.

## v0.2.6-alpha [2026/05/18]

### Highlights
- Aircraft on final without a landing clearance now flash a red `NoLndgClnc` line on the radar datablock — opt out under Settings → Display → Radar Display.
- `View → Window Profiles` saves and restores named window arrangements (geometry, dock/pop-out state, DataGrid columns) — switch between GC/LC layouts in one click.
- Solo training adds a pilot go-around probability slider (0–100%) so each AI aircraft entering final may spontaneously go around.
- `RES CROSS rwy...` pre-clears upcoming runway crossings and `RES HS target...` adds or promotes hold-shorts on the rest of the taxi route.

### Added
- Aircraft approaching final without a landing clearance flash a red `NoLndgClnc` on the radar datablock — opt out under Settings → Display → Radar Display.
- `View → Window Profiles` saves and restores named window arrangements (geometry, dock/pop-out state, DataGrid columns) — quick switch between GC/LC layouts.
- Aircraft List grid has a new `Name` column (next to `Type`) showing human-readable aircraft types — `C172` → "Cessna Skyhawk 172", `B738` → "Boeing 737-800".
- Solo training: pilot go-around probability slider. Each AI aircraft entering final approach now rolls once against a per-approach percentage (0–100) and spontaneously goes around if the roll succeeds. Set a global default in `Settings → Scenarios`; override per-scenario from the scenario setup dialog (when it appears) or the live session settings flyout (the per-scenario value persists on either path). Defaults to 0% (existing behavior unchanged).
- `RES [CROSS rwy...] [HS target...]` resumes taxi with optional CROSS (pre-clear crossings) and HS (add/promote hold-shorts) modifiers on the rest of the route.

### Fixed
- Radar datablocks, EuroScope tags, and right-click menus now show the aircraft type when no flight plan has been filed — they fall back to the physical type that the Aircraft List already displays.
- Partial-callsign prefixes that match multiple aircraft now list the candidates (e.g. `"N12" matches multiple aircraft: N1234, N1256`) instead of saying `"N12" is not a recognized command`.
- Aircraft list Info column now names the runway actually being crossed instead of the departure runway while an aircraft taxis across one.
- IFR aircraft on radar-vectors SIDs (e.g. NIMI5, OAK6 at OAK) no longer turn back toward the departure airport after takeoff. The route-expander's "emit all transitions on mismatch" fallback was fabricating a route like `CCR, OAK, PYE, OAK, SAC, OAK, SAU, OAK, SGD, OAK, FESIK, …` for a filed `NIMI5 OAK V6 SAC` because vNAS encodes those SIDs' adapted-route hints as synthetic transitions.

  Flight-plan callers now suppress that fallback, so the route is just the V6 airway fixes (or, for a `NIMI5 OAK <fix>` route, just the direct fix).
- TERM CTL via CRC STARS now actually releases the track. Previously, dropping a track that you had created via DA/VP (or AID + slew) immediately re-acquired on the next tick because the FP-creator auto-track entitlement was never consumed. Controllers had to retry TERM CTL repeatedly or delete the aircraft to get rid of it. Now a manual DROP consumes the entitlement, so the drop sticks.
- `MLT 28L` (or `MRT 28R`) issued mid-pattern after a touch-and-go on the other runway no longer leaves the aircraft turning toward the old pattern side. The handler now rebuilds the chain from the current leg with the new direction, and inserts a midfield crossing when the aircraft ends up on the wrong physical side of the new runway — matches what `ELD 28L` would have done.
- An aircraft cleared to land that was then given `ERB`/`ELB` mid-rollout no longer re-accelerates down the runway. The post-landing branch in the phase runner was keying on `TrafficDirection`, which `ERB` restores after `CLAND` clears it; routing is now keyed off the actual terminator phase (`LandingPhase` → exit; `TouchAndGoPhase`/`StopAndGo`/`LowApproach` → auto-cycle).
- Touch-and-go aircraft now roll on the runway for a realistic 6-10 s before lifting off again, instead of bouncing back into the air after only a couple of seconds. Stop-and-go aircraft pause at full stop a bit longer too (#8).

## v0.2.5-alpha [2026/05/16]

### Highlights
- Removed the bogus "holding outside the charlie, awaiting two-way" radio call from solo-mode VFR aircraft.
- Pilot readbacks for `ERD`/`ELD`/`ERB`/`ELB`/`MLT`/`MRT` and `EXT` now include the runway and the correct pattern leg.
- VFR cold-call check-ins recognize `KOAK`-style destinations as inbound for landing and say so instead of "request transition".
- Edit Arrival Generators dialog now shows the correct runway in its per-generator dropdown.

### Fixed
- Re-sending the same compound command no longer emits a spurious "queue cleared by … (lost: …)" warning listing the blocks the same dispatch is about to re-enqueue. The warning now only names blocks that were truly dropped — i.e. ones whose canonical form isn't repeated in the new compound.
- `EXT` readback now matches the leg the aircraft is actually on, and includes the runway. Bare `EXT` to a downwind aircraft used to read back "extend upwind" because the parser leaves the leg null and the verbalizer fell to the first-declared rule. Now reads back as "extend downwind runway two eight right".
- Pilot readbacks now include the runway when one was assigned. `ERD 28R` reads back as "enter right downwind runway two eight right …" instead of just "enter right downwind …". Same fix for ELD, ERB, ELB, MLT, MRT and any other pattern-entry command that carries a runway.
- Pilots now re-prompt after 90 seconds (down from 5 minutes) when a controller's only response was a bare `STBY`/`ROGER`. A `ROGER` doesn't fulfill a landing or taxi request — the pilot was sitting silent far too long before re-asking.
- VFR cold-call check-ins now correctly say "inbound for landing" when the flight plan's destination is the primary airport but uses the `K`-prefixed ICAO form (e.g. `KOAK` vs scenario id `OAK`). Previously the K-prefix mismatch routed every K-filed inbound through the "request transition" phrasing.
- Solo-training VFR aircraft no longer narrate "holding outside the charlie, awaiting two-way" when their projected track would enter Class B/C airspace. The aircraft still slows and orbits to respect the boundary, but does so silently — real pilots don't announce their own avoidance manoeuvres on the radio.
- Edit Arrival Generators dialog now displays the correct runway for each generator. The dropdown was being populated by splitting runway names on `/`, but ground-layout runway names use ` - ` (e.g. `28R - 10L`), so the loaded value (`30`, `28R`) never matched a dropdown entry and the field rendered blank.

## v0.2.4-alpha [2026/05/13]

### Highlights
- `TAXIAUTO <runway|@parking>` auto-routes the taxi from the aircraft's current position — runway form heads to the full-length lineup.
- Right-clicking a taxiing aircraft now offers `Break conflict` (15-second override of the ground-conflict slowdown) and, when a runway is already assigned, the full `Cleared for takeoff …` submenu — pre-clear a takeoff while the aircraft is still taxiing.
- Right-click a runway threshold on the ground view to open the same taxi menu as the hold-short node, with a `RWY {end}` hover label confirming which runway is targeted.
- Ground aircraft converging on a taxiway no longer freeze each other at near-zero ground speed; ground datablocks now flag held aircraft as `HOLD` (HOLDPOSITION) or `→CALLSIGN` (GIVEWAY).

### Added
- `TAXIAUTO <runway|@parking>` auto-routes the taxi from current position; the runway form targets the full-length lineup.
- Right-clicking a taxiing aircraft now exposes `Break conflict` (issues `BREAK` to override the ground-conflict speed limit for 15s) and, when a runway is already assigned, the full `Cleared for takeoff …` submenu so a CTO can be pre-issued mid-taxi.
- Hovering a runway threshold marker shows a `RWY {end}` label so the controller can confirm which runway is about to be targeted before clicking.
- Right-clicking a runway threshold marker now offers `Draw taxi route…`, `Custom taxi…`, and `Warp here` alongside the taxi-for-takeoff variants — same actions as right-clicking the corresponding hold-short node.

### Changed
- Ground view runway thresholds and runway hold-shorts show a hand cursor on hover when an aircraft is selected; right-click on a runway threshold opens the same Taxi menu as left-click.
- The taxi-submenu labels that read "Takeoff RWY 28R" now read "For Departure 28R" — they're a taxi destination, not a takeoff clearance.
- `Resume taxi` is only offered when the aircraft has an unfinished taxi route assigned. Aircraft holding after pushback or after exiting a runway without a pending taxi command no longer show the option (RES wouldn't do anything).
- Ground datablocks show a status suffix when an aircraft is held: `HOLD` for a `HOLDPOSITION` and `→{CALLSIGN}` for a `GIVEWAY`. The right-click menu now carries a header line ("Held: position" or "Yielding to: SWA123") so the controller-anticipation relationship — "behind the SWA taxiing left to right, taxi via B C D" — is visible everywhere the operator looks.

  The ground conflict detector also distinguishes controller-issued GIVEWAY pairs from anonymous stationary obstacles in its DebugSink output ("[Pair] ControllerGiveWay N123→SWA456").

### Fixed
- Two aircraft converging on the same taxiway from different feeders no longer pin each other at near-zero ground speed for an extended period. Ground-conflict detection was rewritten around a single-pass pair classifier: each pair maps to exactly one of `SameEdgeTrailing` / `SameEdgeHeadOn` / `Converging` / `Crossing` (plus the stationary / pushback cases), and only one resolver runs. Bundled S1-OAK practical exam regression test covers SWA863 / NKS743 on taxiway U.
- Same-edge head-on no longer mutually stops both aircraft. A deterministic holder is picked (aircraft with more route remaining, tie-broken by callsign) so one proceeds and one waits, instead of both freezing forever on a single-lane segment.
- A pinned ground aircraft (gs ≈ 0 with no controller hold) now reclassifies as a stationary obstacle, so other traffic can pass laterally beside it with wingspan clearance. Closes the systemic "stuck pair won't unstick" failure mode.
- Controller-held aircraft (`GIVEWAY`, `HOLDPOSITION`, `BEHIND`) are now treated as stationary obstacles by the conflict detector. A `GIVEWAY`-held aircraft on a taxiway no longer blocks passing aircraft via closing-proximity when there's lateral wingspan clearance.
- Same-edge same-direction trailing now uses the real distance from the aircraft to the segment's target node. Previously both aircraft compared the full edge length and the trailer was effectively picked by aircraft list order.
- Aircraft taxiing out of OAK parking no longer orbit the ramp at sharp corners; all OAK parking spots reach a runway hold-short reliably.
- Aircraft no longer snap their heading when given a TAXI command after pushback or at parking when the route's first segment heads away from the aircraft's current direction. The navigator now traces a slow-turn from the current pose to the segment start tangent at nose-wheel turn radius and walking pace, instead of writing the arc tangent into the heading at first tick.
- Window geometry now persists across in-app updates. Velopack's restart bypassed Avalonia's window-closing pipeline, so the per-window save (hooked via `Window.Closing`) never ran; geometry is now flushed for all tracked windows before `ApplyUpdatesAndRestart` hands off.

## v0.2.3-alpha [2026/05/11]

### Highlights
- Aircraft right-click menus now offer a Favorite Commands submenu that runs your active favorites against the clicked aircraft.
- Aircraft List title shows pending delayed-spawn count (or "No pending spawns" once they've all fired).
- IFR `CTO` restricted to bare `CTO` (follow SID) or numeric heading vector — pattern/runway-relative modifiers are now rejected with an explanation.
- IFR departures hold runway heading at liftoff and only start the assigned vector past the departure end and above 400 ft AGL (TERPS).

### Added
- Aircraft List title shows the pending delayed-spawn count; reads "No pending spawns" once the last delayed aircraft fires.
- Aircraft right-click menus (aircraft list, ground, radar) include a Favorite Commands submenu that runs the active favorites against the clicked aircraft.

### Changed
- IFR `CTO` only accepts bare `CTO` (follow SID) or `CTO` with a numeric heading vector. Pattern and runway-relative modifiers (`MRC`/`MRD`/`MR{N}`, `MLC`/`MLD`/`ML{N}`, `MRH`/`MSO`/`RH`, `OC`, `DCT`/`TLDCT`/`TRDCT`, `MLT`/`MRT`) are now rejected on IFR aircraft with a message explaining the restriction.

### Fixed
- IFR departures no longer turn off the runway at liftoff. The assigned heading vector is held on runway course through `TakeoffPhase` and applied by `InitialClimbPhase` only after the aircraft is past the departure end of runway AND at or above 400 ft above field elevation (TERPS criterion). Matches the VFR deferral already in place per AIM 4-3-2, with a 400 ft floor in place of pattern altitude − 300 ft.
- Altitude and speed commands (`CM`/`DM`/`SPD`/`RFAS`/`RSP`/`DSR`/`M`) are additive across the takeoff climb, the go-around, the visual follow, and final approach outside 5 nm — adjusting an altitude or speed no longer cancels the active phase's heading, follow target, or missed-approach climb.
- Minimized pop-out windows preserve their restored position and size across app restarts.
- Aircraft List Info column shows the taxiway intersection at hold-short — e.g. "Holding short 28R @ E" or "Holding short of E on C".
- `CTO MR<n>; DCT FIX` (or `ML<n>`) now takes the short way to the next fix after the departure turn rolls out.
- Jets starting at parking with a preset `TAXI` command no longer spin at the first ramp corner.
- `FOLLOW` clears any prior `EXT` on upwind/crosswind/downwind so the follower stops extending and sequences behind the leader.
- `FOLLOW` no longer auto-cancels with "unable to catch up" when the lead is ahead on a later pattern leg (e.g. lead on final, follower on downwind).
- `FOLLOW` on upwind and crosswind now adjusts the follower's speed for spacing and drops the target when the lead despawns or lands — same behavior as downwind.

## v0.2.2-alpha [2026/05/09]

### Highlights
- `EXT UPWIND/CROSSWIND/DOWNWIND` (also `EXTEND`) targets a specific pattern leg, with one-leg rollback if issued just after the turn.
- Standalone `yaat-crc-config` tool adds YAAT environments to CRC without installing the full client (~200 KB).
- Audio settings tab routes pilot text-to-speech and the SAY/warning chime to a chosen output device.
- Ground view rotation persists per airport across scenarios; RESET preserves it, Shift+Click RESET includes it.

### Added
- `EXT UPWIND/CROSSWIND/DOWNWIND` (also `EXTEND`) targets a specific pattern leg; rolls back one leg if issued just after the turn started.
- Settings adds an Audio tab pairing microphone selection with a new output-device picker that routes pilot text-to-speech and the SAY/warning chime.
- ARTCC `WakeDirectives` folders let facilities adjust Session Report wake scoring for documented local waivers and wake-advisory directives.
- Standalone `yaat-crc-config` tool adds YAAT environments to CRC without installing the full client — single ~200 KB binary released under `crc-config-v*` tags.
- Favorites pop-out has an Always on Top checkbox in Settings, alongside a title-bar system menu item on Windows and a Window → Always on Top entry in the macOS menu bar; same toggles are available for the existing pop-outs.
- Ground view rotation persists per airport regardless of scenario; RESET preserves rotation, Shift+Click RESET includes it.

### Changed
- Landing aircraft prefer a later same-side runway exit over an earlier opposite-side one, including when the closer same-side option is occupied.

### Fixed
- Student and Instructor connections to YAAT now display with the `(S)` and `(I)` prefix in CRC's controller list, instead of always appearing as plain Controller.
- `WARPG` and `WARP` work in any phase — no longer rejected when the aircraft is holding short, taxiing, or on approach.
- STARS no longer flashes Conflict Alert for two aircraft on parallel finals at an internal airport — the runway approach corridor suppression is now purely geometric and applies to every track inside it, including VFR pattern traffic on visual finals.
- `ELB`/`ERB` from long range now holds altitude on the base leg and descends along the glide path on final.
- Vector commands (FH, TR, CM, SPD) now clear the follow target, so the Aircraft List no longer keeps a stale "following X" prefix.
- `FOLLOW` issued from upwind or crosswind on a same-runway pattern circuit no longer routes the follower back through pattern entry — it just sets the follow target like it does from downwind/base/final.
- Pattern-phase followers now drop the follow target — with the matching pilot transmission — when the lead leaves the area (despawn), lands, or pulls away faster than the follower can catch. Previously the "following X" tag could linger for minutes after the lead was gone.
- `FOLLOW` no longer slows the follower (or extends downwind) when the lead is on the same runway but pattern-flow-behind — e.g. follower is on Downwind while the lead is still on the pattern entry feeder, or follower is further along the same leg. Holds baseline pattern speed until the lead actually catches up.
- Taxi routes through sharp curves at taxiway junctions (e.g. OAK J at K) now slow for the corner instead of spinning past it.
- Pattern direction set by `MLT`/`MRT` now survives heading vectors and single-approach `ERB`/`ELB`/`EF` clearances; subsequent circuits revert to the original side.
- `RFAS`, `S`, `NS`, and `DSR` issued during a pattern leg now adjust speed without cancelling the leg.
- `TAXI` commands without a destination now hold once the aircraft enters the last named taxiway, instead of walking it to its dead-end.
- STARS shows track history dots behind each aircraft on CRC; the trail stays visible across pauses.
- Toggling Auto Cross-Runway mid-session now applies to aircraft already taxiing — turning it on pre-clears their remaining runway crossings, turning it off re-arms only the crossings AutoCross had cleared.

## v0.2.1-alpha [2026/05/09]

### Highlights
- `CWT`, `CTO ... CWT`, and `CLAND ... CWT` issue caution wake turbulence; Session Report flags missing wake-advisory proof.
- Session Report adds runway-separation scoring for same-pavement, intersecting, and converging operations, plus projected/intersecting wake intervals and Class C outer-area service.
- Generated arrival callsigns now match destination and aircraft type using recent airport service data and fleet matching.
- Solo-training initial contact rules support ARTCC-specific handoff timing, position-type pairs, and exact callsign exceptions.

### Added
- Arrival generators use recent airport-service data and fleet matching so callsigns fit both destination and aircraft type.
- `CWT`, `CTO ... CWT`, and `CLAND ... CWT` issue caution wake turbulence and feed Session Report proof scoring.
- Session Report adds Class C outer-area service, no-minima advisories, structured RFIS field proof, and transferred-away aircraft filtering.
- Session Report scores projected/intersecting flight-path wake intervals and missing wake-advisory proof.
- Session Report scores reciprocal same-pavement, intersecting, and nonintersecting converging runway operations with FAA-grounded runway-separation evidence.
- Solo-training initial contact rules now support ARTCC-specific handoff timing, position-type pairs, and exact callsign exceptions.

### Fixed
- The terminal-panel settings flyout now populates correctly after scenario load, room join, and scenario-default auto-delete.
- Recording replays preserve generator-spawned aircraft so callsigns and aircraft state stay stable across generator changes.
- Scenario and replay loads no longer race when multiple missing aircraft profiles use sibling fallback.
- Structured RTIS and SAFAL proof resolve targets from the full live and replay aircraft snapshot.

## v0.2.0-alpha [2026/05/08]

### Highlights
- Solo training mode — type natural-language ATC and YAAT plays the pilots, with optional Piper voices, plain-English readbacks, paced arrivals, and typed commands that persist across runs.
- Live Session Report — separation, wake, traffic-advisory, and Class C scoring grounded in 7110.65; opens non-modal so you can keep working the radar.
- `CT [target]` / `FCA` / VFR `CM A/B025` — new pilot dispatch verbs: contact next controller (auto-resolved, or by callsign/freq/TCP), VFR sign-off without handoff, and at-or-above / at-or-below altitude restrictions.
- Favorite commands pop-out — fixed-grid panel with categories, airport scope, colors, sizing, ground overrides, batch blanks, and drag rearranging.

### Added
- `CT [target]` tells the pilot to contact the next controller — accepts callsign, frequency, or TCP, or auto-resolves with no argument. Identifies the target by published radio name (e.g. "NorCal Approach"); the terminal shows the digit frequency ("125.35") while TTS speaks digit-by-digit.
- `FCA` issues the VFR frequency-change-approved dismissal — pilot signs off without a follow-on handoff.
- VFR altitude restrictions support `CM A/B025` and `CM A/B2500` for at-or-above and at-or-below clearances.
- Solo-training VFR pilots hold outside FAA Class B/C airspace until `CLBRV` clearance or `STBY`/`ROGER` contact is established. Terminal renders as "Class C / OAK"; TTS speaks "the charlie / Oakland Airport".
- Solo training mode accepts typed natural-language ATC commands, syncs across rooms and recordings, persists across runs, and labels windows as Solo/RPO mode.
- Solo-training pilot voices use the optional Piper pack with per-aircraft speakers, radio effects, and logged TTS text for review. Custom-fix friendly names (e.g. `OAK30NUM` → "Oakland Runway 30 Numbers") and `FixPronunciations/*.json` entries (e.g. `VPCOL` → "Oakland Colliseum") flow into TTS instead of being spelled letter-by-letter.

  Pilot transmissions appear as delayed `SAY` radio transcripts (clear-of-runway, going-around, lost-sight-of-traffic, follow-target-landed, unable-to-catch-up, unable-to-exit, holding-short-crossing, no-clearance short-final reminder) while command confirmations stay immediate. Tower students now hear pilot speech that previously appeared only as orange terminal warnings.
- Solo-training readbacks now shorten safe altitude, heading, speed, and direct-to responses as frequency load rises.
- Scenario setup and the command-bar gear flyout pace solo parking call-ups by interval and adjust generated arrivals live.
- Solo-training pilots repeat pending taxi, departure, landing, approach, and airspace-entry requests until handled, waiting longer after `STBY`/`ROGER`.
- Solo-training pilots warn near DA/MDA and go around at published minimums if landing clearance is still missing.
- Solo-training pilots answer rejected live maneuver clearances with an audible `unable` readback and reason when available.
- Solo training adds a live Session Report with FAA-grounded separation scoring, coaching notes, approach outcomes, and runway statistics.
- The Session Report now scores actual same-runway separation losses for departures and arrivals using 7110.65 SRS rules.
- The Session Report now scores same-runway and close-parallel wake losses using 7110.65 CWT interval and mile-based minima.
- The Session Report now scores structured traffic advisories and safety alerts with `RTIS ...` and `SAFAL ...`, while RPO shorthand remains outside solo scoring.
- The Session Report now scores Class C IFR/VFR separation from FAA AIS airspace geometry and 7110.65 §7-8-3 instead of treating raw conflict-alert state as a scoring standard.
- Speech settings separate STT and TTS into collapsible panels, and TTS includes Piper voice-pack install and remove controls.
- Favorite commands now support a fixed-grid pop-out panel with categories, airport scope, colors, sizing, ground overrides, batch blanks, and drag rearranging.
- The user guide now explains compound-command sequencing, conditional triggers, speed `UNTIL`, and queue/phase clearing.
- A standalone Solo Training guide now explains pilot requests, pacing controls, safeguards, solo/RPO command differences, scenario-author notes, the recommended CRC + popped-out YAAT terminal layout, and Discord docs posting.
- Session Report opens as a non-modal window so the controller can keep working the radar while it refreshes.

### Fixed
- Command history stores entries uppercase and collapses case-only duplicates.
- Speed `UNTIL` accepts aliases and fires staged speed changes while earlier speed or phase-controlled work continues.
- Generated piston arrivals (Cherokee, Skyhawk) decelerate and touch down at piston speeds (~70 kt) instead of jet speeds and overshooting the runway.
- Generated airline callsigns match operator fleet — regional carriers no longer pair with widebodies, single-fleet carriers no longer get Cherokees.

## v0.1.17-alpha [2026/05/06]

### Highlights
- Up-arrow command recall now persists per scenario across restarts (last 50 entries) — switching scenarios swaps the recall list with it.
- Aircraft list right-click on a delayed spawn is now trimmed to **Spawn now**, **Change spawn delay** (preset offsets 15s–10m or custom like `2m15s`), and **Delete** — no control commands or flight plan editor until the aircraft actually spawns.
- VFR `ADD` cold-call spawns now behave like real cold calls: blank CID and BCN in the Flight Data editor, parking spawns sit on transponder **Standby** until taxi.
- ASDE-X now shows **Standby** aircraft as a primary-only cyan diamond (no callsign, no datablock) instead of a fully-correlated white icon.

### Added
- Up-arrow command recall now persists **per scenario** across client restarts (last 50 entries, newest first). Switching scenarios swaps the recall list with it; commands typed without an active scenario stay in memory only.

### Changed
- Aircraft list right-click on a delayed (deferred) spawn now shows only **Spawn now**, **Change spawn delay** (preset offsets 15s / 30s / 1m / 2m / 5m / 10m, plus a custom input that accepts `90`, `2m15s`, `1h30m`, etc.), and **Delete** — control commands, track/squawk/ask-pilot/coordination submenus, and the flight plan editor are hidden until the aircraft actually spawns.

### Fixed
- VFR `ADD` cold-call spawns no longer pre-fill **CID** or **BCN** in the CRC Flight Data editor — both stay blank until the controller files via `DA` / `VP`. Previously the editor showed the auto-assigned CID and `BCN 0000`.
- VFR `ADD` cold-call spawns at parking are now on transponder **Standby** until the pilot powers up for taxi. Airborne and on-runway VFR ADD spawns continue to squawk Mode C / 1200 (real-world airborne /1200 traffic is altitude-reporting).
- ASDE-X now shows **Standby** aircraft as a primary-only cyan diamond (no callsign, no datablock) instead of a fully-correlated white aircraft icon. Real ASDE-X can't correlate a target to a track without a Mode A/C reply.
- YAAT Client ground view shows **SqStby** (no strikethrough) under Standby aircraft instead of a struck-through `ModeC` label. Same indication, easier to read.
- `DA` / `VP` typed without an equipment suffix (e.g. `DA SR22 050`) now defaults the suffix to `/A` per FAA convention. Typing `SR22/G` still overrides to `/G` as before.
- Generated VFR N-numbers now match FAA format: 5 alphanumeric characters with at most two trailing letters (e.g. `N12345`, `N1234A`, `N123AB`).

## v0.1.16-alpha [2026/05/05]

### Highlights
- **Scenario → Edit Arrival Generators...** edits the live arrival-generator list during a session — add/remove/tune entries, **Apply** pushes to sim immediately, **Save As** writes a new scenario JSON.
- YAAT's flight-plan editor now mirrors CRC: beacon recycle button, Create/Amend label, equipment defaults to `A`, `RMK/` round-trip, input masks.
- `DA` / `VP` / beacon-reroll now only set the *assigned* beacon — the aircraft keeps squawking the previous code (e.g. 1200) until you issue `SQ`, matching real CRC behavior.
- `TAXI` issued to an aircraft already holding short of a runway now implicitly clears the first crossing of that same runway — no separate `CROSS` needed.

### Added
- **Scenario → Edit Arrival Generators...** edits the live arrival-generator list — add/remove/tune entries, **Apply** pushes to sim immediately, **Save As** writes a new scenario JSON.

### Changed
- YAAT's flight-plan editor mirrors CRC: BCN recycle button, Create/Amend label, EQ defaults to `A`, RMK/ round-trip, input masks.

### Fixed
- Cold-call aircraft (squawking 1200 with no filed flight plan) now show every editable field blank in the CRC Flight Data editor. Previously the editor synthesized `EQ=A`, `SPD=<current ground speed>`, `ALT=VFR/<current altitude>`, `RMK=/v/` so a cold target read like a filed VFR plan.
- DA / VP / beacon-reroll now only set the *assigned* beacon code; the pilot keeps squawking the previous code (e.g. 1200) until the controller issues `SQ` (or equivalent) and the pilot complies. FP-creator autotrack fires once the squawk match happens — matching real CRC behavior.
- DA / VP no longer fill the altitude, speed, or remarks boxes from the aircraft's current state when the controller didn't type those fields. The altitude box now follows CRC's grammar: `VFR` (VFR rules, no altitude), `VFR/045` (VFR rules + altitude), `045` (IFR + altitude), blank (IFR, no altitude).
- VFR `ADD` spawns now appear as cold calls — blank flight plan, squawking 1200 — matching scenario-driven cold calls; controllers file the FP via `DA` / `VP` after the aircraft is in the system.
- A `TAXI` command issued to an aircraft already holding short of a runway now implicitly clears the first crossing of that same runway — the controller no longer needs a separate `CROSS` to send the aircraft through. The taxi response acknowledges the implicit cross (e.g. *Taxi via B RWY 28L (cross 28R/10L)*); subsequent crossings on the new route still require explicit clearance.
- Strip and separator commands sent from the strips UI / CRC vStrips are now addressed by id — duplicate first-line text on half-strips no longer fails `HSD`/`HSA`/`HSO`/`HSS`/`HSM` with a multi-match error, and scanned full-strip copies (`STRIP_<callsign>_<short>`) can be deleted, offset, annotated, and pushed independently of their originator.

  Half-strip and separator ids are also shorter (`HSTRIP_aece26a3` / `SEP_d47c4d97` instead of 32-char GUIDs) so action logs and terminal output stay readable.
- Auto-accept no longer takes handoffs to a TCP that a CRC student is active on — the student receives the handoff and can accept it themselves.
- Aircraft taxiing out of OAK GA-ramp parking spots (GA3, GA7, etc.) no longer make a wide ~270° turn onto their first taxiway. The pathfinder previously picked the geometrically-shortest fillet arc to enter the named taxiway, even when that arc was authored for the opposite direction of travel and would land the aircraft heading 180° from the next walk step.

  It now prefers bridge endpoints whose first arc is traversed in its natural-forward bezier direction (or is a straight edge), so the aircraft turns the short way out of parking.
- Aircraft list **Type** column shows the physical aircraft type — instructor amendments that blank the filed flight plan no longer leave the column empty.
- `SALT` after a `CTO` with a bundled climb-to altitude (e.g. `CTO ... 014`) reports *"Leaving X for 1,400"* — the assigned altitude is mirrored onto the aircraft the moment the takeoff clearance is issued, and `CTOC` retracts it.
- Conditional `AT FIX` / `LV altitude` commands no longer cancel the active phase at dispatch — the wrapped instruction waits for the trigger to fire.
- Aircraft on a long final now slow progressively instead of holding intercept speed until ~5 NM and then bleeding to Vref in one shot. A configuration gate at ~5–7 NM commands `1.3 × Vref` first; the existing FAS gate at ~2 NM then commands Vref. Heavies spawned `OnFinal` at 12 NM (e.g. B763 at 224 KIAS) now settle at the configuration band by ~5 NM, matching real flap-extension and stabilized-approach pacing.
- Flight plans created or amended from CRC clients now record the correct FAA equipment suffix (e.g. `C182/A`) instead of garbage like `C182/L-DOV/C`.
- Flight-plan altitudes typed in CRC now accept `VFR`, `OTP`, `VFR/065`, `OTP/120`; flight rules switch from the prefix and CRC data blocks render correctly.

## v0.1.15-alpha [2026/05/05]

### Highlights
- One-click radar right-click for **Cleared visual approach**, **Join STAR**, **Join airway**, and pattern entries — uses the aircraft's assigned runway / filed route, with **(other)…** pickers for overrides.
- Aircraft list right-click is now phase-aware — taxi/cross/hold items on the ground, a **Tower** submenu (LUAW/CTO/CLAND/COPT/T&G/S&G/LA/GA) airborne, plus always-visible **Track**, **Squawk**, **Ask pilot to say**, and **Coordination** submenus.
- Radar right-click gains a **Pattern** submenu (TC/TD/TB, EXT, MSA/MNA, 360s, 270s, CA), a **Display** submenu (leader direction, J-ring, cone, blank target), and **Join radial inbound/outbound**.
- Pilot transmissions (RTIS/RFIS readbacks, SAY altitudes/headings/speeds) now land on the **SAY** channel and read in plain English — *"Have N9225L in sight"*, *"Heading 270, direct MENLO"*, *"Leaving 5,000 for FL240"* — without the redundant ownship callsign.

### Added
- Radar right-click → **Approach** → **Cleared visual approach {rwy}** is now one-click when the aircraft has an assigned runway or an active/expected approach (its runway is parsed from the CIFP procedure); a sibling **Cleared visual approach (other)...** picker lists every runway end at the destination. Falls back to free-text only when no runway data is loaded.
- Radar right-click → **Procedures** → **Join STAR {NAME}** is now one-click when a STAR is detected in the filed route; sibling **Join STAR (other)...** picker lists every STAR at the destination.
- Radar right-click → **Tower** / **Pattern** → pattern-entry items (Enter left/right downwind, left/right base, straight-in final) default to the aircraft's assigned runway in one click, with **(other)...** picker for runway override.
- Radar right-click → **Squawk** → **Squawk random** assigns a random discrete code (`RANDSQ`) without typing.
- Radar right-click → **Ask pilot to say...** submenu issues SAY-class commands: Altitude (`SALT`), Heading (`SHDG`), Speed (`SSPD`), Mach (`SMACH`), Position (`SPOS`), Expected approach (`SEAPP`), and a Custom… text entry that emits `SAY <text>`.
- Ground right-click on an aircraft *At Parking* → **Push back to...** submenu lists the closest 30 named parking/spot/helipad nodes by distance and issues `PUSH @<parking>` or `PUSH $<spot>` in one click.
- Aircraft list right-click is now phase-aware: ground phases show **Push back / Hold position / Resume taxi / Cross / LUAW / Cancel takeoff / Final-approach landing items / Exit left/right** as appropriate; airborne phases show a **Tower** submenu (LUAW, CTO, CLAND, COPT, T&G, S&G, LA, GA — runway in label when assigned). The list also gains always-visible **Track**, **Squawk**, **Ask pilot to say...**, and **Coordination** submenus mirroring the radar menu's one-click items.
- Radar right-click → **Display** submenu gains per-aircraft display controls: **Leader direction** (1–9 numpad), **J-ring** (Clear / 1 / 2 / 3 / 5 / 10 nm), **Cone** (Clear / 1 / 2 / 3 / 5 / 10 nm), **Blank target** (`BLANK`), **Unblank target** (`BLANKD`).
- Radar right-click → **Pattern** submenu gains in-pattern maneuver controls: **Turn crosswind / downwind / base** (`TC`/`TD`/`TB`), **Extend pattern leg** (`EXT`), **Make short approach** (`MSA`) / **normal approach** (`MNA`), **Make left/right 360** (`L360`/`R360`), **Make left/right 270** (`L270`/`R270`), **Plan 270 at next turn** (`P270`), **Cancel 270** (`NO270`), **Circle airport** (`CA`).
- Radar right-click → **Procedures** gains **Join radial outbound...** and **Join radial inbound...** items; pick a fix from the filtered list, then enter the bearing in a follow-up dialog (sends `JRADO FIX bearing` / `JRADI FIX bearing`).
- Radar right-click → **Procedures** → **Join airway {ID}** is now one-click when an airway is detected in the filed route; multiple filed airways become a submenu picker. A sibling **Join airway (other)...** free-text input handles airways not on the route. We never enumerate all CIFP airways — the global list is too large to be useful.
- Radar right-click → **Procedures** → **Cross fix** / **Depart fix** are now scoped to fixes on the filed route plus the active DCT queue, instead of enumerating every fix in CIFP. Sibling **(other)...** entries take a free-text fix name when the target isn't on the route.
- Ground right-click on a *Taxiing* aircraft gains **Follow...** and **Give way to...** submenus listing the closest 12 other ground aircraft by distance (sends `FOLLOWG <callsign>` / `GW <callsign>`).
- **Settings → Colors** gains a **Terminal Channels** section with a color picker per kind (Command, Response, System, SAY, Pilot Speech, Warning, Error, Chat); **Reset All Colors** restores them along with the existing ground/radar palette.

### Changed
- Radar **Tower** submenu and Ground **Final Approach** items (Cleared to land, Cleared for the option, Touch and go, Stop and go, Low approach, Go around, Line up and wait) show the aircraft's assigned runway in the label (e.g. *Cleared to land 28R*) — no behavior change, the item still issues the bare command.
- Radar **Speed** submenu values are now type-aware: the assignable speeds run from the aircraft's `ApproachSpeed` to its altitude-resolved `ClimbSpeed` in 10-kt steps (replacing the static 150–350 kt list). C172 sees ~60–100 kt; transport jets see ~140–280 kt at altitude. Falls back to the legacy 150–350 list when filed type is unknown.
- RTIS / RFIS pilot transmissions land on the **SAY** channel instead of WRN/RSP and drop the redundant ownship callsign: success reads as *"Have N9225L in sight"* / *"Have the field in sight"* (was *"N436MS, traffic in sight, N9225L"* / *"N436MS has the field in sight"*); the soft-fail readback (*"Negative contact, …, looking"*) is now also on the SAY channel.
- **`SPOS`** anchors the position readback to a fix the controller is already working with on the aircraft (departure / destination airport, filed route, active DCT queue) and reads it back with the published friendly name — e.g. *"10 miles southwest of OAK - Oakland VOR"*. When no working fix is within 50 nm, it falls back to the nearest sizeable airport (max runway ≥ 6,500 ft within 100 nm). Previously it could anchor on any obscure RNAV waypoint within range.
- **SAY readbacks** (SHDG, SALT, SSPD, SMACH, SEAPP) now emit plain numeric values — *"Heading 270, direct MENLO"*, *"Leaving 5,000 for FL240"*, *"250 knots"*, *"Mach 0.78"*, *"Expecting the ILS Z 19R approach"* — instead of baked-in digit-by-digit AIM phraseology. Spoken-form rendering (digit-by-digit speech, "thousand"/"hundred" forms, phonetic suffix letters) is now the RPO / TTS layer's job.
- **`vstripsweb`** is now opt-in in `start.ps1` / `start.sh`; previously it launched by default.

### Fixed
- `EF` to a parallel runway while on final now side-steps onto the new centerline instead of flying a 360 to rejoin the approach.
- `EF` issued to an aircraft already inside the standard intercept distance now flies a close-in entry instead of overshooting and re-intercepting.
- Aircraft joining downwind from the pattern side at a misaligned angle now read `midfield to {dir} downwind` instead of `crosswind` / `45`.
- Aircraft instructed `SA` (Make Short Approach) now lands cleanly on tight finals instead of going around: the base-leg descent now targets the glideslope-intercept altitude at the *rollout* point (one turn-radius further along the final than the projected anchor), and Landing floats level over the runway while the wings level out from the tight base→final turn before the stabilization gate engages.
- Parallel (`,`) tower-command compounds (e.g. `LUAW,CTO`) now surface every component's outcome on the terminal — previously only the first command's result appeared.
- Transparent compound commands (e.g. `RFIS,SQ 5000`) no longer print empty terminal lines for components that produce no message.
- Lowercase callsign prefixes in the command input (e.g. typing `346g spos`) now match aircraft just like uppercase; previously the parser rejected the whole string as a bad command.

## v0.1.14-alpha [2026/05/04]

### Highlights
- Right-click an aircraft on the ground → **Preset taxi route** issues SOP taxi commands in one click; ships with FLL and OAK starters.
- EuroScope tag owner cell: left-click takes control, right-click opens the RPO assignment menu (give to / accept handoff).
- Right-click → **Tower** submenu lets you pre-clear "Line up and wait" or "Cleared for takeoff" while the aircraft is still taxiing.
- Landing jets no longer coast off the runway end at high-density airports — rollout commits to a reachable exit, or brakes to a stop on the runway as a last resort.

### Added
- Ground View shows a small amber dot at every runway threshold when an aircraft is selected — left-click the dot to open the same "Taxi to runway" submenu produced by right-clicking a hold-short node, without hunting for the right node first.
- Ground View right-click menu now offers **Resume taxi** for aircraft in the "Holding In Position" phase (previously available only for "Holding After Pushback" / "Holding After Exit"; for HIP you had to type `RES`).
- Right-click an aircraft on the ground → **Preset taxi route** submenu issues per-airport SOP taxi commands in one click; ships with FLL's `T-T3-B → 10R` and OAK starters.
- Datablock now shows a struck-through `ModeC` line when an aircraft is squawking standby — radar full datablock, EuroScope tag, and ground datablock — to flag aircraft whose transponder isn't replying to Mode C interrogations.
- Right-click the command input → **Save as favorite…** to capture the current command text without re-typing; the existing add dialog opens with the command pre-filled.
- Speed flyout (EuroScope tag click + right-click menu) gains a "FAS - N kt" entry at the bottom (where N is the aircraft-specific final approach speed); selection dispatches `RFAS`.
- EuroScope tag owner cell: **left-click** takes RPO control (assigns the aircraft to you); **right-click** opens the RPO assignment menu (Take control / Give up control / Give control to *(submenu of room members)* / Unassign).
- EuroScope tag Destination field is now a click target — clicking enters draw-route mode (same flow as right-click "Draw route").
- **Settings > Display > Font Sizes** group: separate font-size knobs for radar datablock, radar tag flyouts, ground datablock, and ground labels (taxi/runway/node), alongside the existing aircraft-list font size.
- **Settings > Misc > Windows > Always on Top** gains a "Flight Strips" checkbox that pins all popped-out flight-strip windows above other windows.
- Condition autocomplete dropdown now lists `ATFN` and `ONHO` alongside `AT`/`LV`/`GIVEWAY`/`BEHIND`.
- Right-click → **Tower** submenu now offers **Line up and wait** and **Cleared for takeoff** while the aircraft is taxiing (not just at the hold-short), so trainers can pre-clear departures during busy traffic. The Cleared for Takeoff item opens a submenu with one-click variants (fly runway heading, on course, make left/right traffic, crosswind/downwind turns, 270s, 360 overhead) plus a Custom… input for arg forms like `LT 270` or `DCT BERKS`.

### Changed
- EuroScope heading-mode drag snaps to the nearest 5° — the live arc, the cursor label, and the dispatched `FH` value all use the same snapped heading.
- EuroScope tag owner cell renders just the assigned RPO's initials (no braces, no `*` shorthand). Aircraft with no RPO assignment show `--`.
- EuroScope altitude/speed flyouts open scrolled to the current value with a smaller visible window (~±5,000 ft / ±60 kt); the rest of the range is reachable by mouse-wheel/keyboard scrolling.
- EuroScope altitude flyout extended to FL400.

### Fixed
- Landing aircraft that would otherwise have coasted off the runway end (e.g. jets on FLL 10R) now commit to a comfortably reachable forward exit during rollout, and brake to a stop on the runway as a last resort if no exit is found.
- Right-click "Command" textbox now accepts typed input on radar, ground, and data-grid right-click menus — typing letters had been silently swallowed.
- Ground View auto-fits the airport on first scenario load with a fresh profile — no longer shows an empty view until you click RESET.
- Ground View saved per-scenario pan/zoom now actually persists across reconnects; previously the auto-fit on layout load silently snapped you back to the centroid every time.
- CRC controller list and STARS consolidation now scope to the room you joined; controllers from other rooms no longer appear in your list or in consolidation views.
- Conditional compounds (`AT`, `LV`, `ATFN`, `ONHO`, `GW`) show autocomplete and signature help when typed after a callsign (e.g. `SWA123 AT SUNOL FH `).
- Ground taxi at multi-corner fillets (e.g. FLL T/T4/C junction) no longer routes the aircraft through an embedded U-turn when the fillet's tangent chain has the existing "shorten" edge anchored at one end and the corner arc landing at the other. The fillet pass adds direct shorten edges from each opposite-end arc anchor, so the walker exits any corner and reaches the next segment without doubling back.
- Ground taxi at V-shaped taxiway connectors (e.g. FLL T4) no longer enters the wrong leg when the destination is on the other side of the apex. The pathfinder now looks ahead through the remaining named taxiways from each candidate transition node and picks the one that produces the shortest legitimate route to the destination, eliminating hairpin U-turns at the next taxiway.

## v0.1.13-alpha [2026/05/04]

### Highlights
- Terminal flags when a command cancels a phase or drops queued work — e.g. "N435C pattern to RWY 28R cancelled by CM 025" or "queue cleared by FH 270 (lost: DCT VPCOL)" instead of a silent loss.
- Modifier verbs (RFIS/RTIS, SQ, ID, SAY, APPS, EAPP, EXP, NORM, DELAT) no longer wipe queued instructions; RNS/DSR scope to speed only, FPH to lateral only.
- RES releases taxi hold-shorts including auto-added runway crossings — destination runway still needs CTO or LUAW.
- STARS DA/VP reject invalid or overlong callsigns — typos like "*T <fix>" no longer create stray flight plans.

### Added
- Orange terminal warning when a command silently cancels in-flight phase work — e.g. issuing `CM 025` to an aircraft on a pattern entry now surfaces "N435C pattern to RWY 28R cancelled by CM 025" so the RPO knows what was lost and can reissue. Recognises pattern and approach chains; falls back to the active phase name otherwise.
- Orange terminal warning when a command silently drops queued instructions — e.g. "N435C queue cleared by FH 270 (lost: DCT VPCOL)". Fires for both intentional clears (DEL/CAPP/CTO) and unintentional ones, giving visibility into queue churn.

### Fixed
- `RFIS`/`RTIS` no longer wipes a queued pattern entry (or any other pending command block) when the aircraft has no active phase — extends the v0.1.12-alpha fix to the queue path. Same protection now applies to `SQ`, `ID`, `SAY`, and the rest of the transparent-command set.
- `APPS`, `EAPP`, `EXP`, `NORM`, and `DELAT` no longer wipe queued instructions either — they're status/modifier verbs that should leave pending blocks intact.
- `RNS` (resume normal speed) and `DSR` (delete speed restrictions) now drop only queued speed blocks; queued lateral or altitude instructions survive.
- `FPH` (fly present heading) now drops only queued lateral blocks; queued altitude or speed instructions survive.
- CRC STARS shows aircraft inbound from high-elevation departure airports (e.g. KBLU at 5,284 ft).
- `ADD` spawning an IFR aircraft on final auto-fills the flight-plan destination with the scenario's primary airport.
- `RES` releases any taxi hold-short, including auto-added runway crossings — destination runway holds still require `CTO` or `LUAW`.
- STARS `DA`/`FP` reject callsigns with invalid characters or longer than 7 chars — `*T <fix>` and similar typos no longer create stray flight plans.
- Aircraft list no longer flickers when a scenario aircraft spawns with the same callsign as a manually-typed STARS flight plan (`VP`/`DA`).
- CRC STARS `DA` typed with a delta-prefix primary scratchpad (e.g. `` `OAK ``) now sets the field on the new flight plan.
- CRC STARS "DB" duplicate-beacon indicator no longer appears for VFR (1200) or special-purpose (7500/7600/7700) squawks; only shared discrete codes are flagged.

## v0.1.12-alpha [2026/05/03]

### Highlights
- **EuroScope-style interactive tags** — opt-in radar tag mode where every field is clickable. Click altitude/speed for a flyout picker, drag from `AHDG` to a point on the map for a live elastic-vector heading, click scratchpad/handoff for a text-entry popup. Enable in **Settings > Display > Radar Display**. See [USER_GUIDE.md](USER_GUIDE.md#euroscope-style-interactive-tags) and [docs/euroscope/pseudopilot.md](docs/euroscope/pseudopilot.md) for the full reference.
- Sim-initiated pilot transmissions (check-in, hold-short, going-around, midfield/short-final) can render as green pilot speech in the RPO terminal, with an optional audible chime.
- Terminal window has a Filter text box plus Shift+Click solo on category toggles.
- **Help → Command Cheatsheet** opens an HTML cheatsheet in your default browser — filterable, searchable, bundled next to the EXE for offline use.

### Added
- Radar tags get a 4-line EuroScope-style layout when EuroScope mode is on: callsign, type/destination, current+assigned alt/spd/hdg, and runway+scratchpads.
- Altitude flyout dispatches `CM`/`DM` based on whether the picked FL is above or below the aircraft's current altitude.
- Speed flyout dispatches `SPD` or `RNS` (Resume Normal Speed).
- Heading mode supports drag-to-confirm (press `AHDG`, drag past 4 px, release on the target point) and click-to-confirm (release without dragging, then left-click the map). Right-click or Esc cancels.
- Heading-mode preview draws a standard-rate turn arc plus straight-line vector and a `275M  3.2nm  0:48` label (heading magnetic / distance / ETA).
- Runway flyout lists every runway end at the relevant airport (departure if on ground, destination if airborne) sorted numerically; dispatches `RWY <designator>`.
- Scratchpad and handoff fields open text-entry popups with focused TextBox (Enter submits, Esc cancels) plus EuroScope-convention preset chips and an "Accept handoff" action when applicable.
- Squawk field opens a quick-action menu (VFR / Standby / Normal / Ident / Random Squawk).
- ASDE-X data block fields from CRC (`Y`/`H` scratchpads, callsign, beacon, category, type, fix) edit only the ASDE-X display, not STARS or scenario state.
- `ASDX*` commands let the RPO terminal and scenarios drive ASDE-X display state — scratchpads, suspend/terminate, alert inhibit, DB-field overrides.
- Optional Settings toggle renders sim-initiated pilot transmissions (RTIS/RFIS, hold-short, clear-of-runway, going-around, midfield/short-final reminders) as green pilot speech in RPO mode, with optional audible chime.
- Terminal window has a Filter text box that narrows entries by callsign, initials, or message substring.
- Shift+Click a Terminal category toggle to solo it; Shift+Click again restores the previous selection.

### Changed
- **Help → Command Cheatsheet** opens an HTML cheatsheet in your default browser — filterable, searchable, bundled next to the EXE for offline use.

### Fixed
- View → Strips → New Strips Tab... opens a facility picker so external bays (e.g. NCT from an OAK position) can open in their own tab.
- Status bar errors clear on the next successful command, so a stale rejection like "Unable, no arrival airport assigned" no longer lingers.
- `ERB <runway> <distance>` rolls the aircraft onto final at the specified distance from threshold.
- CRC Tower Cab keeps showing the aircraft type after an instructor blanks or changes it in the flight plan editor — Tower Cab is the out-the-window view, so it tracks the actual physical type. STARS, ASDE-X, the FP editor and flight strips still follow the filed FP.
- ASDE-X suspend/terminate/inhibit-alerts/tag commands from CRC now take effect on the display.
- The CTO inline signature hint matches the typed arguments — `CTO 020 150` shows the heading overload, not `CTO RH [altitude?]`.
- Scenario VFR aircraft with no `flightplan` field spawn squawking 1200 with no destination, so `DA`/`VP` file them like a real cold call.
- `ADD VFR` spawns squawk 1200 with no assigned beacon — file with `DA`/`VP` to assign a discrete code.
- Command input autocomplete and signature help follow the cursor; Tab-accepting a suggestion mid-edit replaces the active token and preserves the suffix.
- `VP`/`FP`/`DA` accept destination-only routes (`VP C172 5500 MOD` files KMOD), split equipment suffix from the type, and canonicalize FAA codes to ICAO.
- CRC's FP form popup matches typed STARS — same equipment-suffix split and FAA→ICAO canonicalization.
- Instructor terminal shows the raw STARS keystrokes a student typed for `DA`/`VP` and surfaces failed `DA`/`VP` attempts.
- STARS `DA`/`VP` flight plans for callsigns with no spawned aircraft no longer appear as "No altitude asgn" rows in the Aircraft List.
- `RFIS`/`RTIS` no longer pulls an aircraft off final approach — the in-sight flag updates without clearing the active phase.
- `FOLLOW` on a leader who's already on short final now sequences the follower behind in the leader's pattern instead of pointing it directly at the leader's position over the runway.

## v0.1.11-alpha [2026/05/03]

### Highlights
- Airborne aircraft check in on first contact in solo mode — IFR with callsign and altitude, VFR with position and intent.
- `CAPP` flies the published procedure turn at PT-anchor fixes (e.g. CCR for KCCR S19R).
- Type a callsign plus flight-data fields into STARS to create a DA or VP flight plan — auto-acquires the track once it squawks the assigned code.
- Cruise IAS is realistic at every altitude — a Mooney leveling at 1,400 ft holds ~175 KIAS instead of accelerating to 240.

### Added
- `AT` conditions also fire on ground entities — taxiways (`AT B`), named spots (`AT $5`), parking (`AT @TERM2`), and two-taxiway intersections (`AT B/C`).
- Airborne aircraft check in on first contact in solo-training mode — IFR with callsign/altitude, VFR with position-from-field plus intent (AIM 4-3-1).
- `CTOPP` takes departure modifiers like `CTO`: heading, `LT`/`RT`, `OC`, and `DCT`/`TLDCT`/`TRDCT FIX`, all with optional climb altitude.
- `CAPP` flies the published procedure turn at PT-anchor fixes (e.g. CCR for KCCR S19R) — outbound radial, 45°/180° course reversal, intercept inbound.

### Fixed
- `CAPPSI` rejects when the intercept angle exceeds 90° and a course reversal is published; request vectors or use `CAPP` for the full procedure.
- DCT-fix validation toggle persists in recordings — replays use the session's setting instead of the scenario default.
- `CAPP` for an approach with a hold-in-lieu of procedure turn executes the published hold at the IAF instead of flying past to a downstream feeder fix.
- `CAPP` no longer routes an aircraft already at a common-leg IAF backwards to a transition IAF (e.g. an aircraft at FAWNE getting `CAPP S19R` no longer turns ~64° right and flies 9 nm east toward REJOY).
- `CVA` joins downwind on the side the aircraft is already on, no longer routing it across the field through the departure corridor.
- Aircraft on visual approach short final no longer report "lost sight of the field" as the airport reference passes behind the nose.
- `CVA` is IFR only and uses a wider pattern at 2000 ft AGL with no parallel-runway deconfliction; VFR pattern entry uses `ELD`/`ERD`/`SI`.
- Offset approaches with a published FAC differing from runway heading (e.g. KSFO RNAV (RNP) Y RWY 10L) land on centerline instead of ~150 ft off.
- Aircraft cruise IAS is now realistic at every altitude — Mooney M20P leveling at 1,400 ft holds ~175 KIAS instead of accelerating to 240, CL60 spawning at FL280 starts at ~270 KIAS instead of 460.
- VFR departures filed below 1,500 AGL (short low hops) now exit the initial climb phase cleanly when they reach their filed cruise altitude, instead of being stuck in initial climb indefinitely.
- Students joining a room or activating/deactivating mid-session appear in the instructor's controller list immediately — peers see each other's state changes too.
- CRC lobby clients no longer receive controller, position, or consolidation data from other rooms — data lands the moment they're pulled into a room.
- `CTOC` after a mid-taxi `CTO` revokes the stored clearance and reinstates the destination hold-short; previously cleared crossings (`LV`/`RC`/`CROSS`) are left untouched.
- `CTOC` during line-up reverts the line-up — rolling takeoffs brake on the runway and hold; heavy/super aircraft complete the line-up first, then hold.
- ASDE-X destinations show CONUS airports in FAA form (`SFO`) instead of ICAO (`KSFO`), matching real CRC; fix-rule patterns accept either form.
- `--autoconnect` stops retrying as soon as you open File → Connect, pick File → Disconnect, or close the window — no more silent disconnects.
- Typing a callsign plus flight-data fields and pressing ENTER creates a STARS flight plan (DA or VP, discriminated by destination); duplicates return `DUP NEW ID`.
- Creating a STARS flight plan via VP or DA auto-acquires the aircraft's track to your scope once it's squawking the assigned code.
- `.AUTOTRACK <airport>` from CRC now grants you departure ownership even when the scenario default assigned the airport elsewhere; `.AUTOTRACK -<airport>` removes it from autotracking entirely.
- Departures spawning later in the scenario (delayed queue, generators) auto-print into the Ground bay or printer queue, matching the initial-spawn behavior.

## v0.1.10-alpha [2026/05/01]

### Added
- **Browser-based YAAT Flight Strips at `<server>/vstrips/`** — no-install web client; collects VATSIM CID/initials/ARTCC on first visit; **Tools → Open Strips in Browser** opens it prefilled.
- `SCAN <bay>` — copy a flight strip into an external facility's bay while keeping your own copy; right-click → "Scan to" for the menu form.
- Pilot SAY transmissions use AIM-compliant spoken phraseology (AIM 4-2-8/9/10/11) — spelled headings, "leaving X for Y" altitudes, phoneticized approach suffixes.
- `ATXI` accepts all destination forms: parking/helipads with or without `@`, taxiway spots with or without `$`, and runway designators (targets the named threshold).
- `ATXI` now lands the helicopter on the destination — single command takes it from lift-off through cruise, descent, and touchdown.
- Helicopter air-taxi cruise altitude raised from 50 to 100 ft AGL for more clearance from ground vehicles and obstacles (FAA 7110.65 §3-11-1.c).
- Standalone cheatsheet (`docs/command-cheatsheet.html`) overhauled with collapsible categories, role profiles, prefix-aware filter, keyboard navigation, and rows for previously missing commands.

### Fixed
- `AT <fix>` deferred reports (`SALT`, `SHDG`, `SPOS`) now transmit; bare `SALT`/`SHDG`/`SPOS` work outside presets too.
- STARS flight-plan creation echoes on the scope readout (callsign, type/equipment, beacon, route) and broadcasts to the instructor terminal; duplicates return `DUP NEW ID`.
- Typing a callsign plus flight-data fields and slewing the STARS scope creates an unsupported data block at the click location with the typed plan.
- Typing a callsign and slewing for an aircraft with an existing flight plan drops a ghost data block and pre-claims the track for your position.
- STARS error `ILL FORMAT` is now just `FORMAT`.
- Helicopter `LAND` decelerates smoothly on approach and holds horizontal position through descent — touches down within ~30 ft of the named spot.
- Aircraft on final hold approach-cruise speed until a kinematically computed decel point, settling at FAS by ~2 NM (≈660 ft AGL on a 3° glideslope).
- VFR departure strips show flight rules in the requested-altitude box: `VFR`, `VFR/010`, `VFR/035` — matching CRC vStrips.
- vStrips `HSM` (half-strip move) parses multi-word bay names like `Local 1` — destination resolves greedily against the bay registry, same as `STRIP`/`HSC`.
- Dragging a flight strip to a new bay/rack lands instantly on release; the server's broadcast reconciles silently in the background.
- Right-click commands on **empty** half-strips (annotate, move, swap, delete) now work.
- YAAT Flight Strips locks down while disconnected — bays clear, a red banner appears, and right-click/drag-drop/shortcuts/printer noop until you reconnect.

## v0.1.9-alpha [2026/04/30]

### Added
- "Push all in rack to {bay}" / "Push all to {bay}" right-click options in YAAT Flight Strips bulk-move every item in a rack — order preserved.

### Fixed
- Departure strips auto-route to the student's first **Ground** bay (Tower) or matching facility bay on takeoff roll (Approach); other positions keep the printer queue.
- Command rejections explain why — missing arguments show the expected signature, phase-blocked commands describe the phase state, and unknown verbs say "not a recognized command".

## v0.1.8-alpha [2026/04/27]

### Added
- "Move All to Bay" button in the YAAT Flight Strips printer queue sorts pending strips by callsign and dispatches each to bay rack 0 in one click.

### Fixed
- "Configure CRC Environments" finds CRC by probing its config folder (`%LOCALAPPDATA%\CRC`, `~/Library/Application Support/CRC`, `~/.config/CRC`) instead of relying on the registry entry.
- Inline-edit cells in YAAT Flight Strips half-strips — click any cell to type, Tab cycles 0→5 (white) or 1→9 (annotation grid), matching CRC.
- Inline-edit separator labels (single-click to focus, click-out/Tab commits) and dragging now moves separators instead of duplicating, matching CRC.
- Separator bands render at full 69 px strip height with black-on-white/handwritten and white-on-red/green text, matching CRC.
- YAAT Flight Strips auto-joins your room mid-session (not just at connect time) — join from CRC or YAAT Client and Flight Strips picks it up automatically.
- Bay view in YAAT Flight Strips scrolls vertically when stacked strips exceed the viewport height.
- Blank strips in the YAAT Flight Strips printer carousel can be deleted via the Delete button, matching CRC.
- "Print Blank Strip" jumps the printer carousel to the new strip so you can edit or place it without scrolling, matching CRC.
- Separators and blank strips added to an empty rack (right-click "Add…" or Ctrl+Shift+S) stack at the visual top, matching CRC.
- vStrips `HSC` parses multi-word bay names like "GROUND 1" or "LOCAL EAST" — `HSC Ground 1/2` maps to bay "GROUND 1" rack 2.
- Portable releases now ship as `*-Portable.zip` containing the full app (extract into a folder and run); Linux's AppImage already bundles everything.

## v0.1.7-alpha [2026/04/26]

### Added
- VATSIM CID, initials, and ARTCC fields appear in the Connect dialog itself (both apps), shortcutting around opening Settings.
- "Restore" button in the Connect dialog re-adds the default servers (YAAT1, Local) and resets their URLs; user-added servers are left alone.
- YAAT Flight Strips auto-joins your active training room on connect when your VATSIM CID is already in a room from another client.
- **Tools → Configure CRC Environments…** in YAAT Flight Strips adds YAAT1 and YAAT Local entries to CRC's `DevEnvironments.json`, mirroring YAAT Client.
- The room terminal labels Flight Strips joins/leaves as "(Flight Strips)" so other RPOs can tell which client each participant is using.

### Fixed
- YAAT Flight Strips no longer crashes when you click a bay containing strips.
- Server list and room picker in YAAT Flight Strips's Connect dialog now render correctly.
- Removing or moving a server in YAAT Flight Strips's Connect dialog persists across window close.
- YAAT Flight Strips populates the default server list (YAAT1, Local) on first launch — fresh installs see them in the Connect dialog.

## v0.1.6-alpha [2026/04/26]

### Added
- `CXL` and `CLR` aliases for `DELAT` (clear pending queue) — explicit way to wipe queued commands when re-issuing one only supersedes the same control surface.
- **Enter** with a suggestion highlighted expands it before sending — equivalent to **Tab**+**Enter**. Toggle in **Settings → Advanced → Command Input**.

### Fixed
- Explicit `HS <runway>` in a TAXI command holds short on the entry side even when "auto-cross runways" is enabled; other unspecified crossings still auto-clear.
- VFR pattern aircraft hold Vref through the flare and touch down normally instead of accelerating off final and tripping the unstable-approach gate.
- Compound commands (`;`/`,`) execute correctly during replay — bundles exported before this fix may show `Phases: null` for affected aircraft and should be re-exported.
- Mid-session changes to **Auto Accept Delay** and **Auto Delete Mode** round-trip through bundle replay (joining the existing replay of `AutoClearedToLand`/`AutoCrossRunway`).
- VFR aircraft re-entering the pattern after a go-around use the correct traffic side — runway suffix on parallels, original ERD/ELB/ERB/ELD direction otherwise.
- Aircraft preserve landing intent across go-arounds — `TG` keeps cycling touch-and-goes; CLAND or visual approaches keep trying for a full stop.
- `ERD`/`ERB`/`ELD`/`ELB` stamp the commanded pattern direction onto the aircraft's phase list so go-arounds preserve it.
- `APT` (and `APPS`/`CAPP`/`CVA`/`EAPP`/`JAPP`) accept both FAA (`OAK`) and ICAO (`KOAK`) codes, store canonical ICAO, and reject unknown airports with a clear error.
- The "Auto Cleared-to-Land" toggle propagates to every aircraft in the room immediately, on the toggling client and all other RPOs.
- `RFIS` acquisition range uses METAR visibility, geometric horizon, and airport conspicuity (~15 nm GA, up to 25 nm for hubs like KSFO) instead of a 12 nm cap.
- `FOLLOW` "unable to maintain separation" fires once and actually cancels the follow, matching lost-sight and runaway-gap cancel paths.
- `L360`/`R360`/`L270`/`R270` actually execute the commanded turn instead of rolling 1° and stopping.
- `SA` (make short approach) works as a queued modifier on pattern entry/upwind/crosswind or chained, with realistic compressed-pattern flight per AIM 4-3-3; `MNA` clears the arm.
- Aircraft drop from STARS after landing.
- YAAT Flight Strips and YAAT Client can share a room on the same VATSIM CID without one connection invalidating the other's updates.

### Changed
- Visual-approach `FOLLOW` spacing behind a leading jet bumped from 2 nm to 3 nm (FAA 7110.65 §5-5-4); turboprop and piston unchanged.

## v0.1.5-alpha [2026/04/26]

### Added
- Searchable in-app command cheatsheet under **Help → Command Cheatsheet** — every ATC command grouped by category, filter narrows by verb/alias/description/category.
- Standalone cheatsheet (`docs/command-cheatsheet.html`) adapts to screen too — fluid columns, sticky filter bar, dark-mode aware; printing still produces the compact 4-column layout.

### Fixed
- Aircraft on a STAR hold the last published speed restriction past the terminating fix until ATC issues a new speed (per AIM 5-4-1).
- Aircraft on a cleared approach descend continuously along the published 3° glideslope instead of stepping down only at At/AtOrBelow fixes.
- Aircraft cleared for an approach below the glideslope hold their assigned altitude until the glideslope descends to them (AIM 5-4-14).
- Approaches whose final course differs from the runway heading (LDA/SOIA, magnetic-variation offsets) align with the centerline before flare without spurious go-around warnings.

### Changed
- "Going around" warnings name the specific reason — e.g. *"unstable: bank 22°"*, *"unstable: descent 1450 fpm"* — instead of the bare token *"unstabilized"*.
- `WARP` only requires the fix; heading/altitude/speed are optional and matched left-to-right with slot-skipping (so `WARP SJC 5000` changes only altitude).

## v0.1.4-alpha [2026/04/25]

### Fixed
- Auto-update downloads the correct app — Client and Flight Strips now publish on separate channels. **v0.1.3 victims must manually re-install Yaat.Client from the v0.1.4 installer.**
- YAAT Flight Strips uses its own settings folder (`%LOCALAPPDATA%/yaat-vstrips/`) — no more overwriting YAAT Client's preferences or logs.

### Added
- YAAT Flight Strips offers in-app auto-updates with the same "Update Now" / "Later" banner as YAAT Client.

## v0.1.3-alpha [2026/04/25]

### Changed
- Pushback uses cardinal directions: `PUSH FACE E` / `PUSH TAIL W` (or shorthand `>E` / `<W`), with all eight compass points; taxiway+cardinal aligns with the closest direction.

### Fixed
- The inline command hint advances to the next variant when you press space past the last argument (e.g. `ELB 28L ` adds `[distance]`).
- `BEHIND` / `GIVEWAY` conflict detection now fires correctly.
- Partial target callsigns in `BEHIND` / `GIVEWAY` (e.g. `BEHIND 152SP`) resolve to the matching aircraft, matching `FOLLOW` / `RTIS`.
- Aircraft taxiing past a parked aircraft on an adjacent taxiway use actual wingspan for clearance instead of a blanket 100 ft / 90° forward cone.
- A longer aircraft trailing a shorter one (A350 behind E175) stops with its nose clear of the leader's tail, using both lengths for separation.
- Aircraft no longer spin in place at 4-way taxi intersections like SFO's E/F south of 28L — pathfinder routes through the proper centerline.
- Aircraft taxiing to parking stay on the controller's named taxiway instead of slipping onto unnamed parallels; numbered taxiways and ramps stay usable.

## v0.1.2-alpha [2026/04/25]

### Fixed
- "Update Now" no longer crashes — auto-updates download and apply correctly.

## v0.1.1-alpha [2026/04/24]

### Added
- ERAM WIP: `QN`/`QF`/`QL`/`QT`/`QZ`/`QQ`/`QS`/`RD`/`QU`/`QP` verbs, sector config, dwell lock, pointouts; per-track annotations (interim/procedure/controller altitudes, VCI, leader) persist with the session.
- STARS tracks no longer flicker at the edge of coverage.
- Real NEXRAD weather overlay (5-minute background refresh) via "Load Live Weather".
- Connecting to CRC exposes your client name, version, controller info, and transmit/receive frequency lists to peers requesting info.
- Airport elevation lookup falls back between ICAO and FAA identifiers (e.g. `KSFO` ↔ `SFO`).
- Build identification in title bar, **Help → About YAAT** dialog, and `yaat-client.log` first line; Help menu links Getting Started/User Guide/Commands/Changelog on GitHub.
- Airport-authored runway data drives pattern altitude/size, default exit side, and forbidden exits — OAK 28L flies 600 ft AGL; SFO 28R prefers south-side exits.

### Changed
- RTIS/RFIS keep retrying until acquisition with a "negative contact, looking" readback; reasons (distance, cloud, bank, Class A) show as orange warnings to the RPO.
- README, INSTALL, GETTING_STARTED, and CONTRIBUTING lead with the prebuilt installer instead of a from-source build.
- Aircraft positions in client/server messages, bug bundles, and recordings use a single combined `Position` field.
- `EXT` extends the current pattern leg (upwind, crosswind, or downwind); base is rejected (use `MNA` to widen instead).

### Fixed
- Aircraft no longer make spurious U-turns while taxiing.
- Pattern go-arounds turn crosswind 300 ft below pattern altitude (AIM 4-3-3), matching the threshold for normal VFR departures.
- Followers no longer accelerate unreasonably to catch up to their leader.
- Follow state shown in the Info column during pattern legs.

## v0.1.0-alpha [2026/04/23]

- Initial release
