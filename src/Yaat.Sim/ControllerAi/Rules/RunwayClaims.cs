using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Which runway crossings claim a runway before anyone is on it. The crossing rules read it: no crossing is given that would free
/// the crosser's own takeoff clearance onto a claimed runway. A crossing claims it by an approval between the AI positions, or by
/// the aircraft's own state, so a human's <c>CROSS</c> counts too, from the moment it is issued and to a <c>FOLLOWG</c> follower
/// included. An aircraft on the pavement for any other reason is <see cref="RunwayCrossingGate"/>'s to see.
/// </summary>
public static class RunwayClaims
{
    /// <summary>
    /// The aircraft whose crossing claims <paramref name="pavement"/> at <paramref name="airport"/>, in ordinal order: approved to
    /// cross it, crossing it, or cleared across a bar it holds at or has within
    /// <see cref="RunwayCrossingRule.PreClearDistanceFt"/> along the route it drives, the pilot's reaction delay included.
    /// </summary>
    public static IReadOnlyList<string> Of(AiTickContext tick, string airport, RunwayInfo pavement)
    {
        var approved = tick
            .Coordination.Approvals(airport)
            .Where(crossing => pavement.Id.Contains(crossing.RunwayEnd))
            .Select(crossing => crossing.Callsign)
            .ToHashSet(StringComparer.Ordinal);
        return
        [
            .. tick
                .Snapshot.Where(ac =>
                    approved.Contains(ac.Callsign)
                    || (
                        ac.IsOnGround
                        && NavigationDatabase.AirportIdsMatch(PilotContactRoster.SurfaceAirportOf(ac), airport)
                        && ClaimsByItsState(ac, pavement)
                    )
                )
                .Select(ac => ac.Callsign)
                .Order(StringComparer.Ordinal),
        ];
    }

    private static bool ClaimsByItsState(AircraftState aircraft, RunwayInfo pavement) =>
        ClaimsByItsPhase(aircraft, pavement) || IsBeingClearedAcross(aircraft, pavement);

    private static bool ClaimsByItsPhase(AircraftState aircraft, RunwayInfo pavement) =>
        aircraft.Phases?.CurrentPhase switch
        {
            CrossingRunwayPhase { RunwayId: { } crossed } when Names(crossed, pavement) => true,
            HoldingShortPhase hold when IsCrossingBarOf(hold.HoldShort, pavement) && IsReleased(hold) => true,
            FollowingPhase follow when follow.CrossingClearedRunways.Any(cleared => cleared.Overlaps(pavement.Id)) => IsNearOrUnmeasured(
                aircraft,
                pavement
            ),
            _ => HasClearedBarNear(aircraft, pavement),
        };

    /// <summary>
    /// A crossing of the pavement (<see cref="ReactionDelayed.RunwaysToCross"/>) waits out the pilot's reaction delay, and the bar it
    /// is for is held at or near.
    /// </summary>
    private static bool IsBeingClearedAcross(AircraftState aircraft, RunwayInfo pavement) =>
        ReactionDelayed.RunwaysToCross(aircraft).Any(runway => Names(runway, pavement))
        && (
            ((aircraft.Phases?.CurrentPhase is HoldingShortPhase hold) && IsCrossingBarOf(hold.HoldShort, pavement))
            || IsNearOrUnmeasured(aircraft, pavement)
        );

    /// <summary>The bar is near, or there is none ahead to measure to: a follower between routes, a rollout or an exit claims at once.</summary>
    private static bool IsNearOrUnmeasured(AircraftState aircraft, RunwayInfo pavement) =>
        (BarDistanceFt(aircraft, pavement) is not { } ft) || (ft <= RunwayCrossingRule.PreClearDistanceFt);

    /// <summary>
    /// How far along the route it drives the aircraft has to go to the next hold-short node of the pavement; null when it drives
    /// none or none is ahead. A follow route lists no hold-short points, so the nodes themselves are read.
    /// </summary>
    internal static double? BarDistanceFt(AircraftState aircraft, RunwayInfo pavement) =>
        NextBar(aircraft, pavement) is { } next ? next.Route.RemainingDistanceFt(aircraft.Position, next.Index + 1) : null;

    /// <summary>
    /// The next hold-short node of the pavement along the route the aircraft drives, on either side of it; null when none is ahead.
    /// </summary>
    internal static GroundNode? NextBarNode(AircraftState aircraft, RunwayInfo pavement) =>
        NextBar(aircraft, pavement) is { } next ? next.Route.Segments[next.Index].Edge.ToNode : null;

    private static (TaxiRoute Route, int Index)? NextBar(AircraftState aircraft, RunwayInfo pavement)
    {
        if (FollowingPhase.DrivenRouteOf(aircraft) is not { IsComplete: false } route)
        {
            return null;
        }

        int index = route.Segments.FindIndex(Math.Max(0, route.CurrentSegmentIndex), segment => IsBarNodeOf(segment.Edge.ToNode, pavement));
        return (index < 0) ? null : (route, index);
    }

    private static bool IsBarNodeOf(GroundNode node, RunwayInfo pavement) =>
        (node.Type == GroundNodeType.RunwayHoldShort) && (node.RunwayId is { } runway) && runway.Overlaps(pavement.Id);

    /// <summary>The hold is cleared, or its clearance is given and the pilot has not started across yet.</summary>
    internal static bool IsReleased(HoldingShortPhase hold) =>
        hold.HoldShort.IsCleared || hold.Requirements.Any(requirement => requirement.IsSatisfied);

    private static bool HasClearedBarNear(AircraftState aircraft, RunwayInfo pavement) =>
        (FollowingPhase.DrivenRouteOf(aircraft) is { } route)
        && route.HoldShortPoints.Exists(bar => bar.IsCleared && IsCrossingBarOf(bar, pavement) && IsNear(aircraft, route, bar));

    private static bool IsNear(AircraftState aircraft, TaxiRoute route, HoldShortPoint bar)
    {
        int index = route.SegmentIndexAhead(bar.NodeId);
        return (index != int.MaxValue) && (route.RemainingDistanceFt(aircraft.Position, index + 1) <= RunwayCrossingRule.PreClearDistanceFt);
    }

    /// <summary>A bar the route crosses the pavement at: a crossing's, or a controller's own hold short of the runway.</summary>
    private static bool IsCrossingBarOf(HoldShortPoint bar, RunwayInfo pavement) =>
        IsCrossingBar(bar) && (bar.TargetName is { } target) && Names(target, pavement);

    /// <summary>A runway's bar on a route that goes on across it: a crossing's, or a controller's own hold short of a runway.</summary>
    internal static bool IsCrossingBar(HoldShortPoint bar) =>
        (bar.Reason != HoldShortReason.DestinationRunway) && HoldingShortPhase.ProtectsRunway(bar);

    private static bool Names(string runway, RunwayInfo pavement) => RunwayIdentifier.Parse(runway).Overlaps(pavement.Id);
}
