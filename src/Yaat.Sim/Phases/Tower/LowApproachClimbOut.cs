using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// The climb-out IFR traffic flies after a low approach off an instrument approach (7110.65 4-8-12): the airport sidecar's
/// heading and altitude for the runway, else runway heading and <see cref="DefaultAglFt"/> above the field, flown by an
/// <see cref="InitialClimbPhase"/>.
/// </summary>
internal static class LowApproachClimbOut
{
    /// <summary>The height above the field climbed to when the sidecar gives no climb-out.</summary>
    private const double DefaultAglFt = 2000.0;

    /// <summary>
    /// Whether <paramref name="phase"/> is a low approach that ends in the climb-out, not in another circuit: the aircraft is IFR
    /// and its tower plan transfers it, whatever pattern direction is stored. The one answer for the phase runner, the pattern
    /// modifiers that wait for the next circuit, and the status text.
    /// </summary>
    public static bool Follows(AircraftState aircraft, Phase phase) =>
        (phase is LowApproachPhase) && !aircraft.FlightPlan.IsVfr && (aircraft.TowerPlan is { AfterRunway: AfterRunway.Transfer });

    /// <summary>
    /// Appends the climb-out when <paramref name="completed"/> ends in one (<see cref="Follows"/>), ends the landing and approach
    /// clearances flown, and drops the modifiers queued for the next circuit, which will not be flown; one queued for a
    /// pattern entry still to come stays. The caller starts it.
    /// </summary>
    /// <returns>False, and nothing changes, for any other phase, plan or aircraft, or with no runway assigned.</returns>
    public static bool TryAppend(PhaseContext ctx, PhaseList phases, Phase completed)
    {
        AircraftState aircraft = ctx.Aircraft;
        if ((phases.AssignedRunway is not { } runway) || !Follows(aircraft, completed))
        {
            return false;
        }

        DropAltitudesBeforeTheClimbOut(aircraft);
        aircraft.Pattern.ExtendNextUpwind = false;
        if (aircraft.Pattern.PendingEntryModifier is { ForNextCircuit: true })
        {
            aircraft.Pattern.PendingEntryModifier = null;
        }

        phases.Phases.Add(Build(aircraft, runway));
        phases.TrafficDirection = null;
        phases.LandingClearance = null;
        phases.ClearedRunwayId = null;
        phases.ActiveApproach = null;
        ctx.Targets.TargetTrueHeading = runway.TrueHeading;
        return true;
    }

    /// <summary>
    /// An altitude, altitude limit or via clearance from before the low approach is none for the climb-out, whose altitude is the
    /// most recent one (AIM 4-4-10.g): left set, it would level the climb short of it.
    /// </summary>
    private static void DropAltitudesBeforeTheClimbOut(AircraftState aircraft)
    {
        ApproachAltitudeHold.Release(aircraft, "low approach climb-out");
        FlightCommandHandler.CancelViaClearances(aircraft);
        aircraft.Targets.AssignedAltitude = null;
        aircraft.Targets.AltitudeFloor = null;
        aircraft.Targets.AltitudeCeiling = null;
    }

    private static InitialClimbPhase Build(AircraftState aircraft, RunwayInfo runway)
    {
        ClimbOutInstruction? sop = NavigationDatabase.Instance.AirportSidecars.GetClimbOut(runway.AirportId, runway.Designator);
        return new InitialClimbPhase
        {
            Departure =
                (sop?.HeadingMagnetic is { } heading) ? new FlyHeadingDeparture(new MagneticHeading(heading), null) : new RunwayHeadingDeparture(),
            AssignedAltitude = sop?.AltitudeFt ?? DefaultAltitudeFt(runway.AirportElevationFt),
            IsVfr = false,
            CruiseAltitude = aircraft.FiledCruiseAltitudeFt ?? 0,
        };
    }

    /// <summary>The default climb-out altitude, feet MSL, rounded up to the next hundred.</summary>
    private static int DefaultAltitudeFt(double fieldElevationFt) => (int)Math.Ceiling((fieldElevationFt + DefaultAglFt) / 100.0) * 100;
}
