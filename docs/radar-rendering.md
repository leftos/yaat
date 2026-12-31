# Radar Display and Rendering

> Read this before touching the map canvases under `src/Yaat.Client/Views/Scope/` and the shared `src/Yaat.Client/Views/Map/`
> base: `ScopeCanvas`, `ScopeRenderer`, `VideoMapRenderer`, the Scope's datablock templates and field menus,
> the Scope's context menus, or `MapViewport`. The two-thread snapshot split and the
> draw-vs-hit-test geometry duplication are unenforced invariants — break one and you get a cross-thread race or clicks that
> miss text, with no compiler signal.

The view the instructor reads as the Radar is `ScopeCanvas` over `ScopeRenderer`, in the `Views/Scope/` namespace, with view-model `ScopeViewModel`: the menus and docs say Radar, the code identifiers say Scope.

Each part doc in the table below has a File map of its own files; this doc explains the pipeline, the projection contract, the render order, the geometry, hit-testing and the pitfalls. The EuroScope tag mode mirrors the upstream EuroScope behavior documented in [euroscope/overview.md](euroscope/overview.md) (and siblings) — those docs are the external design reference; the Radar docs are the YAAT implementation.

## The part docs

| Doc | What it answers |
|---|---|
| [radar-frame.md](radar-frame.md) | Which control or file hosts, draws or lays out the Radar, and where does a new feature plug in? |
| [radar-toolbar.md](radar-toolbar.md) | What does a toolbar button do, and how do the classic, DCB and ERAM bars, maps and DB work? |
| [radar-profiles.md](radar-profiles.md) | What do profiles, zoom bands and pref sets hold and save; the views dock; brightness? |
| [radar-datablocks.md](radar-datablocks.md) | How is a datablock built per template, what is in each slot, the ERAM look, adding a field? |
| [radar-datablock-layout.md](radar-datablock-layout.md) | What a block's lines, flashes and alerts mean, the student-scope view, deconfliction. |
| [radar-menus.md](radar-menus.md) | What do the field menus and the right-click menus hold, and how is a menu cue drawn? |
| [radar-entries.md](radar-entries.md) | What does a typed entry, a key or a click do, and in what order are presses handled? |
| [radar-tools.md](radar-tools.md) | Measure, min-sep, rings, PTL, heading vector, map tools, bubbles, TPA and ATPA cones. |
| [radar-routes.md](radar-routes.md) | Draw route, the pilot lens, and what the server sends for the nav-route overlay. |

## Two-thread render pipeline

`ScopeCanvas` extends `MapCanvasBase`, which splits every frame across two threads:

1. **UI thread — `CreateRenderSnapshot()`** (`MapCanvasBase.Render` calls it; `ScopeCanvas` overrides it). It reads all Avalonia `StyledProperty` values and mutable canvas fields, builds the `ScopeFrame` and copies everything the renderer needs into an
   immutable `ScopeRenderSnapshot` record. `MapCanvasBase.Render` also clones the viewport
   (`_viewport.Clone()`) and hands both to a `MapDrawOperation` (an `ICustomDrawOperation`).
2. **Render thread — `RenderFromSnapshot(SKCanvas, MapViewport, object?)`**. The draw operation
   leases the SkiaSharp canvas (`ISkiaSharpApiLeaseFeature`) and calls `RenderFromSnapshot`,
   which forwards the `ScopeRenderSnapshot` to `ScopeRenderer.Render`.

### The no-StyledProperty rule

`RenderFromSnapshot` runs on the render thread and **must never read a `StyledProperty` or a mutable canvas field**.
This is stated only in the `MapCanvasBase` doc-comments; nothing enforces it. Because of it, mutable interaction state that the renderer needs is **defensively copied into the snapshot**: the per-callsign datablock state (`ScopeDataBlockViewState` — manual offsets, minified, hidden, highlighted, z-order) is copied into fresh `HashSet`s / `Dictionary`s, and the aircraft list is filtered + z-ordered into a new list. Reading any of it directly inside `RenderFromSnapshot` would be a nondeterministic cross-thread access.

### Session-persistent datablock state (`DataBlockViewState`)

Per-callsign datablock UI state — manual drag offsets, highlights, minified choices, hidden datablocks, z-order — lives in `ScopeViewModel.DataBlockState` (`ScopeDataBlockViewState`, `ViewModels/DataBlockViewState.cs`; `GroundViewModel.DataBlockState` for the Ground view), **not** on the canvas (issue #350). The canvas gets it through its `DataBlockState` property and mutates it in place; a private local instance backs bare-canvas tests and detached windows. Two rules follow:

- The canvas's `DataBlockState` setter only marks dirty — it must **never clear** the store, because the property churns to null and back when the docked tab detaches/reattaches its content.
- Lifecycle clears belong to the view-model layer: scenario restart/rewind (`MainViewModel.ReplaceAircraftFromManifest`)
  and scenario unload (`ClearScenarioState`) call the Ground views' `DataBlockState.Clear()`. Each open Radar has its own state, dropped
  with its rings, PTLs and toggled lens paths by `ScopeViewModel.ClearTrackState()` on unload, restart and every rewind, this client's own included. Because the state is the view model's, the docked tab and the pop-out window of one Scope see the same offsets. A second view is an extra Radar window — see [client-mainviewmodel.md](client-mainviewmodel.md#extra-view-instances-new-ground-window).

**Hidden datablocks.** `ScopeDataBlockViewState.HiddenCallsigns` is independent of the minified choice: a hidden block hides whatever form it has (full, collapsed, minified or EuroScope tag). `ScopeFrame.IsBlockHidden` lays out no block for a hidden aircraft unless it is selected, so the renderer draws neither the block nor its leader line; the target symbol, history trail, PTL and overlays stay drawn, and a speech bubble anchors at the symbol.

The Scope's hit tests, the deconfliction inputs and the measurement-readout obstacles read the same frame, so a hidden block catches no click and takes no room while its symbol still does. Shift+left on the symbol or block toggles it (`PressBlockHide`), the Display submenu carries Hide/Show datablock, and the map's background menu carries "Show all datablocks", which clears the set; `Clear()` empties it with the rest of the state.

### The 100 ms force-repaint timer

`MapCanvasBase` starts a `DispatcherTimer` at a 100 ms interval (`InvalidateInterval`) that calls
`InvalidateVisual()` every tick (`OnInvalidateTick`). This exists because aircraft positions update via
property changes on items **inside** the bound `ObservableCollection` (`AircraftModel` instances), which do **not** raise
styled-property change notifications on the canvas itself. Without the timer the Scope would freeze between user
interactions. `MarkDirty()` triggers an immediate extra repaint when a non-bound field changes (brightness,
datablock drag, etc.).

## Viewport transform — `MapViewport`

`MapViewport` (`MapViewport.cs`) is a plain class (not a control) that converts lat/lon ↔ screen pixels with an
equirectangular projection — valid because at TRACON scale (<120 nm) the distortion vs Mercator is <0.1%
(the header comment of `MapViewport`). Key members:

- `LatLonToScreen(lat, lon)` / `ScreenToLatLon(x, y)` — the projection pair. Longitude is scaled by
  `cos(CenterLat)` so east-west distance matches north-south at the display center.
- `Pan` / `ZoomAt` — mutate `CenterLat/CenterLon/Zoom`; `ZoomAt` keeps the point under the cursor fixed.
  Scroll-wheel zoom in `MapCanvasBase.OnPointerWheelChanged` scales its per-event step by the
  `MapCanvasBase.ScrollSensitivity` CLR property (`factor = Math.Pow(step, direction * ScrollSensitivity)`;
  1.0 = one full notch = historical speed). Views push `UserPreferences.ScrollSensitivity` into the canvas
  through their prefs-apply. The Scope toolbar's discrete spinners (range/PTL/history/
  brightness) and the range-ring-size step gate through `ScrollStepAccumulator` instead, so a Mac trackpad's
  burst of small-delta events doesn't race them (#275).
- `RotationDeg` — which north is up: the local magnetic declination (east-positive) for magnetic north, 0 for true north.
  `ScopeCanvas.RotationAt` (`ScopeCanvas.North.cs`) decides it for the Radar: 0 under the ERAM profile, whose CRC display is
  never rotated, else `MagneticDeclination.GetDeclination` at the centre, under STARS and Mixed. It is applied whenever the
  centre or the profile changes; a profile change turns the view about the same centre at the same zoom.

UI bearings (a fly-heading vector, a PTL, a measurement's label) are in **magnetic** degrees whichever north is up, so
they are computed from positions and round-trip through `MagneticDeclination.MagneticToTrue` / `TrueToMagnetic` before
projecting. A screen angle is never read as a heading, nor a heading drawn as a screen angle. See `ScopeIntentPaths`' vector tail and the heading vector's `MagneticHeading`
(`ScopeHeadingVector.cs`).

### `DefaultPixelsPerDeg = 5000` is duplicated twice

The base pixels-per-degree constant is `5000.0`, defined as a `private const` in **two** places that must stay in sync:
`MapViewport.DefaultPixelsPerDeg` and `ScopeCanvas.DefaultPixelsPerDeg` (used by `ZoomToRange` and `UpdateViewRangeNm`). `ZoomToRange` converts the RANGE value (nm) into a viewport
`Zoom`; `UpdateViewRangeNm` does the inverse. Changing one without the other desyncs the RANGE from the actual
on-screen zoom.

### Range/Zoom ⇄ Center/Viewport feedback-loop guards

The RANGE (`RangeNm`), the bound center (`CenterLat/Lon`), and the live
viewport sync **bidirectionally**, guarded by three flags to prevent infinite loops:

- `_initialFitDone` — gates whether a viewport change should sync back to `RangeNm`/center, and ensures the one-time
  zoom-to-range fit happens exactly once.
- `_suppressRangeFit` — set while writing `RangeNm` back from a viewport zoom, so the property-changed handler doesn't
  re-fit the zoom (`OnViewportChanged`).
- `_suppressCenterSync` — set while writing `CenterLat/Lon` from the viewport (or vice versa), so neither side
  re-triggers the other.

The flow: the property-changed handler (`OnPropertyChanged`) syncs an incoming center into the viewport and,
on the first valid center, calls `ZoomToRange`; a RANGE change re-zooms; a user pan/zoom fires `OnViewportChanged`,
which writes the rounded `ViewRangeNm` back to `RangeNm` and the panned center back to `CenterLat/Lon`.

**Initial fit is deferred** because the Radar tab may be laid out at 0×0 before it is shown. `OnPropertyChanged` only
performs the fit once the viewport has pixel dimensions (`Viewport.PixelWidth >= 1 && PixelHeight >= 1`);
otherwise `OnSizeChanged` does the fit when the canvas first gets real dimensions.

## Render order (one frame)

`ScopeRenderer.Render` draws strictly back-to-front:

1. `canvas.Clear(BackgroundColor)` — black.
2. **Video maps** — `VideoMapRenderer.Render`, A/B brightness category per map, or each line by its BCG while the snapshot holds `MapBcgBrightness` (an ERAM GeoMap), lines filtered by its `MapDrawFilters`.
3. **Map tools under the tracks** — `DrawMapToolsUnder` (the range ring, among others).
4. **Per track, behind its symbol** — rings (the J-ring, the manual and ATPA cones), the conflict ring, history dots and the vector line, each at its BRITE group.
5. **Aircraft targets** — `DrawTrack` (symbol, leader, block) and the CRR readout, in z-order, a dwelled block last.
6. **Pilot lens** — the intent path, queue badge and check-in tag, a hovered badge's lines over every badge.
7. **Route, heading vector, speech bubbles** — the drawn-route overlay, the heading vector and the bubbles (`DrawRouteOverlay`, `DrawHeadingVector`, `DrawBubbles`), over every block.
8. **Menu cue** — the map cue of the menu row under the pointer or holding focus (`MapCue`, set through `IMenuHost.SetMapCue` onto `ScopeViewModel.MenuCue`), drawn by `ScopeRenderer.DrawMenuCue`, which delegates to `MapCueRenderer`, so it shows over targets and datablocks, and before the range/bearing lines.

    It is a solid `#8fc1ff` ring (radius 13 px, 2 px) on the pointed target, a dashed (5/4) 1.4 px `#8fc1ff` bearing line to it from the commanded aircraft with `{clock} o'clock · {nm} nm` in 11 px monospace right of the midpoint (left out when the cue's `ShowBearingLabel` is false), and a dashed (4/3) `#7fd1b9` ring on the aircraft the call resolves to when that is another one. A cue with no pointed target (`MapCue.TargetCallsign` null, the solo advisory flyout with no row pointed at) draws only that dashed ring: no solid ring, bearing line or datablock highlight.

    `ScopeCanvas.CollectMenuCue` resolves the cue against the frame's tracks into `ScopeOverlays.MenuCue` (`MapCue.ResolveAgainst`), as the range/bearing lines are resolved: an end whose aircraft the view does not draw draws nothing. The pointed target's datablock also takes the menu highlight (`DataBlockState.SetMenuHighlight`), and `ScopeView` repaints on a cue or highlight change.
9. **Range/bearing lines** — the distance measuring tool, drawn last through the shared `Views/Map/RangeBearingRenderer`, then the min-sep pair and the map tools over everything (`DrawMapToolsOverlay`). Last so a measurement stays legible over targets and datablocks. The snapshot carries them already resolved (`RangeBearingLines`), because a latched endpoint has to be looked up against the live aircraft list on the UI thread.

    Only lines tagged `RblView.Scope` for this Radar window are resolved into the snapshot — measurements taken in the ground view never render here. The readout is anchored at the far endpoint, or, when that endpoint is off-screen, where the line exits the viewport (`RblLabelPlacement.Anchor`), and every candidate spot is clamped fully inside the view (`RblLabelPlacement.ClampIntoView`), so a partially visible line always shows its reading.

    `RblReadoutPlacement` then picks one of eight spots around the anchor, East first (CRC's spot, 9 px out): the spot with the least overlap with data blocks, aircraft symbols (except the symbol of the aircraft the far end is latched to) and readouts already placed, scored as clamped, and kept frame to frame unless another spot is clearly cheaper.

    The Ground view goes further: when every spot is covered, it takes the spot the fixed obstacles (manually dragged blocks, other readouts) leave freest and **nudges** the auto-placed blocks under it just clear (the shortest left/right/up/down move whose leader stays within `MaxLeaderLength`); a block no such move clears counts as fixed for that spot. The Scope moves no block for a readout.

    A nudged block stays nudged until it clears the readout by 6 px, and readouts placed later in the frame treat it as fixed; a later readout's nudge never moves a block onto an earlier readout or a block it nudged (`RblObstacles.PlacedThisFrame`). The half-placed (pending) line uses the same spots but never nudges. CRC does not deconflict its readout; this is a YAAT departure.

10. **RUNDOWN list** — `ScopeRenderer.DrawRundown`, over everything: the room's merged STARS coordination (RD) list as screen-space text in the STARS track font, titled `RUNDOWN`, laid out by `ScopeFrame.Rundown` from rows `ScopeCanvas.BuildFrame` builds on the UI thread (`RundownRows.Build` over `CoordinationLists` and `ScenarioElapsedSeconds`, so countdowns run on sim time); nothing draws with no rows. A left drag on any line moves it (the ladder's `PressRundownDrag` rung), and the moved origin is kept with the Scope's pref set and saved state. A right press on a row opens that entry's coordination menu (`PressRundownMenu`, `RundownEntryMenu`); on the title or past a line's text it is the map's.

Inside step 5, history dots draw behind all symbols, and aircraft with an active speech bubble are drawn after the rest so their symbol and block paint on top of neighboring aircraft (`ScopeCanvas.OrderBubbledLast`).

Solo training suppresses SAY and pilot-speech bubbles (`AircraftSpeechBubble.TryBuild`'s solo-mode gate, fed by
`MainViewModel.MaybeAttachSpeechBubble`). The environment variable `YAAT_DEV_SOLO_SPEECH_BUBBLES=1` lifts that
suppression; it is a capture-only switch for recording demo videos of solo replays, not an instructor setting.

## Geometry — draw vs hit-test (single source of truth)

The Scope's block rectangle has **one source of truth**: the `ScopeFrame` layout built from `TrackPresenter`'s fields (`FieldRect.cs`). The renderer paints from it, and the hit tests (`ScopeFrameHits`, the field-action lookup) read the same frame, so no second derivation of the rect exists to drift. Block placement (`DatablockText.ResolveBlockOffset`, through `ScopeFrame.PlaceBlock`) and the collapsed line strings (`DatablockText.BuildCollapsedLines`) are pure static helpers both sides go through.

The layout reserves the owner/handoff slot **stably**, as it reserves the `NoLndgClnc` slot — so the rect (and thus the selection border, leader endpoint, and hit area) never pulses with the 500 ms handoff flash. The layout is translation-invariant, which the deconfliction relies on: it lays each block out at the origin and offsets it.

## Hit-testing and visibility

The Scope's hit tests read the frame the canvas drew, so what is clickable matches what is drawn: `ScopeFrameHits.BlocksAt` (every block under a point, topmost first), `ScopeFrameHits.TargetsNear` (every symbol within `ScopeFrame.TargetHitRadiusPx`, nearest first), `ScopeCanvas.FindBubbleAt` (the speech bubble under a point) and `ScopeFrame.IsBlockHidden` (a hidden, unselected block lays out no rect, so it catches no click while its symbol still does). A target the ERAM altitude limits hide (`ScopeTrack.TargetHidden`) catches no click, right-click or dwell.

`DataBlockViewState.DataBlockZOrder` orders the blocks so the last-surfaced (topmost) one wins a hit; `SurfaceDataBlock` bumps a callsign to the top on any interaction. `DataBlockViewState.MinifiedCallsigns` toggles a callsign between full and single-line (altitude + CWT) datablock (`ToggleMinified`).

**`FilterAircraft` is the single source of which aircraft are drawable AND hit-testable** (`AircraftVisibility`, pure + static so it's
unit-testable). It hides delayed aircraft always, and on-ground aircraft in the non-top-down view — **except**
ground aircraft with an active speech bubble whose airport isn't shown on a ground view, so a SAY/pilot/WARN prompt for a
taxiing aircraft isn't missed (`ShouldSurfaceGroundBubble`; the `AlwaysShowGroundBubblesOnRadar` preference forces
all ground bubbles to surface). It also hides an airborne aircraft whose displayed altitude still rounds to `000`
(`AircraftModel.BelowDisplayFloor`, server-stamped from `FieldElevationResolver`: AGL < 100 ft, field-elevation adjusted) in
the non-top-down view, so a departure doesn't appear on the Scope before it climbs above the acquisition floor — matching
CRC STARS' coast/skip below the same floor. `ScopeCanvas.BuildFrame` invokes `FilterAircraft` once and every hit test reads that frame, so a
visibility change goes in one place — but you must preserve that draw/hit symmetry.

### Ghost / unsupported tracks — per-view visibility

`FilterAircraft` above is the Scope's filter; the ground view and aircraft list each have their *own* filter, and ghost / "unsupported" STARS tracks (`AircraftGhostTrack.IsUnsupported`) render differently on each — don't assume a shared rule. Two ghost kinds: pure **phantom** (CRC `DA`/`VP`, no real body, `IsOverlay=false`) and **overlay** (`GHOST`/AID slew on a real aircraft, `IsOverlay=true`).

| Surface | Filter | Rule |
|---|---|---|
| STARS blocks | `AircraftVisibility.FilterAircraft` | Hides airborne below the acquisition floor via server-stamped `BelowDisplayFloor`; otherwise shows ghosts. |
| Radar | `ScopeCanvas.BuildFrame` calling `AircraftVisibility.FilterAircraft` | The rule above with `VisibilityContext.ShowTopDown` taken from `ScopeCanvas.ShowTopDown` (the Scope's TDM; `ScopeCanvas.DrawnVideoMaps` drops TDM-only maps the same way); the speech-bubble switches come from the preferences through `ScopeCanvas.FilterVisible`, so a ground aircraft carrying a bubble surfaces against `GroundShownAirportIdProvider`. |
| Ground / Tower-Cab | `GroundCanvas.FilterActiveAircraft` (render + both hit-testers) | Out-the-window picture: shows real aircraft, drops **only** pure phantoms (`IsUnsupported && !IsGhostOverlay`). An overlay is a real aircraft → shown airborne or on-ground (no `IsOnGround` coupling, so no flicker at rotation); the ≤10 nm / ≤ min(ceiling, 6000 ft) AGL bound lives in `GroundRenderer.IsAirborneVisible`, not the filter. |
| Aircraft list | `MainViewModel.IsAircraftVisible` | Hides pure phantoms, keeps overlays. |

**DTO position split:** the CRC **STARS** track uses the ghost's pinned position (`ac.Ghost.Latitude ?? ac.Position.Lat`), but the YAAT **SignalR** `AircraftStateDto` always sends the *real* `ac.Position` plus `IsUnsupported`/`IsGhostOverlay` booleans — so the YAAT client only ever draws the real position and handles ghosts by flag, never as a separate object.

An overlay can stay `IsUnsupported` while airborne below the floor until it auto-resolves at the 100 ft STARS floor (`CrcVisibilityTracker.EvaluateStars`).

## Pitfalls

- **The two-thread split is unenforced.** `CreateRenderSnapshot` (UI thread) must capture everything;
  `RenderFromSnapshot` (render thread) must never read a `StyledProperty` or mutable canvas field. The rule lives only in
  `MapCanvasBase` doc-comments. Mutable interaction state (the shared `DataBlockViewState` collections, the filtered
  aircraft list) is defensively copied into the snapshot for exactly this reason — don't reach past the snapshot.
- **Per-callsign datablock state must not live on the canvas.** It belongs to `ScopeViewModel.DataBlockState` /
  `GroundViewModel.DataBlockState` (see "Session-persistent datablock state" above); canvas-local fields are lost on
  pop-out (fresh canvas) and were wiped by Layout-binding churn on tab switches (#350). Never clear the store from a
  canvas property-changed handler.
- **Scope text style is per owner kind.** `UserPreferences` holds a style (`ScopeTextStyle`: Compact or Realistic) and a CRC size for STARS (0-6) and for ERAM (0-4); `ScopeCanvas.TextMetricsFor(templateId)` and `RealisticText` resolve a kind's metrics (CRC's row pitch and `ScopeTextFonts` glyph cells when realistic, else the monospace font at CHAR), `BuildFrame` hands both kinds to `ScopeFrameInput` (`Metrics`; `EramMetrics`, `EramLdbMetrics` and `EramRdbMetrics`, one per ERAM FONT size; `MetricsFor(templateId, level)`, `RdbMetricsFor`) and the snapshot carries the strikes (`StarsStrikePx`, `EramStrikePx`, and `EramFonts` per ERAM FONT kind) for `ScopeRenderer.FontOf`. A Mixed Scope draws each kind in its own style and size; the lens queue badge and the check-in tag use the track's font, the CRR readout the track's kind (on ERAM, the RDB size), and `ScopeBubbleRenderer` stays compact. `ScopeView` drops the cached frame on `UserPreferences.ScopeTextChanged`, and CHAR sizes only a compact kind (ERAM's FONT sizes step from it, or from the ERAM size when realistic). The Avalonia-drawn Scope text (the entry line, DCB and ERAM toolbar tiles) takes the `MonoFont` resource, whose first family is the embedded JetBrains Mono that `WithYaatFonts()` registers; the ERAM clear-weather mark the entry shows is U+25CB (the wire character is 0x87, `ScopeEramKeys`), which that font has and the system fallbacks may not.
- **Datablock geometry is computed once.** The Scope's draw and hit-test paths both read the `ScopeFrame` layout; a new reader must go through it rather than re-measure text with its own font, or clicks miss the rect at a non-default `DatablockTextSize`. The Ground canvas still keeps a hit-test font that **its size setter must push the new size into**, or its parity checks fail.
- **Flash slots reserve space.** A flashing field's text is built on both phases and only the renderer blanks it off-phase, so the block doesn't pulse. Forget that and the click target flickers with the flash.
- **`DefaultPixelsPerDeg = 5000.0` is copied in two places** (`MapViewport`, `ScopeCanvas`). Change one and the RANGE desyncs from the actual zoom.
- **Don't touch the Range/Zoom sync without the guards.** `_suppressRangeFit`, `_suppressCenterSync`, and `_initialFitDone`
  exist to break the bidirectional feedback loop between the RANGE spinner, the bound center, and the live viewport.
  Mis-setting a guard causes an infinite pan/zoom oscillation. Initial fit is deferred until the canvas has pixel
  dimensions because the Radar tab can be laid out at 0×0 before it's shown.
- **`RotationDeg` depends on the profile; UI bearings are always magnetic.** Screen up is true north under ERAM and magnetic
  north otherwise, so compute a heading from positions, and round-trip every fly-heading vector / PTL through
  `MagneticToTrue` / `TrueToMagnetic` before projecting, or it is wrong by the declination.
- **`FilterAircraft` is the one place visibility lives.** `ScopeCanvas.BuildFrame` calls it once and the hit tests read that frame. Change what's visible
  there, but preserve the draw-equals-hit-test symmetry (especially the #169 ground-bubble exception).
- **The pointer ladder is order-sensitive.** Every rung of `ScopeCanvas.RunPressLadder` can end the press. Insert a new interactive mode at the
  wrong position and it silently steals clicks from a lower rung.
- **`ShownRouteBuilder.cs` is not in this stack and not command-input UX** — it builds the route path segments that
  `ScopeIntentPaths` turns into the Scope's intent path.
- **Don't re-attempt SSAA / TAA / MSAA on the Scope or Ground views.** 2×/3× supersampling was implemented (offscreen GPU
  `SKSurface` at N× device resolution, downscaled) and **reverted** — the downscale softens the crisp edges and text more
  than the original jaggies bother. Every paint already sets `IsAntialias = true` (per-primitive analytic coverage) and text
  uses subpixel glyph positioning, which is the ceiling for crisp 2D vector content; supersampling only trades sharpness for smoothness.
  The only real lever for "crisp and not jagged" is higher pixel density (OS scaling > 100% or a higher-DPI monitor) — a
  spatial-resolution limit, not an AA-technique one. (`SKFont.Subpixel` is the SkiaSharp 3 spelling of the old
  `SKPaint.SubpixelText`.)
- **Text needs an `SKFont`, not just an `SKPaint`.** SkiaSharp 3 moved every text member off `SKPaint` (`TextSize`,
  `Typeface`, `SubpixelText`, `MeasureText`, `TextAlign`, `GetFontMetrics`) onto `SKFont`. The two travel together as
  `Views/Map/TextStyle.cs` — a non-owning `(SKFont, SKPaint)` pair with `Size`, `LineHeight` (`Size + 2`), and
  `Measure(text)`. Every layout helper takes a `TextStyle` so the draw and hit-test paths cannot drift to different
  metrics. Build fonts via `PlatformHelper.MonospaceFont(size)` / `MonospaceFontBold(size)`; the caller owns and disposes
  them. Draw with the 6-argument overload
  `canvas.DrawText(text, x, y, SKTextAlign.Left, style.Font, style.Paint)` — the 5-argument form (no `SKTextAlign`) is
  `[Obsolete]`. Alignment is now a per-draw argument, not paint state, so anything that used to set
  `SKPaint.TextAlign` must carry the alignment itself (see `GroundRenderer`'s `LabelCandidate.Align`).
- **`SKPaint.IsAntialias` does not control text antialiasing.** With an explicit `SKFont`, glyph AA comes from
  `SKFont.Edging` (default `Antialias`, which is what the Scope/ground text uses). Don't "fix" text AA by touching
  `IsAntialias`, and don't reach for `SKFontEdging.SubpixelAntialias` — that's LCD subpixel AA (the old `LcdRenderText`,
  never used here) and it visibly changes text rendering.
- **Image sampling uses `SKSamplingOptions`.** `SKFilterQuality` is gone. The tower-cab blit uses
  `new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)` passed to
  `canvas.DrawImage(image, x, y, sampling, paint)`; one-shot downscales use `new SKSamplingOptions(SKCubicResampler.Mitchell)`
  (`TowerCabImageService`). Offscreen GPU rendering still goes through the Skia lease
  (`ISkiaSharpApiLeaseFeature` → `GrContext`, `SKSurface.Create`), which is unchanged in Avalonia 12.
