using Yaat.ControllerAi.Coordination;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// The departures off one runway end that are still short of a borrowed stretch: a takeoff, and from the threshold or the touchdown on a low
/// approach, a go-around and an option (7110.65 3-8-2). An aircraft is known by the use it made of the runway
/// (<see cref="AircraftState.LastRunwayUse"/>) and by where it is, whatever its phase, since a heading or an altitude given in the climb ends
/// the phases. One with no recorded use is known by its phase, and live traffic, which has neither, by its motion.
/// <para>
/// Nothing records that a departure has been past the stretch. It is read off the trail of the last fifty seconds
/// (<see cref="AircraftState.PositionHistory"/>), so an aircraft that comes back short of the stretch on a longer way round, heading for it
/// again, counts once more. That can only keep the stretch closed, and ends when it is past or its use is
/// <see cref="LastRunwayUse.LongestWakeSeconds"/> old.
/// </para>
/// </summary>
/// <param name="runway">The runway, oriented to the end departed from.</param>
/// <param name="pastFt">Feet along the runway from that end to the farthest node of the stretch.</param>
/// <param name="layout">The airport's ground layout.</param>
/// <param name="nowSeconds">The time.</param>
internal sealed class StretchDepartures(RunwayInfo runway, double pastFt, AirportGroundLayout layout, double nowSeconds)
{
    /// <summary>A departure that has turned this far off its runway's heading no longer flies toward the stretch.</summary>
    private const double FliesAwayDeg = 90.0;

    /// <summary>
    /// How far back along the runway from one sample of the trail to the next an aircraft has turned round: a helicopter drifting in the
    /// hover stays well under it, and the slowest aeroplane flies over twice as far. A judgement, taken from no reference.
    /// </summary>
    private const double FlownBackFt = 200.0;

    /// <summary>What the aircraft does as a departure short of the stretch.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <returns>Null when it is no such departure.</returns>
    public StretchBlockCause? CauseOf(AircraftState aircraft)
    {
        if (RunwayClearance.IsClearedForTakeoff(aircraft, runway))
        {
            return StretchBlockCause.ClearedForTakeoff;
        }

        if (aircraft.IsOnGround)
        {
            return IsRolling(aircraft) ? StretchBlockCause.Rolling : null;
        }

        return (IsShortOfTheStretch(aircraft) && IsDepartingInTheAir(aircraft)) ? StretchBlockCause.AirborneShort : null;
    }

    /// <summary>On its takeoff roll, or rolling on after the touchdown of an option. A rejected takeoff departs no more.</summary>
    private bool IsRolling(AircraftState aircraft)
    {
        if (aircraft.Phases is null)
        {
            return (RunwayOccupancy.Classify(aircraft, runway, layout)?.Kind == RunwayUseKind.Departing)
                && runway.IsActiveEnd(RunwayOccupancy.AlignedEnd(aircraft.TrueHeading.Degrees, runway).Designator);
        }

        return (aircraft.LastRunwayUse is { AirborneAtSeconds: null } use)
            && IsOfThisEnd(use.AirportId, use.Designator)
            && (aircraft.Phases.CurrentPhase is not RejectedTakeoffPhase);
    }

    /// <summary>Between the threshold and the stretch, its tail not past it, and flying toward it or hovering.</summary>
    private bool IsShortOfTheStretch(AircraftState aircraft)
    {
        double alongFt = GateTraffic.AlongFt(aircraft.Position, runway);
        bool fliesAway = !GroundFrame.IsHoldingItsPlace(aircraft) && (aircraft.TrueTrack.AbsAngleTo(runway.TrueHeading) >= FliesAwayDeg);
        return (alongFt >= 0.0) && (alongFt - HalfLengthFt(aircraft) <= pastFt) && !fliesAway;
    }

    private bool IsDepartingInTheAir(AircraftState aircraft)
    {
        if (aircraft.Phases?.CurrentPhase is LandingPhase or HelicopterLandingPhase or FinalApproachPhase)
        {
            return false;
        }

        if (aircraft.LastRunwayUse is { } use)
        {
            return IsStillDepartingBy(use, aircraft);
        }

        return (aircraft.Phases is null)
            ? IsClimbingOut(aircraft)
            : (aircraft.Phases.CurrentPhase is TakeoffPhase or InitialClimbPhase or DepartureProcedurePhase)
                && (RunwaySpawnCall.RunwayOf(aircraft) is { } departed)
                && GateTraffic.IsSameEnd(departed, runway);
    }

    private bool IsStillDepartingBy(LastRunwayUse use, AircraftState aircraft) =>
        (use is { ToCome: null, AirborneAtSeconds: { } airborneAt })
        && IsOfThisEnd(use.AirportId, use.Designator)
        && (nowSeconds - airborneAt <= LastRunwayUse.LongestWakeSeconds)
        && !HasBeenPast(aircraft, airborneAt);

    /// <summary>
    /// Whether the trail shows the aircraft past the stretch, or flying back along the runway, since it got airborne. Samples that may be
    /// older than that are left out: the aircraft may have taxied there.
    /// </summary>
    private bool HasBeenPast(AircraftState aircraft, double airborneAtSeconds)
    {
        int sinceAirborne = (int)((nowSeconds - airborneAtSeconds) / AircraftState.PositionHistorySampleSeconds);
        double beforeFt = double.NegativeInfinity;
        foreach ((double lat, double lon) in aircraft.PositionHistory.TakeLast(sinceAirborne))
        {
            double alongFt = GateTraffic.AlongFt(new LatLon(lat, lon), runway);
            if ((alongFt - HalfLengthFt(aircraft) > pastFt) || (beforeFt - alongFt > FlownBackFt))
            {
                return true;
            }

            beforeFt = alongFt;
        }

        return false;
    }

    /// <summary>
    /// Whether an aircraft with no phases and no recorded use climbs out off this end: seen to roll from it, or else low over the pavement
    /// and climbing.
    /// </summary>
    private bool IsClimbingOut(AircraftState aircraft)
    {
        if (aircraft.LiveTraffic is { DepartedOnRunway: true, LatchedRunwayAirport: { } airport, LatchedRunwayDesignator: { } end })
        {
            return IsOfThisEnd(airport, end);
        }

        return (aircraft.VerticalSpeed > RunwayOccupancy.NotClimbingMaxFpm)
            && (aircraft.Altitude - runway.ElevationFt <= RunwayCrossingGate.OverRunwayMaxAglFt)
            && RunwayOccupancy.IsWithinPavement(aircraft.Position, runway);
    }

    private bool IsOfThisEnd(string airportId, string designator) =>
        NavigationDatabase.AirportIdsMatch(airportId, runway.AirportId) && runway.IsActiveEnd(designator);

    private static double HalfLengthFt(AircraftState aircraft) => AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0;
}
