using System.Text.Json.Serialization;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Simulation.Snapshots;

/// <summary>A <see cref="TugRowAnchor"/>: where a tow began, with the nose it had there, and its first move's kind.</summary>
public sealed class TugRowAnchorDto
{
    public required double Latitude { get; init; }
    public required double Longitude { get; init; }
    public required double NoseTrueDeg { get; init; }
    public required PushbackLegKind FirstKind { get; init; }
}

/// <summary>A <see cref="Phases.Tower.RefusedTakeoff"/>: the second of the refusal and what the refused clearance said.</summary>
public sealed class RefusedTakeoffDto
{
    public required double AtSeconds { get; init; }
    public required DepartureInstructionDto Departure { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AssignedAltitude { get; init; }
}

/// <summary>A <see cref="Phases.Tower.RejectedTakeoffRecord"/>: a takeoff given up during its roll, from the stop on.</summary>
public sealed class RejectedTakeoffRecordDto
{
    public required double StoppedAtSeconds { get; init; }
    public required double PeakGroundSpeedKts { get; init; }
    public required string Runway { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? DepartureBarNodeId { get; init; }

    public required DepartureInstructionDto Departure { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? AssignedAltitude { get; init; }

    /// <summary>Written only when true.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ByController { get; init; }
}

/// <summary>One aircraft a tow under way was planned against (<see cref="AircraftGroundOps.TowJudgedNeighbours"/>).</summary>
public sealed class TowJudgedNeighbourDto
{
    /// <summary>Its callsign.</summary>
    public required string Callsign { get; init; }

    /// <summary>The stand it stood on when the tow was planned, or null when it was on none.</summary>
    public string? StandName { get; init; }
}

/// <summary>A <see cref="RunwayHoldShort"/>: a runway a follower was told to hold short of, and the lead it was given under.</summary>
public sealed class RunwayHoldShortDto
{
    /// <summary>The runway, by its identifier.</summary>
    public required string Runway { get; init; }

    /// <summary>The callsign of the aircraft followed as it was given; null, and not written, while none was.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Lead { get; init; }

    internal static RunwayHoldShortDto Of(RunwayHoldShort held) => new() { Runway = held.Runway.ToString(), Lead = held.Lead };

    internal RunwayHoldShort ToHoldShort() => new(RunwayIdentifier.Parse(Runway), Lead);
}

/// <summary>A <see cref="PresetTaxiStop"/>: the stop a spawn's timed TAXI preset ends at.</summary>
public sealed class PresetTaxiStopDto
{
    public required PresetTaxiStopKind Kind { get; init; }
    public required string Name { get; init; }
    public string? OnTaxiway { get; init; }
}

/// <summary>
/// A <see cref="TaxiTrailEdge"/>: one straight taxi edge an aircraft drove, by its end node ids, with its length and the end node
/// it entered the edge from.
/// </summary>
public sealed class TaxiTrailEdgeDto
{
    public required int NodeA { get; init; }
    public required int NodeB { get; init; }
    public required double LengthFt { get; init; }
    public required int EntryNodeId { get; init; }
}

public sealed class AircraftGroundOpsDto
{
    public string? LayoutAirportId { get; init; }
    public TaxiRouteDto? AssignedTaxiRoute { get; init; }
    public string? ParkingSpot { get; init; }
    public string? CurrentTaxiway { get; init; }
    public required bool IsHeld { get; init; }
    public string? GiveWayTarget { get; init; }

    /// <summary>True when the pilot has said, under the current GIVEWAY, that it holds for traffic that appears stopped.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool GiveWayStoppedTrafficReported { get; init; }

    public required bool AutoDeleteExempt { get; init; }
    public bool PendingAutoDelete { get; init; }

    /// <summary>A controller's explicit <c>NODEL</c>; optional — earlier snapshots restore false.</summary>
    public bool NoDeleteRequested { get; init; }

    /// <summary>A forced tow (<c>PUSHF</c>/<c>PUSHMF</c>) under way ignores parked aircraft; optional — earlier snapshots restore false.</summary>
    public bool ForcedTowIgnoresParked { get; init; }

    /// <summary>
    /// Where the tow under way began and its first move's kind, the row anchor of its outline floor
    /// (<see cref="TugRowAnchor"/>); null when no tow is under way. Optional — earlier snapshots restore null, which
    /// anchors the floor to each move's start alone.
    /// </summary>
    public TugRowAnchorDto? TowRowAnchor { get; init; }

    /// <summary>
    /// The callsigns the tow under way may pass at the smaller margin, in order; null when there are none. Optional — earlier
    /// snapshots restore none. Written only when set, so a snapshot of any other tow is as it was before the member existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TowTightPasses { get; init; }

    /// <summary>
    /// The callsigns a push off a stand waits on the stand for, in order; null when there are none. Optional — earlier
    /// snapshots restore none, and the first pass after the restore lists every aircraft in the way again.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TowWaitsFor { get; init; }

    /// <summary>
    /// The aircraft the tow under way was planned against, each with the stand it stood on, in ordinal callsign order; null for a
    /// tow the planner did not build and for no tow. Optional — earlier snapshots restore none, as for a tow the planner did not
    /// build. An empty list is a planned tow that was judged against no aircraft.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TowJudgedNeighbourDto>? TowJudgedNeighbours { get; init; }

    /// <summary>
    /// The callsigns of the aircraft waiting on their stands the tow under way has warned the RPO it is held for, in order; null
    /// when there are none. Optional — earlier snapshots restore none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TowHeldWarnings { get; init; }

    /// <summary>
    /// The callsigns of the tug-moved aircraft the taxier held for in the last ground conflict pass, in order; null when there
    /// are none. Optional — earlier snapshots restore none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? TaxierHeldFor { get; init; }

    /// <summary>
    /// Whether the aircraft's way on the ground is a follow's (<see cref="AircraftGroundOps.IsOnFollowWay"/>). Optional — earlier
    /// snapshots restore false. Written only when true, so a snapshot of any other aircraft is byte-identical to one taken before the
    /// field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsOnFollowWay { get; init; }

    /// <summary>
    /// The runways the controller told a <c>FOLLOWG</c> follower to hold short of (<see cref="AircraftGroundOps.RunwayHoldShorts"/>);
    /// null when there are none. Optional — earlier snapshots restore none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<RunwayHoldShortDto>? RunwayHoldShorts { get; init; }

    /// <summary>
    /// Seconds the taxier has been held for a tug move while at rest; optional — earlier snapshots restore 0. Written only when
    /// non-zero, so a snapshot with no held taxier is byte-identical to one taken before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double TowHoldElapsedSeconds { get; init; }

    /// <summary>
    /// The stand the tow came from, recorded when its tug move is installed; optional — earlier snapshots restore null. Written only
    /// when set, so a snapshot of an aircraft no tow has moved is byte-identical to one taken before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? TowedFromStand { get; init; }

    public required double ConflictBreakRemainingSeconds { get; init; }
    public double? SpeedLimit { get; init; }

    /// <summary>Callsign this aircraft is auto-yielding to (drives the "→{target} (auto)" badge); null when not auto-yielding.</summary>
    public string? AutoYieldTarget { get; init; }

    /// <summary>True when the auto-yield is a same-edge in-trail follow ("Following") rather than a converging give-way ("Yielding to").</summary>
    public bool AutoYieldIsFollowing { get; init; }

    /// <summary>
    /// The crossing stop curve limited the aircraft in the last detector pass, so the next pass gives it the curve again;
    /// optional — earlier snapshots restore false. Written only when set, so a snapshot with no curve carried is byte-identical
    /// to one taken before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CrossingStopCurveCarry { get; init; }

    /// <summary>
    /// The largest travel (ft) of traffic toward the aircraft that the crossing stop curve counted since its carry began, capped
    /// at that traffic's own stop when it was braking, which decides when the detector releases an aircraft the curve holds at
    /// its ground speed; optional — earlier snapshots restore 0. Written only when non-zero, so a snapshot with no travel bound
    /// is byte-identical to one taken before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public double CrossingStopCurveBoundClosureTravelFt { get; init; }

    /// <summary>
    /// The ground conflict detector braked the aircraft in its last pass (its speed limit below the ground speed the pass
    /// started from), so the next pass counts it as braking where it closes on another aircraft; optional — earlier snapshots
    /// restore false. Written only when set, so a snapshot with no aircraft braked is byte-identical to one taken before the
    /// field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool BrakedByDetectorLastPass { get; init; }

    /// <summary>
    /// The ground conflict detector held the aircraft short of a tug move's swept path in its last pass, so the next pass keeps a
    /// routeless mover it brought to rest on its swept path; optional — earlier snapshots restore false. Written only when set,
    /// so a snapshot with no aircraft so held is byte-identical to one taken before the field existed.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool HeldBySweptPairLastPass { get; init; }

    /// <summary>1-based position in the departure line at this aircraft's destination-runway hold-short node, or 0 when not in a countable line.</summary>
    public int RunwayQueuePosition { get; init; }

    /// <summary>Display designator of the runway this aircraft is queued for (e.g. "28R"), empty when not in a line.</summary>
    public string RunwayQueueRunway { get; init; } = "";

    /// <summary>Taxiway name of the intersection this aircraft is departing from (e.g. "E"), empty for a full-length departure or when not in a line.</summary>
    public string RunwayQueueIntersection { get; init; } = "";
    public double? PushbackTrueHeadingDeg { get; init; }

    /// <summary>
    /// Seconds until the nose of an aircraft that touched down crabbed is on its steering target
    /// (<see cref="AircraftGroundOps.CrabRemovalSecondsLeft"/>), or null. Optional — earlier snapshots restore null, no removal.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CrabRemovalSecondsLeft { get; init; }

    /// <summary>The direction from the nose gear out along the towbar to the tug, degrees true; null when no tug is attached.</summary>
    public double? TowbarTrueHeadingDeg { get; init; }
    public required bool HasAnnouncedReady { get; init; }
    public bool InitialCallupDecisionProcessed { get; init; }

    /// <summary>
    /// The aircraft's initial call-up plan. Settable so <see cref="SnapshotSchemaMigrator"/> can derive it for a snapshot
    /// written before V33 from <see cref="LegacyIsScriptedDeparture"/> and <see cref="InitialCallupDecisionProcessed"/>.
    /// </summary>
    public InitialCallupPlan InitialCallup { get; set; }

    /// <summary>The movement-area taxiway a coordinate ground spawn sits on, or null.</summary>
    public string? SpawnTaxiway { get; init; }

    /// <summary>The stand the aircraft's push started from, or null when it has not been pushed off a stand.</summary>
    public string? PushedBackFrom { get; init; }

    /// <summary>The spot the aircraft's last push ended on, or null when it did not end on a spot.</summary>
    public string? PushEndSpot { get; init; }

    /// <summary>The stop the spawn's timed TAXI preset ends at, for an after-taxi-arrival call; null otherwise.</summary>
    public PresetTaxiStopDto? PresetTaxiStop { get; init; }

    /// <summary>The cardinal a VFR departure names in its request to a delivery student, or null before it asks.</summary>
    public string? VfrDepartureDirection { get; init; }

    /// <summary>
    /// Before V33: the aircraft had a TAXI preset and so never made the stand call. Read only by
    /// <see cref="SnapshotSchemaMigrator"/> to derive <see cref="InitialCallup"/>, which then nulls it so a rewritten
    /// snapshot drops it; never written.
    /// </summary>
    [JsonPropertyName("IsScriptedDeparture")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyIsScriptedDeparture { get; set; }

    /// <summary>True while a landed aircraft still owes ground its taxi-in call.</summary>
    public bool AwaitingTaxiInCall { get; init; }

    /// <summary>True once the tower has sent the pilot to ground (CT to a ground position, or FCA).</summary>
    public bool ReleasedToGround { get; init; }
    public bool IsExpeditingTaxi { get; init; }

    /// <summary>Controller-commanded taxi-speed cap (kts), or null to use the category default.</summary>
    public double? CommandedTaxiSpeedKts { get; init; }
    public bool IsExpeditingExit { get; init; }

    /// <summary>True when a brisk "immediate"/"without delay" lineup has been requested (CTO IMM / LUAW WD).</summary>
    public bool IsExpeditingLineup { get; init; }

    /// <summary>Seconds the current GIVEWAY hold has been active (drives the safety-timeout auto-release).</summary>
    public double HoldElapsedSeconds { get; init; }

    /// <summary>Seconds this aircraft has been stopped on the ground (drives the GIVEWAY target-stationary fallback).</summary>
    public double StationarySeconds { get; init; }

    /// <summary>True when this IFR departure is held for release (held short of the runway until released).</summary>
    public bool HeldForRelease { get; init; }

    /// <summary>True when a held ground departure has been released and is awaiting its auto-issued takeoff clearance.</summary>
    public bool ReleasedForDeparture { get; init; }

    /// <summary>Scenario-elapsed seconds at which the departure was released (drives the auto-CTO jitter).</summary>
    public double ReleasedAtSeconds { get; init; }

    /// <summary>True when a held runway spawn was released through the hold-for-release spawn gate before it spawned.</summary>
    public bool ReleasedAtSpawnGate { get; init; }

    /// <summary>
    /// Scenario-elapsed seconds of the student's first transfer of this aircraft off its frequency while on the ground
    /// (drives the simulated tower's takeoff clearance), or null. Optional — earlier snapshots restore null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LeftStudentFrequencyAtSeconds { get; init; }

    /// <summary>
    /// The takeoff clearance the pilot last refused, at its bar or lined up, or null. Optional: earlier snapshots restore null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RefusedTakeoffDto? RefusedTakeoff { get; init; }

    /// <summary>
    /// Whether the aircraft waits for a word from the controller after a clearance was taken back. Optional: earlier snapshots restore false.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AwaitsWordAfterTakeBack { get; init; }

    /// <summary>The takeoff last given up during its roll, or null. Optional: earlier snapshots restore null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RejectedTakeoffRecordDto? RejectedTakeoff { get; init; }

    /// <summary>The node of the hold line the aircraft last left to line up, or null. Optional: earlier snapshots restore null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RunwayEntryBarNodeId { get; init; }

    /// <summary>The transmission the takeoff clearance in force was given in, or null. Optional: earlier snapshots restore null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TakeoffClearedInTransmission { get; init; }

    /// <summary>The transmission the line-up clearance in force was given in, or null. Optional: earlier snapshots restore null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LineUpClearedInTransmission { get; init; }

    /// <summary>Scenario-elapsed seconds of the takeoff clearance in force, or null. Optional: earlier snapshots restore null.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? TakeoffClearedAtSeconds { get; init; }

    /// <summary>
    /// Scenario-elapsed seconds the departure's clearance request was answered, or null. Optional — earlier snapshots restore null.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? ClearanceObtainedAtSeconds { get; init; }

    /// <summary>Absolute-UTC start of the Call-For-Release window, or null. Alert-only (GitHub issue #230).</summary>
    public DateTime? ReleaseWindowStartUtc { get; init; }

    /// <summary>Absolute-UTC end of the Call-For-Release window, or null.</summary>
    public DateTime? ReleaseWindowEndUtc { get; init; }

    /// <summary>
    /// The straight taxi edges the aircraft has driven, oldest first (<see cref="TaxiEdgeTrail"/>). Written only when the
    /// trail is not empty, so a snapshot with no trail is byte-identical to one written before the field existed; absent
    /// on read restores an empty trail.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TaxiTrailEdgeDto>? TaxiEdgeTrail { get; init; }
}
