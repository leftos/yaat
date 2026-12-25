using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Authoring.AirportMap;

/// <summary>
/// Reads an airport map's combined GeoJSON into an <see cref="AirportMapDocument"/>, accepting what <c>GeoJsonParser</c>
/// accepts: comments, trailing commas and leading-zero number literals.
/// </summary>
public static partial class GeoJsonMapReader
{
    private static readonly ILogger Log = SimLog.CreateLogger("GeoJsonMapReader");

    private static readonly JsonDocumentOptions LenientOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        AllowDuplicateProperties = false,
    };

    /// <summary>
    /// Reads a GeoJSON FeatureCollection, keeping every feature in source order and every member it does not type verbatim.
    /// </summary>
    /// <param name="json">The FeatureCollection text.</param>
    /// <returns>The document.</returns>
    /// <exception cref="JsonException">
    /// The text is malformed, repeats a property name, is not a FeatureCollection, or a feature is not a Feature object.</exception>
    public static AirportMapDocument Read(string json) => ReadWithComments(json).Document;

    /// <summary>
    /// Reads a GeoJSON FeatureCollection as <see cref="Read"/> does, and reports the comment lines the read skipped, which
    /// a write of the document does not keep.
    /// </summary>
    /// <param name="json">The FeatureCollection text.</param>
    /// <returns>The document, and the comment lines its text held.</returns>
    /// <exception cref="JsonException">
    /// The text is malformed, repeats a property name, is not a FeatureCollection, or a feature is not a Feature object.</exception>
    public static (AirportMapDocument Document, MapCommentLines Comments) ReadWithComments(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        MapCommentLines comments = CountCommentLines(json);
        JsonObject root =
            JsonNode.Parse(SanitizeJson(json), documentOptions: LenientOptions) as JsonObject
            ?? throw new JsonException("Airport map JSON is not an object; expected a GeoJSON FeatureCollection.");
        if (!IsString(root["type"], "FeatureCollection") || (root["features"] is not JsonArray features))
        {
            throw new JsonException("Airport map JSON is not a GeoJSON FeatureCollection with a features array.");
        }

        ImmutableList<ForeignMember>.Builder foreign = ImmutableList.CreateBuilder<ForeignMember>();
        foreach (KeyValuePair<string, JsonNode?> member in root)
        {
            if (member.Key is not ("type" or "features"))
            {
                foreign.Add(ToForeign(member));
            }
        }

        ImmutableList<MapFeature>.Builder read = ImmutableList.CreateBuilder<MapFeature>();
        for (int i = 0; i < features.Count; i++)
        {
            read.Add(ReadFeature(features[i], i));
        }

        var document = new AirportMapDocument(read.ToImmutable(), foreign.ToImmutable());
        Log.ReadAirportMapFeaturesForeignMembers(document.Features.Count, document.ForeignMembers.Count, comments.Count);

        return (document, comments);
    }

    /// <summary>
    /// Counts the comment lines in a map's text: a line comment is one line, a block comment one per line it spans. A
    /// <c>//</c> or <c>/*</c> inside a string literal (a URL) is not a comment.
    /// </summary>
    /// <param name="text">The map text.</param>
    /// <returns>The count and an example: the first comment line that holds text.</returns>
    public static MapCommentLines CountCommentLines(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tally = new CommentTally();
        foreach (Match match in LeadingZeroRegex().Matches(text))
        {
            tally.Add(match);
        }

        return tally.Result;
    }

    /// <summary>
    /// Counts the comment lines of the file an export is about to overwrite (see <see cref="CountCommentLines"/>); a file
    /// that does not exist holds none.
    /// </summary>
    /// <param name="path">The destination file.</param>
    /// <returns>The count and the first comment's first line.</returns>
    /// <exception cref="IOException">The file exists and cannot be read.</exception>
    /// <exception cref="UnauthorizedAccessException">The file exists and cannot be read.</exception>
    public static MapCommentLines CountFileCommentLines(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return File.Exists(path) ? CountCommentLines(File.ReadAllText(path)) : default;
    }

    /// <summary>
    /// Strips leading zeros from JSON number literals (<c>03</c> becomes <c>3</c>), as <c>GeoJsonParser</c> does before it
    /// parses, since RFC 8259 forbids them. String literals and comments are left alone, so a timestamp or free text holding
    /// <c>: 0N</c> survives a read and a save.
    /// </summary>
    /// <param name="json">The map text.</param>
    /// <returns>The text with every leading-zero literal shortened.</returns>
    internal static string SanitizeJson(string json) => LeadingZeroRegex().Replace(json, StripLeadingZeros);

    // GeoJsonParser's leading-zero pattern preceded by the alternatives that consume a string literal (an escaped quote
    // included), a line comment and a block comment, so those spans are matched whole and never rewritten. A copy, not a
    // call: GeoJsonParser lives under Data/Airport, whose sources the precompute cache hashes, and its own pattern still
    // damages strings (YAAT-2686).
    [GeneratedRegex(@"""(?:\\.|[^""\\])*""|//[^\n]*|/\*[\s\S]*?\*/|(?<=[:,\[]\s*)0+(\d)")]
    private static partial Regex LeadingZeroRegex();

    private static string StripLeadingZeros(Match match) => (match.Groups[1].Success) ? match.Groups[1].Value : match.Value;

    private static MapFeature ReadFeature(JsonNode? node, int index)
    {
        if ((node is not JsonObject feature) || !IsString(feature["type"], "Feature"))
        {
            throw new JsonException($"Airport map feature {index} is not a GeoJSON Feature object.");
        }

        var properties = feature["properties"] as JsonObject;
        (string? geometryType, ImmutableArray<MapPosition> coordinates) = TryReadGeometry(feature["geometry"]);
        ImmutableList<ForeignMember>.Builder foreign = ImmutableList.CreateBuilder<ForeignMember>();
        foreach (KeyValuePair<string, JsonNode?> member in feature)
        {
            bool typed = member.Key switch
            {
                "type" => true,
                "properties" => properties is not null,
                "geometry" => geometryType is not null,
                _ => false,
            };
            if (!typed)
            {
                foreign.Add(ToForeign(member));
            }
        }

        string? sourceCoordinates = geometryType is null ? null : feature["geometry"]!["coordinates"]!.ToJsonString();
        return new MapFeature(properties, geometryType, coordinates, foreign.ToImmutable(), sourceCoordinates);
    }

    // A Point or LineString holding only type and coordinates, every position two finite numbers; anything else is
    // (null, default) and stays a foreign member.
    private static (string? Type, ImmutableArray<MapPosition> Coordinates) TryReadGeometry(JsonNode? node)
    {
        if ((node is not JsonObject geometry) || (geometry.Count != 2) || (geometry["coordinates"] is not JsonArray coordinates))
        {
            return (null, default);
        }

        if (IsString(geometry["type"], "Point"))
        {
            return TryReadPosition(coordinates, out MapPosition position) ? ("Point", [position]) : (null, default);
        }

        return (IsString(geometry["type"], "LineString")) && (TryReadLine(coordinates, out ImmutableArray<MapPosition> line))
            ? ("LineString", line)
            : (null, default);
    }

    private static bool TryReadLine(JsonArray coordinates, out ImmutableArray<MapPosition> line)
    {
        ImmutableArray<MapPosition>.Builder vertices = ImmutableArray.CreateBuilder<MapPosition>(coordinates.Count);
        foreach (JsonNode? vertex in coordinates)
        {
            if (!TryReadPosition(vertex, out MapPosition position))
            {
                line = default;
                return false;
            }

            vertices.Add(position);
        }

        line = vertices.MoveToImmutable();
        return true;
    }

    private static bool TryReadPosition(JsonNode? node, out MapPosition position)
    {
        if ((node is JsonArray { Count: 2 } pair) && TryReadNumber(pair[0], out double lon) && TryReadNumber(pair[1], out double lat))
        {
            position = new MapPosition(lon, lat);
            return true;
        }

        position = default;
        return false;
    }

    private static bool TryReadNumber(JsonNode? node, out double number)
    {
        number = 0;
        return (node is JsonValue value)
            && (value.GetValueKind() == JsonValueKind.Number)
            && value.TryGetValue(out number)
            && double.IsFinite(number);
    }

    private static bool IsString(JsonNode? node, string expected) =>
        (node is JsonValue value) && value.TryGetValue(out string? text) && string.Equals(text, expected, StringComparison.Ordinal);

    private static ForeignMember ToForeign(KeyValuePair<string, JsonNode?> member) => new(member.Key, member.Value?.ToJsonString() ?? "null");

    // The comment spans LeadingZeroRegex matches whole, counted by line; strings and numbers it matches are not comments.
    private sealed class CommentTally
    {
        private const int MaxExampleLength = 60;

        private int _count;
        private string? _first;

        public MapCommentLines Result => new(_count, _first);

        public void Add(Match match)
        {
            string text = match.Value;
            if ((!text.StartsWith("//", StringComparison.Ordinal)) && (!text.StartsWith("/*", StringComparison.Ordinal)))
            {
                return;
            }

            _count += 1 + text.Count(c => c == '\n');
            _first ??= ExampleLine(text);
        }

        // The comment's first line that holds more than comment markers, trimmed and cut to MaxExampleLength with an
        // ellipsis; null when every line is bare markers (a lone "/*" or a "////" rule).
        private static string? ExampleLine(string comment)
        {
            foreach (string raw in comment.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Trim('/', '*', ' ', '\t').Length == 0)
                {
                    continue;
                }

                return (line.Length > MaxExampleLength) ? string.Concat(line.AsSpan(0, MaxExampleLength - 1), "…") : line;
            }

            return null;
        }
    }
}

/// <summary>The comment lines an airport map's text holds, which a write of its document does not keep.</summary>
/// <param name="Count">How many lines the comments span; zero when the text has none.</param>
/// <param name="First">
/// The first comment line that holds text, trimmed and cut to 60 characters with an ellipsis (<c>///Parking///</c>); null
/// when there is none.
/// </param>
public readonly record struct MapCommentLines(int Count, string? First);

internal static partial class GeoJsonMapReaderLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Read airport map: {FeatureCount} features, {ForeignCount} foreign members, {CommentLines} comment lines skipped"
    )]
    internal static partial void ReadAirportMapFeaturesForeignMembers(this ILogger logger, int featureCount, int foreignCount, int commentLines);
}
