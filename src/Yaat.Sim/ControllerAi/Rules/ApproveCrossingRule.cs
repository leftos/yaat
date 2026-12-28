using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Local's answer to Ground's runway-crossing requests (7110.65 §3-1-3): each open request at the position's airports, earliest
/// first, is approved once the think time from the request is over and the crossing is safe now (<see cref="IsSafe"/>), and
/// otherwise left open without a word. An approval Ground has not used is withdrawn when its crossing is no longer safe, and
/// its request is judged again with no new think time. It is said on the interphone, so it takes no transmission slot.
/// </summary>
public sealed class ApproveCrossingRule : IDecisionRule
{
    public string Name => "approve-crossing";

    public void Evaluate(AiRuleScope scope)
    {
        AiCoordinationBus bus = scope.Tick.Coordination;
        foreach (CoordinatedCrossing approved in bus.UnusedApprovalsBy(scope.Position.PositionId))
        {
            if (Crosser(scope.Tick, approved) is { } aircraft && !IsSafe(scope.Tick, aircraft, approved.BarNodeId))
            {
                bus.WithdrawApproval(approved);
                Say(scope, aircraft, approved, "withdraws the crossing of");
            }
        }

        foreach (CoordinatedCrossing open in scope.Position.AirportIds.SelectMany(bus.OpenRequests))
        {
            bool thought = scope.Now >= open.RequestedAtSeconds + AiPacing.ThinkTimeSeconds(open.Callsign, Name);
            if (thought && Crosser(scope.Tick, open) is { } aircraft && IsSafe(scope.Tick, aircraft, open.BarNodeId))
            {
                bus.Approve(open, scope.Position.PositionId, scope.Now);
                Say(scope, aircraft, open, "approves crossing");
            }
        }
    }

    /// <summary>
    /// Whether the aircraft may cross at the bar now: <see cref="RunwayCrossingGate"/> is clear, and no other aircraft holds a
    /// takeoff clearance for the runway that it can use (<see cref="CannotUseYet"/>). A landing clearance or a line-up-and-wait
    /// counts only through the gate: once the arrival is inside the final gate, or the aircraft is on the runway. False when the bar
    /// is no longer uncleared ahead of it.
    /// </summary>
    internal static bool IsSafe(AiTickContext tick, AircraftState crosser, int barNodeId)
    {
        if (
            (AiCoordinationBus.UnclearedBar(crosser, barNodeId) is not { TargetName: { } target } bar)
            || (RunwayCrossingGate.PavementFor(target, tick.RunwaysFor(PilotContactRoster.SurfaceAirportOf(crosser))) is not { } pavement)
        )
        {
            return false;
        }

        CrossingSite site = RunwayCrossingRule.CrossingSiteFor(crosser, bar, tick.LayoutFor(crosser));
        return RunwayCrossingGate.IsClear(crosser, pavement, tick.Snapshot, site, out _)
            && !tick.Snapshot.Any(other =>
                (other.Callsign != crosser.Callsign)
                && HoldsATakeoffClearance(other, pavement)
                && !CannotUseYet(other, new CrossingAsked(crosser, barNodeId, pavement), tick.Snapshot)
            );
    }

    /// <summary>The crossing being judged: who crosses, the bar it crosses from and the runway it crosses.</summary>
    private sealed record CrossingAsked(AircraftState Crosser, int BarNodeId, RunwayInfo Pavement);

    /// <summary>
    /// On the ground, not rolling yet, with a takeoff clearance for the pavement: turned into its takeoff phases, stored for the
    /// taxi, or still in the pilot's reaction delay.
    /// </summary>
    private static bool HoldsATakeoffClearance(AircraftState other, RunwayInfo pavement)
    {
        if (!other.IsOnGround || (other.Phases is not { } phases))
        {
            return false;
        }

        bool ownRunway = IsOwnRunway(phases, pavement);
        return HasTakeoffInItsPhases(phases, pavement)
            || (ownRunway && (phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff }))
            || IsBeingClearedForTakeoff(other, pavement, ownRunway);
    }

    private static bool IsOwnRunway(PhaseList phases, RunwayInfo pavement) =>
        NamesPavement(phases.DepartureRunway ?? phases.AssignedRunway, pavement);

    private static bool HasTakeoffInItsPhases(PhaseList phases, RunwayInfo pavement) =>
        IsOwnRunway(phases, pavement) && HasClearedTakeoffAhead(phases);

    /// <summary>
    /// Whether a takeoff clearance for the pavement is accepted and waits out the pilot's reaction delay: one naming the runway, or
    /// naming none with the runway the holder's own or its taxi's destination.
    /// </summary>
    private static bool IsBeingClearedForTakeoff(AircraftState other, RunwayInfo pavement, bool ownRunway) =>
        ReactionDelayed
            .Commands<ClearedForTakeoffCommand>(other)
            .Any(clearance =>
                (clearance.Runway is { } named)
                    ? IsAtAirportOf(other, pavement) && pavement.Id.Contains(named)
                    : ownRunway || TaxiesTo(other, pavement)
            );

    private static bool TaxiesTo(AircraftState other, RunwayInfo pavement) =>
        (other.Phases is { DepartureRunway: null, AssignedRunway: null })
        && IsAtAirportOf(other, pavement)
        && (other.Ground.AssignedTaxiRoute is { } route)
        && route.HoldShortPoints.Exists(bar => (bar.Reason == HoldShortReason.DestinationRunway) && Names(bar, pavement));

    /// <summary>
    /// Whether something keeps the holder of a takeoff clearance from using it now: it is held for release, it waits on the crosser
    /// (<see cref="GroundWaitChain.WaitsOn"/>), an uncleared crossing of another runway is still ahead of it, or it is behind the
    /// crosser on the way to the crosser's bar. The last two are read off its taxi route, which no longer counts once it goes
    /// straight onto the runway (<see cref="GoesStraightOnto"/>).
    /// </summary>
    private static bool CannotUseYet(AircraftState holder, CrossingAsked asked, IReadOnlyList<AircraftState> snapshot)
    {
        if (IsHeldForRelease(holder, asked.Pavement))
        {
            return true;
        }

        var byCallsign = snapshot.ToDictionary(aircraft => aircraft.Callsign, StringComparer.OrdinalIgnoreCase);
        if (GroundWaitChain.WaitsOn(holder, asked.Crosser.Callsign, byCallsign))
        {
            return true;
        }

        return !GoesStraightOnto(holder, asked.Pavement) && (HasUnclearedCrossingAhead(holder, asked.Pavement) || IsBehindTheCrosser(holder, asked));
    }

    /// <summary>A hold for release stops the clearance from becoming takeoff phases; once it has, the hold no longer stops the takeoff.</summary>
    private static bool IsHeldForRelease(AircraftState holder, RunwayInfo pavement) =>
        holder.Ground.HeldForRelease && !((holder.Phases is { } phases) && HasTakeoffInItsPhases(phases, pavement));

    /// <summary>
    /// The holder stands at a hold short of the pavement or is lining up on it: its takeoff clearance takes it onto the runway from
    /// there, whatever its old taxi route holds later.
    /// </summary>
    private static bool GoesStraightOnto(AircraftState holder, RunwayInfo pavement) =>
        holder.Phases?.CurrentPhase switch
        {
            HoldingShortPhase hold => hold.ProtectsARunway && Names(hold.HoldShort, pavement),
            LineUpPhase or LinedUpAndWaitingPhase => true,
            _ => false,
        };

    /// <summary>
    /// Whether the holder must still be cleared across another runway: at the bar it holds at, or at one ahead on the route it
    /// drives. A bar is passed from the moment its crossing is issued: it is cleared, its hold is released, or the crossing waits out
    /// the pilot's reaction delay. A bar of the pavement itself never counts, since the takeoff clearance clears it.
    /// </summary>
    private static bool HasUnclearedCrossingAhead(AircraftState holder, RunwayInfo pavement)
    {
        List<string> issued = [.. ReactionDelayed.RunwaysToCross(holder)];
        bool Stops(HoldShortPoint bar) =>
            RunwayClaims.IsCrossingBar(bar) && !bar.IsCleared && !Names(bar, pavement) && !issued.Exists(runway => IsOfRunway(bar, runway));

        var hold = holder.Phases?.CurrentPhase as HoldingShortPhase;
        if ((hold is not null) && !RunwayClaims.IsReleased(hold) && Stops(hold.HoldShort))
        {
            return true;
        }

        return (FollowingPhase.DrivenRouteOf(holder) is { } route)
            && route.HoldShortPoints.Exists(bar =>
                (bar.NodeId != hold?.HoldShort.NodeId) && (route.SegmentIndexAhead(bar.NodeId) != int.MaxValue) && Stops(bar)
            );
    }

    /// <summary>The crosser's bar is ahead of both, and the holder has further to go to it; level with the crosser is not behind it.</summary>
    private static bool IsBehindTheCrosser(AircraftState holder, CrossingAsked asked) =>
        (DistanceToBarFt(holder, asked.BarNodeId) is { } holderFt)
        && (DistanceToBarFt(asked.Crosser, asked.BarNodeId) is { } crosserFt)
        && (holderFt > crosserFt);

    /// <summary>How far the aircraft has to go to the bar along the route it drives: 0 holding at it, null when it is not ahead.</summary>
    private static double? DistanceToBarFt(AircraftState aircraft, int barNodeId)
    {
        if ((aircraft.Phases?.CurrentPhase is HoldingShortPhase hold) && (hold.HoldShort.NodeId == barNodeId))
        {
            return 0;
        }

        if (FollowingPhase.DrivenRouteOf(aircraft) is not { } route)
        {
            return null;
        }

        int index = route.SegmentIndexAhead(barNodeId);
        return (index == int.MaxValue) ? null : route.RemainingDistanceFt(aircraft.Position, index + 1);
    }

    private static bool NamesPavement(RunwayInfo? runway, RunwayInfo pavement) =>
        (runway is not null) && NavigationDatabase.AirportIdsMatch(runway.AirportId, pavement.AirportId) && runway.Id.Overlaps(pavement.Id);

    private static bool Names(HoldShortPoint bar, RunwayInfo pavement) =>
        (bar.TargetName is { } target) && RunwayIdentifier.Parse(target).Overlaps(pavement.Id);

    private static bool IsOfRunway(HoldShortPoint bar, string runway) =>
        (bar.TargetName is { } target) && RunwayIdentifier.Parse(target).Overlaps(RunwayIdentifier.Parse(runway));

    private static bool IsAtAirportOf(AircraftState aircraft, RunwayInfo pavement) =>
        NavigationDatabase.AirportIdsMatch(PilotContactRoster.SurfaceAirportOf(aircraft), pavement.AirportId);

    /// <summary>A takeoff still to come, with no line-up-and-wait before it that has no takeoff clearance.</summary>
    private static bool HasClearedTakeoffAhead(PhaseList phases) =>
        phases.Phases.Exists(phase => (phase is TakeoffPhase or HelicopterTakeoffPhase) && (phase.Status == PhaseStatus.Pending))
        && !phases.Phases.Exists(phase =>
            (phase is LinedUpAndWaitingPhase { HasTakeoffClearance: false }) && (phase.Status is PhaseStatus.Pending or PhaseStatus.Active)
        );

    private static AircraftState? Crosser(AiTickContext tick, CoordinatedCrossing crossing) =>
        tick.Snapshot.FirstOrDefault(ac => string.Equals(ac.Callsign, crossing.Callsign, StringComparison.Ordinal));

    private static void Say(AiRuleScope scope, AircraftState aircraft, CoordinatedCrossing crossing, string does) =>
        aircraft.PendingWarnings.Add(
            $"[AI-COORD] {scope.Position.Callsign} {does} runway {crossing.RunwayEnd} at {crossing.PointName} for {crossing.Callsign}"
        );
}

/// <summary>What the pilot has been told and has not acted on yet, for the length of the reaction delay.</summary>
internal static class ReactionDelayed
{
    /// <summary>The commands of one kind the aircraft has accepted that still wait out the pilot's reaction delay.</summary>
    internal static IEnumerable<T> Commands<T>(AircraftState aircraft)
        where T : ParsedCommand => Issued(aircraft).OfType<T>();

    /// <summary>
    /// The runways the aircraft has been cleared to cross and has not acted on yet: those a <c>CROSS</c>, a <c>TAXI</c>, an
    /// <c>RTAXI</c> or a <c>RES</c> names; for a bare <c>CROSS</c>, the runway of the crossing bar it holds at.
    /// </summary>
    internal static IEnumerable<string> RunwaysToCross(AircraftState aircraft) =>
        Issued(aircraft)
            .SelectMany(command =>
                command switch
                {
                    CrossRunwayCommand { RunwayIds.Count: > 0 } cross => cross.RunwayIds,
                    CrossRunwayCommand => HeldRunway(aircraft),
                    TaxiCommand taxi => taxi.CrossRunways ?? [],
                    ReRouteTaxiCommand reRoute => reRoute.Route.CrossRunways ?? [],
                    ResumeCommand resume => resume.CrossRunways,
                    _ => [],
                }
            );

    private static IReadOnlyList<string> HeldRunway(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { TargetName: { } runway } bar }) && RunwayClaims.IsCrossingBar(bar)
            ? [runway]
            : [];

    /// <summary>What takes effect as the delay ends: nothing from the first block on that waits for a condition, a time or a distance.</summary>
    private static IEnumerable<ParsedCommand> Issued(AircraftState aircraft) =>
        aircraft
            .DeferredDispatches.Where(deferral => deferral.IsReactionDelay)
            .SelectMany(deferral => deferral.Payload.Blocks.TakeWhile(IsImmediate))
            .SelectMany(block => block.Commands);

    private static bool IsImmediate(ParsedBlock block) =>
        (block.Condition is null) && !block.Commands.Exists(command => command is WaitCommand or WaitDistanceCommand);
}
