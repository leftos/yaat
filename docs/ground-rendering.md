# Ground view rendering

The **ground view** is the top-down airport surface map (taxiways, runways, parking, aircraft) used for tower/ground control. It is a **distinct control tree** from the en-route Radar (`ScopeCanvas`) — a separate canvas, renderer, and view-model — though both extend the same `MapCanvasBase` and share its two-thread snapshot pipeline, pan/zoom, and datablock deconfliction.

> Read [`radar-rendering.md`](radar-rendering.md) first for the shared `MapCanvasBase` mechanics: the **two-thread render pipeline**, the **no-StyledProperty rule** (styled-property values must be copied into the immutable render snapshot before the render thread touches them), the 100 ms force-repaint timer, `MapViewport`, and the `ScrollSensitivity` scroll-zoom scaling. This doc covers only what is ground-specific.

Ground's Shift+wheel rotation (`GroundCanvas.OnPointerWheelChanged`) scales its per-notch degrees by the inherited `MapCanvasBase.ScrollSensitivity`, pushed from `GroundView.ApplyFontSizePreferences` / `SyncSpeechBubblePreferences` (#275).

For taxi-route *resolution and following* (the pathfinder and navigator), see [`ground/README.md`](ground/README.md). This doc is about *drawing* the ground view and the client-side route overlays.

## File map

| File | Role |
|------|------|
| `Views/Ground/GroundCanvas.cs` | SkiaSharp `MapCanvasBase`: styled inputs (`PreviewRoute`, `ScopePreview`, …), pointer input, hit-testing, per-frame `RenderSnapshot` assembly, per-callsign canvas-local display state; `HasScenario` and `SimElapsedSeconds` (bound from `MainViewModel`) feed `CurrentClockLine` (`ClockLine`, read each frame into the snapshot). `HasGroundGraph` is false for a runways-only layout (no node, threshold, surface or route interaction; the fit uses the runways); `GroundCanvas.Locate.cs`: `DrawnOf`, `PickedAt` for `locate_aircraft` |
| `Views/Ground/GroundRenderer.cs` | Stateless drawing: 3 background layers (satellite, video map, YAAT layout) + route overlays + nodes + aircraft + datablocks. Owns the `SKPaint`s. `Render(...)` is the whole frame; its `clockLine` and the weather readout (or the "No METAR" note) are the top-left lines `CornerLines` hands `DrawCornerOverlays`, clock line first, nothing without a layout. `DrawRunwaySurface` / `DrawRunwayEndLabels` / `DrawCornerOverlays` draw a runways-only layout (end designators, "No ground map" note); skips never-driven >155° hairpin fillet arcs; `DrawAdwMarks` strokes the server-resolved ADW reference ticks (ADW toolbar toggle); `DrawTug` draws the towbar + tug body off a grounded aircraft's `AircraftModel.TowbarHeading`, skipped below `MinTugPx`; `DrawScopePreviewRoutes` / `DrawScopePreviewMarks` draw a menu row's `ScopePreview` (routes under the aircraft, rings and meet ring over them, before the data blocks) |
| `Views/Ground/GroundRenderer.TowPreview.cs` | Partial: the planned tug moves. `DrawPushLegs` (a plan's legs, for Push route… and the tow preview) and `DrawTowPreview` (the tow of a pointed Push back past row, with the aircraft's outline at its end) |
| `Views/Ground/GroundCanvas.TowPreview.cs` | Partial: the `PushRoutePreview` and `TowPreview` styled properties |
| `Views/Ground/GroundCanvas.cs` (replay bubbles) | `GroundCanvas.ReplayBubbles` (set by `GroundView` from `MainViewModel.ReplayCommandBubbles`) and `PlaceReplayBubbles`: the Timeline Bar's replay command bubbles, placed above-right of each drawn ground datablock by the shared `Views/Scope/ScopeReplayBubbles.cs` (none for a hidden block unless the aircraft is selected) and drawn by `GroundRenderer.DrawReplayBubbles` over every datablock; they take no clicks |
| `Views/Ground/GroundView.axaml` + `.axaml.cs` | The user control: binds VM → canvas styled properties, wires canvas events, builds the right-click context menus (the node menu offers Push route… only where `GroundViewModel.CanPushRouteTo` finds a move), hosts the layer/label toolbar (docked above the canvas in a hidden-scrollbar horizontal `ScrollViewer`, wheel-scrolled by `OnToolbarPointerWheelChanged` when narrower than its content) |
| `Views/Ground/GroundViewWindow.axaml.cs` | Pop-out window host with enforced minimum dimensions; takes a geometry key + title. The primary pop-out (`"GroundView"`) shares `MainViewModel.Ground`; an extra window (`GroundViewInstance`, `GroundView#n`, **View → New ground window**) hosts its own `GroundViewModel` via `SetViewModel`, which mirrors the primary's layout. The window's DataContext stays `MainViewModel` |
| `ViewModels/GroundViewModel.cs` | Ground-view state: layout load, per-scenario view settings, taxi-route overlays, draw-route mode, display prefs, A* pathfinding and commands. `CanPushRouteTo(aircraft, nodeId)`: whether the tug planner finds a move to that node, which gates the node menu's Push route…; `GetHoldShortMenu`: the Hold short of… ladder: the route line (`HoldShortRouteLine`), the line saying where the aircraft is now (`HoldShortMeLine`), and the stops along the remaining route (the destination runway whose bar ends it, or a spot, gate or helipad, is the dimmed `HoldShortDestination`, not a stop; while holding short the walk starts after the held target's node), a runway stop named from the required `ActiveRunways` (the room's active runways, set by `MainViewModel`) |
| `ViewModels/GroundViewModel.HoldPasses.cs` | Partial: a route's hold shorts in the order they bind (`HoldsInRouteOrder`, for the crossing variants) and the drawn legs joined into one route with exit passes judged on the whole (`MergeSubRoutes`) |
| `ViewModels/GroundViewModel.RouteMarks.cs` | Partial: the marks on every shown taxi route (`RouteMarkKind`, `RouteMark`, `MarkedRoute`, `ShownRouteMarks`, `RefreshRouteMarks`; [Route marks](#route-marks)), the hover route's refresh, and what the overlay's rebuilt route takes from the server's hold shorts and route end (`ResolveToTheEnd`, `ExplicitHoldShortsOf`; see the route-reconstruction contract below) |
| `Views/Ground/GroundRenderer.RouteMarks.cs` | Partial: draws the route marks: the bars (`PlaceRouteMarks`, `DrawRouteBars`) and their tags (`PlaceRouteTag`, placed by `DrawLabels`) |
| `Views/Ground/GroundCanvas.RouteMarks.cs` | Partial: the `ShownTaxiRoutes` and `ShownRouteMarks` styled properties; `PaintFrame` paints the current frame for headless tests |
| `ViewModels/GroundViewModel.PushTargets.cs` | Partial: the Push back to… mapping from planned PrecomputedPushTarget to MenuPushTarget (ToUncheckedMenuTargets for the seed shown at once, ToMenuTargets for the live check, magnetic facings) and the records a live plan carries (PushOrigin: a stand or a held pose, InFlightPushPlan, LivePushPlanRequest); GetPushbackTargets in GroundViewModel.cs starts the plan |
| `ViewModels/GroundViewModel.PushPast.cs` | Partial: the points to push a stopped aircraft back past (`StandsOnPushTaxiway`, `GetPushPastAsync` with its search off the UI thread, `GetPushPastAt`), asked of the simulation on the client's copy of the layout; `TowPreview` (`ShowTowPreview` plans off the UI thread, `ClearTowPreview`) |
| `ViewModels/GroundViewModel.Runways.cs` | Partial: the domain layout's runways and hold-short bars, rebuilt from the layout DTO (`DomainRunwaysOf`; `ShortBarFlagOf`: an older server's unflagged bars all count as hold lines) |
| `ViewModels/GroundViewModel.Behind.cs` | Partial: the armed behind (`ArmedBehind`, `BehindArming`): arm and cancel, the banner text, `ShownScopePreview` (a menu row's preview, else the armed traffic ringed), and the `BEHIND {traffic}` prefix a drawn route takes (`WithBehind`, `TakeBehind`, `SendDrawnRouteAsync`) |
| `ViewModels/GroundViewModel.RouteCover.cs` | Partial: the answers of the views showing this model to whether a previewed route runs under a menu (`AddRouteCover`, `RemoveRouteCover`, `IsRouteUnder`) |
| `ViewModels/GroundViewModel.Measure.cs` | Partial: distance measuring tool on the ground view (feet below a mile) |
| `Views/Ground/RunwayRectangle.cs` | Static ScreenCorners(GroundRunwayDto, MapViewport): a runway's painted rectangle in screen space, shared by GroundRenderer.DrawRunways and GroundCanvas's runway-surface hit test |

## Render order (one frame)

`GroundRenderer.Render(...)` paints strictly back-to-front:

1. **Background clear**
2. **Layer 1 — satellite image** (`ShowSatelliteImage`, brightness-scaled, drawn by the shared `Views/Map/GeoImageDrawing.Draw`, which the Airport Editor also uses)
3. **Layer 2 — tower-cab video map overlay** (`ShowVideoMapOverlay`)
4. **Runways** (drawn when GND *or* MAP is on; labels + threshold markers only when GND is on and an aircraft is selected), then **ADW marks** under the same condition plus the `ADW` toggle — see below. The runway pass is `DrawRunwaySurface` (fill, outline, centreline) plus the label step; a runways-only layout (below) takes `DrawRunwayEndLabels` instead of the mid label
5. **Layer 3 — YAAT ground layout** (only when `ShowYaatLayout`), brightness-scaled, in this sub-order:
   - `DrawEdges` (taxiway/ramp infrastructure)
   - `DrawPreviewRoute` → `DrawScopePreviewRoutes` → `DrawShownTaxiRoutes` → **`DrawHoverRoute`** → `DrawDrawnRoute` → `DrawDrawHoverPreview` (the taxi-route overlays — see below)
   - `DrawPushLegs` (the Push route… preview) → `DrawTowPreview` (a pointed Push back past row's tow and end outline)
   - `DrawNodes` (hold-short / parking / spot icons), then `PlaceRouteMarks`, `DrawLabels` (which places the route marks' tags) and `DrawRouteBars`, so no node icon or label covers a mark's bar ([Route marks](#route-marks))
6. **Aircraft symbols**, then the **scope preview's marks** (only when `ShowYaatLayout`), then **datablocks** (aircraft and datablocks are always drawn, independent of the layout toggle).

   `DrawScopePreviewMarks` draws, from the canvas's `ScopePreview`, two rings in the highlight blue on the aircraft it names (the inner solid at a radius of the drawn half-size plus 6 px, minimum 17 px, scaled up for the selected aircraft; the outer 7 px further out at half strength), a rounded box at a bar point, and an amber ring at the meet point. They sit above the symbols so a ring never hides under its aircraft and below the datablocks.

   A fixed-wing aircraft on the ground whose `AircraftModel.TowbarHeading` is set (the wire's `TowbarTrueHeadingDeg`, present only under a `PushbackPhase`) also gets its **tug** (`DrawTug`): a towbar line from the nose gear (`0.12 × length` aft of the nose tip, a judgement call) `TowbarLengthFt` = 18 ft along the towbar heading, then a 15 × 8 ft tractor body with its cab at the hitch end, filled with the aircraft paint and rotated to the towbar heading.

   The heading comes from the sim's bicycle model (`PushbackPhase.SteerTowbar`, [ground/pushback.md](ground/pushback.md)), so the tug swings to the aircraft's left when a push yaws the nose right. Skipped below `MinTugPx` (4 px of tug length) so a zoomed-out view is not speckled; not hit-testable
7. **Hovered-only labels** (a second `DrawLabels` pass for hover-revealed hidden elements)
8. **Range/bearing lines** — the distance measuring tool, drawn *after* `Render` returns, from `GroundCanvas.RenderFromSnapshot` via `GroundRenderer.DrawRangeBearingLines` → the shared `Views/Map/RangeBearingRenderer`.

   Unlike the five route overlays these are **not** graph-snapped: a measurement is a plain two-point line between arbitrary lat/lons, so it cannot use `DrawRoute`. The snapshot carries them already resolved (`ResolvedRbl`) because an endpoint latched to an aircraft has to be looked up against the live aircraft list on the UI thread.

   Only lines tagged `RblView.Ground` are resolved into the snapshot — Radar measurements (`RblView.Scope`) never render here. When a line's far endpoint is off-screen, `RblLabelPlacement` anchors the readout where the line exits the viewport and clamps it fully inside.

   The readout's spot, and any **nudge** it gives an auto-placed data block, come from the shared `RblReadoutPlacement`, exactly as on the radar ([radar-rendering.md](radar-rendering.md), step 11, and "Readout nudges" in [radar-datablock-layout.md](radar-datablock-layout.md#datablock-deconfliction)); `GroundCanvas.ResolvedDataBlockOffset` folds the nudge in for both the draw and the hit-test (`DataBlockRect`).

The route overlays sit **between infrastructure and aircraft** so routes never occlude the aircraft symbols. `DrawHoverRoute` comes after `DrawShownTaxiRoutes` so the transient hover highlight paints on top of any persistent shown route; the draw-mode overlays and the tug moves are drawn after it.

## Datablock composition

`DataBlockLayout.Compute(AircraftModel, …)` is the **single source of truth** for both the draw pass (`DrawOneDataBlock`) and the click hit-test (`GroundCanvas.FindDataBlockAtPoint`), so a new line or callsign suffix grows the click rect automatically.

Line 1 is the callsign, plus a trailing `*` when pre-armed for auto-delete (`AutoDeletePending`) and a ` {runway} #N` departure-queue suffix (e.g. `28R #2`) when `AircraftModel.RunwayQueuePosition > 0` — the runway comes from `AircraftModel.RunwayQueueRunway` and is omitted defensively if blank.

An **intersection departure** names its entry taxiway too (`28R@E #2`, from `AircraftModel.RunwayQueueIntersection`); a full-length departure leaves it empty and reads `28R #2`. An aircraft told to `FOLLOWG` a member of a line shows that line's suffix ranked directly behind its leader once it is bound for the same bar and within the proximity gate; if the leader lines up and leaves, it is ranked on its own route instead of blanking.

All three are **server-computed** (`RunwayDepartureQueue` + `RunwayEntryPoint` in Yaat.Sim, wired through `AircraftStateDto.RunwayQueuePosition` / `RunwayQueueRunway` / `RunwayQueueIntersection`); the client only displays them — no client-side ranking or classification, mirroring the `SmartStatus` and taxi-route-reconstruction contracts.

Line 2 is `cwt/type fix`; directly under it the **gate line** (`AircraftModel.GateLine`, `GATE F14`, in the normal text colour), present when `FlightPlanParking.Parse` finds a stand in the remarks and `ParkingSpot` is not that stand (case-insensitive); it is cached when `Remarks` or `ParkingSpot` changes, and `DataBlockLayout.Compute` sizes the rect and `MeasureBlock` the width from it, so draw and hit-test agree. A bare `/V/ C3` remark (no `GATE`/`PARKING` keyword) shows `GATE C3` only through `AircraftModel.GateLineFor`: when the aircraft's destination is the displayed layout's airport (`NavigationDatabase.AirportIdsMatch`) and the layout has a parking or helipad node named C3. `GroundCanvas` builds that `GateStands` set once per layout and passes it to every `DataBlockLayout.Compute` call (the renderer's draw and both canvas hit-test paths); with no layout a bare remark shows no gate; then the altitude (airborne only); then the **beacon-code mismatch** slot (`DataBlockLayout.SquawkLine`, e.g. `1200 0301`). The slot is gated by the radar's `AircraftCommandApplicability.TryGetSquawkMismatch` and drawn by the shared `TargetColors.DrawSquawkMismatchLine` (reported solid, assigned dim-pulsing on the 500 ms cycle, animated by `MapCanvasBase`'s 10 Hz repaint), so the two views can never disagree on when or how a mismatch shows.

After it come line 4 (hold / `→yield` / `SqStby` — mutually exclusive with the mismatch line because the gate returns false on Standby) and then the amber note line.

### Session-persistent datablock state (`DataBlockViewState`)

Per-callsign datablock UI state — manual drag offsets, highlights, hide/show choices (and the `StartWithAllHidden`
inversion mode), z-order — lives in `GroundViewModel.DataBlockState` (`GroundDataBlockViewState`,
`ViewModels/DataBlockViewState.cs`), **not** on the canvas (issue #350). The canvas binds it via the `DataBlockState`
styled property (`GroundView.axaml`) and mutates it in place; a private local instance backs bare-canvas tests and
detached windows. Two rules follow:

- The canvas's `Layout`-changed handler (and the `DataBlockState` handler itself) must **never clear** the store — the
  bindings churn to null and back when the docked tab detaches/reattaches its content, which is exactly what used to wipe
  dragged datablock positions on every tab switch.
- Lifecycle clears belong to the view-model layer: `GroundViewModel.LoadLayoutAsync` / `SetLayoutForTesting` /
  `ClearLayout` and the scenario restart/rewind path (`MainViewModel.ReplaceAircraftFromManifest`) call
  `DataBlockState.Clear()`. Because the state is shared by every `GroundCanvas` bound to the view-model, the embedded tab
  and the pop-out window see the same offsets. `SetStartWithAllHidden` only resets the per-callsign choices when the mode
  actually flips, so a pop-out re-applying the preference on load can't wipe them.

**Hiding a datablock.** `GroundRenderer.DrawOneDataBlock` skips a hidden block unless its aircraft is selected; the position symbol and everything else stay drawn. Shift+left on the symbol or the block toggles it (`GroundCanvas.TryToggleHiddenOnShiftClick`, the same state change as the Display submenu's Hide/Show datablock), without selecting or dragging. It sits below the measure and push-route rungs of `OnPointerPressed`, so push-route drawing keeps Shift+left for its marked points.

The ground hit-test (`FindDataBlockAtPoint`, `DataBlockContains`) does not consult the hidden set: a hidden block's invisible area still catches clicks, which is what lets Shift+left and middle-click there show it again. The background menus (a node, a runway surface, a threshold right-click) end with "Show all datablocks" in its own group above "Settings for this view…": `GroundDataBlockViewState.ShowAllDataBlocks` clears the hidden choices, or with `StartWithAllHidden` on opts every shown aircraft in.

## Route overlays

The taxi-route overlays (and the scope preview's two routes, below) flow VM → `GroundCanvas` `StyledProperty` → `RenderSnapshot` → `GroundRenderer`, and all funnel through one primitive, `GroundRenderer.DrawRoute(canvas, vp, layout, TaxiRoute?, SKPaint)`, which strokes the lines `GroundRenderer.RoutePolylines` returns: one per `TaxiRoute.Segments` entry (straight and bent `GroundEdge`s, `GroundArc` fillets), projected via `MapViewport.LatLonToScreen`.

The push-route and tow previews take the same path to the renderer but draw a `TugPlan` through `DrawPushLegs`.

| Overlay | Canvas property | Fed by | Paint |
|---------|-----------------|--------|-------|
| Command-build preview | `PreviewRoute` | context-menu `PointerEntered` while building a TAXI command, and a Preset taxi route or Taxi to runway row pointed at or focused (its resolved path) through `ClientMenuHost.SetRoutePreview` | dashed blue |
| Scope preview | `ScopePreview` (`ScopePreview?`: ring callsign, own route, target route, bar point, meet point) | a pointed or focused Give way to… / Follow… row, or Hold short of… stop (the bar box and the route to it as the own route, no ring, no route for a stop at the route's start), through `ClientMenuHost.SetScopePreview`, which fans out over `main.AllGroundViews`; `DrawScopePreviewRoutes` draws the two routes right after the command-build preview. The canvas binds `ShownScopePreview`, so with no row preview an armed behind rings its traffic | own route solid light blue, the other aircraft's route dashed lighter blue (rings and bar box: see the render order; both routes also carry [route marks](#route-marks)) |
| Shown taxi routes | `ShownTaxiRoutes` (`IReadOnlyList<ShownTaxiRouteEntry>`) | the taxi-route display feature (below) | 8 rotating colors |
| **Hover route** | `HoverTaxiRoute` | mouse-hover over an aircraft (below) | solid white, stroke 5 |
| Draw-mode route | `DrawnRoutePreview` + `DrawWaypoints` | interactive "Draw taxi route…" mode | — |
| Draw-mode hover | `DrawHoverPreview` | node hover during draw mode | — |
| Push-route preview | `PushRoutePreview` (`TugPlan?`) + `DrawWaypoints` | interactive "Push route…" mode: `GroundViewModel.RefreshPushRoutePreview` re-plans through `TugMovePlanner.Plan` (`PlanPushPreview`) on every added or undone point, against the same parked neighbours the server uses (`TugParkedNeighbours.Build` and `BuildDistant` over the client's aircraft; with one about, in the background, so the last preview stands until the answer lands and `FinishPushRouteAsync` sends only a drawing whose plan was accepted), resolving tokens with the sim's own `GroundCommandHandler.ResolveTugGoal` (a lone spot or stand target with `ResolveStandOrSpotGoal`, the `PUSH $spot` / `@stand` body, facing and refusals included) and marked points with `ResolveMarkedPointGoal` (declination at the pushed aircraft, as the sim), then applying each target's forced kind as `ResolveMultiGoals` does; per-target forced kinds and marked points are keyed by waypoint index and published as `PushWaypointMarks` | `DrawPushLegs`: each move's simulated samples as a polyline in push/pull colour, an arrowhead at the move's end, a dot at every reversal. Not a `TaxiRoute` — the plan carries its own path. `DrawDrawnRoute` draws markers at marked points too, a `PUSH`/`PULL` label beside a forced target's marker and a facing tick on a faced marked point |
| Tow preview | `TowPreview` (`TowPreview?`: `TugPlan`, aircraft type) | a Push back past… row or Push back past here, pointed at or focused, through `ClientMenuHost.SetTowPreview` on every ground view; `GroundViewModel.ShowTowPreview` plans it off the UI thread against the parked neighbours, drops a stale answer, and shows nothing for a refused tow. Kept apart from `PushRoutePreview` | `DrawTowPreview`: `DrawPushLegs`, then the aircraft's silhouette at the tow's end as an outline with a light fill |

A menu that previews a route also asks whether it covers it: `GroundCanvas.IsRouteUnder` tests `RoutePolylines`, widened by half `PreviewRouteWidthPx`, against screen rectangles clipped to the canvas, and answers no while the canvas is hidden or the YAAT layout layer is off.

Each loaded `GroundView` registers that answer with its view model (`GroundViewModel.AddRouteCover` / `RemoveRouteCover`), so `GroundViewModel.IsRouteUnder` is true when any view sharing the model draws the route there. The fade it drives is in [client-context-menus.md](client-context-menus.md).

`ShownTaxiRouteEntry(Callsign, Route, Color)` pairs a resolved route with its palette color; `GroundRenderer` maps the color back to the matching pre-built `SKPaint`.

### Route marks

Every shown route carries marks at its bars: the hovered one, the persistent ones, the route a menu row previews (`PreviewRoute`) and both routes of a scope preview. Draw-mode and push-route drawings carry none. The view model publishes them as `ShownRouteMarks`, one `MarkedRoute` per route with the pointed ones first, and null when no route has a mark.

| `RouteMarkKind` | Bar | Tag |
|-----------------|-----|-----|
| `Stop`: a hold short not cleared | orange | `HS C`, `HS 28R`, `HS spot 17` |
| `Approved`: a bar the aircraft may pass | green with a tick | none |
| `LineUp`: the departure bar with a line-up clearance stored | green | `LUAW 28L` |
| `Takeoff`: the departure bar with a takeoff clearance stored | green | `CTO 28L`, on a solid green tag |

- **Bars**: a driven aircraft's come from `AircraftModel.TaxiHoldShorts`; a bar stands at its `HoldsAt`, else at its layout node. `LineUp` and `Takeoff` need the bar cleared and `DepartureClearanceStored` set; the departure bar is the one the simulation picks (`DepartureBar`), and the tag's runway is `AssignedRunway`.
- **Previewed taxi** (`PreviewRoute`): the bars come from the route's own hold shorts, with no departure clearance. A crossing is approved when the row's own command crosses the runway (`RoutePreview.CrossedRunways`), when the route clears it, or when the session's auto-cross would (`SessionAutoCrossRunwayMode`, `TaxiRouteAutoCross.Covers`).
- **Hold short of… preview**: only the bars the drawn route reaches are marked, and not the boxed one.
- **A stop's runway** is named as the Hold short of… ladder names it; where that gives both ends, by the end whose threshold is nearer.
- **One aircraft, one set**: an aircraft shown more than once is marked on the first of its routes alone (scope preview, then hover, then persistent).
- **Refresh**: with the hover route (so on every aircraft-update batch), on a `PreviewRoute` or `ScopePreview` change, and when the session's auto-cross mode changes.
- **Draw**: sizes are screen pixels. Where several routes have a bar at one hold line, the later ones stand back along their route, so the pointed route keeps the true place. With more than one route shown, each bar has a dot and each tag a stripe in its route's color.
- **Tags** are `DrawLabels` candidates (`LabelPriority.PointedRouteTag` above runway labels, `RouteTag` below them). A tag takes the first free side of its bars (right, left, above, below) and is left out when none is free.
- A marked bar does not also show the HS filter's own label; hovering the bar still shows it.

## Runways-only layout

For an airport the room has no ground layout for, the hub answers a `GroundLayoutDto` with `IsRunwaysOnly` true: navdata runways, no nodes, edges, arcs or marks ([training-hub-contract.md](training-hub-contract.md)). The view is display only.

- **Load**: `GroundViewModel.ApplyLoadedLayout` sets the layout and the airport centre (the runway points when `IsRunwaysOnly`, the node centroid otherwise); `GroundViewModel.IsRunwaysOnly` mirrors the DTO flag for the toolbar.
- **Draw**: runways get the normal `DrawRunwaySurface` fill, outline and centreline; with RWY on, `DrawRunwayEndLabels` puts each end's designator just beyond its threshold instead of the mid label, and no threshold markers are drawn. `DrawCornerOverlays` adds the "No ground map — runways only" note bottom right. `GroundCanvas` fits the view to the runway coordinates, not nodes.
- **Interaction**: `GroundCanvas.HasGroundGraph` is false, so every node, threshold, runway-surface and hold-short hit, the hover hand cursor and route or push drawing are off. Aircraft still select, their menu and the range-and-bearing tool work.
- **Toolbar**: TWY, HS, PARK and SPOT are hidden through `IsVisible`; their saved modes are untouched.

## Local layout override

`GroundViewModel.IsLocalOverride` mirrors `GroundLayoutDto.IsLocalOverride`; `GroundView.axaml` shows the `LocalOverrideBadge` bottom left while it is true. The client's rebuilt domain layout is marked (`LocalLayoutOverrides`), so the Push back to… menu skips the shipped seed.

## ADW markings

An **Arrival/Departure Window** is one of the facility-directive aids 7110.65 §3-9-9.b permits in lieu of
applying the §3-9-8 intersecting-runway provisions, where converging centerlines cross within 1 NM of a
departure end. The facility publishes a window on the arrival runway's final approach course; a converging
departure must have begun its takeoff roll before the arrival enters it, must not begin one while the
arrival is inside it, and a takeoff clearance already issued gets cancelled if the roll hasn't started in
time. `GroundRenderer.DrawAdwMarks` draws the two ends of each published window as flat-yellow ticks
perpendicular to the final approach course, matching how CRC's ASDE-X depicts them.

**ADW does not change IFR separation standards.** What it protects is the arrival's *missed approach* from
the converging departure — and only because the directive also requires the go-around to hold runway
heading through the departure's flight path. §3-9-9.c wake-turbulence intervals apply independently and are
untouched by any of this.

**The marks are a reference, not a rule.** Nothing in the simulation reads them: no separation logic, no
pilot behavior, no scoring, and YAAT's own go-around does not know it is supposed to hold runway heading.
They also carry no applicability conditions — the directive that publishes a window sets its own (at KMIA:
1,000 ft ceiling / 3 SM visibility, arrivals between 120 and 170 kt groundspeed entering the window, no
intersection departures while ADW is in use).

**Reading them.** Marks are drawn config-agnostically, exactly as CRC's static overlay does — all of KMIA's
eight ticks are on screen at once, but only one direction of a pairing is live in any given flow. Which
tick applies also depends on the *departure* runway, and the ticks are unlabelled (the reference has no
text): at KMIA on RWY 30, the tick ~350 ft inside the pavement end is the RWY 26L window, and the one
~2,800 ft in is the RWY 26R window. Finally, no mark does not mean no conflict — KMIA's 12/30 centerline
also crosses 9/27's within 1 NM of RWY 27's departure end, and the SOP publishes no window for that pair.

Where the geometry comes from:

- **Data** — the `adw` section of the per-airport sidecar (`Data/ARTCCs/{ARTCC}/Airports/{airport}.json`),
  carrying the published ranges verbatim. See [`Data/ARTCCs/README.md`](../src/Yaat.Sim/Data/ARTCCs/README.md#adw).
  These are facility-directive values — never derive one from runway geometry, and always cite the
  directive in `notes`.
- **Resolution** — `Data/Airport/AdwResolver.cs` (Yaat.Sim), same per-layout-cached shape as
  `BlockedTurnResolver`. Ranges are signed against the outbound direction: **positive is outbound onto
  final, negative is past the threshold and down the runway**, measured from the *landing* threshold
  (`GroundRunway.LandingThresholdForEnd`, which applies the vNAS map's `threshold` displacement — the
  LineString endpoints are pavement ends). The final approach course is taken as the runway centerline
  bearing, which is exact for a straight-in and would be wrong for an offset LDA/PRM final (~860 ft of
  lateral error at 2.7 nm for a 3° offset). Every published ADW to date is on a straight-in.
- **Wire** — resolved server-side in `DtoConverter.ToGroundLayoutDto` and shipped as
  `GroundLayoutDto.AdwMarks`, so the client needs neither the sidecar nor the displacement data. Same
  posture as the hidden-arc resolution alongside it.
- **Drawing** — the inner mark spans exactly the runway width (what makes it read as "on the runway"); the
  outer mark is a fixed ~547 ft tick, the same convention the SFO final-approach overlay uses. Stroke width
  scales in world feet with a screen-pixel floor, like `DrawHoldShortBar`.

The outer marks sit a few miles out on final, well off the airport diagram at normal zoom. `MapViewport`
has no geographic bounds, so they draw correctly and simply come into view as the user zooms out.

Toggle: the `ADW` button on the label/filter toolbar, persisted globally as
`UserPreferences.GroundShowAdwMarkings` and per-scenario as `SavedGroundSettings.ShowAdwMarkings`
(default on — airports without an `adw` section ship no marks, so it is inert elsewhere).

## Taxi-route display feature

Three ways an aircraft's remaining taxi route gets drawn on the ground view, all client-local (no server round-trip), all managed by `GroundViewModel`:

1. **Hover (opt-out, default on)** — `GroundShowTaxiRouteOnHover`. Moving the cursor over an aircraft draws its route transiently in white.
2. **Show all (opt-in, default off)** — `GroundShowAllTaxiRoutes`. Every taxiing aircraft's route is drawn at once.
3. **Manual per-aircraft override** — the right-click **Taxi route** submenu (`CanvasMenuItems.TaxiRoute`, which `GroundView.BuildCanvasItems` builds over `GroundViewModel`), a radio group of `TaxiRouteDisplayMode`: `AlwaysShow`, `AlwaysHide`, `Follow` (track the global setting — the default).

**Offset precedence is manual drag > deconfliction > default**, resolved in one place —
`GroundCanvas.ResolvedDataBlockOffset(callsign)` — and used by both `FindDataBlockAtPoint` and the drag-start seed in
`OnPointerPressed`. Seeding the drag from `DataBlockLayout.DefaultOffset` while the block was drawn at its deconflicted
offset teleported the block to the default slot on the first drag move; the seed must be wherever the block is drawn
(radar's `ComputeDataBlockPlacement` has the same contract). The shared `DatablockDeconfliction` engine's free-form rules
(hop over/under an obstacle instead of sliding along an anchor's line of travel, leader-length cap) are described in
[radar-datablock-layout.md](radar-datablock-layout.md#datablock-deconfliction).

### State and effective visibility

`GroundViewModel` keeps two per-session, per-callsign sets (never persisted, never sent to the server, cleared on layout change via `ClearShownTaxiRoutes`):

- `_shownTaxiRouteCallsigns` — `AlwaysShow` pins.
- `_taxiRouteHiddenCallsigns` — `AlwaysHide` pins.

An aircraft in neither is `Follow`. `GetTaxiRouteMode` / `SetTaxiRouteMode` read/write these sets; the two are mutually exclusive per callsign.

Effective persistent visibility (the transient hover route is separate and overlaid on top):

```
AlwaysShow           -> drawn
AlwaysHide           -> not drawn
Follow               -> ShowAllTaxiRoutes && (HasActiveTaxiRoute || HasStoredTaxiRoute)
```

`IsTaxiRouteVisible(callsign)` is the per-aircraft form. The pure, layout-free set computation is the `static GroundViewModel.ComputeVisibleTaxiRouteCallsigns(forcedShown, forcedHidden, showAll, allAircraft)` helper (unit-tested in `GroundViewModelTaxiRouteVisibilityTests`).

`RefreshShownTaxiRoutes()` rebuilds the `ShownTaxiRoutes` list each call: compute the effective callsign set, allocate stable palette colors (`AllocateRouteColors` — keeps a callsign's color while drawn, reclaims it when dropped, lowest-free-slot for newcomers, cycling past 8), resolve each route's geometry, then refresh the hover route. It runs on **every aircraft-update batch** (`MainViewModel.Aircraft.cs`), so the drawn set and each route's remaining geometry stay live as aircraft taxi.

`SetHoveredAircraft(callsign?)` gates on `ShowTaxiRouteOnHover`, resolves the hovered aircraft's route into `HoverTaxiRoute`, and is refreshed alongside the shown routes so the hover route stays current while the cursor lingers. Hover **ignores** `AlwaysHide` — it is a transient, explicit gesture.

## Contract: routes are reconstructed client-side, not echoed as geometry

**The client never receives taxi-route geometry over the wire.** The `AircraftUpdated`/`AircraftSpawned` DTO carries only:

- `AircraftModel.TaxiRoute` — a formatted taxiway-name string (e.g. `"S T U W W1"`), from `ActiveOrStoredTaxiRoute.FormatTaxiwaySequence()` server-side (the active route, else the one a TAXI on the landing rollout stored behind the exit).
- `AircraftModel.CurrentTaxiway` — the taxiway the aircraft is on now.
- `AircraftModel.HasActiveTaxiRoute` — whether an incomplete route exists.
- `AircraftModel.HasStoredTaxiRoute` — whether no active route exists but one a TAXI on the landing rollout stored behind the runway exit does; `GroundViewModel` treats it like an active route for the Follow mode and "show all" (`IsTaxiRouteVisible`), and the route reconstruction draws it from that moment.
- `AircraftModel.Position` — live lat/lon.
- `AircraftModel.AssignedRunway` — the runway the taxi route holds short of (departures). The formatted `TaxiRoute` string lists only taxiways taxied *along*, never the held-short runway, so this is the only channel for it.
- `AircraftModel.TaxiDestination` — the `@parking` / `$spot` the route ends at (`""` otherwise), from `DtoConverter.TaxiDestinationLabel`. The taxiway string cannot say where a ramp cut is headed, so this is the only channel for it.
- `AircraftModel.TaxiTurnAboutShape` / `TaxiTurnAboutTargetNodeId` — the shape of the turn about the route starts with on the taxiway the aircraft stood on, not yet flown (for a far-end route with no leg back, until the aircraft reaches the target), and the occupied edge's far node it turns toward (`AircraftGroundOps.TaxiTurnAboutShape` / `TaxiTurnAboutTargetNodeId`; `TaxiTurnAboutShape.None` and null when none is pending).

  The taxiway string cannot say which end of the occupied edge the route starts from, so this is the only channel for it.
- `AircraftModel.TaxiHoldShorts` — the hold shorts still on the route (`TaxiHoldShortDto`, [training-hub-contract.md](training-hub-contract.md)); null without a route. The taxiway string cannot say which hold shorts the clearance gave.
- `AircraftModel.DepartureClearanceStored` — the line-up or takeoff clearance stored for the departure, null with none; only the [route marks](#route-marks) read it.
- `AircraftModel.TaxiRouteEndNodeId` — the layout node the server's route ends at; null without a route.

Whenever a route must be drawn, `GroundViewModel.ResolveRemainingRoute(ac)` **reconstructs the geometry locally**: it parses the taxiway-name string, picks the start node, trims the sequence to start at `CurrentTaxiway`, and re-runs `TaxiPathfinder.ResolveExplicitPath` against the client's cached `AirportGroundLayout` (`_domainLayout`).

The start node is the server's: `AirportGroundLayout.FindTaxiStartNode(position, heading, traffic)` over the ground aircraft the server's world holds (airborne and delayed ones left out), so it never starts at an occupied stand's parking node — on a straight taxi edge or fillet arc the aircraft stands mid-way along, the end ahead of it, so the overlay starts on the taxiway the aircraft is on and not on a nearer parallel one; the remaining-route preview takes the first of the server's candidate starts that routes (`TaxiStartChooser.FirstRoutable`), as `TAXI` does (see [ground/pathfinder.md](ground/pathfinder.md#where-it-sits--entry-points)).

**The preview ends where the server's route ends.**

The request takes the controller's own hold shorts (`ExplicitPathOptions.ExplicitHoldShorts`): the listed ones whose reason is `ExplicitHoldShort`, cleared or not, each located on the route taxiway its node lies on, so a hold short of a taxiway the route meets twice binds the one sent.

The listed hold shorts are not always the ones the clearance was resolved with, so `ResolveToTheEnd` tries readings of the request until one reaches `TaxiRouteEndNodeId`, and cuts it there: as sent, without the hold shorts, then both again without the assigned runway.

When none reaches the end, or the client's layout lacks that node, the route as sent stands, uncut but for `EndAtRouteHold` below.

A route string that ends `HS B` (a no-destination TAXI held short of its last taxiway, e.g. `C HS B`) is read by `GroundViewModel.ParseRouteHoldTaxiway`: the taxiways before `HS` are the ones driven, and with no destination or assigned runway B is appended last, so the reconstruction's own no-destination cut (`TaxiPathfinder.HoldShortOfNoDestinationTerminus`) ends the overlay short of B.

`EndAtRouteHold` (applied only when no reading was cut at the end node) then truncates the result at the first node of the junction it ends at (`TaxiPathfinder.TerminusJunctionRunStart`), never at an earlier node on B the route runs past or starts on, so a route given while the aircraft stands at the junction (held at OAK C/B with `C A HS B`) ends where the server's does (A/B).

The overlay never draws on into the junction or along B.

**A turn about is drawn exactly as the server sends it.** The server turns an aircraft mid-way along a straight edge about on the taxiway in one of two shapes (`TaxiTurnAboutShape`), and `AircraftModel.TaxiTurnAboutShape` carries it until that first leg is flown; `TurnAboutStart` picks where the overlay resolves the route from:

- `FromFarEnd` — from the sent target node (`TaxiTurnAboutTargetNodeId`), whatever the aircraft's heading now picks as its start. Its approach leg is re-applied under the same guards the server applies (`TaxiApproachLeg.Prepend`), so a far-end shape the server planned with no leg (a hold short at the far node, a runway centreline between) draws without one.

  The simulation stops sending that no-leg shape once the aircraft has passed the target, so the overlay never draws a turn about behind it. A target node the layout lacks logs a warning and draws from the start node.
- `InPlace` — from the start node, whose first segment reverses over the edge the aircraft stands on.
- `None` — from the start node, with no turn about.

The overlay never decides a turn about itself and never infers one from the heading or from whether a route drives the occupied edge. A shape name the client does not know logs a warning in `AircraftModel` and draws as `None`. A turned-about route starts behind the aircraft by design, so it skips the reversal check below.

The request also carries the aircraft's **start pose** (`ExplicitPathOptions.StartPose`, `StartPose.Of(position, heading, type)`: main gear, heading, body from the type), which the server's route had too. It decides whether a runway bar at the route's start node holds the aircraft ([ground/hold-short-placement.md](ground/hold-short-placement.md), start bar), so a route leaving a runway draws without a hold at the bar it leaves by.

The ground view's preset taxi rows resolve the same way (`GroundViewModel.PresetTaxiRowOptions`), as does the route preview of a row pointed at.

It passes `AssignedRunway` (when set) as `ExplicitPathOptions.DestinationRunway` so the reconstruction **truncates at the runway hold-short** — the same hint the server used to build the route.

Without it the resolver has no runway terminus and walks the last taxiway to its full physical extent, drawing past the hold-short bar (the `TAXI D C B 28R` "highlights all of B past 28R" bug).

When that resolution fails, it hands the structured failure to `RampLaneReposition.TryPlan` with the aircraft's live position, heading and `CurrentTaxiway` — while the pilot is cutting across a ramp onto a parallel lane the map does not connect (SFO M3 → M4, issue #396) the nearest graph node is still on the old lane, and this reconstructs the same free-space `VirtualNode` leg the server planned so the overlay follows the crossing.

The destination-end twin (OAK `TAXI V T TE @22`, issue #400) needs `TaxiDestination`: with the stand as `DestinationHintNode` the rebuilt route either fails or — from the aircraft's own end of the lane — "reaches" the stand only by doubling back down the lane, so a route that starts more than 135° off the nose is replaced by `RampLaneReposition.TryPlanDestinationCut`'s free-space leg when one plans.

A route rebuilt from the start node also gets the server's **approach leg** re-applied (`TaxiApproachLeg.Prepend` with the live position — the drive from where the aircraft stands onto that first node, see [ground/pathfinder.md](ground/pathfinder.md#approach-leg--a-free-space-drive-from-where-the-aircraft-stands-to-the-routes-first-node-taxiapproachleg)), so during the ~15 s after a plain `PUSH` the overlay starts at the aircraft, not 100 ft away at the ramp node.

`DrawRoute` resolves each segment's endpoints through `GroundRenderer.TryResolveRouteSegmentEndpoints`, which falls back to the segment's own node positions for ids the layout does not hold — free-space legs (the approach leg, the #396/#400 cuts) draw as straights between their endpoints.

**This reconstruction depends on the following DTO fields being broadcast live.** All are in the server's `TrainingDtoFingerprint` (`yaat-server` `AircraftChangeTracker.cs`), so any change to them fires an `AircraftUpdated` that the client refreshes on:

- `Lat` / `Lon` — change every tick as the aircraft moves; this alone re-trims the drawn route to the aircraft's advancing position.
- `TaxiRoute` (the formatted string) — changes on re-clearance and drops to `""` when the route completes (which is also how "show all" stops drawing a finished aircraft).
- `CurrentTaxiway` — changes as the aircraft crosses junctions.
- `Heading` — passed as `ExplicitPathOptions.StartHeadingTrue`, as the server resolves the clearance. For a route that is one taxiway with no runway, stand or spot (`TAXI S HS B`), it is the only clue to which way along the taxiway the route runs; without it the walk takes the cheaper first edge and can draw the taxiway backwards (issue #475).
- `TaxiDestination` — changes on re-clearance to another stand along the same lanes (the taxiway string alone would not).
- `AssignedRunway` — changes on re-clearance; drives the hold-short truncation above.
- `TaxiTurnAboutShape` / `TaxiTurnAboutTargetNodeId` — set by a clearance that turns the aircraft about, and go null when its leg is flown with nothing else on the DTO changing; drive the turn-about redraw above.
- `TaxiHoldShorts` (compared row by row) and `TaxiRouteEndNodeId` — change on a `CROSS`, a new or passed hold short, or a moved route end; drive the hold shorts and the end above, and the route marks.
- `DepartureClearanceStored` — changes on `LUAW`, `CTO` and a cancel; drives the departure bar's mark.

Consequences to respect when changing this area:

- **The drawn route is a client reconstruction, not a mirror of the server's `TaxiRoute` object.** It is geometrically correct only while the client's cached layout matches the server's. The route line does not reflect the server's `CurrentSegmentIndex` or hold-short offsets (a route mark does stand at the listed `HoldsAt`).
- **Do not rely on any field for live route updates unless it is in `TrainingDtoFingerprint`.** If a future field must drive a mid-taxi redraw, add it to that fingerprint or the client will only see it on join.
- **Refresh cadence is the aircraft-update batch.** There is no separate timer; if `RefreshShownTaxiRoutes` stops being called from the update handler, drawn routes freeze.
- **The committed node list is trimmed server-side, so the drawn route and the flown route can differ at the head.** `GroundViewModel.StartDrawRoute` anchors the node list at the aircraft's node when drawing *starts*, and the aircraft keeps taxiing while the controller draws and picks a menu entry.

  `GroundCommandHandler.TrimPassedNodeRefPrefix` drops the nodes it has already passed (see [ground/pathfinder.md](ground/pathfinder.md#node-reference-paths-taxi-1124-352--the-drawn-route-contract)); do not try to re-anchor client-side as well — the server is the authority and the race cannot be closed from here.

## Pointer input and hit-testing

`GroundCanvas` hit-tests three things, all against the render viewport:

- `FindAircraftAtPoint` — nearest aircraft symbol within `AircraftHitRadiusPx` (28 px, strict; iterates `VisibleAircraft()`). It is the first entry of the every-hit list the right-click picker gathers.
- `FindDataBlockAtPoint` — topmost datablock rectangle under the point, likewise the first of an every-hit list (topmost first).
- `FindNodeAtPoint` / `FindRunwayThresholdAtPoint` — the nearest ground graph node of **any** type within 20 px, and runway thresholds. The right-click picker uses its own typed search instead: Parking, Spot and Helipad nodes within 10 px (inclusive).

Aircraft hit-testing runs on **click** (`OnPointerPressed`) and on **hover** (`OnPointerMoved` → `UpdateHoveredAircraft`, using `FindDataBlockAtPoint(pos) ?? FindAircraftAtPoint(pos)`, suppressed while `IsDrawingRoute`). Node hover (`UpdateHoveredNode`) drives the draw-route preview and cursor. When the hovered aircraft changes, `GroundCanvas` raises `HoveredAircraftChanged(callsign?)` and `MarkDirty()`; `OnPointerExited` raises `null`.

### Events raised by `GroundCanvas`

`NodeRightClicked`, `AircraftRightClicked`, `AircraftLeftClicked`, `AircraftCtrlClicked`, `EmptySpaceClicked`, `RunwayThresholdClicked`, `RunwayThresholdRightClicked`, `RunwaySurfaceRightClicked`, `DrawNodeClicked`, `DrawNodeFinished`, `DrawNodeHovered`, **`HoveredAircraftChanged`**, `MeasurePointPicked`, `MeasureDragCompleted`, `MeasureCancelled`. `GroundView.axaml.cs` subscribes/unsubscribes them all in `OnLoaded`/`OnUnloaded`.

The three measuring events sit at the **top** of `OnPointerPressed`, above the datablock and route-drawing rungs: Alt+left starts a drag measurement and, while the tool is armed (`IsMeasuring`), a left click picks an endpoint. `MeasureEndpointAt` deliberately does **not** snap to the ground graph — measuring a wingtip-to-hold-bar gap means using the exact point clicked.

**Ctrl node label.** The ground view mirrors the Radar's Ctrl+hover MVA readout (`ScopeMvaReadout`; `docs/minimum-vectoring-altitude.md`). `OnPointerMoved` samples Ctrl from `e.KeyModifiers` into `_ctrlHeldAtPointer`. `OnKeyDown`/`OnKeyUp` set the flag too, so pressing or releasing Ctrl takes effect without moving the pointer.

The ground view's `CreateRenderSnapshot` checks that flag, `IsPointerOver` and `ShowYaatLayout` (no marker when the layout is hidden), then resolves `FindCtrlHoverNode(_pointerPos)`: the nearest node of any type within `CtrlHoverNodeRadiusPx` (40).

The label comes from `FormatCtrlNodeLabel`, as `#<id> · <Type>` plus the name when there is one. `#<id>` is the `NodeRefToken` form `PUSH`/`PUSHM` take. The label and the node's screen point go into the snapshot's last field. `GroundRenderer.DrawCtrlNodeHover` draws it last in the frame, on top of everything, outside the label-deconfliction pass. The label moves to the node's left side when it would run past the canvas's right edge.

### Right-click vs right-drag

The right button does two jobs — a **click** opens a context menu, a **drag** pans — and they are indistinguishable at press time. `OnPointerPressed` therefore decides nothing: it hands the press to the shared `Views/Map/RightClickGesture`, lets `base.OnPointerPressed` start the pan, and returns.

`OnPointerMoved` feeds movement in; past 5 px the press latches as a drag and cannot revert. `OnPointerReleased` asks `RightClickGesture.Release()`, which returns the **press** position when a menu is owed (so a pixel of jitter can't slide the menu off a small node) and null when the gesture was a pan. `ScopeCanvas` uses the same helper.

Because of this, **`HandleRightClick` is the single place every ground right-click menu is decided**, and it is only ever called from the release path — never on press.

It resolves, in order: cancel a half-placed measurement → finish a drawn route at a node → the **picker** (two or more targets) → datablock → aircraft symbol → runway threshold (`TryRaiseThresholdRightClick`; needs a selection, and wins over any hold-short or taxi node within the node hit radius, so the click opens what the "RWY 28L" hover label says) → hold short / runway surface / centreline node (`TryRaiseRunwaySurfaceClick`; needs a selected aircraft that can taxi; the surface click lies inside a drawn runway's rectangle, from the same `RunwayRectangle` corners the renderer paints) → node → snap to nearest node.

The target list (`FindRightClickTargets`) gathers every aircraft whose datablock contains the point (topmost first) and every aircraft within 28 px (by distance; one hit both ways is listed once, as a datablock hit).

Only while an aircraft is selected, it also gathers every Parking/Spot/Helipad node within 10 px (by distance), except a stand within 28 px of the selected aircraft's own symbol (the stand it occupies is never a destination, so right-clicking the selected aircraft at its gate opens its menu directly).

Two or more targets open the shared `Views/Map/RightClickPicker` at the click point, one entry per target (`Views/Map/RightClickTarget`: `"{callsign} ({type})"`, or the bare callsign; `"Parking {name}"`, `"Spot {name}"`, `"Helipad {name}"`, or `"<Type> #<id>"` unnamed); choosing one posts that target's own `AircraftRightClicked`/`NodeRightClicked` with the original point after the picker closes, so its normal menu opens.

`Views/Map/RightClickTargetOrder.HoveredFirst` then reorders the list: the target the hover label names is option 1 (the aircraft whose datablock is under the cursor, else, with an aircraft selected, the stand `FindNodeAtPoint` returns within 20 px, unless it is the selected aircraft's own stand). A hovered stand 10-20 px away is added to the list when something else was hit; every other entry keeps its order. The radar picker is not reordered.

Zero or one target falls through to the chain unchanged; a runway surface is never a target-list entry, so an aircraft on a runway still opens its own menu.

A runway-surface click raises `RunwaySurfaceRightClicked` with every runway under the click, nearest centerline first; the point menu then offers one "Taxi to runway" whose flyout has a tab per runway end, each listing its hold-short targets (nearest by route, nearest the click, full length at that end's threshold, labelled by taxiway), ordered by along-runway distance from the click rather than by reason, and "Warp here" warps to the nearest node.

A runway-edge bar (`GroundNode.EdgeOfRunway`) is drawn across the runway it is painted on but is never one of these targets (`GroundViewModel.IsMenuBar`); an `HS` on a route along a runway is typed.

A `RunwayHoldShort` node within 20 px opens its own node menu even when another node is nearer, and runway surfaces count only while runways are drawn (`ShowYaatLayout` or `ShowVideoMapOverlay`).

The last fallback, snap to nearest node, is unconditional: with an aircraft selected the menu carries the taxi-route and "Warp here" items, and with nothing selected it still carries the measuring items. Deciding on press instead is what used to make a right-drag starting on a datablock, aircraft, or node fail to pan at all.

### Context menus

`GroundView.axaml.cs` rebuilds the aircraft context menu from scratch on each right-click: `BuildAircraftContextMenu(vm, ac, prevSelected, callsign)` runs `AircraftMenuBuilder.Build` over a `ClientMenuHost`, so the menu is the one the radar and the aircraft list show ([client-context-menus.md](client-context-menus.md)).

It holds the quick commands for the aircraft's situation, then Track, Data Block and Squawk, and All commands holding the relative, ground-movement, flight and tower groups, Ask pilot and Coordination from the Core catalog, with Tower ▸ holding the takeoff, LUAW, cancel-takeoff, landing and exit items.

The view adds only its view section, `BuildViewSection`: the Display ▸ submenu, which the builder places after Squawk and before Favorite commands. With no main view model the view logs a warning and opens no menu.

The Display items are the view's own: `GroundView.BuildCanvasItems` builds Taxi route, Show/Hide datablock, Reset datablock position (only once the data block was moved) and the Measure item from `GroundViewModel` and the canvas with `CanvasMenuItems`, and `BuildCanvasDisplay` wraps them.

A surface live-traffic shadow gets the read-only menu every view shares (Track, Data Block, the same view section, Favorite commands, All commands holding only Coordination), its Display holding only Taxi route, Hide datablock, Reset datablock position and Measure, then Delete.

Follow, Give way and Hold short come from the catalog: the host answers the ground traffic as `MenuGroundTrafficRow`s (every other ground aircraft but delayed spawns, nearest first; Give way to… drops live-traffic surface shadows) and the Hold short of… ladder (`GroundViewModel.GetHoldShortMenu` → `HoldShortMenu`: the route line, the me line, one `HoldShortChoice` per bar and the `HoldShortDestination`; `HoldShortLadder` draws it), and Core formats `FOLLOWG`/`GW`.

`GroundTrafficFlyout` draws the traffic lists (layout in [client-context-menus.md](client-context-menus.md)).

Pointing at a traffic row, or keyboard-focusing it, calls `ClientMenuHost.HighlightAircraft` (a row gone under the pointer stops highlighting its departed aircraft, and the highlight follows focus handed to a live row as the open flyout refills once a second), which calls `DataBlockViewState.SetMenuHighlight` on every ground view (a hand-set highlight stays); `GroundCanvas` repaints on `HighlightsChanged` while attached to the visual tree (seam `WatchedDataBlockState`).

`GroundViewModel.GetHoldShortMenu` walks the reconstructed remaining route (`LadderStopsAndEnd`): a runway bar gives one row per runway (its first bar on a pass that binds), a taxiway off the route gives a crossing wherever a route node has one of its edges, a junction arc's included ("X - Y" meets X and Y, as the server's `MatchesTaxiway` decides; the joined name is never a row), and a taxiway met on more than one route taxiway gives one located row (`X@A`) per route taxiway.

A taxiway the route itself turns onto also gives a row, bare, once, at its first turn (`RouteTaxiwayTurnedOnto`: the next segment travels a route taxiway other than the one the node lies on); the taxiway the aircraft starts on gives none. It sorts after an off-route crossing at the same node, and reads "before turning onto {twy}", or "crossing on {X}" when the route meets that taxiway earlier. On `S T U W W1 30` the ladder offers `HS T` and `HS U`.

Each row's bar is the node its `HS` binds by the node walk the server falls back on when the route holds no hold-short point for the target yet (`HoldShortBindIndex`, which skips a pass that only leaves a runway over its bar, `TaxiRoute.IsExitPass`); the client does not mirror the server's first step, which re-arms an existing `HoldShortPoint`, nor its walk starting at `CurrentSegmentIndex`.

Its distance from the aircraft (`TaxiRoute.PrefixDistanceFt` corrected by `GroundViewModel.RouteStart`'s offset, rounded by `TugMovePlanner.NoteDistanceFt`), its "where" and its preview route are those of that bar; a bar at 0 ft is dropped.

The node the route starts at is a bar like any other: an aircraft within the bar's painted stop, or past it on its runway side, starts its route at that bar with no free-space leg, so the bar gets its own row, measured from the aircraft, with a preview of no segments.

An aircraft on the edge leading to the bar and behind that stop gets a free-space approach leg ending at the bar (the client passes the type's length to `TaxiApproachLeg.Prepend` as the server does). A leg counts as the taxiway it runs along (`SegmentTaxiway`, `ApproachLegTaxiway`), so its end node never reads as a turn onto the taxiway the aircraft is on: an aircraft on K short of the 15/33 bar gets no "TW K" row, and the runway row reads "crossing on K".

An aircraft already past the start node along the first segment (a turn about's route runs back over it) gets no row for that node, which the server never binds, and every distance drops the stretch of the first segment behind it; an aircraft standing on the start node (within `AtNodeToleranceFt`) gets no row there either.

A holding-short aircraft (`HoldShortMenuHelper.IsHoldingShort`) is parked back from its bar, so the route can start nodes short of it: `PastHeldBar` moves the walk's first position past the first node the held target binds (distances keep the offset), unless another runway's bar lies ahead of it (`OtherRunwayBarBefore`), and `HeldTarget.IsNamedBy` drops any row naming the held runway (either end) or taxiway, so the ladder never offers the bar the aircraft is held at.

The phase name may carry one end only ("Holding Short 1R", the active end) or both, so `HeldTarget.Of(phase, layout)` resolves the named end to the runway pair the ground layout holds (else the end and its reciprocal): `HS 19L` is dropped for "Holding Short 1R" too.

The ladder also carries `HoldShortMeLine` (`now, taxiing on D`, `now, holding short of 28R on B`, `now, holding short of C on D`; the ` on {taxiway}` tail drops without `CurrentTaxiway`) and the `HoldShortDestination` (`HoldShortDestinationOf`): the stand `TaxiDestination` names (`$5` a spot, `@H1` a helipad when the layout has one by that name, else a gate), else the runway whose bar ends the route (the assigned runway's name, else the bar's runway named like its row), with the whole route's distance; it is built only with at least one stop before it.

Runway rows are named without a `Runway ` prefix (`28R`, `12/30`); the destination row carries it (`Runway 30`). Each stop's `HoldShortChoice.BarPoint` is its bar node's position, which the scope preview boxes.

A runway row is named from the room's active runways (`GroundViewModel.RoomActiveRunways`, which `MainViewModel` sets to `RoomActiveRunways`): the one active end; else, for a bar within 300 ft of the runway's outermost hold short at an end (projected on the centerline, from the runway's coordinates), that end; else both ends, sending the lower-numbered one, since either binds the same bar (`HoldShortRunwayBothEndsTests`).

A hold-short row pointed at or focused sets a scope preview through `ScopeFeedbackTracker` and `ClientMenuHost.SetScopePreview`, which fans out over `main.AllGroundViews`; the preview clears when the row loses both pointer and focus.

The pushback block, the route presets and Taxi to runway come from the catalog as well, from host answers (`GetPushbackFaceChoices`, `GetPushbackTargets` as a `PushTargetList` that may still be filling, `GetPresetTaxiChoices` and `GetTaxiToRunwayChoices` as `TaxiRouteRow`s with finished commands, via, distance and a preview path, `EnterPushRoute`, `EnterDrawRoute`) that `ClientMenuHost` takes from the primary `GroundViewModel`.

Taxi to runway (`GroundViewModel.GetTaxiToRunwayChoices`) starts from `TaxiStartNode` with the aircraft's own category and wake class, finds the shortest route to each runway hold short (`RunwayEntryRoutes`, cached per start node, category, wake class and runway until the layout changes) and ranks the entries by runway remaining against the type's takeoff distance.

The active departure ends come from `ActiveDepartureRunwayEnds`, which reads the room's active runways like `ActiveRunwayEnds` but keeps only the `Use` Both and Departure ends; Hold short's naming still uses `ActiveRunwayEnds`. The flyout asks for its ends when Taxi to runway first opens ([client-context-menus.md](client-context-menus.md)).

`TaxiToRunwayMenu.RunwayEnds` names every runway end of the airport up front (`OrderedRunwayEnds`): the assigned end, then the departure ends, then the rest by runway number.

The assigned and departure runways are searched when the menu opens; a runway with no hold short reads Empty; any other runway reads NotSearched until `TaxiToRunwayEndList.SearchRunwayOf` searches it off the UI thread (`SearchRunwayInBackground`: Searching until it lands, then Ready or Empty), both ends of the runway at once.

A search voided by a layout change or a failure returns its ends to NotSearched, which the flyout shows as `none` and retries when the tab is chosen again. `RunwayEntryRoutes` shares one in-flight search per key across callers.

Draw taxi route… and Push route… are on every view, and `EnterDrawRoute` / `EnterPushRoute` show the primary ground view first (its tab, or its popped-out window brought forward), so picking one from the radar or the list starts the draw there. The **Taxi route** submenu is a `MenuItemToggleType.Radio` group whose checked item reflects `GroundViewModel.GetTaxiRouteMode(callsign)`; selecting one calls `SetTaxiRouteMode`.

**Point menus.** With an aircraft selected, a right-click on a taxi node, a runway threshold or a runway surface runs `AircraftMenuBuilder.Build` with a `MenuPoint`, the same builder the Radar's map click uses. A taxi node goes `OnNodeRightClicked` → `BuildNodePointMenu`, with the node as the point.

A taxiway node inside a runway's hold line, off its centerline (`FollowingPhase.IsInsideHoldLine`, the sim's own test), stands for that exit's hold short instead: `GroundViewModel.FindHoldShortForNodeInsideHoldLine` walks out along taxiway edges, never along the centerline, to the runway's hold shorts bounding the exit on either side, and takes the one the selected aircraft reaches at the lowest route cost. The point is that hold short with its runway's End1 as the runway end, so Taxi here offers For Departure and Hold short and never a stop past the line; its `WarpNode` is the clicked node, so Warp here still goes where the click landed. An aircraft already at one of the exit's hold shorts keeps the node's own menu.

A runway threshold goes `OnRunwayThresholdClicked` → `BuildRunwayThresholdMenu`, which resolves the end to its full-length hold-short node, or to the runway's route-nearest one when the selected aircraft can reach no full-length bar (`FindThresholdHoldShortNode`), → `BuildThresholdPointMenu`, with the clicked runway end as the point; a left click on the amber threshold dot raises the same handler. A runway surface goes `OnRunwaySurfaceRightClicked` → `BuildRunwaySurfaceMenu`, with the runways under the click and the nearest node as the point.

A click on a runway centerline node counts as a runway-surface click even outside the painted rectangle (zoomed out, the node hit radius is wider than the runway): `GroundCanvas.TryRaiseRunwaySurfaceClick` takes the runways from the node's centerline edges, so the node opens the runway menu rather than Taxi here.

Like a painted-runway click it needs runways drawn (`ShowYaatLayout` or `ShowVideoMapOverlay`); with both hidden the node opens its own menu. A `RunwayHoldShort` node within the hit radius still opens its own node menu, and a threshold marker its threshold menu.

The menu opens with the point header (`SharedMenuGroups.AddPointHeader`), the bold title `{callsign} · {type} → {place}`. At the hold short a threshold click resolves to, the place is `HS 30 at W3` (`IMenuHost.GetHoldShortTaxiwayName`; `HS 30` when no named taxiway leads to it). At a named stand or spot it is `parking {name}` or `spot {name}`.

At any other node it is the taxiways meeting there, ordinal-sorted and joined with ` / ` (`IMenuHost.GetNodeTaxiwayNames`; `this point` when none does), and on a runway surface `runway 28R`, the first runway's first end. The ground view's point menu has no detail row; the Radar's does.

Then an icon strip of the ground point items that apply (Taxi here, Taxi to runway, Push to, Custom taxi…), a separator, and the text items by the aircraft's predicate; no strip for an airborne aircraft, and "No route found" stays a text row (its strip button stays too, faded and inert).

`PointMenuHostCache` makes the strip and the text items share one set of host answers. Taxi here (`ClientMenuHost.GetTaxiChoices`) is one route's item that sends at once, a flyout (`PointTaxiFlyout.BuildTaxiHere`) of two-line rows, one per route found, or a disabled "No route found", each previewing its route on hover or focus through `SetRoutePreview`.

Its command ends at the clicked node: a named Spot gives `$SPOT`, a named Parking or Helipad `@STAND`, a hold short the runway (its `RunwayId`'s End1, or the clicked end on a threshold click) as For Departure and Hold short variants, and any other node a trailing node pin, `TAXI W B #1234` (`TaxiRouteFormatter.BuildReadableTaxiPath`, as the draw-route copy uses), which the crossing variants' `HS`/`CROSS` clauses follow.

Without the pin the server would stop the aircraft at the junction of the last two taxiways. On a runway surface a "Taxi to runway" flyout (`PointTaxiFlyout.BuildTaxiToRunway`) has a tab per runway end listing its hold-short targets, ordered along the runway from the click (`ClientMenuHost.GetRunwayHoldShortTargets`).

Push to {stand or spot} follows on a named Parking or Spot node when the aircraft can push back, then Custom taxi… (the shared input popup, seeded by `GetCustomTaxiSeed`), then Push back past here on a node behind an aircraft stopped on a taxiway (`GetPushPastAt`), then Warp here (`WARPG #node`) after a separator. An airborne aircraft gets the airborne point items (Fly heading, Direct to, Hold) and no taxi items.

The ground's point section follows. On a node it holds the measuring items, then Draw taxi route… from that node, then Push route… when the aircraft can push back and the tug planner finds a move from where it stands to that node.

That check is `GroundViewModel.CanPushRouteTo`, which plans through the same `PlanPushPreview` as the Push route preview, with no other aircraft about (a parked aircraft in the way shows as the preview's refusal after a click there); a planner exception is logged and offers nothing.

On a threshold it holds Draw taxi route… from the hold-short node; on a runway surface, the measuring items and Draw taxi route… from the nearest node. With nothing selected the section alone opens (a threshold click opens nothing); with no main view model the view logs a warning and opens the section alone. Closing the menu clears the hover preview on every ground view.

**Armed behind.** The For section's Behind {traffic}, then taxi… arms `GroundViewModel.ArmedBehind`. The view then shows the banner `{selected} behind {traffic}: right-click a destination · Esc cancels` (`BehindBanner`, above the draw-route banner) and the canvas rings the traffic.

While armed, `BuildPointMenu` gives the armed aircraft the [armed point menu](client-context-menus.md) and keeps only Draw taxi route… of the ground's section. A route drawn for that aircraft takes `BEHIND {traffic} ` on the finish menu's header, its Send items and Copy to command input; sending or copying ends the arming.

It also ends on Esc (`HandleGroundKey`: a measurement first, then a route being drawn, then the arming), on the selection moving to another aircraft or none, on either aircraft leaving or the aircraft list being cleared, on one send from the armed menu, and arming again replaces it.

## Settings propagation

The two display prefs are **global** client preferences, distinct from the **per-scenario** `SavedGroundSettings` bundle (pan/zoom/rotation/label filters/lock) that `GroundViewModel.CaptureSettings`/`ApplySettings` persist per scenario.

- Stored in `UserPreferences` (`GroundShowTaxiRouteOnHover` default `true`, `GroundShowAllTaxiRoutes` default `false`), written via `SetGroundTaxiRouteDisplay`.
- Surfaced as checkboxes in the Settings window's Ground section (`SettingsViewModel` + `Views/Settings/GroundSection.axaml`).
- Seeded into the live `GroundViewModel` in its constructor, and re-applied to every ground view on each Settings Apply (`MainWindow.ApplyCommittedSettings`). `ShowAllTaxiRoutes`'s change handler calls `RefreshShownTaxiRoutes()` so toggling redraws immediately; `ShowTaxiRouteOnHover`'s clears the hover route when turned off.
- From `GroundViewModel` the flags reach the renderer only where they matter: `ShowAllTaxiRoutes` gates the shown-route set; `ShowTaxiRouteOnHover` gates `SetHoveredAircraft`. Neither is a `GroundCanvas` styled property — the effect is entirely in the VM's route resolution.

The primary pop-out ground view window shares the same `MainViewModel.Ground` instance, so all of the above applies to it automatically.

An **extra** Ground window has its own `GroundViewModel` (`IsPrimary=false`, `SettingsKeySuffix="#n"`): it mirrors the primary's `Layout`/`BackgroundImage`/`TowerCabMap` by reference (`MirrorLayoutFrom`) instead of loading, keeps its own view state and datablock offsets, and never writes the app-wide layer/label/lock/rotation defaults — see [client-mainviewmodel.md](client-mainviewmodel.md#extra-view-instances-new-radar-window--new-ground-window).

## Pitfalls

- **New route/rendering flags must be threaded into `RenderSnapshot`.** A `GroundCanvas` `StyledProperty` read directly on the render thread violates the no-StyledProperty rule; copy it into the snapshot record in `CreateRenderSnapshot`.
- **Colors flicker if allocation isn't stable.** `AllocateRouteColors` deliberately preserves a callsign's palette index across refreshes; assigning by iteration order would reshuffle colors every aircraft-update batch.
- **`_domainLayout` must be loaded before any route resolves.** `ResolveRemainingRoute` returns `null` with no layout; tests use `SetLayoutForTesting`.
- **Per-session vs global state.** The show/hide override sets are per-session (in `GroundViewModel.DataBlockState`, cleared on layout load/unload by the VM — never by the canvas); the two settings are global `UserPreferences`. Don't conflate them with the per-scenario `SavedGroundSettings`.
- **Per-callsign datablock state must not live on the canvas.** Canvas-local fields are lost on pop-out (fresh canvas) and were wiped by Layout-binding churn on tab switches (#350). See "Session-persistent datablock state" above.
- **Text draws through a `TextStyle`, not a bare `SKPaint`.** SkiaSharp 3 keeps text state on `SKFont`; `GroundRenderer` pairs each text paint with a font (`_taxiLabelFont`, `_nodeLabelFont`, `_dataBlockTextFont`, …) and `DataBlockLayout.Compute` takes a `Views/Map/TextStyle`.

  `LabelTextSize`/`DatablockTextSize` resize the **fonts**, and `GroundCanvas`'s hit-test font must be resized alongside the renderer's or ground datablock clicks miss at non-default sizes . See [radar-rendering.md](radar-rendering.md#pitfalls) for the full `SKFont` contract.
- **Alignment is a draw argument now.** `SKPaint.TextAlign` is gone, so `LabelCandidate` carries its own `Align` and `DrawLabels` passes it to `canvas.DrawText(..., label.Align, style.Font, style.Paint)`. Runway labels are centered; everything else is left-aligned. Add a new label kind without setting `Align` and it silently left-aligns.
- **Never `Dispose()` an `SKImage` a `RenderSnapshot` may still hold — drop the reference instead.** `CreateRenderSnapshot` (UI thread) captures
  `BackgroundImage` (the `TowerCabImage`'s `SKImage`) into the immutable snapshot that `RenderFromSnapshot` reads later on the compositor thread.
  The snapshot keeps the managed wrapper alive, but an explicit `Dispose()` frees the native handle regardless, so disposing on the UI thread while
  a frame is mid-render reads freed memory in `GeoImageDrawing.Draw` → `sk_image_get_width()` and kills the process with an uncatchable
  `ExecutionEngineException`. `GroundViewModel.ClearLayout()` therefore sets `BackgroundImage = null` and lets finalization reclaim the image once
  no in-flight snapshot references it — the same swap `LoadTowerCabLayersAsync` does on a scenario switch. `GroundViewModelClearLayoutTests`
  pins it by asserting the image's `Handle` is still non-zero after `ClearLayout()`.
- **The tower-cab blit is mipmapped on purpose** (in `GeoImageDrawing`). `new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)` — dropping the mipmap mode makes Skia walk the full 8K source per output pixel at typical airport zoom (~30% GPU).
