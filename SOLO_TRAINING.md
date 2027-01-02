# Solo Training Guide

Solo Training is YAAT's single-student mode. You work the traffic as the controller, and YAAT simulates the pilots: readbacks, pilot-initiated calls, optional spoken audio, and a few built-in safeguards that make common training misses visible.

This guide is written for students who may never have worked as an RPO in YAAT, ATCTrainer, or a similar tool. It explains the operating model first, then points to the [User Guide](USER_GUIDE.md) for UI details and the [Command Reference](COMMANDS.md) for complete syntax.

## Table of Contents

- [Quick Links](#quick-links)
- [Before You Start: You Need A Mentor Or Instructor](#before-you-start-you-need-a-mentor-or-instructor)
  - [The Mentor Does Not Have To Stay](#the-mentor-does-not-have-to-stay)
- [The Mental Model](#the-mental-model)
- [If You Have Never Used An RPO Tool](#if-you-have-never-used-an-rpo-tool)
- [Start a Solo Session](#start-a-solo-session)
- [Recommended Setup: CRC for the Scope, YAAT for Pilot Control](#recommended-setup-crc-for-the-scope-yaat-for-pilot-control)
- [Scenario Setup And Pacing](#scenario-setup-and-pacing)
- [Working The Frequency](#working-the-frequency)
- [First Session Flow](#first-session-flow)
- [Pilot-Initiated Requests](#pilot-initiated-requests)
- [Solo-Specific Command Habits](#solo-specific-command-habits)
- [Built-In Safeguards](#built-in-safeguards)
- [Session Report](#session-report)
- [Scenario Author Notes](#scenario-author-notes)
- [Procedural References](#procedural-references)

## Quick Links

- [Getting Started](GETTING_STARTED.md) - installation, identity setup, and first scenario load.
- [User Guide: Command Bar](USER_GUIDE.md#command-bar) - where to type commands and how feedback appears.
- [User Guide: Loading a Scenario](USER_GUIDE.md#loading-a-scenario) - ARTCC scenarios, local files, and Scenario setup.
- [User Guide: Connecting CRC for Students](USER_GUIDE.md#connecting-crc-for-students) - CRC environment setup details.
- [Command Reference](COMMANDS.md) - every command, alias, argument, and example.
- [Command Reference: Solo Training Command Differences](COMMANDS.md#solo-training-command-differences) - solo/RPO mode differences.

## Before You Start: You Need A Mentor Or Instructor

Solo Training removes the human RPO. It does not remove the mentor.

Self-training needs your training administrator's (TA's) and your mentor's approval: agree it with them before you start a solo session.

On a YAAT server, creating a room and loading a scenario require a **VATUSA mentor role**, a **facility training staff role (FE, TA, ATM or DATM) at your home facility**, or a **VATSIM Instructor rating (I1/I2/I3) or higher**. Everything else — issuing commands, working the frequency, reading the Session Report — is open to any signed-in VATSIM controller. That means there are two ways into a solo session:

- **You hold a mentor or training staff role, or an instructor rating.** Sign in, create your own room, load whatever scenario you like, and run the session start to finish on your own.
- **You are a student.** You cannot start a solo session by yourself. You sign in and connect, and then you wait in the **YAAT lobby** for a room assignment. A mentor, training staff or instructor has to create the room, load the scenario they want you to train on, and pull you into it from **Room > Members...**. Once you are in the room, you work the traffic exactly as the rest of this guide describes.

As a student you cannot create a room, load or unload a scenario, join a room you were not pulled into, or kick anyone. The practical consequence is that **your mentor chooses the scenario.** Solo Training is not a self-serve sandbox — it is a training session your facility's staff sets up for you, with the pilot side automated instead of staffed by a human RPO.

Once you are in a room, the **Solo training mode** toggle in Session settings (the gear button next to the command bar) is available to every member, so either of you can turn solo mode on after the scenario loads.

### The Mentor Does Not Have To Stay

Setting up the session and watching it are separate choices. Once the scenario is loaded and the student has been pulled in, the mentor can leave the room (**Room > Leave room**) or close YAAT entirely, and the session carries on:

- The room and its simulation keep running as long as at least one client is still connected. The mentor holds nothing the session needs — every command in this guide works for any room member.
- If the student's client drops, their invitation stays valid for the life of the room, so they rejoin automatically.
- A mentor who wants to watch instead can simply stay in the room. Nothing about the session changes either way.

Two things still need the mentor. Loading a **different** scenario requires them to come back. And if the student leaves as well, the room has no clients left: it pauses and the server cleans it up a few minutes later, so the session cannot be resumed after that.

## The Mental Model

In a normal instructor/RPO session, a human RPO plays each aircraft. The student issues ATC instructions, the RPO types YAAT commands, and the RPO speaks or simulates the pilot responses.

In Solo Training, YAAT removes the separate RPO:

- You still control the aircraft by issuing YAAT commands.
- The simulator generates pilot readbacks and pilot requests.
- The pilot does not invent a plan or self-clear through your traffic. The existing aircraft phases, command dispatcher, and scenario data still decide what the aircraft can do.
- The Session Report adds coaching and scoring, but it is separate from controller-authentic alerts.

Think of Solo Training as a training frequency with simulated pilots, not as an autopilot that solves the session. If a departure needs taxi, takeoff, a heading, a climb, a frequency change, or a handoff, you still issue those instructions.

## If You Have Never Used An RPO Tool

YAAT commands are how you tell the simulator what the pilot was instructed to do. A command line normally has two parts:

```
<aircraft> <instruction>
```

The aircraft can be the full callsign or a unique partial callsign:

```
N123AB FH 270
123AB FH 270
```

If you have already selected an aircraft in the list, radar view, or ground view, you can omit the callsign:

```
FH 270
```

Canonical commands are compact. `FH 270` means fly heading 270, `CM 050` means climb and maintain 5,000 ft, and `SPD 210` means maintain 210 knots. These are the same kinds of terse entries an RPO would type quickly while listening to a student.

Solo Training also accepts many typed ATC-style instructions after the callsign. That lets a student practice phrasing without memorizing every YAAT shorthand on day one. The canonical command reference still matters because it is exact, fast, and covers every supported action.

After you press **Enter**, check the terminal. `RSP` tells you whether YAAT accepted the command. `SAY` is the simulated pilot transmission, which may arrive a few seconds later because the radio queue prevents pilots from talking over each other.

## Start a Solo Session

The setup steps belong to whoever holds the mentor or training staff role, or the instructor rating. If that is you, you do all of it; if not, your mentor does the first list and you do the second. See [Before You Start](#before-you-start-you-need-a-mentor-or-instructor).

**Mentor, training staff or instructor:**

1. Open **Settings › Scenario defaults** and enable **Solo training mode**. This is a saved default for future scenario loads.
2. Create a room, then load traffic from **Scenario > Load scenario…**. Solo Training works with ARTCC scenarios from vNAS and local ATCTrainer-format scenario files.
3. If **Scenario setup** appears, choose the difficulty and any solo workload pacing controls.
4. If the student is not a mentor, training staff or instructor themselves, open **Room > Members...** and click **Pull** next to them in the **YAAT lobby** to bring them into the room.
5. Stay and observe, or leave — the session runs without you. See [The Mentor Does Not Have To Stay](#the-mentor-does-not-have-to-stay).

**Student:**

1. Open **Settings › Speech**, enable Solo pilot voice and download the Piper voice pack. Pilots in solo training talk through text-to-speech, so without it you will not hear readbacks or requests. While pilot voice is not set up, a red banner says so, and the first time you unpause a session YAAT asks you to set it up (**Voice settings**) or **Start anyway**.
2. Work the traffic from the command bar and watch both command feedback and pilot transmissions in the terminal.
3. Open **Scenario > Session report** during or after the run to review score, active issues, coaching notes, and runway/approach outcomes.

After a scenario is loaded, the gear button next to the command bar controls live session settings, including the active Solo training mode toggle and any workload pacing sliders. Any room member can change these, and they affect the room session, not only your local window.

## Recommended Setup: CRC for the Scope, YAAT for Pilot Control

In a real training or live session, you would not have YAAT's radar view, ground view, aircraft list, or flight-strip editors. You would have a CRC scope and the procedural information your facility makes available. Practicing with the full YAAT UI gives you flight-plan tables, route fixes, ground-truth aircraft positions, and trajectory previews that hide gaps in scan, judgment, and procedure recall.

Solo Training is most useful when you mirror the real working environment: drive the radar from CRC and use YAAT only for pilot interaction. YAAT acts as the simulated RPO; CRC is your scope.

### One-Time CRC Setup

1. Install CRC normally and sign in once with your VATSIM credentials so the per-user config exists.
2. In YAAT, open **Tools > Configure CRC environments**. This writes (or updates) CRC's `DevEnvironments.json` with the hosted server entry, **YAAT1** (`https://yaat1.leftos.dev`). If you are running a server yourself, add an entry for it by hand.
3. Restart CRC so it picks up the new environment list.
4. In CRC's environment selector, choose **YAAT1** (or the entry for your own server), then connect with your VATSIM credentials.

If you skip step 2, the [User Guide: Connecting CRC for Students](USER_GUIDE.md#connecting-crc-for-students) section covers the manual `DevEnvironments.json` edit and the PowerShell setup script.

### Per-Session Layout

Once CRC is connected:

1. Load a scenario in YAAT (Solo Training mode on).
2. In YAAT, choose **View > Windows > Terminal** (**Ctrl+Shift+E**). The terminal becomes its own window so you can keep it on top of CRC.
3. Minimize or move the rest of the YAAT main window off-screen. You will not need its radar view, ground view, or aircraft list during the session. Keep the **Session Report** window open if you want live coaching feedback alongside CRC.
4. Position the popped-out terminal where you can see both the YAAT pilot replies (`SAY`) and CRC's scope.
5. From CRC, take the position the scenario expects. CRC will see and own the simulated traffic that YAAT is feeding the room.

### What You Use Each Tool For

| Tool | Use it for |
|------|------------|
| CRC | Radar (STARS / ERAM), Tower Cab, flight strips, scratchpads, leader lines, datablock interaction, conflict alerts. This is your operating picture. |
| YAAT terminal | Issue commands as the simulated RPO. Read pilot transmissions (`SAY`) and command results (`RSP`). Acknowledge pilot requests. |
| YAAT Session Report (optional) | Live coaching, scoring, missed advisories, runway and approach outcomes. Treat this as debrief material, not as a real-time control aid. |

The YAAT command bar is the only YAAT UI you should rely on during the session. Treat the radar view, ground view, and aircraft list as scenario-author and debugging tools, not student aids - they expose information a real controller would not have on the scope.

### Working CRC With Solo YAAT

Inside this layout, the workflow is:

- The student manipulates CRC normally - track, accept handoffs, scratchpad, etc. CRC interactions that YAAT supports are reflected back into the simulation.
- Handoffs the student starts to the automated positions sit pending at least 5 seconds before they are accepted, a handoff to the student is never auto-accepted, handoffs between two automated positions accept 5 seconds after they start, and a handoff of an aircraft on the ground or below 1,500 ft above its field waits until it climbs into coverage (see [Auto-Accept](USER_GUIDE.md#auto-accept)).
- Anything the student would say to a pilot becomes a YAAT command in the popped-out terminal: callsign plus a canonical command or an ATC-style instruction (Solo Training accepts both).
- Pilot readbacks and pilot-initiated calls land in the terminal as `SAY` lines. Optional Solo pilot voice (Settings › Speech) lets these play out loud.
- Avoid the YAAT radar view, ground view, and aircraft list for control decisions. If you need them at all - usually for setup or debriefing - bring the YAAT main window back, then minimize it again.

If a student insists on using the YAAT radar instead of CRC, the session is no longer a faithful CRC practice run. Use that as a training cue, not as a workflow.

## Scenario Setup And Pacing

Scenario setup appears only when there is something to choose. A scenario with multiple difficulty levels shows **Difficulty**. In Solo Training, scenarios with matching workload sources can also show:

- **Parking call-up interval** - how often parked aircraft make their first ready-to-taxi call.
- **Arrival generator rate** - what percentage of generated arrivals should spawn.
- **Pilot go-around probability** - 0–100% chance that each AI aircraft entering final approach spontaneously goes around. Rolls once per approach; default 0 (existing behavior unchanged). Set a global default under **Settings › Scenario defaults**; override per-scenario from the scenario setup dialog or the live Session settings (per-scenario value persists either way).

The parking interval and arrival generator rate start from your **Settings › Scenario defaults › Solo pacing and advisories** values and apply to that load only; moving them does not change those defaults. A scenario loaded without the dialog uses the defaults as they are.

Use these as workload controls. A lower parking interval releases parked aircraft faster; a higher interval spaces them out; **Paused** stops new parking call-ups until you raise the interval again. A lower arrival generator rate reduces arrival workload without editing the scenario file. Raise pilot go-around probability to practice handling unexpected aborts.

These controls do not make a scenario official curriculum. Facility training staff still own scenario design and training objectives. YAAT documents how existing ARTCC and local scenarios behave in solo mode.

## Working The Frequency

The terminal separates two different things:

| Channel | Meaning |
|---------|---------|
| `RSP` | Immediate command result: parsed, accepted, rejected, or applied. |
| `SAY` | What the simulated pilot says on frequency after the radio queue has room. |

For example:

```
N123AB DM 050
```

YAAT returns an immediate `RSP` confirming the descent if the command is accepted. The pilot readback arrives later as `SAY`, serialized with other aircraft so multiple pilots do not speak over each other.

The pilot you just instructed reads back before any other pilot keys up; two instructions in a row come back in order. Now and then a second airborne pilot checks in about three seconds after the first, before you have answered it, but never over a transmission or ahead of a pending readback.

**Frequency load.** Pilots judge how busy the frequency is by how much of the last minute is dead air, counting your own transmissions and the solo pilots' say answers as well as their readbacks (a rewind restores that judgement). When it is quiet they read back more fully ("cleared ILS two eight right"). When it is busy they shorten the spoken readback, keeping every number and direction, speak about 10% faster than your Speech Speed setting, and often give a contact frequency grouped ("twenty five thirty five" for 125.35).

A readback of two or more instructions always stays terse. The terminal always shows the full readback; only the spoken one shortens. Once you have acknowledged an N-number pilot's call, it may read back with a short callsign ("november three alpha bravo"). Speeds are read digit by digit.

**Blocked calls.** Two pilots waiting for the frequency can key up together and block each other. You see a `(blocked)` line under each call sign and hear no voice for it; the instructor and RPO see the words marked `(garbled)`. Each pilot calls again after a few seconds, and the request or check-in tag appears once you hear it. To answer one, use `BLOCKED`, `AGAIN` or `STBY` as listed under [Solo-Specific Command Habits](#solo-specific-command-habits). A newly loaded scenario has this on.

**Pilots tuned to another position.** Each pilot is tuned to one position. An aircraft spawned airborne starts on its track owner's frequency and one spawned on the ground on yours. A pilot you send away with `CT`, `MON` or `FCA` stays away until you accept a handoff of it from another position, it makes its initial call to you, or a scripted or AI controller hands it to you. A `CT` naming your own position keeps the pilot on your frequency, where it takes turns with your other pilots. Each position has its own frequency, so calls to another position do not hold yours up.

With a reaction delay on, `CT`, `MON` or `FCA` sent together with another instruction (`FH 270, CT`) takes the pilot off your frequency at once. Until the delay ends it makes no call-up or check-in and does not hear your commands. If the contact is refused when the delay ends, the pilot is back on your frequency.

**What you hear.** You hear only your own frequency: pilot voice and the SAY sound stay silent for a line spoken on another position's frequency, though the terminal still shows it. A `CT`, `MON` or `FCA` read-back is spoken on the frequency the pilot is leaving, so you hear it when that is yours. An airborne pilot sent away to a position that is not staffed by an AI controller does not check in with you meanwhile, unless a handoff to you is pending: the terminal warns once `check-in held, tuned to OAK_TWR: {the check-in it would have made}` (`tuned to another frequency` after `FCA`), and the check-in follows once you accept the handoff or the pilot is retuned to you. A pilot's own reports (pattern, n-mile final and at-fix, lost sight of traffic, S-turns, refusals and the rest) are spoken at any student position, GND and CTR included, when the pilot is on your frequency, has no tuned position, or is tuned to a position the simulation staffs; tuned anywhere else they show only as a terminal warning, with no speech. An instruction you give a pilot who is tuned elsewhere is not heard: there is no readback and nothing changes, and the terminal warns `N123AB is not on your frequency (on OAK_TWR)` after your command. This applies to every radio instruction (including `CT`, `MON`, `FCA`, `ROGER`, `STBY`, the `SAY` queries, squawk and ident, and the traffic and field advisories) but not to scope, track and strip entries, `APT` or the verbatim `SAY`. It applies only to commands you issue as the student, meaning a YAAT connection signed in with the VATSIM account of a CRC session at your position; with no CRC session at your position nothing is refused. `AGAIN` to such a pilot gets the same warning.

**Monitor.** `MON` hands a pilot on the ground to another position with no check-in ("monitor tower"). The pilot then holds its calls until that position addresses it, and at the hold line or clear of the runway calls once after 3 minutes unaddressed. A call to you on a different position, such as a clearance request to you as delivery, is still spoken. See [User Guide: Solo Training](USER_GUIDE.md#solo-training).

You can type canonical commands:

```
N123AB FH 270
N123AB CM 050
N123AB CAPP ILS28R
```

In Solo Training, you can also type ATC-style instructions after the callsign:

```
N123AB fly heading two seven zero
N123AB climb and maintain five thousand
N123AB cleared ILS runway two eight right approach
```

YAAT tries normal command parsing first. If that fails in Solo Training, the natural-language mapper tries to convert the instruction into a canonical command. An instruction it cannot convert is not sent, and the text stays in the command box. When exact command syntax matters, use the [Command Reference](COMMANDS.md).

## First Session Flow

A simple IFR departure session usually looks like this:

1. A parked aircraft calls ready to taxi, or requests pushback from a push-back stand (an IFR departure with no clearance yet calls for its clearance first: to a clearance-delivery student, else to a Ground student; an aircraft the scenario already pushed back or taxied counts as cleared).
2. Issue pushback or taxi instructions.
3. Clear the aircraft to cross or hold short as needed.
4. Clear the aircraft for takeoff.
5. Assign heading, altitude, speed, or navigation instructions.
6. Transfer the aircraft with `CT` when it is ready for the next controller.

A simple VFR pattern or inbound session may add traffic advisories, field-in-sight calls, pattern instructions, landing clearance, or frequency change approval.

Do not wait for the sim to solve the next control action. Solo pilots can call, read back, remind, and refuse unsafe or impossible instructions, but they still need you to control them.

## Pilot-Initiated Requests

You work your own position and the positions you choose below it (the Session setup popup at load, or Session settings › Positions you work); YAAT simulates the rest. A Ground student gets no tower calls: a silent simulated tower clears the departures you transfer with `CT` or `MON` for takeoff and clears arrivals to land, which then call you for taxi-in. An IFR departure with no clearance yet asks a Ground student for it first (a VFR departure's departure request reaches you only when you also work Delivery), unless an AI or online controller works Delivery or Ground there.

The simulated tower's takeoff clearance can also wait for wake behind any earlier departure on that runway or a parallel, up to 3 minutes behind a heavy on a close parallel; wake behind live traffic is not timed yet.

A departure cleared for takeoff refuses it for traffic that blocks the runway or is coming toward it and that the pilot notices ([USER_GUIDE.md](USER_GUIDE.md#warnings), "What a pilot notices"), saying "unable, traffic on final", "unable, opposite direction traffic" or "unable, traffic on the runway", and holds short without a clearance. [COMMANDS.md](COMMANDS.md) "Refused takeoff clearance" lists the traffic that counts; the simulated tower waits for all of it, noticed or not.

When you work Tower, clear it again once the traffic has gone; it calls ready again 120 seconds after refusing at the bar. The simulated tower clears it again in its turn with the same heading, circuit, exit and altitude (unless the refused clearance was for another runway), even one you never transferred; a new taxi clearance ends that for one you never transferred.

A pilot who declines lined up, before the takeoff roll begins ("unable, traffic on the runway"), stands on the runway without a clearance. When you work Tower, clear it again once the traffic has gone. The simulated tower clears it again once the runway is free and its usual delay has run from the refusal, with the same departure and altitude.

Once you take a line-up or takeoff clearance back with `CTOC`, `HS` or `HOLD`, the simulated tower does not clear that aircraft again, neither does a release, and a VFR departure at a field with no tower does not go by itself. Give it `RES`, `LUAW`, `CTO`, `CTOPP` or a new taxi first; a later `REL` or `CT` does not count ([USER_GUIDE.md](USER_GUIDE.md#ground-view), "After you take a clearance back").

At an untowered field, a VFR pilot who declined his takeoff for traffic on the runway, at the bar or lined up, goes by himself once the runway is free, 5 to 20 seconds after the refusal at the earliest ("[Auto] Untowered field — VFR departure on its own"). `HOLD` keeps him until `RES`. This does not apply to an IFR departure, one held or released for departure, a field where you work the tower, or a field that any loaded ARTCC config gives a tower.

A pilot who rejected his takeoff below 100 kt is ordered off the runway by the simulated tower 30 seconds after he stopped, once nobody is in the way. With you or AI Ground on Ground, he leaves by the next usable exit, changes to Ground and asks for taxi back ("San Francisco Ground, clear of runway 28R at N, request taxi back to runway 28R."); as Ground, taxi him and send him to the tower again with `CT` or `MON`.

He also waits for every aircraft you cleared across the runway, or onto it, between him and that exit. As Ground you then get a terminal line from the tower, "[Sim tower] Cancel SWA300's crossing of runway 28R at E, traffic taxiing off the runway", repeated every two minutes. Answer it with `HS 28R` to that aircraft, or let it cross first; for a line-up or takeoff clearance `CTOC` works too. Clear it across again once he is past.

With AI Ground or nobody on Ground there is no line, and five minutes after he stopped a cleared aircraft that stands still no longer keeps him on the runway.

With nobody on Ground, he taxis back by himself and is cleared again at the hold line. On the way the tower clears him across each runway once it is free (`[Sim tower] Cross runway {runway}`), except where auto-cross already covers the crossing.

He waits where he stopped if he reached 100 kt or more or if there is no way off and back.

Solo pilots make calls when the scenario and phase call for them. Common examples:

- Parked departures call ready to taxi after the initial delay.
- A jet or turboprop parked at a push-back stand says "request pushback" instead of calling ready to taxi; `PUSH` or `TAXI` answers it.
- With a clearance-delivery student, departures call for their IFR clearance, or a VFR departure naming a direction and altitude, instead of "ready to taxi". A beacon code (`SQ`, `RANDSQ`, `SQVFR`) or a PDC sent with `TDLSS` answers it, and the pilot stops repeating it.
- With Ground as your lowest position, an IFR departure with no clearance yet calls "Ground" for its IFR clearance first, then requests pushback or taxi once you answer.
- An aircraft scripted to push back calls ready to taxi once pushed back, naming the gate it left or the spot it reached. One scripted to taxi to a spot or taxiway hold short calls from there 10-20 seconds after stopping.
- An aircraft already taxiing, at its stand after arriving, or scripted to taxi to the runway or to parking never calls ready to taxi.
- With a radar (APP/CTR) student, IFR departures lined up at untowered fields ask for their release and wait in the Rundowns window's Hold for release section until `REL` or `HFROFF`; under `HFR` they spawn held at the runway's hold-short bar and ask from there. Unscripted runway departures at towered fields, or VFR departures at untowered ones, depart unprompted. Under any other student position, an IFR departure at an untowered field never departs on its own: it waits lined up for a takeoff clearance.
- Airborne arrivals or VFR inbound aircraft call with position and request.
- A VFR pilot's first airborne call is the full initial call: facility, callsign, type, position, altitude and request. To a tower it asks "request transition northbound to {destination}"; to approach or center it asks "request Bravo transition northbound" when its track enters a Class B within about five minutes, otherwise "request flight following to {destination}" (or "request flight following, VFR northbound" with no destination). Landing calls are unchanged, and a pilot landing at or inside the Class B asks for flight following, not a Bravo transition. A Bravo transition call counts as the pilot's Class B request, so it does not ask again.
- A VFR pilot whose first call you have not answered calls once more 45 seconds later, "{facility}, {callsign}, how do you hear me?". Any transmission to it answers it, `STBY` and `ROGER` included; a scripted timed command does not. The pilot's Class B request and "unable to hold" go out regardless. The scope check-in tag and the RPO queue show the open call as INITIALCONTACT.
- An airborne pilot's first call states its altitude and any assigned heading and speed ("level one two thousand, heading two seven zero, assigned two five zero knots").
- VFR pattern aircraft request closed traffic and may remind tower if landing clearance is still missing.
- A pattern aircraft whose circuit would cross another active runway and cannot be compressed clear of it says once, per pattern runway and side, "be advised our downwind will take us across runway three zero." It flies the normal pattern and does not refuse; separate the traffic yourself or vector it.
- Aircraft clear of the runway report clear and name the parking they picked ("clear of runway 28R at W, taxi to gate 29"): the stand or parking area in their flight-plan remarks when a free stand there can be taxied to, else one of their own choosing. They then ask again every two minutes until someone issues a taxi clearance. When no parking fits the aircraft, the call asks for "taxi to parking" with no spot named, and you pick where it goes. An arrival you push back before it has asked calls once the push is over ("clear of the runway, taxi to parking 29").

Requests remain pending until you handle the underlying need. `STBY` and `ROGER` acknowledge the call, but they do not satisfy a taxi, departure, landing, approach, or airspace-entry request. A pilot told to stand by waits longer before following up.

An IFR arrival you work as approach or center, once you have answered its check-in, asks "request lower" once it is 1,000 ft above its descent profile (field elevation plus 300 ft per mile of route left, or a published STAR altitude ahead; an "at or above" altitude does not count, since it is no altitude to be down at). It does not ask within 10 NM of the destination or at or below field + 3,000 ft; the approach request takes over there. Any descent answers it (`DM`, `DVIA`, a `CFIX` or `DCTF` crossing that takes the aircraft down, `CM` or `EXP` with an altitude, or an approach clearance); `CT`, `FC` and `HOLD` close it, and other instructions leave it open, so the pilot asks again after two minutes (150 seconds after `STBY`), twice at most. A pilot that holds a descent, a climb, a hold or an approach clearance does not ask; a `CFIX` keeps it quiet only when the crossing takes the aircraft down. After you clear a descent, the pilot waits at least three minutes and asks again only once 2,000 ft above its profile. A request for lower or for an approach that has gone unanswered through its repeats stops, and no longer holds back the pilot's other calls. A request for lower that stopped asks once more, two minutes or later after its last repeat, once the aircraft is 2,000 ft above its profile. A `PA` that denies a request for lower asked from the 1,000 ft band caps it the same way: the pilot asks once more, no sooner than two minutes after the `PA` and only once 2,000 ft above its profile, then stays silent until a descent clearance; a `PA` that denies a request asked from the 2,000 ft band, or the re-ask itself, ends the asking at once.

A SID departure you work as departure, approach or center that levels below the altitude of its first heading or course leg asks once: "level 3,000, heading 095 until 4,000, request higher." (a course leg says "course 095"). It asks the moment it levels under a PDC or TDLS hold (a SID initial altitude, or "climb via SID except maintain"), and 60 seconds after levelling under an altitude you gave (a maintain, a CTO climb-to, a climb via in flight, a crossing). Any altitude command you give restarts the wait. It asks once per departure and does not re-ask, so answer with a new altitude or a climb via. It does not ask on an ODP or VCOA departure, when the altitude it holds is its filed altitude, or when a crossing or leg ceiling holds it level. A pilot tuned away from you calls once back.

An arrival with no approach assignment asks "request approach assignment". It does not ask once you have cleared it for an approach, including a clearance held until its route reaches the connecting fix (`CAPP`, or `AT fix CAPP`), or told it what to expect with `EAPP`; an `EAPP` given after it asked answers the request. The scenario's own expected approach does not count, so an arrival you have not told still asks. A `RWY` to a different runway than the expected approach's lets it ask again.

An IFR aircraft whose route has run out flies direct to its destination (one whose filed route ends at the destination, or that was given `DCT <destination>`, simply keeps on to the field and holds) and, between 1 and 5 minutes out, calls the minutes to the field ("2 min from {airport}, request further clearance."; once while it is still on the direct; under a minute out it makes no call and the holding report carries the request). On reaching the airport it holds there (right turns, inbound on the course it arrived on) and reports "holding over {airport}, {altitude}.", then asks "holding over {airport}, {altitude}, request further clearance." again every 5 minutes, stating the altitude in force at that moment. A pilot tuned away from your frequency (to an AI controller's position too) says none of this; the call or holding report comes once it is retuned to you, and an open request stays open until then. Any lateral clearance (an approach clearance, `APT` to a different airport, `DCT`, a heading, a route or a new hold) ends the hold and the re-asks; an altitude or speed instruction is obeyed and the hold continues; a contact or frequency change closes the request. VFR aircraft fly straight on; one that cancels IFR in the hold stops asking and keeps holding until an instruction ends it.

`STBY` and `ROGER` can still establish two-way communications for Class C airspace when targeted at that aircraft. That is separate from satisfying the request.

## Solo-Specific Command Habits

Most commands work the same in Solo Training and RPO mode, but a few matter more because the Session Report can score the actual controller action.

| Situation | Use in Solo Training | RPO shortcut to avoid |
|-----------|----------------------|-----------------------|
| Issue traffic information | `RTIS <clock> <miles> <direction> <type> [altitude]` — or a VFR form (`RTIS NR 2 C172`, `RTIS BASE R 2 28R M20P`, `RTIS OVER VPCOL C172`) | `RTIS <callsign>`, bare `RTIS`, `RTISF` |
| Issue field information | `RFIS <clock> <miles>` | bare `RFIS`, `RFISF` |
| Issue a safety alert | `SAFAL <clock> <miles> [L\|R] [C\|D]` | No forced shortcut |
| Issue a wake advisory | `CWT`, `CTO ... CWT`, or `CLAND [NODEL] CWT` | No forced shortcut |
| Clear VFR through Class B | `CLBRV` / `CBRV` / `BRAVO` | No forced shortcut |
| Hold VFR outside Class B | `RMOB [minutes]` | No forced shortcut |
| Cross a runway from a hold short | `CROSS {runway}`; a new `TAXI` or `TAXIAUTO` does not clear it, and drops a `CROSS` not given with it | A `TAXI` that carries the crossing |
| Acknowledge without a maneuver | `STBY` / `ROGER` | No forced shortcut |
| Ask a pilot to repeat | `AGAIN` (whole transmission) or `AGAIN CS` (call sign only); with no aircraft selected it goes to the pilot whose call awaits you, else the last to call | No forced shortcut |
| Answer a blocked call | `BLOCKED` (all blocked pilots call again), or `AGAIN` to one of them | No forced shortcut |
| Stand by a caller without its call sign | `STBY` with no aircraft selected; it does not establish communications | No forced shortcut |
| Use visual follow | structured `RTIS` first, then `FOLLOW` or `CVA ... FOLLOW` | forced traffic-in-sight shortcuts |

A refused RPO-only command, such as `CLANDF`, shows only its terminal error line; the pilot does not answer "unable".

The full syntax and behavior details live in [Command Reference: Solo Training Command Differences](COMMANDS.md#solo-training-command-differences), [Pattern Commands](COMMANDS.md#pattern-commands), and [Approach Control Commands](COMMANDS.md#approach-control-commands).

Structured `RTIS` accepts the radar clock form or any of the three VFR descriptive forms (relative position, pattern leg, landmark); the altitude is optional and matching is tolerant, so a within-tolerance-but-imprecise call still counts with a low-severity coaching note.

In the client, Report traffic in sight… opens a flyout where you type the advisory as you would say it (`2 4 w sr22 35`) and Enter sends the structured `RTIS`; it has no bare-`RTIS` or callsign entry. The session settings **Pre-fill traffic advisories** (set to **Left for the student**, it leaves the clock, miles and direction for you to work out) and **Live advisory check** (grade the call as you type it) change what it shows; see the [User Guide](USER_GUIDE.md).

Structured `RFIS` is the solo-mode way to give field-position information for visual approaches; it records proof and lets the pilot acquire the field normally. In the client, Report field in sight… opens a flyout of the field's clock and miles, and Enter sends `RFIS {clock} {miles}`; with **Pre-fill traffic advisories** set to **Left for the student** it starts empty. Bare `RFIS` and `RFISF` stay RPO-only shortcuts. `CWT` is phase-transparent and records caution-wake-turbulence proof; when you use bare `CWT`, the report applies it only when there is exactly one current wake-advisory context for that aircraft.

## Built-In Safeguards

Solo Training keeps several aviation-facing safeguards active:

- VFR aircraft ask for a Class B clearance about two minutes before the boundary and repeat the request if unanswered (while holding at the boundary the repeat says where they wait: "orbiting outside the bravo, still request clearance into the bravo" or "level 2,000 below the bravo, still request clearance into the bravo"); they hold outside until cleared with `CLBRV`, or until you vector them (heading, direct, pattern entry, approach clearance) into the Bravo, which counts as the clearance and is read back as "cleared into the bravo". `RMOB` (or `RMOB 5`, the minutes to expect clearance, 1 to 60) keeps a pilot outside instead: it reads back "remain outside the bravo, expect clearance in five minutes", holds at the boundary and takes no implicit clearance into that Class B, so a later vector into it is read back as "heading zero niner zero takes us into the bravo, we're not cleared" and the pilot keeps holding, until you give `CLBRV`. A pilot that was waiting asks once more, "any estimate on the bravo?", about five minutes later (the minutes plus a minute when you gave them), and repeats it once if unanswered; `STBY` leaves it holding silently, and a second `RMOB` ends the asks. Told to remain outside from inside the Class B, the pilot says "we're inside the bravo, say intentions" and keeps its clearance. A clearance is for one Class B: a pilot cleared into one asks again for another. It ends when the aircraft lands to a full stop, or once it has entered the Class B and then stayed outside it for two minutes with no re-entry ahead; a touch-and-go, a frequency change or climbing out under a shelf keeps it.
- An uncleared VFR pilot in a traffic pattern or on an approach whose path would take it into a Class B through its side (the pattern or approach it will fly over the next minute, turns included, not only the straight-ahead track) does not fly into it: it starts an orbit in front of its phase, outside the Class B, and says so ("that'll take us into the bravo; we'll orbit left here, request bravo clearance"), which also asks for the bravo. It resumes the pattern or approach once you clear it with `CLBRV` or vector it into the Bravo, or when the Class B can no longer be entered, which includes the rest of its pattern or approach clearing the Class B by an orbit radius: it then resumes on its own, still uncleared. Under `RMOB` it orbits the same way but asks for nothing ("that'll take us into the bravo; we'll orbit right here"). A pattern entry, `MLT`/`MRT`, approach clearance or `PTAC` whose cleared path would take the pilot into an uncleared Class B is caught when you issue it: the readback ends ", that'll take us into the bravo, request bravo clearance." and the pilot asks for the bravo (under `RMOB`, or with a request for that Class B already open, it says "that'll take us into the bravo" and asks for nothing); it then orbits at the boundary as above. A clearance with a reaction delay says nothing at readback and the orbit speaks later. In an RPO session you get one instructor warning at the clearance, "{callsign}: cleared path enters the {area} Class B uncleared in {n} s (RPO session: no hold)", and the aircraft flies it. Below 400 ft AGL it will not orbit: it says "unable to hold, continuing" and flies on beneath the Class B shelf. An orbiting pilot never descends.
- An uncleared VFR pilot stays beneath a Class B shelf in every airborne phase, not only in free flight: a pattern, an approach, a go-around or a departure climb levels at the round hundred below the shelf floor instead of climbing into the Class B (a departure from an airport inside the Class B's surface area counts as cleared and is never capped). A `CM`, `DM` or at-or-above altitude at or above the floor draws one "unable 3500, that'd put us in the bravo, we can do 2000" per command, and the pilot flies the lower level; an at-or-below restriction draws nothing. The cap lifts when you clear the pilot into the Class B (`CLBRV`), once the aircraft is clear of it laterally, or on landing. It applies in Solo Training only; in an RPO session every altitude is flown as given.
- VFR aircraft hold outside Class C airspace until two-way communications are established.
- Aircraft on a published approach warn near DA/MDA if no landing clearance exists, then go around at minimums if still uncleared.
- Aircraft on approaches without published minimums keep the legacy short-final warning and 200 ft AGL no-clearance go-around.
- Live solo maneuver clearances that the aircraft cannot accept produce an `unable` pilot readback when YAAT has a reason.

These safeguards are training aids. They make missed clearances and airspace gates visible on the frequency; they do not replace normal control.

## Session Report

**Scenario > Session report** updates live in Solo training mode: score and grade, active safety or separation issues, coaching notes, event timeline, approach outcomes, runway statistics, and an **Aircraft** tab with one debrief row (operation, route, times, status, findings, a coaching note) per aircraft that has passed through your airspace.

**Show on timeline** there filters the rewind bar's markers to that callsign and rewinds to its spawn. The bar marks findings (red Safety, amber Warning, blue Coach) and commands (grey); click one to rewind to it.

A `CTO` you give while the aircraft still has a runway to cross on the way to its departure runway (7110.65 3-9-10.d) is accepted, and the report gets a Runway / Wake warning, **Takeoff clearance with a runway still to cross** (6 points), once per aircraft and runway. A cleared crossing counts until the aircraft is across, so wait, then issue the takeoff clearance.

It does not apply to a `CROSS` of that runway in the same line (`CROSS 28R, CTO 28L`), `LUAW`, an intersection departure at the runway the aircraft is held at, an aircraft lining up or lined up, or a conditional `CTO` (`AT`, `LV`).

With traffic of your own and no command all session, the report reads **Not graded**, with no number; **No commands issued, so nothing was scored.** replaces the score bars. The grade returns once you issue an accepted command to a pilot or make a STARS or ERAM track or handoff entry.

**You are scored on your own traffic.** Separation, runway, rejected-takeoff and approach findings count only for an aircraft whose track a position you work owns, or one that has checked in and is tuned to such a position. You work your own position and those in **Positions you work** that no AI controller staffs.

A separation or runway finding counts when any aircraft it names is yours. An approach is judged when the aircraft is first established on it: one that is not yours then costs no points, though it is still listed with the approach outcomes.

Session Report rows are coaching and debrief material from YAAT's scoring model, not CRC conflict alerts.

Current scoring covers IFR radar separation, Class B/C VFR-related separation where applicable, Class C outer-area IFR/VFR advisory service using YAAT's 20 NM training approximation, same-runway, reciprocal, intersecting-runway, converging-runway, and wake events, runway-not-clear findings (an aircraft on, crossing or past the hold line of the runway when another takes off or crosses the landing threshold; a line-up or hold in position behind the threshold counts only at airports without full safety logic, and a crossing beyond a LAHSO arrival's hold-short point does not count), structured traffic-advisory proof, safety-alert proof, wake-advisory proof, field-in-sight proof, visual-follow states, and related runway/approach outcomes.

IFR radar separation is scored against 3 NM or 1,000 ft. When you work a center position, a pair with at least one aircraft not owned by an approach (STARS) position is scored against 5 NM or 1,000 ft. Nothing is raised at exactly 1,000 ft, and between 5 and 5.5 NM you get a warning only while the two are closing. Two aircraft that both came to you from an approach control are not flagged while they are at least 3 NM apart and steadily getting farther apart. The 3 NM area up to FL230 near radar sites is not modelled. Safety alerts and traffic advisories are still judged at 3 NM, and conflict alerts are unchanged.

VFR/VFR and other no-minima proximity cases can appear as Advisory / Visual findings rather than Separation findings. A VFR-on-top (OTP) aircraft is scored as a VFR party for separation and never receives an IFR-separation finding. ARTCC `WakeDirectives` custom data can adjust wake scoring for documented local waivers and facility wake-advisory directives without adding new student commands.

The report uses your accepted solo-mode commands as evidence, not an instructor's. YAAT tells them apart by the VATSIM account of the CRC session at your position; when it cannot tell (no CRC session there, for instance), every command counts.

That is why structured `RTIS`, `SAFAL`, and `RFIS` matter for scored advisory, safety-alert, and visual-approach proof. Advisory proof is only required for aircraft still in the student's service: they have made initial contact, have not been transferred away with `CT` or `FCA`, and are not owned by another student position when position ownership is available.

## Scenario Author Notes

Existing ARTCC and local scenarios can work in Solo Training without changes. They become more useful when they include:

- parking spawns for departure practice,
- arrival generators for sustained arrival practice,
- expected approaches and destination/runway data,
- handoff and frequency data for `CT`, `FCA`, and controller-target readbacks,
- difficulty levels for progressive workload,
- representative VFR traffic near Class B/C shelves when practicing airspace entry and communication.
- a `studentLowestPosition` in the scenario's sidecar (`DEL`, `GND`, `TWR`, `APP` or `CTR`), which settles the lowest position the solo student works, so the student is not asked in the Session setup popup. A value outside those five is ignored and the popup asks. A value above the student position's own level (`TWR` for a Ground student) is ignored too, and the Scenario Editor's Checks warn about it.

YAAT should document these expectations, but official scenario design belongs to each ARTCC's training staff. Avoid treating generic solo scenarios as facility curriculum unless the facility has reviewed and adopted them.

## Procedural References

Solo Training behavior is grounded in the local FAA references bundled with the repo. The most relevant sections for this guide are:

- AIM 3-2-4 for Class C airspace entry and communication context.
- AIM 4-2-2 and 4-2-3 for radio technique and contact procedures.
- AIM 4-4-7 and 7110.65 2-4-3 for clearance acknowledgement and readback expectations.
- 7110.65 2-1-6 for safety alerts.
- 7110.65 2-1-21, 7-8-2, and 7-9-5 for traffic advisory context.
- 7110.65 7-6-9 for VFR sequencing/follow behavior.
- 7110.65 7-8-4 for Class C two-way communications.
- 7110.65 7-9-2 for VFR operations in Class B airspace.
