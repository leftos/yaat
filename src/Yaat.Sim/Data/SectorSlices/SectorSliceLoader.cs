using System.Text.Json;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Data.SectorSlices;

/// <summary>
/// Loads the ARTCC sector slices: each <c>{artccsBaseDir}/{ARTCC}/SectorSlices/index.json</c> names its areas, sectors, default
/// owners and TRACON flow rules, and the GeoJSON shape files beside it hold the shelves (one Polygon feature per shelf, with
/// <c>minAlt</c>/<c>maxAlt</c> in hundreds of feet).
/// </summary>
public static class SectorSliceLoader
{
    /// <summary>
    /// Scans <c>{artccsBaseDir}/{ARTCC}/SectorSlices/index.json</c> across every ARTCC subdirectory. A malformed entry, rule or
    /// feature gives one warning and the rest loads.
    /// </summary>
    public static SectorSliceCatalog LoadAll(string artccsBaseDir)
    {
        var areas = new List<SectorArea>();
        var warnings = new List<string>();

        if (!Directory.Exists(artccsBaseDir))
        {
            warnings.Add($"ARTCCs directory not found: {artccsBaseDir}");
            return new SectorSliceCatalog(areas, warnings);
        }

        foreach (string artccDir in Directory.EnumerateDirectories(artccsBaseDir).Order(StringComparer.Ordinal))
        {
            string indexPath = Path.Combine(artccDir, "SectorSlices", "index.json");
            if (File.Exists(indexPath))
            {
                new SectorSliceIndexReader(indexPath, warnings).ReadInto(areas);
            }
        }

        return new SectorSliceCatalog(areas, warnings);
    }
}

internal sealed class SectorSliceIndexReader(string indexPath, List<string> warnings)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly string _categoryDir = Path.GetDirectoryName(indexPath) ?? "";
    private readonly Dictionary<string, List<SectorShelf>> _shapes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _failedShapes = new(StringComparer.Ordinal);

    public void ReadInto(List<SectorArea> areas)
    {
        if (_categoryDir.Length == 0)
        {
            warnings.Add($"{indexPath}: has no directory, skipping");
            return;
        }

        SectorSliceIndexFile? index;
        try
        {
            index = JsonSerializer.Deserialize<SectorSliceIndexFile>(File.ReadAllText(indexPath), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Failed to parse {indexPath}: {ex.Message}");
            return;
        }

        if (index?.Areas is null)
        {
            warnings.Add($"{indexPath}: no areas");
            return;
        }

        for (int i = 0; i < index.Areas.Count; i++)
        {
            SectorArea? area = ReadArea(index.Areas[i], $"{indexPath} areas[{i}]");
            if (area is not null)
            {
                areas.Add(area);
            }
        }
    }

    private SectorArea? ReadArea(SectorSliceIndexArea? entry, string location)
    {
        if (entry is null)
        {
            warnings.Add($"{location}: is null, skipping");
            return null;
        }

        if (string.IsNullOrWhiteSpace(entry.Name))
        {
            warnings.Add($"{location}: missing name, skipping");
            return null;
        }

        return entry.Kind switch
        {
            "center" => ReadCenterArea(entry.Name, entry, location),
            "tracon" => ReadTraconArea(entry.Name, entry, location),
            _ => SkipArea($"{location} ({entry.Name}): kind '{entry.Kind}' is neither center nor tracon, skipping"),
        };
    }

    private SectorArea? SkipArea(string warning)
    {
        warnings.Add(warning);
        return null;
    }

    private SectorArea ReadCenterArea(string name, SectorSliceIndexArea entry, string location)
    {
        var sectors = new List<SectorDefinition>();
        foreach ((SectorSliceIndexSector sector, string sectorLocation, SectorOwner owner) in ValidSectors(entry, location))
        {
            if (sector.Shape is null)
            {
                warnings.Add($"{sectorLocation}: a center sector needs a shape, skipping");
                continue;
            }

            List<SectorShelf>? shelves = LoadShape(sector.Shape, sectorLocation);
            if (shelves is not null)
            {
                sectors.Add(new SectorDefinition(sector.Name!, owner, shelves, new Dictionary<string, IReadOnlyList<SectorShelf>>()));
            }
        }

        return new SectorArea(name, SectorAreaKind.Center, null, [], sectors);
    }

    private SectorArea? ReadTraconArea(string name, SectorSliceIndexArea entry, string location)
    {
        if (string.IsNullOrWhiteSpace(entry.DefaultFlow))
        {
            return SkipArea($"{location} ({name}): a tracon area needs a defaultFlow, skipping");
        }

        List<SectorFlowRule> rules = ReadRules(entry, location);
        HashSet<string> flows = [entry.DefaultFlow, .. rules.Select(r => r.Flow)];
        var sectors = new List<SectorDefinition>();
        foreach ((SectorSliceIndexSector sector, string sectorLocation, SectorOwner owner) in ValidSectors(entry, location))
        {
            if (sector.Shapes is null)
            {
                warnings.Add($"{sectorLocation}: a tracon sector needs shapes, skipping");
                continue;
            }

            Dictionary<string, IReadOnlyList<SectorShelf>> byFlow = ReadFlowShapes(sector.Shapes, flows, sectorLocation);
            if (byFlow.Count > 0)
            {
                sectors.Add(new SectorDefinition(sector.Name!, owner, [], byFlow));
            }
        }

        return new SectorArea(name, SectorAreaKind.Tracon, entry.DefaultFlow, rules, sectors);
    }

    private Dictionary<string, IReadOnlyList<SectorShelf>> ReadFlowShapes(Dictionary<string, string?> shapes, HashSet<string> flows, string location)
    {
        var byFlow = new Dictionary<string, IReadOnlyList<SectorShelf>>(StringComparer.Ordinal);
        foreach ((string flow, string? shape) in shapes)
        {
            if (!flows.Contains(flow))
            {
                warnings.Add($"{location}: shapes key '{flow}' is not one of the area's flows, skipping");
                continue;
            }

            if (string.IsNullOrWhiteSpace(shape))
            {
                warnings.Add($"{location} shapes.{flow}: no shape file, skipping");
                continue;
            }

            List<SectorShelf>? shelves = LoadShape(shape, $"{location} shapes.{flow}");
            if (shelves is not null)
            {
                byFlow[flow] = shelves;
            }
        }

        foreach (string flow in flows.Where(f => (!shapes.ContainsKey(f))).Order(StringComparer.Ordinal))
        {
            warnings.Add($"{location}: no shape for flow '{flow}'");
        }

        return byFlow;
    }

    private List<SectorFlowRule> ReadRules(SectorSliceIndexArea entry, string location)
    {
        var rules = new List<SectorFlowRule>();
        List<SectorSliceIndexFlowRule> entries = entry.FlowRules ?? [];
        for (int i = 0; i < entries.Count; i++)
        {
            SectorFlowRule? rule = ReadRule(entries[i], $"{location} flowRules[{i}]");
            if (rule is not null)
            {
                rules.Add(rule);
            }
        }

        return rules;
    }

    private SectorFlowRule? ReadRule(SectorSliceIndexFlowRule? rule, string location)
    {
        if (rule is null)
        {
            warnings.Add($"{location}: is null, skipping");
            return null;
        }

        SectorFlowRuleUse? use = ParseUse(rule.On);
        if ((use is null) || (!IsComplete(rule)))
        {
            return FailRule(location);
        }

        List<string> runways = NormalizeRunways(rule.Runways!, location);
        if (runways.Count == 0)
        {
            return FailRule(location);
        }

        return new SectorFlowRule(rule.Flow!, rule.Airport!, use.Value, runways);
    }

    private static bool IsComplete(SectorSliceIndexFlowRule rule) =>
        (!string.IsNullOrWhiteSpace(rule.Flow)) && (!string.IsNullOrWhiteSpace(rule.Airport)) && (rule.Runways is { Count: > 0 });

    private SectorFlowRule? FailRule(string location)
    {
        warnings.Add($"{location}: needs flow, airport, runways and on (arrival or any), skipping");
        return null;
    }

    private static SectorFlowRuleUse? ParseUse(string? on) =>
        on switch
        {
            "arrival" => SectorFlowRuleUse.Arrival,
            "any" => SectorFlowRuleUse.Any,
            _ => null,
        };

    private List<string> NormalizeRunways(List<string> runways, string location)
    {
        var normalized = new List<string>();
        foreach (string? runway in runways)
        {
            if (string.IsNullOrWhiteSpace(runway))
            {
                warnings.Add($"{location}: a runway ident is blank, skipping");
                continue;
            }

            normalized.Add(RunwayIdentifier.NormalizeDesignator(runway.Trim().ToUpperInvariant()));
        }

        return normalized;
    }

    private IEnumerable<(SectorSliceIndexSector Sector, string Location, SectorOwner Owner)> ValidSectors(SectorSliceIndexArea entry, string location)
    {
        List<SectorSliceIndexSector> sectors = entry.Sectors ?? [];
        for (int i = 0; i < sectors.Count; i++)
        {
            SectorSliceIndexSector? sector = sectors[i];
            if (sector is null)
            {
                warnings.Add($"{location} ({entry.Name}) sectors[{i}]: is null, skipping");
                continue;
            }

            string sectorLocation = $"{location} ({entry.Name}) sectors[{i}] ({sector.Name})";
            if (
                string.IsNullOrWhiteSpace(sector.Name)
                || string.IsNullOrWhiteSpace(sector.Owner?.Facility)
                || string.IsNullOrWhiteSpace(sector.Owner.PositionId)
            )
            {
                warnings.Add($"{sectorLocation}: needs a name and an owner facility and positionId, skipping");
                continue;
            }

            yield return (sector, sectorLocation, new SectorOwner(sector.Owner.Facility, sector.Owner.PositionId));
        }
    }

    private List<SectorShelf>? LoadShape(string relativePath, string location)
    {
        if (_shapes.TryGetValue(relativePath, out List<SectorShelf>? cached))
        {
            return cached;
        }

        if (_failedShapes.Contains(relativePath))
        {
            return null;
        }

        string path = Path.Combine(_categoryDir, relativePath);
        if (!File.Exists(path))
        {
            warnings.Add($"{location}: shape file not found: {relativePath}, skipping");
            _failedShapes.Add(relativePath);
            return null;
        }

        List<SectorShelf>? shelves = new SectorShapeParser(relativePath, warnings).Parse(path);
        if (shelves is null)
        {
            _failedShapes.Add(relativePath);
            return null;
        }

        _shapes[relativePath] = shelves;
        return shelves;
    }
}

internal sealed class SectorShapeParser(string name, List<string> warnings)
{
    public List<SectorShelf>? Parse(string path)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Failed to parse {name}: {ex.Message}");
            return null;
        }

        using (doc)
        {
            JsonElement root = doc.RootElement;
            if (
                (root.ValueKind != JsonValueKind.Object)
                || (!root.TryGetProperty("features", out JsonElement features))
                || (features.ValueKind != JsonValueKind.Array)
            )
            {
                warnings.Add($"{name}: not a FeatureCollection, skipping");
                return null;
            }

            var shelves = new List<SectorShelf>();
            int i = 0;
            foreach (JsonElement feature in features.EnumerateArray())
            {
                SectorShelf? shelf = ParseFeature(feature, $"{name}#{i}");
                if (shelf is not null)
                {
                    shelves.Add(shelf);
                }

                i++;
            }

            return shelves;
        }
    }

    private SectorShelf? ParseFeature(JsonElement feature, string location)
    {
        if (feature.ValueKind != JsonValueKind.Object)
        {
            warnings.Add($"{location}: feature is not an object, skipping");
            return null;
        }

        if (!TryReadAltitudes(feature, out int minAlt, out int maxAlt))
        {
            warnings.Add($"{location}: missing minAlt/maxAlt, skipping");
            return null;
        }

        if (!TryReadRing(feature, location, out JsonElement ringElement))
        {
            return null;
        }

        List<LatLon>? ring = ReadRing(ringElement, location);
        if (ring is null)
        {
            return null;
        }

        // A feature with an empty ring (the shipped tracon/d/sfow-richmond.geojson) holds no area, so it is skipped silently.
        if (ring.Count == 0)
        {
            return null;
        }

        if (ring.Count < 4)
        {
            warnings.Add($"{location}: ring has {ring.Count} positions, needs at least 4, skipping");
            return null;
        }

        return new SectorShelf(minAlt, maxAlt, ring);
    }

    private static bool TryReadAltitudes(JsonElement feature, out int minAlt, out int maxAlt)
    {
        minAlt = 0;
        maxAlt = 0;
        return feature.TryGetProperty("properties", out JsonElement props)
            && (props.ValueKind == JsonValueKind.Object)
            && TryReadInt(props, "minAlt", out minAlt)
            && TryReadInt(props, "maxAlt", out maxAlt);
    }

    private static bool TryReadInt(JsonElement props, string name, out int value)
    {
        value = 0;
        return props.TryGetProperty(name, out JsonElement element) && (element.ValueKind == JsonValueKind.Number) && element.TryGetInt32(out value);
    }

    private bool TryReadRing(JsonElement feature, string location, out JsonElement ring)
    {
        ring = default;
        if ((!feature.TryGetProperty("geometry", out JsonElement geometry)) || (geometry.ValueKind != JsonValueKind.Object))
        {
            warnings.Add($"{location}: geometry is not a Polygon, skipping");
            return false;
        }

        if (!TryReadCoordinates(geometry, location, out JsonElement coordinates))
        {
            return false;
        }

        ring = coordinates[0];
        if (ring.ValueKind != JsonValueKind.Array)
        {
            warnings.Add($"{location}: the polygon's first ring is not an array, skipping");
            return false;
        }

        WarnAboutHoles(coordinates, location);
        return true;
    }

    private bool TryReadCoordinates(JsonElement geometry, string location, out JsonElement coordinates)
    {
        coordinates = default;
        if ((!geometry.TryGetProperty("type", out JsonElement type)) || (type.ValueKind != JsonValueKind.String))
        {
            warnings.Add($"{location}: geometry type is not a string, skipping");
            return false;
        }

        if (type.GetString() != "Polygon")
        {
            warnings.Add($"{location}: geometry is not a Polygon, skipping");
            return false;
        }

        if (
            (!geometry.TryGetProperty("coordinates", out coordinates))
            || (coordinates.ValueKind != JsonValueKind.Array)
            || (coordinates.GetArrayLength() == 0)
        )
        {
            warnings.Add($"{location}: geometry has no coordinates, skipping");
            return false;
        }

        return true;
    }

    private void WarnAboutHoles(JsonElement coordinates, string location)
    {
        int rings = coordinates.GetArrayLength();
        if (rings > 1)
        {
            warnings.Add($"{location}: the polygon has {rings} rings, using the first and ignoring the holes");
        }
    }

    private List<LatLon>? ReadRing(JsonElement ringElement, string location)
    {
        var ring = new List<LatLon>();
        foreach (JsonElement position in ringElement.EnumerateArray())
        {
            if (!TryReadPosition(position, out LatLon point))
            {
                warnings.Add($"{location}: a coordinate is not a number, skipping");
                return null;
            }

            ring.Add(point);
        }

        return ring;
    }

    private static bool TryReadPosition(JsonElement position, out LatLon point)
    {
        point = default;
        if ((position.ValueKind != JsonValueKind.Array) || (position.GetArrayLength() < 2))
        {
            return false;
        }

        JsonElement lon = position[0];
        JsonElement lat = position[1];
        if ((lon.ValueKind != JsonValueKind.Number) || (!lon.TryGetDouble(out double longitude)) || (!double.IsFinite(longitude)))
        {
            return false;
        }

        if ((lat.ValueKind != JsonValueKind.Number) || (!lat.TryGetDouble(out double latitude)) || (!double.IsFinite(latitude)))
        {
            return false;
        }

        point = new LatLon(latitude, longitude);
        return true;
    }
}
