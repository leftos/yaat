using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Data;

/// <summary>
/// Precomputed FAF-to-threshold distances per (airport, runway), from which the FAA 7110.65 §5-9-1
/// approach gate follows:
///   approach gate = max(FAF_distance + 1nm, 5nm)
///   min intercept = approach gate + 2nm
///
/// The P/CG defines the gate's 5 nm floor against the <em>landing</em> threshold, and the phases that
/// consume this measure the aircraft's distance to the same point — but the table is built at startup
/// from CIFP, long before any airport map exists, so the stored FAF distance is to the pavement end.
/// Callers pass the runway end's threshold displacement and the gate is finished on the landing datum.
/// </summary>
public static class ApproachGateDatabase
{
    private const double DefaultMinInterceptNm = 7.0;
    private const double MinGateFloorNm = 5.0;
    private const double GatePaddingNm = 1.0;

    /// <summary>Vectors end this far outside the approach gate (§5-9-1.a); subtract it to recover the gate itself.</summary>
    public const double InterceptPaddingNm = 2.0;

    /// <summary>7110.65 §5-7-1.b.4's five-mile limit, the ceiling the final approach fix distance is measured against.</summary>
    public const double InsideFafCeilingNm = 5.0;

    private static readonly ILogger Log = SimLog.CreateLogger("ApproachGateDatabase");

    private static Dictionary<(string Airport, string Runway), double> _fafDistancesToPavementNm = [];

    private static bool _initialized;

    private static readonly AsyncLocal<Dictionary<(string Airport, string Runway), double>?> _scopedFafDistancesToPavementNm = new();

    /// <summary>
    /// Builds the gate table from the current FAA CIFP cycle plus any <paramref name="additional"/> parse
    /// results — ARTCC-supplied procedure fragments, whose approaches would otherwise fall back to the
    /// <see cref="DefaultMinInterceptNm"/> default. <paramref name="cifpData"/> wins on a conflicting FAF.
    /// Reads <see cref="NavigationDatabase.Instance"/> internally, so initialize the nav DB first.
    /// </summary>
    public static void Initialize(CifpParseResult cifpData, IReadOnlyList<CifpParseResult> additional)
    {
        _fafDistancesToPavementNm = BuildTable(cifpData, additional);
        _initialized = true;
    }

    /// <summary>
    /// Sets an async-local gate table, built from <paramref name="cifpData"/> as <see cref="Initialize"/> builds the
    /// process-wide one, visible only to the current async execution context and read in place of the process-wide table.
    /// Other threads and tests are unaffected. Returns an <see cref="IDisposable"/> that restores the table it replaced on
    /// dispose, so scopes nest. Reads <see cref="NavigationDatabase.Instance"/>, so initialize the nav DB first.
    /// </summary>
    public static IDisposable ScopedOverride(CifpParseResult cifpData)
    {
        var scope = new OverrideScope(_scopedFafDistancesToPavementNm.Value);
        _scopedFafDistancesToPavementNm.Value = BuildTable(cifpData, []);
        return scope;
    }

    private sealed class OverrideScope(Dictionary<(string Airport, string Runway), double>? previous) : IDisposable
    {
        public void Dispose() => _scopedFafDistancesToPavementNm.Value = previous;
    }

    private static Dictionary<(string Airport, string Runway), double> BuildTable(CifpParseResult cifpData, IReadOnlyList<CifpParseResult> additional)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        var result = new Dictionary<(string Airport, string Runway), double>();
        int computed = 0;
        int skipped = 0;

        var fafFixes = new Dictionary<(string Airport, string Runway), string>();
        foreach (CifpParseResult extra in additional)
        {
            foreach (((string Airport, string Runway) key, string? fix) in extra.FafFixes)
            {
                fafFixes[key] = fix;
            }
        }

        foreach (((string Airport, string Runway) key, string? fix) in cifpData.FafFixes)
        {
            fafFixes[key] = fix;
        }

        foreach (((string? airport, string? runway), string? fafFixName) in fafFixes)
        {
            // Resolve FAF fix position
            (double Lat, double Lon)? fafPos = navDb.GetFixPosition(fafFixName);

            if (fafPos is null && cifpData.TerminalWaypoints.TryGetValue(fafFixName, out (double Lat, double Lon) terminalPos))
            {
                fafPos = terminalPos;
            }

            if (fafPos is null)
            {
                foreach (CifpParseResult extra in additional)
                {
                    if (extra.TerminalWaypoints.TryGetValue(fafFixName, out (double Lat, double Lon) extraPos))
                    {
                        fafPos = extraPos;
                        break;
                    }
                }
            }

            if (fafPos is null)
            {
                skipped++;
                continue;
            }

            // Get runway threshold
            RunwayInfo? runwayInfo = navDb.GetRunway(airport, runway) ?? PairedRunway(navDb, airport, runway);
            if (runwayInfo is null)
            {
                skipped++;
                continue;
            }

            // FAF → pavement threshold. The displacement is added back at read time.
            double fafDist = GeoMath.DistanceNm(fafPos.Value.Lat, fafPos.Value.Lon, runwayInfo.ThresholdLatitude, runwayInfo.ThresholdLongitude);

            result[(NavigationDatabase.NormalizeAirport(airport), runway)] = fafDist;
            computed++;
        }

        Log.ApproachGateDatabaseRunwaysComputedSkipped(computed, skipped);
        return result;
    }

    /// <summary>
    /// The published FAF distance (nm) to the runway's <em>landing</em> threshold: the stored FAF-to-pavement
    /// distance plus <paramref name="thresholdDisplacementNm"/> (the same displacement
    /// <see cref="GetMinInterceptDistanceNm"/> finishes its gate on). Null when the database is not
    /// initialized, or the runway has no FAF in the loaded procedures.
    /// </summary>
    public static double? GetFafDistanceNm(string airportId, string runwayId, double thresholdDisplacementNm)
    {
        Dictionary<(string Airport, string Runway), double>? table =
            _scopedFafDistancesToPavementNm.Value ?? (_initialized ? _fafDistancesToPavementNm : null);
        if (table is null)
        {
            return null;
        }

        string normalized = NavigationDatabase.NormalizeAirport(airportId);

        if (!table.TryGetValue((normalized, runwayId), out double fafDistToPavementNm))
        {
            return null;
        }

        return fafDistToPavementNm + thresholdDisplacementNm;
    }

    /// <summary>
    /// The distance (nm) inside the final approach fix, the limit 7110.65 §5-7-1.b.4 measures against when the
    /// FAF is nearer than its five miles: the smaller of <paramref name="fafDistanceNm"/> and
    /// <see cref="InsideFafCeilingNm"/>. A runway with no published FAF (null) is limited to the ceiling.
    /// </summary>
    public static double InsideFafLimitNm(double? fafDistanceNm) => Math.Min(fafDistanceNm ?? InsideFafCeilingNm, InsideFafCeilingNm);

    /// <summary>
    /// Minimum legal intercept distance (nm) from the runway's <em>landing</em> threshold, for the
    /// runway end whose threshold is displaced <paramref name="thresholdDisplacementNm"/>. Pass 0 when
    /// no airport map is available; the runway then reads as undisplaced. Returns the 7.0 nm default
    /// when the runway has no FAF in the loaded procedures.
    /// </summary>
    public static double GetMinInterceptDistanceNm(string airportId, string runwayId, double thresholdDisplacementNm)
    {
        if (GetFafDistanceNm(airportId, runwayId, thresholdDisplacementNm) is not { } fafDistNm)
        {
            return DefaultMinInterceptNm;
        }

        // The FAF is out on the approach side, so a threshold displaced downfield is that much further
        // from it. P/CG "approach gate": 1 nm outside the FAF, and never closer than 5 nm to the
        // landing threshold — both measured on the landing datum.
        double approachGate = Math.Max(fafDistNm + GatePaddingNm, MinGateFloorNm);
        return approachGate + InterceptPaddingNm;
    }

    /// <summary>
    /// The runway under the airport's navdata canonical id (OAK → KOAK, HNL → PHNL), else under "K" + the id.
    /// </summary>
    private static RunwayInfo? PairedRunway(NavigationDatabase navDb, string airport, string runway) =>
        (navDb.TryResolveAirport(airport, out string canonical) ? navDb.GetRunway(canonical, runway) : null)
        ?? navDb.GetRunway($"K{airport}", runway);
}

internal static partial class ApproachGateDatabaseLog
{
    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Approach gate database: {Computed} runways computed, " + "{Skipped} skipped (missing data)"
    )]
    internal static partial void ApproachGateDatabaseRunwaysComputedSkipped(this ILogger logger, int computed, int skipped);
}
