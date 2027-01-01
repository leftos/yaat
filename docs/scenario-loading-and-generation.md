# Scenario Loading and Aircraft Generation

> Read this before touching `ScenarioLoader`, `AircraftInitializer`, `AircraftGenerator`, `SpawnParser`, `GroundSpawnSnap`,
> `SimulationEngine`'s spawn/queue processors, or `ScenarioLifecycleService` (yaat-server) — or before diagnosing any "aircraft
> spawned in the wrong state / wrong route / wrong type / wrong beacon" bug. Two disjoint pipelines build an aircraft's spawn
> state, and four runtime queues fire spawns and presets after load. This doc maps both so you don't cold-read 3000 LOC to
> answer "how did this aircraft reach this state at t=0".

> **Related:** [`hold-for-release.md`](hold-for-release.md) covers how hold-for-release gates the spawn/queue path — a held
> airborne departure is skipped in `ProcessDelayedSpawns`, the earliest due held runway departure per field spawns held at its runway's bar (`HeldRunwaySpawnBuilder`), and a held ground departure is marked at spawn.

A spawn-state bug almost always traces back to *how* the aircraft was constructed at spawn, and that answer is split across two
pipelines that share almost no code:

1. **Scenario load** — the ATCTrainer-format scenario JSON is deserialized, and each `ScenarioAircraft` becomes an
   `AircraftState` via `ScenarioLoader`. This is the bulk of every scenario.
2. **On-the-fly generation** — the `ADD` command and arrival generators synthesize an aircraft from a terse `SpawnRequest`
   via `AircraftGenerator`, picking a type, airline, and callsign procedurally.

Both pipelines feed the same `SimulationWorld`, but they build state differently: the loader copies an authored flight plan and
route; the generator invents one. After load, four runtime queues on `SimScenarioState` fire delayed spawns, generated arrivals,
timed presets, and global triggers, one check per sim-second in PrePhysics ([tick-loop.md](tick-loop.md)).

## The two pipelines and the four runtime queues

| | Scenario load (`ScenarioLoader`) | Generation (`AircraftGenerator`) |
|---|---|---|
| Trigger | `LoadScenario` / `LoadScenarioAsync` at session start | `ADD` command, or an arrival `ScenarioGeneratorConfig` firing each interval |
| Input | `ScenarioAircraft` (authored JSON) | `SpawnRequest` (parsed from `ADD` args, or built by a generator) |
| Type / callsign | copied from JSON | invented from weight+engine bucket, airline fleet, N-number/airline rules |
| Flight plan | authored departure/destination/route | blank for VFR cold call (filed at spawn when auto-tracked and handed to the student, see "AutoTrack at spawn"); synthetic for IFR |
| Phase list | seeded per spawn-condition type | seeded per `SpawnPositionType` (same `AircraftInitializer`) |

Both pipelines share `AircraftInitializer` (runway/parking/final pose + phase list) and `GlideSlopeGeometry` (on-final altitude).

The four runtime queues live on `SimScenarioState` (`src/Yaat.Sim/Simulation/SimScenarioState.cs:19`) and the entry classes are
in `src/Yaat.Sim/Simulation/ScenarioQueues.cs`:

| Queue | Element | Fired by | What it does |
|---|---|---|---|
| `DelayedQueue` | `DelayedSpawn` | `ProcessDelayedSpawns` | spawn a loaded aircraft when `ElapsedSeconds >= SpawnAtSeconds` |
| `Generators` | `GeneratorState` | `ProcessGenerators` | synthesize and spawn an arrival each interval until exhausted |
| `PresetQueue` | `ScheduledPreset` | `ProcessTimedPresets` | dispatch a per-aircraft preset command at its fire time |
| `TriggerQueue` | `ScheduledTrigger` | `ProcessTriggers` | run a global scenario command (SQALL/SNALL/SSALL, or an ARWY set for after time 0) at its fire time |

(`DelayedHandoffQueue` also lives there but belongs to track/handoff scheduling, not spawn — out of scope here.) All four are
drained in `SimulationEngine.TickPrePhysics` (`SimulationEngine.TickPrePhysics`) in the fixed order
delayed-spawns → generators → triggers → timed-presets, before physics runs.

## Scenario JSON model (ATCTrainer format)

`src/Yaat.Sim/Scenarios/ScenarioModels.cs` mirrors the ATCTrainer scenario JSON consumed via the vNAS data-api. The top-level
`Scenario` holds:

- `Aircraft` — `List<ScenarioAircraft>`, the authored traffic.
- `InitializationTriggers` — timed global commands.
- `AircraftGenerators` — `List<ScenarioGeneratorConfig>` IFR arrival generators. Upstream vNAS shape.
- `VfrArrivalGenerators` — `List<VfrArrivalGeneratorConfig>`. **YAAT extension**; absent from vNAS scenarios.
- `OverflightGenerators` — `List<OverflightGeneratorConfig>`. **YAAT extension**; absent from vNAS scenarios.
- `Atc` — ATC positions to resolve (student + auto-track owners).
- `PrimaryAirportId`, `PrimaryApproach`, `StudentPositionId`, `AutoDeleteMode`, `MinimumRating`, `FlightStripConfigurations`.
- `HasOngoingTrafficSource` (derived: timed spawns or any generator) — `SimScenarioState.EffectiveAutoDeleteMode` turns an
  unset/`None` `AutoDeleteMode` into `Parked` when it is true, so arrivals leave at their gate instead of accumulating;
  a static scenario keeps them (its parked arrivals are its departures). The client override still wins.

Each `ScenarioAircraft` carries `AircraftId` (the callsign), `AircraftType` (the *actual* physical type), `TransponderMode`,
`StartingConditions`, `OnAltitudeProfile`, an optional `FlightPlan`, `PresetCommands`, `SpawnDelay`, `AirportId`,
`AutoTrackConditions`, and `ExpectedApproach`. `StartingConditions.Type` is the discriminator — one of `Coordinates`, `FixOrFrd`,
`OnRunway`, `OnFinal`, `Parking` — and the other `StartingConditions` fields (`Fix`, `Coordinates`, `Runway`, `Altitude`,
`Speed`, `NavigationPath`, `Heading`, `Parking`, `DistanceFromRunway`) are read selectively per type.

> `ScenarioGeneratorConfig` is named to avoid colliding with the runtime `AircraftGenerator` static class in the same namespace
> (note in `ScenarioModels.cs:197`). It's the JSON config; `AircraftGenerator` is the synthesizer; `GeneratorState` is the
> per-generator runtime cursor.

Every model class in `ScenarioModels.cs` carries a `[JsonExtensionData]` `ExtensionData` dictionary, so any deserializer, the loader included, keeps the fields YAAT does not model. `ScenarioLoader`'s logic ignores them, but a loaded generator config's extras also ride in snapshot `ConfigJson` and the hub's generator configs. `Authoring/ScenarioDocument.cs` is the reader/writer that round-trips a scenario JSON-equal, writing a member the source left out only once code gives it a non-default value (see § File map, `Authoring/`).

Two aircraft fields are **YAAT-only** and live in the aircraft's `ExtensionData`, so the file stays valid for vNAS: `yaatTaxiSeconds` (taxi time, whole seconds) and `yaatRpoNote` (the RPO note, a string), written by the Scenario Editor's Aircraft detail panel (`WorkingCopyExporter.AircraftTaxiSecondsKey`, `AircraftRpoNoteKey`). `ScenarioLoader` reads only `yaatRpoNote`: `CreateBaseState` seeds the aircraft's live `Note` from it (immediate, delayed and deferred aircraft alike; `RpoSheet.RpoNoteOf`, then `AircraftState.FlattenNote` makes a multi-line note one line and `TruncateNote` cuts it to the 64-character cap), and `NOTE` overwrites it; it is never sent to CRC. `yaatTaxiSeconds` is not read. The full export keeps them; the ATCTrainer-compatible export drops them and names each in its YAAT-only-parts warning.

Real example JSONs live in `docs/atctrainer-scenario-examples/`. Parse coverage is asserted by `VnasScenarioParseTests`
(see [scenario-validation.md](scenario-validation.md)).

### Generators

Three kinds, each with its own top-level array, runtime state, and tick loop, all sharing `IGeneratorConfig`
(cadence + activation) and `IGeneratorRuntimeState` (spawn cursor + activation edge):

| Kind | Config | Runtime | Spawns |
|---|---|---|---|
| IFR arrival | `ScenarioGeneratorConfig` | `GeneratorState` (carries a `RunwayInfo`) | `OnFinal`, in-trail spaced along a runway's final approach corridor |
| VFR arrival | `VfrArrivalGeneratorConfig` | `VfrArrivalGeneratorState` | `Bearing`, direct to a fix / the field |
| Overflight | `OverflightGeneratorConfig` | `OverflightGeneratorState` | `Bearing`, routed to an exit point and deleted past it |

**Backwards compatibility.** Only `aircraftGenerators` exists upstream. Every field YAAT adds — including
`enabled` on `ScenarioGeneratorConfig` — is optional and serialized `WhenWritingNull`, so a stock ATCTrainer
scenario round-trips byte-identical. `GeneratorConfigParityTests` guards this.

**Activation.** `GeneratorActivation.IsActive(config, elapsedSeconds)` is the single gate:
`Enabled ?? (elapsed >= StartTimeOffset && elapsed <= MaxTime)`. It is derived fresh every tick, never latched —
that is what lets an instructor toggle a generator back on after its window has expired. `Enabled` is the
instructor's live override (the editor's three-state Active checkbox); `null` means "follow the window".
When a generator is switched on manually while its next spawn is still scheduled ahead, `SimulationEngine`
pulls the cadence forward so traffic appears immediately rather than after a silent wait.

**VFR spawn siting.** `VfrSpawnSiting` re-rolls a bearing/distance/altitude (up to `MaxSpawnAttempts`) until
the point is clear of Class B/C (`AirspaceDatabase.Default.FindContaining`) and outside standard radar
separation of every airborne aircraft — 3 NM **and** 1000 ft, since terminal minima are 3 NM *or* 1000 ft
(7110.65 §5-5-4), so violating only one is not a loss of separation. A VFR code cannot legally appear inside
Class B (AIM 3-2-3.b) or Class C (AIM 3-2-4.c.3), and in solo mode a spawn inside the boundary would
immediately trip `AirspaceBoundaryHoldPhase` and orbit a fresh inbound.

**Overflight altitudes.** `HemisphericAltitude.Snap` applies 14 CFR 91.159(a) / AIM 3-1-5 to *level* transits
more than 3000 ft AGL, keyed on the aircraft's actual magnetic course toward its exit point (not the author's
"to" radial — the ground track between two points differs from a radial off the field). Off by
`snapHemisphericAltitude: false`.
Only level *overflights* are snapped — 91.159 binds level cruising flight, and a VFR arrival is descending or about
to be sequenced down. When the authored band contains no conforming level, `Snap` takes the nearest one within
`BandToleranceFt` (500 ft) of the band; beyond that the rolled altitude is kept and a warning names the generator
(widen the band or turn the snap off). The course is never re-rolled to find a fit — the author set that geometry
deliberately. The opt-out defaults to on because staging a target at a deliberately wrong altitude is a legitimate
training scenario.

**Distance and altitude bands.** Arrival defaults are 10–20 NM out (`InitialDistance`/`MaxDistance` — around the ~15-mile
call-up of AIM 4-3-2, inside the 20 NM Class C outer area) at 2500–4500 ft MSL; overflights default to 4500–7500 ft MSL
(Class C tops out at 4000 ft AGL, AIM 3-2-4.a) with `MaxDistance` 25 NM and an `exitDistance` on the far side. A generated
arrival whose `initialVsFpm` is negative with no `descendToAltitude` (`ApplyInitialVerticalProfile`) descends to field
elevation + 1000 ft (+1500 ft for jets and turboprops — the AIM 4-3-3 pattern altitudes), rounded to the hundred, with the
authored rate capped at the type's own `AircraftPerformance.DescentRate`.

**Flight plans.** A generated VFR arrival files a VFR plan to the primary airport and draws a discrete code
by its rules and that destination — modelling a VFR aircraft already receiving radar service, which is what a Class C
arrival must be (7110.65 §7-8-2.a.1). That is also what lets the destination-matching auto-delete
(`SimulationEngine.TickAutoDelete`, the `AutoDelete` spine step on every run kind) clean it up after landing.
Overflights stay cold calls on 1200; they leave via the same step's exit-radius branch instead, which skips any
aircraft a controller owns.

## Load pipeline and the immediate / delayed / deferred split

`ScenarioLoader.Load(json, groundData, rng, magneticModelDateUtc)` (`src/Yaat.Sim/Scenarios/ScenarioLoader.cs:84`) deserializes the JSON, then for
each `ScenarioAircraft` calls `LoadAircraft`, which returns a `LoadedAircraft` (or `null` when the spawn is malformed and
unrecoverable, e.g. `Coordinates` with no coordinates). Each `LoadedAircraft` routes into one of three buckets by the
load-time triage at `ScenarioLoader.cs:114`:

- **Deferred** (`DeferralReason is not null`) — the spawn *could not be positioned* (missing/unknown runway, missing ground data,
  parking spot not found). The aircraft still gets a `CreateBaseState` (so it shows in lists) but no position/phase; it is built
  by `BuildDeferredAircraft` (`:809`). The server never auto-spawns these — they sit in `ScenarioLoadResult.DeferredAircraft` as broadcast-only entries (`ScenarioLifecycleService.BuildLoadedAircraftDtos`).
- **Delayed** (`SpawnDelaySeconds > 0`) — positioned correctly but held in `DelayedQueue` until its delay elapses.
- **Immediate** (everything else) — added to the world and its presets dispatched at load; a runway start whose runway an aircraft already added occupies is queued instead, due now (`SimulationEngine.AddImmediateAircraft`), and gets its presets when it spawns.

`ScenarioLoadResult` also surfaces `HasParkingSpawns` (any immediate, delayed or deferred aircraft whose `InitialCallup` plan is a paced ground call — `StandCall`, `AfterPush` or `AfterTaxiArrival`, not `None` and not a runway plan; drives the solo-training call-up pacing gate; the plans are in [solo-training-pilot-speech.md](solo-training-pilot-speech.md), "Which spawns make the first call") and `HasArrivalGenerators`.

It also surfaces `InitialStripBayByCallsign` — the scenario's top-level `flightStripConfigurations`
(entries of `{ facilityId, bayId, rack, aircraftIds }`) resolved to a callsign-keyed
`Dictionary<string, ScenarioStripBayAssignment>`. The config references aircraft by **ULID**
(`ScenarioAircraft.Id`), but the runtime `AircraftState` only carries the callsign back to a config
entry, so `ResolveStripBayAssignments` joins ULID → callsign at load. Both load paths copy it onto
`SimScenarioState.InitialStripBayByCallsign`, where the engine's spawn hook
(`SimulationEngine.AfterAircraftSpawned`) reads it to drop configured departures straight into their
bay instead of the printer queue (see [`flight-strips.md`](flight-strips.md)).

The server's `PopulateRoom` (`ScenarioLifecycleService.PlaceLoadedAircraft`, run by a load's commit and by every reload) iterates the three buckets: immediate aircraft are added to the world and `DispatchPresetCommands` runs synchronously; delayed aircraft are queued; deferred aircraft only have their `ScenarioId` stamped and are reported in the manifest. `SimulationEngine.LoadScenario` is the standalone (test/replay) equivalent.

Placement runs the spawn hooks through `SimulationEngine.AfterLoadedAircraftPlaced`, not `AfterAircraftSpawned`: the two are the same except that placement never plans a push-back stand's push plan, since the load's prepare and a reload have planned every parked stand (immediate and delayed) into the room's `PushPlanStore` through `LoadSeeded`.

A spawn after the load (a delayed aircraft, a generator's) goes through `AfterAircraftSpawned`, which plans its stand only while the room's AI Ground is active. A replay runs its load-time aircraft through `AfterLoadedAircraftPlaced` too.

### Implied active runways

`ImpliedActiveRunways.For(result, weather, magneticModelDateUtc)` (`src/Yaat.Sim/Simulation/ImpliedActiveRunways.cs`) reads a `ScenarioLoadResult` as `Load` returned it, before any preset command is dispatched, and names the runway ends the scenario implies per airport. An airport any immediate or delayed aircraft names gets exactly the ends those aircraft use (spawns win whole): the runway of its loaded phases (an `OnRunway` spawn departs its end, an `OnFinal` spawn arrives on one) and the runways `ScenarioRunwaySignals.AircraftRunways` reads from its expected approach and its preset commands. The arrival generators add theirs; deferred aircraft imply nothing, since they have no phases. Generator runways are resolved against the primary airport only.

`ScenarioRunwaySignals` (`src/Yaat.Sim/Simulation/ScenarioRunwaySignals.cs`) parses each preset with `CommandParser.ParseCompound` and dispatches nothing, keeping its own copy of what an earlier preset changes (`APT` retargets the destination later presets resolve against, `EAPP` sets the approach a bare clearance takes). The aircraft's expected approach is its own `expectedApproach`, else the scenario's `primaryApproach` for a primary-bound aircraft; an aircraft that starts on the ground has none (a ground spawn is a departure).

A departure use is a taxi to a runway (`TAXI`, `RWY x TAXI`, `TAXIAUTO`, `TAXIALL`), or `LUAW` or the `CTO` family, which inherits the spawn runway or the runway of an earlier taxi. An arrival use is an approach clearance that resolves (a bare `CAPP` through the expected approach or an earlier `EAPP`), `CVA`, `CLAND` with a runway, or a pattern entry (full-stop evidence only). Touch-and-go, stop-and-go, low approach, option and `CTOMLT`/`CTOMRT` use the runway both ways. `EXP` (expedite), `HS`, `CROSS`, `RES`, a LAHSO crossing and `EXIT`/`EL`/`ER` name no use. An unparseable preset or an unknown runway is skipped, and conditional and timed presets count. Pattern commands resolve their runway as `PatternCommandHandler.ResolveAirportContext` does, approach clearances as `ApproachCommandHandler.ResolveApproach` does, and runway assignments and taxis as `CommandDispatcher.ResolveAirport` does.

`ScenarioRunwayUse.CountAssigned(result)` (`src/Yaat.Sim/Simulation/ScenarioRunwayUse.cs`) reads the same signals for the load prompt's per-airport counts: an aircraft counts once, at the airport of its spawn runway, else its expected approach, else its first runway-bearing preset, as a departure when it starts on the ground and an arrival when airborne. The primary airport also lists the runways its arrival generators feed. Both readers log in category `ScenarioRunwaySignals` (Debug for each runway read, Warning for a preset or runway it skips).

Only the primary airport, and only when nothing implies an end there, falls back to facility knowledge (`FacilityRunwayKnowledge.Select`: an order of preference, or a wind-form choice pruned by `RunwayUsabilityGate`) and then to the generic runway-in-use rule for the weather in force; a load has no session configuration or partner decision to consult. `ImpliedActiveRunways.RoomDefault(implied)` keeps only the airports whose implied ends name every runway there (either end counts): with no sidecar naming runways, the guess otherwise only pre-fills the mentor's prompt.

What facility knowledge names is only offered: `RoomDefault` leaves it out, so a San Francisco scenario without runways of its own starts the room on none and offers the SOP's configuration.

The prompt's pre-fill is `ImpliedActiveRunways.OfferedToMentor(implied)` (called by yaat-server `ScenarioLifecycleService`): an airport whose deduced ends are all arrivals has nothing saying where it departs, so each end is offered both ways (`A28R A30` becomes `28R 30`), while a mixed list is offered as given (a scenario whose sidecar names runways shows no runways question). `RoomDefault` reads the unpromoted `For` result, so the room's starting runways are unchanged.

What a room starts on is decided at `PopulateRoom`, before the aircraft are placed (their preset commands may read it): the room's carried answer for the scenario (a load), else per airport the sidecar's `activeRunways`, else the runways the scenario's time-0 `ARWY` initialization triggers set (`ScenarioArwyTriggers.AtStart`; a later trigger is not read here), else `RoomDefault` (`ScenarioArwyTriggers.StartingRunways`; a sidecar entry wins even when it is `NONE`); a recording or checkpoint that stored no starting runways keeps the sidecar, else `RoomDefault`, without reading the triggers; a restart starts on the list in use at that moment; a rewind, recording load or checkpoint restore starts on the value the session started on instead (`SimScenarioState.InitialActiveRunways`).

The load result's session-setup prompt (`SessionSetup`) carries the active-runways section only when the scenario is not solo, its sidecar names no runways, the room's `ScenarioAnswers` has no answer for it and the time-0 `ARWY` triggers do not already cover the primary airport and every airport the prompt would offer (`ScenarioArwyTriggers.CoversPrompt`; an `ARWY {airport} NONE` trigger does not cover, and a scenario with no airport to ask about counts as covered). See [server-rooms-and-hub.md](server-rooms-and-hub.md#scenario-load-prepare-commit-and-the-load-flag) (Active runways).

A scenario sidecar (`{ARTCC}/Scenarios/{scenarioId}.json`, read by `ScenarioSidecarLoader`) holds optional keys. `activeRunways` is airport → tokens; `ScenarioSidecar.ActiveRunwayTokens` is the file's lists (an airport set to `[]`, NONE, kept as an empty list; this is what `ScenarioSidecarWriter` writes) and `ActiveRunways` is derived from it. Both are null when the key is absent (or JSON `null`), which leaves the runways to the room (the mentor is still asked), and non-null when the key is present, even when every airport in it fails to read.

`studentLowestPosition` is a level code (`DEL`, `GND`, `TWR`, `APP`, `CTR`, case-insensitive) giving the lowest position type a solo student works; a code that does not read is a load warning and the key is ignored.

The sidecar also carries the YAAT-only scenario parts: `vfrArrivalGenerators`, `overflightGenerators`, `liveSession`, `aircraftGeneratorsEnabled` (IFR generator id → enabled) and `aircraft` (scenario aircraft id → `yaatTaxiSeconds`, `yaatRpoNote`). Of these, `ScenarioLoader` reads only an aircraft's `yaatRpoNote`, to seed its live Note (above). `ScenarioSidecarMerge.Merge` folds them into the scenario JSON at a fresh load (yaat-server `ScenarioLifecycleService.PrepareScenarioAsync`, before the resource manifest is read; the sidecar is the bundled tree's, or the text a Test in Room load carries, read by `ScenarioSidecarLoader.ReadText` and replacing the bundled one) and when the Scenario Editor opens a working copy (below): a sidecar generator list replaces the JSON's list of the same kind, and `liveSession`, each switch and each aircraft field win over the JSON's. An id the scenario lacks, or an entry that does not read, is a load warning prefixed with the sidecar's path (`ScenarioSidecar.SourcePath`). Schema and examples: `src/Yaat.Sim/Data/ARTCCs/README.md` (Scenario parts).

`ScenarioEditSession.Open` reads the working copy through `ScenarioSidecarFiles` and edits the merged view: one document holding the copy and its sidecar's YAAT-only parts, with one undo stack. The sidecar is the one file beside the working copy, `{store}/{ARTCC}/local/{id}.sidecar.json` (`LocalScenarioStore.GetScenarioSidecarPath`), resolved from the store's ARTCC and id, never from the copy JSON and never from the sidecar checkout setting (the Airport Editor's alone). A copy made from the vNAS mirror (`CreateWorkingCopy`, and a fresh copy beside, `CreateFreshCopyFromMirror`) gets YAAT's bundled sidecar for its id copied there once by the store itself (`ScenarioSidecarFiles.FindBundled` over the `bundledArtccsFolder` the store is constructed with, the `Data/ARTCCs` folder shipped beside the client; Find & Replace's save from the mirror seeds the same way); after that the local file is the author's own. A text no working copy stands behind, an unreadable sidecar or one the writer would refuse to edit turns sidecar writing off (`ScenarioSidecarOff`: `NoPlace` with "Sidecar writing is off: the working copy has no place for a sidecar.", `UnreadableSidecar`), and then nothing is merged and the parts stay in the copy. A save splits the merged text (`ScenarioSidecarSplit.Split`, all five kinds): the parts move to the sidecar through `ScenarioSidecarWriter.Write`, the rest is written to the copy indented through `LocalScenarioStore.TrySaveWorkingCopy`. Each write carries the stamp of its file as the session read it; either file changed on disk since gives `ScenarioSaveOutcome.ChangedOnDisk` (`ChangedFile` says which), and a sidecar write failure `SidecarFailed`; the refusal carries `ScenarioSaveResult.Changes` (`ScenarioChangedOnDisk`: which files changed and their stamps now), which the editor's question names and `ScenarioEditSession.AdoptChanges` takes when the user answers Overwrite; the sidecar going first so a failure leaves the copy untouched, and `ScenarioSaveResult.SidecarWritten` saying the sidecar was already written when the copy's refusal came (the question then adds `ChangedOnDiskFiles.SidecarSaved`: its first line says the YAAT-only settings were already saved, and its advice says Reload from disk keeps what the sidecar holds). Every save that writes the sidecar first backs it up (`LocalScenarioStore.BackUpLocalScenarioSidecar`, to `_backups/{ARTCC}/{id}/sidecar/{stamp}.json`; a failure is `SidecarFailed`, "Could not back up the scenario sidecar: {message}", with nothing written), and a save that moves parts out of the copy passes `forceBackup`, so it takes one backup of each even with backups at 0. Sidecar entries the copy lacks (`UnmatchedAircraft`, `UnmatchedGeneratorsEnabled`) are kept in the sidecar. `activeRunways` and `studentLowestPosition` are not part of the merged view (`ScenarioSidecarOnly`): a save writes only the one the editor changed since the last save and leaves the other as the file holds it, except the save after an Overwrite of a changed sidecar, which writes both as the editor shows them (a key the editor lacks is removed), so the file ends up matching the editor. An `activeRunways` airport key written before navdata loaded (a non-CONUS ICAO such as PHNL) is keyed as `NavigationDatabase.NormalizeAirport` gives it now (HNL) whenever the runways are edited, so the save writes one entry. Three other readers read a copy merged with its sidecar through `ScenarioSidecarFiles.Merge` without opening a session: the JSON export (`ScenarioExportViewModel`, for its checks and YAAT-only report, over the sidecar text its one export read carried; the written file stays the plain copy), the RPO sheet (`RpoSheetViewModel`, so the sidecar's notes and taxi seconds reach the sheet) and the merge window's Apply checks (`ScenarioMergeViewModel.CheckMerged`; the merge writes plain text). An unreadable sidecar is read plain, never skipped. Merges, compares, search and replace, procedure fixup and the browser rows read the plain copy.

The solo student's lowest position worked (`SimScenarioState.StudentLowestWorkedLevel`, see [solo-training-pilot-speech.md](solo-training-pilot-speech.md) "Who the pilot calls") is seeded by `StudentLowestWorkedSeeding` when a solo scenario loads or a loaded one turns solo, from the first valid source, never above the student's own level: the room's `ScenarioAnswers` entry, else the sidecar's `studentLowestPosition`, else the student's own level.

A rewind, recording load or checkpoint restore does not re-seed it; the tape's recorded `StudentLowestWorkedLevel` setting change (written at load for a fresh log) or the snapshot sets it. The prompt's worked-positions section is asked only when a solo student's position has a type above delivery and neither a carried answer nor a valid sidecar value settles it.

### The resource manifest

`ScenarioResourceManifest.FromJson(json)` (`src/Yaat.Sim/Scenarios/ScenarioResourceManifest.cs`) lists, without loading anything, what a scenario will fetch: `ArtccId`, the roster's `NeighbourArtccIds` (own ARTCC excluded), and the FAA-coded `AirportIds` the loader will ask `IAirportGroundData.GetLayout` for, primary airport first.

It names the primary airport, each aircraft's `airportId`, departure and destination, the starting-condition airport chains (shared with the loader through `ScenarioLoader.LayoutAirportIds`, so the two cannot drift), a VFR arrival generator's `directTo` when it is an airport, and the runway airports of the arrival and overflight generators.

It also names the airport a preset command carries once parsed with `CommandParser.ParseCompound` (`DEST`/`APT`, the approach clearances, join, straight-in, expect and visual approach, a military-route exit to an airport, read from the destination of `ClearedOutOfMilitaryRoute` in `ScenarioResourceManifest.CommandAirport`). A preset that fails to parse names nothing, so free text such as `SAY REQUEST VFR ON TOP` is never an airport.

Unreadable JSON, including explicit `null` lists or fields, comes back as `ReadError` rather than an exception.

`ScenarioResourceManifestTests.Corpus_LoaderAsksForNoAirportOutsideTheManifest` is the drift guard: it loads every scenario in `docs/atctrainer-scenario-examples/` and the test-data scenarios through a recording `IAirportGroundData` and fails on any airport the manifest did not name. The server's load prefetches what it names before the loader runs ([Server orchestration](#server-orchestration-and-the-rewind-reload-twin-path)), and a restore or recording load pins it.

`MapRequiredAirportIds` is the subset that needs a full ground map: the primary airport, and each aircraft's `Parking` airport or ground-spawn airport of a `Coordinates` / `FixOrFrd` start (`ScenarioLoader.MapRequiredAirportIds`, sharing `IsGroundSpawn` with the loader); an `OnRunway` or `OnFinal` start, flight-plan airports, presets and generators need none, so a missing map there is not a load warning (see [Fetch outcomes and load warnings](#fetch-outcomes-and-load-warnings)).

The manifest's `ArtccId` is the scenario's own, upper-cased like the loader's `ScenarioLoadResult.ArtccId`; `ArtccConfigService` treats ARTCC ids case-insensitively.

## The five spawn-condition types and phase-list seeding

`LoadAircraft` (`ScenarioLoader.cs:434`) switches on `StartingConditions.Type`:

| Type | Position source | Phase seeding | Notes |
|---|---|---|---|
| `Coordinates` | explicit lat/lon | none until ground check (below) | airborne unless at/near field elevation with no positive authored speed |
| `FixOrFrd` | `FrdResolver.Resolve(fix)` | none until ground check | accepts a fix name or an FRD string |
| `OnRunway` | `AircraftInitializer.InitializeOnRunway` | `LinedUpAndWaiting → Takeoff → InitialClimb` | helicopter swaps in `HelicopterTakeoffPhase`; sets the `InitialCallup` plan by the runway-spawn rules (`RunwaySayOnly` / `RunwayNoPreset` / `None`); the loader and the generator set `Procedure.DepartureRunway` to the spawn runway, as a held-runway spawn does (the Info column's "Departing 28R", SID runway transitions and a re-TAXI's takeoff-clearance note read it) |
| `OnFinal` | `AircraftInitializer.InitializeOnFinal` | `FinalApproach(SkipInterceptCheck) → Landing` | helicopter swaps in `HelicopterLandingPhase` |
| `Parking` | `layout.FindParkingByName ?? FindSpotByName` | `AtParkingPhase` | sets `Ground.AutoDeleteExempt`, the `InitialCallup` plan and, for an after-taxi-arrival plan, `Ground.PresetTaxiStop` |

`Coordinates` and `FixOrFrd` share a code path.

The ground check runs **before** the cruise-speed default: if the authored speed is non-positive (`0` when both altitude and speed are omitted, `-1` when altitude is authored but speed omitted) and altitude is within 200 ft of field elevation, the aircraft is a ground spawn — speed is forced to `0`, it is marked `IsOnGround`, given an `AtParkingPhase`, assigned a ground layout and (mirroring the `Parking` path) flagged `Ground.AutoDeleteExempt` so it isn't culled under `autoDeleteMode: Parked`.

`ArmCoordinateGroundSpawn` then snaps it onto the nearest taxi edge (`GroundSpawnSnap.Apply`, below), records the movement-area taxiway it sits on as `Ground.SpawnTaxiway` (`GroundSpawnSnap.SpawnTaxiwayAt`, judged from the pre-snap position), and gives it its `InitialCallup` plan and `PresetTaxiStop` (an airport with no layout gets `None`).

Only an airborne spawn falls through to `AircraftPerformance.DefaultSpeed`. Order matters: resolving the default first would turn the `-1` sentinel into a positive cruise speed and spawn a field-elevation departure airborne.

`AircraftInitializer` (`src/Yaat.Sim/Scenarios/AircraftInitializer.cs`) is the shared phase/pose builder:

- `InitializeOnRunway` (`:28`) places the aircraft at the runway threshold, heading down the runway, `IsOnGround=true`, speed 0.
- `InitializeAtParking` (`:51`) places it at the parking node, using the node's `TrueHeading` (or 0).
- `InitializeOnFinal` (`:71`) computes distance from `DistanceFromRunway`, else from requested altitude via the glideslope, else
  defaults to 5 nm; positions the aircraft on the extended centerline; sets the speed from the uncontrolled
  final-approach schedule evaluated at that distance (`FinalApproachSpeedSchedule.SpeedAtDistanceKts`: `>=10.5 nm →
  clean ≈ Vref+70 capped by wake class 240/220/210`, `>6 nm → approach-flap ≈ Vref+45`, `>4 nm → 1.3·Vref`, else
  `Vref+8`; turboprops Vref+55 capped 200, pistons Vref+35 capped 120, ±5 kt per-callsign jitter). The glideslope angle comes from
  `GlideSlopeGeometry.AngleForCategory` (3° standard, 6° helicopter; `src/Yaat.Sim/Phases/GlideSlopeGeometry.cs:17`).

See [phases.md](phases.md) for what each seeded phase does once the aircraft starts ticking, and
[aircraft-data-model.md](aircraft-data-model.md) for the `AircraftState` / `PhaseList` shapes.

## `CreateBaseState`, approach inheritance, beacon assignment

`CreateBaseState(ac, primaryAirportId, primaryApproach)` (`ScenarioLoader.cs:211`) builds the shared `AircraftState` skeleton — callsign, type, airport id, transponder, flight plan, approach — that all five spawn types then fill in with position/phase. Three decisions matter:

- **Actual vs filed type.** `AircraftType` (top-level) is the *physical* type and always wins for performance. The filed FP type
  (`FlightPlan.aircraftType`) is opt-in: `FlightPlan.AircraftType` is only populated when the JSON explicitly sets it.
  The filed string runs through the shared parser (`FlightPlanNormalization.SplitTypeAndSuffix`, applied by
  `AircraftFlightPlan.ApplyFiledAircraftData`): `FlightPlan.AircraftType` holds the bare type, a count or `H` indicator (`2/C130/G`,
  `H/A306/L`) goes to `NumberOfAircraft`/`HasSpecialAircraftIndicator`, and the suffix to `EquipmentSuffix` — from the filed string when
  present, else from the actual type, else it stays empty (vStrips shows nothing after the type, as vNAS does; only the DA/VP/NEW new-plan
  and handoff defaults are `A`). A cold-call aircraft (no `flightplan` block at all) gets a blank suffix. The scenario
  exporter writes `AircraftFlightPlan.FiledAircraftData` back, so a round trip keeps all four.
- **Approach inheritance.** `PrimaryApproach` is only inherited when the aircraft has no `ExpectedApproach` of its own **and** its
  destination matches the primary airport (or has no destination, or there's no primary airport). The destination match
  compares them with `NavigationDatabase.AirportIdsMatch` (the navdata's ICAO/FAA pairs, so `HNL` and `PHNL` are one airport). An aircraft destined elsewhere never inherits the
  primary's approach, even if the same approach id exists at its destination.
- **Beacon.** Assigned by `ScenarioLoader.AssignSpawnBeacons(beaconPool, result.AllAircraftStates)`, a **post-load pass** rather than an inline step: the pool's banks depend on the ARTCC config and the student position, known only once the scenario is parsed. `SimulationEngine.LoadScenario` runs it right after its `configureBeforePresets` callback, and the server's `ScenarioLifecycleService.PopulateRoom` after it has resolved the student position; both set the pool up first with `SimulationEngine.ConfigureBeaconCodes`.

  *Whose banks*: `BeaconBankSource.For` goes from the student's facility up through its parents and takes the first that has any, ERAM banks at a center and STARS banks at a TRACON. A tower has none, so it takes its TRACON's. With no student position the ARTCC's own are used. With no bank found, or no ARTCC config, codes are given in order from `0001`.

  *Which bank, in what order* (`BeaconBankSet`): ERAM banks are Internal for a flight bound for an airport of the ARTCC, wherever it came from, and External for any other, one with no destination included; each category is used by priority, then subset. STARS banks are those of the flight's rules, then the `Any` ones, in the order of the config. The airports of the ARTCC are the ids of its facilities, the `internalAirports` of its STARS configs and the ERAM config's own.

  *Which code*: a free code picked at random from the first bank that has one, with a stream of the pool's own seeded from the session's seed, so no draw moves `World.Rng`; when every bank is full, the next code in order. `BeaconCodePool.AssignCode(BeaconFlight)` is the one allocator for spawns, filings and recycles, so no code it gives is one it has already given to a live aircraft, after a restore too.

  *Codes in use* (`SimulationEngine.BeaconCodes.cs`, `Banked` sessions alone): a code is used from the draw on, for a flight still waiting to spawn as well. A code typed by a controller is marked used. A code is released when its aircraft gets another, leaves the world (`RemoveFromWorld`, or `AddToWorld` for one a same-callsign spawn replaces) or is dropped from the spawn queue (`DropQueuedSpawns`), unless another aircraft has it.

  The snapshot carries the list, and a replayed generator spawn draws again as the live one did ([snapshots-and-replay.md](snapshots-and-replay.md)).

  *Old recordings*: `SimScenarioState.BeaconAllocation` is `Banked` for the server's fresh live load alone. A session recorded without the switch is `Sequential` and keeps its codes: in order, from the STARS banks of the student's own facility in yaat-server, from `0001` in a `LoadScenario` replay. In order, a refused `ADD` still uses up a code, since recordings hold their refused `ADD`s and run them again.

  A cold-call aircraft gets no `AssignedCode` and squawks 1200 (VFR conspicuity), unless it is owned and handed to the student: `ApplyAutoTrackConditions` then files its plan and a discrete code at spawn (see "AutoTrack at spawn"). A preset `SQV` still leaves Code on 1200 with that discrete code assigned.
  `InferFlightRules` (`:161`) returns the explicit `rules` if set, else `VFR` when there's no FP or cruise altitude ≤ 0, else
  `IFR`.

`DispatchPresetCommands` also backfills a missing destination for *filed* plans to the primary airport
(in `DispatchPresetCommands`) so arrivals show in STARS lists; cold-call aircraft are left destination-less until a controller
files via `DA`/`VP`.

## Navigation route building and the RouteExpander mismatch footgun

`ArrivalRouteResolver.PopulateNavigationRoute` (`src/Yaat.Sim/Scenarios/ArrivalRouteResolver.cs`) turns
`StartingConditions.NavigationPath` into the aircraft's `Targets.NavigationRoute`. It expands the path with
`RouteExpander.Expand(navigationPath, navDb, includeAllTransitionsOnMismatch: false)`, resolves each fix to a position (dropping
unresolvable fixes with a warning, collapsing adjacent duplicates), appends CIFP STAR runway-transition fixes
(`AppendStarRunwayTransition`), then chains the remaining filed route via `RouteChainer.AppendRouteRemainder`. `AppendStarRunwayTransition` also returns the STAR's published terminal (FM/VM) courses by fix name, so the spawned route's last fix keeps the course it hands off on and the aircraft awaits vectors there instead of turning direct to the destination. The courses are read from the common route's legs and from the runway transition's, a transition's course replacing a common-route one on the same fix; a STAR that publishes its FM leg in the common route and has no runway transitions (BRIXX4 into KSJC) is a distinct shape, pinned by `Brixx4CommonRouteFmCourseTests`. The STAR's published altitudes and speeds for a spawn (`ResolveStarConstraints`, `AircraftGenerator.ResolveStarRestrictions`) come from the common route, the runway transition and, once the route is on the aircraft, the enroute transition it flies (`ResolveFlownTransitionTargets`), plus the speed published where that transition meets the common route (`ResolveJunctionSpeedTargets`); where both publish a fix, the common route's figure stands. A descend-via spawn with no altitude starts at or above its first published crossing, also above FL240.

> **`ArrivalRouteResolver` is shared.** `PopulateNavigationRoute`, `ApplyAltitudeProfile` and `ApplyStarSpeedRestrictions` (below) were extracted from
> `ScenarioLoader` into this helper so the `ADD … {wpt}.{star}[.{rwy}]` on-STAR spawn variant (`AircraftGenerator.GenerateOnStar`)
> builds its arrival route and descend-via overlay through the exact same code as a scenario-defined `onAltitudeProfile` arrival.

> **The `includeAllTransitionsOnMismatch: false` argument is load-bearing.** Passing `true` for a flying route makes a
> radar-vectors SID (NIMI5/OAK6) fabricate a turn-back through every synthetic `[OAK, …]` transition fix. The scenario loader is
> in the "navigation route" caller class and must pass `false`. The full explanation of this footgun — the data shape, the
> emit-all-vs-emit-nothing decision, and the complete caller table — lives in
> [navigation-database.md](navigation-database.md#the-rv-sid-footgun). Do not restate it; if you add a new route-building call
> site here, follow that doc's rule.

Heading derivation runs after route population (`ScenarioLoader.cs:295`): a scenario-assigned `Heading` (magnetic) is converted
to true via `MagneticDeclination.MagneticToTrue`; else the heading points at the first nav-route fix; else 0.

## SID / STAR version-upgrade substitution

Before route population, `ResolveVersionChanges(navigationPath, state, warnings)` (`ScenarioLoader.cs:607`) walks the nav-path
tokens and upgrades stale procedure versions in place. For each non-numeric token it calls `navDb.ResolveSidId` / `ResolveStarId`
(which strip a single version digit and match the current cycle, and never resolve an FRD such as `SFO145002` — see [navigation-database.md](navigation-database.md)); when the
resolved id differs from the raw one, it:

1. Replaces the procedure token in both the nav path and `FlightPlan.Route`.
2. Checks the adjacent transition fix (the **next** token for a SID exit, the **preceding** token for a STAR entry). If that fix
   is no longer on the upgraded procedure (`IsFixOnSid` / `IsFixOnStar`, which check NavData body + enroute transitions + CIFP
   runway-transition legs), it substitutes the geographically **closest** valid transition fix
   (`FindClosestTransitionFix` / `…ToPosition`). When the old fix isn't even in the navdb, it falls back to the fix beyond it as
   the geographic reference.

The modified path is returned and `state.FlightPlan.Route` is updated in place. This is why a scenario filed against an older
AIRAC still routes correctly without re-authoring.

## The descend-via altitude-profile overlay

When `ScenarioAircraft.OnAltitudeProfile` is true, `ArrivalRouteResolver.ApplyAltitudeProfile(state, navigationPath, warnings)`
acts as an auto-DVIA at spawn. It finds the STAR token in the path, resolves the CIFP STAR
(`navDb.GetStar`), builds an ordered leg list (common legs + the runway transition selected by `FindRunwayTransition` — explicit
designator → `DestinationRunway` → first available), resolves those legs to `NavigationTarget`s via
`DepartureClearanceHandler.ResolveLegsToTargets`, then **overlays** the altitude/speed restrictions onto the matching fixes
already in `Targets.NavigationRoute` (matching by name). It sets `Procedure.ActiveStarId` and `Procedure.StarViaMode = true`, and
immediately applies the first constrained fix's restrictions via `FlightPhysics.ApplyFixConstraints` so the aircraft starts
descending toward the first constraint at spawn rather than after coasting through unconstrained fixes. If the path names a
procedure-shaped token that NavData doesn't know, it warns and applies nothing.

A level STAR spawn (`ScenarioAircraft.OnAltitudeProfile` false, or `ADD … LVL`) calls `ArrivalRouteResolver.ApplyStarSpeedRestrictions` instead: a STAR clearance authorizes its published speeds with or without "descend via", but not its altitudes (7110.65 5-7-1.d NOTE; AIM 5-4-1.a.2(a) NOTE 1). Both entry points share `ResolveStarConstraints` (`FindStarToken`, then the CIFP legs by fix name). The speed-only path copies each published speed restriction onto the matching route fix and sets `Procedure.ActiveStarId`, leaving `StarViaMode` off and the altitudes off the route, so the aircraft holds altitude and flies the published speeds. A later `DVIA` overlays the altitudes in place (`NavigationCommandHandler.OverlayActiveStarRestrictions`) every time it is issued.

The warning "STAR {token} not found in NavData — published speeds not applied" (or "— descend-via constraints not applied") fires only for a token with trailing digits that resolves as nothing a route may name: not a STAR, SID, airway, military route, fix, navaid, airport or fix/radial/distance point (`WarnUnknownStarToken`, `IsKnownNonStarToken`).

## `GroundSpawnSnap` for coordinate ground spawns

`Coordinates` / `FixOrFrd` ground spawns express "ready to taxi from this point" — but the authored coordinates are usually a few feet off the nearest taxiway edge, which would force any subsequent `TAXI` to cut diagonally across terrain.

After heading derivation (`ScenarioLoader.LoadAircraft`, through `ArmCoordinateGroundSpawn`), `GroundSpawnSnap.Apply(state, layout)` (`src/Yaat.Sim/Data/Airport/GroundSpawnSnap.cs:53`) snaps an on-ground aircraft onto the nearest taxi edge and rotates its heading to that edge's bearing — choosing the edge direction closer to the aircraft's original heading as a tiebreaker.

It runs at load time (before the first tick) so a paused-at-load scenario shows the snapped pose with no visible teleport. It is bounded by `MaxSnapDistanceFt = 200.0` (`:39`); beyond that, or when no edge is found, it logs a warning and leaves the pose unchanged. It does **not** apply to `Parking` (already on a graph node), `OnRunway`/`OnFinal`, or airborne aircraft.

`Apply` returns the nearest taxi edge it found, with its distance measured from the pose before any snap — also when that edge lies beyond `MaxSnapDistanceFt` and the pose is left unchanged — or null when the aircraft is airborne or no edge was found.

`GroundSpawnSnap.SpawnTaxiwayAt(layout, preSnapPosition, nearest)` reads it to decide whether the spawn sits **on a taxiway**: the edge is within 150 ft (`RampLaneReposition.CurrentLaneMaxFt`), carries a name that `MovementAreaClassification` counts as movement area, and no parking or helipad node and no straight `RAMP` connector edge (which `FindNearestTaxiEdge` skips) is nearer to the pre-snap position than it.

A stand within a lane's width of a taxiway is therefore at the stand, not on the taxiway. The name it returns is `Ground.SpawnTaxiway`, which the solo stand call names ("on taxiway K", [solo-training-pilot-speech.md](solo-training-pilot-speech.md)).

## The `ADD` command grammar and trailing-override slot-skip

`SpawnParser.Parse(args)` (`src/Yaat.Sim/Scenarios/SpawnParser.cs:5`) parses the `ADD` argument string into a `SpawnRequest`. The
grammar is `{rules} {weight} {engine} {position…} [type] [*airline]`:

- **rules** — `I`/`IFR` or `V`/`VFR`.
- **weight** — `S` (small — CWT I), `S+` (smallplus — CWT H upper-small bizjets/commuters), `L` (large — mainline narrow-body + regional jets), `H` (heavy).
- **engine** — `P` (piston), `T` (turboprop), `J` (jet), `H` (helicopter). `ValidateCombo` (`:338`) rejects the four impossible
  fixed-wing combos (Heavy+Piston, Heavy+Turboprop, Small+Jet, SmallPlus+Piston); `H` is valid with any weight (the weight token
  is cosmetic for rotorcraft — see the helicopter bucket below).
- **position** — index 3 onward, one of five variants (see table below).

The trailing overrides (an explicit type like `B738`, an airline like `*UAL`) are parsed **right-to-left from the end, stopping
at index 4** (`:41`). The stop-at-4 is the slot-skip that protects the first position token (index 3): a runway like `28R` looks
exactly like an ICAO type (3–4 chars, letter+digit, per `IsLikelyAircraftType`), but at index 3 it is the position, not
a type override. (This is the same left-to-right-vs-right-to-left slot-skip discipline used elsewhere for optional trailing args.)
`IsLikelyAircraftType` accepts a letter+digit designator syntactically (works before the specs DB loads), but an **all-letter**
code (`PUMA`, `GAZL`, `LYNX`) only when `AircraftCategorization.IsKnownType` confirms it's a real ICAO type — so an all-letter
airport ICAO or fix name on a STAR arrival (`KOAK`, `TBARR`) is never misread as an aircraft type.

Position variants, dispatched from the position tokens at `SpawnParser.cs:66`:

| Leading token | Variant | `SpawnPositionType` | Required tail |
|---|---|---|---|
| `-{bearing}` | bearing | `Bearing` | `{distance} {altitude}` (inbound to primary airport) |
| `@{fix}` + numeric | at-fix | `AtFix` | `{altitude}` (fix or FRD) |
| `@{name}` (no numeric) | parking | `Parking` | parking/helipad name |
| `{runway}` alone | lined up | `Runway` | — |
| `{runway} {n}` (numeric) | on final | `OnFinal` | `{distance_nm}` |
| `{runway} {route}` (non-numeric) | departure lined up | `Runway` | dot-joined route (e.g. `NIMI6.OAK.SAU` → space-joined) |
| `{wpt}.{star}[.{rwy}]` (dotted) | arrival on STAR | `OnStar` | `[altitude] [SP{kts}] [LVL] [airport]` — IFR only; dispatched *before* the trailing scan |

The `OnStar` dispatch is the one exception to the index-4 slot-skip: because its position token (index 3) contains a `.` and is
unambiguous, `Parse` routes it to `ParseOnStarVariant` *before* the generic right-to-left type/`*airline` scan, so that variant
owns its full order-independent trailing parse (`SP###` speed, bare-number altitude, `LVL`, airport, type, `*airline`).
`GenerateOnStar` builds the route via `ArrivalRouteResolver` — plus the descend-via overlay, or with `LVL` only the STAR's published speeds — and computes a default establishment altitude
from the STAR's published crossings (3:1 gradient, AIM 5-4-2.b) when none is given.

The `@`-prefix disambiguation (`:71`) switches on token **count**, not on whether the second token parses as a number: `@GATE3`
alone is a parking spawn, `@FIX 5000` is an at-fix airborne spawn, and anything longer is an error. Counting rather than sniffing
for a number is what keeps an AGL altitude (`@SUNOL KOAK+010`) on the at-fix path instead of falling through to parking.

Altitude arguments on the bearing and at-fix variants resolve through `AltitudeResolver.Resolve()`, so `035` = 3500 ft, `005` =
500 ft, `3500` = 3500 ft, and `KOAK+010` = 1000 ft AGL. Zero, negative, and unparseable values are rejected, as are extra position
tokens. The `SpawnRequest` shape and field-per-variant usage is in `src/Yaat.Sim/Scenarios/SpawnRequest.cs`.

## `AircraftGenerator`: buckets, airline-fleet coupling, fallback chain, callsigns

`AircraftGenerator.Generate(request, primaryAirportId, existingAircraft, groundLayout, rng, beaconPool)`
(`src/Yaat.Sim/Scenarios/AircraftGenerator.cs`) is the synthesizer, used by both the `ADD` command and the arrival generator.
`GenerateCore` does, in order:

1. **Airline first (IFR only).** For IFR, pick the airline *before* the type so the type can be constrained to that airline's
   real fleet (`ResolveAirline`). Resolution order: explicit `*airline` override (always wins, even when that airline does not fly the type) → for an explicit type with no `*airline`, `PickAirlineForType` (below) → for an untyped spawn, `PickCompatibleAirportAirline` (the airport's `AirportAirlines` that operate the `(weight, engine)` bucket, weighted linearly by arrival count) → `PickCompatibleAirline` (any curated airline with fleet overlap). VFR uses N-numbers and has no airline.

   **Typed ADD.** `PickAirlineForType` picks an airline that operates the typed type, so the typed type is never changed: first the key airport's `AirportAirlines` that operate it (`AirlineFleets.Operates`), weighted linearly by arrival count; then the curated `Airlines` that operate it, sorted ordinally by ICAO code; then, only when no curated airline does, every operator in `AirlineFleets` in the same order; else null, which gives an N-number callsign. The key airport is the scenario's primary airport, or for the STAR form its destination airport when it names one. The pick takes one `rng` draw whenever the untyped bucket pick would have drawn (`BucketPickDraws`) or the type has any operator, and uses 0.0 only when there is no candidate at all (an N-number either way): the airline step consumes what the old typed path did when the callsign kind is unchanged, and a typed ADD whose airline appears or disappears still shifts the stream by the callsign's own draws (`GenerateAirlineCallsign` two, `GenerateNNumber` six).
2. **Type.** `ResolveType`: an explicit type wins outright. Otherwise it picks from the `TypeTable` bucket for
   `(weight, engine)`. When the exact bucket exists and the airline has fleet data, it filters to types the airline
   actually operates (per `AirlineFleets`); if there's no overlap it logs a warning and uses the full bucket pool — it does
   **not** silently swap engine type. When the exact bucket is *empty* (e.g. `Heavy+Piston`), it walks
   `EnumerateBucketFallbackChain`: exact → same engine, nearest weights → same weight, other engines → any remaining.
   **Engine wins over size** so a piston request resolves to a piston type whenever any piston bucket has entries. The airline
   filter is dropped on the fallback chain.
3. **Callsign.** `GenerateCallsign`: VFR or airline-less → `GenerateNNumber` (FAA N-number, leading digit 1–9, up to 2
   trailing letters, `I`/`O` excluded); else `GenerateAirlineCallsign` (`{airline}{3-or-4 digits}`). Both retry up to 100 times
   against the existing-callsign set, then fall back to a wide random.
4. **Beacon / transponder.** Parking spawns sit on `Standby`; everything else squawks Mode C. VFR gets no assigned code and
   squawks 1200 (until auto-track files a plan and discrete code for one handed to the student); an IFR aircraft, or a VFR one with a filed destination, takes its discrete code from the pool by the plan it was built with, once its position is built.
5. **Position.** Switches on `SpawnPositionType` to the matching `Generate*` method, each of which uses the same
   `AircraftInitializer` / `GlideSlopeGeometry` as the loader.

The `TypeTable` buckets span four weight tiers that track RECAT CWT category: `Small` (CWT I — GA/light and light
bizjets), `SmallPlus` (CWT H — upper-small business jets `C560`/`C56X`/`C680`/`LJ60`/`LJ45` plus the commuter turboprops
`AT72`/`DH8C`/`SF34`/`B190`/`B350`), `Large` (mainline narrow-body `B737`/`A320` family **plus** regional jets
`CRJ7`/`E170`/`E75L`/`E145`/`E135`, CWT F/G), and `Heavy`. SmallPlus has no piston bucket (it falls back to `Small`). The
SmallPlus turboprop pool deliberately keeps the CWT G commuter turboprops — their far lower landing energy and superior
low-speed deceleration keep them short-field appropriate (e.g. OAK 28R, 5,448 ft) even where approach speed alone (SF34)
matches the regional jets — which is why no `Large+Turboprop` bucket exists. The weight↔CWT split matters for wake spacing: a SmallPlus follower still spans weightCode LARGE (those CWT G
turboprops) and SMALL (CWT H), so it maps to the coarse `Large` wake class (`SimulationEngine.WakeClassForWeight`), while each
spawned type's precise CWT still drives ATPA.

There is one **helicopter** bucket, `(Small, Helicopter)` = `R22`/`R44`/`B06` — the light-civil pool auto-selected by
`ADD {rules} {weight} H @spot` when no explicit type is given. It is keyed on `Small` only; any other weight + `H` resolves to it
via the fallback chain (engine-wins-over-size), which is why the weight token is cosmetic for helicopters. These three are the
only helicopters with a per-type `AircraftProfiles.json` profile, so they are the only heli codes that satisfy
`AssertEveryTypeResolves`; heavier heli types (`H60`, `S76`, `EC35`, …) are reachable only as explicit type overrides, where the
category resolves via `AircraftCategorization` and performance falls back to the `CategoryPerformance.Helicopter` baseline. `H`
never appears in the scenario arrival generator (`SimulationEngine.ResolveEngine` maps only Piston/Turboprop/Jet), so random
arrival streams don't spawn helicopters — they enter only through `ADD`.

The bucket↔fleet coupling is validated at startup by `AssertEveryTypeResolves` (`:42`): every `TypeTable` type must resolve
through both `AircraftProfileDatabase` and `AircraftCategorization` (with the expected category), every **jet** type must resolve
to a CWT category (so a non-resolvable designator like `E175`-instead-of-`E75L` can't silently go wake-unknown), and every
curated airline in `Airlines` must exist in `AirlineFleets`. It throws loudly rather than degrading to category-default
performance or pairing `SWA` with an `A320`. This table is tuned often — keep it in sync with the data DBs or the startup
assertion fails.

`BuildAddFlightPlan` (`:101`) encodes the cold-call vs filed split: a VFR `ADD` builds a blank `AircraftFlightPlan`
(`HasFlightPlan=false`) — the controller files later; an IFR `ADD` builds a filed plan with the generated type so STARS/strips
have a non-blank readout. IFR runway/final spawns canonicalize the departure/destination airport via
`NavigationDatabase.TryResolveAirport` so a filed SID route resolves (`:416`, `:475`).

## Runtime firing of the four queues

All four drain in `SimulationEngine.TickPrePhysics` once per sim-second:

- **`ProcessDelayedSpawns`** (`SimulationEngine.Generators.cs`) — iterates `DelayedQueue` backward; a due runway start (`LinedUpAndWaitingPhase`) stays queued while its runway, either end of the pavement, is occupied (`RunwayOccupancy.Classify`, or an arrival on short final inside 2 NM), and one spawns per runway per tick (`RunwayStartGate.SelectBlocked`, debug log category `RunwayStartGate`, one line per deferred spawn); when `ElapsedSeconds >= SpawnAtSeconds`, removes the
  entry, stamps `SpawnedAtSeconds`, adds to world, dispatches presets, emits a `[Spawn] Delayed` terminal line and any
  auto-track messages.
- **`ProcessGenerators`** — skipped entirely while the run profile is a replay (`RunProfile.RunsGenerators` is
  `Kind != RunKind.Replay`): the recorded spawns are the traffic and are replayed verbatim, not regenerated. A test that
  restores a snapshot after `Replay` returns to `RunKind.Test` and ticks the generators live. Each non-exhausted generator past its `StartTimeOffset` (and not past `MaxTime`) feeds arrivals
  onto the runway's final via `SpawnGeneratedArrival` (builds an `OnFinal` arrival, adds it to the world). The model is
  **time-first** (`TrySpawnArrival`). **Config nullability mirrors the vNAS model:** `MaxTime` is `int?` — **null means no
  time-based exhaustion** (the stream runs for the whole session), which is what most published scenarios want since they omit
  the field; only a non-null `MaxTime` exhausts the generator. `IntervalDistance` defaults to `0` when omitted (no author
  distance floor), so spacing falls back to the radar/wake minimum rather than a fabricated 5 nm. (`InitialDistance` is always
  present in the live corpus, so YAAT keeps its sane 10 nm fallback rather than vNAS's literal `0`, which would spawn on the
  threshold.) The model is:
  - **Cadence**: `IntervalTime` (pacing-scaled, optional ±25% jitter via `EffectiveSpawnIntervalSeconds`) drives *when* the next
    arrival is due — the only spawn trigger is `ElapsedSeconds >= NextSpawnSeconds`. At load the **first** generator gets
    `NextSpawnSeconds = StartTimeOffset` (fires as soon as it activates). Each **subsequent** generator with `RandomizeInterval`
    on gets `NextSpawnSeconds = StartTimeOffset + rng*IntervalTime` — a random initial phase within its first interval, so
    multiple generators that share a `StartTimeOffset` don't all spawn on the same first tick. Non-randomized generators keep the
    authored `StartTimeOffset` (deterministic). The "first" slot is the first generator successfully added, so one skipped for a
    missing runway doesn't claim it.
  - **Placement** (`#2`, back of the stream, bounded): when due, the arrival is placed at
    `D = max(InitialDistance, rearmost + gap)`, where `gap = SpacingGapNm` is the larger (binding) of the configured
    `IntervalDistance` and the 7110.65 Table 5-5-2 wake-turbulence minimum for the leader/follower pair (the two constraints
    *bind*, they do not add). `rearmost` is the rearmost arrival to the runway (`RearmostInbound` over `CorridorAircraft`).
    The corridor is airborne aircraft within 2 NM of the extended centreline, out to `MaxDistance` + 3 NM. **Position alone
    does not make an arrival.** An aircraft there counts only when it is on final for the runway (`ApproachCommandHandler.IsOnFinal`:
    a final/landing/low-approach phase, or tracking within 45° of the landing course toward the landing threshold) or is inbound to land
    on this runway whatever its track (`IsInboundToLand` plus its assigned or active-approach runway — a wide intercept or a
    base leg inside the band). A departure turned out along the extended centreline, or climbing out with its departure
    runway assigned, is not an arrival: without this rule, an outbound VFR departure turned `FH 110` down OAK 30's final
    pushes the S2-OAK-P stream to 28–48 NM. `D` is capped at `MaxDistance`: if no room exists within the cap
    the spawn **waits** (defers via `SpawnRetryBackoffSeconds`) rather than exceeding it. An empty corridor has no
    `rearmost`, so the arrival spawns exactly at `InitialDistance` — the cold start needs no special case.
  - **Spawn clear of non-arrival traffic** (`IsArrivalSpawnClearOfTraffic`): the spawn point and altitude at `D`
    (`AircraftInitializer.FinalApproachPoint`, the same glide-path math `InitializeOnFinal` uses) must be outside
    standard separation — `VfrSpawnSiting.IsClearOfTraffic`, 3 NM / 1,000 ft, the check the VFR and overflight generators
    use — of every airborne aircraft except the **corridor arrivals placement already spaced behind** (the same
    `CorridorAircraft` set, computed once per spawn); otherwise the spawn waits `SpawnRetryBackoffSeconds` and retries (a
    debug line names the blocker). Those corridor arrivals sit at least the binding gap (≥ 3 NM) ahead along the course, so
    checking them could only hold the spawn through floating-point error. Everything else is checked, including a hold near
    the FAF, an arrival joining from outside the 2 NM band, and another runway's stream (parallel finals ~2–3 NM apart may get
    a small stagger — acceptable per aviation review). 3 NM / 1,000 ft is the strictest IFR standard (§5-5-4.a,
    §4-5-1.a), so a student never inherits a spawn-made bust in any airspace class. The check is a snapshot, with no
    look-ahead for a converging aircraft. The category for the altitude comes from `AircraftGenerator.CategoryFor(engine)`,
    because the type is not drawn until the spawn.
  Consequences: a long `IntervalTime` drains the corridor between spawns, so arrivals keep entering near `InitialDistance`,
  time-spaced; a short `IntervalTime` packs the stream back toward `MaxDistance` at `gap` spacing, then throttles on "no room".
  Each spawn appends a `GeneratorSpawnRecord` to `GeneratorSpawnLog` (diagnostic). The solo-training arrival-rate percent (via
  `ScenarioPacing`) widens the interval and can clamp the generator off entirely.
  - **AutoTrack at spawn is a Sim body.** `SimulationEngine.ApplyAutoTrackConditions(loaded)` — owner from the generator's or the
    aircraft's `AutoTrackConfiguration` / `autoTrackConditions` (else the `autoTrackAirportIds` position for an airborne departure),
    scratchpad rules, the ERAM altitudes, and a delayed handoff to the student queued on `DelayedHandoffQueue` — runs from the
    server's `PopulateRoom` (the one load that holds a resolved ARTCC config and student / ATC positions; the engine's own
    `LoadScenario` carries neither, and a replay restores its positions from snapshot 0) and, inside `TickPrePhysics`, on a generator spawn
    carrying an autotrack configuration **before** the spawn is recorded and handed to the host, so the recorded snapshot and
    the first datablock both carry the owner. Its `[AutoTrack] …` lines ride `LoadedAircraft.AutoTrackMessages`.
  - **A cold call can be owned and filed.** When a no-plan aircraft has a resolved owner and a handoff to the student, `FileHandoffPlan` runs before the handoff is queued: it files a VFR plan (type from the aircraft, suffix `A`, departure the handing-off facility's airport, else blank) and a discrete VFR-bank code the aircraft squawks at once. It cannot use `AmendFlightPlan`, which finds the aircraft in the world and a delayed spawn is not there yet. Generators reach the same path. A cold call with no handoff is unchanged: no plan, 1200.
  - **AutoTrack altitudes (`interimAltitude` / `clearedAltitude`).** `AutoTrackConditions` carries both (vNAS-faithful;
    `interimAltitude` was previously dropped on deserialize). They are inherited **datablock-display** state and never touch the
    aircraft's flight target. `ApplyAutoTrackConditions` resolves each STARS hundreds-of-feet string (stripping a leading
    qualifier like `"P040"`) and wires them to the **ERAM datablock only**: `interim → Eram.InterimAltitude`,
    `cleared → Eram.ControllerEnteredAltitude`. The STARS datablock is deliberately **not** populated from these fields (the old
    `cleared → Stars.TemporaryAltitude` mapping was removed) pending confirmation of whether/how non-ERAM (STARS) scenarios use
    them.
- **`ApplyArrivalSpacing`** (runs each tick immediately after `ProcessGenerators`) — in-trail speed management for the generator
  stream, the simulated approach controller (TRACON) that feeds correctly-spaced traffic to the tower (LC) student. Placement
  (above) only sets spacing at the *instant* of spawn; without this, a follower spawned farther out flies the faster
  distance-based `OnFinal` speed (the `FinalApproachSpeedSchedule` above) and overruns the closer-in, decelerating leader
  (the QXE831/SWA8154 compression: 5 NM → 1.3 NM, busting the 3 NM floor). For each generator runway it sorts the same-runway
  final corridor (`CorridorAircraft`, closest-first — arrivals only, see Placement) and, for each **generator-arrival follower in
  `FinalApproachPhase`**, stamps a `ControlTargets.SpeedCeiling` from `ArrivalSpacingManager.InTrailCeilingKts`, where
  `target = SpacingGapNm` (the same binding `max(IntervalDistance, 3 NM, wake)` used at spawn):
  - **Proportional term** (`SpacingCeilingKts`): `leaderIAS + clamp((gap − target)·25, ±20)`. The follower equalizes to the
    leader's speed at the target gap and slows (down to its own Vref) when closer.
  - **Time-based allowance** (only while `gap > target`, and only behind a leader that is on final —
    `ApproachCommandHandler.IsOnFinal(leader, runway, layout)`; a leader in the stream only through its landing intent, on a base
    leg or a downwind moving away, gets the proportional term alone, because its time to the threshold is not
    `distance / speed`). The leader's ground speed enters as its along-course component, `GS × max(0, cos θ)` for a
    track θ off the final course, because `IsOnFinal` accepts a track up to 45° off and the bound needs the closure along
    the course. 7110.65 §5-5-4.i measures the wake minima when the leader is over the landing threshold, so a follower far
    back may close faster. The leader's slowest remaining ground speed is
    `vMin = min(leaderGS, leaderVref × min(1, leaderGS/leaderIAS))`, so the follower may fly
    `vMin × (followerDist − target) / max(leaderDist, 0.1)` in ground speed, converted to IAS with its own IAS/GS ratio. With
    Vref as the lower bound, gap ≥ target holds throughout the leader's remaining run.
  - The result is the larger of the two terms, clamped to `[followerVref, followerScheduledSpeed]`. Without the allowance, the
    +20 kt cap would pin a follower 26 NM behind a leader on 2 NM final to 164 kt (S2-OAK-P).

  **One threshold datum per runway.** Every distance and every "on final" verdict in this pass and in
  `ApplySameRunwayArrivalProtection` is measured from the runway's **landing** threshold
  (`LandingThreshold.Resolve(runway, layout)`), and `layout` is the *runway's own field's* —
  `SimulationEngine.ResolveAirportLayout(runway.AirportId)`: `World.GroundLayout` for the primary airport, the ground data's
  layout for any other field, null when there is no map (which falls back to the pavement threshold). It is never read off
  the aircraft: an airborne arrival's `Ground.Layout` is null for a scripted arrival with no destination and for every
  live-traffic shadow, so two aircraft in one stream would be measured against thresholds hundreds of feet apart on a
  displaced runway — enough to put one inside the §5-7-1.b.4 window and the other outside it. `CorridorAircraft` resolves the
  layout once and hands it to `IsArrivalToRunway`, so the along-track distance and the on-final test read the same threshold;
  a generator runway at a secondary airport gets its displacement applied like the primary's. Why the landing threshold:
  [landing-and-runway-exit.md](landing-and-runway-exit.md#displaced-thresholds-which-datum).

  The ceiling is enforced continuously and downstream of the phase by `FlightPhysics.UpdateSpeed`
  (`goal = min(TargetSpeed, SpeedCeiling)`), so it only ever *lowers* the speed and collapses to exactly Vref inside 5 NM (never
  blocking the landing decel).

  **Speed restore.** A ceiling only lowers the speed; it never raises it. `FinalApproachPhase` writes no speed target between the
  spawn and its own deceleration stages, and physics nulls a reached target, so an arrival slowed by the ceiling kept the slowed
  speed after the ceiling rose or came off (FDX7106 flew ~25 NM at 164 kt once its leader landed). `RestoreManagedSpeed` gives a
  still-owned generator arrival its speed back: the stream lead its scheduled speed (`ManageStreamLead`), a follower its current
  ceiling. It is "terminate speed adjustments when no longer needed" / "resume normal speed" (§5-7-1, §5-7-4.a, AIM 4-4-12.f.1),
  and it applies only when all of these hold:
  - no handoff to the student is in progress, counted from *initiation* (§5-4-5.b; the lead's standing ceiling is then held
    for the student to inherit, §5-4-6.c);
  - the same-runway protection pass does not own the ceiling (`SameRunwayProtectionCeilingKts`);
  - nothing else set `TargetSpeed` — the restore skips while a target stands, and that includes its own earlier restore held
    short by the 14 CFR 91.117 cap: a target above the cap stays standing at the cap (`FlightPhysics.ArriveAtGoal`) and the
    aircraft takes it up when the cap lifts, so no second write is needed or made;
  - the aircraft is more than `SpeedRestoreDeadbandKts` (10 kt, AIM 4-4-12.c) slow;
  - it is outside `SpeedRestoreGateNm` (on `ArrivalSpacingManager`, with `SpeedRestoreDeadbandKts` — `RNS` to an aircraft in
    `FinalApproachPhase` applies the same two tests before it hands the profile speed back): the phase's first deceleration-stage trigger cap (approach-flap reach gate + 3 NM, or
    `MaxConfigTriggerNm` for a category with no flap stage) plus 5 NM, so it is never sped up only to be slowed moments later.

  The phase's approach-flap and configuration stages no longer latch just because the aircraft is already below the stage
  speed, so a restored aircraft still flies them. It is scoped to the simulated TRACON: `FinalApproachPhase` itself never
  re-accelerates an aircraft.

  **Only while a simulated approach controller exists.** With the student on APP or CTR
  (`SimScenarioState.HasSimulatedApproachController` false) the student *is* the approach controller, so the pass stamps no
  ceiling and restores nothing. `ReleaseAllManagedSpacingCeilings` hands back every ceiling it still manages on every tick the
  gate is closed (idempotent), without latching `AutoSpacingReleased`, so management resumes if the student moves back below approach —
  the same gate and release pattern `ApplySameRunwayArrivalProtection` uses. **Override:**
  a one-way latch (`AircraftApproachState.AutoSpacingReleased`) hands speed authority back for good once a manual speed command is
  issued or speed restrictions are deleted (the ceiling is cleared), or the student owns the track — where the ceiling is left
  **standing**, the same hand-over `ApplySameRunwayArrivalProtection` does below (§5-4-5.h.3 / §5-4-6.c: the receiving controller
  inherits the restriction), so the arrival does not accelerate on accept and the speed lapses on the student's own command or the
  5 NM / FAF auto-cancel. Uses no RNG, so replay/rewind
  stay deterministic; it runs during replay too — old recordings have `IsGeneratorArrival` false (the marker is set at
  `SpawnGeneratedArrival`, snapshot-serialized) and are therefore unaffected. Aviation-reviewed against 7110.65 §5-5-4 (radar
  floor), §5-7-1.a.3(a)1 ("reduce the trailing aircraft first"), and §5-9-5.a (approach control owns final separation until handoff).
- **`ApplySameRunwayArrivalProtection`** (runs each tick immediately after `ApplyArrivalSpacing`) — the same simulated-TRACON idea
  for the arrivals `ApplyArrivalSpacing` cannot see. That pass is scoped to `IsGeneratorArrival` inside a generator corridor, so a
  **scenario-scripted** arrival got no in-trail management at all and could be delivered inside the leading arrival's runway
  occupancy time, which no amount of student skill can fix (found via the S1-SFO-2 Ground Control bundle: arrivals delivered ~55–70 s
  in trail against a measured 59–77 s occupancy, producing automatic go-arounds a Ground student could not influence). This pass is
  **conflict-triggered**: it engages only when the arrival ahead on the same runway is projected not to be clear in time, so traffic
  with no conflict keeps its exact trajectory. Required interval = `max(per-category constant, 3 NM terminal radar floor, wake)`
  converted at the follower's Vref, refined from the leader's live rollout once it has touched down;
  `SameRunwayArrivalProtection` owns that arithmetic and shares it with `OccupiedRunwayGoAround` so the two cannot disagree about
  when an aircraft is clear. Like the generator pass it stamps only `SpeedCeiling` — never `TargetSpeed`, never
  `HasExplicitSpeedCommand` — but unlike it, a scripted arrival **does** carry published crossing-speed ceilings, so the release
  restores the displaced value instead of nulling the field (nulling it would silently delete a restriction the aircraft is required
  to comply with, §5-7-1.d NOTE / §5-7-4.d). **Release line** (`AnnounceProtectionReleased`), three cases in this order: a fix
  still ahead on `Targets.NavigationRoute` carries a speed restriction → "resume published speed" (§5-7-4.c, scoped to
  *subsequent* published restrictions; sequenced fixes are pruned from the route, so only one still ahead counts); else the
  release put a displaced ceiling back — a `DEPART`-at-fix crossing speed, or a STAR speed already crossed with none ahead → the
  figure is restated, `NCT → UAL123: maintain 210 knots (in-trail spacing, 28R)` (`ReleaseRestatementLine`; §5-7-2.a.1, because the
  speed still stands and §5-7-4.a's NOTE bars "resume normal speed" over it); else "resume normal speed" (§5-7-4.a). **Override:** the student owning the track, or a *human*-issued speed command —
  `ControlTargets.SpeedCommandIsControllerIssued`, distinguished from a scenario preset via `DispatchContext.IsScenarioScripted`,
  because a preset `AT <fix> SPD <n>` is scenario scripting rather than a controller taking authority. Floors at the §5-7-3.c
  figures (turbojet 210/170, recip+turboprop 200/150, helicopter 60), **not** at Vref, while the simulated *approach* controller
  owns the aircraft — Vref asserts a configuration the aircraft does not have that far out. Two extensions (from
  the S1-SFO-2 bundle: WJA1508 delivered 67 s behind an E75L that needed 80 s):
  - **The radar floor stays at 3 NM.** `SameRunwayArrivalProtection.TerminalRadarFloorNm` is 3.0, not the 7110.65 §5-5-4.k 2.5 NM reduced in-trail separation on final: that relief needs a documented average runway occupancy of 50 s or less and CTRDs or turnoffs visible from the tower, none of which YAAT models.
  - **Pre-clearance engagement.** Stream membership resolves the runway from `Phases.AssignedRunway`, else from
    `Approach.Expected` / `Procedure.DestinationRunway` via `ApproachCommandHandler.ResolveApproach` (`ResolveArrivalRunway`,
    memoized per airport+hint). An airborne aircraft with no phase of its own, established on that runway's final course
    (`IsOnFinal`) and inside `PreClearanceRangeNm` (20 NM, the §5-7-3.c.1(b) boundary) is spaced before its `CAPP` fires — the
    scripted `CFIX …; CAPP …` composition left it unmanaged at 210 kt for the 45 s the clearance waited in the queue.
    Membership there is a ±45° track test, which a drift can fail for a tick, so a drop-out is debounced
    (`HoldsAcrossPreClearanceDropout`): while the follower is still pre-clearance (`AssignedRunway` and `CurrentPhase` null),
    really outside the track window, between 5 and 20 NM, with the issuing gate open (`IssuingGateOpen`) and nobody else owning
    its speed, the reduction is held silently and `AircraftApproachState.SameRunwayProtectionDropoutSeconds` (snapshot schema 28)
    advances 1 s per pass, up to `ReleaseHysteresisSeconds` (10 s). Re-stamp, release and handover zero it. A hold that expires
    releases **out loud** even though the aircraft is no longer on final (§5-7-4's lead: the sim's own assignment is still
    hanging on it); a conflict that simply clears, or the gate closing, releases on that tick as before (§5-7-1's lead,
    "avoid adjustments requiring alternate decreases and increases", is the only licence for the hold).
  - **The simulated local controller's "reduce to final approach speed".** Inside `TowerSpeedAuthorityNm` (10 NM — the arrival is
    assumed on the tower frequency) and only when the student is on a ground position (`SimScenarioState.IsStudentGroundPosition`:
    `StudentPositionType == "GND"`, which the classifier assigns to GND, GC and DEL), a predicted conflict is answered with Vapp (Vref + `ApproachWindAdditive.Total`) instead of the §5-7-3.c
    floor, under §5-7-3.f ("lower speeds may be assigned when operationally advantageous"). The instruction is a one-way latch
    (`AircraftApproachState.SameRunwayProtectionFasInstructed`, snapshot schema 27): it is re-stamped every tick without being
    re-announced (the AXMUL-style `RNS` and `FlightPhysics.AutoCancelSpeedAtFinal` both null the ceiling), it is **held** through
    the §5-7-1.b.4 window (that paragraph forbids issuing an adjustment inside 5 NM / the FAF, not keeping one) and after the
    conflict clears, and it ends only when the aircraft leaves the arrival stream (landed, went around) or another speed
    authority takes it. The terminal line — `SFO_TWR → WJA1508: reduce to final approach speed (in-trail spacing, 28R)` — is
    attributed to the scenario's tower position for that airport (`Scenario.AtcPositions` classified `TWR`), else the AI
    local-control contact, else `TWR` (`ResolveTowerLabel`); it names no figure, so the 5-kt rounding applies to the approach
    line only.
  - **Who may adjust where.** The simulated *approach* controller issues a new adjustment only
    outside `TowerSpeedAuthorityNm` and only while nobody else owns the speed — `HasOtherSpeedAuthority`: a controller-issued
    speed, deleted restrictions, or the student owning the track. The student taking the track (a tower student's accepted
    handoff) does not release the speed: `HandOverSameRunwayProtection` clears the pass's ownership fields and leaves
    `SpeedCeiling` standing — the receiving controller inherits the restriction (§5-4-5.h.3, §5-4-6.c) — so it lapses the way any
    assigned speed does, on the student's own speed command or `FlightPhysics.AutoCancelSpeedAtFinal` at the 5 NM / FAF window
    (§5-7-1.b.4, AIM 4-4-12.g). Inside 10 NM with no tower-level authority (any student position other than ground, including a tower student who has not yet
    accepted the handoff, an approach student, or no student position at all), the pass issues nothing new but **holds** an
    approach reduction already in force (`HoldApproachReductionInsideTowerBoundary`: the same stamped ceiling re-applied each
    tick, no conflict re-evaluation, no new terminal line) until the student takes the aircraft (hand-over, above) or the
    5 NM / FAF window releases it — §5-7-1 warns against the alternating decreases and increases that withdrawing it at the
    boundary would produce. A ceiling somebody cancelled (`RNS` nulls it) is not re-imposed: the hold returns false when nothing
    is standing. The front-of-stream aircraft keeps a held reduction inside 10 NM for the same reason, where outside it is
    released.
  - **Restated with the approach clearance.** A reduction in force when the approach clearance is issued is said again by
    the clearing controller: `CAPP` and `PTAC` both call `ApproachCommandHandler.RestateStandingInTrailReduction`, which adds
    `NCT → UAL123: maintain 180 knots (in-trail spacing, restated with the approach clearance)`
    (`SameRunwayArrivalProtection.RestatementLine`) — plain, with no "until (fix)". The clearance cancels assigned speeds
    (§5-7-1.d), but this pass re-stamps its ceiling every tick and the aircraft keeps flying it, so §5-7-1.c requires the
    restatement and AIM 4-4-12.g would otherwise have the pilot flying their own speeds. Nothing is written to the aircraft.
    Silent when no reduction stands (`SameRunwayProtectionCeilingKts` null) and when the latched instruction is the simulated
    tower's "reduce to final approach speed", which carries no figure.
  - **Threshold datum.** The pass follows the one-datum rule under `ApplyArrivalSpacing`: stream membership
    (`IsRunwayArrival`), eligibility (`IsProtectionEligible`), the ETAs, the drop-out debounce and the release all use the
    layout `ResolveAirportLayout(runway.AirportId)` returns. The release path carries runway, layout and distance together as
    one `ArrivalThresholdDatum`, so "is it on final" and "how far out is it" cannot be decided against different thresholds;
    its distance is `NaN` when no runway resolved, which fails every comparison made of it. A displaced runway at a
    secondary field is measured from its landing threshold, as the primary's is.
  - **Setting and student position.** `SimScenarioState.AutoArrivalSpacingOnOccupiedRunway` gates the whole pass, and so does
    `HasSimulatedApproachController` (`StudentPositionType is not ("APP" or "CTR")` — a student on approach or center *is* the
    approach controller; null, an RPO-only room, counts as having one); with either false the release loop still runs so anything
    owned is handed back that tick. Sim default `false` (pre-setting recordings replay without the pass — the replay E2E tests
    that assert on it set the flag after `Replay`/`RestoreFromSnapshot`), plumbed like `AutoGoArounds` (session
    settings, hub method, `RecordedSettingChange`). The client preference is per student position like auto-cleared-to-land —
    `UserPreferences.GetAutoArrivalSpacingOnOccupiedRunway(positionType)`: GND defaults on, TWR defaults **off** (a local-control
    scenario's tight arrival spacing is often deliberate), APP/CTR push false, and a missing or unknown position type reads the
    TWR value — and the Session settings panel greys the toggle (`MainViewModel.SessionAutoArrivalSpacingApplies`) for an APP or CTR
    student. v0.13.1 shipped TWR on and saved it to every preferences file, so `UserPreferences.MigratePreferences` resets it
    to off once for a file with no `preferencesVersion` (v0 → v1); later user choices are kept.
  Speed is still its only actuator; a real TRACON would vector first (§5-7-1.a.1). Aviation-reviewed against
  §3-10-3, §3-10-6, §5-5-4, §5-7-1, §5-7-3; the 10 NM tower hand-off and the FAS instruction are a working
  controller's practice.
- **`ProcessTriggers`** — fires `ScheduledTrigger`s whose `FireAtSeconds` elapsed via `ExecuteGlobalCommand`, which
  handles the global squawk commands (`SQALL`/`SNALL`/`SSALL`) and an `ARWY` whose offset is after 0 (a time-0 one only seeds the load; a restart starts without what a timed one set, so it fires again); any other verb is logged as a warning and does nothing.
- **`ProcessTimedPresets`** — fires `ScheduledPreset`s whose `FireAtSeconds` elapsed: parses the command with
  `CommandParser.ParseCompound`, then dispatches through the **live** `CommandDispatcher.DispatchCompound` against a world
  snapshot (see next section).

The server's `HandleSpawnNow` / `HandleSpawnDelay` (`ScenarioLifecycleService.cs:486` / `:525`) let an instructor pull a delayed
aircraft into the world early or re-time it; `HandleSpawnAircraftAsync` (`:677`) is the `ADD`-command entry point: it calls the one Sim body,
`SimulationEngine.AddAircraft` (parse → generate → scratchpad rules → `World.AddAircraft`; the router's `ADD` arm runs the same body
on replay), then adds the room's spawn hooks and broadcasts and hands the spawned aircraft's snapshot to the recorded command.

## Preset pre-execution through the LIVE dispatcher

Presets are not a separate execution path — they run through the same `CommandDispatcher.DispatchCompound` that controller
commands use ([command-pipeline.md](command-pipeline.md)). `DispatchPresetCommands(loaded)` (`SimulationEngine.Presets.cs`) runs at
spawn:

1. Invokes the optional `PresetOverride` hook (tests use it to rewrite presets).
2. Backfills a missing destination for filed plans (above).
3. Splits presets by `TimeOffset`: `> 0` presets go to `PresetQueue` (fired later by `ProcessTimedPresets`); `0` presets run
   immediately.
4. Dispatches each immediate preset via `DispatchSinglePreset` (a preset led by `AS {tcp}` runs acting as that position, see `PresetActingAs`) (`:2063`), building a full `DispatchContext` — including the live
   `TerminalEmitter` (`_terminalEntries.Add`), RNG, weather, aircraft lookup, and the scenario's `ValidateDctFixes` /
   `AutoCrossRunwayMode` / `SoloTrainingMode` / `RpoShowPilotSpeech` flags.

### The CFIX composition case

`CFIX` is **additive** — `DispatchCrossFix` stamps the restriction on the named route fix in place, preserving the rest of the
route and any restriction already on another fix. If the named fix is not yet on the route, it is *appended* (not used to wipe the
route), so a chain of `CFIX` builds a crossing profile in issue order even on a routeless aircraft. So multiple `CFIX` presets are
dispatched independently and all their crossing restrictions land at spawn simultaneously. Each immediate `CFIX` leaves an
already-applied block in the `CommandQueue`; the next `CFIX` supersedes it without emitting a spurious "queue cleared … (lost:
CFIX …)" warning, because `ClearConflictingBlocks` only reports *not-yet-applied* blocks as lost.

Composition is still needed for the **mixed** case: when a `CFIX` is followed by a non-`CFIX` command (e.g. `CFIX ...; CAPP`).
Dispatched separately, the later block (`CAPP`) would rebuild the route and lose the `CFIX` restrictions, so the presets are
**composed into one compound command** joined with `; ` and dispatched as a single `DispatchSinglePreset` call — the later block
then waits in the `CommandQueue` until the crossing fix is reached. The composition path therefore triggers only when the presets
are *not* all `CFIX` and the first one is a `CFIX`. This is the one place preset dispatch deviates from "one command at a time."

Because presets go through the live dispatcher, they obey the same dry-run-validate / dimension-clearing / phase-gate rules as
typed commands — a malformed preset is rejected and logged (`[Preset] Unparseable`), not silently dropped.

## Export: the loader run backwards (`ScenarioExporter`)

`ScenarioExporter.Export(aircraft, context, groundData, shadowFlightPlan)` (`src/Yaat.Sim/Scenarios/ScenarioExporter.cs`) turns a room's live aircraft back into `ScenarioAircraft` records, for the hub's `ExportRoomAsScenario` (`docs/training-hub-contract.md`).

Every choice is made so that `ScenarioLoader` reloads the aircraft where it was, and anything the loader cannot reproduce is exported as a `Coordinates` start and **flagged** (the `Reason*` constants) for the instructor instead of being guessed.

- **Parking** when stopped (< 1 kt) on a stand node: within `AtNodeToleranceFt` for a simulated aircraft, 75 ft for a shadow (the feed reports the antenna, not the stop line). Parked at its own destination is flagged "arrived".
- **OnRunway** for a stationary aircraft in `LinedUpAndWaitingPhase`.
- **OnFinal** by approach phase for a simulated aircraft; for a shadow by geometry (≤ 15 NM, track within 15° of the runway course, cross-track ≤ min(1.0, 0.2 + d·tan 5°) NM, within ±1,000 ft of `GlideSlopeGeometry`'s glidepath, climbing no faster than 300 fpm). Under 0.5 NM from the threshold it is flagged instead, because `AircraftInitializer.InitializeOnFinal` only honours a positive distance and would respawn the aircraft 5 NM out.
- **Coordinates** otherwise. Headings are written magnetic (the loader converts back with the same `MagneticModelDateUtc`); speed is **indicated** airspeed, since the loader writes `Speed` into `IndicatedAirspeed` — a shadow's IAS and heading come from `LiveTrafficKinematics.WriteAirVector`, never its ground speed and track.

  An IFR aircraft on its route keeps it (a shadow's filed route cut to the fixes ahead) and gains presets for its assigned altitude (`CM`/`DM`), speed (`SPD`, with `+`/`-`) and `DVIA`/`CVIA`; a via mode suppresses the `CM`/`DM`, which would cancel it on reload. A VFR aircraft holding an at-or-above or at-or-below restriction exports it as `CM A{alt}` / `CM B{alt}` whatever its altitude; an IFR aircraft's coincident floor or ceiling (an IR clearance, a pilot level-off) keeps the plain `CM`/`DM`.

Weather is not exported.

## Server orchestration and the rewind-reload twin path

There are two server entry points that build a scenario, and they share one load core: the private `LoadSeeded` and `PopulateRoom`. `LoadSeeded` creates the engine over the pinned layouts and the room's `PushPlanStore`, seeds all three world RNG streams — `Rng`, `ReactionDelayRng`, `ReleaseJitterRng` — like the standalone `SimulationEngine.LoadScenario`, runs `ScenarioLoader.Load`, then plans the scenario's push-back stands the store lacks (`PlanPushBackStands`; no RNG draw).

`PopulateRoom` builds `SimScenarioState`, applies the room's session settings then the live load's pacing overrides, sets the ground layout, resolves track positions / coordination channels / strip bays / TDLS configs against the pinned ARTCC configs, spawns immediate aircraft (+ presets + auto-track), queues delayed aircraft, stamps deferred aircraft, queues triggers, initializes generators.

`PopulateRoom` returns what the room could not set up (an ATC or student position that did not resolve, a skipped arrival generator); the live load reports those, a reload drops them.

- **The live load** is split in two so no fetch runs under the room's tick gate ([server-rooms-and-hub.md](server-rooms-and-hub.md#scenario-load-prepare-commit-and-the-load-flag) has the gate, the load flag and the threading):
  - **`PrepareScenarioAsync(json, rngSeed, sessionStartUtc, reporter)`** touches no room.

    It reads the JSON into a `ScenarioResourceManifest` (an unreadable JSON fails here, before anything is fetched, and the room keeps its scenario), then fetches what the manifest names: the ARTCC configs through `ArtccConfigService.EnsureLoadedAsync` and the airport layouts through `AirportGroundDataService.PrefetchAsync`, all at once, with one parse gate per load so the GeoJSON parses run one airport at a time.

    With the layouts in, it pins them, warms the CIFP SID/STAR/approach tables of every manifest airport and runs `LoadSeeded`, while the configs may still be arriving; then it pins the configs (`RoomResourcePin`). `PrepareScenarioWithFreshSeedAsync` is the same with a random seed and the room clock's instant, the hub's and a live session's entry; the headless soak passes its own seed and the process day, so a run reproduces from scenario + seed + session start.
  - **`CommitPreparedScenario`**, under the gate: skips a room that was closed meanwhile, unloads the previous scenario, stores the pin on the room, runs `PopulateRoom`, then adds what a rewind must not do: the CRC open-positions/consolidation broadcasts, the load-time pacing record (`RecordSeededSessionSettings`), the weather re-apply and the DTO build. The loader's warnings, the scenario's own ARTCC's sidecar warnings and `PopulateRoom`'s problems all become the result's `Warnings` and terminal `Warning` lines.
  - `PrepareResourcesAsync` is the fetch half alone (manifest, configs, layouts, pin, and the scenario's sidecar looked up per call as `PreparedResources.Sidecar`), which a recording load and the v1 recording migration (`RecordingManager.MigrateToV2Async`, run by `tools/Yaat.RecordingUpgrader`) use for their own scenario's resources.

  The ARTCC-tab path does **not** load a catalog scenario by id — instead the client first calls the `GetScenarioJsonById` query, which routes to `ResolveGatedJsonAsync`: that pulls the **canonical** JSON from the server catalog (not the client payload), applies the rating gate against the canonical MinimumRating, and returns the JSON.

  The client then runs the normal difficulty/pacing setup and loads it back via `LoadScenario` — so catalog loads get the same difficulty prompt as local-file loads, and client JSON tampering still can't obtain gated content (the gate is enforced at fetch).
- **`ReloadOnRoomSettingsAsync`** / **`ReloadTapeForRewindAsync`** / **`ReloadForRewind`** — the rewind twins: `ReloadOnRoomSettingsAsync` (restart, checkpoint restore) starts on the room's session settings.

  `ReloadTapeForRewindAsync` (rewind, seek) and the sync `ReloadForRewind` (snapshot generation) take the tape and start on its t≤0 settings. Takes the saved scenario JSON, a `ReloadStart` (the **provided** `RngSeed` and `SessionStartUtc` — the session's, or the recording manifest's for an imported archive; a restart reads the room clock again — and the starting `InitialActiveRunways`) and a `ReloadKind` (`Restart`, `Rewind`, `RecordingLoad`, `CheckpointRestore`) that picks where the active runways come from, runs the same `LoadSeeded` + `PopulateRoom` core on the room's resource pin, so it never waits on vNAS, but skips broadcasting (caller sets `IsBroadcastSuppressed`) and the pacing-override recording.

  A room with no pin pins the live caches first (the async form fetches the manifest's resources into them before it does). `ReloadRecording` is the same reload, handed the tape, on a recording load's freshly prepared pin, which replaces the room's. After reload, the caller in `RecordingManager` either restores the nearest snapshot and replays the remaining seconds, or replays from scratch.

### Fetch outcomes and load warnings

A missing resource does not stop a scenario load: the prefetch records an outcome per item, and the load's progress step table turns the outcomes into warnings (the verbatim texts are in [training-hub-contract.md](training-hub-contract.md#scenario-load-progress)):

- **ARTCC configs** (`ArtccFetchOutcome`: `Loaded`, `LoadedFromStaleCopy` with the copy's last-changed time and a `StaleReason` of `Unreachable` or `RemovedFromVnas`, `NotFound`, `Unreachable`, `Unparseable`, plus the neighbouring centres left with no ERAM letter).

  Anything but `Loaded` with every letter read turns the `artcc` step amber and the load goes on; whatever a missing config would have resolved shows up again as `populate` problems (unresolved positions). A live session is the exception: the requested ARTCC's config is required, and its absence fails the load.
- **Airport layouts** (`LayoutFetchOutcome`: `Loaded`, `LoadedFromStaleCopy`, `NoMap`, `Unreachable`, `Unparseable`). A stale copy or an unreadable map is a warning at any airport.

  A missing map (`NoMap`, or `Unreachable` with nothing cached) is a warning only at an airport in `ScenarioResourceManifest.MapRequiredAirportIds` — the primary airport and each `Parking` or ground-spawn airport; an `OnRunway` or `OnFinal` start takes its runway from navdata, and TRACON and Center scenarios commonly name fields vNAS has no map for, so such an airport stays green and is listed in the step's detail (`no map: SQL, HAF`).

  The aircraft that needed a missing layout are deferred by the loader as always (`Parking (…)` deferral reasons), and those reasons appear as `aircraft` warnings.
- An airport first named at runtime (a typed `ADD` or `DEST`, a CRC-filed flight plan, an approach to a field no flight plan names) is not in the manifest: the room's pin is sealed, so it has no layout (runways only, logged once for the airport) and the sim never fetches one. A `Parking` aircraft the loader finds at an airport with no map gets the same warning as a missing map, and ADD there allows only a runway spawn (see [USER_GUIDE.md](../USER_GUIDE.md)).

The shared seed and model date are what make rewind deterministic: re-running `ScenarioLoader.Load` with the same seed
reconstructs the exact immediate-aircraft set, beacon codes, and generated-type choices, and the same magnetic-model day
reproduces every magnetic→true conversion, so the replayed action log lands on the same aircraft flying the same headings. See
[server-rooms-and-hub.md](server-rooms-and-hub.md) for the room lifecycle around these calls and
[snapshots-and-replay.md](snapshots-and-replay.md) for the replay machinery that runs on top of the reload.

### Session settings belong to the room, not the scenario object

Both entry points construct a **brand-new `SimScenarioState`**, so anything a controller changed mid-session dies with the old object unless it is carried.

`TrainingRoom.SessionSettings` (`yaat-server: …/Simulation/RoomSessionSettings.cs`) is the one that holds the room-wide settings: the auto-* toggles, `ValidateDctFixes`, solo mode and its pacing percentages, the auto-accept and command-run delays, the auto-delete override, the departure auto-delete distance, and the dynamic-METAR intent. Both construction sites end with `room.SessionSettings.ApplyTo(scenario)`.

The division of labour:

- **`SimScenarioState` is the runtime source of truth.** Every gate and every DTO reads the scenario, falling back to the room
  copy only when no scenario is loaded; a loaded scenario's own `ClientAutoDeleteOverride` is sent as it is, null included. Replay (`SimulationEngine.ApplySettingChange`) writes the scenario directly, so during a
  rewind reconstruction the scenario is ahead of the room copy — which is why the DTOs must not read the room.
- **`TrainingRoom.SessionSettings` is what outlives the reload.** `SimControlService`'s setters write it first and unconditionally (so a toggle flipped with no scenario loaded still seeds the next load), then the scenario. A tape's setting changes, applied in playback or reconstruction, refresh it through `RoomHost.ApplyRecordedAction`, and a rewind ends with `CaptureFrom(newScenario)`.
- **A tape's t≤0 settings replace the room's when the scenario is built.** A recording load, a rewind or seek from t=0, and the export and migration snapshot generation pass the tape to `PopulateRoom`, whose `StartOnTapeSettings` resets the scenario to the defaults, applies the tape's t≤0 `RecordedSettingChange`s and captures the room copy, before any preset dispatches. A restart and a checkpoint restore pass no tape and start on the room's settings.
- **Adding a setting means adding it to `RoomSessionSettings` in both `ApplyTo` and `CaptureFrom`.**
  `RoomSessionSettingsTests` walks the type reflectively and fails if you list it in only one.
- **A seeded setting is recorded at t=0, or every reconstruction runs the default.** `SimControlService`'s setters record a `RecordedSettingChange` only for a toggle made *during* the scenario; a setting already on when the scenario loaded reaches it through `ApplyTo` and left no trace.

  The live load's commit (`ScenarioLifecycleService.CommitPreparedScenario`) therefore calls `RecordSeededSessionSettings`, which writes a t=0 record for every `ApplyTo` field that differs from a fresh `SimScenarioState` (same setting names and value formats as the setters, so `ApplySettingChange` applies them unchanged; `MetarReissuanceEnabled` is excluded because it travels on the weather record and the manifest).

  A setting whose default is on (`RunScenarioStripMoves`) gets its t=0 record only when it is off, and each toggle during the scenario records `RecordedSettingChange("RunScenarioStripMoves")`; `SimulationEngine.ApplySettingChange` applies it on replay.

  `PilotsSayWhenToDescend` is off for a room and for a scenario. The client that loaded the scenario then sends its default for the student's position, as it does for auto-cleared-to-land, and that change is recorded at the second it arrives.

  Only the live load and a restart record (a restart writes the room's non-default settings to its fresh log) — a rewind or recording load replays the log it already holds, so `PopulateRoom` must not.

  Why it matters: `RoomEngine.CreateTempReplayEngine` builds a brand-new `TrainingRoom` for the export's snapshot regeneration, so without it an exported bundle's snapshots are generated under default settings — the S2-OAK-4 bundle spoke "going around, traffic on the runway" at t=1100 in its terminal log while its own snapshots had the occupied-runway go-around off (then `AutoGoAroundOnOccupiedRunway: false`, now the `RunwayOccupied` flag of `AutoGoArounds`) and went around at t≈1108 from the no-clearance gate. The setting is recorded as a `RecordedSettingChange` named `AutoGoArounds` (the `Enum.ToString` form of the flags); a legacy `AutoGoAroundOnOccupiedRunway` True/False still replays, setting or clearing only `RunwayOccupied`.

  Pinned by `SeededSessionSettingsRecordingTests`. A bundle exported without the t=0 record cannot be repaired; a hand-injected t=0 record in `actions.json.br` plus a snapshot regeneration is the only route.
- **`ApplyTo` must run before `DispatchPresetCommands`, not just somewhere in the reload.** A preset `TAXI` resolves its
  route — and runs `TaxiRouteAutoCross.Apply` against `AutoCrossRunwayMode` — inside `PopulateRoom` itself, so seeding
  afterwards leaves every restarted departure holding short of crossings the controller had already cleared (#314).
  `Restart_PreservesSessionSettings` does not catch this (it loads an airborne scenario and only reads the flag back); the
  ordering guard is `Restart_WithAutoCrossOn_PreClearsPresetTaxiCrossings` plus its
  `Restart_WithAutoCrossOff_LeavesPresetTaxiCrossingUncleared` control arm over `oak-parking-taxi-crossing.json`. That
  fixture must spawn immediately — a delayed spawn dispatches its presets from the tick loop, long after the seed either way.

Weather is the one piece that does **not** ride on `SimScenarioState`: every reload builds a fresh `SimulationWorld`, so both a scenario load's commit (the `weather` step, `ReapplyRoomWeather`) and `RestartScenarioAsync` re-load `TrainingRoom.WeatherSourceJson` through `RoomEngine.LoadWeather` once the new engine is in place.

A failed re-apply is a load warning, not a failure. Rewind needs no equivalent — its snapshot restore and replayed `RecordedWeatherChange` actions put the weather back on their own.

Before this carry-over existed, a **Scenario → Restart** silently reset every one of those settings while the client's settings
flyout went on showing the controller's choices — arrivals then went around at 200 ft AGL because auto cleared-to-land had
reverted to `false` (issue #313).

`ExecuteUnloadScenario` is the teardown: it drops the room's resource pin, disposes any held recording archive, clears **all four queues** plus the handoff queue, then runs the room half (`ClearRoomScenarioState`, shared with a recording load that failed after clearing the room): clears the world, broadcasts deletes, sends the ASDE-X hold bars the displays show lit as Suppressed, resets the engine's evaluators and wipes the room-level CRC state.

## Snapshot / replay survival of the queues

The four queues are part of the scenario snapshot so a rewind checkpoint can restore mid-load-out state.
`SimScenarioState.ToSnapshot()` (`SimScenarioState.cs:120`) serializes:

- `DelayedQueue` → `DelayedSpawnDto` with the queued aircraft as a full `AircraftSnapshotDto` (phases included, restored through `AircraftState.FromSnapshot`) plus `SpawnDelaySeconds` and the deferral, preset-command and auto-track metadata (schema 54; an older snapshot holds the `LoadedAircraft` JSON instead, without phases).
- `TriggerQueue`, `PresetQueue` → command + fire-time DTOs.
- `Generators` → `GeneratorStateDto` with the config JSON-serialized plus the runtime cursor (`NextSpawnSeconds` — the time-first
  cadence cursor — and `WasActive`, the previous tick's `GeneratorActivation.IsActive` result, kept only so an off→on edge can pull
  the cadence forward; there is no exhaustion latch) and the runway snapshot.

`SimulationEngine.RestoreFromSnapshot` clears and rebuilds all four queues from the DTOs. The one
runtime-only field that does not survive JSON is `AircraftState.Ground.Layout` (it's `[JsonIgnore]`d in `AircraftGroundOps.cs:20`)
— on restore, the delayed aircraft's layout is **reattached by airport id** from the persisted `LayoutAirportId`
(in `RestoreFromSnapshot`), and each live aircraft is re-bound to its own airport's layout the same way (primary layout as
the fallback). If you add a runtime-only reference to a queued type, you must reattach it the same way or it comes
back null after a rewind. See [snapshots-and-replay.md](snapshots-and-replay.md) for the full DTO tree and the `[JsonIgnore]`
reattachment pattern.

## Footguns and gotchas

- **`AircraftType` is the physical type; `FlightPlan.AircraftType` is opt-in filed paperwork.** Performance always reads the
  top-level type. Treating the filed FP type as the physical type breaks performance for any scenario that files a different
  type (or none).
- **The `Coordinates`/`FixOrFrd` speed default is mode-dependent, and the ground check runs first.** Both altitude and speed
  omitted → speed 0 (ground spawn). Altitude authored at/near field elevation with speed omitted → also a ground spawn (speed
  forced to 0), *not* a cruise default — the ground gate is evaluated against the `-1` sentinel before `DefaultSpeed` resolves it.
  Only a genuinely airborne spawn (above field elevation, or an explicit positive speed) resolves to a category cruise default.
  Don't reorder the default resolution ahead of the ground check, or field-elevation departures spawn airborne and fly off.
- **Generator `MaxTime` is `int?`; null means run forever, not "stop at 3600".** Most published scenarios omit `maxTime`, so the
  generator must keep feeding traffic for the whole session — only a non-null value exhausts it. Likewise an omitted
  `intervalDistance` resolves to `0` (radar/wake floor only), not a 5 nm author floor. Don't reintroduce non-null numeric
  defaults on these fields: that silently truncates real scenarios' arrival streams or widens their spacing.
- **Approach inheritance is destination-gated.** `PrimaryApproach` only flows to aircraft destined for (or matching) the primary
  airport. An arrival to a different field will never pick it up; don't "fix" a missing approach by widening the inheritance.
- **The route-build call must pass `includeAllTransitionsOnMismatch: false`.** A new flying-route call site that takes the `true`
  default fabricates RV-SID turn-backs. (See [navigation-database.md](navigation-database.md#the-rv-sid-footgun).)
- **`ADD` trailing-override parse stops at index 4, not 3.** A runway token (`28R`) at the position slot is shaped like an ICAO
  type; the right-to-left scan must not consume it. If you change the override parsing, preserve the stop-at-4 slot-skip.
- **Engine wins over size in the generator fallback chain, and the airline filter is dropped there.** An empty exact bucket
  resolves to the nearest same-engine bucket first; do not reorder the chain to prefer size, and don't re-apply the airline
  filter on the fallback (it could pair the wrong airline with an off-bucket type).
- **`AssertEveryTypeResolves` throws at startup.** Adding a `TypeTable` type without an `AircraftProfileDatabase` entry / correct
  category, or an `Airlines` entry without `AirlineFleets` data, crashes the server on boot. Run the data DBs' refresh tools and
  keep the table in sync.
- **Presets run through the LIVE dispatcher** — they obey dry-run validation, dimension-aware clearing, and the phase gate. `CFIX`
  is additive (stamps the named route fix in place), so multiple `CFIX` presets dispatch independently; only a `CFIX` followed by a
  non-`CFIX` command (e.g. `CFIX ...; CAPP`) is composed into one compound so the later block waits for the crossing fix instead of
  rebuilding the route and clearing earlier restrictions.
- **`ProcessGenerators` is suppressed during replay** when recorded spawns exist — generated arrivals are replayed verbatim from
  the action log, not regenerated. Don't add unconditional generator work in the tick path; gate it the same way.
- **Rewind reuses the original `rngSeed`.** Determinism of the rewound session depends on it. Picking a fresh seed in
  `ReloadTapeForRewindAsync` would desync the action log from the reconstructed aircraft.
- **`GroundSpawnSnap` silently no-ops beyond 200 ft.** A coord ground spawn placed far from any taxiway keeps its authored pose
  (with a warning) — the aircraft will not be on a taxi edge, and a subsequent `TAXI` plans from off-graph.

## Checklist: adding a spawn-condition type or `ADD` variant

1. **New `StartingConditions.Type`:** add a `case` in `LoadAircraft` (`ScenarioLoader.cs:454`); build the pose + phase list via a new `AircraftInitializer` method (or reuse one); decide ground vs airborne and whether `GroundSpawnSnap` applies; on any un-resolvable position, return `BuildDeferredAircraft` rather than `null` so the aircraft still shows in lists.
2. **New `ADD` position variant:** add a `SpawnPositionType` enum value (`SpawnRequest.cs:23`) and the per-variant fields; add a
   `Parse*Variant` branch in `SpawnParser` (mind the `@`/`-`/runway disambiguation and the index-4 slot-skip); add the matching
   `Generate*` method in `AircraftGenerator` and a `case` in `GenerateCore`.
3. **Phase seeding:** wire the seeded phases per [phases.md](phases.md); confirm helicopter variants if the type can be a heli.
4. **Snapshot survival:** if the new spawn type adds a runtime-only reference to a queued aircraft, reattach it by id in
   `RestoreFromSnapshot` exactly like `Ground.Layout`.
5. **Tests:** add a real-data E2E (no synthetic stubs — `TestVnasData.EnsureInitialized`) that loads a scenario exercising the
   new type/variant and asserts the resulting `AircraftState`; for parse changes, add a `SpawnParser` unit test covering the
   ambiguous tokens. See [test-harness.md](test-harness.md).
6. **Docs:** update `COMMANDS.md` for any `ADD` grammar change and this doc for the new type/variant.

## File map

One entry per file; paths are relative to `src/Yaat.Sim/`.

```
# Scenarios/
ScenarioLoader.cs              # JSON → ScenarioLoadResult; resolves starting conditions, nav routes, beacon codes
InitialCallupClassifier.cs     # A spawn's presets + spawn kind → its InitialCallupPlan (who makes the solo first call, and when); the client's pre-load pacing hint reuses ClassifyPresets
ScenarioResourceManifest.cs    # Scenario JSON → the ARTCC, neighbour ARTCCs and airports a load will fetch (shares the loader's airport chains), and the airports that need a full ground map; for the server's prefetch and its load warnings
ScenarioExporter.cs            # The loader run backwards: a room's live aircraft (simulated + live-traffic shadows) → Scenario JSON, for the server's
                               # ExportRoomAsScenario. Each aircraft becomes Parking/OnRunway/OnFinal/Coordinates by the same rules the loader restarts
                               # them under; anything it cannot reproduce exports as Coordinates and is flagged (ScenarioExportFlag) instead of guessed.
                               # A bare CVIA whose top is a TDLS EXC MAINT altitude exports as `CVIA nnn`.
                               # See § Export.
ArrivalRouteResolver.cs        # Shared STAR-route builder: PopulateNavigationRoute + ApplyAltitudeProfile (descend-via
                               # overlay). Used by ScenarioLoader (onAltitudeProfile arrivals) + AircraftGenerator (ADD on-STAR)
ScenarioModels.cs              # Scenario JSON DTOs: Scenario, ScenarioAircraft, StartingConditions, PresetCommand,
                               # IGeneratorConfig + the three generator configs (IFR arrival / VFR arrival / overflight), GeneratorsPayload
                               # ScenarioGeneratorConfig (renamed to avoid collision with AircraftGenerator static class)
ScenarioIdentity.cs            # Shared scenario ID fallback hashing/normalization for server load and sim replay
GroundMapCheck.cs              # One airport's vNAS ground map for the scenario validator: NoMap / FetchFailed / ParseFailed / Ok + dropped features (GroundMapCheckResult, GroundMapOutcome); see docs/scenario-validation.md
ScenarioValidator.cs           # Offline scenario checks (preset parse, SID/STAR versions, transition fixes, physical-vs-filed aircraft type); driven by the yaat-server CLI + Discord workflow, see docs/scenario-validation.md
                               # ScenarioValidationResult, PresetParseFailure, ProcedureIssue, ProcedureIssueKind records
                               # Detects outdated procedure versions (VersionChanged) and missing procedures (NotFound)
AircraftInitializer.cs         # InitializeOnRunway/AtParking/OnFinal → PhaseInitResult; FinalApproachPoint = the on-final position + glide-path altitude InitializeOnFinal and the generator spawn-clear check share
DepartureSpawnClassifier.cs    # IsHeldSpawnCandidate(loaded) — classifies a departure for hold-for-release spawn-gating
HeldRunwaySpawnBuilder.cs      # PlaceHeld(state): rebuilds a held runway departure holding short at its runway's lineup bar (lined up, held, with no bar); FindDepartureBar
AircraftGenerator.cs           # SpawnRequest → AircraftState (runtime spawn generator); CategoryFor(EngineKind) = the category every pool type for an engine kind must categorize as; ResolveAirline picks an IFR spawn's airline (explicit *airline, else the typed type's operators through PickAirlineForType, else the weight/engine bucket picks)
GeneratorActivation.cs         # IsActive(config, elapsed) = Enabled ?? time window; the single per-tick activation gate
HemisphericAltitude.cs         # 14 CFR 91.159(a) VFR cruising altitudes: snap a level overflight to odd/even+500 by course
VfrSpawnSiting.cs              # VFR spawn gates: clear of Class B/C, clear of standard radar separation; bearing/range rolls
SpawnRequest.cs                # Spawn descriptor
ScenarioFacility.cs            # Static: Of(name) is the facility a scenario name's prefix such as "C1-OAK" names, RatingOf(name) the whole prefix, each Unknown for a name with none; shared by the Load Scenario window, the Scenario Editor browser's facility filter and the live checks' name-prefix note
ScenarioRatingClassifier.cs    # Maps VATSIM rating short/long forms (S3 / Student3 etc.) to an ordinal;
                               # LongFormRatings lists the long names lowest first (the Scenario Editor's
                               # minimum-rating picker);
                               # IsRatingSufficient(rating, required) for the scenario gate and
                               # IsInstructorOrAbove(rating) for the server connection gate. Shared by the
                               # client picker filter and the server-side gating decision.

# Authoring/ (UI-free scenario editing logic; tests in tests/Yaat.Sim.Tests/Authoring/)
Authoring/ScenarioDocument.cs  # Scenario JSON in and out for the editor: Read(string) (repairs null numbers first through ScenarioNullNormalizer, so a copy stored before the repair existed still opens), FromScenario(Scenario), Write() as indented JSON that is JSON-equal to what was read; fields YAAT does not model survive through ExtensionData and per-object presence tracking
Authoring/ScenarioTime.cs      # Scenario time text: Parse(string?) → seconds (digits fill from the right, so "130" is 90 s), Format(int) → "m:ss" or "h:mm:ss"
Authoring/LocalScenarioStore.cs   # An ARTCC's scenarios on disk under YaatPaths scenarios/{ARTCC}/: the server mirror (server/{id}.json, the exact text data-api sent, versioned by SHA-256, ComputeVersion, which is ScenarioFileStamp.Of), working copies (local/{id}.json with a {id}.meta.json sidecar and, a {id}.sidecar.json scenario sidecar, the one home of the copy's YAAT-only parts (ScenarioSidecarSuffix, GetScenarioSidecarPath in LocalScenarioStore.Authoring.cs; neither listing nor HasAnyScenarioFile counts it as a copy; deleting a copy backs it up then deletes it, discarding a new copy deletes it, and every copy backup also backs it up to _backups/{ARTCC}/{id}/sidecar/ by the same rules, BackUpScenarioSidecar), and for a server-origin copy a {id}.base file holding the server text it started from or was last merged onto) and index.json, a rebuildable cache; ApplyServerBody, MarkGoneFromServer, CreateWorkingCopy(artccId, serverId) (writes the base text, sidecar first and the copy last, then seeds the copy's local sidecar once from the bundled scenario sidecar in the constructor's bundledArtccsFolder, when there is one), SaveWorkingCopy (TrySaveWorkingCopy(artccId, id, json, expectedStamp, forceBackup) → WorkingCopySaveResult(Saved or ChangedOnDisk, Stamp) writes only when the copy on disk still has the expected ScenarioFileStamp, checked under the store's lock before the backup and the first byte, and gives the stamp of the text written or the current one), ReadBaseText (null when the file is missing, unreadable or its content hash is not the sidecar's base hash), TryApplyMerge (returns the stamp of the text written; repairs null numbers in the merged text, then saves a merged copy and records the new base text and version, which clears server-changed and keeps the export record; refuses and writes nothing for a missing or unreadable copy or sidecar, a local-only copy, unreadable texts or a version that is not the base text's), Load → ArtccStoreListing. A refresh never touches a working copy; an unreadable file is reported by name. Every write goes through Yaat.Sim's StoreFiles.WriteAtomically and IsValidId (the public LocalScenarioStore.IsValidId delegates to it; it checks scenario and profile ids); an ARTCC folder id must also pass StoreFiles.IsValidArtccId, which refuses a leading '_' because _backups sits beside the ARTCC folders (LocalScenarioStore.ArtccDirectory and ScenarioDownloader.DownloadArtccAsync use it); one private TryReadMirror does the read-and-check of a mirror file for its three readers. CheckScenario (the corrupt-file rule) is public: the Scenario Editor merge window's Apply refuses a merged text it rejects. A copy reads modified when its content hash (JSON with keys sorted and every number in one value form, so 250.0, 250 and -0/0 hash alike) differs from the base hash in its sidecar. The sidecar also holds the export record (lastExport, lastExportHash), written by RecordExport(artccId, id, at, source), which hashes the ScenarioExportSource it is given (the copy and scenario-sidecar text the export was built from, read together under the store's lock by ReadExportSource; a record never re-reads either file, so a save landing after the read leaves the copy unexported); WorkingCopyEntry.UnexportedChanges is true when the content hash differs from the last export's, or from the base hash when never exported, and WorkingCopyEntry.LastExport is the time. Before SaveWorkingCopy, TryApplyMerge, DeleteWorkingCopy and a keep-id ImportScenario over a copy replace or delete its text, BackUpWorkingCopy copies the old file byte for byte (StoreFiles.CopyAtomically) to {root}/_backups/{ARTCC}/{id}/{yyyyMMdd-HHmmss-fff}.json (UTC, the constructor's TimeProvider), skipping it when the newest backup holds the same bytes, then prunes to the newest N (the constructor's backupsKept, read before the root lock, clamped 0 to MaxBackupsKept, default DefaultBackupsKept, both public; 0 keeps none, except that a forced backup (a save that moves parts out of the copy) is taken even then and prunes nothing; a file in a backup folder whose name is not a stamp is never listed, compared or pruned); a backup that cannot be written throws IOException and the write does not happen. User data, never under cache/
Authoring/WorkingCopyExporter.cs  # A working copy as vNAS JSON: Prepare(copyText, checkedText, ExportKind Full or Clean, checks) → ExportResult (Outcome, Json, Parts, SidecarParts, Issues); the file is built from copyText alone, while the checks and the YAAT-only parts run over checkedText (the copy merged with its sidecar, or the copy itself with none); refuses on validation errors and reports Corrupt for a copy the store calls corrupt; WriteTo writes the file, refusing a path inside the vNAS cache (VnasCacheFolder); WriteZipTo writes a zip of {id}.json and the copy's {id}.sidecar.json (same refusal; written through StoreFiles.WriteBytesAtomically); DefaultChecks is the export's own narrower check set (the editor's live checks are ScenarioEditChecks); DescribeParts builds the view's warning from SortParts' fates (YaatOnlyFates: Kept, NotInFile, Dropped), one sentence for each non-empty list, led by LeftOutLead, KeptLead or NotInFileLead. Full keeps every field; Clean strips every unmodelled field and the YAAT-only parts (VFR arrival and overflight generators, liveSession, generator enabled, an aircraft's yaatTaxiSeconds and yaatRpoNote, named in the warning as "<callsign> taxi time" and "<callsign> RPO note"). The caller then records the export with LocalScenarioStore.RecordExport
Authoring/VnasCacheFolder.cs      # Internal: the vNAS cache folder under the app data root: FullPath(parts) and Contains(folder, path); the authoring writers (the airport map writer, WorkingCopyExporter.WriteTo) refuse a target inside it
Authoring/LocalScenarioStore.Authoring.cs # Partial: the authoring operations behind the Scenario Editor browser. GetWorkingCopyPath, ReadWorkingCopyText, ReadMirrorText (stored text exactly as on disk), FindIdConflict → ScenarioIdConflict (None, WorkingCopy, Mirror, Both), CreateLocalScenario, DuplicateWorkingCopy (local-only whatever the source's origin, so no base text; the copy is named "{name} (copy)", "(copy 2)" and on, clear of every working copy's name in the folder, CopyName, as is an import under a new id), CreateFreshCopyFromMirror(artccId, id, newId) (a local-only working copy of a server scenario's mirror under a new id, its JSON id rewritten, with the bundled sidecar for the server id seeded once by the store; the mirror and any working copy of it are left alone), DeleteWorkingCopy (a corrupt copy too, with its scenario sidecar, backed up first, and base text), BackUpLocalScenarioSidecar(artccId, id, force) (the sidecar's backup before a save writes it), CopyLocalScenarioSidecar(artccId, sourceId, newId) → ScenarioSidecarCopyResult (Duplicate's copy of the source copy's local sidecar to the new id; an import under a new id copies none, unless the file is a scenario zip: its sidecarText is created beside the new copy, never over one already there, which ImportResult.SidecarKept reports; with KeepId it is written to {id}.sidecar.json after the old one is backed up) and ImportScenario(artccId, json, ImportIdChoice NewId / KeepId / Skip, newId, sidecarText) → ImportResult (Imported, Skipped or Rejected with a reason; Overwrote; ArtccMismatch; NullsFixed, the empty numbers it repaired through ScenarioNullNormalizer before storing). Only a KeepId import of a server scenario with no working copy yet becomes that scenario's working copy, with the mirror text as its base text; a local-only write removes a leftover base text at its id; the server mirror is never written or deleted here; DiscardNewWorkingCopy(artccId, id) (internal) deletes a working copy its caller just created, with its sidecar and base text and no backup, and returns whether any file went
Authoring/LocalScenarioStore.Texts.cs # Partial: the store texts that more than one of its files, or its callers, name (UnusableIdText, UnlistedNote, ExportUnmarkedText)
Authoring/ScenarioEditSession.Texts.cs # Partial of ScenarioEditSession: the texts its callers name
Authoring/ScenarioEditSession.cs   # One editing session per open working copy, UI-free: Edit(description, change) applies a committed field change all-or-nothing, records one undo step when the text changed and returns whether it did; Undo/Redo replace the document (DocumentReplaced, so views re-bind to the session); IsDirty compares the cached Write() text with the last saved text; Save() → ScenarioSaveResult (Saved, Unchanged with no write, or Refused with the store's reason) through SaveWorkingCopy, which is PrepareSave (UI thread: snapshots the text, gives a ScenarioSaveTicket or the skipped result in a ScenarioSavePreparation), WriteSave (any thread: the store write) and CompleteSave (UI thread: the ticket's text becomes the saved text, so an edit made meanwhile stays dirty) in one go; Open(store, artccId, scenarioId) (the entry point; the constructor is not public) opens one over the copy merged with the scenario sidecar beside it (SidecarOff, SidecarNote, SidecarWarnings; the ticket carries both files' stamps and the split, RecordSidecarWrite keeps the sidecar's new stamp after a partial save, RestampCopy re-stamps the copy after an in-process import, AdoptChanges takes the stamps a ChangedOnDisk refusal carries so the next save writes over the change, a changed sidecar's also making that save write both sidecar-only keys; ScenarioSaveResult.SidecarWritten marks a refusal that came after the sidecar was written); OverText(artccId, scenarioId, json) opens a session over a text no working copy stands behind (the merge window's merged-aircraft editor and the checks it runs at Apply), and Save() on it throws InvalidOperationException. Undo is UndoStack<string> over Write() snapshots
Authoring/ScenarioEditChecks.cs  # The Scenario Editor's live checks: Run(scenario, ScenarioEditInputs) → ScenarioEditIssue list (severity Error, Warning, Info or NotChecked; aircraft and preset ids; a ScenarioEditFields key): ScenarioValidator per aircraft, then duplicate callsigns, auto-track position, positions no config lists, the members a start kind needs and each aircraft's first TAXI preset routed from its ScenarioLoader placement, and a warning "{callsign} and {other} both name stand {stand} at {airport}" when an arrival's first TAXI destination and another aircraft's parking, or two TAXI destinations, name one stand at one airport (SharedStandText; no timing read; two parked starts alone do not warn); then each aircraft's strip steps and spawn placement through StripChecks (ScenarioEditInputs.ArtccConfig supplies the bays); then the vNAS ground-map checks (AddGroundMaps, AddGroundMapOutcomes; ScenarioEditInputs.GroundMaps, null skips both): a warning for a map-required airport with no vNAS map (on the primary airport's field or the scenario), a not-checked note for a map that could not be fetched or read, and a warning for a Parking start whose spot is not on its airport's loaded map; then the checks that need no network: unknown types (against AircraftTypeCatalog, silent while it is empty), fleet realism (ScenarioFleetRealism), hold-for-release starts (DepartureSpawnClassifier), a missing ARWY trigger, an unrecognised minimum rating, a name without a facility prefix, generator ranges and VFR direct-tos, and an empty scenario; ScenarioEditFields.ListItemOf reads a list key (AtcList, VfrArrivalGeneratorList, OverflightGeneratorList) back to its list and index; with navdata not loaded the one finding is NavdataNotLoadedText; ValidatorFindings(scenario, aircraft) is the validator part of Run for one aircraft alone (preset parse failures, procedure issues, transition fix substitutions, filed-type mismatches; navdata must be loaded), which ScenarioSearch.CheckRoutes reads. See scenario-validation.md
Authoring/ScenarioEditChecks.Texts.cs # Partial: the finding texts a caller or another file of the checks names (NavdataNotLoadedText, UnknownTypeLead, UnreadableCommandLead, SharedStandText, NotInConfig)
Authoring/ScenarioFleetRealism.cs # Whether an airline-style callsign's airline flies the type, by AirlineFleets only: AirlineOf(callsign) (three letters, then a digit), BaseType(type) (the loader's split, no element a or equipment suffix), Operates(airline, type) (null unless the fleet data knows both); read by the live checks' fleet-realism note
Authoring/StartingConditionKinds.cs # The five starting-condition kinds ScenarioLoader reads (Parking, OnRunway, Coordinates, FixOrFrd, OnFinal) and, per kind, the StartingConditions members its load path reads: Kinds, FieldsOf(kind); Switch(current, newKind) carries the members the new kind uses, clears the rest and keeps unmodelled members; RequiredOf(kind) lists the members the loader needs to place an aircraft of the kind (the live checks' "needs a parking spot, runway, fix or coordinates")
Authoring/ScenarioAircraftFactory.cs # The editor's aircraft builders, neither inserting the result: NewAircraft(scenario, now, random) (fresh id, transponder C, no spawn delay, a Parking start with no stand named) and Duplicate(scenario, source, now, random) (deep copy through the document's JSON so unmodelled members survive, new ids for the aircraft and each preset, a callsign no aircraft in the scenario has)
Authoring/ScenarioIdGenerator.cs  # Create(now, random) → a ULID, the form vNAS uses: 26 Crockford base32 characters, ten of millisecond Unix time and sixteen of random bits, so later ids sort later and every id is a valid store id; the caller supplies the clock reading and the seeded Random
Authoring/ScenarioNullNormalizer.cs # Repair(json, out fixedCount) and Fix(JsonObject) → count: the empty numbers an older YAATEdit file holds as JSON null, which the models cannot read, are repaired (a null timeOffset on a preset command or initialization trigger becomes 0; a null startTimeOffset, maxDistance, intervalDistance, maxTime or intervalTime on an aircraft, VFR arrival or overflight generator is dropped so the model default reads); every other key and value is left as is; malformed text, a non-object or a repeated key is returned unchanged with count 0. Callers: ScenarioDocument.Read, LocalScenarioStore.ImportScenario (ImportResult.NullsFixed) and TryApplyMerge, and the browser's import Compare… apply and Compare with… apply
Authoring/ScenarioDiff.cs         # Compare(leftJson, rightJson) → ScenarioDiffEntry list, a field-level diff of two scenario JSON texts over JsonNode so unmodelled fields count too; an entry carries Path (JSON Pointer), Section (editor tab or General-tab list), Label (the editor's label, else the JSON name), ItemKey (the list item's id, or #<index>; null outside a list) and DiffKind. List items match by id when every item has a distinct id, else by position; a reorder of an id-matched list is one Changed entry at `<list path>#order` carrying the list's ItemKey and Label
Authoring/ScenarioSections.cs     # The merge window's section and label table, one list in the editor's view order: General (settings, every top-level key no list covers) then ATC positions, Initialization triggers, Generators, VFR arrival generators, Overflight generators, Strip bays and Aircraft, each with its root key and item noun; public General, Aircraft and generator section names, GeneralLists, IsListKey(rootKey), SectionOf(rootKey) (General for a key no list covers), Rank(section) and FieldLabel (by root key, or by section and member, the one home of the generator field names); ScenarioDiff's labels and ScenarioMergeViewModel's sections read it instead of keeping their own copies
Authoring/ScenarioMerge.cs        # Plan(baseJson?, mineJson, theirsJson) → ScenarioMergePlan: three-way with a base, two-way without (every difference a Clash). Rows are MergeRow with Kind AutoMine (only mine changed), AutoTheirs (only theirs changed) or Clash (both changed differently, or no base), InBase, InMine and InTheirs saying whether each side holds a value at all (an absent value reads apart from JSON null; InBase is always false in a two-way merge) and FieldKey the label path the editor keys the field by (startingConditions/parking, presetCommands[]/command; "[]" for a list item, and a list or its order row carries the list's own label path, empty for a top-level list and "presetCommands" for a nested one); AutoMergedCount and ClashCount; Apply(choices by row path) → the merged JSON text, a Clash with no choice throws InvalidOperationException naming its path; ChooseAll(side), ChooseSection(section, side) and ChooseItem(section, itemKey, side) build the choices (a choice is keep mine, keep theirs or an edited value). An id-matched list whose shared ids sit in a different order gets its own row at `<list path>#order` (ScenarioMerge.OrderPathSuffix; ids in each side's order; keep mine or keep theirs only, an edited value throws ArgumentException); Apply reorders the common items by it. Works on JsonNode so unmodelled fields survive; list matching as in ScenarioDiff
Authoring/ScenarioMetrics.cs      # Pure metrics of a typed Scenario for the Scenario Metrics window: Compute(scenario, intervalMinutes 1 to 120, default 5) → summary (total, in air, on ground), nine count cards (start type, difficulty, aircraft type, transponder, flight rules, departure, arrival, primary airport, expected approach), the non-empty interval buckets and the hourly-rate rows (overall, then departures and arrivals or overflights per airport). A departure (Parking or OnRunway start) is timed by its taxi seconds when it has them, else by its spawn delay (ScenarioMetrics.DepartureTime, sharing GateRanking.TaxiSecondsOf with the stand window), any other aircraft by spawn delay alone; a group sharing one effective time has no rate. Difficulty tiers are cumulative (Easy; Medium = Easy + Medium; Hard = all three), a custom level alone, a blank one in no tier, and an airport row carries them only when its aircraft span more than one difficulty
Authoring/ProcedureFixup.cs         # Analyze(scenario, navigationDatabase?) → ProcedureFixupPlan (Rows, Refusal; refused with no rows when navigation data is null): scans each aircraft's flight-plan route, starting-condition navigation path, JARR/ARR/STAR/JSTAR presets and every "ADD ... WAYPOINT.STAR" trigger itself (ScenarioValidator is not involved, and it checks nav paths only). A name is out of date when its exact id is not published at the filed airport while a procedure with the same base name is: a SID is judged against the departure's SIDs, a STAR against the destination's STARs, from the current cycle plus the ARTCC fragments. One current-cycle version gives an AUTO rename; several, or a fragment-only version, give a LIST row with the candidates; a name published elsewhere but not at the airport is REFUSE; a retired name with no version lists the current procedures reaching the neighbouring fix. A fix next to a renamed procedure that is not on it gets a SUGGEST substitution of its nearest transition when that joins the next element, else a LIST row of the transitions. Each row says AUTO (selected), SUGGEST (shown, unselected), LIST (read-only) or REFUSE (read-only with its reason). A rename row carries every token of that name and kind in the field
Authoring/ProcedureFixup.Spawn.cs   # Partial: the preset and trigger side. Presets (JoinStarCommand) and ADD triggers are judged at the aircraft's destination; a nav path or spawn string that starts the aircraft on a renamed STAR keeps its rename but gets a LIST row when the spawn fix is off the new STAR ("{fix} is not on {procedure}; choose another spawn fix by hand", and the rename is then LIST too) or the starting altitude breaks the new STAR's restriction at the spawn fix (kept as written)
Authoring/ProcedureFixup.Suffix.cs  # Partial: the dotted suffix of a procedure token (.TRANS or .RUNWAY) checked against the current procedure's transitions, runway transitions through NavigationCommandHandler.LookupRunwayTransition; a missing one is a LIST row and the suffix is kept as written
Authoring/ProcedureFixup.Apply.cs   # Partial: Apply(scenario, selectedRows) → ProcedureFixupChange list (aircraft id, field, item index, before, after), rewriting token-wise in place: a rename rewrites every occurrence its row lists, a substitution only its own token, a dotted suffix is kept, and a stale row leaves the field's text exact; rows with no rewrite are ignored
Authoring/ProcedureFixup.Artcc.cs   # Partial: the same fixup across every working copy of one ARTCC, never the server mirror. AnalyzeArtcc(store, artccId, openCopies, navigation) → ProcedureFixupArtccPlan (one ProcedureFixupCopy per copy in the store's listing order: CopyId, Name, Plan, or a Reason when a corrupt copy or a throwing analysis left no plan; a copy open in the editor is analysed from its in-memory scenario in openCopies). ApplyArtcc(store, artccId, selectedByCopy, openCopyIds) → ProcedureFixupArtccResult (one ProcedureFixupCopyOutcome per copy of the selection in copy-id order: an outcome as ScenarioSearch's, Changes, Reason): each copy not open is read, changed through Apply and saved in place through WorkingCopyWrite with its previous text backed up; a copy whose selection changes nothing is Unchanged, a corrupt one SkippedCorrupt, and one copy's failure never stops the others. A copy open in the editor is neither read nor written: it comes back Unchanged with OpenInEditorText and no Changes, for the editor to apply as one undo step
Authoring/ProcedureFixupModels.cs   # ProcedureFixupRow (aircraft, field, item and token index, Old, New, Action, Class, Kind, Reason, Airport, Candidates, Occurrences, IsSubstitution, IsRewrite) and its enums ProcedureFixupField (Route, NavigationPath, Preset, Trigger), ProcedureFixupAction (Auto, Suggest, List, Refuse), ProcedureFixupClass (RenameOnly, RenameWithChange, Reauthor) and ProcedureFixupKind (Sid, Star); ProcedureFixupPlan, ProcedureFixupChange; the ARTCC-wide records ProcedureFixupCopy, ProcedureFixupArtccPlan, ProcedureFixupCopyOutcome, ProcedureFixupArtccResult
Authoring/NotesSheet.cs          # A scenario summary sheet (CALLSIGN, TYPE, SPAWN DELAY, NOTES; CSV, or TSV when the first non-blank line holds a tab; RFC 4180 quoting; headers case-insensitive) as RPO note edits: Parse(text, scenario) → NotesSheetResult (Edits of NotesSheetEdit, Issues lines). CALLSIGN and NOTES are required; TYPE and SPAWN DELAY (seconds or m:ss) only check, a mismatch is an issue and never a write; an empty NOTES cell leaves the note; a callsign several aircraft share gives each the note, one listed on several rows takes the last row
Authoring/RpoSheet.cs            # The Excel RPO sheet's row model, with no spreadsheet type: Build(scenario) and BuildAll(scenarios) → RpoSheetModel (Name, Arrivals, Departures, Summary) of RpoAircraftRow and RpoSummaryRow. A departure (Parking or OnRunway start, ScenarioMetrics.IsDeparture, internal and shared) is timed by yaatTaxiSeconds when it is over 0, else by spawn delay (the owner ruling); any other aircraft by spawn delay; each side is ordered by that time, ties by callsign, and a time is HHMMSS. A sheet name has Excel's forbidden characters replaced, is cut to 31 characters and made unique across the workbook, "Summary" reserved. The .xlsx is written by the client's RpoSheetWriter
Authoring/ScenarioSearch.cs       # Search and Replace over scenario documents (partial static class; this file does no I/O, the store half is ScenarioSearch.Store.cs): Find(sources, filter) → ScenarioSearchResult (Hits, Error), Plan(sources, filter, ScenarioReplaceSpec) → ScenarioReplacePlan (Changes, skipped ones included with a reason; Error), Apply(scenario, ScenarioCopyRef, changes) → count of changes made, and CheckRoutes → ScenarioRouteCheck (Issues, Refusal): the ScenarioEditChecks.ValidatorFindings an aircraft has after the plan that it lacked before, so only issues a replacement adds; it checks the nav path, not FlightPlan.Route (ScenarioValidator does not read it; YAAT-3089); navdata not loaded refuses. A source is a ScenarioSearchSource over a ScenarioCopyRef (WorkingCopy or Mirror, id); a mirror is searched like a copy, but a change to it is made on a new working copy by the caller. A filter joins its conditions with All or Any; a condition is a ScenarioSearchField, an operator (Contains, Equals, StartsWith, EndsWith, NotContains, NotEquals, IsEmpty, IsNotEmpty, all case-insensitive) and a value, plain text or a regex. Replace mode writes over the field or, with Partial, over each found part; Add appends text, or a new preset command for PresetCommands. A bad or over-1-second regex stops the run with an Error naming its condition
Authoring/ScenarioSearch.Store.cs # Partial: the store half of ScenarioSearch. Write(store, artccId, checkedChanges, openCopyIds) → ScenarioSearchWriteResult (one ScenarioCopyWrite per copy the changes touch: Saved, Refused, Failed, SkippedCorrupt or Unchanged, with Applied, Reason, PreviousText and WrittenText): a working copy is saved in place through WorkingCopyWrite (the store's backup), a mirror's changes go on a new working copy of it; a copy open in the editor, or a mirror that already has a working copy, is refused. Revert(store, artccId, written, openCopyIds) → ScenarioSearchRevertResult (one ScenarioCopyRevert per saved copy: Restored, Deleted for a copy made from a mirror, Failed or Refused when the copy is open or its text no longer equals WrittenText)
Authoring/WorkingCopyWrite.cs      # Internal helper: Save(store, artccId, copy, (oldText, newText), applied) → ScenarioCopyWrite saves a changed working copy in place through LocalScenarioStore.SaveWorkingCopy (which backs the copy up first), Failed with the store's message on an IO or access error, else Saved with the previous and written text; shared by ScenarioSearch.Write and ProcedureFixup.ApplyArtcc, and holds OpenInEditorText. The caller reads the copy, changes its document and checks the text
Authoring/ScenarioSearch.Matching.cs # Partial: the condition matcher and the replacer behind ScenarioSearch (private nested types): a regex is built once per condition with a 1 s match timeout, and a regex replace expands $1-style groups
Authoring/ScenarioSearchFields.cs # ScenarioSearchFields.Get(scenario, aircraft, field) reads and an internal table writes each ScenarioSearchField (callsign, types, transponder, difficulty, airport, start kind and detail, nav path, flight plan parts, preset commands as one text of lines, auto-track, spawn time as ScenarioTime text, and the scenario name, read only); SkipReason says why a value cannot be written to an aircraft (no flight plan, no auto-track conditions)
Authoring/ScenarioSearchTypes.cs  # The data types of ScenarioSearch: the field, operator, join and mode enums, ScenarioSearchCondition, ScenarioSearchFilter, ScenarioCopyRef (ScenarioSourceKind WorkingCopy or Mirror, id), ScenarioSearchSource, ScenarioSearchHit, ScenarioSearchResult, ScenarioReplaceSpec, ScenarioChange (ScenarioChangeKind Set, AddPreset or Skipped), ScenarioReplacePlan, ScenarioRouteIssue and ScenarioRouteCheck
Authoring/ScenarioDownloader.cs   # DownloadArtccAsync: lists an ARTCC's scenarios through VnasTrainingClient, then fetches each (at most MaxInFlight = 4 at once) into the store's mirror; DownloadReport lists downloaded, updated, unchanged and failed ids, each failure with its reason; a failed list changes nothing; a cancel keeps what arrived
Authoring/Routes/IRouteSource.cs      # One provider of candidate routes: Name and FindAsync(RouteQuery, ct) → RouteSourceResult (Routes, FailureMessage); an implementation may do synchronous work
Authoring/Routes/RouteQuery.cs        # What to ask a source: Departure, Destination, DepartureRunways, ArrivalRunways, EquipmentSuffix (empty or null filters nothing), and optional Fix, AirlinePrefix, AircraftType, Wake
Authoring/Routes/FoundRoute.cs        # Result types: FoundRoute (RouteText, Count, Sources, Published, Preferred, Observed), RouteSourceFailure, RouteFindResult (Routes, Failures)
Authoring/Routes/RouteFinder.cs       # FindAsync over the sources: merges duplicates, drops a route RouteExpander cannot resolve on navdata, orders by count then first seen, isolates a failing source
Authoring/Routes/CskoRouteSource.cs   # The "csko" source: the csko flight-plans search API, cached 24 h under YaatPaths cache/csko via HttpFileCache
Authoring/Routes/NavdataRouteSource.cs # The "navdata" source (SourceName): published SID x STAR pairs at the two airports, via NavdataRoutePairer; no failure message, Count 0
Authoring/Routes/NavdataRoutePairer.cs # The pairing (internal): shortest transition pair per SID x STAR, "SID EXIT ENTRY STAR" text, plausibility cut, runway and equipment filters (no SID exit or STAR entry that is a VFR waypoint for any suffix, and for a non-RNAV suffix also the RNAV-only join-fix filter and the per-class direct-leg limits, `LegLimitNm`), twin SIDs merged, rank order
Authoring/Routes/PublishedRouteInfo.cs # FoundRoute.Published: SID, twin SID, STAR, length, path ratio, SID and STAR kinds, runway lists, runways-not-coded flag
Authoring/Routes/PreferredRouteSource.cs # The "preferred" source: the FAA's published preferred routes (PFR_BASE.csv from the NASR PFR_CSV.zip), downloaded per AIRAC cycle and cached under YaatPaths cache/prefroutes/<cycle>.csv; Count 0; IsTecClassCode and TecClassLetters (shared with FiledCruiseAltitude; the letters follow the aircraft's cruise speed) read a TEC row's class
Authoring/Routes/PreferredRouteParser.cs # The PFR_BASE.csv reader (internal): header-driven columns, quoted fields, the offered route types, rows keyed by origin and destination FAA id
Authoring/Routes/PreferredRouteInfo.cs # FoundRoute.Preferred: the FAA's type, area, altitude, aircraft, hours, direction and designator text, each null when empty
Authoring/Routes/FiledCruiseAltitude.cs # Pick(type, CruiseAirport departure, CruiseAirport destination, preferred altitude, magnetic model date): the cruise altitude to file (the preferred route's published altitude when usable for the type, else the TBL 4-5-1 direction-of-flight altitude nearest the type's usual cruise, short-trip cap and 3,000 ft floor above the higher field); null for the same airport or an unknown type; CruiseAirport (Position, ElevationFt) is a field
Authoring/Routes/ObservedRouteSample.cs # FoundRoute.Observed: the airline prefix and aircraft type most often seen with a route in the route history, each null when absent; never a full callsign
Authoring/Routes/RouteHistoryRecord.cs # The route history's data types: RouteHistoryRecord (what one observed flight plan contributes) and RouteObservation (one aggregated bucket)
Authoring/Routes/RouteHistoryIndex.cs # The route history store: per-day buckets keyed by departure, destination, normalized route (a dotted NAS route such as KHOU.RETYR8.JCT..CME.MIERA2.KABQ/0210 is spaced, its time suffix and airports dropped, through RouteFinder.SpacedNasRoute), aircraft type and airline prefix; Add, Merge, Trim (by age and by byte budget), Query (Fix, AirlinePrefix, AircraftType filters); one camelCase JSON line per record, LF-ended, a bad line skipped with a warning
Authoring/Routes/RouteHistoryResponse.cs # The wire reply of the server's route-history endpoint: RouteHistoryResponse and RouteHistoryRow
Authoring/Routes/RouteHistorySource.cs # The "history" source: GET {server}api/route-history with dep, dst and optional fix, airline, type, Bearer token; not connected, an HTTP error, a 30 s timeout or an unreadable reply gives a failure message, never a throw
Authoring/Routes/RoutePoint.cs        # One point of a composed route, geometry only: RoutePointKind (Fix, Frd, LatLon) and RoutePoint (Fix, Radial, DistanceNm, Lat, Lon) with the AtFix, AtFrd and AtLatLon builders
Authoring/Routes/SavedRoute.cs        # A named route in the route library: Id (a GUID string that names the file), Name, Color (null for the default), ArtccId and Points in flying order; NewId()
Authoring/Routes/RoutePointResolver.cs # Route points to positions and nav-path text (RoutePointResult: Position, Text, Failure, Warning): Resolve (fix ident, or FRD as ident + 3-digit radial + 3-digit NM),
    Anchor (a click within `FixSnapNm` (0.1 NM) of a fix written as that fix's ident, else as an FRD from the nearest VOR/DME, VORTAC or TACAN within its standard service volume (`IsDmeRadialNavaid`, `AnchorRangeNm`: 25 NM terminal or undefined class, 40 NM low or high, AIM 1-1-8 table 1-1-1 lowest rows), else as a lat/lon token such as `3904N/10916W` rounded to the minute, never refused; `TryParseLatLonToken` reads one back, and a saved lat/lon point on whole minutes keeps its token instead of re-anchoring),
    PickFix (the instance of an ident nearest a point among the navdata fix and the context airports' CIFP waypoints, with a warning when the sim reads the ident as a different instance),
    NavPathText (a whole route's text, its points joined by spaces, a failure naming the point) and DisplacementWarning (the written text lands over 1 NM from the placed point); never throws for an unknown fix, and "navdata not loaded" when no database
Authoring/Routes/RouteLibrary.cs      # The per-user route library: one {guid}.json per SavedRoute in YaatPaths routes/, written atomically; List(artccId or null) → RouteLibraryListing (Routes ordered by name, CorruptFiles by name, the rest still load), Load(id) (null when missing or unreadable), Save (throws ArgumentException for a non-GUID id or missing name, ARTCC or points), Delete(id). User data, never under cache/
Authoring/AirportMap/AirportMapDocument.cs   # Immutable airport map for the editor: raw GeoJSON features in source order plus top-level members YAAT does not model; Read(string) and Write() delegate to the reader and writer
Authoring/AirportMap/MapFeature.cs           # One raw feature: geometry type, coordinates, properties kept as the source wrote them, and unmodelled members (ForeignMember) carried verbatim; FeatureType key matched case-insensitively
Authoring/AirportMap/GeoJsonMapReader.cs     # Lenient reader like GeoJsonParser (comments, trailing commas, leading-zero numbers); string contents and comments are left untouched; a repeated property name in any object throws JsonException; ReadWithComments also returns the MapCommentLines the read skipped (CountCommentLines counts a text's comment lines, CountFileCommentLines a file's, none for a missing file)
Authoring/AirportMap/GeoJsonMapWriter.cs     # Indented GeoJSON with LF line endings; WriteFile goes through StoreFiles.WriteAtomically and refuses the vNAS airport cache path (through VnasCacheFolder); IsInVnasCache answers the same question for a path
Authoring/AirportMap/UndoStack.cs            # Pure undo/redo over immutable state snapshots with descriptions, bounded depth (200 by default)
Authoring/AirportMap/SnapEngine.cs           # Find(...) → the nearest SnapResult within SnapOptions.ThresholdFt feet (a target exactly at the threshold snaps, 0 turns snapping off), per-kind toggles, equal distances resolved Parking, Spot, Helipad, RunwayVertex, TaxiwayVertex; the dragged vertex (SnapExclusion) is never a target
Authoring/AirportMap/MapEdits.cs             # Pure edits returning a new AirportMapDocument: MoveVertex, InsertVertex, DeleteVertex, AddFeature, DeleteFeature, SetProperty, SplitTaxiway, NewFeature
Authoring/Imagery/WebMercatorTile.cs # Web Mercator tile maths for the Airport Editor's imagery: the TileKey (Z, X, Y), MercatorBox and TileBounds records, Box and Bounds of a tile, ToMercator, FromLatLon, and TilesCovering(south, west, north, east, z), the tiles a latitude and longitude box touches
Authoring/Imagery/ImageryZoom.cs # Choose(latDeg, viewportZoom) → the tile zoom (MinZoom 12 to MaxZoom 18) whose pixels come closest to the map's at that latitude, or null when the view is too far out for imagery
Authoring/Imagery/UsgsCoverage.cs # Contains(latDeg, lonDeg): the generous latitude and longitude boxes the USGS NAIPPlus imagery is asked for (lower 48, Alaska, Hawaii, Puerto Rico and the Virgin Islands, Guam and the Marianas, American Samoa); a tile outside the real coverage comes back blank and is dropped
Authoring/AirportMap/AirportMapValidation.cs # Runs GeoJsonParser.ParseWithDiagnostics and LayoutValidator (Data/Airport/LayoutValidator.cs) over a document with caller-supplied LayoutInputs; issues carry a code (unknown-feature-type, malformed-feature, parse-failure or a LayoutValidator code), a resolved feature index, and the layout nodes the message names (NodeIds, Position of the first); the result also lists DisconnectedStands (parking, spot and helipad nodes outside the largest component of LayoutComponents)
Authoring/AirportMap/AirportMapTaxiProbe.cs # Route(layout, fromNodeId, toNodeId, category, wakeClass): TaxiPathfinder.FindRoute wrapped for the Airport Editor's two-point probe, an AirportMapTaxiProbeRoute (NodeIds in taxi order starting at the first, Taxiways with blanks and consecutive repeats dropped, HoldShorts, LengthFt, Segments), or null when no route exists
Authoring/AirportMap/AirportMapTaxiProbeReadout.cs # The probe readout's texts: NodeLabel (Stand GA1, Rwy 12/30 hold short at B, or the taxiways meeting there), HoldShortLabel (Rwy 12/30 at B), LengthText (6,840 ft), TaxiwaysText and NotFoundText
Authoring/YaatCheckout.cs # Validate(folder): whether a folder is a YAAT source checkout (yaat.slnx at the root and src/Yaat.Sim/Data/ARTCCs holding an ARTCC folder; .git not required, a worktree's is a file), with the ARTCC data folder or the problem; the editors that write ARTCC data files check it first
Authoring/ScenarioArwyTriggers.cs # Read(scenario, navDb) or Read(triggers, primaryAirportId, navDb) → ScenarioArwyRead (ActiveRunways by airport in the sidecar's token shape, Warnings): the runways the scenario's TimeOffset-0 ARWY triggers set, a later trigger replacing an earlier one for an airport, for prefilling the scenario sidecar's activeRunways (an airport a trigger sets to NONE stays, as an empty list, through the sidecar write and read); a refused trigger is a warning
Authoring/Spawns/SpawnTypes.cs               # The spawn planner's records and enums: SpawnKind, SpawnBand, SpawnFilter, SpawnDeconfliction, WorkloadSettings, SpawnAssignment, SpawnOverrun, SpawnOverrunRemedy (None, ExtendScenario, CompressIntervals), SpawnScheduleResult
Authoring/Spawns/WorkloadCurve.cs            # WorkloadCurve: control points (WorkloadPoint, percent over scenario time) interpolated to a fixed sample grid; AutoPoints builds the peak-and-trough shape
Authoring/Spawns/SpawnSchedule.cs            # Pure spawn-time logic: Match and Order pick the aircraft, BandSlots (bands with jitter), WalkSlots and FillSlots (workload curve walk and fill-time) make the slots, OriginKey and Assign place aircraft with same-origin deconfliction and an overrun report, ApplyRemedy extends the scenario or compresses the intervals, Apply writes the delays
Authoring/Gates/GateTypes.cs      # The gate ranking's records: GateReason (Preferred, Fits, TooSmall, OtherAirline, Occupied, best first), GateScope (Any, or Area(name) for one sidecar parking area), GateWindow (spawn to spawn plus taxi plus buffer, null end holds to the scenario's end; Overlaps), GateOccupant, GateCandidate (stand, node, concrete area, reason, span cap, occupant; IsFit)
Authoring/Gates/GateAreaRules.cs  # The Airport Editor's gate-area rules and texts, stateless: airline code entry (CheckAirline), size and overlap warnings, stand and name refusals; stands resolve through ArrivalExitSide.AllAreaStands
Authoring/Gates/GateAreaFit.cs    # The Airport Editor's read of stand size for an area over the sim's own StandFit and AirplaneDesignGroups: per-stand estimates, the tightest stand, the airport's ceiling from its widest runway
Authoring/Gates/GateRanking.cs    # Rank(layout, sidecars, scenario, aircraft, scope) → every stand in scope with its reason, fitting ones first (preferred before fits), then rejected by reason, each group in ordinal stand order. Size is the FAA design group by wingspan through StandFit (the area's maxAdg replaces the spacing estimate; a wake floor only when the type has no span: Super at least ADG VI, Heavy at least ADG IV; a known span past ADG VI fits only an ADG VI area). Airline-tagged areas (parkingAreas airlines) are preferred and areas tagged only for other airlines are left out, as is every tagged area for a non-airline callsign. Occupancy: another aircraft starting at the stand holds it from spawn to spawn plus yaatTaxiSeconds plus StandClearBufferSeconds, or to the scenario's end with no taxi time; the stand is Occupied when the windows overlap. AirlineOf(callsign) is the ICAO operator a callsign names (its first three letters when airline-style, else null), shared by ranking and the picker's "preferred for {airline}" text. Pick(candidates, random) draws one stand of the best fitting tier, null when none fits. nonGateParking stands are never candidates
Authoring/Stamping/StampProfile.cs   # A saved set of aircraft fields a route stamp writes beside the route (a profile holds no route points): StampProfile (Id, Name, HeavyOnly, StarAliases, PrimaryAirport, ExpectedApproach) over StampStartingConditions, StampFlightPlan, StampPresets (StampPresetCommand), StampAutoTrack and StampPools, each block with an Apply flag; ToJson and FromJson (indented camelCase)
Authoring/Stamping/StampProfileStore.cs # The saved profiles under YaatPaths stamp-profiles/, one {id}.json per profile written through StoreFiles.WriteAtomically: List → StampProfileListing (profiles sorted by name then id, a StoreProblem per unreadable file), Save, Load (null when absent, InvalidDataException when unreadable), Delete. Ids compare ignoring case, a file whose id differs from its name is unreadable, and an id StoreFiles.IsValidId refuses throws ArgumentException
Authoring/Stamping/RouteStamp.cs    # Apply(aircraft, StampRoute, StampProfile, StampContext) → StampResult: writes the profile and the route onto a JSON copy of the aircraft (the input never changes): STAR aliases checked against navdata (an alias target missing from navdata keeps the old route and navigation path), then pool picks, airports, flight plan, starting conditions, presets (new ULID ids from the context) and auto-track, then plausibility checks; a heavy-only profile skips every non-Heavy wake class with a SkipReason. An overload takes a StampScope: Callsigns re-rolls only the type (mirrored into an existing plan's filed type) and callsign, Routes writes the rest, Whole (the default) both, and RequireFreeCallsign makes a callsign re-roll that finds none skip the aircraft instead of keeping its callsign with a warning. Holds StampPicks (pool draws, free callsign), StarAliasChecks (entry and transition joins) and StampChecks. Warnings are lines, an `Error:` prefix marks something not written
Authoring/Stamping/StampRoute.cs     # The route a stamp writes (Name, RouteText, Warnings): FromFoundRoute for a route finder result, FromSavedRoute (SavedRoute, FixResolutionContext, navDb) → StampRouteConversion (Route or Failure) for a route library entry via RoutePointResolver.NavPathText
Authoring/Stamping/StampContext.cs   # What a stamp draws on besides its inputs: Now, PoolRandom, IdRandom, TakenCallsigns, MagneticModelDateUtc; a fixed clock and seeds give the same output
Authoring/Stamping/StampResult.cs    # The outcome of Apply: Aircraft (the stamped copy), Changes, Warnings, SkipReason (null when stamped) and Skip (StampSkip: None, NotHeavy, NoFreeCallsign)
Authoring/Stamping/StampScope.cs     # What a stamp writes: the flags enum StampScope (Callsigns, Routes, Whole, RequireFreeCallsign) and StampSkip, why a stamp left an aircraft unchanged
Authoring/Stamping/StampChange.cs    # One changed field: JSON Pointer Path, DiffKind, OldValue and NewValue as JSON text
Authoring/Stamping/StampChanges.cs   # Between(before, after) → the field-by-field JSON diff with old and new values (ScenarioDiff gives paths and kinds only); id-carrying lists match by id, others by index
Authoring/Stamping/StampTokens.cs    # Expand(text, ScenarioAircraft): replaces {CS}, {TYP}, {RTE}, {RMK}, {ALT}, {DEP} and {ARR} in preset command text from the aircraft and its flight plan, ignoring case; an unknown token stays as written, {ALT} is empty when the filed altitude is 0 and a missing flight plan gives empty values
Authoring/Stamping/RouteTokens.cs    # Route text helpers: Split on whitespace, SplitDotted at the first "." (DottedToken Head and Rest, as RouteExpander reads STAR.TRANS), Join
Authoring/Stamping/StarAliasing.cs   # Substitute(routeText, aliases) → StarAliasResult (RouteText, Replacements, RejectedAliases): rewrites a whole route token equal to an alias From, or the STAR part of STAR.TRANS (the transition is kept), never a substring; ignoring case, output upper case; aliases apply in order; a blank From or To is skipped, one holding a space or "." is listed as rejected, and a token rewritten several times is reported once, first form to last
```

**Route sources.** `Authoring/Routes/` finds real routes between two airports for the scenario editor. `RouteFinder` runs every `IRouteSource` on the thread pool and merges their routes: the text is uppercased, `DCT` and the bookend airports dropped, and identical routes join into one `FoundRoute` carrying every source's name. A route any of whose expanded fixes (`RouteExpander.Expand`) does not resolve on navdata is dropped. Routes order by count, then first seen. A source that throws or times out on its own is reported in `RouteFindResult.Failures` and leaves the others' routes; only the caller's cancellation propagates. `CskoRouteSource` asks `https://flight-plans.csko.hu/v1/flight_plan/search` (departure, arrival, `limit=500`, plus route, callsign and aircraft type when set; a non-K departure is left out of the query and filtered client-side), and groups the flights by `route_text`, or by a dotted `last_route_text` without its `./.`. The reply is cached for 24 hours in `YaatPaths` `cache/csko`; on a failure or a 404 the stale copy is served with a failure message, and an unreadable reply is reported and dropped from the cache. It is used with the csko operator's permission, and csko may be unavailable, so it is never the only source the editor offers. `NavdataRouteSource` (name `navdata`) offers published routes with no network: each SID at the departure from `NavigationDatabase.GetSids` joined direct to each STAR at the destination from `GetStars` (ARTCC-fragment procedures are not in those lists), written `SID EXIT ENTRY STAR` with a shared exit and entry fix once and no `DCT`. A radar-vector SID takes the exit fixes vNAS stores for it, else none; a body-only SID exits at its last body fix. Per SID and STAR only the shortest transition pair is kept, and only when its expanded length is at most the larger of 1.25 times the airport-to-airport great circle and the great circle plus 50 NM. SIDs that differ only by runway merge into one row (`PublishedRouteInfo.TwinSid`). `RouteQuery.DepartureRunways` and `ArrivalRunways` keep procedures with no runway transition or a matching one (`RW01B` covers every parallel 01); `EquipmentSuffix` drops RNAV procedures when the suffix is not RNAV-capable (7110.65 TBL 2-3-10), and for every suffix offers no route whose SID exit or STAR entry is a VFR waypoint (`NavigationDatabase.IsVfrWaypoint`: CIFP enroute waypoint type V; AIM 1-1-17), and for a non-RNAV suffix also none whose SID exit or STAR entry is an RNAV-only waypoint (`NavigationDatabase.IsRnavOnlyWaypoint`: every CIFP enroute waypoint record of the ident is type W; a named intersection, type C or R, stays; AIM 5-1-6c.1) and drops a route with a direct leg (not flown on a published procedure) longer than its ends allow (AIM 5-1-6c.3, by `GetNavaidServiceVolume`): the smaller of its navaid ends' limits, an L end 80 NM, an H end 260 NM (the H-H band assumes FL180 to FL450, as the cruise altitude is unknown); judgement calls: a T, undefined-class or NDB end 50 NM, a leg between two non-navaid waypoints 80 NM, and the leg from the departure airport to a radar-vector SID's first fix 260 NM (a plausibility cap, flown on vectors); an RNAV suffix keeps every route; `Fix` must be on the expanded route; a departure equal to the destination yields nothing. Rows come in ratio, length, SID, STAR order with at most two rows per SID and per STAR among the first ten, and every survivor is returned (Find Route shows the first ten of the routes only navdata offers until Show all is pressed). `PreferredRouteSource` (name `preferred`) offers the FAA's published preferred routes: on the first query it downloads `PFR_BASE.csv` from the current cycle's `https://nfdc.faa.gov/webContent/28DaySub/extra/{dd_MMM_yyyy}_PFR_CSV.zip` and caches it as `<cycleId>.csv` under `YaatPaths` `cache/prefroutes`, one file per AIRAC cycle (`AiracCycle`). When the download fails, a file cached for one of the two previous cycles is served with a failure message; with none, the source answers no routes and gives the reason the download failed; an unreadable file is reported and deleted. Whatever a cycle's load gave is kept for the life of the source. A row answers only its own origin-to-destination pair (never the reverse), matched by the FAA airport id the navdata gives each query airport; an airport with no FAA id gets no routes and no failure. A tower en route (TEC) row is offered to an aircraft of a known type only when the row's altitude or aircraft text admits its class; the class letters come from the type's cruise speed (a jet J; a turboprop at 190 kt or more M then P; a piston or helicopter at 190 kt or more P alone; any other non-jet Q alone), and the filed cruise altitude of a class code follows the same letters. A route text on several rows is offered once with the first admitted row's notes in `FoundRoute.Preferred` (`PreferredRouteInfo`), which `RouteFinder` keeps when it merges duplicates. `RouteHistorySource` (name `history`) offers routes observed in live SWIM traffic, served by yaat-server's `api/route-history` endpoint (Find Route asks it with the room's bearer token while connected, and reports "history failed" when not). `RouteHistoryIndex` is the store both sides share: it keeps per-day buckets and trims the oldest day first, by age (a day exactly at the window edge stays) and by byte budget (the newest day always stays). Privacy: only the airline prefix (three letters, when the callsign matches `^[A-Z]{3}[0-9]`) and the aircraft type are kept, so a full callsign is never stored or served; the most-flown pair rides in `FoundRoute.Observed` (`ObservedRouteSample`), which `RouteFinder` keeps when it merges duplicates. `RoutePointResolver` and `RouteLibrary` are not sources: they turn a composed route's points (fix, FRD or raw coordinate) into positions and the nav-path text the loader reads, and keep saved routes per user. Tests: `tests/Yaat.Sim.Tests/Authoring/Routes/`, on a recorded csko reply in `TestData/Csko/`, a real extract of the FAA file in `TestData/PreferredRoutes/` and the committed navdata for `navdata`. The file's formats and URLs are in [`research/faa-preferred-routes.md`](research/faa-preferred-routes.md).

**Find Route and the filed cruise altitude.** The aircraft editor's Route line has a Find route… button that opens a flyout (`RouteFinderView`, over `RouteFinderViewModel`) for the selected aircraft.

The query is the flight plan's departure and destination (read-only), the start runway of a runway start, the filed type's equipment suffix, the callsign's airline prefix and the type, each editable and searched again with Search.

`ScenarioBrowserServices.RouteFinding` (`RouteFindingServices`, required) supplies the sources: csko, navdata and the preferred routes, then the route history, whose endpoint is the main window's server and access token (none when not connected, which the history reports as its failure). One pill per source shows its route count or that it failed.

The chosen route's cruise altitude is previewed from `FiledCruiseAltitude.Pick` (the preferred route's published altitude when usable for the type, else the 7110.65 TBL 4-5-1 direction-of-flight altitude nearest the type's usual cruise, capped on a short trip at 150 ft per NM and floored at the lowest direction altitude 3,000 ft above the higher field; null for the same airport or an unknown type).

Apply is one undo step, "Apply found route": the route is replaced, the cruise altitude is written only when the plan's is empty, and the callsign and type of the route's observed sample only when "Also apply callsign and type" is checked; it writes to the aircraft the flyout opened for and to no other. Tests: `RouteFinderViewModelTests`, `RouteFinderFlyoutTests`, `FiledCruiseAltitudeTests`.
