using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.ControllerAi.Gates;

/// <summary>Where on the runway a departure's takeoff roll starts, the earliest it can, and how far apart two starts lie.</summary>
/// <param name="AlongFt">Feet from the pavement end the runway is used from.</param>
/// <param name="EarliestSeconds">Seconds from the clearance to the earliest start of the roll.</param>
internal readonly record struct RollStart(double AlongFt, double EarliestSeconds)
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
        bool inPosition =
            (departure.Phases?.CurrentPhase is LineUpPhase or LinedUpAndWaitingPhase)
            || RunwayOccupancy.OccupiesSurface(RunwayOccupancy.Classify(departure, inputs.Runway, inputs.Layout)?.Kind);
        LatLon? bar = inPosition ? null : DepartureBar(departure, inputs);
        bool linedUp = (departure.Phases?.CurrentPhase is LinedUpAndWaitingPhase) || RunwayOccupancy.IsOnPavement(departure, inputs.Runway);
        double advanceFt = (bar is null) && linedUp ? 0 : LineUpAdvanceFt;
        double alongFt = GateTraffic.AlongFt(bar ?? departure.Position, inputs.Runway) + advanceFt;
        return new RollStart(alongFt, GateTiming.EarliestRollStartSeconds(inPosition));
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
    private static LatLon? DepartureBar(AircraftState departure, GateInputs inputs)
    {
        if (inputs.Layout is not { } layout)
        {
            return null;
        }

        HoldShortPoint? bar = departure.Ground.AssignedTaxiRoute?.HoldShortPoints.Find(point =>
            (point.Reason == HoldShortReason.DestinationRunway) && RunwayOccupancy.IsBarOf(layout, point.NodeId, inputs.Runway)
        );
        return bar is null ? null : layout.Nodes[bar.NodeId].Position;
    }
}
