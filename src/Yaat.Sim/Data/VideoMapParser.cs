using System.Text.Json;

namespace Yaat.Sim.Data;

/// <summary>
/// Parses GeoJSON FeatureCollections into VideoMapData line geometry: LineString, MultiLineString and polygon rings.
/// Each line carries its feature's ERAM filters and brightness control group, resolved as CRC
/// does: the feature's own <c>filters</c> and <c>bcg</c>, else the file's line defaults (every feature flagged
/// <c>isLineDefaults</c>, in file order, a later one overriding), else no filter and BCG 1. Defaults features (line, text or symbol) draw nothing.
/// </summary>
public static class VideoMapParser
{
    /// <summary>The highest ERAM filter number a line can be in; filter 0 is the lowest.</summary>
    private const int MaxFilter = 40;

    /// <summary>What a line starts from before any line defaults: in no filter, BCG 1.</summary>
    private static readonly LineAttributes NoDefaults = new(0, 1);

    public static VideoMapData Parse(string mapId, string geoJson)
    {
        var lines = new List<VideoMapLine>();

        using var doc = JsonDocument.Parse(geoJson);
        JsonElement root = doc.RootElement;

        if (
            root.TryGetProperty("type", out JsonElement typeProp)
            && (typeProp.GetString() == "FeatureCollection")
            && root.TryGetProperty("features", out JsonElement features)
        )
        {
            ExtractFeatures(features, lines);
        }
        else if (root.TryGetProperty("type", out _))
        {
            // Handle bare geometry (not wrapped in FeatureCollection)
            ExtractLines(root, NoDefaults, lines);
        }

        return new VideoMapData { MapId = mapId, Lines = lines };
    }

    // Every feature's lines but the line defaults', each with its feature's filters and BCG over the file's line defaults.
    private static void ExtractFeatures(JsonElement features, List<VideoMapLine> lines)
    {
        LineAttributes defaults = ResolveLineDefaults(features);
        foreach (JsonElement feature in features.EnumerateArray())
        {
            JsonElement properties = PropertiesOf(feature);
            if (IsDefaults(properties))
            {
                continue;
            }

            if (!feature.TryGetProperty("geometry", out JsonElement geometry) || (geometry.ValueKind == JsonValueKind.Null))
            {
                continue;
            }

            ExtractLines(geometry, AttributesOf(properties, defaults), lines);
        }
    }

    // The file's line defaults: each isLineDefaults feature in file order over the one before it, from NoDefaults.
    private static LineAttributes ResolveLineDefaults(JsonElement features)
    {
        LineAttributes defaults = NoDefaults;
        foreach (JsonElement feature in features.EnumerateArray())
        {
            JsonElement properties = PropertiesOf(feature);
            if (IsLineDefaults(properties))
            {
                defaults = AttributesOf(properties, defaults);
            }
        }

        return defaults;
    }

    // The feature's properties object, or an undefined element when it has none.
    private static JsonElement PropertiesOf(JsonElement feature) =>
        (feature.TryGetProperty("properties", out JsonElement properties) && (properties.ValueKind == JsonValueKind.Object)) ? properties : default;

    private static bool IsLineDefaults(JsonElement properties) => IsFlagged(properties, "isLineDefaults");

    // Whether the feature sets defaults (line, text or symbol), which CRC never draws as a feature whatever its geometry.
    private static bool IsDefaults(JsonElement properties) =>
        IsFlagged(properties, "isLineDefaults") || IsFlagged(properties, "isTextDefaults") || IsFlagged(properties, "isSymbolDefaults");

    private static bool IsFlagged(JsonElement properties, string flagName) =>
        (properties.ValueKind == JsonValueKind.Object)
        && properties.TryGetProperty(flagName, out JsonElement flag)
        && (flag.ValueKind == JsonValueKind.True);

    // The properties' own filters and BCG, each falling back to fallback's where the properties hold none usable.
    private static LineAttributes AttributesOf(JsonElement properties, LineAttributes fallback) =>
        (properties.ValueKind == JsonValueKind.Object)
            ? new LineAttributes(FilterMaskOf(properties) ?? fallback.FilterMask, BcgOf(properties) ?? fallback.Bcg)
            : fallback;

    // The filters as a mask when they are a non-empty array of ints, numbers outside 0 to 40 left out; else null.
    private static ulong? FilterMaskOf(JsonElement properties)
    {
        if (
            !properties.TryGetProperty("filters", out JsonElement filters)
            || (filters.ValueKind != JsonValueKind.Array)
            || (filters.GetArrayLength() == 0)
        )
        {
            return null;
        }

        ulong mask = 0;
        foreach (JsonElement filter in filters.EnumerateArray())
        {
            if ((filter.ValueKind != JsonValueKind.Number) || !filter.TryGetInt32(out int number))
            {
                return null;
            }

            if (number is >= 0 and <= MaxFilter)
            {
                mask |= 1UL << number;
            }
        }

        return mask;
    }

    // The bcg when it is an int, else null.
    private static int? BcgOf(JsonElement properties) =>
        (properties.TryGetProperty("bcg", out JsonElement bcg) && (bcg.ValueKind == JsonValueKind.Number) && bcg.TryGetInt32(out int value))
            ? value
            : null;

    private static void ExtractLines(JsonElement geometry, LineAttributes attributes, List<VideoMapLine> lines)
    {
        if (!geometry.TryGetProperty("type", out JsonElement geoType))
        {
            return;
        }

        string? type = geoType.GetString();
        if (!geometry.TryGetProperty("coordinates", out JsonElement coords))
        {
            return;
        }

        if (type == "GeometryCollection")
        {
            if (geometry.TryGetProperty("geometries", out JsonElement geoms))
            {
                foreach (JsonElement g in geoms.EnumerateArray())
                {
                    ExtractLines(g, attributes, lines);
                }
            }

            return;
        }

        foreach (JsonElement lineCoords in LineCoordinatesOf(type, coords))
        {
            if (ParseLineString(lineCoords, attributes) is { } line)
            {
                lines.Add(line);
            }
        }
    }

    // The coordinate arrays of each polyline a geometry holds; polygon rings count as lines (outline only).
    private static IEnumerable<JsonElement> LineCoordinatesOf(string? type, JsonElement coords) =>
        type switch
        {
            "LineString" => [coords],
            "MultiLineString" or "Polygon" => coords.EnumerateArray(),
            "MultiPolygon" => coords.EnumerateArray().SelectMany(polygon => polygon.EnumerateArray()),
            _ => [],
        };

    private static VideoMapLine? ParseLineString(JsonElement coordArray, LineAttributes attributes)
    {
        var points = new List<(double Lat, double Lon)>();

        foreach (JsonElement coord in coordArray.EnumerateArray())
        {
            JsonElement[] arr = [.. coord.EnumerateArray()];
            if (arr.Length < 2)
            {
                continue;
            }

            // Skip coordinates with null values
            if ((arr[0].ValueKind == JsonValueKind.Null) || (arr[1].ValueKind == JsonValueKind.Null))
            {
                continue;
            }

            // GeoJSON: [longitude, latitude]
            double lon = arr[0].GetDouble();
            double lat = arr[1].GetDouble();
            points.Add((lat, lon));
        }

        return (points.Count >= 2)
            ? new VideoMapLine
            {
                Points = points,
                FilterMask = attributes.FilterMask,
                Bcg = attributes.Bcg,
            }
            : null;
    }

    // A line's ERAM filters (one bit per filter number) and brightness control group.
    private readonly record struct LineAttributes(ulong FilterMask, int Bcg);
}
