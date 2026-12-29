using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>Router routes on a real layout, for tests of route geometry.</summary>
internal static class RouterRoutes
{
    /// <summary>The router's route from the lowest-numbered stand it can leave to the lowest-numbered runway hold-short bar.</summary>
    public static TaxiRoute StandToRunway(AirportGroundLayout layout) =>
        Nodes(layout, GroundNodeType.Parking)
            .SelectMany(_ => Nodes(layout, GroundNodeType.RunwayHoldShort), (stand, bar) => Between(layout, stand, bar))
            .OfType<TaxiRoute>()
            .First();

    /// <summary>The layout's nodes of one type, by number.</summary>
    public static IEnumerable<GroundNode> Nodes(AirportGroundLayout layout, GroundNodeType type) =>
        layout.Nodes.Values.Where(node => node.Type == type).OrderBy(node => node.Id);

    /// <summary>The router's route for a large jet from one node to another; null when there is none.</summary>
    public static TaxiRoute? Between(AirportGroundLayout layout, GroundNode from, GroundNode to) =>
        TaxiPathfinder.FindRoute(layout, from.Id, to.Id, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large) is { Segments.Count: > 0 } route
            ? route
            : null;
}
