using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>What the tower gates read off one aircraft: the runway it uses and from which end.</summary>
internal static class GateTraffic
{
    /// <summary>Track difference from the runway heading at which a departure has turned to avert any conflict (7110.65 3-9-6.a).</summary>
    public const double TurnedAwayDeg = 30;

    /// <summary>The longest wake turbulence interval there is (7110.65 3-9-6.j.1, 3-9-7.a.3(a)).</summary>
    private const double LongestWakeSeconds = 240;

    /// <summary>Whether two runways are the same pavement, either end.</summary>
    public static bool IsSamePavement(RunwayInfo a, RunwayInfo b) =>
        NavigationDatabase.AirportIdsMatch(a.AirportId, b.AirportId) && a.Id.Overlaps(b.Id);

    /// <summary>Whether two runways are the same end of the same pavement.</summary>
    public static bool IsSameEnd(RunwayInfo a, RunwayInfo b) => IsSamePavement(a, b) && a.IsActiveEnd(b.Designator);

    /// <summary>
    /// The runway the aircraft operates on now, oriented to the end it uses: a departure's takeoff runway until its initial climb
    /// ends, the runway a low approach, go-around or option keeps (<see cref="KeptRunway"/>), otherwise the runway its current phase
    /// runs on. Null when its phases name none.
    /// </summary>
    public static RunwayInfo? NamedRunway(AircraftState aircraft, GateInputs inputs) =>
        (aircraft.Phases?.CurrentPhase is InitialClimbPhase)
            ? RunwaySpawnCall.RunwayOf(aircraft)
            : KeptRunway(aircraft, inputs) ?? aircraft.Phases?.CurrentPhaseRunway;

    /// <summary>
    /// The runway a low approach or go-around flies over, or a touch-and-go or stop-and-go touched down on, which a clearance for
    /// another runway does not change until the phase ends. Null in any other phase.
    /// </summary>
    public static RunwayInfo? KeptRunway(AircraftState aircraft, GateInputs inputs) =>
        aircraft.Phases?.CurrentPhase switch
        {
            LowApproachPhase pass => pass.OverRunway,
            GoAroundPhase goAround => goAround.OverRunway,
            TouchAndGoPhase or StopAndGoPhase when aircraft.LastRunwayUse is { } use => RecordedRunway(use, inputs),
            _ => null,
        };

    /// <summary>
    /// The end of <paramref name="pavement"/> the aircraft uses: the end it is cleared onto, the end it is still departing over, the
    /// end its phases name, or, for an aircraft with none of these, the end it points or tracks along. Null for an aircraft on another
    /// runway.
    /// </summary>
    public static RunwayInfo? EndInUse(AircraftState aircraft, RunwayInfo pavement, GateInputs inputs)
    {
        if (RunwayClearance.ClearedEnd(aircraft, pavement) is { } cleared)
        {
            return cleared;
        }

        if ((DepartedRunway(aircraft, inputs) ?? NamedRunway(aircraft, inputs)) is { } own)
        {
            return IsSamePavement(own, pavement) ? own : null;
        }

        return RunwayOccupancy.AlignedEnd((aircraft.IsOnGround ? aircraft.TrueHeading : aircraft.TrueTrack).Degrees, pavement);
    }

    /// <summary>
    /// Airborne along <paramref name="runway"/>'s length and still a departure on it: a takeoff, a low approach or a go-around that has
    /// neither crossed the runway end nor turned away. One with a recorded use is judged by it alone (<see cref="DepartedRunway"/>).
    /// One without must be low, and when its phases name no runway also climbing over the pavement itself, so that traffic off a close
    /// parallel is not taken for it.
    /// </summary>
    public static bool IsDepartingOver(AircraftState aircraft, RunwayInfo runway, GateInputs inputs)
    {
        if (aircraft.LastRunwayUse is not null)
        {
            return (DepartedRunway(aircraft, inputs) is { } departed) && IsSameEnd(departed, runway);
        }

        if (!IsAirborneAlong(aircraft, runway) || (aircraft.Altitude - runway.ElevationFt > RunwayCrossingGate.OverRunwayMaxAglFt))
        {
            return false;
        }

        if (NamedRunway(aircraft, inputs) is { } named)
        {
            return IsSameEnd(named, runway);
        }

        return (aircraft.VerticalSpeed > RunwayOccupancy.NotClimbingMaxFpm) && RunwayOccupancy.IsWithinPavement(aircraft.Position, runway);
    }

    /// <summary>
    /// The runway the aircraft's recorded use names (7110.65 3-8-2), while the aircraft is still departing over it: at any height,
    /// climbing or level, over the pavement or beside it, until it is past the runway end or has turned away. Null for a use older than
    /// <see cref="LongestWakeSeconds"/>, after which an aircraft along the runway is there on another task.
    /// </summary>
    private static RunwayInfo? DepartedRunway(AircraftState aircraft, GateInputs inputs)
    {
        if (
            (aircraft.LastRunwayUse is not { AirborneAtSeconds: { } airborneAt } use)
            || (inputs.NowSeconds - airborneAt > LongestWakeSeconds)
            || (RecordedRunway(use, inputs) is not { } runway)
        )
        {
            return null;
        }

        return IsAirborneAlong(aircraft, runway) ? runway : null;
    }

    /// <summary>Airborne between the ends of <paramref name="runway"/> along its heading, neither landing nor on final.</summary>
    private static bool IsAirborneAlong(AircraftState aircraft, RunwayInfo runway)
    {
        bool landing = aircraft.Phases?.CurrentPhase is LandingPhase or HelicopterLandingPhase or FinalApproachPhase;
        if (aircraft.IsOnGround || landing || HasTurnedAway(aircraft, runway))
        {
            return false;
        }

        double alongFt = AlongFt(aircraft.Position, runway);
        return (alongFt >= 0) && (alongFt <= runway.PavementLengthFt);
    }

    /// <summary>Whether an airborne aircraft's track has left the runway heading by <see cref="TurnedAwayDeg"/> or more.</summary>
    public static bool HasTurnedAway(AircraftState aircraft, RunwayInfo runway) =>
        !aircraft.IsOnGround && (aircraft.TrueTrack.AbsAngleTo(runway.TrueHeading) >= TurnedAwayDeg);

    /// <summary>
    /// The steady headwind on the runway in use in knots, negative for a tailwind; none in still air or when the wind's direction is
    /// variable. The runway's magnetic heading is taken with <paramref name="aircraft"/>'s declination.
    /// </summary>
    public static double HeadwindKts(AircraftState aircraft, GateInputs inputs) =>
        (inputs.Wind is { Variable: false } wind) ? wind.HeadwindOn(inputs.Runway.TrueHeading.ToMagnetic(aircraft.Declination).Degrees) : 0;

    /// <summary>Feet from <paramref name="runway"/>'s pavement end in use to <paramref name="position"/>, along the runway.</summary>
    public static double AlongFt(LatLon position, RunwayInfo runway) =>
        GeoMath.AlongTrackDistanceNm(position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading)
        * GeoMath.FeetPerNm;

    /// <summary>The point <paramref name="feet"/> down <paramref name="runway"/> from its pavement end in use.</summary>
    public static LatLon PointAlong(RunwayInfo runway, double feet) =>
        GeoMath.ProjectPoint(new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude), runway.TrueHeading, feet / GeoMath.FeetPerNm);

    /// <summary>
    /// The runway <paramref name="use"/> names, oriented to the end used; null when it is not one of the airport the gate is for.
    /// </summary>
    public static RunwayInfo? RecordedRunway(LastRunwayUse use, GateInputs inputs)
    {
        if (!NavigationDatabase.AirportIdsMatch(use.AirportId, inputs.Runway.AirportId))
        {
            return null;
        }

        return inputs
            .AirportRunways.Prepend(inputs.Runway)
            .FirstOrDefault(runway =>
                string.Equals(runway.Id.End1, use.Designator, StringComparison.OrdinalIgnoreCase)
                || string.Equals(runway.Id.End2, use.Designator, StringComparison.OrdinalIgnoreCase)
            )
            ?.ForApproach(use.Designator);
    }
}
