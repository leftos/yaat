using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Commands;

// The ground-graph path a deferred push would tow along, which a BEHIND judges as the route of a deferred TAXI.
public static partial class GroundCommandHandler
{
    /// <summary>
    /// The path a <c>PUSH</c>, <c>PUSHF</c> or <c>PUSHP</c> would tow <paramref name="aircraft"/> along from where it stands, as a
    /// route on the ground graph: from the node the tow starts from (<see cref="TowStartNode"/>)
    /// to the node nearest where the tow would end. The end is the node the push's goal names (the taxiway's exit node,
    /// the spot, the stand), its marked point, or, for a goal that names
    /// neither (a straight-back push, a facing), where the planned tow ends (<see cref="TugMovePlanner.Plan"/>); for a
    /// <c>PUSHP</c>, the stop past the named point. Nothing is installed. Null when the push is refused by its target or its
    /// planner, or no graph route joins the two nodes.
    /// </summary>
    internal static TaxiRoute? PreviewPushPath(
        AircraftState aircraft,
        ParsedCommand push,
        AirportGroundLayout layout,
        Func<IReadOnlyList<AircraftState>>? listAircraft
    )
    {
        LatLon? end = push switch
        {
            PushbackCommand pushback => PushEndOf(aircraft, pushback, layout, listAircraft),
            PushbackPastCommand past => ResolvePushPast(layout, past, aircraft.Position, aircraft.AircraftType).Stop?.StopAt,
            _ => null,
        };
        return (end is { } point) ? GraphPathTo(aircraft, layout, point) : null;
    }

    /// <summary>
    /// Where a <c>PUSH</c> would end (<see cref="PreviewPushPath"/>): its goal's node or point, else the end of its planned tow;
    /// null when the push resolves to no target or plans no tow.
    /// </summary>
    private static LatLon? PushEndOf(
        AircraftState aircraft,
        PushbackCommand push,
        AirportGroundLayout layout,
        Func<IReadOnlyList<AircraftState>>? listAircraft
    )
    {
        if (ResolvePushTarget(aircraft, push, layout).Target is not { } target)
        {
            return null;
        }

        if ((target.Goal.Node?.Position ?? target.Goal.Point) is { } goalPoint)
        {
            return goalPoint;
        }

        TugPlan? plan = TugMovePlanner.Plan(layout, PushRequestFor(aircraft, push, target, layout, listAircraft), out _);
        return plan?.End.Position;
    }

    /// <summary>
    /// The node a tow of <paramref name="aircraft"/> starts from: its own stand's node while it is still on it
    /// (<see cref="StartsOnOwnStand"/>), since a stand's node can share its position with another stand's, else the node nearest it.
    /// </summary>
    private static GroundNode? TowStartNode(AircraftState aircraft, AirportGroundLayout layout) =>
        (StartsOnOwnStand(aircraft) && (aircraft.Ground.ParkingSpot is { } stand) ? layout.FindParkingByName(stand) : null)
        ?? layout.FindNearestNode(aircraft.Position);

    /// <summary>
    /// The graph route from the node the tow starts from (<see cref="TowStartNode"/>) to the node nearest <paramref name="end"/>; no segments when
    /// they are one node, null when either is missing or no route joins them.
    /// </summary>
    private static TaxiRoute? GraphPathTo(AircraftState aircraft, AirportGroundLayout layout, LatLon end)
    {
        if ((TowStartNode(aircraft, layout) is not { } from) || (layout.FindNearestNode(end) is not { } to))
        {
            return null;
        }

        if (from.Id == to.Id)
        {
            return new TaxiRoute { Segments = [], HoldShortPoints = [] };
        }

        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        WakeTurbulenceData.WakeClass wakeClass = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category);
        return TaxiPathfinder.FindRoute(layout, from.Id, to.Id, category, wakeClass);
    }
}
