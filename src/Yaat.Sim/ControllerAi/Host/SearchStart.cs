using Yaat.ControllerAi.Routes;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// Where the search for another route than the router's sets out for an aircraft that may stand off the map's nodes: a map node, the move
/// it may not set out with, and whether the leg from where it stands (<see cref="TaxiApproachLeg"/>) goes back in front of the route found.
/// An aircraft standing mid-way along a taxiway is never turned back over it.
/// </summary>
/// <param name="NodeId">The map node the search runs from.</param>
/// <param name="NotFirst">The move back over the edge the aircraft stands on; null when nothing holds it to one way.</param>
/// <param name="PutsLegBack">Whether the route found starts off the node, with the leg from the aircraft to it.</param>
internal sealed record SearchStart(int NodeId, (int From, int To)? NotFirst, bool PutsLegBack)
{
    /// <summary>The first segment of <paramref name="route"/> that starts on a node of <paramref name="layout"/>; null when none does.</summary>
    /// <param name="layout">The airport ground layout.</param>
    /// <param name="route">The route.</param>
    /// <returns>The segment.</returns>
    public static TaxiRouteSegment? FirstOnTheMap(AirportGroundLayout layout, TaxiRoute route) =>
        route.Segments.FirstOrDefault(segment => layout.Nodes.ContainsKey(segment.FromNodeId));

    /// <summary>
    /// The start for a search that replaces <paramref name="route"/>. The router may start a light type's route at the end of the edge
    /// behind the aircraft, to turn it about; the search then runs from the other end, so that "back" is always away from the end ahead.
    /// </summary>
    /// <param name="aircraft">The aircraft that is to taxi.</param>
    /// <param name="layout">The ground it stands on.</param>
    /// <param name="route">The route to replace.</param>
    /// <param name="first">Its first segment on the map (<see cref="FirstOnTheMap"/>).</param>
    /// <returns>The start.</returns>
    public static SearchStart From(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route, TaxiRouteSegment first)
    {
        int node = first.FromNodeId;
        bool offTheMap = !ReferenceEquals(first, route.Segments[0]);
        if ((layout.FindMidEdgeTaxiStart(aircraft.Position) is not { } under) || !under.HasNode(node))
        {
            return new SearchStart(node, null, offTheMap);
        }

        int other = under.OtherNodeId(node);
        if (IsBehind(aircraft, layout.Nodes[node]))
        {
            return new SearchStart(other, (other, node), true);
        }

        return new SearchStart(node, (node, other), offTheMap);
    }

    /// <summary>
    /// Whether <paramref name="route"/> turns the aircraft about as it sets out on the map: the leg from the aircraft to its first node
    /// is not judged.
    /// </summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="layout">The ground it stands on.</param>
    /// <param name="route">The route from where it stands.</param>
    /// <returns>False for a route with nothing to drive on the map.</returns>
    public static bool TurnsAbout(AircraftState aircraft, AirportGroundLayout layout, TaxiRoute route) =>
        (FirstOnTheMap(layout, route) is { } first)
        && RerouteBounds.TurnsAbout(
            PictureBuilder.DirectionOf(aircraft.TrueHeading),
            PictureBuilder.DirectionOf(new TrueHeading(first.Edge.DepartureBearing))
        );

    /// <summary>
    /// The cheapest route from this start under <paramref name="request"/>, with the leg from the aircraft in front where this start puts it
    /// back (without it when <see cref="TaxiApproachLeg.Prepend"/> refuses the leg for the way the route leaves the node). Null when there is
    /// none, or when the aircraft, held to one way by a move it may not start with or standing off the node, would turn about to set out on it.
    /// </summary>
    /// <param name="aircraft">The aircraft that is to taxi.</param>
    /// <param name="layout">The ground it stands on.</param>
    /// <param name="request">The goal and what the route is held to; its first forbidden move is this start's.</param>
    /// <returns>The route.</returns>
    public TaxiRoute? Search(AircraftState aircraft, AirportGroundLayout layout, NearestGoalRequest request)
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        WakeTurbulenceData.WakeClass wakeClass = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category);
        NearestGoalRequest held = request with { ForbiddenFirstMove = NotFirst };
        TaxiRoute? route = TaxiPathfinder.FindRouteToNearestGoal(layout, NodeId, category, wakeClass, held)?.Route;
        // Judged before the leg goes back: the leg sets out toward the node, and would hide that the route turns about there.
        bool mayNotTurnAbout = (NotFirst is not null) || PutsLegBack;
        if ((route is null) || (mayNotTurnAbout && TurnsAbout(aircraft, layout, route)))
        {
            return null;
        }

        return PutsLegBack
            ? TaxiApproachLeg.Prepend(layout, aircraft.Position, aircraft.TrueHeading, route, AircraftLength.ResolveFt(aircraft.AircraftType))
            : route;
    }

    private static bool IsBehind(AircraftState aircraft, GroundNode node) =>
        GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, GeoMath.BearingTo(aircraft.Position, node.Position)) > 90.0;
}
