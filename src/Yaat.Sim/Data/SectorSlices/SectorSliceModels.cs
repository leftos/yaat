using Yaat.Sim.Simulation;

namespace Yaat.Sim.Data.SectorSlices;

/// <summary>Whether a sector area is an en-route (ERAM) center area or a terminal (STARS) TRACON area.</summary>
public enum SectorAreaKind
{
    Center,
    Tracon,
}

/// <summary>Which of an airport's active runways a flow rule looks at.</summary>
public enum SectorFlowRuleUse
{
    /// <summary>Only the airport's active arrival runway ends, and the ends used for both.</summary>
    Arrival,

    /// <summary>The airport's active arrival or departure runway ends.</summary>
    Any,
}

/// <summary>The vNAS position that owns a sector by default.</summary>
/// <param name="Facility">The vNAS facility id the position belongs to (ZOA, NCT, FAT, ...).</param>
/// <param name="PositionId">The vNAS position id.</param>
public sealed record SectorOwner(string Facility, string PositionId);

/// <summary>One rule selecting a TRACON area's flow from a room's active runways.</summary>
/// <param name="Flow">The flow the rule selects.</param>
/// <param name="Airport">The ICAO id of the airport whose runways decide.</param>
/// <param name="On">Which of the airport's active runway ends count.</param>
/// <param name="Runways">The runway idents that select the flow, zero-padded; any one of them is enough.</param>
public sealed record SectorFlowRule(string Flow, string Airport, SectorFlowRuleUse On, IReadOnlyList<string> Runways)
{
    /// <summary>True when the room's active runways for this rule's airport include one of its runways, used the way the rule counts.</summary>
    public bool Matches(ActiveRunways runways)
    {
        foreach (ActiveRunway active in runways.For(Airport))
        {
            if ((!Runways.Contains(active.Designator)) || (!Counts(active.Use)))
            {
                continue;
            }

            return true;
        }

        return false;
    }

    private bool Counts(ActiveRunwayUse use) => (On == SectorFlowRuleUse.Any) || (use != ActiveRunwayUse.Departure);
}

/// <summary>
/// One sector slice holding a point: the sector, its default owner and the vertical band of the shelf, in hundreds of feet
/// (0 is SFC, 999 is UNL).
/// </summary>
/// <param name="AreaName">The vZOA area name.</param>
/// <param name="Kind">Center or TRACON.</param>
/// <param name="SectorName">The vZOA sector name.</param>
/// <param name="Owner">The vNAS position that owns the sector by default.</param>
/// <param name="MinAlt">The floor in hundreds of feet MSL; 0 is the surface.</param>
/// <param name="MaxAlt">The ceiling in hundreds of feet MSL; 999 is unlimited.</param>
/// <param name="Flow">The TRACON flow whose shape was used; null for a center sector.</param>
/// <param name="Ring">The shelf's exterior ring.</param>
public sealed record SectorSlice(
    string AreaName,
    SectorAreaKind Kind,
    string SectorName,
    SectorOwner Owner,
    int MinAlt,
    int MaxAlt,
    string? Flow,
    IReadOnlyList<LatLon> Ring
)
{
    /// <summary>
    /// True when the altitude (feet MSL) lies in this slice's band, both ends inclusive; an unlimited ceiling holds every
    /// altitude above the floor.
    /// </summary>
    public bool Holds(double altitudeFt) => (altitudeFt >= MinAlt * 100.0) && ((MaxAlt == SectorShelf.Unlimited) || (altitudeFt <= MaxAlt * 100.0));
}
