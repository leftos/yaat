# Server Rooms, Tick Orchestration & the YAAT Hub Seam

> Read this before touching the hosted tick loop, `RoomEngine`, `TickProcessor`, `AircraftChangeTracker`, the `TrainingRoom*` types, `TrainingHub`, or the scenario load's prepare/commit path and the room's resource pin. It documents the yaat-server side of the `/hubs/training` (JSON) link: the one hosted loop that drives every room, how a scenario load runs beside it, the `RoomEngine` command-routing chain, room isolation, and the per-aircraft delta engine.
>
> The wire shape itself — the DTO pairs, the hub-method/broadcast catalogs, the scenario-load progress contract, the three JSON source-gen contexts, and the canonical add-a-field checklist — lives in [training-hub-contract.md](training-hub-contract.md).
>
> For the per-aircraft physics step order inside `Yaat.Sim` see [tick-loop.md](tick-loop.md); for one command's journey through the parser and dispatcher see [command-pipeline.md](command-pipeline.md); for the parallel CRC (MessagePack) path see [crc-display-state.md](crc-display-state.md).
>
> All file paths below are in the yaat-server repo (`../yaat-server/src/Yaat.Server`) unless noted.

## Scope

```
RoomTickLoopService   one PeriodicTimer @ 1 Hz, drives every room
        │  per room (if running):
        ▼
RoomEngine.AdvanceLiveSecond ×SimRate  =  SimulationEngine.RunSecond(LiveRoomHost)   (the spine — docs/tick-loop.md)
        │  after the ALL-ROOMS loop:
        ▼
AircraftChangeTracker.DetectChanges  →  Broadcast{Training,Admin,Crc}Updates
```

`RoomEngine` is the per-room facade for everything else: commands, scenario lifecycle, recording, broadcast. The hub
(`TrainingHub`) is a thin RPC surface that resolves a connection to a `RoomEngine` and delegates.

## The hosted tick loop — `Simulation/RoomTickLoopService.cs`

One `IHostedService` owns a single `PeriodicTimer(TimeSpan.FromSeconds(1))` (`:44`) — **one loop for all rooms**, not one
per room. Each wall-clock tick (`RunTickLoop`, `:92`):

1. Snapshots all rooms (`_rooms.GetAllRooms()`, `:100`) and stamps each room's continuous-pause clock via
   `UpdatePausedSince` (`:106`).
2. For each room with a running scenario (skips paused / no-scenario / no-engine, `:109`):
   - `simSeconds = Math.Max(1, (int)scenario.SimRate)`.
   - For each sim-second: `room.Engine.AdvanceLiveSecond()` — the whole spine (`SimulationEngine.RunSecond`, see
     [tick-loop.md](tick-loop.md)) under the room's `LiveRoomHost`: the clock increment, playback pre-tick actions,
     pre-physics, **`SimulationEngine.PhysicsSubTickRate` = 4** physics sub-ticks of 0.25 s, the post-physics list, and the
     host's end-of-second bookkeeping — the weather-timeline advance, `EnsureLiveMetarIssuer` + METAR issuance
     (broadcast only when a station re-issues), and playback post-tick actions (position-history sampling is a sim
     step, `AircraftState.PositionHistorySampleSeconds` / `PositionHistoryCapacity`). The headless soak host
     (`Simulation/Headless/HeadlessRoom`) and the test harness call the same method, so every live-kind run evolves the
     same way; reconstruction runs the same spine under a `ReconstructionHost`.
   - **Controller AI around each second:** `AdvanceLiveSecond` first calls `EnsureControllerAi`, which builds or drops the room's AI service and publishes its staffing ([controller-ai.md](controller-ai.md), Running in a room), and `ProcessRoomSecond` then awaits `RoomEngine.DispatchPendingAiCommandsAsync` under the tick gate, so an AI command is stamped with the second it was issued in at any sim rate.

     `RoomTickLoopService.AdvanceSecondAsync` then awaits `RoomEngine.ReportAiAnomaliesAsync`; a controller-AI rule that throws costs the room only that second's AI commands, the brains' memory and the coordination bus ([controller-ai.md](controller-ai.md), Problems the AI notices).
   - **Ends with one `BroadcastSimState(room)` per processed wall-tick** (after the sim-second loop, in
     `ProcessRoomSecond`) so the client's elapsed clock stays live — the timeline label/scrubber and the base for
     the relative +15/−15 skips. The end-of-tape branch sets the paused state first, so that final tick's broadcast
     carries `IsPaused = true`. (Issue #209: previously elapsed only reached clients on pause/unpause/rewind/end.)
3. After the loop budget check (`TickBudgetMs = 800`, logs a warning if exceeded, `:181`).
4. **After the all-rooms loop**: `await DetectChangesAsync(allRooms, ct)` (`:138`) then `await BroadcastUpdates(allRooms)` (`:139`), which fans out to training clients, admins, and CRC (`:242`), then `PushLineNumberChangesAsync`: for each room with a scenario and a STARS line-number change waiting (`StarsLineNumberAssigner.HasChangedCallsigns`) it takes the tick gate and calls `RoomEngine.PushLineNumberChanges`, which re-sends the training hub's `CoordinationListsChanged` when a changed callsign is on a coordination list, so a number the CRC pass just assigned reaches YAAT in the same tick.

   `DetectChangesAsync` takes each room's tick gate around that room's snapshot and diff, as a separate acquisition from `ProcessRoomSecond`'s (so the tick budget does not time it and a paused room still gets its detection pass): a hub-side `ChangeTracker.Remove`/`Clear`, which runs under the gate, can then never land mid-pass and have the pass re-add the removed aircraft (pin: `ChangeDetectionTests.DetectChangesPass_WhileTheRoomGateIsHeld_WaitsForIt`).

   The broadcast stays outside the gate. `DetectChangesAsync` also runs `AtpaEvaluator.EvaluateRoom` per un-suppressed room — one `AtpaProcessor.Process` per wall-tick cached on `TrainingRoom.AtpaResults` for both the CRC pass and the signature-guarded `AtpaResultsChanged` training push (`TrainingRoom.LastBroadcastAtpaSignature`).
5. Every minute (`PausedRetirementSweepInterval`, `:34`) runs `ScenarioLifecycleService.RetirePausedRoomsAsync` (`:196`) to evict rooms left paused past the threshold, skipping a room whose scenario load holds its load flag until the next sweep.

### Cadence gotcha: double cadence

Physics advances `SimRate` **sim-seconds per wall-clock tick** (`ElapsedSeconds += 1.0` inside the inner loop), but
`DetectChanges` + `BroadcastUpdates` run **once per wall-clock tick, after the all-rooms loop**. At `SimRate > 1`,
multiple sim-seconds elapse between broadcasts. Reading the tick body as "broadcast every sim-second" is wrong — that is
why broadcasts are deltas, and why a timing/rate feature must not assume one broadcast per sim-second. [tick-loop.md]
(tick-loop.md) covers the in-`Yaat.Sim` step order; the server adds the room loop and the post-loop broadcast on top.

### Threading gotcha: one thread, no blocking I/O

`RunTickLoop` iterates **all rooms on one thread inside one stopwatch**, so one room's slow lookup delays every room and
surfaces as a `TickBudgetMs` overrun. Nothing reachable from `TickPhysics` — phases, handlers, the `Ground.Layout`
fallback — may block on the network. The layout path is built around that constraint:

- A scenario load, a live-session start and a recording load fetch nothing under the room's tick gate: their prepare runs with no gate held, and the gate is taken once, for the CPU-only commit (see **Scenario load: prepare, commit and the load flag** below).

  The tick loop's `room.EnterTickGateAsync` therefore never waits on vNAS, and every room, the loading one included, keeps ticking through the fetches. The loop waits only for the commit's `PopulateRoom` and result build; the `populate` step's duration log says how long that was.
- **A CRC client's socket is never waited on from the tick loop or under a room gate.** `CrcClientState.SendAsync` and `CrcClientManager.BroadcastAsync` only enqueue on that client's `CrcSendQueue` and return a completed task; one drain per client is the socket's only writer. A client that stops reading is dropped (socket aborted) once its oldest unsent message is 10 s old, its queue passes 32 MiB or a send runs past 30 s, so the post-loop broadcasts and every room keep their cadence. A reply built under the room gate is queued inside it, so it precedes any later tick's delta. See [crc-display-state.md](crc-display-state.md).
- `AirportLayoutDownloader` negative-caches a confirmed origin 404 for `NotFoundTtl` (6 h). `HttpFileCache.GetOrRefreshAsync`
  returns `HttpCacheResult(Content, NotFound, RefreshFailed)`, and only a genuine 404 latches — a network failure or timeout retries.
- `AirportGroundDataService` serves an expired entry (`CacheTtl`, 30 min) stale while a background refetch re-parses it; the tick thread never waits on the TTL refresh. Every fetch of one airport — `PrefetchAsync`, a `GetLayout` miss, the TTL refresh — shares one in-flight task, re-checked under the lock, so an airport is never fetched twice at once. The entry also holds the airport's tower-cab videomap text (fetched through `TowerCabMapDownloader`, passed to the parse in `LayoutInputs`); a change to either the GeoJSON or the videomap re-parses, a prefetch naming a different videomap source fetches again, and a videomap fetch that fails with no cached copy logs a warning, builds the layout without it and retries after 5 minutes. A recording or checkpoint replay never refetches it.

  `PrefetchAsync` returns a `LayoutFetchOutcome` (`Loaded`, `LoadedFromStaleCopy` with the cached copy's last-changed time, `NoMap`, `Unreachable`, `Unparseable`); an `Unreachable` entry is retried by the next prefetch.

  A refresh that ends `Unreachable` (a throw included) or `Unparseable` while a layout is held keeps that layout and its source GeoJSON, reporting it as `LoadedFromStaleCopy` with the held copy's fetch time and the failure as its `StaleReason` (so the load report counts it as a cached copy, and it refreshes on the next `CacheTtl` expiry like a disk stale copy) and logging "keeping the held layout".

  This is the rule `ArtccConfigService` follows for a held config; a `NoMap` (vNAS answered 404, nothing on disk) still replaces it.

  A refetch whose GeoJSON is ordinal-equal to the cached copy keeps the already-parsed layout instance (rooms pin it; nothing mutates a layout) and is answered before the parse gate, renewing only the fetch time. A `GetLayout` miss on the service itself still fetches blocking and logs a warning naming the airport and the thread ("was not prefetched" or "is still being prefetched"), but no room reaches it after its load: the room's pin answers for the sim (see [The resource pin](#the-resource-pin)).
- `ArtccConfigService.EnsureLoadedAsync` shares one in-flight load per ARTCC (a second caller for a cold ARTCC waits for the config instead of returning before it exists) over a `ConcurrentDictionary`, and returns an `ArtccFetchOutcome` (`Loaded`, `LoadedFromStaleCopy` with `CachedCopyUtc` and a `StaleReason` — `Unreachable` or `RemovedFromVnas` for an HTTP 404 — `NotFound`, `Unreachable`, `Unparseable`, plus the neighbour centres left with no ERAM letter).

  ARTCC ids are case-insensitive: the id is upper-cased once on entry (URL, cache file `artcc-ZOA.json`, outcome), and the scenario loader upper-cases a scenario's `artccId`.

  Only a cold ARTCC waits.

  With a config held, the configs are stale-while-revalidate like the airport layouts: past `ConfigTtl` the call returns the last good outcome at once and starts one shared background refresh.

  A refresh that throws keeps the held config and lets the next call retry, one that ends `Unreachable` keeps the held config and is reused for `UnreachableRetryBackoff` (2 min, from the load's start) before the next call refreshes again (a cold ARTCC still retries at once), any other outcome is kept for `ConfigTtl`, and the held config is replaced only by a successful load.
- Prepare fetches every airport the scenario JSON names (`ScenarioResourceManifest.AirportIds`: presets and VFR generator targets included) into the shared cache before the loader runs, so the loader's `GetLayout` calls are dictionary hits. A recording or checkpoint load skips each airport its archive settles (a bundled layout or a missing-map airport), which it pins from the archive instead.

  The manifest also names the runway airports of the scenario's arrival and overflight generators, so every airport the load itself reads is prefetched and pinned; the commit does no per-aircraft layout warm-up.
- `NavigationDatabase.GetSid/GetStar/GetApproach` do not walk the supplementary prior-cycle CIFP chain for an airport whose
  current cycle lists no procedures of that kind (that chain models version drift; a procedure-less field would otherwise pay
  a burst of full file scans per probed route token). The chain still walks when no current cycle is loaded.

The ground-data service caches null entries on purpose: the per-sub-tick `aircraft.Ground.Layout ?? ResolveGroundLayout(aircraft)` fallback then costs a dictionary hit, and it is also the self-heal path once a background fetch lands.

The sim never fetches a layout mid-session. An airport the scenario JSON never names (a typed `ADD` or `DEST`, a CRC-filed `DA`/`VP`, an approach clearance to a field no flight plan names) has no layout: the room's pin answers "no layout" at once, so the field has runways only, and a rewind reads the same answer. The ground view hub read turns that into a runways-only `GroundLayoutDto` built from navdata (display only), and answers null only for an airport navdata does not know.

## Scenario load: prepare, commit and the load flag

A scenario load is two halves (`Simulation/ScenarioLifecycleService.cs`), composed by `RoomEngine`:

- **Prepare** (`PrepareScenarioAsync`; `PrepareScenarioWithFreshSeedAsync` draws a random seed and takes the room clock's instant as the session start) touches no room and holds no gate. It reads the JSON into a `ScenarioResourceManifest` and fails there, before anything is fetched, when the JSON cannot be read, so the room keeps running what it had.

  Then it fetches the manifest's ARTCC configs (`ArtccConfigService.EnsureLoadedAsync`) and, once those are in, its airport layouts (`AirportGroundDataService.PrefetchAsync`, handed each airport's tower-cab videomap source from `ResolveTowerCabMap`, which reads the loaded configs), every item within a group at once; the GeoJSON parses of one load go one airport at a time through a per-load `SemaphoreSlim` parse gate, since they are CPU work on the thread pool the tick loop also runs on, while the downloads overlap.

  Once the layouts are in it pins them (`PinnedAirportGroundData.FromBundle`; a scenario load has no archive, so the bundle is empty unless it carries layout overrides, below), warms the CIFP SID/STAR/approach tables of the manifest's airports and runs `ScenarioLoader.Load` on a fresh `SimulationEngine`.

  The engine keeps its push plans in the room's `TrainingRoom.PushPlans` (a `PushPlanStore` passed to `PrepareScenarioAsync` and every engine the room builds), and the load plans the push-back stand of every jet and turboprop the scenario parks, delayed aircraft included, into it (`PlanPushBackStands`, in parallel on half the cores) so AI Ground's push rule reads a plan rather than making one on the tick.

  A reload on the same pinned layouts finds the stands already stored and plans nothing; one stand's failure is logged and skipped.

  It returns a `PreparedScenario`: the engine and loader result, the seed and session start, the room's resource pin (below), the fetch outcomes and the step reporter.
- **Commit** (`CommitPreparedScenario`) runs under the room's tick gate and is CPU only.

  It first checks the room is still the registered room of its id; one retired or force-closed during the prepare is left alone and the load fails with `The room was closed while the scenario loaded.` Otherwise it unloads the current scenario, stores the pin on the room, runs `PopulateRoom` (positions, beacon banks, strip bays, TDLS and coordination from the pinned configs), records the seeded session settings, sends the CRC broadcasts, re-applies the room's weather and builds the result.

  An exception after the unload fails the load at the `populate` step and leaves the room empty; it does not propagate.

The RNG streams draw in one fixed order (the loader on the fresh engine's `World.Rng`, then `PopulateRoom`'s draws), and the session start is read once when prepare begins and carried to the commit, so (scenario, seed, session start) reproduces a load; only the wall-clock moment of the draws depends on the fetches.

`RoomEngine.LoadScenarioAsync` / `LoadScenarioSeededAsync` / `StartLiveSessionAsync` compose the halves with no gate and no load flag, for a caller that owns the room outright (tests, the headless soak) or already holds the gate.

The hub goes through `LoadScenarioGuardedAsync` and `StartLiveSessionGuardedAsync`, which run the prepare, then take `Room.GuardAsync` for the commit alone, then run the hub's `afterCommit` (the `ScenarioLoaded` broadcast; for a live session also `SessionSettingsChanged`) after the gate is released and before the flag is.

A live session's prepare also checks the feed, the requested ARTCC's config (required: without it the `artcc` step fails), the position and the airport, and its gated section adds the live-traffic enable, ceiling, filter, `Resume` and the optional seek.

**The load flag.** `TrainingRoom.TryBeginLoad(initials, out holder)` is an `Interlocked` compare-exchange on `LoadingBy`; `EndLoad` releases it. `RoomEngine.RunUnderLoadFlagAsync` claims it before the prepare and releases it in a `finally` after `afterCommit`, broadcasting `RoomLoadingChanged` with the initials on the claim and null on the release.

While it is held, a second load is refused at once (`TrainingRoom.AlreadyLoadingRefusal`), and unload, confirm-unload, restart, both rewinds, `LoadRecording` and `CloseRoom` are refused with `TrainingRoom.LoadInProgressRefusal`, checked before the hub waits on the tick gate and again inside it.

This is what keeps anything from swapping the scenario between prepare and commit. `ScenarioLifecycleService.RetirePausedRoomsAsync` skips a room whose flag is held, and the commit's registration check covers an admin force-close or the abandoned-room timer. The texts and the wire side are in [training-hub-contract.md](training-hub-contract.md#scenario-load-progress).

**Progress.** A `ScenarioLoadReporter` (`Simulation/ScenarioLoadReporter.cs`, carried on `ScenarioLoadRequest` and `PreparedScenario`; `ScenarioLoadSteps` holds its ids, labels and texts) keeps the load's step table under a lock, since the ARTCC and layout fetches report from concurrent continuations, and hands each change to a sink the hub builds from `Clients.Caller`; a failed send is logged and never fails the load.

`ScenarioLoadReporter.None()` serves the unguarded, recording, restore and rewind paths. `RunUnderLoadFlagAsync` catches any exception from prepare or commit, fails the step the load had reached and completes the table, so the loader's last event always has `IsComplete`. Each step logs `Scenario load {LoadId} step {Id}: {State} in {ms} ms`.

### The resource pin

A room's **resource pin** (`Simulation/RoomResourcePin.cs`, `TrainingRoom.ResourcePin`) holds the ARTCC configs (the scenario's own, each neighbour its ATC roster names, and each geographic neighbour center the own config lists in `NeighboringFacilityIds`, taken from `ArtccConfigService.GetNeighborConfig`, which keeps the parsed config of a center read for its ERAM letter) and the airport layouts its load used. The tower facilities across those configs make the room's towered airport set (`SimScenarioState.ToweredAirports`, sent as `ToweredAirports` on the room-state, load, scenario-loaded and rewind/recording-load payloads, recorded in the archive). Prepare builds it after the fetches (`RoomResourcePin.Create`, an ARTCC whose config did not load is left out); the commit stores it before `PopulateRoom`; an unload clears it.

Layouts live in a `PinnedAirportGroundData` over the live service, keyed by FAA code (`KOAK` and `OAK` share one entry) and read from the live cache once per entry (`AirportGroundDataService.GetLayoutAndSource`), so a layout and its GeoJSON never come from different map versions.

A pin seeded from an archive (`PinnedAirportGroundData.FromBundle`, given the `BundledAirportLayouts` a recording or checkpoint holds) starts with the bundled layouts, each paired with its bundled GeoJSON (a null source when the archive has none), and with the archive's missing-map airports pinned with no layout; only the scenario's other airports are read from the live service.

An archive whose `LayoutFormatVersion` is not `RecordingArchive.CurrentLayoutFormatVersion` has its layouts left unread, and those airports are pinned live, except its layout overrides (below); its missing-map airports are kept.

Seeding logs at Information, once per airport: a scenario airport the archive does not bundle (`not bundled in the recording`/`checkpoint`), one whose bundled layout is in an older or newer layout format, and a bundled airport whose live map the service already holds and which differs from the bundled source, is gone, or failed to fetch (`replaying the recorded layout; ...`).

The comparison reads only an entry the live cache already holds and never fetches one. A load from no archive logs none of these.

The pin is sealed once seeded, at scenario load (`PinnedAirportGroundData.Capture`) or from an archive (`FromBundle`, which seeds its bundled layouts first). A read of an airport it does not hold answers "no layout" at once, logs once per airport, and never joins the pin, so the pinned set (and what a checkpoint, export or recording bundles) is the load's alone.

  A room with no pin answers no layout to the hub's ground view read and to the scenario export; neither falls back to the live ground-data service, and `TrainingHub` takes no `IAirportGroundData`. A config miss never joins the pin either. A vNAS refresh swaps the live cache's entry for a new object and the pin keeps the old one, so a vNAS correction reaches the room at its next scenario load.

Readers of the pin:

- `ReloadOnRoomSettingsAsync` (warm restart, session restore: starts on the room's session settings) / `ReloadTapeForRewindAsync` (rewind, seek, rewind-from-snapshot) / `ReloadForRewind` (the export and migration reconstruction, `RoomEngine.CreateTempReplayEngine`, handed the live room's pin): the last two take the tape and start on its t≤0 settings. All three rebuild the loader and engine on the pin and never wait on vNAS. A room with no pin (restored from a checkpoint that saved no ARTCC config and no layouts) first loads the scenario's configs and layouts into the live caches, then pins those and logs it.
- The ground-layout hub endpoint (`RoomEngine.GetAirportGroundLayout`), `ExportRoomAsScenario`, the recording export's ARTCC config and layout bundle, the headless soak room's bundle (`HeadlessRoom.GroundData`) and the checkpoint's configs and layouts. The training DTO's per-room config reads (`DtoConverter.ToTrainingDto` over `SimScenarioState.ArtccConfig`: the ERAM Field E handoff and recent-handoff labels, the ground view / aircraft list fix, the student owner symbol, the auto scratchpad 1) read the pin too, null with none; `TrainingBroadcastService` holds no `ArtccConfigService`. Every other runtime `ArtccConfigService` reader (CRC handlers, position lookups, the facility tree) stays on the live caches.

The two archive kinds bundle the pin's airports through one writer path, `RecordingLayoutBundler.WritePinnedLayouts` over `ILayoutBundleWriter` (`RecordingArchiveWriter`, `RoomCheckpointArchiveWriter`): every pinned layout, referenced by an aircraft or not, its source GeoJSON, and the FAA codes pinned with no map. A room with no pin bundles no layouts, and the recording export logs it.

**Recording loads** (`RoomEngine.LoadRecordingGuardedAsync` / `LoadRecordingArchiveGuardedAsync`) are the one path besides a scenario load that replaces the pin. They claim the load flag, fetch their scenario's resources off the tick gate (`ScenarioLifecycleService.PrepareResourcesAsync`, no progress events), then under the gate check the room is still registered, clear it, set the new pin and reload (`ReloadRecording`); the `RecordingLoaded` broadcast goes out before the flag is released.

`ReloadRecording` is handed the tape, so the scenario starts on the tape's t≤0 session settings before any preset dispatches.

A commit that throws after the clear leaves the room empty the way an unload does (`ClearRoomScenarioState`, then `ResyncEngineStateAsync`), and the hub sends `ScenarioUnloaded`.

`ResyncEngineStateAsync` re-pushes what a reconstruction's suppressed broadcasts left stale, among it the ASDE-X hold bars (`ResyncAsdexHoldBarsAsync`: every facility's whole set with the rebuilt statuses, the abandoned run's lit bars set Suppressed), the hub's `CoordinationListsChanged` set and the hub's `EramCrrGroupsChanged` list (the rebuilt engine's whole list), and `WeatherChanged` (the weather at the target, or the no-weather state; `RestoreRewindStart` first mirrors `Room.Weather` and `WeatherSourceJson` from the rebuilt world, so a later restart re-applies it and session persistence saves it; a rewind to before any weather clears both and `MetarReissuanceEnabled`), and `ClearRoomScenarioState` sends the engine's lit hold bars Suppressed before it drops the engine. The NEXRAD picture is not part of this resync: a rewind and a recording load re-send it to both feeds through `RoomEngine.BroadcastNexradForWeather` once suppression lifts. The v1 recording migration (`RecordingManager.MigrateToV2Async`, run by `tools/Yaat.RecordingUpgrader`) replays a v1 recording on its own scenario's freshly fetched resources, never the calling room's pin.

An archive load (`LoadRecordingArchiveGuardedAsync`, and the unguarded `LoadRecordingArchiveAsync`) reads the archive's bundled layouts first, before the prepare and off the gate (`BundledAirportLayouts.FromRecording`, each airport by the manifest's own ID spelling), and hands them to `PrepareResourcesAsync`.

The layout prefetch skips the airports the archive settles, and the pin is seeded from them (`FromBundle`), so the replay runs on the graph its snapshots were taken on even after vNAS changes a map.

A `SessionRecording` load (`LoadRecordingGuardedAsync`) carries no layouts and pins the live ones (`BundledAirportLayouts.None`).

**Layout override pins.** A scenario load that names uploaded overrides (`TrainingRoom.TakePendingLayoutOverrides`; see [training-hub-contract.md](training-hub-contract.md#layout-override-uploads)) carries them as `BundledAirportLayouts.ForOverrides`. Before the prefetch, each is parsed as its vNAS map would be, sidecars and tower-cab videomap included (`AirportGroundDataService.BuildOverrideAsync`), and marked (`LocalLayoutOverrides`).

The shared layout cache is neither read nor written, the airport's vNAS map is not fetched, and one that does not parse fails the load at the layouts step.

The mark is what the shipped push-target seed, the ground view badge and the archive manifests' `OverrideLayoutAirportIds` read; `GroundLayoutSerializer` keeps it through a recording or checkpoint.

An archive in another layout format carries its listed overrides on `BundledAirportLayouts.Overrides`, and the load parses them again from the bundled GeoJSON. A recording whose override no longer parses fails its load; a checkpoint restore logs a warning and restores that airport on the live map. A re-parse under a changed format may renumber nodes.

**Checkpoints.** A planned-restart checkpoint saves every pinned config (`artcc-configs.json.br`, version 2 on) and every pinned airport (`layouts/`, `airport-geojson/` and the manifest's `MissingLayoutAirportIds`, checkpoint version 3).

Restore warms the live ARTCC caches (the position registry and the CRC broadcasts read them there), pins the archived configs, filling any manifest ARTCC the archive lacks from the live cache (`RoomResourcePin.FromArchive`; a version 1 checkpoint saved the scenario's own config alone), and seeds the layouts from the archive (`RoomCheckpointArchive.ReadAirportLayouts`, then `FromBundle`), fetching only the airports it lacks, before `ReloadForRewindAsync`.

A version 2 checkpoint saved no layouts and restores on the live ones, with an Information line saying so. See [session-persistence.md](session-persistence.md).

**Per-scenario answers and active runways.** The room keeps its per-scenario answers in `TrainingRoom.ScenarioAnswers` (`ScenarioAnswers`, keyed by the normalized scenario id): the active runways (`FindActiveRunways` / `CarryActiveRunways`) and the lowest position the solo student works (`FindLowestWorkedLevel` / `CarryLowestWorkedLevel`).

A reload of the same scenario starts on them. A load of the scenario already answered keeps its entries, any other load or an unload drops them (`KeepOnlyFor`, `Clear`).

The active-runways entry is the load prompt's answer or the last live `ARWY` (`RoomHost.OnActiveRunwaysChanged`, which carries `ActiveRunwaysWithoutTriggers`, so one airport's typed `ARWY` never carries another airport's triggered runways; a replayed `ARWY` is not carried). An entry is an answer, so `NONE` is an empty list and an unanswered scenario has none. The lowest-worked entry is set by `SetStudentLowestWorkedLevel` (`SimControlService.SetStudentLowestWorkedLevel`, from the prompt's OK or the flyout row) and seeded into the scenario by `StudentLowestWorkedSeeding` (entry, else the sidecar's `studentLowestPosition`, else the student's own level).

A fresh load, solo or not, seeds the active runways per airport from the first source that names the airport: the carried answer for the scenario, else the sidecar's `activeRunways` (an entry wins even when it is `NONE`), else the scenario's `ARWY` initialization triggers at time 0 (`ScenarioArwyTriggers.AtStart`; an `ARWY {airport} NONE` trigger names none, and a trigger at a later time is not read), else the room's implied default (`ImpliedActiveRunways.RoomDefault`); `ScenarioArwyTriggers.StartingRunways` holds that order. A recording or checkpoint that stored no starting runways keeps the sidecar, else the implied default, without reading the triggers, so it replays as recorded. The setup prompt's active-runways section is asked only when the scenario has no sidecar runways, no carried answer and the time-0 triggers do not cover the primary airport and every airport the prompt would offer (`ScenarioArwyTriggers.CoversPrompt`, all or nothing); when it is asked, the prefill shows each trigger-set airport's runways as the trigger wrote them (`ScenarioArwyTriggers.PromptPrefill`).

It is recorded as a `StudentLowestWorkedLevel` setting change and lives on `SimScenarioState`, not `RoomSessionSettings`. Adding another per-scenario answer means a `ScenarioAnswers` entry, its `KeepOnlyFor`/`Clear` handling, the checkpoint manifest field and the prompt section.

`SimScenarioState.InitialActiveRunways` is what the session started on, kept like the RNG seed. `ScenarioLifecycleService.Reload` seeds the runways by `ReloadKind`: `Restart` starts on the list in use when it was asked for without what a timed `ARWY` trigger set (`SimScenarioState.ActiveRunwaysWithoutTriggers`: the starting runways and every typed `ARWY` since, a rewind's included), so the triggers fire again at their times, never on the answer in `ScenarioAnswers` (the restart passes it as the `ReloadStart`'s value; `ScenarioRestartedDto.ActiveRunways` carries the restarted session's list). The broadcast and the clients' list stay on `ActiveRunways`, and a snapshot writes `ScenarioSnapshotDto.ActiveRunwaysWithoutTriggers` only while the two differ; `Rewind`, `RecordingLoad` and `CheckpointRestore` start on the `InitialActiveRunways` the `ReloadStart` carries (`ReloadStart`, built by `ReloadStart.Of(scenario)` for a live one). A load reads the `ScenarioAnswers` entry first. With no value (no answer on a load, or a recording or checkpoint that stored no start value) the scenario's sidecar seeds them, else `ImpliedActiveRunways.RoomDefault`.

The session's turn model (`SimScenarioState.TurnModel`, [flight-physics.md](flight-physics.md#heading-integration-updateheading)) is a `ReloadStart` field too (`ReloadStart(RngSeed, SessionStartUtc, InitialActiveRunways, InitialWeatherJson, TurnModel)` with the `RadioCollisions` and `BeaconAllocation` members). A fresh live load (`ScenarioLifecycleService`, the seeded load) sets `Ramp` and turns radio collisions on, and every reload keeps the session's own collision switch; a restart and a rewind carry the scenario's own value (`ReloadStart.Of`), a recording load the recording's first snapshot's (`RecordingArchive.ReadInitialTurnModel`, `SessionRecording.TurnModel`), and a v1 recording `Instant`. A checkpoint restore starts on `Instant` and the final snapshot it restores sets the checkpoint session's own value before any tick runs, so an old checkpoint stays `Instant`.

How the session gives out beacon codes (`SimScenarioState.BeaconAllocation`) travels the same way. A fresh live load sets `Banked`, at random from the banks of the student's facility; a restart and a rewind keep the scenario's own; a recording load takes the recording's first snapshot's (`RecordingArchive.ReadInitialBeaconAllocation`).

A v1 recording, and one or a checkpoint that predates the switch, stays `Sequential`. `ScenarioLifecycleService.PopulateRoom` sets the pool up through `SimulationEngine.ConfigureBeaconCodes`; the server holds no bank logic.

On a fresh scenario load (never a recording load, rewind or restore) the sidecar's scenario parts are merged into the scenario JSON first (`ScenarioSidecarMerge`, in `PrepareScenarioAsync`'s resource preparation), so the manifest, the room's stored and recorded JSON and the checkpoint all hold the merged text and nothing re-merges; the merge's warnings join the load's sidecar warnings. The sidecar is looked up per load (`PrepareResourcesAsync` returns it in `PreparedResources.Sidecar`; a session restore uses `FindScenarioSidecar`) unless the hub load carries one (`ScenarioLoadRequest.CarriedSidecarJson`, Test in Room, read through `FindSidecar` and `ScenarioSidecarLoader.ReadText`): it replaces the bundled lookup, `{}` merges nothing, and a text that does not parse fails the read step with "The Test in Room sidecar does not parse: {warnings}" rather than falling back; a restart or rewind reuses it through `ActiveScenarioSidecar`; a session restore keeps the bundled lookup, and so does a recording load unless the recording stored a sidecar (`scenario-sidecar.json.br`): `ScenarioLifecycleService.WithRecordingSidecar` swaps it in before the room is cleared, `RecordingManager.LoadRecordingAsync` / `LoadRecordingArchiveAsync` return the applied `PreparedResources`, the room carries the text on (`CarriedSidecarJson`), the terminal shows no sidecar warnings for it (logged instead), and a text that does not parse (or an entry that does not decompress) fails the load with "The recording of '{name}' cannot load: …", the room unchanged. The sidecar is kept on `TrainingRoom.ActiveScenarioSidecar` for the reloads and the export reconstruction. A load reports only its own ARTCC's sidecar warnings (`ScenarioSidecarLoadResult.WarningsFor`); every other ARTCC's (`WarningsOutside`) are logged once per process.

A fresh load also staffs the controller AI when the server's setting names a role (`ScenarioLifecycleService.AiStaffedRoles`): the primary airport's first position of each role, seeded from the scenario's RNG seed and recorded at t=0 as the `ControllerAi` setting change. A live-traffic session is not staffed, and an airport with no such position logs a warning.

`TickProcessor.BroadcastActiveRunwaysIfChanged` compares the room's list with `TrainingRoom.LastBroadcastActiveRunways` and sends `ActiveRunwaysChanged` on change; it runs in the per-second `PerSecondBroadcasts` step and after a load, restart, rewind or recording load lands.

## `RoomEngine` — the per-room facade (`Simulation/RoomEngine.cs`)

One `RoomEngine` per room. It **owns** its `TrainingRoom` (`Room`, `:66`) and `RecordingManager` (`Recording`, `:64`,
set by `RoomEngineFactory` right after construction) and exposes `World` (`:67`, delegates to the room's world) and
`FindAircraft` (`:786`). Everything else is a **shared stateless singleton** injected via the primary constructor
(`:27`-`41`): `TickProcessor`, `SimControlService`,
`ScenarioLifecycleService`, the broadcasters, and the ARTCC/ground data services. Per-room state lives on the
`TrainingRoom`, never on the singletons.

`BeginRoomScope()` opens a logging scope tagged with the room id so every log line within a hub call carries `[roomId]`. `CreateTempReplayEngine(scenario, start, pin, sidecar)` builds a throwaway engine on a synthetic room with `IsBroadcastSuppressed = true` for snapshot generation / replay, so it never leaks state to real clients; the synthetic room runs on the resource pin it is handed (the exporting room's, or the one a migrated recording's own prepare fetched), and starts from the `ReloadStart` and sidecar it is handed.

### `SendCommandAsync` — policy, the router, the echo

After the scenario null-guard, the `** ` force-override prefix and assignment enforcement, the command goes to the
engine's `ActionRouter` with the room's `LiveRoomHost` answering (`IssueLive`): every verb — aviation, track,
coordination, strip, TDLS, spawn, flight plan, the clock — is one `ArmTable` row, the same row a Sim replay and a
server reconstruction run, and the router records the text with its verdict, accepted or not. A command typed while
the room plays a tape back takes control first (`RecordingManager.TakeControl`: the tape is cut at the current second
and the room returns to its own run kind), so the router records it and the host answers it as a fresh action.
Only a YAAT member's route takes control (`PlaybackTakeover.TakeControl`: a command, a Scope entry, the Take control button); a CRC client's or vStrips' write is refused `ROOM REPLAYING` (`PlaybackTakeover.RefuseWhileReplaying`, `ActionRefusals.ReplayingRoom`) and leaves the tape alone, and a take-over out of playback tells every member `{initials} took control at {m:ss} — the tape after it was discarded` as a System terminal line. GoLive and a live session's tape end add no line.

The room's remaining part is the terminal echo: `Command` (or `Strip` for a strip verb, so the client's strip-channel
toggle hides all routine strip traffic in one click) plus `Response` / `Error`; a global or position-scoped command
echoes with no callsign. `FlushTerminalEntries()` then surfaces the SAY-class and spawn lines the sim queued, even while
paused. The full route is walked in [command-pipeline.md](command-pipeline.md).

### CRC-sourced command entry points

CRC mutations are routed through the **same router** as typed commands, so live and replay paths agree. The entry
points prepend an `AS {tcp}` token where the controller's identity must round-trip on replay
(`TrackResolver.AsPrefixCode(identity)`: `C{sector}` for ERAM, `{subset}{sector}` for STARS, else the callsign):

- `RecordAndDispatch(callsign, canonical, identity)` — track / coordination / ghost / reposition verbs, as `AS {tcp} {canonical}`.
- `RecordAndDispatchStrip(callsign, canonical, crcClientId)` — strip verbs under the CRC client's id (no `AS` prefix; strips
  are not position-scoped on the ownership axis).
- `RecordAndDispatchFlightPlan(callsign, canonical, identity, parsed, clickPosition)` — CRC STARS-typed DA/VP creates.
  STARS creates an unsupported data block for an unknown callsign, so one is issued first as `AS {tcp} GHOST {callsign}
  {lat} {lon}` (0,0 without a click) and a `DROP` is issued for it if the plan is refused — both recorded actions in
  their own right, so a replay places and removes the same block. Echoes the command and its verdict under
  `[CRC] {tcp}` initials and returns the two readout lines (`FlightPlanEcho.Build`).

A handler that mutates room state without going through one of these (or `Record`) breaks replay silently.

### Attendance — derived live, recorded, replayed

Which vNAS positions a CRC client is working is the first *recorded input* (ADR 0003): the sim consumes it but never
derives it. `PositionRegistry` stays the socket table (`RegisterCrcPosition` / `SetCrcPositionActive` /
`SetCrcPositionRoom` from the CRC session lifecycle) and `PositionRegistry.AttendedPositionIds(roomId)` is the
derivation — the active entries in the room. `RoomEngine.SyncAttendance()` compares that set with the engine's
`SimulationEngine.Attendance` and, only when they differ, issues a `RecordedAttendanceChange` through
`IssueDerived` with the live host, so the record is applied and appended like any other derived record. It runs in
the live host's end-of-second recorded-actions slot (`LiveRoomHost.ApplyRecordedActions` when the room is not
playing a tape back — the very slot a replay applies the record in, so a snapshot at second N carries every record
stamped at or before N; under the room's tick gate, so the engine's set needs no lock), after a scenario load /
restart / rewind reload, and on return to live (`TakeControl`, `LeavePlayback`, the session restore); it is skipped
while the room is replaying or playing a tape back, when the log is the authority. A room nobody attends records
nothing.

Readers of the engine's set: `SimulationEngine.TickAutoAccept` / `TickSoloPointoutApproval`
(`Attendance.IsTcpControlledByCrc`), `TickDelayedHandoffs` (`Attendance.ConsolidationOwnerOf`), and in Yaat.Sim the
`Consolidate` arm and the handoff / point-out `ConsolidationRedirect`. Readers that stay on the registry, on
purpose — live handler-time questions that never run on a reconstruction, and the registry is what the set is
derived from: the STARS `HO` shorthand's `ILL POS` validation (`CrcClientState.Stars.cs`), the secondary-display
track drop (`CrcClientState.Secondary.cs`), the `StarsConsolidation` wire projection (`CrcBroadcastService`), and
`RoomAiStaffing` (the controller AI ticks live only). A new tick-reachable attendance read goes through the engine's
`Attendance`, never the registry.

## `TickProcessor` — `Simulation/TickProcessor.cs`

Stateless singleton; every method takes the `TrainingRoom`. It keeps **no list**: the order its bodies run in is the
spine's (`SpineOrder` in Yaat.Sim, [tick-loop.md](tick-loop.md)), and `RoomHost` — the base of `LiveRoomHost` and
`ReconstructionHost` — maps each host step and consumer onto one `internal` method here:

- **Pre-physics**: `HandlePrePhysicsResult` broadcasts each newly-spawned aircraft (the spawn hooks — the PDC auto-queue and the strip auto-print — are the engine's `SimulationEngine.AfterAircraftSpawned`, run before the result reaches the host; with AI Ground active the hook also plans the spawn's push-back stand into `TrainingRoom.PushPlans`, while placing a load's aircraft goes through `AfterLoadedAircraftPlaced`, which never plans).

  It records generator spawns *after* their autotrack so the recorded snapshot carries the owner, and `BroadcastTerminalEntries` takes the spine's drain. The delayed-handoff queue and the live-traffic sync are Sim spine steps (`SimulationEngine.TickDelayedHandoffs`, `TickLiveTrafficSync`, fed by the host's `LiveTrafficFeed` port) — the pre-physics mutator of the aircraft set (see [live-traffic.md](live-traffic.md)).
- **Post-physics**: no ATC pass of its own (auto-accept, the solo point-out approval, the two autotrack passes, the coordination timers and the tower lists are Yaat.Sim spine steps now, `SimulationEngine.TrackAutomation` / `SimulationEngine.Coordination.cs`, and the first three read the recorded `Attendance`).

  It runs the consumers of the engine's detectors (`BroadcastConflictAlerts`, `BroadcastEramConflictAlerts`; the ASDE-X alert diff goes through `RoomHost.OnAsdexAlertsChanged` → `ICrcBroadcast.BroadcastAsdexAlertsAsync`, and the changed hold bars through `RoomHost.OnAsdexHoldBarsChanged` → `ICrcBroadcast.BroadcastAsdexHoldBarsAsync`, with no `TickProcessor` body) and `BroadcastSoloTrainingEvents`.

  Then come the drain consumers (`BroadcastWarnings` / `Notifications` / `PilotSpeech` / `PilotReadbacks` / `PilotTransmissions`, `ProcessApproachScores`), `HandleAutoDeleted` (reached through `RoomHost.OnAutoDeleted` with the aircraft `SimulationEngine.TickAutoDelete` removed; it tears down each callsign's assignment and change-tracker entry, then broadcasts the delete), and the rundown / live-traffic-status / timers "broadcast if changed" tail.

  The strip auto-print, the deferred strip dispatch and the four TDLS steps are Sim steps (`SimulationEngine.Strips.cs` / `.Tdls.cs`); the room only pushes what the change trackers drained (`RoomHost.OnStripsChanged` / `OnTdlsChanged` → `StripBroadcaster` / `TdlsBroadcaster.BroadcastChanges`).

  (`SimulationEngine.TickDeferredAutoTrack` claims a departure only once it first appears on STARS — i.e. crosses the acquisition floor, `FieldElevationResolver.IsBelowDisplayFloor` — so a track is never owned before it is displayed, and never takes back a track a controller dropped (`AircraftTrack.AirportAutoTrackConsumed`, set by `TrackEngine.HandleDrop` and cleared when a new plan is filed or the departure airport is amended); `TickFlightPlanCreatorAutoTrack` runs before it so an explicit VP/DA controller wins over scenario `AutoTrackAirportIds` for the aircraft they just filed for.)

`TickAutoDelete` (split into `CollectAutoDeletes`, `ShouldAutoDelete`, `IsStuckAfterLanding`, `IsDepartedOverflight`, `IsAutoDeleteModeDue` and `RemoveAutoDeleted`) removes, each second: an aircraft whose queued `DEL` fired (`Ground.PendingAutoDelete`, which overrides `AutoDeleteExempt`); a landed aircraft stuck at an airport with no taxi graph (no layout, or a runway-only map); a generated overflight past its exit radius (stamped `CompletionReason.Transited`).

It also removes an airborne departure filed from the primary airport farther than the session's `DepartureAutoDeleteDistanceNm` from the airport reference point (stamped `Departed` unless already stamped, e.g. `HandedOff`), and whatever the effective `OnLanding`/`Parked` mode selects.

The departure distance is off by default (null) and is set with the hub's `SetDepartureAutoDeleteDistance` (1–500 nm). It applies in every arrival mode, `Never` included, and to tracked aircraft. It ignores `AutoDeleteExempt`, because spawn sets that on every ground-started aircraft.

It skips an aircraft a controller kept with `NODEL` (`Ground.NoDeleteRequested`, set by the bare verb and by the `NODEL` modifier on `TAXI`/`LAND`/`CLAND`/`EXIT`), a local flight filed back to the primary airport, and live-traffic shadows, whose lifetime the feed owns.

Per-step timing lives on the engine: attach a dictionary to `SimulationEngine.TickTimings` and every spine step records under its `StepId` name, plus the segment rollups and one `Physics` bucket per sub-tick (the soak runner's `--timings`, `ReconstructionBenchmarkTests`, and an export's temp reconstruction room forwarding the live engine's sink; `docs/tick-loop.md` "The step trace" has the bucket list).

Solo evaluation phases time the same way, per evaluator: attach a dictionary to `SoloTrainingEvaluator.DiagnosticPhaseTimings` (an instance property, never process-wide) and `Evaluate` records its `Solo.*` phases into it. An export's temp reconstruction room forwards the live evaluator's dictionary beside `TickTimings`. Neither dictionary is thread-safe, so share one only between engines that run on one thread.

Several of these guard on `room.IsBroadcastSuppressed` before broadcasting (e.g. `BroadcastConflictAlerts`, `HandleAutoDeleted`'s CRC disconnect). A new broadcast from a tick-processor method must add the same guard or it leaks replay/snapshot-engine state to real clients. `BroadcastConflictAlertsIfChanged` returns before sending or latching its signature while suppressed, so the latch keeps what the client last received; `RecordingManager.ResyncEngineStateAsync` then clears `LastBroadcastConflictSignature` and sends the hub's `ConflictAlertsChanged` once, since a paused room has no tick to do it.

## `AircraftChangeTracker` — the delta engine (`Simulation/AircraftChangeTracker.cs`)

Per-room (held on `TrainingRoom.ChangeTracker`), **single-threaded** — accessed only from the sequential tick loop, no
locking. `DetectChanges(ac)` (`:210`) captures a set of fingerprint `readonly record struct`s, compares each to the
stored last-sent value using compiler-generated structural equality, updates the stored value, and returns a
`DtoChangeFlags` bitmask (`:8`). **The first call for a callsign returns `DtoChangeFlags.All`** (`:237`) so a freshly
spawned aircraft seeds every topic.

The fingerprint structs (`:28`-`191`) — one per broadcast topic (except `EramDataBlock`, which is gated by a plain
`bool EramDataBlockSent` latch on `AircraftLastSent`, not a fingerprint struct — it fires once after the first send):

| Struct | Drives | Flag |
|---|---|---|
| `StarsTrackFingerprint` | STARS track DTO (position, beacon, owner/handoff/pointout, shared display state) | `StarsTrack` |
| `FlightPlanFingerprint` | CRC flight-plan DTO (filed type, route, beacon, …) | `FlightPlan` |
| `EramTargetStateFingerprint` | ERAM target (the data-block flag is the `EramDataBlockSent` bool, not a struct) | `EramTarget` (+ `EramDataBlock`) |
| `AsdexTargetFingerprint` / `AsdexTrackFingerprint` | ASDE-X primary target / full track | `AsdexTarget` / `AsdexTrack` |
| `TowerCabFingerprint` | Tower-Cab target | `TowerCab` |
| `GroundTargetFingerprint` | ground target | `GroundTarget` |
| **`TrainingDtoFingerprint`** | the YAAT-client `AircraftStateDto` | **`TrainingDto`** |

`TrainingDtoFingerprint` (`:145`) is the one that gates the YAAT-client `AircraftUpdated` channel. `CaptureTrainingDto`
(`:497`) fills it from the same `AircraftState` accessors `DtoConverter.ToTrainingDto` reads. A field that is on the
wire DTO but **not** in this struct will broadcast on initial join (the full manifest carries it) yet never update live.

`ExternalStarsFingerprint` (`:76`) is computed differently: duplicate-beacon and ATPA values aren't derivable from
`AircraftState` alone, so they are compared in a **separate pass** (`UpdateExternalStarsState`, `:315`) during the CRC
broadcast, after `DetectChanges` has already run. `Remove(callsign)` / `Clear()` maintain the dictionary
as aircraft leave / the room resets; every caller runs under the room's tick gate, which the detection pass also holds.

## `TrainingBroadcastService` — the fan-out (`Simulation/TrainingBroadcastService.cs`)

Implements `ITrainingBroadcast` (`Simulation/ITrainingBroadcast.cs`). `BroadcastMembershipChange(room, who, action)` announces a member change made outside a training-hub call (a Tower Cab 3D viewer listed or unlisted by `TowerCabRooms`): `RoomMemberChanged` with the members as they stand, then a system `TerminalBroadcast` line `<who> <action>`, fire-and-forget. Two parallel audiences:

- **Room SignalR group** — `room.GroupName` (`"room:{RoomId}"`). `BroadcastTrainingUpdates` (`:165`) iterates each room's
  snapshot and sends `AircraftUpdated` only when `room.TickChanges[callsign]` has the `TrainingDto` flag (`:184`); then
  sends every delayed-queue entry **unconditionally** (`:191`), because each entry's `Delayed (Ns)` countdown changes
  every tick.
- **Admin connections** — `BroadcastAdminUpdates` (`:200`) / `BroadcastToAdmins` (`:157`) send directly to admin
  connection ids (which join no room group), respecting each admin's single-room filter. **An aircraft event that fans
  out to the room group must also reach admins** or admin displays desync; deletes additionally hit CRC (see the
  three-layer delete rule in yaat-server's `.claude/rules/crc-wire.md`). The event-driven broadcast methods (`BroadcastAircraftSpawned`,
  `BroadcastAircraftDeleted`, `BroadcastSimState`, `BroadcastWeatherChanged`, `BroadcastNexradChangedAsync`, the terminal/pilot-transmission broadcasts)
  early-return on `room.IsBroadcastSuppressed`; the per-tick `BroadcastTrainingUpdates` guards each room the same way, and so does the admin path (`BroadcastRoomToAdmin`): its per-aircraft loop would already send nothing for a suppressed room (`RoomTickLoopService.DetectChangesAsync` leaves its `TickChanges` empty), but its delayed-spawn loop reads `scenario.DelayedQueue` directly, which a rewind or recording load repopulates from the full initial scenario mid-rebuild.
- **CRC connections** — `CrcBroadcastService.BroadcastUpdatesAsync` runs in the same after-the-loop, *un-gated* phase as
  `BroadcastUpdates` (only the detection pass before it is gated), but it snapshots `room.World` itself rather than reading `TickChanges`. It must
  therefore skip `room.IsBroadcastSuppressed` rooms explicitly (alongside `scenario is null`) — otherwise a rewind /
  recording reload, which tears the world down and briefly repopulates it with the full initial scenario before restoring
  the target snapshot, leaks those transient aircraft to CRC as additive `ReceiveStarsTracks` adds that never get deleted
  (STARS ghost tracks; see [crc-display-state.md](crc-display-state.md) "Rewind / recording-load resync").

`ToTrainingDto(...)` is reused for both audiences and for the delayed-spawn DTO (`ToDelayedDto`, `:277`).

## `TrainingRoom` — the unit of isolation (`Simulation/TrainingRoom.cs`)

Each room owns its own `ActiveSim` / `ActiveScenario` / `World` (falling back to a bare world when no scenario is loaded), its `RoomEngine`, and a bag of per-room state: `ChangeTracker`, `TickChanges`, `CrcVisibility`, `SaidState`, `AsdexState`, `EramState`, `LineNumbers`, `AircraftAssignments` (callsign → connectionId), and `PositionSelections`.

`PositionSelections` is the Yaat.Sim map of connectionId → the position a bare `AS` selected; the room owns it for its lifetime and every engine it creates reads it — see the yaat repo's `command-pipeline.md` § one identity. Strip and TDLS state live on the sim (`SimulationEngine.Strips`, `SimulationEngine.Tdls`), not in this bag.

**Callsigns are per-room, not global** — `RoomEngine.FindAircraft` searches only that room's `World.GetSnapshot()`. There is no global aircraft lookup; reaching for one is a category error.

`UpdatePausedSince` stamps the continuous-pause clock that the retirement sweep reads; `IsAbandoned` is true when no clients are connected. `TrainingRoom.IsIdleForCleanup(hasBoundCrcClient)` is the wider test the abandoned-room countdown uses: no CRC client is bound, and either no hub connection is left or the room is not running and every connection left is a vStrips/vTDLS tab.

**Session settings outlive the scenario.** `SessionSettings` (`RoomSessionSettings`) holds the room's copy of everything a controller can toggle mid-session — the auto-* flags, `ValidateDctFixes`, solo mode and pacing, the auto-accept and command-run delays, the auto-delete override, the departure auto-delete distance, the dynamic-METAR intent.

A load, restart, or rewind builds a **new** `SimScenarioState`, and `ScenarioLifecycleService` seeds it with `room.SessionSettings.ApplyTo(scenario)` at both construction sites; a recording load and a rewind or seek then replace those with the defaults plus the tape's t≤0 setting records, and a restart writes the room's non-default settings to its fresh log as t=0 records.

Every tape setting change applied in playback or reconstruction refreshes the room's copy (`RoomHost.ApplyRecordedAction`), and the clients are sent `SessionSettingsChanged` (`TrainingBroadcastService.BuildSessionSettings` / `SendSessionSettings`). The scenario stays the runtime source of truth (every gate and DTO reads it, falling back to the room copy only when no scenario is loaded, so a loaded scenario's `AutoDeleteOverride` goes out as its own value, null included, never the room copy's); `SimControlService` writes both. See [scenario-loading-and-generation.md](scenario-loading-and-generation.md#session-settings-belong-to-the-room-not-the-scenario-object).

**Pending layout overrides are room state too.** Uploads wait on the room by id until the uploading connection loads or leaves (`TrainingRoomManager.LeaveRoom`).

**The load flag and the resource pin are room state.** `LoadingBy` (claimed by `TryBeginLoad`, released by `EndLoad`) and `ResourcePin` live on the room rather than the scenario, since a load holds the flag before any new scenario exists and every reload reads the pin; see **Scenario load: prepare, commit and the load flag** above.

**Members are connections, not people.** `Members` is keyed by SignalR connection id and each `RoomMember` carries
`Kind` (`ClientKind.Main` / `VStrips` / `VTdls`) and `JoinedAtUtc`. The one exception is a Tower Cab 3D viewer (`ClientKind.TowerCab`, `RoomMember.IsTowerCab`): it is keyed by its CRC client id, listed through `TowerCabRooms` / `TrainingRoomManager.ListTowerCab` for Room members only, and ignored by attendance, assignment, persistence and `HasUserMemberWithCid`; a kick of its CID (`KickMember`) ends it with the CID's other connections. vStrips and vTDLS browser tabs join over the same
hub, so one controller can hold several members at once — `HasYaatClientMember` is the predicate that asks whether
any of them can actually work traffic. Between that and `CrcClientManager.GetClientsForRoom`,
`ScenarioLifecycleService.PauseIfUnattended` pauses a room the moment its last YAAT client and CRC client are gone
while browser tabs remain: the sim has nobody to serve. `HandleClientLeft` (for every member leave) and `CrcWebSocketHandler`'s disconnect path call it, and a CRC unbind to the lobby reaches it too. It does not auto-resume.

**Tabs alone do not keep a room.** A room that is idle (`IsIdleForCleanup`) gets the 5-minute abandoned-room countdown (`ArmCleanupIfIdle`, `CleanupCts`) the moment its last YAAT/RPO or CRC client leaves, tabs or no tabs. A strips/TDLS join or leave never restarts a running countdown; a YAAT client join or a CRC bind cancels it (`HandleClientJoined`, logging `reclaimed, cancelling cleanup`). A CRC disconnect or a CRC client leaving for the lobby re-checks the room the same way. When the countdown expires the room is re-checked: no longer idle disarms it; with anyone still attached (a tab, a Tower Cab viewer) `ForceCloseRoomAsync` retires it and the tabs get `RoomRetired` `Session retired: no YAAT or CRC client was connected for 5 minutes.`; a room nobody is attached to is removed as before. Every teardown (`RemoveRoomState`) cancels the countdown, so the CRC unbinds of a force-close never leave one armed on the closing room. The 1-hour paused sweep (`RetirePausedRoomsAsync`) is separate and retires a room left paused past the threshold whatever its members.

**A room its creator never joined is closed, not left to the timer.** `TrainingHub.CreateRoom` registers the room first and then does the rest (`CompleteRoomCreationAsync`: the engine, the CRC lobby binding, the room-available notices, the terminal line). When anything there throws, it closes the room and rethrows the original exception, logging rather than throwing when the close itself fails.

The close (`CloseOwnRoomAsync`) takes the caller out of the membership, unbinds every CRC client bound to the room, runs `ScenarioLifecycleService.CloseRoom` (reached through `RoomTickLoopService.CloseRoom`), which cancels the abandoned-room cleanup timer and runs the same `RemoveRoomState` teardown the abandoned-room and paused-room retirement use.

Only then does it evict any other connection that joined meanwhile (`RoomRetired` `The room could not be created.`) and take the caller out of the group, so a failing group call cannot leave the room registered.

When the client's own `JoinRoom` right after a successful create throws, it calls the hub's `CloseRoom(roomId)`, which runs the same close (`RoomRetired` `The room's creator closed it.`) but only for the room's creator (`CreatorCid`), not while a scenario load holds the room, and not while another connection is a member. A `JoinRoom` that returns null found the room already gone, so there is nothing to close.

**Join gate & kick block.** Two per-room CID sets govern who may `JoinRoom`, both consulted by the pure
`TrainingHub.CanJoinRoomCore(isTrainingStaffOrInstructor, kind, kicked, invited, restored, alreadyMember, crcBound)`:
the invited set (`TrainingRoom.Invite` / `IsInvited`) — CIDs a session runner pulled in as RPOs, the allow-list that lets a limited (not training staff or instructor "main") client join;
and the kicked set (`TrainingRoom.RecordKick` / `IsKicked`) — CIDs kicked from this room, a block-list. The kicked set is checked **first** and returns `false`
for **everyone**, including training staff and instructors (who otherwise bypass the gate) — so a kicked user can't self-rejoin
from the room list; `JoinRoom` throws a kicked-specific `HubException` ("You were kicked from this room. Wait for an instructor to pull you back in.").
A kick is of the whole CID: `KickMember(cid)` (also what `KickCrcClient` calls for a CRC client that has a CID, and what a Room members **Kick** on any row sends) records the ban (dropping any stale invite or restored-member entry), removes every training-hub connection of the CID from the room (each hears `KickedFromRoom`), unbinds every CRC client of the CID and ends every Tower Cab 3D connection of the CID in the room (`HandleSessionEnded` "Removed from the room"). It refuses the caller's own CID and the room's `CreatorCid`.

`KickCrcClient` for a CRC client with no CID only unbinds that client (mentor or instructor only, like the other kick and pull methods).
The ban lasts the room's lifetime and survives a planned restart (the kicked and invited CIDs are saved in the room's snapshot). `KickMember` sends each CRC client it unbinds one `ReceiveServerMessage` from "SERVER" with `TrainingRoom.KickedFromRoomMessage` (the text `JoinRoom` also throws). A kicked user re-enters only when an instructor pulls them: `PullRpo` and `PullCrcClient` clear the ban (`room.ClearKick(cid)`) for the puller's room, `PullRpo` for a CID the lobby lists, `PullCrcClient` for a lobby CRC client once it is bound.
A kicked user (mentor or RPO) surfaces in the global RPO lobby again, as does every other connected main client not in a room: `BuildRpoLobby` lists them all, mentor-classified users flagged `IsInstructor`, and no longer consults `IsCidKickedFromAnyRoom`. `PullRpo` refuses, with a reason it returns and logs (`PullRpo refused: caller … target …: …`), a caller in no room, a target that is not a connected main client with a CID, and a target already in a room.

Kicks and pulls of a room are serialized by `TrainingRoom.KickPullAsync`, which runs only the decision (the kick's check, ban, snapshots and unbinds; a pull's bind and lift of the ban); the replays, `KickedFromRoom` sends and announcements run after it. So a pull's lift never lands between a kick's ban and its unbinds.

A kick that lands during a join refuses that join (same message) and leaves the room's other CRC clients bound. A `PullCrcClient` cut short by a kick returns false without the "Pulled" terminal line. A CRC unbind from a kick uses a compare-and-swap (`CrcClientState.TryUnbindFrom`), so a client rebound to another room meanwhile is never unbound.

## `TrainingRoomManager` — registry (`Simulation/TrainingRoomManager.cs`)

All registry mutations are under one `_lock` (`:8`) guarding a triple index: `_rooms` (roomId → room), `_clientRooms`
(connectionId → roomId), `_cidToRooms` (CID → set of roomIds), plus `_adminFilters`. Membership lifecycle:
`CreateRoom` (`:22`), `JoinRoom` (`:107`), `LeaveRoom` (`:121`, removes the CID mapping only when no other member of that
room shares the CID), `RemoveRoom` (`:147`). `GetRoomForCid` (`:86`) resolves CRC clients to their room via the JWT
`sub` CID. Room ids are 8-char alphanumeric (`GenerateRoomId`, `:352`).

**Thread-safety boundary:** the registry is lock-guarded for hub-callback threads, but the per-room tick body
(`RoomEngine` / `TickProcessor` / `AircraftChangeTracker`) runs lock-free on the sequential tick loop. Don't mutate a
room's `World` or its `ChangeTracker` from a hub callback thread expecting tick-loop safety.

## Traffic feed endpoint — yaat-server `Feeds/VatsimDatafeedEndpoints.cs`

`GET /feed/{roomId}/v3/vatsim-data.json` serves one room's aircraft as a VATSIM v3 datafeed document (`{ general, pilots[] }`, snake_case names via `[JsonPropertyName]`, DTOs in `Feeds/VatsimDatafeedDtos.cs`). It is mapped in `ServerApp.cs` beside `MapSpeechTelemetryEndpoints`, outside `/api/` and the `vstrips`/`vtdls` fallbacks, with no authorization: the room id is the only secret, so request logging stays at debug.

The handler resolves `TrainingRoomManager.GetRoom` (unknown id: 404), then builds the whole document inside `room.GuardAsync`, so the aircraft (`World.GetSnapshot()`) and the clock are one instant and never half-ticked. `ActiveScenario` is re-read after the gate wait; with no scenario loaded the answer is 503, never a wall-clock stamp. The response carries `Cache-Control: no-store`.

Time is feed time only: `general.update_timestamp` (and `update`) is `SimScenarioState.SimTimeUtc`, so it holds while the room is paused and follows sim rate and rewinds. No sim-rate or pause fields are added. `Feeds/VatsimDatafeedConverter.cs` is pure (aircraft list plus sim time in, document out): every aircraft including live-traffic shadows and ground aircraft, a stable synthetic CID in 9000000-9999999 hashed from the callsign, `flight_plan` null when nothing is filed, `cruise_tas` from the filed TAS or a filed Mach at the filed altitude (0 otherwise).

A feed consumer lists the rooms its user may watch through an authenticated yaat-server endpoint, `GET /feed/rooms` (`Feeds/VatsimRoomListEndpoints.cs`, mapped by `MapVatsimRoomListEndpoints` after `MapVatsimDatafeedEndpoints`): the user's VATSIM Connect access token as a Bearer header, each entry carrying the room's `feedUrl` (the same URL the client builds) and its member count, aircraft count and paused flag. The listing rule is `TrainingRoomManager.GetListedRoomInfos` (the room's creator's or scenario's ARTCC must be one the caller may work, `ArtccAccessPolicy.PermitsRoomArtcc`, or the caller's CID is a member), read under the registry lock and shared with the hub's `GetActiveRooms`; a development server also accepts VATSIM sandbox tokens; a verification that cannot reach VATSIM answers 503 with `Retry-After`; the contract is in [vatsim-auth.md](vatsim-auth.md) (Feed room list).

The desktop client builds the URL (`MainViewModel.BuildTrafficFeedUrl`) for Tools → Copy traffic feed URL (`CopyTrafficFeedUrlCommand`, enabled when connected, the server URL is known and the user is in a room; the window supplies the clipboard through `MainViewModel.ClipboardWriter`).

## `TrainingHub` — the RPC surface (`Hubs/TrainingHub*.cs`)

Identity comes only from the session-token claims (`CallerCid`, `CallerRating`, `CallerArtcc`, `CallerIsTrainingStaffOrInstructor`).
Which scenarios a caller may list, load and start is decided per caller, never by the room (`TrainingHub.ScenarioAccess.cs` over `ArtccAccessPolicy`): see [vatsim-auth.md](vatsim-auth.md#artcc-gate-which-catalogs-they-may-work).

**The room's ARTCC.** `CreateRoom` sets `CreatorArtccId` to the creator's home ARTCC, else the first granted one. `TrainingRoomManager.ListingArtccOf` gives the ARTCC the room works in: the loaded scenario's, else the creator's. A live session is a scenario built with the ARTCC it was started for, so it follows the same rule. Whatever serves the room reads that helper, never `CreatorArtccId` alone: the NEXRAD picture (its refresh, the CRC feed and `NexradChanged`, sent again when a load or an unload changes the scenario; the hub then also asks `INexradRefreshRequests` for a new one, which the refresh service's one loop fetches and sends to the rooms in that ARTCC when the fetch ends), the surface temp data reset's fallback, the Scope's entries and a room export.

Tower Cab 3D applies the same rule itself, with a warning in the log when it falls back. The room list reads both ARTCCs.

A thin hub that resolves the caller to a `RoomEngine` via `ResolveEngine(connectionId)` (in `TrainingHub.cs`) — which routes admins through their single-room filter and regular clients through `GetRoomForClient` — then opens a `BeginRoomScope` and delegates (e.g. `SendCommand`, in `TrainingHub.Commands.cs`). Methods return a failure DTO (e.g. `CommandResultDto(false, "Not in a room")`) or early-return rather than throw when the engine resolves to null.

The CID auto-join push `RoomAvailableForCid` (`NotifyCidConnectionsRoomAvailableAsync`) notifies a registered SignalR connection when a same-CID sibling makes a room available.

The full method-string → hub-method catalog and the server→client event catalog are in [training-hub-contract.md](training-hub-contract.md) — that doc owns the wire shape; treat the code as source of truth over the hand-written lists in yaat-server's `.claude/rules/rooms-commands.md`, which go stale (e.g. `CreateRoom` now takes `kind`, `SendCommand` takes `initials`, and `SpawnAircraft`/`DeleteAircraft` are `SendCommand`-routed verbs, not hub methods).

**Scope ERAM entries.** `SendScopeEramEntry` (outside a room it answers `NOT IN A ROOM`) runs under the room gate through `ScopeEramEntryService` (`Hubs/ScopeEramEntryService.cs`): the connection's position (`ResolveIdentity`, its persistent `AS` selection else the student) must be an ERAM sector (`SESSION NOT ACTIVE`, `NOT ADAPTED` otherwise). The entry runs on a headless viewer `CrcClientState`, made per entry over `DetachedWebSocket`, never registered in `CrcClientManager`, and made the viewer by `ActAsScopeViewer`: it acts as that position in the room's ARTCC and `DispatchEramElements` is the same verb switch a CRC message reaches, so validation, feedback and recorded writes are shared. Its records carry `EramEntrySource.Scope` and its terminal echo is `[SCOPE] …`. The wire shape is in [training-hub-contract.md](training-hub-contract.md).

**Scope STARS entries.** `SendScopeStarsEntry` runs under the room gate through `ScopeStarsEntryService` (`Hubs/ScopeStarsEntryService.cs`), the STARS counterpart: the same connection position and the same headless viewer (`ScopeEntryViewer`, shared with the ERAM service), which must be a STARS position (`SESSION NOT ACTIVE`, `NOT ADAPTED` otherwise), and only flight data, VFR plan, track reposition and coordination are taken (`UNSUPPORTED FUNCTION`). It calls `CrcClientState.DispatchStarsCommand`, the body `HandleProcessStarsCommand` hands CRC's parsed message to, so handlers, validation and recorded writes are shared; the records are CRC's own (no Scope source) and the terminal echo is `[SCOPE] …` through `RoomEngine.RecordAndDispatchFlightPlan`'s echo source. An accepted entry returns the readout lines CRC would push to its readout area (a DA or VP's two plan lines): the viewer client keeps them in `CrcClientState.ScopeReadout` instead of sending them (`SendStarsReadoutAreaAsync`), and a refusal carries only its error. The wire shape is in [training-hub-contract.md](training-hub-contract.md).

## Adding an `AircraftUpdated` field

The canonical checklist (DTO → DTO → `DtoConverter` → `TrainingDtoFingerprint` → client consume → source-gen) lives in
[training-hub-contract.md](training-hub-contract.md#checklist-adding-an-aircraftupdated-field). The server-specific step
to not skip is **step 4**: add the field to `TrainingDtoFingerprint` and `CaptureTrainingDto` in
`AircraftChangeTracker.cs`, or it round-trips on join but never updates live. If the field belongs to a different display
topic (STARS / ASDE-X / ERAM / Tower-Cab / ground), it goes in *that* topic's fingerprint struct, not
`TrainingDtoFingerprint`.

## Pitfalls

- **Double cadence.** Physics advances `SimRate` sim-seconds per wall-clock tick (`ElapsedSeconds += 1.0` in the inner
  loop), but `DetectChanges` + `BroadcastUpdates` run once per wall-clock tick after the all-rooms loop. At `SimRate > 1`
  multiple sim-seconds elapse between broadcasts.
- **Fingerprints gate broadcasts.** A new `AircraftStateDto` field not added to `TrainingDtoFingerprint` appears on
  initial subscribe (first `DetectChanges` returns `All`) but never updates live. The struct's structural equality is
  what detects change.
- **`SendCommandAsync` has no routing of its own.** A new verb gets a `RecordedCommandKind` and an `ArmTable` row in
  Yaat.Sim (its body is the engine's — `IActionHost` carries consumers only, no `Apply*` slot); a CRC handler that can issue it goes through
  `RecordAndDispatch*` so the same row runs and the text is recorded.
- **Recording is the router's.** Every routed command is recorded with its verdict (`RecordedCommand.Accepted`) — typed
  or CRC-sourced; the CRC entry points prepend `AS {tcp}` so identity round-trips on replay. A handler that mutates state without recording breaks replay
  silently.
- **Callsigns are per-room.** `TrainingRoom` owns its `World`/`ActiveSim`; `FindAircraft` searches only that room. There
  is no global aircraft lookup.
- **`IsBroadcastSuppressed` gates almost every broadcast** (set on temp replay rooms via `CreateTempReplayEngine`).
  Tick-processor and broadcast methods check it; forgetting the guard on a new broadcast leaks replay-engine state to
  real clients.
- **Registry lock ≠ tick-loop safety.** `TrainingRoomManager` mutations are under one `_lock`, but the per-room tick body
  runs lock-free and `AircraftChangeTracker` does no locking. Don't touch a room's `ChangeTracker` or `World` from a hub
  callback thread.
- **Two broadcast audiences.** Room SignalR group *and* admin connections. A new aircraft event must fan out to both or
  admins desync; deletes additionally hit CRC.
- **Delayed-spawn entries bypass the delta gate.** They broadcast on `AircraftUpdated` every tick unconditionally — don't
  assume all `AircraftUpdated` traffic is delta-gated.
