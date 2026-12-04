using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Phases.Approach;

/// <summary>
/// An altitude the controller assigns (CM, DM or a forced altitude) to an aircraft flying an instrument approach. Outside the
/// final approach fix the approach is kept and the altitude is "maintain until established" (AIM 5-4-7.f): it is held in place
/// of the published altitudes until glideslope capture on the final, or until approach navigation sequences its next fix, and
/// then released so the published altitudes resume (<see cref="ApproachClearance.AltitudeHeldUntilEstablished"/>). Inside the
/// final approach fix the instruction cancels the approach. A controller's crossing at or before the final approach fix,
/// given with a direct kept on the final outside it, is held the same way until the final approach fix
/// (<see cref="HoldAssignedAltitude"/>).
/// </summary>
internal static class ApproachAltitudeHold
{
    private static readonly ILogger Log = SimLog.CreateLogger("ApproachAltitudeHold");

    /// <summary>
    /// The legs of an instrument approach before the landing: the intercept, the approach's fixes, a procedure turn, a
    /// hold-in-lieu of one and the final. The published missed approach (its fixes and its hold, which is not a hold-in-lieu)
    /// is flown away from the runway and is not one.
    /// </summary>
    internal static bool IsApproachPhase(Phase phase) =>
        phase
            is InterceptCoursePhase
                or ApproachNavigationPhase { IsMissedApproach: false }
                or ProcedureTurnPhase
                or HoldingPatternPhase { IsHoldInLieu: true }
                or FinalApproachPhase;

    /// <summary>
    /// True when the aircraft is outside the published final approach fix of its assigned runway
    /// (<see cref="FinalApproachFix.IsInsidePublishedFaf"/> false). With no assigned runway there is nothing to measure from:
    /// false, treated as inside.
    /// </summary>
    internal static bool IsOutsideFaf(AircraftState aircraft, AirportGroundLayout? layout)
    {
        if (aircraft.Phases?.AssignedRunway is not { } runway)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("{Callsign}: no assigned runway to measure the final approach fix from; treated as inside", aircraft.Callsign);
            }
            return false;
        }

        return !FinalApproachFix.IsInsidePublishedFaf(aircraft, runway, layout);
    }

    /// <summary>
    /// After a controller's altitude has been assigned: holds it until established when the aircraft is on an approach leg
    /// outside the final approach fix with its approach clearance still in force.
    /// </summary>
    internal static void HoldIfOutsideFaf(AircraftState aircraft, AirportGroundLayout? layout)
    {
        if ((aircraft.Phases is not { ActiveApproach: { } clearance, CurrentPhase: { } phase }) || !IsApproachPhase(phase))
        {
            return;
        }

        if (!IsOutsideFaf(aircraft, layout))
        {
            return;
        }

        clearance.AltitudeHeldUntilEstablished = true;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign}: {Altitude} held until established on {Phase}",
                aircraft.Callsign,
                aircraft.Targets.AssignedAltitude,
                phase.Name
            );
        }
    }

    /// <summary>True while a controller's altitude is held until established.</summary>
    internal static bool IsHeld(AircraftState aircraft) => aircraft.Phases?.ActiveApproach is { AltitudeHeldUntilEstablished: true };

    /// <summary>Established: the held altitude is released and the published altitudes resume.</summary>
    internal static void Release(AircraftState aircraft, string reason)
    {
        if (aircraft.Phases?.ActiveApproach is not { AltitudeHeldUntilEstablished: true } clearance)
        {
            return;
        }

        clearance.AltitudeHeldUntilEstablished = false;
        aircraft.Targets.AssignedAltitude = null;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("{Callsign}: held altitude released ({Reason}); published altitudes resume", aircraft.Callsign, reason);
        }
    }

    /// <summary>
    /// A leg with no published altitude into its fix holds the present altitude, rounded down to the hundred (AIM 5-4-7.f): a
    /// direct past the approach's fixes, or a procedure turn whose phase comes first in its list. The hold runs through the
    /// approach clearance, and the next fix sequenced or the turn's own fix releases it. Nothing is held when an altitude is
    /// assigned: that one stands as it is. The held altitude is the target too, so no target left from before flies the
    /// aircraft.
    /// </summary>
    internal static void HoldPresentAltitude(AircraftState aircraft)
    {
        if ((aircraft.Targets.AssignedAltitude is not null) || (aircraft.Phases?.ActiveApproach is not { } clearance))
        {
            return;
        }

        double held = Math.Floor(aircraft.Altitude / 100) * 100;
        aircraft.Targets.AssignedAltitude = held;
        aircraft.Targets.TargetAltitude = held;
        clearance.AltitudeHeldUntilEstablished = true;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[ApproachAltitudeHold] {Callsign}: {Altitude} held until the fix", aircraft.Callsign, held);
        }
    }

    /// <summary>
    /// Holds <paramref name="altitudeFt"/> until established, as the assigned altitude and the target (AIM 5-4-7.f): a
    /// controller's crossing on the final outside the final approach fix, flown and held there until glideslope capture or
    /// the final approach fix releases it (<see cref="Release"/>). Nothing without an approach clearance.
    /// </summary>
    internal static void HoldAssignedAltitude(AircraftState aircraft, double altitudeFt)
    {
        if (aircraft.Phases?.ActiveApproach is not { } clearance)
        {
            return;
        }

        aircraft.Targets.AssignedAltitude = altitudeFt;
        aircraft.Targets.TargetAltitude = altitudeFt;
        clearance.AltitudeHeldUntilEstablished = true;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[ApproachAltitudeHold] {Callsign}: {Altitude} held until established", aircraft.Callsign, altitudeFt);
        }
    }

    /// <summary>
    /// A procedure turn whose phase comes first has no published leg into its fix, so the altitude is held until the turn's
    /// fix (AIM 5-4-7.f), which releases it: an altitude already assigned (a crossing altitude given with the clearance, or
    /// the controller's earlier one) is kept and held, as the target; with none, the present altitude
    /// (<see cref="HoldPresentAltitude"/>).
    /// </summary>
    internal static void HoldUntilTurnFix(AircraftState aircraft)
    {
        if (aircraft.Targets.AssignedAltitude is not { } assigned)
        {
            HoldPresentAltitude(aircraft);
            return;
        }

        if (aircraft.Phases?.ActiveApproach is not { } clearance)
        {
            return;
        }

        aircraft.Targets.TargetAltitude = assigned;
        clearance.AltitudeHeldUntilEstablished = true;
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("[ApproachAltitudeHold] {Callsign}: {Altitude} held until the turn fix", aircraft.Callsign, assigned);
        }
    }
}
