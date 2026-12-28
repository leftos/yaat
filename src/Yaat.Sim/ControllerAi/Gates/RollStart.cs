using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>Where on the runway a departure's takeoff roll starts, the earliest and the latest it can, and how far apart two starts lie.</summary>
/// <param name="AlongFt">Feet from the pavement end the runway is used from.</param>
/// <param name="EarliestSeconds">Seconds from the clearance to the earliest start of the roll.</param>
/// <param name="LatestSeconds">
/// Seconds from the clearance to the latest start of the roll; positive infinity for a departure whose way to the runway is not known.
/// </param>
internal readonly record struct RollStart(double AlongFt, double EarliestSeconds, double LatestSeconds)
{
    /// <summary>Starts no farther apart than this are the same start (7110.65 3-9-7.a.3 NOTE, 3-9-7.b.2).</summary>
    private const double SameStartFt = 500;

    /// <summary>How far down the runway the roll begins after a 90 degree entry turns onto the centreline, a turn of 100 ft radius.</summary>
    private const double LineUpAdvanceFt = 100;

    /// <summary>
    /// The roll start of <paramref name="departure"/>: from where it is when on the runway or with no route to it, else abeam the
    /// departure runway's bar on its taxi route. A start taken from the bar or from off the runway lies
    /// <see cref="LineUpAdvanceFt"/> farther on, where the roll begins once lined up, as a recorded start does.
    /// </summary>
    public static RollStart Of(AircraftState departure, GateInputs inputs)
    {
        Phase? phase = departure.Phases?.CurrentPhase;
        bool inPosition =
            (phase is LineUpPhase or LinedUpAndWaitingPhase)
            || RunwayOccupancy.OccupiesSurface(RunwayOccupancy.Classify(departure, inputs.Runway, inputs.Layout)?.Kind);
        LatLon? bar = inPosition ? null : DepartureBar(departure, inputs)?.Position;
        bool linedUp = (phase is LinedUpAndWaitingPhase) || RunwayOccupancy.IsOnPavement(departure, inputs.Runway);
        double advanceFt = (bar is null) && linedUp ? 0 : LineUpAdvanceFt;
        double alongFt = GateTraffic.AlongFt(bar ?? departure.Position, inputs.Runway) + advanceFt;
        return new RollStart(alongFt, GateTiming.EarliestRollStartSeconds(inPosition), LatestSecondsOf(departure, inPosition, inputs));
    }

    /// <summary>One still lining up can take as long as from the hold short, and one not at its bar yet has the taxi to it as well.</summary>
    private static double LatestSecondsOf(AircraftState departure, bool inPosition, GateInputs inputs)
    {
        bool established = inPosition && (departure.Phases?.CurrentPhase is not LineUpPhase);
        double latestSeconds = GateTiming.LatestRollStartSeconds(established, inputs.LagSeconds);
        return inPosition ? latestSeconds : latestSeconds + SecondsToTheBar(departure, inputs);
    }

    /// <summary>
    /// Seconds of taxi left to the bar the departure enters the runway from, at normal taxi speed: none when it holds at that bar, or
    /// at this runway with no bar for it on its route; positive infinity when the way to the runway is not known: no bar on the route,
    /// or a route driven that does not reach it.
    /// </summary>
    private static double SecondsToTheBar(AircraftState departure, GateInputs inputs)
    {
        var hold = departure.Phases?.CurrentPhase as HoldingShortPhase;
        GroundNode? bar = DepartureBar(departure, inputs);
        if ((hold is not null) && ((bar is null) ? IsHeldForTheRunway(hold.HoldShort, inputs) : (hold.HoldShort.NodeId == bar.Id)))
        {
            return 0;
        }

        if ((bar is null) || (FollowingPhase.DrivenRouteOf(departure) is not { } route))
        {
            return double.PositiveInfinity;
        }

        double taxiKts = CategoryPerformance.TaxiSpeed(AircraftCategorization.Categorize(departure.AircraftType));
        return FeetTo(bar, route, departure.Position) / (taxiKts * GateTiming.KtSecondsToFt);
    }

    /// <summary>Whether <paramref name="hold"/> is at a bar of the runway in use, or is the destination hold that names it.</summary>
    private static bool IsHeldForTheRunway(HoldShortPoint hold, GateInputs inputs) =>
        ((inputs.Layout is { } layout) && RunwayOccupancy.IsBarOf(layout, hold.NodeId, inputs.Runway))
        || (
            (hold is { Reason: HoldShortReason.DestinationRunway, TargetName: { } target })
            && RunwayIdentifier.Parse(target).Overlaps(inputs.Runway.Id)
        );

    /// <summary>
    /// Feet left to <paramref name="bar"/> along the driven <paramref name="route"/>: none once a segment already driven ended at it,
    /// positive infinity when the route does not reach it, as a follow route need not reach the bar of the assigned route.
    /// </summary>
    private static double FeetTo(GroundNode bar, TaxiRoute route, LatLon position)
    {
        int index = route.SegmentIndexAhead(bar.Id);
        if (index != int.MaxValue)
        {
            return route.RemainingDistanceFt(position, index + 1);
        }

        bool passed = route.Segments.Take(route.CurrentSegmentIndex).Any(segment => segment.ToNodeId == bar.Id);
        return passed ? 0 : double.PositiveInfinity;
    }

    /// <summary>
    /// Whether the starts <paramref name="leadAlongFt"/> down <paramref name="leadRunway"/> and <paramref name="alongFt"/> down
    /// <paramref name="runway"/> lie more than <see cref="SameStartFt"/> apart along the lead's runway: the same one, or a parallel.
    /// </summary>
    public static bool AreApart(RunwayInfo leadRunway, double leadAlongFt, RunwayInfo runway, double alongFt) =>
        Math.Abs(GateTraffic.AlongFt(GateTraffic.PointAlong(runway, alongFt), leadRunway) - leadAlongFt) > SameStartFt;

    /// <summary>Whether the roll starts from an intersection of <paramref name="runway"/>, away from its full length.</summary>
    public bool IsFromIntersection(RunwayInfo runway) => AreApart(runway, 0, runway, AlongFt);

    /// <summary>The bar of the runway in use the taxi route ends at; null when its departure bar is another runway's, or it has none.</summary>
    private static GroundNode? DepartureBar(AircraftState departure, GateInputs inputs)
    {
        if (inputs.Layout is not { } layout)
        {
            return null;
        }

        HoldShortPoint? bar = departure.Ground.AssignedTaxiRoute?.HoldShortPoints.Find(point =>
            (point.Reason == HoldShortReason.DestinationRunway) && RunwayOccupancy.IsBarOf(layout, point.NodeId, inputs.Runway)
        );
        return bar is null ? null : layout.Nodes[bar.NodeId];
    }
}
