using System.Runtime.InteropServices;

namespace Yaat.Sim.Weather;

/// <summary>
/// The wind at the ground at one position, and the ground there: the mean wind's FROM direction (TRUE) and speed, its resolved
/// variability amplitudes (<see cref="WindVariation.ResolveAmplitudes"/>) as the stations bring them, the speed of the variable wind on top of the
/// mean (<see cref="WindVariation.Wander"/>), the field elevation (ft MSL) and the altimeter setting. <paramref name="InReach"/> is
/// false where no station reaches, so that all of it is the averaged layer's.
/// </summary>
/// <remarks>
/// A variable (VRB) report has no prevailing direction, so it is a zero mean with its speed as <paramref name="WanderKts"/>. Kept
/// apart, both fade with distance and height; a flag could only switch. The amplitudes are not capped against the blended mean:
/// where two stations' winds cancel it is nearly calm, while a level aloft that borrows them blows on. Each user caps them against
/// its own speed (<see cref="WindVariation.CapAmplitudes"/>).
/// </remarks>
public readonly record struct SurfaceWindSample(
    double DirectionTrueDeg,
    double SpeedKts,
    double GustExcessKts,
    double HalfSpreadDeg,
    double WanderKts,
    double ElevationFt,
    double AltimeterInHg,
    bool InReach
);

/// <summary>
/// One station of the field as it reports: where it stands, its field elevation (ft MSL) and its report's wind as an authored
/// layer, with a true direction, the gust, the VRB mark and half the arc of a dddVddd group.
/// </summary>
public readonly record struct ReportingStation(LatLon Position, double ElevationFt, WindLayer Wind);

/// <summary>
/// The surface wind over an area with several reporting stations: near a station its own METAR wind, between stations a blend by
/// distance, and far from all of them the profile's averaged surface layer (layer 0). Built from the profile's METARs, which stay
/// the one home of the winds, and immutable, so any number of threads may sample it at once. Sampling allocates nothing.
/// </summary>
/// <remarks>
/// The radii and the inverse-square falloff are judgements, taken from no reference. The blend knows distance alone: a ridge
/// between two stations does not separate their winds.
/// </remarks>
public sealed class SurfaceWindField
{
    /// <summary>The largest distance from a station within which its wind alone is flown: a judgement.</summary>
    private const double MaxCoreRadiusNm = 3.0;

    /// <summary>
    /// A core is at most this share of the distance to the nearest other station: a judgement. Below a half, so that a zone in
    /// which the wind changes over lies between any two cores.
    /// </summary>
    private const double CoreShareOfSeparation = 1.0 / 3.0;

    /// <summary>Up to this distance from the nearest station the averaged layer has no share: a judgement.</summary>
    private const double FullReachNm = 40.0;

    /// <summary>From this distance on a station has no share: a judgement.</summary>
    private const double MaxReachNm = 50.0;

    private const double DegToRad = Math.PI / 180.0;
    private const double RadToDeg = 180.0 / Math.PI;

    private readonly Station[] _stations;
    private readonly SurfaceWindSample _farField;
    private readonly MeanVector _farMean;

    private SurfaceWindField(Station[] stations, SurfaceWindSample farField)
    {
        _stations = stations;
        _farField = farField;
        _farMean = MeanVector.Of(farField);
    }

    /// <summary>False when no METAR gives a wind at an airport the navigation data knows.</summary>
    public bool HasStations => _stations.Length > 0;

    /// <summary>
    /// Builds the field from the profile's METARs. The first report of a station counts; a station whose report has no wind
    /// group, or whose position or elevation the navigation data does not know, is left out.
    /// </summary>
    public static SurfaceWindField Of(WeatherProfile profile)
    {
        SurfaceWindSample farField = FarFieldOf(profile);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stations = new List<Station>();
        foreach (string metar in profile.Metars)
        {
            if ((MetarParser.Parse(metar) is { } report) && seen.Add(report.StationId) && (StationOf(report, farField.AltimeterInHg) is { } station))
            {
                stations.Add(station);
            }
        }

        return new SurfaceWindField(WithCoreRadii(stations), farField);
    }

    /// <summary>The surface wind at <paramref name="position"/>.</summary>
    public SurfaceWindSample SampleAt(LatLon position)
    {
        var blend = new Blend();
        foreach (ref readonly Station station in _stations.AsSpan())
        {
            double distanceNm = GeoMath.DistanceNm(position, station.Position);
            if (distanceNm <= station.CoreRadiusNm)
            {
                return station.Wind;
            }

            double reach = ReachAt(distanceNm);
            if (reach > 0)
            {
                double beyondCoreNm = distanceNm - station.CoreRadiusNm;
                blend.Add(in station, reach, reach / (beyondCoreNm * beyondCoreNm));
            }
        }

        return blend.Reach > 0 ? blend.Over(_farField, _farMean) : _farField;
    }

    /// <summary>
    /// The wind of one report, not blended: that of <paramref name="airportId"/>'s own station, else, where the airport reports none
    /// or is not known (null), that of the station nearest <paramref name="position"/>. Null when none is within
    /// <see cref="MaxReachNm"/>.
    /// </summary>
    public LandingWind? ReportedFor(string? airportId, LatLon position)
    {
        string? icao = airportId is null ? null : MetarParser.ToIcao(airportId);
        LandingWind? nearest = null;
        double nearestNm = MaxReachNm;
        foreach (ref readonly Station station in _stations.AsSpan())
        {
            if (string.Equals(station.Icao, icao, StringComparison.OrdinalIgnoreCase))
            {
                return station.Reported;
            }

            double distanceNm = GeoMath.DistanceNm(position, station.Position);
            if (distanceNm <= nearestNm)
            {
                nearestNm = distanceNm;
                nearest = station.Reported;
            }
        }

        return nearest;
    }

    /// <summary>The station reporting as <paramref name="stationId"/>; null when the field has none of that name.</summary>
    public ReportingStation? StationNamed(string stationId)
    {
        string icao = MetarParser.ToIcao(stationId);
        foreach (ref readonly Station station in _stations.AsSpan())
        {
            if (string.Equals(station.Icao, icao, StringComparison.OrdinalIgnoreCase))
            {
                return new ReportingStation(station.Position, station.Wind.ElevationFt, station.Layer);
            }
        }

        return null;
    }

    /// <summary>1 to <see cref="FullReachNm"/>, falling linearly to 0 at <see cref="MaxReachNm"/>.</summary>
    private static double ReachAt(double distanceNm) => Math.Clamp((MaxReachNm - distanceNm) / (MaxReachNm - FullReachNm), 0.0, 1.0);

    /// <summary>The averaged surface layer over the profile's own ground. A profile without layers is calm.</summary>
    private static SurfaceWindSample FarFieldOf(WeatherProfile profile)
    {
        WindLayer layer = profile.WindLayers.Count > 0 ? profile.WindLayers[0] : new WindLayer();
        bool variable = layer.Variable ?? false;
        (double gustExcess, double halfSpread) = WindVariation.ResolveAmplitudes(layer.Speed, layer.Gusts, layer.DirectionVariabilityDeg, variable);
        return new SurfaceWindSample(
            variable ? 0 : layer.Direction,
            variable ? 0 : layer.Speed,
            gustExcess,
            halfSpread,
            variable ? layer.Speed : 0,
            profile.SurfaceElevationFt(),
            profile.SurfaceAltimeterInHg(),
            false
        );
    }

    /// <summary>The station of a report, its core radius still to be set; null when the report or the station is unusable.</summary>
    private static Station? StationOf(MetarParser.ParsedMetar report, double farAltimeterInHg)
    {
        if (
            (report.WindSpeedKts is not { } speedKts)
            || (WeatherProfile.ResolveStationAirport(report.StationId) is not { } airport)
            || (WeatherProfile.ResolveStationElevationFt(report.StationId) is not { } elevationFt)
        )
        {
            return null;
        }

        bool variable = report.WindVariable && (speedKts > 0);
        double? reportedSpreadDeg = ReportedHalfSpreadDeg(report);
        (double gustExcess, double halfSpread) = WindVariation.ResolveAmplitudes(speedKts, report.WindGustKts, reportedSpreadDeg, variable);
        var wind = new SurfaceWindSample(
            variable ? 0 : (report.WindDirectionDeg ?? 0),
            variable ? 0 : speedKts,
            gustExcess,
            halfSpread,
            variable ? speedKts : 0,
            elevationFt,
            report.AltimeterInHg ?? farAltimeterInHg,
            true
        );
        return new Station(airport.Position, 0, wind, MeanVector.Of(wind), report.AltimeterInHg.HasValue)
        {
            Icao = MetarParser.ToIcao(report.StationId),
            Reported = LandingWind.Of(report.WindDirectionDeg ?? 0, speedKts, report.WindGustKts, variable),
            Layer = new WindLayer
            {
                Direction = report.WindDirectionDeg ?? 0,
                Speed = speedKts,
                Gusts = report.WindGustKts,
                DirectionVariabilityDeg = reportedSpreadDeg,
                Variable = variable,
            },
        };
    }

    /// <summary>Half the clockwise arc of the report's dddVddd group, or null without one.</summary>
    private static double? ReportedHalfSpreadDeg(MetarParser.ParsedMetar report) =>
        report is { WindVarFromDeg: { } from, WindVarToDeg: { } to } ? ((to - from + 360) % 360) / 2.0 : null;

    /// <summary>
    /// <see cref="CoreShareOfSeparation"/> of the distance to the nearest other station bounds a core, so that neither of two
    /// airports close together has its wind flown over the other field.
    /// </summary>
    private static Station[] WithCoreRadii(List<Station> stations)
    {
        var result = new Station[stations.Count];
        for (int i = 0; i < result.Length; i++)
        {
            double radiusNm = MaxCoreRadiusNm;
            for (int j = 0; j < result.Length; j++)
            {
                if (j != i)
                {
                    radiusNm = Math.Min(radiusNm, GeoMath.DistanceNm(stations[i].Position, stations[j].Position) * CoreShareOfSeparation);
                }
            }

            result[i] = stations[i] with { CoreRadiusNm = radiusNm };
        }

        return result;
    }

    /// <summary>One reporting station.</summary>
    private readonly record struct Station(LatLon Position, double CoreRadiusNm, SurfaceWindSample Wind, MeanVector Mean, bool ReportsAltimeter)
    {
        public required string Icao { get; init; }

        /// <summary>The report's wind as it stands, for a pilot who has the report rather than the wind around him.</summary>
        public required LandingWind Reported { get; init; }

        /// <summary>The report's wind as authored, for what restates the report.</summary>
        public required WindLayer Layer { get; init; }
    }

    /// <summary>A mean wind as its FROM vector, which is what a blend averages.</summary>
    private readonly record struct MeanVector(double NorthKts, double EastKts)
    {
        public static MeanVector Of(SurfaceWindSample wind)
        {
            double fromRad = wind.DirectionTrueDeg * DegToRad;
            return new MeanVector(wind.SpeedKts * Math.Cos(fromRad), wind.SpeedKts * Math.Sin(fromRad));
        }
    }

    /// <summary>The weighted sums of the stations around a position, on the stack.</summary>
    [StructLayout(LayoutKind.Auto)]
    private struct Blend
    {
        private double _weight;
        private double _northKts;
        private double _eastKts;
        private double _gustExcessKts;
        private double _halfSpreadDeg;
        private double _wanderKts;
        private double _elevationFt;
        private double _altimeterWeight;
        private double _altimeterInHg;

        /// <summary>The stations' share of the result: the reach of the nearest one; the rest is the far field's.</summary>
        public double Reach { get; private set; }

        public void Add(in Station station, double reach, double weight)
        {
            Reach = Math.Max(Reach, reach);
            _weight += weight;
            _northKts += weight * station.Mean.NorthKts;
            _eastKts += weight * station.Mean.EastKts;
            _gustExcessKts += weight * station.Wind.GustExcessKts;
            _halfSpreadDeg += weight * station.Wind.HalfSpreadDeg;
            _wanderKts += weight * station.Wind.WanderKts;
            _elevationFt += weight * station.Wind.ElevationFt;
            if (station.ReportsAltimeter)
            {
                _altimeterWeight += weight;
                _altimeterInHg += weight * station.Wind.AltimeterInHg;
            }
        }

        public readonly SurfaceWindSample Over(SurfaceWindSample far, MeanVector farMean)
        {
            double elevationFt = Mix(_elevationFt, _weight, far.ElevationFt);
            double altimeterInHg = _altimeterWeight > 0 ? Mix(_altimeterInHg, _altimeterWeight, far.AltimeterInHg) : far.AltimeterInHg;
            double northKts = Mix(_northKts, _weight, farMean.NorthKts);
            double eastKts = Mix(_eastKts, _weight, farMean.EastKts);
            double speedKts = Math.Sqrt((northKts * northKts) + (eastKts * eastKts));
            double gustExcess = Mix(_gustExcessKts, _weight, far.GustExcessKts);
            double halfSpread = Mix(_halfSpreadDeg, _weight, far.HalfSpreadDeg);
            double directionDeg = MagneticDeclination.NormalizeDeg(Math.Atan2(eastKts, northKts) * RadToDeg);
            double wanderKts = Mix(_wanderKts, _weight, far.WanderKts);
            return new SurfaceWindSample(directionDeg, speedKts, gustExcess, halfSpread, wanderKts, elevationFt, altimeterInHg, true);
        }

        private readonly double Mix(double sum, double weight, double far) => (Reach * (sum / weight)) + ((1.0 - Reach) * far);
    }
}
