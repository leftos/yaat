using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>
/// The line-up and takeoff clearances an aircraft on the ground holds, and the runway each is for. A clearance counts from the
/// moment it is issued, before the pilot reacts to it. A bare one is for the assigned runway, or with none assigned for the runway of
/// the hold short the aircraft stands at.
/// </summary>
internal static class RunwayClearance
{
    /// <summary>
    /// Whether the aircraft is lined up on <paramref name="runway"/>'s end and not rolling, or cleared to line up or take off there:
    /// lining up, lined up, its pilot having declined a clearance there or not (<see cref="RejectedTakeoff.AwaitsAnotherClearance"/>), holding a
    /// clearance stored while it taxis, or inside the reaction delay of one just issued.
    /// </summary>
    public static bool IsLiningUp(AircraftState aircraft, RunwayInfo runway)
    {
        if (!aircraft.IsOnGround)
        {
            return false;
        }

        return aircraft.Phases?.CurrentPhase switch
        {
            LineUpPhase or LinedUpAndWaitingPhase => IsBareClearanceFor(aircraft, runway),
            HoldingInPositionPhase when RejectedTakeoff.AwaitsAnotherClearance(aircraft) => IsBareClearanceFor(aircraft, runway),
            TakeoffPhase => false,
            _ => HoldsStored(aircraft, runway, takeoffOnly: false) || HasPending(aircraft, runway, takeoffOnly: false),
        };
    }

    /// <summary>
    /// Whether the aircraft is lining up on <paramref name="runway"/>'s end (<see cref="IsLiningUp"/>) or going onto it from its bar
    /// (<see cref="IsGoingOnFromTheBar"/>).
    /// </summary>
    public static bool IsLiningUpOrGoingOn(AircraftState aircraft, RunwayInfo runway) =>
        IsLiningUp(aircraft, runway) || ((EndGoingOnFromTheBar(aircraft, runway) is { } end) && GateTraffic.IsSameEnd(end, runway));

    /// <summary>
    /// Whether the aircraft is cleared for takeoff on <paramref name="runway"/>'s end and not rolling yet: at the hold short, taxiing,
    /// lining up, lined up, or running up its engines on the centreline.
    /// </summary>
    public static bool IsClearedForTakeoff(AircraftState aircraft, RunwayInfo runway)
    {
        if (!aircraft.IsOnGround)
        {
            return false;
        }

        return aircraft.Phases?.CurrentPhase switch
        {
            LineUpPhase or LinedUpAndWaitingPhase when IsClearedInPosition(aircraft.Phases) => IsBareClearanceFor(aircraft, runway),
            TakeoffPhase takeoff => (takeoff.RunUpRemainingSeconds > 0) && IsBareClearanceFor(aircraft, runway),
            HoldingShortPhase when IsClearedAtTheBar(aircraft) => IsBareClearanceFor(aircraft, runway),
            _ => HoldsStored(aircraft, runway, takeoffOnly: true) || HasPending(aircraft, runway, takeoffOnly: true),
        };
    }

    /// <summary>
    /// The end of <paramref name="pavement"/> the aircraft lines up on, is cleared onto or goes onto from its bar
    /// (<see cref="IsLiningUpOrGoingOn"/>), the end it is oriented to first; null when it is none.
    /// </summary>
    public static RunwayInfo? ClearedEnd(AircraftState aircraft, RunwayInfo pavement)
    {
        if (IsLiningUpOrGoingOn(aircraft, pavement))
        {
            return pavement;
        }

        RunwayInfo otherEnd = OtherEndOf(pavement);
        return IsLiningUpOrGoingOn(aircraft, otherEnd) ? otherEnd : null;
    }

    /// <summary><paramref name="pavement"/> oriented to its other end.</summary>
    public static RunwayInfo OtherEndOf(RunwayInfo pavement) =>
        pavement.ForApproach(pavement.IsActiveEnd(pavement.Id.End1) ? pavement.Id.End2 : pavement.Id.End1);

    /// <summary>
    /// Whether the aircraft still holds short with a takeoff clearance just given there: the hold is satisfied and a takeoff with no
    /// wait in position follows. It stays in the hold until the next physics step. A satisfied crossing with no takeoff behind it is
    /// none.
    /// </summary>
    public static bool IsClearedAtTheBar(AircraftState aircraft) =>
        (aircraft.Phases is { CurrentPhase: HoldingShortPhase hold } phases)
        && hold.Requirements.Any(requirement => requirement.IsSatisfied)
        && IsTakeoffAhead(phases);

    /// <summary>
    /// Whether the aircraft still holds short with its hold satisfied and lining up or taking off next: a line-up or takeoff clearance
    /// just taken there. It stays in the hold until the next physics step.
    /// </summary>
    public static bool IsGoingOnFromTheBar(AircraftState aircraft)
    {
        if (aircraft.Phases is not { CurrentPhase: HoldingShortPhase hold } phases)
        {
            return false;
        }

        return hold.Requirements.Any(requirement => requirement.IsSatisfied)
            && (
                phases.Phases.ElementAtOrDefault(phases.CurrentIndex + 1)
                is LineUpPhase
                    or LinedUpAndWaitingPhase
                    or TakeoffPhase
                    or HelicopterTakeoffPhase
            );
    }

    /// <summary>
    /// The end of <paramref name="pavement"/> the aircraft is going onto from its bar (<see cref="IsGoingOnFromTheBar"/>), the end it is
    /// oriented to first; null when it is neither.
    /// </summary>
    public static RunwayInfo? EndGoingOnFromTheBar(AircraftState aircraft, RunwayInfo pavement)
    {
        if (!IsGoingOnFromTheBar(aircraft))
        {
            return null;
        }

        if (IsBareClearanceFor(aircraft, pavement))
        {
            return pavement;
        }

        RunwayInfo otherEnd = OtherEndOf(pavement);
        return IsBareClearanceFor(aircraft, otherEnd) ? otherEnd : null;
    }

    /// <summary>Whether a line-up or takeoff clearance, for whatever runway, is waiting out the pilot's reaction delay.</summary>
    public static bool HasPendingEntry(AircraftState aircraft) =>
        aircraft
            .DeferredDispatches.Where(deferred => deferred.IsReactionDelay)
            .Select(deferred => deferred.Payload.Blocks.FirstOrDefault())
            .Any(block => IsClearanceNow(block) && block!.Commands.Exists(command => command is LineUpAndWaitCommand or ClearedForTakeoffCommand));

    /// <summary>
    /// Whether an aircraft lining up or lined up has its takeoff clearance: the wait in position ahead of it is satisfied, or, for a
    /// rolling takeoff, there is no wait between the line-up and the takeoff.
    /// </summary>
    private static bool IsClearedInPosition(PhaseList phases) =>
        (phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff }) || IsTakeoffAhead(phases);

    /// <summary>The next of the departure phases is a takeoff, or a wait in position already satisfied.</summary>
    internal static bool IsTakeoffAhead(PhaseList phases)
    {
        IEnumerable<Phase> ahead = phases.Phases.Skip(phases.CurrentIndex);
        return (ahead.FirstOrDefault(phase => phase is LinedUpAndWaitingPhase or TakeoffPhase or HelicopterTakeoffPhase)) switch
        {
            LinedUpAndWaitingPhase waiting => waiting.HasTakeoffClearance,
            null => false,
            _ => true,
        };
    }

    /// <summary>A clearance stored while the aircraft taxis, holds short or crosses, for the taxi to act on at the runway.</summary>
    private static bool HoldsStored(AircraftState aircraft, RunwayInfo runway, bool takeoffOnly) =>
        (aircraft.Phases is { CurrentPhase: TaxiingPhase or HoldingShortPhase or CrossingRunwayPhase, DepartureClearance: { } stored })
        && ((stored.Type == ClearanceType.ClearedForTakeoff) || (!takeoffOnly && (stored.Type == ClearanceType.LineUpAndWait)))
        && IsBareClearanceFor(aircraft, runway);

    /// <summary>
    /// A clearance for <paramref name="runway"/> already issued, whose pilot has not reacted yet. A WAIT or a condition in front of it
    /// means it is not a clearance yet.
    /// </summary>
    private static bool HasPending(AircraftState aircraft, RunwayInfo runway, bool takeoffOnly) =>
        aircraft
            .DeferredDispatches.Where(deferred => deferred.IsReactionDelay)
            .Select(deferred => deferred.Payload.Blocks.FirstOrDefault())
            .Any(block =>
                IsClearanceNow(block)
                && block!.Commands.Exists(command =>
                    command switch
                    {
                        LineUpAndWaitCommand luaw => !takeoffOnly && ClearsOnto(luaw.Runway, aircraft, runway),
                        ClearedForTakeoffCommand cto => ClearsOnto(cto.Runway, aircraft, runway),
                        _ => false,
                    }
                )
            );

    private static bool IsClearanceNow(ParsedBlock? block) =>
        (block is { Condition: null }) && !block.Commands.Exists(command => command is WaitCommand or WaitDistanceCommand);

    private static bool ClearsOnto(string? named, AircraftState aircraft, RunwayInfo runway) =>
        named is null ? IsBareClearanceFor(aircraft, runway) : IsAtAirportOf(aircraft, runway) && runway.IsActiveEnd(named);

    /// <summary>Whether a clearance that names no runway puts the aircraft on <paramref name="runway"/>'s end.</summary>
    private static bool IsBareClearanceFor(AircraftState aircraft, RunwayInfo runway) =>
        (RunwaySpawnCall.RunwayOf(aircraft) is { } assigned) ? GateTraffic.IsSameEnd(assigned, runway) : HoldsShortOf(aircraft, runway);

    /// <summary>
    /// Whether the aircraft stands at a hold short of <paramref name="runway"/>. A bar that names both ends says nothing of the end to be
    /// used, so it counts for either.
    /// </summary>
    private static bool HoldsShortOf(AircraftState aircraft, RunwayInfo runway)
    {
        if (
            (aircraft.Phases?.CurrentPhase is not HoldingShortPhase { ProtectsARunway: true, HoldShort.TargetName: { } target })
            || !IsAtAirportOf(aircraft, runway)
        )
        {
            return false;
        }

        return target.Contains('/') ? RunwayIdentifier.Parse(target).Overlaps(runway.Id) : runway.IsActiveEnd(target);
    }

    // Runway designators repeat across airports.
    private static bool IsAtAirportOf(AircraftState aircraft, RunwayInfo runway) =>
        NavigationDatabase.AirportIdsMatch(
            RunwaySpawnCall.RunwayOf(aircraft)?.AirportId ?? aircraft.Ground.LayoutAirportId ?? aircraft.AirportId,
            runway.AirportId
        );
}
