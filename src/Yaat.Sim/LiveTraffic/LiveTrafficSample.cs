namespace Yaat.Sim.LiveTraffic;

/// <summary>Which surveillance source produced a live-traffic sample. Drives the coast timeout and the ground/airborne split.</summary>
public enum LiveTrafficSource
{
    /// <summary>Terminal radar (STARS / TAIS), ~4.5 s sweep.</summary>
    Stars,

    /// <summary>En-route radar (ERAM / FDPS), ~12 s sweep.</summary>
    Eram,

    /// <summary>Surface surveillance (ASDE-X), ~1 s update; the aircraft is on the ground.</summary>
    Asdex,
}

/// <summary>Why a shadow aircraft left the room.</summary>
public enum LiveTrafficRemovalReason
{
    /// <summary>No sample for longer than the source's removal timeout.</summary>
    Stale,

    /// <summary>The feed dropped the track (STDDS delete, track termination).</summary>
    Dropped,

    /// <summary>The track left the room's geographic or altitude scope.</summary>
    OutOfScope,

    /// <summary>An instructor deleted it.</summary>
    Deleted,

    /// <summary>Live traffic was turned off for the room.</summary>
    Disabled,

    /// <summary>
    /// The room rejoined real time after a gap (pause, rewind, stall) longer than a radar outage: every shadow is dropped
    /// and re-acquired from the feed rather than teleported, so no history straddles the gap.
    /// </summary>
    Reanchored,

    /// <summary>The room's live-traffic filter excludes the aircraft (set or tightened after it spawned).</summary>
    Filtered,
}

/// <summary>
/// One observation of a real aircraft as the simulation sees it. Feed-agnostic: the sim never
/// knows where a sample came from beyond <see cref="Source"/>. Time is the room's sim clock,
/// never wall-clock, so recordings replay by sim time. Serialized inside
/// <see cref="Simulation.RecordedLiveTrafficSample"/>.
/// </summary>
/// <param name="ObservedAtSimSeconds">Sim-clock second the sample was placed at.</param>
/// <param name="Lat">Latitude, degrees.</param>
/// <param name="Lon">Longitude, degrees.</param>
/// <param name="AltitudeFt">Altitude, feet MSL (Mode C, 100-ft quantised for radar sources).</param>
/// <param name="GroundSpeedKts">Ground speed, knots.</param>
/// <param name="TrueTrackDeg">True track, degrees.</param>
/// <param name="VerticalSpeedFpm">Vertical speed when the feed reports one; null → derived from consecutive samples.</param>
/// <param name="Source">Producing surveillance source.</param>
/// <param name="BeaconCode">Reported transponder code, when known.</param>
public sealed record LiveTrafficSample(
    double ObservedAtSimSeconds,
    double Lat,
    double Lon,
    double AltitudeFt,
    double GroundSpeedKts,
    double TrueTrackDeg,
    double? VerticalSpeedFpm,
    LiveTrafficSource Source,
    uint? BeaconCode
)
{
    public LatLon Position => new(Lat, Lon);

    /// <summary>
    /// Feed facility instance that produced the observation (TRACON, ARTCC or airport id) — diagnostic provenance
    /// only, so a recorded sample maps back to the raw feed messages; the sim never reads it. Null in recordings
    /// written before the field existed.
    /// </summary>
    public string? Instance { get; init; }

    /// <summary>
    /// The source's own observation time (UTC) for the report — the real-world instant behind
    /// <see cref="ObservedAtSimSeconds"/>, so a recording can be lined up with the raw feed window. Diagnostic only.
    /// </summary>
    public DateTimeOffset? ObservedAtUtc { get; init; }

    /// <summary>Surface-surveillance samples are on the ground; radar samples are airborne.</summary>
    public bool IsOnGround => Source == LiveTrafficSource.Asdex;

    /// <summary>
    /// The source itself flagged the track as coasting (STARS <c>coasting</c> status, ERAM <c>coastIndicator</c>): the
    /// position is the tracker's own extrapolation after target loss, not a radar return, so the shadow is CST from this
    /// sample on rather than after two missed sweeps.
    /// </summary>
    public bool SourceCoasting { get; init; }

    /// <summary>Controller-assigned altitude carried by the feed's flight-plan block (feet MSL), when present.</summary>
    public double? AssignedAltitudeFt { get; init; }

    /// <summary>Interim altitude from the feed (feet MSL), when present; takes precedence over the assigned altitude.</summary>
    public double? InterimAltitudeFt { get; init; }

    /// <summary>Cleared heading from the feed (degrees magnetic), when present.</summary>
    public double? ClearedHeadingDeg { get; init; }

    /// <summary>Cleared speed from the feed (knots IAS), when present.</summary>
    public double? ClearedSpeedKts { get; init; }

    /// <summary>Free-text clearance from the feed, when present (scanned for a hold at assume).</summary>
    public string? ClearanceText { get; init; }

    /// <summary>The feed's own airborne-hold flag (true = in a hold), when it said either way; null when silent.</summary>
    public bool? AirborneHold { get; init; }

    /// <summary>The fix the feed has the aircraft holding at, while it does.</summary>
    public string? HoldFix { get; init; }

    /// <summary>
    /// The flight rules the feed gives the track: <c>"VFR"</c>, <c>"IFR"</c> or <see cref="AircraftFlightPlan.UnknownRules"/>.
    /// Applied to the shadow's plan unless a controller has amended its rules; null = no change (recordings written
    /// before the field existed).
    /// </summary>
    public string? FlightRules { get; init; }

    /// <summary>
    /// Real-world controlling facility (a TRACON or centre id; null with a set sector = the overlying centre).
    /// Resolved into the shadow's <see cref="TrackOwner"/> at apply; recorded so replays reproduce the datablocks.
    /// </summary>
    public string? OwnerFacility { get; init; }

    /// <summary>Real-world controlling position: a STARS cps (<c>2F</c>) or an ERAM sector.</summary>
    public string? OwnerSector { get; init; }

    /// <summary>Receiving facility of an in-progress real-world handoff; drives the pending-handoff display.</summary>
    public string? PendingOwnerFacility { get; init; }

    public string? PendingOwnerSector { get; init; }

    /// <summary>
    /// Real-world STARS primary scratchpad from the feed. Null = the feed has never said; empty = the feed
    /// cleared it. Applied to the shadow's STARS state while the feed owns the track.
    /// </summary>
    public string? Scratchpad1 { get; init; }

    /// <summary>Real-world STARS secondary scratchpad from the feed; same null/empty semantics as <see cref="Scratchpad1"/>.</summary>
    public string? Scratchpad2 { get; init; }

    /// <summary>
    /// Real-world leader-line direction (TAIS <c>lld</c>) as a compass point (<c>N</c>…<c>NW</c>).
    /// Null = the feed has never said; empty = back to the facility default.
    /// </summary>
    public string? LeaderLineDirection { get; init; }

    /// <summary>Assigned (flight-plan) beacon code from the feed, distinct from the reported <see cref="BeaconCode"/>.</summary>
    public uint? AssignedBeaconCode { get; init; }

    /// <summary>
    /// Real-world ERAM point-outs active on the flight (SFDPS <c>enRoute/pointout</c>). Null = the feed has
    /// never carried en-route state; empty = the en-route state says none are active (accept/decline/clear
    /// all just drop the element).
    /// </summary>
    public IReadOnlyList<LiveTrafficPointout>? Pointouts { get; init; }
}

/// <summary>One real-world ERAM point-out: originating unit/sector → receiving unit/sector.</summary>
public sealed record LiveTrafficPointout(string FromFacility, string FromSector, string ToFacility, string ToSector);
