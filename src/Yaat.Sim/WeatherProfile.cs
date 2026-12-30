using System.Text.Json.Serialization;
using Yaat.Sim.Data;
using Yaat.Sim.Weather;

namespace Yaat.Sim;

public class WindLayer
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    /// <summary>Altitude in feet MSL.</summary>
    [JsonPropertyName("altitude")]
    public double Altitude { get; set; }

    /// <summary>
    /// The direction the wind blows from, in degrees: true in weather that carries <see cref="WeatherProfile.WindDirectionsAreTrue"/>
    /// (or its timeline's mark), else magnetic by name yet flown as the number stands.
    /// </summary>
    [JsonPropertyName("direction")]
    public double Direction { get; set; }

    /// <summary>Wind speed in knots.</summary>
    [JsonPropertyName("speed")]
    public double Speed { get; set; }

    /// <summary>Reported gust speed in knots: the peak the varying wind an aircraft flies in reaches (<see cref="WindVariation"/>).</summary>
    [JsonPropertyName("gusts")]
    public double? Gusts { get; set; }

    /// <summary>
    /// Half-spread of direction variability in degrees: the direction wanders within
    /// ±this value around <see cref="Direction"/>. A METAR "21015KT 180V240" authors
    /// mean 210 with half-spread 30. Null = no authored variability.
    /// </summary>
    [JsonPropertyName("directionVariabilityDeg")]
    public double? DirectionVariabilityDeg { get; set; }

    /// <summary>
    /// True for a VRB wind: no prevailing direction — the wind wanders the full circle.
    /// <see cref="Direction"/> still holds the (weak) mean the wander is seeded around.
    /// Null/false = normal directional wind.
    /// </summary>
    [JsonPropertyName("variable")]
    public bool? Variable { get; set; }
}

public class WeatherProfile
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = "";

    [JsonPropertyName("artccId")]
    public string ArtccId { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("precipitation")]
    public string? Precipitation { get; set; }

    /// <summary>Wind layers sorted by altitude ascending on set.</summary>
    [JsonPropertyName("windLayers")]
    public List<WindLayer> WindLayers
    {
        get => _windLayers;
        set => _windLayers = [.. value.OrderBy(l => l.Altitude)];
    }

    [JsonPropertyName("metars")]
    public List<string> Metars { get; set; } = [];

    /// <summary>
    /// True when every <see cref="WindLayer.Direction"/> is a true direction, as a METAR or a winds-aloft forecast gives it, so
    /// physics, runway choice and reports each read it in the right frame. Left out of the JSON while false: weather without the
    /// mark, an earlier recording's included, flies exactly as it was recorded.
    /// </summary>
    [JsonPropertyName(WindFrameMark.PropertyName)]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool WindDirectionsAreTrue { get; set; }

    /// <summary>
    /// True when an aircraft near an airport flies that airport's own wind among <see cref="Metars"/> rather than the averaged
    /// surface layer, as live weather does. It has effect only beside <see cref="WindDirectionsAreTrue"/>
    /// (<see cref="FliesStationWinds"/>), since a METAR's wind is true. Left out of the JSON while false, so weather without the
    /// mark flies exactly as it was recorded. A weather timeline has no such mark and gives none to its profiles.
    /// </summary>
    [JsonPropertyName("stationSurfaceWinds")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool StationSurfaceWinds { get; set; }

    /// <summary>Whether <see cref="StationSurfaceWinds"/> is in effect.</summary>
    [JsonIgnore]
    public bool FliesStationWinds => StationSurfaceWinds && WindDirectionsAreTrue;

    private SurfaceWindField? _surfaceWindField;

    /// <summary>
    /// The surface wind at a position in weather that flies its stations' winds (<see cref="FliesStationWinds"/>); null in other
    /// weather and when no METAR gives a wind at a known airport, where the wind layers alone count. The field is built once per
    /// profile and immutable, and its reference is written last, so the tick thread and a hub thread may both call this at
    /// once: a reader sees no field (and builds an equal one) or a whole one.
    /// </summary>
    public SurfaceWindSample? SurfaceWindAt(LatLon position) => StationField()?.SampleAt(position);

    /// <summary>
    /// The reported wind a pilot landing at <paramref name="airportId"/> works his approach speed from. In weather that flies its
    /// stations' winds it is one report: the airport's own, else the one nearest <paramref name="position"/>
    /// (<see cref="SurfaceWindField.ReportedFor"/>). In other weather, and with no station near enough, it is the surface layer
    /// (layer 0) as authored; calm without layers. No METAR is parsed here once the field is built.
    /// </summary>
    public LandingWind LandingWindFor(string? airportId, LatLon position)
    {
        if (ReportedWindFor(airportId, position) is { } reported)
        {
            return reported;
        }

        return WindLayers.Count > 0 ? SurfaceLayerWind(WindLayers[0]) : LandingWind.Calm;
    }

    /// <summary>
    /// The one report <see cref="LandingWindFor"/> takes in weather that flies its stations' winds; null in weather that does not
    /// fly them and with no station within reach.
    /// </summary>
    public LandingWind? ReportedWindFor(string? airportId, LatLon position) => StationField()?.ReportedFor(airportId, position);

    /// <summary>The named station of the field; null in weather that does not fly its stations' winds and for a station not in it.</summary>
    public ReportingStation? ReportingStationNamed(string stationId) => StationField()?.StationNamed(stationId);

    private static LandingWind SurfaceLayerWind(WindLayer layer) =>
        LandingWind.Of(layer.Direction, layer.Speed, layer.Gusts, layer.Variable ?? false);

    /// <summary>The field of the stations' winds; null in weather that does not fly them or has no usable station.</summary>
    private SurfaceWindField? StationField()
    {
        if (!FliesStationWinds)
        {
            return null;
        }

        SurfaceWindField? field = Volatile.Read(ref _surfaceWindField);
        if (field is null)
        {
            field = SurfaceWindField.Of(this);
            Volatile.Write(ref _surfaceWindField, field);
        }

        return field.HasStations ? field : null;
    }

    private List<WindLayer> _windLayers = [];
    private readonly Dictionary<string, MetarParser.ParsedMetar?> _metarCache = new(StringComparer.OrdinalIgnoreCase);
    private List<(string AirportId, LatLon Position)>? _stationIndex;

    /// <summary>
    /// Pre-computed interpolated METAR values populated during weather timeline transitions.
    /// When set, <see cref="GetWeatherForAirport"/> returns these instead of parsing METAR text.
    /// </summary>
    [JsonIgnore]
    public Dictionary<string, MetarParser.ParsedMetar>? ParsedMetarOverrides { get; set; }

    /// <summary>
    /// The name of the GFS wind grid this live weather flies on: the SHA-256 of the grid's raw GRIB2 bytes, lowercase hex
    /// (<see cref="WindGridRegistry"/>). Null without a grid, and then left out of the JSON, so a profile without one
    /// serializes as it did before grids existed.
    /// </summary>
    [JsonPropertyName("windGridHash")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WindGridHash { get; set; }

    /// <summary>
    /// The GFS wind grid over the room, or null without one. Where it covers a position, the position-taking
    /// <see cref="WindInterpolator"/> overloads take the winds above the METAR surface layer (layer 0) from its column instead
    /// of from the FD layers. Not serialized: the JSON carries <see cref="WindGridHash"/>, which
    /// <see cref="WindGridRegistry.Attach"/> resolves to the grid when a v1 profile is parsed or a snapshot restored. A
    /// profile rebuilt from a weather timeline carries no grid.
    /// </summary>
    /// <remarks>
    /// Production code sets it only through <see cref="WindGridRegistry.Attach"/>, so the grid always has the hash a snapshot
    /// or recording restores it by. Tests may assign a grid directly; a snapshot of such a profile logs a warning and
    /// restores without the grid.
    /// </remarks>
    [JsonIgnore]
    public GriddedWindField? WindGrid { get; set; }

    /// <summary>
    /// Get parsed ceiling/visibility for an airport, with caching.
    /// Checks interpolated overrides first, then exact station match, then IDW interpolation.
    /// </summary>
    public MetarParser.ParsedMetar? GetWeatherForAirport(string airportId)
    {
        if (ParsedMetarOverrides is not null && ParsedMetarOverrides.TryGetValue(airportId, out MetarParser.ParsedMetar? over))
        {
            return over;
        }

        if (Metars.Count == 0)
        {
            return null;
        }

        if (_metarCache.TryGetValue(airportId, out MetarParser.ParsedMetar? cached))
        {
            return cached;
        }

        MetarParser.ParsedMetar? result = MetarInterpolator.GetWeatherForAirport(Metars, airportId);
        _metarCache[airportId] = result;
        return result;
    }

    /// <summary>
    /// The airport's own METAR, never one interpolated from nearby stations: the timeline's override for its station, else its
    /// station's report among <see cref="Metars"/> (<see cref="MetarParser.FindStation"/>); null when the airport reports none.
    /// </summary>
    public MetarParser.ParsedMetar? GetStationWeather(string airportId)
    {
        if ((ParsedMetarOverrides is not null) && ParsedMetarOverrides.TryGetValue(MetarParser.ToIcao(airportId), out MetarParser.ParsedMetar? over))
        {
            return over;
        }

        return MetarParser.FindStation(Metars, airportId);
    }

    /// <summary>
    /// Weather describing the air mass at a geographic position: the METAR of the
    /// nearest reporting station within <paramref name="maxRangeNm"/>. Returns the
    /// station's airport id (FAA-lookup form) alongside the parsed METAR so callers
    /// can resolve the station elevation as the AGL→MSL datum for its cloud bases.
    /// Returns null when no station is within range — the local air mass is unknown
    /// and callers should fall back to their no-weather behavior.
    /// </summary>
    public (MetarParser.ParsedMetar Metar, string StationAirportId)? GetWeatherNearPosition(LatLon position, double maxRangeNm)
    {
        _stationIndex ??= BuildStationIndex();

        string? nearestId = null;
        double nearestDist = maxRangeNm;
        foreach ((string? airportId, LatLon stationPos) in _stationIndex)
        {
            double dist = GeoMath.DistanceNm(position, stationPos);
            if (dist <= nearestDist)
            {
                nearestDist = dist;
                nearestId = airportId;
            }
        }

        // Interpolated overrides can carry stations that have no METAR text in
        // Metars (weather timeline transitions replace parsed values wholesale),
        // so their keys are candidates too. Resolved per call, not cached —
        // ParsedMetarOverrides mutates at runtime while the Metars index does not.
        if (ParsedMetarOverrides is not null)
        {
            foreach (string stationKey in ParsedMetarOverrides.Keys)
            {
                (string AirportId, LatLon Position)? resolved = ResolveStationAirport(stationKey);
                if (resolved is not { } station)
                {
                    continue;
                }

                double dist = GeoMath.DistanceNm(position, station.Position);
                if (dist <= nearestDist)
                {
                    nearestDist = dist;
                    nearestId = station.AirportId;
                }
            }
        }

        if (nearestId is null)
        {
            return null;
        }

        MetarParser.ParsedMetar? metar = GetWeatherForAirport(nearestId);
        return metar is null ? null : (metar, nearestId);
    }

    private double? _surfaceElevationFt;
    private bool _surfaceElevationResolved;

    /// <summary>
    /// Ground elevation (ft MSL) the wind-variability altitude taper is referenced to.
    /// Resolved from the profile's first nav-database-known METAR station — real profiles
    /// often author their lowest wind layer well above the field (or, for live weather, at
    /// 0 MSL regardless of terrain), so the layer altitude is not a usable ground datum:
    /// it would disable variability entirely at high-elevation airports and shift the
    /// taper band at airports whose lowest layer is aloft. Falls back to the lowest wind
    /// layer's altitude when no station resolves. Cached per profile; timeline collapse
    /// builds a fresh profile every second, so the cache follows the weather.
    /// </summary>
    public double SurfaceElevationFt()
    {
        if (Volatile.Read(ref _surfaceElevationResolved))
        {
            return _surfaceElevationFt ?? (_windLayers.Count > 0 ? _windLayers[0].Altitude : 0);
        }

        double? found = null;
        foreach (string metarStr in Metars)
        {
            MetarParser.ParsedMetar? parsed = MetarParser.Parse(metarStr);
            if (parsed is null)
            {
                continue;
            }

            if (ResolveStationElevationFt(parsed.StationId) is { } resolved)
            {
                found = resolved;
                break;
            }
        }

        // The value before the flag, as in SurfaceAltimeterInHg: the surface wind field keeps what it reads here.
        _surfaceElevationFt = found;
        Volatile.Write(ref _surfaceElevationResolved, true);
        return found ?? (_windLayers.Count > 0 ? _windLayers[0].Altitude : 0);
    }

    /// <summary>A METAR station's field elevation (ft MSL), by its id or that without the ICAO 'K'; null when unknown.</summary>
    internal static double? ResolveStationElevationFt(string stationId)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        double? elevation = navDb.GetAirportElevation(stationId);
        if ((elevation is null) && (stationId.Length == 4) && (stationId[0] is 'K' or 'k'))
        {
            elevation = navDb.GetAirportElevation(stationId[1..]);
        }

        return elevation;
    }

    /// <summary>The altimeter setting a METAR carries when none is reported: standard pressure, inches of mercury.</summary>
    public const double StandardAltimeterInHg = 29.92;

    private double _surfaceAltimeterInHg;
    private bool _surfaceAltimeterResolved;

    /// <summary>
    /// The altimeter setting (inHg) of the profile's first METAR that reports one, or <see cref="StandardAltimeterInHg"/> when
    /// none does. With <see cref="SurfaceElevationFt"/> it gives the surface's pressure altitude, the floor below which a GFS
    /// grid's isobaric levels lie under (or too near) the ground. Cached per profile; safe to call from the tick thread and a
    /// hub thread at once: the value is written before the flag that publishes it, so a reader sees either no value (and
    /// computes the same one itself) or the whole value.
    /// </summary>
    public double SurfaceAltimeterInHg()
    {
        if (Volatile.Read(ref _surfaceAltimeterResolved))
        {
            return _surfaceAltimeterInHg;
        }

        double altimeter = StandardAltimeterInHg;
        foreach (string metarStr in Metars)
        {
            if (MetarParser.Parse(metarStr)?.AltimeterInHg is { } reported)
            {
                altimeter = reported;
                break;
            }
        }

        _surfaceAltimeterInHg = altimeter;
        Volatile.Write(ref _surfaceAltimeterResolved, true);
        return altimeter;
    }

    private List<(string AirportId, LatLon Position)> BuildStationIndex()
    {
        var index = new List<(string, LatLon)>();
        foreach (string metarStr in Metars)
        {
            MetarParser.ParsedMetar? parsed = MetarParser.Parse(metarStr);
            if (parsed is null)
            {
                continue;
            }

            if (ResolveStationAirport(parsed.StationId) is { } station)
            {
                index.Add(station);
            }
        }
        return index;
    }

    /// <summary>
    /// Resolves a METAR station id to a nav-database airport position, trying the
    /// id as-is and then with the ICAO 'K' prefix stripped (FAA-lookup form).
    /// Returns the ORIGINAL id — <see cref="GetWeatherForAirport"/> needs it to hit
    /// <see cref="ParsedMetarOverrides"/> (keyed by station id) and exact METAR
    /// matches, and <c>NavigationDatabase.GetAirportElevation</c> accepts either
    /// form. Null if the station is not in the nav database.
    /// </summary>
    internal static (string AirportId, LatLon Position)? ResolveStationAirport(string stationId)
    {
        NavigationDatabase navDb = NavigationDatabase.Instance;
        (double Lat, double Lon)? pos = navDb.GetAirportPosition(stationId);
        if (pos is null && stationId.Length == 4 && (stationId[0] is 'K' or 'k'))
        {
            pos = navDb.GetAirportPosition(stationId[1..]);
        }
        if (pos is null)
        {
            return null;
        }

        return (stationId, new LatLon(pos.Value.Lat, pos.Value.Lon));
    }
}
