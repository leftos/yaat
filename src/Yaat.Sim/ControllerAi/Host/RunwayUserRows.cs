using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// Fills the picture's runway users: what each aircraft is doing on or over a runway, read from its phase, its geometry and its
/// taxi route. Whether that closes a crossing is the core's to say (<see cref="CrossingGate"/>).
/// </summary>
internal static class RunwayUserRows
{
    /// <summary>The runway with every aircraft of <paramref name="traffic"/> that uses it, sorted as the core requires.</summary>
    /// <param name="pavement">The runway.</param>
    /// <param name="traffic">The aircraft to look at.</param>
    /// <param name="layout">The airport's ground layout, or null when not known.</param>
    /// <returns>The runway's picture.</returns>
    public static RunwayPicture PictureOf(RunwayInfo pavement, IEnumerable<AircraftState> traffic, AirportGroundLayout? layout) =>
        new()
        {
            Id = pavement.Id.ToString(),
            Users =
            [
                .. traffic
                    .Select(aircraft => RowFor(aircraft, pavement, layout))
                    .OfType<RunwayUser>()
                    .OrderBy(user => user.AircraftId, StringComparer.Ordinal),
            ],
        };

    /// <summary>The question whether <paramref name="crosser"/> may cross <paramref name="pavement"/> at <paramref name="site"/>.</summary>
    /// <param name="crosser">The aircraft that wants to cross.</param>
    /// <param name="pavement">The runway.</param>
    /// <param name="site">Where the crossing is.</param>
    /// <returns>The question, with the bars measured from each end of the runway.</returns>
    public static CrossingQuestion QuestionOf(AircraftState crosser, RunwayInfo pavement, CrossingSite site) =>
        new(
            crosser.Callsign,
            AircraftFootprint.ResolveWingspanFt(crosser.AircraftType) / 2.0,
            [BarsFrom(EndToward(pavement.TrueHeading1, pavement), site), BarsFrom(EndToward(pavement.TrueHeading2, pavement), site)]
        );

    /// <summary>
    /// What <paramref name="aircraft"/> is doing on or over <paramref name="pavement"/>, or null when it does not use it. A lander in its
    /// exit is read from that phase, any other aircraft from <see cref="RunwayOccupancy.Classify"/>; one in the air that uses the
    /// runway by neither may still be over it (<see cref="RunwayCrossingGate.IsOverTheRunway"/>) or on final for it.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="pavement">The runway.</param>
    /// <param name="layout">The airport's ground layout, or null when not known.</param>
    /// <returns>The row, or null.</returns>
    public static RunwayUser? RowFor(AircraftState aircraft, RunwayInfo pavement, AirportGroundLayout? layout)
    {
        if ((ExitingLander(aircraft, pavement) is { } exit) && (aircraft.Phases?.AssignedRunway is { } landedOn))
        {
            return ExitRow(aircraft, exit, landedOn, pavement);
        }

        RunwayInfo tracked = RunwayOccupancy.AlignedEnd(aircraft.TrueTrack.Degrees, pavement);
        return RunwayOccupancy.Classify(aircraft, tracked, layout)?.Kind switch
        {
            RunwayUseKind.Departing => DepartureRow(aircraft, pavement, layout),
            RunwayUseKind.Landing => Row(aircraft, RunwayUserKind.Landing, tracked),
            RunwayUseKind.OnSurface => SurfaceRow(aircraft, tracked, pavement),
            RunwayUseKind.ShortFinal or RunwayUseKind.OnFinal => FinalRow(aircraft, tracked, pavement, layout),
            RunwayUseKind.Crossing => TaxiRow(aircraft, tracked, pavement, layout),
            RunwayUseKind.Fouling => Row(aircraft, RunwayUserKind.Fouling, tracked),
            _ => aircraft.IsOnGround ? null : AirborneRow(aircraft, tracked, pavement, layout),
        };
    }

    /// <summary>
    /// The runway exit phase of a lander off its centreline state, landed on <paramref name="pavement"/>, that has not yet
    /// vacated the runway (<see cref="RunwayExitPhase.Vacated"/>: its tail past the holding position marking, AIM 4-3-21.b),
    /// else null.
    /// </summary>
    public static RunwayExitPhase? ExitingLander(AircraftState other, RunwayInfo pavement) =>
        (
            (other.Phases is { CurrentPhase: RunwayExitPhase { IsOnCenterline: false, Vacated: false } exit } phases)
            && NamesPavement(phases.AssignedRunway, pavement)
        )
            ? exit
            : null;

    /// <summary>A row with nothing known beyond the kind, the place and the aircraft's size.</summary>
    private static RunwayUser Row(AircraftState aircraft, RunwayUserKind kind, RunwayInfo end) =>
        new(
            aircraft.Callsign,
            kind,
            end.Designator,
            AlongFt(aircraft.Position, end),
            AircraftLength.ResolveFt(aircraft.AircraftType),
            AircraftFootprint.ResolveWingspanFt(aircraft.AircraftType) / 2.0,
            TurnedAway: false,
            RollComplete: false,
            MayTurnBack: false,
            LeavesAhead: false,
            ExitAlongFt: null,
            ToThresholdNm: null,
            ToThresholdSeconds: null
        );

    private static CrossingBars BarsFrom(RunwayInfo end, CrossingSite site) =>
        new(end.Designator, (site.Near is { } near) ? AlongFt(near, end) : null, (site.Far is { } far) ? AlongFt(far, end) : null);

    private static RunwayInfo EndToward(TrueHeading heading, RunwayInfo pavement) => RunwayOccupancy.AlignedEnd(heading.Degrees, pavement);

    private static double AlongFt(LatLon position, RunwayInfo end) =>
        GeoMath.AlongTrackDistanceNm(position, new LatLon(end.ThresholdLatitude, end.ThresholdLongitude), end.TrueHeading) * GeoMath.FeetPerNm;

    /// <summary>
    /// A lander in its exit: still on the approach leg down the centreline it is rolling out; past it, it is turning off, along the
    /// reciprocal heading for a forced rollout that backtracks to an exit behind it (<see cref="RunwayExitPhase.BacktrackCommitted"/>).
    /// </summary>
    private static RunwayUser ExitRow(AircraftState aircraft, RunwayExitPhase exit, RunwayInfo landedOn, RunwayInfo pavement)
    {
        if (exit.IsOnApproachLeg)
        {
            return RollingOutRow(aircraft, landedOn, pavement);
        }

        RunwayInfo travel = EndToward(exit.BacktrackCommitted ? landedOn.TrueHeading.ToReciprocal() : landedOn.TrueHeading, pavement);
        return Row(aircraft, RunwayUserKind.TurningOff, travel) with
        {
            ExitAlongFt = (exit.TargetHoldShortNode is { } holdShort) ? AlongFt(holdShort.Position, travel) : null,
        };
    }

    /// <summary>
    /// A lander on the runway: whether its landing roll is complete (<see cref="CompletedLandingRoll"/>), and whether it comes back or
    /// may do so on its own (<see cref="ForcedLanderMayBacktrack"/>). A lander that is not forced and reports no exit ahead waits for
    /// instructions.
    /// </summary>
    private static RunwayUser RollingOutRow(AircraftState aircraft, RunwayInfo landedOn, RunwayInfo pavement) =>
        Row(aircraft, RunwayUserKind.RollingOut, EndToward(landedOn.TrueHeading, pavement)) with
        {
            RollComplete = CompletedLandingRoll(aircraft, aircraft.Phases?.CurrentPhase),
            MayTurnBack = ((aircraft.Phases is { } phases) && ForcedLanderMayBacktrack(aircraft, phases)) || !NotComingBack(aircraft, landedOn),
        };

    private static RunwayUser SurfaceRow(AircraftState aircraft, RunwayInfo tracked, RunwayInfo pavement) =>
        (LandedOn(aircraft, pavement) is { } landedOn) ? RollingOutRow(aircraft, landedOn, pavement) : Row(aircraft, RunwayUserKind.LinedUp, tracked);

    /// <summary>
    /// The end of <paramref name="pavement"/> an aircraft on the ground in a landing phase, or in what follows one on the runway,
    /// landed on; null for any other.
    /// </summary>
    private static RunwayInfo? LandedOn(AircraftState aircraft, RunwayInfo pavement)
    {
        bool landed =
            aircraft.IsOnGround
            && (
                aircraft.Phases?.CurrentPhase
                is LandingPhase
                    or HelicopterLandingPhase
                    or TouchAndGoPhase
                    or StopAndGoPhase
                    or RunwayExitPhase
                    or RunwayHoldingPhase
                    or HoldingAfterExitPhase
            );
        return (landed && NamesPavement(aircraft.Phases?.AssignedRunway, pavement)) ? aircraft.Phases?.AssignedRunway : null;
    }

    /// <summary>
    /// A departure, or an aircraft low over the runway: with no end of this runway it operates from (<see cref="ReleasingEnd"/>),
    /// nothing says where it goes next. That covers traffic no phase drives, a phase of another runway and a low approach
    /// retargeted to a different runway.
    /// </summary>
    private static RunwayUser DepartureRow(AircraftState aircraft, RunwayInfo pavement, AirportGroundLayout? layout)
    {
        if (OperatingEnd(aircraft, pavement) is not { } operating)
        {
            RunwayInfo tracked = RunwayOccupancy.AlignedEnd(aircraft.TrueTrack.Degrees, pavement);
            return Row(aircraft, aircraft.IsOnGround ? RunwayUserKind.TakeoffRoll : RunwayUserKind.LowPass, tracked) with { MayTurnBack = true };
        }

        RunwayUserKind airborne = (aircraft.Phases?.CurrentPhase is LowApproachPhase) ? RunwayUserKind.LowPass : RunwayUserKind.ClimbingOut;
        return Row(aircraft, aircraft.IsOnGround ? RunwayUserKind.TakeoffRoll : airborne, EndToward(operating.TrueHeading, pavement)) with
        {
            TurnedAway = TurnedAway(aircraft, operating, layout),
        };
    }

    /// <summary>
    /// An aircraft on final for the runway, with its distance and time to the landing threshold. A departure of this runway that has
    /// turned back to it stays a departure.
    /// </summary>
    private static RunwayUser FinalRow(AircraftState aircraft, RunwayInfo tracked, RunwayInfo pavement, AirportGroundLayout? layout)
    {
        double seconds = RunwayOccupancy.SecondsToLandingThreshold(aircraft, tracked, layout);
        RunwayUser row =
            (OperatingEnd(aircraft, pavement) is null) ? Row(aircraft, RunwayUserKind.ShortFinal, tracked) : DepartureRow(aircraft, pavement, layout);
        return row with
        {
            ToThresholdNm = RunwayOccupancy.DistanceToLandingThresholdNm(aircraft, tracked, layout),
            ToThresholdSeconds = double.IsFinite(seconds) ? seconds : null,
        };
    }

    /// <summary>
    /// An aircraft in the air whose phase says nothing about the runway: over it; or on final for it, low enough to be landing
    /// (<see cref="RunwayCrossingGate.FinalGateMaxAglFt"/>) and near enough to matter (<see cref="RunwayCrossingGate.TimeGateMaxNm"/>).
    /// <see cref="RunwayOccupancy.IsOnFinal"/> supplies the direction, so a departure climbing away past the far end is neither.
    /// </summary>
    private static RunwayUser? AirborneRow(AircraftState aircraft, RunwayInfo tracked, RunwayInfo pavement, AirportGroundLayout? layout)
    {
        if (RunwayCrossingGate.IsOverTheRunway(aircraft, pavement))
        {
            return DepartureRow(aircraft, pavement, layout);
        }

        bool arriving =
            (aircraft.Altitude - pavement.AirportElevationFt <= RunwayCrossingGate.FinalGateMaxAglFt)
            && RunwayOccupancy.IsOnFinal(aircraft, tracked, layout, RunwayCrossingGate.TimeGateMaxNm);
        return arriving ? FinalRow(aircraft, tracked, pavement, layout) : null;
    }

    /// <summary>
    /// An aircraft on the pavement whose phase says nothing about the runway: it uses the runway along its axis
    /// (<see cref="UsesAlongRunway"/>, a back-taxi), in its direction of travel (<see cref="TravelHeadingDeg"/>), or only crosses it.
    /// A lander in <see cref="RunwayHoldingPhase"/> is rolled out whatever taxi route it still carries.
    /// </summary>
    private static RunwayUser TaxiRow(AircraftState aircraft, RunwayInfo tracked, RunwayInfo pavement, AirportGroundLayout? layout)
    {
        TaxiRoute? route = aircraft.Ground.AssignedTaxiRoute;
        if (IsCrosser(aircraft, route, pavement, layout) || !UsesAlongRunway(aircraft, route, pavement))
        {
            return Row(aircraft, RunwayUserKind.Crossing, tracked);
        }

        if (OperatingEnd(aircraft, pavement) is not null)
        {
            return DepartureRow(aircraft, pavement, layout);
        }

        if (CompletedLandingRoll(aircraft, aircraft.Phases?.CurrentPhase) && (LandedOn(aircraft, pavement) is { } landedOn))
        {
            return RollingOutRow(aircraft, landedOn, pavement);
        }

        return (route is null)
            ? Row(aircraft, RunwayUserKind.AlongRunway, tracked)
            : Row(aircraft, RunwayUserKind.AlongRunway, RunwayOccupancy.AlignedEnd(TravelHeadingDeg(aircraft, route, pavement), pavement)) with
            {
                LeavesAhead = LeavesWithoutReversing(route, pavement),
            };
    }

    private static RunwayInfo? OperatingEnd(AircraftState aircraft, RunwayInfo pavement) =>
        (aircraft.Phases is { } phases) ? ReleasingEnd(phases, pavement) : null;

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
    internal static bool CompletedLandingRoll(AircraftState other, Phase? phase) =>
        (phase is RunwayHoldingPhase or HoldingAfterExitPhase { StoppedInsideHoldingDistance: true })
        || (
            (phase is RunwayExitPhase or LandingPhase)
            && (other.IndicatedAirspeed <= CategoryPerformance.RolloutCoastSpeed(AircraftCategorization.Categorize(other.AircraftType)))
        );

    /// <summary>
    /// Stopped on the runway or still tracking within 90° of its landing end's heading; a lander turning about or
    /// back-taxiing is coming back toward the point and closes the crossing again.
    /// </summary>
    private static bool NotComingBack(AircraftState other, RunwayInfo end) =>
        (other.GroundSpeed <= RunwayOccupancy.StoppedGroundSpeedKts)
        || (GeoMath.AbsBearingDifference(other.TrueTrack.Degrees, end.TrueHeading.Degrees) < 90.0);

    /// <summary>
    /// A crosser of <paramref name="pavement"/>: in <see cref="CrossingRunwayPhase"/> for it, or on a route with no run along
    /// it longer than a jog (<see cref="HasLongRunAlong"/>) whose remaining segments reach it (a node on its centreline, or a
    /// straight-over chord across it) or whose current segment starts on its centreline, so a crossing stays one until it
    /// leaves the pavement. Any <see cref="RunwayExitPhase"/> also counts: an exit from this runway has its own row
    /// (<see cref="ExitRow"/>), and an exit from another runway only crosses this one.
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
}
