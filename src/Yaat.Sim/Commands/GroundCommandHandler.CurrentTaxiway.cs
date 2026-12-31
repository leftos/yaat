using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;

namespace Yaat.Sim.Commands;

/// <summary>
/// The taxiway an aircraft occupies, and the clearance read from it: a taxiway put in front of a path that does not name it.
/// </summary>
public static partial class GroundCommandHandler
{
    /// <summary>
    /// The taxiway the aircraft occupies, prepended to the cleared path — the fallback start when the path as
    /// cleared does not resolve. Null unless the start node lies on <see cref="AircraftGroundOps.CurrentTaxiway"/>
    /// (a stale value never injects a phantom leg) and that taxiway joins the first cleared one at a junction or meets it
    /// straight over a runway: from OAK's D, <c>TAXI F</c> reads as <c>TAXI D F</c>, over 15/33, which stays held short of
    /// until cleared.
    /// </summary>
    private static TaxiCommand? CurrentTaxiwayPrepend(AirportGroundLayout groundLayout, string? occupiedTaxiway, TaxiCommand taxi)
    {
        if ((occupiedTaxiway is null) || !CanLead(taxi, occupiedTaxiway))
        {
            return null;
        }

        return Meets(groundLayout, occupiedTaxiway, taxi.Path[0]) ? WithLeadTaxiway(taxi, occupiedTaxiway) : null;
    }

    /// <summary>Whether the two taxiways share a junction or meet straight over a runway.</summary>
    private static bool Meets(AirportGroundLayout groundLayout, string fromTaxiway, string toTaxiway) =>
        SharesDirectJunction(groundLayout, fromTaxiway, toTaxiway) || MeetsStraightOverRunway(groundLayout, fromTaxiway, toTaxiway);

    /// <summary>
    /// The taxiway the aircraft occupies: <see cref="AircraftGroundOps.CurrentTaxiway"/> when the start node lies on it
    /// (a stale value — the aircraft has since left that taxiway — never counts as the taxiway it stands on), else the
    /// taxiway whose line the aircraft's position projects onto, within <see cref="RampLaneReposition.CurrentLaneMaxFt"/>:
    /// an aircraft standing on pavement whose current taxiway was never set still occupies it (issue #454). An aircraft on
    /// a stand (its start node is the parking node, or it is still recorded as parked) occupies no taxiway, however
    /// close the stand sits to one.
    ///
    /// <para>The projection is the ground code's own nearest-edge lookup, so fillet arcs, runway centerlines and RAMP
    /// edges are not candidates; an edge whose name is blank is no taxiway, and a ramp taxilane is no taxiway the
    /// controller cleared — an aircraft standing on one (a spot or stand whose nearest edge is the lane hanging off it)
    /// occupies nothing, and the clearance's own route is left to resolve as it always did. A virtual start node — one
    /// not in the layout graph — lies on a layout edge, and the projection names that edge.</para>
    /// </summary>
    private static string? OccupiedTaxiway(AircraftState aircraft, GroundNode startNode, AirportGroundLayout groundLayout)
    {
        bool onStand = (startNode.Type is GroundNodeType.Parking) || (aircraft.Ground.ParkingSpot is not null);
        if (!onStand && (MovementTaxiwayLookup.MidEdge(groundLayout, aircraft.Position) is { } midEdgeTaxiway))
        {
            return midEdgeTaxiway;
        }

        if ((aircraft.Ground.CurrentTaxiway is { Length: > 0 } currentTwy) && startNode.Edges.Any(e => e.MatchesTaxiway(currentTwy)))
        {
            return currentTwy;
        }

        return onStand ? null : MovementTaxiwayLookup.Nearest(groundLayout, aircraft.Position);
    }

    /// <summary>
    /// <paramref name="taxi"/> with <paramref name="taxiway"/> put in front of its path, or null when the path is
    /// empty, already starts with it, or the two taxiways share no direct junction node. A pair that meets only across a
    /// runway (SFO M↔H across 01L/19R, zero shared nodes) is null here: this is the lead of an aircraft holding short of
    /// <paramref name="taxiway"/>, whose leg may cross no runway, and nothing else crosses for a clearance that names only
    /// one of the two. <see cref="CurrentTaxiwayPrepend"/> alone also takes a pair that meets straight over a runway.
    /// </summary>
    private static TaxiCommand? PrependTaxiwayJoiningPath(AirportGroundLayout groundLayout, TaxiCommand taxi, string taxiway) =>
        CanLead(taxi, taxiway) && SharesDirectJunction(groundLayout, taxiway, taxi.Path[0]) ? WithLeadTaxiway(taxi, taxiway) : null;

    /// <summary>Whether <paramref name="taxi"/> names a path that does not already start with <paramref name="taxiway"/>.</summary>
    private static bool CanLead(TaxiCommand taxi, string taxiway) =>
        (taxi.Path.Count > 0) && !taxi.Path[0].Equals(taxiway, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <paramref name="taxi"/> led by <paramref name="taxiway"/>. No hint was given for it: a null hint keeps PathTurnHints
    /// index-aligned with Path, and the controller's hint on the first cleared taxiway becomes the turn from
    /// <paramref name="taxiway"/> onto it.
    /// </summary>
    private static TaxiCommand WithLeadTaxiway(TaxiCommand taxi, string taxiway) =>
        taxi with
        {
            Path = [taxiway, .. taxi.Path],
            PathTurnHints = taxi.PathTurnHints is null ? null : [null, .. taxi.PathTurnHints],
        };

    /// <summary>
    /// True when a single graph node carries edges on both <paramref name="fromTaxiway"/> and
    /// <paramref name="toTaxiway"/> — i.e. the two taxiways meet at a direct junction the explicit
    /// pathfinder can turn through (mirrors <c>SegmentExpander.FindJunctionCandidates</c>). False when
    /// they meet only across a runway (separate "X - RWY" / "Y - RWY" crossing arcs, no shared node):
    /// see <see cref="MeetsStraightOverRunway"/>.
    /// </summary>
    private static bool SharesDirectJunction(AirportGroundLayout groundLayout, string fromTaxiway, string toTaxiway)
    {
        foreach (GroundNode node in groundLayout.GetNodesOnTaxiway(fromTaxiway))
        {
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.MatchesTaxiway(toTaxiway))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// True when the pathfinder crosses a runway straight over from <paramref name="fromTaxiway"/> onto
    /// <paramref name="toTaxiway"/> for a clearance naming both: OAK's D and F over 15/33, or a pair the airport declares. A pair it
    /// builds no straight-over leg for (MIA's L11 and M11) does not count: its route would run along the runway's centreline.
    /// </summary>
    private static bool MeetsStraightOverRunway(AirportGroundLayout groundLayout, string fromTaxiway, string toTaxiway) =>
        SegmentExpander.FindStraightOver(groundLayout, fromTaxiway, toTaxiway, SearchContext.ResolveCrossingPairs(groundLayout)) is { Leg: not null };
}
