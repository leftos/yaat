using Yaat.Sim.Simulation;

namespace Yaat.Sim.Data.SectorSlices;

/// <summary>
/// The ARTCC sector slices loaded from <c>Data/ARTCCs/{ARTCC}/SectorSlices/index.json</c>: which sector shelves, with their
/// default owners, hold a point, using each TRACON area's flow picked from the room's active runways.
/// </summary>
public sealed class SectorSliceCatalog(IReadOnlyList<SectorArea> areas, IReadOnlyList<string> warnings)
{
    /// <summary>A catalog with no areas.</summary>
    public static SectorSliceCatalog Empty { get; } = new([], []);

    /// <summary>The loaded areas, center and TRACON.</summary>
    public IReadOnlyList<SectorArea> Areas { get; } = areas;

    /// <summary>One line per index entry, feature or rule the loader skipped.</summary>
    public IReadOnlyList<string> Warnings { get; } = warnings;

    /// <summary>
    /// Every slice whose ring holds the point, at any altitude, highest first: center sectors always, each TRACON sector by its
    /// area's flow.
    /// </summary>
    public IReadOnlyList<SectorSlice> SlicesAt(LatLon point, ActiveRunways runways) => Collect(new SliceQuery(point, null), runways);

    /// <summary>Every slice whose ring holds the point and whose band holds the altitude (feet MSL, both ends inclusive), highest first.</summary>
    public IReadOnlyList<SectorSlice> SlicesAt(LatLon point, ActiveRunways runways, double altitudeFt) =>
        Collect(new SliceQuery(point, altitudeFt), runways);

    private List<SectorSlice> Collect(SliceQuery query, ActiveRunways runways)
    {
        var slices = new List<SectorSlice>();
        foreach (SectorArea area in Areas)
        {
            string? flow = area.FlowFor(runways);
            foreach (SectorDefinition sector in area.Sectors)
            {
                AddContaining(slices, area, sector, flow, query);
            }
        }

        slices.Sort(CompareHighestFirst);
        return slices;
    }

    private static void AddContaining(List<SectorSlice> slices, SectorArea area, SectorDefinition sector, string? flow, SliceQuery query)
    {
        foreach (SectorShelf shelf in sector.ShelvesFor(flow))
        {
            if (!shelf.Contains(query.Point))
            {
                continue;
            }

            var slice = new SectorSlice(area.Name, area.Kind, sector.Name, sector.Owner, shelf.MinAlt, shelf.MaxAlt, flow, shelf.Ring);
            if ((query.AltitudeFt is double altitude) && (!slice.Holds(altitude)))
            {
                continue;
            }

            slices.Add(slice);
        }
    }

    private static int CompareHighestFirst(SectorSlice a, SectorSlice b)
    {
        int byCeiling = b.MaxAlt.CompareTo(a.MaxAlt);
        if (byCeiling != 0)
        {
            return byCeiling;
        }

        int byFloor = b.MinAlt.CompareTo(a.MinAlt);
        if (byFloor != 0)
        {
            return byFloor;
        }

        int byArea = string.CompareOrdinal(a.AreaName, b.AreaName);
        return byArea != 0 ? byArea : string.CompareOrdinal(a.SectorName, b.SectorName);
    }

    private readonly record struct SliceQuery(LatLon Point, double? AltitudeFt);
}
