using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Simulation;

/// <summary>A takeoff clearance the simulated tower is about to give.</summary>
/// <param name="Departure">The departure; skipped among the traffic.</param>
/// <param name="Runway">The departure's runway.</param>
/// <param name="Clearance">What the clearance will instruct; null to read what the departure holds.</param>
internal sealed record TowerTakeoff(AircraftState Departure, RunwayInfo Runway, IntendedDeparture? Clearance);

/// <summary>
/// Whether the silently simulated tower may clear a departure for takeoff right now. It waits while:
/// <list type="bullet">
/// <item>anyone else is departing, landing, on, crossing, on short final to or fouling the same physical runway, either end
/// (7110.65 3-9-6.a/b, 3-1-3);</item>
/// <item>anyone else is lining up on either end of it, or has a line-up or takeoff clearance there that it is about to act on;</item>
/// <item>an arrival to that runway is inside the controller-AI crossing gate's final gate
/// (<see cref="RunwayCrossingGate.FinalGateNm"/> or <see cref="RunwayCrossingGate.FinalGateSeconds"/> from the threshold,
/// 7110.65 3-10-3.a);</item>
/// <item>a wake turbulence interval behind any earlier departure from the same runway or a parallel, in either direction,
/// has not run, by the controller-AI takeoff gate's own rules (7110.65 3-9-6, 3-9-7), judged by the departure instruction about to
/// be given; the takeoff to come of one that is not about to make it (still on its way to its runway, or holding short with nothing
/// just taken or pending) is not counted, while a departure it already made is;</item>
/// <item>on a runway that physically crosses the departure runway, someone departing, landing or on it has not yet passed the
/// intersection, or an arrival to it is inside the final gate (7110.65 3-9-8.b). An aircraft holding on the crossing runway
/// only because it exited off another runway onto it (<see cref="RunwayOccupancy.IsOnExitRunway"/>) is not counted.</item>
/// </list>
/// Converging non-intersecting runways are not checked, nor is wake turbulence behind a departure from a crossing runway.
/// </summary>
internal static class SimulatedTowerRunwayGuard
{
    /// <summary>
    /// Why <paramref name="takeoff"/> may not be given at <paramref name="nowSeconds"/>, naming the first aircraft that keeps it
    /// waiting; null when the runway is clear.
    /// </summary>
    /// <param name="takeoff">The departure the simulated tower would clear, its runway and its clearance.</param>
    /// <param name="traffic">Every aircraft in the world.</param>
    /// <param name="layout">The airport's ground layout, for the landing threshold and the hold-short bars; may be null.</param>
    /// <param name="nowSeconds">Scenario-elapsed seconds now, for the wake turbulence interval.</param>
    /// <returns>The reason to wait, or null.</returns>
    public static string? ReasonToWait(TowerTakeoff takeoff, IReadOnlyList<AircraftState> traffic, AirportGroundLayout? layout, double nowSeconds)
    {
        (AircraftState departure, RunwayInfo runway, _) = takeoff;
        List<RunwayInfo> crossingRunways = IntersectingRunways(runway);
        foreach (AircraftState other in traffic)
        {
            if (string.Equals(other.Callsign, departure.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? reason =
                SameRunwayReason(other, runway, layout)
                ?? ClearedForTheRunwayReason(other, runway)
                ?? CrossingRunwaysReason(other, runway, crossingRunways, layout);
            if (reason is not null)
            {
                return reason;
            }
        }

        return WakeReason(takeoff, traffic, layout, nowSeconds);
    }

    /// <summary>Someone on, crossing, landing on, on short final to or fouling the runway, or an arrival to it inside the final gate.</summary>
    private static string? SameRunwayReason(AircraftState other, RunwayInfo runway, AirportGroundLayout? layout)
    {
        RunwayInfo end = RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, runway);
        RunwayUseKind? kind = RunwayOccupancy.Classify(other, end, layout)?.Kind;
        if (
            kind
            is RunwayUseKind.Departing
                or RunwayUseKind.Landing
                or RunwayUseKind.OnSurface
                or RunwayUseKind.Crossing
                or RunwayUseKind.ShortFinal
                or RunwayUseKind.Fouling
        )
        {
            return $"{other.Callsign} {kind} runway {end.Designator}";
        }

        return IsArrivalInsideTheGate(other, runway, layout) ? $"{other.Callsign} inside the final gate for runway {end.Designator}" : null;
    }

    /// <summary>
    /// Someone lining up on either end of the runway, or cleared to line up or take off there, whose takeoff is about to happen
    /// (<see cref="IsTakeoffAboutToHappen"/>): two in one queue must never wait for each other. A clearance just taken at the bar counts too.
    /// </summary>
    private static string? ClearedForTheRunwayReason(AircraftState other, RunwayInfo runway)
    {
        if (!IsTakeoffAboutToHappen(other))
        {
            return null;
        }

        RunwayInfo? end =
            RunwayClearance.ClearedEnd(other, runway) ?? TakeoffClearedEnd(other, runway) ?? RunwayClearance.EndGoingOnFromTheBar(other, runway);
        return end is null ? null : $"{other.Callsign} cleared for runway {end.Designator}";
    }

    /// <summary>The end of the runway <paramref name="other"/> is cleared to take off from and has not begun to; null when neither.</summary>
    private static RunwayInfo? TakeoffClearedEnd(AircraftState other, RunwayInfo runway)
    {
        if (RunwayClearance.IsClearedForTakeoff(other, runway))
        {
            return runway;
        }

        RunwayInfo otherEnd = RunwayClearance.OtherEndOf(runway);
        return RunwayClearance.IsClearedForTakeoff(other, otherEnd) ? otherEnd : null;
    }

    /// <summary>
    /// The first runway crossing <paramref name="runway"/> on which <paramref name="other"/> keeps the departure waiting. An
    /// aircraft on the crossing runway only because it exited off another runway onto it (<see cref="RunwayOccupancy.IsOnExitRunway"/>)
    /// does not restrict a departure off that runway; a lander rolling out on the crossing runway itself still does.
    /// </summary>
    private static string? CrossingRunwaysReason(
        AircraftState other,
        RunwayInfo runway,
        List<RunwayInfo> crossingRunways,
        AirportGroundLayout? layout
    )
    {
        foreach (RunwayInfo pavement in crossingRunways)
        {
            RunwayInfo end = RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, pavement);
            RunwayUseKind? kind = RunwayOccupancy.Classify(other, end, layout)?.Kind;
            bool usingIt =
                (kind is RunwayUseKind.Departing or RunwayUseKind.Landing or RunwayUseKind.OnSurface or RunwayUseKind.ShortFinal)
                && !RunwayOccupancy.IsOnExitRunway(other, end);
            if (usingIt && !HasPassedTheIntersection(other, end, runway))
            {
                return $"{other.Callsign} {kind} runway {end.Designator}, short of runway {runway.Designator}";
            }

            if (IsArrivalInsideTheGate(other, pavement, layout))
            {
                return $"{other.Callsign} inside the final gate for runway {end.Designator}, which crosses runway {runway.Designator}";
            }
        }

        return null;
    }

    /// <summary>The other runways at the airport whose pavement physically crosses <paramref name="runway"/>'s, one end each.</summary>
    private static List<RunwayInfo> IntersectingRunways(RunwayInfo runway)
    {
        var crossing = new List<RunwayInfo>();
        foreach (RunwayInfo candidate in RunwayOccupancy.AirportRunways(runway.AirportId))
        {
            bool alreadyListed = crossing.Exists(r => r.Id.Overlaps(candidate.Id));
            if (
                !alreadyListed
                && !RunwayDepartureSeparation.IsSamePhysicalRunway(candidate, runway)
                && (RunwayDepartureSeparation.TryResolveRunwayRelation(candidate, runway) is { Kind: RunwayRelationKind.Intersecting })
            )
            {
                crossing.Add(candidate);
            }
        }

        return crossing;
    }

    /// <summary>Whether <paramref name="other"/>, moving along <paramref name="end"/>, is past where it crosses <paramref name="runway"/>.</summary>
    private static bool HasPassedTheIntersection(AircraftState other, RunwayInfo end, RunwayInfo runway)
    {
        if (RunwayDepartureSeparation.TryResolveRunwayRelation(end, runway) is not { PrecedingIntersectionFt: { } intersectionFt })
        {
            return false;
        }

        double alongFt =
            GeoMath.AlongTrackDistanceNm(other.Position, new LatLon(end.ThresholdLatitude, end.ThresholdLongitude), end.TrueHeading)
            * GeoMath.FeetPerNm;
        return alongFt > intersectionFt;
    }

    /// <summary>
    /// An airborne arrival assigned to <paramref name="pavement"/>, low enough to be landing, inside the controller-AI crossing
    /// gate's final gate: on final within <see cref="RunwayCrossingGate.FinalGateNm"/>, or on final within
    /// <see cref="RunwayCrossingGate.TimeGateMaxNm"/> and at most <see cref="RunwayCrossingGate.FinalGateSeconds"/> from the
    /// threshold.
    /// </summary>
    private static bool IsArrivalInsideTheGate(AircraftState other, RunwayInfo pavement, AirportGroundLayout? layout)
    {
        bool arrivalToIt = !other.IsOnGround && (other.Phases?.AssignedRunway is { } assigned) && assigned.Id.Overlaps(pavement.Id);
        if (!arrivalToIt || (other.Altitude - pavement.AirportElevationFt > RunwayCrossingGate.FinalGateMaxAglFt))
        {
            return false;
        }

        RunwayInfo end = RunwayOccupancy.AlignedEnd(other.TrueTrack.Degrees, pavement);
        bool insideDistance = RunwayOccupancy.IsOnFinal(other, end, layout, RunwayCrossingGate.FinalGateNm);
        bool insideTime =
            RunwayOccupancy.IsOnFinal(other, end, layout, RunwayCrossingGate.TimeGateMaxNm)
            && (RunwayOccupancy.SecondsToLandingThreshold(other, end, layout) is > 0 and <= RunwayCrossingGate.FinalGateSeconds);
        return insideDistance || insideTime;
    }

    /// <summary>
    /// The wake turbulence interval the controller-AI takeoff gate would still make the departure wait: behind every earlier
    /// departure from the runway or a parallel, in either direction (<see cref="WakeOwed.Behind"/>). Of several, the one that ends last is
    /// named.
    /// </summary>
    private static string? WakeReason(TowerTakeoff takeoff, IReadOnlyList<AircraftState> traffic, AirportGroundLayout? layout, double nowSeconds)
    {
        (AircraftState departure, RunwayInfo runway, IntendedDeparture? clearance) = takeoff;
        // The wake tests read neither the wind nor the clearance lag.
        var inputs = new GateInputs
        {
            Runway = runway,
            Layout = layout,
            Aircraft = traffic,
            AirportRunways = RunwayOccupancy.AirportRunways(runway.AirportId),
            NowSeconds = nowSeconds,
            LagSeconds = 0,
            Wind = null,
            Intended = clearance,
        };
        var judged = JudgedDeparture.Of(departure, inputs);
        IEnumerable<LeaderWake> leaders = traffic
            .Where(other => !string.Equals(other.Callsign, departure.Callsign, StringComparison.OrdinalIgnoreCase))
            .Select(other => WakeOwedBy(other, judged));
        GateBlock? longest = WakeOwed.Behind(leaders, nowSeconds);
        if (longest is null)
        {
            return null;
        }

        string left = (longest.OpensAtSeconds is { } opensAt) ? $"{opensAt - nowSeconds:0} s left" : "not yet timed";
        return $"wake interval behind {longest.AircraftId}, {left} (7110.65 {longest.Rule})";
    }

    /// <summary>
    /// What the wake rules read of <paramref name="other"/>: of one whose takeoff is not about to happen
    /// (<see cref="IsTakeoffAboutToHappen"/>), the departure it made and not the takeoff to come.
    /// </summary>
    private static LeaderWake WakeOwedBy(AircraftState other, JudgedDeparture judged)
    {
        LeaderWake wake = LeaderRows.WakeOf(other, judged);
        return IsTakeoffAboutToHappen(other) ? wake : wake with { Awaited = null, AwaitedFromOtherEnd = null };
    }

    /// <summary>
    /// By the phase alone: not while taxiing or crossing; holding short, at whichever bar, only with a line-up or takeoff clearance just
    /// taken there or waiting out the pilot's reaction delay, never by one merely stored on a hold nothing has satisfied; in any other
    /// phase it may be.
    /// </summary>
    private static bool IsTakeoffAboutToHappen(AircraftState other) =>
        other.Phases?.CurrentPhase switch
        {
            TaxiingPhase or CrossingRunwayPhase => false,
            HoldingShortPhase => RunwayClearance.IsGoingOnFromTheBar(other) || RunwayClearance.HasPendingEntry(other),
            _ => true,
        };
}
