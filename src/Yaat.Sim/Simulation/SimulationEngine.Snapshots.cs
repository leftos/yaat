using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Asdex;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Coast;
using Yaat.Sim.Simulation.Eram;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Training;
using Yaat.Sim.Weather;

namespace Yaat.Sim.Simulation;

// Snapshot capture and restore, for both the sim state and the server's slice of it.
public sealed partial class SimulationEngine
{
    public StateSnapshotDto CaptureSnapshot()
    {
        SimScenarioState scenario = Scenario ?? throw new InvalidOperationException("No scenario loaded.");
        List<AircraftState> aircraft = World.GetSnapshot();
        // A quiet frequency writes no entry, so a snapshot of quiet frequencies writes no field at all.
        List<FrequencySnapshotDto> frequencies = CaptureFrequencies();
        if (World.Weather is { WindGrid: not null, WindGridHash: null } unnamedGridWeather)
        {
            Logger.WeatherFliesAGFSWindGrid(unnamedGridWeather.Name);
        }

        ScenarioSnapshotDto scenarioDto = scenario.ToSnapshot();
        scenarioDto.Gradability = SoloTrainingEvaluator.Gradability.ToSnapshot(scenario.SoloTrainingMode);

        return new StateSnapshotDto
        {
            ElapsedSeconds = scenario.ElapsedSeconds,
            Rng = World.Rng.GetState(),
            WeatherJson = World.Weather is not null ? JsonSerializer.Serialize(World.Weather) : null,
            Frequencies = frequencies.Count > 0 ? frequencies : null,
            Aircraft = [.. aircraft.Select(ac => ac.ToSnapshot())],
            Scenario = scenarioDto,
            Server = CaptureServerSnapshot(aircraft),
        };
    }

    /// <summary>
    /// One entry per frequency, in key order, that has meter transmissions or a queue and gates to restore; quiet ones
    /// are left out.
    /// </summary>
    private List<FrequencySnapshotDto> CaptureFrequencies()
    {
        List<FrequencySnapshotDto> frequencies = [];
        foreach ((string key, FrequencyState frequency) in World.Frequencies)
        {
            List<FrequencyTransmissionDto> transmissions =
            [
                .. frequency.ActivityMeter.Transmissions.Select(t => new FrequencyTransmissionDto { Start = t.Start, Duration = t.Duration }),
            ];
            FrequencyStateDto? state = frequency.ToSnapshot();
            if ((transmissions.Count > 0) || (state is not null))
            {
                frequencies.Add(
                    new FrequencySnapshotDto
                    {
                        Key = key,
                        Transmissions = transmissions.Count > 0 ? transmissions : null,
                        State = state,
                    }
                );
            }
        }

        return frequencies;
    }

    /// <summary>
    /// Rebuilds the room's active runways from a snapshot's airport → token lists. The tokens were valid when the
    /// snapshot was written, so they are read with no navigation-database check; a null list, a null entry or a token
    /// that does not parse drops that airport and is logged, so a corrupt snapshot neither throws nor restores a bad
    /// runway silently.
    /// </summary>
    private ActiveRunways RestoreActiveRunways(Dictionary<string, List<string>?>? byAirport)
    {
        var warnings = new List<string>();
        ActiveRunways runways = ActiveRunwayListParser.FromTokenLists(byAirport, "Snapshot active runways", warnings);
        foreach (string warning in warnings)
        {
            Logger.SnapshotRestoreWarning(warning);
        }

        return runways;
    }

    /// <summary>
    /// Restores the active runways and the list without the timed triggers' changes, which a snapshot leaves out when the
    /// two are the same.
    /// </summary>
    private void RestoreActiveRunwayLists(SimScenarioState scenario, ScenarioSnapshotDto dto)
    {
        scenario.ActiveRunways = RestoreActiveRunways(dto.ActiveRunways);
        scenario.ActiveRunwaysWithoutTriggers = dto.ActiveRunwaysWithoutTriggers is { } withoutTriggers
            ? RestoreActiveRunways(withoutTriggers)
            : scenario.ActiveRunways;
    }

    public void RestoreFromSnapshot(StateSnapshotDto snapshot)
    {
        SnapshotSchemaMigrator.Migrate(snapshot);

        World.Clear();
        // Restoring the meter's transmissions replaces whatever the run carried past the rewind point, so stale airtime
        // from before a rewind never survives; an absent field empties the meter.
        World.ClearFrequencies();
        foreach (FrequencySnapshotDto frequency in snapshot.Frequencies ?? [])
        {
            World
                .Frequency(frequency.Key)
                .ActivityMeter.Restore([.. (frequency.Transmissions ?? []).Select(t => new FrequencyTransmission(t.Start, t.Duration))]);
        }

        _loggedExitCapacityRefusals.Clear();
        World.Rng = new SerializableRandom(snapshot.Rng.S0, snapshot.Rng.S1, snapshot.Rng.S2, snapshot.Rng.S3);
        World.Weather = snapshot.WeatherJson is not null ? JsonSerializer.Deserialize<WeatherProfile>(snapshot.WeatherJson) : null;
        if (World.Weather is { } restoredWeather)
        {
            // The snapshot's weather is not parsed through WeatherTimelineParser, so its GFS grid is resolved here.
            WindGridRegistry.Attach(restoredWeather);
        }

        ScenarioSnapshotDto scenarioDto = snapshot.Scenario;

        // Resolve ground layout for the primary airport
        AirportGroundLayout? groundLayout = null;
        if (scenarioDto.PrimaryAirportId is not null)
        {
            groundLayout = _groundData.GetLayout(scenarioDto.PrimaryAirportId);
            World.GroundLayout = groundLayout;
        }

        foreach (AircraftSnapshotDto acDto in snapshot.Aircraft)
        {
            // Each aircraft goes back to the layout it was carrying, not to the primary airport's: AircraftGroundOps
            // persists the airport id for exactly this (the layout itself is [JsonIgnore]), and an aircraft bound to a
            // second field — an arrival to a satellite, a departure that taxied there — would otherwise come back from
            // a rewind measuring its final against the primary's runways. That flips on-final and distance-to-threshold
            // verdicts across a rewind, which replay determinism does not allow. The primary stays the fallback for a
            // snapshot that carries no id, or one naming a field this engine's ground data has no map for, unless the
            // aircraft is on the ground at, or landing at, an airport with no layout: it comes back with none, as it ran.
            AirportGroundLayout? aircraftLayout = RestoredLayout(acDto, groundLayout);
            var ac = AircraftState.FromSnapshot(acDto, aircraftLayout);
            World.AddAircraft(ac);
        }

        // A departure-strip reprint queued before the capture prints at the restored run's next strip step.
        RecountPendingDepartureStripReprints();

        // The queue and gates come back after the aircraft: adding an aircraft that replaces an existing callsign calls
        // SimulationWorld's departed-aircraft release, which would drop the restored exchanges before they could hold a frequency.
        foreach (FrequencySnapshotDto frequency in snapshot.Frequencies ?? [])
        {
            World.Frequency(frequency.Key).Restore(frequency.State);
        }

        // Restore scenario state — we need the original scenario JSON from the existing Scenario
        // (it's not in the snapshot DTO since it's immutable). The caller must ensure Scenario
        // is pre-populated with the original scenario metadata before calling RestoreFromSnapshot.
        if (Scenario is not null)
        {
            Scenario.ElapsedSeconds = scenarioDto.ElapsedSeconds;
            if (scenarioDto.SessionStartUtc is { } sessionStartUtc)
            {
                Scenario.SessionStartUtc = sessionStartUtc;
            }

            Scenario.AutoClearedToLand = scenarioDto.AutoClearedToLand;
            Scenario.AutoCrossRunwayMode = scenarioDto.AutoCrossRunwayMode;
            Scenario.AutoPullUpToParallel = scenarioDto.AutoPullUpToParallel;
            Scenario.AutoGoArounds = scenarioDto.AutoGoArounds;
            Scenario.AutoRejectTakeoffOnOccupiedRunway = scenarioDto.AutoRejectTakeoffOnOccupiedRunway;
            Scenario.AutoArrivalSpacingOnOccupiedRunway = scenarioDto.AutoArrivalSpacingOnOccupiedRunway;
            Scenario.RunScenarioStripMoves = scenarioDto.RunScenarioStripMoves;
            Scenario.LiveTrafficEnabled = scenarioDto.LiveTrafficEnabled;
            Scenario.LiveTrafficCeilingFt = scenarioDto.LiveTrafficCeilingFt;
            Scenario.LiveTrafficFilter = scenarioDto.LiveTrafficFilter;
            Scenario.ValidateDctFixes = scenarioDto.ValidateDctFixes;
            Scenario.SoloTrainingMode = scenarioDto.SoloTrainingMode;
            Scenario.SoloRpoCommandsAllowed = scenarioDto.SoloRpoCommandsAllowed;
            Scenario.SoloParkingInitialCallupRatePercent = scenarioDto.SoloParkingInitialCallupRatePercent;
            Scenario.SoloArrivalGeneratorRatePercent = scenarioDto.SoloArrivalGeneratorRatePercent;
            Scenario.SoloGoAroundProbabilityPercent = ScenarioPacing.ClampGoAroundProbabilityPercent(scenarioDto.SoloGoAroundProbabilityPercent);
            Scenario.FinalApproachSpeedVarietyEnabled = scenarioDto.FinalApproachSpeedVarietyEnabled;
            Scenario.RadioCollisions = scenarioDto.RadioCollisions;
            Scenario.TurnModel = scenarioDto.TurnModel;
            Scenario.HasSoloParkingInitialCallupSource = scenarioDto.HasSoloParkingInitialCallupSource;
            Scenario.HasSoloArrivalGeneratorSource = scenarioDto.HasSoloArrivalGeneratorSource;
            Scenario.NextSoloParkingInitialCallupSlotSeconds = scenarioDto.NextSoloParkingInitialCallupSlotSeconds;
            Scenario.RpoShowPilotSpeech = scenarioDto.RpoShowPilotSpeech;
            Scenario.MetarReissuanceEnabled = scenarioDto.MetarReissuanceEnabled;
            Scenario.WeatherSourceJson = scenarioDto.WeatherSourceJson;
            // The config is state; the service (brains, staffing, sink) is the host's and is built from the config the host
            // enabled. A host that lets the enabled positions change mid-session must rebuild the service alongside.
            Scenario.ControllerAi = scenarioDto.ControllerAi is { } controllerAi ? ControllerAiConfig.FromSnapshot(controllerAi) : null;
            Scenario.AiAnomalies.Clear();
            Scenario.AiCommandFates.Clear();
            ControllerAi?.Reset();

            // Rebuild the forward-evolving weather timeline from the persisted source — otherwise it
            // is lost on a snapshot-based rewind and the weather freezes. World.Weather keeps the
            // snapshot's collapsed profile (restored above) as the authoritative current state.
            Scenario.WeatherTimeline = null;
            if (scenarioDto.WeatherSourceJson is { } weatherSourceJson)
            {
                // Only a timeline is rebuilt: a v1 source is not parsed again, so its grid hash is not resolved a second time.
                Scenario.WeatherTimeline = WeatherTimelineParser.ParseTimeline(weatherSourceJson);
            }

            Scenario.IsPaused = scenarioDto.IsPaused;
            Scenario.SimRate = scenarioDto.SimRate;
            Scenario.CommandRunDelayMinSeconds = scenarioDto.CommandRunDelayMinSeconds;
            Scenario.CommandRunDelayMaxSeconds = scenarioDto.CommandRunDelayMaxSeconds;
            Scenario.AutoAcceptDelay = TimeSpan.FromSeconds(scenarioDto.AutoAcceptDelaySeconds);
            Scenario.IsStudentTowerPosition = scenarioDto.IsStudentTowerPosition;
            Scenario.ScenarioAutoDeleteMode = scenarioDto.ScenarioAutoDeleteMode;
            Scenario.ClientAutoDeleteOverride = scenarioDto.ClientAutoDeleteOverride;
            Scenario.DepartureAutoDeleteDistanceNm = scenarioDto.DepartureAutoDeleteDistanceNm;
            Scenario.HasOngoingTrafficSource = scenarioDto.HasOngoingTrafficSource;
            RestoreActiveRunwayLists(Scenario, scenarioDto);
            Scenario.StudentPosition = scenarioDto.StudentPosition is not null ? TrackOwner.FromSnapshot(scenarioDto.StudentPosition) : null;
            Scenario.StudentTcp = scenarioDto.StudentTcp is not null ? Tcp.FromSnapshot(scenarioDto.StudentTcp) : null;
            World.StudentTcp = Scenario.StudentTcp;
            Scenario.StudentPositionType = scenarioDto.StudentPositionType;
            Scenario.StudentLowestWorkedLevel = scenarioDto.StudentLowestWorkedLevel;

            // A pre-feature snapshot carries no roster; the loader's stays, because the scenario load is the roster's
            // other source (unlike the student position, whose only source is the snapshot on a Sim-side run).
            if (scenarioDto.AtcPositions is { } atcPositions)
            {
                Scenario.AtcPositions = [.. atcPositions.Select(ResolvedAtcPosition.FromSnapshot)];
            }

            // Clear and restore queues
            Scenario.DelayedQueue.Clear();
            Scenario.TriggerQueue.Clear();
            Scenario.PresetQueue.Clear();
            Scenario.DelayedHandoffQueue.Clear();
            Scenario.Generators.Clear();
            Scenario.VfrArrivalGenerators.Clear();
            Scenario.OverflightGenerators.Clear();
            Scenario.HeldDepartureAirports.Clear();
            Scenario.ReleaseQueue.Clear();
            Scenario.ActiveTimers.Clear();

            if (scenarioDto.DelayedQueue is not null)
            {
                foreach (DelayedSpawnDto d in scenarioDto.DelayedQueue)
                {
                    Scenario.DelayedQueue.Add(
                        new DelayedSpawn
                        {
                            Aircraft = RestoreDelayedAircraft(d),
                            SpawnAtSeconds = d.SpawnAtSeconds,
                            HeldForRelease = d.HeldForRelease,
                        }
                    );
                }
            }

            if (scenarioDto.HeldDepartureAirports is not null)
            {
                foreach (string airport in scenarioDto.HeldDepartureAirports)
                {
                    Scenario.HeldDepartureAirports.Add(airport);
                }
            }

            if (scenarioDto.ReleaseQueue is not null)
            {
                foreach (ScheduledReleaseDto r in scenarioDto.ReleaseQueue)
                {
                    Scenario.ReleaseQueue.Add(
                        new ScheduledRelease
                        {
                            Airport = r.Airport,
                            Callsign = r.Callsign,
                            FireAtSeconds = r.FireAtSeconds,
                        }
                    );
                }
            }

            Scenario.NextTimerId = scenarioDto.NextTimerId;
            if (scenarioDto.ActiveTimers is not null)
            {
                foreach (ActiveTimerDto t in scenarioDto.ActiveTimers)
                {
                    Scenario.ActiveTimers.Add(
                        new ActiveTimer
                        {
                            Id = t.Id,
                            Callsign = t.Callsign,
                            Message = t.Message,
                            FireAtSeconds = t.FireAtSeconds,
                            TotalSeconds = t.TotalSeconds,
                        }
                    );
                }
            }

            if (scenarioDto.TriggerQueue is not null)
            {
                foreach (ScheduledTriggerDto t in scenarioDto.TriggerQueue)
                {
                    Scenario.TriggerQueue.Add(new ScheduledTrigger { Command = t.Command, FireAtSeconds = t.FireAtSeconds });
                }
            }

            if (scenarioDto.PresetQueue is not null)
            {
                foreach (ScheduledPresetDto p in scenarioDto.PresetQueue)
                {
                    Scenario.PresetQueue.Add(
                        new ScheduledPreset
                        {
                            Callsign = p.Callsign,
                            Command = p.Command,
                            FireAtSeconds = p.FireAtSeconds,
                        }
                    );
                }
            }

            if (scenarioDto.DelayedHandoffQueue is not null)
            {
                foreach (DelayedHandoffDto h in scenarioDto.DelayedHandoffQueue)
                {
                    Scenario.DelayedHandoffQueue.Add(
                        new DelayedHandoff
                        {
                            Callsign = h.Callsign,
                            Target = TrackOwner.FromSnapshot(h.Target),
                            FireAtSeconds = h.FireAtSeconds,
                        }
                    );
                }
            }

            if (scenarioDto.Generators is not null)
            {
                foreach (GeneratorStateDto g in scenarioDto.Generators)
                {
                    ScenarioGeneratorConfig config = JsonSerializer.Deserialize<ScenarioGeneratorConfig>(g.ConfigJson)!;
                    Scenario.Generators.Add(
                        new GeneratorState
                        {
                            Config = config,
                            Runway = RunwayInfo.FromSnapshot(g.Runway),
                            NextSpawnSeconds = g.NextSpawnSeconds,
                            WasActive = g.WasActive,
                        }
                    );
                }
            }

            if (scenarioDto.VfrArrivalGenerators is not null)
            {
                foreach (VfrArrivalGeneratorStateDto g in scenarioDto.VfrArrivalGenerators)
                {
                    Scenario.VfrArrivalGenerators.Add(
                        new VfrArrivalGeneratorState
                        {
                            Config = JsonSerializer.Deserialize<VfrArrivalGeneratorConfig>(g.ConfigJson)!,
                            NextSpawnSeconds = g.NextSpawnSeconds,
                            WasActive = g.WasActive,
                        }
                    );
                }
            }

            if (scenarioDto.OverflightGenerators is not null)
            {
                foreach (OverflightGeneratorStateDto g in scenarioDto.OverflightGenerators)
                {
                    Scenario.OverflightGenerators.Add(
                        new OverflightGeneratorState
                        {
                            Config = JsonSerializer.Deserialize<OverflightGeneratorConfig>(g.ConfigJson)!,
                            NextSpawnSeconds = g.NextSpawnSeconds,
                            WasActive = g.WasActive,
                        }
                    );
                }
            }

            CoordinationChannelSnapshotMapper.RestoreChannels(Scenario.CoordinationChannels, scenarioDto.CoordinationChannels);

            // Replace, never merge: the snapshot holds every facility's configuration as it stood (the load's seed, and
            // any push before it), and the log's pushes after this snapshot are what move it on. A restore keeps what
            // the snapshot holds rather than re-deriving the seed.
            var restoredConfigs = AsdexSafetyLogicSeed.Empty.ToBuilder();
            foreach ((string facilityId, AsdexSafetyLogicConfigDto configDto) in scenarioDto.AsdexSafetyLogicConfigs ?? [])
            {
                restoredConfigs[facilityId] = AsdexSafetyLogicConfig.FromSnapshot(configDto, scenarioDto.ElapsedSeconds);
            }

            Scenario.AsdexSafetyLogicConfigs = restoredConfigs.ToImmutable();

            // A change marked before the restore belongs to the undone future; the room's resync sends every restored one.
            _asdexConfigChangedFacilities.Clear();

            // Same rule for the standing alerts: a snapshot from before they were raised carries none, and the
            // detector re-raises whatever the restored world still warrants on the next tick.
            Scenario.ActiveAsdexAlerts = RestoreAsdexAlerts(scenarioDto.ActiveAsdexAlerts);
            Scenario.AsdexOppDirPairs = RestoreAsdexOppDirPairs(scenarioDto.AsdexOppDirPairs);

            // Replace, never merge, for the coasts too: a snapshot that predates the feature carries none, and the
            // coasts registered in the undone future must go with it. The pending cleared-callsign list is emptied
            // because the spawns that queued it belong to that same undone future.
            var restoredCoasts = Scenario.DisconnectCoasts.Clear().ToBuilder();
            foreach (DisconnectCoastDto coastDto in scenarioDto.DisconnectCoasts ?? [])
            {
                restoredCoasts[coastDto.Callsign] = new AircraftDisconnectCoast(
                    coastDto.Anchor,
                    coastDto.AnchorTrackDeg,
                    coastDto.AnchorGroundSpeed,
                    coastDto.CoastStartSimSeconds,
                    [.. coastDto.Facets.Select(RestoreDisconnectCoastFacet)]
                );
            }

            Scenario.DisconnectCoasts = restoredCoasts.ToImmutable();

            // Replace, never merge, for the hidden live traffic too: a snapshot that carries none restores an empty set,
            // and the removals the log replays after it hide whatever the live run hid later.
            Scenario.SuppressedLiveTraffic.Clear();
            foreach (string callsign in scenarioDto.SuppressedLiveTraffic ?? [])
            {
                Scenario.SuppressedLiveTraffic.Add(callsign);
            }
        }

        // Reset engine-level state, then restore from snapshot if available
        ResetDisconnectCoastClears();
        ConsolidationState.Clear();
        ConflictAlerts.Conflicts.Clear();
        EramConflicts.Conflicts.Clear();
        EramConflicts.ClearRemovedWithAircraft();
        SoloTrainingEvaluator.Reset();
        SoloTrainingEvaluator.Gradability.Restore(scenarioDto.Gradability, scenarioDto.SoloTrainingMode);
        BeaconCodePool.Clear();

        // Replace, never merge: a pre-feature snapshot (or one with no Server section) restores an empty map, which
        // is what the engine held before the selections were snapshotted.
        PositionSelections.Restore(snapshot.Server?.PositionSelections);
        Attendance.Replace(snapshot.Server?.AttendedPositionIds ?? [], Scenario?.ArtccConfig);
        // Needs the restored configuration and attendance, and must precede the first second, which drops queued calls nobody answers.
        PublishAiStaffing();

        // ClearSession, not Reset: the load that ran before this restore re-derived the bay rack skeleton from the
        // ARTCC, and the snapshot never carried it. A real section is authoritative and replaces the racks too.
        if (snapshot.Server?.Strips is { } stripsDto)
        {
            FlightStripSnapshotMapper.Restore(Strips, stripsDto);
        }
        else
        {
            Strips.ClearSession();
        }

        // Likewise: the load re-derived Tdls.Configs from the ARTCC, and the snapshot never carried them.
        if (snapshot.Server?.Tdls is { } tdlsDto)
        {
            TdlsSnapshotMapper.Restore(Tdls, tdlsDto);
        }
        else
        {
            Tdls.ClearSession();
        }

        // Likewise for the tower lists: the load re-derived their airports from the ARTCC, and only the dwell entries
        // are in the snapshot. Restoring them is what keeps each aircraft's entry second — the P-lists' sort key —
        // from being re-stamped at the restore second.
        TowerListSnapshotMapper.Restore(TowerListTracker, snapshot.Server?.TowerLists);

        // The CRR groups are wholly the snapshot's — nothing in the ARTCC or the load builds one — so a missing
        // section restores none, which is what the engine held before they were snapshotted.
        CrrGroups.Clear();
        foreach (EramCrrGroupSnapshotDto group in snapshot.Server?.CrrGroups ?? [])
        {
            CrrGroups[group.Label] = new EramCrrGroup(group.Label, group.Color, group.Latitude, group.Longitude);
        }

        // The restore replaced the set whole, so the host's next drain re-sends it.
        MarkEramCrrGroupsChanged();

        // The conflict-alert settings are likewise wholly the snapshot's: a missing section restores the defaults.
        EramRoomSettings.Replace((snapshot.Server?.EramConflictSettings ?? []).Select(RestoreEramConflictSettings));

        // So are the sector messages: a missing section restores none.
        EramSectorMessages.Replace((snapshot.Server?.EramSectorMessages ?? []).Select(m => new EramSectorMessage(m.FacilityId, m.SectorId, m.Text)));

        // And the entered weather reports: a missing section restores none.
        EramWeatherReports.Replace(
            (snapshot.Server?.EramWeatherReports ?? []).Select(r => new EramWeatherReport(r.StationId, r.ObservationTime, r.Text, r.EnteredAtUtc))
        );

        if (snapshot.Server is not null)
        {
            RestoreServerSnapshot(snapshot.Server);
        }

        // Advance replay cursors to match the restored scenario time. Without this,
        // a subsequent ReplayOneSecond() would treat actions from t=0 onward as
        // still-pending and re-apply them on top of the restored state. Enables
        // the hybrid-replay pattern: Replay(recording, 0) to load the scenario,
        // RestoreFromSnapshot to jump to a saved state, then ReplayOneSecond to
        // step forward from there with cursors already positioned.
        if (Scenario is not null)
        {
            _replay.ReseekAfterRestore((int)Scenario.ElapsedSeconds);
        }

        BuildRestoredCrossingSlices();
    }

    /// <summary>
    /// Builds each restored runway crossing's slice at the restore: GroundConflictDetector reads it at the top of every physics
    /// sub-tick, before any phase ticks, so a slice left to the first tick resolves the first pass against the stale entry segment.
    /// </summary>
    private void BuildRestoredCrossingSlices()
    {
        foreach (AircraftState aircraft in World.GetSnapshot())
        {
            if (aircraft.Phases?.CurrentPhase is CrossingRunwayPhase { Status: PhaseStatus.Active } crossing)
            {
                crossing.BuildRestoredSlice(BuildPhaseContext(aircraft, 0.0));
            }
        }
    }

    /// <summary>
    /// The layout a restored aircraft comes back with, read as a live one is (<see cref="DropLayoutOfAnotherField"/>). On
    /// the ground at, or landing at, a known field: the one it was carrying when that is the field's, else none, and
    /// <see cref="ResolveGroundLayout"/> supplies the field's own (or none) from the next tick. Any other aircraft: the one
    /// it was carrying, else <paramref name="primary"/>'s.
    /// </summary>
    private AirportGroundLayout? RestoredLayout(AircraftSnapshotDto acDto, AirportGroundLayout? primary)
    {
        AirportGroundLayout? carried = acDto.Ground.LayoutAirportId is { } layoutAirportId ? ResolveAirportLayout(layoutAirportId) : null;
        bool isLanding = IsLanding(
            IsInLandingPhase(acDto.Phases),
            acDto.Phases?.LandingClearance is not null,
            acDto.Pattern.PendingLandingClearanceType is not null
        );
        string? field = FieldAirport(
            acDto.IsOnGround,
            isLanding,
            acDto.Phases?.AssignedRunway?.AirportId,
            acDto.AirportId,
            acDto.FlightPlan.Destination
        );
        if (string.IsNullOrEmpty(field))
        {
            return carried ?? primary;
        }

        return ((carried is not null) && IsLayoutOfField(carried, field)) ? carried : null;
    }

    /// <summary>Whether a snapshot's current phase is a <see cref="LandingPhaseDto"/>; a legacy snapshot may carry no phase list.</summary>
    private static bool IsInLandingPhase(PhaseListDto? phases) =>
        (phases?.Phases is { } list)
        && (phases.CurrentIndex >= 0)
        && (phases.CurrentIndex < list.Count)
        && (list[phases.CurrentIndex] is LandingPhaseDto);

    /// <summary>
    /// A queued spawn's aircraft as captured. From schema 54 it comes back through <see cref="AircraftState.FromSnapshot"/>
    /// with its phases, bound to the layout it carried (none when it carried none); an older snapshot's raw
    /// <c>LoadedAircraft</c> JSON loads as it always did, without the phases it never wrote.
    /// </summary>
    private LoadedAircraft RestoreDelayedAircraft(DelayedSpawnDto d)
    {
        if (d.Aircraft is not { } dto)
        {
            LoadedAircraft legacy = JsonSerializer.Deserialize<LoadedAircraft>(
                d.AircraftJson ?? throw new InvalidDataException($"Delayed spawn at {d.SpawnAtSeconds}s carries neither Aircraft nor AircraftJson")
            )!;
            // Reattach ground layout — excluded from JSON by [JsonIgnore], resolve by airport ID
            if (legacy.State.Ground.LayoutAirportId is { } legacyAirportId)
            {
                legacy.State.Ground.Layout = _groundData.GetLayout(legacyAirportId);
            }

            return legacy;
        }

        AirportGroundLayout? layout = dto.Ground.LayoutAirportId is { } layoutAirportId ? ResolveAirportLayout(layoutAirportId) : null;
        var aircraft = new LoadedAircraft
        {
            State = AircraftState.FromSnapshot(dto, layout),
            SpawnDelaySeconds = d.SpawnDelaySeconds,
            DeferralReason = d.DeferralReason,
            // Aliased, not copied: nothing writes a PresetCommand or AutoTrackConditions after load.
            PresetCommands = [.. d.PresetCommands ?? []],
            AutoTrackConditions = d.AutoTrackConditions,
        };
        aircraft.AutoTrackMessages.AddRange(d.AutoTrackMessages ?? []);
        return aircraft;
    }

    /// <summary>The latched <c>CASUP</c> suppressions ordered by id, so two passes capture the same bytes; null when none.</summary>
    private List<LatchedConflictSuppressionDto>? CaptureConflictSuppressionLatches() =>
        ConflictAlerts.LatchedSuppressions.Count == 0
            ? null
            :
            [
                .. ConflictAlerts
                    .LatchedSuppressions.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => new LatchedConflictSuppressionDto
                    {
                        Id = kv.Key,
                        CallsignA = kv.Value.CallsignA,
                        CallsignB = kv.Value.CallsignB,
                    }),
            ];

    private ServerSnapshotDto CaptureServerSnapshot(List<AircraftState> aircraft)
    {
        var consolidation = ConsolidationState
            .GetSnapshot()
            .ToDictionary(kv => kv.Key, kv => new ConsolidationOverrideDto { ReceivingTcpId = kv.Value.ReceivingTcpId, IsBasic = kv.Value.IsBasic });

        var conflicts = ConflictAlerts
            .Conflicts.Values.Select(c => new ActiveConflictDto
            {
                Id = c.Id,
                CallsignA = c.CallsignA,
                CallsignB = c.CallsignB,
                IsAcknowledged = c.IsAcknowledged,
                Suppressed = c.Suppressed,
                PublishedSuppressed = c.PublishedSuppressed,
            })
            .ToList();

        var beaconCodes = new Dictionary<uint, string>();
        foreach (AircraftState ac in aircraft)
        {
            if (ac.Transponder.AssignedCode > 0)
            {
                beaconCodes[ac.Transponder.AssignedCode] = ac.Callsign;
            }
        }

        var eramConflicts = EramConflicts
            .Conflicts.Values.Select(c => new EramActiveConflictDto
            {
                Id = c.Id,
                CallsignA = c.CallsignA,
                CallsignB = c.CallsignB,
                OwnerFacilityA = c.OwnerFacilityA,
                OwnerFacilityB = c.OwnerFacilityB,
                IntruderCallsign = c.IntruderCallsign,
                Suppressed = c.Suppressed,
                PublishedSuppressed = c.PublishedSuppressed,
            })
            .ToList();

        // Ordered by label, never by the dictionary's own order, so two passes of the same run capture the same bytes;
        // null when there are none, so a session that never made a group snapshots exactly as it did before.
        List<EramCrrGroupSnapshotDto>? crrGroups =
            CrrGroups.Count == 0
                ? null
                :
                [
                    .. CrrGroups
                        .Values.OrderBy(g => g.Label, StringComparer.Ordinal)
                        .Select(g => new EramCrrGroupSnapshotDto
                        {
                            Label = g.Label,
                            Color = g.Color,
                            Latitude = g.Latitude,
                            Longitude = g.Longitude,
                        }),
                ];

        return new ServerSnapshotDto
        {
            ConsolidationOverrides = consolidation,
            ActiveConflicts = conflicts,
            LatchedConflictSuppressions = CaptureConflictSuppressionLatches(),
            EramConflicts = eramConflicts,
            BeaconCodePool = new BeaconCodePoolDto
            {
                AssignedCodes = beaconCodes,
                NextCandidate = BeaconCodePool.NextCandidate,
                BankCursors = new Dictionary<int, uint>(BeaconCodePool.BankCursors),
            },
            PositionSelections = PositionSelections.Snapshot().ToDictionary(kv => kv.Key, kv => kv.Value.ToSnapshot(), StringComparer.Ordinal),
            AttendedPositionIds = [.. Attendance.PositionIds],
            Strips = FlightStripSnapshotMapper.Capture(Strips),
            Tdls = TdlsSnapshotMapper.Capture(Tdls),
            TowerLists = TowerListSnapshotMapper.Capture(TowerListTracker),
            CrrGroups = crrGroups,
            EramConflictSettings = CaptureEramConflictSettings(),
            EramSectorMessages = CaptureEramSectorMessages(),
            EramWeatherReports = CaptureEramWeatherReports(),
        };
    }

    /// <summary>The stored weather reports, ordered by station; null when no station holds one.</summary>
    private List<EramWeatherReportSnapshotDto>? CaptureEramWeatherReports() =>
        EramWeatherReports.Reports.Count == 0
            ? null
            :
            [
                .. EramWeatherReports
                    .Reports.OrderBy(r => r.StationId, StringComparer.Ordinal)
                    .Select(r => new EramWeatherReportSnapshotDto
                    {
                        StationId = r.StationId,
                        ObservationTime = r.ObservationTime,
                        Text = r.Text,
                        EnteredAtUtc = r.EnteredAtUtc,
                    }),
            ];

    /// <summary>The stored sector messages, ordered by facility then sector id; null when no sector holds one.</summary>
    private List<EramSectorMessageSnapshotDto>? CaptureEramSectorMessages() =>
        EramSectorMessages.Messages.Count == 0
            ? null
            :
            [
                .. EramSectorMessages
                    .Messages.OrderBy(m => m.FacilityId, StringComparer.Ordinal)
                    .ThenBy(m => m.SectorId, StringComparer.Ordinal)
                    .Select(m => new EramSectorMessageSnapshotDto
                    {
                        FacilityId = m.FacilityId,
                        SectorId = m.SectorId,
                        Text = m.Text,
                    }),
            ];

    /// <summary>
    /// The facilities holding a non-default conflict-alert setting, ordered by facility id and each sector list ordinally,
    /// so two passes capture the same bytes; null when every facility is at the defaults.
    /// </summary>
    private List<EramConflictSettingsSnapshotDto>? CaptureEramConflictSettings() =>
        EramRoomSettings.Facilities.Count == 0
            ? null
            :
            [
                .. EramRoomSettings
                    .Facilities.Values.OrderBy(f => f.FacilityId, StringComparer.Ordinal)
                    .Select(f => new EramConflictSettingsSnapshotDto
                    {
                        FacilityId = f.FacilityId,
                        CaFunctionOn = f.CaFunctionOn,
                        MciFunctionOn = f.MciFunctionOn,
                        CaDisplayOffSectors = [.. f.CaDisplayOffSectors.Order(StringComparer.Ordinal)],
                        MciDisplayOffSectors = [.. f.MciDisplayOffSectors.Order(StringComparer.Ordinal)],
                    }),
            ];

    private static EramFacilityConflictSettings RestoreEramConflictSettings(EramConflictSettingsSnapshotDto dto) =>
        new(
            dto.FacilityId,
            dto.CaFunctionOn,
            dto.MciFunctionOn,
            dto.CaDisplayOffSectors.ToFrozenSet(StringComparer.Ordinal),
            dto.MciDisplayOffSectors.ToFrozenSet(StringComparer.Ordinal)
        );

    private void RestoreServerSnapshot(ServerSnapshotDto server)
    {
        if (server.ConsolidationOverrides is not null)
        {
            var overrides = server.ConsolidationOverrides.ToDictionary(
                kv => kv.Key,
                kv => new ConsolidationState.ManualOverride(kv.Value.ReceivingTcpId, kv.Value.IsBasic)
            );
            ConsolidationState.Restore(overrides);
        }

        if (server.ActiveConflicts is not null)
        {
            foreach (ActiveConflictDto c in server.ActiveConflicts)
            {
                ConflictAlerts.Conflicts[c.Id] = new ActiveConflict
                {
                    Id = c.Id,
                    CallsignA = c.CallsignA,
                    CallsignB = c.CallsignB,
                    IsAcknowledged = c.IsAcknowledged,
                    Suppressed = c.Suppressed,
                    PublishedSuppressed = c.PublishedSuppressed,
                };
            }
        }

        ConflictAlerts.LatchedSuppressions.Clear();
        foreach (LatchedConflictSuppressionDto latch in server.LatchedConflictSuppressions ?? [])
        {
            ConflictAlerts.LatchedSuppressions[latch.Id] = new LatchedConflictSuppression(latch.CallsignA, latch.CallsignB);
        }

        if (server.EramConflicts is not null)
        {
            foreach (EramActiveConflictDto c in server.EramConflicts)
            {
                EramConflicts.Conflicts[c.Id] = new EramActiveConflict
                {
                    Id = c.Id,
                    CallsignA = c.CallsignA,
                    CallsignB = c.CallsignB,
                    OwnerFacilityA = c.OwnerFacilityA,
                    OwnerFacilityB = c.OwnerFacilityB,
                    IntruderCallsign = c.IntruderCallsign,
                    Suppressed = c.Suppressed,
                    PublishedSuppressed = c.PublishedSuppressed,
                };
            }
        }

        if (server.BeaconCodePool is { } beaconPool)
        {
            if (beaconPool.AssignedCodes is not null)
            {
                foreach (uint code in beaconPool.AssignedCodes.Keys)
                {
                    BeaconCodePool.MarkUsed(code);
                }
            }

            BeaconCodePool.RestoreCursors(beaconPool.NextCandidate, beaconPool.BankCursors);
        }
    }

    private static DisconnectCoastFacet RestoreDisconnectCoastFacet(DisconnectCoastFacetDto dto) =>
        new(
            dto.Scope,
            dto.FacilityId,
            dto.IsDrop,
            dto.DeadlineSimSeconds,
            dto.EramAnchor is null ? null : EramSweepSample.FromSnapshot(dto.EramAnchor)
        );

    // --- Scenario loading ---
}

internal static partial class SimulationEngineSnapshotsLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Weather '{Name}' flies a GFS wind grid that has no hash; a restore of this snapshot flies the FD wind layers"
    )]
    internal static partial void WeatherFliesAGFSWindGrid(this ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Warning}")]
    internal static partial void SnapshotRestoreWarning(this ILogger logger, string warning);
}
