using System.Text.Json.Serialization;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>
/// Complete snapshot of a single aircraft's mutable state.
/// </summary>
public sealed class AircraftSnapshotDto
{
    // Identity
    public required string Callsign { get; init; }
    public required string AircraftType { get; init; }
    public string? ScenarioId { get; init; }
    public required string Cid { get; init; }

    /// <summary>
    /// Operational airport context (e.g. "OAK"). Non-required so older snapshots
    /// deserialize cleanly with the default empty string.
    /// </summary>
    public string AirportId { get; init; } = "";

    /// <summary>
    /// Instructor freetext datablock note. Non-required so older snapshots deserialize
    /// cleanly with the default empty string.
    /// </summary>
    public string Note { get; init; } = "";

    // Position & Physics
    public required LatLon Position { get; init; }
    public required double TrueHeadingDeg { get; init; }
    public required double TrueTrackDeg { get; init; }
    public required double Declination { get; init; }

    /// <summary>
    /// The position <see cref="Declination"/> was computed at (<see cref="AircraftState.DeclinationCachePosition"/>), so a
    /// restored aircraft recomputes its declination where the original did. Null for an aircraft whose cache was cold, and
    /// then left out of the JSON; snapshots written before it existed read null, as a cold cache.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LatLon? DeclinationCachePosition { get; init; }

    /// <summary>
    /// A departure-strip reprint the scripted route queued and the strip step has not printed yet
    /// (<c>AircraftState.PendingDepartureStripReprint</c>). Written only while true and left out of the JSON otherwise, so
    /// earlier snapshots restore none and no SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? PendingDepartureStripReprint { get; init; }

    public required double Altitude { get; init; }
    public required double IndicatedAirspeed { get; init; }
    public required double VerticalSpeed { get; init; }
    public required double BankAngle { get; init; }

    /// <summary>
    /// The applied turn rate under the ramp turn model (<c>AircraftState.AppliedTurnRateDegPerSec</c>). Optional and left out
    /// of the JSON while null: earlier snapshots restore none (the instant model never sets it), so no SnapshotSchemaMigrator
    /// step or SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? AppliedTurnRateDegPerSec { get; init; }
    public required double WindN { get; init; }
    public required double WindE { get; init; }

    /// <summary>
    /// Whether <see cref="WindN"/> and <see cref="WindE"/> came from weather whose wind directions are true
    /// (<see cref="AircraftState.WindComponentsAreTrue"/>). Written only while true and left out of the JSON otherwise, so
    /// earlier snapshots restore false and no SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? WindComponentsAreTrue { get; init; }

    public required AircraftFlightPlanDto FlightPlan { get; init; }
    public required AircraftGroundOpsDto Ground { get; init; }

    public required AircraftTransponderDto Transponder { get; init; }

    public required bool IsOnGround { get; init; }

    /// <summary>Latched once the aircraft has ever been observed airborne (pre-departure discriminator).</summary>
    public bool HasBeenAirborne { get; init; }

    /// <summary>
    /// Cross-phase pilot-comms one-shot: set the first time the aircraft transmits anything
    /// in solo-training mode. Non-required so older snapshots (pre-M10.1.1) deserialize
    /// cleanly with the default <see langword="false"/>.
    /// </summary>
    public bool HasMadeInitialContact { get; init; }

    /// <summary>
    /// Position ids of the AI-staffed positions the pilot already made an initial call to, sorted. Null when none, so
    /// older snapshots (and sessions without the controller AI) serialize exactly as before.
    /// </summary>
    public List<string>? AiInitialContactPositionIds { get; init; }

    /// <summary>
    /// <see cref="AircraftState.AiSpokenToByPositionIds"/>, sorted. Null when none and left out of the JSON then, so an older
    /// snapshot restores an aircraft no AI position has spoken to; no migrator step.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? AiSpokenToByPositionIds { get; init; }

    /// <summary>
    /// Controller callsign-use acknowledgement for VFR Class C entry. Non-required so older
    /// snapshots deserialize cleanly with the default <see langword="false"/>.
    /// </summary>
    public bool HasControllerAcknowledgedInitialContact { get; init; }

    /// <summary>
    /// <see cref="AircraftState.HasQueuedRecall"/>: left out of the JSON while false, so an older snapshot restores the
    /// aircraft with no re-call waiting; no migrator step.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasQueuedRecall { get; init; }

    /// <summary>
    /// The position the pilot is tuned to (<see cref="AircraftState.TunedPosition"/>); null when none is recorded, and then
    /// left out of the JSON. Settable for <see cref="SnapshotSchemaMigrator"/>, which fills it from a pre-V48
    /// <see cref="LegacyHasLeftStudentFrequency"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrackOwnerDto? TunedPosition { get; set; }

    /// <summary>
    /// Whether an AI controller's CT moved the pilot to <see cref="TunedPosition"/> (<see cref="AircraftState.TunedByAiTransfer"/>).
    /// Written only when set, so a snapshot without it deserializes with the default <see langword="false"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TunedByAiTransfer { get; init; }

    /// <summary>
    /// Whether the pilot was put on the student's frequency (<see cref="AircraftState.TunedToStudent"/>). Written only when set, so a
    /// snapshot without it deserializes with the default <see langword="false"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool TunedToStudent { get; init; }

    /// <summary>
    /// How many runway operations the aircraft has made in the sim (<see cref="AircraftState.RunwayOperationCount"/>). Written
    /// only when nonzero, so a snapshot without it deserializes with none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int RunwayOperationCount { get; init; }

    /// <summary>
    /// The controller's plan for the aircraft after the runway (<see cref="AircraftState.TowerPlan"/>); null when none was
    /// stated, and then left out of the JSON, so a snapshot without it deserializes with none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TowerPlanDto? TowerPlan { get; init; }

    /// <summary>
    /// What the aircraft last did as a departure on a runway (<see cref="AircraftState.LastRunwayUse"/>); left out of the JSON
    /// while null, so a snapshot without it deserializes with none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LastRunwayUseDto? LastRunwayUse { get; init; }

    /// <summary>
    /// Whether the instructor was already warned that the airborne check-in is held (<see cref="AircraftState.AirborneCheckInHeldWarned"/>).
    /// Non-required so a pre-V52 snapshot deserializes with the default <see langword="false"/>.
    /// </summary>
    public bool AirborneCheckInHeldWarned { get; init; }

    /// <summary>
    /// The position a MON left the pilot monitoring (<see cref="AircraftState.MonitoringUntilAddressed"/>); null, and left out
    /// of the JSON, when the pilot is not monitoring, so an older snapshot restores with no mark.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TrackOwnerDto? MonitoringUntilAddressed { get; init; }

    /// <summary>
    /// When the first call withheld under the mark would have been made (<see cref="AircraftState.MonitorWithheldCallAtSeconds"/>);
    /// null until one is.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MonitorWithheldCallAtSeconds { get; init; }

    /// <summary>
    /// The airport the pilot was cleared to (<see cref="AircraftState.ClearedDestination"/>). Null in a pre-V53 snapshot,
    /// which <see cref="SnapshotSchemaMigrator"/> seeds from the filed destination; settable for it.
    /// </summary>
    public string? ClearedDestination { get; set; }

    /// <summary>
    /// The altitude the pilot filed when the aircraft was created (<see cref="AircraftState.FiledCruiseAltitudeFt"/>), null
    /// when none was. A pre-V55 snapshot carries none; <see cref="SnapshotSchemaMigrator"/> seeds it from the plan's
    /// altitude; settable for it.
    /// </summary>
    public int? FiledCruiseAltitudeFt { get; set; }

    /// <summary>
    /// The altitude a climb via is capped at, from the filed altitude's form (<see cref="AircraftState.ClimbViaCruiseCapFt"/>),
    /// null for no cap or no filing. A pre-V63 snapshot carries none; <see cref="SnapshotSchemaMigrator"/> seeds it from the
    /// plan's altitude form; settable for it.
    /// </summary>
    public int? ClimbViaCruiseCapFt { get; set; }

    /// <summary>
    /// Through V47 the "left the student's frequency" flag lived here. Read only so <see cref="SnapshotSchemaMigrator"/> can
    /// turn a true one into <see cref="TrackOwner.Elsewhere"/> on <see cref="TunedPosition"/>, then nulled, so a rewritten
    /// snapshot drops it.
    /// </summary>
    [JsonPropertyName("HasLeftStudentFrequency")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyHasLeftStudentFrequency { get; set; }

    /// <summary>
    /// Scenario-elapsed seconds at spawn. Non-required so older snapshots default to 0,
    /// which makes per-aircraft debrief time-on-frequency report from session start for
    /// pre-feature recordings.
    /// </summary>
    public double SpawnedAtSeconds { get; init; }

    /// <summary>
    /// True when the aircraft was produced by an arrival generator. Non-required so older
    /// snapshots default to <see langword="false"/> — pre-feature recordings replay with no
    /// in-trail spacing applied to their generator arrivals.
    /// </summary>
    public bool IsGeneratorArrival { get; init; }
    public bool IsGeneratedOverflight { get; init; }
    public double? OverflightExitDistanceNm { get; init; }

    /// <summary>
    /// Scenario-elapsed seconds at completion (landed / handed off / dropped). Non-required
    /// so older snapshots default to null (still active).
    /// </summary>
    public double? CompletedAtSeconds { get; init; }

    /// <summary>
    /// <see cref="Training.CompletionReason"/> as int for stable serialization. Non-required
    /// so older snapshots default to 0 (Active).
    /// </summary>
    public int CompletionReasonValue { get; init; }

    /// <summary>
    /// Free-form completion detail — runway id for landings, position callsign for handoffs.
    /// Non-required so older snapshots default to null.
    /// </summary>
    public string? CompletionDetail { get; init; }

    /// <summary>
    /// The Class B the pilot holds a VFR clearance into, explicit or implied (<see cref="AircraftState.ClearedBravoIdent"/>).
    /// Optional and left out of the JSON while null: a pre-V56 snapshot, whose flag named no Class B, restores none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ClearedBravoIdent { get; init; }

    /// <summary>
    /// The aircraft has been laterally inside its cleared Class B (<see cref="AircraftState.HasEnteredClearedBravo"/>).
    /// Optional and left out of the JSON while false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HasEnteredClearedBravo { get; init; }

    /// <summary>
    /// When the aircraft was first seen outside its entered Class B with no re-entry projected
    /// (<see cref="AircraftState.BravoExitSinceSeconds"/>), in scenario-elapsed seconds. Optional and left out of the JSON
    /// while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BravoExitSinceSeconds { get; init; }

    /// <summary>
    /// The Class B the pilot is told to remain outside (<see cref="AircraftState.RemainOutsideBravo"/>), by area name.
    /// Optional and left out of the JSON while null: earlier snapshots restore none, so no SnapshotSchemaMigrator step or
    /// SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RemainOutsideBravoIdent { get; init; }

    /// <summary>The minutes the pilot was told to expect clearance in under that instruction; null when none were given.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RemainOutsideBravoMinutes { get; init; }

    /// <summary>When the pilot's "any estimate on the bravo?" ask is due, in scenario-elapsed seconds; null for none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? RemainOutsideBravoAskDueSeconds { get; init; }

    /// <summary>The pilot has voiced its one ask under that instruction. Optional and left out of the JSON while false.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RemainOutsideBravoAskVoiced { get; init; }

    /// <summary>
    /// The Class B the pilot's own shelf cap sits under (<see cref="AircraftState.BravoCap"/>), by area name; null when no
    /// cap stands. Optional and left out of the JSON while null, as are the cap's other fields: earlier snapshots restore
    /// none, so no SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BravoCapAreaName { get; init; }

    /// <summary>The id of the shelf volume the cap sits under.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BravoCapVolumeId { get; init; }

    /// <summary>The cap's level beneath the shelf floor, ft MSL.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BravoCapFtMsl { get; init; }

    /// <summary>The ceiling in force before the cap (a controller's bound, or none).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BravoCapPriorCeiling { get; init; }

    /// <summary>The target altitude the cap puts back on release.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? BravoCapPriorTargetAltitude { get; init; }

    /// <summary>
    /// How many controller altitude commands the aircraft has been given (<see cref="AircraftState.ControllerAltitudeCommandCount"/>).
    /// Optional and left out while 0: earlier snapshots restore none, so no SnapshotSchemaMigrator step or SchemaVersion bump
    /// is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ControllerAltitudeCommandCount { get; init; }

    /// <summary>
    /// The controller altitude command the pilot last advised unable for under a Class B shelf
    /// (<see cref="AircraftState.AirspaceUnableAdvisedCommand"/>); left out of the JSON while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AirspaceUnableAdvisedCommand { get; init; }

    /// <summary>
    /// The Class B the pilot said it is unable to hold for while flying a running phase below 400 ft AGL
    /// (<see cref="AircraftState.InPhaseHoldUnableArea"/>); left out of the JSON while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InPhaseHoldUnableArea { get; init; }

    /// <summary>
    /// The scenario second the unable-to-hold entry was last projected (<see cref="AircraftState.InPhaseHoldUnableSeenAtSeconds"/>);
    /// left out while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InPhaseHoldUnableSeenAtSeconds { get; init; }

    /// <summary>The phase the unable-to-hold was said in (<see cref="AircraftState.InPhaseHoldUnablePhase"/>); left out while null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InPhaseHoldUnablePhase { get; init; }

    /// <summary>
    /// The Class B an RPO session's instructor was warned of for a running phase (<see cref="AircraftState.InPhaseWarnedArea"/>);
    /// left out of the JSON while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InPhaseWarnedArea { get; init; }

    /// <summary>
    /// The Class B of an in-phase orbit whose advisory is still owed (<see cref="AircraftState.InPhaseOrbitAdvisoryOwed"/>);
    /// left out of the JSON while null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? InPhaseOrbitAdvisoryOwed { get; init; }

    /// <summary>
    /// Set after <c>LinedUpAndWaitingPhase</c>'s 10-second "ready" reminder has fired once.
    /// Non-required so older snapshots deserialize cleanly with the default
    /// <see langword="false"/>.
    /// </summary>
    public bool HasAnnouncedLinedUpReady { get; init; }

    /// <summary>
    /// Final-approach no-landing-clearance warning is currently active for this aircraft —
    /// drives the flashing <c>NoLndgClnc</c> datablock line on the client. Non-required so
    /// older snapshots deserialize cleanly with the default <see langword="false"/>.
    /// </summary>
    public bool NoLandingClearanceWarningActive { get; init; }

    /// <summary>
    /// Solo-training pilot-originated request awaiting a controller response. Non-required
    /// so older snapshots deserialize with no pending request.
    /// </summary>
    public PilotPendingRequestDto? PendingPilotRequest { get; init; }

    /// <summary>
    /// When the controller last gave a descent clearance, in scenario-elapsed seconds. Optional and left out of the JSON
    /// while null: earlier snapshots restore none given, so no SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DescentClearedAtSeconds { get; init; }

    /// <summary>
    /// When the controller last told the pilot what approach to expect (EAPP), in scenario-elapsed seconds. Optional and
    /// left out of the JSON while null: earlier snapshots restore none given, so no SnapshotSchemaMigrator step or
    /// SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ExpectedApproachAdvisedAtSeconds { get; init; }

    /// <summary>
    /// The aircraft's memory of its last capped request for lower (<c>DescentRequestCap</c> as an int: 0 none, 1
    /// re-openable, 2 spent). Optional and left out while 0: earlier snapshots restore no capped request, so no
    /// SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int DescentRequestCap { get; init; }

    /// <summary>
    /// When the aircraft's capped request for lower was last repeated, in scenario-elapsed seconds. Optional and left out
    /// of the JSON while null: earlier snapshots restore none, so no SnapshotSchemaMigrator step or SchemaVersion bump is
    /// required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? DescentRequestCappedAtSeconds { get; init; }

    /// <summary>
    /// What the aircraft has told an RPO room about needing to start down. Optional and left out of the JSON while it has
    /// said nothing, so no SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RpoDescentPromptDto? RpoDescentPrompt { get; init; }

    /// <summary>
    /// The latest line this aircraft spoke. Non-required so older snapshots deserialize with none, and left out of the
    /// JSON when there is none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AircraftLastPilotTransmissionDto? LastPilotTransmission { get; init; }

    /// <summary>
    /// A "say again" is waiting for the aircraft's last line to be repeated. Left out of the JSON when false, so an
    /// aircraft with no pending repeat serializes exactly as it did before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PendingRepeat { get; init; }

    /// <summary>
    /// A "say again callsign" is waiting for the aircraft to say its callsign. Left out of the JSON when false, so an
    /// aircraft with no pending callsign repeat serializes exactly as it did before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool PendingRepeatCallsignOnly { get; init; }

    public required AircraftTrackDto Track { get; init; }
    public required AircraftStarsStateDto Stars { get; init; }

    // Domain sub-objects
    public required AircraftApproachStateDto Approach { get; init; }
    public required AircraftProcedureDto Procedure { get; init; }
    public required AircraftPatternDto Pattern { get; init; }
    public required AircraftVoiceDto Voice { get; init; }
    public required AircraftHoldAnnotationDto HoldAnnotation { get; init; }
    public required AircraftEramStateDto Eram { get; init; }
    public required AircraftClearanceDto Clearance { get; init; }
    public required AircraftGhostTrackDto Ghost { get; init; }

    // Not required: added at schema V14 (STARS Track Reposition). Older snapshots lacking the field
    // deserialize to null and FromSnapshot default-constructs a Bound datablock (no reposition).
    public AircraftDataBlockDto? DataBlock { get; init; }

    /// <summary>Military training route clearance. Null on snapshots written before schema v17.</summary>
    public AircraftMilitaryRouteDto? MilitaryRoute { get; init; }

    /// <summary>Live-traffic shadow state. Null for simulated aircraft and on snapshots written before the field existed.</summary>
    public AircraftLiveTrafficDto? LiveTraffic { get; init; }

    /// <summary>
    /// Stored situation and liftoff time. Null on snapshots written before the field existed, which restore an
    /// <see cref="Yaat.Sim.Situation.AircraftSituation.Unknown"/> situation and no liftoff time.
    /// </summary>
    public AircraftSituationStateDto? Situation { get; init; }

    /// <summary>
    /// Whether this aircraft was assumed from a live-traffic shadow (<c>UNASSUME</c> hands it back to the feed).
    /// False for an aircraft that was never live traffic, and on snapshots written before the field existed — the
    /// same answer, so no migration step.
    /// </summary>
    public bool AssumedFromLiveTraffic { get; init; }

    // Position history
    public List<PositionDto>? PositionHistory { get; init; }

    // Approach score
    public ApproachScoreDto? ActiveApproachScore { get; init; }

    // Nested state
    public required ControlTargetsDto Targets { get; init; }
    public required CommandQueueDto Queue { get; init; }
    public PhaseListDto? Phases { get; init; }
    public List<DeferredDispatchDto>? DeferredDispatches { get; init; }
}

// --- Nested DTOs ---

/// <summary>A <see cref="Situation.TowerPlan"/>: its enums as their integer values.</summary>
public sealed class TowerPlanDto
{
    public required int AfterRunway { get; init; }
    public required int TransferAt { get; init; }
    public required RunwayInfoDto Runway { get; init; }
    public required int OperationCount { get; init; }
    public required bool Immediate { get; init; }

    /// <summary>
    /// A keep's closed traffic (<see cref="Situation.ClosedTraffic"/>); null, and left out of the JSON, for any other plan. A keep
    /// without it restores as closed traffic given on its own when it is in effect, else as none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ClosedTraffic { get; init; }
}

public sealed class TrackOwnerDto
{
    public required string Callsign { get; init; }
    public string? FacilityId { get; init; }
    public int? Subset { get; init; }
    public string? SectorId { get; init; }
    public required int OwnerType { get; init; }
}

public sealed class TcpDto
{
    public required int Subset { get; init; }
    public required string SectorId { get; init; }
    public required string Id { get; init; }
    public string? ParentTcpId { get; init; }
}

public sealed class PointoutDto
{
    public required TcpDto Recipient { get; init; }
    public required TcpDto Sender { get; init; }
    public required int Status { get; init; }
    public double? InitiatedAt { get; init; }
}

public sealed class EramPointoutStateDto
{
    public required string OriginatingFacility { get; init; }
    public required string OriginatingSector { get; init; }
    public required string ReceivingFacility { get; init; }
    public required string ReceivingSector { get; init; }
    public required bool IsAcknowledged { get; init; }
    public required bool IsRSideCleared { get; init; }
    public required bool IsDSideCleared { get; init; }
}

public sealed class SharedStateDto
{
    public required bool ForceFdb { get; init; }
    public required bool IsHighlighted { get; init; }
    public required int LeaderDirection { get; init; }

    // Session-elapsed seconds (schema 24). Before it, the query-flash expiry was the absolute instant CRC sent;
    // a legacy snapshot's value has no meaningful mapping onto session time and is dropped on read.
    public double? QueriedUntilElapsedSeconds { get; init; }
    public required bool WasPreviouslyOwned { get; init; }
    public required int TpaType { get; init; }
    public required double TpaSize { get; init; }

    // Not required: added after recordings that already serialize SharedState existed, so older
    // snapshots lacking the field must deserialize to false rather than fail.
    public bool IsRecentlyAcceptedIncomingPointout { get; init; }
}

public sealed class PositionDto
{
    public required double Lat { get; init; }
    public required double Lon { get; init; }
}

public sealed class AircraftLastPilotTransmissionDto
{
    public required string Text { get; init; }
    public required string SpeechText { get; init; }
    public required int Kind { get; init; }
    public required string SourceKind { get; init; }
    public required double CanonicalAirtimeSeconds { get; init; }
    public required double AtSeconds { get; init; }
}

public sealed class PilotPendingRequestDto
{
    public required int Kind { get; init; }
    public required int ResponseState { get; init; }
    public required double FirstRequestedAtSeconds { get; init; }
    public required double LastRequestedAtSeconds { get; init; }
    public required double NextFollowUpDueSeconds { get; init; }
    public required string LastPilotLine { get; init; }

    // Added for #297: the spoken (TTS) form of the last pilot line. Optional — pre-#297 snapshots
    // lack it and deserialize as null; FromSnapshot falls back to LastPilotLine. Clean default, so
    // no SnapshotSchemaMigrator step / SchemaVersion bump is required.
    public string? LastPilotLineTts { get; init; }
    public string? RunwayId { get; init; }
    public string? FacilityCallName { get; init; }
    public string? AirspaceClass { get; init; }
    public string? AirspaceIdent { get; init; }
    public LatLon? AirspaceReferencePosition { get; init; }

    /// <summary>The parking an arrival's taxi-in request named. Optional: earlier snapshots lack it (clean default null).</summary>
    public string? ParkingName { get; init; }

    /// <summary>
    /// A taxi-in request, named parking or not. Optional: earlier snapshots lack it (clean default false, and a named
    /// parking restores it), so no SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    public bool TaxiIn { get; init; }

    /// <summary>
    /// The last asking was a re-ask after a "standby". Optional: earlier snapshots lack it (clean default false), so no
    /// SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    public bool ReaskedAfterStandby { get; init; }

    /// <summary>
    /// The re-asks voiced since the request was recorded. Optional and left out while zero: earlier snapshots lack it and
    /// restore no re-asks voiced, so no SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FollowUpsVoiced { get; init; }

    /// <summary>
    /// A request for lower re-opened after an earlier one used up its re-asks. Optional and left out while false: earlier
    /// snapshots lack it (clean default false), so no SnapshotSchemaMigrator step or SchemaVersion bump is required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool ReopenedAfterCap { get; init; }

    /// <summary>
    /// A request for lower asked in the 2,000 ft band rather than the 1,000 ft one. Optional and left out while false:
    /// earlier snapshots lack it and restore the 1,000 ft band, so no SnapshotSchemaMigrator step or SchemaVersion bump is
    /// required.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AskedInStepDownBand { get; init; }

    /// <summary>
    /// How a Class B request asked (<c>BravoClearanceWording</c> as an int: 0 into, 1 through); null for any other request.
    /// Optional and left out of the JSON while null: a pre-V56 open Class B request restores "into".
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? BravoWording { get; init; }

    /// <summary>
    /// The request's line went out garbled and has not yet gone out clean (<c>PilotPendingRequest.Unheard</c>). Optional and
    /// left out of the JSON while false, so a snapshot without it restores the request as heard; no migrator step.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Unheard { get; init; }

    /// <summary>
    /// The second the request's first clean airing ended (<c>PilotPendingRequest.HeardAtSeconds</c>). Optional and left out
    /// while null, so a snapshot without it reads the request as heard from when it was asked; no migrator step.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? HeardAtSeconds { get; init; }

    /// <summary>
    /// A line voicing the request has not yet gone out clean (<c>PilotPendingRequest.AwaitingAir</c>). Optional and left out
    /// while false, so a snapshot without it restores no call waiting; no migrator step.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AwaitingAir { get; init; }
}

public sealed class ApproachScoreDto
{
    // Identity
    public required string Callsign { get; init; }

    // AircraftType was added when ApproachScore round-trip was wired (issue #220); pre-fix
    // snapshots that carried an ActiveApproachScore lack it, so it defaults to "" rather than null.
    public string AircraftType { get; init; } = "";
    public required string ApproachId { get; init; }
    public required string RunwayId { get; init; }
    public required string AirportCode { get; init; }

    // Intercept metrics
    public double InterceptAngleDeg { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InterceptJudgedAngleDeg { get; init; }

    public double InterceptDistanceNm { get; init; }
    public double MinInterceptDistanceNm { get; init; }
    public double GlideSlopeDeviationFt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GlideSlopeDeviationAtFafFt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GlideSlopeDeviationAtInterceptFt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? InterceptAltitudeFt { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MinGlideSlopeInterceptAltitudeFt { get; init; }

    public double SpeedAtInterceptKts { get; init; }
    public bool WasForced { get; init; }
    public bool IsPatternTraffic { get; init; }

    // TBL 5-9-1 legality
    public double MaxAllowedAngleDeg { get; init; }
    public bool IsInterceptAngleLegal { get; init; }
    public bool IsInterceptDistanceLegal { get; init; }

    // Timestamps (scenario elapsed seconds)
    public double EstablishedAtSeconds { get; init; }
    public double? LandedAtSeconds { get; init; }

    // Position at establishment (for separation computation)
    public double EstablishedLat { get; init; }
    public double EstablishedLon { get; init; }
}

public sealed class PendingApproachDto
{
    public required ApproachClearanceDto Clearance { get; init; }
    public required RunwayInfoDto AssignedRunway { get; init; }

    /// <summary>
    /// The fix the approach's altitudes wait for: the STAR fix the approach joins, or the fix a later direct goes to.
    /// Absent before V45, which reads null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ConnectingFix { get; init; }

    /// <summary>
    /// The landing clearance issued while the approach is still held, stamped on the phase sequence when the
    /// approach activates. Serialized as the <c>ClearanceType</c> value like <c>PhaseListDto.LandingClearance</c>,
    /// and absent (null) when none was issued — the additive, no-bump pattern, so every existing snapshot
    /// restores null and its hash is unchanged.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LandingClearance { get; init; }
}
