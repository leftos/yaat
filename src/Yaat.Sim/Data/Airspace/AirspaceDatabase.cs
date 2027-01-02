using System.IO.Compression;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Airspace;

public sealed class AirspaceDatabase(IReadOnlyList<AirspaceVolume> volumes)
{
    private const string DefaultFixtureRelativePath = "Data/Airspace";

    private static readonly ILogger Log = SimLog.CreateLogger<AirspaceDatabase>();
    private static readonly Lazy<AirspaceDatabase> DefaultInstance = CreateDefaultLoader(LoadDefault);

    /// <summary>
    /// Creates the lazy loader backing <see cref="Default"/>. A failed load is retried on the next access and is never cached.
    /// </summary>
    internal static Lazy<AirspaceDatabase> CreateDefaultLoader(Func<AirspaceDatabase> load) => new(load, LazyThreadSafetyMode.PublicationOnly);

    public static AirspaceDatabase Default => DefaultInstance.Value;

    public IReadOnlyList<AirspaceVolume> Volumes { get; } = volumes;

    private readonly List<AirspaceVolume> _bravoVolumes = [.. volumes.Where(v => v.Class == AirspaceClass.Bravo)];

    /// <summary>Every Class B volume, in fixture order.</summary>
    public IReadOnlyList<AirspaceVolume> BravoVolumes => _bravoVolumes;

    private readonly ClassBIndex _classB = BuildClassB(volumes);

    /// <summary>
    /// The name a Class B is known by across all of its shelf volumes: the volume's <see cref="AirspaceVolume.Ident"/>, else
    /// its <see cref="AirspaceVolume.IcaoId"/>.
    /// </summary>
    public static string ClassBAreaName(AirspaceVolume volume) => string.IsNullOrWhiteSpace(volume.Ident) ? volume.IcaoId : volume.Ident;

    /// <summary>
    /// The Class B volumes grouped by <see cref="ClassBAreaName"/> (case-insensitive), in fixture order; built once when the
    /// database is constructed, so a per-tick lookup allocates nothing.
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<AirspaceVolume>> ClassBAreas => _classB.ByName;

    /// <summary>
    /// The Class B areas in <see cref="ClassBAreas"/> enumeration order, built once beside it so a sweep of every area walks a
    /// list by index and allocates nothing.
    /// </summary>
    public IReadOnlyList<IReadOnlyList<AirspaceVolume>> ClassBAreaList => _classB.Ordered;

    /// <summary>Every volume of the Class B named <paramref name="areaName"/> (case-insensitive); empty for an unknown name.</summary>
    public IReadOnlyList<AirspaceVolume> ClassBArea(string areaName) =>
        ClassBAreas.TryGetValue(areaName, out IReadOnlyList<AirspaceVolume>? area) ? area : [];

    /// <summary>The Class B areas by name and in that enumeration order, both built by one pass over the volumes.</summary>
    private sealed record ClassBIndex(Dictionary<string, IReadOnlyList<AirspaceVolume>> ByName, IReadOnlyList<IReadOnlyList<AirspaceVolume>> Ordered);

    private static ClassBIndex BuildClassB(IReadOnlyList<AirspaceVolume> volumes)
    {
        var areas = new Dictionary<string, List<AirspaceVolume>>(StringComparer.OrdinalIgnoreCase);
        foreach (AirspaceVolume volume in volumes)
        {
            if (volume.Class != AirspaceClass.Bravo)
            {
                continue;
            }

            string name = ClassBAreaName(volume);
            if (!areas.TryGetValue(name, out List<AirspaceVolume>? list))
            {
                list = [];
                areas[name] = list;
            }

            list.Add(volume);
        }

        var byName = areas.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<AirspaceVolume>)pair.Value, StringComparer.OrdinalIgnoreCase);
        return new ClassBIndex(byName, [.. byName.Values]);
    }

    public IEnumerable<AirspaceVolume> FindContaining(LatLon position, double altitudeFtMsl) =>
        Volumes.Where(v => v.Contains(position, altitudeFtMsl));

    /// <summary>
    /// The volume with this <see cref="AirspaceVolume.Id"/>, or null when the fixture no longer carries it.
    /// Phases persist the id rather than the volume so a restored snapshot can re-resolve the polygon it
    /// is holding clear of.
    /// </summary>
    public AirspaceVolume? FindById(string id) =>
        string.IsNullOrEmpty(id) ? null : Volumes.FirstOrDefault(v => string.Equals(v.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// True when the aircraft is laterally inside a Class B footprint but below its floor — the airspace
    /// "underlying" Class B, where 14 CFR 91.117(c) caps indicated airspeed at 200 kt. Iterates a
    /// pre-filtered Bravo list because <see cref="FlightPhysics"/> asks this on every speed update.
    /// </summary>
    public bool IsUnderClassBShelf(LatLon position, double altitudeFtMsl)
    {
        foreach (AirspaceVolume volume in _bravoVolumes)
        {
            if (altitudeFtMsl < volume.LowerFtMsl && volume.ContainsLateral(position))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// A Class B volume that a level track from <paramref name="from"/> along <paramref name="track"/> at
    /// <paramref name="groundSpeedKts"/> enters within <paramref name="lookaheadSeconds"/>, or null. Volumes the start
    /// point already lies in are skipped, and so are volumes whose altitude band does not hold
    /// <paramref name="altitudeFtMsl"/>: a level track under a shelf never enters it. <paramref name="identFilter"/>,
    /// when given, keeps only the volumes of the Class B with that area name (<see cref="ClassBAreaName"/>, case-insensitive).
    /// </summary>
    public AirspaceVolume? FindLevelTrackClassBEntry(
        LatLon from,
        double altitudeFtMsl,
        TrueHeading track,
        double groundSpeedKts,
        double lookaheadSeconds,
        string? identFilter
    )
    {
        double distanceNm = Math.Max(groundSpeedKts, 0.0) * lookaheadSeconds / 3600.0;
        if (distanceNm <= 0)
        {
            return null;
        }

        LatLon to = GeoMath.ProjectPoint(from, track, distanceNm);
        foreach (AirspaceVolume volume in _bravoVolumes)
        {
            if ((identFilter is not null) && !string.Equals(ClassBAreaName(volume), identFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (volume.Contains(from, altitudeFtMsl))
            {
                continue;
            }

            if (volume.Contains(to, altitudeFtMsl) || volume.Crosses(from, to, altitudeFtMsl, out _))
            {
                return volume;
            }
        }

        return null;
    }

    /// <summary>
    /// The Class B volumes that hold <paramref name="position"/> at <paramref name="elevationFtMsl"/> — for an airport,
    /// the Class B surface areas it sits in, which an aircraft must enter to land there. An airport beneath a shelf is
    /// in none of them.
    /// </summary>
    public IEnumerable<AirspaceVolume> FindClassBContaining(LatLon position, double elevationFtMsl) =>
        _bravoVolumes.Where(v => v.Contains(position, elevationFtMsl));

    public AirspaceBoundaryCrossing? FindFirstProjectedEntry(AircraftState aircraft, double lookaheadSeconds) =>
        FindFirstProjectedEntry(aircraft, lookaheadSeconds, Volumes);

    /// <summary>
    /// <see cref="FindFirstProjectedEntry(AircraftState, double)"/> over the volumes of one class only, so an earlier
    /// entry into another class does not hide it.
    /// </summary>
    public AirspaceBoundaryCrossing? FindFirstProjectedEntry(AircraftState aircraft, double lookaheadSeconds, AirspaceClass onlyClass) =>
        FindFirstProjectedEntry(
            aircraft,
            lookaheadSeconds,
            onlyClass == AirspaceClass.Bravo ? _bravoVolumes : [.. Volumes.Where(v => v.Class == onlyClass)]
        );

    /// <summary>
    /// <see cref="FindFirstProjectedEntry(AircraftState, double)"/> over <paramref name="volumes"/> only, so an earlier entry
    /// into any other volume does not hide one of them (one Class B's shelves, for a clearance held into that Class B).
    /// </summary>
    public static AirspaceBoundaryCrossing? FindFirstProjectedEntry(
        AircraftState aircraft,
        double lookaheadSeconds,
        IReadOnlyList<AirspaceVolume> volumes
    )
    {
        if (lookaheadSeconds <= 0)
        {
            return null;
        }

        LatLon from = aircraft.Position;
        LatLon to = ProjectPosition(aircraft, lookaheadSeconds);
        double projectedAltitude = ProjectAltitude(aircraft, lookaheadSeconds);
        double lookaheadNm = GeoMath.DistanceNm(from, to);
        AirspaceBoundaryCrossing? best = null;
        foreach (AirspaceVolume volume in volumes)
        {
            if (volume.Contains(from, aircraft.Altitude))
            {
                continue;
            }

            if (volume.Contains(to, projectedAltitude))
            {
                ConsiderCandidate(volume, to, lookaheadSeconds, projectedAltitude);
            }

            if (lookaheadNm > 0)
            {
                foreach (LatLon intersection in volume.FindLateralIntersections(from, to))
                {
                    double distanceNm = GeoMath.DistanceNm(from, intersection);
                    double timeToEntrySeconds = Math.Clamp(distanceNm / lookaheadNm, 0.0, 1.0) * lookaheadSeconds;
                    double altitudeAtIntersection = ProjectAltitude(aircraft, timeToEntrySeconds);
                    if (volume.ContainsAltitude(altitudeAtIntersection))
                    {
                        ConsiderCandidate(volume, intersection, timeToEntrySeconds, altitudeAtIntersection);
                    }
                }
            }

            ConsiderVerticalEntry(volume, volume.LowerFtMsl);
            ConsiderVerticalEntry(volume, volume.UpperFtMsl);
        }

        return best;

        void ConsiderVerticalEntry(AirspaceVolume volume, double boundaryAltitudeFtMsl)
        {
            double currentAltitude = aircraft.Altitude;
            double verticalSpeed = aircraft.VerticalSpeed;
            if (Math.Abs(verticalSpeed) < 1.0)
            {
                return;
            }

            bool crossesBoundary =
                ((currentAltitude < boundaryAltitudeFtMsl) && (projectedAltitude >= boundaryAltitudeFtMsl))
                || ((currentAltitude > boundaryAltitudeFtMsl) && (projectedAltitude <= boundaryAltitudeFtMsl));
            if (!crossesBoundary)
            {
                return;
            }

            double timeToEntrySeconds = Math.Abs((boundaryAltitudeFtMsl - currentAltitude) / verticalSpeed) * 60.0;
            if (timeToEntrySeconds < 0 || timeToEntrySeconds > lookaheadSeconds)
            {
                return;
            }

            LatLon position = ProjectPosition(aircraft, timeToEntrySeconds);
            if (volume.ContainsLateral(position))
            {
                ConsiderCandidate(volume, position, timeToEntrySeconds, boundaryAltitudeFtMsl);
            }
        }

        void ConsiderCandidate(AirspaceVolume volume, LatLon position, double timeToEntrySeconds, double altitudeFtMsl)
        {
            if (!volume.Contains(position, altitudeFtMsl))
            {
                return;
            }

            double distanceNm = GeoMath.DistanceNm(from, position);
            if (best is null || timeToEntrySeconds < best.TimeToEntrySeconds)
            {
                best = new AirspaceBoundaryCrossing
                {
                    Volume = volume,
                    Intersection = position,
                    DistanceNm = distanceNm,
                    LookaheadSeconds = lookaheadSeconds,
                    TimeToEntrySeconds = timeToEntrySeconds,
                    EntryAltitudeFtMsl = altitudeFtMsl,
                };
            }
        }
    }

    internal static LatLon ProjectPosition(AircraftState aircraft, double lookaheadSeconds)
    {
        double distanceNm = Math.Max(aircraft.GroundSpeed, 0.0) * lookaheadSeconds / 3600.0;
        return distanceNm <= 0 ? aircraft.Position : GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueTrack, distanceNm);
    }

    internal static double ProjectAltitude(AircraftState aircraft, double lookaheadSeconds)
    {
        double current = aircraft.Altitude;
        double projected = current + aircraft.VerticalSpeed * lookaheadSeconds / 60.0;
        double? goal = ResolveAltitudeGoal(aircraft);
        if (goal is null)
        {
            return projected;
        }

        if (aircraft.VerticalSpeed > 0 && goal.Value >= current)
        {
            return Math.Min(projected, goal.Value);
        }

        if (aircraft.VerticalSpeed < 0 && goal.Value <= current)
        {
            return Math.Max(projected, goal.Value);
        }

        return projected;
    }

    /// <summary>
    /// The altitude the aircraft is flying to: its target held between its floor and ceiling, or the floor or ceiling it is
    /// outside of; null when it has none.
    /// </summary>
    internal static double? ResolveAltitudeGoal(AircraftState aircraft)
    {
        double? goal = aircraft.Targets.TargetAltitude;
        if (aircraft.Targets.AltitudeFloor is { } floor)
        {
            goal = goal is null ? (aircraft.Altitude < floor ? floor : null) : Math.Max(goal.Value, floor);
        }

        if (aircraft.Targets.AltitudeCeiling is { } ceiling)
        {
            goal = goal is null ? (aircraft.Altitude > ceiling ? ceiling : null) : Math.Min(goal.Value, ceiling);
        }

        return goal;
    }

    public static AirspaceDatabase LoadDefault()
    {
        string baseDir = AppContext.BaseDirectory;
        string dataDir = Path.Combine(baseDir, DefaultFixtureRelativePath.Replace('/', Path.DirectorySeparatorChar));
        string[] files = FindGeoJsonFiles(dataDir);

        if (files.Length == 0)
        {
            files = FindGeoJsonFiles(baseDir);
        }

        if (files.Length == 0)
        {
            List<string> sourcePaths = FindFixturesFromWorkingTree();
            if (sourcePaths.Count > 0)
            {
                files = [.. sourcePaths];
            }
            else
            {
                Log.NoFAAAirspaceFixturesFoundUnder(dataDir);
                return new AirspaceDatabase([]);
            }
        }

        return FromGeoJsonFiles(files);
    }

    private static List<string> FindFixturesFromWorkingTree()
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "Yaat.Sim", DefaultFixtureRelativePath.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(candidate))
            {
                return [.. FindGeoJsonFiles(candidate)];
            }

            dir = dir.Parent;
        }

        return [];
    }

    private static string[] FindGeoJsonFiles(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return [];
        }

        return [.. Directory.GetFiles(directory, "*.geojson"), .. Directory.GetFiles(directory, "*.geojson.br")];
    }

    public static AirspaceDatabase FromGeoJsonFiles(IEnumerable<string> paths)
    {
        var volumesById = new Dictionary<string, AirspaceVolume>(StringComparer.OrdinalIgnoreCase);
        foreach (string? path in paths.Order(StringComparer.OrdinalIgnoreCase))
        {
            AirspaceDatabase db = FromGeoJson(ReadGeoJsonText(path));
            foreach (AirspaceVolume volume in db.Volumes)
            {
                volumesById.TryAdd(volume.Id, volume);
            }
        }

        return new AirspaceDatabase([.. volumesById.Values]);
    }

    private static string ReadGeoJsonText(string path)
    {
        try
        {
            if (!path.EndsWith(".br", StringComparison.OrdinalIgnoreCase))
            {
                return File.ReadAllText(path);
            }

            using FileStream file = File.OpenRead(path);
            using var brotli = new BrotliStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(brotli);
            return reader.ReadToEnd();
        }
        catch (InvalidDataException ex)
        {
            throw ReadFailure(path, ex);
        }
        catch (IOException ex)
        {
            throw ReadFailure(path, ex);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw ReadFailure(path, ex);
        }
        catch (InvalidOperationException ex)
        {
            throw ReadFailure(path, ex);
        }
    }

    private static InvalidDataException ReadFailure(string path, Exception inner)
    {
        Log.FailedToReadAirspaceFixture(inner, path);
        return new InvalidDataException($"Failed to read airspace fixture {path}", inner);
    }

    public static AirspaceDatabase FromGeoJson(string geoJson)
    {
        using var doc = JsonDocument.Parse(geoJson);
        JsonElement root = doc.RootElement;
        if (!root.TryGetProperty("features", out JsonElement features) || features.ValueKind != JsonValueKind.Array)
        {
            return new AirspaceDatabase([]);
        }

        var volumes = new List<AirspaceVolume>();
        foreach (JsonElement feature in features.EnumerateArray())
        {
            AirspaceVolume? volume = ParseFeature(feature);
            if (volume is not null)
            {
                volumes.Add(volume);
            }
        }

        return new AirspaceDatabase(volumes);
    }

    private static AirspaceVolume? ParseFeature(JsonElement feature)
    {
        if (!feature.TryGetProperty("properties", out JsonElement props) || !feature.TryGetProperty("geometry", out JsonElement geometry))
        {
            return null;
        }

        string? classText = GetString(props, "CLASS");
        AirspaceClass? airspaceClass = classText switch
        {
            "B" => AirspaceClass.Bravo,
            "C" => AirspaceClass.Charlie,
            _ => (AirspaceClass?)null,
        };
        if (airspaceClass is null)
        {
            return null;
        }

        List<IReadOnlyList<LatLon>> rings = ParseRings(geometry);
        if (rings.Count == 0)
        {
            return null;
        }

        int objectId = GetInt(props, "OBJECTID") ?? 0;
        string ident = GetString(props, "IDENT") ?? "";
        string icaoId = GetString(props, "ICAO_ID") ?? "";
        string name = GetString(props, "NAME") ?? ident;
        int lower = ResolveAltitudeFt(props, "LOWER", defaultValue: 0);
        int upper = ResolveAltitudeFt(props, "UPPER", defaultValue: int.MaxValue);

        return new AirspaceVolume
        {
            Id = objectId > 0 ? $"FAA-AIS-{objectId}" : $"{ident}-{name}-{lower}-{upper}",
            Ident = ident,
            IcaoId = icaoId,
            Name = name,
            Class = airspaceClass.Value,
            LowerFtMsl = lower,
            UpperFtMsl = upper,
            Rings = rings,
        };
    }

    private static int ResolveAltitudeFt(JsonElement props, string prefix, int defaultValue)
    {
        string? code = GetString(props, prefix + "_CODE");
        if (code is "SFC")
        {
            return 0;
        }

        double? value = GetDouble(props, prefix + "_VAL");
        if (value is null || value <= -9990)
        {
            return defaultValue;
        }

        return (int)Math.Round(value.Value);
    }

    private static List<IReadOnlyList<LatLon>> ParseRings(JsonElement geometry)
    {
        var rings = new List<IReadOnlyList<LatLon>>();
        if (!geometry.TryGetProperty("type", out JsonElement typeElement) || !geometry.TryGetProperty("coordinates", out JsonElement coords))
        {
            return rings;
        }

        switch (typeElement.GetString())
        {
            case "Polygon":
                ParsePolygon(coords, rings);
                break;
            case "MultiPolygon":
                foreach (JsonElement polygon in coords.EnumerateArray())
                {
                    ParsePolygon(polygon, rings);
                }
                break;
        }

        return rings;
    }

    private static void ParsePolygon(JsonElement polygon, List<IReadOnlyList<LatLon>> rings)
    {
        foreach (JsonElement ringElement in polygon.EnumerateArray())
        {
            var ring = new List<LatLon>();
            foreach (JsonElement coordinate in ringElement.EnumerateArray())
            {
                JsonElement[] pair = [.. coordinate.EnumerateArray()];
                if (pair.Length < 2)
                {
                    continue;
                }

                ring.Add(new LatLon(pair[1].GetDouble(), pair[0].GetDouble()));
            }

            if (ring.Count >= 4)
            {
                rings.Add(ring);
            }
        }
    }

    private static string? GetString(JsonElement props, string name) =>
        props.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? GetInt(JsonElement props, string name)
    {
        if (!props.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number))
        {
            return number;
        }

        return null;
    }

    private static double? GetDouble(JsonElement props, string name)
    {
        if (!props.TryGetProperty(name, out JsonElement value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
        {
            return number;
        }

        return null;
    }
}

internal static partial class AirspaceDatabaseLog
{
    [LoggerMessage(Level = LogLevel.Warning, Message = "No FAA airspace fixtures found under {Path}")]
    internal static partial void NoFAAAirspaceFixturesFoundUnder(this ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to read airspace fixture {Path}")]
    internal static partial void FailedToReadAirspaceFixture(this ILogger logger, Exception ex, string path);
}
