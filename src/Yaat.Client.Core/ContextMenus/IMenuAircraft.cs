using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Situation;

namespace Yaat.Client.ContextMenus;

/// <summary>
/// The read-only view of an aircraft that the context-menu predicates need, so the catalog and its applicability
/// rules can live outside the desktop client assembly. The client's <c>AircraftModel</c> implements it; nothing
/// here writes to the aircraft or raises change notifications.
/// </summary>
public interface IMenuAircraft
{
    /// <summary>The aircraft's callsign, which a relative item sends as when this is the previous selection.</summary>
    string Callsign { get; }

    /// <summary>True while the aircraft has a taxi route assigned that it has not finished.</summary>
    bool HasActiveTaxiRoute { get; }

    /// <summary>True while the aircraft has no active taxi route but one a TAXI on the landing rollout stored behind the runway exit.</summary>
    bool HasStoredTaxiRoute { get; }

    /// <summary>
    /// True while the route the aircraft drives (the follow route for a <c>FOLLOWG</c> follower) has a taxiway or spot bar as
    /// its next uncleared hold short ahead, a <c>FOLLOWG</c> follower's controller <c>HS</c> on its follow route included.
    /// </summary>
    bool HasTaxiwayHoldShortAhead { get; }

    /// <summary>
    /// True while that next uncleared hold short ahead is one a bare <c>RES</c> pre-clears: never a <c>FOLLOWG</c> follower's
    /// controller <c>HS</c>, which stays until it holds there.
    /// </summary>
    bool BareResPreClearsAhead { get; }

    /// <summary>
    /// True where the sim refuses a <c>RES</c>: a <c>HOLD</c> broke off a <c>FOLLOWG</c> follow and nothing comes after the hold it
    /// ends in, held short ahead of it included.
    /// </summary>
    bool ResumeTaxiRefused { get; }

    /// <summary>True when the aircraft has a call-for-release window, which a release-window check reports on.</summary>
    bool HasCfrWindow { get; }

    /// <summary>
    /// True when a hold-for-release keeps the departure from departing. Drives the menu header's Release (HFR) item on
    /// every view and the held datablock badge.
    /// </summary>
    bool IsHeldForRelease { get; }

    /// <summary>True for a track mirrored from an external live feed rather than flown by the simulation.</summary>
    bool IsLiveTraffic { get; }

    /// <summary>True when a simulated aircraft was seeded from a live-feed track and can be handed back with <c>UNASSUME</c>.</summary>
    bool AssumedFromLiveTraffic { get; }

    /// <summary>True while a live-feed track has missed its sweeps and its position is dead-reckoned (coasting).</summary>
    bool LiveTrafficStale { get; }

    /// <summary>The feed a live-feed track's latest sample came from (<c>Stars</c>, <c>Eram</c>, <c>Asdex</c>); null when none.</summary>
    string? LiveTrafficSource { get; }

    /// <summary>Seconds since the feed last delivered a sample for a live-feed track, in 5 s steps; null for a simulated aircraft.</summary>
    int? LiveTrafficAgeSeconds { get; }

    /// <summary>True while the aircraft is on the surface rather than airborne.</summary>
    bool IsOnGround { get; }

    /// <summary>The taxiway the aircraft is on, empty when none.</summary>
    string CurrentTaxiway { get; }

    /// <summary>The parking spot the aircraft is at, empty when none.</summary>
    string ParkingSpot { get; }

    /// <summary>
    /// How the aircraft leaves the stand it is parked on, as the server computes it from the stand; null when it is not at
    /// a stand.
    /// </summary>
    StandDeparture? StandDeparture { get; }

    /// <summary>The airport of the ground layout the aircraft is on, null when none.</summary>
    string? GroundAirportId { get; }

    /// <summary>The aircraft's position, which a point menu's Fly heading measures the bearing to the point from.</summary>
    LatLon Position { get; }

    /// <summary>
    /// The callsign of the traffic the aircraft most recently reported in sight (RTIS), or null when it has reported
    /// none. Gates the airborne "follow" relative item to traffic the aircraft can actually see.
    /// </summary>
    string? LastReportedTrafficCallsign { get; }

    /// <summary>
    /// The callsign of the aircraft this one follows (<c>FOLLOW</c>), or null when it follows none; the Follow traffic… flyout
    /// marks that aircraft's row <c>following</c>.
    /// </summary>
    string? FollowingCallsign { get; }

    /// <summary>True while a hold directive is keeping the aircraft stopped.</summary>
    bool IsHeld { get; }

    /// <summary>The hold in force, <c>HoldPosition</c> or <c>GiveWay</c>, or null when the aircraft is free to move.</summary>
    string? HoldKind { get; }

    /// <summary>The callsign the aircraft yields to under a give-way hold, null for another hold or none.</summary>
    string? HoldYieldTarget { get; }

    /// <summary>The callsign the ground conflict detector has the aircraft yielding to, null when it yields to none.</summary>
    string? AutoYieldTarget { get; }

    /// <summary>True when <see cref="AutoYieldTarget"/> is a same-edge in-trail follow rather than a converging give-way.</summary>
    bool AutoYieldIsFollowing { get; }

    /// <summary>Whether the aircraft's push off its stand has not moved it yet and waits for an aircraft in its path.</summary>
    bool PushWaitsOnStand { get; }

    /// <summary>
    /// True for an aircraft the scenario holds back until its spawn delay expires, which every view's menu shows a
    /// spawn-delay menu for.
    /// </summary>
    bool IsDelayed { get; }

    /// <summary>True when a VFR pattern entry is queued but has not become the current phase yet.</summary>
    bool HasQueuedPatternEntry { get; }

    /// <summary>The filed flight rules, <c>IFR</c> or <c>VFR</c>.</summary>
    string FlightRules { get; }

    /// <summary>The name of the phase the aircraft is executing now, empty when it has none.</summary>
    string CurrentPhase { get; }

    /// <summary>The departure or arrival runway the aircraft is assigned, empty when none.</summary>
    string AssignedRunway { get; }

    /// <summary>The remaining phase pipeline, phase names joined with <c> &gt; </c>, empty when none.</summary>
    string PhaseSequence { get; }

    /// <summary>The landing clearance in force, empty when none.</summary>
    string LandingClearance { get; }

    /// <summary>A landing clearance pre-issued against a queued pattern entry, empty when none.</summary>
    string PendingLandingClearance { get; }

    /// <summary>The current true heading in degrees, which relative traffic bearings are measured against.</summary>
    double HeadingDegrees { get; }

    /// <summary>
    /// The current heading in magnetic degrees, as the datablock shows it, which the heading flyout follows and the Warp
    /// flyout keeps for a blank Heading box.
    /// </summary>
    double MagneticHeadingDegrees { get; }

    /// <summary>The current altitude in feet, which the Warp flyout keeps for a blank Altitude box.</summary>
    double AltitudeFeet { get; }

    /// <summary>The current indicated airspeed in knots, which the Warp flyout keeps for a blank Speed box.</summary>
    double IndicatedAirspeedKnots { get; }

    /// <summary>The current ground speed in knots, which tells a rejected takeoff still braking from one slowed to taxi speed.</summary>
    double GroundSpeedKnots { get; }

    /// <summary>The fix the aircraft is navigating to, empty when it is not navigating to one.</summary>
    string NavigatingTo { get; }

    /// <summary>The fix names along the aircraft's route, in order, which the header's route summary row starts from.</summary>
    IReadOnlyList<string> NavigationRoute { get; }

    /// <summary>The assigned magnetic heading, or null when none is assigned.</summary>
    MagneticHeading? AssignedHeading { get; }

    /// <summary>The assigned altitude in feet, or null when none is assigned.</summary>
    double? AssignedAltitude { get; }

    /// <summary>The assigned speed in knots, or null when none is assigned.</summary>
    double? AssignedSpeed { get; }

    /// <summary>The aircraft type filed in the flight plan, empty when none was filed.</summary>
    string FiledAircraftType { get; }

    /// <summary>The type a menu header names: the filed type, else the simulated aircraft's own type.</summary>
    string DisplayAircraftType { get; }

    /// <summary>
    /// The bare ICAO designator of the aircraft physically flying (<c>H/B763/L</c> → <c>B763</c>), whatever the flight plan
    /// files: the type the sim flies and lands, which a menu judges performance by (a runway too short to land on).
    /// </summary>
    string BaseAircraftType { get; }

    /// <summary>The type of the aircraft physically flying as the sim names it, prefix and suffix included (<c>H/B763/L</c>).</summary>
    string AircraftType { get; }

    /// <summary>The ground track in degrees true, the traffic-advisory matcher's direction of flight.</summary>
    double TrueTrack { get; }

    /// <summary>Whether the aircraft is banked past the traffic-advisory matcher's maneuvering limit, as the sim judges it.</summary>
    bool IsManeuvering { get; }

    /// <summary>Where the aircraft sits in a traffic pattern, as the sim classifies it; null outside a pattern.</summary>
    PatternPosition? PatternPosition { get; }

    /// <summary>
    /// The performance category of the aircraft physically flying, by <see cref="AircraftCategorization.Categorize"/> on its
    /// own type (never the filed one), the test the sim refuses <c>ATXI</c> and <c>LAND</c> by; a type the lookup does not know
    /// is <see cref="AircraftCategory.Jet"/>.
    /// </summary>
    AircraftCategory Category { get; }

    /// <summary>
    /// The filed VFR cruise altitude in feet when the flight plan files the plain <c>VFR/NNN</c> form (<c>VFR/045</c> →
    /// 4,500); null for any other filed altitude (IFR, VFR on top, a block, a bare <c>VFR</c>). The Cleared for takeoff
    /// flyout's altitude box starts from it.
    /// </summary>
    int? FiledVfrCruiseFeet { get; }

    /// <summary>
    /// The flight plan's filed altitude in feet, as the sim reads it (<c>PlannedAltitude.CruiseFeet</c>: the altitude, or a
    /// block's ceiling); null when the plan files none. The Cleared for takeoff flyout judges an obstacle departure's or VCOA's
    /// climb against it as the sim does.
    /// </summary>
    int? FiledCruiseFeet { get; }

    /// <summary>The transponder mode the aircraft squawks in: <c>C</c>, <c>Standby</c> or <c>Off</c>.</summary>
    string TransponderMode { get; }

    /// <summary>The beacon code the transponder reports.</summary>
    uint BeaconCode { get; }

    /// <summary>The beacon code assigned to the aircraft, 0 when none is assigned.</summary>
    uint AssignedBeaconCode { get; }

    /// <summary>
    /// True once the pilot has been told to squawk VFR (<c>SQVFR</c>), until another code is assigned: the stale assigned
    /// code is then no mismatch.
    /// </summary>
    bool CommandedSquawkVfr { get; }

    /// <summary>The instructor note on the aircraft, empty when none; the note popup opens prefilled with it.</summary>
    string Note { get; }

    /// <summary>
    /// The primary scratchpad the controller set, null or empty when none; never the destination the scope shows in its place,
    /// which the Scratchpad box must not seed.
    /// </summary>
    string? Scratchpad1 { get; }

    /// <summary>The secondary scratchpad, null or empty when none.</summary>
    string? Scratchpad2 { get; }

    /// <summary>The flight plan's destination airport, empty when none.</summary>
    string Destination { get; }

    /// <summary>The flight plan's departure airport, empty when none.</summary>
    string Departure { get; }

    /// <summary>The flight plan's route text, empty when none.</summary>
    string Route { get; }

    /// <summary>The SID the aircraft is flying, empty when none is active.</summary>
    string ActiveSidId { get; }

    /// <summary>The STAR the aircraft is flying, empty when none is active.</summary>
    string ActiveStarId { get; }

    /// <summary>The approach the aircraft is cleared for or flying, or null when none.</summary>
    string? ActiveApproachId { get; }

    /// <summary>The approach the aircraft has been told to expect, or null when none.</summary>
    string? ExpectedApproach { get; }

    /// <summary>
    /// The server-classified situation (the stored AircraftSituationState.Current), which picks the aircraft's quick-command
    /// list; <see cref="AircraftSituation.Unknown"/> when none could be determined.
    /// </summary>
    AircraftSituation Situation { get; }

    /// <summary>The callsign or ID of the position that owns the aircraft's track; null or empty when it names none.</summary>
    string? Owner { get; }

    /// <summary>The sector code of the position that owns the aircraft's track; null or empty when none resolves.</summary>
    string? OwnerSectorCode { get; }

    /// <summary>The callsign or ID of the position a track handoff is in progress to; null or empty for an unstaffed sector.</summary>
    string? HandoffPeer { get; }

    /// <summary>The handoff peer's sector code, which carries the handoff when the peer names no callsign; null or empty otherwise.</summary>
    string? HandoffPeerSectorCode { get; }

    /// <summary>
    /// The pointout's status (<c>Pending</c>, <c>Accepted</c>, <c>Rejected</c>); null when the aircraft has none. Only
    /// <c>Pending</c> leaves the pointout unanswered.
    /// </summary>
    string? PointoutStatus { get; }

    /// <summary>The facility id of the position that owns the aircraft's track; null when it names none.</summary>
    string? OwnerFacilityId { get; }

    /// <summary>The facility id of the position a track handoff is in progress to; null when it names none.</summary>
    string? HandoffPeerFacilityId { get; }

    /// <summary>The callsign of the position that redirected the handoff in progress; null when it was not redirected.</summary>
    string? HandoffRedirectedByCallsign { get; }

    /// <summary>The sector code of the position that redirected the handoff in progress; null when none resolves.</summary>
    string? HandoffRedirectedBySectorCode { get; }

    /// <summary>The facility id of the position that redirected the handoff in progress; null when it names none.</summary>
    string? HandoffRedirectedByFacilityId { get; }

    /// <summary>The TCP code (e.g. <c>4R</c>) the pending pointout is to; null unless a pointout is pending.</summary>
    string? PointoutRecipientCode { get; }

    /// <summary>The TCP code (e.g. <c>2S</c>) the pending pointout is from; null unless a pointout is pending.</summary>
    string? PointoutSenderCode { get; }

    /// <summary>The server-computed situation flags (the stored AircraftSituationState.Flags), sent beside Situation.</summary>
    SituationFlags SituationFlags { get; }

    /// <summary>
    /// The server-computed runway to cross next (the stored AircraftSituationState.NextCrossingRunway), as the end to name
    /// in <c>CROSS</c>; null when the next bar on the taxi route is no runway crossing.
    /// </summary>
    string? NextCrossingRunway { get; }

    /// <summary>
    /// The server-computed runway a bare <c>CTO</c> or <c>LUAW</c> would clear the aircraft for (the stored
    /// AircraftSituationState.DepartureClearanceRunway), by the end to name; null when the situation flags offer neither.
    /// </summary>
    string? DepartureClearanceRunway { get; }

    /// <summary>
    /// The server-computed named exits ahead (the stored AircraftSituationState.ExitsAhead), in order along the runway, which the
    /// Exit left / Exit right flyouts list; empty when none is makeable, null when there is no list (outside the last miles of
    /// final and the rollout).
    /// </summary>
    IReadOnlyList<ExitAheadDto>? ExitsAhead { get; }

    /// <summary>
    /// The deferred reports armed by <c>REPORT</c>, as the sim projects its armed state (the armed pattern legs, the N-mile final
    /// and the fix); null when nothing is armed. Changes with no command too: the mile-final and fix reports clear themselves when
    /// they fire, and a full-stop landing clears them all.
    /// </summary>
    ArmedReportsDto? ArmedReports { get; }

    /// <summary>
    /// Where the aircraft's taxi route meets other aircraft's, as the server's ground conflict detector predicts it: one row
    /// per other aircraft, at the junction both routes reach; null when it meets none.
    /// </summary>
    IReadOnlyList<GroundMeetPointDto>? MeetPoints { get; }

    /// <summary>The fixes along the aircraft's route that a fix picker offers first, computed on each call.</summary>
    IReadOnlyList<string> RouteFixNames();
}
