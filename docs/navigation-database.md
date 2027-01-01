# Navigation Database & Route Expansion

> Read this before touching `NavigationDatabase`, `RouteExpander`, `FrdResolver`, `CustomFixLoader`, or `ApproachGateDatabase` —
> or before fixing any "flight plan turns back through every fix", "SID won't resolve", "airport code not recognized", or
> "custom fix missing" bug. This doc owns the singleton lifecycle, the FAA↔ICAO normalization that repeats across ~6 lookups,
> procedure-version resolution, the route-expansion token loop, **the RV-SID emit-all-vs-emit-nothing footgun**, FRD/custom-fix
> resolution, and the approach-shorthand / approach-gate machinery.

`NavigationDatabase` is the static singleton that answers "where is fix X", "what runways does this airport have", "what fixes
does this SID/STAR/airway contain", and "what's the published approach for this shorthand". It is loaded once at startup from two
required data sources — vNAS protobuf NavData (airports, fixes, airways, SID/STAR bodies + transitions) and FAA CIFP
(per-airport SIDs/STARs/approaches, plus VOR, VORTAC, TACAN, DME and NDB navaids) — and read everywhere in the sim. It does **not** own ground
layouts (see [ground/README.md](ground/README.md)) or anything physics-related.

The companion `RouteExpander` turns a route string like `"NIMI5 OAK V6 SAC"` into an ordered list of fix names. The two are
tightly coupled: `RouteExpander` reads SID/STAR/airway data straight out of a `NavigationDatabase`.

## File map

| File | Role |
|---|---|
| `src/Yaat.Sim/Data/NavigationDatabase.cs` | The static singleton (`NavigationDatabase.Instance`, initialized at startup, `SetInstance` for tests): unified NavData fixes/runways/airways/SID/STAR indexes + lazy CIFP procedures, lookups, normalization, procedure-version resolution, approach shorthand. `FixesNear` lists every fix whose name starts with a prefix, however far, nearest first; `FixesWithin` every fix inside a radius of a position, nearest first (the solo advisory flyout's reporting points); `NavaidsNear` the same for the VOR, VORTAC and TACAN navaids (`IsRadialNavaid` tells one; `IsDmeRadialNavaid` the VOR/DME, VORTAC and TACAN that give a radial and a DME, which an FRD may anchor on; a DME never counts as radial; `GetNavaidCapability` gives what a navaid offers; `GetNavaidServiceVolume` its standard service volume, null for an unknown navaid); `AirwaysNear` the non-military airways through given route fixes or any fix within a radius, nearest first; `DeclaredLandingDistanceFt(airport, end)` the nav data's declared landing distance per runway end (null when none), kept off `RunwayInfo`. |
| `src/Yaat.Sim/Data/RouteExpander.cs` | Stateless route-token expander: route strings (SID → STAR → dot-airway → bare-airway → plain fix) into ordered fix lists. |
| `src/Yaat.Sim/Data/FrdResolver.cs` | Fix-Radial-Distance string ↔ lat/lon (exact inverses, magnetic radials); `IsFrdIdentifier` gates FRD-named fixes; `ResolveLocation` is the form for fields that name a location and may anchor on a bare airport id; `ToFrd` anchors only on a navaid that gives radial and distance, `ToSpokenFrd` (pilot position reports) on any reporting point but a standalone DME. |
| `src/Yaat.Sim/Data/NavaidCapabilities.cs` | `NavaidCapability` flags (Radial, Distance, Bearing) and the one check of whether a navaid can give what a typed command asks: `FromClass` reads the ARINC 424 class, `Refusal`, `CourseRefusal` and `FrdRefusal` return the reason or null, `TypedFrdRefusal` and `TypedCourseRefusal` apply it only when `FixResolutionContext.ChecksNavaidCapability` is set |
| `src/Yaat.Sim/Data/NavaidServiceVolume.cs` | `NavaidServiceVolume` (Terminal, Low, High, Undefined) and `NavaidServiceVolumes.FromClass`, which reads the coverage character of the ARINC 424 class field (NDBs by their own class); `CifpNavaid.ServiceVolume` carries it. `RoutePointResolver.AnchorRangeNm` turns it into the FRD anchor range (AIM 1-1-8 table 1-1-1). |
| `src/Yaat.Sim/Data/CustomFixLoader.cs` / `CustomFixDefinition.cs` | Loads `Data/ARTCCs/{ARTCC}/CustomFixes/*.json` into custom fixes. |
| `src/Yaat.Sim/Data/GatePronunciationLoader.cs` / `GatePronunciationDefinition.cs` | Loads `Data/ARTCCs/{ARTCC}/GatePronunciations/*.json`: spoken gate and spot names and named ground places. |
| `src/Yaat.Sim/Data/ProcedurePronunciationLoader.cs` / `ProcedurePronunciationDefinition.cs` | Loads `Data/ARTCCs/{ARTCC}/ProcedurePronunciations/*.json`: the spoken base name of a SID or STAR (NIMI → nimitz). |
| `src/Yaat.Sim/Data/CustomProcedureLoader.cs` | Indexes ARTCC-supplied CIFP fragments (`Data/ARTCCs/{ARTCC}/Procedures/*.cifp`): verbatim ARINC 424 records pinning a procedure the current FAA cycle dropped, authored by `tools/stash-procedure.py`. `NavigationDatabase.LoadCustomProcedures` parses them eagerly via `CifpParser` (no second parser) and inserts them as tier 2 of `GetSid` / `GetStar` / `GetApproach`: current cycle → ARTCC fragment → cached prior cycles. Also registers a derived NavData-side body for procedures vNAS doesn't carry. |
| `src/Yaat.Sim/Data/ProcedureSource.cs` | Which non-current source supplied a procedure: `ProcedureSourceKind` (`PriorCycle` \| `ArtccCustom`) + label (AIRAC cycle id / ARTCC id); null means the current FAA cycle. Drives `CommandDispatcher.ProcedureSourceAdvisory`. |
| `tools/stash-procedure.py` | Finds a procedure in any reachable AIRAC cycle and writes the fragment. |
| `src/Yaat.Sim/Data/ApproachGateDatabase.cs` | Static, precomputed per (airport, runway) from CIFP at startup, before any airport map exists (hence the read-time displacement): `GetFafDistanceNm(airport, runway, thresholdDisplacementNm)` is the FAF distance to the landing threshold, `InsideFafLimitNm` the §5-7-1.b.4 inside-the-FAF limit; `GetMinInterceptDistanceNm(...)` finishes the FAA 7110.65 §5-9-1 min-intercept gate on the landing datum (P/CG: 1 nm outside the FAF, never closer than 5 nm to the landing threshold). |
| `src/Yaat.Sim/Testing/TestVnasData.cs` | Test entry point — populates the singleton with real data (never synthetic). |
| `tests/Yaat.Sim.Tests/NavDbMutatorCollection.cs` | xUnit collection that serializes tests which swap in a synthetic DB. |
| `src/Yaat.Sim/Data/NearbyFix.cs` | Record (Name, Position, DistanceNm): a fix NavigationDatabase.FixesNear(position, namePrefix) or NavaidsNear lists, nearest first |
| `src/Yaat.Sim/Data/NearbyAirway.cs` | Record (Id, JoinFix): an airway NavigationDatabase.AirwaysNear(routeFixes, position, radiusNm) lists, with the fix (a NearbyFix) where it is nearest the position |
| `src/Yaat.Sim/Data/FiledProcedureLookup.cs` | Static FindSid/FindStar: the SID or STAR a filed route names, as its airport publishes it, without activating it; shared by a bare CVIA/DVIA (NavigationCommandHandler) and the client's Climb via SID / Descend via STAR quick-list rules |
| `src/Yaat.Sim/Data/Odps/OdpFile.cs` / `OdpModels.cs` / `OdpLoader.cs` / `OdpCatalog.cs` | The FAA textual obstacle departure procedures: `OdpFile` is the `Data/ARTCCs/{ARTCC}/Odps/{FAA ident}.json` schema, `OdpLoader` indexes the files and reads one into an `OdpAirport` (`OdpProcedure.VcoaIsCoded`, warn-don't-throw), `OdpCatalog.For` serves an airport by FAA or ICAO id on its first lookup (`NavigationDatabase.Odps`). Schema: `Data/ARTCCs/README.md` (Odps). |
| `src/Yaat.Sim/Data/ProcedureLegResolver.cs` | Static: resolves CIFP legs → typed ProcedureLeg sequence (keeps VA/VI/VM/CA heading legs + CD/VD/FD/FC/CR/VR distance/radial legs the flat resolver drops); extracts the active leading prefix for DepartureProcedurePhase |
| `src/Yaat.Sim/Data/PronunciationText.cs` | Internal helpers the gate and procedure pronunciation loaders share: blank-form cleanup and the per-ARTCC category file listing |
| `src/Yaat.Sim/Data/ScenarioFileStamp.cs` | A file's stamp: `Of(text)` is the lower-case hex SHA-256 of the text's UTF-8 bytes (a byte order mark alone does not change it, a line ending does), `OfFile(path)` the stamp of the file as it is now, `Absent` ("absent") when there is none. `LocalScenarioStore.ComputeVersion` delegates to `Of`; the working-copy store and the sidecar writer compare it before they write. |
| `src/Yaat.Sim/Data/ScenarioSidecarFiles.cs` | `Read(store, artccId, scenarioId)`, `Merge(copyText, localSidecarPath)` and `Merge(copyText, localSidecarPath, sidecarText)` (the sidecar text already read, null for no file; the file is not read again, so the merge is of exactly the text an export carries and records; both go through `MergeReadText`) → `ScenarioMergedCopy`: a working copy merged with its scenario sidecar, the one read behind the Scenario Editor's open. The sidecar is the one file beside the working copy, `{store}/{ARTCC}/local/{id}.sidecar.json` (`LocalScenarioStore.GetScenarioSidecarPath`), named by the store's ARTCC and id, whatever the copy JSON names; the result carries the merged `Text`, each file's stamp as read (`CopyStamp`, `SidecarStamp`), `SidecarPath` (null when sidecar writing is off), the sidecar entries the copy lacks (`UnmatchedAircraft`, `UnmatchedGeneratorsEnabled`, which a save writes back) and `Warnings`. A reason in `ScenarioSidecarOff` (`NoPlace`: no local sidecar path, a text no working copy stands behind; `UnreadableSidecar`: an unreadable or writer-refusable file) turns sidecar writing off: the text is the copy's own, nothing is merged and `OffNote` says why; it never throws for a bad sidecar. `LocalScenarioStore.CopyLocalScenarioSidecar(artccId, sourceId, newId)` → `ScenarioSidecarCopyResult(Status, Message)` (`ScenarioSidecarCopyStatus`: Copied, NoSource, TargetExists, Failed) copies the source copy's local sidecar text unchanged to the new id's, never replacing an existing one and never throwing for a missing, unreadable or unwritable file. `FindBundled(artccsFolder, artccId, scenarioId)` finds the sidecar YAAT ships for an id (the file in the ARTCC's `Scenarios` folder, matched as the loader matches it), which the store seeds itself (`CreateWorkingCopy`, `CreateFreshCopyFromMirror`, from its `bundledArtccsFolder`) once into a new working copy. |
| `src/Yaat.Sim/Data/ScenarioSidecarLoader.cs` | Per-scenario sidecar from Data/ARTCCs/{ARTCC}/Scenarios/{scenario id}.json (activeRunways, kept as ActiveRunwayTokens with an empty-list NONE airport included and ActiveRunways derived from it, both null when the key is absent; studentLowestPosition, a level code; the scenario parts vfrArrivalGenerators, overflightGenerators, liveSession, aircraftGeneratorsEnabled, aircraft), SourcePath is the file read, keyed by the normalized scenario id; ARTCC folders and files visited in ordinal order so a duplicate id resolves the same everywhere; problems become Warnings. Each warning keeps its ARTCC: WarningsFor(artcc) is a load's own, WarningsOutside(artcc) every other (logged once per process by the server). `ReadOne(path)` → ScenarioSidecarFileRead (Status, Path, Sidecar, Stamp, Warnings) reads the one file the writer writes, the sidecar beside a working copy, as LoadAll reads each file, with the stamp of the text read; it never throws for a missing, unreadable or unparsable file. `ReadText(label, text, warnings)` reads a sidecar's text that did not come from a file under the ARTCCs folder (the one a Test in Room load carries) as each file is read, null when it does not parse. |
| `src/Yaat.Sim/Data/ScenarioSidecarMerge.cs` | Pure `Merge(scenarioJson, sidecar, warnings)`: folds a scenario sidecar's parts into the scenario JSON (generator lists replace the JSON's of the same kind; liveSession, enabled flags and aircraft fields win); returns the input string itself when there is nothing to merge; warnings are prefixed with the sidecar's path. The server calls it at a fresh load, and `ScenarioSidecarFiles.Merge` when the Scenario Editor opens a working copy. |
| `src/Yaat.Sim/Data/ScenarioSidecarSplit.cs` | Pure `Split(mergedJson, ScenarioSidecarKinds, warnings)` → `ScenarioSidecarSplitResult(CopyJson, Parts)`: the reverse of the merge, moving the requested kinds (`[Flags]` `ScenarioSidecarKinds`) out of a merged scenario into a `ScenarioSidecar` so merging the two gives the scenario back. The two generator lists round-trip in the typed view (each moves as the typed generator configs the loader reads, so a merge back writes every member, defaults included); every other part round-trips exactly. A part the merge could not have set (an item that is not an object, has no non-empty string id or shares its id, a wrong-typed value, a case-variant key) stays in the copy with a warning; the copy is the input string itself when nothing moves. No product caller yet. |
| `src/Yaat.Sim/Data/ScenarioSidecarWriter.cs` | `Write(path, ScenarioSidecar content, removeKeys, expectedStamp)`: the Scenario Editor's write of the sidecar beside a working copy (`{id}.sidecar.json` at `path`). Owns activeRunways, studentLowestPosition, liveSession, vfrArrivalGenerators, overflightGenerators, aircraftGeneratorsEnabled and aircraft: a null part keeps its key, a key goes only when named in removeKeys, every other key keeps its bytes; refuses an unparseable file and a case-variant owned key (ScenarioSidecarWriteStatus), and a file whose ScenarioFileStamp is no longer expectedStamp (ChangedOnDisk, before any byte; ScenarioFileStamp.Absent expects no file); every result carries the file's Stamp after the call. An edit goes through StoreFiles.WriteAtomically, a new file through StoreFiles.TryCreateAtomically, which never replaces a file that appeared meanwhile (that is ChangedOnDisk too). |
| `src/Yaat.Sim/Data/SidecarJsonText.cs` | Internal: a sidecar file's text with the spans of its top-level values, so a writer splices owned keys and keeps every other byte, the key order and the line ends; strict JSON, a repeated key throws. Shared by `AirportSidecarWriter` and `ScenarioSidecarWriter`. |
| `src/Yaat.Sim/Data/InitialContactTransferRule.cs` / `InitialContactTransferLoader.cs` / `InitialContactTransferCatalog.cs` | ARTCC/airport SOP exceptions for pilot initial-contact comm transfer, loaded from Data/ARTCCs/{ARTCC}/InitialContactTransfers/*.json. |
| `src/Yaat.Sim/Data/SectorSlices/SectorSliceIndex.cs` / `SectorSliceModels.cs` / `SectorArea.cs` / `SectorSliceLoader.cs` / `SectorSliceCatalog.cs` | ARTCC sector slices (center and TRACON sector shelves, default owners, TRACON flow rules), loaded from Data/ARTCCs/{ARTCC}/SectorSlices/index.json plus the GeoJSON beside it. `SectorSliceLoader.LoadAll` warns per malformed entry and never throws; `SectorArea.FlowFor(ActiveRunways)` picks a TRACON area's flow (null for a center area); `SectorSliceCatalog.SlicesAt(LatLon, ActiveRunways[, altitudeFt])` returns the slices holding a point, highest first; `SectorSlice.Holds(altitudeFt)` owns the band rule (both ends inclusive, an unlimited ceiling holds everything above the floor) that the optional altitude filter and the Radar's Ctrl+hover highlight share. Exposed as `NavigationDatabase.SectorSlices` (`Empty` in `ForTesting`). |
| `src/Yaat.Sim/Data/WakeDirectiveRule.cs` / `WakeDirectiveLoader.cs` / `WakeDirectiveCatalog.cs` | ARTCC static wake waivers and wake-advisory scoring directives, loaded from Data/ARTCCs/{ARTCC}/WakeDirectives/*.json. |
| `src/Yaat.Sim/Data/FieldElevationResolver.cs` | Resolves per-airport field elevation (AGL floor for display-floor gating); AcquisitionFloorAglFt stamp so a departure appears on display only once AGL>=100ft |
| `src/Yaat.Sim/Data/ARTCCs/` | User-submitted per-ARTCC data root (CustomFixes, FixPronunciations, GatePronunciations, ProcedurePronunciations, Airports, InitialContactTransfers, SectorSlices, WakeDirectives, Procedures, SurfaceTempData — see Data/ARTCCs/README.md). |
| `src/Yaat.Sim/Data/ARTCCs/{ARTCC}/SurfaceTempData/{FACILITY}.json` | Committed ASDE-X / SAAB SAID drawn geometry (restricted/closed areas + text, optionally filed into a numbered SET). Read by yaat-server's FacilityTempDataStore, which seeds every room from it and layers runtime controller edits on top. Authored by tools/build-surface-temp-data.py or exported from a live room via the client's Scenario menu. |
| `src/Yaat.Sim/Data/ARTCCs/ZOA/Procedures/koak-nimi.cifp` | Pinned KOAK NIMITZ SID (NIMI5): charted and flown, but dropped from the FAA CIFP at cycle 2605. Carries the published 315 deg initial turn that the ~12-month prior-cycle chain would otherwise lose. |
| `src/Yaat.Sim/Data/RadialConversion.cs` | Magnetic ↔ true radial at an anchor with its declination of record (ToTrue, ToMagnetic, Declination); shared by FrdResolver and NavigationCommandHandler.RadialToTrue |
| `src/Yaat.Sim/Data/LatLonParser.cs` | ERAM DDMM/DDDMM lat-long strings (//4220N/7110W) → lat/lon (CRR group locations) |
| `src/Yaat.Sim/Data/VideoMapMetadata.cs` | Video map metadata model |
| `src/Yaat.Sim/Data/VideoMapData.cs` | Video map data structures (lines, labels, filters); `VideoMapLine` carries its ERAM filter mask and BCG, `IsShownBy` the filter rule |
| `src/Yaat.Sim/Data/VideoMapParser.cs` | GeoJSON → VideoMapData; each line takes its feature's `filters` and `bcg`, else the file's `isLineDefaults` features' |
| `src/Yaat.Sim/Data/HttpFileCache.cs` | Shared vNAS download→disk cache: AlwaysRefetch (/api, no HEAD/Last-Modified) vs HeadLastModified (/Files) freshness, optional disk-TTL skip, network-failure fallback (reported as `HttpCacheResult.RefreshFailed`). Used by AirportLayoutDownloader, ArtccAirportResolver, ArtccConfigSource, ArtccConfigService (server), VideoMapService, TowerCabMapDownloader. |
| `src/Yaat.Sim/Data/CacheFile.cs` | The write of a cache file several processes share: a temporary file of the call's own, moved over the target with retries; false when the target stayed held open. Used by `HttpFileCache`, `VnasDataService`, `FaaAircraftDataService`, `NavDataPathResolver` and `CifpPathResolver` |
| `src/Yaat.Sim/Data/Vnas/VnasDataService.cs` | Downloads NavData protobuf + specs; serial-based cache; `VideoMapBaseUrl` is the config's tower-cab videomap base URL ("" when the config fetch failed), handed to `TowerCabMapDownloader` |
| `src/Yaat.Sim/Data/Vnas/NavDataPathResolver.cs` | NavData.dat resolve: vNAS cache, download, bundled fallback; `PinToBundled` (tests) reads the committed file and manifest alone |
| `src/Yaat.Sim/Data/Vnas/CifpPathResolver.cs` | Current AIRAC CIFP: cache, FAA download, bundled gz fallback, and the cycle actually resolved; `PinToBundled` (tests) reads the committed bundle and manifest alone, decompressed to a content-keyed temp file; supplementary = recency-capped chain of cached prior cycles, newest→oldest (retired/renamed procedures) |
| `src/Yaat.Sim/Data/Vnas/AiracCycle.cs` | AIRAC cycle calculator (epoch Jan 23 2025, 28-day); CyclesBetween() for the supplementary recency cap |
| `src/Yaat.Sim/Data/Vnas/VnasTrainingClient.cs` | Read-only data-api training client (`/api/training`, no token, 15 s per request): `GetScenarioSummariesAsync(artccId)`, `GetScenarioJsonAsync(id)`; a `VnasFetchResult<T>` tells a failed call from an empty answer |
| `src/Yaat.Sim/Data/Vnas/VnasArtccList.cs` | The vNAS ARTCC ids: a committed list, replaced on demand by `RefreshAsync` from data-api's `/api/artccs` (a very large body, streamed, keeping each id and facility name), cached in `scenarios/artccs.json` under `YaatPaths`; a failed refresh keeps the old cache |
| `src/Yaat.Sim/Data/Vnas/ArtccConfigSource.cs` / `ArtccConfigLoad.cs` | One ARTCC's vNAS config from data-api's `/api/artccs/{ID}` (no auth), cached at `cache/artcc/{ID}.json` under `YaatPaths`, the file `ArtccAirportResolver` also writes; it writes upper-case ids only, and an id that is not ASCII letters and digits is `NotFound` with nothing fetched. The copy is fresh for a TTL (the room's own ARTCC shorter than a neighbour) and the disk copy is kept indefinitely for offline use; a 200 body that does not parse leaves the good copy. `LoadAsync` returns an `ArtccConfigLoad` whose `ArtccConfigStatus` is Fresh, FromCache, NotFound, Unreachable or Unparseable, never throws on network, IO or JSON failure (cancellation still throws) and keeps I/O and parsing off the caller's thread; `TryGetCachedAsync` reads the disk copy only |
| `src/Yaat.Sim/Data/Vnas/ArtccPositionCatalog.cs` | The Scenario Editor's position-picker source: `ArtccPositionCatalog` lists an ARTCC's positions (own ARTCC first) and its one-hop neighbours' as `ArtccPositionRow`s (facility, position id, callsign, name, radio name, frequency in MHz, `ArtccPositionKind` Stars, Eram or Other, `IsNeighbour`); `Contains(artcc, facility, position)` checks a position is listed and `UnreadNeighbours` names neighbours that could not be read. `ArtccNeighbourLoader` takes ARTCC ids only (three letters starting with Z) and loads a few at a time |
| `src/Yaat.Sim/Data/Vnas/VnasConfig.cs` | Config API DTO |
| `src/Yaat.Sim/Data/Vnas/CacheManifest.cs` | Cache manifest tracking serials |
| `src/Yaat.Sim/Data/Vnas/AircraftSpecEntry.cs` | VNAS aircraft specs model; `Manufacturer` reads the file's ManufacturerCode, `TypeDescription` its Description and `Model` its ModelFullName |
| `src/Yaat.Sim/Data/Vnas/AircraftTypeCatalog.cs` | The retained AircraftSpecs types, for the Scenario Editor's autocomplete (`AircraftTypeEntry`: designator, manufacturer, model, wake category): `Initialize(specs)` is fed by `VnasDataService` and `TestVnasData` beside `AircraftCategorization`, one entry per designator (first row wins); `Search(prefix, limit)` by designator prefix, `IsKnown`, `WakeCategoryOf`; `Specs` gives every AircraftSpecs row it was fed, read-only (the registry type match's fallback); `IsEmpty` until fed (the live unknown-type warning is silent then). Tests install a catalog only through `ScopedOverride` |
| `src/Yaat.Sim/Data/Vnas/AircraftCwtEntry.cs` | VNAS aircraft CWT model |
| `src/Yaat.Sim/Data/Vnas/ArtccConfig.cs` | ARTCC config models (ArtccConfigRoot, FacilityConfig, PositionConfig, TcpConfig, StarsConfig, EramFacilityConfig with its EramGeoMapConfig list, etc.) |
| `src/Yaat.Sim/Data/Vnas/ArtccConfigResolver.cs` | Pure-function resolvers as extension methods on ArtccConfigRoot: ResolvePosition / ResolveTcpCode / ResolveEramCode / FindEramFacilityForSector / ResolveEramToStarsHandoffCode (Q2B-style ERAM→STARS prefix) / FindPositionByCallsign / FindTcpByCode / ExpandTcpShorthand / GetCoordinationChannels / GetAllAsdexAirports / GetAllTowerCabAirports / GetAllAccessibleStripBays (display set) / GetAllCommandTargetableStripBays (authorization set) / GetAccessibleStripBay(position, facilityId, bayName) / GetAccessibleStripFacilities (own + descendants + externalBays-linked) / GetAccessibleTdlsFacilities (own + descendants, with MemberFacilityIds for the consolidated parent page) / StarsViewingFacilities (a facility plus its descendant facilities with a STARS configuration or STARS position: who is shown a STARS conflict alert the facility owns) / GetConsolidationItems / GetConsolidationOwner / GetSidDepartureAltitude (what a bare CTO gives a SID departure from the transition's TDLS defaults: TdlsDepartureAltitude None / Maintain / ClimbVia) / GetSidTdlsTopAltitude (a bare CVIA's top: the SID's TDLS climb-via "EXC MAINT" altitude, else its TDLS initial altitude) / etc. Server's ArtccConfigService delegates to these; replay applier uses them via TrackResolver. |
| `src/Yaat.Sim/Data/Vnas/ArtccConfigResolver.Frequency.cs` | Partial of ArtccConfigResolver: FindPositionByFrequency / FindPositionsByFrequency (a shared frequency ordered: the student's position, the hinted facility, the airport's cab facility, the one above it, then load order; FrequencyListener) and GetSidTdlsDepartureFrequency |
| `src/Yaat.Sim/Data/Vnas/TdlsSidTopAltitude.cs` | Record struct (AltitudeFt, IsExceptMaintain): the top altitude ArtccConfigResolver.GetSidTdlsTopAltitude reads from a SID's TDLS config for a bare CVIA |
| `src/Yaat.Sim/Data/Vnas/ArtccAccessRecords.cs` | AccessibleBay, AccessibleFacility, AccessibleTdlsFacility (+ MemberFacilityIds), AsdexAirportInfo, TowerCabAirportInfo records used by the resolvers. |
| `src/Yaat.Sim/Data/Vnas/BeaconCodePool.cs` | Discrete-code allocator. AssignCode(BeaconFlight) picks at random, with a stream of the pool's own, a free code of the first of the flight's banks that has one (DrawFromBanks, a BeaconBankSet), or gives codes in order from the STARS banks set by ConfigureBanks (a Sequential session); both fall back to sequential 0001-7777 octal when no bank has a code, and it returns 0 only when no code is left. Tracks the codes in use (MarkUsed/Release, UsedCodes ascending); SimulationEngine.BeaconCodes.cs decides when one is taken or given up. IsAssignableCode is the single reserved-code gate for every assigning path: excludes non-discrete codes (ending in 00), the whole 7500-7777 block, the monitored VFR conspicuity codes (1202/1203/1255/1276/1277), and the DoD 5000-5062 block. Callers: ScenarioLoader.AssignSpawnBeacons (post-load pass, after banks are configured), AircraftGenerator (ADD and generator spawns), SimulationEngine (filing, recycle, a replayed generator spawn). SimulationWorld.GenerateBeaconCode (RANDSQ) reuses only the IsAssignableCode gate. NextCandidate/BankCursors + RestoreCursors and DrawState + RestoreDraw round-trip the cursors and the random stream through snapshots. |
| `src/Yaat.Sim/Data/Vnas/CifpDataService.cs` | FAA CIFP zip download/extract per AIRAC cycle |
| `src/Yaat.Sim/Data/Vnas/CifpAirportIndex.cs` | Once-per-file byte-range index of each airport's section-P records of any area (`SUSAP`, `SPACP`, `SCANP`, …; list of ranges — some airports are split); the airport-scoped CifpParser entry points read through it instead of streaming the whole file. `IsAirportRecord` / `IsNavaidRecord` / `IsUsaRecord` are the area-agnostic record tests the parser and `CustomProcedureLoader` share; `HasAirport` asks whether a file holds an ident |
| `src/Yaat.Sim/Data/Vnas/CifpParser.cs` | ARINC 424 parser: approaches (subsection F), SIDs (D), STARs (E), airport magnetic variation (A), navaids with their station declination (D, PN: ParseNavaids -> CifpNavaid, ParseNavaidSet -> CifpNavaidSet, which also keys every navaid by identifier, ICAO region and NDB or VHF; VOR, VORTAC, TACAN, DME, ILS/DME and NDB, the position of a record with no VOR read from its DME field), airport runways (G) and localizers (I) in one pass (ParseRunwayEnds -> CifpRunwayEnds: per-END landing threshold elevation, the glidepath datum NavData has no per-end value for, per-END ILS category 1-3 for the hold-short standoff rule, and per-localizer magnetic variation (columns 91-95) for LocalizerDeclinations); FAF fixes, terminal waypoints; ParseEnrouteWaypointTypes: enroute waypoint (EA) records, any area, to ident → ARINC 424 waypoint type (W RNAV, C, R, V; a W never hides a non-W), which feeds `NavigationDatabase.IsRnavOnlyWaypoint`; Approach runway extracted via RunwayIdentifier.FromApproachId (shared with InterceptCoursePhase.GetRunwayHeading); ParseTerminalWaypoints: per-airport section-C waypoints for RF center fix + leg fix resolution, and command-argument fixes (NavigationDatabase.TryGetTerminalWaypoint) |
| `src/Yaat.Sim/Data/Vnas/CifpModels.cs` | CIFP data models: CifpApproachProcedure, CifpSidProcedure, CifpStarProcedure (each with a `RouteKind`, a `ProcedureRouteKind` of Conventional, Rnav or RadarVector, from the ARINC 424 route-type column of its legs: 1/2/3 conventional, 4/5/6 RNAV, SID T/V radar vector), CifpLeg, CifpTransition; CifpNavaidRef (a leg's recommended-navaid ICAO region plus NDB or VHF kind, from CifpLeg.RecommendedNavaidRegion and RecommendedNavaidSection); CifpNavaid.Region; CifpLeg: ArcRadiusNm, ArcCenterLat/Lon (RF), RecommendedNavaidId, Theta, Rho (AF), FixLat/FixLon (CIFP terminal-waypoint coords); CifpLegExtensions.ResolveFixPosition: leg fix -> position, CIFP coords first then NavigationDatabase (covers CNFs absent from vNAS NavData) |
| `src/Yaat.Sim/Data/Vnas/CrossingRestrictionLabel.cs` | Formats a CifpAltitudeRestriction/CifpSpeedRestriction into ≥/≤ FL-aware label lines (`BuildLines`) or the same lines as latency-marked tokens (`BuildTokenLines`) for the "Show nav route" overlay; server-side, fed into NavRouteFixDto.RestrictionLines/RestrictionTokens by DtoConverter |

CIFP column-offset details belong to the CIFP-reference section of `CLAUDE.md` and `reference/cifp/`, not here.

## Lifecycle & the singleton

`NavigationDatabase` is a sealed class with a mutable static instance. Three production-facing entry points and a test helper:

| Member | What it does |
|---|---|
| `Initialize(navData, cifpFilePath, artccsBaseDir?, supplementaryCifpFilePaths?)` | Constructs the instance and stores it as the **process-wide default** (`DefaultSlot`). |
| `SetInstance(db)` | Replaces the process-wide default directly (used by tests and re-init). |
| `SetTestDefaultLoader(loader)` | Registers a test assembly's loader, run at most once (`Lazy`, `ExecutionAndPublication`) on the first read that finds no override, no filled holder and no installed default; its result becomes the default, so a later `SetInstance` still replaces it. Each yaat test project registers one (`ModuleInit`, the real navdata). |
| `ScopedOverride(db)` → `IDisposable` | Sets a **thread-local (`AsyncLocal`) override** visible only to the current async context; disposing restores the override it replaced (so scopes nest), falling back to the default when there was none. |
| `OpenTestHolder()` → `IDisposable` | Opens an empty **per-test holder** (`AsyncLocal` reference) in the current async context; a test framework hook calls it before each test. |
| `SetTestInstance(db)` | Places `db` in the open per-test holder. **Throws** `InvalidOperationException` when no holder is open in this execution context. |
| `ForTesting(...)` | Builds a hand-seeded instance (no NavData/CIFP file load) for unit tests. Private parameterless ctor, public static factory. |

Resolution order, in `NavigationDatabase.cs` `Instance` / `InstanceOrNull`:

- `Instance` → `InstanceOrNull ?? throw`; `InstanceOrNull` → scoped override → per-test holder's instance (when one is open and filled) → process-wide default → the registered test loader's result, when one is registered. **Throws** `InvalidOperationException` if none is set.
- `InstanceOrNull` resolves in the same order, loader included, so a null check and an `Instance` read agree. Returns `null` instead of throwing — use it when the lookup is best-effort and the caller has a fallback.

Picking the wrong accessor either crashes a best-effort lookup or silently no-ops a required one. `Instance` is the right call
when the sim genuinely cannot proceed without nav data; `InstanceOrNull` is for UI/speech paths that degrade gracefully.

**Production wiring** is in yaat-server `ServerApp.cs` — after `VnasDataService.InitializeAsync()` and
`CifpDataService.InitializeAsync()` download/cache the data:

```
NavigationDatabase.Initialize(vnasData.NavData, cifpService.CifpFilePath, supplementaryCifpFilePaths: cifpService.SupplementaryCifpFilePaths);
var cifpData = CifpParser.Parse(cifpService.CifpFilePath);
ApproachGateDatabase.Initialize(cifpData);
```

Note the order: `ApproachGateDatabase.Initialize` reads `NavigationDatabase.Instance` internally, so
the nav DB must be initialized first.

### What the constructor builds

`NavigationDatabase(navData, cifpFilePath, artccsBaseDir?, supplementaryCifpFilePath?)` runs, in
order: `LoadCifpRunwayEnds` (see below — it must precede `BuildIndex`, which stamps the elevations onto runway ends),
`BuildIndex` (airports/fixes/runways/airways, eager), `BuildProcedureIndex` (SID/STAR bodies + transitions, eager),
`LoadCifpNavaids` (supplements `_navDb` with VOR, VORTAC, TACAN, DME and NDB navaids from CIFP; an ILS/DME is parsed but never loaded), then the per-ARTCC user-data loads (`LoadCustomFixes`,
`LoadFixPronunciations`, `LoadGatePronunciations`, `LoadProcedurePronunciations`, initial-contact transfers, sector slices, wake directives, taxi routes, avoid-taxiways), then `AllFixNames`. CIFP
**procedures** (SIDs/STARs/approaches) are *not* loaded here — they parse lazily per airport on first access (see below).

### Runway end elevations come from the CIFP

The vNAS NavData carries **one elevation per airport**, so `RunwayInfo.Elevation1Ft`/`Elevation2Ft` used to be field elevation
on both ends. A glidepath is referenced to the **landing threshold** of the end being flown to (AIM 5-4-5.m.5(c): the TCH is "the
height of the glide slope above threshold"), so on a sloped runway that put the whole final approach off by the runway's rise —
140 ft at KASE, whose RWY 15 threshold is 7,680 ft and RWY 33 is 7,820 ft.

`CifpParser.ParseRunwayEnds` reads the CIFP airport-runway records (section `P`, subsection `G`) and
`ThresholdElevationFt` stamps each end during `BuildIndex`, keyed by ICAO id with a `K`+FAA-id fallback and falling back to
airport elevation whenever the CIFP has nothing (no CIFP loaded, non-US airport, omitted runway). Nothing downstream changed:
`ctx.FieldElevation` is already `runway?.ElevationFt`, so the glidepath, flare and touchdown altitude all follow.

Note this is the *threshold* elevation, not TDZE (the highest point in the first 3,000 ft). TDZE is the reference for
approach minimums; the glidepath's datum is the threshold, which is what the CIFP field gives.

The same pass (`ParseRunwayEnds` returns a `CifpRunwayEnds`) reads the CIFP localizer records (subsection `I`) into each runway end's ILS category: `NavigationDatabase.LocalizerCategory(airport, end)` answers 1, 2 or 3 for CAT I, II or III, null for an end with no localizer or a localizer only (category 0). An end served by more than one localizer takes the highest.

Only an ILS localizer record counts: LOC, LDA and LPV approaches add nothing. The hold-short standoff rule reads the category, the threshold elevation and the runway's length and width (`RunwayStandoffInputs`, [hold-short-placement.md](ground/hold-short-placement.md)).

`artccsBaseDir` defaults to `{AppContext.BaseDirectory}/Data/ARTCCs`; pass an empty string to skip per-ARTCC loading entirely
(many tests do). `supplementaryCifpFilePath` is only retained if the file exists and differs from the primary CIFP path
(`NavigationDatabase.Initialize`); otherwise it is dropped to `null` and the supplementary fallback is disabled.

## The xUnit singleton-race hazard

The singleton is mutable static, and xUnit runs test classes in parallel by default. This produces a documented flake class.

`TestVnasData.EnsureInitialized()` is the safe entry point for any test that needs real nav data. It
populates six static singletons once per process (under a lock) — `AircraftCategorization`, `WakeTurbulenceData`,
`FaaAircraftDatabase`, `AircraftProfileDatabase`, `AircraftSiblingMap`, and the `AircraftPerformance` profile-correction adapter —
and then **always re-sets** `NavigationDatabase.SetInstance(navDb)` on every call (the re-set is outside the one-time lock block). The always-re-set is deliberate: other test
classes (parser tests) swap in synthetic `ForTesting()` databases via `SetInstance`, so a later `EnsureInitialized()` restores
the real one. `EnsureInitialized()` itself is idempotent and safe for parallel execution.

`TestVnasData.NavigationDb` uses **double-check locking** and only publishes the instance after CIFP has
also resolved. The guard exists so a concurrent test class can't observe a partially-initialized DB that has NavData but no CIFP
path (which would make every procedure lookup silently return empty). Both resolve pinned to the committed `TestData` NavData and CIFP (`PinToBundled`), never the user cache or the network ([test-harness.md](test-harness.md), "Data resolution").

Two mutation patterns, two scopes:

- **`ScopedOverride(db)`** — the preferred test pattern. `using var _ = NavigationDatabase.ScopedOverride(TestVnasData.NavigationDb);`
  installs a thread-local override that disposes back to the default. It does not leak across test classes, so it does **not**
  need the serializing collection.
- **`OpenTestHolder()` + `SetTestInstance()`** — the per-test form for a test assembly that runs its collections in parallel (yaat-server's tests: an assembly-level xunit hook opens the holder before each test and the harness fills it). The holder is a shared reference, so an instance set inside an async helper is still visible to the test body after the helper returns, and parallel tests never see each other's. See [test-harness.md](test-harness.md#per-test-navigation-database-yaat-server-tests).
- **`ForTesting()` + `SetInstance()`** — mutates the process-wide default and **leaks into parallel test classes**. Any test that
  does this must join the `[Collection("NavDbMutator")]` collection (`NavDbMutatorCollection.cs`), which serializes those tests so
  they don't stomp each other or a concurrent reader.

Symptom of getting this wrong: a test that passes in isolation but flakes in the full suite, typically a value mismatch where one
call returned the default fallback and the next returned loaded data. If you see that, confirm the racing class calls
`EnsureInitialized()` in its constructor (or uses `ScopedOverride`) before any test-method body runs. See `tests/Yaat.Sim.Tests/ModuleInit.cs`
for the assembly-load warm-up and [e2e-tdd-issue-debugging.md](e2e-tdd-issue-debugging.md) for the broader replay-test harness.

## Identifier normalization: FAA ↔ ICAO

CONUS airports have both an FAA id (`OAK`) and an ICAO id (`KOAK`), and Hawaii, Alaska, Guam and Puerto Rico have an ICAO id that is not `K` + the FAA id (`PHNL`/`HNL`, `PHOG`/`OGG`, `PANC`/`ANC`, `TJSJ`/`SJU`); scenario files and vNAS data use the forms interchangeably. The navdata's ICAO/FAA pairs are the source of truth, and the helpers read them:

- `NormalizeAirport(code)` — static; uppercases, trims and returns the **published FAA id** through the loaded instance's pairs (`KOAK` → `OAK`, `PHNL` → `HNL`, `TJSJ` → `SJU`). An id the navdata does not pair, or any id while no navdata is loaded, falls back to stripping a leading `K` only when the length is exactly 4. It reads the already-installed instance and never runs the test loader, so it is safe while a database builds.
- `AirportIdsMatch(a, b)` — true when both `NormalizeAirport` to the same id, so an ICAO/FAA pair is one airport whatever the non-K form; empty/null never matches. The former instance-side `AirportIdsMatchResolved` is gone: the static one does its job.
- `AirportKey(code)` (private) — the same mapping read from *this* instance's `_airportFaaIds`. Every airport-keyed table inside `NavigationDatabase` (procedure caches, custom procedures, gate pronunciations, magnetic variation) is keyed by it, so a key written while a database builds is the key its reads use, whatever instance is installed.
- `TryResolveAirport(input, out canonicalId)` — looks the trimmed-uppercased input up in `_airportCanonical`, which maps every recognized FAA and ICAO id to the airport's canonical form (ICAO when published, FAA fallback otherwise). Returns `false` for unknown airports — callers should reject rather than store an unrecognized code.
- `TryResolveFaaId(input, out faaId)` — the inverse: resolves any recognized form to the **published FAA id** via `_airportFaaIds`. Airports with no published FAA id (most foreign fields) are deliberately **absent** from the map, so the call returns `false` and callers fall back to the identifier as filed — matching CRC's display behavior. Use this wherever an FAA id is being *displayed*, e.g. `AutoScratchpadResolver` filling the STARS scratchpad slot.

  `NormalizeAirport` reads the same pairs but falls back to a K-strip instead of returning false.

  > `NavigationDatabase.ForTesting` seeds `_airportFaaIds` from the recognized-airport keys by a plain K-strip. Tests built on `ForTesting` therefore get the K-strip approximation, not published FAA ids; tests that need the real mapping must use `TestVnasData`.

Other FAA-keyed or ICAO-keyed consumers follow the same pairs rather than their own K-strip: `AirportLayoutDownloader.ToFaaCode` (the layout download and cache key, `HNL` for `PHNL`), `MetarParser.ToIcao` and `RoomContextFactory.ToIcao` (the METAR station and room id, `PHNL` for `HNL`), `AirportAirlines.NormalizeAirportId`, `ApproachGateDatabase` (keys through `NormalizeAirport`), `ScenarioLoader`'s primary-approach inheritance (`AirportIdsMatch`), `ConflictAlertDetector` and the server's live-traffic filter, SWIM slicer and STARS facility-prefix lookup.

A new consumer that needs an FAA key calls `NormalizeAirport` / `TryResolveFaaId`, and one that needs an ICAO key `TryResolveAirport`; it never re-derives either with a `K` prefix.

Beyond the canonical map, several lookups still try the id as given, then the `K`-stripped or `K`-prefixed twin inline: `GetAirportElevation`, `GetAirportName`, `HasRunwayAtLeast`. `GetRunway` does **not** carry that fallback — it does a single direct lookup and returns `null` on a key miss, so `ApproachGateDatabase.Initialize` and `ConflictAlertDetector.BuildCorridors` retry under the airport's canonical id (`HNL` → `PHNL`) and then `K` + the id.

The CIFP loaders resolve the ident the file holds an airport under with one helper, `CifpIdent(path, airport)`: the navdata canonical id (`PHNL` for `HNL`, `KOAK` for `OAK`), else the id as given (a bare LID such as `12J`, which the CIFP files without a `K`), else `K` + a 3-character id; the first with records in that file wins (`CifpAirportIndex.HasAirport`).

`LoadSids`/`LoadStars`/`LoadApproaches`, the magnetic-variation and terminal-waypoint loaders and the supplementary-cycle readers all go through it.

### A bare id shared by an airport and a navaid is the navaid

About 450 airport FAA ids are also CIFP navaid ids (`SAC`, `OAK`, `LKV`). `GetFixPosition` resolves such a bare id to the **navaid**, including for an airport whose only id is its FAA id (`AZN`, `HEY`, `HGT`, `TNV`); for those, the index build adds `K<id>` as the airport's name when that key is otherwise free (user ruling 2026-09-28), so `DCT KHEY` reaches Hanchey and `DCT HEY` the HANCHEY navaid.

A standalone TACAN or DME wins a bare id the same way: `DOB` is the DME, and the FAA-only airport keeps its K-form (`KDOB`). An ILS/DME never enters this contest, being no fix.

So `DCT SAC` flies to the SACRAMENTO VORTAC and `DCT KSAC` to Sacramento Executive; scenario spawns and paths written with a bare colliding id sit on the navaid (LKV is 20.5 nm from its field, SAC 4.97 nm).

A caller that means the airport never relies on `GetFixPosition` alone:

- **`GetAirportPosition(id)`** takes the FAA or ICAO form and returns the airport reference point. Weather and METAR interpolation, the tower list, visual acquisition, the generators, auto-delete, the live-traffic scope and the SWIM slicer use it.
- **`GetFixOrAirportPosition(name)`** is `GetFixPosition` falling back to `GetAirportPosition`, and **`FrdResolver.ResolveLocation`** is the FRD form of the same. They are for fields that name a location: typed `WARP`, ERAM/CRC location fields, scenario spawn and position fields, radar markers, the measure tool, the distance reference, the client's automation centre tools and the live-traffic filter centre. Never use them for a token a pilot flies.
- **Route tokens are always fixes** (user ruling 2026-09-28). A US flight plan's route field never names its own airports: `NIMI6 OAK V6 SAC` to KSAC ends at the SACRAMENTO VORTAC, with "direct the field" implied after it, and a first token `SAC` from KSAC is the SACRAMENTO VORTAC. Only the explicit ICAO form (`KSAC`) in a route is the airport. Route callers resolve every token with `GetFixPosition` / `ResolveFixOrFrd`. A bare letter id of an ICAO airport that names no navaid or fix is no fix at all (below).

### A bare letter id of an ICAO airport is no fix

A fix token names an airport only by its ICAO id (`KPAO`). `BuildIndex` (`IndexAirportFaaFix`) leaves the pure-letter FAA id of an airport that has a different ICAO id (`PAO`, `CCR`) out of `_navDb` and records it in `_icaoAirportLetterIds`. So `GetFixPosition`, `AllFixNames` and `GetFixTuples` do not know it, while `GetAirportPosition` and `TryResolveAirport` do. An FAA id with a digit (`O27`) and the id of an airport with no ICAO id (`HEY`) stay indexed.

Such an id still names a fix in two cases:

- A NavData fix of the same ident within `MaxAirportLetterIdFixOffsetNm` (1 NM) of the airport takes it (`IAD`), the nearest when several do (`IndexFixes`). A farther fix (the `CCR` fix near KCCR) or a foreign one never does.
- A CIFP navaid of a US region takes it (`SAC`). A foreign-region navaid never does (`PlaceNavaid`).

A typed command refuses the bare id as any unknown fix. A filed-route or CIFP-leg token that does not resolve is dropped with a log warning. An ODP leg naming a fix the navigation data lacks refuses the departure (`OdpRouteResolver.RefuseUnknownLegFix`).

## Procedure-version resolution

Published procedures carry a version digit (`BDEGA4`, `CNDEL5`) that increments each AIRAC cycle. A scenario filed against an
older cycle must still resolve. `StripTrailingDigits(s)` trims trailing digits down to the base
name **but preserves at least 2 characters** (`end > 2` guard); it returns the input unchanged if there are no trailing digits.

- `ResolveSidId(rawId)` / `ResolveStarId(rawId)` (`:729` / `:773`) — return the input if it's an exact key in the SID/STAR-body
  index; else strip the version digit and scan for a key whose base name matches (`CNDEL5` → `CNDEL6`); else `null`. **A raw id
  that is not an exact key resolves only when it ends in exactly one version digit** (`HasSingleVersionDigit`): a digit-less
  identifier, or one with a longer digit run such as the FRD `SFO145002` or the fix-radial `SFO145`, returns `null`, so an FRD
  off a VOR is never read as a version of the SID named after it (`SFO5`). `ScenarioValidator` skips tokens by the same helper.
- `FindSidInList` (`:942`) / the inline STAR equivalent in `GetStar` (`:965`) apply the same exact-then-base-name fallback against
  the parsed **CIFP** procedure list.

The climb-via top altitude follows the same rule: `ArtccConfigResolver.GetSidTdlsTopAltitude` tries the exact SID name in the TDLS SID lists first and only when no entry of that name yields a value tries another version of the same SID (the name without its trailing version digits), and `NavigationCommandHandler.FiledSidTransition` finds the filed SID token by exact match first, else by the first token that ends in a single version digit and shares the base name (a bare fix or navaid such as `OAK`, or an FRD such as `OAK090010`, never matches `OAK7`).

An exact-ID lookup that bypasses these resolvers will silently miss the current cycle's procedure whenever the scenario filed an
older version.

**Command-only version-less escape valve.** Do not extend `ResolveSidId`/`ResolveStarId` to resolve a bare, digit-less base name
(`TEJAS`) globally — STARs are named after their first fix, so a global version-less resolver would mis-classify a bare fix token
as a STAR and expand the whole procedure inside `RouteExpander`/`ScenarioLoader`/`ScenarioValidator`. For controller/pilot commands
that should accept a short STAR name (e.g. `JARR`), resolve explicitly via `NavigationDatabase.ResolveCommandStarId(airport, rawId)`
(`ResolveApproachId`; CIFP first, then NavData bodies, returns the input unchanged on no match) before calling the strict lookups — the `JARR`
handler (`NavigationCommandHandler`) and `AircraftGenerator` do this. `DVIA` self-resolve scans the *filed route* (already-versioned
names) with the strict `ResolveStarId`, so it doesn't need the loose form.

### Procedure resolution has three tiers

A procedure's coded legs can be absent from the *current* FAA CIFP while a scenario still files it — either the procedure was
retired, or (like the NIMITZ SID at KOAK) it is still charted but simply missing from the CIFP dataset. `GetSid` / `GetStar` /
`GetApproach` search, in order:

1. **Current FAA cycle** — the normal case; `source` out-param is `null`, no advisory.
2. **ARTCC-supplied fragment** (`Data/ARTCCs/{ARTCC}/Procedures/*.cifp`) — see below.
3. **Supplementary chain** of cached prior AIRAC cycles — see below.

Tiers 2 and 3 return a `ProcedureSource(Kind, Label)` via the `out` overload, which drives the instructor advisory
(`CommandDispatcher.ProcedureSourceAdvisory`). `Label` is the ARTCC id for `ArtccCustom` and the AIRAC cycle id for `PriorCycle`.

### ARTCC-supplied CIFP fragments

The chain in tier 3 is bounded twice over: by **time** (~12 months of cycles) and by **place** (only cycles this machine has
cached — a fresh server has one). A committed fragment is neither. `CustomProcedureLoader.LoadAll(artccsBaseDir)` indexes
`Data/ARTCCs/{ARTCC}/Procedures/*.cifp`, and `NavigationDatabase.LoadCustomProcedures` (called from the constructor, after
`BuildProcedureIndex`) parses each **eagerly** into `_customProcedures`, keyed by normalized airport.

A fragment is verbatim ARINC 424 records copied out of a published cycle — `CifpParser` reads it exactly as it reads a full
cycle file, so there is no second parser and no schema to drift. Generate one with `tools/stash-procedure.py`; never by hand.
Full authoring guide: [`src/Yaat.Sim/Data/ARTCCs/README.md`](../src/Yaat.Sim/Data/ARTCCs/README.md#procedures).

Two behaviors worth knowing:

- **Shadow warning.** Loading warns when the current cycle already publishes a fragment's procedure — the fragment can never win
  (tier 1 precedes it) and should be deleted.
- **NavData-side registration.** vNAS NavData and CIFP are *separate* stores: NavData holds the flat SID/STAR fix-name bodies that
  drive `ResolveSidId` → `RouteExpander` → route-string parsing and autocomplete, while CIFP holds the typed flyable legs. A
  fragment supplies the CIFP side; for a procedure vNAS does **not** carry, `RegisterCustomSidOnNavDataSide` /
  `RegisterCustomStarOnNavDataSide` also derive a body (`LateralFixes` of the common legs, fix-less heading legs dropped, adjacent
  duplicates collapsed) plus its real CIFP enroute transitions. This is skipped entirely when `ResolveSidId`/`ResolveStarId`
  already resolves — **live vNAS data is never shadowed** — and it never synthesizes vNAS-style `[OAK, X]` routing hints.

`ApproachGateDatabase.Initialize(primary, additional)` takes the fragment parse results as its second argument
(`NavigationDatabase.CustomProcedureFilePaths` → `CifpParser.Parse`), so a pinned approach's FAF still yields a real gate distance
instead of the 7.0 nm default.

### Supplementary CIFP chain for retired procedures

`GetSid` / `GetStar` / `GetApproach` fall through to the **supplementary chain**
(`_supplementaryCifpFilePaths`, newest→oldest cached prior cycles) and resolve from the most recent cycle that still carries the
procedure, logging a warning and returning the source cycle id via the `out ProcedureSource? source` overload (which drives the
instructor advisory). The chain is the cached prior AIRAC cycles within a recency cap (`CifpPathResolver.MaxSupplementaryLookbackCycles`
= ~1 year), assembled by `CifpDataService` into `SupplementaryCifpFilePaths` — the app caches each cycle it downloads, so this
auto-accumulates with no shipped data. Resolving newest-prior-only (the old single-path behavior) missed procedures retired more than
one cycle ago even when older cached cycles still had them. Production wires `cifpService.SupplementaryCifpFilePaths` (`ServerApp.cs`);
a bare `new NavigationDatabase(navData, cifp, artccsBaseDir: "")` in a test passes an empty chain, so a retired SID returns `null`
there. Tests never read the user's cache of prior cycles: `TestVnasData`'s chain is the committed bundle alone, and a test that needs an older cycle builds its chain from committed files and skips when none is committed. (`IssueN513sjNimiRvSidCifpMissTests` exercises the empty-chain degradation; `IssueN513sjNimi6PriorCycleChainTests`
exercises the chain walk recovering NIMI5's published 315° heading; `CustomProcedureResolutionTests` covers the fragment tier.)

The chain is **skipped when the current cycle lists zero procedures of that kind at the airport** (and a current CIFP is actually
loaded — with none, the chain is the sole source). It exists to resolve version drift in procedures the airport still publishes;
an airport with no SIDs at all (HDN) never had a version to drift from, and each chain miss is a full linear scan of every cached
prior-cycle file — a burst that blew the server tick budget when route tokens were probed at procedure-less fields.
(`SupplementaryChainSkipTests` pins the skip per kind.)

> Tests that assert on *unresolvable*-procedure behavior must pass `artccsBaseDir: ""`. The shipped ZOA NIMITZ fragment resolves
> `NIMI5`/`NIMI6` at KOAK in production, so a test that constructs a `NavigationDatabase` with the default ARTCC dir will no longer
> see the degradation path. Both NIMI test classes now pass `""` explicitly for this reason.

### Lazy per-airport CIFP cache

`GetSids`/`GetStars`/`GetApproaches` parse the CIFP file for an airport on first access and cache the result in a
`ConcurrentDictionary` keyed by the instance's `AirportKey` (the FAA id). The first access per airport
pays the parse cost; the cache lives for the process lifetime with no invalidation on AIRAC change mid-run.

That parse no longer streams the whole ~50 MB file: the airport-scoped parsers (`ParseSids`/`ParseStars`/`ParseApproaches`/
`ParseTerminalWaypoints`/`ParseAirportMagneticVariation`) read through `CifpAirportIndex.ReadAirportLines(path, icao)`, which
scans each CIFP file **once per process** (keyed by path + length + mtime) into per-airport byte ranges of its section-P records (every area: `SUSAP`, `SPACP`, `SCANP`, …, so Pacific and Alaska airports get approaches, SIDs, STARs and terminal fixes) and
then seeks straight to them. Most airports are one contiguous block; ~180 in the FAA file are split in two, so an airport maps to a
list of ranges. The whole-file parsers (`Parse`, `ParseRunwayEnds`, `ParseNavaids`) still stream the file.

`ParseNavaidSet` (`ParseNavaids` returns its `ByIdent`) reads the VHF/NDB records of section D and the terminal NDBs of section PN, of every area, into `CifpNavaid` (position, name, type (`VOR`, `VORTAC`, `TACAN`, `DME`, `ILS/DME`, `NDB`), the station declination from columns 75–79 with `G`/`T` read as 0, and `IsUsaArea`, and `Region`, the ICAO region of columns 20–21); the first record for an ident wins. The same pass also keeps every navaid by (ident, region, NDB or VHF) in `ByRegion`, the first record of a key winning, so the navaids that share an ident (`MF` is an NDB in K4 and another in K5) stay apart; a terminal NDB that duplicates an enroute one is the same entry. A navaid of another area only fills an ident nothing holds yet, so a USA-area navaid wins an ident clash (`TRI` is Tri-Cities, not Piarco; `PNA` is Pinedale).

A record's position is the VOR's when it has one, else the DME's, so a standalone TACAN or DME (no VOR) loads; `ClassifyNavaid` types a no-VOR record by its ranging class (`T`/`M` TACAN, `D` DME, `I` ILS/DME), and a no-VOR record of any other class is skipped. `LoadCifpNavaids` places TACAN and DME as named fixes (spoken "{Name} TACAN", "{Name} DME") but drops every `ILS/DME`: its ident is the localizer's and its name the airport's, so nothing may resolve to it. A TACAN counts as a radial navaid; a DME never does, so FRD anchors (`FrdResolver`) and the solo advisory's VFR reporting points (`SoloAdvisoryModel.IsReportingPoint`) leave DME out, and reporting points leave TACAN out too. `IsDmeRadialNavaid` is true for a navaid whose capabilities give both a radial and a distance (VOR/DME, VORTAC, TACAN), the kind the route composer anchors an FRD on, within its service volume.

`NavigationDatabase.GetStationDeclination(navaidId)` returns it (east positive), `GetStationDeclination(navaidId, navaidRef)` returns the one of the region and kind a procedure leg names. `GetLocalizerDeclination(airport, localizer)` returns a localizer's own variation from its CIFP record (columns 91–95 of the airport localizer record). `GetPublishedCourseDeclination(navaid, navaidRef, airport, fix)` is the one declination every published approach, procedure-turn and hold course converts with: the keyed station declination (when the leg names a region and kind), the ident's first USA-record station declination, the localizer's declination (a course referenced to a localizer of the airport), the airport's variation of record, then the modelled declination. Typed idents (FRD anchors, JRADO/JRADI, `HoldFlyout`) pass no `navaidRef`.

### Terminal waypoints in command arguments

`GetFixPosition(name, FixResolutionContext)` is the lookup for a fix typed in a command addressed to an aircraft: `GetFixPosition(name)` first (NavData, then the military route points, so they always win), then the CIFP terminal waypoints (section C) of the aircraft's destination, then its departure, through `TryGetTerminalWaypoint(airport, ident, out pos)`. No other airport is searched; an unknown name still returns null and the command is refused. The context is `FixResolutionContext(Destination, Departure)` (`FixResolutionContext.From(flightPlan)`, `None` for no fallback), threaded through `CommandParser.Parse`/`ParseCompound`, `CommandSchemeParser`, `CompoundPolicy` and `FrdResolver.Resolve`. `ParseTerminalWaypoints` results are cached per airport (lazily, like the procedure caches). STAR body fixes and airway fixes stay context-free: they come from procedure and airway data.

## Route expansion (`RouteExpander`)

`RouteExpander.Expand(route, navDb, includeAllTransitionsOnMismatch = true)` splits the route on spaces and
walks tokens left to right. For each token it tries, in order:

1. **SID** — `navDb.ResolveSidId(rawName)` matches → emit the SID body from the join point, then resolve the transition (`ExpandSid`; see RV-SID section below).
2. **STAR** — `navDb.ResolveStarId(rawName)` matches → emit body from the join point (`ExpandStar`).
3. **Dot-airway** — `FIX.AIRWAY` (e.g. `PORTE.V25`) → emit the head fix, then the airway segment from that fix to the next
   non-numeric token.
4. **Bare airway** — token is a known airway id → expand from the previously emitted fix to the next non-numeric token.
5. **Plain fix** — emit as-is.

Adjacent duplicates are collapsed (`EmitDeduped`). Numeric tokens (altitude/speed constraints like `050`, `250`) are skipped
(`double.TryParse` guard at `:49` and in `FindNextNonNumericToken`).

`ExpandSid` joins at the fix emitted before the SID. A fix in the SID's body: emission resumes after it, then the transition as usual. Otherwise a fix in the transition the next token names: only that transition's fixes after it, and no body. Otherwise (a fix on neither, one found only in a transition the next token does not name, or nothing emitted yet) the whole body. The SID's `ProcedureSpans` span starts at the join fix.

`ExpandStar` (`:177`) finds the join point: if the preceding emitted fix appears in the STAR body, emission resumes after it;
otherwise it checks the STAR's transitions for the join fix and emits the remaining transition fixes plus the full body.

`RouteChainer.AppendRouteRemainder` and `AppendFiledRouteRemainder` expand the filed route from the matched token, not after it, so a direct to the fix a STAR, airway or military route starts at gets the whole procedure; a token that expands as something other than the fix is left out and only the tokens after it expand.
`ExpandAirwaySegment` is **bidirectional** — it walks the airway fix list forward or backward depending on whether the
from-fix precedes or follows the to-fix.

### Airways are kept as fragments

NavData holds several records for one airway id (V23, V20 and V35 among them), and no two records of one id share a fix, so `BuildIndex` keeps every record as its own fragment, in file order, and never splices them. `GetAirwayFragments(id)` returns the fragments; `GetAirwayFragmentWith(id, fix)` the first one holding a fix and `AirwayContainsFix(id, fix)` asks whether any does. `ExpandAirwaySegment` walks the first fragment that holds both fixes, so a segment inside one record expands (V23 JINGO..GONGS, V20/V35 ELW..PEDAL) and a segment across two records still expands to nothing: CIFP marks such a split as the end of a continuous airway (V23 at FRAME), so there is no airway across it. `JAWY` intercepts the fragment whose fix ahead of the aircraft is nearest it (`AirwayBracketing.FindOnAirway` returns that fragment with the bracketing indexes; `AheadFix` is the client's preview and agrees). `AirwaysNear` looks through every fragment, so the Join Airway flyout lists an airway through a fix on a later record. A caller that already knows a fix on the airway uses `GetAirwayFragmentWith`, never the first fragment.

### Military routes (AP/1B) — `MilitaryRouteExpander`

An `IR` / `VR` / `SR` / `AR` token in a filed route expands through **`MilitaryRouteExpander`**, not
through `ExpandAirwaySegment`, for two reasons: AP/1B routes are one-way and reversals are prohibited
(chapter 1 §V.B.1), and chapter 1 §IV.B.1 brackets a route with the **FRDs** of its entry and exit
(`SAT263043 IR149 LRD040028`) rather than with names of points on it. `ExpandAirwaySegment` walks
bidirectionally and matches anchors by name, so it now refuses to reverse along a military route.

Routes *are* still shadow-registered into `_airways`, which is what lets `JAWY IR149` and the radar
context menu's `MenuCatalog.FiledAirways` (`Yaat.Client.Core`) work without either learning a second concept.

Their points live in a separate `_militaryRoutePoints` dictionary that `GetFixPosition` consults only
after `_navDb` misses. That keeps ~8,600 synthetic names (`IR149A`, `AR1ARIP`) out of `AllFixNames`
*and* `GetFixTuples` — so they never reach autocomplete, the DIST suggester, the Radar's fix overlay,
or FRD anchoring — and a real fix always wins a name clash by construction. AP/1B labels always start
with a letter, so a minted name never ends in three or six digits and `FrdResolver.ParseFrd` can
never read one as an FRD anchor (see "FRD-named fixes are never FRD anchors" below).

A refueling track publishes **two directions that are not reverses of each other** (they are offset
parallels), so `SelectVariant` scores the bracketing anchor *pair* to decide which was filed. Full
detail in [military-training-routes.md](military-training-routes.md).

Two convenience wrappers on the DB:

- `ExpandRoute(route)` (`:867`) → `Expand(route, this)` with the default `true`. This is the **autocomplete / UI** path
  (`FixSuggester` on the client, `PilotSayBuilder` route readback).
- `ExpandRouteForNavigation(route, departureAirport)` (`:877`) → `Expand(route, this, includeAllTransitionsOnMismatch: false)`,
  then strips leading fixes within **1 nm** of the departure airport (a colocated VOR like `OAK` is paperwork-only and would
  otherwise show up as a turn-back to the field).

## THE RV-SID FOOTGUN

This is the recurring bug this doc exists to prevent. `RouteExpander.Expand` defaults `includeAllTransitionsOnMismatch = true`,
and **`true` is the wrong value for flight-plan / navigation use.**

**The data shape.** Radar-vectors SIDs (e.g. NIMI5, OAK6) have no published lateral path beyond the departure field's colocated
navaid — the pilot flies runway heading and awaits vectors. But vNAS protobuf NavData encodes adapted-route *hints* for these SIDs
as synthetic "transitions": NIMI5 carries `[OAK, CCR]`, `[OAK, PYE]`, `[OAK, SAU]`, … one synthetic transition per common
downstream fix. These are **not** published CIFP transitions; they're routing hints, and each one starts by transiting back
through OAK.

**The failure.** When a route token after the SID doesn't name any transition, `RouteExpander.ExpandSid` decides what
to do based on the flag:

- `true` (autocomplete): emit **every** transition's fixes, so the UI can suggest any reachable exit fix.
- `false` (navigation): emit **nothing** beyond the SID body; let the caller's main loop process the real post-SID tokens
  (airway, direct fix).

If a nav caller leaves the default `true`, expanding `NIMI5 OAK V6 SAC` fabricates a turn-back through every synthetic transition
fix (`CCR`, `PYE`, `SAU`, …) — a nonsensical `NavigationRoute` that sends the aircraft turning back through the departure field.
With `false`, the SID body emits, the `[OAK,…]` hints are suppressed on the mismatch, and `V6 SAC` resolves as a real airway leg.

**The caller table** — who passes what, and why:

| Caller | Flag | Context |
|---|---|---|
| `NavigationDatabase.ExpandRoute` | `true` (default) | Autocomplete / UI fix highlighting (`FixSuggester` client). |
| `PilotSayBuilder` route readback | `true` (default) | Speech "say route" — wants every reachable fix named. |
| `NavigationDatabase.ExpandRouteForNavigation` | **`false`** | Building a flying `NavigationRoute`. |
| `DepartureClearanceHandler.BuildFallbackNavTargets` | **`false`** (via `ExpandRouteForNavigation`) | NavData fallback when CIFP can't supply SID legs. |
| `DepartureClearanceHandler.AppendPostSidEnrouteFixes` | **`false`** | Post-SID enroute portion of a departure clearance. |
| `RouteChainer` (`:42`) | **`false`** | Chaining a route onto the active navigation. |
| `ProgrammedFixResolver.Resolve` | **`false`** | The fixes of a SID or STAR named in the filed route, counted as programmed. |
| `ArrivalRouteResolver` (`:29`) | **`false`** | Materializing a scenario aircraft's filed route. |

**Rule: any new caller that produces a flying route must pass `false`.** Only autocomplete/UI/speech paths want `true`.

### The second footgun: a co-located departure navaid on the CIFP departure path

The `includeAllTransitionsOnMismatch` flag is not the only way a departure route can turn back over the
field. `DepartureClearanceHandler.TryResolveSidFromCifp` builds a departure route from CIFP legs (runway
transition → common → enroute transition), then appends the filed enroute remainder via
`AppendPostSidEnrouteFixes`. Filed routes commonly carry the departure's **co-located reference navaid** as a
redundant token between the SID and its transition — e.g. `HUSSH2 OAK SYRAH …`, where OAK is KOAK's on-field
VORTAC and SYRAH names the enroute transition.

Two things went wrong for a **fixed-path** RNAV SID (one with a real lateral body, unlike the RV-SIDs above):

1. **Transition matching** only inspected the *first* post-SID token (`OAK`), which is not a transition
   name, so no enroute transition was applied (the published REBAS/TAMMM/SYRAH legs were dropped).
2. **The append** then emitted the co-located OAK VORTAC literally, *after* the SID body (HUSSH, NIITE). It
   was not a leading fix, so `StripNearDepartureTargets` (which strips only leading targets) left it in — and
   `NIITE → OAK` reversed the aircraft ~140° back over the airport.

**The general rule** (`TryResolveSidFromCifp` + `AppendPostSidEnrouteFixes`): the first fix after the
departure procedure is dropped when it is the departure airport's own reference — a **real navaid within
1 nm of the field** (`IsFixColocatedWithDeparture`: OAK for KOAK), or **an identifier that resolves to the field itself** (MRY for KMRY: the pinned CIFP has no MRY navaid, so bare `MRY` is the airport, 0 nm away), or one that resolves to nothing (dropped by the `GetFixPosition is null` skip). A real navaid that is *not* co-located (the SACRAMENTO VORTAC, 4.97 nm from KSAC) is a genuine routing fix and is kept. Two mechanisms cooperate:

- **Transition matching** skips a leading co-located token so `HUSSH2 OAK SYRAH` matches the SYRAH
  transition and produces `HUSSH → NIITE → REBAS → TAMMM → SYRAH` (the published legs, with REBAS ≥ 8000).
- **The append** still expands airways with the co-located navaid as anchor (so `NIMI5 OAK V6 SAC` resolves
  V6 from OAK), then **drops the leading co-located fix from the result** — so it anchors expansion but is
  never flown as a waypoint. This covers the no-transition case (`HUSSH2 OAK <non-transition-fix>`) too.

RV-SIDs never needed the append fix on their own (their empty core body leaves the co-located navaid
*leading*, where `StripNearDepartureTargets` already removed it), but the append drop now handles both SID
shapes uniformly.

### The CIFP-absent RV-SID fallback

When CIFP can't resolve the SID at all (e.g. the procedure was retired from the current cycle and there's no supplementary CIFP),
`DepartureClearanceHandler` still needs to know whether to hold runway heading or turn direct to the first fix.
`NavigationDatabase.IsRadarVectorsSidWithoutLateralPath(sidName, departureAirport)` answers this from
the vNAS body alone: it resolves the SID id, and returns `true` if the body is empty, or if **every** body fix is within 1 nm of
the departure airport (the colocated-navaid signature of an RV-SID). On `true`, `DepartureClearanceHandler` (`:670`) degrades to a
radar-vectors departure (`RvSidHoldRunwayHeading: true`) and retains the expanded fixes as the post-vectors route.

## FRD & custom fixes

### FrdResolver

`FrdResolver.ParseFrd(s)` guesses the format purely by length and digit-suffix:

- **`{FIX}{radial:3}{distance:3}`** — only when `Length >= 8` and the last **6** characters are all digits and the fix-name
  remainder is `>= 2` chars. E.g. `OAK090010` → fix `OAK`, radial 090, distance 010.
- **`{FIX}{radial:3}`** — only when `Length >= 5` and the last **3** characters are all digits and the remainder is `>= 2` chars.
- **bare fix** — anything else returns `(s, null, null)`.

`Resolve` (`:7`) looks up the fix position, then projects via great-circle `ProjectPosition` (`:133`). Because the parse is
length/suffix-driven with only a `>= 2` minimum fix-name length, a short fix name with trailing digits can be misparsed — keep fix
names ≥ 2 chars and be wary of digit-suffixed names.

`Resolve` anchors only on a fix, so `PAO090005` is unknown to it; `ResolveLocation` also anchors on an airport by any of its ids, for the location fields listed under [the airport lookups](#a-bare-id-shared-by-an-airport-and-a-navaid-is-the-navaid).

**FRD radials are magnetic** (AIM §4-2-10 — all bearings are magnetic unless "true" is stated; 7110.65 §4-4-3.a.1.2 — degree-distance "azimuth in degrees magnetic"), read against the **anchor's variation of record**: the station declination of a navaid anchor from its CIFP record, else the modelled declination at the anchor (`RadialConversion`, over `GetPublishedCourseDeclination(anchor, "", anchorPosition)`).

`ToFrd` converts the true bearing to magnetic before formatting, and `Resolve` converts the parsed magnetic radial back to true before projecting. Both use the same declination, so they are exact inverses (modulo the 1° radial and 1 nm distance rounding), and `ToFrd`→`Resolve` round-trips to the original point.

FAA CIFP theta/rho legs and vNAS's FRD-named NavData fixes read their radials against the station declination, not the live model: e.g. `OAK135015` lands on SIWBI and `RBL357019` on HOMAN, where the model at the VOR misses them by 1.1 and 1.6 nm.

Every FRD string in the app — ATCTrainer scenario `FixOrFrd` spawns, custom-fix `frd` definitions, user-typed direct-to, the ERAM QU/RD present-position anchor, the SAY POSITION text, the point menu's FRD and CRC/vEDST `GenerateFrd` — goes through this conversion.

An `AT {fix}{radial}{dist}` condition (and `JRADO`, `JRADI`, `AT {fix}{radial}`) converts with the same `RadialConversion`, so a `DCT` and an `AT` naming the same FRD meet at one point; see [flight-physics.md](flight-physics.md#the-command-queue-half-updatecommandqueue--summary-only).

`ToFrd(lat, lon, fixes, navDb, maxNm = 50.0)` is the reverse: find the nearest fix within the cap (default **50 nm**), compute the magnetic radial with `navDb`'s declination for that anchor, and format `{FIX}{radial:D3}{distance:D3}`. It returns the bare fix name when within 0.1 nm, and **`null` when the rounded distance exceeds 999 nm** (can't fit the 3-digit field).

### FRD-named fixes are never FRD anchors

vNAS NavData publishes ~6,900 adapted fixes whose *identifiers are themselves FRD strings* — `OAK169001`, `ABI037030`,
`OAK163001`. `BuildIndex` loads every one into `_navDb`, so they reach `AllFixNames`, `GetFixTuples()`, and the client's
`ScopeMapSource.Fixes` alongside real waypoints. Left unguarded, `ToFrd` picks one as the nearest fix and emits an
FRD-of-an-FRD (`DCTF OAK169001231001`) that nothing downstream can render sensibly.

`FrdResolver.IsFrdIdentifier(name)` classifies them: a **2–5 ASCII-letter anchor followed by exactly six digits whose leading
three form a valid azimuth (001–360)**. The radial-only `{FIX}{radial:3}` shape is deliberately *not* matched — NavData carries
real 5-character letter+digit identifiers that would be false positives.

Two consumers:

- `ToFrd` runs one pass tracking two candidates: the nearest fix of *any* kind within 0.1 nm (returned as a bare identifier —
  `OAK169001` is a real, resolvable fix and naming it directly is correct), and separately the nearest **non-FRD-named** fix,
  which is the only thing allowed to anchor a constructed FRD. `IsFrdIdentifier` is evaluated only when a candidate beats the
  current best distance, because `ToFrd` runs per render frame over the whole fix list while a route is being drawn.
- `ScopeMapSource` leaves them out of its `Fixes` list, so the Show Fixes overlay and its hover label don't paint 6,900 FRD strings
  across the scope. `AllFixNames` is **not** filtered — typing `OAK169001` in a DCT still resolves.

This covers every deduction site at once: the map right-click menu (FRD header, Copy FRD, Pin marker, Direct to, Warp), the
draw-route cursor label and drawn-waypoint names, `PilotSayBuilder` position reports, and yaat-server's ERAM QU/RD
present-position anchors (`CrcClientState.Eram.Route.cs`).

### Navaid capability: a typed command is refused what a navaid cannot give

`CifpParser` reads each navaid record's class field into a `NavaidCapability` and `NavigationDatabase` keeps it beside the type (`GetNavaidCapability`; `GetNavaidType` spells "VOR" with or without DME). A radial needs a VOR, VOR/DME, VORTAC or TACAN; a distance needs a VOR/DME, VORTAC, TACAN or standalone DME; an FRD needs both; an NDB gives only a bearing. A fix that is not a loaded navaid (RNAV fix, intersection, airport, custom fix, FRD-named NavData fix) is never refused, nor is a navaid with a type but no capability entry.

`NavaidCapabilities.Refusal` is the one check; its reason reads `{IDENT} is a {type} and gives no radial`, `... gives no distance` or `... cannot define a fix-radial-distance` (a VOR with no DME reads "a VOR without DME"; "an" before NDB and ILS/DME). A radial-only token (`DCT WVI090`, `AT WVI090`) needs a radial only; JRADO and JRADI also accept an NDB's bearing (`CourseRefusal`), FRDs and distances off an NDB stay refused. An unknown fix keeps `fix '{name}' not found`.

The check is opt-in through `FixResolutionContext.ChecksNavaidCapability`, set only for a command an RPO typed: server `RoomEngine.SendCommandAsync` (every connection but the controller AI's synthetic one, so a headless soak's scripted instructor commands count), the client's pre-send parse and `VfrCommandGate`. Scenario presets, restore, deferred commands and CRC-originated commands stay off and keep resolving any anchor, as does `FrdResolver.Resolve`. The sites that refuse: JRADO/JRADI, AT conditions, the direct-to family's FRD fallback, `HFIX` at an FRD, departure DCT, typed WARP and a typed ADD at an FRD (`SpawnParser.Parse(args, checksNavaidCapability)`); the client's `FixList` fix row refuses the same FRDs.

Generated FRDs follow the same rule so a string YAAT writes can be typed back: `ToFrd` anchors only on a navaid that passes `Refusal` for radial and distance. A pilot's spoken position report is not typed back, so `PilotSayBuilder` uses `ToSpokenFrd`, which anchors on a plain VOR or NDB too.

### Custom fixes

`CustomFixLoader.LoadAll(artccsBaseDir)` scans `{artccsBaseDir}/{ARTCC}/CustomFixes/*.json` across every
ARTCC subdirectory and deserializes each into `CustomFixDefinition` records. Per-definition validation (`LoadFile`, `:46`): a
definition with **no aliases** is skipped; one with neither `lat`/`lon` nor `frd` is skipped; one with **both** keeps lat/lon and
drops `frd` (with a warning). The loader returns warnings but does **not** dedupe aliases.

`NavigationDatabase.LoadCustomFixes` (`:1542`) consumes the result: it resolves each fix's position (lat/lon directly, or via
`FrdResolver.Resolve` for `frd`), then registers every alias into `_navDb` via `TryAdd`. **The alias-conflict warning lives here,
not in the loader** — `TryAdd` failing (alias already present) logs `"custom fix alias … conflicts with existing entry"`. Friendly
`name` values feed `_customFixNames` (used by pilot speech to render `OAK30NUM` as "Oakland Runway 30 Numbers").

`spokenPatterns` (optional, `CustomFixDefinition`) feed the speech pipeline: each phrase is digit-normalized
(`AtcNumberParser.NormalizeDigits`), lowercased, tokenized, and paired with the first alias as a `CustomFixSpeechPattern`. The
patterns are sorted by **descending token count** so the speech collapse step's longest-match scan picks the most specific phrase
first. See [speech-recognition-pipeline.md](speech-recognition-pipeline.md) for how the speech side consumes these.

### Fix pronunciations vs. display names

`Data/ARTCCs/{ARTCC}/FixPronunciations/*.json` under `src/Yaat.Sim/` (loaded by `FixPronunciationLoader` → `LoadFixPronunciations`) carries two **distinct**
concepts per `FixPronunciationDefinition` entry:

- `pronunciations` — phonetic spelling hints for how the fix is said. Used by the speech-to-text context layer, by solo pilot speech (the first entry)
  and to collapse spoken transcripts back to the fix identifier. These can be deliberately mis-spelled to match the sound (e.g. `SYRAH` → "see rah",
  `VPCOL` → "Oakland Colliseum").
- `displayName` (optional) — a genuine human-readable name shown in operator-facing terminal text. **Only entries that supply a
  `displayName` surface in the display** — so phonetic-only hints like "see rah" never leak into a command response. Populated into
  `_fixDisplayNames`; display names may differ from pronunciations (`VPCOL` displays the corrected "Oakland Coliseum").

Three accessors expose these, with different fallback chains:

| Method | Returns | Fallback chain | Used by |
|--------|---------|----------------|---------|
| `GetFixPronunciations(fix)` | phonetic list | — (empty if none) | speech-to-text context layer, solo pilot speech |
| `GetFixFriendlyName(fix)` (`:913`) | spoken label | `pronunciations[0]` → custom-fix `name` → raw id | spoken traffic advisories |
| `GetFixDisplayName(fix)` (`:932`) | **display** name or `null` | `displayName` → custom-fix `name` → `null` (never phonetic, never navaid/airport) | command responses, pilot readbacks, `AT <fix>` conditions, SPOS/SHDG |

The presentation helpers `PhraseologyVerbalizer.FixDisplayText` / `FixDisplayTextUpper` wrap `GetFixDisplayName` to render a fix as
`"Name (ID)"` (e.g. `VPCBT` → "Lake Chabot (VPCBT)") or the bare uppercase identifier when it has no display name.

### Gate, spot, place and procedure pronunciations

`Data/ARTCCs/{ARTCC}/GatePronunciations/*.json` (`GatePronunciationLoader` → `LoadGatePronunciations`) and `Data/ARTCCs/{ARTCC}/ProcedurePronunciations/*.json` (`ProcedurePronunciationLoader` → `LoadProcedurePronunciations`) fill `_groundPronunciations` (per airport: gates, spots, named places) and `_procedurePronunciations` (base name → spoken forms). Schemas and skip rules are in `src/Yaat.Sim/Data/ARTCCs/README.md`.

| Method | Returns | Used by |
|--------|---------|---------|
| `GetGatePronunciations(airport, gate)` / `GetSpotPronunciations(airport, spot)` | spoken forms, empty if none | `ContextEntityFactory.GroundEntities` (STT context only) |
| `GetGroundPlaces(airport)` | named places (name, forms, stands) | `AirportContextBuilder.Build` (landmark entities) |
| `GetProcedurePronunciations(baseName)` | spoken forms of a SID or STAR base name (`NIMI` → "nimitz") | `PhraseologyVerbalizer.ProcedureName` (pilot TTS, first form), `ContextEntityFactory` (every form) |
| `GetArtccFragmentSids(airport)` / `GetArtccFragmentStars(airport)` | fragment procedures the current cycle lacks | `ContextEntityFactory` (STT context) |

The airport argument is ICAO or FAA form.

## Approach shorthand & gate distances

### Approach shorthand resolution

`ResolveApproachId(airportCode, shorthand)` maps a terse approach reference to a published approach
id. It tries an exact id match first, then `ParseShorthand` (`:1851`) which decomposes into `(typeCode, runway, variant)`:

- `TryStripTypePrefix` (`:1901`) recognizes spelled-out prefixes (`ILS`→`I`, `LOC`→`L`, `RNAV`→`R`, then `H`, `GPS`→`P`, `VOR`→`V`,
  `NDB`→`N`, `LDA`→`X`, `TACAN`→`T`, `SDF`→`U`) and the single-letter `{letter}{digit}` form (e.g. `I28R`).
- With a type code, it matches `TypeCode + Runway (+ optional variant suffix)`. On a miss it tries the **H↔R alternation** (RNAV
  variants), so `H28R` will fall back to `R28R` and vice-versa; the typed `RNAV` shorthand maps to `R` first, then `H` (KOAK `RNAV28L` → `R28LY`). A circling approach carries its real type but resolves only by exact id.
- With no type code (a bare runway like `28R`), it returns the best approach for that runway by **type priority** (`CifpParser.ApproachTypeRank`, the one table): ILS, LOC, RNAV (GPS), RNAV (RNP), GPS, then everything else.

An approach's type is read from the ARINC 424 route type of its final-approach legs (record column 20), not from the first letter of its id; `CifpParser.ApproachTypeNames` names it (`H` "RNP", `B` "LOC BC", `J` "GLS", `M` and `Y` "MLS").

`ResolveApproachCandidates(airportCode, shorthand)` (`:1148`) is the *multi-result* variant: when a shorthand matches several
variants (e.g. `I17R` matching both `I17RX` and `I17RZ`), it returns all of them for `ApproachCommandHandler` to disambiguate by
connectivity. See [command-handlers.md](command-handlers.md) for how the approach handler consumes these and
[landing-and-runway-exit.md](landing-and-runway-exit.md) for what happens once an approach is flown.

### Approach gate / min-intercept distances

`ApproachGateDatabase` (`ApproachGateDatabase.cs`) precomputes a minimum intercept distance per (airport, runway) from the FAA
7110.65 §5-9-1 approach-gate concept: `approachGate = max(FAF→threshold distance + 1 nm, 5 nm)`, then `minIntercept = gate + 2 nm`.
`Initialize(cifpData)` walks `cifpData.FafFixes`, resolves the FAF position (from `NavigationDatabase.Instance`, falling
back to the CIFP terminal-waypoint table), measures FAF→threshold, and stores the result keyed by `(NavigationDatabase.NormalizeAirport(airport),
runway)`. `GetMinInterceptDistanceNm` returns the stored value or a **7.0 nm default** when uninitialized or unknown.

`ApproachGateDatabase` keys and reads through `NavigationDatabase.NormalizeAirport`, so `HNL` and `PHNL` share one entry; it has no K-strip of its own. It finds a runway under the id as given, then the airport's canonical id, then `K` + the id.

## Spatial helpers

Airports are indexed into a 1°×1° (~60 nm) spatial grid at build time, deduplicated under the canonical id
(`AddAirportToSpatialIndex`). Two lookups walk it:

- `FindNearestAirportElevation(position, maxRangeNm = 100)` (`:522`) — nearest airport's elevation, a terrain proxy for STARS/AGL
  gating when no precise runway reference exists.
- `FindNearestSizeableAirport(position, minRunwayLengthFt, maxRangeNm)` (`:562`) — nearest airport whose longest *pavement* clears the
  threshold; used to anchor pilot position reports against a recognizable field instead of an arbitrary RNAV waypoint.

Both expand the bucket radius to cover the range cap (`ceil(maxRangeNm / 60)`).

`FixesNear(position, namePrefix)` is the fix lookup: every fix of `GetFixTuples()` (so never a military route point) whose name starts with the prefix (ignoring case; an empty prefix matches all), however far, as `NearbyFix` records (`Name`, `Position`, `DistanceNm`), nearest first and ties by name. It scans the whole fix list rather than the airport grid; the Direct to flyout's search (`FixList.Matches`, which keeps the nearest 50) is its caller.

`FixesWithin(position, radiusNm)` is the same list cut to a radius: every fix of `GetFixTuples()` inside `radiusNm`, as `NearbyFix` records, nearest first and ties by name as `FixesNear` breaks them. It keeps and sorts only the fixes inside the radius (one latitude check per fix first), so a small radius never sorts the whole database; the solo advisory flyout's reporting points (`IMenuHost.GetReportingPointsNear`) are its caller.

## Adding a lookup / extending

1. If the lookup is keyed by airport, route the key through `NormalizeAirport` (or use `AirportIdsMatch`; inside the class, `AirportKey`) — never a local K-strip, which breaks every airport whose ICAO id is not `K` + its FAA id — and for a direct-id table (as `GetRunway` is) retry the canonical id from `TryResolveAirport`; don't assume the caller passed FAA vs ICAO form.
2. If it's a procedure lookup, go through `ResolveSidId`/`ResolveStarId`/`FindSidInList` so version drift (`CNDEL5`→`CNDEL6`)
   resolves; consider whether the ARTCC-fragment and supplementary-CIFP fallbacks apply (all three tiers, in order).
3. Decide `Instance` (throws — required lookup) vs `InstanceOrNull` (best-effort with a fallback).
4. If tests need to seed the new data, add a parameter to `ForTesting(...)` so tests don't reach for a synthetic stub.
5. If the lookup parses CIFP per-airport, cache it in a `ConcurrentDictionary` and use `GetOrAdd`, mirroring `GetSids`.

## Footguns / Pitfalls

- **RV-SID emit-all is the default and it's wrong for navigation.** `RouteExpander.Expand` defaults
  `includeAllTransitionsOnMismatch = true`. Any caller building a flying `NavigationRoute` MUST pass `false`, or a radar-vectors
  SID (NIMI5/OAK6) fabricates a turn-back through every synthetic `[OAK, …]` transition fix. Autocomplete/UI/speech paths want
  `true`; everything else wants `false`. (See the caller table above.)
- **The singleton is mutable static.** `Instance` returns the `ScopedOverride` (AsyncLocal) if set, else the per-test holder's instance, else the process-wide default.
  `ForTesting()` + `SetInstance()` leak into parallel test classes — that's why such tests join `[Collection("NavDbMutator")]` and
  why `EnsureInitialized()` re-sets the real instance on every call. Prefer `ScopedOverride` (auto-disposes, no leak).
- **`Instance` throws; `InstanceOrNull` returns null.** Picking the wrong one either crashes a best-effort lookup or silently
  no-ops a required one.
- **Procedure-version drift.** A scenario filed `CNDEL5` resolves to `CNDEL6` only via the `StripTrailingDigits` base-name
  fallback. An exact-id lookup that bypasses `ResolveSidId`/`FindSidInList` silently misses the current cycle's procedure. Note
  `StripTrailingDigits` preserves ≥ 2 chars and returns the input unchanged when there are no trailing digits — and
  `ResolveSidId`/`ResolveStarId` return `null` (not the input) for an id that isn't an exact key and does not end in exactly one digit.
- **Retired procedures need the supplementary CIFP or an ARTCC fragment.** A SID dropped from the current FAA cycle resolves only
  via the fragment tier or `GetSid → GetSupplementarySids`. Without `supplementaryCifpFilePath` wired (production passes it; a bare
  `ForTesting`/`new` with no supplementary path does not) *and* without a committed fragment, the SID returns `null`.
- **The prior-cycle chain expires; a fragment does not.** The chain is capped at ~12 months and is built from whatever cycles that
  particular machine cached, so the same scenario can fly differently on two deployments and will eventually stop resolving
  everywhere. Anything a facility actually depends on belongs in `Data/ARTCCs/{ARTCC}/Procedures/` — stash it with
  `tools/stash-procedure.py` **while a cycle that still has it is reachable**, not after the window closes.
- **A test asserting an unresolvable procedure must pass `artccsBaseDir: ""`.** Otherwise it picks up the committed fragments and
  the procedure resolves after all. This already bit both KOAK NIMITZ test classes.
- **Pronunciation tables load from `artccsBaseDir` too.** A test that passes `artccsBaseDir: ""` has no `NIMI` → "nimitz" entry, so `ProcedureName("NIMI5")` spells "nimi five" there. Fragment SIDs and STARs reach the STT context through `GetArtccFragmentSids`/`GetArtccFragmentStars` only when the current cycle lacks them; prior cached cycles are never listed.
- **CIFP speed limits carry a *type*, and continuation records are skipped.** `CifpParser.ParseSpeedRestriction(speedStr, descChar)`
  maps the ARINC 424 §5.261 speed-limit description (col 117) to `CifpSpeedRestrictionType { AtOrBelow, AtOrAbove, Mandatory }`:
  `'-'` → AtOrBelow (max), `'+'` → AtOrAbove (min — only ~4 legs in all US CIFP, e.g. KIAH DOOBI3 HHART 230+), blank → Mandatory.
  Physics maps AtOrBelow/Mandatory → `SpeedCeiling` and AtOrAbove → `SpeedFloor` (skipped in the decel look-ahead so a minimum never
  slows the aircraft; the 91.117 250-kt cap still clamps the floor). The parser also **skips ARINC continuation records**
  (continuation-record number at col 38 ≠ `' '`/`'0'`/`'1'`) — they repeat a fix with a different field layout, so their reserved
  padding otherwise injects phantom speed/alt restrictions (e.g. IAH RNAV 08R MATON → 2 kt) and duplicate fixes.
- **`GetRunways` orients each pavement to an arbitrary end.** One `RunwayInfo` per physical runway, with `Designator`/`TrueHeading`
  reflecting whichever end loaded as the default (KOAK stores 10L/10R, not 28R/28L). Any per-runway heading comparison or sibling lookup must
  test both `TrueHeading1`/`TrueHeading2` and self-skip by `Id.End1`/`Id.End2`, or it is a silent no-op that synthetic-runway tests cannot
  catch — only a real-navdata KOAK test exposes it. `GoAroundHelper.InferDefaultPatternDirection` is the model both-ends loop;
  `FollowPairTrajectoryTests` (real KOAK navdata) is the harness that caught a one-end gate (#352).
- **FAA↔ICAO pairing is the navdata's, not a K-strip.** `NormalizeAirport` returns the published FAA id through the loaded pairs (`PHNL` → `HNL`) and strips `K` at length 4 only when the navdata has no pair. `GetAirportElevation`, `GetAirportName`, and
  `HasRunwayAtLeast` still re-implement a K-twin fallback inline; a new airport-keyed lookup that forgets both fails for whichever form
  the caller didn't pass. `GetRunway` notably does *not* carry the fallback — callers (e.g. `ApproachGateDatabase.Initialize`)
  must retry the canonical id and `K` + the id themselves.
- **CIFP procedures parse lazily and cache for the process lifetime.** The first `GetSids`/`GetStars`/`GetApproaches` per airport
  pays a parse cost; there's no invalidation on AIRAC change within a run.
- **FRD parse is ambiguous by construction.** `ParseFrd` distinguishes the three forms purely by length + trailing-digit count
  (6-digit / 3-digit / none) with a `>= 2` fix-name minimum. A short fix name plus trailing digits can be misparsed. `ToFrd` caps
  at 50 nm by default and returns `null` past 999 nm. Note `ParseFrd` also decomposes a *bare* FRD-named fix — `ParseFrd("OAK169001").Fix`
  is `"OAK"`, not `"OAK169001"` — so a test that inspects the parsed anchor must probe far enough out that the distance doesn't
  round to zero, or it will silently assert against the bare-name path instead of a constructed FRD.
- **The nav DB is full of fixes that are already FRDs.** ~6,900 vNAS-adapted identifiers (`OAK169001`) sit in `_navDb` next to real
  waypoints. Anything that *deduces* an FRD must go through `ToFrd`, which excludes them via `IsFrdIdentifier`; a new code path that
  picks a nearest fix itself will reintroduce `OAK169001231001`.
- **Custom-fix alias conflicts surface in `NavigationDatabase`, not the loader.** `CustomFixLoader` only validates aliases/lat-lon/frd
  presence; the "alias conflicts with existing entry" warning comes from `_navDb.TryAdd` failing in `LoadCustomFixes`. A custom
  fix whose alias collides with a real fix is silently not registered (warning only).
- **`ApproachGateDatabase.Initialize` depends on `NavigationDatabase.Instance`.** It reads the nav singleton internally, so
  initialize the nav DB first (production does: nav DB, then approach gate DB).
- **`ExpandRouteForNavigation` strips leading fixes within 1 nm of the departure airport.** A colocated VOR (like `OAK` at OAK)
  is dropped; callers expecting the raw expansion will see those fixes missing.
