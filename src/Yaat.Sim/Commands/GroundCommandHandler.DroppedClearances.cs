using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Commands;

/// <summary>
/// Naming the stored clearances a new clearance, push or warp drops with the phase list it replaces.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// The note for a push or a warp, which assigns no runway: every stored takeoff, line-up or landing clearance it drops, read
    /// before the phase list is replaced.
    /// </summary>
    /// <param name="aircraft">The aircraft, before the move is installed.</param>
    /// <returns>The note, or null when nothing is dropped.</returns>
    internal static string? DroppedClearancesForTug(AircraftState aircraft) =>
        DroppedClearancesNote(aircraft, null, CaptureDepartureRunwayAssignment(aircraft), includeDeparture: true);

    /// <summary>
    /// The note naming each stored clearance a fresh phase list drops, read before the reset: the takeoff or line-up clearance first,
    /// then the landing clearance, each with the runway it names — <c>(dropped: takeoff clearance for 28R; landing clearance for
    /// 28R)</c>. The takeoff or line-up clearance is left out when <paramref name="includeDeparture"/> is false, and when
    /// <paramref name="assignedRunway"/> changes the departure runway with no departure clearance read: the runway-change warning
    /// then says the takeoff clearance is void (<see cref="WarnIfDepartureRunwayChanged"/>). Null when nothing is dropped.
    /// </summary>
    /// <param name="aircraft">The aircraft, before its phase list is replaced.</param>
    /// <param name="assignedRunway">The runway the new clearance assigns, or null when it assigns none.</param>
    /// <param name="prior">The assignment captured before the reset, which the runway-change warning reads too.</param>
    /// <param name="includeDeparture">Whether a stored takeoff or line-up clearance is named.</param>
    private static string? DroppedClearancesNote(
        AircraftState aircraft,
        RunwayInfo? assignedRunway,
        DepartureRunwayAssignment prior,
        bool includeDeparture
    )
    {
        List<string> dropped = [];
        if (includeDeparture && (DroppedDepartureClearance(aircraft, assignedRunway, prior) is { } departure))
        {
            dropped.Add(departure);
        }

        if ((aircraft.Phases is { LandingClearance: not null } phases) && !HasLandedOnItsClearance(phases))
        {
            dropped.Add(ClearanceForRunway("landing clearance", phases.ClearedRunwayId));
        }

        return (dropped.Count == 0) ? null : $"(dropped: {string.Join("; ", dropped)})";
    }

    /// <summary>
    /// The aircraft has landed on the landing clearance it still carries, which the landing consumed, so a new clearance does not drop
    /// it: its phase list has run a <see cref="LandingPhase"/> or is running one — the rollout, and the taxi to the parallel's hold
    /// short <see cref="RunwayExitPhase"/> appends to the landing's own list — or it is exiting the runway or holding after the exit on
    /// a list of its own, or on a follow's list, a hold short that protects no runway included. A landing phase still ahead of the
    /// current one (an approach) does not count.
    /// </summary>
    private static bool HasLandedOnItsClearance(PhaseList phases)
    {
        int landing = phases.Phases.FindIndex(phase => phase is LandingPhase);
        if (landing >= 0)
        {
            return (landing <= phases.CurrentIndex) || (phases.CurrentPhase is RunwayExitPhase or HoldingAfterExitPhase);
        }

        // A FOLLOWG replaces the landing's phase list, so a follow, or the hold it ends in, carries no landing phase to show for it.
        return phases.CurrentPhase
            is RunwayExitPhase
                or HoldingAfterExitPhase
                or FollowingPhase
                or HoldingInPositionPhase
                or HoldingShortPhase { ProtectsARunway: false };
    }

    /// <summary>
    /// The stored takeoff or line-up clearance a fresh phase list drops, as the note names it, or null when there is none or the
    /// runway-change warning already voids it: <paramref name="assignedRunway"/> is not the departure runway it was issued for, and no
    /// departure clearance was read (<paramref name="prior"/>), so the warning names the takeoff clearance.
    /// </summary>
    private static string? DroppedDepartureClearance(AircraftState aircraft, RunwayInfo? assignedRunway, DepartureRunwayAssignment prior)
    {
        if (aircraft.Phases?.DepartureClearance is not { } clearance)
        {
            return null;
        }

        string? briefed = aircraft.Procedure.DepartureRunway;
        if (
            !prior.DepartureClearanceRead
            && (briefed is { Length: > 0 })
            && (assignedRunway is not null)
            && !RunwayIdentifier
                .NormalizeDesignator(briefed)
                .Equals(RunwayIdentifier.NormalizeDesignator(assignedRunway.Designator), StringComparison.OrdinalIgnoreCase)
        )
        {
            return null;
        }

        string kind = (clearance.Type == ClearanceType.LineUpAndWait) ? "line up and wait clearance" : "takeoff clearance";
        return ClearanceForRunway(kind, (briefed is { Length: > 0 }) ? briefed : aircraft.Phases.AssignedRunway?.Designator);
    }
}
