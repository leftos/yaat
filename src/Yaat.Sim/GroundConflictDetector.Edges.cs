namespace Yaat.Sim;

/// <summary>
/// What kind of wait an edge of the pass's wait-for graph is (<see cref="WaitEdge"/>). The wait graph records it on each edge;
/// nothing reads it yet, so the cycle search and every limit treat every edge alike.
/// </summary>
internal enum EdgeKind
{
    /// <summary>
    /// A stop no order chose: against a stopped, parked, held or resting aircraft (the closing trail band against a stationary
    /// obstacle included), a tug move against a parked neighbour, two aircraft closing head-on off the graph, a stand wait.
    /// </summary>
    Hard,

    /// <summary>A limit for trailing a moving blocker: from the trail rule, or the closing trail band against a mover.</summary>
    Trail,

    /// <summary>A stop whose holder an order chose: the ground priority order, the mutual-stop holder, the convergence holder.</summary>
    Priority,
}

/// <summary>One edge of the pass's wait-for graph: <paramref name="Waiter"/> stopped for <paramref name="Blocker"/>.</summary>
/// <param name="Waiter">The aircraft the stop was set for.</param>
/// <param name="Blocker">The aircraft it stops for (<c>LimitCause.Other</c>).</param>
/// <param name="Kind">What kind of wait the stop is.</param>
internal readonly record struct WaitEdge(AircraftState Waiter, AircraftState Blocker, EdgeKind Kind);

/// <summary>The edge kinds the detector's limits are noted with.</summary>
public static partial class GroundConflictDetector
{
    /// <summary>The reason an outline sweep's stop gives (<see cref="TugMoveLimit"/>, the taxier-past-tow hold).</summary>
    private const string OutlineStopReason = "outline stop";

    /// <summary>
    /// The edge kind of a closing limit (<see cref="ComputeClosingLimit"/>) computed against an obstacle in
    /// <paramref name="obstacleState"/>, the same for one result wherever it is applied: an outline sweep's stop (a tug move
    /// against a parked neighbour, a taxier held for a tow) is <see cref="EdgeKind.Hard"/>; a trail band limit
    /// (<see cref="TrailBandLimit"/>) is <see cref="EdgeKind.Hard"/> against a stationary obstacle (stopped, parked, held or
    /// resting: <see cref="MovementState.Stationary"/>, the state the closing pair was judged with) and
    /// <see cref="EdgeKind.Trail"/> against a mover.
    /// </summary>
    private static EdgeKind ClosingEdgeKind(string reason, MovementState obstacleState) =>
        string.Equals(reason, OutlineStopReason, StringComparison.Ordinal) || (obstacleState == MovementState.Stationary)
            ? EdgeKind.Hard
            : EdgeKind.Trail;
}
