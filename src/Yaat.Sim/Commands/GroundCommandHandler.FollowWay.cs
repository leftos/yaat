using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Commands;

/// <summary>The way from where a <c>FOLLOWG</c> follower is now to its lead and on behind it, before the follow has planned its route.</summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// The next runway on the way of <paramref name="follow"/> that is not among <paramref name="past"/>: the one whose bar the follower
    /// holds at, else the first its way leads to (<see cref="FollowWay"/>) that it has not entered, else, with no way to read, the one
    /// of the next bar ahead along its taxiway. Null with none.
    /// </summary>
    internal static RunwayIdentifier? NextRunwayOnFollow(
        AircraftState aircraft,
        FollowingPhase follow,
        IReadOnlyList<RunwayIdentifier> past,
        DispatchContext ctx
    )
    {
        if (ResolvedLayout(aircraft, ctx.GroundLayout) is not { } layout)
        {
            return null;
        }

        RunwayIdentifier? held = aircraft.Phases?.CurrentPhase is HoldingShortPhase hold ? HoldingShortPhase.CrossingBarRunway(hold.HoldShort) : null;
        IEnumerable<RunwayIdentifier?> onTheWay = FollowWay(aircraft, follow, layout, ctx) is { } way
            ? way.Select(static edge => edge.ToNode.Type == GroundNodeType.RunwayHoldShort ? edge.ToNode.RunwayId : null)
            : [NextBarRunway(aircraft, layout)];
        foreach (RunwayIdentifier? candidate in onTheWay.Prepend(held))
        {
            if ((candidate is { } runway) && !past.Any(runway.Overlaps) && !follow.HasEnteredRunway(aircraft, layout, runway))
            {
                return runway;
            }
        }

        return null;
    }

    /// <summary>
    /// A <c>CROSS</c> of <paramref name="runway"/> to the follower on its way: the runway joins the follow's crossing clearance and every
    /// hold short of it goes. The answer, naming the runway as the bar's release does.
    /// </summary>
    internal static string ClearFollowAcross(AircraftState aircraft, FollowingPhase follow, RunwayIdentifier runway, DispatchContext ctx)
    {
        follow.ClearToCross(runway);
        LiftRunwayHoldShort(aircraft, runway);
        return DescribeHoldShortRelease(aircraft, runway.ToString(), ResolvedLayout(aircraft, ctx.GroundLayout), ctx.ActiveRunways);
    }

    /// <summary>
    /// The way the follow would take from here: to the lead's path and along it from there; the lead's path alone when the follower
    /// cannot join it from where it is. Null with no lead path to read.
    /// </summary>
    private static IReadOnlyList<DirectionalEdge>? FollowWay(
        AircraftState aircraft,
        FollowingPhase follow,
        AirportGroundLayout layout,
        DispatchContext ctx
    ) =>
        ctx.FindAircraft?.Invoke(follow.TargetCallsign) is { } lead
            ? WayBehind(aircraft, lead, layout, () => NeighbourCandidate.OnGround(ctx.ListAircraft?.Invoke()))
            : null;

    /// <summary>
    /// The way from where the aircraft is to the path of <paramref name="lead"/> and along it (<see cref="FollowWay"/>), planned past
    /// <paramref name="others"/>.
    /// </summary>
    private static IReadOnlyList<DirectionalEdge>? WayBehind(
        AircraftState aircraft,
        AircraftState lead,
        AirportGroundLayout layout,
        Func<IReadOnlyList<NeighbourCandidate>> others
    )
    {
        FollowRoutePlan plan = FollowRoutePlanner.Plan(layout, aircraft, lead, others);
        return plan is FollowRoutePlan.Joinable joinable
            ? [.. joinable.PathToMerge.Segments.Select(static segment => segment.Edge), .. joinable.LeadPathFromMerge]
            : FollowRoutePlanner.LeadPathOf(layout, lead, aircraft);
    }

    /// <summary>The runway of the next bar ahead along the aircraft's taxiway; null with none.</summary>
    private static RunwayIdentifier? NextBarRunway(AircraftState aircraft, AirportGroundLayout layout) =>
        (aircraft.Ground.CurrentTaxiway is { } taxiway) && (FirstBarAhead(aircraft, layout, taxiway) is { } walk) ? walk[^1].RunwayId : null;
}
