using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Commands;

public static partial class GroundCommandHandler
{
    /// <summary>
    /// <c>HS</c> as the controller gives it: <see cref="TryHoldShort"/>, and for an aircraft that still holds at the bar named, cleared and not
    /// yet moving, the clearance is taken back with all it queued, since the hold short is the most recent instruction.
    /// </summary>
    internal static CommandResult HoldShort(
        AircraftState aircraft,
        HoldShortCommand hs,
        AirportGroundLayout? groundLayout,
        ActiveRunways activeRunways
    )
    {
        if (
            (TryHoldShortAtTheLahsoHold(aircraft, hs.Target) ?? TryHoldShortOnAReleasedFollow(aircraft, hs.Target, groundLayout, activeRunways)) is
            { } held
        )
        {
            return held;
        }

        CommandResult result = TryHoldShort(aircraft, hs, groundLayout, activeRunways);
        AirportGroundLayout? layout = ResolvedLayout(aircraft, groundLayout);
        if (result.Success)
        {
            CloseOnTheStoredRoute(aircraft, hs.Target, layout, activeRunways);
        }

        if (HoldAtTheBarNamed(aircraft, hs.Target, layout) is not { } hold)
        {
            return !result.Success && DropsTheCrossingOfTheRollout(aircraft, hs.Target) ? HoldShortReadback(hs.Target, unable: false) : result;
        }

        bool wasReleased = HoldIsCleared(hold);
        if (wasReleased && (FollowOf(aircraft) is null))
        {
            QueueTheTaxiAgain(aircraft, hold, layout, activeRunways);
        }

        TakeBackTheRelease(hold);
        return result.Success || !wasReleased ? result : HoldShortReadback(hs.Target, unable: false);
    }

    /// <summary>
    /// A runway <c>HS</c> to an aircraft still at its hold after a LAHSO landing, which a CROSS of that runway has released: it holds on. Null for
    /// any other, one released for an exit onto that runway included.
    /// </summary>
    private static CommandResult? TryHoldShortAtTheLahsoHold(AircraftState aircraft, HoldShortTarget target)
    {
        if (
            !IsRunwayTarget(target)
            || (aircraft.Phases is not { CurrentPhase: RunwayHoldingPhase hold, LahsoHoldShort: null })
            || !HoldShortAnnotator.TargetMatches(hold.CrossingRunwayId, target.MatchKey)
            || !hold.Requirements.Any(static requirement => requirement.IsSatisfied)
        )
        {
            return null;
        }

        TakeBackTheRelease(hold);
        return HoldShortReadback(target, unable: false);
    }

    /// <summary>
    /// Takes back a crossing of the runway given on the rollout or in the exit while no exit path is known to hold short on; whichever exit is
    /// taken then holds short of it as with no crossing given.
    /// </summary>
    private static bool DropsTheCrossingOfTheRollout(AircraftState aircraft, HoldShortTarget target)
    {
        if (
            !IsRunwayTarget(target)
            || (aircraft.Phases is not { CurrentPhase: LandingPhase or RunwayExitPhase, PreClearedCrossing: { } cleared } phases)
            || !RunwayIdentifier.Parse(target.Target).Overlaps(RunwayIdentifier.Parse(cleared))
        )
        {
            return false;
        }

        phases.PreClearedCrossing = null;
        return true;
    }

    /// <summary>
    /// The hold short a bare CROSS clears on <paramref name="route"/> when the aircraft holds at none: the bar the current segment leaves from,
    /// else the next one ahead. Route order, not the list's, since a hold short added while taxiing is appended to the list.
    /// </summary>
    internal static HoldShortPoint? NextToCross(TaxiRoute route) => HeldBarAtCurrentSegmentStart(route) ?? route.NextUnclearedHoldShortAhead();

    /// <summary>
    /// The hold the aircraft is in at a bar a taxi crosses a runway at, or at a departure's bar once a CROSS has released it, when
    /// <paramref name="target"/> names that bar.
    /// </summary>
    private static HoldingShortPhase? HoldAtTheBarNamed(AircraftState aircraft, HoldShortTarget target, AirportGroundLayout? layout) =>
        (aircraft.Phases?.CurrentPhase is HoldingShortPhase hold)
        && (CrossingRows.IsCrossingBar(hold.HoldShort) || CrossesFromItsHold(aircraft))
        && IsBarNamed(hold.HoldShort, target, layout)
            ? hold
            : null;

    /// <summary>
    /// Whether a <c>CROSS</c> has already released <paramref name="hold"/>: its <see cref="ClearanceType.RunwayCrossing"/> requirement
    /// is satisfied, which is what the hold ends on at its next tick.
    /// </summary>
    private static bool HoldIsCleared(HoldingShortPhase hold) =>
        hold.Requirements.Any(static req => (req.Type == ClearanceType.RunwayCrossing) && req.IsSatisfied);

    /// <summary>Whether a CROSS has queued a crossing right behind the hold the aircraft is in.</summary>
    private static bool CrossesFromItsHold(AircraftState aircraft) =>
        (aircraft.Phases is { CurrentPhase: HoldingShortPhase } phases)
        && (phases.Phases.ElementAtOrDefault(phases.CurrentIndex + 1) is CrossingRunwayPhase);

    /// <summary>
    /// A runway <c>HS</c> to a follower whose hold a CROSS has released, with the crossing queued before its follow: of the runway held short of,
    /// the crossing goes and it holds on; of another, the follow alone loses that runway, and the crossing given here stands. Null for any other
    /// aircraft or target, and for a runway its taxi route answers for.
    /// </summary>
    private static CommandResult? TryHoldShortOnAReleasedFollow(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? groundLayout,
        ActiveRunways activeRunways
    )
    {
        if (
            !IsRunwayTarget(target)
            || (FollowBehindACrossing(aircraft) is not { } follow)
            || (ResolvedLayout(aircraft, groundLayout) is not { } layout)
        )
        {
            return null;
        }

        if (HoldAtTheBarNamed(aircraft, target, layout) is not { } hold)
        {
            CommandResult? ofTheFollow = HoldShortOfQueuedRunway(aircraft, follow, target, layout, activeRunways);
            // With no route to look the runway up on, the follow stops at each bar it is not cleared past, this one's too.
            return ofTheFollow ?? (aircraft.ActiveOrStoredTaxiRoute is null ? HoldShortReadback(target, unable: false) : null);
        }

        aircraft.Phases!.ReplaceUpcoming([follow]);
        follow.RevokeCrossingClearance(RunwayIdentifier.Parse(target.Target));
        ArmOnRoute(aircraft, aircraft.ActiveOrStoredTaxiRoute, target, layout, activeRunways);
        TakeBackTheRelease(hold);
        return HoldShortReadback(target, unable: false);
    }

    /// <summary>The follow of an aircraft holding short with a crossing queued between the two; null when there is none between them.</summary>
    private static FollowingPhase? FollowBehindACrossing(AircraftState aircraft) =>
        (aircraft.Phases is { CurrentPhase: HoldingShortPhase } phases) && (ArmedFollowBehindHold(phases) is null) ? FollowOf(aircraft) : null;

    /// <summary>
    /// On the rollout and in the exit a runway <c>HS</c> is kept with the exit, which stops at that runway's near bar; the taxi stored for after
    /// the exit must not still be cleared across there.
    /// </summary>
    private static void CloseOnTheStoredRoute(
        AircraftState aircraft,
        HoldShortTarget target,
        AirportGroundLayout? layout,
        ActiveRunways activeRunways
    )
    {
        if (
            (layout is not null)
            && IsRunwayTarget(target)
            && (aircraft.Phases is { CurrentPhase: LandingPhase or RunwayExitPhase, TaxiRoute: { } stored })
        )
        {
            ArmOnRoute(aircraft, stored, target, layout, activeRunways);
        }
    }

    /// <summary>
    /// Puts back behind <paramref name="hold"/> what the taxi queued there when it took the hold, in place of what the clearance queued. A line-up
    /// or takeoff clearance goes with the runway it assigned, so that a later CROSS crosses.
    /// </summary>
    private static void QueueTheTaxiAgain(AircraftState aircraft, HoldingShortPhase hold, AirportGroundLayout? layout, ActiveRunways activeRunways)
    {
        if (RunwayClearance.IsGoingOnFromTheBar(aircraft))
        {
            DepartureClearanceHandler.RevertDepartureClearance(aircraft);
            AssignTheRunwayTaxiedTo(aircraft);
        }

        if (CrossesFromItsHold(aircraft) && (aircraft.Ground.AssignedTaxiRoute is { IsComplete: true }))
        {
            // The taxi had ended at the bar, and this route is the crossing's own.
            aircraft.Ground.AssignedTaxiRoute = null;
        }

        PhaseContext ctx = CommandDispatcher.BuildMinimalContext(aircraft, activeRunways, layout);
        aircraft.Phases!.ReplaceUpcoming(
            aircraft.Ground.AssignedTaxiRoute is { } route
                ? TaxiingPhase.BuildResumePhases(ctx, route, hold.HoldShort, advancePastCurrentSegment: false)
                : []
        );
    }

    /// <summary>The departure runway its taxi clearance gave it: the one its route ends at, none when the route ends at no runway.</summary>
    private static void AssignTheRunwayTaxiedTo(AircraftState aircraft)
    {
        HoldShortPoint? end = aircraft.Ground.AssignedTaxiRoute?.HoldShortPoints.Find(bar => bar.Reason == HoldShortReason.DestinationRunway);
        RunwayInfo? runway = end?.TargetName is { } destination ? CommandDispatcher.ResolveRunway(aircraft, destination) : null;
        aircraft.Phases!.AssignedRunway = runway;
        aircraft.Procedure.DepartureRunway = runway?.Designator;
    }

    private static void TakeBackTheRelease(HoldingShortPhase hold)
    {
        hold.HoldShort.IsCleared = false;
        TakeBackTheRelease((Phase)hold);
    }

    private static void TakeBackTheRelease(Phase hold)
    {
        foreach (ClearanceRequirement requirement in hold.Requirements)
        {
            requirement.IsSatisfied = false;
        }
    }

    private static bool IsBarNamed(HoldShortPoint bar, HoldShortTarget target, AirportGroundLayout? layout) =>
        HoldShortAnnotator.TargetMatches(bar.TargetName, target.MatchKey)
        && (
            (target.OnTaxiway is null)
            || (
                (layout is not null)
                && layout.Nodes.TryGetValue(bar.NodeId, out GroundNode? node)
                && node.Edges.Exists(edge => edge.MatchesTaxiway(target.OnTaxiway))
            )
        );
}
