using Yaat.Sim.Simulation;

namespace Yaat.Sim.Data.SectorSlices;

/// <summary>
/// One vertical shelf of a sector shape: an exterior ring between a floor and a ceiling in hundreds of feet, 0 being SFC and
/// 999 UNL.
/// </summary>
public sealed class SectorShelf(int minAlt, int maxAlt, IReadOnlyList<LatLon> ring)
{
    /// <summary>The ceiling value that means no ceiling.</summary>
    public const int Unlimited = 999;

    private readonly LatLonBounds _bounds = LatLonBounds.FromRings([ring]);

    /// <summary>The floor in hundreds of feet MSL.</summary>
    public int MinAlt { get; } = minAlt;

    /// <summary>The ceiling in hundreds of feet MSL; <see cref="Unlimited"/> for none.</summary>
    public int MaxAlt { get; } = maxAlt;

    /// <summary>The exterior ring.</summary>
    public IReadOnlyList<LatLon> Ring { get; } = ring;

    /// <summary>True when the point lies inside the exterior ring.</summary>
    public bool Contains(LatLon point) => (!_bounds.ExcludesPoint(point)) && (GeoMath.PointInRing(point, Ring));

    /// <summary>True when the altitude lies in the band, both ends inclusive; an unlimited ceiling holds every altitude above the floor.</summary>
    public bool Holds(double altitudeFt) => (altitudeFt >= MinAlt * 100.0) && ((MaxAlt == Unlimited) || (altitudeFt <= MaxAlt * 100.0));
}

/// <summary>One sector of an area: its default owner and its shelves, one list for a center sector or one per flow for a TRACON one.</summary>
/// <param name="Name">The vZOA sector name.</param>
/// <param name="Owner">The vNAS position that owns it by default.</param>
/// <param name="Shelves">A center sector's shelves; empty for a TRACON sector.</param>
/// <param name="ShelvesByFlow">A TRACON sector's shelves by flow name; empty for a center sector.</param>
public sealed record SectorDefinition(
    string Name,
    SectorOwner Owner,
    IReadOnlyList<SectorShelf> Shelves,
    IReadOnlyDictionary<string, IReadOnlyList<SectorShelf>> ShelvesByFlow
)
{
    /// <summary>
    /// The shelves for a flow: a center sector's shelves when the flow is null, else the TRACON shape for the flow, empty when
    /// it has none.
    /// </summary>
    public IReadOnlyList<SectorShelf> ShelvesFor(string? flow)
    {
        if (flow is null)
        {
            return Shelves;
        }

        return ShelvesByFlow.TryGetValue(flow, out IReadOnlyList<SectorShelf>? shelves) ? shelves : [];
    }
}

/// <summary>One vZOA area: its sectors and, for a TRACON area, the rules that pick its flow and the flow used when none matches.</summary>
/// <param name="Name">The vZOA area name.</param>
/// <param name="Kind">Center or TRACON.</param>
/// <param name="DefaultFlow">A TRACON area's flow when no rule matches; null for a center area.</param>
/// <param name="FlowRules">A TRACON area's flow rules, first match wins; empty for a center area.</param>
/// <param name="Sectors">The area's sectors.</param>
public sealed record SectorArea(
    string Name,
    SectorAreaKind Kind,
    string? DefaultFlow,
    IReadOnlyList<SectorFlowRule> FlowRules,
    IReadOnlyList<SectorDefinition> Sectors
)
{
    /// <summary>
    /// The flow a TRACON area uses: the flow of its first rule that matches the room's active runways, else its default flow;
    /// null for a center area.
    /// </summary>
    /// <param name="runways">The room's active runways.</param>
    public string? FlowFor(ActiveRunways runways)
    {
        if (Kind == SectorAreaKind.Center)
        {
            return null;
        }

        foreach (SectorFlowRule rule in FlowRules)
        {
            if (rule.Matches(runways))
            {
                return rule.Flow;
            }
        }

        return DefaultFlow;
    }
}
