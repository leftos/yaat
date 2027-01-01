using System.Text.Json.Serialization;
using Yaat.Sim.Asdex;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation.Coast;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>
/// Snapshot of SimScenarioState (queues, settings, ATC positions, timing).
/// </summary>
public sealed class ScenarioSnapshotDto
{
    public required string ScenarioId { get; init; }
    public required string ScenarioName { get; init; }
    public required int RngSeed { get; init; }

    // Optional — null in snapshots that predate it; the loader then keeps the instant it resolved from the
    // recording manifest (or the room clock for a live session).
    public DateTime? SessionStartUtc { get; init; }

    // Optional — null when the controller AI is off and in every snapshot that predates it.
    public ControllerAiConfigDto? ControllerAi { get; init; }

    public string? PrimaryAirportId { get; init; }
    public required double ElapsedSeconds { get; init; }

    // Settings
    public required bool AutoClearedToLand { get; init; }

    // Optional — a snapshot written before V35 carries the bool LegacyAutoCrossRunway instead, which
    // SnapshotSchemaMigrator maps here (true → All, false or absent → Off). Settable for that migration.
    public AutoCrossRunwayMode AutoCrossRunwayMode { get; set; }

    /// <summary>
    /// The pre-V35 on/off auto-cross switch, read only so <see cref="SnapshotSchemaMigrator"/> can map it to
    /// <see cref="AutoCrossRunwayMode"/>; nulled there, so a rewritten snapshot drops it.
    /// </summary>
    [JsonPropertyName("AutoCrossRunway")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyAutoCrossRunway { get; set; }

    // Optional — defaults to false so older snapshots and bundles (which predate issue #175)
    // replay faithfully without the parallel-runway auto-pull-up. New snapshots carry the actual
    // scenario value (true by default on live sessions).
    public bool AutoPullUpToParallel { get; init; }

    // A snapshot written before V61 carries the bool LegacyAutoGoAroundOnOccupiedRunway instead, which SnapshotSchemaMigrator
    // maps here (the simulation default, with RunwayOccupied added when it was true). Settable for that migration.
    public AutoGoAroundReasons AutoGoArounds { get; set; } = AutoGoAroundReasonsExtensions.SimDefault;

    /// <summary>
    /// The pre-V61 occupied-runway go-around switch, read only so <see cref="SnapshotSchemaMigrator"/> can map it to
    /// <see cref="AutoGoArounds"/>; nulled there, so a rewritten snapshot drops it.
    /// </summary>
    [JsonPropertyName("AutoGoAroundOnOccupiedRunway")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyAutoGoAroundOnOccupiedRunway { get; set; }
    public bool AutoRejectTakeoffOnOccupiedRunway { get; init; }

    // Optional — snapshots that predate the same-runway arrival spacing restore with the pass off.
    public bool AutoArrivalSpacingOnOccupiedRunway { get; init; }

    // Optional — snapshots that predate the setting restore with scenario strip moves running.
    public bool RunScenarioStripMoves { get; init; } = true;

    // Optional — snapshots that predate live traffic restore with the feature off, an automatic ceiling and no filter.
    public bool LiveTrafficEnabled { get; init; }
    public int LiveTrafficCeilingFt { get; init; }
    public string LiveTrafficFilter { get; init; } = "";

    public required bool ValidateDctFixes { get; init; }
    public required bool IsPaused { get; init; }
    public required double SimRate { get; init; }

    // Optional so older snapshots deserialize cleanly with the default (false = instructor
    // topology). New snapshots always carry the current value.
    public bool SoloTrainingMode { get; init; }

    // Optional so a snapshot written before the field existed restores the default (false: solo refuses the
    // RPO-only commands).
    public bool SoloRpoCommandsAllowed { get; init; }

    public int SoloParkingInitialCallupRatePercent { get; init; } = 100;

    public int SoloArrivalGeneratorRatePercent { get; init; } = 100;

    // Optional — defaults to 0 (no random GAs) so older snapshots and bundles preserve
    // the original behavior where AI pilots never spontaneously go around.
    public int SoloGoAroundProbabilityPercent { get; init; }

    // Optional — defaults to false so older snapshots and pre-feature recordings replay with the
    // original uniform final-approach-speed reduction.
    public bool FinalApproachSpeedVarietyEnabled { get; init; }

    // Optional and left out while false, so a snapshot or recording without it restores with radio collisions off and a
    // snapshot of a session without them stays byte-identical; no migrator step.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RadioCollisions { get; init; }

    // Optional and left out while Sequential, so a snapshot or recording without it goes on giving codes in order; no migrator
    // step.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public BeaconAllocation BeaconAllocation { get; init; }

    // Optional — absent reads Instant, so older snapshots and pre-ramp recordings replay with instant-rate turns.
    public TurnModel TurnModel { get; init; }

    public bool HasSoloParkingInitialCallupSource { get; init; }

    public bool HasSoloArrivalGeneratorSource { get; init; }

    public double NextSoloParkingInitialCallupSlotSeconds { get; init; }

    // Optional — defaults to false so older snapshots and bundles preserve the original
    // orange-Warning behavior for sim-initiated pilot transmissions.
    public bool RpoShowPilotSpeech { get; init; }

    // Optional — absent reads false, so older snapshots and recordings replay with no descent line in an RPO room.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PilotsSayWhenToDescend { get; init; }

    // Command-run delay (pilot-reaction). Optional — defaults to 0 (disabled) so older snapshots and
    // bundles replay with no command-run delay.
    public int CommandRunDelayMinSeconds { get; init; }
    public int CommandRunDelayMaxSeconds { get; init; }

    // Dynamic-weather reconstruction. Optional — older snapshots default to disabled / no source,
    // matching the pre-fix behavior where dynamic METARs and timeline evolution stopped after a
    // snapshot-based rewind. New snapshots carry the live intent and the source JSON used to rebuild
    // WeatherTimeline on restore.
    public bool MetarReissuanceEnabled { get; init; }
    public string? WeatherSourceJson { get; init; }

    // Timing
    public required double AutoAcceptDelaySeconds { get; init; }
    public required bool IsStudentTowerPosition { get; init; }

    // Auto delete
    public string? ScenarioAutoDeleteMode { get; init; }
    public string? ClientAutoDeleteOverride { get; init; }

    /// <summary>Optional: earlier snapshots lack it and restore null (departures kept).</summary>
    public double? DepartureAutoDeleteDistanceNm { get; init; }

    /// <summary>Optional: earlier snapshots lack it and keep the scenario's literal mode (no derived Parked default).</summary>
    public bool HasOngoingTrafficSource { get; init; }

    // ATC
    public string? ArtccId { get; init; }
    public TrackOwnerDto? StudentPosition { get; init; }
    public TcpDto? StudentTcp { get; init; }
    public string? StudentPositionType { get; init; }

    // The lowest position type the solo student works, as the enum's number. Left out of the JSON while unset; a
    // snapshot that predates it restores null, the student answering every call type.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AtcPositionLevel? StudentLowestWorkedLevel { get; init; }

    // The evaluator's, not the scenario's, so the engine sets it after the scenario is captured. Left out of the JSON when
    // null; a solo snapshot that predates it restores as a session with a command issued, so it is graded.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SessionGradabilityDto? Gradability { get; set; }

    /// <summary>
    /// The resolved ATC roster (<c>SimScenarioState.AtcPositions</c>). Optional: absent in snapshots that predate it.
    /// A null restores nothing and <b>leaves the loader's roster in place</b> — unlike the other nullable server-side
    /// fields, whose only source is the snapshot: the roster's other source is the scenario load, so clearing it on a
    /// pre-feature snapshot would strip a live room's positions on rewind.
    /// </summary>
    public List<AtcPositionDto>? AtcPositions { get; init; }

    // Queues
    public List<DelayedSpawnDto>? DelayedQueue { get; init; }
    public List<ScheduledTriggerDto>? TriggerQueue { get; init; }
    public List<ScheduledPresetDto>? PresetQueue { get; init; }
    public List<GeneratorStateDto>? Generators { get; init; }
    public List<VfrArrivalGeneratorStateDto>? VfrArrivalGenerators { get; init; }
    public List<OverflightGeneratorStateDto>? OverflightGenerators { get; init; }
    public List<DelayedHandoffDto>? DelayedHandoffQueue { get; init; }

    // Coordination channels (stored as serializable DTOs)
    public Dictionary<string, CoordinationChannelDto>? CoordinationChannels { get; init; }

    // Hold-for-release. Optional so older snapshots deserialize cleanly (no airports armed, no
    // pending releases).
    public List<string>? HeldDepartureAirports { get; init; }
    public List<ScheduledReleaseDto>? ReleaseQueue { get; init; }

    // Active TIMER countdowns. Optional so older snapshots deserialize cleanly (no timers).
    public List<ActiveTimerDto>? ActiveTimers { get; init; }
    public int NextTimerId { get; init; }

    // The ASDE-X Safety Logic configuration of every ASDE-X facility, keyed by facility id in ordinal order: the load's
    // seed, with each facility a display pushed for replaced by its push. Optional: null in snapshots that predate it and
    // whenever no facility has one (no ARTCC config, no ASDE-X facility or no navdata runways), which is also what the
    // scenario state then holds, as an empty map.
    public Dictionary<string, AsdexSafetyLogicConfigDto>? AsdexSafetyLogicConfigs { get; set; }

    // The single scenario-wide configuration snapshots before V36 carried; SnapshotSchemaMigrator moves it under the
    // primary airport's facility in AsdexSafetyLogicConfigs and nulls it, so a rewritten snapshot drops it.
    [JsonPropertyName("AsdexSafetyLogicConfig")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AsdexSafetyLogicConfigDto? LegacyAsdexSafetyLogicConfig { get; set; }

    // The ASDE-X Safety Logic alerts standing at the moment of the snapshot, ordinal-sorted by facility then id. Optional:
    // null in snapshots that predate it and in every second where the detector found nothing, which is also what the
    // scenario state then holds. Snapshotted because the per-tick diff against it is what decides which alerts a display
    // is told about — a restore that started from an empty set would re-announce every standing alert.
    public List<AsdexSafetyAlertDto>? ActiveAsdexAlerts { get; set; }

    // The ASDE-X opposite-direction pair memory at the moment of the snapshot, ordinal-sorted by facility then pair key.
    // Optional: absent in snapshots that predate it and whenever no pair is remembered, and an absent list restores as an
    // empty memory, so no migrator step. Left out of the JSON while empty, so a snapshot without it stays byte-identical.
    // Snapshotted because a restore that lost it would raise the RWY OCCUPIED the live run withheld after an OPP DIR alert.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<AsdexOppDirPairDto>? AsdexOppDirPairs { get; init; }

    // The tracks still coasting after their aircraft left the world, in the dictionary's ordinal callsign order and
    // each facet in its registered order. Optional: null in snapshots that predate it and whenever nothing is
    // coasting, which is also what the scenario state then holds. Snapshotted because a restore of an empty set would
    // lose a coast the live run had registered, and the coasts registered in the undone future would otherwise coast
    // on after a rewind.
    public List<DisconnectCoastDto>? DisconnectCoasts { get; init; }

    // The live-traffic callsigns the instructor hid with DEL, ordinal-sorted. Optional: null in snapshots that predate
    // it and whenever nothing is hidden, which is also what the scenario state then holds.
    public List<string>? SuppressedLiveTraffic { get; init; }

    // The room's active runways, airport → token list (e.g. "OAK" → ["D28L","A28R","30"]), each list in the order the
    // room named it. Left out of the JSON while the room has named none (unlike this DTO's other nullable members,
    // which are written as null), so a snapshot without active runways stays byte-identical.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, List<string>?>? ActiveRunways { get; init; }

    // The active runways without the changes timed ARWY triggers made, in ActiveRunways' shape. Left out of the JSON while
    // the two are the same, so absent means "the same as ActiveRunways"; when they differ and this one names no airport it
    // is an empty dictionary.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, List<string>?>? ActiveRunwaysWithoutTriggers { get; init; }
}

/// <summary>Snapshot of one standing <c>AsdexSafetyAlert</c>: the detector rebuilds an identical record from the
/// world, so this exists to keep the set a rewind or a session restore lands on identical to the live one.</summary>
public sealed class AsdexSafetyAlertDto
{
    // The ASDE-X facility the alert stands at. Empty in snapshots before V36, which SnapshotSchemaMigrator fills in.
    public string FacilityId { get; set; } = "";
    public required string Id { get; init; }

    // Serialized by number. Settable so SnapshotSchemaMigrator can rewrite a retired kind.
    public required AsdexAlertKind Kind { get; set; }
    public required List<string> RunwayIds { get; init; }
    public required List<string> Callsigns { get; init; }
    public required List<string> MessageLines { get; init; }
    public required bool PlayAuralAlert { get; init; }

    // True on a closed-runway alert raised for an arrival (aural ends with GO AROUND). Absent before V41, which reads false.
    public bool GoAround { get; init; }

    // The runway end each aircraft in Callsigns uses, on a converging alert only; null on every other kind, and absent
    // from their JSON. Not required, since only converging alerts write it.
    public List<string>? RunwayEnds { get; init; }
}

/// <summary>
/// Snapshot of one remembered ASDE-X opposite-direction pair: its facility, its pair key ("28L|DAL2988,DAL530") and what
/// it was last raised with (<c>AsdexOppDirRaise</c>).
/// </summary>
public sealed class AsdexOppDirPairDto
{
    public required string FacilityId { get; init; }
    public required string PairKey { get; init; }

    // The raise the pair was last remembered with: its kind, the callsign named first, and whether each aircraft (in
    // ordinal callsign order) was a runway user. Optional and left out while null, so a snapshot that predates them
    // restores the pair with no raise, which the detector works out afresh; no migrator step.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AsdexAlertKind? Kind { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FirstCallsign { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OrdinalFirstIsUser { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? OrdinalSecondIsUser { get; init; }
}

/// <summary>Snapshot of one coasting <c>AircraftDisconnectCoast</c>: the last position and velocity the removed track
/// dead-reckons from, and every display still coasting it. Snapshotted so a rewind or a session restore lands on the
/// coast set the live run had rather than dropping a standing coast or keeping one the rewind undid.</summary>
public sealed class DisconnectCoastDto
{
    public required string Callsign { get; init; }
    public required LatLon Anchor { get; init; }
    public required double AnchorTrackDeg { get; init; }
    public required double AnchorGroundSpeed { get; init; }
    public required double CoastStartSimSeconds { get; init; }
    public required List<DisconnectCoastFacetDto> Facets { get; init; }
}

/// <summary>Snapshot of one <c>DisconnectCoastFacet</c>: a display the track coasts on and the sim second it stops.</summary>
public sealed class DisconnectCoastFacetDto
{
    public required DisconnectCoastScope Scope { get; init; }
    public required string? FacilityId { get; init; }
    public required bool IsDrop { get; init; }
    public required double DeadlineSimSeconds { get; init; }

    // The running coverage coast an ERAM facet carries on; left out while null, so older data restores without one.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public EramSweepSampleDto? EramAnchor { get; init; }
}

/// <summary>Snapshot of <c>AsdexSafetyLogicConfig</c>: the configured runway footprints, the runway-configuration id they came from,
/// and the positions whose arrival alerts are inhibited.</summary>
public sealed class AsdexSafetyLogicConfigDto
{
    public required List<AsdexRunwayConfigDto> Runways { get; init; }
    public required string RunwayConfigurationId { get; init; }
    public required List<string> InhibitedArrivalAlertPositionIds { get; init; }

    // Optional and left out while false, so a snapshot written before it existed restores as not chosen.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RunwayConfigurationChosen { get; init; }

    // Position id → sim second its inhibit was set; left out while empty. A snapshot without it restores each inhibited
    // position as set at the snapshot's own second.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, double>? InhibitStartSeconds { get; init; }

    // Runway-configuration id → sim second an ARWY re-pick moved away from it; left out while empty.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, double>? SupersededConfigurationIds { get; init; }
}

/// <summary>Snapshot of one <c>AsdexRunwayConfig</c>.</summary>
public sealed class AsdexRunwayConfigDto
{
    public required string Id { get; init; }
    public required List<LatLon> AreaPoints { get; init; }
    public required bool IsClosed { get; init; }
}

/// <summary>
/// One entry of the resolved ATC roster: the scenario's <c>atc</c> record plus the owner and TCP the room's ARTCC
/// configuration resolved it to. The scenario JSON carries only the unresolved record, so this is what lets a run
/// with no ARTCC config — a Sim-side replay of a recording — auto-track and resolve positions as the live room did.
/// </summary>
public sealed class AtcPositionDto
{
    public required string Id { get; init; }
    public required string ArtccId { get; init; }
    public required string FacilityId { get; init; }
    public required string PositionId { get; init; }
    public bool AutoConnect { get; init; }
    public required List<string> AutoTrackAirportIds { get; init; }
    public required TrackOwnerDto Owner { get; init; }
    public TcpDto? Tcp { get; init; }
}

/// <summary>
/// One queued spawn. From schema 54 the aircraft is an <see cref="AircraftSnapshotDto"/> (phases included) beside the loader's
/// metadata; an older snapshot carries only <see cref="AircraftJson"/>, the raw <c>LoadedAircraft</c> JSON, whose phases
/// were never written.
/// </summary>
public sealed class DelayedSpawnDto
{
    /// <summary>The raw <c>LoadedAircraft</c> JSON a pre-54 snapshot carries; null from 54 on.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AircraftJson { get; init; }

    /// <summary>The queued aircraft, captured and restored the way a live aircraft is; null in a pre-54 snapshot.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AircraftSnapshotDto? Aircraft { get; init; }

    public int SpawnDelaySeconds { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DeferralReason { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<PresetCommand>? PresetCommands { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AutoTrackConditions? AutoTrackConditions { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? AutoTrackMessages { get; init; }

    public required int SpawnAtSeconds { get; init; }

    // Optional — defaults false so older snapshots deserialize with the spawn un-held.
    public bool HeldForRelease { get; init; }
}

public sealed class ScheduledReleaseDto
{
    public required string Airport { get; init; }
    public string? Callsign { get; init; }
    public required double FireAtSeconds { get; init; }
}

public sealed class ActiveTimerDto
{
    public required int Id { get; init; }
    public string? Callsign { get; init; }
    public string? Message { get; init; }
    public required double FireAtSeconds { get; init; }
    public required double TotalSeconds { get; init; }
}

public sealed class ScheduledTriggerDto
{
    public required string Command { get; init; }
    public required int FireAtSeconds { get; init; }
}

public sealed class ScheduledPresetDto
{
    public required string Callsign { get; init; }
    public required string Command { get; init; }
    public required double FireAtSeconds { get; init; }
}

public sealed class GeneratorStateDto
{
    public required string ConfigJson { get; init; }
    public required RunwayInfoDto Runway { get; init; }
    public required double NextSpawnSeconds { get; init; }
    public required bool WasActive { get; init; }
}

public sealed class VfrArrivalGeneratorStateDto
{
    public required string ConfigJson { get; init; }
    public required double NextSpawnSeconds { get; init; }
    public required bool WasActive { get; init; }
}

public sealed class OverflightGeneratorStateDto
{
    public required string ConfigJson { get; init; }
    public required double NextSpawnSeconds { get; init; }
    public required bool WasActive { get; init; }
}

public sealed class DelayedHandoffDto
{
    public required string Callsign { get; init; }
    public required TrackOwnerDto Target { get; init; }
    public required int FireAtSeconds { get; init; }
}

public sealed class CoordinationChannelDto
{
    public required string Id { get; init; }
    public required string ListId { get; init; }
    public required string Title { get; init; }
    public List<TcpDto>? SendingTcps { get; init; }
    public List<CoordinationReceiverDto>? Receivers { get; init; }
    public List<CoordinationItemDto>? Items { get; init; }
    public required int NextSequence { get; init; }
}

public sealed class CoordinationReceiverDto
{
    public required TcpDto Tcp { get; init; }
    public required bool IsAutoRelease { get; init; }
}

public sealed class CoordinationItemDto
{
    public required string Id { get; init; }
    public required string AircraftId { get; init; }
    public required int Status { get; init; }
    public required string Message { get; init; }
    public double? ExpireTime { get; init; }
    public required TcpDto OriginTcp { get; init; }
    public required string ExitFix { get; init; }
    public required bool WasAutomaticRelease { get; init; }
    public required int SequenceNumber { get; init; }
}

/// <summary>Snapshot of <c>ControllerAiConfig</c>: the AI's seed, the staffed position ids, and role overrides as role names.</summary>
public sealed class ControllerAiConfigDto
{
    public required int Seed { get; init; }

    public string? RunwayInUse { get; init; }

    /// <summary>Airport id → runway configuration name fixed for the session. Optional: earlier snapshots lack it.</summary>
    public Dictionary<string, string> RunwayConfigurations { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public List<string> EnabledPositionIds { get; init; } = [];

    public Dictionary<string, string> RoleOverrides { get; init; } = new(StringComparer.Ordinal);
}
