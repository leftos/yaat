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
            Log.NoAssignedRunwayToMeasureThe(aircraft.Callsign);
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
            Log.HeldUntilEstablishedOn(aircraft.Callsign, aircraft.Targets.AssignedAltitude, phase.Name);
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
        Log.HeldAltitudeReleasedPublishedAltitudesResume(aircraft.Callsign, reason);
    }

    /// <summary>
    /// A leg with no published altitude into its fix and no altitude assigned holds the present altitude, rounded down to the
    /// hundred (AIM 5-4-7.f): <see cref="HoldAssignedOrPresentAltitude"/>'s fallback. The hold runs through the approach
    /// clearance, and the next fix sequenced or the turn's own fix releases it. The held altitude is the target too, so no
    /// target left from before flies the aircraft.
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
        Log.ApproachAltitudeHoldHeldUntilTheFix(aircraft.Callsign, held);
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
        Log.ApproachAltitudeHoldHeldUntilEstablished(aircraft.Callsign, altitudeFt);
    }

    /// <summary>
    /// How far below the assigned altitude the aircraft may sit and that altitude still govern the leg: the hundred-foot
    /// rounding of the altitude an aircraft flies, so a level-off at the assignment counts as being at it.
    /// </summary>
    private const double AssignedGovernsFt = 100.0;

    /// <summary>
    /// A leg that leaves the published path holds the altitude to its fix (AIM 5-4-7.f): a direct past the approach's fixes, a
    /// rebuilt chain, the start of a lead-in that flies no published segment, and a procedure turn whose phase comes first. An
    /// assigned altitude still governing the leg (<see cref="AssignedStillGoverns"/>) is held as the target, so the aircraft
    /// climbs to it or descends to it and levels there, as a held maintain does; with none, or with one the aircraft has
    /// already descended past by the published altitudes, the present altitude (<see cref="HoldPresentAltitude"/>). The next
    /// fix sequenced, or the turn's own fix, releases it.
    /// </summary>
    internal static void HoldAssignedOrPresentAltitude(AircraftState aircraft)
    {
        if (aircraft.Targets.AssignedAltitude is not { } assigned)
        {
            HoldPresentAltitude(aircraft);
            return;
        }

        if (!AssignedStillGoverns(aircraft, assigned))
        {
            aircraft.Targets.AssignedAltitude = null;
            HoldPresentAltitude(aircraft);
            return;
        }

        if (aircraft.Phases?.ActiveApproach is not { } clearance)
        {
            return;
        }

        aircraft.Targets.TargetAltitude = assigned;
        clearance.AltitudeHeldUntilEstablished = true;
        Log.ApproachAltitudeHoldHeldUntilTheFix(aircraft.Callsign, assigned);
    }

    /// <summary>
    /// True while the assigned altitude still governs the leg: the target set before the direct is that altitude, a climb or a
    /// descent under way to it, or the aircraft is at it within the hundred-foot rounding. An aircraft established and
    /// descended by the published altitudes below an altitude it has left behind is flown by the published altitudes
    /// (AIM 5-4-7.f), and holds its present altitude instead.
    /// </summary>
    private static bool AssignedStillGoverns(AircraftState aircraft, double assigned) =>
        (aircraft.Targets.TargetAltitude == assigned) || (aircraft.Altitude >= assigned - AssignedGovernsFt);
}

internal static partial class ApproachAltitudeHoldLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: no assigned runway to measure the final approach fix from; treated as inside")]
    internal static partial void NoAssignedRunwayToMeasureThe(this ILogger logger, string callsign);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: {Altitude} held until established on {Phase}")]
    internal static partial void HeldUntilEstablishedOn(this ILogger logger, string callsign, double? altitude, string phase);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: held altitude released ({Reason}); published altitudes resume")]
    internal static partial void HeldAltitudeReleasedPublishedAltitudesResume(this ILogger logger, string callsign, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachAltitudeHold] {Callsign}: {Altitude} held until the fix")]
    internal static partial void ApproachAltitudeHoldHeldUntilTheFix(this ILogger logger, string callsign, double altitude);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[ApproachAltitudeHold] {Callsign}: {Altitude} held until established")]
    internal static partial void ApproachAltitudeHoldHeldUntilEstablished(this ILogger logger, string callsign, double altitude);
}
