# Simulation engine file map

Per-file map of `src/Yaat.Sim/Simulation/` outside the folders that have their own doc, plus the engine-owned verb folders (`Coast/`, `Coordination/`, `Bookmarks/`, `Transport/`) and `Soak/` and `Testing/`.

The `SimulationEngine` partials, the spine and the oracle are in [tick-loop.md](tick-loop.md); actions in [command-pipeline.md](command-pipeline.md); replay and snapshots in [snapshots-and-replay.md](snapshots-and-replay.md); strips, vTDLS and ERAM state in [flight-strips.md](flight-strips.md), [vtdls.md](vtdls.md) and [crc-display-state.md](crc-display-state.md). The layers are in [architecture.md](architecture.md), and its Areas table leads to the task rows.

## File map

One entry per file; paths are relative to `src/Yaat.Sim/`.

```
# Simulation/
RunwayOccupancy.cs             # Phase-independent runway-use classifier (RunwayUseKind: Departing/Landing/OnSurface/ShortFinal/Crossing/Fouling — Fouling = off the pavement with a body part past the hold line, not an occupant: OccupiesSurface is false, FoulsRunway opts in);; IsAlongRunway (on the pavement + aligned: a use of the runway other than crossing, 3-1-3.a.4)
                               # IsOnFinal (6 nm advisory ring), ClassifyBest (oriented pavements, LandedOnRunway-aware), AirportRunways (FAA/ICAO).
                               # Phase evidence first (ClassifyByPhase), geometry (pavement rectangle + axis alignment on the ground,
                               # TCH + final-approach course in the air; rotorcraft over the pavement below 100 ft AGL = surface movement — descending
                               # Landing, < 20 kt OnSurface, else axis — never ShortFinal/Departing) only for phase-less aircraft; AirTaxiPhase /
                               # HelicopterLandingPhase by phase; IsRolling = 35 kt, or 20 kt + 2.5 kt/s over 4 s of feed samples; landing-threshold
                               # distance/time helpers.
                               # IsVacating (the pilot rule: leaving a runway with the tail still over the strict pavement or inside the hold line; TailCanBeInside prefilters runways the tail cannot reach), IsOverStrictPavement / AnyPartOverStrictPavement (any body part over the strict paved half-width; shared with RejectedTakeoff).
                               # Consumed by RunwaySafetyAdvisor, GroundConflictDetector (IsOnRunwayByPhase, ComputeRank), SoloTrainingEvaluator.IsTakeoffRoll; Fouling by RunwaySafetyAdvisor, OccupiedRunwayGoAround, SoloTrainingEvaluator, RejectedTakeoff, PositionJurisdiction, RunwayCrossingGate.
Attendance.cs                  # CRC attendance as engine state (the first recorded input, ADR 0003): Attendance — Replace(positionIds, config) resolves each vNAS position id to
                               # its owner + TCP through the room's ARTCC config (an unresolvable id stays id-only); IsTcpAttended / IsPositionIdAttended / IsOwnerAttended,
                               # ConsolidationOwnerOf + IsTcpControlledByCrc (the tick gates' question over the facility hierarchy + ConsolidationState) + IsEramOwnerAttended (an ERAM center owner signed on, by facility + sector id); PositionIds for the
                               # snapshot and the record. Written on the tick thread only (the live sync, the router, restore) — no lock. + AttendedPosition(PositionId, Owner?, Tcp?)
RunProfile.cs                  # RunKind (Live/Replay/Test/Soak) + RunProfile: the one enumeration of what a replay may do differently —
                               # RecordsActions / RunsGenerators / RunsControllerAi, all false only for Replay (ADR 0005). Host state, never snapshotted.
TaxiBackPlanner.cs             # The way off for a pilot who gave up his takeoff on the roll: the first forward exit he fits from which a route reaches the beginning of his runway without crossing it, and that route; or, with PlanToStand, the nearest free stand in place of the beginning; LeadsBack and DestinationBar judge a later route; plans only, orders nothing
SimulationEngine.TaxiBack.Crossings.cs # With nobody on Ground, the rest of the way back after a rejected takeoff: the simulated tower's runway crossings, the end of the record, and holding departures while its crosser is sent across
ClearedRunwayEntry.cs          # A place where an aircraft on the ground is cleared to enter a runway: Of (every clearance onto it, cancellable ones first) and IsCrossing; read by the simulated tower's taxi-off order (SimulationEngine.TaxiBack.ClearedAhead.cs)
RunwayEntryHomes.cs            # One reader for each place AircraftState keeps a clearance across or onto a runway (hold, taxi route, queued crossing, follow, stored departure, rollout and exit, LAHSO hold, deferrals and queued blocks, reaction delay); a new place needs its reader here. IsTakenBack is what a runway HS removes (CommandDispatcher.HoldShortLater.cs)
SimulatedTowerRunwayGuard.cs   # Whether the silently simulated tower may clear a departure for takeoff now (ReasonToWait: traffic on, crossing, landing on or fouling the runway, another aircraft lining up at either end or just cleared to line up or take off there, an arrival inside the final gate, traffic on a crossing runway, a wake interval still running behind any earlier departure from the runway or a parallel in either direction, by the controller core's WakeOwed.Behind over ControllerAi/Host/LeaderRows); null = clear
RunwayStartGate.cs             # Whether a due runway start (LinedUpAndWaitingPhase spawn) may spawn this tick: SelectBlocked (the queued ones whose runway is occupied or already taken this tick; one start per runway per tick), IsRunwayOccupied (the load gate); occupant = RunwayOccupancy.Classify or an arrival on short final; debug category RunwayStartGate
RunwayDepartureSeparation.cs   # The runway relations (TryResolveRunwayRelation, IsSameRunway), CwtCategoryOf (also read by ControllerAi/Host/LeaderRows) and DepartureWakeIntervalFor (the controller core's WakeIntervals table, 7110.65 3-9-6) that SoloTrainingEvaluator reads; SimulatedTowerRunwayGuard reads the relations
AddAircraftOutcome.cs          # What an ADD produced: the aircraft now in the world + its spawn snapshot (baked onto the RecordedCommand), or the refusal
ActiveRunways.cs               # The room's active runway ends per airport (ActiveRunway: designator + ActiveRunwayUse Both/Departures/Arrivals), keyed by
                               # NavigationDatabase.NormalizeAirport in an ordinal sorted map; immutable, carried on SimScenarioState.ActiveRunways and snapshotted.
ImpliedActiveRunways.cs        # The runway ends a loaded scenario implies (For: spawns win whole per airport, then arrival generators, then the primary airport's
                               # facility knowledge pruned by the usability gate, then the generic rule), RoomDefault (only airports whose ends name every runway) and OfferedToMentor (the prompt's pre-fill: an all-arrival airport offered both ways).
ScenarioRunwayUse.cs           # What a loaded scenario already decides about runways, per airport (CountAssigned): its immediate and delayed aircraft that already
                               # have a runway (spawn runway, else expected approach, else first runway-bearing preset; on the ground: departures; airborne: arrivals)
                               # and the primary's arrival-generator runways. The load prompt's lines.
ScenarioRunwaySignals.cs       # The runways a loaded aircraft is sent to (AircraftRunways: its expected approach, then its parsed preset commands, never dispatched, each with a
                               # departure/arrival/both use) and the primary airport's arrival-generator runways; shared by ImpliedActiveRunways.For and ScenarioRunwayUse.CountAssigned.
PresetActingAs.cs             # Split: hoists a leading `AS {tcp}` (bare or behind WAIT n / WAITD n) out of a scenario preset so the engine dispatches the rest acting as that position.
ActiveRunwayListParser.cs      # The one runway-list grammar (command, sidecar, snapshot, prompt): tokens split on commas, spaces or newlines; `30` both, `D28L`
                               # departures, `A28R` arrivals; ends 01-36 with optional L/R/C. Parse checks ends against navdata; FromTokenLists (sidecar, snapshot) warns and drops.
                               # ReadTokenLists reads a sidecar's lists as FromTokenLists does (same warnings) but keeps an airport whose list is empty (NONE) as an empty token list. ToTokenLists is its inverse (airport -> token list); ReadStored reads a recording's or checkpoint's stored starting list (null when it stored none).
                               # Separators is public: CommandParser.ParseActiveRunways splits ARWY's airport from its runway tokens on them.
                               # ParseWithNone is the reader ARWY and the client's prompt share: a lone NONE (any case) is the empty list, NONE beside a runway is refused, else Parse.
SimScenarioState.cs            # Per-scenario runtime state: queues, settings, ATC positions, coordination, ArtccConfig (loaded from bundle on replay), ToweredAirports (the room's towered set; rebuilt from the bundled config for an older recording), WindGridPins (the scenario's pins on the GFS grids its weather names; ReplaceWindGridPins, released by the next LoadScenario), LiveTrafficFilter (carried from room settings),
                               # SessionStartUtc (the pinned instant t=0 is anchored to: the room clock for a live load or restart, the recorded instant for a replay, ProcessDayUtc — the unclamped process day — where no clock exists; snapshotted + in the recording manifest) + InitialActiveRunways (the active runways the session started on; kept for the session, in the recording and checkpoint manifests, not in snapshots) + SimTimeUtc (start + elapsed) + MagneticModelDateUtc (derived: the start's UTC day),
                               # AiStaffedPositions (published by the AI host, and by SimulationEngine.PublishAiStaffing from the controller-AI configuration, less the solo student's and attended positions, in a replay, on a snapshot restore and before a live second; never snapshotted) + TowersForGround (published with them by PublishAiStaffing) + PilotContacts (memoized PilotContactRoster, also keyed on StudentLowestWorkedLevel and the ATC roster) + IsAiStaffed + StudentLowestWorkedLevel (the lowest position type the solo student works; snapshotted) + IsAutoClearedToLandFor / IsSimulatedTowerArrival (the room toggle or a silent simulated tower at the assigned runway's airport),
                               # AsdexSafetyLogicConfigs (each ASDE-X facility's safety-logic configuration by facility id: the load's seed, replaced per facility by a CRC push and re-picked on an active-runway change; snapshotted, read by the surface-alert step),
                               # AsdexOppDirPairs (the opposite-direction pair memory by facility id: pairs that raised an OPP DIR alert and still share the runway, each with the kind and order it was raised with; snapshotted, never broadcast),
                               # ActiveAsdexAlerts (the standing ASDE-X alerts by facility id, then alert id: an ordinal ImmutableSortedDictionary swapped by reference — written only on the tick thread, read off the tick gate by the CRC initial-data build; snapshotted)
ScenarioPacing.cs              # Shared solo-training pacing helpers for parking call-up intervals and arrival generator rates
ArrivalSpacingManager.cs       # Pure in-trail spacing math for the generator stream, plus the speed-restore policy (SpeedRestoreGateNm, SpeedRestoreDeadbandKts) RestoreManagedSpeed and RNS-on-final share — simulated approach-controller speed equalization: SpacingCeilingKts (proportional ceiling) and InTrailCeilingKts (raises it with a time-based closure allowance while the pair — InTrailPair: leader/follower IAS, GS, Vref, along-final distance, target gap — is farther apart than the target, bounded by the leader's Vref so the gap still holds when it crosses the threshold, 7110.65 §5-5-4.i); SimulationEngine.ApplyArrivalSpacing drives it
SameRunwayArrivalProtection.cs # Same-runway arrival protection: required threshold interval (category constant / live leader rollout, floored by 3 NM radar + wake), §5-7-3.c distance-keyed speed floor, the 20 NM pre-clearance range, the 10 NM tower speed authority + Vapp (§5-7-3.f), and the shared vacate arithmetic OccupiedRunwayGoAround projects against; SimulationEngine.ApplySameRunwayArrivalProtection drives it
ScratchpadRuleEngine.cs        # Applies the facility's vNAS scratchpad rules (airport/route/altitude match → Template) to SP1/SP2
                               # at track-acquisition events. Only fills an empty field that was not explicitly cleared.
                               # Also owns MaxScratchpadLength (3, or 4 with Allow4CharacterScratchpad).
AutoScratchpadResolver.cs      # Pure: the STARS destination fallback shown in the SP1 slot when no real scratchpad is set,
                               # gated by the area's ShowDestination* adaptation; classifies departure/arrival/primary-arrival
                               # (primary = area.TowerListConfigurations[0]). Mirrors CRC GetScratchpads + UpdateFlightType.
                               # Display-only — DtoConverter fills AircraftStateDto.AutoScratchpad1; never persisted to AircraftState.
                               # Not truncated to the scratchpad limit — STARS clips only controller-entered text.
SessionRecording.cs            # v1 (commands) + v2 (commands + snapshots) recording format; InitialActiveRunways (the starting active runways); ArtccConfigJson optional bundle; WindGridPins ([JsonIgnore]: the pins on the archive's GFS grids, owned by whoever holds the recording); StudentPositionState (from snapshot 0) for Sim-side replay restore; TerminalLog (broadcast terminal stream) for terminal-scrub repopulation
EramEntrySource.cs             # `EramEntrySource` (Crc, Scope; written by name, an old integer still reads): where an ERAM entry was typed, provenance only, carried by the ERAM records and set on RecordedCommand / AmendFlightPlan / RequestNewBeaconCode / Chat only when an ERAM entry wrote them.
RecordedAction.cs              # Polymorphic recorded actions: Command, Chat, AmendFlightPlan, RequestNewBeaconCode, WeatherChange, SettingChange, AircraftSpawn,
                               # LiveTrafficSample (pre-tick, like AircraftSpawn — SimulationEngine.IsPreTickAction), LiveTrafficRemoval (a Deleted reason re-adds the callsign to SimScenarioState.SuppressedLiveTraffic on replay),
                               # LiveTrafficStatus (feed health + wall clock per status broadcast; diagnostic only, replay ignores it),
                               # AttendanceChange (the full set of attended vNAS position ids — a recorded input the live host derives from its connections when it changes, not a controller action),
                               # the derived records a CRC handler writes for state it used to change without a trace (tick-path 3d-5b):
                               # StarsSharedStateChange (a position's per-TCP shared display state), ClearanceChange, HoldAnnotationChange (null = delete),
                               # EramEntry (an ERAM keyboard entry in Commands/EramEntryEngine's grammar + the acting position's AS code), EramCrrGroup (null Lat = delete),
                               # EramRoomEntry (RecordedEramRoomEntry: FacilityId + one absolute CA settings or SM / SMDE sector-message entry with explicit sector ids — the recorder expands ALL),
                               # StripRequest (a manual Request Strip: null FacilityId = the hub's own-bay form, else CRC's departure strip for that facility; StripId is the
                               # id the live print minted, baked on so a same-room rewind prints nothing and a from-scratch reconstruction prints under the same id),
                               # AsdexSafetyLogicChange (FacilityId + Config, the Sim-native Asdex/AsdexSafetyLogicConfig the CRC wire DTO projects to — scenario state,
                               # applied by SimulationEngine.ApplyRecordedAsdexSafetyLogic on every run kind),
                               # AutoTrackChange (a CRC .AUTOTRACK delta — positive ids, -X, none — the second recorded input; SimulationEngine.ApplyAutoTrackChange applies it on every run kind)
                               # AmendFlightPlan's StripId is the id the amendment's departure-strip reprint printed under, baked on so a replay reprints
                               # under it instead of minting a second copy beside what a snapshot restore carried in; null on a pre-feature record and when
                               # the reprint printed nothing, both of which mint as before
                               # RecordedCommand bakes the live run's draws (ReactionDelaySeconds, SpawnJitterSeconds, SpawnedAircraft, IssuedAtUtc, StripId — the id a
                               # creating strip verb (SEP/HSC/SCAN) minted, so replay creates the item under it instead of drawing again — all nullable)
                               # for replay determinism and carries Accepted (null = pre-feature = accepted) so a replay can compare verdicts
RecordedTerminalEntry.cs       # One broadcast terminal line (kind/callsign/message) with wall-clock Timestamp + scenario-elapsed ElapsedSeconds; persisted as terminal-log.json.br so a loaded recording repopulates the terminal and each line scrubs the replay
RecordedCommandClassifier.cs   # The exhaustive command classifier: RecordedCommandKind (one per ParsedCommand subtype, no default —
                               # UnroutedCommandException) + ScopeOf(kind) → ActionScope + IsAviationCommand (the dispatcher-owned list).
                               # Classify(text) is the key into Simulation/Actions/ArmTable for every fresh and recorded command in Yaat.Sim;
                               # Say (the SAY* queries) and ShowQueued (SHOWAT/SHOWCOND — never recorded) are separate kinds; the live room, a Sim replay and a
                               # server reconstruction all look the same kind up
CommandScopes.cs               # SendsWithoutSelection(CanonicalCommandType): the typed verbs the desktop client sends with an empty callsign whatever is selected —
                               # every verb whose kind (VerbKinds, checked against the parser by CommandScopesTests) has Global or Position scope in
                               # RecordedCommandClassifier.ScopeOf, plus GHOST and TIMER. A body whose leading verb is one of them and fails to parse
                               # classifies as RecordedCommandKind.MalformedGlobal (Global, never recorded; ActionArms.MalformedGlobal answers the parser's reason)
TimerCommandApplier.cs         # The one TIMER body (set / cancel ActiveTimers on SimScenarioState, with the controller-facing messages);
                               # the router's Timer arm runs it on every run kind; the live room's OnTimersChanged consumer adds the broadcast
RecordingCompression.cs        # Brotli compress/decompress; auto-detects Brotli, gzip, or plain JSON on read
GroundLayoutSerializer.cs      # The one JSON form of a parsed AirportGroundLayout (Options, Serialize, Deserialize, Repair relinks edges/arcs to nodes): recordings, checkpoints and the precompute cache share it; it writes and restores a layout override's mark.
RecordingArchive.cs            # v4 ZIP archive reader: on-demand snapshot loading (JSON deserialized straight from the Brotli stream; spawn synthesis decodes only first-seen aircraft), layout/source-GeoJSON reading, seek API
                               # static ReadLayoutEntry / ReadAirportGeoJsonEntry (shared with the room checkpoint; edges re-linked to the layout's own nodes),
                               # CurrentLayoutFormatVersion (the layout JSON form itself is GroundLayoutSerializer.Options, fields included for value-tuple coordinates)
                               # ToBaseSessionRecording (no snapshots), FindNearestSnapshotIndex, ReadSnapshotAt, ReadArtccConfigJson
                               # WindGridEntryName / RegisterWindGrids (wind-grids/{hash}.grib2.br: verify, register and pin each GFS grid before the weather text is parsed; returns WindGridPins)
                               # static ReadWindGridEntry (one entry as a WindGridEntryRead) / RegisterWindGridEntries (register and pin a list of entries), which the room checkpoint shares; the limit policy stays with each caller
                               # ReadToweredAirportIds (towered-airports.json.br, manifest HasToweredAirports; null in an older recording, whose replay rebuilds the set from the bundled own config)
                               # ReadBookmarks / static WriteBookmarks (client-injected bookmarks.json; optional, manifest-untracked)
TimelineBookmark.cs            # TimelineBookmark (Callsign: the aircraft a FLAG names) + RecordingBookmarks records (the bookmarks.json payload)
RecordingArchive.SessionSwitches.cs # Partial: the recorded session's switches a replay must run on, read from its first snapshot
RecordingArchiveWriter.cs      # v4 ZIP archive writer (an ILayoutBundleWriter): streaming snapshots + layouts/source GeoJSON + missing-map airport list + bundled ArtccConfig; WriteToweredAirports (towered-airports.json.br);
                               # static WriteLayoutEntry / WriteAirportGeoJsonEntry, which the room checkpoint writer shares
                               # WriteWindGrid(hash, grib2): one Brotli wind-grids/ entry per distinct hash, listed in the manifest's WindGridHashes (over the static WriteWindGridEntry, which the room checkpoint shares); public static WriteReferencedWindGrids(writer, initialWeatherJson, actions, snapshotWeatherJsons) writes every grid the weather names (a server export and the soak sink call it)
WindGridEntryRead.cs           # WindGridEntryRead (GRIB2 bytes or why not, the entry name, the actual hash) + WindGridEntryProblem (None, Missing, TooLarge, WrongHash): what ReadWindGridEntry returns
ILayoutBundleWriter.cs         # The archive writer a room's pinned layouts are bundled into (recording archive or room checkpoint): WriteLayout, WriteAirportGeoJson, WriteMissingLayoutAirportIds
RecordingManifest.cs           # Archive manifest: snapshot index, LayoutAirportIds, AirportGeoJsonIds, LayoutFormatVersion, MissingLayoutAirportIds, OverrideLayoutAirportIds (FAA codes; null = none), WindGridHashes (the wind-grids/ entries; null = none), HasArtccConfig, metadata (client/build/server version, optional ServerName), SessionStartUtc (+ ResolveSessionStartUtc: recorded instant → RecordedAtUtc day → process day), InitialActiveRunways (airport → token list; null when not stored)
RecordingSchemaUpgrader.cs     # Surgical in-place snapshot schema upgrade (via SnapshotSchemaMigrator, never re-sim); handles .br/v4-zip/bug-bundle; drives yaat-server's Yaat.RecordingUpgrader CLI.
                               # Also rewrites recorded canonicals in place: retired HSE → HSA id form (HalfStripEditCanonicalRewriter) and the required FACILITY/BAY bay token (StripBayCanonicalQualifier, resolved against the recording's own ArtccConfig + student position).
StripBayCanonicalQualifier.cs  # Idempotent bay-token qualifier for recorded canonicals: adds the owning facility to STRIP/SCAN/HSC/HSM/SEP/SEPM/BLANKM/BLANK/... dest-specs; leaves id-form and bayless verbs alone.
HalfStripEditCanonicalRewriter.cs # Idempotent rewrite of the retired `HSE <id> …` half-strip verb into `HSA <id> …` for archived action logs.
DepartureGrammarCanonicalRewriter.cs # Rewrites recorded CTO/LUAW text from before schema 42 (`CTO NN` → `CTO 0NN`; the refused `CTO 28R` / `LUAW 28L` → `… RWY …`, still refused so still dropped); unsafe on current text, so gated on `PredatesRunwayGrammar` of the first snapshot's schema, by `RecordingArchive.ReadActions` at load and `RecordingSchemaUpgrader` on disk.
ConsolidationVerbCanonicalRewriter.cs # Rewrites recorded consolidation text from before schema 66 (`CON` / `CON+` → `CONS` / `CONS+`); unsafe on current text, where `CON` is a contact, so gated on `PredatesConsVerb` of the snapshot schema, by `RecordingArchive.ReadActions`, `RecordingSchemaUpgrader` and yaat-server's `RecordingManager` and `SessionPersistenceService`.
FiledAltitudeSpawnStateRewriter.cs # Seeds the filed altitude (`FiledCruiseAltitudeFt`) of each recorded live-traffic shadow spawn state, `ADD` spawn (`RecordedCommand.SpawnedAircraft`; defensive, no `ADD` path files a plan altitude) and generated-aircraft spawn (`RecordedAircraftSpawn.Aircraft`, real or synthetic) from its plan's altitude (null without one) for a tape from before schema 55; unsafe on current text, where null is what was recorded, so gated on `PredatesFiledCruiseAltitude` of the first snapshot's schema, by `RecordingArchive.ReadActions` at load and `RecordingSchemaUpgrader` on disk. `SeedRecordedClimbViaCaps` also sets each such spawn's `ClimbViaCruiseCapFt` (from the plan's altitude form, via `AircraftFlightPlanDto.ToPlannedAltitude`) for a tape written at schema 55 to 62, gated on `PredatesClimbViaCap` (schema below `ClimbViaCapSchemaVersion`); the yaat-server `RecordingManager` and `SessionPersistenceService` call both.
CompoundCanonical.cs           # RewriteUnits: applies a per-unit rewrite across `;`/`,` compound canonicals, preserving separators and padding; returns the input instance when nothing changed.
RecordingJsonOptions.cs        # Shared JsonSerializerOptions for recording serialization

# Simulation/Coast/ — the disconnect-coast types (SimulationEngine.DisconnectCoast.cs owns the lifecycle)
DisconnectCoastScope.cs        # Eram / Asdex / Said
DisconnectCoastFacet.cs        # DisconnectCoastFacet(Scope, FacilityId — null for ERAM, IsDrop, DeadlineSimSeconds, EramAnchor — the EramSweepSample of the coverage coast an ERAM facet carries on, else null)
EramCoverageCoast.cs           # Static: the ERAM coverage-loss coast state machine, run per aircraft by the EramCoverageCoast spine step (hysteresis 200 ft over the 1,500 ft AGL floor, 24 s coast);
                               # writes AircraftEramState.IsVisibleOnEramCoverage / IsCoverageCoasting / CoverageCoastStartSeconds / CoverageCoastAnchor and samples LastEramSweep (an EramSweepSample)
                               # on each EramSweepGrid sweep and on turning visible; a frozen or QT-coasted track is always visible; tests EramCoverageCoastStepTests, EramSweepGridTests, DisconnectCoastSnapshotTests
AircraftDisconnectCoast.cs     # AircraftDisconnectCoast(Anchor, AnchorTrackDeg, AnchorGroundSpeed, CoastStartSimSeconds, Facets): the last pose a coast dead-reckons from
ExpiredDisconnectCoastFacet.cs # (Callsign, Facet) — one entry of an OnDisconnectCoastExpired payload
EramSweepGrid.cs               # Static: the ERAM 12 s sweep grid (SweepSeconds, OffsetSeconds — FNV-1a of the callsign mod 12, Index, LastSweepSimSeconds); the ERAM
                               # facet's deadline is the last grid sweep (not before spawn) + 24 s; yaat-server's AircraftChangeTracker sweeps on the same grid
DisconnectCoastRules.cs        # IsVisibleOnEram (ERAM coverage: field elevation + EramCoverageFloorAglFt 1,500 ft; frozen / unsupported ghost visible, on-ground not) and
                               # IsDestinationFacility; yaat-server's CrcVisibilityTracker.IsVisibleOnEram wraps the first. Also EramCoverageHysteresisFt (200) and
                               # EramCoverageCoastSeconds (= SimScenarioState.EramDisconnectCoastSeconds, one figure by design), the figures EramCoverageCoast shares

# Simulation/Coordination/ — STARS coordination-verb command logic, engine-owned (SimulationEngine.Coordination.cs owns the timer/init/dirty-flag half)
CoordinationCommandHandler.cs  # Static dispatch for the aircraft-scoped verbs (RD/RDH/RDR/RDACK/RDDEL/RDPOS/RDTXT, via Handle) and the position-scoped
                               # RDAUTO (HandleGlobal) against SimScenarioState.CoordinationChannels. InferSenderListId resolves a list-less sender verb
                               # ahead of time so the recorded canonical carries the list explicitly. Item ids are {ListId}-{SequenceNumber} off the
                               # channel's snapshotted counter, not a fresh draw, so a rebuilt list holds the same items under the same ids; every
                               # successful mutation calls SimulationEngine.MarkCoordinationChanged; an RD / RDH for a recalled item inside its linger revives it in place; RDH on an already-sent item and RDH / RDR from a non-sender (SenderChannel) are refused
CoordinationAuthority.cs       # The TCPs a position answers for on the coordination lists (its own plus every TCP consolidated under it); AnswersFor / IsSender / IsReceiver,
                               # the one rule the verbs and yaat-server's F13 entry share
CoordinationListProjection.cs  # Read-only projection of the channels into the lists a display draws: Build(channels, findAircraft) → CoordinationListView / CoordinationItemView (every channel and item kept, Unsent
                               # included, items in sequence order; type, beacon and category follow CRC and are empty when the engine no longer holds the aircraft; expiry in sim-elapsed seconds). yaat-server's hub CoordinationListsChanged is built from it

# Simulation/Bookmarks/ — timeline-bookmark verb logic, engine-owned (SimulationEngine.Bookmarks.cs owns the bodies + dirty flag)
BookmarkCommandHandler.cs      # Static dispatch of BM ADD / RENAME / DELETE / DEL ALL (HandleAdd/HandleRename/HandleDelete/HandleDeleteAll) and of FLAG (HandleFlag: AddFlag at the current second) onto the engine bodies;
                               # ADD stamps the scenario's ElapsedSeconds. HandleFlag (FLAG) resolves the dispatch callsign and adds through SimulationEngine.AddFlag. Sim arms

# Simulation/Transport/ — session-clock verb logic, engine-owned (SimulationEngine.Transport.cs owns the bodies + dirty flag)
TransportCommandHandler.cs     # Static dispatch of PAUSE / UNPAUSE / SIMRATE onto SimulationEngine.Pause/Resume/SetSimRate. Sim arm

# Soak/ — soak-testing harness pieces shared by the yaat-server soak runner and live attach (docs/plans/controller-ai/08)
CapturedLogRecord.cs           # One captured log entry (level, category, event id, formatted message, exception text, UTC stamp, message template: the logging state's {OriginalFormat}, else the message)
CapturingSimLogProvider.cs     # Bounded ring-buffer ILoggerProvider: Warning+ tap registered on the same factory as SimLog.Initialize; Drain() per tick, DroppedCount on overflow
ArrivalSpacingSampler.cs       # ArrivalSpacingSampler + ArrivalSpacingOptions (ThresholdNm, MaxFinalNm): fed a world snapshot per sim-second, it tracks every aircraft on final (FinalApproachPhase, or LandingPhase before touchdown, airborne, within MaxFinalNm) in its own runway's frame, pairs them (same runway = in-trail, parallel runways = parallel), and builds the ArrivalSpacingReport; deterministic from the samples (ordinal callsign order)
ArrivalSpacingReport.cs        # The report records: arrivals, landing order per runway, pair records (in-trail flagged below-threshold / below-wake / landing-order swap), parallel overtakes (heavy-or-b757-overtook), runway relations
ArrivalSpacingReportText.cs    # Internal: the fixed-width spacing.txt form (header, ARRIVALS, LANDING ORDER, FLAGGED IN-TRAIL, PARALLEL OVERTAKES, PARALLEL PAIRS)
ArrivalPairTracker.cs          # Internal: one pair's running minima and order; the parallel stagger is the along-track difference in one runway's frame, its sign flip past a dead band is an overtake; the in-trail wake figure follows the order (7110.65 TBL 5-5-2)
ArrivalClassification.cs       # Internal: the wake labels (CWT category, heavy or B757) the report puts on an aircraft type
ArrivalSpawnCatalog.cs         # The scenario's authored aircraft by callsign: labels each arrival with how it spawned (starting-condition kind, spawn delay)
FinalCourseFrame.cs            # Internal: a runway's final-approach frame (threshold, landing heading; distance and cross-track) and RunwayRelation (centerline separation, threshold offset of a parallel pair)
GroundThroughputSampler.cs     # Fed a world snapshot per sim-second: departures at their departure bar (NewlyAtTheBar lists the last sample's), touchdowns, gate-ins, each aircraft's stops with causes, waits at explicit hold-short bars, gate delay (preset-driven apart), and at Build what still stands (GroundStandstill, with the controller AI's waits from the host's AiWaits); deterministic from the samples
GroundThroughputReport.cs      # The report records: movement counts and rates, stopped seconds by cause, longest stops, aircraft stuck at the end, circles of waits, explicit-bar holds, gate delay stats, still-at-gate
GroundThroughputReportText.cs  # Internal: the fixed-width ground-throughput.txt form (MOVEMENTS, STOPS, LONGEST STOPS, STUCK AT THE END, CIRCLES OF WAITS, HOLDS AT AN EXPLICIT BAR, GATE DELAY)
GroundStandstill.cs            # Internal: judges the aircraft standing at the last sample: stuck (900 s or more), whom each waits for, the circles of waits (every member 120 s or more; kind alley when one holds after its pushback, else stand when one's push waits on its stand, else other); ExplicitBar finds the uncleared explicit hold short an aircraft waits at
GroundStopCause.cs             # GroundStopCause and GroundStopClassifier: why a stopped aircraft stands still (own runway bar or hold-short, cause at the head of its wait chain, ordered stop, no clearance, else ground conflict)
SoakTier.cs                    # SoakTier (HardFailure / Progress / Advisory): a finding's tier, which fixes its severity; only HardFailure skips the grace period
SoakFinding.cs                 # One finding per condition (times, duration, peak, aircraft, occurrences); ToJsonLine writes the versioned findings.jsonl line
ISoakDetector.cs               # Detector contract: Observe each SoakTickContext, Finish at the end; detectors report into a FindingAggregator
SoakTickContext.cs             # What a detector sees each sim-second (elapsed time, world snapshot, AI anomalies, caught tick exception as SoakTickException, the STARS conflict-alert and ERAM conflict sets, the log records drained that second)
SoakSnapshot.cs                # Internal: the tick's world snapshot in ordinal callsign order, and indexed by callsign, for the detectors
SoakCondition.cs               # SoakConditionOpen / SoakConditionUpdate, keyed by (detector id, subject key)
FindingAggregator.cs           # Dedups conditions into findings: grace period (GraceSeconds), per-detector and per-aircraft caps, synthesized "suppressed N further findings" entries; HardOrProgressStarts counts Hard/Progress starts so a host can snapshot on open
SoakDetectorRegistry.cs        # Every soak detector by id, in tier order (HardFailure, Progress, Advisory), with its tier, a one-line description and a factory taking the FindingAggregator; Find(id) for detector flags
Detectors/TickExceptionDetector.cs # tick-exception: one HardFailure finding carrying the stack of a caught tick exception
Detectors/AiRejectionDetector.cs # ai-rejection: AI anomaly ledger to Progress findings; rejected commands dedup by (position, verb, reason template); StuckAircraft, DepartureQueueStalled and LongWait are ignored
Detectors/StuckAircraftDetector.cs # stuck-aircraft: Progress findings for a movement-phase stall (departure queue exempt) and, keyed "orphan|<callsign>", for an orphaned flight receding past its last route fix (empty route with an assigned heading: its flight-plan destination)
Detectors/GridlockDetector.cs  # gridlock: a Progress finding for a stopped cycle of the ground yield graph, keyed by its sorted callsigns joined by '+'; aircraft whose yield path reaches it are occurrences
Detectors/CompletionAccountingDetector.cs # completion-accounting: a HardFailure finding for an aircraft that left the world still Active (no completion record), found by diffing the previous tick's references; shadows and non-overlay unsupported ghosts excluded
Detectors/SeparationDetector.cs # conflict-alert and eram-conflict: an Advisory finding per conflict id while the pair is in the STARS or ERAM conflict set, VFR-VFR pairs tagged
Detectors/PhysicsSanityDetector.cs # physics-sanity: HardFailure findings keyed "<kind>|<callsign>" for non-finite state, altitude or ground speed out of bounds, and a one-second teleport that no shadow, respawn or WARP/WARPG explains
Detectors/SimLogErrorDetector.cs # simlog-error: a HardFailure finding per (level, category, message template) of captured Error-or-above log records, counting repeats

# Testing/
TestRunFolder.cs               # One test process's temp app-data folder, marked with its pid (`Create`), and the sweep of ended processes' folders (`SweepStaleDirs`; one-hour grace for a folder without a marker), shared by the client test assemblies' ModuleInit
TestVnasData.cs                # Shared test data loader: NavData and CIFP pinned to the committed TestData files (`PinnedNavDataOptions`, `PinnedCifpOptions`, `PinCommittedData`), AircraftSpecs, AircraftCwt, FaaAcd, AircraftProfiles, FacilityOpsDatabase (from Data/FacilityOps). The AircraftSpecs, AircraftCwt and FaaAcd loaders throw on a missing or empty file. EnsureAircraftDataInitialized loads just the aircraft tables once per process without touching the NavigationDatabase singleton, for a harness (e.g. yaat-server's RoomEngineTestHarness) that installs its own

Proto/nav_data.proto           # Compiled by Grpc.Tools → NavDataSet
```
