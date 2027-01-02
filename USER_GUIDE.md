# YAAT User Guide

YAAT (Yet Another ATC Trainer) is an instructor/[RPO](#glossary) desktop client for air traffic control training. It works alongside [CRC](#glossary) (the [VATSIM](#glossary) radar client) — you control simulated aircraft in YAAT while students view them on CRC's radar display.

**New to YAAT?** Start with the [Getting Started guide](GETTING_STARTED.md) for installation, first connection, and your first scenario.

## Table of Contents

- [Interface Overview](#interface-overview)
  - [Main Window](#main-window)
  - [Tabs and Pop-Out](#tabs-and-pop-out)
  - [Terminal Panel](#terminal-panel)
  - [Command Bar](#command-bar)
  - [Keyboard Shortcuts](#keyboard-shortcuts)
- [Views](#views)
  - [Aircraft Right-Click Menu](#aircraft-right-click-menu)
  - [Aircraft list](#aircraft-list-1)
  - [Ground view](#ground-view-1)
  - [Radar](#radar-1)
  - [Flight Strips](#flight-strips)
  - [vTDLS](#vtdls)
  - [Flight Plan Editor](#flight-plan-editor)
  - [Session Report](#session-report)
  - [Applying a Layout or Another Scenario's Views](#applying-a-layout-or-another-scenarios-views)
- [Scenarios and Weather](#scenarios-and-weather)
  - [Loading a Scenario](#loading-a-scenario)
  - [Unloading a Scenario](#unloading-a-scenario)
  - [Loading a Weather Profile](#loading-a-weather-profile)
  - [Viewing METARs](#viewing-metars)
  - [Loading Live Weather](#loading-live-weather)
  - [Weather Editor](#weather-editor)
  - [Weather Timelines (V2 Format)](#weather-timelines-v2-format)
  - [Aircraft Generators Editor](#aircraft-generators-editor)
- [Scenario Editor](#scenario-editor)
  - [Opening the Editor](#opening-the-editor)
  - [The Scenario List](#the-scenario-list)
  - [Editor Commands](#editor-commands)
  - [Test in Room](#test-in-room)
  - [Editing a Scenario](#editing-a-scenario)
  - [Spawn planner](#spawn-planner)
  - [Route composer](#route-composer)
  - [Apply Route](#apply-route)
  - [Live Findings](#live-findings)
  - [Scenario metrics](#scenario-metrics)
  - [N-number finder](#n-number-finder)
  - [Routes and Timing](#routes-and-timing)
  - [Exporting JSON](#exporting-json)
  - [Airport Editor](#airport-editor)
- [Solo Training](#solo-training)
- [Commands](#commands)
  - [Compound Commands](#compound-commands)
  - [Helicopter operations](#helicopter-operations)
- [Simulation Controls](#simulation-controls)
  - [Timeline / Rewind](#timeline--rewind)
  - [Bookmarks](#bookmarks)
  - [Save / Load Recordings](#save--load-recordings)
  - [Live Traffic](#live-traffic)
- [Multi-User Features](#multi-user-features)
  - [Aircraft Assignments](#aircraft-assignments)
  - [Room Members](#room-members)
  - [Controllers](#controllers)
- [Connecting CRC for Students](#connecting-crc-for-students)
- [Customization](#customization)
  - [Autocomplete](#autocomplete)
  - [Macros](#macros)
  - [Favorite commands](#favorite-commands)
  - [Command History](#command-history)
  - [Settings](#settings)
  - [Window State](#window-state)
  - [Updating YAAT](#updating-yaat)
- [Glossary](#glossary)

---

## Interface Overview

### Main Window

![Main YAAT window with the OAK Clearances Intro scenario loaded](docs/user-guide/img/main-window-overview.png)

The YAAT window has three areas:

1. **Tab area** (top) — three views: Aircraft list, Ground view, Radar
2. **Terminal panel** (bottom) — scrolling log of commands, responses, warnings, and errors
3. **Command bar** (bottom edge) — where you type commands

The menu bar provides access to File (connect/disconnect), Scenario (load/unload/weather/active runways), Room (members/students), View (pop-out windows, bars, layouts), Tools (Settings, Import / Export, Scenario Editor, Airport Editor, Copy traffic feed URL, CRC environments), and Help.

#### Planned server maintenance

When the server restarts for a planned deploy or upgrade, YAAT saves your active training room and pauses the scenario. An **amber banner** appears at the top of the main, radar, and ground windows with a live countdown (for example, "Server restarting for planned maintenance — session resumes in ~30s"). **Command input is disabled** while the countdown runs.

After the server is back, the client **automatically rejoins the same room**. A short **green confirmation** appears (for example, "Reconnected to your room — session resumed at 3:02"), then the banner dismisses. Aircraft, routes, phases, strips, ASDEX/ERAM layout, line numbers, in-flight coordination items, and the room's kicked and invited members are restored from the save point; the scenario stays **paused** at the moment of the restart so you can resume when ready.

This applies only to **planned** restarts announced by the server. An unexpected crash does not restore the session. Operators deploying the hosted server can read [docs/session-persistence.md](docs/session-persistence.md).

### Tabs and Pop-Out

![Main window after Ground view and Radar have been popped out](docs/user-guide/img/main-window-popped-out.png)

The **View** menu has three submenus: **Windows** (the pop-outs, new Ground window, new Radar window, Strips and vTDLS), **Bars** (the favorites bar and panel, the Notes window, the Rundowns window, the timeline bar) and **Layout** (saved layouts, Reset aircraft list columns).

Each view can be popped out into its own window via **View > Windows > Aircraft list / Ground view / Radar / Terminal / Controllers / METAR**, or with its hotkey: **Ctrl+Shift+L** aircraft list, **Ctrl+Shift+G** ground, **Ctrl+Shift+R** Radar, **Ctrl+Shift+E** terminal, **Ctrl+Shift+C** controllers, **Ctrl+Shift+M** METAR (all rebindable in **Settings › Keys**, and shown beside each menu item).

The hotkeys work from any YAAT window, pop-outs included. When a view is popped out, its tab disappears from the main window and a separate window opens. Close the pop-out window (or uncheck the menu item) to dock it back as a tab.

All views can be popped out simultaneously. Pop-out state and window positions are remembered across sessions.

**View > Windows > New ground window…** opens an additional, independent copy of the Ground view ("Ground view #2 — KOAK", …). Because a second view has no obvious target, it asks which airport to base it on first: pick one of the ARTCC's airports (the scenario's primary airport is preselected) or type any airport the navigation database knows.

An extra Ground window shows that airport's ground layout (choosing the main view's airport simply shows the same layout again).

Each extra window keeps its own centre, range, zoom, rotation, filters, DCB and datablock positions, and remembers them separately from the main view, per student position (per scenario when it has none; a live session with none keeps nothing); the selected aircraft is shared across every window and the Aircraft list, so clicking a target anywhere selects it everywhere.

Close an extra window to remove it; open extras (with their airports) are restored on the next launch and are saved in layouts. Settings toggles that apply app-wide act on the main Radar and Ground views only. The marker commands (`.ff`, `.markers`) act on the Radar that last took the focus.

The **Radar** tab of the main window (the third tab) is the instructor radar, described under [Views › Radar](#radar-1). It docks in the tab or pops out into its own window.

**View > Windows > Radar** (**Ctrl+Shift+R** by default; rebindable in **Settings › Keys** as "Pop out Radar") pops the Radar out into its own window, or docks it back into the tab. Closing the Radar window docks it back with the same state. Whether it is popped out is remembered across sessions, and the Radar's state is saved when its window closes, when your position changes facility and when YAAT exits.

Docked in the main window, **Esc**, **Ctrl+M** and **Ctrl+Shift+T** reach the Radar only while keyboard focus is in it; Esc and Ctrl+T in the command box keep their own meaning. In the pop-out window they always reach the Radar.

**View > Windows > New radar window…** (after New ground window…) opens another Radar of the same facility, with no airport prompt, titled "YAAT Radar #2", "#3" and so on; a closed window's number is reused. Each extra window keeps its own range, centre, maps, markers and tools, saved per window when it closes and when YAAT exits, and opens with defaults the first time. Open extra windows are not reopened at startup.

Typed `.scope`, `.view`, map-tool and marker commands act on the Radar whose canvas last took the focus; closing that window sends them back to the main window's Radar. A window's own toolbar and cards (range step, MAP toggles, a card's close and dock) always act on that window, whichever Radar has the focus. Unload, restart, rewind, per-aircraft clears and the weather lines reach every open Radar. A measuring line or anchor shows only in the Radar window that placed it, and the next typed `.rbl A B` places on the Radar that took the focus last, the main window's Radar before any; closing the window that held it hands it back to the main window's Radar, and drops the lines and anchor that window held.

**Layouts** save and restore named window arrangements — geometry, minimized/maximized/always-on-top state, dock/pop-out state of every pop-out window, the Radar's included (Controllers, METAR and the favorites panel too), the docked terminal's size, which extra Radar and Ground windows are open, whether the favorites bar is shown, whether the [Rundowns window](#hold-for-release) is open, DataGrid columns, which [favorite sets](#favorite-sets) are loaded and in what bar order, and which Strips and vTDLS tabs are open.

A layout never holds Radar, ground or terminal view settings (a Radar window keeps its own saved state, per student position or, with none, per scenario), so one layout works in every scenario. The **View > Layout** submenu lists your saved layouts (click one to apply it), then **Save layout "name"** (greyed out until a layout is loaded), **Save current as layout…**, **From this scenario's views…** (see [Applying a Layout or Another Scenario's Views](#applying-a-layout-or-another-scenarios-views)), **Manage layouts…** (apply, update from the current arrangement, rename or delete) and **Reset aircraft list columns**.

Applying a layout brings its saved windows to the front (un-minimizing them if needed) and leaves focus on the main window; a window the layout saved minimized is restored minimized. A layout saved before it recorded the open Strips/vTDLS tabs leaves your open tabs as they are, and a saved tab that no longer exists is skipped. Applying a layout pops the Radar in or out and opens or closes extra Radar windows to match, each extra window starting from its own saved state and placed at the layout's geometry; a layout saved before it recorded the Radar leaves your Radars as they are.

Applying a layout by name, saving with **Save current as layout…** and **Update from current** in Manage layouts each make that layout the loaded one, and YAAT remembers it across restarts. **Save layout "name"** (for example `Save layout "Tower cab"`) then saves the current windows over the loaded layout at once, with no confirmation, and the status line reads `Saved layout "Tower cab"`; with no layout loaded it reads **Save layout** and is greyed out. Renaming the loaded layout keeps it loaded; deleting it leaves none loaded.

Window profiles saved by an earlier version appear as layouts with the same names. Useful for keeping separate GC and LC layouts (each with its own favorite sets) and switching between them in one click.

**Always on top:** Pin a window above all others per window in Settings › General › Windows (Main window, Ground view, Radar, Aircraft list, Terminal, Flight strips, Favorites).

On Windows, the toggle is also available in the title-bar system menu (right-click the title bar or click the window icon). On macOS, the toggle is in the menu bar under Window → Always on Top while the pop-out is focused. On Linux, your window manager's title-bar context menu typically provides a native "Always on Top" item that reflects the same state.

### Terminal Panel

The terminal panel shows a scrolling history of all commands and server feedback, visible to all connected [RPOs](#glossary).

![The terminal panel after a scenario load, ending with the FH 270 command echo and the aircraft's "Fly heading 270" response](docs/user-guide/img/terminal-panel.png)

#### Entry Format

Each line shows:
```
HH:MM:SS  CMD  AB  UAL123  FH 270
```
- **Timestamp** — when the entry was received
- **Kind tag** — entry category (CMD, RSP, SYS, SAY, WRN, ERR, CHAT, TDLS, STRP)
- **Initials** — who issued the command
- **Callsign** — which aircraft was targeted
- **Message** (colored by type):
  - **White** — command echo (CMD)
  - **Light gray** — server response/feedback (RSP)
  - **Gray** — system message (SYS)
  - **Green** — SAY (instructor messages)
  - **Blue** — SAY with initials AI, what an [AI controller](#ai-controller-lines) says
  - **Dim gray, indented** — why the AI controller gave the command above
  - **Orange** — warnings (WRN)
  - **Red** — errors (ERR)
  - **Cyan** — chat messages (CHAT)
  - **Amber** — vTDLS PDC broadcasts (TDLS)
  - **Violet** — flight-strip commands and feedback (STRP)

Every terminal color is customizable under **Settings › Terminal**. The colors named here are the Dark theme's; in the Light theme each channel still at its default shows a darker equivalent (white becomes near-black).

#### AI Controller Lines

AI controllers run only on a local server whose `Yaat:ControllerAi:Enabled` setting is on. Under each command one gives, the terminal shows what it says (a blue **SAY** line, initials AI) and why (a dim indented line without a tag or timestamp of its own), also when the command is refused. A command the controller has no words for shows the reason alone. In a solo session the student sees these lines too.

**You work Tower.** The local server staffs AI Ground only, so outside a solo session somebody in the room is taken to be working Tower, whether or not anyone holds that position. AI Ground sends a departure to Tower once its last runway crossing is behind it (a hold short of a runway that you have cleared counts as one), also when it is already holding at its own runway. If you send that aircraft back to Ground with `CT`, Ground sends it to you again.

It holds an aircraft short of a runway that is active, in use or of unknown status while it asks, in a line such as `[AI-COORD] OAK_GND requests cross runway 28R at B for N152SP`. It still crosses a runway known to be inactive itself, so list a runway with `ARWY` before you start to use it.

Answer by giving that aircraft `CROSS {runway}`. An unanswered request repeats every 120 seconds, each time with an amber "no answer from Tower" warning. If nobody plays Tower, those aircraft and the departures wait.

At San Francisco the west end, taxiway Z between C and Z2, is Tower's while the 28s depart. AI Ground taxis an aircraft bound through it with a hold short (`HS Z2` from the south, `HS Z` from C) and asks when it is near: `[AI-COORD] SFO_GND requests the west end for UAL4607`. Answer by giving that aircraft `RES` once no departure is in the way. An unanswered request repeats like one for a crossing. If the 28s stop departing, AI Ground releases the aircraft itself once no departure is in the way.

After a rewind, or when you gave the hold short yourself, AI Ground does not know the hold as its own and leaves the aircraft there. After two minutes the terminal says so once: `UAL4607 still holds short of Z2; the west end is free: RES releases it`.

AI Ground says one hold short at a time. The taxi names the first place the aircraft must stop at, and the release names the next: `continue taxiing, hold short of runway 1L`.

AI Ground does not send a taxi into other traffic: one met head-on, one stopped in the way, or one whose route crosses or joins it on the movement area at about the same time, up to two minutes ahead. It takes a clear way round that costs little more, and may answer `STBY` until there is one.

When exactly one taxiing aircraft is in the way, it may issue the taxi with a condition instead. With `TAXI … , GIVEWAY {callsign}` the aircraft starts at once and stops short of where the routes meet. With `BEHIND {callsign} TAXI …` it waits where it stands until the other has passed, as it always does when the two would meet head-on.

AI Ground also answers a pilot on its frequency who holds under a `GIVEWAY`, yours included, and reports that the traffic appears stopped. It sends `RES` when the stopped aircraft stands clear of what is left of his route (half of both wingspans plus 25 ft), nothing else blocks it, nobody waiting in line would be locked in and neither of the two is by a runway. Otherwise it answers `STBY` with the reason, once each time he asks, and judges again every 5 seconds.

The **Why** chip hides the reasons, and the **SAY** chip hides what pilots and AI controllers say. The **Filter...** box keeps or hides a reason together with its command, and copying leaves out the indent.

#### Timestamp Mode

The button at the left of the filter toggles cycles what the leading timestamp shows: **CLK** (wall-clock `HH:MM:SS`, the default), **SIM** (scenario-elapsed `m:ss` — the time you'd scrub to), or **CLK+SIM** (both, `HH:MM:SS  [m:ss]`). The choice persists across sessions. Lines with no scenario time (e.g. a system message before a scenario is active) show `--:--` in the SIM column.

#### Scrub to a Moment

Right-click any terminal line and choose **Rewind to m:ss** (the line's scenario time, e.g. **Rewind to 1:30**; `h:mm:ss` past the first hour) to jump the replay timeline to the scenario-second that line happened — a command, chat, SAY, response, or warning. This is the fastest way to get back to "right when I issued that clearance."

It's enabled whenever the timeline bar is showing (a scenario is loaded and **View > Bars > Timeline bar** is checked) and the line has a known scenario time; otherwise the item reads **Rewind to this moment** and is greyed out. Loading a recording or bug bundle repopulates the terminal with the full session history, so every line stays scrubbable after a load.

The same menu's **Flag…** [flags](#bookmarks) the line's second with a note, naming the line's aircraft when it has one. It is greyed out on a line with no scenario time, a line later than the current second, and a line from before the present scenario load, restart, recording load or room join. A rewind does not grey out earlier lines you have reached again.

![The terminal's right-click menu on an aircraft's response line, offering Rewind to 1:30, Flag… and Clear](docs/user-guide/img/terminal-rewind-menu.png)

#### Filters

The terminal header includes toggle buttons to filter entries by kind: **Why**, **CMD**, **RSP**, **SYS**, **SAY**, **WRN**, **ERR**, **CHAT**, **TDLS**, **STRP**. Click a toggle to hide/show that kind. The **STRP** toggle hides flight-strip command echoes and their feedback in one click, which is handy when strip traffic is burying requests and commands.

**Shift+Click** a toggle to *solo* that channel (hide all others); Shift+Click it again to restore the previous set. Hidden entries remain in the backing store — toggling a filter back on restores all entries. All entries are always written to the client log file regardless of filter state. Filter state persists across sessions. The **Filter...** box beside the toggles shows only lines containing its text (a callsign, say); the **✕** beside it clears it.

#### Sound Cues

A short sound plays when a **SAY** or **WRN** line appears, so a message or warning is noticed without watching the terminal. Both cues are on by default and are set under **Settings › Terminal › Sounds**.

- **SAY** plays for a live SAY line and for an RPO pilot transmission shown as text. It stays silent only when the pilot voice actually speaks that line: the voice is on, its volume is above 0 and the line is one the server voices (a solo pilot's answer or call). A readback shown to the RPO and a SAY you send directly are never voiced, so they keep their sound. In a solo session a pilot line on another position's frequency plays no sound at all.
- **WRN** plays for a live warning line.
- A cue never plays for the history of a loaded recording, for a channel whose toggle is off, or for a line the **Filter...** box hides. The same cue twice within half a second plays once.

Each cue has its own switch and its own sound: three are shipped for each, or choose **Own file…** to pick a WAV file from your computer; the **Choose file…** button after the **Play** button opens the picker for that cue. A file longer than 5 seconds is not used: the default sound plays instead and a warning is logged once. A file you overwrite is picked up again on its next play. The **Play** button previews the choice at the **Sound volume**, which both cues share. The shipped sounds are CC0, credited in `NOTICE`.

#### Multi-User Visibility

All RPOs connected to the same scenario see each other's commands in their terminal.

In a solo training room the student's terminal shows a pilot's readback or call as the pilot says it ("follow the traffic"), while every other connection, an instructor's included, sees the same line naming the traffic by callsign ("follow N2468K").

#### Chat Messages

Type a message prefixed with `'`, `/`, or `>` to send a text chat to all RPOs in your scenario:

```
'Switching to RNAV approach
>Ready for next aircraft
```

#### Resizing and Pop Out

Drag the splitter bar between the aircraft grid and terminal panel to resize them (the terminal keeps between 15% and 85% of the height, and snaps back if you drag past that). The size is remembered across restarts and across popping the terminal out and back in, and [layouts](#interface-overview) save it.

Check **View > Windows > Terminal** (or press **Ctrl+Shift+E**) to undock the terminal into a separate floating window. The command input bar moves to the terminal window. Uncheck the menu item (or close the window) to return it to the main window.

#### Warnings

Warning messages appear when the simulator detects potential issues:

- **Missed FRD condition**: `Missed condition at SUNOL R090 D020 (closest: 2.3 NM)` — an aircraft passed through an FRD trigger point without getting close enough.
- **Illegal approach intercept**: `Illegal intercept: turned on final 5.2nm from threshold (min 9.0nm) [7110.65 §5-9-1]` — an aircraft was vectored onto final closer than the minimum intercept distance. A `JFAC`/`JLOC` join with no approach clearance in force has no legal limits and draws no warning.
- **Steep `CAPP` vector**: `CAPP ILS28R: 40° intercept exceeds 7110.65 5-9-2 TBL 5-9-1 maximum 30° — expect overshoot` — a `CAPP` issued on a heading that cuts the final approach course steeper than the table allows (20° within 2 nm of the approach gate, 30° otherwise, 45° for helicopters), judged on the track the aircraft makes good in the wind. " — expect overshoot" is added only when the cut is over 30°. The aircraft still joins: a cut over 30° (up to 90°) starts its turn at the lead a 30° cut needs, goes through the course and corrects back.
- **Pilot overshoot report**: when that join carries the aircraft past full-scale localizer deflection on the far side of the course, the pilot says once "went through the localizer, correcting back." ("the final approach course" for an approach without a localizer); the RPO terminal line adds the approach and how far off, in feet left or right. The approach stays in force.
- **Occupied-runway clearance**: a landing-family clearance (`CLAND`/`COPT`/`TG`/`SG`/`LA`/`LAHSO`/`CLANDF`) issued while traffic is holding in position or taxiing to line up on that runway, or `LUAW` authorized while an aircraft still holds such a clearance for it and has not yet touched down (7110.65 3-9-4; once the arrival has landed, `LUAW` behind it is the 3-9-4.a case and stays silent).

  The clearance still goes through — this is a mentor reminder. Not shown at airports whose vNAS config has ASDE-X safety logic (e.g. SFO).

  A second `LUAW` on a runway that already has an aircraft holding in position warns at every airport (3-9-4.h: only with the local assist/monitor position staffed).

  So does `CTO` issued while another aircraft holds in position on the runway without its own takeoff clearance (3-9-6 same-runway separation) or while a preceding arrival is not yet clear of the runway — rolling out, on a touch-and-go or stop-and-go, exiting along the centerline, or still airborne over it (3-9-6.b).

  In the `CTO` case a cleared aircraft that has not left its departure bar may refuse the clearance (below); one already lining up stops behind that traffic instead of taxiing through it, continuing once the runway is clear.

  A pilot cleared for takeoff refuses it for traffic that blocks the runway or is coming toward it and that the pilot notices (below), from full length and intersections alike. It says only "unable" and where the traffic is (the nearest, if several), with no readback of the clearance, and holds short without one; send `CTO` again once the traffic has gone.

  - "unable, traffic on final": an arrival within about 30 seconds of the threshold, where it would go around at once, that has yet to pass the departing aircraft (one landing to hold short beyond it counts until it is down).
  - "unable, opposite direction traffic": a departure or go-around in the air, coming from the other end.
  - "unable, traffic on the runway": everything else. That is an aircraft lined up and not yet rolling, or standing on the runway, ahead (unless it can line up ahead of it).

    It is also one taking off or landing that is rolling toward it, from the other end or from behind; one climbing out over it from behind; any aircraft taxiing along the runway, except one behind it moving away; one braking after a rejected takeoff; a stop-and-go ahead before its second roll; a landing rollout ahead that will hold short; and a helicopter low over the runway that comes toward it, or ahead of it hovers, lands or air-taxies along the runway.

  A leader rolling ahead, a landing rollout or touch-and-go ahead that is moving away, and an aircraft crossing the runway do not stop it.

  With a clearance given during the taxi it says so as it nears the bar, then stops there. This holds whether or not automatic rejected takeoffs are on, and `LUAW` is never refused.

  When you work Tower, its takeoff request opens again and it calls ready 120 seconds later (one refused while still taxiing makes the ordinary ready call at the bar). In an RPO room it repeats "tower, holding short runway 28R, ready for departure." at its departure bar every 120 seconds until `CTO`, `LUAW`, a new taxi, `HOLD`, `CROSS`, or somebody answering for Tower.

  The simulated tower clears it again in its turn, with the refused clearance's heading, circuit, exit and altitude unless that clearance was for another runway. After a refusal at a crossing bar the aircraft departs from the runway it was taxiing to.

  A touch-and-go or stop-and-go that has lifted off, and a low approach past the landing threshold, count as a departure ahead (3-9-6.a); one flying toward the departing aircraft reads "cannot begin takeoff roll while that traffic is inbound over the runway".

  Traffic you have frozen *on* the runway with `HOLDPOSITION` or `GIVEWAY` (for example mid-crossing) also counts as an occupied runway for both the landing-family and `CTO` advisories — a crossing still moving stays silent, since it will be clear by itself. A `GIVEWAY` given to an arrival still rolling out or exiting does not stop it there, so that arrival counts as landed traffic still on the runway (the "not yet clear" case above), not as frozen traffic.
- **Takeoff clearance with a runway still to cross**: a `CTO` given while the taxi route still has a runway to cross before the departure runway is taken as before, and in an RPO room draws an amber line such as `runway 28R still to cross — …(7110.65 3-9-10.d)`. A crossing already cleared counts until the aircraft is across.

  No warning for: a `CROSS` of that runway in the same line (`CROSS 28R, CTO 28L`), `LUAW`, an intersection departure at the runway it is held at, an aircraft lining up or lined up, a conditional `CTO` (`AT`, `LV`), and clearances from an AI controller or a scenario preset. Solo Training scores it in the [Session Report](SOLO_TRAINING.md#session-report) instead of warning.

  **What a pilot notices.** A pilot trusts the clearance and gives it up, at the bar or on the roll, only for traffic a pilot would see, so an aircraft far down the runway can go unnoticed and the mistake is yours to catch. These are the simulator's judgement, not a published rule; the distance is from the pilot to the other aircraft, and night changes nothing:

  | Other aircraft | Angled across the runway, or moving at 30 kt or more | In line with the runway: lined up, holding, rolling under 30 kt | Turning off, or stopped at an exit with its tail still in |
  |---|---|---|---|
  | Light | 3,000 ft | 2,000 ft | 1,500 ft |
  | Medium (small jets too) | 6,000 ft | 4,500 ft | 3,000 ft |
  | Heavy or super | 8,000 ft | 6,000 ft | 4,000 ft |

  "Light" is a small aircraft that is not a jet, helicopters included. An aircraft coming toward the pilot is noticed at any distance. None of this reaches past half the airport's reported METAR visibility. Traffic you named in a traffic advisory, or the pilot reported in sight, is noticed however far off and whatever the visibility, and so are arrivals on final and opposite-direction traffic in the air for a pilot at the bar.

  A pilot also goes without a word when the departure ahead is already airborne and flying away, or when an aircraft turning off will be clear in time. The simulated and AI Tower still count every aircraft on the runway.
- **Takeoff roll with the runway not clear**: a warning when a departure begins its roll with another aircraft still on the runway, or without the same runway separation, whether or not the pilot notices it and whether or not automatic rejected takeoffs are on. It comes once for each takeoff clearance, and not when the pilot declines, for a helicopter or for live traffic. It reads "{callsign} begins its takeoff roll on runway {runway} with {other} " followed by:
  - "still on it: same runway separation is not met (7110.65 3-9-6)": a departure or arrival still on the ground.
  - "not far enough ahead: same runway separation is not met (7110.65 3-9-6)": a departure ahead that is already airborne.
  - "landing on it: same runway separation is not met (7110.65 3-9-6)": an arrival still in the air.
  - "on the runway (7110.65 3-1-3)": anyone else, taxiing, crossing or standing there.

### Command Bar

The command bar at the bottom is where you type and send commands. See [Commands](#commands) for details.

![The command bar with DCT typed for a selected aircraft, its signature help and a list of route-fix suggestions open above it](docs/user-guide/img/command-bar.png)

### Keyboard Shortcuts

> **macOS:** Substitute **⌘ (Cmd)** for **Ctrl** in all shortcuts below.

Keys marked *(default)* are configurable under **Settings › Keys** (push-to-talk under **Settings › Speech**). A key another action already uses (or a fixed chord such as Ctrl+M measure, Ctrl+F find in Strips and vTDLS and, off macOS, in Notes, Ctrl+H replace in Notes off macOS, Ctrl+D the ground debug overlay, Ctrl+Shift+N the Notes window's stamp, or any chord of the Radar keys table below, shown as "Also used by Radar STARS MAPS" and the like) is shown as "Also used by …" on every row involved, and **OK** and **Apply** stay disabled until it is changed.

Window hotkeys need Ctrl or Alt (or F12 or above), so they never fire while you type; the capture hint reads "Add Ctrl or Alt, or use F12 or above"; **Esc** while capturing one cancels the capture.

#### Command Input

To the left of the command box, the **active-position selector** shows the [TCP](COMMANDS.md#glossary) you are currently operating as — the scenario's primary position by default. Open its dropdown to pick another online position and switch to it (the same as running `AS [TCP]`). The indicator follows whenever you change position with a standalone `AS [TCP]`; a one-shot `AS [TCP] [command]` runs that single command as the other position without changing it.

| Key | Action |
|-----|--------|
| Enter | Send command. If a suggestion is highlighted, expand it first (toggle in **Settings › Command input**) |
| Tab | Accept the highlighted suggestion (or first if none highlighted) |
| Up / Down | Navigate suggestions, or recall command history |
| Esc | Dismiss suggestions, else deselect aircraft and clear input |
| Alt+Up / Alt+Down | Cycle command variant (signature-help overload — e.g. the multiple forms of `PUSH`) |
| Numpad + | Select aircraft matching the typed callsign *(default)* |

**A callsign that matches several aircraft.** Pressing **Enter** on such a command sends nothing and lists the matches above the command box, the first highlighted. Each row shows a number (1 to 9), the callsign, the type and route, and where the aircraft is.

Press **1** to **9** (top row or number pad), use **Up / Down** and **Enter**, or click a row to put the full callsign in the line and send it at once. **Tab** puts it in without sending. **Esc** closes the list and keeps the line, and any other change to the line or cursor closes it too. A digit bound to push-to-talk keeps that job.

This also covers a callsign later in the line (`SWA5 FOLLOW 1225`), after a `;` or `,` too. When the callsign is inside a macro or follows one, the line you complete is the macro's expansion. The Radar's entry, the measuring tool and favorite buttons show only the message.

#### Global / Window

| Key | Action |
|-----|--------|
| ~ (tilde) | Focus the command input from anywhere in the app *(default)* |
| Ctrl+T | Assign self as RPO of the selected aircraft, from any YAAT window including pop-outs *(default)* |
| Ctrl+Shift+T | In the Radar, docked with focus in it or popped out (Cmd+Shift+T on macOS): toggle TDM |
| Ctrl+B | Drop a quick timeline bookmark, from any YAAT window *(default)* |
| Ctrl+Shift+L / G / R / E / C / M | Pop out or dock the aircraft list / ground view / Radar / terminal / controllers / METAR *(default)* |
| Ctrl+Shift+F | Show or hide the favorites bar *(default)* |
| Ctrl+Shift+N | Stamp the sim time and selected aircraft into the Notes window (only while it is focused; fixed) |
| Ctrl+, | Open Settings *(default)* |
| Right Ctrl | Push-to-talk for speech recognition *(default)* |

#### Radar

These keys reach the Radar only while keyboard focus is in it when it is docked (in a pop-out window they always do); Esc and Ctrl+T typed in the command box keep their own meaning.

| Key | Action |
|-----|--------|
| Esc | Cancel, in order: a latched bar spinner (its value put back), an open bar submenu or menu, a view move, the measuring tool, a heading vector being drawn, a route being drawn, the typed entry and its response, a measurement anchor, the armed Rings tool |
| Ctrl+M | Arm the [measuring tool](#measuring-distance-and-bearing) |
| Ctrl+Shift+T | Toggle TDM |
| Dialect key (Ctrl+backtick by default; the bare backtick while no other key is the bare backtick) | Type the STARS delta, which is a backtick, or on ERAM the clear-weather marker, at the entry. The bare backtick still focuses the command input at the defaults; Shift+backtick on ERAM still types the overcast marker. Rebind it in Settings › Keys |
| Enter | Run the typed entry; while a route is being drawn, send the route |
| Backspace | Edit the typed entry; while a route is being drawn, undo the last waypoint |
| Up / Down | Walk the Radar's own entry history |
| Ctrl+R | Recall the last entry (ERAM and Mixed profiles) |
| Ctrl+Del (Cmd+Delete on macOS) | Clear the response (ERAM and Mixed profiles; never STARS); the typed entry stays |
| PgUp / PgDn (ERAM; on Mixed unless a STARS-owned track is selected) | Step the vector one step longer or shorter along 0, 0.5, 1, 1.5, 2, 2.5, 3, 4, 8 minutes, stopping at the ends, as the VECTOR button does |
| Ctrl+Shift+B (Cmd+Shift+B on macOS; ERAM, and Mixed unless a STARS-owned track is selected) | Reset every BRITE group to its default, every ERAM GeoMap BCG to 12 and the ERAM BRIGHT values to CRC's defaults, the same as `.scope brite default` |
| Ctrl+Shift+O (Cmd+Shift+O on macOS; ERAM, and Mixed unless a STARS-owned track is selected) | Turn ERAM's range data blocks 45 degrees further round, D180, D225 and on to D315, then D45; the same as `.scope rdb` with the next offset |
| Ctrl+Shift+D (Cmd+Shift+D on macOS; ERAM, and Mixed unless a STARS-owned track is selected) | Step the declutter level 0, 1, 2, 3 and back to 0, on releasing D with Ctrl and Shift still held (the press types nothing); see Declutter below |
| Left / Right (ERAM and Mixed profiles) | Move the entry caret one character |
| Ctrl+PgUp / Ctrl+PgDn (Cmd+PageUp / Cmd+PageDown on macOS; ERAM and Mixed profiles) | Move the entry caret to the start or the end of the entry, or to the other end when it is there already |
| Ins (ERAM; on Mixed unless a STARS-owned track is selected) | Toggle the entry between overstrike (the default) and insert; with a STARS-owned track selected on Mixed it answers `NOT SUPPORTED` as PREF SET |
| F3 / F4 / F5 / F7 / F11 / End | Start an `INIT `, `TERM `, `HND `, `MF `, `CA ` or `MIN ` entry (the preview shows CRC's prompt `IC`, `TC`, `HD`, `F`, `CA` or `MIN`) on the STARS profile; on Mixed the same keys follow the selected track: a STARS-owned track, no track or an unowned one starts it, an ERAM-owned track passes the key on. With Shift, Ctrl or Alt these keys do nothing in the Radar on any profile (Shift+F3 is the CO key, below) |
| F2 (STARS) | Starts an `RP ` entry, CRC's track reposition, on the STARS profile. It completes three ways: type a FLID then click a track (it runs on the click), click a track then click empty map, or click two tracks. It needs take-control during playback, as VP and DA do. On Mixed it starts `RP ` only with a STARS-owned track selected; with an ERAM-owned track, none or an unowned one F2 stays ERAM's `QP `. An RP stays in the dialect it started in: its first clicked track's owner, else the selected track's when the RP key was pressed. A middle click on the map with a bare `RP ` sends nothing; with one track clicked it sends the map click once as the location |
| F6 (STARS) | Starts a `DA ` entry on the STARS profile. On Mixed it starts `DA ` only with a STARS-owned track selected; with an ERAM-owned track, none or an unowned one F6 stays ERAM's `QU `. Text typed after the DA prompt reads as STARS flight data on the STARS profile and on Mixed with no track owner, and Enter sends the text (upper-cased, single-spaced) to the server's flight data function; a track clicked after the text is the slew. Bare `DA` answers `FORMAT`. YAAT's own `DA` pilot command (Flight Data) needs its `$` there: `$DA` |
| F9 (STARS) | Starts a `VP ` entry on the STARS profile. On Mixed it starts `VP ` only with a STARS-owned track selected; with an ERAM-owned track, none or an unowned one F9 stays ERAM's `QB `. `VP V`, `VP R` or `VP T` then a click on a track (or Enter with an aircraft selected) sends that voice letter for the track; `VP <plan text>` sends the plan, and a track clicked afterwards is the slew, never part of the text. Bare `VP` answers `FORMAT`. On Mixed a `VP` entry with no track owner reads as STARS |
| F13 or Shift+F3 (STARS) | Starts a `CO ` entry, CRC's coordination function, on the STARS profile. On Mixed it starts `CO ` only with a STARS-owned track selected; with an ERAM-owned track, none or an unowned one the key starts nothing and passes on. Text typed after the RD prompt (or none) reads as STARS coordination on the STARS profile and with a STARS-owned track on Mixed (with an ERAM-owned track `CO` stays ERAM's conflict suppress), and Enter sends the text (upper-cased, single-spaced) to the server's coordination function; bare `CO` acknowledges the single pending message. A track clicked after the text is added as text (a FLID), never the slew. A refusal shows CRC's error; an acceptance shows nothing. Settings › Keys' clash check lists both keys as "Radar STARS CO" |
| F1-F9, Shift+F1, Shift+F8 | Start a `QF `, `QP `, `QT `, `QX `, `QZ `, `QU `, `QL `, `QQ ` or `QB ` entry (F1 to F9 in that order), `DM ` (Shift+F1) or `QR ` (Shift+F8) on the ERAM profile; on Mixed the same keys follow the selected track: an ERAM-owned track starts it, a STARS-owned track passes the key on (F2 then starts `RP `, F6 `DA ` and F9 `VP `, see F2, F6 and F9 on STARS), and with no track or an unowned one a key both dialects bind (F3, F4, F5, F7) passes on while the rest start the ERAM entry. Shift+F2 starts `QD ` on the ERAM profile, the altitude limit entry (see **ERAM altitude limits**). Shift+F7 starts `WR ` (see **ERAM weather, altimeter and beacon code lists**). Ctrl or Alt with any F-key passes on |
| F1 (hold, STARS) | While held with the Radar focused, replaces each STARS block's callsign with its four-digit beacon code (a track squawking 0000 keeps its callsign) and draws every associated track at Full, even one that would be Limited or Partial. On Mixed it holds only with a STARS-owned track selected; with an ERAM-owned track or none selected F1 starts the `QF ` entry. Shift+F1 and Ctrl+F1 on STARS pass on |
| Ctrl+F1 to Ctrl+F11, Ins (STARS profile; Cmd+F1 to Cmd+F11 on macOS, where a physical Ctrl+F-key passes on) | CRC's DCB keys. Ctrl+F1 recentres the Radar (`Radar centred`, or `The Radar has no home centre yet`). Ctrl+F2 opens the DCB MAPS page and starts a `MAPS ` entry (a map number then Enter toggles that map). Ctrl+F3 BRITE and Ctrl+F5 CHAR SIZE open their pages. Ctrl+F4 starts an `LLL ` entry (CRC's leader length; any Enter answers `NOT SUPPORTED`). Ctrl+F7 shows the Aux page, or Main while Aux shows. Ctrl+F8 hides or shows the DCB. Ctrl+F9 starts an `RR ` entry: `2`, `5`, `10` or `20` sets the range-ring spacing, anything else (`15` included) answers `FORMAT`. Ctrl+F10 starts a `RANGE ` entry. Ctrl+F11 starts a `WX ` entry: `A` turns the weather on, `C` off, a level `1`-`6` with an optional `E` or `I` answers `NOT SUPPORTED`, anything else `FORMAT`. Ins opens the DCB PREF page and starts a `PREF ` entry (clearing what was typed): a pref set's name loads it, a number answers `NOT SUPPORTED`, an unknown name or a facility with no sets `ILL PREFSET`, and nothing typed leaves the page open. Esc on the MAPS page also clears the entry. On the Mixed profile the page keys answer `NOT SUPPORTED` (Ctrl+F9 included), Ctrl+F2 still starts `MAPS ` and Ctrl+F8 hides or shows the classic bar |
| Ctrl+F6 (STARS and ERAM) | Starts a `.FP ` entry: a callsign, or nothing with an aircraft selected, then Enter opens that aircraft's flight plan editor. An unknown callsign answers `NO FLIGHT` on STARS and `FLID NOT STORED` on ERAM and Mixed; bare with nothing selected, or more than one word, answers `FORMAT` on STARS and `.FP FORMAT` where the ERAM side answers |
| Home (STARS and ERAM) | Starts a `.CONTACTME ` entry, CRC's contact-me; Enter answers `NOT SUPPORTED` on STARS and `NOT ADAPTED` where the ERAM side answers |
| F10 (hold, ERAM) | While held with the Radar focused, shows the aircraft type on line 4 of each FDB even with the 4TH LINE TYPE field off. On Mixed it holds with an ERAM-owned track or no track selected. Each readout ends when its own key is released, and both end when the Radar loses focus, the window is deactivated or the profile changes; releasing the key restores the display |
| Click | Select an aircraft; place a route waypoint while drawing |
| Ctrl+Click | Open the flight-plan editor for an aircraft |
| Shift+Click | Hide or show an aircraft's datablock |
| Alt+Drag | Measure between two points or aircraft |
| Scroll | Zoom in / out (and step a toolbar spinner under the pointer); the Radar stops zooming out at 256 NM (1300 NM on the ERAM profile) |

Route drawing and the heading vector start from the aircraft right-click menu or a EuroScope tag field.

#### Ground view

| Key | Action |
|-----|--------|
| Esc | Cancel route drawing; then cancel an armed [behind taxi](#behind-then-taxi) |
| Backspace | Undo the last waypoint |
| Click | Place a taxi-route waypoint (while drawing) |
| Ctrl+D | Toggle the debug-info overlay |

#### Aircraft list

| Key | Action |
|-----|--------|
| Ctrl+Plus | Increase grid font size |
| Ctrl+Minus | Decrease grid font size |
| Ctrl+0 | Reset grid font size |
| Esc | Clear the search box and refocus the grid |
| Double-click | Open the flight-plan editor for a row |

#### vTDLS

| Key | Action |
|-----|--------|
| F4 | Dump the selected item |
| F10 | Close the flight-plan editor |
| F12 | Send the clearance |
| Up / Down | Move the highlight within the active list, wrapping (no editor open) |
| Enter | Open the highlighted row (no editor open) |
| Tab | Next list: DCL, CPDLC, PDC (no editor open); next field with an editor open |
| Shift+Tab / backtick | Previous list, or previous field with an editor open |
| Ctrl+Alt+Right / Ctrl+Alt+Left | Next / previous TDLS facility, wrapping |
| Ctrl+F | Open the find bar |
| F3 / Shift+F3 | Next / previous match (also Enter / Shift+Enter in the find box) |
| Esc | Close the find bar; with it closed, open the Facility Menu, or close it when open |

The list keys apply once the vTDLS view has focus: click it or Tab into it, as the view does not take focus when it opens. See [vTDLS ▸ Keyboard](#keyboard).

**Flight Strips** have an extensive set of bay/strip keyboard shortcuts — see [Flight Strips ▸ Keyboard shortcuts](#keyboard-shortcuts-1).

---

## Views

### Aircraft Right-Click Menu

Right-click an aircraft on the [Radar](#radar-1), the [Ground view](#ground-view-1) or the [Aircraft list](#aircraft-list-1) and the same menu opens on all three. It leads with a short list of **quick commands** for what the aircraft is doing right now, and keeps every other command one level down under **All commands**. On the Radar the menu, and a tag field's menu or flyout, close by themselves when their aircraft is deleted or the traffic is cleared. From the top:

- The title (callsign and type), then the dimmed state line, a live-traffic shadow's last-update row, the route summary and hold status rows when they apply.

  The **last-update row** reads `Last update 10 s ago (STARS)`, the source being STARS, ERAM or ASDE-X (`Last update 10 s ago` when the source is unknown) and ` · coasting` added while the track coasts. It shows the age when the menu opened and does not tick while the menu stays open; a simulated or assumed aircraft has no such row.

  The **state line** says what the aircraft is doing right now. Airborne it reads phase, altitude (to the nearest 100 ft), speed and runway, the airport being the departure airport while taking off or departing and the destination otherwise: `Approach · 3,000 ft · 180 kt · KOAK rwy 30`.

  On the ground it reads phase, taxiway (else parking spot) and airport, `Taxiing · C · KOAK`, and on a landing roll phase, runway and ground speed, `Landing · runway 28R · 62 kt`. A part with no value is left out, and an aircraft with nothing to show has no state line.
- The **icon strip**: one icon per quick command that has an icon, with no limit, six to a row and grouped by category. Each group sits under a small upper-case label (RUNWAY, TAXI, VECTORS, APPROACH, PATTERN, PILOT REPORTS, TRACK AND COORDINATION, LIVE TRAFFIC, SIM; a label too long for its group ends in "…"), the groups in the order the list first names them.

  Neighbouring groups share a row when they fit, a thin vertical rule between them; a group of more than six wraps to further unlabelled rows. **Release (HFR)** (an open padlock) and **Check release window** (a clock) are in Track and coordination when they apply. A live-traffic shadow's Assume, Assume and track, Assume selected and Unassume are a LIVE TRAFFIC group, and Warp and Delete a SIM group.

  The icon under the pointer is named in place of the state line while you point at it: its name, the text it sends (`Hold position — HOLD`) and "›" when it opens choices. A name too long for the line scrolls slowly and back, and an aircraft with no state line has a blank line there for it.

  A click sends it, or opens its prompt; an icon with a small notch in its corner opens its choices (Cleared for takeoff's options) in a flyout beside the menu, and the icon stays lit while it is open. The flyout stays open when the pointer moves off the menu; click the icon again, click another icon or press **Escape** (which leaves the menu open) to close it. Choosing a command closes the menu.
- The remaining quick commands as text, below the strip (those with no icon).

  With **Show quick command icons** off (Settings › Quick commands, on by default) there is no strip: the quick commands are text rows with their commands at the right, under a bold label for each group (Live traffic, Runway, Taxi, Vectors, Approach, Pattern, Pilot reports, Track and coordination, Sim; Release (HFR) and Check release window are in Track and coordination), then your custom commands after a separator.

  The Radar's map-point menu lists its Fly heading, Direct to, Append direct to, Hold at {point}…, Left 360s and Right 360s as text rows too, with Warp here after a separator (with the **FIX** overlay on, a right click within 12 px of a drawn fix takes the fix itself in that whole menu, its header, commands, Warp here, Copy FRD, markers, measuring and MVA); the ground's point menu simply drops its icons, its commands already being listed as text.

  Each command row, here and under All commands, shows at its right the command you would type for it, in your own command scheme's first alias for that command (`HOLD`, `CTO`, `CAPP`), so it follows any aliases you have changed: a row that can send two commands shows both (`A / B`) and one that can send three or more shows the first followed by `…`.

  Warp here shows `WARPG` at a taxi node and `WARP` at a map point. Rows that send no command of their own (Command…, Note…, Flag…, Edit flight plan…, Favorite commands) show none.
- **Command…** (a focused free-text command popup), **Note…** and [**Flag…**](#bookmarks), then **All commands** and **Favorite commands**, then Delete and the RPO items.

  **Cleared approach** and **Expect approach** (the strip icon, and All commands › Approach) open one flyout with a tab for every runway of the destination, labelled with its number of approaches (`28R 3`): the room's arrival runways first, in the room's order, then the rest, and a **Circling** tab last.

  The flyout opens with a default row pinned above the tabs, `Cleared ILS 30 · default` (the expected approach, else the assigned runway's ILS, else its first published approach), focused so Enter sends it (`CAPP I30`).

  Each tab starts with a **Visual RWY n** row (Cleared approach has none for a VFR aircraft), greyed `· field not in sight` until the field is reported, then the runway's approaches by kind; a row on a runway too short for the aircraft's type is dimmed `· short` and stays clickable.

  At an untowered airport a **Visual approach to {airport}** row sends `CVA {airport}`. Cleared approach's title line has a **Force** toggle (not in solo training) that turns every row into its forced form (`CVAF`, `CAPPF`). The **Approach** box takes an approach id: Enter sends the top match, or what you typed when nothing matches.

  An IFR aircraft airborne below FL180 also has a **Cancel IFR…** row, which asks for confirmation inline and sends `CIFR`. Reopening the flyout resets Force, the box and the tab.

  The other approach commands (**Join approach**, **Cleared straight-in**, **Join straight-in**, **Cleared approach (force)**, **Join approach (force)** and **Join final approach course**, under All commands › Approach, or as strip buttons in a custom quick list) open the same kind of flyout, titled with the command's name.

  Its default row names the likely approach (`Join ILS 30`, `Cleared straight-in ILS 30`, `Join final course ILS 30`): the expected approach, else the assigned runway's ILS, else its first published approach. Below it are one tab per runway with an instrument approach, then **Circling**, and the **Approach** box, which sends the command with the id you type.

  These flyouts have no visual rows, no airport row, no Force toggle and no Cancel IFR. The two (force) commands send the forced forms (`CAPPF`, `JAPPF`) on every row, and their title and rows carry an amber "!" force mark. A destination with no published approaches shows the Approach box alone. Every approach flyout, **Expect approach** included, has a title line naming its command.

  **Maintain altitude** (the strip button of an IFR aircraft, and All commands › Vectors › Altitude › Maintain altitude) opens a flyout beside the menu, titled `Maintain altitude` with `now 7,500 · assigned 10,000` at the right. The **Altitude** box ("e.g. 230 or 23000") holds focus; below it a list, at most 300 px tall, runs from the aircraft type's ceiling down, opening centred on the assigned altitude, else the current one.

  Each row shows a mark, the altitude, a note and the command it sends. ↑ sends a climb (`CM 25000`) and ↓ a descent (`DM 25000`); ● marks the current altitude (`now`) and ◆ the assigned one (`assigned`), and clicking ● sends the verb toward the assignment. Where the minimum vectoring altitude is charted, an "MVA 5,000 here (sector SCK_M)" line sits in the list and the rows below it are greyed "below MVA", but they can still be picked.

  Type an altitude the way commands take one (`35`, `350`, `23000`, `FL350`): the nearest row is outlined and the box shows the command Enter would send, or `CM ···` faded while the text is not an altitude. Down from the box goes to the ● row; Up and Down walk the rows (the MVA line is skipped), Up from the top row returns to the box, Enter sends and Escape goes back to the strip button. Once a second the marks, the verbs, the MVA line and "now" follow the aircraft; the rows never move.

  **Altitude…** (the strip button of a VFR aircraft, `CM`) opens a flyout titled `Altitude` with `now 4,200 · 095°` (the altitude and the magnetic ground track) at the right. The **Altitude** box takes a typed altitude and Enter sends it in the current mode; one outside the field's floor to 17,500 ft is refused with "{floor} to 17,500 only". Below it a toggle picks the mode, **Maintain**, **At or above A** or **At or below B**, and a hint line gives the cruising rule for the track (`VFR cruising, 095° odd + 500, above 3,600 (3,000 AGL)`).

  The header shows the value and the command you would send, `—` and `···` until you point at an offered value. Pick a thousand in the **Thousands** column (from 17 down to the destination field's thousand, the current one marked "now"), then a hundred in the **Hundreds** column (000 to 900). Maintain sends `CM 5500` to climb or `DM 5500` to descend, At or above `CM A5500`, At or below `CM B5500`. A thousand is outlined when its +500 is a VFR cruising altitude for the track (odd thousands + 500 for 0-179°, even for 180-359°, 14 CFR 91.159) and more than 3,000 ft above the nearest airport. Values stop at 17,500.

  **Temporary altitude…** and **Cruise…**, under All commands › Track and coordination › Data block, each open a one-box flyout titled `Temporary altitude` or `Cruise` with `now 7,500` at the right. The box previews the command as you type (`TEMPALT 120`, `CRUISE 240`) and shows `Not a valid altitude` in red when the text cannot be read. Enter sends; Enter on an empty box closes the menu.

  **Assign speed** (the strip button, and All commands › Vectors › Speed › Assign speed and Speed…) opens a flyout beside the menu, titled `Assign speed` with `now 250 kt` at the right, followed by ` · M.75` where the Mach chips show.

  The **Speed (knots)** box ("e.g. 250") holds focus; its readout shows `SPD ···` faded while the box is empty, the command Enter would send (`SPD 250`) once it holds a speed, and `Not a valid speed` in red when the text cannot be read. Below it are **Resume normal speed** (`RNS`) and **Final approach speed** (`RFAS`, with the type's approach speed, `144 kt`).

  A **Knots** grid follows, eight chips to a row (`SPD 250`), and at or above FL240 a **Mach** grid (`M.78` sends `MACH .78`). The chip of the present speed, and of the present Mach, is filled; the assigned speed's chip is outlined, and so is the chip the box names. Hover a chip to see its command in the readout and its tooltip.

  Down from the box goes to Resume normal speed, then Final approach speed, then the grids; the arrow keys move within a grid, Enter sends, Enter on an empty box closes the menu, and Escape goes back to the strip button. Once a second the title, the marks and the final approach speed follow the aircraft.
- The view's own items (the Radar's **Display** and **Draw route**, the ground's **Display**; the Aircraft list has none) come last under All commands, after a separator. The Radar's map-point menu keeps its own canvas items at the top level. **Track**, **Data block** and **Squawk** are under All commands › Track and coordination.

  **Track** lists only what the track's own state calls for, the same items on every view: an untracked aircraft gets **Initiate track**; an aircraft being tracked gets **Initiate handoff…**, **Point out…** and **Drop track**; a handoff in progress gets **Accept handoff** and **Cancel handoff**; and a pointout awaiting an answer gets **Acknowledge pointout**. States that overlap show both groups, separated.

  **Initiate handoff…** and **Point out…** each open a flyout titled "Initiate handoff" or "Point out", with `{callsign} · owned by {code}` on the right. The box ("Hand off to" / "Point out to", placeholder "TCP, sector, callsign or frequency") has focus and shows the command Enter would send, `HO ···` or `PO ···` while it is empty.

  Below it the staffed positions are listed as code, name and frequency, with the command each sends: your own position on top (unless it owns the track; a tower student with no STARS TCP shows by its position code, such as "MER_TWR · Castle Tower · 118.175 — HO MER_TWR"), then the positions grouped by facility, yours first, then "Towers", the Center and the rest (such as "Northern California TRACON · NCT" and "Oakland ARTCC · ZOA").

  Typing filters the rows by the start of the code, the name or a word of it, the callsign or the frequency, and outlines the first match; Enter sends it, and a click sends any row. The list is read when the flyout opens and does not move while it is open.

  The track's owner stays in the list, greyed and marked "owns the track", and cannot be picked. **Point out…** lists only positions with a STARS TCP. A code that matches no staffed position shows "Not a staffed position: sent as typed", and Enter sends what you typed for the sim to answer. Point out has a pointing-hand icon, so you can add it to the quick-command strip in **Settings › Input › Quick commands**.
- **All commands**: every command for the aircraft, grouped by task. A live-traffic aircraft you can assume starts with its assume items.

  Then come **Runway** (the tower's clearances), **Taxi** (the ground items, then Draw taxi route…), **Vectors** (labelled blocks Heading…, Altitude…, Speed… and Route, which holds Direct to, Append direct to, Proceed on course, Cross fix, Depart fix, Join airway, Join radial and Climb via SID), **Approach** (the approach commands, Join STAR, Descend via STAR, PTAC and the holds), **Pattern** (also Make left / right closed traffic and Follow traffic…), **Pilot reports** (Report field / traffic in sight, Report when…, Ask pilot to say…) and **Track and coordination** (labelled blocks Track, Data block, Squawk and Coordination, then Edit flight plan).

  Last come **Warp…** (airborne aircraft only) and **Release to live feed**. A group with nothing to offer is left out; while the aircraft is on the ground or rolling on the runway, Vectors, Approach and Pattern are left out and Pilot reports keeps only Ask pilot to say….
- **Delete** and the RPO assignment items.

**Quick commands by situation.** YAAT sorts each aircraft into a situation and shows that situation's quick commands, most used first:

| Situation | Quick commands |
|---|---|
| At parking | Air taxi (helicopter), Push back, Preset taxi route, Draw taxi route…, Push back to…, Check release window |
| Pushing back | Hold position, Push route… |
| Holding on the ground | Air taxi (helicopter), Resume taxi, Draw taxi route…, Follow…, Give way to…, Cross {runway} |
| Taxiing | Hold position, Resume taxi, Hold short of…, Cross {runway}, Follow…, Give way to…, Ignore ground conflicts (15 s), Cleared for takeoff, Cancel takeoff clearance, Land (helicopter) |
| Holding short | Cleared for takeoff, Line up and wait (at the departure runway); Cross {runway}, Air taxi (helicopter), Resume taxi (at any other); Hold short of… (when the route has a stop) |
| Lined up | Cleared for takeoff, Cancel takeoff clearance, Draw taxi route… |
| Departing | Fly heading, Draw heading…, Maintain altitude (IFR), Altitude… (VFR), Climb via SID (IFR), Direct to…, Assign speed, Land (helicopter) |
| IFR enroute | Fly heading, Draw heading…, Maintain altitude (IFR), Altitude… (VFR), Direct to…, Assign speed, Hold at fix…, Cleared {approach} (IFR), Cross fix, Land (helicopter) |
| IFR arrival | Descend via STAR (IFR), Maintain altitude (IFR), Altitude… (VFR), Assign speed, Fly heading, Draw heading…, Direct to…, Expect approach, Cleared {approach} (IFR), Hold at fix…, Land (helicopter) |
| VFR flight following | Report traffic in sight…, Fly heading, Draw heading…, Draw route…, Maintain altitude (IFR), Altitude… (VFR), Direct to…, Expect approach, Land (helicopter) |
| Approach | Cleared {approach} (IFR), Cleared approach, Maintain altitude (IFR), Altitude… (VFR), Assign speed, Report field in sight…, Cleared visual (IFR), Cleared to land, Land (helicopter) |
| Holding | Cleared {approach} (IFR), Cleared approach (IFR), Report field in sight… (IFR), Cleared visual (IFR), Direct to…, Maintain altitude (IFR), Altitude… (VFR); for VFR, Enter left / right downwind, Enter left / right base, Make straight-in; Land (helicopter) |
| Pattern | Cleared to land, Cleared for the option, Touch and go, Stop and go, Low approach, Follow traffic…, Extend pattern leg, Make short approach, Make left / right 360, Turn base, Go around, Draw heading… (VFR), Draw route… (VFR), Altitude… (VFR), Land (helicopter) |
| Final | Cleared to land, Cleared for the option, Touch and go, Stop and go, Low approach (these four VFR only), Go around, Cancel landing clearance, Reduce to final approach speed, Exit left, Exit right, Draw heading… (VFR), Draw route… (VFR), Altitude… (VFR), Land (helicopter) |
| Rollout / exit | Exit left, Exit right, Air taxi (helicopter, once settled), Cross {runway}, Draw taxi route…, Give way to… (once a TAXI stored a route) |
| Go-around or missed approach | Fly heading, Draw heading…, Maintain altitude (IFR), Altitude… (VFR), Cleared {approach} (IFR), Cleared approach (IFR), Report field in sight… (IFR), Cleared visual (IFR); for VFR, Enter left / right downwind; Land (helicopter) |
| Live traffic | Assume control, Assume and track |
| VFR arrival | Enter left / right downwind, Enter left / right base, Make straight-in, Report when…, Cleared to land, Follow traffic…, Draw heading…, Draw route…, Altitude… (VFR), Land (helicopter) |
| VFR departure | Fly heading, Draw heading…, Draw route…, Proceed on course, Maintain altitude (IFR), Altitude… (VFR), Report when…, Make left / right closed traffic, Land (helicopter) |

**Squawk shortcuts.** Two squawk commands lead a list when they apply, and are not repeated in the table. **Squawk normal** (`SQNORM`, a transponder box with a check mark) leads the ground lists (At parking through Lined up, and Rollout / exit) while the aircraft sits on the ground with its transponder in standby or off.

**Squawk assigned code** (`SQ`, a box with a return arrow) leads every list except Live traffic whenever the datablock flags a [squawk mismatch](#squawk-beacon-code-mismatch). The same two commands are in the Squawk submenu (Squawk assigned code follows Squawk…) and under All commands, and can be added to any situation in Settings › Quick commands.

**Ident.** **Ident** (`IDENT`) follows Squawk assigned code in every list for an airborne aircraft (Departing through Go-around, VFR arrival and VFR departure), and is not repeated in the table. It shows only while no STARS or ERAM position tracks the aircraft, and hides once one does; All commands keeps it always. It has no icon, so it is a text row. A customised airborne list gained it once when you upgraded, after its squawk rows (last when it had none); you can remove or move it like any other command.

**Handoff and pointout shortcuts.** Three more commands follow Squawk assigned code (and Ident, where the list has it) in every list except Live traffic, and show only while the handoff or pointout is pending. **Accept handoff** (`ACCEPT`, a bracket with a check mark) shows for every handoff in progress, whichever positions it is between; the other two go by direction relative to the position you act as (your own, or the one an `AS` selected). **Cancel handoff** (`CANCEL`, a bracket with a return arrow) for a handoff from your position; **Acknowledge pointout** (`OK`, a pointing hand with a check mark) for a pointout to your position. A handoff between two other positions shows no Cancel handoff, and a pointout between two other positions shows no Acknowledge pointout. All commands › Track still lists them whichever way the handoff goes.

If you had customised a situation's quick commands, these three were added to it once when you upgraded, after Squawk assigned code. You can remove or move them in Settings › Quick commands like any other command, and a removed one stays removed.

**Altitude…** (`CM`, the Maintain glyph) is the VFR aircraft's altitude command: it replaces Maintain altitude, which now shows for IFR aircraft only, in every list above, and Pattern, Final and VFR arrival gain it just before Land. With **VFR commands for IFR aircraft** set to All an IFR aircraft sees both. All commands › Vectors › Altitude still holds only Maintain altitude. A customised list gained the row once when you upgraded: after its Maintain altitude (which became IFR only), or before Land in Pattern, Final and VFR arrival. It is removable like any other, and a removed one stays removed.

**Helicopters.** The entries marked (helicopter) appear only for a helicopter, never for a fixed-wing aircraft.

**Air taxi** is offered on the ground (at parking, holding on the ground, holding short, rollout / exit, where it waits until the helicopter is settled: after the landing rollout decelerates, at or below 30 kt in a rejected takeoff, and always while clearing or exiting the runway) and **Land** to a helicopter in the air, last in each list; a helicopter's quick list leaves out Push back and Push back to… (All commands keeps them).

Both open one flyout of destinations with the tabs **Pads · parking**, **Spots** and, for Air taxi, **Runways**, nearest first, refreshed every second. Type in the box (**Air taxi to** / **Land at {airport}**) to filter every tab by name, exact names first, then nearest; Enter sends the top match and sends nothing on an empty or unmatched box. Pads and parking send `@NAME`, spots `$NAME`.

Pads · parking shows the helipads, the nearest eight parking positions and a line counting the rest (the filter reaches them). A runway row sends the bare runway (`ATXI 28R`, the full-length holding position on the helicopter's own side of the runway) and offers its other holding positions as chips (`ATXI 28R@E`); a row for the position the helicopter already holds at only sends through its chips.

Land's flyout lists the airport the helicopter is bound for (the one the ground view shows when the client has no layout for it) and sends `APT {airport}, LAND …` when that is not its filed destination; its **Keep after landing** box appends `NODEL` to what it sends.

An aircraft YAAT cannot place in a situation shows no quick commands; use All commands. IFR-only and VFR-only commands follow the aircraft's flight rules, and the **VFR commands for IFR aircraft** setting lets the VFR ones through for IFR aircraft as it does in All commands.

**Why a quick command is missing.** A quick command shows only when the aircraft can take it right now; it is always still under All commands.

- **A VFR arrival keeps its arrival list while turned away.** Once it is a VFR arrival (inside 20 NM and heading for the field), a flight that is not a local one keeps the VFR arrival list out to about 22.5 NM whatever its heading, so vectoring it away from the field to set up a pattern entry does not change its menu. One with a pattern entry queued (`ERB`, `ELD`, …) keeps it at any distance and heading, except a local flight just after liftoff.

- **Squawk normal** shows only on the ground with the transponder in standby or off. **Squawk assigned code** shows only while the aircraft is squawking Mode C a code other than its assigned one, which is not an emergency code (`7400`, `7500`, `7600`, `7700`, `7777`), has an assigned code (a VFR aircraft on 1200 with none is never offered it, in the Squawk submenu either), and has not been told `SQVFR`.
- **Cross {runway}** names the runway to cross ("Cross runway 28R"): the one the aircraft holds short of, or the next runway on its taxi route. It shows only when a runway is the next hold-short on the route, and never while the aircraft is still crossing another runway or a runway it is already cleared to cross still lies ahead: one crossing at a time.

  For a following aircraft (`FOLLOWG`) the runway must lie on the route it drives, its own follow route or the leader's path ahead. From a hold it crosses along that route; while it moves the runway is pre-cleared, so it does not stop at that runway's bars. A runway off its route is refused whole ("unable, runway 28L is not on our route, request taxi instructions") and the aircraft stays held and following.

  Hold position on a following aircraft ends the follow: it brakes to rest and holds in position, and Resume taxi does not restart it (the pilot answers "unable, request taxi instructions", and the menus offer no Resume taxi; issue Follow… or a new taxi).

  Held inside the holding-position markings of a runway it was cleared across, it holds on the crossing, and Resume taxi finishes the crossing: the aircraft stops with its tail 10 ft past the far hold line, then holds in position.

  Its nose never passes the next runway's hold line, so a type too long for the space between two close runways stops with its nose short of that line and its tail still on the first runway, and the pilot says it is holding short of the next runway and not clear of the first ("Holding position, not clear of runway 1L" when its nose is past the line). The report goes to whoever the pilot is tuned to (spoken on your frequency, otherwise a terminal warning only; see Pilots tuned to another position), and the aircraft counts as on the first runway until its tail is clear.

  A block chained behind a following aircraft's Cross (`CROSS 1L 1R; HOLD`) fires once it is done with every runway named, in any order.

  On the landing rollout it waits until the aircraft is clearly slowing, as Exit left / right do; after a rejected takeoff it waits until the aircraft has slowed to taxi speed.
- **Exit left / Exit right** open a list of the named exits the aircraft can still make on that side, each with a glyph showing how sharply it turns off, its distance and the command it sends (`ER W3`), the exit the aircraft means to take marked "planned", and the pilot's-choice row (bare `EL` / `ER`); hover a row for the full command and its turn-off angle.

  On the landing roll the distances are from the aircraft; on final the list is a forecast of where the aircraft will touch down, with distances "from thr" (the threshold), and appears between 5 and 1 nm from the threshold.

  On final the flyout also has an "Exit at" box: type a taxiway and Enter sends the best match, ranked exact name first, then the forecast exits, then the rest of the runway's exits on that side nearest the threshold first. With no exit forecast on a side it reads "none forecast" above the box, which lists the runway's exits on that side; the entry is absent when the runway has none there.

  The box leaves out an exit whose hold line is too close to the runway for the aircraft to be clear of it there (ATL 26R A4). A typed `EXIT A4` still takes it.

  The box suggests nothing for an aircraft not landing at the airport of the ground view. A row the aircraft can no longer make stays greyed while the flyout is open, reading "can't make" (or "passed" once the aircraft has rolled past it); clicking it sends nothing.

  A side with no exit it can make is not offered. An aircraft on a short pattern final is usually already inside 1 nm, so it rarely shows the list until the landing roll.
- **Cleared for takeoff** shows while taxiing only near the departure runway, and at a hold-short only at the departure runway (there **Line up and wait** too, but not Resume taxi); neither shows while the aircraft is held for release.
- **Resume taxi** on a moving aircraft shows only while the next hold-short on its route is a taxiway or spot bar (a runway bar takes **Cross**, and the pilot refuses `RES` there; at the departure runway the refusal says to issue CTO or LUAW). It does not show for an aircraft following another, whose route carries no hold-short. At a hold-short bar itself it still releases the aircraft as before.
- **Cleared for takeoff** opens a flyout (the strip icon's, and All commands › Runway › Cleared for takeoff). A VFR departure's flyout starts with an **Initial altitude** box (filled from a filed `VFR/045`, else "default climb"); every row below that takes an altitude appends it when the box is not blank.

  The rows: Cleared for takeoff, Make left / right closed traffic, Straight out, Left / right crosswind departure, Left / right downwind departure, Left / right turnout (45°), Fly heading, On course (off with no destination, or a destination equal to the departure airport), Turn left / right direct, then a separator and a **Custom** box (the fixed `CTO` is drawn inside it; blank sends `CTO`, `28R` sends `CTO 28R`, and spaces are allowed, as in `RH 3000`).

  An IFR departure's flyout is Cleared for takeoff, Fly heading, Fly runway heading and the Custom box; where the sim would accept `CTO ODP` it also offers the runway's obstacle departure procedure after Fly runway heading (right after Cleared for takeoff when the aircraft filed no SID and the airport publishes none for the runway): **ODP: {SID} departure** for a procedure that refers to a published departure, **ODP: heading 110–315** for one that climbs on an assigned heading (type a heading in the box; it hints every accepted range and turns red with "A heading {ranges}" when outside them), and **Obstacle departure** for any other, which a direct route (no airway after the procedure's last fix) is offered too. Where the sim would accept `CTO VCOA` the runway's visual climb over the airport follows as **VCOA: climb over {airport} to {feet}** (`CTO VCOA{rwy}`); the row ignores the weather, which the sim reads only when the clearance is sent (a ceiling or visibility below the procedure's VCOA minimums refuses it then, as does the METAR's wind when the type can stay within the VCOA's distance only in still air); a type that cannot stay within that distance of the airport at its minimum departure speed even in still air gets no VCOA row. A VFR or SVFR aircraft, or a runway whose obstacle departure the sim would refuse (including one whose published speed limit is below the aircraft type's minimum departure speed, or one the aircraft type cannot climb to a published crossing in time: `Unable to cross {fix} at or above {alt} on the runway {r} obstacle departure at {airport}`, or to a published climb gradient: `Unable {N} feet per mile to {alt} on the runway {r} obstacle departure at {airport}`; a jet that would have to climb in a hold the procedure bars to jets), gets no such row. With "VFR commands for IFR aircraft" set to All, the VFR rows follow the altitude box under the IFR rows.

  An obstacle departure row flies the FAA's textual procedure for the runway, as the ARTCC's data codes it: the pilot reads back "obstacle departure procedure" and flies its legs, then turns on course along the filed route. A procedure that says to climb in a holding pattern is flown as a climb in the hold at its fix, leaving on the first crossing of the fix at or above the published altitude. Where the procedure climbs to the MEA or MCA of the route and the route leaves that fix by no airway, the aircraft climbs to the altitude you gave, else to the MVA at the fix rounded up to the next 1,000 ft, and in that case you get an amber warning (`no MEA/MCA known for the route from {fix}; climbing to {alt}, the MVA {mva} rounded up; CM to change the climb`); `CM` sets another climb. A VCOA's legs do the same. A procedure that climbs to the MEA of the route at its last fix is accepted when an MEA is known there (the airway minimum for the filed route, else the altitude you gave, else the MVA rounded up); it is a floor the assigned or filed altitude must not be below, not a leg altitude, and gives no warning. A crossing "at or above the MEA/MCA" is the airway MEA toward the next filed fix, else the altitude you gave, else the MVA; an altitude you gave also raises a climb in a hold at that fix to it. An aircraft that reaches a crossing fix below the crossing altitude with no hold published there climbs in a right-turn hold at the fix and continues once it crosses at or above the crossing: the pilot says "unable to cross GLL at or above 7,000, entering the hold at GLL to climb, leaving 6,600 for 7,000." on entering and "leaving GLL at 7,000, proceeding on course." (or "proceeding to {next fix}") on leaving. A heading or direct during the hold ends the procedure with no leaving call. Where the procedure gives altitudes by radial sector at the hold's fix (SBD, AJO, REI, CEC), the hold climbs to the altitude of the sector holding the bearing from the fix to the next fix of the filed route, else to the destination; a course in a climb-on-course sector flies no hold. An "if unable to cross {fix} at {alt}, climb in the hold" procedure holds only an aircraft arriving below {alt}. A procedure whose sector altitudes have no hold at the fix (BFL) is still refused.

  The procedure's published speed limits are flown too: from liftoff the aircraft holds the limit as a speed ceiling until it is established on the leg, reaches the limit's altitude or the end of the leg, then speeds back up, slowing early for a later leg's lower limit. A speed above the limit in force (`SPD`, or a `CFIX` speed where the limit applies at the fix) is refused `Unable, departure procedure speed limit {limit} knots`; a speed at or below it is flown and stays. `SPDN` and `SPEEDF` override the limit, and a heading or direct off the procedure ends it.

  The VCOA row has the pilot climb in circles over the airport, within the distance the published VCOA visibility allows (the readback says "remain within 3 miles of the airport during the climb"), until at the published altitude, then cross the airport and go on course. The orbit banks no more than 30°, so it flies wider rather than steeper, and a jet that would not fit at its normal climb speed is held from liftoff to the slower speed that does (an E75L at 12N 21 flies 156 knots in still air) until it reaches the published altitude (then a `SPD` up to the type's speed is accepted); before that a `SPD` above that speed is refused "Unable, departure procedure speed limit {N} knots" (`SPDN` overrides). Steady wind (no gusts) that carries the aircraft outside the distance is logged, with no call from the pilot. A heading, a direct or On course sent during a climb in a hold or the VCOA climb cancels the procedure and the aircraft turns from where it is.

  The flyout rows give no turn direction. Where the procedure leaves the first turn open, add `TL` or `TR` right after the procedure in the Custom box (`CTO ODP32 TL`, `CTO VCOA13 TR`) and the pilot reads back "turn left, runway 32, cleared for takeoff". A turn the procedure publishes is flown as published, so a `TL`/`TR` against it, or against a direction it bars, is refused with the reason ("Unable right turn, right turns not authorized on the runway 32 departure at KMRY").

  A row the sim would refuse is not shown. Typing the command in the Custom box instead gets the refusal, with its reason, as a message to you, as does a VCOA row sent into weather below its minimums.

  ![The Cleared for takeoff flyout for a B738 lined up on KFAT 29L, offering Obstacle departure (CTO ODP29L) and VCOA: climb over Fresno Yosemite Intl to 6000 (CTO VCOA29L) under Fly runway heading](docs/user-guide/img/whats-new-odp-vcoa-flyout.png)

  Each row shows the command it sends, updating as you type; a row whose heading or fix box is empty or unreadable shows "···", fades and sends nothing, and Enter in a heading or fix box sends that row (fix boxes suggest fixes as the command bar does). Glyphs are pattern purple, turned to the departure runway.
- **Cancel takeoff clearance** shows only once the aircraft is cleared for takeoff (taxiing with the clearance included) and only until it reaches V1. Sent to a taxiing aircraft already too close to stop short of the runway hold line, it answers "unable to hold short … stopping", brakes as hard as it can and rests just past the line, and you get an amber warning with how far past it stopped.
- **Cleared approach** hides once the aircraft is cleared for an approach; after a go-around or missed approach it comes back once you assign an altitude.
- **Cleared {approach}** (named for the approach, for example **Cleared ILS 28R**; **Cleared expected approach** in Settings › Quick commands) clears an IFR aircraft for the approach it expects in one click, sending `CAPP`.

  It shows once the aircraft has been given **Expect approach**, or when it is established on that approach's final course without one, and only while the aircraft is airborne and expects an instrument approach (a visual expectation has Cleared visual) that names a single procedure.

  It hides once the aircraft is cleared for the approach with descent, while a deferred clearance is waiting, on the ground, and after a go-around until you assign an altitude. The sim logs `[ExpectedFinal] {callsign} established on the final of its expected approach {approach}` once when the aircraft becomes established.
- **Report field in sight…** hides for an IFR aircraft once the pilot has reported the field in sight, and comes back if the pilot loses sight of the field, goes around or the approach is reset. It opens a flyout (the strip icon's, and All commands › Pilot reports) where you give the field advisory, in RPO and in solo training alike; with no destination field for the aircraft the entry is disabled (`· no destination field`) and the strip icon is faded.

  The **Field advisory** box takes the clock and miles (`12 5`), with the destination field named under it. The command beside it reads `RFIS ···` until both are in, then `RFIS {clock} {miles}`, and a grey hint says what is next (`next: ‹clock›`, `next: ‹miles›`, `complete · Enter sends`).

  A clock dial (captioned `field`) and a **Miles** stepper (1-999) set the same two numbers and follow the box. A complete advisory shows the line the pilot will hear (`Field's at your 12 o'clock, 5 miles, report it in sight.`); the line under it always reads `not scored`.

  ![The Report field in sight flyout for a jet on the ILS 28R final into KOAK, with 12 11 filled in from the true position, the clock dial and Miles stepper, the line the pilot hears and the field's row naming the arrival runways](docs/user-guide/img/whats-new-field-advisory-flyout.png)

  The box starts with the true clock and miles, which follow the aircraft until you edit the box or the dial or stepper, or send. In solo training with **Pre-fill traffic advisories** set to **Left for the student** the box starts empty.

  The field's row at the bottom reads `● KOAK · Oakland San Francisco Bay · destination` and, live, the clock, miles and the runways (the room's arrival runways, else every runway) or `find it on the scope`. Enter sends; a refusal keeps the flyout open with the sim's reply and your values, and an incomplete advisory sends nothing. There is no radar cue.
- **Report when…** (the strip icon, a speech bubble with radio arcs over it, and All commands › Pilot reports) opens one flyout for every `REPORT`. The quick commands **At N-mile final…** and **At fix…** open the same flyout on their own box. The icon carries a small teal dot while any report is armed.

  While a report is armed, the flyout starts with **Stop reporting**: a row per armed report (Turning base, Midfield downwind, `{n}-mile final`, `Passing {FIX}`), each cancelling just that report (`REPORT OFF BASE`, `REPORT OFF MIDFIELD`, `REPORT OFF {n} FINAL`, `REPORT OFF {FIX}`), and **All reports** (`REPORT OFF`).

  The title line reads `Report when… · {callsign} · RWY {rwy}`. For an aircraft in a pattern circuit, rows for Turning crosswind, Turning downwind, Midfield downwind, Turning base and Turning final follow, an armed one badged `armed`. With an assigned runway, **Mile final** has chips 2, 3, 5 and 10 that send at once, and a miles box. **Passing a fix** has a fix box with suggestions. **Reaching an altitude** and **Leaving an altitude** follow it, each with an altitude box (hundreds `050`, feet `5000` or `5,000`, `FL250`, `18000`): it reads `Pilot: will report reaching 5,000` (`FL250` at or above 18,000 ft) or `Pilot: will report leaving …`, Enter sends `REPORT REACHING 050` or `REPORT LEAVING 050`, text that is no altitude or is under 100 ft is refused `Not a valid altitude`, and a blank box waits. With an altitude already armed, the row's label reads `Reaching an altitude · replaces reaching 5,000`. These two have no row under Stop reporting; **All reports** clears them.

  The miles box refuses `Whole miles only` and `1 mile or more` and reads `Pilot: will report {n}-mile final`. The fix box refuses `Not a fix name` and `Not a known fix` (not while you are typing a suggested name) and reads `Pilot: will report passing {FIX}`. A refused box reads `can't send`; Enter in a box sends, and a click on its row only focuses the box.

  The last group lists up to 6 points, each as `{NAME} · {d.d} nm · {bbb}°` (magnetic bearing), and a click sends `REPORT {NAME}`: **Reporting points · nearest first** (visual points within 10 NM) for a VFR aircraft, **Route fixes · in order** (the programmed route from the next fix) for an IFR one.
- **Cleared to land** hides on final once the aircraft is cleared to land.
- **Cleared visual** is offered to IFR aircraft only (it is hidden, not greyed, for a VFR one), and shows only after an IFR aircraft reports the field or the preceding traffic in sight. It opens the **Cleared visual approach** flyout: a list of `Visual RWY n` rows, each sending `CVA n`, with no runway tabs, instrument approaches or Approach box.

  The room's landing runways come first, in the room's order; below them **Non-arrival runways… · N** unfolds the other runway ends in place, and a second click folds them (short ends are dimmed `· short` but clickable). A room with no landing runways set shows only that row, which unfolds every end.

  The Force toggle sends `CVAF n` and makes every row live; the untowered **Visual approach to {airport}** row and **Cancel IFR…** stay. The default runway's row is always first, above the landing runways even when the room isn't landing on it, and is not repeated below; once the aircraft has reported the field in sight it has the focus, so Enter clears the visual to the runway the aircraft expects. With no default runway, the first landing runway's row has the focus.

  Before the field is reported no row has it and Enter sends nothing. The default runway is the assigned runway, else the runway of the active or expected approach, even when that approach is written in shorthand (an expected `R28L` at KOAK gives runway 28L; an expected visual, `VIS28R` from `EAPP VIS28R`, gives 28R). The entry is greyed with its reason when there is no destination or no runway data.

  Typing `CVA <airport>` without a runway clears a visual to an untowered field and the pilot picks the runway (most headwind within the tailwind limit, else the end aligned with its track); at a towered field a bare `CVA` clears the visual to the runway of the expected approach (`EAPP VIS28R` or `EAPP I28R`) or the arrival runway already assigned, and is refused when there is none. Autocomplete for `EAPP` offers `VIS{rwy}` (for example `VIS28R`) for each runway end of the aircraft's destination, after the published approaches.
- **Fly heading** (the strip icon, and All commands › Vectors › Heading › Fly heading, Turn left, Turn right, Turn left (degrees) and Turn right (degrees)) opens one flyout beside the menu, titled `Fly heading · now 270`. Turn left and Turn right open it with the toggle on that verb; the two degree entries open on Fly heading with focus on their side's 30° chip. **Present heading** stays a plain entry under All commands › Vectors › Heading.
- **Draw heading…** (All commands › Vectors › Heading, after Fly heading, and an icon after Fly heading in the Departing, IFR enroute, IFR arrival, VFR flight following, VFR departure and Go-around lists, and just before Altitude… in the VFR arrival, Pattern and Final lists, the last two for VFR aircraft only) starts the Radar's [heading vector](#heading-mode) for the aircraft, in every datablock style. Other lists can add it in Settings › Quick commands. It is offered for the aircraft the AHDG field works on.
- **Draw route…** (All commands › Vectors › Heading, after Draw heading…) is the aircraft menu's twin of the Radar's Draw route (see the Radar view): it arms the Radar's route drawing for the aircraft, on the Radar the menu opened on, else the main one, and the waypoints you click are sent as `DCTF`. It sits right after Draw heading… in the VFR flight following, VFR departure, VFR arrival, Pattern and Final lists (Pattern and Final for VFR aircraft only); no IFR list carries it. Both rows are added once to a list you had customised, on the first start of a version that has them, where the default puts them and never twice; a row you remove afterwards stays removed, and the shareable quick-command lists file is not changed.

  From the top: a **Present heading** row (`FPH`); a **Fly heading FH / Turn left TL / Turn right TR** toggle; a **Heading** box ("e.g. 250, or L180") that shows the command it would send; and a north-up compass rose between two columns of degree chips, **← Left by** and **Right by →** (5°, 10°, 15°, 20°, 30°, 45°, 60°, 90°). A readout under them names the heading you point at, the turn it makes and the command, for example `300 · a right turn of 30° · FH 300`.

  Click the rose, or drag across it and release, to send the toggle's verb with a three-digit heading (`FH 005`, `TL 270`; north is 360). A drag released more than 30 px outside the rim sends nothing. The box does the same on Enter, and reads `L180` as `TL 180` and `R090` as `TR 090`. A chip sends `LT n` or `RT n`, and its tooltip shows where it would leave the aircraft (`LT 20 → 250`).

  Focus starts in the box. Down or Tab moves to the rose at the present heading; ← ↓ and → ↑ step 5° (Shift 30°), Enter sends, and Tab moves on to the chips, where Left and Right cross between the columns. Escape closes the flyout. Once a second the needle, the "now" heading, the Present heading row, the chip tooltips and the readout follow the aircraft; the heading you picked stays.
- **Warp… and Warp here (at a map point) open a flyout** titled `Warp`, with the aircraft's present state under it (`{callsign} · now {hdg}° · {alt} ft · {spd} kt`, the heading magnetic, as the datablock shows it).

  Four boxes follow, each with its command column: **Fix or FRD** (fix suggestions as you type; empty for Warp…, and for Warp here holding the clicked point's FRD, labelled `Fix or FRD · the clicked point`), **Heading** (001-360), **Altitude (hundreds, feet or FL)** (`110`, `11000` and `FL110` all read as 11,000 ft) and **Speed** (whole knots, indicated).

  The last row shows the whole command, such as `WARP SFO 270 110 250`.

  Heading, Altitude and Speed are optional. A typed value shows a green reading under its box (`heading 090 magnetic`, `→ 80,000 ft`, `250 kt indicated`). A blank one after the last filled box is left out (`—`, with `unchanged: …` in amber), and the aircraft keeps its present value. A blank one before a filled box has its present value put in its place, in amber (`unchanged: sends the present …`), because the sim reads the values left to right.

  When the present altitude rounds below 100 ft there is no altitude word to put in a blank Altitude's place, so a blank Altitude before a filled Speed is refused (`Blank before a filled field, and the present … ft has no word the sim reads as it: type an altitude`).

  The Fix or FRD box reads its entry back in green: `10 NM on the 090° radial of OAK (magnetic)` for an FRD, `SFO · fix` for a plain fix. While the suggestions still offer names for a partial entry with no digits, the box shows no refusal and its column reads `···`; the refusal shows once nothing is suggested. An FRD off a navaid that cannot give it reads as refused too (a plain VOR, a standalone DME or an NDB), as does the same command typed in the command bar: `Failed to parse command: … — VCV is a VOR without DME and gives no distance`.

  A box whose text does not read is refused with a red reason under it, and its command column shows `✕`. Clicking a box row only moves the focus there and keeps the menu open; Enter in a box, or a click on the last row, sends the whole command. That row reads `can't send` in red while the Fix or FRD box is blank or any box is refused.

  Warp… and Warp here at a map point are offered for airborne aircraft only. For an aircraft on the ground, "Warp here" at a taxi node is the ground warp (`WARPG`).
- **Assign speed** and **Reduce to final approach speed** hide inside the final approach fix.
- **Give way to…** needs a taxi route (on the landing rollout or the runway exit, one a `TAXI` stored behind the exit is enough); **Climb via SID** and **Descend via STAR** need an assigned or filed procedure.
- **Enter left / right downwind, Enter left / right base and Make straight-in** always open a runway flyout, from the menu and from the strip; with a runway assigned, its row has the focus when the flyout opens. Each row is the runway with an arrow turned to point the way an aircraft lands on it, then the command it sends (`ELD 28R`). Runways in use for arrivals come first, then a separator and the rest; in each group the runways the aircraft's type can land on come before the short ones.

  A runway is short for the type when its landing distance available is under 1.15 times the type's landing distance. Such a row reads "Runway 28R · short" and is dimmed, but you can still click it. The icon on the strip turns to the aircraft's assigned runway the same way.

  Typed, a pattern entry or `CVA` also takes an altitude floor: `ERD 29R A025` flies the circuit no lower than 2,500 ft, climbing to it if the aircraft is below (`CVA 29R KFAT RIGHT A025` likewise; `CVA` and `CVAF` also take it without the `A` when the first argument is a runway, `CVA 29R 025`). The pilot reads it back ("at or above two thousand five hundred"), asks once "still at or above 2,500, request lower" when it holds the aircraft above where it would land, and goes around "unable to descend" if it is still above the missed approach point. `CNCLALT` cancels it, as do any `CM`/`DM`, a landing clearance (`CLAND`, `COPT`, `TG`, `SG`), a go-around and the next circuit; `LA` keeps it. The command reference in `COMMANDS.md` has the full rules.

**Typing into a menu box.** The Squawk flyout (the Squawk group and Squawk…) opens on a code box with `SQ` drawn inside it and the caret in it, then a separator, Squawk assigned code, random, VFR, normal and standby, another separator and Ident; each row leads with a glyph column. Type four digits 0–7 and press Enter, or click the row, to send `SQ` and the code.

Text that is not a valid code, `8888` for one, keeps the box's frame with a red bar under it, the line "Not a valid squawk code (0000-7777)" and "can't send" in the command column. Enter or a click sends nothing until it is four octal digits, and a blank box sends nothing.

The Data block block's Scratchpad… opens a flyout with a Scratchpad box, `SP` drawn inside it, focused as the flyout opens and holding the aircraft's present Scratchpad 1 (never the destination the scope shows in its place), all selected, so typing replaces it.

Enter or a click on the row sends the text trimmed and upper-cased; a blank box, or the present value again, sends nothing. Text longer than the room's scratchpad limit (3 characters, or 4 where the student's facility allows four-character scratchpads) keeps the box's frame with a red bar under it, a reason line and "can't send", and sends nothing.

After a separator, Clear Scratchpad 1 and Clear Scratchpad 2 clear that slot; each shows only while its slot holds a value, and with neither there is no separator.

The Ask pilot to say… flyout lists the six queries, a separator and a Custom box with `SAY` drawn inside it, focused as the flyout opens; a blank box sends nothing. Custom taxi… on the point menu is the one entry that still opens a text popup, where Enter or OK sends once: a second press while the send is still under way does nothing.

The altitude boxes (Maintain altitude, Temporary altitude… and Cruise…) take `050`, `230`, `23000`, `FL230`, `fl 230`, `5,000` and above-ground altitudes such as `KOAK+010`. An altitude above FL999, `FL` with four or more digits, a malformed thousands group such as `2,30`, or an above-ground altitude while the navigation data is not loaded is not read: the box shows `CM ···` faded in Maintain altitude and `Not a valid altitude` in the other two.

**Changing the quick commands.** Open **Settings › Quick commands** (in the Input group) to change any situation's list. The **Show quick command icons** checkbox at the top (on by default) turns the icon strips off, so the menus list their quick commands as text rows instead; the section's Reset turns it back on.

Pick a situation on the left: a blue ● marks one you changed from its default, an amber ⚠ one with a custom command to fix. **Menu preview** shows the selected list as the menu lays it out, every command with an icon as the strip, grouped and labelled by category as the menu draws it, and the rest as text, every command included whether or not it applies to a given aircraft. With the icons off it is a vertical list: each group's commands under a bold label, then custom commands after a gap.

Each row has a **≡** handle: drag it to move the row, or press Escape to cancel the drag. The list stays in one order: it sets the order of the commands within a group and the order of the groups on the strip. The flight-rules box sets which aircraft get the command: **Default** (the command's own rule, named in brackets), **Both**, **IFR only** or **VFR only**. **X** removes the row.

**Add command…** opens a searchable list of commands grouped by family, leaving out those already in the list; select one and press **Add** or Enter, or double-click it. **Add custom command** adds your own entry: a label, a command such as `FH 270`, and optionally a ground command, sent instead while the aircraft is on the ground.

A custom command is sent as if you typed it, with your macros and command verbs, so editing a macro later changes what the entry does. While a custom entry has no label or a command YAAT cannot read, a ⚠ under it says why, and **Apply** and **OK** stay disabled.

**Reset this situation** puts the selected situation back to its default list and **Reset all situations** puts every situation back; **Reset section** at the bottom of Settings does the same as Reset all situations. Every change, resets included, waits for **Apply** or **OK**, and **Cancel** discards it. Only the situations you changed are saved, so the ones you never touched pick up improved defaults in later versions.

### Aircraft list

![Aircraft list with the OAK scenario's 18 aircraft](docs/user-guide/img/aircraft-list.png)

The default view. Shows all aircraft in your scenario, grouped into **Active** and **Delayed** sections. Click the group header row to collapse or expand each section. Use **View > Layout > Reset aircraft list columns** to restore defaults. Selecting an aircraft anywhere — clicking it on the Ground or Radar view, via a context menu, or by typing its callsign — automatically scrolls the list to bring its row into view.

| Column | Description |
|--------|-------------|
| Callsign | Aircraft callsign (e.g., UAL123) |
| Info | Smart status — contextual summary (see [Info Column](#info-column)) |
| Age | Live-traffic shadows only: seconds since the feed last delivered the track, in steps of 5 (0 for a fresh track), right-aligned; blank for a simulated aircraft. Sorting ascending puts the blanks last. A saved column order from before the column existed gets it right after Info |
| Status | Spawn status (Active, Delayed, etc.) |
| Type | Aircraft type code of the aircraft actually flying (e.g., B738/L) |
| Filed | The flight plan's aircraft type, shown in amber only when it differs from **Type** (hover for "Filed as …"). An instructor hint; the matching datablock tint is a [Datablocks and alerts](#settings) setting |
| Name | Human-readable aircraft type (e.g., "Boeing 737-800", "Cessna Skyhawk 172") |
| Rules | Flight rules ([IFR](#glossary) / [VFR](#glossary)); `UNKNOWN` for a live-traffic aircraft whose feed has not said which |
| Dep / Dest | Departure and destination airports |
| Fix | ASDE-style surface fix — a departure's exit fix or the destination, chosen per the airport's ASDE-X/SAID facility config (falls back to the destination when no fix rule applies) |
| Route | Filed route |
| P.Alt | Planned cruise altitude (e.g., 035, VFR, VFR/035, OTP/035) |
| Remarks | Flight plan remarks |
| Clnc | Clearance shorthand (e.g., CL = cleared to land, TG = touch and go) |
| Apch | Active approach ID (e.g., ILS28R) |
| EApch | Expected approach |
| Squawk | Assigned transponder code |
| Hdg | Current heading |
| Alt | Current altitude (ft) |
| IAS | Indicated airspeed (kts) |
| Mach | Mach number (shown when applicable) |
| GS | Ground speed (kts) |
| Wind | Wind at aircraft altitude (direction/speed), direction magnetic |
| VS | Vertical speed (fpm) |
| RPO | Assigned controller initials (see [Aircraft Assignments](#aircraft-assignments)) |
| Owner | Track owner (sector code, e.g., "2B", or callsign). An owner in another facility carries the position symbol the student's scope shows after it, e.g. `3Y(1)`, unless the symbol repeats the owner's first or last letter or digit (a centre sector `C44` stays bare) |
| HO | Pending handoff target |
| SP1 | Scratchpad 1 text |
| SP2 | Scratchpad 2 text |
| TA | Temporary altitude assignment |
| Phase | Current phase name (e.g., Downwind, FinalApproach, TakeoffRoll) |
| Rwy | Assigned runway |
| AHdg / AAlt / ASpd | Assigned targets — AHdg shows the next fix name when navigating, or heading when under vectors; ASpd reads `MAX 330` (`MAX M.80` above the IAS/Mach changeover) while the aircraft holds its maximum forward speed (`SMAX`) |
| Dist | Distance in NM from the reference fix (see [Distance Column](#distance-column)) |
| Pending Cmds | Numbered pending command blocks, each with what it waits on. Shows `[Active]` for each running block (one per transmission that has one, not numbered), then `[1] in 0:42: …`, `[2] at PANES: …`, etc. for queued blocks; a timer counts down live. The reasons are listed under [The conditional list](#the-conditional-list) |

Click an aircraft row to select it, or type a callsign in the command input and press the aircraft select key. The selected row is highlighted and expands to show a details pane beneath it; the highlight stays visible even after focus moves to the command input. Press **Esc** to deselect. Click a column header to sort; click again to reverse.

Drag column headers to rearrange. **Right-click any column header** to open the Column Chooser, where you can show/hide columns and reorder them. The Column Chooser also has an **alternating-row shading** toggle if you prefer striped rows. Click **Reset to defaults** to restore the original layout.

**Show only active aircraft:** Use the checkbox in the Column Chooser to hide delayed aircraft. Column order, widths, visibility, sort state, and the active-only filter are remembered across sessions. An aircraft due to start lined up on a runway stays delayed while another aircraft is departing, landing, on, crossing or fouling that runway (either end) or on short final to it, and spawns on the first second the runway is clear; two starts on one runway spawn one at a time.

**Alternating row colors:** A checkbox in the Column Chooser shades every other row for easier scanning. It's on by default; turn it off for plain uniform rows. The setting is remembered across sessions.

**Import/Export layouts:** The **Export...** and **Import...** buttons in the Column Chooser open the [Import / Export](#importing-and-exporting-settings) window with **Aircraft list columns** ticked. An imported column layout shows in the chooser: **OK** applies it, **Cancel** drops it. Any other item you import there applies at once. Different training levels may benefit from different layouts — export one for each level and swap as needed.

**Right-click context menu:** The same [aircraft menu](#aircraft-right-click-menu) the [Radar](#radar-1) and the [Ground view](#ground-view-1) show for that aircraft — quick commands and icon strip first, everything else under **All commands** — so you can act on any aircraft without finding it on a scope.

Only the Radar's and the Ground view's own **Display** items and the Radar's own **Draw route** are missing, since the list has nothing to draw them on; **Draw heading…** and the quick command **Draw route…** are there and bring the Radar forward. Pickers such as Direct to, Hold at fix or Initiate handoff… open at the pointer, as on the scopes.

Right-clicking a row other than the selected one keeps your selection and opens that aircraft's menu with a **For** section on top holding the traffic actions the selected aircraft can take (report in sight, follow, give way, behind then taxi), if any. A delayed aircraft's menu has only **Spawn now**, **Change spawn delay** and **Delete**.

**Zoom:** Use **Ctrl+Plus** / **Ctrl+Minus** to adjust font size. **Ctrl+0** resets to default (12pt). Also configurable in **Settings › Appearance**. Range: 8-24pt.

#### Info Column

The **Info** column shows a contextual summary of each aircraft's state.

**Color coding:**
- **White** — normal status (phase description, taxi route, navigation info)
- **Gold/amber** — warning that needs attention (pending handoff, no altitude assignment)
- **Red** — critical alert requiring immediate action (on final or landing without clearance)

**Alert conditions:** When an alert is active its warning is **prepended** to the normal status (separated by ` · `), so you still see what the aircraft is doing, and the whole line takes the alert's color. The highest-priority alert wins when more than one applies:

| Condition | Prepended warning | Color | Example |
|-----------|-------------------|-------|---------|
| On final approach without landing clearance | "No landing clnc" | Red | "No landing clnc · final 28R" |
| Landing without clearance | "Landing — no clnc!" | Red | "Landing — no clnc! · landing 28R" |
| Handoff in progress | "HO → {sector}" | Gold | "HO → NR · departing 28R, on course" |
| Airborne, no phase/SID/STAR, no altitude assignment, no nav route | "No altitude asgn" | Gold | "No altitude asgn · 5,000, on course" |

**Phase-based status** (the normal status — shown in white on its own when no alert applies, or after the prepended warning when one does): Describes the current phase — e.g., "Taxi to RWY 28R via A B C", "LUAW 28R", "Departing 28R, hdg 270, ↑ 3,000", "ILS28R → CEPIN DUMBA AXMUL", "Left downwind 28R, closed traffic", "Landing 28R", "Clearing runway 28R", "Procedure turn", "Right 360", "Level below Class B", "Holding outside Class C", "At parking A4" (the stand name comes from the airport's ground layout, so an airport without one shows a bare "At parking").

**Departing aircraft** add their lateral clearance and climb target after the runway: the lateral part is the SID name, "hdg 270" (with "left/right turn" when a turn direction was assigned), "→ {fix}", "on course", "runway heading", or "{left/right} traffic" for closed traffic; the vertical part is "↑ {altitude}" for the climb target. Examples: "Departing 28R, OAK5, ↑ 5,000", "Departing 28R, → VPMID, ↑ 3,000", "Departing 28R, right traffic, ↑ 1,400".

**Before the departure** an aircraft lined up or rolling shows what it will do after takeoff once it is cleared: "Takeoff 28R, right crosswind dep", "LUAW 30, hdg 270", "Takeoff 28R, → VPCOL", "Takeoff 30, CNDEL6", "Takeoff 30, on course", "Lining up 28R, right traffic". Every closed-traffic leg (upwind, crosswind, downwind, base and final) ends ", closed traffic", and a pattern-exit departure's upwind and crosswind end with the exit ("Right upwind 28R, right crosswind dep"). An aircraft leaving the pattern reads "Exit right crosswind 28R ↑ 2,500", and a touch-and-go, stop-and-go or low approach that goes round adds ", right traffic". A departure on its procedure reads "CNDEL6 departure, ↑ 5,000", and a teardrop re-entry "Teardrop to right downwind 28R".

**No-phase fallback** (white, when no phase is active): Shows climb/descent arrows with altitude ("↑ FL350", "↓ 5,000"), navigation route ("→ OAK SFO LAX"), or "On ground" / "FL350, on course". An aircraft descending via its STAR leads with `DVIA` and the STAR ("DVIA RAZRR5 → NIKKT GOTEE SHIKK"), and one climbing via its SID with `CVIA` and the SID ("CVIA CNDEL6 → LEJAY CNDEL PORTE"), so a via clearance reads differently from a plain route.

If the aircraft has an assigned heading, ", hdg {heading}" is appended to the Info text.

The Info column is searchable — type status text in the search box to filter aircraft.

#### Aircraft Detail Panel

Selecting an aircraft row expands a detail panel below it:

| Section | Shown when | Content |
|---------|------------|---------|
| Phases | Aircraft is tower-managed | Phase sequence with active phase in brackets |
| Pattern | Aircraft is in the pattern | Traffic direction (Left/Right traffic) |
| Clearance | A clearance has been issued | Clearance type and runway |
| FP | Aircraft has a flight plan | Filed route and cruise altitude |
| Remarks | Flight plan has remarks | Flight plan remarks text |
| Nav | Aircraft has a navigation route | Remaining waypoints in the route |
| Pending | Queued command blocks exist | Numbered pending commands in three columns: the number, what each waits on (amber, e.g. `in 0:42`, `at PANES`, `after [1]`) and the command; a timer counts down live |

Sections with no data are hidden.

#### Distance Column

The **Dist** column shows distance in nautical miles from a reference fix. Defaults to the scenario's primary airport.

To change the reference fix, **middle-click** the "Dist" column header. A flyout appears where you can type a fix name or [FRD](COMMANDS.md#fix-radial-distance-frd). Press **Enter** or click a suggestion to apply, **Escape** to cancel.

### Ground view

![Ground view showing OAK ramp with scenario aircraft tagged at parking](docs/user-guide/img/ground-view.png)

An interactive airport surface map showing taxiways, runways, and aircraft positions. Useful for tower operations.

- **Pan**: right-click and drag — panning works from anywhere on the surface, including from on top of an aircraft, a datablock, or a node. A right-click that *doesn't* drag opens the context menu instead, so the two gestures no longer compete for the same button
- **Zoom**: mouse wheel (hold **Ctrl** for fine zoom) — scroll speed is adjustable under **Settings › Radar › Scroll sensitivity**
- **Rotate**: Shift + mouse wheel (1° per notch)
- **Select aircraft**: click an aircraft triangle on the map
- **Hide or show a datablock**: **Shift+click** an aircraft or its datablock. The aircraft stays drawn and is not selected; Shift+click it, or its datablock's empty spot, again to bring the datablock back. Middle-click on a hidden datablock also shows it, the selected aircraft always shows its datablock, and **Show all datablocks** in the right-click menu on an empty spot of the map shows every hidden one. While you draw a push route, Shift+click places a marked point instead
- **Measure distance**: hold **Alt** and drag between two points or aircraft — see [Measuring distance and bearing](#measuring-distance-and-bearing)
- **Clock line**: the top-left of the view always shows the real-world UTC time as `HHmm/ss`, then with a scenario loaded two spaces and the sim clock as `+HH:MM:SS` (`1523/41  +00:42:17`), in light gray; the UTC half keeps running while paused and the sim half holds. The weather readout sits under it
- **Node id**: hold **Ctrl** and move the pointer. The nearest ground node within about 40 px gets a ring and a label such as `#123 · Parking A7`. The `#123` part is the id that `PUSH #123` and `PUSHM` take

**Local layout override.** When the room's map for the airport is a [layout override](#layout-overrides), a **Local layout override** badge shows at the bottom left.

**Airport with no ground map.** An airport first named after the load (and any airport in a room with no resource pin) opens with its runways only, drawn from navdata: the usual runway fill, outline and centreline, with the **RWY** toggle putting each end's designator just beyond its threshold, and the note "No ground map — runways only" at the bottom right. The view fits the runways. Aircraft show and can be selected, their menu and the range-and-bearing tool work, but there are no node, threshold, runway-surface or hold-short menus, no taxi or push route drawing, and the **TWY**, **HS**, **PARK** and **SPOT** toggles are hidden (their saved modes are kept for an airport that has a map). An airport navdata does not know shows no map at all.

**Tug.** While an aircraft is being pushed or towed, a small tractor is drawn on its towbar ahead of the nose. It swings with the nose-gear steering the way a real tug does — out to the aircraft's left as a push turns the nose right, straight during a reversal pause — so you can read which way a push is going before the aircraft itself has visibly turned. It disappears when the tug lets go, and is not drawn when the view is zoomed out too far to show it.

**Datablock.** Each aircraft's ground datablock shows the callsign, then its CWT wake category and type as `cwt/type` followed by the ASDE-style fix (e.g. `E/B738 SFO`) — a departure's exit fix or the destination airport, chosen per the airport's ASDE-X/SAID facility configuration and falling back to the destination when no fix rule applies, mirroring a real surface display. An unknown type or category just shows whichever part is known. Directly under it, a `GATE F14` line shows the stand the flight-plan remarks name (`/V/ GATE F14, 28R`, or `PARKING PLOT 9 (9-5A)` → `GATE 9-5A`) until the aircraft is parked at that stand, so you can see where it is headed (`TAXI … @GATE` takes it there); a bare `/V/ C3` remark (no `GATE` keyword) shows `GATE C3` too, when the aircraft is bound for the airport on display and its layout has a stand or helipad C3; remarks naming only a parking area (`PARKING SIGNATURE`) add no line. Airborne aircraft add an altitude line.

An aircraft squawking a code other than its assigned one gets a [squawk-mismatch](#squawk-beacon-code-mismatch) line next (`1200 0301` — reported code solid, assigned code pulsing), the same indication as the radar datablock, so a departure still on `1200` after you assigned it a code stands out before it ever reaches the scope.

Below that, a hold / squawk-standby / auto-yield status line and any instructor note appear. When a departure is queued for a runway, the callsign line also gains a **runway + place-in-line** suffix such as `28R #2`, or `28R@E #2` for an intersection departure (see *Departure-queue numbers* below).

**Right-click context menus:**
- **When the click lands on more than one thing** — two aircraft whose symbols or datablocks overlap, or (with an aircraft selected) a parking, spot or helipad marker with another aircraft parked over it — a short list opens first, naming each one (`UAL238 (B738)`, `Parking A5`); pick the one you meant and its usual menu opens. In the Ground view the thing under the cursor comes first: a datablock's aircraft, else (with an aircraft selected) the stand the hover label names, listed even when it is a little farther from the click than the usual reach.

  The Radar does the same for overlapping aircraft. A click on exactly one thing opens its menu directly, as before, and so does a right-click on the selected aircraft at its own stand.
- **Anywhere on the ground** — the click snaps to the nearest node, so the menu appears even on an open stretch of taxiway with no node directly under the cursor.

  *With an aircraft selected* the menu's bold title names the aircraft and the place you clicked: `UAL238 · B738 → parking A5`, `→ spot 3`, `→ B / C` (the taxiways meeting at that node), or `→ runway 28R` on a runway.

  *With an aircraft on the ground selected* it opens that aircraft's point menu, which starts, under the title, with an icon strip of the taxi items that apply (Taxi here, Taxi to runway, Push to, Custom taxi…) and then the text items, starting with "Taxi here": the one route found, or a flyout of up to 3 ("Taxi via T U W": the fewest-turns, shortest and fastest routes, duplicates dropped), each row a route's label over its whole taxi command with its distance at the right, routes that cross runways automatically appending crossing commands (a route with variants is a bold title, e.g. "Taxi T S C · crosses 28L, 15", over them), each previewed on hover or when arrowed onto with Up, Down or Tab.

  With one route, its text item previews it while you point at it; the strip icon previews nothing. With no route found the strip button is faded and reads "Taxi here — No route found". The taxi ends at the node you clicked: a spot or parking node by name, any other node by its node number (`TAXI W B #1234`).

  A node between a runway's hold line and the runway opens that exit's hold short menu instead, so the taxi stops at the line. When the exit has a hold short on each side of the runway, it uses the one nearer the aircraft by taxi route. The title names the hold short, such as `N45912 · C172 → HS 28R at B`, and "Warp here" still warps to the node you clicked.

  Then come "Push to {spot}" (on a parking or spot node, when the selected aircraft is at a stand or resting after a push and a tug can move it there), "Custom taxi…" (a taxi command box pre-filled from the node) and "Warp here". Below them come "Measure from here", "Draw taxi route…" (from that node) and "Push route…" (start a multi-point tug move at that node), offered only when the aircraft can push back and a tug can move it from where it stands to that node.

  **"Warp here" on a gate or helipad parks the aircraft at that stand** — it comes to rest on the stand's heading, the Aircraft list names the stand, and the aircraft's menu switches to the *At Parking* items below, so you can push it back straight away. Warping anywhere else leaves it holding in position.

  An airborne aircraft selected gets the airborne point items as text rows ("Fly heading", "Direct to", "Append direct to", "Hold at {point}…", "Left 360s at {point}" and "Right 360s at {point}") instead of the taxi items. *With nothing selected* it carries only the [measuring](#measuring-distance-and-bearing) items.
- **On a runway** — with a selected aircraft that can taxi, a right-click anywhere on a runway's surface or on a node of its centerline (away from its hold-short bars and threshold marker) opens the same icon strip and offers one "Taxi to runway" whose flyout has a tab for each end of every runway under the click, in runway order.

  Each tab lists up to three hold shorts, named by their taxiway: the nearest one by taxi route ("At B (nearest)"), the one nearest where you clicked ("At E (near click)"), and the one at that end's threshold ("Full length (at W)"); one hold short that fits two of these shows once with both tags.

  They run from where you clicked along the runway, not by tag. Each shows its routes, the first in bold, with the variants under them; a hold short with no route is dimmed over "No route found", and a tab where none has a route reads "none". Left and Right change tabs.

  Choosing a route sends the taxi, and the route previews on the map while you point at or arrow onto it. "Warp here" warps to the node nearest the click, and "Draw taxi route…" starts from that node.
- **A menu over the route it previews** — while the mouse is on a row whose previewed taxi route runs under the menu, the menu, its submenus and its flyout fade to 15 %, so the route shows through; the row you point at stays solid and still takes your click.

  This applies to "Taxi here", "Taxi to runway", "Preset taxi route" and the menu that ends a drawn route. The menu is solid again when you move off the rows, point at a route that is clear of it, change tab or close the menu or flyout. A preview from the keyboard never fades it.
- <a id="behind-then-taxi"></a>**Behind traffic, then taxi** — with a ground aircraft selected, right-click the traffic and pick "Behind {traffic}, then taxi…" in the **For** section. It is offered wherever "Give way to {traffic}" is, and sends nothing yet.

  The Ground view (the one you opened the menu on; from the Radar or the Aircraft list, the main Ground view) shows "{selected} behind {traffic}: right-click a destination · Esc cancels" and rings the traffic.

  Right-click a destination. The menu is titled "Behind {traffic}" and offers only "Taxi here", "Taxi to runway" and "Draw taxi route…". Whatever you send from it, or from the finished drawn route (Send, or "Copy to command input"), starts with `BEHIND {traffic}`, so the aircraft waits where it stands for that traffic: `BEHIND UAL881 TAXI B HS 28R, CROSS 28L`.

  One send ends it. So do Esc in the Ground view (after it has cancelled a measurement or a route being drawn), selecting another aircraft or none, either aircraft leaving, and picking "Behind …, then taxi…" again, which replaces it.
- **On an aircraft** — the same [aircraft menu](#aircraft-right-click-menu) the [Radar](#radar-1) and the Aircraft list show, so every command is reachable from any view: the quick commands and icon strip for the aircraft's situation, then Command…, Note… and Flag…, **All commands**, Favorite commands and the ground's own **Display** (Taxi route, Show/Hide datablock, Reset datablock position once you have dragged it, Measure from {callsign}).

  Under All commands sit the items below by phase, then the tower's clearances (Line up and wait, Cleared for takeoff, the landing clearances and the runway exits sit in **Runway**); **Taxi** holds the ground items with Draw taxi route… last, **Pilot reports** has Ask pilot to say…, **Track and coordination** has Coordination and Edit flight plan, and Warp… (airborne aircraft only) comes last. The ground items under All commands, by phase:
  - *At Parking*: "Push back" (default — a straight-back push, the nose keeps the stand heading) and "Push back, face {taxiway}" per connected edge (use this, or a typed `PUSH Y A1` / `PUSH Y FACE S`, when the aircraft should end up aligned for its taxi out).

    Then a "Push back to…" submenu of the places a tug push can take the aircraft, in two sections sorted by distance: "Behind the aircraft" (badge TL or TW) and "Taxi spots" (badge S). A target with two or more facings shows "then face" under its name and one chip per direction (N, S, …) that picks which way the aircraft ends up facing; a target with one facing shows a dim "faces E" note. The strip button's flyout shows the same list and follows it as it fills. On a [layout override](#layout-overrides) the list is computed from that map rather than starting from the shipped targets, so it shows `Computing targets…` first.

    Each row shows a distance hint such as ~250 ft; a target whose push is refused for a parked neighbour (no way past it, or one held after its own push that the push cannot pass) turns grey when its check ends, does nothing when clicked, names that aircraft ("blocked by SWA919") and carries a "push anyway" chip that sends the forced push (`PUSHF`). A target whose push is accepted and waits for an aircraft that may move stays available: it reads "waits for UAL300" and sends the plain push.

    A target the tug cannot fly is left out, and so is a target whose push path is longer than three times the aircraft's length (at least 700 ft); that is a tow-out, not a push.

    The submenu opens at once with every push the aircraft can fly, and a row turns grey, with its reason, only when its check lands. It fills in as it is computed ("Computing targets…" until a first list shows, then a "Refining targets…" row above the sections until the live plan lands). Below it come "Push route…" (a multi-point tug move — see below) and a "Follow…" submenu — the aircraft starts up and falls in behind the chosen leader without needing a taxi route first.

    At a taxi-out stand (one its aircraft park facing their way out of, such as a GA tie-down, every helipad, and Oakland's whole North Field) none of the push items appear, in any view, in the quick list or on a node's "Push to": taxi the aircraft out instead. A typed `PUSH`, `PUSHM` or `PUSHP` there is still flown, with a note on the terminal (below). Where an airport marks a stand as either way (Oakland's MTN stands), the push items appear and a push carries no note.

    Clearing a tow that is still moving (`TAXI`, `TAXIAUTO`, `RTAXI`, `AIRTAXI`, `LAND` or `PUSHM`) does not stop the aircraft dead: it keeps showing "Pushback" for about 5 s while the tug brakes it to rest, then the new command starts from rest with no pause. During the brake `HOLD` and `RES` work, a `PUSH` or `PUSHP` is refused ("Unable, tug stopping"), and a `PUSHM` is planned from where the tow will stop.

    Every push is a tug move: the aircraft turns only while rolling, pauses about 5 s at each reversal, and a push that would put it on a runway, a runway holding position or a taxiway it was not sent to is refused with the reason
  - *Pushback*, a push waiting on its stand: "Ignore ground conflicts (15 s)" starts the push now, and the bare "Push back" re-plans it from the stand.
  - *Pushback / Taxiing / Following*: "Hold position"
  - *Taxiing*: "Resume taxi" while the next uncleared hold-short on the route is a taxiway or spot bar. It sends a bare `RES`, which clears that one bar so the aircraft taxis through without stopping (the pilot says "continue taxi"); later bars stay armed. A runway bar is cleared with "Cross {rwy}" instead.
  - *Taxiing* and *Holding Short*: "Hold short of…" opens a ladder of the route from the aircraft to where it ends, headed by the route (`route S T V W4 · RWY 30`, or `route B W · spot 5` for a route to a spot) with a dimmed line for the aircraft under it ("UAL455 · now, taxiing on D", "now, holding short of 28R on B"; without a known taxiway just "now, taxiing").

    Then one stop per hold-short along the rest of the route, nearest first: a bar mark (two amber lines for a runway, teal solid-over-dashed lines for a taxiway), a TW or RW badge, the name, where it is ("crossing on S", "before turning onto T", "at W4, end of route" for a taxiway stop), the distance along the route to the nearest 50 ft ("~1,500 ft") and the command the stop sends.

    A taxiway the route turns onto is a stop too, once, at the first turn onto it ("before turning onto T", or "crossing on S" when the route meets it earlier); the taxiway the aircraft is on gives none. On `S T U W W1 30` the ladder offers Hold short of T and U.

    The last row is dimmed and cannot be chosen: where the route ends ("Runway 30 · route ends here", "Spot 5 · route ends here", "Gate B22 · route ends here", "Helipad H1 · route ends here"). A taxi to a runway already ends holding short of it, so that runway is the last row and not a stop; runways crossed earlier keep their stops. A bar the aircraft stands on is not a stop. The command is hidden when the route has no stop (no taxi route, no bar before where it ends).

    A taxiway the route crosses on more than one taxiway gets one stop per crossing, sending the located `HS X@A` form. A runway gets one stop: named by the room's active end of it; with neither or both ends active, by the end on that side for a crossing at a runway end ("30"), else by both ends ("12/30", sending the lower-numbered end). While the aircraft is holding short, the ladder starts after the bar it is held at and never offers that bar.

    "Follow…" and "Give way to…" flyouts listing the other ground aircraft. A row shows the callsign with the type beside it, the state under it (`pushing back · gate 24`, `waiting to push · gate 24`, `taxiing on W · ahead`, `holding short of 30 at W3 · behind`; "ahead" is within 90° of the aircraft's heading), the distance in feet (to the nearest 50 ft under 1,000, else 100) and the command it sends.

    "Give way to…" is headed **Nearest first**: one list, nearest first, each row marked ▶ (moving) or ■ (parked). Eight rows show; **Show n more** shows the rest in place and stays open until you choose **Show fewer** or the flyout closes.

    "Follow…" opens with a filter box: type part of a callsign or type to narrow the list, press Down to move into it (Down and Up skip rows the filter hides) and Enter to send the top match, or the highlighted row. With no match, Enter sends `FOLLOWG` with the first word you typed, as the hint line says. The list scrolls under **Moving** and **Parked or holding** titles, the current one staying at the top.

    An open strip flyout stays current: once a second the list follows the ground traffic (and, for "Hold short of…", the route). While the pointer is outside the flyout, aircraft join and leave and the order follows distance.

    While the pointer is over it the order holds so a row does not move under you: an aircraft that leaves stays as a dimmed row reading "gone" that cannot be chosen, and a new aircraft joins at the bottom with a teal left edge until the pointer leaves, when the list catches up.

    In "Hold short of…" a stop the route has passed or left reads "gone" the same way and a new stop joins at the bottom. "Give way to…" and "Hold short of…" put the keyboard on the first row when they open, and the keyboard skips a gone row (and the "Hold short of…" aircraft and destination rows).

    If the row you reached with the keyboard leaves, the keyboard moves to the row now at that place (in "Follow…" the next row the filter shows, and the filter box when none is left; in "Give way to…" **Show n more** when only hidden rows remain).

    Pointing at a "Hold short of…" stop, or moving the keyboard to it, boxes that bar on the ground view and draws your aircraft's route to it solid, without ringing an aircraft; a stop at the very start of the route boxes the bar with no route line. Leaving the stop falls back to the keyboard's stop, and closing the flyout or the menu clears it. The same ladder fills All commands, without the live refill.

    Pointing at a row, or moving the keyboard to it, highlights that aircraft on the ground view with a ring (and lights its datablock on the radar) and draws a preview on the ground view: your aircraft's route solid, the row aircraft's route dashed and, for "Give way to…", an amber ring where the two routes meet. A "Give way to…" row whose aircraft is not predicted to meet your aircraft's route says "no conflict predicted" under its state (shown only while your aircraft has a taxi route).

    The preview follows the traffic as the open flyout refreshes. Leaving the row falls back to the keyboard's row, and closing the flyout or the menu clears the ring and the preview.

    With no other aircraft on the ground, the icons stay in the strip but do nothing and the header line says why, the flyouts read "No other aircraft on the ground.", and under All commands the entries are disabled with the reason beside them ("Follow… · no other aircraft on the ground"). "Give way to…" leaves out live-traffic aircraft on the surface
  - *Holding In Position*: "Hold short of…" (when the aircraft has a route), "Resume taxi" (when the aircraft is actually held — `RES` only lifts a `HOLD`/`GIVEWAY` directive, and this phase is also where a `WARPG` or a completed taxi to a spot leaves an aircraft that is free to move), plus the same "Follow…" and "Give way to…" submenus
  - *Holding Short*: "Resume taxi", "Cross {rwy}", "Hold short of…" (the ladder above, from after the bar the aircraft is held at), and under **Runway** "Line up and wait" and "Cleared for takeoff" — all for the runway the aircraft is holding short of
  - *Holding After Exit / Holding After Pushback*: "Resume taxi" (when the aircraft is held), "Hold short of…" (when the aircraft has a route), "Follow…" submenu ("Give way to…" when a route exists). *Holding After Pushback* — where a completed push leaves the aircraft — also carries the same "Push back" / "Push back, face {taxiway}" / "Push back to…" / "Push route…" items as *At Parking*, so an aircraft resting where a push left it can be repositioned without taxiing first.

    Its "Push back to…" targets are planned from where it stands, and a target that would leave it where it already is (such as the spot it is sitting on) is not offered
  - *Lined Up*: under **Runway**, "Cleared for takeoff", "Cancel takeoff clearance"
  - *On the ground (most phases)*: "Taxi to runway" flyout (below), "Preset taxi route" listing per-airport SOP routes when applicable (a flyout, below), both in the ground block beside "Hold position" and "Hold short of…", and "Draw taxi route…"
  - *Taxi to runway*: the quick-command strip's Taxi to runway and All commands › Taxi to runway open the same flyout, with one tab per runway end of the airport. The first tabs are the aircraft's assigned runway ("30 assigned") and the room's active departure runways ("28L departure"); the rest follow by runway number, labelled with the bare end ("28R"). The assigned and departure runways are searched when the flyout opens.

    Any other runway is searched the first time you choose one of its tabs: both of that runway's tabs show a small spinner and the panel reads "Finding runway entries…" until the rows appear. A runway end with no entry is dimmed with "none" and its panel reads "No runway entry found"; a tab whose search failed stays "none" when you arrow onto it or reopen the flyout on it, and clicking it, or pressing Enter while it is selected, searches again.

    The focus starts on the first row, so Enter right after opening sends it. Up and Down (or Tab and Shift+Tab) move between the rows, and Left and Right change tab and focus its first row; the tabs themselves are for the mouse (Enter on a selected tab whose search failed searches it again).

    Pointing at a row, or moving to it with the keyboard, previews its route; choosing another tab or closing the flyout clears the preview. A tab list wider than the flyout wraps to a second row, and a tall tab scrolls below the tabs.

    A tab lists the runway end's entries, each as a title line and its variants under it. The entries run full-length first, then every intersection long enough for the aircraft's type to take off from, most runway left first; the full-length entry and the nearest usable one are bold.

    A title gives the taxiway ("At W3"), why it is offered, the runway remaining as "~7,750 ft avail" (rounded down to 50 ft), the route's taxiways ("via TE U W3") and the distance. Under it, each variant is a row with its name over the whole command, wrapped rather than cut: For departure, then Hold short of runway after a separator, with crossing variants when the route crosses another runway.

    The presets that end at that runway end follow its entries, as rows of the same look. A route that only reaches a bar over the runway's own centreline, a bar at the far end of the runway or one on runway pavement only is never offered, and neither is the hold short the aircraft is standing at.
  - *Takeoff*: under **Runway**, "Cancel takeoff clearance"
  - *Final Approach*: under **Runway**, "Cleared to land {rwy}", "Low approach {rwy}", "Go around {rwy}", "Cancel landing clearance"; for **VFR** aircraft also "Touch and go {rwy}", "Stop and go {rwy}", "Cleared for the option {rwy}" (these option clearances are hidden for IFR aircraft) — runway shown in label when assigned
  - *Landing / Runway Exit*: under **Runway**, "Exit left", "Exit right" (fixed-wing only), each opening the named exits ahead on that side with their distances, the planned exit marked, and the pilot's-choice row last; the same two entries appear on final once the aircraft is within 5 nm of the threshold, with the list as a forecast and an "Exit at" box for exits of the runway on that side. Once a `TAXI` has stored a route on the rollout, "Give way to…" is offered too.
  - *With a different on-ground aircraft selected*: direct "Follow {clicked}" and "Give way to {clicked}" items, each shown only when the selected aircraft can take it and then replacing the clicked aircraft's own "Follow…" or "Give way to…" submenu, appear under a **For {selected} (selected)** heading at the top of the menu, issued to the **selected** aircraft — pick the traffic by right-clicking it instead of hunting a long submenu; "Behind {clicked}, then taxi…" sits under "Give way to {clicked}" (see [Behind traffic, then taxi](#behind-then-taxi)); a line under the heading says what the clicked aircraft is doing, how far ahead or behind, and whether it is on the selected aircraft's taxi route

**Auto-delete on hold-short.** For busy tower / local scenarios where landing aircraft pile up at the post-runway hold-short, type `ONHS DEL` against the landing aircraft. The auto-delete fires the moment the aircraft transitions into the *Holding After Exit* phase (i.e., it has rolled out, taken the runway exit, and stopped at the next intersecting taxiway).

The pilot calls "clear of runway" only once stopped, a few seconds after the delete fires on entering that phase, so the delete normally removes the aircraft first. While the auto-delete is armed, the radar / Tower Cab datablock shows a trailing `*` on the callsign. Issue `NODEL` to cancel — that strips every queued delete and also re-arms `AutoDeleteExempt` so scenario-level auto-delete will leave the aircraft alone too.

**Auto-delete after a runway crossing.** An arrival that vacated between two parallels (e.g. SFO 19L exit G) still has to cross the parallel before it is out of the way, so `ONHS DEL` fires too early.

Chain the delete onto the crossing instead — `CROSS 19R; DEL` — and the aircraft crosses and then removes itself once it is clear of the far side, with no taxi clearance to invent. It works the same whether the aircraft is already stopped at the hold bars or still taxiing toward them, and `NODEL` cancels it just like `ONHS DEL`.

**Pattern changes on the go.** `OTG` ("on the go") is a condition prefix like `ONHS`: `OTG MLT 28L` against an aircraft on final for 28R lets it fly the option it was cleared for and then, once it is climbing out again after the touch-and-go (or after a go-around), makes left traffic for 28L.

**Climb-out instructions for IFR.** Given `OTG FH 270, CM 30`, an IFR aircraft that goes around, on your `GA` or on its own, flies that heading and altitude in place of the published missed approach, turning at the missed approach point or 400 ft above the field, whichever is later (on a visual approach, at the runway threshold or 400 ft, whichever is later).

A second `GA` with no heading or circuit keeps it, as it keeps an altitude you gave with a plain `CM` or `DM` since the go-around began, and an `OTG` given during the go-around applies to it.

Of an altitude given with `GA` and one given with `OTG`, the one you gave later is flown, even if a delay let the other take effect last; the heading stays the `OTG` one.

A `GA` with its own heading, runway heading or circuit drops the instruction and warns you. A later `CLAND`, `CLANDF` or `LAHSO` drops any `OTG` instruction, on VFR traffic too. A later approach clearance drops the `OTG` headings, altitudes and directs given before it. VFR aircraft and IFR closed traffic do not fly the instruction on a go-around; it waits for the climb-out after it. The full rules are in [COMMANDS.md](COMMANDS.md#low-approach-by-ifr-traffic).

Any command can follow `OTG`. The option clearances take the same modifier directly — `COPT MLT 28L`, `TG MLT 28L 15`, `SG MRT 28R`, `LA MLT 28L` — flying the clearance on the current runway and then the named runway's pattern. A runway given before the modifier (`TG 28L`) must be the one the aircraft is established for; another is refused, as `CLAND 30` is, so change the runway with `MLT`/`MRT 30` first. `LA` also takes a leading altitude (`LA 006 MLT 28L`, 600 ft) for a restricted low approach; see the `LA` row in the command reference.

`MLT`/`MRT` to a departure on the ground before its takeoff clearance is refused; give `CTO MLT 28L`. `CTO, MLT 28L` is flown as that.

**CTO with a direct.** `CTO, DCTF SUNOL` (or `CTO, DCT A B C`) clears the aircraft for takeoff and flies the direct at the departure turn, the height a `CTO DCT SUNOL` turns at: IFR 400 ft above the field; VFR past the departure end and within 300 ft of pattern altitude. The queued direct shows "after the departure turn". A circuit departure (`MRC`/`MLC`/`MRD`/`MLD`) with a direct flies the exit and then the direct. `CTO, TLDCT SUNOL` and `CTO, TRDCT SUNOL` clear the aircraft exactly as `CTO TLDCT SUNOL` / `CTO TRDCT SUNOL` do, turning left or right direct to the fix after departure; beside a circuit departure the turn direct flies after the exit, and beside a clearance that already assigns a heading, runway heading, a direct or closed traffic it is refused.

Closed traffic or any other assigned departure with a direct is refused (`unable force direct SUNOL: the takeoff clearance already assigns a right closed traffic`), as is `CTO, FH E`. If the takeoff is cancelled, rejected, or a helicopter is cancelled into a hover first, the direct is dropped and the terminal shows `{callsign} {source}: unable — no longer cleared for takeoff — rest of transmission discarded: {rest}`.

A runway change issued while the aircraft is already on a pattern leg of the neighbouring runway transitions leg to leg — from the upwind it keeps climbing straight ahead and turns crosswind only past both departure ends; from a parallel runway's downwind, however widely spaced, it crosses over at midfield — instead of cutting across the field the moment the command lands.

**Pattern compression.** A traffic pattern whose normal size would take it across another active runway (its pavement, or the runway's extended centerline for 1 NM past each end) is flown narrower on its own, at slower speeds (downwind no faster than Vref + 20, base Vref + 10, the climb off the runway held to the same cap) and a 25° bank. It is all or nothing: the pattern shrinks only if a flyable size clears every active runway, and never below the type's compressed floor. A speed you assigned that is above the compressed speed rules compression out, and a `PS` you gave is flown as told down to the compressed floor instead. An airport with no active runways set counts every runway. A runway that no pattern of any flyable size on that side could clear (such as 33 for 28R right traffic at KOAK) is part of the field's normal flow: it neither shrinks the pattern nor draws the pilot's crossing warning.

When no flyable size clears, the aircraft flies its normal pattern and says so once per pattern runway and side: in the RPO terminal as `N123 B738: pattern runway 28L crosses runway 30, tightest flyable 1.6 NM` (the narrowest size the type can fly), in solo mode as the pilot's call. The warning is voiced only for a circuit that is still ahead when it is due; a dropped one is owed by the next circuit on that runway and side. Parallel runways count as crossed too.

![Ground view zoomed in on SWA546 rolling out on runway 30 just after touchdown](docs/user-guide/img/just-landed.png)

**Expedite a runway exit ("without delay").** When you need a landed aircraft off the runway fast — to land or depart the next one — add `EXP` to its exit command (`ER EXP`, `ER W5 EXP`, `EL EXP`, `EXIT A3 EXP`), or type a bare `EXP` to one that is rolling out or already exiting.

The pilot takes the *earliest* reachable exit instead of the first comfortable one, braking harder (a max-effort rate, e.g. ~7.5 kts/s for a jet vs the normal firm 5, or 4.5 vs 4.0 for a light single) to make it, keeps the higher turn-off speed at a high-speed exit, and brakes at max effort to a stop at the hold-short. `EXP` combines with `NODEL` in any order. This reduces runway occupancy at the cost of a firmer rollout — the controller phrase is "exit … without delay".

**Changing a runway exit late.** You can reassign an exit right up until the aircraft starts turning off it — on final, during the rollout, and while it is still rolling down the centerline toward the exit it already picked. Send another `EL` / `ER` / `EXIT <taxiway>` and it rolls past the old one, adding power back so it does not crawl to the new exit.

Once it is actually turning — or close enough that it could no longer brake for a different exit — the pilot answers *"Unable, already turning off at D"* and stays where it is. Name a taxiway that is ahead but too close to brake for and you get *"unable B"*; name one that is not ahead of it at all and you get *"Unable, no B ahead"* — never a silent substitution, so a late change never quietly sends the aircraft somewhere you did not ask for.

**When the pilot can't make the exit.** A pilot brakes firmly for an exit you assign, never harder unless you add `EXP`. An exit that would need more is refused with *"unable W3"*: straight away if you send `EXIT W3` during the rollout, or as soon as the pilot knows when an exit read back on final drifts out of reach (a long float).

The aircraft then takes a later exit, and does not use W3 for the rest of that landing — a bare `EXP` does not bring it back; a new `EXIT W3` does, if it can still be made. If the aircraft ends up stopped on the runway with W3 still ahead, it may taxi forward to it.

**Exiting onto a crossing runway.** `EXIT 1L` (on the SFO 28R rollout) sends a lander off onto a runway that crosses the landing runway ahead. With no side standing it turns toward its ramp (left for the passenger terminals, right for the Signature FBO) and the pilot reads back *"left on runway one left"*. A side you type (`EL 1L`) is strict; one standing from an earlier `EL`/`ER` gives way to the side the runway goes.

The pilot refuses a runway it cannot take: too late to slow (*"unable runway one left"*), already behind, not crossing the landing runway, not enough room short of the next runway, or not going to the side you typed. The aircraft then takes an ordinary exit.

While the aircraft is on the runway it exited onto, holding there included, that runway counts as occupied: an arrival to it goes around and a departure from it is held. A departure from the runway it holds short of is not held for it.

It stops clear of 28R and short of 28L, holds for taxi instructions, and reports *clear of runway 28R on runway 1L*. `CROSS 28L` then takes it on across 28L, read back *"cross runway two eight left at runway one left"*. See [Command Reference](COMMANDS.md).

**Bare runway numbers.** `EXIT 4` or `EXIT 30` means that runway when the airport has no taxiway of that name and one such runway crosses ahead. If both 1L and 1R cross ahead, `EXIT 1` changes nothing and the pilot asks *"say again, runway one left or one right?"*; re-issue it with the side.

**Holding short after the exit.** While a lander is rolling out or exiting, `HS 28L` (alone, or as `EXIT D, HS 28L`) is accepted for any runway its exit path crosses. It taxis up and holds at that runway's bar, even with the parallel pull-up setting off, and reads back *"hold short of runway two eight left"*. A later `EXIT` keeps the hold-short, and `CROSS 28L` clears it.

**Turning onto the hold-short runway after `LAHSO`.** `EXIT 1L` (or `EL 1L`/`ER 1L`) to a lander holding short of 1L clears it to turn onto 1L, not to cross it. Stopped, the hold ends and it turns, reading back *"left on runway one left"*. Still rolling, it takes the turn if it can make it at the normal exit speed, else says *"unable runway one left"* and keeps holding short.

Every other exit is still limited by the hold-short point, and crossing 1L still takes `CROSS`: a `TAXI` across 1L given after `EXIT 1L` waits for it.

**Taxiing while the aircraft is still rolling out.** `TAXI` and `TAXIAUTO` work on the landing rollout, so you need not wait for "clear of the runway". The aircraft takes the exit the route implies (the first taxiway you name, or for `TAXIAUTO` the first exit it can make, on either side) and rolls from it into the route without stopping.

The pilot reads the exit back first: "exit right at J, taxi to runway 30 via C B W W1". The route shows on the strip, in the status "via" text and on the route overlay as soon as the pilot reads it back, and `CROSS` already applies to its next runway.

Add `EXP` (`TAXI J C B EXP`, `TAXIAUTO 30 EXP`) to exit and taxi without delay: the pilot picks from the exits the expedite braking limit makes, and then taxis the route expedited.

When the first taxiway you name is not on the runway, the aircraft tries the exits it can make nearest first, those on the side of an `EL`/`ER` you already gave first, then those on the side of the route.

A bare `EL`/`ER` on the side of the exit the `TAXI` implied, given while the route waits, confirms that exit; an exit naming another taxiway cancels the stored route. `GIVEWAY` works once the route is stored: it waits without slowing or stopping the aircraft on the runway and takes effect when the aircraft is taxiing.

If the exit is too close to make you get *"unable {taxiway}."*, and if it is already behind the aircraft *"Unable, no {taxiway} ahead"*. A `TAXI` whose first taxiway is not on the runway is joined from the first makeable exit that leads straight to it; if none does, the pilot says "unable" to that taxiway. A route that only runs along the landing runway is refused.

With scenario auto-cross on (All runways, or Inactive runways only for the runways outside the active list), the route's runway crossings are cleared, the landing runway's own re-crossing among them (for example OAK 28R's left exit, which crosses 28L); an `HS` of a runway still holds the aircraft. A go-around, an exit the pilot gives up, a different exit instruction, or the aircraft stopping with no exit ahead cancels the stored route; `CROSS` is then refused until you issue a new `TAXI`.

**Taxiing from where the aircraft already is.** A `TAXI` clearance need not name the taxiway the aircraft currently occupies — issue just the continuation (`TAXI W` to an aircraft sitting on W5, `TAXI E RWY 28R` to one on C) and the current taxiway is added to the route automatically when it joins the first cleared taxiway directly or lies straight over a runway from it (`TAXI F` from D at Oakland reads as `TAXI D F`).

No warning names the taxiway it is on. A `TAXI` issued just after a runway exit also clears it past the bar it leaves that runway by; a later crossing, even over that bar, needs `CROSS`, and `HS`/`CROSS` then mean the way back. A route that turns straight back across the runway before the nose reaches that hold line crosses at once, and the response names the crossing. See [Command Reference](COMMANDS.md) for the across-a-runway exception.

The Ground view's `HS` preview, crossing variants and "Hold short of…" ladder go by the way back too. A drawn route that leaves a runway over a hold line and later crosses back over it holds there only on the way back.

**Where an open-ended taxi stops.** A `TAXI` clearance that ends on a taxiway with no destination and no turn hint (e.g. `TAXI C D`) taxis to where the route meets that final taxiway and **holds short of it**, not in the intersection — the clearance gave no onward direction, so the aircraft doesn't commit down the taxiway in a guessed direction. A bare `TAXI B` to an aircraft on C does the same: it stays on C and holds short of B.

The echo tells you where it will hold (`[holding short of D: route ends at D, no destination given]`); continue it with a follow-up `TAXI`, a destination (`RWY 28R`, `@GA1`), or a turn hint on the last taxiway (`TAXI C >D`). `RES` and `CROSS` don't release this hold (where the route ends at a runway's bar, `CROSS` of that runway does, taking the aircraft across; `RES` is still refused). The same goes for a `TAXI` with no destination that starts on a runway's holding position, or from an aircraft rolling toward it: it holds short of that runway, reads back "taxi via H, hold short of runway 19R" and does not cross until you give `CROSS`. An aircraft rolling too fast to stop short of it answers `Unable to hold short of D, stopping` and brakes hard.

A hold short given while the aircraft is crossing a runway that the crossing hands over already inside the firm stopping distance is answered once, right after the crossing, with "unable to hold short of delta, stopping" (a runway is named by the end the pilot was given), and the aircraft brakes to the stop it can make.

A `TAXI` re-issued to a rolling aircraft whose first taxiway or spot hold short is already inside the firm stopping distance draws no radio call: the aircraft brakes firmly, stops past the bar and reports "holding position on B" at rest, while a runway bar keeps the stop at the marking. A taxiway hold short that a firm stop can still make before the aircraft enters that taxiway's wingtip clearance is not unable: the aircraft reads it back normally and brakes firmly to the stop it can make, possibly past the usual set-back point.

An aircraft that comes to rest past the hold-short point reports "holding position on B" after an unable call, or "unable to hold short of A, holding position on C" when none was made, never "holding short". At a runway bar the report adds the runway it is not clear of ("holding position on B, not clear of runway 28R"), and after a `TAXI` with no destination both lines end ", request further taxi". A scenario aircraft that stops beyond its preset-taxi stop still makes its ready-to-taxi call a little later, from where it stopped ("on taxiway C, with information Alpha, VFR to Livermore, ready to taxi").

**Taxiing along a runway across another.** Where two runways cross, a taxi along one holds short of the other at a holding position on the runway itself (SFO, along 1L across 28R) until you give `CROSS`. `HS` and auto-cross treat it as any other crossing; the ground view's menus do not offer these positions, so type the `HS`.

A clearance given to an aircraft standing on a runway that does not name that runway is read back without it ("taxi via E").

**Where a taxi across a runway stops.** When such a clearance crosses a runway on the way (KOAK `TAXI D F`, KCOS `TAXI A2 C2` where the airport declares it a crossing, or CMH `TAXI E4 F3`), the aircraft does not stop on the runway centreline: it ends on the far taxiway with the whole aircraft clear of the runway, its tail and nose both 10 ft past the far hold line.

The echo says so (`[holding short of 17R/35L at A2 — route ends on C2 clear of 17R/35L, no destination given]`, `crossing 17R/35L at A2 — …` once you `CROSS` it).

If the taxiway has no room to clear the runway (a T, a runway centreline or another runway's hold line comes first) the pilot refuses `Unable, no room on C2 to clear 17R/35L, request taxi instructions` and stays put. A destination, a further taxiway or `HS` of the runway keeps the route as you gave it.

Routes also never taxi **along** a runway you didn't name in the path — a clearance that can only reach its parking destination by dropping a contradictory taxiway does so with a warning, and one that can't resolve at all is rejected rather than routed over a runway.

**When a clearance leaves out a taxiway.** The aircraft never drives a movement-area taxiway you didn't clear to reach its destination. There are two exceptions: a gate's or spot's own short lead-in, up to 1,000 ft, and one of the airport's one-way ramp lanes when the one-way rules leave it the only way in or out (SFO `TAXI T A @B2` enters the Terminal 1 ramp on M1, because M2 is outbound only).

An implied lane is named in the readback and flagged `[M1 not in clearance]`; neither exception is ever implied past a runway holding position. When the first taxiway you clear is some way off across the ramp (pushed off B2 onto M5, `TAXI A`), the aircraft taxis the ramp to it on its own, up to 4,000 ft.

When the route you gave falls one taxiway short — `TAXI D @NEW1` to an aircraft on E, where C joins E to D, or `RWY 28R TAXI F C HS 33` from OAK gate OLD1, where B is the way to 28R — the aircraft taxis as far as the clearance goes and **holds short of the missing taxiway**. The echo names it (`[Holding short of C: route to @NEW1 needs C, not in clearance]`), and on arrival the pilot calls "holding short of C at E, request further taxi".

The hold comes before the missing taxiway is first driven. When your first taxiway can only be reached by turning back over one you did not clear, the `TAXI` is refused and the aircraft stays where it is (`Unable, route to F from D needs K, not in clearance`); naming the taxiway it is on first clears the turn, and an aircraft on a stand is not refused for this.

`RES` and `CROSS` don't move it on from there; issue a new `TAXI` that includes the missing taxiway (`TAXI C D @NEW1`). A hold that would land on a runway is moved back to that runway's holding position, and the echo then names the runway but still the missing taxiway (SFO `TAXI A2 @B1`: `[Holding short of runway 01L/19R: route to @B1 needs M1, not in clearance]`). When no hold can be placed at all, the `TAXI` is refused with the taxiway it needs (`Unable, route to G from E needs C, not in clearance`).

A `TAXI` that names only the taxiway the aircraft is already on (`TAXI B` on B, with at most `EXP`) gives it nowhere to go and is refused: `TAXI B rejected: already on B; give a destination or a further taxiway`. The aircraft stays where it is and the pilot says nothing.

A bare `TAXI B` to an aircraft holding short of B at the end of an open-ended taxi is refused the same way (`holding short of B: give a direction (>B or <B) or a destination`). In a room with an RPO, an aircraft holding short of a runway that gets a directed `TAXI` or a `TAXIAUTO` (`TAXI B C` from the 28L bar) is cleared across that runway by it at the bar it is holding at (the same runway at another bar is held short of), and the response and the pilot's readback name the crossing.

In a solo session, and from an AI controller, it clears nothing there: give `CROSS`.

A new `TAXI`, `TAXIAUTO` or `RTAXI` drops every `CROSS` not given with it (in the clearance itself or elsewhere in the same transmission), even one that has released a hold short while the aircraft has not yet moved. A crossing under way goes on.

A `CROSS` ahead of the `TAXI` in the same line, in any form (bare, several runways, with an `HS` or a taxiway), clears its runways on the new route; one the route does not cross is passed over with no message. An `HS` in the `TAXI` wins over it. An `HS` given inside the `CROSS` does not carry to the new route, so give it in the `TAXI`. `CROSS, TAXI B W RWY 30` reads back as one route: "runway 30, taxi via B, cross runway 28R, hold short of runway 28L".

A delayed or queued `TAXI` that carries a crossing adds a `[Deferred] cross 28R/10L` terminal line, and a scenario preset a `[Preset] cross 28R/10L` line. The readback stops at the first hold short that stops the aircraft, and says nothing past it.

**The readback is the clearance as issued.** The echo and the pilot name the taxiways you cleared (plus the one the aircraft is on, when the route drives it). Ramp taxilanes the route adds on the way to a stand, and the numbered runway-entry connector a runway clearance implies at the runway's approach end (W → W1 to runway 30 at OAK), are not named.

A numbered connector that joins the runway mid-length or at the far end is not implied: the aircraft still drives it, and the echo flags it like any taxiway you didn't clear (BZN `TAXI C RWY 12` via C3: `[taxiing via C3 — not in the route issued]`).

A runway the route only crosses is not named either: `TAXI D F` at OAK, where D and F meet only across runway 15/33, holds short of 15/33 on D and reads back without "on 33" (CMH `TAXI E4 F3`, which meets across 10L/28R through the runway's link edges, reads back `Taxi via E4 F3` with its hold short of 10L/28R at E4, never "on 10L" or "on 28R", and a `CROSS 10L` at E4's bar carries the aircraft onto F3).

**Two taxiways that do not connect.** When two taxiways you name in a row meet nowhere the aircraft may join them, the pilot refuses with `Unable, C3 and S2 do not connect, request taxi instructions` (SFO `TAXI C3 S2`) and stays where it is; issue a `TAXI` that names the taxiway between them.

A connector between two named taxiways is only ever a numbered stub or ramp lane, or a taxiway you cleared, never a lettered taxiway you did not clear, and it crosses an uncleared runway only straight across, never along or turning on it, so a scenario's scripted `TAXI` and `TAXIAUTO` get the same refusal.

Two taxiways that do meet but nowhere the aircraft can reach ahead are refused `Unable, no route from E onto W ahead, request taxi instructions` (with a note when the only junction is behind it, where it would have to turn around).

Two taxiways that face each other across a runway where one is a high-speed exit (KCOS A2 and C2 over 17R/35L) are refused the same way: name the runway between them (`TAXI A2 17R C2 C`), and the aircraft holds short of it on A2 and, once cleared, taxis along it onto C2.

An ARTCC's airport sidecar can declare such a pair a crossing, after which `TAXI A2 C2` holds short and crosses, if the aircraft's type can make the turn onto the second taxiway (the crossing goes straight over the runway on a path from one taxiway's line to the other's, and its sharpest corner is judged; a B738 onto C2 cannot and is refused `Unable, can't make the turn from A2 onto C2, request taxi instructions`; a C172 can); YAAT ships no such declaration.

Any other taxiway the route drives that you didn't clear is flagged: `[taxiing via T — not in the route issued]`. A ramp taxilane you name is driven, and from it the aircraft crosses the apron and rolls into the stand on the stand's heading — see [Command Reference](COMMANDS.md#taxi-to-a-stand-or-spot).

**A gate or spot with no taxiways named.** `TAXI $1` or `TAXI @B2` to an aircraft inside the ramp (at a gate, or pushed back) keeps it inside the ramp: it follows the ramp taxilanes, may cut once straight across the apron between them when that stays clear of other aircraft and occupied stands, and may take one one-way ramp lane (flagged as above). An aircraft stopped short of the spot or gate on its own lane and facing it (50 ft or more away) rolls straight onto it and reads back `Taxi to spot 2`; one not facing it is routed in through the ramp, or refused as below.

**A free stand by name prefix.** `TAXI A @B*` and `TAXIAUTO @SIG*` taxi the aircraft to one free stand whose name starts with the letters before the `*` (case-insensitive). Stands another aircraft holds, the stand the aircraft is parked on and the airport's non-gate parking markers are skipped, a stand that fits the aircraft's type is preferred, and the same aircraft and traffic always get the same stand. The readback names the stand picked, as if you had typed it. When no stand is free, or none matches, the command is refused in the terminal (`No free stand matching B* at this airport`); a bare `@*` is a usage error. `TTP` and `TAXIALL` do not take the form.

**The gate in the flight-plan remarks.** `TAXI … @GATE` and `TAXIAUTO @GATE` taxi the aircraft to the stand its flight-plan remarks name (`/V/ GATE E8, 28R` → E8; a bare `/V/ E8` counts too when the layout has a stand or helipad E8, and a `GATE` or `PARKING` remark wins over it), reading back exactly as `@E8` typed by hand; a real stand named GATE on the layout still takes the token. Remarks naming only a parking area (`/V/ PARKING SIGNATURE, 28R`) send the aircraft to a free stand in that area that fits its type (the whole area when none fits), the same stand each time; a typed `TAXI` reads back `taxi to SIGNATURE via C`, and `TAXIAUTO @GATE` reads back `taxi to SIGNATURE`; the picked stand is never read. When every stand in the area that fits is taken the command is not refused: the aircraft taxis to the area's ramp edge, on along the ramp lane until its tail is clear of the movement area, and stops there without going deeper into the ramp. On arriving at that hold it checks the area once more: a fitting stand that freed during the taxi is taken without a readback or a report, and the aircraft parks there. Otherwise it reports "holding on T421 at the SIGNATURE ramp, no parking available, request instructions" (no lane named when none fits). From that hold, `TAXI @GATE` or `RTAXI <lane>` keeps it there and the pilot repeats the report while the area is full; once a fitting stand is free (one freed after it reached the hold is not taken on its own) the same clearance taxis it there. With no gate or area in the remarks, or an area the airport does not define, the command is refused in the terminal (`No gate in SWA123's flight plan remarks; name the stand with @`) and the pilot says nothing. `TAXIALL @GATE` sends each parked aircraft to its own remark stand.

An arriving pilot's taxi-in call asks for the remarks' stand, or a free stand of the area they name, in solo and RPO rooms and with AI Ground, even outside its operator's usual parking. A stand that is taken, that no taxi route reaches or that is only an airport marker is passed over, and the pilot picks one of its own.

**Taxi to the gate by a route you name.** `TTP A B K` is `TAXI A B K @GATE`: the aircraft taxis along the taxiways you give to the stand in its flight-plan remarks, and the echo, log and readback show the full `TAXI`. It takes `HS`, `CROSS`, `NODEL` and `EXP` (`TTP A B HS 28L`). A bare `TTP`, or a path of hold shorts only, is refused: use `TAXIAUTO @GATE` to route automatically. `TTP` names no stand, so a stand token or `RWY` is refused too: use `TAXI … @{stand}` for another stand. A remarks gate or parking area resolves as for `TAXI … @GATE` above, including the refusal when the remarks name none.

**A new taxi clearance drops stored clearances and names them.** A `TAXI`, `TAXIAUTO`, `RTAXI` or `ATXI` to an aircraft holding a takeoff, line-up and wait or landing clearance drops it, and the response ends with a note such as `(dropped: takeoff clearance for 28R; landing clearance for 28R)`.

A taxi that changes the runway gets the runway-change warning instead of the takeoff or line-up part, and an aircraft already landed (rolling out, exiting, holding after the exit, or following or holding in position after it) has no landing clearance to drop. `PUSH`, `PUSHM`, `PUSHP` and `WARPG` name a dropped clearance the same way, as in `(dropped: takeoff clearance for 30)`.

**Changing the path, keeping the destination.** `RTAXI <path>` re-routes an aircraft that holds a taxi route to the same runway, stand or spot, so you type only the new path (`RTAXI B K A` instead of `TAXI B K A @B9`). It takes the `TAXI` arguments (`HS`, `CROSS`, `EXP`, `NODEL`) and the pilot reads it back exactly as the full `TAXI` would be read. A bare `TAXI` still means stop at the end of the path. The destination is kept; unstarted `CROSS` clearances, explicit hold shorts, `EXP` and queued ground commands are dropped, so restate the ones you still want. A crossing in progress is finished, and an aircraft held short of a runway the new route crosses stays held until `CROSS`. A takeoff or line-up clearance already given stays valid only when the new route reaches the same runway entry; otherwise a warning says it is void and must be re-issued. A stored landing clearance is dropped and named, as for `TAXI`. An aircraft held at the ramp edge of a full parking area keeps that area as its destination. Naming a different destination is refused (`RTAXI keeps runway 28L; use TAXI … to change the runway`), as is an aircraft with no taxi route, a route with no destination, or a finished taxi.

When the ramp alone doesn't reach the spot or gate, the TAXI is refused with `Unable, need a route to spot 1. To auto-route it: TAXIAUTO $1` — name the taxiways, or use `TAXIAUTO` to let the aircraft find its own way. From the movement area, the same `TAXI` auto-routes and flags every taxiway it drives that you didn't name. `TAXIAUTO` is never confined to the ramp and flags nothing.

**Starting from the middle of a taxiway.** A `TAXI` to an aircraft standing on a taxiway starts on that taxiway, heading whichever way its route goes. When the route lies behind it, an aircraft whose gear fits the taxiway's width turns around where it stands, and the ground view draws the turn: small props such as a C172 or C208 do.

Larger types, business jets and regional turboprops included, have no room for a full reversal (a route that leaves 135° or more off the way they face), and answer *"Unable, no room to turn around on C, request a route ahead"*: give them a route that continues ahead. A turn of less than 135° is a corner, which every type takes, and an aircraft held after a pushback or still being towed is never refused: it turns on the ramp it was pushed over.

An aircraft that is already rolling when the new route turns it around first brakes to pivot speed, and never past a runway hold line: it stops short of the line and turns there. When it has no room to turn on the pavement or to stop first, it stops, holds and gives the same *unable* call once.

Scenario taxis and `TAXIAUTO` are never refused: an aircraft that cannot turn around takes the route ahead instead, and turns around only when there is none.

**One-way ramp lanes and supers.** Some airports' one-way lanes apply by wake class: at SFO's Terminal 1 south ramp, aircraft enter on M1 and leave on M2, but a super uses M1 both ways and never M2. Routes the aircraft chooses follow these rules; a clearance you give that names a lane against its direction is flown as cleared, with a `Taxiing M2 against one-way direction` warning. At SFO M4 joins M1 at the NW end of the inbound span, so any route from M4 SE along M1 (to spot 1, or toward M3, A or B) runs against the lane and carries that warning. A typed `TAXI` shows its route warnings in brackets on its result line (`Taxi via … [Taxiing M1 against one-way direction]`). A `TAXI` or `TAXIAUTO` that comes from a scenario preset, a `WAIT` delay, a `;` chain behind another step or an AI controller answers no one, so each of its warnings (`Taxiing M1 against one-way direction`, `M1 not in clearance`, `stand FDX1 occupied by FDX440`) appears instead as an amber warning line with the callsign.

**Turn-direction hints.** Prefix a taxiway in a `TAXI` clearance with `>` (right) or `<` (left) to tell the aircraft which way to turn onto it — `TAXI >A B <C D` means right onto A, then B, left onto C, then D (no space between the glyph and the letter). On the first taxiway the hint picks the start direction relative to where the aircraft is pointed; on later taxiways it prefers the junction whose turn matches.

It is a preference, not a constraint: if only the other direction is reachable the aircraft still taxis there and the TAXI echo notes that the requested turn couldn't be made, and an unprefixed taxiway keeps the router's own pick. The same `>`/`<` glyphs mean *face*/*tail* in a `PUSH` command — they are turn hints only in `TAXI`.

**Cross and hold just past.** `TAXI <twy> CROSS <rwy>` with no taxiway named past the crossing (e.g. `TAXI G CROSS 28R`) sends the aircraft toward and across that runway, then holds it clear just past the far side awaiting further instructions.

The named runway sets the direction, so this works even when the taxiway crosses two runways — an aircraft that just exited the parallel 28L heads at 28R, not back across 28L. Add an onward taxiway, parking `@`, or spot `$` to keep it moving; a destination in the clearance (e.g. `RWY 30 TAXI G CROSS 28R`) makes `CROSS 28R` a plain crossing pre-clearance instead. A chained `; CROSS 28R` behind a `TAXI` (`TAXI B W 30; CROSS 28R`) is the same as `TAXI B W 30 CROSS 28R`: cleared with the route, no stop at the bar.

**Traffic beyond the crossing.** An aircraft cleared across a runway crosses even when traffic past the far holding position leaves too little room for it to clear the runway: it does not hold short for the far side. It goes ahead at speed and brakes onto its stop behind the traffic, on the runway if the room runs out.

An aircraft that traffic brings to rest on the runway says "Holding position, not clear of runway 28R, traffic ahead" about three seconds after it stops, once, and you get the warning "{callsign} stopped on RWY 28R behind traffic, blocking the runway" with it. A `GIVEWAY` does not stop an aircraft on the runway (it carries on across and gives way beyond it), so it does not silence that call; a `HOLD` does.

An aircraft giving way where its route and the traffic's meet, or where either has no route, keeps holding while the traffic stands still. After 30 s it says "holding for {callsign}, it appears stopped, request instructions", and asks again until answered, every 120 seconds, or 150 seconds after a `STBY`.

`RES` releases it, or a new `TAXI` replaces the hold; [AI Ground](#ai-controller-lines), where it is on, answers this call itself. If the traffic moves on, the request closes, and the pilot may call again should it stop again.

With no route for either aircraft it is never released by position or by time, only when the traffic is gone or airborne, on `RES` or `TAXI`, or once both have routes and the traffic has passed the meeting point.

A typed `BEHIND X PUSH`, `PUSHF`, `PUSHP` or `FOLLOWG` keeps the aircraft where it is until X has passed, along X's own route, the path the aircraft would drive; it goes at once when X's route never meets that path. It waits while X is parked, holding or pushing and the path gives no verdict, and a `FOLLOWG` also waits while its lead has no path to join yet or the aircraft stands ahead of the lead.

`HOLD` (Hold position) while an aircraft is crossing stops it where the braking takes it: a jet or turboprop at the taxi rate, a piston aircraft or helicopter more firmly, short of the near line when that is still possible, otherwise on the runway. The readback says "holding position on runway 28R" whenever any part of the aircraft is past the near line or the `HOLD` cannot stop it short of it, so the instructor knows it is occupying the runway.

**`HOLD` at a runway's hold line.** The newest instruction counts. `CROSS` of that runway ends the `HOLD` and the aircraft crosses at once; you need no `RES`. The same goes for an aircraft a `HOLD` stopped in its crossing. A `CROSS` of another runway leaves the `HOLD`, and a `GIVEWAY` is never ended by a `CROSS`.

A delayed `CROSS` you gave before the `HOLD` (`WAIT 30 CROSS 1L`) clears the crossing when it comes due but does not end the `HOLD`: `RES` starts the crossing. What counts is which you typed last, not which applies last.

A following aircraft told to `HOLD` has no route left: it can cross the runway it is held at, but a second runway (`CROSS 1L 1R`) is answered `unable, request taxi instructions`.

Until the crossing has begun, `HS 1L` takes a crossing of 1L back. `RES` does not release an aircraft at a runway you told it there to hold short of: it ends a `HOLD`, and the aircraft waits for your `CROSS`. The menus offer no **Resume taxi** there unless a `HOLD` stands.

**Clearing multiple crossings at once.** When a taxi route crosses two closely-spaced parallels (e.g. taxiway B across 28R/10L then 28L/10R at OAK), a single `CROSS 28R 28L` clears the crossing the aircraft is holding short of and pre-clears the next, so it taxis straight through without a second command.

Add a hold-short in the same clearance — `CROSS 28R HS 20` crosses 28R then holds short of taxiway 20. The command is all-or-nothing: every named runway must be an upcoming crossing on the route and none may be the assigned departure runway (use `CTO`/`LUAW` for that). `RES CROSS 28R 28L` does the same while also resuming a held taxi.

**Taking a crossing back.** `HS 28R` takes back every clearance across 28R that the aircraft has not used: on its taxi route, at the bar it has not yet left, on the landing rollout, and one given for later (`WAIT`, `WAITD`, `BEHIND`, `AT …` or a queued step), whose pending instruction is rewritten with the hold short and keeps the rest.

`HS 28R@E` takes back only the clearances at E. Once the aircraft has entered the runway it is refused. `HS` of the departure runway also ends a line-up or takeoff clearance that has not begun (below).

**Taking a line-up or takeoff clearance back.** `CTOC` cancels every line-up and takeoff clearance the aircraft has not begun to use, wherever it waits: given during the taxi, released at the bar, during a crossing, behind `WAIT`, `WAITD`, `BEHIND` or a condition, held for release, or in the pilot's reaction delay.

The answer names each one, such as "Cancel line up and wait (hold short, Runway 28R)" or "Cancel takeoff clearance (waiting: WAIT 30 CTO 28R)". Past V1 or airborne it is refused. By voice, "cancel line up and wait" does the same.

`HS` of the departure runway ends both too, before the line-up has begun, with a warning such as `Cancelled by the hold short: CTO 28R`; when the aircraft can no longer stop, it answers `Unable to hold short of runway 28R, stopping`.

`HS` also takes a crossing off a queued clearance. Held short of a taxiway with `CROSS 28R; CTO 28L` still waiting (held for release, say), `HS 28R` warns `Cancelled whole by the hold short: CROSS 28R`. The `CTO` stays queued, and when it comes due the pilot answers "unable, need to cross runway 28R".

`HOLD` ends a clearance released at the bar and not begun, and every `CTO`, `LUAW` and `RES` still waiting that you gave before it (`Cancelled by the hold: WAIT 30 CTO 28R`). A clearance given to an aircraft still taxiing stays, and `RES` goes on with it. A `LUAW` or `CTO` given after a `HOLD` ends the `HOLD`.

**After you take a clearance back (solo training).** Once `CTOC`, `HS` or `HOLD` has taken back a line-up or takeoff clearance, the simulated tower does not clear the aircraft again, neither does a release, and a VFR departure at a field with no tower does not go by itself. That lasts until your `RES`, `LUAW`, `CTO`, `CTOPP` or new taxi is carried out; a later `REL` or `CT` does not count.

At the departure runway's hold line `RES` is then accepted: it ends a `HOLD`, the response is `Resume, holding short of runway 28R`, the pilot reads back the hold short and the aircraft stays there. A lined-up aircraft is still refused `RES`; give it `CTO`. In an RPO room, or when you have taken nothing back, `RES` is refused there as usual.

In a line with several commands, only the clearance and what depends on it are cancelled.

**Taxiing and crossing without delay.** Write `EXP` last on `TAXI`, `TAXIAUTO` or `CROSS` (`TAXI B B5 EXP`, `TAXIAUTO 28R EXP`, `CROSS 28L 28R EXP`, or a bare `CROSS EXP` for the next crossing) and the pilot taxis or crosses without delay: a ×1.3 speed cap and a brisker acceleration (1.5 kt/s instead of 1.0). A Super or Heavy gets no increase (7110.65 §3-7-3.a). The pilot reads it back as "taxi via F, without delay, hold short of 01L/19R at F" or "cross runway 28R without delay".

A crossing's expedite belongs to that crossing: `CROSS 28L 28R EXP` expedites both, including the taxi between the runways, and ends once the aircraft is clear of 28R; a plain `CROSS` cancels it on the crossings it names.

**Departing from a taxiway hold short.** `CTO` or `LUAW` sent to an aircraft holding short of a taxiway (`TAXI D C HS E RWY 28R`, held short of E) taxis it onto that taxiway to the departure runway's hold line on it and lines it up there for an intersection departure, with the traffic and active runways the taxi would be judged against if you had typed it. The pilot reads it back with the intersection: "line up and wait runway 28R at echo", and a later `CTO` to that aircraft "cleared for takeoff runway 28R at echo". A bare `LUAW` needs a departure runway assigned; `LUAW 28R` names it. If an aircraft stands still on the taxiway between it and the runway, the pilot answers "unable, traffic on E" and stays where it is; send the clearance again once the taxiway is clear.

`CTO 33` (and `LUAW 33`; the runway is a 1-2 digit token with an optional L/C/R, there is no `RWY` keyword, and a heading is three digits, so `CTO 28 330` is runway 28, heading 330) departs a runway other than the assigned one from that taxiway when the taxiway reaches it without crossing another runway: the pilot reads back "cleared for takeoff runway 33 at K" and the runway becomes the assigned one. If reaching it needs a runway crossing, the pilot answers "unable, need to cross runway {rwy}, holding short of {taxiway}"; if the taxiway never reaches it, "confirm runway {x}? we're holding short of {taxiway} for {assigned}". Either way the aircraft stays held. Held short of a runway crossed on the way to the assigned runway, naming the runway held short of departs it from there (so does a bare `CTO` or `LUAW` when no runway is assigned), a bare `CTO` or `LUAW`, or one naming the assigned runway beyond, gets "unable, need to cross runway {rwy}", and any other runway gets the "confirm runway" question. Elsewhere (lined up, holding short of a runway, taxiing) a runway other than the aircraft's own gets "confirm runway {x}? we're {lined up on|holding short of|taxiing to} runway {reference}" and nothing changes.

`CROSS 28R` to an aircraft held short of a taxiway (say J) whose route never reaches 28R taxis it on along J across 28R and holds it past the far-side bar; the pilot reads back "cross runway 28R at J".

`CROSS 28R; CTO 28L` (or the one-block `CROSS 28R, CTO 28L`, 7110.65 3-9-10.e: allowed where an aircraft cannot cross and hold short before the departure runway) crosses and departs in one transmission: from a taxiway hold short the crossing rides along with the clearance's own taxi, and from a runway hold short it crosses first and then departs. A crossing the taxi cannot make is refused for the whole transmission.

`CROSS HS 20 EXP` with no runway is refused. `NORM`, `SPD`, `RNS`, `HOLD`, `HS`, `GIVEWAY`, or a `TAXI`, `TAXIAUTO`, `RES` or `CROSS` without `EXP` that sets the aircraft moving from a stop ends the expedite everywhere, crossings included; a bare `RES` to a rolling aircraft keeps it.

**Holding short of a specific crossing.** When a taxi route meets the same taxiway or runway more than once — a looping clearance like `TAXI C D J` at OAK, which starts at C and meets it again at the far end of J — a bare `HS C` binds the *first* crossing in route order, which may be right where the aircraft already sits.

Locate the hold-short with `@`: `HS C@J` means "hold short of C at its crossing with J" (same notation as the `28R@E` intersection-departure labels — the thing before the `@`, the location after). The aircraft taxis down J and holds at the C crossing there; `CROSS` releases it as usual. Runway targets work too — `HS 28R@J` holds at the 28R holding-position bar on J — and the form is accepted anywhere a hold-short target is (`TAXI … HS C@J`, standalone `HS C@J`, `RES … HS …`, `CROSS … HS …`).

**Tail over the runway, and clearing it.** When you hold an aircraft short of a taxiway whose hold line sits closer than the aircraft's own length past a runway it just crossed (e.g. `TAXI G B HS B` across SFO 01L/19R), it can't be both short of the taxiway and clear of the runway — so it stops at the taxiway line with its tail over the runway bars, the TAXI echo flags it'll be unable to clear the runway, and a terminal note warns the runway isn't clear.

To resolve it, issue `CLRWY` (alias `CLEARRWY`): the aircraft pulls forward just until it's clear of the runway and holds, and the warning clears. It enters the taxiway minimally rather than driving on to the next junction.

**Short crossovers between parallel runways.** A crossover (SFO K between 28R and 28L) can be shorter than the aircraft. An automatic runway exit skips one that is too short to stop with the nose short of the other runway's holding position marking and the tail clear of the first, if an exit that fits is reachable; if none fits, it takes the short one anyway. An explicit exit onto a short crossover, or a `CLRWY` there, stops with the nose short of the other runway's marking and the tail still inside the first runway's. The pilot says `holding short of runway 28L at K, not clear of runway 28R` and makes no taxi-in call, and the status line reads `holding short of 28L on K, not clear of 28R` (`On K, not clear of 28R` when a `CLRWY` finds the nose already past the other marking). The aircraft stays on the first runway for separation: a landing clearance onto it draws the stopped-traffic warning.

**Where the runway hold-short bars sit.** The ground view draws each runway's hold-short bars where the airport-design standard puts the hold line, not at a flat distance: the runway's separation comes from its authored value (a value more than 15 ft under the rule on a large runway is replaced by the rule, with a data warning in the log), else from its width, length, ILS category and elevation, and a taxiway that meets the runway at a shallow angle has its bar a little farther out so the whole painted line stays clear.

Bars on some runways (OAK 28R and 30) have moved from earlier versions, and an exit's high-speed or standard class follows how it turns off the runway, not where its bar stands. A route that starts at a runway's hold-short bar and leads away from the runway (an arrival taxiing off) is not held at that bar.
- **On empty space**: left-click to deselect the current aircraft

**Selecting vs. targeting.** Left-click selects the aircraft you're working. Right-clicking a *different* aircraft no longer changes the selection — it opens that aircraft's menu (and, when both are on the ground, the relative give-way / follow actions above), so you can keep one aircraft selected while pointing at others as traffic.

**Automatic ground yields.** When the simulator slows one ground aircraft for another — a converging path or an in-trail follow — the slowed aircraft's ground datablock shows a **→{callsign} (auto)** badge naming the traffic it is yielding to, so an automatic slowdown is never unexplained.

An aircraft that is still leaving a runway (exiting, crossing, or holding in position with any part over the pavement, or stopped with its tail inside the hold line) has right of way over taxiing traffic while it moves, and the taxiing aircraft stops for it unless it lies in the leaving aircraft's path.

Once it is held, it keeps that right only against traffic coming head-on into its way out; other taxiing aircraft pass when clear, brake to the stop ring, or stop at their own bar. A departing, landing or lined-up aircraft outranks both.

Two taxiing aircraft whose paths cross judge each other by the route each is about to drive, not by where its nose points, so an aircraft pointing at traffic its route turns away from does not stop for it.

When both would stop for each other, only one holds: the one with the other clearly dead ahead; else a `FOLLOWG` follower holds for the aircraft it follows; else the one with the lower claim to the runway (an aircraft on, crossing or leaving a runway generally goes first); else, when just one of them is a `FOLLOWG` follower, the other one; else the one farther from where their paths meet; else the one with the other on its right (callsign order as the last resort, and for a near head-on pair).

The same priorities pick who waits where two taxi routes merge: an aircraft too close and too fast to stop short of the merge goes first, and an aircraft crossing a runway clears it before giving way at a merge inside the runway's holding area.

Its right-click menu spells it out as **Yielding to** (converging) or **Following** (in trail). A give-way you issue yourself still takes precedence over the automatic one. The same badge appears on a pushback held on its stand for traffic already rolling past, and on a taxiing aircraft holding for a pushback whose tail is already in its lane.

A push or pull and an aircraft taxiing a route are judged by where each is going to sweep. If the two paths never come within wingtip clearance of each other, neither is held. If they do, one stops short of the shared area, and that can be the tug: an aircraft already in the area goes first, then one that cannot stop short of it. Failing those, a taxier on or crossing a runway goes, and otherwise a tow that has already moved goes ahead of the taxier.

A taxiing aircraft yields to a push or pull whose remaining path its turn would foul: it holds before the turn so the whole aircraft keeps its wingtip clearance (24.5 ft for larger types) from the tow and its path, and the tow carries on and finishes first. When the tow is resting at a named end spot and the turn cannot clear it, the pilot tells the RPO once, "UAL300 holding short of A, unable to pass traffic at spot 5A" ("holding on A" when already on A). A taxier held 60 s by a tow that stalls partway, by a plain push at rest with no end spot, or caught in a standoff with a tow that is itself held short of it, gets one amber notice, "UAL300 holding short of A, unable to pass traffic under tow off D4" ("... under tow" when the tow did not start at a stand); in a standoff both aircraft stay held until you act (move or re-route either).

When ground aircraft are stopped (0.5 kt or less) waiting for one another in a circle, you get one amber warning naming them, for example `UAL301 and UAL302 are blocking each other (UAL301 pushing, UAL302 taxiing): give UAL301 a TAXI`. With a push and an aircraft not under tow, the advice is a new `PUSH` while the push still waits on its stand, else a `TAXI`; otherwise, and with three or more aircraft, it is `move one of them`.

The warning is said once while the circle lasts and changes nothing the aircraft do. An aircraft waiting for one that is not waiting back gets none, nor does a stand-off already reported as `held short of … which waits at its gate`, or one held up by your own `HOLD` or `GIVEWAY`.

A taxiing aircraft slowed or stopped beside a parked or held aircraft shows it too, once the slowdown is more than a couple of knots under the speed the aircraft would otherwise taxi at.

**Departure-queue numbers.** A departure waiting for a runway shows the **runway and its place in line** on its ground datablock callsign — `UAL123 28R #1` for the aircraft next up, `28R #2`, `28R #3`, and so on for those behind it — so you can see at a glance which runway a clumped departure is waiting on and who goes next, even zoomed out.

A departure that is **not going full length** names the intersection it enters from: `UAL123 28R@E #1` at KOAK taxiway Echo, versus a plain `28R #1` at Bravo, which is full length. The Aircraft list Info column says the same thing in words — *"holding short 28R @ E (#1)"*, *"taxi to RWY 28R (#2)"* — instead of a bare *"taxi to runway"*.

The aircraft holding short at the front is #1; those bunched right behind it (within about 600 ft of the hold short) fill in #2, #3, in order of distance. Each hold-short intersection is its own line, so a runway fed from two intersections can show a #1 at each.

Once the front aircraft is told to line up and wait it leaves the line and the next aircraft becomes #1. A lone departure first in line still shows **#1**. An aircraft told to `FOLLOWG` another bound for the same hold short joins its leader's line at any distance from the bar, ranked by its own distance to it, and moves up when the leader lines up.

**Runway-end click target:** When an aircraft is selected and the YAAT layout (GND) is shown, a small amber dot appears at every runway threshold; with the layout hidden there is no dot, and a click there is not a runway-end click.

Left-click (or right-click) a dot, or the threshold marker that shows the `RWY 28L` hover label, to open the point menu, with the same icon strip, of that runway end's full-length hold short, so you don't have to hunt for the right hold-short node. If the selected aircraft can't reach a full-length hold short, the menu opens at the nearest hold short of the runway it can reach. The title names the hold short, such as `UAL238 · B738 → HS 30 at W3`.

In that menu, "Taxi here" routes to that runway end and offers the RWY (taxi onto the runway end), HS (hold short), and progressive crossing variants; "Custom taxi…" is pre-filled with `RWY {end} TAXI`; then "Warp here" and "Draw taxi route…" from that hold short.

**Following on the ground.** `FOLLOWG SWA123` is checked when you issue it: the aircraft must be able to join SWA123's taxi path, meaning the taxiways SWA123 has just driven, the one it is on, and the rest of its route.

When no taxi route reaches that path, the command is refused with *"unable, no taxi route to SWA123's route"*. When the aircraft already stands on SWA123's route ahead of it, where following would mean taxiing into it, it is refused with *"unable, ahead of SWA123 on its route — issue HOLD, GIVEWAY or TAXI first"*. The same check runs when the follow is armed at a runway hold-short.

A leader still pushing back or parked on its stand, or not yet on a taxiway, has no path to check, so the follow is accepted; the follower holds in position until the leader taxis.

Once following, the aircraft taxis along the taxiways, never across the grass. It takes the taxiways to the leader's path and, where it joins it ahead of the leader or before the leader has passed, stops short of the junction and gives way until the leader's tail is past; then it falls in behind and follows the leader's own taxiways, turning where the leader turned.

It keeps a nose-to-tail gap behind the leader: about 100 ft behind a small or propeller aircraft, 150 ft behind a large jet, 250 ft behind a heavy, plus 100 ft for a small follower behind a jet. Its assigned taxi route stays in place but is not what it drives.

It stops at every runway hold-short it has no crossing clearance of its own for: the leader's crossing does not carry over, so give it a `CROSS` (`FOLLOWG SWA123; CROSS 28R`). When **Aircraft cross runways automatically** covers the runway, it crosses without one, unless you gave it an `HS` of that runway. It never stops at a taxiway hold-short the leader was given; it stops behind the leader instead. `HS` to a follower is a limit on the follow: a taxiway or spot `HS` stops it there ("Holding Short") and `RES` lets the follow carry on with no new `FOLLOWG`, while a bare `RES` before it gets there answers that the hold stays until the aircraft holds there. A runway `HS` takes back its crossing clearance for that runway, automatic crossing included, so give a new `CROSS`. You can give it for any runway of the airport, whether or not the leader's way leads there yet. It stays through a `HOLD`, a leader that is gone and another `FOLLOWG` of the same leader. An `HS` you gave on its taxi route or its landing exit, or while it held with no one to follow, goes along with the `FOLLOWG` too. It ends with a `CROSS` or `RES` naming that runway, a new `TAXI`, `TAXIAUTO` or `RTAXI`, a push, parking, a line-up or takeoff clearance, the takeoff, or a `FOLLOWG` of another aircraft, whose answer names it: `Follow UAL2, hold short of runway 1R ended`. Inside braking distance it answers `Unable to hold short of runway 28R, stopping`, and past the hold line `Already entered RWY 28R; use HOLD or issue a new TAXI`. A taxiway or spot on neither its follow route nor its taxi route, and a runway the airport does not have, answer `No match for HS B in follow route or taxi route`. The aircraft menu offers Hold short of… to a following aircraft. Leaving a runway, it does not stop at that runway's hold-short on the way off.

When its route merges head-on with the leader's, it stops short of the merge and waits for the leader to pass. Cleared across a runway with the merge beyond it, it holds at the bar for the leader instead (past the runway if it fits there) and says "Holding short of runway 28R, waiting for the traffic to pass" (the RPO terminal names the leader) when the wait is for the leader to pass, not just to clear its tail; it goes once the leader is ahead.

Behind a leader waiting at a runway's departure bar, a follower with no departure runway of its own holds at that bar as a departure hold, not a crossing; once the leader rolls, it taxis on to the bar. A follower assigned its own departure runway (`RWY`, or a route to one) holds at that runway's bar instead.

If the leader is deleted or departs, the follower never stops on a runway: on one, or inside its hold line, it taxis clear past the hold line, brakes to a stop on the taxiway, and holds in position; elsewhere it brakes to a stop where it is.

If the way back onto its assigned route would enter a runway, or the clearing route runs out with its tail still over the runway it was leaving, it holds in position and says so once: "Lost sight of traffic, holding position, request taxi instructions" (the RPO terminal names the leader), or "Holding short of runway 28R, not clear of runway 28L" when another runway lies ahead, else "Holding position, not clear of runway 28L".

It says nothing when it has no assigned route left to lose. Give it a new `TAXI`, `CLRWY` or `FOLLOWG` to move it on.

**Draw taxi route mode:** Right-click a node or aircraft and select "Draw taxi route…" to enter draw mode. The aircraft's menu offers it on the Radar and in the Aircraft list too: picking it there switches to the Ground view (or brings its window forward) and starts drawing on it.

Click nodes to add waypoints — the route is computed via A* between consecutive waypoints. Hover shows a dashed preview. Right-click to finish. Backspace undoes the last waypoint, Escape cancels. The aircraft taxis **exactly the route you drew** — it commits the full path, so it won't substitute a parallel taxiway between your waypoints.

If you end the route inside a parking stand or spot, the aircraft taxis in and parks there. The finish menu shows a readable taxiway summary (e.g. `TAXI W V T @8B`) with the usual hold-short / runway-crossing variants.

**Copy to command input** drops the same readable command into the command bar so you can tweak it before sending — clean taxiway names pinned to your endpoint (a trailing `#node` when the route stops on open taxiway, or the `@parking` / `$spot` stand), so it still taxis exactly what you drew.

**Push route mode:** With an aircraft at a stand or resting after a push selected, right-click it (or a ramp node) and select "Push route…" to build a multi-point tug move (from the Radar or the Aircraft list, the same item switches to the Ground view first).

Click each ramp point in order — a spot, a gate or any node — and the overlay draws the path the tug will actually drive from the first point on, coloured by leg: one colour where it pushes the aircraft tail-first, another where it pulls it nose-first, with a dot at every point where it stops and reverses.

The preview is planned by the same code the simulator runs, so what you see is what it flies, and a leg that cannot be flown (onto a runway, across a runway holding position, along a taxiway you did not name, or a point out of a tug's reach) shows the refusal instead of a path; undo the point with Backspace.

**Shift+click** places a marked point exactly where you click, even on top of a node, and **Shift+drag** places one facing the way you dragged, showing the point and an arrow to the cursor while you drag (only the last point keeps its facing: adding another point after it clears it); it is sent as `~lat/lon[/facing]`.

**Drag any point's marker** (not the start) to move it: a marked point goes where you release it and keeps its facing, while a spot, gate or node snaps to the nearest node; the route re-plans on release, and a click on a marker without dragging does nothing.

**Right-click an earlier point's marker** to choose how the tug moves on the leg ending there — Push, Pull, or Let the planner choose — and the marker is labelled PUSH or PULL; the command carries it as `/PUSH` or `/PULL`.

Right-clicking the last point's marker opens the same menu with **Send route** at the top. Right-click a new point (or Shift+right-click) to add it and send: one point sends a plain `PUSH` to it (`PUSH $7A`, `PUSH @B12`, `PUSH #1926`, `PUSH $7A/PULL`), two or more send `PUSHM`; Escape cancels. On an aircraft already under tow (Pushing back) one point sends `PUSHM` too, since `PUSH` is refused mid-tow: the tug re-plans from where it is to that point.

**Push past a point.** `PUSHP A G N` (typed, from a parked aircraft, one holding after a pushback or one stopped on a taxiway, a taxiway hold short included) pushes the aircraft onto taxiway A and on along it until the whole aircraft is past G, then stops facing north: the taxiway, the point (a crossing taxiway, `$spot`, `@gate` or `#node`) and the facing, in that order. The facing takes `N`, `FACE N`, `TAIL S`, `>N` or `<S` with a cardinal, and lines up along whichever way A runs.

The tow follows A's bends in straight legs and ends lined up with its centreline.

It takes no `/PUSH`, `/PULL` or forced form. Once under way it is not changed by another `PUSH` (`Unable, a push past a point cannot change a tow under way — PUSHM re-plans it, or TAXI out`) or a `PUSH FACE`/`TAIL` (`Unable, a push past a point keeps its plan — PUSHM re-plans it, or TAXI out`).

**Push a taxiing aircraft back.** To move an aircraft back along the taxiway it is on, say to clear two that met head-on, give it `HOLD`, wait until it has stopped, then `PUSHP` with its own taxiway, a point behind it and the way it faces now. A rolling aircraft answers `Unable, still taxiing; HOLD first`; one holding short of or over a runway, lined up or following answers `Unable, cannot push from here`. From a taxiway hold short no `HOLD` is needed.

A crew already on the taxiway reads back `push back on A, past G, face north`.

The tug is there at once. The push ends the hold and the taxi route, and the answer ends `(taxi route cleared)`. A takeoff, line-up or landing clearance it was holding ends too and is named, as in `(dropped: takeoff clearance for 28R)`. A refused push changes nothing. `PUSH` and `PUSHM` still need a parked aircraft or one holding after a pushback.

Before you push it, hold the other aircraft too and look at who is behind the one you push: with an aircraft closed up there the push can answer `Unable, SKW3398 is close behind`, or stop short of it with `(holds short of SKW3398)`. When the push is done, give a new `TAXI` with the runway.

**Push notes on the terminal.** A push to a spot, gate or node keeps the whole aircraft — nose, tail and wingtips — clear of the taxiways behind the alley (outside each taxiway's object-free area, the zone taxiing traffic on it needs clear), and a push off a gate onto a spot usually goes straight back along the lead-in line, pivots onto the spot's lane and pulls forward onto the mark.

**Pushes past a parked aircraft.** A push past an aircraft parked at its own stand is planned round it, keeping 25 ft: the usual path, a longer straight back, the same stop reached with a pull forward, or another stop on the taxiway. A bare `PUSH` also prefers an end from which the first turn onto the taxilane clears every parked neighbour, pushing straight back further (up to 100 ft more) when the usual end does not. The way round may be at most 1,000 ft longer than the push would be with no aircraft about; a longer one is not taken.

Where no path keeps 25 ft the push may pass as close as 10 ft, and the answer says so (`(passes close to UAL300 at F10)`); with none at 10 ft a bare `PUSH` tries a push angled from the stand, 2 to 8° in 2° steps with the tail swung away from the nearest neighbour, and is refused only when none of those fits either (`Unable, … would swing into UAL300 at F10`, naming the aircraft). The angled push is read back `Push back angled 6° left (nose northwest)` (left or right is the side the tail swings, seen from the cockpit) followed by the usual notes, for example `Push back angled 2° left (nose northwest) (passes close to UAL462 at D3) (taxi out blocked by UAL462 at D3) (passes close to UAL461 at D1)`; it takes the smallest angle whose end lets the taxi out clear (the first turn the aircraft would fly toward the stand's usual way out), else the smallest that keeps the safe distance, with `(taxi out blocked by …)`. A push past an aircraft holding after its own push is accepted and waits for it (`(holds short of UAL300)`).

**A push that waits for an aircraft in the alley.** When a push must wait for an aircraft that can move, it waits on the stand: the aircraft stays at the gate, the readback ends `(waits at the gate for UAL300)`, the Info column reads "waiting to push" and the arrow label names the other aircraft (`→UAL300`), and it pushes by itself once that aircraft has taxied clear of the whole push path.

A tow under way also stops for a parked aircraft its wings or tail would hit beside or behind it, not only one ahead.

A push that starts in the alley keeps `(holds short of UAL300)` and stops short of the aircraft. The push and the aircraft it waits for never block each other.

While it waits, `RES` is refused (`Unable, waiting for UAL300`), `BREAK` starts the push now for 15 s, and `PUSHF` replaces it with a forced push. Any other `PUSH` (`PUSH`, `PUSH A`, `PUSH $7A`, `PUSH @B12`) re-plans the push from the stand round every parked aircraft; `PUSHM` plans from the stand and a `TAXI` leaves from it.

If another aircraft parks at a stand in the push path after the push was accepted, the push keeps waiting and one amber warning says so: `UAL100 is held at 24 for UAL300, which parked at 25 in its push path: give UAL100 a new PUSH`. A `TAXI` given to that aircraft waits on its stand too (`the turn is blocked by UAL100 at 24`), and both stay until you push one of them.

A push already moving that is held short of an aircraft which waits at its gate gets one amber warning, `UAL100 is held short of UAL300 at 24, which waits at its gate: give UAL100 a new PUSH, BREAK or PUSHF`. A push held at rest like that takes any new `PUSH` form, planned from where it stands round every parked aircraft; with no plan from there it is refused with the reason.

A push stopped at rest beside an aircraft resting off a stand alongside (one that has finished its own push, one holding in position or after a runway exit, or one held; never one parked at, waiting on or still pushing off its stand) ends where it rests when it is within 20 ft of its planned end and could taxi out from there, and one amber warning says so: `UAL100 finished its push short, clear of UAL200`. Otherwise it keeps holding with one amber warning per hold, `UAL100 holding its push for UAL200`, and completes by itself once that aircraft has left; a new push to it starts a new hold. When two such pushes end in one lane facing the same way (KSFO F6 and F7), the rear aircraft cannot taxi out first: a `TAXI` to the other aircraft leaves both held until the held aircraft is itself given `TAXI`.

When a push accepts something you may want to know about, its readback on the terminal ends with a note in parentheses. The notes are for you only; the pilot never says them.

| Note | What it means | What to do |
|------|---------------|------------|
| `(right wing will foul taxiway A, coordinate with ground)` | No path to that spot, gate or node keeps the aircraft clear of A's object-free area; the push flies the one that reaches in least, and names the part of the aircraft that reaches in deepest (nose, tail, left or right wing). | Coordinate with ground control for A, or pick a different spot. |
| `(taxiway A is 1300 ft away; long push)` | `PUSH A …` has to tow more than 500 ft across the ramp before the aircraft is lined up on A. | Check you meant A; the push is flown as given. |
| `(nose 173 ft past G)` / `(nose 173 ft clear of G)` | A `PUSHP`: how far the nose ends past the point's clearance line, or `clear of` it when the aircraft was already past the point and never passes it. `(past point projected onto A)` follows when the point was not on A and was projected onto it. | Check that is the stop you meant. |
| `(tows 700 ft; long push)` / `(stops in taxiway B's clearance)` | A `PUSHP` tows more than 500 ft in all, or its stop leaves the aircraft inside another taxiway's clearance. | Check the point and the taxiway; the push is flown as given. |
| `(taxi route cleared)` | A `PUSHP` moved an aircraft that was taxiing: its route and hold shorts are gone. | Give it a new `TAXI` after the push. |
| `(waits at the gate for SKW3398)` | The push is planned past an aircraft that can move off and waits on its stand for it (see above). A forced push never says it. | Nothing, or `BREAK` to push now, or `PUSHF` to force it. |
| `(holds short of SKW3398)` | A plain push (not `PUSHF` / `PUSHMF`), or a push to a taxiway, spot or gate, or a `PUSHM`, is planned past an aircraft that is holding after its own push or held; the tug stops short of that aircraft until it moves. A `PUSHP` off a stand also says it for an aircraft stopped in its way that is not held. One note per aircraft. | Check the push is what you meant; `PUSHF` / `PUSHMF` force the path past the aircraft. |
| `(passes close to UAL300 at F10)` | No path keeps 25 ft from UAL300, parked at F10, so the push passes it as close as 10 ft and goes on past it. | Nothing, if that is acceptable; otherwise move the aircraft or choose another push. |
| `(taxi out blocked by UAL462 at D3)` | A bare `PUSH` ends where the first turn the aircraft would fly taxiing out (toward the stand's usual way out; either way onto the taxilane where that is not known) comes within the safe distance of UAL462 at D3, and no longer straight back clears it. The push is flown; it takes the place of a holds-short note for that aircraft, and a passes-close note for it stays, ahead of this one. | Check the taxi out: move UAL462, or push another way. |
| `(ends facing north, not south, to clear UAL300 at F10)` | A push to a taxiway was moved to another stop on it to clear UAL300, and the aircraft ends facing a way 45° or more from the usual push's. | Check that facing suits the taxi out; a push with its own facing (`PUSH A FACE S`) says what you want. |
| `(GA20 is a taxi-out stand)` | You pushed (`PUSH` or `PUSHM`) an aircraft off a stand it normally taxis out of under its own power (never a stand where either way is normal). | Nothing, if you meant the tow; otherwise taxi it out instead. `PUSHF` / `PUSHMF` give no such note. |
| `(26 normally needs a push first)` | You taxied (`TAXI` or `TAXIAUTO`) a jet or turboprop off a stand that is normally left by a push back. The taxi is made as given; scenario-scripted taxis give no note, and the pilot never says it. | Nothing, if you meant it; otherwise push the aircraft back first. |
| `(29 needs a push first: the turn is blocked by SWA1905 at 27)` | The same taxi, but an aircraft parked at its stand beside the taxiing one blocks the first turn off the stand. The taxi is accepted and the aircraft waits on its stand (still nose-in, still on its gate), showing whom it waits for, and taxis by itself once that aircraft is out of the turn, also after you push it. A `TAXI` is read back with `, we're blocked by the aircraft at gate 27, we'll wait` as the last words of the transmission; a `TAXIAUTO` has no pilot readback. A `TAXI` that waits for its turn to answer (`WAIT`, a delay) shows the note as an amber line. While it waits, any `PUSH` works as from the gate and replaces the taxi (the Push back to… menu is offered too), `RES` is refused with `Unable, waiting for SWA1905 at 27` (after a `HOLD` or `GIVEWAY` it releases that, and the aircraft stays on its gate until the blocker has left), and `BREAK` makes it go now (under a `HOLD` or `GIVEWAY` it is refused with the same answer as `RES` and the wait goes on: send `RES`, then `BREAK`). Every `PUSH` form, a mid-push `PUSH FACE`/`PUSH TAIL` amendment included, drops a `GIVEWAY` and releases a `HOLD`; a crew that had asked for pushback still calls ready to taxi after it. If the blocker is already under a tug the note reads `(29 needs a push first: the turn is blocked by SWA1905)` and the pilot says nothing about it. | Nothing, if you can wait; otherwise push the aircraft back first. |
| `(THY9WC pushed facing 212 on B and turns about to taxi; PUSH B B5 or PUSH B FACE NE would have faced the route)` | You taxied (`TAXI` or `TAXIAUTO`) an aircraft held after a push, and its route sets off the opposite way from the nose it was left facing, so it turns about to taxi. The taxi is made as given. The pushes named would have left it facing the route; the lane (`on B`) is left out when the aircraft is no longer standing on that taxiway. A taxi that fires later (`WAIT`, a pilot delay, a preset or a `;` chain behind the push) gives the same text as its own amber warning line instead. | Nothing, if the turn about is acceptable; next time give the push a facing (`PUSH B B5`, `PUSH B FACE NE`). |
| `(F1 is 2500 ft away; facing only)` | In `PUSH A F1`, F1's junction with A is more than 1,500 ft from where the push ends, so F1 only chose which way along A the nose points; the push ends lined up on A at the gate's exit rather than towing toward F1. | Nothing, if that direction is what you wanted; taxi on from there. |
| `(forced: …)` | The push was issued as `PUSHF` / `PUSHMF`, and the note names each check it overrode: a taxiway it enters or runs past, a taxiway object-free area it fouls, how close it passes a parked aircraft (or `overlaps`), a wide swing, or that it won't stop for parked aircraft. | Coordinate with ground where the note says so. |

**Forcing a push.** If YAAT refuses a push it shouldn't, or the tug stalls behind a parked aircraft, use `PUSHF` (or `PUSHMF` for a multi-point move) with the same arguments. A refused `PUSH` tells you when forcing would work and gives you the command (`… To force it: PUSHF $7A`).

A forced push skips YAAT's taxiway and parked-aircraft checks and never stops for parked aircraft. It still yields to taxiing traffic and is still refused onto or across a runway or holding position. See [COMMANDS.md](COMMANDS.md) for the full list.

**Showing taxi routes.** The ground view can draw an aircraft's remaining taxi route (each drawn route gets its own color). Two **Settings › Ground** options set the default behavior:
- **Show taxi route when hovering an aircraft** (on by default) — moving the mouse over an aircraft temporarily draws its route in white; it clears when the cursor leaves.
- **Show all taxiing aircraft's routes** (off by default) — every taxiing aircraft's route is drawn at once.

![Ground view zoomed in on SWA5456 taxiing out of the terminal 2 alley with its route via TE, U and W to runway 30 drawn in red](docs/user-guide/img/ground-taxi-route.png)

Right-click an aircraft on the Ground view and open **Display > Taxi route** to override the default for that one aircraft: **Always show** (pin it on), **Always hide** (pin it off), or **Follow "Show all" setting** (the default — tracks the global toggle). An explicit Always show / Always hide sticks even when you flip the global setting; pick Follow to return the aircraft to tracking it. Hovering always reveals a route, even one set to Always hide.

A drawn route starts at the aircraft. When the aircraft is not yet on a painted taxiway line — just pushed back onto the apron, cutting across a ramp between parallel lanes, or rolling out on a runway toward its exit — the first leg is the straight free-space drive it will make to reach the route, drawn in the same color as the rest.

**Preset taxi routes:** Right-click an aircraft on the ground and select "Preset taxi route" to issue an SOP-aligned taxi command in one click; each flat two-line row shows the preset's name over its taxiways, the distance (nearest first) and the `TAXI` command, and previews the route as a dashed line when you point at it or move to it with the keyboard (Up/Down, Enter sends); a row too long for the flyout is cut with an ellipsis and its tooltip shows the whole row.

In the quick-command strip's flyout the rows refresh every second: the order holds while the pointer is inside, a preset that is no longer available greys out as "gone", and the list re-sorts nearest first when the pointer leaves.

With no preset from where the aircraft stands the entry is hidden, and a flyout whose presets all go reads "No preset taxi routes from here." Closing any aircraft menu clears the route preview. A route that ends at a runway also appears under that runway in "Taxi to runway".

A preset that ends where the aircraft already stands is hidden. Routes are loaded from per-airport JSON files bundled with YAAT under `Data/TaxiRoutes/{ARTCC}/{airport}-routes.json` — for example, FLL's "DEP 10R via T-T3-B" lives at `Data/TaxiRoutes/ZMA/kfll-routes.json`.

Each route has a display name, a whitespace-separated path of taxiway names (whatever you'd type after `TAXI` in the command bar), and an optional destination (runway hold-short, parking, or spot):

```jsonc
{
  "airportId": "KFLL",
  "routes": [
    {
      "name": "DEP 10R via T-T3-B",
      "path": "T T3 B",
      "destinationRunway": "10R",
      "tags": ["dep", "10R"]
    }
  ]
}
```

Selecting a preset is identical to typing the equivalent `TAXI` command (`TAXI T T3 B RWY 10R` in the example above). Routes that aren't reachable from the aircraft's current position are silently dropped from the menu — for example, an OAK departure route won't appear when right-clicking an aircraft at SFO. Restart YAAT to pick up edits to the route JSONs.

**Adjusting taxi speed:** Issue `SPD {n}` to a taxiing aircraft to set its taxi speed to `n` knots — slower or faster than the category default (jet 30 / turboprop 25 / piston 20 / helo 15 kts), clamped between 5 kts and the expedite ceiling (jet 39 / turboprop 33 / piston 26 / helo 20 kts).

Corner slowdowns, hold-short braking, and give-way yields still apply on top. `SPD 0` restores the normal taxi speed, as does a new `TAXI` clearance. It is mutually exclusive with `EXP` (expedite taxi): the cap applies to a runway crossing as well, and an expedited taxi or crossing under `SPD` accelerates at the normal rate. The speed can be scripted with a condition — `AT B SPD 10` slows to 10 kts on reaching taxiway B.

**Command-token hints:** Hovering a taxi spot or parking node shows the token that references it in a command — `$9` for taxi spot 9, `@F7` for parking F7 — so you can read straight off the map how to `TAXI` / `PUSH` / `WARPG` to it.

**Debug overlay:** Press **Ctrl+D** to toggle node IDs, names, types, and edge labels on the ground map. Useful for finding node IDs for manual `#nodeId` taxi commands.

**Controls bar** (above the map, right-aligned; when the window is too narrow for every button, hover the bar and roll the mouse wheel to scroll it sideways):
- **Layer toggles** — **SAT** (satellite background image), **MAP** (video map overlay), **GND** (YAAT ground layout)
- **Label filters** — **RWY** and **TWY** toggle labels on/off. **HS**, **PARK**, and **SPOT** are tri-state: labels+icons → icons only → hidden. Hovering over a hidden element temporarily shows it.
- **ADW** — Arrival/Departure Window marks (see below). On by default; nothing is drawn at airports where no window is published.
- **DCNF** — datablock deconfliction (see *Datablock deconfliction* below). Cycles off → **DCNF S** (snap) → **DCNF F** (free-form).
- **RESET** — reset view to fit the airport
- **LOCK** — locks pan, zoom and rotation; lit while locked.

**ADW markings:** Where a facility publishes an Arrival/Departure Window — the aid that lets a tower work converging runways without applying full intersecting-runway separation — the ground view draws it as a pair of yellow ticks across the arrival runway's final approach course, the same depiction CRC's ASDE-X shows.

The **inner** tick sits at or just past the landing threshold and spans the runway; the **outer** tick sits a few miles out on final, so you have to zoom out to see it. A converging departure has to have begun its takeoff roll before the arrival enters the window, must not begin one while the arrival is inside it, and its takeoff clearance gets cancelled if it hasn't started rolling in time. KMIA ships with the four windows from the Miami ATCT SOP.

An ADW does not change IFR separation standards — what it protects is the arrival's missed approach, and only because the go-around is required to hold runway heading through the departure's flight path. Wake-turbulence intervals still apply on top.

Reading them: all the marks for an airport are drawn at once regardless of the active configuration, and only one direction of a pairing is live in any given flow. The applicable tick also depends on which runway you are departing, and the ticks carry no labels (neither does the real depiction) — at KMIA on runway 30, the tick just inside the pavement end belongs to the runway 26L window and the one further down the runway to the 26R window.

The marks are a visual reference only — YAAT does not enforce the window, does not model the runway-heading missed approach, and does not show the directive's own conditions (at KMIA: 1,000 ft ceiling and 3 SM visibility, arrivals at 120–170 knots groundspeed entering the window, and no intersection departures). An airport with no marks is not necessarily free of converging-runway conflicts — it just has no published window. Toggle the marks with the **ADW** button.

**Per-scenario persistence** — Ground view settings (pan, zoom, rotation, label filters, ADW marks, lock) are saved independently for each scenario.

When weather is loaded, wind direction/speed and altimeter setting are displayed in the top-left corner.

### Radar

![The Radar under the Mixed profile with the classic navy bar of tiles, video maps and range rings](docs/user-guide/img/radar-view.png)

The Radar shows video maps, target symbols, leader lines and datablocks in the look its profile picks: STARS, ERAM or Mixed, with the datablock setting able to swap every datablock for EuroScope tags. True north is up under the ERAM profile, and magnetic north under STARS and Mixed.

The bar across the top of the Radar follows the room's Radar profile: under STARS it is the STARS DCB, under ERAM the ERAM Master Toolbar, and under Mixed the classic navy bar of tiles described further down. Picking a profile (PROFILE on any of the three bars, or `.scope profile <stars|eram|mixed>`) swaps the bar at once, and every Radar window follows the room's profile. The datablock setting (DATABLOCK on any of the three bars, or `.scope datablock <default|euroscope>`) changes the datablock and leaves the bar alone.

**The STARS DCB** is CRC's black band of green bevelled tiles, on its Main page in CRC's order: RANGE, PLACE CNTR, OFF CNTR, RR, PLACE RR, RR CNTR, MAPS, **MAP LIST** (YAAT's own tile, dimmed while there are no maps), six map tiles (the first six maps of your position's map group, three columns of two; an empty slot is a blank dimmed tile), WX1 to WX6, BRITE, LDR DIR, LDR, CHAR SIZE, MODE, PREF, SITE, SSA FILTER, GI TEXT FILTER and SHIFT, with **HIDE DCB** and **YAAT** together at the bar's right edge. The map tiles and the MAPS submenu show only your position's map group; **MAP LIST** reaches every map. A tile with no YAAT feature behind it is dimmed and does nothing. When the window is narrower than the tiles, the bar scrolls sideways with no visible scrollbar: roll the wheel over the bar, or swipe sideways on a touchpad, to move the tiles (wheel down or a leftward swipe moves them left), and it never zooms the Radar. A click never scrolls the bar, but a spinner you latch scrolls fully into view, and while it is latched the wheel steps it; an unlatched spinner under the wheel scrolls the bar and keeps its value.

RANGE and RR latch on a click: the wheel then steps the range or the ring spacing live, a second click accepts and Esc puts the value back. MAPS, BRITE, CHAR SIZE and PREF open their submenu in place of the Main page, and **DONE** or Esc returns to Main. In the BRITE submenu the RR tile steps the RINGS brightness (the range ring, the Rings tool's rings and the ATPA cones). **SHIFT** shows the Aux page (HISTORY, PTL LNTH, PTL OWN, PTL ALL, DWELL ON, TPA/ATPA and CRC's other Aux tiles), and SHIFT there returns to Main.

**YAAT** opens the YAAT page: **PROFILE** (showing the profile), **DATABLOCK** (showing the datablock setting), **OTHERS**, **AUTO**, **TOOLS**, **TDM** over **MVA**, **DISPLAY**, **DB**, **VIEWS**, **PILOT LENS** and **DONE**. OTHERS is lit while the others level is pinned and AUTO while any zoom-band pin is set. Each menu tile opens a page holding the classic bar's tray of the same name, less what CRC's own tiles already cover, plus a few controls CRC's tiles lack: **RR SHOW** on DISPLAY, the **ALERTS**, **LINE 4** and **DWELL** brightness spinners on DB, and the **LENS BRITE** spinner on PILOT LENS. The BRITE submenu's **LST** tile steps the pinned markers' brightness.

DONE or Esc there returns to the YAAT page; Esc on the YAAT page returns to Main. The PROFILE page offers **STARS**, **ERAM** and **MIXED**, and the DATABLOCK page **DEFAULT** and **EUROSCOPE**. Every YAAT tile acts exactly as the classic button of the same name described below. Hovering any YAAT-only tile, here or on the MIXED bar and the ERAM YAAT menu, shows a tooltip saying what it does.

![The Radar under the STARS profile with the STARS DCB's YAAT page open](docs/user-guide/img/radar-bar-stars.png)

**The ERAM Master Toolbar** is CRC's grey toolbar, each button with its gold strip: nine CRC buttons on its top row and seven on the second, then YAAT's **YAAT** button in the second row's ninth cell and **HIDE TOOLBAR** in a tenth column. A menu button opens its menu beside it, drawn in coral with the other toolbar buttons hidden in place, and a second press closes it.

RANGE (its wheel zooms), VECTOR (its wheel steps the vector minutes), BRIGHT, FONT, DB FIELDS, RADAR FILTER, VIEWS, ATC TOOLS and PREFSET act through the classic bar's own buttons, as GEOMAP does while the facility has no GeoMaps (a GeoMap changes GEOMAP and BRIGHT's MAP BRIGHT; see **ERAM GeoMaps** below); CHECK LISTS opens its own menu (see **ERAM check lists** below).

ALT LIM opens its own panel (see **ERAM altitude limits** below); DRAW, AB SETTING, COMMAND MENUS and the other buttons with no YAAT feature behind them are dimmed.

**ERAM cursor.** Under the ERAM profile with the Default datablock the Radar's pointer is a white, black-edged ERAM cursor in place of the arrow. **CURSOR** opens **SPEED**, **SIZE** and **VOLUME**; SPEED and VOLUME are dimmed. **SIZE** shows the cursor size on its second line, 1 (the default) to 5: a middle press makes it larger, a left press smaller, and a press past either end does nothing. BRIGHT's **CURSOR** cell does not change the cursor. Pref sets and the Radar's saved state keep the size.

**ERAM font sizes.** FONT's **FDB**, **LDB** and **RDB** buttons each show their size on the second line, 1 by default. A middle press makes the size larger, a left press smaller, and a press past the limit does nothing (FDB and LDB 1 to 5, RDB 1 to 3). FDB sizes the full datablocks, including a limited one you hover or dwell-lock; LDB the limited, partial and ground blocks; RDB the CRR distance readout. With **Realistic** ERAM text each step above 1 is one size up from your **ERAM size**, no further than 4, so at the default ERAM size 1 an FDB or LDB size of 5 draws the same as 4. With **Compact** text each step above 1 adds 2 pt to CHAR, up to 24. On Mixed, ERAM-owned tracks draw at these sizes too. The FONT buttons other than these three and **LINE4** are dimmed. The sizes are kept in pref sets and the Radar's saved state.

**LINE4** sizes an FDB's line 4 (heading, speed, free text and notes) against the FDB size: `=` by default, then `-1` and `-2`. A left press makes it smaller and a middle press larger, stopping at `-2` and `=`. Line 4 draws at the FDB size plus this step, never below 0: one size down per step with **Realistic** text, 2 pt per step with **Compact** text (no smaller than the smallest Realistic size, or CHAR 8). Its row stays where it was, the block shrinks to fit, and the leader does not move. When LINE4 is not `=`, the heading and speed menus line up with the middle of the smaller line.

**ERAM altitude limits.** The Radar keeps one altitude block for targets and one for limited data blocks (LDBs), each `000B999` at first: low and high in hundreds of feet, both inclusive. **ALT LIM** shows them on its second line, or `XXXXXXX` while the two differ, and is lit while its panel is open. The panel opens beside the button, with the other buttons still shown.

The panel has one **ALTITUDE LIMITS** row, or a **TARGETS** row and an **LDBS** row. A click on a label splits or recombines them; recombining is refused while the two differ. A click on an input clears it and starts an edit (upper-cased, at most 7 characters).

**Enter** applies a block such as `100B230` (one to three digits each side, the high not below the low); anything else shows a yellow **INVALID** and keeps the edit. **Esc** cancels the edit, and the next Esc closes the panel, as do hiding the bar and opening another menu.

`QD <low>B<high>` on the Radar (three digits each side, the low below the high) sets both blocks, answered `ACCEPT`, `MODIFIED ALT LIMITS`, and nothing is sent to the server. A low not below the high answers `INVALID ALTITUDE LIMITS`, a bare `QD` `MESSAGE TOO SHORT` and two or more words `MESSAGE TOO LONG`. Any other single word of three or four letters or digits runs as `AR` with that station, and anything else answers `<text> FORMAT`.

The limits filter only what draws in the ERAM look, only when the Radar has a viewer position, and by the Mode C altitude:

- A target outside the target limits draws no symbol, history, vector, rings, conflict ring, intent path, queue badge, check-in tag or speech bubble, and cannot be clicked, right-clicked or dwelled. A target in a conflict stays, without its history.
- A limited or partial data block outside the LDB limits draws no block, leader or CRR readout, takes no hover and is left out of deconfliction.
- Never filtered: full data blocks, handoffs inbound to you, live point-outs with your sector, the selected aircraft and tracks drawn in the STARS look.
- A target with no Mode C (transponder on standby or off, or a coasting track) and its history are hidden whatever the limits, unless one of the exceptions above or **RADAR FILTER** keeps them; a conflict keeps the target only. Its limited data block still draws.

Pref sets and the Radar's saved state keep both blocks.

**ERAM RADAR FILTER.** Each item is a toggle, lit while on and off at first. It only brings back what the altitude limits or the no-Mode-C rule leave out; none hides anything.

- **ALL LDBS**: every limited data block draws, whatever its altitude.
- **PR LDB** and **UNP LDB**: a paired (PR) or unpaired (UNP) track's limited data block draws when the `QB` code list holds its beacon code (see **ERAM weather, altimeter and beacon code lists** below).
- **ALL PRIM**: every primary target (the X, + or weak-primary symbol) and its history draw.
- **SELECT BEACON**: a target and its history draw while the `QB` code list holds its beacon code.
- **NON MODE-C**: lights and is saved, but changes nothing on the Radar, as in CRC.

**PERM ECHO** and **STROBE LINES** are dimmed. Pref sets and the Radar's saved state keep the toggles.

**ERAM brightness.** BRIGHT's **FDB**, **TEXT**, **LINE 4** and **DWELL** cells step the BRITE groups of those names. Its BCKLGHT, BUTTON, BCKGRD, BORDER, CURSOR, TOOLBAR, TB BRDR, AB BRDR, PR TGT, UNP TGT, PR HST, UNP HST, PORTAL, SATCOMM, LDB, ON-FREQ, SLDB, WX, NEXRAD, FENCE, DBFEL and OUTAGE cells each hold their own value, shown on the second line and starting at CRC's default.

A middle click or wheel up raises a value one step and a left click or wheel down lowers it, within CRC's range: the step is 1 for SLDB (0 to 20) and PORTAL (-10 to 10) and 2 for the rest (0 to 100, except BCKGRD 0 to 60 and NEXRAD 30 to 100).

Under the ERAM profile, **PR TGT** and **UNP TGT** set the brightness of the target symbols of correlated and uncorrelated tracks, **PR HST** and **UNP HST** their history, **LDB** the limited and partial blocks (in place of FDB) and **ON-FREQ** the VCI.

**BUTTON** sets the brightness of the toolbar buttons' fill, **BORDER** of the button and strip borders, **TOOLBAR** of the bar, move-down tab and menu backgrounds, and **TB BRDR** of the bar's border; PR TGT also dims the pinned markers' symbols, and **NEXRAD** sets the brightness of the [precipitation](#viewing-metars). The other cells are kept but change nothing on screen yet. Mixed and STARS draw as their BRITE groups say.

The **YAAT** button opens the YAAT menu: **PROFILE** (showing the profile; its menu offers **STARS**, **ERAM** and **MIXED**), **DATABLOCK** (showing the datablock setting; its menu offers **DEFAULT** and **EUROSCOPE**), **OTHERS** (showing its level), **AUTO**, **TOOLS**, **TDM**, **MVA**, **DISPLAY**, **DB**, **VIEWS**, **PILOT LENS** and **BRITE**. Its menus open as submenus and act as the classic buttons described below; opening TOOLS arms the Rings tool and closing it disarms.

BRITE holds **ALERTS**, **TOOLS** (the brightness of the J-rings, cones, DRI and ATPA cones) and **LENS**, which ERAM's own BRIGHT menu has no group for; DISPLAY holds **FIX**, **LOCK**, **DCNF** and **OFF CNTR**, with no range-ring controls, because the ERAM profile draws no range rings; ERAM's own BRIGHT menu **TEXT** button sets the pinned markers' label brightness.

When the Radar is narrower than the toolbar (about 1064 DIP), the toolbar scrolls sideways with no visible scrollbar: roll the wheel or swipe over it to move it, and an open menu moves with it; the wheel over RANGE still zooms. A menu or submenu that would run past the Radar's right edge opens to the left of its button instead, and shifts left, never past the left edge, when it fits on neither side. Popping out, docking or closing the pop-out Radar window, or swapping the bar, while YAAT > TOOLS or PILOT LENS is open closes that menu (TOOLS disarms the Rings tool). Switching to a profile with a different bar likewise closes an open tray. With the keyboard on the Radar, **Esc** closes the open submenu, then the open menu; it is the way to close a menu wider than the Radar, such as BRIGHT, which then covers its own button.

![The Radar under the ERAM profile with the Master Toolbar's YAAT menu open](docs/user-guide/img/radar-bar-eram.png)

**ERAM GeoMaps.** On a centre position whose ERAM facility has GeoMaps, the ERAM profile draws one GeoMap at a time instead of the STARS video maps, the first in the facility's order until you pick another. GEOMAP shows the current GeoMap's two label lines (`ZOAHI` / `MAP` at ZOA), and its menu holds that GeoMap's filter buttons. With no GeoMaps the button reads GEOMAP and its menu toggles the STARS maps.

**GeoMap filters.** A press on one of the GeoMap menu's filter cells (blank ones included) turns that filter on or off, and the cell shows which it is. The menu shows filters 1 to 20, and 21 to 40 in the same cells while you hold **Alt**; releasing Alt or leaving the window returns to 1 to 20. With no GeoMaps, Alt pages the STARS map toggles the same way. The GeoMap draws only the lines in filter 0 and in the filters that are on; a line in no filter is never drawn.

Every filter is off on a Radar with no saved state.

**GeoMap brightness.** A GeoMap's lines draw white, each dimmed by the brightness of its BCG (brightness category group, 1 to 40): 0 to 100, 12 at first, so the map opens dim, as in CRC. Brighter groups draw on top, and a group at 0 is hidden.

With a GeoMap shown, BRIGHT › **MAP BRIGHT** holds a cell for each BCG, labelled from the GeoMap's BCG menu with its value on the second line. A middle click or wheel up raises it by 2, a left click or wheel down lowers it by 2. It shows BCGs 1 to 20, and 21 to 40 while you hold **Alt**.

`.scope brite bcg1 40` (`bcg1` to `bcg40`) sets one from the command line, and `.scope brite default` (Ctrl+Shift+B) puts all of them back to 12, and the ERAM BRIGHT values back to CRC's defaults. MAP A and MAP B do not affect a GeoMap's lines, and MR leaves the BCG brightness as it is. With no GeoMaps, MAP BRIGHT holds MAP A and MAP B.

Type `MR` on the Radar to list the GeoMaps (`AVAILABLE GEOMAPS: …`) and `MR <name>` (any letter case) to switch, answered `ACCEPT`, `MAP REQUEST` and the name; it turns every filter off, even when `<name>` is the GeoMap already shown.

A name the facility lacks answers `MAP UNAVAILABLE` (as does `MR <name>` with no GeoMaps), bare `MR` with none `NO MAPS DEFINED`, and more than one word after `MR` `MESSAGE TOO LONG`. The Radar answers `MR` itself, sending nothing to the server. On Mixed it picks the GeoMap, which only the ERAM profile draws.

While the ERAM profile shows a GeoMap, `.scope map` changes nothing and answers `ERAM shows GeoMaps: use MR`. The STARS and Mixed profiles draw every line of the STARS maps, unfiltered. The GeoMap choice, the filters that are on and the BCG brightness are kept in pref sets and the Radar's saved state; loading a set turns on exactly its filters, none when it saved none, and sets every BCG to 12 when it saved no brightness.

**Hiding the bar.** HIDE DCB, HIDE TOOLBAR, the classic bar's **HIDE** tile or `.scope bar hide` hides the bar, and the Radar grows up into its row. A SHOW tile in the bar's own style takes its place at the Radar's top-left: **SHOW DCB** under STARS, **SHOW TOOLBAR** under ERAM and **SHOW BAR** under Mixed. A press on it, or `.scope bar show`, brings the bar back. Pref sets keep whether the bar is hidden, so loading a set saved with the bar hidden hides it.

**Declutter.** On the ERAM profile, and on Mixed unless a STARS-owned track is selected, **Ctrl+Shift+D** (**Cmd+Shift+D** on macOS) steps the declutter level 0, 1, 2, 3 and back to 0 when D is let go, and `.scope declutter <0-3>` sets it (echoes `DECLUTTER 2`; a bad value answers `Usage: .scope declutter <0-3>`). Level 1 hides the ERAM Master Toolbar and its SHOW TOOLBAR tile (at 0 the bar or the tile returns as `.scope bar hide` / `show` left it); the STARS DCB and Mixed's classic bar never hide. Level 2 also hides the CRR view, docked or floating, which stays open and returns at 0 or 1; the dock collapses when CRR was its only card. Level 3 also hides the MCA, the response area and the clock line (the weather lines stay), and the entry takes no typing and no entry keys but Ctrl+Shift+D; window keys and the mouse still work. Targets, datablocks and maps never change, and there is no on-screen level indicator, as in CRC. The level is kept in the Radar's saved state and in pref sets, and is on the Settings › Keys clash list as "Radar ERAM DECLUTTER".

Under Mixed, the classic navy bar of tiles runs across the top of the window, 45 px tall with thin dividers between the tiles. PROFILE, DATABLOCK, RANGE, OTHERS, VECTOR, HIST, PILOT LENS, BRITE and PREF are full-height tiles with the label over a bold value; TOOLS/AUTO, MAPS/TDM, MVA/DISPLAY and DB/VIEWS are pairs of half-height tiles stacked one above the other.

PREF reads PREF over the active pref set's name, or over a dim — with none, and is wide enough for a 9-character name, so loading or clearing a set moves no tile.

A small **▸** in a tile's top-right corner marks a button that opens a tray, and an active tile has a thin cyan ring. **PROFILE** is its first button and reads **PROFILE MIXED** (or STARS, ERAM). Its tray holds **STARS**, **ERAM** and **MIXED**; a pick switches the Radar's profile, which sets the bar, the target symbol, the default datablock look and the order of the classic bar's buttons and views. **DATABLOCK** follows it and reads **DATABLOCK DEFAULT** (or EUROSCOPE); its tray holds **DEFAULT** and **EUROSCOPE**, and a pick switches the room's datablock setting.

The default window is wide enough for the whole bar. When the classic bar is wider than the window, it scrolls sideways: a **‹** tile at its left end and a **›** at its right end appear, each greyed out at its end of the bar, and a press moves the bar three quarters of a window.

On the STARS DCB and the classic bar, PageUp and PageDown keep working as your key bindings even with a tile focused. A sideways touchpad swipe scrolls a STARS DCB narrower than the Radar. Popping the Radar out leaves any open STARS DCB submenu for its Main page, so docking it back shows Main. The mouse wheel does not scroll the bar; over a spinner such as RANGE, VECTOR or HIST it still steps the value. Pressing a button that is partly out of view does not scroll the bar; Tab or an arrow key onto a hidden button does.

On the classic bar, the open button's tray stays under the bar at the window's full width. Every tray is a grid of one-line half-height tiles (`LABEL value`, and `ID NAME` for a map) filled column by column in two rows; a tray wider than the window continues in another two-row block underneath. The MAPS tray starts with CLR ALL, then **SEARCH** (absent while there are no maps), which opens the map search popup.

The profile is picked once per room, when your student position first arrives: ERAM for an ERAM sector, STARS for a TRACON or tower (ATCT) position, otherwise Mixed. Changing position later (`AS`) keeps it. A profile you pick by hand is remembered for that kind of student position (GND, TWR, APP, CTR) and wins in later rooms of that kind; picked in a room without a student position, it wins in later rooms without one. The datablock setting is picked the same way: DEFAULT, unless you picked one by hand for that kind of student position.
The profiles are files in `%LOCALAPPDATA%/yaat/scope/profiles/` (`stars.json`, `eram.json`, `mixed.json`), written when absent and never overwritten, so you can edit them. A `euroscope.json` left from an older version is ignored, with a warning in the log. A field that is wrong falls back to the shipped value, and a file that cannot be read is renamed to a `.bak` and replaced with the shipped copy.

`views` lists the views in the order you want them, and in `mixed.json` `toolbar` lists the buttons of the classic bar the same way (`stars.json` and `eram.json` have no `toolbar`, since the STARS and ERAM bars are fixed; one left in a file you edited is ignored; a `template` field left in an old file is ignored too); ones you leave out follow in the default order.

`bands` drive the Radar: the band is the first whose `maxNm` is null or at least the range (the edge is inclusive), and tracks you do not own draw at that band's `othersLevel`. Each band also has an `unowned` field, `stars` or `eram`: the look a track nobody owns draws in on the Mixed profile while that band is in effect (shipped: `stars` in every band of `stars.json`, `eram` in `eram.json`, and in `mixed.json` `stars` up to 30 NM and up to 120 NM and `eram` beyond).

A profile file written before the field existed gets it from the shipped band its `maxNm` selects, keeping your other values; a bad value makes the file use the shipped bands.

**MIXED** draws each track in its owner's kind of block (an ERAM sector's owner gets the ERAM block, a STARS position's the STARS block, and an unowned track the look its zoom band's `unowned` field names: STARS up to 120 NM and ERAM beyond, as shipped).

Middle click and the field menus on an unowned track follow the look it is drawn in, and the entry you type for it reads in that look's dialect. Until the room has a profile the Radar runs the STARS profile (the STARS bar, blocks, order and bands, with PROFILE reading STARS).

The **RANGE** button shows the range in nautical miles (**RANGE 40**). Roll the mouse wheel over it to change the range by 1 NM per step, wheel up to zoom in, between 1 and 256 NM (between 1 and 1300 under ERAM; the mouse wheel over the Radar stops zooming out at the same maximum), at the scroll sensitivity set under **Settings › Radar**; a click on it does nothing.

A Radar with no saved state starts at 40 NM under STARS and Mixed, centred on your primary airport, else your position's first STARS area. Under ERAM it starts at 300 NM, centred on the average of the ARTCC's visibility centres, or on the same airport or area when the ARTCC lists none. The range limits follow the profile too: 0.125 to 256 NM under STARS and Mixed, 0.25 to 1300 NM under ERAM.

**OTHERS** reads **OTHERS FULL** or **OTHERS PARTIAL**: the level that tracks you do not own draw at, which the profile's band for the current range sets (ERAM Partial, STARS Limited, EuroScope tags unchanged). With no viewer position every track is Full, and your own tracks and the one under the cursor stay Full. A click flips the level and pins it, and the button is lit while pinned. **AUTO** is lit while any value is pinned; a click clears every pin, so the bands apply again. Pins survive a profile change and are saved in pref sets and the Radar's saved state.

**VECTOR** reads **VECTOR 1m OWN**: the vector length in minutes and whose tracks get a vector. Roll the wheel over it to step the length through 0, 0.5, 1, 1.5, 2, 2.5, 3, 4 and 8 minutes (the button then reads, for example, **VECTOR 0.5m OWN**); that pins the value. A click flips OWN and ALL and does not pin. A white line runs from each track along its ground track, as long as the ground speed covers in that many minutes; there is none at 0 minutes or for a track under 1 kt. OWN draws the tracks you own (every track when you have no viewer position), ALL every track. VECTOR is lit while its length is pinned, and HIST while its count is.

**HIST** reads **HIST 5**: how many history dots trail each displayed track, 0 to 10. Roll the wheel over it to step the count; that pins it. The dots fade in toward the newest (a track drawn in the ERAM look trails its past targets as small glyphs instead, all in one dim yellow). Both are drawn under the targets and over the maps, and **AUTO** clears their pins like the others.

**TOOLS** sits after HIST. Opening its tray arms the Rings tool, with the kind the zoom band names (J-ring, or DRI 5 for a `dri` band); the tray holds **J-RING**, **CONE**, **DRI 5** and **DRI 3**, lit while armed, and a **SIZE** spinner (3.0 at first; roll the wheel to step it 1.0 to 9.9 in tenths, then 10 to 30 whole). Press a kind to arm it, or the lit one again to disarm. Esc, closing the tray and opening another tray also disarm. While armed, a left click on a track places that kind on it, resizes it when the track already has it at another size, or removes it when the size is the same, and does not select the aircraft. A J-ring is a circle of the SIZE radius in NM centred on the track, labelled opposite its leader. A cone runs SIZE NM along the track's ground track, 2 degrees either side, labelled on its middle. DRI 5 is a 5 NM circle; DRI 3 is a 3 NM circle drawn as four arcs with gaps at north, east, south and west, and a track above FL230 refuses it with "DRI 3 needs FL230 or below". A track carries one J-ring, one cone and one DRI. With **ATPA DIST** on, a track's ATPA cone draws in blue (monitor), yellow (warning) or orange (alert) and hides that track's cone from the tool; its J-ring still draws. Rings are this Radar's own: they are never saved or sent to the server, and they go when their aircraft is deleted and on a scenario unload, restart or rewind.

By default the classic bar reads **PROFILE**, **RANGE**, **OTHERS**, **VECTOR**, **HIST**, **TOOLS**, **AUTO**, **MAPS**, **TDM**, **MVA**, **DISPLAY**, **RR**, **DB**, **VIEWS**, **PILOT LENS**, **BRITE**, **PREF** and **HIDE**.

**TDM** is top-down mode, a toggle with no tray that is lit while it is on; a press closes any open tray and flips it. With TDM on the Radar draws aircraft on the ground and airborne ones below the display floor, with the vector, history and rings, and the video maps marked TDM-only (such as airport diagrams), even when their MAPS toggle is on.

On STARS and ERAM blocks (and Mixed where it resolves to them) an aircraft on the ground gets a two-line ground-target block at every zoom level and on hover: line 1 the aircraft ID, line 2 the destination when it has a flight plan (`KATL A321`), else the beacon code (`4521 A321`), else just the type; the type is the one the pilot connected with, not the filed one. Airborne aircraft below the floor and every EuroScope tag keep the ordinary block.

With TDM off the aircraft are gone from the drawing and cannot be clicked, and TDM-only maps are not drawn even with their toggle on. TDM is kept in the Radar's saved state and in pref sets; a state saved without it opens with TDM off. In the Radar (docked with focus in it, or popped out) **Ctrl+Shift+T** (**Cmd+Shift+T** on macOS) flips TDM the same way and echoes it; plain Ctrl+T does nothing there, so it never clashes with take control.

**MVA** is a toggle with no tray, lit while the MVA altitude tint is on; a press closes any open tray and flips it. Holding **Control** over the Radar shows the minimum vectoring altitude under the pointer as a label beside it, `MVA <floor> (<sector>)` (for example `MVA 3000 (9)`), whichever way the tint is set. Under that line, after a rule, the label lists one row per vertical sector slice over the pointer, highest first, as `Woodside (NCT)` (the sector and its owning facility) then the slice's floor and ceiling, each `SFC`, three digits in hundreds of feet or `UNL`; TRACON slices follow the room's active runways (the default flow when none are set). The label shows when either an MVA sector or a slice lies under the pointer, and nothing shows when neither does. With Control held over an airborne aircraft's target, the row of the slice holding that aircraft's altitude is drawn in inverse video (the higher slice where two share the altitude); an aircraft on the ground highlights nothing. The label follows the pointer, flips to the other side of it near the Radar's right or bottom edge, and goes when Control is released or the Radar loses the keyboard.

**DISPLAY** opens a tray with **FIX**, **WX**, **LOCK**, **DCNF** and **OFF CNTR**. **FIX** is a toggle, lit while on (it is off at first): it draws the chart's fixes under the tracks at MAP B brightness as gray crosses, the selected aircraft's programmed fixes as larger teal crosses with teal labels (they update when its route, approach, airports, STAR or runway change), and a white label on the fix nearest the pointer within 12 px. While FIX is on, a right click within 12 px of a drawn fix takes the fix itself in the whole map-point menu, so a label under the pointer means the menu takes that fix. `.scope fix on` and `.scope fix off` do the same, echoing "Radar FIX ON" / "Radar FIX OFF". FIX and the pinned [markers](#radar-markers) are kept in pref sets. **WX** is a toggle, lit while on (it is on at first): it draws the weather as green mono text at the bottom left of the Radar, one line per METAR of the position's airports (every loaded station when no position is set, or a "No METAR for" note when none matches), growing upward from the bottom, under a clock line in the same green: the real-world UTC time as `HHmm/ss`, then with a scenario loaded two spaces and the sim clock as `+HH:MM:SS` (`1523/41  +00:42:17`). The UTC half keeps running while the scenario is paused and the sim half holds; with no scenario the line is the UTC time alone, and with no weather loaded it draws by itself. Under ERAM and Mixed the lines sit above the Response Area and MCA boxes. `.scope wx on` and `.scope wx off` do the same. **LOCK** is a toggle, lit while locked: with it on the wheel does not zoom and a right drag does not pan, while the RANGE spinner and `.scope range` still change the range. **OFF CNTR** is a button that pans the Radar back to the facility's home centre and keeps the range; it is lit while the Radar's centre is more than 0.5 NM from that centre, and with no home centre yet it answers "The Radar has no home centre yet". **DCNF** is the Radar's [datablock deconfliction](#datablock-deconfliction): each press steps off, **DCNF S** (snap), **DCNF F** (free-form) and back to off, the button is lit while it is on, and the tray stays open. `.scope dcnf off`, `.scope dcnf snap` and `.scope dcnf free` (any letter case) set it, echoing "Radar DCNF OFF" / "Radar DCNF SNAP" / "Radar DCNF FREE"; a bad word answers "Usage: .scope dcnf <off|snap|free>". A new Radar starts in the saved default mode (off unless it was changed) and never writes it back. The MVA tint, LOCK and DCNF are kept in pref sets.

**RR** is the range ring and, like RANGE, a full tile: it reads the circles' spacing in NM (**RR 5**) or **RR OFF** while the ring is off. The ring is a set of gray concentric circles drawn under the tracks at the RINGS brightness, centred on the facility's home centre, on at first with 5 NM between circles; at a range where the circles would sit under 4 px apart none are drawn. Its tray holds **SHOW**, a toggle lit while the ring is on; **PLACE RR**, which arms placement (lit while armed) so the next left click on the map centres the ring there, turns it on and disarms, even when the click lands on an aircraft or its datablock, and which Esc or arming the Rings tool cancels; a **SIZE** spinner that steps the spacing 2, 5, 10, 15, 20 NM; and **RR CNTR**, which returns the ring to the home centre. The commands are `.scope rr on|off`, `.scope rr place`, `.scope rr center` and `.scope rr size <2|5|10|15|20>`; each echoes (`Radar RR ON`, `Radar RR PLACE: click the map`, `Radar RR CNTR`, `Radar RR SIZE 10`). The ring, its size, its placed centre and WX are kept in pref sets. The ERAM profile draws no range ring and its YAAT menus have no RR controls: entering ERAM disarms PLACE RR, a typed `.scope rr` answers `Range rings are not available in ERAM mode`, and the saved ring settings stay and draw again when the Radar switches to STARS or Mixed.

**MAPS** opens a tray with **CLR ALL**, which turns every map off, **SEARCH**, which opens the map search popup, then one toggle per video map labelled with its STARS id and short name (`10 SFO`), your position's map group first in group order, then the rest in STARS id order, and lit while the map is on. The Radar keeps its own map toggles, built from the scenario's facility each time its maps load; maps that were on stay on and a new scenario starts with every map off. When the buttons do not fit the tray wraps onto more rows; it overlays the Radar and never resizes it.

**Map search** is the popup that the STARS DCB's **MAP LIST** tile or the classic MAPS tray's **SEARCH** opens under itself; it lists every video map, not only your position's map group, and it closes when you click outside it, press Esc anywhere inside it, or the maps go away. It is 240 px wide, with a search box ("Search by name or #…", focused when it opens) over one checkbox row per map, `10 SFO`, with a ★ on a favourite. Typing narrows the rows to the maps whose id, short name or full name contains the text. The maps that are on come first, then favourites, then STARS id order; the order is set when the popup opens and when the search text changes, so a map you tick keeps its row. A footer reads `6 of 14 maps · Enter on a number toggles it`: Enter on a number turns that map on or off and clears the box, and a number no map has shows `No map 9999`.

**DB** opens a tray of datablock settings: the toggles **4TH LINE**, **DWELL**, **ATPA DIST**, **ALERT CONES**, **MONITOR CONES** and **CA RING**, then the spinner **CHAR** (`CHAR 14`). **4TH LINE** off removes the ERAM block's line 4 type and destination (HSF notes stay). **DWELL** off stops the hover dwell; a block you locked with a Field-A click still dwells, and the VCI preview still follows the pointer. **ATPA DIST** shows or hides the ATPA in-trail distance on a STARS full block, at the right end of line 2 (`230 25 D/B738 3.2 ID`), and on a EuroScope tag at the end of the altitude line, after the assigned heading; it does not touch the cones. **ALERT CONES** (on by default) draws the cone of an ATPA pair in the Warning or Alert state, and **MONITOR CONES** (on by default) that of a pair in the Monitor state. **CA RING** (on by default) draws the ring of an ERAM conflict pair on each member; it leaves the 3 NM ring of a STARS pair and the CA line alone.

**CHAR** is the datablock point size, 8 to 24; roll the wheel over it, wheel up for larger, and it stops at the limits. The ERAM Master Toolbar has no CHAR control: there, set it with `.scope db char` or your preferences (FONT steps sizes above it: see **ERAM font sizes**). It sizes only the datablocks drawn in **Compact** text (the system monospace font); a kind set to **Realistic** text in **Settings › Appearance › Radar datablock text** draws in Terminus Bold at CRC's size for it and ignores CHAR. ATPA DIST and CHAR start from your preferences when the Radar opens (unless a saved state brings others) and never write back to them, and a later preference change does not reach an open Radar. The ERAM Master Toolbar's **DB FIELDS** menu also has **SAT COMM** (off by default): on, an ERAM block puts `*` after the callsign of a satcom-equipped flight (ICAO equipment `J5`–`J7` or `M1`–`M3`). The other CRC DB items (LDR DIR, LDR, CWT, REQ ALT, PORTAL) are not built.

**VIEWS** is the button after DB. Its tray holds the toggles **SSA**, **LA/CA/MCI**, **RPO QUEUE**, **CRR**, **WX REPORT**, **ALTIM SET**, **CODE**, **POS CHECK** and **EMERG CHECK**, each lit while its view is open (the last two share one view, so only the list it shows is lit; see **ERAM check lists** below); a press toggles the view, or switches the Check List view to the other list, and keeps the tray open. The views sit in a dock, a 360 px column down the right of the window under the bar, which is hidden until a view is docked in it. Opening or closing it keeps the Radar's scale, so the RANGE shown follows the Radar's width, as when you resize the window.

Each view's card has a **–** button that closes it. The window first opens at 1460×800.

The **SSA** card (open by default) opens floating on the Radar, 8 px from its top-left corner, so the dock column stays hidden until you dock a view. It has two lines, as in CRC. Line 1 is the real-world UTC time as `HHmm/ss`, with or without a scenario; it keeps running while the scenario is paused. Then the primary airport's altimeter (`30.02`, or `--.--` with no weather) and the airport; with no primary airport it is the time alone.

Line 2 is `OK/OK/NA FUSED` and the range (`FUSED 40NM`), or `NA/NA/NA` in red when you are not in a room with an active position. It refreshes every second.

The **LA/CA/MCI** card lists one row per conflict pair, the two callsigns sorted and joined by `*`, then its label (`AAL22*UAL1        CA`). The label is `CA` for a STARS pair, `MCI` for a STARS pair with a Mode C intruder (an untracked target with no flight plan), `ERAM` for an ERAM pair and `ERAM MCI` for an ERAM pair with an intruder. An MCI row shows the intruder's beacon code in place of its callsign, and a STARS pair you suppressed (CASUP) is listed dimmed. It lists the pairs whatever the "show conflict alerts" preference says, but a STARS pair only when the facility you are acting at owns one of its two aircraft, or is a child STARS facility of an owner (an OAK controller sees the pairs NCT owns): a pair no STARS facility owns is not listed, and the Radar does not draw it either. A handoff or assume on an open alert moves it to or from your list and Radar.

With "Show conflict alerts" on, the Radar also draws the alert, and a track in a conflict pair draws its block Full at any zoom level. A STARS pair shows the CA line flashing, steady at half brightness while the pair is suppressed and steady at full brightness once acknowledged, and a 3 NM ring around each member at the ALERTS brightness (half while suppressed).

A track drawn with the ERAM block in an ERAM pair flashes its whole block, and draws a ring of 5 NM (3 NM when both aircraft are at or below FL230) while CA RING is on; an MCI pair's intruder keeps its normal block and draws no ring.

A CA inhibit (`CA K`, F11) typed on the Radar answers `CA INHIBITED (student display)` or `CA ENABLED (student display)`, and an inhibited track's STARS full block shows a filled triangle after the callsign.

The **RPO QUEUE** card (`.view rpoq on|off|dock`; it starts closed, and sits after the other two in the dock) is titled `PILOT LENS · RPO QUEUE {n}`, n being its row count, and lists what the RPO must answer or watch. Check-in rows come first, by callsign, by the same rules as the pilot lens's CHECKIN tag: `{CS} calling {KIND} !` (an open request), `{CS} not checked in (VCI lit) !`, `{CS} not checked in (no VCI) !` and `{CS} checked in, VCI not set`. Then one row per queued pilot command still waiting on its trigger, by callsign: `{CS} {reason}: {command} wait`, the reason as in the Pending Cmds column (`in 0:42` counts down live). A left click on a row selects that aircraft; nothing is sent.

The **CRR** card (`.view crr on|off|dock|tear`; ERAM's continuous range readout) starts closed, sits after RPO QUEUE in the dock and is read-only; ERAM's declutter level 2 hides it while it stays open. It lists each CRR group's label in the group's colour, then its member aircraft as callsign and distance to the group's point, nearest first.

**ERAM weather, altimeter and beacon code lists.** The Radar answers these entries itself, sending nothing to the server:

- `WR <station>` adds the station (three or four letters or digits) to the **WX** view's list, or removes it, answered `ACCEPT`, `WEATHER STAT REQ`.
- `WR R <station>` prints the room's METAR for the station in the Response Area, or answers `NOT ADAPTED` when the room has none.
- `AR <station>` adds the station to the **ALTIM SET** view's list, or removes it, answered `ACCEPT`, `ALTIMETER REQ`.
- `QB` with only four-digit codes (`QB 1200 4601`) adds each code to the **CODE** view's list, or removes it, answered `ACCEPT`, `BC LIST UPDATE`. A code with an 8 or 9 answers `BCN CODE FORMAT`; an entry of more than nine different codes, or one that would take the list past nine, answers `MESSAGE TOO LONG` and changes nothing. Any other `QB` goes to the server. **RADAR FILTER**'s SELECT BEACON, PR LDB and UNP LDB act on these codes.

A badly formed station answers `<station> FORMAT`, and `WR` or `AR` with too few or too many words `MESSAGE TOO SHORT` or `MESSAGE TOO LONG`.

The views are cards titled **WX**, **ALTIM SET** and **CODE** (`.view wxr|altim|code on|off|dock|tear`; VIEWS > **WX REPORT**, **ALTIM SET**, **CODE**). They start closed and are read-only.

**WX** and **ALTIM SET** list the newest station first: the station (a US one without its K), the METAR's time as `HHmm`, then the report (cut at 240 characters) or the altimeter setting without its first digit, with `-M-` when the room has no METAR for the station. **CODE** lists the codes in the order added, each followed by a period.

**ERAM check lists.** The ERAM toolbar's **CHECK LISTS** button opens **POS CHECK** and **EMERG CHECK** side by side, and the classic bar's VIEWS tray holds toggles of the same names. Both show in one view, the Check List view: a button, pressed with the left or middle button on the ERAM toolbar, shows its list, switches the open view to it, or closes the view when its list is the one shown, and only the shown list's button is lit. The lists are the ARTCC configuration's ERAM position relief and emergency check lists.

The card is titled **POS CHECK** or **EMERG CHECK** and first opens floating near the top-left, with the items in the configuration's order in light gray on black; a list with no items shows only the title. A left or middle press on an item turns its gray highlight on or off. Highlights survive closing and reopening the same list, and are cleared when the view switches to the other list or the lists load again. `.view check pos` and `.view check emerg` show a list, and `.view check on|off|dock|tear` works as for the other views (`on` reopens the last list shown, POS CHECK at first). A pref set keeps the view's place but never saves it as open, and loading a set neither opens nor closes it.

A track drawn with a Full or dwelled ERAM block (on Mixed, an ERAM-owned track) whose aircraft is in an existing CRR group also shows a **range data block** beside its target symbol: the distance in NM to the group's point (`>999.9` past 999.9), in the group's colour (green, coral, yellow or white), at FDB brightness lifted by DWELL as the block is. Its side follows CRC's range data block table from the block's leader direction. STARS and EuroScope blocks, limited blocks and ground targets show none.

The **RUNDOWN** list sits at the Radar's top-left, below the entry preview: every STARS coordination (RD) list in the room, merged, whichever position you are working. Each row starts with its channel, then CRC's coordination line (time, line number, `+`, callsign, aircraft type, beacon code, category, exit fix, then the message or `RECALL`). Rows draw in lime green and a row that needs attention in yellow; a blinking row dims to a quarter brightness in its off phase, and countdowns follow the simulation clock, so a paused sim holds them. With no rows nothing is drawn. Drag any line of the list with the left button to move it; it stays on the Radar, and the new place is saved with the Radar's pref set and its saved state. Right-click a row to open that entry's coordination menu: Acknowledge, Release, Recall, Hold…, Modify…, Delete, Move up and Move down, each greyed when it does not apply to the entry's status (or, for the moves, its place in the list). A command is sent as the position the channel names: the receiver for Acknowledge, the sender for the rest. Hold… and Modify… ask for their text in a small box at the click point; Modify… opens it filled with the entry's current message, all of it selected, so typing replaces it. Enter sends, Esc or a click outside sends nothing; Hold… with empty text sends the hold alone, Modify… with empty text sends nothing. A right-click on the title or past a line's text is the map's. The same lists are in the [Rundowns window](#hold-for-release), where a right-click opens the same menu. This is not the hold-for-release rundown, which is in that window too.

**PILOT LENS** is the button after VIEWS: overlays drawn from what the simulation is doing rather than from what the controller's display shows, off until you turn them on. The button is lit while the lens is on or its tray is open. Its tray holds four toggles, each lit while on: **ON**, the lens's master switch (`.scope lens on|off`), **PATH**, the intent path (`.scope lens path on|off`), **QUEUE**, the queued-commands badge (`.scope lens queue on|off`), and **CHECKIN**, the check-in tag (`.scope lens checkin on|off`). Each overlay draws only while ON and its own toggle are on.

With the lens and PATH on, the selected aircraft's intent path draws, and so does the path of every track you have toggled with `.scope lens path <callsign>`. A path draws in magenta, over the targets and blocks and under the measure lines, on every drawn track: a dashed leader from the symbol to the route, solid legs, a diamond at each named fix with its name and its crossing restrictions (a latent one, published but not in force now, underlined with a short dash), the shapes the server sends for the route, and a dashed tail with an arrowhead where the aircraft flies a heading. The tail starts with the aircraft's own turn: a dashed arc leaving the aircraft on its present heading and turning the way the simulation will turn it onto the assigned heading, as tight as the aircraft's ground speed and turn rate make it (a TRATE or a pattern's turn rate included), then the 5 NM arrow on the assigned heading. It is a straight arrow when the aircraft is already within 3 degrees of the heading, or is at 30 kt or less.

With the lens and QUEUE on, every drawn track whose aircraft has pending queued pilot commands (those still waiting on a trigger or deferral, not the block executing now) shows their count in magenta, in a box 6 px left of and 6 px below its target symbol; LENS 0 hides it. Hover the count to see the pending lines verbatim, each with its `[n]` prefix, in a dark box below it; a symbol under the pointer dwells instead, and the badge has no click action.

With the lens and CHECKIN on, a track can show one magenta tag, 6 px right of and 6 px below its target symbol, the first of these that holds: `CALL <KIND>` when the pilot has an open request (the request's kind in capitals); `VCI NO CALL` when your ERAM VCI is lit on the track but the pilot has not called; `NO CALL` on a track you own whose pilot has not called; `VCI UNSET` on an ERAM viewer's own track whose pilot has called, with no open request and the VCI not lit. A track nobody owns or another position owns shows only `CALL` and `VCI NO CALL`. LENS 0 hides it, and it has no hover or click. A track handed to you after its pilot called the previous sector shows `VCI UNSET`, not `NO CALL`.

Toggled tracks are this Radar's own: they are not saved, and drop when their aircraft is removed and on a scenario unload, restart or rewind. The lens's own switches are kept in the Radar's saved state and in pref sets. Nothing is sent to the server.

**BRITE** is the button after PILOT LENS. Its tray holds these spinners, each showing its value in bold: **MAP A** (100), **MAP B** (60), **TARGETS** (100), **FDB** (100), **LINE 4** (0), **ALERTS** (100), **DWELL** (20), **HIST** (100), **VECTOR** (100), **RINGS** (100), **LENS** (100), **LST** (75) and **TEXT** (90). Roll the wheel over one to change it, wheel up for brighter: 5 per step for MAP A, MAP B, TARGETS, FDB, ALERTS, HIST, VECTOR, RINGS, LENS, LST and TEXT (0 to 100), 1 per step for LINE 4 (-20 to 0) and DWELL (0 to 20); a step that would pass a limit stops at it.

MAP A and MAP B dim the video maps by their A or B category (not an ERAM GeoMap's lines, which follow their BCGs: see **ERAM GeoMaps**; MAP B still dims the FIX overlay); TARGETS the position symbols; FDB the leaders, dwell boxes and the datablock text that is not an alert; ALERTS the conflict, no-landing-clearance and ATPA text and the conflict rings; HIST the history dots (under the ERAM profile the target symbols and history follow ERAM's own BRIGHT values instead: see **ERAM brightness**) and VECTOR the vector lines and RINGS the Rings tool's rings and the ATPA cones, and LENS the pilot lens's intent paths, so LENS 0 draws none (DWELL never lifts these four).

LST dims the pinned markers' symbols and labels on every Radar but an ERAM one, and TEXT their labels on an ERAM one. LINE 4 shifts the ERAM block's line 4 down from FDB, so at -10 and FDB 100 it draws at 90.

DWELL lifts everything drawn for a dwelled block toward full brightness, as CRC does: at DWELL 20 a dwelled block draws at 100 whatever its groups say, and at 0 it keeps their dimming. A brightness scales each colour's red, green and blue by value/100 and leaves its transparency alone. The selection border never dims.

Brightness belongs to the Radar and is never sent to the server. It is kept in the Radar's saved state and in pref sets (see **PREF** below), so a Radar with no saved state opens at the defaults.

**PREF** is the button after BRITE. It reads **PREF SR-DAY** while a set is active, or **PREF** alone. Its tray holds one button per saved pref set, the active one lit, then **SAVE**, **SAVE AS**, **RENAME** and **DELETE**. A click on a set loads it.

**SAVE** saves the active set again from the Radar's current state. **SAVE AS** types `.scope pref saveas ` into the command box and focuses it, for you to add a name. **RENAME** types `.scope pref rename <ACTIVE> ` the same way, with the active set's name. **DELETE** deletes the active set. With no active set, RENAME and DELETE say `No pref set is active: use .scope pref saveas <name>`.

A pref set is a named snapshot of the Radar: range, centre, profile, brightness (every BRITE group), whose tracks VECTOR draws on (OWN or ALL), TDM, the pilot lens's ON, PATH, QUEUE and CHECKIN switches, your pinned vector and history values, the DB settings (4TH LINE, DWELL, ATPA DIST, ALERT CONES, MONITOR CONES, CA RING, CHAR, SAT COMM), the maps that are on, the ERAM GeoMap, its filters that are on and the BCG brightness, the ERAM BRIGHT values, the ERAM FONT sizes, the ERAM altitude limits, the ERAM RADAR FILTER toggles and CURSOR SIZE, the `WR` and `AR` stations and `QB` codes, which views are open (except the Check List view) and where each one sits.

It does not hold your dwell locks, the MVA tint, the selection or an open menu. A name is 1 to 16 characters of A-Z, 0-9, `-` and `_`; any letter case, shown in capitals. Windows device names such as CON, NUL and COM1 are refused. A set keeps the datablock setting too (a set saved before it existed loads with the default datablock), and loading it switches the room's datablock setting. A set an older version saved with the EuroScope profile or template loads as the STARS profile with the EuroScope datablock.

Loading a set replaces the Radar's state: the profile switches to the set's and the views open exactly as saved. A saved value that is out of range keeps the current one. A map the Radar does not have is skipped, and the echo names how many (`(2 maps not on this Radar)`). A load made while the Radar waits for the facility's maps applies its maps, range and centre once they arrive.

Sets belong to a facility, the one of your active position's track or listing, and are kept in `%LOCALAPPDATA%/yaat/scope/prefsets/<facility>.json`. Without an active position every PREF action says `No facility: pref sets need an active position`. Pref sets travel in the settings bundle's Scope item (see [Importing and exporting settings](#importing-and-exporting-settings)).

The Radar saves its own state per student position (per scenario with none), not per facility, so changing your active position's facility does not save or restore the view; the active set's name stays only if the new facility has a set of that name.

The Radar remembers its view (range, centre, maps and the rest of the saved state), favourite video maps and favourite METAR stations per student position, in `%LOCALAPPDATA%/yaat/scope/current-position/<CALLSIGN>.json` (`#n` for an extra Radar window n), so every scenario with the same student position (for example `SJC_APP`) shares them. A scenario with no usable student position (none, or one the ARTCC config no longer has) keeps one set of its own under its scenario id, in `current-scenario/<id>.json`. It is saved when you unload the scenario, when another scenario or a recording replaces it, when the Radar's pop-out window closes and when YAAT exits, and it comes back when a scenario or live session with that position loads. A position you have not seen before starts from the defaults: no video maps on, and the profile's starting range and centre (see **RANGE** above). A live session with no student position keeps nothing: it starts from the defaults every load, and METAR stations cannot be starred. Older per-facility (`current/`) files are no longer read or written and stay on disk, and the old per-scenario view settings (`radarSettings`) in your preferences are ignored.

A facility with no saved state keeps the screen as it is and clears the active set. A file that cannot be read is left alone and copied to a `.bak`; a bad entry is dropped with a warning in the client log, and before YAAT next saves a file it read with anything dropped, it copies the original to a `.bak` (keeping an existing `.bak`).

**Typing on the Radar.** A click on the Radar gives it keyboard focus; what you type then shows on the Radar, not in the main command line, which keeps its text and status. Enter runs the entry: a STARS or ERAM entry of the profile's dialect, a `.` dot command, or a YAAT command, which starts with `$` (`$DM 110`, `$ DM 110`, `$UAL1 DM 110`, `$ ** UAL1 FH 270`) and goes to the same command pipeline as the command line, for the selected aircraft unless it names one. An entry that is none of these sends nothing and answers `FORMAT - $ FOR A YAAT COMMAND` on STARS; where the ERAM side answers (see below) it answers the entry's first word and `FORMAT` (`FH FORMAT`). **Backspace** edits it, **Up** and **Down** walk the Radar's own entry history, and on ERAM and Mixed **Ctrl+R** (**Cmd+R** on macOS) recalls the last entry and **Ctrl+Del** (**Cmd+Delete**) clears the response, keeping the entry. Every Radar entry is also added to the terminal command history.

On the STARS profile one unboxed preview area at the top left, below the SSA's default place, shows the kind label (`$ FH fly heading`, `DOT .scope`, `STARS +100 temporary altitude`) and the entry followed by `_`. After Enter an accepted entry shows nothing and the preview clears; only a refusal shows, in the entry's place as a red CRC short code (`NO TRK`, `ILL FNCT`, `FORMAT`), until the next key or Esc. A STARS key that starts an entry (F2, F3, F4, F5, F6, F7, F9, F11, F13, End, Ctrl+F2, Ctrl+F10) shows CRC's prompt (`RP`, `IC`, `TC`, `HD`, `DA`, `F`, `VP`, `CA`, `RD`, `MIN`, `MAP`, `RANGE`) in front of what you type, apart from it: **Backspace** never deletes the prompt, **Esc** cancels the entry, **Up** recalls an entry with its prompt, and a `*T` typed after a prompt is a parameter, not a range/bearing entry. Only a key press starts these commands; typed words are plain text, so typing `MIN` or `INIT` starts nothing. ERAM's keys type their word as text.

On the ERAM and Mixed profiles a message composition box (MCA) sits at the bottom left, with an empty Response Area above it for readouts. The MCA's upper Preview shows the label and the entry with `_` (just `_` when empty); its lower Feedback shows `✓ ACCEPT` and the echo, a red error, or the handler's text, and keeps it while the next entry is typed, until that entry is sent or Esc.

On ERAM and Mixed the Preview has a caret under a character, as CRC's does: `_` while typing overstrikes (the default), `␣` while **Ins** has insert on. **Left** and **Right** move it one character and **Ctrl+PgUp** and **Ctrl+PgDn** (**Cmd+PageUp** and **Cmd+PageDown**) jump it to the start or the end, and to the other end from there. Overstrike replaces the character under the caret, insert inserts before it, a paste goes in a character at a time, and **Backspace** deletes the character left of the caret. **Enter** and **Esc** leave it at the start of the empty entry, and an F-key's seed, **Ctrl+R** and **Up** and **Down** history put it at the end; each of them, and sending the entry, also puts the mode back to overstrike. A click that fills the entry keeps the mode. The 3-line Preview scrolls to show the caret's line. STARS keeps its caret after the text, and **Up** and **Down** still walk the history.

On ERAM and Mixed an entry whose first word is an ERAM verb (`QQ`, `QF`, `LA`, `AM`, `DM`, `SM` and the rest of the ERAM keyboard's) reads as an ERAM entry, labelled `ERAM <verb>`, as do the implied forms: a data block position or leader length with a FLID (`3 UAL238`, `/2 UAL238`, `3/2 UAL238`), `//FLID`, a lone FLID (`UAL238`, `UAL238/OK`) and a sector then a FLID (`26 UAL238`, `C44 UAL238 /OK`, `Q2B UAL238`). Enter sends it to the server (except `MR`, `WR`, `AR`, `QD` and a `QB` of codes only, which the Radar answers itself; see **ERAM GeoMaps**, **ERAM weather, altimeter and beacon code lists** and **ERAM altitude limits**), which runs it as the ERAM keyboard of the position you act as and answers as CRC's ERAM does: `ACCEPT` with the message descriptor and ACID, a readout's text (`QF`, `LA`-`LE`, `UR`, a bare `SM` or `RK`) or one error line. The Radar adds the refusals `NOT IN A ROOM`, `SESSION NOT ACTIVE` (you act as no position), `NOT ADAPTED` (your position is not an ERAM sector) and `NOT SUPPORTED BY SERVER`, and a send that fails answers `NOT CONNECTED` while you are disconnected, else `MESSAGE FAILED`. The records an entry writes, and its line in the terminal, are marked `SCOPE` rather than `CRC`. As on CRC's ERAM keyboard, `[`, `]`, a backtick and `~` in an ERAM entry send ERAM's own up arrow, down arrow, clear-weather and overcast characters, shown in the Preview and response as ↑ ↓ ○ ●; the backtick is what starts a message's text, so `SM 26` then a backtick then the text sends a message. A YAAT command typed on the Radar (`$PUSH ~lat/lon/hdg`, a `$DA` flight data filing) and STARS entries send those keys as typed.

A YAAT command needs its `$`: `$UAL238 FH 270` is a YAAT command, while `FH 270` and `UAL238 FH 270` without it have no label and send nothing, so a command whose first word is also an ERAM verb (`$DM 110`) is never mistaken for the ERAM entry. The preview labels a `$` entry `$ <VERB> <gloss>` (`$ FH fly heading`) in the same amber as before. The ERAM side answers on the ERAM profile, and on Mixed unless a STARS-owned track is selected (or a pending STARS key holds the entry): there a `$` command with no aircraft to act on answers `FLID NOT STORED`, or the command and `FORMAT` (`TAKE FORMAT`) when it needs a selected aircraft. On Mixed the selected track's owner decides the dialect, so with a STARS-owned track selected `QQ 250` is no STARS entry: it has no label and Enter answers `FORMAT - $ FOR A YAAT COMMAND` (the temporary altitude is `$QQ 250`); a click or middle click on a track reads the entry in that track's dialect. When the selected track's owner changes kind (a STARS sector to an ERAM owner, or unowned to owned), the entry's label and preview redraw in the new dialect at once, with no keystroke, also on a Radar opened while the track is already selected. A track clicked into an ERAM entry (a left click fill, a middle click's fill and run, or a Field A middle click's `QF`) is sent as a pick of that aircraft, as CRC sends one, so a callsign ERAM's FLID format refuses typed (`N1234567` answers `FLID FORMAT`) is accepted, and its echo in the terminal names the aircraft. A clicked callsign goes as plain text, not a pick, in an `SM`, `SW` or `WX` entry and at or after the first word holding the free-text marker (the backtick as typed, or ERAM's clear-weather character). Editing the callsign before Enter sends it typed; Esc, Ctrl+R, recalling an older history line and sending the entry drop the pick, while History Up then back Down past the newest line restores the half-typed entry with its pick. A **middle click** on an ERAM block with text in the preview, a `$` entry included, fills the track and runs the entry on that track; on a STARS-owned block it only toggles the highlight. While the room plays back a tape, an ERAM entry asks to take control first, except the readouts (`QF`, `LA`-`LE`, `UR`, a bare `SM` or `RK`), which only answer.

On the STARS profile the preview reads STARS entries and labels them `STARS <first word> <gloss>`, and Enter sends the YAAT command each one stands for (a callsign typed in front names the aircraft, else the selected one is used; `INIT`, `TERM`, `HND`, `MF`, `CA`, `MIN`, `RANGE`, `DA`, `VP` and `CO` below are the key commands, which come from their key, and you type what follows its prompt): `++###` is CRUISE, `+###` TEMPALT, `+text` or `+` SP2, a bare digit `1`-`9` plus a slew LDR (without a slew it goes to quicklook and answers `NOT SUPPORTED`), `###` (not `000`) PRA, `<id>*` PO, `UN` PORJ, `**` plus a slew POHO when a point-out is pending to you, else FQL to your own TCP, `**<tcp> …` FQL, `INIT [callsign]` TRACK, `TERM [callsign]` DROP, `HND <id> [callsign]` HO, bare `HND` ACCEPT for an incoming handoff only (the slewed track, else the one nearest the home centre, else `NO FLIGHT`; it no longer cancels an outbound handoff), `MF Y <callsign> <text>` SP1 (`MF Y <callsign> ###` PRA, `MF Y <word>` sets the slewed track's SP1 to that text; with nothing slewed the word is a callsign whose SP1 it clears (`NO TRK` when no aircraft has it), `MF Y +text` SP2), `MF L<d>` plus a slew LDR for that track (with nothing slewed it sets the default for all owned tracks), `MF L<d> <callsign|beacon>` LDR for the track found (`NO TRK` when none matches, `DUP TRK` when several do), `MF R [callsign]` `.scope ptl` (bare `MF R` is the selected track), `CA K [callsign]` CAINH and `RANGE <n>` `.scope range` (a decimal 0.125-256; out of range answers `RANGE LIMIT`, anything unparsable `FORMAT`). The MULTI FUNC letters are glued to what follows (`MF L3`, `MF R`, `MF Y`). A click on a track counts as the slew for these entries, and a left click on a track with a supported STARS entry in the preview, as CRC does, runs that entry on the clicked track and clears the preview instead of only filling its callsign (a dot command such as `.FF` runs with the callsign appended; the two-click entries, `MIN` and the implied `*`, and a `*T` line's slew still only fill, and an ERAM entry or an empty preview fills and selects as before; typing the callsign and pressing Enter still works), and errors use CRC's categories: `FORMAT`, `ILL TRK`, `NO FLIGHT`, `RBL ID`, `CAPACITY`, `RANGE LIMIT`, `NO TRK`, `DUP TRK` and `NOT SUPPORTED`.

`*J<size>` and `*P<size>` plus a slew set that track's J-ring and cone through `.scope rings` (size 1-9 with an optional .1-.9, or 10-30; without a slew it answers `FORMAT`); a bare `*J` or `*P` plus a slew removes it (with no track clicked it answers `FORMAT`, and a track with no such ring `ILL FNCT`). `*T` entries follow CRC's grammar and draw range/bearing lines (see [Measuring distance and bearing](#measuring-distance-and-bearing)). `MIN` takes no typed callsigns (`FORMAT`); its tracks come by click only. `VP` is sent to the server as the VFR plan function (see F9 in the Radar keys table) and `DA <text>` as its flight data function (see F6), where a typed `DA` is CRC's STARS DA and YAAT's pilot `DA` needs `$DA`; an accepted `VP` or `DA` shows the server's two plan readout lines in the response area with no echo until the next key typed, and a refusal shows its error. `MAPS 10` toggles video map 10 (the map's STARS id), shows no answer and closes the DCB MAPS page; an unknown number answers `ILL MAP` and keeps the page, and bare `MAPS` or other text answers `FORMAT`. Any other STARS shape labels `STARS <first word>` and answers `NOT SUPPORTED`: every entry led by `/` (no longer sent as chat), `TERM ALL`, `**ALL`, `000`, `++000`, the other `MF` letters and `CA` with another letter. F3, F4, F5, F6, F7, F9, F11 and End start an entry with `INIT `, `TERM `, `HND `, `DA `, `MF `, `VP `, `CA ` and `MIN ` on STARS, and F1-F9, Shift+F1, Shift+F2, Shift+F7 and Shift+F8 start `QF `, `QP `, `QT `, `QX `, `QZ `, `QU `, `QL `, `QQ `, `QB `, `DM `, `QD `, `WR ` and `QR ` on ERAM (Home starts `.CONTACTME ` and Ctrl+F6 `.FP ` on both, and STARS's Ctrl+F4, Ctrl+F9, Ctrl+F11 and Ins start `LLL `, `RR `, `WX ` and `PREF `), replacing what the preview held, the STARS ones with CRC's prompt; typing the word starts nothing. On the Mixed profile these keys read the selected track's dialect: the track's owner starts its own entry and the other dialect's track leaves the key alone. With no track or an unowned one, a key both dialects bind (F3, F4, F5, F7) passes on, F11 and End still start the STARS entry and the ERAM-only keys start the ERAM entry.

**Minimum separation (`MIN`).** On the STARS profile (and on Mixed while no ERAM-owned track is selected), press **End** (the `MIN` prompt shows), then left-click two tracks: the second click runs it, no Enter needed. Typed callsigns answer `FORMAT`, as CRC takes MIN's two tracks only from clicks. The Radar projects both aircraft along their current ground track and speed and shows how close they will get laterally. A converging pair draws a line from each track to its predicted point and between the two points, a small dot at each, and the closest distance boxed between them (`1.41 NM`). A pair that does not close draws a line between the two tracks and a box reading `NO XING` over the distance now. No time and no altitude are shown. The readout follows both aircraft as they move; it draws white over the tracks, as the measure lines do.

One pair shows at a time: a new `MIN` replaces it, and `MIN` with Enter clears it. It also goes when either aircraft is deleted, when an aircraft has no ground speed or track (entering such a pair answers `No track data`, YAAT's own answer: CRC clears an invalid pair silently), and on a scenario unload, restart or rewind. It is never saved. `MIN`, one track and Enter answers `Must click two tracks.`; clicking the first track again answers `Both parameters refer to the same track.`; a second click after the first track has left the display answers `First track not displayed when second track selected.` ERAM has no `MIN`.

On the STARS profile `UN` rejects a point-out and Unpause is `$UN`; Circle Airport is `$CA`, as bare `CA` is no longer read. A `$ ** <command>` override entry is labelled as its YAAT command on every profile.

**Esc** on the Radar does the first that applies: cancels a view move, else takes the measure prompt and cancels the measuring tool (when nothing is typed), else cancels a heading vector being drawn, else cancels a route being drawn (only closing the waypoint-condition popup when one is open), else clears the entry and response, else cancels the measurement anchor this Radar placed (or the armed tool with no anchor down, when this Radar is the active surface), else disarms the Rings tool. **Ctrl+Shift+T** is still TDM. **Ctrl+M** (Cmd+M on macOS) arms the [measuring tool](#measuring-distance-and-bearing): the Radar's response shows `Measure: click the first point or aircraft (Esc to cancel)`, or `Measure: all 15 measurements in use — clear one first` when every slot is taken. The prompt clears when the tool is disarmed anywhere. The focus-command-input key and the pop-out keys also act in the Radar window.

Measure lines placed on the Radar draw white over the tracks, with each readout clear of the blocks. Ground lines do not show on the Radar, and Radar lines show only there. They share the 15-slot pool, are never saved, and survive the main window's Radar popping out and back and its unload, restart and rewind clear; closing an extra Radar window drops the lines and anchor it held; `.norbl` and `.rbl N` reach them. Points are placed by pointer on the Radar too: hold **Alt** and drag from one point or aircraft to another to place a line, armed or not; an Alt-click released within 5 px anchors the line and arms the tool, so a plain click completes it. While the tool is armed a left click picks an endpoint (an aircraft under the pointer latches), ahead of the Rings tool, the preview fill, field menus and the ERAM dwell-lock toggle, and a right click cancels it (`Measure cancelled` in the status line), opening no menu and starting no pan. Moving the pointer after the first pick, or during an Alt-drag, draws the half-placed line to the cursor. The Radar's response shows each pick's feedback as well as the status line: `Measure: click the second point or aircraft (Esc to cancel)`, then `Measurement ...` with the reading, or the error `Measure: all 15 measurements in use — clear one first`.

**Floating views**: a left press on a view card's title starts the move, a gold outline follows the pointer, a click drops the card at the nearest corner and Esc cancels. A floating card has a dock button **▸** (named "Dock") that sends it back to the dock. A card's close and dock buttons do not take keyboard focus, so what you type after clicking one still goes to the Radar's entry. A view keeps its floating place when you close it and open it again.

Every toolbar action is also a command typed in the command box, and the status line echoes it: `.scope range <0.125-256>` (`<0.25-1300>` under ERAM), `.scope profile <stars|eram|mixed>` (echoes `Radar profile ERAM`; `.scope profile euroscope` is retired and answers `retired: use .scope datablock euroscope`; the old `.scope template` is retired and answers `retired: use .scope profile`), `.scope datablock <default|euroscope>` (echoes `Radar datablock EUROSCOPE`),

`.scope brite <group> <value>` (the group is `mapa`, `mapb`, `targets`, `fdb`, `alerts`, `hist`, `vector`, `rings`, `lens`, `lst`, `text`, `line4` or `dwell`; `.scope brite fdb 80` echoes `.scope brite fdb 80`), `.scope brite bcg<1-40> <0-100>` (one ERAM GeoMap BCG's brightness; echoes `.scope brite bcg3 40`), `.scope brite default` (resets every group to its default, every BCG to 12 and the ERAM BRIGHT values to CRC's defaults; ERAM's Ctrl+Shift+B), `.scope rdb <45|90|135|180|225|270|315>` (how far round from the leader ERAM's range data blocks turn, 180 at first, saved in a pref set and the Radar's saved state, an old file reading 180; ERAM's Ctrl+Shift+O runs it with the next offset; echoes `.scope rdb 90`), `.scope declutter <0-3>` (ERAM's declutter level, see Declutter; ERAM's Ctrl+Shift+D steps it; saved in a pref set and the Radar's saved state; echoes `DECLUTTER 2`),

`.scope map <starsId> <on|off>`, `.scope map clear`, `.scope others <full|partial>` (echoes `Radar others FULL (pinned)`), `.scope vector <0|0.5|1|1.5|2|2.5|3|4|8>` (echoes `Radar vector 2 MIN (pinned)`), `.scope vector <own|all>` (echoes `Radar vector OWN` or `ALL`; never pins),

`.scope hist <0-10>` (echoes `Radar history 5 (pinned)`), `.scope auto` (echoes `Radar AUTO`), `.scope rings <jring|cone> <size> <callsign>` (size 1.0-9.9 in tenths or 10-30 whole; echoes `Radar J-ring 3.0 nm N123AB`, or `Radar cone 5.0 nm N123AB removed` when the same size was already there),

`.scope rings <dri5|dri3> <callsign>` (echoes `Radar DRI 5 nm N123AB`; DRI 3 above FL230 answers `DRI 3 needs FL230 or below`) and `.scope rings clear [callsign]` (echoes `Radar rings cleared`).

`.scope ptl <callsign>` toggles that track's predicted track line, drawn as its vector at the VECTOR length whatever VECTOR OWN or ALL says (none at 0 minutes or when the track is stationary; never saved, cleared on unload, restart and rewind; echoes `Radar PTL N123AB`, or `Radar PTL N123AB removed`) and `.scope ptl clear [callsign]` removes one or all (echoes `Radar PTL cleared` or `Radar PTL cleared N123AB`).

`.scope bar <hide|show>` hides or shows the Radar bar (echoes `Radar bar hidden` / `Radar bar shown`). A callsign that matches no aircraft answers `Unknown aircraft: <typed>`.

The pilot lens has `.scope lens <on|off>` (echoes `Radar lens ON` or `Radar lens OFF`), `.scope lens path <on|off>` (echoes `Radar lens path ON` or `Radar lens path OFF`), `.scope lens queue <on|off>` (echoes `Radar lens queue ON` or `Radar lens queue OFF`), `.scope lens checkin <on|off>` (echoes `Radar lens checkin ON` or `Radar lens checkin OFF`) and `.scope lens path <callsign>`, which toggles that track's intent path (echoes `Radar lens path UAL1`, or `Radar lens path UAL1 removed`); a callsign that matches no aircraft answers `Unknown aircraft: <typed>`, and any other shape `Usage: .scope lens <on|off> | .scope lens <path|queue|checkin> <on|off> | .scope lens path <callsign>`.

The same goes for `.scope tdm <on|off>` (echoes `Radar TDM ON` or `Radar TDM OFF`), `.scope mva <on|off>` and `.scope lock <on|off>` (each echoes as typed), `.scope center` (echoes as typed, or answers `The Radar has no home centre yet`), `.scope db <4thline|dwell|atpa|alertcones|monitorcones|caring|satcomm> <on|off>` and `.scope db char <8-24>` (the DB echo is lowercase), `.view <ssa|ca|rpoq|crr|wxr|altim|code> <on|off|dock>` (any letter case) and `.view <ssa|ca|rpoq|crr|wxr|altim|code> tear <tl|tr|bl|br> <dx> <dy>`, and for the Check List view `.view check pos|emerg|on|off|dock`.

The pref set verbs are `.scope pref save`, `.scope pref saveas <name>`, `.scope pref load <name>`, `.scope pref rename <old> <new>` and `.scope pref delete <name>`; each echoes its canonical text, with the set's name in capitals.

`.view <ssa|ca|rpoq|crr|wxr|altim|code> tear …` opens the view if it is closed and floats it at that place, and `.view <ssa|ca|rpoq|crr|wxr|altim|code> dock` opens it if closed and docks it; both echo. `.view check tear …` and `.view check dock` do the same for the Check List view.

A bad value answers `Usage: .scope range <0.125-256>` (`<0.25-1300>` under ERAM), `Unknown Radar profile '<id>'`, `Usage: .scope profile <stars|eram|mixed>`, `Unknown Radar datablock '<id>'`, `Usage: .scope datablock <default|euroscope>`, `Unknown video map: <id>`, `Usage: .scope map <id> <on|off> | .scope map clear`, `Unknown Radar DB item: <item>` (also for an unbuilt item)

`Usage: .scope others <full|partial>`, `Usage: .scope vector <0|0.5|1|1.5|2|2.5|3|4|8> | .scope vector <own|all>`

`Usage: .scope hist <0-10>` `Usage: .scope tdm <on|off>`, `Usage: .scope mva <on|off>`, `Usage: .scope lock <on|off>` and `Usage: .scope center`.

Further bad values answer `Usage: .scope db <4thline|dwell|atpa|alertcones|monitorcones|caring|satcomm> <on|off> | .scope db char <8-24>`, `Usage: .scope brite <group> <value>: mapa, mapb, targets, fdb, alerts, hist, vector, rings, lens, lst, text 0-100; bcg1-bcg40 0-100; line4 -20-0; dwell 0-20 | .scope brite default`, `Usage: .scope rdb <45|90|135|180|225|270|315>`, `Usage: .scope declutter <0-3>`, `Usage: .scope rings <jring|cone> <1.0-9.9|10-30> <callsign> | .scope rings <dri5|dri3> <callsign> | .scope rings clear [callsign]`, `Usage: .scope ptl {callsign} | .scope ptl clear [callsign]`, and `Usage: .view <ssa|ca|rpoq> <on|off|dock> | .view <ssa|ca|rpoq> tear <tl|tr|bl|br> <dx> <dy>`.

The pref verbs answer `Usage: .scope pref save | .scope pref saveas <name> | .scope pref load <name> | .scope pref rename <old> <new> | .scope pref delete <name>`, `Pref sets are not available`, `No facility: pref sets need an active position`, `Unknown pref set: <typed>`, `Pref set exists: NAME`, `Bad pref set name: <typed> (1-16 of A-Z 0-9 - _)`, `No pref set is active: use .scope pref saveas <name>` and `Could not save pref sets: <message>`.

A load that skips maps appends ` (N maps not on this Radar)`, or ` (its maps apply once the Radar's maps load)` while the Radar waits for the facility's maps.

A bare `.scope` prints the usage. Typed `.scope` and `.view` commands always act on a Radar: the one you last focused, else the main Radar.

`.view` echoes (`.view ssa on`) even when the view is already in that state. Typed `.scope` and `.view` commands go into the command history; toolbar clicks do not. `.scope` and `.view` are YAAT commands, so they win over a CRC alias of the same name; type `CRC .scope` or `CRC .view` to reach the alias.

A track drawn with the ERAM block (the ERAM profile, and the ERAM-owned tracks of Mixed and its unowned ones beyond 120 NM) looks like CRC's ERAM display, all in ERAM yellow (but for the white point-out `A` below), with the STARS and EuroScope tracks of a Mixed Radar unchanged.

Its target is a glyph for its state: `\` for a beacon return with a correlated flight plan, `/` for one without, a V for code 1200, three bars while it idents, an X or a + for a primary return (a transponder on Standby or Off), and nothing while the track coasts. Under the ERAM look with a viewer position, a primary return is hidden until something brings it back (see **ERAM RADAR FILTER**). A Mode C intruder draws an I, a beacon eligible for reduced separation a filled dot, and a weak primary return a short bar (a YAAT stand-in: CRC has no image for it).

A Full block adds a track symbol over the glyph: a diamond when the track is correlated with a destination, otherwise a D, a hash while coasting, or a bow-tie when frozen.

A Full block's leader starts a few pixels out from the symbol and runs up and right to the block's third row; a Limited or Partial block has no leader and sits just right of the glyph. Glyphs scale with the display scale. HIST shows the past targets as dim glyphs; after a replay seek the trail shows the current glyph on every dot.

The ERAM block keeps the STARS first line, except that it has no VFR `*` (its `*` is the SatComm star, shown while **SAT COMM** is on), and puts the ERAM altitude first on line 2 (assigned altitude, then the reported one, with a climb or descent arrow when the aircraft is changing altitude). Line 2 holds nothing else but the altitude-mismatch mark below: no ground speed, type, ATPA distance or ident `ID`.

When the aircraft's ERAM plan altitude and its filed altitude are both set and differ (not for a VFR or on-top plan), a `≠` in the block's colour follows the ERAM altitude, marking that the ERAM and STARS displays disagree; the Limited ERAM block and the STARS block carry no mark.

Every Full ERAM block has a line 3: the aircraft's CID, followed directly by Field E. By default Field E is the destination's ERAM airport letter (a space when it has none) and the ground speed in knots as three digits, at most 999 (`123A005`, `123 250`).

A special status replaces that default (`123HUNK`), the first that applies: a special-purpose code (`HIJK`, `RDOF`, `EMRG`, `ADIZ`, `AFIO`, `LLNK`), `H` and the handoff peer's id (`H-40`, `HUNK`), `O` (`K` when force-taken) and the acceptor's id for a handoff just accepted (shown only to the sector that handed off), the reported code on a beacon mismatch, `NONE` when a track with an assigned code has its transponder on standby or off, `FRZN`, then `CST` for a coasting or out-of-coverage track.

For a handoff to a STARS facility, the id follows the format your ARTCC's configuration gives that facility (at ZOA, `HQ2B` for NCT's 2B).

The handoff, `CST` and special-purpose texts blink (the last only on a correlated track, for a short time), never while the block is in conflict; the rest are steady. While a heading, speed or free text is set, a ↴ follows Field E. Line 4 shows the free text, else the heading and speed, else the heading or the speed alone, else the aircraft type and suffix (`B738/L`), else a destination of four characters or fewer; it is absent when none applies.

A Full or dwelled block also marks an ERAM point out above line 1, in the column left of the text, as CRC does: a yellow `P` while a point out from your ERAM sector is pending, or one to your sector is unacknowledged, and a white `A` when every point out shown is from your sector and acknowledged. A point out that has been cleared on the R-side shows nothing, and with no ERAM position there is no mark. A click on the mark selects the aircraft, as on the rest of the block, and clears nothing.

The separate squawk-mismatch line and the STARS owner and scratchpad text do not appear in the ERAM block. Left-click a target or block to select that aircraft everywhere; **Ctrl+click** (**Cmd+click** on macOS) a target or block opens that aircraft's flight-plan editor instead of selecting it; a left click on empty map clears the selection (not while the Rings or measuring tool is armed, or when the click fills the entry); right-click opens the same aircraft menu as the other views, on the button's release, so a right-drag that starts on a target or block pans and opens no menu (with the **Display** submenu and **Draw route** last under All commands, and **Settings for this view…** at the end; Display has **Hide datablock** / **Show datablock**, **Reset datablock position**, **Show nav route** / **Hide nav route** (which turns the pilot lens and its path on when needed and pins that track's path), **Measure from** / **Measure to**, **Leader direction**, **J-ring** and **Cone** as check-marked toggles of the Radar's own rings, and **Blank** / **Unblank**), and where several targets stack under the click a picker lists them so you choose which one's menu opens; right-click on an empty spot opens the point menu (the point's bearing and distance from the selected aircraft with a quick strip of Fly heading, Direct to, Hold, Left 360s, Right 360s and Warp here when one is selected, the point's FRD and **Copy FRD**, **Measure from here** / **Measure to here**, **Remove measurement** near the click and **Clear measurements**, the MVA altitude inside an MVA sector, **Show all datablocks** and "Settings for this view…"); right-drag pans and the wheel zooms.

**Moving and hiding blocks.** Drag a datablock to move it; it stays where you drop it, and a plain click moves nothing. **Shift+click** a target symbol, or a block where no click has an action (the STARS callsign line, say), to hide its block and leader, and Shift+click again to show it. A hidden block still shows while its aircraft is selected, and the symbol stays. A press on an ERAM Field A, an HSF or VCI indicator or a field with an action keeps its own behaviour (Field A can still be dragged). Moved and hidden blocks last for the session only: unloading, restarting or rewinding the scenario brings them back. The aircraft menu's Display submenu has **Reset datablock position** and **Show datablock**; **Show all datablocks** in the right-click menu on an empty spot of the map shows every hidden block. With **Sync leader-line direction** on, a track drawn with a STARS block sits on the side of its symbol the student set until you drag it.

**Middle-click and filling the preview.** With text in the Radar's preview, a left click on a target or block fills that track into the entry and selects it, with no field menu and no hold toggle: a `$` entry gets the callsign right after the `$` (and after a `**` override, replacing a callsign already there), any other entry gets ` CALLSIGN` appended; a left click on the map appends the point as an FRD (or `//DDMMN/DDDMMW` where none is near). A dot command (`.FP `, say) in the preview takes no click: a click on the map leaves it unchanged and runs nothing.

With an empty preview on ERAM (no pending key, the Rings tool not armed), a left click on a target puts that track's callsign in the preview, as CRC's ERAM does, and selects it; a click or drag on its data block selects or moves the block as before.

A click on the track the entry already names (first in a `$` entry, or as its last word) acts as with an empty preview. Middle-click on an ERAM block, cells included, with text in the preview fills the callsign and runs the entry.

With an empty preview, middle-click on the HSF indicator or VCI cell runs its toggle, and on a field with a menu (altitude, the default Field E's ground speed, a line-4 token, a special Field E) opens that field's menu or popup, as a left click does; Shift does not change a middle click. Middle-click on Field A with an empty preview runs `QF {callsign}`, answered `NOT SUPPORTED` for now; elsewhere on the block it does nothing.

Middle-click on a STARS or EuroScope block (a Mixed track owned by a STARS position too) acts as a left click on the track when the preview holds text or a pending key (press F3, then middle-click, to initiate control), and toggles that block's highlight on this Radar when the preview is empty. With the EuroScope datablock, a middle click with text typed follows the profile (an ERAM or Mixed profile fills the track and runs the entry), and with nothing typed the EuroScope block, which toggles its highlight. Middle-click on the map, on an ERAM or Mixed Radar with text in the preview, appends the point and runs the entry; otherwise nothing. With the Rings tool armed a middle-click does nothing, and a left click places a ring.

On STARS blocks, with "mark student limited datablocks" on, the `(LDB)` or `(PDB)` marker shows after the callsign, and with type-mismatch hints on, the type token draws amber when the aircraft's actual type differs from its filed type (EuroScope tags show neither).

In both styles a squawk mismatch keeps the reported code solid while the assigned code dims on the blink off-phase, a standby or off transponder's altitude is struck through, and an airborne IFR aircraft's altitude draws red below the MVA for its position and amber within 100 ft of it (not on an approach): see [Minimum Vectoring Altitude awareness](#minimum-vectoring-altitude-awareness).

Block, leader and symbol colours: the RPO assignment tints apply when enabled, the student scope's colours show with student colour sync on, selection is the white border (the block text keeps its colour), and a coasting live-traffic shadow draws at half strength. A live-traffic shadow's symbol draws dashed. The Radar takes the MVA hints default for the student's position type each time the facility's maps load; the **MVA** tile turns the tint on or off from there.

Moving the pointer within 8 px of a track's symbol, or onto its block, dwells the block: it draws on top at full strength with a thin box in the block's colour around it, and releases when the pointer moves off it or leaves the Radar; panning keeps it. Clicks select as before (an ERAM callsign click also toggles your hold, below). When the ERAM and STARS altitudes differ, the dwelled block also shows the other side's altitude on a line under line 2: `STARS 350` on an ERAM block, `ERAM 240` on a STARS block (EuroScope tags show none).

On an ERAM block, left-clicking the callsign (Field A) of the block you are selecting also holds it at the dwelled view, and clicking it again releases the hold; STARS and EuroScope blocks have no lock. The hold is yours alone: it shows on your Radar only, never on the student's CRC display, and it works without an ERAM position picked with `AS`. A block the student locked in CRC also shows dwelled for the sector you act as, and your click cannot release that one.

Resting the pointer on the VCI cell left of a Full or dwelled ERAM block lights the VCI glyph without dwelling the block, again only with an ERAM position.

On a Full ERAM block, a left click on the HSF indicator runs `QS {callsign}`, which toggles your ERAM sector's fourth-line suppression for that aircraft (line 4 shows its type or destination instead of the HSF data, the indicator stays, and a second click restores it; an ERAM position is needed), and a left click on the VCI cell, lit or not, runs `QN // {callsign}`, each with the track as a pick, as CRC does; the response area shows ACCEPT or ERAM's refusal.

Neither joins the Radar's Up and Ctrl+R entry history (both show in the main command history) or changes the preview text. **Shift+click** either one instead stages `QS {callsign}` or `QN // {callsign}` in the preview, and Enter sends it with the track as the pick. A QS entry with free text (`QS `HOLD UAL238`) sends the clicked track, its last word, as a pick.

**Field menus.** A left click on a datablock field selects the track and, on an ERAM or EuroScope block, or on a STARS block when **Settings › Radar › Datablocks and alerts › STARS field menus** is on, opens that field's pick menu, with its submenu or flyout already open. A row click sends the command for the clicked aircraft and the status line reports it. **Shift+click** a row (or Shift+Enter on it) stages `$ {callsign} {command}` in the Radar's preview instead of sending, and the menu closes; Enter runs it. When the preview already holds a `$` entry for that aircraft, the command is added after it as `, {command}`. The right-click aircraft menu and the Ground and strips menus always send.

On an ERAM track the altitude, heading and speed open a menu in the style chosen under **Settings › Radar › Datablocks and alerts › ERAM field menus**: **Tabbed** (the default), **Side by side** or **Simple (CRC)**. The HSF fallback (line-4 notes) and the free-text popups are the same in every style.

**Tabbed** opens one popup with an **ERAM | PILOT** tab strip above a single column. It never resizes, and opens on the tab of the last command you sent or staged from a tabbed popup or a Simple (CRC) menu; switching tabs alone remembers nothing. **Side by side** shows both columns at once. **Simple (CRC)** draws CRC's compact altitude, heading and speed menus, with an **ERAM | PILOT** chip row lit on the remembered tab. On ERAM a pick runs CRC's scope-data entry (`QZ`/`QQ` for altitude, `QS` for heading and speed); on PILOT it sends the pilot command (`CM`/`DM`, `FH`/`LT`/`RT`/`FPH`, `SPD`/`MACH`/`RNS`). Shift+click stages instead; Esc, the X cell or a click outside closes it.

The detailed popup (Tabbed or Side by side) sits just below the block (above it, shifted left, or beside it when it would leave the window), so the block stays readable. **SCOPE DATA** (cyan, "runs an ERAM entry") has the title "Scope data" with an ERAM chip, a box ("altitude, e.g. 180") and the rows FP altitude, Interim, Local interim, Procedure, Interim + CERA and CERA only, then Clear interim / procedure, Clear local and Clear CERA (`QR 000 {callsign}`). Each row shows its entry (`QQ 110 UAL238`; `QQ ··· UAL238` and disabled while the box is empty).

A click runs the entry at once and the answer shows in the feedback area; **Shift+click** puts the bare entry in the preview, focus goes to the Radar, and Enter sends it with the track as the pick. **PILOT** (gold, "sends a pilot command") is the Maintain altitude panel: a click sends, Shift+click stages `$ {callsign} CM nnnn` (a further Shift+click for the same aircraft appends `, {command}` to that entry). The popup closes after either, and Esc closes it. A click outside closes it and still reaches the Radar.

Only one field menu, popup or aircraft menu is open at a time. With no ERAM position the ERAM column still shows and the server answers `NOT ADAPTED`. The EuroScope datablock has its own altitude flyout; Mixed resolves each track to STARS or ERAM.

- **STARS**: with **STARS field menus** off (the default, as in CRC's STARS) a click on the altitude, ground speed, squawk or ident, or line 3 only selects the track, and only the instructor note still opens its note box. With it on, altitude opens Maintain altitude, ground speed Assign speed, squawk and ident Squawk…, and line 3 Scratchpad…. On Mixed, a STARS-owned track follows the setting. The callsign and other fields only select.
  - Altitude and ground speed follow the **ERAM field menus** style: **Side by side** opens the single-entry menus above; **Tabbed** opens a popup with one **PILOT** tab (the Maintain altitude or Assign speed panel); **Simple (CRC)** opens CRC's compact menu in STARS colours, with no ERAM | PILOT chip, lined up with the block's second line, whose picks send the pilot command (`CM`/`DM`, `SPD`/`MACH`/`RNS`). Squawk, ident and line 3 open the single-entry menus in every style. Shift+click stages, and a STARS pick never changes the tab the ERAM menus remember.
- **ERAM**: altitude opens the two-column popup above, the CID on line 3 (Field D) the Heading popup, the default Field E on line 3 (the airport letter and ground speed) the Speed popup below, a special Field E the handoff entry, and each token of line 4 its own popup. Field A still toggles the hold and opens no menu.

Line 4 has a click region per token. The heading opens the **Heading** popup (SCOPE DATA beside PILOT Fly heading), the speed, like the ground speed, the **Speed** popup (SCOPE DATA beside PILOT Assign speed), and the free text, one region whatever else is set, the **Free text** popup (one column, no PILOT). The type or destination fallback, also on a line 4 the sector suppressed, opens one combined popup with Fly heading above Assign speed.

The blank cells before a speed shown alone only select the track.

SCOPE DATA in these popups holds a box and two rows, each showing its entry. Heading: **Set heading** (`QS {heading} {callsign}`) and **Clear heading** (`QS */ {callsign}`). Speed: **Set speed** (`QS /{speed} {callsign}`) and **Clear speed** (`QS /* {callsign}`). Free text: **Set free text** (`` QS `{text} {callsign} ``) and **Clear all HSF** (`QS * {callsign}`). The box opens holding the stored value, selected (`H270`, `S250`, `LOWALT`).

Heading and speed take what the server takes (`H300`, `20L`; `S230`, `250-`, `M78`, `PS`); free text is upper-cased, 1 to 8 characters, no spaces. A Set row is disabled while its box is invalid. A Clear row is enabled only while its value is stored, reads "none set" otherwise, and follows the stored value once a second. A click runs the entry; **Shift+click** stages the bare entry with the track as the pick, as on the altitude popup.

While free text is set, line 4 shows only it, so the heading and speed are cleared through Clear all HSF. With **STARS field menus** on, STARS keeps its speed menu, and EuroScope its own speed flyout.
- **EuroScope**: the owner takes control; altitude, assigned altitude, assigned speed, assigned runway, squawk, ident, the scratchpads and handoff open the EuroScope flyouts, not the catalog menus ([EuroScope-Style Interactive Tags](#euroscope-style-interactive-tags)); assigned heading starts the heading vector (below); destination starts drawing a route (below).
- **Mixed** follows each track's own kind. Ground targets only select.

The handoff entry is Accept handoff for a handoff to the position you act as, Cancel handoff for one from it, and Initiate handoff… on an owned track with none; otherwise the click only selects. A field whose entry does not apply opens no menu. With the Rings tool armed, a click places a ring instead.

**Draw route.** The aircraft menu's **Draw route** (last under All commands, after a separator), its quick-command twin **Draw route…**, or a click on the EuroScope tag's Destination field, selects the aircraft and starts drawing a route for it. Neither is offered for a live-traffic shadow on the surface or an aircraft whose phase hides the flight commands (on the ground, landing or rolling). Starting turns the Rings tool off, and selecting another aircraft, an unload, a restart or a rewind cancels the route.

While drawing, the pointer is a cross. A left click places a waypoint, named by FRD or as `lat,lon` (a click within 20 px of a waypoint places none); Alt+left and the armed measuring tool still measure. The route draws amber legs, a diamond and name at each waypoint with its condition below, and a dashed rubber band to the pointer labelled with its FRD. A middle click on a waypoint opens its condition popup (a crossing altitude and commands to run there); a right click on a waypoint opens its menu: **Send route**, **Delete waypoint**, **Delete waypoints after** and **Cancel route**. **Enter** sends the route as `DCTF …;AT …` and **Backspace** undoes the last waypoint, both even with text in the entry. **Esc** cancels the route (see above), closing only the popup when one is open.

**Heading vector.** Pressing a EuroScope tag's assigned-heading field selects the aircraft and starts a heading vector; the field no longer opens the Fly heading menu. Drag from the field toward the map: the pointer is a cross, and the Radar draws the turn arc from the present heading at the aircraft type's turn rate, a straight line along the heading snapped to 5 degrees from the arc's end to the cursor's along-track distance (none when the cursor is behind the arc's end), and the label "heading, distance, time" in amber. Releasing the drag sends `FH {heading}` to the aircraft. A press that does not drag leaves the vector up, and the next left press anywhere sends the heading toward the press point: on another aircraft's symbol or block (that aircraft is not selected), with Alt held, or with the measuring tool armed (which measures nothing then). **Esc** or a right click cancels it and sends nothing, and closing the Radar window takes it down too. The field does nothing for a live-traffic shadow or an aircraft whose phase hides the flight commands, as the Destination field. Starting a heading vector cancels a route being drawn, and starting a route cancels a heading vector.

Before a scenario or ARTCC is loaded the Radar has no video maps to offer; it takes the facility's maps and home centre when they load, and keeps its own toggles from then on. Its window position is remembered.

**Right-click context menus:**
- **On an aircraft**: the same [aircraft menu](#aircraft-right-click-menu) the [Ground view](#ground-view-1) and the [Aircraft list](#aircraft-list-1) show — only **Display** and **Draw route** are the radar's own.

  Under the title and its header rows come the quick commands and icon strip for the aircraft's situation, then Command…, Note… and Flag…, **All commands**, Favorite commands, and Display and Draw route.

  All commands holds the ground items for an aircraft on the ground (Push back, Hold position, Hold short of…, Follow…, Give way to…, Cross — see the Ground view), under Taxi, and the groups Runway, Vectors, Approach, Pattern, Pilot reports and Track and coordination in that order (Vectors, Approach and Pattern are left out while the aircraft is on the ground or rolling on the runway).

  After them come Draw taxi route… (which switches to the Ground view to draw), Ask pilot to say, Coordination, Edit flight plan and Warp… (airborne aircraft only); last Delete and the RPO items.

  Approach offers per-runway visual-approach clearance with a smart default to the aircraft's assigned runway / active or expected approach runway.

  **Direct to…** and **Append direct to…** (Vectors › Route; also strip icons, each with its own glyph) open one flyout, titled "Direct to" or "Append direct to" with "→ {next fix}" while the aircraft navigates to a fix. While it does, a toggle switches between Direct to (`DCT`) and Append to route (`ADCT`); Append direct to is only offered then. The Fix box (placeholder "Fix name or FRD") shows the command Enter sends, or a red "Not a known fix".

  Under the box, "Remaining route" lists the aircraft's route from the fix it is navigating to on (● marks the next fix): the fixes it is navigating through, then the filed route's fixes after them, then the destination, each once, with the distance and magnetic bearing from the aircraft ("31 nm · 184°", the heading it would fly) and the command.

  A fix the aircraft has passed greys to "passed" for as long as the flyout stays open but still sends; with no navigating-to fix the list is the whole route. Typing narrows the route rows and adds "All fixes · nearest first": the 50 nearest other fixes starting with your text, however far; an FRD (`RBL184031`) gets its own row with its distance and bearing.

  **Proceed on course** (`OC`, in the same Vectors › Route block) sends an airborne aircraft back to its filed route: an IFR aircraft rejoins at the next fix ahead and flies the rest of the route, keeping an active SID or STAR when the rejoin fix is on it, and re-activating the filed STAR with its published speeds (no descend via) when the rest of the route reaches it; a VFR aircraft, or one with no route fix ahead, goes direct to its destination. It keeps its assigned altitude and speed, drops its heading, and ends a hold or leaves the pattern; it is refused on the final, on an approach and on a military route. The row shows for a VFR aircraft only when its destination differs from its departure field, and for an IFR aircraft with a filed route or such a destination.

  The box has focus when the flyout opens. Typing outlines the first row, and Enter sends it (with no row, Enter sends the typed fix). Down moves from the box into the rows (onto the ● row when it shows), Up and Down walk them, Up from the top row returns to the box, Enter sends the focused row, and Escape goes back to the strip.

  **Cross fix…** and **Depart fix…** (Vectors › Route; Cross fix also a strip icon, Depart fix with its own glyph) each open one flyout, titled "Cross fix" or "Depart fix" with "→ {next fix}" while the aircraft navigates to a fix. The Fix box ("Fix name") takes a fix's own name; an FRD is "Not a known fix" for these two.

  Cross fix adds a "Cross at" toggle (At, At or above `A`, At or below `B`, opening on At), an Altitude box ("e.g. 230 or 23000") and an optional "Speed (knots)" box ("e.g. 250"), and a caption such as "Cross SUNOL at or above 11,000 at 250 knots" for `CFIX SUNOL A110 250`. Depart fix adds a "Heading after the fix" box ("e.g. 200") and the caption "Depart SUNOL heading 200" for `DEPART SUNOL 200`.

  Under the boxes, "Route · next ●" lists the aircraft's route fixes with the distance and magnetic bearing from the aircraft and a ● on the next one; a fix it has passed greys to "passed" while the flyout stays open. Typing adds "All fixes · nearest first (n)", the 50 nearest other fixes starting with your text; with no text it reads "Type to search every fix, nearest first".

  A `CFIX` for a fix you already gave a crossing replaces that crossing. One for a fix the aircraft has already passed is refused "unable, we're already past {fix}", and one for a fix a direct skipped, "unable, {fix} is no longer on our route". A `CFIX` for a fix off the route still appends it and raises a warning.

  Each row shows the whole command it would send with the boxes' values, `CFIX SUNOL A110 250`, or `CFIX SUNOL ···` while the altitude is missing.

  A row click, or Enter, with the command incomplete sends nothing: it fills the Fix box with that fix and moves focus to the box that is missing, which shows a red refusal ("Altitude required", "Not a valid altitude", "Speed in 5-knot steps", "Not a valid speed", "Heading required", "Not a valid heading").

  Down from a box goes into the rows (the ● row first), Up from the top row returns to the Fix box, Tab moves between the boxes, Enter sends the outlined or focused row, and Escape goes back to the strip. The menu never sends `CFIX {fix}` or `DEPART {fix}` without its values.

  **Hold at fix…** (a quick command for an airborne IFR aircraft, and the first entry of the holds block of All commands › Approach for one; it sends `HOLDP`) opens a flyout titled "Hold at fix" with "→ {next fix}" while the aircraft navigates to a fix.

  The Fix box takes a fix or a full FRD (`OAK106035`); anything else is "Not a known fix". Under it are the "Inbound course (empty: default)" box, with the direction of holding beside it and, at a VOR, VORTAC or TACAN, the radial; the Legs chips 1 min, 1½ min, 5 nm and 10 nm; and the Turns toggle, Right or Left.

  The Legs chips open on 1 min at or below 14,000 ft MSL and on 1½ min above it (from the assigned altitude, else the present one), and follow the altitude each second until you pick a chip.

  A caption says the hold as a controller would, such as "Hold north of SUNOL on the 184 course inbound" or, at a VOR, "Hold north of SFO on the 004 radial", adding ", 1½-minute leg" for a picked or non-standard leg and ", left turns" for left. The command is always the four tokens, `HOLDP SUNOL 184 1M R` (legs `1M`, `1.5M`, `5`, `10`).

  With the course box empty, a fix further along the aircraft's navigation route is held on the course of the leg from the route fix before it, arriving at the fix. Every other row (the next fix, fixes already passed, the filed route's tail, the destination or departure, and any fix with the aircraft off its route) is held on the course arriving from the aircraft.

  The course is magnetic, using the fix's published declination, and follows the aircraft each second and a re-route. A course that is empty with no default shows "Course required", and one that is not 001 to 360 "Not a valid course".

  The list under the form is the Cross fix list: the route's fixes with a ● on the next one, then, as you type, the nearest other fixes starting with your text. Each row shows the whole `HOLDP` it would send and sends it on a click or Enter.

  **Left 360s at fix…** and **Right 360s at fix…** (the holds block of All commands › Approach; VFR aircraft in the air, and an IFR aircraft only with VFR commands for IFR set to All) open a flyout titled "Left 360s at fix" or "Right 360s at fix" with a Left 360s / Right 360s toggle. The Fix box takes a fix or an FRD and the command is `HFIXL SUNOL` or `HFIXR SUNOL`.

  **Assign speed** opens a flyout (see the quick commands above) with **Resume normal speed** (`RNS`) and **Final approach speed** (`RFAS`, with the type's approach speed), then knots chips in tens from the type's approach speed up to a little above its schedule speeds at the aircraft's altitude, never above 250 kt below 10,000 ft unless the type is exempt. Only speeds the pilot would accept are offered: none past what the type can fly at its present or assigned altitude, and no Mach past its Mmo.

  At or above FL240 a jet also gets Mach chips around its cruise Mach, such as M.74 to M.81 for a B738 at FL350; picking one sends `MACH .78`.

  Vectors › Route offers the Cross fix and Depart fix flyouts, Join airway… and Join radial outbound… / inbound…; Approach offers a Join STAR flyout (one tab per STAR at the destination, the filed STAR first and marked ◆; each tab has Join, Join at {fix} and For runway {rwy} rows, and Descend via STAR sits under the tabs, in Approach itself only while Join STAR is disabled) and PTAC…, all described next.

  The Runway group's runway-aware items (Cleared to land, Touch and go, Cleared for the option, Go around, etc.) show the assigned runway in their label.

  **Join airway…** (All commands › Vectors › Route) opens a flyout titled "Join airway" with an Airway box (focused on open; it filters the rows by what you type). The box says "unknown airway" in red for a name the navigation data lacks and "military route: use CMTR" for a military training route such as IR149.

  Under the caption `Join V25` the rows come in two groups: "Filed" (marked ◆) and "Through the route and fixes within 30 nm · nearest first" (up to 12). Each row's note is the fix the aircraft proceeds to after intercepting the airway on its present heading, with distance and bearing (`SUNOL · 12 nm · 184°`), or "no segment ahead". A click sends `JAWY V25`.

  **Join radial outbound…** and **Join radial inbound…** open one flyout whose title follows an Outbound `JRADO` / Inbound `JRADI` toggle. The "Fix (VOR, VORTAC or TACAN)" box refuses anything else ("not a VOR, VORTAC or TACAN"), and up to 12 "Navaids · nearest first" rows each show the radial the aircraft is on and its distance (`SFO · 123 radial · 9 nm`); a row click sends its command, such as `JRADO SFO123`.

  The "Radial (empty: the aircraft's)" box takes 001 to 360 ("Not a valid radial" otherwise), and the caption reads `Intercept the RBL 184 radial outbound`. The rose below shows the navaid in its centre: press or drag on it to fill the Radial box, and releasing sends.

  The flyout opens on the nearest navaid of the aircraft's route within 130 NM, else the nearest VOR, VORTAC or TACAN. Radials are magnetic, by the station's published variation.

  **PTAC…** (All commands › Approach, with the Cleared approach icon) opens a flyout titled "PTAC" with `hdg {hhh} · {alt}`, the aircraft's present heading and altitude, on the right. A PTAC / Forced toggle picks `PTAC` or `PTACF`; with Forced on the caption reads "skip the intercept-angle check" and the rows' commands turn amber.

  The Heading and Altitude boxes can stay empty, which sends `PH` or `PA`: the placeholders say which value that is (`PH (assigned 250)` while a heading is assigned and the aircraft is on no route, else `PH (present 250)`; `PA (assigned 3,000)` or `PA (present 3,000)`). A bad value shows "Not a valid heading" or "Not a valid altitude".

  Under the "Approach" line the first row is "The expected approach" (marked ●, with `{id} expected`), which sends no approach id so the aircraft's expected approach is used, and then each approach of the destination by name and kind. Every row shows its whole command, such as `PTAC 280 025 I28R`, or `PTAC ···` while a box is invalid, and a click sends it. A note says "No destination filed" or "No approaches at {airport}" when there is nothing to list.

  Enter in a box sends `PTAC {heading} {altitude}` with no approach id (nothing when there are no approaches), Down from a box goes into the rows, Down and Up walk them, and Enter sends the focused row.

  The Runway and Pattern groups list only the commands valid for the aircraft's current state — departure clearances (Line up and wait, Cleared for takeoff) for aircraft on the ground, landing/option clearances while on approach or in the pattern, and runway exits after touchdown; the VFR-only items (touch-and-go, stop-and-go, the option, and pattern maneuvers) are hidden for IFR aircraft, and the submenu is dropped entirely when nothing applies.

  Low approach shows wherever Cleared to land does, for IFR aircraft too.

  Speed values adapt to aircraft type — `ApproachSpeed` to altitude-resolved `ClimbSpeed` in 10-kt steps.

  Pattern submenu includes in-pattern maneuvers (turn crosswind/downwind/base, extend pattern leg, lateral offset left/right for in-pattern spacing, short/normal approach, 360s, 270s, circle airport); 360s, 270s, and VFR holds fly at a slow holding speed and resume normal speed afterward.

  Display submenu controls per-aircraft Radar items (leader direction 1–9 numpad, J-ring radius, cone radius, blank/unblank target, and **Show nav route** — draws the exact lateral path the aircraft is flying, including DME/RF arcs, with any crossing altitude/speed restrictions labeled under each fix whether set by a `CFIX` command or published by the SID/STAR/approach). A published altitude that does not bind the aircraft right now draws dimmed (about 45% opacity): a SID or STAR altitude after a `CM`/`DM` took the aircraft off the climb via or descend via, or one above a climb via's "except maintain" altitude or below a descend via's bottom altitude. A `DVIA` or `CVIA` brings it back to full brightness. A published speed draws dimmed the same way while a speed you assigned (`SPD`, `MACH`, `SMAX`, a bound) or `DSR` overrides it, judged fix by fix: after "maintain 220 until BALTR, then resume published speed", the published speeds before BALTR are dimmed and those after are normal. A crossing speed you set with `CFIX` is never dimmed. A later `CM`/`DM` takes back the crossing altitudes you set with `CFIX` in earlier transmissions: the label returns to the SID/STAR altitude (or none), while the crossing speeds stay.

  When the aircraft is flying a procedure the flat route can't express, Show nav route also draws the active geometry: a holding pattern's racetrack (dashed while the hold is still queued at a fix ahead, e.g. `AT {fix} HOLDP …`, solid once the aircraft is holding), a VFR hold at a fix or an airspace-boundary orbit as a dashed circle centred on the fix or orbit point, a procedure turn's outbound/45°-barb/180° reversal, and a departure procedure's coded climb legs (each dashed vector labeled with its "climb-to" or crossing restriction — e.g. a DME-arc altitude window; a heading-to-manual-termination leg draws from the aircraft and is the last one drawn, since the legs after it wait for your vectors). An aircraft cleared for an approach, or about to be, also gets its final approach course: a solid line out along the final from the threshold, and a dashed one for an approach it only expects. Nothing draws for a visual approach or a pattern entry, or once the aircraft has gone around, flown the missed approach, or done a low approach, touch-and-go or stop-and-go, until it is cleared for an approach again. A queued `DEPART {fix} {heading}` draws a dashed 5 NM line with an arrowhead from the fix along the heading, and a queued `JRADO` or `JRADI` a dashed 5 NM line from the fix out along the radial. An aircraft at the end of its route flies on along the last leg's course, drawn as a dashed arrow, unless a hold queued at that last fix fires there; one with no course to follow draws its present heading (not a live-traffic shadow).

  Squawk gains a "Squawk random" one-click. "Ask pilot to say…" submenu issues SAY-class commands (altitude, heading, speed, mach, position, expected approach, custom).
- **On a *different* aircraft (with one already selected)**: a **For** section opens the menu, with traffic actions issued to the **selected** aircraft, on the radar and the ground view alike. Its first line reads **For {selected} (selected)**, and the clicked aircraft's own items follow under **For {clicked}**.

  When both are airborne: a dimmed line says where the clicked aircraft is from the selected one ("AAL601 is at its 2 o'clock, 4 nm, 1,500 ft below"; the clock is read from the selected aircraft's heading, and "same altitude" shows within 100 ft), then "Report in sight" (RTIS), and once it has reported that traffic in sight, "Follow".

  When both are on the ground: "Follow {clicked}" (FOLLOWG) shows when the selected aircraft is at parking, taxiing, holding in position, holding after an exit or pushback, or already following; "Give way to {clicked}" (GW) shows when it is taxiing or holding in position, holding after an exit or pushback with an active taxi route, following with a route, or has a route stored by a `TAXI` on the rollout or runway exit. Wherever "Give way to" shows, "Behind {clicked}, then taxi…" shows under it ([Behind traffic, then taxi](#behind-then-taxi)). When it can take neither Follow nor Give way, there is no For section. One airborne and one on the ground gets neither, and a live-traffic shadow you have not assumed or a delayed spawn that has not appeared yet cannot be the selected aircraft. Right-clicking a different aircraft keeps your current selection.
- **Report traffic in sight…** and **Follow traffic…** (on an airborne aircraft) open one flyout layout. The title (`Report traffic in sight` or `Follow traffic`) has the aircraft's `callsign · altitude · hdg heading` on the right, and Follow adds a **Force** toggle (`FOLLOWF`, RPO only, not shown in solo training).

  A **Traffic** box (`Filter or type a callsign`) shows the command Enter sends, and the list below it, `Airborne · nearest first`, holds the 8 nearest airborne aircraft within 10 NM. Typing a callsign or type searches every airborne aircraft at any distance.

  Each row shows the callsign, type, pattern leg, a note (`in sight`, `not in sight`, `following`), then clock position, miles, relative altitude and direction of flight as seen from the aircraft you are commanding. Picking a row sends `RTIS {callsign}` or `FOLLOW {callsign}`. Follow lists the traffic the aircraft reported in sight on top and greys the rest (tooltip `Traffic not in sight — issue RTIS first`) until Force is on, when a row sends `FOLLOWF {callsign}`.

  The list refreshes each second and holds its order while the pointer is inside it; an aircraft that departs reads `gone`, and newcomers join the bottom with a blue left edge. Pointing at or focusing a row rings that aircraft on the radar, draws a bearing line labelled with the clock position and miles, and highlights its data block.

  If nothing in the list matches, Enter sends the verb with everything you typed, e.g. `RTIS 2 4 W SR22 35`, or `FOLLOWF` with Force on.

  With no other aircraft airborne, the strip's buttons are faded and the All commands entries are disabled (`· no other aircraft airborne`); with traffic airborne but none within 10 NM the list says `No other aircraft within 10 NM.` Follow traffic… is in All commands › Pattern and is offered to any VFR aircraft aloft.

  In solo training, Report traffic in sight… opens the **solo advisory flyout** instead: you say the advisory and Enter sends the structured `RTIS`; there is no "any traffic" or callsign entry.

  The title carries a `solo` badge, and the **Advisory** box (`2 4 w sr22 35, or a callsign`) takes the call as you would say it: radar clock, miles, direction, type and an optional altitude (`2 4 w sr22 35`), or a pattern (`base l 2 28l c152`), nose (`nr 2 c172`) or reporting-point (`over vpcol sr22`) form. The command column previews the `RTIS` being built.

  ![The solo advisory flyout for a PA28 at 4,500 ft, with 9 3 SE SR22 055 typed for the pointed SR22, the live check line, the Builder unfolded on the radar clock form, and the SR22 ringed on the radar with its bearing line](docs/user-guide/img/whats-new-solo-advisory-flyout.png)

  A grey hint under the box names the next part (`Tab 2 clock`, `Tab 035 altitude (optional)`, `next: ‹clock›`), and Tab takes it from the aircraft you are pointing at (`Tab picks N22RX` when a typed callsign or type picks one). A first word that is not a form filters the list by callsign or type, reaching aircraft beyond the 8 nearest. A complete call shows the line the pilot will hear (`Traffic, 2 o'clock, 4 miles, westbound, …, report it in sight.`).

  The list is the other airborne aircraft. Pointing at a row marks it `●` and rings it on the radar with the bearing line; a click pins it as the seed for the Tab hints and the Builder, and never sends. The row your call resolves to reads `◎ your call` and gets a dashed ring on the radar.

  With **Pre-fill traffic advisories** set to **Left for the student**, rows drop the clock, miles and direction (`1,500 above · find it on the Radar`) and the radar bearing label is hidden. When nothing matches the list says `No aircraft matches {text}. In solo a callsign is not a call: pick an aircraft, or type the advisory.`

  The folded **Builder** sets the call by part: tabs for **Radar clock**, **Nose**, **Pattern** and **Over fix** (greyed with the reason, such as `{callsign} is in no pattern leg` or `{callsign} is not within 2 nm of a reporting point`), a clock dial, a miles stepper (1-20), a direction pad, Type, Altitude with an **unknown** box (unchecking it takes the aircraft's own altitude), the pattern Side and Runway, and the reporting points within 2 NM of the aircraft (nearest first, up to 6; a TACAN or DME is no visual landmark and is never listed).

  With **Live advisory check** on, a line under the box names the aircraft the call resolves to and grades each part as you type (`→ N22RX clock ✓ ±1 h miles ≈ 2 nm off direction ≈ 1 octant off altitude ✓ type ≈ is SR22 · imprecise`, or `· scores clean`; `✗ no traffic fits the sim would answer “…”` when nothing fits).

  It updates 300 ms after you stop typing and once after each burst of aircraft updates, flashing when an update changes it. It checks the same aircraft list the client shows, leaving out delayed spawns.

  A refusal keeps the flyout open: `Refused: “{sim reply}”. The values are kept; fix a part and press Enter again.` An incomplete call sends nothing (`Set the direction, type first; Enter sends nothing.`), and a send that never reached the sim reads `Not sent: connection error (see status line)` with the flyout still open. A second Enter while a send is in flight does nothing.
- **On the map**: shows the point's [FRD](COMMANDS.md#fix-radial-distance-frd) (nearest fix + radial + distance) and "Copy FRD"; **Pin marker here** (drops a marker at that FRD — see *Radar markers* below), plus **Remove marker** when the cursor is near an existing pin and **Clear pinned markers** when any exist; and a dimmed **MVA** line giving the charted Minimum Vectoring Altitude floor and sector at the clicked point (`MVA 2,000 ft (sector 9)`).

  Outside charted MVA coverage there is no MVA line.

  A copied FRD pastes straight into the `ADD` command's at-fix variant to spawn an aircraft at that point — `ADD V S P @{FRD} {alt}` (e.g. `ADD V S P @AAAME093002 035`).

  With an aircraft selected, the menu opens with a bold title naming the aircraft and the point, `UAL238 · B738 → this point`, and a dimmed line under it giving the point's FRD, distance and magnetic bearing from the aircraft (`SJC090010 · 12 nm, bearing 245 from the aircraft`). Since that line carries the FRD, the separate FRD line further down is left out.

  For an airborne aircraft an icon strip follows: **Fly heading**, **Direct to**, **Hold**, **Left 360s**, **Right 360s** and **Warp here**; pointing at an icon names what it sends, such as "Direct to {FRD}".

  **Hold** ("Hold at {FRD}…", for IFR and VFR aircraft) opens a flyout for a holding pattern at the clicked point and sends nothing until you press its last row or Enter in the course box. You set the inbound course, the legs (1 min, 1½ min, 5 nm or 10 nm) and right or left turns; a small north-up drawing shows how the pattern lies, and a caption says it as a controller would. It sends `HOLDP`, such as `HOLDP OAK106035 286 1M R`.

  The course starts as in **Hold at fix…**: the route's leg into the point when it lies further along the route, else the course from the aircraft; over the point it is the aircraft's own track. It follows the aircraft until you first click in the flyout or type in the course box, and then stays as shown. The legs start at 1 min at or below 14,000 ft and 1½ min above it, and the turns right.

  **Left 360s** and **Right 360s** circle over the point instead of flying a racetrack to it. A point more than 50 nm from every fix has no name, so only "Fly heading" is offered there.

  Under the strip come "Fly heading {hdg}" (the magnetic heading to the point, to the nearest 5°), a dimmed line saying which way and how far the aircraft turns to fly it (`FH 270 · left turn, 40°`, left out when it is already on that heading), and "Append direct to {FRD}" (while it is navigating to a fix).

  An aircraft on the ground gets no "Warp here" at a map point, since a warp to a fix leaves the aircraft airborne; its taxi items and its ground warp ("Warp here" at a taxi node) are on the Ground view's node menu.

##### Minimum Vectoring Altitude awareness

YAAT knows the FAA-charted Minimum Vectoring Altitude (MVA) for every facility the FAA publishes (148 TRACONs and centers nationwide) and surfaces it three ways on the radar. Where FAA charts overlap, the chart of the facility whose video maps the radar loaded wins (at Fresno with FAT loaded, the FAT floor rather than a neighbouring facility's higher one); where that chart does not cover the point, or before video maps load, the highest floor among all charts applies. The aircraft menu's altitude list and the right-click MVA line follow the same rule.

- **Datablock altitude tint** — an airborne IFR aircraft's datablock altitude is drawn **red** when it is below the MVA for its position and **amber** when within 100 ft of it (both the STARS datablock and the EuroScope tag).

  VFR and unknown-rules aircraft (MSAW-inhibited by default) and positions outside charted coverage show no tint. Toggle live with the **MVA** tile on the toolbar; the per-scenario default follows the student's position type (Approach/Center on, Ground/Tower off) and is configurable in **Settings › Radar › Overlays**.
- **Ctrl + hover** — hold **Ctrl** while moving the cursor to read the MVA floor and sector under the pointer and the sector slices over it; over an airborne aircraft's target, the slice holding its altitude is highlighted.
- **Right-click the map** — the empty-map menu lists the MVA and its sector at that point, where one is charted.

##### Radar markers

Pin reference fixes/NAVAIDs or arbitrary points on the Radar (matching CRC STARS' "Scope Markers"). Pins draw as CRC STARS' .FF markers, a symbol with a label, and are **always visible**, independent of the **FIX** overlay toggle.

- **Commands** (typed in the command box — they act on the [Radar](#radar-1) that last had focus, else the main window's Radar, local to you and never sent to aircraft):
  - `.ff <fix>` / `.marker <fix>` — toggle a fix, NAVAID or FRD marker on/off (e.g. `.marker SFO`). `.ff` and `.marker` are interchangeable. They echo "Radar markers updated", or "Radar markers updated; unknown fix: X" for a name no point answers to.
  - `.markers <fix1> <fix2> …` — toggle several at once.
  - `.nomarkers` — remove all markers ("Radar markers cleared").
- **Right-click the map** — the point menu offers, after Copy FRD, **Pin marker here** (always; it pins the point's FRD), **Remove marker** (only when a marker is within 0.5 NM or 4% of the range, whichever is larger, of the click; it removes the nearest) and **Clear pinned markers** (only while any is pinned).
- **On the Radar** — markers draw as CRC's .FF symbols, labelled with the fix name or FRD in a small bitmap font beside the symbol, whatever **FIX** is set to: a hollow square for an airport, a ring for a VOR or any other fix (and for an FRD), a ring with a slash for an NDB (a two-letter fix) and a triangle for an airway intersection (a five-letter fix). The STARS and Mixed looks (whatever the datablock setting) draw in green at the **LST** brightness (BRITE, default 75); the ERAM look draws in ERAM green, the symbol at **PR TGT** (ERAM BRIGHT, default 92) and the label at **TEXT** (default 90). A pref set keeps them by name (placed once navigation data loads).

The MVA is the radar-vectoring floor from 7110.65 §5-6-1; it is a controller-judgment aid, not a navigation source.

##### Measuring distance and bearing

A range/bearing line (RBL) tool, matching CRC STARS' `*T`. It works the same way in the **Radar** and the **Ground view**; the Radar takes lines from Alt+drag, from clicks once the tool is armed (Ctrl+M) and from a typed `.rbl A B`. Each measurement belongs to the view it was drawn in — a Radar measurement never clutters the Ground view and vice versa — and a measurement drawn in one Radar window shows only in that window, but the views share one numbering pool, so measurement 3 always means the same line no matter where you type `.rbl 3`.

An endpoint can be a **fixed point** on the map or an **aircraft**. An endpoint placed on an aircraft **latches** to it: the line follows the aircraft as it flies or taxis, and the reading updates live. Latching is what makes the tool useful for watching a gap open or close rather than taking a single static measurement.

**Five ways to start a measurement** — all five place the same thing, so use whichever fits what you're doing:

| How | What to do |
| --- | --- |
| **Alt + drag** | Hold **Alt** and drag from one point (or aircraft) to another. Fastest for a one-off reading — no mode to enter or leave. An Alt+click without dragging just sets the first endpoint and leaves the tool armed for an ordinary click on the second. |
| **Button** | **RBL** on the Ground view's toolbar. Then click the two endpoints. The Radar has no button: arm it with **Ctrl+M**. |
| **Right-click menu** | **Measure from here** on the map/node menu, or **Measure from {callsign}** under **Display** in the aircraft menu on either view. The item reads **Measure to …** once the first endpoint is set. |
| **Ctrl+M** | Arms the tool wherever you are, then click the two endpoints. |
| **Typed command** | `.rbl <a> <b>` draws a line between two named points without touching the mouse — each endpoint can be a **fix**, an **[FRD](COMMANDS.md#fix-radial-distance-frd)**, or a **callsign** in any combination, e.g. `.rbl OAK MOD`, `.rbl UAL123 OAK169015`. Callsigns take the same partial matching as ordinary commands, and a callsign endpoint latches. A typed line goes to the map surface that last took focus or a press (Radar or Ground): the Radar before any, and the main window's Radar again once the Radar window that took it closes. |

Once armed, the first click sets the anchor and a dashed line follows your cursor with a live reading; the second click commits it. **Esc** or **right-click** cancels a half-placed measurement without disturbing the ones already down. On a Radar window, **Esc** cancels only an anchor that Radar placed (or the armed tool, when no anchor is down and that Radar is the active surface); an anchor on another Radar window or the Ground view stays, and the key goes on to the next Esc step. **Esc** on the ground view likewise cancels only an anchor set there. A measurement anchor belongs to the window that set it: another window's anchor is not offered, completed or drawn here, its menus read **Measure from here** (or **Measure from {callsign}**) and a click starts a new anchor in this window, and a right-click there opens the normal menu and cancels nothing. Alt-drag, a typed `.rbl A B` and a placed line leave another window's anchor alone; **Ctrl+M**, `.rbl` arming and `.norbl` still clear it everywhere. A right-click on a Radar while the tool is armed cancels the tool when there is no anchor or that Radar set it.

**Reading the label**, e.g. `087/4.20/2-1`:

- `087` — magnetic bearing from the first endpoint to the second. Due north reads `360`, never `000`.
- `4.20` — distance. The radar always reads nautical miles to two decimals; the ground view reads **feet** below a mile (`1,215 ft`) and switches to miles above it, because a 1,200 ft taxiway gap is unreadable as `0.20`.
- `/2` — minutes for the aircraft to reach the other end. Shown **only** when exactly one endpoint is an aircraft with groundspeed and the other is a fixed point, matching STARS. Aircraft-to-aircraft and point-to-point measurements have no time field.
- `-1` — the measurement's number, used to remove it.

The label sits at the line's far end. When that end is off-screen — say you measured `OAK` to `MOD` and are zoomed in on OAK — the reading is pulled back to where the line leaves the screen, so a partially visible line always shows its numbers.

The label stays readable around traffic: it normally sits just right of the line's end, as in CRC, but moves to whichever side around the end is clearest of data blocks and aircraft. When every side is covered, it pushes the data blocks in the way just far enough aside, and they slide back once the label no longer needs the room. A data block you dragged by hand is never moved; the label works around it instead. (CRC leaves its label where it is, covered or not.)

**Removing measurements:**

- Right-click on or near a line → **Remove measurement N**.
- Right-click anywhere → **Clear measurements**.
- `.rbl N` removes measurement N; `.norbl` removes them all.

Up to **15** measurements can be down at once, matching STARS. Removing one frees its number for the next measurement. A measurement latched to an aircraft is dropped automatically when that aircraft goes away, rather than being left frozen at its last position.

**Commands** (typed in the command box — local to your displays, never sent to aircraft; `*T` is accepted everywhere `.rbl` is, in CRC's grammar):

- `.rbl` — arm the tool.
- `.rbl <n>` — remove measurement *n*.
- `.rbl <a> <b>` — draw a line on the surface that last took focus or a press, between two named points (fix, FRD, or callsign each).
- `.norbl` — remove all measurements.
- On the Scope's STARS preview and the main command line, `*T` follows CRC's grammar. `*T` + Enter with nothing slewed clears all lines. `*T` + a slew starts a line, and a second slew, fix, beacon or callsign completes it. `*T1`-`*T15` (glued) removes that line, else `RBL ID`. `*T####` (octal) is a beacon, and `*T<fix or callsign>` starts a pending line. The spaced `*T 3` and the one-shot `*T A B` answer `FORMAT`, and a 16th line answers `CAPACITY`. `.rbl` and `.norbl` are unchanged.

**Datablocks** show three lines: (1) callsign (with `*` suffix for VFR, which an ERAM block does not draw, and ` PO` after it while a point-out of the track is pending: the whole STARS block then draws steady yellow, as a full data block whatever the others' level, until the point-out is answered, except one the student sent while **Sync datablock colors** is on, which keeps the student's colour (white while the student owns it) with the `PO` mark, as CRC shows the sender; the middle-click highlight still wins, an enabled RPO tint wins over that kept colour, and the ERAM and EuroScope blocks do not change), (2) altitude in hundreds + ground speed in tens + aircraft type/weight category, plus a flashing `ID` while the aircraft is squawking ident (see below), (3) RPO assignment (in brackets), track owner TCP (when the owner is in another facility, followed by the position symbol the student's scope shows, e.g. `3Y(1)`, unless it repeats the owner's first or last letter or digit), a pending outgoing point-out the student sent (the recipient's sector with an asterisk, e.g. `3E*`), handoff indicator, and scratchpads when set.

When no primary scratchpad has been entered, the slot falls back to showing the destination airport, exactly as it appears on the student's STARS scope — which tracks get that fallback (arrivals into the facility's primary airport, satellite arrivals, departures) is set by the facility's STARS configuration.

Entering `SP1` overrides it, and clearing `SP1` empties the slot rather than restoring the destination. An aircraft approaching final without a landing clearance gets a flashing red `NoLndgClnc` line appended; opt out in **Settings › Radar › Datablocks and alerts**. A beacon-code mismatch (see below) adds a line right under the altitude line. An aircraft in a [conflict alert](#conflict-alerts) gets a flashing red `CA` (or `MCI`) field.

The type token on line 2 is the *filed* type, as on the student's scope; it turns amber when the scenario's actual aircraft is a different type (an instructor aid, off via **Settings › Radar › Datablocks and alerts**). When an instructor [note](#assigning-a-note-to-an-aircraft) is set, an extra amber line is appended at the bottom of the block.

##### Conflict alerts

When two aircraft come close enough to trigger the terminal conflict-alert logic, the Radar flags both of them: a red field flashes on each datablock, and a **3 nm ring** is drawn around each target. Turn it off in **Settings › Radar › Datablocks and alerts**; it is on by default.

The alert fires when two airborne Mode C aircraft are within **3 nm and 1000 ft** of each other, either right now or as projected 5 seconds ahead. It applies to **VFR and untracked traffic** too — useful for spotting conflicting VFR traffic you want to point out — and is suppressed for pairs that are diverging and for aircraft established in an approach corridor.

The field carries the live separation: `CA 2.4/800` means 2.4 nm horizontally and 800 ft vertically. Vertical is shown to the nearest 100 ft, matching Mode C reporting. Two labels are used, following the distinction real STARS makes:

- **`CA`** — conflict alert, between tracked aircraft.
- **`MCI`** — Mode C intruder, when either aircraft is untracked *and* has no flight plan to correlate it to.

Read the ring as *"the other aircraft's symbol inside your ring means the 3 nm threshold is broken."* The two rings begin to overlap well before that (from 6 nm apart), so their overlap alone is not the alert condition. The ring is the detector's trigger distance, not the separation minimum that applies to your airspace — those vary (3, 5, or 2.5 nm depending on sensor mode and position).

Once an alert starts it holds until the pair reaches **3.3 nm or 1100 ft** apart, so a still-flashing alert can display numbers slightly above the trigger values. That hysteresis is deliberate — it stops the alert strobing on and off at the threshold. The separation readout is a YAAT instructor aid; a real STARS scope shows the `CA`/`MCI` flash with no numbers.

##### Squawk (beacon-code) mismatch

When an aircraft is squawking a transponder code that differs from the code assigned to it, the datablock surfaces the discrepancy the way CRC STARS does: a line showing the **reported code solid** followed by the **assigned code pulsing** next to it (for example `1200 0301`, where `0301` — the assigned code — dims on and off).

It catches, for instance, a VFR aircraft still on `1200` after you assigned it a discrete code, or an aircraft that dialed in the wrong code. The indicator appears on the STARS datablock, the EuroScope tag, and the [Ground view](#ground-view-1) datablock; on the EuroScope tag, clicking it opens the squawk picker.

It shows only while the aircraft is actively squawking Mode C (not standby/off), an assigned code exists, and the reported code is not an emergency/special code (`7500`/`7600`/`7700`, etc.) — those keep their own indication. Once the pilot squawks the assigned code (`SQ`), the line clears.

YAAT gives out beacon codes at random from the facility's own banks, at a center from the Internal or External bank by destination, and no two aircraft share one.

##### Ident

When you tell an aircraft to squawk ident (`IDENT`, or the Ident item in the squawk quick-actions menu), a flashing `ID` appears on its STARS or EuroScope datablock for 18 seconds and then clears itself (an ERAM block shows no `ID`; its target symbol turns to three bars instead) — so you can see the ident on your own radar instead of taking the student's word for it.

It is appended to the end of the altitude line (`230 25 D/B738 ID`), so the aircraft type stays readable, and the block widens slightly for the duration. Every STARS datablock form shows it — full, collapsed limited/partial, and minified — as does the EuroScope tag, where clicking it opens the squawk picker. The Ground view doesn't show it.

##### Datablock deconfliction

In busy traffic, datablocks pile on top of each other and become unreadable. **Datablock deconfliction** is an opt-in mode that automatically moves overlapping datablocks apart. It is available on the **Radar** (**DCNF** in the DISPLAY tray) and on the **Ground** view (the **DCNF** button on the controls bar); the Ground view remembers its setting across sessions, and the Radar keeps its own in a pref set. On the Radar the rings, the CRR readout and clicks follow a moved datablock, and a datablock you hid takes no part.

The button cycles through three modes:

- **off** (`DCNF`) — no automatic repositioning; datablocks keep their default/leader-line placement.
- **Snap** (`DCNF S`) — each overlapping datablock snaps to one of the eight leader directions, the way a controller sets leader lines on a real scope, lengthening the leader line when the eight directions at the normal distance can't separate a dense cluster. Positions are stable and don't jitter as aircraft move.
- **Free-form** (`DCNF F`) — datablocks slide freely until they separate. This clears denser clusters than Snap, at the cost of leader lines at arbitrary angles. Two aircraft in the same row whose symbols are closer together than about a datablock's width less twice its height can settle crossed, with a sliver of overlap; Snap separates them.

Datablocks you have **dragged by hand stay put**, and the rest route around them. To hand a dragged datablock back to automatic placement, right-click it and choose **Reset datablock position** (in the **Display** submenu on both the radar and the ground view).

Deconfliction only moves labels that actually overlap — an uncrowded datablock stays in its normal spot. Repositioned labels keep the same left-to-right and top-to-bottom order as the aircraft they belong to, so they don't cross over.

Dragged positions — along with highlights, hidden/shown datablock choices, and mini-datablock state — last for the **whole session**: they survive switching to another docked tab and back, and popping the view out or docking it again. They reset when a scenario loads or restarts.

#### Assigning a Note to an Aircraft

A **note** is a freetext reminder you can pin to a specific aircraft — "watch wake", "exam: vector to final", "trainee struggling". It shows as an extra amber line at the bottom of the aircraft's datablock on **both** the radar and ground views and follows the aircraft across the two views, reconnects, and recordings. Notes are **instructor-only**: they are never sent to the students' CRC scopes.

Each note is a single line, max 64 characters, and keeps the case you type. In a scenario, an aircraft starts with the **RPO note** its scenario carries as its note (a note over several lines becomes one line, and a note over 64 characters is cut); a `NOTE` you type replaces it.

Set or edit a note any of these ways:

- **Command bar**: type `NOTE Watch wake` to set, or a bare `NOTE` to clear.
- **Right-click** the aircraft on the radar, the ground view or the Aircraft list → **Note…**, next to **Command…** below the quick-command icons (opens a text-entry popup).
- **EuroScope tag**: click the amber note line (when one is already set).

##### ATPA cones and in-trail distance

STARS ATPA (Automated Terminal Proximity Alert) watches arrivals established on the same final and compares each one's in-trail distance to the wake/radar separation it needs behind the aircraft ahead.

For each trailing aircraft the Radar draws a cone from its target toward its leader whose length is the required separation, with that distance labelled at the cone's midpoint. The toolbar's **ALERT CONES** and **MONITOR CONES** toggles switch the cones, which are on when a Radar opens with no saved state.

**Settings › Radar › Datablocks and alerts › Show ATPA in-trail distance** (off by default) adds the current in-trail distance (tenths of a mile, e.g. `3.2`) to the trailing aircraft's datablock on a Radar opened afterwards with no saved state; **ATPA DIST** on the toolbar (**INTRAIL DISTANCE** on the STARS DCB) switches it on an open one.

Colours follow STARS: **blue** while separation is healthy (Monitor), **yellow** when a loss is predicted within 45 seconds (Warning), **orange** when separation is lost or predicted within 24 seconds (Alert). The in-trail distance updates every frame. The volumes and separation rules come from the ARTCC's STARS adaptation for the student's facility; a scenario with no student position, or a facility with no ATPA volumes, shows nothing.

YAAT shows every pair the server computes — unlike a CRC scope, it does not filter by which positions the volume lets see each cone. An ATPA cone replaces a manual **Cone** on that track (a **J-ring** still draws).

#### TPA J-Rings and Cones

The **Rings** tool (**TOOLS** in the toolbar) and the aircraft menu's **Display** submenu (**J-ring** and **Cone**) offer instructor-only proximity tools that emulate the STARS TPA J-Ring (`*J`) and Cone (`*P`) on **your** radar without touching the student's CRC scope.

Pick a preset distance (or type `JRING 3` / `CONE 5`, 1–30 NM) to draw a blue ring of that radius, or a blue cone of that length projecting along the target's track, with the size labelled beside it; **Clear** (or a bare `JRING` / `CONE`) removes it. A track shows one or the other at a time, just like STARS. The Cone is CRC's razor-thin wedge, 2° to each side of the track.

#### EuroScope-Style Interactive Tags

Pick the **EUROSCOPE** datablock (the DATABLOCK button, or `.scope datablock euroscope`) to switch the radar tag layout to a EuroScope pseudopilot-style block where individual fields are clickable. It draws on every track under any profile, with its field clicks, flyouts, Draw route and heading vector; the bar, target symbol, pinned markers, conflict ring and the dialect of what you type keep following the profile, and MIXED draws the EuroScope block on every owner's track. A user who had the old "EuroScope-style interactive tags" setting on starts with the STARS profile and the EuroScope datablock in every room, whatever the student position, replacing any profile picked before. With it on, every aircraft data block has four lines:

```
-- EJA123 1M >1J               ← RPO initials ('--' if none) + callsign + owner sector + flashing handoff target
TYPE/CWT  DEST  NEXTFIX       ← aircraft type / weight category, destination, the fix it flies to next (`COPX` when none)
080 (120) ASP(180) AHDG(270) ← current alt, assigned alt, assigned spd, assigned hdg
RWY28L .SCRA +SCRB           ← assigned runway + scratchpad 1/2
PO 1M>2N                     ← a point out waiting for an answer, from 1M to 2N, in yellow
```

The point-out line is the tag's last and shows only while the point out waits: it goes once the point out is accepted, rejected or recalled. A click on it does nothing; answer it from the aircraft menu or by typing.

Empty assigned fields show their identifier (`ASP`, `AHDG`, `(---)`), and the next-fix field reads `COPX` while the aircraft flies to no fix (on a heading, in the pattern), so the click target is always present.

| Click on… | Opens |
|---|---|
| **Owner** initials (or `--` if no RPO assigned) | **Left-click**: assigns you as the RPO. **Right-click**: opens the RPO assignment menu — Assign self as RPO / Unassign self as RPO / Assign RPO *(submenu of other RPOs in the room)* / Unassign RPO. |
| Owner **sector** (after the callsign; `1M`, with a `(symbol)` suffix for another facility) and the flashing **handoff** target (`>1J`) beside it | Left-click either: the **handoff** text-entry popup ("Position alias") for `HO <position>`; while a handoff is pending, an "Accept handoff" button appears. Nothing shows there while the track is unowned. |
| **Destination** field | Enters **draw-route** mode — left-click waypoints on the map; right-click the last waypoint to confirm, Esc to cancel. |
| **Next fix** field (after the destination; `COPX` when the aircraft flies to none) | **COPX point** list, for an aircraft in flight only (not on the ground, landing or rolling, and not a live-traffic shadow on the surface, as for the heading and draw-route fields). One row per fix ahead, `FIX - procedure` (the STAR, SID, airway or approach that gives it, else `direct`): the fixes the aircraft still flies first, then the filed route's, then the expected approach's own, then the destination; the departure airport is never listed. **Enter name** is last, for any other fix. A row sends `DCTF` with that fix, Shift+click stages it in the Radar's preview instead; **Enter name** sends `DCT`. A fix the aircraft crosses leaves the open list, and the row of the fix it flies to is lit. On a heading the list starts at the first fix still ahead and no row is lit. |
| Current or assigned **altitude** field | **Altitude — {callsign}** flyout (FL400 down to FL010 in 1000-ft steps, the assigned level marked ▶). At most 280 px tall, opening scrolled to the assigned level, or the current one when none is assigned; the rest is reachable by scrolling. Selection dispatches `CM` or `DM` based on whether the picked FL is above or below the aircraft. |
| Current or assigned **speed** / `ASP` | **Speed — {callsign}** flyout (Resume Normal Speed (RNS) first, then 350 down to 80 kt, then **Reduce to final approach speed** at the bottom, labelled with the aircraft-specific speed, e.g. `Reduce to final approach speed - 144 kt`). At most 280 px tall, opening scrolled to the assigned speed, or the current one when none is assigned. Dispatches `SPD`, `RNS`, or `RFAS`. While the aircraft holds its maximum forward speed (`SMAX`) the field reads `SMAX`. |
| **AHDG** field | Enters **heading mode** — see below. |
| Assigned **runway** field | **Runway — {callsign}** flyout: a "Currently assigned" line when one is set, **Clear assigned runway** (`RWY`), then every runway end at the aircraft's departure (if on ground) or destination (if airborne) airport, sorted numerically, and a hint to type `RWY 28L` for another airport. Dispatches `RWY <designator>`. |
| **Scratchpad 1/2** (`.XXX` / `+XXX`) | Text-entry popup with the current value pre-filled, plus EuroScope-convention preset chips (CLEA / NOTC / ST-UP / PUSH / TAXI / DEPA). Enter submits, Esc cancels. |
| **Note** line (amber, bottom of tag when set) | Text-entry popup pre-filled with the current note. Enter submits, the Clear button (or a bare submit) clears it. |
| **Squawk** / **ident** | **Squawk — {callsign}** flyout: Squawk Normal (`SN`), Squawk Standby (`SS`), Squawk VFR (`SQVFR`), Ident (`IDENT`) and Random Squawk (`RANDSQ`). For specific 4-digit codes use the typed command bar (`SQ 1234`), as the flyout's hint says. |

The flyouts take their font size from **Settings › Appearance › Font sizes › EuroScope tag flyouts**. **Shift+click** a flyout row or button (or Shift+Enter on it) stages `$ {callsign} {command}` in the Radar's preview instead of sending, as on the field menus. STARS, ERAM and Mixed keep the field menus.

##### Heading Mode

Two flows mirror EuroScope's pseudopilot UX, and the aircraft menu starts the same vector:

- **Drag**: press-and-hold on `AHDG`, drag to a point on the map (the cursor turns to a crosshair, an elastic vector and turn-radius arc draw live), release on the target point. The bearing aircraft → release-point is computed (converted to magnetic) and dispatched as `FH <heading>`. A drag confirms only when the release is more than 10 px from the press; a slip, or a drag that returns within 10 px, leaves the mode active for the click-to-confirm below.
- **Click-to-confirm**: click `AHDG` and release without dragging — the mode stays active. Move the cursor anywhere; the live preview follows. Left-click on the map to confirm.
- **Draw heading…** in the aircraft menu: the vector starts armed with no button held, drawn toward where the pointer last was on the Radar, or straight ahead of the aircraft until it moves, with the same turn, leg and label; a left click sends `FH <heading>`. From the Aircraft list, or for an airborne aircraft in the Ground view, the Radar's tab or window comes forward first, with its pan and zoom unchanged. Starting it cancels a route being drawn.

Headings snap to the nearest **5°** — the visual line, label, and dispatched `FH` value all reflect the same snapped value.

The preview shows a short straight lead along the current heading (the roll-in), then a turn-anticipation arc into the new heading, its radius derived from current ground speed and the aircraft type's own turn rate (a jet's arc is wider than a turboprop's or piston's, a helicopter's tighter); a heading change under 3° or an aircraft at 30 kt or slower draws no arc or lead. The preview also shows a straight line to the cursor and a label `"275M  3.2nm  0:48"` (heading magnetic / distance / ETA at current GS).

**Cancel** at any time with **Esc** or right-click. The mode does not commit any command if cancelled.

For a primary-source reference on the EuroScope conventions this mode mirrors, see [`docs/euroscope/pseudopilot.md`](docs/euroscope/pseudopilot.md).

#### Speech Bubbles

Enable **Settings › Radar › Overlays › "Show speech bubbles for SAY and pilot transmissions"** to overlay a transient bubble below the aircraft's datablock whenever a SAY-family command (`SAY`, `SAYF`, `SALT`, `SHDG`, `SPOS`, `SSPD`, `SMACH`, `SEAPP`) or an RPO pilot transmission (clear-of-runway, midfield position report, "have N123 in sight", etc.) is reported for that aircraft.

The bubble auto-clears after a few seconds — duration scales with text length (4 s floor, 12 s ceiling) so short calls don't blink and long position reports stay long enough to read. A new transmission for the same aircraft replaces the previous bubble.

- **Click a bubble** to dismiss it early. Click-and-drag still pans the map normally — only a deliberate click clears the bubble.
- **Render order** — aircraft with an active bubble are drawn on top of neighbors, so the bubble and its datablock are never obscured by overlapping datablocks.
- **Off by default** (opt-in). SAY and pilot bubbles are disabled entirely in solo-training mode, where the pilot voice TTS already plays the transmission audibly.
- **Works on the Ground view too** — same pref, same rendering.
- **On the Radar** — the same five preferences (the toggle, always show ground bubbles, duration multiplier, keep until clicked, amber WARN) apply, SAY and pilot bubbles draw green and WARN bubbles amber, below the block (at the symbol when the block is hidden). Clicking a bubble dismisses it and leaves the selection alone; dragging pans as usual.
- **Ground aircraft surface on the Radar view** when no Ground view is currently showing their airport. Taxiing aircraft are normally hidden on the radar, but if one makes a transmission while no visible Ground view is presenting its airport — you're on the radar, on a Ground view for a different airport, or the Ground view is docked behind another tab (Aircraft list, Strips, …) — its bubble pops onto the radar so the prompt isn't missed.

  When a Ground view is already showing that airport, the bubble stays there and isn't duplicated onto the radar.
- **"Always show ground aircraft's bubbles on the Radar"** (opt-in, nested under the speech-bubble toggle) overrides that — ground aircraft bubbles then appear on the radar even when a Ground view for their airport is open and in focus.
- **Bubble duration** — the nested **"Bubble duration (×)"** value (0.25–4.00, default 1.00) scales how long every bubble lingers. The length-based 4–12 s base is multiplied by this factor, so 2.00 keeps bubbles up roughly twice as long.
- **Keep bubbles until clicked** (opt-in) — tick **"Keep bubbles until clicked"** to disable the auto-timeout entirely. Bubbles then stay up until you click them on the Radar or Ground view to acknowledge and dismiss them. This applies to both green SAY/pilot bubbles and amber WARN bubbles, and the bubble duration is hidden while it's on (the timer no longer applies).
- **Amber WARN bubbles** (opt-in) — tick **"Also show warnings (WRN) as bubbles, in amber"** to also surface warning-channel messages (e.g. a cleared command queue, or a vector off procedure with no altitude) as an amber bubble on the relevant aircraft, distinct from the green pilot/SAY bubbles. WARN bubbles also show in solo-training mode, since warnings are for you (the controller) rather than the pilot.

#### Mirroring the Student's STARS Scope

The instructor radar can color and shape each aircraft's data block to match what the **student** sees on their STARS scope, so you can tell at a glance which tracks they own, which are pointed out to them, and how they've arranged their leader lines. These options live under **Settings › Radar › Student scope sync** and only take effect when the scenario defines a student position.

- **Sync datablock colors** (on by default) — each data block takes the student's STARS color: **white** = the student owns the track, **green** = owned by another controller (or untracked), **yellow** = pointed out to the student, **cyan** = highlighted by the student. A pending point-out the student sent keeps the student's colour (white while owned) with the `PO` mark rather than turning yellow, as CRC shows the sender. An explicit RPO assignment tint still overrides the STARS color, and your own selection/highlight still take top priority.
- **Mark datablocks the student sees as limited or partial (LDB / PDB)** (on by default) — when the student sees only a limited block (an unassociated track) the callsign line is suffixed **(LDB)**; when they see a partial block (an associated track owned by another controller) it's suffixed **(PDB)**. You keep the full block; the marker just tells you what the student sees.
- **Sync leader-line direction** (off by default) — point each data block's leader line in the direction the student set in STARS. Data blocks you've dragged keep their position; use **Reset datablock position** in the data block's right-click **Display** menu to snap one back so the leader sync re-applies.

Video maps load automatically from the vNAS data API based on your [ARTCC](#glossary) ID.

**Per-position persistence** — the Radar saves its view, favourite video maps and favourite METAR stations per student position only, and each scenario with that position restores them when it is loaded. A scenario with no usable student position keeps them under its own scenario id; a live session with none keeps nothing. Settings the former radar view or an earlier Radar kept per facility, or its old per-scenario view settings, are not carried over.

### Flight Strips

![Flight Strips tab showing the Oakland Intl ATCT bays](docs/user-guide/img/flight-strips.png)

The **Strips** tab is a YAAT-side reimplementation of CRC's vStrips. It renders the same flight-strip bays, racks, drag/drop, and keyboard shortcuts a real vStrips client would, so an instructor can push, annotate, and manage strips without students needing CRC's vStrips open.

Strip state is owned by the server and broadcast to every client in the room — including any real CRC + vStrips clients connected to the same room. Mutations from CRC and the embedded tab all converge on the same authoritative state.

The same view is also available in any browser at `/vstrips/` on the server (no install required), backed by the WASM [`Yaat.VStrips.Web`](tools/Yaat.VStrips.Web/) bundle. The browser strips (and TDLS) apps support the usual page-refresh shortcuts — **F5** and **Ctrl+R** (**Cmd+R** on macOS) — to reconnect after a hiccup. You rarely need them: after a dropped connection the page rejoins your room by itself and keeps your strips on screen meanwhile, and it remembers the bay you had selected for each facility, so a reload returns to it. If the page was open so long that your sign-in ended, the status line reads "Sign-in expired — reload this page and sign in"; reload the page to sign in again.

On a touch tablet such as an iPad, the browser strips and vTDLS apps work by touch. **Press and hold** (about half a second) on a strip or an empty rack to open the right-click menu; lifting your finger after the menu opens picks nothing. A **tap** selects a strip, and a **drag** starts after about 10 px of movement, so a small wobble does nothing.

A pan that starts on a strip drags it, even where the racks scroll and even from its annotation text box (a tap in the box still focuses it for typing; the box has no long-press menu). A pan from empty rack space scrolls the racks, and the page itself never scrolls or zooms under a drag.

**Two fingers** pan the racks and pinch the zoom (50% to 150%) about the point between them, wherever they land; a second finger landing on a strip you are pressing or dragging cancels it and the strip goes back to its slot, and a third finger is ignored.

A finger that lands while a palm is still resting (a touch that came down during a pen stroke or mouse press, or was already resting when a pen stroke started) pans, pinches and presses nothing, and every finger is ignored until all of them lift. Pressing Esc during a one-finger drag does not let a second finger drag the strip. The zoom is remembered in the browser and in the desktop Strips zoom.

A mouse press or drag is never cancelled by fingers, nor is a pen drag in the printer queue, and a finger or palm that touches during one does not pan the racks or drag their scrollbar; in the bays a pen writes [ink](#pen-ink) instead of dragging. With a pen, hold **Shift** or **Alt** to skip the long press. A **tap** (or click) on empty rack space clears the selected strip; a pan, a hold that opens the menu or a drag keeps it.

A mouse's left button held still for half a second on a strip or an empty rack opens the same menus (moving more than 2 px first cancels it; the middle, back and forward buttons never do, and a right-click while the left is held opens only the right-click menu). A trackpad or touch-display Mac pinch over the racks zooms them around the pointer (50% to 150%, saved when the pinch stops), and a vertical mouse wheel over racks that overflow only sideways scrolls them sideways.

A Mac with a touch display drags strips from the first touch.

#### Opening the tab

The Strips tab appears next to Aircraft list / Ground view / Radar as soon as the server tells the client which strip bays the student position can access. There is one **student entry** for the position you connected as, plus optional extra entries for any other facility your position can see.

A facility is openable when it is your own, a facility below you in the tree (a TRACON working its child towers top-down), **or** a facility your own config links a bay from. That last case is the common one at a tower: KOAK's strips config links NorCal (NCT) and Oakland Bay (O90) bays for scanning strips outward, so both TRACONs can be opened as their own tabs — otherwise a strip you scanned to NorCal would be write-only. A facility's tab shows **all** of its bays, not just the linked ones.

- **View → Windows → vStrips → New vStrips tab…** opens a picker of accessible facilities and adds a new tab. Useful when you control a tower position and want both the local and TRACON bays visible at once.

  Picking a facility that already has a tab opens a **second independent view** of it — each view keeps its own selected bay, so you can monitor two bays of the same facility side by side (pop one out and dock the other, or pop out both). Duplicate tabs are numbered — `Strips (Oakland Intl ATCT)` and `Strips (Oakland Intl ATCT) #2`.
- **View → Windows → Strips → Pop out Strips (X)** detaches the tab into its own window. The student entry can be popped out and re-docked but not closed. Non-student entries also get a **Close Strips (X)** action.
- **View → Windows → Strips → Split Strips (X)** (also on the tab header's right-click menu) splits that tab or popped-out window into two full strips views — **Side by Side** or **Stacked** — separated by a draggable grip bar (wider and brighter than the bay dividers inside a pane, so it's clear where one pane ends and the other begins).

  Each pane has its own header and its own selected bay, so one window can watch two bays of the same facility at once (each pane can also switch facilities independently). **Unsplit** collapses back to a single pane. The student tab's split layout and divider position persist across restarts. Strips can be moved between panes by dropping on the target bay's header drop zone or via right-click **Push…** — dragging a strip directly across the divider is not supported.
- Each tab is titled `Strips (FacilityName)` so multiple strip tabs/windows can be told apart at a glance.

#### Header bar

Across the top of every strip view:

- **Facility button** (leftmost) — shows the current facility's short ID (e.g. `OAK`); hover for the full name. Click to switch this view to another accessible facility in place. Equivalent to CRC's leftmost facility indicator.
- **Bay buttons** — one per bay accessible from the position. **Own** bays render filled in neutral grey; **external** bays (linked from a sibling facility, e.g. a tower's parent TRACON) render with a thin outlined style and an **↗** suffix in context menus. When there are more bays than fit the window, the bay strip **scrolls horizontally under the mouse wheel** (vertical or tilt) — including mid-drag, so a strip can be dropped on a bay button that's scrolled out of view.
- **Find button** (magnifier, left of the zoom controls; tooltip "Find (Ctrl+F)") — opens the find bar like Ctrl+F, for touch or mouse use.
- **Zoom controls** (− / % / +) — scales the racks area without affecting the header. Range 50%–150% in 10% steps; default 80% fits two racks comfortably on a 1080p screen.
- **Trash zone** — drop a strip on the red bin to delete it.
- **Printer** button — a printer icon that opens the printer modal (see below). Bound to **Tab** as well. A red badge on its corner shows how many strips are waiting in each printer as `departures/arrivals` (e.g. `3/0`), matching CRC; the badge hides when both queues are empty.

#### Current METAR

When weather is loaded, a thin **METAR bar** sits above the header showing the current training METAR — so students working the browser strips view see the same weather as instructors and RPOs, not just the controllers with a radar/METAR window. It is scoped to the **facility currently shown**: the airport for a tower, or all of the TRACON's airports. Switching the facility button re-scopes the bar.

The bar shows the primary airport's raw METAR on one line; click the **▸** chevron to expand it to every in-scope airport, **▾** to collapse. The text is selectable so you can copy it. The bar hides itself when no weather is loaded.

#### Bays and racks

Selecting a bay button shows that bay's racks side by side. Each rack is a fixed-width column and renders strips **bottom-up FIFO** — the newest strip lands at the visual bottom and older strips stack upward. Bays scroll horizontally if they overflow the window.

Bay layout (number of racks per bay, which bays are own vs external, whether separators are locked, whether arrivals get a separate printer) comes from the ARTCC config. There is no client-side override.

Strips follow the session: rewinding the timeline shows the strips and PDCs as they were at that moment, restarting the scenario starts over with the scenario's own strips (keeping only the separators you placed), and leaving the room empties the Strips and TDLS views — docked tabs and popped-out windows alike — until you join a room again.

#### Strip types

| Type | What it is |
|------|------------|
| **Departure strip** | Full-width strip printed from a filed IFR departure flight plan. 18 field slots including a 3×3 annotation grid (boxes 10–18). Auto-printed on aircraft spawn — see [Auto-printing](#auto-printing). |
| **Arrival strip** | Full-width strip auto-printed when an airborne aircraft is within 20 minutes of destination. Same layout as departures. Only rendered if the position's ARTCC config enables arrival strips. |
| **Half-strip** | Compact freeform note up to 6 lines, occupying either the left or right side of a rack slot. Created via the rack right-click menu, the `HSC` command, or **Ctrl+Shift+H**; the cursor lands in the new strip's first cell so you can type immediately. |
| **Separator** | Thin colored divider (handwritten / white / red / green) with optional freeform label. Locked facilities allow handwritten only. Created via the rack right-click menu, the `SEP` command, or **Ctrl+Shift+S**; the cursor lands in the new separator's label so you can name it immediately. |
| **Blank strip** | Empty placeholder for manual annotation. Created from the printer modal or the rack right-click menu; when added to a rack the cursor lands in its first annotation cell so you can type immediately. |

#### Working with strips

**Selecting:** click a strip to select it; **Esc** deselects. Plain arrow keys move selection between adjacent strips; **Ctrl+arrows** move the selected strip itself.

**Drag-drop:**
- Drag any strip onto another rack (same bay or another bay's button in the header) to move it. Hovering a bay button lights it up in yellow and fades the dragged strip out of the way — that drop transfers the strip to the other bay instead of repositioning it here.
- A blank strip moves like any other strip, from a rack, another bay or the printer queue, and keeps its text and ink; it is not copied.
- Drag onto the **trash zone** in the header to delete — it lights up while you hover it.
- A drop preview shows where the strip will land: the strips above the target slot slide up to open a gap, and on release the strip settles into it. Hovering anywhere on a strip's full height inserts the dragged strip at that strip's slot, pushing that strip and those above it up (the bottom slot is the whole bottom strip), as in vStrips. Hovering the empty rack space above the stack puts the strip on top.
- Release outside any rack, bay button or the trash and the strip slides back to its slot; nothing moves.
- **Esc** cancels a drag in progress at once — the strip snaps back to its slot and nothing moves.
- The **scroll wheel** still scrolls the racks mid-drag, and holding the drag near the top or bottom edge of the rack area auto-scrolls toward it.

**Right-click on a strip** — opens a context menu:
- **Offset / Un-offset** — shifts the strip horizontally so the callsign column stays visible above the next rack
- **Slide** (half-strip only) — toggles between left/right half-strip
- **Edit lines** (half-strip only) — opens the inline editor with lines joined by ` / `
- **Edit label** (separator only) — opens the inline editor for the separator's label
- **Push to {bay}** — append to rack 1 of the chosen bay (external bays show **↗**)
- **Push all in rack to {bay}** — bulk move every strip in the source rack
- **Auto-sort this rack** — a checkbox, shown for strips in a rack (not for a strip still in the printer); see [Auto-sorting a rack](#auto-sorting-a-rack)
- **PEN INK** — four round swatches (black, red, green, blue) that pick the colour of the next pen strokes; only a swatch picks, so hovering, clicking the label or the gaps, or Enter does nothing (see [Pen ink](#pen-ink))
- **Delete**

**Right-click on empty rack space** — opens a creation menu:
- **Add half-strip**
- **Add separator** (with handwritten / white / red / green submenu, or only handwritten if separators are locked for the position)
- **Add blank strip**
- **Push all to {bay}** — when the rack already has strips
- **Auto-sort this rack** — a checkbox, last in the menu

#### Auto-sorting a rack

Tick **Auto-sort this rack** (from the right-click menu of the rack's empty space, or of any strip in it, which is the way in once the rack is full) to keep that rack sorted. Read top to bottom, tail registrations (N1234) come first, then airline callsigns (AAL2210), each A to Z; strips with no callsign, such as blank strips, sit at the bottom. A half strip sorts by the text in its first line. Untick the item to stop: the strips stay where they are.

A sorted rack shows a small **auto-sort on** banner pinned at the top of the visible part of the rack, which stays put while you scroll. Anything you drop into a sorted rack, or move within it, goes to its sorted slot instead of where you released it: the strip first shows where you dropped it, then settles into place. The terminal line for a move that landed elsewhere than you asked ends with `(auto-sorted)`.

Separators keep the slot you put them in and split the rack into runs that sort on their own, and dragging a separator re-sorts the runs on both sides. The setting is the rack's, so everyone looking at that bay sees it, and it survives a scenario restart. The same switch from the command bar is `RACKSORT facility/bay/rack ON|OFF`.

**Editing annotations on a full strip:**
- Click any of the nine annotation cells (boxes 10–18) to open an inline editor
- **Tab / Shift+Tab** moves to the next / previous annotation cell
- Typing **`?`** substitutes a checkmark **✓** live; the server normalizes any `?` on `AN` commands the same way
- **Esc** cancels without committing

#### Pen ink

A pen writes on a strip in the bays (full, half, blank and separator strips) in the colour picked on the strip menu's **PEN INK** row: black, red, green or blue, black each time the view starts, kept per view. The ink is drawn smoothly, thicker where you press harder. The stroke is sent when the pen lifts, and every YAAT client showing the strip draws it. The ink stays with the strip through moves, offsets and scans, and is not read as text.

![A vStrips strip with red and blue pen ink and the strip menu open on its PEN INK colour row](docs/user-guide/img/whats-new-pen-ink.png)

- A pen tap draws a dot. A pen held still for about half a second opens the strip menu instead (also over an annotation box on a strip in the bays, not in the printer queue) and drops the stroke. A stroke over an annotation box does not focus it.
- **Shift** with the pen offsets the strip and **Alt** deletes it, drawing nothing. The pen's eraser end and the mouse draw nothing, and the grey half of a half strip takes no ink. A finger or the mouse drags a strip; a pen never does in the bays.
- Fingers are ignored while a pen stroke is being written, and do not pan the racks or drag their scrollbar. A palm already resting on the racks stops scrolling them when the stroke starts. A resting palm blocks finger input until it lifts. Each stroke stays drawn until the server confirms it, so fast writing does not flicker.
- A strip holds 64 strokes. Past that a callout above the strip, its tail on the pen spot, reads "Strip full: 64 pen strokes is the limit" for about 3 seconds. If the server refuses a stroke the callout shows its reason, and if it does not answer the callout reads "Ink not sent: the server did not answer".
- Ink cannot be erased, and the printer queue and the Scenario Editor's Flight Strip Editor take none.

The desktop Strips tab and the browser `/vstrips/` app work the same.

#### Printer modal

The printer modal is a centered overlay reachable via the **Printer** icon button, **Tab**, or **Esc** (when nothing is selected). The racks stay visible behind the modal, so dropping a strip from the printer onto a rack updates immediately without dismissing the modal.

- **Request Strip** — type a callsign and click to ask the server to print that aircraft's strip. Requesting one for an aircraft that already has a strip prints a fresh copy that stacks in the printer, so a lost or late strip can be reprinted.
- **Print Blank Strip** — adds a blank to the printer queue
The modal's layout follows the facility's vNAS strips configuration:

- Facilities with **separate arrival/departure printers** (e.g. NCT) show two sections, **Departure printer** and **Arrival printer**, each with its own carousel and buttons.
- Facilities with arrival strips but a **shared printer** show a single **Printer** carousel that both departures and arrivals print into.
- Facilities with **arrival strips disabled** (e.g. OAK) show only the single carousel and never auto-print arrival strips — matching real vStrips. **Request Strip** still works for an arrival there: it prints an arrival-format strip into the carousel.

Carousel controls:

- ❮ ❯ arrows step through the queued strips (and blanks), **N/M** counter shows position
- **Move to Bay** — moves the visible strip to the selected bay
- **Move All to Bay** — moves every strip in that carousel to the selected bay. With separate printers, the arrival section's button moves only the arrival strips, so it doesn't print spurious messages for arrivals when clearing departures.
- **Delete** — discards the visible strip

The vStrips tab name, popped-out window title, and browser page title all show the pending printer count as a prefix while anything is queued — e.g. **`(3) OAK - vStrips`** (the browser page adds an ` (YAAT)` suffix). vTDLS titles do the same with the pending DCL count.

#### Auto-printing

Strip printing is driven by the server based on student position type:

| Position type | Suffixes | Departure spawn | Arrival within 20 min |
|---------------|----------|------------------|------------------------|
| Tower | `_TWR`, `_LOC` | First own bay whose name starts with "Ground", else printer queue | Auto-prints to first matching bay if arrival strips enabled |
| Ground / Clearance | `_GND`, `_DEL` | Departure printer queue | — |
| Approach / Departure | `_APP`, `_DEP` | No spawn print — strip appears in the position's matching bay on takeoff roll | Bay matching position display name |
| Center / unknown | `_CTR`, other | Departure printer queue | — |

#### Keyboard shortcuts

> Strips need keyboard focus. Click anywhere in the strip view first.

| Key | Action |
|-----|--------|
| Click strip | Select |
| Ctrl+F | Open the find bar (searches the bay you're viewing) |
| F3 / Shift+F3 | Next / previous match; Esc closes the find bar |
| Esc | Deselect → if nothing selected, toggle printer panel |
| Arrow keys | Move selection between adjacent strips |
| Ctrl+arrows | Move the selected strip |
| Shift+← / → | Toggle offset on the selected strip |
| Ctrl+Shift+← / → | Slide a half-strip; cycle separator style (handwritten → white → red → green) |
| Enter | Edit half-strip lines / separator label |
| Ctrl+1..9 (with full strip selected) | Edit annotation box 10..18 |
| Tab | Toggle printer panel |
| PageDown / PageUp | Next / previous bay |
| Ctrl+Alt+1..9 | Push selected strip to bay N — or, if nothing selected, switch to bay N |
| Ctrl+Alt+← / → | Cycle this view to the previous / next accessible facility |
| Ctrl+Shift+H | Add a half-strip in the selected strip's rack (or rack 1) |
| Ctrl+Shift+S | Add a handwritten separator (cycle styles afterwards with Ctrl+Shift+→) |
| Delete / Backspace | Delete selected strip |

**Find (Ctrl+F).** Press **Ctrl+F**, or tap the **Find** button in the header, to open a find bar in the top-right; matching strips are outlined in cyan and the view scrolls to the current match. The search covers every visible field — callsign, route, remarks, beacon, annotations — not just the callsign, and is scoped to the bay you're viewing.

**Sticky bottom.** If you're scrolled to the bottom of a rack when a new strip arrives, the view stays pinned to the bottom so the newest strip stays visible. Scroll up to review older strips and the view stays where you left it.

#### Command surface

Every strip mutation is also available as a [command](COMMANDS.md#strip--data-operations) — the UI just builds the canonical form for you. Useful when you want to script a flow, drive strips from a macro, or work without leaving the command bar.

| Verb | Effect |
|------|--------|
| `STRIP {bay}[/{rack}[/{index}]]` | Push the selected aircraft's full strip to a bay |
| `STRIPD` / `STRIPO` | Delete / toggle offset on the selected aircraft's strip |
| `AN {box} [text]` | Write or clear annotation box (1–9 = boxes 10–18) |
| `HSC {facility}/{bay}[/{rack}] line\line\…` | Create a half-strip (max 6 lines) |
| `HSA [facility/bay[/rack]] key\new1\…` | Amend by lookup key (auto-search across bays without a bay arg) |
| `HSD [facility/bay] key` | Delete by lookup key |
| `HSM` / `HSO` / `HSS` | Move / toggle offset / slide |
| `SEP H\|W\|R\|G [facility/]bay[/rack[/index]] [label]` | Create separator |
| `SEPE [facility/]bay/rack/index new-label` / `SEPD [facility/]bay[/rack] label-or-position` | Edit / delete separator |
| `RACKSORT facility/bay/rack ON\|OFF` | Keep a rack sorted by callsign (tails first) / stop sorting it |
| `BLANK [[facility/]bay[/rack[/index]]]` / `BLANKD [facility/]bay[/rack]` | Create / delete blank |
| `BLANKM BLANK_<id> [facility/]bay[/rack[/index]]` | Move a blank by id, keeping its text and ink |

**Bay names can carry their facility** — `OAK/Ground 1/2` is rack 2 of Oakland tower's "Ground 1". A bare name (`Local`, `Local/2`), as vNAS scenarios write it, files into one of your own position's bays. Bay names are only unique within a facility (SFO, SJC and PAO each own a bay called "Ground"), so a bare name that two of your own facilities share, or that only an external facility owns, is refused (except for `SCAN`, which sends to an external bay: `SCAN NC1` names that facility's bay, and a bare own bay is refused); add the facility, which `HSC` and `RACKSORT` always need. Names stay case- and space-insensitive, so `OAK/Ground1` works too. Clicking and dragging in the Strips tab always emits the right facility for you.

Half-strip verbs run in two modes: with no aircraft selected, every line you type goes on the strip; with an aircraft selected, the callsign becomes line 1 and the lookup key automatically. See the [Half-Strips section in COMMANDS.md](COMMANDS.md#half-strips) for the full disambiguation rules.

#### Persistence

Pop-out state for the student strips entry is saved in `preferences.json` under the `VStrips` key. The popped-out window's geometry is saved separately. Bay layouts, zoom level, and selection are not persisted — they're driven by the server config and reset on each scenario load.

### vTDLS

The **vTDLS** tab is YAAT's emulation of vNAS's [Tower Data Link Services](https://tdls.virtualnas.net/) web app — the Pre-Departure Clearance (PDC) console real controllers use to issue clearances over data-link. It opens next to **Strips** under **View → Windows → vTDLS** as soon as the server tells the client which TDLS facilities the student position can access (typically the position's own ATCT, plus any consolidated child facilities when working a parent TRACON).

vTDLS state lives on the server and broadcasts over SignalR — there is no CRC topic counterpart, so trainees do not see a vTDLS view in their CRC. The same display is also available in any browser at `/vtdls/` on the server (no install), backed by the WASM `Yaat.VTdls.Web` bundle. On a touch tablet it works by touch as the browser strips app does (see Flight Strips).

The browser page survives a dropped connection: after the automatic reconnect (or, when that gives up, its own reconnect every few seconds; a signed-in session that has ended reads "Sign-in expired — reload this page and sign in") it rejoins the last room (even when the drop came during the first join), keeps its facility page when it is still accessible, and lists the items again; the status line reads "Reconnected — rejoining room <id>…". When a scenario is loaded or unloaded it refreshes the accessible facilities and loads a page, even if it joined before any scenario was loaded, or empties the page when none is accessible ("Scenario loaded — TDLS facility <name>", "Scenario unloaded — TDLS facility <name>", or "… — no TDLS facility to show"). In the desktop client, choosing the facility already shown asks the server for the full vTDLS state again.

While connected, **Tools → Open vTDLS in browser** opens that page in your default browser with your initials/ARTCC/room pre-filled — the vTDLS counterpart to **Open vStrips in browser**. The browser page signs in with VATSIM itself (so your CID is verified there too).

![The OAK vTDLS tab with the DCL list holding the scenario's departures above empty PDC and CPDLC lists](docs/user-guide/img/vtdls-tab.png)

#### Lists

- **DCL** (top, full width, column-wrapping) — Pending PDCs. A callsign appears here automatically when a flight plan is filed at a TDLS-configured facility (no controller action needed, just like real life). Pre-files generate entries too.
- **PDC** (bottom-left) — Sent and Wilco'd clearances. Items stay in this list until the aircraft is tracked on STARS by any controller (it has left clearance delivery), or the 2-hour TTL fires.
- **CPDLC** (bottom-right) — Permanently empty. VATSIM does not simulate CPDLC; the panel is rendered for visual parity with upstream.

**Find (Ctrl+F).** Press **Ctrl+F** to search the DCL and PDC lists; matching entries are outlined in cyan and scrolled into view. **F3** / **Shift+F3** cycle through matches and **Esc** closes the bar. The search matches the callsign plus the filed flight-plan and clearance text (route, departure/destination, beacon code, SID…), not just the callsign.

#### Keyboard

The view is driven from the keyboard as in vTDLS. The keys need the vTDLS view focused first: click it or Tab into it, because the view does not take focus when it opens.

One list is the **active list**, and its header is bright green and bold (the others are light green, normal weight). In it, one row is the **highlight**, drawn inverted (white on black in the light theme, black on white in the dark theme); the highlight is separate from the selection, and the open row keeps the selection colours. When the page opens or items arrive, the active list's first row is highlighted.

- With no editor open, **Up** / **Down** move the highlight within the active list and wrap, and **Enter** opens the highlighted row. **Tab**, or **Shift+Tab** / backtick backwards, cycles the active list DCL, CPDLC, PDC; CPDLC is an empty stop, and entering a list highlights its first row.
- Clicking a row still opens it, and moves the highlight and the active list there.
- When an editable editor opens, the **SID** box has focus. **Tab** steps through Sid, Transition, Climb out, Climb via, Maintain, Dep Freq, Expect, Contact info and Local info; **Shift+Tab** and backtick go backwards. Left and Right do nothing.
- After a successful **Send**, the highlight moves to the next DCL aircraft.
- **Esc** opens the Facility Menu and closes it when open; with Find open, Esc closes Find only.
- **Ctrl+Alt+Right** / **Ctrl+Alt+Left** switch to the next / previous accessible TDLS facility, wrapping; they do nothing while disconnected.

#### Issuing a PDC

Click a callsign in the DCL list to open the flight-plan editor at the bottom of the view. While the editor, or a sent PDC's review, is open, clicking another row does nothing, as in vTDLS: press **Cancel** (F10) or **Send** first. Pick a SID and transition from the dropdowns — the FE-configured defaults (Expect, Initial Alt, Dep Freq, Climbout, Contact Info, Local Info, etc.) auto-populate the empty fields.

**Light and dark.** Under **Follow app theme** (the default) vTDLS follows YAAT's app theme (**Settings › Appearance › Theme**): every vTDLS tab switches when the theme does, and a tab you open takes the current theme. **Dark Mode** in the Facility Menu (click the facility ID) switches every tab to dark or light at once and saves the choice as the **vTDLS theme** (Light or Dark), so it outlasts app theme switches and restarts. The **vTDLS theme** setting (**Settings › Appearance › Theme**) sets it back to **Follow app theme**.

**Departure frequencies.** The Facility Menu (click the facility ID) has, below Dark Mode, three items for non-standard departure frequencies:

- **Temp. Dep Freqs** — type frequencies such as `134.7, 123.75` and press Enter, click away or close the menu. One invalid entry empties the list and shows a red **Invalid Frequency** line.
- **Override Dep Freq** — pick **None** or one of the temp frequencies; the editor then opens with that Dep Freq selected, and reselects it after each SID or transition change. Dropping the chosen frequency from the list clears the override.
- **Add current frequency to Temp. Dep Freqs** — a checkable item that adds your position's primary frequency to the list.

The Dep Freq dropdown lists the facility's frequencies, then the temp ones. A change reaches editors opened afterwards, not the open one, and a sent PDC's review is unchanged. These settings are not saved: they last until the vTDLS view closes and carry across facility switches.

A `$FREQ` in a configured Contact Info or Local Info value, or in a transition's default, is filled with the student position's primary frequency (a value of `CTC $FREQ FOR PUSH` reads `CTC 121.100 FOR PUSH`); it stays as written when the room has no student position or the position has no frequency.

A dropdown reading **- - - -** means nothing is selected, or the facility offers no values for that field. Every editable dropdown lists **- - - -** first, and picking it empties that field; the Transition list offers it only when the SID has no transitions. A sent PDC opened for review lists none. Picking **- - - -** on the SID empties the SID and Transition and leaves the other fields as they are; picking it on the Transition empties the Transition only. Edit any field as needed.

Choosing a real SID or transition, by hand or through a route amendment, sets Expect, Climb out, Climb via, Maintain, Contact info, Dep freq and Local info from that transition, and empties any field the transition has no default for. A filed or amended route that names no SID but passes through a transition's first route point selects that SID and transition. A route that names a SID whose next token matches no transition takes the transition from a later route fix. The footer status reads **CLEARANCE TYPE: PDC** when every mandatory field is filled and **MANDATORY FIELD NOT SET — <fields>** otherwise; the **Send** button is disabled until the editor reports valid.

**Climb via and Maintain are alternatives, not companions.** A departure clearance carries one altitude instruction: *climb via SID* (optionally *except maintain*) on a SID with published crossing restrictions, or *maintain* an altitude otherwise.

The **Maintain** box is never greyed out. Picking a real **Maintain** value clears **Climb via**, and picking a real **Climb via** value clears **Maintain**, including when a flight-plan amendment moves the aircraft onto a climb-via SID while you are composing. Where a facility marks Maintain mandatory, a Climb via satisfies it.

- **Ops Config** — some facilities (SFO, OAK, BOS) split their SIDs across operational configurations, so an east/west runway split issues different departure frequencies, maintain altitudes, or local info.

  Pick the active one from the **Ops Config** button in the footer and click **Save**; the button only appears where the facility uses them. The choice is shared with everyone in the room, and changing it closes any editor you have open — reopen the aircraft to pick up the new configuration's SIDs and defaults.
- **Send (F12)** — issues the PDC. The pilot's clearance is applied silently (no voice readback) and RPOs in the room see a terminal entry: `[TDLS PDC sent at OAK] Expect=10 MIN, SID=OAKLAND4.ALTAM, Maintain=5000, DepFreq=120.9`. The PDC text names the SID and transition that were picked, and keeps naming them if the Ops Config changes afterwards. Roughly 3 seconds later the item auto-flips to Wilco. The pilot also keeps the PDC's altitude for the takeoff: "CLIMB VIA SID EXC MAINT n" is a climb via topping at n, a Maintain beside a bare climb via is a climb via except maintain that altitude, a bare "CLIMB VIA SID" climbs to the SID's published top (FL190 when it publishes none); under any climb via the aircraft flies the lesser of that top and its filed cruise altitude, never below a floor still ahead on the SID, and a Maintain alone is a maintain. It sticks after a Dump, a STARS track or the TTL, a voice altitude or climb via overrides it, and amending the departure to an airport of another TDLS facility drops it. A PDC dumped before it is sent leaves the facility default.
- **Dump (F4)** — removes the PDC. Terminal: the (facility, callsign) pair can no longer be auto-queued this session. Clearance must now be given by voice. The Dump button is hidden once the item is a sent or Wilco PDC, as in upstream vTDLS; F4 still dumps it.
- **F10** — closes the flight-plan editor without sending; the DCL entry stays.
- **Deleted aircraft** — when an aircraft leaves the simulation (`DEL`, auto-delete, `UNASSUME` and the like), its PDC leaves the DCL and PDC lists, sent or not. This is not a Dump: it does not keep a new aircraft with the same callsign off the list.

While the client is disconnected from the server, Send and Dump are disabled and F4 and F12 do nothing.

When something goes wrong the footer shows the reason in the warning colour in place of the status line: **TDLS configuration for <facility> not found** (the item's facility has no TDLS configuration; the row is released, so a second click retries), **Could not open <callsign>: <message>.** (the editor could not open, also when a sent PDC carries no clearance), and **Could not send the PDC: <message>** or **Could not dump the PDC: <message>** with the server's message (**the server did not answer** when none came). The error clears on your next selection, a successful send or dump, leaving the room, or a facility page loading.

An item that arrives before the facility page has loaded is not listed; it appears once the page loads.

Click a callsign in the **PDC** list to re-open the editor on the clearance that was sent, **read-only** — the fields show exactly what was issued, every dropdown is disabled, and there is no Send button (a sent PDC can't be edited or resent). The SID and transition shown are the ones it was sent with, even if the Ops Config has changed since; the SID list holds just that one SID. Find (Ctrl+F) matches their names as well as their ids. The footer reads **CLEARANCE TYPE: PDC — SENT (READ ONLY)**. Dump (F4) still works.

A bare `CTO` to an IFR departure with no PDC sent (or a sent PDC with no altitude) takes the altitude the SID's TDLS defaults would have filled in (a climb via, or the Initial Alt as a maintain). When there is none and the departure files a SID its airport publishes, the instructor gets a warning to assign an altitude.

#### Multi-facility tabs

- **View → Windows → vTDLS → New vTDLS tab…** opens a picker of accessible TDLS facilities and adds a new tab. Useful when working a parent TRACON whose child ATCTs are unstaffed top-down (e.g. NCT with OAK/SFO/SJC/SMF/RNO).
- Working such a parent, the parent itself is offered as a **(consolidated)** entry — one page merging every child facility's DCL and PDC lists, so you can watch all five airports at once. Each row is prefixed with its facility id.

  Selecting an item switches the editor to *that* airport's SIDs, mandatory fields and Ops Config, so a consolidated page issues clearances exactly as the per-airport page would. Unlike upstream vTDLS, YAAT never hides a child facility because it is staffed — in a training room that would hide the very lists you opened the page to watch.
- **View → Windows → vTDLS → Pop out vTDLS (X)** detaches a tab into its own window. The student entry can be popped out but not closed. Non-student entries get a **Close vTDLS (X)** action.
- Each tab is titled `vTDLS (FacilityName)` so multiple tabs/windows are distinguishable.

#### Persistence

Pop-out state for the student vTDLS entry is saved in `preferences.json` under the `VTdls` key. Per-facility window geometry persists under `VTdlsView:{facilityId}`. Pending and Sent items survive `prepare-restart` snapshots; the Dumped lockout persists across restart too. Per-facility configs are re-fetched from the vNAS data-api on session restore.

### Flight Plan Editor

![Flight Plan Editor for SWA5456 (KOAK to KDEN)](docs/user-guide/img/flight-plan-editor.png)

Double-click an aircraft row in the Aircraft list to open its Flight Plan Editor (FPE). You can also **Ctrl+Left-Click** an aircraft symbol or datablock in the Ground view or Radar.

The FPE shows editable flight plan fields: beacon code, aircraft type, equipment suffix, ICAO equipment codes, departure, destination, cruise speed, altitude, route, and remarks. The ALT field accepts 3-digit altitude codes (e.g., `035` for 3,500ft) or prefixed formats: `VFR`, `VFR/035`, `OTP/035`.

The ICAO EQ field takes ICAO flight-plan field-10a equipment codes (e.g., `SDE2E3FGHIJ5M1RWXY`); entering a satcom code (`J5`–`J7` or `M1`–`M3`) lights the aircraft's SATCOMM `*` indicator on ERAM data blocks in CRC, and on the Radar's ERAM blocks while **DB FIELDS > SAT COMM** is on.

A cruise speed filed as a Mach number or as classified shows in the SPD box in grey as ERAM writes it (`M078`, `SC`). Leave the box empty to keep it, or type knots to replace it. Edit any field, then click **Amend** to send the changes to the server. The Amend button is only enabled when at least one field differs from the current flight plan. The flight rules come from the ALT field, so a save that leaves ALT as it was never changes them; on a live-traffic aircraft a rules change you do make stays, and the feed stops changing that aircraft's rules.

An aircraft with no flight plan gets no new code from the **↻** button (**Request new beacon code**): the editor refuses it with "<callsign> has no flight plan". **Amend** (or **Create**) on such an aircraft files the plan and assigns its code together.

Amending the destination changes the flight plan only, not where the pilot flies: an aircraft whose route runs out still flies direct to the airport it was cleared to, and an IFR one tells you so once in the terminal: "{callsign}: reached the end of its route at {FIX}; now flying direct {destination}". To send the pilot to another airport, use `APT` ([Flight Plan commands](COMMANDS.md#flight-plan)).

If the aircraft the editor shows is deleted while it is open (auto-delete on parking or departure distance, or anyone's `DEL`), the editor stays open instead of closing: every field is cleared, the title shows no aircraft, and **Amend** and **↻** are disabled. The boxes stay editable, but nothing can be submitted. Opening the editor on another aircraft rebinds the same window. Deleting any other aircraft leaves the editor and your unsent edits alone.

### Session Report

**Scenario > Session report** opens the Session Report in its own window, which stays open while you keep working the radar. It scores separation, wake and advisory handling and lists coaching notes, an event timeline, approach outcomes, runway statistics and a per-aircraft debrief. In Solo Training the student is scored only for the traffic they work, and only their own commands count as evidence.

See [Session Report](SOLO_TRAINING.md#session-report) in the Solo Training guide for what each part shows and how it is scored. If the window cannot open, the status bar shows "Session report error" and the cause is written to the client log.

### Applying a Layout or Another Scenario's Views

![The View menu open on its Layout submenu, listing a saved layout named Tower cab, then Save layout "Tower cab" above Save current as layout…, From this scenario's views… (greyed out with no scenario loaded), Manage layouts… and Reset aircraft list columns](docs/user-guide/img/menu-view-layouts.png)

Use **View > Layout > From this scenario's views…** to open the **Copy Settings From** dialog, which copies settings into the current scenario from one of two sources: **Scenario views** (another scenario's saved Ground view settings, including selected video maps, range, brightness, labels, and filters; only scenarios with saved Ground settings are listed) or a **Saved layout** (window geometry, every pop-out window, extra Radar/Ground windows, favorites, open Strips/vTDLS tabs, and the Aircraft list column layout). The **Rundowns window** row, under **Tool windows**, reads open, closed or not saved.

The **Terminal** row reads **docked · size 25%** (the terminal's share of the height) or **popped out**, and just **docked** for a layout saved before it recorded the size. Applying a docked layout restores the size; a layout with no saved size leaves the current one.

The dialog shows your current value next to the source value for each setting, grouped into sections, and highlights the ones that differ. Tick the sections you want (**All** / **None** tick every section) and choose **Apply selected** — matching sections start unticked, so you only copy real changes. For a saved layout the **Radar view** row shows popped out, docked or not saved (unavailable when the layout has no Radar state), the **Extra Radar windows** row lists the open ones (#2, #3), none, or not saved, and the window rows read **Radar window** and **Radar window #2**. When the source scenario's Ground view is at a different airport, the map-position rows are flagged, since copying them moves your view to that airport.

---

## Scenarios and Weather

### Loading a Scenario

![Load Scenario dialog](docs/user-guide/img/load-scenario-dialog.png)

**Scenario > Load scenario…** opens a dialog with two tabs:

- **ARTCC scenarios** (default) — lists the training scenarios of your own ARTCC from the [vNAS](#glossary) data API, whatever room you are in and whatever scenario it runs. If you may load scenarios of more than one ARTCC, an **ARTCC** selector stands before the Facility filter and remembers your last pick (see [Visiting another ARTCC](#visiting-another-artcc)).

  Use the Facility filter to narrow by the facility code after the prefix at the start of each scenario's name (`OAK` in a name beginning `S1-OAK`); names without that prefix fall under `Unknown`.

  Scenarios above your VATSIM rating are left out, with a line saying how many. When the list cannot be read, the tab says why and shows **Retry**.
- **Local files** — **Load file…** opens a file picker for a single scenario JSON and loads it at once, leaving the browsed folder unchanged.

  A scenario file loads only when it is for an ARTCC whose scenarios you may load, or one you may edit scenarios for; a file of another ARTCC, or one that names none, is refused with the reason and the room keeps what it was running. A recording loads whatever its ARTCC (see [Save / Load Recordings](#save--load-recordings)).

  Below it, the **Recent** list shows the same local-file scenarios as **Scenario > Load recent scenario**; a file that has been moved or deleted shows "(missing)", dimmed, and cannot be loaded, and **Remove** drops the selected entry from the list. Under that, browse a local folder for ATCTrainer-format JSON scenario files, with Facility and Rating filters.

Select a scenario and click **Load** (or double-click). Aircraft spawn at their configured starting positions. The window title shows the room name and scenario name. To switch scenarios, load a new one — a confirmation dialog appears if one is already active.

#### Layout overrides

A layout override is a local airport map file (GeoJSON) that a load uses in place of the airport's vNAS map, for trying a map change before it is published. In the **Load scenario** window, the **Layout overrides** section sits between the tabs and the buttons. **Add...** picks one or more `.geojson` or `.json` files, **Clear** removes every row and a row's **Remove** drops one.

Each row shows the file name (hover for the full path) and an airport box. The box is filled from the file name when the map's centre is within 10 nm of that airport; otherwise type the airport the map is of. A row with a problem says why underneath: no airport, a second override for the same airport, a missing or unreadable file, or a file over 900,000 bytes as sent. While any row has a problem, **Load** and **Load file…** are disabled and double-click does nothing.

Overrides apply to the load you start from this window, from either tab. **Load recent scenario**, the `--scenario` launch option, **Test in Room** and live traffic never apply them. The window remembers the files and airports you last loaded with, an empty list included, and fills them in next time; **Cancel** changes nothing. Settings export leaves them out.

The files are read again and uploaded when the load is sent, after the switch confirmation or the Scenario setup dialog. A file that is missing, unreadable, too large or refused by the server stops the load before the scenario is sent: the status bar and the terminal show **Could not load the scenario:**, with the reason. The server refuses a map with no runway or no taxiway, and one that is not of the airport named.

The override holds for the room until the next scenario or recording load, so a restart or rewind keeps it. The **Airport layouts** step names each override and its validation warnings, including one for an airport the scenario does not use, and the terminal shows `Airport layout override: OAK from oak.geojson`. The [Ground view](#ground-view) shows a **Local layout override** badge. CRC's video maps stay the vNAS ones, while ASDE-X hold bars follow the override.

Recordings and checkpoints carry the override maps. One saved in an older or newer layout format reads the map file again, which can renumber its ground nodes. A recording whose override no longer parses does not load; a room restored after a server restart puts that airport on the live map instead. An uploaded file's content travels in recordings and bug report bundles, and its file name appears in the terminal and server logs without being pseudonymised.

#### While a scenario loads

A progress panel titled with the scenario's name appears over the main window and lists each step of the load: **Read scenario**, **ARTCC configuration**, **Airport layouts**, **Build aircraft**, **Set up the room** and **Re-apply weather**. Each step shows how it is going:

- a dot while it runs, with what it is working on (for example `3 of 12: SFO, SJC` while the airport layouts download);
- a tick when it finished, with a summary (for example `58 aircraft: 40 now, 12 delayed, 6 not placed`);
- a warning sign when it finished but something it needed was missing — an ARTCC configuration vNAS could not supply, an airport whose ground map is missing where aircraft park or taxi, an aircraft that could not be placed, a controller position the configuration does not have — with the reason underneath. The load carries on without it;
- a cross on the step where the load stopped, with the reason;
- a grey dash for a step that had nothing to do, such as re-applying the weather when the room has none.

The panel closes by itself when every step went well. A warning or a cross keeps it open until you click **Close**, so you can read what is missing before you start. Airports that have no ground map but where no aircraft parks or taxis (a departure that starts on the runway, a field that is only a destination) do not raise a warning; they are listed quietly on the Airport layouts line, for example `no map: SQL, HAF`. A scenario aircraft set to park at an airport with no map gets the same warning.

An airport you first name after the load (an `ADD`, a `DEST`, a CRC flight-plan edit, an approach to a field the scenario never mentions) is never fetched mid-session, so it has runways only, as an airport with no map does: aircraft land, roll out, stop on the runway and are removed there, and `ADD` allows only a runway spawn (lined up ready for departure) there, refusing a parking or spot spawn with `<airport> has no ground map: only a runway spawn ready for departure is allowed`. An aircraft that lands at another field belongs to that field from touchdown, and its ground map, field elevation and runway commands follow it.

The room's current scenario keeps running while the new one loads, and is replaced only once the new one is ready. If the scenario file cannot be read at all, the load stops at the first step and the current scenario carries on untouched. When the Scenario setup dialog appears (see below), the panel closes while you choose and reopens when you confirm. Starting a live session shows the same panel, with a **Start live traffic** step at the end and no aircraft to build.

While any member's load is running, every client in the room — the loader's included — shows **Loading a scenario (by AB)…** in the status bar, and the terminal shows **AB is loading 'OAK Ground 7'…**. Load, Start Live Session, Load recording, Unload, Restart and the timeline's rewind and skip controls are disabled until it ends; when it does, the status bar reads **AB's scenario load has ended** unless another message has taken its place.

Loading a recording holds the room the same way, without the panel. Anything that reaches the server during a load anyway is turned down with **The room is loading a scenario. Try again when it has loaded.**, or, for a second load, **A scenario is already loading in this room (started by AB). Wait for it to finish.**

When a scenario has multiple difficulty levels, YAAT shows a **Scenario setup** dialog before loading. In solo training, the same dialog can also show workload pacing sliders for scenarios that have parking spawns or arrival generators. The sliders start from your **Settings › Scenario defaults › Solo training** values and apply to that load only; they do not change those defaults. A scenario loaded without the dialog uses the defaults as they are. See [Solo Training](#solo-training).

Both API and local scenarios appear in the **Scenario > Load recent scenario** menu for quick reloading; entries loaded from a local file are marked with a **(Local)** prefix to distinguish them from vNAS catalog scenarios.

#### Choosing the active runways

When you load a scenario as a mentor in a training room and the scenario does not say which runways are in use, YAAT asks you once the load finishes. It does not ask when the scenario names no airport, as some centre scenarios do; `ARWY` with an airport still sets runways there. A scenario says so when its sidecar lists runways, or when its `ARWY` initialization triggers at time 0 set runways at its primary airport and at every airport the popup would list (an `ARWY {airport} NONE` trigger does not count); the room then starts on them and asks nothing. An `ARWY` trigger with a time offset after 0 also works: at its time it changes the room's active runways as a typed `ARWY` would, with a `[Trigger] …` line in the terminal (a `Warning` line when `ARWY` refuses it), and it does not count toward the prompt. The **Session setup** popup then shows an **Active runways** section with one row per airport, filled in with YAAT's guess from the scenario's traffic and the weather, or, for an airport a time-0 `ARWY` trigger sets, with the trigger's runways. An airport where the traffic only gives arrival runways is offered both ways (`28R 30`), since nothing says where it departs.

The section opens by saying what the list is for: YAAT's aircraft menus use the active runways to name and suggest runways, and pilots, the terminal's hold-short and crossing messages and the Cross menu item name a runway by its active end, and aircraft the scenario already gives a runway keep it.

Under the rows, one line per airport says how this scenario stands, for example `OAK: 2 departures and 6 arrivals in this scenario already have a runway and keep it; the rest are offered these.`, or that no aircraft the scenario places has a runway yet. When the scenario's arrival generators feed the airport, the line ends by naming the runways those arrivals land on.

Type the runways separated by commas, spaces or new lines: `D28L` is departures only, `A28R` arrivals only, and a bare `30` is both. Leave a row empty to make every runway at that airport active, or type `NONE` for none.

Further notes name any airport where the guess has no arrival end, or no runway at all. An airport whose guess has only arrival runways is offered them both ways, since nothing in the scenario says where it departs. A row YAAT cannot read shows why under it, and nothing is sent until you fix it.

**OK** sets each airport as an `ARWY` command would, and the server's replies appear in the terminal. **Cancel** keeps the room's current runways and prints a reminder to set them later with `ARWY`. Solo training, live sessions, other members, joining a room and restarting never ask about runways; a restart keeps the runways in use except what a timed `ARWY` trigger set, so the trigger fires again at its time.

#### Choosing the positions you work

In solo training, a scenario whose student position is above clearance delivery adds a **Positions you work** section to the same **Session setup** popup (alone, when the room needs no runways answer). You work your own position and the positions you choose below it; YAAT simulates the rest.

The choices run from your own position down to Delivery, each naming every position you would work ("Tower, Ground and Delivery") with a one-line note on what that means for the calls you get. It starts on your own position only. Live sessions never ask, and neither does a scenario whose authors already chose the positions.

**OK** sends the choice, and the popup closes once the server accepts it; **Cancel** keeps your own position only and sends nothing. The choice is kept for that scenario in the room, so reloading it or restarting starts on it. Switching **Solo training mode** on in the Session settings panel of a loaded scenario asks the same question.

Change it at any time in the Session settings panel's **Positions you work** row, which shows in a solo session whose student position is above Delivery: a change takes effect at once for the calls to come, and the server's refusal, if any, puts the row back and appears in the terminal.

What you get below your own position, by the lowest position you work:

- **Ground**: an IFR departure with no clearance yet calls you for its clearance first, then asks to push or taxi (one the scenario already pushed back or taxied counts as cleared); a VFR departure calls you ready to taxi; with no tower of your own, YAAT's silent simulated tower works the runways (below).
- **Delivery**: IFR departures also ask you for their clearance first; once you answer with a beacon code or a PDC, the ordinary ready-to-taxi call follows about 30 seconds later.
- **Tower, Approach, Center**: as the notes in the popup say; Tower adds the runway calls, Approach and Center leave the tower and the runways to the simulation.

When you do not work the tower at an airport that has one, YAAT's simulated tower works it without a word, and no tower call such as ready for departure reaches you.

A departure you transfer with `CT` or `MON` to a tower position, or with `FCA`, while it is on the ground is cleared for takeoff 5 to 20 seconds later once the runway is clear (nothing on, just cleared onto, landing on or about to land on it, nobody close to it with a takeoff clearance already given, nobody yet to leave the runway ahead of it, and no wake-turbulence interval still running behind an earlier departure).

On a crossing runway it waits for traffic cleared for takeoff, rolling, landing or about to land until that traffic is past the intersection, unless your departure starts beyond it; an aircraft only lined up there does not hold it. Departures go one at a time. An aircraft standing at or behind a lined-up departure that still waits for its takeoff clearance, or lining up too close ahead of it to get in front, holds nobody, cleared or not, until it starts to roll, unless it is also on your departure's runway, as where two runways cross. So of two lined up on one runway the one ahead goes first (nose to nose, both wait); tail to tail, one already cleared for takeoff from the other end goes first.

The wake wait counts every earlier departure from that runway or a parallel, in either direction, including touch-and-goes, go-arounds and intersection starts. Behind a heavy on a close parallel (Oakland and San Francisco 28L/28R) it can reach 3 minutes. A rejected takeoff causes no wake wait, and neither does a go-around or low approach that turns away before reaching the runway. Wake behind live traffic is not timed yet.

A departure you never transfer holds, unless it has refused a takeoff clearance, which the simulated tower then gives again (a `TAXI`, `RTAXI` or `TAXIAUTO` ends this). One whose line-up or takeoff clearance you took back is not cleared again until you give it a word (**After you take a clearance back**, under [Ground view](#ground-view)).

Arrivals are cleared to land by the simulated tower and sent around when the runway is not clear, and after landing they call you for taxi, so you need no landing clearance. An IFR runway spawn at an airport with no tower waits lined up for its release from the approach or center position over it, never departing on its own. The simulated tower's takeoffs and landings are not scored against you.

After a rejected takeoff below 100 kt, the simulated tower orders the pilot off the runway 30 seconds after he stopped, once nobody is in the way. The terminal shows `[Sim tower] Taxi off at {taxiway}, contact ground` or `[Sim tower] Taxi off at {taxiway}, back to runway {runway}`.

He is not ordered off while another aircraft is cleared across the runway, or onto it, between him and his exit. When you are Ground, the terminal then shows `[Sim tower] Cancel {callsign}'s crossing of runway {runway} at {taxiway}, traffic taxiing off the runway`, or `[Sim tower] Cancel {callsign}'s clearance onto runway {runway} at {taxiway}, traffic taxiing off the runway` for a line-up or takeoff clearance.

The line comes again every two minutes, and at once if you clear someone ahead of him while he taxis off. Send `HS {runway}` to the crossing aircraft (`HS` or `CTOC` for a line-up or takeoff clearance), or let it go first. With AI Ground or nobody on Ground there is no line, and five minutes after he stopped a cleared aircraft that stands still no longer keeps him there.

With you or AI Ground on Ground, he leaves by the next usable exit, changes to Ground and asks for taxi back ("San Francisco Ground, clear of runway 28R at N, request taxi back to runway 28R."). When you are Ground, taxi him and send him to the tower again. With nobody on Ground, he taxis back by himself and is cleared again at the hold line.

He waits where he stopped if he reached 100 kt or more, if there is no way off and back, or if the way back crosses a runway and nobody is on Ground. An RPO room has no such order.

#### Changing the active runways mid-session

**Scenario › Active runways…** opens a window with the room's current runways, one row per airport, in any room that has a scenario loaded — solo and live sessions included, and for any member, not only the mentor who loaded it.

Type the runways the way the prompt takes them, and **Apply** sends one `ARWY` per airport whose text you changed, with the server's replies in the terminal. The window stays open so you can set several airports in a row, and a row the text cannot be read for shows why under it and sends nothing.

The window follows the room's list as anyone changes it: a row you have not typed in updates itself, and a row you are part-way through keeps what you typed until you apply it. Leave a row empty for every runway, or type `NONE` to make none of that airport's runways active. Aircraft already assigned a runway are not retargeted; the change sets the runways in use for what comes next.

The window closes when the scenario does — an unload, leaving the room — or when another scenario or a recording replaces it.

### Restarting a Scenario

**Scenario > Restart scenario** re-runs the loaded scenario from the beginning with freshly generated traffic — useful for retrying a situation you didn't like the outcome of. All aircraft are cleared, the clock returns to zero, and the bookmarks are discarded. The terminal keeps its lines unless **Settings › Terminal › Terminal history** is on, in which case it empties and shows one line, "Scenario restarted with new traffic". Your Up/Down command history is never cleared.

The flight strips and PDC lists start over with the scenario's own strips; the only thing kept from the previous run is the **separators you placed**, which stay in their bays and racks. A confirmation dialog appears first.

Restart is available to **every** room member, mentor or not — unlike loading or unloading, it can't strand the room or swap in a different scenario.

This is not the same as **Jump to start** (⏮) on the timeline, which rewinds the existing recording: that replays the same traffic and leaves you in playback mode until you take control. Restart begins a genuinely new session with different traffic.

### Unloading a Scenario

**Scenario > Unload scenario** deletes every aircraft and unloads the scenario, for everyone in the room. It asks first when the room has another connection, and says how many other people are in it; **Unload** goes ahead.

### Hold for Release

Model the departure-release coordination a TRACON provides to satellite towered airports: an IFR departure can't take off until you release it. Type `HFR <airport>` (e.g. `HFR SJC`) to arm a field — its IFR departures are then **held**. A departure that would appear airborne stays off-scope until released; one that would appear lined up on the runway appears on time, held at its runway's hold-short bar (or lined up where there is none, and then only once the runway is clear), one at a time per field; a departure taxiing out **holds short** of the runway rather than taking it. VFR departures are never held.

Release them in any of these ways:

- `REL <airport>` (or `CTOA <airport>`) — release the next pending departure at that field.
- `REL <callsign>` — release a specific aircraft (also available as the first icon of the aircraft's right-click menu strip, on the radar, ground view and aircraft list).
- `REL <airport> <minutes>` — release the field's whole held queue, auto-spaced by that many minutes (e.g. `REL SJC 2`).
- `HFROFF <airport>` — disarm the field; the held departures and the queued spawns already due are released, keeping their spacing (the delayed ones move later by the hold's length, at least 2 minutes apart), and one not yet due is held again by a later `HFR`.
- `HFROFF <airport> <minutes>` (1-30) — the same, releasing one every that many minutes until back on schedule (e.g. `HFROFF SJC 2`).

**View > Bars > Rundowns…** (right after **Notes…**) opens the **Rundowns** window, or brings it forward when it is already open; its geometry is saved, and the preferences reopen it at the next launch. The window shows one section per STARS coordination (RD) list that has items, headed by the list's title (or its id), each row one monospace line in CRC's green or yellow with countdowns updating every second. Right-click a row for the same coordination menu as the Radar view's RUNDOWN list. Below, a **Hold for release** section (shown while a field is armed) lists each armed field with **Release next** and each held departure with **Release**. With nothing to show the window reads **No active rundowns**. Released aircraft don't appear instantly — they take off after a short, realistic delay.

In solo training, a released departure at its runway also waits until the runway is free, by the same checks as the [simulated tower](#choosing-the-positions-you-work), and keeps its release meanwhile.

### Call for Release (release-time window)

When a departure needs a Call for Release (CFR) from the overlying facility, you can grant the release with a compliance window and let YAAT watch it for you.

Select the departure and type `CFR <HHMM>` to release it with a window that runs from **2 minutes before to 1 minute after** the assigned Zulu time (the FAA 7110.65 window) — e.g. `CFR 1830` sets a window of 1828–1831Z. Type `CFR` with no time for an **immediate release** — the same −2/+1 window, assigned two minutes out so it opens right now. `CFR OFF` clears the window.

This is an instructor aid only — it never blocks a takeoff. If the departure gets airborne **after** the window expires, **before** it opens, or is **still holding** when the window lapses, YAAT posts an amber warning to the terminal (and, if you've enabled warning speech bubbles, a bubble on the aircraft). The window tracks real-world (wall-clock) time, so it isn't affected by pausing, rewinding, or fast-forwarding.

While a window is active, the departure's row in the **Aircraft list** shows a live `CFR M:SS` countdown in its Info column (amber, turning red `CFR EXP` once the window closes). To read the exact window and time remaining at any point, type `CFR CHECK` or use the **Check release window** icon in the aircraft's right-click menu.

### Timers

Set a countdown reminder with `TIMER <mm:ss|seconds> [message]` (alias `TMR`). When it expires, a green SAY line appears in the terminal — your message, or `timer expired` if you didn't give one. Duration accepts `5:00`, `1:30`, or bare seconds like `90`. The message keeps the case you typed.

- `TIMER 5:00 release the next SWA` — a **global** instructor reminder; on expiry the terminal shows `TIMER → release the next SWA`.
- `<callsign> TIMER 2:00 ready to copy` — attribute the timer to an aircraft; on expiry it reads as a SAY from that aircraft (`N172SP → ready to copy`).

Timers count in **sim time** — they pause when the sim is paused and run faster at higher sim rates. A **timers** button on the command bar shows the soonest timer's live countdown; its flyout lists every running timer with a one-click cancel (`✕`). You can also cancel from the command bar with `TIMER CANCEL <id>` or clear them all with `TIMER CANCEL ALL`.

### Loading a Weather Profile

![Load Weather dialog](docs/user-guide/img/load-weather-dialog.png)

**Scenario > Load weather…** opens a dialog with two tabs:

- **ARTCC weather** (default) — lists weather profiles from the vNAS data API. Each entry shows the name and wind layer count.
- **Local files** — browse a local folder for ATCTrainer-format weather JSON files.

Select a profile and click **Load** (or double-click). Weather is room-level and persists across scenario loads/unloads; leaving the room drops it from your client, and joining a room shows that room's weather. Both API and local weather profiles appear in **Scenario > Load recent weather**.

The active weather name is shown in the [METAR window](#viewing-metars) header, and the status bar reports each load. Clearing weather reports `Weather cleared` in the status bar.

**Speed note:** Speed commands (`SPD`, `CM`, `DM`) assign [IAS](#glossary) (indicated airspeed). Aircraft ground speed — visible on the radar scope and aircraft grid — is derived from IAS + wind at altitude. Aircraft flying into a headwind show a lower ground speed than their assigned IAS. On the ground, wind does not affect an aircraft's movement, but it does affect its liftoff and touchdown speeds.

### Viewing METARs

The **METAR** tab in the main window lists the METAR string for each airport in the currently active weather, with the station id labeled. Stations are listed **alphabetically**, and clicking the **☆ star** next to a station id favorites it **for the scenario's student position** (for the scenario itself when it has none), so every scenario with that position shares the stars — favorited stations surface to the top of the list (alphabetical among themselves) and stay favorited across sessions. Click the ★ again to unfavorite.

The text is selectable so you can copy it; pop the tab out via **View > Windows > METAR** (**Ctrl+Shift+M**). The list reflects whatever weather is loaded — the scenario's default weather or a profile you loaded over it. With **no weather loaded**, it shows default standard conditions (calm wind, 10SM, clear, 29.92) for each of the scenario's airports rather than nothing, and for the airport every Ground view depicts.

![The METAR window showing the default KOAK report for the loaded scenario](docs/user-guide/img/metar-window.png)

The header shows the weather's name and, under it, a **Winds aloft:** line saying where the winds above the surface come from:

- `Winds aloft: NOAA GFS 12Z 16 Oct, +4 h forecast` — a GFS grid: the forecast run (UTC) and the forecast hour the grid was fetched for. The hour does not advance as the session runs.
- `Winds aloft: FAA FD forecast` — the FD winds aloft layers. For the client that loaded the weather, a failed grid adds the reason: `Winds aloft: FAA FD forecast · GFS unavailable (NOAA did not send the forecast)`.
- `Winds aloft: none · METAR surface winds only` — live weather where the FD winds could not be fetched either.
- `Winds aloft: NOAA GFS 12Z 16 Oct, +4 h forecast · saved file` — weather loaded from a saved file that carried its grid; `Winds aloft: FAA FD forecast · the saved file has no GFS wind data` when the file names a grid it does not carry, or `Winds aloft: FAA FD forecast · GFS unavailable (<reason>)` when the server could not take the grid it carries. A saved weather with no FD winds aloft shows `Winds aloft: none · METAR surface winds only` followed by the same note.
- `Winds aloft: scenario weather` — winds authored in the scenario or a weather file.
- `... · recorded` — a replay of a recording, flying the grid the recording carries.

Everyone in the room sees the grid's line, including a client that joins later and a replay; only the client that loaded the weather sees the reason a grid failed. The line is hidden when no weather is loaded.

The weather readout at the top-left of each **Ground view**, under its clock line, shows the wind and altimeter of the airport that view depicts; each **Radar** lists the stations of its position's airports. When the loaded weather has no METAR for those airports, the readout says so (`No METAR for SFO`) rather than showing another airport's weather.

For loaded weather profiles and timelines, the METARs are **reconstructed from the live simulated conditions** and re-issued like real observations: a routine METAR each hour at **:53Z**, plus an off-cycle **SPECI** whenever the wind, visibility, ceiling, or precipitation changes significantly (a basic subset of the real FAA SPECI criteria).

The reported observation reflects the conditions at the moment it was issued and then holds steady until the next one — a realistic reporting lag. **Live weather** (Load Live Weather) keeps its real-world METARs unchanged.

**The METAR and altimeter shown in CRC do not reflect the weather YAAT is simulating.** CRC displays real-world VATSIM weather, and there is no protocol path for a trainer to tell CRC what it is simulating (this is equally true of ATCTrainer). The METAR tab in YAAT is the authoritative view of simulated conditions. Until you load a weather profile or live weather, YAAT simulates calm wind and 29.92 — so brief students to ignore the CRC METAR and use the altimeter YAAT reports.

**CRC's NEXRAD precipitation is real-world radar.** It shows when the room has no weather or live weather (including saved live weather, or any profile shaped like it: METARs and a surface wind layer at 0 ft). Loading any other weather profile or timeline clears it at once, and clearing the weather brings it back.

The **Radar** draws the same precipitation under the ERAM profile, above the background and under the video maps: extreme cells solid cyan, heavy cells a cyan and black checker, moderate cells solid blue; light precipitation is not drawn. **ATC TOOLS > WX** opens CRC's Weather menu, whose **NX LVL** picks the levels drawn: **123** (all three, the default), **23**, **3** or **OFF**; a middle click steps up, a left click steps down, stopping at each end. NX 000/600 and WX1 to WX3 are drawn dimmed: YAAT does not simulate them. BRIGHT's **NEXRAD** cell sets the brightness. Under ERAM the METAR weather lines have no bar button; `.scope wx` still toggles them. The STARS and Mixed profiles and the Ground view draw none.

### Loading Live Weather

**Scenario > Load live weather** fetches real-world METARs and winds aloft from aviationweather.gov. Requires a room, an ARTCC ID, and navdata. Navdata loads in the background at startup — the menu item stays disabled until it finishes, and the status bar reports when it is ready.

The airports fetched are the underlying airports of every STARS facility in your ARTCC's vNAS configuration. When the configuration lists none (as for ZHN), live weather uses the loaded scenario's primary airport alone; with no scenario loaded, the status bar says `No airports found for ARTCC`. When the load finishes the status bar reports the result, for example `Loaded: Live Weather (15:52Z) · winds aloft: NOAA GFS 12Z 16 Oct, +4 h forecast`.

Live weather builds wind layers from FAA Winds and Temperatures Aloft (FD) data at standard levels (3000–39000 ft) and a surface layer averaged from METARs. Wind directions are true, as METARs and forecasts give them, and the wind blows from that direction.

In live weather an aircraft near a reporting airport, in the air or on the ground, flies that airport's own METAR wind and gust. Between airports winds blend by distance, giving way to the averaged surface layer 40 to 50 NM out. An arrival's approach speed and an airport's runway in use follow that airport's own report (else the nearest within 50 NM, else the averaged layer). Only each airport's newest report counts, none over 90 minutes old.

Load Live Weather also downloads a NOAA GFS wind grid (0.25° forecast, newest posted cycle, the forecast hour nearest now) covering your ARTCC from NOMADS and sends it to the room, so winds aloft vary across the ARTCC instead of being one set of layers. The status bar shows the download while it runs, and the METAR window's **Winds aloft:** line names the grid's run afterwards (see [Viewing METARs](#viewing-metars)).

If the grid cannot be had (NOMADS down or slow, no cycle posted, the ARTCC box too large, or the server refusing the grid), the weather still loads with the FD winds aloft and a warning appears in the terminal giving the reason, for example `Live weather: GFS winds unavailable — no GFS cycle posted; using FD winds aloft only.` Weather with no FD winds aloft gets `Live weather: GFS winds unavailable — no GFS cycle posted; METAR surface winds only.` instead.

If the FD winds aloft cannot be fetched either, the weather loads with METAR surface winds only and the terminal says `Live weather: FD winds aloft unavailable; METAR surface winds only.`

**Clear weather:** **Scenario > Clear weather** removes the active weather profile. All aircraft return to IAS = GS behavior.

**Save weather:** **Scenario > Save weather as…** exports the active weather profile to a JSON file. Live weather saved this way carries its GFS wind grid inside the file, whichever room member saves it (a member who did not load the weather fetches the grid from the server while saving), so loading it later sends the same grid to the room and the same winds come back on any server.

If the server cannot supply the grid at save time, the file is saved without it and the status bar and terminal say `Saved without its GFS grid: <reason>`; that file loads on FD winds aloft like any file without a grid.

A file whose grid is not in the file (`the saved file has no GFS wind data`), or whose grid the server could not take, loads on its FD winds aloft with the same warning; a file with no FD winds aloft loads on METAR surface winds only, and the warning says so. Loading a saved file that carries a grid reports `Weather loaded: <name> · winds aloft: NOAA GFS 12Z 16 Oct, +4 h forecast (saved file)` in the status bar.

A live weather file saved with magnetic directions flies as it did when it was saved; the aircraft list, runway selection and re-issued METARs read its numbers as true. Use **Load live weather** for current true directions.

### Weather Editor

![Weather Timeline Editor](docs/user-guide/img/weather-editor.png)

**Scenario > New weather…** opens the weather editor with a single empty period.

**Scenario > Edit weather…** opens the editor pre-populated with the active weather. If a timeline is active, all periods are restored.

The editor has two panels:

- **Left panel** — period list. Use **+ Add** to create new periods and **- Remove** to delete the selected one (minimum one period). Each period shows its start time.
- **Right panel** — selected period details: start time (minutes), transition duration (minutes), precipitation type, wind layers grid (altitude, direction, speed, gusts, ±Var, VRB), and METARs list.

Type a layer's direction as a true direction, as a METAR gives it: the column reads **Dir (°T)**. Every weather you load is read this way, whether it comes from a file, the vNAS data API or the editor. Weather applied from the editor, live weather included, flies its wind layers and not each airport's own wind.

**Variable wind:** a layer with **Gusts** produces real gusts — groundspeed wobbles, approach speeds rise (jets and large turboprops add half the headwind plus the gust, up to 20 kt; pistons and turboprops to 12,500 lb add half the gust; helicopters none), headwinds shorten takeoff and landing rolls — and a **±Var (°)** value swings the direction within that arc around the mean (crab hunting on final).

Checking **VRB** makes the wind light-and-variable: the direction wanders the full circle near the surface, and a gust still counts on approach.

**Crosswind landings:** an arrival on final turns its nose into the wind (crabs) to stay on the centreline, judging the wind over the last few seconds rather than each gust, and keeps the crab until it touches down, when the nose swings straight along the runway. A crosswind alone does not send it around.

Re-issued METARs report as a real station would: the 2-minute mean wind (so successive reports differ slightly), the authored gust and `dddVddd` groups, `VRB` when the spread warrants it, and a `PK WND` remark when the 10-minute peak exceeds 25 knots. Each aircraft experiences its own decorrelated wobble, but everything shares the same mean wind — and layers without gusts or variability stay steady.

A saved live weather file loaded again is different: each station's METAR re-issues with that station's own wind, and a wind SPECI comes only for a station whose wind changed.

**Saving format:** If the editor has a single period, it saves as a v1 weather profile (compatible with ATCTrainer). With two or more periods, it saves as a v2 weather timeline.

- **Apply to Sim** sends the weather to the server immediately. The editor stays open.
- **Save As...** exports to a JSON file without sending.
- **Close** closes the editor.

Only one editor window can be open at a time.

### Weather Timelines (V2 Format)

YAAT supports a **v2 weather JSON format** that defines time-based weather evolution with multiple periods. Wind layers interpolate smoothly during transitions while METARs and precipitation change instantly at the period boundary.

**V2 JSON structure:**

```json
{
  "name": "SFOW → SFOE transition",
  "artccId": "ZOA",
  "periods": [
    {
      "startMinutes": 0,
      "transitionMinutes": 0,
      "precipitation": "None",
      "windLayers": [
        { "altitude": 3000, "direction": 280, "speed": 12 }
      ],
      "metars": ["KSFO 031753Z 28012KT 10SM FEW200"]
    },
    {
      "startMinutes": 20,
      "transitionMinutes": 10,
      "precipitation": "Rain",
      "windLayers": [
        { "altitude": 3000, "direction": 250, "speed": 15 }
      ],
      "metars": ["KSFO 031853Z 25015G22KT 6SM -RA"]
    }
  ]
}
```

**How transitions work:**

- `startMinutes` — simulation elapsed time (in minutes) when this period activates.
- `transitionMinutes` — duration (in minutes) over which wind layers blend from the previous period.
- At `startMinutes`, METARs and precipitation snap to this period's values immediately.
- Wind layers interpolate linearly over the transition window, handling the 360°/0° boundary correctly.
- If `transitionMinutes` is 0, all weather changes instantly.

**Loading:** Load v2 weather files using **Scenario > Load weather… > Local files** — files with a `periods` array are detected automatically. The v1 format continues to work.

**Rewind:** Weather timelines are fully compatible with the rewind system. Rewinding past a transition boundary restores the correct interpolated weather.

### Aircraft Generators Editor

![Aircraft Generators Editor](docs/user-guide/img/arrival-generators-editor.png)

**Scenario > Edit aircraft generators…** opens an editor for the live generator list of the currently loaded scenario. Edits take effect immediately on the running sim — no scenario reload needed. The original scenario file on disk is untouched; use **Save as…** (mentors and instructors only) to persist a tuned variant to a new JSON file for later reuse.

The editor has three tabs, one per generator kind. Each tab is a list of generators with **+ Add** / **- Remove** buttons on the left and the selected generator's details on the right.

#### IFR Arrivals

A stream of IFR arrivals placed on a runway's final approach course, spaced in trail.

Details are grouped into Identity (id, and an editable runway box that suggests the airport's runways plus any already used by the loaded generators — you can also type a runway directly), Spawn rate (initial/max/interval distances, interval/start-offset/max time, randomize-interval toggle), Aircraft (engine type, weight category, randomize-weight toggle), and an optional AutoTrack block (position, handoff delay, scratchpad, cleared altitude).

Checking **Randomize weight category** keeps the weight box active and uses it as the centre of a realistic mix bounded to nearby classes, so a Small/SmallPlus generator stays light and mixes in general-aviation traffic while a Large/Heavy one never spawns below the regional feed.

The AutoTrack block is applied to every arrival the generator spawns, so each one comes up owned by that position with the scratchpad set and hands off to the student after the delay, just like a scenario aircraft.

#### VFR Arrivals

GA traffic inbound to the field, spawned on an arc rather than on final. You set the **bearing range** they appear on (magnetic, from the field), the **distance** and **altitude** ranges, and what they proceed **direct to** — the field by default, or any fix or FRD.

**Initial V/S** of 0 spawns them level for you to step down; a negative value has them descending toward **Descend to** (traffic-pattern altitude if you leave it blank). They arrive on a discrete beacon code with a VFR flight plan to the field, so they clean up automatically once they land.

#### Overflights

VFR traffic transiting the airspace without landing. You set the arc they come **from** and the arc they go **to** (both magnetic bearings from the field), plus the distance and altitude ranges. They squawk 1200 and are deleted once they pass the **exit distance** — unless a controller has taken the track, in which case they stay until dropped.

**Snap to VFR cruising altitudes** (on by default) puts each level transit above 3000 ft AGL on the correct odd/even-thousand-plus-500 for its course; turn it off to stage a target at a deliberately wrong altitude.

#### Common controls

**Active toggle:** Each generator has a three-state **Active** checkbox. Leave it indeterminate to follow the start-offset / max-time window; check it to spawn regardless of the window (traffic starts immediately); uncheck it to stop the generator regardless. This is the live on/off switch mid-session. To bring a stream back later on a schedule, clone the generator and give the clone its own window.

**Spawn placement:** VFR arrival and overflight spawn points are re-rolled until they are clear of Class B and Class C airspace and no closer than standard radar separation (3 NM *and* 1000 ft) to any existing aircraft — no aircraft is ever born inside controlled airspace on a VFR code or already in conflict. If a generator's ranges can't produce a clear point, it logs a warning and retries rather than spawning.

**Cadence on Apply:** When you click **Apply to sim**, a generator that keeps its id keeps its spawn cadence, so toggling one generator doesn't re-phase the others. A newly added generator starts one interval from now. Aircraft already spawned keep flying; only future spawns are affected.

- **Apply to sim** sends the new generator lists to the server and applies them immediately.
- **Revert** restores the editor to the state it had when the window was opened (does not undo edits already applied to the sim).
- **Save as…** fetches the room's loaded scenario JSON from the server and writes it with the edited `aircraftGenerators`, `vfrArrivalGenerators`, and `overflightGenerators` arrays to a new file. It is disabled unless you are a mentor or instructor, and it refuses before the file picker when the room's scenario changed since the editor opened (reopen the editor). A refusal reads `Could not save the scenario: <reason>.` in the editor's status line, for example when the scenario belongs to an ARTCC you may not work.
- **Close** closes the editor.

**Recording / replay:** Edits are recorded as a `RecordedArrivalGeneratorsChange` action and replay deterministically.

**Validation:** Empty/duplicate ids (across all three kinds), unknown engine types, unknown weight categories, runways that don't exist on the active airport, inverted distance/altitude ranges, or an exit distance inside the spawn corridor are reported in the status line and prevent the apply.

---

## Scenario Editor

The Scenario Editor creates and edits training scenarios inside YAAT and exports them as vNAS JSON. It builds on YAATEdit, the scenario editor by RY from ZOA.

### Opening the Editor

**Tools > Scenario editor…** opens the editor in its own window. It needs no connection and no loaded scenario. A second click brings the open window forward, and the window remembers its position and size.

The editor works on one ARTCC at a time, chosen from the ARTCCs your account may edit: the server's list while you are connected, otherwise the list saved with your last sign-in, otherwise your Settings ARTCC. With one ARTCC the toolbar shows its name; with several it shows a selector, and the editor remembers your last pick (an ARTCC it switched to because the one shown dropped off the list is not remembered).

The list is read again on **Refresh**, when you connect and when the connection comes back; the ARTCC shown stays while it is still listed. When a read no longer lists it, the editor switches away, first asking the unsaved-changes question; if you decline, you stay on it, and later reads that still lack it keep it without asking, until a read lists it again or you pick another ARTCC.

A question already open, or a command still asking its questions (an import, an export, Compare, Merge server changes, Test in Room), is never interrupted: the question about a lost ARTCC waits until that flow ends. When no ARTCC can be shown, the toolbar and both tabs say why: "This YAAT server lists no ARTCC you may edit.", "Offline. Connect, or set your ARTCC in Settings." or "ARTCC list unavailable: {reason}".

### The Scenario List

The list on the left has two tabs. **vNAS** lists the ARTCC's scenarios as published on vNAS, downloaded when the window opens and on **Refresh**, with progress along the bottom. **Local** lists your working copies: the scenarios you edit, kept on this computer.

A working copy is either started from a server scenario or local-only (made with New, Duplicate or Import). Icons on each row tell you about it; hover one for its meaning:

- **Laptop** (green): the copy exists only on this computer and is not linked to a server scenario.
- **Dot** (amber): you changed the copy since it was downloaded.
- **Cloud with an arrow** (blue): the server version changed since you started the copy.
- **Crossed-out cloud** (grey): the scenario is no longer on the server; your downloaded copy is kept.
- **Export arrow** (amber, the Unexported badge): the copy has changes not yet exported as JSON.
- **Warning** (red): the file is not a readable scenario; the tooltip says why, and it cannot be opened.

Each tab has a **Facility:** drop-down above its list. **All** comes first, then the facilities that tab's names carry, sorted ignoring case; a name without a prefix such as `C1-OAK` is grouped under **Unknown**. Picking a facility narrows only that tab's list, the counts in the tab headers stay the full counts, and a selected row the filter hides is deselected. A command that selects a row the filter would hide (New, Import, Duplicate, a merge, Open) sets that tab back to All, as does a chosen facility whose last scenario disappears. The filter starts at All each time the editor opens, returns to All when you switch ARTCC, and is not saved.

A single click selects a row; a double-click, or Enter, opens it. Opening a vNAS row with no working copy starts one, so your edits never touch the downloaded scenario.

The status line along the bottom reports what the last command did ("Created {name}.", "Duplicated {source} as {name}.", "Deleted {name}.", "Imported {name}."; for several files "Imported {n} of {m} files; {k} failed (see notices)." with no "; 0 failed" clause when none failed, and for one that failed "Could not import {file} (see notices).").

The notices button lists anything that went wrong, headed "1 problem" or "{n} problems". A command's notices stay until that kind of command next succeeds (a later Export that writes its file clears the earlier Export notices); a refresh clears only its own. After New, Duplicate, Import, Delete, Start working copy, or an Open you cancel at the unsaved-changes question, the list selection stays on, or returns to, the copy open in the editor.

### Editor Commands

A menu bar (**File** and **Tools**) sits above the toolbar. The **File** menu and the list's right-click menu carry the scenario-file commands:

- **New scenario**: a new local-only scenario.
- **Duplicate**: a local-only copy of the selected working copy, named "{name} (copy)", or "(copy 2)", "(copy 3)" and so on when that name is taken.
- **Delete...**: deletes the selected working copy, after asking ('Delete the working copy "{name}"? Its text is kept as a backup unless backups are off in Settings.'; a copy linked to a server scenario adds "The link to its server version is lost."). Its text is kept as a backup first (see Backups below).
- **Import...**: adds scenario files (`.json`, or a `.zip` from Export JSON) as working copies. A zip must hold `{id}.json` and, optionally, `{id}.sidecar.json`; its sidecar is stored beside the new copy as its scenario sidecar. Compare… compares the scenario file only: for a zip the merge window notes "YAAT-only settings in this file are not merged; the working copy keeps its own.", and the zip's sidecar is not stored.

  Under a new id an existing sidecar is never replaced ("{file name} already had a sidecar with YAAT-only settings; it was kept."), and with **Keep id** the old sidecar is backed up first and replaced. A zip that is not one of these is refused with "{file name} is not a scenario zip: it must hold {id}.json and, optionally, {id}.sidecar.json.", and one whose sidecar cannot be read imports the scenario alone ("The sidecar in {file name} could not be read; the scenario was imported without it.").

  A file whose scenario id is already taken asks what to do with it. **Compare…** (the default, so Enter presses it) shows the file beside the scenario that has the id in the merge window, two-way ("Compare import: {name}", the working copy or, with none, the server version as mine, the imported file as theirs), because the two have no common starting version and you choose every difference; an open copy with unsaved edits is asked about first.

  **Apply** writes the merged scenario over the working copy (an open editor reloads it), or, for an id only the server holds, makes that scenario's working copy from it, still started from the server scenario; a merged id that is not the file's id is refused with "Not written: the merged scenario's id is not {id}".

  Once **Apply** has written, that file is done and the question is not asked again (a single file's status line reads "Merged {file} into {name}."); after **Cancel**, or a Compare that wrote nothing, the question is asked again. Compare… is never applied to the remaining files. **Import as a new copy** imports the file as a separate local copy named "{name} (copy)" (or "(copy 2)", ...), **Keep id** replaces what holds the id, and **Skip** (also Esc or closing the dialog) leaves the file out.
  A file an older YAATEdit wrote can hold empty numbers YAAT cannot read (a preset or initialization trigger with no time offset, a generator with an empty start offset, distance or time). The import stores it repaired, with each empty time offset as 0 and each empty generator number left unset, and says "{file}: imported; fixed N empty numbers YAAT could not read." Apply in the merge window, **Compare with…** and **Merge server changes…** repair the same way, and the editor repairs a copy stored before this fix when it opens it.
- **Compare with…** (right-click menu, after **Merge server changes…**): opens the **Compare scenarios** window to compare any two scenarios of the ARTCC in the merge window. "Mine: the working copy your choices are saved to. Theirs: the scenario to compare it with."

  **Mine** lists the working copies, and **Theirs** the server scenarios (as "{name} (server)"), then the working copies (as "{name} (working copy)"), then **File…**, which asks for one scenario file, in a picker titled "Compare with a scenario file", once you press **Compare**. The row you right-clicked is preselected. **Compare** (the default) is off, with "Pick two different scenarios.", while both sides name the same scenario; the window remembers its size and place.

  With no working copy the notice says "Compare changes a working copy, and this ARTCC has none. Double-click a scenario on the vNAS tab to start one." A file whose artccId names another ARTCC is still compared, with the notice "{file name}: written for another ARTCC; compared in {ARTCC}". An open copy with unsaved edits, on either side, is asked about first.

  The merge window is titled "Compare: {mine} with {theirs}", with mine captioned "working copy" and theirs "server version", "working copy" or "file". A copy compared with its own server scenario is three-way over "the server version this copy started from", like Merge server changes: **Apply** moves the base forward and clears the server-changed badge, and **Add the server version as a new copy** is offered.

  Any other pair has base "none" and the note "These two scenarios have no common starting version, so you choose every difference.", and **Apply** writes the merged scenario over your working copy (an open editor reloads it).
- **Save a copy...**: writes the selected scenario to a file of your choice.
- **Export JSON...**, **Export ATCTrainer-compatible JSON...** and **Export all unexported...**: see [Exporting JSON](#exporting-json).

The toolbar keeps the ARTCC, **New**, **Duplicate**, **Test in Room** (below), **Refresh** (reads the ARTCC list again, then downloads the server scenarios again; enabled even when no ARTCC is shown), **Undo**, **Redo** and **Save**. **Tools > Spawn planner...** opens the [Spawn planner](#spawn-planner) over the open copy; it is greyed out while no copy is open. **Tools > Route composer...** opens the [Route composer](#route-composer) the same way.

**Tools > Apply route...** opens [Apply Route](#apply-route) for the selected aircraft; it is greyed out while none is selected. **Tools > Scenario metrics...** opens [Scenario metrics](#scenario-metrics) over the open copy; it is greyed out while no copy is open. **Tools > N-number finder...** opens the [N-number finder](#n-number-finder) over the open copy; it is greyed out while no copy is open.

**Tools > Export RPO sheet...** opens the export window of [Routes and Timing](#routes-and-timing) over the shown ARTCC; it is greyed out only while no ARTCC is shown. **Tools > Search and replace...** opens [Search and replace](#search-and-replace) over the shown ARTCC; it is always enabled, and with no ARTCC shown a click opens nothing.

**Tools > Procedure fixup...** opens [Procedure fixup](#procedure-fixup) over the shown ARTCC; it is always enabled, and with no ARTCC shown a click opens nothing.

Most greyed-out buttons and menu items of the editor and its windows say in their tooltip what they need.

### Comparing and merging

The merge window shows two versions of a scenario side by side, **mine** (usually the working copy **Apply** writes) and **theirs**, and, when the two started from a saved version, that **base** too. It opens from three places:

- **Merge server changes…** (right-click menu, on a working copy with the blue cloud icon): mine is the working copy and theirs the server version, three-way over "the server version this copy started from" ("Merge server changes: {name}"). A copy with no saved base is two-way, with the note "YAAT has no record of the version this copy started from, so you choose every difference." **Apply** writes the merge onto the server version, so the blue cloud clears.

  In the **Whole scenario** menu, **Take theirs for everything, auto-merged changes too** chooses the server version for everything (**Apply** writes it), **Keep mine for every clash** (**Keep mine for every difference** when the merge is two-way) keeps your edits, and **Add the server version as a new copy** makes a local-only copy of the server version instead.
- **Compare…** in the import id question: the imported file beside the scenario that has its id, as described under **Import...** above.
- **Compare with…** (right-click menu): any two scenarios of the ARTCC, as described above.

An open copy with unsaved edits is asked about first. **Apply** is on once every clash is chosen. It runs the editor's checks over the merged scenario, read with its scenario sidecar (the one kept beside the copy; the merge itself writes the scenario without it; TAXI routes are checked once the copy reopens in the editor); any errors and warnings show in one "Merged with problems" box (notes are left out of it), and **OK** applies the merge anyway.

The checks run in the background: while **Apply** works, every choice, editor, **Previous** and **Next**, **Cancel**, **Add the server version as a new copy** and the close box are unavailable, and they come back if Apply fails.

An open editor reloads the copy Apply wrote. **Cancel** or the close box writes nothing. On the **Aircraft** tab, ✎ on an aircraft opens it in the aircraft editor (MERGED AIRCRAFT), with the ARTCC's airports and positions in its pickers once they have loaded.

The panes name positions as the editor does, from the ARTCC config: the student position, an ATC position (and the ATC position order panes) and a trigger's position by name, and an initialization trigger as its time and command. Before the config loads, or when it cannot be read, a position shows its bare id; a loaded config that lacks an id shows "{id} (not in the ARTCC config)".

### Test in Room

**Test in Room** loads the selected working copy into the room you are in, so you can try it at once. It is available when you could load a scenario from the main window: connected, in a room, as a mentor or instructor, and with no load already running. A copy of any ARTCC you may edit can be tested. A corrupt copy cannot be tested.

If the copy is open with unsaved edits, the editor first asks 'Save your changes to "{name}" before testing it in the room? Discard changes tests the last saved version.', with **Save**, **Discard changes** and **Cancel**. If the room already runs a scenario, the editor asks "Replace the running scenario?" in its own window; **Cancel** leaves the room as it is, and **Replace** loads the copy without the main window asking again.

A copy with difficulty levels or solo pacing still opens the main window's scenario setup dialog before it loads.

The room runs the sidecar the editor shows, not the server's bundled one: the runways, the student's lowest position and the YAAT-only settings come from the sidecar file the editor shows, the one kept beside the copy. With no sidecar file or one that cannot be read, the room runs the copy with no sidecar at all. A sidecar that does not parse fails the load with "The Test in Room sidecar does not parse: {warnings}".

A Test in Room load never enters **Recent Scenarios**.

### Editing a Scenario

The open copy shows in two tabs beside the list.

**General** is one scrolling page of collapsible sections, each collapsing to a one-line summary: the scenario's details and settings, ATC positions, initialization triggers, flight strip placements, and the generators: the arrival generators, then the YAAT-only VFR arrival and overflight generators, each of those two titled with a **YAAT-only** badge. A generator row's **Enabled** box is two-state, ticked unless the generator is set off: unticking turns the generator off, ticking removes the setting so it follows its start and stop times again. A generator whose sidecar sets it explicitly on (an older setting) shows ticked, runs from the start whatever its times and says so in its tooltip. The collapsed Generators header counts and summarizes all three lists. A pick from a list applies at once; a typed field applies when you leave it or press Enter. A value the field cannot take shows an error under it and changes nothing.

The **Settings** section holds three YAAT-only fields, each with a **YAAT-only** badge. **Lowest position worked** is the lowest position the solo student works: a pick of None then DEL up to the student position's own level (all five when the scenario has no student position or the position's level is unknown, or while the ARTCC config has not loaded); None removes the setting.

A value already stored above the student's level stays listed until you pick a lower one, and the Checks warn about it (see below). **Live session** is a checkbox under Auto-delete that marks the scenario as a live-session scenario. **Active runways** has one labelled box per airport the scenario needs: the primary airport first, then each airport an `ARWY` initialization trigger names or the sidecar already lists a runway list for.

The rest of the scenario's airports sit under a collapsed **Other airports ({n})** group; typing runways into one of those boxes leaves it there until the copy is next reloaded or an undo or redo runs, when it moves up with the others. Each box takes a runway list as the `ARWY` command does (`28L 28R`, `D28L A28R`); type `NONE` for no active runways and leave a box blank to remove that airport's entry. A list that does not parse shows its error under the box and changes nothing.

An airport with no entry whose scenario has an initialization trigger running `ARWY` at time 0 shows "From ARWY trigger: {runways}" in its empty box; that is a hint, not a value. Each edit is one undo step ("Edit active runways", "Edit lowest position worked", "Edit live session"). When sidecar writing is off (see Scenario sidecar) the two sidecar-only fields, Lowest position worked and Active runways, are disabled and say why; **Live session** stays editable.

Without navdata an Active runways box refuses a list with "Navdata not loaded: the runways can't be checked." An airport the sidecar lists under a key written before navdata loaded (a non-CONUS ICAO such as PHNL) is saved under its canonical key (HNL) when you edit its runways.

**Aircraft** lists the scenario's aircraft in a sortable grid (Callsign, Type, Transponder, Spawn delay, Airport, Start, Route, Presets, Auto-track) with **Add**, **Duplicate** and **Remove**. **Duplicate** and **Remove** act on every selected row: each copy goes right after its own original and the last copy is selected, and each is one undo step ("Duplicate {n} aircraft", "Remove {n} aircraft"). **Remove** with more than one row selected first asks "Remove {n} aircraft from this scenario? Undo brings them back." with **Remove** and **Cancel**; one selected row is removed at once. The grid remembers its column order, widths and sort on this computer.

The grid runs across the top of the tab (drag the bar under it to make it taller or shorter) and keeps the selected aircraft in view. Selecting an aircraft shows its details across the full width below the grid, grouped under General, Starting conditions, Flight plan, Preset commands and Auto-track: callsign, type (with suggestions), transponder, spawn delay, airport, the starting condition and its fields, the flight plan, preset commands, and auto-track. **Taxi time (seconds)** and **RPO note** are YAAT-only fields that vNAS does not use, so each label carries a **YAAT-only** badge. A note longer than 64 characters shows "Over 64 characters: the live note is cut to 64" under the RPO note box, because the aircraft's live note is cut to 64 when it spawns.

**Import notes…** (the Aircraft tab toolbar, after Remove) fills the RPO notes from a notes sheet, a CSV or TSV file with a header row. Its file picker is "Import notes" (filter "Notes sheet": .csv, .tsv, .txt). The delimiter is a tab when the first non-blank line holds one, else a comma; quoted fields follow RFC 4180; headers are case-insensitive. **CALLSIGN** and **NOTES** are required. **TYPE** and **SPAWN DELAY** (seconds or m:ss) only check the sheet against the scenario and never change it. An empty NOTES cell leaves that aircraft's note as it is. The notes are written as one undo step, "Import notes", and an "Import notes" box then says "Imported {n} notes" and lists each issue, such as "{callsign}: no aircraft in this scenario", "{callsign}: note is {n} characters; the live note is cut to 64", a TYPE or SPAWN DELAY that differs from the scenario, "Missing column: CALLSIGN" or "Missing column: NOTES", a callsign several aircraft share (each gets the note) or a callsign listed on several rows (the last note given is used), "Row {row}: a quote is not closed; the rest of the file was not read", and "Row {row}: a note with no CALLSIGN", where {row} is the spreadsheet row (the header is row 1).

The command box of a preset command (and of an initialization trigger on the General tab) suggests as you type, as the command box does in a room. A popup under the box shows the typed command's signature line, then a list of commands, conditions and arguments, never callsigns. A preset's fixes and procedures come from that aircraft's own flight plan and its runways from the scenario's primary airport; a trigger has no aircraft. **Tab** takes the highlighted suggestion and keeps the cursor in the box (with nothing highlighted it moves on to the next field), **Up** and **Down** move the highlight, **Esc** closes the popup, and clicking a suggestion takes it. **Enter** closes the list and applies what you typed, never the highlighted suggestion.

On the flight plan's **Route** line, **Find route…** opens a flyout "Find route · {callsign}" (✕ closes it) that searches for real routes between the plan's departure and destination (shown read-only as From → To). It starts from the start runway, the filed type and the airline of the callsign, as its caption says; **Runway**, **Suffix**, **Airline** and **Type** can each be overridden, then **Search** asks again.

With a **Suffix** that is not RNAV-capable, navdata never offers a route that leaves a SID or joins a STAR at a VFR waypoint, and with a non-RNAV suffix none at an RNAV-only waypoint either, and none with a long direct leg between navaids or fixes (80 NM off the low structure, up to 260 NM between high-altitude navaids).

A bar of pills shows each source and how many routes it gave (csko, navdata, preferred, history), or "failed" with its reason on a line of its own that ✕ dismisses; the history source needs a connection to a YAAT server. The list shows each **Route**, its **Sources** and, under **Filed**, how many flights filed it, with one note line per row; only the first ten routes that only navdata offers show until **Show all {N} navdata routes**.

**Cruise altitude (ft)** previews what Apply would file for the chosen route: it is filled from the route when the flight plan's is empty, and otherwise the flight plan's is kept ("The flight plan already says {N}; it is kept."). Check **Also apply callsign {callsign} and type {type}** to take a callsign and type seen with that route.

**Apply** writes the route, the cruise altitude only when it was empty, and the callsign and type only when checked, as one undo step ("Apply found route"); **Cancel**, Esc or a click outside closes the flyout without writing.

For a parking start, **Pick on map** beside the Parking field opens a map of the airport ("Pick parking — {airport}"): click a parking spot to select it, then double-click it or press **OK**.

**Assign gate**, beside **Pick on map**, opens the same map as "Assign gate — {airport}" with the airport's stands ranked for this aircraft. Each stand is coloured by its reason (green preferred, red too small, purple another airline's, grey taken) and listed on the right as "{stand}: {reason}": "preferred for {airline}", "fits", "too small (span cap {cap} ft)", "another airline's" or "taken until {time}". Three modes choose the stand **OK** writes.

**Anywhere** draws a free stand that fits, from the best tier. **In area** draws one inside the parking area picked in the drop-down. **On map** leaves the choice to your click. A stand that does not fit can still be clicked and assigned: the status line names the reason and says it is assigned anyway. When no free stand fits, nothing is selected and the status line reads "No free stand fits; parking unchanged".

While navdata is still loading the picker notes "Navdata is still loading, so airlines' own gates are not known yet". The pick is one "Edit parking" undo step, as with **Pick on map**.

**Undo** and **Redo** step through every edit, and their tooltips name the step. **Save** (or Ctrl+S) writes the copy, first applying the field you are typing in. A marker beside Save shows unsaved edits. While a save is being written, Save is disabled and the status line reads "Saving…" until it ends; you can keep editing, and undo and redo still work, with anything edited meanwhile staying unsaved.

A close or switch question, another Save, **Test in Room** and opening another copy wait for the save first. If an import replaced the open copy's file while it had unsaved edits, Save asks before writing over the import: **Discard changes** reloads the import. An open copy with no unsaved edits reloads to the import without asking, even when the import replaced its file after it was read; if the import cannot be read, the editor says "Could not open {name}: {reason}" and nothing stays open.

Opening another copy while this one has unsaved edits asks whether to save them; closing the window or switching ARTCC asks too, as described under Exporting JSON.

**Backups.** Before a save, an import that keeps an id over an existing copy, a merge or a delete replaces a working copy, YAAT keeps the copy's old text as a timestamped backup, `scenarios/_backups/{ARTCC}/{scenario id}/{date}-{time}.json` in the YAAT data folder (UTC). A save that changes nothing since the last backup adds none. Only the newest backups of each scenario are kept; set how many under **Tools > Settings > Session > Scenario Editor**, **Backups to keep per scenario** (0 to 100, default 10; 0 keeps none), and a lower number removes the extras at that scenario's next backup. If a backup cannot be written, nothing is saved, imported, merged or deleted and the editor says why. To restore one, import its file with **Import...**. A save that moves settings out of the copy into the sidecar (below) keeps one backup even with **Backups to keep per scenario** at 0. The copy's scenario sidecar (below) is backed up beside each of these, and before every save that writes it, as `scenarios/_backups/{ARTCC}/{scenario id}/sidecar/{date}-{time}.json`, by the same rules and pruned to the same number, with the same forced backup; if it cannot be backed up the editor says "Could not back up the scenario sidecar: {message}" and nothing is saved.

**Scenario sidecar.** The editor opens each copy merged with its scenario sidecar, so the YAAT-only settings (taxi time and RPO note, the VFR arrival and overflight generators, the live session, the active runways, the lowest position worked, the IFR generators' on/off switches) show and edit like any other field.

The sidecar is `{scenario id}.sidecar.json` in the `local` folder beside the working copy in the YAAT data folder, and only this machine has it; scenario authoring (the editor, Test in Room, Export, the RPO sheet, merge **Apply**, **Duplicate**, an import) never uses **Sidecar checkout folder**, which is the Airport Editor's alone.

A working copy made from a vNAS scenario (**Search and replace** saving one too), and a copy made by **Add the server version as a new copy**, start with a copy of the sidecar YAAT ships for that scenario id, taken once; after that the file is the author's own and the shipped one is not read again. Every save splits the copy: those settings go to the sidecar, the rest to the working copy (indented). Sidecar entries for an aircraft or generator the copy lacks are kept as they are.

**Duplicate** also copies the source copy's sidecar to the new id (an import under **Import as a new copy** copies none); a sidecar the new id already has is kept ("{new name} already had a sidecar with YAAT-only settings; it was kept."), and a copy that fails shows "Could not copy the scenario sidecar: {message}" with the scenario copy still made. Deleting a copy backs up and deletes its sidecar, and discarding a new copy deletes it.

A save, whether from Save, the close question or Export and Merge, checks the copy and the sidecar first.

When either changed on disk since the editor opened it, a **Changed on disk** box names the file ("The scenario file for \"{name}\" changed on disk since it was opened.", the sidecar, or both).

It offers **Overwrite**, which replaces the change on disk with your edits (for a changed sidecar, the Lowest position worked and Active runways in the file are written as the editor shows them, a setting the editor lacks being removed), **Reload from disk**, which drops your edits and opens the files as they are now, and **Cancel** (the default, and Escape), which writes nothing.

When the sidecar was already saved and only the scenario file changed, the box's first line adds "Your YAAT-only settings were already saved to the sidecar." and its advice reads "Overwrite replaces the change on disk with your edits. Reload from disk drops your edits to the scenario file, keeps what was already saved to the sidecar, and opens the files as they are now."

Cancel leaves the status line "Nothing was saved: the file changed on disk since it was opened ({path}).", or "The sidecar was saved, the scenario file was not: it changed on disk since it was opened ({path})." when the sidecar was already written; the verdict comes first, so a long path is what gets trimmed.

An import or merge the editor made itself asks only its own overwrite question. A sidecar that cannot be written reads "Could not write the scenario sidecar: {message}", and nothing is saved.

Sidecar writing turns off, with a line in the status bar saying why, when the sidecar file cannot be read or the copy has no place for a sidecar ("Sidecar writing is off: the working copy has no place for a sidecar."); the settings then stay in the working copy as before. Problems reading the sidecar show at open as "The scenario sidecar has problems: {warnings}". Save waits while a **Discard changes** reload is pending.

### Spawn planner

**Tools > Spawn planner...** opens "Spawn planner — {scenario}" over the open copy. It sets the spawn delay of the scenario's aircraft from time bands or a workload curve, so you do not type each delay. The window is separate from the editor and stays open while you keep editing; only one is open at a time, a second click on the menu item brings it forward, and it closes when the open copy closes or another copy opens, and when the editor closes. An edit you make in the editor drops the planner's preview and re-counts its matched aircraft.

The inputs are on the left, the results on the right.

- **Filter** picks the aircraft to plan: **Flight rules**, **Traffic**, **Departure**, **Destination**, **Approach**, and **Leave out departures from**, **Leave out arrivals at** and **Leave out callsigns** to exclude. A blank box matches any; the line under them says how many aircraft matched. Aircraft outside the filter keep their delays.
- **Mode** is **Bands** or **Workload**. In **Bands** each row is a stretch of the scenario: **From (min)**, **To (min)**, the **Interval** between spawns, and **Jitter + (s)** and **Jitter − (s)**; **Add band** and a row's **Remove** change the list, and a row shows its error or a warning (for example when bands are out of order) beneath it.

  In **Workload** you set **Start (%)** and **End (%)**, the **Interval at 100 % (s)** and **Interval at 0 % (s)**, **Jitter (s)** and the **Graph step (s)**, and tick **Place every matched aircraft** to fit all of them rather than as many as the curve allows. The curve is a list of **Control points** (**Time (min)** and **Percent**, with **Add point** and **Remove**); you can also drag the points on the graph.

  **Peaks**, **Peak (%)**, **Trough (%)** and **Auto-fill** lay out an alternating curve for you.
- **Minimum same-origin gap** is the least time between two spawns from one origin (a departure airport, an arrival fix, or a runway for On Final starts). The note under it says it is a time between spawns, not a separation standard: 60 s suits departures and terminal fixes, 90-120 s suits en route fixes, mixed speeds and starts on final, and 120 s, or 180 s behind a super, also clears the wake waits.

  Its tooltip gives the distances: 60 s at 150 kt is 2.5 nm, under the 3 nm radar minimum; for wake, a departure on the same runway waits 2 minutes behind a heavy and 3 behind a super, and arrivals need up to 6 nm behind a heavy and 8 behind a super on final.
- **Order**: tick **Random order** to shuffle which aircraft takes which slot. The **Seed** makes the shuffle and the jitter repeatable, so the same seed gives the same times; **Reroll** picks a new one.
- **Length**: **Planning length (min)** is how long the plan may run, and **Working time after the last spawn (min)** is the time the students need after the final spawn (the hint says about 10 min for a departure near the runway and 15-20 min for arrivals, en route traffic or long taxis). **If spawns run past it** says what to do when spawns would run beyond the planning length: **Extend the planning length**, **Compress the intervals**, or **Leave the overrun**.

  **Extend planning length** is offered whenever the last spawn leaves less than the working time, not only on an overrun, and is disabled when there is nothing to extend; it sets the planning length to the last spawn plus the working time and previews again. A plan that leaves less than the working time shows the warning "The last spawn at {time} leaves {m:ss} to work it; the plan asks for {n} min."

  Compressing can bring same-origin spawns closer than the minimum gap; the preview then warns "Compressing the intervals would put same-origin spawns {gap} s apart, under your {minGap} s minimum gap."

On the right, the graph shows the previewed spawns per bucket as bars, and in Workload mode the curve and its control points. Press within a few pixels of a point's dot and drag to move it: the row's **Time (min)** and **Percent** boxes and the curve follow, the time rounds to 0.1 min and the percent to a whole number, and the point stays inside the plot. **Esc**, or losing the pointer, puts the point back where you grabbed it; a plain click, or a press away from every dot, changes nothing. The cursor becomes a hand over a dot you can grab, and dragging never reorders the rows. **Start (%)** and **End (%)** are not on the graph and are not draggable. The table lists each planned aircraft's **Callsign**, **Type**, **Origin**, its delay **Now** and its **New** delay. **Unassigned** names the aircraft that could not be given a time, and **Warnings** lists the preview's warnings and any error, including a plan file that could not be read or written.

**Preview** computes the plan and shows it without changing the scenario. **Apply** writes the new delays into the scenario as one undo step, "Apply spawn plan", recomputed against the copy as it is now with the same seed; the Aircraft tab shows the new delays, and a single **Undo** takes them back. With **Extend the planning length** chosen and the last spawn leaving less than the working time (an overrun or not), Apply also sets the planning length to the last spawn plus the working time. **Save plan...** writes every input to a plan file and **Load plan...** reads one back, starting in the folder you last used; a file from another version is refused, and an airport the scenario lacks matches no aircraft.

### Route composer

**Tools > Route composer...** opens "Route composer — {ARTCC}" over the open copy's ARTCC; it is greyed out while no copy is open and needs no room. You build a route by clicking points on a map and save it to your route library, so it is there to pick later. The window is separate from the editor and stays open while you keep editing; only one is open at a time, a second click on the menu item brings it forward, and it closes when the open copy closes or another copy opens, and when the editor closes.

- **Adding points.** Click the map to add a point.
  A click on a drawn fix, navaid or airport adds that fix; a click within 0.1 NM of a fix is written as that fix, and a click anywhere else as a fix-radial-distance (FRD) point from the nearest VOR/DME, VORTAC or TACAN whose standard service volume holds the click (25 NM for a terminal or undefined class, 40 NM for a low or high class), else as a latitude/longitude point written like `3904N/10916W`, rounded to the minute. A click is never refused, and a saved latitude/longitude point keeps its text.
  A new point goes after the selected one, or at the end when none is selected.
  Drag a point to move it, right-click it for **Delete point** and **Insert after**, and press Delete to remove the selected one. **Ctrl+Z** and **Ctrl+Y** undo and redo each add, move and delete. Middle-drag pans and the wheel zooms.
- **Reading the route.** Under the map, the nav-path text shows the route as it will be written and the line beneath it shows warnings or why a point cannot be written, such as a point that was displaced from where you clicked. The status bar says when navdata is still loading.
- **Maps.** The **Maps** drop-down at the top right of the map lists every video map of the ARTCC's vNAS config, ordered by STARS id (maps without one last) and then name, all unticked. Ticking a map downloads just that map, draws it and keeps it for the next tick; with no room joined the download is cached, and with a room joined it is shared with the radar.

  If a map is not cached and you are offline, "The video map {Name} is not on this PC yet. Connect to the internet and tick it again." appears and the box unticks; "Could not load the video map {Name}: {message}" does the same for any other failure. When the list itself cannot be read the window says "Could not load the video maps of {ARTCC}: {message}".
- **The route library.** The list on the left holds your saved routes for this ARTCC; **Show all ARTCCs** lists every one. Pick a route to edit it. Type a **Name** and a **Color (hex)** (#RRGGBB), then **Save** writes the route; **New** starts an empty one and **Delete** removes the selected route.
  When the route has unsaved changes (its name, colour or points differ from when it was loaded, saved or started), **New** or picking another route asks "Save your changes to the route "{name}" before leaving it? Discard changes drops everything since the last save." with **Save**, **Discard changes** and **Cancel**: Save writes it first (a save that fails keeps you on the route with its message), Discard changes drops the changes, and Cancel keeps the route, its points and its undo history.

  **Delete** never asks.

The editor checks the scenario as you edit. Errors show in red and warnings in amber beside the field they are about, notes in grey-blue, and an aircraft row in the grid carries a marker for its findings. Notes are advisory: the scenario runs as written and the note says how YAAT treats it.

On the General tab the hint sits under the Name, Minimum rating, Primary airport, Student position and Lowest position worked boxes, under the Initialization triggers list and under each ATC position, VFR arrival and overflight generator row; adding a row keeps the hints, and removing or moving a row, undo, redo or an import clears them until the next check run.

An aircraft that parks at a stand, or whose first TAXI preset ends at one, warns "{callsign} and {other} both name stand {stand} at {airport}." when another aircraft at that airport names the same stand in a TAXI preset (two parked starts alone do not warn; **Assign gate** already avoids a taken stand).

The checks also say:

- **Type** (warning): "YAAT doesn't recognize type {type}; it will fly with generic jet performance." The type is read as YAAT flies it, so `B738/L` is fine, and a type YAAT flies as a sibling type (such as E55P) does not warn. A note says when the callsign's airline does not operate the type ("{airline} doesn't operate the {type} (YAAT fleet data).").
- **Start type** (note): "While HFR {departure} is armed, this departure does not spawn until released (REL)." for a delayed runway departure with a flight-plan departure, preset commands or not.
- **Lowest position worked** (warning): "Lowest position worked ({level}) is above the student position {callsign} ({level}); the room ignores it." as a hint under the picker, with the Checks path Settings › Lowest position worked; clicking it goes to the picker. It does not appear without a student position, for a student position of unknown level, or in the merge window's checks.
- **The scenario as a whole**: a note when no initialization trigger runs ARWY and no airport has active runways in Active runways ("YAAT will ask the mentor to choose active runways when this scenario loads. Set them in Active runways."); a warning for a minimum rating YAAT does not recognize; a note when the name has no `S1-OAK`-style prefix (Load Scenario lists it under "Unknown"); a warning when the scenario has no aircraft and no generators. A generator warns when its initial distance is beyond its max distance, its min altitude is above its max altitude, a VFR arrival generator's direct-to does not resolve, or an overflight generator's exit distance is at or inside its max distance.
- **Ground map** (warning): "vNAS has no ground map for {airport}. YAAT can't park or taxi aircraft there; runway and airborne starts still work." under the Primary airport box when it is the scenario's primary airport, else in the Checks list at the scenario level. When the map could not be fetched or read, the field shows **Not checked** instead. The editor looks each map up once while it is open.
- **Parking** (warning): "Stand \"{spot}\" isn't on the vNAS ground map for {airport}; YAAT may not be able to place this aircraft." when the map loaded and has stands. The merge window's Apply checks skip both ground-map checks.
A TAXI preset command the editor cannot route shows **Not checked**: the airport has no map, the destination is `@GATE` or a stand prefix, or the aircraft could not be placed.

Strip preset steps are checked too. A strip step that would fail in a session, such as an annotation on a strip that is not on the rack or a move to a bay the student cannot use, shows as an error on that preset; an aircraft whose strip does not print where you might expect shows a note (an arrival's strip prints only when the aircraft is close, an approach student's strip appears at the takeoff roll). A strip step shows **Not checked** when the scenario's ARTCC config could not be read, no student position is set, or the aircraft is pattern traffic whose step names its arrival strip.

**YAAT-only settings.** A purple **YAAT-only** badge marks each field that needs the scenario's sidecar: the VFR arrival and overflight generators, an arrival generator's **Enabled** checkbox, the General tab's **Lowest position worked**, **Live session** and **Active runways**, and an aircraft's **Taxi time (seconds)** and **RPO note**. Hover it for "Needs the scenario's sidecar: a scenario that uses this is no longer ATCTrainer-compatible."

A chip in the status bar, left of **Checks**, shows "ATCTrainer-compatible" in green while the scenario uses none of them, else "YAAT-only: 1 setting" or "YAAT-only: {n} settings" in purple. Click it to list each setting; a link goes to its field (its tab opens, its section expands and the field is focused, and an aircraft field selects that aircraft). Each of the three General settings counts when set (Active runways once per airport with an entry) and links to its field.

The **Checks** badge at the right of the status bar counts every finding of the open copy, scenario-wide and aircraft ones, in red (errors), amber (warnings) and grey-blue (notes); findings that are only "not checked" are left out. With none it shows muted, "Checks" with a check mark and "No problems", and cannot be clicked. Click it to list them under "{n} findings in {scenario name}" (the scenario id when it has no name), Error first, then Warning, then Info.

Each row has a severity chip, the message and an underlined path such as "Settings › Minimum rating", "ATC positions › row 2", "Generators › VFR arrival 1" or "Aircraft › {callsign}". Click a row to close the list and go to the field: its tab opens, its section expands and its box is focused (for the triggers, the first row or **+ Add**); an aircraft finding selects the Aircraft tab and that aircraft.

The Aircraft tab's header shows a glyph and "Empty scenario" when the scenario has no aircraft and no generators. The status bar's message, save message and checks text trim with an ellipsis (the full text is a tooltip) so the YAAT-only chip and this badge always stay in view. The status bar's text shows only "Not checked: navdata is not loaded." and a failed run of the checks. An editor opened before navdata has loaded shows that text and checks the scenario itself once the load ends.

### Apply Route

Apply Route stamps a route and a profile onto the selected aircraft in one step. Open it from **Tools > Apply route...** or the **Apply route...** button beside the flight plan's Route line on the Aircraft tab; it needs an aircraft selected. The window "Apply Route — {callsign}" (titled "Update {n} aircraft" in Update mode) is modal over the editor, and a field you were typing in is applied first so the stamp starts from the aircraft as shown.

The Aircraft tab's grid takes several rows: **Ctrl+click** adds or removes a row and **Shift+click** selects a range, and the last row you clicked stays the one the detail panel shows. A multi-selection also feeds [Update callsigns and routes](#update-callsigns-and-routes) below.

- **Route.** The list holds your saved routes for the scenario's ARTCC; tick **All ARTCCs** to list every one. **Find route...** opens the same search as on the Aircraft tab; its Apply hands the route to this window ("Found route: ...") and writes nothing yet.
- **Profile.** Pick a profile to stamp. A profile sets the aircraft's starting conditions, flight plan, preset commands and auto-track, and carries pools to draw the type, callsign prefix, runway and parking from. A line under the list names a profile problem.
- **Preview** draws the pools once and lists the **Changes**: each field, what it is **Now** and what it is **After**, without touching the scenario. Warnings show above the list. **Apply** is off until a Preview, and picking another route, profile or aircraft clears the preview.
- **Apply** writes the previewed changes as one undo step, "Apply route", with the same draws, and closes the window. **Cancel** and the close box write nothing. A warning that starts with **Error:** names something the stamp could not write; **Apply** stays off while one shows, so fix the profile or the route and Preview again.

#### Update callsigns and routes

The switch at the top of the window changes between **Apply to this aircraft** and **Update the selection ({n})**, which works over every aircraft selected on the Aircraft tab (one selected row is a selection of one) with the chosen route and profile. The heading and the window title read "Update {n} aircraft"; switching back restores "Apply Route — {callsign}".

- **Callsigns** re-rolls each aircraft's type and callsign from the profile's pools and copies the type into the filed flight plan's type. **Routes** writes the rest of the profile (airports, route and flight plan, starting conditions, presets, auto-track). Both are ticked; untick one to update only the other. Changing either clears the preview.
- **Preview** lists each selected aircraft with its callsign and route now and after the update, ticked when the update changes it.

  An aircraft it leaves alone is greyed with the reason and cannot be ticked (and lists no warnings): the profile stamps Heavy only and the type is another wake class, no free callsign was found in the profile's pools (100 tries; a callsign is never renamed to a duplicate), a warning starting with **Error:**, no route is chosen or the route does not convert, or there is nothing to change.

  An aircraft the update changes lists its non-error warnings under its callsign and route lines, one amber warning triangle and the text each (such as a cruise altitude above the new type's ceiling, a fix joining a STAR mid-procedure, or an IFR cruise that does not fit the course). No two updated aircraft share a callsign, ignoring case.
- **Update** writes the ticked aircraft as one undo step, "Update callsigns and routes", with the same draws as the preview, and leaves the window open with a line such as "{n} updated, {m} left unchanged." It is off until a Preview and while nothing is ticked. Changing the mode, route or profile clears the preview; changing the selection does not, and an aircraft deleted since the preview is left out.

The **Profiles** section at the bottom edits the profiles: **New**, **Save**, **Duplicate** and **Delete**, with a box for each setting. Three of the lists are text boxes:

- **Pools** (types, callsign prefixes, runways, parking spots) are comma separated.
- **STAR aliases** are one "FROM TO" per line: the STAR, then the one that replaces it.
- **Preset commands** are one "{seconds} {command}" per line; a line with no leading seconds runs at spawn.

A line that does not read shows "Line {n} of {list}: {reason}" under the profiles list, for example "write the seconds without a sign" or "the seconds are too large". **Save** and **Duplicate** are refused while a list has such a line, and while a number box (altitude, speed, heading, cruise altitude, cruise speed, handoff delay) holds text that is not a number (a blank number box saves as empty); the message reads "{label}: "{text}" is not a number". A blank name is refused too.

### Scenario metrics

**Tools > Scenario metrics...** opens "Scenario metrics — {scenario}" over the open copy: a window of cards that count and rate the scenario's aircraft. The window is separate from the editor and stays open while you keep editing; only one is open at a time, a second click on the menu item brings it forward, and it closes when the open copy closes or another copy opens, and when the editor closes. The cards follow every edit, undo and redo.

The line on top gives the total aircraft, how many are in the air and how many are on the ground. Below it, one card per kind of count lists each value with its number of aircraft: **Start kind**, **Difficulty**, **Aircraft type**, **Transponder**, **Flight rules**, **Departure**, **Destination**, **Airport** and **Approach**. A blank value counts as "(none)".

- **Rate per interval** counts the aircraft that spawn in each interval of the scenario, the interval being the **Interval (minutes)** box on top (1 to 120, default 5). Intervals with no aircraft are left out.
- **Hourly rate** gives aircraft per hour over the stretch the aircraft spawn in: overall, then departures and arrivals or overflights for each airport. A group whose aircraft all spawn at one moment has no span and shows its count with "(all at one time)" instead of a rate.
- Where the aircraft of a row differ in difficulty, the row adds cumulative tiers: **Easy** counts the Easy aircraft, **Medium** the Easy and Medium ones, and **Hard** all three, each as its own hourly rate. A custom difficulty level is reported alone, and a blank one is in no tier.
- A departure (a parking or on-runway start) is timed by its taxi seconds when they are over 0, else by its spawn delay, as the line "Departures count from their taxi time when one is set" says; every other aircraft is timed by its spawn delay alone.

**Categories...** opens a dialog with one box per card, checked while the card is shown, and **Show all**. The cards you hide stay hidden the next time the window opens. In **Tools > Settings > Session > Scenario Editor**, **Scenario metrics interval (minutes)** sets the interval the window opens with, and **Show hidden metric cards** shows every card again once you press **Apply** or **OK**.

### Flight Strip Editor

**Flight Strip Editor...** beside **Apply route...** on the Aircraft tab opens "Flight Strip Editor — {callsign}" for the selected aircraft: its flight strip as vStrips draws it, where it starts, and the strip changes its preset commands make over time. The window is separate from the editor; only one is open, it follows the aircraft you select, and it closes when the open copy closes or another copy opens, and when the editor closes.

Every change is written to the aircraft's preset commands at once as one undo step.

Renaming the aircraft keeps its strip steps: when its callsign changes on the Aircraft tab, by the N-number finder, by a found route's Apply, by Apply route or Update callsigns and routes, or by Search and replace on the Callsign field, the strip ids a preset command names (`ARRIVAL_{callsign}`, `STRIP_{callsign}`) and the half-strip keys (`HSO`, `HSS`, `HSD`, `HSM`) that use the old callsign follow it in every aircraft's presets, in the same undo step.

Other text and other callsigns are left as typed.

- **Spawn bay [bay] rack [n]** sets where the strip is when the aircraft spawns: **YAAT default** (the window says where that is, such as the first Ground bay for a tower student) or a bay the student position can use, with its rack. An arrival's strip prints to the arrival printer, so its row is read-only. Without a downloaded ARTCC config or a student position the bay pickers are disabled; set the student position on the General tab.
- **Showing the strip at T+** is the time after spawn the strip is drawn at (typed as in the preset list's T+ column), with **-15 s** and **+15 s**, and where the strip is then ("In OAK / Ground 1, rack 1", "Strip deleted").
- **Full strip** and **Half-strip** tabs: an aircraft has a full strip or a half-strip, not both. While its steps are all of one kind the other tab is disabled, and hovering over it says "This aircraft has a half-strip. An aircraft has one or the other, not both." (or a full strip).
- **The strip** (Full strip tab): the blue-outlined boxes (8A, 8B and 10 to 18) are the controller annotation boxes. Type in one and press Enter or Tab to record the text at the time shown; Escape cancels (the hint under the strip says so). While the strip is not in a bay at the time shown (still in the printer, waiting for the takeoff roll, or deleted) the boxes cannot be typed in, and hovering over one says why. A "?" shows as a check mark, and commas and semicolons are removed because they split commands.

  The printed boxes come from the flight plan; the beacon, CID and times are filled in by YAAT when the session runs, so they show as `####`, `###` and `P----`. Hover over a box for what it holds.

  A line under the strip says where it prints from: "Printed from the flight plan", or for an aircraft with no flight plan "No flight plan: printed from the FP preset at T+0:30", naming the earliest of its `DA`, `FP` and `VP` presets. A `DA` at offset 0 that the session joins after a `CFIX` is not previewed. With no flight plan and none of those presets, a dashed box reads "No flight plan and no DA, FP or VP preset: YAAT prints no strip for this aircraft" in place of the strip.
- **The half-strip** (Half-strip tab) is drawn at the time shown, and dimmed while there is none then ("No half-strip at this time. Type lines (optional), pick a bay and create one."). The first line is the callsign, which YAAT writes; the blue cells are lines 2 to 6 (type and press Enter or Tab). With none, pick a bay and rack under **Create in** and press **+ Create half-strip**; lines typed first go into the new half-strip.

  A create at a time where the half-strip is deleted is refused until you move the time. With one, the status says where it is ("In OAK / Local 1, rack 2, slot 1 · slid right · offset"), **Move to** a bay, rack and slot (slot 1 is the bottom; 0 or blank also puts it at the bottom) with **+ Move half-strip**, and **+ Offset half-strip**, **+ Slide half-strip** and **+ Delete half-strip** add those changes at the time shown.
- **Strip timeline** lists the strip moves, annotations, offsets and deletes, and the half-strip steps ("Half create", "Half amend", "Half move", "Half offset", "Half slide", "Half delete"), and the locked rows (below), in time order: edit a T+ to move a change, **Show** to draw the strip at that time, **Delete** to remove it. The change at the time shown is highlighted.
- **Move to [bay] rack [n] slot [n]** with **+ Move** adds a move at the time shown (slot 1 is the bottom; 0 or blank appends at the top, above the strips already there), **+ Offset** offsets the strip and **+ Delete strip** removes it.
- **Locked rows** are strip commands from this aircraft's other presets (with a condition, inside a compound command, or for a keyed or bay-scoped half-strip). They read "Locked · {kind}", then when they run ("at SUNOL", "after WAIT 5", "after WAIT 5, at SUNOL", "at SUNOL, then 5s"), what they do, and "← {preset}" with the preset's command in dim type.

  A command that provably names another aircraft's strip says "not this strip ({key})" in orange. A step that waits for a condition shows its time as "at or after {m:ss}".

  A locked row has **Show** but no **Delete** and no editable time; **Edit in Preset commands** (a link on a second line under the row) selects its preset in the Aircraft tab, highlighted until your next edit.

  `SCAN`, `SEP`, `RSORT` and `BLANK` commands from other presets are not listed.

  A locked row that targets this aircraft's strip at a known time (after a `WAIT`, or in a preset of its own) still changes the strip shown at its time, as the session runs it; one that waits for a condition is not applied and the checks say "Not checked: this step waits for a condition". An aircraft with no flight plan and a `DA`, `FP` or `VP` preset has no strip until the earliest fires, then the strip is in the departure printer.
- **Checks** lists this aircraft's strip findings, the same ones shown beside its preset commands: a warning on the spawn-bay row when the stored bay is not one the student position can target ("{position} has no spawn bay {bay}; the YAAT default applies."), and when the aircraft gets no strip at spawn, as an overflight or an approach student's airborne departure does ("The spawn bay is not used: this aircraft gets no strip at spawn."); a half-strip step with no half-strip ("No half-strip matching '{callsign}'"), a second create (every later half-strip step then fails with "{callsign} has several half-strips; name the bay: …"), and an aircraft with both full-strip and half-strip steps. A location- or state-dependent error on one of this aircraft's own steps that follows a conditional step from another preset shows as a warning, "{message}, unless {step}, which runs at T+m:ss or later, has changed the strip first.", since that step may have changed the strip first.

Removing an aircraft removes it from the strip placements too, in the same undo step; a duplicated aircraft starts with no placement.

### N-number finder

**Tools > N-number finder...** opens "N-number finder — {scenario}" over the open copy: a list of US-registered aircraft whose owner's ZIP code is near the scenario's primary airport, to give an aircraft a real callsign and type. Each row shows the N-number, the type, the make and model, **Registered near** (the owner's city and state) and **Distance (NM)** from the primary airport, nearest first.

The window is separate from the editor and stays open while you keep editing; only one is open at a time, and it closes when the open copy closes or another copy opens, and when the editor closes. A scenario with no primary airport shows "The scenario has no primary airport. Set one on the General tab."

The distance is to the centre of the owner's ZIP code, not to where the aircraft is based, so "registered near" is a guide to what local traffic looks like, not a position.

**Radius (NM)** (1 to 250, default 25), **Max rows** (1 to 2000, default 400), **Type** (an aircraft type designator such as C172, blank for any) and **Hide helicopters** (on by default) narrow the list. The radius, rows and helicopter choice are remembered, and are also set in **Tools > Settings > Session > Scenario Editor**.

**The FAA registry is downloaded when you ask.** Until then the window says the registry has not been downloaded and offers **Download** (with the size when the servers report it). The download shows its stage and a progress bar with **Cancel**; the FAA registry and ZIP code centroids are fetched once and kept on this computer.

A registry older than 30 days still works and shows how old it is with **Download again**; a failed download shows the reason with **Try again**, and a registry already on disk stays in use.

Select a row and press **Use for selected aircraft** to set the selected Aircraft tab aircraft's callsign to the N-number and its type to the registered type, as one undo step ("Set N-number"). The filed type's count, heavy indicator and equipment suffix stay. A row whose N-number another aircraft of the scenario already uses is greyed out and cannot be used. The button is off while no aircraft is selected.

Credit: aircraft registry data is from the FAA, and ZIP code centroids are from GeoNames, licensed CC BY 4.0. The window's footer shows "Aircraft registry data: FAA. ZIP code centroids: GeoNames (CC BY 4.0)."

### Routes and Timing

**Tools > Export RPO sheet...** writes an Excel workbook (.xlsx) for the RPOs who fly a session: one sheet per scenario, listing its aircraft with their times, routes and notes. It is enabled whenever an ARTCC is shown, with or without a copy open. Only one window is open at a time, a second click brings it forward, and it stays open while you open other copies. It closes when you switch to another ARTCC (the next click opens one for the new ARTCC) and when the editor closes.

The window, "Export RPO sheet — {ARTCC}", lists the shown ARTCC's working copies, each with a tick box, its name and its id; every copy starts ticked. Each copy is read merged with the scenario sidecar kept beside it, so the sheet carries the sidecar's taxi times and RPO notes; a sidecar that cannot be read leaves the copy read as it is, never skipped. A copy whose file is not a readable scenario is listed greyed out with "(unreadable)" and is never written.

**Select all** ticks every readable copy and **Select none** clears them; the line beside them counts how many are ticked. When the ARTCC has no working copies the list says "No working copies". **Export...** is enabled while at least one copy is ticked.

**Export...** asks where to save the workbook, offering "{ARTCC}-RPO-sheet.xlsx". When the copy open in the editor is ticked and has unsaved changes, it first asks whether to save them, as before a JSON export: **Save** saves and goes on, **Discard changes** writes the copy as last saved, and **Cancel** writes nothing. The line at the bottom then says "Wrote {n} scenarios to {file}" ("1 scenario" for one), naming any copies it could not read, or why nothing was written.

The workbook reads the working copies as saved on this computer, so it needs no server connection, and it leaves them untouched. Writing it is not an export of the scenarios, so the Unexported badge stays as it was.

The first sheet, **Summary**, has one row per scenario with the columns Scenario, Airport, Min Rating, Auto Delete, Primary Approach, Student Position, ARR (the arrival count) and DEP (the departure count).

Each scenario then has its own sheet, named after the scenario. A sheet name is cut to 31 characters with the characters Excel forbids replaced by "_", and a name already used gets " (2)", " (3)" and so on. On each sheet:

- **A1** holds the scenario's name and **F1** its primary approach, when it has one.
- Arrivals run down the left, columns A-F, under the label **ARR**; departures run down the right, columns H-M, under **DEP**; column G is a narrow gap. Rows 1-4 stay in view as you scroll.
- Both sides have the columns Time, Callsign, Type, Parking, Route and Notes.
- **Time** is the aircraft's time in the scenario as six digits, HHMMSS: 000130 is one minute thirty seconds after the start.
- **Callsign** is bold, red for an IFR flight plan and blue for VFR.
- **Parking** is the parking spot, or the runway for an aircraft starting on the runway or on final, the fix for one starting at a fix, and the latitude and longitude for one starting at coordinates.
- **Route** is "* {route} {approach}" for an arrival and "{route} *" for a departure.
- **Notes** is the aircraft's RPO note.

An aircraft starting at parking or on the runway is a departure; every other aircraft is an arrival. Arrivals are listed by spawn time. Departures are listed by taxi time when it is over 0, else by spawn time, and the time shown follows the same rule.

### Search and Replace

**Tools > Search and replace...** finds aircraft across every working copy and server version of the shown ARTCC and rewrites values in them, such as a changed fix name in every route. The menu item is always enabled; with no ARTCC shown a click opens nothing. One window is open at a time, a second click brings it forward, and it stays open while you open other copies. It closes when you switch to another ARTCC and when the editor closes.

The window, "Search and replace — {ARTCC}", has three blocks:

- **Filter.** Each row is a field (an aircraft field such as Callsign, Route or Preset commands, or Scenario name), a comparison (Contains, Equals, Starts with, Ends with, Does not contain, Does not equal, Is empty, Is not empty; none is case-sensitive), a value and a **Regex** tick that reads the value as a regular expression. **+ Add condition** adds a row and **Remove** deletes one. **Match All** selects aircraft meeting every row, **Match Any** those meeting at least one.

  A regex that is invalid or takes over a second stops the run with a message naming the row.
- **Replace.** Each **Find** → **Replace with** pair replaces its text inside the value of every ticked field, and **+ Add pair** adds another. Pairs apply in order, each on what the pair before left, so A to B followed by B to C turns A into C. **Fields** ticks the fields the replacement writes; Route and Navigation path start ticked. **In** names what is searched: all working copies and server versions of the ARTCC.
- **Preview.** **Preview** lists every change it would make, headed "Preview: nothing is written until you apply" with a count of hits and scenarios. A row shows the scenario, callsign, field, old and new value, and its route check. A row of the copy open in the editor is marked "open in the editor: changed there, not saved", and a row of a server scenario "server version → new working copy". A server scenario that already has a working copy is searched through that copy.

  A scenario that cannot be read is left out, and the status line says how many.

The route check runs each changed route against the current navdata and shows only what the change adds: "No new findings", or "New error", "New warning" and "New note" lines. A row that adds an error starts unticked and can be ticked only after its **apply anyway** box is; a new warning or note is shown without holding the row back. A change that could not be made shows "Not changed" with the reason and cannot be ticked.

When navdata is not loaded the check does not run, a route change cannot be ticked, and the window says why.

**Apply ticked (n)** writes the ticked rows. Before a copy is changed, YAAT keeps its old text as a backup, as under Backups above. A server scenario's rows are written to a new working copy of it. The copy open in the editor is not written: its rows become one unsaved undo step named "Search and replace", and its file changes at Save; if the open copy changed since the preview, its rows are refused and you preview again.

The status line reads "Last apply {time}: {n} changes saved, {n} skipped by the route check, {n} made in the open scenario and not saved yet", with one line per scenario below it. **Revert last apply** puts back the copies that apply wrote and deletes the working copies it made from server scenarios; the open copy's line says "open in the editor: use Undo there". The revert lasts while the window is open.

### Procedure Fixup

**Tools > Procedure fixup...** lists the SIDs and STARs that a scenario names in an out-of-date version, such as `CNDEL5` when the current navdata publishes `CNDEL6`, and rewrites the ones you choose. It is the last item of the Tools menu, always enabled; with no ARTCC shown a click opens nothing. One window is open at a time, a second click brings it forward, and it closes when you switch to another ARTCC and when the editor closes.

A name is out of date when its exact name is not published but the same base name is. SIDs are judged against the aircraft's departure airport and STARs against its destination. Routes, nav paths, presets and Initialization triggers are all read. A procedure that is retired with no current version, or that is not published at the airport, is only listed, never rewritten. Altitudes are never changed.

The window, "Procedure fixup — {ARTCC}", has these parts:

- **Scope.** "This scenario" appears only while a copy of that ARTCC is open in the editor, and is then the default; "All working copies in {ARTCC}" covers every working copy of the ARTCC. Server scenarios are never read. **Refresh** analyses again.
- **The list.** Grouped by scenario, then by aircraft, with the scenario's counts as "{n} Rename · {n} Suggested · {n} By hand · {n} Left as is" (only the actions it has). The copy open in the editor is marked "open in the editor: changed there, not saved". A row shows its action, the old name, an arrow and the new one, the reason and, where there are several, "Choose from:" with them. Only Rename and Suggested rows have a checkbox: Rename rows start ticked and Suggested rows unticked.

  By hand and Left as is rows are read-only.
- **Fix selected (n).** Writes the ticked rows; the hint beside it reads "Nothing changes until Fix selected". A closed copy is written to its file. The open copy is not written: its fixes become one unsaved undo step named "Procedure fixup", and its file changes at Save. One result line per copy then reads "written", "unchanged" with the reason, "failed" with the reason, or "fixed in the editor, unsaved", and the list is analysed again.

### Exporting JSON

YAAT never sends anything to vNAS: export the JSON, then upload it on the vNAS site yourself, as the [vNAS training documentation](https://docs.virtualnas.net/data-admin/training/) describes.

- **Export JSON...** writes the selected working copy with every field kept. A copy with a scenario sidecar is written as `{name}.zip` (the picker is "Scenario zip") holding `{id}.json` and `{id}.sidecar.json`, to share the copy with its YAAT-only settings; Import reads it back. A copy with no sidecar is one `.json` file.
- **Export ATCTrainer-compatible JSON...** leaves out the fields YAAT does not model and the YAAT-only parts, and is always one `.json` file.
- **Export all unexported...** writes every copy with unexported changes, as full JSON, into a folder you pick; a copy with a scenario sidecar is a `.zip` there.

If the copy is open with unsaved edits, the editor asks first: **Save** saves and exports, **Discard changes** drops the edits and exports the last saved file, **Cancel** stops. If an import reloads the copy while this question is open, **Save** and **Discard changes** are judged again over what is open then, and **Cancel** still stops; the same holds for the question before Merge server changes and Test in Room. A copy with validation errors is not exported.

YAAT-only parts (YAAT's own generators, live-session settings, taxi time, RPO notes, and the sidecar's active runways and lowest position worked) are named in a warning: a full export lists what it writes under "Kept in the file, though only YAAT reads them:", and an ATCTrainer-compatible export lists what it drops under "Left out, because only YAAT reads them:". A warning names the sidecar's Lowest position worked as "lowest position worked {level}".

The checks and that warning read the copy merged with the sidecar kept beside it, while the file is written from the copy alone: a full export's warning lists what only the sidecar holds under "Not in the exported file, because only the scenario sidecar holds them:", and an ATCTrainer-compatible export lists those parts as left out. A target folder inside the vNAS cache is refused.

Exporting clears the **Unexported** badge, judged by exactly the copy and sidecar text the export wrote and zipped (one read of both): a save that lands after the export read them leaves the copy flagged **Unexported**.

**Closing or switching ARTCC.** Closing the Scenario Editor or switching ARTCC asks first when copies have changes you have not exported. A copy counts as unexported when it was never exported or differs from its last export, so a new scenario asks on every close until you export it.

- "Unexported changes" lists the scenarios ("These scenarios have changes you have not exported:") with **Export all**, **Close without exporting** (**Switch without exporting** on an ARTCC switch) and **Cancel**.
- When the open copy also has unsaved edits, one combined question, "Unsaved and unexported changes" ("{name} has unsaved changes."), offers **Save and export all**, **Save and close without exporting**, **Discard and close** and **Cancel** (on a switch **Save and switch without exporting** and **Discard and switch**).
- **Export all** asks for a folder and writes every listed copy there; the files are named "{ARTCC}-{name}-{id}.json" when the copies span ARTCCs. If a copy cannot be written the editor stays open and says "Could not export {name}: {reason}".
- **Cancel** changes nothing.
- **Discard and switch** takes effect only when the switch happens, and only while it still covers the open copy; if you edited it, or another copy replaced it, since you answered, the question is asked again. If a newer ARTCC list shows the ARTCC again before the switch, you stay on it with your edits kept. When an import reloaded the open copy while a question was waiting, the question's choice is applied to what is open now: Save and Discard judge it again (asking again if it has unsaved edits), while Cancel always stays.

### Airport Editor

**Tools > Airport editor…** opens an airport map in its own window; the toolbar's **File** menu holds **Open from vNAS…** (by airport id), **Open file…**, **Open folder…** (a folder holding one `.geojson` map), **Export GeoJSON…** (Ctrl+S) and **Write sidecar**. The airport's imagery draws under the map (toggle it with **Imagery**); pan with the middle mouse button, with **Space** held and a left drag, or with the scroll wheel (a two-finger scroll on a trackpad), zoom with **Ctrl** and the scroll wheel, and click a feature to inspect it. Drawing, placing, dragging, property edits and the right-click menu edits below are there, and **File > Export GeoJSON…** saves the map as a file.

**Drawing and placing.** With no map open the window shows the centred hint "Open a map from the File menu to start editing." and the mode buttons below and their keys are off until a map opens (**Imagery** and **Graph** are unchanged). After **Delete** the toolbar has a separator and eight toggles: **Select** (the mode each map opens in), **Taxiway**, **Runway**, **Parking**, **Spot**, **Helipad**, **Probe** and **Fillet** (both below). Pick one with the button or its key (Esc, T, R, P, S, H, F; the tooltips name them; Probe has no key); the toolbar buttons never take keyboard focus, so the keys work right after a click, and the bottom-left HUD names the mode. For a taxiway, click each vertex, then double-click the last one or press Enter to finish; for a runway, click its two ends; for parking, a spot or a helipad, click once. Clicks snap to nearby map points within the snap distance (see **Editing properties** and Settings > Ground) and to the drawing's own vertices (magenta crosshair), and the drawing in progress shows as white vertices with a dashed line to the cursor. **Esc** cancels a drag or a drawing, otherwise returns to Select, otherwise clears the selection. Each new feature is named for you (TWY1, RWY1, PARK1, SPOT1, HELI1, using the lowest number not yet taken), selected, and added as one undo step ("Undo Draw taxiway", "Undo Place parking"); the mode stays, so you can keep drawing.

**Deleting and undoing.** With a feature selected, **Delete** (or the Del key) removes it; with a vertex of a line selected, it removes that vertex and leaves the line selected. A line keeps at least two positions, so **Delete** is greyed out for a vertex on a line that has only two. **Undo** and **Redo** step back and forward through your edits (corner fillet edits included, in one order), and their tooltips name the edit ("Undo Delete feature"). The keys are Ctrl+Z to undo and Ctrl+Y to redo (on macOS Cmd+Z and Cmd+Shift+Z), and they work while a row of the Properties panel has focus. The selection stays on its feature through an edit, undo or redo when that feature still exists (a vertex only while its line still has the same number of positions), and clears otherwise. Opening another map starts with an empty undo history.

**Moving.** Press and drag a vertex of the selected line, or a parking, spot or helipad point, to move it with a live preview. It snaps to a nearby target within the snap distance (10 ft unless you changed it in Settings > Ground), marked by a magenta crosshair and ring, and releasing adds one undo step ("Undo Move vertex" or "Undo Move feature"). A press that barely moves still just selects, and a left drag on empty space neither pans nor selects. Esc during a drag cancels it and keeps the selection; so do Del, undo, redo and opening a map, and any change to the map closes an open right-click menu.

**Editing properties.** The Properties panel shows a value box for each property you can edit, on the keys the feature has (a runway also lists each key it lacks, in the same name order, with the value `null`): `name` (any feature); `heading` (parking and helipad: a whole number of degrees, 0 to 360); `threshold` (runway: two distances in feet written `N - M`); `turnoff` (runway: `left` or `right`); `noTurnoff` (runway: JSON, two lists of taxiway names such as `[["A"], ["B"]]`); `holdShortDistance`, `patternSize` and `patternAltitude` (runway); and `circular` (taxiway: `true` or `false`). **Enter** or leaving the box applies the value as one undo step ("Undo Edit heading"), **Esc** puts the old value back, and a value that is refused shows its reason under the box and changes nothing. Typing a value into a `null` row adds the key, and an empty box or the text `null` on an optional runway property (`threshold`, `turnoff`, `noTurnoff`, `patternAltitude`, `patternSize`, `holdShortDistance`) removes it; each is one undo step, and the runway `name` still refuses an empty value. Other properties stay read-only.

**Taxi probe.** **Probe** shows how YAAT would taxi a large jet between two points of the map. Left-click the layout node nearest the first point (within 12 px), then another for the second; the route the shipped ARTCC config gives is drawn in lime with white rings at its ends. When no route exists the end ring is red and a dotted red line joins the two points. The **Taxi probe** section of the Properties panel shows **From**, **To**, **Taxiways**, **Hold short**, **Length**, **Aircraft** ("Large jet") and **Config** ("As shipped with YAAT; your unwritten sidecar edits are not used"), with the hint "Click a node to start, another to end. Esc clears."; a red line says so when no route exists. A third click starts over from that node. **Esc** clears the picks and a second **Esc** leaves the mode; **Space** and a left drag, or the middle button, still pan. The probe works with **Graph** off.

**Fillet corners.** **Fillet** (key **F**) shows what the taxiway fillet pass did at each corner of the map and lets you override it corner by corner. Each corner is drawn on the map: a built fillet as a lilac arc; a corner with a sidecar override as a mint arc with a letter badge (R radius, F force, P pin, S suppress); a corner too tight to round as an amber chord; a skipped corner as a hollow dot, amber while a Force override might build it and grey when not (a corner whose arms turn under 1° is never amber, and a selected corner's dot turns grey once the check of its Force refuses); an override that could not apply as an amber outlined badge; an override that matches no corner as a dashed red ring with a slash at its saved position; and an override that matches several corners as an amber dashed ring with a slash. A **Fillet** legend names them, ending with **Override matching several corners**. Click a corner to select it: its tangent handles and the range each can be pinned over are drawn, and the Properties panel shows a **Fillet corner A / B** section with **Taxiways**, **Outcome**, **Reason** (for a corner with no arc), **Radius** (asked and achieved), **Override** and any warnings, then the controls that edit the corner: **Remove fillet** keeps it sharp; **Radius (ft)** asks for a radius (Enter or leaving the box applies it to the corner it was typed for, blank clears it, and a value that is not a positive number goes back with "Enter a radius in feet."); **Force** rounds a corner YAAT skipped (selecting a corner checks in the background whether Force can build it: the toggle is disabled with "Checking whether Force can build this corner…" while the check runs, then enabled, or disabled with "Force can't build this corner: {reason}" (or "Force can't build this corner: the check failed (see the log).") where it cannot); **Pin A** and **Pin B** show each tangent point's distance from the corner ("{n} ft" or "Not pinned"); **Reset pins** clears both pins and **Reset corner** undoes every change to the corner. Each edit re-runs the fillet pass, so the map shows the result at once. To pin the tangent points, drag a white handle along its taxiway (it follows the taxiway's bends, and the dotted range guide bends with it): the dragged handle turns amber and reads "Pin on {taxiway} {d} ft  ({min}–{max} ft)", an unpinned other arm follows as a hollow ring reading "{taxiway} mirrors: {d} ft", and the old arc is dimmed until you release, which pins both points as one step. The handle stops at the end of its range, and **Esc** during a drag cancels it. Handles show only when both arms have a pin range. These edits are undone with **Undo** like map edits ("Undo Remove fillet", "Undo Pin tangent points", "Undo Reset corner"), in the same order. They never mark the map unexported; they count as sidecar changes not yet written, and undoing past **Write sidecar** makes the edit unwritten again. When overrides match no single corner, an **Overrides that match no single corner (n)** list follows (a row for an override that matches several corners reads "Matches several corners."), and **Show on map** centers the map on one. **Esc** clears the selected corner and a second **Esc** returns to Select.

**Right-click menu.** On empty space the menu adds, after a separator, **Add parking here**, **Add spot here** and **Add helipad here** (one undo step each). On a feature the menu adds, after a separator and where each applies: **Insert vertex here** (on a line segment), **Delete vertex** (greyed out at two vertices), **Split taxiway here** (taxiways only, greyed out at an end vertex) and **Delete feature**. Right-clicking an unselected line within 8 px of a vertex gives that vertex's items. Insert and Split are greyed out on a segment's end point. A split is one undo step ("Undo Split taxiway") and leaves the first half selected; the other tooltips are "Undo Insert vertex", "Undo Delete vertex" and "Undo Delete feature".

**Exporting.** **Export GeoJSON…** in the toolbar (or Ctrl+S) writes the map as one combined `.geojson` file, the form vNAS data-admin takes. It always opens a save picker: prefilled with the file you opened (or last exported to), or, for a map from the vNAS cache, with `{airport}.geojson` in the folder you last exported to.

The editor never writes into the vNAS cache: a map opened from a file in it is prefilled like a cache map, and picking a file there shows "The vNAS cache is read only: pick another file." and opens the picker again. The status line then reads "Exported {n} features to {path}."

**Comments are not kept.** A map's text can hold comment lines (some hand-edited maps carry section comments such as `///Parking///`). The editor reads past them, and opening such a map says so in the status line ("7 comment lines were skipped; an export will not keep them.").

Before an export overwrites a file whose text holds comment lines, the editor asks: "{file name} has {n} comment lines (such as ///Parking///) that the export will not keep." **Overwrite** writes over it, **Save elsewhere…** opens the picker again so you can pick another file, and **Cancel** exports nothing; the commented file is untouched unless you choose Overwrite.

**Movement area marks.** With a taxiway selected, the Properties panel has a **Movement area** section with three choices: **Inferred** (no mark: YAAT decides from the taxiway's name and the map), **Movement area** and **Non-movement**. The inferred verdict and the rule behind it show beside the choices, and a note says a mark covers the whole taxiway: where the movement area ends partway along it, choose the verdict for the part where aircraft call ground, and mark only an exception you have checked against the real airport. A notes box beside the choices is for your own reference and is not written to the sidecar. Any named taxiway in the map can be marked either way; runways, `RAMP`, stands, helipads, spots and names the map does not have are refused with the reason. A mark equal to the inferred verdict shows a warning, but still writes. Each mark is one undo step ("Mark {taxiway} Movement", "Mark {taxiway} Non-movement" or "Mark {taxiway} Inferred") and an edit of the notes box is one ("Mark note on {taxiway}"; the keystrokes typed into one taxiway's notes share a step); undoing past **Write sidecar** brings the mark back as an unwritten change. A mark that changes the verdict YAAT would use shows a notice: entering a movement area needs ATC approval, tug moves and push targets change, and the airport's push targets must be precomputed again. When another sidecar of the airport also lists the taxiway, a line names it.

The map tints a marked taxiway rose (Movement area) or violet (Non-movement), with a small legend. Marks stay in the editor until you write them.

**Gate areas.** With a named stand selected, the Properties panel has a **Gate area** section for the airport's `parkingAreas` entries (the areas a flight-plan remark such as `PARKING SIGNATURE` names).

The **Area** drop-down lists the areas that cover the stand and keeps your pick while you select other things; **New area** starts one holding the stand, and the **Name** box renames it (Enter or leaving the box applies it, Esc restores it; an empty name, or one another area already has, is refused under the box).

**Airlines** lists the area's three-letter ICAO operator codes as chips, each removable with the ×; type a code and press Enter to add one, with suggestions that show the airline's name and list the airlines YAAT's data has serving the airport first.

A two-letter (IATA) code or a malformed one is refused, an unknown code is warned about and still added, and the first airline added to an untagged area says that tagged areas are kept for the listed airlines, so other airlines and general-aviation callsigns are not assigned there. A regional carrier flies under its own code (SKW, RPA), so a mainline gate also needs those. An area with no airline shows "Any airline (untagged)".

**Largest Airplane Design Group (by wingspan)** picks the area's `maxAdg`, `I` to `VI`, or **Not set: YAAT estimates it from the stand spacing** to write none; beside it the section shows the estimate from the layout's stand spacing and its tightest stand, warns when the pick is larger than the spacing suggests for some stands or larger than the airport's own design group (from its widest runway), and notes that only an ADG VI area takes a wingspan of 262 ft or more.

**Stands** lists the area's stands as chips (a name the layout does not hold says "not on this map"); **Add {stand} to area** and **Remove {stand} from area** change the selected stand's membership, and the × on a chip takes that stand out. Removing the last stand deletes the area ("Area '{name}' removed: it had no stands left.").

Warnings name a stand another area already covers (the sim matches areas in order and the first wins) and an area that matches no stand. A stand that is not a parking stand (`nonGateParking`) or is flagged as a helipad is refused, and so is a stand edit of an area whose stands follow a `{n}` pattern: edit those in the sidecar file.

The map tints each stand an area covers in that area's colour (the areas take turns in a two-colour palette, orange `#f0a050` and violet `#c8a0f0`) with a legend of the areas, the written file's first and then the airport's other sidecars' (each "in {file}", the path shortened when long), capped with an "and {n} more" row. The tint follows every map edit, and the Gate area drop-down keeps its pick. **Ctrl+click** a named stand adds it to the shown area, or removes it when the area already covers it; a refusal reads on the status line. A Ctrl+click on an unnamed point, a taxiway, or with no area shown selects as a plain click. Gate areas stay in the editor, as marks do, until you write them. When the sidecar is read again and a name you had changed to now matches an area of the reloaded file, the area takes the next "Area {n}" and the status line reads "Area '{old}' was renamed to '{new}': {file} already has an area with that name."

**Helipads.** With a named parking selected, the **Helipad (YAAT sidecar)** checkbox lists it under the airport sidecar's `helipads`: YAAT builds it as a helipad while the map keeps the ATCTrainer parking type. The map file does not change and **Undo** does not cover the box; the flag stays in the editor until **Write sidecar**. A flagged stand is never arrival parking, so it cannot be tagged into a gate area.

**Graph and issues.** The **Graph** toggle in the toolbar (off each time the window opens, and kept until it closes) draws over the map the ground graph YAAT builds from it: cyan edges (dashed for ramp edges), lilac fillet arcs, node dots, red-ringed orphan nodes, orange-ringed stands no taxiway reaches, and amber warning or red error triangles where an issue has a place, with a Graph legend. While it is on, an **Issues ({n})** panel beside the map lists one row per issue with "Error" or "Warning" and its message (in plain words, naming the taxiway or the stand, such as "Spot SPOT1 is not connected to any taxiway." or "This point is not connected to any taxiway."); click a row to center the map on it, keeping the zoom. The status bar always shows the issue count ("No issues", "1 issue", "{n} issues", amber when there are any), a "Validating…" chip while the graph rebuilds and a red "Map can't be read" chip when the map cannot be parsed (then no graph or legend is drawn). The graph rebuilds 300 ms after your last edit, and at once when a map opens.

**Writing the sidecar.** **File > Write sidecar**, beside **Export GeoJSON…**, writes the marks, the gate areas, the corner fillet overrides and the helipad flags into `{ARTCC}/Airports/{airport}.json` in the YAAT source checkout chosen under **Settings > Ground > Sidecar checkout folder**: the airport's last-loading sidecar when it has one, else a new file holding only `airportId` and what you edited.

Only the `movementAreaTaxiways`, `nonMovementTaxilanes`, `parkingAreas`, `cornerFillets` and `helipads` keys change; every other key, its text, its order and the file's line ends stay as they were.

Within `parkingAreas` only an entry you edited is rewritten (a new area is appended at the end, and a new area named as one the file already has is refused with 'An area named "{name}" already exists in {file}.' rather than written over it), and every other entry keeps its text.

`cornerFillets` is spliced the same way: an override you left alone keeps its text, a changed one is rewritten in place (its `note` kept), one you removed or left with no edit is deleted and a new one is appended; the corner fillet baseline is the checkout's sidecar when one is set, else the loaded sidecars. A name marked one way is removed from the other list, and **Inferred** removes it from both.

Without a checkout the status line (and the menu item's tooltip) reads "Write sidecar needs a YAAT source checkout.

Choose one under Settings › Ground › Sidecar checkout folder."; a map whose airport or ARTCC YAAT cannot tell is refused with what is missing; a sidecar whose `cornerFillets` is not a list, or whose override entry spells a key in another case (such as `RadiusFt`), is left untouched and named; an override that pins only one tangent is refused ("The corner of {A} and {B} pins one tangent only; a sidecar entry pins both or neither.").

Write sidecar waits for a check of the map still running. Fillet overrides the latest check rejected are left out, the file keeps what it had for that corner, and the line adds " Left out 1 rejected fillet override: {list}." (or "{n} rejected fillet overrides"); when the last check of the map failed, everything but the fillet overrides is written and the line adds " Fillet overrides were not written: YAAT could not check the map. Fix its errors, then write again." On success the line reads "Wrote {file}.

Run the precompute check before committing: dotnet run -c Release --project tools/Yaat.PrecomputeCache -- --check" Open a pull request with the changed file.

**Unsaved edits.** Closing the window while the map has edits you have not exported asks "Export your changes to {name} before closing?"; opening another map asks "Export your changes to {name} before opening {target}?", where {target} is the airport id you typed, the file name or the folder name. **Export…** exports first (and goes on only once the export is written), **Discard** drops the edits, and **Cancel** keeps the map open with them.

With no edits since the map was opened or last exported, nothing is asked. Quitting YAAT closes the editor without asking.

Marks, gate areas, corner fillet overrides and helipad flags not yet written with **Write sidecar** are asked about the same way ("Sidecar changes not written: the movement-area marks and corner fillet overrides for {airport} are kept only in this editor", naming only the kinds that are unwritten).

**Write and close** (**Write and open** before another map opens) writes them first and goes on only once they are written (a write that left fillet edits out keeps the window open, its status line saying what was left out), **Discard** drops those edits and **Cancel** keeps the map open with them.

---

## Solo Training

Solo Training lets one controller run a session without separate RPOs. YAAT simulates the pilots with text readbacks, optional spoken audio, pilot-initiated requests, and training safeguards, while you still issue the controller instructions.

The full student-facing tutorial is now [Solo Training Guide](SOLO_TRAINING.md). Start there if you are new to YAAT, new to RPO-style command tools, or learning how `RSP`, `SAY`, Session Report scoring, pilot requests, and solo-mode command differences work together.

Use these USER_GUIDE sections as the UI reference while following the tutorial:

- [Settings](#settings) - enable Solo training mode and optional pilot voice.
- [Loading a Scenario](#loading-a-scenario) - load ARTCC scenarios or local ATCTrainer-format files.
- [Choosing the positions you work](#choosing-the-positions-you-work) - which positions below your own you work, and what the simulated tower and delivery do for the rest.
- [Aircraft Generators Editor](#aircraft-generators-editor) - inspect and edit generated traffic workload.
- [Command Bar](#command-bar) - type commands and read terminal feedback.
- [Commands](#commands) - quick command introduction and links to the full command reference.

For syntax, mode-specific restrictions, and examples, see [Command Reference: Solo Training Command Differences](COMMANDS.md#solo-training-command-differences).

**Say again.** `AGAIN` makes a pilot repeat its whole last transmission and `AGAIN CS` only its call sign; the repeat comes after any line the pilot still has waiting. Type `AGAIN` with no aircraft selected, or `AGAIN CS` at any time, to ask whoever called without naming them ("Aircraft calling, say again"): the pilot whose call still awaits your response answers, else the one who transmitted last (the lower call sign on a tie), skipping pilots who have left your frequency. The terminal names the pilot (`Say again → N123AB`), reads `Say again already requested (N123AB)` when a repeat is already on its way and `Say again: no pilot has called` when nobody has. A say again leaves the pilot's call unanswered, and your transmission counts as airtime on the frequency. By voice, say "say again" or "please say again" for `AGAIN` and "say again your call sign" for `AGAIN CS`; a call sign you speak keeps the request on that aircraft. "Aircraft calling, say again" or "station calling, say again" (a facility may follow "calling", as in "aircraft calling Oakland Approach, say again", and "your call sign" may end it) asks whoever called even with another aircraft selected. "Say again all after (or before) ..." repeats the whole transmission, and what follows it is never taken as a command. Your own "I say again" before a repeated instruction is ignored, and "repeat" or a bare "again" does nothing. Outside Solo Training it is refused. To a pilot tuned to another position, `AGAIN` answers `N123AB is not on your frequency (on OAK_TWR)`.

**Blocked calls and stand by.** Two pilots waiting for the frequency can key up together and block each other. As the student you see one `(blocked)` line per blocked call, under that aircraft's call sign, and hear no voice for it; the instructor and RPO see the words followed by `(garbled)`. With no CRC session at the student position, everyone sees `(blocked)`.

A request or first check-in you have not heard stays off the scope and the RPO queue until the pilot gets through, or until the pilot's second try is dropped. A newly loaded scenario has blocked calls on; a restart, rewind or loaded recording keeps the session's setting.

When calls are blocked, say `AGAIN` to one of the blocked pilots to have that pilot call again, or type `BLOCKED` (or "BLOCKED, SAY AGAIN", or `AGAIN` with no aircraft selected) to have them all call again a few seconds later. Type `STBY` with no aircraft selected ("Aircraft calling, stand by") to have them all wait 20 to 30 seconds instead. Either way, other pilots hold until the blocked calls are through.

With nothing blocked, `STBY` with no aircraft selected tells the pilot who called to wait 20 to 30 seconds; it does not establish two-way communications. By voice, say "blocked, say again", or "aircraft calling, stand by" (a facility may follow "calling").

**Pilots tuned to another position.** Each solo pilot is tuned to one position. A pilot's own report of a runway it is not clear of (a crossing that stops or holds on a runway, a `CLRWY` hold, a follower's holding-short, lost-traffic or no-route call) and a tower pilot's going-around, LAHSO holding-short, S-turn, approaching-minimums, short-final, rejected-takeoff, unable-to-hold-short and unable-to-exit reports, and the pattern, approach and visual reports (`REPORT` n-mile final and at-fix, turning-leg and midfield-downwind, pattern crosses runway, lost sight of traffic, unable visual, S-turns for spacing, the follow and extending-downwind refusals, the intercept refusal), go to whoever the pilot is tuned to: each is spoken when the pilot is on your frequency or tuned to a position the simulation staffs, and when tuned to any other position it shows only as a terminal warning that you, the instructor, see. An aircraft spawned airborne starts on its track owner's frequency and one spawned on the ground on yours. A pilot you send away with `CT`, `MON` or `FCA` stays away until you accept a handoff of it from another position (STARS accept or `**` convert, ERAM `QT` convert), it makes its initial call to you, or a scripted or AI controller's contact names your position. A `CT` naming your own position keeps the pilot on your frequency, where it takes turns with your other pilots. Each position has its own frequency, so pilot calls on another position's do not wait behind yours, nor yours behind theirs.

In Solo Training with a reaction delay on, `CT`, `MON` or `FCA` sent together with another instruction (`FH 270, CT`) takes the pilot off your frequency at once. Until the delay ends it makes no call-up or check-in and does not hear your commands. If the contact is refused when the delay ends, the pilot is back on your frequency.

**What you hear.** In a solo session the pilot voice speaks only lines on your frequency and a line on another position's plays no SAY sound, while the terminal shows every line; a `CT`, `MON` or `FCA` read-back counts as on the frequency the pilot is leaving. A radio instruction you give a pilot tuned elsewhere is not heard: no readback, no action, and the terminal warns `N123AB is not on your frequency (on OAK_TWR)` after the command's echo, paused or live (it ends at "frequency" when the pilot is tuned elsewhere than any position). Refused: every radio instruction, including `CT`/`MON`/`FCA`, `ROGER`/`STBY`, the `SAY*` queries, squawk and ident, `CLBRV`, `RMOB`, `RFIS`, `RTIS`, `SAFAL`, `CWT` and `CIFR`. Not refused: the verbatim `SAY`, `RFISF`/`RTISF`, `APT`, scope, track and strip entries, and sim controls. You are the student when your YAAT connection is signed in with the VATSIM CID of a CRC session at the student position (primary or secondary); with no such CRC session nothing is refused.

**Monitor.** `MON` (or `MONITOR`) hands a pilot on the ground to another position with no check-in ("monitor tower"). It takes the same targets as `CT` and is refused airborne with `Unable, MON is for ground hand-offs; use CT`. The pilot reads back "Monitor tower, {callsign}", repeating a frequency only when you gave one, and the terminal shows `[Monitor]` with the position and its frequency.

While it monitors, the pilot makes no initial call-up, ready-for-departure call, lined-up call or taxi-in request, and repeats no unanswered request. Left unaddressed for 3 minutes, a pilot at the hold line says it is ready for departure, and an arrival sent to ground asks for taxi, once each time it is monitoring. There is no such call for the initial call-up or once lined up.

Monitoring ends at the next `CT`, `FCA` or `MON`, at any instruction from the monitored position (or the position that answers for it), or when the aircraft leaves the ground (a helicopter's air taxi does not count). `WARPG` and other sim controls do not end it. A call held back is then made, after any pending reaction delay.

A call to you on a different position is still spoken: a pilot monitoring an AI ground at the stand, with no clearance yet, asks you as delivery for it. When you sent the pilot to your own position, or to one you answer for, it stays quiet. A position the simulation staffs still receives the request, without a spoken call.

---

## Commands

YAAT has a comprehensive command system for controlling aircraft. Commands are typed in the command bar and sent with **Enter**. **Help → Command cheatsheet** opens [`docs/command-cheatsheet.html`](docs/command-cheatsheet.html) in your default browser — a filterable, searchable reference covering every verb.

**Quick examples:**

| Command | What it does |
|---------|-------------|
| `FH 270` | Fly heading 270 |
| `CM 100` | Climb and maintain 10,000 ft |
| `SPD 250` | Maintain 250 knots. Within 4 NM of a Class C or towered Class D airport, at or below 2,500 ft above it, aircraft keep to 200 knots unless you assign more |
| `SMAX` | Maintain maximum forward speed: the fastest the type can fly, following the altitude (a margin under Vmo low, under Mmo high; for a piston airplane, a margin under its maximum structural cruising speed at any altitude; for a type whose Vmo varies with altitude, such as the Dash 8, the Vmo at the present altitude, slowing ahead of a lower band when climbing or descending into it). Unlike `SPD`, it is not held to 250 knots below 10,000 ft |
| `CM 050, FH 090` | Climb to 5,000 **and** turn to 090 simultaneously |
| `CM 100; LV 050 FH 270` | Climb to 10,000; at 5,000 ft, turn heading 270 |
| `EXP 014` | Descend to 1,400 ft and expedite — the altitude is a clearance, so this both re-clears the aircraft and raises its vertical rate (descents roughly double, climbs gain ~15%, within per-category limits). A bare `EXP` expedites the climb or descent already in progress instead. Unexpedited descents are held to a flight-path angle: 4° for jets and piston airplanes and 5° for turboprops, steepening to 6° (7° for turboprops) only to catch up to a crossing restriction, and never below 500 fpm; helicopters, expedited descents and the glidepath, flare and pattern descents are not limited |
| `EXP; LV 050 NORM` | Expedite the current climb/descent, then resume the normal rate on reaching 5,000 ft |
| `TAXI S T U` | Taxi via taxiways S, T, U |
| `TAXI 28R G D` | Taxi **along** runway 28R, then off onto taxiways G, D (a runway named mid-path is taxied along its centerline) |
| `TAXI 28R` | Runway only, no route: only for an aircraft already at runway 28R's hold-short — it holds short there (or, with its nose already past the line but clear of the runway, holds in place). Elsewhere it is refused; give the route (`TAXI B B1 28R`) or use `TAXIAUTO 28R` |
| `TAXI 28R L` / `TAXI L` | For an aircraft at rest on a runway (holding in position, lined up, or held after a `LAHSO` stop) the taxi starts where it stands and runs along the runway to the turn-off. If the turn-off is behind it, that is a back-taxi: `TAXI 28R L` approves it ("back-taxi on runway 28R, taxi via L, hold short of runway 10R"); a bare `TAXI L` is answered "confirm back-taxi on runway two eight right to Lima?" and the aircraft keeps holding. A type that cannot turn about within the runway's width says "Unable, no room to turn around" |
| `TAXI E` (held after `LAHSO`) | A route that enters the `LAHSO` crossing runway is stored: the pilot reads it back with its hold short ("taxi via E, hold short of runway 1L") and keeps holding until `CROSS 1L`, which starts the route from where the aircraft stands (`CROSS 1L EXP` expedited). A route that never enters that runway runs at once and ends the hold |
| `CLAND` | Cleared to land |
| `CLAND 28R` | Cleared to land on runway 28R (a following aircraft is cleared even before it has its own runway) |
| `CLAND 33` (during a low approach) | Low approach, then land a diverging runway. During a low approach (`LA`), clearing a light aircraft to a different, non-intersecting runway flies the low pass and turns onto that runway to land (e.g. `LA` then `CLAND 33` for a low approach 28R, land 33). The pilot reads back "change to runway 33, cleared to land". Declined when the runways are too close/divergent or the turn can't be made. |
| `LA` | Low approach. The aircraft levels off before the threshold (100 ft AGL piston and turboprop, 150 jet, 50 helicopter), crosses it level, holds 10 seconds, then climbs straight ahead to 1500 ft AGL. IFR traffic on an instrument approach then flies its climb-out and goes to departure: the airport's own heading and altitude where YAAT has them, else runway heading and 2,000 ft above the field (rounded up to the next hundred). VFR traffic, traffic off a visual approach, and `LA` with `MLT`/`MRT` or followed by `CIFR` fly the pattern and stay with the tower. While it is held at that height, a same-runway `CLAND`, `TG`, `SG`, `COPT` or `LAHSO` is refused with "Unable, too high to land, continuing low approach" once it is at or past the aim point 1000 ft down the runway or above a 4° path to it. On any pattern leg, or above that height, those clearances are accepted; `CLANDF` is not refused for height (only once past the runway's far end). |
| `LA 006` / `LA 6` / `LA 15` / `LA KOAK+005` | Restricted low approach (7110.65 3-10-10): the aircraft never goes below the altitude, which must be at least 500 ft above the airport and not above what the aircraft type can fly, or the command is refused. From below it climbs to the altitude at its normal rate; from above it descends the glidepath to it and levels. It crosses the threshold level, holds 10 seconds, then climbs out, and never goes around for being too high at the missed approach point. While it is held there, `CLAND`, `TG`, `SG`, `COPT` and `LAHSO` are refused with "unable, too high to land". The altitude reads as `CM` reads one: `LA 6` and `LA 006` are 600 ft, `LA 15` is 1,500 ft, and `LA 600` is 60,000 ft, which is refused as above the type's ceiling. It combines with the traffic tail (`LA 006 MLT 28L 15`, where the tail keeps its own pattern altitude), and carries through a queued pattern entry and a `FOLLOW` join. |
| `CLANDF` | Force landing — clears the aircraft and forces it down regardless of energy state, overriding the automatic go-around, or cancelling an in-progress go-around and re-establishing the aircraft on final. It lands and stops on the runway even when issued past the threshold, taking an exit it can make or stopping short of the runway end. Refused ("Unable, past the end of runway") once the aircraft on its approach is past the far end (RPO-only; cancel with `GA` or `CLC`, or vector it off the final) |
| `CWT` | Caution wake turbulence |
| `REPORT BASE` | Have the pilot report turning base (repeats each circuit; also `REPORT MIDFIELD` for midfield downwind, `REPORT 5 FINAL`, `REPORT SUNOL`, `REPORT REACHING 050` or `REPORT LEAVING 050` for an altitude; cancel with `REPORT OFF`, or one report with `REPORT OFF BASE`, `REPORT OFF 5 FINAL` or `REPORT OFF SUNOL`) |
| `CAPP ILS28R` | Cleared ILS Runway 28R approach |
| `CLBRV` | Cleared through/to enter/out of Bravo airspace |
| `RMOB [minutes]` | Remain outside Bravo airspace, expect clearance in `minutes` (solo training) |
| `STBY [reason]` | Acknowledge pilot contact without issuing a maneuver; the optional free-text reason runs to the end of the line, so type other commands before `STBY` |
| `ATXI @H1` | Helicopter air-taxi to helipad H1 |

Commands support chaining (`;` sequential, `,` parallel), conditional triggers (`LV` at altitude, `AT` at fix), and aliases from both ATCTrainer and VICE.

When a command references a fix that has a friendly name in the ARTCC data — a visual reporting point or named landmark such as `VPCBT` ("Lake Chabot") — the command response and the pilot's readback show that name next to the identifier, e.g. *Cross LAKE CHABOT (VPCBT) at 3,000*. Plain fixes keep their identifier.

In solo training, VFR aircraft respect FAA Class B/C entry gates: Class B requires `CLBRV` (`RMOB [minutes]` keeps the pilot outside it, and stops any implicit clearance into it, until `CLBRV`; a pattern or approach whose path enters it orbits outside it, says so and asks for the bravo (a pattern entry, MLT/MRT, approach or PTAC clearance that would carry the path in says so in its readback, "that'll take us into the bravo, request bravo clearance"), or under `RMOB` asks for nothing, and resumes once cleared or vectored, or on its own once its path clears the Class B; in an RPO session nothing holds and the instructor gets one warning, "{callsign}: present course enters the {area} Class B uncleared in {n} s (RPO session: no hold)", or "cleared path enters" when it is caught at the clearance), which clears the aircraft into that one Class B only and lapses on a full-stop landing or after the aircraft has left it for two minutes; Class C requires the pilot's initial call plus a successful controller command using that aircraft's callsign. Use `STBY` or `ROGER` when you only want to establish two-way communications.

**See the [Command Reference](COMMANDS.md) for the complete list of every command, alias, syntax detail, and example.**

**Contact and monitor.** `CT` tells a pilot to contact another controller, and `MON` tells a pilot on the ground to monitor one. A bare `CT` or `MON` takes the handoff target.

Otherwise name `TWR`, `GND`, `DEP`, `APP` or `CTR` (the position of that kind for the aircraft's airport), a radio name (`CT OAKLAND TOWER`), a frequency, a position callsign or a TCP code. Where positions on different frequencies fit and YAAT cannot choose, the command asks for the frequency. The [Command Reference](COMMANDS.md) has the rules.

By voice, say "contact" or "monitor" with the facility ("contact ground"), its name ("contact Hayward tower") or a frequency, with or without "point" ("contact tower one two zero point two"); for ground, "point seven" alone is 121.7. A frequency wins over a name. A transfer you withhold or put off ("do not contact tower", "when airborne contact departure"), or one whose frequency cannot be read, is not taken as a transfer.

"Push onto Alpha approved, face southwest" gives `PUSH A FACE SW`. "Behind Delta five twelve, taxi via Alpha Charlie" makes the aircraft wait for that traffic (`GIVEWAY DAL512 TAXI A C`), and a contact said after it goes in front as its own step (`CT 121.7; GIVEWAY DAL512 TAXI A C`). If the taxi route or the traffic cannot be read, the phrase gives no command.

**Airports as fixes.** To send an aircraft to an airport, use its ICAO id (`DCT KPAO`). A command that flies to a fix refuses the bare letter id (`DCT PAO`) as an unknown fix, and command completion no longer offers it. A US navaid of the same id (`SAC`), or a fix of that id within 1 NM of the airport (`IAD`), is still accepted, as are ids with a digit (`O27`) and ids of airports with no ICAO id (`HEY`).

Filed routes and procedure legs follow the same rule and skip a name that does not resolve; an obstacle departure that names a missing fix is refused. The typed `WARP` command, `ADD ... @`, radar markers, `.rbl` and ERAM/CRC location fields still take the bare id. See [Fix Arguments](COMMANDS.md#fix-arguments).

### Compound Commands

Compound commands let you issue a whole clearance in one line, the way you would say it on frequency: *"climb and maintain five thousand, then fly heading two-two-zero"* becomes `CM 050; FH 220`. YAAT works through the line step by step — each step starts when the previous one is done, or when its own trigger condition is met.

Think of the line as a list of **steps** (the docs call them *blocks*). A step may contain one command, or several commands that start together. Steps may start immediately, wait their turn, or wait for a trigger such as an altitude, fix, taxiway, or distance from final.

#### When does the next step start?

The rules YAAT uses to decide "the previous step is done" are intuitive once spelled out:

- **Turns and route legs finish when they finish.** After `FH 270; FH 180`, the second turn starts once the aircraft is established on 270. After `DCT SUNOL; SPD 180`, the speed comes once SUNOL is reached.
- **Climbs, descents, and speed changes don't hold up the line** when they share a step with a turn or route. In `FH 270, CM 100; FH 180`, the second turn starts as soon as the aircraft is on heading 270 — the climb to 10,000 keeps running in the background. If you want something to wait for an altitude, say so with `LV` (e.g. `CM 100; LV 100 DCT SUNOL`).
- **A step with only climbs/descents/speeds** (no turn or route) does hold the line until those targets are reached: `CM 050; FH 220` turns only after leveling at 5,000.
- **An altitude given on the ground counts as done immediately.** `CM 050; SQ; TAXI B` on a departure reads back the climb, squawks, and taxis — the 5,000 stays assigned and the aircraft climbs to it after takeoff. The chain never gets stuck waiting for a parked aircraft to "reach" 5,000.
- **Procedures run to their natural end.** A step that starts a procedure — a taxi route, takeoff, pattern entry, approach, crossing — keeps control until that procedure completes, and the next un-triggered step fires at the natural pause: `PUSH; TAXI B3 HS B; CTO` pushes back, taxis, holds short, and takes off when the runway crossing/clearance logic allows. Triggered steps (`AT B3 …`, `ATFN 10 …`) can still fire *during* a procedure.
- **One-shot commands** (squawk, ident, reports, handoffs, display changes) take effect instantly and never delay the next step.

#### When a chained command fails

Only the first step of a line is checked when you press Enter — later steps are checked when their turn comes, because whether they make sense can depend on where the aircraft is by then. If a later step turns out to be impossible (a taxiway that doesn't exist at this airport, a handoff to an unknown position), YAAT **discards the rest of that line** and posts an amber terminal warning naming both the failed command and everything it dropped:

```
UAL123 CM 5000; TAXI ZZ; SQ: Cannot find taxiway ZZ in layout. — rest of transmission discarded: SQ
```

The reasoning matches a real amended clearance: the instructions after the failed one were premised on it, so silently running them anyway would do something you didn't ask for. Conditionals you issued on *separate* lines are not touched — only the remainder of the failed line is dropped. Re-issue the corrected chain when you see the warning.

#### When the aircraft's phase refuses part of a step

In a step led by a tower command, such as `CTO, SPD 230`, a later command the aircraft's current phase will not take refuses the whole step, and the rest of the line after a `;` is not queued. The aircraft is not cleared for takeoff, and the response reads, for example, `unable speed 230 knots: aircraft is lined up and waiting on the runway; only CTO/CTOC, CM/DM, or DEL apply`.

A queued or conditional step is judged the same way when it fires: every command of it, the first one and a step of one command included, against the aircraft's phase at that moment. A command the phase will not take refuses the step with the same text it gets when typed, nothing of the step applies, and the rest of the line is dropped. For example, `TAXI B3; AT B3 FH 270` warns `aircraft is taxiing; only HOLD/RES, CROSS, HS, SPD, or FOLLOWG apply, or issue a new TAXI — rest of transmission discarded` when the aircraft reaches B3. To give a speed with a takeoff clearance, put it in its own step: `CTO; SPD 230`.

#### When the clearance is above the aircraft's ceiling

A climb above the aircraft type's ceiling is refused the moment you send it, whole, wherever it sits in the line (after a `;`, behind `WAIT`, in an `AT` block or behind a takeoff clearance): nothing applies and nothing queues. The response reads `Unable 17000, maximum altitude 13000.` and the pilot says it too, in solo training aloud (from FL180 up, `Unable FL200, maximum altitude FL180.`). An altitude equal to the ceiling is flown, and a descent is never refused, so an aircraft above its ceiling can still be cleared down. The commands are listed in [COMMANDS.md](COMMANDS.md#speed-management).

A piston, a turboprop and the H60 climb more slowly the higher they go: the rate falls steadily to a trickle at the type's ceiling (100 fpm for a piston or helicopter, at least 300 fpm for a turboprop) and the aircraft then levels there. A higher altitude cleared earlier stays assigned and the aircraft holds the ceiling. Such a type also climbs no faster than about 15% above what it can do at its present height, so a takeoff, a go-around or a crossing restriction never forces an impossible rate. Jets are unchanged.

#### Chaining behind a hold or a follow

`HOLDP`, the VFR holds (`HPPL`, `HFIXR`, …), and `FOLLOW` keep going until *you* end them — there is no natural finish for the next step to wait for. So in `HOLDP OAK 180 1M R; FH 090`, the heading cannot fly until the hold ends, and YAAT tells you so the moment you send it:

```
UAL123: commands after HOLDP OAK 180 1M R will not execute until the hold is cancelled or further clearance is issued: FH 090
```

The chain is still accepted — "after the hold, fly 090" is a perfectly good plan, and the heading fires when you end the hold. If you want something to happen *during* the hold, give it a trigger: `HOLDP OAK 180 1M R; LV 40 SPD 210` slows the aircraft passing 4,000 without ending the hold.

The ground follow `FOLLOWG` is not in this club: it finishes naturally at a runway hold-short it may not cross (or, once the lead departs, when it has come to a stop clear of any runway), so `FOLLOWG UAL123; CROSS 28R` — follow the traffic, then cross once you're at the bars — chains normally with no warning. When automatic crossing covers 28R, the `CROSS` is not needed and is dropped as the follow starts, at once or when a condition ahead of the `FOLLOWG` is met (`AT F1 FOLLOWG UAL123; CROSS 28R`).

A bare `CROSS` chained right behind it is for one runway: the one the aircraft holds short of, else the next on its way. An `HS` of a runway chained right behind it (`FOLLOWG UAL123; HS 28R`) is in force as the follow starts, so the aircraft stops at 28R even when it crosses runways automatically.

#### Commands that can't be chained

Simulation and room controls — `PAUSE`, `UNPAUSE`, `SIMRATE`, `SPAWN`, `TIMER`, `NOTE`, flight-plan creation, the `…ALL` bulk commands, and similar — act on the session, not the aircraft, so "do this, then pause" has no sensible meaning mid-chain.

Chaining one is rejected up front with *"PAUSE cannot be part of a chained command"* and nothing from that line is applied. The squawk resets `SQALL`, `SNALL` and `SSALL` do chain, typed or in a scenario preset, and run when their turn in the chain comes (`SQALL; WAIT 30 SNALL`); beside a track, coordination, strip or TDLS command on the same line they are refused with the same message. Two more useful exceptions that **do** chain: `DEL` (`CROSS 19R; DEL` — cross, then remove the aircraft) and `DEST`/`APT` (`AT 5000 APT OAK` — change destination at altitude).

#### Use `,` for simultaneous instructions

A comma keeps commands in the same block. Use it when the instructions should start at the same time, especially when they affect different control surfaces:

```
FH 270, CM 050, SPD 210
```

The aircraft turns to heading 270, climbs to 5,000 ft, and maintains 210 knots at the same time. The speed assignment does not cancel the turn, and the altitude assignment does not cancel the speed. Each command writes to its own target.

If a condition starts the block, every command after the condition shares that trigger:

```
AT SUNOL FH 180, DM 030, SPD 210
```

At SUNOL, the aircraft turns to 180, descends to 3,000 ft, and slows to 210 knots together.

When a comma is followed by a condition keyword (`AT`, `LV`, `ATFN`, `ONHO`, `GIVEWAY`, `BEHIND`), YAAT treats that as a new block. For example, this is accepted as two blocks:

```
CM 020, AT OAK30NUM CM 014
```

The aircraft starts climbing to 2,000 ft now, then descends to 1,400 ft when OAK30NUM is reached.

#### Use `;` for ordered blocks

A semicolon separates blocks. Use it when the next instruction should wait for the previous block or for its own trigger:

```
FH 270; FH 180
```

The aircraft turns to 270 first, then turns to 180 after the first turn is complete.

If the previous block mixes lateral movement with altitude or speed, the next block can advance when the lateral part is done while the altitude or speed target continues. For example:

```
FH 270, CM 100; FH 180
```

The second turn waits for the heading-to-270 part, not necessarily for the climb all the way to 10,000 ft. If you want a later instruction to happen at an altitude, use `LV` or numeric `AT`.

A `;` after a direct or `CFIX` waits for the last fix you typed, not for the end of the route: `DCT SUNOL ALTAM; CM 100` starts the climb at ALTAM with the rest of the route still ahead, and `DCT SUNOL; AT ALTAM CM 100; LV 100 FH 270` still watches every later condition while the route is flown.

A `;` after `CVIA` or `DVIA` waits for the via's top or bottom (on a SID with only floors, FL190), so a speed meant to go with the via uses `,`: `CVIA, SPD 230` (7110.65 5-7-1.c and 5-7-2.e). `DVXM 250 SUNOL` gives a descend via with its own speed in one command (see COMMANDS.md).

#### Word aliases: `AND` and `THEN`

If you find the punctuation hard to read, you can use `AND` in place of `,` and `THEN` in place of `;` (both case-insensitive). `FH 270 AND CM 050 THEN FH 180` means exactly the same thing as `FH 270, CM 050; FH 180`. The aliases are skipped inside `SAY` / `SAYF` literal text, so a message like `SAYF READING YOU LOUD AND CLEAR` is transmitted verbatim.

#### Airport or navaid?

When an identifier names both an airport and a navaid, the bare id is the navaid: `DCT SAC` flies to the SACRAMENTO VORTAC, and `DCT KSAC` flies to Sacramento Executive. The same goes for scenario spawn positions and routes written with a bare id, so write the ICAO form (`KSAC`, `KOAK`) when you mean the airport.

#### Use `LV` and `AT` for triggers

`LV <altitude> <command>` starts a block when the aircraft reaches an altitude. Altitudes use the same format as `CM` and `DM`: `050` means 5,000 ft, `5000` means 5,000 ft, and AGL forms such as `KOAK+010` are accepted.

```
CM 100; LV 050 FH 270; LV 100 DCT SUNOL
```

The aircraft climbs to 10,000 ft. While it is still climbing, it turns heading 270 at 5,000 ft. At 10,000 ft, it proceeds direct SUNOL.

`AT <token> <command>` starts a block when a place or condition is reached:

| Form | Meaning | Example |
|------|---------|---------|
| `AT SUNOL` | Fix reached or sequenced | `AT SUNOL SPD 180` |
| `AT SUNOL090` | Radial crossed | `AT SUNOL090 FH 270` |
| `AT SUNOL090020` | Fix-radial-distance point reached | `AT SUNOL090020 FH 270` |
| `AT 050` | Altitude reached, same as `LV 050` | `AT 050 FH 270` |
| `AT B` | Taxiway reached while taxiing | `AT B SPD 10` |
| `AT $5` | Named spot reached | `AT $5 RNS` |
| `AT @TERM2` | Parking/helipad reached | `AT @TERM2 FCA` |
| `AT B/C` | Intersection of two taxiways reached | `AT B/C SPD 5` |

Conditional blocks can fire while an earlier block is still active, as long as no ordinary untriggered block is sitting between them. This is what makes staged commands work:

```
DCT VPCOL OAK30NUM VPMID; AT OAK30NUM CM 014
```

The aircraft keeps flying the route to VPMID. When OAK30NUM is sequenced, it starts descending to 1,400 ft without abandoning the rest of the route.

#### Use `SPD X UNTIL Y` for staged speeds

`SPD X UNTIL Y` is shorthand for "maintain this speed now, then resume normal speed when Y happens."

If `Y` is a number, it means nautical miles from the assigned runway threshold:

```
SPD 210 UNTIL 10
```

The aircraft maintains 210 knots, then resumes normal speed at 10 NM final. This is shorthand for:

```
SPD 210; ATFN 10 RNS
```

You can chain distance-based speed reductions:

```
SPD 210 UNTIL 10; SPD 180 UNTIL 5
```

The aircraft maintains 210 knots until 10 NM final, slows to 180 knots, then resumes normal speed at 5 NM final.

If `Y` is a fix, the speed is cancelled when that fix is reached or sequenced:

```
SPD 180 UNTIL AXMUL
SPD 180 AXMUL
```

Both forms mean maintain 180 knots until AXMUL, then resume normal speed. The second form is the ATCTrainer-style alias.

YAAT automatically cancels ATC speed assignments at 5 NM final, or at the final approach fix when the runway's published FAF is closer than 5 NM (7110.65 §5-7-1.b.4), and new speed assignments inside that boundary are rejected, including a `CFIX` or constrained `DCTF` that carries a speed. A crossing speed you gave on a fix inside the boundary is cancelled there too, and a crossing speed's return to the earlier speed is not applied in a hold or inside the boundary. Use `RNS` when you want to cancel a speed assignment earlier; on a STAR the aircraft then holds the last published speed it crossed until the next published restriction, and `RPS` does the same and also undoes `DSR`. A `DVIA`, `CVIA` or approach clearance cancels a speed you assigned before it too, unless a speed in force when it fires was applied in the same transmission or later (`SPD 250, DVIA`); a speed still queued or refused does not count. In a procedure turn a `SPD` above 200 kt is refused ("unable, procedure turn"); `SPDN` and `SPEEDF` are flown, and the 200 kt cap returns after a plain speed instruction. While a SID or STAR is active, a minimum the aircraft crossed at a published "at or above" speed survives those and `RNS`/`RPS`; a heading or direct command ends it.

#### Queue and phase clearing

YAAT validates the first step of a compound command before applying it — if that fails, the aircraft state is left unchanged. Later steps are validated when their turn comes; a failure then discards the rest of the line with a warning (see [When a chained command fails](#when-a-chained-command-fails)).

When a new command replaces queued work, YAAT clears only conflicting control surfaces:

| New command | Clears pending | Preserves pending |
|-------------|----------------|-------------------|
| Heading, turn, `FHN`, `DCT`, hold | Lateral blocks | Altitude and speed blocks |
| `CM`, `DM`, `CMN`, `DMN`, `CVIA`, `DVIA` | Vertical blocks | Lateral and speed blocks |
| `SPD`, `SPDN`, `RNS`, `RPS`, `RFAS`, `MACH` | Speed blocks | Lateral and altitude blocks |
| Tower/ground phase commands | Usually all flight-control dimensions | Status/display commands, squawk, ident, contact and frequency changes |

This means adjusting speed does not cancel a turn, and issuing a heading does not cancel a previously queued altitude trigger unless that queued block also contained lateral work. A heading does cancel a pending `JRADO`, `JRADI`, `JAWY` or `DEPART` from an earlier transmission, together with the rest of that transmission (`JRADO SNS264; DCT SHOEY` then `FH 360` leaves only the heading). A heading or direct that replaces a direct the aircraft is flying also drops what was queued behind that direct, with one warning naming each item (`queue cleared by FH 270 (lost: CM 050)`); `ADCT`, `ADCTF` and `DEPART` from a fix still ahead keep the running direct and what waits behind it. `EXP` with an altitude cancels a pending `WAIT` climb or descent, as `CM` does. With the pilot-reaction delay on, `FHN`, `CMN` and `SPDN` are not undone by an older command still in its delay.

Once the direct has reached its last typed fix, a heading or direct that leaves the route drops the parts of that line still waiting for a fix on it (`DCT SUNOL; AT ALTAM CM 100`, past SUNOL, then `FH 270`), with the same warning.

A heading or direct that fires from its own condition does the same, and so does one with no condition of its own behind a conditional part (`LV 060 CM 090; FH 270`), before or after the fix.

A heading that fires ahead of an `AT PITTS …` part in its own line drops that part with the warning; what stands behind the heading stays.

A `DEPART` from a fix ahead, typed or fired, takes only the lateral work waiting behind the direct; altitudes waiting on their own stay.

`ADCT`, `ADCTF`, `CLAND`, `TG`, `SG`, `LA`, `COPT`, `EXT`, `SA`, `MNA` and `RWY`, typed or fired, drop nothing behind a direct.

`CVIA` and `DVIA` drop a speed waiting for a fix on the route, with the warning; the rest of the block stays, and when a speed was all the block held, its condition passes to the next part (the pending list shows `at PITTS: CM 10000`). `DVIA SPD 210` restates a speed.

A direct or `CFIX` whose typed fix is cut from the route (a `DEPART` from an earlier fix, an `EAPP` or other runway change) drops what waits behind it, with `queue cleared by DEPART FESIK 270 (lost: CM 10000)`; it does not start when the route is flown out.

A part waiting for a cut fix goes the same way when it stands behind a direct or `CFIX` of its own line; one sent alone (`AT PITTS CM 100`) stays, as after a heading.

A bare `WAIT n` / `WAITD n` (or `SQ 1200; WAIT 30`) claims no dimension, so it drops nothing and leaves the phase alone; only `WARP`, `WARPG` and `DEL` clear the whole queue and every pending deferral, and say so in the warning. Any other command cancels a queued block or a pending `WAIT` only when it holds the same axis, judged on what the queued instruction would hold while it waits (`WAIT 120 CAPP I28R` survives `SPD 180`), and every cancelled `WAIT` is named in the warning. `APT`, a squawk, ident and `CT`/frequency change cancel nothing queued. An approach clearance or a pattern entry drops a queued or pending `EAPP`. `SPDN RFAS` is speed work like `SPDN`. `WAIT 180; HO 4U` holds the handoff until the wait ends and keeps the queued blocks.

If a queued block is dropped, YAAT adds a terminal warning naming the lost block. Note that the supersede-on-conflict behavior applies only to **immediate** commands; commands gated by a precondition (`AT`/`ONHO`/`WAIT`/`BEHIND`/…) are additive and never cancel each other (see below).

A fresh `TAXI`, `TAXIAUTO`, `PUSH`, `PUSHM` or `PUSHP` replaces the taxi plan queued behind the current movement, including a pending `WAIT`/`GIVEWAY` that would taxi the aircraft later, and the warning names what was dropped (`lost: WAIT 30 TAXI M4 M1`). `HOLD`, `RES`, a lone `HS` or `CROSS`, and a mid-push `PUSH FACE`/`PUSH TAIL` leave the queued route alone, except that a runway `HS` takes that runway's crossing out of it.

A queued **pattern entry** or **approach clearance** counts as lateral work. After `DCT VPCOL; ERD 28R`, vectoring the aircraft with `RELR 20` (or `FH`, or a fresh `DCT`) cancels the downwind entry and warns `queue cleared by RELR 20 (lost: ERD 28R)` — the vector is the new plan, so re-issue the entry when you want it.

A `DCT`, `DCTF`, `TLDCT` or `TRDCT` to one not-yet-flown fix of the approach an aircraft is already cleared for (`CAPP`/`JAPP`) is the exception: the aircraft goes direct to the fix and the clearance stays, with no "cancelled by" warning. A fix before the hold-in-lieu still flies it, one past it skips it, and with no assigned altitude a direct that skips fixes holds the present altitude until the fix. A direct to a fix on another transition of the approach switches to it and keeps the clearance too (with that transition's hold-in-lieu or procedure turn), and a fix a `JAPP` trimmed off is flown again. A direct to any other fix cancels the approach as a vector does. A `CAPP DCT` to the final approach fix when it is not also an initial approach fix is refused "Unable, straight-in from present position, request vectors" when the turn onto the final course there would exceed 90°; `CAPPF` is accepted. A constrained `DCTF` or a `CFIX` in the same transmission as the direct no longer cancels it: the aircraft keeps the approach and flies the crossing (at a lead-in, the DCT's fix or a fix further on), never below a published minimum. A crossing the pilot cannot accept is read back "unable crossing FIX, ..." and leaves the aircraft as it was. On the final the same holds: outside the final approach fix the crossing is held until the fix, inside it the aircraft is on the glideslope or final course and a crossing the path does not meet is unable. See [COMMANDS.md](COMMANDS.md#direct-to-dct).

`DM`/`CM` and `SPD` still leave the entry queued, and so does `CFIX`: a crossing restriction stacks onto the route instead of replacing it, so a hand-built descend-via chain never cancels a queued clearance.

##### The conditional list

Precondition-gated commands — `AT`/`LV`, `ONHO`, `ATFN`, `BEHIND`, and `WAIT`/`WAITD` — collect into a single **conditional list**: each fires when its own trigger is met, and issuing one never cancels the others.

So a departure can carry `WAIT 120 RWY 18L TAXI N B`, `ONHO CM 120`, and `AT 6000 DCT MUNCH` simultaneously — it taxis, then climbs on handoff, then turns at 6,000 ft. Executing one (e.g. the taxi firing) leaves the rest pending. `SHOWAT` (alias `SHOWCOND`) lists them, each with what it waits on and a live countdown for a timer, and they appear in the **Pending Cmds** column and the expanded row's **Pending** section, the pilot lens's queue badge and the RPO QUEUE card.

The reasons an entry can show:

| Reason | Means |
|---|---|
| `active` | The block is running now; `active, 0:12 left` or `active, 2.4 nm left` while a `WAIT` or `WAITD` inside it counts down |
| `in 0:42` / `in 2.4 nm` | A `WAIT` or `WAITD` counting down; the time ticks live |
| `at 6,000 ft`, `at PANES`, `once holding short` | The command's own condition (`AT`, `LV`, `ONHO`, ...), not yet met |
| `after [1]`, `after active` | An earlier block of the same transmission must finish first; `after [1], at PANES` when its own condition also waits. Behind a direct that has reached its last typed fix, a part shows only its own condition (`at PANES`), since it is watched while the route is flown |
| `after Downwind` | The first block of a chain waits for the phase the aircraft is in to end |
| `for release` | Held for a release |
| `after crossing` | Waits for the runway crossing to finish |
| `after SWA123 passes` | A `GIVEWAY` or `BEHIND` wait on that aircraft |
| `after pushback` | A due command held until the pushback ends |
| `next` | Nothing holds it; it fires on the next tick |


`CXL` / `CLR` / `DELAT` / `DELCOND` / `DC` clears the conditional list, but it does not undo the target that is already active. If you want to stop an active direct route or heading hold too, issue a lateral command such as `FPH` before clearing:

```
FPH
CXL
```

Use `DELAT 2` (or `DELCOND 2` / `DC 2`) to delete a single conditional by its `SHOWAT` index — including a pending `WAIT`/`BEHIND` deferral. `DELAT`'s reply names the entry without its countdown.

Aircraft in a phase, such as taxi, takeoff, approach, pattern, landing, or holding, are phase-managed. A direct command during a phase can be accepted, rejected with a reason, or clear the phase after validation. Conditional commands do not clear the phase when issued; they wait in the queue and fire when their trigger is reached. Pure status/display instructions such as squawk, ident, SAY-class reports, and report-in-sight commands do not cancel phases or clear the flight-control queue.

### Helicopter operations

Helicopters are detected automatically from the ICAO type designator (`H60`, `EC35`, `R44`, etc.) and get a dedicated set of commands for vertical takeoff, hover, and air-taxi. To spawn one on the ground, use the `H` engine token in the ADD command — `ADD V S H @H1` drops a light civil helicopter on helipad/parking spot H1 (or name a type explicitly, e.g. `ADD V S H @H1 H60`):

| Command | Effect |
|---------|--------|
| `ATXI @H1` | Air-taxi to helipad/parking spot H1 — single command lifts off, cruises at 100 ft AGL / 40 KIAS, lands (on-airport only) |
| `LAND @H1` | Land at spot H1 (helipad, parking position or spot, in that order): an air taxi when on the field, otherwise an approach that holds altitude until a 6° final onto the spot |
| `LAND $M1` | Land at taxiway spot M1 only and hold there, as `ATXI $M1` does (no parking spot is set) |
| `CTOPP` | Cleared for takeoff, present position — vertical liftoff to a hover, holds at 25 ft AGL awaiting further instructions. `CTOPP +0XX` hovers at a higher AGL; `CTOPP <hdg>` / `OC` / `DCT FIX` lift vertically then depart; a direct or heading beside it (`CTOPP, DCT SUNOL`) does the same, with a `CM` beside it as the climb altitude |
| `HPP` | Hover in place (no orbit, no movement) |
| `HFIX SUNOL` | Navigate to fix SUNOL and hover (no orbit) |

`ATXI` destinations take the same markers as `TAXI`: `@` for a parking position or helipad (`ATXI @H1`), `$` for a taxiway spot (`ATXI $M1`; the helicopter sets down and holds there), and a bare token is always a runway, so `ATXI H1` is refused with a hint to use `@H1` or `$H1`. The helicopter flies the direct path, and the response adds a `direct path crosses runway 28R - 10L` warning for each runway that path crosses, in the order it meets them: each crossing still needs its own clearance. The command-input suggestions for `ATXI` offer runways, `@` stands and `$` spots, never bare taxiway names.

A runway destination — `ATXI 28L`, or `ATXI 28L@J` for the holding-position bar on taxiway J — ends holding short of the runway as a departure, never on the pavement (`CTO`/`LUAW` line it up, `CROSS` taxis it across). Helicopters can also use the standard tower commands (`CTO`, `CLAND`, `LUAW`, etc.) when assigned to a runway — typical for IFR ops.

An inbound helicopter told to `LAND @spot` from miles out does not drop to air-taxi height: it keeps its altitude, descends to 500 ft AGL approaching the field, and flies a 6° final onto the spot, slowing through 90 and 60 kt; `ATXI` from off the field is refused ("unable, we're 9 miles out, request landing at H1") because air taxi is a ground movement on the airport.

While a helicopter is mid-air-taxi, inbound on that approach, or on final to a spot via `LAND`, `HPP` hovers it in place (re-issue `ATXI`/`LAND` to continue); any normal airborne command — `FH`, a turn, `CM`/`DM`, `SPD`, `DCT` — pulls it out of the relocation and flies the new clearance (a bare heading holds its current altitude). The ground `HOLD`/`RES` verbs don't apply to an airborne helicopter.

**See [Helicopter Commands in COMMANDS.md](COMMANDS.md#helicopter-commands)** for all departure modifiers, spawning helicopter aircraft, and the full command list.

### Military training routes and aerial refueling

YAAT carries the DoD **AP/1B** routes: 648 IR/VR/SR training routes and 247 AR refueling tracks and anchors. Put a designator in an aircraft's filed route and it expands into the published points automatically — `SAT263043 IR149 LRD040028` is how AP/1B files one, with the entry and exit given as fix/radial/distance.

| Command | Effect |
|---------|--------|
| `CMTR IR149` | Cleared into IR149, maintain the route's published altitudes |
| `CMTR IR149 50` | Cleared in, maintain 5,000 instead (`B50` = at or below 5,000) |
| `MTRA` | Back to the published altitudes |
| `XMTR KTCM 240 VIA V495 SEA` | Cleared out of the route to KTCM, maintain 24,000, via that route |
| `SAYEXIT` | Ask for the exit fix estimate and the altitude wanted afterwards |
| `CAR AR1 240 310` | Cleared to conduct refueling along AR1 track, block 24,000 through 31,000 |

The altitude block flies itself. A training route publishes a block for **each segment**, so the aircraft works down through the published altitudes as it sequences the route without further clearance, and shows up on the scope the way real MTR traffic does. A refueling entry publishes one block for the whole track or anchor; a refueling anchor is orbited until you clear the aircraft out.

Aircraft established on an IR or VR accelerate past 250 knots — that waiver is the whole point of the route system — and `SPD` still overrides it.

The **MTR** column in the Aircraft list shows the route and its current block in controller shorthand (`IR149 050B060`), and the protected corridor either side of the centerline draws on the radar under **Show nav route**. The corridor is drawn from the published widths, which are often different left and right of centerline.

`CMTR` is for training routes and `CAR` for refueling — each rejects the other's routes and tells you which to use. Clearing a second aircraft into an occupied route, or assigning an altitude outside the published block, warns you rather than refusing.

**See [Military Training Routes in COMMANDS.md](COMMANDS.md#military-training-routes-and-aerial-refueling)** for the full command list.

---

## Simulation Controls

At the bottom-right of the window:

- **Pause/Resume** button — toggle simulation pause
- **Sim rate dropdown** — speed up the simulation (1x, 2x, 4x, 8x, 16x)

Pause and sim rate are scoped to your room — they don't affect other rooms.

### Timeline / Rewind

When a scenario is loaded and **View > Bars > Timeline bar** is checked (it is off by default), a timeline bar appears below the menu. It shows elapsed time and provides rewind controls:

- **⏮** — jump to the start of the scenario
- **⏪30 / ⏪15** — rewind 30 or 15 seconds back from current time
- **▶ / ⏸** — play / pause
- **15⏩ / 30⏩** — skip 15 or 30 seconds forward, no further than the end of the recorded tape
- **⏭** — jump to the end of the recorded tape
- **Elapsed time** — displayed in mm:ss format; in playback the tape's end time shows to the right of the slider
- **Command bubbles** — a toggle shown while a scenario replays, on by default and remembered between runs (it is not part of a settings bundle); see [Command bubbles in a replay](#command-bubbles-in-a-replay)

A jump restarts from a checkpoint the room keeps every minute (or, skipping ahead in playback, from where the room stands) and re-runs only the seconds after it, so even a long session jumps in moments; a jump inside the first minute re-runs from the start. Once a jump has run about a third of a second, every member of the room sees a centred **Rewinding to mm:ss — by AB** overlay with a progress bar, AB being the initials of whoever asked. While a jump runs anywhere in the room, the jump buttons, the elapsed time, the bookmark markers and the slider are disabled, so nobody queues a second re-run behind it. Jumps your own client asks for during one become a single follow-up jump to the latest target. A jump lands on a whole scenario second, which is what the elapsed time and the slider then show.

![The timeline bar after a rewind to 1:00 of a 2:00 tape, with the PLAYBACK badge, the Take control button and two gold bookmark ticks on the rail](docs/user-guide/img/timeline-playback.png)

After rewinding, the simulation enters **Playback Mode**. The timeline bar shows "PLAYBACK" and a "Take control" button. In playback mode:

- The simulation replays all previously recorded commands at their original timestamps
- The terminal shows only the recorded lines whose time the playback has reached, and later lines appear in their recorded place as playback reaches them. Scrubbing back hides the lines you've rewound past, and Take control drops the lines not yet reached. Your own lines always show
- Press **play** to watch the tape run forward from where you scrubbed to, and **pause** to stop again. Playing the tape never shortens it — you can scrub back and forth as often as you like
- The simulation auto-pauses when it reaches the end of the recorded tape
- Pausing, placing or jumping to a bookmark, flagging with `FLAG` or **Flag…**, and asking `SHOWAT` / `SHOWCOND` all leave the recording alone, so they're safe to use mid-playback
- CRC cannot take control: while the room replays a tape, a STARS or ERAM entry that changes state answers `ROOM REPLAYING` (ERAM shows it as an error), and strips, clearances, hold annotations, CRR, ASDEX and SAID changes from CRC and vStrips strip requests and ink are refused (vStrips shows `ROOM REPLAYING`); readouts still work. Only a YAAT member's command, Radar entry or the Take control button ends playback
- Press **Take control**, or issue any other command, to exit playback and resume live operation. Either way you're asked to confirm first, since it discards everything on the tape after the point you scrubbed to and can't be undone. Once you confirm, every member's terminal shows `{initials} took control at {m:ss} — the tape after it was discarded` (it is kept in the terminal log); **Go live** and a live session's tape end add no such line

![The confirmation shown before Take control, warning that the replay stops and the rest of the playback timeline is discarded, with Take control and Cancel buttons](docs/user-guide/img/take-control-dialog.png)

#### Command bubbles in a replay

While a scenario replays from the Timeline Bar, the Radar and Ground views show each replayed command at the aircraft it went to: a blue callout above and to the right of the aircraft's datablock, with a tail pointing to it. A dim **RPO** or **CRC** prefix says who issued it (CRC in purple), then the command text as the terminal shows it. Turn them off with the **Command bubbles** toggle on the Timeline Bar.

- **Lifetime** — each bubble stays 4 seconds of playing time, so pausing freezes them. An aircraft stacks up to 3, the newest on top.
- **Every command gets one** — at any replay speed, each command the replay passes shows a bubble.
- **A jump clears them** — a seek, skip or rewind, yours or another member's, removes every bubble, and at the new position only commands from the last 4 seconds before it get one.
- **They end with the replay** — Take control, Go live or leaving playback removes them.
- **Hidden datablocks** — an aircraft whose datablock is hidden gets none.
- **No clicks** — clicking a replay bubble does nothing.
- **What counts** — lines with blank initials and lines that are not commands get none. CRC flight-plan entries and CRC track actions (handoffs and their accept or cancel, point-outs, drops, CA inhibit and acknowledge, ghosts, coordination) show **CRC**, with the command as the terminal shows it (`HO 4U`, `TRACK`, `DROP`). A datablock reposition, a refused action and an ERAM entry get none.

### Bookmarks

Mark highlight moments on the timeline so you can scrub back to them later (a go-around, a conflict, a teaching point). Bookmark controls sit at the right end of the timeline bar:

- **🔖** — add a bookmark at the current position and type an optional name. Leave the name blank for an unnamed bookmark: the list shows it by its id and time (e.g. "bm-0 0:00:30 · AB"), and its rail tick's tooltip calls it "Bookmark 0:00:30". The default keybind **Ctrl+B** drops an unnamed bookmark instantly (configurable under **Settings › Keys**).
- **◀🔖 / 🔖▶** — jump to the previous / next bookmark.
- **Bookmarks ▾** — a list of all bookmarks (id, time, name, and the initials of whoever placed it), each row showing its whole text, on more lines when it is long; click one to jump, or use the ✎ / ✕ buttons to rename or delete.

![The Bookmarks list open below the timeline bar, showing two bookmarks at 0:00:30 and 0:01:30 with rename and delete buttons](docs/user-guide/img/bookmarks-list.png)

Bookmarks also appear as gold ticks on the rail above the slider — click a tick to seek, or right-click it to Rename/Delete. Ticks of the same second lie on top of each other, so the tooltip of each names every bookmark of that second. Bookmarks work in both live and playback modes.

Everything the buttons do is also available from the command box via the **`BM`** verb — `BM Go-around 28R` to place a named bookmark, `BM LIST` to print the list with ids, `BM REN 3 Conflict`, `BM DEL 3` (or `BM DEL ALL`), and `BM GO 3` / `BM NEXT` / `BM PREV` to seek. A typed bookmark name or flag note keeps the case you typed. See [COMMANDS.md](COMMANDS.md#bookmarks-bm) for the full syntax.

**Flag a moment with a note.** `FLAG ramp is gridlocked` adds a shared bookmark at the current second, and `SWA12 FLAG took the long way` names the aircraft it is about: the bookmark list, the timeline tooltip and `BM LIST` show `SWA12: took the long way`. Without a typed callsign the flag names no aircraft, even with one selected. A flag about an aircraft an [AI controller](#ai-controller-lines) has instructed also keeps its last reason, shown in the timeline tooltip.

The rest of the line is the note, commas and semicolons included. Any room member may flag any aircraft, whoever controls it, in any room. A bare `FLAG` is refused.

**Problems an AI controller notices.** On a local server with [AI Ground](#ai-controller-lines) on, a problem it notices, such as an aircraft that is not moving, shows as an amber warning line in the terminal (initials AI) and adds a bookmark such as `AI OAK_GND: aircraft not moving`, naming the aircraft when the problem is about one. A departure queue's bookmark adds the runway, a conflict alert's the pair, a failed rule's the rule name, and a runway-information disagreement's the airport.

**An aircraft AI Ground gives up on.** After three refused commands in a row, AI Ground stops instructing that aircraft, and a person has to take it over. The terminal reads `{position}: gave up after repeated refusals: {command}: {reason}`, naming the last command refused, and the timeline gets a bookmark. AI Ground still answers that pilot's taxi or pushback request, or his report of stopped traffic under a `GIVEWAY`, with `STBY`, once each time the pilot asks.

The problem stays open until the aircraft leaves AI Ground's position, or is at a parking stand with no such request open.

The same problem of the same aircraft adds no second bookmark within 10 minutes of scenario time. When one of the AI's rules fails, the room runs on: the AI gives no commands that second and forgets what it was doing, though it keeps its choice of runway.

**Departures and long waits.** A departure queue whose front does not move, with others behind it, gets one warning for the whole queue, not one per aircraft: `departure queue not moving: runway 30, front N1QU, 3 behind, not moving for 180s`. None is given while a person works the tower (outside a solo session, somebody is always taken to), and an aircraft held for release is timed only from its release.

A taxi request still without a taxi 5 minutes after the first ask (a landed arrival off its stand) or 10 minutes (any other aircraft) warns `pilot waiting too long`, even if the pilot was told to stand by. A pushback request held too long has its own warning.

**Flag from a right-click.** **Flag…** is in every aircraft menu on the Radar, the ground view and the Aircraft List (delayed spawns and live-traffic aircraft included) and in the [terminal's right-click menu](#scrub-to-a-moment). It opens a popup titled with the aircraft and the moment (**Flag — SWA123 at 12:34**, or **Flag at 12:34** for a line with no aircraft). Type what to look at and press **Enter**; an empty note adds nothing.

The flag stands at the second you clicked (from the terminal, the line's second), however long the note takes to type. If the scenario is loaded or restarted, a recording is loaded, or you join or leave a room meanwhile, nothing is added and the status bar reads **The scenario changed: flag not added**.

**Bookmarks are shared across the room.** They sync through the server, so every RPO connected to the same room sees the same bookmarks on their timeline, tagged with the initials of whoever added each one. Anyone in the room can rename or delete any bookmark, and a bookmark placed by one RPO shows up on everyone's timeline immediately. A newly joining RPO is seeded with the existing bookmarks.

Bookmarks are saved into the recording when you **Save recording** or **Save bug report bundle**, and reappear when you load that recording — so your highlight marks travel with the file for debriefs. Loading a recording shows its bookmarks to everyone in the room, not just whoever loaded it. Rewinding the timeline never drops a bookmark. (After **Take control** exits playback, existing bookmarks are kept; any beyond the current live time sit at the right edge of the bar.)

### Save / Load Recordings

Under the **Scenario** menu:

- **Save recording…** — exports the current session (scenario + all recorded actions) to a `.yaat-recording.zip` file
- **Load recording…** — loads a previously saved recording; enters playback mode at t=0. Like loading a scenario, it needs a mentor, facility training staff or an instructor, and it is greyed out for anyone else; the recording's ARTCC does not matter

Recordings are self-contained archives that include the scenario definition, RNG seed, weather state, periodic state snapshots, and all user actions with timestamps. They can be shared between users for review or training.

A recording that carries more than 16 different wind grids, or a wind grid larger than 512 KB, is refused whole. In a room you see **Recording refused: it carries {n} wind grids…** or **Recording refused: wind grid {id}… is larger than 524,288 bytes.**, and the room keeps the scenario it had.

A loaded solo recording comes up in solo mode, so its replay speaks every pilot line and keeps its recorded conflict-alert inhibits. A replayed recording or restored session uses the airport maps it was saved with, [layout overrides](#layout-overrides) included.

### Filing a Bug Report

**Scenario → File bug report…** is the quickest way to report a problem. It asks for a title, what happened, what you expected, and the callsigns involved, then:

![The empty File Bug Report form with Title, What happened, What did you expect and Callsigns fields](docs/user-guide/img/file-bug-report-dialog.png)

1. saves a bug report bundle to `%LOCALAPPDATA%\yaat\bug-reports\`. In a room the bundle holds the session recording, your bookmarks, the client logs of this and the previous three sessions, and the server log; outside a room it holds the client logs only. Names, VATSIM IDs, initials, your Windows user folder and server addresses are hidden in the recording and logs;

   The recording also names the YAAT server the session ran on by its deployment name, not its address, so a report can be traced to that server's logs.
2. opens a new GitHub issue in your browser with your answers and your YAAT version, OS and scenario already filled in;
3. opens the folder with the bundle selected. Drag the bundle into the issue before you submit it, since GitHub can't attach it for you.

**Scenario → Save bug report bundle…** saves the same room bundle to a location you choose, without opening an issue.

### Export Room as Scenario

**Scenario > Export room as scenario…** (mentors, training staff and instructors) saves the room as it is right now as a new ATCTrainer-format scenario file, so a live-traffic session or an interesting moment can be replayed later as its own scenario. It works in any room with a scenario loaded, live-traffic sessions included. Weather is not exported.

Every aircraft becomes a starting condition:

- **Parked at a stand** → a parking start on that stand.
- **Lined up and waiting on a runway** → a runway start on that runway.
- **On final to its destination** → an on-final start at the same distance out. A simulated aircraft counts by its approach phase; a live-traffic aircraft counts when it is within 15 NM, tracking within 15° of the runway course, close to the extended centerline, within about 1,000 ft of the glidepath and not climbing.
- **IFR on its route** → a coordinates start with the rest of its route (a live-traffic aircraft's filed route is cut to the fixes still ahead), plus presets that keep its assigned altitude (`CM`/`DM`), speed (`SPD`) and descend-via / climb-via (`DVIA`/`CVIA`).
- **Everything else** → a coordinates start at its current position, altitude, heading and indicated airspeed, flagged for review.

Live-traffic aircraft are exported with the flight plan the live feed filed for them.

After you pick where to save, the **Exported Scenario — Needs Review** window lists every flagged aircraft with the reason, and **Copy** puts the list on the clipboard.

The reasons are: holding short, taxiing / not at a stand, arrived (parked at its own destination), airborne VFR, vectored / off route, in a procedure / holding, no flight plan, no filed route, filed route not trimmed, on final for a runway that is not its destination, aligned with final but off the glidepath, and over the threshold / landing.

Edit those aircraft in the scenario file (or add presets) before using it for training. The terminal reports `Exported <n> aircraft to <path> (<k> need review). Weather is not included.`

![The Exported Scenario — Needs Review window listing a flagged aircraft (N111XX, no flight plan) with Copy and Close buttons](docs/user-guide/img/export-room-scenario.png)

### ASDE-X / SAID drawn geometry

Areas and text a controller draws on CRC's ASDE-X or SAAB SAID surface display — restricted areas, closed areas, labels, and the numbered SETs they can be toggled with — are **kept by the server**. They survive a scenario reload, a server restart, and carry into every later room, so geometry like SFO's 28L/28R final-approach centerlines only has to be drawn once.

Some ARTCCs ship geometry with YAAT itself; a room starts with whatever its facility has. SFO comes with extended centerlines marked at each mile for 28L/28R, 10L/10R, and 19L, each filed into its own set (`28FINAL`, `10FINAL`, `19FINAL`) so you can show just the flow in use. Those lines are the *visual*-approach reference: an aircraft flying the LDA PRM 28L during simultaneous offset operations is on an offset course and will look misaligned against them until the visual segment.

Two mentor/instructor actions under the **Tools** menu manage it:

- **Export ASDE-X / SAID temp data…** — pick a folder and YAAT writes one `{FACILITY}.json` per facility, in the format the project ships geometry in. Draw something worth keeping, export it, and send it in so every install gets it.
- **Reset ASDE-X / SAID temp data to defaults…** — deletes every area, label and SET drawn on this room's surface displays, and the copy the server keeps for new rooms, and puts each facility back on the geometry shipped with the project. Other rooms keep their drawings. It cannot be undone — but it is the only way to undo a bad draw or bring back something that was deleted.

### Traffic Feed

Every room's traffic is also served as a JSON feed in the shape of the public VATSIM datafeed, so a tool built to read VATSIM traffic (vTBFM, for one) can watch a YAAT room instead.

While you are connected and in a room, **Tools → Copy traffic feed URL** puts that room's feed address on the clipboard; the status line confirms **Traffic feed URL copied**, or says **Could not copy the traffic feed URL:** and why. The item is greyed out until you are connected and in a room. Point the other tool's datafeed setting at the URL.

The feed lists every aircraft in the room, ground and air, and its timestamp is the room's simulation time, not the real clock: it holds still while the room is paused and follows the sim rate and rewinds. A room with no scenario loaded has no simulation time, so the feed answers 503 until one loads (vTBFM idles until it sees a valid timestamp). The feed needs no login, so anyone holding the URL can read that room's traffic while the room exists; the room id in the URL is the only secret.

### Live Traffic

![Radar with four live-traffic shadows (dashed targets) among the scenario aircraft and the LIVE indicator in the status bar](docs/user-guide/img/live-traffic.png)

On servers that carry a live-traffic (FAA SWIM) feed, Session settings (⚙) offers **Live traffic (SWIM)**. With it on, the real aircraft inside your room's airspace — the tower's or TRACON's airports and Class B/C, or the center's boundary — appear as **shadow targets**: they follow the feed sweep by sweep and dead-reckon between sweeps, exactly where the aircraft is right now.

- **Starting a live session** — you don't need a scenario. **Scenario > Start live session…**

  (mentors, training staff and instructors, on a server with the feed) opens a picker of your own ARTCC, or of another you have been granted ([Visiting another ARTCC](#visiting-another-artcc)) in its **ARTCC** selector: choose the facility and the position you'll work on the left, the room's **primary airport** below (it sets the Ground view, surface traffic, flight strips and the radar centre: a tower offers itself, a TRACON the airports it controls with its primary pre-selected, a center every airport in the ARTCC with its main TRACON's primary pre-selected; your last choice is remembered) and an optional altitude ceiling.

  **Start** opens the room at that position with no authored traffic: the radar centres on the airport, the ground layout loads, live traffic is on, the clock runs, and the current live weather (METARs and winds) is fetched so the room matches what the real aircraft are flying in. Everything else — assuming aircraft, tracking, strips, recordings — works as in a scenario.
- **Live, paused, playback** — a live session's badge at the right of the timeline reads `LIVE` while the room follows real time, `PAUSED` while paused (the shadows freeze while the real aircraft fly on without you), and `PLAYBACK` after you rewind (the room's own recording plays back; real traffic replays exactly as it was seen). A red `LIVE · feed lost` means the server has lost the feed.

  **Go live** (shown while paused or in playback) drops back into real time at once, and when a playback reaches the end of the tape a live session simply runs on into live traffic instead of pausing. Pausing works like a DVR on servers that keep a feed log: when you resume, the room **continues from the moment you paused**, behind real time — the badge reads `LIVE −02:00` and the terminal says `live traffic continues from 17:42:10Z, behind real time — Go live to rejoin`.

  Click the badge to see how far back the server's feed log reaches (up to about a day), drag the slider or type a UTC time and **Go to** it: every aircraft you had assumed is dropped (it belonged to the time you're leaving), the shadows are re-acquired at the new time, and `PREPARING` shows for a few seconds while the feed is rebuilt.

  **Start live session…** also takes a *Start at (UTC)* time to open a session in the past straight away. At most two rooms can be behind real time at once. **Go live** from anywhere drops back to now: every shadow is re-acquired where the aircraft really are and the terminal says how far real traffic moved on. On a server without a feed log, resuming rejoins real time the same way.

- **How they look** — on the radar a shadow's position symbol is drawn **dashed** instead of solid; on the Ground view its silhouette is an outline instead of a filled shape. The datablock is a normal datablock, and the Info column reads `LIVE`.

  When the feed has not said whether a shadow is VFR or IFR, its Rules column reads `UNK`; otherwise it shows the feed's VFR or IFR even when no other flight-plan data came with it. Until someone takes it, a shadow with unknown rules, or with no flight plan on a code other than a VFR code (1200, 1202, 1203, 1255, 1277), is drawn **unlinked**: a STARS Limited block (beacon code, altitude, ident) or an ERAM beacon block, with no flight-plan fields, no VFR or IFR marker, no reported-versus-assigned code line and no MVA tint.

  It raises no MSAW and no STARS conflict alert; on an ERAM scope it can still alert against a tracked simulated aircraft as a Mode C intruder while nobody owns it. Once you own it, it draws like any owned track. When the feed misses its sweeps the shadow **coasts**: it keeps moving on its last vector at half brightness and the Info column reads `LIVE CST`; a shadow that stays stale, leaves the airspace, or is dropped by the feed disappears. A shadow from any feed, ASDE-X included, coasts after 45 seconds without an update.

  Live shadows count in the landing, option and line-up-and-wait runway warnings and the on-final advisory like any aircraft; a coasting one stays in them, marked `[coasting]`, until it goes stale.
- **Real-world controllers** — shadows show up *tracked by the real world*: the datablock carries the actual controlling sector from the feed (TRACON positions, center sectors), pending handoffs play out as the real controllers pass the aircraft, and the controller list fills with the facility's positions marked "Real World".

  Your own **track actions win silently**: TRACK takes the target from the feed (DROP gives it back), ASSUME takes the whole aircraft — you're one controller among many, the rest just happen to be real.

  Shadows also carry the real controllers' **scratchpads, leader-line directions, assigned beacon codes and point-outs**: the datablock shows the pads and leader line the real facility set, the flight plan carries the real assigned squawk (so a mismatch with what's being squawked shows just like on your own traffic), and a real ERAM point-out lights up on the target it was pointed to.

  Everything updates as the real controllers work the flight, and your own TRACK freezes it all for you to edit (DROP hands it back to the feed).
- **Any command takes the aircraft** — a shadow is somebody else's aircraft until you speak to it. The first heading, altitude, speed or clearance you issue to an airborne shadow assumes it first and then applies (`FH 070` to `UAL123` answers `UAL123 assumed — Fly heading 070`), exactly as if you had typed `ASSUME UAL123` before it.

  A `SAY` query alone does not assume — it is refused (`ASSUME UAL123 first — live traffic is not controllable`) because a question must not take control of a real aircraft; so is any command to a surface shadow, and anything a scenario preset or an AI controller sends.

  Track and coordination commands work as on any target without assuming; `DEL` hides that shadow for the rest of the session. The right-click menus work the same way: an airborne shadow's menu offers **Assume control** and **Assume and track** at the top, then the same headings, altitudes, speeds, clearances, squawk, track, coordination and **Warp** items a simulated aircraft gets, and picking one assumes the shadow before applying it.

  The pilot-query items (**Ask pilot**) and **Edit flight plan** are left out until you assume it. A surface shadow's menu keeps only the Track submenu, Coordination, display items and **Delete**.
- **Assume control** — right-click an *airborne* shadow and pick **Assume control** (or type `ASSUME UAL123`) to turn it into a simulated aircraft in place: it keeps its position, altitude, speed, heading, squawk and flight plan, and from then on flies its route and takes every command. **Assume and track** does the same and then tracks it. Surface shadows (ASDE-X targets on the ground) cannot be assumed.

  An aircraft whose rules were unknown is seeded VFR below FL180 and IFR at or above it (Class A), and the terminal shows an amber note, "Flight rules were unknown from the feed; seeded VFR" (or "seeded IFR (Class A)").

  Assumed by mistake?

  Right-click the aircraft and pick **Release to live feed** (directly above **Delete**; on the radar it is under **Sim Control**), or type `UNASSUME UAL123`: it removes the simulated aircraft and releases the callsign to the feed — if the feed still tracks the real aircraft, its shadow reappears on the next update where the aircraft really is (if the feed has since dropped it, nothing comes back: the aircraft is simply gone).

  `UNASSUME` is refused for an aircraft that is still a shadow or was never live traffic. Neither `ASSUME` nor `UNASSUME` can be chained with other commands.
- **Assume many at once** — **Assume live traffic…** in Session settings ⚙ (shown while live traffic is on) assumes every airborne live aircraft, or those within a radius of an airport, fix or FRD (the centre starts at your primary airport), optionally only VFR or only IFR (an aircraft whose rules are unknown is in neither).

  Aircraft on the ground and coasting shadows are skipped, and the terminal sums it up: `Assumed 7 of 10 live-traffic shadows (2 on the ground, 1 coasting)`. To take a hand-picked set instead, select the rows in the Aircraft list and right-click **Assume selected live traffic**. Each aircraft is assumed exactly as a typed `ASSUME` would, so `UNASSUME` and `DEL` work on them as usual — assume everything, then delete what you don't want.
- **Altitude ceiling** — **Live traffic ceiling** next to the toggle caps which aircraft are mirrored (0 = automatic: the tower cab's visibility ceiling, 15,000 ft for a TRACON, the center's boundary for a center room).
- **Traffic filters** — the picker's **Filters** tab (and, mid-session, **Live traffic filters…** in Session settings ⚙) narrows which real aircraft the room shadows, in three ways.

  The first is **VFR only / IFR only / both** (a target with no flight plan counts as VFR when it squawks a VFR conspicuity code like 1200; one on a discrete code with no plan, or with a plan whose rules the feed has not given, is *unknown* — often VFR flight following — and only appears under "both").

  The second keeps only aircraft whose **flight plan names one of a list of airports** (as departure, destination, or either — FAA and ICAO forms both match, and a toggle decides whether aircraft with no flight plan still appear).

  The third keeps aircraft **only within a radius** of an airport, fix, or fix-radial-distance (e.g. `OAK090010`), which *replaces* the room's normal lateral scope so you can watch a corner post or a satellite field the facility geometry wouldn't cover (the ceiling still applies).

  Tightening a filter removes the now-excluded shadows at once; loosening one lets them reappear on their next update. Filter changes apply to every RPO in the room and are remembered with your last live-session choice.
- **Aircraft list** — right-click the `LIVE · …` indicator in the status bar to choose whether the list shows everything, hides live traffic, or shows only live traffic; the choice is remembered.
- **Status bar** — while the toggle is on, the bottom-right of the window shows the feed's health for your room: `LIVE · 42 tracks · 3 s` (tracks currently mirrored and the age of the feed's last message), `LIVE · disconnected` while the server has lost the feed, or `LIVE · not configured`.
- **Real time only** — the sim-rate picker is locked at 1× while live traffic is on, and the toggle is refused while the session is warped.
- **Recordings and rewinding** — shadows are recorded sweep by sweep, so a saved recording or a bug bundle replays them exactly as you saw them, and rewinding keeps them in step.
- **Privacy** — aircraft on the FAA's LADD (Limiting Aircraft Data Displayed) list are never shown.

---

## Multi-User Features

### Aircraft Assignments

When multiple instructors/RPOs are in the same room, aircraft can be assigned to specific members for sole control.

**Context menu:** Right-click an aircraft in the Aircraft list, Ground view, or Radar:
- **Assign self as RPO** — assign the aircraft to yourself
- **Unassign self as RPO** — unassign the aircraft
- **Assign RPO > [initials]** — assign to another room member
- **Unassign RPO** — remove any assignment

The items act on the aircraft you right-clicked.

**Keybind:** Press **Ctrl+T** (configurable) with an aircraft selected to assign yourself as its RPO at once, from any YAAT window including a popped-out Radar, terminal or aircraft list. With no aircraft selected the key does nothing.

**Terminal commands:**
- `TAKE` — assign the selected aircraft to yourself
- `GIVE XX` — assign to the member with initials XX
- `GIVEUP` — unassign the selected aircraft

All three support callsign prefix: `AAL123 TAKE`, `AAL123 GIVE AB`, `AAL123 GIVEUP`.

**Enforcement:** Once any assignment exists in the room, commands to aircraft assigned to someone else are rejected. The error shows who the aircraft is assigned to.

**Override:** Prefix your command with `** ` (double asterisk + space) to bypass the assignment check.

**Visual indicators:**
- The **RPO** column shows assigned controller initials
- The radar datablock shows `[INITIALS]` on line 3
- Optional color tint: in **Settings › Radar**, enable **Tint my assigned aircraft** (default green `#00FF00`); **Tint unassigned aircraft** colours aircraft with no RPO, and **Tint aircraft assigned to other RPOs** (default orange `#FFA500`) colours those held by someone else

Assignments are cleared when a member leaves (the other RPOs' lists and tints update at once), an aircraft is deleted, or the scenario is unloaded.

### Visiting another ARTCC

You load scenarios of your home ARTCC, which YAAT resolves from your VATSIM/VATUSA profile. A visiting controller whom another facility's Training Administrator has approved to mentor there can ask the server operator for access to that ARTCC's scenarios as well. Honolulu (HCF) controllers get Guam (ZUA) this way without asking.

Once granted, **Scenario > Load scenario…** shows an **ARTCC** selector: pick whose scenarios to list. **Scenario > Start live session…** has the same selector, for the ARTCC whose positions to choose from. Without a grant there is no selector and nothing changes. A grant only widens which scenarios you can load; whether you can run sessions at all still comes from your VATUSA mentor or facility training staff role (FE, TA, ATM or DATM) at your home facility, or your instructor rating.

A room belongs to no ARTCC: it works in the ARTCC of the scenario it is running, and in its creator's home ARTCC until one is loaded. Joining a room of another facility never changes what you may load: the scenario list and **Start live session…** offer only your own ARTCC and those you have been granted. The weather, video maps and CRC alias file follow the loaded scenario's ARTCC, and your own while none is loaded. The weather radar picture follows it too, a few seconds after a load when the server has no recent picture of that ARTCC.

The room list shows only the rooms of your own ARTCC and of any ARTCC you have been granted, plus any room you are already in; rooms of other facilities are not listed. Each room is labelled with its scenario's ARTCC, or its creator's while no scenario is loaded, and once you have joined, the room's title follows that label: it changes when a scenario, a recording or a live session is loaded into the room, by you or another member, and when the scenario is unloaded.

Joining is still never restricted by ARTCC: a room you cannot see in the list can be joined by its id or an invite, and a mentor's pull works as before. As a visitor you can join another facility's room (mentors, training staff and instructors) or be pulled into one from the lobby (everyone else) exactly as at home, whether or not you hold a grant there — you just can't load that ARTCC's catalog scenarios yourself; the room's host does.

### Room Members

Open **Room > Members...** for one window that shows everyone in the current training room and everyone available to pull into it. It has four sections:

- **Members** — everyone connected to the room over YAAT: instructors, any RPOs you've pulled in, and any [vStrips](#flight-strips) or [vTDLS](#vtdls) browser tabs, plus any [Tower Cab 3D](#tower-cab-3d) viewer. Each row shows initials (the CID when Tower Cab 3D's user has no YAAT connection in the room), a badge naming which app that connection is running (**YAAT Client**, **Flight Strips**, **vTDLS**, **Tower Cab 3D**), CID, ARTCC, and the time it joined.

  Click **Kick** to remove. A kick on any row removes the whole person from the room: their desktop client, [vStrips](#flight-strips) and [vTDLS](#vtdls) tabs, CRC clients and Tower Cab 3D viewer all leave it, and that CID cannot rejoin until an instructor pulls it back in, which holds across a [planned server restart](#planned-server-maintenance). Kicking yourself or the room's creator does nothing. The list reads "No members in room" when empty.
- **CRC students** — CRC clients bound to the room (display name, position, active status). Click **Kick** to remove (they return to the lobby, and their CRC shows a server message: "You were kicked from this room. Wait for an instructor to pull you back in."). Like any kick it removes everything of that CID from the room and keeps it out until pulled back in; **Pull** from the **YAAT lobby** or **CRC lobby** lifts the ban. Only instructors and mentors can kick or pull.
- **YAAT lobby** — every signed-in controller connected with the main client who is not in a room (name, CID, rating), instructors and training staff included and shown as "{Name} (instructor)". Click **Pull** to bring one into your room; they immediately start working the position and their status line reads "Pulled into {room} by {your initials}" (a restored or sibling-connection auto-join reads "Joined {room}"), and a pulled instructor keeps their normal instructor powers. A refused pull reads "Could not pull {name}: {reason}", where the reason is "you are not in a room", "they are not connected to the lobby" or "they are already in a room".
- **CRC lobby** — CRC clients not in any room (display name, ARTCC, position). Click **Pull** to bring one into your room.

**Notes:**
- A CRC client whose CID matches a YAAT client already in a room is bound to that room automatically.
- If all YAAT clients leave a room, its CRC clients return to the lobby.
- The window updates in real time as people join, leave, or connect; use **Refresh** to re-fetch on demand.
- One person can appear more than once. Opening vStrips or vTDLS in a browser joins the room as its own connection, so a controller running the desktop client alongside a strips tab shows as two members with the same initials — the badge is what tells them apart, and the room's member count on the room list counts both.

  A Tower Cab 3D viewer is listed too, but it never counts as an attendee or opens a position. The terminal shows `<initials> joined the room (Tower Cab 3D)` and `<initials> left the room (Tower Cab 3D)` when one attaches or detaches; a kick is announced once, as `<initials> was kicked from the room`.
- A room whose only remaining members are vStrips/vTDLS tabs, with no CRC student connected, **pauses automatically** — nobody left can work the traffic. It stays paused until someone resumes it, the same as a room everyone has left. If no YAAT or CRC client returns within 5 minutes the room is retired and the tabs are told `Session retired: no YAAT or CRC client was connected for 5 minutes.`; a YAAT client joining or a CRC client connecting in that time keeps it.

### Controllers

The **Controllers** tab in the main window lists the controllers in the current room in CRC's style, so you don't have to open CRC just to check who's covering what frequency. It combines live CRC-connected controllers with the scenario's auto-connect ATC positions. Pop it out into its own window via **View > Windows > Controllers** (**Ctrl+Shift+C**).

Controllers are grouped by facility (the header shows the facility id and name). Each row shows:

- the **handoff/sector ID** (e.g. `4U`),
- the **position name** (matching CRC — the position name, not the callsign), and
- the **frequency**, right-aligned (e.g. `135.100`).

Inactive/standby positions are dimmed. Hover a row to see the callsign and controller name (scenario positions are marked). The list refreshes automatically when controllers connect or disconnect and when a scenario is loaded or unloaded; use **Refresh** to re-fetch on demand.

---

## Connecting CRC for Students

[CRC](#glossary) (Consolidated Radar Client) is the VATSIM radar client that students use to work scopes. Connecting CRC to your YAAT server lets students see and interact with the simulated traffic you're controlling. This section is for **mentors/instructors** setting up CRC for their students.

### Option A: Setup Script (Recommended)

The YAAT repo includes a PowerShell script that configures CRC automatically:

```powershell
cd path/to/yaat
.\Setup-CrcEnvironment.ps1
```

This finds the student's CRC installation via the registry and creates or updates its `DevEnvironments.json` with one entry:

- **YAAT1** → `https://yaat1.leftos.dev` (hosted server)

If you host a YAAT server yourself, name it and point CRC at it with the `-Servers` parameter:

```powershell
.\Setup-CrcEnvironment.ps1 -Servers @(@{Name="YAAT Local";Url="http://localhost:5000"})
```

### Option B: Manual Configuration

If the student doesn't have the YAAT repo, or is on macOS/Linux:

1. Find the CRC installation folder (check `HKCU:\Software\CRC\Install_Dir` in the registry, or look in `%LOCALAPPDATA%\Programs\crc`)
2. Create or edit `DevEnvironments.json` in that folder:

```json
[
  {
    "name": "YAAT1",
    "clientHubUrl": "https://yaat1.leftos.dev/hubs/client",
    "apiBaseUrl": "https://yaat1.leftos.dev",
    "isDisabled": false,
    "isSweatbox": false
  }
]
```

For a server you host yourself, add a second object with your own name and base URL (`clientHubUrl` is the base URL plus `/hubs/client`).

### How Students Connect

Once CRC is configured:

1. Have the student restart CRC (it reads `DevEnvironments.json` on startup)
2. In CRC's environment selector, the student chooses **YAAT1** (or the entry for your own server)

   ![CRC's Connect to VATSIM dialog with the Environment list open and YAAT1 selected](docs/user-guide/img/crc-environment-selector.png)

3. The student connects with their VATSIM credentials
4. In YAAT, open **Room > Members...** and click **Pull** next to the student in the **CRC lobby** to bring them into your room — they immediately start seeing your room's traffic

If the student's VATSIM CID matches a YAAT client in the room, they're pulled in automatically.

### Tower Cab 3D

Tower Cab 3D, the 3D tower view, can join a student's CRC session on a YAAT server and show the Tower Cab traffic, as it does on vNAS. It needs a Tower Cab 3D version that lists the YAAT environments.

1. The student connects CRC to the room first, as above
2. In Tower Cab 3D's vNAS environment picker, the student chooses **YAAT1** (or **YAAT Local**, offered when a YAAT server runs on the same computer)
3. The student signs in with VATSIM; Tower Cab 3D joins the CRC session open under the same CID and shows its Tower Cab traffic

Tower Cab 3D also works without CRC. Signed in under a CID that has joined a room (through YAAT, vStrips, vTDLS or CRC), it joins the room that CID joined most recently and shows up in **Room > Members...** (see [Room Members](#room-members)). It follows the CID if it joins another room, and is told when the CID leaves the room, the room closes, or you kick its CID, which also keeps it out of that room until you pull the CID back in.

---

## Customization

### Autocomplete

As you type in the command bar, a popup appears with matching suggestions:

- **Command verbs** — matching verbs with syntax hints (e.g., `FH  Fly Heading {270}`)
- **Callsigns** — aircraft whose callsign contains the whole word the cursor is in (so typing `ASA` in front of `1225` offers only `ASA1225`), showing type and route
- **Command arguments** — context-specific options after typing a verb:
  - **CTO modifiers** — direction and traffic pattern modifiers for cleared-for-takeoff (IFR: heading only; VFR: all modifiers including pattern, on-course, direct-to)
  - **Runway designators** — for ELD, ERD, EF, CROSS, CLAND, LAHSO, CVA
  - **Fix names** — for DCT, DCTF, HFIX, CFIX, DEPART, AT conditions
  - **Parking spots** — for the ADD command's `@` position, offering the primary airport's parking/helipad/spot names
  - **Taxi destinations** — typing `@` in a `TAXI` or `PUSH` clearance offers the loaded airport's parking and helipad stands (`@B27`); typing `$` offers its taxi spots (`$S7`). Right after `TAXI ` or `RTAXI ` the popup lists the taxiway names and then the forms that need no route, `RWY`, `@` and `$`; `HS`, `CROSS`, `NODEL` and `EXP` appear once you have typed a route token
  - **FRD preview** — typing a fix/radial/distance after ADD's `@` (e.g. a pasted Copy FRD string) shows a live breakdown — anchor fix, radial, distance — flags an unknown fix or out-of-range radial, and reminds you of the required altitude
- **Macros** (yellow) — when typing `!`, matching macro names with parameter hints

Once you've typed part of a value, the top match is highlighted automatically — pressing **Tab** (or **Enter**, with the auto-expand setting on) inserts it. At an empty insertion point (e.g. after `EXT` + space) nothing is pre-highlighted, so Enter sends the command as typed.

Suggestions are context-aware: after `;` or `,` separators, suggestions reset. When the input starts with a callsign, suggestions use that aircraft's data (route fixes, flight rules). Autocomplete and signature help are turned off entirely when the line is a [chat message](#chat-messages) (it starts with `'`, `/`, or `>`), so chat text that happens to read like a command never pops a suggestion popup.

#### Fix Suggestion Priority

Fix suggestions use two tiers:

1. **Route fixes** (teal) — fixes from the target aircraft's flight plan (departure, destination, route, expanded SIDs/STARs)
2. **Navdata fixes** (white) — all other matching fixes

Route fixes always appear first.

### Macros

Macros let you define reusable command shortcuts. A macro maps a `!NAME` to a command expansion.

#### Defining Macros

Open **Settings › Macros** to create, edit, and manage macros. Each macro has a **Name** (e.g., `BAYTOUR`, `HC`) and an **Expansion** (the commands to expand to).

**Worked example — a one-key OAK terminal taxi route:**

1. Open **Tools > Settings** and click **Macros** in the sidebar.
2. Click **Add macro**. A new row appears.
3. Set **Name** to `OAK30TRM` and **Expansion** to `TAXI W V T`.
4. Press **OK** to save the macro and close Settings.
5. Select an aircraft on the OAK ramp, then type `!OAK30TRM` and press Enter — the aircraft is cleared to taxi via W, V, T.

Macros are well suited to multi-step procedures that you want to invoke as a single token. Use favorites (below) for one-click presets that don't require typing; a favorite can still ask for a value through [fields](#favorite-fields).

#### Parameters

| Style | Expansion | Invocation | Result |
|-------|-----------|------------|--------|
| Positional | `FH &1, CM &2` | `!HC 270 5000` | `FH 270, CM 5000` |
| Named | `FH &hdg, CM &alt` | `!FC 270 5000` | `FH 270, CM 5000` |

Named parameters serve as documentation — the autocomplete popup shows `!FC &hdg &alt`. Arguments are always supplied positionally.

#### Route-fix aliases

Some `&` names are not parameters: they stand for an aircraft's route fixes, so one macro, favorite or typed line works on any aircraft. Upper or lower case both work.

| Alias | Stands for |
|-------|------------|
| `&rte1`, `&rte2`, … | The filed route's first, second, … fix |
| `&rte` | The whole filed route, airways, SID and STAR expanded; a STAR that splits follows the branch of the expected approach, which adds its own fixes |
| `&nav1`, `&nav2` | The next fix the aircraft flies to, and the one after |
| `&nav` | The rest of the route the aircraft is flying now |

For example, `DCT &nav2` sends the aircraft direct to the fix after the one it is flying to, and `!SKIP` with the expansion `DCT &rte3` does the same for the third filed fix.

The aliases work in typed commands, macros, favorites, custom quick commands, the menu's Command popup, every aircraft-menu row that takes typed text (takeoff Direct and Custom, Custom taxi, Say, Note, scratchpad) and the Ground view's Taxi command box. A global command reads them from the selected aircraft, and a solo session's plain-language line from the aircraft the line names.

A part of a line is the text between two semicolons. Only the first part can act at once, and only with no `WAIT` and no condition; every other part waits, even when the first one finishes at once. `&rte` and `&rteN` are always picked when the line is sent.

`&nav` and `&navN` in a part that acts at once are picked when the line is sent too; in a part that waits they are picked when that part runs, from the route the aircraft is flying then, so `WAIT 60 DCT &nav2` names the second fix ahead after the 60 seconds. A fix inside a condition or a `WAIT` (`AT &nav2 SPD 180`) is picked when the line is sent, because the condition needs its place to watch for.

`AT SUNOL DCT &nav1` never names SUNOL, the fix the part waited for, but the one after it. In a `SAY` the alias waits when the `SAY` waits. Strip, track and coordination commands act at once, so their aliases are picked when the line is sent.

`&nav` and `&navN` in a takeoff clearance (`CTO DCT &nav2`, `CTOPP`, `CTOMLT`, `CTOMRT`, `CTORH`, in any part of the line) name the filed route's fixes, as `&rte` and `&rteN` do, and are picked when the line is sent, because no route is flown before takeoff. In a hold, `&nav` names the holding fix while the aircraft flies to it, and nothing while it is outbound or in the turns.

A part behind a direct (`DCT`, `DCTF`, `TLDCT`, `TRDCT`, `ADCT`, `ADCTF`) or a `CFIX` starts when the aircraft reaches the last fix you typed, with the rest of its route still ahead, so `DCT SUNOL; CM 100` climbs at SUNOL. A fix taken off the route before the aircraft flew it (a `DEPART` from an earlier fix, a runway change) is never reached: what waits behind the direct is dropped with a `queue cleared by` warning.

An alias picked when the line is sent that has nothing to name refuses the whole line and sends nothing, and the status line says why: `&nav1: N456 is not flying a route`, `&rte7: SWA12's filed route has 5 fixes`, `&rte: no aircraft selected` or `&nav0: fixes count from 1`.

A takeoff clearance names the filed route, so `&nav9` there reads `&nav9: UAL123's filed route has 8 fixes`, and a solo plain-language line that loses its alias on the way to a command reads `&nav1: not understood in this line`.

A part that waits and finds nothing to name when it runs is dropped whole, its comma siblings with it, and the parts behind it still run. The terminal shows one warning, such as `SWA100 dropped DCT &NAV2, SPD 210 (&NAV2: SWA100 is not flying a route)`. A part that waits shows the alias as typed in the pending list and in replies; once it runs, `[Deferred] WAIT expired` and the other messages about it name the fix it picked.

The pilot's readback leaves out only the command whose fix is not picked yet: an altitude or speed beside it and the part's condition are read back as usual. A scenario preset may not hold `&nav`.

A macro that declares a parameter named `rte` or `nav` uses it as a parameter inside that macro. `&rtefoo` and `&alt` stay ordinary names. The Quick Commands editor and the macro test box accept the aliases, and the test box shows each as typed.

#### Usage

Type `!` followed by the macro name:

- `!BAYTOUR` → `DCT VPCOL VPCHA VPMID`
- `!HC 270 5000` → `FH 270, CM 5000`
- `!HC 270 5000; DCT SUNOL` → macro + compound: `FH 270, CM 5000; DCT SUNOL`

Macros work anywhere in a compound command. Command history records the original macro text, not the expansion.

#### Import / Export

**Settings › Macros** has **Import…**, **Export…** and **Export selected…** (available once you select rows). Each opens the [Import / Export](#importing-and-exporting-settings) window with Macros ticked; **Export selected…** exports only the selected macros. A macro file is a `.yaat-macros.json`. On import, a macro whose name you already have is listed with **Skip**, **Overwrite** or **Rename**, and the import waits for **Apply** or **OK** in Settings.

### CRC Aliases

If you have CRC installed, YAAT reads your existing alias files and runs `.NAME` commands the way CRC does — so `.C172`, `.FbC`, `.PRC`, or your ARTCC's reference shortcuts work without re-authoring anything.

YAAT reads the same two files CRC does, in the same order: your ARTCC's file (`ZOA.txt`, `ZLA.txt`, …) and then `MyAliases.txt`, so a personal alias overrides an ARTCC one of the same name. Other `.txt` files in the folder are ignored, exactly as in CRC. Alias names are case-insensitive, and an alias body can reference other aliases.

#### Supported commands

| Alias expands to | Behavior |
|------------------|----------|
| `.echo <text>` | Prints to the terminal. `\n`, `\s`, and `\t` produce line breaks, spaces, and indents, so multi-line reference cards render properly. |
| `.ff` / `.marker` / `.markers` / `.nomarkers` | Toggles [radar markers](#radar-markers) — the same handler as YAAT's own commands, so FRD markers work too. |
| `.openurl <url>` | Opens the URL in your browser. |

Anything else — `.am`, `.msg`, `.autotrack`, `.wallop`, or an alias that expands to a plain radio transmission — reports that it isn't supported rather than failing silently. These depend on a live VATSIM network connection or a flight-plan route amendment that YAAT doesn't have.

Aliases that use `$dep`, `$arr`, `$route`, `$fullroute`, or `$urlescape(…)` resolve against the **selected** aircraft; with none selected they resolve to `----`. Positional `$1`, `$2`, … take the words you type after the alias name (`.CH KOAK`).

#### Usage

- `.C172` → prints that type's designator/RECAT/engine summary
- `.ctrfix` → pins the whole center fix list on the radar; run it again to clear
- `.REF` → opens your ARTCC's reference site
- `CRC .FF …` → the `CRC` prefix forces alias resolution, reaching an alias that a YAAT built-in command would otherwise shadow
- `.reloadaliases` → re-reads the files after you edit them in CRC; when two loads overlap (a reload while the startup load is still running), only the last one started replaces the whole table and the earlier one prints nothing

YAAT's own dot commands win on a name collision; the load message in the terminal names any alias that got shadowed. Set a custom folder in **Settings › Macros › CRC aliases** if your CRC install isn't in the default location.

### Favorite commands

The favorites bar sits below the command input and provides quick-access buttons for frequently used commands.

![Favorites bar](docs/user-guide/img/favorites-bar.png)

- **Click** a favorite to execute immediately. If text is in the command input (e.g., a callsign), the favorite command is appended. A favorite with [fields](#favorite-fields) is loaded into the command box instead.
- **Ctrl+Click** a favorite to append its command text without sending (joined with `,`). On a favorite with fields it also selects the first field.
- **Right-click** a favorite to edit its label, command text, ground override, category, which sets it's in, button colors, button height, whether it shows on the bar (**Show on bar**), or delete it.

  An open edit (or add) flyout stays open when the bar refreshes underneath it, for example when the selected aircraft is deleted or you pick another aircraft; the refresh happens once you close it. The category list offers **All** besides the four tabs: an **All** favorite shows on every tab of the panel.
- **Show on bar** — each favorite can be shown on the bar or kept to the pop-out panel only: untick **Show on bar** in its right-click edit menu, or its **Bar** checkbox in the **Favorites Editor**. The panel always shows every favorite, and existing favorites stay on the bar until you untick one.
- Click **+** to add a new favorite.
- **View > Bars > Favorites bar** (**Ctrl+Shift+F**) hides or shows the bar (in the main window, or in the Terminal window when the Terminal is popped out). The pop-out panel keeps working while the bar is hidden. The setting is remembered across sessions and captured by layouts.
- Click **Panel** or use **View > Bars > Favorites panel…** for a larger pop-out panel with **Air**, **Ground**, **Vehicle**, and **Airport** tabs. The panel follows your selection: picking an aircraft on the ground opens the **Ground** tab and an airborne one the **Air** tab (**Vehicle** and **Airport** are only ever chosen by hand, and a tab you click stays until the next selection).

  Buttons fill the grid edge to edge from the top-left, and the tallest favorite's height sets the row height for its tab. The panel's status bar shows which aircraft a favorite will act on (your current selection) and the result of your last click. Because favorites act on the selected aircraft, select one in the main window first; the panel floats freely, so you can bring the main window forward to change your selection.
- In the pop-out panel, set **Columns** for a fixed grid, click **Several blanks** to add a screenful of blank slots to the active tab, then right-click each slot to fill in its label and command. Click **Blank** for a single extra slot: with one set visible it goes to that set; with several visible, an **Add Blank** flyout asks which set or sets (tick one or more in its **Sets** list, then **Add**; **Add** stays disabled until one is ticked, **Cancel** closes it); with none visible it goes to Global, and Global is shown. Visible airport and scenario sets count. **Several blanks** and **+** pre-check the sole visible set in their **Sets** list, nothing when several are visible (the add stays disabled until you tick one), and Global when none is.

  Blank slots reserve button-sized space so you can line up commands in predictable positions; click-hold-drag favorites or blank slots to rearrange them, or right-click to move left/right, insert blanks before/after, change category/sets/height, or delete.

  The right-click menu also has **Cut**, **Copy** and **Paste** (in that row). **Copy** holds that button; **Paste** on another button replaces that button with a copy of it, in the same place in that button's set (any set, in the bar or the pop-out panel); **Paste** on a blank slot fills the slot. The copy is a separate button with the same label, commands and colours, and a copied blank slot pastes as a blank slot. It takes the tab and height of the slot you paste on, so the grid keeps its layout; pasted onto an **All** button, it keeps its own tab. Only the set you paste in changes: a blank slot that other sets share stays blank there. A replaced button is not deleted: when no set holds it any more it is listed under **Not in any set** in the Favorites Editor. A replaced blank slot that no other set holds is deleted. Copy remembers the button as it was when you copied it. **Paste** is greyed out until you copy something, and the copied button is forgotten when YAAT closes. There are no keyboard shortcuts for copy and paste.

  **Cut** then **Paste** moves the button itself rather than copying it: the same button lands on the target slot, takes that slot's tab and height (the button is shared, so that shows in every set linking it), and leaves a blank slot of its old size where it was cut from. Other sets that hold the button keep it. Pasting into a set that already holds the button does nothing. A new **Copy** replaces a pending cut, and a cut is cleared after one paste.

  **Empty this button** (on its own row above **Delete** and **Save**; tooltip "Leaves a blank slot of the same size in this set only.") turns the slot into a blank of the same tab and height in this set only. The button stays in its other sets, or shows under **Not in any set** in the Favorites Editor if this was its only set. A blank slot's menu has neither **Cut** nor **Empty this button**.

  A blank slot can be set to **All** too. For an **All** favorite, **Move left/right** and **Blank before/after** act on the tab that was showing when you opened its menu. The same drag and move controls are available from the main favorites bar.
- **Right-click the command input** with text present to choose **Save as favorite…** — the add dialog opens with the command pre-filled, so you only need to type a label.

![Favorites panel](docs/user-guide/img/favorites-panel.png)

Each favorite has a **label** (displayed on the button) and **command text** (the command to execute). A favorite can also have an optional **ground command override**. When the selected aircraft is on the ground, that override is sent instead of the default command.

#### Favorite fields

A favorite's command text may hold the placeholders a [macro](#parameters) takes, `&1` or `&name` (for example `FH &hdg, CM &alt`). Clicking it loads the text into the command box with the first field selected instead of sending it. Type a value, then press **Tab** to go to the next field (after the last it wraps to the first) or **Enter** to jump to a field that is still empty. While a field is still to fill, Tab and Enter accept no suggestion; Enter sends the command once no field is left.

One value fills every field of the same name, and a field left blank comes back as `&name`. **Ctrl+Click** (**Cmd+Click** on a Mac) appends the text as before and selects its first field. Clicking another favorite while a field is empty adds it to the box and sends nothing.

In an aircraft's right-click menu, **Favorite commands**, a favorite with fields selects that aircraft and replaces the command box's text with the favorite's. `$1` is not a field, and an `&` you type by hand is sent as it is. A favorite without fields is sent at once.

A [route-fix alias](#route-fix-aliases) is not a field: a favorite holding only aliases, such as `DCT &nav2`, sends at once.

#### Favorite Sets

Every favorite lives in one or more **sets**, and every container is a set on the same level:

- **Global** — visible everywhere while it is on (the default). Click its row in **Sets** to turn it off, which hides it like an unloaded named set, and click again to turn it back on. Adding a button does not turn a hidden Global back on unless you tick Global; the **Blank** button with no set visible puts the blank in Global and shows it. Ticking Global in a button's sets, **Duplicate** or **Link** into Global in the Favorites Editor, importing a lone favorite, or a Merge import that adds buttons to Global turns Global back on.
- **Airport (XXX)** — one set per airport; visible while that airport is the scenario's primary airport, across all of its scenarios.
- **Scenario (Name)** — one set per scenario; visible only while that scenario is loaded.
- **Named sets** you create (for example "S1 Training") — visible while **loaded**. Click **Sets** (in the favorites bar or the pop-out panel header) to check/uncheck which are loaded, or pick **Manage sets…** to open the **Favorites Editor**.

The bar and panel show each visible set's buttons in one order that you set. The **Sets** button is always on the bar, even with no named sets; its flyout lists, in bar order, **Global**, **Airport (XXX)** (only when that airport has a set), **Scenario** (only when the active scenario has a set), then every named set, loaded or not.

Each row has a check, the label and **▲**/**▼** buttons that move the set earlier or later on the bar (the top row's ▲ and the bottom row's ▼ are disabled); the flyout stays open and redraws as you move. Clicking a named set's row loads or unloads it, and clicking the Global row turns Global on or off; the airport and scenario rows show a dimmed check and do nothing on click. Whether Global is on is saved with your preferences, in layouts and in exported favorites.

The airport and scenario rows are slots: they keep their place when the active airport or scenario changes, and a slot with no set is hidden but keeps its place. A set that is new, duplicated or imported starts last. Until you move anything, the bar shows Global, the active airport, the active scenario, then loaded named sets in the order you loaded them.

A favorite can be in **several sets at once**, and it's the *same* favorite everywhere — edit its label or command from any button and every appearance updates. The add, edit, and batch-add dialogs have a **Sets** checkbox list of all sets; check as many as you want (at least one to save). When editing, the checkboxes show where the favorite currently lives — moving it is unchecking one place and checking another. **Delete** in the edit dialog removes the favorite from *every* set.

Airport sets are useful for airport- or position-specific presets that don't apply elsewhere. For example, while running a FLL departure scenario you can save `T T3 B` as a favorite labeled "T3 B" checked into **Airport (FLL)** — that button appears for other FLL scenarios too, while staying hidden at other airports.

- The **Favorites Editor** lists every set on the left (named sets have a **Loaded** checkbox) plus **Not in any set**, which holds favorites you removed from their last set — nothing is lost until you explicitly delete it.

  The right pane lists the selected set's favorites with multi-select: **Move up/down** reorders within the set, **Link to…** shows the selection in another set as well (the same favorite in both, so an edit changes both), **Duplicate to…** copies it into another set as new favorites (an edit changes only that copy), **Move to…** transfers it, **Remove** takes it out of the current set only, and **Delete** destroys it everywhere.

  Link, Duplicate and Move each open a list of every other set plus **New set…**.

  **Duplicate set...** in the left pane (between **Rename...** and **Delete**) copies the selected set and every favorite in it into a new named set you name (prefilled "Copy of …"); the copy is selected afterwards and is not loaded.
- **Layouts remember which named sets are loaded and their bar order**: saving a layout captures the loaded sets and the order, and applying it loads exactly those sets again in that order (see **Layouts** in the Interface section). A layout also records whether the favorites bar is shown and whether the pop-out Favorites Panel is open, and the panel reopens on the next launch if you left it open.
- On disk, each favorite and each set is its own JSON file under `favorites/` in the YAAT data folder, named after its label (e.g. `FH 270.3f2a9c1b.json`), so they're easy to inspect, back up, or sync.

#### Import / Export

Favorites are shared with the **Import** and **Export** buttons in the pop-out **Favorites Panel** header (open it with **View > Bars > Favorites panel…** or the **Panel** button). Both open the [Import / Export](#importing-and-exporting-settings) window with Favorites ticked, and an import from there applies at once.

- **Export** — **Favorites to export** offers **All sets**, which saves every set and every favorite (including ones not in any set) as a `.yaat-favlibrary.zip`, or one set by name, which saves the set plus one JSON per favorite it references as a `.yaat-favset.zip`.
- **Import** — load either zip, or a single favorite/set `.json` taken from one, as **Merge** or **Replace**. With **Back up all settings first** ticked (the default), every import first saves all your settings, favorites included, to a backup (see [Importing and exporting settings](#importing-and-exporting-settings)).

  Replace deletes every favorite and set you have and imports, loading exactly the sets the library had loaded (or the imported set, for a set export) and restoring the library's bar order. Merge keeps your current bar order and puts new sets last.

  Merge goes by the favorite's id: a favorite you already have is updated in place and new ones are added. A named set with the same name as one of yours, or with the id of one of yours under another name, is listed with **Skip**, **Overwrite** or **Rename**. Airport/Scenario/Global sets merge into your matching containers. A lone favorite json lands in Global so it shows up immediately, turning Global back on if it was off; a Merge that adds buttons to Global turns it on too. A Replace import of a full favorites export also restores whether Global was on.

### Notes

**View > Bars > Notes…** opens a scratch pad for your own notes: one multi-line text area with undo and redo, word wrap, **Ctrl+F** find (regex, match case, whole words) and **Ctrl+H** replace with Replace and Replace All (on macOS **Cmd+F** and **Cmd+Option+F**) (a second click on the menu item brings the window forward). **Stamp**, or **Ctrl+Shift+N** while the window is focused, inserts the sim time and the selected aircraft at the cursor, such as `[75:05 N123AB] `, or `[75:05] ` when no aircraft is selected; with no scenario loaded **Stamp** is disabled. **Copy all** copies the text; **Save as...** writes the notes to a `.txt` file you pick (suggesting `notes.txt`, UTF-8) and leaves the autosave file alone; on Windows **Print** prints the notes through the system print verb; **Clear** asks first, then empties the box (there is no undo).

The text is saved to `%LOCALAPPDATA%/yaat/notes.txt` a second after you stop typing and when the window closes. It survives a restart and loading another scenario, and it is not part of your settings or the Import / Export bundle. A footer under the text counts words and characters as you type, such as "12 words · 64 characters" or "1 word · 1 character". The window's position and size are remembered. If a key you set in **Settings › Keys** is already **Ctrl+Shift+N**, **Ctrl+F** or **Ctrl+H**, Settings names it "Notes stamp", "Notes find" or "Notes replace".

### Command History

The command bar remembers your last 50 commands. Navigate with Up/Down arrows:

- **Up** — recall the previous command
- **Down** — move forward through history (or restore what you were typing)
- **Recall is filtered to the selected aircraft.** With an aircraft selected, Up/Down walk through only the commands you sent to *that* aircraft (plus global commands like `PAUSE`). Deselect (Esc) to recall across all aircraft. This lets you re-run a command on the selected aircraft without the previous callsign getting in the way, and keeps one aircraft's history from cluttering another's.
- If you type something first, only history entries starting with that text are shown
- Commands are stored in uppercase; retyping the same command with different casing updates one history entry
- History is remembered per scenario and persists across restarts

### Settings

![The Settings window on its General section, with the section sidebar on the left](docs/user-guide/img/settings-window.png)

Open **Settings** (via **Tools > Settings**, or **Ctrl+,** from any YAAT window) to configure YAAT. A sidebar on the left lists its sections in six groups: **General** (General, Appearance), **Session** (Scenario defaults, Scenario Editor), **Views** (Radar, Ground, Aircraft list, Strips and vTDLS, Terminal), **Input** (Command input, Command verbs, Macros, Quick commands, Keys), **Voice** (Speech, Audio devices) and **Advanced** (Server admin). Click a section to show its settings.

**Tools > Settings** and **Ctrl+,** open on General. The last item of every Radar, Ground, Aircraft list and Terminal right-click menu, aircraft menus included, **Settings for this view…**, opens on that view's section.

**Speech settings…** in the mic status menu, the blue **Download the speech model in Settings > Speech** link in the status bar (shown only while speech is on and a push-to-talk was refused because the model is not downloaded), the **Voice settings** button on the pilot-voice banner and the **Settings…** button in the Speech Debug window open on Speech. **Live traffic…** in the live-traffic status menu opens Session settings (⚙), since live traffic is set per room.

Settings is modal over every YAAT window, pop-outs included. While it is open the other windows keep their normal look, so the live preview shows true colours, but they ignore clicks, keys and gestures, and clicking one brings Settings to the front. The windows Settings opens itself (Import / Export, file pickers, confirmations) work as usual. When Settings closes, keyboard focus goes back to where it was before Settings opened, or to the command input when that place is gone or was a menu.

The **Search settings** box at the top of the sidebar narrows the sidebar to the sections with a match, each showing how many settings match. Every word you type must match a setting's label, the heading it sits under, its section's name, or one of its search words (for example *font*, *zoom*, *topmost*, *mic*, *PTT*, *hotkey*, *colour*, *delay*, *macro*). Settings hidden at the moment (the admin password while admin mode is off, for example) are left out.

Click a section to open it with its first match highlighted, or press **Enter** to jump to that setting; a match inside a collapsed Speech group opens the group. A setting shared by several views (font sizes, strips and vTDLS zoom, always on top) lives in one section, and the other sections link to it, so searching from either finds it. **Esc** in the box clears the search; with the box empty, **Esc** closes Settings as before.

The buttons along the bottom:

- **OK** saves your changes and closes the window. It is the default button, so Enter presses it.
- **Apply** saves your changes and leaves the window open.
- **Cancel** (or Escape, or closing the window) discards every change you have not applied. Changes you applied stay.
- **Reset section** (bottom-left) puts every setting in the section you are viewing back to its default. The reset is an ordinary change: Apply or OK saves it, Cancel discards it.

  Its tooltip says what it covers where that differs: General keeps your initials, Command verbs puts every command's verbs back to the built-in ones, Macros clears every macro and sets the CRC aliases folder back to auto-detect, Quick commands puts every situation's quick commands back to their defaults, and Speech keeps downloaded models, the GPU runtime, the Piper voice pack and saved recordings.

  Aircraft list and Strips and vTDLS have no settings of their own, so the button is greyed out there.

A few Speech actions happen the moment you click them and are not undone by Cancel: downloading or deleting a speech model, downloading or removing the GPU runtime, **Delete all saved recordings**, and downloading or deleting the Piper voice pack. A note at the top of the Speech page says so. An import made from inside Settings, by contrast, waits for Apply or OK like any other change (see [Importing and exporting settings](#importing-and-exporting-settings)).

Blue links such as **Font sizes → Appearance** or **Always on top → General** jump to the section that holds a related setting. Each view section links to its font size or zoom and to its Always on top checkbox; Ground also links to the speech bubbles and scroll sensitivity on Radar, Keys links to the push-to-talk key on Speech, and Speech links to the microphone on Audio devices.

While the window is open, the aircraft list, terminal and interface font sizes, the Strips and vTDLS zoom, the ground colors and brightness, and the radar tint colors preview in the open views, so you can see them before applying. Cancel puts them back. Everything else takes effect when you press Apply or OK.

#### Importing and exporting settings

![The Import / Export window on its Export tab with nothing ticked, listing the items, what each holds and the file type each exports as](docs/user-guide/img/import-export-hub.png)

The **Import / Export** window saves your settings to a file, to back them up or share them, and loads them from one. It covers seven items: **Preferences** (every Settings section), **Macros**, **Command verbs**, **Favorites**, **Aircraft list columns**, **Layouts** and **Radar pref sets and state**. The last is listed on the Export tab only while the Radar has a saved file, and an older YAAT version skips it.

Open it from **Tools > Import / export…** or **Settings › General › Import / Export…**, which open it on the Export tab with nothing ticked, or from a feature's own buttons, which tick that item: **Import…** / **Export…** in Settings › Command verbs, **Import…** / **Export…** / **Export selected…** in Settings › Macros, **Import** / **Export** in the Favorites Panel header, and **Import...** / **Export...** in the aircraft list's Column Chooser.

- **Export:** tick the items and press **Export…**. Two or more go into one `.yaat-settings.zip`. Exported alone, macros (`.yaat-macros.json`), command verbs (`.yaat-verbs.json`), favorites (`.yaat-favlibrary.zip`) and the column layout (`.yaat-grid-layout.json`) keep their own file type, so older YAAT versions can import them; preferences and layouts always go in a `.yaat-settings.zip`.

  Favorites offer **All sets** (the whole library) or one set by name, which exports as a `.yaat-favset.zip`. **Export selected…** in Settings › Macros exports only the macro rows you selected.
- **Import:** choose a file and the window lists what it holds, with the item you opened it for ticked (every item when you opened it with none). Macros, favorites, layouts and the Radar pref sets and state can **Merge** or **Replace**; preferences, command verbs and the column layout always replace, so their rows have no Merge/Replace choice.

  A line under each item says what the import will do to yours, for example *Adds the file's 6 macros to yours; 2 names clash, listed below.*, *Deletes your 14 macros, then adds the file's 6.*, *Changes only the 3 commands the file lists; every other command keeps its verbs.* or *Sets the 40 settings the file carries; every other setting stays as it is.*

  Under Merge, an entry that clashes with one of yours (a macro or layout of the same name, a favorite set of the same name or id) is listed with **Skip**, **Overwrite** or **Rename**. A command-verbs file changes the verbs of each command it lists and skips any command this version doesn't know. Nothing changes until you press **Import**, and a summary then says what each item did.

  The **Radar pref sets and state** item carries the Radar's pref sets and its saved views, per student position and per scenario. Under Merge, pref sets join yours per facility by name, a clash listed with Skip, Overwrite or Rename, and a saved view replaces your file for that position or scenario; under Replace each file in the bundle replaces your own and the others stay. The summary reads *Radar pref sets and state: 2 added, 1 overwritten, 0 renamed, 0 skipped* (or *replaced with 3*). A file the Radar cannot keep is skipped with its reason, for example *it is not a JSON object* or *it was written by a newer YAAT (version 2)*. If a file cannot be written the import stops there, naming it (*; stopped: '…' could not be written: …*), and the files before it stay imported. After an import an open Radar reloads its own saved view at once; the others only refresh their pref-set list. Opened from inside Settings, it waits for **Apply**, and a refused write then shows *Radar import: …* on the status bar.
- **Back up all settings first:** this checkbox beside **Import** is ticked by default and YAAT remembers your choice. While it is ticked, every import, Merge or Replace, first saves every item (the Scope's files too) as they stand to `backups/settings-backup-<date>-<time>.yaat-settings.zip` in the YAAT data folder (`%LOCALAPPDATA%\yaat`), with `-2`, `-3` added when two backups land in the same second; opened from inside Settings, the backup holds what Settings shows, unapplied edits included.

  There is no file picker. If the backup cannot be made or written, nothing is imported and the window says why. Afterwards the window shows **Backed up all settings to** *file name* with an **Open folder** button that opens the backups folder.

Where an import lands depends on where you opened the window. Opened from inside Settings, the import is a pending change like any other: **Apply** or **OK** saves it and **Cancel** drops it, and an export there saves what Settings shows, unapplied edits included. Opened from the Tools menu or the Favorites Panel, an import applies at once. Opened from the Column Chooser, an imported column layout shows in the chooser (OK applies it, Cancel drops it) and any other item applies at once.

#### General

| Setting | What it does | Default |
|---------|--------------|---------|
| **Initials (2 letters)** | Your operating initials, shown in the terminal panel so other RPOs can see who issued each command. Suggested from your name at sign-in and auto-uppercased; stays editable. **Reset section** keeps them. | *(from your name)* |
| **ARTCC** | Read-only. Filled in automatically from your VATSIM/VATUSA profile (US controllers from VATUSA, everyone else from their VATSIM subdivision) and re-resolves on its own if you transfer facilities. Joining a room of another ARTCC does not change it (see [Visiting another ARTCC](#visiting-another-artcc)). | *(auto)* |
| **Discord → Show the scenario I'm running as my Discord status** | While a scenario is loaded, your Discord profile shows its name, the ARTCC and the airport, with a timer counting from when the scenario started (someone who joins a running room gets the room's elapsed time, not a fresh zero). Nothing is shown when no scenario is loaded, and the room and the other people in it are never shown. Needs the Discord desktop app running on the same computer — without it the setting does nothing. Uncheck it and press **Apply** or **OK** to remove the status straight away. | On |
| **Settings files → Import / Export…** | Opens the [Import / Export](#importing-and-exporting-settings) window with nothing ticked. An import from it waits for **Apply** or **OK**, and **Cancel** drops it. | — |
| **Windows → Bring all windows to front together** | Clicking any YAAT window raises all YAAT windows above other apps, like CRC — no more clicking each window individually after Discord or a browser covered them. Minimized windows stay minimized, and the window you clicked keeps focus. | On |
| **Windows → Always on top** (Main window, Ground view, Radar, Aircraft list, Terminal, Flight strips, Favorites) | Pins that window above all others; the Radar and Ground View settings also apply to their extra windows. Also toggled from the title-bar menu or the Window menu described above. | Off |

Your VATSIM CID, name, and controller rating also come from **VATSIM sign-in** when you connect — they are not entered by hand. See [Signing in with VATSIM](#signing-in-with-vatsim).

#### Appearance

**App theme** — **Dark** (the default), **Light** or **Match system** (follows the operating system's light or dark mode and switches when it does). Picking one shows it at once across YAAT; **Cancel** puts the saved theme back. The Radar view, the Ground view and the maps stay dark in every theme, as do the menus opened on them from empty space or a map item; an aircraft's right-click menu follows the theme wherever it opens. The terminal, vStrips' panels around the strips and vTDLS follow the theme; the flight strips themselves keep their paper colors.

**vTDLS theme** — **Follow app theme** (the default), **Light** or **Dark** for vTDLS alone. It previews at once, **Cancel** puts the saved one back, and closing Settings keeps a Dark Mode toggle you made in the Facility Menu meanwhile. Searching Settings for "windows" finds **App theme**.

**Font sizes** — each is an independent point size, range 8–24 unless noted. The Aircraft list also responds to Ctrl+Plus / Ctrl+Minus / Ctrl+0 while focused.

| Setting | What it sizes | Default |
|---------|--------------|---------|
| **Aircraft list** | The aircraft-list rows. | 12 |
| **Radar datablock** | STARS/ERAM datablocks on the Radar view, when their Radar datablock text is Compact; ERAM's FONT sizes above 1 add to it. | 12 |
| **EuroScope tag flyouts** | The pop-out field editors on radar tags. | 12 |
| **Ground datablock** | Datablocks on the Ground view. | 12 |
| **Ground labels (taxiway, runway, node)** | Taxiway, runway, and node labels on the Ground view. | 13 |
| **Terminal (output and input)** | The terminal panel and command-input box. | 12 |
| **Interface (tabs, buttons, lists)** | Tabs, buttons, lists, and the Controllers / METAR panels. | 12 |
| **Strips zoom (%)** | Page-zoom for the whole Flight Strips panel (50–200%). Also adjustable with the panel's on-screen zoom buttons. | 80% |
| **vTDLS zoom (%)** | Page-zoom for the whole vTDLS panel (50–200%). | 100% |

**Radar datablock text** — how the Radar draws datablock text, chosen separately for STARS and ERAM. **STARS text** and **ERAM text** each pick **Compact** (the system monospace font at the Radar's CHAR size; the default) or **Realistic** (Terminus Bold, the bitmap-style face CRC draws with, at CRC's text sizes). **STARS size (Realistic only)** (0–6, default 2) and **ERAM size (Realistic only)** (0–4, default 1) pick the realistic size and are available only while that kind is Realistic; the ERAM toolbar's FONT sizes step up from **ERAM size**. A Mixed Radar draws each kind in its own style and size; the range readout, the pilot lens's queue badge and check-in tag follow the track's font, and speech bubbles stay Compact.

**Graphics** *(macOS only)*:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Renderer** | Automatic / Metal / OpenGL / Software. Metal is recommended on Apple Silicon; switch to OpenGL only for visual glitches, Software as a last resort. Takes effect after you restart YAAT. | Automatic |

#### Scenario defaults

These are your **defaults** for new rooms, applied when *you* load a scenario. The room's live values, which affect every RPO in it, are in Session settings (⚙) on the command bar.

A number you type into one of the Session settings boxes is sent to the room about a second after you stop typing, so "15" never goes out as "1". Pressing **Enter**, moving to another control or closing the panel sends it at once, and a spinner arrow, arrow key or mouse wheel step sends after a fifth of a second, so holding an arrow sends one value.

**Auto-delete departures beyond (nm)** is the exception: it is destructive, so it never sends while you pause, only on Enter, leaving the box or closing the panel, and a blank box (off) sends the same way. While a typed value is waiting, a change another RPO makes to that setting does not overwrite your box. Leaving the room, disconnecting, or loading a scenario or recording drops a value that was never sent.

| Setting | What it does | Default |
|---------|--------------|---------|
| **Solo training mode** | Aircraft make their own pilot transmissions, and typed natural-language ATC commands can be mapped to YAAT commands after normal parsing fails. See [Solo Training](#solo-training). | Off |
| **Pilot go-around probability** | Per-approach chance (0–100%) that AI aircraft in solo training spontaneously go around on final. Seeds new scenarios that have no saved override; also settable per-scenario. | 0% |
| **Solo pacing and advisories → Parking call-up interval** | How often parked aircraft make their first ready-to-taxi call in solo training: **Paused**, or once per 10–120 seconds in 10-second steps. The Scenario setup dialog starts from this value. | Once per 20 sec |
| **Solo pacing and advisories → Arrival generator rate** | The share of generated arrivals that spawn in solo training, 0–100% in 5% steps. The Scenario setup dialog starts from this value. | 100% |
| **Solo pacing and advisories → Pre-fill traffic advisories** | Whether the traffic-advisory values are shown (**True values**) or left for you to fill in (**Left for the student**). Session settings (⚙) shows your own copy under **Solo training mode**, which returns to this default when you join another room or load a scenario or recording; a reconnect keeps it. The solo Report traffic in sight… flyout reads it: with **Left for the student** its rows drop the clock, miles and direction and the radar bearing label is hidden. | True values |
| **Solo pacing and advisories → Live advisory check** | Grades the advisory you type in the solo Report traffic in sight… flyout as you type it, naming the aircraft it resolves to. Same session copy and reset rule as the pre-fill. | Off |
| **Auto-accept the student's outgoing handoffs** | Handoffs you send to unattended positions are accepted automatically. See [Auto-Accept](#auto-accept). | On |
| **Delay (seconds)** *(when auto-accept on)* | Handoffs you send are auto-accepted after this delay. 0 = immediate. | 5 |
| **Command run delay — Min / Max (seconds)** | Commands take effect after a random delay in this range, simulating pilot reaction / FMC setup time. Set both equal for a fixed delay; set Max to 0 to disable. See [Command Run Delay](#command-run-delay). | 0 / 0 |
| **Auto-delete** | Your default rule for removing aircraft after landing/parking: Use the scenario's setting, Never, On landing, or On parking. See [Auto-Delete](#auto-delete). | Use the scenario's setting |
| **Auto-delete departures beyond (nm)** | Removes an airborne departure from the primary airport once it is farther than this many nm (1–500) from the airport, whatever the auto-delete rule above says. Leave blank to keep departures. See [Auto-Delete](#auto-delete). | Blank (off) |
| **Refuse DCT to fixes off the route** | Rejects a `DCT` to a fix not in the aircraft's route or expected approach. Use `DCTF` to override; requires `EAPP` to program approach fixes. | Off |

**Automatic behavior** (sub-group) — see [Automatic behavior](#automatic-behavior) for the full detail:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Auto-clear aircraft to land** (GND / TWR / APP / CTR) | Aircraft on final are cleared to land automatically without a `CLAND`, per position type. | On / Off / On / On |
| **Aircraft cross runways automatically** | **Off**: every runway crossing needs a `CROSS`. **All runways**: taxiing aircraft cross every runway without a `CROSS`, except the runway bar a `TAXI` with no destination ends at: the aircraft holds short there until a `CROSS`. A crossing the mode covers needs no `CROSS`, the landing runway's included, unless you give an `HS` of that runway, and turning the mode on sends across an aircraft already holding at one. An arrival that pulled up to a parallel runway on its own still waits there for a `TAXI` or `CROSS`. A `FOLLOWG` follower crosses the same way, and stops only at a runway you gave it an `HS` of, at its own departure runway, or to wait for its leader. **Inactive runways only**: crossings of runways in the airport's active-runway list (`ARWY`) still need a `CROSS`, and with none set every runway counts as inactive; changing the list re-checks routes already assigned. Hold-short commands and destination-runway hold-shorts still apply. Inactive runways only is a training convenience; in real operations every runway crossing needs an explicit crossing clearance (FAA 7110.65 3-7-2.c). | Off |
| **Taxi up to the parallel runway after landing** | After exiting the landing runway, aircraft automatically taxi up to the parallel runway's hold-short without a `TAXI`. | On |
| **Automatic go-arounds: Runway occupied** | An arrival about 30 seconds from the threshold goes around on its own ("going around, traffic on the runway") when another aircraft is on its runway — unless, by the time the arrival reaches the threshold, that aircraft will have **taxied clear of the runway**, or will be far enough down it that 7110.65 3-10-3 allows the landing anyway. A preceding arrival still rolling out is judged on the exit it is heading for and how fast it is actually slowing, so a landing behind traffic that vacates in time is allowed (3-10-6.a) while one behind traffic that will still be on the pavement is not. An aircraft lined up and waiting, stopped on the runway, or a helicopter on it always sends the arrival around. An aircraft crossing the runway is judged by what the arriving pilot sees: one whose tail will be past the far runway edge by the threshold lets the landing go ahead, wherever it then stops short of its hold line; one that will stop with a part still on the runway sends the arrival around from about 30 seconds out ("crossing the runway, stopping on the runway" in the terminal log); and one still moving that will not be past the edge in time is watched, the arrival going around only if, at about 100 ft above the runway, it still will not clear in time ("crossing the runway, not past the runway edge in N s"). A preceding arrival turning off onto an exit lets the landing go ahead when its tail will be past the runway edge by the threshold, and so does a departure on an intersecting runway that is airborne past the far edge or will be past it in time (7110.65 3-10-4.a.1); one that will not is watched the same way, with the terminal log reading "departure across the runway, not past the intersection in N s". A moving preceding arrival rolling out, or a departure rolling or airborne, is watched the same way; one lined up, stopped, held, rejecting its takeoff or a helicopter still sends the arrival around from about 30 seconds out. An aircraft past the runway's hold line with every part off the pavement never sends it around, however it is held; it draws the "traffic past the hold line" warning instead. The terminal log names the aircraft that blocked the runway, so you can tell a go-around your own crossing caused from one the arrival sequence caused. A base follower that breaks off only because its lead is still occupying the runway goes around under this checkbox too. A simulated tower obeys it as well: with it off, a simulated-tower arrival cleared to land lands on an occupied runway. Turn off to let trainees see the consequence of clearing a landing onto an occupied runway. Before it comes to a go-around, the simulated approach controller slows the arrival while **Space arrivals behind traffic on the runway** is on. The go-around still fires when slowing cannot open the gap. | On |
| **Automatic go-arounds: Traffic spacing** | Pilots go around on their own when they cannot keep spacing behind the traffic they follow: a follower on final that closes on its lead, a follower on base or late on base ("unable to maintain separation"), and a pilot close in (about 1,000 ft above the field or lower) who loses sight of the traffic it follows while the field is not in sight. Off, a follower that cannot keep spacing may still report "unable to maintain separation" and drop the follow, and a pilot who loses the traffic still reports it (the lost-sight call and, for an IFR follower, the "visual separation terminated" warning) and keeps the approach. | On |
| **Automatic go-arounds: Approach quality** | Pilots go around on their own when the approach is not good: unstable, too high at the missed approach point (checked once), not lined up with the runway, or close in having lost sight of the field. Off, an unstable, high or misaligned arrival lands anyway, which can mean a long or off-centre landing, and a pilot who loses the field still reports it (the field-loss call) and keeps the approach. A pilot who loses both the traffic and the field is covered by either checkbox. The go-around for no landing clearance (200 ft AGL, or minimums on an instrument approach) is always on, and the solo **Pilot go-around probability** is its own setting. | On |
| **Run scenario strip moves** | Scenario presets move flight strips between bays as scripted. Off, those moves (`STRIP` and `HSM`, whether a preset, a block a preset created or a preset's `WAIT` holds them) are skipped so you push the strips by hand, and the terminal shows "Scenario strip moves are off: skipped STRIP Local for UAL123" for each one; strips still print and annotations, offsets and the rest still apply, and a `STRIP` you type or a CRC drag always works. Session settings (⚙) has the same checkbox, **Run scenario strip moves**, under **Automatic go-arounds** (**Runway occupied**, **Traffic spacing**, **Approach quality**, the same three checkboxes; changing them prints "Auto go-arounds: runway occupied, traffic spacing, approach quality" in the terminal, listing the ones on, or "Auto go-arounds: none"); toggling it prints "Scenario strip moves: on" or "Scenario strip moves: off" in the terminal. | On |
| **Reject takeoffs when the runway is blocked ahead** | A departure on its takeoff roll aborts on its own ("aborting takeoff, traffic on the runway") when another aircraft the pilot notices ([Warnings](#warnings)) blocks the runway ahead, including a preceding departure that is still on the runway and would not be clear in time (one that has rejected its own takeoff counts whether or not it would be clear) — always below the low-speed threshold (~80 kt for a jet), at higher speed only when the blocker sits inside the liftoff-plus-climb margin and cannot be safely overflown. The aircraft brakes at maximum effort, reports "stopped on the runway, standing by", and holds in position awaiting a taxi instruction or a fresh clearance (in solo training, the [simulated tower](#choosing-the-positions-you-work) may order it off the runway). A departure that hasn't started its roll yet, one just rolling out of its line-up included, declines the clearance instead ("unable, traffic on the runway"), stops and holds; the [simulated tower](#choosing-the-positions-you-work) clears it again, with the same departure and altitude, once the runway is free and its usual delay has run from the refusal (in an RPO room nobody does; at an untowered field in solo training a VFR pilot [goes by himself](SOLO_TRAINING.md#pilot-initiated-requests)). One still at or taxiing to its departure bar refuses for noticed traffic whatever this setting says, and the warning for a roll that begins with the runway not clear does not depend on it either. Turn off to let trainees see the consequence of clearing a takeoff into an occupied runway. | On |
| **Space arrivals behind traffic on the runway** (GND / TWR) | The simulated approach controller slows a scenario arrival whose leader will still be on the runway when it reaches the threshold — from 20 nm out on its expected approach, before the approach clearance fires, and in every session, not only solo training — and the terminal log shows each in-trail speed reduction. Clearing the arrival for the approach (`CAPP` or `PTAC`) while a reduction is in force restates the speed in the terminal log, since an approach clearance otherwise cancels assigned speeds. Approach adjusts speed only until the arrival is 10 nm out or you accept its handoff, whichever comes first; a reduction already given stays in force after that, as it would on a real handoff, until you assign a speed yourself or the aircraft is 5 nm out. Inside 10 nm, when you are working a Ground position, the simulated tower instead tells the trailing arrival to reduce to final approach speed, and that instruction stays in force to touchdown. Set per student position: with you on Approach or Center you are the approach controller, so the spacing does not run and the session checkbox is greyed out. Turn off to deliver scenario arrivals exactly as scripted. Off by default for Tower, where a scenario's tight arrival spacing is often deliberate; updating from 0.13.1 turns the Tower checkbox off once. | On / Off |
| **VFR commands for IFR aircraft** | How much of the VFR-only command set you can give an IFR aircraft without `CIFR` first. The aircraft stays IFR either way. | Enter final (EF) only |
| **Show automatic pilot reports as pilot speech (RPO mode)** | Renders auto-generated pilot reports (traffic in sight, holding short, going around, etc.) as green pilot speech in the terminal, the speech bubble and the terminal history, showing the pilot's written line without the callsign (the callsign is in its column) instead of orange Warning text. | Off |
| **Pilots say when they need to start down (RPO mode)** (APP / CTR) | An IFR arrival with no descent clearance tells you when it needs lower, so that you can ask the controller for it: "request lower, approaching top of descent." and "request lower, past top of descent.", per student position. With any other student position, or none, it starts off. See [Automatic behavior](#automatic-behavior). | Off / On |

**Set in the room, not here** (the card at the bottom) lists the settings that have no default here, because they belong to the room and any RPO in it changes them from the command bar or a tool window: [Live Traffic](#live-traffic) (SWIM on or off, the ceiling, the filters, and assuming live traffic) and [releases](#hold-for-release) (the hold-for-release rundown, in the **Rundowns** window under **View > Bars**).

#### Radar

![Settings on its Radar section, with the links to Appearance and General at the top and the Datablocks and alerts options below](docs/user-guide/img/settings-radar.png)

Links at the top: **Font sizes → Appearance**, **Always on top → General**.

**Datablocks and alerts**:

| Setting | What it does | Default |
|---------|--------------|---------|
| **ERAM field menus** | What a click on an ERAM block's altitude, heading or speed opens: **Simple (CRC)** (CRC's compact menu with an ERAM \| PILOT chip row), **Tabbed** (the detailed popup, one column at a time behind an ERAM \| PILOT tab strip that opens on the tab you last sent from) or **Side by side** (both columns at once). See **Field menus** under [Radar](#radar). | Tabbed |
| **STARS field menus** | Whether a click on a STARS block's altitude, ground speed, squawk or ident, or line 3 opens a pick menu, in the **ERAM field menus** style. Off, as in CRC's STARS, those clicks only select the track; the instructor note still opens its note box. See **Field menus** under [Radar](#radar). | Off |
| **Flash NoLndgClnc on arrivals with no landing clearance** | Flashes a red `NoLndgClnc` line on the radar datablock once the aircraft reaches the no-landing-clearance warning point, until clearance is granted. | On |
| **Show conflict alerts (CA)** | Flashes a red `CA` / `MCI` field carrying live separation on both datablocks of a conflicting pair, and rings each target at 3 nm. See [Conflict alerts](#conflict-alerts). | On |
| **Show ATPA in-trail distance** | For arrivals in trail on the same final, adds the in-trail distance to the trailing aircraft's datablock. It applies to a Radar opened afterwards with no saved state; on an open Radar its toolbar switches the distance, and the cones have their own toggles there. See [ATPA cones and in-trail distance](#atpa-cones-and-in-trail-distance). | Off |
| **Highlight aircraft whose type is not the one filed** | Tints the aircraft-type token on datablock line 2 amber when the scenario's actual aircraft differs from the type on its flight plan — an A388 arriving with a B744 filed, say. An instructor aid: the student's STARS shows only the filed type, and the ground view only the actual one. The Aircraft list's **Filed** column shows the same mismatches whatever this setting says; hide it through the column chooser. | On |

**Toolbar scale** — the size each Scope bar is drawn at, one scale per bar kind. A change shows on the open Scope at once and is undone by **Cancel**; a typed value snaps to the nearest 10%, and the Radar section's **Reset** returns all three to 100%. The bar's submenus, menus and tray, and the SHOW tile a hidden bar leaves, scale with it; a bar wider than the window scrolls sideways as before.

| Setting | What it does | Default |
|---------|--------------|---------|
| **STARS DCB scale** | Scales the STARS DCB, the bar under the STARS profile, from 50% to 300% in 10% steps. | 100% |
| **ERAM Master Toolbar scale** | Scales the ERAM Master Toolbar, the bar under the ERAM profile, from 50% to 300% in 10% steps. | 100% |
| **Mixed toolbar scale** | Scales the YAAT Scope bar, the bar under the Mixed profile, from 50% to 300% in 10% steps. | 100% |

**Student scope sync** — mirror how the student sees each track in STARS. See [Mirroring the Student's STARS Scope](#mirroring-the-students-stars-scope).

| Setting | What it does | Default |
|---------|--------------|---------|
| **Sync datablock colors to the student's STARS scope** | Colors each datablock the way the student sees it (white = owned by student, green = owned by another controller, yellow = pointed out to the student, cyan = highlighted; a point-out the student sent keeps the student's colour). | On |
| **Mark datablocks the student sees as limited or partial (LDB / PDB)** | Appends `(LDB)` when the student sees only a limited (unassociated) block, and `(PDB)` for a partial block owned by another controller, while you keep the full datablock. | On |
| **Sync leader-line direction to the student's scope** | Orients each datablock's leader line the way the student set it on that aircraft in STARS. Only a direction set on an individual aircraft syncs: CRC keeps the student's default leader direction (DCB LDR DIR) on the student's PC, so an aircraft with no direction of its own keeps YAAT's default. Datablocks you've dragged keep their position. | Off |

**Datablocks and taxi routes**:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Start with all datablocks hidden** | Ground-view datablocks start hidden; reveal individually with Shift+click, right-click > Display > Show datablock or middle-click. | Off |
| **Show taxi route when hovering an aircraft** | Hovering an aircraft temporarily draws its taxi route. | On |
| **Show all taxiing aircraft's routes** | Draws every taxiing aircraft's route by default. Opt an aircraft out with right-click > Display > Taxi route > Always hide. | Off |

**Overlays**, **Speech bubbles** and **Scrolling** — the speech bubbles and scroll sensitivity here apply to the Ground view too:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Color datablock altitude by MVA** (GND / TWR / APP / CTR) | Draws an airborne IFR aircraft's datablock altitude red below its charted Minimum Vectoring Altitude and amber within 100 ft. Defaults seed each scenario by the student's position type; toggle live with the **MVA** tile on the Radar toolbar. | Off / Off / On / On |
| **Show speech bubbles for SAY and pilot transmissions** | `SAY`-family verbs and RPO pilot transmissions briefly overlay the aircraft with a transient bubble on the Radar and Ground views. See [Speech Bubbles](#speech-bubbles). | Off |
| **Keep bubbles until clicked** *(when bubbles on)* | Bubbles ignore the duration timer and stay until you click them. | Off |
| **Bubble duration (×)** *(when not stay-until-clicked)* | Scales how long a bubble stays up (0.25–4.00); base length is derived from the message length. | 1.00 |
| **Also show warnings (WRN) as bubbles, in amber** | Warning-channel messages overlay the aircraft as an amber bubble, distinct from green pilot/SAY bubbles. | Off |
| **Always show ground aircraft's bubbles on the Radar** | Show ground aircraft bubbles on the Radar view even when a Ground view for that airport is open and focused. | Off |
| **Scroll sensitivity** | Scales mouse-wheel / trackpad scroll speed when zooming the Radar and Ground views and stepping the toolbar spinners (10–100%). Lower it to tame a too-fast Mac trackpad. | 100% |

**Aircraft colors** — every color is a picker:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Tint my assigned aircraft** + **Tint color** | Colors targets and datablocks of aircraft assigned to you. | Off / `#00FF00` (green) |
| **Tint unassigned aircraft** + **Tint color** | Colors aircraft with no RPO assigned. | Off / `#888888` (gray) |
| **Tint aircraft assigned to other RPOs** + **Tint color** | Colors aircraft assigned to an RPO who is not you. Found in Settings search as "other rpo". | Off / `#FFA500` (orange) |
| **Selected aircraft color** | Symbol and datablock color for the currently selected aircraft. | `#FFFFFF` (white) |

#### Ground

![Settings on its Ground section, with the Datablocks and taxi routes options and the start of the Colors card](docs/user-guide/img/settings-ground.png)

Links at the top: **Font sizes → Appearance**, **Speech bubbles → Radar**, **Scroll sensitivity → Radar**, **Always on top → General**.

**Datablocks and taxi routes**:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Start with all datablocks hidden** | Ground-view datablocks start hidden; reveal individually with Shift+click, right-click > Display > Show datablock or middle-click. | Off |
| **Show taxi route when hovering an aircraft** | Hovering an aircraft temporarily draws its taxi route. | On |
| **Show all taxiing aircraft's routes** | Draws every taxiing aircraft's route by default. Opt an aircraft out with right-click > Display > Taxi route > Always hide. | Off |

**Colors** — every color is a picker:

| Setting | Default |
|---------|---------|
| **Background color** | `#0E0E1A` |
| **Taxiway color** | `#787882` |
| **Taxiway label color** | `#A0A0AA` |
| **Ramp lane color** | `#50505A` |
| **Hold short color** | `#DCC83C` |
| **Runway fill color** | `#3C3C3C` |
| **Runway outline color** | `#646464` |
| **Aircraft color** | `#FFFFFF` |
| **Datablock text color** | `#00E600` |
| **Brightness** | 100% — scales the opacity of infrastructure (taxiways, runways, nodes) while keeping aircraft at full visibility. |

**Layer brightness** — independent opacity for each ground layer (Satellite and Video Map come from vNAS tower-cab data):

| Setting | Default |
|---------|---------|
| **Satellite image** | 50% |
| **Video map overlay** | 70% |
| **YAAT layout** | 100% |

**Airport Editor imagery** — whether the [Airport Editor](#airport-editor) draws the airport's vNAS tower cab image under its map, and how bright:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Show imagery under the Airport Editor's map** | Draws the airport's vNAS tower cab image under the editor's map. The editor's **Imagery** button sets the same toggle. | On |
| **Imagery brightness** | How bright that image draws, 0 to 100%. | 50% |

**Airport Editor snapping** — where a vertex or point drawn or dragged in the [Airport Editor](#airport-editor) lands exactly on a nearby map point; searching Settings for "snap" or "airport editor" finds them:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Snap distance (ft)** | How close, 0 to 100 feet, a checked target must be to catch the point; 0 turns snapping off. | 10 |
| **Snap to taxiway vertices**, **runway vertices**, **parking positions**, **spots**, **helipads** | Which kinds of target the point snaps to. | All on |

**Sidecar checkout folder** — the YAAT source checkout (a clone or worktree of the yaat repository) the [Airport Editor](#airport-editor)'s **Write sidecar** writes into (scenario authoring does not use it), with **Browse…** and **Clear**; searching Settings for "sidecar" finds it. An edit written there reaches a hosted server only once it is merged into YAAT and released. A hint under the field says whether the folder is a YAAT source checkout or why it is not. It is a path on this machine, so it is never part of an exported settings bundle. Default: none.

#### Aircraft list

No settings of its own: links to its font size (**Font size → Appearance**) and its Always on top checkbox (**Always on top → General**). Choose the aircraft list's columns by right-clicking a column header.

#### Strips and vTDLS

No settings of its own: links to the Strips and vTDLS zoom (**Zoom → Appearance**) and the flight strips' Always on top checkbox (**Flight strips always on top → General**). The terminal colors for vTDLS and flight-strip lines are in Terminal.

#### Terminal

Links at the top: **Font size → Appearance**, **Always on top → General**.

**Terminal colors** — foreground color per terminal channel. Applied colors take effect in the live terminal at once. The defaults below are the Dark theme's; in Light, each channel still at its default shows a darker equivalent so it stays readable, and a channel you changed keeps your color in both themes.

| Channel | Default | Channel | Default |
|---------|---------|---------|---------|
| **Command** | `#FFFFFF` | **Warning (WRN)** | `#FFA500` |
| **Response** | `#D3D3D3` | **Error** | `#FF0000` |
| **System** | `#808080` | **Chat** | `#00FFFF` |
| **SAY (controller)** | `#32CD32` | **vTDLS (PDC)** | `#FFB000` |
| **Pilot speech** | `#32CD32` | **Flight strips** | `#C586C0` |

**Sounds** — one short sound per channel, described under [Sound Cues](#sound-cues). **Play a sound for SAY and pilot speech** (on) has a **SAY sound** list (Soft tap, Soft pop, Glass tick, Own file…) and **Play** button; the hint "The SAY sound plays only when the transmission is not spoken aloud." sits beside it, and a **Choose file…** button after **Play** (tooltip "Picks a WAV file of your own for the SAY sound.") picks the own file. **Play a sound for warnings (WRN)** (on) has a **WRN sound** list (Low chime, Mid chime, Glass ding, Own file…), **Play** and **Choose file…** (tooltip "Picks a WAV file of your own for the WRN sound."). An own file over 5 seconds long is ignored in favour of the default. **Sound volume** (0-100, default 60) is shared. A picked file shows as "Own file: name"; its path stays on this machine and is not part of an exported settings bundle.

**Terminal history** — one checkbox, **Clear the terminal when a scenario loads or restarts** (off by default). On, each run starts with an empty terminal: the lines are cleared when any member starts a scenario load or a live session in the room (the load's own warnings and "loaded scenario" lines that follow are kept), and when the scenario restarts, which leaves one local System line, "Scenario restarted with new traffic".

Joining a room, reconnecting and loading or unloading a recording keep the lines. Your Up/Down command history is not affected.

#### Command input

| Setting | What it does | Default |
|---------|--------------|---------|
| **Insert the highlighted suggestion on Enter** | The top suggestion is highlighted automatically once you've typed part of a value; Enter inserts the highlighted suggestion before sending (like Tab then Enter). When off, Enter sends the typed text as-is. | On |

#### Command verbs

An editable grid mapping each command to the verb(s) you type for it, so you can rename or add aliases. Columns: **Command** (read-only), **Verbs** (editable, comma-separated aliases), and **Example** (read-only). A **Try it out** box below the grid runs whatever you type through macro expansion and the command parser live, showing the canonical result in green or an error in red; Enter in the box does not close Settings. **Reset section** restores the built-in verbs.

**Export…** and **Import…** open the [Import / Export](#importing-and-exporting-settings) window with Command verbs ticked. Exported alone, every command's verbs save as a `.yaat-verbs.json` you can share; importing one replaces the verbs of each command the file lists and leaves the rest untouched (the window's summary says how many changed and names any command the file mentions that this version doesn't know). Neither the import nor your edits take effect until you press **Apply** or **OK**.

#### Macros

Define reusable `!NAME` command shortcuts — an editable grid of **Name / Expansion / Preview** plus **Add macro**, **Import…**, **Export…**, **Export selected…** (enabled once rows are selected; all three open the [Import / Export](#importing-and-exporting-settings) window with Macros ticked), and per-row delete.

The **CRC aliases** folder above the grid (with **Browse…**) says where YAAT reads your CRC alias files; leave it blank to find the installed CRC on its own (see [CRC aliases](#crc-aliases)). **Reset section** removes every macro and sets the folder back to auto-detect. See the full [Macros](#macros) section for syntax and worked examples.

#### Quick commands

![Settings on its Quick commands section, with the situation list, the At parking menu preview and that situation's six commands](docs/user-guide/img/settings-quick-commands.png)

Each situation's quick commands on the aircraft right-click menu: the situation list, a menu preview, the selected situation's commands (drag to reorder, flight rules per command, custom commands with their own label), **Add command…**, **Add custom command**, **Reset this situation** and **Reset all situations**. **Reset section** does the same as Reset all situations. See [Changing the quick commands](#aircraft-right-click-menu) under the right-click menu for the details.

#### Keys

![Settings on its Keys section, listing the keybinds with a button per key showing its current combo](docs/user-guide/img/settings-keys.png)

Link at the top: **Push-to-talk key → Speech**.

Click a button, then press the key or combo to rebind it. While a button is waiting for a key, Enter, Escape and Space are taken as the new key instead of pressing OK or Cancel.

| Keybind | What it does | Default |
|---------|--------------|---------|
| **Select aircraft** | In the command input, selects the aircraft matching the typed callsign without sending a command. | Numpad + |
| **Focus command input** | From anywhere in the app, moves focus to the command input. | ~ (tilde) |
| **Assign self as RPO** | Assigns the selected aircraft to yourself, from any YAAT window; does nothing with no aircraft selected. | Ctrl+T |
| **Add bookmark** | Drops an unnamed bookmark on the timeline at the current position, from any YAAT window. | Ctrl+B |
| **STARS Δ / ERAM clear weather** | In the Radar with keyboard focus, types a backtick: the STARS delta, or on ERAM the clear-weather marker. Takes part in the clash check; Reset restores the computed default. | Ctrl+` while another key is the bare backtick (Focus Command Input is by default), else the bare backtick |

#### Speech

Two collapsible groups, each toggled by its header checkbox. The model, GPU runtime, saved-recording and voice-pack buttons act at once, and Cancel does not undo them (see above). Speech-to-text runs the rasr-parakeet v2 model on sherpa-onnx. The rasr-parakeet model is built with Llama and used under the Llama 3.2 Community License (**Help › About** says so, and the NOTICE file lists every third-party model and library). Airline telephony data is derived from OpenFlights (ODbL 1.0).

**Speech recognition (push-to-talk)** — enable (default **Off**) to expand:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Focus the command input after push-to-talk** | Focuses the command input after a PTT transcript so you can press Enter to send without mousing. | On |
| **Speech model** | Speech-to-text model picker with two cards: **rasr-parakeet v2 · fp32** (default, ~2.55 GB, best on a GPU or a fast CPU) and **rasr-parakeet v2 · int8** (~0.67 GB, best on a CPU with little memory). Each card has **Download** / **Cancel** / **Delete** buttons, a size and downloaded indicator and a **View license** link. A model must be downloaded before push-to-talk works; while it is missing, a push-to-talk is refused and the status bar offers a link here. | rasr-parakeet v2 · fp32 |
| **Benchmark this machine…** | Opens the Speech benchmark window (below). The line beside the button reads *Never run on this machine*, *Running 3 of 8…*, or the last run's date and counts, followed by this setting's own latency and memory when its row ran. Each model card's **Measured** row shows the same figures for the selected mode and device, or *Not measured: run the benchmark*. Hidden when Settings has no benchmark to open. | — |
| **Mode** | **Accurate** weighs several hypotheses against the room's callsigns, fixes and taxiways; **Fast** takes the best guess only, at the lowest latency. Accurate is disabled, with the reason beside it, when the speech native cannot run it; speech then runs Fast. In Accurate mode a callsign the recognizer is not sure of is never staged: the status bar reads `Say again: callsign unclear` (with `(best guess DAL34)` when there is one) and the command box holds what you said, callsign words included. Pressing Enter on that unchanged text sends nothing and shows the status again; edit it first, then Enter sends as usual. | Accurate |
| **Device** | **CPU** or **GPU (NVIDIA CUDA)** for the speech model, with the GPU check's result beside it. The GPU needs an NVIDIA driver 580 or newer on Windows or Linux x64 and the GPU runtime: **Download GPU runtime (~1.1 GB)** below the option installs it and **Remove GPU runtime** deletes it, and until it is installed the GPU option reads "Needs the GPU runtime below". Switching to the GPU takes a restart of YAAT. When GPU is chosen but the speech model still loads on the CPU, the reason shows here too and clears once a later load reaches the GPU. | CPU |
| **Push-to-talk key** | Hold-to-record key; click to capture a new one. The microphone is set in Audio devices (the **Microphone → Audio devices** link under the key). | Right Ctrl |
| **Automatically send my push-to-talk recordings to the YAAT developers** | Sends each recording, its transcripts and the scenario context to the official YAAT server, tagged with your VATSIM CID. Turning it on also turns on local capture (below). See [Speech recognition debugging](#speech-recognition-debugging). | Off |
| **Save my push-to-talk recordings on this computer** + **Keep up to** | Opt-in local capture of PTT audio + pipeline trace for troubleshooting; nothing is uploaded unless the setting above is on. Retention 10–500 MB (the oldest are deleted when it is full). Buttons: **Open recordings folder**, **Delete all saved recordings**. See [Speech recognition debugging](#speech-recognition-debugging). | Off / 50 MB |

**What lands in the command box.** YAAT's phraseology rules turn what you said into a command for you to check and send with Enter. When no rule matches, the box holds the callsign and the words you said, or the whole transcript when no callsign was heard, for you to correct.

**Speech benchmark.** **Benchmark this machine…** opens a window that runs each downloaded model in each mode on each device on 12 short clips and measures latency and memory on this machine. Push-to-talk is off during a run: YAAT unloads its speech models first and reloads them afterwards, and the window shows that wait. **Run benchmark** (**Run again** after the first run) starts it and **Cancel** stops it; closing the window mid-run asks *Cancel the run?*.

The table has a row per model, mode and device. **Load**, **p50 ms**, **p90 ms**, **Peak RAM** and **Peak VRAM** are this machine's; **WER** and **Callsigns** come from YAAT's reference run (a dash when there is none). A row that did not run says why instead of showing figures, the GPU rows need the GPU runtime, and the row for the saved setting carries a *current* badge.

![The Speech benchmark window after a run of eight rows, with fp32 Accurate on CPU badged current, fp32 Fast on GPU picked, and the note to restart YAAT to change the device from CPU to GPU](docs/user-guide/img/speech-benchmark.png)

Pick a row and press **Apply** to save its model, mode and device at once. An open Settings window shows the new choice, so its OK or Apply keeps it, and Cancel does not undo it. The speech engine swaps without a restart when the model or mode changed; a Device change shows *Restart YAAT to apply* in the benchmark window. The window stays usable while Settings is open.

**Pilot voice** — enable (default **Off**) to expand:

| Setting | What it does | Default |
|---------|--------------|---------|
| **Solo pilot voice — Volume** | Speaks pilot transmissions in solo training with the Piper voice pack, on this computer. | 80% |
| **Speed** | How fast solo pilots speak, from 0.75× to 1.5× in 0.05 steps; 1.00× is the voice's natural pace. Pitch is unchanged. In solo sessions pilots speak about 10% faster than this setting while the frequency is busy. | 1.10× |
| **Radio effect** | Applies a radio-style filter to the pilot voice. | On |
| **Piper voice pack** | Download / delete the local voice pack (shared across app upgrades). | — |

In a solo training session with pilot voice off or unavailable (no voice pack, no output device), a red banner at the top of the main window says pilots will not be heard, with a **Voice settings** button that opens Settings at this section.

The first time you unpause such a session (Pause button, typed `UNPAUSE` or the timeline play button), a **Pilot voice is off** dialog offers **Voice settings**, **Start anyway** or **Cancel**; after **Start anyway** it does not return until the next scenario or recording load, or until you join or leave a room. A reconnect does not bring it back.

#### Audio devices

| Setting | What it does | Default |
|---------|--------------|---------|
| **Input device** | Microphone YAAT records from for push-to-talk speech recognition. **(System default)** follows your computer's own setting. | (System default) |
| **Output device** | Used for pilot text-to-speech playback and the SAY and WRN [sound cues](#sound-cues). | (System default) |

#### Server admin

| Setting | What it does | Default |
|---------|--------------|---------|
| **Server admin mode** + **Admin password** | Lets you see all scenarios running on the server, filter the aircraft list by scenario, and manage aircraft across all scenarios. Requires the server admin password. | Off |

#### Keeping YAAT current with the server

Before signing you in, YAAT asks the server which client versions it accepts. Two things can happen:

- **Your build is too old for that server** — the connection stops before the VATSIM browser opens, and the status line tells you which version the server needs and which you're running. Update and reconnect; nothing else you do in YAAT will get you in.
- **Your build works but is behind** — you connect normally and get a dismissible banner naming the version the server recommends. **Check for updates** starts the usual update flow; **Dismiss** hides it for the session.

If the server can't be reached or is older than this check, YAAT connects as it always did — the check never blocks you on its own uncertainty.

#### Signing in with VATSIM

When you connect to a server, YAAT signs you in through **VATSIM Connect**: your browser opens to the
VATSIM login page, and after you authorize, YAAT receives your verified identity (CID, name, controller
rating) and connects. There is nothing to type — the old manual CID field is gone. Your session is
remembered, so subsequent connects don't reopen the browser unless it has expired.

Deployed servers admit **mentors, training staff and instructors** with full control: you can create rooms and load scenarios and recordings if you hold a VATUSA mentor role or a facility training staff role (FE, TA, ATM or DATM) at your home facility, or if your VATSIM rating is Instructor (I1/I2/I3) or higher.

Any other signed-in VATSIM controller — a **non-mentor** — connects in limited mode: they wait on a
"waiting for room assignment" screen until an instructor pulls them into a room from the **YAAT lobby**
(see [Room Members](#room-members)), then work the position like any room member. The only things they
can't do are create a room, load a recording and load or unload a scenario; those menu items are greyed out. They *can*
restart the loaded scenario (see [Restarting a Scenario](#restarting-a-scenario)).

Note this limit is about your **rating**, not the position you work. Anyone in a room can work an
[RPO](#glossary) position, mentors included — being an RPO is a job, not a permission level.
(The students being trained connect with CRC, which is not rating-gated.)

#### Scenario rating access

ARTCC scenarios marked with a required controller rating (Student3 / Controller1 / Instructor1 — OTS,
advanced, or instructor material) are gated by **your verified VATSIM rating**. You can load any scenario
at or below your rating; higher-rated scenarios are hidden in the picker, with an inline note showing how
many are filtered. There are no training keys to enter anymore — access follows your real rating.

The **Local files** tab is not gated. Trainer authors and developers can load any scenario JSON they have on disk.

#### Automatic behavior

Optional shortcuts in **Settings › Scenario defaults › Automatic behavior** simplify tower operations for trainees. The values you set here are your **defaults** for new rooms, applied when *you* load a scenario; they do not change a session that's already running. To adjust these for the live session — which affects every RPO in it — use Session settings (⚙) on the command bar instead.

The room has one auto cleared-to-land switch, one auto arrival spacing switch and one switch for pilots saying when they need to start down, each loaded from your default for the student's position type, so Session settings labels them with it: **Auto-clear aircraft to land (TWR)**, **Space arrivals behind traffic on the runway (TWR)**, **Pilots say when they need to start down (CTR)**. With no GND, TWR, APP or CTR student position the labels carry no suffix.

- **Auto-clear aircraft to land** — Aircraft on final are automatically cleared to land without requiring a CLAND command. Configured per position type (GND, TWR, APP, CTR). Defaults: GND on, TWR off, APP on, CTR on — so only tower controllers must issue explicit landing clearances.
- **Aircraft cross runways automatically** — A three-way choice (Session settings has the same choice): **Off**, **All runways** (taxiing aircraft cross every runway without stopping for a CROSS command) or **Inactive runways only** (crossings of runways in the active-runway list still need a CROSS; with none set, every runway counts as inactive).

  Explicit hold-short commands and destination runway hold-shorts still apply. Inactive runways only is a training convenience; in real operations every runway crossing needs an explicit crossing clearance (FAA 7110.65 3-7-2.c). A saved setting that was on becomes All runways.
- **Live traffic (SWIM)** *(Session settings panel only)* — Mirrors real aircraft from the server's live-traffic feed into the room as read-only shadow targets (they follow the feed, coast when it drops out, and disappear when they leave the room's airspace); `DEL` hides one, **Assume control** makes one yours. See [Live Traffic](#live-traffic).

  Only shown when the server you are connected to has live traffic enabled (each deployment carries its own `LiveTraffic:Enabled` flag; servers run from source have it on). Off by default; needs sim rate 1x, and shows nothing until the server's SWIM feed is connected. **Live traffic ceiling** below it caps the mirrored altitude (0 = automatic).
- **Taxi up to the parallel runway after landing** — When an aircraft lands and vacates between two parallel runways, it automatically taxis up to hold short of the parallel runway (e.g. SFO 19L exit G → 19R, OAK 28L exit G/H → 28R) instead of stopping at the landing runway's exit — but only when the parallel hold-short is the next thing along the same taxiway with no intersection in between. It waits there for your `TAXI` or `CROSS`; auto-cross does not take it across.

  A bare `CROSS` then takes it across without a prior TAXI. **On by default**; the aircraft still always waits for an explicit CROSS before entering the parallel.

  Giving `CROSS 19R` earlier works too: on the rollout it steers the exit toward that runway's side, and during the exit it clears the crossing in advance, so the aircraft pulls up and crosses without stopping at the near bar (with this setting off it still pulls up to that runway, never past it uncleared). With an `HS` set on the exit, `CROSS` also works for any runway on the exit path up to the held one.

  After the exit, `CROSS 19R` is accepted when the first runway hold line ahead on the exit taxiway is 19R's, however far: the aircraft taxis to it, crosses and holds past the far side. A bare `CROSS` crosses whichever runway's line is first ahead.
- **VFR commands for IFR aircraft** — Most arrivals at a busy field are visuals, and moving one to the parallel runway shouldn't take three commands. This chooses how much of the VFR-only set (pattern entry and maneuvers, touch-and-go, stop-and-go, cleared for the option, low approach with `MLT`/`MRT`, VFR holds, `FOLLOW`, `CM A`/`CM B`, and the pattern `CTO` modifiers) an IFR aircraft can receive without a `CIFR` first. A bare `LA` is accepted under every choice:
  - **None: issue CIFR first** — the strict behavior: cancel IFR before any of them.
  - **Enter final (EF) only** *(default)* — `EF` works on an IFR aircraft, so `EF 28L` moves a visual arrival to the parallel in one command. Everything else still needs `CIFR`.
  - **All VFR commands** — the whole set works on an IFR aircraft.

  Most of that set is legitimate for an IFR aircraft — FAA 7110.65 §7-4-1.a.1 directs an IFR aircraft going around off a visual to enter the traffic pattern.

  Parts of **All VFR commands** are not realistic, though, and are offered only because the mode is deliberately permissive: `TG`/`SG`/`COPT` (VFR operations; an IFR aircraft given one flies the pattern), `CM A`/`CM B` (the real IFR forms are pilot-requested "maintain VFR conditions above/below" or VFR-on-top), and the `CTO MRC`/`MLC`/`MRD`/`MLD`/`MR{N}`/`ML{N}` departure turns (they abandon the SID with no amended clearance).

  `CTO OC` and `CTO DCT`/`TLDCT`/`TRDCT` are not part of this setting at all — they're ordinary IFR clearances and always available.

  **The aircraft stays IFR.** Nothing about the flight plan changes — datablock, strip, and filed altitude are untouched. When a pattern entry moves an IFR aircraft to a runway it is granted a visual approach clearance for that runway, the same way `CVAF` does (the field-in-sight report is assumed) — an IFR aircraft is never left flying a final without one.

  The first time you use one of these on a given IFR aircraft the terminal notes it, so it's never silent. Unlike the other shortcuts here this one is **yours alone**: it applies to the commands you issue, and other RPOs in the room keep their own setting. Context menus follow it too — a VFR-only item simply isn't offered for an IFR aircraft when the setting doesn't allow it.
- **Show automatic pilot reports as pilot speech (RPO mode)** — Auto-generated pilot reports (traffic in sight, holding short, going around, midfield/short-final reminders, lost-sight, etc.) render in green as the pilot's written line ("holding short runway 28R.", with N172SP in the callsign column) instead of the default orange Warning text ("N172SP holding short runway 28R at B"). Default off — preserves prior behavior on upgrade.
- **Pilots say when they need to start down (RPO mode)** — An IFR arrival that is level with no clearance to descend tells you when it needs to start down, so that you can ask the controller for lower. Configured for an APP and a CTR student. Defaults: APP off, CTR on; with any other student position, or none, it starts off and you can turn it on in Session settings.

  Solo training has its own "request lower" call, which this does not change.
  - **"request lower, approaching top of descent."** comes about a minute before the aircraft needs to start down. It comes only for an aircraft on its route: one on an assigned heading or with no route gives the second line alone.
  - **"request lower, past top of descent."** comes once the aircraft is 1,000 ft above its descent profile (300 ft per mile of route left to the field, or a lower STAR altitude ahead), or 2,000 ft above it once it has been stepped down.

  Each comes once per descent. After a step down they can come again, once the aircraft is level at an assigned altitude 500 ft or more below where it spoke last. A STAR altitude "at or above" is no altitude to be down at, and a `CFIX` keeps the pilot quiet only when it takes the aircraft down. The lines are orange warnings, or green pilot speech with the setting above on.

#### Auto-Accept

Handoffs to unattended positions can be automatically accepted. Three cases apply, by who sends and who receives. A handoff **the student sends** is accepted after a configurable delay. A handoff **the student receives** is never auto-accepted, even while the student's CRC client is disconnected: you accept it by hand, just as you would on the network. A handoff **between two positions neither of which the student works** is accepted 5 seconds after it starts, whatever the delay says, so traffic keeps flowing even when you have auto-accept switched off. A sector whose airspace consolidates onto the student's position counts as the student's; a sector with the same code in another facility does not.

Enable the delay for the student's outgoing handoffs by default for new rooms in **Settings › Scenario defaults › Auto-accept the student's outgoing handoffs**. In a running room, the Session settings (⚙) panel's **Auto-accept the student's outgoing handoffs after** checkbox turns it on or off for everyone in the room, with the delay (0–60 seconds) in the box beside it; the box is greyed out while the checkbox is off and keeps its value for when you turn it back on.

In **solo training mode** the delay for handoffs you send is never shorter than 5 seconds (and auto-accept stays on even if you switched it off), so you see each handoff you start sit pending before the receiving position takes it; outside solo mode the configured delay applies as set.

A handoff to a position a CRC client is working, or one the live feed owns, is left to that controller or the feed.

Auto-accept never takes a handoff of an aircraft that is on the ground, below 1,500 ft above its field, or on a coast track: ERAM may show such a track as CST, and a controller must coordinate verbally before accepting it (7110.65 §5-4-6.f.3). The handoff stays pending until the aircraft climbs into coverage, at any facility, so a departure handed off right after takeoff is accepted once it passes 1,500 ft above the field.

**Point-outs** are different. A point-out stays pending until the receiving position answers it, with no timeout, as on a real STARS display, because 7110.65 §5-4-7 requires reverting to verbal procedures when the receiving controller takes no action — a non-response is never approval.

In solo mode a point-out you file to a simulated position is approved on that position's behalf once the auto-accept delay has run (never faster than 5 seconds), since nobody else is in the room to answer it; a point-out to your own position waits for you. Outside solo mode a point-out to a position nobody is working waits for you to answer it from the client (`OK` or `UN`), and the terminal says so when it is filed (`[Pointout] … awaits OK or UN (nobody works …)`), whichever way it was issued. A point-out to a position a CRC client is working is left for that controller.

#### Command Run Delay

A teaching aid that makes aircraft take time to comply with your instructions, simulating how long a real pilot needs to read back the clearance and set up the FMC / autopilot panel. Set a **min–max range (seconds)** in **Settings › Scenario defaults › Command run delay** (or live, per session, in the Session settings panel on the command bar).

Each command waits a random delay in that range before the aircraft acts — set both to the same number for a fixed delay, or set the max to 0 to turn it off (the default). A few seconds (3–8) is realistic.

When a delay is active you get an immediate terminal acknowledgement — *"Pilot complying in 5s"* — so you know the command was received and the aircraft is about to respond; the heading/altitude/speed/route change (and, in solo training, the pilot's read-back) then plays out after the delay. A clearance the pilot would refuse anyway (for example `CVA` before the field is reported in sight) is refused at once with the usual error, with no "Pilot complying" line.

In **solo training mode** this acknowledgement is hidden — you only hear the pilot's read-back — so you can't tell exactly how long the aircraft will take to comply, just as a real controller can't. Track and coordination commands are never delayed, and **frequency changes** (e.g. `CON`) switch immediately — only the pilot's flight-deck actions lag.

Instructor overrides (`FHN`, `CMN`, `SPDN`, `WARP`, `WARPG`, `TRATE`, `DEL`) always act at once, even when chained with a pilot instruction.

A newer command cancels older pending work the moment you send it, exactly as it would with the delay off: queued `AT`/`LV` blocks and `WAIT`s on the axes it takes are dropped with a `queue cleared by` warning, and an older command still waiting out its delay loses its own queued work on those axes when it fires (but still fires). A `WAIT` the same command would not cancel without the delay stays. `FHN`, `CMN` and `SPDN` do not yet cancel older delayed commands.

Commands you time yourself with `WAIT`/`BEHIND` keep their own timing and don't get an extra reaction delay; conditional commands (`LV`/`AT`) take the delay to *arm* and then fire when the condition is met (so with a large delay an `AT FIX` action can begin slightly past the fix). The delay is a blanket reaction model — it does not shorten for "expedite"/"immediately"-style urgency.

#### Auto-Delete

Scenarios can define an `autoDeleteMode` that removes aircraft after landing or parking. Override in **Settings › Scenario defaults › Auto-delete** (options: "Use the scenario's setting", "Never", "On landing", "On parking").

When a scenario leaves the mode unset (`None`, the ATCTrainer default) but keeps spawning traffic — timed spawns or any generator — YAAT deletes arrivals when they reach their parking spot, so the field does not fill up with aircraft that have nowhere to go. A static scenario (initial aircraft only) keeps its parked arrivals; they can be taxied out again as departures. "Never" in Settings keeps them everywhere.

To exempt a specific aircraft, append `NODEL` to `CLAND`, `TAXI`, `EL`, `ER`, or `EXIT` commands.

**Departures** can be cleaned up by distance instead. Set **Settings › Scenario defaults › Auto-delete departures beyond (nm)** as your default, or change it for the running session with **Auto-delete departures beyond (nm)** in Session settings (⚙). Once an airborne aircraft filed out of the primary airport is farther than that from the field, it is removed, whether or not someone is tracking it and whatever the auto-delete mode above (even "Never").

A local flight filed back to the primary airport (closed traffic, practice approaches) is kept, and so are live-traffic aircraft. To keep one departure, issue `NODEL` against it, or taxi it out with `TAXI … NODEL`. A removed departure shows as **Departed** on the Session Report's Aircraft tab. The setting is off (blank) by default and accepts 1–500 nm.

#### Speech recognition debugging

If push-to-talk recognition is misbehaving for you, opt-in capture saves the audio plus a per-stage trace locally so you can review what happened — and, when you find a bad one, send it to the devs as a small bundle.

**Share recordings automatically.** The first time you turn speech recognition on, YAAT asks whether to send your push-to-talk recordings to the YAAT developers to improve recognition. If you agree, each recording is sent to the official YAAT server (yaat1.leftos.dev) after you release the push-to-talk key.

It goes with the transcript at each recognition stage and the scenario context (callsigns, fixes, runways), and is tagged with your VATSIM CID. The server keeps shared recordings for 12 months and then deletes them; to have yours deleted sooner, ask the YAAT developers and give your CID.

Recordings made while you're offline or connected to another server are sent the next time you connect to the official one. Sharing keeps local capture (below) on, since recordings are sent from the local store. Change it at any time with **"Automatically send my push-to-talk recordings to the YAAT developers"** in **Settings › Speech**. Turning it off stops sending and drops anything not yet sent.

**Enable capture.** In **Settings › Speech**, tick **"Save my push-to-talk recordings on this computer"** and pick a retention cap (10–500 MB; the oldest are deleted when it is full). Unless automatic sharing is on, nothing leaves your machine until you explicitly export, as described below. Use **Open recordings folder** to browse the on-disk store, or **Delete all saved recordings** to wipe everything.

**Speech Debug window.** Click the mic-status indicator (top-right of the main window) and pick **"Show speech recognition debugging…"**. The header names the engine speech recognition is running, for example `Running: rasr-parakeet v2 · fp32 · Accurate · CPU` (the model, the mode in effect and the device, read when the window opens), and shows an orange `GPU unavailable: …` line when startup or a model load fell back from the GPU (the line updates while the window is open). The window shows recent push-to-talk sessions as a flowchart — mic → transcription → callsign extract → rule mapper → final command — with playback for any session whose audio is still on disk. A session's detail shows the transcription **Mode** (`Fast`, `Accurate` or `unknown`) and, when a context decode ran, `Decode 12 ms`; the Transcription card lists the **N-best** hypotheses under the raw transcript (accurate mode) and a **Context decode** result (`Resolved`, `Say again`, `No callsign`, `not run`, or an orange `Fell back to fast: …` when the accurate decode failed), with `Best guess: …` on a say-again. Sessions appear here even with capture off (in-memory trace only); audio playback and export require capture on.

**Export a bundle for the devs.** Tick the rows you want to share (only rows with saved audio are checkable), then click **Export selected…** to save a `.yaat-speech-sample.zip` bundle. The bundle includes the WAV recordings, per-stage transcripts, and active scenario context (callsigns, fixes, runways) — no other YAAT state is included. Attach the bundle to a GitHub issue and we'll feed it back into the pipeline.

Use **Export this recording…** on a single transmission if you only want to share one.

### Window State

YAAT remembers window size and position for the main window and all pop-out windows across sessions. Pop-out state (which views are in separate windows vs. tabbed) is also persisted.

### Updating YAAT

Installed builds check for a new release shortly after startup and show a banner across the bottom of the window when one is available — **Update now** downloads and installs it, then restarts YAAT; **Later** hides the banner until the next launch.

**Help → Check for updates…** runs the same check on demand and always tells you the result:

- **An update is available** — YAAT offers to download and install it right away. Decline and the banner stays up, so you can update later without checking again.
- **You're up to date** — confirms the version you're running.
- **This build doesn't update itself** — you're on a portable build or running from source. YAAT offers to open the [releases page](https://github.com/leftos/yaat/releases) so you can download the latest installer.
- **The check failed** — usually no network or GitHub being unreachable. The reason is shown, and the full error is in `yaat-client.log`.

---

## Glossary

| Term | Definition |
|------|-----------|
| **ARTCC** | Air Route Traffic Control Center — a facility managing a region of airspace (e.g., ZOA = Oakland Center, ZLA = Los Angeles Center) |
| **ATC** | Air Traffic Control |
| **CIFP** | Coded Instrument Flight Procedure — FAA database of instrument approaches, [SIDs](#glossary), and [STARs](#glossary) |
| **CRC** | Consolidated Radar Client — the [VATSIM](#glossary) radar client that students use to work scopes |
| **ERAM** | En Route Automation Modernization — the FAA's center radar system |
| **FRD** | Fix-Radial-Distance — a compact format for specifying a point in space relative to a navigation fix (see [COMMANDS.md](COMMANDS.md#fix-radial-distance-frd)) |
| **IAS** | Indicated Airspeed — the speed shown on the aircraft's airspeed indicator, before wind correction |
| **IFR** | Instrument Flight Rules — flight conducted under instrument procedures and ATC separation |
| **METAR** | Meteorological Aerodrome Report — a standardized weather observation format |
| **ODP** | Obstacle Departure Procedure — the FAA's takeoff obstacle clearance procedure for a runway, from the textual takeoff minimums; `CTO ODP{runway}` flies it |
| **RPO** | Remote Pilot Operator — a YAAT user who controls simulated aircraft |
| **SID** | Standard Instrument Departure — a published departure procedure with waypoints and altitude/speed constraints |
| **STAR** | Standard Terminal Arrival Route — a published arrival procedure |
| **STARS** | Standard Terminal Automation Replacement System — the FAA's terminal radar system |
| **TCP** | Terminal Control Position — a sector identifier in STARS (e.g., "2B" = subset 2, sector B) |
| **VATSIM** | Virtual Air Traffic Simulation Network — a community for online ATC and pilot simulation |
| **VCOA** | Visual Climb Over the Airport — an obstacle departure option: climb in visual conditions over the airport to a published altitude, then proceed on course; `CTO VCOA{runway}` flies it |
| **VFR** | Visual Flight Rules — flight conducted visually without instrument procedures |
| **vNAS** | Virtual National Airspace System — VATSIM's infrastructure for facility data, nav data, and scenarios |
