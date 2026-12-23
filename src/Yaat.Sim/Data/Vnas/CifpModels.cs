using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Vnas;

public enum CifpAltitudeRestrictionType
{
    At,
    AtOrAbove,
    AtOrBelow,
    Between,
    GlideSlopeIntercept,
}

/// <summary>
/// Who wrote a route altitude restriction: the procedure that published it (<see cref="Procedure"/>), a published
/// approach segment inserted with an approach clearance (<see cref="Approach"/>), a controller's crossing
/// (<see cref="Atc"/>), or a point a phase inserts as the pilot's own plan (<see cref="System"/>).
/// </summary>
public enum CifpAltitudeRestrictionSource
{
    Procedure,
    Approach,
    Atc,
    System,
}

public sealed record CifpAltitudeRestriction(CifpAltitudeRestrictionType Type, int Altitude1Ft, int? Altitude2Ft = null)
{
    /// <summary>Who wrote the restriction: a published procedure's unless the writer stamps it.</summary>
    public CifpAltitudeRestrictionSource Source { get; init; }
}

/// <summary>
/// ARINC 424 §5.261 "Speed Limit Description". Determines how a procedure speed limit is
/// observed: <see cref="AtOrBelow"/> (maximum, the '-' qualifier), <see cref="AtOrAbove"/>
/// (minimum, the '+' qualifier), or <see cref="Mandatory"/> (a charted speed with no
/// qualifier — flown as a do-not-exceed ceiling, matching how unqualified speeds are flown).
/// </summary>
public enum CifpSpeedRestrictionType
{
    AtOrBelow,
    AtOrAbove,
    Mandatory,
}

public sealed record CifpSpeedRestriction(int SpeedKts, CifpSpeedRestrictionType Type);

public enum CifpFixRole
{
    None,
    IAF,
    IF,
    FAF,

    /// <summary>
    /// Missed Approach Point. ARINC 424 §5.17 Waypoint Description Code position 4
    /// character 'M' identifies the fix at which the FAS ends and the missed-approach
    /// segment begins. This is NOT the missed-approach holding point (MAHP), which is
    /// a separate concept further along the missed-approach procedure.
    /// </summary>
    MAP,
}

public enum CifpPathTerminator
{
    IF,
    TF,
    CF,
    DF,
    RF,
    AF,
    HA,
    HF,
    HM,
    PI,
    CA,
    FA,
    VA,
    VM,
    VI,
    CI,

    /// <summary>
    /// FM — Course From a fix to a Manual termination. ARINC 424 §5.21. Equivalent to VM
    /// from a published fix anchor: fly the published <c>OutboundCourse</c> from the named
    /// fix until ATC issues vectors or sequences the next phase. Used as the terminating
    /// leg on most US STARs that hand off to radar (e.g. KOAK WNDSR2, OAKES3).
    /// </summary>
    FM,

    /// <summary>
    /// CD — Course to a DME Distance. ARINC 424 §5.21. Fly the published <c>OutboundCourse</c>
    /// until reaching <c>LegDistanceNm</c> DME from <c>RecommendedNavaidId</c>. Carries the
    /// terminating altitude window (e.g. the KOAK COAST9 "OAK 4 DME between 1400–2000").
    /// </summary>
    CD,

    /// <summary>VD — Heading to a DME Distance. Like <see cref="CD"/> but flown as a raw heading.</summary>
    VD,

    /// <summary>
    /// FD — Track from a Fix to a DME Distance. Fly the course from the named fix until reaching
    /// <c>LegDistanceNm</c> DME from <c>RecommendedNavaidId</c>.
    /// </summary>
    FD,

    /// <summary>
    /// FC — Track from a Fix for a Distance. Fly the <c>OutboundCourse</c> from the named fix for
    /// <c>LegDistanceNm</c> along-track nm (the fix is the leg's origin, not its terminus).
    /// </summary>
    FC,

    /// <summary>CR — Course to a Radial termination. Fly the course until crossing the <c>Theta</c> radial from <c>RecommendedNavaidId</c>.</summary>
    CR,

    /// <summary>VR — Heading to a Radial termination. Like <see cref="CR"/> but flown as a raw heading.</summary>
    VR,

    Other,
}

/// <summary>
/// A VOR/DME/NDB navaid primary record (ARINC 424 section D). <paramref name="StationDeclination"/> is the
/// station declination (VHF, field 5.66) or the magnetic variation at the NDB (field 5.39), in east-positive
/// degrees; null when the record carries none. A course referenced to the navaid is charted against it.
/// <paramref name="IsDomesticRegion"/> is true when the record's ICAO region (columns 20-21) is a US one (K1-K7, PA, PH,
/// PG, PM, PW, TJ, TI), whatever CIFP area files it: the Honolulu VORTAC (area PAC, region PH) is domestic, Piarco
/// (area LAM, region TT) is not. <paramref name="Capabilities"/> is what the class field (5.35) says the navaid gives: radials,
/// a distance, both or neither (<see cref="NavaidCapabilities.FromClass"/>). <paramref name="ServiceVolume"/> is the class
/// field's coverage character as a standard service volume, terminal, low, high or undefined
/// (<see cref="NavaidServiceVolumes.FromClass"/>). <paramref name="Region"/> is the record's ICAO region (columns 20-21),
/// which with the identifier and the kind (VHF or NDB) tells apart navaids that share an identifier.
/// </summary>
public sealed record CifpNavaid(
    double Lat,
    double Lon,
    string Name,
    string Type,
    double? StationDeclination,
    bool IsDomesticRegion,
    NavaidCapability Capabilities,
    NavaidServiceVolume ServiceVolume,
    string Region
);

/// <summary>
/// Which of the navaids that share an identifier a procedure leg's recommended navaid is: the leg's ICAO region (ARINC 424
/// field 5.14, 0-based index 54-55 (columns 55-56)) and whether its section and subsection codes (fields 5.4 and 5.5, 0-based
/// index 78-79 (columns 79-80)) name an NDB (DB enroute, PN terminal)
/// or a VHF navaid (D). A terminal NDB and its enroute duplicate are the same NDB.
/// </summary>
/// <param name="Region">The navaid's ICAO region, e.g. <c>K5</c>.</param>
/// <param name="IsNdb">True for an NDB, false for a VHF navaid.</param>
public readonly record struct CifpNavaidRef(string Region, bool IsNdb)
{
    /// <summary>
    /// The reference <paramref name="leg"/> carries for its recommended navaid; null when the leg names no region or its
    /// navaid is neither a VHF navaid nor an NDB (a localizer, PI, or a waypoint).
    /// </summary>
    public static CifpNavaidRef? ForLeg(CifpLeg leg)
    {
        if (string.IsNullOrWhiteSpace(leg.RecommendedNavaidRegion))
        {
            return null;
        }

        return leg.RecommendedNavaidSection switch
        {
            "D" => new CifpNavaidRef(leg.RecommendedNavaidRegion, IsNdb: false),
            "DB" or "PN" => new CifpNavaidRef(leg.RecommendedNavaidRegion, IsNdb: true),
            _ => null,
        };
    }
}

public sealed record CifpLeg(
    string FixIdentifier,
    CifpPathTerminator PathTerminator,
    char? TurnDirection,
    CifpAltitudeRestriction? Altitude,
    CifpSpeedRestriction? Speed,
    CifpFixRole FixRole,
    int Sequence,
    double? OutboundCourse,
    double? LegDistanceNm,
    double? VerticalAngle,
    double? ArcRadiusNm = null,
    double? ArcCenterLat = null,
    double? ArcCenterLon = null,
    string? RecommendedNavaidId = null,
    double? Theta = null,
    double? Rho = null,
    bool IsFlyOver = false,
    double? FixLat = null,
    double? FixLon = null,
    string? RecommendedNavaidRegion = null,
    string? RecommendedNavaidSection = null,
    char? FixRoleCode = null
)
{
    /// <summary>
    /// The speed limit an obstacle departure's leg carries onto the procedure leg it resolves to
    /// (<see cref="ProcedureLeg.SpeedLimit"/>); null on every other leg. Transient: never written to a snapshot or a cache.
    /// </summary>
    public ProcedureSpeedLimit? OdpSpeedLimit { get; init; }

    /// <summary>
    /// The crossing floor an obstacle departure's leg carries onto the procedure leg it resolves to
    /// (<see cref="ProcedureLeg.CrossingAtOrAboveFt"/>); null on every other leg. Transient: never written to a snapshot or a cache.
    /// </summary>
    public int? OdpCrossingAtOrAboveFt { get; init; }
}

public static class CifpLegExtensions
{
    private static readonly ILogger Log = SimLog.CreateLogger("CifpLegExtensions");

    /// <summary>
    /// Resolves the leg's terminator fix to a position. The CIFP's own per-airport terminal
    /// waypoint coordinates (carried on the leg at parse time) win over the global fix table,
    /// because CNFs like GSO's CFMLD exist in the CIFP but not in vNAS NavData — and for fixes
    /// both know, the procedure's source data is authoritative for the procedure's geometry.
    /// </summary>
    public static (double Lat, double Lon)? ResolveFixPosition(this CifpLeg leg, NavigationDatabase navDb)
    {
        if (leg.FixLat is double lat && leg.FixLon is double lon)
        {
            return (lat, lon);
        }

        (double Lat, double Lon)? pos = navDb.GetFixPosition(leg.FixIdentifier);
        if (pos is null && !string.IsNullOrEmpty(leg.FixIdentifier))
        {
            Log.ProcedureLegFixNotFoundIn(leg.FixIdentifier, leg.PathTerminator);
        }

        return pos;
    }
}

public sealed record CifpTransition(string Name, IReadOnlyList<CifpLeg> Legs)
{
    /// <summary>
    /// True when the transition contains no course-reversal legs (PI/HM/HF/HA), i.e. it
    /// delivers the aircraft to the inbound segment without requiring a procedure turn or
    /// hold-in-lieu. Equivalent to a "NoPT" feeder route depicted on FAA charts: when an
    /// aircraft enters via a NoPT transition, AIM 5-4-9.1 exempts it from the procedure
    /// turn even when one is published for the approach.
    /// </summary>
    public bool IsNoPt =>
        !Legs.Any(l => l.PathTerminator is CifpPathTerminator.PI or CifpPathTerminator.HM or CifpPathTerminator.HF or CifpPathTerminator.HA);
}

/// <summary>
/// How a SID or STAR is flown, from the ARINC 424 route type (column 20) of its legs.
/// </summary>
public enum ProcedureRouteKind
{
    /// <summary>Conventional (ground-based navaid) procedure: SID route types 1/2/3, STAR route types 1/2/3.</summary>
    Conventional,

    /// <summary>RNAV procedure: route types 4/5/6 on any leg.</summary>
    Rnav,

    /// <summary>Radar vector SID: route type T or V on any leg (SIDs only).</summary>
    RadarVector,
}

/// <param name="RouteKind">How the SID is flown: radar vector when any leg is route type T/V, else RNAV when any is 4/5/6, else conventional.</param>
public sealed record CifpSidProcedure(
    string Airport,
    string ProcedureId,
    IReadOnlyList<CifpLeg> CommonLegs,
    IReadOnlyDictionary<string, CifpTransition> RunwayTransitions,
    IReadOnlyDictionary<string, CifpTransition> EnrouteTransitions,
    ProcedureRouteKind RouteKind
);

/// <param name="RouteKind">How the STAR is flown: RNAV when any leg is route type 4/5/6, else conventional.</param>
public sealed record CifpStarProcedure(
    string Airport,
    string ProcedureId,
    IReadOnlyList<CifpLeg> CommonLegs,
    IReadOnlyDictionary<string, CifpTransition> EnrouteTransitions,
    IReadOnlyDictionary<string, CifpTransition> RunwayTransitions,
    ProcedureRouteKind RouteKind
);

public sealed record CifpApproachProcedure(
    string Airport,
    string ApproachId,
    char TypeCode,
    string ApproachTypeName,
    string? Runway,
    IReadOnlyList<CifpLeg> CommonLegs,
    IReadOnlyDictionary<string, CifpTransition> Transitions,
    IReadOnlyList<CifpLeg> MissedApproachLegs,
    bool HasHoldInLieu,
    CifpLeg? HoldInLieuLeg,
    CifpLeg? ProcedureTurnLeg = null
);

internal static partial class CifpModelsLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Procedure leg fix '{Fix}' ({PathTerminator}) not found in CIFP terminal waypoints or the fix database; leg will be skipped"
    )]
    internal static partial void ProcedureLegFixNotFoundIn(this ILogger logger, string fix, CifpPathTerminator pathTerminator);
}
