namespace Yaat.Sim.Data.Airport;

/// <summary>
/// The connected components of an airport ground layout's non-runway graph — every edge that is not a runway centerline and
/// every arc — as the layout validator's connectivity check and the Airport Editor's disconnected-stand list both read it.
/// </summary>
public static class LayoutComponents
{
    /// <summary>
    /// The node ids of each component, the largest first: by node count descending, then by smallest node id, so a tie
    /// between two equal components always resolves the same way for every reader.
    /// </summary>
    /// <param name="layout">The layout.</param>
    /// <returns>The components; empty when no non-runway edge or arc joins two nodes.</returns>
    public static List<HashSet<int>> Of(AirportGroundLayout layout)
    {
        Dictionary<int, HashSet<int>> adjacency = Adjacency(layout);
        var seen = new HashSet<int>();
        var components = new List<HashSet<int>>();
        foreach (int start in adjacency.Keys)
        {
            if (!seen.Add(start))
            {
                continue;
            }

            HashSet<int> component = Walk(adjacency, start);
            seen.UnionWith(component);
            components.Add(component);
        }

        return
        [
            .. components
                .Select(component => (Component: component, Smallest: component.Min()))
                .OrderByDescending(entry => entry.Component.Count)
                .ThenBy(entry => entry.Smallest)
                .Select(entry => entry.Component),
        ];
    }

    /// <summary>
    /// The node ids of the component every reader treats as the main graph: the first of <see cref="Of"/>, or none when the
    /// layout joins no two nodes.
    /// </summary>
    /// <param name="layout">The layout.</param>
    /// <returns>The largest component's node ids.</returns>
    public static HashSet<int> Largest(AirportGroundLayout layout)
    {
        List<HashSet<int>> components = Of(layout);
        return (components.Count > 0) ? components[0] : [];
    }

    private static Dictionary<int, HashSet<int>> Adjacency(AirportGroundLayout layout)
    {
        var adjacency = new Dictionary<int, HashSet<int>>();
        foreach (GroundEdge edge in layout.Edges.Where(edge => !edge.IsRunwayCenterline))
        {
            Join(adjacency, edge.Nodes[0].Id, edge.Nodes[1].Id);
        }

        foreach (GroundArc arc in layout.Arcs)
        {
            Join(adjacency, arc.Nodes[0].Id, arc.Nodes[1].Id);
        }

        return adjacency;
    }

    private static void Join(Dictionary<int, HashSet<int>> adjacency, int from, int to)
    {
        if (!adjacency.TryGetValue(from, out HashSet<int>? fromNeighbours))
        {
            fromNeighbours = [];
            adjacency[from] = fromNeighbours;
        }

        if (!adjacency.TryGetValue(to, out HashSet<int>? toNeighbours))
        {
            toNeighbours = [];
            adjacency[to] = toNeighbours;
        }

        fromNeighbours.Add(to);
        toNeighbours.Add(from);
    }

    private static HashSet<int> Walk(Dictionary<int, HashSet<int>> adjacency, int start)
    {
        var component = new HashSet<int> { start };
        var queue = new Queue<int>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            if (!adjacency.TryGetValue(queue.Dequeue(), out HashSet<int>? neighbours))
            {
                continue;
            }

            foreach (int neighbour in neighbours)
            {
                if (component.Add(neighbour))
                {
                    queue.Enqueue(neighbour);
                }
            }
        }

        return component;
    }
}
