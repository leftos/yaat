using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Phases.Tower;

/// <summary>Where the traffic is that a pilot refuses a takeoff clearance for.</summary>
internal enum BarTrafficKind
{
    /// <summary>An arrival still in the air.</summary>
    OnFinal,

    /// <summary>A departure or go-around in the air, coming from the other end.</summary>
    OppositeDirection,

    /// <summary>Everything else: on the runway, low over it, or climbing out over it from behind.</summary>
    OnRunway,
}

/// <summary>An aircraft a pilot at its departure bar refuses a takeoff clearance for.</summary>
/// <param name="Aircraft">The other aircraft.</param>
/// <param name="Kind">Where it is.</param>
internal sealed record BarTraffic(AircraftState Aircraft, BarTrafficKind Kind)
{
    /// <summary>What the pilot says after "unable".</summary>
    public string PilotWords =>
        Kind switch
        {
            BarTrafficKind.OnFinal => "traffic on final",
            BarTrafficKind.OppositeDirection => "opposite direction traffic",
            _ => "traffic on the runway",
        };

    /// <summary>What the simulated tower and the log say of the aircraft.</summary>
    public string Reason =>
        Kind switch
        {
            BarTrafficKind.OnFinal => "on final",
            BarTrafficKind.OppositeDirection => "coming the other way",
            _ => "yet to leave the runway",
        };
}

/// <summary>A departure about to enter its runway.</summary>
/// <param name="Runway">The runway end it departs from.</param>
/// <param name="EntryFt">Feet down that runway to its entry point, abeam its bar.</param>
/// <param name="Layout">The airport's ground layout; may be null.</param>
/// <param name="NowSeconds">Scenario seconds now.</param>
internal readonly record struct DepartureEntry(RunwayInfo Runway, double EntryFt, AirportGroundLayout? Layout, double NowSeconds);

/// <summary>
/// The traffic that comes toward a departure about to enter the runway, or that cannot get clear of it: rolling, landing or flying at it from
/// either end, taxiing along the runway, braking to a stop on it, or a helicopter low over it. Beside this, <see cref="DepartureBarRefusal"/>
/// judges whoever stands on the runway ahead. An aircraft that moves away ahead on its takeoff or landing roll is none of it. Which traffic
/// counts, and from when, is a judgement of what a pilot at the bar would accept, not a published rule.
/// </summary>
internal static class DepartureBarTraffic
{
    /// <summary>
    /// How far abeam the centreline, in nautical miles, an aircraft that climbs out has left it. A judgement; one that has turned away
    /// (<see cref="GateTraffic.HasTurnedAway"/>) has left it sooner.
    /// </summary>
    private const double OffTheCentrelineNm = RunwayOccupancy.ShortFinalCrossTrackNm;

    /// <summary>Where <paramref name="other"/> is when the departure stays at its bar for it; null when it does not.</summary>
    /// <param name="other">Another aircraft.</param>
    /// <param name="entry">Where the departure enters its runway.</param>
    /// <returns>The kind of traffic it is, or null.</returns>
    public static BarTrafficKind? KindOf(AircraftState other, DepartureEntry entry)
    {
        if (other.IsOnGround)
        {
            return CountsOnTheGround(other, entry) ? BarTrafficKind.OnRunway : null;
        }

        return KindInTheAir(other, entry) ?? (IsHelicopterInTheWay(other, entry) ? BarTrafficKind.OnRunway : null);
    }

    private static double AlongFt(AircraftState other, DepartureEntry entry) => GateTraffic.AlongFt(other.Position, entry.Runway);

    private static bool IsAhead(AircraftState other, DepartureEntry entry) => AlongFt(other, entry) > entry.EntryFt;

    /// <summary>Whether an aircraft that moves down the departure's runway, or up it, has the entry point still in front of it.</summary>
    private static bool IsToward(AircraftState other, bool movesDownIt, DepartureEntry entry) => IsAhead(other, entry) != movesDownIt;

    /// <summary>Whether a direction points down the departure's runway rather than back up it.</summary>
    private static bool PointsDown(double degrees, RunwayInfo runway) => GeoMath.AbsBearingDifference(degrees, runway.TrueHeading.Degrees) < 90;

    private static bool CountsOnTheGround(AircraftState other, DepartureEntry entry) =>
        other.Phases?.CurrentPhase switch
        {
            null => IsRollingToward(other, entry),
            TaxiingPhase or FollowingPhase or ClearRunwayPhase or CrossingRunwayPhase => IsTaxiingAlongInTheWay(other, entry),
            { } phase => UsesTheRunwayInTheWay(other, phase, entry),
        };

    private static bool UsesTheRunwayInTheWay(AircraftState other, Phase phase, DepartureEntry entry) =>
        (RunwayRolledOn(other, phase, entry.Runway) is { } own)
        && GateTraffic.IsSamePavement(own, entry.Runway)
        && CountsOnItsRunway(other, phase, GateTraffic.IsSameEnd(own, entry.Runway), entry);

    /// <summary>
    /// The runway an aircraft on the ground takes off from or has landed on. A touch-and-go or stop-and-go rolls on the one it touched down on,
    /// whatever runway a clearance on the roll gives its next circuit; null for one that touched down on another than <paramref name="runway"/>.
    /// </summary>
    private static RunwayInfo? RunwayRolledOn(AircraftState other, Phase phase, RunwayInfo runway) =>
        ((phase is TouchAndGoPhase or StopAndGoPhase) && (other.LastRunwayUse is { } use)) ? EndUsed(use, runway) : other.Phases?.CurrentPhaseRunway;

    /// <summary>The end of <paramref name="runway"/> the use names; null when it was of another runway.</summary>
    private static RunwayInfo? EndUsed(LastRunwayUse use, RunwayInfo runway) =>
        NavigationDatabase.AirportIdsMatch(use.AirportId, runway.AirportId)
            ? new[] { runway, RunwayClearance.OtherEndOf(runway) }.FirstOrDefault(end => end.IsActiveEnd(use.Designator))
            : null;

    /// <summary>
    /// An aircraft with no phases, which live traffic drives, moving along the runway toward the entry point. One that moves away ahead does not
    /// count: nothing tells its back-taxi from the end of a landing roll.
    /// </summary>
    private static bool IsRollingToward(AircraftState other, DepartureEntry entry) =>
        !GroundWaitChain.StandsStill(other)
        && RunwayOccupancy.IsAlongRunway(other, [entry.Runway])
        && IsToward(other, PointsDown(other.TrueHeading.Degrees, entry.Runway), entry);

    /// <summary>
    /// Whether an aircraft that takes off or lands on this pavement counts, <paramref name="sameEnd"/> telling whether from the departure's end.
    /// A stop-and-go counts ahead too until its second roll, and a rejected takeoff anywhere while it brakes.
    /// </summary>
    private static bool CountsOnItsRunway(AircraftState other, Phase phase, bool sameEnd, DepartureEntry entry) =>
        phase switch
        {
            RejectedTakeoffPhase => !GroundWaitChain.StandsStill(other),
            TakeoffPhase { RunUpRemainingSeconds: > 0 } => false,
            TakeoffPhase or TouchAndGoPhase => IsToward(other, sameEnd, entry),
            StopAndGoPhase stopAndGo => IsStopAndGoInTheWay(other, stopAndGo, sameEnd, entry),
            LandingPhase => IsRolloutInTheWay(other, sameEnd, entry),
            RunwayExitPhase exit => IsExitInTheWay(other, exit, sameEnd, entry),
            _ => false,
        };

    private static bool IsStopAndGoInTheWay(AircraftState other, StopAndGoPhase phase, bool sameEnd, DepartureEntry entry) =>
        IsToward(other, sameEnd, entry) || (!phase.IsReaccelerating && IsAhead(other, entry));

    /// <summary>A back-taxi to an exit behind its stop, which goes the way opposite its landing, or a rollout not turned off yet.</summary>
    private static bool IsExitInTheWay(AircraftState other, RunwayExitPhase exit, bool sameEnd, DepartureEntry entry) =>
        exit.IsBacktracking
            ? !exit.Vacated && (IsAhead(other, entry) || !sameEnd)
            : (exit.IsOnCenterline || exit.IsOnApproachLeg) && IsRolloutInTheWay(other, sameEnd, entry);

    /// <summary>A landing roll that still moves toward the entry point, or ahead of it to a stop short of a crossing runway.</summary>
    private static bool IsRolloutInTheWay(AircraftState other, bool sameEnd, DepartureEntry entry) =>
        !GroundWaitChain.StandsStill(other) && (IsToward(other, sameEnd, entry) || IsLandingToHoldShortAhead(other, entry));

    private static bool IsLandingToHoldShortAhead(AircraftState other, DepartureEntry entry) =>
        (other.Phases?.LahsoHoldShort is not null) && IsAhead(other, entry);

    /// <summary>A part of it past the hold line and on its way along the runway, wherever that is but behind the departure and moving away.</summary>
    private static bool IsTaxiingAlongInTheWay(AircraftState other, DepartureEntry entry) =>
        IsPastTheHoldLine(other, entry)
        && (DirectionAlong(other, entry.Runway) is { } degrees)
        && (IsAhead(other, entry) || PointsDown(degrees, entry.Runway));

    private static bool IsPastTheHoldLine(AircraftState other, DepartureEntry entry) =>
        RunwayOccupancy.IsOnPavement(other, entry.Runway)
        || (
            (entry.Layout is { } layout)
            && RunwayOccupancy.IsLayoutOf(layout, entry.Runway)
            && RunwayOccupancy.AnyPartPastTheHoldLine(other, entry.Runway, layout)
        );

    /// <summary>
    /// The direction a taxier goes along the runway: that of the first leg along it left on its route, else its heading when it is turned along
    /// it. Null for one that does not taxi along it.
    /// </summary>
    private static double? DirectionAlong(AircraftState other, RunwayInfo runway) =>
        RouteDirectionAlong(other.Ground.AssignedTaxiRoute, runway)
        ?? (RunwayOccupancy.IsAlongRunway(other, [runway]) ? other.TrueHeading.Degrees : null);

    /// <summary>
    /// The direction of the first run along the runway's centreline left on the route that is longer than the runway's half width and
    /// <see cref="RunwayOccupancy.LateralSlackFt"/>: a shorter one is the jog of a crossing between the offset halves of a taxiway.
    /// </summary>
    private static double? RouteDirectionAlong(TaxiRoute? route, RunwayInfo runway)
    {
        double jogFt = (runway.WidthFt / 2.0) + RunwayOccupancy.LateralSlackFt;
        double runFt = 0;
        foreach (DirectionalEdge edge in route?.Segments.Skip(route.CurrentSegmentIndex).Select(segment => segment.Edge) ?? [])
        {
            bool isAlong = edge.Edge.IsRunwayCenterline && edge.Edge.MatchesRunway(runway.Designator);
            runFt = isAlong ? runFt + (edge.DistanceNm * GeoMath.FeetPerNm) : 0;
            if (runFt > jogFt)
            {
                return edge.DepartureBearing;
            }
        }

        return null;
    }

    /// <summary>
    /// An arrival to this pavement, or a departure or go-around off it, still to pass. It is matched by the runway it flies for, never by how
    /// near it is to the centreline, so that traffic for a close parallel is not taken for it.
    /// </summary>
    private static BarTrafficKind? KindInTheAir(AircraftState other, DepartureEntry entry)
    {
        Phase? phase = other.Phases?.CurrentPhase;
        if (phase is FinalApproachPhase or STurnPhase or LandingPhase)
        {
            return ArrivalCounts(other, entry) ? BarTrafficKind.OnFinal : null;
        }

        return ((DepartedRunway(other, phase, entry) is { } own) && DepartureCounts(other, phase, own, entry)) ? KindFrom(own, entry) : null;
    }

    private static BarTrafficKind KindFrom(RunwayInfo own, DepartureEntry entry) =>
        GateTraffic.IsSameEnd(own, entry.Runway) ? BarTrafficKind.OnRunway : BarTrafficKind.OppositeDirection;

    /// <summary>
    /// From where the arrival itself would go around for an occupied runway until it has passed the departure, or, landing to hold short ahead
    /// of it, until it is down.
    /// </summary>
    private static bool ArrivalCounts(AircraftState other, DepartureEntry entry) =>
        (other.Phases?.AssignedRunway is { } landing)
        && GateTraffic.IsSamePavement(landing, entry.Runway)
        && IsCloseToTheThreshold(other, landing, entry)
        && (HasYetToPass(other, landing, entry) || IsLandingToHoldShortAhead(other, entry));

    /// <summary>
    /// As near the landing threshold in time as an arrival goes around for an occupied runway
    /// (<see cref="OccupiedRunwayGoAround.DecisionWindowSeconds"/>), or past it.
    /// </summary>
    private static bool IsCloseToTheThreshold(AircraftState other, RunwayInfo own, DepartureEntry entry) =>
        RunwayOccupancy.SecondsToLandingThreshold(other, own, entry.Layout) <= OccupiedRunwayGoAround.DecisionWindowSeconds;

    /// <summary>
    /// Whether an aircraft in the air has the departure still in front of it: from behind until it is over the entry point, from the other end
    /// until it is over the runway end behind the departure.
    /// </summary>
    private static bool HasYetToPass(AircraftState other, RunwayInfo own, DepartureEntry entry) =>
        GateTraffic.IsSameEnd(own, entry.Runway) ? !IsAhead(other, entry) : AlongFt(other, entry) > 0;

    private static bool DepartureCounts(AircraftState other, Phase? phase, RunwayInfo own, DepartureEntry entry)
    {
        bool mayBeShortOfTheThreshold = phase is GoAroundPhase or LowApproachPhase;
        bool hasGotThere = mayBeShortOfTheThreshold ? IsCloseToTheThreshold(other, own, entry) : GateTraffic.AlongFt(other.Position, own) >= 0;
        return GateTraffic.IsSamePavement(own, entry.Runway) && hasGotThere && HasYetToPass(other, own, entry) && !HasLeftTheCentreline(other, own);
    }

    private static bool HasLeftTheCentreline(AircraftState other, RunwayInfo own) =>
        GateTraffic.HasTurnedAway(other, own)
        || (
            Math.Abs(GeoMath.SignedCrossTrackDistanceNm(other.Position, new LatLon(own.ThresholdLatitude, own.ThresholdLongitude), own.TrueHeading))
            > OffTheCentrelineNm
        );

    /// <summary>
    /// The runway an aircraft in the air took off from, goes around over or has touched down on; null when it did none of it here, and for one
    /// that air-taxies, lands vertically or stands still, which holds its place. One told to hold flies on: it still departs until it has passed
    /// the far end, turned away or left the centreline.
    /// </summary>
    private static RunwayInfo? DepartedRunway(AircraftState other, Phase? phase, DepartureEntry entry) =>
        phase switch
        {
            LowApproachPhase pass => pass.OverRunway,
            GoAroundPhase goAround => goAround.OverRunway,
            TakeoffPhase or InitialClimbPhase or HelicopterTakeoffPhase => RunwaySpawnCall.RunwayOf(other),
            HelicopterLandingPhase or AirTaxiPhase => null,
            _ => GroundWaitChain.StandsStill(other) ? null : LastDepartedRunway(other, entry),
        };

    /// <summary>
    /// The end of the runway the aircraft's last departure was from, once its phases have gone on to another leg; null when it was from another
    /// runway, when it is too high to be climbing out over it still (<see cref="RunwayCrossingGate.OverRunwayMaxAglFt"/>), and when it is so long
    /// ago that the takeoff gate no longer takes it for a departure either (<see cref="LastRunwayUse.LongestWakeSeconds"/>).
    /// </summary>
    private static RunwayInfo? LastDepartedRunway(AircraftState other, DepartureEntry entry)
    {
        bool isLow = other.Altitude - entry.Runway.ElevationFt <= RunwayCrossingGate.OverRunwayMaxAglFt;
        return (
            isLow
            && (other.LastRunwayUse is { AirborneAtSeconds: { } airborneAt, ToCome: null } use)
            && (entry.NowSeconds - airborneAt <= LastRunwayUse.LongestWakeSeconds)
        )
            ? EndUsed(use, entry.Runway)
            : null;
    }

    /// <summary>
    /// A helicopter low over the runway (<see cref="IsHelicopterLowOver"/>) that comes toward the entry point, or, ahead of it, hovers, goes along
    /// the runway or lands onto it. One that climbs out ahead or goes across does not count. Its track tells which way it goes, not its heading.
    /// </summary>
    private static bool IsHelicopterInTheWay(AircraftState other, DepartureEntry entry)
    {
        if (!IsHelicopterLowOver(other, entry.Runway))
        {
            return false;
        }

        double track = other.TrueTrack.Degrees;
        bool hovers = GroundWaitChain.StandsStill(other);
        bool goesAlong = !hovers && (AxisDeviationDeg(track, entry.Runway) <= RunwayOccupancy.SurfaceAxisToleranceDeg);
        if (goesAlong && IsToward(other, PointsDown(track, entry.Runway), entry))
        {
            return true;
        }

        return (hovers || goesAlong || (other.Phases?.CurrentPhase is HelicopterLandingPhase)) && StaysAhead(other, entry);
    }

    private static bool StaysAhead(AircraftState other, DepartureEntry entry) => IsAhead(other, entry) && !IsClimbingOut(other);

    /// <summary>
    /// Over the pavement and air-taxiing, at whatever height, as <see cref="RunwayOccupancy.Classify"/> takes it, or no higher above the field
    /// than helicopters air-taxi.
    /// </summary>
    private static bool IsHelicopterLowOver(AircraftState other, RunwayInfo runway) =>
        RunwayOccupancy.IsRotorcraft(other)
        && (IsAirTaxiing(other) || (other.Altitude - runway.AirportElevationFt <= RunwayOccupancy.RotorcraftAirTaxiCeilingFt))
        && RunwayOccupancy.IsOverOrOnPavement(other, runway);

    private static bool IsAirTaxiing(AircraftState other) => other.Phases?.CurrentPhase is AirTaxiPhase;

    /// <summary>Leaves the runway upwards; an air taxi that lifts off to its height does not.</summary>
    private static bool IsClimbingOut(AircraftState other) =>
        !IsAirTaxiing(other) && ((other.Phases?.CurrentPhase is HelicopterTakeoffPhase) || (other.VerticalSpeed > RunwayOccupancy.NotClimbingMaxFpm));

    /// <summary>The angle between a direction and the runway's axis, 0 to 90 degrees, whichever end it points to.</summary>
    private static double AxisDeviationDeg(double degrees, RunwayInfo runway)
    {
        double deviation = GeoMath.AbsBearingDifference(degrees, runway.TrueHeading.Degrees);
        return Math.Min(deviation, 180 - deviation);
    }
}
