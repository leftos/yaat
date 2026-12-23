using Microsoft.Extensions.Logging;
using Yaat.Sim.ControllerAi;

namespace Yaat.Sim.Data.Airspace;

/// <summary>
/// The airspace 14 CFR 91.117(b) caps at 200 KIAS: at or below 2,500 ft AGL within 4 NM of the primary airport of a
/// Class C or a Class D area. One cylinder of <see cref="RadiusNm"/> around the airport reference point, from the surface
/// to <see cref="HeightAglFt"/> above the field, for every Class C primary in the airspace fixture and every towered airport
/// that is not a Class B or Class C primary (a generic Class D surface area).
///
/// Class B and Class C airspace cut a Class D cylinder: a point a Class B or Class C volume holds is not in it. A Class C
/// cylinder is not cut by its own shelves, and no point inside Class B airspace is in any cylinder.
/// </summary>
/// <remarks>
/// Built once per towered-airport set (<see cref="Build"/>), from that set and the committed airspace and navigation data
/// only, so a replay rebuilds the same cylinders. Lookups prefilter on a lat/lon box, since the physics asks every tick.
/// </remarks>
public sealed class TerminalSpeedCylinders
{
    /// <summary>The cylinder's radius from the airport reference point, in nautical miles.</summary>
    public const double RadiusNm = 4.0;

    /// <summary>The cylinder's top above the airport's elevation, in feet.</summary>
    public const double HeightAglFt = 2_500;

    /// <summary>How far beyond a cylinder's edge (NM) the physics' speed lead looks for it: past any lead's reach.</summary>
    internal const double LeadReachNm = 10.0;

    private static readonly ILogger Log = SimLog.CreateLogger("TerminalSpeedCylinders");

    private readonly AirspaceDatabase _airspace;
    private readonly List<AirspaceVolume> _charlieVolumes;

    private readonly List<TerminalSpeedCylinder> _cylinders;

    private TerminalSpeedCylinders(List<TerminalSpeedCylinder> cylinders, AirspaceDatabase airspace)
    {
        _cylinders = cylinders;
        _airspace = airspace;
        _charlieVolumes = [.. airspace.Volumes.Where(v => v.Class == AirspaceClass.Charlie)];
    }

    /// <summary>No cylinders: nothing is capped by 91.117(b).</summary>
    public static TerminalSpeedCylinders Empty { get; } = new([], new AirspaceDatabase([]));

    /// <summary>The cylinders, Class C primaries first, then the towered airports in their set's order.</summary>
    internal IReadOnlyList<TerminalSpeedCylinder> Cylinders => _cylinders;

    /// <summary>
    /// The cylinders for <paramref name="towered"/>: one per Class C primary in <paramref name="airspace"/> (its volumes
    /// grouped by K-prefixed ICAO id), and one per towered airport that is not a Class B or Class C primary there, centred
    /// on the airport reference point and floored at the field elevation from <paramref name="navigation"/>. An id the
    /// navigation data does not know as an airport gets no cylinder.
    /// </summary>
    /// <param name="towered">The room's towered airports.</param>
    /// <param name="airspace">The Class B and Class C airspace.</param>
    /// <param name="navigation">The navigation data that places each airport.</param>
    /// <returns>The cylinder set.</returns>
    public static TerminalSpeedCylinders Build(ToweredAirports towered, AirspaceDatabase airspace, NavigationDatabase navigation)
    {
        List<string> charlie = PrimaryIds(airspace, AirspaceClass.Charlie);
        List<string> bravo = PrimaryIds(airspace, AirspaceClass.Bravo);
        var cylinders = new List<TerminalSpeedCylinder>();
        var placed = new HashSet<LatLon>();
        IEnumerable<(string Id, bool IsClassC)> candidates = charlie
            .Select(id => (id, true))
            .Concat(towered.Ids.Where(id => !IsPrimary(id, charlie) && !IsPrimary(id, bravo)).Select(id => (id, false)));
        foreach ((string id, bool isClassC) in candidates)
        {
            if ((Resolve(navigation, id, isClassC) is { } cylinder) && placed.Add(cylinder.Centre))
            {
                cylinders.Add(cylinder);
            }
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.Built91117BCylindersClass(cylinders.Count, cylinders.Count(c => c.IsClassC));
        }
        return new TerminalSpeedCylinders(cylinders, airspace);
    }

    /// <summary>
    /// True when the point is in a cylinder after the cut: within <see cref="RadiusNm"/> of a cylinder's airport, at or
    /// below its top, not inside Class B airspace, and, for a Class D cylinder, not inside Class C airspace either.
    /// </summary>
    /// <param name="lat">Latitude, degrees.</param>
    /// <param name="lon">Longitude, degrees.</param>
    /// <param name="altitudeFtMsl">Altitude, feet MSL.</param>
    /// <returns>True when 91.117(b) applies at the point.</returns>
    public bool Contains(double lat, double lon, double altitudeFtMsl)
    {
        var position = new LatLon(lat, lon);
        for (int i = 0; i < _cylinders.Count; i++)
        {
            TerminalSpeedCylinder cylinder = _cylinders[i];
            if (cylinder.Holds(position, altitudeFtMsl) && !IsCut(cylinder, position, altitudeFtMsl))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when the cut takes the point out of <paramref name="cylinder"/>: the point is inside Class B airspace, or the
    /// cylinder is a Class D one and the point is inside Class C airspace.
    /// </summary>
    /// <param name="cylinder">The cylinder the point is tested against.</param>
    /// <param name="position">The point.</param>
    /// <param name="altitudeFtMsl">Its altitude, feet MSL.</param>
    /// <returns>True when the point is not in the cylinder's 91.117(b) airspace whatever its geometry.</returns>
    internal bool IsCut(TerminalSpeedCylinder cylinder, LatLon position, double altitudeFtMsl)
    {
        IReadOnlyList<IReadOnlyList<AirspaceVolume>> bravoAreas = _airspace.ClassBAreaList;
        for (int i = 0; i < bravoAreas.Count; i++)
        {
            IReadOnlyList<AirspaceVolume> area = bravoAreas[i];
            for (int j = 0; j < area.Count; j++)
            {
                if (area[j].Contains(position, altitudeFtMsl))
                {
                    return true;
                }
            }
        }

        return !cylinder.IsClassC && InsideClassC(position, altitudeFtMsl);
    }

    private bool InsideClassC(LatLon position, double altitudeFtMsl)
    {
        for (int i = 0; i < _charlieVolumes.Count; i++)
        {
            if (_charlieVolumes[i].Contains(position, altitudeFtMsl))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The K-prefixed ICAO ids of the primary airports of <paramref name="airspaceClass"/>'s volumes, distinct and sorted.</summary>
    private static List<string> PrimaryIds(AirspaceDatabase airspace, AirspaceClass airspaceClass) =>
        [
            .. airspace
                .Volumes.Where(v => (v.Class == airspaceClass) && (v.IcaoId.Length == 4) && v.IcaoId.StartsWith('K'))
                .Select(v => v.IcaoId.ToUpperInvariant())
                .Distinct()
                .Order(StringComparer.Ordinal),
        ];

    private static bool IsPrimary(string airportId, List<string> primaries) =>
        primaries.Exists(primary => NavigationDatabase.AirportIdsMatch(primary, airportId));

    private static TerminalSpeedCylinder? Resolve(NavigationDatabase navigation, string airportId, bool isClassC)
    {
        if ((navigation.GetAirportPosition(airportId) is not { } arp) || (navigation.GetAirportElevation(airportId) is not { } elevation))
        {
            Log.No91117BCylinderFor(airportId);
            return null;
        }

        return new TerminalSpeedCylinder(airportId, new LatLon(arp.Lat, arp.Lon), elevation, isClassC);
    }
}

/// <summary>One airport's 91.117(b) cylinder (<see cref="TerminalSpeedCylinders"/>), before the Class B and Class C cut.</summary>
/// <param name="AirportId">The airport, as the airspace fixture or the towered set spells it.</param>
/// <param name="Centre">The airport reference point.</param>
/// <param name="ElevationFtMsl">The field elevation, feet MSL: the cylinder's floor.</param>
/// <param name="IsClassC">True for a Class C primary, false for a generic Class D.</param>
public sealed record TerminalSpeedCylinder(string AirportId, LatLon Centre, double ElevationFtMsl, bool IsClassC)
{
    private readonly double _nmPerDegLon = 60.0 * Math.Cos(Centre.Lat * Math.PI / 180.0);

    /// <summary>The cylinder's top, feet MSL.</summary>
    public double TopFtMsl => ElevationFtMsl + TerminalSpeedCylinders.HeightAglFt;

    /// <summary>True when the point is within the radius and at or below the top, the cut aside.</summary>
    /// <param name="position">The point.</param>
    /// <param name="altitudeFtMsl">Its altitude, feet MSL.</param>
    /// <returns>True when the uncut cylinder holds the point.</returns>
    public bool Holds(LatLon position, double altitudeFtMsl) =>
        (altitudeFtMsl <= TopFtMsl)
        && InBox(position, TerminalSpeedCylinders.RadiusNm)
        && (GeoMath.DistanceNm(position, Centre) <= TerminalSpeedCylinders.RadiusNm);

    /// <summary>The cheap prefilter: the point is within a lat/lon box <paramref name="reachNm"/> from the centre.</summary>
    internal bool InBox(LatLon position, double reachNm) =>
        (Math.Abs(position.Lat - Centre.Lat) * 60.0 <= reachNm) && (Math.Abs(position.Lon - Centre.Lon) * _nmPerDegLon <= reachNm);
}

internal static partial class TerminalSpeedCylindersLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "Built {Count} 91.117(b) cylinders ({Charlie} Class C primaries)")]
    internal static partial void Built91117BCylindersClass(this ILogger logger, int count, int charlie);

    [LoggerMessage(Level = LogLevel.Debug, Message = "No 91.117(b) cylinder for {Airport}: not an airport the navigation data places")]
    internal static partial void No91117BCylinderFor(this ILogger logger, string airport);
}
