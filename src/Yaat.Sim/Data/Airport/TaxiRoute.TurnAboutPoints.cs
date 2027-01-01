namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Where a route turns about on open taxiway: a point off the graph that it runs out to and comes straight back from, as an aircraft
/// getting clear of a runway before it taxis back over it does.
/// </summary>
public sealed partial class TaxiRoute
{
    /// <summary>
    /// Whether <paramref name="nodeId"/> is a point the route turns about at: a virtual node whose way in starts at the node its way
    /// out ends at. False for every node of the layout, for a virtual node the route starts or ends at, and for one it passes on through.
    /// </summary>
    public bool IsTurnAboutPoint(int nodeId)
    {
        // Asked several times a tick, nearly always about a node of the layout, so that is answered first and the walk allocates nothing.
        if (nodeId >= 0)
        {
            return false;
        }

        for (int i = 0; i + 1 < Segments.Count; i++)
        {
            if ((Segments[i].ToNodeId == nodeId) && (Segments[i + 1].FromNodeId == nodeId) && (Segments[i].FromNodeId == Segments[i + 1].ToNodeId))
            {
                return true;
            }
        }

        return false;
    }
}
