using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Where a crossing is: the airport's ground layout and the crossing route's near and far bars on the runway, when known.
/// The release measures past whichever of the two projects further downrange along the aircraft's operating heading.
/// </summary>
/// <param name="Layout">The airport's ground layout, or null when not known.</param>
/// <param name="Near">The crossing route's near bar, or null when not known.</param>
/// <param name="Far">The crossing route's far bar, or null when the route gives none.</param>
public readonly record struct CrossingSite(AirportGroundLayout? Layout, LatLon? Near, LatLon? Far);

/// <summary>
/// Whether a combined tower may let an aircraft cross a runway right now (7110.65 §3-1-3, §3-7-2.a.7): nobody is
/// departing, landing or otherwise on the runway surface, no arrival is on short final, and no arrival is inside the
/// final gate (three miles or ninety seconds from the threshold, and low enough to be landing — an overflight at
/// altitude is not an arrival), and nobody is going around or flying a low approach over the pavement (§3-7-2.a.7.1 —
/// only a §3-10-10 altitude-restricted low approach authorizes a crossing under an aircraft, and the AI never asks for
/// one). Another aircraft merely crossing elsewhere on the pavement does not close it. A crosser under its own hold
/// directive is never sent across. A departure (a takeoff roll, touch-and-go or stop-and-go after liftoff, initial
/// climb, departure procedure, go-around or low approach) releases the runway once it has passed the crossing point by
/// at least its own length along its operating runway's heading (§3-7-2.a.7.1, regardless of altitude), and an airborne
/// departure also releases it once, downrange of its operating runway's threshold, it is more than
/// <see cref="RunwayOccupancy.OnFinalTrackToleranceDeg"/> off that heading and diverging from the runway axis. A low
/// approach retargeted to a different runway never releases, and a landing aircraft releases the crossing once it has
/// completed its landing roll and passed the point by the lander margin (§3-7-2.a.7(2)). A lander turning off holds the
/// crossing until it is clear of the runway unless its exit lies wholly before the point or it is already past the point; one
/// still rolling down the centreline toward its exit is a rolling lander. An aircraft taxiing along the runway (a back-taxi,
/// §3-1-3.a.4) holds it unless it is past the point by the lander margin, moving away, on a route that leaves the runway ahead
/// without reversing on it.
/// </summary>
public static class RunwayCrossingGate
{
    public const double FinalGateNm = 3.0;
    public const double FinalGateSeconds = 90;

    /// <summary>How far out the time gate looks for a fast arrival (a jet at 180 kt covers three miles in a minute).</summary>
    public const double TimeGateMaxNm = 10;

    /// <summary>Above this height over the field an aircraft over the final approach course is an overflight, not an arrival.</summary>
    public const double FinalGateMaxAglFt = 2500;

    /// <summary>
    /// An aircraft over the pavement below this height is using the runway (a missed approach, a low approach), whatever its
    /// vertical speed.
    /// </summary>
    public const double OverRunwayMaxAglFt = 1500;

    public static bool IsClear(AircraftState crosser, RunwayInfo pavement, IReadOnlyList<AircraftState> traffic, CrossingSite site, out string reason)
    {
        if (crosser.Ground.Hold is not null)
        {
            reason = $"{crosser.Callsign} is under a hold";
            return false;
        }

        double crosserHalfSpanFt = AircraftFootprint.ResolveWingspanFt(crosser.AircraftType) / 2.0;
        foreach (AircraftState other in traffic)
        {
            if (string.Equals(other.Callsign, crosser.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (BlockingReason(other, pavement, site, crosserHalfSpanFt) is { } blocked)
            {
                reason = blocked;
                return false;
            }
        }

        reason = "";
        return true;
    }

    /// <summary>
    /// Why <paramref name="other"/> closes the crossing, or null when it does not: released traffic closes nothing; a lander
    /// turning off closes or releases it by <see cref="ExitTurnVerdict"/> alone; an aircraft on the pavement whose phase says nothing about the
    /// runway closes it when it is using the runway along its axis (<see cref="AlongRunwayReason"/>); otherwise a runway use
    /// other than fouling closes it, and airborne traffic closes it over the runway or inside the final gate.
    /// </summary>
    private static string? BlockingReason(AircraftState other, RunwayInfo pavement, CrossingSite site, double crosserHalfSpanFt)
    {
        if (ReleasedBy(other, pavement, site, crosserHalfSpanFt))
        {
            return null;
        }

        ExitTurn turn = ExitTurnVerdict(other, pavement, site, crosserHalfSpanFt, out string exiting);
        if (turn != ExitTurn.NotTurningOff)
        {
            return (turn == ExitTurn.Holds) ? exiting : null;
        }

        RunwayInfo end = RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, pavement);
        RunwayUse? use = RunwayOccupancy.Classify(other, end, site.Layout);
        if (use is { Kind: RunwayUseKind.Crossing })
        {
            return AlongRunwayReason(other, pavement, site, crosserHalfSpanFt);
        }

        // Physical: an aircraft past the hold line off the pavement does not close the crossing.
        if (use is { Kind: not RunwayUseKind.Fouling })
        {
            return $"{other.Callsign} {use.Kind} runway {end.Designator}";
        }

        return other.IsOnGround ? null : AirborneBlockingReason(other, pavement, end, site.Layout);
    }

    /// <summary>
    /// Whether <paramref name="other"/> has released the runway under §3-7-2.a.7: a departure that has passed the crossing
    /// point by at least its own length along its operating runway's heading (the takeoff roll included), or is airborne,
    /// downrange of its operating runway's threshold, more than <see cref="RunwayOccupancy.OnFinalTrackToleranceDeg"/> off
    /// that heading and moving away from the runway axis; or a landing aircraft that has completed its landing roll and
    /// passed the point by the lander margin (§3-7-2.a.7(2)). A low approach retargeted to a different runway never releases.
    /// </summary>
    private static bool ReleasedBy(AircraftState other, RunwayInfo pavement, CrossingSite site, double crosserHalfSpanFt)
    {
        if (other.Phases is not { } phases)
        {
            return false;
        }

        if (ReleasingEnd(phases, pavement) is { } operatingEnd)
        {
            return TurnedAway(other, operatingEnd, site.Layout) || PastThePoint(other, operatingEnd, site);
        }

        return LanderReleased(other, phases, pavement, site, crosserHalfSpanFt);
    }

    /// <summary>
    /// Whether a landing aircraft on <paramref name="pavement"/> has released the crossing under §3-7-2.a.7(2) item 4: it
    /// has completed its landing roll, both crossing bars are known, it is past the farther-downrange bar by the lander
    /// margin, and it is stopped or still tracking along its landing end's heading.
    /// </summary>
    private static bool LanderReleased(AircraftState other, PhaseList phases, RunwayInfo pavement, CrossingSite site, double crosserHalfSpanFt)
    {
        RunwayInfo? end = phases.AssignedRunway;
        if (!other.IsOnGround || (end == null) || !NamesPavement(end, pavement) || !LanderRollComplete(other, phases))
        {
            return false;
        }

        if ((site.Near == null) || (site.Far == null) || !LanderPastThePoint(other, end, site, crosserHalfSpanFt))
        {
            return false;
        }

        return NotComingBack(other, end);
    }

    /// <summary>
    /// Whether <paramref name="phases"/> has completed a landing roll that holds: the roll is complete, and a forced landing or
    /// rollout (<see cref="PhaseList.ForcedRollout"/> or <see cref="PhaseList.ForceLanding"/>, the latter while the report comes
    /// from the landing phase) has neither reported no exit ahead nor stopped: a stopped forced lander may commit to an exit
    /// behind and backtrack on its own before any report. A non-forced lander that reports no exit ahead waits for instructions.
    /// </summary>
    private static bool LanderRollComplete(AircraftState other, PhaseList phases) =>
        !ForcedLanderMayBacktrack(other, phases) && CompletedLandingRoll(other, phases.CurrentPhase);

    /// <summary>
    /// A forced landing or rollout that has reported no exit ahead, has stopped, or has committed to an exit behind it and is
    /// backtracking to it (<see cref="RunwayExitPhase.BacktrackCommitted"/>).
    /// </summary>
    private static bool ForcedLanderMayBacktrack(AircraftState other, PhaseList phases) =>
        (phases.ForcedRollout || phases.ForceLanding)
        && (
            phases.ReportedNoExitAhead
            || (other.GroundSpeed <= RunwayOccupancy.StoppedGroundSpeedKts)
            || (phases.CurrentPhase is RunwayExitPhase { BacktrackCommitted: true })
        );

    /// <summary>
    /// Whether <paramref name="other"/> has completed its landing roll (§3-7-2.a.7(2) item 4, P/CG LANDING ROLL): stopped in
    /// <see cref="RunwayHoldingPhase"/> or <see cref="HoldingAfterExitPhase"/> inside the holding distance (both stopped
    /// phases, speed-free); or at or below the category's rollout coast speed
    /// (<see cref="CategoryPerformance.RolloutCoastSpeed"/>) in <see cref="LandingPhase"/> or <see cref="RunwayExitPhase"/>,
    /// the sim's own can-stop-or-exit speed.
    /// </summary>
    private static bool CompletedLandingRoll(AircraftState other, Phase? phase) =>
        (phase is RunwayHoldingPhase or HoldingAfterExitPhase { StoppedInsideHoldingDistance: true })
        || (
            (phase is RunwayExitPhase or LandingPhase)
            && (other.IndicatedAirspeed <= CategoryPerformance.RolloutCoastSpeed(AircraftCategorization.Categorize(other.AircraftType)))
        );

    /// <summary>
    /// Past the point for a landing aircraft: centroid downrange of the farther-downrange crossing bar along
    /// <paramref name="end"/>'s heading by at least max(lander length, lander half-length + crosser half-wingspan), so a
    /// stopped lander's tail clears the bar by the crosser's half wingspan (§3-7-2.a.7(2) item 4).
    /// </summary>
    private static bool LanderPastThePoint(AircraftState other, RunwayInfo end, CrossingSite site, double crosserHalfSpanFt)
    {
        if (FartherDownrange(site, end) is not { } point)
        {
            return false;
        }

        double lengthFt = AircraftLength.ResolveFt(other.AircraftType);
        double marginFt = Math.Max(lengthFt, (lengthFt / 2.0) + crosserHalfSpanFt);
        return GeoMath.AlongTrackDistanceNm(other.Position, point, end.TrueHeading) >= marginFt / GeoMath.FeetPerNm;
    }

    /// <summary>What <see cref="ExitTurnVerdict"/> makes of an aircraft.</summary>
    private enum ExitTurn
    {
        /// <summary>Not a lander turning off this runway: the rest of the gate judges it.</summary>
        NotTurningOff,

        /// <summary>A lander turning off that releases the crossing, whatever its runway use says.</summary>
        Releases,

        /// <summary>A lander turning off that closes the crossing.</summary>
        Holds,
    }

    /// <summary>
    /// Whether a lander turning off <paramref name="pavement"/> closes the crossing (<paramref name="reason"/> says why) or
    /// releases it, or is not turning off this runway: one still on the approach leg down the centreline to its exit is a
    /// rolling lander, which <see cref="LanderReleased"/> alone releases; one in the turn closes it unless
    /// <see cref="TurnReleases"/>, until it has vacated the runway, judged along the reciprocal heading for a backtrack
    /// (<see cref="RunwayExitPhase.BacktrackCommitted"/>).
    /// </summary>
    private static ExitTurn ExitTurnVerdict(AircraftState other, RunwayInfo pavement, CrossingSite site, double crosserHalfSpanFt, out string reason)
    {
        reason = "";
        if ((ExitingLander(other, pavement) is not { } exit) || (other.Phases?.AssignedRunway is not { } end))
        {
            return ExitTurn.NotTurningOff;
        }

        if (exit.IsOnApproachLeg)
        {
            reason = $"{other.Callsign} rolling out on runway {end.Designator}";
            return ExitTurn.Holds;
        }

        reason = $"{other.Callsign} turning off runway {end.Designator}";
        // A forced rollout backtracking to an exit behind it passes the point, and turns off, along the reciprocal heading.
        RunwayInfo travel = exit.BacktrackCommitted ? RunwayOccupancy.AlignedEnd(end.TrueHeading.ToReciprocal().Degrees, pavement) : end;
        return TurnReleases(other, exit, travel, site, crosserHalfSpanFt) ? ExitTurn.Releases : ExitTurn.Holds;
    }

    /// <summary>
    /// The runway exit phase of a lander off its centreline state, landed on <paramref name="pavement"/>, that has not yet
    /// vacated the runway (<see cref="RunwayExitPhase.Vacated"/>: its tail past the holding position marking, AIM 4-3-21.b),
    /// else null.
    /// </summary>
    private static RunwayExitPhase? ExitingLander(AircraftState other, RunwayInfo pavement) =>
        (
            (other.Phases is { CurrentPhase: RunwayExitPhase { IsOnCenterline: false, Vacated: false } exit } phases)
            && NamesPavement(phases.AssignedRunway, pavement)
        )
            ? exit
            : null;

    /// <summary>
    /// Whether a lander in the turn releases the crossing (§3-7-2.a.7(2) items 3 and 4): both bars are known, and it is past
    /// the point by the lander margin, whatever its speed, or its exit lies wholly before the point.
    /// </summary>
    private static bool TurnReleases(AircraftState other, RunwayExitPhase exit, RunwayInfo end, CrossingSite site, double crosserHalfSpanFt) =>
        (site.Near != null)
        && (site.Far != null)
        && (LanderPastThePoint(other, end, site, crosserHalfSpanFt) || ExitWhollyBeforeThePoint(other, exit, end, site, crosserHalfSpanFt));

    /// <summary>
    /// Whether the exit's hold-short node, widened by the lander's half wingspan, lies uprange of the uprange crossing bar,
    /// narrowed by the crosser's half wingspan, along <paramref name="end"/>'s heading. False when the exit node is not known.
    /// </summary>
    private static bool ExitWhollyBeforeThePoint(
        AircraftState other,
        RunwayExitPhase exit,
        RunwayInfo end,
        CrossingSite site,
        double crosserHalfSpanFt
    )
    {
        if ((exit.TargetHoldShortNode is not { } holdShort) || (UprangeBar(site, end) is not { } uprange))
        {
            return false;
        }

        double landerHalfSpanFt = AircraftFootprint.ResolveWingspanFt(other.AircraftType) / 2.0;
        double alongFt = GeoMath.AlongTrackDistanceNm(holdShort.Position, uprange, end.TrueHeading) * GeoMath.FeetPerNm;
        return (alongFt + landerHalfSpanFt) <= -crosserHalfSpanFt;
    }

    /// <summary>
    /// Why an aircraft on <paramref name="pavement"/> whose phase says nothing about the runway closes the crossing: it is
    /// using the runway along its axis (<see cref="UsesAlongRunway"/>, a back-taxi) and has not released it
    /// (<see cref="AlongRunwayReleased"/>). A crosser of this runway, and any runway exit, closes nothing here.
    /// </summary>
    private static string? AlongRunwayReason(AircraftState other, RunwayInfo pavement, CrossingSite site, double crosserHalfSpanFt)
    {
        TaxiRoute? route = other.Ground.AssignedTaxiRoute;
        if (IsCrosser(other, route, pavement, site.Layout) || !UsesAlongRunway(other, route, pavement))
        {
            return null;
        }

        return AlongRunwayReleased(other, route, pavement, site, crosserHalfSpanFt)
            ? null
            : $"{other.Callsign} taxiing along runway {RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, pavement).Designator}";
    }

    /// <summary>
    /// A crosser of <paramref name="pavement"/>: in <see cref="CrossingRunwayPhase"/> for it, or on a route with no run along
    /// it longer than a jog (<see cref="HasLongRunAlong"/>) whose remaining segments reach it (a node on its centreline, or a
    /// straight-over chord across it) or whose current segment starts on its centreline, so a crossing stays one until it
    /// leaves the pavement. Any <see cref="RunwayExitPhase"/> also counts: an exit from this runway is judged by
    /// <see cref="ExitTurnVerdict"/>, and an exit from another runway only crosses this one.
    /// </summary>
    private static bool IsCrosser(AircraftState other, TaxiRoute? route, RunwayInfo pavement, AirportGroundLayout? layout) =>
        (other.Phases?.CurrentPhase is RunwayExitPhase)
        || ((other.Phases?.CurrentPhase is CrossingRunwayPhase { RunwayId: { } crossed }) && RunwayIdentifier.Parse(crossed).Overlaps(pavement.Id))
        || ((route is not null) && RouteCrossesAhead(route, pavement, layout));

    private static bool RouteCrossesAhead(TaxiRoute route, RunwayInfo pavement, AirportGroundLayout? layout)
    {
        List<TaxiRouteSegment> ahead = AheadSegments(route);
        bool reaches = ahead.Exists(segment => ReachesRunway(segment, pavement, layout)) || ((ahead.Count > 0) && StartsOnRunway(ahead[0], pavement));
        return !HasLongRunAlong(route.Segments, pavement) && reaches;
    }

    /// <summary>
    /// Whether consecutive segments along <paramref name="pavement"/> run further than its half width plus
    /// <see cref="RunwayOccupancy.LateralSlackFt"/>: a shorter run is a crossing's jog between offset taxiway halves.
    /// </summary>
    private static bool HasLongRunAlong(List<TaxiRouteSegment> segments, RunwayInfo pavement)
    {
        double limitFt = (pavement.WidthFt / 2.0) + RunwayOccupancy.LateralSlackFt;
        double runFt = 0.0;
        foreach (TaxiRouteSegment segment in segments)
        {
            runFt = RunsAlong(segment, pavement) ? runFt + (segment.Edge.DistanceNm * GeoMath.FeetPerNm) : 0.0;
            if (runFt > limitFt)
            {
                return true;
            }
        }

        return false;
    }

    private static bool StartsOnRunway(TaxiRouteSegment segment, RunwayInfo pavement) =>
        segment.Edge.FromNode.Edges.Exists(edge => RunsAlong(edge, pavement));

    private static bool ReachesRunway(TaxiRouteSegment segment, RunwayInfo pavement, AirportGroundLayout? layout) =>
        segment.Edge.ToNode.Edges.Exists(edge => RunsAlong(edge, pavement))
        || ((layout is not null) && HoldShortAnnotator.VirtualSegmentCrossesRunway(layout, segment, pavement.Id));

    /// <summary>
    /// Using <paramref name="pavement"/> along its axis: a route any of whose segments, whether already flown or still ahead,
    /// runs along it (<see cref="RunsAlong(TaxiRouteSegment, RunwayInfo)"/>); or aligned with the runway
    /// (<see cref="RunwayOccupancy.IsAlongRunway"/>) while moving faster than <see cref="RunwayOccupancy.StoppedGroundSpeedKts"/>,
    /// or stopped with no route.
    /// </summary>
    private static bool UsesAlongRunway(AircraftState other, TaxiRoute? route, RunwayInfo pavement) =>
        ((route is not null) && route.Segments.Exists(segment => RunsAlong(segment, pavement)))
        || (((other.GroundSpeed > RunwayOccupancy.StoppedGroundSpeedKts) || (route is null)) && RunwayOccupancy.IsAlongRunway(other, [pavement]));

    /// <summary>
    /// Whether an aircraft using the runway along its axis has released the crossing: both bars are known, its route leaves
    /// the runway ahead without reversing on it, and it is past the point by the lander margin along its direction of travel
    /// (<see cref="TravelHeadingDeg"/>). No route, no release.
    /// </summary>
    private static bool AlongRunwayReleased(AircraftState other, TaxiRoute? route, RunwayInfo pavement, CrossingSite site, double crosserHalfSpanFt)
    {
        if ((route is null) || (site.Near == null) || (site.Far == null) || !LeavesWithoutReversing(route, pavement))
        {
            return false;
        }

        RunwayInfo direction = RunwayOccupancy.AlignedEnd(TravelHeadingDeg(other, route, pavement), pavement);
        return LanderPastThePoint(other, direction, site, crosserHalfSpanFt);
    }

    /// <summary>
    /// The direction of travel along the runway: the first remaining centreline segment of the route, else the aircraft's
    /// track.
    /// </summary>
    private static double TravelHeadingDeg(AircraftState other, TaxiRoute route, RunwayInfo pavement) =>
        (AheadSegments(route).Find(segment => RunsAlong(segment, pavement)) is { } along) ? Bearing(along) : other.TrueTrack.Degrees;

    /// <summary>
    /// Whether the route's remaining segments leave the runway after their last centreline segment, and no remaining
    /// centreline segment runs more than 90° from the first one (a reversal on the runway).
    /// </summary>
    private static bool LeavesWithoutReversing(TaxiRoute route, RunwayInfo pavement)
    {
        List<TaxiRouteSegment> ahead = AheadSegments(route);
        List<TaxiRouteSegment> along = ahead.FindAll(segment => RunsAlong(segment, pavement));
        if (along.Count == 0)
        {
            return ahead.Count > 0;
        }

        double firstDeg = Bearing(along[0]);
        bool reverses = along.Exists(segment => GeoMath.AbsBearingDifference(Bearing(segment), firstDeg) > 90.0);
        return !reverses && (ahead.LastIndexOf(along[^1]) < (ahead.Count - 1));
    }

    private static List<TaxiRouteSegment> AheadSegments(TaxiRoute route) => [.. route.Segments.Skip(route.CurrentSegmentIndex)];

    private static double Bearing(TaxiRouteSegment segment) => GeoMath.BearingTo(segment.Edge.FromNode.Position, segment.Edge.ToNode.Position);

    /// <summary>
    /// A route segment along <paramref name="pavement"/>: a centreline edge of it, or a segment with both ends on its pavement
    /// within <see cref="RunwayOccupancy.SurfaceAxisToleranceDeg"/> of its axis (a taxi route's virtual first leg from an
    /// aircraft standing on the runway runs along it without being a centreline edge).
    /// </summary>
    private static bool RunsAlong(TaxiRouteSegment segment, RunwayInfo pavement) =>
        RunsAlong(segment.Edge.Edge, pavement)
        || (
            RunwayOccupancy.IsWithinPavement(segment.Edge.FromNode.Position, pavement)
            && RunwayOccupancy.IsWithinPavement(segment.Edge.ToNode.Position, pavement)
            && (AxisDeviationDeg(Bearing(segment), pavement) <= RunwayOccupancy.SurfaceAxisToleranceDeg)
        );

    /// <summary>How far (degrees, 0-90) a bearing lies from <paramref name="pavement"/>'s axis, either direction.</summary>
    private static double AxisDeviationDeg(double bearingDeg, RunwayInfo pavement)
    {
        double deviation = GeoMath.AbsBearingDifference(bearingDeg, pavement.TrueHeading.Degrees);
        return Math.Min(deviation, 180.0 - deviation);
    }

    private static bool RunsAlong(IGroundEdge edge, RunwayInfo pavement) =>
        edge.IsRunwayCenterline && (edge.MatchesRunway(pavement.Id.End1) || edge.MatchesRunway(pavement.Id.End2));

    /// <summary>
    /// The crossing bar among <see cref="CrossingSite.Near"/> and <see cref="CrossingSite.Far"/> projecting less far downrange
    /// along <paramref name="end"/>'s heading, or null unless both are known.
    /// </summary>
    private static LatLon? UprangeBar(CrossingSite site, RunwayInfo end)
    {
        if ((site.Near is { } near) && (site.Far is { } far))
        {
            return (GeoMath.AlongTrackDistanceNm(far, near, end.TrueHeading) >= 0.0) ? near : far;
        }

        return null;
    }

    /// <summary>
    /// Stopped on the runway or still tracking within 90° of its landing end's heading; a lander turning about or
    /// back-taxiing is coming back toward the point and closes the crossing again.
    /// </summary>
    private static bool NotComingBack(AircraftState other, RunwayInfo end) =>
        (other.GroundSpeed <= RunwayOccupancy.StoppedGroundSpeedKts)
        || (GeoMath.AbsBearingDifference(other.TrueTrack.Degrees, end.TrueHeading.Degrees) < 90.0);

    /// <summary>
    /// The runway end a releasing-kind phase operates on when it names <paramref name="pavement"/>, else null: takeoff uses
    /// <see cref="PhaseList.DepartureRunway"/> else <see cref="PhaseList.AssignedRunway"/>; every airborne releasing kind needs
    /// <see cref="PhaseList.AssignedRunway"/> on the pavement and no other departure runway.
    /// </summary>
    private static RunwayInfo? ReleasingEnd(PhaseList phases, RunwayInfo pavement)
    {
        if (phases.CurrentPhase is TakeoffPhase)
        {
            RunwayInfo? takeoff = phases.DepartureRunway ?? phases.AssignedRunway;
            return NamesPavement(takeoff, pavement) ? takeoff : null;
        }

        return AirborneReleasingEnd(phases, pavement);
    }

    private static RunwayInfo? AirborneReleasingEnd(PhaseList phases, RunwayInfo pavement)
    {
        if (
            (phases.CurrentPhase is not { } phase)
            || !IsAirborneReleasingKind(phase)
            || (phase is LowApproachPhase { RetargetsToDifferentRunway: true })
        )
        {
            return null;
        }

        RunwayInfo? assigned = phases.AssignedRunway;
        if (!NamesPavement(assigned, pavement) || ((phases.DepartureRunway is { } departure) && !NamesPavement(departure, pavement)))
        {
            return null;
        }

        return assigned;
    }

    /// <summary>True when <paramref name="runway"/> names the same pavement as <paramref name="pavement"/>.</summary>
    private static bool NamesPavement(RunwayInfo? runway, RunwayInfo pavement) =>
        (runway is not null) && NavigationDatabase.AirportIdsMatch(runway.AirportId, pavement.AirportId) && runway.Id.Overlaps(pavement.Id);

    /// <summary>
    /// An airborne departure phase: touch-and-go or stop-and-go after liftoff, initial climb, departure procedure,
    /// go-around and low approach.
    /// </summary>
    private static bool IsAirborneReleasingKind(Phase? phase) =>
        phase
            is TouchAndGoPhase { HasLiftedOff: true }
                or StopAndGoPhase { HasLiftedOff: true }
                or InitialClimbPhase
                or DepartureProcedurePhase
                or GoAroundPhase
                or LowApproachPhase;

    /// <summary>
    /// Airborne, more than <see cref="RunwayOccupancy.OnFinalTrackToleranceDeg"/> off its operating runway end's heading,
    /// downrange of that end's threshold, and moving away from the runway axis (a zero cross-track offset diverging).
    /// </summary>
    private static bool TurnedAway(AircraftState other, RunwayInfo operatingEnd, AirportGroundLayout? layout)
    {
        if (
            other.IsOnGround
            || (GeoMath.AbsBearingDifference(other.TrueTrack.Degrees, operatingEnd.TrueHeading.Degrees) <= RunwayOccupancy.OnFinalTrackToleranceDeg)
        )
        {
            return false;
        }

        LatLon threshold = LandingThreshold.Resolve(operatingEnd, layout);
        if (GeoMath.AlongTrackDistanceNm(other.Position, threshold, operatingEnd.TrueHeading) <= 0.0)
        {
            return false;
        }

        double crossTrackNm = GeoMath.SignedCrossTrackDistanceNm(other.Position, threshold, operatingEnd.TrueHeading);
        double across = Math.Sin((other.TrueTrack.Degrees - operatingEnd.TrueHeading.Degrees) * Math.PI / 180.0);
        return Math.Sign(crossTrackNm) * across >= 0.0;
    }

    /// <summary>At least its own length past the crossing point along <paramref name="operatingEnd"/>'s heading.</summary>
    private static bool PastThePoint(AircraftState other, RunwayInfo operatingEnd, CrossingSite site)
    {
        if (FartherDownrange(site, operatingEnd) is not { } point)
        {
            return false;
        }

        double marginNm = AircraftLength.ResolveFt(other.AircraftType) / GeoMath.FeetPerNm;
        return GeoMath.AlongTrackDistanceNm(other.Position, point, operatingEnd.TrueHeading) >= marginNm;
    }

    /// <summary>
    /// The crossing bar among <see cref="CrossingSite.Near"/> and <see cref="CrossingSite.Far"/> projecting further downrange
    /// along <paramref name="operatingEnd"/>'s heading, or null when neither is known.
    /// </summary>
    private static LatLon? FartherDownrange(CrossingSite site, RunwayInfo operatingEnd)
    {
        if ((site.Near is { } near) && (site.Far is { } far))
        {
            return (GeoMath.AlongTrackDistanceNm(far, near, operatingEnd.TrueHeading) >= 0.0) ? far : near;
        }

        return site.Near ?? site.Far;
    }

    /// <summary>Why an airborne aircraft that is not released closes the crossing, or null when it does not.</summary>
    private static string? AirborneBlockingReason(AircraftState other, RunwayInfo pavement, RunwayInfo end, AirportGroundLayout? layout)
    {
        if (IsOverTheRunway(other, pavement))
        {
            return $"{other.Callsign} over runway {end.Designator}";
        }

        if (other.Altitude - pavement.AirportElevationFt > FinalGateMaxAglFt)
        {
            return null;
        }

        // IsOnFinal supplies the direction (approach side, tracking the runway, not climbing); the time gate only adds
        // a fast arrival still outside the distance gate. A departure climbing away past the far end is neither.
        bool insideDistance = RunwayOccupancy.IsOnFinal(other, end, layout, FinalGateNm);
        bool insideTime =
            RunwayOccupancy.IsOnFinal(other, end, layout, TimeGateMaxNm)
            && (RunwayOccupancy.SecondsToLandingThreshold(other, end, layout) is > 0 and <= FinalGateSeconds);
        return (insideDistance || insideTime) ? $"{other.Callsign} inside the final gate for runway {end.Designator}" : null;
    }

    /// <summary>
    /// Airborne over the runway: a go-around or low approach flown on it (the phase says so, whatever the geometry), or any
    /// aircraft inside the pavement footprint below <see cref="OverRunwayMaxAglFt"/> — climbing traffic that the on-final test
    /// deliberately ignores.
    /// </summary>
    public static bool IsOverTheRunway(AircraftState other, RunwayInfo pavement)
    {
        bool flyingItsMissedApproach =
            (other.Phases?.CurrentPhase is GoAroundPhase or LowApproachPhase) && (other.Phases.AssignedRunway?.Id.Overlaps(pavement.Id) ?? false);
        return flyingItsMissedApproach
            || (RunwayOccupancy.IsWithinPavement(other.Position, pavement) && (other.Altitude - pavement.AirportElevationFt <= OverRunwayMaxAglFt));
    }

    /// <summary>The pavement a crossing bar's combined target ("28R/10L") names, among an airport's runways.</summary>
    public static RunwayInfo? PavementFor(string combinedTarget, IReadOnlyList<RunwayInfo> runways)
    {
        var wanted = RunwayIdentifier.Parse(combinedTarget);
        return runways.FirstOrDefault(r => r.Id.Overlaps(wanted));
    }
}
