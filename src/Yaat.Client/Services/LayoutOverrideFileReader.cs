using System.Globalization;
using System.Text.Json;
using Yaat.Sim;
using Yaat.Sim.Data.Airport.Precompute;

namespace Yaat.Client.Services;

/// <summary>
/// Reads a local airport layout override file for an upload and checks it as the server would take it: readable, and no
/// larger than <see cref="LocalLayoutOverrides.MaxUploadEncodedBytes"/> once JSON-escaped and UTF-8 encoded. The Load
/// Scenario window's picker and a scenario load's upload both check through it.
/// </summary>
public static class LayoutOverrideFileReader
{
    /// <summary>The file's GeoJSON, or the reason it cannot be uploaded, naming the file.</summary>
    /// <param name="path">The override file's path.</param>
    /// <returns>The text and a null problem, or a null text and the problem.</returns>
    public static async Task<(string? GeoJson, string? Problem)> ReadAsync(string path)
    {
        if (!File.Exists(path))
        {
            return (null, $"Layout override {Path.GetFileName(path)} is missing: {path}");
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return (null, $"Layout override {Path.GetFileName(path)} could not be read: {ex.Message}");
        }

        string? problem = SizeProblem(path, text);
        return problem is null ? (text, null) : (null, problem);
    }

    /// <summary>
    /// The centre of the box around every position the GeoJSON's geometries name (each "coordinates" member's
    /// [longitude, latitude] pairs), or null when it names none or does not parse.
    /// </summary>
    /// <param name="geoJson">The map's GeoJSON.</param>
    public static LatLon? Centre(string geoJson)
    {
        try
        {
            using var document = JsonDocument.Parse(geoJson);
            var box = new Box();
            Walk(document.RootElement, box, inCoordinates: false);
            return box.Count == 0 ? null : new LatLon((box.MinLat + box.MaxLat) / 2, (box.MinLon + box.MaxLon) / 2);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Walk(JsonElement element, Box box, bool inCoordinates)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty property in element.EnumerateObject())
            {
                Walk(property.Value, box, property.NameEquals("coordinates"));
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            WalkArray(element, box, inCoordinates);
        }
    }

    private static void WalkArray(JsonElement array, Box box, bool inCoordinates)
    {
        if (
            inCoordinates
            && (array.GetArrayLength() >= 2)
            && (array[0].ValueKind == JsonValueKind.Number)
            && (array[1].ValueKind == JsonValueKind.Number)
        )
        {
            // A coordinate that does not read as a finite number (1e999 reads as infinity) leaves the position out.
            if (FiniteDouble(array[0]) is { } lon && FiniteDouble(array[1]) is { } lat)
            {
                box.Add(lat, lon);
            }

            return;
        }

        foreach (JsonElement item in array.EnumerateArray())
        {
            Walk(item, box, inCoordinates);
        }
    }

    private static double? FiniteDouble(JsonElement number) => number.TryGetDouble(out double value) && double.IsFinite(value) ? value : null;

    private sealed class Box
    {
        public int Count { get; private set; }
        public double MinLat { get; private set; } = double.MaxValue;
        public double MaxLat { get; private set; } = double.MinValue;
        public double MinLon { get; private set; } = double.MaxValue;
        public double MaxLon { get; private set; } = double.MinValue;

        public void Add(double lat, double lon)
        {
            Count++;
            MinLat = Math.Min(MinLat, lat);
            MaxLat = Math.Max(MaxLat, lat);
            MinLon = Math.Min(MinLon, lon);
            MaxLon = Math.Max(MaxLon, lon);
        }
    }

    /// <summary>The reason a file's text cannot be uploaded (over the size cap, or not encodable), or null when it can.</summary>
    /// <param name="path">The override file's path, which the reason names.</param>
    /// <param name="text">The file's text.</param>
    public static string? SizeProblem(string path, string text)
    {
        int bytes;
        try
        {
            bytes = LocalLayoutOverrides.EncodedByteCount(text);
        }
        catch (ArgumentException)
        {
            return $"Layout override {Path.GetFileName(path)} could not be read: it holds text a message to the server cannot carry.";
        }

        return bytes <= LocalLayoutOverrides.MaxUploadEncodedBytes
            ? null
            : string.Create(
                CultureInfo.InvariantCulture,
                $"Layout override {Path.GetFileName(path)} is {bytes:N0} bytes as sent; "
                    + $"the server accepts at most {LocalLayoutOverrides.MaxUploadEncodedBytes:N0} bytes."
            );
    }
}
