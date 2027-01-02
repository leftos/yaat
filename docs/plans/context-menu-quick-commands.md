# Context-menu quick commands

The aircraft right-click menus on the radar, ground and aircraft-list views offer nearly every command at once. This plan replaces that with a short flat list of **quick commands** chosen by the aircraft's **situation**, with the full tree one level down under **All Commands**, and lets the user edit each situation's list persistently. Both terms are in [`CONTEXT.md`](../CONTEXT.md).

## Where it stands

- Steps 1-3 and 6 have landed on `feat/context-menu-quick-commands`.

  The radar (`RadarView.ContextMenus.cs`), ground (`GroundView.axaml.cs`) and aircraft-list (`DataGridView.axaml.cs`) menus all build through one `AircraftMenuBuilder` (`src/Yaat.Client.Core/ContextMenus/`): the icon strip, the situation's quick commands (`QuickCommandDefaults`, filtered by `AircraftCommandApplicability`'s `Shows*` / `Widens*` rules through `QuickCommandResolver`), then All Commands in a fixed order with phase hiding kept.

  `ContextMenuProfileService` is gone. [`docs/client-context-menus.md`](../client-context-menus.md) describes the menu as it is.
- Still shared: `FavoritesContextMenu` and `MainViewModel.BuildRpoMenuItems`. Steps 4, 5 (stored per-situation lists and their Settings editor) and 7 (docs) are open.
- The phase reaches the client as the string `AircraftDto.CurrentPhase` (the phase's `Name`); some names are dynamic (`Holding Short {target}`, `Following {cs}`). The server also sends `AircraftDto.Situation` (step 1, shipped): `SituationClassifier` in `src/Yaat.Sim/Situation/`, described in `docs/training-hub-contract.md`; step 3's quick lists read it, with the situation flags and `NextCrossingRunway` beside it.

## Decisions (user 2026-09-28)

- **Granularity: situations, not raw phases.** About 20 named situations, each mapping a set of phases plus DTO flags.
- **Flight rules are a runtime filter, not separate lists.** Each situation has one list; every entry carries *Both* / *IFR only* / *VFR only*, defaulted from the catalog item and overridable per entry in the editor, evaluated against `FlightRules` when the menu opens.
- **An entry is a catalog item or custom text.** Catalog items are stable IDs for today's menu items and submenus (keeping the pickers, smart runway defaults and applicability predicates); custom text is a command template with the same substitution as Favorites.
- **Inapplicable entries are hidden**, not disabled. An issued clearance hides itself and shows its cancel entry instead.
- **Top level:** header, `Command…`, the quick commands, then Track ▸, Data Block ▸, Squawk ▸, Display ▸, Favorites ▸, All Commands ▸, then Delete and the RPO items. Ask pilot, Coordination and Sim Control move under All Commands.
- **One shared builder** for radar, ground and the aircraft list, and one quick-command config shared by all three. It is view-agnostic so YAAT Scope ([yaat-scope/README.md](./yaat-scope/README.md)) reuses it for its aircraft menu; like YAAT Scope's field actions, every entry resolves to command text sent through `SendCommandAsync`.
- **Storage: global per user, exportable.** Only the situations the user changed are stored in `preferences.json`, so improved defaults reach users who haven't customised. Import/export to a file like `*.yaat-verbs.json`.
- **Editor:** a Quick Commands section in Settings: situation list on the left, the ordered entry list on the right (add from catalog, add custom text, reorder, flight-rules filter per entry), with **Reset this situation** and **Reset all**.

## Default situations

Reviewed by `aviation-sim-expert` against 7110.65 / AIM (2026-09-28). Order is most frequent first. `▸` is a submenu or picker, `…` prompts for input.

| # | Situation | Matches | Default quick commands |
|---|---|---|---|
| 1 | At parking | AtParking | Push back ▸, Taxi preset ▸, Draw taxi route…, Push back to…, Check release window |
| 2 | Pushing back | Pushback | Hold position, Push route… |
| 3 | Holding on ground | HoldingInPosition / AfterExit / AfterPushback | Resume taxi, Draw taxi route…, Follow…, Give way…, Cross runway (when holding short of a runway), Push back past… |
| 4 | Taxiing | Taxiing, ground Following | Hold position, Hold short of…, Cross runway (next hold-short is a runway), Follow…, Give way…, Break conflict, Cleared for takeoff ▸ (only nearing the departure runway's hold line), Push back past… |
| 5 | Holding short | `Holding Short *` | Departure runway: Cleared for takeoff ▸, Line up and wait. Any other runway: Cross runway, Resume taxi. A taxiway or spot: Push back past… |
| 6 | Lined up | LineUp, LinedUpAndWaiting | Cleared for takeoff ▸, Cancel takeoff clearance (once cleared), Exit left/right, Draw taxi route… |
| 7 | Departing | Takeoff (airborne), InitialClimb, DepartureProcedure | Fly heading ▸, Maintain ▸, Climb via SID (IFR, SID assigned), Direct to…, Speed ▸ |
| 8a | IFR enroute / climbing | airborne IFR, no special phase, not inbound | Fly heading ▸, Maintain ▸, Direct to…, Speed ▸, Hold ▸, Cross fix |
| 8b | IFR arrival | airborne IFR inbound to destination, not on an approach | Descend via STAR (IFR), Maintain ▸, Speed ▸, Fly heading ▸, Direct to…, Expect approach…, Hold ▸ |
| 8c | VFR flight following | airborne VFR, not in or near the pattern | Report traffic in sight, Fly heading ▸, Maintain ▸, Direct to…, Enter left / right downwind, Enter left / right base, Make straight-in (these five only with no destination) |
| 9 | Approach | ApproachNavigation, InterceptCourse, ProcedureTurn | Cleared approach ▸ (hidden once cleared), Maintain ▸, Speed ▸ (hidden inside FAF / 5 NM), Report field in sight, Cleared visual ▸ (IFR, after field in sight), Cleared to land |
| 10 | Holding | HoldingPattern, VfrHold | Exit hold, Cleared approach ▸, Direct to…, Maintain ▸, Expect further clearance time |
| 11 | Pattern | pattern phases | Cleared to land, Option / Touch-and-go (after CTL for IFR), Follow… / sequence, Extend, Make short approach, 360 L/R, Turn base, Go around |
| 12 | Final | FinalApproach | Cleared to land (hidden once cleared), Go around, Cancel landing clearance, Reduce to final approach speed |
| 13 | Rollout / exit | Landing, RunwayExit, ClearRunway | Exit left/right (once decelerating), Cross runway, Hold short of…, Draw taxi route… |
| 14 | Go-around | GoAround | Fly heading ▸, Maintain ▸, Cleared approach ▸ (once it has an altitude to maintain until established), Enter downwind ▸ (VFR) |
| 15 | Live traffic | `IsLiveTraffic` | Assume control, Assume and track |
| 16 | VFR arrival, inbound | airborne VFR inbound to destination, not yet in the pattern | Enter L/R downwind ▸, Enter base ▸, Straight-in, Report N-mile / at fix, Cleared to land, Follow… |
| 17 | VFR departure, leaving the pattern | airborne VFR departing, not staying in the pattern | Fly heading ▸ / on course, Maintain ▸, Report at fix, Make L/R closed traffic |

For a VFR aircraft, "Maintain ▸" in these rows is the VFR "Altitude…" picker (Maintain, At or above, At or below), which Pattern, Final and VFR arrival also list just before Land; IFR aircraft keep Maintain.

Review notes that drive predicates:

- Final (12) offers no exit instruction: 7110.65 §3-10-9 note says exit instructions should not normally be issued before or immediately after touchdown. Rollout (13) shows exits only once decelerating.
- A visual approach clearance follows the pilot's report of the airport or runway in sight (§7-4-3.a).
- An approach clearance goes to an aircraft established on a published segment or given an altitude to maintain until established (§4-8-1).
- Runway crossing needs an explicit clearance (§3-7-2); a hold-short of a runway the aircraft only crosses offers no takeoff or LUAW.
- LUAW's predicate covers the §3-9-4 restrictions (e.g. intersection LUAW at night).
- Speed adjustments stop inside the FAF or 5 NM from the runway, whichever is closer (§5-7-1).
- Initiate handoff is not a quick command: the top-level Track ▸ covers it.
- Sim-only actions (Break conflict, Check release window) come after the instructions a controller would give.

## Open questions

- Several predicates need data the client may not have: nearing the departure runway's hold line (4), whether the hold-short runway is the departure runway (5), inbound vs enroute (8a/8b, 16/17), inside FAF / 5 NM (9), decelerating on rollout (13), field in sight reported (9). Each needs either a derivation from existing DTO fields or a new field (per `training-hub-contract.md`). Field in sight reported (9) is already sent, as `SituationFlags.HasReportedFieldInSight`.
- Decided (user 2026-09-29): the server classifies. Yaat.Sim computes the situation from the phase object and aircraft state, and `AircraftUpdated` carries it as a `Situation` enum field, so a phase rename is a compile error and the predicates that need server data live beside the classifier. Step 1's classifier is therefore a Yaat.Sim class, and the field follows `docs/training-hub-contract.md`.

## Step 1 rulings

- **Landing** (user 2026-09-29): step 1 lands on `main`; steps 2–7 live on `feat/context-menu-quick-commands`, opened when step 2 starts.
- **Phase names**: `HPP-L`, `HPP-R`, `HPP`, `HoldingAtFix` and `ProceedToFix` are live (`VfrHoldPhase.Name`); only `Pushback to Spot` is dead (`PushbackPhase.Name` is always `Pushback`) — step 1 deletes it from `AircraftCommandApplicability`, `AircraftStatusDescriber` and the two tests that pin it. The table's "LineUp" is `LiningUp` and "ApproachNavigation" is `ApproachNav`. `HoldingShortPhase` and `RunwayHoldingPhase` both map to Holding short.
- **Shape**: `enum AircraftSituation` (`Unknown = 0`, the fallback, sent as a number) and a static `SituationClassifier.Classify(AircraftState)` in Yaat.Sim, switching on the current phase's type. A reflection test fails when a concrete `Phase` subclass maps to `Unknown`.
- **Precedence**: live-traffic shadow first; then the phase type; then, for an airborne aircraft with no mapped phase (or a turn, S-turn or other unmapped enroute phase), the flight-rules and inbound predicates. RPO state is not an input. A held taxi stays Taxiing (the Resume taxi entry's predicate handles the hold). One Holding short situation; takeoff vs cross is the entries' predicates.
- **Inbound** (aviation ruling; [J] is a judgement figure): `closing(x)` = track within 60° of the bearing to x [J] and GS > 40. IFR arrival = a STAR is active, or a destination runway is set, or the destination is within 40 NM [J] and closing, or closing while descending (VS ≤ −500 fpm, target ≥ 1,000 ft below) inside 3 NM per 1,000 ft above the field + 10 [J]; a local IFR flight (origin = destination) counts only the STAR, runway and descent tests.

  VFR inbound = destination within 20 NM (the Class C outer area, AIM 3-2-4) and closing, or a queued pattern entry, unless it departed that field under 3 min ago [J]; once inbound, a non-local VFR arrival stays inbound within 22.5 NM whatever its track. VFR departing = not inbound, within 10 NM of the origin [J] with track ≥ 120° off the bearing to it; no origin known: under 5 min since departure and below 3,000 ft AGL [J]. Otherwise enroute (IFR) or flight following (VFR). No destination: never an arrival except by STAR or runway. Approach, pattern and landing phases are classified before any of this.
- **Wire**: `Situation` is added to `AircraftStateDto` / `AircraftDto` (init properties, `required` on the server) and to `AircraftChangeTracker`'s fingerprint, since several inputs are not fingerprinted.
- The inbound rule's two time clauses (VFR inbound's "departed that field under 3 min ago" exclusion; VFR departing with no origin by "under 5 min since departure") need a liftoff time that `AircraftState` does not keep (only `HasBeenAirborne`, `SpawnedAtSeconds`), so step 1 leaves both out: no just-departed exclusion, and a VFR aircraft with no origin is flight following. Adding `AirborneAtSeconds` (set at liftoff, snapshotted) and sim time into `Classify` belongs to step 6.
- The step-6 predicates (nearing the departure hold line, inside FAF / 5 NM, decelerating on rollout) are not step 1's.

## Step 2 rulings

Exploration (2026-09-30): the three builders are `RadarView.ContextMenus.cs` (`OnAircraftRightClicked` ~:64, phase groups via `AddMenuGroup` ~:1235, ~185 leaves), `GroundView.axaml.cs` (~:493-873 plus helpers to ~:1607, ~50 leaves, gated on hard-coded phase strings at ~:742, 756, 796, 804, 819, 869) and the aircraft list (`DataGridView.axaml.cs` ~:170-279 builds the menu, `DataGridView.ContextMenu.cs` the items, ~35 leaves).

The list sends raw text through `vm.Connection.SendCommandAsync`, the other two through ~130 typed view-model wrappers.

Every leaf ends in command text. `Yaat.Client.Core` already references Avalonia (MenuItem is usable there), but `AircraftModel`, `AircraftCommandApplicability` (22 public and 4 internal predicates) and the view models live in `Yaat.Client`.

- **Catalog home** (user 2026-09-30): `Yaat.Client.Core/ContextMenus/`, behind a read-only `IMenuAircraft` (implemented by `AircraftModel`) and an `IMenuHost` (send, input/list/filtered-list/warp popups, command and note flyouts, flight-plan editor, draw route/taxi/push, canvas display toggles, measure, layout and navdata reads, favorites, RPO items, solo/VFR mode); `AircraftCommandApplicability` and its tests move to Core against `IMenuAircraft`. `AircraftModel` itself stays in `Yaat.Client`.
- **All Commands** (user 2026-09-30): one tree for all three views now, the two CTO submenus merged; this is a visible change, so the goldens are taken before the refactor and the unification is its own reviewed diff with the goldens re-recorded and the differences listed.
- **Stable IDs**: string constants, `<group>.<item>` (`tower.cto`, `heading.fly`, `ground.pushback`), append-only, since exported preferences carry them.
- **Goldens** (user 2026-09-30): a `MenuTreeSnapshot` walker in `Yaat.Client.UI.Tests` (headless `[AvaloniaFact]`, as `RadarContextMenuStateTests`, `GroundMovementMenuTests`, `DataGridContextMenuStateTests` do) over ~20 fixtures (one per situation and flight rule, plus live traffic, delayed spawn, relative selection) for each view, with the committed NavData and the KOAK layout pinned so the STAR, airway, approach, preset and pushback-spot submenus are stable.
- **Harness** (2026-09-30, from the brief-1 exploration): no builder populates a submenu lazily, but the radar pickers (`CreateListMenuItem`, `CreateFilteredListMenuItem`, `CreateInputMenuItem`) are header-only items whose values (approach ids, STARs, headings, runways) live in the click closure, so the STAR, airway and approach choices are not in the tree.

  Brief 1 therefore splits. **1a** is the seams, no behaviour change — an internal whole-menu builder extracted from each view's right-click handler (radar and ground `BuildAircraftContextMenu`, list `BuildAircraftMenu`), and a picker descriptor on each picker item (`Tag`: kind plus the item texts) that the walker prints.

  **1b** is the harness — `MenuTreeSnapshot` walks `Items` recursively and prints one line per node (indent, header text, `[disabled]`, `[checked]`, `separator`, `picker:list [a, b, …]` / `picker:input`; no commands or tooltips), plain text, LF, final newline, one file per view × fixture under `tests/Yaat.Client.UI.Tests/Goldens/menu/{radar,ground,list}/<fixture>.txt`.

  `YAAT_MENU_GOLDEN_REGENERATE=1` rewrites them and fails the run (the `RecordingCorpusRoutingCensusTests` convention). The radar and ground views are hosted in a shown `Window` whose `DataContext` is the `MainViewModel`.

  The UI test project links the committed NavData, CIFP, aircraft data and `oak.geojson` from `tests/Yaat.Sim.Tests/TestData` and loads them with `TestVnasData` (`YAAT_SKIP_CIFP_DOWNLOAD=1`), resetting the navigation database in each harness test since other UI tests replace it.

  Fixtures: one per `AircraftSituation` except `Unknown` (IFR and VFR where the situation allows both), live traffic assumable and surface-only, a delayed spawn (list only) and a relative selection (radar and ground), each also setting `Situation`. Favorites and RPO members are empty.
- **Brief 2 settled** (2026-09-30, from the brief-2 exploration; IDs by the user): one ID per action, prefixed by the All Commands group it sits in after the unification (`simcontrol.delete`, `ground.resume-taxi`, `tower.cto`), header-level items under `aircraft.` (`aircraft.command`, `aircraft.note`, `aircraft.edit-fp`).

  The Core files take the folder namespace `Yaat.Client.ContextMenus` (IDE0130 is a build gate; the singular `ContextMenu` shadows Avalonia's `ContextMenu` type in every `Yaat.Client.*` file, 42 CS0118 errors), with the `using` edits at each caller. Brief 2 landed on the feature branch (7f515e14); `IMenuHost.SendAsync` takes `(callsign, command, initials)`, the order of `ServerConnection.SendCommandAsync`.

  `IMenuAircraft` is the 11 members the predicates read (`IsLiveTraffic`, `AssumedFromLiveTraffic`, `IsOnGround`, `IsHeld`, `HasQueuedPatternEntry`, `FlightRules`, `CurrentPhase`, `AssignedRunway`, `PhaseSequence`, `LandingClearance`, `PendingLandingClearance`) and grows as briefs 3–6 move groups that read more.

  `IMenuHost` likewise starts with the one send operation and grows per brief (the ~130 view-model wrappers are one-line command texts the catalog will own, so none becomes a host member).

  `MenuPickerDescriptor` moves to Core in brief 2. The applicability predicate reads the aircraft and a `MenuContext` (callsign, initials, previous selection, solo mode, VFR-for-IFR mode). The flight-rules tag is the editor's default filter, independent of the predicates. The predicate tests stay in `tests/Yaat.Client.Tests`, building `AircraftModel`. `RelativeTrafficActions` and `HoldShortMenuHelper` move with their groups. The predicate count is 22 public, 4 internal.
- **Brief 3 split** (2026-09-30, from the brief-3 exploration): **3a** (landed) moved live traffic, track, squawk, ask pilot, coordination and favorites to `MenuCatalog` + `SharedMenuGroups` with `RadarMenuHost`/`ListMenuHost`; the ground view is untouched (brief 5; it reaches the live-traffic items through `LiveTrafficMenuItems`).

  Per-view differences stay until brief 7 through a `MenuView` argument: radar-only input pickers (handoff, point out, squawk code, custom say), radar Ident `ID` vs list `IDENT`, `MenuView.Ground` taking the list variants.

  The catalog delegates take a nullable aircraft (the radar builds these groups with no aircraft model). The header stays view-side. **3b**: data block, sim control and display (radar), the list's Edit flight plan and Delete; display state reaches the catalog through new `IMenuHost` members.
- **Brief 3b settled** (2026-09-30, from the 3b exploration; IDs by the user; 3b-1 and 3b-2 landed on the feature branch as 762f883e and fc44e584): 3b splits into **3b-1** and **3b-2**.

  **3b-1** is data block (`datablock.scratchpad`, `datablock.note`, `datablock.temp-altitude`, `datablock.cruise`, `datablock.annotate`), sim control (`simcontrol.warp`, `simcontrol.delete`), the list's Delete (the same `simcontrol.delete` entry, appended top-level; placement and separators stay view-side, so the radar's surface-shadow top-level Delete uses it too) and the list's Edit flight plan (`aircraft.edit-fp`). **3b-2** is the radar Display group.

  Display IDs are one per submenu or toggle: `display.mini-datablock` (Mini/Full label by state), `display.reset-datablock-position`, `display.nav-route` (Show/Hide), `display.measure` (from/to), `display.leader-direction`, `display.jring`, `display.cone`, `display.blank`, `display.unblank`.

  Display state is read through `IMenuHost` queries at build time (`IsMinified`, `HasManualDataBlockOffset`, `IsPathShown`, a measure label query), with a matching action member each; the host owns the measure view and units, so the ground view can supply its own in brief 5. Warp reads heading, altitude and indicated airspeed through new `IMenuAircraft` members, the 0 → 360 heading clamp in the catalog, and opens through an `IMenuHost` warp-popup member.

  Command text uses `MenuContext.Initials`, not a click-time `GetInitials()`. The 3b group methods take no `MenuView` argument (none differs by view). Every brief that adds an `IMenuHost` member also edits `LiveTrafficMenuItems.cs`, whose `SendOnlyMenuHost` is the third implementation beside the two in `ContextMenuHosts.cs` and the test's `RecordingMenuHost`.
- **Brief 4 settled** (2026-09-30, from the brief-4 exploration; IDs by the user; 4a landed on the feature branch as 93a82132, deleting `RadarView.ShowFilteredListPopup`'s optional parameter; `AddMenuGroup` still takes six parameters and drops `vm` in 4c).

  The radar's flight groups live in `RadarView.ContextMenus.cs` (heading, altitude, speed, navigation with Draw route, hold, approach with Report when…, procedures, tower with Cleared for takeoff, pattern). The list and ground views build only the Tower leaves, so brief 4 moves the radar's variants and leaves the others to briefs 5–7.

  The `IMenuHost`/`IMenuAircraft` fan-out (each host member lands in `RadarMenuHost`, `ListMenuHost`, `SendOnlyMenuHost` and the test's `RecordingMenuHost`) makes it three briefs: **4a**, **4b** and **4c**.

  **4a** is pickers and flat groups (heading, altitude, speed, navigation, Draw route, hold) with the host popups (`ShowListPopup`, `ShowFilteredListPopup`, `FixNames`, `GetFieldElevation`, `EnterDrawRoute`), the `IMenuAircraft` members the groups read (`NavigatingTo`, `AssignedHeading`, `AssignedAltitude`, `AssignedSpeed`, `FiledAircraftType`, `Destination`, `Departure`, `Route`, `ActiveApproachId`, `ExpectedApproach`, `RouteFixNames()`) and `LabeledValue` moved to Core.

  **4b** is approach and procedures (navdata-reading; `RunwayDesignatorComparer` moved to Core), split (2026-09-30) into **4b-1** approach and **4b-2** procedures.

  **4b-1** landed as 5fd08e21: the runway-ends helper is Core's `RunwayDesignators.ForAirport`, used by the pattern entry too; an "(other)" companion is an `internal static MenuCatalog.Build…Other` sharing the entry's ID; entry labels carry no ellipsis, the input tier adds it.

  **4b-2** landed as bbc023d7: cross fix, depart fix and join airway share one one/many/input builder, and every "(other)" companion goes through `SharedMenuGroups.AddCompanion`; the radial leaf stays a plain filtered-list descriptor whose pick opens the bearing input; cross/depart fix keep their own route-fix shape, not 4a's `FixPicker`.

  **4c** is tower and pattern (`RadarContextMenuStateTests`' direct builder calls move onto the Core groups), split (2026-09-30, from the 4c exploration) into **4c-1** tower and **4c-2** pattern.

  **4c-1** landed as 98e89671: 13 `tower.*` entries and `SharedMenuGroups.Tower(ac, context, host)`; no `MenuView` parameter yet, since only the radar uses `tower.cto` until briefs 5–7; the CTO children carry no IDs; force landing's solo check and the VFR-option mode check are lambdas in the entries' applicability; `RecordingMenuHost` moves to its own test file; the six Tower state tests pass `VfrCommandsForIfr.None` explicitly.

  **4c-2** landed as 189ff97f: 18 `pattern.*` entries and `SharedMenuGroups.Pattern`: the entry default is the raw `AssignedRunway`, its runways `RunwayDesignators.ForAirport(Destination, else Departure)`, kept apart from the visual-approach helper; the input tier sends `{cmd} {input}` untrimmed and a blank as the bare verb, as today; the maneuver phase gates are lambdas in `MenuCatalog`.

  4c-2 deletes the last callers of `CreateListMenuItem`, `CreateInputMenuItem`, `ListPickerTexts`, `NullIfEmpty`, `AddManeuverGroup` and the radar's `VfrCommandsForIfrMode`, and drops `vm` from `AddMenuGroup` and `AddAircraftCommandGroups`. The two Pattern state tests move like 4c-1's. Named tests cover every phase gate, the input and leaf-only entry tiers and the Departure fallback, since goldens print no commands.

  Rulings: picker tiers (filtered list / list / input by the data present at build time) stay in Core against `IMenuHost.FixNames` and `NavigationDatabase.Instance`, so the descriptors are unchanged; runway-suffixed labels use the build override (the `BuildNavRoute` precedent); `tower.cto` is one ID with a `MenuView` branch until brief 7; Draw route is catalogued as `navigation.draw-route` in 4a.

  Report when… and Stop reporting are structure built by `SharedMenuGroups` (the Track precedent), their leaves are entries; `MenuContext`'s VFR-mode fallback stays `EnterFinalOnly` and the un-attached tests pass their mode explicitly; each brief deletes the `RadarViewModel` wrappers it leaves without a caller; the heading picker keeps its true-heading seed and magnetic label; `RouteFixNames()` is not memoized.

  No golden is regenerated in brief 4.

  IDs: `heading.{present,fly,turn-left,turn-right,turn-left-degrees,turn-right-degrees}`, `altitude.maintain`, `speed.{assign,custom,normal,final-approach}`, `navigation.{direct-to,append-direct-to,draw-route}`, `hold.{present-left,present-right,fix-left,fix-right}`.

  Approach IDs: `approach.{cleared,join,cleared-straight-in,join-straight-in,cleared-force,join-force,join-final-course,expect,cleared-visual,report-field-in-sight,report-traffic-in-sight,report-base,report-final,report-crosswind,report-downwind,report-n-mile-final,report-at-fix,report-off-base,report-off-final,report-off-crosswind,report-off-downwind,report-off-all}`.

  Procedures and tower IDs: `procedures.{join-star,climb-via-sid,descend-via-star,cross-fix,depart-fix,ptac,join-airway,join-radial-outbound,join-radial-inbound}`, `tower.{line-up-and-wait,cto,cancel-takeoff,cleared-to-land,force-landing,cleared-option,touch-and-go,stop-and-go,low-approach,go-around,cancel-landing,exit-left,exit-right}`.

  Pattern IDs: `pattern.{enter-left-downwind,enter-right-downwind,enter-left-base,enter-right-base,enter-final,turn-crosswind,turn-downwind,turn-base,extend,short-approach,normal-approach,left-360,right-360,left-270,right-270,plan-270,cancel-270,circle-airport}`.
- **Brief 5 settled** (2026-09-30, from the brief-5 exploration; IDs by the user). The Ground View's menu (`GroundView.axaml.cs` `BuildAircraftContextMenu` → `AddSimulatedAircraftItems`, `AddDisplayItems`) splits in two:
  - **5a: plain sends, gates and the ground host.**
    - Adds a `MenuView View` field on `MenuContext`, since entry delegates need it, and edits every `new MenuContext(` caller.
    - Adds the `IMenuAircraft` members `Callsign`, `HasActiveTaxiRoute` and a CFR-window flag.
    - Adds new predicates in `AircraftCommandApplicability`, each pinned in `AircraftCommandApplicabilityTests`: `CanResumeFromHoldShort`, `CanCrossRunway`, `CanCheckReleaseWindow`, `CanBreakConflict`. The ground's LUAW, CTO and cancel-takeoff gates are private `MenuCatalog` helpers behind `View == Ground`. The ground relative items gate through Core's `RelativeTraffic.OffersGroundRelative`.
    - Adds a `GroundMenuHost` beside the radar and list hosts. `LiveTrafficMenuItems.cs` and its `SendOnlyMenuHost` are deleted, so there are still four `IMenuHost` implementations.
    - Moves only `HasRelativeContext` and `ShouldOfferGroundActions` of `RelativeTrafficActions`, together with `HoldShortMenuHelper`, to Core against `IMenuAircraft`. `ShouldOfferFollow` stays radar-side.
    - The ground's plain leaves move to the catalog.
    - Deletes the orphaned `GroundViewModel` wrappers and `GroundView.VfrCommandsForIfrMode()`. The ground context keeps its `None` fallback.
    - Re-points `Issue229TakeoffMenuRunwayTests` and `GroundContextMenuHoldShortTests`.
  - **5b: the host-answered submenus and the display items.**
    - Covers pushback face and pushback to, preset taxi routes, hold short with its eager preview route, and follow and give way. These go through a Core `MenuCommandChoice(Label, Command, Preview)` and host data queries, gated by the new predicates `CanFollowBehind`, `CanGiveWayTo` and the Taxiing-only hold-short gate.
    - Adds `EnterPushRoute` and `SetRoutePreview` to the host.
    - Catalogues `display.taxi-route` (`TaxiRouteDisplayMode` moves to Core) and `display.hide-datablock`, with host members. The ground keeps the label "Reset datablock position" through a `View` branch.
    - Adds ground Measure through `display.measure`.
    - Deletes the remaining ground builders, re-points `GroundMovementMenuTests`, and corrects `docs/ground-rendering.md` (~:221), which retires the backlog line about its phase-string gates.
  - Behaviour is unchanged in both halves, and the 27 ground goldens stay byte-identical. The ground keeps its own takeoff, LUAW and cancel-takeoff gates, and its `tower.cto` labels, modifier set, runway-bearing header and no Custom input. Each of these is a `View == Ground` branch on the existing ID until brief 7. The landing block keeps the ground order `TG, SG, LA, COPT`. Hold position sends `HP` as today, and brief 6/7 unify it with the list's `HOLD`.
  - IDs, verbatim: `ground.{pushback,pushback-face,pushback-to,push-route,hold-position,resume-taxi,hold-short,cross-runway,follow,give-way,break-conflict,taxi-preset,draw-taxi-route,relative-follow,relative-give-way}`, `coordination.check-release-window`, `display.{taxi-route,hide-datablock}`. Reused IDs: `tower.*` (with view branches for `cto` and `line-up-and-wait`), `livetraffic.*`, `simcontrol.delete`, `favorites.menu`, `display.measure` and `display.reset-datablock-position`.
  - 5b, brief 6 and step 6b all grow `IMenuAircraft` and the host files, so they follow 5a in order.
  - **5b split** (exploration 2026-10-01; ten source files): **5b-1** the display items and Measure (`TaxiRouteDisplayMode` to `Yaat.Client.ContextMenus`, `display.taxi-route`, `display.hide-datablock`, the ground "Reset datablock position" branch, Measure from `display.measure` in the header position), proved by the unchanged goldens; **5b-2** the host-answered submenus.

    The ground goldens show no Follow, Give way, Hold short or pushback-face items (single-aircraft fixtures), so 5b-2 adds characterization tests on today's builders first.

    Rulings from "behaviour unchanged": the follow and give-way entries are called from both the parking/taxi and the hold positions with a phase subset each; pushback faces are a companion helper returning the flat items (the `BuildPatternEntryOther` shape).

    The host returns finished commands for presets, push-to and hold-short, Core formats `FOLLOWG`/`GW` from the callsign; the hold-short gate is its own `CanHoldShort` predicate, `phase == "Taxiing"` exactly; the preview hover is not cleared on pointer exit, as today; `GroundMovementMenuTests` calls the Core group directly with a `GroundMenuHost`.

    The radar and list hosts throw `NotSupportedException` for the ground-only members.
- **Brief 6 settled** (exploration 2026-10-01): the list's remaining view-side items are its ground, tower and landing block (`DataGridView.ContextMenu.cs` `AddPhaseAwareItems`/`AddLandingItems`), the delayed-spawn menu (Spawn now, Change spawn delay ▸ with presets and a custom `TextBox`, Delete) and the multi-select "Assume selected live traffic (N)".

  Split: **6a** the list's ground/tower/landing block plus the missed-approach mapping (landed on the feature branch as d156cd1b); **6b** delayed spawn (landed as 2b99de39; `spawn.delay` is a host-built entry like the pushback faces, its submenu built by `MenuCatalog.BuildSpawnDelay`); **6c** multi-select (landed as 8d2e4678; a list-only `IMenuHost.AssumeSelectedLiveTrafficAsync`, the group `SharedMenuGroups.AddAssumeSelected`); **6d** dead code and the docs.

  Rulings from "behaviour unchanged" and the brief-5 precedent: every list difference is a `View == List` branch on the existing ID until brief 7.

  These are `HOLD` (not `HP`), its wider gates (LUAW/CTO/CTOC while taxiing with an assigned runway, Resume taxi from a hold-short with no route requirement, Cross and Check release window without `IsControllable`), the held-runway LUAW/CTO labels (shared with the ground's label rule), the bare `CTO` leaf, and the list order (its own `SharedMenuGroups.AddListAircraftCommands`).

  The header and `BuildRpoMenuItems` stay view-side; `IsDelayed` stays off `IMenuAircraft`; the custom-delay `TextBox` closes the menu the delayed-spawn group is handed (as today), no host member; `AddSimulatedAircraftItems` stays as the characterization seam.

  IDs (user): `spawn.now`, `spawn.delay` (presets and the custom box carry no IDs), `livetraffic.assume-selected` ("Assume selected live traffic (N)"); the delayed Delete reuses `simcontrol.delete`.
- **Briefs** (each ≤6 files, in order): (1) the golden harness on today's code; (2) Core scaffolding — IDs, `MenuCatalogEntry`, `IMenuAircraft`, `IMenuHost`, the predicates moved; (3) the shared and simple groups (header, favorites, live traffic, track, data block, squawk, ask pilot, coordination, sim control, display) with the radar and list moved.

  Then (4) the flight groups (heading, altitude, speed, navigation, hold, approach, procedures, tower, pattern) with the radar host adapter and `RadarView.Popups`; (5) the ground groups and host.

  Then (6) the list's delayed-spawn and multi-select items, then the dead per-view code deleted (after brief 5 that is `DataGridView.ContextMenu.cs` and the uncalled `RadarViewModel.AppendForceDirectToAsync` / `GroundViewModel.TaxiToNodeAsync`; the radar and ground map-menu helpers are live); (7) the unification, goldens re-recorded.

  5 and 6 may run in either order.
- **Brief 7 settled** (exploration 2026-10-01 on the feature branch @ ad374b5f; the per-view table is rows 1–19 of that report, `MenuView` branches in `MenuCatalog.cs`/`SharedMenuGroups.cs`, plus three structural differences outside any branch: which groups a view builds, the radar's `ContextMenuProfileService` hiding, and uncatalogued view-side items). Rulings:
  - **All Commands is one catalog and one builder, filtered per surface by applicability** (user): an entry the surface's host cannot serve (a radar-only picker, display state) is hidden, the hosts stop throwing `NotSupportedException`, and flight groups the list and ground can send as plain commands appear there.
  - **Every applicable group shows** (user): `ContextMenuProfileService`'s phase hiding leaves All Commands; per-situation hiding is step 3's quick lists, which retire the service. Superseded by 7e-3's "Phase hiding stays" and step 3's option B: All Commands keeps one fixed group order with the phase hiding.
  - **Commands:** `HOLD` (not `HP`) and `IDENT` (not `ID`), the canonical names in `CommandRegistry`/`COMMANDS.md` (from the docs).
  - **Takeoff gates: what the sim accepts, never once rolling** (user): CTO at a hold-short, taxiing with a runway (7110.65 §3-9-10), lined up, and LiningUp (the sim accepts a mid-line-up upgrade); LUAW at a hold-short or taxiing with a runway; cancel takeoff in LiningUp, lined up, Takeoff. Labels name the held runway, else the assigned one (one held-runway helper).
  - **Resume taxi** is offered only where `HoldingShortPhase.CanAcceptCommand` accepts it, and the release-window and Cross gates keep `IsControllable` (from the "never offer what the sim refuses" rule, line 155).
  - **The takeoff submenu is the radar's on every view** (user): the one `TakeoffFlyout` shape (VFR: an Initial altitude box, then Cleared for takeoff, the closed-traffic, straight-out, crosswind, downwind and 45° turnout departures, Fly heading, On course and Turn direct rows; IFR: Cleared for takeoff, Fly heading, Fly runway heading), a runway-bearing header, and Custom input wherever the host has one (the ground host gains an input popup); the list's bare CTO leaf goes.
  - **Landing order: the radar/list order** (user): CLAND, CLANDF, COPT, TG, SG, LA, GA, CLC, with separators between blocks.
  - **Relative items catalogued** (user): airborne pairs get report-in-sight and `FOLLOW`, ground pairs `GW` and `FOLLOWG`, on every view whose host serves them.
  - **"Reset datablock position"** on both canvases (user).
  - **Header and footer unified** (user): the em dash, Command… and Note… on every view, HFR release and the release-window check catalogued, Delete and Unassume at the foot of every menu, Measure in the Display group wherever the host serves it.
  - **7c settled** (exploration 2026-10-01 @ cf0875d8): one builder, the radar's `BuildClearedForTakeoff`, on every view; `BuildGroundClearedForTakeoff`, `BuildListClearedForTakeoff` and the two ground modifier arrays go, and the ground's VFR labels become the radar's. Header `"Cleared for takeoff" + DisplaySuffix(HeldRunway(ac))` on every view (bare designator, the `Line up and wait 28R` precedent; no suffix when no runway is known).

    Children: the `TakeoffFlyout` rows (see `docs/client-context-menus.md`, Cleared for takeoff flyout), a separator, Custom… The catalog asks a new `IMenuHost.HasInputPopup` (7e's host-capability step generalises it) and hides the separator and Custom where it is false.

    The ground and the list serve input (user: the list too) through the code-built `TextEntryPopup` that Command… and Note… already use, the list host taking the menu's flyout anchor; a blank submit sends nothing, as the radar popup does today.

    Split **7c-1** the shape with `HasInputPopup` true on the radar only (goldens and tests re-pinned), **7c-2** the ground and list input popups (`HasInputPopup` true there, ground and list goldens re-pinned). **7c-1 landed** as 22b6d20a, **7c-2** as dbd70d60 (`Views/InputFlyout.cs` on `TextEntryPopup`, which now leaves out an empty title row; `ListMenuHost` takes the menu's flyout anchor).
  - **7d settled** (exploration 2026-10-01 @ dbd70d60; "Reset datablock position" was already done by 7a).

    Split, in order: **7d-1** footer and Measure (`SharedMenuGroups.cs`, the three views, `ContextMenuHosts.cs`): a separator, Unassume, Delete, then the RPO items at the foot of every menu (the ground's order; the list's Edit flight plan stays in its command block; the delayed-spawn menu keeps its own foot).

    The radar's Sim Control submenu goes and Warp… becomes a flat item in the foot group above Unassume (user); ground Measure moves from the header to a flat item after the ground display items (the Display submenu is 7e's); `ListMenuHost.GetMeasureState` returns `None` instead of throwing.

    **7d-2a** header entries and host members, no view change (`MenuIds`, `MenuCatalog`, `SharedMenuGroups.AddHeader`, `IMenuHost` command and note flyout members — two methods, no capability flag, 7e generalises — `IMenuAircraft` `Note` and display type, `ContextMenuHosts`): IDs `aircraft.command`, `aircraft.note`; title `"{cs} — {DisplayAircraftType}"` everywhere (the filed type, the radar's), the bare callsign with no model.

    **7d-2b** the three views switch to the shared header; the radar's Data Block ▸ Note… (`datablock.note`) is dropped, the header Note… is the one entry (user).

    **7d-3** release items: `coordination.release-held`, label `Release (HFR)` sending `REL {cs}`, gated by a new `CanReleaseHeld` (`IMenuAircraft.IsHeldForRelease` and `IsControllable`, as `CanCheckReleaseWindow`); both it and "Check release window" sit in the header under the title on every view (user), the radar's view-side copies go (the radar's check now also needs `IsControllable`, per the "never offer what the sim refuses" rule); new held-for-release and CFR-window fixtures.

    **7d-4a** relative catalog: `relative.report-in-sight` (`RTIS {cs}`) and `relative.follow` (`FOLLOW {cs}`) beside the kept `ground.relative-*`; one `SharedMenuGroups.AddRelative` with the bold `↪ {sel}:` header, placed after the header on every view that passes a previous selection (radar, ground; the list passes none).

    The airborne pair shows only when **both** aircraft are airborne (user), FOLLOW still only after the selected aircraft reported the right-clicked one in sight (`RelativeTrafficActions.ShouldOfferFollow` moves into `RelativeTraffic`; airborne follow needs traffic in sight, ground follow does not). `RelativeTrafficActions.cs` is deleted.

    **7d-4b** the radar and ground views drop their view-side relative items. The radar's route-summary and hold-status rows stay radar-only view-side rows (7e decides).

    Goldens re-pinned per part with the diff reviewed; `USER_GUIDE.md` (~:296 list menu, ~:626/~:711 the reset label, ~:1551 Sim Control) and `docs/ground-rendering.md` (~:223 header Measure) follow in step 7's docs.

    **7d-1 landed** as a289e303: `SharedMenuGroups.AddFoot` (separator only when the menu does not already end in one, Warp…, Release to live feed, Delete) is called by all three views, each then appending `MainViewModel.BuildRpoMenuItems` (the RPO builder stays in `Yaat.Client`, out of Core's reach).

    Warp is gated by `MenuCatalog.CanWarp` (radar view and `AircraftCommandApplicability.IsControllable`, so never a surface shadow or a target with no aircraft model). The list's "Assume selected live traffic (N)" stays between Delete and the RPO items.

    Ground Measure is the last item of `AddGroundDisplay`, while the map-node menu's "Measure from here" (`GroundView.AddMeasureMenuItems`) is untouched. `ListMenuHost.MeasurePickOnAircraft` still throws (unreachable).

    The menu IDs keep their `simcontrol.*` names. Step 7's docs also owe: the list menu's new separator before the foot (`USER_GUIDE.md` ~:296) and "Release to live feed" moving from the list's command block into the foot.

    **7d-4 (a and b together) landed** as eb8eafe2: `relative.report-in-sight` and `relative.follow` beside the kept `ground.relative-*`, all built by `SharedMenuGroups.AddRelative` (no header or separator when nothing applies) at the old position on both views (after Favorites and the assume block; the ground call stays inside `AddGroundAircraftCommands`), so every golden is unchanged.

    Airborne pair = both airborne, FOLLOW only after the selected aircraft reported the clicked one in sight (`RelativeTraffic.ShouldOfferFollow`); ground pair = both on the ground; a mixed pair gets neither. `IsControllable(selected)` sits inside `OffersGroundRelative` and the airborne gate.

    Item headers keep "{sel}: …", catalog labels are "Selected aircraft: report in sight" / "follow traffic". `RelativeTrafficActions`, the radar's `AddRelativeTrafficItems` and `RadarViewModel.ReportTrafficInSightAsync` are deleted; `USER_GUIDE.md` (~:524) and `docs/ground-rendering.md` updated.

    **7d-3 landed** as d52e1938: `coordination.release-held` (`Release (HFR)`, `REL {cs}` through `host.SendAsync`, gated by `CanReleaseHeld` = controllable and held for release, no on-ground term, so an airborne live-traffic shadow, which the sim auto-assumes, is offered it) and `coordination.check-release-window` are built by `SharedMenuGroups.AddHeader` after the title and the `titleRows`, Release first, no separator before them.

    The radar's view-side rows and the ground/list command-block check are gone, `RadarTitleRows` keeps only route summary and hold status; fixtures `held-for-release` and `cfr-window` add six goldens, the 81 existing ones unchanged; `docs/hold-for-release.md`, `COMMANDS.md` and `USER_GUIDE.md` (~:995) already say "under the title on every view".

    **7d-2 (a and b) landed** as 20490525: `SharedMenuGroups.AddHeader` (title `"{cs} — {DisplayAircraftType}"`, the bare callsign when the type is null or blank; a required `titleRows` list between the title and the first separator, where the radar passes its route-summary, hold-status and release rows until 7d-3/7e and the others pass none; Command… and Note… with the Unicode ellipsis).

    `IMenuHost.ShowCommandFlyout(callsign, initials)` (sends through the host's VFR gate) and `ShowNoteFlyout(callsign, currentNote, send)` (keeps `NoteFlyout`'s contract). Favorites stays outside the header, added by each view after it; `datablock.note` deleted, and `MenuIds` now says a retired action's constant goes with its catalog entry (unreleased, no stored ID lists).

    Step 7's docs also owe `USER_GUIDE.md` ~:637 ("Radar right-click → Data Block → Note…" is now the header Note…). 7e should pick one ellipsis style for catalog labels (the header uses "…", the rest "...").
  - **7e settled** (exploration 2026-10-02 @ eb8eafe2; 87 goldens, 29 per view). One tree is the **radar's layout on every view** (user): each view builds the radar's groups in `ContextMenuProfileService` order (kept until step 3), gated by situation and host capability, so the ground and list gain the flight submenus.

    **Tower is a submenu everywhere** (user); the ground and list flat Tower blocks go. **Edit flight plan on every view** (user): the radar and ground hosts implement `OpenFlightPlanEditor`. **Ellipsis is U+2026** for every catalog label (user); `MenuCatalog.Ellipsis` becomes `"…"` and the `"..."` literals go.

    From precedent: `IMenuHost.HasInputPopup` becomes a `MenuHostCapabilities` flags enum (the plan's "7e generalises"), and an entry needing a capability its host lacks is hidden, never disabled (decision 2026-09-28), which retires the hosts' `NotSupportedException` members once nothing reaches them.

    Ground-only blocks (pushback, hold short, follow/give way, presets, draw taxi route) are hidden on hosts without `GroundMovement`; the `View == Radar` branches (handoff, point out, squawk code, custom say, Warp) become capability checks; the surface-shadow tree is the radar's (Track, DataBlock, Coordination, Display, foot), capability-gated.

    Delayed-spawn and the list's multi-select assume are inputs to the one builder; the radar's route-summary and hold-status rows move into Core as title rows over `IMenuAircraft`; the ground's flat display items become the Display submenu.

    Split: **7e-1** host capability, no golden change; **7e-2** the one surface-shadow tree (re-pins the three `live-traffic-surface` goldens); **7e-3** the one builder (retires `AddMenuGroup`, `AddAircraftCommandGroups`, `AddSurfaceShadowItems`, `AddSimulatedAircraftItems`, `AddCommandGroups`, `AddListAircraftCommands`, `AddGroundAircraftCommands`, `AddGroundDisplay`; re-pins most goldens); **7e-4** title rows into Core, the ground Display submenu, the ellipsis. Docs stay step 7.

    **7e-1 landed** as c650275f: `MenuHostCapabilities` (14 flags, one per `IMenuHost` member family; `EnterDrawRoute` is its own `DrawRoute` flag because the radar serves it, `FixNames` travels with `FilteredListPicker`), `MenuCatalogEntry.Requires` on 61 of 150 entries (a builder that forks by data carries the union of its tiers).

    `SharedMenuGroups.TryLeaf`/`TryAdd` hide an entry a host cannot serve, Cleared for takeoff keeps its own input-popup check (no `Requires`), Warp is gated by the flag alone; all 87 goldens unchanged.

    **7e-2 landed** as c8d9b1f4: `SharedMenuGroups.AddSurfaceShadow` (Track as `MenuView.Radar`, Data Block, Coordination, Display) on all three views, foot and RPO left to the caller; the ground's `display.taxi-route` and `display.hide-datablock` lead the shared Display, gated by capability only.

    Display's blocks go through `AddItemsAsBlock`, a separator only between non-empty blocks; the radar's `AddSurfaceShadowItems` is deleted; the ground and list `live-traffic-surface` goldens re-pinned (both gain Data Block and Display, and the list's Track gains Initiate handoff… and Point out…), the radar's unchanged.

    Step 7's docs also owe: the ground and list shadow menus in `USER_GUIDE.md`. **7e-3 settled** (exploration 2026-10-02 @ c8d9b1f4; user answers on 1, 4, 5):
    - **Phase hiding stays** (user): the one tree builds the groups in `ContextMenuProfileService` order with its per-phase hiding, so a ground-phase aircraft shows the ground block and Tower, no flight submenus; step 3's quick lists retire the service (this supersedes "every applicable group shows").

      Step 3 (option B, user) deletes the service, `ContextMenuProfile` and `MenuGroup` and keeps the hiding: All Commands builds Heading, Altitude, Speed, Navigation, Hold, Approach, Procedures, Tower, Pattern in that fixed order, and `AircraftMenuBuilder.HidesFlightCommands` leaves out all but Tower in a ground phase, a takeoff still on the ground, a landing roll and the touch-and-go variants.

      `MenuGroup` and `ContextMenuProfile` move to Core (`Yaat.Client.ContextMenus`) so the Core builder can take the profile; the service stays in the client.
    - **Plain ground sends show wherever they apply** (user): only the host-answered ground items (pushback faces / to / route, hold short, follow and give way, presets, draw taxi route) need `GroundMovement`; Push back, Hold position, Resume taxi, Cross and Break conflict follow their predicates on every view, so the radar gains them on ground aircraft.
    - **Pickers on every host now** (user): the ground and list hosts gain list and filtered-list popups and field elevation (`ListPicker`, `FilteredListPicker`, a new `FieldElevation` flag on `altitude.maintain`), so they get the radar's full flight submenus; a submenu left empty is omitted (one shared helper).
    - From precedent: the one builder calls `Display()` for every view in 7e-3 and `AddGroundDisplay` retires there (Display already leads with the ground items and holds Measure), so 7e-4 shrinks to title rows and the ellipsis; the ground-movement block sits after the relative items and before the profile groups, Tower after it; presets and Draw taxi route after the profile groups, before Track; Edit flight plan on every view (radar and ground hosts implement `OpenFlightPlanEditor`).
    - Split: **7e-3a** host capabilities, no golden change (`FieldElevation`, `OpenFlightPlanEditor` on radar and ground, `MenuGroup`/`ContextMenuProfile` to Core); **7e-3p** the ground and list pickers (popups and field elevation on `GroundMenuHost`/`ListMenuHost`, still no golden change since nothing builds those entries there yet).

      **7e-3b** is the one builder plus the radar swap; **7e-3c** the ground swap (in two parts, by test files); **7e-3d** the list swap; **7e-3e** delete `MenuView`, `MenuContext.View` and the `view` parameters.
    For 7e-3: `GetFieldElevation` throws on the ground and list hosts and has no flag (unreachable today because `altitude.maintain` also needs `ListPicker`); give it one before the ground or list builds an entry that calls it.
  - **Split:** 7a commands and the held-runway helper, labels and orders (no-golden first, then re-pins); 7b takeoff, LUAW, cancel, resume, cross and release gates; 7c the takeoff submenu shape with the ground input popup; 7d the header, footer and relative items; 7e one tree on every surface (host capability, then the builder over the whole catalog, retiring `AddMenuGroup` and the per-view builders); docs stay step 7.

    Each re-pins its goldens with `YAAT_MENU_GOLDEN_REGENERATE=1` and the diff reviewed. Step 3 starts after 7e.

    **7b landed** as cf0875d8 (Resume taxi gates on `HasActiveTaxiRoute`, since the sim refuses RES only at route-end bars; a held target counts as a runway only when runway-shaped, mirroring `HoldingShortPhase.IsRunwayTargetName`; known gap: an explicit or crossing bar at the very end of a route accepts RES in the sim but the menu hides it, closable only by a hold-short reason on the DTO).

    **7a landed** on the feature branch as 6b0d6643 (the radar CTO header stays runway-less until 7c; the radar Squawk flyout also sends `IDENT`); step 7 still has to rename "Reset to student position" in `USER_GUIDE.md` (~:626, ~:711) and `docs/radar-rendering.md` (~:321), and after 7b's gates update `USER_GUIDE.md`'s menu lists (~:371-376: Line up and wait while taxiing, Resume taxi only with taxi route left, a LiningUp line with Cleared for takeoff and Cancel takeoff clearance).

## Steps

- [ ] 2. (Briefs 1–7e and the builder refactor, designed in [context-menu-builder.md](../context-menu-builder.md), landed on `feat/context-menu-quick-commands`.) Build the menu-item catalog (stable IDs, label, default flight-rules tag, applicability predicate, builder) in `Yaat.Client.Core`, and move the radar, ground and aircraft-list builders onto it; All Commands reproduces today's full tree
- [x] Icon strip (steer 2026-09-30; landed with step 3 as `QuickCommandGlyphs` and `QuickCommandStrip`, the editor's icon preview is step 5's): before any text entry, the menu can show up to two rows of five icons as quick commands.

  Mock the icons for the commands in a Design artifact first (drafted 2026-09-30: 41 glyphs in five families plus three situational menus, [canvas](https://claude.ai/artifact/AhkuqL62rExSMDap2agsu4), repo copy [canvases/quick-command-icons/](./canvases/quick-command-icons/); the user approved the set, with Cancel landing clearance sharing the Cancel takeoff glyph since no situation offers both).

  Decided (user): one ordered quick-command list per situation; the entries that have a glyph render in the strip (up to ten, in list order) and the rest as text below it, so step 3 resolves one list and the step-5 editor edits one list per situation with an icon preview showing which entries land in the strip
- [x] 3. (YAAT-15, rounds 15a–15f, aviation-reviewed.) Quick-command resolution: situation → stored or default entry list → flight-rules and applicability filter → menu items; replace `ContextMenuProfileService`.

  The display items are no catalog entries any more: each canvas view builds its own Display section (builder refactor briefs 4–6), and the aircraft list builds none (brief 10), so a quick-command list must not name a display item for a view without that canvas (csharp review of 3b-2, 2026-09-30).

  The shipped lists and show/hide rules are in [client-context-menus.md](../client-context-menus.md); the resolver reads the default lists until step 4 stores overrides.
  - **Step 3 rulings** (YAAT-15, owner and aviation review 2026-10-04):
    - An Unknown situation shows no quick list and no strip. Exit hold and Expect further clearance time leave the Holding list (no sim command; YAAT-329). A "cleared visual, follow …" entry is left out (`LastReportedTrafficCallsign` is not on the DTO).
    - The visibility rules are quick-list only (`QuickCommandResolver`'s `Visibility` table over `AircraftCommandApplicability.Shows*`); All Commands keeps every entry by its catalog predicate.

      An entry's visibility follows what the sim accepts in the situation: where the sim refuses, the entry leaves the list (Follow… and Push back to… while pushing back, Exit left/right when lined up; Hold short of… is not on the Rollout/exit list); where it accepts but the catalog predicate hides it, a `Widening` rule admits it (`Widens*`), each proven by a `QuickCommandSimAcceptanceTests` case first.
    - Four new inputs: the flags `HasTakeoffClearance` (64), `PastV1` (128, one V1 test shared with the CTOC handler, `RejectedTakeoff.IsAtOrPastV1`) and `ApproachClearedForDescent` (256, false after a go-around, the missed approach or its hold), and the `NextCrossingRunway` field (yaat-server `AircraftStateDto` and the client `AircraftDto`, its own fingerprint slot) in place of a "next bar is a runway crossing" flag, so Cross can name and send the runway.
    - Cross is named with its runway ("Cross 28R"): at a hold-short the held runway, elsewhere `NextCrossingRunway`, never the assigned one.

      It shows while taxiing, holding on the ground and in a rollout/exit phase when `NextCrossingRunway` is set; on the landing rollout only once `RolloutDecelerating` (as Exit left/right, §3-10-9 note); in a rejected takeoff only at ≤ 30 kt ground speed; and `NextCrossingRunway` is null while the aircraft is still crossing a runway or a runway already cleared to cross lies ahead (§3-7-2.c), the landing runway it is leaving excepted.
    - Cancel takeoff clearance shows with a takeoff clearance and not past V1, and also while taxiing with a stored takeoff clearance (CTOC accepted there).

      Cleared approach hides once cleared for the approach with descent and, in the Go-around situation, until an altitude is assigned (§4-8-1); it is IFR-only in the Holding and Go-around lists. Cleared to land hides on final once cleared.

      The design's "Option / Touch-and-go after CTL for IFR" is dropped: the "VFR commands for IFR" setting gates them, as in All Commands, and the resolver's flight-rules filter honours that setting.
    - All Commands is option B: one fixed group order with the phase hiding kept (`HidesFlightCommands`), Ask pilot, Coordination, Edit flight plan, Warp… and Release to live feed inside it.
- [ ] 4. Persistence in `UserPreferences` (overrides only) plus import/export
- [ ] 5. Settings → Quick Commands section with per-situation and global reset
- [x] 6. (Landed on `feat/context-menu-quick-commands` as 6a and 6b-1–6b-4, aviation-reviewed.)

  Add the missing predicates and DTO fields from the open questions, the two inbound time clauses (liftoff time), hysteresis at the 20 NM / 40 NM / 60° boundaries (today the situation can flip tick to tick near them), and for a standalone turn the classifier's "first mapped phase after the turn" should stop at an unrelated queued phase; `aviation-sim-expert` review of the final predicates and of step 1's phase mappings (in `SituationClassifierTests`' explicit map)
  - **Step 6 rulings** (exploration 2026-09-30; user answers on the classifier home, hysteresis and wire shape). Step 6 splits into **6a** (the Sim classifier) and **6b** (predicates, wire and client). 6b runs after 4c-2, since both grow `IMenuAircraft` and the host implementations.
    - **6a: a stored situation.** The situation is computed by a new per-second spine step (`StepId.Situation`) in PostPhysics, after `TickPilotProactive` so it sees this second's phase changes. The step is modelled on `TickSurfaceMembership`.

      Its result is stored on a snapshotted satellite, `AircraftSituationState` (`Current`, `AirborneAtSeconds`), with a clean-default DTO and no schema bump. The server's `DtoConverter` and `AircraftChangeTracker` read the stored value. The one-argument `Classify(ac)` is deleted, not kept beside the new form (user).
    - **6a: liftoff time** (amended after the 6a reviews). The Situation step stamps `AirborneAtSeconds` at the first second it sees the aircraft airborne after a second on the ground, using a snapshotted `WasOnGround` on the satellite. Every departure re-stamps it, including one started by a command (CTOPP, ATXI). It is independent of the `HasBeenAirborne` latch, which stamped only the first liftoff ever and missed dispatch-time liftoffs.
      - An aircraft spawned airborne, warped into the air, or restored from an older snapshot has no liftoff time. It reads as departed long ago, so neither time clause applies to it (the step-1 behaviour).
    - **Missed approach:** a published missed approach (`ApproachNavigationPhase { IsMissedApproach: true }`) classifies as the Go-around situation, not Approach (aviation review of 6a; 7110.65 §4-8-9); landed with brief 6a.
    - **Step-3 defaults note** (aviation, low): `VfrHoldPhase` and `AirspaceBoundaryHoldPhase` map to Holding, whose IFR defaults (Expect further clearance, Cleared approach) do not fit them. Give the Holding defaults VFR-tagged pattern-entry entries rather than changing the mapping.
    - **6a: hysteresis.** Each band is entered at today's edge and left only past a wider one, on the flight-rules branch only (user). The bands apply per state: while the stored situation is X, all of X's conditions use X's leave thresholds; otherwise every test uses the enter thresholds.
      - Widths (aviation consult 2026-09-30; [J] marks a judgement figure):

        | Edge | Enter | Leave |
        |---|---|---|
        | VFR inbound radius | ≤ 20 NM | > 22.5 NM |
        | IFR arrival radius | ≤ 40 NM | > 45 NM [J] |
        | Closing angle | ≤ 60° | > 90° [J] |
        | Closing ground speed | > 40 kt | ≤ 30 kt [J] |
        | VFR departing angle | ≥ 120° | < 110° |
        | VFR departing radius | ≤ 10 NM | unbanded |

      - Why the closing angle leaves at 90°: past 90° the aircraft stops closing. A deliberate turn away still clears the extra 30° in about 10 s.
      - The descent clause is enter-only. While an aircraft is latched as an IFR arrival through it, the leave test is geometric only: closing at 90° and within 3 NM per 1,000 ft above the field + 10 + 5 NM [J]. Otherwise every level-off on a step-down descent would flip it back to enroute.
      - A non-local IFR arrival stays an arrival while within 45 NM, whatever its track [J]. Without this, a downwind vector before any STAR or expected approach would drop "Expect approach…" (7110.65 §5-9-1).
      - A non-local VFR arrival latched as inbound stays inbound while within 22.5 NM, whatever its track or ground speed, and a queued pattern entry makes a VFR aircraft inbound at any distance and track (a local flight just after liftoff excepted), so a VFR arrival turned away from the field to set up its pattern entry keeps the arrival list.
      - On the flight-rules branch, a standalone turn or S-turn phase (nothing mapped after it) keeps the stored situation rather than reclassifying. Otherwise a 360 for spacing sweeps every angle and flips the menu for about 60 s.
      - Current rule: the previous situation the bands read is the stored one when it is a flight-rules situation, else `AircraftSituationState.LastFlightRules` (the last one stored, reset to Unknown on the ground), so a hold or a cancelled approach between flight-rules situations keeps the latch, and a standalone turn right after a hold keeps the pre-hold one.
    - **6a: turn look-ahead.** The look-ahead skips only consecutive turn and S-turn phases. It then classifies the first phase that is not a turn and never scans past an unmapped one.
    - **6b: wire shape.** A single `[Flags] SituationFlags` field on `AircraftStateDto`/`AircraftDto` carries `NearingDepartureHoldLine`, `HoldShortIsDepartureRunway`, `InsideFinalApproachFix`, `RolloutDecelerating` and `HasReportedFieldInSight` (user). It is append-only, computed in the same step as the situation, and fingerprinted as one slot.
    - **6b: inside the FAF.** The inside-FAF test is the shared helper `FinalApproachFix.IsInside(aircraft, runway, layout)` (`src/Yaat.Sim/Phases/Approach/FinalApproachFix.cs`, extracted from the dispatcher in 6b-1).
    - **6b: a sixth flag, `HasReportedTrafficInSight`** (user 2026-10-01, on aviation's advice): a visual approach is also legal with the preceding traffic in sight (7110.65 §7-4-3.c.2, AIM 5-4-23.a), which the sim accepts, so "Cleared visual" shows on either report.
    - **6b carries the flags only** (user 2026-10-01). No menu predicate reads them until step 3's quick lists, so the goldens stay byte-identical through 6b. All Commands keeps every entry whatever the flags say.
    - **6b: flag definitions** (aviation consult 2026-10-01; [J] marks a judgement figure). They are computed in the Situation step. The stateful ones keep their latch on the snapshotted `AircraftSituationState`.
      - `NearingDepartureHoldLine`: requires `TaxiingPhase`. The along-route distance to the first `DestinationRunway` bar (`TaxiRouteProgress.DistanceToDestinationBarFt`) must be ≤ 1,200 ft [J], with no runway-crossing bar between, cleared or not (a `RunwayCrossing` point, or an `ExplicitHoldShort` on a runway hold-short node; 7110.65 §3-9-10.d).

        That needs its own walk, since `WalkAhead` skips cleared bars. The flag is false once the departure bar is cleared. Band: enter at ≤ 1,200 ft, leave at > 1,300 ft [J]. It decides whether takeoff is on the quick list, not its order; §3-9-10 allows a takeoff clearance while taxiing.
      - `HoldShortIsDepartureRunway`: requires `HoldingShortPhase`. Either `Reason == DestinationRunway`, or `ExplicitHoldShort` at the same physical runway as the assigned departure runway (either end) with no later `DestinationRunway` bar on the remaining route (an intersection departure, §3-9-10.b). `RunwayCrossing`, `RouteIncomplete` and "no runway assigned" are false. No band.
      - `InsideFinalApproachFix`: `FinalApproachFix.IsInside` against `Phases.AssignedRunway`. It is computed on `ApproachNav` (not the missed approach), `InterceptCourse`, `ProcedureTurn` and `FinalApproach`, and is false elsewhere. It latches once true while the situation stays Approach or Final; it clears on a situation change or when cross-track exceeds 1.0 NM [J]. A known simplification: an offset final (LDA, offset RNAV) measured against the runway centerline reads false.
      - `RolloutDecelerating`: either of two cases, and false for touch-and-go, stop-and-go, `ClearRunway` and helicopter landings. It latches for the life of the phase; no band. §3-10-9.a NOTE: no exit instruction immediately after touchdown. `DesiredDecelRate` is not an input.
        - `LandingPhase` in `Rollout`/`Handoff`/`Unable`/`FullStop`, with a touchdown ground speed recorded, and either ground speed ≤ touchdown GS − 10 kt [J] or rolled ≥ 1,000 ft past `TouchdownPosition` [J].
        - `RunwayExitPhase`.
      - `HasReportedFieldInSight` / `HasReportedTrafficInSight`: IFR only. Each mirrors `AircraftApproachState` exactly, so the menu never offers a visual approach the sim refuses (`ApproachCommandHandler` gate ~:565). No band.
    - **Step-3 note** (aviation review of 6b-2, 2026-10-01): `HasReportedTrafficInSight` says only that some traffic was reported. A "cleared visual, follow …" quick entry must use `AircraftApproachState.LastReportedTrafficCallsign`, since the follow gate checks that the report was about the preceding aircraft (`ApproachCommandHandler` ~:541-551, §7-4-3.c.2).
    - **Step-3 defaults notes** (aviation consult 2026-10-01): at a `DestinationRunway` bar, "Resume taxi" is refused (`HoldingShortPhase.CanAcceptCommand` ~:253-257), so situation 5's departure-runway list drops it. Inside the FAF, "Resume normal speed" stays visible (a termination, §5-7-4) and "Reduce to final approach speed" hides with the rest of Speed ▸.
    - **6b split** (exploration 2026-10-01): **6b-1** is the shared inside-FAF helper (pure move, landed on the feature branch).

      **6b-2** is the Sim flags, landed on the feature branch: `SituationFlagCalculator.Compute(ac, situation, previous, groundLayout, runwayLayout)`, ground layout resolved only for `TaxiingPhase`/`HoldingShortPhase`, the runway's own airport layout only on the four instrument-approach phases.

      `NearingDepartureHoldLine` also reads false while on another runway's pavement — "crossed", §3-9-10.d. The flags are a `[Flags] SituationFlags` enum with `None = 0`, held on `AircraftSituationState` with its latches, computed in `TickSituation` by a flag calculator, snapshotted with clean defaults so no schema bump.

      **6b-3** is the yaat-server wire (`AircraftStateDto` field appended after `Situation`, `DtoConverter`, one `AircraftChangeTracker` fingerprint slot); **6b-4** the client carry (`AircraftDto` appended, `AircraftModel`, `IMenuAircraft`, `docs/training-hub-contract.md`).

      6b-3 and 6b-4 landed together on the feature branch (2026-10-01, yaat ad374b5f / yaat-server c08937cd), so step 6b is complete.
- [ ] 7. `USER_GUIDE.md`, `docs/radar-rendering.md` / `docs/ground-rendering.md` menu sections, `docs/architecture.md`
