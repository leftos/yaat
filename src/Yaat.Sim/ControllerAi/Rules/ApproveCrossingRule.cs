using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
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
/// its request is judged again with no new think time; that is looked at again after the approvals, since one can make an older
/// one unsafe. It is said on the interphone, so it takes no transmission slot.
/// </summary>
public sealed class ApproveCrossingRule : IDecisionRule
{
    public string Name => "approve-crossing";

    public void Evaluate(AiRuleScope scope)
    {
        AiCoordinationBus bus = scope.Tick.Coordination;
        WithdrawUnsafe(scope, bus);
        foreach (CoordinatedCrossing open in scope.Position.AirportIds.SelectMany(bus.OpenRequests))
        {
            bool thought = scope.Now >= open.RequestedAtSeconds + AiPacing.ThinkTimeSeconds(open.Callsign, Name);
            if (thought && Crosser(scope.Tick, open) is { } aircraft && IsSafe(scope.Tick, aircraft, open.BarNodeId))
            {
                bus.Approve(open, scope.Position.PositionId, scope.Now);
                Say(scope, aircraft, open, "approves crossing");
            }
        }

        WithdrawUnsafe(scope, bus);
    }

    private static void WithdrawUnsafe(AiRuleScope scope, AiCoordinationBus bus)
    {
        foreach (CoordinatedCrossing approved in bus.UnusedApprovalsBy(scope.Position.PositionId))
        {
            if (Crosser(scope.Tick, approved) is { } aircraft && !IsSafe(scope.Tick, aircraft, approved.BarNodeId))
            {
                bus.WithdrawApproval(approved);
                Say(scope, aircraft, approved, "withdraws the crossing of");
            }
        }
    }

    /// <summary>
    /// Whether the aircraft may cross at the bar now: <see cref="RunwayCrossingGate"/> is clear, no other aircraft holds a
    /// takeoff clearance for the runway that it can use (<see cref="CannotUseYet"/>), and the crossing does not free the crosser's own
    /// takeoff clearance onto a claimed runway (<see cref="FreesATakeoffOntoAClaimedRunway"/>). A landing clearance or a line-up-and-wait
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

        var asked = new CrossingAsked(crosser, barNodeId, pavement);
        CrossingSite site = RunwayCrossingRule.CrossingSiteFor(crosser, bar, tick.LayoutFor(crosser));
        return RunwayCrossingGate.IsClear(crosser, pavement, tick.Snapshot, site, out _)
            && !AnotherMayTakeOffFromIt(tick, asked)
            && !FreesATakeoffOntoAClaimedRunway(tick, asked);
    }

    /// <summary>The crossing being judged: who crosses, the bar it crosses from and the runway it crosses.</summary>
    internal sealed record CrossingAsked(AircraftState Crosser, int BarNodeId, RunwayInfo Pavement);

    /// <summary>
    /// Whether an aircraft other than the crosser holds a takeoff clearance for the crossed runway that it can use
    /// (<see cref="CannotUseYet"/>).
    /// </summary>
    internal static bool AnotherMayTakeOffFromIt(AiTickContext tick, CrossingAsked asked) =>
        tick.Snapshot.Any(other =>
            (other.Callsign != asked.Crosser.Callsign) && HoldsATakeoffClearance(other, asked.Pavement) && !CannotUseYet(other, asked, tick.Snapshot)
        );

    /// <summary>
    /// Whether the crosser, once across, could take off with no further clearance onto a runway another aircraft's crossing claims
    /// (<see cref="RunwayClaims.Of"/>): it holds a takeoff clearance for a runway other than the crossed one, and no uncleared crossing
    /// of a third runway is left on its way there.
    /// </summary>
    internal static bool FreesATakeoffOntoAClaimedRunway(AiTickContext tick, CrossingAsked asked) =>
        tick.RunwaysFor(PilotContactRoster.SurfaceAirportOf(asked.Crosser))
            .Any(runway =>
                !runway.Id.Overlaps(asked.Pavement.Id)
                && HoldsATakeoffClearance(asked.Crosser, runway)
                && !UnclearedCrossingsAhead(asked.Crosser, runway).Any(bar => !Names(bar, asked.Pavement))
                && IsClaimedAgainstTheCrosser(tick, asked, runway)
            );

    /// <summary>
    /// Whether an aircraft other than the crosser claims the runway. One that waits on the crosser or is queued behind it does not
    /// count: each would wait for the other for ever. Nor does one stuck behind another at its own bar
    /// (<see cref="IsStuckBehindAnotherAtItsBar"/>), or two opposing queues would lock each other the same way.
    /// </summary>
    private static bool IsClaimedAgainstTheCrosser(AiTickContext tick, CrossingAsked asked, RunwayInfo runway)
    {
        string crosser = asked.Crosser.Callsign;
        var byCallsign = tick.Snapshot.ToDictionary(aircraft => aircraft.Callsign, StringComparer.OrdinalIgnoreCase);
        return RunwayClaims
            .Of(tick, runway.AirportId, runway)
            .Where(callsign => callsign != crosser)
            .Select(callsign => byCallsign[callsign])
            .Any(claimant =>
                !GroundWaitChain.WaitsOn(claimant, crosser, byCallsign)
                && !IsQueuedBehindTheCrosser(claimant, asked, runway)
                && !IsStuckBehindAnotherAtItsBar(claimant, runway, tick.Snapshot)
            );
    }

    /// <summary>
    /// The claimant is behind the crosser and passes the crosser's bar before its own bar of the runway. One that comes to the
    /// crosser's bar from the other side, across the runway first, is not queued behind it.
    /// </summary>
    private static bool IsQueuedBehindTheCrosser(AircraftState claimant, CrossingAsked asked, RunwayInfo runway) =>
        IsBehindTheCrosser(claimant, asked)
        && (DistanceToBarFt(claimant, asked.BarNodeId) is { } crossersBarFt)
        && (RunwayClaims.BarDistanceFt(claimant, runway) is { } ownBarFt)
        && (crossersBarFt < ownBarFt);

    /// <summary>
    /// The claimant has not come to its own bar of the runway yet, and another aircraft holds there uncleared ahead of it: it cannot
    /// reach the runway before that one goes. One at its bar, or past it, is stuck behind nobody.
    /// </summary>
    private static bool IsStuckBehindAnotherAtItsBar(AircraftState claimant, RunwayInfo runway, IReadOnlyList<AircraftState> snapshot) =>
        (RunwayClaims.NextBarNode(claimant, runway) is { } bar)
        && IsOutside(claimant, bar, runway)
        && snapshot.Any(front =>
            (front.Callsign != claimant.Callsign) && HoldsUnclearedAt(front, bar.Id, runway) && IsBehind(claimant, front, bar.Id)
        );

    /// <summary>
    /// On the bar's side of the runway and further from its centreline than the bar: the bar is not one it comes off the runway at.
    /// </summary>
    private static bool IsOutside(AircraftState aircraft, GroundNode bar, RunwayInfo runway)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double barNm = GeoMath.SignedCrossTrackDistanceNm(bar.Position, threshold, runway.TrueHeading);
        double aircraftNm = GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading);
        return (aircraftNm * Math.Sign(barNm)) > Math.Abs(barNm);
    }

    /// <summary>
    /// The aircraft holds short at the bar, its hold not released, with no line-up or takeoff clearance for the runway, the pilot's
    /// reaction delay included. A crossing still in that delay is not looked for: its holder claims the runway itself
    /// (<see cref="RunwayClaims.Of"/>), whatever is made of the aircraft behind it.
    /// </summary>
    private static bool HoldsUnclearedAt(AircraftState aircraft, int barNodeId, RunwayInfo runway) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase hold)
        && (hold.HoldShort.NodeId == barNodeId)
        && !RunwayClaims.IsReleased(hold)
        && (RunwayClearance.ClearedEnd(aircraft, runway) is null);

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

        return !GoesStraightOnto(holder, asked.Pavement)
            && (UnclearedCrossingsAhead(holder, asked.Pavement).Any() || IsBehindTheCrosser(holder, asked));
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
    /// The bars at which the holder must still be cleared across another runway: the one it holds at, and those ahead on the route it
    /// drives. A bar is passed from the moment its crossing is issued: it is cleared, its hold is released, or the crossing waits out
    /// the pilot's reaction delay. A bar of the pavement itself never counts, since the takeoff clearance clears it.
    /// </summary>
    private static IEnumerable<HoldShortPoint> UnclearedCrossingsAhead(AircraftState holder, RunwayInfo pavement)
    {
        List<string> issued = [.. ReactionDelayed.RunwaysToCross(holder)];
        bool Stops(HoldShortPoint bar) =>
            RunwayClaims.IsCrossingBar(bar) && !bar.IsCleared && !Names(bar, pavement) && !issued.Exists(runway => IsOfRunway(bar, runway));

        var hold = holder.Phases?.CurrentPhase as HoldingShortPhase;
        IEnumerable<HoldShortPoint> held = (hold is not null) && !RunwayClaims.IsReleased(hold) && Stops(hold.HoldShort) ? [hold.HoldShort] : [];
        TaxiRoute? route = FollowingPhase.DrivenRouteOf(holder);
        IEnumerable<HoldShortPoint> ahead =
            route?.HoldShortPoints.Where(bar =>
                (bar.NodeId != hold?.HoldShort.NodeId) && (route.SegmentIndexAhead(bar.NodeId) != int.MaxValue) && Stops(bar)
            )
            ?? [];
        return held.Concat(ahead);
    }

    /// <summary>The crosser's bar is ahead of both, and the holder has further to go to it; level with the crosser is not behind it.</summary>
    private static bool IsBehindTheCrosser(AircraftState holder, CrossingAsked asked) => IsBehind(holder, asked.Crosser, asked.BarNodeId);

    /// <summary>The bar is ahead of both, and the aircraft has further to go to it than the one in front.</summary>
    private static bool IsBehind(AircraftState aircraft, AircraftState front, int barNodeId) =>
        (DistanceToBarFt(aircraft, barNodeId) is { } aircraftFt) && (DistanceToBarFt(front, barNodeId) is { } frontFt) && (aircraftFt > frontFt);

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
