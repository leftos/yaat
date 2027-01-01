# Airport Editor

The Airport Editor is the in-client editor for a vNAS (ATCTrainer) airport map: the GeoJSON FeatureCollection of taxiways, runways, parking positions, spots and helipads that YAAT's ground layouts are built from. It is a window in `Yaat.Client` opened from Tools > Airport editor, drawn on the client's own `MapCanvasBase`, and needs no server connection. Its UI-free logic (the map model, edits, undo, snapping, validation, taxi probe, sidecar writer) lives in `Yaat.Sim`.

The window, its Settings blocks, imagery, export and unsaved-edits behaviour are specified surface by surface in [client-settings-and-menus.md](client-settings-and-menus.md) (Tools menu: Airport Editor); this doc holds the design and the file map.

The user's view is the Airport Editor section of `USER_GUIDE.md`. The fillet pass the Fillet mode inspects is in [ground/fillet-generator.md](ground/fillet-generator.md), and the import pipeline the validation reuses is in [ground-layout-generation.md](ground-layout-generation.md).

## What it is for

Airport ground layouts reach YAAT from the vNAS training-airports API (`https://data-api.vnas.vatsim.net/api/training/airports/{FAA}/map`), fetched on demand by `AirportLayoutDownloader` and cached under `%LOCALAPPDATA%/yaat/cache/airports/`.

The editor opens that map (or a file or folder), edits it with snapping, undo and live validation, and exports GeoJSON for the author to upload in vNAS data-admin. YAAT never writes to vNAS and never writes the vNAS cache. Changes that belong to YAAT's own sidecar (movement-area marks, gate areas, corner fillet overrides, helipad flags) are written into a YAAT source checkout by Write sidecar, for a pull request.

## Data model

The map has five feature types, each a GeoJSON Feature with a `properties.type`:

- **Taxiway** (LineString): `name`, `circular`.
- **Parking** (Point): `name`, `heading`.
- **Helipad** (Point): `name`, `heading`.
- **Spot** (Point): `name`, a named intersection or hold point.
- **Runway** (LineString): `name`, `threshold`, `turnoff`, and optionally `holdShortDistance`, `patternSize`, `patternAltitude` and `noTurnoff`.

**Raw features are the source of truth, not the parsed graph.** `AirportMapDocument` holds the file's `MapFeature` list in source order with exact coordinates, property key order and every member it does not type (`ForeignMember`), and writes back JSON-equal to the source. It is immutable: an edit builds a new document that shares the unchanged features, so an undo snapshot is a reference.

`GeoJsonParser` does destructive one-way processing (snapping, intersection detection, edge splitting, RAMP edges), so the editor never edits its output; the parsed `AirportGroundLayout` serves only validation, the graph overlay and the taxi probe. A line holds at least two positions, so no edit leaves an empty or single-vertex line.

**Coordinates are `MapPosition(Lon, Lat)`**, GeoJSON's own order; they swap to latitude first only at the `GeoMath` boundary. The read accepts what `GeoJsonParser` accepts (comments, trailing commas, leading-zero number literals); comments and trailing commas are dropped on export, and the editor reports the comment lines a read skipped and asks before overwriting a file that holds some.

## Window and toolbar

`AirportEditorWindow` hosts the canvas, a toolbar, a status bar and a right-hand Properties panel; `MainWindow` keeps one instance. The toolbar runs: a File dropdown (Open from vNAS, Open file, Open folder, Export GeoJSON with Ctrl+S, Write sidecar), the Imagery and Graph toggles, Undo, Redo and Delete, then the mode toggles. With no map open the mode buttons and their keys are off. The toolbar's buttons never take keyboard focus, so the key shortcuts keep working after a click.

The canvas subclasses `MapCanvasBase` and overrides `PanButton` to the middle button, because the right button is kept for context menus. Left-drag with Space held also pans, the wheel pans, and Ctrl+wheel zooms; each open fits the map to the window.

## Modes

`AirportEditorMode` picks what a left click does; the HUD shows the mode's name.

| Mode | Key | Left click |
|---|---|---|
| Select | Esc | Selects the feature under the pointer, or a vertex of the selected line; drags the selected line's vertex or a point |
| DrawTaxiway | T | Adds a vertex; a double-click on the last one, or Enter, finishes (two or more positions) |
| DrawRunway | R | Two clicks: one end, then the other |
| PlaceParking, PlaceSpot, PlaceHelipad | P, S, H | Places the point |
| Probe | none | Picks a layout node for the taxi probe |
| Fillet | F | Selects the fillet corner under the pointer |

Esc steps back one level: it clears the probe picks or the selected corner, then drops a drag, else a drawing, else returns to Select, else clears the selection. A finished drawing is one undo step (`AirportEditorViewModel.AddFeature`), named with the lowest unused number (TWYn, RWYn, PARKn, SPOTn, HELIn), selected, and the mode stays.

Right-click opens a context menu (on a feature: zoom, copy coordinates, fit, then, for what the click is on, Insert vertex here or Delete vertex, and on a taxiway Split taxiway here; on empty space: Add parking, spot or helipad here); the canvas never uses the right button for anything else.

## Selection and hit-testing

`AirportEditorHitTest` resolves a click in tiers: the selected line's vertices (8 px), then point features (12 px), then line segments (6 px, perpendicular distance). Hovered features show translucent white and the selection a bright outline with vertex handles on a selected line.

The Properties panel lists the selection's type, geometry, positions and properties; keys `AirportEditorPropertyValues.IsEditable` accepts carry an `AirportEditorPropertyEditor` and commit through `ApplyEdit` as one "Edit {key}" step (`MapEdits.SetProperty`). For a runway the rows are the feature's keys plus the supported keys it lacks (`AirportEditorPropertyValues.SupportedKeys`), in one ordinal order, the absent ones reading `null` (`AirportEditorPropertyRows`). `AirportEditorPropertyValues.ParseEdit` reads the typed text as a value, a clear (empty or `null` on an optional runway key, which removes the key) or a refusal.

## Snapping

`SnapEngine` (in `Yaat.Sim`) finds the nearest target within a threshold in feet while drawing, placing or dragging: taxiway vertices, runway vertices, parking positions, spots and helipads, each with its own toggle, and the drawing's own vertices as well.

A magenta crosshair marks the snap target. The threshold (0 to 100 ft, default 10, 0 off) and the five toggles are Settings > Ground > Airport Editor snapping, carried as `SnapOptions` from `UserPreferences.AirportEditorSnapOptions` and re-read whenever the window is activated.

## Imagery

The airport's vNAS tower-cab image (the ground view's image and cache) draws under the map, with USGS NAIPPlus tiles where vNAS has none. The toolbar's Imagery toggle and Settings > Ground > Airport Editor imagery (the show checkbox and a 0-100 brightness) set the same preferences. The download, tile cache and status texts are in client-settings-and-menus.md.

## Graph overlay and validation

Every edit starts a debounced validation run (`AirportMapValidation`): the document is serialised and parsed through `GeoJsonParser.ParseWithDiagnostics` and `LayoutValidator`, producing the `Validation` result (layout, issues, fillet report) the rest of the editor reads.

The Graph toggle draws that layout (`AirportEditorGraphOverlay`, `AirportEditorRenderer.DrawGraphOverlay`) and opens the Issues panel; a row's click centers the map on the issue. The status bar always shows the issue count and a Validating or "Map can't be read" chip.

## Taxi probe

Probe mode picks two nodes of the published layout (`AirportEditorNodePick.Nearest`, 12 px) and routes between them off the UI thread with `AirportMapTaxiProbe` for a large jet, on the shipped ARTCC config rather than unsaved sidecar edits. The route draws lime (`AirportEditorRenderer.DrawProbe`) and the Properties panel's Taxi probe section words the taxiways, hold-shorts and length (`AirportMapTaxiProbeReadout`). A result whose layout or ends are stale is dropped.

## Fillet overrides

Fillet mode draws every corner of the fillet pass's report (`AirportEditorFilletOverlay`, `AirportEditorRenderer.Fillet.cs`) and selects one (`AirportEditorCornerKey`: apex, taxiways, arm bearings, found again in each new report).

The corner panel edits a draft of `cornerFillets` overrides: Remove fillet, Radius, Force (gated by an off-thread force probe), tangent pins by dragging handles along the arm's path, Reset pins and Reset corner. Overrides that match no single corner are listed with Show on map. The draft lives in the editor, never in the map file; a fillet edit never makes `IsDirty` true and shows through `HasUnwrittenSidecarChanges`.

## Helipad flags

A selected named parking gets a **Helipad (YAAT sidecar)** checkbox (`AirportEditorViewModel.Helipads.cs`), which lists its name under the sidecar's `helipads` while the map keeps the `parking` type. The flag is a draft kept in the editor, outside the map file and the undo history; it shows through `HasUnwrittenSidecarChanges`.

A flag not yet written is dropped when its stand is renamed or deleted; a renamed stand does not carry it to the new name. An entry the file already lists stays when its stand goes, as a movement mark does.

A stand another sidecar of the airport lists shows as flagged, and the Gate area section names that file; Write sidecar changes the target file alone, and unlisting a stand there says so in the status line.

The layout the editor validates is built with every sidecar's list and the unwritten flags applied. A flagged stand is never arrival parking, so its Gate area section and Ctrl+click refuse it: "{stand} is flagged as a helipad, so it is never arrival parking and cannot be tagged."

## Movement marks and gate areas

A selected taxiway gets a Movement area section (`AirportEditorMarkPanel`): Inferred, Movement area or Non-movement, with the inferred verdict from `MovementAreaClassification` and a notes box that is never written.

A selected named stand gets a Gate area section (`AirportEditorGateAreaPanel`): the sidecar `parkingAreas` entry covering it, with airline chips, `maxAdg` size and the stand list; Ctrl+click on a named stand adds or removes it from the shown area. Both are drafts the sim never reads until Write sidecar writes them; the renderer tints marked taxiways and covered stands with legends.

## Write sidecar

`AirportEditorViewModel.WriteSidecarCommand` writes the marks, gate areas, fillet overrides and helipad flags the editor touched into `{ARTCC}/Airports/{faa id}.json` of the YAAT checkout named in Settings > Ground > Sidecar checkout folder (never part of a settings bundle).

`AirportSidecarWriter` edits only the keys it owns, keeps every other key's text and order and the file's line ends, and writes atomically; an override the latest validation rejected is left out. With no valid checkout it refuses with nothing written. A write that reaches a hosted server does so only after the change is merged into YAAT and released.

## Export and the unsaved-edits guard

Export GeoJSON (Ctrl+S) is the one save: `GeoJsonMapWriter.WriteFile` writes atomically and refuses the vNAS cache. `IsDirty` is true while the document differs from the one last opened or exported. Closing the window or opening another map over unsaved edits asks Export, Discard or Cancel (`AirportEditorViewModel.CanCloseAsync`, `IAirportEditorPrompts`); unwritten sidecar edits (marks, gate areas, fillet overrides, helipad flags) are asked about first. An application or OS shutdown never asks.

## Undo

Every edit goes through `AirportEditorViewModel.ApplyEdit(description, edit)`, which records one `UndoStack` step and ignores an edit that returns the same document. The stack holds `AirportEditorState` snapshots: the document, the draft fillet overrides and the unwritten marks and notes, so marks, notes and fillet edits undo on the same stack as geometry.

Opening a map clears the history; Write sidecar and Discard do not touch it. After an undo or redo the selection stays on its feature when it still exists, and on its vertex only when the line keeps its position count.

## Couplings a change must keep

- A new edit goes through `ApplyEdit` (or `ApplyFilletEdit`), never straight to the document, or it is missing from undo and `IsDirty`.
- A new Settings > Ground editor preference goes in `UserPreferences`, the settings bundle (`UserPreferences.Bundle.cs`), `SettingsViewModel` and `GroundSection.axaml`; a machine path such as the sidecar checkout is excluded from the bundle.
- The raw document stays the source of truth: the parsed layout is read-only here.

## File map

| File | Role |
|------|------|
| `src/Yaat.Client/Views/Authoring/AirportEditorWindow.axaml` + `.cs` | The window: toolbar, status bar, Properties panel, mode toggles, key handler, context menus, closing guard, pushes overlays to the canvas |
| `src/Yaat.Client/Views/Authoring/AirportEditorCanvas.cs` | `MapCanvasBase` subclass: middle-button and Space pan, selection, snapping, drag, per-frame scene |
| `src/Yaat.Client/Views/Authoring/AirportEditorCanvas.Draw.cs` | Draw and place modes: click handling, drawing preview |
| `src/Yaat.Client/Views/Authoring/AirportEditorCanvas.Fillet.cs` | Fillet mode: corner pick, tangent handle drag |
| `src/Yaat.Client/Views/Authoring/AirportEditorHitTest.cs` | Tiered hit-testing of vertices, points and segments |
| `src/Yaat.Client/Views/Authoring/AirportEditorNodePick.cs` | Nearest layout node for the taxi probe |
| `src/Yaat.Client/Views/Authoring/AirportEditorCornerPick.cs` | Nearest fillet corner |
| `src/Yaat.Client/Views/Authoring/AirportEditorFilletOverlay.cs` | Fillet overlay records and `AirportEditorFilletOverlay.Of` |
| `src/Yaat.Client/Views/Authoring/AirportEditorPinGuide.cs` | Offset geometry of the pin-range guide |
| `src/Yaat.Client/Views/Authoring/AirportEditorRenderer.cs` | Stateless SkiaSharp drawing: features, selection, imagery, graph overlay, probe, tints, legends, HUD |
| `src/Yaat.Client/Views/Authoring/AirportEditorRenderer.Fillet.cs` | Fillet overlay drawing |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorViewModel.cs` | Document, mode, selection, `ApplyEdit`, undo and redo (`AirportEditorState`), validation, export, close guard |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorViewModel.Sidecar.cs` | Movement marks and notes, Write sidecar, `HasUnwrittenSidecarChanges` |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorViewModel.Fillets.cs` | Fillet draft, corner selection and edits, force probe |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorViewModel.GateAreas.cs` | Gate area draft and edits |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorViewModel.Helipads.cs` | Helipad flag draft, baseline and checkbox state |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorViewModel.Probe.cs` | Taxi probe picks and readout state |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorMode.cs` | `AirportEditorMode` and the mode names |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorPropertyEditor.cs` | Editable property rows and their parsing |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorMarkPanel.cs` | Movement area section state and texts |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorIssueNames.cs` | What the issue list calls the taxiways, runways and apron behind a ground-graph edge name |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorGateAreaPanel.cs` | Gate area section state |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorCornerPanel.cs` | Fillet corner panel state and texts |
| `src/Yaat.Client/ViewModels/Authoring/AirportEditorAirportId.cs`, `AirportEditorArtccResolver.cs` | The airport id of an open map and its ARTCC |
| `src/Yaat.Client/ViewModels/Authoring/AirportMapSourceLoader.cs` | Opens a map from the vNAS cache, a file or a folder |
| `src/Yaat.Client/ViewModels/Authoring/IAirportEditorPrompts.cs` | The prompts the view model asks (unsaved edits, overwrite, sidecar) |
| `src/Yaat.Sim/Authoring/AirportMap/AirportMapDocument.cs`, `MapFeature.cs` | The immutable raw map model |
| `src/Yaat.Sim/Authoring/AirportMap/GeoJsonMapReader.cs`, `GeoJsonMapWriter.cs` | Read, comment counting, atomic write, vNAS-cache refusal |
| `src/Yaat.Sim/Authoring/AirportMap/MapEdits.cs` | The edit functions (add, move, insert, delete, split, set property) |
| `src/Yaat.Sim/Authoring/AirportMap/UndoStack.cs` | The undo and redo stack |
| `src/Yaat.Sim/Authoring/AirportMap/SnapEngine.cs` | Snap targets and threshold |
| `src/Yaat.Sim/Authoring/AirportMap/AirportMapValidation.cs` | The validation run over a document |
| `src/Yaat.Sim/Authoring/AirportMap/AirportMapTaxiProbe.cs`, `AirportMapTaxiProbeReadout.cs` | The two-node taxi route and its texts |
| `src/Yaat.Sim/Authoring/Gates/` | Gate area rules and fit used by the gate area panel |
| `src/Yaat.Sim/Authoring/Imagery/` | USGS tile maths, coverage and zoom choice for the imagery |
| `src/Yaat.Sim/Data/AirportSidecarWriter.cs` | Edits the airport sidecar keys the editor owns |
| `src/Yaat.Sim/Data/AirportSidecarWriter.Listings.cs` | What the airport's other sidecars list under the movement keys, which apply whatever the write target says |
| `src/Yaat.Sim/Authoring/YaatCheckout.cs` | Validates the sidecar checkout folder |
